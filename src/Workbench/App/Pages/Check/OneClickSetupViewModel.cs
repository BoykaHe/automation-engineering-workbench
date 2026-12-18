using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

public enum OneClickPhase { Start, Running, SignOut, StartTia, TiaDialog, Done }
public enum OneClickPart { Runtime, Group, Service, Access }
public enum OneClickState { Waiting, Working, Done, Attention, Failed, NotChecked }

public sealed record SetupReleaseChoice(string Key, string Name);

/// <summary>One of the four rows of the running setup.</summary>
public sealed class OneClickRow(OneClickPart part) : ObservableObject
{
    public OneClickPart Part { get; } = part;
    public OneClickState State { get; private set; }
    /// <summary>Why the row failed and what to do; empty otherwise.</summary>
    public string Reason { get; private set; } = "";
    public bool HasReason => State == OneClickState.Failed && Reason.Length > 0;
    public string Title => Loc.Current[Part switch
    {
        OneClickPart.Runtime => "Env.OneClickRuntime",
        OneClickPart.Group => "Env.OneClickGroup",
        OneClickPart.Service => "Env.OneClickService",
        _ => "Env.OneClickAccess",
    }];
    public string Word => Loc.Current[State switch
    {
        OneClickState.Waiting => "Env.OneClickStateWaiting",
        OneClickState.Working => "Env.OneClickStateWorking",
        OneClickState.Done => "Env.OneClickStateDone",
        OneClickState.Attention => "Env.OneClickStateAttention",
        OneClickState.NotChecked => "Env.OneClickStateNotChecked",
        _ => "Env.OneClickStateFailed",
    }];
    public string Glyph => State switch { OneClickState.Done => "✓", OneClickState.Failed => "!", OneClickState.Waiting => "",
        OneClickState.NotChecked => "?", _ => "…" };
    public string AccessibleName => Title + " · " + Word + (HasReason ? " · " + Reason : "");

    internal void Update(OneClickState state, string reason = "") { State = state; Reason = reason; Raise(string.Empty); }
    internal void Refresh() => Raise(string.Empty);
}

/// <summary>
/// The setup behind one button (ADR 0061 D5): it runs the actions of the setup guide's own steps in order and stops only for what a
/// person has to do. It has no check and no change of its own. Every run checks first, so a repeated click, a retry or a run after a
/// crash does only what is still missing.
/// </summary>
public sealed class OneClickSetupViewModel : ObservableObject
{
    private readonly SetupWizardViewModel _guide;
    private CancellationTokenSource? _stop;
    private TaskCompletionSource? _connectAgain;
    private bool _stopping, _resuming, _detected, _detecting;
    // What the page listed when the button was clicked.
    private string _agreed = "";
    // The list as the page shows it now; the computer can be ahead of it.
    private string _shown = "";
    private bool _notResumed, _changedSince;
    private NetworkPermission? _permission;
    private (string Address, string Port) _permissionOf;
    private OneClickPhase _phase;

    internal OneClickSetupViewModel(SetupWizardViewModel guide)
    {
        _guide = guide;
        Rows = Enum.GetValues<OneClickPart>().Select(part => new OneClickRow(part)).ToArray();
    }

    internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;
    internal Func<string> UserSid { get; set; } = () => System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "";
    internal Func<string> ComputerId { get; set; } = WindowsEnvironmentSources.ComputerId;
    internal static readonly TimeSpan WaitLimit = TimeSpan.FromHours(24);
    internal Func<bool> VirtualMachine { get; set; } = WindowsEnvironmentSources.IsVirtualMachine;
    internal TimeSpan PollDelay { get; set; } = TimeSpan.FromSeconds(2);
    // How often a TIA Portal that runs is asked again until its interface can be reached.
    internal int WindowPolls { get; set; } = 60;

    /// <summary>Raised when another screen appeared; the view moves focus to the text that needs the user.</summary>
    internal event EventHandler? Presented;

