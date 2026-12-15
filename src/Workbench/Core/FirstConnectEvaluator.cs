using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using TiaOpenness.Core.Environment;

namespace TiaOpenness.Core
{
    // The five first-connect stages of one AI client, in order.
    public enum FirstConnectStage { ConfigWritten = 1, ServiceReachable = 2, SessionEstablished = 3, ToolsListed = 4, FirstReadSucceeded = 5 }

    // Unconfirmed: no evidence either way. Confirmed and Failed always carry the evidence that decided them.
    public enum FirstConnectStatus { Unconfirmed, Confirmed, Failed }

    // The next step a user can take; its name is the stable key the setup wizard localises.
    public enum FirstConnectNextStep
    {
        None, WriteConfig, RewriteConfig, FreePort, RestartClient, ReconnectClient, ListTools, RunReadOnlyQuery, CheckFailedRead
    }

    public sealed class FirstConnectStageResult
    {
        public FirstConnectStage Stage { get; }
        public FirstConnectStatus Status { get; }
        public string Evidence { get; }
        public FirstConnectNextStep NextStep { get; }
        public FirstConnectStageResult(FirstConnectStage stage, FirstConnectStatus status, string evidence, FirstConnectNextStep nextStep)
        {
            Stage = stage; Status = status; Evidence = evidence ?? ""; NextStep = status == FirstConnectStatus.Confirmed ? FirstConnectNextStep.None : nextStep;
        }
    }

    public sealed class FirstConnectResult
    {
        public string ClientId { get; }
        public IReadOnlyList<FirstConnectStageResult> Stages { get; }
        // False while the sessions behind stages 3 to 5 are attributed only by the client name the client declared itself.
        public bool AttributionVerified { get; }
        public DateTimeOffset EvaluatedUtc { get; }
        // The next step of the first stage that is not confirmed; None when all five are.
        public FirstConnectNextStep NextStep => Stages.FirstOrDefault(s => s.Status != FirstConnectStatus.Confirmed)?.NextStep ?? FirstConnectNextStep.None;
        public FirstConnectResult(string clientId, IReadOnlyList<FirstConnectStageResult> stages, bool attributionVerified, DateTimeOffset evaluatedUtc)
        { ClientId = clientId; Stages = stages; AttributionVerified = attributionVerified; EvaluatedUtc = evaluatedUtc; }
    }

    // One MCP host session as the host snapshot (HostSession.Snapshot) publishes it.
    public sealed class FirstConnectSession
    {
        public string SessionKey { get; }
        public string Owner { get; }
        public string? McpClient { get; }
        public bool McpClientVerified { get; }
        public string? McpSessionHash { get; }
        public DateTimeOffset? ToolsListedUtc { get; }
        public bool Ended { get; }
        public FirstConnectSession(string sessionKey, string owner, string? mcpClient, bool mcpClientVerified, string? mcpSessionHash,
            DateTimeOffset? toolsListedUtc, bool ended)
        {
            SessionKey = sessionKey; Owner = owner; McpClient = mcpClient; McpClientVerified = mcpClientVerified; McpSessionHash = mcpSessionHash;
            ToolsListedUtc = toolsListedUtc; Ended = ended;
        }

        public static FirstConnectSession FromSnapshot(JsonObject snapshot)
        {
            var participants = snapshot["participants"] as JsonObject;
            string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
            DateTimeOffset? listed = DateTimeOffset.TryParse(Text(participants?["toolsListedUtc"]), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var utc) ? utc : (DateTimeOffset?)null;
            bool verified = participants?["mcpClientVerified"] is JsonValue flag && flag.TryGetValue(out bool value) && value;
            bool ended = Text(snapshot["endReason"]) != null || Text(snapshot["worker"]?["state"]) == "disconnected";
            return new FirstConnectSession(Text(snapshot["sessionKey"]) ?? "", Text(snapshot["owner"]) ?? "", Text(participants?["mcpClient"]), verified,
                Text(participants?["mcpSessionHash"]), listed, ended);
        }
    }

    public sealed class FirstConnectInput
    {
        public string ClientId { get; set; } = "";
        // Case-insensitive parts of the clientInfo name this client sends in initialize, e.g. "claude-code".
        public IReadOnlyList<string> ClientNames { get; set; } = Array.Empty<string>();
        // SHA-256 of the bytes the Workbench wrote (ClientConfigurationChange.WrittenSha256); null when no write is recorded.
        public string? WrittenSha256 { get; set; }
        // SHA-256 of the configuration file as it is now; null when the file is missing.
        public string? CurrentSha256 { get; set; }
        // The environment check "port" finding for the configured HTTP endpoint, when there is one.
        public EnvironmentFinding? PortFinding { get; set; }
        public IReadOnlyList<FirstConnectSession> Sessions { get; set; } = Array.Empty<FirstConnectSession>();
        public IReadOnlyList<JournalCall> Calls { get; set; } = Array.Empty<JournalCall>();
    }

    // Decides each stage only from recorded evidence: a hash match, a listening own service, a host session that names this client,
    // that session's tools/list stamp, and a successful read call the journal attributes to that session's AI client.
    public static class FirstConnectEvaluator
    {
        private const string Succeeded = "succeeded";

        public static FirstConnectResult Evaluate(FirstConnectInput input, DateTimeOffset now)
        {
            var sessions = input.Sessions.Where(s => s.Owner == "mcp" && Names(input.ClientNames, s.McpClient)).ToArray();
            var config = ConfigWritten(input);
            var service = ServiceReachable(input, sessions);
            var session = SessionEstablished(sessions, service);
            var stages = new[] { config, service, session, ToolsListed(sessions), FirstRead(sessions, input.Calls) };
            return new FirstConnectResult(input.ClientId, stages, sessions.Length > 0 && sessions.All(s => s.McpClientVerified), now);
        }

