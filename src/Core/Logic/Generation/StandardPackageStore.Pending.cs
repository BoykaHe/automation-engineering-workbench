using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.Generation
{
    // The operator's pick list of library blocks ("lib:<packageId>/<name>"). Only the workbench writes it, in process;
    // every host reads it fresh for GetSessionState.
    public sealed partial class StandardPackageStore
    {
        public const int MaximumPending = 16;
        private const int MaximumPendingNameLength = 128;
        private const int MaximumPendingReferenceBytes = 256;
        private const int MaximumPendingSessionBytes = 512;
        private const int MaximumStateBytes = 64 * 1024;
        private const string PendingPrefix = "lib:";
        private static readonly Lazy<JsonElement> CommonDefinitions =
            new(() => CanonicalJson.Parse(GenerationSchemas.GetJson("common")).GetProperty("$defs"));

        private static bool ValidCommon(string name, string value) => GenerationSchemas.ValidateSchema(CommonDefinitions.Value.GetProperty(name),
            JsonSerializer.SerializeToElement(value), "common.schema.json").Count == 0;

        private static string? PendingReferenceError(string reference)
        {
            int slash = reference.IndexOf('/');
            if (!reference.StartsWith(PendingPrefix, StringComparison.Ordinal) || slash < 0)
                return "Expected lib:<packageId>/<name>.";
            string id = reference.Substring(PendingPrefix.Length, slash - PendingPrefix.Length);
            string name = reference.Substring(slash + 1);
            if (!ValidCommon("id", id)) return "The package id is not valid.";
            if (name.Length == 0 || name.Length > MaximumPendingNameLength || name.IndexOf('/') >= 0 || name.Any(char.IsControl))
                return "The block name must have 1-" + MaximumPendingNameLength + " characters without '/' or control characters.";
            if (Encoding.UTF8.GetByteCount(reference) > MaximumPendingReferenceBytes)
                return "The reference exceeds " + MaximumPendingReferenceBytes + " UTF-8 bytes.";
            return null;
        }

        private static string PendingPackageId(string reference) =>
            reference.Substring(PendingPrefix.Length, reference.IndexOf('/') - PendingPrefix.Length);

        // pending[]: ref and available (its package is an enabled component library, as GetSessionState applies it).
        public JsonObject ReadPending()
        {
            var before = ReadLibraryState();
            var invalid = new List<JsonObject>();
            var entries = Inventory(invalid);
            return PendingResult(ReadLibraryState(), entries, before, invalid);
        }

        public JsonObject AddPending(string reference)
        {
            string text = reference ?? "";
            if (PendingReferenceError(text) is string error) throw new ArgumentException(error, nameof(reference));
            string id = PendingPackageId(text);
            return UpdatePending(state =>
            {
                if (state.Pending.Contains(text, StringComparer.Ordinal)) return false;
                // Checked under the lock, so a removal (which holds it too) cannot leave a pick of a block that is gone.
                if (!Inventory().Where(e => IsComponentLibrary(e.Package) && e.Package.Manifest.Id == id)
                    .Any(e => LibraryInterfaceIndexer.Index(e.Package).Cards.Any(c => c.Reference == text)))
                    throw new ArgumentException(text + " is not a block of an installed component library.", nameof(reference));
                if (state.Pending.Count >= MaximumPending)
                    throw new InvalidOperationException("The pick list holds at most " + MaximumPending + " blocks; remove one first.");
                state.Pending.Add(text);
                return true;
            });
        }

        public JsonObject RemovePending(string reference) => UpdatePending(state => state.Pending.Remove(reference ?? ""));

        public JsonObject ClearPending() => UpdatePending(state =>
        {
            bool changed = state.Pending.Count > 0;
            state.Pending.Clear();
            return changed;
        });

        private JsonObject UpdatePending(Func<LibraryState, bool> change)
        {
            var before = ReadLibraryState();
            var invalid = new List<JsonObject>();
            var entries = Inventory(invalid);
            var state = WithLibraryStateLock(true, () =>
            {
                var current = ReadLibraryState();
                // A malformed file is recovered through the AI switch (ManageStandardPackage), which drops the picks.
                if (current.Error != null) throw new IOException((string?)current.Error["message"]);
                if (change(current)) WriteLibraryState(current);
                return current;
            });
            return PendingResult(state, entries, before, invalid);
        }

        // The rule for both sides: the AI gets a pick only if an enabled version of its library can be read and has the block.
        // The page and the session state differ only in how they come by the packages.
        private static IEnumerable<string> BlockReferences(StandardPackage package) =>
            LibraryInterfaceIndexer.Index(package).Cards.Select(card => card.Reference);

        // The switches are read around the walk of entries (see AroundWalk); before only narrows availability, it is never written.
        // reason says why a pick is not available: library (no enabled version), unreadable (an enabled version cannot be loaded) or
        // block (no enabled version has it).
        private JsonObject PendingResult(LibraryState state, Entry[] entries, LibraryState before, List<JsonObject> invalid)
        {
            var picked = new HashSet<string>(state.Pending.Select(PendingPackageId), StringComparer.Ordinal);
            var enabled = entries.Select(e => e.Package).Where(p => IsComponentLibrary(p) && picked.Contains(p.Manifest.Id)
                && state.Enabled(LibraryKey(p)) && before.Enabled(LibraryKey(p))).ToArray();
            var libraries = new HashSet<string>(enabled.Select(p => p.Manifest.Id), StringComparer.Ordinal);
            var unreadable = new HashSet<string>(invalid.Select(UnreadableIdentity).OfType<string>()
                .Where(key => state.Enabled(key) && before.Enabled(key)).Select(key => key.Substring(0, key.LastIndexOf('@'))), StringComparer.Ordinal);
            var blocks = new HashSet<string>(enabled.SelectMany(BlockReferences), StringComparer.Ordinal);
            var result = new JsonObject { ["pending"] = new JsonArray(state.Pending.Select(r =>
            {
                var row = new JsonObject { ["ref"] = r, ["available"] = blocks.Contains(r) };
                if (!blocks.Contains(r)) row["reason"] = unreadable.Contains(PendingPackageId(r)) ? "unreadable"
                    : libraries.Contains(PendingPackageId(r)) ? "block" : "library";
                return (JsonNode)row;
            }).ToArray()) };
            if (state.Error != null) result["stateError"] = state.Error.DeepClone();
            return result;
        }

        // id@version of a package that cannot be loaded: from its manifest, else from its place in the store (<id>/<version>). Null for a
        // second copy of a loaded package.
        private string? UnreadableIdentity(JsonObject row)
        {
            if (row["errors"]!.AsArray().Any(error => (string?)error!["rule"] == "duplicate-id")) return null;
            string directory = (string)row["path"]!;
            try
            {
                using var manifest = JsonDocument.Parse(ReadBounded(Path.Combine(directory, "package.json")));
                if (manifest.RootElement.ValueKind == JsonValueKind.Object && Field("id") is string id && Field("version") is string version)
                    return id + "@" + version;

                string? Field(string name) =>
                    manifest.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is JsonException)
            {
                System.Diagnostics.Trace.TraceWarning("The manifest in {0} cannot be read: {1}", directory, ex.Message);
            }
            return Path.GetFileName(Path.GetDirectoryName(directory)) + "@" + Path.GetFileName(directory);
        }

        private const int MaximumReferenceMemos = 64;
        // Package folder -> its stamp before the last load and the blocks read then; null when the package was refused.
        private static readonly Dictionary<string, (string Stamp, HashSet<string>? References)> referenceMemo = new(StringComparer.OrdinalIgnoreCase);
        // Count the packages loaded and stamped for session states (tests only).
        internal static int SessionPackageLoads, SessionPackageStamps;

        // Everything the loader sees without opening a file: each entry with its size and time, links by name only. The loader refuses a
        // package with more entries than the limit, so the walk ends there.
        private static string PackageStamp(string directory)
        {
            System.Threading.Interlocked.Increment(ref SessionPackageStamps);
            int left = new PackageLoadLimits().MaximumEntries + 1;
            var stamp = new StringBuilder();
            Walk(new DirectoryInfo(directory), "");
            return stamp.ToString();

            void Walk(DirectoryInfo folder, string prefix)
            {
                foreach (var entry in folder.EnumerateFileSystemInfos())
                {
                    if (left-- <= 0) return;
                    bool link = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                    stamp.Append(prefix).Append(entry.Name).Append(link ? ":link|" : ":");
                    if (link) continue;
                    if (entry is FileInfo file) stamp.Append(file.Length).Append(':').Append(file.LastWriteTimeUtc.Ticks);
                    stamp.Append('|');
                    if (entry is DirectoryInfo child) Walk(child, prefix + entry.Name + "/");
                }
            }
        }

        // The blocks of one package, or null when it is refused. Unchanged packages, refused ones too, cost one walk of their folder.
        private static HashSet<string>? SessionReferences(string directory)
        {
            try
            {
                string stamp = PackageStamp(directory);
                lock (referenceMemo)
                    if (referenceMemo.TryGetValue(directory, out var memo) && memo.Stamp == stamp) return memo.References;
                HashSet<string>? references = null;
                System.Threading.Interlocked.Increment(ref SessionPackageLoads);
                try { references = new HashSet<string>(BlockReferences(StandardPackageLoader.LoadDirectory(directory)), StringComparer.Ordinal); }
                catch (GenerationValidationException ex)
                {
                    System.Diagnostics.Trace.TraceWarning("Picked library {0} cannot be read: {1}", directory, ex.Message);
                    // A file in use or without access can be read later although the stamp stays the same.
                    if (ex.Errors.Any(error => error.Rule == "io")) return null;
                }
                lock (referenceMemo)
                {
                    if (referenceMemo.Count >= MaximumReferenceMemos) referenceMemo.Clear();
                    referenceMemo[directory] = (stamp, references);
                }
                return references;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                System.Diagnostics.Trace.TraceWarning("Picked library {0} cannot be read: {1}", directory, ex.Message);
                return null;
            }
        }

        // The blocks of the enabled libraries with a pick; each package is looked at once.
        private static HashSet<string> OfferedInSession(LibrarySummaryData summary, IEnumerable<string> pending)
        {
            var ids = new HashSet<string>(pending.Select(PendingPackageId), StringComparer.Ordinal);
            var offered = new HashSet<string>(StringComparer.Ordinal);
            var loaded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var library in summary.Enabled.Where(e => ids.Contains(e.Id)))
            {
                // As in Inventory, the first package that loads stands for its id and version.
                string key = library.Id + "@" + library.Version;
                if (loaded.Contains(key) || SessionReferences(library.Directory) is not { } references) continue;
                loaded.Add(key);
                offered.UnionWith(references);
            }
            return offered;
        }

        // GetSessionState: the picks the AI can look up, within their own byte budget. Reads the state file on every call; the enabled
        // libraries come from the summary memo and their blocks from a memo of their own. Null without a summary or without a surviving pick.
        public static JsonObject? PendingForSession(string userRoot, IList<string>? skipped = null)
        {
            var summary = Summarize(userRoot, skipped);
            if (summary.Json == null) return null;
            var state = ReadLibraryState(Path.Combine(userRoot, "library-state.json"));
            if (state.Error != null) return null;
            var offered = OfferedInSession(summary, state.Pending);
            var picks = state.Pending.Where(offered.Contains).ToArray();
            if (picks.Length == 0) return null;
            for (int taken = picks.Length; ; taken--)
            {
                var result = new JsonObject { ["pending"] = new JsonArray(picks.Take(taken).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()) };
                if (taken < picks.Length) result["pendingMore"] = picks.Length - taken;
                if (taken == 0 || Encoding.UTF8.GetByteCount(result.ToJsonString()) <= MaximumPendingSessionBytes) return result;
            }
        }
    }
}
