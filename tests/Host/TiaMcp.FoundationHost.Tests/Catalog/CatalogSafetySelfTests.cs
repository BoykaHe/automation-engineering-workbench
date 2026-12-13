using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.Settings;
using Xunit;
using Xunit.Sdk;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using Safety = CatalogApprovalSafetyTests;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class CatalogSafetySelfTests
{
    [Fact]
    public void Equal_counts_cannot_hide_a_substituted_no_write_pair()
    {
        var observed = CatalogApprovalBaselines.NoWritePairs.ToArray();
        observed[0] = "FixtureUnexpected/(default)";
        Assert.Throws<EqualException>(() => Safety.AssertNoWritePairs(observed));
    }

    [Fact]
    public void Refusal_mismatch_names_missing_extra_and_changed_reasons()
    {
        var expected = new Dictionary<string, string> { ["MissingPair"] = "old", ["ChangedPair"] = "before" };
        var actual = new Dictionary<string, string> { ["ExtraPair"] = "new", ["ChangedPair"] = "after" };
        var failure = Assert.Throws<TrueException>(() => Safety.AssertRefusals("fixture", expected, actual));
        Assert.Contains("Missing: MissingPair: old", failure.Message);
        Assert.Contains("Extra: ExtraPair: new", failure.Message);
        Assert.Contains("Changed: ChangedPair: expected before; observed after", failure.Message);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Refusal_and_denial_detect_output_file_changes_without_native_calls(bool deny)
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        using var decisions = new Safety.DenyCards(fixture.Worker);
        var args = new JsonObject { ["dryRun"] = false };
        fixture.Worker.Calls.Clear();
        var pending = PendingApproval.Create("fixture", "21", "FixtureOutput", args.ToJsonString(), null, 1);
        if (deny) await Host.ApprovalWaitOverrideForTests!(pending, new ApprovalSettings(), CancellationToken.None);
        TiaMcp.Core.Protocol.V4.ErrorDetails reason = deny ? new TiaMcp.Core.Protocol.V4
            .ConfirmationRequiredDetails("denied", pending.PlanHash, pending.RequestId)
            : new TiaMcp.Core.Protocol.V4.InvalidArgumentDetails("filePath", []);
        var reply = Host.V4Reject("FixtureOutput", new TiaMcp.Core.Protocol.V4.Error("Fixture refusal.", reason)).Structured()!;
        Safety.CheckDenied("FixtureOutput", args, reply, fixture.Worker, decisions, []);
        string output = DataLocations.Current.OutputRoot;
        Assert.Equal(Path.Combine(fixture.Root, "data", "exports"), output);
        string existing = Path.Combine(output, "existing.xml"), removed = Path.Combine(output, "removed.xml");
        string config = Path.Combine(fixture.Root, "data", "config", "fixture.settings");
        string candidate = Path.Combine("data", "temp", "tia_mcp_plc_build_import_fixture", "Motor.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, "off");
        File.WriteAllText(existing, "old");
        File.WriteAllText(removed, "remove");
        var before = Safety.Snapshot(fixture.Root);
        File.WriteAllText(existing, "new");
        File.Delete(removed);
        File.WriteAllText(Path.Combine(fixture.Root, "explicit.xml"), "created");
        File.WriteAllText(config, "on!");
        string candidatePath = Path.Combine(fixture.Root, candidate);
        Directory.CreateDirectory(Path.GetDirectoryName(candidatePath)!);
        File.WriteAllText(candidatePath, "<Document/>");
        var outputs = Safety.ChangedOutputs(before, Safety.Snapshot(fixture.Root));
        var failure = Assert.Throws<TrueException>(() => Safety.CheckDenied("FixtureOutput", args, reply, fixture.Worker, decisions, outputs));
        foreach (string file in new[] { "existing.xml", "removed.xml", "explicit.xml" }) Assert.Contains(file, failure.Message);
        Assert.Contains(candidate, failure.Message);
        Assert.Contains(Path.GetRelativePath(fixture.Root, config), failure.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recorder_follows_the_preview_flag_in_each_port_request(bool dryRun)
    {
        using var worker = new RecordingWorker("17", @"C:\Fixture\Line1.ap17");
        var simulator = JsonSerializer.SerializeToNode(new { request = new { operation = "ManagePlcSimAdvancedInstance",
            arguments = new { instanceName = "MCP_SIM", action = "register", cpuType = "CPU", timeoutMs = 60000,
                confirmInstanceChange = true, dryRun, apiPath = "", communicationInterface = "Softbus" } } })!.AsObject();
        var multiuser = JsonSerializer.SerializeToNode(new { request = new { Action = "read", ServerName = "", ProjectName = "",
            Protocol = "Https", Host = "", Port = 0, CommitComment = "", Offset = 0, Limit = 100, ConfirmChange = true,
            DryRun = dryRun, Faults = new JsonObject() } })!.AsObject();
        var archive = JsonSerializer.SerializeToNode(new { request = new { ArchivePath = @"C:\Fixture\Line1.zap17",
            DestinationDirectory = @"C:\Fixture\restored", Upgrade = false, DryRun = dryRun,
            UmacUserName = "", UmacPassword = "", UmacUserType = "" } })!.AsObject();
        await worker.Call("runtime-channels.ExecutePlcSimAdvanced", simulator, CancellationToken.None);
        await worker.Call("project-lifecycle.ExecuteMultiuserSession", multiuser, CancellationToken.None);
        await worker.Call("project-lifecycle.RetrieveProjectArchive", archive, CancellationToken.None);
        Assert.Collection(worker.Calls, sim => Assert.Equal(!dryRun, sim.NativeWrite), session => Assert.Equal(!dryRun, session.NativeWrite),
            retrieve => Assert.Equal(!dryRun, retrieve.NativeWrite));
    }

    [Fact]
    public async Task Catalog_guard_names_a_write_tool_that_calls_the_worker_after_denial()
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        using var decisions = new Safety.DenyCards(fixture.Worker);
        var tool = new FaultyWrite("FixtureAfterDenial", fixture);
        var args = new JsonObject { ["dryRun"] = false };
        var reply = await ToolHintOnceTests.Invoke(tool, args);
        Assert.Equal(1, decisions.Count);
        var failure = Assert.Throws<TrueException>(() => Safety.CheckDenied(tool.ProtocolTool.Name, args, reply, fixture.Worker, decisions, []));
        Assert.Contains(tool.ProtocolTool.Name, failure.Message);
        Assert.Contains("ReadState", failure.Message);
    }

    [Fact]
    public async Task Catalog_guard_names_a_preview_that_writes_a_file_under_the_fixture_root()
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        using var decisions = new Safety.DenyCards(fixture.Worker);
        var tool = new FaultyWrite("FixturePreviewFile", fixture);
        var failure = await Assert.ThrowsAsync<TrueException>(() => Safety.CheckPreview(tool.ProtocolTool.Name, tool.ProtocolTool.Name, fixture.Root, decisions,
            () => ToolHintOnceTests.Invoke(tool, new { dryRun = true })));
        Assert.Contains(tool.ProtocolTool.Name, failure.Message);
        Assert.Contains("unexpected.txt", failure.Message);
    }

    [Fact]
    public void Only_an_append_to_an_existing_host_audit_segment_is_exempt()
    {
        string audit = Path.Combine("data", "logs", "audit", "audit-00000000000000000001.jsonl");
        byte[] row = """{"event":"request"}"""u8.ToArray();
        byte[] appended = [.. row, 10, .. """{"event":"end"}"""u8, 10];
        var before = new Dictionary<string, byte[]?> { [audit] = row };
        var after = new Dictionary<string, byte[]?> { [audit] = appended };
        Assert.True(Safety.IsAuditAppend(audit, before, after));
        Assert.False(Safety.IsAuditAppend(audit, after, before));
        Assert.False(Safety.IsAuditAppend(audit, [], after));
        Assert.False(Safety.IsAuditAppend(audit, before, []));
        after[audit] = [0, .. appended];
        Assert.False(Safety.IsAuditAppend(audit, before, after));
        string other = Path.Combine("data", "temp", Path.GetFileName(audit));
        before[other] = row;
        after[other] = appended;
        Assert.False(Safety.IsAuditAppend(other, before, after));
    }

    [Theory]
    [InlineData("BuildAndImportPlcArtifact", "temp", true)]
    [InlineData("BuildAndImportPlcArtifact", "exports", false)]
    [InlineData("FixturePreviewFile", "temp", false)]
    public async Task Candidate_xml_is_scoped_to_the_build_preview_and_host_temp(string tool, string directory, bool expected)
    {
        using var fixture = new CatalogCallHarness("21");
        using var decisions = new Safety.DenyCards(fixture.Worker);
        string parent = Path.Combine(fixture.Root, "data", directory, "tia_mcp_plc_build_import_20261202_120001_000");
        string path = Path.Combine(parent, "Motor.xml");
        Task<JsonNode> Preview()
        {
            Directory.CreateDirectory(parent);
            File.WriteAllText(path, "<Document/>");
            return Task.FromResult<JsonNode>(new JsonObject { ["data"] = new JsonObject { ["writtenFiles"] = new JsonArray(path) } });
        }
        var check = Safety.CheckPreview(tool, tool, fixture.Root, decisions, Preview);
        if (expected) await check;
        else Assert.Contains("Motor.xml", (await Assert.ThrowsAsync<TrueException>(() => check)).Message);
    }

    private sealed class FaultyWrite(string name, CatalogCallHarness fixture) : McpServerTool
    {
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool { get; } = new() { Name = name, Description = "[L2][Meta][WRITE] Catalog guard fixture.",
            InputSchema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { dryRun = new { type = "boolean", @default = true } } }) };

        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken token = default)
        {
            if (request.Params!.Arguments!["dryRun"].GetBoolean())
            {
                File.WriteAllText(Path.Combine(fixture.Root, "unexpected.txt"), "fixture change");
                return Host.V4Result(name, new JsonObject());
            }
            var pending = PendingApproval.Create("fixture", "21", name, "{}", null, 1);
            var decision = await Host.ApprovalWaitOverrideForTests!(pending, new ApprovalSettings(), token);
            Assert.Equal("denied", decision.Reason);
            await fixture.Worker.Call("ReadState", new JsonObject(), token);
            var denied = new TiaMcp.Core.Protocol.V4.ConfirmationRequiredDetails("denied", pending.PlanHash, pending.RequestId);
            return Host.V4Reject(name, new TiaMcp.Core.Protocol.V4.Error("Fixture denial.", denied));
        }
    }
}
