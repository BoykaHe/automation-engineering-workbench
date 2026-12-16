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
            var entries = Inventory();
            return PendingResult(ReadLibraryState(), entries, before);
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
            var entries = Inventory();
            var state = WithLibraryStateLock(true, () =>
            {
                var current = ReadLibraryState();
                // A malformed file is recovered through the AI switch (ManageStandardPackage), which drops the picks.
                if (current.Error != null) throw new IOException((string?)current.Error["message"]);
                if (change(current)) WriteLibraryState(current);
                return current;
            });
            return PendingResult(state, entries, before);
        }

        // The rule for both sides: the AI gets a pick only if an enabled version of its library can be read and has the block.
        // The page and the session state differ only in how they come by the packages.
        private static IEnumerable<string> BlockReferences(StandardPackage package) =>
            LibraryInterfaceIndexer.Index(package).Cards.Select(card => card.Reference);

        // The switches are read around the walk of entries (see AroundWalk); before only narrows availability, it is never written.
        // reason says why a pick is not available: library (no enabled version) or block (no enabled version has it).
        private static JsonObject PendingResult(LibraryState state, Entry[] entries, LibraryState before)
        {
            var picked = new HashSet<string>(state.Pending.Select(PendingPackageId), StringComparer.Ordinal);
            var enabled = entries.Select(e => e.Package).Where(p => IsComponentLibrary(p) && picked.Contains(p.Manifest.Id)
                && state.Enabled(LibraryKey(p)) && before.Enabled(LibraryKey(p))).ToArray();
            var libraries = new HashSet<string>(enabled.Select(p => p.Manifest.Id), StringComparer.Ordinal);
            var blocks = new HashSet<string>(enabled.SelectMany(BlockReferences), StringComparer.Ordinal);
            var result = new JsonObject { ["pending"] = new JsonArray(state.Pending.Select(r =>
            {
                var row = new JsonObject { ["ref"] = r, ["available"] = blocks.Contains(r) };
                if (!blocks.Contains(r)) row["reason"] = libraries.Contains(PendingPackageId(r)) ? "block" : "library";
                return (JsonNode)row;
            }).ToArray()) };
            if (state.Error != null) result["stateError"] = state.Error.DeepClone();
            return result;
        }

        private const int MaximumReferenceMemos = 64;
        // Package folder -> its files, their stamp and the blocks read then.
        private static readonly Dictionary<string, (string[] Files, string Stamp, HashSet<string> References)> referenceMemo =
            new(StringComparer.OrdinalIgnoreCase);
        // Counts the packages loaded for session states (tests only).
        internal static int SessionPackageLoads;

        private static string FileStamp(string directory, IEnumerable<string> files) => string.Join("|", files.Select(path =>
        {
            var file = new FileInfo(Path.Combine(directory, path.Replace('/', Path.DirectorySeparatorChar)));
            return file.Exists ? file.LastWriteTimeUtc.Ticks + ":" + file.Length : "-";
        }));

        // The blocks of one picked library. A session state whose packages did not change costs one query per package file.
        // A package that cannot be read now offers nothing and is tried again.
        private static bool OffersInSession(LibrarySummaryData summary, string reference)
        {
            string id = PendingPackageId(reference);
            foreach (var library in summary.Enabled.Where(e => e.Id == id))
            {
                try
                {
                    (string[] Files, string Stamp, HashSet<string> References) memo;
                    bool known;
                    lock (referenceMemo) known = referenceMemo.TryGetValue(library.Directory, out memo);
                    HashSet<string>? references = known && FileStamp(library.Directory, memo.Files) == memo.Stamp ? memo.References : null;
                    if (references == null)
                    {
                        System.Threading.Interlocked.Increment(ref SessionPackageLoads);
                        var package = StandardPackageLoader.LoadDirectory(library.Directory);
                        var files = new[] { "package.json" }.Concat(package.Manifest.Files.Select(file => file.Path)).ToArray();
                        string stamp = FileStamp(library.Directory, files);
                        references = new HashSet<string>(BlockReferences(package), StringComparer.Ordinal);
                        lock (referenceMemo)
                        {
                            if (referenceMemo.Count >= MaximumReferenceMemos) referenceMemo.Clear();
                            referenceMemo[library.Directory] = (files, stamp, references);
                        }
                    }
                    if (references.Contains(reference)) return true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException
                    || ex is InvalidDataException || ex is GenerationValidationException)
                {
                    System.Diagnostics.Trace.TraceWarning("Picked library {0} cannot be read: {1}", library.Directory, ex.Message);
                }
            }
            return false;
        }

        // GetSessionState: the picks the AI can look up, within their own byte budget. Reads the state file on every call; the enabled
        // libraries come from the summary memo and their blocks from a memo of their own. Null without a summary or without a surviving pick.
        public static JsonObject? PendingForSession(string userRoot, IList<string>? skipped = null)
        {
            var summary = Summarize(userRoot, skipped);
            if (summary.Json == null) return null;
            var state = ReadLibraryState(Path.Combine(userRoot, "library-state.json"));
            if (state.Error != null) return null;
            var picks = state.Pending.Where(r => OffersInSession(summary, r)).ToArray();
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