    public IReadOnlyList<OneClickRow> Rows { get; }
    public OneClickPhase Phase => _phase;
    public bool IsStart => _phase == OneClickPhase.Start;
    public bool IsRunning => _phase == OneClickPhase.Running;
    public bool IsSignOut => _phase == OneClickPhase.SignOut;
    public bool IsStartTia => _phase == OneClickPhase.StartTia;
    public bool IsTiaDialog => _phase == OneClickPhase.TiaDialog;
    public bool IsDone => _phase == OneClickPhase.Done;
    /// <summary>A run is under way, also while it waits for the user.</summary>
    public bool Running => _stop != null;
    public bool Stopping => _stopping;
    /// <summary>The last page has its own button.</summary>
    public bool CanClose => !Running && !IsDone;
    /// <summary>After a cancelled question there is nothing left to press.</summary>
    public bool ShowCancel => Running && !IsDialogCancelled;
    /// <summary>The URL reservation or the firewall rule could not be read, so the last page does not claim that they are fine.</summary>
    public string NotCheckedText => _permission?.MaybeBlockedBy is { Length: > 0 } rule
        ? Loc.Current.T("Env.FirewallMaybeBlocked", rule) : Loc.Current["Env.OneClickNetworkNotChecked"]
            + (_permission?.NotReadReason is { Length: > 0 } reason ? "\n" + reason : "");
    /// <summary>What no check here can see: a firewall that ignores the rule, or another security program.</summary>
    public string StillNoClient => Elsewhere && Uri.TryCreate(Address, UriKind.Absolute, out var url)
        ? Loc.Current.T("Env.OneClickStillNoClient", url.Port) : "";
    public bool NetworkNotChecked => Rows.Any(row => row.State == OneClickState.NotChecked);
    public bool CanCancel => Running && !_stopping;
    /// <summary>TIA Portal still asks although the user cancelled; only the answer there or its time limit closes the question.</summary>
    public bool IsDialogCancelled => IsTiaDialog && _stopping;
    public bool IsQuestion => IsTiaDialog && !_stopping;
    /// <summary>The run continues a click from before the sign-in.</summary>
    public bool Resumed { get; private set; }
    public bool ShowResumed => Resumed && Running;
    /// <summary>Windows kept the TIA Portal window where it is.</summary>
    public bool TiaRefused { get; private set; }
    public string FailureReason => Rows.FirstOrDefault(row => row.State == OneClickState.Failed)?.Reason ?? "";
    public bool HasFailure => Rows.Any(row => row.State == OneClickState.Failed);

    public string Title => _phase switch
    {
        OneClickPhase.Start => Loc.Current["Env.OneClickTitle"],
        OneClickPhase.Running => Loc.Current[HasFailure ? "Env.OneClickStopped" : _stopping ? "Env.OneClickStopping" : "Env.OneClickRunning"],
        OneClickPhase.SignOut => Loc.Current["Env.OneClickSignOut"],
        OneClickPhase.StartTia => Loc.Current.T("Env.OneClickStartTia", "TIA Portal " + (Release?.Name ?? _guide.SelectedReleaseName)),
        OneClickPhase.TiaDialog => Loc.Current[_stopping ? "Env.OneClickDialogCancelled" : "Env.OneClickDialog"],
        _ => Loc.Current["Env.OneClickDone"],
    };

    // ---- the start page: what was found, the one question and what would change

    /// <summary>The checks have not answered yet, so nothing can be promised.</summary>
    public bool Checking => _guide.Checking || !_guide.HasChecks;
    private readonly RowPool<SetupReleaseChoice> _releaseRows = new();
    public IReadOnlyList<SetupReleaseChoice> Releases { get; private set; } = [];
    public bool SeveralReleases => !Checking && Releases.Count > 1;
    // The MCP page can have a release selected that only another computer has. A single installed one needs no choice.
    public bool NoTia => !Checking && Releases.Count == 0;
    public bool AskWhere => !NoTia;
    public SetupReleaseChoice? Release
    {
        get => Releases.FirstOrDefault(choice => choice.Key == _guide.SelectedRelease) ?? (Releases.Count == 1 ? Releases[0] : null);
        set { if (value != null && value.Key != _guide.SelectedRelease) { _guide.Shell?.SelectRelease(value.Key); _guide.RefreshAll(); } }
    }
    public string Subtitle => Checking ? Loc.Current["Env.Checking"] : NoTia ? Loc.Current["Env.OneClickNoTia"]
        // With several, the list beside the text shows the one in use.
        : SeveralReleases ? Loc.Current.T("Env.OneClickFound", "").TrimEnd()
        : Loc.Current.T("Env.OneClickFound", Release!.Name);

