using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Logic.ModelContextProtocol;
using TiaOpenness.Core;
using TiaOpenness.Core.Environment;

namespace TiaOpenness.Gui.Configuration
{
    // Per-client first-connect evidence in data\config\first-connect.json under the data root (ADR 0053): the SHA-256 and time of the
    // last Workbench write of the client's configuration and the last evaluated stages. A local status file, never part of the audit chain.
    //
    // For the setup wizard (WIZ-3): evidence is kept per AI client and configuration file (Key), not per card. Brand cards that write
    // the same file for the same client (DeepSeek, GLM and Grok all write OpenCode's opencode.json) share one record and one result, so
    // a write through one card is the recorded write for all of them and never reads as "changed after write" on the others. Call
    // RecordWrite after ClientConfigurationWriter.Apply and after Undo for any card of the file; Evaluate gives the shared result.
    // Neither throws for a file-system failure of the store or the configuration file: the client configuration is already written.
    public sealed class FirstConnectStore
    {
        public sealed class Record
        {
            public string Key { get; }
            public string? ConfigPath { get; }
            public string? WrittenSha256 { get; }
            public DateTimeOffset? WrittenUtc { get; }
            public FirstConnectResult? Result { get; }
            internal Record(string key, string? configPath, string? writtenSha256, DateTimeOffset? writtenUtc, FirstConnectResult? result)
            { Key = key; ConfigPath = configPath; WrittenSha256 = writtenSha256; WrittenUtc = writtenUtc; Result = result; }
        }

        private const int FormatVersion = 1;
        private static readonly object Sync = new object();
        public string FilePath { get; }

        public FirstConnectStore(string? filePath = null)
        { FilePath = filePath ?? Path.Combine(DataLocations.Current.ConfigDirectory, "first-connect.json"); }

        // The AI client and the configuration file it reads; brand cards over the same client and file share it.
        public static string Key(ClientProfile profile) => profile.Client + "|" + Path.GetFullPath(profile.Path);

        // A missing, unreadable or malformed file reads as empty; the next save replaces it.
        public IReadOnlyDictionary<string, Record> Load()
        {
            lock (Sync) return Read();
        }

        // Records the hash of an applied change, or clears it after Undo (WrittenSha256 is then null).
        public void RecordWrite(ClientProfile profile, ClientConfigurationChange change, DateTimeOffset now)
        {
            string key = Key(profile);
            lock (Sync)
            {
                var records = Read();
                records.TryGetValue(key, out var previous);
                records[key] = new Record(key, change.Path, change.WrittenSha256, change.WrittenSha256 == null ? null : now, previous?.Result);
                Save(records);
            }
        }

        // Puts back the record as it was before a write that was undone, so an earlier write of the same file keeps its evidence.
        // Without an earlier record the hash is cleared.
        internal void Restore(ClientProfile profile, ClientConfigurationChange change, Record? previous, DateTimeOffset now)
        {
            if (previous?.WrittenSha256 == null) { RecordWrite(profile, change, now); return; }
            lock (Sync)
            {
                var records = Read();
                records[previous.Key] = previous;
                Save(records);
            }
        }

