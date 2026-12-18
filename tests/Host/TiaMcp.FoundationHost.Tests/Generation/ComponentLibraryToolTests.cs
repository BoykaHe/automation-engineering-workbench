using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Generation.Tests;
using TiaMcp.Logic.Generation;
using Xunit;
using TiaMcp.McpSdk;

public sealed class ComponentLibraryToolTests : IDisposable
{
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "component-tools", Guid.NewGuid().ToString("N"));
    private StandardPackageStore Store => new(Path.GetDirectoryName(ComponentLibraryFixture.Basic)!, Path.Combine(root, "user"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static RequestContext<CallToolRequestParams> Request(string name, object args) =>
        new(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new CallToolRequestParams {
            Name = name, Arguments = JsonSerializer.SerializeToElement(args).Deserialize<Dictionary<string, JsonElement>>() });

    [Theory, MemberData(nameof(GenerationToolTests.Releases), MemberType = typeof(GenerationToolTests))]
    public async Task Served_switches_preview_without_writing(string release)
    {
        const string name = "ManageStandardPackage";
        var tool = new FoundationV4Tool(new GenerationTool(name, release, () => Store), release);
        var actions = tool.ProtocolTool.InputSchema.GetProperty("properties").GetProperty("action").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString());
        Assert.Contains("enable", actions);
        Assert.Contains("disable", actions);
        ComponentLibraryFixture.Install(Store.UserRoot);
        var result = (await tool.InvokeAsync(Request(name, new {
            action = "enable", packageId = ComponentLibraryFixture.Id, version = ComponentLibraryFixture.PackageVersion }))).Structured()!;
        Assert.True((bool?)result["ok"], result.ToJsonString());
        Assert.True((bool?)result["data"]!["enabledForAi"]);
        Assert.StartsWith("sha256:", (string?)result["data"]!["planHash"]);
        Assert.False((bool?)result["data"]!["executed"]);
        Assert.False(File.Exists(Path.Combine(Store.UserRoot, "library-state.json")));
    }

    [Fact]
    public async Task ListStandardPackages_preserves_the_empty_user_store_response()
    {
        const string name = "ListStandardPackages";
        var tool = new GenerationTool(name, "21", () => Store);
        var result = (await tool.InvokeAsync(Request(name, new { }))).Structured()!;
        Assert.Equal(ComponentLibraryFixture.RepositoryOnlyList(Store).ToJsonString(), result["data"]!.ToJsonString());
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Fact]
    public async Task ListStandardPackages_finds_blocks_by_the_hardware_rule_of_their_library()
    {
        const string name = "ListStandardPackages";
        ComponentLibraryFixture.Write(Path.Combine(Store.UserRoot, ComponentLibraryFixture.Id, ComponentLibraryFixture.PackageVersion), (_, library) =>
            library["types"]!.AsArray().Single(t => (string?)t!["id"] == "fb.rc")!["hardwareMatch"] =
                JsonNode.Parse("""[{"orderNumberPrefix":"6SL3210","telegramNumber":105}]"""));
        var tool = new FoundationV4Tool(new GenerationTool(name, "21", () => Store), "21");
        async Task<JsonNode> Call(object args) => (await tool.InvokeAsync(Request(name, args))).Structured()!;
        var match = Assert.Single((await Call(new { typeIdentifier = "OrderNumber:6SL3210-5HB10-1xFx/V5.2.3/S210" }))["data"]!["matches"]!.AsArray())!;
        Assert.Equal("MCP_RC_FB", (string?)match["name"]);
        Assert.Equal("telegramNumber", (string?)Assert.Single(match["matchedRule"]!["notChecked"]!.AsArray()));
        Assert.Empty((await Call(new { orderNumber = "6SL3210-5HB10", telegramNumber = 20 }))["data"]!["matches"]!.AsArray());
        Assert.Equal("/telegramNumber", (string?)(await Call(new { telegramNumber = -1 }))["error"]!["details"]!["parameter"]);
    }

    [Fact]
    public async Task PlanProjectGeneration_refuses_a_component_library_before_project_reads()
    {
        const string name = "PlanProjectGeneration";
        ComponentLibraryFixture.Install(Store.UserRoot);
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var context = TiaMcp.FoundationHost.HostConfiguration.Enter(
            new TiaMcp.FoundationHost.HostSessionContext(worker) { Catalog = new PortedPortalAdmissionTests.Catalog("21") });
        var session = new TiaMcp.ToolPipeline.ModelContextProtocol.GenerationExecutionSession(() => root,
            (_, _, _) => throw new InvalidOperationException("Component libraries must be rejected before project reads."));
        var tool = new GenerationTool(name, "21", () => Store, session);
        var machine = JsonNode.Parse(Store.Load("tiamcp.basic", "1.0.0").ReadFile("examples/machine.json"));
        var args = new { packageId = ComponentLibraryFixture.Id, version = ComponentLibraryFixture.PackageVersion, machine };
        var result = (await tool.InvokeAsync(Request(name, args))).Structured()!;
        Assert.True((string?)result["error"]?["code"] == "INVALID_ARGUMENT", result.ToJsonString());
        Assert.Equal("/standard/package", (string?)result["data"]!["validationErrors"]![0]!["path"]);
        Assert.Equal("kind", (string?)result["data"]!["validationErrors"]![0]!["rule"]);
        var wrapper = new FoundationV4Tool(tool, "21");
        var refusal = (await wrapper.InvokeAsync(Request(name, args))).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)refusal["error"]?["code"]);
        Assert.Equal("not-started", (string?)refusal["meta"]?["execution"]);
    }
}
