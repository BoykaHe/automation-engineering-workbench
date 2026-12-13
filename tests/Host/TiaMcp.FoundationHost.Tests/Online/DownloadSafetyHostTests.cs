using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.Core.Protocol.Settings;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

public sealed class DownloadSafetyHostTests
{
    [Theory]
    [InlineData("password")]
    [InlineData("moduleAccessPassword")]
    [InlineData("blockBindingPassword")]
    [InlineData("masterSecretPassword")]
    public async Task Unknown_download_retains_the_redacted_native_reply(string parameter)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        const string secret = "private-fixture-value";
        string reason = "Native transfer refused " + secret;
        var value = new OnlineDownloadResult { Ok = false, Message = "Download failed: " + reason, Errors = [reason],
            Meta = new() { ["writeAttempted"] = true, ["writeOutcomeKnown"] = false, ["success"] = false, ["nativeMessage"] = reason,
                ["plannedChanges"] = new { softwarePath = "PLC_1" }, ["moduleAccessPassword"] = secret } };
        var reply = new OnlineReply { Value = value, MayHaveChanged = true, OutcomeUnknown = true };
        using var worker = new BoundWorker { OnlineFailure = new WorkerOperationException("The write outcome is unknown.", -32603, "unknown",
            JsonSerializer.Serialize(reply)) };
        Task<ApprovalOutcome> Approve(PendingApproval pending, ApprovalSettings settings, CancellationToken token)
            => Task.FromResult(new ApprovalOutcome(pending, false, null));
        using var approvals = new ApprovalWaitScope(Approve);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: Approve);
        using var session = fixture.EnterSession();
        var args = Arguments("Intel(R) Ethernet", true);
        args[parameter] = secret;
        var preview = await Call(fixture, false, args);
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        args["dryRun"] = false;
        args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
        args["expectedProjectFile"] = BoundWorker.Project;
        var body = await Call(fixture, false, args);
        Assert.Equal(1, worker.OnlineCalls);
        Assert.Equal("unknown", (string?)body["meta"]?["outcome"]);
        Assert.Equal("OUTCOME_UNKNOWN", (string?)body["error"]?["code"]);
        Assert.Equal("Native transfer refused ••••", (string?)body["error"]?["details"]?["evidence"]?["nativeMessage"]);
        Assert.Equal("Download failed: Native transfer refused ••••", (string?)body["data"]?["message"]);
        Assert.Equal("Native transfer refused ••••", (string?)body["data"]?["errors"]?[0]);
        Assert.Equal("PLC_1", (string?)body["data"]?["plannedChanges"]?["softwarePath"]);
        Assert.False((bool?)body["data"]?["writeOutcomeKnown"]);
        Assert.DoesNotContain(secret, body.ToJsonString());
        Assert.DoesNotContain("OutcomeUnknown", body.ToJsonString());
        Assert.Null(body["data"]?["moduleAccessPassword"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("{\"Value\":{\"Ok\":false,\"Errors\":42}}")]
    public void Unknown_download_without_a_typed_value_propagates_the_original_worker_failure(string? evidence)
    {
        using var release = TiaMcp.ToolPipeline.ModelContextProtocol.HardwareContract.UseRelease("21");
        var failure = new WorkerOperationException("The write outcome is unknown.", -32603, "unknown", evidence);
        var service = new TiaMcp.ToolPipeline.Siemens.Services.OnlineDownloadService((_, _) => throw failure, () => BoundWorker.Project);
        Assert.Same(failure, Assert.Throws<WorkerOperationException>(() => service.DownloadToPlc("PLC_1")));
    }

    [Fact]
    public async Task Known_download_failure_returns_the_redacted_worker_diagnostic_in_both_error_fields()
    {
        using var targets = new OnlineTargetSettingsScope(null);
        const string secret = "private-fixture-value";
        var value = new OnlineDownloadResult { Ok = false, State = "Error", Message = "Download failed.", Errors = ["Download failed."],
            Meta = new() { ["success"] = false, ["nativeMessage"] = "Native transfer refused " + secret } };
        using var worker = new BoundWorker { OnlineResult = new OnlineReply { Value = value } };
        Task<ApprovalOutcome> Approve(PendingApproval pending, ApprovalSettings settings, CancellationToken token)
            => Task.FromResult(new ApprovalOutcome(pending, false, null));
        using var approvals = new ApprovalWaitScope(Approve);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: Approve);
        using var session = fixture.EnterSession();
        var args = Arguments("Intel(R) Ethernet", true);
        args["moduleAccessPassword"] = secret;
        var preview = await Call(fixture, false, args);
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        args["dryRun"] = false;
        args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
        args["expectedProjectFile"] = BoundWorker.Project;
        var body = await Call(fixture, false, args);
        Assert.Equal(1, worker.OnlineCalls);
        Assert.Equal("failed", (string?)body["meta"]?["outcome"]);
        Assert.Equal("NATIVE_OPERATION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("Native transfer refused ••••", (string?)body["error"]?["details"]?["nativeMessage"]);
        Assert.Equal("Native transfer refused ••••", (string?)body["error"]?["details"]?["evidence"]?["nativeMessage"]);
        Assert.DoesNotContain(secret, body.ToJsonString());
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public async Task Download_approval_card_identifies_the_target_and_masks_the_password(bool nested, bool simulated)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        const string password = "fixture-download-password";
        var previous = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        var cards = new List<(PendingApproval Card, ApprovalSettings Settings)>();
        try
        {
            new ApprovalSettings(true, 1, 137).Save(ApprovalSettings.SettingsPath);
            using var evidence = TiaMcp.Logic.Siemens.DownloadTargetPolicy.UseSources(
                () => simulated ? DownloadSafetyPolicyTests.RunningInstance("192.0.2.10") : null,
                _ => TiaMcp.Tests.Shared.DownloadTargetCases.Network());
            Task<ApprovalOutcome> Wait(PendingApproval pending, ApprovalSettings settings, CancellationToken token)
            {
                cards.Add((pending, settings));
                return Task.FromResult(new ApprovalOutcome(pending, false, "denied"));
            }
            using var waitScope = new ApprovalWaitScope(Wait);
            using var worker = new BoundWorker { Simulated = simulated };
            using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: Wait);
            using var session = fixture.EnterSession();
            var args = Arguments(simulated ? "PLCSIM" : "Intel(R) Ethernet", !simulated);
            args["password"] = password;
            var preview = await Call(fixture, nested, args);
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            Assert.Empty(cards);
            args["dryRun"] = false;
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["expectedProjectFile"] = BoundWorker.Project;
            var result = await Call(fixture, nested, args);
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)result["error"]?["code"]);
            var (pending, settings) = Assert.Single(cards);
            Assert.True(settings.Enabled);
            Assert.Equal(137, settings.OnlinePlanLifetimeSeconds);
            var card = JsonNode.Parse(pending.ParametersJson)!;
            Assert.Equal(simulated ? "plcsim" : "physical", (string?)card["onlineTarget"]?["kind"]);
            Assert.Equal("192.0.2.10", (string?)card["onlineTarget"]?["targetIpAddress"]);
            Assert.Equal("••••", (string?)card["password"]);
            Assert.Contains("192.0.2.10", pending.Operations.Single().Target);
            Assert.DoesNotContain(password, pending.ParametersJson + pending.ProjectIdentity);
            Assert.Equal(0, worker.OnlineCalls);
            Assert.DoesNotContain("APPROVAL_DISABLED", result.ToJsonString(), StringComparison.Ordinal);
        }
        finally { previous.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public async Task Removed_credential_refuses_download_before_simulator_evidence_or_approval(bool nested, bool dryRun)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        int approvals = 0;
        Task<ApprovalOutcome> Wait(PendingApproval pending, ApprovalSettings settings, CancellationToken token)
        {
            approvals++;
            return Task.FromResult(new ApprovalOutcome(pending, false, "denied"));
        }
        using var waitScope = new ApprovalWaitScope(Wait);
        using var worker = new BoundWorker();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: Wait);
        var args = Arguments("PLCSIM", true);
        args["dryRun"] = dryRun;
        args["moduleAccessPassword"] = "vault:old";
        var result = await Call(fixture, nested, args);
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Equal("vault references were removed (ADR 0035); pass the credential directly", (string?)result["error"]?["message"]);
        Assert.Equal(nested ? "/arguments/moduleAccessPassword" : "/moduleAccessPassword", (string?)result["error"]?["details"]?["parameter"]);
        Assert.Equal(0, approvals);
        Assert.Equal(0, worker.Listings);
        Assert.Equal(0, worker.Calls);
    }

    public static IEnumerable<object[]> CollidingInstances => from nested in new[] { false, true }
        from sample in new[] { ("Intel(R) Ethernet", (System.Net.NetworkInformation.OperationalStatus?)null),
            ("", (System.Net.NetworkInformation.OperationalStatus?)null),
            ("PLCSIM", System.Net.NetworkInformation.OperationalStatus.Up),
            ("PLCSIM", System.Net.NetworkInformation.OperationalStatus.Down),
            ("", System.Net.NetworkInformation.OperationalStatus.Down) }
        select new object[] { nested, sample.Item1, sample.Item2! };

    [Theory, MemberData(nameof(CollidingInstances))]
    public async Task Running_instance_with_a_physical_route_still_requires_confirmation_and_approval(bool nested, string adapter,
        System.Net.NetworkInformation.OperationalStatus? physical)
    {
        using var settings = new OnlineTargetSettingsScope(null);
        var before = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        int waits = 0;
        try
        {
            new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
            Task<ApprovalOutcome> Wait(PendingApproval pending, ApprovalSettings current, CancellationToken token)
            {
                Assert.True(current.Enabled);
                waits++;
                return Task.FromResult(new ApprovalOutcome(pending, false, "workbench-unavailable"));
            }
            using var evidence = TiaMcp.Logic.Siemens.DownloadTargetPolicy.UseSources(
                () => DownloadSafetyPolicyTests.RunningInstance("192.0.2.10"),
                _ => TiaMcp.Tests.Shared.DownloadTargetCases.Network(physical));
            using var waitScope = new ApprovalWaitScope(Wait);
            using var worker = new BoundWorker { Simulated = true };
            using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: Wait);
            using var session = fixture.EnterSession();
            var args = Arguments(adapter, false);
            args["dryRun"] = false;
            var refused = await Call(fixture, nested, args);
            Assert.False((bool?)refused["ok"]);
            Assert.Contains("confirmPhysicalTarget=true", refused.ToJsonString(), StringComparison.Ordinal);
            Assert.Equal(0, waits);
            Assert.Equal(0, worker.OnlineCalls);
            args["dryRun"] = true;
            args["confirmPhysicalTarget"] = true;
            var preview = await Call(fixture, nested, args);
            Assert.Equal("physical", (string?)preview["data"]?["targetKind"]);
            args["dryRun"] = false;
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["expectedProjectFile"] = BoundWorker.Project;
            var result = await Call(fixture, nested, args);
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)result["error"]?["code"]);
            Assert.Equal(1, waits);
            Assert.Equal(0, worker.OnlineCalls);
        }
        finally { before.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory]
    [InlineData("14sp1", "192.0.2.10", false)]
    [InlineData("21", "192.0.2.10", true)]
    [InlineData("21", "host.invalid", false)]
    public async Task Simulator_evidence_does_not_dispatch_for_unavailable_or_refused_addresses(string release, string target, bool denied)
    {
        using var settings = new OnlineTargetSettingsScope(denied ? "target=198.51.100.1\n" : null);
        using var worker = new BoundWorker();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker);
        using var session = fixture.EnterSession();
        var args = Arguments("PLCSIM", false);
        args["targetIpAddress"] = target;
        var result = await Call(fixture, true, args);
        Assert.False((bool?)result["ok"]);
        Assert.Equal(0, worker.Listings);
        Assert.Equal(0, worker.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Physical_confirmation_refuses_before_approval_or_worker(bool nested)
    {
        using var settings = new OnlineTargetSettingsScope(null);
        int waits = 0;
        using var worker = new BoundWorker();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker,
            approvalWait: (pending, current, token) => { waits++; return Task.FromResult(new ApprovalOutcome(pending, false, "denied")); });
        using var session = fixture.EnterSession();
        var args = Arguments("PLCSIM", false);
        args["dryRun"] = false;
        var result = await Call(fixture, nested, args);
        Assert.False((bool?)result["ok"]);
        Assert.Equal("not-started", (string?)result["meta"]?["execution"]);
        Assert.Contains("confirmPhysicalTarget=true", result.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(0, waits);
        Assert.Equal(0, worker.Calls);
    }

    [Theory]
    [InlineData("15.1", false)]
    [InlineData("16", false)]
    [InlineData("17", false)]
    [InlineData("18", false)]
    [InlineData("19", false)]
    [InlineData("20", false)]
    [InlineData("21", false)]
    [InlineData("21", true)]
    public async Task Approval_off_physical_download_still_waits_and_unavailable_refuses(string release, bool nested)
    {
        using var settings = new OnlineTargetSettingsScope(null);
        var before = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        int waits = 0;
        try
        {
            new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
            Task<ApprovalOutcome> Wait(PendingApproval pending, ApprovalSettings current, CancellationToken token)
            {
                Assert.True(current.Enabled);
                waits++;
                return Task.FromResult(new ApprovalOutcome(pending, false, "workbench-unavailable"));
            }
            using var waitScope = new ApprovalWaitScope(Wait);
            using var worker = new BoundWorker();
            using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker, approvalWait: Wait);
            using var session = fixture.EnterSession();
            var args = Arguments("", true);
            var preview = await Call(fixture, nested, args);
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            Assert.Equal("physical", (string?)preview["data"]?["targetKind"]);
            Assert.True((bool?)preview["data"]?["requiresPhysicalConfirmation"]);
            Assert.Contains("confirmPhysicalTarget=true", (string?)preview["data"]?["executionRequirement"], StringComparison.Ordinal);
            Assert.NotNull(preview["data"]?["localNetwork"]?["adapters"]);
            Assert.Equal(0, waits);
            args["dryRun"] = false;
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["expectedProjectFile"] = BoundWorker.Project;
            var result = await Call(fixture, nested, args);
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)result["error"]?["code"]);
            Assert.Equal("workbench-unavailable", (string?)result["error"]?["details"]?["reason"]);
            Assert.Equal(1, waits);
            Assert.Equal(0, worker.OnlineCalls);
            Assert.DoesNotContain("APPROVAL_DISABLED", result.ToJsonString(), StringComparison.Ordinal);
        }
        finally { before.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approval_off_PLCSIM_download_has_no_enabled_wait(bool nested)
    {
        using var settings = new OnlineTargetSettingsScope(null);
        var before = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        int waits = 0;
        try
        {
            new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
            Task<ApprovalOutcome> Wait(PendingApproval pending, ApprovalSettings current, CancellationToken token)
            {
                if (current.Enabled) waits++;
                return Task.FromResult(new ApprovalOutcome(pending, !current.Enabled, null));
            }
            using var waitScope = new ApprovalWaitScope(Wait);
            using var worker = new BoundWorker { Simulated = true };
            using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: Wait);
            using var session = fixture.EnterSession();
            var args = Arguments("Siemens PLCSIM Virtual Ethernet Adapter", false);
            var preview = await Call(fixture, nested, args);
            Assert.Equal("plcsim", (string?)preview["data"]?["targetKind"]);
            args["dryRun"] = false;
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["expectedProjectFile"] = BoundWorker.Project;
            var result = await Call(fixture, nested, args);
            Assert.True((bool?)result["ok"], result.ToJsonString());
            Assert.Equal(0, waits);
            Assert.Equal(1, worker.OnlineCalls);
            Assert.Contains("APPROVAL_DISABLED", result.ToJsonString(), StringComparison.Ordinal);
        }
        finally { before.Save(ApprovalSettings.SettingsPath); }
    }

    [Fact]
    public async Task Simulator_only_write_keeps_disabled_effective_settings()
    {
        var before = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        var previous = Host.ApprovalWaitOverrideForTests;
        try
        {
            new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
            using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
            using var session = fixture.EnterSession();
            int enabledWaits = 0;
            Host.ApprovalWaitOverrideForTests = (pending, current, token) =>
            {
                if (current.Enabled) enabledWaits++;
                return Task.FromResult(new ApprovalOutcome(pending, !current.Enabled, null));
            };
            var outcome = await Host.WaitForApproval("WritePlcSimAdvancedTags", "{\"dryRun\":false}", CancellationToken.None);
            Assert.True(outcome!.Disabled);
            Assert.Equal(0, enabledWaits);
        }
        finally { Host.ApprovalWaitOverrideForTests = previous; before.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Expired_plan_refuses_before_write_even_when_it_expires_during_approval(bool nested, bool duringApproval)
    {
        using var settings = new OnlineTargetSettingsScope(null);
        var before = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        var previousClock = Host.OnlinePlanClockForTests;
        var now = DateTimeOffset.Parse("2026-11-17T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        int waits = 0;
        try
        {
            new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
            Host.OnlinePlanClockForTests = () => now;
            Task<ApprovalOutcome> Wait(PendingApproval pending, ApprovalSettings current, CancellationToken token)
            {
                waits++;
                Assert.True(current.Enabled);
                now = now.AddMinutes(15);
                return Task.FromResult(new ApprovalOutcome(pending, false, null));
            }
            using var waitScope = new ApprovalWaitScope(Wait);
            using var worker = new BoundWorker();
            using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker, approvalWait: Wait);
            using var session = fixture.EnterSession();
            var args = Arguments("Intel(R) Ethernet", true);
            var preview = await Call(fixture, nested, args);
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            Assert.NotNull(preview["data"]?["expiresUtc"]);
            args["dryRun"] = false;
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["expectedProjectFile"] = BoundWorker.Project;
            if (!duringApproval) now = now.AddMinutes(15);
            var result = await Call(fixture, nested, args);
            Assert.Equal("PLAN_STALE", (string?)result["error"]?["code"]);
            Assert.Equal("expired", (string?)result["error"]?["details"]?["reason"]);
            Assert.Equal("not-started", (string?)result["meta"]?["execution"]);
            Assert.Equal(duringApproval ? 1 : 0, waits);
            Assert.Equal(0, worker.OnlineCalls);
        }
        finally { Host.OnlinePlanClockForTests = previousClock; before.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory]
    [InlineData("SetPlcWatchTableModifyValue", true)]
    [InlineData("ManageOnlineDriveFunctions", true)]
    [InlineData("ManageOnlineDriveFunctions", false)]
    public void Every_online_plan_hash_uses_the_same_expiry_rule(string tool, bool writing)
    {
        var previousClock = Host.OnlinePlanClockForTests;
        var now = DateTimeOffset.Parse("2026-11-17T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            Host.OnlinePlanClockForTests = () => now;
            using var worker = new BoundWorker();
            using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker);
            using var session = fixture.EnterSession();
            var args = new { softwarePath = "PLC_1", action = writing ? "change" : "read" };
            var preview = Host.RunWritePreview(tool, true, args, () => Host.V4Result(tool, new JsonObject()), writing: writing);
            string hash = (string)preview.Structured()!["data"]!["planHash"]!;
            Assert.NotNull(preview.Structured()!["data"]!["expiresUtc"]);
            now = now.AddMinutes(15);
            int issued = 0;
            var result = Host.RunWritePreview(tool, false, args, () => { issued++; return Host.V4Result(tool, new JsonObject()); },
                hash, BoundWorker.Project, writing);
            Assert.Equal("PLAN_STALE", (string?)result.Structured()?["error"]?["code"]);
            Assert.Equal("expired", (string?)result.Structured()?["error"]?["details"]?["reason"]);
            Assert.Equal(0, issued);
        }
        finally { Host.OnlinePlanClockForTests = previousClock; }
    }

    [Fact]
    public void A_second_preview_does_not_renew_the_first_preview_hash()
    {
        var previousClock = Host.OnlinePlanClockForTests;
        var now = DateTimeOffset.Parse("2026-11-17T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            Host.OnlinePlanClockForTests = () => now;
            using var worker = new BoundWorker();
            using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker);
            using var session = fixture.EnterSession();
            var args = new { softwarePath = "PLC_1", pgPcInterface = "PLCSIM" };
            var first = Host.RunWritePreview("DownloadPlc", true, args, () => throw new InvalidOperationException());
            string firstHash = (string)first.Structured()!["data"]!["planHash"]!;
            now = now.AddMinutes(15);
            var second = Host.RunWritePreview("DownloadPlc", true, args, () => throw new InvalidOperationException());
            string secondHash = (string)second.Structured()!["data"]!["planHash"]!;
            Assert.NotEqual(firstHash, secondHash);
            int issued = 0;
            ModelContextProtocol.Protocol.CallToolResult Execute() { issued++; return Host.V4Result("DownloadPlc", new JsonObject()); }
            var expired = Host.RunWritePreview("DownloadPlc", false, args, Execute, firstHash, BoundWorker.Project);
            Assert.Equal("expired", (string?)expired.Structured()?["error"]?["details"]?["reason"]);
            Assert.Equal(0, issued);
            var current = Host.RunWritePreview("DownloadPlc", false, args, Execute, secondHash, BoundWorker.Project);
            Assert.True((bool?)current.Structured()?["ok"], current.Structured()?.ToJsonString());
            Assert.Equal(1, issued);
        }
        finally { Host.OnlinePlanClockForTests = previousClock; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Download_service_carries_the_physical_confirmation_to_the_worker(bool confirmed)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        JsonNode? request = null;
        var service = new TiaMcp.ToolPipeline.Siemens.Services.OnlineDownloadService((operation, arguments) =>
        {
            Assert.Equal("plc-online.ExecuteOnline", operation);
            request = arguments["request"]!.DeepClone();
            return new JsonObject { ["Value"] = new JsonObject { ["Ok"] = true, ["State"] = "Success" } };
        }, () => BoundWorker.Project);
        service.DownloadToPlc("PLC_1", targetIpAddress: "192.0.2.10", confirmPhysicalTarget: confirmed);
        Assert.Equal(confirmed, (bool?)request?["ConfirmPhysicalTarget"]);
        Assert.Equal("192.0.2.10", (string?)request?["TargetIpAddress"]);
    }

    [Fact]
    public void Online_write_preview_past_half_life_returns_a_fresh_plan_to_the_caller()
    {
        var previousClock = Host.OnlinePlanClockForTests;
        var now = DateTimeOffset.Parse("2026-11-17T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            Host.OnlinePlanClockForTests = () => now;
            using var worker = new BoundWorker();
            using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker);
            using var session = fixture.EnterSession();
            var args = new { softwarePath = "PLC_1", targetIpAddress = "192.0.2.10" };
            var first = Host.RunWritePreview("DownloadPlc", true, args, () => throw new InvalidOperationException()).Structured()!["data"]!;
            now = now.AddSeconds(451);
            var fresh = Host.RunWritePreview("DownloadPlc", true, args, () => throw new InvalidOperationException()).Structured()!["data"]!;
            Assert.NotEqual((string?)first["planHash"], (string?)fresh["planHash"]);
            Assert.NotEqual((string?)first["expiresUtc"], (string?)fresh["expiresUtc"]);
            Assert.Equal(now.AddSeconds(900), DateTimeOffset.Parse((string)fresh["expiresUtc"]!, System.Globalization.CultureInfo.InvariantCulture));
        }
        finally { Host.OnlinePlanClockForTests = previousClock; }
    }

    [Fact]
    public async Task Host_simulator_evidence_uses_the_existing_instance_listing_with_state()
    {
        using var worker = new ListingWorker();
        var services = FoundationHostPorts.CreateServices(worker, "21", () => new JsonObject(), null);
        var instances = await services.ReadSimulatorInstances(CancellationToken.None);
        using var evidence = TiaMcp.Logic.Siemens.DownloadTargetPolicy.UseSources(() => instances,
            _ => TiaMcp.Tests.Shared.DownloadTargetCases.Network());
        Assert.Equal(1, worker.Calls);
        Assert.Equal("plcsim", TiaMcp.Logic.V4.HostBehavior.DownloadTargetKind("192.0.2.10", "PLCSIM"));
        Assert.Equal("physical", TiaMcp.Logic.V4.HostBehavior.DownloadTargetKind("192.0.2.11", "PLCSIM"));
    }

    [Theory]
    [InlineData("14sp1")]
    [InlineData("15.1")]
    [InlineData("16")]
    [InlineData("17")]
    [InlineData("18")]
    [InlineData("19")]
    [InlineData("20")]
    [InlineData("21")]
    public async Task Download_guides_are_served_with_exact_release_availability(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        foreach (string topic in new[] { "download-physical", "download-plcsim" })
        {
            var result = await fixture.Call("GetToolUsage", new { exampleId = "sequence/" + topic, exampleKind = "all" });
            Assert.True((bool?)result.Structured()?["ok"], result.Structured()?.ToJsonString());
            var guide = Assert.Single(result.Structured()!["data"]!["examples"]!.AsArray())!;
            Assert.Equal(topic == "download-physical" ? release != "14sp1" : release is "20" or "21", (bool?)guide["available"]);
            Assert.Contains("V14 SP1", (string?)guide["notes"], StringComparison.Ordinal);
            var steps = guide["steps"]!.AsArray();
            int compile = steps.Select((step, index) => (step, index)).Single(row => (string?)row.step!["tool"] == "CompilePlcSoftware").index;
            Assert.Equal("SaveProject", (string?)steps[compile + 1]!["tool"]);
            if (topic == "download-physical")
                Assert.All(steps.Where(step => (string?)step!["tool"] == "DownloadPlc"),
                    step => Assert.True((bool?)step!["arguments"]?["confirmPhysicalTarget"]));
            if (topic == "download-plcsim")
                Assert.All(steps.Where(step => (string?)step!["tool"] is "DownloadPlc" or "ConnectOnlinePlc"),
                    step => Assert.Equal("PLCSIM", (string?)step!["arguments"]?["pgPcInterface"]));
            Assert.All(steps.Where(step => step?["arguments"]?["trustDeviceCertificate"] != null),
                step => Assert.False((bool?)step!["arguments"]!["trustDeviceCertificate"]));
        }
        if (release != "14sp1")
        {
            var usage = (await fixture.Call("GetToolUsage", new { toolName = "DownloadPlc" })).Structured()!;
            Assert.True((bool?)usage["ok"], usage.ToJsonString());
            Assert.Equal("<exact PG/PC interface name from ListTransferRoutes>",
                (string?)usage["data"]?["example"]?["request"]?["params"]?["arguments"]?["pgPcInterface"]);
        }
        Assert.Equal(0, fixture.Worker.Calls);
    }

    private static async Task<JsonNode> Call(VersionControlAdmissionTests.FileToolFixture fixture, bool nested, JsonObject args)
        => (await fixture.Call(nested ? "CallTool" : "DownloadPlc", nested ? new { name = "DownloadPlc", arguments = args } : (object)args))
            .Structured()!;

    private static JsonObject Arguments(string adapter, bool confirmed) => new() { ["softwarePath"] = "PLC_1",
        ["targetIpAddress"] = "192.0.2.10", ["pgPcInterface"] = adapter, ["confirmPhysicalTarget"] = confirmed, ["dryRun"] = true };

    private sealed class ApprovalWaitScope : IDisposable
    {
        private readonly Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>>? previous
            = Host.ApprovalWaitOverrideForTests;
        internal ApprovalWaitScope(Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>> wait)
            => Host.ApprovalWaitOverrideForTests = wait;
        public void Dispose() => Host.ApprovalWaitOverrideForTests = previous;
    }

    private sealed class ListingWorker : IFoundationWorker
    {
        internal int Calls;
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            Calls++;
            Assert.Equal("runtime-channels.ExecutePlcSimAdvanced", operation);
            Assert.Equal("ReadPlcSimAdvancedInstances", (string?)arguments["request"]?["operation"]);
            Assert.True((bool?)arguments["request"]?["arguments"]?["includeState"]);
            return Task.FromResult<JsonNode?>(DownloadSafetyPolicyTests.RunningInstance("192.0.2.10"));
        }
        public void Dispose() { }
    }

    private sealed class BoundWorker : IFoundationWorker, TiaMcp.FoundationHost.IHostWorker
    {
        internal const string Project = "C:/Projects/fixture.ap21";
        internal int Calls, OnlineCalls, Listings;
        internal bool Simulated;
        internal WorkerOperationException? OnlineFailure;
        internal OnlineReply? OnlineResult;
        public Task<JsonObject?> ReadSimulatorInstances(CancellationToken token)
        {
            Listings++;
            return Task.FromResult(Simulated ? DownloadSafetyPolicyTests.RunningInstance("192.0.2.10") : null);
        }
        public bool Faulted => false;
        public JsonNode? Binding => new JsonObject { ["identity"] = new JsonObject { ["processId"] = 123,
            ["projectPath"] = Project, ["projectName"] = "fixture" } };
        public object SessionKey { get; } = new();
        public JsonObject Snapshot() => new() { ["readiness"] = new JsonObject { ["ready"] = true } };
        public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(Snapshot());
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new InvalidOperationException("No restart expected.");
        public Task<IDisposable> Acquire(CancellationToken token) => Task.FromResult<IDisposable>(new Lane());
        public Task<TiaMcp.FoundationHost.HostWorkerReply> Invoke(string id, string name, JsonObject args, bool preview, CancellationToken token)
            => throw new InvalidOperationException("No engine dispatch expected.");
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            Calls++;
            if (operation == "ReadState") return Task.FromResult<JsonNode?>(new JsonObject { ["ProcessId"] = 123,
                ["ProjectFile"] = Project, ["ProjectName"] = "fixture", ["IsAttached"] = true });
            Assert.Equal("plc-online.ExecuteOnline", operation);
            OnlineCalls++;
            if (OnlineFailure != null) throw OnlineFailure;
            if (OnlineResult != null) return Task.FromResult(JsonSerializer.SerializeToNode(OnlineResult));
            return Task.FromResult<JsonNode?>(new JsonObject { ["Value"] = new JsonObject { ["Ok"] = true,
                ["State"] = "Success", ["Message"] = "Synthetic download", ["Meta"] = new JsonObject() } });
        }
        public void Dispose() { }
        private sealed class Lane : IDisposable { public void Dispose() { } }
    }
}
