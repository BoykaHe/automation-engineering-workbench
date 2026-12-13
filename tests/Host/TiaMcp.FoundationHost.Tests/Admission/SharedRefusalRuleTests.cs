using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.FoundationHost.Tests;
using TiaMcpServer.Siemens;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Adapters.Contracts.Siemens;
using TiaMcp.McpSdk;

public sealed class SharedRefusalRuleTests
{
    private static void Envelope(JsonNode body, string code)
    {
        Assert.Equal(code, (string?)body["error"]?["code"]);
        bool unknown = code == "OUTCOME_UNKNOWN";
        Assert.Equal(unknown ? "unknown" : "rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.Equal(unknown ? "unknown" : "not-started", (string?)body["meta"]?["execution"]);
    }

    [Theory]
    [InlineData(null, null, "OUTCOME_UNKNOWN")]
    [InlineData(false, null, "PRECONDITION_FAILED")]
    [InlineData(false, "writeOutcomeUnknown", "OUTCOME_UNKNOWN")]
    [InlineData(false, "operationStarted", "OUTCOME_UNKNOWN")]
    [InlineData(false, "connectionUnavailable", "OUTCOME_UNKNOWN")]
    public void Documented_write_refusal_needs_consistent_evidence(bool? changed, string? conflict, string code)
    {
        var evidence = new JsonObject { ["status"] = "PreconditionFailed", ["precondition"] = "project", ["operationSuccess"] = false };
        if (changed.HasValue) evidence["mayHaveChanged"] = changed.Value;
        if (conflict != null) evidence[conflict] = true;
        var reply = new Host.ResponseMessage { Meta = evidence };
        Envelope(Host.EngineeringToolContract.Map("ManageTechnologyObject", reply, true).Structured()!, code);
        Envelope(Host.EngineeringToolContract.Map("CompareProjects", reply, false).Structured()!, "PRECONDITION_FAILED");
    }

    [Theory]
    [InlineData(null, false, "OUTCOME_UNKNOWN")]
    [InlineData(false, false, "TARGET_AMBIGUOUS")]
    [InlineData(false, true, "OUTCOME_UNKNOWN")]
    public async Task Device_ambiguity_requires_proof_in_the_worker_and_host(bool? changed, bool prior, string code)
    {
        var error = new PlcSoftwareException("Ambiguous", "Device path G/X matches A and G/B.", ["A", "G/B"]);
        error.Data["target"] = "G/X";
        if (changed.HasValue) error.Data["mayHaveChanged"] = changed.Value;
        var wrapper = new InvalidOperationException("Device lookup failed.", error);
        if (prior) wrapper.Data["foundationPriorMutation"] = true;

        using var worker = FamilyPlainReplyTests.Worker("21");
        var scenario = new JsonObject { ["scenario"] = "ambiguous-device", ["priorMutation"] = prior };
        if (changed.HasValue) scenario["mayHaveChanged"] = changed.Value;
        var failure = await Assert.ThrowsAsync<WorkerOperationException>(() => worker.Call("plc-software.ExecutePlcOrganisation",
            new JsonObject { ["request"] = new JsonObject { ["Operation"] = "ManageTechnologyObject" }, ["dryRun"] = false, ["confirm"] = true,
                ["expectedProjectFile"] = @"C:\fixture\P.ap21", ["refusalFixture"] = scenario }, CancellationToken.None));
        bool rejected = code == "TARGET_AMBIGUOUS";
        Assert.Equal(rejected ? "rejected-before-operation" : "unknown", failure.Outcome);
        var evidence = JsonNode.Parse(failure.EvidenceJson!)!;
        Assert.Equal(rejected ? "Ambiguous" : null, (string?)evidence["status"]);
        Assert.Equal(rejected ? false : (bool?)null, (bool?)evidence["mayHaveChanged"]);
        Envelope(Host.HardwareContract.Run("ExportDeviceAml", () => throw wrapper, true, true).Structured()!, code);
    }

    [Fact]
    public void Worker_read_preserves_unstamped_ambiguity_without_emitting_write_evidence()
    {
        var ambiguity = new PlcSoftwareException("Ambiguous", "Ambiguous device path.", ["A", "G/B"]);
        ambiguity.Data["target"] = "G/X";
        var classification = WorkerFailurePolicy.Classify(ambiguity, enteredOperation: true, readOnly: true);
        Assert.Equal(TiaMcp.WorkerChannel.ChannelOutcome.RejectedBeforeNative, classification.Outcome);
        var evidence = JsonNode.Parse(TiaMcp.PlcWorker.WorkerJson.Evidence(ambiguity))!;
        Assert.Null(evidence["status"]);
        Assert.Null(evidence["mayHaveChanged"]);
    }

    [Fact]
    public void Ambiguous_device_precheck_stops_before_the_S7_reader()
    {
        var ambiguity = new PlcSoftwareException("Ambiguous", "Ambiguous device path.", ["A", "G/B"]);
        ambiguity.Data["target"] = "G/X";
        int reads = 0;
        var runtime = new Host.RuntimeTools(_ => throw ambiguity, true, (_, _, _, _, _) => {
            reads++;
            throw new InvalidOperationException("Unexpected S7 read.");
        });
        var body = runtime.ReadPlcLiveValuesS7V4("127.0.0.1", ["M0.0"], devicePath: "G/X").Structured()!;
        Assert.Equal(0, reads);
        Envelope(body, "TARGET_AMBIGUOUS");
    }

    [Fact]
    public void Unsupported_software_unit_write_is_refused_before_dispatch_on_V16()
    {
        using var release = Host.HardwareContract.UseRelease("16");
        int dispatches = 0;
        var service = new TiaMcp.ToolPipeline.Siemens.Services.PlcOrganisationPortService((_, _) => {
            dispatches++;
            throw new InvalidOperationException("Unexpected worker call.");
        }, () => true, () => "Project.ap16");

        var body = Host.EngineeringToolContract.Run("ManagePlcSoftwareUnit", true, () =>
            service.ManagePlcSoftwareUnit("PLC", "create", "Unit", dryRun: false, unitKind: "safety")).Structured()!;
        Assert.Equal(0, dispatches);
        Envelope(body, "UNSUPPORTED_CAPABILITY");
    }

    [Fact]
    public void Unsupported_archive_write_proves_no_mutation_before_dispatch_on_V17()
    {
        using var release = Host.HardwareContract.UseRelease("17");
        var service = new TiaMcp.Shared.OptionalProductsPortService(
            (_, _) => throw new InvalidOperationException("Unexpected worker call."), () => "Project.ap17");
        Host.ResponseMessage Archive() => service.ManageSinumerikArchive("fAddressArchive", Path.GetFullPath("fixture.dsf"), dryRun: false);
        var error = Assert.Throws<NotSupportedException>(() => Archive());
        Assert.Equal(true, error.Data["foundationKnownNoMutation"]);
        Envelope(Host.OptionalPackageContract.Run("ManageSinumerikArchive", true, Archive).Structured()!, "UNSUPPORTED_CAPABILITY");
    }

    [Fact]
    public void Missing_optional_product_reply_after_dispatch_leaves_the_write_unknown()
    {
        using var release = Host.HardwareContract.UseRelease("20");
        int calls = 0;
        var service = new TiaMcp.Shared.OptionalProductsPortService((_, _) => { calls++; return null; }, () => "Project.ap20");
        var body = Host.OptionalPackageContract.Run("ExportScadaData", true, () =>
            service.ExportScadaData(Path.GetFullPath("fixture.xml"), dryRun: false)).Structured()!;
        Assert.Equal(1, calls);
        Envelope(body, "OUTCOME_UNKNOWN");
        Assert.Equal(nameof(InvalidOperationException), (string?)body["data"]?["failureType"]);
    }

    [Fact]
    public void Optional_engineering_path_validation_and_missing_reply_have_distinct_evidence()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        int calls = 0;
        var service = new TiaMcp.ToolPipeline.Siemens.Services.OptionalEngineeringService(
            (_, _) => { calls++; return null; }, () => "Project.ap21");
        var tool = new Host.OptionalEngineeringTools(service);
        var refused = tool.ManageSivarcRule("screen", [new TiaMcp.Logic.V4.Inputs.PropertyStep("Parent")], "Rule", "create", dryRun: false);
        Envelope(refused.Structured()!, "INVALID_ARGUMENT");
        Host.ResponseMessage Manage(string path) => service.ManageSiVArcRule("screen", path, "Rule", "create", dryRun: false);
        var invalid = Assert.Throws<ArgumentException>(() => Manage("[{}]"));
        Assert.Equal(true, invalid.Data["foundationKnownNoMutation"]);
        Assert.Equal(0, calls);
        var missing = Assert.Throws<InvalidOperationException>(() => Manage("[]"));
        Assert.Null(missing.Data["foundationKnownNoMutation"]);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Offline_suite_report_with_findings_is_a_completed_failure()
    {
        const string tool = "RunClassicHmiOfflineValidationSuite";
        var reply = new Host.ResponseJsonReport {
            Ok = false, Message = "Classic HMI offline validation suite found issues",
            Data = new JsonObject { ["ok"] = false, ["items"] = new JsonArray(new JsonObject { ["title"] = "PLC-HMI sync", ["ok"] = false }) },
            Meta = new JsonObject { ["success"] = false, ["offlineOnly"] = true }
        };
        JsonNode Map() => Host.OfflineContracts.Map(tool, reply, writes: true).Structured()!;
        foreach (bool reportsFiles in new[] { false, true })
        {
            if (reportsFiles) reply.Meta["mayHaveWrittenFiles"] = true;
            var completed = Map();
            Assert.Equal("failed", (string?)completed["meta"]?["outcome"]);
            Assert.Equal("completed", (string?)completed["meta"]?["execution"]);
            Assert.Equal("NATIVE_OPERATION_FAILED", (string?)completed["error"]?["code"]);
            Assert.False((bool?)completed["data"]?["items"]?[0]?["ok"]);
        }
        reply.Meta["writeOutcomeUnknown"] = true;
        Envelope(Map(), "OUTCOME_UNKNOWN");
        reply.Meta.Remove("writeOutcomeUnknown");
        reply.Data = null;
        Envelope(Map(), "OUTCOME_UNKNOWN");
    }

    [Fact]
    public void Offline_write_failure_without_status_or_evidence_is_unknown()
    {
        var reply = new Host.ResponseMessage { Meta = new JsonObject { ["success"] = false } };
        Envelope(Host.OfflineContracts.Map("RenderPlcVisualDiff", reply, writes: true).Structured()!, "OUTCOME_UNKNOWN");
        reply.Meta["mayHaveChanged"] = false;
        var unchanged = Host.OfflineContracts.Map("RenderPlcVisualDiff", reply, writes: true).Structured()!;
        Assert.Equal("NATIVE_OPERATION_FAILED", (string?)unchanged["error"]?["code"]);
        Assert.Equal("failed", (string?)unchanged["meta"]?["outcome"]);
    }

    [Fact]
    public void Invalid_render_limit_is_refused_before_a_block_can_be_exported()
    {
        var reply = new Host.PlcDocumentationTools().RenderPlcBlockDocument(blockPath: "Main", maxChars: 0);
        Assert.Equal(false, (bool?)reply.Meta!["mayHaveChanged"]);
        Envelope(Host.OfflineContracts.Map("RenderPlcBlockDocument", reply, writes: true).Structured()!, "INVALID_ARGUMENT");
    }

    [Theory]
    [InlineData(false, "INVALID_ARGUMENT")]
    [InlineData(true, "OUTCOME_UNKNOWN")]
    public void Offline_analysis_only_proves_refusal_before_the_first_output_attempt(bool started, string code)
    {
        const string tool = "InstantiatePlcTemplates";
        var reply = Host.OfflineToolExecution.RunOfflineAnalysisTool(tool, (_, beginWrite) => {
            if (started) beginWrite();
            throw new ArgumentException("Invalid template row.");
        });
        Assert.Equal(started ? (bool?)null : false, (bool?)reply.Meta!["mayHaveChanged"]);
        Envelope(Host.OfflineContracts.Map(tool, reply, writes: true).Structured()!, code);
    }

    [Fact]
    public void Optional_package_legacy_not_started_flag_alone_cannot_settle_a_write()
    {
        var reply = new Host.ResponseMessage { Meta = new JsonObject { ["operationNotStarted"] = true, ["rejectionCode"] = "INVALID_ARGUMENT" } };
        Envelope(Host.OptionalPackageContract.Map("ExportScadaData", reply, writes: true).Structured()!, "OUTCOME_UNKNOWN");
    }

    [Fact]
    public void Engineering_write_without_a_project_is_rejected_before_dispatch()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var service = new TiaMcp.ToolPipeline.Siemens.Services.PlcOrganisationPortService(
            (_, _) => throw new InvalidOperationException("Unexpected worker call."), () => false, () => "");
        var body = Host.EngineeringToolContract.Run("ManagePlcSoftwareUnit", true, () =>
            service.ManagePlcSoftwareUnit("PLC", "create", "Unit", dryRun: false)).Structured()!;
        Envelope(body, "PROJECT_NOT_BOUND");
        var plc = Host.PlcToolContract.Run("ManagePlcUserGroup", true, true, () =>
            service.ManagePlcUserGroup("PLC", "blocks", "Group", "create", dryRun: false)).Structured()!;
        Envelope(plc, "PROJECT_NOT_BOUND");
    }