    public bool Here => _guide.Role == SetupWizardRole.SameComputer;
    public bool Elsewhere => _guide.Role == SetupWizardRole.VirtualMachine;
    /// <summary>The AI client is on this computer, or on another one. Choosing changes nothing yet.</summary>
    public void Choose(SetupWizardRole role)
    {
        if (Running || role is not (SetupWizardRole.SameComputer or SetupWizardRole.VirtualMachine)) return;
        _detected = true;
        Forget();
        _guide.SetRole(role);
        if (Elsewhere) _guide.ScanAddresses();
        _guide.RefreshAll();
    }
    /// <summary>Several network cards: only the user knows which one the other computer reaches.</summary>
    public bool ChooseAddress => Elsewhere
        && (_guide.Addresses.Count > 1 || _guide.Addresses.Count == 1 && _guide.SelectedAddress == null);
    public bool NoAddress => Elsewhere && _guide.Addresses.Count == 0;

    // The URL reservation and the firewall rule of the chosen address. The environment check looks at the address saved last, which can be
    // another one.
    internal Task PermissionRead { get; private set; } = Task.CompletedTask;
    internal void ReadPermission()
    {
        var chosen = (_guide.SelectedAddress?.Address ?? "", _guide.Port.Trim());
        if (chosen != _permissionOf) _permission = null;
        _permissionOf = chosen;
        if (Elsewhere && chosen.Item1.Length > 0 && _guide.Shell is { } shell) PermissionRead = Read(shell);
        async Task Read(ISetupWizardShell source)
        {
            var found = await source.ReadNetworkPermissionAsync(chosen.Item1, chosen.Item2);
            if (_permissionOf != chosen) return;
            _permission = found;
            _guide.RefreshAll();
        }
    }
    private bool Reachable => Here || _permission is { Url: true, Firewall: true, BlockedBy: "" };
    private string NetworkObstacle => !Elsewhere || _permission is not { } found ? "" : found.BlockedBy.Length > 0
        ? Loc.Current.T("Env.FirewallBlocked", found.BlockedBy) : found.UrlTaken ? Loc.Current["Env.UrlTaken"] : "";
    private bool PermissionKnown => !Elsewhere || _guide.SelectedAddress == null || _permission != null;

