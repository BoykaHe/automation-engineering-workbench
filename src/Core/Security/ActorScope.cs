using System;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace TiaMcp.Core.Security
{
    // Set at the host transport boundary, never from tool arguments or client metadata.
    public sealed class ActorScope : IDisposable
    {
        public const string Mcp = "mcp";
        public const string Workbench = "workbench";
        private static readonly AsyncLocal<ActorScope?> Current = new AsyncLocal<ActorScope?>();
        private static readonly ConditionalWeakTable<object, SessionIdentity> Sessions = new ConditionalWeakTable<object, SessionIdentity>();
        private static readonly string AnonymousSession = Guid.NewGuid().ToString("N");
        private sealed class SessionIdentity { public readonly string Id = Guid.NewGuid().ToString("N"); }
        private readonly ActorScope? previous;
        private readonly string actor;
        private readonly string? session, operatorCallId, remoteAddress;
        private bool disposed;
        public static string Actor => Current.Value?.actor ?? Mcp;
        public static string? McpSession => Current.Value?.session;
        public static string? RemoteAddress => Current.Value?.remoteAddress;
        public static string? OperatorCallId => Current.Value?.operatorCallId;
        public static bool IsValid(string? value) => value == Mcp || value == Workbench;

        private ActorScope(string actor, string? session, string? operatorCallId, string? remoteAddress = null)
        {
            previous = Current.Value;
            this.remoteAddress = remoteAddress;
            this.actor = actor; this.session = session; this.operatorCallId = operatorCallId;
            Current.Value = this;
        }
        public static IDisposable EnterHttp(System.Net.IPAddress? peer) => new ActorScope(Mcp, null, null, peer?.ToString());

        // Nested bridge/batch calls retain the initiating transport and attached session.
        public static IDisposable EnterCall(string? mcpSessionId, object? transportSession = null)
            => new ActorScope(Actor, Current.Value?.session ?? HashSession(mcpSessionId
                ?? (transportSession == null ? AnonymousSession : Sessions.GetValue(transportSession, _ => new SessionIdentity()).Id)),
                OperatorCallId, RemoteAddress);
        public static IDisposable EnterWorkbench(string mcpSessionId, string? operatorCallId = null)
        {
            if (string.IsNullOrWhiteSpace(mcpSessionId)) throw new ArgumentException("A host session id is required.", nameof(mcpSessionId));
            if (operatorCallId != null && !Guid.TryParseExact(operatorCallId, "N", out _))
                throw new ArgumentException("An operator call id must be a 32-character GUID.", nameof(operatorCallId));
            return new ActorScope(Workbench, HashSession(mcpSessionId), operatorCallId);
        }
        // The mcpSession value the call journal records for calls of the MCP session with this id.
        public static string SessionHash(string mcpSessionId) => HashSession(mcpSessionId);
        private static string HashSession(string id)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(id))).Replace("-", "").ToLowerInvariant();
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; Current.Value = previous;
        }
    }
}
