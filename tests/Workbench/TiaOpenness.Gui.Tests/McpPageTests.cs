using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TiaOpenness.Core;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// What the MCP page shows beside a running service, and what waits under "More".
[Collection(WpfCollection.Name)]
public sealed class McpPageTests(WpfContext wpf) : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "mcp page " + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(AppLanguage.English, AppTheme.Light, 1360)]
    [InlineData(AppLanguage.Chinese, AppTheme.Light, 1360)]
    [InlineData(AppLanguage.Chinese, AppTheme.Dark, 1360)]
    [InlineData(AppLanguage.English, AppTheme.Dark, 1024)]
    [InlineData(AppLanguage.Chinese, AppTheme.Light, 1024)]
    public void The_page_renders_every_state(AppLanguage language, AppTheme theme, int width) => wpf.RunWithLanguage(language, () =>
    {
        var themes = ThemeManager.Current;
        var previous = themes.Theme;
        themes.Theme = theme;
        var window = Window();
        try
        {
            var page = Page(window);
            page.DiscoverHosts = () => [];
            var host = WorkbenchRenderTests.CreateHost(window, width, 900);
            WorkbenchRenderTests.ApplyCurrentPalette(host);
            void Capture(string name)
            {
                while (window.Toast.Visibility == Visibility.Visible) { Click(window.ToastClose); WpfContext.Drain(); }
                host.UpdateLayout(); WpfContext.Drain(); host.UpdateLayout();
                foreach (var part in DesktopCapture.Descendants<FrameworkElement>(page.ServerPane).Where(e => e is TextBlock or Button && e.ActualWidth > 0))
                    Assert.True(part.TranslatePoint(new Point(part.ActualWidth, 0), page.ServerPane).X <= page.ServerPane.ActualWidth + 1, name);
                if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is not { Length: > 0 } output) return;
                WorkbenchRenderTests.SaveRender(host, Path.Combine(Directory.CreateDirectory(output).FullName, $"mcp-{name}-{language}-{theme}-{width}.png"),
                    width, 900);
            }
            string running = "http://127.0.0.1:8765/";
            page.RunningPrefix = () => running;
            page.StopServer.IsEnabled = true;
            var now = DateTimeOffset.UtcNow;
            ServiceConnection client = new("a", "claude-code", now, now.AddSeconds(2), null, null);
            page.Model.Connections.Start(); page.Model.Connections.Show(true, "ready", []);
            page.ShowServiceState();
            Capture("1-local");
            page.Model.Connections.Show(true, "ready", [client]);
            Capture("2-connected");
            page.Model.Connections.Show(false, Loc.Current.T("Config.LocalNotAnswering", "127.0.0.1", 8765), []);
            Capture("3-failed");
            page.Model.Connections.Show(true, "ready", [client]);
            page.MoreDetails.IsExpanded = true;
            Capture("4-more");
            page.MoreDetails.IsExpanded = false;
            running = "http://192.168.56.10:8765/";
            page.RemoteNav.IsChecked = true; page.Model.Address = "192.168.216.128"; page.ShowServiceState();
            Capture("5-network");
            window.Approvals.Enabled = false; WpfContext.Drain();
            Capture("6-network-approval-off");
        }
        finally { window.Close(); themes.Theme = previous; }
    });

    // One line for the connection and only the safety text that applies, for every combination.
    [Theory]
    [InlineData(true, false, "waiting")]
    [InlineData(true, false, "connected")]
    [InlineData(true, false, "read")]
    [InlineData(true, false, "failed")]
    [InlineData(true, true, "waiting")]
    [InlineData(true, true, "connected")]
    [InlineData(true, true, "read")]
    [InlineData(true, true, "failed")]
    [InlineData(false, false, "waiting")]
    [InlineData(false, false, "connected")]
    [InlineData(false, false, "read")]
    [InlineData(false, false, "failed")]
    [InlineData(false, true, "waiting")]
    [InlineData(false, true, "connected")]
    [InlineData(false, true, "read")]
    [InlineData(false, true, "failed")]
    public void One_status_line_and_one_safety_text(bool approval, bool network, string state) => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            string prefix = network ? "http://192.168.56.10:8765/" : "http://127.0.0.1:8765/";
            page.RunningPrefix = () => prefix;
            page.RemoteNav.IsChecked = network;
            window.Approvals.Enabled = approval;
            var now = DateTimeOffset.UtcNow;
            ServiceConnection Client(JournalCall? read, JournalCall? failed) => new("a", "claude-code", now, now, read, failed);
            page.Model.Connections.Start();
            page.Model.Connections.Show(true, "ready", state switch
            {
                "waiting" => [], "connected" => [Client(null, null)], "read" => [Client(Call("succeeded", ""), null)],
                _ => [Client(null, Call("failed", "NO_PROJECT"))],
            });
            page.ShowServiceState();
            WpfContext.Drain();
            Assert.Equal(state switch
            {
                "waiting" => Loc.Current["Config.StatusWaiting"], "connected" => Loc.Current.T("Config.StatusConnected", "claude-code"),
                "read" => Loc.Current["Config.StatusRead"], _ => Loc.Current.T("Config.StatusReadFailed", "GetProjectInfo", "NO_PROJECT"),
            }, page.ConnectionStatus.StatusLine.Text);
            // Only a failure brings advice at once. The four stages stay in the description.
            Assert.Equal(state == "failed" ? Loc.Current["Config.CheckFailedRead"] : "", page.ConnectionStatus.AdviceLine.Text);
            string help = System.Windows.Automation.AutomationProperties.GetHelpText(page.ConnectionStatus.StatusLine);
            Assert.All(page.Model.Connections.Stages, stage => Assert.Contains(stage.AccessibleName, help));
            Assert.Equal(4, page.Model.Connections.Stages.Count);

            Assert.Equal((approval ? Visibility.Collapsed : Visibility.Visible, approval && network ? Visibility.Visible : Visibility.Collapsed),
                (page.ApprovalOffNote.Visibility, page.NetworkNote.Visibility));
            Assert.Equal(network ? Visibility.Collapsed : Visibility.Visible, page.StartWithWorkbenchRow.Visibility);
            Assert.False(page.MoreDetails.IsExpanded);
            foreach (FrameworkElement detail in new FrameworkElement[] { page.Exposure, page.OldEntry, page.ConnectionsPanel, page.ConnectionExample })
                Assert.Same(detail, LogicalTreeHelper.FindLogicalNode(page.MoreDetails, detail.Name));
            foreach (string password in network ? new[] { "没有密码", "不加密" } : [])
                Assert.Contains(password, Strings.Chinese[approval ? "Config.RemoteExposure" : "Config.RemoteExposureOpen"]);
        }
        finally { window.Close(); }
    });

    // The approval setting of this Workbench says nothing about the service of another computer.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_approval_text_speaks_only_for_the_service_of_this_computer(bool approval) => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            page.ReadAddresses = () => [new("Ethernet", "", System.Net.NetworkInformation.NetworkInterfaceType.Ethernet,
                System.Net.NetworkInformation.OperationalStatus.Up, System.Net.IPAddress.Parse("192.168.56.10"))];
            Click(page.DetectTia); WpfContext.Complete(page.InstallationScanTask);
            window.Approvals.Enabled = approval;
            page.RemoteNav.IsChecked = true;
            foreach (var (address, running, own) in new[] { ("192.168.56.10", false, true), ("192.168.216.128", false, false),
                ("192.168.216.128", true, true), ("", false, true) })
            {
                page.RunningPrefix = () => running ? "http://192.168.56.10:8765/" : null;
                page.Model.Address = address; page.ShowServiceState(); WpfContext.Drain();
                Assert.Equal((own && approval, own && !approval, !own),
                    (page.NetworkNote.Visibility == Visibility.Visible, page.ApprovalOffNote.Visibility == Visibility.Visible,
                    page.OtherComputerNote.Visibility == Visibility.Visible));
                Assert.Equal(Loc.Current[own && !approval ? "Config.RemoteExposureOpen" : "Config.RemoteExposure"], page.Exposure.Text);
            }
        }
        finally { window.Close(); }
    });

    // Each session counts with its newest read, and a failure that is there now is never hidden by an earlier success.
    [Theory]
    [InlineData("ok", "Config.StatusRead", FeatureTone.Success)]
    [InlineData("ok-failed", "Config.StatusReadFailed", FeatureTone.Warning)]
    [InlineData("ok,failed", "1 of 2", FeatureTone.Warning)]
    [InlineData("ok,none", "read 2", FeatureTone.Success)]
    [InlineData("none,none", "2", FeatureTone.Success)]
    [InlineData("failed,failed,ok", "2 of 3", FeatureTone.Warning)]
    public void The_status_line_shows_the_newest_result_of_every_client(string clients, string expected, FeatureTone tone) => wpf.Run(() =>
    {
        var now = DateTimeOffset.UtcNow;
        var model = new ServiceConnectionsViewModel();
        JournalCall ok = Call("succeeded", ""), failed = Call("failed", "TIA_NOT_RUNNING");
        model.Start();
        model.Show(true, "", clients.Split(',').Select((state, index) => new ServiceConnection("s" + index, "client", now, now,
            state.StartsWith("ok", StringComparison.Ordinal) ? ok : null, state == "failed" ? failed : null,
            state switch { "ok" => ok, "none" => null, _ => failed })).ToArray());
        string text = expected switch
        {
            "Config.StatusReadFailed" => Loc.Current.T(expected, "GetProjectInfo", "TIA_NOT_RUNNING"),
            "1 of 2" => Loc.Current.T("Config.StatusManyFailed", 2, 1), "2 of 3" => Loc.Current.T("Config.StatusManyFailed", 3, 2),
            "read 2" => Loc.Current.T("Config.StatusManyRead", 2), "2" => Loc.Current.T("Config.StatusConnectedMany", 2),
            _ => Loc.Current[expected],
        };
        Assert.Equal((text, tone), (model.StatusText, model.StatusTone));
        Assert.Equal(tone == FeatureTone.Warning ? Loc.Current["Config.CheckFailedRead"] : "", model.Advice);
    });

    // A client that was closed without ending its session leaves the session behind. After a while the line says when it was last heard of.
    [Fact]
    public void A_silent_client_is_shown_with_its_last_activity() => wpf.Run(() =>
    {
        var now = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        var model = new ServiceConnectionsViewModel { Now = () => now };
        var read = Call("succeeded", "", now);
        ServiceConnection[] client = [new("a", "claude-code", now.AddMinutes(-5), now.AddMinutes(-5), read, null)];
        model.Start(); model.Show(true, "", client);
        Assert.Equal((Loc.Current["Config.StatusRead"], FeatureTone.Success), (model.StatusText, model.StatusTone));
        now += ServiceConnectionsViewModel.SilentAfter;
        model.Show(true, "", client);
        Assert.Equal((Loc.Current.T("Config.StatusSilentClient", "claude-code", read.Time.ToLocalTime().ToString("HH:mm")), FeatureTone.Unchecked),
            (model.StatusText, model.StatusTone));
        Assert.True(model.Complete);
    });

    // With the long label of V21.1 the release part gives way, not the project.
    [Fact]
    public void The_status_bar_shortens_the_release_before_the_project() => wpf.RunWithLanguage(AppLanguage.English, () =>
    {
        var window = Window();
        try
        {
            ((MainViewModel)window.DataContext).SelectedReleaseKey = "21.1";
            WpfContext.ShowWindow(window); WpfContext.Drain(); window.UpdateLayout();
            Assert.Equal("V21.1 · MTA   No project connected", window.SessionStatus.Text);
            string full = "V21.1 (not verified on a real machine) · MTA   No project connected";
            Assert.Equal((full, full), (window.SessionStatus.ToolTip, System.Windows.Automation.AutomationProperties.GetName(window.SessionStatusButton)));
            Assert.True(window.SessionStatusButton.ActualWidth + 1 >= window.SessionStatusButton.DesiredSize.Width && window.SessionStatus.ActualWidth + 1
                >= window.SessionStatus.Width, "The project is cut off.");
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Advice_waits_a_minute_and_goes_with_the_first_client()
    {
        var now = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        var model = new ServiceConnectionsViewModel { Now = () => now };
        model.Start(); model.Show(true, "", []);
        now += ServiceConnectionsViewModel.WaitGrace - TimeSpan.FromSeconds(1);
        model.Show(true, "", []);
        Assert.Equal(("", true), (model.Advice, model.HasNextStep));
        now += TimeSpan.FromSeconds(1);
        model.Show(true, "", []);
        Assert.Equal((Loc.Current["Config.ConnectClient"], false), (model.Advice, model.HasNextStep));
        model.Show(true, "", [new("a", "x\r\n已读到 TIA Portal " + new string('y', 80), now, null, null, null)]);
        Assert.Equal("", model.Advice);
        // A client chooses its name: it stays short and on one line.
        Assert.DoesNotContain('\n', model.StatusText);
        Assert.DoesNotContain(new string('y', 41), model.StatusText);
        model.Show(true, "", [new("a", "a", now, null, null, null), new("b", "", now, null, null, null)]);
        Assert.Equal(Loc.Current.T("Config.StatusConnectedMany", 2), model.StatusText);
        // The last client left: waiting starts again.
        model.Show(true, "", []);
        Assert.Equal((Loc.Current["Config.StatusWaiting"], ""), (model.StatusText, model.Advice));
        model.Show(false, "refused", []);
        Assert.Equal((Loc.Current["Config.StatusSilent"], Loc.Current["Config.ServiceSilent"], FeatureTone.Warning),
            (model.StatusText, model.Advice, model.StatusTone));
        model.Stop();
        Assert.Equal(("", "", false), (model.StatusText, model.Advice, model.Running));
    }

    [Fact]
    public void The_approval_button_opens_the_settings_and_changes_nothing() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            WpfContext.ShowWindow(window);
            var page = Page(window);
            window.Approvals.Enabled = false; WpfContext.Drain();
            Click(page.ApprovalSettings); WpfContext.Drain();
            Assert.Equal((true, window.SettingsContent.AiSection, false),
                (window.SettingsOpen, window.SettingsContent.SectionList.SelectedItem, window.Approvals.Enabled));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Only_a_stdio_host_outside_the_Workbench_brings_up_the_old_entry() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            VisibleHost Host(string transport, bool own) => new(4242, 1, "21", "host.exe", scratch, transport, null, "4.5", own, false);
            foreach (var (hosts, shown) in new[] { (Array.Empty<VisibleHost>(), false), ([Host("http", false), Host("stdio", true)], false),
                ([Host("stdio", false)], true), ([], false) })
            {
                page.HostList.ItemsSource = hosts;
                Assert.Equal(shown ? Visibility.Visible : Visibility.Collapsed, page.OldEntryNote.Visibility);
            }
        }
        finally { window.Close(); }
    });

    // The focus frame and the click area of a header that is only text end with the text.
    [Fact]
    public void The_header_of_the_details_is_as_wide_as_its_text() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            WpfContext.ShowWindow(window);
            var page = Page(window);
            window.UpdateLayout();
            var more = DesktopCapture.Descendants<System.Windows.Controls.Primitives.ToggleButton>(page.MoreDetails)
                .First(button => button.TemplatedParent == page.MoreDetails);
            Assert.InRange(more.ActualWidth, 24, 120);
            Assert.True(more.ActualHeight >= 24 && page.MoreDetails.ActualWidth > 400);
            ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(more)).Toggle();
            Assert.True(page.MoreDetails.IsExpanded);
        }
        finally { window.Close(); }
    });

    // The longest address and port are shown whole, and address, detection and port stand in one row.
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void The_address_row_shows_a_whole_address(double textSize) => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            window.Resources["Ui.FontSize.Caption"] = 12 * textSize;
            WpfContext.ShowWindow(window);
            var page = Page(window);
            page.RemoteNav.IsChecked = true;
            foreach (string address in new[] { "192.168.216.128", "255.255.255.255" })
            {
                page.Model.Address = address; page.Model.Port = "65535";
                WpfContext.Drain(); window.UpdateLayout();
                Assert.Equal(12 * textSize, page.ServerAddress.FontSize);
                foreach (var field in new[] { page.ServerAddress, page.ServerPort })
                    Assert.True(field.ViewportWidth > 0 && field.ExtentWidth <= field.ViewportWidth,
                        $"{field.Text}: {field.ExtentWidth} > {field.ViewportWidth}");
            }
            Rect Bounds(FrameworkElement part) => part.TransformToAncestor(page.ServerPane).TransformBounds(new Rect(part.RenderSize));
            var (first, scan, port) = (Bounds(page.ServerAddress), Bounds(page.ScanAddresses), Bounds(page.ServerPort));
            Assert.Equal((first.Top, first.Height, first.Top, first.Height), (scan.Top, scan.Height, port.Top, port.Height));
            Assert.True(first.Right < scan.Left && scan.Right < port.Left);
        }
        finally { window.Close(); }
    });

    private JournalCall Call(string outcome, string error, DateTimeOffset? time = null)
    {
        string directory = Directory.CreateDirectory(Path.Combine(scratch, "journal")).FullName;
        File.WriteAllText(Path.Combine(directory, "calls-fixture.jsonl"), System.Text.Json.JsonSerializer.Serialize(new { callProjection = 1, phase = "AFTER",
            id = "fixture", requestId = "fixture", tool = "GetProjectInfo", mcpProcessId = 1, host = "foundation", releaseKey = "21", isWrite = false,
            ok = outcome == "succeeded", outcome, errorCode = error, execution = "read-only", completeness = "complete",
            startedUtc = time ?? DateTimeOffset.UtcNow, utc = time ?? DateTimeOffset.UtcNow, actor = "mcp", mcpSession = "a" }) + "\n");
        using var reader = new CallJournalReader(directory, live: false);
        return Assert.Single(reader.Calls);
    }

    private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
        => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));

    private static MainWindow Window()
    {
        var model = ProjectPageTestSupport.Model(connected: false, release: "21");
        var window = new MainWindow(model, false, FeaturePageFixtures.Approvals(false));
        model.SelectedReleaseKey = "21";
        return window;
    }

    private ConfigurationView Page(MainWindow window)
    {
        SetupWizardTests.Bundle(scratch);
        File.WriteAllText(Path.Combine(scratch, "manifest", "delivery.json"), "{\"release\":\"4.6.0\"}");
        window.EnsureConfiguration(false, scratch);
        window.Navigate("Mcp");
        var page = window.Configuration!;
        page.Model.IsRemote = false;
        page.RunElevated = _ => throw new InvalidOperationException("This test must not elevate.");
        return page;
    }

    public void Dispose() { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
}
