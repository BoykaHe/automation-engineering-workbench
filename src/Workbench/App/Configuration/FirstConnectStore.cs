using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.Locations;
using TiaOpenness.Core;
using TiaOpenness.Core.Environment;

namespace TiaOpenness.Gui.Configuration
{
    // Per-client first-connect evidence in data\config\first-connect.json under the data root (ADR 0053): the SHA-256 of the last
    // Workbench write of the client's configuration and the last evaluated stages. A local status file, never part of the audit chain.
    public sealed class FirstConnectStore
    {
        public sealed class Record
        {
            public string ClientId { get; }
            public string? ConfigPath { get; }
            public string? WrittenSha256 { get; }
            public FirstConnectResult? Result { get; }
            internal Record(string clientId, string? configPath, string? writtenSha256, FirstConnectResult? result)
            { ClientId = clientId; ConfigPath = configPath; WrittenSha256 = writtenSha256; Result = result; }
        }

        private const int FormatVersion = 1;
        private static readonly object Sync = new object();
        public string FilePath { get; }

        public FirstConnectStore(string? filePath = null)
        { FilePath = filePath ?? Path.Combine(DataLocations.Current.ConfigDirectory, "first-connect.json"); }

        // A missing, unreadable or malformed file reads as empty; the next save replaces it.
        public IReadOnlyDictionary<string, Record> Load()
        {
            lock (Sync) return Read();
        }

        // Records the hash of an applied change, or clears it after Undo (WrittenSha256 is then null).
        public void RecordWrite(ClientProfile profile, ClientConfigurationChange change)
        {
            lock (Sync)
            {
                var records = Read();
                records.TryGetValue(profile.Id, out var previous);
                records[profile.Id] = new Record(profile.Id, change.Path, change.WrittenSha256, previous?.Result);
                Write(records);
            }
        }

        public void RecordResult(FirstConnectResult result)
        {
            lock (Sync)
            {
                var records = Read();
                records.TryGetValue(result.ClientId, out var previous);
                records[result.ClientId] = new Record(result.ClientId, previous?.ConfigPath, previous?.WrittenSha256, result);
                Write(records);
            }
        }

        // Evaluates one client from the recorded write, its configuration file as it is now and the given host and journal evidence,
        // then records the result.
        public FirstConnectResult Evaluate(ClientProfile profile, EnvironmentFinding? port, IEnumerable<JsonObject> sessionSnapshots,
            IReadOnlyList<JournalCall> calls, DateTimeOffset now)
        {
            Load().TryGetValue(profile.Id, out var record);
            var result = FirstConnectEvaluator.Evaluate(new FirstConnectInput {
                ClientId = profile.Id, ClientNames = ClientProfiles.ClientInfoNames(profile.Client), WrittenSha256 = record?.WrittenSha256,
                CurrentSha256 = Sha256(profile.Path), PortFinding = port,
                Sessions = sessionSnapshots.Select(FirstConnectSession.FromSnapshot).ToArray(), Calls = calls }, now);
            RecordResult(result);
            return result;
        }

        private static string? Sha256(string path)
        {
            if (!File.Exists(path)) return null;
            using var sha = SHA256.Create();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private Dictionary<string, Record> Read()
        {
            var records = new Dictionary<string, Record>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(FilePath)) return records;
                if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject root || (int?)root["version"] != FormatVersion
                    || root["clients"] is not JsonObject clients) return records;
                foreach (var (id, node) in clients)
                {
                    if (node is not JsonObject entry) return new Dictionary<string, Record>(StringComparer.Ordinal);
                    records[id] = new Record(id, (string?)entry["configPath"], (string?)entry["writtenSha256"], ReadResult(id, entry["result"]));
                }
                return records;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                or FormatException or ArgumentException)
            {
                /* swallow(probe-optional): first-connect evidence is advisory; a damaged file reads as no evidence and is replaced on save */
                return new Dictionary<string, Record>(StringComparer.Ordinal);
            }
        }

        private static FirstConnectResult? ReadResult(string id, JsonNode? node)
        {
            if (node is not JsonObject result) return null;
            static T Name<T>(JsonNode? value) where T : struct, Enum
                => Enum.TryParse<T>((string?)value, out var parsed) && Enum.IsDefined(parsed) ? parsed : throw new FormatException("Unknown " + typeof(T).Name);
            var stages = (result["stages"] as JsonArray ?? throw new FormatException("A first-connect result has stages.")).Select(node => {
                var stage = node as JsonObject ?? throw new FormatException("A first-connect stage is an object.");
                return new FirstConnectStageResult(Name<FirstConnectStage>(stage["stage"]), Name<FirstConnectStatus>(stage["status"]),
                    (string?)stage["evidence"] ?? "", Name<FirstConnectNextStep>(stage["nextStep"]));
            }).ToArray();
            if (!stages.Select(s => (int)s.Stage).SequenceEqual(Enumerable.Range(1, 5))) throw new FormatException("A first-connect result has five stages.");
            return new FirstConnectResult(id, stages, (bool?)result["attributionVerified"] ?? throw new FormatException("attributionVerified"),
                DateTimeOffset.Parse((string?)result["evaluatedUtc"] ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
        }

        private void Write(Dictionary<string, Record> records)
        {
            var clients = new JsonObject();
            foreach (var record in records.Values.OrderBy(r => r.ClientId, StringComparer.Ordinal))
            {
                var result = record.Result;
                clients[record.ClientId] = new JsonObject {
                    ["configPath"] = record.ConfigPath, ["writtenSha256"] = record.WrittenSha256,
                    ["result"] = result == null ? null : new JsonObject {
                        ["evaluatedUtc"] = result.EvaluatedUtc.ToString("O", CultureInfo.InvariantCulture),
                        ["attributionVerified"] = result.AttributionVerified, ["nextStep"] = result.NextStep.ToString(),
                        ["stages"] = new JsonArray(result.Stages.Select(stage => (JsonNode)new JsonObject {
                            ["stage"] = stage.Stage.ToString(), ["status"] = stage.Status.ToString(), ["evidence"] = stage.Evidence,
                            ["nextStep"] = stage.NextStep.ToString() }).ToArray()) } };
            }
            var root = new JsonObject { ["version"] = FormatVersion, ["clients"] = clients };
            ConfigCore.AtomicBytes(FilePath, ConfigCore.TextBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), null);
        }
    }
}
