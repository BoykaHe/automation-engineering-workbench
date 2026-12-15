using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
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
using DoctorReport = TiaOpenness.Contracts.Models.DoctorReport;

namespace TiaOpenness.Gui.Tests;

// WIZ-3: the setup guide's own logic with a fake window. SetupWizardFlowTests runs the real window, session and network flows.
[Collection(WpfCollection.Name)]
public sealed class SetupWizardTests(WpfContext wpf) : IDisposable
{
    internal static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "setup wizard 中文 " + Guid.NewGuid().ToString("N"));
    private string StatePath => Path.Combine(scratch, "data", "config", "setup-wizard.json");

    [Theory]
    [InlineData(SetupWizardRole.SameComputer, "Path,Release,Framework,Membership,TiaUser,AllowList,Service,Connect")]
    [InlineData(SetupWizardRole.VirtualMachine, "Path,Release,Framework,Membership,TiaUser,AllowList,Deployment,Finish")]
    [InlineData(SetupWizardRole.Host, "Path,Endpoint,Connect")]
    [InlineData(SetupWizardRole.Sample, "Path")]
    public void A_role_shows_only_its_own_steps_and_survives_a_restart(SetupWizardRole role, string steps) => wpf.Run(() =>
    {
        using (var pages = Pages(new()))
        {
            var wizard = Wizard(pages, new Shell());
            Assert.True(wizard.Load());
            // Nothing is selected or ticked before the user answers.
            Assert.Equal(SetupWizardRole.None, wizard.Role);
            Assert.DoesNotContain(wizard.Roles, row => row.Selected);
            Assert.Equal((SetupWizardStep.Path, FeatureTone.Unchecked), (Assert.Single(wizard.Steps).Step, wizard.Tone));
            Assert.False(wizard.CanPrimary);
            wizard.ChooseRole(role);
            Assert.Equal(steps, string.Join(",", wizard.Steps.Select(row => row.Step)));
            Assert.True(wizard.CanPrimary);
            for (int i = 0; i < 20; i++) wizard.Next();
            Assert.Equal(wizard.Steps[^1].Step, wizard.Step);
            wizard.Dismiss();
        }
        using var reopened = Pages(new());
        var next = Wizard(reopened, new Shell());
        Assert.False(next.Load());
        Assert.Equal((role, true), (next.Role, next.Collapsed));
        Assert.Equal(next.Steps[^1].Step, next.Step);
    });

    [Fact]
    public void An_older_damaged_or_contradictory_state_file_asks_the_role_again() => wpf.Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        var store = new SetupWizardStore(StatePath);
        File.WriteAllText(StatePath, """{"version":1,"step":"Deployment","dismissed":true,"awaitingLogon":true,"deployment":"vm"}""");
        Assert.Equal(new SetupWizardState(SetupWizardRole.None, SetupWizardStep.Path, true, false), store.Load());
        File.WriteAllText(StatePath, """{"version":2,"role":"Host","step":"Deployment","dismissed":false}""");
        Assert.Equal(new SetupWizardState(SetupWizardRole.None, SetupWizardStep.Path, false, false), store.Load());
        // The steps that wrote client files are gone. The guide continues where the service or the address comes first, so nothing is skipped.
        foreach (string step in new[] { "Client", "FirstConnection" })
        {
            File.WriteAllText(StatePath, "{\"version\":2,\"role\":\"SameComputer\",\"step\":\"" + step + "\",\"dismissed\":true}");
            Assert.Equal(new SetupWizardState(SetupWizardRole.SameComputer, SetupWizardStep.Service, true, false), store.Load());
            File.WriteAllText(StatePath, "{\"version\":2,\"role\":\"Host\",\"step\":\"" + step + "\",\"dismissed\":false}");
            Assert.Equal(new SetupWizardState(SetupWizardRole.Host, SetupWizardStep.Endpoint, false, false), store.Load());
        }
        File.WriteAllText(StatePath, "{ damaged");
        Assert.Null(store.Load());
    });

    [Fact]
    public void The_sample_role_opens_the_sample_and_the_other_roles_continue() => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var shell = new Shell();
        var wizard = Wizard(pages, shell);
        wizard.ChooseRole(SetupWizardRole.Sample);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(["sample"], shell.Log);
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(SetupWizardStep.Release, wizard.Step);
    });

    [Fact]
    public void The_release_and_access_steps_are_judged_by_the_selected_release_only() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment { Findings = [
            new("installations", EnvironmentFindingStatus.Pass, "Pass", "V20 and V21") { ReleaseStates = States(("20", "installed"), ("21", "installed")) },
            new("openness-allowlist", EnvironmentFindingStatus.Fail, "Fail", "") { ReleaseStates = States(("20", "missing"), ("21", "match")) }] };
        using var pages = Pages(environment);
        var wizard = Wizard(pages, new Shell());
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        foreach (var (release, access, installed) in new[] { ("21", FeatureTone.Success, true), ("20", FeatureTone.Warning, true),
            ("19", FeatureTone.Unchecked, false) })
        {
            pages.CollaborationPage.Release = release;
            string name = TiaVersionCatalog.Get(release).DisplayName;
            wizard.GoTo(SetupWizardStep.Release);
            Assert.Contains(name, wizard.Status);
            Assert.Equal(installed ? FeatureTone.Success : FeatureTone.Warning, wizard.Tone);
            wizard.GoTo(SetupWizardStep.AllowList);
            Assert.Contains(name, wizard.Status);
            Assert.Equal(access, wizard.Tone);
        }
    });

    [Fact]
    public void A_stopped_TIA_does_not_complete_the_account_step() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment { Findings = [new("tia-process-user", EnvironmentFindingStatus.Info, "NotRunning")] };
        environment.Replace(Groups("tia-process-user", CheckStatus.Pass));
        using var pages = Pages(environment);
        var wizard = Wizard(pages, new Shell());
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.TiaUser);
        Assert.Equal((FeatureTone.Unchecked, Loc.Current["Env.WizardStepOpen"]), (wizard.Tone, wizard.ToneText));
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
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.CurrentUser = () => @"PLANT\engineer";
        shell.OnConfirm = () => Assert.Null(environment.FixedId);
        wizard.GoTo(SetupWizardStep.Membership);
        Assert.True(wizard.CanPrimary);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Contains(@"net localgroup ""Siemens TIA Openness"" ""PLANT\engineer"" /add", shell.Message);
        Assert.Contains(Loc.Current["Config.AskAdministrator"], shell.Message);
        Assert.Equal(accepted ? "membership" : null, environment.FixedId);
        if (!accepted) Assert.Equal(Loc.Current["Env.WizardCancelled"], wizard.ActionResult);
    });

    // The real environment service with a scripted doctor: a declined UAC prompt ends with its reason and no "running" message.
    [Fact]
    public void A_declined_group_fix_shows_the_reason_and_can_be_repeated() => wpf.Run(() =>
    {
        Bundle(scratch);
        var sources = new EnvironmentProbeSources { Doctor = () => GroupMissing(), ListedGroupMember = () => false };
        var service = new EnvironmentCheckService(() => new EnvironmentCheckContext { BundleRoot = scratch, ReleaseKey = "21", DataRoot = scratch },
            () => sources, (_, _) => new DoctorRun(1, """{"ready":false,"group":{"ok":false,"outcome":"ElevationDeclined"},"report":[]}""", ""), true);
        WpfContext.Complete(Recheck(service));
        using var pages = new FeaturePagesViewModel(FeaturePageFixtures.Approvals(), new FeaturePageFixtures.Journal(),
            new FeaturePageFixtures.Audit(), service, new FeaturePageFixtures.Diagnostics(), () => Now);
        var wizard = Wizard(pages, new Shell());
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.Membership);
        Assert.Equal(SetupWizardAction.JoinGroup, wizard.PrimaryAction);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        WpfContext.Complete(service.Completion); WpfContext.Drain();
        Assert.Contains(Loc.Current["Env.FixDeclined"], wizard.Guidance);
        Assert.False(wizard.HasActionResult);
        Assert.True(wizard.CanPrimary);
    });

    [Fact]
    public void A_new_logon_is_kept_and_a_membership_still_missing_after_it_offers_the_join_again() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using (var pages = Pages(environment))
        {
            var wizard = Wizard(pages, new Shell());
            wizard.ChooseRole(SetupWizardRole.VirtualMachine);
            environment.Findings = [new("membership", EnvironmentFindingStatus.Fail, "NewLogon")];
            environment.Replace(Groups("membership", CheckStatus.Fail)); WpfContext.Drain();
            Assert.Equal(SetupWizardStep.Membership, wizard.Step);
            Assert.Equal(Loc.Current["Env.WizardSignOut"], wizard.Status);
            Assert.False(wizard.HasPrimary);
        }
        foreach (bool joined in new[] { false, true })
        {
            new SetupWizardStore(StatePath).Save(new(SetupWizardRole.VirtualMachine, SetupWizardStep.Membership, false, true));
            var signedIn = new FeaturePageFixtures.Environment();
            using var next = Pages(signedIn);
            var resumed = Wizard(next, new Shell());
            Assert.False(resumed.Load());
            Assert.Equal(SetupWizardStep.Membership, resumed.Step);
            signedIn.Findings = [new("membership", joined ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, joined ? "Pass" : "Fail")];
            signedIn.Replace(Groups("membership", joined ? CheckStatus.Pass : CheckStatus.Fail)); WpfContext.Drain();
            Assert.False(new SetupWizardStore(StatePath).Load()!.AwaitingLogon);
            Assert.Equal(joined ? FeatureTone.Success : FeatureTone.Warning, resumed.Tone);
            Assert.Equal(!joined, resumed.HasPrimary);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_offline_demo_and_the_sample_disable_every_step_that_connects_or_changes_something(bool sample) => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment { CanFix = sample };
        using var pages = Pages(environment);
        var shell = new Shell { SampleMode = sample, Found = [Adapter("Ethernet0", "192.168.56.10")] };
        var wizard = Wizard(pages, shell);
        foreach (var role in new[] { SetupWizardRole.SameComputer, SetupWizardRole.VirtualMachine, SetupWizardRole.Host })
        {
            wizard.ChooseRole(role);
            wizard.EndpointText = "192.168.56.10";
            foreach (var step in wizard.Steps.Select(row => row.Step)
                .Where(step => step is not (SetupWizardStep.Path or SetupWizardStep.Connect)).ToArray())
            {
                wizard.GoTo(step);
                wizard.AutoStart = true;
                Assert.False(wizard.CanPrimary, step.ToString());
                WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            }
        }
        wizard.JoinGroup();
        Assert.Empty(shell.Log);
        Assert.Equal(Loc.Current[sample ? "Env.WizardSampleBlocked" : "Session.OfflineDemo"], wizard.BlockedNote);
        if (sample) Assert.Null(environment.FixedId);
    });

    [Fact]
    public void The_access_step_copies_the_unredacted_registry_text() => wpf.Run(() =>
    {
        const string reg = "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\X]\r\n\"Path\"=\"C:\\\\Users\\\\me\\\\w.exe\"";
        var environment = new FeaturePageFixtures.Environment {
            Findings = [new("openness-allowlist", EnvironmentFindingStatus.Fail, "Fail", "worker missing\r\n" + reg)] };
        using var pages = Pages(environment);
        var shell = new Shell();
        var wizard = Wizard(pages, shell);
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.AllowList);
        Assert.Equal(SetupWizardAction.CopyReg, wizard.SecondaryAction);
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        Assert.Equal(reg, shell.Copied);
    });

    [Fact]
    public void A_setup_result_belongs_to_its_address_and_port_and_failures_stay_in_the_step() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var shell = new Shell { Found = [Adapter("Ethernet0", "192.168.56.10"), Adapter("Ethernet1", "10.0.0.5")] };
        var wizard = Wizard(pages, shell);
        wizard.ChooseRole(SetupWizardRole.VirtualMachine);
        wizard.GoTo(SetupWizardStep.Deployment);
        // Two addresses: the user compares them with the host's.
        Assert.Null(wizard.SelectedAddress);
        Assert.False(wizard.CanPrimary);
        Assert.Equal(Loc.Current["Env.WizardChooseAddress"], wizard.AddressNote);
        wizard.SelectedAddress = wizard.Addresses[0];
        shell.Setup = new(false, "port in use");
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(("port in use", FeatureTone.Warning), (wizard.Status, wizard.Tone));
        wizard.Port = "9000";
        Assert.Equal((Loc.Current["Env.WizardVmPending"], FeatureTone.Unchecked), (wizard.Status, wizard.Tone));
        shell.Setup = new(true, "ready"); shell.ServiceEndpoint = "http://192.168.56.10:9000/mcp";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(["remote 192.168.56.10:8765", "remote 192.168.56.10:9000"], shell.Log);
        Assert.Equal(FeatureTone.Success, wizard.Tone);
        environment.Complete(environment.Groups); WpfContext.Drain();
        Assert.Equal("192.168.56.10", wizard.SelectedAddress.Address);
        wizard.Next(); WpfContext.Complete(wizard.ServiceCheck);
        Assert.Equal((SetupWizardStep.Finish, true), (wizard.Step, wizard.ShowServiceUrl));
        Assert.True(wizard.CanCopyAddress);
        WpfContext.Complete(wizard.Execute(SetupWizardAction.CopyEndpoint));
        Assert.Equal("http://192.168.56.10:9000/mcp", shell.Copied);
        Assert.True(wizard.AddressCopied);
    });

    [Theory]
    [InlineData("http://192.168.56.10:8765/mcp", "192.168.56.10", "8765")]
    [InlineData(" 192.168.56.10:9000 ", "192.168.56.10", "9000")]
    [InlineData("192.168.56.10", "192.168.56.10", "8765")]
    [InlineData("https://192.168.56.10/mcp", null, null)]
    [InlineData("http://example.com:8765/mcp", null, null)]
    [InlineData("192.168.56.10:99999", null, null)]
    [InlineData("999.1.1.1", null, null)]
    public void The_host_accepts_the_service_url_or_its_address(string text, string? address, string? port)
        => Assert.Equal(address == null ? null : (address, port!), SetupWizardViewModel.ParseEndpoint(text));

    [Fact]
    public void The_host_copies_only_an_address_that_answered_and_never_configures_this_computer() => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var shell = new Shell();
        var wizard = Wizard(pages, shell);
        wizard.ChooseRole(SetupWizardRole.Host);
        wizard.GoTo(SetupWizardStep.Endpoint);
        wizard.EndpointText = "https://nonsense";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal((Loc.Current["Env.WizardEndpointInvalid"], FeatureTone.Warning), (wizard.Status, wizard.Tone));
        wizard.EndpointText = "http://192.168.56.10:8765/mcp";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(FeatureTone.Success, wizard.Tone);
        wizard.Next();
        Assert.Equal((SetupWizardStep.Connect, "http://192.168.56.10:8765/mcp", true), (wizard.Step, wizard.ConnectUrl, wizard.Configured));
        Assert.Equal((true, false), (wizard.CanCopyAddress, wizard.AddressCopied));
        WpfContext.Complete(wizard.Execute(SetupWizardAction.CopyEndpoint));
        Assert.Equal(("http://192.168.56.10:8765/mcp", true), (shell.Copied, wizard.AddressCopied));
        // What the client does with TIA Portal is visible in the virtual machine only.
        Assert.Equal((true, false, false), (wizard.HostEvidence, wizard.ShowConnections, wizard.EvidenceVisible));
        Assert.Equal(["probe 192.168.56.10:8765"], shell.Log);

        // An edited address must be tested again; a failed test does not count.
        shell.Copied = "";
        wizard.EndpointText = "http://192.168.56.10:9000/mcp";
        Assert.Equal((false, false, false, Loc.Current["Env.WizardConnectNeedsTest"]),
            (wizard.CanCopyAddress, wizard.AddressCopied, wizard.HasConnectUrl, wizard.Status));
        shell.Probe = new(false, "refused");
        wizard.GoTo(SetupWizardStep.Endpoint);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        wizard.GoTo(SetupWizardStep.Connect);
        WpfContext.Complete(wizard.Execute(SetupWizardAction.CopyEndpoint));
        Assert.Equal(("", false), (shell.Copied, wizard.Configured));
        shell.Probe = new(true, "answered");
        wizard.GoTo(SetupWizardStep.Endpoint);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        wizard.GoTo(SetupWizardStep.Connect);
        Assert.True(wizard.CanCopyAddress);
        WpfContext.Complete(wizard.Execute(SetupWizardAction.CopyEndpoint));
        Assert.Equal("http://192.168.56.10:9000/mcp", shell.Copied);
        Assert.True(wizard.AddressCopied);
    });

    // TIA Portal and the AI client on one computer: start on 127.0.0.1, ask about autostart, copy the address, then wait for real evidence.
    [Fact]
    public void On_one_computer_the_guide_starts_the_local_service_and_waits_for_a_read_from_TIA() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment { Findings = [
            new("installations", EnvironmentFindingStatus.Pass, "Pass") { ReleaseStates = States(("21", "installed")) },
            new("openness-allowlist", EnvironmentFindingStatus.Pass, "Pass") { ReleaseStates = States(("21", "match")) }] };
        environment.Replace([.. Groups("framework", CheckStatus.Pass), .. Groups("membership", CheckStatus.Pass),
            .. Groups("tia-process-user", CheckStatus.Pass)]);
        using var pages = Pages(environment);
        pages.CollaborationPage.Release = "21";
        var shell = new Shell { SavedService = ("127.0.0.1", "9100"), Local = new(false, "port in use", "PID 1") };
        var wizard = Wizard(pages, shell);
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.Service);
        // The port of a service set up before is proposed; the question names exactly what would start.
        Assert.Equal(("9100", Loc.Current.T("Env.WizardAutoStart", "V21 · 127.0.0.1:9100")), (wizard.Port, wizard.AutoStartQuestion));
        Assert.False(wizard.AutoStart);
        wizard.AutoStart = true;
        Assert.Equal(["autostart True 9100"], shell.Log);
        Assert.True(wizard.AutoStart);
        wizard.Port = "9200";
        // Another port is another choice; nothing is taken over silently.
        Assert.False(wizard.AutoStart);
        wizard.Port = "none"; Assert.False(wizard.CanAutoStart);
        wizard.Port = "9200";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(("port in use", "PID 1", FeatureTone.Warning), (wizard.Status, wizard.StatusDetail, wizard.Tone));
        shell.Local = new(true, "ready"); shell.ServiceEndpoint = "http://127.0.0.1:9200/mcp";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal((FeatureTone.Success, "local 9200"), (wizard.Tone, shell.Log[^1]));

        wizard.Next(); WpfContext.Complete(wizard.ServiceCheck); WpfContext.Complete(wizard.EvidenceRefresh);
        Assert.Equal((SetupWizardStep.Connect, "http://127.0.0.1:9200/mcp", true), (wizard.Step, wizard.ConnectUrl, wizard.ShowConnections));
        WpfContext.Complete(wizard.Execute(SetupWizardAction.CopyEndpoint));
        Assert.Equal("http://127.0.0.1:9200/mcp", shell.Copied);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(wizard.Prompt, shell.Copied);
        // A session and a tool list are not enough.
        shell.Evidence = (new("a", "claude-code", Now, Now, null, null));
        wizard.RefreshEvidence(); WpfContext.Complete(wizard.EvidenceRefresh);
        Assert.Equal((false, FeatureTone.Unchecked), (wizard.Configured, wizard.Tone));
        shell.Evidence = (new("a", "claude-code", Now, Now, Read(), null));
        wizard.RefreshEvidence(); WpfContext.Complete(wizard.EvidenceRefresh);
        Assert.Equal((true, Loc.Current["Env.WizardConfigured"], FeatureTone.Success), (wizard.Configured, wizard.Status, wizard.Tone));
        // Nothing of it is stored.
        Assert.Equal(["setup-wizard.json"], Directory.GetFiles(Path.GetDirectoryName(StatePath)!).Select(file => Path.GetFileName(file)!));
    });

    // A service of the other kind does not complete this guide: the host cannot reach 127.0.0.1, and a local client needs no network address.
    [Theory]
    [InlineData(SetupWizardRole.SameComputer, SetupWizardStep.Service, "http://192.168.56.10:8765/mcp", "Env.WizardServiceOnNetwork")]
    [InlineData(SetupWizardRole.VirtualMachine, SetupWizardStep.Deployment, "http://127.0.0.1:8765/mcp", "Env.WizardVmPending")]
    public void A_service_on_the_wrong_kind_of_address_is_no_progress(SetupWizardRole role, SetupWizardStep step, string endpoint, string status)
        => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var wizard = Wizard(pages, new Shell { ServiceEndpoint = endpoint });
        wizard.ChooseRole(role);
        wizard.GoTo(step); WpfContext.Complete(wizard.ServiceCheck);
        Assert.Equal((Loc.Current[status], FeatureTone.Unchecked), (wizard.Status, wizard.Tone));
        wizard.Next(); WpfContext.Complete(wizard.ServiceCheck);
        Assert.Equal((false, false, false), (wizard.ShowConnections, wizard.ShowServiceUrl, wizard.HasConnectUrl));
        WpfContext.Complete(wizard.Execute(SetupWizardAction.CopyEndpoint));
        Assert.Equal("", ((Shell)wizard.Shell!).Copied);
    });

    [Fact]
    public void The_last_page_lists_every_open_step_and_calls_only_a_complete_answering_setup_configured() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment { Findings = [
            new("installations", EnvironmentFindingStatus.Pass, "Pass") { ReleaseStates = States(("21", "installed")) },
            new("openness-allowlist", EnvironmentFindingStatus.Fail, "Fail") { ReleaseStates = States(("21", "missing")) }] };
        environment.Replace([.. Groups("framework", CheckStatus.Pass), .. Groups("membership", CheckStatus.Pass),
            .. Groups("tia-process-user", CheckStatus.Pass)]);
        using var pages = Pages(environment);
        pages.CollaborationPage.Release = "21";
        var shell = new Shell { ServiceEndpoint = "http://192.168.56.10:8765/mcp", Answer = new(false, "no answer", "socket 10061") };
        var wizard = Wizard(pages, shell);
        wizard.ChooseRole(SetupWizardRole.VirtualMachine);
        wizard.GoTo(SetupWizardStep.Finish); WpfContext.Complete(wizard.ServiceCheck);
        Assert.Equal([SetupWizardStep.AllowList, SetupWizardStep.Deployment], wizard.OpenSteps.Select(row => row.Step));
        Assert.Equal((false, "no answer", "socket 10061", false), (wizard.Configured, wizard.Status, wizard.StatusDetail, wizard.ShowServiceUrl));
        // The service answers now, but one step is still open.
        shell.Answer = new(true, "answered");
        environment.Complete(environment.Groups); WpfContext.Drain(); WpfContext.Complete(wizard.ServiceCheck);
        Assert.Equal(SetupWizardStep.AllowList, Assert.Single(wizard.OpenSteps).Step);
        Assert.Equal((false, true), (wizard.Configured, wizard.ShowServiceUrl));
        Assert.NotEqual(FeatureTone.Success, wizard.Tone);
        environment.Findings = [environment.Findings[0],
            new("openness-allowlist", EnvironmentFindingStatus.Pass, "Pass") { ReleaseStates = States(("21", "match")) }];
        environment.Complete(environment.Groups); WpfContext.Drain(); WpfContext.Complete(wizard.ServiceCheck);
        Assert.Equal((true, Loc.Current["Env.WizardConfiguredVm"], FeatureTone.Success), (wizard.Configured, wizard.Status, wizard.Tone));
        Assert.False(wizard.HasOpenSteps);

        // A TIA Portal this Workbench still holds keeps the AI client out.
        Assert.False(wizard.HoldsTia);
        shell.HoldsTia = true; wizard.RefreshAll();
        Assert.True(wizard.HoldsTia);
        WpfContext.Complete(wizard.Execute(SetupWizardAction.DisconnectTia));
        Assert.Contains("disconnect", shell.Log);
        Assert.False(wizard.HoldsTia);
    });

    [Fact]
    public void A_role_change_keeps_a_sign_out_that_is_still_due() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var wizard = Wizard(pages, new Shell());
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        environment.Findings = [new("membership", EnvironmentFindingStatus.Fail, "NewLogon")];
        environment.Replace(Groups("membership", CheckStatus.Fail)); WpfContext.Drain();
        foreach (var role in new[] { SetupWizardRole.Host, SetupWizardRole.VirtualMachine })
        {
            wizard.ChooseRole(role);
            Assert.True(new SetupWizardStore(StatePath).Load()!.AwaitingLogon);
        }
        wizard.GoTo(SetupWizardStep.Membership);
        Assert.Equal((Loc.Current["Env.WizardSignOut"], false), (wizard.Status, wizard.HasPrimary));
        environment.Findings = [new("membership", EnvironmentFindingStatus.Fail, "Fail")];
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.Membership);
        Assert.True(wizard.HasPrimary);
    });

    // A slow connection: the user opens another step, comes back, or chooses another role before it ends.
    [Fact]
    public void A_late_result_shows_only_on_its_own_step_and_not_after_a_role_change() => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var shell = new Shell();
        var wizard = Wizard(pages, shell);
        foreach (bool changeRole in new[] { false, true })
        {
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.AllowList);
            shell.Pending = new();
            var run = wizard.Execute(wizard.PrimaryAction);
            if (changeRole) wizard.ChooseRole(SetupWizardRole.VirtualMachine); else wizard.GoTo(SetupWizardStep.Service);
            shell.Pending.SetResult(new(FirstAttachOutcome.AccessDenied));
            WpfContext.Complete(run);
            Assert.False(wizard.HasActionResult);
            wizard.GoTo(SetupWizardStep.AllowList);
            Assert.Equal(changeRole ? "" : Loc.Current["Env.WizardAttachDenied"], wizard.ActionResult);
        }
    });

    [Theory]
    [InlineData(null, "Env.WizardReleaseUnknown")]
    [InlineData(false, "Env.WizardStillHeld")]
    public void An_unconfirmed_release_is_never_called_free(bool? released, string key) => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var shell = new Shell();
        var wizard = Wizard(pages, shell);
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.AllowList);
        foreach (var outcome in new[] { FirstAttachOutcome.Connected, FirstAttachOutcome.Failed })
        {
            shell.Attach = new(outcome, Released: released);
            WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
            Assert.EndsWith(Loc.Current[key], wizard.ActionResult);
            Assert.DoesNotContain(Loc.Current["Env.WizardAttachConnected"], wizard.ActionResult);
        }
    });

    // What is found on the computer counts more than the answer to the first question.
    [Theory]
    [InlineData(SetupWizardRole.Sample, true, false, "membership,framework", "Env.WizardConflictTia")]
    [InlineData(SetupWizardRole.Host, true, false, "membership,framework", "Env.WizardConflictTia")]
    [InlineData(SetupWizardRole.Host, false, true, "port,url,firewall", "Env.WizardConflictService")]
    [InlineData(SetupWizardRole.Host, true, true, "membership,framework,port,url,firewall", "Env.WizardConflictBoth")]
    [InlineData(SetupWizardRole.Sample, false, true, "", "")]
    public void Hidden_checks_come_back_when_the_computer_contradicts_the_role(SetupWizardRole role, bool tia, bool service, string shown, string reason)
        => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var page = pages.CheckPage;
        Wizard(pages, new Shell());
        page.Wizard.ChooseRole(role);
        Assert.Equal((5, false), (page.NotNeededChecks.Count, page.Wizard.HasRoleConflict));
        environment.Findings = [new("installations", tia ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, tia ? "Pass" : "Fail"),
            new("port", EnvironmentFindingStatus.Pass, service ? "OwnService" : "Pass")];
        environment.Complete(environment.Groups); WpfContext.Drain();
        string[] expected = shown.Split(',', StringSplitOptions.RemoveEmptyEntries), ids = ["membership", "framework", "port", "url", "firewall"];
        Assert.Equal(ids.Except(expected), page.NotNeededChecks.Select(row => row.Check.Id));
        Assert.Equal(expected.Count(id => id is "membership" or "url" or "firewall"), page.EnvironmentAttentionCount);
        Assert.Equal(reason.Length == 0 ? "" : Loc.Current[reason], page.Wizard.RoleConflict);
        if (reason.Length == 0) return;
        page.Wizard.Dismiss();
        page.Wizard.AskRoleAgain();
        Assert.Equal((true, SetupWizardStep.Path, role), (page.Wizard.Visible, page.Wizard.Step, page.Wizard.Role));
        page.Wizard.ChooseRole(SetupWizardRole.SameComputer);
        Assert.Equal((false, 3), (page.Wizard.HasRoleConflict, page.EnvironmentAttentionCount));
    });

    // The host runs only the AI client: the TIA, group and network checks stay readable but are no task and no count.
    [Theory]
    [InlineData(SetupWizardRole.None, true)]
    [InlineData(SetupWizardRole.SameComputer, true)]
    [InlineData(SetupWizardRole.VirtualMachine, true)]
    [InlineData(SetupWizardRole.Host, false)]
    [InlineData(SetupWizardRole.Sample, false)]
    public void Checks_a_role_does_not_need_are_not_counted(SetupWizardRole role, bool counted) => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var page = pages.CheckPage;
        Wizard(pages, new Shell());
        int before = page.EnvironmentAttentionCount;
        Assert.Equal(3, before);
        page.Wizard.ChooseRole(role);
        Assert.Equal(counted ? 3 : 0, page.EnvironmentAttentionCount);
        Assert.Equal(counted ? ["membership", "url", "firewall"] : [], page.FailedChecks.Select(row => row.Check.Id));
        Assert.Equal(!counted, page.HasNotNeededChecks);
        if (counted) return;
        Assert.False(page.EnvironmentNeedsAction);
        Assert.Equal(["membership", "framework", "port", "url", "firewall"], page.NotNeededChecks.Select(row => row.Check.Id));
        Assert.All(page.NotNeededChecks, row =>
        {
            Assert.Equal((Loc.Current["Env.NotNeeded"], false, false, false), (row.Result, row.HasFix, row.Warning, row.Passed));
            Assert.Equal((row.Check.Detail.Resolve(), true), (row.Detail, row.ShowManual));
        });
        Assert.DoesNotContain(page.PassedChecks.Concat(page.PendingChecks).Concat(page.AttentionChecks), row => row.NotNeeded);
        Assert.Equal(page.EnvironmentCheckCount, page.EnvironmentPassedCount + page.EnvironmentPendingCount);
        page.Wizard.ChooseRole(SetupWizardRole.SameComputer);
        Assert.Equal(before, page.EnvironmentAttentionCount);
    });

    [Fact]
    public void Evidence_is_read_only_while_the_step_is_on_screen() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var wizard = Wizard(pages, new Shell());
        var shell = (Shell)wizard.Shell!;
        shell.ServiceEndpoint = "http://127.0.0.1:8765/mcp";
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.RefreshEvidence();
        Assert.Equal(0, shell.EvidenceReads);
        wizard.GoTo(SetupWizardStep.Connect);
        WpfContext.Complete(wizard.ServiceCheck); WpfContext.Complete(wizard.EvidenceRefresh);
        int reads = shell.EvidenceReads;
        Assert.True(reads > 0);
        wizard.PageVisible = false;
        wizard.RefreshEvidence(); environment.Complete(environment.Groups); WpfContext.Drain();
        Assert.Equal(reads, shell.EvidenceReads);
        wizard.PageVisible = true; WpfContext.Complete(wizard.EvidenceRefresh);
        Assert.Equal(reads + 1, shell.EvidenceReads);
        wizard.Dismiss();
        wizard.RefreshEvidence(); environment.Complete(environment.Groups); WpfContext.Drain();
        Assert.Equal(reads + 1, shell.EvidenceReads);
    });

    // Host registrations as the host writes them: only a running process with the registered identity counts.
    [Fact]
    public void Session_snapshots_of_an_ended_or_replaced_process_are_ignored()
    {
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        string hosts = Path.Combine(scratch, "run", "hosts");
        Directory.CreateDirectory(hosts);
        void Register(string name, int pid, long ticks) => File.WriteAllText(Path.Combine(hosts, name + ".json"), new JsonObject {
            ["version"] = 1, ["userSid"] = LocalPipeSecurity.CurrentSid, ["pid"] = pid, ["startTicks"] = ticks, ["imagePath"] = current.MainModule!.FileName,
            ["sessions"] = new JsonArray(new JsonObject { ["sessionKey"] = name }) }.ToJsonString());
        long started = current.StartTime.ToUniversalTime().Ticks;
        Register("running", Environment.ProcessId, started);
        Register("replaced", Environment.ProcessId, started - 1);
        Register("ended", int.MaxValue - 7, started);
        File.WriteAllText(Path.Combine(hosts, "broken.json"), "{");
        Assert.Equal("running", (string?)Assert.Single(new HostLifecycleService(scratch, "1.0").SessionSnapshots())["sessionKey"]);
    }

    [Fact]
    public void The_suggested_prompt_ends_with_a_read_through_TIA() => wpf.Run(() =>
    {
        Assert.True(ServiceConnectionReader.ReadsTia("GetProjectInfo"));
        foreach (var prompt in new[] { Strings.English["Env.WizardPrompt"], Strings.Chinese["Env.WizardPrompt"] })
        {
            Assert.Contains("GetEnvironmentDiagnostics", prompt);
            Assert.True(prompt.IndexOf("GetProjectInfo", StringComparison.Ordinal) > prompt.IndexOf("TIA Portal", StringComparison.Ordinal));
        }
    });

    // WindowsFirewallRuleTests pins the rule itself: every network profile, local subnet only.
    [Fact]
    public void The_exposure_text_names_what_the_firewall_rule_and_the_service_allow()
    {
        foreach (string word in new[] { "password", "not encrypted", "other virtual", "domain, private and public", "local subnet" })
            Assert.Contains(word, Strings.English["Config.NetworkExposure"]);
        foreach (string word in new[] { "没有密码", "不加密", "其他虚拟机", "域、专用和公用", "本地子网" })
            Assert.Contains(word, Strings.Chinese["Config.NetworkExposure"]);
    }

    // Who reaches the local address, and how an entry that starts its own service is recognised.
    [Fact]
    public void The_local_exposure_and_the_old_entry_are_spelled_out()
    {
        foreach (string word in new[] { "Every program", "every user", "approval", "reading does not" })
            Assert.Contains(word, Strings.English["Config.LocalExposure"]);
        foreach (string word in new[] { "所有程序", "用户", "审批", "读取不需要审批" }) Assert.Contains(word, Strings.Chinese["Config.LocalExposure"]);
        foreach (var text in new[] { Strings.English["Env.WizardOldEntry"], Strings.Chinese["Env.WizardOldEntry"] })
            foreach (string mark in new[] { "TiaMcp.FoundationHost.exe", "--relay", "STDIO" }) Assert.Contains(mark, text);
    }

    private static JournalCall Read()
    {
        string directory = Directory.CreateTempSubdirectory("wizard-journal").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "calls-1.jsonl"), Call(1, "GetProjectInfo", "a", Now) + "\n");
            using var reader = new CallJournalReader(directory, live: false);
            return Assert.Single(reader.Calls);
        }
        finally { Directory.Delete(directory, true); }
    }

    internal static string Call(int id, string tool, string session, DateTimeOffset time, string result = "{}") => System.Text.Json.JsonSerializer.Serialize(new
    {
        callProjection = 1, phase = "AFTER", id = "call-" + id, requestId = "request-" + id, tool, mcpProcessId = 1, host = "foundation",
        releaseKey = "21", utc = time.ToString("O"), startedUtc = time.ToString("O"), ok = true, isWrite = false, outcome = "succeeded",
        execution = "read-only", completeness = "complete", arguments = "{}", result, actor = "mcp", mcpSession = ActorScope.SessionHash(session)
    });

    private static Task Recheck(EnvironmentCheckService service) { service.Recheck(); return service.Completion; }

    private static DoctorReport GroupMissing()
    {
        var report = new DoctorReport();
        report.Checks.Add(new() { Id = "TIA-GROUP", Title = "group", Status = TiaOpenness.Contracts.Models.CheckStatus.Fail, Detail = "not a member" });
        return report;
    }

    private static Dictionary<string, string> States(params (string Release, string State)[] states) => states.ToDictionary(s => s.Release, s => s.State);

    private static FeaturePagesViewModel Pages(FeaturePageFixtures.Environment environment) => new(FeaturePageFixtures.Approvals(),
        new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), environment, new FeaturePageFixtures.Diagnostics(), () => Now);

    private SetupWizardViewModel Wizard(FeaturePagesViewModel pages, Shell shell)
    {
        var wizard = pages.CheckPage.Wizard;
        wizard.Shell = shell; wizard.Store = new SetupWizardStore(StatePath);
        return wizard;
    }

    private static IReadOnlyList<EnvironmentGroup> Groups(string id, CheckStatus status) =>
        [new(LocalizedText.Literal("TIA Portal"), [new(id, status, LocalizedText.Literal(id), LocalizedText.Literal("result"), LocalizedText.Empty,
            LocalizedText.Empty) { CanRepair = true }])];

    private static AdapterAddress Adapter(string name, string address) =>
        new(name, "Intel(R) 82574L Gigabit Network Connection", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse(address));

    internal static void Bundle(string scratch)
    {
        void Put(string relative)
        {
            string path = Path.Combine(scratch, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
        }
        Put("manifest/package-manifest.json");
        foreach (var release in TiaVersionCatalog.Runnable) Put("runtime/v" + release.Key + "/" + BundleLayout.GetProduct(release.Key).Executable);
    }

    // A page's last check can still be reading the simulated installation.
    public void Dispose() => TiaMcp.Tests.Shared.TestPaths.DeleteDirectoryBestEffort(scratch);

    internal sealed class Shell : ISetupWizardShell
    {
        internal List<string> Log { get; } = [];
        internal bool Accept = true;
        internal Action? OnConfirm;
        internal string Message = "", Copied = "";
        internal IReadOnlyList<AdapterAddress> Found = [];
        internal FirstAttachResult Attach = new(FirstAttachOutcome.Connected);
        internal GuidedSetupResult Setup = new(true, "ready"), Probe = new(true, "answered");
        internal GuidedSetupResult Local = new(true, "ready");
        internal ServiceConnection? Evidence;
        internal int EvidenceReads;
        private (string, int)? autoStart;
        public bool ApprovalEnabled { get; set; } = true;
        public bool SampleMode { get; init; }
        public string ServiceEndpoint { get; set; } = "";
        internal GuidedSetupResult Answer = new(true, "answered");
        public bool HoldsTia { get; set; }
        public bool SessionJoined { get; set; }
        public void DetachSession() { Log.Add("detach"); SessionJoined = false; }
        internal TaskCompletionSource<FirstAttachResult>? Pending;
        public Task DisconnectTiaAsync() { Log.Add("disconnect"); HoldsTia = false; return Task.CompletedTask; }
        public Task<GuidedSetupResult> ProbeServiceAsync() => Task.FromResult(Answer);
        public (string Address, string Port) SavedEndpoint => ("", "");
        public (string Address, string Port)? SavedService { get; set; }
        public bool Confirm(string message, string title) { OnConfirm?.Invoke(); Message = message; return Accept; }
        public Task OpenSampleAsync() { Log.Add("sample"); return Task.CompletedTask; }
        public void Navigate(string page) => Log.Add("page " + page);
        public Task<FirstAttachResult> AttachProcessAsync() 
        { Log.Add("attach"); return Pending?.Task ?? Task.FromResult(Attach); }
        public Task<GuidedSetupResult> RunRemoteSetupAsync(string address, string port)
        { Log.Add("remote " + address + ":" + port); return Task.FromResult(Setup); }
        public Task<GuidedSetupResult> ProbeRemoteAsync(string address, string port)
        { Log.Add("probe " + address + ":" + port); return Task.FromResult(Probe); }
        public Task<GuidedSetupResult> StartLocalServiceAsync(string port) { Log.Add("local " + port); return Task.FromResult(Local); }
        public bool AutoStarts(string release, int port) => autoStart == (release, port);
        public void SetAutoStart(bool start, int port) { Log.Add("autostart " + start + " " + port); autoStart = start ? ("21", port) : null; }
        public ServiceConnectionsViewModel Connections { get; } = new() { Now = () => Now };
        public Task RefreshConnectionsAsync()
        {
            EvidenceReads++;
            Connections.Show(Answer.Ready, Answer.Message, Evidence == null ? [] : [Evidence]);
            return Task.CompletedTask;
        }
        public IReadOnlyList<AdapterAddress> Addresses() => Found;
        public void Copy(string text) => Copied = text;
        internal Action<string>? OnSelectRelease;
        public void SelectRelease(string key) { Log.Add("release " + key); OnSelectRelease?.Invoke(key); }
        public bool ShowTiaWindow() { Log.Add("show tia"); return true; }
        public Task<NetworkPermission> ReadNetworkPermissionAsync(string address, string port) => Task.FromResult<NetworkPermission>(new(true, true));
        public void OpenConnectionGuide() => Log.Add("connection guide");
    }
}

