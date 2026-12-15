using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using Xunit;
using static TiaOpenness.Gui.Tests.WorkbenchRenderFeaturePagesTests;

namespace TiaOpenness.Gui.Tests;

// WIZ-3: the setup guide in the real window with the real session client, process picker path, adapter selection and network flow.
// Only the operating system and the processes are replaced: the host process and its pipe (McpOperatorFixture), network cards, port
// owners, the elevated helper and the service process.
[Collection(WpfCollection.Name)]
public sealed class SetupWizardFlowTests(WpfContext wpf) : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "setup flow 中文 " + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("connected", "Env.WizardAttachConnected", "create")]
    [InlineData("no-host", "Env.WizardAttachNoSession", "create")]
    [InlineData("not-running", "Env.WizardAttachNotRunning", "create")]
    [InlineData("invisible", "Env.WizardAttachInvisible", "create")]
    [InlineData("cancelled", "Env.WizardAttachCancelled", "create")]
    [InlineData("denied", "Env.WizardAttachDenied", "create")]
    [InlineData("refused", "Env.WizardAttachFailed", "create")]
    [InlineData("in-use", "Env.WizardAttachInUse", "create")]
    [InlineData("failed-after-attach", "Env.WizardAttachFailed", "create")]
    public async Task The_first_connection_creates_the_session_and_explains_each_outcome(string scenario, string key, string action)
    {
        await using var fixture = new McpOperatorFixture("21");
        fixture.NoProcesses = scenario is "not-running" or "invisible";
        if (scenario == "no-host") fixture.HandshakeError = "fixture refusal";
        if (scenario is "denied" or "refused") fixture.Refused.Add("ConnectPortal");
        if (scenario == "denied") fixture.RefusalCondition = "openness-access-denied";
        // The worker of another session holds its lease file open without sharing.
        string leases = TiaMcp.Core.Protocol.Locations.DataLocations.Current.LeasesDirectory;
        Directory.CreateDirectory(leases);
        long started = new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        FileStream Hold() => new(Path.Combine(leases, FormattableString.Invariant($"123-{started}.lease")), FileMode.Create, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        using var held = scenario == "in-use" ? Hold() : null;
        // The call attaches, its reply is a failure, and the worker stays behind with the lease.
        FileStream? leftBehind = null;
        if (scenario == "failed-after-attach")
        {
            fixture.Refused.Add("ConnectPortal");
            fixture.Invoked = tool => { if (tool == "ConnectPortal") leftBehind = Hold(); };
        }
        var dialogs = new FakeDialogService { SelectedProcessId = scenario == "cancelled" ? null : 123 };
        McpSessionClient? client = null; MainViewModel? model = null; MainWindow? window = null; SetupWizardViewModel? wizard = null;
        Task run = Task.CompletedTask;
        wpf.Run(() =>
        {
            model = new MainViewModel(new McpProjectClient(client = fixture.Client()), dialogs);
            window = Window(model, new FeaturePageFixtures.Environment());
            model.SelectedReleaseKey = "21";
            model.Session.ReleaseWait = TimeSpan.FromMilliseconds(300);
            wizard = window.Features.CheckPage.Wizard;
            wizard.PortalRunning = () => scenario == "invisible";
            // A first setup: no session exists and no AI client runs.
            Assert.False(model.Panel!.Attached);
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.AllowList);
            run = wizard.Execute(wizard.PrimaryAction);
        });
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(60));
            wpf.Run(() =>
            {
                string name = TiaVersionCatalog.Get("21").DisplayName;
                string expected = scenario is "not-running" or "invisible" ? Loc.Current.T(key, name) : Loc.Current[key];
                Assert.StartsWith(expected, wizard!.ActionResult);
                Assert.Equal(scenario == "failed-after-attach", wizard.ActionResult.Contains(Loc.Current["Env.WizardStillHeld"], StringComparison.Ordinal));
                // The guide stays open; nothing lands on another page without a word.
                Assert.Equal(("Environment", SetupWizardStep.AllowList), (window!.CurrentPage, wizard.Step));
                // Whatever happened, the guide's own session is gone and nothing holds TIA Portal.
                Assert.Equal((false, false), (model!.Session.IsConnected, model.Panel!.Attached));
                Assert.Equal(scenario is "connected" or "cancelled" or "denied" or "refused" or "in-use" or "failed-after-attach" ? 1 : 0,
                    dialogs.ProcessRequests.Count);
            });
            Assert.Contains(action, fixture.Actions);
            string[] calls; lock (fixture.Calls) calls = fixture.Calls.Select(call => call.Name).ToArray();
            Assert.Equal(scenario is "connected" or "denied" or "refused" or "failed-after-attach", calls.Contains("ConnectPortal"));
            Assert.Equal(scenario == "connected", calls.Contains("DisconnectPortal"));
            Assert.DoesNotContain("AttachOpenProject", calls);
            Assert.True(fixture.Owner!.Disposed);
        }
        finally { leftBehind?.Dispose(); wpf.Run(() => window!.Close()); await client!.DisposeAsync(); }
    }

    // HOTFIX-API-DIR: the step shows why the call was refused and what to do, in the language of the Workbench, not the error code's
    // sentence. The first call already fails when the worker cannot start.
    [Theory]
    [InlineData("worker-start", AppLanguage.Chinese, "TIA 工作进程无法启动")]
    [InlineData("worker-start", AppLanguage.English, "The TIA worker process could not start")]
    [InlineData("environment", AppLanguage.Chinese, "请安装 TIA Portal V21")]
    [InlineData("environment", AppLanguage.English, "were not found. Install TIA Portal V21")]
    [InlineData(null, AppLanguage.English, "fixture refusal")]
    public async Task A_refused_connection_shows_its_reason_and_fix(string? category, AppLanguage language, string expected)
    {
        await using var fixture = new McpOperatorFixture("21");
        fixture.Refused.Add("ListPortalProcessProjects");
        fixture.RefusalCategory = category;
        fixture.RefusalCondition = category == null ? "fixture" : "before-operation";
        if (category == "environment") fixture.RefusalEnvironment = new() { ["cause"] = "TIA Portal V21 or its Openness API files were not found.",
            ["recommendedFix"] = "Install TIA Portal V21 with the Openness option.", ["recommendedFixZh"] = "请安装 TIA Portal V21 并选择 Openness 选项。" };
        McpSessionClient? client = null; MainWindow? window = null; SetupWizardViewModel? wizard = null;
        Task run = Task.CompletedTask;
        AppLanguage previous = default;
        wpf.Run(() =>
        {
            previous = Loc.Current.Language;
            Loc.Current.Language = language;
            var model = new MainViewModel(new McpProjectClient(client = fixture.Client()), new FakeDialogService());
            window = Window(model, new FeaturePageFixtures.Environment());
            model.SelectedReleaseKey = "21";
            wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.AllowList);
            run = wizard.Execute(wizard.PrimaryAction);
        });
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(60));
            wpf.Run(() =>
            {
                Assert.StartsWith(Loc.Current["Env.WizardAttachFailed"], wizard!.ActionResult);
                Assert.Contains(expected, wizard.ActionResult);
                Assert.DoesNotContain(Loc.Current["Engine.Error.PreconditionFailed"], wizard.ActionResult);
            });
        }
        finally { wpf.Run(() => { Loc.Current.Language = previous; window!.Close(); }); await client!.DisposeAsync(); }
    }

    // The worker holds its lease file while it is connected and lets go when its host exits, as FoundationProcessLease does.
    [Fact]
    public async Task Each_click_connects_again_in_a_new_session_and_frees_TIA_before_a_client_connects()
    {
        await using var fixture = new McpOperatorFixture("21");
        string leases = TiaMcp.Core.Protocol.Locations.DataLocations.Current.LeasesDirectory;
        Directory.CreateDirectory(leases);
        string started = "2026-10-10T12:00:00.0000000Z";
        string file = Path.Combine(leases, FormattableString.Invariant($"123-{DateTimeOffset.Parse(started, CultureInfo.InvariantCulture).UtcTicks}.lease"));
        int held = 0;
        Task closed = Task.CompletedTask;
        fixture.Invoked = tool =>
        {
            if (tool != "ConnectPortal") return;
            var lease = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            Assert.Equal(ProjectLeaseState.Held, McpProjectClient.ObserveLease(leases, 123, started));
            held++;
            closed = fixture.Owner!.Exited.Task.ContinueWith(exited => lease.Dispose(), TaskScheduler.Default);
        };
        var client = fixture.Client();
        MainViewModel? model = null; MainWindow? window = null; SetupWizardViewModel? wizard = null;
        var environment = new FeaturePageFixtures.Environment();
        wpf.Run(() =>
        {
            model = new MainViewModel(new McpProjectClient(client), new FakeDialogService { SelectedProcessId = 123 });
            window = Window(model, environment);
            model.SelectedReleaseKey = "21";
            wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.AllowList);
        });
        try
        {
            for (int click = 1; click <= 2; click++)
            {
                int checks = environment.RecheckCount;
                Task run = Task.CompletedTask;
                wpf.Run(() => { run = wizard!.Execute(wizard.PrimaryAction); });
                await run.WaitAsync(TimeSpan.FromSeconds(60));
                wpf.Run(() => Assert.Equal((Loc.Current["Env.WizardAttachConnected"], checks + 1), (wizard!.ActionResult, environment.RecheckCount)));
                // A second click really connects again, in a session of its own.
                Assert.Equal((click, click), (held, fixture.Actions.Count(action => action == "create")));
                await closed.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal(ProjectLeaseState.Available, McpProjectClient.ObserveLease(leases, 123, started));
                Assert.Null(client.SessionKey);
            }
        }
        finally { wpf.Run(() => window!.Close()); await client.DisposeAsync(); }
    }

    // A session joined from the popover, without and with a TIA Portal: an AI client's, or the Workbench's own.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task The_guide_does_nothing_in_a_session_it_did_not_create(bool own, bool bound)
    {
        await using var fixture = new McpOperatorFixture("21");
        var client = fixture.Client();
        if (own) await client.CreateAsync("21");
        else await client.AttachAsync(new OperatorSession(fixture.Host, fixture.Key, fixture.Snapshot()));
        Assert.Equal(own, client.OwnsSession);
        string[] actions = [.. fixture.Actions];
        MainViewModel? model = null; MainWindow? window = null; SetupWizardViewModel? wizard = null;
        wpf.Run(() =>
        {
            model = new MainViewModel(new McpProjectClient(client), new FakeDialogService { SelectedProcessId = 123 });
            window = Window(model, new FeaturePageFixtures.Environment());
            if (bound) WpfContext.Complete(model.Session.ApplySharedStateAsync(new() { ["releaseKey"] = "21",
                ["binding"] = new System.Text.Json.Nodes.JsonObject { ["processId"] = 123, ["projectFile"] = null, ["bindingEpoch"] = 1 } }));
            Assert.Equal(bound, model.Session.IsConnected);
            wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.AllowList);
            Assert.Equal((true, false), (wizard.ShowJoinedSession, wizard.CanPrimary));
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            // The flow itself refuses too, whatever the button shows.
            var result = model.Session.AttachFirstAsync(model.Panel!);
            WpfContext.Complete(result);
            Assert.Equal(FirstAttachOutcome.SessionJoined, result.Result.Outcome);
            Assert.True(model.Panel!.Attached);
            // Only a TIA Portal in the Workbench's own session is the Workbench's to disconnect.
            wizard.GoTo(SetupWizardStep.Connect);
            Assert.Equal(own, wizard.HoldsTia);
        });
        lock (fixture.Calls) Assert.Empty(fixture.Calls);
        Assert.Equal(actions, fixture.Actions);

        // The existing detach control frees the panel; the AI client's session and its TIA Portal are not touched.
        wpf.Run(() =>
        {
            wizard!.GoTo(SetupWizardStep.AllowList);
            WpfContext.Complete(wizard.Execute(SetupWizardAction.DetachSession));
        });
        bool detached = false;
        for (int i = 0; i < 100 && !detached; i++)
        {
            await Task.Delay(50);
            wpf.Run(() => detached = !model!.Panel!.Attached && !wizard!.ShowJoinedSession && !model.Busy);
        }
        wpf.Run(() => { Assert.True(detached); Assert.True(wizard!.CanPrimary); window!.Close(); });
        lock (fixture.Calls) Assert.Empty(fixture.Calls);
        await client.DisposeAsync();
    }

    // The real MCP page runs a service on the network address, started there without the firewall rule. The button must get the rule made, with
    // the page's own preview and one elevation, must not restart the service, and is done only when the rule is there.
    [Theory]
    [InlineData("made")]
    [InlineData("not made")]
    [InlineData("refused")]
    public void One_click_completes_a_service_that_the_MCP_page_started_without_its_rule(string helper) => wpf.Run(() =>
    {
        var computer = new OneClickSetupTests.Computer(SetupWizardRole.VirtualMachine);
        var window = Window(ProjectPageTestSupport.Model(connected: false, release: "21"), computer);
        try
        {
            window.Features.CollaborationPage.Release = "21";
            var page = Configuration(window);
            bool rule = false; int elevated = 0; string preview = "";
            page.ReadAddresses = () => [new("Ethernet0", "Intel(R) 82574L", NetworkInterfaceType.Ethernet, OperationalStatus.Up,
                IPAddress.Parse("192.168.56.10"))];
            page.RunningPrefix = () => "http://192.168.56.10:8765/";
            page.ReadPermission = (prefix, _) => prefix == "http://192.168.56.10:8765/" ? new(true, rule) : throw new InvalidOperationException(prefix);
            page.ProbeService = (_, _) => "answered";
            page.ConfirmNetwork = text => { preview = text; return helper != "refused"; };
            page.RunElevated = _ => { elevated++; rule = helper == "made"; return Task.FromResult(0); };
            page.StartServiceOverride = () => throw new InvalidOperationException("The service already runs.");
            computer.Recheck(); WpfContext.Drain();
            var setup = window.Features.CheckPage.Wizard.OneClick;
            setup.Choose(SetupWizardRole.VirtualMachine);
            WpfContext.Complete(setup.PermissionRead); WpfContext.Drain();
            Assert.Equal([Loc.Current["Env.OneClickChangeFirewall"]], setup.Changes);
            setup.Start(); WpfContext.Complete(setup.Run); WpfContext.Drain();
            Assert.Contains(Loc.Current["Config.NetworkExposure"], preview);
            Assert.Equal(helper == "refused" ? 0 : 1, elevated);
            Assert.Equal(helper == "made" ? OneClickPhase.Done : OneClickPhase.Running, setup.Phase);
            if (helper == "made") { Assert.Equal("http://192.168.56.10:8765/mcp", setup.Address); return; }
            Assert.Equal(helper == "refused" ? Loc.Current["Config.GuidedCancelled"] : Loc.Current.T("Env.FirewallPortMissing", "8765"), setup.FailureReason);
        }
        finally { window.Close(); }
    });

    // The host program of the release is missing from the package. The permission is then not checked, with that reason, and nothing breaks.
    [Fact]
    public void A_permission_that_cannot_be_read_says_why() => wpf.Run(() =>
    {
        var window = Window(ProjectPageTestSupport.Model(connected: false, release: "21"), new FeaturePageFixtures.Environment());
        try
        {
            var page = Configuration(window);
            string engine = ConfigCore.Engine(scratch, page.SelectedReleaseKey);
            File.Delete(engine);
            var read = page.ReadNetworkPermission("192.168.56.10", "8765"); WpfContext.Complete(read);
            Assert.Equal((null, null, "", false), (read.Result.Url, read.Result.Firewall, read.Result.BlockedBy, read.Result.UrlTaken));
            Assert.Contains(engine, read.Result.NotReadReason);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void An_open_sample_blocks_the_connection() => wpf.Run(() =>
    {
        var model = FakeProjectClient.Model(new FakeDialogService());
        var window = Window(model, new FeaturePageFixtures.Environment());
        try
        {
            var wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.AllowList);
            Assert.True(wizard.CanPrimary);
            model.SampleSource = () => new SampleProjectClient(SampleProjectTests.SampleManifest);
            WpfContext.Complete(model.OpenSampleAsync());
            Assert.True(model.SampleMode);
            Assert.False(wizard.CanPrimary);
            Assert.Equal(Loc.Current["Env.WizardSampleBlocked"], wizard.BlockedNote);
            model.Engineering.CloseSample(); WpfContext.Drain();
            Assert.True(wizard.CanPrimary);
        }
        finally { window.Close(); }
    });

    // The cards Windows shows inside a VMware guest. A name never recommends an address there.
    [Fact]
    public void Guest_network_cards_are_offered_and_a_single_one_is_selected() => wpf.Run(() =>
    {
        var window = Window(FakeProjectClient.Model(new FakeDialogService()), new FeaturePageFixtures.Environment());
        try
        {
            var page = Configuration(window);
            var wizard = window.Features.CheckPage.Wizard;
            void Cards(params NetworkInterface[] cards) => page.ReadAddresses = () => AdapterAddress.Scan(cards, card => ((Card)card).Addresses);
            var guest = new Card("Ethernet0", "Intel(R) 82574L Gigabit Network Connection", "192.168.56.10", "fe80::1");
            var loopback = new Card("Loopback Pseudo-Interface 1", "Software Loopback Interface 1", NetworkInterfaceType.Loopback, "127.0.0.1");
            Cards(guest, loopback);
            wizard.ChooseRole(SetupWizardRole.VirtualMachine);
            wizard.GoTo(SetupWizardStep.Deployment);
            Assert.Equal("192.168.56.10", Assert.Single(wizard.Addresses).Address);
            Assert.Equal("192.168.56.10", wizard.SelectedAddress!.Address);
            Assert.Equal((Loc.Current["Env.WizardOneAddress"], false), (wizard.AddressNote, wizard.LooksLikeHost));
            // A Hyper-V guest is no host either.
            Cards(new Card("Ethernet", "Microsoft Hyper-V Network Adapter", "172.20.0.5"));
            wizard.GoTo(SetupWizardStep.Path); wizard.GoTo(SetupWizardStep.Deployment);
            Assert.Equal(("172.20.0.5", false), (wizard.SelectedAddress!.Address, wizard.LooksLikeHost));
            // The adapters of the host computer.
            Cards(new Card("VMware Network Adapter VMnet1", "VMware Virtual Ethernet Adapter for VMnet1", "192.168.56.1"),
                new Card("Ethernet", "Realtek PCIe GbE Family Controller", "192.168.1.20"));
            wizard.GoTo(SetupWizardStep.Path); wizard.GoTo(SetupWizardStep.Deployment);
            Assert.True(wizard.LooksLikeHost);
            Assert.Null(wizard.SelectedAddress);
            Assert.Equal(2, wizard.Addresses.Count);
            Cards(loopback);
            wizard.GoTo(SetupWizardStep.Path); wizard.GoTo(SetupWizardStep.Deployment);
            Assert.Equal((Loc.Current["Env.WizardNoAddress"], false), (wizard.AddressNote, wizard.CanPrimary));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("ready", "preview,elevate,start,probe", "ready")]
    [InlineData("port", "", "Config.GuidedPortUsed")]
    [InlineData("cancelled", "preview", "Config.GuidedCancelled")]
    [InlineData("declined", "preview,elevate", "Config.ElevationDeclined")]
    [InlineData("helper-failed", "preview,elevate", "Config.NetworkIncomplete")]
    [InlineData("restart", "stop,preview,elevate,start,probe", "ready")]
    [InlineData("still-running", "stop", "Config.GuidedStillRunning")]
    [InlineData("silent", "preview,elevate,start,probe", "Config.GuidedProbeFailed")]
    public void The_guided_vm_setup_checks_first_then_previews_elevates_starts_and_probes(string scenario, string expected, string key) => wpf.Run(() =>
    {
        var window = Window(FakeProjectClient.Model(new FakeDialogService()), new FeaturePageFixtures.Environment());
        try
        {
            foreach (string file in Directory.GetFiles(ConfigCore.StateDirectory, "http-v*.json*")) File.Delete(file);
            var page = Configuration(window);
            var log = new List<string>();
            string? running = scenario is "restart" or "still-running" ? "http://10.0.0.5:8765/" : null;
            page.RunningPrefix = () => running;
            page.ReadPortOwners = port => scenario == "port" ? [new PortOwner("0.0.0.0:" + port, 4321, "nginx", null)] : [];
            page.ConfirmNetwork = message =>
            {
                foreach (string part in new[] { "http://192.168.56.10:8765/", "TIA-MCP-192.168.56.10-8765", Loc.Current["Config.NetworkExposure"],
                    Loc.Current["Config.AskAdministrator"] }) Assert.Contains(part, message);
                log.Add("preview"); return scenario != "cancelled";
            };
            page.RunElevated = info =>
            {
                Assert.Equal("runas", info.Verb); log.Add("elevate");
                return scenario == "declined" ? throw new Win32Exception(1223) : Task.FromResult(scenario == "helper-failed" ? 1 : 0);
            };
            page.StopServiceOverride = () => { log.Add("stop"); if (scenario == "restart") running = null; return Task.CompletedTask; };
            page.StartServiceOverride = () => { log.Add("start"); running = "http://192.168.56.10:8765/"; };
            page.ProbeAttempts = 1; page.ProbeDelay = TimeSpan.Zero;
            page.ProbeService = (address, port) =>
            {
                // Entering the step asks the service that runs now, on its own address.
                if (address == "10.0.0.5") return "ready";
                Assert.Equal(("192.168.56.10", 8765), (address, port)); log.Add("probe");
                return scenario == "silent" ? throw new WebException("timeout") : "ready";
            };
            page.ReadAddresses = () => AdapterAddress.Scan([new Card("Ethernet0", "Intel(R) 82574L Gigabit Network Connection", "192.168.56.10")],
                card => ((Card)card).Addresses);
            var wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.VirtualMachine);
            wizard.GoTo(SetupWizardStep.Deployment);
            WpfContext.Complete(wizard.ServiceCheck);
            Assert.True(wizard.CanPrimary);
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            string message = key switch
            {
                "ready" => "ready",
                "Config.GuidedPortUsed" => Loc.Current.T(key, 8765, "nginx"),
                "Config.GuidedStillRunning" => Loc.Current.T(key, "http://10.0.0.5:8765/"),
                "Config.GuidedProbeFailed" => Loc.Current.T(key, Loc.Current.T("Config.GuidedUnreachable", "192.168.56.10", 8765)),
                _ => Loc.Current[key],
            };
            Assert.Equal((expected, message), (string.Join(",", log), wizard.Status));
            Assert.Equal(key == "ready" ? FeatureTone.Success : FeatureTone.Warning, wizard.Tone);
            // The address is kept before the port is tested, so a failed start does not lose it and the checks look at it. A refusal keeps nothing.
            string saved = Path.Combine(ConfigCore.StateDirectory, "http-v" + page.SelectedReleaseKey + ".json");
            Assert.Equal(scenario is not ("cancelled" or "still-running"), File.Exists(saved));
            if (File.Exists(saved))
            {
                var context = new EnvironmentCheckContext { ConfigDirectory = ConfigCore.StateDirectory };
                EnvironmentServiceContext.LoadEndpoint(context);
                Assert.Equal(("http://192.168.56.10:8765/", saved), (context.HttpPrefix, context.HttpConfigurationPath));
                Assert.Equal(page.SelectedReleaseKey, ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(saved))!.EffectiveReleaseKey);
            }
            if (scenario == "port") Assert.Contains("PID=4321", wizard.StatusDetail);
            page.ProbeService = (_, _) => scenario == "silent" ? throw new WebException("timeout") : "ready";
            wizard.Next(); WpfContext.Complete(wizard.ServiceCheck);
            Assert.Equal(key == "ready", wizard.ShowServiceUrl);
            if (key == "ready") Assert.Equal("http://192.168.56.10:8765/mcp", wizard.ServiceUrl);
        }
        finally { window.Close(); foreach (string file in Directory.GetFiles(ConfigCore.StateDirectory, "http-v*.json*")) File.Delete(file); }
    });

    // A service set up before: its address and port are proposed, a change is spelled out, and a cancelled change leaves no trace.
    [Theory]
    [InlineData("same")]
    [InlineData("cancelled")]
    [InlineData("changed")]
    public void A_saved_service_is_proposed_and_a_change_of_it_is_confirmed(string scenario) => wpf.Run(() =>
    {
        var window = Window(FakeProjectClient.Model(new FakeDialogService()), new FeaturePageFixtures.Environment());
        try
        {
            var page = Configuration(window);
            string file = Path.Combine(ConfigCore.StateDirectory, "http-v" + page.SelectedReleaseKey + ".json");
            ConfigCore.AtomicJson(file, new ServerSettings { Address = "192.168.56.11", Port = 9100, ReleaseKey = page.SelectedReleaseKey });
            page.Model.IsRemote = false; page.Model.Address = "10.1.1.1"; page.Model.Port = "7000";
            page.ReadAddresses = () => AdapterAddress.Scan([new Card("Ethernet0", "Intel(R) 82574L", "192.168.56.10"),
                new Card("Ethernet1", "Intel(R) 82574L #2", "192.168.56.11")], card => ((Card)card).Addresses);
            string preview = "";
            string? running = null;
            page.ConfirmNetwork = message => { preview = message; return scenario != "cancelled"; };
            page.RunElevated = _ => Task.FromResult(0);
            page.RunningPrefix = () => running;
            page.StartServiceOverride = () => running = "http://" + page.Model.Address + ":" + page.Model.Port + "/";
            page.ProbeService = (_, _) => "ready";
            var wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.VirtualMachine);
            wizard.GoTo(SetupWizardStep.Deployment);
            Assert.Equal(("192.168.56.11", "9100"), (wizard.SelectedAddress!.Address, wizard.Port));
            if (scenario != "same") { wizard.SelectedAddress = wizard.Addresses[0]; wizard.Port = "9200"; }
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            string change = Loc.Current.T("Config.GuidedAddressChange", "192.168.56.11:9100", "192.168.56.10:9200");
            Assert.Equal(scenario != "same", preview.Contains(change, StringComparison.Ordinal));
            Assert.Equal(scenario switch
            {
                "same" => (true, "192.168.56.11", "9100"), "changed" => (true, "192.168.56.10", "9200"), _ => (false, "10.1.1.1", "7000"),
            },
                (page.Model.IsRemote, page.Model.Address, page.Model.Port));
            // A refused change leaves the saved choice as it was; an accepted one is saved at the latest with the permission.
            var kept = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(file))!;
            Assert.Equal(scenario == "changed" ? ("192.168.56.10", 9200) : ("192.168.56.11", 9100), (kept.Address, kept.Port));
            // What the user typed in the guide stays there.
            Assert.Equal(scenario == "same" ? "9100" : "9200", wizard.Port);
        }
        finally
        {
            window.Close();
            foreach (string old in Directory.GetFiles(ConfigCore.StateDirectory, "http-v*.json*")) File.Delete(old);
        }
    });

    [Fact]
    public void The_host_probe_fills_the_connection_and_touches_no_service_or_network() => wpf.Run(() =>
    {
        var window = Window(FakeProjectClient.Model(new FakeDialogService()), new FeaturePageFixtures.Environment());
        try
        {
            var page = Configuration(window);
            page.ConfirmNetwork = _ => throw new InvalidOperationException("The host role never asks for the network permission.");
            page.RunElevated = _ => throw new InvalidOperationException("The host role never elevates.");
            page.StartServiceOverride = () => throw new InvalidOperationException("The host role never starts the service.");
            bool answers = false, refused = false;
            page.ProbeService = (_, _) => answers ? "ready" : throw new WebException("no route",
                refused ? new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused) : null);
            var wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.Host);
            wizard.GoTo(SetupWizardStep.Endpoint);
            wizard.EndpointText = "http://192.168.56.10:9000/mcp";
            page.Model.IsRemote = false; page.Model.Address = "10.1.1.1"; page.Model.Port = "7000";
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            // A failed test leaves the MCP page as it was.
            Assert.Equal((false, "10.1.1.1", "7000"), (page.Model.IsRemote, page.Model.Address, page.Model.Port));
            Assert.False(File.Exists(Path.Combine(ConfigCore.StateDirectory, "client.json")));
            Assert.Equal((Loc.Current.T("Config.GuidedUnreachable", "192.168.56.10", "9000"), FeatureTone.Warning), (wizard.Status, wizard.Tone));
            // A refused connection is another problem than no answer: the computer is there, the service is not.
            refused = true;
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Assert.Equal(Loc.Current.T("Config.GuidedRefused", "192.168.56.10", "9000"), wizard.Status);
            answers = true;
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Assert.Equal(("ready", FeatureTone.Success), (wizard.Status, wizard.Tone));
            Assert.Equal((true, "192.168.56.10", "9000"), (page.Model.IsRemote, page.Model.Address, page.Model.Port));
            // Only the address that answered is kept for the next start.
            var saved = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(Path.Combine(ConfigCore.StateDirectory, "client.json")))!;
            Assert.Equal(("192.168.56.10", 9000), (saved.Address, saved.Port));
        }
        finally { window.Close(); File.Delete(Path.Combine(ConfigCore.StateDirectory, "client.json")); }
    });

    // Same computer, with the real MCP page: no preview, no elevation; the port is tested by a real listener.
    [Theory]
    [InlineData("started")]
    [InlineData("busy")]
    [InlineData("moved")]
    [InlineData("kept")]
    public void The_guided_local_start_uses_loopback_and_asks_windows_for_nothing(string scenario) => wpf.Run(() =>
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        if (scenario != "busy") listener.Stop();
        var window = Window(FakeProjectClient.Model(new FakeDialogService()), new FeaturePageFixtures.Environment());
        var autoStart = (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget);
        try
        {
            var page = Configuration(window);
            page.ConfirmNetwork = _ => throw new InvalidOperationException("A local service asks for no network permission.");
            page.DiscoverHosts = () => [];
            var owners = WindowsEnvironmentSources.Create();
            page.ReadPortOwners = owners.PortOwners;
            var log = new List<string>();
            string? running = scenario == "moved" ? "http://192.168.56.10:8765/" : scenario == "kept" ? "http://127.0.0.1:" + port + "/" : null;
            page.RunningPrefix = () => running;
            page.StopServiceOverride = () => { log.Add("stop"); running = null; return Task.CompletedTask; };
            if (scenario != "busy") page.StartServiceOverride = () =>
            {
                log.Add("start");
                running = page.Model.IsRemote ? "network" : "http://127.0.0.1:" + page.Model.Port + "/";
            };
            page.ProbeAttempts = 1; page.ProbeDelay = TimeSpan.Zero; page.ProbeService = (address, _) => address;
            page.Model.IsRemote = true; page.Model.Address = "10.1.1.1"; page.Model.Port = "7000";
            var wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.Service); WpfContext.Complete(wizard.ServiceCheck);
            wizard.Port = port.ToString(CultureInfo.InvariantCulture);
            wizard.AutoStart = true;
            Assert.Equal(new Settings.ServiceStartTarget(page.SelectedReleaseKey, "127.0.0.1", port), App.Settings.StartServiceTarget);
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Assert.Equal(scenario switch { "started" => "start", "moved" => "stop,start", _ => "" }, string.Join(",", log));
            if (scenario == "busy")
            {
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                Assert.Equal((Loc.Current.T("Config.PortBusy", port, self.ProcessName + " (PID " + self.Id + ")"), FeatureTone.Warning),
                    (wizard.Status, wizard.Tone));
                // The MCP page is as it was.
                Assert.Equal((true, "10.1.1.1", "7000"), (page.Model.IsRemote, page.Model.Address, page.Model.Port));
                return;
            }
            Assert.Equal((FeatureTone.Success, false, "10.1.1.1"), (wizard.Tone, page.Model.IsRemote, page.Model.Address));
            wizard.Next();
            Assert.Equal("http://127.0.0.1:" + port + "/mcp", wizard.ConnectUrl);
            WpfContext.Complete(wizard.ServiceCheck); WpfContext.Complete(wizard.EvidenceRefresh);
        }
        finally
        {
            window.Close(); File.Delete(Settings.UiSettings.FilePath);
            (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget) = autoStart;
        }
    });

    [Theory]
    [InlineData("first", true)]
    [InlineData("second", false)]
    [InlineData("configured", false)]
    [InlineData("unsaved", false)]
    public void The_notice_appears_once_and_not_for_an_existing_setup_or_an_unsaved_state(string scenario, bool shown) => wpf.Run(() =>
    {
        string config = Path.Combine(scratch, "config");
        Directory.CreateDirectory(config);
        var store = new SetupWizardStore(Path.Combine(config, "setup-wizard.json"));
        if (scenario == "second") store.Save(new(SetupWizardRole.None, SetupWizardStep.Path, false, false));
        if (scenario == "configured") File.WriteAllText(Path.Combine(config, "http-v21.json"), "{}");
        // A file in place of the directory makes every save fail.
        if (scenario == "unsaved")
        {
            File.WriteAllText(Path.Combine(scratch, "blocked"), "");
            store = new(Path.Combine(scratch, "blocked", "setup-wizard.json"));
        }
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        try
        {
            window.WizardStore = store; window.WizardConfigDirectory = config;
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment());
            window.ShowSetupWizardNotice(); WpfContext.Drain();
            var card = window.FindToastCard("setup-wizard");
            Assert.Equal(shown, card != null);
            Assert.Equal(scenario == "configured", window.Features.CheckPage.Wizard.Collapsed);
            if (card == null) return;
            UnifiedDesktopTests.ClickControl(card.Action); WpfContext.Drain();
            Assert.Equal(("Environment", true), (window.CurrentPage, window.Features.CheckPage.Wizard.Visible));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Settings_reopens_a_hidden_guide() => wpf.Run(() =>
    {
        var window = Window(FakeProjectClient.Model(new FakeDialogService()), new FeaturePageFixtures.Environment());
        try
        {
            window.Features.CheckPage.Wizard.Dismiss();
            window.OpenSettings();
            var settings = (Views.SettingsView)window.FindName("SettingsContent");
            UnifiedDesktopTests.ClickControl(settings.ReopenSetupGuide); WpfContext.Drain();
            Assert.Equal((false, "Environment", true), (window.SettingsOpen, window.CurrentPage, window.Features.CheckPage.Wizard.Visible));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(AppLanguage.English, "Light", 1200, 780)]
    [InlineData(AppLanguage.Chinese, "Light", 1200, 780)]
    [InlineData(AppLanguage.Chinese, "Dark", 1200, 780)]
    [InlineData(AppLanguage.Chinese, "Light", 1024, 640)]
    [InlineData(AppLanguage.Chinese, "HighContrast", 1200, 780)]
    public void The_guide_renders_every_role_and_its_failure_states(AppLanguage language, string theme, int width, int height)
        => wpf.RunWithLanguage(language, () =>
    {
        var themes = ThemeManager.Current;
        var previous = (themes.Theme, themes.HighContrastOverride);
        themes.HighContrastOverride = theme == "HighContrast"; themes.Theme = theme == "Dark" ? AppTheme.Dark : AppTheme.Light;
        using var trace = new BindingPathTests.BindingTrace();
        var environment = new FeaturePageFixtures.Environment();
        var window = Window(FakeProjectClient.Model(new FakeDialogService()), environment);
        try
        {
            var wizard = window.Features.CheckPage.Wizard;
            var shell = new SetupWizardTests.Shell { Found = [
                new("Ethernet0", "Intel(R) 82574L Gigabit Network Connection", NetworkInterfaceType.Ethernet, OperationalStatus.Up,
                    IPAddress.Parse("192.168.56.10"))] };
            wizard.Shell = shell;
            var host = WorkbenchRenderTests.CreateHost(window, width, height);
            var view = window.EnvironmentContent.SetupWizard;
            void Capture(string name)
            {
                // A detached render host is never "visible"; the guide is on screen here.
                wizard.PageVisible = true; wizard.RefreshAll();
                WpfContext.Complete(wizard.EvidenceRefresh); WpfContext.Complete(wizard.ServiceCheck);
                host.UpdateLayout(); WpfContext.Drain(); host.UpdateLayout();
                Assert.Equal(wizard.Title, view.StepTitle.Text);
                Assert.True(view.ActualWidth > 0 && view.WizardPanel.ActualWidth <= view.ActualWidth);
                Assert.All(Descendants<Button>(view).Where(b => b.Visibility == Visibility.Visible), b => Assert.NotEmpty(AutomationProperties.GetName(b)));
                // No text or input is cut off at the right edge.
                foreach (var element in Descendants<FrameworkElement>(view.WizardPanel)
                    .Where(e => e is TextBlock or TextBox or ComboBox or Button && e.ActualWidth > 0))
                    Assert.True(element.TranslatePoint(new Point(element.ActualWidth, 0), view.WizardPanel).X <= view.WizardPanel.ActualWidth + 1, name);
                if (System.Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is not { Length: > 0 } output) return;
                Directory.CreateDirectory(output);
                WorkbenchRenderTests.SaveRender(host, Path.Combine(output, $"guide-{name}-{language}-{theme}-{width}.png"), width, height);
            }
            wizard.PageVisible = true;
            wizard.LeaveOneClick();
            window.Navigate("Environment");
            Capture("0-question");

            wizard.ChooseRole(SetupWizardRole.SameComputer);
            var states = new Dictionary<string, string> { ["20"] = "installed" };
            environment.Findings = [
                new("installations", EnvironmentFindingStatus.Pass, "Pass") { ReleaseStates = states },
                new("membership", EnvironmentFindingStatus.Fail, "FixFailed", Loc.Current["Env.FixDeclined"]),
                new("openness-allowlist", EnvironmentFindingStatus.Fail, "Fail", "Windows Registry Editor Version 5.00")
                    { ReleaseStates = new Dictionary<string, string> { ["21"] = "missing" } }];
            environment.Replace(environment.Groups.ToArray()); WpfContext.Drain();
            window.Features.CollaborationPage.Release = "21";
            foreach (var step in wizard.Steps.Select(row => row.Step).Skip(1).ToArray()) { wizard.GoTo(step); Capture("1-same-" + step); }
            wizard.GoTo(SetupWizardStep.AllowList);
            shell.Attach = new(FirstAttachOutcome.Connected);
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Capture("1-same-AllowList-released");
            shell.Attach = new(FirstAttachOutcome.AccessDenied);
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Capture("1-same-AllowList-denied");
            shell.Local = new(false, Loc.Current.T("Config.PortBusy", 8765, "nginx (PID 4321)"));
            wizard.GoTo(SetupWizardStep.Service);
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Capture("1-same-Service-port-used");
            shell.Local = new(true, Loc.Current.T("Config.RemoteReady", "4.6.0")); shell.ServiceEndpoint = "http://127.0.0.1:8765/mcp";
            wizard.AutoStart = true;
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Capture("1-same-Service-running");
            shell.Evidence = new("a", "claude-code", SetupWizardTests.Now, SetupWizardTests.Now.AddSeconds(2), null, null);
            wizard.GoTo(SetupWizardStep.Connect);
            Capture("1-same-Connect-tools-listed");
            Assert.Equal(Loc.Current["Config.CopyAddress"], view.CopyConnectUrl.Content);
            Assert.True(view.CopyConnectUrl.IsEnabled && view.CopyConnectUrl.Focusable && view.CopyConnectUrl.IsTabStop);
            Assert.Equal(Visibility.Collapsed, view.ConnectUrlCopied.Visibility);
            view.CopyConnectUrl.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); WpfContext.Drain();
            Assert.Equal((wizard.ConnectUrl, Visibility.Visible), (shell.Copied, view.ConnectUrlCopied.Visibility));
            Assert.True(view.ConnectUrlText.ExtentWidth <= view.ConnectUrlText.ViewportWidth + 1, "The address is cut off.");
            Capture("1-same-Connect-copied");
            shell.ApprovalEnabled = false;
            wizard.GoTo(SetupWizardStep.Service);
            Assert.Equal(Loc.Current["Config.LocalExposureOpen"], wizard.LocalExposure);
            Capture("1-same-Service-approval-off");
            shell.ApprovalEnabled = true;
            Assert.Equal(Loc.Current.T("Config.StatusConnected", "claude-code"), view.ConnectionEvidence.StatusLine.Text);
            shell.ServiceEndpoint = "";

            wizard.ChooseRole(SetupWizardRole.VirtualMachine);
            wizard.GoTo(SetupWizardStep.Deployment);
            Capture("2-vm-Deployment");
            shell.Setup = new(false, Loc.Current.T("Config.GuidedPortUsed", 8765, "nginx"), "0.0.0.0:8765 PID=4321 nginx");
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Capture("2-vm-Deployment-port-used");
            shell.Found = [new("VMware Network Adapter VMnet1", "VMware Virtual Ethernet Adapter for VMnet1", NetworkInterfaceType.Ethernet,
                OperationalStatus.Up, IPAddress.Parse("192.168.56.1")), new("Ethernet", "Realtek PCIe GbE Family Controller",
                NetworkInterfaceType.Ethernet, OperationalStatus.Up,
                IPAddress.Parse("192.168.1.20"))];
            wizard.GoTo(SetupWizardStep.Path); wizard.GoTo(SetupWizardStep.Deployment);
            Capture("2-vm-Deployment-looks-like-host");
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.AllowList);
            shell.SessionJoined = true;
            Capture("1-same-AllowList-joined-session");
            shell.SessionJoined = false;
            wizard.ChooseRole(SetupWizardRole.Sample);
            Capture("4-sample-but-tia-installed");
            wizard.ChooseRole(SetupWizardRole.VirtualMachine);
            shell.ServiceEndpoint = "http://192.168.56.10:8765/mcp";
            wizard.GoTo(SetupWizardStep.Finish);
            Capture("2-vm-Finish-open-steps");
            shell.HoldsTia = true;
            Capture("2-vm-Finish-holds-tia");
            shell.HoldsTia = false;
            var passed = environment.Groups.ToArray();
            environment.Findings = [new("installations", EnvironmentFindingStatus.Pass, "Pass")
                    { ReleaseStates = new Dictionary<string, string> { ["21"] = "installed" } },
                new("openness-allowlist", EnvironmentFindingStatus.Pass, "Pass") { ReleaseStates = new Dictionary<string, string> { ["21"] = "match" } }];
            environment.Replace([new(LocalizedText.Literal("TIA Portal"), new[] { "framework", "membership", "tia-process-user" }.Select(id =>
                new EnvironmentCheck(id, CheckStatus.Pass, EnvironmentCheckCatalogue.Name(id), LocalizedText.Key("Env.Passed"), LocalizedText.Empty,
                    LocalizedText.Empty)).ToArray())]); WpfContext.Drain();
            Capture("2-vm-Finish-configured");
            environment.Replace(passed); WpfContext.Drain();

            wizard.ChooseRole(SetupWizardRole.Host);
            wizard.GoTo(SetupWizardStep.Endpoint);
            wizard.EndpointText = "http://192.168.56.10:8765/mcp";
            shell.Probe = new(false, Loc.Current.T("Config.GuidedUnreachable", "192.168.56.10", "8765"));
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Capture("3-host-Endpoint-unreachable");
            shell.Probe = new(true, Loc.Current.T("Config.RemoteReady", "4.6.0"));
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Capture("3-host-Endpoint");
            wizard.GoTo(SetupWizardStep.Connect);
            Capture("3-host-Connect");

            wizard.ChooseRole(SetupWizardRole.Sample);
            Capture("4-sample");
            Assert.True(string.IsNullOrWhiteSpace(trace.Text), trace.Text);
        }
        finally { window.Close(); (themes.Theme, themes.HighContrastOverride) = previous; }
    });

    private static MainWindow Window(MainViewModel model, IEnvironmentCheckService environment)
    {
        var window = new MainWindow(model, false, FeaturePageFixtures.Approvals(false));
        window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), environment);
        window.Navigate("Environment");
        window.Features.CheckPage.Wizard.PageVisible = true;
        return window;
    }

    // The real MCP page over a fixture bundle and TIA installation, so its own validation runs.
    private ConfigurationView Configuration(MainWindow window)
    {
        SetupWizardTests.Bundle(scratch);
        File.WriteAllText(Path.Combine(scratch, "manifest", "delivery.json"), "{\"release\":\"4.5.0\"}");
        window.EnsureConfiguration(false, scratch);
        var page = window.Configuration!;
        string release = page.SelectedReleaseKey, api = Path.Combine(scratch, "TIA", TiaVersionCatalog.Get(release).ApiAssembly);
        Directory.CreateDirectory(Path.GetDirectoryName(api)!);
        File.WriteAllText(api, "fixture");
        page.Model.TiaPath = Path.Combine(scratch, "TIA");
        page.ReadPortOwners = _ => [];
        page.RunElevated = _ => throw new InvalidOperationException("This test must not elevate.");
        return page;
    }

    // A page's last check can still be reading the simulated installation.
    public void Dispose() => TiaMcp.Tests.Shared.TestPaths.DeleteDirectoryBestEffort(scratch);

    private sealed class Card(string name, string description, NetworkInterfaceType type, params string[] addresses) : NetworkInterface
    {
        internal Card(string name, string description, params string[] addresses) : this(name, description, NetworkInterfaceType.Ethernet, addresses) { }
        internal IEnumerable<IPAddress> Addresses => addresses.Select(IPAddress.Parse);
        public override string Name => name;
        public override string Description => description;
        public override NetworkInterfaceType NetworkInterfaceType => type;
        public override OperationalStatus OperationalStatus => OperationalStatus.Up;
    }
}
