using System.Net;
using System.Text;
using Xunit;
using TiaMcp.Tests.Shared;

// Wire-format characterisation before the MCP SDK 2.4 upgrade (ADR 0058, 7A-1). Every test drives the real product host as a
// child process and compares the exact JSON-RPC and HTTP exchanges with Fixtures/WireGolden; README.md there lists what each
// golden pins, the normalisations, and the goldens ADR 0058 expects to change in 7A-2. After the upgrade these tests run unchanged.
public sealed class WireGoldenTests(WireGoldenTests.Hosts hosts) : IClassFixture<WireGoldenTests.Hosts>
{
    private static readonly string[] StableVersions = ["2024-11-05", "2025-03-26", "2025-06-18"];
    // Maintainer-confirmed difference 1: 2025-11-25 is echoed and an unknown version is refused in 2.4.0.
    private static readonly string[] ChangingVersions = ["2025-11-25", "2099-01-01"];

    public static TheoryData<string, string> Releases()
    {
        var data = new TheoryData<string, string>();
        foreach (string transport in new[] { "stdio", "http" })
            foreach (string release in new[] { "17", "20", "21" }) data.Add(transport, release);
        return data;
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Initialize_with_the_three_legacy_versions(string transport, string release)
        => WireGolden.Verify($"initialize-{transport}-v{release}.txt", await Initialize(transport, release, StableVersions));

    [Theory, MemberData(nameof(Releases))]
    public async Task Initialize_with_2025_11_25_and_an_unknown_version(string transport, string release)
        => WireGolden.Verify($"initialize-changing-{transport}-v{release}.txt", await Initialize(transport, release, ChangingVersions),
            WireGolden.ExpectedToChange + "1.");

    // Content and order are separate goldens: 7A-2 changes only the order (maintainer-confirmed difference 2).
    [Theory, MemberData(nameof(Releases))]
    public async Task Tools_list_content_over_all_pages(string transport, string release)
    {
        var pages = await ToolPages(transport, release);
        var text = new StringBuilder();
        foreach (var page in pages) text.Append("page ").Append(WireRequests.Frame(page.Reply, page.Tools)).Append('\n');
        // Per tool: name, UTF-8 byte length and SHA-256 of its raw JSON. The schemas themselves are pinned by the contract
        // baselines (manifest/contracts), whose recapture in 7A-4 shows what changed.
        foreach (var (name, tool) in pages.SelectMany(page => page.Names.Zip(page.Tools)).OrderBy(tool => tool.First, StringComparer.Ordinal))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(tool);
            text.Append(name).Append(' ').Append(bytes.Length).Append(' ')
                .Append(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))).Append('\n');
        }
        WireGolden.Verify($"tools-list-content-v{release}.txt", text.ToString());
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Tools_list_order_over_all_pages(string transport, string release)
    {
        var pages = await ToolPages(transport, release);
        var text = new StringBuilder();
        for (int page = 0; page < pages.Count; page++)
            foreach (string name in pages[page].Names) text.Append(page).Append(' ').Append(name).Append('\n');
        WireGolden.Verify($"tools-list-order-v{release}.txt", text.ToString(), WireGolden.ExpectedToChange + "2.");
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Tool_calls_succeed_fail_in_v4_and_raise_protocol_errors(string transport, string release)
    {
        string[] calls =
        [
            WireRequests.Call(10, "GetToolUsage", "{\"toolName\":\"GetSessionState\"}"),
            WireRequests.Call(11, "GetToolUsage", "{\"toolName\":\"NoSuchTool\"}"),
            WireRequests.Call(12, "NoSuchTool", "{}"),
            WireRequests.Call(13, "GetToolUsage", "{\"toolName\":42}"),
            WireRequests.Call(14, "GetToolUsage", "{\"toolName\":\"GetSessionState\",\"unexpected\":true}"),
        ];
        WireGolden.Verify($"tool-calls-{transport}-v{release}.txt", await Exchange(transport, release, false, calls));
    }

    // Exceptions escaping a tool, for both SDK tool kinds (ADR 0058 7A-0 section): the maintainer kept today's wire.
    [Theory, InlineData("stdio"), InlineData("http")]
    public async Task Tool_exceptions_for_subclass_and_declared_tools(string transport)
    {
        var calls = new List<string>();
        int id = 20;
        foreach (string tool in WireFaultTools.Names)
            foreach (string mode in new[] { "none", "coded-invalid-params", "coded-internal", "uncoded", "unexpected" })
                calls.Add(WireRequests.Call(id++, tool, "{\"mode\":\"" + mode + "\"}"));
        WireGolden.Verify($"tool-exceptions-{transport}.txt", await Exchange(transport, "21", true, calls.ToArray()),
            "# Must stay byte-identical after 7A-2 (ADR 0058, 7A-0 section, maintainer decision 3).");
    }

    [Theory, InlineData("stdio"), InlineData("http")]
    public async Task Progress_notifications_for_string_and_number_tokens(string transport)
    {
        string[] calls =
        [
            WireRequests.Call(40, WireFaultTools.WorkerSubclass, "{\"mode\":\"progress\"}", "{\"progressToken\":\"p-1\"}"),
            WireRequests.Call(41, WireFaultTools.WorkerSubclass, "{\"mode\":\"progress\"}", "{\"progressToken\":7}"),
        ];
        WireGolden.Verify($"progress-{transport}.txt", await Exchange(transport, "21", true, calls));
    }

    // Its own host: the hang tool marks in the host's data directory that it started and that its token fired.
    [Fact]
    public async Task Cancelled_notification_on_stdio_ends_the_call_without_a_reply()
    {
        using var host = await WireHost.Start("21", "stdio", inject: true);
        await host.Request(WireRequests.Initialize(1, "2025-06-18"), 1);
        await host.Send(WireRequests.Initialized);
        var text = new StringBuilder();
        string call = WireRequests.Call(50, WireFaultTools.WorkerSubclass, "{\"mode\":\"hang\"}");
        await host.Send(call); text.Append("> ").Append(call).Append('\n');
        await WaitForFile(host, WireFaultTools.HangEntered);
        text.Append("# the tool is running\n");
        string cancel = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":50,\"reason\":\"wire golden\"}}";
        await host.Send(cancel); text.Append("> ").Append(cancel).Append('\n');
        await WaitForFile(host, WireFaultTools.HangCancelled);
        text.Append("# the tool's cancellation token fired\n");
        // The connection stays usable and nothing answers request 50 before the ping reply.
        var received = await host.Request(WireRequests.Method(51, "ping"), 51);
        Assert.DoesNotContain(received, line => WireHost.ReplyId(line) == "50");
        foreach (string line in received) text.Append("< ").Append(line).Append('\n');
        WireGolden.Verify("cancellation-stdio.txt", text.ToString());
    }

    private static async Task WaitForFile(WireHost host, string name)
    {
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (!File.Exists(Path.Combine(host.Directory, name))) await Task.Delay(20, deadline.Token);
    }

    // The pushes are coalesced and asynchronous (see WireHost.SessionStates). The test waits for the settled state (no call in
    // progress, the one call recorded, the expected revision), then a quiet window, and pins the last push.
    private const int SettledRevision = 1;

    [Fact]
    public async Task Session_state_push_on_stdio_after_a_call_settles()
    {
        using var host = await WireHost.Start("21", "stdio");
        await host.Request(WireRequests.Initialize(1, "2025-06-18"), 1);
        await host.Send(WireRequests.Initialized);
        await host.Request(WireRequests.Call(2, "GetToolUsage", "{\"toolName\":\"GetSessionState\"}"), 2);
        await host.Request(WireRequests.Method(3, "ping"), 3);
        static bool Settled(string push)
        {
            var state = System.Text.Json.Nodes.JsonNode.Parse(push)!["params"]!;
            return (bool?)state["callInProgress"] == false && (int?)state["revision"] == SettledRevision
                && state["recentCalls"] is System.Text.Json.Nodes.JsonArray { Count: 1 };
        }
        while (!host.SessionStates.Any(Settled)) AddPush(host, await host.Receive());
        while (true)
        {
            string line;
            try { line = await host.Receive(TimeSpan.FromSeconds(1)); }
            catch (TimeoutException) { break; }
            AddPush(host, line);
        }
        Assert.True(Settled(host.SessionStates[^1]), "A push after the settled state changed it: " + host.SessionStates[^1]);
        WireGolden.Verify("session-state-stdio.txt", "< " + WireGolden.Normalize(host.SessionStates[^1]),
            "# Last notifications/tiamcp/sessionState push after initialize, one GetToolUsage call and a ping; count and timing vary.");
    }

    private static void AddPush(WireHost host, string line)
    {
        Assert.Equal(WireHost.SessionStateMethod, WireHost.MethodOf(line));
        host.SessionStates.Add(line);
    }

    // Requests outside the happy path, recorded as answered today. Release-independent, so V21 only.
    [Theory, InlineData("stdio"), InlineData("http")]
    public async Task Unknown_methods_string_ids_batches_and_unknown_names(string transport)
    {
        (string Request, string? Id)[] requests =
        [
            (WireRequests.Method(100, "wire/noSuchMethod", "{}"), "100"),
            ("{\"jsonrpc\":\"2.0\",\"id\":\"s-1\",\"method\":\"ping\"}", "\"s-1\""),
            ("{\"jsonrpc\":\"2.0\",\"id\":\"s-2\",\"method\":\"tools/call\","
                + "\"params\":{\"name\":\"GetToolUsage\",\"arguments\":{\"toolName\":\"NoSuchTool\"}}}",
                "\"s-2\""),
            (WireRequests.Method(101, "logging/setLevel", "{\"level\":\"info\"}"), "101"),
            (WireRequests.Method(102, "resources/read", "{\"uri\":\"tia://wire-golden/no-such-resource\"}"), "102"),
            (WireRequests.Method(103, "prompts/get", "{\"name\":\"WireGoldenNoSuchPrompt\"}"), "103"),
            ("[" + WireRequests.Method(104, "ping") + "," + WireRequests.Method(105, "ping") + "]", null),
        ];
        var text = new StringBuilder();
        if (transport == "stdio")
        {
            var host = await hosts.Stdio("21", false);
            foreach (var (request, id) in requests)
            {
                text.Append("> ").Append(request).Append('\n');
                List<string> received;
                if (id != null) received = await host.Request(request, id);
                else
                {
                    // Today the stdio host sends nothing for a batch; a ping after it shows the connection still answers.
                    await host.Send(request);
                    string fence = WireRequests.Method(106, "ping");
                    text.Append("> ").Append(fence).Append('\n');
                    received = await host.Request(fence, 106);
                }
                foreach (string line in received) text.Append("< ").Append(WireGolden.Normalize(line)).Append('\n');
            }
            WireGolden.Verify("protocol-edges-stdio.txt", text.ToString());
            return;
        }
        var http = new WireHttp(await hosts.Http("21", false));
        await http.Initialize();
        http.Note("session initialized with 2025-06-18");
        int start = http.Transcript.IndexOf("# session initialized", StringComparison.Ordinal);
        foreach (var (request, _) in requests) await http.Post(request);
        WireGolden.Verify("protocol-edges-http.txt", http.Transcript[start..]);
    }

    [Theory, InlineData("stdio"), InlineData("http")]
    public async Task Request_before_initialize(string transport)
    {
        string request = WireRequests.Method(1, "resources/list", "{}");
        if (transport == "http")
        {
            // On HTTP a request before initialize carries no session id.
            var http = new WireHttp(await hosts.Http("21", false));
            await http.Post(request, session: false);
            WireGolden.Verify("before-initialize-http.txt", http.Transcript);
            return;
        }
        using var host = await WireHost.Start("21", "stdio");
        var text = new StringBuilder("> " + request + "\n");
        foreach (string line in await host.Request(request, 1)) text.Append("< ").Append(WireGolden.Normalize(line)).Append('\n');
        WireGolden.Verify("before-initialize-stdio.txt", text.ToString());
    }

    [Fact]
    public async Task Http_content_type_and_accept_on_post_and_get()
    {
        var http = new WireHttp(await hosts.Http("21", false));
        http.Note("POST initialize sent as text/plain");
        await http.Exchange(HttpMethod.Post, WireRequests.Initialize(110, "2025-06-18"), ("Accept", "application/json, text/event-stream"),
            ("Content-Type", "text/plain; charset=utf-8"));
        await http.Initialize();
        http.Note("GET with the session but without text/event-stream in Accept");
        await http.Exchange(HttpMethod.Get, null, ("Accept", "application/json"), ("Mcp-Session-Id", "$session"));
        WireGolden.Verify("http-content-type-accept.txt", http.Transcript);
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Resources_templates_and_prompts_lists(string transport, string release)
    {
        string[] calls =
        [
            WireRequests.Method(60, "resources/list", "{}"),
            WireRequests.Method(61, "resources/templates/list", "{}"),
            WireRequests.Method(62, "prompts/list", "{}"),
        ];
        WireGolden.Verify($"discovery-{transport}-v{release}.txt", await Exchange(transport, release, false, calls));
    }

    [Fact]
    public async Task Http_requests_without_a_valid_session()
    {
        var http = new WireHttp(await hosts.Http("21", false));
        http.Note("no Mcp-Session-Id on a non-initialize request");
        await http.Post(WireRequests.Method(70, "ping"), session: false);
        http.Note("unknown Mcp-Session-Id");
        await http.Post(WireRequests.Method(71, "ping"), session: false, ("Mcp-Session-Id", "wire-golden-unknown-session"));
        http.Note("malformed JSON body");
        await http.Post("{\"jsonrpc\":\"2.0\",\"id\":72,", session: false);
        http.Note("session issued, then a header version that differs from the negotiated one");
        await http.Initialize();
        await http.Post(WireRequests.Method(73, "ping"), session: false, ("Mcp-Session-Id", "$session"), ("MCP-Protocol-Version", "2025-03-26"));
        http.Note("unsupported MCP-Protocol-Version header value");
        await http.Post(WireRequests.Method(74, "ping"), session: false, ("Mcp-Session-Id", "$session"), ("MCP-Protocol-Version", "1999-01-01"));
        WireGolden.Verify("http-session-errors.txt", http.Transcript);
    }

    [Fact]
    public async Task Http_get_and_delete_with_and_without_a_session()
    {
        var http = new WireHttp(await hosts.Http("21", false));
        (string, string) accept = ("Accept", "text/event-stream");
        http.Note("GET without a session");
        await http.Exchange(HttpMethod.Get, null, accept);
        http.Note("DELETE without a session");
        await http.Exchange(HttpMethod.Delete, null);
        await http.Initialize();
        http.Note("GET with the session");
        await http.Exchange(HttpMethod.Get, null, accept, ("Mcp-Session-Id", "$session"));
        http.Note("DELETE with the session, then a POST on the deleted session");
        await http.Exchange(HttpMethod.Delete, null, ("Mcp-Session-Id", "$session"));
        await http.Post(WireRequests.Method(80, "ping"));
        WireGolden.Verify("http-get-delete.txt", http.Transcript);
    }

    [Fact]
    public async Task Http_method_not_allowed_and_rejected_host_or_origin()
    {
        var http = new WireHttp(await hosts.Http("21", false));
        http.Note("PUT is not an MCP method");
        await http.Exchange(HttpMethod.Put, WireRequests.Method(90, "ping"));
        http.Note("PATCH is not an MCP method");
        await http.Exchange(HttpMethod.Patch, WireRequests.Method(91, "ping"));
        http.Note("forged Host (PRO-18, HttpRequestBoundary)");
        await http.Exchange(HttpMethod.Post, WireRequests.Initialize(92, "2025-06-18"), ("Accept", "application/json, text/event-stream"),
            ("Host", "untrusted.invalid"));
        http.Note("forged Origin (PRO-18, HttpRequestBoundary)");
        await http.Exchange(HttpMethod.Post, WireRequests.Initialize(93, "2025-06-18"), ("Accept", "application/json, text/event-stream"),
            ("Origin", "http://untrusted.invalid"));
        http.Note("POST without an Accept header that allows both reply types");
        await http.Exchange(HttpMethod.Post, WireRequests.Initialize(94, "2025-06-18"), ("Accept", "application/json"));
        WireGolden.Verify("http-status.txt", http.Transcript);
    }

    private async Task<string> Initialize(string transport, string release, string[] versions)
    {
        var text = new StringBuilder();
        foreach (string version in versions)
        {
            text.Append("# initialize ").Append(version).Append('\n');
            string request = WireRequests.Initialize(1, version);
            if (transport == "stdio")
            {
                // Each version on its own connection: one stdio host process is one client.
                using var host = await WireHost.Start(release, "stdio");
                text.Append("> ").Append(request).Append('\n');
                foreach (string line in await host.Request(request, 1)) text.Append("< ").Append(WireGolden.Normalize(line)).Append('\n');
                host.CloseInput();
                Assert.True(await host.WaitForExit(TimeSpan.FromSeconds(30)), "stdio host did not end at EOF: " + host.Diagnostics());
            }
            else
            {
                var http = new WireHttp(await hosts.Http(release, false));
                await http.Post(request, session: false);
                text.Append(http.Transcript);
            }
        }
        return text.ToString();
    }

    private async Task<List<(string Reply, List<string> Names, List<string> Tools)>> ToolPages(string transport, string release)
    {
        var pages = new List<(string, List<string>, List<string>)>();
        string? cursor = null;
        int id = 2;
        do
        {
            string request = WireRequests.Method(id, "tools/list", cursor == null ? "{}" : "{\"cursor\":\"" + cursor + "\"}");
            string reply = await Single(transport, release, false, request, id++);
            var (names, tools, next) = WireRequests.Tools(reply);
            pages.Add((reply, names, tools));
            cursor = next;
        }
        while (cursor != null);
        return pages;
    }

    private async Task<string> Single(string transport, string release, bool inject, string request, int id)
    {
        if (transport == "stdio")
            return Assert.Single(await (await hosts.Stdio(release, inject)).Request(request, id));
        var http = await hosts.Session(release, inject);
        var (status, body) = await http.Post(request);
        Assert.Equal(HttpStatusCode.OK, status);
        return WireHttp.Data(body);
    }

    private async Task<string> Exchange(string transport, string release, bool inject, string[] requests)
    {
        var text = new StringBuilder();
        if (transport == "stdio")
        {
            var host = await hosts.Stdio(release, inject);
            foreach (string request in requests)
            {
                text.Append("> ").Append(request).Append('\n');
                int id = int.Parse(System.Text.Json.Nodes.JsonNode.Parse(request)!["id"]!.ToJsonString());
                foreach (string line in await host.Request(request, id)) text.Append("< ").Append(WireGolden.Normalize(line)).Append('\n');
            }
            return text.ToString();
        }
        var http = new WireHttp(await hosts.Http(release, inject));
        await http.Initialize();
        http.Note("session initialized with 2025-06-18");
        int start = http.Transcript.IndexOf("# session initialized", StringComparison.Ordinal);
        foreach (string request in requests) await http.Post(request);
        return http.Transcript[start..];
    }

    // One host per transport, release and fault injection, shared by the tests of this class and stopped with it.
    public sealed class Hosts : IDisposable
    {
        private readonly Dictionary<string, Task<WireHost>> started = new();
        private readonly Dictionary<string, Task<WireHttp>> sessions = new();
        private readonly object gate = new();

        internal async Task<WireHost> Stdio(string release, bool inject)
        {
            Task<WireHost> host;
            lock (gate)
            {
                string key = "stdio/" + release + "/" + inject;
                if (!started.TryGetValue(key, out host!)) started[key] = host = StartStdio(release, inject);
            }
            return await host;
        }

        private static async Task<WireHost> StartStdio(string release, bool inject)
        {
            var host = await WireHost.Start(release, "stdio", inject);
            await host.Request(WireRequests.Initialize(1, "2025-06-18"), 1);
            await host.Send(WireRequests.Initialized);
            return host;
        }

        internal async Task<WireHost> Http(string release, bool inject)
        {
            Task<WireHost> host;
            lock (gate)
            {
                string key = "http/" + release + "/" + inject;
                if (!started.TryGetValue(key, out host!)) started[key] = host = WireHost.Start(release, "http", inject);
            }
            return await host;
        }

        // A shared initialized HTTP session, for requests whose transcript is compared without HTTP framing.
        internal async Task<WireHttp> Session(string release, bool inject)
        {
            Task<WireHttp> session;
            lock (gate)
            {
                string key = release + "/" + inject;
                if (!sessions.TryGetValue(key, out session!)) sessions[key] = session = Open(release, inject);
            }
            return await session;
        }

        private async Task<WireHttp> Open(string release, bool inject)
        {
            var http = new WireHttp(await Http(release, inject));
            await http.Initialize();
            return http;
        }

        public void Dispose()
        {
            foreach (var host in started.Values)
                if (host.IsCompletedSuccessfully) host.Result.Dispose();
        }
    }
}
