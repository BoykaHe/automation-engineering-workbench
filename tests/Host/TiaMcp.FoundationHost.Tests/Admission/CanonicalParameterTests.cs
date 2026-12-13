using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using Xunit;
using TiaMcp.McpSdk;

public sealed class CanonicalParameterTests
{
    public static IEnumerable<object[]> Releases() => new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" }
        .Select(release => new object[] { release });

    [Theory]
    [InlineData("exportPath: existing directory.", "existing directory.")]
    [InlineData("Copy exportPath: from the preview.", "Copy exportPath: from the preview.")]
    [InlineData("Example: C:\\Exports.", "Example: C:\\Exports.")]
    public void Canonical_directory_description_embeds_the_legacy_explanation(string original, string explanation)
    {
        var schema = JsonSerializer.SerializeToElement(new { properties = new { exportPath = new { type = "string", description = original } } });
        var properties = CanonicalToolParameters.Schema("ExportPlcBlocks", schema).GetProperty("properties");
        Assert.StartsWith("Absolute output directory on the TIA host. " + explanation + " Supply",
            properties.GetProperty("exportDirectory").GetProperty("description").GetString());
        Assert.StartsWith(original + " Deprecated alias",
            properties.GetProperty("exportPath").GetProperty("description").GetString());
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Adapter_refusal_on_a_canonical_call_names_the_canonical_field(string release)
    {
        string file = Path.Combine(Path.GetTempPath(), "vmfix-11d-" + Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(file, "<Document />");
        try
        {
            var tool = new TiaMcp.FoundationHost.CanonicalParameterTool(new RefusingExportTool(release), release);
            foreach (string field in new[] { "exportFile", "exportPath" })
            {
                var result = await tool.InvokeAsync(Request(tool, new JsonObject { [field] = file }));
                Assert.True(result.IsError);
                Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()!["error"]!["code"]);
                Assert.Equal("/" + field, (string?)result.Structured()!["error"]!["details"]!["parameter"]);
                Assert.Equal(new[] { "/" + field }, result.Structured()!["error"]!["details"]!["parameters"]!
                    .AsArray().Select(value => (string?)value));
                Assert.Equal(field == "exportPath" ? 1 : 0, result.Structured()!["meta"]!["warnings"]!.AsArray().Count);
                Assert.True(JsonNode.DeepEquals(result.Structured(), JsonNode.Parse(((TextContentBlock)result.Content.Single()).Text)));
            }
            Assert.Equal("<Document />", File.ReadAllText(file));
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("ExportPlcBlocks", "exportDirectory", "exportPath")]
    [InlineData("ImportPlcBlocksFromDirectory", "sourceDirectory", "dir")]
    [InlineData("ExportDeviceAml", "exportFile", "exportPath")]
    [InlineData("ExportDeviceAml", "exportDirectory", "exportPath")]
    public void Adapter_pointers_translate_only_the_alias_the_caller_used(string name, string canonical, string legacy)
    {
        var original = TiaMcp.FoundationHost.CanonicalParameterTool.Reject("21", name,
            new Error("Fixture refusal.", new InvalidArgumentDetails("/" + legacy, Array.Empty<string>(),
                new[] { "/" + legacy, "/other" }, "fixture target")));
        var input = new JsonObject { [canonical] = "C:/Exports/Target" };
        var result = TiaMcp.FoundationHost.CanonicalParameterTool.Decorate(name, input, original);
        Assert.Equal("/" + canonical, (string?)result.Structured()!["error"]!["details"]!["parameter"]);
        Assert.Equal(new[] { "/" + canonical, "/other" }, result.Structured()!["error"]!["details"]!["parameters"]!
            .AsArray().Select(value => (string?)value));
        Assert.Equal("fixture target", (string?)result.Structured()!["error"]!["details"]!["expected"]);
        Assert.Equal("/" + legacy, (string?)original.Structured()!["error"]!["details"]!["parameter"]);
        Assert.True(JsonNode.DeepEquals(result.Structured(), JsonNode.Parse(((TextContentBlock)result.Content.Single()).Text)));
        var omitted = TiaMcp.FoundationHost.CanonicalParameterTool.Decorate(name, new JsonObject(), original);
        Assert.Same(original, omitted);
        input[legacy] = "C:/Exports/Legacy";
        var both = TiaMcp.FoundationHost.CanonicalParameterTool.Decorate(name, input, original);
        Assert.Equal("/" + legacy, (string?)both.Structured()!["error"]!["details"]!["parameter"]);
        Assert.Single(both.Structured()!["meta"]!["warnings"]!.AsArray());
    }

    private sealed class RefusingExportTool(string release) : McpServerTool
    {
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool => new CapturingTool("ExportPlcTagTable", "exportPath", true, release).ProtocolTool;
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request,
            CancellationToken cancellationToken = default)
        {
            var refusal = Assert.Throws<TiaMcp.Adapters.Contracts.AdapterPreconditionException>(() =>
                TiaMcp.Adapters.PlcFoundationPolicy.XmlOutput(request.Params!.Arguments!["exportPath"].GetString()!));
            return ValueTask.FromResult(TiaMcp.FoundationHost.CanonicalParameterTool.Reject(release, ProtocolTool.Name,
                new Error("Choose a new XML file; existing files are never overwritten.",
                    new InvalidArgumentDetails(refusal.ParamName, Array.Empty<string>()))));
        }
    }

    [Theory]
    [InlineData("14sp1")]
    [InlineData("15.1")]
    [InlineData("16")]
    [InlineData("17")]
    [InlineData("18")]
    [InlineData("19")]
    [InlineData("20")]
    [InlineData("21")]
    public void Export_schema_separates_directory_and_file_and_retains_old_alias(string release)
    {
        using var selected = new ReleaseScope(release);
        using var worker = new FakeWorker();
        var tools = LegacyHostToolRegistry.Create(worker, release, false);
        var directory = tools.Single(t => t.ProtocolTool.Name == "ExportPlcBlocks").ProtocolTool.InputSchema.GetProperty("properties");
        Assert.True(directory.TryGetProperty("exportDirectory", out var target));
        Assert.Equal("string", target.GetProperty("type").GetString());
        Assert.False(target.TryGetProperty("default", out _));
        Assert.True(directory.TryGetProperty("exportPath", out var alias));
        Assert.Contains("5.0", alias.GetProperty("description").GetString());
        var file = tools.Single(t => t.ProtocolTool.Name == "ExportPlcTagTable").ProtocolTool.InputSchema.GetProperty("properties");
        Assert.True(file.TryGetProperty("exportFile", out _));
    }

    [Theory]
    [InlineData("14sp1")]
    [InlineData("19")]
    [InlineData("20")]
    [InlineData("21")]
    public async Task Canonical_and_legacy_calls_reach_the_same_parameter_and_only_legacy_warns(string release)
    {
        var inner = new CapturingTool("ExportPlcTagTable", "exportPath", true, release);
        var tool = new TiaMcp.FoundationHost.CanonicalParameterTool(inner, release);
        const string path = "C:/Exports/Tags.xml";
        var canonical = await tool.InvokeAsync(Request(tool, new JsonObject { ["exportFile"] = path }));
        Assert.Equal(path, (string?)inner.Last!["exportPath"]);
        Assert.Empty(canonical.Structured()!["meta"]!["warnings"]!.AsArray());
        var legacy = await tool.InvokeAsync(Request(tool, new JsonObject { ["exportPath"] = path }));
        Assert.Equal(path, (string?)inner.Last!["exportPath"]);
        var warning = Assert.Single(legacy.Structured()!["meta"]!["warnings"]!.AsArray())!;
        Assert.Equal("DEPRECATED_PARAMETER", (string?)warning["code"]);
        Assert.Equal("/exportPath", (string?)warning["details"]!["parameter"]);
        Assert.Equal(2, inner.Calls);
        Assert.Equal(release, (string?)legacy.Structured()!["meta"]!["releaseKey"]);
    }

    [Theory]
    [InlineData("{\"exportFile\":\"\"}")]
    [InlineData("{\"exportFile\":null}")]
    [InlineData("{\"exportFile\":\"relative.xml\"}")]
    [InlineData("{\"exportFile\":\"C:/Exports/Tags.xml\",\"exportPath\":\"C:/Exports/Other.xml\"}")]
    public async Task Invalid_canonical_forms_are_refused_without_dispatch(string json)
    {
        var inner = new CapturingTool("ExportPlcTagTable", "exportPath", true);
        var tool = new TiaMcp.FoundationHost.CanonicalParameterTool(inner, "21");
        var result = await tool.InvokeAsync(Request(tool, JsonNode.Parse(json)!.AsObject()));
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()!["error"]!["code"]);
        Assert.Equal("not-started", (string?)result.Structured()!["meta"]!["execution"]);
        Assert.Equal(0, inner.Calls);
    }

