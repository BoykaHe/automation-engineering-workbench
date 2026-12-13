extern alias adaptertests;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.FoundationHost.Tests;
using TiaMcp.Logic.V4.Inputs;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using Services = TiaMcp.ToolPipeline.Siemens.Services;
using TiaMcp.McpSdk;

public sealed class RefusalEvidenceStampTests
{
    private sealed class Script(string release, JsonObject scenario) : IDisposable
    {
        private readonly WorkerClient worker = FamilyPlainReplyTests.Worker(release);
        internal JsonNode? Reply { get; private set; }
        internal JsonNode? Call(string operation, JsonObject arguments)
        {
            arguments["refusalFixture"] = scenario.DeepClone();
            return Reply = worker.Call(operation, arguments, CancellationToken.None).GetAwaiter().GetResult();
        }
        public void Dispose() => worker.Dispose();
    }

    private static JsonNode? Unexpected(string operation, JsonObject args) => throw new Xunit.Sdk.XunitException("Unexpected dispatch " + operation);
    private static string Project() => @"C:\fixture\P.ap21";
    private static void Outcome(JsonNode body, string code)
    {
        bool unknown = code == "OUTCOME_UNKNOWN";
        Assert.True((string?)body["error"]?["code"] == code, body.ToJsonString());
        Assert.Equal(unknown ? "unknown" : "rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.Equal(unknown ? "unknown" : "not-started", (string?)body["meta"]?["execution"]);
    }
    private static JsonObject Failure(string code, bool changed = false, bool unknown = false) => new() {
        ["reply"] = JsonSerializer.SerializeToNode(new HmiReply { MayHaveChanged = changed, OutcomeUnknown = unknown,
            Failure = new PlcSoftwareFailure { Code = code, Message = "Fixture refusal" } }) };

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Missing_project_stamps_both_step_routes(string release)
    {
        using var scope = Host.HardwareContract.UseRelease(release);
        var engine = new adaptertests::TiaMcp.Adapters.AdapterRoot(release);
        var hardware = engine.HardwareDevice.UpdateHardwareAddress(new HardwareAddressUpdate { DryRun = false }, false);
        var hmi = await NativeRefusalEnvelopeTests.Reply("unbound-step");
        foreach (var wire in new[] { JsonSerializer.SerializeToNode(hardware)!, hmi })
        {
            using var script = new Script(release, new JsonObject { ["reply"] = wire });
            var service = new Host.HardwareAddressingService(script.Call, () => true, Project);
            var response = service.UpdateDeviceAddress("[\"PLC\"]", "[]", "Input", 1, "{}", "{}", "", "", false);
            Outcome(Host.HardwareContract.Map("SetDeviceAddress", response, true, false).Structured()!, "PROJECT_NOT_BOUND");
            Assert.False((bool?)script.Reply!["Meta"]?["mayHaveChanged"]);
        }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public void Classic_hmi_failure_stamps_every_proven_portal_refusal(string release)
    {
        using var scope = Host.HardwareContract.UseRelease(release);
        using var script = new Script(release, Failure("InvalidState"));
        var service = new Services.HmiExchangeService(script.Call, Project);
        var error = Assert.Throws<TiaMcpServer.Siemens.PortalException>(() => service.ImportHmiScreen("HMI", "", "Screen.xml"));
        Outcome(Host.HmiExchangeContract.Run("ImportHmiScreen", true, false, () => throw error).Structured()!, "PROJECT_NOT_BOUND");
        Assert.Equal(true, error.Data["foundationKnownNoMutation"]);
    }

    [Fact]
    public void Classic_hmi_version_refusal_precedes_dispatch()
    {
        using var scope = Host.HardwareContract.UseRelease("14sp1");
        var service = new Services.HmiDescribeService(Unexpected, Project);
        var error = Assert.Throws<NotSupportedException>(() => service.DescribeHmiScreenItem("HMI", "Main", "Button"));
        var body = Host.HmiInspectionContract.Run("DescribeHmiScreenItem", false, false, () => throw error).Structured()!;
        Assert.Equal("read-failed", (string?)body["meta"]?["outcome"]);
        Assert.Equal("NATIVE_OPERATION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal(true, error.Data["foundationKnownNoMutation"]);
    }

    private static JsonNode UnifiedWrite(Services.UnifiedUiModelService service, string property = "Screens") =>
        new Host.UnifiedUiModelTools(service).ManageUnifiedDynamizationV4("HMI", [new PropertyStep(property, "Main")],
            "Visible", "create", "Expression", dryRun: false).Structured()!;

    private static Exception? UnifiedServiceFailure(Services.UnifiedUiModelService service, string property = "Screens") =>
        Record.Exception(() => service.ManageUnifiedDynamization("HMI", JsonSerializer.Serialize(new[] { new { property, name = "Main" } }),
            "Visible", "create", "Expression", dryRun: false));

    [Theory, InlineData("14sp1", "Screens", "UNSUPPORTED_CAPABILITY"), InlineData("19", "Screens", "UNSUPPORTED_CAPABILITY"),
        InlineData("21", "Parent", "INVALID_ARGUMENT")]
    public void Unified_write_refused_before_dispatch(string release, string property, string code)
    {
        using var scope = Host.HardwareContract.UseRelease(release);
        var service = new Services.UnifiedUiModelService(Unexpected, Project);
        Outcome(UnifiedWrite(service, property), code);
        var error = UnifiedServiceFailure(service, property);
        Assert.NotNull(error);
        Assert.Equal(true, error.Data["foundationKnownNoMutation"]);
    }

    [Theory]
    [InlineData("NotSupportedOnVersion", false, false, "UNSUPPORTED_CAPABILITY")]
    [InlineData("InvalidParams", false, false, "INVALID_ARGUMENT")]
    [InlineData("NotFound", false, false, "NOT_FOUND")]
    [InlineData("InvalidState", false, false, "PROJECT_NOT_BOUND")]
    [InlineData("NativeCrashRiskBlocked", false, false, "ACCESS_DENIED")]
    [InlineData("ArgumentException", false, false, "INVALID_ARGUMENT")]
    [InlineData("NotSupportedException", false, false, "UNSUPPORTED_CAPABILITY")]
    [InlineData("NotFound", true, false, "OUTCOME_UNKNOWN")]
    [InlineData("InvalidParams", false, true, "OUTCOME_UNKNOWN")]
    public void Unified_worker_failure_requires_both_wire_flags(string native, bool changed, bool unknown, string code)
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        using var script = new Script("21", Failure(native, changed, unknown));
        var service = new Services.UnifiedUiModelService(script.Call, Project);
        Outcome(UnifiedWrite(service), code);
        var error = UnifiedServiceFailure(service);
        Assert.NotNull(error);
        Assert.NotNull(script.Reply);
        Assert.Equal(!changed && !unknown, error.Data["foundationKnownNoMutation"] is true);
    }

    [Fact]
    public void Unified_exception_after_a_native_write_reaches_the_host_as_unknown()
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        using var script = new Script("21", new JsonObject { ["scenario"] = "after-dynamization-write" });
        var service = new Services.UnifiedUiModelService(script.Call, Project);
        var body = new Host.UnifiedUiModelTools(service).ManageUnifiedDynamizationV4("HMI", [], "Position", "create", "Tag", dryRun: false).Structured()!;
        Assert.Equal("Lost reply after creating Position", (string?)script.Reply?["Failure"]?["Message"]);
        Assert.True((bool?)script.Reply?["MayHaveChanged"]);
        Assert.True((bool?)script.Reply?["OutcomeUnknown"]);
        Outcome(body, "OUTCOME_UNKNOWN");
    }

    [Fact]
    public void Unclassified_stamped_Unified_refusal_names_the_before_write_condition()
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        using var script = new Script("21", Failure("OpennessError"));
        var body = UnifiedWrite(new Services.UnifiedUiModelService(script.Call, Project));
        Outcome(body, "PRECONDITION_FAILED");
        Assert.Equal("hmi-before-write", (string?)body["error"]?["details"]?["condition"]);
    }

