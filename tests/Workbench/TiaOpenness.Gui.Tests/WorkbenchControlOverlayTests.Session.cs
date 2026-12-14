using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// GitHub issue #32: keyboard focus on the popover's Hyperlink, and the states of a shared session without a TIA process.
public sealed partial class WorkbenchControlOverlayTests
{
    private static MainWindow DetailsWindow() => new(new MainViewModel(
        new McpProjectClient(new ProjectPageInteractionTests.DocumentSession((_, _) => "{}")), new FakeDialogService()), false);

    // A Hyperlink is a ContentElement; focusing it must not ask Visual.IsAncestorOf about it.
    private static SessionPopover FocusDetailsLink(MainWindow window)
    {
        var popover = OpenSession(window);
        Assert.Same(popover, Keyboard.FocusedElement);
        Assert.Same(popover.SessionDetailsLink, Keyboard.Focus(popover.SessionDetailsLink));
        WpfContext.Drain();
        Assert.Same(popover, Assert.Single(window.Root.Children.OfType<SessionPopover>()));
        return popover;
    }

    [Fact]
    public void Keyboard_focus_on_the_details_link_keeps_the_popover_open_and_Enter_expands_the_details()
    {
        wpf.Run(() =>
        {
            var window = DetailsWindow();
            try
            {
                WpfContext.ShowWindow(window);
                var popover = FocusDetailsLink(window);
                Assert.Null(popover.SessionDetails.Content);
                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(popover), 0, Key.Enter)
                    { RoutedEvent = Keyboard.KeyDownEvent };
                popover.SessionDetailsLink.RaiseEvent(enter);
                WpfContext.Drain();
                Assert.True(enter.Handled);
                Assert.IsType<ProjectSessionDetails>(popover.SessionDetails.Content);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Focus_moving_from_the_details_link_to_a_toast_closes_the_popover_without_an_error()
    {
        wpf.Run(() =>
        {
            var window = DetailsWindow();
            try
            {
                WpfContext.ShowWindow(window);
                FocusDetailsLink(window);
                window.ShowToast(ToastKind.Warning, LocalizedText.Literal("toast"), "toast", sticky: true);
                window.UpdateLayout();
                Assert.True(window.ToastClose.Focus());
                WpfContext.Drain();
                Assert.Same(window.ToastClose, Keyboard.FocusedElement);
                Assert.Empty(window.Root.Children.OfType<SessionPopover>());
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Chinese)]
    public async Task Attached_session_without_a_TIA_process_reads_attached_not_disconnected(AppLanguage language)
    {
        await using var fixture = new McpOperatorFixture("19");
        await using var client = fixture.Client();
        await client.AttachAsync(Assert.Single(await client.DiscoverAsync("19")));
        Assert.Null(fixture.Snapshot()["binding"]);
        wpf.RunWithLanguage(language, () =>
        {
            var model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
            WpfContext.Complete(model.Session.ApplySharedStateAsync(client.State));
            Assert.True(model.Panel!.Attached);
            Assert.False(model.Session.IsConnected);
            var window = new MainWindow(model, false, new ApprovalServiceStub());
            try
            {
                WpfContext.ShowWindow(window);
                var popover = OpenSession(window);
                Assert.Equal(Loc.Current["Overlay.Attached"], popover.SessionState.Text);
                Assert.NotEqual(Loc.Current["Shell.Disconnected"], popover.SessionState.Text);
                Assert.True(popover.SessionReason.IsVisible);
                Assert.Equal(Loc.Current["Overlay.NoTiaBound"], popover.SessionReason.Text);
                Assert.Equal(popover.SessionReason.Text, popover.ConnectedTag.ToolTip);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Failed_attach_shows_its_reason_in_the_popover()
    {
        await using var fixture = new McpOperatorFixture("19");
        await using var client = fixture.Client();
        wpf.Run(() =>
        {
            var model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
            var window = new MainWindow(model, false, new ApprovalServiceStub());
            try
            {
                WpfContext.ShowWindow(window);
                model.SelectedReleaseKey = "19";
                var panel = model.Panel!;
                var popover = OpenSession(window);
                Assert.False(popover.SessionReason.IsVisible);
                InvokeSessionButton(popover.Discover, panel.Refresh);
                popover.SessionList.SelectedItem = Assert.Single(popover.SessionList.Items);
                fixture.HandshakeError = "ACCESS_DENIED";
                InvokeSessionButton(popover.Attach, panel.Attach);
                Assert.False(panel.Attached);
                Assert.Equal("ACCESS_DENIED", panel.Failure);
                popover = OpenSession(window);
                Assert.Equal(Loc.Current["Shell.Disconnected"], popover.SessionState.Text);
                Assert.True(popover.SessionReason.IsVisible);
                Assert.Equal(Loc.Current.T("Overlay.AttachFailed", "ACCESS_DENIED"), popover.SessionReason.Text);
                fixture.HandshakeError = null;
                InvokeSessionButton(popover.Attach, panel.Attach);
                Assert.True(panel.Attached);
                Assert.Empty(panel.Failure);
                Assert.NotEqual(Loc.Current.T("Overlay.AttachFailed", "ACCESS_DENIED"), OpenSession(window).SessionReason.Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    // The host keeps the session attached after a worker restart and reports it in endedBy/endReason (HostSession.ObserveWorker).
    // A worker that reports "disconnected" also ends the client's registration watch, which detaches the panel.
    public async Task Attached_session_whose_worker_restarted_reads_disconnected_with_its_end_reason()
    {
        await using var fixture = new McpOperatorFixture("19");
        await using var client = fixture.Client();
        await client.AttachAsync(Assert.Single(await client.DiscoverAsync("19")));
        await fixture.Notify(state =>
        {
            state["endedBy"] = "mcp";
            state["endReason"] = "worker-restart";
            state["worker"]!["generation"] = 2;
        });
        var deadline = System.DateTime.UtcNow + TiaMcp.Tests.Shared.TestDeadlines.Hang;
        while ((string?)client.State?["endReason"] != "worker-restart" && System.DateTime.UtcNow < deadline) await Task.Delay(10);
        wpf.Run(() =>
        {
            var model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
            WpfContext.Complete(model.Session.ApplySharedStateAsync(client.State));
            Assert.True(model.Panel!.Attached);
            Assert.NotEmpty(model.Panel.Ended);
            var window = new MainWindow(model, false, new ApprovalServiceStub());
            try
            {
                WpfContext.ShowWindow(window);
                var popover = OpenSession(window);
                Assert.Equal(Loc.Current["Shell.Disconnected"], popover.SessionState.Text);
                Assert.True(popover.SessionReason.IsVisible);
                Assert.Equal(model.Panel.Ended, popover.SessionReason.Text);
                Assert.Contains("worker-restart", popover.SessionReason.Text);
                Assert.True(model.Panel.Attached);
            }
            finally { window.Close(); }
        });
    }

    // A session client whose joins fail as the test sets them; discovery finds nothing.
    private sealed class FailingJoins : IMcpSessionClient
    {
        internal System.Exception Join = new System.IO.IOException("CREATE_NOT_ALLOWED");
        public string? SessionKey => null;
        public System.Text.Json.Nodes.JsonObject? State => null;
        public System.Text.Json.Nodes.JsonObject? ToolSchema(string tool) => null;
        public event System.EventHandler<System.Text.Json.Nodes.JsonObject>? StateChanged { add { } remove { } }
        public event System.EventHandler? Detached { add { } remove { } }
        public Task<System.Collections.Generic.IReadOnlyList<OperatorSession>> DiscoverAsync(string releaseKey,
            System.Threading.CancellationToken token = default) => Task.FromResult<System.Collections.Generic.IReadOnlyList<OperatorSession>>([]);
        public Task AttachAsync(OperatorSession session, System.Threading.CancellationToken token = default) => Task.FromException(Join);
        public Task CreateAsync(string releaseKey, System.Threading.CancellationToken token = default) => Task.FromException(Join);
        public Task DetachAsync() => Task.CompletedTask;
        public void CancelPending() { }
        public Task<System.Text.Json.Nodes.JsonObject> CallAsync(string tool,
            System.Collections.Generic.IReadOnlyDictionary<string, object?> arguments, System.Threading.CancellationToken token = default)
            => throw new System.NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static void RunPanelCommand(TiaOpenness.Gui.Common.AsyncCommand command)
    {
        Assert.True(command.CanExecute(null));
        command.Execute(null);
        WpfContext.Complete(Completed().WaitAsync(TiaMcp.Tests.Shared.TestDeadlines.Hang));
        async Task Completed()
        {
            while (command.IsRunning) await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Join_failure_is_redacted_and_clears_on_discovery_session_choice_release_change_and_cancel()
    {
        await using var fixture = new McpOperatorFixture("19");
        var found = new OperatorSession(fixture.Host, fixture.Key, fixture.Snapshot());
        wpf.Run(() =>
        {
            var joins = new FailingJoins();
            string release = "19";
            var activity = new WorkbenchActivity();
            var panel = new McpSessionPanel(joins, () => release, activity, _ => Task.CompletedTask);
            try
            {
                RunPanelCommand(panel.Create);
                Assert.Equal("CREATE_NOT_ALLOWED", panel.Failure);
                RunPanelCommand(panel.Refresh);
                Assert.Empty(panel.Failure);

                RunPanelCommand(panel.Create);
                Assert.NotEmpty(panel.Failure);
                panel.Selected = found;
                Assert.Empty(panel.Failure);

                RunPanelCommand(panel.Create);
                Assert.NotEmpty(panel.Failure);
                release = "18";
                Assert.Empty(panel.Failure);
                release = "19";

                joins.Join = new System.IO.IOException("refused: password=hunter2");
                RunPanelCommand(panel.Attach);
                Assert.DoesNotContain("hunter2", panel.Failure);
                Assert.Contains(TiaOpenness.Core.Environment.DiagnosticRedactor.Mask, panel.Failure);

                joins.Join = new System.OperationCanceledException();
                RunPanelCommand(panel.Attach);
                Assert.Empty(panel.Failure);
            }
            finally { panel.Dispose(); activity.Dispose(); }
        });
    }
}