    [Fact]
    public void Web_write_with_an_empty_username_is_rejected_before_dispatch()
    {
        var runtime = new Host.RuntimeChannelTools();
        var body = Host.RuntimeToolContract.Run("WritePlcWebVars", false, true, () =>
            runtime.WritePlcWebVars("127.0.0.1", "", "", """[{"name":"A","value":1}]""", confirmWrite: true, dryRun: false)).Structured()!;
        Envelope(body, "INVALID_ARGUMENT");
    }

    [Fact]
    public void Document_import_keeps_a_confirmed_partial_write()
    {
        var reply = new Host.ResponseMessage { Meta = new JsonObject {
            ["status"] = "PreconditionFailed", ["precondition"] = "document", ["operationSuccess"] = false, ["mayHaveChanged"] = true,
            ["filesFailed"] = 1, ["files"] = new JsonArray(new JsonObject { ["written"] = true })
        } };
        var body = Host.OfflineContracts.Map("ManagePlcBlockDocuments", reply, writes: true).Structured()!;
        Assert.Equal("PARTIAL_FAILURE", (string?)body["error"]?["code"]);
        Assert.Equal("partial", (string?)body["meta"]?["outcome"]);
    }

    [Theory]
    [InlineData("InvalidState", false, "PRECONDITION_FAILED")]
    [InlineData("InvalidState", true, "OUTCOME_UNKNOWN")]
    [InlineData("InvalidState", null, "OUTCOME_UNKNOWN")]
    [InlineData("NotSupportedException", false, "UNSUPPORTED_CAPABILITY")]
    [InlineData("NotSupportedException", true, "OUTCOME_UNKNOWN")]
    [InlineData("NotSupportedException", null, "OUTCOME_UNKNOWN")]
    public void Organisation_worker_refusals_require_a_known_outcome(string code, bool? unknown, string expected)
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var reply = new JsonObject { ["Failure"] = new JsonObject { ["Code"] = code, ["Message"] = "Worker refused." }, ["MayHaveChanged"] = false };
        if (unknown.HasValue) reply["OutcomeUnknown"] = unknown.Value;
        var service = new TiaMcp.ToolPipeline.Siemens.Services.PlcOrganisationPortService((_, _) => reply, () => true, () => "Project.ap21");
        var body = Host.EngineeringToolContract.Run("ManagePlcSoftwareUnit", true, () =>
            service.ManagePlcSoftwareUnit("PLC", "create", "Unit", dryRun: false)).Structured()!;
        Envelope(body, expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    public void Ambiguous_PutGet_reply_without_target_or_candidates_stops_the_S7_reader(string? details)
    {
        var refusal = new JsonObject { ["code"] = "TARGET_AMBIGUOUS" };
        if (details != null) refusal["details"] = JsonNode.Parse(details);
        int reads = 0;
        var runtime = new Host.RuntimeTools(path => Host.RuntimeTools.PutGetResult(path, new JsonObject { ["error"] = refusal }), true,
            (_, _, _, _, _) => { reads++; throw new InvalidOperationException("Unexpected S7 read."); });
        var body = runtime.ReadPlcLiveValuesS7V4("127.0.0.1", ["M0.0"], devicePath: "G/X").Structured()!;
        Assert.Equal(0, reads);
        Envelope(body, "TARGET_AMBIGUOUS");
        Assert.Equal("G/X", (string?)body["error"]?["details"]?["target"]);
        Assert.Empty(body["error"]!["details"]!["candidates"]!.AsArray());
    }

    [Theory]
    [InlineData("WorkspaceToProject", "UNSUPPORTED_CAPABILITY")]
    [InlineData("invalid", "INVALID_ARGUMENT")]
    public void Unbound_workspace_direction_refusal_keeps_the_no_change_evidence(string direction, string expected)
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var service = new TiaMcp.ToolPipeline.Siemens.Services.VersionControlPortService(
            (_, _) => throw new InvalidOperationException("Unexpected worker call."), () => "");
        var meta = service.SyncVersionControlWorkspace(direction, dryRun: false).Meta!;
        Assert.Equal(expected, (string?)meta["v4Rejection"]);
        Assert.Equal(false, (bool?)meta["mayHaveChanged"]);
    }

