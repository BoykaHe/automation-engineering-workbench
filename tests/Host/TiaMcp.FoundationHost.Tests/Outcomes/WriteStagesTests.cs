using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters;
using TiaMcp.Tests.Shared;
using ProtocolHost = TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.FoundationHost;
using TiaMcp.FoundationHost.Tests;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.Core.Protocol.V4;
using Xunit;
using Engine = TiaMcp.FoundationHost;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

public sealed class WriteStagesTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Pending = "not-done", Outside = "not-applicable";
    private static readonly string[] Keys = ["write", "readback", "compile", "save", "download", "behavior"];

    [Fact]
    public void Every_catalog_write_class_tool_has_a_profile_or_a_reason()
    {
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(CatalogExampleFiles.Repository, "manifest", "tools-list.json")))!["tools"]!.AsArray();
        var writes = catalog.Where(row => (string?)row!["operation"] is "WRITE" or "ONLINE-WRITE" or "EXECUTE" or "FILE" or "SESSION")
            .Select(row => (string)row!["name"]!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(303, writes.Length);
        Assert.Equal(writes.Length, writes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(WriteStages.NoStages, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value), entry.Key));
        // Sequence equality also detects overlapping categories, extra names and missing catalog entries.
        Assert.Equal(writes, WriteStages.Tools.Concat(WriteStages.NoStages.Keys).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_profiled_action_contract_has_the_reviewed_read_actions()
    {
        // Independent inventory from the published action descriptions and their contract write flags.
        // File exports and unsupported requests to edit Unified list entries are still write requests.
        var reviewed = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Review(string[] reads, params string[] tools)
        {
            foreach (var tool in tools) reviewed.Add(tool, reads);
        }
        Review([], "ExchangeCfcCharts", "ExchangePlcAlarmTextLists", "ExchangeSystemDiagnosticsSettings", "ExchangeTestSuiteCase",
            "ExchangeUnifiedScriptModules", "ExchangeUnifiedTags", "ManageCommunicationConnection", "ManageHardwareObject",
            "ManageIoSystem", "ManageLibraryType", "ManageNetworkDomain", "ManageOpcUaAccessControl", "ManagePlcUserGroup",
            "ManageProjectUserManagement", "ManageSinumerikArchive", "ManageSivarcRule", "ManageSivarcScreenLayout",
            "ManageTransferArea", "ManageUnifiedEngineeringObject", "ManageUnifiedHmiGroup", "ManageUnifiedOpcUaAlarmType",
            "ManageUnifiedPlantNode", "SetUnifiedGlobalScript", "SynchronizeLibrary");
        Review(["check", "read"], "ManageDriveTelegrams");
        Review(["read"], "ManageOnlineDriveFunctions", "ManagePlcDataBlockSnapshot");
        Review(["listLocalSessions", "listServerProjects", "read", "readLockState"], "ManageMultiuserSession");
        Review(["checkConsistency", "read"], "ManageUmcUsers");
        Review(["checkTraceValidity", "checkValidity", "read"], "ManageSafetyFunction");
        Review(["checkValidity", "read"], "ManageSafetyActivationTest", "ManageSafetyFunctionCondition");
        Review(["compare", "read"], "ManageLibraryMasterCopy");
        Review(["findInstances", "read"], "ManageLibraryTypeVersion");
        Review(["list", "read"], "ManageClassicHmiGraphic", "ManagePlcDocuments", "ManagePlcExternalSources",
            "ManagePlcSoftwareUnit", "ManageUnifiedScreenItem");
        Review(["list", "read", "template"], "ManagePlcCertificate");
        Review(["list", "read"], "ManagePlcBlockDocuments");
        Review(["read"], "ConfigureMotionHardwareConnection", "ImportUnifiedOpcUaAlarms", "ManageClassicHmiCycle",
            "ManageClassicHmiFolder", "ManageClassicHmiScreenObject", "ManageClassicHmiScript", "ManageDcbLibraries",
            "ManageDccBlock", "ManageDccChartInterface", "ManageDccChartPartition", "ManageDccPin", "ManageDeviceServiceObjects",
            "ManageDeviceUserGroup", "ManageDeviceUsers", "ManageDriveHardwareModule", "ManageDriveSafetyAcceptanceTest",
            "ManageDriveSecurity", "ManageLibraryFolder", "ManageMotionAxis", "ManageOpcUaInterface", "ManagePasswordPolicy",
            "ManagePlcAlarmTextList", "ManagePlcBlockProtection", "ManagePlcBlockWriteProtection", "ManagePlcProtection",
            "ManagePlcSafety", "ManagePlcTableEntries", "ManagePlcTagDefinition", "ManagePortInterconnection",
            "ManageProjectCompilationSettings", "ManageProjectLanguage", "ManageSafetyActivationTestGroup",
            "ManageSafetyGlobalSettings", "ManageSinumerikSafetyMode", "ManageSivarcBlockDefinition", "ManageSivarcRuleContainer",
            "ManageSivarcTableRule", "ManageStartdriveParameter", "ManageSyslogServers", "ManageTechnologyObject",
            "ManageUnifiedDynamization", "ManageUnifiedEvent", "ManageUnifiedListEntries", "ManageUnifiedLoggingTag",
            "ManageUnifiedObjectParts", "ManageUnifiedScreenLayout", "ManageWatchForceTableWebAccess");
        Review(["read", "readComposition"], "ManagePlcSupervision");
        Review(["read", "readEncoderConfiguration", "readMotorConfiguration"], "ManageDriveFunctions");
        Review(["read", "readEntries"], "ManageClassicHmiTextGraphicList");
        Review(["read", "readPackages"], "ManageTechnologyExtensions");
        Review(["read", "showInEditor"], "ManageTestSuiteCase");
        Review(["readCustomAttributes"], "ManageTeamcenterWorkflow");
        Review(["search"], "ManageTeamcenterDataset");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var profiles = WriteStages.Tools.ToHashSet(StringComparer.Ordinal);
        var readVerbs = reviewed.Values.SelectMany(reads => reads).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var release in CatalogApprovalSafetyTests.Releases)
        {
            var path = Path.Combine(CatalogExampleFiles.Repository, "manifest", "contracts", "v4", "baseline", release[0] + ".json");
            using var catalog = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var tool in catalog.RootElement.GetProperty("tools").EnumerateArray())
            {
                string name = tool.GetProperty("name").GetString()!;
                var schema = tool.GetProperty("inputSchema");
                if (!profiles.Contains(name) || !schema.GetProperty("properties").TryGetProperty("action", out var action)) continue;
                seen.Add(name);
                Assert.True(reviewed.TryGetValue(name, out var expected), $"Unreviewed action contract: {name}");
                var description = action.GetProperty("description").GetString()!;
                var declared = action.GetProperty("enum").EnumerateArray().Select(value => value.GetString()!).ToArray();
                Assert.NotEmpty(declared);
                foreach (string value in declared)
                    Assert.Matches(@"(?i)\b" + System.Text.RegularExpressions.Regex.Escape(value) + @"\b", description);
                var contractReads = declared.Where(value => WriteStages.IsReadAction(name, value)).Order(StringComparer.Ordinal);
                Assert.Equal(expected, contractReads);
                var declaration = new ModelContextProtocol.Protocol.Tool { Name = name, InputSchema = schema };
                foreach (string value in declared.Union(readVerbs, StringComparer.Ordinal).Append("undeclared"))
                {
                    bool read = Host.IsReadAction(declaration, JsonSerializer.SerializeToElement(new { action = value }));
                    Assert.Equal(expected!.Contains(value), WriteStages.IsReadAction(name, value));
                    Assert.True(read == expected!.Contains(value), $"{release[0]} {name}/{value}: read={read}");
                }
            }
        }
        Assert.Equal(reviewed.Keys.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
        var tools = JsonNode.Parse(File.ReadAllText(Path.Combine(CatalogExampleFiles.Repository, "manifest", "tools-list.json")))!["tools"]!.AsArray();
        var current = tools.Where(tool => tool!["parameters"]!.AsArray().Any(parameter => (string?)parameter == "action"))
            .Select(tool => (string)tool!["name"]!).Where(profiles.Contains);
        Assert.Equal(current.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Stamping_preserves_protocol_result_metadata()
    {
        var refusal = FoundationV4Result.Reject("21", "ManagePlcSoftwareUnit", "test-id",
            new Error("Unknown argument.", new InvalidArgumentDetails("undeclared", [])));
        var result = new CallToolResult {
            IsError = refusal.IsError, Meta = new JsonObject { ["fixture/correlation"] = "request-1" },
            StructuredContent = StructuredContentBoundary.ToElement(refusal.Structured()), Content = refusal.Content
        };
        var stamped = Host.WithWriteStages(result);
        Assert.NotSame(result, stamped);
        Assert.True(stamped.IsError);
        Assert.Same(result.Meta, stamped.Meta);
        Expect(stamped.Structured()!, "rejected-before-operation");
        Assert.Same(stamped, Host.WithWriteStages(stamped));
    }

    [Theory]
    [InlineData("create", false)]
    // Regression guards for the direct read and the served admission refusal.
    [InlineData("read", false)]
    [InlineData("create", true)]
    public async Task Unified_list_entry_write_request_is_a_write(string action, bool served)
    {
        const string name = "ManageUnifiedListEntries";
        JsonObject body;
        if (served)
        {
            using var fixture = new CatalogCallHarness("21");
            using var session = fixture.EnterSession();
            var args = new JsonObject { ["softwarePath"] = "HMI", ["category"] = "textLists", ["listName"] = "Messages",
                ["action"] = action, ["dryRun"] = false };
            body = (await Call(fixture.Tools.Single(t => t.ProtocolTool.Name == name), args)).AsObject();
            Assert.Empty(fixture.Worker.Calls);
        }
        else
        {
            using var scope = TiaMcp.ToolPipeline.ModelContextProtocol.HardwareContract.UseRelease("21");
            var service = new TiaMcp.ToolPipeline.Siemens.Services.UnifiedUiModelService((_, _) =>
            {
                Assert.Equal("read", action);
                return new JsonObject { ["Value"] = new JsonObject { ["Meta"] = new JsonObject {
                    ["action"] = action, ["operationSuccess"] = true, ["entriesSupported"] = false, ["mayHaveChanged"] = false } } };
            }, () => "C:/Fixture.ap21");
            var tool = new TiaMcp.ToolPipeline.ModelContextProtocol.UnifiedUiModelTools(service);
            body = tool.ManageUnifiedListEntriesV4("HMI", "textLists", "Messages", action, dryRun: false).Structured()!.AsObject();
            var stages = WriteStages.For(name, body);
            if (action == "read")
            {
                Assert.Equal("succeeded", (string?)body["meta"]!["outcome"]);
                Assert.Equal("read-only", (string?)body["meta"]!["execution"]);
                Assert.Null(stages);
                return;
            }
            Assert.True((string?)body["error"]?["code"] == "UNSUPPORTED_CAPABILITY", body.ToJsonString());
            Assert.NotNull(stages);
            body = EnvelopeMutation.WithStages(body, stages).AsObject();
        }
        Assert.Equal("UNSUPPORTED_CAPABILITY", (string?)body["error"]?["code"]);
        Assert.Equal("not-started", (string?)body["meta"]!["execution"]);
        Expect(body, "rejected-before-operation");
    }

    [Fact]
    public async Task Scaffold_reports_its_steps()
    {
        var body = await RoundTwoRegressionTests.ApplyScaffoldWithSourceRefusal();
        Assert.Contains(body["data"]!["steps"]!.AsArray(), step => (string?)step?["status"] == "failed");
        Expect(body, "unknown", write: "unknown");
    }

    [Theory, InlineData(false), InlineData(true)] // Empty selection is a read-only regression guard.
    public async Task Tag_table_directory_import_reports_aggregate_stages(bool empty)
    {
        var body = await CanonicalBatchToolsTests.ApplyTagDirectory(empty);
        var items = body["data"]!["items"]!.AsArray();
        if (empty)
        {
            Assert.Empty(items);
            Assert.Equal("read-only", (string?)body["meta"]!["execution"]);
            Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
        }
        else
        {
            Assert.Equal(new[] { "completed", "failed", "not-started" }, items.Select(row => (string?)row!["status"]));
            Assert.All(items.Take(2), row => Assert.False(row!["result"]!["meta"]!.AsObject().ContainsKey("stages")));
            Assert.Null(items[2]!["result"]);
            Expect(body, "partial", write: "partial");
        }
    }

    [Fact]
    public async Task Transaction_reports_the_aggregate_and_retains_child_results()
    {
        using var worker = new Worker("21");
        bool committed = false;
        worker.Reply = (operation, args) => {
            if (operation == "engineering-services.BeginEngineeringTransaction") return JsonValue.Create("transaction");
            if (operation == "engineering-services.CommitEngineeringTransaction") committed = true;
            if (operation == "engineering-services.ReadEngineeringTransaction")
                return JsonValue.Create((string?)args["member"] switch { "CanCommit" => true, "CommitRequested" => committed, _ => false });
            return CatalogWorkerReplies.Create(operation, args, "21", worker.Project);
        };
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker,
            approvalWait: (card, settings, _) => Task.FromResult(new ApprovalOutcome(card, !settings.Enabled, null)));
        using var session = fixture.EnterSession();
        using var progress = Host.UseProgressRequest(SharedPipelineTests.Scope.Request("RunToolTransaction", new JsonObject()), CancellationToken.None);
        var reply = await fixture.Call("RunToolTransaction", new { calls = new[] { new { name = "CreatePlcTypeGroup",
            arguments = new { softwarePath = "PLC", groupPath = "Types" } } }, text = "Create group", dryRun = false, confirmChange = true });
        var body = reply.Structured()!;
        Assert.True((bool?)body["data"]?["evidence"]?["committed"], body.ToJsonString());
        var item = Assert.Single(body["data"]!["items"]!.AsArray());
        Assert.Equal("succeeded", (string?)item!["result"]!["meta"]!["outcome"]);
        Assert.True(JsonNode.DeepEquals(body["data"]!["evidence"]!["results"]![0]!["result"], item["result"]));
        // Forwarded Foundation children already carry their own stages in the transaction record.
        Expect(item["result"]!, "succeeded", write: "done");
        Expect(body, "succeeded", write: "done");
    }

    [Fact]
    public async Task Generation_run_reports_compile_and_save_steps()
    {
        var (page, body) = await StagedGenerationTests.ApplyThroughServedTool();
        Expect(page, "succeeded", write: "done", compile: "done", save: "done");
        Assert.True((bool?)body["ok"], body.ToJsonString());
        var steps = body["data"]!["steps"]!.AsArray();
        Assert.NotEmpty(steps);
        foreach (var row in steps)
            output.WriteLine($"{row!["tool"]}: {row["result"]?["meta"]?["stages"]?.ToJsonString() ?? "no stages"}");
        Expect(body, "succeeded", write: "done", compile: "done", save: "done");
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Uncertain_precheck_keeps_preview_evidence_on_foundation_and_host(bool foundation)
    {
        const string name = "ImportPlcBlock";
        using var worker = new Worker("21");
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        JsonNode body;
        if (foundation)
        {
            worker.Reply = (_, args) => {
                Assert.True((bool?)args["dryRun"]);
                throw new WorkerOperationException("Preview interrupted.", -32603, "unknown") { Data = { ["foundationPriorMutation"] = true } };
            };
            body = await Call(Tool("21", name, worker, true, (_, _, _) => throw new InvalidOperationException("Unexpected approval.")), Import(worker));
            Assert.True((bool?)body["data"]?["earlierMutationMayHaveChanged"], body.ToJsonString());
        }
        else
        {
            using var targets = new OnlineTargetSettingsScope(null);
            var reply = Host.V4Result(WebWrite, new JsonObject { ["preview"] = true },
                new Error("Preview interrupted.", new OutcomeUnknownDetails("preview", new Dictionary<string, JsonElement>())),
                Outcome.Unknown, Execution.Unknown, Completeness.Unknown);
            var preview = new UncertainPreview(Host.CatalogView.Find(WebWrite)!.Tool, reply);
            body = await Call(new ProtocolHost.SerializedCallTool(preview), WebArguments("127.0.0.1"));
            Assert.True(JsonNode.DeepEquals(reply.Structured()!["data"], body["data"]));
            Assert.True(JsonNode.DeepEquals(reply.Structured()!["error"], body["error"]));
        }
        Assert.Equal("unknown", (string?)body["meta"]!["outcome"]);
        Assert.Equal("unknown", (string?)body["meta"]!["execution"]);
        Assert.Equal("OUTCOME_UNKNOWN", (string?)body["error"]!["code"]);
        Assert.Contains(body["meta"]!["warnings"]!.AsArray(), w => (string?)w?["code"] == "APPROVAL_PRECHECK_REFUSED");
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    private static void Expect(JsonNode body, string outcome, string write = Pending, string readback = Pending,
        string compile = Pending, string save = Pending, string download = Pending, string behavior = Pending)
    {
        Assert.True((string?)body["meta"]?["outcome"] == outcome, body.ToJsonString());
        var stages = Assert.IsType<JsonObject>(body["meta"]!["stages"]);
        Assert.Equal(Keys.Order(), stages.Select(field => field.Key).Order());
        Assert.Equal(new[] { write, readback, compile, save, download, behavior }, Keys.Select(k => (string?)stages[k]));
    }

    private sealed class Worker(string release) : IFoundationSessionWorker, Engine.IHostWorker
    {
        internal string Project => "C:/fixture.ap" + release;
        internal Func<string, JsonObject, JsonNode?>? Reply;
        internal int Calls, Writes;
        public bool Faulted => false;
        public bool Bundled => false;
        public bool SharedSession => false;
        public object SessionKey { get; } = new();
        public string ApprovalIdentity => Binding.ToJsonString();
        public JsonNode Binding => new JsonObject { ["identity"] = new JsonObject { ["projectPath"] = Project, ["processId"] = 42 } };
        public Engine.UnsettledCalls Unsettled { get; } = new();
        public Engine.LateCalls LateResults { get; } = new();
        public TiaMcp.Logic.ModelContextProtocol.ImportStagingSession? StagingOwner => null;
        public IDisposable? EnterRequest(RequestContext<CallToolRequestParams> request) => null;
        public Task<IDisposable?> AcquireLane(CancellationToken token) => Task.FromResult<IDisposable?>(null);
        public void ActivateLane(IDisposable? lane) { }
        public Task<IDisposable> Acquire(CancellationToken token) => Task.FromResult<IDisposable>(this);
        public JsonObject Snapshot() => new() { ["readiness"] = new JsonObject { ["ready"] = true } };
        public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(Snapshot());
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new InvalidOperationException();
        public Task<Engine.HostWorkerReply> Invoke(string id, string name, JsonObject args, bool preview, CancellationToken token)
            => throw new InvalidOperationException("Unexpected engine dispatch: " + name);
        public Task<JsonObject?> ReadSimulatorInstances(CancellationToken token)
            => Task.FromResult<JsonObject?>(DownloadSafetyPolicyTests.RunningInstance("192.0.2.10"));
        public Task<JsonNode?> Call(string operation, JsonObject args, CancellationToken token)
        {
            Calls++;
            if ((bool?)args["dryRun"] == false) Writes++;
            return Task.FromResult(Reply != null ? Reply(operation, args) : CatalogWorkerReplies.Create(operation, args, release, Project));
        }
        public void Dispose() { }
    }

    private static JsonObject Apply(Worker worker) => new() { ["dryRun"] = false, ["confirm"] = true, ["expectedProjectFile"] = worker.Project };

    private const string WebWrite = "WritePlcWebVars";

    private sealed class GrantHostApproval : IDisposable
    {
        private readonly Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>>? previous = Host.ApprovalWaitOverrideForTests;
        internal GrantHostApproval() => Host.ApprovalWaitOverrideForTests = (card, _, _) => Task.FromResult(new ApprovalOutcome(card, false, null));
        public void Dispose() => Host.ApprovalWaitOverrideForTests = previous;
    }

    private static JsonObject WebArguments(string host, bool preview = false, int count = 1)
    {
        var writes = new JsonArray();
        for (int i = 0; i < count; i++)
            writes.Add(new JsonObject { ["name"] = "Tag" + i, ["value"] = count == 1 ? "verified" : new string('a', 1024) });
        return new JsonObject { ["host"] = host, ["username"] = "fixture", ["password"] = "", ["writes"] = writes,
            ["confirmWrite"] = true, ["dryRun"] = preview };
    }

    private static void ExpectOnline(JsonNode body) => Expect(body, "succeeded", "done", "done", Outside, Outside, Outside, Pending);

    private sealed class LostWriteReply(HttpClientHandler inner, LoopbackWebApi web) : HttpClientHandler
    {
        private readonly HttpMessageInvoker transport = new(inner);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await transport.SendAsync(request, token);
            if (!web.Methods.Contains("PlcProgram.Write")) return response;
            response.Dispose();
            throw new HttpRequestException("Fixture lost the response after accepting the write.");
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) transport.Dispose();
            base.Dispose(disposing);
        }
    }

    [Theory, InlineData("14sp1", false), InlineData("21", false), InlineData("14sp1", true), InlineData("21", true)]
    public async Task Online_write_reports_its_stages_through_the_host_funnel(string release, bool loseReply)
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        if (loseReply)
        {
            var loopback = TiaMcp.OnlineChannels.Runtime.S7WebApiChannel.HandlerFactory.Value!;
            TiaMcp.OnlineChannels.Runtime.S7WebApiChannel.HandlerFactory.Value = () => new LostWriteReply(loopback(), web);
        }
        using var targets = new OnlineTargetSettingsScope(null);
        using var approval = new GrantHostApproval();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        var body = (await fixture.Call(WebWrite, WebArguments(web.Host))).Structured()!;
        if (loseReply)
        {
            Expect(body, "unknown", "unknown", Pending, Outside, Outside, Outside, Pending);
            var retained = (await fixture.Call("GetCallResult", new { requestId = (string)body["meta"]!["requestId"]! })).Structured()!;
            Assert.Equal(WebWrite, (string?)retained["meta"]?["tool"]);
            Assert.True(JsonNode.DeepEquals(body["meta"]!["stages"], retained["meta"]!["stages"]), retained.ToJsonString());
        }
        else ExpectOnline(body);
        Assert.Contains("PlcProgram.Write", web.Methods);
    }

    [Fact]
    public async Task Paged_online_write_keeps_the_full_result_stages()
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var approval = new GrantHostApproval();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var page = (await fixture.Call(WebWrite, WebArguments(web.Host, count: 12))).Structured()!;
        Assert.Equal("GetExportContent", (string?)page["data"]?["continuation"]?["name"]);
        ExpectOnline(page);
        string exportId = (string)page["data"]!["export"]!["id"]!;
        var full = new System.Text.StringBuilder((string?)page["data"]!["text"]);
        var stages = page["meta"]!["stages"];
        while ((int?)page["meta"]!["paging"]!["nextOffset"] is int offset)
        {
            Assert.Equal(full.Length, offset);
            page = (await fixture.Call("GetExportContent", new { exportId, offset, limit = 8000 })).Structured()!;
            full.Append((string)page["data"]!["text"]!);
        }
        var parked = JsonNode.Parse(full.ToString())!;
        Assert.Equal(12, parked["data"]!["items"]!.AsArray().Count);
        Assert.True(JsonNode.DeepEquals(stages, parked["meta"]!["stages"]));
    }

    [Fact]
    public async Task Forwarded_unknown_write_is_retained_with_its_stages()
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        var loopback = TiaMcp.OnlineChannels.Runtime.S7WebApiChannel.HandlerFactory.Value!;
        TiaMcp.OnlineChannels.Runtime.S7WebApiChannel.HandlerFactory.Value = () => new LostWriteReply(loopback(), web);
        using var targets = new OnlineTargetSettingsScope(null);
        using var approval = new GrantHostApproval();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var body = (await fixture.Call("CallTool", new { name = WebWrite, arguments = WebArguments(web.Host) })).Structured()!;
        Expect(body, "unknown", "unknown", Pending, Outside, Outside, Outside, Pending);
        var retained = (await fixture.Call("GetCallResult", new { requestId = (string)body["meta"]!["requestId"]! })).Structured()!;
        Expect(retained, "unknown", "unknown", Pending, Outside, Outside, Outside, Pending);
        Assert.Contains("PlcProgram.Write", web.Methods);
    }

    [Fact]
    public async Task CallTool_forwarded_host_write_is_stamped()
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var approval = new GrantHostApproval();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var args = WebArguments(web.Host);
        var direct = (await fixture.Call(WebWrite, args)).Structured()!;
        var forwarded = (await fixture.Call("CallTool", new { name = WebWrite, arguments = args })).Structured()!;
        Assert.Equal(WebWrite, (string?)forwarded["meta"]!["tool"]);
        ExpectOnline(forwarded);
        Assert.True(JsonNode.DeepEquals(direct["meta"]!["stages"], forwarded["meta"]!["stages"]));
    }

    // The batch rechecks both previews for equality. Real web previews include elapsedMs and session reuse.
    // Supply a repeatable read-only preview at the bound-call seam. Apply still uses the loopback web server.
    private sealed class BatchWebInvoker(ProtocolHost.IToolInvoker inner, ProtocolHost.IBoundToolCall? previewReply = null) : ProtocolHost.IToolInvoker
    {
        public Error? Bind(string name, ToolArguments arguments, out ProtocolHost.IBoundToolCall? call)
        {
            var error = inner.Bind(name, arguments, out call);
            if (error == null && name == WebWrite && arguments.Json.GetProperty("dryRun").GetBoolean()) call = previewReply ?? new WebPreview();
            return error;
        }
        private sealed class WebPreview : ProtocolHost.IBoundToolCall
        {
            public ProtocolHost.ToolInvocationResult Invoke(bool preview) => new(ProtocolHost.RuntimeToolContract.Map(WebWrite,
                new { ok = true, data = new { status = "Preview", items = new[] { new { name = "Tag0", requested = "verified", before = 7 } } } },
                true, true), false);
            public Task<ProtocolHost.ToolInvocationResult> InvokeAsync(bool preview) => Task.FromResult(Invoke(preview));
        }
        public ProtocolHost.ToolInvocationResult Invoke(string name, ToolArguments arguments, bool preview) => inner.Invoke(name, arguments, preview);
        public Task<ProtocolHost.ToolInvocationResult> InvokeAsync(string name, ToolArguments arguments, bool preview)
            => inner.InvokeAsync(name, arguments, preview);
        public Error? ValidateArguments(ProtocolHost.ToolDescriptor tool, JsonElement arguments, JsonElement schema, bool typedFamiliesOnly = false)
            => inner.ValidateArguments(tool, arguments, schema, typedFamiliesOnly);
        public McpServerTool CreateTool(ProtocolHost.ToolDescriptor tool) => inner.CreateTool(tool);
    }

    private sealed class UncertainPreview(Tool declaration, CallToolResult reply) : McpServerTool, ProtocolHost.IBoundToolCall
    {
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool => declaration;
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            Assert.True(request.Params!.Arguments!["dryRun"].GetBoolean());
            return ValueTask.FromResult(reply);
        }
        public ProtocolHost.ToolInvocationResult Invoke(bool preview)
        {
            Assert.True(preview);
            return new(reply, false);
        }
        public Task<ProtocolHost.ToolInvocationResult> InvokeAsync(bool preview) => Task.FromResult(Invoke(preview));
    }

    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public async Task Uncertain_approval_preview_preserves_its_outcome_without_stamping_the_write(bool forwarded, bool partial)
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        using var targets = new OnlineTargetSettingsScope(null);
        var error = new Error("Preview interrupted.", partial ? new PartialFailureDetails(1, 1, 0)
            : new OutcomeUnknownDetails("preview", new Dictionary<string, JsonElement>()));
        var reply = Host.V4Result(WebWrite, new JsonObject { ["preview"] = true }, error, partial ? Outcome.Partial : Outcome.Unknown,
            partial ? Execution.Partial : Execution.Unknown, partial ? Completeness.Partial : Completeness.Unknown);
        var preview = new UncertainPreview(Host.CatalogView.Find(WebWrite)!.Tool, reply);
        var args = WebArguments("127.0.0.1");
        Host.ConfigureToolBridge(Host.CatalogView, new BatchWebInvoker(Host.ToolInvoker, preview), () => false, new HashSet<string>());
        var result = forwarded ? await Call(fixture.Tools.Single(t => t.ProtocolTool.Name == "CallTool"),
            new JsonObject { ["name"] = WebWrite, ["arguments"] = args }) : await Call(new ProtocolHost.SerializedCallTool(preview), args);
        Assert.Equal(partial ? "partial" : "unknown", (string?)result["meta"]?["outcome"]);
        Assert.True(JsonNode.DeepEquals(reply.Structured()!["error"], result["error"]), result.ToJsonString());
        Assert.Contains(result["meta"]!["warnings"]!.AsArray(), w => (string?)w?["code"] == "APPROVAL_PRECHECK_REFUSED");
        Assert.False(result["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Fact]
    public async Task Forwarded_foundation_field_refusal_reports_the_target_stages()
    {
        using var fixture = new CatalogCallHarness("14sp1");
        using var session = fixture.EnterSession();
        const string name = "SaveProject";
        var args = new ToolArguments(JsonSerializer.SerializeToElement(new { dryRun = false, unexpected = true }));
        Assert.Equal("foundation", Host.CatalogView.Find(name)!.Execution);
        var bindingError = Host.ToolInvoker.Bind(name, args, out _);
        Assert.NotNull(bindingError);
        Assert.NotSame(bindingError, Host.TargetInputError(name, args, bindingError));
        var body = (await Host.CallToolAsync(name, args)).Structured()!;
        Assert.Equal(name, (string?)body["meta"]?["tool"]);
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Expect(body, "rejected-before-operation", Outside, Outside, Outside, Pending, Outside, Outside);
    }

    [Fact]
    public async Task Batch_host_child_write_is_stamped()
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var worker = new RecordingWorker("21", "C:/Fixture.ap21");
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker,
            catalogForTest: catalog => new OutputRootApprovalTests.BatchExportCatalog(catalog, WebWrite));
        using var session = fixture.EnterSession();
        using var approval = new GrantHostApproval();
        Host.ConfigureToolBridge(Host.CatalogView, new BatchWebInvoker(Host.ToolInvoker), () => false, new HashSet<string>());
        var preview = (await fixture.Call("PreviewToolBatch", new { expectedProject = "Fixture",
            operations = new[] { new { name = WebWrite, arguments = WebArguments(web.Host, preview: true) } } })).Structured()!;
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        var batch = (await fixture.Call("ApplyToolBatch", new { previewToken = (string)preview["data"]!["token"]! })).Structured()!;
        Assert.True((bool?)batch["ok"], batch.ToJsonString());
        Assert.False(batch["meta"]!.AsObject().ContainsKey("stages"));
        var child = Assert.Single(batch["data"]!["items"]!.AsArray())!["result"]!;
        Assert.Equal(WebWrite, (string?)child["meta"]!["tool"]);
        ExpectOnline(child);
        Assert.Contains("PlcProgram.Write", web.Methods);
    }

    [Theory, InlineData(WebWrite), InlineData("InvokeUnifiedOpenPipe")]
    public async Task Forwarded_host_preview_or_read_is_not_stamped(string name)
    {
        // Regression guards for the two non-mutating forwarded forms.
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var approval = new GrantHostApproval();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var channels = new ProtocolHost.RuntimeChannelTools { Exchange = (_, _, cookie, _, _) => new() {
            Connected = true, Response = new() { Message = "NotifyBrowseTags", ClientCookie = cookie } } };
        ((Engine.WorkerToolInvoker)Host.ToolInvoker).SetLocalTarget(typeof(ProtocolHost.RuntimeChannelTools), channels);
        var args = name == WebWrite ? WebArguments(web.Host, preview: true) : new JsonObject {
            ["request"] = new JsonObject { ["message"] = "BrowseTags", ["params"] = new JsonObject() }, ["dryRun"] = false };
        var body = (await fixture.Call("CallTool", new { name, arguments = args })).Structured()!;
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal(name, (string?)body["meta"]!["tool"]);
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory, InlineData("WriteTag"), InlineData("ReadTag")]
    public async Task Refused_open_pipe_read_has_no_stages(string message)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var body = (await fixture.Call("InvokeUnifiedOpenPipe", new { request = new { message }, undeclared = true, dryRun = false })).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]!["outcome"]);
        if (message == "WriteTag") Expect(body, "rejected-before-operation", Pending, Pending, Outside, Outside, Outside, Pending);
        else Assert.False(body["meta"]!.AsObject().ContainsKey("stages")); // Regression guard for refused reads.
    }

    [Fact]
    public async Task Approval_precheck_refusal_of_a_runtime_tag_write_reports_its_stages()
    {
        var body = await PrecheckRefusal("WriteUnifiedRuntimeTags", new JsonObject {
            ["writes"] = new JsonArray(new JsonObject { ["name"] = "Ready", ["value"] = true }), ["confirmWrite"] = true, ["dryRun"] = false });
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Expect(body, "rejected-before-operation", Pending, Pending, Outside, Outside, Outside, Pending);
    }

    [Fact]
    public async Task Approval_precheck_refusal_of_an_open_pipe_read_has_no_stages()
    {
        var body = await PrecheckRefusal("InvokeUnifiedOpenPipe", new JsonObject {
            ["request"] = new JsonObject { ["message"] = "BrowseTags", ["params"] = new JsonObject() }, ["pipeName"] = "invalid/path", ["dryRun"] = false });
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Fact]
    public async Task Forwarded_runtime_write_refused_at_precheck_reports_its_stages()
    {
        var body = await PrecheckRefusal("WriteUnifiedRuntimeTags", new JsonObject {
            ["writes"] = new JsonArray(new JsonObject { ["name"] = "Ready", ["value"] = true }), ["confirmWrite"] = true, ["dryRun"] = false }, true);
        Expect(body, "rejected-before-operation", Pending, Pending, Outside, Outside, Outside, Pending);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Denied_runtime_call_stamps_only_the_requested_write(bool read)
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        var messages = new List<string>();
        var channels = new ProtocolHost.RuntimeChannelTools { Exchange = (_, _, cookie, message, _) => {
            messages.Add(message!);
            var response = new JsonObject { ["Message"] = "NotifyReadTag", ["ClientCookie"] = cookie, ["Params"] = new JsonObject {
                ["Tags"] = new JsonArray(new JsonObject { ["Name"] = "Ready", ["Value"] = "0", ["ErrorCode"] = 0 }) } };
            return new() { Connected = true, Response = TiaMcp.Logic.Runtime.RuntimeChannelsLogic.ParseResponseLine(response.ToJsonString(), cookie) };
        } };
        ((Engine.WorkerToolInvoker)Host.ToolInvoker).SetLocalTarget(typeof(ProtocolHost.RuntimeChannelTools), channels);
        var name = read ? "InvokeUnifiedOpenPipe" : "WriteUnifiedRuntimeTags";
        var args = read ? new JsonObject { ["request"] = new JsonObject { ["message"] = "BrowseTags", ["params"] = new JsonObject() } }
            : new JsonObject { ["writes"] = new JsonArray(new JsonObject { ["name"] = "Ready", ["value"] = true }), ["confirmWrite"] = true };
        args["dryRun"] = false;
        int cards = 0;
        var previous = Host.ApprovalWaitOverrideForTests;
        try
        {
            Host.ApprovalWaitOverrideForTests = (card, _, _) => { cards++; return Task.FromResult(new ApprovalOutcome(card, false, "denied")); };
            var body = await Call(fixture.Tools.Single(t => t.ProtocolTool.Name == name), args);
            Assert.Equal(1, cards);
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)body["error"]?["code"]);
            Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
            Assert.Equal(read ? Array.Empty<string>() : ["ReadTag"], messages);
            if (read) Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
            else Expect(body, "rejected-before-operation", Pending, Pending, Outside, Outside, Outside, Pending);
        }
        finally { Host.ApprovalWaitOverrideForTests = previous; }
    }

    private static async Task<JsonNode> PrecheckRefusal(string name, JsonObject arguments, bool forwarded = false)
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        string entry = forwarded ? "CallTool" : name;
        var body = await Call(fixture.Tools.Single(t => t.ProtocolTool.Name == entry),
            forwarded ? new JsonObject { ["name"] = name, ["arguments"] = arguments } : arguments);
        Assert.Equal(name, (string?)body["meta"]?["tool"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.Contains(body["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "APPROVAL_PRECHECK_REFUSED");
        return body;
    }

    [Fact]
    public async Task Simulator_tag_write_reports_its_stages()
    {
        const string name = "WritePlcSimAdvancedTags";
        using var engine = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(engine, "21");
        using var simulator = new PlcSimReadinessTests.Simulator();
        var tool = PlcSimReadinessTests.Tool(simulator, "21", name, (card, _, _) => Task.FromResult(new ApprovalOutcome(card, false, null)));
        var body = await Call(tool, PlcSimReadinessTests.Arguments(name));
        Expect(body, "succeeded", "done", Pending, Outside, Outside, Outside, Pending);
        Assert.Equal(1, simulator.Executions);
    }

    [Fact]
    public async Task Upload_reports_project_data_stages()
    {
        using var targets = new OnlineTargetSettingsScope(null);
        using var worker = new Worker("21");
        worker.Reply = (op, args) => op == "ReadState" ? CatalogWorkerReplies.Create(op, args, "21", worker.Project)
            : new JsonObject { ["Value"] = new JsonObject { ["Message"] = "Station found in project.", ["Meta"] = new JsonObject {
                ["operationSuccess"] = true, ["uploadedStation"] = "UploadedPLC", ["devicesAfter"] = 1 } } };
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker,
            approvalWait: (card, settings, _) => Task.FromResult(new ApprovalOutcome(card, !settings.Enabled, null)));
        using var session = fixture.EnterSession();
        var args = new JsonObject { ["targetIpAddress"] = "192.0.2.10", ["pgPcInterface"] = "PLCSIM", ["confirmUpload"] = true, ["dryRun"] = true };
        var preview = (await fixture.Call("UploadStationFromPlc", args)).Structured()!;
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        args["dryRun"] = false;
        var body = (await fixture.Call("UploadStationFromPlc", args)).Structured()!;
        Expect(body, "succeeded", "done", "done", Outside, Pending, Outside, Outside);
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Create_project_refusal_reports_every_stage_not_done(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        var result = await fixture.Call("CreateProject", new { dryRun = false, confirm = false, directoryPath = fixture.Root, projectName = "Fixture" });
        Expect(result.Structured()!, "rejected-before-operation", Pending, Pending, Outside, Pending, Outside, Outside);
    }

    private static JsonObject Import(Worker worker, string name = "ImportPlcBlock")
    {
        var args = Apply(worker);
        args["softwarePath"] = "PLC";
        args[name == "ImportPlcTagTable" ? "folderPath" : "groupPath"] = "";
        args["importPath"] = CatalogExampleFiles.BlockXml;
        return args;
    }

    private static FoundationV4Tool Tool(string release, string name, Worker worker, bool approval = false,
        Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>>? wait = null)
    {
        var definition = FoundationTools.ForRelease(FoundationTools.Definitions.Single(d => d.Name == name), release);
        return new(new FoundationTool(definition, worker), release, () => new(approval, 1),
            wait ?? ((pending, settings, _) => Task.FromResult(new ApprovalOutcome(pending, !settings.Enabled, null))));
    }

    private static async Task<JsonNode> Call(McpServerTool tool, JsonObject args)
    {
        var result = await tool.InvokeAsync(SharedPipelineTests.Scope.Request(tool.ProtocolTool.Name, args));
        var body = result.Structured()!;
        Assert.True(JsonNode.DeepEquals(body, JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)));
        return body;
    }

    [Theory]
    [InlineData("ManagePlcExternalSources", "renameGroup", false, "UNSUPPORTED_CAPABILITY", true)]
    [InlineData("ManagePlcExternalSources", "renameGroup", true, "UNSUPPORTED_CAPABILITY", false)]
    [InlineData("ManagePlcExternalSources", "renameGroup", null, "UNSUPPORTED_CAPABILITY", false)]
    [InlineData("ManagePlcTagDefinition", "delete", false, "INVALID_ARGUMENT", true)]
    [InlineData("ManagePlcTagDefinition", "read", false, "INVALID_ARGUMENT", false)]
    [InlineData("ManagePlcExternalSources", "list", false, "INVALID_ARGUMENT", false)]
    [InlineData("ManagePlcExternalSources", "read", false, "INVALID_ARGUMENT", false)]
    public async Task Wrapped_admission_refusal_reports_stages_only_for_an_applied_write(
        string tool, string action, bool? dryRun, string error, bool expectStages)
    {
        using var fixture = new CatalogCallHarness("20");
        using var session = fixture.EnterSession();
        var args = new JsonObject { ["softwarePath"] = "PLC", ["action"] = action, ["confirm"] = true };
        if (dryRun.HasValue) args["dryRun"] = dryRun.Value;
        if (tool == "ManagePlcTagDefinition")
        {
            args["name"] = "Tag";
            args["kind"] = "tag";
            args["tablePath"] = "Tags";
        }
        var body = await Call(fixture.Tools.Single(t => t.ProtocolTool.Name == tool), args);
        Assert.Equal(tool, (string?)body["meta"]?["tool"]);
        Assert.Equal(error, (string?)body["error"]?["code"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.Empty(fixture.Worker.Calls);
        if (expectStages) Expect(body, "rejected-before-operation");
        else Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory]
    [InlineData("ManagePlcSoftwareUnit", "read")]
    [InlineData("ManageTechnologyObject", "read")]
    [InlineData("ManageOpcUaInterface", "read")]
    [InlineData("ManageUnifiedScreenItem", "list")]
    [InlineData("ManageLibraryTypeVersion", "findInstances")]
    [InlineData("ManageDriveTelegrams", "check")]
    [InlineData("ManageDriveTelegrams", null)] // The declared default is read.
    public async Task Invalid_argument_on_a_profiled_read_is_refused_without_stages(string name, string? action)
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        var tool = fixture.Tools.Single(t => t.ProtocolTool.Name == name);
        var args = new JsonObject { ["dryRun"] = false, ["undeclared"] = true };
        if (action != null) args["action"] = action;
        var body = await Call(tool, args);
        Assert.Equal(name, (string?)body["meta"]?["tool"]);
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.Empty(fixture.Worker.Calls);
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"), body.ToJsonString());
    }

    [Fact]
    public async Task Unbound_group_alias_reports_its_own_refused_write()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var result = await fixture.Call("CreatePlcBlockGroup", new { softwarePath = "PLC", groupPath = "Group", dryRun = false });
        var body = result.Structured()!;
        Assert.Equal("CreatePlcBlockGroup", (string?)body["meta"]?["tool"]);
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("connect-portal", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal(0, fixture.Worker.Calls);
        Expect(body, "rejected-before-operation");
        Assert.True(JsonNode.DeepEquals(body, JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)));
    }

    [Theory, InlineData("14sp1", "ImportPlcBlock"), InlineData("14sp1", "ImportPlcType"), InlineData("14sp1", "ImportPlcTagTable")]
    [InlineData("21", "ImportPlcBlock"), InlineData("21", "ImportPlcType"), InlineData("21", "ImportPlcTagTable")]
    public async Task Import_success_reports_write_done_and_later_stages_not_done(string release, string name)
    {
        using var worker = new Worker(release);
        var args = Import(worker, name);
        var input = Directory.CreateTempSubdirectory();
        try
        {
            if (name == "ImportPlcTagTable")
                args["importPath"] = Path.Combine(CatalogExampleFiles.Repository, "tests/Host/TiaMcp.ToolPipeline.Tests/Fixtures/TableExchange",
                    release == "14sp1" ? "tags-v14sp1.xml" : "tags-v21.xml");
            else
            {
                string file = Path.Combine(input.FullName, "Part.xml");
                bool block = name == "ImportPlcBlock";
                File.WriteAllText(file, BatchImportTests.Xml("Part", block ? "FC" : "UDT", block ? 1 : null, producer: release == "14sp1" ? "V14 SP1" : "V21"));
                args["importPath"] = file;
            }
            Expect(await Call(Tool(release, name, worker), args), "succeeded", write: "done");
        }
        finally { input.Delete(true); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Import_preview_has_no_stages(string release)
    {
        using var worker = new Worker(release);
        var args = Import(worker);
        args["dryRun"] = true;
        var body = await Call(Tool(release, "ImportPlcBlock", worker), args);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Read_tool_has_no_stages(string release)
    {
        using var worker = new Worker(release);
        var body = await Call(Tool(release, "ListPlcBlocks", worker), new JsonObject { ["softwarePath"] = "PLC" });
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task No_stages_write_has_no_stages(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        // RetrieveProjectArchive and GeneratePlcLoadableFile are both absent on 14 SP1.
        var result = release == "14sp1" ? await fixture.Call("ApplyToolBatch", new { previewToken = "missing" })
            : await fixture.Call("RetrieveProjectArchive", new { dryRun = false, archivePath = Path.Combine(fixture.Root, "missing.zap21"),
                destinationDirectory = Path.Combine(fixture.Root, "Restored") });
        Assert.Equal("rejected-before-operation", (string?)result.Structured()?["meta"]?["outcome"]);
        Assert.False(result.Structured()!["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory, InlineData("14sp1", true), InlineData("14sp1", false), InlineData("21", true), InlineData("21", false)]
    public async Task Offline_engineering_write_reports_its_stages(string release, bool verifiedAbsent)
    {
        string project = Path.Combine(CatalogExampleFiles.Repository, "Fixture.ap" + release);
        RecordingWorker? recording = null;
        using var worker = recording = new RecordingWorker(release, project, reply => {
            var dispatch = recording!.Calls[^1];
            if (dispatch.Operation != "plc-organisation.ExecutePlcOrganisation") return;
            var data = Assert.IsType<JsonObject>(reply!["Data"]);
            data["deleted"] = dispatch.NativeWrite;
            data["verifiedAbsent"] = dispatch.NativeWrite && verifiedAbsent;
        });
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker,
            approvalWait: (card, settings, _) => Task.FromResult(new ApprovalOutcome(card, !settings.Enabled, null)));
        using var session = fixture.EnterSession();
        var body = (await fixture.Call("DeletePlcBlock", new { dryRun = false, confirm = true, expectedProjectFile = project,
            softwarePath = "PLC", blockPath = "Main" })).Structured()!;
        Assert.Single(worker.Calls, call => call.Operation == "plc-organisation.ExecutePlcOrganisation" && call.NativeWrite);
        Assert.Equal(verifiedAbsent, (bool?)body["data"]?["evidence"]?["verifiedAbsent"]);
        Expect(body, verifiedAbsent ? "succeeded" : "unknown", write: verifiedAbsent ? "done" : "unknown", readback: verifiedAbsent ? "done" : Pending);
    }

    // Regression guard: a completed file export has no engineering stages.
    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task File_export_has_no_stages(string release)
    {
        using var worker = new Worker(release);
        var args = Apply(worker);
        args["softwarePath"] = "PLC";
        args["blockPath"] = "Main";
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            args["exportPath"] = directory.FullName;
            var body = await Call(Tool(release, "ExportPlcBlock", worker), args);
            Assert.True((string?)body["meta"]?["outcome"] == "succeeded", body.ToJsonString());
            Assert.Equal(1, worker.Writes);
            Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
        }
        finally { directory.Delete(true); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Import_refused_before_dispatch_reports_every_stage_not_done(string release)
    {
        using var worker = new Worker(release);
        var args = Import(worker);
        args.Remove("expectedProjectFile");
        var body = await Call(Tool(release, "ImportPlcBlock", worker, true), args);
        Assert.Equal(0, worker.Calls);
        Assert.Contains(body["meta"]!["warnings"]!.AsArray(), w => (string?)w?["details"]?["stage"] == "approval-precheck");
        Expect(body, "rejected-before-operation");
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Import_failure_proven_absent_reports_write_failed_and_readback_done(string release)
    {
        using var worker = new Worker(release) { Reply = (_, _) => throw new WorkerOperationException("Import refused.", -32603,
            "rejected-before-operation", """{"phase":"import","verifiedAbsent":true,"mayHaveChanged":false,"exceptionType":"IOException"}""") };
        Expect(await Call(Tool(release, "ImportPlcBlock", worker), Import(worker)), "failed", write: "failed", readback: "done");
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Import_unknown_reports_write_unknown_and_later_stages_not_done(string release)
    {
        using var worker = new Worker(release) { Reply = (_, _) => throw new WorkerOperationException("Reply lost.", -32603, "unknown") };
        Expect(await Call(Tool(release, "ImportPlcBlock", worker), Import(worker)), "unknown", write: "unknown");
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Batch_import_partial_reports_write_partial(string release)
    {
        using var worker = new Worker(release);
        var input = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var (name, number) in new[] { ("First", 1), ("Second", 2) })
                File.WriteAllText(Path.Combine(input.FullName, name + ".xml"),
                    BatchImportTests.Xml(name, "FC", number, producer: release == "14sp1" ? "V14 SP1" : "V21"));
            worker.Reply = (_, args) => JsonSerializer.SerializeToNode(PlcBatchImportPolicy.Run(new PlcBatchImportRequest {
                Release = release, Project = worker.Project, Software = "PLC", Directory = input.FullName, DryRun = (bool)args["dryRun"]!,
                ExpectedProject = (string?)args["expectedProjectFile"] ?? "", Confirm = (bool?)args["confirm"] == true,
                ExpectedHash = (string?)args["expectedPlanHash"] ?? "", Order = args["importOrder"]!.AsArray().Select(x => (string)x!).ToArray()
            }, [], () => { }, (_, item) => item.Name == "Second"
                ? throw new PlcBatchImportKnownFailureException("Import refused.") {
                    Data = { ["verifiedAbsent"] = true, ["nativeMessage"] = "Import refused." } }
                : [item]));
            var tool = Tool(release, "ImportPlcBlocksFromDirectory", worker);
            var args = new JsonObject { ["softwarePath"] = "PLC", ["groupPath"] = "", ["dir"] = input.FullName };
            var preview = await Call(tool, args);
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            args["dryRun"] = false;
            args["confirm"] = true;
            args["expectedProjectFile"] = worker.Project;
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["importOrder"] = new JsonArray("First.xml", "Second.xml");
            Expect(await Call(tool, args), "partial", write: "partial");
        }
        finally { input.Delete(true); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Compile_success_reports_compile_done_and_save_download_behavior_not_done(string release) => Compile(release, "Success", false);

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Compile_warning_state_reports_compile_done(string release) => Compile(release, "Warning", false);

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Compile_errors_report_compile_failed(string release) => Compile(release, "Error", false);

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Compile_scope_mismatch_reports_compile_failed(string release) => Compile(release, "Success", true);

    private static async Task Compile(string release, string state, bool mismatch)
    {
        foreach (string name in new[] { "CompilePlcSoftware", "CompilePlcDiagnostics" })
        {
            using var worker = new Worker(release);
            worker.Reply = (op, args) => {
                var reply = CatalogWorkerReplies.Create(op, args, release, worker.Project)!;
                reply["State"] = state;
                reply["ErrorCount"] = state == "Error" ? 1 : 0;
                reply["WarningCount"] = state == "Warning" ? 1 : 0;
                if (mismatch) { reply["ScopeMismatch"] = true; reply["CompiledRoots"] = new JsonArray("OtherPLC"); }
                return reply;
            };
            var args = Apply(worker);
            args["softwarePath"] = "PLC";
            if (mismatch) { args["scope"] = "block"; args["scopePath"] = "Main"; }
            bool failed = mismatch || state == "Error";
            var body = await Call(Tool(release, name, worker), args);
            if (mismatch) Assert.Equal("compile-scope-mismatch", (string?)body["error"]?["details"]?["condition"]);
            Expect(body, failed ? "failed" : "succeeded", Outside, Outside, failed ? "failed" : "done");
        }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Save_reports_only_the_save_stage(string release)
    {
        using var worker = new Worker(release);
        Expect(await Call(Tool(release, "SaveProject", worker), Apply(worker)), "succeeded", Outside, Outside, Outside, "done", Outside, Outside);
    }

    [Fact]
    public Task Download_success_reports_download_done_and_readback_behavior_not_done() => Download("Success");

    [Fact]
    public Task Download_error_state_reports_download_failed() => Download("Error");

    [Fact]
    public Task Paged_download_includes_stages_within_the_final_text_budget() => Download("Success", paged: true);

    private static async Task Download(string state, bool paged = false)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        using var worker = new Worker("21");
        var evidence = new JsonObject { ["mayHaveChanged"] = true, ["writeOutcomeKnown"] = true };
        if (paged) evidence["observations"] = new string('"', 24000);
        worker.Reply = (op, args) => op == "ReadState" ? CatalogWorkerReplies.Create(op, args, "21", worker.Project)
            : new JsonObject { ["Value"] = new JsonObject { ["Ok"] = state == "Success", ["State"] = state,
                ["Message"] = "Fixture download", ["Meta"] = evidence.DeepClone() } };
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker,
            approvalWait: (card, settings, _) => Task.FromResult(new ApprovalOutcome(card, !settings.Enabled, null)));
        using var session = fixture.EnterSession();
        var args = new JsonObject { ["softwarePath"] = "PLC", ["targetIpAddress"] = "192.0.2.10", ["pgPcInterface"] = "PLCSIM", ["dryRun"] = true };
        var preview = (await fixture.Call("DownloadPlc", args)).Structured()!;
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        args["dryRun"] = false;
        args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
        args["expectedProjectFile"] = worker.Project;
        var result = await fixture.Call("DownloadPlc", args);
        Expect(result.Structured()!, state == "Error" ? "failed" : "succeeded", Outside, Pending, Outside, Outside, state == "Error" ? "failed" : "done");
        if (paged)
        {
            Assert.Equal("GetExportContent", (string?)result.Structured()?["data"]?["continuation"]?["name"]);
            var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
            Assert.True(text.Length <= 20000, $"Download page has {text.Length} characters.");
            Assert.True(JsonNode.DeepEquals(result.Structured(), JsonNode.Parse(text)));
            var page = result.Structured()!;
            var full = new System.Text.StringBuilder((string?)page["data"]!["text"]);
            string exportId = (string)page["data"]!["export"]!["id"]!;
            while ((int?)page["meta"]!["paging"]!["nextOffset"] is int offset)
            {
                Assert.Equal(full.Length, offset);
                page = (await fixture.Call("GetExportContent", new { exportId, offset, limit = 8000 })).Structured()!;
                Assert.True((bool?)page["ok"], page.ToJsonString());
                full.Append((string)page["data"]!["text"]!);
            }
            var parked = JsonNode.Parse(full.ToString())!;
            Assert.True(JsonNode.DeepEquals(result.Structured()!["meta"]!["stages"], parked["meta"]!["stages"]));
            var deliveredMeta = result.Structured()!["meta"]!.DeepClone();
            Assert.Null(parked["meta"]!["paging"]);
            deliveredMeta["paging"] = null;
            Assert.True(JsonNode.DeepEquals(parked["meta"], deliveredMeta), $"Parked {parked["meta"]}, delivered {deliveredMeta}");
        }
    }

    [Theory, InlineData("14sp1", true, false), InlineData("14sp1", true, true), InlineData("14sp1", false, false)]
    [InlineData("21", true, false), InlineData("21", true, true), InlineData("21", false, false)]
    public Task Repair_and_reimport_reports_write_and_compile_from_their_items(string release, bool compileAfter, bool errors)
        => Repair(release, compileAfter, errors);

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Unknown_repair_retains_the_aggregate_for_GetCallResult_and_audit(string release) => Repair(release, true, false, lostCompile: true);

    [Fact]
    public async Task A_forwarded_repair_batch_reports_and_audits_the_forwarding_call_request_id()
    {
        const string name = "RepairAndReimportPlcBlock";
        const string release = "21";
        using var worker = new Worker(release);
        worker.Reply = (op, args) => CatalogWorkerReplies.Create(op, args, release, worker.Project);
        var before = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        try
        {
            new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
            using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker);
            using var session = fixture.EnterSession();
            var audit = new AuditLog(fixture.Root);
            using var auditScope = AuditInvocation.UseLog(audit);
            var args = new JsonObject { ["softwarePath"] = "PLC", ["importPath"] = CatalogExampleFiles.BlockXml, ["compileAfter"] = false };
            var preview = (await fixture.Call(name, args)).Structured()!;
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["expectedProjectFile"] = worker.Project;
            args["dryRun"] = false;
            args["confirm"] = true;
            var body = (await fixture.Call("CallTool", new { name, arguments = args })).Structured()!;
            Assert.True((bool?)body["ok"], body.ToJsonString());
            string id = (string)body["meta"]!["requestId"]!;
            // The forwarding call's journal pair carries the same id: the batch inside did not switch to a request of its own.
            string journal = Path.Combine(TiaMcp.Core.Protocol.Locations.DataLocations.Current.DiagnosticsDirectory,
                "calls-" + TiaMcp.Core.Protocol.Locations.DataLocations.ProcessKey + ".jsonl");
            Assert.Contains(File.ReadAllLines(journal).Select(line => JsonNode.Parse(line)!),
                row => (string?)row["tool"] == "CallTool" && (string?)row["phase"] == "RETURNED" && (string?)row["id"] == id);
            Assert.Single(audit.Read().Where(row => row.Event == "end" && row.Tool == name && row.RequestId == id));
            Assert.True(audit.Verify().Passed);
        }
        finally { before.Save(ApprovalSettings.SettingsPath); }
    }

    [Fact]
    public void Unknown_repair_with_only_an_unsettled_record_reports_no_completed_stage()
    {
        using var worker = new Worker("21");
        using var context = Engine.HostConfiguration.Enter(new Engine.HostSessionContext(worker));
        const string id = "repair-summary";
        worker.Unsettled.Record(id, "RepairAndReimportPlcBlock", null, DateTimeOffset.UtcNow);
        var result = Host.GetCallResult(id);
        Expect(result.Structured()!, "unknown", write: "unknown");
        Assert.True(JsonNode.DeepEquals(result.Structured(), JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)));
    }

    private static async Task Repair(string release, bool compileAfter, bool errors, bool lostCompile = false)
    {
        const string name = "RepairAndReimportPlcBlock";
        using var worker = new Worker(release);
        worker.Reply = (op, args) => {
            if (lostCompile && op == "CompileSoftware" && (bool?)args["dryRun"] == false)
                throw new WorkerOperationException("Reply lost.", -32603, "unknown");
            var reply = CatalogWorkerReplies.Create(op, args, release, worker.Project);
            if (errors && op == "CompileSoftware" && (bool?)args["dryRun"] == false) { reply!["ErrorCount"] = 1; reply["State"] = "Error"; }
            return reply;
        };
        var before = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        try
        {
            new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
            using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker);
            using var session = fixture.EnterSession();
            var audit = new AuditLog(fixture.Root);
            using var auditScope = AuditInvocation.UseLog(audit);
            var args = new JsonObject { ["softwarePath"] = "PLC", ["importPath"] = CatalogExampleFiles.BlockXml, ["compileAfter"] = compileAfter };
            var preview = (await fixture.Call(name, args)).Structured()!;
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            Assert.False(preview["meta"]!.AsObject().ContainsKey("stages"));
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["expectedProjectFile"] = worker.Project;
            args["dryRun"] = false;
            args["confirm"] = true;
            var body = (await fixture.Call(name, args)).Structured()!;
            if (lostCompile)
            {
                Expect(body, "unknown", write: "done", compile: "unknown");
                var retained = Host.GetCallResult((string)body["meta"]!["requestId"]!).Structured()!;
                Assert.Equal(name, (string?)retained["meta"]?["tool"]);
                Assert.True(JsonNode.DeepEquals(body["meta"]!["stages"], retained["meta"]!["stages"]), retained.ToJsonString());
                Assert.True(JsonNode.DeepEquals(body["data"]!["items"], retained["data"]!["items"]));
            }
            else Expect(body, errors ? "partial" : "succeeded", write: "done", compile: compileAfter ? errors ? "failed" : "done" : Pending);
            Assert.All(body["data"]!["items"]!.AsArray(), item => Assert.False(item!["result"]!["meta"]!.AsObject().ContainsKey("stages")));
            var end = Assert.Single(audit.Read().Where(row => row.Event == "end" && row.Tool == name && row.RequestId == (string?)body["meta"]!["requestId"]));
            Assert.True(JsonNode.DeepEquals(body["meta"]!["stages"], JsonNode.Parse(AuditLog.Canonical(end))!["stages"]));
            Assert.True(audit.Verify().Passed);
        }
        finally { before.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Stages_survive_approval_decoration_and_GetCallResult(string release)
    {
        using var worker = new Worker(release);
        using var context = Engine.HostConfiguration.Enter(new Engine.HostSessionContext(worker));
        string? granted = null;
        var tool = Tool(release, "ImportPlcBlock", worker, true, (card, _, _) => {
            granted = card.RequestId;
            return Task.FromResult(new ApprovalOutcome(card, false, null));
        });
        worker.Reply = (op, args) => (bool?)args["dryRun"] == true ? CatalogWorkerReplies.Create(op, args, release, worker.Project)
            : throw new WorkerOperationException("Reply lost.", -32603, "unknown");
        var body = await Call(tool, Import(worker));
        Assert.NotNull(granted);
        Assert.Equal(granted, (string?)body["meta"]?["requestId"]);
        Expect(body, "unknown", write: "unknown");
        var retained = Host.GetCallResult(granted!).Structured()!;
        Assert.True(JsonNode.DeepEquals(body["meta"]!["stages"], retained["meta"]!["stages"]));
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Stamping_is_idempotent_through_CallTool(string release)
    {
        using var worker = new Worker(release);
        var target = Tool(release, "SaveProject", worker);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker, replacementTool: target);
        using var session = fixture.EnterSession();
        var direct = await fixture.Call("SaveProject", Apply(worker));
        var nested = await fixture.Call("CallTool", new { name = "SaveProject", arguments = Apply(worker) });
        Expect(nested.Structured()!, "succeeded", Outside, Outside, Outside, "done", Outside, Outside);
        Assert.True(JsonNode.DeepEquals(direct.Structured()!["meta"]!["stages"], nested.Structured()!["meta"]!["stages"]));
        Assert.Equal(2, worker.Writes);
    }
}
