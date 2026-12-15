using TiaMcp.Tests.Shared;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Generation.Planning.Tests;
using TiaMcp.Logic.Generation;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using GenerationSession = TiaMcp.ToolPipeline.ModelContextProtocol.GenerationExecutionSession;
using Session = TiaMcp.FoundationHost.HostSession;
using SessionTests = OperatorSessionTestsPlc;
using ApprovalSettings = TiaMcp.Core.Protocol.Settings.ApprovalSettings;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class SessionStateTests
{
    [Theory] [InlineData("14sp1")] [InlineData("15.1")] [InlineData("16")] [InlineData("17")]
    [InlineData("18")] [InlineData("19")] [InlineData("20")] [InlineData("21")]
    public void Standalone_worker_does_not_borrow_another_hosts_HTTP_staging_state(string release)
    {
        bool previous = TiaMcp.ToolPipeline.ModelContextProtocol.ImportStagingTools.HttpTransport;
        using var worker = new WorkerClient(release, "unused-worker", "unused-api", false) { SharedSession = true };
        try
        {
            TiaMcp.ToolPipeline.ModelContextProtocol.ImportStagingTools.HttpTransport = true;
            var request =
                new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() { Name = "ConnectPortal" });
            using var scope = ((IFoundationSessionWorker)worker).EnterRequest(request);
            Assert.Null(scope);
            Assert.Null(((IFoundationSessionWorker)worker).StagingOwner);
        }
        finally { TiaMcp.ToolPipeline.ModelContextProtocol.ImportStagingTools.HttpTransport = previous; }
    }

    [Fact]
    public async Task Host_tool_call_publishes_registration_once_and_ends_idle()
    {
        using var fixture = new SessionTests.Fixture("21"); using var registration = fixture.Register();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool block = false;
        var tool = new HostOnlyTool(async token => {
            if (block) { entered.TrySetResult(true); await release.Task.WaitAsync(token); }
            return new CallToolResult { Content = [], StructuredContent = StructuredContentBoundary.ToElement(new JsonObject { ["schemaVersion"] = 4,
                ["ok"] = true, ["data"] = new JsonObject(), ["error"] = null, ["meta"] = new JsonObject { ["outcome"] = "succeeded" } }) };
        });
        using var session = new Session("21", "host-only fixture", false, [tool], [], () => new JsonObject(), () => { });
        using var member = registration.Register(session);
        await using var ai = await SessionTests.Peer.Ai(session);
        int changes = 0;
        var published = new List<JsonObject>();
        void Capture()
        {
            changes++;
            published.Add(JsonNode.Parse(File.ReadAllText(registration.FilePath))!["sessions"]!.AsArray().Single()!.AsObject());
        }
        session.StateChanged += Capture;
        try
        {
            const int count = 4;
            for (int call = 1; call <= count; call++)
            {
                await ai.Tool(tool.ProtocolTool.Name);
                Assert.Equal(call, changes); Assert.Equal(call, published.Count);
                Assert.False((bool?)published[^1]["callInProgress"]);
                Assert.Equal("idle", (string?)published[^1]["worker"]?["state"]);
                Assert.Equal(call, published[^1]["recentCalls"]!.AsArray().Count);
            }
            block = true;
            var pending = ai.Tool(tool.ProtocolTool.Name);
            try
            {
                await entered.Task.WaitAsync(TestDeadlines.Hang);
                Assert.False(pending.IsCompleted);
                Assert.False(session.TryBeginHostShutdown()); Assert.False(registration.TryBeginShutdown());
                Assert.True((bool?)session.Snapshot()["callInProgress"]);
                Assert.Equal("busy", (string?)session.Snapshot()["worker"]?["state"]);
                Assert.Equal(count, changes); Assert.Equal(count, published.Count);
            }
            finally { release.TrySetResult(true); await pending.WaitAsync(TestDeadlines.Hang); }
            Assert.Equal(count + 1, changes); Assert.Equal(count + 1, published.Count);
            Assert.All(published, state => {
                Assert.False((bool?)state["callInProgress"]);
                Assert.Equal("idle", (string?)state["worker"]?["state"]);
            });
            Assert.Equal(count + 1, published[^1]["recentCalls"]!.AsArray().Count);
            Assert.True(registration.TryBeginShutdown()); registration.CancelShutdown();
        }
        finally { session.StateChanged -= Capture; release.TrySetResult(true); }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Host_tool_call_failure_publishes_once_and_releases_shutdown_admission(bool setupFailure)
    {
        using var fixture = new SessionTests.Fixture("21"); using var registration = fixture.Register();
        bool invoked = false;
        var tool = new HostOnlyTool(_ => { invoked = true; throw new InvalidOperationException("Fixture host-only failure."); });
        using var session = new Session("21", "host-only fixture", setupFailure, [tool], [tool], () => new JsonObject(), () => { });
        using var member = registration.Register(session);
        int changes = 0;
        void Count() => changes++;
        session.StateChanged += Count;
        try
        {
            var request =
                new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                    Name = tool.ProtocolTool.Name, Arguments = new Dictionary<string, JsonElement>() });
            var observed = setupFailure ? session.Tools.Single() : session.OperatorTools.Single();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => observed.InvokeAsync(request).AsTask());
            Assert.Equal(setupFailure ? "AI clients cannot join an operator-owned session." : "Fixture host-only failure.", error.Message);
            Assert.Equal(!setupFailure, invoked); Assert.Equal(1, changes);
            var state = JsonNode.Parse(File.ReadAllText(registration.FilePath))!["sessions"]!.AsArray().Single()!;
            Assert.False((bool?)state["callInProgress"]); Assert.Equal("idle", (string?)state["worker"]?["state"]);
            Assert.Equal(setupFailure ? 0 : 1, state["recentCalls"]!.AsArray().Count);
            Assert.True(session.TryBeginHostShutdown()); session.CancelHostShutdown();
        }
        finally { session.StateChanged -= Count; }
    }

    internal sealed class HostOnlyTool(Func<CancellationToken, ValueTask<CallToolResult>> invoke, string name = "FixtureHostOnly", JsonElement? schema = null)
        : McpServerTool
    {
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool { get; } = new() { Name = name, Description = "[L1][Project][READ] Offline fixture operation.",
            InputSchema = schema ?? JsonSerializer.SerializeToElement(new { type = "object", properties = new { }, additionalProperties = false }) };
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken token = default)
            => invoke(token);
    }

    [Theory] [InlineData("14sp1")] [InlineData("15.1")] [InlineData("16")]
    [InlineData("17")] [InlineData("18")] [InlineData("19")]
    public void Legacy_projections_preserve_cached_unbinding_instead_of_the_previous_approval_target(string release)
    {
        using var worker = new WorkerClient(release, "unused-worker", "unused-api", false);
        void Cached(string field, JsonObject value) => typeof(WorkerClient).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(worker, value);
        Cached("approvalIdentity", new JsonObject { ["ProcessId"] = Environment.ProcessId, ["ProjectFile"] = "C:/previous.ap19", ["BindingEpoch"] = 4 });
        Cached("hostState", new JsonObject { ["ReleaseKey"] = release, ["IsAttached"] = true, ["ProcessId"] = Environment.ProcessId,
            ["ProjectFile"] = null, ["OwnsProject"] = false, ["IsLocalSession"] = false,
            ["IdentityStatus"] = "unverified-cached-pid", ["RuntimeConnectionStatus"] = "not-probed" });
        var legacy = worker.HostSnapshot();
        var state = SharedSessionState.For(worker).Snapshot(release);
        Assert.True(JsonNode.DeepEquals(legacy["binding"], state["binding"]));
        Assert.Null(state["binding"]?["identity"]?["projectPath"]);
        Assert.Null(WorkbenchControlSession.For(worker).Project);
    }

    [Theory] [InlineData("20")] [InlineData("21")]
    public async Task Real_worker_status_shape_drives_host_planning_and_operator_binding(string release)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "TiaMcp.FoundationHost.Tests.exe");
        TiaMcp.Tests.Shared.TestPaths.WriteFixtureFile(Path.Combine(AppContext.BaseDirectory, "TiaMcp.Adapter." + release + ".dll"), "offline session fixture");
        using var worker = new WorkerClient(release, exe, AppContext.BaseDirectory, true) { Bundled = false, SharedSession = true };
        await worker.Call("Attach", new JsonObject { ["processId"] = Environment.ProcessId }, CancellationToken.None);
        var services = FoundationHostPorts.CreateServices(worker, release, () => new JsonObject { ["ready"] = true }, AppContext.BaseDirectory);
        using var pipeline = new TiaMcp.FoundationHost.ToolHostPipeline(release, services, Array.Empty<McpServerTool>());
        using var scope = pipeline.EnterSession();
        var raw = worker.SharedStatus!;
        Assert.NotNull(raw["binding"]?["processId"]);
        Assert.Null(raw["binding"]?["identity"]); // WorkerObservations.CachedStatus wire format.
        var status = await services.Status(CancellationToken.None);
        var canonical = status["binding"]!["identity"]!;
        Assert.True(JsonNode.DeepEquals(raw["binding"], canonical));
        var panel = services.OperatorSnapshot();
        Assert.Equal((string?)canonical["projectPath"], (string?)panel["binding"]?["projectFile"]);
        Assert.Equal((int?)canonical["processId"], (int?)panel["binding"]?["processId"]);
        Assert.True(JsonNode.DeepEquals(status["sessionState"], panel["sessionState"]));

        string root = Path
            .Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory), "bin-build", "des1-planning-" + Guid.NewGuid().ToString("N"));
        var planner = new PlanningFixture(release);
        planner.Machine.Target.Project.ProjectIdentity = (string)canonical["projectPath"]!;
        var session = new GenerationSession(() => root, (name, _, _) => Host.V4Result(name, name switch {
            "GetSessionState" => new JsonObject { ["sessionState"] = status["sessionState"]!.DeepClone() },
            "GetOpennessWorkerStatus" => new JsonObject { ["worker"] = services.Snapshot() },
            "GetProjectTree" => new JsonObject { ["devices"] = new JsonArray() },
            "GetSoftwareTree" => new JsonObject { ["paths"] = new JsonArray() },
            _ => new JsonObject { ["items"] = new JsonArray() } }), descriptor: _ => null);
        worker.Unsettled.Record("unknown-fixture", "SaveProject", "digest", DateTimeOffset.UtcNow);
        try
        {
            int calls = 0;
            var tool = Host.WrapTools(new McpServerTool[] { new HostOnlyTool(_ => {
                calls++;
                return ValueTask.FromResult(session.Plan(planner.Package(), GenerationDocuments.Canonical(planner.Machine)));
            }, "PlanProjectGeneration", TiaMcp.FoundationHost.HostConfiguration.Current.Catalog!.All["PlanProjectGeneration"].Tool
                .InputSchema) }).Single();
            var plan = await tool
                .InvokeAsync(new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                        Name = "PlanProjectGeneration", Arguments = new Dictionary<string, JsonElement> {
                    ["packageId"] = JsonSerializer.SerializeToElement("fixture.planning"), ["version"] = JsonSerializer.SerializeToElement("1.0.0"),
                    ["machine"] = JsonSerializer.SerializeToElement(JsonNode.Parse(GenerationDocuments.Canonical(planner.Machine))) } }));
            Assert.True((bool?)plan.Structured()?["ok"], plan.Structured()?.ToJsonString());
            Assert.Equal(1, calls);
            Assert.Equal((string?)canonical["projectPath"], (string?)plan.Structured()?["data"]?["expectedProject"]);
        }
        finally
        {
            Assert.StartsWith(Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory), "bin-build") + Path.DirectorySeparatorChar,
                Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        Assert.Single(services.Snapshot()["sessionState"]!["unsettled"]!.AsArray());
        Assert.Single(services.OperatorSnapshot()["sessionState"]!["unsettled"]!.AsArray());
    }

    [Theory] [InlineData("20")] [InlineData("21")]
    public async Task Runtime_query_and_workbench_origin_share_the_same_session_switches(string release)
    {
        using var worker = new CachedWorker();
        var query = new FoundationTool(FoundationTools.Definitions.Single(d => d.Name == "GetSessionState"), worker);
        var request =
            new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                Name = "GetSessionState", Arguments = new Dictionary<string, JsonElement>() });
        var result = await query.InvokeV4Async(request, release, "state", CancellationToken.None);
        var body = result.Structured()!;
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.True(JsonNode.DeepEquals(body["data"]?["sessionState"], WorkbenchControlSession.For(worker).State(release)));
        Assert.False(body["data"]!["sessionState"]!["switches"]!.AsObject().ContainsKey("nativeCrossReferences"));
        Assert.True((bool?)body["data"]?["sessionState"]?["switches"]?["approval"]?["readOnly"]);
        Assert.Equal(body.ToJsonString(), ((TextContentBlock)result.Content[0]).Text);
    }

    // An AI client read approval.readOnly=true as "this session is read-only" and refused every write (#32).
    [Theory, MemberData(nameof(B3HostPortsTests.Releases), MemberType = typeof(B3HostPortsTests))]
    public async Task Description_and_usage_say_that_the_read_only_flag_is_about_the_approval_switch(string release)
    {
        string description = FoundationTools.Definitions.Single(d => d.Name == "GetSessionState").Description;
        Assert.Contains("switches.approval.readOnly=true means only that no tool can change the approval switch", description);
        Assert.Contains("it says nothing about whether the session or project can be written", description);
        using var fixture = new DiscoveryFixture(release);
        var usage = await fixture.Call("GetToolUsage", new { toolName = "GetSessionState" });
        string? result = (string?)usage["data"]?["interpretation"]?["result"];
        Assert.Contains("approval.readOnly is always true and describes only that switch", result);
        Assert.Contains("It says nothing about whether the session or project can be written", result);
    }

    [Fact]
    public async Task Approval_switch_follows_only_the_settings_file()
    {
        string path = TiaMcp.Core.Protocol.Settings.ApprovalSettings.SettingsPath;
        byte[]? previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "enabled=false\ntimeoutSeconds=120\n");
            byte[] expected = File.ReadAllBytes(path);
            using var worker = new CachedWorker { IdentityText = "{}" };
            var query = new FoundationTool(FoundationTools.Definitions.Single(d => d.Name == "GetSessionState"), worker);
            foreach (string identity in new[] { "{}", "{\"processId\":123,\"projectPath\":\"C:/fixture.ap21\",\"generation\":3}" })
            {
                worker.IdentityText = identity;
                var request =
                    new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                        Name = "GetSessionState", Arguments = new Dictionary<string, JsonElement>() });
                var result = (await query.InvokeV4Async(request, "21", "state", CancellationToken.None)).Structured()!;
                Assert.False((bool?)result["data"]?["sessionState"]?["switches"]?["approval"]?["enabled"], result.ToJsonString());
                Assert.Equal(expected, File.ReadAllBytes(path));
            }
        }
        finally
        {
            if (previous == null) File.Delete(path);
            else File.WriteAllBytes(path, previous);
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Attaching_an_open_project_preserves_the_approval_switch_and_settings_file(bool enabled)
    {
        using var settings = new SettingsFile($"enabled={enabled.ToString().ToLowerInvariant()}\ntimeoutSeconds=1\n");
        const string project = "C:/fixture.ap21";
        string exe = Path.Combine(AppContext.BaseDirectory, "TiaMcp.FoundationHost.Tests.exe");
        TestPaths.WriteFixtureFile(Path.Combine(AppContext.BaseDirectory, "TiaMcp.Adapter.21.dll"), "offline session fixture");
        using var worker = new WorkerClient("21", exe, AppContext.BaseDirectory, true) { Bundled = false, SharedSession = true };
        await worker.Call("Attach", new() { ["processId"] = 123 }, CancellationToken.None);
        await worker.Call("FixtureNoProject", new(), CancellationToken.None);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker);
        async Task<JsonNode> State()
        {
            var reply = (await fixture.Call("GetSessionState", new { })).Structured()!;
            Assert.True((bool?)reply["ok"], reply.ToJsonString());
            var data = reply["data"]!;
            Assert.Equal(enabled, (bool?)data["sessionState"]?["switches"]?["approval"]?["enabled"]);
            Assert.Equal(settings.Bytes, File.ReadAllBytes(ApprovalSettings.SettingsPath));
            return data;
        }

        Assert.Null((await State())["projectFile"]);
        var attach = (await fixture.Call("AttachOpenProject", new { projectName = "fixture", expectedProjectFile = project })).Structured()!;
        Assert.True((bool?)attach["ok"], attach.ToJsonString());
        Assert.Equal(project, (string?)(await State())["projectFile"]);
    }

    [Fact]
    public async Task Malformed_approval_settings_default_to_enabled_and_a_write_waits_for_a_decision()
    {
        using var settings = new SettingsFile("invalid approval settings\n");
        Assert.True(ApprovalSettings.Load(ApprovalSettings.SettingsPath).Enabled);
        const string name = "CreatePlcTag";
        const string project = "C:/Test.ap19";
        var cards = new List<string>();
        using var worker = new RecordingWorker("19", project);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("19", worker: worker, approvalWait: (pending, loaded, _) => {
            Assert.True(loaded.Enabled);
            cards.Add(pending.Tool);
            return Task.FromResult(new TiaMcp.Shared.ApprovalOutcome(pending, false, "denied"));
        });
        var reply = (await fixture.Call(name, new { plc = "PLC_1", table = "T", name = "Ready", dataType = "Bool",
            address = "%M0.0", dryRun = false, confirm = true, expectedProjectFile = project })).Structured()!;
        Assert.Equal(new[] { name }, cards);
        Assert.Equal("CONFIRMATION_REQUIRED", (string?)reply["error"]?["code"]);
        Assert.Equal("denied", (string?)reply["error"]?["details"]?["reason"]);
        Assert.DoesNotContain(worker.Calls, call => call.NativeWrite);
    }

    private sealed class SettingsFile : IDisposable
    {
        private readonly string path = ApprovalSettings.SettingsPath;
        private readonly byte[]? previous;
        internal byte[] Bytes { get; }

        internal SettingsFile(string contents)
        {
            previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Bytes = System.Text.Encoding.UTF8.GetBytes(contents);
            File.WriteAllBytes(path, Bytes);
        }

        public void Dispose()
        {
            if (previous == null) File.Delete(path);
            else File.WriteAllBytes(path, previous);
        }
    }

    [Theory, MemberData(nameof(VerifiedImportOutcomeTests.Releases), MemberType = typeof(VerifiedImportOutcomeTests))]
    public async Task Unsettled_state_retains_the_cached_binding_and_output_directory(string release)
    {
        using var worker = new CachedWorker();
        var query = new FoundationTool(FoundationTools.Definitions.Single(d => d.Name == "GetSessionState"), worker);
        query.Unsettled.Record("target-id", "MovePlcBlockToGroup", null, DateTimeOffset.UtcNow);
        var request = SharedPipelineTests.Scope.Request("GetSessionState", new());
        var data = (await query.InvokeV4Async(request, release, "query", CancellationToken.None)).Structured()!["data"]!;
        Assert.True((bool?)data["isAttached"]);
        Assert.Equal(123, (int?)data["processId"]);
        Assert.Equal("C:/fixture.ap21", (string?)data["projectFile"]);
        Assert.Equal("cached", (string?)data["identityStatus"]);
        Assert.Equal(TiaMcp.Core.Protocol.Locations.DataLocations.Current.OutputRoot, (string?)data["outputRoot"]);
        Assert.Equal("target-id", (string?)Assert.Single(data["sessionState"]!["unsettled"]!.AsArray())!["requestId"]);
    }

    [Fact]
    public async Task Session_state_keeps_unsettled_evidence_when_the_cached_project_path_is_invalid()
    {
        using var worker = new CachedWorker { IdentityText = """{"processId":123,"projectPath":"bad\u0000path"}""" };
        var inner = new FoundationTool(FoundationTools.Definitions.Single(d => d.Name == "GetSessionState"), worker);
        inner.Unsettled.ProjectChanged("C:/fixture.ap21");
        inner.Unsettled.Record("pending", "SaveProject", null, DateTimeOffset.UtcNow);
        var tool = new FoundationV4Tool(inner, "21");
        var result = await tool.InvokeAsync(SharedPipelineTests.Scope.Request("GetSessionState", new()));
        Assert.True((bool?)result.Structured()?["ok"], result.Structured()?.ToJsonString());
        var unsettled = result.Structured()!["data"]!["sessionState"]!["unsettled"]!.AsArray();
        Assert.Equal("pending", (string?)Assert.Single(unsettled)!["requestId"]);
    }

    private sealed class CachedWorker : IFoundationSessionWorker
    {
        internal string IdentityText { get; set; } = "{\"processId\":123,\"projectPath\":\"C:/fixture.ap21\",\"generation\":3}";
        public string ApprovalIdentity => IdentityText;
        public bool Poisoned => false;
        public bool Bundled => false;
        public bool SharedSession => true;
        public TiaMcp.Logic.ModelContextProtocol.ImportStagingSession? StagingOwner => null;
        public IDisposable? EnterRequest(RequestContext<CallToolRequestParams> request) => null;
        public Task<IDisposable?> AcquireLane(CancellationToken token) => Task.FromResult<IDisposable?>(null);
        public void ActivateLane(IDisposable? lane) { }

        public Task<JsonNode?> Call(string operation, JsonObject args, CancellationToken token) => Task.FromResult<JsonNode?>(new JsonObject {
            ["ReleaseKey"] = "21", ["IsAttached"] = true, ["ProcessId"] = 123, ["ProjectFile"] = "C:/fixture.ap21",
            ["OwnsProject"] = false, ["IsLocalSession"] = false, ["IdentityStatus"] = "unverified-cached-pid", ["RuntimeConnectionStatus"] = "not-probed" });
        public void Dispose() { }
    }
}
