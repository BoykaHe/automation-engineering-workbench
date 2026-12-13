using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.FoundationHost;
using TiaMcp.FoundationHost.Tests;
using Xunit;
using LateCalls = TiaMcp.FoundationHost.LateCalls;
using UnknownSettlement = TiaMcp.FoundationHost.UnknownSettlement;
using UnsettledCalls = TiaMcp.FoundationHost.UnsettledCalls;
using TiaMcp.McpSdk;

public sealed class OnlineTransitionSettlementTests
{
    private const string Connect = "ConnectOnlinePlc";
    private const string Disconnect = "DisconnectOnlinePlc";
    private const string ReadState = "GetOnlineState";
    private const string ExecuteOnline = "plc-online.ExecuteOnline";
    private const string Ip = "192.0.2.3";
    private const string Connecting = "connect-return/Connecting/Connecting";
    private const string Disconnecting = "disconnect-return/Online/Disconnecting";

    private static JsonObject StateReply(string state) => new() { ["Value"] = new JsonObject { ["State"] = state } };

    private static UnsettledCalls Record(string tool, JsonNode? before = null, JsonObject? arguments = null)
    {
        var calls = new UnsettledCalls();
        var result = before == null ? null : new JsonObject { ["data"] = new JsonObject { ["before"] = before } };
        calls.Record("unknown", tool, "digest", DateTimeOffset.UtcNow, arguments ?? new JsonObject { ["softwarePath"] = "PLC" }, result);
        return calls;
    }

    private static async Task CheckState(string tool, JsonNode? before, string state, string? expected)
    {
        var calls = Record(tool, before);
        int reads = 0;
        var settlement = await UnknownSettlement.Run(calls, new LateCalls(), "unknown", (_, _) => {
            reads++;
            return Task.FromResult<JsonNode?>(StateReply(state));
        });
        Assert.Equal(1, reads);
        Assert.Equal(expected, settlement?.Outcome);
        if (expected == null)
        {
            Assert.Single(calls.Snapshot());
            Assert.Empty(calls.SettledJson());
        }
        else
        {
            Assert.Empty(calls.Snapshot());
            Assert.Equal(state, (string?)Assert.Single(calls.SettledJson())!["observedState"]);
        }
    }

    [Theory]
    [InlineData("Online", "applied")]
    [InlineData("Offline", "not-applied")]
    [InlineData("NotReachable", "not-applied")]
    [InlineData("Incompatible", "not-applied")]
    [InlineData("Protected", "not-applied")]
    [InlineData("Connecting", null)]
    [InlineData("Disconnecting", null)]
    [InlineData("Unknown", null)]
    [InlineData("", null)]
    public Task Connect_settles_from_the_observed_online_state(string state, string? expected) => CheckState(Connect, null, state, expected);

    [Theory]
    [InlineData("Online", "Offline", "applied")]
    [InlineData(null, "Offline", "applied")]
    [InlineData("Online", "Online", "not-applied")]
    [InlineData("Protected", "Protected", "not-applied")]
    [InlineData("Offline", "Offline", "applied")]
    [InlineData("Online", "NotReachable", null)]
    [InlineData(null, "Online", null)]
    [InlineData("Online", "Disconnecting", null)]
    public Task Disconnect_settles_from_the_observed_state_and_the_state_before(string? before, string state, string? expected)
        => CheckState(Disconnect, before, state, expected);

    [Theory]
    [InlineData("42", "Offline", "applied")]
    [InlineData("{}", "Offline", "applied")]
    [InlineData("42", "Online", null)]
    public Task Disconnect_with_non_string_before_uses_only_the_observed_state(string beforeJson, string state, string? expected)
        => CheckState(Disconnect, JsonNode.Parse(beforeJson), state, expected);

