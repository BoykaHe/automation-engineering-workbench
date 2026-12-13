extern alias adaptertests;

using TiaMcp.Core.Security;
using TiaMcp.Tests.Shared;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.FoundationHost;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Settings;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using Xunit;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

public sealed class ApprovalOperationTests
{
    [Theory]
    [InlineData("ManageDeviceUsers", "create", "password")]
    [InlineData("ManageDeviceUsers", "setPassword", "password")]
    [InlineData("ManageDriveSecurity", "activateEncryption", "password")]
    [InlineData("ManageDriveSecurity", "deactivateEncryption", "password")]
    [InlineData("ManageTeamcenterConnection", "connect", "password")]
    [InlineData("ManagePlcProtection", "setAccessPassword", "password")]
    [InlineData("ManagePlcProtection", "protectMasterSecret", "password")]
    [InlineData("ManagePlcProtection", "changeMasterSecret", "password")]
    [InlineData("ManagePlcProtection", "changeMasterSecret", "newPassword")]
    public async Task Required_password_distinguishes_a_preview_reference_from_empty_input(string name, string action, string field)
    {
        using var fixture = new CatalogCallHarness("21");
        var tool = fixture.Tools.Single(t => t.ProtocolTool.Name == name);
        await foreach (var (operation, args) in fixture.Bind(tool))
        {
            if (operation != action) continue;
            if (action == "changeMasterSecret") args[field == "password" ? "newPassword" : "password"] = "fixture-other-password";
            args[field] = "workbench:" + new string('a', 64);
            var input = new InputSchema(tool.ProtocolTool.InputSchema);
            Assert.Null(input.Validate(JsonSerializer.SerializeToElement(args), "arguments"));
            var preview = await ToolHintOnceTests.Invoke(tool, args);
            AssertPreviewWarning(preview);
            Assert.Equal("PRECONDITION_FAILED", (string?)preview["error"]?["code"]);
            Assert.Equal("/" + field, (string?)preview["error"]?["details"]?["parameter"]);
            Assert.Equal("workbench-credential-required", (string?)preview["error"]?["details"]?["condition"]);
            Assert.Equal("The Workbench credential is resolved at dispatch.", (string?)preview["error"]?["message"]);
            args[field] = "";
            var plain = await ToolHintOnceTests.Invoke(tool, args);
            Assert.Equal("INVALID_ARGUMENT", (string?)plain["error"]?["code"]);
            return;
        }
        Assert.Fail($"Missing maintained example for {name}/{action}.");
    }