    [Fact]
    public void Cfc_chart_guard_records_a_pre_dispatch_refusal()
    {
        using var release = Host.HardwareContract.UseRelease("21");
        var service = new TiaMcp.Shared.CfcPortService((_, _) => throw new InvalidOperationException("Unexpected worker call."), () => "");
        var meta = service.ManageCfcChartProtection("PLC", "chart", "set", dryRun: false).Meta!;
        Assert.Equal("UNSUPPORTED_CAPABILITY", (string?)meta["rejectionCode"]);
        Assert.Equal(false, (bool?)meta["mayHaveChanged"]);
    }

    [Fact]
    public async Task Companion_argument_validation_records_that_execution_did_not_start()
    {
        var response = await new Host.EcosystemTools().RunPlcCompanionTool("", "run", "{}", dryRun: false);
        Assert.Equal(false, (bool?)response.Meta!["mayHaveChanged"]);
        Assert.Null(response.Meta["dispatchStarted"]);
    }

    [Fact]
    public async Task Git_file_list_validation_records_that_execution_did_not_start()
    {
        var response = await new Host.GitWorkflowTools().ManagePlcGitRepository(AppContext.BaseDirectory, "stage", "{}", dryRun: false);
        Assert.Equal(false, (bool?)response.Meta!["mayHaveChanged"]);
        Assert.Null(response.Meta["dispatchStarted"]);
    }

