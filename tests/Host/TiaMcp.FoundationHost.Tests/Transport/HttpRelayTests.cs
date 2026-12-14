using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;
using Xunit.Abstractions;
using Relay = TiaMcp.FoundationHost.StdioHttpRelay;
using Policy = TiaMcp.Core.Security.RemoteProxyPolicy;

public sealed class HttpRelayTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("127.0.0.1", true)][InlineData("127.22.3.4", true)][InlineData("10.0.0.1", true)]
    [InlineData("172.16.0.1", true)][InlineData("172.31.255.254", true)][InlineData("172.15.1.1", false)]
    [InlineData("172.32.1.1", false)][InlineData("192.168.1.1", true)][InlineData("169.254.3.4", true)]
    [InlineData("192.0.2.1", false)][InlineData("169.253.3.4", false)][InlineData("::1", true)]
    [InlineData("fc00::1", true)][InlineData("fdff::1", true)][InlineData("fe80::1", true)]
    [InlineData("febf::1", true)][InlineData("fec0::1", false)][InlineData("2001:db8::1", false)]
    [InlineData("::ffff:192.168.1.1", true)][InlineData("::ffff:192.0.2.1", false)]
    public void Address_ranges_have_exact_boundaries(string address, bool expected)
        => Assert.Equal(expected, Policy.PrivateAddress(IPAddress.Parse(address)));

    [Fact]
    public void Private_hosts_bypass_even_a_capturing_proxy_and_public_hosts_follow_environment()
    {
        var env = new Dictionary<string, string> { ["HTTP_PROXY"] = "http://127.0.0.1:7897", ["HTTPS_PROXY"] = "http://127.0.0.1:7898", ["NO_PROXY"] = "localhost,127.0.0.1,::1,.local,.example.test,public.test:8443" };
        var policy = new Policy(name => env.GetValueOrDefault(name), new WebProxy("http://127.0.0.1:7899"),
            name => name == "vm.test" ? [IPAddress.Parse("192.168.1.1")] : [IPAddress.Parse("192.0.2.1")]);
        foreach (string host in new[] { "127.0.0.1", "192.168.1.1", "vm.test", "localhost", "[fd00::1]", "[fe80::1]" })
        {
            var uri = new Uri("http://" + host + ":8765/mcp");
            Assert.True(policy.IsBypassed(uri)); Assert.Equal(uri, policy.GetProxy(uri));
        }
        Assert.Equal(new Uri(env["HTTP_PROXY"]), policy.GetProxy(new Uri("http://public.test/mcp")));
        Assert.Equal(new Uri(env["HTTPS_PROXY"]), policy.GetProxy(new Uri("https://public.test/mcp")));
        foreach (string url in new[] { "http://x.local/mcp", "http://sub.example.test/mcp", "http://example.test/mcp", "https://public.test:8443/mcp" })
            Assert.True(policy.IsBypassed(new Uri(url)));
        Assert.False(policy.IsBypassed(new Uri("http://badexample.test/mcp")));
        env["NO_PROXY"] = "*"; Assert.True(policy.IsBypassed(new Uri("http://public.test/mcp")));
        env.Clear(); Assert.Equal(new Uri("http://127.0.0.1:7899"), policy.GetProxy(new Uri("http://public.test/mcp")));
    }

    [Fact]
    public void Proxy_credentials_are_resolved_without_exposing_them_in_diagnostics()
    {
        var policy = new Policy(name => name == "HTTPS_PROXY" ? "http://user:synthetic%2Dpassword@127.0.0.1:7897" : null,
            new WebProxy(), _ => [IPAddress.Parse("192.0.2.1")]);
        var credentials = policy.Credentials!.GetCredential(new Uri("http://127.0.0.1:7897"), "Basic");
        Assert.NotNull(credentials); Assert.Equal("user", credentials.UserName); Assert.Equal("synthetic-password", credentials.Password);
    }

    [Fact]
    public async Task Relay_preserves_sessions_notifications_cancellation_errors_and_large_paged_results()
    {
        await using var fake = await FakeEndpoint.Start();
        var input = new Input(); var output = new Output();
        using var client = Relay.CreateClient();
        var run = Relay.Run(fake.Endpoint, input, output, client);
        await input.Send(Initialize);
        Assert.Equal("2025-03-26", (string?)(await output.Read())["result"]?["protocolVersion"]);
        await input.Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        await input.Send("{\"jsonrpc\":\"2.0\",\"id\":\"large\",\"method\":\"tools/call\",\"params\":{\"name\":\"large\",\"arguments\":{\"cursor\":\"page-2\"}}}");
        var progress = await output.Read(); Assert.Equal("notifications/progress", (string?)progress["method"]);
        var large = await output.Read();
        Assert.Equal("large", (string?)large["id"]); Assert.Equal(new string('x', 2 * 1024 * 1024), (string?)large["result"]?["content"]?[0]?["text"]);
        Assert.Equal("page-3", (string?)large["result"]?["nextCursor"]);
        Assert.Contains(fake.Messages, m => (string?)m["params"]?["arguments"]?["cursor"] == "page-2");
        await input.Send("{\"jsonrpc\":\"2.0\",\"id\":\"client-request\",\"method\":\"tools/call\",\"params\":{\"name\":\"server-request\"}}");
        var serverRequest = await output.Read(); Assert.Equal("sampling/createMessage", (string?)serverRequest["method"]);
        await input.Send("{\"jsonrpc\":\"2.0\",\"id\":\"server-request\",\"result\":{\"role\":\"assistant\",\"content\":{\"type\":\"text\",\"text\":\"fixture reply\"},\"model\":\"fixture\"}}");
        Assert.Equal("client-request", (string?)(await output.Read())["id"]);
        await input.Send("{\"jsonrpc\":\"2.0\",\"id\":\"pending\",\"method\":\"tools/call\",\"params\":{\"name\":\"pending\"}}");
        await fake.Pending.Task;
        await input.Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":\"pending\",\"reason\":\"client cancelled\"}}");
        var cancelled = await output.Read(); Assert.Equal(-32800, (int?)cancelled["error"]?["code"]);
        Assert.Equal("client cancelled", (string?)cancelled["error"]?["data"]?["reason"]);
        input.Close(); Assert.Equal(0, await run);
        Assert.Contains(fake.Messages, m => (string?)m["method"] == "notifications/initialized");
        Assert.Contains(fake.Messages, m => (string?)m["method"] == "notifications/cancelled");
        Assert.All(fake.SessionHeaders, value => Assert.Equal("relay-fixture-session", value));
    }

    [Fact]
    public async Task Relay_receives_standalone_server_notifications_from_the_session_GET_stream()
    {
        await using var fake = await FakeEndpoint.Start(true);
        var input = new Input(); var output = new Output();
        var run = Relay.Run(fake.Endpoint, input, output);
        await input.Send(Initialize); Assert.Equal(1, (int?)(await output.Read())["id"]);
        await input.Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        await fake.GetConnected.Task;
        await fake.Notifications.Writer.WriteAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/resources/list_changed\"}");
        Assert.Equal("notifications/resources/list_changed", (string?)(await output.Read())["method"]);
        input.Close(); Assert.Equal(0, await run);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task Bundled_relay_command_connects_key_free_and_reports_unreachable_endpoint(bool reject)
    {
        await using var fake = await FakeEndpoint.Start(reject: reject);
        string root = TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        string data = Path.Combine(root, "bin-build", "relay-tests", Guid.NewGuid().ToString("N"));
        string executable = Path.Combine(root, TiaMcp.Tests.Shared.TestPaths.ProjectOutput("TiaMcp.FoundationHost", "Release"),
            "TiaMcp.FoundationHost.exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "--bundle-root", root, "--relay", fake.Endpoint.AbsoluteUri }) start.ArgumentList.Add(argument);
        start.Environment["TIA_MCP_DATA_DIRECTORY"] = data;
        start.Environment["HTTP_PROXY"] = "http://127.0.0.1:1"; start.Environment["HTTPS_PROXY"] = "http://127.0.0.1:1";
        start.Environment["NO_PROXY"] = "";
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardInput.WriteLineAsync(Initialize); await process.StandardInput.FlushAsync();
            string? reply = await process.StandardOutput.ReadLineAsync();
            if (!reject)
            {
                Assert.True(reply != null, process.HasExited ? await errors : "Relay closed stdout before initialization.");
                Assert.Equal(1, (int?)JsonNode.Parse(reply!)?["id"]);
            }
            process.StandardInput.Close();
            _ = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            string diagnostics = await errors;
            Assert.Equal(reject ? 2 : 0, process.ExitCode);
            if (reject) { Assert.Contains("RELAY_CONNECTION_FAILED", diagnostics); Assert.Equal(1, fake.Attempts); }
        }
        finally
        {
            if (!process.HasExited)
            {
                string image = process.MainModule!.FileName;
                Assert.Equal(Path.GetFullPath(executable), Path.GetFullPath(image), ignoreCase: true);
                Assert.StartsWith(root + Path.DirectorySeparatorChar, image, StringComparison.OrdinalIgnoreCase);
                process.Kill(); await process.WaitForExitAsync();
            }
            TiaMcp.Tests.Shared.TestPaths.DeleteDirectoryBestEffort(data);
        }
    }

    [Fact]
    public async Task Report_direct_HTTP_and_resident_relay_timing_without_load_sensitive_assertions()
    {
        await using var fake = await FakeEndpoint.Start();
        using var direct = Relay.CreateClient();
        direct.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        async Task Direct(string message)
        {
            using var body = new StringContent(message, Encoding.UTF8, "application/json");
            using var response = await direct.PostAsync(fake.Endpoint, body); response.EnsureSuccessStatusCode();
            Assert.NotNull(JsonNode.Parse(await response.Content.ReadAsStringAsync()));
        }
        var timer = Stopwatch.StartNew(); await Direct(Initialize); double directSession = timer.Elapsed.TotalMilliseconds;
        direct.DefaultRequestHeaders.Add("Mcp-Session-Id", "relay-fixture-session");
        var input = new Input(); var result = new Output();
        timer.Restart(); var run = Relay.Run(fake.Endpoint, input, result);
        await input.Send(Initialize); await result.Read(); double relaySession = timer.Elapsed.TotalMilliseconds;
        const string ping = "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}";
        for (int i = 0; i < 8; i++) { await Direct(ping); await input.Send(ping); await result.Read(); }
        const int count = 32;
        timer.Restart(); for (int i = 0; i < count; i++) await Direct(ping);
        double before = timer.Elapsed.TotalMilliseconds / count;
        timer.Restart(); for (int i = 0; i < count; i++) { await input.Send(ping); await result.Read(); }
        double after = timer.Elapsed.TotalMilliseconds / count;
        output.WriteLine($"Loopback fake HTTP, {count} warmed sequential pings: direct={before:F3} ms/call; relay={after:F3} ms/call. Initialize: direct={directSession:F3} ms; resident relay={relaySession:F3} ms. No timing assertion; CPU load is uncontrolled; process startup and Siemens work are excluded.");
        input.Close(); Assert.Equal(0, await run);
    }

    [Fact]
    public async Task Http_host_starts_key_free_without_a_command_line_key()
    {
        string root = TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        string data = Path.Combine(root, "bin-build", "relay-tests", Guid.NewGuid().ToString("N"));
        string executable = Path.Combine(root, TiaMcp.Tests.Shared.TestPaths.ProjectOutput("TiaMcp.FoundationHost", "Release"),
            "TiaMcp.FoundationHost.exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "--bundle-root", root, "--release-key", "21", "--transport", "http", "--http-prefix", "http://127.0.0.1:8765/", "--offline", "--catalog" }) start.ArgumentList.Add(argument);
        start.Environment["TIA_MCP_DATA_DIRECTORY"] = data;
        try
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            string catalog = await output;
            Assert.Equal("21", (string?)JsonNode.Parse(catalog)?["releaseKey"]);
        }
        finally { TiaMcp.Tests.Shared.TestPaths.DeleteDirectoryBestEffort(data); }
    }

    private const string Modern = "2026-07-28";
    private const string Session = "relay-legacy-session";
    private const string Meta = """
        {"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{},
         "io.modelcontextprotocol/clientInfo":{"name":"relay-fixture","version":"1"}}
        """;
    private const string VersionError = """
        {"code":-32022,"message":"Use the initialize handshake.","data":{"requested":"2026-07-28",
         "supported":["2024-11-05","2025-03-26","2025-06-18","2025-11-25"],"detail":{"n":9007199254740993}}}
        """;
    private const string ToolError = """
        {"code":-32602,"message":"Invalid tool parameter.","data":{"path":["arguments","cursor"],"reason":"missing"}}
        """;
    private const string ToolList = """
        {"tools":[{"name":"echo","inputSchema":{"type":"object","properties":{"text":{"type":"string"}}}}]}
        """;
    private const string Echo = """{"content":[{"type":"text","text":"ok"}]}""";

    private static JsonObject Request(JsonNode id, string method, bool modern, string? name = null)
    {
        var parameters = new JsonObject();
        if (modern) parameters["_meta"] = JsonNode.Parse(Meta);
        if (name != null)
        {
            parameters["name"] = name;
            parameters["arguments"] = new JsonObject { ["text"] = "body only" };
        }
        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
    }

    private static JsonObject Result(string json, bool modern, bool cacheable = false)
    {
        var result = JsonNode.Parse(json)!.AsObject();
        if (modern)
        {
            result["resultType"] = "complete";
            result["_meta"] = JsonNode.Parse("""{"io.modelcontextprotocol/serverInfo":{"name":"relay-fake","version":"1"}}""");
            if (cacheable) { result["ttlMs"] = 0; result["cacheScope"] = "private"; }
        }
        return result;
    }

    [Theory]
    [InlineData("2025-06-18")]
    [InlineData("2025-11-25")]
    [InlineData(Modern)]
    public async Task Relay_preserves_version_headers_body_order_results_and_protocol_errors(string version)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        bool modern = version == Modern;
        await using var remote = await ProtocolEndpoint.Start();
        var input = new Input(); var output = new Output();
        var run = Relay.Run(remote.Uri, input, output, token: limit.Token);
        var expected = new List<JsonNode>();
        async Task RoundTrip(JsonNode request, JsonNode response, string field = "result")
        {
            expected.Add(request);
            await input.Send(request.ToJsonString());
            var reply = await output.Read().WaitAsync(limit.Token);
            Assert.Equal("2.0", (string?)reply["jsonrpc"]);
            Assert.True(JsonNode.DeepEquals(request["id"], reply["id"]));
            Assert.True(JsonNode.DeepEquals(response, reply[field]), reply.ToJsonString());
        }

        if (modern)
            await RoundTrip(Request(1, "server/discover", true), Result(ProtocolEndpoint.Discovery, true, true));
        else
        {
            var initialize = JsonNode.Parse(Initialize)!;
            initialize["params"]!["protocolVersion"] = version;
            await RoundTrip(initialize, ProtocolEndpoint.Initialized(version));
            var ready = JsonNode.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")!;
            expected.Add(ready);
            await input.Send(ready.ToJsonString());
        }
        await RoundTrip(Request(2, "tools/list", modern), Result(ToolList, modern, true));
        await RoundTrip(Request(3, "tools/call", modern, "echo"), Result(Echo, modern));
        await RoundTrip(Request(4, "tools/call", modern, "invalid"), JsonNode.Parse(ToolError)!, "error");
        if (!modern)
        {
            var pending = Request("waiting", "tools/call", false, "wait");
            expected.Add(pending);
            await input.Send(pending.ToJsonString());
            await remote.Started.Task.WaitAsync(limit.Token);
            var cancel = JsonNode.Parse("""
                {"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"waiting","reason":"stop now"}}
                """)!;
            expected.Add(cancel);
            await input.Send(cancel.ToJsonString());
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ProtocolEndpoint.Cancelled), await output.Read().WaitAsync(limit.Token)));
            Assert.False(remote.Aborted.Task.IsCompleted);
        }
        input.Close();
        Assert.Equal(0, await run.WaitAsync(limit.Token));
        var posts = remote.Trace.Where(r => r.Verb == "POST").ToArray();
        Assert.Equal(expected.Count, posts.Length);
        for (int index = 0; index < posts.Length; index++)
        {
            var post = posts[index];
            Assert.True(JsonNode.DeepEquals(expected[index], post.Body), post.Body?.ToJsonString());
            Assert.Equal((string?)expected[index]["method"], post.Headers["Mcp-Method"]);
            Assert.Equal((string?)expected[index]["params"]?["name"], post.Headers.GetValueOrDefault("Mcp-Name"));
            Assert.DoesNotContain(post.Headers.Keys, name => name.StartsWith("Mcp-Param-", StringComparison.OrdinalIgnoreCase));
        }
        if (modern) Assert.All(remote.Trace, r => Assert.Equal("POST", r.Verb));
        else
        {
            Assert.Single(remote.Trace, r => r.Verb == "GET");
            Assert.Single(remote.Trace, r => r.Verb == "DELETE");
        }
        Assert.All(remote.Trace, r =>
        {
            bool initialize = (string?)r.Body?["method"] == "initialize";
            Assert.Equal(initialize ? null : version, r.Headers.GetValueOrDefault("MCP-Protocol-Version"));
            Assert.Equal(initialize || modern ? null : Session, r.Headers.GetValueOrDefault("Mcp-Session-Id"));
        });
    }

    [Fact]
    public async Task Modern_cancellation_closes_only_the_selected_POST_even_with_two_similarly_named_ids()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var remote = await ProtocolEndpoint.Start();
        var input = new Input(); var output = new Output();
        var run = Relay.Run(remote.Uri, input, output, token: limit.Token);
        await input.Send(Request(1, "server/discover", true).ToJsonString());
        Assert.Equal(1, (int?)(await output.Read().WaitAsync(limit.Token))["id"]);
        await input.Send(Request(7, "tools/call", true, "wait").ToJsonString());
        await remote.Started.Task.WaitAsync(limit.Token);
        await input.Send(Request("7", "tools/call", true, "other").ToJsonString());
        await remote.OtherStarted.Task.WaitAsync(limit.Token);
        const string cancel = """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":7,"reason":"stop"}}""";
        await input.Send(cancel);
        await remote.Aborted.Task.WaitAsync(limit.Token);
        Assert.False(remote.OtherAborted.Task.IsCompleted);
        remote.Release.TrySetResult();
        var reply = await output.Read().WaitAsync(limit.Token);
        Assert.Equal("7", (string?)reply["id"]);
        Assert.True(JsonNode.DeepEquals(Result(Echo, true), reply["result"]));
        await input.Send(cancel); // Late cancellation must not escape as a separate HTTP POST.
        await input.Send(Request(8, "tools/call", true, "echo").ToJsonString());
        Assert.Equal(8, (int?)(await output.Read().WaitAsync(limit.Token))["id"]);
        input.Close();
        Assert.Equal(0, await run.WaitAsync(limit.Token));
        Assert.Equal(new[] { "server/discover", "tools/call", "tools/call", "tools/call" },
            remote.Trace.Select(r => (string?)r.Body?["method"]));
        Assert.False(remote.OtherAborted.Task.IsCompleted);
    }

    [Theory]
    [InlineData(true, -32022)]
    [InlineData(false, -32602)]
    public async Task Discovery_rejects_unrelated_HTTP_errors_without_stdout_or_replay(bool mismatchedId, int code)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var remote = await ProtocolEndpoint.Start(stateful: true);
        remote.DiscoveryErrorId = mismatchedId ? "someone-else" : "probe";
        remote.DiscoveryError = code == -32022 ? VersionError : ToolError;
        var input = new Input(); using var output = new StringWriter();
        var run = Relay.Run(remote.Uri, input, output, token: limit.Token);
        await input.Send(Request("probe", "server/discover", true).ToJsonString());
        input.Close();
        var failure = await Assert.ThrowsAnyAsync<ModelContextProtocol.McpProtocolException>(() => run.WaitAsync(limit.Token));
        Assert.Equal(code, (int)failure.ErrorCode);
        Assert.Empty(output.ToString());
        Assert.Equal("probe", (string?)Assert.Single(remote.Trace).Body?["id"]);
    }

    [Fact]
    public async Task Modern_metadata_on_one_invalid_legacy_request_cannot_disable_legacy_cancellation()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var remote = await ProtocolEndpoint.Start();
        var input = new Input(); var output = new Output();
        var run = Relay.Run(remote.Uri, input, output, token: limit.Token);
        await input.Send(Initialize);
        Assert.Equal("2025-03-26", (string?)(await output.Read().WaitAsync(limit.Token))["result"]?["protocolVersion"]);
        await input.Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await input.Send(Request(2, "tools/call", true, "invalid").ToJsonString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ToolError), (await output.Read().WaitAsync(limit.Token))["error"]));
        await input.Send(Request("waiting", "tools/call", false, "wait").ToJsonString());
        await remote.Started.Task.WaitAsync(limit.Token);
        await input.Send("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"waiting","reason":"stop now"}}""");
        var read = output.Read();
        Assert.Same(read, await Task.WhenAny(read, remote.Aborted.Task).WaitAsync(limit.Token));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ProtocolEndpoint.Cancelled), await read));
        input.Close();
        Assert.Equal(0, await run.WaitAsync(limit.Token));
        var cancel = Assert.Single(remote.Trace, r => (string?)r.Body?["method"] == "notifications/cancelled");
        Assert.Equal("waiting", (string?)cancel.Body?["params"]?["requestId"]);
        Assert.Equal(Session, cancel.Headers["Mcp-Session-Id"]);
        Assert.Equal("2025-03-26", cancel.Headers["MCP-Protocol-Version"]);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("Application/JSON")]
    public async Task Stateful_discovery_rejection_returns_the_original_protocol_error_without_automatic_replay(string mediaType)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var remote = await ProtocolEndpoint.Start(stateful: true);
        remote.DiscoveryMediaType = mediaType;
        var input = new Input(); var output = new Output();
        var run = Relay.Run(remote.Uri, input, output, token: limit.Token);
        await input.Send(Request("probe", "server/discover", true).ToJsonString());
        input.Close();
        Assert.Equal(0, await run.WaitAsync(limit.Token));
        var error = await output.Read().WaitAsync(limit.Token);
        Assert.Equal("probe", (string?)error["id"]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(VersionError), error["error"]));
        Assert.Equal("server/discover", (string?)Assert.Single(remote.Trace).Body?["method"]);
    }

    [Fact]
    public async Task Sdk_client_decides_to_fall_back_to_initialize_after_stateful_discovery_rejection()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var remote = await ProtocolEndpoint.Start(stateful: true);
        var requests = new Pipe(); var responses = new Pipe();
        using var input = new StreamReader(requests.Reader.AsStream());
        using var output = new StreamWriter(responses.Writer.AsStream(), new UTF8Encoding(false));
        using var writer = requests.Writer.AsStream(); using var reader = responses.Reader.AsStream();
        var run = Relay.Run(remote.Uri, input, output, token: limit.Token);
        await using (var client = await McpClient.CreateAsync(new StreamClientTransport(writer, reader), cancellationToken: limit.Token))
        {
            Assert.Equal("2025-11-25", client.NegotiatedProtocolVersion);
            Assert.Equal("echo", Assert.Single(await client.ListToolsAsync(cancellationToken: limit.Token)).Name);
        }
        writer.Close();
        Assert.Equal(0, await run.WaitAsync(limit.Token));
        var posts = remote.Trace.Where(r => r.Verb == "POST").ToArray();
        Assert.Equal(new[] { "server/discover", "initialize", "notifications/initialized", "tools/list" },
            posts.Select(r => r.Headers["Mcp-Method"]));
        Assert.Equal(Modern, posts[0].Headers["MCP-Protocol-Version"]);
        Assert.DoesNotContain("Mcp-Session-Id", posts[0].Headers.Keys);
        Assert.Equal("2025-11-25", (string?)posts[1].Body?["params"]?["protocolVersion"]);
        Assert.DoesNotContain("Mcp-Session-Id", posts[1].Headers.Keys);
        Assert.DoesNotContain("MCP-Protocol-Version", posts[1].Headers.Keys);
        Assert.All(posts.Skip(2), r =>
        {
            Assert.Equal(Session, r.Headers["Mcp-Session-Id"]);
            Assert.Equal("2025-11-25", r.Headers["MCP-Protocol-Version"]);
        });
    }

    private sealed class ProtocolEndpoint(WebApplication app, Uri uri, bool stateful) : IAsyncDisposable
    {
        internal const string Discovery = """{"supportedVersions":["2026-07-28"],"capabilities":{"tools":{}}}""";
        internal const string Cancelled = """
            {"jsonrpc":"2.0","id":"waiting","error":{"code":-32800,"message":"Cancelled","data":{"reason":"stop now"}}}
            """;
        internal Uri Uri => uri;
        internal string? DiscoveryErrorId;
        internal string DiscoveryError = VersionError;
        internal string DiscoveryMediaType = "application/json";
        internal readonly ConcurrentQueue<(string Verb, Dictionary<string, string> Headers, JsonNode? Body)> Trace = new();
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource OtherStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource OtherAborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal static async Task<ProtocolEndpoint> Start(bool stateful = false)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
            var app = builder.Build();
            ProtocolEndpoint? endpoint = null;
            app.Map("/mcp", context => endpoint!.Handle(context));
            await app.StartAsync();
            endpoint = new ProtocolEndpoint(app, new Uri(app.Urls.Single() + "/mcp"), stateful);
            return endpoint;
        }

        internal static JsonObject Initialized(string version) => new()
        {
            ["protocolVersion"] = version, ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
            ["serverInfo"] = new JsonObject { ["name"] = "relay-fake", ["version"] = "1" }
        };

        private async Task Handle(HttpContext context)
        {
            var request = context.Request;
            var response = context.Response;
            var body = request.Method == "POST" ? await JsonNode.ParseAsync(request.Body) : null;
            Trace.Enqueue((request.Method, request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(),
                StringComparer.OrdinalIgnoreCase), body));
            if (body == null) { response.StatusCode = request.Method == "DELETE" ? 200 : 405; return; }
            string? method = (string?)body["method"];
            if (body["id"] == null)
            {
                if (method == "notifications/cancelled" && body["params"]?["requestId"]?.ToString() == "waiting")
                    Release.TrySetResult();
                response.StatusCode = 202;
                return;
            }
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = body["id"]!.DeepClone() };
            bool modern = request.Headers["MCP-Protocol-Version"] == Modern;
            switch (method)
            {
                case "initialize":
                    response.Headers["Mcp-Session-Id"] = Session;
                    reply["result"] = Initialized(body["params"]!["protocolVersion"]!.GetValue<string>());
                    break;
                case "server/discover" when stateful:
                    response.StatusCode = 400;
                    if (DiscoveryErrorId != null) reply["id"] = DiscoveryErrorId;
                    reply["error"] = JsonNode.Parse(DiscoveryError);
                    response.ContentType = DiscoveryMediaType;
                    await response.WriteAsync(reply.ToJsonString());
                    return;
                case "server/discover":
                    reply["result"] = Result(Discovery, true, true);
                    break;
                case "tools/list":
                    reply["result"] = Result(ToolList, modern, true);
                    break;
                case "tools/call":
                    string? name = (string?)body["params"]?["name"];
                    if (name is "wait" or "other")
                    {
                        response.ContentType = "text/event-stream";
                        await response.WriteAsync(": ready\n\n");
                        await response.Body.FlushAsync();
                        (name == "wait" ? Started : OtherStarted).TrySetResult();
                        try { await Release.Task.WaitAsync(context.RequestAborted); }
                        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                        {
                            (name == "wait" ? Aborted : OtherAborted).TrySetResult();
                            return;
                        }
                        reply["result"] = Result(Echo, modern);
                        await response.WriteAsync("event: message\ndata: " + (modern ? reply.ToJsonString() : Cancelled) + "\n\n");
                        return;
                    }
                    if (name == "invalid") reply["error"] = JsonNode.Parse(ToolError);
                    else reply["result"] = Result(Echo, modern);
                    break;
            }
            response.ContentType = "application/json";
            await response.WriteAsync(reply.ToJsonString());
        }

        public async ValueTask DisposeAsync()
        {
            Release.TrySetResult();
            await app.DisposeAsync();
        }
    }

    private const string Initialize = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"relay-fixture\",\"version\":\"1\"}}}";
    private sealed class Input : TextReader
    {
        private readonly Channel<string> lines = Channel.CreateUnbounded<string>();
        internal ValueTask Send(string line) => lines.Writer.WriteAsync(line);
        public override void Close() => lines.Writer.Complete();
        public override async ValueTask<string?> ReadLineAsync(CancellationToken token)
            => await lines.Reader.WaitToReadAsync(token) ? await lines.Reader.ReadAsync(token) : null;
    }
    private sealed class Output : StringWriter
    {
        private readonly Channel<string> lines = Channel.CreateUnbounded<string>();
        public override Task WriteLineAsync(string? value) { lines.Writer.TryWrite(value!); return Task.CompletedTask; }
        internal async Task<JsonNode> Read() => JsonNode.Parse(await lines.Reader.ReadAsync())!;
    }

    private sealed class FakeEndpoint(WebApplication app, Uri endpoint, bool standaloneNotifications, bool reject) : IAsyncDisposable
    {
        internal Uri Endpoint => endpoint;
        internal readonly ConcurrentBag<JsonNode> Messages = [];
        internal readonly ConcurrentBag<string> SessionHeaders = [];
        internal readonly TaskCompletionSource Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource GetConnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly Channel<string> Notifications = Channel.CreateUnbounded<string>();
        internal int Attempts;
        private readonly TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource clientReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal static async Task<FakeEndpoint> Start(bool standaloneNotifications = false, bool reject = false)
        {
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
            builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
            var app = builder.Build(); FakeEndpoint? fake = null;
            app.Map("/mcp", async context => await fake!.Handle(context));
            await app.StartAsync(); fake = new FakeEndpoint(app, new Uri(app.Urls.Single() + "/mcp"), standaloneNotifications, reject); return fake;
        }
        private async Task Handle(HttpContext context)
        {
            Interlocked.Increment(ref Attempts);
            if (reject)
            {
                context.Response.StatusCode = 503; await context.Response.WriteAsync("Service unavailable"); return;
            }
            if (context.Request.Method == "GET" && standaloneNotifications)
            {
                context.Response.ContentType = "text/event-stream"; await context.Response.StartAsync();
                GetConnected.TrySetResult();
                try
                {
                    await foreach (string notification in Notifications.Reader.ReadAllAsync(context.RequestAborted))
                    {
                        await context.Response.WriteAsync("event: message\ndata: " + notification + "\n\n");
                        await context.Response.Body.FlushAsync();
                    }
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
                return;
            }
            if (context.Request.Method != "POST") { context.Response.StatusCode = context.Request.Method == "DELETE" ? 200 : 405; return; }
            var message = (await JsonNode.ParseAsync(context.Request.Body))!; Messages.Add(message);
            string? method = (string?)message["method"];
            if (method != "initialize") SessionHeaders.Add(context.Request.Headers["Mcp-Session-Id"].ToString());
            if (method == null) { clientReply.TrySetResult(); context.Response.StatusCode = 202; return; }
            if (message["id"] == null)
            {
                if (method == "notifications/cancelled") cancelled.TrySetResult();
                context.Response.StatusCode = 202; return;
            }
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"]!.DeepClone() };
            if (method == "initialize")
            {
                context.Response.Headers["Mcp-Session-Id"] = "relay-fixture-session";
                reply["result"] = new JsonObject { ["protocolVersion"] = "2025-03-26", ["capabilities"] = new JsonObject(), ["serverInfo"] = new JsonObject { ["name"] = "relay-fake", ["version"] = "1" } };
                context.Response.ContentType = "application/json"; await context.Response.WriteAsync(reply.ToJsonString()); return;
            }
            if (method == "ping")
            {
                reply["result"] = new JsonObject(); context.Response.ContentType = "application/json"; await context.Response.WriteAsync(reply.ToJsonString()); return;
            }
            context.Response.ContentType = "text/event-stream";
            if ((string?)message["params"]?["name"] == "pending")
            {
                Pending.TrySetResult(); await cancelled.Task;
                reply["error"] = new JsonObject { ["code"] = -32800, ["message"] = "Cancelled", ["data"] = new JsonObject { ["reason"] = "client cancelled" } };
            }
            else if ((string?)message["params"]?["name"] == "server-request")
            {
                await context.Response.WriteAsync("event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":\"server-request\",\"method\":\"sampling/createMessage\",\"params\":{\"messages\":[],\"maxTokens\":1}}\n\n");
                await context.Response.Body.FlushAsync();
                await clientReply.Task;
                reply["result"] = new JsonObject { ["content"] = new JsonArray() };
            }
            else
            {
                await context.Response.WriteAsync("event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{\"progressToken\":\"large\",\"progress\":1}}\n\n");
                reply["result"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = new string('x', 2 * 1024 * 1024) }), ["nextCursor"] = "page-3" };
            }
            await context.Response.WriteAsync("event: message\ndata: " + reply.ToJsonString() + "\n\n");
        }
        public async ValueTask DisposeAsync() { Notifications.Writer.TryComplete(); cancelled.TrySetResult(); clientReply.TrySetResult(); await app.DisposeAsync(); }
    }
}