    // Every change the click would make, with a code that is compared after a sign-in. Taken from the checks; nothing is changed yet.
    // Null while that is not known, which is not the same as nothing.
    private (string Code, string Text)[]? Planned()
    {
        if (Checking || NoTia || !Here && !Elsewhere || !PermissionKnown) return null;
        var changes = new List<(string, string)>();
        void Add(string code, string text) => changes.Add((code, text));
        if (_guide.MembershipResult == "NewLogon") Add("sign-out", Loc.Current["Env.OneClickChangeSignOut"]);
        else if (NeedsGroup) Add("group", Loc.Current["Env.OneClickChangeGroup"]);
        if (Elsewhere && _permission?.Url != true) Add("url", Loc.Current["Env.OneClickChangeUrl"]);
        if (Elsewhere && _permission?.Firewall != true) Add("firewall", Loc.Current["Env.OneClickChangeFirewall"]);
        if (!ServiceRuns)
        {
            if (_guide.ServiceUrl.Length == 0) Add("service", Loc.Current["Env.OneClickChangeService"]);
            else Add("move " + _guide.ServiceUrl, Loc.Current.T("Env.OneClickChangeMove", new Uri(_guide.ServiceUrl).Authority,
                (Here ? ConfigCore.LoopbackAddress : _guide.SelectedAddress?.Address) + ":" + _guide.Port.Trim()));
        }
        if (_guide.ToneOf(SetupWizardStep.AllowList) != FeatureTone.Success) Add("access", Loc.Current["Env.OneClickChangeAccess"]);
        return [.. changes];
    }
    /// <summary>What a click on the button would change on this computer.</summary>
    public IReadOnlyList<string> Changes => Planned()?.Select(change => change.Text).ToArray() ?? [];
    private string Codes => string.Join("\n", (Planned() ?? []).Select(change => change.Code));
    // Nothing beyond what the page had listed. Joining the group always brings the sign-out with it.
    private bool WithinList(string agreed) => agreed.Split('\n') is var listed && Planned()?.All(change => listed.Contains(change.Code)
        || change.Code == "sign-out" && listed.Contains("group")) == true;
    private bool NeedsGroup => _guide.ToneOf(SetupWizardStep.Membership) != FeatureTone.Success && _guide.MembershipResult != "NewLogon";
    private bool ServiceRuns => _guide.RoleUrl.Length > 0 && AtChosenAddress;
    public string ChangeText => Checking || NoTia || !Here && !Elsewhere || !PermissionKnown ? "" : Changes.Count == 0 ? Loc.Current["Env.OneClickNoChange"]
        : Loc.Current.T("Env.OneClickChanges", string.Join(Loc.Current["Config.ListSeparator"], Changes));
    public bool HasChangeText => ChangeText.Length > 0;
    /// <summary>The exact command behind the short line, for its tooltip.</summary>
    public string? ChangeDetail => HasChangeText && NeedsGroup ? _guide.JoinDetail : null;
    public bool CanStart => !Running && !_resuming && !Checking && PermissionKnown && Release != null
        && (Here || Elsewhere && _guide.SelectedAddress != null) && _guide.FixesAvailable;
    /// <summary>What the user still has to choose before the button works.</summary>
    public string StartHint => Checking || NoTia ? "" : !PermissionKnown ? Loc.Current["Env.Checking"]
        : !Here && !Elsewhere ? Loc.Current["Env.OneClickNeedWhere"]
        : Elsewhere && _guide.LostAddress.Length > 0 ? Loc.Current.T("Env.OneClickAddressGone", _guide.LostAddress)
        : ChooseAddress && _guide.SelectedAddress == null ? Loc.Current["Env.OneClickNeedAddress"] : "";
    /// <summary>Why a setup that waited for the sign-in did not go on.</summary>
    public string Notice => _notResumed ? Loc.Current["Env.OneClickNotResumed"] : _changedSince ? Loc.Current["Env.OneClickChangedSince"] : "";
    public bool HasNotice => _notResumed || _changedSince;
    public SetupWizardViewModel Guide => _guide;

    // ---- the last page

    public string Address => _guide.RoleUrl;
    public bool ApprovalOff => _guide.Shell?.ApprovalEnabled == false;

    /// <summary>TIA Portal was told "Yes", which allows one connection only; the user connects once more.</summary>
    public bool YesOnly => _connectAgain != null;

    /// <summary>Where the run is, in one line for a screen reader: the rows that changed are read, not the whole list.</summary>
    public string Progress => IsRunning && (RowIn(OneClickState.Failed) ?? RowIn(OneClickState.Working)
        ?? RowIn(OneClickState.Attention)
        ?? Rows.LastOrDefault(row => row.State is OneClickState.Done or OneClickState.NotChecked)) is { } row ? row.AccessibleName : "";
    private OneClickRow? RowIn(OneClickState state) => Rows.FirstOrDefault(row => row.State == state);

    /// <summary>The click that waits for the next sign-in; null when none does. Saved with the guide's state.</summary>
    internal OneClickWait? Waiting { get; private set; }
    /// <summary>Takes over a click from before the sign-in: only of this user, and only for a day.</summary>
    internal void Load(OneClickWait? waiting)
    {
        Waiting = waiting is { } click && click.User.Length > 0 && click.User == UserSid()
            && click.Computer.Length > 0 && click.Computer == ComputerId()
            // Further ahead than a click can reach, so the clock was set back.
            && click.Until > Now() && click.Until <= Now() + WaitLimit ? click : null;
        _phase = Waiting != null ? OneClickPhase.SignOut : OneClickPhase.Start;
    }
    /// <summary>The user left the button: what was clicked before no longer counts.</summary>
    internal void Forget()
    {
        Waiting = null; _notResumed = _changedSince = false;
        if (_phase == OneClickPhase.SignOut) _phase = OneClickPhase.Start;
    }

