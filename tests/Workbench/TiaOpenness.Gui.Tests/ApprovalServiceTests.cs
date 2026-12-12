using TiaMcp.Core.Security;
using TiaMcp.Tests.Shared;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TiaOpenness.Gui.Services;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Settings;
using Xunit;
using TiaMcp.Shared;

namespace TiaOpenness.Gui.Tests;

public sealed class ApprovalServiceTests
{
    private static string Scratch() => Path.GetFullPath(Path.Combine("bin-build", "P6-44", "gui-approval", Guid.NewGuid().ToString("N")));
    [Fact]
    public void Remembering_a_new_target_id_notifies_when_the_display_label_stays_the_same()
    {
        using var store = new CredentialStore();
        int notifications = 0;
        store.NamesChanged += () => notifications++;
        store.Remember("admin", "fixture-first", "Web CPU", "verified");
        store.Remember("admin", "fixture-second", "Web CPU", "verified");
        Assert.Equal(1, notifications);
        store.Remember("admin", "fixture-third", "Web CPU", "unverified");
        Assert.Equal(2, notifications);
    }

    [Fact]
    public void Workbench_setting_changes_preserve_the_online_plan_lifetime()
    {
        string root = Scratch(), path = Path.Combine(root, "approval.settings");
        Directory.CreateDirectory(root);
        var audit = new AuditLog(Path.Combine(root, "audit"));
        new ApprovalSettings(true, 120, 60).Save(path, audit);
        using var service = new ApprovalService(path, "tia-gui-plan-settings-" + Guid.NewGuid().ToString("N"), audit);
        service.Enabled = false;
        service.TimeoutSeconds = 30;
        var saved = ApprovalSettings.Load(path);
        Assert.False(saved.Enabled);
        Assert.Equal(30, saved.TimeoutSeconds);
        Assert.Equal(60, saved.OnlinePlanLifetimeSeconds);
        Assert.True(audit.Verify().Passed);
    }

    [Theory]
    [InlineData("DeletePlcBlock", "{}", ApprovalRisk.Destructive)]
    [InlineData("DownloadPlc", "{}", ApprovalRisk.Destructive)]
    [InlineData("ImportPlcBlock", "{\"overwrite\":true}", ApprovalRisk.Write)]
    public async Task Real_pipe_transfers_host_risk_and_expired_requests_cannot_be_approved(string tool, string arguments, ApprovalRisk expected)
    {
        string root = Scratch(), pipe = "tia-gui-approval-" + Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        using var service = new ApprovalService(Path.Combine(root, "approval.settings"), pipe, now: () => now);
        var arrived = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.NewRequest += (_, row) => arrived.TrySetResult(row);
        var request = PendingApproval.Create("foundation", "21", tool, arguments, null, 120);
        var call = ApprovalClient.Wait(request, new ApprovalSettings(true, 120), CancellationToken.None, pipe);
        var row = await arrived.Task.WaitAsync(TestDeadlines.Hang);
        Assert.Equal(expected, row.Risk);
        if (tool == "ImportPlcBlock") Assert.Single(row.Risks);
        now = request.Deadline; service.Refresh();
        Assert.Equal(ApprovalState.TimedOut, service.Requests.Single().State);
        Assert.False(service.Approve(row.Id)); Assert.Equal(0, service.PendingCount);
        service.Dispose();
        Assert.NotNull((await call.WaitAsync(TestDeadlines.Hang)).Reason);
        Assert.Equal(ApprovalState.TimedOut, service.Requests.Single().State);
    }

    [Fact]
    public async Task Approved_download_refused_by_target_has_its_own_history_state()
    {
        string pipe = "tia-gui-target-refusal-" + Guid.NewGuid().ToString("N");
        using var service = new ApprovalService(Path.Combine(Scratch(), "approval.settings"), pipe);
        var arrived = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.NewRequest += (_, row) => arrived.TrySetResult(row);
        var request = PendingApproval.Create("foundation", "21", "DownloadPlc", "{}", null, 120);
        var call = ApprovalClient.Wait(request, new ApprovalSettings(), CancellationToken.None, pipe);
        var row = await arrived.Task.WaitAsync(TestDeadlines.Hang);
        Assert.True(service.Approve(row.Id));
        var approved = await call.WaitAsync(TestDeadlines.Hang);
        Assert.Null(approved.Reason);
        await ApprovalClient.Complete(approved, "rejected-before-operation", pipe);
        await Eventually(service, () => service.Requests.Single().State == ApprovalState.TargetRefused);
    }