    [Fact]
    public async Task Omitted_optional_output_stays_omitted_and_blank_legacy_keeps_its_meaning()
    {
        var inner = new CapturingTool("WritePlcSclSourceFile", "outputPath", false);
        var tool = new TiaMcp.FoundationHost.CanonicalParameterTool(inner, "21");
        await tool.InvokeAsync(Request(tool, new JsonObject()));
        Assert.False(inner.Last!.ContainsKey("outputPath"));
        var legacy = await tool.InvokeAsync(Request(tool, new JsonObject { ["outputPath"] = "" }));
        Assert.Equal("", (string?)inner.Last!["outputPath"]);
        Assert.Single(legacy.Structured()!["meta"]!["warnings"]!.AsArray());
    }

    [Fact]
    public async Task Default_output_is_stable_and_does_not_create_files_during_preview()
    {
        string directory = Path.Combine(Path.GetTempPath(), "des4-default-" + Guid.NewGuid().ToString("N"));
        var inner = new CapturingTool("ExportPlcTagTable", "exportPath", true);
        var tool = new TiaMcp.FoundationHost.CanonicalParameterTool(inner, "21", () => directory);
        await tool.InvokeAsync(Request(tool, new JsonObject()));
        string path = (string)inner.Last!["exportPath"]!;
        await tool.InvokeAsync(Request(tool, new JsonObject()));
        Assert.Equal(Path.Combine(directory, "ExportPlcTagTable.xml"), path);
        Assert.Equal(path, (string?)inner.Last!["exportPath"]);
        Assert.False(Directory.Exists(directory));
    }

