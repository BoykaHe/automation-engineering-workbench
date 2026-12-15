using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Tests.Shared;
using TiaMcp.FoundationHost;
using TiaMcp.FoundationHost.Tests;
using TiaMcp.Core.Protocol.Locations;
using Xunit;
using TiaMcp.McpSdk;

public sealed class BatchSoftwarePathTests
{
    private const string Exact = "devices/Station/PLC";

    [Theory, MemberData(nameof(B3HostPortsTests.Releases), MemberType = typeof(B3HostPortsTests))]
    public async Task Alias_resolves_once_and_an_exact_path_goes_directly_to_the_batch(string release)
    {
        using var fixture = new Fixture(release);
        var alias = fixture.Export("plc");
        var result = await fixture.Worker.Call("ExportBlocks", alias, CancellationToken.None);
        Assert.Equal(Exact, (string?)result?["SoftwarePath"]);
        Assert.Equal("plc", (string?)alias["softwarePath"]);
        await fixture.Worker.Call("ExportBlocks", fixture.Export(Exact), CancellationToken.None);
        Assert.Equal(new[] { "ReadSoftwareInfo", "ExportBlocks", "ExportBlocks" }, fixture.Methods);
        Assert.Equal(new[] { "plc", Exact, Exact }, fixture.Calls.Select(c => (string?)c["arguments"]?["softwarePath"]));
    }

