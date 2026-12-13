using System.Text;
using System.Text.Json;
using Xunit;

// Each stdio process negotiates one era. Exercise the same unmodified product catalog and V4 pipeline on both.
public sealed class WireGoldenModernTests
{
    private const string Modern = "2026-07-28";
    private const string Legacy = "2025-06-18";
    private const string ServerInfo = "io.modelcontextprotocol/serverInfo";
    private static string Meta(string version = Modern)
        => "{\"io.modelcontextprotocol/protocolVersion\":\"" + version + "\",\"io.modelcontextprotocol/clientCapabilities\":{},"
            + "\"io.modelcontextprotocol/clientInfo\":{\"name\":\"wire-golden\",\"version\":\"1.0.0\"}}";
    private static string Parameters(string version = Modern) => "{\"_meta\":" + Meta(version) + "}";

    [Theory, InlineData("17"), InlineData("20"), InlineData("21")]
    public async Task Stdio_discovery_metadata_and_tool_calls_across_protocol_eras(string release)
    {
        using var modern = await WireHost.Start(release, "stdio");
        using var legacy = await WireHost.Start(release, "stdio");
        var transcript = new StringBuilder();
        var discovery = await Exchange(modern, 1, WireRequests.Method(1, "server/discover", Parameters()), transcript);
        var discovered = discovery.GetProperty("result");
        Assert.Equal(Modern, Assert.Single(discovered.GetProperty("supportedVersions").EnumerateArray()).GetString());
        Assert.Equal(JsonValueKind.Object, discovered.GetProperty("capabilities").GetProperty("tools").ValueKind);
        CheckCache(discovered);

        var initialization = await Exchange(legacy, 1, WireRequests.Initialize(1, Legacy));
        var initialized = initialization.GetProperty("result");
        Assert.Equal(Legacy, initialized.GetProperty("protocolVersion").GetString());
        Assert.Equal(initialized.GetProperty("instructions").GetString(), discovered.GetProperty("instructions").GetString());
        await legacy.Send(WireRequests.Initialized);

        // Discovery is a probe. The SDK locks the modern era on the first non-discovery request with metadata.
        await CompareCatalog(modern, legacy, transcript);
        await CheckRejections(modern, legacy, transcript);
        await CompareCalls(modern, legacy, transcript, release);
        WireGolden.Verify($"modern-stdio-v{release}.txt", transcript.ToString());
    }

