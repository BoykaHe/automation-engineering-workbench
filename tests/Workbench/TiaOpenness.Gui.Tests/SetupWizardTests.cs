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
    [InlineData(SetupWizardRole.SameComputer, "Path,Release,Framework,Membership,TiaUser,AllowList,Client,FirstConnection")]
    [InlineData(SetupWizardRole.VirtualMachine, "Path,Release,Framework,Membership,TiaUser,AllowList,Deployment,Finish")]
    [InlineData(SetupWizardRole.Host, "Path,Endpoint,Client,FirstConnection")]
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
        Bundle();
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
        var shell = new Shell { SampleMode = sample, Found = [Adapter("Ethernet0", "192.168.56.10")], Cards = ClientProfiles.Catalogue() };
        var wizard = Wizard(pages, shell);
        foreach (var role in new[] { SetupWizardRole.SameComputer, SetupWizardRole.VirtualMachine, SetupWizardRole.Host })
        {
            wizard.ChooseRole(role);
            wizard.EndpointText = "192.168.56.10";
            foreach (var step in wizard.Steps.Select(row => row.Step)
                .Where(step => step is not (SetupWizardStep.Path or SetupWizardStep.FirstConnection)).ToArray())
            {
                wizard.GoTo(step);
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
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal("http://192.168.56.10:9000/mcp", shell.Copied);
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
    public void The_host_tests_the_address_before_the_client_and_never_configures_this_computer() => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var shell = new Shell { Cards = ClientProfiles.Catalogue() };
        var wizard = Wizard(pages, shell);
        wizard.ChooseRole(SetupWizardRole.Host);
        wizard.GoTo(SetupWizardStep.Endpoint);
        wizard.EndpointText = "https://nonsense";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal((Loc.Current["Env.WizardEndpointInvalid"], FeatureTone.Warning), (wizard.Status, wizard.Tone));
        wizard.EndpointText = "http://192.168.56.10:8765/mcp";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(FeatureTone.Success, wizard.Tone);
        (string, int)? remote = null;
        shell.Write = (_, value) => { remote = value; return null; };
        wizard.GoTo(SetupWizardStep.Client);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(("192.168.56.10", 8765), remote);
        Assert.Equal(["probe 192.168.56.10:8765"], shell.Log);

        // An edited address must be tested again; a failed test does not count.
        remote = null;
        wizard.EndpointText = "http://192.168.56.10:9000/mcp";
        Assert.False(wizard.CanPrimary);
        Assert.Equal(Loc.Current["Env.WizardClientNeedsTest"], wizard.Status);
        shell.Probe = new(false, "refused");
        wizard.GoTo(SetupWizardStep.Endpoint);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        wizard.GoTo(SetupWizardStep.Client);
        Assert.False(wizard.CanPrimary);
        WpfContext.Complete(wizard.Execute(SetupWizardAction.WriteClient));
        Assert.Null(remote);
        shell.Probe = new(true, "answered");
        wizard.GoTo(SetupWizardStep.Endpoint);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        wizard.GoTo(SetupWizardStep.Client);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal(("192.168.56.10", 9000), remote);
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
            if (changeRole) wizard.ChooseRole(SetupWizardRole.VirtualMachine); else wizard.GoTo(SetupWizardStep.Client);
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
            var writer = Writer(profile);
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
        string connection = Path.Combine(scratch, "state", "client.json");
        var profile = new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "home", "mcp.json"), "");
        Bundle();
        var writer = Writer(profile);
        writer.Apply(_ => { });
        File.AppendAllText(connection, " ");
        File.WriteAllText(Path.Combine(scratch, "home", "other.txt"), "keep");
        Assert.Equal([Loc.Current.T("Config.UndoChangedSince", connection)], writer.Undo());
        Assert.EndsWith(" ", File.ReadAllText(connection));
        Assert.False(File.Exists(profile.Path));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(scratch, "home", "other.txt")));
    });

    [Fact]
    public void Two_writes_are_undone_one_by_one_and_the_first_record_comes_back() => wpf.Run(() =>
    {
        Bundle();
        var profile = new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "mcp.json"), "");
        using var pages = Pages(new());
        var shell = new Shell { Cards = [profile] };
        var wizard = Wizard(pages, shell);
        string port = "8765";
        shell.Write = (profiles, _) => { var writer = Writer(profile, port); writer.Apply(_ => { }); writer.Record(wizard.FirstConnect, Now); return writer; };
        shell.Undo = writer => { Assert.Empty(writer.Undo()); writer.Record(wizard.FirstConnect, Now.AddMinutes(5)); };
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.Client);
        Assert.Equal(FeatureTone.Unchecked, wizard.Tone);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        var first = wizard.FirstConnect.Load()[FirstConnectStore.Key(profile)];
        port = "9000";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Contains(Loc.Current["Env.WizardUndoNote"], wizard.ActionResult);
        Assert.NotEqual(first.WrittenSha256, wizard.FirstConnect.Load()[FirstConnectStore.Key(profile)].WrittenSha256);
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        var restored = wizard.FirstConnect.Load()[FirstConnectStore.Key(profile)];
        Assert.Equal((first.WrittenSha256, first.WrittenUtc), (restored.WrittenSha256, restored.WrittenUtc));
        Assert.Contains("8765", File.ReadAllText(profile.Path));
        Assert.Equal((FeatureTone.Success, SetupWizardAction.UndoClient), (wizard.Tone, wizard.SecondaryAction));
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        Assert.False(File.Exists(profile.Path));
        Assert.Equal((FeatureTone.Unchecked, false), (wizard.Tone, wizard.HasSecondary));
        shell.Write = (_, _) => null;
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.Equal((Loc.Current["Env.WizardCancelled"], false), (wizard.ActionResult, wizard.HasSecondary));
    });

    [Fact]
    public void A_write_that_cannot_be_undone_does_not_block_an_older_write_to_another_file() => wpf.Run(() =>
    {
        Bundle();
        var cards = new[] { "first.json", "second.json" }
            .Select(file => new ClientProfile(file, file, Path.Combine(scratch, file), "", "claude-code")).ToArray();
        using var pages = Pages(new());
        var shell = new Shell { Cards = cards };
        var wizard = Wizard(pages, shell);
        shell.Write = (profiles, _) =>
        {
            var writer = ClientConfigurationWriter.Prepare(profiles, false, "", 0, scratch, "21", Tia(), Path.Combine(scratch, "state"));
            writer.Apply(_ => { });
            return writer;
        };
        shell.Undo = writer => { if (writer.Undo() is { Count: > 0 } errors) throw new InvalidOperationException(string.Join("\n", errors)); };
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.Client);
        foreach (var card in cards) { wizard.SelectedClient = card; WpfContext.Complete(wizard.Execute(wizard.PrimaryAction)); }
        File.AppendAllText(cards[1].Path, " ");
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        Assert.Contains(Loc.Current.T("Config.UndoChangedSince", cards[1].Path), wizard.ActionResult);
        Assert.Contains(Loc.Current["Env.WizardUndoOlder"], wizard.ActionResult);
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        Assert.Equal(Loc.Current["Config.ClientsUndone"], wizard.ActionResult);
        Assert.Equal((false, true), (File.Exists(cards[0].Path), File.Exists(cards[1].Path)));
        // The refused write can be tried again, and works once the file is as it was written.
        File.WriteAllBytes(cards[1].Path, File.ReadAllBytes(cards[1].Path)[..^1]);
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        Assert.Equal((false, false), (File.Exists(cards[1].Path), wizard.HasSecondary));
    });

    [Fact]
    public void A_connection_file_that_cannot_be_saved_is_reported_and_the_client_file_can_still_be_undone() => wpf.Run(() =>
    {
        Bundle();
        // A directory in place of client.json refuses the write.
        Directory.CreateDirectory(Path.Combine(scratch, "state", "client.json"));
        var profile = new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "mcp.json"), "");
        using var pages = Pages(new());
        var shell = new Shell { Cards = [profile] };
        var wizard = Wizard(pages, shell);
        shell.Write = (_, _) => { var writer = Writer(profile); writer.Apply(_ => { }); writer.Record(wizard.FirstConnect, Now); return writer; };
        shell.Undo = writer => Assert.Empty(writer.Undo());
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        wizard.GoTo(SetupWizardStep.Client);
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        Assert.True(File.Exists(profile.Path));
        Assert.Contains(Path.Combine(scratch, "state", "client.json"), wizard.ActionResult);
        Assert.Equal(SetupWizardAction.UndoClient, wizard.SecondaryAction);
        WpfContext.Complete(wizard.Execute(wizard.SecondaryAction));
        Assert.False(File.Exists(profile.Path));
    });

    [Fact]
    public void First_connection_rows_show_confirmed_unconfirmed_failed_and_outdated_stages() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var wizard = Wizard(pages, new Shell());
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        var cards = ConfiguredClients(scratch, wizard);
        var session = Snapshot("a", "claude-code");
        wizard.Sessions = () => [session];
        File.AppendAllText(cards[1].Path, " ");
        wizard.GoTo(SetupWizardStep.FirstConnection);
        Assert.Equal((Loc.Current["Env.Checking"], FeatureTone.Accent), (wizard.Status, wizard.Tone));
        WpfContext.Complete(wizard.FirstConnectionRefresh);
        // Reading the same evidence again does not rewrite the file.
        string stored = wizard.FirstConnect.FilePath;
        File.SetLastWriteTimeUtc(stored, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        wizard.RefreshFirstConnection(); WpfContext.Complete(wizard.FirstConnectionRefresh);
        Assert.Equal(2020, File.GetLastWriteTimeUtc(stored).Year);
        var claude = Client(wizard, "Claude Code");
        Assert.Equal([FeatureTone.Success, FeatureTone.Success, FeatureTone.Success, FeatureTone.Success, FeatureTone.Unchecked],
            claude.Stages.Select(stage => stage.Tone));
        Assert.Equal((Loc.Current["Env.WizardConfirmed"], Loc.Current["Env.WizardUnconfirmed"]), (claude.Stages[0].Status, claude.Stages[4].Status));
        Assert.True(claude.Unverified);
        Assert.Equal(Loc.Current["Env.WizardNextRunReadOnlyQuery"], claude.NextStep);
        var codex = Client(wizard, "Codex CLI");
        Assert.Equal((Loc.Current["Env.WizardFailed"], FeatureTone.Warning), (codex.Stages[0].Status, codex.Stages[0].Tone));
        Assert.False(codex.Unverified);
        Assert.Equal(Loc.Current["Env.WizardNextRewriteConfig"], codex.NextStep);

        // A session from before the write proves nothing about the new configuration.
        wizard.Sessions = () => [Snapshot("a", "claude-code", Now.AddHours(-1))];
        wizard.RefreshFirstConnection(); WpfContext.Complete(wizard.FirstConnectionRefresh);
        claude = Client(wizard, "Claude Code");
        Assert.Equal(Enumerable.Repeat((Loc.Current["Env.WizardBeforeWrite"], FeatureTone.Warning), 3),
            claude.Stages.Skip(1).Take(3).Select(s => (s.Status, s.Tone)));
        Assert.Equal(Loc.Current["Env.WizardNextRestartClient"], claude.NextStep);

        wizard.Sessions = () => [];
        environment.Complete(environment.Groups); WpfContext.Drain();
        WpfContext.Complete(wizard.FirstConnectionRefresh);
        Assert.All(wizard.ClientRows, row => Assert.Equal(Loc.Current["Env.WizardUnconfirmed"], row.Stages[2].Status));
    });

    [Fact]
    public void On_the_host_only_the_write_and_the_probe_are_confirmed() => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var wizard = Wizard(pages, new Shell());
        wizard.ChooseRole(SetupWizardRole.Host);
        ConfiguredClients(scratch, wizard);
        // A session on this computer belongs to another setup and is not evidence for the virtual machine.
        wizard.Sessions = () => throw new InvalidOperationException("The host role reads no local sessions.");
        wizard.GoTo(SetupWizardStep.FirstConnection);
        WpfContext.Complete(wizard.FirstConnectionRefresh);
        var row = Client(wizard, "Claude Code");
        Assert.Equal([FeatureTone.Success, FeatureTone.Unchecked, FeatureTone.Unchecked, FeatureTone.Unchecked, FeatureTone.Unchecked],
            row.Stages.Select(s => s.Tone));
        Assert.All(row.Stages.Skip(2), stage => Assert.Equal(Loc.Current["Env.WizardEvidenceInVm"], stage.Evidence));
        Assert.Equal(Loc.Current["Env.WizardNextHost"], row.NextStep);
        Assert.True(wizard.HostEvidence);
        wizard.GoTo(SetupWizardStep.Endpoint);
        wizard.EndpointText = "192.168.56.10";
        WpfContext.Complete(wizard.Execute(wizard.PrimaryAction));
        wizard.GoTo(SetupWizardStep.FirstConnection);
        WpfContext.Complete(wizard.FirstConnectionRefresh);
        Assert.Equal([FeatureTone.Success, FeatureTone.Success, FeatureTone.Unchecked], Client(wizard, "Claude Code").Stages.Take(3).Select(s => s.Tone));
    });

    [Fact]
    public void Evidence_is_read_only_while_the_step_is_on_screen() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        using var pages = Pages(environment);
        var wizard = Wizard(pages, new Shell());
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        ConfiguredClients(scratch, wizard);
        wizard.GoTo(SetupWizardStep.FirstConnection);
        WpfContext.Complete(wizard.FirstConnectionRefresh);
        int reads = wizard.EvidenceReads;
        Assert.True(reads > 0);
        wizard.PageVisible = false;
        wizard.RefreshFirstConnection(); environment.Complete(environment.Groups); WpfContext.Drain();
        wizard.PageVisible = true; WpfContext.Complete(wizard.FirstConnectionRefresh);
        Assert.Equal(reads + 1, wizard.EvidenceReads);
        wizard.Dismiss();
        wizard.RefreshFirstConnection(); environment.Complete(environment.Groups); WpfContext.Drain();
        Assert.Equal(reads + 1, wizard.EvidenceReads);
    });

    // The journal reader takes a bounded part of a file per poll, oldest first; the newest call must still be found.
    [Fact]
    public void A_journal_larger_than_one_poll_still_shows_the_newest_query_and_a_full_one_says_so() => wpf.Run(() =>
    {
        using var pages = Pages(new());
        var wizard = Wizard(pages, new Shell());
        wizard.ChooseRole(SetupWizardRole.SameComputer);
        ConfiguredClients(scratch, wizard);
        wizard.Sessions = () => [Snapshot("a", "claude-code")];
        string journal = Path.Combine(wizard.JournalDirectory!, "calls-wizard.jsonl");
        string padding = new('x', 4000);
        var lines = Enumerable.Range(0, 1500).Select(i => Call(i, "ExportPlcBlocks", "other", Now.AddMinutes(-9), padding))
            .Append(Call(1500, "GetOpennessWorkerStatus", "a", Now.AddMinutes(3)));
        File.WriteAllLines(journal, lines);
        Assert.True(new FileInfo(journal).Length > 4 * 1024 * 1024);
        wizard.GoTo(SetupWizardStep.FirstConnection);
        WpfContext.Complete(wizard.FirstConnectionRefresh);
        Assert.Equal(FeatureTone.Success, Client(wizard, "Claude Code").Stages[4].Tone);

        // More calls than the reader keeps: the query may have been dropped, and the step says so instead of "never happened".
        File.AppendAllLines(journal, Enumerable.Range(2000, CallJournalReader.MaximumCalls)
            .Select(i => Call(i, "ExportPlcBlocks", "other", Now.AddMinutes(5))));
        wizard.RefreshFirstConnection(); WpfContext.Complete(wizard.FirstConnectionRefresh);
        Assert.Equal(FeatureTone.Unchecked, Client(wizard, "Claude Code").Stages[4].Tone);
        Assert.True(wizard.JournalIncomplete);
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
    public void Every_next_step_has_its_own_text_and_the_suggested_prompt_ends_with_a_read_through_TIA() => wpf.Run(() =>
    {
        var texts = Enum.GetValues<FirstConnectNextStep>().Where(step => step != FirstConnectNextStep.None)
            .Select(SetupWizardViewModel.NextStepText).ToArray();
        Assert.Equal(texts.Length, texts.Distinct().Count());
        Assert.Equal("", SetupWizardViewModel.NextStepText(FirstConnectNextStep.None));
        Assert.Equal("READ", ToolTaxonomy.OperationOf("GetProjectInfo", null).Operation);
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

    internal static SetupWizardClientRow Client(SetupWizardViewModel wizard, string name) => wizard.ClientRows.Single(row => row.Client == name);

    // Two written client files under the scratch folder: Claude Code and Codex.
    internal static ClientProfile[] ConfiguredClients(string scratch, SetupWizardViewModel wizard)
    {
        Bundle(scratch);
        var cards = new[] { new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "claude.json"), ""),
            new ClientProfile("codex", "Codex", Path.Combine(scratch, "codex.toml"), "") };
        var store = new FirstConnectStore(Path.Combine(scratch, "first-connect.json"));
        var writer = ClientConfigurationWriter.Prepare(cards, true, "192.168.56.10", 8765, scratch, "21", "", Path.Combine(scratch, "state"));
        Assert.Empty(writer.Apply(_ => { }).Errors);
        writer.Record(store, Now);
        string journal = Path.Combine(scratch, "diagnostics");
        Directory.CreateDirectory(journal);
        wizard.FirstConnect = store; wizard.Cards = () => cards; wizard.JournalDirectory = journal; wizard.Now = () => Now;
        return cards;
    }

    private ClientConfigurationWriter Writer(ClientProfile profile, string port = "8765") => ClientConfigurationWriter.Prepare([profile], true, "192.168.56.10",
        int.Parse(port, System.Globalization.CultureInfo.InvariantCulture), scratch, "21", "", Path.Combine(scratch, "state"));

    private string Tia()
    {
        string api = Path.Combine(scratch, "TIA", TiaVersionCatalog.Get("21").ApiAssembly);
        Directory.CreateDirectory(Path.GetDirectoryName(api)!);
        File.WriteAllText(api, "fixture");
        return Path.Combine(scratch, "TIA");
    }

    private static string Call(int id, string tool, string session, DateTimeOffset time, string result = "{}") => System.Text.Json.JsonSerializer.Serialize(new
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
        wizard.FirstConnect = new FirstConnectStore(Path.Combine(scratch, "first-connect.json"));
        wizard.Cards = () => []; wizard.Sessions = () => []; wizard.JournalDirectory = Path.Combine(scratch, "diagnostics");
        return wizard;
    }

    private static IReadOnlyList<EnvironmentGroup> Groups(string id, CheckStatus status) =>
        [new(LocalizedText.Literal("TIA Portal"), [new(id, status, LocalizedText.Literal(id), LocalizedText.Literal("result"), LocalizedText.Empty,
            LocalizedText.Empty) { CanRepair = true }])];

    private static AdapterAddress Adapter(string name, string address) =>
        new(name, "Intel(R) 82574L Gigabit Network Connection", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse(address));

    internal static JsonObject Snapshot(string session, string client, DateTimeOffset? created = null) => new() {
        ["sessionKey"] = Guid.NewGuid().ToString("N"), ["createdUtc"] = (created ?? Now.AddMinutes(1)).ToString("O"), ["owner"] = "mcp", ["endReason"] = null,
        ["participants"] = new JsonObject { ["mcpClient"] = client, ["mcpClientVerified"] = false,
            ["mcpSessionHash"] = ActorScope.SessionHash(session), ["toolsListedUtc"] = (created ?? Now.AddMinutes(1)).AddMinutes(1).ToString("O") } };

    private void Bundle() => Bundle(scratch);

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

    public void Dispose() { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }

    internal sealed class Shell : ISetupWizardShell
    {
        internal List<string> Log { get; } = [];
        internal bool Accept = true;
        internal Action? OnConfirm;
        internal string Message = "", Copied = "";
        internal IReadOnlyList<AdapterAddress> Found = [];
        internal IReadOnlyList<ClientProfile> Cards = [];
        internal FirstAttachResult Attach = new(FirstAttachOutcome.Connected);
        internal GuidedSetupResult Setup = new(true, "ready"), Probe = new(true, "answered");
        internal Func<IReadOnlyList<ClientProfile>, (string Address, int Port)?, ClientConfigurationWriter?> Write = (_, _) => null;
        internal Action<ClientConfigurationWriter> Undo = _ => { };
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
        public IReadOnlyList<ClientProfile> ClientCards => Cards;
        public ClientConfigurationWriter? WriteClients(IReadOnlyList<ClientProfile> profiles, (string Address, int Port)? remote) =>
            Write(profiles, remote);
        public void UndoClients(ClientConfigurationWriter writer) => Undo(writer);
        public IReadOnlyList<AdapterAddress> Addresses() => Found;
        public void Copy(string text) => Copied = text;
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
            var wizard = window.Features.CheckPage.Wizard;
            wizard.ChooseRole(SetupWizardRole.SameComputer);
            window.Navigate("Environment");
            WpfContext.ShowWindow(window); WpfContext.Drain();
            var view = window.EnvironmentContent.SetupWizard;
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
            wizard.Shell = new SetupWizardTests.Shell { Attach = new(FirstAttachOutcome.AccessDenied) };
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
            wizard.GoTo(SetupWizardStep.FirstConnection); WpfContext.Drain();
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