    /// <summary>Back to the first page, which shows the computer as it is now.</summary>
    internal void Reset()
    {
        if (Running) return;
        foreach (var row in Rows) row.Update(OneClickState.Waiting);
        _phase = Waiting != null ? OneClickPhase.SignOut : OneClickPhase.Start;
    }

    /// <summary>The page is on screen. A virtual machine preselects its answer once; any other answer is the user's.</summary>
    internal void OnShown()
    {
        if (!_guide.ShowOneClick || Running) return;
        if (Elsewhere && _guide.Addresses.Count == 0) _guide.ScanAddresses();
        ReadPermission();
        if (!_detected && !_detecting && _guide.Role == SetupWizardRole.None) Detection = Detect();
    }

    internal Task Detection { get; private set; } = Task.CompletedTask;
    private async Task Detect()
    {
        _detecting = true;
        bool virtualMachine = await Task.Run(VirtualMachine);
        _detecting = false;
        if (_detected || _guide.Role != SetupWizardRole.None || !_guide.ShowOneClick) return;
        _detected = true;
        if (virtualMachine) Choose(SetupWizardRole.VirtualMachine);
    }

    // After the sign-out that joining the group needs, the clicked setup goes on as soon as the first checks confirm the membership. It asks
    // Windows for nothing by itself: a membership that is still missing waits for the user's click.
    internal void OnChecksChanged()
    {
        if (Running || _resuming || _guide.Shell == null) return;
        if (_guide.ShowOneClick) ReadPermission();
        if (Waiting is not { } click || _guide.MembershipResult is null or "NewLogon" or "Unknown") return;
        if (_guide.ToneOf(SetupWizardStep.Membership) == FeatureTone.Success) { Run = Resume(click); return; }
        Waiting = null;
        Fail(Row(OneClickPart.Group), _guide.Reason(SetupWizardStep.Membership));
        _guide.SaveOneClick();
        Present(OneClickPhase.Running);
    }

    // Goes on only with what the page had listed before the click. Anything else is a new question.
    private async Task Resume(OneClickWait click)
    {
        bool same = false;
        _resuming = true;
        try
        {
            if (_guide.SelectedRelease != click.Release && _guide.InstalledKeys.Contains(click.Release)) _guide.Shell?.SelectRelease(click.Release);
            await _guide.EnterForOneClick(ServiceStep);
            if (Elsewhere)
            {
                _guide.SelectedAddress = _guide.Addresses.FirstOrDefault(address => address.Address == click.Address);
                _guide.Port = click.Port;
                ReadPermission();
                await PermissionRead;
            }
            same = Waiting == click && click.Until > Now() && _guide.SelectedRelease == click.Release && _guide.Role == click.Role
                && (Here || _guide.SelectedAddress?.Address == click.Address)
                && WithinList(click.Changes);
        }
        finally { _resuming = false; }
        // The click is used up before anything happens, so neither a crash nor a second window repeats it.
        if (same && _guide.ClaimWaiting(click)) { _agreed = click.Changes; await RunAsync(resumed: true); return; }
        // Put away or left for the steps meanwhile.
        if (Waiting != click && !same) return;
        Forget();
        _notResumed = true;
        _guide.SaveOneClick();
        Present(OneClickPhase.Start);
    }

    /// <summary>The last run.</summary>
    internal Task Run { get; private set; } = Task.CompletedTask;
    /// <summary>Starts, or starts again from the top after a failure; what is done already is only confirmed.</summary>
    public void Start() { if (!CanStart) return; Release = Release;
        // After a failure the page shows no list, so the one from before the first click still counts.
        if (IsStart) _agreed = _shown;
        Run = RunAsync(resumed: false); }

