using TiaMcp.Core.Security;
using TiaMcp.Tests.Shared;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using TiaMcpServer.ModelContextProtocol;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Shared;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.McpSdk;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

[Collection(ApprovalSettingsCollection.Name)]
public sealed partial class PipelineTests(Xunit.Abstractions.ITestOutputHelper output, ApprovalDataDirectory data)
{
    [Fact]
    public void Approval_settings_use_the_test_process_directory_and_restore_the_previous_override()
    {
        var other = Directory.CreateTempSubdirectory("tp-other-");
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            var outside = DataLocations.Resolve(AppContext.BaseDirectory, other.FullName, other.FullName, other.FullName);
            DataLocations.OverrideForTests.Value = outside;
            using (var fixture = new Fixture())
            {
                Assert.StartsWith(Path.Combine(Path.GetTempPath(), $"tp-{Environment.ProcessId}-"), data.Directory, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(Path.Combine(data.Directory, "config", "approval.settings"), ApprovalSettings.SettingsPath);
                Assert.False(File.Exists(Path.Combine(outside.ConfigDirectory, "approval.settings")));
                var saved = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
                Assert.True(saved.Enabled);
                Assert.Equal(1, saved.TimeoutSeconds);
                output.WriteLine("Approval fixture for process {0}: {1}", Environment.ProcessId, ApprovalSettings.SettingsPath);
            }
            Assert.Same(outside, DataLocations.Current);
        }
        finally
        {
            DataLocations.OverrideForTests.Value = previous;
            other.Delete(true);
        }
    }