    [Theory]
    [InlineData("14sp1")]
    [InlineData("19")]
    [InlineData("20")]
    [InlineData("21")]
    public async Task Device_array_preserves_group_order_and_legacy_string_warns(string release)
    {
        var inner = new CapturingTool("GetDeviceInfo", "devicePath", true);
        var tool = new TiaMcp.FoundationHost.CanonicalParameterTool(inner, release);
        var canonical = await tool.InvokeAsync(Request(tool, new JsonObject { ["devicePath"] = new JsonArray("Group", "Station") }));
        Assert.Equal("device-groups/Group/devices/Station", (string?)inner.Last!["devicePath"]);
        Assert.Empty(canonical.Structured()!["meta"]!["warnings"]!.AsArray());
        var legacy = await tool.InvokeAsync(Request(tool, new JsonObject { ["devicePath"] = "Station" }));
        Assert.Equal("Station", (string?)inner.Last!["devicePath"]);
        Assert.Single(legacy.Structured()!["meta"]!["warnings"]!.AsArray());
    }

    [Fact]
    public void File_and_directory_are_not_silently_reinterpreted()
    {
        var error = CanonicalToolParameters.ValidateAliases("ExportDeviceAml", new JsonObject { ["exportFile"] = Path.GetTempPath() });
        Assert.Equal("/exportFile", Assert.IsType<InvalidArgumentDetails>(error!.Details).Parameter);
        Assert.NotNull(CanonicalToolParameters.ValidateAliases("WritePlcSclSourceFile", new JsonObject { ["exportFile"] = "C:/Exports/NoExtension" }));
        Assert.NotNull(CanonicalToolParameters.ValidateAliases("ManageMachineDescription",
            new JsonObject { ["exportFile"] = "C:/Exports/model.csv", ["format"] = "csv" }));
    }

    [Theory]
    [InlineData("14sp1")]
    [InlineData("19")]
    [InlineData("20")]
    [InlineData("21")]
    public void Nested_binding_uses_the_same_canonical_schema_as_discovery(string release)
    {
        using var selected = new ReleaseScope(release);
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var shared = LegacyHostToolRegistry.Create(worker, release, false, hostPorts: false);
        using var pipeline = new TiaMcp.FoundationHost.ToolHostPipeline(release, worker, shared);
        using var session = pipeline.EnterSession();
        var context = TiaMcp.FoundationHost.HostConfiguration.Current;
        var args = new ToolArguments(JsonSerializer.SerializeToElement(new { exportFile = "C:/Exports/content.txt", exportId = "fixture" }));
        Assert.Null(context.Invoker!.Bind("SaveExportContent", args, out var call));
        Assert.NotNull(call);
        var device = new ToolArguments(JsonSerializer.SerializeToElement(new { devicePath = new[] { "Group", "Station" } }));
        Assert.Null(context.Invoker.Bind("GetDeviceInfo", device, out call));
        Assert.NotNull(call);
        Assert.Equal(0, worker.Calls);
    }