    /// <summary>Stops after the step that is under way. A wait for the user ends at once.</summary>
    public void Cancel()
    {
        if (!CanCancel) return;
        _stopping = true;
        _stop!.Cancel();
        // The title says it at once, also while TIA Portal still waits for its answer.
        Present(_phase);
    }

    /// <summary>Brings the TIA Portal that asks to the front, or says that Windows did not allow it.</summary>
    public void ShowTia()
    {
        TiaRefused = _guide.Shell?.ShowTiaWindow() == false;
        Raise(string.Empty);
    }

    public void ConnectAgain() => _connectAgain?.TrySetResult();

    /// <summary>The step of the guide that handles what stopped the setup.</summary>
    internal SetupWizardStep FallbackStep => Rows.FirstOrDefault(row => row.State is OneClickState.Failed or OneClickState.Attention)?.Part switch
    {
        OneClickPart.Runtime => RuntimeStep,
        OneClickPart.Group => SetupWizardStep.Membership,
        OneClickPart.Service => ServiceStep,
        OneClickPart.Access => _guide.ToneOf(SetupWizardStep.TiaUser) == FeatureTone.Warning ? SetupWizardStep.TiaUser : SetupWizardStep.AllowList,
        _ => SetupWizardStep.Path,
    };
    private SetupWizardStep RuntimeStep => _guide.ToneOf(SetupWizardStep.Release) == FeatureTone.Success ? SetupWizardStep.Framework
        : SetupWizardStep.Release;
    private SetupWizardStep ServiceStep => Here ? SetupWizardStep.Service : SetupWizardStep.Deployment;

    private OneClickRow Row(OneClickPart part) => Rows[(int)part];

    private async Task RunAsync(bool resumed)
    {
        using var stop = new CancellationTokenSource();
        _stop = stop;
        _stopping = false;
        Waiting = null; _notResumed = _changedSince = false; Resumed = resumed;
        foreach (var row in Rows) row.Update(OneClickState.Waiting);
        var current = Row(OneClickPart.Runtime);
        current.Update(OneClickState.Working);
        Present(OneClickPhase.Running);
        bool completed = false, changed = false;
        try
        {
            await _guide.RecheckAsync();
            await _guide.EnterForOneClick(ServiceStep);
            // The network card is gone since the page showed it: the first page asks again.
            if (Elsewhere && _guide.SelectedAddress == null) { Reset(stopped: true); return; }
            ReadPermission();
            await PermissionRead;
            stop.Token.ThrowIfCancellationRequested();
            // The checks are new. What would change beyond the list on the page needs another click.
            if (!WithinList(_agreed)) { Reset(stopped: true); _changedSince = true; return; }
            // Everything that is fine already is ticked at once.
            foreach (var row in Rows) if (Confirmed(row.Part)) row.Update(Finished(row.Part));
            foreach (var row in Rows)
            {
                stop.Token.ThrowIfCancellationRequested();
                current = row;
                if (row.State is OneClickState.Done or OneClickState.NotChecked) continue;
                row.Update(OneClickState.Working);
                _guide.RefreshAll();
                if (!await Configure(row, stop.Token)) return;
                row.Update(Finished(row.Part));
                changed = true;
                if (_phase != OneClickPhase.Running) Present(OneClickPhase.Running);
            }
            if (changed) await _guide.RecheckAsync();
            stop.Token.ThrowIfCancellationRequested();
            if (_guide.StillFailing is { } open)
            {
                current = Row(open.Id switch { "membership" => OneClickPart.Group, "openness-allowlist" => OneClickPart.Access, _ => OneClickPart.Service });
                Fail(current, open.Text);
                return;
            }
            await _guide.EnterForOneClick(Here ? SetupWizardStep.Connect : SetupWizardStep.Finish);
            completed = true;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            /* swallow(ui): the user cancelled; the first page is back and what was done stays done */
            Reset(stopped: true);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Fail(current, error.Message); }
        finally
        {
            _stop = null; _connectAgain = null; _stopping = false;
            _guide.SaveOneClick();
            Present(completed ? OneClickPhase.Done : _phase);
        }
    }