    [Theory]
    [InlineData("ManagePlcBlockProtection", "protect", "password")]
    [InlineData("ManagePlcSafety", "setPassword", "password")]
    [InlineData("ManageCfcChartProtection", "remove", "currentPassword")]
    [InlineData("ManagePlcBlockWriteProtection", "change", "password")]
    [InlineData("ManagePlcBlockWriteProtection", "change", "newPassword")]
    [InlineData("ManageProjectUserManagement", "createUser", "password")]
    [InlineData("ManageUmcUsers", "checkConsistency", "serverPassword")]
    [InlineData("OpenProject", "", "umacPassword")]
    [InlineData("RetrieveProjectArchive", "", "umacPassword")]
    [InlineData("ConnectOnlinePlc", "", "password")]
    public void Required_credential_validators_identify_the_unresolved_preview_field(string name, string action, string field)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var args = new JsonObject { ["action"] = action, [field] = "workbench:operator" };
        var input = JsonSerializer.SerializeToElement(args);
        Assert.Null(TiaMcp.ToolPipeline.ModelContextProtocol.CredentialScope.Resolve(name, input, true, out var fields, out var previewed));
        Assert.True(previewed);
        var value = fields![field];
        Assert.Equal("", value);
        var refusal = Assert.Throws<ArgumentException>(() =>
        {
            switch (name)
            {
                case "ManagePlcBlockProtection": TiaMcp.Logic.Siemens.PlcBlockServicesLogic.ValidateProtectionRequest(action, value, false, true); break;
                case "ManagePlcSafety": SafetyPolicy.ValidatePassword(action, value); break;
                case "ManageCfcChartProtection": TiaMcp.Logic.Siemens.CfcLogic.ValidateProtectionRequest(action, "Chart", value, "", true); break;
                case "ManagePlcBlockWriteProtection":
                    TiaMcp.Logic.Siemens.SoftwareUnitDeepLogic.ValidateWriteProtectionRequest(action, field == "password" ? value : "current",
                        field == "newPassword" ? value : "next", false, true); break;
                case "ManageProjectUserManagement":
                    TiaMcp.ToolPipeline.Siemens.ProjectSecurityLogic.ValidateUserManagement(action, "user", value, "", "", "", "[]"); break;
                case "ManageUmcUsers":
                    TiaMcp.ToolPipeline.Siemens.SecurityDeepLogic.ValidateUmcRequest("server", action, "", "", "", "operator", value, false, true);
                    break;
                case "ConnectOnlinePlc": TiaMcp.Adapters.Contracts.EngineeringCredentialRules.ValidateOnlineCredentials("operator", value, ""); break;
                default: TiaMcp.Adapters.Contracts.EngineeringCredentialRules.ValidateUmacCredentials("operator", value, ""); break;
            }
        });
        Assert.Equal(field, refusal.ParamName);
        var failure = McpServer.TargetFailure(name, refusal, false, args.ToJsonString());
        var body = TiaMcp.ToolPipeline.ModelContextProtocol.CredentialScope.Finish(failure, previewed, fields.Keys).Structured();
        AssertPreviewWarning(body);
        Assert.Equal("PRECONDITION_FAILED", (string?)body!["error"]?["code"]);
        Assert.Equal("workbench-credential-required", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal("/" + field, (string?)body["error"]?["details"]?["parameter"]);
        Assert.Equal("The Workbench credential is resolved at dispatch.", (string?)body["error"]?["message"]);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Disconnect_rejects_a_password_reference_before_requesting_approval(bool dryRun)
    {
        int cards = 0;
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", approvalWait: (card, _, _) =>
        {
            cards++;
            return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        });
        var result = await fixture.Call("ManageTeamcenterConnection", new { action = "disconnect", password = "workbench:operator", dryRun });
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()?["error"]?["code"]);
        Assert.Equal("/password", (string?)result.Structured()?["error"]?["details"]?["parameter"]);
        Assert.Equal("password applies to connect / connectSso only.", (string?)result.Structured()?["error"]?["message"]);
        Assert.Equal(0, cards);
    }

    [Fact]
    public void Read_with_only_a_new_block_password_retains_the_read_refusal()
    {
        var refusal = Assert.Throws<ArgumentException>(() =>
            TiaMcp.Logic.Siemens.SoftwareUnitDeepLogic.ValidateWriteProtectionRequest("read", "", "fixture", false, true));
        Assert.Equal("newPassword", refusal.ParamName);
        Assert.Equal("read takes no password.", TiaMcp.Adapters.Contracts.ArgumentRefusal.Message(refusal));
    }

    [Fact]
    public void Plain_teamcenter_password_uses_the_existing_logic_refusal_and_identifies_the_field()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var service = new TiaMcp.ToolPipeline.Siemens.Services.TeamcenterPortService((_, _) => throw new Xunit.Sdk.XunitException("Dispatched."),
            () => "fixture");
        var tool = new TiaMcp.ToolPipeline.ModelContextProtocol.TeamcenterTools(service);
        var reply = tool.ManageTeamcenterConnection("disconnect", password: "fixture").Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)reply["error"]?["code"]);
        Assert.Equal("/password", (string?)reply["error"]?["details"]?["parameter"]);
        Assert.Equal("Input does not satisfy the declared contract.", (string?)reply["error"]?["message"]);
    }

    [Fact]
    public void Device_user_password_refusal_survives_the_security_port_round_trip()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var service = new TiaMcp.ToolPipeline.Siemens.Services.DeviceUserPortService((operation, args) =>
        {
            Assert.Equal("project-security.ExecuteDeviceUsers", operation);
            var request = args["request"]!.Deserialize<TiaMcp.Adapters.Contracts.DeviceUserRequest>()!;
            return JsonSerializer.SerializeToNode(adaptertests::SecurityPortTests.ExecuteDeviceUsers(request));
        }, () => true, () => "fixture");
        var response = service.ManageDeviceUsers("[\"PLC\"]", "[\"CPU\"]", "webserver", "setPassword", "Operator", password: "");
        var reply = TiaMcp.ToolPipeline.ModelContextProtocol.HardwareToolContract.MapResult("ManageDeviceUsers", response,
            readOnly: true, current: true).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)reply["error"]?["code"]);
        Assert.Equal("/password", (string?)reply["error"]?["details"]?["parameter"]);
        Assert.Equal("password must be 1-128 characters (never echoed).", (string?)reply["error"]?["message"]);
    }

    [Theory, InlineData(null), InlineData(false), InlineData(true)]
    public void RestartOpennessWorker_requires_approval_only_for_a_confirmed_restart(bool? confirm)
    {
        var args = new JsonObject();
        if (confirm.HasValue) args["confirmRestart"] = confirm.Value;
        var candidate = HostBehavior.ApprovalWriteCandidate("RestartOpennessWorker", args, McpServer.IsWriteTool("RestartOpennessWorker"),
            hasDryRun: false, defaultPreview: false);
        Assert.Equal(confirm == true, candidate.HasValue);
    }

    [Theory, InlineData("true"), InlineData(1), InlineData(null)]
    public void RestartOpennessWorker_requires_offline_write_approval_for_non_boolean_confirmation(object? confirm)
    {
        var args = new JsonObject { ["confirmRestart"] = JsonSerializer.SerializeToNode(confirm) };
        var candidate = HostBehavior.ApprovalWriteCandidate("RestartOpennessWorker", args, McpServer.IsWriteTool("RestartOpennessWorker"),
            hasDryRun: false, defaultPreview: false);
        Assert.Equal(WriteApprovalOperation.OfflineWrite, candidate);
    }

    [Fact]
    public async Task Credential_on_a_read_without_dry_run_requires_approval_only()
    {
        var args = new JsonObject { ["password"] = "workbench:plc-admin" };
        var candidate = HostBehavior.ApprovalWriteCandidate("GetPlcWebVars", args, false, false, true);
        Assert.Equal(WriteApprovalOperation.WorkbenchCredential, candidate);
        Assert.True(HostBehavior.ApprovalRequired(false, "GetPlcWebVars", args, candidate));
        Assert.False(HostBehavior.ApprovalWrite("GetPlcWebVars", args, false, false, true));
        Assert.True(WriteApprovalOperation.WorkbenchCredential.AlwaysConfirmed());
        using var targets = new OnlineTargetSettingsScope(null);
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        int decisions = 0;
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var previousWait = McpServer.ApprovalWaitOverrideForTests;
        McpServer.ApprovalWaitOverrideForTests = (pending, settings, _) =>
        {
            Assert.True(settings.Enabled);
            Assert.Equal("GetPlcWebVars", pending.Tool);
            Assert.Equal(new[] { "plc-admin" }, pending.CredentialReferences);
            decisions++;
            return Task.FromResult(new ApprovalOutcome(pending, false, "denied"));
        };
        using var session = fixture.EnterSession();
        var original = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        try
        {
            new ApprovalSettings(false, 30).Save(ApprovalSettings.SettingsPath);
            var input = new { host = "127.0.0.1:8443", username = "fixture", password = "workbench:plc-admin", vars = new[] { "Tag_1" } };
            foreach (string entry in new[] { "GetPlcWebVars", "CallTool" })
            {
                var call = entry == "CallTool" ? new { name = "GetPlcWebVars", arguments = input } : (object)input;
                var reply = (await fixture.Call(entry, call)).Structured();
                Assert.Equal("CONFIRMATION_REQUIRED", (string?)reply?["error"]?["code"]);
                Assert.Equal("denied", (string?)reply?["error"]?["details"]?["reason"]);
            }
            Assert.Equal(2, decisions);
            Assert.Equal(0, channels.Calls);
            Assert.Equal(0, fixture.Worker.Calls);
        }
        finally { McpServer.ApprovalWaitOverrideForTests = previousWait; original.Save(ApprovalSettings.SettingsPath); }
        args["dryRun"] = true;
        Assert.Null(HostBehavior.ApprovalWriteCandidate("DownloadPlc", args, true, true, true));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Foundation_and_web_reads_refuse_an_incomplete_grant_before_dispatch(bool enabled)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var original = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        var previousWait = McpServer.ApprovalWaitOverrideForTests;
        try
        {
            new ApprovalSettings(enabled, 30).Save(ApprovalSettings.SettingsPath);
            var reads = new (string Tool, object Args)[] {
                ("GetPlcBlockFingerprints", new { softwarePath = "PLC", targetIpAddress = "127.0.0.1", password = "workbench:admin", dryRun = false }),
                ("GetPlcWebVars", new { host = "127.0.0.1:8443", username = "fixture", password = "workbench:admin", vars = new[] { "Tag_1" } }) };
            foreach (var read in reads)
                foreach (bool forwarded in new[] { false, true })
                {
                    var waiting = new TaskCompletionSource<PendingApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var decision = new TaskCompletionSource<ApprovalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                    McpServer.ApprovalWaitOverrideForTests = (pending, settings, _) =>
                    {
                        Assert.True(settings.Enabled);
                        waiting.SetResult(pending);
                        return decision.Task.WaitAsync(TestDeadlines.Hang);
                    };
                    var call = Task.Run(() => fixture.Call(forwarded ? "CallTool" : read.Tool,
                        forwarded ? new { name = read.Tool, arguments = read.Args } : read.Args));
                    var first = await Task.WhenAny(call, waiting.Task).WaitAsync(TestDeadlines.Hang);
                    Assert.True(first == waiting.Task, first == call ? (await call).Structured()?.ToJsonString() : null);
                    var pending = await waiting.Task;
                    Assert.Equal(read.Tool, pending.Tool);
                    Assert.Equal(new[] { "admin" }, pending.CredentialReferences);
                    Assert.False(call.IsCompleted);
                    Assert.Equal(0, fixture.Worker.Calls);
                    Assert.Equal(0, channels.Calls);
                    decision.SetResult(new ApprovalOutcome(pending, false, null, credentials: new() { ["other"] = "fixture-value" }));
                    AssertCredentialRefusal((await call).Structured());
                    Assert.Equal(0, fixture.Worker.Calls);
                    Assert.Equal(0, channels.Calls);
                }
        }
        finally { McpServer.ApprovalWaitOverrideForTests = previousWait; original.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory]
    [InlineData("GetPlcWebVars", "ignoreCertificateErrors")]
    [InlineData("ConnectOnlinePlc", "allowNonTlsLogin")]
    [InlineData("DownloadPlc", "trustDeviceCertificate")]
    [InlineData("UploadStationFromPlc", "allowNonTlsLogin")]
    [InlineData("GetPlcBlockFingerprints", "trustDeviceCertificate")]
    [InlineData("UploadDeviceParameters", "allowNonTlsLogin")]
    public void Credential_target_and_warning_track_enabled_transport_overrides(string tool, string flag)
    {
        var args = new JsonObject { ["password"] = "workbench:plc" };
        PendingApproval Card() => PendingApproval.Create("foundation", "21", tool, args.ToJsonString(), null, 30);
        var defaults = Card();
        args[flag] = false;
        Assert.Equal(defaults.CredentialTargetId, Card().CredentialTargetId);
        Assert.Null(Card().CredentialTransportFlags);
        args[flag] = true;
        var weaker = Card();
        Assert.NotEqual(defaults.CredentialTargetId, weaker.CredentialTargetId);
        Assert.Equal(new[] { flag }, weaker.CredentialTransportFlags);
        args.Remove("password");
        Assert.Null(Card().CredentialTransportFlags);
    }

    [Fact]
    public void Credential_target_is_specific_to_the_protection_action_and_access_level()
    {
        var args = new JsonObject { ["password"] = "workbench:plc", ["action"] = "setAccessPassword", ["accessLevel"] = "ReadAccess" };
        string? Slot() => PendingApproval.Create("foundation", "21", "ManagePlcProtection", args.ToJsonString(), null, 30).CredentialTargetId;
        var original = Slot();
        Assert.NotNull(original);
        Assert.Equal(original, Slot());
        args["accessLevel"] = "FullAccess";
        Assert.NotEqual(original, Slot());
        args["accessLevel"] = "ReadAccess";
        args["action"] = "setAccessLevel";
        Assert.NotEqual(original, Slot());
    }

    [Fact]
    public async Task Foundation_invalid_noncredential_field_refuses_before_approval()
    {
        using var worker = new CompileWorker("", refusePreview: true, parameter: "softwarePath");
        int waits = 0;
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: (card, _, _) =>
        {
            waits++;
            return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        });
        using var session = fixture.EnterSession();
        var result = await fixture.Call("CompilePlcSoftware", new { softwarePath = "PLC", password = "workbench:compile", dryRun = false,
            confirm = true, expectedProjectFile = "C:/Fixture.ap21" });
        Assert.True(worker.PreviewEmpty);
        Assert.Equal(0, waits);
        Assert.False(worker.Received);
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()?["error"]?["code"]);
        Assert.Equal("/softwarePath", (string?)result.Structured()?["error"]?["details"]?["parameter"]);
        Assert.Contains(result.Structured()!["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "APPROVAL_PRECHECK_REFUSED");
    }

    [Fact]
    public async Task Foundation_web_write_opens_approval_after_a_failed_login_then_verifies_the_write()
    {
        string secret = Guid.NewGuid().ToString("N");
        var passwords = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        await using var web = new LoopbackWebApi(false) { AcceptPassword = value => { passwords.Enqueue(value); return value == secret; } };
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var previous = McpServer.ApprovalWaitOverrideForTests;
        int grants = 0;
        McpServer.ApprovalWaitOverrideForTests = (card, _, _) =>
        {
            Assert.Equal(new[] { "web" }, card.CredentialReferences);
            Assert.Contains("S7 Web API error: UnauthorizedAccessException", card.CredentialPrecheckMessage);
            Assert.Equal(new[] { "Api.Login" }, web.Methods.ToArray());
            grants++;
            return Task.FromResult(new ApprovalOutcome(card, false, null, credentials: new() { ["web"] = secret }));
        };
        try
        {
            var args = new { host = web.Host, username = "fixture", password = "workbench:web", dryRun = false, confirmWrite = true,
                writes = new[] { new { name = "Tag", value = 1 } } };
            var result = await fixture.Call("WritePlcWebVars", args);
            Assert.True((bool?)result.Structured()?["ok"], CredentialStatus(result));
            Assert.Equal(1, grants);
            Assert.True(passwords.SequenceEqual(new[] { "", secret }));
            Assert.Equal(new[] { "Api.Login", "Api.Login", "PlcProgram.Read", "PlcProgram.Write", "PlcProgram.Read" }, web.Methods.ToArray());
            Assert.False(JsonSerializer.Serialize(result).Contains(secret, StringComparison.Ordinal));
        }
        finally { McpServer.ApprovalWaitOverrideForTests = previous; }
    }

    [Fact]
    public async Task Foundation_web_read_uses_the_granted_password_and_scrubs_the_read_value()
    {
        string secret = Guid.NewGuid().ToString("N");
        await using var web = new LoopbackWebApi(false) { ReadValue = JsonValue.Create(secret)!, AcceptPassword = value => value == secret };
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var previous = McpServer.ApprovalWaitOverrideForTests;
        int grants = 0;
        McpServer.ApprovalWaitOverrideForTests = (pending, _, _) =>
        {
            Assert.Equal(new[] { "web" }, pending.CredentialReferences);
            grants++;
            return Task.FromResult(new ApprovalOutcome(pending, false, null, credentials: new() { ["web"] = secret }));
        };
        try
        {
            var args = new { host = web.Host, username = "fixture", password = "workbench:web", vars = new[] { "Tag" } };
            var result = await fixture.Call("GetPlcWebVars", args);
            Assert.True((bool?)result.Structured()?["ok"], CredentialStatus(result));
            Assert.Equal(1, grants);
            Assert.Equal(new[] { "Api.Login", "PlcProgram.Read" }, web.Methods.ToArray());
            Assert.True((string?)result.Structured()?["data"]?["items"]?[0]?["value"] == "••••");
            Assert.False(JsonSerializer.Serialize(result).Contains(secret, StringComparison.Ordinal));
        }
        finally { McpServer.ApprovalWaitOverrideForTests = previous; }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Adapted_foundation_dispatch_receives_the_grant_and_scrubs_its_echo(bool enabled)
    {
        const string name = "ManageUmcUsers";
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var declaration = FamilyToolContract.Create(worker, "21").Single(tool => tool.ProtocolTool.Name == name).ProtocolTool;
        string value = Guid.NewGuid().ToString("N");
        var dispatch = new CountingTool(declaration, value);
        int grants = 0;
        var boundary = new FoundationV4Tool(dispatch, "21", () => new ApprovalSettings(enabled), (card, settings, _) =>
        {
            Assert.True(settings.Enabled);
            Assert.Equal(new[] { "umc" }, card.CredentialReferences);
            grants++;
            return Task.FromResult(new ApprovalOutcome(card, false, null, credentials: new() { ["umc"] = value }));
        });
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", replacementTool: boundary);
        var result = await fixture.Call(name, new { kind = "server", action = "checkConsistency", dryRun = false,
            serverUserName = "operator", serverPassword = "workbench:umc" });
        Assert.True((bool?)result.Structured()?["ok"], CredentialStatus(result));
        Assert.True(dispatch.Matched);
        Assert.True((string?)result.Structured()?["data"]?["echo"] == "••••");
        Assert.False(JsonSerializer.Serialize(result).Contains(value, StringComparison.Ordinal));
        Assert.Equal(1, grants);
        Assert.Equal(1, dispatch.Calls);
    }

    [Theory, InlineData(false, false), InlineData(true, false), InlineData(true, true)]
    public async Task Compile_worker_echo_is_scrubbed_before_the_reply_journal_and_audit(bool forwarded, bool refusePreview)
    {
        const string name = "CompilePlcSoftware";
        const string reference = "workbench:compile";
        string value = Guid.NewGuid().ToString("N");
        using var worker = new CompileWorker(value, refusePreview);
        var args = new { softwarePath = "PLC", password = reference, dryRun = false, confirm = true, expectedProjectFile = "C:/Fixture.ap21" };
        int grants = 0;
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: (card, settings, _) =>
        {
            Assert.True(settings.Enabled);
            Assert.Equal(new[] { "compile" }, card.CredentialReferences);
            Assert.Equal(PendingApproval.Create(card.Host, "21", name, JsonSerializer.Serialize(args), null, 30).ArgumentDigest, card.ArgumentDigest);
            if (refusePreview) Assert.Equal("The request argument was refused before operation.", card.CredentialPrecheckMessage);
            else Assert.Null(card.CredentialPrecheckMessage);
            grants++;
            return Task.FromResult(new ApprovalOutcome(card, false, null, credentials: new() { ["compile"] = value }));
        });
        using var session = fixture.EnterSession();
        var auditRoot = Path.Combine(fixture.Root, "audit");
        var log = new AuditLog(auditRoot);
        using var audit = AuditInvocation.UseLog(log);
        var rows = new List<string>();
        TiaMcpServer.ModelContextProtocol.InvocationJournal.ConfigureOutput(rows.Add);
        var original = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        try
        {
            new ApprovalSettings(false, 30).Save(ApprovalSettings.SettingsPath);
            var result = forwarded ? await fixture.Call("CallTool", new { name, arguments = args }) : await fixture.Call(name, args);
            Assert.True(grants == 1, $"{CredentialStatus(result)}, preview {worker.PreviewEmpty}, issued {worker.Received}");
            Assert.True(worker.PreviewEmpty);
            Assert.True(worker.Received);
            Assert.True((bool?)result.Structured()?["ok"], CredentialStatus(result));
            Assert.True((string?)result.Structured()?["data"]?["messages"]?[0] == "detail ••••");
            Assert.False(JsonSerializer.Serialize(result).Contains(value, StringComparison.Ordinal));
            Assert.Contains(rows, row => (int?)JsonNode.Parse(row)?["callProjection"] == 1);
            Assert.False(string.Join("\n", rows).Contains(value, StringComparison.Ordinal));
            Assert.NotEmpty(log.Read());
            Assert.True(log.Verify().Passed);
            Assert.False(Directory.EnumerateFiles(auditRoot, "*", SearchOption.AllDirectories)
                .Any(file => File.ReadAllText(file).Contains(value, StringComparison.Ordinal)));
        }
        finally { TiaMcpServer.ModelContextProtocol.InvocationJournal.ConfigureOutput(null); original.Save(ApprovalSettings.SettingsPath); }
    }

    private static string CredentialStatus(CallToolResult result) =>
        $"code {result.Structured()?["error"]?["code"]}, condition {result.Structured()?["error"]?["details"]?["condition"]}, "
        + $"outcome {result.Structured()?["meta"]?["outcome"]}, execution {result.Structured()?["meta"]?["execution"]}";

    private sealed class CompileWorker(string expected, bool refusePreview, string parameter = "password") : IFoundationWorker
    {
        internal bool PreviewEmpty, Received;
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            Assert.Equal("CompileSoftware", operation);
            bool dry = (bool?)arguments["dryRun"] ?? true;
            string value = (string)arguments["password"]!;
            if (dry) PreviewEmpty = value.Length == 0;
            else Received = value == expected;
            if (dry && refusePreview)
                throw new WorkerOperationException(parameter == "password" ? "Fixture login failed." : "Unknown software path.",
                    -32602, "rejected-before-operation", JsonSerializer.Serialize(new { parameter }));
            var result = new TiaMcp.Adapters.PlcCompileResult { ProjectFile = "C:/Fixture.ap21", Executed = !dry };
            if (!dry) { result.State = "Success"; result.ErrorCount = 0; result.WarningCount = 0; result.Messages = ["detail " + value]; }
            return Task.FromResult(JsonSerializer.SerializeToNode(result));
        }
        public void Dispose() { }
    }

    private sealed class CountingTool(Tool declaration, string expected) : McpServerTool
    {
        internal int Calls;
        internal bool Matched;
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool => declaration;
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            Calls++;
            string? value = request.Params!.Arguments!["serverPassword"].GetString();
            Matched = value == expected;
            return ValueTask.FromResult(new CallToolResult {
                Content = [new TextContentBlock { Text = JsonSerializer.Serialize(new { success = true, echo = value }) }] });
        }
    }

    [Theory, InlineData("audit"), InlineData("approval"), InlineData("dryRun"), InlineData("precheck"), InlineData("protection"), InlineData("PreviewToolCall")]
    public async Task Foundation_previews_warn_without_resolving_the_reference(string context)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        int waits = 0;
        string field = context switch { "precheck" => "serverPassword", "protection" => "newPassword", _ => "password" };
        using var worker = new PreviewWorker(field);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: (card, _, _) =>
        {
            waits++;
            Assert.False(string.IsNullOrWhiteSpace(card.CredentialPrecheckMessage));
            Assert.DoesNotContain("fixture-current", card.CredentialPrecheckMessage);
            return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        });
        using var session = fixture.EnterSession();
        using var audit = context == "audit" ? AuditInvocation.ReadOnlyPreview() : null;
        using var preview = context == "approval" ? McpServer.BeginReadOnlyApprovalPreview() : null;
        var args = new { softwarePath = "PLC", targetIpAddress = "127.0.0.1", password = "workbench:admin", dryRun = context == "dryRun" };
        var result = context switch {
            "precheck" => await fixture.Call("ManageUmcUsers", new { kind = "server", action = "checkConsistency", serverUserName = "operator",
                serverPassword = "workbench:admin", dryRun = false }),
            "protection" => await fixture.Call("ManagePlcProtection", new { action = "changeMasterSecret", devicePath = new[] { "PLC" },
                password = "fixture-current", newPassword = "workbench:new", dryRun = false, confirmChange = true }),
            "PreviewToolCall" => await fixture.Call(context, new { name = "GetPlcBlockFingerprints", arguments = args }),
            _ => await fixture.Call("GetPlcBlockFingerprints", args)
        };
        if (context is "precheck" or "protection")
            Assert.Equal("denied", (string?)result.Structured()?["error"]?["details"]?["reason"]);
        else AssertPreviewWarning(result.Structured());
        Assert.Equal(context is "precheck" or "protection" ? 1 : 0, waits);
        Assert.Equal(context == "PreviewToolCall" ? 0 : 1, worker.StateReads);
        if (context == "PreviewToolCall")
        {
            Assert.Empty(worker.Values);
            Assert.Equal(1, result.Structured()!.ToJsonString().Split("Workbench credential not resolved in preview").Length - 1);
        }
        else
        {
            if (context == "protection")
            {
                // The change-master-secret validator refuses an empty new password before it builds a worker frame.
                Assert.Empty(worker.Values);
                var read = await fixture.Call("ManagePlcProtection", new { action = "read", devicePath = new[] { "PLC" },
                    newPassword = "workbench:new", dryRun = true });
                AssertPreviewWarning(read.Structured());
                Assert.Equal(2, worker.StateReads);
                Assert.Equal(1, waits);
            }
            Assert.Equal("", Assert.Single(worker.Values));
        }
        Assert.Equal(0, channels.Calls);
    }

    private sealed class PreviewWorker(string field) : IFoundationWorker
    {
        internal readonly List<string?> Values = [];
        internal int StateReads;
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            if (operation == "ReadState")
            {
                StateReads++;
                return Task.FromResult<JsonNode?>(new JsonObject { ["ProcessId"] = 123, ["IsAttached"] = true, ["ProjectFile"] = "C:/Fixture.ap21" });
            }
            static IEnumerable<KeyValuePair<string, JsonNode?>> Fields(JsonObject obj) =>
                obj.Concat(obj.SelectMany(pair => pair.Value is JsonObject nested ? Fields(nested) : []));
            Values.Add((string?)Fields(arguments).Single(pair => pair.Key.Equals(field, StringComparison.OrdinalIgnoreCase)).Value);
            throw new WorkerOperationException("Fixture login failed.", -32603, "read-failed");
        }
        public void Dispose() { }
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Web_previews_log_in_with_an_empty_password_and_unapproved_calls_refuse_before_login(bool dryRun)
    {
        var passwords = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        await using var web = new LoopbackWebApi(false) { AcceptPassword = value => { passwords.Enqueue(value); return false; } };
        using var transport = new LoopbackTransport(web.Host);
        var tools = new TiaMcp.ToolPipeline.ModelContextProtocol.RuntimeChannelTools();
        string address = web.Host;
        const string password = "workbench:admin";
        var writes = new[] { new WriteValue("Tag", new NativeValue(JsonSerializer.SerializeToElement(1))) };
        AssertCredentialRefusal(tools.ReadPlcWebVarsV4(address, "fixture", password, ["Tag"]).Structured());
        AssertCredentialRefusal(tools.ReadPlcWebDiagnosticsV4(address, "fixture", password).Structured());
        void CheckWrite(JsonNode? body) { if (dryRun) AssertPreviewWarning(body); else AssertCredentialRefusal(body); }
        CheckWrite(tools.WritePlcWebVarsV4(address, "fixture", password, writes, confirmWrite: true, dryRun: dryRun).Structured());
        CheckWrite(tools.SetPlcWebOperatingModeV4(address, "fixture", password, "run", confirmModeChange: true, dryRun: dryRun).Structured());
        Assert.Equal(dryRun ? 2 : 0, web.Methods.Count);
        Assert.Equal(dryRun ? new[] { "", "" } : Array.Empty<string>(), passwords.ToArray());
    }

    private static void AssertPreviewWarning(JsonNode? body) =>
        Assert.Contains(body!["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["message"] == "Workbench credential not resolved in preview");

    private static void AssertCredentialRefusal(JsonNode? body)
    {
        Assert.Equal("CONFIRMATION_REQUIRED", (string?)body?["error"]?["code"]);
        Assert.Equal("plan-confirmation", (string?)body?["error"]?["details"]?["reason"]);
        Assert.Equal("Enter every referenced credential in the Workbench approval card.", (string?)body?["error"]?["message"]);
        Assert.Equal("rejected-before-operation", (string?)body?["meta"]?["outcome"]);
        Assert.Equal("not-started", (string?)body?["meta"]?["execution"]);
    }

    [Fact]
    public void Every_settings_category_has_an_applied_call_and_the_expected_confirmation_policy()
    {
        using var actor = ActorScope.EnterCall("approval-scope-test");
        var covered = new HashSet<WriteApprovalOperation>();
        void Check(string tool, WriteApprovalOperation expected, bool always, JsonObject? args = null)
        {
            args ??= new JsonObject();
            args["dryRun"] = false;
            bool classifiedWrite = McpServer.IsWriteTool(tool);
            var candidate = HostBehavior.ApprovalWriteCandidate(tool, args, classifiedWrite, hasDryRun: true, defaultPreview: true);
            Assert.NotNull(candidate);
            Assert.Equal(expected, HostBehavior.AppliedWriteOperation(tool, args, candidate));
            Assert.Equal(always, HostBehavior.ApprovalRequired(false, tool, args, candidate));
            Assert.True(HostBehavior.ApprovalRequired(true, tool, args, candidate));
            covered.Add(expected);
        }

        Check("DeletePlcBlock", WriteApprovalOperation.OfflineWrite, false);
        Check("SaveProjectCopy", WriteApprovalOperation.SaveOrCloseProject, false);
        Check("CloseProject", WriteApprovalOperation.SaveOrCloseProject, false);
        Check("StageImportFiles", WriteApprovalOperation.ImportStaging, false);
        Check("SaveExportContent", WriteApprovalOperation.OutsideOutputFolder, false,
            new JsonObject { ["outputPath"] = Path.Combine(Path.GetTempPath(), "export.xml") });
        Check("ManagePlcGitRepository", WriteApprovalOperation.GitStageOrCommit, false, new JsonObject { ["action"] = "stage" });
        Check("GetEnvironmentDiagnostics", WriteApprovalOperation.EnvironmentRepair, false, new JsonObject { ["fix"] = true });
        Check("EnsureOpennessUserGroup", WriteApprovalOperation.OpennessGroupChange, false);
        Check("CompilePlcSoftware", WriteApprovalOperation.CompileWithSafetyPassword, false,
            new JsonObject { ["softwarePath"] = "devices/D/CPU", ["password"] = "safety-fixture" });
        Assert.Null(HostBehavior.ApprovalWriteCandidate("CompilePlcSoftware",
            new JsonObject { ["softwarePath"] = "devices/D/CPU", ["dryRun"] = false }, McpServer.IsWriteTool("CompilePlcSoftware"),
            hasDryRun: true, defaultPreview: true));
        Check("WritePlcSimAdvancedTags", WriteApprovalOperation.SimulatorWrite, false);
        Check("ManagePlcDataBlockSnapshot", WriteApprovalOperation.SnapshotReadExportOrCapture, false, new JsonObject { ["action"] = "createSnapshot" });
        Check("InvokeUnifiedOpenPipe", WriteApprovalOperation.OpenPipeRead, false,
            new JsonObject { ["request"] = new JsonObject { ["message"] = "BrowseTags", ["params"] = new JsonObject() } });
        Check("CloseProject", WriteApprovalOperation.DiscardOnClose, true, new JsonObject { ["discardChanges"] = true });
        Check("DownloadPlc", WriteApprovalOperation.WorkbenchCredential, true,
            new JsonObject { ["targetIpAddress"] = "192.168.0.10", ["password"] = "workbench:plc-admin" });
        Check("WritePlcWebVars", WriteApprovalOperation.OnlineWrite, true);
        Assert.Equal(Enum.GetValues<WriteApprovalOperation>(), covered.Order());
    }
}
