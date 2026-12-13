using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.Core.Protocol.Settings;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using Argument = TiaMcp.FoundationHost.Argument;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

public sealed class PlcSimReadinessTests
{
    [Theory]
    [InlineData("run", "SimulationRuntimeException", -52, "Stop", true, true)]
    [InlineData("run", "SimulationRuntimeException", -52, "Run", true, false)]
    [InlineData("run", "SimulationRuntimeException", -52, null, true, false)]
    [InlineData("run", "SimulationRuntimeException", -52, "Stop", null, false)]
    [InlineData("run", "SimulationRuntimeException", -52, "Stop", false, false)]
    [InlineData("run", "SimulationRuntimeException", -4, null, false, false)]
    [InlineData("run", "SimulationRuntimeException", -53, "Stop", true, false)]
    [InlineData("run", "InvalidOperationException", -52, "Stop", true, false)]
    [InlineData("stop", "SimulationRuntimeException", -52, "Stop", true, false)]
    [InlineData("powerOn", "SimulationRuntimeException", -28, "Off", true, true, "plcsim-invalid-configuration")]
    [InlineData("run", "SimulationRuntimeException", -14, "Off", true, true, "plcsim-instance-not-running")]
    [InlineData("powerOn", "SimulationRuntimeException", -28, "Off", true, false, null, true)]
    [InlineData("powerOn", "SimulationRuntimeException", -28, "Off", true, false, null, false, "Stop")]
    [InlineData("run", "SimulationRuntimeException", -14, "Off", false, false)]
    [InlineData("run", "SimulationRuntimeException", -28, "Off", true, false)]
    [InlineData("powerOn", "SimulationRuntimeException", -14, "Off", true, false)]
    public void Only_native_IsEmpty_on_a_registered_stopped_run_proves_no_change(string action, string type, int code, string? state,
        bool? registered, bool refused, string? expectedCondition = null, bool interfaceRequested = false, string? before = null)
    {
        var stateBefore = new JsonObject { ["operatingState"] = before ?? state };
        var stateAfter = new JsonObject { ["operatingState"] = state };
        string? condition = TiaMcp.Logic.Runtime.PlcSimAdvancedLogic.RefusedUnchanged(action, type, code, stateBefore, stateAfter,
            registered, interfaceRequested);
        Assert.Equal(refused ? expectedCondition ?? "plcsim-no-program-loaded" : null, condition);
    }

    public static IEnumerable<object[]> Cases =>
        from release in new[] { "14sp1", "20", "21" }
        from name in ReleaseToolFamilies.WorkerTools(ReleaseToolFamilies.ForTool("ListPlcSimAdvancedInstances"))
        from latched in new[] { false, true }
        select new object[] { release, name, latched };

    [Theory, MemberData(nameof(Cases))]
    public async Task Simulator_runs_without_a_project_and_despite_a_project_session_latch(string release, string name, bool latched)
    {
        using var engine = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(engine, release);
        using var simulator = new Simulator { Poisoned = latched };
        if (latched) Host.RecordUnsettled("unknown-fixture", "SaveProject", "{}");

        int approvals = 0;
        var tool = Tool(simulator, release, name, (pending, _, _) => {
            approvals++; return Task.FromResult(new ApprovalOutcome(pending, false, null)); });
        var body = (await tool.InvokeAsync(Request(name, Arguments(name)))).Structured()!;
        Assert.True((bool)body["ok"]!, body.ToJsonString());
        Assert.Equal(1, simulator.Executions);
        Assert.Equal(0, simulator.ProjectCalls);
        Assert.Equal(name is "ManagePlcSimAdvancedInstance" or "WritePlcSimAdvancedTags" or "RunPlcSimAdvancedTestScenario" ? 1 : 0, approvals);
        Assert.Equal(0, simulator.UncertainMarks);
        if (latched)
        {
            Assert.True((Host.Worker.Unsettled.Snapshot().Count > 0));
            var project =
                new FoundationV4Tool(new FoundationTool(new Definition("GetProjectInfo", "Project", "Fixture project read.", Array.Empty<Argument>()),
                        simulator),
                    release, readinessForTest: () => new JsonObject { ["ready"] = true });
            var refused = (await project.InvokeAsync(Request("GetProjectInfo", new JsonObject()))).Structured()!;
            Assert.Equal("read-failed", (string?)refused["meta"]?["outcome"]);
            Assert.Equal("NATIVE_OPERATION_FAILED", (string?)refused["error"]?["code"]);
            Assert.Equal(1, simulator.ProjectCalls);
        }
    }