    [Fact]
    public async Task Discovery_alone_leaves_the_connection_available_for_legacy_initialize()
    {
        using var probed = await WireHost.Start("21", "stdio");
        using var legacy = await WireHost.Start("21", "stdio");
        var discovery = await Exchange(probed, 1, WireRequests.Method(1, "server/discover", Parameters()));
        var result = discovery.GetProperty("result");
        Assert.Equal(Modern, Assert.Single(result.GetProperty("supportedVersions").EnumerateArray()).GetString());
        Assert.Equal("complete", result.GetProperty("resultType").GetString());
        CheckCache(result);

        string initialize = WireRequests.Initialize(2, Legacy);
        var expected = await Exchange(legacy, 2, initialize);
        var actual = await Exchange(probed, 2, initialize);
        Assert.Equal(Legacy, actual.GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.Equal(expected.GetRawText(), actual.GetRawText());
        await legacy.Send(WireRequests.Initialized);
        await probed.Send(WireRequests.Initialized);

        string list = WireRequests.Method(3, "tools/list", "{}");
        var previous = await Exchange(legacy, 3, list);
        var current = await Exchange(probed, 3, list);
        Assert.NotEmpty(current.GetProperty("result").GetProperty("tools").EnumerateArray());
        Assert.False(current.GetProperty("result").TryGetProperty("resultType", out _));
        Assert.Equal(previous.GetRawText(), current.GetRawText());
    }

    private static async Task<JsonElement> Exchange(WireHost host, int id, string request, StringBuilder? transcript = null)
    {
        string line = Assert.Single(await host.Request(request, id));
        var reply = JsonSerializer.Deserialize<JsonElement>(line);
        Assert.Equal("2.0", reply.GetProperty("jsonrpc").GetString());
        Assert.Equal(id, reply.GetProperty("id").GetInt32());
        Assert.NotEqual(reply.TryGetProperty("error", out _), reply.TryGetProperty("result", out var result));
        if (transcript != null)
        {
            if (result.ValueKind == JsonValueKind.Object)
            {
                Assert.Equal("complete", result.GetProperty("resultType").GetString());
                var info = result.GetProperty("_meta").GetProperty(ServerInfo);
                var assembly = typeof(WireGoldenModernTests).Assembly.GetName();
                Assert.Equal(assembly.Name, info.GetProperty("name").GetString());
                Assert.Equal(assembly.Version!.ToString(), info.GetProperty("version").GetString());

                // Apply WireGolden's exact assembly-version rule to the SDK's namespaced serverInfo key only.
                string source = "\"" + ServerInfo + "\":" + info.GetRawText();
                string normalized = source.Replace("\"version\":\"" + assembly.Version + "\"", "\"version\":\"<version>\"", StringComparison.Ordinal);
                line = line.Replace(source, normalized, StringComparison.Ordinal);
                if (result.TryGetProperty("tools", out var tools))
                    line = WireRequests.Frame(line, tools.EnumerateArray().Select(tool => tool.GetRawText()));
            }
            transcript.Append("> ").Append(request).Append('\n').Append("< ").Append(WireGolden.Normalize(line)).Append('\n');
        }
        return reply;
    }

    private static void CheckCache(JsonElement result)
    {
        Assert.Equal(0, result.GetProperty("ttlMs").GetInt64());
        Assert.Equal("private", result.GetProperty("cacheScope").GetString());
    }

    private static async Task CheckRejections(WireHost modern, WireHost legacy, StringBuilder transcript)
    {
        async Task<JsonElement> Reject(WireHost host, int id, string request, int code)
        {
            var reply = await Exchange(host, id, request, transcript);
            var error = reply.GetProperty("error");
            Assert.Equal(code, error.GetProperty("code").GetInt32());
            return error;
        }

        var missing = await Reject(modern, 2, WireRequests.Call(2, "GetToolUsage", """{"toolName":"GetSessionState"}"""), -32602);
        Assert.Contains("io.modelcontextprotocol/protocolVersion", missing.GetProperty("message").GetString());
        const string incomplete = """{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}""";
        var capabilities = await Reject(modern, 3, WireRequests.Method(3, "tools/list", incomplete), -32602);
        Assert.Contains("io.modelcontextprotocol/clientCapabilities", capabilities.GetProperty("message").GetString());
        var unknown = await Reject(modern, 4, WireRequests.Method(4, "tools/list", Parameters("2099-01-01")), -32022);
        var data = unknown.GetProperty("data");
        Assert.Equal("2099-01-01", data.GetProperty("requested").GetString());
        Assert.Equal(Modern, Assert.Single(data.GetProperty("supported").EnumerateArray()).GetString());

        await Reject(modern, 5, WireRequests.Initialize(5, Legacy), -32601);
        transcript.Append("# Legacy process after initialize and notifications/initialized\n");
        await Reject(legacy, 6, WireRequests.Method(6, "server/discover", Parameters()), -32601);
        transcript.Append("# Modern process after refused initialize\n");
    }

    private static async Task CompareCatalog(WireHost modern, WireHost legacy, StringBuilder transcript)
    {
        string? cursor = null;
        int id = 100;
        do
        {
            string next = cursor == null ? "" : "\"cursor\":" + JsonSerializer.Serialize(cursor);
            var previous = await Exchange(legacy, id, WireRequests.Method(id, "tools/list", "{" + next + "}"));
            string parameters = "{\"_meta\":" + Meta() + (cursor == null ? "" : "," + next) + "}";
            var current = await Exchange(modern, id, WireRequests.Method(id, "tools/list", parameters), transcript);
            CheckCache(current.GetProperty("result"));
            var oldPage = WireRequests.Tools(previous.GetRawText());
            var page = WireRequests.Tools(current.GetRawText());
            Assert.NotEmpty(page.Tools);
            Assert.Equal(oldPage.Names, page.Names);
            Assert.Equal(oldPage.Tools, page.Tools);
            Assert.Equal(oldPage.Cursor, page.Cursor);
            cursor = page.Cursor;
            id++;
        }
        while (cursor != null);
    }

    private static async Task CompareCalls(WireHost modern, WireHost legacy, StringBuilder transcript, string release)
    {
        // Same five inputs as the legacy tool-calls-stdio goldens, including unknown-tool vs V4 validation failures.
        (int Id, string Tool, string Arguments)[] calls =
        [
            (10, "GetToolUsage", """{"toolName":"GetSessionState"}"""),
            (11, "GetToolUsage", """{"toolName":"NoSuchTool"}"""),
            (12, "NoSuchTool", "{}"),
            (13, "GetToolUsage", """{"toolName":42}"""),
            (14, "GetToolUsage", """{"toolName":"GetSessionState","unexpected":true}""")
        ];
        foreach (var (id, tool, arguments) in calls)
        {
            var previous = await Exchange(legacy, id, WireRequests.Call(id, tool, arguments));
            var current = await Exchange(modern, id, WireRequests.Call(id, tool, arguments, Meta()), transcript);
            if (id == 12)
            {
                var error = current.GetProperty("error");
                Assert.Equal(-32602, error.GetProperty("code").GetInt32());
                Assert.Equal(previous.GetProperty("error").GetRawText(), error.GetRawText());
                continue;
            }
            var oldResult = previous.GetProperty("result");
            var result = current.GetProperty("result");
            Assert.False(oldResult.TryGetProperty("resultType", out _));
            Assert.Equal(id != 10, result.GetProperty("isError").GetBoolean());
            Assert.Equal(oldResult.GetProperty("isError").GetBoolean(), result.GetProperty("isError").GetBoolean());
            foreach (string member in new[] { "content", "structuredContent" })
                Assert.Equal(WireGolden.Normalize(oldResult.GetProperty(member).GetRawText()), WireGolden.Normalize(result.GetProperty(member).GetRawText()));
            var v4 = result.GetProperty("structuredContent");
            Assert.Equal(4, v4.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(id == 10, v4.GetProperty("ok").GetBoolean());
            Assert.Equal(release, v4.GetProperty("meta").GetProperty("releaseKey").GetString());
            if (id == 10) Assert.Equal("GetSessionState", v4.GetProperty("data").GetProperty("toolName").GetString());
            else Assert.Equal("INVALID_ARGUMENT", v4.GetProperty("error").GetProperty("code").GetString());
        }
    }
}