    public static TheoryData<string, string, string> TypedRefusals => new() {
        { "ExportScadaData", "InvalidState", "PRECONDITION_FAILED" },
        { "ExportScadaData", "argument", "INVALID_ARGUMENT" },
        { "ExportScadaData", "unsupported", "UNSUPPORTED_CAPABILITY" },
        { "ImportHmiScreen", "InvalidState", "PROJECT_NOT_BOUND" },
        { "ImportHmiScreen", "argument", "INVALID_ARGUMENT" },
        { "ImportHmiScreen", "unsupported", "UNSUPPORTED_CAPABILITY" },
        { "ConnectOnlinePlc", "InvalidState", "PROJECT_NOT_BOUND" },
        { "ConnectOnlinePlc", "argument", "INVALID_ARGUMENT" },
        { "ConnectOnlinePlc", "unsupported", "UNSUPPORTED_CAPABILITY" },
        { "ManageTechnologyObject", "InvalidState", "PRECONDITION_FAILED" },
        { "ManageTechnologyObject", "argument", "INVALID_ARGUMENT" },
        { "ManageTechnologyObject", "unsupported", "UNSUPPORTED_CAPABILITY" }
    };

    [Theory, MemberData(nameof(TypedRefusals))]
    public void Typed_write_exceptions_require_proof_and_reads_keep_their_mapping(string tool, string type, string code)
    {
        Exception error = type switch {
            "argument" => new ArgumentException("Invalid target.", nameof(tool)),
            "unsupported" => new NotSupportedException("Unavailable."),
            _ => new PortalException(PortalErrorCode.InvalidState, "No project is bound.")
        };
        JsonNode Call(bool writes) => (tool switch {
            "ExportScadaData" => Host.OptionalPackageContract.Run(tool, writes, () => throw error),
            "ImportHmiScreen" => Host.HmiExchangeContract.Run(tool, writes, true, () => throw error),
            "ConnectOnlinePlc" => Host.RuntimeToolContract.Run(tool, !writes, true, () => throw error),
            _ => Host.EngineeringToolContract.Run(tool, writes, () => throw error)
        }).Structured()!;

        Envelope(Call(false), code);
        Envelope(Call(true), "OUTCOME_UNKNOWN");
        error.Data["foundationRequestSent"] = false;
        Envelope(Call(true), code);
        error.Data["foundationRequestSent"] = true;
        error.Data["foundationKnownNoMutation"] = true;
        Envelope(Call(true), code);
        error.Data["foundationPriorMutation"] = true;
        Envelope(Call(true), "OUTCOME_UNKNOWN");
        error.Data.Remove("foundationPriorMutation");
        error.Data["workerOutcomeUnknown"] = true;
        Envelope(Call(true), "OUTCOME_UNKNOWN");
        error.Data.Remove("workerOutcomeUnknown");
        error = new System.Reflection.TargetInvocationException(error);
        error.Data["foundationPriorMutation"] = true;
        Envelope(Call(true), "OUTCOME_UNKNOWN");
    }