        // Evaluates the client and file of this card from the recorded write, the configuration file as it is now and the given host and
        // journal evidence, then records the result. Stage 5 counts only tools whose ToolTaxonomy category is READ.
        public FirstConnectResult Evaluate(ClientProfile profile, EnvironmentFinding? port, IEnumerable<JsonObject> sessionSnapshots,
            IReadOnlyList<JournalCall> calls, DateTimeOffset now)
        {
            string key = Key(profile);
            Load().TryGetValue(key, out var record);
            string? current = null, readError = null;
            try { current = Sha256(record?.ConfigPath ?? profile.Path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                /* swallow(probe-optional): an unreadable configuration file leaves stage 1 Unconfirmed with the reason as evidence */
                readError = error.Message;
            }
            var result = FirstConnectEvaluator.Evaluate(new FirstConnectInput {
                ClientId = key, ClientNames = ClientProfiles.ClientInfoNames(profile.Client), WrittenSha256 = record?.WrittenSha256,
                WrittenUtc = record?.WrittenUtc, CurrentSha256 = current, CurrentReadError = readError, PortFinding = port,
                Sessions = sessionSnapshots.Select(FirstConnectSession.FromSnapshot).ToArray(), Calls = calls,
                IsReadTool = tool => ToolTaxonomy.OperationOf(tool, null).Operation == "READ" }, now);
            lock (Sync)
            {
                var records = Read();
                records.TryGetValue(key, out var previous);
                // The evidence is read every few seconds while it is on screen; an unchanged result is not written again.
                if (previous?.Result is { } last && Same(last, result)) return result;
                records[key] = new Record(key, previous?.ConfigPath ?? profile.Path, previous?.WrittenSha256, previous?.WrittenUtc, result);
                Save(records);
            }
            return result;
        }

        private static bool Same(FirstConnectResult a, FirstConnectResult b) => a.AttributionVerified == b.AttributionVerified
            && a.Stages.Select(s => (s.Stage, s.Status, s.Evidence, s.NextStep, s.BeforeWrite))
                .SequenceEqual(b.Stages.Select(s => (s.Stage, s.Status, s.Evidence, s.NextStep, s.BeforeWrite)));

        private static string? Sha256(string path)
        {
            if (!File.Exists(path)) return null;
            using var sha = SHA256.Create();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private Dictionary<string, Record> Read()
        {
            var records = new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(FilePath)) return records;
                if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject root || (int?)root["version"] != FormatVersion
                    || root["clients"] is not JsonObject clients) return records;
                foreach (var (key, node) in clients)
                {
                    if (node is not JsonObject entry) return new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
                    string? written = (string?)entry["writtenUtc"];
                    records[key] = new Record(key, (string?)entry["configPath"], (string?)entry["writtenSha256"],
                        written == null ? null : DateTimeOffset.Parse(written, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                        ReadResult(key, entry["result"]));
                }
                return records;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                or FormatException or ArgumentException)
            {
                /* swallow(probe-optional): first-connect evidence is advisory; a damaged file reads as no evidence and is replaced on save */
                return new Dictionary<string, Record>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private static FirstConnectResult? ReadResult(string key, JsonNode? node)
        {
            if (node is not JsonObject result) return null;
            static T Name<T>(JsonNode? value) where T : struct, Enum
                => Enum.TryParse<T>((string?)value, out var parsed) && Enum.IsDefined(parsed) ? parsed : throw new FormatException("Unknown " + typeof(T).Name);
            var stages = (result["stages"] as JsonArray ?? throw new FormatException("A first-connect result has stages.")).Select(node => {
                var stage = node as JsonObject ?? throw new FormatException("A first-connect stage is an object.");
                return new FirstConnectStageResult(Name<FirstConnectStage>(stage["stage"]), Name<FirstConnectStatus>(stage["status"]),
                    (string?)stage["evidence"] ?? "", Name<FirstConnectNextStep>(stage["nextStep"]), (bool?)stage["beforeWrite"] == true);
            }).ToArray();
            if (!stages.Select(s => (int)s.Stage).SequenceEqual(Enumerable.Range(1, 5))) throw new FormatException("A first-connect result has five stages.");
            return new FirstConnectResult(key, stages, (bool?)result["attributionVerified"] ?? throw new FormatException("attributionVerified"),
                DateTimeOffset.Parse((string?)result["evaluatedUtc"] ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
        }

        // A failed save keeps the previous file whole (atomic replace) and is logged; the caller's configuration write already happened.
        private void Save(Dictionary<string, Record> records)
        {
            try { Write(records); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                /* swallow(probe-optional): the evidence file is advisory and the previous file stays whole */
                Trace.TraceWarning("First-connect evidence was not saved to " + FilePath + ": " + error.Message);
            }
        }

        private void Write(Dictionary<string, Record> records)
        {
            var clients = new JsonObject();
            foreach (var record in records.Values.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                var result = record.Result;
                clients[record.Key] = new JsonObject {
                    ["configPath"] = record.ConfigPath, ["writtenSha256"] = record.WrittenSha256,
                    ["writtenUtc"] = record.WrittenUtc?.ToString("O", CultureInfo.InvariantCulture),
                    ["result"] = result == null ? null : new JsonObject {
                        ["evaluatedUtc"] = result.EvaluatedUtc.ToString("O", CultureInfo.InvariantCulture),
                        ["attributionVerified"] = result.AttributionVerified, ["nextStep"] = result.NextStep.ToString(),
                        ["stages"] = new JsonArray(result.Stages.Select(stage => (JsonNode)new JsonObject {
                            ["stage"] = stage.Stage.ToString(), ["status"] = stage.Status.ToString(), ["evidence"] = stage.Evidence,
                            ["nextStep"] = stage.NextStep.ToString(),
                            ["beforeWrite"] = stage.BeforeWrite }).ToArray()) } };
            }
            var root = new JsonObject { ["version"] = FormatVersion, ["clients"] = clients };
            ConfigCore.AtomicBytes(FilePath, ConfigCore.TextBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), null);
        }
    }
}
