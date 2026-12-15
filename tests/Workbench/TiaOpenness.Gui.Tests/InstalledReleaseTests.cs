using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TiaMcp.Tests.Shared;
using TiaMcp.Versioning;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Themes;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// The installed TIA release decides what the Workbench uses. The installations are fixtures; the page, the session model and the files are real.
[Collection(WpfCollection.Name)]
public sealed class InstalledReleaseTests(WpfContext wpf) : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "installed 中文 " + Guid.NewGuid().ToString("N"));
    private readonly (bool, Settings.ServiceStartTarget?) autoStart = (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget);

    public static TheoryData<string> Releases() => [.. TiaVersionCatalog.All.Select(release => release.Key)];

    [Theory]
    [MemberData(nameof(Releases))]
    public void The_only_installed_release_is_used_and_no_other_one_can_be_chosen(string installed) => wpf.Run(() =>
    {
        string other = installed == "21" ? "20" : "21";
        var window = Window(other, installed);
        try
        {
            var page = Scanned(window);
            Assert.Equal((installed, installed), (page.SelectedReleaseKey, Model(window).SelectedReleaseKey));
            Assert.Equal((Loc.Current.T("Config.ReleaseCorrectedSingle", Label(other), Label(installed)), Visibility.Visible),
                (page.ReleaseNoteText.Text, page.ReleaseNote.Visibility));
            Assert.Contains(page.ReleaseNoteText.Text, page.ActivityLogText);
            Assert.Equal(new[] { installed }, Enabled(page));
            // Neither list accepts another release, also before it was opened for the first time.
            page.Model.ReleaseKey = other;
            Model(window).SelectedReleaseKey = other;
            WpfContext.Drain();
            Assert.Equal((installed, installed, true), (page.SelectedReleaseKey, Model(window).SelectedReleaseKey, Tile(page, installed).IsChecked));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Several_installed_releases_leave_the_choice_among_them() => wpf.Run(() =>
    {
        var window = Window("21", "17", "19", "21.1");
        try
        {
            var page = Scanned(window);
            // The automatic selection: the newest verified release.
            Assert.Equal("19", page.SelectedReleaseKey);
            Assert.Equal(Loc.Current.T("Config.ReleaseCorrected", "V21", "V19"), page.ReleaseNoteText.Text);
            Assert.Equal(new[] { "17", "19", "21.1" }, Enabled(page));
            Tile(page, "17").IsChecked = true;
            Assert.Equal(("17", "17", Visibility.Collapsed), (page.SelectedReleaseKey, Model(window).SelectedReleaseKey, page.ReleaseNote.Visibility));
            Tile(page, "18").IsChecked = true;
            Assert.Equal(("17", true), (page.SelectedReleaseKey, Tile(page, "17").IsChecked));
            // The lists on the Project page show a missing release as such.
            WpfContext.ShowWindow(window);
            foreach (string name in new[] { "ReleasePicker", "FileRelease" })
            {
                var picker = (ComboBox)ProjectPageTestSupport.Find(window, name);
                var list = new ComboBox { DataContext = picker.DataContext, ItemsSource = picker.ItemsSource, ItemContainerStyle = picker.ItemContainerStyle };
                var shown = new Window { Content = list, Width = 300, Height = 100 };
                try
                {
                    WpfContext.ShowWindow(shown);
                    list.IsDropDownOpen = true; WpfContext.Drain(); shown.UpdateLayout();
                    foreach (TiaVersionDescriptor release in list.Items)
                    {
                        var item = Assert.IsType<ComboBoxItem>(list.ItemContainerGenerator.ContainerFromItem(release));
                        bool available = release.Key is "17" or "19" or "21.1";
                        Assert.Equal((available, available ? null : Loc.Current["Config.NotInstalledHere"]), (item.IsEnabled, (string?)item.ToolTip));
                    }
                }
                finally { shown.Close(); }
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("none")]
    [InlineData("failed")]
    [InlineData("unfinished")]
    public void Without_a_found_installation_every_release_stays_available(string scan) => wpf.Run(() =>
    {
        using var gate = new ManualResetEventSlim(scan != "unfinished");
        var window = Window("20", _ =>
        {
            Assert.True(gate.Wait(TestDeadlines.Hang));
            return scan == "failed" ? throw new IOException("fixture scan failed") : new(null, "fixture");
        });
        try
        {
            var page = window.Configuration!;
            if (scan != "unfinished") Scanned(window); else WpfContext.Drain();
            Assert.Equal(("20", Visibility.Collapsed), (page.SelectedReleaseKey, page.ReleaseNote.Visibility));
            Assert.Equal(9, Enabled(page).Length);
            Assert.Equal(Loc.Current[scan == "none" ? "Config.ReleaseHintNone" : "Config.ReleaseHint"], page.ReleaseSummary.Text);
            Tile(page, "16").IsChecked = true;
            Assert.Equal(("16", "16"), (page.SelectedReleaseKey, Model(window).SelectedReleaseKey));
        }
        finally { gate.Set(); window.Close(); }
    });

    [Fact]
    public void A_folder_chosen_by_hand_adds_the_release_it_holds() => wpf.Run(() =>
    {
        // Portal V17 also carries the API of V16; that makes no V16 installation.
        string folder = Install("17"); Directory.CreateDirectory(Path.Combine(folder, "PublicAPI", "V16"));
        File.WriteAllText(Path.Combine(folder, "PublicAPI", "V16", "Siemens.Engineering.dll"), "fixture");
        var window = Window("20", "20");
        try
        {
            var page = Scanned(window);
            WpfContext.Complete(page.UseFolder(Path.Combine(scratch, "nothing here")));
            Assert.Equal(("20", Visibility.Collapsed), (page.SelectedReleaseKey, page.ReleaseNote.Visibility));
            WpfContext.Complete(page.UseFolder(folder));
            Assert.Equal(("17", "17", folder), (page.SelectedReleaseKey, Model(window).SelectedReleaseKey, page.Model.TiaPath));
            Assert.Equal(Loc.Current.T("Config.ReleaseFromFolder", "V20", "V17"), page.ReleaseNoteText.Text);
            Assert.Equal(new[] { "17", "20" }, Enabled(page));
            // The next scan misses it again and keeps it; once the folder is gone, so is the release.
            Rescan(page);
            Assert.Equal(("17", folder), (page.SelectedReleaseKey, page.Model.TiaPath));
            Directory.Delete(folder, true);
            Rescan(page);
            Assert.Equal("20", page.SelectedReleaseKey);
            Assert.Equal(new[] { "20" }, Enabled(page));
        }
        finally { window.Close(); }
    });

    // One quiet line while the folder is good; the field opens on request and closes after a valid choice.
    [Fact]
    public void The_installation_is_one_line_until_it_is_changed() => wpf.Run(() =>
    {
        var window = Window("20", "20");
        try
        {
            WpfContext.ShowWindow(window);
            var page = Scanned(window);
            (bool Line, bool Problem, bool Field) Shown()
            { WpfContext.Drain(); window.UpdateLayout(); return (page.InstallLine.IsVisible, page.InstallProblem.IsVisible, page.InstallEditor.IsVisible); }
            Assert.Equal((true, false, false), Shown());
            Assert.Equal(("TIA Portal V20", Path.Combine(scratch, "found", "20")), (page.InstallName.Text, page.InstallFolder.ToolTip));
            var change = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(page.ChangeInstall);
            ((System.Windows.Automation.Provider.IToggleProvider)change).Toggle();
            page.ChangeInstall.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, page.ChangeInstall));
            Assert.Equal((true, false, true), Shown());
            Assert.True(page.TiaPath.IsFocused);
            Rect Bounds(FrameworkElement part) => part.TransformToAncestor(page.InstallEditor).TransformBounds(new Rect(part.RenderSize));
            Assert.Equal((Bounds(page.TiaPath).Top, Bounds(page.TiaPath).Height), (Bounds(page.BrowseTia).Top, Bounds(page.BrowseTia).Height));
            Assert.Equal((Bounds(page.TiaPath).Top, Bounds(page.TiaPath).Height), (Bounds(page.DetectTia).Top, Bounds(page.DetectTia).Height));
            // The folder of the programs is accepted for the installation around it.
            string folder = Install("18"), programs = Directory.CreateDirectory(Path.Combine(folder, "Bin")).FullName;
            WpfContext.Complete(page.UseFolder(programs + Path.DirectorySeparatorChar));
            Assert.Equal(("18", folder), (page.SelectedReleaseKey, page.Model.TiaPath));
            Assert.Equal((true, false, false), Shown());
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("missing", "Config.InstallMissing")]
    [InlineData("no-api", "Config.InstallWithoutApi")]
    [InlineData("other", "Config.InstallOther")]
    public void A_folder_that_cannot_be_used_says_why_and_opens_the_field(string folder, string reason) => wpf.Run(() =>
    {
        // A service runs, so the release cannot follow the folder.
        var window = Window("21", "21");
        try
        {
            var page = Scanned(window);
            page.Model.ReleaseEnabled = false;
            string path = folder switch { "missing" => Path.Combine(scratch, "nothing"), "other" => Install("21.1"),
                _ => Directory.CreateDirectory(Path.Combine(scratch, "empty")).FullName };
            WpfContext.Complete(page.UseFolder(path));
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (!page.Model.HasInstallProblem && waited.Elapsed < TestDeadlines.Hang) WpfContext.Drain();
            string expected = folder == "other" ? Loc.Current.T(reason, "TIA Portal " + Label("21.1"), "TIA Portal V21")
                : Loc.Current.T(reason, "TIA Portal V21");
            Assert.Equal((expected, Visibility.Visible, Visibility.Visible, Visibility.Collapsed),
                (page.InstallProblemText.Text, page.InstallProblem.Visibility, page.InstallEditor.Visibility, page.InstallLine.Visibility));
            Rescan(page);
            Assert.Equal((true, false, false), (page.Model.InstallReady, page.Model.HasInstallProblem, page.Model.EditingInstall));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_long_path_keeps_its_beginning_and_its_end() => wpf.Run(() =>
    {
        const string path = @"C:\Program Files\Siemens\Automation\Portal V21";
        var text = new Controls.PathText { Path = path };
        text.Measure(new Size(double.PositiveInfinity, 30));
        double whole = text.DesiredSize.Width;
        Assert.Equal(path, text.ShownText);
        text.Measure(new Size(whole / 2, 30));
        Assert.True(text.DesiredSize.Width <= whole / 2);
        Assert.Matches(@"^C:\\.+….+V21$", text.ShownText);
        Assert.Equal(path, text.ToolTip);
        Assert.Equal(path, new System.Windows.Automation.Peers.TextBlockAutomationPeer((TextBlock)text.Child).GetName());
    });

    // 4.6.0 and older saved the service of V21 on a computer that only has V21.1 (#31). The address that the AI clients know stays. Nothing
    // is written before the user starts a service: the missing installation can be a drive that is not there yet.
    [Theory]
    [InlineData("21")]
    [InlineData("21.1")]
    public void A_service_saved_for_a_missing_release_keeps_its_address_and_nothing_is_written(string opened) => wpf.Run(() =>
    {
        string state = Directory.CreateDirectory(Path.Combine(scratch, "config")).FullName, install = Install("21.1");
        Bundle();
        ConfigCore.AtomicJson(Path.Combine(state, "http-v21.json"), new ServerSettings { Version = 21, ReleaseKey = "21", Address = "127.0.0.1", Port = 9100,
            TiaPath = install });
        string before = File.ReadAllText(Path.Combine(state, "http-v21.json"));
        string? location = Environment.GetEnvironmentVariable("TiaPortalLocation");
        Environment.SetEnvironmentVariable("TiaPortalLocation", install);
        try
        {
            foreach (bool first in new[] { true, false })
            {
                var model = ProjectPageTestSupport.Model(connected: false);
                var owner = new MainWindow(model, false);
                try
                {
                    model.SelectedReleaseKey = first ? opened : "21.1";
                    using var view = new ConfigurationView(owner, scratch, loadExisting: true, preview: null, serverStateDirectory: state);
                    WpfContext.Complete(view.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
                    Assert.Equal(("21.1", "http://127.0.0.1:9100/mcp", install), (view.SelectedReleaseKey, view.ServiceEndpoint, view.Model.TiaPath));
                    Assert.Equal(Loc.Current.T("Config.ReleaseCorrectedSingle", "V21", Label("21.1")) + "\n"
                        + Loc.Current.T("Config.ReleaseThisRun", Label("21.1")), view.Model.ReleaseNote);
                    Assert.False(File.Exists(Path.Combine(state, "http-v21.1.json")));
                    // A click on the release, although it is selected already, makes it the user's.
                    Tile(view, "21.1").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal(("", "http://127.0.0.1:9100/mcp"), (view.Model.ReleaseNote, view.ServiceEndpoint));
                }
                finally { owner.Close(); }
            }
            Assert.Equal(before, File.ReadAllText(Path.Combine(state, "http-v21.json")));
        }
        finally { Environment.SetEnvironmentVariable("TiaPortalLocation", location); }
    });

    [Fact]
    public void The_note_stays_when_the_service_starts_by_itself_and_goes_with_the_users_choice() => wpf.Run(() =>
    {
        App.Settings.StartServiceTarget = new("20", "127.0.0.1", 9020); App.Settings.StartServiceWithWorkbench = true;
        folders["19"] = Install("19"); folders["20"] = Install("20");
        var window = Window("17", "19", "20");
        try
        {
            var page = Scanned(window);
            string note = Loc.Current.T("Config.ReleaseCorrected", "V17", "V20");
            Assert.Equal(note, page.Model.ReleaseNote);
            bool started = false;
            page.DiscoverHosts = () => []; page.StartServiceOverride = () => started = true;
            WpfContext.Complete(page.StartWithWorkbench());
            Assert.Equal((true, note), (started, page.Model.ReleaseNote));
            Tile(page, "19").IsChecked = true;
            Assert.Equal("", page.Model.ReleaseNote);
        }
        finally { window.Close(); }
    });

    // Two facts decide: the mode, and whether the service runs in this Workbench. The typed address never does.
    public static TheoryData<bool, bool, bool, bool> Facts()
    {
        var data = new TheoryData<bool, bool, bool, bool>();
        foreach (bool remote in new[] { false, true })
            foreach (bool running in new[] { false, true })
                foreach (bool approval in new[] { false, true })
                    foreach (bool installed in new[] { false, true }) data.Add(remote, running, approval, installed);
        return data;
    }

    [Theory]
    [MemberData(nameof(Facts))]
    public void The_mode_and_the_running_service_decide_and_typing_changes_nothing(bool remote, bool running, bool approval, bool installed) => wpf.Run(() =>
    {
        // V20 is installed here. V21 is the other computer's, or installed here too.
        var window = installed ? Window("21", "20", "21") : Window("20", "20");
        try
        {
            var page = Scanned(window);
            window.Approvals.Enabled = approval;
            page.RemoteNav.IsChecked = remote; page.LocalNav.IsChecked = !remote;
            if (remote) Tile(page, "21").IsChecked = true;
            page.RunningPrefix = () => running ? (remote ? "http://192.168.56.10:8765/" : "http://127.0.0.1:8765/") : null;
            string release = remote || installed ? "21" : "20";
            page.Model.Port = "9000";
            foreach (string typed in remote ? ["", .. Enumerable.Range(1, "192.168.99.10".Length).Select(length => "192.168.99.10"[..length]), "192.168.56.10"]
                : new[] { "" })
            {
                page.Model.Address = typed; page.ShowServiceState(); WpfContext.Drain();
                Assert.Equal((remote, release, "9000", typed, ""), (page.Model.IsRemote, page.SelectedReleaseKey, page.Model.Port, page.Model.Address,
                    page.Model.ReleaseNote));
                Assert.Equal(remote ? 9 : installed ? 2 : 1, Enabled(page).Length);
                bool unknown = remote && !running;
                Assert.Equal((unknown, remote && running && approval, !approval), (Shown(page.OtherComputerNote), Shown(page.NetworkNote),
                    Shown(page.ApprovalOffNote)));
                if (!approval) Assert.Equal(Loc.Current[unknown ? "Config.ApprovalOffHere" : "Config.ApprovalOff"], page.ApprovalOffText.Text);
                Assert.Equal(Loc.Current[unknown ? "Config.RemoteExposure" : remote ? approval ? "Config.RemoteExposure" : "Config.RemoteExposureOpen"
                    : approval ? "Config.LocalExposure" : "Config.LocalExposureOpen"], page.Exposure.Text);
                // A release of another computer is marked and no reason for a warning; the folder and its detection stay within reach.
                Assert.Equal((installed, false, Visibility.Visible),
                    (Equals(Tile(page, "21").Tag, true), page.Model.HasInstallProblem, page.InstallDetails.Visibility));
                Assert.True(page.DetectTia.IsEnabled);
            }
        }
        finally { window.Close(); }
        static bool Shown(UIElement part) => part.Visibility == Visibility.Visible;
    });

    // A service of this computer needs an installation of this computer. Nothing is written or asked before that is clear.
    [Fact]
    public void A_start_with_a_release_that_is_not_installed_is_refused_with_the_installed_ones_to_choose() => wpf.Run(() =>
    {
        folders["20"] = Install("20");
        var window = Window("20", "20");
        try
        {
            var page = Scanned(window);
            page.ConfirmNetwork = _ => throw new InvalidOperationException("Nothing may be asked.");
            page.RunElevated = _ => throw new InvalidOperationException("Nothing may elevate.");
            page.RemoteNav.IsChecked = true; Tile(page, "21").IsChecked = true;
            page.Model.Address = "192.168.56.10"; page.Model.Port = "9000";
            string expected = Loc.Current.T("Config.StartNotInstalled", "V21", "V20");
            page.StartServer.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal((expected, "20"), (page.ServiceProblem.Text, Assert.Single(page.Model.InstalledChoices).Key));
            page.Network.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); WpfContext.Drain();
            var guided = page.RunGuidedRemoteSetup("192.168.56.10", "9000"); WpfContext.Complete(guided);
            Assert.Equal((false, expected), (guided.Result.Ready, guided.Result.Message));
            Assert.False(File.Exists(Path.Combine(ConfigCore.StateDirectory, "http-v21.json")));
            WpfContext.ShowWindow(window); WpfContext.Drain();
            UnifiedDesktopTests.ClickControl(DesktopCapture.Descendants<Button>(page.InstalledChoices).Single()); WpfContext.Drain();
            Assert.Equal(("20", "192.168.56.10", "9000", ""), (page.SelectedReleaseKey, page.Model.Address, page.Model.Port, page.ServiceProblem.Text));
        }
        finally { window.Close(); }
    });

    // Back on this computer its installations count again; what was typed stays.
    [Fact]
    public void The_local_mode_corrects_the_release_and_keeps_the_endpoint() => wpf.Run(() =>
    {
        var window = Window("21", _ => new(null, "fixture"));
        try
        {
            var page = Scanned(window);
            page.RemoteNav.IsChecked = true; page.Model.Address = "192.168.99.10"; page.Model.Port = "9000";
            found.Add("17"); Rescan(page);
            Assert.Equal(("21", "http://192.168.99.10:9000/mcp", "", 9),
                (page.SelectedReleaseKey, page.ServiceEndpoint, page.Model.ReleaseNote, Enabled(page).Length));
            page.LocalNav.IsChecked = true;
            Assert.Equal(("17", "192.168.99.10", "9000"), (page.SelectedReleaseKey, page.Model.Address, page.Model.Port));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_release_in_use_is_corrected_when_it_is_free_again_and_the_note_follows_the_language() => wpf.RunWithLanguage(AppLanguage.English, () =>
    {
        var window = Window("21", _ => new(null, "fixture"));
        try
        {
            var page = Scanned(window);
            page.CanUpdate = () => false;
            found.Add("21.1"); Rescan(page);
            Assert.Equal(("21", ""), (page.SelectedReleaseKey, page.Model.ReleaseNote));
            page.CanUpdate = () => true;
            page.SetReleaseEnabled(true);
            Assert.Equal(("21.1", "Changed from V21 to V21.1 (not verified on a real machine): only V21.1 (not verified on a real machine) " +
                "is installed on this computer."), (page.SelectedReleaseKey, page.ReleaseNoteText.Text));
            Loc.Current.Language = AppLanguage.Chinese;
            Assert.Equal("已从 V21 改为 V21.1（未经真机验证）：本机只安装了 V21.1（未经真机验证）。", page.ReleaseNoteText.Text);
            Assert.Equal("21.1", page.SelectedReleaseKey);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(AppLanguage.English, AppTheme.Light, 1360)]
    [InlineData(AppLanguage.Chinese, AppTheme.Dark, 1360)]
    [InlineData(AppLanguage.Chinese, AppTheme.Light, 1024)]
    public void The_tiles_render(AppLanguage language, AppTheme theme, int width) => wpf.RunWithLanguage(language, () =>
    {
        var previous = ThemeManager.Current.Theme;
        ThemeManager.Current.Theme = theme;
        try
        {
            foreach (string[] installed in new[] { new[] { "21.1" }, ["17", "19"], [] })
            {
                found.Clear();
                var window = Window("21", installed);
                try
                {
                    var page = Scanned(window);
                    var waited = System.Diagnostics.Stopwatch.StartNew();
                    while (!page.Model.InstallReady && !page.Model.HasInstallProblem && waited.Elapsed < TestDeadlines.Hang) WpfContext.Drain();
                    var host = WorkbenchRenderTests.CreateHost(window, width, 900);
                    WorkbenchRenderTests.ApplyCurrentPalette(host);
                    host.UpdateLayout(); WpfContext.Drain(); host.UpdateLayout();
                    foreach (RadioButton tile in page.ReleaseTiles.Children)
                        foreach (var label in DesktopCapture.Descendants<TextBlock>(tile).Where(label => label.ActualWidth > 0))
                            Assert.True(label.TranslatePoint(new Point(label.ActualWidth, 0), tile).X <= tile.ActualWidth + 1, label.Text);
                    Capture("closed");
                    page.Model.EditingInstall = true;
                    host.UpdateLayout(); WpfContext.Drain(); host.UpdateLayout();
                    Capture("open");
                    void Capture(string state)
                    {
                        if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is not { Length: > 0 } output) return;
                        WorkbenchRenderTests.SaveRender(host, Path.Combine(Directory.CreateDirectory(output).FullName,
                            $"tiles-{(installed.Length == 0 ? "none" : string.Join("+", installed))}-{state}-{language}-{theme}-{width}.png"), width, 900);
                    }
                }
                finally { window.Close(); }
            }
        }
        finally { ThemeManager.Current.Theme = previous; }
    });

    private readonly HashSet<string> found = [];
    private readonly Dictionary<string, string> folders = [];

    private MainWindow Window(string selected, params string[] installed)
    {
        found.UnionWith(installed);
        return Window(selected, _ => new(null, "fixture"));
    }

    private MainWindow Window(string selected, Func<string, KeyValuePair<string?, string>> detect)
    {
        Bundle();
        var scan = new InstallationScan(key => found.Contains(key)
            ? new(folders.GetValueOrDefault(key) ?? Path.Combine(scratch, "found", key), "fixture") : detect(key));
        var preview = new ConfigurationPreview(selected, Path.Combine(scratch, "found", selected), "", true, false, true, "", "", scan);
        var window = new MainWindow(ProjectPageTestSupport.Model(connected: false, release: selected), false, FeaturePageFixtures.Approvals(false),
            preview: preview);
        window.ShowConfiguration(false, scratch);
        return window;
    }

    private void Bundle()
    {
        SetupWizardTests.Bundle(scratch);
        File.WriteAllText(Path.Combine(scratch, "manifest", "delivery.json"), "{\"release\":\"4.6.0\"}");
    }

    private static ConfigurationView Scanned(MainWindow window)
    {
        var page = window.Configuration!;
        WpfContext.Complete(page.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
        WpfContext.Drain();
        return page;
    }

    private static void Rescan(ConfigurationView page)
    {
        page.DetectTia.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, page.DetectTia));
        WpfContext.Complete(page.InstallationScanTask.WaitAsync(TestDeadlines.Hang));
        WpfContext.Drain();
    }

    // An installation folder as the setup program writes it; an assembly that cannot be read counts for the release its folder names.
    private string Install(string key)
    {
        var release = TiaVersionCatalog.Get(key);
        string install = Path.Combine(scratch, release.InstallFolder), api = Path.Combine(install, "PublicAPI", release.ApiFolder);
        if (release.MajorVersion >= 21) api = Path.Combine(api, "net48");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(api).FullName, release.ApiAssembly), "fixture");
        return install;
    }

    private static ViewModels.MainViewModel Model(MainWindow window) => (ViewModels.MainViewModel)window.DataContext;
    private static string Label(string key) => TiaVersionCatalog.Get(key).Label(Loc.Current.IsChinese);
    private static RadioButton Tile(ConfigurationView page, string key)
        => page.ReleaseTiles.Children.Cast<RadioButton>().Single(tile => ((TiaVersionDescriptor)tile.Content).Key == key);
    private static string[] Enabled(ConfigurationView page) => [.. page.ReleaseTiles.Children.Cast<RadioButton>().Where(tile => tile.IsEnabled)
        .Select(tile => ((TiaVersionDescriptor)tile.Content).Key)];

    public void Dispose()
    {
        (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget) = autoStart;
        if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
    }
}