    [Theory]
    [InlineData("ManageMotionAxis", "status", "NotFound", "NOT_FOUND")]
    [InlineData("ExportScadaData", "status", "InvalidState", "PROJECT_NOT_BOUND")]
    [InlineData("ExportScadaData", "rejectionCode", "INVALID_ARGUMENT", "INVALID_ARGUMENT")]
    [InlineData("RenderPlcVisualDiff", "status", "InvalidParams", "INVALID_ARGUMENT")]
    [InlineData("ImportHmiScreen", "status", "InvalidState", "PROJECT_NOT_BOUND")]
    [InlineData("InvokeObject", "v4Rejection", "INVALID_ARGUMENT", "INVALID_ARGUMENT")]
    [InlineData("SetDeviceAddress", "status", "InvalidState", "PROJECT_NOT_BOUND")]
    [InlineData("ManageDccChart", "status", "InvalidState", "PROJECT_NOT_BOUND")]
    [InlineData("ManageTechnologyObject", "v4Rejection", "INVALID_ARGUMENT", "INVALID_ARGUMENT")]
    [InlineData("ManageLibraryType", "v4Rejection", "INVALID_ARGUMENT", "INVALID_ARGUMENT")]
    [InlineData("UploadStationFromPlc", "status", "NOT_FOUND", "NOT_FOUND")]
    public void Status_alone_does_not_settle_a_write(string tool, string key, string status, string code)
    {
        var evidence = new JsonObject { [key] = status, ["operationSuccess"] = false };
        var reply = new Host.ResponseMessage { Meta = evidence };
        JsonNode Call(bool writes) => (tool switch {
            "ManageMotionAxis" => Host.ClassicMotionToolContract.Map(tool, reply, !writes, true),
            "ExportScadaData" => Host.OptionalPackageContract.Map(tool, reply, writes),
            "RenderPlcVisualDiff" => Host.OfflineContracts.Map(tool, reply, writes),
            "ImportHmiScreen" => Host.HmiExchangeContract.Map(tool, reply, writes, true),
            "InvokeObject" => Host.HmiInspectionContract.Map(tool, reply, writes, true),
            "SetDeviceAddress" => Host.HardwareContract.Map(tool, reply, writes, true),
            "ManageDccChart" => Host.DriveToolContract.Map(tool, reply, writes, true),
            "ManageTechnologyObject" => Host.EngineeringToolContract.Map(tool, reply, writes),
            "ManageLibraryType" => Host.LibraryToolContract.Map(tool, reply, writes),
            _ => Host.RuntimeToolContract.Map(tool, reply, !writes, true)
        }).Structured()!;
        Envelope(Call(false), code);
        Envelope(Call(true), "OUTCOME_UNKNOWN");
        evidence["mayHaveChanged"] = false;
        Envelope(Call(true), code);
    }
}
