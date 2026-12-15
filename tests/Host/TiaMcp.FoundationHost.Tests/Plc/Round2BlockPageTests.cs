using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts.Paging;
using TiaMcp.FoundationHost;
using Pipeline = TiaMcp.FoundationHost.ToolHostPipeline;
using Xunit;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class Round2BlockPageTests : IDisposable
{
    private readonly string previousRelease = TiaMcp.FoundationHost.HostConfiguration.ReleaseKey;
    public Round2BlockPageTests() => TiaMcp.FoundationHost.HostConfiguration.ReleaseKey = "21";
    public void Dispose() => TiaMcp.FoundationHost.HostConfiguration.ReleaseKey = previousRelease;

    [Fact]
    public async Task Generation_fixture_restores_the_host_context_before_paging_and_decoder_tests()
    {
        var previousRelease = TiaMcp.FoundationHost.HostConfiguration.ReleaseKey;
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var context = new TiaMcp.FoundationHost.HostSessionContext(worker);
        using var scope = TiaMcp.FoundationHost.HostConfiguration.Enter(context);
        try
        {
            TiaMcp.FoundationHost.HostConfiguration.ReleaseKey = "21";
            new StagedGenerationTests().FirstPreviewRefusalDoesNotConsumeAndCanRunAgain("17");
            await Default_native_pages_fit_and_keep_cursor_through_CallTool(false);
            await Default_native_pages_fit_and_keep_cursor_through_CallTool(true);
            await Missing_or_invalid_decoder_runtime_is_rejected_without_install_path(false);
            await Missing_or_invalid_decoder_runtime_is_rejected_without_install_path(true);
            Assert.Equal("21", TiaMcp.FoundationHost.HostConfiguration.ReleaseKey);
            Assert.Same(context, TiaMcp.FoundationHost.HostConfiguration.CurrentOrNull);
        }
        finally { TiaMcp.FoundationHost.HostConfiguration.ReleaseKey = previousRelease; }
    }

    private sealed class Worker(JsonNode? malformed = null) : IFoundationWorker
    {
        internal int Limit;
        public Task<JsonNode?> Call(string operation, JsonObject args, CancellationToken token)
        {
            Limit = (int)args["limit"]!;
            var paths = Enumerable.Range(0, 130).Select(i => "PLC/B" + i.ToString("D3")).ToArray();
            var page = PlcBlockPaging.Plan(paths, "fixture", Limit, (string)args["cursor"]!);
            return Task.FromResult(malformed?.DeepClone() ?? (JsonNode)new JsonObject {
                ["items"] = new JsonArray(paths.Skip(page.Offset).Take(Limit).Select(path => (JsonNode)new JsonObject {
                    ["path"] = path, ["name"] = path, ["description"] = new string('x', 2600) }).ToArray()),
                ["offset"] = page.Offset, ["total"] = page.Total, ["nextCursor"] = page.NextCursor });
        }
        public void Dispose() { }
    }

    private static RequestContext<CallToolRequestParams> Request(string name, JsonObject args) =>
        new(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() { Name = name,
            Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(args.ToJsonString()) });

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Default_native_pages_fit_and_keep_cursor_through_CallTool(bool bridge)
    {
        using var worker = new Worker();
        JsonObject Ready() => new() { ["ready"] = true };
        var shared = LegacyHostToolRegistry.Create(worker, "21", false, readinessProvider: Ready, hostPorts: false);
        using var pipeline = new Pipeline("21", FoundationHostPorts.CreateServices(worker, "21", Ready, null), shared);
        var tools = pipeline.AllTools.ToDictionary(t => t.ProtocolTool.Name!);
        async Task<CallToolResult> Call(JsonObject args) => await tools[bridge ? "CallTool" : "ListPlcBlocks"].InvokeAsync(
            bridge ? Request("CallTool", new() { ["name"] = "ListPlcBlocks", ["arguments"] = args }) : Request("ListPlcBlocks", args));
        var result = await Call(new() { ["softwarePath"] = "PLC" });
        Assert.False(result.IsError);
        Assert.Equal(4, worker.Limit);
        Assert.True(((TextContentBlock)result.Content.Single()).Text.Length < 20000);
        Assert.Equal("cursor", (string?)result.Structured()!["meta"]!["paging"]!["mode"]);
        string cursor = (string)result.Structured()!["meta"]!["paging"]!["nextCursor"]!;
        Assert.Null(result.Structured()!["data"]!["continuation"]);
        var next = await Call(new() { ["softwarePath"] = "PLC", ["cursor"] = cursor });
        Assert.False(next.IsError, next.Structured()!.ToJsonString());
        Assert.Equal("PLC/B004", (string?)next.Structured()!["data"]!["items"]![0]!["path"]);
        var large = await Call(new() { ["softwarePath"] = "PLC", ["limit"] = 20 });
        Assert.False(large.IsError);
        Assert.Equal("cursor", (string?)large.Structured()!["meta"]!["paging"]!["mode"]);
        Assert.Equal(20, large.Structured()!["data"]!["items"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"items\":null,\"offset\":0,\"total\":0,\"nextCursor\":null}")]
    [InlineData("{\"items\":[{\"path\":\"a\"},{\"path\":\"b\"}],\"offset\":0,\"total\":2,\"nextCursor\":null}")]
    [InlineData("{\"items\":[{\"path\":\"a\"}],\"offset\":0,\"total\":0,\"nextCursor\":null}")]
    [InlineData("{\"items\":[],\"offset\":0,\"total\":2,\"nextCursor\":\"next\"}")]
    [InlineData("{\"items\":[{}],\"offset\":0,\"total\":1,\"nextCursor\":null}")]
    [InlineData("{\"items\":[{\"path\":\"a\"}],\"offset\":0,\"total\":2,\"nextCursor\":null}")]
    public async Task Malformed_worker_pages_return_classified_read_failure(string payload)
    {
        using var worker = new Worker(JsonNode.Parse(payload));
        var tool = new FoundationV4Tool(new FoundationTool(FoundationTools.Definitions.Single(d => d.Name == "ListPlcBlocks"), worker), "21", () => new(false, 1));
        var result = await tool.InvokeAsync(Request("ListPlcBlocks", new() { ["softwarePath"] = "PLC", ["limit"] = 1 }));
        Assert.True(result.IsError);
        Assert.Equal("NATIVE_OPERATION_FAILED", (string?)result.Structured()!["error"]!["code"]);
        Assert.Contains("InvalidDataException", result.Structured()!.ToJsonString());
        Assert.DoesNotContain("NullReferenceException", result.Structured()!.ToJsonString());
    }

    [Fact]
    public void Timeout_environment_writers_and_HTTP_fixtures_share_a_nonparallel_collection()
    {
        var types = new[] { typeof(PlcWorkerRobustnessTests), typeof(PlcFixtureWorkerRobustnessTests),
            typeof(EngineHttpSessionTestsPlc), typeof(EngineWorkerClientTests) };
        Assert.All(types, type => Assert.Equal(WorkerDataDirectoryCollection.Name,
            type.CustomAttributes.SingleOrDefault(a => a.AttributeType == typeof(CollectionAttribute))?.ConstructorArguments.Single().Value));
        Assert.True(typeof(WorkerDataDirectoryCollection).GetCustomAttribute<CollectionDefinitionAttribute>()!.DisableParallelization);
    }

    // V21.1 machine, 2026-12-15, call 241: the decoder refused the machine's own export because the bridge named only V21.
    [Fact]
    public void Decoder_request_names_every_release_of_the_V21_schema_generation()
        => Assert.Equal("""{"filePath":"C:/x/FC_Add.xml","engineeringVersions":["V21","V21.1"]}""",
            TiaMcp.ToolPipeline.ModelContextProtocol.V21EcosystemTools.DecoderRequest("C:/x/FC_Add.xml"));

    [Fact]
    public void Decoder_refusal_without_an_error_keeps_the_original_payload()
    {
        var payload = new JsonObject { ["success"] = false, ["analysisOnly"] = true };
        var original = payload.DeepClone();
        Assert.Equal("Decode refused or failed.", TiaMcp.ToolPipeline.ModelContextProtocol.V21EcosystemTools.DecoderFailureMessage(payload));
        Assert.True(JsonNode.DeepEquals(original, payload));
    }

    [Fact]
    public async Task Decoder_refusal_includes_the_reason_in_the_message()
    {
        TiaMcp.Tests.Shared.DecoderRuntimeFixture.Ensure();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        string file = Path.Combine(fixture.Root, "invalid.xml");
        File.WriteAllText(file, "<Document/>");
        var tools = new TiaMcp.ToolPipeline.ModelContextProtocol.V21EcosystemTools();
        var reply = await tools.DecodePlcSimaticMl(file);
        Assert.Contains("Exactly one PLC block in a Document is required.", reply.Message);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Missing_or_invalid_decoder_runtime_is_rejected_without_install_path(bool invalidReceipt)
    {
        const string selection = "TiaOpenness.Shared.BundleLayout.v4";
        var previous = AppDomain.CurrentDomain.GetData(selection);
        string root = Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
            "bin-build", "private-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "scripts/ecosystem"));
        File.WriteAllText(Path.Combine(root, "scripts/ecosystem/simaticml_decode_bridge.py"), "raise Exception('must not execute')");
        File.WriteAllText(Path.Combine(root, "input.xml"), "<Document/>");
        if (invalidReceipt)
        {
            Directory.CreateDirectory(Path.Combine(root, "runtime/decoder-python"));
            File.WriteAllText(Path.Combine(root, "runtime/decoder-python/python.exe"), "must not execute");
            File.WriteAllText(Path.Combine(root, "runtime/decoder-python/runtime.json"), "{}");
        }
        try
        {
            AppDomain.CurrentDomain.SetData(selection, root);
            using var worker = new Worker();
            JsonObject Ready() => new() { ["ready"] = true };
            var shared = LegacyHostToolRegistry.Create(worker, "21", false, readinessProvider: Ready, hostPorts: false);
            using var pipeline = new Pipeline("21", FoundationHostPorts.CreateServices(worker, "21", Ready, null), shared);
            var result = await pipeline.AllTools.Single(t => t.ProtocolTool.Name == "DecodePlcSimaticMl").InvokeAsync(
                Request("DecodePlcSimaticMl", new() { ["filePath"] = Path.Combine(root, "input.xml") }));
            Assert.True(result.IsError);
            Assert.Equal("IO_FAILED", (string?)result.Structured()!["error"]!["code"]);
            Assert.Equal("decoder-runtime", (string?)result.Structured()!["error"]!["details"]!["operation"]);
            Assert.Equal("runtime/decoder-python", (string?)result.Structured()!["error"]!["details"]!["path"]);
            Assert.DoesNotContain(root, result.Structured()!.ToJsonString());
            Assert.DoesNotContain(root, ((TextContentBlock)result.Content.Single()).Text);
            Assert.Equal(0, worker.Limit);
        }
        finally { AppDomain.CurrentDomain.SetData(selection, previous); Directory.Delete(root, true); }
    }
}