    // A block rule that may be meant for another network does not stop the setup, and the row does not call it fine either.
    private OneClickState Finished(OneClickPart part) => part == OneClickPart.Service && Elsewhere
        && (!Reachable || _permission is { MaybeBlockedBy.Length: > 0 }) ? OneClickState.NotChecked : OneClickState.Done;

    private void Reset(bool stopped)
    {
        foreach (var row in Rows) row.Update(OneClickState.Waiting);
        if (stopped) _phase = OneClickPhase.Start;
    }

    private bool Confirmed(OneClickPart part) => part switch
    {
        OneClickPart.Runtime => _guide.ToneOf(SetupWizardStep.Release) == FeatureTone.Success
            && _guide.ToneOf(SetupWizardStep.Framework) == FeatureTone.Success,
        OneClickPart.Group => _guide.ToneOf(SetupWizardStep.Membership) == FeatureTone.Success,
        // A service that answers stays as it is. Only another address chosen here makes it a change, and that flow asks before it stops one.
        // Its own computer always reaches it, so for another one the URL reservation and the firewall rule count as well.
        OneClickPart.Service => _guide.ToneOf(ServiceStep) == FeatureTone.Success && AtChosenAddress && Reachable,
        _ => _guide.ToneOf(SetupWizardStep.AllowList) == FeatureTone.Success,
    };
    private bool AtChosenAddress => Here || _guide.SelectedAddress is not { } chosen || new Uri(_guide.RoleUrl).Host == chosen.Address;

    // True when the row is done now; false when it failed or waits for a sign-out.
    private async Task<bool> Configure(OneClickRow row, CancellationToken token)
    {
        switch (row.Part)
        {
            case OneClickPart.Runtime:
                return Fail(row, _guide.Reason(RuntimeStep));
            case OneClickPart.Group:
                return await JoinGroup(row, token);
            case OneClickPart.Service:
                await _guide.EnterForOneClick(ServiceStep);
                var action = Here ? SetupWizardAction.StartLocal : SetupWizardAction.RunRemoteSetup;
                // Neither of the two is this setup's to change, and Windows would refuse or ignore what it makes beside them.
                if (NetworkObstacle is { Length: > 0 } obstacle) return Fail(row, obstacle);
                if (!_guide.CanRun(action)) return Fail(row, _guide.HasBlockedNote ? _guide.BlockedNote : _guide.Reason(ServiceStep));
                await _guide.Execute(action);
                if (_guide.Setup is not { Ready: true }) return Fail(row, _guide.Setup?.Message ?? _guide.ResultOf(ServiceStep));
                ReadPermission();
                await PermissionRead;
                if (NetworkObstacle is { Length: > 0 } remaining) return Fail(row, remaining);
                if (Elsewhere && _permission?.Url == false) return Fail(row, Loc.Current["Env.UrlMissing"]);
                return !Elsewhere || _permission?.Firewall != false || Fail(row, Loc.Current.T("Env.FirewallPortMissing", _guide.Port.Trim()));
            default:
                return await AllowAccess(row, token);
        }
    }

    private async Task<bool> JoinGroup(OneClickRow row, CancellationToken token)
    {
        await _guide.EnterForOneClick(SetupWizardStep.Membership);
        if (_guide.MembershipResult != "NewLogon")
        {
            if (!_guide.CanRun(SetupWizardAction.JoinGroup)) return Fail(row, _guide.Reason(SetupWizardStep.Membership));
            var repaired = _guide.NextChecks();
            await _guide.Execute(SetupWizardAction.JoinGroup);
            // Only a repair that began brings new results.
            if (_guide.ResultOf(SetupWizardStep.Membership) is var said && said != Loc.Current["Env.FixStarted"]) return Fail(row, said);
            await repaired;
            token.ThrowIfCancellationRequested();
            if (Confirmed(OneClickPart.Group)) return true;
        }
        if (_guide.MembershipResult != "NewLogon") return Fail(row, _guide.Reason(SetupWizardStep.Membership));
        // The membership counts from the next sign-in on; the setup goes on by itself then.
        row.Update(OneClickState.Attention);
        Waiting = new(UserSid(), _guide.Role, _guide.SelectedRelease, _guide.SelectedAddress?.Address ?? "", _guide.Port.Trim(), _agreed,
            Now() + WaitLimit, ComputerId());
        _phase = OneClickPhase.SignOut;
        return false;
    }

