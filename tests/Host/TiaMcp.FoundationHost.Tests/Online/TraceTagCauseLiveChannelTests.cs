using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.FoundationHost;
using TiaMcp.PlcWorker;
using TiaMcp.WorkerChannel;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using Services = TiaMcp.ToolPipeline.Siemens.Services;
using TiaMcp.Logic.Runtime;
using TiaMcp.OnlineChannels.Runtime;
using TiaMcp.McpSdk;

public sealed class TraceTagCauseLiveChannelTests
{
    private const string Tool = "TraceTagCauseLive";
    private const string Instance = "MCP_SIM";

    private static readonly string[] Conditions = { "DB_Interlocks.DoorClosed", "Start", "DB_Arr.Values[2]", "#localFlag" };
    private static readonly string[] Symbols = { "\"DB_Interlocks\".DoorClosed", "\"Start\"", "\"DB_Arr\".Values[2]" };
    private const string Target = "S7-PLCSIM Advanced virtual controller (no physical PLC)";
    private const string LocalHint = "FB/FC local (#) operands have no global symbol; PLCSIM Advanced reads global symbols only "
        + "— read the instance DB member instead";

    private sealed class TraceFixture
    {
        internal readonly Services.PlcOrganisationPortService Service;
        internal readonly List<string> Operations = new();
        internal readonly List<string[]> Reads = new();
        internal Func<string[], Host.ResponseJsonReport> Reply = names => Items(names.Select(name =>
            new JsonObject { ["name"] = name, ["type"] = "Bool", ["value"] = true }).ToArray());
        internal TraceFixture(params string[] operands)
        {
            Service = new Services.PlcOrganisationPortService((operation, args) => {
                Assert.Equal("plc-watch.ExecutePlcOrganisation", operation);
                var request = args["request"]!;
                string op = (string)request["Operation"]!;
                Operations.Add(op);
                if (op == "TraceTagCause")
                    return new JsonObject { ["Report"] = new JsonObject {
                        ["Ok"] = true, ["Message"] = "Traced.", ["Data"] = new JsonObject { ["gatingConditions"] = JsonSerializer.SerializeToNode(operands) }
                    } };
                Assert.Equal(Tool, op);
                Assert.Equal("tagMap", (string?)request["Action"]);
                return new JsonObject { ["TagAddresses"] = new JsonObject {
                    ["start"] = new JsonObject { ["Name"] = "Start", ["Address"] = "%M0.0", ["DataType"] = "Bool" }
                } };
            }, () => true, () => "fixture");
            Service.LiveRead = (_, _, _, _, _) => throw new InvalidOperationException("Unexpected S7 read.");
            Service.SimulatorRead = (instance, json) => {
                Assert.Equal(Instance, instance);
                var names = JsonSerializer.Deserialize<string[]>(json)!;
                Reads.Add(names);
                return Reply(names);
            };
        }

        internal Host.ResponseJsonReport Trace() => Service.TraceTagCauseLive("PLC_1", "Ready", "", channel: "plcsimAdvanced", instanceName: Instance);
    }

    private static Host.ResponseJsonReport Items(params JsonObject[] items) =>
        new() { Ok = true, Data = new JsonObject { ["items"] = new JsonArray(items) } };

