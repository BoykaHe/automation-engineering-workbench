using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace TiaMcp.Logic.Generation
{
    public sealed partial class StandardPackageStore
    {
        private string StatePath => Path.Combine(UserRoot, "library-state.json");
        private static string LibraryKey(StandardPackage package)
        {
            var manifest = package.Manifest;
            return manifest.Id + "@" + manifest.Version;
        }

        private sealed class LibraryState
        {
            internal readonly SortedSet<string> Disabled = new(StringComparer.Ordinal);
            // Operator picks in insertion order; schema 2 carries them, an empty list is written as exact schema 1 bytes.
            internal readonly List<string> Pending = new();
            internal JsonObject? Error;
            internal string? MalformedHash;
            internal bool Enabled(string key) => Error == null && !Disabled.Contains(key);
        }

        private LibraryState ReadLibraryState() => ReadLibraryState(StatePath);

        // Static so the session summary can read the switches without loading the store.
        private static LibraryState ReadLibraryState(string statePath)
        {
            var state = new LibraryState();
            try
            {
                Safe(statePath);
                if (!Attributes(statePath).HasValue) return state;
                using var stream = OpenState(statePath);
                if (stream.Length > MaximumStateBytes)
                {
                    using var sha = SHA256.Create();
                    state.MalformedHash = string.Concat(sha.ComputeHash(stream)
                        .Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
                    state.Error = StateError(statePath, "The library state file exceeds " + MaximumStateBytes + " bytes.");
                    return state;
                }
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                byte[] bytes = buffer.ToArray();
                try
                {
                    var json = CanonicalJson.Parse(bytes);
                    // Schema 1 has exactly schemaVersion and disabled; schema 2 adds pending.
                    if (json.ValueKind != JsonValueKind.Object
                        || !json.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
                        || !version.TryGetInt32(out int number) || (number != 1 && number != 2) || json.EnumerateObject().Count() != number + 1
                        || !json.TryGetProperty("disabled", out var disabled) || disabled.ValueKind != JsonValueKind.Array)
                        throw CanonicalJson.Failure("", "state",
                            "Expected schemaVersion 1 with a disabled array, or schemaVersion 2 with disabled and pending arrays.");
                    foreach (var item in disabled.EnumerateArray())
                    {
                        string? key = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                        var parts = key?.Split('@');
                        if (parts == null || parts.Length != 2 || !ValidCommon("id", parts[0]) || !ValidCommon("semver", parts[1]) || !state.Disabled.Add(key!))
                            throw CanonicalJson.Failure("/disabled", "state", "Expected distinct packageId@version entries.");
                    }
                    if (number == 2)
                    {
                        if (!json.TryGetProperty("pending", out var pending) || pending.ValueKind != JsonValueKind.Array)
                            throw CanonicalJson.Failure("/pending", "state", "Expected a pending array.");
                        foreach (var item in pending.EnumerateArray())
                        {
                            string? reference = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                            if (reference == null || PendingReferenceError(reference) != null || state.Pending.Contains(reference, StringComparer.Ordinal)
                                || state.Pending.Count >= MaximumPending)
                                throw CanonicalJson.Failure("/pending", "state",
                                    "Expected at most " + MaximumPending + " distinct lib:<packageId>/<name> entries.");
                            state.Pending.Add(reference);
                        }
                    }
                }
                catch (GenerationValidationException ex)
                {
                    state.Disabled.Clear();
                    state.Pending.Clear();
                    state.MalformedHash = CanonicalJson.HashBytes(bytes);
                    state.Error = StateError(statePath, ex.Message);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                state.Error = StateError(statePath, ex.Message);
            }
            return state;
        }

        // File.Replace holds the target for a moment without read sharing; readers take no lock and wait that out.
        private static FileStream OpenState(string statePath)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
                catch (IOException ex) when (attempt < 3 && (ex.HResult & 0xFFFF) is SharingViolation or LockViolation) { Thread.Sleep(50); }
            }
        }

        private const int AccessDenied = 5, SharingViolation = 32, LockViolation = 33;

        // Readers that list packages read the switches before and after the walk; a key disabled in either read stays disabled.
        // An installer writes the key before it publishes and a remover deletes the directory before it drops the key, so a
        // package the walk saw had its key in one of the two reads.
        private static LibraryState AroundWalk(LibraryState before, LibraryState after)
        {
            if (before.Error != null) return before;
            after.Disabled.UnionWith(before.Disabled);
            return after;
        }

        private static JsonObject StateError(string statePath, string message) => new JsonObject { ["path"] = statePath, ["message"] = message };

        private JsonObject SwitchLibrary(string action, string packageId, string version, bool dryRun, string expectedPlanHash)
        {
            var package = Find(packageId, version).Package;
            if (!IsComponentLibrary(package)) throw new ArgumentException("Only component libraries have an AI switch.", nameof(packageId));
            var state = ReadLibraryState();
            string key = LibraryKey(package);
            bool enabled = state.Enabled(key);
            var plan = new JsonObject { ["action"] = action, ["packageId"] = packageId, ["version"] = version,
                ["contentHash"] = package.ContentHash, ["enabledForAi"] = enabled };
            var result = Summary(package);
            if (state.Error != null)
            {
                if (state.MalformedHash == null) throw new IOException((string?)state.Error["message"]);
                // Recovery keeps other installed libraries disabled and binds the preview to what will be replaced.
                state.Disabled.UnionWith(Inventory().Where(e => IsComponentLibrary(e.Package)).Select(e => LibraryKey(e.Package)));
                plan["malformedHash"] = state.MalformedHash;
                plan["disabled"] = DisabledKeys(state);
                if (dryRun) result["stateError"] = state.Error;
            }
            string hash = CanonicalJson.Hash(CanonicalJson.Parse(plan.ToJsonString()));
            RequirePlan(dryRun, expectedPlanHash, hash);
            result["action"] = action;
            result["targetPath"] = StatePath;
            result["dryRun"] = dryRun;
            result["executed"] = !dryRun;
            result["planHash"] = hash;
            if (!dryRun)
            {
                enabled = action == "enable";
                if (enabled) state.Disabled.Remove(key);
                else state.Disabled.Add(key);
                WriteLibraryState(state);
            }
            else result["nextStep"] = PackageNextStep;
            result["enabledForAi"] = enabled;
            return result;
        }

        /// <summary>
        /// Replaces a damaged state file with one that keeps every installed component library off for the AI. A file that cannot be
        /// opened is left alone and its reason thrown; a file that is valid by now is not changed.
        /// </summary>
        public void RepairLibraryState() => WithLibraryStateLock(true, () =>
        {
            var state = ReadLibraryState();
            if (state.Error == null) return false;
            if (state.MalformedHash == null) throw new IOException((string?)state.Error["message"]);
            state.Disabled.UnionWith(Inventory().Where(e => IsComponentLibrary(e.Package)).Select(e => LibraryKey(e.Package)));
            WriteLibraryState(state);
            return true;
        });

        private bool PublishOrRemoveLibrary(StandardPackage package, string target, Entry? entryToRemove)
        {
            var state = ReadLibraryState();
            if (state.Error != null) throw new IOException((string?)state.Error["message"]);
            if (entryToRemove == null) Publish(package, target);
            else Remove(entryToRemove);
            if (state.Disabled.Remove(LibraryKey(package))) WriteLibraryState(state);
            return true;
        }

        private static JsonArray DisabledKeys(LibraryState state) =>
            new JsonArray(state.Disabled.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray());

        private void WriteLibraryState(LibraryState state)
        {
            string temp = Path.Combine(UserRoot, ".library-state-" + Guid.NewGuid().ToString("N") + ".tmp");
            Safe(StatePath);
            Safe(temp);
            var json = new JsonObject { ["schemaVersion"] = state.Pending.Count == 0 ? 1 : 2, ["disabled"] = DisabledKeys(state) };
            if (state.Pending.Count > 0) json["pending"] = new JsonArray(state.Pending.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
            byte[] bytes = CanonicalJson.Encode(CanonicalJson.Parse(json.ToJsonString()));
            // Never write a file the reader would treat as malformed.
            if (bytes.Length > MaximumStateBytes)
                throw new IOException("The component library state would exceed " + MaximumStateBytes + " bytes; it was not changed.");
            var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output)
                {
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                for (int attempt = 0; ; attempt++)
                {
                    Safe(StatePath);
                    Safe(temp);
                    try
                    {
#if NETFRAMEWORK
                        if (File.Exists(StatePath)) File.Replace(temp, StatePath, null);
                        else File.Move(temp, StatePath);
#else
                        // One rename: readers without the lock see the old or the new file, never no file (File.Replace has that gap).
                        File.Move(temp, StatePath, true);
#endif
                        break;
                    }
                    // An open reader or a scanner can hold the target for a moment; MoveFileEx then reports a sharing violation
                    // or access denied.
                    catch (Exception ex) when (attempt < 3 && File.Exists(temp)
                        && (ex is IOException && (ex.HResult & 0xFFFF) is SharingViolation or LockViolation
                            || ex is UnauthorizedAccessException && (ex.HResult & 0xFFFF) == AccessDenied)) { Thread.Sleep(50); }
                }
            }
            finally { Safe(temp); File.Delete(temp); }
        }

        // Separate host processes can update different switches in the same state file.
        private T WithLibraryStateLock<T>(bool execute, Func<T> operation)
        {
            if (!execute) return operation();
            string path = Path.DirectorySeparatorChar == '\\' ? StatePath.ToUpperInvariant() : StatePath;
            using var mutex = new Mutex(false, "TiaMcpLibraryState-" + CanonicalJson.HashBytes(Encoding.UTF8.GetBytes(path)));
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(30))) throw new IOException("Timed out waiting to update component library state.");
            }
            catch (AbandonedMutexException) { /* swallow(cleanup): ownership transferred from the terminated writer. The operation reloads the state. */ }
            try { return operation(); }
            finally { mutex.ReleaseMutex(); }
        }
    }
}