    [Fact]
    public void Default_output_is_materialized_before_the_approval_card()
    {
        using var selected = new ReleaseScope("21");
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var shared = LegacyHostToolRegistry.Create(worker, "21", false, hostPorts: false);
        using var pipeline = new TiaMcp.FoundationHost.ToolHostPipeline("21", worker, shared);
        using var session = pipeline.EnterSession();
        var context = TiaMcp.FoundationHost.HostConfiguration.Current;
        context.ExportDirectory = Path.Combine(Path.GetTempPath(), "des4-approval-" + Guid.NewGuid().ToString("N"));
        var input = new ToolArguments(JsonSerializer.SerializeToElement(new { exportId = "fixture" }));
        var effective = TiaMcp.FoundationHost.CanonicalParameterTool.ApplyDefaults("SaveExportContent", input);
        var approval = TiaMcp.Shared.PendingApproval.Create("fixture", "21", "SaveExportContent", effective.Json.GetRawText(), null, 30);
        Assert.Equal(Path.Combine(context.ExportDirectory, "SaveExportContent.txt"), Assert.Single(approval.Operations).Target);
        Assert.False(Directory.Exists(context.ExportDirectory));
    }

    [Fact]
    public void Mapping_timing_is_reported_without_a_timing_gate()
    {
        var input = new JsonObject { ["exportFile"] = "C:/Exports/Tags.xml", ["dryRun"] = true };
        const int iterations = 10000;
        for (int i = 0; i < 1000; i++) CanonicalToolParameters.LegacyArguments("ExportPlcTagTable", input);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++) input.DeepClone();
        double before = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        for (int i = 0; i < iterations; i++) CanonicalToolParameters.LegacyArguments("ExportPlcTagTable", input);
        double after = timer.Elapsed.TotalMilliseconds;
        Console.WriteLine($"DES-4 mapping, {iterations} copies: before={before:F3} ms; after={after:F3} ms; " +
            "managed copy/adaptation only, no TIA calls.");
        Assert.Equal("C:/Exports/Tags.xml", (string?)input["exportFile"]);
    }

    private static RequestContext<CallToolRequestParams> Request(McpServerTool tool, JsonObject arguments) =>
        new(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() { Name = tool.ProtocolTool.Name,
            Arguments = arguments.Deserialize<Dictionary<string, JsonElement>>() });

    private sealed class ReleaseScope : IDisposable
    {
        private readonly string previous = TiaMcp.FoundationHost.HostConfiguration.ReleaseKey;
        private readonly string profile = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.ResolvedProfile();
        internal ReleaseScope(string release)
        {
            TiaMcp.FoundationHost.HostConfiguration.ReleaseKey = release;
            TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.SetProfileOverride("full");
        }
        public void Dispose()
        {
            TiaMcp.FoundationHost.HostConfiguration.ReleaseKey = previous;
            TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.SetProfileOverride(profile);
        }
    }

    private sealed class CapturingTool : McpServerTool
    {
        private readonly Tool tool;
        private readonly string release;
        internal JsonObject? Last;
        internal int Calls;
        internal CapturingTool(string name, string parameter, bool required, string release = "21")
        {
            this.release = release;
            tool = new Tool { Name = name, InputSchema = JsonSerializer.SerializeToElement(new JsonObject {
                ["type"] = "object", ["additionalProperties"] = false,
                ["properties"] = new JsonObject { [parameter] = new JsonObject { ["type"] = "string" } },
                ["required"] = required ? new JsonArray(parameter) : new JsonArray()
            }) };
        }
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool => tool;
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Last = JsonSerializer.SerializeToNode(request.Params!.Arguments)!.AsObject();
            var meta =
                new Meta(DateTimeOffset.UtcNow, release, tool.Name, "test", Outcome.Succeeded, Execution.ReadOnly, BehaviorPolicy.NotApplicable, Completeness
                    .Complete, null, Array.Empty<Warning>());
            var body = JsonNode.Parse(V4Json.Serialize(Envelope.Create(new { value = true }, null, meta)))!;
            return ValueTask.FromResult(new CallToolResult { IsError = false, StructuredContent = StructuredContentBoundary.ToElement(body),
                Content = new[] { new TextContentBlock { Text = body.ToJsonString() } } });
        }
    }
}
