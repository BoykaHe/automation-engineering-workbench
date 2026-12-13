using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.Generation;
using TiaMcp.Core.Protocol.Audit;
using Xunit;
using TiaMcp.Logic;
using TiaMcp.Shared;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.McpSdk;

namespace TiaMcp.ToolPipeline.Tests;

public sealed class GenerationExecutionTests : IDisposable
{
    // check-all fingerprints runtime outputs concurrently; mutable evidence must live outside those inputs.
    private readonly string root;
    private readonly string? previousDataDirectory;
    private readonly string repository;
    private int writes, approvals;
    private string? textTreeFirmware;
    private readonly JsonArray softwarePaths = new();
    private readonly List<string> calls = new();
    private string bindingGeneration = "1";
    private string? approvalReason, failure;
    private int stopAt = 2;
    private bool changeIdentity, mismatch, incomplete, noPortal, missingTool;
    private DateTimeOffset clock = DateTimeOffset.UtcNow;
    private bool expireAtApproval, advanceAfterWrite, cancelBetweenSteps;
    private readonly StandardPackage package;
    public GenerationExecutionTests()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md"))) directory = directory.Parent;
        repository = directory!.FullName;
        root = Path.Combine(repository, "bin-build", "generation-execution", Guid.NewGuid().ToString("N"));
        previousDataDirectory = Environment.GetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY");
        Environment.SetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY", Path.Combine(root, "data"));
        package = new StandardPackageStore(Path.Combine(repository, "content", "templates", "standards"), Path.Combine(root, "standards"))
            .Load("tiamcp.basic", "1.0.0");
    }
    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY", previousDataDirectory);
        Assert.StartsWith(Path.GetFullPath(Path.Combine(repository, "bin-build", "generation-execution")) + Path.DirectorySeparatorChar,
            Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase);
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
    [Fact]
    public void Mutable_evidence_is_outside_the_runtime_input_inventory()
    {
        Assert.False(Path.GetFullPath(root).StartsWith(Path.GetFullPath(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Path.Combine(root, "data"), Environment.GetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY"));
        var session = Session("19");
        var result = Apply(session, Plan(session, "19"));
        string run = (string)result.Structured()!["data"]!["runId"]!;
        Assert.True(File.Exists(Path.Combine(root, "runs", run + ".jsonl")));
        Assert.Equal("succeeded", (string?)new GenerationRunStore(Path.Combine(root, "runs")).Read(run)["status"]);
    }
    private JsonObject Machine(string release)
    {
        var machine = JsonNode.Parse(Encoding.UTF8.GetString(package.ReadFile("examples/machine.json")))!.AsObject();
        machine["target"]!["release"] = release;
        machine["target"]!["project"] = new JsonObject { ["mode"] = "existing", ["projectIdentity"] = "C:/Projects/Test.ap" + release, ["softwarePath"] = "PLC1" };
        machine["stations"] = new JsonArray(machine["stations"]![0]!.DeepClone());
        return machine;
    }
    private GenerationExecutionSession Session(string release)
    {
        HostConfiguration.ReleaseKey = release;
        HostConfiguration.Worker = new FixtureWorker();
        HostConfiguration.Current.Catalog = new FixtureCatalog();
        return new GenerationExecutionSession(() => root, (name, args, check) => {
            calls.Add(name);
            if (name == "GetSessionState") return Result(name, new JsonObject { ["sessionState"] = new JsonObject {
                ["connected"] = !noPortal, ["binding"] = new JsonObject { ["identity"] = new JsonObject {
                ["projectPath"] = noPortal ? null : "C:/Projects/Test.ap" + release, ["processId"] = noPortal ? null : 1234,
                ["processStartUtc"] = "2026-10-10T00:00:00Z", ["generation"] = bindingGeneration } } } });
            if (name == "GetOpennessWorkerStatus") return SessionToolContract.Map(name, new ResponseMessage {
                Meta = new JsonObject { ["worker"] = new JsonObject { ["binding"] = null }, ["operationSuccess"] = true } }, false, false);
            if (name == "GetProjectTree" && textTreeFirmware != null) return Result(name, new JsonObject {
                ["value"] = "Project\r\n  Device: PLC1\r\n    Item: CPU\r\n      PlcSoftware: PLC1 [softwarePath=devices/PLC1/CPU]\r\n"
                    + "    Item: HMI\r\n      HmiTarget: RT [softwarePath=devices/PLC1/HMI]\r\n"
            });
            if (name == "GetDeviceItemInfo")
            {
                Assert.Equal("devices/PLC1/CPU", (string?)args["deviceItemPath"]);
                if (textTreeFirmware == "unreadable") return Result(name, new JsonObject(), "partial");
                return Result(name, new JsonObject { ["attributes"] = new JsonArray(
                    new JsonObject { ["name"] = "OrderNumber", ["value"] = "6ES7 513-1AL02-0AB0" },
                    new JsonObject { ["name"] = "FirmwareVersion", ["value"] = textTreeFirmware }) });
            }
            if (name == "GetProjectTree") return Result(name, new JsonObject { ["devices"] = new JsonArray(new JsonObject { ["kind"] = "device", ["name"] = "PLC1", ["articleNumber"] = "6ES7 513-1AL02-0AB0", ["version"] = "V2.0" }) });
            if (name == "GetSoftwareTree") return Result(name, new JsonObject { ["paths"] = softwarePaths.DeepClone() }, incomplete ? "partial" : "complete");
            if (name.StartsWith("List", StringComparison.Ordinal)) return Result(name, new JsonObject { ["items"] = new JsonArray() });
            if (check?.Invoke() is { } refused) return refused;
            if (mismatch)
            {
                var request = PendingApproval.Create("foundation", release, name, "{\"changed\":true}", "{}", 120);
                Assert.Equal("denied", GenerationStepApproval.Match(request)!.Reason);
                return McpServer.V4Reject(name, TiaMcp.Logic.V4.HostBehavior.Confirmation("denied", request.PlanHash, request.RequestId));
            }
            var delegated = GenerationStepApproval.Match(PendingApproval.Create("foundation", release, name, args.ToJsonString(), "{}", 120));
            Assert.NotNull(delegated); Assert.Null(delegated!.Reason);
            writes++;
            if (advanceAfterWrite && writes == 1) clock = clock.AddMinutes(11);
            if (changeIdentity && writes == 1) bindingGeneration = "2";
            if (writes == stopAt && failure == "throw") throw new IOException("Injected dispatch failure");
            if (writes == stopAt && failure != null) return McpServer.V4Result(name, new JsonObject(),
                new TiaMcp.Core.Protocol.V4.Error("Injected failure", new TiaMcp.Core.Protocol.V4.PreconditionFailedDetails("fixture", null)),
                failure == "unknown" ? TiaMcp.Core.Protocol.V4.Outcome.Unknown : TiaMcp.Core.Protocol.V4.Outcome.Failed,
                failure == "unknown" ? TiaMcp.Core.Protocol.V4.Execution.Unknown : TiaMcp.Core.Protocol.V4.Execution.Completed,
                failure == "unknown" ? TiaMcp.Core.Protocol.V4.Completeness.Unknown : TiaMcp.Core.Protocol.V4.Completeness.None);
            return Result(name, new JsonObject());
        }, name => Descriptor(name), (pending, _, _) => {
            approvals++; pending.Validate(); Assert.Equal("plan", pending.Kind); Assert.NotNull(pending.PlanJson);
            Assert.True(pending.Operations.Length > 1);
            if (expireAtApproval) clock = clock.AddMinutes(11);
            return Task.FromResult(new ApprovalOutcome(pending, false, approvalReason));
        }, () => clock, () => cancelBetweenSteps && writes > 0);
    }
    private sealed class FixtureCatalog : IToolCatalogView
    {
        public IReadOnlyDictionary<string, ToolDescriptor> All { get; } = new Dictionary<string, ToolDescriptor>();
        public IReadOnlyDictionary<string, ToolDescriptor> IncludingUnavailable => All;
        public IReadOnlyList<ToolDescriptor> Lite => Array.Empty<ToolDescriptor>();
        public JsonArray BehaviorCapabilities { get; } = new();
        public ToolDescriptor? Find(string name, bool includeUnavailable = false) => null;
    }
    private sealed class FixtureWorker : IHostWorker
    {
        public bool Faulted => false;
        public JsonNode? Binding => null;
        public object SessionKey { get; } = new();
        public JsonObject Snapshot() => new();
        public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(new JsonObject());
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new NotSupportedException();
        public Task<IDisposable> Acquire(CancellationToken token) => throw new NotSupportedException();
        public Task<HostWorkerReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token)
            => throw new NotSupportedException();
        public void Dispose() { }
    }
    private ToolDescriptor? Descriptor(string name)
    {
        if (name is "CreateDevice" or "CreatePlcBlockGroup" or "MovePlcBlockToGroup")
        {
            var owner = name == "CreateDevice" ? typeof(TiaMcp.ToolPipeline.ModelContextProtocol.HardwareDevicesTools)
                : typeof(TiaMcp.ToolPipeline.ModelContextProtocol.PlcOrganisationTools);
            string member = name == "MovePlcBlockToGroup" ? "MoveBlockToGroupV4" : name + "V4";
            TiaMcp.ToolPipeline.ModelContextProtocol.DeclaredToolMetadata.Create(name, owner.GetMethod(member)!,
                _ => throw new InvalidOperationException("Metadata only."), out var current, HostConfiguration.ReleaseKey);
            return current;
        }

        // This suite injects ordinary step outcomes; the staged suite drives the real source policies.
        if (name == "ImportPlcExternalSource" || name == "GenerateBlocksFromExternalSource") return null;
        if (missingTool && name == "CreatePlcTag") return null;
        var schemas = BaselineSchemas(Path.Combine(repository, "manifest", "contracts", "v4", "baseline", HostConfiguration.ReleaseKey + ".json"));
        if (!schemas.TryGetValue(name, out var schema)) return null;
        return new ToolDescriptor(name, "", new Tool { Name = name, InputSchema = schema }, null, "", Array.Empty<ToolParameterDescriptor>(), new ToolDryRunDescriptor(true, true), null, "foundation");
    }
    // The baselines are 10-21 MB. Parsing one on every plan and execution step allocated about 850 GB per shard run and drove
    // thousands of background GCs, the load under which the test host crashed with an AccessViolationException (see
    // bin-build/refactor/engine-host-av). Each file is parsed once; duplicate tool names still fail.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyDictionary<string, JsonElement>> Schemas = new(StringComparer.OrdinalIgnoreCase);
    private static IReadOnlyDictionary<string, JsonElement> BaselineSchemas(string path) => Schemas.GetOrAdd(path, file =>
        JsonNode.Parse(File.ReadAllText(file))!["tools"]!.AsArray().ToDictionary(t => (string)t!["name"]!, t => JsonSerializer.SerializeToElement(t!["inputSchema"]), StringComparer.Ordinal));
    private static CallToolResult Result(string name, JsonObject data, string completeness = "complete")
    {
        var result = McpServer.V4Result(name, data);
        result.EditStructured(body => body["meta"]!["completeness"] = completeness);
        return result;
    }
    private JsonObject Plan(GenerationExecutionSession session, string release)
        => session.Plan(package, Machine(release).ToJsonString()).Structured()!["data"]!["plan"]!.AsObject();
    private static CallToolResult Apply(GenerationExecutionSession session, JsonObject plan, bool preview = false)
        => session.Apply((string)plan["planId"]!, (string)plan["planHash"]!, (string)plan["target"]!["projectIdentity"]!, null, preview);
    public static IEnumerable<object[]> Releases => new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" }.Select(r => new object[] { r });

    [Fact]
    public void Unit_inventory_keeps_block_and_type_identities_separate_from_root_objects()
    {
        var session = Session("17");
        var empty = Plan(session, "17");
        const string unit = "Cell";
        void Row(string kind, string name, string rootPath, string relative, string selector)
        {
            softwarePaths.Add(new JsonObject { ["kind"] = kind, ["name"] = name, ["unitName"] = unit,
                ["path"] = "PLC1/units/Cell" + rootPath, ["objectPath"] = relative, ["selectorParameter"] = selector });
        }
        Row("unit", unit, "", unit, "unitName");
        Row("block-group", "Library", "/blocks/Library", "Library", "groupPath");
        Row("block", "FB_MotorDol", "/blocks/Library/FB_MotorDol", "Library/FB_MotorDol", "blockPath");
        Row("type-group", "Library", "/types/Library", "Library", "groupPath");
        Row("type", "UDT_MotorDolStatus", "/types/Library/UDT_MotorDolStatus", "Library/UDT_MotorDolStatus", "typePath");
        Row("tag-group", "IO", "/tag-tables/IO", "IO", "groupPath");
        Row("tag-table", "Signals", "/tag-tables/IO/Signals", "IO/Signals", "table");
        Row("source-group", "Sources", "/external-sources/Sources", "Sources", "groupPath");
        Row("external-source", "Program", "/external-sources/Sources/Program", "Sources/Program", "externalSourceName");
        softwarePaths.Add(new JsonObject { ["kind"] = "block-group", ["name"] = "Library", ["objectPath"] = "units/Cell/Library",
            ["path"] = "PLC1/blocks/units/Cell/Library", ["selectorParameter"] = "groupPath" });
        var scoped = Plan(session, "17");
        Assert.Equal(new[] { "block:units/Cell/Library/FB_MotorDol", "type:units/Cell/Library/UDT_MotorDolStatus" },
            scoped["observed"]!["PLC1"]!["objectKeys"]!.AsArray().Select(n => (string?)n));
        Assert.True(JsonNode.DeepEquals(empty["conflicts"], scoped["conflicts"]));
        softwarePaths.Add(new JsonObject { ["kind"] = "block", ["name"] = "FB_MotorDol", ["objectPath"] = "FB_MotorDol",
            ["path"] = "PLC1/blocks/FB_MotorDol", ["selectorParameter"] = "blockPath" });
        var both = Plan(session, "17");
        Assert.Contains("block:FB_MotorDol", both["observed"]!["PLC1"]!["objectKeys"]!.AsArray().Select(n => (string?)n));
        Assert.Contains("FB_MotorDol", both["conflicts"]!.ToJsonString());
        Assert.Equal(0, writes);
    }

    [Fact]
    public void Unknown_software_inventory_row_reports_kind_and_object_path()
    {
        softwarePaths.Add(new JsonObject { ["kind"] = "unknown-kind", ["name"] = "Thing", ["objectPath"] = "Group/Thing" });
        var error = Assert.Throws<GenerationCallRejectionException>(() => Plan(Session("17"), "17"));
        Assert.Contains("unknown-kind", error.Message);
        Assert.Contains("Group/Thing", error.Message);
        Assert.Equal(0, writes);
    }

    [Fact]
    public void Empty_selected_phase_reports_execution_mode_without_dispatch()
    {
        var session = Session("17");
        var plan = Plan(session, "17");
        var populated = plan["steps"]!.AsArray().Select(step => (string)step!["phase"]!);
        var unavailable = plan["unavailable"]!.AsArray().Select(entry => (string)entry!["phase"]!);
        string empty = plan["phases"]!.AsArray().Select(phase => (string)phase!).Except(populated).Except(unavailable).First();
        var result = session.Apply((string)plan["planId"]!, (string)plan["planHash"]!, (string)plan["target"]!["projectIdentity"]!,
            new[] { empty }, false);
        Assert.Equal(false, (bool?)result.Structured()!["data"]!["dryRun"]);
        Assert.Equal(false, (bool?)result.Structured()!["data"]!["wouldChange"]);
        Assert.Equal(false, (bool?)result.Structured()!["data"]!["attempted"]);
        Assert.Equal(false, (bool?)result.Structured()!["data"]!["executed"]);
        Assert.Equal(0, writes);
        Assert.Equal(0, approvals);
    }

    [Fact]
    public void Large_plan_and_apply_preview_return_export_handles()
    {
        var session = Session("17");
        var tool = new GenerationTools("17", () => new StandardPackageStore(Path.Combine(repository, "content", "templates", "standards"),
            Path.Combine(root, "standards")), session);
        var previous = Environment.GetEnvironmentVariable("TIA_MCP_MAX_RESPONSE_CHARS");
        try
        {
            Environment.SetEnvironmentVariable("TIA_MCP_MAX_RESPONSE_CHARS", "6000");
            var machine = new TiaMcp.Logic.V4.Inputs.ToolArguments(JsonSerializer.SerializeToElement(Machine("17")));
            var planResult = tool.PlanProjectGeneration("tiamcp.basic", "1.0.0", machine);
            Assert.NotNull(planResult.Structured()!["data"]!["export"]!["id"]);
            var plan = Plan(session, "17");
            var preview = tool.ApplyGenerationPlan((string)plan["planId"]!, (string)plan["planHash"]!, (string)plan["target"]!["projectIdentity"]!);
            Assert.NotNull(preview.Structured()!["data"]!["export"]!["id"]);
            Assert.Equal(0, writes);
        }
        finally { Environment.SetEnvironmentVariable("TIA_MCP_MAX_RESPONSE_CHARS", previous); }
    }

    [Fact]
    public void Unreadable_catalog_identity_leaves_existing_station_in_conflict()
    {
        textTreeFirmware = "unreadable";
        var plan = Plan(Session("17"), "17");
        Assert.Contains("PLC1", plan["conflicts"]!.ToJsonString());
        Assert.Equal(0, writes);
    }

    [Fact]
    public void Existing_text_tree_station_uses_native_article_and_firmware()
    {
        var structured = Plan(Session("14sp1"), "14sp1");
        textTreeFirmware = "V2.0";
        var observed = Plan(Session("14sp1"), "14sp1");
        Assert.True(JsonNode.DeepEquals(structured["conflicts"], observed["conflicts"]));
        textTreeFirmware = "V1.0";
        var changed = Plan(Session("14sp1"), "14sp1");
        Assert.Contains("firmware", changed["conflicts"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, writes);
    }

    [Theory, MemberData(nameof(Releases))]
    public void Plan_uses_the_session_state_binding(string release)
    {
        var plan = Plan(Session(release), release);
        Assert.Equal("C:/Projects/Test.ap" + release, (string?)plan["target"]?["projectIdentity"]);
        Assert.Equal(0, writes);
    }

    [Theory, MemberData(nameof(Releases))]
    public void SameInputSameHashAndPreviewHasNoApprovalOrWrite(string release)
    {
        var session = Session(release); var first = Plan(session, release); var second = Plan(session, release);
        Assert.Equal(first.ToJsonString(), second.ToJsonString());
        Assert.True((bool?)Apply(session, first, true).Structured()!["ok"]);
        Assert.Equal(0, approvals); Assert.Equal(0, writes); Assert.False(Directory.Exists(Path.Combine(root, "runs")));
    }
    [Theory, MemberData(nameof(Releases))]
    public void FailureAtKStopsAndRecordsAllRemainingSteps(string release)
    {
        failure = "failed";
        var session = Session(release); var plan = Plan(session, release); var result = Apply(session, plan);
        Assert.Equal(2, writes); Assert.Equal(1, approvals);
        Assert.Equal("partial", (string?)result.Structured()!["meta"]!["outcome"]);
        var steps = result.Structured()!["data"]!["steps"]!.AsArray();
        Assert.Equal("succeeded", (string?)steps[0]!["status"]); Assert.Equal("failed", (string?)steps[1]!["status"]);
        Assert.All(steps.Skip(2), step => Assert.Equal("NOT_EXECUTED", (string?)step!["status"]));
        var restart = new GenerationRunStore(Path.Combine(root, "runs"));
        Assert.Equal("failed", (string?)restart.Read((string)result.Structured()!["data"]!["runId"]!)["status"]);
    }
    [Theory, MemberData(nameof(Releases))]
    public void UnknownNeverRetriesOrReplays(string release)
    {
        failure = "unknown"; var session = Session(release); var plan = Plan(session, release); var result = Apply(session, plan);
        Assert.Equal("unknown", (string?)result.Structured()!["meta"]!["outcome"]); Assert.Equal(2, writes);
        Apply(session, plan); Assert.Equal(2, writes);
    }
    public static IEnumerable<object[]> Refusals => Releases.SelectMany(r => new[] { "denied", "timeout" }.Select(reason => new object[] { r[0], reason }));
    [Theory, MemberData(nameof(Refusals))]
    public void ApprovalRefusalHasNoDispatchAndPersists(string release, string reason)
    {
        approvalReason = reason; var session = Session(release); var result = Apply(session, Plan(session, release));
        Assert.Equal("CONFIRMATION_REQUIRED", (string?)result.Structured()!["error"]!["code"]);
        Assert.Equal(0, writes); Assert.Equal(1, approvals); Assert.Equal("rejected-before-operation", (string?)result.Structured()!["data"]!["status"]);
    }
    [Theory, MemberData(nameof(Releases))]
    public void IdentityChangesBetweenStepsStopBeforeNextWrite(string release)
    {
        changeIdentity = true; var session = Session(release); var result = Apply(session, Plan(session, release));
        Assert.Equal(1, writes); Assert.Equal("partial", (string?)result.Structured()!["meta"]!["outcome"]);
    }
    [Theory, MemberData(nameof(Releases))]
    public void StaleHashAndWrongProjectRefuseBeforeApproval(string release)
    {
        var session = Session(release); var plan = Plan(session, release);
        Assert.Throws<GenerationCallRejectionException>(() => session.Apply((string)plan["planId"]!, "sha256:" + new string('a',64), "C:/Projects/Test.ap" + release, null, false));
        Assert.Throws<GenerationCallRejectionException>(() => session.Apply((string)plan["planId"]!, (string)plan["planHash"]!, "wrong", null, false));
        Assert.Equal(0, approvals); Assert.Equal(0, writes);
    }
    [Theory, MemberData(nameof(Releases))]
    public void ArgumentMismatchStopsBeforeDispatch(string release)
    {
        mismatch = true; var session = Session(release); var result = Apply(session, Plan(session, release));
        Assert.Equal(0, writes); Assert.Equal(1, approvals); Assert.Equal("rejected-before-operation", (string?)result.Structured()!["meta"]!["outcome"]);
    }
    [Theory, MemberData(nameof(Releases))]
    public void UnregisteredStepMakesItsPhaseUnavailable(string release)
    {
        missingTool = true; var session = Session(release); var plan = Plan(session, release);
        Assert.Contains(plan["unavailable"]!.AsArray(), row => (string?)row!["phase"] == "plcTags");
        Assert.Throws<ArgumentException>(() => session.Apply((string)plan["planId"]!, (string)plan["planHash"]!, (string)plan["target"]!["projectIdentity"]!, new[] { "plcTags" }, false));
        Assert.Equal(0, approvals); Assert.Equal(0, writes);
    }
    [Theory, MemberData(nameof(Releases))]
    public void PartialReadbackAndMissingPortalRefusePlanning(string release)
    {
        incomplete = true; var session = Session(release); Assert.Throws<GenerationCallRejectionException>(() => Plan(session, release));
        noPortal = true; incomplete = false; var error = Assert.Throws<GenerationCallRejectionException>(() => Plan(session, release));
        Assert.Contains("ConnectPortal", error.Message); Assert.Equal(0, writes);
    }
    [Fact]
    public void RestartPreservesInterruptedIntentAsUnknown()
    {
        var store = new GenerationRunStore(Path.Combine(root, "runs"));
        string run = store.Begin(new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["id"] = "s1" }, new JsonObject { ["id"] = "s2" }) });
        store.Append(run, new JsonObject { ["event"] = "step-start", ["stepId"] = "s1", ["requestId"] = "r1" });
        var restored = new GenerationRunStore(Path.Combine(root, "runs")).Read(run);
        Assert.Equal("unknown", (string?)restored["steps"]![0]!["status"]); Assert.Equal("NOT_EXECUTED", (string?)restored["steps"]![1]!["status"]);
        Assert.Equal("unknown", (string?)restored["status"]);
        Assert.Throws<ArgumentException>(() => store.Read("../escape"));
    }
    [Theory, MemberData(nameof(Releases))]
    public void DispatchExceptionIsUnknownAndRetainsEvidence(string release)
    {
        failure = "throw"; var session = Session(release); var result = Apply(session, Plan(session, release));
        Assert.Equal("unknown", (string?)result.Structured()!["meta"]!["outcome"]);
        Assert.Contains("Injected dispatch failure", result.Structured()!["data"]!.ToJsonString());
        Assert.Equal(2, writes);
    }
    [Theory, MemberData(nameof(Releases))]
    public void FirstStepFailureKeepsFailedOutcome(string release)
    {
        failure = "failed"; stopAt = 1; var session = Session(release); var result = Apply(session, Plan(session, release));
        Assert.Equal("failed", (string?)result.Structured()!["meta"]!["outcome"]); Assert.Equal(1, writes);
        Assert.All(result.Structured()!["data"]!["steps"]!.AsArray().Skip(1), s => Assert.Equal("NOT_EXECUTED", (string?)s!["status"]));
    }
    [Fact]
    public void ApplyRequestCarriesPlanHashBeforeItsStartRow()
    {
        var session = Session("19"); var plan = Plan(session, "19");
        var log = new AuditLog(Path.Combine(root, "apply-audit"));
        using var useLog = AuditInvocation.UseLog(log);
        using (var invocation = AuditInvocation.Begin(true, "foundation", "19", "ApplyGenerationPlan"))
            invocation!.Complete(Apply(session, plan).Structured()!.ToJsonString());
        var rows = log.Read();
        Assert.Equal(new[] { "request", "start", "end" }, rows.Select(row => row.Event));
        Assert.Equal((string?)plan["planHash"], rows[0].PlanHash);
        Assert.Equal("succeeded", rows[2].Outcome);
        Assert.True(log.Verify().Passed);
    }
    [Fact]
    public void CorrelatedAuditRowsRetainLegacyHashChain()
    {
        var log = new AuditLog(Path.Combine(root, "audit"));
        log.Append("request", "legacy", "foundation", "19", "CreatePlcTag");
        log.Append("request", "step-request", "foundation", "19", "CreatePlcTag", planHash: new string('a',64),
            planId: "plan", stepId: "step", runId: "run", parentRequestId: "parent");
        log.Append("end", "step-request", "foundation", "19", "CreatePlcTag", outcome: "succeeded",
            planId: "plan", stepId: "step", runId: "run", parentRequestId: "parent");
        Assert.True(log.Verify().Passed); Assert.Equal(3, log.Verify().Count);
        var rows = log.Read(); Assert.Null(rows[0].PlanId); Assert.Equal("parent", rows[1].ParentRequestId); Assert.Equal("run", rows[2].RunId);
        Assert.Equal(new string('a', 64), rows[1].PlanHash);
    }
    [Theory, MemberData(nameof(Releases))]
    public void ExpiryIsCheckedAfterApprovalButNotBetweenWrites(string release)
    {
        advanceAfterWrite = true; var session = Session(release); var result = Apply(session, Plan(session, release));
        Assert.Equal("succeeded", (string?)result.Structured()!["data"]!["status"]);
        writes = 0; advanceAfterWrite = false; expireAtApproval = true; session = Session(release);
        result = Apply(session, Plan(session, release)); Assert.Equal(0, writes);
        Assert.Contains("expired", result.Structured()!["data"]!["stoppingReason"]!.ToString());
    }
    [Theory, MemberData(nameof(Releases))]
    public void CancellationHasItsOwnStopTypeAndKeepsEarlierSteps(string release)
    {
        cancelBetweenSteps = true; var session = Session(release); var result = Apply(session, Plan(session, release));
        Assert.Equal("cancelled", (string?)result.Structured()!["data"]!["status"]);
        Assert.Equal("partial", (string?)result.Structured()!["meta"]!["outcome"]); Assert.Equal(1, writes);
    }
    [Fact]
    public void StepAuditHashMeansOnlyTheToolHash()
    {
        var log = new AuditLog(Path.Combine(root, "step-audit"));
        using var use = AuditInvocation.UseLog(log);
        foreach (var hash in new string?[] { null, new string('a', 64) })
        using (AuditInvocation.GenerationStep("plan", "step", "run", "parent", hash, Guid.NewGuid().ToString("N")))
        using (var invocation = AuditInvocation.Begin(true, "foundation", "19", "CreatePlcTag"))
        { invocation!.RecordRequest(new string('b', 64)); invocation.Start(); invocation.End("succeeded"); }
        var requests = log.Read().Where(r => r.Event == "request").ToArray();
        Assert.Null(requests[0].PlanHash); Assert.Equal(new string('a',64), requests[1].PlanHash);
        Assert.True(log.Verify().Passed);
    }
    [Fact]
    public void SuccessfulRunChangesReplanSeedAndBindingAlsoChangesPlanId()
    {
        var session = Session("19"); var first = Plan(session, "19"); Apply(session, first);
        var second = Plan(session, "19"); Assert.NotEqual((string?)first["planId"], (string?)second["planId"]);
        bindingGeneration = "2"; var third = Plan(session, "19"); Assert.NotEqual((string?)second["planId"], (string?)third["planId"]);
    }
    [Fact]
    public void Plans_without_library_entries_keep_their_observation_reads()
    {
        var session = Session("21");
        Plan(session, "21");
        Assert.Equal(new[] { "GetSessionState", "GetProjectTree", "GetSoftwareTree", "ListPlcExternalSources", "ListPlcTagTables", "GetSessionState" },
            calls);
    }

    private readonly List<(string Name, JsonObject Arguments)> libraryCalls = new();
    private readonly List<(string Name, bool Preview, string? RequestId)> libraryRequestIds = new();
    private string? libraryOpen;
    private JsonArray? masterCopyContents;
    private bool overviewTruncated;
    private string overviewFolder = "Blocks";
    private JsonArray overviewRootCopies = new();
    private bool overviewHasCopy = true;
    private GenerationExecutionSession LibrarySession(TiaMcp.Generation.Planning.Tests.PlanningFixture fixture, string project)
    {
        string release = fixture.Machine.Target.Release;
        HostConfiguration.ReleaseKey = release;
        HostConfiguration.Worker = new FixtureWorker();
        HostConfiguration.Current.Catalog = new FixtureCatalog();
        var hashes = new Dictionary<string, string>();
        return new GenerationExecutionSession(() => root, (name, args, check) => {
            libraryCalls.Add((name, args.DeepClone().AsObject()));
            libraryRequestIds.Add((name, (bool?)args["dryRun"] == true, AuditInvocation.CurrentRequestId));
            if (name == "GetSessionState") return Result(name, new JsonObject { ["sessionState"] = new JsonObject { ["connected"] = true,
                ["binding"] = new JsonObject { ["identity"] = new JsonObject { ["projectPath"] = project, ["processId"] = 1234,
                ["processStartUtc"] = "2026-10-10T00:00:00Z", ["generation"] = "1" } } } });
            if (name == "GetProjectTree") return Result(name, new JsonObject { ["devices"] = new JsonArray(new JsonObject {
                ["kind"] = "device", ["name"] = "PLC1",
                ["articleNumber"] = "synthetic.article", ["version"] = "V1" }) });
            if (name == "GetSoftwareTree") return Result(name, new JsonObject { ["paths"] = new JsonArray() });
            if (name.StartsWith("List", StringComparison.Ordinal)) return Result(name, new JsonObject { ["items"] = new JsonArray() });
            if (name == "ManageGlobalLibrary") return Result(name, new JsonObject { ["evidence"] = new JsonObject { ["records"] = new JsonArray(
                new JsonObject { ["values"] = new JsonObject { ["Name"] = libraryOpen ?? "Std_V" + release } }) } }, "partial");
            if (name == "GetLibraryType") return Result(name, new JsonObject { ["evidence"] = new JsonObject { ["truncated"] = false, ["records"] =
                (string?)args["typePath"] == "Types/UDT_Status"
                    ? new JsonArray(Row("1.0.0", "Committed"), Row("1.1.0", "Committed"), Row("2.0.0", "Committed"), Row("1.2.0", "InWork"))
                    : new JsonArray(Row("1.0.0", "Committed")) } }, "partial");
            if (name == "ManageLibraryMasterCopy" && (string?)args["action"] == "read") return Result(name,
                new JsonObject { ["evidence"] = new JsonObject { ["before"] = new JsonObject { ["values"] = new JsonObject { ["Name"] = "FB_Valve" } } } });
            // The adapter's ReadLibraryOverview shape: masterCopyFolder tree with MasterCopyRow entries (name, contents[contentName, contentType]).
            if (name == "GetLibraryOverview") return Result(name, new JsonObject { ["evidence"] = new JsonObject {
                ["library"] = new JsonObject { ["name"] = libraryOpen ?? "Std_V" + release }, ["masterCopyItems"] = 1, ["truncated"] = overviewTruncated,
                ["masterCopyFolder"] = new JsonObject { ["path"] = "", ["name"] = "Master copies", ["folderClass"] = "MasterCopySystemFolder",
                    ["masterCopies"] = overviewRootCopies.DeepClone(), ["folders"] = new JsonArray(new JsonObject { ["path"] = overviewFolder,
                        ["name"] = overviewFolder,
                        ["folderClass"] = "MasterCopyUserFolder",
                        ["masterCopies"] = overviewTruncated || !overviewHasCopy ? new JsonArray() : new JsonArray(new JsonObject {
                            ["name"] = "FB_Valve", ["author"] = "fixture", ["creationDate"] = "2026-10-10T00:00:00Z",
                            ["contents"] = masterCopyContents?.DeepClone() ?? new JsonArray(new JsonObject { ["contentName"] = "FB_Valve",
                                ["contentType"] = "Siemens.Engineering.SW.Blocks.FB" }) }),
                        ["masterCopiesTruncated"] = overviewTruncated, ["folders"] = new JsonArray() }) } } }, overviewTruncated ? "partial" : "complete");
            if ((bool?)args["dryRun"] == true)
            {
                // A native WritePreview: the tool's own plan hash and target identity.
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name + args.ToJsonString())))
                    .ToLowerInvariant();
                hashes[name] = hash;
                return Result(name, new JsonObject { ["planHash"] = hash, ["targetIdentity"] = new JsonObject { ["projectPath"] = project } });
            }
            if (check?.Invoke() is { } refused) return refused;
            if (name is "ManageLibraryTypeVersion" or "ManageLibraryMasterCopy")
                Assert.Equal(hashes[name], (string?)args["expectedPlanHash"]);
            return Result(name, new JsonObject());
        }, name => Descriptor(name), (pending, _, _) => {
            approvals++; pending.Validate(); Assert.Equal("plan", pending.Kind);
            return Task.FromResult(new ApprovalOutcome(pending, false, null));
        }, () => clock);
        static JsonObject Row(string version, string state) => new() { ["versionNumber"] = version, ["state"] = state };
    }
    private static TiaMcp.Generation.Planning.Tests.PlanningFixture LibraryFixture(string project, string release = "21")
    {
        var fixture = new TiaMcp.Generation.Planning.Tests.PlanningFixture(release);
        fixture.Emits.Clear();
        fixture.AddLibraryTypes();
        fixture.Machine.Target.Project.ProjectIdentity = project;
        return fixture;
    }

    [Fact]
    public void Library_entries_are_observed_read_only_and_apply_with_one_approval_and_their_own_previews()
    {
        const string project = "C:/Projects/Library.ap21";
        var fixture = LibraryFixture(project);
        var session = LibrarySession(fixture, project);
        var plan = session.Plan(fixture.Package(), GenerationDocuments.Canonical(fixture.Machine)).Structured()!["data"]!["plan"]!.AsObject();
        Assert.Empty(plan["unavailable"]!.AsArray());
        Assert.Equal(new[] { "ManageGlobalLibrary", "GetLibraryOverview", "ManageLibraryMasterCopy", "GetLibraryType", "GetLibraryType" },
            libraryCalls.Select(c => c.Name).Where(n => n.Contains("Library", StringComparison.Ordinal)));
        Assert.Equal("list", (string?)libraryCalls.Single(c => c.Name == "ManageGlobalLibrary").Arguments["action"]);
        Assert.Equal("read", (string?)libraryCalls.Single(c => c.Name == "ManageLibraryMasterCopy").Arguments["action"]);
        var overview = libraryCalls.Single(c => c.Name == "GetLibraryOverview").Arguments;
        Assert.Equal(("Std_V21", false, true), ((string?)overview["libraryName"], (bool?)overview["includeTypes"], (bool?)overview["includeMasterCopies"]));
        Assert.All(libraryCalls.Where(c => c.Name == "GetLibraryType"), c => Assert.Equal("Std_V21", (string?)c.Arguments["libraryName"]));
        var steps = plan["steps"]!.AsArray().Select(s => s!.AsObject()).ToArray();
        var udt = steps.Single(s => (string?)s["tool"] == "ManagePlcDocuments");
        Assert.Equal("1.1.0", (string?)udt["arguments"]!["version"]);
        Assert.Equal("Std_V21", (string?)udt["arguments"]!["libraryName"]);
        Assert.Equal("1.0.0", (string?)steps.Single(s => (string?)s["tool"] == "ManageLibraryTypeVersion")["arguments"]!["version"]);
        Assert.Equal("Blocks/FB_Valve", (string?)steps.Single(s => (string?)s["tool"] == "ManageLibraryMasterCopy")["arguments"]!["sourcePath"]);

        libraryCalls.Clear();
        var result = session.Apply((string)plan["planId"]!, (string)plan["planHash"]!, project, new[] { "project", "plcLibraryTypes", "plcLibrary" }, false);
        Assert.Equal("succeeded", (string?)result.Structured()!["data"]!["status"]);
        Assert.Equal(1, approvals);
        var writes = libraryCalls.Where(c => c.Name is "ManagePlcDocuments" or "ManageLibraryTypeVersion" or "ManageLibraryMasterCopy").ToArray();
        Assert.Equal(new[] { ("ManagePlcDocuments", false), ("ManageLibraryTypeVersion", true), ("ManageLibraryTypeVersion", false),
            ("ManageLibraryMasterCopy", true), ("ManageLibraryMasterCopy", false) }, writes.Select(c => (c.Name, (bool?)c.Arguments["dryRun"] == true)));
        Assert.All(writes.Where(c => (bool?)c.Arguments["dryRun"] == true), c => Assert.Null(c.Arguments["expectedPlanHash"]));
        Assert.Null(writes[0].Arguments["expectedPlanHash"]);
    }

    [Fact]
    public void Each_step_preview_and_write_runs_under_the_request_id_its_run_record_names()
    {
        const string project = "C:/Projects/Library.ap21";
        var fixture = LibraryFixture(project);
        var session = LibrarySession(fixture, project);
        var plan = session.Plan(fixture.Package(), GenerationDocuments.Canonical(fixture.Machine)).Structured()!["data"]!["plan"]!.AsObject();
        libraryRequestIds.Clear();
        var result = session.Apply((string)plan["planId"]!, (string)plan["planHash"]!, project, new[] { "project", "plcLibraryTypes", "plcLibrary" }, false);
        Assert.Equal("succeeded", (string?)result.Structured()!["data"]!["status"]);
        string run = (string)result.Structured()!["data"]!["runId"]!;
        var events = File.ReadAllLines(Path.Combine(root, "runs", run + ".jsonl")).Select(line => JsonNode.Parse(line)!).ToArray();
        string[] Ids(string kind) => events.Where(e => (string?)e["event"] == kind).Select(e => (string)e["requestId"]!).ToArray();
        var steps = libraryRequestIds.Where(c => c.Name is "ManagePlcDocuments" or "ManageLibraryTypeVersion" or "ManageLibraryMasterCopy").ToArray();
        // Each preview has its own id, distinct from the step it reviews.
        Assert.Equal(2, Ids("step-preview").Length);
        Assert.Equal(Ids("step-preview"), steps.Where(c => c.Preview).Select(c => c.RequestId));
        var writes = steps.Where(c => !c.Preview).Select(c => c.RequestId!).ToArray();
        Assert.Equal(3, writes.Distinct().Count());
        Assert.Subset(Ids("step-start").ToHashSet(), writes.ToHashSet());
        Assert.Empty(Ids("step-preview").Intersect(Ids("step-start")));
    }

    [Fact]
    public void A_global_library_that_is_not_open_is_never_opened_and_leaves_its_entries_unavailable()
    {
        const string project = "C:/Projects/Library.ap21";
        libraryOpen = "Other";
        var fixture = LibraryFixture(project);
        var session = LibrarySession(fixture, project);
        var plan = session.Plan(fixture.Package(), GenerationDocuments.Canonical(fixture.Machine)).Structured()!["data"]!["plan"]!.AsObject();
        Assert.Contains("Open library libs/Std_V21.al21 with ManageGlobalLibrary(action=open, openMode=ReadOnly) and replan.",
            plan["unavailable"]!.ToJsonString());
        Assert.Equal(new[] { "ManageGlobalLibrary" }, libraryCalls.Select(c => c.Name).Where(n => n.Contains("Library", StringComparison.Ordinal)));
        Assert.DoesNotContain(plan["steps"]!.AsArray(), s => ((string?)s!["tool"])!.Contains("Library", StringComparison.Ordinal)
            || (string?)s["tool"] == "ManagePlcDocuments");
    }

    [Theory, InlineData("20"), InlineData("21")]
    public void Library_steps_bind_to_the_real_schemas_validators_and_release_capabilities(string release)
    {
        string project = "C:/Projects/Library.ap" + release;
        var fixture = LibraryFixture(project, release);
        var plan = LibrarySession(fixture, project).Plan(fixture.Package(), GenerationDocuments.Canonical(fixture.Machine))
            .Structured()!["data"]!["plan"]!.AsObject();
        Assert.Empty(plan["unavailable"]!.AsArray());
        var steps = plan["steps"]!.AsArray().Select(s => s!.AsObject())
            .Where(s => (string?)s["tool"] is "ManagePlcDocuments" or "ManageLibraryTypeVersion" or "ManageLibraryMasterCopy").ToArray();
        Assert.Equal(new[] { "ManageLibraryMasterCopy", "ManageLibraryTypeVersion", "ManagePlcDocuments" },
            steps.Select(s => (string)s["tool"]!).OrderBy(n => n, StringComparer.Ordinal));
        foreach (var step in steps)
        {
            string tool = (string)step["tool"]!;
            var args = step["arguments"]!.AsObject().DeepClone().AsObject();
            if (tool != "ManagePlcDocuments") args["expectedPlanHash"] = new string('0', 64);
            var descriptor = Descriptor(tool)!;
            var bound = CanonicalParameterTool.ApplyDefaults(tool, new TiaMcp.Logic.V4.Inputs.ToolArguments(JsonSerializer.SerializeToElement(args)),
                out var defaultError, prepareDirectory: false);
            Assert.Null(defaultError);
            Assert.Null(new TiaMcp.Logic.V4.Inputs.InputSchema(descriptor.Tool.InputSchema)
                .Validate(CanonicalParameterTool.PublicArguments(descriptor, bound).Json, "arguments"));
            Assert.Null(ReleaseCapabilityQuery.Problem(tool, release, args));
            var method = tool == "ManagePlcDocuments" ? typeof(SoftwareUnitDeepTools).GetMethod("ManagePlcDocumentsV4")!
                : typeof(LibraryTools).GetMethod(tool + "V4")!;
            // Every argument the tool reads, from the step or from the tool's own default.
            string Text(string name) => args[name] is JsonValue value ? value.ToString()
                : (string)method.GetParameters().Single(p => p.Name == name).DefaultValue!;
            Assert.All(method.GetParameters().Where(p => !p.HasDefaultValue), p => Assert.True(args.ContainsKey(p.Name!), tool + " misses " + p.Name));
            Assert.False((bool)args["dryRun"]!);
            Assert.Equal("Std_V" + release, Text("libraryName"));
            if (tool == "ManagePlcDocuments")
                Assert.True(TiaMcp.Logic.Siemens.SoftwareUnitDeepLogic.ValidateDocumentRequest(Text("action"), Text("objectKind"), Text("name"),
                    Text("unitName"), Text("unitKind"), Text("directoryPath"), Text("importOption"), Text("libraryName"), Text("masterCopyPath"),
                    Text("copyMode"), Text("typePath"), Text("version"), Text("updatePathsMode"), false));
            else
            {
                Assert.Equal("instantiate", Text("action"));
                TiaMcp.Adapters.Libraries.LibraryPolicy.ValidateInstantiationTarget(tool == "ManageLibraryMasterCopy" ? Text("targetKind") : "block",
                    Text("targetSoftwarePath"), Text("targetGroupPath"), tool == "ManageLibraryMasterCopy" ? Text("copyMode") : "");
                if (tool == "ManageLibraryTypeVersion")
                {
                    Assert.Equal("block", TiaMcp.Adapters.Libraries.LibraryPolicy
                        .InstantiationVersionKind("CodeBlockLibraryTypeVersion", Text("updatePathsMode")));
                    Assert.NotEqual("", Text("typePath")); Assert.NotEqual("", Text("version"));
                }
                else Assert.NotEqual("", Text("sourcePath"));
            }
        }
    }

    [Fact]
    public void A_master_copy_overview_listing_other_contents_leaves_the_block_unavailable()
    {
        const string project = "C:/Projects/Library.ap21";
        masterCopyContents = new JsonArray(new JsonObject { ["contentName"] = "FB_Valve", ["contentType"] = "Siemens.Engineering.SW.Blocks.FB" },
            new JsonObject { ["contentName"] = "DB_Valve", ["contentType"] = "Siemens.Engineering.SW.Blocks.InstanceDB" });
        var fixture = LibraryFixture(project);
        var plan = LibrarySession(fixture, project).Plan(fixture.Package(), GenerationDocuments.Canonical(fixture.Machine))
            .Structured()!["data"]!["plan"]!.AsObject();
        Assert.Contains("shows master copy Blocks/FB_Valve in library Std_V21 contains FB_Valve, DB_Valve; the plan expects exactly the block FB_Valve.",
            (string?)plan["unavailable"]!.AsArray().Single(u => (string?)u!["phase"] == "plcLibrary")!["reason"]);
        Assert.DoesNotContain(plan["steps"]!.AsArray(), s => (string?)s!["tool"] == "ManageLibraryMasterCopy");
    }

    [Fact]
    public void Plans_without_master_copies_make_no_overview_read()
    {
        const string project = "C:/Projects/Library.ap21";
        var fixture = LibraryFixture(project);
        fixture.Emits.Clear();
        fixture.Emits.Add(JsonNode.Parse("""{"kind":"plc.type","type":"lib:fixture.planning/fc.helper@^1"}"""));
        var plan = LibrarySession(fixture, project).Plan(fixture.Package(), GenerationDocuments.Canonical(fixture.Machine))
            .Structured()!["data"]!["plan"]!.AsObject();
        Assert.Empty(plan["unavailable"]!.AsArray());
        Assert.Equal(new[] { "ManageGlobalLibrary", "GetLibraryType", "GetLibraryType" },
            libraryCalls.Select(c => c.Name).Where(n => n.Contains("Library", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_truncated_overview_that_misses_the_master_copy_is_a_precise_reason()
    {
        const string project = "C:/Projects/Library.ap21";
        overviewTruncated = true;
        var fixture = LibraryFixture(project);
        var plan = LibrarySession(fixture, project).Plan(fixture.Package(), GenerationDocuments.Canonical(fixture.Machine))
            .Structured()!["data"]!["plan"]!.AsObject();
        Assert.Contains("GetLibraryOverview listed only part of the master copies of library Std_V21 (more than 5000 items or 16 folder levels) and not " +
            "Blocks/FB_Valve", (string?)plan["unavailable"]!.AsArray().Single(u => (string?)u!["phase"] == "plcLibrary")!["reason"]);
        Assert.DoesNotContain(plan["steps"]!.AsArray(), s => (string?)s!["tool"] == "ManageLibraryMasterCopy");
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Overview_master_copies_match_sourcePath_segments_by_name_including_percent_and_slash_names(bool present)
    {
        const string project = "C:/Projects/Library.ap21";
        overviewFolder = "Valves 100%";
        overviewHasCopy = present;
        // A root copy whose own name contains '/' has the same joined text as Valves 100%/FB_Valve but is not addressable by sourcePath.
        overviewRootCopies = new JsonArray(new JsonObject { ["name"] = "Valves 100%/FB_Valve", ["contents"] = new JsonArray(
            new JsonObject { ["contentName"] = "Other", ["contentType"] = "Siemens.Engineering.SW.Blocks.FB" }) });
        var fixture = LibraryFixture(project);
        fixture.Documents["library.json"]["types"]!.AsArray().Single(t => (string?)t!["id"] == "fb.valve")!["implementations"]![0]!["masterCopyPath"] =
            "Valves 100%/FB_Valve";
        var plan = LibrarySession(fixture, project).Plan(fixture.Package(), GenerationDocuments.Canonical(fixture.Machine))
            .Structured()!["data"]!["plan"]!.AsObject();
        if (!present)
        {
            Assert.Contains("GetLibraryOverview does not list master copy Valves 100%/FB_Valve in library Std_V21",
                (string?)plan["unavailable"]!.AsArray().Single(u => (string?)u!["phase"] == "plcLibrary")!["reason"]);
            return;
        }
        Assert.Empty(plan["unavailable"]!.AsArray());
        Assert.Equal("Valves 100%/FB_Valve", (string?)plan["steps"]!.AsArray()
            .Single(s => (string?)s!["tool"] == "ManageLibraryMasterCopy")!["arguments"]!["sourcePath"]);
    }
}