    private async Task<bool> AllowAccess(OneClickRow row, CancellationToken token)
    {
        await _guide.EnterForOneClick(SetupWizardStep.AllowList);
        for (int polls = 0; ; )
        {
            token.ThrowIfCancellationRequested();
            if (_guide.ShowJoinedSession) return Fail(row, Loc.Current["Env.WizardSessionJoined"]);
            row.Update(OneClickState.Attention);
            if (!await TiaRuns())
            {
                Present(OneClickPhase.StartTia);
                do await Task.Delay(PollDelay, token); while (!await TiaRuns());
                await _guide.RecheckAsync();
                token.ThrowIfCancellationRequested();
            }
            // Another user's TIA Portal does not matter while one of this user runs beside it.
            if (_guide.ToneOf(SetupWizardStep.TiaUser) == FeatureTone.Warning && !await Probe(_guide.PortalUsable))
                return Fail(row, _guide.Reason(SetupWizardStep.TiaUser));
            if (!_guide.CanRun(SetupWizardAction.AttachTia)) return Fail(row, _guide.BlockedNote);
            // While TIA Portal still opens there is no question to show.
            if (polls == 0) Present(OneClickPhase.TiaDialog);
            var checks = _guide.NextChecks();
            await _guide.Execute(SetupWizardAction.AttachTia);
            string said = _guide.ResultOf(SetupWizardStep.AllowList);
            if (_guide.LastAttach is not { } result) return Fail(row, said);
            await checks;
            token.ThrowIfCancellationRequested();
            if (result.Outcome == FirstAttachOutcome.NoProcess)
            {
                if (++polls > WindowPolls) return Fail(row, said);
                Present(OneClickPhase.StartTia);
                await Task.Delay(PollDelay, token);
                continue;
            }
            // Connected but not seen to be free again: the AI client could not use it. The step's own words say which.
            if (result.Outcome != FirstAttachOutcome.Connected || result.Released != true) return Fail(row, said);
            // An access setting that cannot be read is no reason to ask again: the connection itself worked.
            if (_guide.ToneOf(SetupWizardStep.AllowList) != FeatureTone.Warning) return true;
            _connectAgain = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Present(OneClickPhase.TiaDialog);
            await _connectAgain.Task.WaitAsync(token);
            _connectAgain = null;
            polls = 0;
        }
    }

    private Task<bool> TiaRuns() => Probe(_guide.PortalRunning);
    private static async Task<bool> Probe(Func<bool> read)
    {
        try { return await Task.Run(read); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { /* swallow(env-probe): an unreadable process list is no reason to wait; the connection reports what it finds */ return true; }
    }

    private bool Fail(OneClickRow row, string reason)
    {
        row.Update(OneClickState.Failed, reason.Trim().Length > 0 ? reason : Loc.Current["Env.OneClickNoReason"]);
        _phase = OneClickPhase.Running;
        return false;
    }

    private void Present(OneClickPhase phase)
    {
        _phase = phase;
        TiaRefused = false;
        _guide.RefreshAll();
        Presented?.Invoke(this, EventArgs.Empty);
    }

    internal void Refresh()
    {
        // The service ended after the setup: there is no address to show, so the first page offers to start it again.
        if (IsDone && Address.Length == 0) Reset();
        var releases = _guide.InstalledKeys
            .Select(key => new SetupReleaseChoice(key, TiaMcp.Versioning.TiaVersionCatalog.Get(key).Label(Loc.Current.IsChinese)))
            .Select(_releaseRows.Keep).ToArray();
        // The same list instance keeps the selection of the list on screen.
        if (!releases.SequenceEqual(Releases)) Releases = releases;
        foreach (var row in Rows) row.Refresh();
        _shown = Codes;
        Raise(string.Empty);
    }
}