        private static bool Names(IReadOnlyList<string> names, string? client)
            => !string.IsNullOrWhiteSpace(client) && names.Any(name => name.Length > 0 && client!.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);

        private static FirstConnectStageResult ConfigWritten(FirstConnectInput input)
        {
            const FirstConnectStage stage = FirstConnectStage.ConfigWritten;
            if (input.WrittenSha256 == null)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "No Workbench write is recorded.", FirstConnectNextStep.WriteConfig);
            if (input.CurrentSha256 == null)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Failed, "The configuration file is missing.", FirstConnectNextStep.RewriteConfig);
            return string.Equals(input.WrittenSha256, input.CurrentSha256, StringComparison.OrdinalIgnoreCase)
                ? new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed, "sha256 " + input.WrittenSha256, FirstConnectNextStep.None)
                : new FirstConnectStageResult(stage, FirstConnectStatus.Failed,
                    "The file changed after the Workbench wrote it: sha256 " + input.CurrentSha256 + ", written " + input.WrittenSha256 + ".",
                    FirstConnectNextStep.RewriteConfig);
        }

        private static FirstConnectStageResult ServiceReachable(FirstConnectInput input, FirstConnectSession[] sessions)
        {
            const FirstConnectStage stage = FirstConnectStage.ServiceReachable;
            if (sessions.Length > 0)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed, "Host session " + Short(sessions[0]) + " reached the service.",
                    FirstConnectNextStep.None);
            var port = input.PortFinding;
            if (port?.Status == EnvironmentFindingStatus.Pass && port.Result == "OwnService")
                return new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed, port.Evidence, FirstConnectNextStep.None);
            if (port?.Status == EnvironmentFindingStatus.Fail && port.Result == "PortUsed")
                return new FirstConnectStageResult(stage, FirstConnectStatus.Failed, port.Evidence, FirstConnectNextStep.FreePort);
            return new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "", FirstConnectNextStep.RestartClient);
        }

        private static FirstConnectStageResult SessionEstablished(FirstConnectSession[] sessions, FirstConnectStageResult service)
        {
            const FirstConnectStage stage = FirstConnectStage.SessionEstablished;
            if (sessions.Length > 0)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed, string.Join("\n", sessions.Select(s => Short(s) + " · " + s.McpClient
                    + (s.McpClientVerified ? "" : " (self-declared, unverified)"))), FirstConnectNextStep.None);
            // A service the client cannot reach rules out a session; the next step is the service's.
            return service.Status == FirstConnectStatus.Failed
                ? new FirstConnectStageResult(stage, FirstConnectStatus.Failed, service.Evidence, service.NextStep)
                : new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "", FirstConnectNextStep.RestartClient);
        }

        private static FirstConnectStageResult ToolsListed(FirstConnectSession[] sessions)
        {
            const FirstConnectStage stage = FirstConnectStage.ToolsListed;
            var listed = sessions.Where(s => s.ToolsListedUtc != null).OrderBy(s => s.ToolsListedUtc).FirstOrDefault();
            if (listed != null)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed,
                    Short(listed) + " read tools/list at " + listed.ToolsListedUtc!.Value.ToString("O", CultureInfo.InvariantCulture) + ".",
                    FirstConnectNextStep.None);
            if (sessions.Length > 0 && sessions.All(s => s.Ended))
                return new FirstConnectStageResult(stage, FirstConnectStatus.Failed, "The session ended before its client read tools/list.",
                    FirstConnectNextStep.ReconnectClient);
            return new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "",
                sessions.Length == 0 ? FirstConnectNextStep.RestartClient : FirstConnectNextStep.ListTools);
        }

        private static FirstConnectStageResult FirstRead(FirstConnectSession[] sessions, IReadOnlyList<JournalCall> calls)
        {
            const FirstConnectStage stage = FirstConnectStage.FirstReadSucceeded;
            var hashes = new HashSet<string>(sessions.Select(s => s.McpSessionHash).OfType<string>(), StringComparer.Ordinal);
            // Only the AI client's own read calls of an attributed session count; Workbench calls in that session carry the same hash.
            var reads = calls.Where(c => hashes.Contains(c.McpSession) && c.Actor == "mcp" && !c.IsWrite && c.Outcome.Length > 0)
                .OrderBy(c => c.Time).ToArray();
            var success = reads.FirstOrDefault(c => c.Outcome == Succeeded);
            if (success != null)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed, success.Tool + " succeeded at "
                    + success.Time.ToString("O", CultureInfo.InvariantCulture) + " (request " + success.RequestId + ").", FirstConnectNextStep.None);
            if (reads.Length > 0)
            {
                var last = reads[reads.Length - 1];
                return new FirstConnectStageResult(stage, FirstConnectStatus.Failed, last.Tool + ": " + last.Outcome
                    + (last.ErrorCode.Length > 0 ? " " + last.ErrorCode : "") + " (request " + last.RequestId + ").", FirstConnectNextStep.CheckFailedRead);
            }
            return new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "",
                sessions.Length == 0 ? FirstConnectNextStep.RestartClient : FirstConnectNextStep.RunReadOnlyQuery);
        }

        private static string Short(FirstConnectSession session)
            => session.SessionKey.Length > 8 ? session.SessionKey.Substring(0, 8) : session.SessionKey;
    }
}
