extern alias adaptertests;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using Xunit;
using TiaMcp.McpSdk;

public sealed class WriteStagesContractTests
{
    [Fact]
    public void Table_entry_readback_requires_boolean_proof()
    {
        const string name = "ManagePlcTableEntries";
        var evidence = new JsonObject { ["action"] = "createTable", ["tableCountBefore"] = 0, ["tableCountAfter"] = 1,
            ["readbackVerified"] = true, ["operationSuccess"] = true };
        var body = StageEnvelope(name, new JsonObject { ["evidence"] = evidence });
        Assert.Equal(StageState.Done, WriteStages.For(name, body)?.Readback);
        evidence["readbackVerified"] = false;
        Assert.Equal(StageState.NotDone, WriteStages.For(name, body)?.Readback);
        evidence["readbackVerified"] = "true";
        Assert.Equal(StageState.NotDone, WriteStages.For(name, body)?.Readback);
    }

    [Theory, InlineData("ImportPlcWatchTableOffline"), InlineData("ManagePlcProtection")]
    public void Watch_table_import_and_protection_changes_use_boolean_readback(string tool)
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        foreach (bool verified in new[] { true, false })
        {
            var evidence = new JsonObject { ["mayHaveChanged"] = true, ["operationSuccess"] = verified, ["readbackVerified"] = verified };
            if (tool == "ManagePlcProtection") evidence["action"] = "setAccessLevel";
            var reply = new Host.ResponseMessage { Meta = evidence };
            var mapped = tool == "ManagePlcProtection" ? Host.SecurityToolContract.MapResult(tool, reply, false, true)
                : Host.PlcToolContract.Map(tool, reply, true, true);
            Assert.Equal(verified ? StageState.Done : StageState.NotDone, WriteStages.For(tool, mapped.Structured()!.AsObject())?.Readback);
        }
    }

    [Theory, InlineData("CreateHardwareDevice"), InlineData("CreateDevice"), InlineData("CreateHardwareCatalogDevice")]
    public void Catalog_creation_uses_the_verified_device_status(string name)
    {
        var data = new JsonObject { ["attempted"] = true, ["executed"] = true, ["status"] = "created-verified" };
        var body = StageEnvelope(name, data);
        Assert.Equal(StageState.Done, WriteStages.For(name, body)?.Readback);
        body["meta"]!["outcome"] = "rejected-before-operation";
        Assert.Equal(StageState.NotDone, WriteStages.For(name, body)?.Readback);
        body["meta"]!["outcome"] = "unknown";
        data["status"] = "outcome-unknown";
        Assert.Equal(StageState.NotDone, WriteStages.For(name, body)?.Readback);
    }

    [Fact]
    public void Block_document_import_reads_back_only_matching_SD_documents()
    {
        const string name = "ManagePlcBlockDocuments";
        var data = new JsonObject { ["existsVerified"] = true, ["operationSuccess"] = true };
        var body = StageEnvelope(name, data);
        var import = JsonSerializer.SerializeToElement(new { action = "import" });
        var stages = WriteStages.For(name, body, import);
        Assert.NotNull(stages);
        Assert.Equal(StageState.Done, stages.Write);
        Assert.All(new[] { stages.Readback, stages.Compile, stages.Save, stages.Download, stages.Behavior }, stage => Assert.Equal(StageState.NotDone, stage));
        data["action"] = "import";
        data["sdDocumentsMatch"] = false;
        Assert.Equal(StageState.NotDone, WriteStages.For(name, body)?.Readback);
        data["sdDocumentsMatch"] = true;
        Assert.Equal(StageState.Done, WriteStages.For(name, body)?.Readback);
        body["meta"]!["outcome"] = "unknown";
        Assert.Equal(StageState.Unknown, WriteStages.For(name, body)?.Write);
        data["action"] = "export";
        Assert.Null(WriteStages.For(name, body, import));
        Assert.True(WriteStages.IsReadAction(name, "list"));
    }

    private static JsonObject StageEnvelope(string name, JsonObject data) => new() {
        ["data"] = data, ["meta"] = new JsonObject { ["tool"] = name, ["outcome"] = "succeeded", ["execution"] = "completed" } };

    [Fact]
    public void Verified_import_maps_the_compiled_and_exported_document()
    {
        const string name = "ImportPlcBlockVerified";
        const string xml = "<Document><SW.Blocks.FC ID='0'><AttributeList><Name>FC_A</Name><Number>7</Number>" +
            "<ProgrammingLanguage>LAD</ProgrammingLanguage><Interface><Sections/></Interface></AttributeList></SW.Blocks.FC></Document>";
        var directory = Directory.CreateTempSubdirectory();
        using var scope = Host.HardwareContract.UseRelease("20");
        try
        {
            var preview = new JsonObject();
            void Export(string path) => File.WriteAllText(path, xml);
            TiaMcp.PlcWorker.ModelContextProtocol.PlcVerifiedImport.Execute(xml, "PLC/FC_A", directory.FullName, true, "",
                Export, _ => { }, () => { }, preview, () => { });
            var evidence = new JsonObject();
            TiaMcp.PlcWorker.ModelContextProtocol.PlcVerifiedImport.Execute(xml, "PLC/FC_A", directory.FullName, false, (string)preview["token"]!,
                Export, _ => { }, () => { }, evidence, () => { evidence["compileState"] = "Success"; evidence["compileErrorCount"] = 0; });
            var body = Host.PlcToolContract.Map(name, new Host.ResponseMessage { Meta = evidence }, true, true).Structured()!.AsObject();
            Assert.Equal("succeeded", (string?)body["meta"]!["outcome"]);
            var stages = WriteStages.For(name, body);
            Assert.NotNull(stages);
            Assert.Equal(StageState.Done, stages.Write);
            Assert.Equal(StageState.Done, stages.Readback);
            Assert.Equal(StageState.Done, stages.Compile);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Build_import_maps_a_returned_compiler_error()
    {
        const string name = "BuildAndImportPlcArtifact";
        using var scope = Host.HardwareContract.UseRelease("21");
        var response = new Host.ResponsePlcProgramImport { ImportedBlocks = ["FC_A"], Failed = [],
            Compile = new Host.ResponseCompile { State = "Error", ErrorCount = 1 }, Meta = new JsonObject { ["offlineBuildOk"] = true } };
        var body = Host.OfflineContracts.Map(name, response, true, true).Structured()!.AsObject();
        Assert.Equal("partial", (string?)body["meta"]!["outcome"]);
        var stages = WriteStages.For(name, body);
        Assert.NotNull(stages);
        Assert.Equal(StageState.Done, stages.Write);
        Assert.Equal(StageState.Failed, stages.Compile);
    }

    [Theory]
    [InlineData("Warning", 0, 1, "succeeded", StageState.Done)]
    [InlineData("Information", 0, 0, "succeeded", StageState.Done)]
    [InlineData("Success", 0, 0, "succeeded", StageState.Done)]
    [InlineData("Unknown", 0, 0, "partial", StageState.Failed)]
    [InlineData("warning", 0, 1, "succeeded", StageState.Done)]
    [InlineData("Warning", 2, 1, "partial", StageState.Failed)]
    public void Build_import_maps_non_error_compiler_states(string state, int errors, int warnings, string outcome, StageState compile)
    {
        const string name = "BuildAndImportPlcArtifact";
        using var scope = Host.HardwareContract.UseRelease("21");
        var response = new Host.ResponsePlcProgramImport { ImportedBlocks = ["FC_A"], Failed = [],
            Compile = new Host.ResponseCompile { State = state, ErrorCount = errors, WarningCount = warnings,
                Messages = warnings > 0 ? ["Warning: block FC_A has unused temp"] : [] },
            Meta = new JsonObject { ["offlineBuildOk"] = true } };
        var body = Host.OfflineContracts.Map(name, response, true, true).Structured()!.AsObject();
        Assert.Equal(outcome, (string?)body["meta"]!["outcome"]);
        var stages = WriteStages.For(name, body);
        Assert.NotNull(stages);
        Assert.Equal(StageState.Done, stages.Write);
        Assert.Equal(compile, stages.Compile);
    }

    [Fact]
    public void Scaffold_maps_top_level_steps_alongside_session_evidence()
    {
        const string name = "BuildProjectScaffold";
        using var scope = Host.HardwareContract.UseRelease("21");
        var result = new { ok = false, steps = new[] { new { step = "createProject", status = "ok" }, new { step = "save", status = "failed" } } };
        var body = Host.SessionToolContract.Map(name, result, true, true).Structured()!.AsObject();
        Assert.Equal("unknown", (string?)body["meta"]!["outcome"]);
        var stages = WriteStages.For(name, body);
        Assert.NotNull(stages);
        Assert.Equal(StageState.Done, stages.Write);
        Assert.Equal(StageState.Unknown, stages.Save);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Transaction_maps_commit_and_rollback(bool committed)
    {
        const string name = "RunToolTransaction";
        using var scope = Host.HardwareContract.UseRelease("21");
        var evidence = new JsonObject { ["operationSuccess"] = committed, ["committed"] = committed,
            ["rollbackCompleted"] = !committed, ["commitRequested"] = committed };
        var body = Host.SessionToolContract.Map(name, new Host.ResponseMessage { Meta = evidence }, true, false).Structured()!.AsObject();
        Assert.Equal(committed ? "succeeded" : "failed", (string?)body["meta"]!["outcome"]);
        Assert.Equal(committed ? StageState.Done : StageState.Failed, WriteStages.For(name, body)?.Write);
    }

    [Theory, InlineData("WritePlcWebVars", true), InlineData("WritePlcWebVars", false)]
    [InlineData("InvokeUnifiedOpenPipe", true)] // Regression guard for a read request.
    public void Runtime_write_maps_flattened_item_evidence(string name, bool verified)
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        bool read = name == "InvokeUnifiedOpenPipe";
        var items = new[] { new { verified = true, writeAttempted = true, writeOutcomeKnown = true },
            new { verified, writeAttempted = true, writeOutcomeKnown = true } };
        object response = read ? new { ok = true, data = new { message = "BrowseTags" } } : new { ok = verified, data = new { items } };
        var body = Host.RuntimeToolContract.Map(name, response, read, true).Structured()!.AsObject();
        Assert.Equal(verified ? "succeeded" : "partial", (string?)body["meta"]!["outcome"]);
        var stages = WriteStages.For(name, body);
        if (read) Assert.Null(stages);
        else
        {
            Assert.NotNull(stages);
            Assert.Equal(verified ? StageState.Done : StageState.Partial, stages.Write);
            Assert.Equal(verified ? StageState.Done : StageState.NotDone, stages.Readback);
        }
    }

    [Theory, InlineData("changeActivationState"), InlineData("read")]
    public void Online_drive_maps_the_requested_action(string action)
    {
        const string name = "ManageOnlineDriveFunctions";
        bool write = action != "read";
        Check(name, new JsonObject { ["operationSuccess"] = true, ["action"] = action, ["mayHaveChanged"] = write },
            "verified", write, null, true, r => Host.DriveToolContract.Map(name, r, write, true));
    }

    [Theory, InlineData("createSnapshot"), InlineData("loadSnapshotAsActualValues"), InlineData("exportSnapshot")]
    public void Snapshot_uses_the_mapped_adapter_action(string action)
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        const string name = "ManagePlcDataBlockSnapshot";
        var evidence = new JsonObject { ["action"] = action, ["operationSuccess"] = true, ["readbackVerified"] = false };
        var body = Host.PlcToolContract.Map(name, new Host.ResponseMessage { Meta = evidence }, true, true).Structured()!.AsObject();
        Assert.Equal("succeeded", (string?)body["meta"]!["outcome"]);
        var stages = WriteStages.For(name, body);
        var conflicting = JsonSerializer.SerializeToElement(new { action = action == "createSnapshot" ? "exportSnapshot" : "createSnapshot" });
        Assert.True(JsonNode.DeepEquals(WriteStages.Stamp(body), WriteStages.Stamp(body, conflicting)));
        if (action == "exportSnapshot") Assert.Null(stages);
        else
        {
            Assert.NotNull(stages);
            Assert.Equal(StageState.Done, stages.Write);
            Assert.Equal(action == "createSnapshot" ? StageState.NotDone : StageState.NotApplicable, stages.Save);
        }
    }

    [Theory]
    [InlineData("createSnapshot", false, "not-done", "not-applicable")]
    [InlineData("loadSnapshotAsActualValues", false, "not-applicable", "not-done")]
    [InlineData("loadStartValuesAsActualValues", false, "not-applicable", "not-done")]
    [InlineData("read", false, null, null)]
    [InlineData("read", true, null, null)]
    [InlineData("exportSnapshot", false, null, null)]
    [InlineData("exportSnapshot", true, null, null)]
    [InlineData(null, false, null, null)]
    [InlineData(null, true, null, null)]
    public void Snapshot_without_adapter_action_uses_the_requested_action(string? action, bool failed, string? save, string? behavior)
    {
        const string name = "ManagePlcDataBlockSnapshot";
        using var fixture = new CatalogCallHarness("20");
        using var session = fixture.EnterSession();
        var declaration = fixture.Tools.Single(tool => tool.ProtocolTool.Name == name).ProtocolTool;
        var args = new JsonObject { ["dryRun"] = false };
        if (action != null) args["action"] = action;
        var result = failed ? Host.PlcToolContract.Failure(name, new IOException("Fixture I/O failure."), action == "exportSnapshot", true)
            : Host.McpServer.V4Reject(name, new Error("Unavailable.", new UnsupportedCapabilityDetails("20", name, "21")));
        var original = result.Structured()!.DeepClone();
        Assert.Null(original["data"]?["evidence"]?["action"]);
        var stamped = Host.McpServer.WithWriteStages(result, declaration, JsonSerializer.SerializeToElement(args)).Structured()!;
        Assert.True(JsonNode.DeepEquals(original["data"], stamped["data"]));
        Assert.True(JsonNode.DeepEquals(original["error"], stamped["error"]));
        var outcome = failed ? (action == "exportSnapshot" ? "unknown" : "read-failed") : "rejected-before-operation";
        Assert.Equal(outcome, (string?)stamped["meta"]!["outcome"]);
        if (save == null)
        {
            Assert.False(stamped["meta"]!.AsObject().ContainsKey("stages"));
            return;
        }
        Assert.Equal("UNSUPPORTED_CAPABILITY", (string?)stamped["error"]!["code"]);
        var expected = new { write = "not-done", readback = "not-done", compile = "not-applicable", save, download = "not-applicable", behavior };
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected), stamped["meta"]!["stages"]), stamped.ToJsonString());
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Watch_table_value_maps_the_row_comparison(bool verified)
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        const string name = "SetPlcWatchTableModifyValue";
        var evidence = new JsonObject { ["success"] = verified, ["readbackVerified"] = verified, ["mayHaveChanged"] = true };
        var body = Host.PlcToolContract.Map(name, new Host.ResponseMessage { Meta = evidence }, true, true).Structured()!.AsObject();
        Assert.Equal(verified ? "succeeded" : "unknown", (string?)body["meta"]!["outcome"]);
        Assert.Equal(verified ? StageState.Done : StageState.NotDone, WriteStages.For(name, body)?.Readback);
    }

    [Fact]
    public void Station_upload_maps_the_device_presence_check()
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        const string name = "UploadStationFromPlc";
        var reply = new Host.ResponseMessage { Meta = new JsonObject { ["uploadedStation"] = "PLC", ["operationSuccess"] = true } };
        var body = Host.RuntimeToolContract.Map(name, reply, false, true).Structured()!.AsObject();
        Assert.Equal("succeeded", (string?)body["meta"]!["outcome"]);
        Assert.Equal(StageState.Done, WriteStages.For(name, body)?.Readback);
    }

    [Theory, InlineData("disconnectServer", true), InlineData("commit", null), InlineData("read", null)]
    public void Multiuser_maps_server_changes_and_reads(string action, bool? verifiedAbsent)
    {
        const string name = "ManageMultiuserSession";
        bool writes = action != "read";
        Check(name, new JsonObject { ["action"] = action, ["operationSuccess"] = true, ["mayHaveChanged"] = writes },
            "verifiedAbsent", writes, verifiedAbsent, false, r => Host.SecurityToolContract.MapResult(name, r, !writes, false));
    }

    public static TheoryData<bool, bool?> Verification => new() {
        { true, true }, { true, null },
        // ManageHardwareObject, ManageNetworkDomain and ExchangeTestSuiteCase preview a write action. The other tools use a read action.
        { false, null }
    };

    private static void Check(string tool, JsonObject evidence, string flag, bool writes, bool? verified, bool nested,
        Func<Host.ResponseMessage, CallToolResult> map)
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        if (verified.HasValue) evidence[flag] = verified.Value;
        var body = map(new Host.ResponseMessage { Message = "Fixture", Meta = evidence }).Structured()!.AsObject();
        Assert.Equal("succeeded", (string?)body["meta"]!["outcome"]);
        Assert.Equal(writes ? "completed" : "read-only", (string?)body["meta"]!["execution"]);
        var data = body["data"]!.AsObject();
        Assert.Equal(verified, (bool?)(nested ? data["evidence"] : data)![flag]);
        var stages = WriteStages.For(tool, body);
        if (writes)
        {
            Assert.NotNull(stages);
            Assert.Equal(StageState.Done, stages.Write);
            Assert.Equal(verified == true ? StageState.Done : StageState.NotDone, stages.Readback);
        }
        else Assert.Null(stages);
    }

    [Theory, MemberData(nameof(Verification))]
    public void Plc_table_entries(bool writes, bool? verified)
    {
        // PlcWatchTables.cs:547-563, watch-table removal and fresh lookup.
        const string tool = "ManagePlcTableEntries";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = writes ? "deleteTable" : "read",
            ["dryRun"] = false, ["mayHaveChanged"] = writes, ["apiCallSuccess"] = true };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.PlcToolContract.Map(tool, r, writes, true));
    }

    [Theory, InlineData(true, true, "deleteSubnet"), InlineData(true, null, "deleteSubnet"), InlineData(false, null, "deleteSubnet")]
    [InlineData(true, true, "createSubnet")]
    public void Hardware_management(bool writes, bool? verified, string action)
    {
        // HardwareServices.cs:622-663, create verifies name/type and delete checks absence. The preview maps as read-only.
        const string tool = "ManageHardwareObject";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = action, ["dryRun"] = !writes, ["mayHaveChanged"] = writes };
        Check(tool, evidence, action == "createSubnet" ? "verified" : "verifiedAbsent", writes, verified, true,
            r => Host.HardwareContract.Map(tool, r, writes, true));
    }

    [Theory, MemberData(nameof(Verification)), InlineData(true, false)]
    public void Hardware_network_domain(bool writes, bool? verified)
    {
        // HardwareNetwork.cs:13-40, delete with a fresh composition. A preview uses the same action with readOnly=true.
        const string tool = "ManageNetworkDomain";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = "delete", ["dryRun"] = !writes,
            ["mayHaveChanged"] = writes, ["name"] = "Domain" };
        if (writes) evidence["writeReturned"] = true;
        Check(tool, evidence, "verifiedAbsent", writes, verified, false, r => Host.HardwareToolContract.MapResult(tool, r, !writes, true));
    }

    [Theory]
    [InlineData("delete", "countAfter", true), InlineData("deleteMappingRule", "ruleCountAfter", true)]
    [InlineData("delete", "countAfter", false), InlineData("deleteMappingRule", "ruleCountAfter", false)]
    public void Transfer_area_deletes_require_an_observed_count_for_readback(string action, string countKey, bool disposed)
    {
        var step = adaptertests::TiaMcp.Adapters.Contracts.Tests.WriteReadbackTests.DeleteTransferAreaWithCount(action, disposed);
        var reply = new Host.ResponseMessage { Message = step.Message, Meta = JsonSerializer.SerializeToNode(step.Meta)!.AsObject() };
        using var scope = Host.HardwareContract.UseRelease("21");
        var mapped = Host.HardwareToolContract.MapResult("ManageTransferArea", reply, false, true);
        var body = WriteStages.Stamp(mapped.Structured()!.AsObject());
        var meta = body["meta"]!;
        var data = body["data"]!.AsObject();
        Assert.Equal("succeeded", (string?)meta["outcome"]);
        Assert.Equal("done", (string?)meta["stages"]?["write"]);
        Assert.Equal(disposed ? "not-done" : "done", (string?)meta["stages"]?["readback"]);
        Assert.Equal(!disposed, data.ContainsKey("verifiedAbsent"));
        if (!disposed) Assert.True((bool?)data["verifiedAbsent"]);
        Assert.True(data.ContainsKey(countKey));
        Assert.Equal(disposed ? (int?)null : 0, (int?)data[countKey]);
        Assert.Equal(disposed, meta["warnings"]!.AsArray().Any(w => (string?)w?["details"]?["reason"] == "readback-failed"));
        if (disposed)
        {
            Assert.True((bool?)data["writeReturned"]);
            Assert.True((bool?)data["readbackFailed"]);
            Assert.Equal(countKey, (string?)data["phase"]);
            // The host redacts count errors in the public result. The adapter keeps the original diagnostic.
            var countError = Assert.IsType<string>(step.Meta[countKey + "Error"]);
            Assert.NotEmpty(countError);
            Assert.Equal(countError, step.Meta["nativeMessage"]);
            Assert.Equal(TiaMcp.Adapters.Contracts.ReadbackStep.Message, step.Message);
        }
    }

    [Theory, MemberData(nameof(Verification))]
    public void Drive_dcc_block(bool writes, bool? verified)
    {
        // DccAdapter.cs:318-356, exact block lookup after Delete.
        const string tool = "ManageDccBlock";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["chart"] = "Chart", ["action"] = writes ? "delete" : "read",
            ["dryRun"] = false, ["mayHaveChanged"] = writes };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.DriveToolContract.Map(tool, r, writes, true));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Security_certificate(bool writes, bool? verified)
    {
        // CertificateAdapter.cs:65,164-175, certificate deletion and refreshed lookup.
        const string tool = "ManagePlcCertificate";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = writes ? "delete" : "read",
            ["dryRun"] = false, ["mayHaveChanged"] = writes };
        Check(tool, evidence, "verifiedAbsent", writes, verified, false, r => Host.SecurityToolContract.MapResult(tool, r, !writes, false));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Optional_test_suite_exchange(bool writes, bool? verified)
    {
        // TestSuiteAdapter.cs:184-190,245-260, delete verifies presence again. The read-only form previews that action.
        const string tool = "ExchangeTestSuiteCase";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = "delete", ["category"] = "application",
            ["dryRun"] = !writes, ["mayHaveChanged"] = writes };
        if (verified == true) evidence["expectedPresenceVerified"] = true;
        Check(tool, evidence, "verifiedAbsent", writes, verified, false, r => Host.OptionalPackageContract.Map(tool, r, writes));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Classic_motion_axis(bool writes, bool? verified)
    {
        // PlcMotion.cs:117,207-227, deleteMapping confirms the alias is absent.
        const string tool = "ManageMotionAxis";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["objectPath"] = "Axis", ["action"] = writes ? "deleteMapping" : "read",
            ["mayHaveChanged"] = writes, ["dryRun"] = false };
        Check(tool, evidence, "verifiedAbsent", writes, verified, false, r => Host.ClassicMotionToolContract.Map(tool, r, !writes, true));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Engineering_opc_ua_interface(bool writes, bool? verified)
    {
        // PlcB5OpcUa.cs:138-149, fresh interface collection after Delete.
        const string tool = "ManageOpcUaInterface";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["dryRun"] = false, ["mayHaveChanged"] = writes,
            ["interfaceType"] = "ServerInterface", ["interfaceName"] = "Interface" };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.EngineeringToolContract.Map(tool, r, writes));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Unified_screen_item(bool writes, bool? verified)
    {
        // UnifiedScreenItemsAdapter.cs:125-130, delete followed by an exact item lookup.
        const string tool = "ManageUnifiedScreenItem";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = writes ? "delete" : "read",
            ["itemName"] = "Button", ["mayHaveChanged"] = writes, ["dryRun"] = false };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.UnifiedHmiContract.Map(tool, r, writes, true));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Unified_design_maps_property_readbacks(bool matches)
    {
        // UnifiedHmiAdapter.Design.cs:150-160 adds the path to a UnifiedUiModelLogic.VerifiedWrite row.
        const string tool = "ApplyUnifiedHmiScreenDesign";
        var row = new JsonObject { ["path"] = "Button", ["property"] = "Left", ["requested"] = 8, ["trySetResult"] = true,
            ["readback"] = matches ? 8 : 0, ["verified"] = matches };
        var evidence = new JsonObject { ["writeResults"] = new JsonArray(row), ["mayHaveChanged"] = true, ["operationSuccess"] = matches };
        using var scope = Host.HardwareContract.UseRelease("21");
        var body = Host.UnifiedHmiContract.Map(tool, new Host.ResponseMessage { Meta = evidence }, true, true).Structured()!.AsObject();
        Assert.True(JsonNode.DeepEquals(evidence["writeResults"], body["data"]!["evidence"]!["writeResults"]));
        Assert.Equal(matches ? StageState.Done : StageState.NotDone, WriteStages.For(tool, body)?.Readback);
    }

    [Theory, MemberData(nameof(Verification))]
    public void Hmi_exchange_tag_delete(bool writes, bool? verified)
    {
        // HmiTagDeletion.cs:26-35, preview observes existence. Execution deletes and checks absence.
        const string tool = "DeleteHmiTag";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["dryRun"] = !writes, ["mayHaveChanged"] = writes,
            ["exists"] = !writes, ["referencesChecked"] = false };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.HmiExchangeContract.Map(tool, r, writes, true));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Hmi_inspection_script_import(bool writes, bool? verified)
    {
        // UnifiedGlobalScriptEdit.cs:267-285, the script is exported again after Import.
        const string tool = "SetUnifiedGlobalScript";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["apiCallSuccess"] = true, ["importAttempted"] = writes,
            ["moduleName"] = "Module", ["mayHaveChanged"] = writes, ["dryRun"] = !writes };
        if (writes) evidence["importReturned"] = true;
        Check(tool, evidence, "verificationSuccess", writes, verified, false, r => Host.HmiInspectionContract.Map(tool, r, writes, true));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Library_type_delete(bool writes, bool? verified)
    {
        // LibraryService.Manage.cs:52-67, the preview stops before deletion and the fresh type lookup.
        const string tool = "ManageLibraryType";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = "delete", ["typePath"] = "Types/Pump",
            ["dryRun"] = !writes, ["mayHaveChanged"] = writes };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.LibraryToolContract.Map(tool, r, writes));
    }

    [Theory, InlineData("save"), InlineData("close")]
    public void Global_library_lifecycle_has_no_stages(string action)
    {
        // LibraryService.Global.cs:114-129, file-level actions on an open global library.
        const string tool = "ManageGlobalLibrary";
        var evidence = new JsonObject { ["action"] = action, ["libraryName"] = "Library", ["dryRun"] = false,
            ["operationSuccess"] = true, ["mayHaveChanged"] = true };
        using var scope = Host.HardwareContract.UseRelease("21");
        var body = Host.LibraryToolContract.Map(tool, new Host.ResponseMessage { Meta = evidence }, true).Structured()!.AsObject();
        Assert.Equal("succeeded", (string?)body["meta"]!["outcome"]);
        Assert.Equal("completed", (string?)body["meta"]!["execution"]);
        Assert.Null(WriteStages.For(tool, body));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Unified_runtime_settings(bool writes, bool? verified)
    {
        // UnifiedRuntimeSettingsAccess.cs:238-245,269-281, final pass over the requested fields after the last setter.
        const string tool = "SetUnifiedRuntimeSettings";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["apiCallSuccess"] = true, ["dryRun"] = !writes,
            ["proposed"] = new JsonObject { ["StartScreen"] = "Main" }, ["writeAttempted"] = writes, ["mayHaveChanged"] = writes };
        if (writes) evidence["readback"] = new JsonObject { ["StartScreen"] = new JsonObject { ["value"] = "Main" } };
        Check(tool, evidence, "verificationSuccess", writes, verified, false, r => Host.RuntimeToolContract.Map(tool, r, !writes, true));
    }
}
