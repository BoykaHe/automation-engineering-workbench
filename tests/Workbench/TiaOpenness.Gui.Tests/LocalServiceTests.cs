using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Security;
using TiaMcp.Tests.Shared;
using TiaMcp.Versioning;
using TiaOpenness.Core;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// ADR 0061 D3 to D5: the service on this computer's own address, its port, starting it with the Workbench and who is connected. The page,
// the port check, the port owner and, where a test says so, the host process are real; every data folder is temporary.
[Collection(WpfCollection.Name)]
public sealed class LocalServiceTests(WpfContext wpf) : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "local service 中文 " + Guid.NewGuid().ToString("N"));
    private readonly List<Process> started = [];
    private readonly (bool, Settings.ServiceStartTarget?) autoStart = (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget);

    [Fact]
    public void The_port_check_binds_as_the_host_does_and_leaves_the_port_free()
    {
        using var busy = new TcpListener(IPAddress.Loopback, 0);
        busy.Start();
        int port = ((IPEndPoint)busy.LocalEndpoint).Port;
        Assert.Equal(SocketError.AddressAlreadyInUse, ConfigCore.TryListen("127.0.0.1", port));
        busy.Stop();
        Assert.Equal(SocketError.Success, ConfigCore.TryListen("127.0.0.1", port));
        // The probe gave the port back.
        Assert.Equal(SocketError.Success, ConfigCore.TryListen("127.0.0.1", port));
        // Listening on a network address can make Windows ask about the firewall, so the probe refuses it.
        Assert.Throws<ArgumentException>(() => ConfigCore.TryListen("192.168.56.10", port));
    }

    [Fact]
    public void This_computer_shows_the_service_controls_without_an_address_or_network_permission() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            page.ConfirmNetwork = _ => throw new InvalidOperationException("No network permission is asked for a loopback address.");
            page.RemoteNav.IsChecked = true;
            Assert.Equal((Visibility.Visible, Visibility.Visible), (page.AddressField.Visibility, page.Network.Visibility));
            // A network address never starts with the Workbench, so the switch does not belong there.
            Assert.Equal(Visibility.Collapsed, page.StartWithWorkbenchRow.Visibility);
            page.LocalNav.IsChecked = true;
            Assert.Equal(Visibility.Visible, page.StartWithWorkbenchRow.Visibility);
            Assert.Equal((Visibility.Visible, Visibility.Visible), (page.ServerPane.Visibility, page.StartServer.Visibility));
            Assert.Equal((Visibility.Collapsed, Visibility.Collapsed, true),
                (page.AddressField.Visibility, page.Network.Visibility, page.StartWithWorkbenchSwitch.IsEnabled));
            Assert.Equal("http://127.0.0.1:8765/mcp", page.ServiceEndpoint);
            Assert.Equal((Loc.Current["Config.HttpStopped"], "Config.Idle"), (page.TransportStatus.Text, page.ServiceStateKey));
            // The network mode with a typed loopback address asks for nothing either.
            page.RemoteNav.IsChecked = true; page.ServerAddress.Text = "127.0.0.1";
            Click(page.Network); WpfContext.Drain();
            Assert.Equal(Loc.Current["Env.LoopbackNoPermission"], window.ToastMessage.Text);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_busy_port_names_its_owner_and_stays_as_entered(bool withWorkbench) => wpf.Run(() =>
    {
        using var busy = new TcpListener(IPAddress.Loopback, 0);
        busy.Start();
        string port = ((IPEndPoint)busy.LocalEndpoint).Port.ToString();
        var window = Window();
        try
        {
            WpfContext.ShowWindow(window);
            var page = Page(window);
            page.Model.Port = port;
            if (withWorkbench) App.Settings.StartServiceTarget = new("21", "127.0.0.1", int.Parse(port));
            using var self = Process.GetCurrentProcess();
            string expected = Loc.Current.T("Config.PortBusy", port, self.ProcessName + " (PID " + self.Id + ")");
            if (withWorkbench)
            {
                WpfContext.Complete(page.StartWithWorkbench());
                expected = Loc.Current.T("Config.AutoStartFailed", expected);
            }
            else Click(page.StartServer);
            Assert.False(page.HasRunningServer);
            Assert.Equal((expected, Visibility.Visible), (page.ServiceProblem.Text, page.ChangePort.Visibility));
            Assert.Equal((expected, Loc.Current["Config.ChangePort"]), (window.ToastMessage.Text, window.ToastSecondAction.Content));
            Assert.Equal(port, page.ServerPort.Text);
            // Nothing was saved for a service that did not start.
            Assert.Equal(("127.0.0.1", "8765"), page.SavedService());
            window.Navigate("Environment");
            Click(window.ToastSecondAction); WpfContext.Drain();
            Assert.Equal("Mcp", window.CurrentPage);
            Assert.True(page.ServerPort.IsFocused);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_service_left_by_an_ended_Workbench_is_named_and_not_offered_another_port() => wpf.Run(() =>
    {
        using var busy = new TcpListener(IPAddress.Loopback, 0);
        busy.Start();
        int port = ((IPEndPoint)busy.LocalEndpoint).Port;
        var window = Window();
        try
        {
            var page = Page(window);
            page.Model.Port = port.ToString();
            page.DiscoverHosts = () => [new(Environment.ProcessId, 1, "21", "host.exe", scratch, "http", "http://127.0.0.1:" + port + "/", "4.6", true, false)];
            Click(page.StartServer);
            Assert.Equal((Loc.Current.T("Config.PortOwnService", port, Environment.ProcessId), Visibility.Collapsed),
                (page.ServiceProblem.Text, page.ChangePort.Visibility));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("off", false)]
    [InlineData("on", true)]
    [InlineData("network", false)]
    [InlineData("runs", false)]
    [InlineData("other-service", false)]
    [InlineData("stdio-only", true)]
    public void The_service_starts_with_the_Workbench_only_when_asked_and_only_once(string scenario, bool starts) => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            App.Settings.StartServiceTarget = new("21", scenario == "network" ? "192.168.56.10" : "127.0.0.1", 8765);
            App.Settings.StartServiceWithWorkbench = scenario != "off";
            var page = Page(window);
            int count = 0;
            string? running = scenario == "runs" ? "http://127.0.0.1:8765/" : null;
            page.RunningPrefix = () => running;
            page.StartServiceOverride = () => { count++; running = "http://127.0.0.1:8765/"; };
            page.DiscoverHosts = () => scenario switch
            {
                "other-service" => [new(4242, 1, "20", "host.exe", scratch, "http", "http://127.0.0.1:9000/", "4.6", true, false)],
                "stdio-only" => [new(4242, 1, "21", "host.exe", scratch, "stdio", null, "4.6", false, false)],
                _ => [],
            };
            WpfContext.Complete(window.StartServiceWithWorkbench());
            WpfContext.Complete(window.StartServiceWithWorkbench());
            Assert.Equal(starts ? 1 : 0, count);
            string reason = scenario switch
            {
                "other-service" => Loc.Current.T("Config.AutoStartAlreadyRuns", "http://127.0.0.1:9000/", 4242),
                "network" => Loc.Current.T("Config.AutoStartNetwork", "V21 · 192.168.56.10:8765"),
                _ => "",
            };
            // Whatever is not started says why, on the page and in a notice.
            Assert.Equal(reason, page.ServiceProblem.Text);
            if (reason.Length > 0) Assert.Equal(reason, window.ToastMessage.Text);
        }
        finally { window.Close(); }
    });

    // Two releases are installed and the Workbench opens on the newest one. The release the user switched on starts, also when that
    // release was last used on a network address, and without a start by hand.
    [Theory]
    [InlineData("installed")]
    [InlineData("gone")]
    [InlineData("no-service-files")]
    public void The_chosen_release_starts_and_no_other_one_takes_its_place(string scenario) => wpf.Run(() =>
    {
        var first = Window();
        try
        {
            App.Settings.StartServiceWithWorkbench = false; App.Settings.StartServiceTarget = null;
            var page = Page(first);
            string state = Directory.CreateDirectory(ConfigCore.StateDirectory).FullName;
            string twenty = Install("20");
            ConfigCore
                .AtomicJson(Path.Combine(state, "http-v20.json"), new ServerSettings {
                    ReleaseKey = "20", Address = "192.168.56.10", Port = 8765, TiaPath = twenty });
            page.SelectedReleaseKey = "20"; page.Model.IsRemote = false; page.Model.Port = "9020";
            page.StartWithWorkbenchSwitch.IsChecked = true; Click(page.StartWithWorkbenchSwitch);
            Assert.Equal(Loc.Current.T("Config.AutoStartTarget", "V20 · 127.0.0.1:9020"), page.AutoStartNote.Text);
        }
        finally { first.Close(); }
        Assert.Equal(new Settings.ServiceStartTarget("20", "127.0.0.1", 9020), Settings.UiSettings.Load().StartServiceTarget);
        var window = Window();
        try
        {
            var page = Page(window);
            Assert.Equal("21", page.SelectedReleaseKey);
            if (scenario == "gone") Directory.Delete(Path.Combine(scratch, "TIA 20"), true);
            if (scenario == "no-service-files") File.Delete(ConfigCore.Engine(scratch, "20"));
            page.DiscoverHosts = () => [];
            string? started = null;
            page.StartServiceOverride = () => started = page.SelectedReleaseKey + " " + page.ServiceEndpoint + " " + page.Model.TiaPath;
            WpfContext.Complete(window.StartServiceWithWorkbench());
            if (scenario == "installed")
            {
                Assert.Equal("20 http://127.0.0.1:9020/mcp " + Path.Combine(scratch, "TIA 20"), started);
                return;
            }
            Assert.Null(started);
            Assert.Equal("21", page.SelectedReleaseKey);
            Assert.Equal(Loc.Current.T("Config.AutoStartNotInstalled", "V20"), page.ServiceProblem.Text);
            Assert.Equal(page.ServiceProblem.Text, window.ToastMessage.Text);
        }
        finally { window.Close(); File.Delete(Settings.UiSettings.FilePath); File.Delete(Path.Combine(ConfigCore.StateDirectory, "http-v20.json")); }
    });

    // ADR 0060 D2: 4.5 could save a V21.1 folder for release 21, because V21.1 also ships the V21 compatibility API. It is not started.
    // The notice names V21.1 while that folder is there; once it is gone, nothing is installed.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_saved_V21_1_folder_does_not_start_release_21_with_the_Workbench(bool installed) => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            App.Settings.StartServiceTarget = new("21", "127.0.0.1", 8765);
            App.Settings.StartServiceWithWorkbench = true;
            var page = Page(window);
            string install = Path.Combine(scratch, "Portal V21.1");
            string api = Directory.CreateDirectory(Path.Combine(install, "PublicAPI", "V21", "net48")).FullName;
            File.WriteAllText(Path.Combine(api, "Siemens.Engineering.Base.dll"), "");
            Assert.NotNull(TiaMcp.Versioning.TiaVersionCatalog.Get("21").FindApiDirectory(install));
            ConfigCore.AtomicJson(Path.Combine(ConfigCore.StateDirectory, "http-v21.json"), new ServerSettings { ReleaseKey = "21",
                Address = "127.0.0.1", Port = 8765, TiaPath = install });
            if (!installed) Directory.Delete(install, true);
            page.DiscoverHosts = () => [];
            bool started = false;
            page.StartServiceOverride = () => started = true;
            WpfContext.Complete(window.StartServiceWithWorkbench());
            Assert.False(started);
            Assert.Equal(installed ? Loc.Current.T("Config.TiaOtherRelease", TiaVersionCatalog.Get("21.1").Label(Loc.Current.IsChinese), "V21")
                : Loc.Current.T("Config.AutoStartNotInstalled", "V21"), page.ServiceProblem.Text);
            Assert.Equal(page.ServiceProblem.Text, window.ToastMessage.Text);
        }
        finally { window.Close(); File.Delete(Path.Combine(ConfigCore.StateDirectory, "http-v21.json")); }
    });

    [Fact]
    public void A_network_address_saved_for_the_switch_is_explained_and_turned_off_in_the_local_mode() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            App.Settings.StartServiceTarget = new("21", "192.168.56.10", 8765);
            App.Settings.StartServiceWithWorkbench = true;
            var page = Page(window);
            page.RemoteNav.IsChecked = true;
            Assert.Equal(Visibility.Collapsed, page.StartWithWorkbenchRow.Visibility);
            page.LocalNav.IsChecked = true;
            Assert.Equal((Visibility.Visible, true, true), (page.StartWithWorkbenchRow.Visibility, page.StartWithWorkbenchSwitch.IsChecked,
                page.StartWithWorkbenchSwitch.IsEnabled));
            Assert.Equal(Loc.Current.T("Config.AutoStartNetwork", "V21 · 192.168.56.10:8765"), page.AutoStartNote.Text);
            page.StartWithWorkbenchSwitch.IsChecked = false; Click(page.StartWithWorkbenchSwitch);
            Assert.Equal((false, (bool?)false), (Settings.UiSettings.Load().StartServiceWithWorkbench, page.StartWithWorkbenchSwitch.IsChecked));
            Assert.True(page.StartWithWorkbenchSwitch.IsEnabled);
            // An unusable port is refused and the switch stays off.
            page.Model.Port = "none"; page.StartWithWorkbenchSwitch.IsChecked = true; Click(page.StartWithWorkbenchSwitch);
            Assert.Equal((false, false), (page.StartWithWorkbenchSwitch.IsChecked, App.Settings.StartServiceWithWorkbench));
        }
        finally { window.Close(); File.Delete(Settings.UiSettings.FilePath); }
    });

    // V21 is on a drive that is not there today. The real service starts with V20 on the same port, by itself and then by hand, and nothing that
    // was saved for V21 changes: tomorrow V21 starts again.
    // Another host can keep the Workbench from starting anything by itself; the start by hand writes as little then.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_release_that_stands_in_for_this_run_writes_nothing_until_the_user_chooses_it(bool anotherHost, bool folder) => wpf.Run(() =>
    {
        string state = ConfigCore.StateDirectory;
        int port = FreePort();
        var target = new Settings.ServiceStartTarget("21", "127.0.0.1", port);
        var window = Window();
        string? location = Environment.GetEnvironmentVariable("TiaPortalLocation");
        try
        {
            SetupWizardTests.Bundle(scratch);
            File.WriteAllText(Path.Combine(scratch, "manifest", "delivery.json"), "{\"release\":\"4.6.0\"}");
            UseRealHost("v20");
            Environment.SetEnvironmentVariable("TiaPortalLocation", Install("20"));
            ConfigCore.AtomicJson(Path.Combine(state, "http-v21.json"), new ServerSettings { ReleaseKey = "21", Version = 21, Address = "127.0.0.1",
                Port = port, TiaPath = Path.Combine(scratch, "absent drive", "Portal V21") });
            (App.Settings.StartServiceTarget, App.Settings.StartServiceWithWorkbench) = (target, true);
            Assert.Null(App.Settings.Save());
            string Saved() => string.Join("\n", Directory.GetFiles(state, "http-v*.json").Order().Select(file => Path.GetFileName(file) + File.ReadAllText(file)
                + File.GetLastWriteTimeUtc(file).Ticks)) + Settings.UiSettings.Load().StartServiceTarget;
            string before = Saved();
            window.EnsureConfiguration(true, scratch);
            var page = window.Configuration!;
            page.RunElevated = _ => throw new InvalidOperationException("This test must not elevate.");
            page.Model.IsRemote = false;
            page.DiscoverHosts = () => anotherHost ? [new(4242, 1, "20", "host.exe", scratch, "http", "http://127.0.0.1:9999/", null, true, false)] : [];
            WpfContext.Complete(page.StartWithWorkbench()); Track(page);
            Assert.Equal((!anotherHost, "20"), (page.HasRunningServer, page.SelectedReleaseKey));
            if (!anotherHost) Assert.Equal($"http://127.0.0.1:{port}/", page.RunningPrefix());
            Assert.Contains(Loc.Current.T("Config.AutoStartInstead", "V21", "V20"), page.Model.ReleaseNote);
            Assert.EndsWith(Loc.Current.T("Config.ReleaseThisRun", "V20"), page.Model.ReleaseNote);
            Assert.Equal(before, Saved());
            if (!anotherHost) Stop(page);
            int other = FreePort();
            page.Model.Port = other.ToString(); Click(page.StartServer); Track(page);
            Assert.Equal($"http://127.0.0.1:{other}/", page.RunningPrefix());
            Assert.Equal(before, Saved());
            Stop(page);
            // The click on V20, or the folder of V21, is the user's choice; from then on the service and the start with the Workbench are saved.
            string choice = folder ? "21" : "20";
            if (folder)
            {
                string portal = Path.Combine(scratch, "Portal V21");
                Directory.Move(Install("21"), portal);
                UseRealHost(); WpfContext.Complete(page.UseFolder(portal)); page.Model.Port = other.ToString();
            }
            else Click(Tile(page, "20"));
            Assert.DoesNotContain(Loc.Current.T("Config.ReleaseThisRun", "V" + choice), page.Model.ReleaseNote);
            Click(page.StartServer); Track(page);
            Assert.True(page.Model.ServiceProblem.Length == 0, page.Model.ServiceProblem);
            var saved = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(Path.Combine(state, "http-v" + choice + ".json")))!;
            Assert.Equal((other, page.Model.TiaPath, new Settings.ServiceStartTarget(choice, "127.0.0.1", other)), (saved.Port, saved.TiaPath,
                Settings.UiSettings.Load().StartServiceTarget));
            Stop(page);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TiaPortalLocation", location);
            window.Close(); File.Delete(Settings.UiSettings.FilePath);
        }
        static System.Windows.Controls.RadioButton Tile(ConfigurationView page, string key) => page.ReleaseTiles.Children
            .Cast<System.Windows.Controls.RadioButton>().Single(tile => ((TiaVersionDescriptor)tile.Content).Key == key);
        // The end of the process is what a stop leaves; its question is not answered here.
        void Stop(ConfigurationView page)
        {
            started[^1].Kill();
            var waited = Stopwatch.StartNew();
            while (page.HasRunningServer && waited.Elapsed < TestDeadlines.Hang) WpfContext.Drain();
            WpfContext.Drain();
            Assert.False(page.HasRunningServer);
        }
    });

    [Fact]
    public void A_missing_service_file_stops_a_start_by_hand_with_its_reason() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            string engine = ConfigCore.Engine(scratch, "21");
            File.Delete(engine);
            Click(page.StartServer);
            Assert.False(page.HasRunningServer);
            Assert.Contains(engine, page.ServiceProblem.Text);
            Assert.Equal((page.ServiceProblem.Text, Visibility.Collapsed), (window.ToastMessage.Text, page.ChangePort.Visibility));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_busy_loopback_port_in_the_environment_banner_opens_the_local_mode() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var environment = new FeaturePageFixtures.Environment();
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), environment);
            WpfContext.ShowWindow(window);
            var page = Page(window);
            page.RemoteNav.IsChecked = true;
            environment.Replace([new(LocalizedText.Key("Shell.Environment"), [EnvironmentCheckCatalogue.Row(new("port", EnvironmentFindingStatus.Fail,
                "PortUsed", "http://127.0.0.1:8765/\nhttp-v21.json\n127.0.0.1:8765 PID=17 nginx"))])]);
            WpfContext.Drain();
            Assert.Contains("8765", window.ToastTitle.Text);
            Click(window.ToastAction); WpfContext.Drain();
            Assert.Equal(("Mcp", true, true), (window.CurrentPage, page.LocalNav.IsChecked, page.ServerPort.IsFocused));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_failed_start_with_the_Workbench_gives_one_notice_and_keeps_its_reason_in_both_languages() => wpf.RunWithLanguage(AppLanguage.English, () =>
    {
        var window = Window();
        try
        {
            App.Settings.StartServiceTarget = new("21", "127.0.0.1", 8765);
            App.Settings.StartServiceWithWorkbench = true;
            var page = Page(window);
            page.DiscoverHosts = () => [];
            page.StartServiceOverride = () => throw new IOException("fixture refusal");
            WpfContext.Complete(window.StartServiceWithWorkbench());
            Assert.Equal("The service did not start with the Workbench: fixture refusal", page.ServiceProblem.Text);
            Assert.Equal(page.ServiceProblem.Text, window.ToastMessage.Text);
            Assert.Equal((false, Visibility.Collapsed), (page.HasRunningServer, page.ChangePort.Visibility));
            Assert.Single(window.ToastStack.Children.Cast<UIElement>(), card => card.Visibility == Visibility.Visible);
            Loc.Current.Language = AppLanguage.Chinese;
            Assert.Equal("服务未能随工作台启动：fixture refusal", page.ServiceProblem.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_new_process_gets_time_to_answer_and_a_silent_one_names_the_button_that_helps() => wpf.RunWithLanguage(AppLanguage.English, () =>
    {
        var now = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        var model = new ServiceConnectionsViewModel { Now = () => now };
        model.Start();
        now += ServiceConnectionsViewModel.StartGrace - TimeSpan.FromSeconds(1);
        model.Show(false, "refused", []);
        Assert.Equal((FeatureTone.Accent, Loc.Current["Config.ServiceStarting"]), (model.Stages[0].Tone, model.NextStep));
        now += TimeSpan.FromSeconds(2);
        model.Show(false, "refused", []);
        Assert.Equal((FeatureTone.Warning, "refused"), (model.Stages[0].Tone, model.Stages[0].Evidence));
        Assert.Contains("“" + Loc.Current["Config.StopHttp"] + "”", model.NextStep);
        Assert.Contains("“停止 HTTP 服务”", Strings.Chinese["Config.ServiceSilent"]);
        // One that answered before has finished starting.
        model.Start(); model.Show(true, "", []); model.Show(false, "refused", []);
        Assert.Equal(FeatureTone.Warning, model.Stages[0].Tone);
    });

    // The metadata the host uses, not a list of names: only a READ answered by TIA Portal shows that the AI reached it.
    [Theory]
    [InlineData("GetProjectInfo", true)]
    [InlineData("ListPlcBlocks", true)]
    [InlineData("ListDevices", true)]
    [InlineData("FindTools", false)]
    [InlineData("GetToolUsage", false)]
    [InlineData("GetOpennessGuidance", false)]
    [InlineData("SearchOfflineHelp", false)]
    [InlineData("GetV21EcosystemCatalog", false)]
    [InlineData("ListStandardPackages", false)]
    [InlineData("GetGenerationRun", false)]
    [InlineData("GetPortalConnectionReadiness", false)]
    [InlineData("GetEnvironmentDiagnostics", false)]
    [InlineData("ImportPlcBlock", false)]
    [InlineData("NoSuchTool", false)]
    public void Only_a_read_from_TIA_Portal_confirms_the_last_stage(string tool, bool confirms)
        => Assert.Equal(confirms, ServiceConnectionReader.ReadsTia(tool));

    [Fact]
    public void A_saved_local_service_opens_in_the_local_mode_and_an_environment_notice_stays_there() => wpf.Run(() =>
    {
        SetupWizardTests.Bundle(scratch);
        File.WriteAllText(Path.Combine(scratch, "manifest", "delivery.json"), "{\"release\":\"4.5.0\"}");
        string state = Directory.CreateDirectory(Path.Combine(scratch, "config")).FullName;
        void Save(string key, string address) => ConfigCore.AtomicJson(Path.Combine(state, "http-v" + key + ".json"),
            new ServerSettings { ReleaseKey = key, Address = address, Port = 9876, TiaPath = scratch });
        Save("21", "127.0.0.1"); Save("20", "192.168.56.10");
        var model = ProjectPageTestSupport.Model(connected: false, release: "21");
        var owner = new MainWindow(model, false);
        try
        {
            model.SelectedReleaseKey = "21";
            using var view = new ConfigurationView(owner, scratch, loadExisting: true, preview: null, serverStateDirectory: state);
            Assert.Equal((false, "http://127.0.0.1:9876/mcp"), (view.Model.IsRemote, view.ServiceEndpoint));
            Assert.True(view.LocalNav.IsChecked);
            view.SelectedReleaseKey = "20";
            // Another release keeps the mode the user is in; its own address waits in the other mode.
            Assert.Equal((false, "http://127.0.0.1:9876/mcp"), (view.Model.IsRemote, view.ServiceEndpoint));
            view.RemoteNav.IsChecked = true;
            Assert.Equal("http://192.168.56.10:9876/mcp", view.ServiceEndpoint);
            view.SelectedReleaseKey = "21"; view.SelectedReleaseKey = "20";
            Assert.True(view.Model.IsRemote);
            WpfContext.Complete(view.ReviewNetworkIssue(false, new Uri("http://127.0.0.1:9876/")));
            Assert.False(view.Model.IsRemote);
            WpfContext.Complete(view.ReviewNetworkIssue(false, new Uri("http://192.168.56.10:9876/")));
            Assert.True(view.Model.IsRemote);
            WpfContext.Complete(view.InstallationScanTask);
        }
        finally { owner.Close(); }
    });

    // The registrations of three hosts: the service of this window, an older process with the same id, and another program's host.
    [Fact]
    public void Only_the_process_with_the_same_id_and_start_time_has_connections()
    {
        string data = Path.Combine(scratch, "data"), hosts = Directory.CreateDirectory(Path.Combine(data, "run", "hosts")).FullName;
        using var self = Process.GetCurrentProcess();
        long ticks = self.StartTime.ToUniversalTime().Ticks;
        void Register(int pid, long start, string session) => File.WriteAllText(Path.Combine(hosts, pid + "-" + start + ".json"), new JsonObject {
            ["version"] = 1, ["pid"] = pid, ["startTicks"] = start, ["userSid"] = LocalPipeSecurity.CurrentSid, ["imagePath"] = Environment.ProcessPath,
            ["sessions"] = new JsonArray(new JsonObject { ["sessionKey"] = session, ["owner"] = "mcp",
                ["participants"] = new JsonObject { ["mcpClient"] = session } }) }.ToJsonString());
        Register(self.Id, ticks, "mine"); Register(self.Id, ticks - 1, "earlier");
        var service = new HostLifecycleService(data, "4.6.0");
        using var reader = new ServiceConnectionReader { Sessions = host => service.SessionSnapshots(host), JournalDirectory = scratch };
        Assert.Equal("mine", Assert.Single(reader.Read((self.Id, ticks))).Client);
        Assert.Empty(reader.Read((self.Id, ticks + 1)));
        Assert.Empty(reader.Read((self.Id + 1, ticks)));
    }

    // The journal reader takes a bounded part of a file per poll, oldest first; the newest call must still be found.
    [Fact]
    public void The_newest_read_is_found_in_a_journal_larger_than_one_poll()
    {
        string journal = Directory.CreateDirectory(Path.Combine(scratch, "large")).FullName, padding = new('x', 4000);
        var now = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        File.WriteAllLines(Path.Combine(journal, "calls-1.jsonl"), Enumerable.Range(0, 1500)
            .Select(i => SetupWizardTests.Call(i, "ExportPlcBlocks", "other", now, padding)).Append(SetupWizardTests.Call(1500, "GetProjectInfo", "a", now)));
        Assert.True(new FileInfo(Path.Combine(journal, "calls-1.jsonl")).Length > 4 * 1024 * 1024);
        using var reader = new ServiceConnectionReader { JournalDirectory = journal, Sessions = _ => [new JsonObject { ["sessionKey"] = "a", ["owner"] = "mcp",
            ["participants"] = new JsonObject { ["mcpClient"] = "client", ["mcpSessionHash"] = ActorScope.SessionHash("a") } }] };
        Assert.Equal("GetProjectInfo", Assert.Single(reader.Read((1, 1))).FirstRead!.Tool);
    }

    // Who reaches the address and whether changes are asked for: the text follows the approval switch at once, on the page and in the guide.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_exposure_text_follows_the_approval_setting(bool network) => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            var wizard = window.Features.CheckPage.Wizard;
            string prompt = "";
            page.ConfirmNetwork = message => { prompt = message; return false; };
            if (network)
            {
                page.RemoteNav.IsChecked = true; page.Model.Address = "192.168.56.10";
                page.RunningPrefix = () => "http://192.168.56.10:8765/";
            }
            foreach (bool approval in new[] { true, false, true })
            {
                window.Approvals.Enabled = approval; WpfContext.Drain();
                Assert.Equal(Loc.Current[(network ? "Config.RemoteExposure" : "Config.LocalExposure") + (approval ? "" : "Open")], page.Exposure.Text);
                Assert.Equal(Loc.Current[approval ? "Config.LocalExposure" : "Config.LocalExposureOpen"], wizard.LocalExposure);
                Assert.Equal(!approval, wizard.NetworkExposure.Contains(Loc.Current["Config.RemoteExposureOpen"], StringComparison.Ordinal));
                if (!network) continue;
                Click(page.Network); WpfContext.Drain();
                Assert.Equal(!approval, prompt.Contains(Loc.Current["Config.RemoteExposureOpen"], StringComparison.Ordinal));
            }
            foreach (string key in new[] { "Config.LocalExposureOpen", "Config.RemoteExposureOpen" })
            {
                Assert.Contains("without asking", Strings.English[key]);
                Assert.Contains("不会询问", Strings.Chinese[key]);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Another_mode_address_or_port_clears_the_last_test_and_the_copy_state() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            string copied = "";
            page.CopyText = text => copied = text;
            page.ProbeService = (_, _) => "answered";
            Action[] changes = [() => page.LocalNav.IsChecked = true, () => page.Model.Address = "192.168.56.11", () => page.Model.Port = "9001"];
            foreach (var change in changes)
            {
                WpfContext.Complete(page.ProbeRemoteEndpoint("192.168.56.10", "9000"));
                Assert.Equal((Loc.Current["Config.ProbeOk"], true), (page.HealthResult.Text, page.CopyEndpoint.IsEnabled));
                Click(page.CopyEndpoint);
                Assert.Equal(("http://192.168.56.10:9000/mcp", Visibility.Visible), (copied, page.AddressCopied.Visibility));
                change();
                Assert.Equal((Loc.Current["Config.NoProbe"], false, Visibility.Collapsed),
                    (page.HealthResult.Text, page.CopyEndpoint.IsEnabled, page.AddressCopied.Visibility));
            }
            Assert.Equal(Loc.Current["Config.CopyAddress"], page.CopyEndpoint.Content);
            Assert.True(page.CopyEndpoint.Focusable && page.CopyEndpoint.IsTabStop);
            // An example without an address is nothing to copy.
            page.RemoteNav.IsChecked = true; page.Model.Address = "";
            Assert.False(page.CopyExample.IsEnabled);
            page.Model.Address = "192.168.56.10";
            Assert.True(page.CopyExample.IsEnabled);
        }
        finally { window.Close(); File.Delete(Path.Combine(ConfigCore.StateDirectory, "client.json")); }
    });

    [Fact]
    public void An_address_that_answered_counts_even_when_it_cannot_be_saved() => wpf.Run(() =>
    {
        var window = Window();
        string blocked = Path.Combine(ConfigCore.StateDirectory, "client.json");
        try
        {
            var page = Page(window);
            page.ProbeService = (_, _) => "answered";
            Directory.CreateDirectory(blocked);
            var result = page.ProbeRemoteEndpoint("192.168.56.10", "9000");
            WpfContext.Complete(result); WpfContext.Drain();
            Assert.Equal((true, "answered"), (result.Result.Ready, result.Result.Message));
            Assert.Equal((Loc.Current["Config.ProbeOk"], true), (page.HealthResult.Text, page.CopyEndpoint.IsEnabled));
            Assert.Contains(Loc.Current.T("Config.AddressNotSaved", "").Trim(), page.ActivityLogText);
        }
        finally { window.Close(); if (Directory.Exists(blocked)) Directory.Delete(blocked); }
    });

    // The permission step by hand: the address is kept once the user agreed, also when the elevated part fails.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_network_permission_keeps_the_address_the_user_agreed_to(bool agreed) => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            page.RemoteNav.IsChecked = true; page.Model.Address = "192.168.56.10"; page.Model.Port = "9000";
            page.ConfirmNetwork = _ => agreed;
            page.RunElevated = _ => Task.FromResult(1);
            Click(page.Network); WpfContext.Drain();
            var saved = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(Path.Combine(ConfigCore.StateDirectory, "http-v21.json")))!;
            Assert.Equal(agreed ? ("192.168.56.10", 9000, "21") : ("127.0.0.1", 8765, "21"), (saved.Address, saved.Port, saved.EffectiveReleaseKey));
            Assert.Equal(("192.168.56.10", "9000"), (page.Model.Address, page.Model.Port));
        }
        finally { window.Close(); foreach (string file in Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*")) File.Delete(file); }
    });

    // Every way out of the guided setup. Until the new service runs, the settings of the service that may still run come back unchanged.
    [Theory]
    [InlineData("port")]
    [InlineData("stop-refused")]
    [InlineData("stop-busy")]
    [InlineData("cancelled")]
    [InlineData("declined")]
    [InlineData("helper-failed")]
    [InlineData("helper-missing")]
    [InlineData("start-failed")]
    [InlineData("silent")]
    [InlineData("ready")]
    [InlineData("local-start-failed")]
    public void A_guided_setup_that_starts_nothing_keeps_the_previous_service_settings(string exit) => wpf.Run(() =>
    {
        foreach (bool saved in new[] { true, false })
        {
            var window = Window();
            try
            {
                var page = Page(window);
                foreach (string old in Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*")) File.Delete(old);
                string file = Path.Combine(ConfigCore.StateDirectory, "http-v21.json");
                var time = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
                // Formatted by hand, so a rewritten file is noticed.
                string previous = ConfigCore.Json().Serialize(new ServerSettings { ReleaseKey = "21", Version = 21, Address = "192.168.56.11", Port = 9100,
                    TiaPath = page.Model.TiaPath }) + "\n";
                if (saved) { File.WriteAllText(file, previous); File.SetLastWriteTimeUtc(file, time); }
                string? running = exit.StartsWith("stop-") ? "http://192.168.56.11:9100/" : null;
                page.RunningPrefix = () => running;
                page.ReadPortOwners = port => exit == "port" ? [new PortOwner("0.0.0.0:" + port, 4321, "nginx", null)] : [];
                page.StopServiceOverride = () => exit == "stop-busy" ? throw new InvalidOperationException(Loc.Current["Hosts.Busy"]) : Task.CompletedTask;
                page.ConfirmNetwork = _ => exit != "cancelled";
                page.RunElevated = _ => exit switch
                {
                    "declined" => throw new System.ComponentModel.Win32Exception(1223),
                    "helper-missing" => throw new System.ComponentModel.Win32Exception(2),
                    _ => Task.FromResult(exit == "helper-failed" ? 1 : 0),
                };
                string address = exit == "local-start-failed" ? "127.0.0.1" : "192.168.56.10";
                page.StartServiceOverride = () =>
                {
                    if (exit.EndsWith("start-failed")) throw new InvalidOperationException("fixture refusal");
                    running = "http://" + address + ":9200/";
                };
                page.ProbeAttempts = 1; page.ProbeDelay = TimeSpan.Zero;
                page.ProbeService = (_, _) => exit == "silent" ? throw new WebException("timeout") : "ready";
                var result = page.RunGuidedRemoteSetup(address, "9200");
                WpfContext.Complete(result);
                Assert.Equal(exit == "ready", result.Result.Ready);
                (string, int)? now = File.Exists(file) && ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(file)) is { } kept
                    ? (kept.Address, kept.Port) : null;
                if (exit is "silent" or "ready") Assert.Equal((address, 9200), now);
                else if (saved) Assert.Equal((previous, time), (File.ReadAllText(file), File.GetLastWriteTimeUtc(file)));
                // Without a previous service the address stays for the next attempt, unless the user refused it or it is the local one.
                else Assert.Equal(exit is "cancelled" or "stop-refused" or "local-start-failed" ? null : (address, 9200), now);
            }
            finally { window.Close(); foreach (string old in Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*")) File.Delete(old); }
        }
    });

    // The permission by hand while this window still serves another address: a restart of that service needs its own settings.
    [Fact]
    public void The_network_permission_leaves_the_settings_of_a_running_service_alone() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            string file = Path.Combine(ConfigCore.StateDirectory, "http-v21.json"), before = File.ReadAllText(file);
            page.RunningPrefix = () => "http://127.0.0.1:8765/";
            page.RemoteNav.IsChecked = true; page.Model.Address = "192.168.56.10";
            bool elevated = false;
            page.ConfirmNetwork = _ => true;
            page.RunElevated = _ => { elevated = true; return Task.FromResult(0); };
            Click(page.Network); WpfContext.Drain();
            Assert.Equal((true, before), (elevated, File.ReadAllText(file)));
        }
        finally { window.Close(); foreach (string file in Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*")) File.Delete(file); }
    });

    [Fact]
    public void Stopping_the_service_clears_the_last_test_and_disables_the_copy_button() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            WpfContext.Complete(page.InstallationScanTask);
            page.CopyText = _ => { };
            page.ProbeService = (_, _) => "answered";
            WpfContext.Complete(page.ProbeRemoteEndpoint("192.168.56.10", "9000"));
            Click(page.CopyEndpoint);
            Assert.Equal((true, Visibility.Visible), (page.CopyEndpoint.IsEnabled, page.AddressCopied.Visibility));
            page.ServiceStatus(false);
            Assert.Equal((false, Visibility.Collapsed, Loc.Current["Config.NoProbe"]),
                (page.CopyEndpoint.IsEnabled, page.AddressCopied.Visibility, page.HealthResult.Text));
        }
        finally { window.Close(); File.Delete(Path.Combine(ConfigCore.StateDirectory, "client.json")); }
    });

    // Two Workbench windows share the approval setting. The other one notices a change when the user comes back to it.
    [Fact]
    public async Task An_approval_change_in_another_window_is_taken_over_once()
    {
        string path = Path.Combine(Directory.CreateDirectory(scratch).FullName, "approval.settings");
        using var here = new ApprovalService(path, "tia-gui-here-" + Guid.NewGuid().ToString("N"));
        using var there = new ApprovalService(path, "tia-gui-there-" + Guid.NewGuid().ToString("N"));
        var raised = new List<string?>();
        here.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        await here.ReloadSettingsAsync();
        Assert.Empty(raised);
        there.Enabled = false; there.TimeoutSeconds = 300;
        Assert.True(here.Enabled);
        await here.ReloadSettingsAsync();
        Assert.Equal((false, 300), (here.Enabled, here.TimeoutSeconds));
        Assert.Single(raised, nameof(here.Enabled));
        // A later save here no longer writes the old values back.
        here.TimeoutSeconds = 200; await there.ReloadSettingsAsync();
        Assert.Equal((false, 200), (there.Enabled, there.TimeoutSeconds));
        wpf.Run(() =>
        {
            var window = new MainWindow(ProjectPageTestSupport.Model(connected: false, release: "21"), false, here);
            try
            {
                WpfContext.ShowWindow(window);
                var page = Page(window);
                Assert.Equal(Loc.Current["Config.LocalExposureOpen"], page.Exposure.Text);
                there.Enabled = true;
                typeof(Window).GetMethod("OnActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(window, [EventArgs.Empty]);
                var waited = Stopwatch.StartNew();
                while (!here.Enabled && waited.Elapsed < TestDeadlines.Hang) WpfContext.Drain();
                WpfContext.Drain();
                Assert.Equal(Loc.Current["Config.LocalExposure"], page.Exposure.Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void A_network_service_started_by_hand_leaves_the_local_start_with_the_Workbench_alone() => wpf.Run(() =>
    {
        var window = Window();
        try
        {
            var page = Page(window);
            var target = new Settings.ServiceStartTarget("21", "127.0.0.1", 8765);
            (App.Settings.StartServiceTarget, App.Settings.StartServiceWithWorkbench) = (target, true);
            page.FollowAutoStart(new ServerSettings { ReleaseKey = "20", Address = "192.168.56.10", Port = 9000 });
            Assert.Equal((true, target), (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget));
            page.FollowAutoStart(new ServerSettings { ReleaseKey = "20", Address = "127.0.0.1", Port = 9000 });
            Assert.Equal(new Settings.ServiceStartTarget("20", "127.0.0.1", 9000), App.Settings.StartServiceTarget);
        }
        finally { window.Close(); File.Delete(Settings.UiSettings.FilePath); }
    });

    [Fact]
    public void Every_next_step_has_its_own_text_and_a_full_journal_says_a_read_may_be_missing() => wpf.RunWithLanguage(AppLanguage.English, () =>
    {
        foreach (var language in new[] { AppLanguage.English, AppLanguage.Chinese })
        {
            Loc.Current.Language = language;
            var now = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
            var model = new ServiceConnectionsViewModel { Now = () => now };
            var texts = new List<string>();
            var read = Read(now);
            void Show(bool answers, bool incomplete, params ServiceConnection[] connections)
            { model.Show(answers, "", connections, incomplete); texts.Add(model.NextStep); }
            model.Start(); texts.Add(model.NextStep);
            now += TimeSpan.FromMinutes(1);
            Show(false, false); Show(true, true);
            Assert.False(model.ReadMayBeMissing);
            Show(true, true, new ServiceConnection("a", "", now, null, null, null));
            Assert.True(model.ReadMayBeMissing);
            Show(true, false, new ServiceConnection("a", "", now, now, null, null));
            Assert.False(model.ReadMayBeMissing);
            Show(true, false, new ServiceConnection("a", "", now, now, null, read));
            Assert.Equal(6, texts.Where(text => text.Length > 0).Distinct().Count());
            model.Show(true, "", [new ServiceConnection("a", "", now, now, read, null)], incomplete: true);
            Assert.Equal((true, false, ""), (model.Complete, model.ReadMayBeMissing, model.NextStep));
        }
    });

    // The reader keeps the newest calls only; a read before them may be gone.
    [Fact]
    public void A_journal_with_more_calls_than_the_reader_keeps_is_reported_as_incomplete()
    {
        string journal = Directory.CreateDirectory(Path.Combine(scratch, "full")).FullName;
        var now = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
        JsonObject session = new() { ["sessionKey"] = "a", ["owner"] = "mcp",
            ["participants"] = new JsonObject { ["mcpClient"] = "client", ["mcpSessionHash"] = ActorScope.SessionHash("a") } };
        File.WriteAllText(Path.Combine(journal, "calls-1.jsonl"), SetupWizardTests.Call(1, "GetProjectInfo", "a", now) + "\n");
        using (var few = new ServiceConnectionReader { JournalDirectory = journal, Sessions = _ => [session] })
        { Assert.NotNull(Assert.Single(few.Read((1, 1))).FirstRead); Assert.False(few.Incomplete); }
        File.AppendAllLines(Path.Combine(journal, "calls-1.jsonl"), Enumerable.Range(2, CallJournalReader.MaximumCalls)
            .Select(i => SetupWizardTests.Call(i, "ExportPlcBlocks", "other", now.AddSeconds(i))));
        using var reader = new ServiceConnectionReader { JournalDirectory = journal, Sessions = _ => [session] };
        Assert.Null(Assert.Single(reader.Read((1, 1))).FirstRead);
        Assert.True(reader.Incomplete);
    }

    // The repair texts name buttons and modes that exist.
    [Fact]
    public void The_url_and_firewall_texts_name_the_real_controls()
    {
        foreach (var strings in new[] { Strings.English, Strings.Chinese })
        {
            Assert.Contains(strings["Config.Firewall"], strings["Env.FixUrl"]);
            Assert.Contains(strings["Config.RemoteTile"], strings["Env.FixUrl"]);
            Assert.Contains(strings["Config.Firewall"], strings["Env.FixFirewall"]);
        }
        Assert.Contains("in Chinese", Strings.English["Config.ConnectGuide"]);
    }

    // The whole path with real host processes: start, a real client's session, tool list and READ, a stdio host beside it, restart from the
    // host list, and closing the window.
    [Fact]
    public async Task A_real_local_service_shows_its_own_connections_survives_a_restart_and_stops_with_the_window()
    {
        await using var stdio = await StartStdioHost();
        MainWindow window = null!; ConfigurationView page = null!;
        int backups = 0;
        string port = FreePort().ToString();
        var endpoint = new Uri("http://127.0.0.1:" + port + "/mcp");
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TestDeadlines.Hang };
        wpf.Run(() =>
        {
            window = Window();
            WpfContext.ShowWindow(window);
            page = Page(window);
            page.ConfirmNetwork = _ => throw new InvalidOperationException("A local service asks for no network permission.");
            UseRealHost();
            page.Model.Port = port;
            backups = Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*").Length;
            Click(page.StartServer);
            Track(page);
        });
        try
        {
            await Until(() => page.Model.Connections.Answers);
            wpf.Run(() =>
            {
                Assert.Equal((true, "", Loc.Current["Config.ConnectClient"]),
                    (page.HasRunningServer, page.ServiceProblem.Text, page.ConnectionsPanel.ConnectionNextStep.Text));
                // The address shown and copied is the one that answers, whatever is entered for the next start.
                page.RemoteNav.IsChecked = true; page.Model.Address = "192.168.56.10";
                Assert.Equal((endpoint.ToString(), endpoint.ToString()), (page.LinkEndpoint.Text, page.ServiceEndpoint));
                Assert.True(page.CopyEndpoint.IsEnabled);
                Assert.Equal(Loc.Current["Config.LocalExposure"], page.Exposure.Text);
                string copied = ""; page.CopyText = text => copied = text;
                Click(page.CopyEndpoint);
                Assert.Equal((endpoint.ToString(), Visibility.Visible), (copied, page.AddressCopied.Visibility));
                page.LocalNav.IsChecked = true;
                // The stdio host on this computer has a session; it is not a connection to this service.
                Assert.Empty(page.Model.Connections.Rows);
            });
            Assert.Contains(new HostLifecycleService(DataLocations.Current.WorkbenchDataDirectory, "4.6.0").SessionSnapshots(),
                s => (string?)s["participants"]?["mcpClient"] == "stdio client");

            string session = await Initialize(http, endpoint, "fixture client");
            await Until(() => page.Model.Connections.Rows.Count == 1);
            wpf.Run(() => Assert.Equal(new[] { true, true, false, false }, Confirmed(page)));
            // Closing the window while a client is connected says that the service stops and the client loses its connection.
            string question = "";
            wpf.Run(() =>
            {
                Assert.Equal(Loc.Current.T("Config.StatusConnected", "fixture client"), page.ConnectionStatus.StatusLine.Text);
                Answer(window, MessageBoxResult.Cancel, text => question = text);
                window.Close();
            });
            Assert.Contains(wpf.Run(() => Loc.Current["Config.StopServicePrompt"]), question);
            wpf.Run(() => Assert.Equal((true, true), (window.IsVisible, page.HasRunningServer)));
            await Post(http, endpoint, session, new() { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list" });
            // A refused call is no evidence of a working read.
            await Post(http, endpoint, session, Call(3, new() { ["unknown"] = 1 }));
            await Until(() => Confirmed(page)[2]);
            wpf.Run(() => Assert.False(page.Model.Connections.Complete));
            await Post(http, endpoint, session, Call(4, new() { ["query"] = "project" }));
            // Searching the tools answers without TIA Portal.
            await Task.Delay(500); await wpf.Run(() => page.RefreshConnectionsAsync());
            wpf.Run(() => Assert.Equal(new[] { true, true, true, false }, Confirmed(page)));
            // The lite profile reaches most tools through CallTool. The host records the tool that ran, not CallTool; without TIA Portal it fails.
            await Post(http, endpoint, session, new() { ["jsonrpc"] = "2.0", ["id"] = 6, ["method"] = "tools/call", ["params"] = new JsonObject {
                ["name"] = "CallTool", ["arguments"] = new JsonObject { ["name"] = "GetProjectInfo", ["arguments"] = new JsonObject() } } });
            await Until(() => page.Model.Connections.Stages[3].Tone == FeatureTone.Warning);
            wpf.Run(() => Assert.Contains("GetProjectInfo", page.Model.Connections.Stages[3].Evidence));
            // No TIA Portal here: the row the host would write for a read that TIA Portal answered.
            WriteRead(Directory.CreateDirectory(DataLocations.Current.DiagnosticsDirectory).FullName, DateTimeOffset.UtcNow, ActorScope.SessionHash(session));
            await Until(() => page.Model.Connections.Complete);
            wpf.Run(() =>
            {
                Assert.Equal(Loc.Current["Config.StatusRead"], page.ConnectionStatus.StatusLine.Text);
                var row = Assert.Single(page.Model.Connections.Rows);
                Assert.Equal("fixture client", row.Client);
                Assert.Contains("GetProjectInfo", row.Times);
                Assert.Contains(Loc.Current["Config.UnverifiedName"], row.AccessibleName);
                Assert.Equal("", page.Model.Connections.NextStep);
            });

            // Restart from the host list, with its existing confirmation: the new process is this window's service again.
            int first = 0;
            Task restart = Task.CompletedTask;
            wpf.Run(() =>
            {
                var host = Assert.Single(page.DiscoverHosts(), h => h.Pid == page.RunningService()!.Value.Pid);
                first = host.Pid;
                Answer(window, MessageBoxResult.OK);
                restart = page.ChangeHost(host, restart: true);
            });
            await restart.WaitAsync(TestDeadlines.Hang);
            wpf.Run(() =>
            {
                Track(page);
                Assert.NotEqual(first, page.RunningService()!.Value.Pid);
                Assert.Equal((true, Visibility.Visible, true), (page.HasRunningServer, page.StopServer.Visibility, page.StopServer.IsEnabled));
                Assert.Equal("", page.ServiceProblem.Text);
            });
            await Until(() => page.Model.Connections.Answers);
            wpf.Run(() => Assert.Empty(page.Model.Connections.Rows));
            // The old session is gone, so the client has to connect again, as the page says.
            Assert.Equal(HttpStatusCode.NotFound, (await Send(http, endpoint, session, new() { ["jsonrpc"] = "2.0", ["id"] = 5, ["method"] = "tools/list" }))
                .StatusCode);

            // Closing the window asks first. Cancel keeps the service; OK stops it and closes the window.
            int pid = 0;
            wpf.Run(() =>
            {
                pid = page.RunningService()!.Value.Pid;
                Answer(window, MessageBoxResult.Cancel);
                window.Close();
            });
            wpf.Run(() => Assert.Equal((true, true), (window.IsVisible, page.HasRunningServer)));
            wpf.Run(() => { Answer(window, MessageBoxResult.OK); window.Close(); });
            await Until(() => !window.IsVisible, refresh: false);
            Assert.DoesNotContain(new HostLifecycleService(DataLocations.Current.WorkbenchDataDirectory, "4.6.0").Discover(), host => host.Pid == pid);
            // The service settings were saved once, with no backup copy from the second start.
            Assert.InRange(Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*").Length, 1, backups + 1);
        }
        finally
        {
            foreach (string file in Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*")) File.Delete(file);
            File.Delete(Path.Combine(DataLocations.Current.DiagnosticsDirectory, "calls-fixture.jsonl"));
        }

        async Task Until(Func<bool> ready, bool refresh = true)
        {
            var waited = Stopwatch.StartNew();
            while (!wpf.Run(ready))
            {
                string state = wpf.Run(() => page.ServiceProblem.Text + "\n" + string.Join(" | ", page.Model.Connections.Stages) + "\n" + page.ActivityLogText);
                Assert.True(waited.Elapsed < TestDeadlines.Hang, state);
                await Task.Delay(100);
                if (refresh) await wpf.Run(() => page.RefreshConnectionsAsync());
            }
        }
    }

    [Theory]
    [InlineData(AppLanguage.English, 1360, 900)]
    [InlineData(AppLanguage.Chinese, 1360, 900)]
    [InlineData(AppLanguage.Chinese, 1024, 900)]
    public void The_local_page_renders_its_states(AppLanguage language, int width, int height) => wpf.RunWithLanguage(language, () =>
    {
        var themes = ThemeManager.Current;
        var previous = themes.Theme;
        themes.Theme = AppTheme.Light;
        using var trace = new BindingPathTests.BindingTrace();
        var window = Window();
        try
        {
            var page = Page(window);
            page.LocalNav.IsChecked = true;
            var host = WorkbenchRenderTests.CreateHost(window, width, height);
            void Capture(string name)
            {
                host.UpdateLayout(); WpfContext.Drain(); host.UpdateLayout();
                foreach (var text in DesktopCapture.Descendants<FrameworkElement>(page.ServerPane).Where(e => e is TextBlock or Button && e.ActualWidth > 0))
                    Assert.True(text.TranslatePoint(new Point(text.ActualWidth, 0), page.ServerPane).X <= page.ServerPane.ActualWidth + 1, name);
                if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is not { Length: > 0 } output) return;
                WorkbenchRenderTests.SaveRender(host, Path.Combine(Directory.CreateDirectory(output).FullName, $"local-{name}-{language}-{width}.png"), width,
                    height);
            }
            void Dismiss() { while (window.Toast.Visibility == Visibility.Visible) { Click(window.ToastClose); WpfContext.Drain(); } }
            page.DiscoverHosts = () => [];
            Capture("0-stopped");
            page.ReadPortOwners = port => [new PortOwner("127.0.0.1:" + port, 4321, "nginx", null)];
            using (var busy = new TcpListener(IPAddress.Loopback, 0))
            {
                busy.Start();
                page.Model.Port = ((IPEndPoint)busy.LocalEndpoint).Port.ToString();
                Click(page.StartServer);
            }
            Assert.Equal(Visibility.Visible, page.ChangePort.Visibility);
            Capture("1-port-used");
            // From here the page shows a running service, as after a start.
            page.Model.ServiceProblem = ""; page.Model.PortInUse = false; page.Model.Port = "8765";
            string? running = "http://127.0.0.1:8765/";
            page.RunningPrefix = () => running;
            App.Settings.StartServiceTarget = new("21", "127.0.0.1", 8765); App.Settings.StartServiceWithWorkbench = true;
            page.Model.Connections.Start(); page.ShowServiceState(); page.StopServer.IsEnabled = true; Dismiss();
            Assert.Equal(Loc.Current.T("Config.HttpRunning", 8765), page.TransportStatus.Text);
            Capture("2-starting");
            var now = DateTimeOffset.UtcNow;
            page.Model.Connections.Show(true, "ready", []);
            Capture("3-no-client");
            page.Model.Connections.Show(true, "ready", [new("a", "claude-code", now, now.AddSeconds(2), null, null)]);
            Capture("4-tools-listed");
            page.Model.Connections.Show(true, "ready",
                [new("a", "claude-code", now, now.AddSeconds(2), Read(now.AddMinutes(1)), null), new("b", "", now.AddMinutes(3), null, null, null)]);
            Capture("5-connected");
            page.CopyText = _ => { }; Click(page.CopyEndpoint); Dismiss();
            Assert.Equal(Visibility.Visible, page.AddressCopied.Visibility);
            Capture("5-copied");
            window.Approvals.Enabled = false; WpfContext.Drain(); Dismiss();
            Assert.Equal(Loc.Current["Config.LocalExposureOpen"], page.Exposure.Text);
            Capture("5-approval-off");
            window.Approvals.Enabled = true; WpfContext.Drain(); Dismiss();
            Assert.True(page.Model.Connections.Complete);
            page.Model.Connections.Show(false, Loc.Current.T("Config.LocalNotAnswering", "127.0.0.1", 8765), []);
            Capture("6-silent");
            running = null; page.Model.Connections.Stop(); page.ShowServiceState();
            App.Settings.StartServiceTarget = new("21", "192.168.56.10", 8765);
            page.RemoteNav.IsChecked = true; page.Model.Address = "192.168.56.10";
            Capture("7-network");
            Assert.True(string.IsNullOrWhiteSpace(trace.Text), trace.Text);
        }
        finally { window.Close(); themes.Theme = previous; }
    });

    // One journal row as the host writes it, read back by the real reader.
    private JournalCall Read(DateTimeOffset time)
    {
        string directory = Directory.CreateDirectory(Path.Combine(scratch, "journal")).FullName;
        WriteRead(directory, time, "a");
        using var reader = new CallJournalReader(directory, live: false);
        return Assert.Single(reader.Calls);
    }
    private static void WriteRead(string directory, DateTimeOffset time, string session) => File.WriteAllText(Path.Combine(directory, "calls-fixture.jsonl"),
        System.Text.Json.JsonSerializer.Serialize(new { callProjection = 1, phase = "AFTER", id = "fixture", requestId = "fixture", tool = "GetProjectInfo",
            mcpProcessId = 1, host = "foundation", releaseKey = "21", isWrite = false, ok = true, outcome = "succeeded", execution = "read-only",
            completeness = "complete", startedUtc = time, utc = time, actor = "mcp", mcpSession = session }) + "\n");

    private string Install(string release)
    {
        string tia = Path.Combine(scratch, "TIA " + release), api = Path.Combine(tia, TiaVersionCatalog.Get(release).ApiAssembly);
        Directory.CreateDirectory(Path.GetDirectoryName(api)!);
        File.WriteAllText(api, "fixture");
        return tia;
    }

    private static MainWindow Window()
    {
        var model = ProjectPageTestSupport.Model(connected: false, release: "21");
        var window = new MainWindow(model, false, FeaturePageFixtures.Approvals(false));
        model.SelectedReleaseKey = "21";
        return window;
    }

    // The real MCP page over a fixture bundle and TIA installation, so its own validation runs.
    private ConfigurationView Page(MainWindow window)
    {
        SetupWizardTests.Bundle(scratch);
        File.WriteAllText(Path.Combine(scratch, "manifest", "delivery.json"), "{\"release\":\"4.5.0\"}");
        window.EnsureConfiguration(false, scratch);
        window.Navigate("Mcp");
        var page = window.Configuration!;
        // The scan of this computer finds no TIA Portal; the saved folder of the release is the installation.
        string tia = Install("21");
        ConfigCore.AtomicJson(Path.Combine(ConfigCore.StateDirectory, "http-v21.json"), new ServerSettings { ReleaseKey = "21", Address = "127.0.0.1",
            Port = 8765, TiaPath = tia });
        page.Model.TiaPath = tia;
        page.Model.IsRemote = false;
        page.RunElevated = _ => throw new InvalidOperationException("This test must not elevate.");
        return page;
    }

    private static string BuiltHost => Path.Combine(AppContext.BaseDirectory, "host-lifecycle");
    private void UseRealHost(string release = "v21")
    {
        string target = Path.Combine(scratch, "runtime", release);
        foreach (string file in Directory.GetFiles(BuiltHost, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(target, Path.GetRelativePath(BuiltHost, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy, overwrite: true);
        }
    }

    private void Track(ConfigurationView page)
    { if (page.RunningService() is { } service) started.Add(Process.GetProcessById(service.Pid)); }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static bool[] Confirmed(ConfigurationView page) => page.Model.Connections.Stages.Select(s => s.Tone == FeatureTone.Success).ToArray();

    private static JsonObject Call(int id, JsonObject arguments) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call",
        ["params"] = new JsonObject { ["name"] = "FindTools", ["arguments"] = arguments } };

    private static JsonObject InitializeRequest(string client) => new() { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
        ["params"] = new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = client, ["version"] = "1" } } };

    private static async Task<string> Initialize(HttpClient http, Uri endpoint, string client)
    {
        using var answer = await Send(http, endpoint, null, InitializeRequest(client));
        answer.EnsureSuccessStatusCode();
        string session = answer.Headers.GetValues("Mcp-Session-Id").Single();
        await Post(http, endpoint, session, new() { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
        return session;
    }

    private static async Task Post(HttpClient http, Uri endpoint, string session, JsonObject message)
    {
        using var answer = await Send(http, endpoint, session, message);
        answer.EnsureSuccessStatusCode();
        await answer.Content.ReadAsStringAsync();
    }

    private static Task<HttpResponseMessage> Send(HttpClient http, Uri endpoint, string? session, JsonObject message)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint) {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (session != null) request.Headers.Add("Mcp-Session-Id", session);
        return http.SendAsync(request);
    }

    // A host as an AI client starts it itself; it ends with its input.
    private async Task<StdioHost> StartStdioHost()
    {
        var start = new ProcessStartInfo(Path.Combine(BuiltHost, "TiaMcp.FoundationHost.exe")) { UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = McpOperatorFixture.RepositoryRoot, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (string argument in new[] { "--bundle-root", McpOperatorFixture.RepositoryRoot, "--release-key", "21", "--offline" }) start.ArgumentList
            .Add(argument);
        var process = Process.Start(start) ?? throw new IOException("The stdio host did not start.");
        started.Add(process);
        await process.StandardInput.WriteLineAsync(InitializeRequest("stdio client").ToJsonString());
        await process.StandardInput.FlushAsync();
        await process.StandardOutput.ReadLineAsync().WaitAsync(TestDeadlines.Hang);
        await process.StandardInput.WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list" }.ToJsonString());
        await process.StandardInput.FlushAsync();
        await process.StandardOutput.ReadLineAsync().WaitAsync(TestDeadlines.Hang);
        return new StdioHost(process);
    }

    private sealed class StdioHost(Process process) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TestDeadlines.Hang);
        }
    }

    // Answers the next question of the window as soon as it is on screen.
    private static void Answer(MainWindow window, MessageBoxResult answer, Action<string>? read = null) => window.Dispatcher
        .BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
    {
        var prompt = Assert.Single(window.OwnedWindows.OfType<WorkbenchMessageBox>());
        read?.Invoke(string.Join("\n", DesktopCapture.Descendants<TextBlock>(prompt).Select(text => text.Text)));
        string label = new AccessText { Text = Loc.Current[answer == MessageBoxResult.OK ? "Dialog.OK" : "Dialog.Cancel"] }.Text;
        Click(DesktopCapture.Descendants<Button>(prompt).Single(button => Equals(button.Content, label)));
    });

    private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
        => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));

    public void Dispose()
    {
        (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget) = autoStart;
        foreach (var process in started)
        {
            // Only processes this test started, by handle.
            if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(); }
            process.Dispose();
        }
        // The page's last folder check can still be reading the simulated installation.
        TestPaths.DeleteDirectoryBestEffort(scratch);
    }
}
