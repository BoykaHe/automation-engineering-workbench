using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.Generation
{
    internal sealed class LibraryIndex
    {
        internal IReadOnlyList<LibraryCard> Cards = Array.Empty<LibraryCard>();
        internal JsonArray Issues = new JsonArray();
        internal JsonObject? StateError;

        // Refs omit the version; the highest enabled SemVer wins.
        internal LibraryCard? Find(string reference) => Cards.Where(c => c.Reference == reference)
            .OrderByDescending(c => c.Version, StandardPackageStore.SemVerComparer).FirstOrDefault();
    }

    public sealed partial class StandardPackageStore
    {
        private const int MaximumMatches = 10;
        private const int MaximumSummaryBytes = 200;
        private static readonly object SummaryLock = new object();
        private static (string Root, string Stamp, LibrarySummaryData Data)? summaryMemo;

        // The summary and the enabled packages it counted.
        private sealed class LibrarySummaryData
        {
            internal static readonly LibrarySummaryData None = new();
            internal string? Json;
            internal (string Id, string Version, string Directory)[] Enabled = Array.Empty<(string, string, string)>();
        }
        // Runs between the package walk and the state read (tests only).
        internal static readonly System.Threading.AsyncLocal<Action?> AfterLibraryWalkForTests = new();

        // Built per request: no cache, index file or background scan. The switches are read around the package walk (AroundWalk).
        internal LibraryIndex EnabledIndex()
        {
            var before = ReadLibraryState();
            var entries = Inventory();
            AfterLibraryWalkForTests.Value?.Invoke();
            var state = AroundWalk(before, ReadLibraryState());
            var index = new LibraryIndex { StateError = state.Error };
            var cards = new List<LibraryCard>();
            foreach (var entry in entries.Where(e => IsComponentLibrary(e.Package) && state.Enabled(LibraryKey(e.Package))))
            {
                var result = LibraryInterfaceIndexer.Index(entry.Package);
                if (result.Errors.Count == 0) { cards.AddRange(result.Cards); continue; }
                index.Issues.Add(new JsonObject { ["package"] = entry.Package.Manifest.Id, ["version"] = entry.Package.Manifest.Version,
                    ["errors"] = IndexErrors(result.Errors) });
            }
            index.Cards = cards;
            return index;
        }

        internal static JsonArray IndexErrors(IEnumerable<GenerationValidationError> errors) => new JsonArray(errors
            .Select(e => (JsonNode)new JsonObject { ["path"] = e.Path, ["rule"] = e.Rule, ["message"] = e.Message }).ToArray());

        public JsonObject Search(string query) => Search(query, null);

        // With a module only cards whose own hardware rule matches are listed, best rule first; query narrows them further.
        internal JsonObject Search(string query, LibraryHardwareMatch.Module? module)
        {
            string text = (query ?? "").Trim();
            if (text.Length > 200 || text.Length == 0 && (module == null || !string.IsNullOrEmpty(query)))
                throw new ArgumentException("query must contain 1-200 characters that are not all whitespace.", nameof(query));
            var terms = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var index = EnabledIndex();
            var ranked = new List<(int Rank, LibraryCard Card)>();
            var rules = module == null ? null : LibraryHardwareMatch.Find(index.Cards, module).ToDictionary(r => r.Card);
            foreach (var card in rules?.Keys.ToArray() ?? index.Cards)
            {
                var fields = SearchFields(card);
                if (!terms.All(term => fields.Any(field => field.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))) continue;
                int rank = card.Name.Equals(text, StringComparison.OrdinalIgnoreCase) ? 0
                    : terms.All(term => card.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) ? 1 : 2;
                ranked.Add((rank, card));
            }
            var ordered = ranked.OrderByDescending(r => rules?[r.Card].Matched.Count ?? 0).ThenBy(r => r.Rank)
                .ThenBy(r => r.Card.PackageId, StringComparer.Ordinal).ThenBy(r => r.Card.Name, StringComparer.Ordinal)
                .ThenByDescending(r => r.Card.Version, SemVerComparer).ToArray();
            JsonNode Match(LibraryCard card)
            {
                var json = card.Json.DeepClone();
                if (rules != null) json["matchedRule"] = rules[card].Json();
                return json;
            }
            var result = new JsonObject { ["query"] = text,
                ["matches"] = new JsonArray(ordered.Take(MaximumMatches).Select(r => Match(r.Card)).ToArray()),
                ["total"] = ordered.Length, ["truncated"] = ordered.Length > MaximumMatches, ["issues"] = index.Issues };
            if (index.StateError != null) result["stateError"] = index.StateError;
            return result;
        }

        private static List<string> SearchFields(LibraryCard card)
        {
            var fields = new List<string> { card.PackageId, card.Name, card.TypeId };
            foreach (var field in new[] { "title", "description" })
                if (card.Json[field] is JsonObject texts) fields.AddRange(texts.Select(t => (string)t.Value!));
            if (card.Json["interface"] is JsonObject pins)
                foreach (var section in pins.Where(p => p.Value is JsonArray).SelectMany(p => p.Value!.AsArray()))
                {
                    fields.Add((string)section!["name"]!);
                    if (section["comment"] is JsonObject comments) fields.AddRange(comments.Select(c => (string)c.Value!));
                }
            return fields;
        }

        // GetSessionState calls this on most turns: it reads only manifests and library parts, and remembers the result
        // until the store's first-level directories or the state file change. In-place edits inside a version directory are not detected.
        public static JsonObject? LibrarySummary(string userRoot, IList<string>? skipped = null)
        {
            string? json = Summarize(userRoot, skipped).Json;
            return json == null ? null : JsonNode.Parse(json)!.AsObject();
        }

        // Json is the summary within its byte budget; Enabled is the full set of enabled component libraries.
        private static LibrarySummaryData Summarize(string userRoot, IList<string>? skipped)
        {
            if (Attributes(userRoot, optionalProbe: true) == null) return LibrarySummaryData.None;
            string stamp;
            string[] directories;
            LibraryState before;
            try
            {
                Safe(userRoot);
                before = ReadLibraryState(Path.Combine(userRoot, "library-state.json"));
                var root = new DirectoryInfo(userRoot);
                var state = new FileInfo(Path.Combine(userRoot, "library-state.json"));
                var first = root.EnumerateDirectories().Take(MaximumPackages + 1).ToArray();
                if (first.Length > MaximumPackages) throw new ArgumentException("Too many package directories.");
                directories = first.Select(d => d.FullName).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                // Times in the parent's directory listing lag behind on NTFS: query each first-level directory itself.
                stamp = string.Join("|", new[] { state.Exists ? state.LastWriteTimeUtc.Ticks + ":" + state.Length : "-",
                    root.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) }
                    .Concat(first.OrderBy(d => d.Name, StringComparer.Ordinal).Select(d =>
                        d.Name + ":" + Directory.GetLastWriteTimeUtc(d.FullName).Ticks.ToString(CultureInfo.InvariantCulture))));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                skipped?.Add(userRoot + ": " + ex.Message);
                return LibrarySummaryData.None;
            }
            lock (SummaryLock)
            {
                if (summaryMemo is { } memo && memo.Root == userRoot && memo.Stamp == stamp) return memo.Data;
                var data = new LibrarySummaryData();
                data.Json = ComputeSummary(userRoot, before, directories, skipped, out bool complete, out data.Enabled);
                // A failed entry or a version directory without package.json may be a package still being copied in place,
                // which the first-level stamp does not see: recompute next time.
                summaryMemo = complete ? (userRoot, stamp, data) : null;
                return data;
            }
        }

        private static string? ComputeSummary(string userRoot, LibraryState before, string[] directories, IList<string>? skipped, out bool complete,
            out (string Id, string Version, string Directory)[] enabled)
        {
            complete = true;
            enabled = Array.Empty<(string, string, string)>();
            var counted = new List<(string Id, string Version, string Directory)>();
            var entries = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var found = new List<string>();
            int walked = 0;
            foreach (var directory in directories)
            {
                if (Pending(directory)) continue;
                if (++walked > MaximumPackages) return Overflow();
                if (!Walkable(directory)) continue;
                var packages = new List<string>();
                try
                {
                    if (File.Exists(Path.Combine(directory, "package.json"))) packages.Add(directory);
                    else
                        foreach (var child in Directory.EnumerateDirectories(directory).Take(MaximumPackages + 1).OrderBy(p => p, StringComparer.Ordinal))
                        {
                            if (Pending(child)) continue;
                            if (++walked > MaximumPackages) return Overflow();
                            if (!Walkable(child)) continue;
                            if (File.Exists(Path.Combine(child, "package.json"))) packages.Add(child);
                            else complete = false;
                        }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    skipped?.Add(directory + ": " + ex.Message);
                    complete = false;
                    continue;
                }
                found.AddRange(packages);
            }
            // The switches are read around the walk, as in EnabledIndex.
            AfterLibraryWalkForTests.Value?.Invoke();
            var after = ReadLibraryState(Path.Combine(userRoot, "library-state.json"));
            // A switch that changed during the walk may belong to a stamp taken after the first read: do not remember this result.
            if ((before.Error == null) != (after.Error == null) || !before.Disabled.SetEquals(after.Disabled)) complete = false;
            var state = AroundWalk(before, after);
            if (state.Error != null) { skipped?.Add((string?)state.Error["message"] ?? "Unreadable library state."); return null; }
            foreach (var package in found)
            {
                try { Count(package); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is JsonException
                    || ex is InvalidDataException || ex is InvalidOperationException || ex is KeyNotFoundException || ex is GenerationValidationException)
                {
                    skipped?.Add(package + ": " + ex.Message);
                    complete = false;
                }
            }
            if (entries.Count == 0) return null;
            enabled = counted.ToArray();
            var keys = entries.Select(e => e.Key + ":" + e.Value.ToString(CultureInfo.InvariantCulture)).ToArray();
            for (int taken = keys.Length; taken >= 0; taken--)
            {
                var summary = new JsonObject { ["enabled"] = new JsonArray(keys.Take(taken).Select(k => (JsonNode)JsonValue.Create(k)!).ToArray()) };
                if (taken < keys.Length) summary["more"] = keys.Length - taken;
                string json = summary.ToJsonString();
                if (Encoding.UTF8.GetByteCount(json) <= MaximumSummaryBytes) return json;
            }
            return null;

            string? Overflow()
            {
                skipped?.Add(userRoot + ": Too many package directories.");
                return null;
            }

            void Count(string directory)
            {
                using var manifest = JsonDocument.Parse(ReadBounded(Path.Combine(directory, "package.json")));
                var root = manifest.RootElement;
                if (!root.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String || kind.GetString() != "componentLibrary") return;
                string key = root.GetProperty("id").GetString() + "@" + root.GetProperty("version").GetString();
                if (!state.Enabled(key)) return;
                if (!root.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Object || !parts.TryGetProperty("library", out var library)
                    || library.ValueKind != JsonValueKind.String) throw new InvalidDataException("parts.library is not a package path.");
                string part = library.GetString()!;
                StandardPackageLoader.ValidatePath(part);
                using var types = JsonDocument.Parse(ReadBounded(Path.Combine(directory, part.Replace('/', Path.DirectorySeparatorChar))));
                entries[key] = types.RootElement.GetProperty("types").GetArrayLength();
                counted.Add((root.GetProperty("id").GetString()!, root.GetProperty("version").GetString()!, directory));
            }
        }

        private static bool Pending(string directory) => Path.GetFileName(directory).StartsWith(".pending-", StringComparison.Ordinal);

        private static bool Walkable(string directory) =>
            Attributes(directory, optionalProbe: true) is FileAttributes attributes && (attributes & FileAttributes.ReparsePoint) == 0;

        private static byte[] ReadBounded(string path)
        {
            Safe(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > new PackageLoadLimits().MaximumFileBytes) throw new ArgumentException("File exceeds the package file limit: " + path);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        internal static readonly IComparer<string> SemVerComparer = Comparer<string>.Create(CompareSemVer);

        private static int CompareSemVer(string first, string second)
        {
            static (long[] Core, string Pre) Split(string value)
            {
                string core = value.Split('+')[0];
                int dash = core.IndexOf('-');
                string pre = dash < 0 ? "" : core.Substring(dash + 1);
                var numbers = (dash < 0 ? core : core.Substring(0, dash)).Split('.')
                    .Select(n => long.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0).ToArray();
                return (numbers, pre);
            }
            var a = Split(first); var b = Split(second);
            for (int i = 0; i < Math.Max(a.Core.Length, b.Core.Length); i++)
            {
                int order = (i < a.Core.Length ? a.Core[i] : 0).CompareTo(i < b.Core.Length ? b.Core[i] : 0);
                if (order != 0) return order;
            }
            // A release ranks above its pre-releases.
            if (a.Pre.Length == 0 || b.Pre.Length == 0) return a.Pre.Length == b.Pre.Length ? 0 : a.Pre.Length == 0 ? 1 : -1;
            // SemVer precedence: numeric identifiers compare as numbers and rank below alphanumeric ones; more identifiers rank higher.
            var x = a.Pre.Split('.'); var y = b.Pre.Split('.');
            for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
            {
                bool xNumeric = long.TryParse(x[i], NumberStyles.None, CultureInfo.InvariantCulture, out var xValue);
                bool yNumeric = long.TryParse(y[i], NumberStyles.None, CultureInfo.InvariantCulture, out var yValue);
                int order = xNumeric && yNumeric ? xValue.CompareTo(yValue) : xNumeric ? -1 : yNumeric ? 1 : string.CompareOrdinal(x[i], y[i]);
                if (order != 0) return order;
            }
            return x.Length.CompareTo(y.Length);
        }
    }
}
