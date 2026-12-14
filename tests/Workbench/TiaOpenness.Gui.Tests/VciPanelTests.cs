using TiaMcp.Tests.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class VciPanelTests(WpfContext wpf)
{
    [Theory]
    [InlineData(AppLanguage.English, "Final comparison interrupted.")]
    [InlineData(AppLanguage.Chinese, "最终比较已中断。")]
    public void Sync_counts_show_when_the_final_comparison_was_interrupted(AppLanguage language, string notice)
    {
        wpf.RunWithLanguage(language, () =>
        {
            var client = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap17" } };
            bool interrupted = true;
            client.SyncHandler = (direction, preview) => Task.FromResult(new SyncResult {
                Direction = direction, DryRun = preview, Synchronized = 1, ComparisonInterrupted = interrupted, DataComplete = !interrupted });
            using var model = new MainViewModel(client, new FakeDialogService(), versionControl: client) { SelectedReleaseKey = "17" };
            model.Session.Connect.Execute(null);
            var vc = model.VersionControl;
            WpfContext.Complete(vc.VcRefreshAsync());
            vc.VcDryRun = false;
            vc.VcPush.Execute(null);
            WpfContext.Drain();
            Assert.Contains(notice, vc.SyncCounts);
            interrupted = false;
            vc.VcPush.Execute(null);
            WpfContext.Drain();
            Assert.Equal(Loc.Current.T("Project.SyncCounts", 1, 0, 0), vc.SyncCounts);
        });
    }

    [Theory]
    [InlineData(AppLanguage.English, "2 refused", "1 unknown", "1 failed")]
    [InlineData(AppLanguage.Chinese, "已拒绝 2", "结果未知 1", "失败 1")]
    public void Restore_toast_and_counts_distinguish_refusals_uncertainty_and_failures(AppLanguage language,
        string refused, string unknown, string failed)
    {
        wpf.RunWithLanguage(language, () =>
        {
            var client = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap21" } };
            client.StatusItems.Add(new MappedObjectInfo { Name = "Main", FileFormat = "SimaticSd", CompareState = VcCompareState.Unequal });
            client.DifferingItems = 1;
            client.SyncHandler = (direction, preview) =>
            {
                var result = new SyncResult { Direction = direction, DryRun = preview, Failed = preview ? 2 : 4 };
                result.Items.Add(new() { Name = "Start", Outcome = "refused" });
                result.Items.Add(new() { Name = "Cycle", Outcome = "refused" });
                if (preview)
                {
                    result.NotAttempted = 1;
                    result.Items.Add(new() { Name = "Pending", Outcome = "not-attempted" });
                }
                if (!preview)
                {
                    result.Items.Add(new() { Name = "DB", Outcome = "failed" });
                    result.Items.Add(new() { Name = "FB", Outcome = "unknown" });
                }
                return Task.FromResult(result);
            };
            using var model = new MainViewModel(client, new FakeDialogService { Result = DialogResult.OK },
                versionControl: client) { SelectedReleaseKey = "21" };
            model.Session.Connect.Execute(null);
            var vc = model.VersionControl;
            WpfContext.Complete(vc.VcRefreshAsync());
            var warnings = new List<string>();
            model.Activity.Feedback += (_, feedback) => { if (feedback.Kind == ToastKind.Warning) warnings.Add(feedback.Message.Resolve()); };
            vc.VcDryRun = true;
            vc.VcPull.Execute(null);
            WpfContext.Drain();
            Assert.Contains(refused, Assert.Single(warnings));
            Assert.Equal(Loc.Current["Vc.NotAttempted"], Assert.Single(vc.SyncRows, row => row.Name == "Pending").Outcome);
            Assert.Contains(refused, vc.SyncCounts);
            vc.VcDryRun = false;
            vc.VcPull.Execute(null);
            WpfContext.Drain();
            Assert.Contains(refused, vc.SyncCounts);
            Assert.Contains(unknown, vc.SyncCounts);
            Assert.Contains(failed, vc.SyncCounts);
            client.SyncHandler = (direction, preview) => Task.FromResult(new SyncResult { Direction = direction, DryRun = preview, Synchronized = 1 });
            vc.VcDryRun = true;
            vc.VcPull.Execute(null);
            WpfContext.Drain();
            Assert.Contains(language == AppLanguage.English ? "0 refused" : "已拒绝 0", model.Activity.Status);
        });
    }

    [Theory, InlineData("20"), InlineData("21")]
    public void Direct_restore_shows_the_refused_object_and_reason_before_confirmation(string release)
    {
        wpf.Run(() =>
        {
            var client = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap" + release } };
            client.StatusItems.Add(new MappedObjectInfo { Name = "MCP_RC_OBStart", FileFormat = "s7dcl", CompareState = VcCompareState.Unequal });
            client.StatusItems.Add(new MappedObjectInfo { Name = "Main", FileFormat = "s7dcl", CompareState = VcCompareState.Unequal });
            client.DifferingItems = 2;
            client.SyncHandler = (direction, dryRun) => Task.FromResult(new SyncResult
            {
                Direction = direction, DryRun = dryRun, Synchronized = 1, Failed = 1,
                Items = [new SyncItem { Name = "MCP_RC_OBStart", Outcome = "refused", Error = "SecondaryType = Startup" },
                    new SyncItem { Name = "Main", Outcome = dryRun ? "would sync WorkspaceToProject" : "synchronized" }]
            });
            var dialogs = new FakeDialogService();
            using var model = new MainViewModel(client, dialogs, versionControl: client) { SelectedReleaseKey = release };
            model.Session.Connect.Execute(null);
            WpfContext.Complete(model.VersionControl.VcRefreshAsync());
            model.VersionControl.VcDryRun = false;
            model.VersionControl.VcPull.Execute(null);
            WpfContext.Drain();
            string confirmation = Assert.Single(dialogs.Messages, m => m.Caption == Loc.Current["Dialog.Pull.Caption"]).Text;
            Assert.Contains("MCP_RC_OBStart", confirmation);
            Assert.Contains("SecondaryType = Startup", confirmation);
            Assert.Equal(true, Assert.Single(client.Calls, c => c.Name == "VcSync").Arguments[2]);
            Assert.Contains(model.VersionControl.SyncRows, row => row.Name == "MCP_RC_OBStart" && row.Outcome == Loc.Current["Project.SyncRefused"]);
            dialogs.Result = DialogResult.OK;
            model.VersionControl.VcPull.Execute(null);
            WpfContext.Drain();
            Assert.Equal(new object?[] { true, false }, client.Calls.Where(c => c.Name == "VcSync").Select(c => c.Arguments[2]));
        });
    }

    [Theory]
    [InlineData(AppLanguage.English, "MCP session")]
    [InlineData(AppLanguage.Chinese, "MCP 会话")]
    public void Missing_tools_notice_names_the_MCP_session(AppLanguage language, string session)
        => wpf.RunWithLanguage(language, () => Assert.Contains(session, Loc.Current["Vc.ToolsUnavailable"]));

    [Fact]
    public void Unknown_release_is_displayed_verbatim()
    {
        wpf.Run(() =>
        {
            var session = new ProjectPageInteractionTests.DocumentSession((_, _) => throw new NotSupportedException())
                { Release = "99", AdvertiseTools = false };
            using var project = new McpProjectClient(session);
            using var model = new VersionControlViewModel(new McpVersionControlClient(project), new FakeDialogService(), new WorkbenchActivity(), () => null);
            Assert.Equal(Loc.Current.T("Vc.Unavailable", "99"), model.AccessNotice);
            Assert.Empty(session.Calls);
        });
    }

    [Theory]
    [InlineData("14sp1", "Vc.Unavailable")]
    [InlineData("15.1", "Vc.Unavailable")]
    [InlineData("16", "Vc.ToolsUnavailable")]
    [InlineData("17", "Vc.ToolsUnavailable")]
    [InlineData("18", "Vc.ToolsUnavailable")]
    [InlineData("19", "Vc.ToolsUnavailable")]
    [InlineData("20", "Vc.ToolsUnavailable")]
    [InlineData("21", "Vc.ToolsUnavailable")]
    public void Missing_VCI_tools_notice_follows_the_bound_release_without_reading_the_project(string release, string expected)
    {
        wpf.Run(() =>
        {
            var session = new ProjectPageInteractionTests.DocumentSession((_, _) => throw new NotSupportedException())
                { Release = release, AdvertiseTools = false };
            using var project = new McpProjectClient(session);
            using var model = new VersionControlViewModel(new McpVersionControlClient(project), new FakeDialogService(), new WorkbenchActivity(), () => null);
            string displayName = TiaMcp.Versioning.TiaVersionCatalog.Get(release).DisplayName;
            if (expected == "Vc.Unavailable")
            {
                Assert.Contains(displayName, model.AccessNotice);
                Assert.Equal(Loc.Current.T(expected, displayName), model.AccessNotice);
            }
            else Assert.Equal(Loc.Current[expected], model.AccessNotice);
            Assert.False(model.VcRefresh.CanExecute(null));
            Assert.Empty(session.Calls);
        });
    }

    [Theory]
    [InlineData("16")][InlineData("17")][InlineData("18")][InlineData("19")][InlineData("20")][InlineData("21")]
    public void Older_release_session_without_VCI_tools_reads_nothing_and_never_uses_the_bridge(string release)
    {
        wpf.Run(() =>
        {
            var session = new ProjectPageInteractionTests.DocumentSession((_, _) => throw new NotSupportedException())
                { Release = release, AdvertiseTools = false };
            using var project = new McpProjectClient(session);
            using var vci = new McpVersionControlClient(project);
            Assert.False(vci.CanRead); Assert.False(vci.CanWrite);
            var supported = vci.VcSupportedAsync(); WpfContext.Complete(supported); Assert.False(supported.Result);
            Assert.Throws<InvalidOperationException>(() => WpfContext.Complete(vci.VcListWorkspacesAsync()));
            Assert.Throws<InvalidOperationException>(() => WpfContext.Complete(vci.VcStatusAsync("git", false)));
            Assert.Throws<InvalidOperationException>(() => WpfContext.Complete(vci.VcDiffAsync("git", null)));
            Assert.Empty(session.Calls);
        });
    }

    [Fact]
    public void Workbench_assembly_cannot_construct_the_bridge_client()
    {
        var assembly = typeof(MainViewModel).Assembly;
        var forbidden = new[] { ("TiaOpenness.Client", "TiaClient"), ("TiaOpenness.Client", "BridgeClient") };
        // Every IL or signature use of another assembly's type, including generic arguments, casts and locals, needs a TypeRef row.
        using (var stream = File.OpenRead(assembly.Location))
        using (var pe = new System.Reflection.PortableExecutable.PEReader(stream))
        {
            var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            var references = metadata.TypeReferences.Select(metadata.GetTypeReference)
                .Select(reference => (metadata.GetString(reference.Namespace), metadata.GetString(reference.Name))).ToArray();
            Assert.NotEmpty(references);
            foreach (var type in forbidden) Assert.DoesNotContain(type, references);
            Assert.DoesNotContain(references, reference => reference.Item1 == "TiaOpenness.Client");
            var assemblies = metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name)).ToArray();
            Assert.NotEmpty(assemblies);
            Assert.DoesNotContain("TiaOpenness.Client", assemblies);
            Assert.DoesNotContain("TiaOpenness.Bridge", assemblies);
        }
        Assert.DoesNotContain(assembly.GetTypes(), type => type.Name is "ReadOnlyVciBridge" or "StudioClient");
        var tokens = new[] { "TiaClient", "BridgeClient", "RequireWorkbenchBridge", "WorkbenchBridgePath", "StudioBridgeExecutable",
            "TiaOpenness.Bridge", "TiaOpenness.Client", "vc.attachReadOnly", "AttachVciReadOnlyAsync", "VciReadOnlyBinding" };
        var code = SourceScan.Code.ToArray();
        Assert.NotEmpty(code);
        foreach (var file in code)
            foreach (string token in tokens)
                Assert.False(file.Text.Contains(token, StringComparison.Ordinal), $"{file.Name} contains {token}.");
    }

    [Fact]
    public void Sync_default_previews_both_directions_and_run_keeps_overwrite_confirmation()
    {
        wpf.Run(() =>
        {
            var client = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap21" } };
            var dialogs = new FakeDialogService();
            var model = new MainViewModel(client, dialogs, versionControl: client) { SelectedReleaseKey = "21" };
            var window = new MainWindow(model, false);
            try
            {
                model.Session.Connect.Execute(null);
                window.Navigate("VersionControl"); WpfContext.Complete(model.VersionControl.VcRefreshAsync());
                var host = WorkbenchRenderTests.CreateHost(window);
                var view = (Views.VersionControlView)window.FindName("VersionControlContent");
                var buttons = WorkbenchRenderFeaturePagesTests.Descendants<Button>(view).ToArray();
                var preview = buttons.Single(button => Equals(button.Content, Localization.Loc.Current["Pages.PreviewSync"]));
                var run = buttons.Single(button => Equals(button.Content, Localization.Loc.Current["Pages.RunSync"]));
                Assert.True(preview.IsDefault); Assert.False(run.IsDefault);
                client.Calls.Clear();
                UnifiedDesktopTests.ClickControl(preview); WpfContext.Drain();
                var call = Assert.Single(client.Calls, call => call.Name == "VcSync");
                Assert.Equal(SyncDirection.ProjectToWorkspace, call.Arguments[1]); Assert.Equal(true, call.Arguments[2]);
                client.Calls.Clear();
                UnifiedDesktopTests.ClickControl(run); WpfContext.Drain();
                Assert.Equal(false, Assert.Single(client.Calls, call => call.Name == "VcSync").Arguments[2]);
                UnifiedDesktopTests.ClickControl((RadioButton)view.FindName("ToProject")); WpfContext.Drain(); host.UpdateLayout();
                client.Calls.Clear();
                UnifiedDesktopTests.ClickControl(preview); WpfContext.Drain();
                call = Assert.Single(client.Calls, call => call.Name == "VcSync");
                Assert.Equal(SyncDirection.WorkspaceToProject, call.Arguments[1]); Assert.Equal(true, call.Arguments[2]);
                client.Calls.Clear();
                UnifiedDesktopTests.ClickControl(run); WpfContext.Drain();
                Assert.DoesNotContain(client.Calls, call => call.Name == "VcSync");
                Assert.NotEmpty(dialogs.Messages);
                dialogs.Result = DialogResult.OK;
                UnifiedDesktopTests.ClickControl(run); WpfContext.Drain();
                Assert.Equal(false, Assert.Single(client.Calls, call => call.Name == "VcSync").Arguments[2]);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("16", false)][InlineData("17", false)][InlineData("18", false)][InlineData("19", false)]
    [InlineData("16", true)][InlineData("17", true)][InlineData("18", true)][InlineData("19", true)]
    public async Task Registered_older_release_tools_use_MCP_reads_and_approval_gated_writes(string release, bool candidate)
    {
        await using (var reads = new McpOperatorFixture(release) { CandidatePolicies = candidate })
        {
            reads.BindProject(); await using var client = reads.Client();
            await client.AttachAsync(Assert.Single(await client.DiscoverAsync(release)));
            using var project = new McpProjectClient(client);
            using var vci = new McpVersionControlClient(project);
            Assert.True(vci.CanRead); Assert.True(vci.CanWrite); Assert.True(await vci.VcSupportedAsync());
            Assert.Equal("git", Assert.Single(await vci.VcListWorkspacesAsync()).Name);
            Assert.Equal("Main", Assert.Single((await vci.VcStatusAsync("git", false)).Items).Name);
            Assert.Contains(reads.Calls, c => c.Name == "ListVersionControlWorkspaces");
            Assert.Contains(reads.Calls, c => c.Name == "GetVersionControlStatus");
        }
        foreach (string tool in new[] { "CreateVersionControlWorkspace", "ConnectProjectToWorkspace", "SynchronizeVersionControlWorkspace" })
        {
            await using var host = new McpOperatorFixture(release) { CandidatePolicies = candidate, HoldApproval = true };
            host.BindProject(); await using var client = host.Client();
            await client.AttachAsync(Assert.Single(await client.DiscoverAsync(release)));
            using var project = new McpProjectClient(client);
            using var vci = new McpVersionControlClient(project);
            ApprovalRequest? request = null; host.ApprovalRequested = r => request = r;
            Task pending = tool switch
            {
                "CreateVersionControlWorkspace" => vci.VcCreateWorkspaceAsync("git", host.Root),
                "ConnectProjectToWorkspace" => vci.VcMapProjectAsync("git", "Station", false),
                _ => vci.VcSyncAsync("git", SyncDirection.WorkspaceToProject, false),
            };
            await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
            Assert.False(pending.IsCompleted); Assert.Equal(0, host.ExecutedWrites);
            Assert.Equal("workbench", request?.Actor); Assert.NotNull(request?.OperatorCallId);
            Assert.Contains(host.Calls, c => c.Name == tool);
            if (!candidate && tool == "CreateVersionControlWorkspace")
            {
                Assert.Equal(new[] { tool, tool }, host.Calls.Select(c => c.Name));
                Assert.Equal(new[] { true, false }, host.Calls.Select(c => (bool)c.Arguments["dryRun"]!));
                Assert.Equal(new string('a', 64), (string?)host.Calls.Last().Arguments["expectedPlanHash"]);
            }
            host.Approval.TrySetResult(true); await pending;
            Assert.Equal(1, host.ExecutedWrites);
        }
    }

    [Theory]
    [InlineData("20", false)] [InlineData("21", false)] [InlineData("20", true)] [InlineData("21", true)]
    public async Task Engine_reads_preserve_V4_receipts_and_populate_the_real_page(string release, bool candidate)
    {
        await using var host = new McpOperatorFixture(release) { CandidatePolicies = candidate };
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(release)));
        wpf.Run(() =>
        {
            var project = new McpProjectClient(client);
            var model = new MainViewModel(project, new FakeDialogService());
            var window = new MainWindow(model, false, new ApprovalServiceStub(), new FeaturePageFixtures.Diagnostics());
            try
            {
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                WpfContext.ShowWindow(window); window.Navigate("VersionControl");
                WpfContext.Complete(model.VersionControl.VcRefreshAsync());
                var projectItem = (RadioButton)window.FindName("RailEngineering");
                Assert.Equal(Visibility.Visible, projectItem.Visibility);
                Assert.True(projectItem.IsChecked);
                Assert.Equal("VersionControl", window.CurrentPage);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("VersionControlContent")).Visibility);
                Assert.Equal("git", Assert.Single(model.VersionControl.Workspaces).Name);
                Assert.Equal("Main", Assert.Single(model.VersionControl.VcStatusItems).Name);
                Assert.True(model.VersionControl.VcPull.CanExecute(null));
                Assert.Contains(project.Receipts, r => r.Tool == "GetVersionControlStatus" && r.Json.Contains("\"schemaVersion\": 4"));
            }
            finally { window.Close(); }
        });
        Assert.Contains(host.Calls, c => c.Name == "ListVersionControlWorkspaces");
        Assert.Null(host.Start);
    }

    public static IEnumerable<object[]> Writes()
    {
        foreach (string release in new[] { "20", "21" })
            foreach (bool candidate in new[] { false, true })
                foreach (string tool in new[] { "CreateVersionControlWorkspace", "ConnectProjectToWorkspace", "SynchronizeVersionControlWorkspace" })
                    yield return [release, candidate, tool];
        // V19 registers the same tools with dryRun-only schemas.
        foreach (string tool in new[] { "CreateVersionControlWorkspace", "ConnectProjectToWorkspace", "SynchronizeVersionControlWorkspace" })
            yield return ["19", false, tool];
    }

    [Fact]
    public async Task Workbench_qualifies_stored_equal_in_status_and_sync()
    {
        const string refusal = "The file is deleted";
        await using var host = new McpOperatorFixture("17") { VciRefreshMessage = refusal };
        host.BindProject();
        await using var client = host.Client();
        await client.AttachAsync(Assert.Single(await client.DiscoverAsync("17")));
        wpf.Run(() =>
        {
            using var project = new McpProjectClient(client);
            using var model = new MainViewModel(project, new FakeDialogService());
            WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
            var vc = model.VersionControl;
            WpfContext.Complete(vc.VcRefreshAsync());
            Assert.True(vc.HasStoredEqual);
            Assert.Equal("Main", Assert.Single(vc.VcStatusItems).Name);
            vc.VcShowAll = true;
            WpfContext.Complete(vc.VcRefreshAsync());
            var row = Assert.Single(vc.VcStatusItems);
            Assert.Equal(VcCompareState.Equal, row.CompareState);
            Assert.Equal(refusal, row.RefreshMessage);
            Assert.Contains(refusal, TiaOpenness.Contracts.Rpc.BridgeJson.Serialize(row));
            Assert.DoesNotContain("RefreshMessage", TiaOpenness.Contracts.Rpc.BridgeJson.Serialize(new MappedObjectInfo()));
            Assert.DoesNotContain("RefreshMessage", TiaOpenness.Contracts.Rpc.BridgeJson.Serialize(new SyncItem()));
            Assert.True(vc.HasStoredEqual);
            Assert.Equal(Loc.Current.T("Status.StoredEqual", 1), vc.StoredEqualNotice);
            var converter = new Controls.DisplayValueConverter();
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Equal(Loc.Current["Primer.StoredEqual"], converter.Convert(row, typeof(string), "compare", culture));
            Assert.Equal(vc.StoredEqualNotice + " " + refusal, converter.Convert(row, typeof(string), "compareDetail", culture));

            foreach (var (state, key) in new[] { (VcCompareState.Unequal, "Primer.Differs"), (VcCompareState.WorkspaceFileMissing, "Primer.Missing") })
            {
                var difference = new MappedObjectInfo { CompareState = state, RefreshMessage = refusal };
                Assert.Equal(Loc.Current.T("Status.RefreshRefused", refusal), converter.Convert(difference, typeof(string), "compareDetail", culture));
                Assert.Equal(Loc.Current.T("Status.RefreshRefused", Loc.Current[key]), converter.Convert(difference, typeof(string), "compare", culture));
            }
            var finished = new TaskCompletionSource();
            vc.PropertyChanged += (_, _) => { if (vc.SyncResult != null) finished.TrySetResult(); };
            vc.VcDryRun = true;
            vc.VcPush.Execute(null);
            WpfContext.Complete(finished.Task.WaitAsync(TestDeadlines.Hang));
            Assert.Contains(vc.StoredEqualNotice, vc.SyncCounts);
            Assert.Equal(1, vc.SyncResult!.UnverifiedEqual);
            Assert.Equal(refusal, Assert.Single(vc.SyncRows).RefreshMessage);
            Assert.Equal(1, vc.SyncResult.WouldVerify);
            Assert.Contains(Loc.Current.T("Vc.WouldVerifyCount", 1), vc.SyncCounts);
            Assert.Equal("verify-before-export", Assert.Single(vc.SyncRows).RawOutcome);
            Assert.Equal("Main.xml", Assert.Single(vc.SyncRows).Name);
            int statusReads = host.Calls.Count(call => call.Name == "GetVersionControlStatus");
            var feedback = new List<ToastKind>();
            model.Activity.Feedback += (_, notice) => feedback.Add(notice.Kind);
            var completed = new TaskCompletionSource();
            vc.VcPush.CanExecuteChanged += (_, _) => { if (!vc.VcPush.IsRunning) completed.TrySetResult(); };
            vc.VcDryRun = false;
            Assert.True(vc.VcPush.CanExecute(null));
            vc.VcPush.Execute(null);
            WpfContext.Complete(completed.Task.WaitAsync(TestDeadlines.Hang));
            Assert.True(vc.SyncResult is { DryRun: false }, model.Activity.Status);
            var applied = vc.SyncResult!;
            Assert.Contains(ToastKind.Error, feedback);
            Assert.DoesNotContain(ToastKind.Success, feedback);
            Assert.DoesNotContain(Loc.Current.T("Log.CommitHint", applied.RootPath), model.Activity.Log);
            Assert.Equal(Loc.Current["Vc.NotVerified"], Assert.Single(vc.SyncRows).Outcome);
            Assert.Equal(1, applied.Failed);
            Assert.Equal(1, applied.NotVerified);
            Assert.True(host.Calls.Count(call => call.Name == "GetVersionControlStatus") > statusReads);
            Assert.Contains(Loc.Current.T("Vc.NotVerifiedCount", 1), vc.SyncCounts);
            Assert.Equal("not-verified", Assert.Single(applied.Items).Outcome);
        });
    }
    [Fact]
    public async Task Older_host_with_fourteen_unknown_comparisons_reports_incomplete_status()
    {
        await using var host = new McpOperatorFixture("18") { VciUnknownRows = true };
        host.BindProject();
        await using var client = host.Client();
        await client.AttachAsync(Assert.Single(await client.DiscoverAsync("18")));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        var report = await vci.VcStatusAsync("git", true);
        Assert.Equal(14, report.Unknown);
        Assert.Equal(0, report.Differing);
        Assert.False(report.DataComplete);
        Assert.False(report.InSync);
        wpf.Run(() =>
        {
            using var model = new MainViewModel(project, new FakeDialogService());
            WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
            WpfContext.Complete(model.VersionControl.VcRefreshAsync());
            Assert.Equal(14, model.VersionControl.VcStatusItems.Count);
            Assert.Equal(Loc.Current.T("Status.VcDifferUnknown", 14, 0, 14), model.Activity.Status);
        });
    }

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Chinese)]
    public void Diff_failure_text_differs_from_the_empty_result_text(AppLanguage language)
    {
        wpf.RunWithLanguage(language, () =>
        {
            const string detail = "git diff failed, so the workspace changes are not known. Check the repository with Git and try again.";
            var client = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap21" } };
            client.StatusItems.Add(new MappedObjectInfo { Name = "Main", FilePath = "Main", FileFormat = "s7dcl", CompareState = VcCompareState.Unequal });
            client.DifferingItems = 1;
            client.DiffFixture = new WorkspaceDiff { Available = true };
            using var model = new MainViewModel(client, new FakeDialogService(), versionControl: client) { SelectedReleaseKey = "21" };
            model.Session.Connect.Execute(null);
            var vc = model.VersionControl;
            WpfContext.Complete(vc.VcRefreshAsync());
            WpfContext.Drain();
            string unchanged = Loc.Current.T("Vc.Diff.Unchanged", "Main");
            Assert.Equal(unchanged, vc.VcDiffCaption);
            Assert.Equal(new object?[] { "git", "Main", "s7dcl" }, client.Calls.Last(c => c.Name == "VcDiff").Arguments);

            client.DiffFixture = new WorkspaceDiff { Available = false, Detail = detail };
            WpfContext.Complete(vc.VcRefreshAsync());
            WpfContext.Drain();
            Assert.NotEqual(unchanged, vc.VcDiffCaption);
            Assert.Equal(Loc.Current.T("Vc.Diff.Unavailable", "Main", detail), vc.VcDiffCaption);
            Assert.Contains("Main", vc.VcDiffCaption);
            Assert.Contains(detail, vc.VcDiffCaption);
            Assert.False(vc.HasVcDiff);
        });
    }

    // The host's ConnectProjectToWorkspace reply shape: data.evidence counts and format evidence, data.items text lines, meta.completeness.
    private static JsonObject ConnectEnvelope(bool apply, string completeness, JsonObject evidence, string[] items, string? code = null,
        string tool = "ConnectProjectToWorkspace")
    {
        evidence["planHash"] = new string('a', 64);
        var (outcome, execution) = code switch
        {
            null => ("succeeded", apply ? "completed" : "read-only"),
            "PARTIAL_FAILURE" => ("partial", "partial"),
            "OUTCOME_UNKNOWN" => ("unknown", "unknown"),
            _ => ("failed", "completed"),
        };
        JsonObject details = code switch
        {
            "PARTIAL_FAILURE" => new() { ["succeeded"] = 1, ["failed"] = 1, ["notExecuted"] = 0 },
            "OUTCOME_UNKNOWN" => new() { ["stage"] = null, ["evidence"] = new JsonObject(), ["reason"] = null },
            _ => new() { ["nativeCode"] = null, ["nativeMessage"] = "Error when calling method 'ConnectObject'", ["evidence"] = new JsonObject() },
        };
        var warnings = new JsonArray();
        if (code == null && completeness == "partial")
            warnings.Add(new JsonObject { ["code"] = "INCOMPLETE_DATA", ["message"] = "Some objects were not mapped.", ["details"] = new JsonObject() });
        return new JsonObject
        {
            ["schemaVersion"] = 4, ["ok"] = code == null,
            ["data"] = new JsonObject { ["evidence"] = evidence, ["items"] = new JsonArray(items.Select(line => (JsonNode)line).ToArray()) },
            ["error"] = code == null ? null : new JsonObject { ["code"] = code, ["message"] = "Mapping stopped after a native failure.",
                ["details"] = details },
            ["meta"] = new JsonObject { ["timestamp"] = DateTime.UtcNow.ToString("O"), ["releaseKey"] = "21", ["tool"] = tool,
                ["requestId"] = Guid.NewGuid().ToString("N"), ["outcome"] = outcome, ["execution"] = execution,
                ["behaviorPolicy"] = "not-applicable", ["completeness"] = completeness, ["paging"] = null, ["warnings"] = warnings },
        };
    }

    private static JsonObject FormatRow(string kind, string query, string outcome)
        => new() { ["kind"] = kind, ["query"] = query, ["outcome"] = outcome };

    [Fact]
    public async Task MapKeepsTextAndEvidence()
    {
        await using var host = new McpOperatorFixture("21");
        host.ConnectReply = apply => ConnectEnvelope(apply, "partial", new JsonObject
        {
            ["visited"] = 5, ["mapped"] = 1, ["alreadyMapped"] = 0, ["unsupported"] = 1, ["failed"] = 1, ["queryRefusals"] = 1,
            ["truncated"] = false, ["formatEvidenceTruncated"] = false,
            ["formatEvidence"] = new JsonArray(FormatRow("structural", "not-queried", "children"), FormatRow("leaf", "supported", "mapped"),
                FormatRow("leaf", "unsupported", "unsupported"), FormatRow("container", "refused", "failed")),
        }, new[] { "Station/PLC_1 | traversal only", "Station/PLC_1/Main | mapped | format=SimaticML | dir=<root> | file=PLC_Main",
            "Station/PLC_1/Extension0 | unsupported", "Station/PLC_1/Tags | FAILED: refused" });
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync("21")));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        foreach (bool dryRun in new[] { true, false })
        {
            var result = await vci.VcMapProjectAsync("git", "Station", dryRun);
            Assert.Equal(new[] { "Station/PLC_1 | traversal only", "Station/PLC_1/Main | mapped | format=SimaticML | dir=<root> | file=PLC_Main",
                "Station/PLC_1/Extension0 | unsupported", "Station/PLC_1/Tags | FAILED: refused" }, result.Lines);
            Assert.Equal(5, result.Visited); Assert.Equal(1, result.Mapped); Assert.Equal(1, result.Unsupported); Assert.Equal(1, result.Failed);
            // The host called the result partial: one object was refused, so the mapping is not established as complete.
            Assert.True(result.Incomplete);
            Assert.False(result.ResultUnknown);
        }
        wpf.Run(() =>
        {
            var fake = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap21" } };
            fake.MapFixture = new VcMappingOutcome { DryRun = true, Mapped = 1, Unsupported = 1, Failed = 1, Incomplete = true };
            fake.MapFixture.Lines.Add("Station/PLC_1/Extension0 | unsupported");
            using var model = new MainViewModel(fake, new FakeDialogService(), versionControl: fake) { SelectedReleaseKey = "21" };
            model.Session.Connect.Execute(null);
            WpfContext.Complete(model.VersionControl.VcRefreshAsync());
            model.VersionControl.VcDryRun = true;
            model.VersionControl.VcMap.Execute(null);
            WpfContext.Drain();
            Assert.Contains("Station/PLC_1/Extension0 | unsupported", model.Activity.Log);
            Assert.Equal(Loc.Current.T("Status.VcMapDryIncomplete", 1, 0, 1), model.Activity.Status);
        });
    }

    [Theory]
    [InlineData(true, false, "complete")]
    [InlineData(false, true, "complete")]
    [InlineData(false, false, "partial")]
    public async Task TruncatedMapNeverReportsComplete(bool truncated, bool formatEvidenceTruncated, string completeness)
    {
        await using var host = new McpOperatorFixture("21");
        host.ConnectReply = apply => ConnectEnvelope(apply, completeness, new JsonObject
        {
            ["visited"] = 64, ["mapped"] = 4, ["alreadyMapped"] = 0, ["unsupported"] = 0, ["failed"] = 0, ["queryRefusals"] = 0,
            ["truncated"] = truncated, ["formatEvidenceTruncated"] = formatEvidenceTruncated,
            ["formatEvidence"] = new JsonArray(FormatRow("leaf", "supported", "mapped")),
        }, new[] { "Station/PLC_1/Main | mapped | format=SimaticML | dir=<root> | file=PLC_Main" });
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync("21")));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        var result = await vci.VcMapProjectAsync("git", "Station", false);
        Assert.Equal(4, result.Mapped);
        Assert.Equal(truncated, result.Truncated);
        Assert.True(result.Incomplete);
        wpf.Run(() =>
        {
            var fake = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap21" } };
            fake.MapFixture = result;
            using var model = new MainViewModel(fake, new FakeDialogService(), versionControl: fake) { SelectedReleaseKey = "21" };
            model.Session.Connect.Execute(null);
            WpfContext.Complete(model.VersionControl.VcRefreshAsync());
            var feedback = new List<ToastKind>();
            model.Activity.Feedback += (_, notice) => feedback.Add(notice.Kind);
            model.VersionControl.VcDryRun = false;
            model.VersionControl.VcMap.Execute(null);
            WpfContext.Drain();
            Assert.Contains(Loc.Current.T("Status.VcMapAppliedIncomplete", 4, 0, 0, 0), model.Activity.Log);
            Assert.DoesNotContain(Loc.Current.T("Status.VcMapApplied", 4, 0, 0, 0), model.Activity.Log);
            Assert.DoesNotContain(ToastKind.Success, feedback);
        });
    }

    [Theory]
    [InlineData("PARTIAL_FAILURE")]
    [InlineData("OUTCOME_UNKNOWN")]
    public async Task ConnectFailureShowsWrittenFilesAsUnknown(string code)
    {
        await using var host = new McpOperatorFixture("21");
        host.ConnectReply = apply => apply
            ? ConnectEnvelope(true, "partial", new JsonObject
            {
                ["mapped"] = 1, ["failed"] = 1, ["unconfirmed"] = 1, ["filesWritten"] = 2, ["mappedAfterFailure"] = 0,
                ["exportsIssued"] = 2, ["mayHaveChanged"] = true, ["writeOutcomeUnknown"] = code == "OUTCOME_UNKNOWN",
                ["writtenFilesAfterFailure"] = new JsonArray(new JsonObject { ["fileName"] = "PLC_Main.xml", ["mappingState"] = "unknown" }),
            }, new[] { "Station/PLC_1/FC_Add | mapped | format=SimaticML | dir=<root> | file=PLC_FC_Add",
                "Station/PLC_1/Main | file written, mapping not created: PLC_Main.xml" }, code)
            : ConnectEnvelope(false, "complete", new JsonObject { ["visited"] = 2, ["mapped"] = 2 }, new[] { "Station/PLC_1/Main | would map" });
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync("21")));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        var result = await vci.VcMapProjectAsync("git", "Station", false);
        Assert.True(result.ResultUnknown);
        Assert.Contains(code, result.FailureMessage);
        Assert.Equal(2, result.FilesWritten); Assert.Equal(1, result.Unconfirmed); Assert.Equal(0, result.MappedAfterFailure);
        // The failure evidence has no visited count; its mapped and failed counts are kept.
        Assert.Equal(1, result.Mapped); Assert.Equal(1, result.Failed);
        Assert.Equal(("PLC_Main.xml", "unknown"), Assert.Single(result.WrittenFiles));
        Assert.Contains("Station/PLC_1/Main | file written, mapping not created: PLC_Main.xml", result.Lines);
        Assert.True(result.Incomplete);

        // A failure that wrote nothing stays a plain failure.
        host.ConnectReply = apply => apply
            ? ConnectEnvelope(true, "partial", new JsonObject { ["mapped"] = 0, ["failed"] = 1, ["unconfirmed"] = 0, ["exportsIssued"] = 0 },
                new[] { "Station/PLC_1/Main | no mapping attempted" }, "NATIVE_OPERATION_FAILED")
            : ConnectEnvelope(false, "complete", new JsonObject { ["visited"] = 1, ["mapped"] = 1 }, Array.Empty<string>());
        var plain = await Assert.ThrowsAsync<InvalidOperationException>(() => vci.VcMapProjectAsync("git", "Station", false));
        Assert.Contains("NATIVE_OPERATION_FAILED", plain.Message);

        wpf.Run(() =>
        {
            var fake = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap21" } };
            fake.MapFixture = result;
            using var model = new MainViewModel(fake, new FakeDialogService(), versionControl: fake) { SelectedReleaseKey = "21" };
            model.Session.Connect.Execute(null);
            WpfContext.Complete(model.VersionControl.VcRefreshAsync());
            var feedback = new List<ToastKind>();
            model.Activity.Feedback += (_, notice) => feedback.Add(notice.Kind);
            model.VersionControl.VcDryRun = false;
            model.VersionControl.VcMap.Execute(null);
            WpfContext.Drain();
            // The comparison that follows an apply replaces the status line; the log keeps the mapping summary.
            Assert.Contains(Loc.Current.T("Status.VcMapUnknown", 2, 1, 0), model.Activity.Log);
            Assert.Contains(Loc.Current.T("Log.VcMapWrittenFile", "PLC_Main.xml", "unknown"), model.Activity.Log);
            Assert.Contains(ToastKind.Warning, feedback);
            Assert.DoesNotContain(ToastKind.Success, feedback);
            Assert.DoesNotContain(ToastKind.Error, feedback);
            Assert.DoesNotContain(Loc.Current.T("Status.VcMapApplied", 1, 0, 0, 1), model.Activity.Log);
        });
    }

    [Theory]
    [InlineData("OUTCOME_UNKNOWN", false)]
    [InlineData("NATIVE_OPERATION_FAILED", true)]
    public async Task Map_failure_with_an_unknown_write_outcome_and_no_counters_is_result_unknown(string code, bool mayHaveChanged)
    {
        await using var host = new McpOperatorFixture("21");
        host.ConnectReply = apply => apply
            ? ConnectEnvelope(true, "partial", new JsonObject { ["mapped"] = 0, ["failed"] = 1, ["mayHaveChanged"] = mayHaveChanged,
                ["writeOutcomeUnknown"] = code == "OUTCOME_UNKNOWN" }, new[] { "Station/PLC_1/Main | FAILED: connection lost" }, code)
            : ConnectEnvelope(false, "complete", new JsonObject { ["visited"] = 1, ["mapped"] = 1 }, Array.Empty<string>());
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync("21")));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        var result = await vci.VcMapProjectAsync("git", "Station", false);
        Assert.True(result.ResultUnknown);
        Assert.Contains(code, result.FailureMessage);
        Assert.Equal(0, result.FilesWritten);
        Assert.Contains("Station/PLC_1/Main | FAILED: connection lost", result.Lines);
    }

    [Fact]
    public async Task Sync_unknown_outcome_keeps_its_data_and_text_lines()
    {
        await using var host = new McpOperatorFixture("21");
        host.SyncReply = apply => apply
            ? ConnectEnvelope(true, "partial", new JsonObject { ["synchronized"] = 0, ["failed"] = 0, ["writeOutcomeUnknown"] = true,
                ["items"] = new JsonArray(new JsonObject { ["name"] = "Main", ["outcome"] = "unknown", ["filePath"] = "Main.s7dcl" }) },
                new[] { "Main | export issued, result unknown" }, "OUTCOME_UNKNOWN", "SynchronizeVersionControlWorkspace")
            : ConnectEnvelope(false, "complete", new JsonObject { ["wouldSynchronize"] = 1 }, Array.Empty<string>(), null,
                "SynchronizeVersionControlWorkspace");
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync("21")));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        var result = Assert.IsType<VcSyncOutcome>(await vci.VcSyncAsync("git", SyncDirection.ProjectToWorkspace, false));
        Assert.True(result.ResultUnknown);
        Assert.Contains("OUTCOME_UNKNOWN", result.FailureMessage);
        Assert.False(result.DataComplete);
        Assert.Equal("unknown", Assert.Single(result.Items).Outcome);
        Assert.Contains("Main | export issued, result unknown", result.Lines);
        wpf.Run(() =>
        {
            var fake = new FakeProjectClient { AttachedProject = new ProjectInfo { Name = "Line", Path = @"D:\Line.ap21" } };
            fake.SyncHandler = (_, _) => Task.FromResult<SyncResult>(result);
            using var model = new MainViewModel(fake, new FakeDialogService(), versionControl: fake) { SelectedReleaseKey = "21" };
            model.Session.Connect.Execute(null);
            WpfContext.Complete(model.VersionControl.VcRefreshAsync());
            var feedback = new List<ToastKind>();
            model.Activity.Feedback += (_, notice) => feedback.Add(notice.Kind);
            model.VersionControl.VcDryRun = false;
            model.VersionControl.VcPush.Execute(null);
            WpfContext.Drain();
            Assert.Contains(Loc.Current.T("Status.VcSyncUnknown", 0, 0), model.Activity.Log);
            Assert.Contains("Main | export issued, result unknown", model.Activity.Log);
            Assert.Contains(ToastKind.Warning, feedback);
            Assert.DoesNotContain(ToastKind.Success, feedback);
            Assert.DoesNotContain(Loc.Current.T("Log.CommitHint", result.RootPath), model.Activity.Log);
        });
    }

    [Fact]
    public async Task Partial_sync_reply_is_not_complete_and_keeps_its_text_lines()
    {
        await using var host = new McpOperatorFixture("21");
        host.SyncReply = apply => ConnectEnvelope(apply, apply ? "partial" : "complete",
            new JsonObject { ["synchronized"] = 1, ["failed"] = 0, ["wouldSynchronize"] = apply ? null : 1 },
            new[] { "Main | synchronized", "Extension0 | not compared" }, null, "SynchronizeVersionControlWorkspace");
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync("21")));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        var result = Assert.IsType<VcSyncOutcome>(await vci.VcSyncAsync("git", SyncDirection.ProjectToWorkspace, false));
        Assert.False(result.ResultUnknown);
        Assert.False(result.DataComplete);
        Assert.Equal(new[] { "Main | synchronized", "Extension0 | not compared" }, result.Lines);
    }

    [Fact]
    public async Task Sync_preview_uses_the_planned_count_without_stored_equal()
    {
        await using var host = new McpOperatorFixture("18");
        host.BindProject();
        await using var client = host.Client();
        await client.AttachAsync(Assert.Single(await client.DiscoverAsync("18")));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        var preview = await vci.VcSyncAsync("git", SyncDirection.ProjectToWorkspace, true);
        Assert.Equal(0, preview.UnverifiedEqual);
        Assert.Equal(1, preview.Synchronized);
    }

    [Theory, MemberData(nameof(Writes))]
    public async Task Every_engine_write_previews_and_waits_for_normal_workbench_approval(string release, bool candidate, string tool)
    {
        await using var host = new McpOperatorFixture(release) { CandidatePolicies = candidate, HoldApproval = true };
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(release)));
        using var project = new McpProjectClient(client);
        using var vci = new McpVersionControlClient(project);
        ApprovalRequest? request = null; host.ApprovalRequested = r => request = r;
        Task pending = tool switch
        {
            "CreateVersionControlWorkspace" => vci.VcCreateWorkspaceAsync("git", host.Root),
            "ConnectProjectToWorkspace" => vci.VcMapProjectAsync("git", "Station", false),
            _ => vci.VcSyncAsync("git", SyncDirection.WorkspaceToProject, false),
        };
        await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
        Assert.False(pending.IsCompleted); Assert.Equal(0, host.ExecutedWrites);
        Assert.Equal("workbench", request?.Actor); Assert.NotNull(request?.OperatorCallId);
        if (candidate)
        {
            Assert.Equal(new[] { "preview", "preview", "apply" }, host.Calls.Select(c => (string?)c.Arguments["mode"]));
            Assert.Equal(new string('a', 64), (string?)host.Calls.Last().Arguments["expectedPlanHash"]);
            Assert.StartsWith("vci/", (string?)host.Calls.Last().Arguments["route"]);
        }
        else if (tool == "CreateVersionControlWorkspace")
        {
            Assert.Equal(new[] { tool, tool }, host.Calls.Select(c => c.Name));
            Assert.Equal(new[] { true, false }, host.Calls.Select(c => (bool)c.Arguments["dryRun"]!));
            Assert.Equal(new string('a', 64), (string?)host.Calls.Last().Arguments["expectedPlanHash"]);
        }
        else Assert.Equal(new[] { true, false }, host.Calls.Select(c => (bool)c.Arguments["dryRun"]!));
        host.Approval.TrySetResult(true); await pending;
        Assert.Equal(1, host.ExecutedWrites);
        Assert.All(project.Receipts, r => Assert.Contains("\"schemaVersion\": 4", r.Json));
    }

    [Theory, InlineData("20"), InlineData("21")]
    public async Task Dry_run_is_only_preview_and_generation_fence_refusal_is_not_retried(string release)
    {
        await using var host = new McpOperatorFixture(release);
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(release)));
        using var project = new McpProjectClient(client); using var vci = new McpVersionControlClient(project);
        await vci.VcSyncAsync("git", SyncDirection.ProjectToWorkspace, true);
        Assert.Equal(0, host.ExecutedWrites); Assert.True((bool?)Assert.Single(host.Calls).Arguments["dryRun"]);
        host.Calls.Clear(); host.GenerationRunActive = true;
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => vci.VcSyncAsync("git", SyncDirection.ProjectToWorkspace, false));
        Assert.Contains("PRECONDITION_FAILED", refusal.Message);
        Assert.Contains("generation-run-active", project.LastEnvelope);
        Assert.Equal(2, host.Calls.Count); Assert.Equal(0, host.ExecutedWrites);
    }
    private const string BoundFile = @"D:\fixture\Line.ap19";
    private static readonly JsonObject OtherBinding = new() { ["processId"] = 123, ["projectFile"] = @"D:\fixture\Other.ap19", ["bindingEpoch"] = 2 };
    private static Task Run(McpVersionControlClient vci, string tool, bool dryRun, string root) => tool switch
    {
        "CreateVersionControlWorkspace" => vci.VcCreateWorkspaceAsync("git", root),
        "ConnectProjectToWorkspace" => vci.VcMapProjectAsync("git", "Station", dryRun),
        _ => vci.VcSyncAsync("git", SyncDirection.ProjectToWorkspace, dryRun),
    };

    [Theory, MemberData(nameof(Writes))]
    public async Task A_rebind_between_the_preview_and_the_apply_of_a_VCI_write_sends_no_apply(string release, bool candidate, string tool)
    {
        await using var host = new McpOperatorFixture(release) { CandidatePolicies = candidate };
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(release)));
        using var project = new McpProjectClient(client); using var vci = new McpVersionControlClient(project);
        // Another client binds another project once the reviewed preview has run (after the route discovery for candidate tools).
        host.RebindAfter = ((name, args) => name == tool && (candidate
            ? (string?)args["mode"] == "preview" && !string.IsNullOrEmpty((string?)args["route"]) : (bool?)args["dryRun"] == true),
            s => s["binding"] = OtherBinding.DeepClone());
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Run(vci, tool, false, host.Root));
        Assert.Equal(Loc.Current["Project.BindingChanged"], error.Message);
        Assert.Equal(0, host.ExecutedWrites);
        Assert.DoesNotContain(host.Calls, c => (bool?)c.Arguments["dryRun"] == false || (string?)c.Arguments["mode"] == "apply");
        Assert.All(host.Calls.Where(c => c.Arguments.ContainsKey("expectedProjectFile")),
            c => Assert.Equal(BoundFile, (string?)c.Arguments["expectedProjectFile"]));
    }

    [Theory]
    [InlineData("ConnectProjectToWorkspace")]
    [InlineData("SynchronizeVersionControlWorkspace")]
    public async Task A_rebind_after_a_reviewed_VCI_preview_stops_the_later_apply(string tool)
    {
        await using var host = new McpOperatorFixture("21");
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync("21")));
        using var project = new McpProjectClient(client); using var vci = new McpVersionControlClient(project);
        await Run(vci, tool, true, host.Root);
        await host.Notify(s => s["binding"] = OtherBinding.DeepClone());
        using var notice = new CancellationTokenSource(TestDeadlines.Hang);
        while ((string?)client.State?["binding"]?["projectFile"] != @"D:\fixture\Other.ap19") await Task.Delay(10, notice.Token);
        host.Calls.Clear();
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Run(vci, tool, false, host.Root));
        Assert.Equal(Loc.Current["Project.BindingChanged"], error.Message);
        Assert.Empty(host.Calls);
        Assert.Equal(0, host.ExecutedWrites);
    }

    [Theory, InlineData("20"), InlineData("21")]
    public async Task Invalid_generic_creation_preview_is_not_an_apply_permission(string release)
    {
        await using var host = new McpOperatorFixture(release) { MissingCreationPlanHash = true }; host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(release)));
        using var project = new McpProjectClient(client); using var vci = new McpVersionControlClient(project);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => vci.VcCreateWorkspaceAsync("git", host.Root));
        var preview = Assert.Single(host.Calls);
        Assert.Equal("CreateVersionControlWorkspace", preview.Name);
        Assert.True((bool?)preview.Arguments["dryRun"]);
        Assert.Equal(0, host.ExecutedWrites);
        Assert.False(host.Pending.Task.IsCompleted); Assert.Contains("plan hash", error.Message);
    }

    [Theory, InlineData("16"), InlineData("17"), InlineData("18"), InlineData("19")]
    public async Task Older_real_window_registered_reads_and_writes_are_enabled_and_writes_require_approval(string release)
    {
        await using var host = new McpOperatorFixture(release);
        host.BindProject(); await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(release)));
        Task? pending = null; ApprovalRequest? request = null;
        host.ApprovalRequested = r => request = r;
        wpf.Run(() =>
        {
            var project = new McpProjectClient(client); var vci = new McpVersionControlClient(project);
            var model = new MainViewModel(project, new FakeDialogService(), versionControl: vci);
            var window = new MainWindow(model, false, new ApprovalServiceStub(), new FeaturePageFixtures.Diagnostics());
            try
            {
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot())); WpfContext.ShowWindow(window); window.Navigate("VersionControl");
                WpfContext.Complete(model.VersionControl.VcRefreshAsync());
                Assert.Single(model.VersionControl.Workspaces); Assert.True(model.VersionControl.VcStatus.CanExecute(null));
                Assert.False(model.VersionControl.VcCreate.CanExecute(null));
                model.VersionControl.NewWorkspaceFolder = host.Root;
                foreach (var command in new[] { model.VersionControl.VcCreate, model.VersionControl.VcMap, model.VersionControl.VcPush, model.VersionControl.VcPull })
                    Assert.True(command.CanExecute(null));
                host.HoldApproval = true;
                pending = vci.VcSyncAsync("git", SyncDirection.WorkspaceToProject, false);
                WpfContext.Complete(host.Pending.Task.WaitAsync(TestDeadlines.Hang));
                Assert.False(pending.IsCompleted); Assert.Equal(0, host.ExecutedWrites);
                Assert.Equal("workbench", request?.Actor); Assert.NotNull(request?.OperatorCallId);
                host.Approval.TrySetResult(true); WpfContext.Complete(pending);
                Assert.Equal(1, host.ExecutedWrites);
                var projectItem = (RadioButton)window.FindName("RailEngineering");
                Assert.Equal(Visibility.Visible, projectItem.Visibility);
                Assert.True(projectItem.IsChecked);
                Assert.Equal("VersionControl", window.CurrentPage);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("VersionControlContent")).Visibility);
            }
            finally { window.Close(); }
        });
        Assert.Contains(host.Calls, c => c.Name == "ListVersionControlWorkspaces");
        Assert.Contains(host.Calls, c => c.Name == "GetVersionControlStatus");
        Assert.Contains(host.Calls, c => c.Name == "SynchronizeVersionControlWorkspace");
    }

    [Theory, InlineData("14sp1"), InlineData("15.1")]
    public void Absent_API_disables_VCI_navigation_with_a_reason(string release) => wpf.Run(() =>
    {
        var (window, model, _) = WorkbenchControlTests.Window(connected: false);
        try
        {
            model.SelectedReleaseKey = release; model.Session.Connect.Execute(null); WpfContext.Drain();
            window.Navigate("Engineering");
            var projectItem = (RadioButton)window.FindName("RailEngineering");
            Assert.Equal(Visibility.Visible, projectItem.Visibility);
            Assert.True(projectItem.IsEnabled);
            Assert.False(model.VersionControlPageVisible);
            Assert.Equal(Visibility.Visible, window.Toast.Visibility);
            // Drain the successful connection and project-load results before exercising the navigation notice.
            while (window.Toast.Visibility == Visibility.Visible) UnifiedDesktopTests.ClickControl(window.ToastClose);
            window.Navigate("VersionControl"); Assert.False(model.IsVcTab);
            Assert.Equal("Engineering", window.CurrentPage);
            Assert.True(projectItem.IsChecked);
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("VersionControlContent")).Visibility);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("Toast")).Visibility);
            Assert.Equal(Loc.Current["Shell.VersionControlUnavailable"], ((TextBlock)window.FindName("ToastMessage")).Text);
        }
        finally { window.Close(); }
    });

    private static int VciCalls(McpOperatorFixture host, string tool)
    {
        lock (host.Calls) return host.Calls.Count(call => call.Name == tool);
    }

    private async Task Settle(MainViewModel model, Func<bool> done)
    {
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (!wpf.Run(() => { WpfContext.Drain(); return !model.Busy && done(); })) await Task.Delay(10, deadline.Token);
    }

    private static Task Rebind(McpOperatorFixture host, string file, int epoch)
        => host.Notify(s => s["binding"] = new JsonObject { ["processId"] = 123, ["projectFile"] = file, ["bindingEpoch"] = epoch });

    [Fact]
    public async Task Binding_switching_and_closing_the_shared_project_load_and_clear_version_control_without_refresh()
    {
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel model = wpf.Run(() => new MainViewModel(new McpProjectClient(client), new FakeDialogService()));
        try
        {
            wpf.Run(() =>
            {
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                var vc = model.VersionControl;
                Assert.True(vc.VcSupported); Assert.Equal("git", Assert.Single(vc.Workspaces).Name);
                // The compare reads every mapped object, so it waits for the page.
                Assert.False(vc.HasStatus); Assert.Empty(vc.VcStatusItems);
                // The same binding again is already current: no second read.
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
            });
            Assert.Equal(1, VciCalls(host, "ListVersionControlWorkspaces"));
            Assert.Equal(0, VciCalls(host, "GetVersionControlStatus"));

            wpf.Run(() => model.IsVcTab = true);
            await Settle(model, () => model.VersionControl.HasStatus);
            wpf.Run(() => { Assert.Equal("Main", Assert.Single(model.VersionControl.VcStatusItems).Name); model.IsBlocksTab = true; model.IsVcTab = true; });
            await Settle(model, () => true);
            // Showing the page again does not compare again.
            Assert.Equal(1, VciCalls(host, "GetVersionControlStatus"));

            // The AI binds another project while the page is shown: support, workspaces and status follow it.
            await Rebind(host, @"D:\fixture\Other.ap19", 2);
            await Settle(model, () => model.Session.OpenProjectFile == @"D:\fixture\Other.ap19" && VciCalls(host, "GetVersionControlStatus") == 2);
            wpf.Run(() => { Assert.True(model.VersionControl.VcSupported); Assert.Single(model.VersionControl.VcStatusItems); });

            // Each compare selects its first row, whose diff lists the workspaces again outside the busy state: wait for
            // those (two loads and two diffs) so the count below is final.
            await Settle(model, () => VciCalls(host, "ListVersionControlWorkspaces") == 4);

            // Closing the project clears the page without asking the worker again.
            int vciCalls; lock (host.Calls) vciCalls = host.Calls.Count(call => call.Name.Contains("VersionControl"));
            await host.Notify(s => s["binding"] = null);
            await Settle(model, () => model.Session.ProjectName.Length == 0);
            wpf.Run(() =>
            {
                Assert.False(model.VersionControl.VcSupported); Assert.Empty(model.VersionControl.Workspaces);
                Assert.Empty(model.VersionControl.VcStatusItems);
            });
            lock (host.Calls) Assert.Equal(vciCalls, host.Calls.Count(call => call.Name.Contains("VersionControl")));
        }
        finally { wpf.Run(model.Dispose); }
    }

    [Fact]
    public async Task A_switch_whose_device_load_fails_still_drops_the_previous_project_and_loads_version_control()
    {
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel model = wpf.Run(() => new MainViewModel(new McpProjectClient(client), new FakeDialogService()));
        try
        {
            wpf.Run(() => { model.IsVcTab = true; WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot())); });
            await Settle(model, () => model.VersionControl.HasStatus);

            // The device read of B fails; version control is still read for B.
            host.Refused.Add("GetProjectTree");
            await Rebind(host, @"D:\fixture\Other.ap19", 2);
            await Settle(model, () => model.Session.OpenProjectFile == @"D:\fixture\Other.ap19" && VciCalls(host, "GetVersionControlStatus") == 2);
            wpf.Run(() =>
            {
                Assert.Empty(model.Engineering.Devices); Assert.True(model.VersionControl.HasStatus);
                Assert.Contains("fixture refusal", model.Activity.Log);
            });

            // The diff of each compare's first row lists the workspaces outside the busy state: wait for both loads and diffs.
            await Settle(model, () => VciCalls(host, "ListVersionControlWorkspaces") == 4);

            // C fails both reads: nothing of B stays on screen.
            host.Refused.Add("ListVersionControlWorkspaces");
            int lists = VciCalls(host, "ListVersionControlWorkspaces");
            await Rebind(host, @"D:\fixture\Third.ap19", 3);
            await Settle(model, () => model.Session.OpenProjectFile == @"D:\fixture\Third.ap19"
                && VciCalls(host, "ListVersionControlWorkspaces") == lists + 1);
            wpf.Run(() =>
            {
                Assert.Empty(model.VersionControl.Workspaces); Assert.Null(model.VersionControl.SelectedWorkspace);
                Assert.Empty(model.VersionControl.VcStatusItems); Assert.False(model.VersionControl.HasStatus);
            });
            Assert.Equal(2, VciCalls(host, "GetVersionControlStatus"));
        }
        finally { wpf.Run(model.Dispose); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Attaching_from_the_workbench_loads_version_control_once_and_no_project_reads_nothing(bool replyBeforeNotice)
    {
        await using var host = new McpOperatorFixture { DeferBindingNotice = replyBeforeNotice };
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel model = wpf.Run(() => new MainViewModel(new McpProjectClient(client), new FakeDialogService()));
        int clears = 0;
        try
        {
            wpf.Run(() =>
            {
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                Assert.False(model.VersionControl.VcSupported);
            });
            lock (host.Calls) Assert.DoesNotContain(host.Calls, call => call.Name.Contains("VersionControl"));

            wpf.Run(() =>
            {
                model.Session.ProjectPath = @"D:\fixture\Line.ap19";
                Assert.True(model.Session.Connect.CanExecute(null)); model.Session.Connect.Execute(null);
            });
            await Settle(model, () => !model.Session.Connect.IsRunning && model.Engineering.SelectedDevice != null);
            wpf.Run(() => model.Engineering.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(EngineeringViewModel.SelectedDevice) && model.Engineering.SelectedDevice is null) clears++;
            });
            // Notice before reply: the attach itself reads version control and the notice of the same binding adds nothing.
            // Reply before notice: the attach has no readable binding yet, so the notice reads it, keeping the project page.
            if (replyBeforeNotice)
            {
                Assert.Equal(0, VciCalls(host, "ListVersionControlWorkspaces"));
                await host.ReleaseBindingNotice();
            }
            await Settle(model, () => !model.Session.Connect.IsRunning && model.VersionControl.Workspaces.Count == 1);
            await Settle(model, () => true);
            Assert.Equal(1, VciCalls(host, "ListVersionControlWorkspaces"));
            wpf.Run(() =>
            {
                Assert.Equal(0, clears);
                Assert.Equal(@"D:\fixture\Line.ap19", model.Session.OpenProjectFile);
                Assert.True(model.VersionControl.VcSupported); Assert.Equal("git", Assert.Single(model.VersionControl.Workspaces).Name);
                Assert.False(model.VersionControl.HasStatus);
                model.IsVcTab = true;
            });
            await Settle(model, () => model.VersionControl.HasStatus);
            wpf.Run(() => Assert.Equal("Main", Assert.Single(model.VersionControl.VcStatusItems).Name));
            Assert.Equal(1, VciCalls(host, "GetVersionControlStatus"));
        }
        finally { wpf.Run(model.Dispose); }
    }

    [Fact]
    public async Task A_release_that_gains_version_control_loads_it_for_the_bound_project()
    {
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel model = wpf.Run(() => new MainViewModel(new McpProjectClient(client), new FakeDialogService()));
        try
        {
            wpf.Run(() =>
            {
                var state = host.Snapshot(); state["releaseKey"] = "15.1";
                WpfContext.Complete(model.Session.ApplySharedStateAsync(state));
                Assert.False(model.VersionControlPageVisible); Assert.False(model.VersionControl.VcSupported);
            });
            lock (host.Calls) Assert.DoesNotContain(host.Calls, call => call.Name.Contains("VersionControl"));

            // Same binding, now on a release with version control: the page loads without a rebind.
            wpf.Run(() => WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot())));
            await Settle(model, () => model.VersionControl.Workspaces.Count == 1);
            wpf.Run(() => Assert.True(model.VersionControlPageVisible));
            Assert.Equal(1, VciCalls(host, "ListVersionControlWorkspaces"));
        }
        finally { wpf.Run(model.Dispose); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_host_that_replies_before_it_notifies_keeps_the_project_page_and_reads_version_control_once_more(bool otherFile)
    {
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel model = wpf.Run(() => new MainViewModel(new McpProjectClient(client), new FakeDialogService()));
        int clears = 0;
        try
        {
            wpf.Run(() =>
            {
                model.IsVcTab = otherFile;
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                Assert.NotNull(model.Engineering.SelectedDevice);
                // Only a page clear empties the device selection; a reload replaces it.
                model.Engineering.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(EngineeringViewModel.SelectedDevice) && model.Engineering.SelectedDevice is null) clears++;
                };
            });
            // On the version-control page the bound project is compared, and the diff of its first row lists the workspaces again.
            if (otherFile) await Settle(model, () => VciCalls(host, "GetVersionControlStatus") == 1 && VciCalls(host, "ListVersionControlWorkspaces") == 2);
            int lists = VciCalls(host, "ListVersionControlWorkspaces");

            if (otherFile)
            {
                // Opening another file while Line is bound: the host replies first, so the session still names Line. The pages
                // drop Line, but no version-control call is made against it; the notice of the opened file does the read.
                int vciCalls; lock (host.Calls) vciCalls = host.Calls.Count(call => call.Name.Contains("VersionControl"));
                host.DeferBindingNotice = true;
                wpf.Run(() =>
                {
                    model.Session.ProjectPath = @"D:\fixture\Other.ap19";
                    Assert.True(model.Session.OpenProject.CanExecute(null)); model.Session.OpenProject.Execute(null);
                });
                await Settle(model, () => !model.Session.OpenProject.IsRunning);
                lock (host.Calls) Assert.Equal(vciCalls, host.Calls.Count(call => call.Name.Contains("VersionControl")));
                Assert.Equal(1, clears);

                await host.ReleaseBindingNotice();
                // One read and one compare for Other; its first row's diff lists the workspaces once more.
                await Settle(model, () => VciCalls(host, "GetVersionControlStatus") == 2 && VciCalls(host, "ListVersionControlWorkspaces") == lists + 2);
                await Settle(model, () => true);
                wpf.Run(() =>
                {
                    Assert.Equal(1, clears); Assert.Equal(@"D:\fixture\Other.ap19", model.Session.OpenProjectFile);
                    Assert.Equal("git", Assert.Single(model.VersionControl.Workspaces).Name); Assert.True(model.VersionControl.HasStatus);
                    Assert.DoesNotContain("fixture refusal", model.Activity.Log);
                });
                Assert.Equal(lists + 2, VciCalls(host, "ListVersionControlWorkspaces"));
                Assert.Equal(2, VciCalls(host, "GetVersionControlStatus"));
                return;
            }

            // Reopening the bound file: the host replies first, so the open loads with the old epoch.
            host.DeferBindingNotice = true;
            wpf.Run(() => { Assert.True(model.Session.OpenProject.CanExecute(null)); model.Session.OpenProject.Execute(null); });
            await Settle(model, () => !model.Session.OpenProject.IsRunning);
            Assert.Equal(lists, VciCalls(host, "ListVersionControlWorkspaces"));

            // The notice of epoch 2 for the same file follows: the project page stays, version control is read once more.
            await host.ReleaseBindingNotice();
            await Settle(model, () => VciCalls(host, "ListVersionControlWorkspaces") == lists + 1);
            await Settle(model, () => true);
            wpf.Run(() =>
            {
                Assert.Equal(0, clears); Assert.NotNull(model.Engineering.SelectedDevice);
                Assert.Equal("git", Assert.Single(model.VersionControl.Workspaces).Name);
            });
            Assert.Equal(lists + 1, VciCalls(host, "ListVersionControlWorkspaces"));
            Assert.Equal(0, VciCalls(host, "GetVersionControlStatus"));
        }
        finally { wpf.Run(model.Dispose); }
    }

    [Fact]
    public async Task Pages_outside_the_project_views_defer_the_compare_until_version_control_is_shown_again()
    {
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel? model = null; MainWindow? window = null;
        wpf.Run(() =>
        {
            model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
            window = new MainWindow(model, false, new ApprovalServiceStub(), new FeaturePageFixtures.Diagnostics());
            WpfContext.ShowWindow(window);
            WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
            window.Navigate("VersionControl");
        });
        try
        {
            await Settle(model!, () => model!.VersionControl.HasStatus);
            Assert.Equal(1, VciCalls(host, "GetVersionControlStatus"));

            // Audit is shown: none of the project views counts as visible, and a rebind waits with its compare.
            wpf.Run(() =>
            {
                window!.Navigate("Audit");
                Assert.False(model!.IsVcTab); Assert.False(model.IsBlocksTab); Assert.False(model.IsLogTab);
            });
            await Rebind(host, @"D:\fixture\Other.ap19", 2);
            await Settle(model!, () => model!.Session.OpenProjectFile == @"D:\fixture\Other.ap19" && model.VersionControl.Workspaces.Count == 1);
            await Settle(model!, () => true);
            Assert.Equal(1, VciCalls(host, "GetVersionControlStatus"));

            // Back on version control: the deferred compare runs once.
            wpf.Run(() => window!.Navigate("VersionControl"));
            await Settle(model!, () => model!.VersionControl.HasStatus);
            wpf.Run(() => { window!.Navigate("Audit"); window.Navigate("VersionControl"); });
            await Settle(model!, () => true);
            Assert.Equal(2, VciCalls(host, "GetVersionControlStatus"));
        }
        finally { wpf.Run(() => window!.Close()); }
    }

    [Fact]
    public async Task A_rebind_keeps_the_pages_and_workspace_only_within_the_same_TIA_process()
    {
        await using var host = new McpOperatorFixture { SecondWorkspace = "second" }; host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel model = wpf.Run(() => new MainViewModel(new McpProjectClient(client), new FakeDialogService()));
        int clears = 0;
        try
        {
            wpf.Run(() =>
            {
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                Assert.Equal(new[] { "git", "second" }, model.VersionControl.Workspaces.Select(w => w.Name));
                model.VersionControl.SelectedWorkspace = model.VersionControl.Workspaces[1];
                model.Engineering.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(EngineeringViewModel.SelectedDevice) && model.Engineering.SelectedDevice is null) clears++;
                };
            });
            int lists = VciCalls(host, "ListVersionControlWorkspaces");

            // Same process, new epoch: the project page stays and the chosen workspace is selected again.
            await host.Notify(s => s["binding"] = new JsonObject { ["processId"] = 123, ["projectFile"] = @"D:\fixture\Line.ap19", ["bindingEpoch"] = 2 });
            await Settle(model, () => VciCalls(host, "ListVersionControlWorkspaces") == lists + 1);
            await Settle(model, () => true);
            wpf.Run(() => { Assert.Equal(0, clears); Assert.Equal("second", model.VersionControl.SelectedWorkspace?.Name); });

            // The same file in another TIA process is another project: both pages are cleared and the first workspace selected.
            await host.Notify(s => s["binding"] = new JsonObject { ["processId"] = 456, ["projectFile"] = @"D:\fixture\Line.ap19", ["bindingEpoch"] = 3 });
            await Settle(model, () => VciCalls(host, "ListVersionControlWorkspaces") == lists + 2);
            await Settle(model, () => true);
            wpf.Run(() =>
            {
                Assert.Equal(1, clears); Assert.NotNull(model.Engineering.SelectedDevice);
                Assert.Equal("git", model.VersionControl.SelectedWorkspace?.Name);
            });
        }
        finally { wpf.Run(model.Dispose); }
    }

    [Theory]
    [InlineData(false, @"d:/fixture/sub/../OTHER.ap19")]
    [InlineData(true, @"d:/fixture/sub/../OTHER.ap19")]
    [InlineData(false, @"D:\FIXTURE\Other.ap19")]
    [InlineData(true, @"D:\FIXTURE\Other.ap19")]
    public async Task Opening_a_file_by_another_spelling_loads_version_control_once(bool replyBeforeNotice, string typed)
    {
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel model = wpf.Run(() => new MainViewModel(new McpProjectClient(client), new FakeDialogService()));
        int clears = 0;
        try
        {
            wpf.Run(() =>
            {
                model.IsVcTab = true;
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                model.Engineering.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(EngineeringViewModel.SelectedDevice) && model.Engineering.SelectedDevice is null) clears++;
                };
            });
            // Line is compared on the page; the diff of its first row lists the workspaces again.
            await Settle(model, () => VciCalls(host, "GetVersionControlStatus") == 1 && VciCalls(host, "ListVersionControlWorkspaces") == 2);

            // The worker reports D:\fixture\Other.ap19 whatever spelling opened it; the open and the notice name one project.
            host.DeferBindingNotice = replyBeforeNotice;
            wpf.Run(() =>
            {
                model.Session.ProjectPath = typed;
                Assert.True(model.Session.OpenProject.CanExecute(null)); model.Session.OpenProject.Execute(null);
            });
            await Settle(model, () => !model.Session.OpenProject.IsRunning);
            if (replyBeforeNotice)
            {
                Assert.Equal(1, VciCalls(host, "GetVersionControlStatus"));
                await host.ReleaseBindingNotice();
            }
            // One read and one compare for Other, and the diff of its first row.
            await Settle(model, () => VciCalls(host, "GetVersionControlStatus") == 2 && VciCalls(host, "ListVersionControlWorkspaces") == 4);
            await Settle(model, () => true);
            wpf.Run(() =>
            {
                Assert.Equal(1, clears); Assert.NotNull(model.Engineering.SelectedDevice);
                Assert.Equal("git", Assert.Single(model.VersionControl.Workspaces).Name); Assert.True(model.VersionControl.HasStatus);
                Assert.DoesNotContain("fixture refusal", model.Activity.Log);
            });
            Assert.Equal(2, VciCalls(host, "GetVersionControlStatus"));
            Assert.Equal(4, VciCalls(host, "ListVersionControlWorkspaces"));
        }
        finally { wpf.Run(model.Dispose); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opening_a_file_the_host_names_by_an_alias_adopts_the_host_file_and_loads_version_control_once(bool replyBeforeNotice)
    {
        const string alias = @"D:\FIXTU~1\OTHER~1.AP1";
        await using var host = new McpOperatorFixture { OpenedFileAlias = alias }; host.BindProject();
        await using var client = host.Client(); await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));
        MainViewModel model = wpf.Run(() => new MainViewModel(new McpProjectClient(client), new FakeDialogService()));
        int clears = 0;
        try
        {
            wpf.Run(() =>
            {
                model.IsVcTab = true;
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                model.Engineering.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(EngineeringViewModel.SelectedDevice) && model.Engineering.SelectedDevice is null) clears++;
                };
            });
            // Line is compared on the page; the diff of its first row lists the workspaces again.
            await Settle(model, () => VciCalls(host, "GetVersionControlStatus") == 1 && VciCalls(host, "ListVersionControlWorkspaces") == 2);

            // The worker names the opened file by a spelling no lexical rule maps to the typed one.
            host.DeferBindingNotice = replyBeforeNotice;
            wpf.Run(() =>
            {
                model.Session.ProjectPath = @"D:\fixture\Other.ap19";
                Assert.True(model.Session.OpenProject.CanExecute(null)); model.Session.OpenProject.Execute(null);
            });
            await Settle(model, () => !model.Session.OpenProject.IsRunning);
            if (replyBeforeNotice)
            {
                Assert.Equal(1, VciCalls(host, "GetVersionControlStatus"));
                await host.ReleaseBindingNotice();
            }
            // One read and one compare for the opened file, and the diff of its first row.
            await Settle(model, () => VciCalls(host, "GetVersionControlStatus") == 2 && VciCalls(host, "ListVersionControlWorkspaces") == 4);
            await Settle(model, () => true);
            wpf.Run(() =>
            {
                Assert.InRange(clears, 0, 1); Assert.Equal(alias, model.Session.OpenProjectFile);
                Assert.Equal("git", Assert.Single(model.VersionControl.Workspaces).Name); Assert.True(model.VersionControl.HasStatus);
                Assert.DoesNotContain("fixture refusal", model.Activity.Log);
            });
            Assert.Equal(2, VciCalls(host, "GetVersionControlStatus"));
            Assert.Equal(4, VciCalls(host, "ListVersionControlWorkspaces"));
        }
        finally { wpf.Run(model.Dispose); }
    }
}
