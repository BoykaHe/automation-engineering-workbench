using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaOpenness.Core
{
    // One AI client session of the service this Workbench runs, with the time of each thing it did. The name is what the client says
    // about itself; nothing verifies it.
    public sealed class ServiceConnection
    {
        public string SessionKey { get; }
        public string Client { get; }
        public DateTimeOffset? ConnectedUtc { get; }
        public DateTimeOffset? ToolsListedUtc { get; }
        public JournalCall? FirstRead { get; }
        // The last READ call that did not succeed; null once one succeeded.
        public JournalCall? FailedRead { get; }
        public ServiceConnection(string sessionKey, string client, DateTimeOffset? connectedUtc, DateTimeOffset? toolsListedUtc, JournalCall? firstRead,
            JournalCall? failedRead)
        {
            SessionKey = sessionKey; Client = client; ConnectedUtc = connectedUtc; ToolsListedUtc = toolsListedUtc;
            FirstRead = firstRead; FailedRead = firstRead == null ? failedRead : null;
        }
    }

    // Connection evidence without client profiles (ADR 0061 D5): the caller gives the sessions of its own service only. Nothing is stored.
    public static class ServiceConnections
    {
        // known: the sessions as they were before. A read that was seen stays known while its session lives, even after the journal rotated.
        public static IReadOnlyList<ServiceConnection> Evaluate(IEnumerable<FirstConnectSession> sessions, IReadOnlyList<JournalCall> calls,
            Func<string, bool> isReadTool, IEnumerable<ServiceConnection>? known = null)
        {
            var before = (known ?? Array.Empty<ServiceConnection>()).ToDictionary(c => c.SessionKey, StringComparer.Ordinal);
            return sessions.Where(s => s.Owner == "mcp" && !s.Ended && s.SessionKey.Length > 0).Select(s => {
                before.TryGetValue(s.SessionKey, out var previous);
                // Only the AI client's own READ-category calls count: the Workbench's calls in that session carry the same hash, and an
                // export or a compile is not a read even when it changes nothing in the project.
                var reads = s.McpSessionHash == null ? Array.Empty<JournalCall>() : calls.Where(c => c.McpSession == s.McpSessionHash
                    && c.Actor == "mcp" && !c.IsWrite && c.Outcome.Length > 0 && isReadTool(c.Tool)).OrderBy(c => c.Time).ToArray();
                return new ServiceConnection(s.SessionKey, s.McpClient ?? "", s.CreatedUtc, s.ToolsListedUtc,
                    previous?.FirstRead ?? reads.FirstOrDefault(c => c.Outcome == "succeeded"), reads.LastOrDefault(c => c.Outcome != "succeeded"));
            }).OrderBy(c => c.ConnectedUtc).ToArray();
        }
    }
}
