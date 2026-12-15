using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Logic.Documentation
{
    public sealed partial class OfflineHelpIndex
    {
        private static string Hash(string text)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", string.Empty).ToLowerInvariant();
        }

        // Unique per write, so a reindexed zip never reuses the name of its damaged or older segment.
        private static string SegmentName(string zipPath) =>
            Hash(zipPath.ToUpperInvariant()).Substring(0, 16) + "-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".seg";

        // Separate cache folders per install root (full path, case and trailing separators normalised). The folders are not bounded:
        // folders of install roots no longer used stay until the user removes them (accepted; each holds only that root's index).
        // Likewise accepted: a search opens every segment of its folder once (about 2,000 small files for a full V21 culture).
        internal static string RootKey(string? installRoot)
        {
            if (string.IsNullOrWhiteSpace(installRoot)) return "none";
            string root = installRoot!.Trim();
            try { root = Path.GetFullPath(root); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            { /* swallow(parse-fallback): an unusable path is refused later by the location guard; the raw text still gives a stable key. */ }
            return Hash(root.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant()).Substring(0, 12);
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { /* swallow(cleanup): a leftover temporary or unreferenced segment is deleted again on a later build. */ }
        }

        // ---- manifest ----

        private static readonly Regex CutWarning = new Regex("^Help index (size|page) cap (?:of )?([0-9]{1,18}) (?:bytes )?reached in ",
            RegexOptions.CultureInvariant);

        // Reads the manifest; a corrupt, foreign or older-format manifest empties the cache (only when this call owns the cache lock).
        private List<ManifestEntry> LoadManifest(string helpDirectory, OfflineHelpBuildResult result, bool owner)
        {
            string path = Path.Combine(CacheDirectory, ManifestName);
            if (!File.Exists(path)) return new List<ManifestEntry>();
            Guard(path);
            try
            {
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) text = reader.ReadToEnd();
                var root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("Manifest is not an object.");
                if (Value<int>(root, "format") != FormatVersion || Value<string>(root, "release") != ReleaseKey || Value<string>(root, "culture") != Culture
                    || !string.Equals(Value<string>(root, "helpDirectory"), helpDirectory, StringComparison.OrdinalIgnoreCase))
                    return Reset("The help index format or location changed and is rebuilt.");
                var entries = new List<ManifestEntry>();
                foreach (var node in Node(root, "zips").AsArray())
                {
                    var item = node as JsonObject ?? throw new InvalidDataException("Manifest entry is not an object.");
                    var entry = new ManifestEntry {
                        Path = Value<string>(item, "path"), Name = Value<string>(item, "name"), Size = Value<long>(item, "size"),
                        Modified = Value<long>(item, "modified"), Segment = Value<string>(item, "segment"),
                        Pages = Value<int>(item, "pages"), Bytes = Value<long>(item, "bytes") };
                    if (entry.Segment.Length != 0
                            && (entry.Segment.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || !entry.Segment.EndsWith(".seg", StringComparison.Ordinal)))
                        throw new InvalidDataException("Bad segment name.");
                    foreach (var skipped in Node(item, "skipped").AsArray()) entry.Skipped.Add(skipped?.GetValue<string>() ?? string.Empty);
                    foreach (var top in Node(item, "tops").AsArray())
                    {
                        if (top is not JsonArray parts || parts.Count != 3) throw new InvalidDataException("Bad top-level node.");
                        string Part(int i) => parts[i]?.GetValue<string>() ?? throw new InvalidDataException("Bad top-level node.");
                        entry.Tops.Add(new TocNode { Id = Part(0), ParentId = Part(1), Title = Part(2) });
                    }
                    entry.Cut = item["cut"]?.GetValue<string>() ?? string.Empty;
                    entry.CutLimit = item["cutLimit"]?.GetValue<long>() ?? 0;
                    entry.CutTotal = item["cutTotal"]?.GetValue<long>() ?? 0;
                    entries.Add(entry);
                }
                foreach (var entry in entries) if (entry.Cut.Length == 0) ReadCutFromWarnings(entry, entries);
                return entries;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or InvalidDataException)
            {
                return Reset("The help index was corrupt and is rebuilt (" + ex.GetType().Name + ").");
            }

            static JsonNode Node(JsonObject parent, string name) => parent[name] ?? throw new InvalidDataException("Missing " + name + ".");
            static T Value<T>(JsonObject parent, string name) => Node(parent, name).GetValue<T>();

            List<ManifestEntry> Reset(string warning)
            {
                result.Warnings.Add(warning);
                if (!owner) return new List<ManifestEntry>();
                foreach (string file in Directory.EnumerateFiles(CacheDirectory).ToArray())
                {
                    string name = Path.GetFileName(file);
                    if (name == ManifestName || name.EndsWith(".seg", StringComparison.Ordinal) || name.EndsWith(".tmp", StringComparison.Ordinal))
                        TryDelete(file);
                }
                return new List<ManifestEntry>();
            }
        }

        // Releases before the cut fields (4.5.0) recorded a zip cut off by a cap only in its warnings.
        private static void ReadCutFromWarnings(ManifestEntry entry, List<ManifestEntry> entries)
        {
            foreach (string warning in entry.Skipped)
            {
                var match = CutWarning.Match(warning);
                if (!match.Success || !long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long limit)) continue;
                bool size = match.Groups[1].Value == "size";
                entry.Cut = size ? HelpIndexReason.IndexSizeLimit : HelpIndexReason.IndexPageLimit;
                entry.CutLimit = limit;
                entry.CutTotal = size ? entries.Sum(e => e.Bytes) : entries.Sum(e => (long)e.Pages);
            }
        }

        private bool SaveManifest(string helpDirectory, List<ManifestEntry> entries, OfflineHelpBuildResult result)
        {
            var zips = new JsonArray();
            foreach (var entry in entries)
            {
                var item = new JsonObject {
                    ["path"] = entry.Path, ["name"] = entry.Name, ["size"] = entry.Size, ["modified"] = entry.Modified, ["segment"] = entry.Segment,
                    ["pages"] = entry.Pages, ["bytes"] = entry.Bytes, ["skipped"] = new JsonArray(entry.Skipped.Select(s => (JsonNode)s!).ToArray()),
                    ["tops"] = new JsonArray(entry.Tops.Select(t => (JsonNode)new JsonArray(t.Id, t.ParentId, t.Title)).ToArray()) };
                if (entry.Cut.Length != 0) { item["cut"] = entry.Cut; item["cutLimit"] = entry.CutLimit; item["cutTotal"] = entry.CutTotal; }
                zips.Add(item);
            }
            var root = new JsonObject {
                ["format"] = FormatVersion, ["release"] = ReleaseKey, ["culture"] = Culture, ["helpDirectory"] = helpDirectory, ["zips"] = zips };
            string? failure = WriteAtomic(Path.Combine(CacheDirectory, ManifestName), Encoding.UTF8.GetBytes(root.ToJsonString()));
            if (failure == null) return true;
            result.Warnings.Add("The help index manifest could not be updated now; the previous one is kept (" + failure + ").");
            return false;
        }

        // Writes through a flushed temporary file and replaces the target; a sharing violation is retried briefly. Returns null on success,
        // otherwise the failure (the old file stays in place).
        private string? WriteAtomic(string path, byte[] content)
        {
            Guard(path);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content, 0, content.Length);
                stream.Flush(true);
            }
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) limits.ReplaceManifest(temp, path);
                    else File.Move(temp, path);
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 4) { Thread.Sleep(50 * attempt); continue; }
                    TryDelete(temp);
                    return ex.GetType().Name;
                }
            }
        }
    }
}
