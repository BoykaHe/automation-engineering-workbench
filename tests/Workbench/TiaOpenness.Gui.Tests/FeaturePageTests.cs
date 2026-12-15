using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;
using Xunit;
using static TiaOpenness.Gui.Tests.WorkbenchRenderFeaturePagesTests;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class FeaturePageTests(WpfContext wpf)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancelling_a_repeat_verification_clears_the_previous_result(bool broken)
    {
        wpf.Run(() =>
        {
            var audit = new FeaturePageFixtures.Audit { Broken = broken };
            using var model = Model(audit: audit);
            WpfContext.Complete(model.AuditPage.VerifyAsync());
            Assert.True(model.AuditPage.ShowVerification);
            using var finish = new System.Threading.ManualResetEventSlim();
            audit.BeforeVerify = finish.Wait;
            var running = model.AuditPage.VerifyAsync();
            try { model.AuditPage.Verify(); }
            finally { finish.Set(); WpfContext.Complete(running); }
            Assert.True(model.AuditPage.VerificationCancelled);
            Assert.False(model.AuditPage.ShowVerification);
            Assert.False(model.AuditPage.HasVerification);
            Assert.Equal(Loc.Current["Audit.NotVerified"], model.AuditPage.VerificationText);
            Assert.DoesNotContain(model.AuditPage.AuditRows, row => row.Selected);
        });
    }

    [Fact]
    public void Environment_selection_survives_recheck_and_diagnostics_stay_on_logs_while_retention_lives_in_settings()
    {
        wpf.Run(() =>
        {
            var environment = new FeaturePageFixtures.Environment();
            var audit = new FeaturePageFixtures.Audit();
            var diagnostics = new FeaturePageFixtures.Diagnostics();
            var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false, diagnostics: diagnostics);
            try
            {
                window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), audit, environment);
                var features = window.Features;
                Assert.All(features.CheckPage.AttentionChecks, row => Assert.NotEqual(CheckStatus.Pass, row.Check.Status));
                Assert.All(features.CheckPage.PassedChecks, row => Assert.Equal(CheckStatus.Pass, row.Check.Status));
                features.CheckPage.SelectedEnvironment = features.CheckPage.AttentionChecks.Single(row => row.Check.Id == "membership");
                environment.Replace(environment.Groups.ToArray()); WpfContext.Drain();
                Assert.Equal("membership", features.CheckPage.SelectedEnvironment!.Check.Id);
                window.Navigate("Log");
                var log = (Views.LogView)window.FindName("LogContent");
                var settings = (Views.SettingsView)window.FindName("SettingsContent");
                var host = Detach(window); Layout(host);
                UnifiedDesktopTests.ClickControl((Button)log.FindName("GenerateButton")); WpfContext.Drain();
                Assert.True(features.CheckPage.DiagnosticRunning);
                Assert.Equal(Visibility.Visible, window.DiagnosticProgressCard.Visibility);
                Assert.Equal(35, Assert.Single(Descendants<ProgressBar>(window.DiagnosticProgressCard)).Value);
                Assert.False(((Button)log.FindName("GenerateButton")).IsEnabled);
                diagnostics.Complete(); WpfContext.Drain();
                Assert.True(features.CheckPage.DiagnosticDone);
                Assert.Equal(Visibility.Collapsed, window.DiagnosticProgressCard.Visibility);
                Assert.Equal(Loc.Current["Toast.Details"], window.ToastAction.Content);
                Assert.Equal(Visibility.Visible, window.ToastSecondAction.Visibility);
                Assert.Equal(Loc.Current["Feature.OpenFolder"], window.ToastSecondAction.Content);
                UnifiedDesktopTests.ClickControl(window.ToastSecondAction);
                Assert.Equal(1, diagnostics.OpenCount);
                Assert.Null(log.FindName("Size50"));
                WpfContext.Complete(features.AuditPage.SetRetentionAsync(50, true)); WpfContext.Drain();
                Assert.True(((RadioButton)settings.FindName("Size50")).IsChecked);
                WpfContext.Complete(features.AuditPage.SetRetentionAsync(10, false)); WpfContext.Drain();
                Assert.True(((RadioButton)settings.FindName("Copies10")).IsChecked);
                Assert.Same(Controls.WorkbenchCommands.ExportDiagnostics, window.EnvironmentContent.GenerateButton.Command);
                Assert.Null(((Views.AuditLogView)window.FindName("AuditContent")).FindName("Size50"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Pending_call_rows_use_the_existing_approval_navigation()
    {
        wpf.Run(() =>
        {
            var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false, FeaturePageFixtures.Approvals());
            try
            {
                window.Navigate("Calls"); var host = Detach(window); Layout(host);
                var view = (Views.AiCallsView)window.FindName("CallsContent");
                UnifiedDesktopTests.ClickControl(Descendants<Button>(view).Single(button => button.DataContext is CallRow { Pending: true }));
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("ApprovalsContent")).Visibility);
                Assert.Null(view.FindName("ConnectionCode"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Product_stubs_do_not_fabricate_history_checks_or_exports()
    {
        var approval = new ApprovalServiceStub();
        var journal = new CallJournalServiceStub();
        var audit = new AuditLogServiceStub();
        var environment = new EnvironmentCheckService();
        var diagnostics = new DiagnosticBundleService();
        Assert.Empty(approval.Requests); Assert.Empty(journal.Calls); Assert.Empty(audit.Events);
        Assert.Equal(0, approval.PendingCount); Assert.False(approval.Approve("unknown"));
        Assert.Null(audit.Verify().Passed); Assert.Empty(journal.Connection.Address);
        Assert.All(environment.Groups.SelectMany(g => g.Rows), r => Assert.Equal(CheckStatus.Unchecked, r.Status));
        Assert.IsAssignableFrom<EnvironmentCheckService>(environment);
        Assert.IsAssignableFrom<Services.DiagnosticBundleService>(diagnostics);
        Assert.Equal(DiagnosticState.Idle, diagnostics.Progress.State);
        Assert.Throws<ArgumentOutOfRangeException>(() => approval.TimeoutSeconds = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => audit.FileSizeMb = 100);
        Assert.Throws<ArgumentOutOfRangeException>(() => audit.Copies = 20);
    }

    [Fact]
    public void Approval_queue_serializes_decisions_and_never_executes_on_approval()
    {
        var now = FeaturePageFixtures.Now;
        var service = new ApprovalServiceStub(() => now);
        int received = 0; service.NewRequest += (_, _) => received++;
        service.Receive(FeaturePageFixtures.Request("one")); service.Receive(FeaturePageFixtures.Request("two"));
        Assert.Equal(2, received); Assert.Equal(2, service.PendingCount);
        Assert.False(service.Approve("two")); Assert.True(service.Approve("one"));
        Assert.Equal(ApprovalState.Approved, service.Requests[0].State);
        Assert.False(service.Approve("one")); Assert.False(service.Approve("two"));
        Assert.False(service.Transition("one", ApprovalState.Completed));
        Assert.True(service.Transition("one", ApprovalState.Executing));
        Assert.True(service.Transition("one", ApprovalState.Partial));
        Assert.True(service.Deny("two")); Assert.Equal(0, service.PendingCount);
        Assert.False(service.Transition("two", ApprovalState.Executing));
        Assert.Throws<ArgumentException>(() => service.Receive(FeaturePageFixtures.Request("one")));
    }

    [Fact]
    public void Deadline_wins_a_late_approval_and_disconnect_distinguishes_unstarted_work()
    {
        var now = FeaturePageFixtures.Now;
        var service = new ApprovalServiceStub(() => now);
        service.Receive(FeaturePageFixtures.Request("expired")); now = now.AddSeconds(118);
        Assert.False(service.Approve("expired")); Assert.Equal(ApprovalState.TimedOut, service.Requests[0].State);
        now = FeaturePageFixtures.Now;
        service.Receive(FeaturePageFixtures.Request("active")); service.Approve("active");
        service.Receive(FeaturePageFixtures.Request("waiting")); service.Disconnect();
        Assert.Equal(ApprovalState.Unknown, service.Requests[1].State);
        Assert.Equal(ApprovalState.Disconnected, service.Requests[2].State);
    }

    [Theory]
    [InlineData(ApprovalState.Rejected, "Approval.NoneExecuted")]
    [InlineData(ApprovalState.TimedOut, "Approval.NoneExecuted")]
    [InlineData(ApprovalState.Disconnected, "Approval.NoneExecuted")]
    [InlineData(ApprovalState.Unknown, "Approval.VerifyProject")]
    public void Terminal_request_notes_preserve_execution_uncertainty(ApprovalState state, string key)
    {
        wpf.Run(() =>
        {
            using var model = Model();
            var row = new ApprovalRow(FeaturePageFixtures.Request() with { State = state }, model.CollaborationPage);
            Assert.False(row.Pending); Assert.False(row.CanDecide); Assert.Equal(Loc.Current[key], row.Note);
        });
    }

    [Fact]
    public void Calls_filter_combine_and_pause_keeps_a_snapshot_until_resumed()
    {
        wpf.Run(() =>
        {
            var journal = new FeaturePageFixtures.Journal();
            using var model = Model(journal: journal);
            Assert.True(model.CollaborationPage.Calls[0].Pending);
            model.CollaborationPage.WriteOnly = true; Assert.Single(model.CollaborationPage.Calls);
            model.CollaborationPage.FailOnly = true; Assert.Empty(model.CollaborationPage.Calls);
            model.CollaborationPage.WriteOnly = false; Assert.Equal("ExportBlock", Assert.Single(model.CollaborationPage.Calls).Tool);
            model.CollaborationPage.FailOnly = false; model.CollaborationPage.Search = "listplc";
            Assert.Equal("ListPlcBlocks", Assert.Single(model.CollaborationPage.Calls).Tool);
            model.CollaborationPage.Search = ""; model.CollaborationPage.ReleaseOnly = true; model.CollaborationPage.Release = "21";
            Assert.Empty(model.CollaborationPage.Calls);
            model.CollaborationPage.Release = "14sp1"; Assert.Equal(4, model.CollaborationPage.Calls.Count);
            model.CollaborationPage.ToggleFollow(); journal.Replace([]); Assert.Equal(4, model.CollaborationPage.Calls.Count);
            Assert.False(model.CollaborationPage.FollowLatest); model.CollaborationPage.ToggleFollow();
            Assert.True(Assert.Single(model.CollaborationPage.Calls).Pending);
        });
    }

    [Fact]
    public void Display_and_copy_redact_nested_secrets_and_malformed_json()
    {
        string input = "{\"api_key\":\"private-one\",\"nested\":[{\"accessToken\":\"private-two\",\"password\":\"private-three\"}],\"headers\":{\"Authorization\":\"Bearer private-four\"},\"value\":\"Bearer private-five\",\"block\":\"Main\"}";
        string redacted = FeatureJson.Redact(input);
        Assert.DoesNotContain("private-", redacted); Assert.Contains("Main", redacted); Assert.Contains("Bearer ••••", redacted);
        Assert.Equal("••••", FeatureJson.Redact("{broken secret"));
        wpf.Run(() =>
        {
            using var model = Model(); string? copied = null; model.CheckPage.CopyText = text => copied = text;
            model.CheckPage.Copy(model.CollaborationPage.ConnectionJson); Assert.DoesNotContain("fixture-private-key", copied!);
            model.CollaborationPage.OpenCall(model.CollaborationPage.Calls.Single(c => c.Tool == "ExportBlock"));
            model.CheckPage.Copy(model.CollaborationPage.SelectedCall!.Parameters); Assert.Contains("••••", copied!);
            Assert.DoesNotContain("fixture-private-key", copied!);
        });
    }

    [Fact]
    public void Audit_verification_retention_and_jump_use_service_records()
    {
        wpf.Run(() =>
        {
            var audit = new FeaturePageFixtures.Audit();
            using var model = Model(audit: audit);
            Assert.Equal(Loc.Current["Audit.NotVerified"], model.AuditPage.VerificationText);
            WpfContext.Complete(model.AuditPage.VerifyAsync()); Assert.False(model.AuditPage.VerificationBroken);
            Assert.Equal(FeatureTone.Success, model.AuditPage.VerificationTone);
            audit.Broken = true; WpfContext.Complete(model.AuditPage.VerifyAsync()); Assert.True(model.AuditPage.VerificationBroken);
            Assert.Equal(532, model.AuditPage.JumpToBreak()!.Record.Index); Assert.Single(model.AuditPage.AuditRows, r => r.Selected);
            WpfContext.Complete(model.AuditPage.SetRetentionAsync(50, true)); WpfContext.Complete(model.AuditPage.SetRetentionAsync(10, false));
            Assert.Equal(50, audit.FileSizeMb); Assert.Equal(10, audit.Copies);
            model.CheckPage.Run(audit.OpenFolder); Assert.Equal(1, audit.OpenCount);
            model.SetVisibility(false, false, false);
            audit.Events = [];
            model.SetVisibility(false, true, false);
            Assert.False(model.AuditPage.ShowVerification);
            Assert.False(model.AuditPage.CanVerify);
            Assert.False(model.AuditPage.CanJumpToBreak);
            Assert.Null(model.AuditPage.JumpToBreak());
        });
    }

    [Fact]
    public void Copied_environment_summary_indents_evidence_under_each_nonpassing_row()
    {
        wpf.Run(() =>
        {
            var environment = new FeaturePageFixtures.Environment();
            var failed = EnvironmentCheckCatalogue.Row(new("openness-allowlist", Core.Environment.EnvironmentFindingStatus.Fail, "Fail",
                "worker.exe: no AllowList entry\r\nregistry entry missing"));
            var passed = EnvironmentCheckCatalogue.Row(new("port", Core.Environment.EnvironmentFindingStatus.Pass, "OwnService", "healthy listener PID=12"));
            var unknown = EnvironmentCheckCatalogue.Row(new("runtime", Core.Environment.EnvironmentFindingStatus.Unknown, "Unknown", "probe unavailable"));
            environment.Replace([new(LocalizedText.Literal("Environment"), [failed, passed, unknown])]);
            using var model = Model(environment: environment);
            string? copied = null;
            model.CheckPage.CopyText = text => copied = text;
            model.CheckPage.CopyEnvironmentSummary();
            string Line(EnvironmentCheck check) => check.Name.Resolve() + " · " + check.Result.Resolve();
            Assert.EndsWith(string.Join("\n", Line(failed), "  worker.exe: no AllowList entry", "  registry entry missing",
                Line(passed), Line(unknown), "  probe unavailable"), copied);
            Assert.DoesNotContain("healthy listener", copied);
        });
    }

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Chinese)]
    public void Own_service_result_names_the_MCP_service_in_each_language(AppLanguage language) =>
        wpf.RunWithLanguage(language, () =>
        {
            var row = EnvironmentCheckCatalogue.Row(new("port", Core.Environment.EnvironmentFindingStatus.Pass, "OwnService"));
            Assert.Equal(Loc.Current["Env.OwnService"], row.Result.Resolve());
            Assert.Contains("MCP", row.Result.Resolve());
            Assert.Null(row.Issue);
        });

    [Fact]
    public void Chinese_port_banner_lists_the_owners_and_keeps_path_details_in_the_evidence()
    {
        wpf.RunWithLanguage(AppLanguage.Chinese, () =>
        {
            var hidden = new Core.Environment.PortOwner("127.0.0.1:8765", 42, "service", null);
            var visible = new Core.Environment.PortOwner("[::1]:8765", 43, "host (x86)", @"C:\Apps (x86)\host (x86).exe");
            string evidence = $"http://127.0.0.1:8765/\nconfig.json\n{hidden}\n{visible}";
            var row = EnvironmentCheckCatalogue.Row(new("port", Core.Environment.EnvironmentFindingStatus.Fail, "PortUsed", evidence));
            Assert.Equal(Loc.Current.T("Shell.PortOwners", "127.0.0.1:8765 PID=42 service, [::1]:8765 PID=43 host (x86)", 8765),
                row.Issue!.Description.Resolve());
            Assert.Contains("path unavailable", row.Evidence);
            Assert.Contains(visible.ExecutablePath!, row.Evidence);
        });
    }

    [Fact]
    public void Environment_summary_and_bundle_states_follow_service_changes()
    {
        wpf.RunWithLanguage(AppLanguage.Chinese, () =>
        {
            var environment = new FeaturePageFixtures.Environment(); var diagnostics = new FeaturePageFixtures.Diagnostics();
            using var model = Model(environment: environment, diagnostics: diagnostics);
            Assert.Equal("3 项需要处理", model.CheckPage.EnvironmentSummary);
            model.CheckPage.Run(environment.Recheck); model.CheckPage.Run(() => environment.Fix("membership")); Assert.Equal(1, environment.RecheckCount);
            Assert.Equal("membership", environment.FixedId);
            Assert.True(model.CheckPage.DiagnosticIdle); model.CheckPage.Export(); Assert.True(model.CheckPage.DiagnosticRunning);
            Assert.False(model.CheckPage.DiagnosticCanStart); Assert.Equal(35, model.CheckPage.DiagnosticPercent);
            diagnostics.Complete(); Assert.True(model.CheckPage.DiagnosticDone); Assert.EndsWith(".zip", model.CheckPage.DiagnosticPath);
            environment.Replace([new(LocalizedText.Literal("TIA Portal"), [new("x", CheckStatus.Unchecked, LocalizedText.Literal("TIA"), LocalizedText.Empty, LocalizedText.Empty, LocalizedText.Empty)])]);
            Assert.Equal("未检查", model.CheckPage.EnvironmentSummary);
            Loc.Current.Language = AppLanguage.English; Assert.Equal("Not checked", model.CheckPage.EnvironmentSummary);
        });
    }

    [Fact]
    public void Real_controls_open_drawers_copy_toggle_parameters_and_deny()
    {
        wpf.Run(() =>
        {
            using var trace = new BindingPathTests.BindingTrace();
            var approvals = FeaturePageFixtures.Approvals();
            var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false, approvals);
            try
            {
                window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment(), now: () => FeaturePageFixtures.Now);
                string? copied = null; window.Features.CheckPage.CopyText = text => copied = text;
                window.Navigate("Calls"); var host = Detach(window); Layout(host);
                var calls = (Views.AiCallsView)window.FindName("CallsContent");
                UnifiedDesktopTests.ClickControl(Descendants<Button>(calls).Single(b => b.DataContext is CallRow c && c.Tool == "ExportBlock")); Layout(host);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("CallDetailContent")).Visibility);
                UnifiedDesktopTests.ClickControl(Descendants<Button>((DependencyObject)window.FindName("CallDetailContent")).Single()); Assert.Contains("••••", copied!);
                window.Features.CollaborationPage.OpenApprovals(); Layout(host);
                var drawer = (Views.ApprovalsDrawer)window.FindName("ApprovalsContent");
                var parameters = Descendants<Expander>(drawer).Single(b => Equals(b.Header, Loc.Current["Approval.Parameters"]));
                parameters.IsExpanded = true; Layout(host); Assert.True(window.Features.CollaborationPage.Requests[0].JsonOpen);
                WpfContext.WaitForDecisionGuard(drawer);
                UnifiedDesktopTests.ClickControl(Descendants<Button>(drawer).First(b => Equals(b.Content, Loc.Current["Approval.Deny"]))); Layout(host);
                Assert.Equal(0, approvals.PendingCount); Assert.True(string.IsNullOrWhiteSpace(trace.Text), trace.Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void New_request_shows_badge_and_minimized_notification_then_unsubscribes()
    {
        wpf.Run(() =>
        {
            var approvals = FeaturePageFixtures.Approvals(false); var notification = new FeaturePageFixtures.Notification();
            var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false, approvals);
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment(), notification, () => FeaturePageFixtures.Now);
            try
            {
                WpfContext.ShowWindow(window);
                approvals.Receive(FeaturePageFixtures.Request("normal")); WpfContext.Drain();
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("PendingBadge")).Visibility);
                Assert.Equal(Visibility.Collapsed, window.Toast.Visibility); Assert.Equal(0, notification.Count);
                UnifiedDesktopTests.ClickControl(window.PendingBadge);
                AssertApprovalsPage();
                window.Navigate("Calls");
                UnifiedDesktopTests.ClickControl((Button)window.FindName("PendingBadge"));
                AssertApprovalsPage();
                window.Navigate("Calls");
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("RailAgent")).Visibility);
                UnifiedDesktopTests.ClickControl((RadioButton)window.FindName("RailAgent"));
                AssertApprovalsPage();
                window.WindowState = WindowState.Minimized;
                approvals.Receive(FeaturePageFixtures.Request("minimized")); Assert.Equal(1, notification.Count);
                Assert.NotNull(notification.Balloon);
                Assert.Equal(Loc.Current.T("Approval.ToastTitle", 2), notification.Balloon.BalloonTipTitle);
                Assert.Equal(Loc.Current["Approval.ToastHelp"], notification.Balloon.BalloonTipText);
                Assert.Equal(System.Windows.Forms.ToolTipIcon.Warning, notification.Balloon.BalloonTipIcon);
                notification.ClickBalloon(); WpfContext.Drain();
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.Equal("minimized", window.Features.CollaborationPage.SelectedRequest?.Request.Id);
                Assert.True(approvals.Deny("normal")); WpfContext.Drain();
                Assert.NotNull(notification.Balloon);
                Assert.True(approvals.Deny("minimized")); WpfContext.Drain();
                Assert.Null(notification.Balloon);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("ApprovalsContent")).Visibility);
                void AssertApprovalsPage()
                {
                    Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("ApprovalsContent")).Visibility);
                    Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("DrawerOverlay")).Visibility);
                    Assert.True(((RadioButton)window.FindName("RailAgent")).IsChecked);
                    Assert.Equal("Approvals", window.CurrentPage);
                }
            }
            finally { window.Close(); }
            approvals.Receive(FeaturePageFixtures.Request("after-close")); Assert.Equal(1, notification.Count);
        });
    }

    [Fact]
    public async Task Approval_events_from_a_transport_thread_are_marshaled_to_the_window()
    {
        MainWindow? window = null;
        var approvals = FeaturePageFixtures.Approvals(false);
        wpf.Run(() => window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false, approvals));
        try
        {
            await Task.Run(() => approvals.Receive(FeaturePageFixtures.Request()));
            wpf.Run(() =>
            {
                window!.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("PendingBadge")).Visibility);
                Assert.Equal(Visibility.Collapsed, window.Toast.Visibility);
            });
        }
        finally { wpf.Run(() => window!.Close()); }
    }

    [Fact]
    public void Audit_jump_scrolls_to_the_broken_record_and_environment_detail_survives_progress()
    {
        wpf.Run(() =>
        {
            var diagnostics = new FeaturePageFixtures.Diagnostics();
            var audit = new FeaturePageFixtures.Audit { Broken = true };
            audit.Events = Enumerable.Range(0, 70).Select(i => new AuditEvent(600 - i, FeaturePageFixtures.Now,
                AuditEventType.End, "record-" + i, "done", "abc123")).ToArray();
            var environment = new FeaturePageFixtures.Environment();
            var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false, diagnostics: diagnostics);
            try
            {
                window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), audit, environment);
                window.Navigate("Audit"); var host = Detach(window); Layout(host);
                var view = (Views.AuditLogView)window.FindName("AuditContent");
                UnifiedDesktopTests.ClickControl((Button)view.FindName("VerifyButton")); WpfContext.Complete(window.Features.AuditPage.VerifyAsync());
                Layout(host);
                UnifiedDesktopTests.ClickControl((Button)view.FindName("JumpButton")); Layout(host);
                Assert.True(Descendants<ScrollViewer>(view).First().VerticalOffset > 0);
                Assert.Equal(532, Assert.Single(window.Features.AuditPage.AuditRows, r => r.Selected).Record.Index);
                window.Navigate("Environment"); Layout(host);
                var envView = (Views.EnvironmentView)window.FindName("EnvironmentContent");
                window.Features.CheckPage.SelectedEnvironment = window.Features.CheckPage.AttentionChecks.Single(row => row.Check.Id == "membership");
                Layout(host);
                var expander = Descendants<Expander>(envView).First(); expander.IsExpanded = true;
                diagnostics.Export(); Layout(host); Assert.True(expander.IsExpanded); Assert.Contains(expander, Descendants<Expander>(envView));
                // The repair button shares the setup guide's confirmation: a refusal changes nothing.
                string? shown = null;
                window.ConfirmSetup = (message, _) => { shown = message; return false; };
                UnifiedDesktopTests.ClickControl(Descendants<Button>(envView)
                    .Single(b => b.DataContext is EnvironmentRow { Check.Id: "membership" }));
                Assert.Contains("net localgroup", shown);
                Assert.Null(environment.FixedId);
                window.ConfirmSetup = (_, _) => true;
                UnifiedDesktopTests.ClickControl(Descendants<Button>(envView).Single(b => b.DataContext is EnvironmentRow row && row.Check.Id == "membership"));
                Assert.Equal("membership", environment.FixedId);
            }
            finally { window.Close(); }
        });
    }

    private static FeaturePagesViewModel Model(FeaturePageFixtures.Journal? journal = null, FeaturePageFixtures.Audit? audit = null,
        FeaturePageFixtures.Environment? environment = null, FeaturePageFixtures.Diagnostics? diagnostics = null)
        => new(FeaturePageFixtures.Approvals(), journal ?? new(), audit ?? new(), environment ?? new(), diagnostics ?? new(), () => FeaturePageFixtures.Now);
}