    [Theory]
    [InlineData("ManageDeviceUsers", "create", 129)]
    [InlineData("ManageDeviceUsers", "setPassword", 3, true)]
    [InlineData("ManagePlcSafety", "setPassword", 31)]
    [InlineData("ManagePlcSafety", "login", 257)]
    [InlineData("ManagePlcBlockProtection", "protect", 257)]
    [InlineData("ManagePlcBlockWriteProtection", "remove", 16, false, "newPassword")]
    public async Task Invalid_granted_password_is_refused_before_worker_dispatch(string name, string action, int length,
        bool whitespace = false, string field = "password")
    {
        using var fixture = new Fixture(all: true, workerTool: name);
        var args = name == "ManageDeviceUsers" ? new JsonObject { ["family"] = "opcUa", ["devicePath"] = new JsonArray("PLC"),
            ["itemPath"] = new JsonArray(), ["userName"] = "operator" } : new JsonObject { ["softwarePath"] = "PLC" };
        if (name is "ManagePlcBlockProtection" or "ManagePlcBlockWriteProtection") args["blockPath"] = "Main";
        if (field == "newPassword") args["password"] = "fixture-current";
        args["action"] = action;
        args["dryRun"] = false;
        args[field] = "workbench:" + new string('r', 64);
        var arguments = new ToolArguments(JsonSerializer.SerializeToElement(args));
        Assert.Null(McpServer.ToolInvoker.Bind(name, arguments, out var call));
        var card = PendingApproval.Create("foundation", "21", name, args.ToJsonString(), null, 30);
        string value = new(whitespace ? ' ' : 's', length);
        using var grant = new ApprovalOutcome(card, false, null, credentials: new() { [Assert.Single(card.CredentialReferences!)] = value });
        using var scope = CredentialScope.Enter(grant);
        var result = await call!.InvokeAsync(false);
        Assert.False(result.NativeCallIssued);
        Assert.Empty(fixture.Worker.Dispatches);
        Assert.Null(grant.Credentials);
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Result.Structured()?["error"]?["code"]);
        Assert.Equal("/" + field, (string?)result.Result.Structured()?["error"]?["details"]?["parameter"]);
        Assert.DoesNotContain(value, JsonSerializer.Serialize(result.Result));
    }

    [Fact]
    public async Task Credential_only_read_waits_with_approval_off_and_preserves_forwarded_read_classification()
    {
        using var fixture = new Fixture(all: true);
        new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
        const string args = """{"password":"workbench:admin"}""";
        const string call = """{"name":"GetPlcWebVars","arguments":{"password":"workbench:admin"}}""";
        int waits = 0;
        fixture.Wait = (pending, settings, _) =>
        {
            Assert.True(settings.Enabled);
            Assert.Equal(new[] { "admin" }, pending.CredentialReferences);
            waits++;
            return Task.FromResult(new ApprovalOutcome(pending, false, "denied"));
        };
        Assert.Null(await McpServer.PrecheckBeforeApproval("GetPlcWebVars", args,
            _ => throw new InvalidOperationException("A read must not run the write precheck."), default));
        Assert.Equal("denied", (await McpServer.WaitForApproval("GetPlcWebVars", args, default))?.Reason);
        Assert.False(McpServer.ApprovalWrite("GetPlcWebVars", args));
        Assert.False(McpServer.ApprovalResultWrite("CallTool", call));
        Assert.False(McpServer.ApprovalDisabled("CallTool", call));
        Assert.Null(await McpServer.WaitForApproval("PreviewToolCall", call, default));
        Assert.Equal(1, waits);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Granted_worker_credential_reaches_only_dispatch(bool enabled)
    {
        using var fixture = new Fixture(all: true, workerTool: "GetPlcWebVars");
        new ApprovalSettings(enabled, 30).Save(ApprovalSettings.SettingsPath);
        string value = Guid.NewGuid().ToString("N");
        int grants = 0;
        fixture.Wait = (pending, settings, _) =>
        {
            Assert.True(settings.Enabled);
            Assert.Equal(new[] { "admin" }, pending.CredentialReferences);
            grants++;
            return Task.FromResult(new ApprovalOutcome(pending, false, null, credentials: new() { ["admin"] = value }));
        };
        fixture.Worker.Payload = "echo " + value;
        var args = new { host = "127.0.0.1:8443", username = "fixture", password = "workbench:admin", vars = new[] { "Tag_1" } };
        foreach (bool forwarded in new[] { false, true })
        {
            var result = forwarded ? await fixture.Call("CallTool", JsonSerializer.Serialize(new { name = "GetPlcWebVars", arguments = args }))
                : await fixture.Call("GetPlcWebVars", JsonSerializer.Serialize(args));
            Assert.True((bool?)result.Structured()?["ok"]);
            Assert.True((string?)result.Structured()?["data"]?["payload"] == "echo ••••");
            Assert.Equal(forwarded ? 2 : 1, fixture.Worker.Calls.Count);
            Assert.True((string?)fixture.Worker.Dispatches.Last().Arguments["password"] == value);
            Assert.Equal("read-only", (string?)result.Structured()?["meta"]?["execution"]);
        }
        Assert.Equal(2, grants);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Worker_preview_dispatches_an_empty_credential(bool dryRun)
    {
        using var fixture = new Fixture(all: true, workerTool: "GetPlcBlockFingerprints");
        using var scope = dryRun ? null : McpServer.BeginReadOnlyApprovalPreview();
        var args = JsonSerializer.SerializeToElement(new { softwarePath = "PLC", targetIpAddress = "127.0.0.1", password = "workbench:admin", dryRun });
        var result = await McpServer.ToolInvoker.InvokeAsync("GetPlcBlockFingerprints", new ToolArguments(args), preview: !dryRun);
        Assert.False(result.NativeCallIssued);
        Assert.True((bool?)result.Result.Structured()?["ok"]);
        AssertPreviewWarning(result.Result);
        Assert.Equal("", (string?)Assert.Single(fixture.Worker.Dispatches).Arguments["password"]);
        Assert.Equal("GetPlcBlockFingerprints", Assert.Single(fixture.Worker.Calls));
    }

    [Fact]
    public async Task Credential_precheck_dispatches_an_empty_field_and_warns()
    {
        using var fixture = new Fixture(all: true);
        const string args = """
            {"host":"127.0.0.1","username":"fixture","password":"workbench:admin","writes":[{"name":"Tag","value":1}],"confirmWrite":true,"dryRun":false}
            """;
        int previews = 0;
        PendingApproval? reviewed = null;
        var result = await McpServer.PrecheckBeforeApproval("WritePlcWebVars", args, preview =>
        {
            previews++;
            Assert.Equal("", (string?)JsonNode.Parse(preview)?["password"]);
            return Task.FromResult(McpServer.V4Reject("WritePlcWebVars", new Error("Fixture refusal.", new AuthenticationRequiredDetails("web-login"))));
        }, default, card => reviewed = card);
        Assert.Null(result);
        Assert.Equal("Fixture refusal.", reviewed?.CredentialPrecheckMessage);
        Assert.Equal(1, previews);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Theory]
    [InlineData("INVALID_ARGUMENT", "/host")]
    [InlineData("PRECONDITION_FAILED", "/host")]
    [InlineData("CONFIRMATION_REQUIRED", null)]
    [InlineData("PRECONDITION_FAILED", "applyBlocked")]
    public async Task Credential_precheck_preserves_explicit_refusals(string code, string? field)
    {
        using var fixture = new Fixture(all: true);
        const string tool = "WritePlcWebVars", args = """
            {"host":"127.0.0.1","username":"fixture","password":"workbench:admin","writes":[{"name":"Tag","value":1}],"confirmWrite":true,"dryRun":false}
            """;
        PendingApproval? reviewed = null;
        int previews = 0;
        var result = await McpServer.PrecheckBeforeApproval(tool, args, preview =>
        {
            previews++;
            Assert.Equal("", (string?)JsonNode.Parse(preview)?["password"]);
            ErrorDetails details = code switch {
                "INVALID_ARGUMENT" => new InvalidArgumentDetails(field, []),
                "CONFIRMATION_REQUIRED" => new ConfirmationRequiredDetails(null),
                _ => new PreconditionFailedDetails("fixture", null, field == "applyBlocked" ? "/password" : field) };
            var reply = McpServer.V4Reject(tool, new Error("Fixture refusal.", details));
            if (field == "applyBlocked") reply.EditStructured(body => body["data"] = new JsonObject { ["applyBlocked"] = true });
            return Task.FromResult(reply);
        }, default, card => reviewed = card);
        Assert.Equal(code, (string?)result?.Structured()?["error"]?["code"]);
        Assert.Contains(result!.Structured()!["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "APPROVAL_PRECHECK_REFUSED");
        Assert.Null(reviewed);
        Assert.Equal(1, previews);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Failed_Web_login_shows_a_card_for_a_reference_and_refuses_a_plain_write(bool reference)
    {
        string secret = Guid.NewGuid().ToString("N");
        var passwords = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        await using var web = new LoopbackWebApi(false) { AcceptPassword = value => { passwords.Enqueue(value); return value == secret; } };
        using var transport = new LoopbackTransport(web.Host);
        using var fixture = new Fixture(all: true);
        new ApprovalSettings(true, 30).Save(ApprovalSettings.SettingsPath);
        int grants = 0;
        fixture.Wait = (card, _, _) =>
        {
            Assert.True(reference);
            Assert.Contains("S7 Web API error: UnauthorizedAccessException", card.CredentialPrecheckMessage);
            grants++;
            return Task.FromResult(new ApprovalOutcome(card, false, null, credentials: new() { ["admin"] = secret }));
        };
        var args = new { host = web.Host, username = "fixture", password = reference ? "workbench:admin" : "wrong",
            writes = new[] { new { name = "Tag", value = 1 } }, confirmWrite = true, dryRun = false };
        var result = await fixture.Call("WritePlcWebVars", JsonSerializer.Serialize(args));
        Assert.Equal(reference, (bool?)result.Structured()?["ok"]);
        Assert.Equal(reference ? 1 : 0, grants);
        Assert.True(passwords.SequenceEqual(reference ? new[] { "", secret } : new[] { "wrong" }));
        Assert.Equal(reference, web.Methods.Contains("PlcProgram.Write"));
        if (!reference) Assert.Contains(result.Structured()!["meta"]!["warnings"]!.AsArray(),
            warning => (string?)warning?["code"] == "APPROVAL_PRECHECK_REFUSED");
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Four_MiB_reply_scrubs_both_credential_echoes(bool late)
    {
        string secret = Guid.NewGuid().ToString("N");
        var matcher = new CallJournalPayload.CredentialMatcher([secret]);
        if (late) matcher.ForgetPlaintext();
        string body = new('x', 4 * 1024 * 1024 - 2 * secret.Length);
        string input = secret + body + secret;
        var timer = Stopwatch.StartNew();
        string result = await Task.Run(() => matcher.Scrub(input)).WaitAsync(TestDeadlines.Hang);
        timer.Stop();
        output.WriteLine($"4 MiB, late={late}, {timer.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(result == "••••" + body + "••••");
        TestDeadlines.Report("credential-scrub-4mib", timer.Elapsed.TotalMilliseconds, "ms");
    }

    [Theory, InlineData(false, false), InlineData(true, false), InlineData(false, true), InlineData(true, true)]
    public async Task Granted_bridge_preserves_dispatch_and_cancellation_classification(bool issued, bool cancelled)
    {
        using var fixture = new Fixture(all: true);
        const string name = "ManagePlcSafety", args = """{"softwarePath":"PLC","action":"login","password":"workbench:admin","dryRun":false}""";
        var card = PendingApproval.Create("foundation", "21", name, args, null, 30);
        using var grant = new ApprovalOutcome(card, false, null, credentials: new() { ["admin"] = Guid.NewGuid().ToString("N") });
        using var scope = CredentialScope.Enter(grant);
        Task<CallToolResult> Call() => McpServer.ApprovedBridgeCallAsync(name, args, () =>
        {
            if (issued) InvocationJournal.NativeCallStarted();
            throw cancelled ? new OperationCanceledException() : new IOException("fixture");
        });
        if (cancelled && issued) await Assert.ThrowsAsync<OperationCanceledException>(Call);
        else
        {
            var expected = McpServer.TargetFailure(name, cancelled ? new OperationCanceledException() : new IOException("fixture"), issued, args);
            var result = await Call();
            Assert.Equal((string?)expected.Structured()?["error"]?["code"], (string?)result.Structured()?["error"]?["code"]);
            Assert.Equal((string?)expected.Structured()?["meta"]?["outcome"], (string?)result.Structured()?["meta"]?["outcome"]);
            if (cancelled) Assert.Equal("The request was cancelled before dispatch.", (string?)result.Structured()?["error"]?["message"]);
        }
    }

    [Fact]
    public async Task Worker_progress_scrubs_fields_and_messages_before_sending_to_the_client()
    {
        string secret = Guid.NewGuid().ToString("N");
        const string args = """{"password":"workbench:admin"}""";
        var card = PendingApproval.Create("foundation", "21", "GetPlcWebVars", args, null, 30);
        using var grant = new ApprovalOutcome(card, false, null, credentials: new() { ["admin"] = secret });
        var request =
            new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                Name = card.Tool, Meta = new JsonObject { ["progressToken"] = "token" } });
        var sent = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var progress = McpServer.UseProgressRequest(request, default);
        using var sender = ProgressHeartbeat.ForTest((payload, _) => { sent.SetResult(payload); return Task.CompletedTask; }, TimeSpan.FromHours(1));
        Action<string> relay;
        using (CredentialScope.Enter(grant))
        {
            Assert.Null(CredentialScope.Resolve(card.Tool, JsonSerializer.Deserialize<JsonElement>(args), false, out _, out _));
            relay = McpServer.WorkerProgressRelay()!;
        }
        await Task.Run(() => relay(new JsonObject { ["message"] = "detail " + secret, [secret] = "value" }.ToJsonString()));
        var delivered = await sent.Task.WaitAsync(TestDeadlines.Hang);
        Assert.Equal("detail ••••", (string?)delivered["message"]);
        Assert.Equal("value", (string?)delivered["••••"]);
        Assert.Equal("token", (string?)delivered["progressToken"]);
    }

    [Fact]
    public void Embedded_resource_contents_and_metadata_scrub_echoes()
    {
        string secret = Guid.NewGuid().ToString("N");
        var block = new EmbeddedResourceBlock { Meta = new JsonObject { ["detail"] = secret }, Resource = new TextResourceContents {
            Text = "detail " + secret, Uri = "file:///fixture/" + secret, Meta = new JsonObject { ["tag"] = secret } } };
        var result = CredentialScope.Scrub(new CallToolResult { Content = [block] }, new CallJournalPayload.CredentialMatcher([secret]));
        var safe = Assert.IsType<EmbeddedResourceBlock>(Assert.Single(result.Content));
        Assert.Equal("detail ••••", Assert.IsType<TextResourceContents>(safe.Resource).Text);
        Assert.Equal("file:///fixture/••••", safe.Resource.Uri);
        Assert.Equal("••••", (string?)safe.Meta?["detail"]);
        Assert.Equal("••••", (string?)safe.Resource.Meta?["tag"]);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Embedded_blob_scrubs_an_encoded_echo_and_preserves_unrelated_bytes(bool echo)
    {
        string secret = Guid.NewGuid().ToString("N");
        byte[] bytes = echo ? System.Text.Encoding.Unicode.GetBytes("device " + secret) : [0xff, 0, 17];
        string blob = Convert.ToBase64String(bytes);
        var options = global::ModelContextProtocol.McpJsonUtilities.DefaultOptions;
        var wire = new JsonObject { ["type"] = "resource", ["resource"] = new JsonObject { ["uri"] = "file:///fixture", ["blob"] = blob } };
        var result = CredentialScope.Scrub(new CallToolResult { Content = [wire.Deserialize<ContentBlock>(options)!] },
            new CallJournalPayload.CredentialMatcher([secret]));
        var cleaned = JsonSerializer.SerializeToNode(Assert.Single(result.Content), options);
        Assert.True((string?)cleaned?["resource"]?["blob"] == (echo ? "" : blob));
    }

    [Fact]
    public async Task Granted_Web_login_receives_the_value_and_records_a_scrubbed_read()
    {
        string secret = Guid.NewGuid().ToString("N");
        await using var web = new LoopbackWebApi(useTls: false) { AcceptPassword = value => value == secret, ReadValue = JsonValue.Create(secret)! };
        using var transport = new LoopbackTransport(web.Host);
        using var fixture = new Fixture(all: true);
        new ApprovalSettings(false, 30).Save(ApprovalSettings.SettingsPath);
        int approvals = 0;
        fixture.Wait = (pending, settings, _) =>
        {
            Assert.True(settings.Enabled);
            approvals++;
            return Task.FromResult(new ApprovalOutcome(pending, false, null, credentials: new() { ["admin"] = secret }));
        };
        var journal = new List<string>();
        InvocationJournal.ConfigureOutput(journal.Add);
        var audit = new AuditLog(Path.Combine(AppContext.BaseDirectory, "credential-audit", Guid.NewGuid().ToString("N")));
        using var auditScope = AuditInvocation.UseLog(audit);
        var args = new { host = web.Host, username = "fixture", password = "workbench:admin", vars = new[] { "Tag" }, ignoreCertificateErrors = true };
        var result = await fixture.Call("GetPlcWebVars", JsonSerializer.Serialize(args));
        Assert.Equal(1, approvals);
        Assert.Equal(new[] { "Api.Login", "PlcProgram.Read" }, web.Methods.ToArray());
        Assert.Equal("read-only", (string?)result.Structured()?["meta"]?["execution"]);
        Assert.True((string?)result.Structured()?["data"]?["items"]?[0]?["value"] == "••••");
        Assert.False(JsonSerializer.Serialize(result).Contains(secret, StringComparison.Ordinal));
        var rows = journal.Select(row => JsonNode.Parse(row)!).Where(row => (int?)row["callProjection"] == 1).ToArray();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.False((bool?)row["isWrite"]));
        Assert.False(string.Join("\n", journal).Contains(secret, StringComparison.Ordinal));
        Assert.Empty(audit.Read());
        Assert.Empty(fixture.Worker.Calls);
    }

    [Fact]
    public async Task Safety_write_and_retry_record_the_reference_digest_when_the_granted_value_changes()
    {
        using var fixture = new Fixture(all: true);
        const string tool = "ManagePlcSafety";
        const string args = """{"action":"login","softwarePath":"PLC","password":"workbench:safety","dryRun":false}""";
        var records = ((IHostWorker)fixture.Worker).Unsettled;
        string referenceDigest = WriteDigest.Create(tool, JsonNode.Parse(args)!.AsObject(), null);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string secret = Guid.NewGuid().ToString("N");
            fixture.Worker.Unknown = false;
            fixture.Wait = (card, _, _) =>
            {
                fixture.Worker.Unknown = true;
                return Task.FromResult(new ApprovalOutcome(card, false, null, credentials: new() { ["safety"] = secret }));
            };
            var result = await fixture.Call(tool, args);
            Assert.True((string?)fixture.Worker.Dispatches.Last().Arguments["password"] == secret,
                $"Attempt {attempt}, dispatches {fixture.Worker.Dispatches.Count}, code {result.Structured()?["error"]?["code"]}, "
                + $"condition {result.Structured()?["error"]?["details"]?["condition"]}, outcome {result.Structured()?["meta"]?["outcome"]}");
            Assert.Equal("unknown", (string?)result.Structured()?["meta"]?["outcome"]);
            var record = Assert.Single(records.Snapshot());
            Assert.Equal(referenceDigest, record.Digest);
            Assert.False(JsonSerializer.Serialize(record).Contains(secret, StringComparison.Ordinal));
            var retrieved = await fixture.Call("GetCallResult", JsonSerializer.Serialize(new { requestId = record.RequestId }));
            Assert.Equal(record.RequestId, (string?)retrieved.Structured()?["meta"]?["requestId"]);
            records.Settle(record.RequestId);
        }
    }

    [Fact]
    public void Scrubbing_preserves_text_blocks_and_removes_escaped_and_overlapping_echoes()
    {
        string value = Guid.NewGuid().ToString("N") + "\"";
        string shortValue = Guid.NewGuid().ToString("N")[..3];
        var matcher = new CallJournalPayload.CredentialMatcher([value, value[1..], shortValue]);
        var embedded = JsonSerializer.Serialize(new { note = value });
        var body = new JsonObject { ["nested"] = embedded, ["short"] = shortValue };
        var result = CredentialScope.Scrub(new CallToolResult { StructuredContent = StructuredContentBoundary.ToElement(body), Content = [
            new TextContentBlock { Text = body.ToJsonString() }, new TextContentBlock { Text = "note " + value },
            new TextContentBlock { Text = JsonSerializer.Serialize(value) }] }, matcher);
        Assert.True((string?)JsonNode.Parse((string)result.Structured()!["nested"]!)?["note"] == "••••");
        Assert.True((string?)result.Structured()!["short"] == shortValue);
        Assert.Equal(3, result.Content.Count);
        Assert.True(JsonNode.DeepEquals(result.Structured(), JsonNode.Parse(((TextContentBlock)result.Content[0]).Text)));
        Assert.True(((TextContentBlock)result.Content[1]).Text == "note ••••");
        Assert.True(JsonSerializer.Deserialize<string>(((TextContentBlock)result.Content[2]).Text) == "••••");
    }

    private static void AssertPreviewWarning(CallToolResult result)
        => Assert.Contains(result.Structured()!["meta"]!["warnings"]!.AsArray(),
            warning => (string?)warning?["message"] == "Workbench credential not resolved in preview");

    [Fact]
    public async Task Late_worker_echo_is_scrubbed_in_GetCallResult_after_detachment()
    {
        using var fixture = new Fixture(all: true, workerTool: "GetPlcWebVars");
        var values = new Dictionary<string, string> { ["admin"] = Guid.NewGuid().ToString("N") };
        fixture.Wait = (pending, _, _) => Task.FromResult(new ApprovalOutcome(pending, false, null, credentials: values));
        fixture.Worker.Payload = "late " + values["admin"];
        fixture.Worker.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = ((IHostWorker)fixture.Worker).LateResults;
        using var invocation = late.CreateInvocation("GetPlcWebVars", "timed-out", default);
        using var entered = invocation.Enter();
        var task = fixture.Call("GetPlcWebVars", """{"host":"127.0.0.1","username":"fixture","password":"workbench:admin","vars":["Tag"]}""");
        try
        {
            await Task.WhenAny(task, fixture.Worker.Started.Task).WaitAsync(TestDeadlines.Hang);
            Assert.True(fixture.Worker.Started.Task.IsCompleted);
            Assert.Empty(values);
            LateCalls.Detach(new JsonObject { ["requestId"] = "timed-out", ["tool"] = "GetPlcWebVars", ["detail"] = fixture.Worker.Payload });
            Assert.True(invocation.Detached);
            Assert.True((string?)late.Running?["detail"] == "late ••••");
            late.UpdateRunning(new JsonObject { ["requestId"] = "timed-out", ["detail"] = "updated " + fixture.Worker.Payload });
            Assert.True((string?)late.Running?["detail"] == "updated late ••••");
        }
        finally { fixture.Worker.Hold.SetResult(); }
        invocation.Complete(await task);
        Assert.Empty(values);
        var retrieved = await fixture.Call("GetCallResult", """{"requestId":"timed-out"}""");
        Assert.True((string?)retrieved.Structured()?["data"]?["payload"] == "late ••••");
    }

    [Fact]
    public async Task Invalid_bound_project_path_is_refused_before_dispatch()
    {
        using var fixture = new Fixture();
        new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
        fixture.Worker.Binding = new JsonObject { ["projectPath"] = "invalid\0path" };
        var result = await fixture.Call("SaveProject", "{}");
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()?["error"]?["code"]);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Fact]
    public async Task Invalid_project_path_preserves_worker_reads_and_refuses_write_dispatch()
    {
        using var fixture = new Fixture(all: true);
        const string preview = """{"softwarePath":"PLC","groupPath":"Group","dryRun":true}""";
        var valid = await fixture.Call("CreatePlcTypeGroup", preview);
        Assert.True((bool?)valid.Structured()?["ok"], valid.Structured()?.ToJsonString());
        var store = McpServer.Worker.Unsettled;
        store.ProjectChanged("C:/fixture.ap21");
        store.Record("prior", "SaveProject", null, DateTimeOffset.UtcNow);
        fixture.Worker.Binding = new JsonObject { ["projectPath"] = "invalid\0path" };
        var result = await fixture.Call("GetSessionState", "{}");
        Assert.True((bool?)result.Structured()?["ok"], result.Structured()?.ToJsonString());
        Assert.Contains("GetSessionState", fixture.Worker.Calls);
        result = await fixture.Call("GetProjectInfo", "{}");
        Assert.True((bool?)result.Structured()?["ok"], result.Structured()?.ToJsonString());
        Assert.Contains("GetProjectInfo", fixture.Worker.Calls);
        Assert.Equal("prior", Assert.Single(store.Snapshot()).RequestId);
        fixture.Worker.Calls.Clear();
        result = await fixture.Call("CreatePlcTypeGroup", preview);
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()?["error"]?["code"]);
        result = await fixture.Call("CreatePlcTypeGroup", """{"softwarePath":"PLC","groupPath":"Group","dryRun":false}""");
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()?["error"]?["code"]);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Forwarded_write_records_dispatch_before_a_broken_pipe_or_timed_out_reply(bool timeout)
    {
        using var fixture = new Fixture();
        new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
        using var dispatch = InvocationJournal.BeginNativeCallScope();
        bool recordedAtWorker = false;
        fixture.Worker.ThrowAfterResolution = () => {
            recordedAtWorker = dispatch.NativeCallIssued;
            return timeout ? new TimeoutException("Reply timed out.") : new EndOfStreamException("Worker pipe closed.");
        };
        var result = await fixture.Call("SaveProject", "{}");
        Assert.True(recordedAtWorker);
        Assert.Equal("OUTCOME_UNKNOWN", (string?)result.Structured()?["error"]?["code"]);
        Assert.Equal("unknown", (string?)result.Structured()?["meta"]?["execution"]);
    }

    [Fact]
    public async Task A_changed_project_path_after_dispatch_keeps_the_final_unknown_envelope()
    {
        using var fixture = new Fixture();
        new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
        fixture.Worker.Binding = new JsonObject { ["projectPath"] = "C:/fixture.ap21" };
        fixture.Worker.Unknown = true;
        fixture.Worker.Native = true;
        fixture.Worker.Event = stage => {
            if (stage == "invoke") fixture.Worker.Binding = new JsonObject { ["projectPath"] = "invalid\0path" };
        };
        var result = await fixture.Call("SaveProject", "{}");
        Assert.Equal("unknown", (string?)result.Structured()?["meta"]?["outcome"]);
        Assert.Equal("OUTCOME_UNKNOWN", (string?)result.Structured()?["error"]?["code"]);
        Assert.Contains("SaveProject", fixture.Worker.Calls);
        string digest = WriteDigest.Create("SaveProject", new JsonObject(), "C:/fixture.ap21");
        Assert.NotNull(McpServer.Worker.Unsettled.FindWrite(digest));
    }

    [Theory, InlineData("c:/x/out.xml"), InlineData("C:\\x\\out.xml ")]
    public async Task Normalized_target_retries_do_not_reach_approval_or_the_worker(string target)
    {
        using var fixture = new Fixture(all: true);
        var args = new JsonObject { ["outputPath"] = "C:\\x\\out.xml", ["dryRun"] = false };
        McpServer.Worker.Unsettled.Record("first-export", "SaveExportContent",
            WriteDigest.Create("SaveExportContent", args, null), DateTimeOffset.UtcNow);
        args["outputPath"] = target;
        var refused = await McpServer.PrecheckBeforeApproval("SaveExportContent", args.ToJsonString(),
            _ => throw new InvalidOperationException("A refused retry must not preview."), CancellationToken.None);
        Assert.NotNull(refused);
        Assert.Equal("same-call-unsettled", (string?)refused.Structured()?["error"]?["details"]?["condition"]);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Engine_host_carries_transport_actor_through_approval_journal_and_audit(bool human)
    {
        using var fixture = new Fixture();
        string root = Path.Combine(AppContext.BaseDirectory, "actor-audit", Guid.NewGuid().ToString("N"));
        var log = new AuditLog(root); using var audit = AuditInvocation.UseLog(log);
        using var actor = human ? ActorScope.EnterWorkbench("attached-session", new string('c', 32)) : ActorScope.EnterCall("attached-session");
        var rows = new List<string>(); InvocationJournal.ConfigureOutput(rows.Add);
        PendingApproval? approval = null;
        fixture.Wait = (pending, _, _) => { approval = pending; return Task.FromResult(new ApprovalOutcome(pending, false, null)); };
        try
        {
            var result = await fixture.Call("SaveProject", "{}");
            Assert.NotNull(approval); Assert.Equal(human ? 2 : 1, approval.Version);
            Assert.Equal(human ? "workbench" : "mcp", approval.EffectiveActor);
            Assert.NotEmpty(fixture.Worker.Calls); Assert.True(log.Verify().Passed);
            Assert.NotEmpty(log.Read()); Assert.All(log.Read(), row => Assert.Equal(human ? "workbench" : "mcp", row.Actor));
            var projected = rows.Select(row => JsonNode.Parse(row)!).Where(row => (int?)row["callProjection"] == 1).ToArray();
            Assert.Equal(2, projected.Length);
            Assert
                .All(projected, row => {
                    Assert.Equal(human ? "workbench" : "mcp", (string?)row["actor"]); Assert.Equal(ActorScope.McpSession, (string?)row["mcpSession"]); });
            Assert.Null(result.Structured()?["meta"]?["actor"]);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public async Task Session_context_flows_across_await_and_nested_calls_restore_the_caller()
    {
        var a = new HostSessionContext(new Worker()); var b = new HostSessionContext(new Worker());
        using var first = HostConfiguration.Enter(a);
        await Task.Run(async () => {
            Assert.Same(a.Worker, McpServer.Worker);
            using (HostConfiguration.Enter(b)) { await Task.Yield(); Assert.Same(b.Worker, McpServer.Worker); }
            Assert.Same(a.Worker, McpServer.Worker);
        });
        Assert.Same(a.Worker, McpServer.Worker);
        a.Ended = true;
        Assert.Throws<InvalidOperationException>(() => McpServer.Worker);
    }

    [Fact]
    public void Export_access_and_cleanup_are_owned_by_the_current_MCP_session()
    {
        var a = new HostSessionContext(new Worker()); var b = new HostSessionContext(new Worker());
        string id;
        using (HostConfiguration.Enter(a)) id = SessionExportStore.PutAndSlice("fixture", "A", "retained", 4).id;
        using (HostConfiguration.Enter(b))
        {
            Assert.Null(SessionExportStore.Get(id)); Assert.Empty(SessionExportStore.List(null, 10));
            Assert.False(SessionExportStore.Delete(id)); Assert.Equal(0, SessionExportStore.Clear(0));
        }
        using (HostConfiguration.Enter(a))
        {
            Assert.Equal("retained", SessionExportStore.Get(id)!.Content);
            Assert.Equal(1, SessionExportStore.Stats().count);
        }
        a.Exports.Dispose(); Assert.Null(ExportStore.Get(id)); b.Exports.Dispose();
    }

    [Fact]
    public void Preview_plan_store_belongs_to_the_worker_generation()
    {
        var worker = new Worker(); var session = new HostSessionContext(worker);
        var previous = session.BatchPlans; worker.SessionKey = new object();
        Assert.NotSame(previous, session.BatchPlans);
    }

    [Theory]
    [InlineData("20")] [InlineData("21")]
    public void Shared_catalog_restores_lifecycle_descriptors_without_adding_them_to_lite(string release)
    {
        using var fixture = new Fixture(release, all: true);
        var shared = new SharedToolCatalog(fixture.Catalog, Array.Empty<McpServerTool>(), new HashSet<string>());
        Assert.Null(shared.Find("ConnectProject", includeUnavailable: true));
        foreach (string name in new[] { "RetrieveProjectArchive", "SaveProjectCopy", "ManageMultiuserSession", "BuildProjectScaffold", "ConnectIsolatedPortal"
            })
        {
            Assert.Same(fixture.Catalog.Find(name), shared.Find(name));
            Assert.Same(shared.Find(name), shared.Find(name, includeUnavailable: true));
            Assert.DoesNotContain(shared.Lite, tool => tool.Name == name);
        }
    }

    [Theory]
    [InlineData("18"), InlineData("19"), InlineData("20"), InlineData("21")]
    public void Withdrawn_chart_protection_cannot_reenter_the_catalog_from_a_shared_implementation(string release)
    {
        const string name = "ManageCfcChartProtection";
        var shared = McpServerTool.Create(() => "fixture", new() { Name = name });
        var catalog = new FoundationCatalog(release, new[] { shared });
        Assert.DoesNotContain(FamilyToolDeclarations.Methods(release, includeUnavailable: true), method => ReleaseCatalogData.Name(method) == name);
        Assert.Null(catalog.Find(name));
        Assert.Null(catalog.Find(name, includeUnavailable: true));
        Assert.DoesNotContain(catalog.Lite, tool => tool.Name == name);
        Assert.Contains(FamilyToolDeclarations.Methods(release), method => ReleaseCatalogData.Name(method) == "ExchangeCfcCharts");
    }

    [Theory]
    [InlineData("20", 480)]
    [InlineData("21", 491)]
    public void EveryCatalogEntryHasReviewedOwnershipAndALocalImplementation(string release, int count)
    {
        using var fixture = new Fixture(release, all: true);
        Assert.Equal(count, fixture.Catalog.All.Count);
        Assert.Null(fixture.Catalog.Find("ManageCfcChartProtection", includeUnavailable: true));
        Assert.Equal(96, fixture.Catalog.All.Values.Count(t => t.Execution == "host"));
        Assert.Equal("host", fixture.Catalog.All["ManagePlcGitRepository"].Execution);
        Assert.All(fixture.Catalog.All.Values, tool => Assert.Contains(tool.Name, ToolExecution.Table.Keys));
        Assert.Equal(count, McpServer.GetAllTools().Count);
    }

    [Theory]
    [InlineData("SaveProject", "{\"unexpected\":true}")]
    [InlineData("ListExportHandles", "{\"limit\":2147483648}")]
    [InlineData("ListExportHandles", "{\"limit\":\"invalid\"}")]
    public async Task AdmissionStopsBeforeWorkerOrApproval(string name, string arguments)
    {
        using var fixture = new Fixture();
        fixture.Wait = (_, _, _) => throw new Exception("Invalid arguments cannot request approval.");
        var result = await fixture.Call(name, arguments);
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()?["error"]?["code"]);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Unknown_write_is_unsettled_and_the_next_call_runs(bool native, bool recorded)
    {
        using var fixture = new Fixture();
        fixture.Worker.Unknown = true; fixture.Worker.Native = native;
        var first = await fixture.Call("SaveProject", "{}");
        Assert.Equal("OUTCOME_UNKNOWN", (string?)first.Structured()?["error"]?["code"]);
        fixture.Worker.Unknown = false;
        int calls = fixture.Worker.Calls.Count;
        var guarded = await fixture.Call("SaveProject", "{}");
        Assert.Equal("same-call-unsettled", (string?)guarded.Structured()?["error"]?["details"]?["condition"]);
        Assert.Equal("unknown", (string?)(await fixture.Call("GetCallResult", System.Text.Json.JsonSerializer.Serialize(new {
            requestId = (string)first.Structured()!["meta"]!["requestId"]! }))).Structured()?["meta"]?["outcome"]);
        var result = await fixture.Call("SaveProject", "{}");
        Assert.True((bool?)result.Structured()?["ok"]);
        Assert.Equal(recorded ? 1 : 0, ((IHostWorker)fixture.Worker).Unsettled.Snapshot().Count);
        Assert.Contains(result.Structured()!["meta"]!["warnings"]!.AsArray(), w => (string?)w?["code"] == "UNSETTLED_CALLS");
        Assert.Equal(calls + 1, fixture.Worker.Calls.Count);
        Assert.True((bool?)(await fixture.Call("ListExportHandles", "{}")).Structured()?["ok"]);
    }

    [Fact]
    public async Task ProcessLossKeepsApprovalForTheNextIndependentCall()
    {
        using var fixture = new Fixture(); fixture.Worker.Faulted = true;
        bool approved = false;
        fixture.Wait = (pending, _, _) => { approved = true; return Task.FromResult(new ApprovalOutcome(pending, false, null)); };
        var result = await fixture.Call("SaveProject", "{}");
        Assert.True((bool?)result.Structured()?["ok"]);
        Assert.True(approved);
        Assert.Equal(new[] { "SaveProject" }, fixture.Worker.Calls);
    }

    [Fact]
    public async Task ResponseLimitRetainsNativeUnknownEvidence()
    {
        using var fixture = new Fixture(); fixture.Worker.Limited = true; fixture.Worker.Native = true;
        Assert.Equal("LIMIT_EXCEEDED", (string?)(await fixture.Call("SaveProject", "{}")).Structured()?["error"]?["code"]);
        Assert.Single(((IHostWorker)fixture.Worker).Unsettled.Snapshot());
        Assert.Equal("LIMIT_EXCEEDED", (string?)(await fixture.Call("GetCallResult", System.Text.Json.JsonSerializer.Serialize(new {
            requestId = Assert.Single(((IHostWorker)fixture.Worker).Unsettled.Snapshot()).RequestId })))
            .Structured()?["error"]?["code"]);
        Assert.Equal("LIMIT_EXCEEDED", (string?)(await fixture.Call("SaveProject", "{}")).Structured()?["error"]?["code"]);
        Assert.Equal(2, ((IHostWorker)fixture.Worker).Unsettled.Snapshot().Count);
        Assert.Equal(2, fixture.Worker.Calls.Count);
    }

    [Fact]
    public async Task BindingChangesInvalidateApproval()
    {
        using var fixture = new Fixture();
        fixture.Wait = (pending, _, _) => {
            fixture.Worker.Binding = new JsonObject { ["project"] = "other" }; return Task.FromResult(new ApprovalOutcome(pending, false, null)); };
        var result = await fixture.Call("SaveProject", "{}");
        Assert.Equal("CONFIRMATION_REQUIRED", (string?)result.Structured()?["error"]?["code"]);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Theory]
    [InlineData("RunClassicHmiTemporaryImportPreflight")]
    [InlineData("RunOfflineReleaseValidationSuite")]
    public async Task Workspace_input_is_refused_before_environment_readiness(string name)
    {
        using var fixture = new Fixture(all: true);
        fixture.Worker.Ready = false;
        var args = new JsonObject { ["workspaceRoot"] = @"\\.\NUL", ["reportDirectory"] = AppContext.BaseDirectory };
        var result = await fixture.Call(name, args.ToJsonString());
        var error = result.Structured()!["error"]!;
        Assert.Equal("INVALID_ARGUMENT", (string?)error["code"]);
        Assert.Equal("workspaceRoot", ((string?)error["details"]?["parameter"])?.TrimStart('/'));
        Assert.Contains("Network and device", (string?)error["message"]);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Fact]
    public async Task WorkerReadinessUsesItsOwnEnvironmentEvidence()
    {
        using var fixture = new Fixture(); fixture.Worker.Ready = false;
        var result = await fixture.Call("GetSessionState", "{}");
        Assert.Equal("RESOURCE_UNAVAILABLE", (string?)result.Structured()?["error"]?["code"]);
        Assert.Equal("fixture-worker-cause", (string?)result.Structured()?["data"]?["environment"]?["cause"]);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Fact]
    public async Task LiteBridgeKeepsAdmissionAndNativeEvidence()
    {
        using var fixture = new Fixture();
        var rejected = await fixture.Call("CallTool", "{\"name\":\"SaveProject\",\"arguments\":{\"unexpected\":true}}");
        Assert.Equal("INVALID_ARGUMENT", (string?)rejected.Structured()?["error"]?["code"]);
        Assert.Empty(fixture.Worker.Calls);
        fixture.Worker.Unknown = true; fixture.Worker.Native = true;
        var first = await fixture.Call("CallTool", "{\"name\":\"SaveProject\",\"arguments\":{}}");
        fixture.Worker.Unknown = false;
        Assert.Equal("unknown", (string?)(await fixture.Call("GetCallResult", System.Text.Json.JsonSerializer.Serialize(new {
            requestId = (string)first.Structured()!["meta"]!["requestId"]! }))).Structured()?["meta"]?["outcome"]);
        var next = await fixture.Call("SaveProject", "{}");
        Assert.True((bool?)next.Structured()?["ok"]);
        Assert.Contains(next.Structured()!["meta"]!["warnings"]!.AsArray(), w => (string?)w?["code"] == "UNSETTLED_CALLS");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SupervisorRestartDoesNotAcquireItsOwnWorkerLane(bool confirmed, bool faulted)
    {
        using var fixture = new Fixture(); fixture.Worker.Faulted = faulted;
        var result = await fixture.Call("RestartOpennessWorker", confirmed ? "{\"confirmRestart\":true}" : "{\"confirmRestart\":false}");
        Assert.True((bool?)result.Structured()?["ok"]);
        Assert.Equal(0, fixture.Worker.Acquired);
        Assert.Equal(confirmed, fixture.Worker.RestartConfirmed);
    }

    [Fact]
    public async Task Async_bridge_keeps_approval_lane_journal_and_audit_order_across_yields()
    {
        using var fixture = new Fixture();
        string root = Path.Combine(AppContext.BaseDirectory, "bridge-audit", Guid.NewGuid().ToString("N"));
        var log = new AuditLog(root); using var audit = AuditInvocation.UseLog(log);
        var events = new List<string>(); var journal = new List<JsonNode>();
        fixture.Worker.Yield = true; fixture.Worker.Event = events.Add;
        InvocationJournal.ConfigureOutput(row => journal.Add(JsonNode.Parse(row)!));
        fixture.Wait = async (pending, _, _) => {
            Assert.Equal(0, fixture.Worker.Acquired);
            events.Add("approval"); await Task.Yield(); return new ApprovalOutcome(pending, false, null, delegated: true);
        };
        bool context = McpServer.EnterMcpApprovalContext();
        try
        {
            var result = await McpServer.CallToolAsync("SaveProject", McpServer.EmptyArguments());
            Assert.True((bool?)result.Structured()?["ok"]);
            Assert.Equal(new[] { "status", "approval", "lane", "status", "invoke" }, events);
            Assert.Equal(1, fixture.Worker.Acquired);
            Assert.Equal(new[] { "worker:SaveProject:BEFORE", "worker:SaveProject:RETURNED" },
                journal.Select(row => (string?)row["tool"] + ":" + (string?)row["phase"]));
            Assert.Equal(new[] { "request", "start", "end" }, log.Read().Select(row => row.Event));
            Assert.All(log.Read(), row => Assert.Equal((string?)result.Structured()?["meta"]?["requestId"], row.RequestId));
            Assert.True(log.Verify().Passed);
            using var released = await fixture.Worker.Acquire(CancellationToken.None).WaitAsync(TestDeadlines.Hang);
        }
        finally
        {
            McpServer.LeaveMcpApprovalContext(context);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Async_bridge_cancellation_while_waiting_for_the_target_lane_stays_tool_queue()
    {
        using var fixture = new Fixture();
        using var held = await fixture.Worker.Acquire(CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        using var request = McpServer
            .UseProgressRequest(new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                    Name = "CallTool" }),
                cancellation.Token);
        var pending = McpServer.CallToolAsync("GetSessionState", McpServer.EmptyArguments());
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        var result = await pending.WaitAsync(TestDeadlines.Hang);
        Assert.Equal("CANCELLED", (string?)result.Structured()?["error"]?["code"]);
        Assert.Equal("tool-queue", (string?)result.Structured()?["error"]?["details"]?["stage"]);
        Assert.Equal("not-started", (string?)result.Structured()?["meta"]?["execution"]);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Fact]
    public async Task CatalogTool_returns_an_incomplete_task_and_waits_for_its_foundation_target()
    {
        using var fixture = new Fixture();
        var target = new PendingFoundationTool();
        var catalog = new SharedToolCatalog(fixture.Catalog, new[] { target }, new HashSet<string>());
        using var lifetime = new ImportStagingHostLifetime();
        var invoker = new WorkerToolInvoker(catalog, fixture.Worker, lifetime, new[] { target });
        McpServer.ConfigureToolBridge(catalog, invoker, () => false, new HashSet<string>());
        var tool = invoker.CreateTool(catalog.Find("CallTool")!);
        var returned = new TaskCompletionSource<Task<CallToolResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => {
            try
            {
                var request = new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                        Name = "CallTool", Arguments = JsonSerializer.Deserialize<Dictionary<string,
                            JsonElement>>("{\"name\":\"GetSessionState\",\"arguments\":{}}")
                    });
                // SerializedCallTool supplies this context on the production path.
                using var progressRequest = McpServer.UseProgressRequest(request, CancellationToken.None);
                returned.SetResult(tool.InvokeAsync(request).AsTask());
            }
            catch (Exception error) { returned.TrySetException(error); }
        }) { IsBackground = true };
        thread.Start();
        try
        {
            await target.Started.Task.WaitAsync(TestDeadlines.Hang);
            var pending = await returned.Task.WaitAsync(TestDeadlines.Hang);
            Assert.False(pending.IsCompleted);
            var expected = McpServer.V4Result("GetSessionState", new JsonObject { ["fixture"] = true });
            target.Completion.SetResult(expected);
            Assert.Same(expected, await pending.WaitAsync(TestDeadlines.Hang));
        }
        finally
        {
            target.Completion.TrySetResult(McpServer.V4Result("GetSessionState", new JsonObject()));
            Assert.True(thread.Join(TestDeadlines.Hang));
        }
    }

    private sealed class PendingFoundationTool : McpServerTool
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<CallToolResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool { get; } = new() { Name = "GetSessionState",
            InputSchema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { }, additionalProperties = false }) };
        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken =
                default)
        {
            Started.SetResult();
            return await Completion.Task;
        }
    }

    [Fact]
    public async Task LocalToolsAnswerWhileAWorkerCallIsHeld()
    {
        using var fixture = new Fixture();
        fixture.Worker.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Task.Run(() => fixture.Call("GetSessionState", "{}"));
        await fixture.Worker.Started.Task.WaitAsync(TestDeadlines.Hang);
        var samples = new List<double>();
        var duration = Stopwatch.StartNew();
        try
        {
            while (duration.Elapsed < TimeSpan.FromSeconds(5))
            {
                var clock = Stopwatch.StartNew();
                foreach (string name in new[] { "ListExportHandles", "GetOpennessWorkerStatus", "GetNativeInvocationLog" })
                {
                    clock.Restart();
                    var result = await fixture.Call(name, "{}").WaitAsync(TestDeadlines.Hang);
                    samples.Add(clock.Elapsed.TotalMilliseconds);
                    Assert.True((bool?)result.Structured()?["ok"]);
                    Assert.False(pending.IsCompleted);
                }
                await Task.Delay(100);
            }
        }
        finally { fixture.Worker.Hold.SetResult(); await pending; }
        samples.Sort();
        TestDeadlines.Report("local-tools.p95", samples[(int)(samples.Count * .95)], "ms");
    }

    // Also the catalog of SerializedCallGuardTests.
    internal sealed class Catalog : IToolCatalogView
    {
        public IReadOnlyDictionary<string, ToolDescriptor> All { get; }
        public IReadOnlyDictionary<string, ToolDescriptor> IncludingUnavailable => All;
        public IReadOnlyList<ToolDescriptor> Lite => All.Values.ToArray();
        public JsonArray BehaviorCapabilities { get; }
        public ToolDescriptor? Find(string name, bool includeUnavailable = false) => All.TryGetValue(name, out var value) ? value : null;
        internal Catalog(string release, bool all, string? workerTool = null, string? batchReadTool = null, bool projectPresets = false)
        {
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Catalog", release + ".json")))!;
            var names = new[] { "SaveProject", "GetSessionState", "GetCallResult", "ListExportHandles", "CallTool", "GetOpennessWorkerStatus",
                "GetNativeInvocationLog", "RestartOpennessWorker" };
            // Frozen engine declarations also include workers that have since been withdrawn from every release.
            var declared = root["tools"]!.AsArray().Where(t => !TiaMcp.Adapters.Contracts.ReleaseToolFamilies.Withdrawn((string)t!["name"]!)
                && (all || names.Contains((string)t["name"]!))).Select(t => {
                string name = (string)t!["name"]!;
                var schema = JsonSerializer.SerializeToElement(t["inputSchema"]);
                var parameters = schema.GetProperty("properties").EnumerateObject().Select(p => new ToolParameterDescriptor(p.Name,
                    p.Value.TryGetProperty("type", out var kind) ? kind.GetString()! : "object",
                    p.Name == "arguments" ? typeof(ToolArguments).FullName! : p.Name == "operations" ? typeof(ToolCall[]).FullName!
                    : p.Value.TryGetProperty("type", out var type) ? type.GetString() switch {
                        "integer" => "System.Int32", "boolean" => "System.Boolean", "number" => "System.Double",
                        "array" or "object" => typeof(JsonElement).FullName!, _ => "System.String" } : typeof(JsonElement).FullName!,
                    false, null, null, "", false, Array.Empty<string>())).ToArray();
                var classification = ToolMetadata.Find(name)!;
                var descriptor = new ToolDescriptor(name, "", new Tool { Name = name, InputSchema = schema },
                    new ToolDescriptorClassification(classification.Layer, classification.Domain,
                            name == workerTool ? "READ" : classification.Operation, classification.BatchRead || name == batchReadTool, classification
                                .BatchWrite),
                    name + "()", parameters, new ToolDryRunDescriptor(schema.GetProperty("properties").TryGetProperty("dryRun", out _), true), null,
                    name == workerTool ? "worker" : ToolExecution.Table[name]);
                return projectPresets ? CanonicalParameterTool.Describe(descriptor) : descriptor;
            }).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
            DeclaredToolMetadata.Create("GetCallResult", typeof(McpServer).GetMethod(nameof(McpServer.GetCallResult))!,
                _ => throw new InvalidOperationException("Metadata only."), out var callResult);
            declared.Add("GetCallResult", callResult!);
            All = declared;
            BehaviorCapabilities = TiaMcp.Logic.V4.BehaviorCapabilities.Table(typeof(Catalog).Assembly, release);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ApprovalDataDirectory.Scope locations = new();
        private readonly ApprovalSettings previous;
        private readonly ImportStagingHostLifetime lifetime = new();
        private readonly Dictionary<string, McpServerTool> tools;
        internal Catalog Catalog { get; }
        internal Worker Worker { get; } = new();
        internal Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>> Wait =
            (pending, _, _) => Task.FromResult(new ApprovalOutcome(pending, false, null));
        internal Fixture(string release = "21", bool all = false, string? workerTool = null, string? runtimeRelease = null, string? batchReadTool = null,
            IReadOnlyDictionary<string, string>? presets = null)
        {
            previous = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
            HostConfiguration.ReleaseKey = runtimeRelease ?? release; HostConfiguration.Worker = Worker;
            HostConfiguration.Current.Presets = presets ?? ParameterPresets.Empty;
            Catalog = new Catalog(release, all, workerTool, batchReadTool, presets != null);
            McpServer.ConfigureToolBridge(Catalog, new WorkerToolInvoker(Catalog, Worker, lifetime), () => true, new HashSet<string>(Catalog.All.Keys));
            InvocationJournal.BindingSnapshot = () => Worker.Binding as JsonObject;
            InvocationJournal.ConfigureOutput(_ => { });
            new ApprovalSettings(true, 1).Save(ApprovalSettings.SettingsPath);
            McpServer.ApprovalWaitOverrideForTests = (pending, settings, token) => Wait(pending, settings, token);
            tools = McpServer.WrapTools(McpServer.GetAllTools()).ToDictionary(t => t.ProtocolTool.Name);
        }
        internal Task<CallToolResult> Call(string name, string json) => tools[name]
            .InvokeAsync(new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                        Name = name, Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) }))
                .AsTask();
        internal McpServerTool Tool(string name) => tools[name];
        public void Dispose()
        {
            McpServer.ApprovalWaitOverrideForTests = null; InvocationJournal.ConfigureOutput(null);
            try { previous.Save(ApprovalSettings.SettingsPath); lifetime.Dispose(); }
            finally { locations.Dispose(); }
        }
    }
    public class ServerProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.ReturnType == typeof(string) ? null
            : method.ReturnType == typeof(IServiceProvider) ? new EmptyServices() : null;
        private sealed class EmptyServices : IServiceProvider { public object? GetService(Type type) => null; }
    }
    private sealed class Worker : IHostWorker, IHostToolServices
    {
        internal bool Unknown, Native, Limited;
        internal string? UmcDestination;
        internal readonly List<JsonObject> DestinationReads = new();
        public Task<JsonNode?> Observe(string operation, JsonObject arguments, CancellationToken token)
            => throw new InvalidOperationException("No host observation expected.");
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            Assert.Equal("project-security.ExecuteSecurityDeep", operation);
            DestinationReads.Add(arguments.DeepClone().AsObject());
            return Task.FromResult<JsonNode?>(new JsonObject { ["Meta"] = new JsonObject { ["vaultDestination"] = UmcDestination } });
        }
        internal bool NativeFailure;
        internal string? NativeFailureMessage;
        internal JsonObject? BatchStatus;
        internal string? Payload;
        internal Func<Exception>? ThrowAfterResolution;
        internal readonly List<(string Name, JsonObject Arguments, bool Preview, bool ReadOnlyScope)> Dispatches = new();
        internal bool Yield;
        internal Action<string>? Event;
        internal bool Ready = true;
        internal int Acquired;
        internal bool? RestartConfirmed;
        internal readonly List<string> Calls = new();
        internal TaskCompletionSource? Hold;
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Faulted { get; set; }
        public JsonNode? Binding { get; set; }
        public object SessionKey { get; set; } = new();
        public JsonObject Snapshot() => BatchStatus?.DeepClone().AsObject() ?? new() {
            ["readiness"] = new JsonObject { ["ready"] = Ready, ["cause"] = "fixture-worker-cause",
            ["recommendedFix"] = "fixture-worker-fix", ["recommendedFixZh"] = "fixture-worker-fix-zh" } };
        public async Task<JsonObject> Status(CancellationToken token)
        {
            Event?.Invoke("status");
            if (Yield) await Task.Yield();
            return Snapshot();
        }
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) {
            RestartConfirmed = confirmed; return Task.FromResult(new JsonObject { ["success"] = true }); }
        private readonly SemaphoreSlim gate = new(1, 1);
        public async Task<IDisposable> Acquire(CancellationToken token)
        {
            if (Yield) await Task.Yield();
            await gate.WaitAsync(token); Acquired++; Event?.Invoke("lane"); return new Lane(gate);
        }
        public async Task<HostWorkerReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token)
        {
            Event?.Invoke("invoke");
            if (Yield) await Task.Yield();
            Calls.Add(name); Started.TrySetResult();
            Dispatches.Add((name, arguments.DeepClone().AsObject(), preview, McpServer.IsReadOnlyApprovalPreview || AuditInvocation.IsReadOnlyPreview));
            if (!preview && ThrowAfterResolution != null) throw ThrowAfterResolution();
            if (Hold != null) await Hold.Task;
            bool nativeFailure = NativeFailure && !preview;
            if (nativeFailure && NativeFailureMessage != null)
            {
                InvocationJournal.NativeCallStarted();
                throw new IOException(NativeFailureMessage);
            }
            bool write = (bool?)arguments["dryRun"] == false;
            var error = nativeFailure ? new Error("Native batch fixture failed.",
                new NativeOperationFailedDetails(null, "Native batch fixture failed.", new Dictionary<string, JsonElement> {
                    ["exceptionType"] = JsonSerializer.SerializeToElement("EngineeringException"), ["hResult"] = JsonSerializer.SerializeToElement(-123) }))
                : Limited ? new Error("limit", new LimitExceededDetails("response", 16 * 1024 * 1024, null))
                : Unknown ? new Error("unknown", new OutcomeUnknownDetails("fixture", new Dictionary<string, JsonElement>())) : null;
            var result = McpServer
                .V4Result(name, Limited ? new JsonObject { ["nativeOutcomeUnknown"] = true } : Payload == null ? new JsonObject() : new JsonObject {
                    ["payload"] = Payload }, error,
                nativeFailure ? write ? Outcome.Failed : Outcome.ReadFailed : Unknown ? Outcome.Unknown : Limited ? Outcome.Failed : Outcome.Succeeded,
                Unknown ? Execution.Unknown : Limited || nativeFailure && write ? Execution.Completed
                    : Execution.ReadOnly,
                Unknown ? Completeness.Unknown : Limited ? Completeness.None : Completeness.Complete);
            return new HostWorkerReply(result, Native, Binding, null, null);
        }
        public void Dispose() { }
        private sealed class Lane(SemaphoreSlim gate) : IDisposable { public void Dispose() => gate.Release(); }
    }
}
