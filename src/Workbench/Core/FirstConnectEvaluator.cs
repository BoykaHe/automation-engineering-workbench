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
        // The evidence comes only from sessions that started before the recorded write, so it does not prove that the configuration
        // written last works. A display must not show such a stage as plainly confirmed.
        public bool BeforeWrite { get; }
        public FirstConnectStageResult(FirstConnectStage stage, FirstConnectStatus status, string evidence, FirstConnectNextStep nextStep,
            bool beforeWrite = false)
        {
            Stage = stage; Status = status; Evidence = evidence ?? ""; NextStep = status == FirstConnectStatus.Confirmed ? FirstConnectNextStep.None : nextStep;
            BeforeWrite = beforeWrite && status == FirstConnectStatus.Confirmed;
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
        public DateTimeOffset? CreatedUtc { get; }
        public DateTimeOffset? ToolsListedUtc { get; }
        // The AI session itself ended. A worker that lost TIA ("disconnected") leaves the session open.
        public bool Ended { get; }
        public FirstConnectSession(string sessionKey, string owner, string? mcpClient, bool mcpClientVerified, string? mcpSessionHash,
            DateTimeOffset? createdUtc, DateTimeOffset? toolsListedUtc, bool ended)
        {
            SessionKey = sessionKey; Owner = owner; McpClient = mcpClient; McpClientVerified = mcpClientVerified; McpSessionHash = mcpSessionHash;
            CreatedUtc = createdUtc; ToolsListedUtc = toolsListedUtc; Ended = ended;
        }

        public static FirstConnectSession FromSnapshot(JsonObject snapshot)
        {
            var participants = snapshot["participants"] as JsonObject;
            string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
            DateTimeOffset? Time(JsonNode? node) => DateTimeOffset.TryParse(Text(node), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                out var utc) ? utc : (DateTimeOffset?)null;
            bool verified = participants?["mcpClientVerified"] is JsonValue flag && flag.TryGetValue(out bool value) && value;
            // HostSession.Dispose records "session-ended"; "disconnect" and "worker-restart" describe the TIA worker, not the AI session.
            bool ended = Text(snapshot["endReason"]) == "session-ended";
            return new FirstConnectSession(Text(snapshot["sessionKey"]) ?? "", Text(snapshot["owner"]) ?? "", Text(participants?["mcpClient"]), verified,
                Text(participants?["mcpSessionHash"]), Time(snapshot["createdUtc"]), Time(participants?["toolsListedUtc"]), ended);
        }
    }

    public sealed class FirstConnectInput
    {
        public string ClientId { get; set; } = "";
        // The clientInfo names this client declares in initialize: an exact name, or a prefix written with a trailing '*'.
        // Matching ignores case and never matches a part of a name.
        public IReadOnlyList<string> ClientNames { get; set; } = Array.Empty<string>();
        // SHA-256 of the bytes the Workbench wrote (ClientConfigurationChange.WrittenSha256); null when no write is recorded.
        public string? WrittenSha256 { get; set; }
        // When the Workbench recorded that write.
        public DateTimeOffset? WrittenUtc { get; set; }
        // SHA-256 of the configuration file as it is now; null when the file is missing.
        public string? CurrentSha256 { get; set; }
        // Why the file could not be read now; stage 1 is then Unconfirmed with this as evidence.
        public string? CurrentReadError { get; set; }
        // The environment check "port" finding for the configured HTTP endpoint, when there is one.
        public EnvironmentFinding? PortFinding { get; set; }
        public IReadOnlyList<FirstConnectSession> Sessions { get; set; } = Array.Empty<FirstConnectSession>();
        public IReadOnlyList<JournalCall> Calls { get; set; } = Array.Empty<JournalCall>();
        // True for a tool whose category is READ (ToolTaxonomy). Without it no call counts as a read-only query.
        public Func<string, bool> IsReadTool { get; set; } = _ => false;
    }

    // Decides each stage only from recorded evidence: a hash match, a listening own service, a host session that names this client,
    // that session's tools/list stamp, and a successful READ call the journal attributes to that session's AI client.
    public static class FirstConnectEvaluator
    {
        private const string Succeeded = "succeeded";

        public static FirstConnectResult Evaluate(FirstConnectInput input, DateTimeOffset now)
        {
            var sessions = input.Sessions.Where(s => s.Owner == "mcp" && NameMatches(input.ClientNames, s.McpClient)).ToArray();
            // Sessions started after the recorded write decide; older ones are evidence only while there is no newer one.
            var current = sessions.Where(s => !Older(input, s)).ToArray();
            bool beforeWrite = current.Length == 0 && sessions.Length > 0;
            if (current.Length > 0) sessions = current;
            var config = ConfigWritten(input);
            var service = ServiceReachable(input, sessions);
            var session = SessionEstablished(input, sessions, service);
            var stages = new[] { config, service, session, ToolsListed(input, sessions), FirstRead(input, sessions) };
            if (beforeWrite) stages = stages.Select(s => s.Stage == FirstConnectStage.ConfigWritten ? s
                : new FirstConnectStageResult(s.Stage, s.Status, s.Evidence, s.NextStep, beforeWrite: true)).ToArray();
            return new FirstConnectResult(input.ClientId, stages, sessions.Length > 0 && sessions.All(s => s.McpClientVerified), now);
        }

        // An exact name, or a prefix written as "name*"; case is ignored.
        public static bool NameMatches(IReadOnlyList<string> names, string? client)
        {
            if (string.IsNullOrWhiteSpace(client)) return false;
            return names.Any(name => name.EndsWith("*", StringComparison.Ordinal)
                ? name.Length > 1 && client!.StartsWith(name.Substring(0, name.Length - 1), StringComparison.OrdinalIgnoreCase)
                : string.Equals(client, name, StringComparison.OrdinalIgnoreCase));
        }

        private static FirstConnectStageResult ConfigWritten(FirstConnectInput input)
        {
            const FirstConnectStage stage = FirstConnectStage.ConfigWritten;
            if (input.WrittenSha256 == null)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "No Workbench write is recorded.", FirstConnectNextStep.WriteConfig);
            if (input.CurrentReadError != null)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "The configuration file could not be read: " + input.CurrentReadError,
                    FirstConnectNextStep.RewriteConfig);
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

        private static FirstConnectStageResult SessionEstablished(FirstConnectInput input, FirstConnectSession[] sessions, FirstConnectStageResult service)
        {
            const FirstConnectStage stage = FirstConnectStage.SessionEstablished;
            if (sessions.Length > 0)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed, string.Join("\n", sessions.Select(s => Short(s) + " · " + s.McpClient
                    + (s.McpClientVerified ? "" : " (self-declared, unverified)") + BeforeWrite(input, s))), FirstConnectNextStep.None);
            // A service the client cannot reach rules out a session; the next step is the service's.
            return service.Status == FirstConnectStatus.Failed
                ? new FirstConnectStageResult(stage, FirstConnectStatus.Failed, service.Evidence, service.NextStep)
                : new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "", FirstConnectNextStep.RestartClient);
        }

        private static FirstConnectStageResult ToolsListed(FirstConnectInput input, FirstConnectSession[] sessions)
        {
            const FirstConnectStage stage = FirstConnectStage.ToolsListed;
            var listed = sessions.Where(s => s.ToolsListedUtc != null).OrderBy(s => s.ToolsListedUtc).FirstOrDefault();
            if (listed != null)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed,
                    Short(listed) + " read tools/list at " + listed.ToolsListedUtc!.Value.ToString("O", CultureInfo.InvariantCulture) + "."
                    + BeforeWrite(input, listed), FirstConnectNextStep.None);
            if (sessions.Length > 0 && sessions.All(s => s.Ended))
                return new FirstConnectStageResult(stage, FirstConnectStatus.Failed, "The session ended before its client read tools/list.",
                    FirstConnectNextStep.ReconnectClient);
            return new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "",
                sessions.Length == 0 ? FirstConnectNextStep.RestartClient : FirstConnectNextStep.ListTools);
        }

        private static FirstConnectStageResult FirstRead(FirstConnectInput input, FirstConnectSession[] sessions)
        {
            const FirstConnectStage stage = FirstConnectStage.FirstReadSucceeded;
            var bySession = new Dictionary<string, FirstConnectSession>(StringComparer.Ordinal);
            foreach (var session in sessions) if (session.McpSessionHash != null) bySession[session.McpSessionHash] = session;
            // Only the AI client's own READ-category calls of an attributed session count. Workbench calls in that session carry the same
            // hash, and an export or a compile is not a read-only query even when it changes nothing in the project.
            var reads = input.Calls.Where(c => bySession.ContainsKey(c.McpSession) && c.Actor == "mcp" && !c.IsWrite && c.Outcome.Length > 0
                && input.IsReadTool(c.Tool)).OrderBy(c => c.Time).ToArray();
            var success = reads.FirstOrDefault(c => c.Outcome == Succeeded);
            if (success != null)
                return new FirstConnectStageResult(stage, FirstConnectStatus.Confirmed, success.Tool + " succeeded at "
                    + success.Time.ToString("O", CultureInfo.InvariantCulture) + " (request " + success.RequestId + ")."
                    + BeforeWrite(input, bySession[success.McpSession]), FirstConnectNextStep.None);
            if (reads.Length > 0)
            {
                var last = reads[reads.Length - 1];
                return new FirstConnectStageResult(stage, FirstConnectStatus.Failed, last.Tool + ": " + last.Outcome
                    + (last.ErrorCode.Length > 0 ? " " + last.ErrorCode : "") + " (request " + last.RequestId + ").", FirstConnectNextStep.CheckFailedRead);
            }
            return new FirstConnectStageResult(stage, FirstConnectStatus.Unconfirmed, "",
                sessions.Length == 0 ? FirstConnectNextStep.RestartClient : FirstConnectNextStep.RunReadOnlyQuery);
        }

        // A session that started before the recorded write may still run with the configuration the write replaced.
        private static bool Older(FirstConnectInput input, FirstConnectSession session)
            => input.WrittenUtc is { } written && session.CreatedUtc is { } created && created < written;

        private static string BeforeWrite(FirstConnectInput input, FirstConnectSession session)
            => input.WrittenUtc is { } written && Older(input, session)
                ? " The session started before the recorded write (" + written.ToString("O", CultureInfo.InvariantCulture) + ")." : "";

        private static string Short(FirstConnectSession session)
            => session.SessionKey.Length > 8 ? session.SessionKey.Substring(0, 8) : session.SessionKey;
    }
}
