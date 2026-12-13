using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using TiaMcp.Core.Security;

namespace TiaMcp.FoundationHost;

internal static class StdioHttpRelay
{
    private const string DiscoveryResponse = "Relay.DiscoveryResponse";

    // The SDK turns HTTP 400 into an exception and discards the original JSON-RPC error and request id.
    // Retain only this request's discovery response. The SDK still validates the HTTP status and protocol.
    private sealed class RelayHandler : HttpClientHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.BadRequest
                && request.Content is JsonContent { Value: JsonRpcRequest { Method: RequestMethods.ServerDiscover } probe }
                && response.Content.Headers.ContentType is { MediaType: string mediaType } contentType
                && mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    // The SDK compares this case-insensitive MIME type ordinally when reading protocol errors.
                    contentType.MediaType = "application/json";
                    probe.Context ??= new JsonRpcMessageContext();
                    probe.Context.Items ??= new Dictionary<string, object?>();
                    probe.Context.Items[DiscoveryResponse] = await response.Content.ReadAsStringAsync(cancellationToken);
                }
                catch { response.Dispose(); throw; }
            }
            return response;
        }
    }

    // The stdio side uses notifications for both eras. Modern HTTP cancels by closing just the matching POST.
    private sealed class Requests(ITransport transport, Func<JsonRpcMessage, Task> write, CancellationToken lifetime)
    {
        private readonly Dictionary<RequestId, CancellationTokenSource> active = [];
        private enum Protocol { Unknown, Legacy, Modern }
        private Protocol protocol;

        public async Task Forward(JsonRpcMessage message)
        {
            if (message is JsonRpcRequest request)
            {
                if (request.Method == "initialize") protocol = Protocol.Legacy;
                // A rejected discovery can be followed by initialize. An isolated bad _meta cannot switch a legacy session.
                if (protocol != Protocol.Legacy && request.Params?["_meta"]?[MetaKeys.ProtocolVersion]?.ToString() == "2026-07-28")
                {
                    protocol = Protocol.Modern;
                    await SendModern(request);
                    return;
                }
            }
            if (protocol == Protocol.Modern && message is JsonRpcNotification { Method: NotificationMethods.CancelledNotification } notification)
            {
                var cancel = notification.Params?.Deserialize<CancelledNotificationParams>(McpJsonUtilities.DefaultOptions);
                if (cancel != null)
                {
                    lock (active)
                        if (active.TryGetValue(cancel.RequestId, out var source)) source.Cancel();
                }
                return;
            }
            await transport.SendMessageAsync(message, lifetime);
        }

        private async Task SendModern(JsonRpcRequest request)
        {
            using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            lock (active) active.Add(request.Id, source);
            try { await transport.SendMessageAsync(request, source.Token); }
            catch (OperationCanceledException) when (source.IsCancellationRequested && !lifetime.IsCancellationRequested)
            {
                /* swallow(teardown): stdio cancellation closed only this POST, leaving other requests alive */
            }
            catch (UnsupportedProtocolVersionException rejection) when (request.Method == RequestMethods.ServerDiscover
                && request.Context?.Items?.TryGetValue(DiscoveryResponse, out var body) == true && body is string json
                && JsonSerializer.Deserialize<JsonRpcMessage>(json, McpJsonUtilities.DefaultOptions) is JsonRpcError error
                && error.Id == request.Id && error.Error.Code == (int)rejection.ErrorCode)
            {
                // The client decides whether to fall back to initialize. Never replay the probe or start a session here.
                await write(error);
            }
            finally { lock (active) active.Remove(request.Id); }
        }
    }

    internal static HttpClient CreateClient() => new(new RelayHandler {
        Proxy = new RemoteProxyPolicy(), UseProxy = true, AllowAutoRedirect = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    internal static async Task<int> Run(Uri endpoint, TextReader input, TextWriter output, HttpClient? client = null, CancellationToken token =
            default)
    {
        using var ownedClient = client == null ? CreateClient() : null;
        client ??= ownedClient!;
        // Keep transport logging disabled: HTTP failures must never echo headers or response bodies.
        await using var connector = new HttpClientTransport(new HttpClientTransportOptions {
            Endpoint = endpoint, TransportMode = HttpTransportMode.StreamableHttp, Name = "remote-relay"
        }, client, NullLoggerFactory.Instance, ownsHttpClient: false);
        await using var transport = await connector.ConnectAsync(token);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var writing = new SemaphoreSlim(1, 1);
        async Task Write(JsonRpcMessage message)
        {
            await writing.WaitAsync(lifetime.Token);
            try
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(message, McpJsonUtilities.DefaultOptions));
                await output.FlushAsync(lifetime.Token);
            }
            finally { writing.Release(); }
        }
        var requests = new Requests(transport, Write, lifetime.Token);
        var receive = Receive(transport, Write, lifetime.Token);
        var pending = new List<Task>();
        var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Send(JsonRpcMessage message)
        {
            try { await requests.Forward(message); }
            catch (Exception error) { failure.TrySetResult(error); throw; }
        }
        try
        {
            while (true)
            {
                var read = input.ReadLineAsync(lifetime.Token).AsTask();
                var completed = await Task.WhenAny(read, receive, failure.Task);
                if (completed == failure.Task) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(await failure.Task).Throw();
                if (completed == receive) { await receive; throw new IOException("Remote MCP transport closed."); }
                string? line = await read;
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                var message = JsonSerializer.Deserialize<JsonRpcMessage>(line, McpJsonUtilities.DefaultOptions)
                    ?? throw new JsonException("Expected a JSON-RPC message.");
                // An HTTP POST can remain open until the result arrives; keep reading cancellation, notifications and client replies.
                pending.RemoveAll(task => task.IsCompletedSuccessfully);
                var send = Send(message);
                pending.Add(send);
                // Notifications and replies receive an HTTP 202 immediately. Preserve their ordering (notably initialized)
                // while requests remain concurrent so a later cancellation or server-request reply can still pass through.
                if (message is not JsonRpcRequest) await send;
                var failed = pending.FirstOrDefault(task => task.IsFaulted);
                if (failed != null) await failed;
                if (receive.IsCompleted) await receive;
            }
            await Task.WhenAll(pending);
            await transport.DisposeAsync();
            await receive;
            return 0;
        }
        finally
        {
            lifetime.Cancel();
            try { await receive; }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) /* swallow(teardown): relay shutdown stops its background receive loop */ { }
        }
    }

    private static async Task Receive(ITransport transport, Func<JsonRpcMessage, Task> write, CancellationToken token)
    {
        try
        {
            await foreach (var message in transport.MessageReader.ReadAllAsync(token))
                await write(message);
        }
        catch (ClientTransportClosedException) /* swallow(teardown): the current SDK faults the reader on close where 0.3 completed it; Run reports the close */ { }
    }
}
