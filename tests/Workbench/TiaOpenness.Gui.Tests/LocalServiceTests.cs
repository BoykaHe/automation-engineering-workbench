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
            Assert.Equal((Visibility.Visible, Visibility.Visible, Visibility.Collapsed),
                (page.AddressField.Visibility, page.Network.Visibility, page.StartWithWorkbenchRow.Visibility));
            page.LocalNav.IsChecked = true;
            Assert.Equal((Visibility.Visible, Visibility.Visible), (page.ServerPane.Visibility, page.StartServer.Visibility));
            Assert.Equal((Visibility.Collapsed, Visibility.Collapsed, Visibility.Visible),
                (page.AddressField.Visibility, page.Network.Visibility, page.StartWithWorkbenchRow.Visibility));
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
            Assert.Null(page.SavedService());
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
        bool previous = App.Settings.StartServiceWithWorkbench;
        var window = Window();
        try
        {
            App.Settings.StartServiceWithWorkbench = scenario != "off";
            var page = Page(window);
            int count = 0;
            string? running = scenario == "runs" ? "http://127.0.0.1:8765/" : null;
            page.RunningPrefix = () => running;
            page.StartServiceOverride = () => { count++; running = "http://127.0.0.1:8765/"; };
            page.Model.IsRemote = scenario == "network";
            page.DiscoverHosts = () => scenario switch
            {
                "other-service" => [new(4242, 1, "20", "host.exe", scratch, "http", "http://127.0.0.1:9000/", "4.6", true, false)],
                "stdio-only" => [new(4242, 1, "21", "host.exe", scratch, "stdio", null, "4.6", false, false)],
                _ => [],
            };
            WpfContext.Complete(window.StartServiceWithWorkbench());
            WpfContext.Complete(window.StartServiceWithWorkbench());
            Assert.Equal(starts ? 1 : 0, count);
            string reason = scenario == "other-service" ? Loc.Current.T("Config.AutoStartAlreadyRuns", "http://127.0.0.1:9000/", 4242) : "";
            Assert.Equal(reason, page.ServiceProblem.Text);
            if (reason.Length > 0) Assert.Equal(reason, window.ToastMessage.Text);
        }
        finally { App.Settings.StartServiceWithWorkbench = previous; window.Close(); }
    });

    [Fact]
    public void A_failed_start_with_the_Workbench_gives_one_notice_and_keeps_its_reason_in_both_languages() => wpf.RunWithLanguage(AppLanguage.English, () =>
    {
        bool previous = App.Settings.StartServiceWithWorkbench;
        var window = Window();
        try
        {
            App.Settings.StartServiceWithWorkbench = true;
            var page = Page(window);
            // No TIA Portal in the folder: the page's own validation refuses.
            page.Model.TiaPath = Path.Combine(scratch, "nothing here");
            WpfContext.Complete(window.StartServiceWithWorkbench());
            Assert.StartsWith("The service did not start with the Workbench: ", page.ServiceProblem.Text);
            Assert.Equal(page.ServiceProblem.Text, window.ToastMessage.Text);
            Assert.Equal((false, Visibility.Collapsed), (page.HasRunningServer, page.ChangePort.Visibility));
            Assert.Single(window.ToastStack.Children.Cast<UIElement>(), card => card.Visibility == Visibility.Visible);
            Loc.Current.Language = AppLanguage.Chinese;
            Assert.StartsWith("服务未能随工作台启动：", page.ServiceProblem.Text);
        }
        finally { App.Settings.StartServiceWithWorkbench = previous; window.Close(); }
    });

    [Fact]
    public void The_switch_is_saved_with_the_other_settings() => wpf.Run(() =>
    {
        bool previous = App.Settings.StartServiceWithWorkbench;
        var window = Window();
        try
        {
            App.Settings.StartServiceWithWorkbench = false;
            var page = Page(window);
            Assert.False(page.StartWithWorkbenchSwitch.IsChecked);
            page.StartWithWorkbenchSwitch.IsChecked = true;
            Click(page.StartWithWorkbenchSwitch);
            Assert.True(Settings.UiSettings.Load().StartServiceWithWorkbench);
        }
        finally
        {
            App.Settings.StartServiceWithWorkbench = previous;
            File.Delete(Settings.UiSettings.FilePath);
            window.Close();
        }
    });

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
            Assert.Equal((true, "http://192.168.56.10:9876/mcp"), (view.Model.IsRemote, view.ServiceEndpoint));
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

    // The whole path with real host processes: start, a real client's session, tool list and READ, a stdio host beside it, restart from the
    // host list, and closing the window.
    [Fact]
    public async Task A_real_local_service_shows_its_own_connections_survives_a_restart_and_stops_with_the_window()
    {
        await using var stdio = await StartStdioHost();
        MainWindow window = null!; ConfigurationView page = null!;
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
            Click(page.StartServer);
            Track(page);
        });
        try
        {
            await Until(() => page.Model.Connections.Answers);
            wpf.Run(() =>
            {
                Assert.Equal((true, "", Loc.Current["Config.ConnectClient"]), (page.HasRunningServer, page.ServiceProblem.Text, page.ConnectionNextStep.Text));
                // The address shown and copied is the one that answers, whatever is entered for the next start.
                page.RemoteNav.IsChecked = true; page.Model.Address = "192.168.56.10";
                Assert.Equal((endpoint.ToString(), endpoint.ToString()), (page.LinkEndpoint.Text, page.ServiceEndpoint));
                page.LocalNav.IsChecked = true;
                // The stdio host on this computer has a session; it is not a connection to this service.
                Assert.Empty(page.Model.Connections.Rows);
            });
            Assert.Contains(new HostLifecycleService(DataLocations.Current.WorkbenchDataDirectory, "4.6.0").SessionSnapshots(),
                s => (string?)s["participants"]?["mcpClient"] == "stdio client");

            string session = await Initialize(http, endpoint, "fixture client");
            await Until(() => page.Model.Connections.Rows.Count == 1);
            wpf.Run(() => Assert.Equal(new[] { true, true, false, false }, Confirmed(page)));
            await Post(http, endpoint, session, new() { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list" });
            // A refused call is no evidence of a working read.
            await Post(http, endpoint, session, Call(3, new() { ["unknown"] = 1 }));
            await Until(() => Confirmed(page)[2]);
            wpf.Run(() => Assert.False(page.Model.Connections.Complete));
            await Post(http, endpoint, session, Call(4, new() { ["query"] = "project" }));
            await Until(() => page.Model.Connections.Complete);
            wpf.Run(() =>
            {
                var row = Assert.Single(page.Model.Connections.Rows);
                Assert.Equal("fixture client", row.Client);
                Assert.Contains("FindTools", row.Times);
                Assert.Contains(Loc.Current["Env.WizardUnverified"], row.AccessibleName);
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
            Assert.Single(Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*"));
        }
        finally
        {
            foreach (string file in Directory.GetFiles(ConfigCore.StateDirectory, "http-v21.json*")) File.Delete(file);
        }

        async Task Until(Func<bool> ready, bool refresh = true)
        {
            var waited = Stopwatch.StartNew();
            while (!wpf.Run(ready))
            {
                string state = wpf.Run(() => page.ServiceProblem.Text + "\n" + string.Join(" | ", page.Model.Connections.Stages) + "\n" + page.ActivityLogText);
                Assert.True(waited.Elapsed < TestDeadlines.Hang, state);
                await Task.Delay(100);
                if (refresh) await wpf.Run(page.RefreshConnectionsAsync);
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
            Capture("0-stopped");
            page.ReadPortOwners = port => [new PortOwner("127.0.0.1:" + port, 4321, "nginx", null)];
            page.DiscoverHosts = () => [];
            using (var busy = new TcpListener(IPAddress.Loopback, 0))
            {
                busy.Start();
                page.Model.Port = ((IPEndPoint)busy.LocalEndpoint).Port.ToString();
                Click(page.StartServer);
            }
            page.Model.Port = "8765";
            Assert.Equal(Visibility.Visible, page.ChangePort.Visibility);
            Capture("1-port-used");
            page.Model.ServiceProblem = ""; page.Model.PortInUse = false;
            page.Model.Connections.Start();
            Capture("2-starting");
            var now = new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
            page.Model.Connections.Show(true, "ready", []);
            Capture("3-no-client");
            var read = Read(now.AddMinutes(1));
            page.Model.Connections
                .Show(true, "ready", [new("a", "claude-code", now, now.AddSeconds(2), read, null), new("b", "", now.AddMinutes(3), null, null, null)]);
            Capture("4-connected");
            Assert.True(page.Model.Connections.Complete);
            page.Model.Connections.Show(false, Loc.Current.T("Config.LocalNotAnswering", "127.0.0.1", 8765), []);
            Capture("5-silent");
            page.RemoteNav.IsChecked = true;
            page.Model.Connections.Stop();
            Capture("6-network");
            Assert.True(string.IsNullOrWhiteSpace(trace.Text), trace.Text);
        }
        finally { window.Close(); themes.Theme = previous; }
    });

    // One journal row as the host writes it, read back by the real reader.
    private JournalCall Read(DateTimeOffset time)
    {
        string directory = Directory.CreateDirectory(Path.Combine(scratch, "journal")).FullName;
        File.WriteAllText(Path.Combine(directory, "calls-1.jsonl"), System.Text.Json.JsonSerializer.Serialize(new { callProjection = 1, phase = "AFTER",
            id = "1", requestId = "1", tool = "GetProjectInfo", mcpProcessId = 1, host = "foundation", releaseKey = "21", isWrite = false, ok = true,
            outcome = "succeeded", execution = "read-only", completeness = "complete", startedUtc = time, utc = time, actor = "mcp", mcpSession = "a" })
                + "\n");
        using var reader = new CallJournalReader(directory, live: false);
        return Assert.Single(reader.Calls);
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
        string tia = Path.Combine(scratch, "TIA"), api = Path.Combine(tia, TiaVersionCatalog.Get("21").ApiAssembly);
        Directory.CreateDirectory(Path.GetDirectoryName(api)!);
        File.WriteAllText(api, "fixture");
        page.Model.TiaPath = tia;
        page.Model.IsRemote = false;
        page.RunElevated = _ => throw new InvalidOperationException("This test must not elevate.");
        return page;
    }

    private static string BuiltHost => Path.Combine(AppContext.BaseDirectory, "host-lifecycle");
    private void UseRealHost()
    {
        string target = Path.Combine(scratch, "runtime", "v21");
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
    private static void Answer(MainWindow window, MessageBoxResult answer) => window.Dispatcher
        .BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
    {
        var prompt = Assert.Single(window.OwnedWindows.OfType<WorkbenchMessageBox>());
        string label = new AccessText { Text = Loc.Current[answer == MessageBoxResult.OK ? "Dialog.OK" : "Dialog.Cancel"] }.Text;
        Click(DesktopCapture.Descendants<Button>(prompt).Single(button => Equals(button.Content, label)));
    });

    private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
        => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));

    public void Dispose()
    {
        foreach (var process in started)
        {
            // Only processes this test started, by handle.
            if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(); }
            process.Dispose();
        }
        if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
    }
}
