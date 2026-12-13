using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol;
using Xunit;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

public sealed class CredentialParametersTests
{
    [Theory]
    [InlineData(true, true), InlineData(true, false)]
    [InlineData(false, true), InlineData(false, false)]
    public async Task Foundation_preserves_the_failure_text_on_both_legacy_replies(bool hasResponseMember, bool argument)
    {
        var definition = FoundationTools.Definitions.Single(d => d.Name == "OpenProject");
        if (!hasResponseMember) definition = definition with { ResponseMember = null };
        const string ioMessage = "Project file could not be read.";
        using var worker = new DirectoryImportRegressionTests.Worker((_, values) => {
            if (argument) EngineeringCredentialRules.ValidateUmacCredentials((string)values["umacUserName"]!,
                (string)values["umacPassword"]!, (string)values["umacUserType"]!);
            throw new IOException(ioMessage);
        });
        var tool = new FoundationTool(definition, worker);
        var request =
            new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                Name = definition.Name, Arguments = new Dictionary<string, JsonElement> {
                ["path"] = JsonSerializer.SerializeToElement("Fixture.ap21"), ["umacUserType"] = JsonSerializer.SerializeToElement("Project") } });
        string expected = argument ? "umacUserType applies together with umacUserName + umacPassword." : ioMessage;
        if (hasResponseMember)
        {
            var error = await Assert.ThrowsAsync<McpProtocolException>(() => tool.InvokeAsync(request).AsTask());
            Assert.Equal(argument ? McpErrorCode.InvalidParams : McpErrorCode.InternalError, error.ErrorCode);
            Assert.Equal(expected, error.Message);
        }
        else
        {
            var reply = await tool.InvokeAsync(request);
            Assert.True(reply.IsError);
            Assert.Equal(expected, Assert.IsType<TextContentBlock>(Assert.Single(reply.Content)).Text);
        }
    }

    // Regression guard for the bridge's existing evidence filter. This also passes on master.
    [Fact]
    public void Bridge_preserves_argument_privacy_and_the_IO_diagnostic()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        const string args = """{"action":"read","password":"fixture"}""";
        const string tool = "ManagePlcBlockWriteProtection";
        var refusal = Assert.Throws<ArgumentException>(() => EngineeringCredentialRules.ValidateBlockWritePassword("read", "fixture"));
        var rejected = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.TargetFailure(tool, refusal, false, args).Structured()!;
        Assert.Equal("The request argument was refused before operation.", (string?)rejected["error"]?["message"]);
        Assert.Equal("/password", (string?)rejected["error"]?["details"]?["parameter"]);
        Assert.Null(rejected["data"]!["evidence"]!["workerMessage"]);

        var io = new IOException("Fixture read failed.");
        var failed = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.TargetFailure(tool, io, true, args).Structured()!;
        Assert.Equal(io.Message, (string?)failed["data"]?["evidence"]?["workerMessage"]);
    }

    [Fact]
    public void Failed_precheck_redacts_sibling_passwords_in_both_diagnostic_fields()
    {
        const string name = "DownloadPlc";
        var args = new JsonObject { ["moduleAccessPassword"] = "workbench:module", ["password"] = Guid.NewGuid().ToString("N") };
        var card = PendingApproval.Create("foundation", "21", name, args.ToJsonString(), null, 30);
        var error = new JsonObject { ["code"] = "NATIVE_OPERATION_FAILED", ["message"] = "login " + args["password"], ["details"] = new JsonObject {
            ["nativeMessage"] = "device " + args["password"] } };
        Assert.True(card.WarnAboutCredentialPrecheck(args, new JsonObject { ["error"] = error }));
        Assert.Equal("login •••• device ••••", card.CredentialPrecheckMessage);
    }

    [Theory]
    [InlineData("INVALID_ARGUMENT", "/moduleAccessPassword", true)]
    [InlineData("PRECONDITION_FAILED", "moduleAccessPassword", true)]
    [InlineData("INVALID_ARGUMENT", "/password", false)]
    [InlineData("INVALID_ARGUMENT", "/targetIpAddress", false)]
    [InlineData("PRECONDITION_FAILED", "/targetIpAddress", false)]
    [InlineData("INVALID_ARGUMENT", "", false)]
    public void Only_fields_replaced_by_empty_credentials_can_explain_a_parameter_refusal(string code, string parameter, bool warning)
    {
        var args = new JsonObject { ["moduleAccessPassword"] = "workbench:module", ["password"] = "fixture-current" };
        var card = PendingApproval.Create("foundation", "21", "DownloadPlc", args.ToJsonString(), null, 30);
        var details = new JsonObject { ["parameter"] = parameter };
        var error = new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["details"] = details, ["message"] = "Fixture refusal." } };
        Assert.Equal(warning, card.WarnAboutCredentialPrecheck(args, error));
        details["parameters"] = new JsonArray("/moduleAccessPassword", "/targetIpAddress");
        Assert.False(card.WarnAboutCredentialPrecheck(args, error));
    }

    [Fact]
    public void Every_credential_pair_discloses_its_destination_on_the_approval_card()
    {
        var destinations = new Dictionary<string, string>
        {
            ["CompilePlcDiagnostics"] = "expectedProjectFile softwarePath scope scopePath unitName",
            ["CompilePlcSoftware"] = "expectedProjectFile softwarePath scope scopePath unitName",
            ["ConnectOnlinePlc"] = "ipAddress pgPcInterface rhTarget softwarePath userName userType",
            ["DownloadPlc"] = "expectedProjectFile pgPcInterface rhTarget softwarePath targetIpAddress",
            ["GetPlcBlockFingerprints"] = "pgPcInterface softwarePath targetIpAddress",
            ["GetPlcWebVars"] = "host username",
            ["GetPlcWebDiagnostics"] = "host username",
            ["WritePlcWebVars"] = "host username",
            ["SetPlcWebOperatingMode"] = "host username",
            ["ManageCfcChartProtection"] = "softwarePath chartName",
            ["ManageDeviceUsers"] = "devicePath family itemPath userName newName",
            ["ManageDriveSecurity"] = "devicePath itemPath driveObjectIndex driveObjectNumber",
            ["ManageHardwareUtilities"] = "devicePath filePath itemPath typeIdentifier",
            ["ManagePlcBlockProtection"] = "blockPath softwarePath",
            ["ManagePlcBlockWriteProtection"] = "blockPath softwarePath unitKind unitName",
            ["ManagePlcCertificate"] = "assignment assignmentItemPath certificateId devicePath filePath itemPath",
            ["ManagePlcProtection"] = "devicePath itemPath",
            ["ManagePlcSafety"] = "mainSafetyBlockPath mainSafetyInstanceDbPath runtimeGroup softwarePath",
            ["ManageProjectUserManagement"] = "devicePath group itemPath name rightName roleName",
            ["ManageSinumerikArchive"] = "devicePath filePath itemPath modifiedDevicePath modifiedItemPath",
            ["ManageTeamcenterConnection"] = "applicationId group hostUrl instance loginUrl role userName",
            ["ManageUmcUsers"] = "kind name newName roleName serverUserName",
            ["OpenProject"] = "path expectedProjectFile umacUserName umacUserType openMode",
            ["RetrieveProjectArchive"] = "archivePath destinationDirectory umacUserName umacUserType",
            ["UploadDeviceParameters"] = "devicePath itemPath pgPcInterface targetIpAddress",
            ["UploadStationFromPlc"] = "pgPcInterface targetIpAddress",
        };
        Assert.Equal(CredentialParameters.Pairs.Select(pair => pair.Tool).Distinct().Order(), destinations.Keys.Order());
        foreach (var (tool, credential) in CredentialParameters.Pairs)
        {
            var args = new JsonObject { [credential] = "workbench:fixture" };
            foreach (string key in destinations[tool].Split(' ')) args[key] = "fixture-" + key;
            var card = PendingApproval.Create("foundation", "21", tool, args.ToJsonString(), null, 30);
            string target = Assert.Single(card.Operations).Target;
            foreach (string key in destinations[tool].Split(' ')) Assert.Contains(key + "=", target);
            Assert.False(string.IsNullOrEmpty(card.CredentialTargetId));
        }
    }

    [Fact]
    public void Table_contains_the_reviewed_pairs_and_all_eight_field_names()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["password"] = ["CompilePlcDiagnostics", "CompilePlcSoftware", "ConnectOnlinePlc", "DownloadPlc", "GetPlcBlockFingerprints",
                "UploadStationFromPlc", "UploadDeviceParameters", "ManagePlcBlockProtection", "ManagePlcBlockWriteProtection", "ManagePlcCertificate",
                "ManagePlcProtection", "ManageDeviceUsers", "ManageProjectUserManagement", "ManagePlcSafety", "ManageHardwareUtilities",
                "ManageDriveSecurity", "ManageTeamcenterConnection", "ManageSinumerikArchive", "GetPlcWebVars", "WritePlcWebVars",
                "GetPlcWebDiagnostics", "SetPlcWebOperatingMode"],
            ["moduleAccessPassword"] = ["DownloadPlc"], ["blockBindingPassword"] = ["DownloadPlc"], ["masterSecretPassword"] = ["DownloadPlc"],
            ["umacPassword"] = ["OpenProject", "RetrieveProjectArchive"], ["currentPassword"] = ["ManageCfcChartProtection"],
            ["newPassword"] = ["ManagePlcBlockWriteProtection", "ManagePlcProtection"], ["serverPassword"] = ["ManageUmcUsers"]
        };
        Assert.Equal(expected.SelectMany(field => field.Value.Select(tool => (tool, field.Key))).Order(), CredentialParameters.Pairs.Order());
        Assert.Equal(expected.Keys.Order(), CredentialParameters.Names.Order());
        foreach (var tool in expected.Values.SelectMany(tools => tools).Distinct().Append("OtherTool"))
            foreach (var field in expected.Keys.Append("otherField"))
                Assert.Equal(expected.TryGetValue(field, out var tools) && tools.Contains(tool), CredentialParameters.IsCredential(tool, field));
    }

    [Theory, InlineData("CallTool"), InlineData("PreviewToolCall")]
    public void Forwarded_names_keep_the_field_pointer_and_ignore_ordinary_data(string wrapper)
    {
        string name = "0_." + new string('a', 60) + "-";
        var args = JsonSerializer.SerializeToElement(new { name = "GetPlcWebVars", arguments = new { password = "workbench:" + name, text = "workbench:?" } });
        Assert.Equal(("/arguments/password", name), Assert.Single(CredentialParameters.References(wrapper, args)));
    }

    [Theory, InlineData(""), InlineData(".abc"), InlineData("x/y"), InlineData("x\n"), InlineData("密码"), InlineData("too-long")]
    public void Malformed_reference_refuses_only_a_credential_field(string name)
    {
        if (name == "too-long") name = new string('x', 65);
        var args = JsonSerializer.SerializeToElement(new { password = "workbench:" + name });
        var error = Assert.Throws<ArgumentException>(() => CredentialParameters.References("DownloadPlc", args));
        Assert.Equal("/password", error.ParamName);
        Assert.Empty(CredentialParameters.References("OtherTool", args));
    }

    [Theory, InlineData("PreviewToolBatch"), InlineData("RunReadOnlyToolBatch")]
    public async Task Batch_refuses_at_the_original_operation_pointer(string batch)
    {
        var args = JsonSerializer.SerializeToElement(new { operations = new[] {
            new { name = "OtherTool", arguments = new { password = "workbench:admin" } },
            new { name = "DownloadPlc", arguments = new { password = "workbench:admin" } } } });
        var error = Assert.Throws<ArgumentException>(() => CredentialParameters.References(batch, args));
        Assert.Equal("/operations/1/arguments/password", error.ParamName);
        Assert.Contains("call the tool directly", error.Message);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", approvalWait: (_, _, _) =>
            throw new InvalidOperationException("Batch admission must precede credential approval."));
        var body = (await fixture.Call(batch, args)).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("/operations/1/arguments/password", (string?)body["error"]?["details"]?["parameter"]);
        Assert.Equal(0, fixture.Worker.Calls);
        var vault = HostBehavior.RemovedVaultReference("DownloadPlc", JsonSerializer.SerializeToElement(new { password = "vault:old" }));
        Assert.Equal("vault references were removed (ADR 0035); pass the credential directly", vault?.Message);
    }

    [Fact]
    public async Task Approval_pipe_frames_bind_requested_names_and_keep_values_off_the_request()
    {
        var request = PendingApproval.Create("host", "21", "DownloadPlc",
            """{"password":"workbench:admin","moduleAccessPassword":"workbench:admin","masterSecretPassword":"workbench:other"}""", null, 120);
        using var stream = new MemoryStream();
        await ApprovalFrames.Write(stream, request, default);
        stream.Position = 0;
        var read = await ApprovalFrames.Read<PendingApproval>(stream, default);
        read.Validate();
        Assert.Equal(new[] { "admin", "other" }, read.CredentialReferences);
        var decision = new ApprovalDecision { RequestId = read.RequestId, PlanHash = read.PlanHash,
            ArgumentDigest = read.ArgumentDigest, Decision = "granted" };
        Assert.False(decision.Matches(read));
        decision.Credentials = new() { ["admin"] = "a", ["wrong"] = "b" };
        Assert.False(decision.Matches(read));
        decision.Credentials.Remove("wrong");
        Assert.False(decision.Matches(read));
        decision.Credentials["other"] = new string('b', 1025);
        Assert.False(decision.Matches(read));
        decision.Credentials["other"] = "";
        Assert.False(decision.Matches(read));
        decision.Credentials["other"] = new string('b', 1024);
        stream.SetLength(0);
        await ApprovalFrames.Write(stream, decision, default);
        stream.Position = 0;
        Assert.True((await ApprovalFrames.Read<ApprovalDecision>(stream, default)).Matches(read));
        decision.Credentials["extra"] = "c";
        Assert.False(decision.Matches(read));
        decision.Credentials.Remove("extra");
        decision.Decision = "denied";
        Assert.False(decision.Matches(read));
        read.CredentialReferences = null;
        Assert.False(decision.Matches(read));
        decision.Decision = "granted";
        Assert.False(decision.Matches(read));
        decision.Credentials = null;
        Assert.True(decision.Matches(read));
    }

    [Theory, InlineData("duplicate"), InlineData("32"), InlineData("invalid")]
    public void Request_refuses_invalid_reference_lists(string kind)
    {
        var request = PendingApproval.Create("host", "21", "GetPlcWebVars", "{}", null, 120);
        request.CredentialReferences = kind switch { "duplicate" => ["x", "x"], "32" => Enumerable.Range(0, 32).Select(i => i.ToString()).ToArray(),
            _ => ["bad!"] };
        Assert.Throws<InvalidDataException>(request.Validate);
    }

    [Fact]
    public async Task Duplicate_credential_keys_in_a_granted_decision_are_refused()
    {
        using var json = JsonDocument.Parse("""
            {"Version":1,"RequestId":"request","PlanHash":"plan","ArgumentDigest":"digest","Decision":"granted","Credentials":{"x":"one","x":"two"}}
            """);
        using var stream = new MemoryStream();
        await ApprovalFrames.Write(stream, json.RootElement, default);
        stream.Position = 0;
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ApprovalFrames.Read<ApprovalDecision>(stream, default));
        Assert.Equal("Duplicate Workbench credential name.", error.Message);
    }

    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record LegacyRequest(int Version, string Kind, string? Outcome, string RequestId, string Host, string ReleaseKey,
        string Tool, string Risk, string RiskAction, bool OverwritesExisting, string PlanHash, string ArgumentDigest, string ProjectIdentity,
        string ParametersJson, ApprovalAction[] Operations, int TimeoutSeconds, DateTimeOffset Deadline, string? PlanJson, string? Actor,
        string? OperatorCallId);

    [Fact]
    public async Task A_reader_without_credential_references_accepts_ordinary_requests_and_refuses_reference_requests()
    {
        using var stream = new MemoryStream();
        var plain = PendingApproval.Create("host", "21", "GetPlcWebVars", "{}", null, 120);
        await ApprovalFrames.Write(stream, plain, default);
        stream.Position = 0;
        Assert.Equal(plain.RequestId, (await ApprovalFrames.Read<LegacyRequest>(stream, default)).RequestId);
        var withReference = PendingApproval.Create("host", "21", "GetPlcWebVars", """{"password":"workbench:x"}""", null, 120);
        stream.SetLength(0);
        await ApprovalFrames.Write(stream, withReference, default);
        stream.Position = 0;
        var error = await Assert.ThrowsAsync<JsonException>(() => ApprovalFrames.Read<LegacyRequest>(stream, default));
        Assert.Contains("CredentialReferences", error.Message);
    }

    [Fact]
    public async Task Optional_members_do_not_admit_unknown_fields_on_either_frame()
    {
        var request = PendingApproval.Create("host", "21", "GetPlcWebVars", """{"password":"workbench:x"}""", null, 120);
        Assert.NotNull(request.CredentialReferences);
        async Task Refuses<T>(T frame)
        {
            var json = JsonSerializer.SerializeToNode(frame)!.AsObject();
            json["Unexpected"] = true;
            using var stream = new MemoryStream();
            await ApprovalFrames.Write(stream, json, default);
            stream.Position = 0;
            await Assert.ThrowsAsync<JsonException>(() => ApprovalFrames.Read<T>(stream, default));
        }
        await Refuses(request);
        await Refuses(new ApprovalDecision());
    }
}