    [Fact]
    public async Task Real_queue_allows_only_the_first_request_and_waits_for_its_execution_outcome()
    {
        string root = Scratch(), pipe = "tia-gui-approval-" + Guid.NewGuid().ToString("N");
        using var service = new ApprovalService(Path.Combine(root, "approval.settings"), pipe);
        var first = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.NewRequest += (_, row) => { if (!first.TrySetResult(row)) second.TrySetResult(row); };
        var call1 = ApprovalClient.Wait(PendingApproval.Create("foundation", "21", "WriteFixture", "{}", null, 120), new ApprovalSettings(), CancellationToken.None, pipe);
        var row1 = await first.Task.WaitAsync(TestDeadlines.Hang);
        var call2 = ApprovalClient.Wait(PendingApproval.Create("foundation", "21", "WriteFixture", "{}", null, 120), new ApprovalSettings(), CancellationToken.None, pipe);
        var row2 = await second.Task.WaitAsync(TestDeadlines.Hang);
        Assert.False(service.Approve(row2.Id)); Assert.False(service.Deny(row2.Id));
        Assert.True(service.Approve(row1.Id));
        var approved = await call1.WaitAsync(TestDeadlines.Hang);
        Assert.False(service.CanDecide(row2.Id)); Assert.False(service.Deny(row2.Id));
        await ApprovalClient.Complete(approved, "succeeded", pipe);
        await Eventually(service, () => service.Requests.First().State == ApprovalState.Completed);
        Assert.True(service.Deny(row2.Id)); Assert.Equal("denied", (await call2.WaitAsync(TestDeadlines.Hang)).Reason);
        Assert.Equal(ApprovalState.Rejected, service.Requests.Single(row => row.Id == row2.Id).State);
    }
    [Fact]
    public async Task Workbench_v2_write_stays_pending_until_the_same_approval_card_is_decided()
    {
        string root = Scratch(), pipe = "tia-gui-approval-" + Guid.NewGuid().ToString("N"), operatorId = Guid.NewGuid().ToString("N");
        var audit = new AuditLog(Path.Combine(root, "audit"));
        using var service = new ApprovalService(Path.Combine(root, "approval.settings"), pipe, audit);
        var arrived = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.NewRequest += (_, row) => arrived.TrySetResult(row);
        PendingApproval request;
        using (ActorScope.EnterWorkbench("attached-session", operatorId))
            request = PendingApproval.Create("foundation", "19", "WriteFixture", "{}", null, 5);
        var call = ApprovalClient.Wait(request, new ApprovalSettings(true, 5), CancellationToken.None, pipe, audit);
        var row = await arrived.Task.WaitAsync(TestDeadlines.Hang);
        Assert.Equal("workbench", row.Actor); Assert.Equal(operatorId, row.OperatorCallId);
        Assert.Equal(ApprovalState.Pending, row.State); Assert.False(call.IsCompleted);
        Assert.True(service.Approve(row.Id));
        var result = await call.WaitAsync(TestDeadlines.Hang); Assert.Null(result.Reason);
        await ApprovalClient.Complete(result, "succeeded", pipe);
        await Eventually(service, () => service.Requests.Single().State == ApprovalState.Completed);
        Assert.Equal("workbench", Assert.Single(audit.Read()).Actor); Assert.True(audit.Verify().Passed);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Real_queue_decides_each_request_and_receives_execution_outcome(bool approve)
    {
        string root = Scratch(), pipe = "tia-gui-approval-" + Guid.NewGuid().ToString("N");
        var audit = new AuditLog(Path.Combine(root, "audit"));
        using var service = new ApprovalService(Path.Combine(root, "approval.settings"), pipe, audit);
        var arrived = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.NewRequest += (_, row) => arrived.TrySetResult(row);
        var request = PendingApproval.Create("engine", "21", "WriteFixture", "{\"blockPath\":\"PLC/DB\"}", "{\"projectFile\":\"project.ap21\"}", 5);
        var call = ApprovalClient.Wait(request, new ApprovalSettings(true, 5), CancellationToken.None, pipe, audit);
        var row = await arrived.Task.WaitAsync(TestDeadlines.Hang);
        Assert.Equal(request.RequestId, row.Id); Assert.Equal(request.PlanHash, row.PlanHash);
        Assert.Contains("project.ap21", row.Project); Assert.Single(row.Operations); Assert.Equal(1, service.PendingCount);
        Assert.True(approve ? service.Approve(row.Id) : service.Deny(row.Id)); Assert.False(service.Approve(row.Id));
        var result = await call.WaitAsync(TestDeadlines.Hang);
        Assert.Equal(approve ? null : "denied", result.Reason);
        if (approve)
        {
            await ApprovalClient.Complete(result, "partial", pipe);
            await Eventually(service, () => service.Requests.Single().State == ApprovalState.Partial);
        }
        else Assert.Equal(ApprovalState.Rejected, service.Requests.Single().State);
        Assert.True(audit.Verify().Passed);
    }
    [Fact]
    public async Task Mcp_side_cannot_decide_and_closing_workbench_refuses_pending_call()
    {
        string root = Scratch(), pipe = "tia-gui-approval-" + Guid.NewGuid().ToString("N");
        using var service = new ApprovalService(Path.Combine(root, "approval.settings"), pipe);
        using (var client = new System.IO.Pipes.NamedPipeClientStream(".", pipe, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(TestDeadlines.HangMilliseconds);
            await ApprovalFrames.Write(client, new ApprovalDecision { RequestId = "self", Decision = "granted" }, CancellationToken.None);
        }
        Assert.Empty(service.Requests);
        var arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.NewRequest += (_, _) => arrived.TrySetResult(true);
        var request = PendingApproval.Create("foundation", "19", "WriteFixture", "{}", null, 5);
        var call = ApprovalClient.Wait(request, new ApprovalSettings(true, 5), CancellationToken.None, pipe);
        await arrived.Task.WaitAsync(TestDeadlines.Hang); service.Dispose();
        Assert.Equal("workbench-unavailable", (await call.WaitAsync(TestDeadlines.Hang)).Reason);
        Assert.All(service.Requests, r => Assert.Equal(ApprovalState.Disconnected, r.State));
    }
    [Fact]
    public void Real_settings_survive_reopen_and_log_switches()
    {
        string root = Scratch(), path = Path.Combine(root, "approval.settings"); var audit = new AuditLog(Path.Combine(root, "audit"));
        using (var service = new ApprovalService(path, "tia-gui-approval-" + Guid.NewGuid().ToString("N"), audit))
        { service.TimeoutSeconds = 300; service.Enabled = false; Assert.False(service.Enabled); }
        using (var service = new ApprovalService(path, "tia-gui-approval-" + Guid.NewGuid().ToString("N"), audit))
        { Assert.False(service.Enabled); Assert.Equal(300, service.TimeoutSeconds); service.Enabled = true; }
        Assert.Equal(2, audit.Read().Count(r => r.Event == "approval-switch"));
    }
    [Theory, InlineData(false), InlineData(true)]
    public async Task Credential_decision_returns_only_requested_values_and_remembers_only_on_opt_in(bool remember)
    {
        string root = Scratch(), pipe = "tia-gui-credential-" + Guid.NewGuid().ToString("N");
        string value = Guid.NewGuid().ToString("N");
        using var traceText = new StringWriter();
        using var listener = new System.Diagnostics.TextWriterTraceListener(traceText);
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            var audit = new AuditLog(Path.Combine(root, "audit"));
            using var service = new ApprovalService(Path.Combine(root, "approval.settings"), pipe, audit);
            var arrived = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.NewRequest += (_, row) => arrived.TrySetResult(row);
            var request = PendingApproval.Create("foundation", "21", "GetPlcWebVars", """{"host":"127.0.0.1","password":"workbench:admin"}""", null, 120);
            var call = ApprovalClient.Wait(request, new ApprovalSettings(true, 120), CancellationToken.None, pipe, audit);
            var row = await arrived.Task.WaitAsync(TestDeadlines.Hang);
            Assert.Equal(new[] { "admin" }, row.CredentialReferences);
            var remembered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.Credentials.NamesChanged += () => remembered.TrySetResult();
            Assert.False(service.Approve(row.Id));
            Assert.True(service.Approve(row.Id, new System.Collections.Generic.Dictionary<string, string> { ["admin"] = value }, remember));
            var result = await call.WaitAsync(TestDeadlines.Hang);
            Assert.Null(result.Reason);
            Assert.True(result.Credentials?.Count == 1 && result.Credentials["admin"] == value);
            result.ClearCredentials();
            Assert.Null(result.Credentials);
            // The Workbench remembers an opted-in credential only after its answer was written to the pipe, and the host can read
            // that answer first: wait for the store's own notice rather than for the host's reply.
            if (remember) await remembered.Task.WaitAsync(TestDeadlines.Hang);
            Assert.Equal(remember, service.Credentials.TryGet("admin", out var saved));
            if (remember)
            {
                Assert.True(saved == value);
                Assert.Equal("GetPlcWebVars · host=\"127.0.0.1\"", service.Credentials.Target("admin"));
            }
            if (remember)
            {
                Assert.Null(service.Credentials.ForDecision(row with { CredentialTargetId = "different-destination" }, null));
                Assert.Null(service.Credentials.ForDecision(row with { Operations = [row.Operations[0] with { Tool = "GetPlcWebDiagnostics" }] }, null));
            }
            listener.Flush();
            foreach (string projection in new[] { System.Text.Json.JsonSerializer.Serialize(service.Requests), request.ParametersJson, traceText.ToString() })
            {
                bool disclosed = projection.Contains(value, StringComparison.Ordinal);
                Assert.False(disclosed, "A credential appeared outside the granted decision.");
            }
            await ApprovalClient.Complete(result, "succeeded", pipe);
            await Eventually(service, () => service.Requests.Single().State == ApprovalState.Completed);
            var nextRow = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.NewRequest += (_, next) => nextRow.TrySetResult(next);
            var nextRequest = PendingApproval.Create("foundation", "21", "GetPlcWebVars", """{"host":"127.0.0.1","password":"workbench:admin"}""", null, 120);
            var nextCall = ApprovalClient.Wait(nextRequest, new ApprovalSettings(false, 120), CancellationToken.None, pipe, audit);
            var nextId = (await nextRow.Task.WaitAsync(TestDeadlines.Hang)).Id;
            Assert.False(nextCall.IsCompleted);
            Assert.Equal(remember, service.Approve(nextId));
            if (!remember) Assert.True(service.Deny(nextId));
            using var nextResult = await nextCall.WaitAsync(TestDeadlines.Hang);
            Assert.False(nextResult.Disabled);
            if (remember) Assert.True(nextResult.Reason == null && nextResult.Credentials?["admin"] == value);
            else { Assert.Equal("denied", nextResult.Reason); Assert.Null(nextResult.Credentials); }
            if (remember)
            {
                await ApprovalClient.Complete(nextResult, "succeeded", pipe);
                await Eventually(service, () => service.Requests.Single(request => request.Id == nextId).State == ApprovalState.Completed);
                var changed = new TaskCompletionSource<ApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                service.NewRequest += (_, next) => changed.TrySetResult(next);
                var insecure = PendingApproval.Create("foundation", "21", "GetPlcWebVars",
                    """{"host":"127.0.0.1","password":"workbench:admin","ignoreCertificateErrors":true}""", null, 120);
                var attempt = ApprovalClient.Wait(insecure, new ApprovalSettings(true, 120), CancellationToken.None, pipe, audit);
                var weaker = await changed.Task.WaitAsync(TestDeadlines.Hang);
                Assert.Equal(row.CredentialTarget, weaker.CredentialTarget);
                Assert.NotEqual(row.CredentialTargetId, weaker.CredentialTargetId);
                Assert.Equal(new[] { "ignoreCertificateErrors" }, weaker.CredentialTransportFlags);
                Assert.True(service.CanDecide(weaker.Id));
                Assert.False(service.Approve(weaker.Id));
                Assert.True(service.Deny(weaker.Id));
                using var denied = await attempt.WaitAsync(TestDeadlines.Hang);
                Assert.Equal("denied", denied.Reason);
                Assert.Null(denied.Credentials);
            }
            service.Dispose();
            Assert.Empty(service.Credentials.Names);
            Assert.False(service.Credentials.TryGet("admin", out _));
        }
        finally { System.Diagnostics.Trace.Listeners.Remove(listener); }
    }

    [Fact]
    public async Task Disconnect_before_delivery_does_not_remember_an_approved_credential()
    {
        string root = Scratch(), pipe = "tia-gui-credential-" + Guid.NewGuid().ToString("N");
        using var service = new ApprovalService(Path.Combine(root, "approval.settings"), pipe);
        using var client = new System.IO.Pipes.NamedPipeClientStream(".", pipe, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous);
        var granted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.NewRequest += (_, row) =>
        {
            // The service has read the whole request; the host disappears only after its own write returned, never mid-flush.
            Assert.True(written.Task.Wait(TestDeadlines.Hang));
            client.Dispose();
            granted.SetResult(service.Approve(row.Id, new System.Collections.Generic.Dictionary<string, string> { ["test"] = "fixture-value" }, true));
        };
        using var timeout = new CancellationTokenSource(TestDeadlines.Hang);
        await client.ConnectAsync(timeout.Token);
        await ApprovalFrames.Write(client, PendingApproval.Create("foundation", "21", "GetPlcWebVars",
            """{"password":"workbench:test"}""", null, 120), timeout.Token);
        written.SetResult();
        Assert.True(await granted.Task.WaitAsync(TestDeadlines.Hang));
        await Eventually(service, () => service.Requests.SingleOrDefault()?.State == ApprovalState.Disconnected);
        Assert.Empty(service.Credentials.Names);
    }

    private static async Task Eventually(ApprovalService service, Func<bool> check)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (check()) ready.TrySetResult(); }
        service.PropertyChanged += Changed;
        try { if (check()) ready.TrySetResult(); await ready.Task.WaitAsync(TestDeadlines.Hang); Assert.True(check()); }
        finally { service.PropertyChanged -= Changed; }
    }
}