    [Fact]
    public async Task The_read_is_GetOnlineState_on_the_same_target()
    {
        var arguments = new JsonObject { ["softwarePath"] = "devices/PLC_1/PLC_1", ["ipAddress"] = Ip, ["password"] = "fixture-secret" };
        var calls = Record(Connect, arguments: arguments);
        var reads = new List<(string Operation, JsonObject Input)>();
        await UnknownSettlement.Run(calls, new LateCalls(), "unknown", (operation, input) => {
            reads.Add((operation, input));
            return Task.FromResult<JsonNode?>(StateReply("Online"));
        });
        var read = Assert.Single(reads);
        Assert.Equal(ExecuteOnline, read.Operation);
        Assert.True((bool?)read.Input["dryRun"]);
        var request = read.Input["request"]!;
        Assert.Equal(ReadState, (string?)request["Operation"]);
        Assert.Equal("devices/PLC_1/PLC_1", (string?)request["SoftwarePath"]);
        Assert.True((bool?)request["DryRun"]);
        foreach (string key in new[] { "IpAddress", "Password", "RhTarget", "UserName", "UserType", "PgPcInterface" })
            Assert.Equal("", (string?)request[key]);
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"Failure":{},"Value":{"State":"Online"}}""")]
    [InlineData("""{"OutcomeUnknown":true,"Value":{"State":"Online"}}""")]
    [InlineData("""{"OutcomeUnknown":"false","Value":{"State":"Online"}}""")]
    [InlineData("""{"Value":{}}""")]
    [InlineData("""{"Value":{"State":true}}""")]
    public async Task Malformed_or_failed_reads_leave_the_call_unsettled(string wire)
    {
        var calls = Record(Connect);
        int reads = 0;
        var settled = await UnknownSettlement.Run(calls, new LateCalls(), "unknown", (_, _) => {
            reads++;
            return wire == "throws" ? throw new IOException("Synthetic read failure.") : Task.FromResult(JsonNode.Parse(wire));
        });
        Assert.Equal(1, reads);
        Assert.Null(settled);
        Assert.Single(calls.Snapshot());
        Assert.Empty(calls.SettledJson());
    }

    [Theory, InlineData("primary"), InlineData("backup")]
    public async Task Rh_targets_are_not_captured(string target)
    {
        var arguments = new JsonObject { ["softwarePath"] = "PLC", ["rhTarget"] = target };
        var calls = Record(Connect, arguments: arguments);
        Assert.Null(Assert.Single(calls.Snapshot()).Target);
        int reads = 0;
        Assert.Null(await UnknownSettlement.Run(calls, new LateCalls(), "unknown", (_, _) => {
            reads++;
            throw new InvalidOperationException("Unexpected read.");
        }));
        Assert.Equal(0, reads);
        arguments.Remove("rhTarget");
        Assert.NotNull(UnknownSettlement.Capture(Connect, arguments));
    }

    [Fact]
    public void Targets_keep_no_credentials()
    {
        var args = new JsonObject { ["softwarePath"] = "PLC", ["password"] = "secret-password", ["userName"] = "secret-user",
            ["userType"] = "secret-role", ["ipAddress"] = Ip, ["pgPcInterface"] = "secret-interface", ["trustDeviceCertificate"] = true };
        var target = UnknownSettlement.Capture(Connect, args);
        Assert.NotNull(target);
        string serialized = JsonSerializer.Serialize(target);
        foreach (string key in new[] { "password", "userName", "userType", "ipAddress", "pgPcInterface", "trustDeviceCertificate" })
        {
            Assert.DoesNotContain(key, serialized, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(args[key]!.ToString(), serialized);
        }
    }

    [Theory, InlineData(Connect), InlineData(Disconnect)]
    public async Task A_later_online_call_supersedes_the_unknown_one(string tool)
    {
        var calls = Record(tool);
        calls.ObserveOnlineCall();
        int reads = 0;
        Task<JsonNode?> Read(string operation, JsonObject input)
        {
            reads++;
            return Task.FromResult<JsonNode?>(StateReply("Offline"));
        }
        var late = new LateCalls();
        Assert.Null(await UnknownSettlement.Run(calls, late, "unknown", Read));
        await UnknownSettlement.RunPending(calls, late, Read);
        Assert.Equal(0, reads);
        Assert.Single(calls.Snapshot());
        Assert.Empty(calls.SettledJson());
    }

    [Fact]
    public async Task A_later_call_during_readback_keeps_the_entry_unsettled()
    {
        var calls = Record(Connect);
        var settled = await UnknownSettlement.Run(calls, new LateCalls(), "unknown", (_, _) => {
            calls.ObserveOnlineCall();
            return Task.FromResult<JsonNode?>(StateReply("Online"));
        });
        Assert.Null(settled);
        Assert.Single(calls.Snapshot());
        Assert.Empty(calls.SettledJson());
    }

    [Fact]
    public async Task Settlement_row_reports_the_observed_state_and_time()
    {
        var calls = Record(Connect);
        await UnknownSettlement.Run(calls, new LateCalls(), "unknown", (_, _) => Task.FromResult<JsonNode?>(StateReply("Online")));
        var row = Assert.Single(calls.SettledJson())!;
        string utc = (string)row["utc"]!;
        Assert.False(string.IsNullOrWhiteSpace(utc));
        Assert.Equal("Online", (string?)row["observedState"]);
        Assert.Equal($"Online state of the target read at {utc}: Online. This is the state observed at that time; it does not prove that this call caused it.",
            (string?)row["message"]);
        calls.Record("create", "CreatePlcTagTable", "table-digest", DateTimeOffset.UtcNow, new JsonObject { ["plc"] = "PLC", ["name"] = "Table" });
        await UnknownSettlement.Run(calls, new LateCalls(), "create", (_, _) => Task.FromResult<JsonNode?>(new JsonArray("Table")));
        var table = Assert.Single(calls.SettledJson(), item => (string?)item?["tool"] == "CreatePlcTagTable")!.AsObject();
        Assert.Equal(new[] { "requestId", "tool", "outcome", "utc" }, table.Select(field => field.Key));
    }

    private sealed class Route : IDisposable
    {
        internal readonly List<string> Operations = new();
        private readonly DirectoryImportRegressionTests.Worker worker;
        private readonly VersionControlAdmissionTests.FileToolFixture fixture;
        private readonly IDisposable session;
        private readonly OnlineTargetSettingsScope settings;
        internal UnsettledCalls Calls => UnsettledCalls.For(worker);

        internal Route(string release, string tool, params (string Operation, JsonObject Reply)[] replies)
        {
            var channel = new WorkerReplyFixture();
            worker = new((operation, input) => {
                if (operation == "SaveProject")
                {
                    Operations.Add(operation);
                    return new JsonObject { ["Executed"] = !(bool)input["dryRun"]!, ["ProjectFile"] = DirectoryImportRegressionTests.Worker.Project };
                }
                Assert.Equal(ExecuteOnline, operation);
                string name = (string)input["request"]!["Operation"]!;
                Operations.Add(name);
                return channel.Accept(operation, input, replies.Single(row => row.Operation == name).Reply);
            });
            var raw = FamilyToolContract.Create(worker, release).Concat(FoundationTools.Create(worker, release)).Single(t => t.ProtocolTool.Name == tool);
            var entry = new FoundationV4Tool(raw, release, () => new(false, 5));
            fixture = new(release, worker: worker, replacementTool: entry);
            session = fixture.EnterSession();
            settings = new("target=" + Ip);
        }

        internal async Task<JsonNode> Call(string name, object arguments) => (await fixture.Call(name, arguments)).Structured()!;
        internal Task<JsonNode> GoOnline() => Call(Connect, new { softwarePath = "PLC", ipAddress = Ip });
        internal Task<JsonNode> GoOffline() => Call(Disconnect, new { softwarePath = "PLC" });
        public void Dispose()
        {
            settings.Dispose();
            session.Dispose();
            fixture.Dispose();
            worker.Dispose();
        }
    }

    private static void AssertUnknown(JsonNode body)
    {
        Assert.Equal("OUTCOME_UNKNOWN", (string?)body["error"]?["code"]);
        Assert.Equal("unknown", (string?)body["meta"]?["outcome"]);
    }

    private static void CheckTransition(Route route, JsonNode body, string tool, string state, string? outcome)
    {
        AssertUnknown(body);
        Assert.Equal(new[] { tool, ReadState }, route.Operations);
        var settlement = body["data"]?["settlement"];
        if (outcome == null)
        {
            Assert.Null(settlement);
            Assert.Single(route.Calls.Snapshot());
            Assert.Empty(route.Calls.SettledJson());
        }
        else
        {
            Assert.Equal(outcome, (string?)settlement?["outcome"]);
            Assert.Equal(state, (string?)settlement?["observedState"]);
            Assert.Empty(route.Calls.Snapshot());
            Assert.True(JsonNode.DeepEquals(settlement, Assert.Single(route.Calls.SettledJson())));
        }
    }

    public static IEnumerable<object?[]> ConnectCases() =>
        from release in new[] { "20", "21" }
        from row in new (string Transition, string State, string? Outcome)[] {
            (Connecting, "Online", "applied"), (Connecting, "NotReachable", "not-applied"), (Connecting, "Connecting", null),
            (Connecting, "unreadable", null), (Connecting, "no-provider", null), ("connect-throw/Online", "Incompatible", "not-applied") }
        select new object?[] { release, row.Transition, row.State, row.Outcome };

    [Theory, MemberData(nameof(ConnectCases))]
    public async Task Unknown_connect_settles_through_the_ported_route(string release, string transition, string state, string? outcome)
    {
        using var route = new Route(release, Connect, (Connect, await NativeRefusalEnvelopeTests.Reply(transition)),
            (ReadState, await NativeRefusalEnvelopeTests.Reply("online-state/" + state)));
        CheckTransition(route, await route.GoOnline(), Connect, state, outcome);
    }

    public static IEnumerable<object?[]> DisconnectCases() =>
        from release in new[] { "14sp1", "20", "21" }
        from row in new (string Transition, string State, string? Outcome)[] {
            (Disconnecting, "Offline", "applied"), (Disconnecting, "Online", "not-applied"), (Disconnecting, "Disconnecting", null),
            ("disconnect-throw/Online/unreadable", "Online", "not-applied") }
        select new object?[] { release, row.Transition, row.State, row.Outcome };

    [Theory, MemberData(nameof(DisconnectCases))]
    public async Task Unknown_disconnect_settles_through_the_ported_route(string release, string transition, string state, string? outcome)
    {
        using var route = new Route(release, Disconnect, (Disconnect, await NativeRefusalEnvelopeTests.Reply(transition)),
            (ReadState, await NativeRefusalEnvelopeTests.Reply("online-state/" + state)));
        var body = await route.GoOffline();
        Assert.Equal("Online", (string?)body["data"]?["before"]);
        CheckTransition(route, body, Disconnect, state, outcome);
    }

    [Fact]
    public async Task Rh_unknown_connect_makes_no_read()
    {
        using var route = new Route("20", Connect, (Connect, await NativeRefusalEnvelopeTests.Reply("rh-primary-refused")));
        var body = await route.Call(Connect, new { softwarePath = "PLC", ipAddress = Ip, rhTarget = "primary" });
        AssertUnknown(body);
        Assert.Null(body["data"]?["settlement"]);
        Assert.Null(Assert.Single(route.Calls.Snapshot()).Target);
        Assert.Equal(new[] { Connect }, route.Operations);
        Assert.NotNull(UnknownSettlement.Capture(Connect, new JsonObject { ["softwarePath"] = "PLC" }));
    }

    [Theory, InlineData("Online", "applied"), InlineData("Offline", "not-applied")]
    public async Task Not_applied_connect_releases_the_identical_call_guard(string state, string outcome)
    {
        using var route = new Route("20", Connect, (Connect, await NativeRefusalEnvelopeTests.Reply(Connecting)),
            (ReadState, await NativeRefusalEnvelopeTests.Reply("online-state/" + state)));
        var first = await route.GoOnline();
        CheckTransition(route, first, Connect, state, outcome);
        if (outcome == "applied")
        {
            var refused = await route.GoOnline();
            Assert.Equal("same-call-unsettled", (string?)refused["error"]?["details"]?["condition"]);
            Assert.Equal(new[] { Connect, ReadState }, route.Operations);
            var recovered = await route.Call("GetCallResult", new { requestId = (string)first["meta"]!["requestId"]! });
            AssertUnknown(recovered);
            Assert.True(JsonNode.DeepEquals(first["data"]!["settlement"], recovered["data"]!["settlement"]));
        }
        var next = await route.GoOnline();
        AssertUnknown(next);
        Assert.Equal(outcome, (string?)next["data"]?["settlement"]?["outcome"]);
        Assert.Equal(new[] { Connect, ReadState, Connect, ReadState }, route.Operations);
    }

    [Fact]
    public async Task Save_stops_warning_after_an_online_settlement()
    {
        using var route = new Route("20", "SaveProject", (Connect, await NativeRefusalEnvelopeTests.Reply(Connecting)),
            (ReadState, await NativeRefusalEnvelopeTests.Reply("online-state/Online")));
        AssertUnknown(await route.GoOnline());
        var save = await route.Call("SaveProject", new { dryRun = true });
        Assert.True((bool?)save["ok"], save.ToJsonString());
        Assert.DoesNotContain(save["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "UNSETTLED_CALLS");
        Assert.Equal(new[] { Connect, ReadState, "SaveProject" }, route.Operations);
        var applied = await route.Call("SaveProject", new { dryRun = false, confirm = true,
            expectedProjectFile = DirectoryImportRegressionTests.Worker.Project });
        Assert.True((bool?)applied["ok"], applied.ToJsonString());
        Assert.Equal("completed", (string?)applied["meta"]?["execution"]);
        Assert.DoesNotContain(applied["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "UNSETTLED_CALLS");
        Assert.Equal(new[] { Connect, ReadState, "SaveProject", "SaveProject" }, route.Operations);
    }

    [Theory, MemberData(nameof(NoLockTests.Releases), MemberType = typeof(NoLockTests))]
    public async Task GetToolUsage_describes_the_online_read_for_both_transitions(string release)
    {
        using var route = new Route(release, Disconnect);
        foreach (string tool in new[] { Connect, Disconnect })
        {
            var usage = await route.Call("GetToolUsage", new { toolName = tool });
            if (release == "14sp1" && tool == Connect)
            {
                Assert.Contains("not registered on TIA", (string?)usage["error"]?["message"]);
                Assert.Equal("not-started", (string?)usage["meta"]?["execution"]);
                continue;
            }
            Assert.True((bool?)usage["ok"], usage.ToJsonString());
            string? note = (string?)usage["data"]?["example"]?["note"];
            Assert.Contains("GetOnlineState for the same softwarePath", note);
            Assert.Contains("never repeats GoOnline or GoOffline", note);
            Assert.Equal(tool == Connect, note!.Contains("rhTarget", StringComparison.Ordinal));
        }
        Assert.Empty(route.Operations);
    }

    [Theory, InlineData(false, false), InlineData(true, false), InlineData(true, true)]
    public async Task A_refused_later_call_does_not_supersede(bool started, bool forwarded)
    {
        using var route = new Route("20", Connect, (Connect, await NativeRefusalEnvelopeTests.Reply(Connecting)),
            (ReadState, await NativeRefusalEnvelopeTests.Reply("online-state/unreadable")),
            (Disconnect, await NativeRefusalEnvelopeTests.Reply("disconnect-return/Online/Offline")));
        var unknown = await route.GoOnline();
        AssertUnknown(unknown);
        Assert.Null(unknown["data"]?["settlement"]);
        var later = started ? forwarded ? await route.Call("CallTool", new { name = Disconnect, arguments = new { softwarePath = "PLC" } })
            : await route.GoOffline() : await route.Call(Connect, new { softwarePath = "PLC", ipAddress = "192.0.2.4" });
        Assert.Equal(started ? "completed" : "not-started", (string?)later["meta"]?["execution"]);
        Assert.Equal(started ? new[] { Connect, ReadState, Disconnect } : new[] { Connect, ReadState }, route.Operations);
        var wire = await NativeRefusalEnvelopeTests.Reply("online-state/Online");
        var reads = new List<string>();
        await UnknownSettlement.RunPending(route.Calls, new LateCalls(), (operation, _) => {
            reads.Add(operation);
            return Task.FromResult<JsonNode?>(wire);
        });
        if (started)
        {
            Assert.Empty(reads);
            Assert.Single(route.Calls.Snapshot());
        }
        else
        {
            Assert.Equal(new[] { ExecuteOnline }, reads);
            Assert.Empty(route.Calls.Snapshot());
            Assert.Equal("applied", (string?)Assert.Single(route.Calls.SettledJson())!["outcome"]);
        }
    }
}
