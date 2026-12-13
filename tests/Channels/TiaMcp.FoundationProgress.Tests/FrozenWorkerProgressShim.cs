using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.WorkerChannel;
using SdkMcpServer = global::ModelContextProtocol.Server.McpServer;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    // Native task continuations keep their existing thread ownership. Only queued
    // notification writes are pumped by the worker's owner while it waits.
    // MCP C# SDK 2.x: the server is an SDK server over this shim as its transport (it was an IMcpServer implementation on 0.3);
    // the owner-thread queueing and draining below are unchanged.
    internal sealed class WorkerProgressShim : ITransport, IDisposable
    {
        [ThreadStatic] private static WorkerProgressShim? current;
        private readonly WorkerProgressShim? previous;
        private readonly ChannelRequest request;
        private readonly bool enabled;
        private readonly ConcurrentQueue<JsonObject> notifications = new ConcurrentQueue<JsonObject>();
        private readonly AutoResetEvent changed = new AutoResetEvent(false);
        private int disposed;
        private readonly System.Threading.Channels.Channel<JsonRpcMessage> incoming = System.Threading.Channels.Channel.CreateUnbounded<JsonRpcMessage>();
        private readonly SdkMcpServer server;
        internal WorkerProgressShim(ChannelRequest request, bool enabled, IServiceProvider services)
        {
            this.request = request; this.enabled = enabled; previous = current; current = this;
            server = SdkMcpServer.Create(this, new McpServerOptions(), serviceProvider: services);
        }
        public string? SessionId => null;
        public System.Threading.Channels.ChannelReader<JsonRpcMessage> MessageReader => incoming.Reader;
        public Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
        {
            if (enabled && Volatile.Read(ref disposed) == 0 && message is JsonRpcNotification notification && notification.Method == "notifications/progress")
            {
                var payload = JsonSerializer.SerializeToNode(notification.Params, global::ModelContextProtocol.McpJsonUtilities.DefaultOptions)!.AsObject();
                payload.Remove("progressToken");
                notifications.Enqueue(payload); changed.Set();
            }
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() { incoming.Writer.TryComplete(); return default; }
        internal void Bind(MethodInfo method, object?[] values)
        {
            var context =
                new RequestContext<CallToolRequestParams>(server, new JsonRpcRequest { Method = "tools/call" }, JsonSerializer
                    .Deserialize<CallToolRequestParams>(enabled ? "{\"name\":\"worker\",\"_meta\":{\"progressToken\":\"worker\"}}" : "{\"name\":\"worker\"}")!);
            var parameters = method.GetParameters();
            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].ParameterType == typeof(SdkMcpServer)) values[i] = server;
                if (parameters[i].ParameterType == typeof(RequestContext<CallToolRequestParams>)) values[i] = context;
            }
        }
        private void Drain()
        {
            while (notifications.TryDequeue(out var payload))
            {
                double progress = (double?)payload["progress"] ?? (double?)payload["Progress"] ?? 0;
                double total = (double?)payload["total"] ?? (double?)payload["Total"] ?? 0;
                int percent = total > 0 ? (int)Math.Max(0, Math.Min(100, progress * 100 / total)) : 0;
                request.ReportProgress(percent, payload.ToJsonString());
            }
        }
        internal static bool Wait(Task task)
        {
            if (current == null) return false;
            while (!task.IsCompleted) { current.Drain(); current.changed.WaitOne(10); }
            current.Drain(); task.GetAwaiter().GetResult(); return true;
        }
        public void Dispose() { Interlocked.Exchange(ref disposed, 1); Drain(); current = previous; changed.Dispose(); }
    }
    public static partial class McpServer
    {
        static partial void WaitToolTask(Task task, ref bool waited) => waited = WorkerProgressShim.Wait(task);
    }
}
