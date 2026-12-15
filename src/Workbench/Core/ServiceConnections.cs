using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaOpenness.Core
{
    // One MCP host session as the host snapshot (HostSession.Snapshot) publishes it.
    public sealed class ServiceSession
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
        public ServiceSession(string sessionKey, string owner, string? mcpClient, bool mcpClientVerified, string? mcpSessionHash,
            DateTimeOffset? createdUtc, DateTimeOffset? toolsListedUtc, bool ended)
        {
            SessionKey = sessionKey; Owner = owner; McpClient = mcpClient; McpClientVerified = mcpClientVerified; McpSessionHash = mcpSessionHash;
            CreatedUtc = createdUtc; ToolsListedUtc = toolsListedUtc; Ended = ended;
        }

        public static ServiceSession FromSnapshot(JsonObject snapshot)
        {
            var participants = snapshot["participants"] as JsonObject;
            string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
            DateTimeOffset? Time(JsonNode? node) => DateTimeOffset.TryParse(Text(node), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                out var utc) ? utc : (DateTimeOffset?)null;
            bool verified = participants?["mcpClientVerified"] is JsonValue flag && flag.TryGetValue(out bool value) && value;
            // HostSession.Dispose records "session-ended"; "disconnect" and "worker-restart" describe the TIA worker, not the AI session.
            bool ended = Text(snapshot["endReason"]) == "session-ended";
            return new ServiceSession(Text(snapshot["sessionKey"]) ?? "", Text(snapshot["owner"]) ?? "", Text(participants?["mcpClient"]), verified,
                Text(participants?["mcpSessionHash"]), Time(snapshot["createdUtc"]), Time(participants?["toolsListedUtc"]), ended);
        }
    }

    // One AI client session of the service this Workbench runs, with the time of each thing it did. The name is what the client says
    // about itself; nothing verifies it.
    public sealed class ServiceConnection
    {
        public string SessionKey { get; }
        public string Client { get; }
        public DateTimeOffset? ConnectedUtc { get; }
        public DateTimeOffset? ToolsListedUtc { get; }
        // The first successful READ call that needed TIA Portal.
        public JournalCall? FirstRead { get; }
        // The last of these calls that did not succeed; null once one succeeded.
        public JournalCall? FailedRead { get; }
        // The newest of these calls, whatever its outcome: how the session stands now.
        public JournalCall? LatestRead { get; }
        public bool Failing => LatestRead != null && (LatestRead == FailedRead || LatestRead.Outcome != "succeeded");
        // When the client was last heard of: it connected, listed the tools or called one.
        public DateTimeOffset? LastActivityUtc { get; }
        public ServiceConnection(string sessionKey, string client, DateTimeOffset? connectedUtc, DateTimeOffset? toolsListedUtc, JournalCall? firstRead,
            JournalCall? failedRead, JournalCall? latestRead = null, DateTimeOffset? lastActivityUtc = null)
        {
            SessionKey = sessionKey; Client = client; ConnectedUtc = connectedUtc; ToolsListedUtc = toolsListedUtc;
            FirstRead = firstRead; FailedRead = firstRead == null ? failedRead : null;
            LatestRead = latestRead ?? FailedRead ?? FirstRead;
            LastActivityUtc = new[] { connectedUtc, toolsListedUtc, LatestRead?.Time, lastActivityUtc }.Max();
        }
    }

    // Connection evidence without client profiles (ADR 0061 D5): the caller gives the sessions of its own service only. Nothing is stored.
    public static class ServiceConnections
    {
        // known: the sessions as they were before. A read that was seen stays known while its session lives, even after the journal rotated.
        public static IReadOnlyList<ServiceConnection> Evaluate(IEnumerable<ServiceSession> sessions, IReadOnlyList<JournalCall> calls,
            Func<string, bool> readsTia, IEnumerable<ServiceConnection>? known = null)
        {
            var before = (known ?? Array.Empty<ServiceConnection>()).ToDictionary(c => c.SessionKey, StringComparer.Ordinal);
            return sessions.Where(s => s.Owner == "mcp" && !s.Ended && s.SessionKey.Length > 0).Select(s => {
                before.TryGetValue(s.SessionKey, out var previous);
                // Only the AI client's own reads from TIA Portal count. The Workbench's calls in that session carry the same hash, and help,
                // tool search or a catalogue answers without TIA Portal.
                var reads = s.McpSessionHash == null ? Array.Empty<JournalCall>() : calls.Where(c => c.McpSession == s.McpSessionHash
                    && c.Actor == "mcp" && !c.IsWrite && c.Outcome.Length > 0 && readsTia(c.Tool)).OrderBy(c => c.Time).ToArray();
                var last = calls.Where(c => s.McpSessionHash != null && c.McpSession == s.McpSessionHash && c.Actor == "mcp")
                    .Select(c => (DateTimeOffset?)c.Time).Append(previous?.LastActivityUtc).Max();
                return new ServiceConnection(s.SessionKey, s.McpClient ?? "", s.CreatedUtc, s.ToolsListedUtc,
                    previous?.FirstRead ?? reads.FirstOrDefault(c => c.Outcome == "succeeded"), reads.LastOrDefault(c => c.Outcome != "succeeded"),
                    reads.LastOrDefault() ?? previous?.LatestRead, last);
            }).OrderBy(c => c.ConnectedUtc).ToArray();
        }
    }
}
