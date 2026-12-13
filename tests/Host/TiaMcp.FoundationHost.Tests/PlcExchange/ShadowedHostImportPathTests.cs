using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.FoundationHost;
using Xunit;
using TiaMcp.McpSdk;

// RepairAndReimportPlcBlock and ImportPlcTagTablesFromDirectory are registered as canonical batch tools (CanonicalBatchTools.Apply).
// Their host implementations (PlcReadModifyTools, PlcSoftwarePortService) import through the worker's artifact actions or
// ImportTagTables with overwrite and no replacement plan, and do not check expectedPlanHash. These rows fail if a host
// implementation becomes the served tool again.
[Collection(BundleSelectionCollection.Name)]
public sealed class ShadowedHostImportPathTests
{
    private const string Project = "C:/Fixture/Shadow.ap21";

    [Theory]
    [InlineData("RepairAndReimportPlcBlock")]
    [InlineData("ImportPlcTagTablesFromDirectory")]
    public async Task Served_batch_tool_refuses_a_foreign_plan_before_any_worker_import(string tool)
    {
        using var worker = new SessionWorker();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker);
        using var session = fixture.EnterSession();
        string dir = Path.Combine(fixture.Root, "tags");
        Directory.CreateDirectory(dir);
        File.Copy(Path.Combine(CatalogExampleFiles.Repository, "tests/Host/TiaMcp.ToolPipeline.Tests/Fixtures/TableExchange/tags-v14sp1.xml"),
            Path.Combine(dir, "Tags.xml"));
        var arguments = new JsonObject { ["softwarePath"] = "PLC_1", ["overwrite"] = true, ["dryRun"] = false, ["confirm"] = true,
            ["expectedProjectFile"] = Project, ["expectedPlanHash"] = new string('0', 64) };
        if (tool == "RepairAndReimportPlcBlock") { arguments["importPath"] = CatalogExampleFiles.BlockXml; arguments["compileAfter"] = false; }
        else { arguments["folderPath"] = ""; arguments["sourceDirectory"] = dir; }
        var body = (await fixture.Call(tool, arguments)).Structured()!;
        Assert.True((string?)body["error"]?["code"] == "PLAN_STALE", body.ToJsonString());
        Assert.Equal("batch-plan", (string?)body["error"]?["details"]?["reason"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.DoesNotContain(worker.Calls, call => call.EndsWith(":importBlock") || call.EndsWith(":importTagTable"));
        // The host directory path would also send ImportTagTables with overwrite and no expectedPlanHash.
        Assert.DoesNotContain(worker.Calls, call => call.StartsWith("ImportTagTables:write", StringComparison.Ordinal));
        Assert.DoesNotContain(worker.Calls, call => call.StartsWith("ImportBlocks:write", StringComparison.Ordinal));
    }

    private sealed class SessionWorker : IFoundationSessionWorker
    {
        internal readonly List<string> Calls = new();
        public string ApprovalIdentity => new JsonObject { ["identity"] = new JsonObject { ["tiaMajorVersion"] = 21, ["processId"] = 42,
            ["processStartUtc"] = "2026-12-01T00:00:00Z", ["projectPath"] = Project, ["projectName"] = "Shadow", ["generation"] = 1 } }.ToJsonString();
        public bool Bundled => false;
        public bool SharedSession => false;
        public TiaMcp.Logic.ModelContextProtocol.ImportStagingSession? StagingOwner => null;
        public IDisposable? EnterRequest(ModelContextProtocol.Server.RequestContext<CallToolRequestParams> request) => null;
        public Task<IDisposable?> AcquireLane(CancellationToken token) => Task.FromResult<IDisposable?>(null);
        public void ActivateLane(IDisposable? lane) { }
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            bool preview = (bool?)arguments["dryRun"] == true;
            Calls.Add(operation + ":" + (preview ? "preview" : "write") + ":" + (string?)arguments["request"]?["Action"]);
            if (operation == "ReadState")
                return Task.FromResult<JsonNode?>(new JsonObject { ["ProjectFile"] = Project, ["ProcessId"] = 42, ["IsAttached"] = true });
            return Task.FromResult<JsonNode?>(new JsonObject { ["Executed"] = !preview, ["ProjectFile"] = Project,
                ["PlanHash"] = new string('a', 64), ["TargetState"] = new JsonArray(), ["Found"] = true });
        }
        public void Dispose() { }
    }
}