    [Theory, InlineData("MayHaveChanged"), InlineData("OutcomeUnknown")]
    public void Unified_worker_failure_with_missing_evidence_stays_unknown(string missingFlag)
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        var scenario = Failure("NotFound");
        scenario["reply"]!.AsObject().Remove(missingFlag);
        using var script = new Script("21", scenario);
        var service = new Services.UnifiedUiModelService(script.Call, Project);
        Outcome(UnifiedWrite(service), "OUTCOME_UNKNOWN");
    }

    [Fact]
    public void An_unstamped_Unified_write_exception_stays_unknown()
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        var failure = new TiaMcpServer.Siemens.PortalException(TiaMcp.Adapters.Contracts.Siemens.PortalErrorCode.InvalidState, "Worker error.");
        Outcome(UnifiedWrite(new Services.UnifiedUiModelService((_, _) => throw failure, Project)), "OUTCOME_UNKNOWN");
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public void Online_input_refusal_precedes_worker_call(string release)
    {
        using var scope = Host.HardwareContract.UseRelease(release);
        var service = new Services.OnlineDownloadService(Unexpected, Project);
        if (release == "14sp1")
        {
            var unavailable = Assert.Throws<NotSupportedException>(() => service.GoOnline("PLC", null, null, null, null, "primary", null, false));
            Outcome(Host.RuntimeToolContract.Run("ConnectOnlinePlc", false, true, () => throw unavailable).Structured()!, "UNSUPPORTED_CAPABILITY");
            Assert.Equal(true, unavailable.Data["foundationKnownNoMutation"]);
        }
        else
        {
            var error = Assert.Throws<ArgumentException>(() => service.DownloadToPlc("PLC", promptAnswersJson: """{"ExpandDownload":true}"""));
            Outcome(Host.RuntimeToolContract.Run("DownloadPlc", false, true, () => throw error).Structured()!, "INVALID_ARGUMENT");
            Assert.Equal(true, error.Data["foundationKnownNoMutation"]);
        }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public void Reflection_reports_a_failed_binding_before_invocation(string release)
    {
        using var scope = Host.HardwareContract.UseRelease(release);
        foreach (var method in new[] { "Missing", "SetValue" })
        {
            using var script = new Script(release, new JsonObject { ["scenario"] = method });
            var service = new Services.ReflectionPortService(script.Call, Project);
            var body = Host.HmiInspectionContract.Run("InvokeObject", true, true, () =>
                service.InvokeObject("device", "PLC", method, new JsonArray(1), allowWrite: true)).Structured()!;
            Outcome(body, method == "Missing" ? "NOT_FOUND" : "INVALID_ARGUMENT");
            Assert.False((bool?)script.Reply!["Observation"]?["Meta"]?["mayHaveChanged"]);
        }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public void Import_evidence_belongs_to_the_individual_item(string release)
    {
        using var scope = Host.HardwareContract.UseRelease(release);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "Screen.xml"),
                """<Document><Engineering version="V15.1"/><Hmi.Screen.Screen ID="0"><AttributeList><Name>Screen</Name></AttributeList></Hmi.Screen.Screen></Document>""");
            foreach (var (scenario, code) in new[] { ("no-project", "PROJECT_NOT_BOUND"), ("no-directory", "NOT_FOUND"),
                ("admission", "PRECONDITION_FAILED"), ("issued", "OUTCOME_UNKNOWN") })
            {
                var path = scenario == "no-directory" ? Path.Combine(directory.FullName, "absent") : directory.FullName;
                using var script = new Script(release, new JsonObject { ["scenario"] = scenario, ["directory"] = path });
                var service = new Services.HmiExchangeService(script.Call, Project);
                var body = Host.HmiExchangeContract.Run("ImportHmiScreensFromDirectory", true, true, () =>
                    service.ImportHmiScreensFromDirectory("HMI", "", path)).Structured()!;
                Outcome(body, code);
                var item = script.Reply!["Value"]!["Meta"]!["items"]![0]!["evidence"]!;
                if (scenario == "issued") { Assert.True((bool?)item["writeOutcomeUnknown"]); Assert.Null(item["mayHaveChanged"]); }
                else Assert.False((bool?)item["mayHaveChanged"]);
            }
        }
        finally { directory.Delete(true); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Device_resolver_stamps_the_exception_it_raises(string release)
    {
        using var scope = Host.HardwareContract.UseRelease(release);
        foreach (string target in new[] { "PLC", "Missing" })
        {
            var native = await NativeRefusalEnvelopeTests.Reply("device-lookup/" + target);
            using var script = new Script(release, new JsonObject { ["reply"] = native["Reply"]!.DeepClone() });
            var service = new Host.HardwareAddressingService(script.Call, () => true, Project);
            var response = service.UpdateDeviceAddress("[\"" + target + "\"]", "[]", "Input", 1, "{}", "{}", "", "", false);
            Outcome(Host.HardwareContract.Map("SetDeviceAddress", response, true, false).Structured()!,
                target == "PLC" ? "TARGET_AMBIGUOUS" : "NOT_FOUND");
            Assert.False((bool?)native["LookupMayHaveChanged"]);
        }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public void Documented_refusals_carry_the_explicit_flag(string release)
    {
        using var scope = Host.HardwareContract.UseRelease(release);
        var offline = Host.OfflineToolExecution.RunOfflineAnalysisTool("ConvertEngineeringTable",
            _ => throw AdapterPreconditionException.OutputParentMissing("exportFile"));
        Outcome(Host.EngineeringToolContract.Map("ConvertEngineeringTable", offline, true).Structured()!, "PRECONDITION_FAILED");
        Assert.NotNull(offline.Meta);
        Assert.False((bool?)offline.Meta["mayHaveChanged"]);

        var step = new HardwareAddressingReply();
        step.Meta["operationSuccess"] = false; step.Meta["rollbackOutcome"] = "restored"; step.Meta["rollbackCompleted"] = true;
        step.Meta["nativeMessage"] = "The type or version of the library element \"PID_Compact.2.3\" does not exist or is not a valid technology object.";
        Assert.True(PlcTechnologyRefusal.Record(step, "PID_Compact", "2.3"));
        var wire = new PlcSoftwareReply { Message = step.Message, Meta = step.Meta };
        using var script = new Script(release, new JsonObject { ["reply"] = JsonSerializer.SerializeToNode(wire) });
        var response = script.Call("plc-software.ExecutePlcOrganisation", new JsonObject { ["request"] = JsonSerializer.SerializeToNode(
            new PlcSoftwareRequest { Operation = "ManageTechnologyObject" }), ["dryRun"] = false, ["confirm"] = true, ["expectedProjectFile"] = Project() });
        var mapped = new Host.ResponseMessage { Message = (string?)response!["Message"], Meta = response["Meta"]!.AsObject() };
        Outcome(Host.EngineeringToolContract.Map("ManageTechnologyObject", mapped, true).Structured()!, "PRECONDITION_FAILED");
        Assert.Equal(false, step.Meta["mayHaveChanged"]);
    }
}
