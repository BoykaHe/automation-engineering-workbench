using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Tests.Shared;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using Xunit;
using Xunit.Abstractions;
using Server = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class ServedSizeBudgetTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Releases => B3HostPortsTests.Releases;
    private static readonly string Root = TestPaths.RepositoryRoot(AppContext.BaseDirectory);
    private static string[] KnownCodes => typeof(ErrorDetails).Assembly.GetTypes()
        .Where(type => type.IsSubclassOf(typeof(ErrorDetails)) && !type.IsAbstract)
        .Select(type => JsonNamingPolicy.SnakeCaseUpper.ConvertName(type.Name.Replace("Details", ""))).Order(StringComparer.Ordinal).ToArray();

    [Theory, MemberData(nameof(Releases))]
    public void Every_served_schema_fits_its_budget(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        foreach (var tool in fixture.Tools.Select(entry => entry.ProtocolTool))
        {
            int length = JsonSerializer.Serialize(tool.OutputSchema!.Value).Length;
            Assert.True(length <= 4000, $"{release}/{tool.Name} outputSchema: {length}");
        }
    }

    [Theory, MemberData(nameof(Releases))]
    public void Advertised_lite_list_fits_its_budget(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        using var session = fixture.EnterSession();
        var tools = fixture.Tools.ToDictionary(entry => entry.ProtocolTool.Name, entry => entry.ProtocolTool);
        var lite = Server.CatalogView.Lite.Select(entry => tools[entry.Name]).ToArray();
        Assert.NotEmpty(lite);
        var items = lite.Select(tool => new { name = tool.Name, description = tool.Description, inputSchema = tool.InputSchema,
            outputSchema = tool.OutputSchema, annotations = tool.Annotations });
        int length = JsonSerializer.Serialize(new { tools = items }).Length;
        output.WriteLine($"{release} lite ({lite.Length} tools): {length}, outputSchema: {JsonSerializer.Serialize(lite[0].OutputSchema).Length}");
        Assert.True(length <= 600000, $"{release} lite tools/list: {length}");
    }

    // The list an AI client receives. Before 4.6.5 it was 430 to 518 KB, two thirds of it the repeated output schema.
    [Theory, MemberData(nameof(Releases))]
    public async Task Served_lite_list_fits_its_budget(string release)
    {
        var (lite, length) = await ToolListTextTests.Served(release, "lite");
        Assert.NotEmpty(lite);
        output.WriteLine($"{release} served lite ({lite.Length} tools): {length}");
        Assert.True(length <= 180000, $"{release} served lite tools/list: {length}");
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Empty_selector_returns_a_short_retrievable_index(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        var body = await fixture.Call("GetToolUsage", new { });
        var connect = await fixture.Call("GetToolUsage", new { toolName = "ConnectPortal" });
        Assert.True((bool?)body["ok"]);
        Assert.True((bool?)connect["ok"]);
        int length = body.ToJsonString().Length;
        output.WriteLine($"{release} GetToolUsage(): {length}, ConnectPortal: {connect.ToJsonString().Length}");
        Assert.True(length < 40000, $"{release} GetToolUsage(): {length}");
        var index = body["data"]!.AsObject();
        Assert.Equal(fixture.Tools.Count, (int)index["toolCount"]!);
        var library = index["exampleLibrary"]!;
        Assert.Contains("exampleId", (string?)library["exampleRetrieval"]);
        Assert.NotEmpty(library["examples"]!.AsArray());
        foreach (var row in library["examples"]!.AsArray())
        {
            Assert.NotNull(row!["id"]);
            Assert.Empty(row.AsObject().Select(field => field.Key).Except(
                ["id", "title", "language", "kind", "releaseMatches", "profileMatches", "available"]));
        }
        Assert.NotEmpty(index["matches"]!.AsArray());
        foreach (var row in index["matches"]!.AsArray())
            Assert.Equal(new[] { "exampleCount", "id", "source" }, row!.AsObject().Select(field => field.Key).Order(StringComparer.Ordinal));
        Assert.Equal("Pass query for url, sha256 and line counts, or documentId to read a document.", (string?)index["documentRetrieval"]);
        Assert.False(index.ContainsKey("behaviorCapabilities"));
        Assert.Equal("InitializeEnvironment and RunCapabilitySelfTest return data.behaviorCapabilities.", (string?)index["behaviorCapabilitiesSource"]);
        Assert.Equal(KnownCodes, index["errorDetails"]!.AsObject().Select(field => field.Key).Order(StringComparer.Ordinal));
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(EnvelopeSchema.ErrorDetails), index["errorDetails"]));
        using var session = fixture.EnterSession();
        var pipeline = new TiaMcp.ToolPipeline.ModelContextProtocol.ToolUsageTools().GetToolUsage().Structured()!;
        Assert.True(JsonNode.DeepEquals(index, pipeline["data"]), $"{release} Foundation and ToolPipeline usage indexes differ.");
        Assert.True(JsonNode.DeepEquals(body["meta"]!["paging"], pipeline["meta"]!["paging"]));
    }

    [Fact]
    public async Task Error_details_preserve_the_per_code_schemas_from_the_base_contract()
    {
        using var fixture = new DiscoveryFixture("21");
        var index = (await fixture.Call("GetToolUsage", new { }))["data"]!;
        var details = Assert.IsType<JsonObject>(index["errorDetails"]);
        Assert.Equal(KnownCodes, details.Select(field => field.Key).Order(StringComparer.Ordinal));
        Assert.True(JsonNode.DeepEquals(ReadFixture("Host/TiaMcp.FoundationHost.Tests/Fixtures/V4ErrorDetails.json"), details));
        Assert.Equal(new[] { "errorCount", "warningCount", "errors" }, details["COMPILE_ERRORS"]!["required"]!.AsArray().Select(node => (string?)node));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"type":"string"}"""), details["INVALID_ARGUMENT"]!["properties"]!["parameter"]));
    }

    [Fact]
    public void Compact_error_branch_accepts_real_and_serialized_envelopes()
    {
        var schema = JsonSerializer.SerializeToNode(EnvelopeSchema.Value)!;
        var timestamp = schema["properties"]!["meta"]!["properties"]!["timestamp"]!.AsObject();
        // InputSchema has a closed keyword vocabulary. Check date-time separately for every envelope below.
        Assert.Equal("date-time", (string?)timestamp["format"]);
        timestamp.Remove("format");
        var validator = new InputSchema(JsonSerializer.SerializeToElement(schema));
        void Validate(JsonNode envelope)
        {
            var value = JsonSerializer.SerializeToElement(envelope);
            Assert.True(value.GetProperty("meta").GetProperty("timestamp").TryGetDateTimeOffset(out _));
            Assert.Null(validator.Validate(value, "envelope"));
        }
        var snapshots = ReadFixture("Workbench/V4RealEnvelopes.json").AsObject();
        // Recorded envelopes exist for the releases captured on a real machine; V21.1 has none yet.
        foreach (var release in Releases.Where(release => (string)release[0] != "21.1"))
        foreach (var row in snapshots[(string)release[0]]!.AsArray())
        {
            var envelope = row!["structuredContent"]!;
            Assert.True(JsonNode.DeepEquals(envelope, row["content"]![0]!["text"]));
            if ((string?)envelope["meta"]!["timestamp"] == "<string:timestamp>") envelope["meta"]!["timestamp"] = "2026-10-03T00:00:00Z";
            Validate(envelope);
        }
        var codes = new HashSet<string>();
        foreach (var sample in ReadFixture("Workbench/V4Supplemental.json").AsArray())
        {
            var typed = V4Json.Deserialize<Envelope>(sample!.ToJsonString());
            var wire = JsonNode.Parse(V4Json.Serialize(typed))!;
            Validate(wire);
            if (typed.Error != null) codes.Add((string)wire["error"]!["code"]!);
        }
        Assert.Equal(KnownCodes, codes.Order(StringComparer.Ordinal));
        var errorSchema = new InputSchema(JsonSerializer.SerializeToElement(schema["properties"]!["error"]));
        var future = JsonNode.Parse("""{"code":"FUTURE_CODE","message":"Failure","details":{},"innererror":{"vendor":7}}""")!;
        Assert.Null(errorSchema.Validate(JsonSerializer.SerializeToElement(future), "error"));
        future["code"] = "COMPILE_ERRORS";
        Assert.NotNull(errorSchema.Validate(JsonSerializer.SerializeToElement(future), "error"));
        future.AsObject().Remove("innererror");
        Assert.Null(errorSchema.Validate(JsonSerializer.SerializeToElement(future), "error"));
        var branches = schema["properties"]!["error"]!["oneOf"]!.AsArray();
        Assert.Equal(2, branches.Count);
        var description = (string)branches[1]!["properties"]!["code"]!["description"]!;
        var declaredCodes = branches[1]!["if"]!["properties"]!["code"]!["enum"]!.AsArray();
        Assert.Equal(KnownCodes, declaredCodes.Select(code => (string)code!).Order(StringComparer.Ordinal));
        Assert.Contains("GetToolUsage()", description);
        Assert.Contains("errorDetails", description);
    }

    private static JsonNode ReadFixture(string path) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "tests", path)))!;
}
