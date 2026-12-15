using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Security;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Versioning;
using TiaOpenness.Core;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using Xunit;
using static TiaOpenness.Gui.Tests.WorkbenchRenderFeaturePagesTests;

namespace TiaOpenness.Gui.Tests;

// WIZ-3: the setup guide on the Environment page. No test elevates: confirmations, repairs and the network helper are injected.
[Collection(WpfCollection.Name)]
public sealed class SetupWizardTests(WpfContext wpf) : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "setup wizard 中文 " + Guid.NewGuid().ToString("N"));
    private string StatePath => Path.Combine(scratch, "data", "config", "setup-wizard.json");

    [Fact]
    public void Steps_navigate_and_the_place_survives_a_restart() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using (var pages = Pages(environment))
        {
            var wizard = Wizard(pages, new Shell());
            Assert.True(wizard.Load());
            Assert.Equal(SetupWizardStep.Path, wizard.Step);
            wizard.Back();
            Assert.Equal(SetupWizardStep.Path, wizard.Step);
            for (int i = 0; i < 20; i++) wizard.Next();
            Assert.Equal(SetupWizardStep.FirstConnection, wizard.Step);
            wizard.GoTo(SetupWizardStep.Framework);
            Assert.Equal(SetupWizardStep.Framework, wizard.SelectedStep!.Step);
            Assert.Equal("4.8.09032", wizard.Status);
            wizard.Dismiss();
        }
        using var reopened = Pages(environment);
        var next = Wizard(reopened, new Shell());
        Assert.False(next.Load());
        Assert.Equal((SetupWizardStep.Framework, true), (next.Step, next.Collapsed));
        next.Reopen();
        Assert.True(next.Visible);
        File.WriteAllText(StatePath, "{ damaged");
        Assert.Null(new SetupWizardStore(StatePath).Load());
    });

    [Fact]
    public void Without_tia_the_first_step_opens_the_sample_and_with_tia_it_does_not() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        environment.Replace(Groups("installations", CheckStatus.Fail));
        using var pages = Pages(environment);
        var shell = new Shell();
        var wizard = Wizard(pages, shell);
        wizard.Load();
        Assert.Equal(SetupWizardAction.OpenSample, wizard.PrimaryAction);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(["sample"], shell.Log);

        environment.Replace(Groups("installations", CheckStatus.Pass)); WpfContext.Drain();
        Assert.False(wizard.CanPrimary);
        WpfContext.Complete(wizard.Execute(SetupWizardAction.OpenSample));
        Assert.Equal(["sample"], shell.Log);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Joining_the_group_shows_the_exact_change_before_the_fix_runs(bool accepted) => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var shell = new Shell { Accept = accepted };
        var wizard = Wizard(pages, shell);
        wizard.CurrentUser = () => @"PLANT\engineer";
        shell.OnConfirm = () => Assert.Null(environment.FixedId);
        wizard.GoTo(SetupWizardStep.Membership);
        Assert.True(wizard.CanPrimary);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Contains(@"net localgroup ""Siemens TIA Openness"" ""PLANT\engineer"" /add", shell.Message);
        Assert.Equal(accepted ? "membership" : null, environment.FixedId);
    });

    [Fact]
    public void A_new_logon_is_kept_and_the_wizard_resumes_at_the_group_step() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using (var pages = Pages(environment))
        {
            var wizard = Wizard(pages, new Shell());
            wizard.Load();
            environment.Findings = [new("membership", EnvironmentFindingStatus.Fail, "NewLogon", "")];
            environment.Replace(Groups("membership", CheckStatus.Fail)); WpfContext.Drain();
            Assert.Equal(SetupWizardStep.Membership, wizard.Step);
            Assert.Equal(Loc.Current["Env.WizardSignOut"], wizard.Status);
            Assert.False(wizard.HasPrimary);
        }
        // After sign-out and sign-in the membership passes.
        var signedIn = new FeaturePageFixtures.Environment();
        using var next = Pages(signedIn);
        var resumed = Wizard(next, new Shell());
        Assert.False(resumed.Load());
        Assert.Equal(SetupWizardStep.Membership, resumed.Step);
        signedIn.Replace(Groups("membership", CheckStatus.Pass)); WpfContext.Drain();
        Assert.Equal(FeatureTone.Success, resumed.Tone);
        Assert.False(new SetupWizardStore(StatePath).Load()!.AwaitingLogon);
    });

    [Fact]
    public void The_offline_demo_disables_every_step_that_changes_something() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment { CanFix = false };
        using var pages = Pages(environment);
        var shell = new Shell();
        var wizard = Wizard(pages, shell);
        wizard.VirtualMachine = true;
        foreach (var step in Enum.GetValues<SetupWizardStep>().Where(step => step != SetupWizardStep.FirstConnection))
        {
            wizard.GoTo(step);
            Assert.False(wizard.CanPrimary, step.ToString());
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        }
        Assert.Empty(shell.Log);
        Assert.Null(environment.FixedId);
    });

    [Fact]
    public void The_access_step_attaches_first_and_copies_the_unredacted_registry_text() => wpf.Run(() =>
    {
        const string reg = "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\X]\r\n\"Path\"=\"C:\\\\Users\\\\me\\\\w.exe\"";
        var environment = new FeaturePageFixtures.Environment {
            Findings = [new("openness-allowlist", EnvironmentFindingStatus.Fail, "Fail", "worker missing\r\n" + reg)] };
        using var pages = Pages(environment);
        var shell = new Shell();
        var wizard = Wizard(pages, shell);
        wizard.GoTo(SetupWizardStep.AllowList);
        Assert.Equal((SetupWizardAction.AttachTia, SetupWizardAction.CopyReg), (wizard.PrimaryAction, wizard.SecondaryAction));
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        Assert.Equal(["attach", "copy"], shell.Log);
        Assert.Equal(reg, shell.Copied);
    });

    [Fact]
    public void The_vm_step_selects_the_only_host_only_address_and_shows_the_probe_and_url() => wpf.Run(() =>
    {
        var lan = Adapter("Ethernet", "192.168.1.20");
        var host = Adapter("VMnet1", "192.168.56.10");
        var shell = new Shell { Found = [lan, host, Adapter("Work VPN", "10.0.0.2")] };
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var wizard = Wizard(pages, shell);
        wizard.GoTo(SetupWizardStep.Deployment);
        Assert.Equal(FeatureTone.Success, wizard.Tone);
        Assert.False(wizard.HasPrimary);
        wizard.VirtualMachine = true;
        Assert.Equal(["192.168.56.10", "192.168.1.20"], wizard.Addresses.Select(a => a.Address));
        Assert.Equal("192.168.56.10", wizard.SelectedAddress!.Address);
        Assert.Contains("VMnet1", wizard.AddressNote);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(["remote 192.168.56.10"], shell.Log);
        Assert.Equal("service ready", wizard.Status);
        Assert.Equal("http://192.168.56.10:8765/mcp", wizard.Endpoint);

        // Another address was not probed; its result does not carry over.
        wizard.SelectedAddress = wizard.Addresses[1];
        Assert.False(wizard.HasEndpoint);
        // A recheck reads the adapters again and keeps the user's choice.
        environment.Complete(environment.Groups); WpfContext.Drain();
        Assert.Equal("192.168.1.20", wizard.SelectedAddress.Address);

        // Two recommended networks: the user chooses. None: the note explains how to add one.
        shell.Found = [host, Adapter("Host-Only 2", "192.168.57.10")];
        wizard.SameMachine = true; wizard.VirtualMachine = true;
        Assert.Equal(2, wizard.Addresses.Count);
        Assert.Equal(Loc.Current["Env.WizardChooseAddress"], wizard.AddressNote);
        shell.Found = [];
        wizard.SameMachine = true; wizard.VirtualMachine = true;
        Assert.Null(wizard.SelectedAddress);
        Assert.Equal(Loc.Current["Env.WizardNoHostOnly"], wizard.AddressNote);
        Assert.False(wizard.CanPrimary);
    });

    [Fact]
    public void A_remote_client_write_records_the_hash_and_undo_restores_everything_it_created() => wpf.Run(() =>
    {
        string state = Path.Combine(scratch, "state"), connection = Path.Combine(state, "client.json");
        var profile = new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "home", "new", "client", "mcp.json"), "");
        Bundle();
        Directory.CreateDirectory(Path.Combine(scratch, "home"));
        var store = new FirstConnectStore(Path.Combine(scratch, "first-connect.json"));
        foreach (string? before in new[] { null, "{ \"Address\": \"192.168.56.99\", \"Port\": 1 }\r\n" })
        {
            Directory.CreateDirectory(state);
            if (before != null) File.WriteAllText(connection, before);
            var writer = ClientConfigurationWriter.Prepare([profile], true, "192.168.56.10", 8765, scratch, "21", "", state);
            Assert.False(writer.CanUndo);
            var result = writer.Apply(_ => { });
            Assert.Empty(result.Errors);
            writer.Record(store, Now);
            string? written = result.Applied.Single().WrittenSha256;
            Assert.NotNull(written);
            Assert.Equal(written, store.Load()[FirstConnectStore.Key(profile)].WrittenSha256);
            Assert.Contains("192.168.56.10", File.ReadAllText(connection));
            Assert.True(writer.CanUndo);
            Assert.Empty(writer.Undo());
            writer.Record(store, Now);
            Assert.Null(store.Load()[FirstConnectStore.Key(profile)].WrittenSha256);
            Assert.False(writer.CanUndo);
            Assert.False(Directory.Exists(Path.Combine(scratch, "home", "new")));
            Assert.True(Directory.Exists(Path.Combine(scratch, "home")));
            if (before == null) Assert.False(File.Exists(connection)); else Assert.Equal(before, File.ReadAllText(connection));
        }
    });

    [Fact]
    public void Undo_keeps_a_changed_connection_file_and_a_directory_that_is_in_use() => wpf.Run(() =>
    {
        string state = Path.Combine(scratch, "state"), connection = Path.Combine(state, "client.json");
        var profile = new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "home", "mcp.json"), "");
        Bundle();
        var writer = ClientConfigurationWriter.Prepare([profile], true, "192.168.56.10", 8765, scratch, "21", "", state);
        writer.Apply(_ => { });
        File.AppendAllText(connection, " ");
        File.WriteAllText(Path.Combine(scratch, "home", "other.txt"), "keep");
        Assert.Equal([Loc.Current.T("Config.UndoChangedSince", connection)], writer.Undo());
        Assert.EndsWith(" ", File.ReadAllText(connection));
        Assert.False(File.Exists(profile.Path));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(scratch, "home", "other.txt")));
    });

    [Fact]
    public void The_client_step_writes_the_chosen_client_and_offers_undo() => wpf.Run(() =>
    {
        Bundle();
        var profile = new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "mcp.json"), "");
        var store = new FirstConnectStore(Path.Combine(scratch, "first-connect.json"));
        var shell = new Shell { Cards = [profile] };
        shell.Write = (profiles, remote) =>
        {
            var writer = ClientConfigurationWriter.Prepare(profiles, remote, "192.168.56.10", 8765, scratch, "21", "", Path.Combine(scratch, "state"));
            writer.Apply(_ => { }); writer.Record(store, Now);
            return writer;
        };
        shell.Undo = writer => { Assert.Empty(writer.Undo()); writer.Record(store, Now); };
        using var pages = Pages(new FeaturePageFixtures.Environment());
        var wizard = Wizard(pages, shell);
        wizard.FirstConnect = store;
        wizard.VirtualMachine = true;
        wizard.GoTo(SetupWizardStep.Client);
        Assert.Same(profile, wizard.SelectedClient);
        Assert.Equal(FeatureTone.Unchecked, wizard.Tone);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(FeatureTone.Success, wizard.Tone);
        Assert.Equal(SetupWizardAction.UndoClient, wizard.SecondaryAction);
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        Assert.False(File.Exists(profile.Path));
        Assert.Equal(FeatureTone.Unchecked, wizard.Tone);
        Assert.False(wizard.HasSecondary);
        // Cancelling the confirmation writes nothing.
        shell.Write = (_, _) => null;
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal((false, false), (wizard.HasActionResult, wizard.HasSecondary));
    });

    [Fact]
    public void First_connection_rows_show_confirmed_unconfirmed_and_failed_stages() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var wizard = Wizard(pages, new Shell());
        var cards = ConfiguredClients(wizard);
        wizard.Sessions = () => [Snapshot("a", "claude-code")];
        File.AppendAllText(cards[1].Path, " ");
        wizard.GoTo(SetupWizardStep.FirstConnection);
        WpfContext.Complete(wizard.FirstConnectionRefresh);
        var claude = wizard.ClientRows.Single(row => row.Client == "Claude Code");
        Assert.Equal([FeatureTone.Success, FeatureTone.Success, FeatureTone.Success, FeatureTone.Success, FeatureTone.Unchecked],
            claude.Stages.Select(stage => stage.Tone));
        Assert.Equal((Loc.Current["Env.WizardConfirmed"], Loc.Current["Env.WizardUnconfirmed"]), (claude.Stages[0].Status, claude.Stages[4].Status));
        Assert.True(claude.Unverified);
        Assert.Equal(Loc.Current["Env.WizardNextRunReadOnlyQuery"], claude.NextStep);
        var codex = wizard.ClientRows.Single(row => row.Client == "Codex CLI");
        Assert.Equal((Loc.Current["Env.WizardFailed"], FeatureTone.Warning), (codex.Stages[0].Status, codex.Stages[0].Tone));
        Assert.False(codex.Unverified);
        Assert.Equal(Loc.Current["Env.WizardNextRewriteConfig"], codex.NextStep);

        // A recheck evaluates again.
        wizard.Sessions = () => [];
        environment.Complete(environment.Groups); WpfContext.Drain();
        WpfContext.Complete(wizard.FirstConnectionRefresh);
        Assert.All(wizard.ClientRows, row => Assert.Equal(Loc.Current["Env.WizardUnconfirmed"], row.Stages[2].Status));
    });

    [Fact]
    public void Every_next_step_has_its_own_text_and_the_suggested_prompt_ends_with_a_read_only_query() => wpf.Run(() =>
    {
        var texts = Enum.GetValues<FirstConnectNextStep>().Where(step => step != FirstConnectNextStep.None)
            .Select(SetupWizardViewModel.NextStepText).ToArray();
        Assert.Equal(texts.Length, texts.Distinct().Count());
        Assert.Equal("", SetupWizardViewModel.NextStepText(FirstConnectNextStep.None));
        Assert.Equal("READ", ToolTaxonomy.OperationOf("GetOpennessWorkerStatus", null).Operation);
        foreach (var prompt in new[] { Strings.English["Env.WizardPrompt"], Strings.Chinese["Env.WizardPrompt"] })
        {
            Assert.Contains("GetEnvironmentDiagnostics", prompt);
            Assert.Contains("GetOpennessWorkerStatus", prompt);
        }
    });

    [Fact]
    public void The_notice_appears_on_the_first_launch_only_and_opens_the_guide() => wpf.Run(() =>
    {
        for (int launch = 0; launch < 2; launch++)
        {
            var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
            try
            {
                window.WizardStore = new SetupWizardStore(StatePath);
                window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment());
                window.ShowSetupWizardNotice(); WpfContext.Drain();
                var card = window.FindToastCard("setup-wizard");
                if (launch == 1) { Assert.Null(card); continue; }
                Assert.NotNull(card);
                UnifiedDesktopTests.ClickControl(card.Action); WpfContext.Drain();
                Assert.Equal("Environment", window.CurrentPage);
                Assert.True(window.Features.CheckPage.Wizard.Visible);
            }
            finally { window.Close(); }
        }
    });

    [Fact]
    public void Settings_reopens_a_hidden_guide() => wpf.Run(() =>
    {
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        try
        {
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment());
            window.Features.CheckPage.Wizard.Dismiss();
            window.OpenSettings();
            var settings = (Views.SettingsView)window.FindName("SettingsContent");
            UnifiedDesktopTests.ClickControl(settings.ReopenSetupGuide); WpfContext.Drain();
            Assert.Equal((false, "Environment", true), (window.SettingsOpen, window.CurrentPage, window.Features.CheckPage.Wizard.Visible));
        }
        finally { window.Close(); }
    });

    // The guided sequence on the MCP page: preview, elevated helper, service start, probe. A refused preview or a failed helper stops it.
    [Theory]
    [InlineData(false, 0, "preview")]
    [InlineData(true, 1, "preview,elevate")]
    [InlineData(true, 0, "preview,elevate,start,probe 192.168.56.10:8765")]
    public void The_guided_vm_setup_previews_the_change_then_elevates_starts_and_probes(bool accepted, int exitCode, string expected) => wpf.Run(() =>
    {
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        try
        {
            window.ShowConfiguration(false);
            var page = window.Configuration!;
            var log = new List<string>();
            page.ConfirmNetwork = message =>
            {
                Assert.Contains("http://192.168.56.10:8765/", message);
                Assert.Contains("TIA-MCP-192.168.56.10-8765", message);
                log.Add("preview"); return accepted;
            };
            page.RunElevated = info => { Assert.Equal("runas", info.Verb); log.Add("elevate"); return Task.FromResult(exitCode); };
            page.StartServiceOverride = () => log.Add("start");
            page.ProbeService = (address, port) => { log.Add("probe " + address + ":" + port); return "ready"; };
            var run = page.RunGuidedRemoteSetup("192.168.56.10");
            WpfContext.Complete(run);
            Assert.Equal(expected, string.Join(",", log));
            Assert.Equal(expected.Contains("probe", StringComparison.Ordinal) ? "ready" : null, run.Result);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Chinese)]
    public void The_guide_renders_every_step(AppLanguage language) => wpf.Run(() =>
    {
        var previous = Loc.Current.Language;
        Loc.Current.Language = language;
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        try
        {
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment());
            var wizard = window.Features.CheckPage.Wizard;
            wizard.Shell = new Shell { Found = [Adapter("VMnet1", "192.168.56.10")], Cards = ClientProfiles.Catalogue() };
            ConfiguredClients(wizard);
            wizard.Sessions = () => [Snapshot("a", "claude-code")];
            wizard.VirtualMachine = true;
            window.Navigate("Environment");
            var host = Detach(window); Layout(host);
            var view = window.EnvironmentContent.SetupWizard;
            foreach (var step in Enum.GetValues<SetupWizardStep>())
            {
                wizard.GoTo(step);
                WpfContext.Complete(wizard.FirstConnectionRefresh);
                if (step == SetupWizardStep.Deployment) WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
                Layout(host);
                Assert.Equal(wizard.Title, view.StepTitle.Text);
                Assert.Equal(wizard.HasPrimary ? Visibility.Visible : Visibility.Collapsed, view.PrimaryButton.Visibility);
                Assert.Equal((int)step - 1, view.StepList.SelectedIndex);
                Assert.True(view.ActualWidth > 0 && view.WizardPanel.ActualWidth <= view.ActualWidth);
                Assert.All(Descendants<Button>(view).Where(b => b.Visibility == Visibility.Visible), b => Assert.NotEmpty(AutomationProperties.GetName(b)));
                if (System.Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is { Length: > 0 } output)
                {
                    Directory.CreateDirectory(output);
                    WorkbenchRenderTests.SaveRender(host, Path.Combine(output, "setup-wizard-" + (int)step + "-" + language + ".png"));
                }
            }
            Assert.Equal(2, view.ClientRows.Items.Count);
        }
        finally { window.Close(); Loc.Current.Language = previous; }
    });

    // Two written client files under the scratch folder: Claude Code and Codex.
    private ClientProfile[] ConfiguredClients(SetupWizardViewModel wizard)
    {
        Bundle();
        var cards = new[] { new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "claude.json"), ""),
            new ClientProfile("codex", "Codex", Path.Combine(scratch, "codex.toml"), "") };
        var store = new FirstConnectStore(Path.Combine(scratch, "first-connect.json"));
        var writer = ClientConfigurationWriter.Prepare(cards, true, "192.168.56.10", 8765, scratch, "21", "", Path.Combine(scratch, "state"));
        Assert.Empty(writer.Apply(_ => { }).Errors);
        writer.Record(store, Now);
        wizard.FirstConnect = store; wizard.Cards = () => cards; wizard.Calls = () => []; wizard.Now = () => Now;
        return cards;
    }

    private static FeaturePagesViewModel Pages(FeaturePageFixtures.Environment environment) => new(FeaturePageFixtures.Approvals(),
        new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), environment, new FeaturePageFixtures.Diagnostics(), () => Now);

    private SetupWizardViewModel Wizard(FeaturePagesViewModel pages, Shell shell)
    {
        var wizard = pages.CheckPage.Wizard;
        wizard.Shell = shell; wizard.Store = new SetupWizardStore(StatePath);
        wizard.FirstConnect = new FirstConnectStore(Path.Combine(scratch, "first-connect.json"));
        wizard.Cards = () => []; wizard.Sessions = () => []; wizard.Calls = () => [];
        return wizard;
    }

    private static IReadOnlyList<EnvironmentGroup> Groups(string id, CheckStatus status) =>
        [new(LocalizedText.Literal("TIA Portal"), [new(id, status, LocalizedText.Literal(id), LocalizedText.Literal("result"), LocalizedText.Empty,
            LocalizedText.Empty) { CanRepair = true }])];

    private static AdapterAddress Adapter(string name, string address) =>
        new(name, name, NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse(address));

    private static JsonObject Snapshot(string session, string client) => new() {
        ["sessionKey"] = Guid.NewGuid().ToString("N"), ["createdUtc"] = Now.AddMinutes(1).ToString("O"), ["owner"] = "mcp", ["endReason"] = null,
        ["participants"] = new JsonObject { ["mcpClient"] = client, ["mcpClientVerified"] = false,
            ["mcpSessionHash"] = ActorScope.SessionHash(session), ["toolsListedUtc"] = Now.AddMinutes(2).ToString("O") } };

    private void Bundle()
    {
        Put("manifest/package-manifest.json");
        foreach (var release in TiaVersionCatalog.Runnable) Put("runtime/v" + release.Key + "/" + BundleLayout.GetProduct(release.Key).Executable);
    }

    private void Put(string relative)
    {
        string path = Path.Combine(scratch, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
    }

    public void Dispose() { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }

    private sealed class Shell : ISetupWizardShell
    {
        internal List<string> Log { get; } = [];
        internal bool Accept = true;
        internal Action? OnConfirm;
        internal string Message = "", Copied = "";
        internal IReadOnlyList<AdapterAddress> Found = [];
        internal IReadOnlyList<ClientProfile> Cards = [];
        internal Func<IReadOnlyList<ClientProfile>, bool, ClientConfigurationWriter?> Write = (_, _) => null;
        internal Action<ClientConfigurationWriter> Undo = _ => { };
        public string RemoteEndpoint { get; private set; } = "";
        public bool Confirm(string message, string title) { OnConfirm?.Invoke(); Message = message; return Accept; }
        public Task OpenSampleAsync() { Log.Add("sample"); return Task.CompletedTask; }
        public void Navigate(string page) => Log.Add("page " + page);
        public Task AttachProcessAsync() { Log.Add("attach"); return Task.CompletedTask; }
        public Task<string?> RunRemoteSetupAsync(string address)
        { Log.Add("remote " + address); RemoteEndpoint = "http://" + address + ":8765/mcp"; return Task.FromResult<string?>("service ready"); }
        public IReadOnlyList<ClientProfile> ClientCards => Cards;
        public ClientConfigurationWriter? WriteClients(IReadOnlyList<ClientProfile> profiles, bool remote) => Write(profiles, remote);
        public void UndoClients(ClientConfigurationWriter writer) => Undo(writer);
        public IReadOnlyList<AdapterAddress> Addresses() => Found;
        public void Copy(string text) { Log.Add("copy"); Copied = text; }
    }
}