// Keyboard focus needs a shown window; registered in TimeSensitiveTests.
[Collection(WpfCollection.Name)]
public sealed class InstallFolderFocusTests(WpfContext wpf)
{
    [Fact]
    public void Enter_in_the_folder_field_returns_the_focus_to_its_button() => wpf.Run(() =>
    {
        string scratch = Path.Combine(Path.GetTempPath(), "folder focus " + Guid.NewGuid().ToString("N"));
        var window = new MainWindow(ProjectPageTestSupport.Model(connected: false, release: "20"), false);
        try
        {
            SetupWizardTests.Bundle(scratch);
            File.WriteAllText(Path.Combine(scratch, "manifest", "delivery.json"), "{\"release\":\"4.6.0\"}");
            window.ShowConfiguration(false, scratch);
            WpfContext.ShowWindow(window); WpfContext.Drain();
            var page = window.Configuration!;
            WpfContext.Complete(page.InstallationScanTask);
            string install = Path.Combine(scratch, "Portal V18"), api = Directory.CreateDirectory(Path.Combine(install, "PublicAPI", "V18")).FullName;
            File.WriteAllText(Path.Combine(api, "Siemens.Engineering.dll"), "fixture");
            page.Model.EditingInstall = true; WpfContext.Drain();
            page.TiaPath.Focus(); page.TiaPath.Text = install;
            page.TiaPath.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(page.TiaPath)!, 0, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent });
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (page.Model.EditingInstall && waited.Elapsed < TiaMcp.Tests.Shared.TestDeadlines.Hang) WpfContext.Drain();
            WpfContext.Drain();
            Assert.Equal("18", page.SelectedReleaseKey);
            Assert.Same(page.ChangeInstall, FocusManager.GetFocusedElement(window));
        }
        finally { window.Close(); Directory.Delete(scratch, true); }
    });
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
            var wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            window.Navigate("Environment");
            WpfContext.ShowWindow(window); WpfContext.Drain();
            var view = window.EnvironmentContent.SetupWizard;
            var first = (ListBoxItem)view.StepList.ItemContainerGenerator.ContainerFromIndex(0);
            first.Focus();
            var source = PresentationSource.FromVisual(first)!;
            first.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Down) { RoutedEvent = Keyboard.KeyDownEvent });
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

    [Fact]
    public void An_action_returns_focus_to_its_button_announces_the_result_and_the_evidence_timer_follows_the_step() => wpf.Run(() =>
    {
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        var announced = new List<string>();
        void Announced(FrameworkElement element) => announced.Add(element.Name);
        try
        {
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment());
            var wizard = window.Features.CheckPage.Wizard;
            wizard.Shell = new SetupWizardTests.Shell { Attach = new(FirstAttachOutcome.AccessDenied), ServiceEndpoint = "http://127.0.0.1:8765/mcp" };
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            wizard.GoTo(SetupWizardStep.AllowList);
            window.Navigate("Environment");
            WpfContext.ShowWindow(window); WpfContext.Drain();
            var view = window.EnvironmentContent.SetupWizard;
            Controls.AccessibleStatus.Announced += Announced;
            view.PrimaryButton.Focus();
            UnifiedDesktopTests.ClickControl(view.PrimaryButton); WpfContext.Drain();
            Assert.Equal(Loc.Current["Env.WizardAttachDenied"], wizard.ActionResult);
            Assert.Contains(nameof(view.ActionResult), announced);
            Assert.Same(view.PrimaryButton, FocusManager.GetFocusedElement(window));

            Assert.False(view.EvidenceTimerRuns);
            wizard.GoTo(SetupWizardStep.Connect); WpfContext.Drain();
            Assert.True(view.EvidenceTimerRuns);
            window.Navigate("Log"); WpfContext.Drain();
            Assert.False(view.EvidenceTimerRuns);
            window.Navigate("Environment"); WpfContext.Drain();
            Assert.True(view.EvidenceTimerRuns);
            wizard.Dismiss(); WpfContext.Drain();
            Assert.False(view.EvidenceTimerRuns);
        }
        finally { Controls.AccessibleStatus.Announced -= Announced; window.Close(); }
    });
}
