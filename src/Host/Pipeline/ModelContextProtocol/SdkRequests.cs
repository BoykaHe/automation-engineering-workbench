using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace TiaMcp.McpSdk
{
    // The current MCP C# SDK (ADR 0058) builds RequestContext only from a server and a JSON-RPC request (the 3-argument constructor). The host
    // also invokes tools itself: foundation dispatch outside an MCP call (0.3: a null server) and the one-shot CLI command
    // (0.3: a proxy server object). Those requests use a detached server, which has no session, client or peer; a
    // notification sent to it is dropped. Tests use the same servers in place of the 0.3 proxy objects.
    internal static class SdkRequests
    {
        // Declared first: static initializers run in order and Detached needs it.
        private static readonly IServiceProvider EmptyServices = new ServiceCollection().BuildServiceProvider();

        // Stands for the null server: Peer() maps it back to null.
        internal static McpServer Detached { get; } = CreateDetached();

        // A distinct detached server, such as the one-shot CLI command's own transport, that ActorScope attributes the call to.
        internal static McpServer NewDetached() => CreateDetached();

        internal static RequestContext<CallToolRequestParams> ToolCall(McpServer? server, CallToolRequestParams parameters,
            JsonRpcRequest? jsonRpcRequest = null)
            => new(server ?? Detached, jsonRpcRequest ?? JsonRpc(RequestMethods.ToolsCall), parameters);

        internal static JsonRpcRequest JsonRpc(string method) => new() { Method = method };

        // The SDK reads RequestParams.ProgressToken from _meta. A forwarded request that carried only the caller's progress token
        // (0.3: ProgressToken = original.ProgressToken) carries it as the only _meta member.
        internal static JsonObject? ProgressMeta(RequestParams? original) => original?.ProgressToken is { } token
            ? new JsonObject { ["progressToken"] = JsonSerializer.SerializeToNode(token, McpJsonUtilities.DefaultOptions) }
            : null;

        // The server a caller attributes the call to: null for Detached, as for the null server before.
        internal static McpServer? Peer(this McpServer? server) => ReferenceEquals(server, Detached) ? null : server;

        // A server that is never run: its transport has no peer, so it has no session, client info or negotiated version.
        private static McpServer CreateDetached()
            => McpServer.Create(new DetachedTransport(), new McpServerOptions(), serviceProvider: EmptyServices);

        private sealed class DetachedTransport : ITransport
        {
            private readonly Channel<JsonRpcMessage> messages = Channel.CreateUnbounded<JsonRpcMessage>();
            public ChannelReader<JsonRpcMessage> MessageReader => messages.Reader;
            public string? SessionId => null;
            public Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() { messages.Writer.TryComplete(); return default; }
        }
    }
}