// Keyboard focus needs a shown window; registered in TimeSensitiveTests.
[Collection(WpfCollection.Name)]
public sealed class SetupWizardFocusTests(WpfContext wpf)
{
    [Fact]
    public void Arrow_keys_keep_focus_in_the_stepper_and_a_recheck_moves_it_to_the_step_title() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        try
        {
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), environment);
            window.Navigate("Environment");
            WpfContext.ShowWindow(window); WpfContext.Drain();
            var view = window.EnvironmentContent.SetupWizard;
            var wizard = window.Features.CheckPage.Wizard;
            var first = (ListBoxItem)view.StepList.ItemContainerGenerator.ContainerFromIndex(0);
            first.Focus();
            var source = PresentationSource.FromVisual(first)!;
            first.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Right) { RoutedEvent = Keyboard.KeyDownEvent });
            WpfContext.Drain();
            Assert.Equal(SetupWizardStep.Release, wizard.Step);
            Assert.Same(view.StepList.ItemContainerGenerator.ContainerFromIndex(1), FocusManager.GetFocusedElement(window));

            view.NextButton.Focus();
            UnifiedDesktopTests.ClickControl(view.NextButton); WpfContext.Drain();
            Assert.Equal(SetupWizardStep.Framework, wizard.Step);
            Assert.Same(view.StepTitle, FocusManager.GetFocusedElement(window));

            view.StepRecheck.Focus();
            int checks = environment.RecheckCount;
            UnifiedDesktopTests.ClickControl(view.StepRecheck);
            Assert.Equal(checks + 1, environment.RecheckCount);
            environment.Complete(environment.Groups); WpfContext.Drain();
            Assert.Same(view.StepTitle, FocusManager.GetFocusedElement(window));

            UnifiedDesktopTests.ClickControl(view.DismissButton); WpfContext.Drain();
            Assert.Same(view.ReopenButton, FocusManager.GetFocusedElement(window));
            UnifiedDesktopTests.ClickControl(view.ReopenButton); WpfContext.Drain();
            Assert.Same(view.StepTitle, FocusManager.GetFocusedElement(window));
        }
        finally { window.Close(); }
    });
}