    public static IEnumerable<object[]> Gated => from release in new[] { "14sp1", "20", "21" }
        from name in new[] { "WritePlcSimAdvancedTags", "RunPlcSimAdvancedTestScenario" }
        select new object[] { release, name };

    [Fact]
    public async Task Run_refused_by_empty_stopped_instance_retains_known_no_change()
    {
        const string name = "ManagePlcSimAdvancedInstance";
        using var engine = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(engine, "21");
        using var simulator = new Simulator { RefusalCondition = "plcsim-no-program-loaded" };
        var tool = Tool(simulator, "21", name, (pending, _, _) => Task.FromResult(new ApprovalOutcome(pending, false, null)));
        var args = Arguments(name);
        args["action"] = "run";
        var body = (await tool.InvokeAsync(Request(name, args))).Structured()!;
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("plcsim-no-program-loaded", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal("OwnedFixture", (string?)body["error"]?["details"]?["target"]);
        Assert.Contains("download", (string?)body["error"]?["message"], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.False((bool?)body["data"]?["mayHaveChanged"]);
        Assert.Null(body["data"]?["earlierMutationMayHaveChanged"]);
        Assert.Equal("Stop", (string?)body["data"]?["stateAfter"]?["operatingState"]);
        Assert.True((bool?)body["data"]?["registeredAfter"]);
        Assert.Equal(1, simulator.Executions);
    }

    [Theory, MemberData(nameof(Gated))]
    public async Task Approval_remains_required_even_when_the_project_is_latched(string release, string name)
    {
        using var engine = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(engine, release);
        using var simulator = new Simulator { Poisoned = true };
        int approvals = 0;
        var tool = Tool(simulator, release, name, (pending, _, _) => {
            approvals++; return Task.FromResult(new ApprovalOutcome(pending, false, "denied")); });
        var body = (await tool.InvokeAsync(Request(name, Arguments(name)))).Structured()!;
        Assert.Equal("CONFIRMATION_REQUIRED", (string?)body["error"]?["code"]);
        Assert.Equal(1, approvals);
        Assert.Equal(0, simulator.Executions);
        Assert.Equal(1, simulator.Previews);
        Assert.Equal(0, simulator.ProjectCalls);
    }

    [Theory]
    [InlineData("powerOn", "plcsim-invalid-configuration", "virtual adapter")]
    [InlineData("run", "plcsim-instance-not-running", "power")]
    public async Task Refusal_with_an_unchanged_off_instance_leaves_no_unsettled_call(string action, string condition, string instruction)
    {
        const string name = "ManagePlcSimAdvancedInstance";
        using var engine = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(engine, "21");
        using var simulator = new Simulator { RefusalCondition = condition };
        var tool = Tool(simulator, "21", name, (pending, _, _) => Task.FromResult(new ApprovalOutcome(pending, false, null)));
        var args = Arguments(name);
        args["action"] = action;
        var result = await tool.InvokeAsync(Request(name, args));
        var body = result.Structured()!;
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal(condition, (string?)body["error"]?["details"]?["condition"]);
        Assert.Contains(instruction, (string?)body["error"]?["message"], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.False((bool?)body["data"]?["mayHaveChanged"]);
        Host.ObserveSessionOutcome(name, result, write: true, args.ToJsonString());
        Assert.Empty(Host.Worker.Unsettled.Snapshot());
    }

    [Theory, MemberData(nameof(Gated))]
    public async Task Unknown_simulator_outcome_does_not_latch_the_TIA_project(string release, string name)
    {
        using var engine = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(engine, release);
        using var simulator = new Simulator { Unknown = true };
        var tool = Tool(simulator, release, name, (pending, _, _) => Task.FromResult(new ApprovalOutcome(pending, false, null)));
        var result = await tool.InvokeAsync(Request(name, Arguments(name)));
        Assert.Equal("unknown", (string?)result.Structured()!["meta"]?["outcome"]);
        Assert.Equal(1, simulator.Executions);
        Assert.Equal(0, simulator.UncertainMarks);
        Host.ObserveSessionOutcome(name, result, write: true, Arguments(name).ToJsonString());
        Assert.Single(Host.Worker.Unsettled.Snapshot());
        Assert.False(simulator.Poisoned);
    }

    internal static FoundationV4Tool Tool(Simulator worker, string release, string name,
        Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>> approval)
        => new(FamilyToolContract.Create(worker, release).OfType<FoundationTool>().Single(tool => tool.ProtocolTool.Name == name),
            release, () => new ApprovalSettings(true, 1), approval,
            () => new JsonObject { ["ready"] = false, ["cause"] = "Synthetic no TIA installation." });

    internal static JsonObject Arguments(string name) => name switch {
        "ListPlcSimAdvancedInstances" => new(),
        "GetPlcSimAdvancedTags" => new() { ["instanceName"] = "OwnedFixture" },
        "ManagePlcSimAdvancedInstance" => new() { ["instanceName"] = "OwnedFixture", ["action"] = "stop", ["confirmInstanceChange"] = true, ["dryRun"] = false
        },
        "WritePlcSimAdvancedTags" => new() {
            ["instanceName"] = "OwnedFixture", ["values"] = new JsonArray(new JsonObject { ["name"] = "FixtureInput", ["value"] = true }), ["confirmWrite"] =
                true, ["dryRun"] = false
        },
        _ => new() {
            ["scenario"] = new JsonObject { ["instance"] = "OwnedFixture", ["mode"] = "default", ["steps"] = new JsonArray(new JsonObject { ["waitMs"] = 1 }) },
                ["confirmRun"] = true, ["dryRun"] = false
        }
    };

    [Fact]
    public void Simulator_wire_is_validated_without_a_project_reset_field()
    {
        const string operation = "runtime-channels.ExecutePlcSimAdvanced";
        var reply = new JsonObject { ["Ok"] = false, ["Message"] = "Unknown synthetic write.", ["Data"] = new JsonObject(),
            ["Meta"] = new JsonObject { ["success"] = false, ["outcomeUnknown"] = true } };

        WorkerProtocol.ValidateExchangeResult(operation, new JsonObject(), reply);

        reply["OutcomeUnknown"] = true;
        Assert.Throws<IOException>(() => WorkerProtocol.ValidateExchangeResult(operation, new JsonObject(), reply));
        reply.Remove("OutcomeUnknown"); reply["Ok"] = "malformed";
        Assert.Throws<IOException>(() => WorkerProtocol.ValidateExchangeResult(operation, new JsonObject(), reply));
    }
    private static RequestContext<CallToolRequestParams> Request(string name, JsonObject arguments) =>
        new(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                Name = name, Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments.ToJsonString()) });

    internal sealed class Simulator : IFoundationSessionWorker
    {
        public bool Poisoned { get; set; }
        internal bool Unknown;
        internal string? RefusalCondition;
        internal int Executions, Previews, ProjectCalls, UncertainMarks;
        public string ApprovalIdentity => "{}";
        public bool Bundled => true;
        public bool SharedSession => false;
        public TiaMcp.Logic.ModelContextProtocol.ImportStagingSession? StagingOwner => null;
        public IDisposable? EnterRequest(RequestContext<CallToolRequestParams> request) => null;
        public Task<IDisposable?> AcquireLane(CancellationToken token) => Task.FromResult<IDisposable?>(null);
        public void ActivateLane(IDisposable? lane) { }
        public void MarkUncertain() { UncertainMarks++; Poisoned = true; }
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            if (operation != "runtime-channels.ExecutePlcSimAdvanced") {
                ProjectCalls++; throw new InvalidOperationException("A simulator call must not touch project state."); }
            bool preview = (bool?)arguments["request"]?["arguments"]?["dryRun"] == true;
            if (preview) Previews++; else Executions++;
            if (RefusalCondition != null && !preview)
            {
                var state = new JsonObject { ["name"] = "OwnedFixture", ["operatingState"] = RefusalCondition == "plcsim-no-program-loaded" ? "Stop" : "Off",
                    ["communicationInterface"] = "TCPIP" };
                return Task.FromResult<JsonNode?>(new JsonObject { ["Ok"] = false, ["Message"] = "Simulator refused the operation.",
                    ["Data"] = new JsonObject { ["instance"] = "OwnedFixture", ["action"] = arguments["request"]!["arguments"]!["action"]?.DeepClone(),
                        ["stateBefore"] = state, ["stateAfter"] = state.DeepClone(), ["registeredBefore"] = true, ["registeredAfter"] = true },
                    ["Meta"] = new JsonObject { ["success"] = false, ["mayHaveChanged"] = false, ["status"] = RefusalCondition } });
            }
            bool unknown = Unknown && !preview;
            return Task.FromResult<JsonNode?>(new JsonObject { ["Ok"] = !unknown, ["Message"] = "Synthetic simulator result.",
                ["Data"] = new JsonObject { ["instance"] = "OwnedFixture" },
                ["Meta"] = new JsonObject { ["success"] = !unknown, ["operationSuccess"] = !unknown,
                    ["mayHaveChanged"] = unknown, ["outcomeUnknown"] = unknown, ["dryRun"] = preview } });
        }
        public void Dispose() { }
    }
}