    [Theory, InlineData("Shared", "INVALID_ARGUMENT", "devices/A/Shared, devices/B/Shared")]
    [InlineData("Missing", "NOT_FOUND", "PLC software not found")]
    public async Task Alias_refusal_keeps_the_worker_diagnostic_before_batch_dispatch(string alias, string code, string diagnostic)
    {
        using var fixture = new Fixture("21");
        var body = await fixture.Invoke("ExportPlcBlocks", fixture.Export(alias));
        Assert.Equal(code, (string?)body["error"]?["code"]);
        Assert.Contains(diagnostic, (string?)body["error"]?["message"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.Equal(new[] { "ReadSoftwareInfo" }, fixture.Methods);
    }

    [Theory, InlineData("Shared", "INVALID_ARGUMENT", "devices/A/Shared, devices/B/Shared", true)]
    [InlineData("Missing", "NOT_FOUND", "PLC software not found", true)]
    [InlineData("Shared", "INVALID_ARGUMENT", "devices/A/Shared, devices/B/Shared", false)]
    [InlineData("Missing", "NOT_FOUND", "PLC software not found", false)]
    public async Task Technology_inventory_returns_the_selector_refusal(string alias, string code, string diagnostic, bool canonical)
    {
        using var fixture = new Fixture("21");
        const string name = "ExportTechnologyObjectsToDirectory";
        fixture.Reply("ReadState", new JsonObject { ["ProjectFile"] = "C:/fixture.ap21", ["IsAttached"] = true, ["ProcessId"] = 123 });
        var source = new FoundationV4Tool(FamilyToolContract.Create(fixture.Worker, "21").Single(t => t.ProtocolTool.Name == name), "21");
        var batch = new CanonicalBatchTools.BatchTool(source.ProtocolTool, new Dictionary<string, McpServerTool> { [name] = source },
            "21", () => new JsonObject { ["projectPath"] = "C:/fixture.ap21", ["processId"] = 123 });
        var body = await ToolHintOnceTests.Invoke(canonical ? batch : source, new { softwarePath = alias, exportDir = fixture.Root });
        Assert.True((string?)body["error"]?["code"] == code, body.ToJsonString());
        Assert.Contains(diagnostic, (string?)body["error"]?["message"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.DoesNotContain("plc-technology.ExecutePlcOrganisation", fixture.Methods);
        Assert.Single(fixture.Methods, method => method == "ReadSoftwareInfo");
    }

    [Fact]
    public async Task Cross_reference_preview_and_export_use_the_same_exact_path()
    {
        using var fixture = new Fixture("21");
        var body = await fixture.Invoke("AnalyzePlcCrossReferences", new JsonObject { ["softwarePath"] = "Station" });
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal(Exact, (string?)body["data"]?["softwarePath"]);
        Assert.Equal("Main", (string?)body["data"]?["analysis"]?["rows"]?[0]?["name"]);
        Assert.Equal(new[] { "ReadSoftwareInfo", "ExportBlocks", "ExportBlocks" }, fixture.Methods);
        Assert.All(fixture.Calls.Skip(1), call => Assert.Equal(Exact, (string?)call["arguments"]?["softwarePath"]));
    }

    [Theory]
    [InlineData("watch", "Missing", "NOT_FOUND"), InlineData("watch", "Shared", "INVALID_ARGUMENT")]
    [InlineData("force", "Missing", "NOT_FOUND"), InlineData("force", "Shared", "INVALID_ARGUMENT")]
    public async Task Canonical_watch_inventory_preserves_the_PLC_selection_refusal(string kind, string alias, string code)
    {
        using var fixture = new Fixture("21");
        const string name = "ExportPlcWatchTablesToDirectory";
        fixture.Reply("ReadState", new JsonObject { ["ProjectFile"] = "C:/fixture.ap21", ["IsAttached"] = true, ["ProcessId"] = 123 });
        var ports = FamilyToolContract.Create(fixture.Worker, "21");
        var reader = kind == "force" ? ports.Single(t => t.ProtocolTool.Name == "ListPlcForceTables")
            : FoundationTools.Create(fixture.Worker, "21").Single(t => t.ProtocolTool.Name == "ListPlcWatchTables");
        var batch = new CanonicalBatchTools.BatchTool(ports.Single(t => t.ProtocolTool.Name == name).ProtocolTool,
            new Dictionary<string, McpServerTool> { [reader.ProtocolTool.Name] = new FoundationV4Tool(reader, "21") },
            "21", () => new JsonObject { ["projectPath"] = "C:/fixture.ap21", ["processId"] = 123 });
        var body = await ToolHintOnceTests.Invoke(batch, new { softwarePath = alias, dir = fixture.Root, tableKind = kind });
        Assert.True((string?)body["error"]?["code"] == code, body.ToJsonString());
        var selector = await fixture.Invoke("ExportPlcBlocks", fixture.Export(alias));
        Assert.Equal((string)selector["error"]!["message"]!, (string?)body["error"]?["message"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.DoesNotContain(fixture.Calls, call => (string?)call["arguments"]?["request"]?["Operation"] == name);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Document_export_compares_the_reply_with_the_resolved_identity(bool wrongIdentity)
    {
        using var fixture = new Fixture("20");
        var args = fixture.Export("PLC");
        var plan = fixture.Export(wrongIdentity ? "devices/Other/PLC" : Exact);
        fixture.Reply("ExportBlocksAsDocuments", BatchDocumentExportTests.Payload(plan));
        var body = await fixture.Invoke("ExportPlcBlocksDocuments", args);
        Assert.Equal(!wrongIdentity, (bool?)body["ok"]);
        Assert.Equal(new[] { "ReadSoftwareInfo", "ExportBlocksAsDocuments" }, fixture.Methods);
        Assert.Equal(Exact, (string?)fixture.Calls.Last()["arguments"]?["softwarePath"]);
    }

    [Theory]
    [InlineData("plc-watch", "ExportPlcWatchTablesToDirectory", "watch")]
    [InlineData("plc-watch", "ExportPlcWatchTablesToDirectory", "force")]
    [InlineData("plc-technology", "ExportTechnologyObjectsToDirectory", "")]
    [InlineData("plc-technology", "ImportTechnologyObjectsFromDirectory", "")]
    [InlineData("plc-software", "SeedProjectFromReference", "importBlockDirectory")]
    [InlineData("plc-software", "SeedProjectFromReference", "importType")]
    public async Task Family_calls_select_the_batch_request_and_preserve_its_other_fields(string family, string tool, string action)
    {
        using var fixture = new Fixture("21");
        var operation = family + ".ExecutePlcOrganisation";
        var request = new PlcSoftwareRequest { Operation = tool, Action = action, SoftwarePath = "PLC" };
        if (family == "plc-watch") { request.Kind = action; request.Action = ""; }
        var args = new JsonObject { ["request"] = JsonSerializer.SerializeToNode(request), ["dryRun"] = true };
        fixture.Reply(operation, JsonSerializer.SerializeToNode(new PlcSoftwareReply())!);
        await fixture.Worker.Call(operation, args, CancellationToken.None);
        bool batch = action != "importType";
        Assert.Equal(batch ? new[] { "ReadSoftwareInfo", operation } : new[] { operation }, fixture.Methods);
        Assert.Equal("PLC", (string?)args["request"]?["SoftwarePath"]);
        var expected = args.DeepClone();
        expected["request"]!["SoftwarePath"] = batch ? Exact : "PLC";
        Assert.True(JsonNode.DeepEquals(expected, fixture.Calls.Last()["arguments"]));
    }

    [Fact]
    public async Task A_queued_call_waits_until_the_resolved_batch_has_finished()
    {
        using var fixture = new Fixture("21", gate: true);
        using var timeout = new CancellationTokenSource(TestDeadlines.Hang);
        var batch = fixture.Worker.Call("ExportBlocks", fixture.Export("PLC"), timeout.Token);
        while (!File.Exists(Path.Combine(fixture.Root, "dispatched")))
        {
            if (batch.IsCompleted) { await batch; Assert.Fail("Batch completed before the resolver reached the gate."); }
            await Task.Delay(10, timeout.Token);
        }
        var second = fixture.Worker.Call("FixtureWriteCount", new JsonObject(), timeout.Token);
        File.WriteAllText(Path.Combine(fixture.Root, "release"), "");
        await Task.WhenAll(batch, second).WaitAsync(timeout.Token);
        Assert.Equal(new[] { "ReadSoftwareInfo", "ExportBlocks", "HostObserve", "FixtureWriteCount", "HostObserve" }, fixture.Methods);
    }

    internal sealed class Fixture : IDisposable
    {
        internal readonly string Root = Directory.CreateTempSubdirectory("tia-batch-alias-").FullName;
        internal readonly WorkerClient Worker;
        private readonly string release;
        private readonly DataLocations? previousData = DataLocations.OverrideForTests.Value;
        private readonly JsonObject script = new() {
            ["exactPath"] = Exact,
            ["adapter.ReadSoftwareInfo"] = JsonSerializer.SerializeToNode(new PlcSoftwareDetails { Name = "PLC", Meta = new {
                softwarePath = Exact, scope = "ordinary PLC software engineering attributes", unreadableAttributes = Array.Empty<string>() } }),
            ["blockXml"] = "<Document><SW.Blocks.FC><AttributeList><Name>Main</Name></AttributeList></SW.Blocks.FC></Document>"
        };
        internal Fixture(string release, bool gate = false, bool gateExport = false)
        {
            this.release = release;
            string exe = TestPaths.WorkerFixture("TiaMcp.PlcWorker.FaultFixture", "TiaMcp.PlcWorker.FaultFixture.exe");
            Assert.True(File.Exists(exe), exe);
            TestPaths.WriteFixtureFile(Path.Combine(Path.GetDirectoryName(exe)!, "TiaMcp.Adapter." + release + ".dll"), "offline fixture identity");
            Worker = new WorkerClient(release, exe, Root, true, timeoutConfig: gateExport ? """{"importExport":1}""" : null)
                { Bundled = false, SharedSession = gate };
            script["gate"] = gate;
            script["gateExport"] = gateExport;
            Save();
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(Root, Root, Root, Root);
        }
        internal JsonObject Export(string path) => new() { ["softwarePath"] = path, ["groupPath"] = "Group", ["exportPath"] = Path.Combine(Root, "out") };
        internal void Reply(string operation, JsonNode reply) { script["adapter." + operation] = reply; Save(); }
        private void Save() => File.WriteAllText(Path.Combine(Root, "batch-replies.json"), script.ToJsonString());
        internal JsonNode[] Calls => File.ReadAllLines(Path.Combine(Root, "calls.jsonl")).Select(line => JsonNode.Parse(line)!).ToArray();
        internal string[] Methods => Calls.Select(call => ((string)call["method"]!)["adapter.".Length..]).ToArray();
        internal async Task<JsonNode> Invoke(string name, JsonObject args)
        {
            var tool = name == "AnalyzePlcCrossReferences" ? PlcCrossReferenceAnalysis.Create(Worker, release)
                : FoundationTools.Create(Worker, release).OfType<FoundationTool>().Single(t => t.ProtocolTool.Name == name);
            var request =
                new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                    Name = name, Arguments = args.Deserialize<Dictionary<string, JsonElement>>() });
            return (await tool.InvokeV4Async(request, release, Guid.NewGuid().ToString("N"), CancellationToken.None)).Structured()!;
        }
        public void Dispose()
        {
            try { Worker.Dispose(); }
            finally { DataLocations.OverrideForTests.Value = previousData; }
            FixtureDirectory.Delete(Root);
        }
    }
}
