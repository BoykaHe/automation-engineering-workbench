using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using TiaMcp.Core.Security;
using TiaMcp.Tests.Shared;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Themes;
using TiaMcp.Core.Protocol;
using Xunit;
using TiaOpenness.Gui.Configuration;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed partial class RemoteConfigurationTests(WpfContext wpf) : IDisposable
{
    private readonly string root = Path.Combine(FindRoot(), "bin-build", "relay-config-tests", Guid.NewGuid().ToString("N"));
    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "eng/msbuild/Version.props"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("worktree");
    }
    private const string Secret = "synthetic-http-access-key";

    private MainWindow ConfigurationWindow(bool running = false, string? install = null, string log = "", InstallationScan? scan = null)
    {
        _ = Engine;
        var preview = new ConfigurationPreview("21", install ?? @"C:\fixture\Portal V21", "127.0.0.1", false, running, true, Secret, log, scan);
        var window = new MainWindow(ProjectPageTestSupport.Model(connected: false, release: "21"), false, preview: preview);
        window.ShowConfiguration(false, root);
        return window;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Installation_scan_runs_off_dispatcher_and_cancels_between_probes(bool cancel)
    {
        wpf.Run(() =>
        {
            using var stop = new System.Threading.CancellationTokenSource();
            var dispatcher = Dispatcher.CurrentDispatcher;
            int releases = 0;
            var task = ConfigurationView.ScanInstallations(key =>
            {
                Assert.False(dispatcher.CheckAccess()); releases++;
                if (cancel) stop.Cancel();
                return new(key, "fixture");
            }, stop.Token);
            if (cancel)
            {
                Assert.ThrowsAny<OperationCanceledException>(() => WpfContext.Complete(task));
                Assert.Equal(1, releases);
            }
            else
            {
                WpfContext.Complete(task);
                Assert.Equal(9, releases);
                Assert.Equal("21", task.Result["21"].Key);
            }
        });
    }

    [Fact]
    public void Configuration_page_opens_without_probing_on_the_dispatcher() => wpf.Run(() =>
    {
        using var gate = new ManualResetEventSlim();
        var dispatcher = Dispatcher.CurrentDispatcher;
        var releaseCalls = new List<string>();
        var window = ConfigurationWindow(scan: new(key =>
        {
            Assert.False(dispatcher.CheckAccess());
            Assert.True(gate.Wait(TestDeadlines.Hang));
            releaseCalls.Add(key);
            return new(key is "20" or "21" ? Path.Combine(root, key) : null!, "fixture");
        }));
        var view = window.Configuration!;
        try
        {
            WpfContext.Drain();
            var tiles = view.ReleaseTiles.Children.Cast<RadioButton>().ToArray();
            Assert.All(tiles, tile => Assert.Equal(false, tile.Tag));
            Assert.Equal((false, false, Visibility.Visible), (view.Model.InstallReady, view.Model.HasInstallProblem, view.InstallChecking.Visibility));
            Assert.Equal(@"C:\fixture\Portal V21", view.TiaPath.Text);
            view.Model.ReleaseKey = "20";
            gate.Set();
            WpfContext.Complete(view.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
            Assert.All(tiles, tile => Assert.Equal(((TiaVersionDescriptor)tile.Content).Key is "20" or "21", tile.Tag));
            Assert.Equal((true, false), (view.Model.InstallReady, view.Model.HasInstallProblem));
            Assert.Equal(Path.Combine(root, "20"), view.TiaPath.Text);
            view.Model.ReleaseKey = "21";
            Assert.Equal(Path.Combine(root, "21"), view.TiaPath.Text);
            Assert.Equal(TiaVersionCatalog.Runnable.Select(release => release.Key), releaseCalls);
        }
        finally { gate.Set(); window.Close(); }
    });

    [Theory]
    [InlineData("21", true)]
    [InlineData("20", true)]
    [InlineData("20", false)]
    public void Startup_scan_preserves_saved_and_typed_paths(string initialRelease, bool saved) => wpf.Run(() =>
    {
        _ = Engine;
        string state = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
        string SavedPath(string key) => Path.Combine(root, "saved", key);
        void SaveRelease(string key) => ConfigCore.AtomicJson(Path.Combine(state, "http-v" + key + ".json"),
            new ServerSettings {
                Version = TiaVersionCatalog.Get(key).MajorVersion, ReleaseKey = key, TiaPath = SavedPath(key), Address = "127.0.0.1", Port = 9876
            });
        SaveRelease("20");
        if (saved) SaveRelease("21");

        string detectedPath = Path.Combine(root, "Portal V21");
        string api = Directory.CreateDirectory(Path.Combine(detectedPath, "PublicAPI", "V21", "net48")).FullName;
        File.WriteAllText(Path.Combine(api, "Siemens.Engineering.Base.dll"), "fixture");
        var model = ProjectPageTestSupport.Model(connected: false);
        var owner = new MainWindow(model, false);
        string? previous = System.Environment.GetEnvironmentVariable("TiaPortalLocation");
        try
        {
            System.Environment.SetEnvironmentVariable("TiaPortalLocation", detectedPath);
            model.SelectedReleaseKey = initialRelease;
            using var view = new ConfigurationView(owner, root, loadExisting: true, preview: null, serverStateDirectory: state);
            Assert.Equal(SavedPath(initialRelease), view.TiaPath.Text);
            Assert.Equal("9876", view.ServerPort.Text);
            view.SelectedReleaseKey = "21";
            Assert.False(view.InstallationScanTask.IsCompleted);
            string expected = saved ? SavedPath("21") : Path.Combine(root, "typed");
            if (!saved) view.TiaPath.Text = expected;
            Assert.Equal(expected, view.TiaPath.Text);
            WpfContext.Complete(view.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
            Assert.Equal(true, Assert.Single(view.ReleaseTiles.Children.Cast<RadioButton>(), tile => tile.IsChecked == true).Tag);
            Assert.Equal(expected, view.TiaPath.Text);

            Click(view.DetectTia);
            WpfContext.Complete(view.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
            Assert.Equal(detectedPath, view.TiaPath.Text);
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("TiaPortalLocation", previous);
            owner.Close();
        }
    });

    // Opening Settings (or the MCP page) builds the configuration page, which starts the automatic update check; the switch gates that start.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void Automatic_update_check_follows_the_setting_when_the_configuration_page_is_created(bool automatic, int requests) => wpf.Run(() =>
    {
        _ = Engine;
        string state = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
        var owner = new MainWindow(ProjectPageTestSupport.Model(connected: false), false);
        bool previousSetting = App.Settings.AutoCheckUpdates;
        int before = ConfigurationView.AutomaticChecksStarted;
        try
        {
            App.Settings.AutoCheckUpdates = automatic;
            using var view = new ConfigurationView(owner, root, loadExisting: true, preview: null, serverStateDirectory: state);
            Assert.Equal(requests, ConfigurationView.AutomaticChecksStarted - before);
        }
        finally { App.Settings.AutoCheckUpdates = previousSetting; owner.Close(); }
    });

    [Fact]
    public void Detect_button_scans_in_background_and_shows_progress() => wpf.Run(() =>
    {
        using var gate = new ManualResetEventSlim(true);
        var dispatcher = Dispatcher.CurrentDispatcher;
        int releases = 0;
        bool failProbe = false;
        var window = ConfigurationWindow(scan: new(key =>
        {
            Assert.False(dispatcher.CheckAccess());
            Assert.True(gate.Wait(TestDeadlines.Hang));
            if (failProbe) throw new IOException("fixture installation probe failed");
            releases++;
            return new(Path.Combine(root, key), "fixture");
        }));
        var view = window.Configuration!;
        try
        {
            WpfContext.Complete(view.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
            gate.Reset();
            Click(view.DetectTia);
            WpfContext.Drain();
            Assert.Equal((false, Visibility.Visible, Loc.Current["Config.Detecting"]),
                (view.Model.InstallReady, view.InstallChecking.Visibility, view.InstallChecking.Text));
            Assert.False(view.DetectTia.IsEnabled);
            gate.Set();
            WpfContext.Complete(view.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
            Assert.True(view.DetectTia.IsEnabled);
            Assert.Equal(2 * TiaVersionCatalog.Runnable.Count(), releases);
            Assert.Equal(Loc.Current.T("Config.TiaDetected", "21", "fixture", Path.Combine(root, "21")), window.ToastMessage.Text);
            failProbe = true;
            Click(view.DetectTia);
            WpfContext.Complete(view.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
            Assert.True(view.DetectTia.IsEnabled);
            Assert.Equal("fixture installation probe failed", window.ToastMessage.Text);
            Assert.Contains("fixture installation probe failed", view.ActivityLogText);
            Assert.True(view.Model.InstallReady);
        }
        finally { gate.Set(); window.Close(); }
    });

    [Fact]
    public void Closing_cancels_a_running_scan_and_applies_nothing() => wpf.Run(() =>
    {
        using var gate = new ManualResetEventSlim();
        using var lastProbe = new ManualResetEventSlim();
        var window = ConfigurationWindow(scan: new(key =>
        {
            if (key == TiaVersionCatalog.Runnable.Last().Key)
            {
                lastProbe.Set();
                Assert.True(gate.Wait(TestDeadlines.Hang));
            }
            return new(Path.Combine(root, key), "fixture");
        }));
        var view = window.Configuration!;
        try
        {
            Assert.False(view.InstallationScanTask.IsCompleted);
            Assert.True(lastProbe.Wait(TestDeadlines.Hang));
            window.Close();
            gate.Set();
            WpfContext.Complete(view.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
            Assert.All(view.ReleaseTiles.Children.Cast<RadioButton>(), tile => Assert.Equal(false, tile.Tag));
            Assert.Equal(@"C:\fixture\Portal V21", view.TiaPath.Text);
        }
        finally { gate.Set(); window.Close(); }
    });

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static void Navigate(MainWindow window, RadioButton item)
    {
        Assert.True(item.IsEnabled);
        var command = Assert.IsType<RoutedUICommand>(item.Command);
        Assert.Same(WorkbenchCommands.Navigate, command);
        Assert.True(command.CanExecute(item.CommandParameter, item));
        command.Execute(item.CommandParameter, item);
        WpfContext.Drain();
        Assert.Equal(item.Tag, window.CurrentPage);
    }

    [Fact]
    public void Mcp_page_shares_the_release_lock_and_the_transport() => wpf.Run(() =>
    {
        var window = ConfigurationWindow();
        try
        {
            var mcp = window.Configuration!;
            var host = WorkbenchRenderTests.CreateHost(window);
            void CheckCounts()
            {
                var roster = TiaMcp.Logic.ToolUsageCatalog.ProfileEntries(mcp.SelectedReleaseKey);
                Assert.Equal(roster.Count + " tools", mcp.ToolCount.Text);
                Assert.Equal(Loc.Current.T("Config.ToolCount", roster.Count), mcp.ToolCount.ToolTip);
                int lite = roster.Count(row => row!["profiles"]!.AsArray().Any(profile => (string?)profile == "lite"));
                Assert.Equal(lite + " lite", mcp.LiteCount.Text);
                Assert.Equal(Loc.Current.T("Config.LiteCount", lite), mcp.LiteCount.ToolTip);
            }
            var tiles = mcp.ReleaseTiles.Children.Cast<RadioButton>().ToArray();
            mcp.LocalNav.IsChecked = true;
            CheckCounts();
            Assert.Equal(Loc.Current["Config.HttpStopped"], mcp.TransportStatus.Text);
            Assert.Equal(Visibility.Visible, mcp.HostsCard.Visibility);
            Assert.Equal(9, tiles.Length);
            Assert.True((bool)Assert.Single(tiles, tile => tile.IsChecked == true).Tag);
            Assert.Single(tiles, tile => (bool)tile.Tag);
            // Only the installed release can be chosen; without a known installation every one can.
            Assert.All(tiles, tile => Assert.Equal((bool)tile.Tag, tile.IsEnabled));
            var undetected = tiles.First(tile => !(bool)tile.Tag);
            undetected.IsChecked = true;
            Assert.Equal(("21", false), (mcp.SelectedReleaseKey, undetected.IsChecked));
            mcp.Model.Installed = ((ViewModels.MainViewModel)window.DataContext).Session.Installed = InstalledReleases.Unknown;
            undetected.IsChecked = true;
            Assert.Equal(((TiaVersionDescriptor)undetected.Content).Key, mcp.SelectedReleaseKey);
            WpfContext.Drain();
            Assert.Equal("STA", mcp.ThreadText.Text);
            CheckCounts();
            mcp.SelectedReleaseKey = "21";
            mcp.SetReleaseEnabled(false);
            Assert.All(tiles, tile => Assert.False(tile.IsEnabled));
            mcp.SetReleaseEnabled(true);
            Assert.Single(tiles, tile => tile.IsEnabled && tile.IsChecked == true);
            mcp.RemoteNav.IsChecked = true;
            mcp.ServerAddress.Text = "127.0.0.1";
            mcp.ServerPort.Text = "8766";
            Assert.Equal("http://127.0.0.1:8766/mcp", mcp.LinkEndpoint.Text);
            Assert.DoesNotContain("8767", mcp.ConnectionExample.Text);
            Assert.Contains("\"url\": \"http://127.0.0.1:8766/mcp\"", mcp.ConnectionExample.Text);
            Assert.DoesNotContain(Secret, mcp.ConnectionExample.Text);
            string? copied = null;
            mcp.CopyText = value => copied = value;
            Click(mcp.CopyExample);
            Assert.Equal(mcp.ConnectionExample.Text, copied);
            Assert.Equal(Visibility.Visible, window.Toast.Visibility);
            Assert.Same(window.FindResource("Primer.ok"), window.ToastDot.Fill);
            Assert.Equal(Loc.Current["Config.ConnectionCopied"], window.ToastMessage.Text);
            mcp.ServerPort.Text = "bad";
            mcp.LocalNav.IsChecked = true;
            mcp.TiaPath.Text = @"C:\fixture\Local Portal";
            Assert.Equal(Loc.Current["Config.HttpStopped"], mcp.TransportStatus.Text);
            Assert.Equal("http://127.0.0.1:bad/mcp", mcp.LinkEndpoint.Text);
            Assert.Equal(Visibility.Visible, mcp.HostsCard.Visibility);
            Assert.Equal((Visibility.Visible, Visibility.Collapsed), (mcp.ServerPane.Visibility, mcp.AddressField.Visibility));
            mcp.HostList.Items.Add(new VisibleHost(37, 1, "21", Engine, root, "stdio", null, "1.0", false, false));
            Assert.Equal(Visibility.Visible, mcp.HostsCard.Visibility);
            mcp.HostList.Items.Clear();
            Assert.Equal(Visibility.Visible, mcp.HostsCard.Visibility);
            Assert.Equal(Loc.Current.T("Config.InstallMissing", "TIA Portal V21"), mcp.InstallProblemText.Text);
            Assert.Same(mcp, window.Configuration);
            Assert.Same(mcp, window.ConfigurationHost.Content);
            Assert.True(host.IsAncestorOf(mcp));
            Navigate(window, window.RailEnvironment); Navigate(window, window.RailMcp);
            Assert.Same(mcp, window.ConfigurationHost.Content);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Keyboard_can_select_local_transport_and_reopen_the_install_path_editor() => wpf.Run(() =>
    {
        var window = ConfigurationWindow();
        try
        {
            WpfContext.ShowWindow(window);
            var mcp = window.Configuration!;
            Assert.True(mcp.LocalNav.Focus());
            WpfContext.PressSpace(mcp.LocalNav);
            Assert.True(mcp.LocalNav.IsChecked);
            Assert.False(mcp.InstallEditor.IsVisible);
            var toggle = mcp.ChangeInstall;
            Assert.True(toggle.Focus());
            WpfContext.PressSpace(toggle);
            WpfContext.Drain();
            Assert.True(mcp.InstallEditor.IsVisible);
            Assert.True(mcp.TiaPath.IsVisible);
            Assert.True(mcp.TiaPath.Focus());
            Assert.Equal("127.0.0.1", mcp.ServerAddress.Text);
            Assert.Equal("8765", mcp.ServerPort.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Firewall_keeps_its_prompt_and_cancel_changes_nothing() => wpf.Run(() =>
    {
        var window = ConfigurationWindow();
        try
        {
            WpfContext.ShowWindow(window);
            var mcp = window.Configuration!;
            Click(mcp.DetectTia);
            void CheckPrompt(Action action, string caption, string expectedText)
            {
                string? title = null;
                var messages = new List<string>();
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => {
                    var prompt = window.OwnedWindows.Cast<Window>().Single();
                    Assert.IsType<WorkbenchMessageBox>(prompt);
                    title = prompt.Title;
                    messages.AddRange(WorkbenchRenderFeaturePagesTests.Descendants<TextBlock>(prompt).Select(text => text.Text));
                    prompt.Close();
                });
                action();
                WpfContext.Drain();
                Assert.Equal(caption, title);
                Assert.Contains(messages, text => text.Contains(expectedText, StringComparison.Ordinal));
            }
            // Only a network address needs the permission.
            mcp.ServerAddress.Text = "192.168.56.10";
            CheckPrompt(() => Click(mcp.Network), Loc.Current["Config.Network"], Loc.Current["Config.NetworkPrompt"]);
            Assert.Equal(("192.168.56.10", false), (mcp.ServerAddress.Text, mcp.HasRunningServer));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(1024, 640)]
    [InlineData(1366, 860)]
    public void Configuration_pages_render_in_both_languages_and_all_contrast_modes(int width, int height) => wpf.Run(() =>
    {
        var appearance = ThemeManager.Current;
        var previous = (appearance.Theme, appearance.HighContrastOverride, Loc.Current.Language);
        var window = ConfigurationWindow();
        try
        {
            var host = WorkbenchRenderTests.CreateHost(window, width, height);
            var mcp = window.Configuration!;
            foreach (var language in new[] { AppLanguage.English, AppLanguage.Chinese })
            foreach (var mode in new[] { "Light", "Dark", "HighContrast" })
            {
                Loc.Current.Language = language;
                appearance.Theme = mode == "Dark" ? AppTheme.Dark : AppTheme.Light;
                appearance.HighContrastOverride = mode == "HighContrast";
                WorkbenchRenderTests.ApplyCurrentPalette(host);
                foreach (bool remote in new[] { true, false })
                {
                    (remote ? mcp.RemoteNav : mcp.LocalNav).IsChecked = true;
                    host.UpdateLayout(); WpfContext.Drain(); host.UpdateLayout();
                    var control = remote ? mcp.ScanAddresses : mcp.StartServer;
                    var bounds = control.TransformToAncestor(host).TransformBounds(new Rect(control.RenderSize));
                    Assert.True(control.ActualHeight >= 24 && new Rect(host.RenderSize).Contains(bounds), $"{remote} {language} {mode} {bounds}");
                    Assert.Equal(Visibility.Visible, mcp.HostsCard.Visibility);
                    var output = Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR");
                    if (!string.IsNullOrEmpty(output))
                    {
                        var folder = Directory.CreateDirectory(Path.Combine(output, "configuration"));
                        var file = $"Mcp-{(remote ? "network" : "local")}-{width}x{height}-{language}-{mode}.png";
                        WorkbenchRenderTests.SaveRender(host, Path.Combine(folder.FullName, file), width, height);
                    }
                }
                Assert.True(mcp.ModeHead.IsWrapped);
                var title = mcp.ModeTitle.TranslatePoint(new Point(), host);
                var modes = mcp.LocalNav.TranslatePoint(new Point(), host);
                Assert.True(modes.Y >= title.Y + mcp.ModeTitle.ActualHeight);
                Assert.Equal(9, mcp.ReleaseTiles.Columns);
                foreach (RadioButton tile in mcp.ReleaseTiles.Children)
                {
                    bool installed = (bool)tile.Tag;
                    Assert.Same(tile.FindResource(installed ? "Primer.Tile" : "Primer.Tile.Muted"), tile.Style);
                    var dash = Assert.IsType<System.Windows.Shapes.Rectangle>(tile.Template.FindName("Dash", tile));
                    Assert.Equal(installed ? Visibility.Collapsed : Visibility.Visible, dash.Visibility);
                    var labels = WorkbenchRenderFeaturePagesTests.Descendants<TextBlock>(tile).ToArray();
                    bool verified = ((TiaMcp.Versioning.TiaVersionDescriptor)tile.Content).RealMachineVerified;
                    var unverified = Assert.Single(labels, label => label.Name == "UnverifiedLabel");
                    Assert.Equal((Loc.Current["Config.ReleaseUnverified"], verified ? Visibility.Collapsed : Visibility.Visible),
                        (unverified.Text, unverified.Visibility));
                    Assert.Equal(verified ? 2 : 3, labels.Count(label => label.Visibility == Visibility.Visible));
                    var mark = Assert.Single(labels, label => label.Name == "InstalledLabel");
                    Assert.Equal(Loc.Current[installed ? "Config.Found" : "Config.NotInstalled"], mark.Text);
                    Assert.Same(tile.FindResource(installed ? "Primer.ok" : "Primer.textFaint"), mark.Foreground);
                    var titleLabel = Assert.Single(labels, label => label.Name == "ReleaseName");
                    Assert.Same(installed ? tile.Foreground : tile.FindResource("Primer.textFaint"), titleLabel.Foreground);
                }
                Assert.Equal(mcp.McpColumn.ActualWidth, mcp.InstallationCard.ActualWidth);
                Assert.Equal(28, mcp.ChangeInstall.ActualHeight);
                Assert.Equal("MTA", mcp.ThreadText.Text);
            }
        }
        finally
        {
            window.Close();
            (appearance.Theme, appearance.HighContrastOverride, Loc.Current.Language) = previous;
        }
    });
    private string Engine
    {
        get
        {
            foreach (string relative in new[] { "manifest/package-manifest.json", "manifest/delivery.json", "runtime/v21/TiaMcp.FoundationHost.exe" })
            {
                string path = Path.Combine(root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "{}");
            }
            return ConfigCore.Engine(root, "21");
        }
    }

    [Fact]
    public void The_service_is_started_without_a_key_and_needs_a_TIA_folder() => wpf.Run(() =>
    {
        _ = Engine;
        string hostArguments = ConfigCore.Arguments(new ServerSettings { ReleaseKey = "21", Address = "127.0.0.1", Port = 8765, TiaPath = "TIA path" }, root);
        Assert.Equal("Invalid process argument.", Assert.Throws<ArgumentException>(
            () => ConfigCore.Arguments(new ServerSettings { ReleaseKey = "21", Address = "127.0.0.1", Port = 8765 }, root)).Message);
        Assert.DoesNotContain("--http-api-key", hostArguments);
        Assert.Contains("--http-prefix", hostArguments);
    });

    [Theory]
    [InlineData(AppLanguage.English)][InlineData(AppLanguage.Chinese)]
    public void Proxy_check_compares_routes_without_keys_and_localizes_guidance(AppLanguage language) => wpf.Run(() =>
    {
        var previous = Loc.Current.Language;
        try
        {
            Loc.Current.Language = language;
            string? Env(string name) => name == "HTTP_PROXY" ? "http://user:proxy-secret@127.0.0.1:7897" : null;
            var policy = new RemoteProxyPolicy(Env, new WebProxy(), _ => [IPAddress.Parse("192.0.2.10")]);
            var routes = new List<Uri?>();
            var finding = ProxyConnectionInspector.Inspect(["http://192.168.1.10:8765/mcp"], Env, policy,
                (_, proxy) => { routes.Add(proxy); return proxy == null ? 200 : 502; }, "WinINET: fixture");
            Assert.Equal("ProxyCaptured", finding.Result); Assert.Null(routes[0]); Assert.NotNull(routes[1]);
            Assert.Contains("200", finding.Evidence); Assert.Contains("502", finding.Evidence); Assert.Contains("NO_PROXY", finding.Evidence);
            Assert.DoesNotContain("proxy-secret", finding.Evidence); Assert.DoesNotContain(Secret, finding.Evidence);
            Assert.Equal(Loc.Current["Env.ProxyRemote"], EnvironmentCheckCatalogue.Name("proxy-remote").Resolve());
            Assert.Contains("NO_PROXY", EnvironmentCheckCatalogue.Fix("proxy-remote").Resolve());
            // Guidance only: the Workbench changes no client.
            Assert.False(EnvironmentCheckCatalogue.Row(finding).CanRepair);
            var context = new EnvironmentCheckContext { RemoteEndpoints = ["http://192.168.1.10:8765/mcp"] };
            var sources = new EnvironmentProbeSources { ProxyConnection = _ => finding };
            Assert.Same(finding, new WorkbenchEnvironmentChecks(context, sources).Run().Single(f => f.Id == "proxy-remote"));
        }
        finally { Loc.Current.Language = previous; }
    });

    // A service of this computer that is not started is no fault of the network; a silent remote one still is.
    [Theory]
    [InlineData("http://127.0.0.1:8765/mcp", 0, "LocalStopped", EnvironmentFindingStatus.Info)]
    [InlineData("http://127.0.0.1:8765/mcp", 200, "Pass", EnvironmentFindingStatus.Pass)]
    [InlineData("http://192.168.1.10:8765/mcp", 0, "Fail", EnvironmentFindingStatus.Fail)]
    public void A_stopped_local_service_is_not_reported_as_an_unreachable_endpoint(string endpoint, int answer, string result, EnvironmentFindingStatus status)
    {
        var policy = new RemoteProxyPolicy(_ => null, new WebProxy(), _ => [IPAddress.Parse("192.0.2.10")]);
        var finding = ProxyConnectionInspector.Inspect([endpoint], _ => null, policy, (_, _) => answer, "WinINET: fixture");
        Assert.Equal((result, status), (finding.Result, finding.Status));
        Assert.False(EnvironmentCheckCatalogue.Row(finding).CanRepair);
    }

    [Fact]
    public async Task Reachability_probes_use_real_HTTP_without_sending_an_access_key()
    {
        static WebApplication Application(int status, Action<HttpContext> inspect)
        {
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
            var app = builder.Build(); app.Run(context => { inspect(context); context.Response.StatusCode = status; return Task.CompletedTask; }); return app;
        }
        int direct = 0, proxied = 0;
        string? directAuthorization = null, proxyAuthorization = null;
        await using var endpoint = Application(200, context => { directAuthorization = context.Request.Headers.Authorization.ToString(); direct++; });
        await using var proxy = Application(502, context => { proxyAuthorization = context.Request.Headers.Authorization.ToString(); proxied++; });
        await endpoint.StartAsync(); await proxy.StartAsync();
        var target = new Uri(endpoint.Urls.Single() + "/mcp/health");
        Assert.Equal(200, await Task.Run(() => ProxyConnectionInspector.Probe(target, null)));
        Assert.Equal(502, await Task.Run(() => ProxyConnectionInspector.Probe(target, new Uri(proxy.Urls.Single()))));
        Assert.Equal(1, direct); Assert.Equal(1, proxied);
        Assert.Equal("", directAuthorization); Assert.Equal("", proxyAuthorization);
    }

    [Fact]
    public void Readiness_timeout_reports_elapsed_time_without_the_successful_health_status()
    {
        var paths = new List<string>();
        Dictionary<string, object> Probe(string url, ref HttpStatusCode? status)
        {
            paths.Add(new Uri(url).AbsolutePath);
            if (paths.Count == 1)
            {
                status = HttpStatusCode.OK;
                return new() { ["fileVersion"] = "1.0" };
            }
            Assert.Null(status);
            throw new WebException("Fixture timeout", WebExceptionStatus.Timeout);
        }

        string? metrics = null;
        var error = Assert.Throws<WebException>(() => ConfigCore.TestRemote("127.0.0.1", 8765, value => metrics = value, Probe));
        Assert.Equal(WebExceptionStatus.Timeout, error.Status);
        Assert.Equal(new[] { "/mcp/health", "/mcp/ready" }, paths);
        Assert.Matches(@"^\d+ ms$", metrics);
    }

    [Fact]
    public async Task Health_status_follows_the_tested_endpoint_and_clears_when_the_target_changes()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        await using var server = builder.Build();
        bool ready = true;
        int status = 200;
        server.MapGet("/mcp/health", () => Results.Json(new { fileVersion = "1.0" }));
        server.MapGet("/mcp/ready", () => Results.Json(new { mcpHostReady = ready }, statusCode: status));
        await server.StartAsync();
        wpf.Run(() =>
        {
            var window = ConfigurationWindow(running: true);
            try
            {
                var mcp = window.Configuration!;
                mcp.ServerPort.Text = new Uri(server.Urls.Single()).Port.ToString();
                Assert.Equal(Loc.Current.T("Config.HttpRunning", 8765), mcp.TransportStatus.Text);
                void Probe(string expected, string expectedMetrics)
                {
                    var finished = new TaskCompletionSource<bool>();
                    void Changed(object sender, DependencyPropertyChangedEventArgs args)
                    {
                        if (mcp.Panes.IsEnabled) finished.TrySetResult(true);
                    }
                    mcp.Panes.IsEnabledChanged += Changed;
                    try
                    {
                        Click(mcp.TestClient);
                        Assert.False(mcp.Panes.IsEnabled);
                        WpfContext.Complete(finished.Task.WaitAsync(TiaMcp.Tests.Shared.TestDeadlines.Hang));
                        Assert.True(mcp.Panes.IsEnabled);
                        Assert.Equal(expected == "Config.ProbeOk", mcp.CopyEndpoint.IsEnabled);
                        Assert.Equal(Loc.Current[expected], mcp.HealthResult.Text);
                        Assert.Matches("^" + expectedMetrics + @" · \d+ ms$", mcp.ProbeMetrics.Text);
                    }
                    finally { mcp.Panes.IsEnabledChanged -= Changed; }
                }
                Probe("Config.ProbeOk", "200 OK");
                ready = false;
                Probe("Config.TestFailed", "200 OK");
                status = 503;
                Probe("Config.TestFailed", "503 ServiceUnavailable");
                mcp.ServerPort.Text = "8766";
                Assert.Empty(mcp.ProbeMetrics.Text);
                Assert.Equal(Loc.Current["Config.NoProbe"], mcp.HealthResult.Text);
                Assert.Equal(Loc.Current.T("Config.HttpRunning", 8765), mcp.TransportStatus.Text);
            }
            finally { window.Close(); }
        });
    }

    public void Dispose()
    {
        // The page's last folder check can still be reading the simulated installation.
        TestPaths.DeleteDirectoryBestEffort(root);
    }
}