    [Fact]
    public void S7_channel_is_byte_identical_with_and_without_the_channel_argument()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var fixture = new TraceFixture(Conditions);
        int reads = 0;
        fixture.Service.LiveRead = (ip, rack, slot, specs, guard) => {
            reads++;
            Assert.Equal(("192.0.2.10", 0, 1), (ip, rack, slot));
            Assert.Null(guard);
            Assert.Equal("M0.0", Assert.Single(specs));
            return new S7ReadResult { Ok = true, ElapsedMs = 7, Items = { new S7ReadItem { Spec = "M0.0", Type = "BOOL", Value = true } } };
        };
        var tool = new Host.PlcCausalTraceTools(fixture.Service);
        var first = tool.TraceTagCauseLiveV4("PLC_1", "Ready", "192.0.2.10").Structured()!;
        var second = tool.TraceTagCauseLiveV4("PLC_1", "Ready", "192.0.2.10", channel: "s7").Structured()!;
        // Each envelope has its own timestamp and request ID. Compare all other fields, including their serialization order.
        foreach (var body in new[] { first, second })
        {
            var meta = body["meta"]!;
            Assert.True(DateTimeOffset.TryParse((string?)meta["timestamp"], out _));
            Assert.True(Guid.TryParse((string?)meta["requestId"], out _));
        }
        second["meta"]!["timestamp"] = first["meta"]!["timestamp"]!.DeepClone();
        second["meta"]!["requestId"] = first["meta"]!["requestId"]!.DeepClone();
        Assert.Equal(first.ToJsonString(), second.ToJsonString());
        var legacy = first["data"]!;
        var explicitS7 = second["data"]!;
        Assert.Equal(legacy.ToJsonString(), explicitS7.ToJsonString());
        Assert.Equal("S7 / ISO-on-TCP (read-only)", (string?)legacy["liveChannel"]);
        Assert.Equal("""{"readOnly":true,"writesValues":false,"usesForce":false,"changesCpuMode":false}""", legacy["safety"]!.ToJsonString());
        var rows = legacy["liveGatingConditions"]!.AsArray();
        Assert.Equal(new[] { Conditions[0], Conditions[2], Conditions[3], "Start" }, rows.Select(r => (string?)r!["operand"]));
        Assert.All(rows.Take(3), row => {
            Assert.False((bool?)row!["resolved"]);
            Assert.Equal("no absolute PLC-tag address (DB member / optimized / symbolic) — read via OPC UA symbolic or a watch table", (string?)row["hint"]);
        });
        Assert.Equal("""{"operand":"Start","resolved":true,"address":"M0.0","type":"BOOL","value":true}""", rows[3]!.ToJsonString());
        Assert.Equal(7, (long?)legacy["liveElapsedMs"]);
        Assert.Equal("Traced. Live-read 1/4 gating condition(s) over S7 (3 unresolved).", (string?)legacy["summary"]);
        Assert.Equal(new[] { "TraceTagCause", Tool, "TraceTagCause", Tool }, fixture.Operations);
        Assert.Equal(2, reads);
        Assert.Empty(fixture.Reads);
    }

    [Fact]
    public void Plcsim_channel_reads_gating_symbols_by_name()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var fixture = new TraceFixture(Conditions);
        var body = new Host.PlcCausalTraceTools(fixture.Service)
            .TraceTagCauseLiveV4("PLC_1", "Ready", channel: "plcsimAdvanced", instanceName: Instance).Structured()!;
        Assert.True((bool?)body["ok"]);
        var data = body["data"]!;
        Assert.Equal(Symbols, Assert.Single(fixture.Reads));
        Assert.Equal("TraceTagCause", Assert.Single(fixture.Operations));
        Assert.Equal("S7-PLCSIM Advanced instance 'MCP_SIM' (symbolic, read-only)", (string?)data["liveChannel"]);
        var safety = data["safety"]!;
        Assert.Equal(5, safety.AsObject().Count);
        Assert.Equal(Target, (string?)safety["target"]);
        Assert.True((bool?)safety["readOnly"]);
        foreach (var key in new[] { "writesValues", "usesForce", "changesCpuMode" }) Assert.False((bool?)safety[key]);
        Assert.Null(data["liveIdentity"]);
        Assert.True((long?)data["liveElapsedMs"] >= 0);
        var rows = data["liveGatingConditions"]!.AsArray();
        Assert.Equal(Conditions, rows.Select(r => (string?)r!["operand"]));
        for (int i = 0; i < Symbols.Length; i++)
        {
            var row = rows[i]!;
            Assert.True((bool?)row["resolved"]);
            Assert.Equal(Symbols[i], (string?)row["address"]);
            Assert.Equal("Bool", (string?)row["type"]);
            Assert.True((bool?)row["value"]);
        }
        Assert.False((bool?)rows[3]!["resolved"]);
        Assert.Equal(LocalHint, (string?)rows[3]!["hint"]);
        Assert.Equal("Traced. Live-read 3/4 gating condition(s) from PLCSIM Advanced instance 'MCP_SIM' (1 unresolved).", (string?)data["summary"]);
    }

    [Fact]
    public void Default_simulator_reader_uses_the_trace_worker_and_read_operation()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var operations = new List<string>();
        var service = new Services.PlcOrganisationPortService((operation, args) => {
            operations.Add(operation);
            var request = args["request"]!;
            if (operation == "plc-watch.ExecutePlcOrganisation")
            {
                Assert.Equal("TraceTagCause", (string?)request["Operation"]);
                return new JsonObject { ["Report"] = new JsonObject { ["Ok"] = true,
                    ["Data"] = new JsonObject { ["gatingConditions"] = new JsonArray("Start") } } };
            }
            Assert.Equal("runtime-channels.ExecutePlcSimAdvanced", operation);
            Assert.Equal("ReadPlcSimAdvancedTags", (string?)request["operation"]);
            Assert.Equal(Instance, (string?)request["arguments"]?["instanceName"]);
            Assert.Equal("\"Start\"", Assert.Single(JsonSerializer.Deserialize<string[]>((string)request["arguments"]!["namesJson"]!)!));
            Assert.True((bool?)args["dryRun"]);
            Assert.False(request["arguments"]!.AsObject().ContainsKey("dryRun"));
            return JsonSerializer.SerializeToNode(Items(new JsonObject { ["name"] = "\"Start\"", ["type"] = "Bool", ["value"] = false }));
        }, () => true, () => "fixture");
        service.LiveRead = (_, _, _, _, _) => throw new InvalidOperationException("Unexpected S7 read.");
        var report = service.TraceTagCauseLive("PLC_1", "Ready", channel: "plcsimAdvanced", instanceName: Instance);
        Assert.Equal(new[] { "plc-watch.ExecutePlcOrganisation", "runtime-channels.ExecutePlcSimAdvanced" }, operations);
        Assert.False((bool?)report.Data!["liveGatingConditions"]![0]!["value"]);
    }

    [Fact]
    public void Plcsim_per_tag_errors_and_non_primitive_values_stay_on_their_rows()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var fixture = new TraceFixture("A", "B", "A");
        fixture.Reply = names => Items(new JsonObject { ["name"] = names[0], ["error"] = "Unknown symbol" },
            new JsonObject { ["name"] = names[1], ["type"] = "Struct", ["value"] = null,
                ["note"] = "non-primitive (struct/array): read elements individually" });
        var rows = fixture.Trace().Data!["liveGatingConditions"]!.AsArray();
        Assert.Equal(new[] { "\"A\"", "\"B\"" }, Assert.Single(fixture.Reads));
        Assert.Equal(3, rows.Count);
        Assert.True((bool?)rows[0]!["resolved"]);
        Assert.Equal("Unknown symbol", (string?)rows[0]!["error"]);
        Assert.False(rows[0]!.AsObject().ContainsKey("value"));
        Assert.Equal("Struct", (string?)rows[1]!["type"]);
        Assert.Equal("non-primitive (struct/array): read elements individually", (string?)rows[1]!["note"]);
        Assert.False(rows[1]!.AsObject().ContainsKey("value"));
        Assert.Equal(rows[0]!.ToJsonString(), rows[2]!.ToJsonString());
    }

    [Fact]
    public void Plcsim_instance_failure_sets_liveReadError_and_keeps_operands_unresolved()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var fixture = new TraceFixture(Conditions);
        fixture.Reply = _ => new Host.ResponseJsonReport { Ok = false, Message = "Instance NOT_FOUND in the local runtime." };
        var report = fixture.Trace();
        Assert.True(report.Ok);
        Assert.Equal("Instance NOT_FOUND in the local runtime.", (string?)report.Data!["liveReadError"]);
        var rows = report.Data["liveGatingConditions"]!.AsArray();
        Assert.Equal(Conditions, rows.Select(r => (string?)r!["operand"]));
        Assert.All(rows, r => Assert.False((bool?)r!["resolved"]));
        Assert.All(rows.Take(3), r => Assert.Equal("PLCSIM Advanced read failed; see liveReadError", (string?)r!["hint"]));
        Assert.Equal(LocalHint, (string?)rows[3]!["hint"]);
        Assert.Contains("0/4 gating condition(s)", report.Message);
        var body = Host.RuntimeToolContract.Map(Tool, report, true, true).Structured()!;
        Assert.Equal("partial", (string?)body["meta"]?["completeness"]);
    }

    [Fact]
    public void A_failed_instance_read_marks_the_whole_observation_unresolved_and_stops_batching()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        string[] operands = Enumerable.Range(0, 1001).Select(i => "Tag" + i).ToArray();
        var fixture = new TraceFixture(operands);
        var success = fixture.Reply;
        fixture.Reply = names => fixture.Reads.Count == 1 ? success(names)
            : new Host.ResponseJsonReport { Ok = false, Message = "Instance powered off." };
        var report = fixture.Trace();
        Assert.Equal(new[] { 500, 500 }, fixture.Reads.Select(batch => batch.Length));
        Assert.Equal("Instance powered off.", (string?)report.Data!["liveReadError"]);
        var rows = report.Data["liveGatingConditions"]!.AsArray();
        Assert.Equal(operands, rows.Select(row => (string?)row!["operand"]));
        Assert.All(rows, row => {
            Assert.False((bool?)row!["resolved"]);
            Assert.Equal("PLCSIM Advanced read failed; see liveReadError", (string?)row["hint"]);
        });
    }

    [Fact]
    public void Plcsim_reads_more_than_500_names_in_chunks()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        string[] operands = Enumerable.Range(0, 501).Select(i => "Tag" + i).ToArray();
        var fixture = new TraceFixture(operands);
        var rows = fixture.Trace().Data!["liveGatingConditions"]!.AsArray();
        Assert.Equal(new[] { 500, 1 }, fixture.Reads.Select(batch => batch.Length));
        Assert.Equal(operands.Select(s => "\"" + s + "\""), fixture.Reads.SelectMany(batch => batch));
        Assert.Equal(operands, rows.Select(row => (string?)row!["operand"]));
        Assert.All(rows, row => Assert.True((bool?)row!["resolved"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_throwing_second_batch_keeps_the_offline_trace(bool timeout)
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var operands = Enumerable.Range(0, 1001).Select(i => "Tag" + i).ToArray();
        var fixture = new TraceFixture(operands);
        var success = fixture.Reply;
        Exception failure = timeout ? new TimeoutException("Simulator read timed out.")
            : new WorkerOperationException("Simulator read failed.", -32603, "read-failed");
        fixture.Reply = names => fixture.Reads.Count == 1 ? success(names) : throw failure;
        var result = new Host.PlcCausalTraceTools(fixture.Service).TraceTagCauseLiveV4("PLC_1", "Ready", channel: "plcsimAdvanced", instanceName: Instance);
        var body = result.Structured()!;
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Null(body["error"]);
        Assert.Equal("partial", (string?)body["meta"]?["completeness"]);
        var data = body["data"]!;
        Assert.Equal(failure.Message, (string?)data["liveReadError"]);
        Assert.Equal(operands, data["gatingConditions"]!.Deserialize<string[]>());
        var rows = data["liveGatingConditions"]!.AsArray();
        Assert.Equal(operands, rows.Select(row => (string?)row!["operand"]));
        Assert.All(rows, row => Assert.False((bool?)row!["resolved"]));
        Assert.Equal(new[] { 500, 500 }, fixture.Reads.Select(batch => batch.Length));
    }

    [Theory]
    [InlineData("ReadPlcSimAdvancedTags", false)]
    [InlineData("ReadPlcSimAdvancedInstances", false)]
    [InlineData("WritePlcSimAdvancedTags", true)]
    [InlineData("ManagePlcSimAdvancedInstance", true)]
    [InlineData("RunPlcSimAdvancedTestScenario", true)]
    [InlineData("Unknown", true)]
    public void Simulator_worker_loss_only_marks_mutations_uncertain(string operation, bool write)
    {
        const string module = "runtime-channels.ExecutePlcSimAdvanced";
        var args = new JsonObject { ["request"] = new JsonObject { ["operation"] = operation, ["arguments"] = new JsonObject() } };
        using var worker = new TimedOutWorker();
        var dispatch = new FamilyToolContract.WorkerDispatch(worker, CancellationToken.None);
        using var journal = TiaMcpServer.ModelContextProtocol.InvocationJournal.BeginNativeCallScope();
        Assert.Throws<TimeoutException>(() => dispatch.Call(module, args));
        Assert.Equal(write, journal.NativeCallIssued);

        var state = new WorkerSessionOutcomeState();
        var recovery = new WorkerSessionRecovery(state, () => false, () => { }, () => { }, () => { }, () => { });
        var request = new ChannelRequest(1, "adapter." + module, args.ToJsonString(), (_, _) => { });
        var reply = recovery.Dispatch(request, _ => {
            recovery.ObserveProcessExit();
            return ChannelResponse.Success("{}");
        });
        Assert.Equal(write ? ChannelOutcome.Unknown : ChannelOutcome.ReadFailed, recovery.Synchronize(request, reply).Failure?.Outcome);
        Assert.Equal(write, state.Uncertain);
        var unanswered = recovery.Dispatch(request, _ => ChannelResponse.Error(new ChannelFailureException("Lost reply.", -32603, ChannelOutcome.Unknown)));
        Assert.Equal(write ? ChannelOutcome.Unknown : ChannelOutcome.ReadFailed, recovery.Synchronize(request, unanswered).Failure?.Outcome);
        Assert.Equal(write, state.Uncertain);
    }

    private sealed class TimedOutWorker : IFoundationWorker
    {
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token) => throw new TimeoutException();
        public void Dispose() { }
    }

    [Theory]
    [InlineData(Tool, true)]
    [InlineData(Tool, false)]
    [InlineData("GetPlcSimAdvancedTags", true)]
    [InlineData("ListPlcSimAdvancedInstances", false)]
    public async Task A_simulator_read_failure_never_requests_write_settlement(string tool, bool timeout)
    {
        using var worker = new FailedSimulatorWorker(timeout);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker);
        using var session = fixture.EnterSession();
        var args = new JsonObject();
        if (tool != "ListPlcSimAdvancedInstances") args["instanceName"] = Instance;
        if (tool == Tool)
        {
            args["softwarePath"] = "PLC_1";
            args["tag"] = "Ready";
            args["channel"] = "plcsimAdvanced";
        }
        var body = (await fixture.Call(tool, args)).Structured()!;
        if (tool == Tool)
        {
            Assert.True((bool?)body["ok"], body.ToJsonString());
            Assert.Equal("Simulator read failed.", (string?)body["data"]?["liveReadError"]);
            Assert.Equal("partial", (string?)body["meta"]?["completeness"]);
        }
        else Assert.Equal("read-failed", (string?)body["meta"]?["outcome"]);
        Assert.Equal(tool == Tool ? new[] { "ReadState", "plc-watch.ExecutePlcOrganisation", "runtime-channels.ExecutePlcSimAdvanced" }
            : new[] { "runtime-channels.ExecutePlcSimAdvanced" }, worker.Calls);
    }

    private sealed class FailedSimulatorWorker(bool timeout) : IFoundationWorker
    {
        internal List<string> Calls { get; } = new();
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            Calls.Add(operation);
            if (operation == "ReadState") return Task.FromResult<JsonNode?>(new JsonObject { ["ProjectFile"] = "C:/fixture/P.ap21", ["IsAttached"] = true });
            if (operation == "plc-watch.ExecutePlcOrganisation") return Task.FromResult<JsonNode?>(new JsonObject {
                ["Report"] = new JsonObject { ["Ok"] = true, ["Data"] = new JsonObject { ["gatingConditions"] = new JsonArray("Start") } } });
            Assert.Equal("runtime-channels.ExecutePlcSimAdvanced", operation);
            Exception failure = timeout ? new ChannelFaultException("Simulator read failed.", true, new TimeoutException())
                : new WorkerOperationException("Simulator read failed.", -32603, "read-failed");
            failure.Data["foundationRequestSent"] = true;
            if (timeout) failure.Data["workerOutcomeUnknown"] = true;
            else if (Calls.Contains("plc-watch.ExecutePlcOrganisation")) failure.Data["workerPortalLost"] = "tia-process-exited";
            throw failure;
        }
        public void Dispose() { }
    }

    [Fact]
    public void Missing_or_mismatched_items_do_not_supply_another_operands_value()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var fixture = new TraceFixture("A", "B");
        fixture.Reply = names => Items(new JsonObject { ["name"] = names[1], ["type"] = "Int32", ["value"] = 12 });
        var rows = fixture.Trace().Data!["liveGatingConditions"]!.AsArray();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => {
            Assert.False((bool?)r!["resolved"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)r["hint"]));
            Assert.False(r.AsObject().ContainsKey("value"));
        });
    }

    [Theory]
    [InlineData("Start", "\"Start\"")]
    [InlineData("DB_A.B.C", "\"DB_A\".B.C")]
    [InlineData("DB_A.Arr[3].X", "\"DB_A\".Arr[3].X")]
    [InlineData("DB_A.My Member", "\"DB_A\".\"My Member\"")]
    [InlineData("A[1].My Member[2]", "\"A\"[1].\"My Member\"[2]")]
    [InlineData("#x", null)]
    [InlineData("%I0.0", null)]
    [InlineData("", null)]
    public void Symbol_name_mapping(string operand, string? expected)
    {
        Assert.Equal(expected, PlcSimAdvancedLogic.SymbolName(operand, out string? reason));
        if (expected == null) Assert.False(string.IsNullOrWhiteSpace(reason));
        else Assert.Null(reason);
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Plcsim_channel_is_not_refused_by_the_online_target_list(string release)
    {
        using var settings = new OnlineTargetSettingsScope("target=192.168.1.10");
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        var input = new { softwarePath = "PLC_1", tag = "Start", channel = "plcsimAdvanced", instanceName = Instance };
        var error = Host.McpServer.ToolInvoker.Bind(Tool, new ToolArguments(JsonSerializer.SerializeToElement(input)), out var call);
        Assert.Null(error);
        Assert.NotNull(call);
        var body = (await fixture.Call(Tool, input)).Structured()!;
        Assert.DoesNotContain("online-target-", body.ToJsonString());
        Assert.True(fixture.Worker.Calls > 0, body.ToJsonString());
        Assert.Equal("connect-portal", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal(0, channels.Calls);
    }

    public static IEnumerable<object[]> InvalidInputs =>
        from release in new[] { "14sp1", "21" }
        from item in new[] {
            new[] { "s7", "", "", "", "ip" },
            new[] { "plcsimAdvanced", "", "", "", "instanceName" },
            new[] { "plcsimAdvanced", "", "bad/name", "", "instanceName" },
            new[] { "plcsimAdvanced", "192.168.1.10", Instance, "", "ip" },
            new[] { "plcsimAdvanced", "", Instance, "1211C", "expectModuleContains" },
            new[] { "s7", "192.168.1.10", Instance, "", "instanceName" },
            new[] { "opcUa", "192.168.1.10", "", "", "channel" }
        }
        select new object[] { release, item[0], item[1], item[2], item[3], item[4] };

    [Theory, MemberData(nameof(InvalidInputs))]
    public async Task Channel_inputs_are_refused_before_dispatch(string release, string channel, string ip, string instance, string module, string problem)
    {
        using var settings = new OnlineTargetSettingsScope("target=192.168.1.10");
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        using var approval = new RuntimeOnlineTargetAdmissionTests.ApprovalCounter();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        var input = new JsonObject { ["softwarePath"] = "PLC_1", ["tag"] = "Start", ["channel"] = channel };
        if (ip.Length > 0) input["ip"] = ip;
        if (instance.Length > 0) input["instanceName"] = instance;
        if (module.Length > 0) input["expectModuleContains"] = module;
        var body = (await fixture.Call(Tool, input)).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("/" + problem, (string?)body["error"]?["details"]?["parameter"]);
        var error = Host.McpServer.ToolInvoker.Bind(Tool, new ToolArguments(JsonSerializer.SerializeToElement(input)), out var call);
        Assert.Equal("/" + problem, Assert.IsType<InvalidArgumentDetails>(error?.Details).Parameter);
        var details = body["error"]!["details"]!;
        Assert.False(string.IsNullOrWhiteSpace((string?)details["expected"]));
        if (channel == "plcsimAdvanced" && problem is "ip" or "expectModuleContains") Assert.Equal("empty for plcsimAdvanced", (string?)details["expected"]);
        if (channel == "s7" && problem == "instanceName") Assert.Equal("empty for s7", (string?)details["expected"]);
        Assert.Equal((string?)details["expected"], ((InvalidArgumentDetails)error!.Details).Expected);
        var trace = new TraceFixture();
        var wrapper = new Host.PlcCausalTraceTools(trace.Service);
        var direct = wrapper.TraceTagCauseLiveV4("PLC_1", "Start", ip, expectModuleContains: module, channel: channel, instanceName: instance);
        var service = Host.RuntimeToolContract.Run(Tool, true, true,
            () => trace.Service.TraceTagCauseLive("PLC_1", "Start", ip, expectModuleContains: module, channel: channel, instanceName: instance));
        foreach (var result in new[] { direct, service })
        {
            Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()?["error"]?["code"]);
            Assert.True(JsonNode.DeepEquals(details, result.Structured()?["error"]?["details"]), result.Structured()?.ToJsonString());
        }
        Assert.Empty(trace.Operations);
        Assert.Empty(trace.Reads);
        Assert.Null(call);
        Assert.Equal(0, fixture.Worker.Calls);
        Assert.Equal(0, approval.Calls);
        Assert.Equal(0, channels.Calls);
    }
}
