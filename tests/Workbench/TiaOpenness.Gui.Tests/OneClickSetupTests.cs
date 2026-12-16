using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using TiaMcp.Tests.Shared;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// ADR 0061 D5: the setup behind one button. The computer is scripted: its checks, the group repair, the service, TIA Portal and its question.
// The guide's own steps and the state machine are real.
[Collection(WpfCollection.Name)]
public sealed class OneClickSetupTests(WpfContext wpf) : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "one click 中文 " + Guid.NewGuid().ToString("N"));
    private string StatePath => Path.Combine(scratch, "data", "config", "setup-wizard.json");

    // Every row in every state, for both answers. "refused" is a person's no, "failed" a fault of the computer.
    public static TheoryData<SetupWizardRole, OneClickPart, string> Table()
    {
        var data = new TheoryData<SetupWizardRole, OneClickPart, string>();
        foreach (var role in new[] { SetupWizardRole.SameComputer, SetupWizardRole.VirtualMachine })
            foreach (var part in Enum.GetValues<OneClickPart>())
                foreach (string state in new[] { "fine", "change", "refused", "failed", "cancelled" })
                    // The runtime is never changed here, so nobody can refuse it.
                    if (part != OneClickPart.Runtime || state is "fine" or "failed" or "cancelled") data.Add(role, part, state);
        return data;
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void Every_row_in_every_state(SetupWizardRole role, OneClickPart part, string state) => wpf.Run(() =>
    {
        var computer = new Computer(role);
        if (state != "fine") computer.Break(part, state);
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        var setup = guide.OneClick;
        setup.Choose(role);
        // Nothing has changed before the click, and the line names what will.
        Assert.Equal([], computer.Changes);
        bool group = part == OneClickPart.Group && state != "fine", service = part == OneClickPart.Service && state != "fine";
        Assert.Equal((group, service, service && role == SetupWizardRole.VirtualMachine),
            (setup.Changes.Contains(Loc.Current["Env.OneClickChangeGroup"]), setup.Changes.Contains(Loc.Current["Env.OneClickChangeService"]),
            setup.Changes.Contains(Loc.Current["Env.OneClickChangeFirewall"])));
        Assert.True(setup.CanStart);
        if (state == "cancelled") computer.Reached = reached => { if (reached == part) setup.Cancel(); };
        setup.Start();
        Complete(setup);

        var row = setup.Rows[(int)part];
        var others = setup.Rows.Where(other => other != row).ToArray();
        switch (state)
        {
            case "fine" or "change":
                Assert.Equal(OneClickPhase.Done, setup.Phase);
                Assert.All(setup.Rows, done => Assert.Equal((OneClickState.Done, ""), (done.State, done.Reason)));
                Assert.Equal(state == "fine" || part == OneClickPart.Runtime ? [] : new[] { part }, computer.Changes);
                Assert.Equal(computer.Endpoint, setup.Address);
                break;
            case "cancelled":
                // The step that was under way has finished; nothing after it began. Also after the last one the first page is back.
                Assert.Equal((OneClickPhase.Start, false), (setup.Phase, setup.HasFailure));
                Assert.All(setup.Rows, waiting => Assert.Equal(OneClickState.Waiting, waiting.State));
                Assert.DoesNotContain(computer.Changes, change => change > part);
                break;
            default:
                Assert.Equal((OneClickPhase.Running, OneClickState.Failed), (setup.Phase, row.State));
                Assert.Contains(computer.Reason, row.Reason);
                Assert.Equal(Loc.Current["Env.OneClickStopped"], setup.Title);
                // What was fine stays ticked, and the same click repairs the rest once the cause is gone.
                Assert.All(others, other => Assert.Equal(OneClickState.Done, other.State));
                Assert.True(setup.CanStart);
                computer.Repair();
                setup.Start(); Complete(setup);
                Assert.Equal(OneClickPhase.Done, setup.Phase);
                break;
        }
        Assert.False(setup.Running);
        // TIA Portal is never left connected.
        Assert.False(computer.HoldsTia);
    });

    [Theory]
    [InlineData(OneClickPart.Runtime, SetupWizardStep.Framework)]
    [InlineData(OneClickPart.Group, SetupWizardStep.Membership)]
    [InlineData(OneClickPart.Service, SetupWizardStep.Service)]
    [InlineData(OneClickPart.Access, SetupWizardStep.AllowList)]
    public void The_fallback_opens_the_step_that_stopped_the_setup_and_the_button_comes_back(OneClickPart part, SetupWizardStep step) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer);
        computer.Break(part, "failed");
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        guide.OneClick.Choose(SetupWizardRole.SameComputer);
        guide.OneClick.Start(); Complete(guide.OneClick);
        guide.LeaveOneClick(guide.OneClick.FallbackStep);
        Assert.Equal((step, false, true), (guide.Step, guide.ShowOneClick, guide.ShowStepByStep));
        Assert.False(new SetupWizardStore(StatePath).Load()!.OneClick);
        guide.OpenOneClick();
        Assert.Equal((true, OneClickPhase.Start, SetupWizardRole.SameComputer), (guide.ShowOneClick, guide.OneClick.Phase, guide.Role));
        Assert.True(new SetupWizardStore(StatePath).Load()!.OneClick);
    });

    // The membership counts from the next sign-in on. The setup waits for it, in a new process, and then goes on without a click.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void After_the_sign_out_the_setup_goes_on_by_itself(bool member) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer);
        computer.Break(OneClickPart.Group, "change"); computer.Break(OneClickPart.Service, "change");
        computer.SignOutNeeded = true;
        using (var pages = Pages(computer))
        {
            var guide = Guide(pages, computer);
            guide.OneClick.Choose(SetupWizardRole.SameComputer);
            guide.OneClick.Start(); Complete(guide.OneClick);
            Assert.Equal((OneClickPhase.SignOut, OneClickState.Attention), (guide.OneClick.Phase, guide.OneClick.Rows[1].State));
            // Another check in the same Windows session changes nothing.
            computer.Recheck(); WpfContext.Drain();
            Assert.Equal((OneClickPhase.SignOut, false), (guide.OneClick.Phase, guide.OneClick.Running));
            Assert.Equal([OneClickPart.Group], computer.Changes);
        }
        computer.SignIn(member);
        using var next = Pages(computer);
        var resumed = Guide(next, computer, load: true);
        Assert.Equal((true, OneClickPhase.SignOut), (resumed.ShowOneClick, resumed.OneClick.Phase));
        computer.Recheck(); WpfContext.Drain();
        Complete(resumed.OneClick);
        if (member)
        {
            Assert.Equal(OneClickPhase.Done, resumed.OneClick.Phase);
            Assert.Equal([OneClickPart.Group, OneClickPart.Service], computer.Changes);
            return;
        }
        // Windows is not asked for anything without a click.
        Assert.Equal((OneClickPhase.Running, OneClickState.Failed), (resumed.OneClick.Phase, resumed.OneClick.Rows[1].State));
        Assert.Equal([OneClickPart.Group], computer.Changes);
        Assert.True(resumed.OneClick.CanStart);
    });

    // Only the click on the button lets the setup go on after the sign-in, only for the user who clicked, for a day, and only with what the page
    // had listed. Everything else starts with the first page and changes nothing.
    [Theory]
    [InlineData("consent", true)]
    [InlineData("joined in the steps", false)]
    [InlineData("put away", false)]
    [InlineData("cancelled", false)]
    [InlineData("left for the steps", false)]
    [InlineData("left before the checks", false)]
    [InlineData("other user", false)]
    [InlineData("expired", false)]
    [InlineData("address gone", false)]
    [InlineData("another change", false)]
    [InlineData("other answer", false)]
    [InlineData("clock set back", false)]
    [InlineData("copied bundle", false)]
    public void Only_a_click_of_this_user_goes_on_after_the_sign_in_with_what_was_shown(string scenario, bool goesOn) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine) { SignOutNeeded = true };
        computer.Break(OneClickPart.Group, "change"); computer.Break(OneClickPart.Service, "change");
        if (scenario == "another change") { computer.Url = computer.Firewall = true; }
        using (var pages = Pages(computer))
        {
            var guide = Guide(pages, computer);
            var setup = guide.OneClick;
            setup.Choose(SetupWizardRole.VirtualMachine);
            if (scenario == "joined in the steps")
            {
                guide.LeaveOneClick(SetupWizardStep.Membership);
                WpfContext.Complete(guide.Execute(SetupWizardAction.JoinGroup)); WpfContext.Drain();
                Assert.Equal("confirm " + Loc.Current["Env.WizardJoinGroup"], Assert.Single(computer.Shell.Log));
                guide.OpenOneClick();
            }
            else
            {
                if (scenario == "cancelled") computer.Reached = part => { if (part == OneClickPart.Group) setup.Cancel(); };
                setup.Start(); Complete(setup);
                Assert.Equal(scenario == "cancelled" ? OneClickPhase.Start : OneClickPhase.SignOut, setup.Phase);
            }
            if (scenario == "put away") { guide.Dismiss(); guide.Reopen(); Assert.Equal(OneClickPhase.Start, setup.Phase); }
            if (scenario == "left for the steps") { guide.LeaveOneClick(); guide.OpenOneClick(); }
            if (scenario == "other answer") setup.Choose(SetupWizardRole.SameComputer);
            Assert.Equal([OneClickPart.Group], computer.Changes);
        }
        computer.Reached = null; computer.Shell.Log.Clear();
        computer.SignIn(member: true);
        if (scenario == "other user") computer.User = "S-1-5-21-2";
        if (scenario == "expired") computer.Now += OneClickSetupViewModel.WaitLimit;
        if (scenario == "clock set back") computer.Now -= TimeSpan.FromMinutes(1);
        if (scenario == "copied bundle") computer.Id = "computer 2";
        if (scenario == "address gone") computer.Cards[0] = "192.168.56.77";
        if (scenario == "another change") computer.Url = computer.Firewall = false;
        using var next = Pages(computer, rechecked: false);
        var resumed = Guide(next, computer, load: true);
        if (scenario == "left before the checks") { resumed.LeaveOneClick(); resumed.OpenOneClick(); }
        bool said = false;
        resumed.PropertyChanged += (_, _) => said |= resumed.OneClick.ShowResumed && resumed.OneClick.CanCancel;
        computer.Recheck(); WpfContext.Drain(); Complete(resumed.OneClick);
        Assert.Equal((goesOn ? OneClickPhase.Done : OneClickPhase.Start, goesOn), (resumed.OneClick.Phase, said));
        Assert.Equal(goesOn ? [OneClickPart.Group, OneClickPart.Service] : new[] { OneClickPart.Group }, computer.Changes);
        Assert.Equal(goesOn ? ["remote 192.168.56.10:8765"] : Array.Empty<string>(), computer.Shell.Log);
        Assert.Null(new SetupWizardStore(StatePath).Load()!.Waiting);
        Assert.Equal(scenario is "address gone" or "another change", resumed.OneClick.HasNotice);
        // Later checks do not start it either.
        computer.Recheck(); WpfContext.Drain();
        Assert.False(resumed.OneClick.Running);
    });

    // Two windows read the same click, or the first one ends in the middle: it counts once, and is used up before anything changes.
    [Fact]
    public void A_click_from_before_the_sign_in_counts_once() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer) { SignOutNeeded = true };
        computer.Break(OneClickPart.Group, "change"); computer.Break(OneClickPart.Service, "change");
        using (var pages = Pages(computer))
        {
            var setup = Guide(pages, computer).OneClick;
            setup.Choose(SetupWizardRole.SameComputer); setup.Start(); Complete(setup);
        }
        computer.SignIn(member: true);
        using var first = Pages(computer, rechecked: false);
        using var second = Pages(computer, rechecked: false);
        SetupWizardViewModel one = Guide(first, computer, load: true), two = Guide(second, computer, load: true);
        Assert.Equal((true, true), (one.OneClick.Waiting != null, two.OneClick.Waiting != null));
        var marks = new List<bool>();
        computer.Reached = _ => { if (one.OneClick.Running || two.OneClick.Running) marks.Add(new SetupWizardStore(StatePath).Load()!.Waiting != null); };
        computer.Recheck(); WpfContext.Drain(); Complete(one.OneClick); Complete(two.OneClick);
        Assert.NotEmpty(marks); Assert.DoesNotContain(true, marks);
        Assert.Equal([OneClickPart.Group, OneClickPart.Service], computer.Changes);
        Assert.Equal((OneClickPhase.Done, OneClickPhase.Start), (one.OneClick.Phase, two.OneClick.Phase));
        Assert.Null(new SetupWizardStore(StatePath).Load()!.Waiting);
    });

    // The page showed "nothing to change", and meanwhile the membership was taken away or the service ended.
    [Theory]
    [InlineData(OneClickPart.Group)]
    [InlineData(OneClickPart.Service)]
    [InlineData(OneClickPart.Access)]
    public void What_the_page_did_not_show_is_not_changed(OneClickPart part) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer);
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.SameComputer);
        Assert.Equal(Loc.Current["Env.OneClickNoChange"], setup.ChangeText);
        computer.Break(part, "change");
        setup.Start(); Complete(setup);
        Assert.Empty(computer.Changes);
        Assert.Equal((OneClickPhase.Start, Loc.Current["Env.OneClickChangedSince"]), (setup.Phase, setup.Notice));
        Assert.Equal([Loc.Current["Env.OneClickChange" + part]], setup.Changes);
        setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Done, false), (setup.Phase, setup.HasNotice));
        Assert.Equal([part], computer.Changes);
    });

    // Windows prefers a block rule to the one this setup makes, and refuses a second reservation. Nothing is asked for in vain.
    [Theory]
    [InlineData("blocked")]
    [InlineData("taken")]
    public void An_obstacle_that_is_not_this_setups_names_itself(string obstacle) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine);
        if (obstacle == "blocked") computer.BlockedBy = "TiaMcp.FoundationHost"; else { computer.Url = false; computer.UrlTaken = true; }
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.VirtualMachine); setup.Start(); Complete(setup);
        Assert.Empty(computer.Shell.Log);
        Assert.Equal((OneClickState.Failed,
            obstacle == "blocked" ? Loc.Current.T("Env.FirewallBlocked", "TiaMcp.FoundationHost") : Loc.Current["Env.UrlTaken"]),
            (setup.Rows[2].State, setup.Rows[2].Reason));
    });

    // Windows does not list the network of many virtual cards, so nobody knows whether the block rule is meant for it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_block_rule_on_an_unlisted_network_is_named_and_stops_nothing(bool ready) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine) { MaybeBlockedBy = "Some rule" };
        if (!ready) computer.Break(OneClickPart.Service, "change");
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.VirtualMachine); setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Done, OneClickState.NotChecked), (setup.Phase, setup.Rows[2].State));
        Assert.Equal(Loc.Current.T("Env.FirewallMaybeBlocked", "Some rule"), setup.NotCheckedText);
        // A service that is ready otherwise stays untouched.
        Assert.Equal(ready ? 0 : 1, computer.Shell.Log.Count);
    });

    [Fact]
    public void A_rule_that_cannot_be_read_is_not_called_fine() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine) { Readable = false };
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.VirtualMachine); setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Done, OneClickState.NotChecked, true), (setup.Phase, setup.Rows[2].State, setup.NetworkNotChecked));
        Assert.Equal(Loc.Current["Env.OneClickStateNotChecked"], setup.Rows[2].Word);
        // A read that failed altogether brings its reason.
        computer.Shell.NotRead = "the host program is missing"; computer.Recheck(); WpfContext.Drain();
        setup.Guide.OpenOneClick(); setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Done, OneClickState.NotChecked), (setup.Phase, setup.Rows[2].State));
        Assert.EndsWith("the host program is missing", setup.NotCheckedText);
    });

    // The access check fails for any installed release. Another release's entry is no failure of this setup.
    [Fact]
    public void The_last_check_looks_at_the_release_of_this_setup() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer) { Installed = ["20", "21"], OtherReleaseAllowed = false };
        computer.Break(OneClickPart.Access, "change");
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.SameComputer); setup.Start(); Complete(setup);
        Assert.Equal(OneClickPhase.Done, setup.Phase);
    });

    // The MCP page started the service without the firewall rule: this computer reaches it, another one does not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_service_without_its_firewall_rule_is_not_finished(bool helperWorks) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine) { Firewall = false, HelperWorks = helperWorks };
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.VirtualMachine);
        // Only what is missing is named; the service itself stays.
        Assert.Equal([Loc.Current["Env.OneClickChangeFirewall"]], setup.Changes);
        setup.Start(); Complete(setup);
        Assert.Equal("remote 192.168.56.10:8765", Assert.Single(computer.Shell.Log));
        if (helperWorks) { Assert.Equal(OneClickPhase.Done, setup.Phase); return; }
        Assert.Equal((OneClickPhase.Running, OneClickState.Failed, Loc.Current.T("Env.FirewallPortMissing", "8765")),
            (setup.Phase, setup.Rows[2].State, setup.Rows[2].Reason));
    });

    // Whatever the steps say, a check this setup took over and that still fails keeps the last page away.
    [Fact]
    public void A_check_that_still_fails_at_the_end_is_no_success() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine);
        computer.Break(OneClickPart.Access, "change");
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.VirtualMachine);
        computer.Reached = part => { if (part == OneClickPart.Access) computer.Url = false; };
        setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Running, OneClickState.Failed), (setup.Phase, setup.Rows[2].State));
        Assert.Contains("not fine", setup.Rows[2].Reason);
    });

    [Fact]
    public void The_list_before_the_click_names_everything() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine);
        foreach (var part in new[] { OneClickPart.Group, OneClickPart.Service, OneClickPart.Access }) computer.Break(part, "change");
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        var setup = guide.OneClick;
        setup.Choose(SetupWizardRole.VirtualMachine);
        Assert.Equal(new[] { "Group", "Url", "Firewall", "Service", "Access" }.Select(change => Loc.Current["Env.OneClickChange" + change]), setup.Changes);
        // A service on another address is replaced, and the line says which one ends and where it starts.
        computer.Shell.ServiceEndpoint = "http://127.0.0.1:9000/mcp"; guide.OnServiceChanged();
        Assert.Contains(Loc.Current.T("Env.OneClickChangeMove", "127.0.0.1:9000", "192.168.56.10:8765"), setup.Changes);
        setup.Choose(SetupWizardRole.SameComputer);
        computer.Shell.ServiceEndpoint = "http://192.168.56.10:8765/mcp"; guide.OnServiceChanged();
        Assert.Contains(Loc.Current.T("Env.OneClickChangeMove", "192.168.56.10:8765", "127.0.0.1:8765"), setup.Changes);
        Assert.DoesNotContain(Loc.Current["Env.OneClickChangeFirewall"], setup.Changes);
    });

    [Fact]
    public void An_address_that_is_gone_at_the_click_is_never_replaced_silently() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine);
        computer.Break(OneClickPart.Service, "change");
        computer.Cards.Add("10.0.0.5"); computer.Gateway = "10.0.0.5";
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        var setup = guide.OneClick;
        setup.Choose(SetupWizardRole.VirtualMachine);
        guide.SelectedAddress = guide.Addresses.Single(address => address.Address == "192.168.56.10");
        computer.Cards.RemoveAt(0);
        setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Start, true, false, Loc.Current.T("Env.OneClickAddressGone", "192.168.56.10")),
            (setup.Phase, setup.ChooseAddress, setup.CanStart, setup.StartHint));
        Assert.Empty(computer.Shell.Log); Assert.Null(guide.SelectedAddress);
        // The card is back, so its address is no longer gone.
        computer.Cards.Insert(0, "192.168.56.10"); guide.ScanAddresses();
        Assert.Equal(("192.168.56.10", true, ""), (guide.SelectedAddress!.Address, setup.CanStart, setup.StartHint));
        // An address is always the same row of the list, also after it was gone.
        var rows = guide.Addresses.ToArray();
        string[] cards = [.. computer.Cards];
        computer.Cards.RemoveAt(1); guide.ScanAddresses(); Assert.Single(guide.Addresses);
        computer.Cards.Clear(); computer.Cards.AddRange(cards); guide.ScanAddresses();
        Assert.All(rows.Zip(guide.Addresses), pair => Assert.Same(pair.First, pair.Second));
        guide.SelectedAddress = guide.Addresses.Single(address => address.Address == "10.0.0.5");
        Assert.Equal((true, ""), (setup.CanStart, setup.StartHint));
    });

    // A cancelled question stays open in TIA Portal. The page no longer asks for "Yes to all", and whatever is answered, the first page is back.
    [Theory]
    [InlineData("all")]
    [InlineData("no")]
    public void Cancelling_the_question_says_so_at_once(string answer) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer);
        computer.Break(OneClickPart.Access, "change"); computer.Answers.Enqueue(answer);
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.SameComputer);
        (string, bool, bool, bool) seen = default;
        computer.Reached = part =>
        {
            if (part != OneClickPart.Access) return;
            Assert.True(setup.IsQuestion);
            setup.Cancel(); Assert.False(setup.ShowCancel);
            seen = (setup.Title, setup.IsQuestion, setup.IsDialogCancelled, setup.CanCancel);
        };
        setup.Start(); Complete(setup);
        Assert.Equal((Loc.Current["Env.OneClickDialogCancelled"], false, true, false), seen);
        Assert.Equal((OneClickPhase.Start, false), (setup.Phase, setup.HasFailure));
    });

    [Fact]
    public void After_the_last_page_the_setup_shows_the_present_state() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer);
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        var setup = guide.OneClick;
        setup.Choose(SetupWizardRole.SameComputer); setup.Start(); Complete(setup);
        guide.Dismiss(); computer.Shell.ServiceEndpoint = ""; guide.Reopen();
        Assert.Equal((OneClickPhase.Start, true), (setup.Phase, setup.CanStart));
        Assert.Equal([Loc.Current["Env.OneClickChangeService"]], setup.Changes);
        // Also when the service ends while the last page is open.
        setup.Start(); Complete(setup);
        Assert.Equal(OneClickPhase.Done, setup.Phase);
        computer.Shell.ServiceEndpoint = ""; guide.OnServiceChanged();
        Assert.Equal(OneClickPhase.Start, setup.Phase);
    });

    [Fact]
    public void Another_users_TIA_Portal_beside_an_own_one_does_not_stop_the_setup() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer) { OtherUser = true, OwnTia = true };
        computer.Break(OneClickPart.Access, "change");
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.SameComputer); setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Done, 1), (setup.Phase, computer.Attached));
    });

    // The selected release has its access; the entry of the other one is not this setup's work, so the list does not say so.
    [Fact]
    public void The_access_of_another_release_is_not_taken_over() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer) { Installed = ["20", "21"], OtherReleaseAllowed = false };
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        guide.OneClick.Choose(SetupWizardRole.SameComputer);
        Assert.Contains(pages.CheckPage.FailedChecks, row => row.Check.Id == "openness-allowlist");
        Assert.Equal(Loc.Current["Env.OneClickNoChange"], guide.OneClick.ChangeText);
    });

    [Fact]
    public void The_spoken_progress_follows_the_working_row_and_no_failure_is_without_a_reason() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer);
        computer.Break(OneClickPart.Service, "failed");
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.SameComputer);
        string progress = "";
        // The access row below is ticked already.
        computer.Reached = part => { if (part == OneClickPart.Service) progress = setup.Progress; };
        setup.Start(); Complete(setup);
        Assert.Equal(Loc.Current["Env.OneClickService"] + " · " + Loc.Current["Env.OneClickStateWorking"], progress);
        Assert.Equal(setup.Rows[2].AccessibleName, setup.Progress);
        Assert.Equal((setup.Rows[2].Reason, "port 8765 is used by nginx"), (setup.FailureReason, setup.FailureReason));
        computer.Shell.ServiceReason = "";
        setup.Start(); Complete(setup);
        Assert.Equal(Loc.Current["Env.OneClickNoReason"], setup.FailureReason);
    });

    // A crash or an update in the middle: the next start shows the first page again and starts nothing by itself.
    [Fact]
    public void An_interrupted_setup_starts_again_only_with_a_click_and_repeats_nothing() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer);
        computer.Break(OneClickPart.Service, "change"); computer.Break(OneClickPart.Access, "change");
        using (var pages = Pages(computer))
        {
            var guide = Guide(pages, computer);
            guide.OneClick.Choose(SetupWizardRole.SameComputer);
            computer.Reached = part => { if (part == OneClickPart.Access) throw new IOException("the process ended"); };
            guide.OneClick.Start(); Complete(guide.OneClick);
        }
        computer.Reached = null;
        using var next = Pages(computer);
        var again = Guide(next, computer, load: true);
        computer.Recheck(); WpfContext.Drain();
        Assert.Equal((OneClickPhase.Start, false, true), (again.OneClick.Phase, again.OneClick.Running, again.OneClick.Here));
        Assert.Equal([Loc.Current["Env.OneClickChangeAccess"]], again.OneClick.Changes);
        again.OneClick.Start(); Complete(again.OneClick);
        Assert.Equal(OneClickPhase.Done, again.OneClick.Phase);
        Assert.Equal([OneClickPart.Service, OneClickPart.Access], computer.Changes);
        // A finished setup run again does nothing.
        again.OpenOneClick();
        again.OneClick.Start(); Complete(again.OneClick);
        Assert.Equal((OneClickPhase.Done, 2), (again.OneClick.Phase, computer.Changes.Count));
    });

    [Fact]
    public void A_TIA_Portal_started_late_is_waited_for() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer) { TiaRuns = false };
        computer.Break(OneClickPart.Access, "change");
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        var setup = guide.OneClick;
        setup.Choose(SetupWizardRole.SameComputer);
        setup.Start();
        Until(() => setup.Phase == OneClickPhase.StartTia);
        Assert.Equal((OneClickState.Attention, 0), (setup.Rows[3].State, computer.Attached));
        Assert.Contains("TIA Portal V21", setup.Title);
        // The process is there before its window: the question cannot be asked yet, so the page still says what it waits for.
        computer.WindowsOpenAfter = 2; computer.TiaRuns = true;
        Complete(setup);
        Assert.Equal((OneClickPhase.Done, 3), (setup.Phase, computer.Attached));
        Assert.Equal([OneClickPart.Access], computer.Changes);

        // One that never becomes reachable ends with the step's own words.
        computer.Break(OneClickPart.Access, "change"); computer.WindowsOpenAfter = int.MaxValue; setup.WindowPolls = 2;
        computer.Recheck(); WpfContext.Drain();
        guide.OpenOneClick(); setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Running, Loc.Current.T("Env.WizardAttachInvisible", "V21")), (setup.Phase, setup.Rows[3].Reason));
    });

    [Fact]
    public void Yes_only_asks_for_one_more_connection_and_no_ends_with_its_reason() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer);
        computer.Break(OneClickPart.Access, "change");
        computer.Answers.Enqueue("yes"); computer.Answers.Enqueue("all");
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.SameComputer);
        setup.Start();
        Until(() => setup.YesOnly);
        Assert.Equal((OneClickPhase.TiaDialog, 1), (setup.Phase, computer.Attached));
        setup.ConnectAgain(); Complete(setup);
        Assert.Equal((OneClickPhase.Done, 2, false), (setup.Phase, computer.Attached, setup.YesOnly));

        // Cancelling while TIA Portal waits for an answer ends the wait at once.
        computer.Break(OneClickPart.Access, "change"); computer.Answers.Enqueue("yes");
        computer.Recheck(); WpfContext.Drain();
        setup.Guide.OpenOneClick(); setup.Start();
        Until(() => setup.YesOnly);
        setup.Cancel(); Complete(setup);
        Assert.Equal((OneClickPhase.Start, 3), (setup.Phase, computer.Attached));

        foreach (var (answer, key) in new[] { ("no", "Env.WizardAttachDenied"), ("timeout", "Env.WizardAttachFailed"), ("used", "Env.WizardAttachInUse"),
            ("held", "Env.WizardStillHeld") })
        {
            computer.Break(OneClickPart.Access, "change"); computer.Answers.Enqueue(answer);
            computer.Recheck(); WpfContext.Drain();
            setup.Start(); Complete(setup);
            Assert.Equal(OneClickState.Failed, setup.Rows[3].State);
            Assert.Contains(Loc.Current[key], setup.Rows[3].Reason);
            if (answer == "timeout") Assert.Contains("no answer within 60 s", setup.Rows[3].Reason);
        }
    });

    // TIA Portal of another user or started as administrator: connecting would fail without saying why.
    [Fact]
    public void A_TIA_Portal_of_another_user_is_explained_before_a_connection() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer) { OtherUser = true };
        computer.Break(OneClickPart.Access, "change");
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        guide.OneClick.Choose(SetupWizardRole.SameComputer);
        guide.OneClick.Start(); Complete(guide.OneClick);
        Assert.Equal((OneClickState.Failed, 0), (guide.OneClick.Rows[3].State, computer.Attached));
        Assert.Contains(EnvironmentCheckCatalogue.Fix("tia-process-user").Resolve(), guide.OneClick.Rows[3].Reason);
        Assert.Equal(SetupWizardStep.TiaUser, guide.OneClick.FallbackStep);
    });

    [Fact]
    public void A_service_that_answers_is_left_alone_and_another_address_goes_through_its_own_question() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.VirtualMachine);
        computer.Cards.Add("10.0.0.5");
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        var setup = guide.OneClick;
        setup.Choose(SetupWizardRole.VirtualMachine);
        // Two network cards: only the user knows which one the other computer reaches.
        Assert.Equal((true, false, Loc.Current["Env.OneClickNeedAddress"]), (setup.ChooseAddress, setup.CanStart, setup.StartHint));
        // The card with a gateway is the likely one, and the address saved before is likelier; both are only proposals.
        foreach (string? saved in new[] { null, "10.0.0.5" })
        {
            computer.Gateway = "192.168.56.10"; computer.Shell.SavedService = saved == null ? null : (saved, "8765");
            string[] cards = [.. computer.Cards];
            computer.Cards.Clear(); guide.ScanAddresses(); computer.Cards.AddRange(cards);
            setup.Choose(SetupWizardRole.SameComputer); setup.Choose(SetupWizardRole.VirtualMachine);
            Assert.Equal((saved ?? computer.Gateway, true, ""), (guide.SelectedAddress!.Address, guide.SelectedAddress.Suggested, setup.StartHint));
            Assert.Contains(Loc.Current["Env.OneClickSuggested"], guide.SelectedAddress.Label);
            Assert.Single(guide.Addresses, address => address.Suggested);
        }
        guide.SelectedAddress = guide.Addresses.Single(address => address.Address == "192.168.56.10");
        Assert.Equal((true, Loc.Current["Env.OneClickNoChange"]), (setup.CanStart, setup.ChangeText));
        setup.Start(); Complete(setup);
        Assert.Equal((OneClickPhase.Done, 0), (setup.Phase, computer.Changes.Count));
        guide.OpenOneClick();
        guide.SelectedAddress = guide.Addresses.Single(address => address.Address == "10.0.0.5");
        Assert.Contains(Loc.Current["Env.OneClickChangeFirewall"], setup.ChangeText);
        setup.Start(); Complete(setup);
        Assert.Equal("remote 10.0.0.5:8765", Assert.Single(computer.Shell.Log));
        computer.Cards.Clear();
        guide.OpenOneClick(); setup.Choose(SetupWizardRole.VirtualMachine); guide.ScanAddresses(); guide.RefreshAll();
        Assert.Equal((true, false), (setup.NoAddress, setup.CanStart));
    });

    // The card names the problem and solves it; the list below does not raise it a second time, and says so again once the card is closed.
    [Fact]
    public void What_the_setup_repairs_is_no_second_alarm_while_its_card_is_open() => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer) { OtherUser = true };
        computer.Break(OneClickPart.Group, "change");
        using var pages = Pages(computer);
        var guide = Guide(pages, computer);
        var page = pages.CheckPage;
        string[] Alarms() => page.FailedChecks.Select(row => row.Check.Id).ToArray();
        // Another Windows user is nothing this setup can change, so that stays an alarm.
        Assert.Equal(["tia-process-user"], Alarms());
        Assert.Equal((1, 1), (page.EnvironmentAttentionCount, page.EnvironmentPendingCount));
        var row = Assert.Single(page.PendingChecks);
        Assert.Equal(("membership", Loc.Current["Env.OneClickInHand"], false), (row.Check.Id, row.Status, row.HasFix));
        Assert.EndsWith(Loc.Current["Env.OneClickInHand"], row.Result);
        Assert.Contains(page.EnvironmentSnapshot, entry => entry.Value == "not fine");
        guide.LeaveOneClick();
        Assert.Equal(["membership", "tia-process-user"], Alarms());
        Assert.Equal(2, page.EnvironmentAttentionCount);
        guide.OpenOneClick(); guide.Dismiss();
        Assert.Equal(2, Alarms().Length);
    });

    [Fact]
    public void The_first_page_tells_what_was_found_and_preselects_only_a_virtual_machine() => wpf.Run(() =>
    {
        foreach (bool virtualMachine in new[] { true, false })
        {
            var computer = new Computer(SetupWizardRole.VirtualMachine);
            using var pages = Pages(computer, rechecked: false);
            var guide = Guide(pages, computer);
            var setup = guide.OneClick;
            setup.VirtualMachine = () => virtualMachine;
            // Before the checks answer, nothing is promised and nothing can start.
            Assert.Equal((true, "", false), (setup.Checking, setup.ChangeText, setup.CanStart));
            guide.PageVisible = false; guide.PageVisible = true;
            WpfContext.Complete(setup.Detection);
            computer.Recheck(); WpfContext.Drain();
            Assert.Equal((virtualMachine, virtualMachine, false), (setup.Elsewhere, setup.CanStart, setup.Here));
            Assert.Equal(Loc.Current.T("Env.OneClickFound", "V21"), setup.Subtitle);
            // The user's answer is not changed again.
            setup.Choose(SetupWizardRole.SameComputer);
            guide.PageVisible = false; guide.PageVisible = true; WpfContext.Complete(setup.Detection);
            Assert.True(setup.Here);
        }
        var several = new Computer(SetupWizardRole.SameComputer) { Installed = ["20", "21"] };
        using (var pages = Pages(several))
        {
            var setup = Guide(pages, several).OneClick;
            several.Shell.OnSelectRelease = key => pages.CollaborationPage.Release = key;
            Assert.Equal((true, "V21"), (setup.SeveralReleases, setup.Release!.Name));
            setup.Release = setup.Releases.Single(choice => choice.Key == "20");
            Assert.Equal(("release 20", "V20"), (several.Shell.Log.Single(), setup.Release!.Name));
        }
        // The MCP page shows the release of another computer; here only V20 is installed, so there is nothing to choose.
        var other = new Computer(SetupWizardRole.SameComputer) { Installed = ["20"] };
        using (var pages = Pages(other))
        {
            var setup = Guide(pages, other).OneClick;
            other.Shell.OnSelectRelease = key => pages.CollaborationPage.Release = key;
            setup.Choose(SetupWizardRole.SameComputer);
            Assert.Equal((false, "V20", true), (setup.SeveralReleases, setup.Release!.Name, setup.CanStart));
            setup.Start(); Complete(setup);
            Assert.Equal((OneClickPhase.Done, "20"), (setup.Phase, pages.CollaborationPage.Release));
        }
        var none = new Computer(SetupWizardRole.SameComputer) { Installed = [] };
        using (var pages = Pages(none))
        {
            var setup = Guide(pages, none).OneClick;
            setup.Choose(SetupWizardRole.SameComputer);
            Assert.Equal((true, false, Loc.Current["Env.OneClickNoTia"]), (setup.NoTia, setup.CanStart, setup.Subtitle));
        }
    });

    [Theory]
    [InlineData("""{"version":2,"role":"SameComputer","step":"AllowList","dismissed":false,"awaitingLogon":false}""", false, SetupWizardStep.AllowList)]
    [InlineData("""{"version":2,"role":"VirtualMachine","step":"Membership","dismissed":false,"awaitingLogon":true}""", false, SetupWizardStep.Membership)]
    [InlineData("""{"version":2,"role":"Host","step":"Connect","dismissed":true,"awaitingLogon":false}""", true, SetupWizardStep.Connect)]
    [InlineData("""{"version":2,"role":"None","step":"Path","dismissed":false,"awaitingLogon":false}""", true, SetupWizardStep.Path)]
    [InlineData("""{"version":1,"step":"Deployment","dismissed":true}""", true, SetupWizardStep.Path)]
    public void The_progress_of_an_earlier_guide_stays(string file, bool oneClick, SetupWizardStep step) => wpf.Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        File.WriteAllText(StatePath, file);
        var computer = new Computer(SetupWizardRole.SameComputer);
        using var pages = Pages(computer);
        var guide = Guide(pages, computer, load: true);
        bool collapsed = guide.Collapsed;
        if (collapsed) guide.Reopen();
        Assert.Equal((oneClick, step, OneClickPhase.Start), (guide.ShowOneClick, guide.Step, guide.OneClick.Phase));
        computer.Recheck(); WpfContext.Drain();
        Assert.False(guide.OneClick.Running);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_sample_and_the_offline_demo_start_nothing(bool sample) => wpf.Run(() =>
    {
        var computer = new Computer(SetupWizardRole.SameComputer, sample) { CanFix = sample };
        computer.Break(OneClickPart.Group, "change");
        using var pages = Pages(computer);
        var setup = Guide(pages, computer).OneClick;
        setup.Choose(SetupWizardRole.SameComputer);
        Assert.Equal((false, true), (setup.CanStart, setup.Guide.HasBlockedNote));
        setup.Start(); WpfContext.Drain();
        Assert.Equal((OneClickPhase.Start, 0), (setup.Phase, computer.Changes.Count));
    });

    private static void Complete(OneClickSetupViewModel setup)
    { WpfContext.Complete(setup.Run.WaitAsync(TestDeadlines.Hang)); WpfContext.Drain(); }

    private static void Until(Func<bool> reached)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!reached()) { Assert.True(waited.Elapsed < TestDeadlines.Hang); WpfContext.Drain(); }
    }

    private static FeaturePagesViewModel Pages(Computer computer, bool rechecked = true)
    {
        var pages = new FeaturePagesViewModel(FeaturePageFixtures.Approvals(), new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), computer,
            new FeaturePageFixtures.Diagnostics(), () => SetupWizardTests.Now);
        pages.CollaborationPage.Release = "21";
        if (rechecked) { computer.Recheck(); WpfContext.Drain(); }
        return pages;
    }

    private SetupWizardViewModel Guide(FeaturePagesViewModel pages, Computer computer, bool load = false)
    {
        var guide = pages.CheckPage.Wizard;
        guide.Store = new SetupWizardStore(StatePath);
        guide.PortalRunning = () => computer.TiaRuns;
        guide.PortalUsable = () => computer.OwnTia;
        guide.OneClick.UserSid = () => computer.User;
        guide.OneClick.Now = () => computer.Now;
        guide.OneClick.ComputerId = () => computer.Id;
        computer.Shell.OneClickRuns = () => guide.OneClick.Running;
        guide.OneClick.PollDelay = TimeSpan.FromMilliseconds(5);
        guide.OneClick.VirtualMachine = () => false;
        guide.Shell = computer.Shell;
        if (load) guide.Load();
        guide.RefreshAll();
        return guide;
    }

    public void Dispose() { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }

    /// <summary>A computer whose checks, repairs, service and TIA Portal answer as scripted.</summary>
    internal sealed class Computer : ObservableObject, IEnvironmentCheckService
    {
        private readonly SetupWizardRole _role;
        private readonly Dictionary<OneClickPart, string> _broken = [];
        private string? _membership;

        internal Computer(SetupWizardRole role, bool sample = false)
        {
            _role = role;
            Shell = new Remote(this) { SampleMode = sample };
            Endpoint = role == SetupWizardRole.VirtualMachine ? "http://192.168.56.10:8765/mcp" : "http://127.0.0.1:8765/mcp";
            Shell.ServiceEndpoint = Endpoint;
        }

        internal Remote Shell { get; }
        internal string Endpoint { get; }
        internal List<string> Cards { get; } = ["192.168.56.10"];
        internal string[] Installed { get; init; } = ["21"];
        internal List<OneClickPart> Changes { get; } = [];
        internal Queue<string> Answers { get; } = new();
        internal Action<OneClickPart>? Reached;
        internal string Reason = "", Gateway = "";
        internal bool SignOutNeeded, OtherUser, OwnTia, HoldsTia;
        // The URL reservation and the firewall rule of the network address, and whether the elevated helper really makes them.
        internal bool Url = true, Firewall = true, HelperWorks = true, TiaInFront = true, OtherReleaseAllowed = true;
        internal string User = "S-1-5-21-1", Id = "computer 1", BlockedBy = "", MaybeBlockedBy = "";
        internal bool UrlTaken, Readable = true;
        internal DateTimeOffset Now = SetupWizardTests.Now;
        internal volatile bool TiaRuns = true;
        internal int Attached, WindowsOpenAfter;

        internal void Break(OneClickPart part, string how)
        {
            _broken[part] = how;
            if (part == OneClickPart.Service) { Shell.ServiceEndpoint = ""; Url = Firewall = _role != SetupWizardRole.VirtualMachine; }
        }
        /// <summary>The person agrees now, or the fault is gone: what still needs a change can be changed.</summary>
        internal void Repair()
        {
            foreach (var part in _broken.Keys.ToArray()) if (part == OneClickPart.Runtime) _broken.Remove(part); else _broken[part] = "change";
        }
        internal void SignIn(bool member) { SignOutNeeded = false; _membership = null; if (member) _broken.Remove(OneClickPart.Group); }

        public bool CanFix { get; init; } = true;
        public IReadOnlyList<EnvironmentFinding> Findings { get; private set; } = [];
        public IReadOnlyList<EnvironmentGroup> Groups { get; private set; } = [];
        public IReadOnlyList<string> LogTail => [];

        public LocalizedText Recheck()
        {
            Groups = Rows(CheckStatus.Checking); Raise(nameof(Groups));
            Publish();
            return LocalizedText.Empty;
        }

        private void Publish() => _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            Reached?.Invoke(OneClickPart.Runtime);
            bool runtime = !_broken.ContainsKey(OneClickPart.Runtime), group = !_broken.ContainsKey(OneClickPart.Group);
            bool access = !_broken.ContainsKey(OneClickPart.Access);
            if (!runtime) Reason = EnvironmentCheckCatalogue.Fix("framework").Resolve();
            Findings = [
                new("installations", Installed.Length > 0 ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, "Pass")
                    { ReleaseStates = Installed.ToDictionary(key => key, _ => "installed") },
                new("membership", group ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, _membership ?? (group ? "Pass" : "Fail"), Reason),
                new("tia-process-user", OtherUser ? EnvironmentFindingStatus.Guidance : EnvironmentFindingStatus.Pass, OtherUser ? "OtherUser" : "Pass"),
                new("openness-allowlist", access ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, access ? "Pass" : "Fail")
                    { ReleaseStates = Installed.ToDictionary(key => key, key => key != "21" ? OtherReleaseAllowed ? "match" : "missing"
                        : access ? "match" : "missing") },
                new("url", Url ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, Url ? "Pass" : "Fail"),
                new("firewall", Firewall ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, Firewall ? "Pass" : "Fail")];
            Groups = Rows(null); Raise(nameof(Groups));
        });

        private IReadOnlyList<EnvironmentGroup> Rows(CheckStatus? all) => [new(LocalizedText.Literal("TIA Portal"),
            new[] { ("framework", !_broken.ContainsKey(OneClickPart.Runtime)), ("membership", !_broken.ContainsKey(OneClickPart.Group)),
                ("tia-process-user", !OtherUser), ("openness-allowlist", !_broken.ContainsKey(OneClickPart.Access) && OtherReleaseAllowed),
                ("url", Url), ("firewall", Firewall) }
                .Select(row => new EnvironmentCheck(row.Item1, all ?? (row.Item2 ? CheckStatus.Pass : CheckStatus.Fail), LocalizedText.Literal(row.Item1),
                    LocalizedText.Literal(row.Item2 ? "fine" : "not fine"), LocalizedText.Empty, LocalizedText.Empty)
                    { CanRepair = row.Item1 == "membership" && _membership != "NewLogon" }).ToArray())];

        // The doctor beside the workbench: Windows asks for permission, then the membership waits for a sign-in or counts at once.
        public LocalizedText Fix(string checkId)
        {
            Reached?.Invoke(OneClickPart.Group);
            string how = _broken[OneClickPart.Group];
            if (how is "refused" or "failed")
            { _membership = "FixFailed"; Reason = how == "refused" ? "the permission was declined" : "the group does not exist"; }
            else
            {
                Reason = "";
                Changes.Add(OneClickPart.Group);
                if (SignOutNeeded) _membership = "NewLogon"; else { _membership = null; _broken.Remove(OneClickPart.Group); }
            }
            Publish();
            return LocalizedText.Key("Env.FixStarted");
        }

        internal sealed class Remote(Computer computer) : ISetupWizardShell
        {
            internal List<string> Log { get; } = [];
            internal string? ServiceReason;
            internal string NotRead = "";
            internal Action<string>? OnSelectRelease;
            internal DateTimeOffset Clock = SetupWizardTests.Now;
            internal ServiceConnectionsViewModel Live => field ??= new() { Now = () => Clock };
            public bool ApprovalEnabled { get; set; } = true;
            public bool SampleMode { get; init; }
            public string ServiceEndpoint { get; set; } = "";
            public bool SessionJoined => false;
            public bool HoldsTia => computer.HoldsTia;
            public (string Address, string Port)? SavedService { get; set; }
            public (string Address, string Port) SavedEndpoint => ("", "");
            public ServiceConnectionsViewModel? Connections => Live;
            public bool Confirm(string message, string title) 
            {
                // The button named every change, so a second question never stands between.
                Assert.False(OneClickRuns(), title);
                Log.Add("confirm " + title); return true;
            }
            internal Func<bool> OneClickRuns = () => false;
            public Task OpenSampleAsync() { Log.Add("sample"); return Task.CompletedTask; }
            public void Navigate(string page) => Log.Add("page " + page);
            public void DetachSession() => Log.Add("detach");
            public Task DisconnectTiaAsync() => Task.CompletedTask;
            public Task<GuidedSetupResult> ProbeServiceAsync() => Task.FromResult<GuidedSetupResult>(new(true, "answered"));
            public Task<GuidedSetupResult> ProbeRemoteAsync(string address, string port) => throw new NotSupportedException();
            public bool AutoStarts(string release, int port) => false;
            public void SetAutoStart(bool start, int port) => Log.Add("autostart");
            public Task RefreshConnectionsAsync() => Task.CompletedTask;
            public void Copy(string text) => Log.Add("copy " + text);
            public void SelectRelease(string key) { Log.Add("release " + key); OnSelectRelease?.Invoke(key); }
            public bool ShowTiaWindow() { Log.Add("show tia"); return computer.TiaInFront; }
            public Task<NetworkPermission> ReadNetworkPermissionAsync(string address, string port)
                => Task.FromResult<NetworkPermission>(address != "192.168.56.10" ? new(false, false)
                    : NotRead.Length > 0 ? NetworkPermission.NotRead(NotRead)
                    : new(computer.Url, computer.Readable ? computer.Firewall : null, computer.BlockedBy, computer.UrlTaken,
                        MaybeBlockedBy: computer.MaybeBlockedBy));
            public void OpenConnectionGuide() => Log.Add("connection guide");
            public IReadOnlyList<AdapterAddress> Addresses() => [.. computer.Cards.Select((address, index) => new AdapterAddress("Ethernet" + index,
                "Intel(R) 82574L", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse(address)) { Gateway = address == computer.Gateway })];

            public Task<GuidedSetupResult> StartLocalServiceAsync(string port) => Serve("127.0.0.1", port);
            public Task<GuidedSetupResult> RunRemoteSetupAsync(string address, string port)
            {
                // The real flow previews the two permissions, lets the elevated helper make them and then starts the service.
                Log.Add("remote " + address + ":" + port);
                if (computer.HelperWorks && address == "192.168.56.10"
                        && computer._broken.GetValueOrDefault(OneClickPart.Service) is not ("refused" or "failed"))
                    computer.Url = computer.Firewall = true;
                return Serve(address, port);
            }

            private async Task<GuidedSetupResult> Serve(string address, string port)
            {
                computer.Reached?.Invoke(OneClickPart.Service);
                await Task.Yield();
                if (computer._broken.TryGetValue(OneClickPart.Service, out string? how) && how is "refused" or "failed")
                    return new(false, computer.Reason = ServiceReason
                        ?? (how == "refused" ? "you cancelled the preview" : "port 8765 is used by nginx"));
                computer._broken.Remove(OneClickPart.Service);
                computer.Changes.Add(OneClickPart.Service);
                ServiceEndpoint = "http://" + address + ":" + port + "/mcp";
                return new(true, "ready");
            }

            // TIA Portal with its question. Whatever is answered, the session of the guide lets go of it.
            public async Task<FirstAttachResult> AttachProcessAsync()
            {
                computer.Attached++;
                computer.Reached?.Invoke(OneClickPart.Access);
                computer.HoldsTia = true;
                await Task.Yield();
                computer.HoldsTia = false;
                if (!computer.TiaRuns || computer.WindowsOpenAfter > 0)
                { if (computer.WindowsOpenAfter != int.MaxValue) computer.WindowsOpenAfter--; return new(FirstAttachOutcome.NoProcess); }
                string how = computer._broken.GetValueOrDefault(OneClickPart.Access, "change");
                string answer = computer.Answers.Count > 0 ? computer.Answers.Dequeue() : how switch { "refused" => "no", "failed" => "timeout", _ => "all" };
                switch (answer)
                {
                    case "no": computer.Reason = Loc.Current["Env.WizardAttachDenied"]; return new(FirstAttachOutcome.AccessDenied);
                    case "timeout": return new(FirstAttachOutcome.Failed, computer.Reason = "no answer within 60 s");
                    case "used": return new(FirstAttachOutcome.ProcessInUse);
                    case "held": return new(FirstAttachOutcome.Connected, Released: false);
                    case "yes": return new(FirstAttachOutcome.Connected);
                    default:
                        computer._broken.Remove(OneClickPart.Access);
                        computer.Changes.Add(OneClickPart.Access);
                        return new(FirstAttachOutcome.Connected);
                }
            }
        }
    }
}
