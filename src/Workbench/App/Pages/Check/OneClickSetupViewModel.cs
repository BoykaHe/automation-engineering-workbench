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
public enum OneClickState { Waiting, Working, Done, Attention, Failed }

public sealed record SetupReleaseChoice(string Key, string Name);

/// <summary>One of the four rows of the running setup.</summary>
public sealed class OneClickRow(OneClickPart part) : ObservableObject
{
    public OneClickPart Part { get; } = part;
    public OneClickState State { get; private set; }
    /// <summary>Why the row failed and what to do; empty otherwise.</summary>
    public string Reason { get; private set; } = "";
    public bool HasReason => Reason.Length > 0;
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
        _ => "Env.OneClickStateFailed",
    }];
    public string Glyph => State switch { OneClickState.Done => "✓", OneClickState.Failed => "!", OneClickState.Waiting => "", _ => "…" };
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
    private bool _stopping, _resume, _detected, _detecting;
    private OneClickPhase _phase;

    internal OneClickSetupViewModel(SetupWizardViewModel guide)
    {
        _guide = guide;
        Rows = Enum.GetValues<OneClickPart>().Select(part => new OneClickRow(part)).ToArray();
    }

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
    public bool CanCancel => Running && !_stopping;
    public bool HasFailure => Rows.Any(row => row.State == OneClickState.Failed);

    public string Title => _phase switch
    {
        OneClickPhase.Start => Loc.Current["Env.OneClickTitle"],
        OneClickPhase.Running => Loc.Current[HasFailure ? "Env.OneClickStopped" : _stopping ? "Env.OneClickStopping" : "Env.OneClickRunning"],
        OneClickPhase.SignOut => Loc.Current["Env.OneClickSignOut"],
        OneClickPhase.StartTia => Loc.Current.T("Env.OneClickStartTia", "TIA Portal " + (Release?.Name ?? _guide.SelectedReleaseName)),
        OneClickPhase.TiaDialog => Loc.Current["Env.OneClickDialog"],
        _ => Loc.Current["Env.OneClickDone"],
    };

    // ---- the start page: what was found, the one question and what would change

    /// <summary>The checks have not answered yet, so nothing can be promised.</summary>
    public bool Checking => _guide.Checking || !_guide.HasChecks;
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
        _guide.SetRole(role);
        if (Elsewhere) _guide.ScanAddresses();
        _guide.RefreshAll();
    }
    /// <summary>Several network cards: only the user knows which one the other computer reaches.</summary>
    public bool ChooseAddress => Elsewhere && _guide.Addresses.Count > 1;
    public bool NoAddress => Elsewhere && _guide.Addresses.Count == 0;

    /// <summary>What a click on the button would change on this computer, taken from the checks.</summary>
    public IReadOnlyList<string> Changes
    {
        get
        {
            if (Checking || NoTia || !Here && !Elsewhere) return [];
            var changes = new List<string>();
            if (NeedsGroup) changes.Add(Loc.Current["Env.OneClickChangeGroup"]);
            if (!ServiceRuns)
            {
                if (Elsewhere) changes.Add(Loc.Current["Env.OneClickChangeFirewall"]);
                changes.Add(Loc.Current["Env.OneClickChangeService"]);
            }
            return changes;
        }
    }
    private bool NeedsGroup => _guide.ToneOf(SetupWizardStep.Membership) != FeatureTone.Success && _guide.MembershipResult != "NewLogon";
    private bool ServiceRuns => _guide.RoleUrl.Length > 0 && AtChosenAddress;
    public string ChangeText => Checking || NoTia || !Here && !Elsewhere ? "" : Changes.Count == 0 ? Loc.Current["Env.OneClickNoChange"]
        : Loc.Current.T("Env.OneClickChanges", string.Join(Loc.Current["Config.ListSeparator"], Changes));
    public bool HasChangeText => ChangeText.Length > 0;
    /// <summary>The exact command behind the short line, for its tooltip.</summary>
    public string? ChangeDetail => HasChangeText && NeedsGroup ? _guide.JoinDetail : null;
    public bool CanStart => !Running && !Checking && Release != null && (Here || Elsewhere && _guide.SelectedAddress != null) && _guide.FixesAvailable;
    /// <summary>What the user still has to choose before the button works.</summary>
    public string StartHint => Checking || NoTia ? "" : !Here && !Elsewhere ? Loc.Current["Env.OneClickNeedWhere"]
        : ChooseAddress && _guide.SelectedAddress == null ? Loc.Current["Env.OneClickNeedAddress"] : "";
    public SetupWizardViewModel Guide => _guide;

    // ---- the last page

    public string Address => _guide.RoleUrl;
    public bool ApprovalOff => _guide.Shell?.ApprovalEnabled == false;

    /// <summary>TIA Portal was told "Yes", which allows one connection only; the user connects once more.</summary>
    public bool YesOnly => _connectAgain != null;

    /// <summary>Where the run is, in one line for a screen reader: the rows that changed are read, not the whole list.</summary>
    public string Progress => IsRunning && Rows.LastOrDefault(row => row.State != OneClickState.Waiting) is { } row ? row.AccessibleName : "";

    /// <summary>The setup waits for the first checks after a new sign-in.</summary>
    internal bool ResumePending => _resume;
    internal void Load(bool resume)
    {
        _resume = resume;
        _phase = resume ? OneClickPhase.SignOut : OneClickPhase.Start;
    }

    internal void Reset()
    {
        if (Running) return;
        foreach (var row in Rows) row.Update(OneClickState.Waiting);
        _phase = _resume ? OneClickPhase.SignOut : OneClickPhase.Start;
    }

    /// <summary>The page is on screen. A virtual machine preselects its answer once; any other answer is the user's.</summary>
    internal void OnShown()
    {
        if (!_guide.ShowOneClick || Running) return;
        if (Elsewhere && _guide.Addresses.Count == 0) _guide.ScanAddresses();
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

    // After the sign-out that joining the group needs, the setup goes on as soon as the first checks confirm the membership. It asks
    // Windows for nothing by itself: a membership that is still missing waits for the user's click.
    internal void OnChecksChanged()
    {
        if (!_resume || Running || _guide.Shell == null || _guide.MembershipResult is null or "NewLogon" or "Unknown") return;
        _resume = false;
        if (_guide.ToneOf(SetupWizardStep.Membership) == FeatureTone.Success) { Run = RunAsync(); return; }
        Fail(Row(OneClickPart.Group), _guide.Reason(SetupWizardStep.Membership));
        Present(OneClickPhase.Running);
    }

    /// <summary>The last run.</summary>
    internal Task Run { get; private set; } = Task.CompletedTask;
    /// <summary>Starts, or starts again from the top after a failure; what is done already is only confirmed.</summary>
    public void Start() { if (!CanStart) return; Release = Release; Run = RunAsync(); }

    /// <summary>Stops after the step that is under way. A wait for the user ends at once.</summary>
    public void Cancel()
    {
        if (!CanCancel) return;
        _stopping = true;
        _stop!.Cancel();
        _guide.RefreshAll();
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

    private async Task RunAsync()
    {
        using var stop = new CancellationTokenSource();
        _stop = stop;
        _stopping = _resume = false;
        foreach (var row in Rows) row.Update(OneClickState.Waiting);
        var current = Row(OneClickPart.Runtime);
        current.Update(OneClickState.Working);
        Present(OneClickPhase.Running);
        bool completed = false;
        try
        {
            await _guide.RecheckAsync();
            await _guide.EnterForOneClick(ServiceStep);
            // Everything that is fine already is ticked at once.
            foreach (var row in Rows) if (Confirmed(row.Part)) row.Update(OneClickState.Done);
            foreach (var row in Rows)
            {
                stop.Token.ThrowIfCancellationRequested();
                current = row;
                if (row.State == OneClickState.Done) continue;
                row.Update(OneClickState.Working);
                _guide.RefreshAll();
                if (!await Configure(row, stop.Token)) return;
                row.Update(OneClickState.Done);
                if (_phase != OneClickPhase.Running) Present(OneClickPhase.Running);
            }
            await _guide.EnterForOneClick(Here ? SetupWizardStep.Connect : SetupWizardStep.Finish);
            completed = true;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            /* swallow(ui): the user cancelled; the first page is back and what was done stays done */
            foreach (var row in Rows) row.Update(OneClickState.Waiting);
            _phase = OneClickPhase.Start;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Fail(current, error.Message); }
        finally
        {
            _stop = null; _connectAgain = null; _stopping = false;
            _guide.SaveOneClick();
            Present(completed ? OneClickPhase.Done : _phase);
        }
    }

    private bool Confirmed(OneClickPart part) => part switch
    {
        OneClickPart.Runtime => _guide.ToneOf(SetupWizardStep.Release) == FeatureTone.Success
            && _guide.ToneOf(SetupWizardStep.Framework) == FeatureTone.Success,
        OneClickPart.Group => _guide.ToneOf(SetupWizardStep.Membership) == FeatureTone.Success,
        // A service that answers stays as it is. Only another address chosen here makes it a change, and that flow asks before it stops one.
        OneClickPart.Service => _guide.ToneOf(ServiceStep) == FeatureTone.Success && AtChosenAddress,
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
                return await JoinGroup(row);
            case OneClickPart.Service:
                await _guide.EnterForOneClick(ServiceStep);
                var action = Here ? SetupWizardAction.StartLocal : SetupWizardAction.RunRemoteSetup;
                if (!_guide.CanRun(action)) return Fail(row, _guide.Reason(ServiceStep));
                await _guide.Execute(action);
                return _guide.Setup is { Ready: true } || Fail(row, _guide.Setup?.Message ?? _guide.ResultOf(ServiceStep));
            default:
                return await AllowAccess(row, token);
        }
    }

    private async Task<bool> JoinGroup(OneClickRow row)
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
            if (Confirmed(OneClickPart.Group)) return true;
        }
        if (_guide.MembershipResult != "NewLogon") return Fail(row, _guide.Reason(SetupWizardStep.Membership));
        // The membership counts from the next sign-in on; the setup goes on by itself then.
        row.Update(OneClickState.Attention);
        _resume = true;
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
            if (_guide.ToneOf(SetupWizardStep.TiaUser) == FeatureTone.Warning) return Fail(row, _guide.Reason(SetupWizardStep.TiaUser));
            if (!_guide.CanRun(SetupWizardAction.AttachTia)) return Fail(row, _guide.BlockedNote);
            // While TIA Portal still opens there is no question to show.
            if (polls == 0) Present(OneClickPhase.TiaDialog);
            var checks = _guide.NextChecks();
            await _guide.Execute(SetupWizardAction.AttachTia);
            string said = _guide.ResultOf(SetupWizardStep.AllowList);
            if (_guide.LastAttach is not { } result) return Fail(row, said);
            await checks;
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

    private async Task<bool> TiaRuns()
    {
        try { return await Task.Run(_guide.PortalRunning); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { /* swallow(env-probe): an unreadable process list is no reason to wait; the connection reports what it finds */ return true; }
    }

    private bool Fail(OneClickRow row, string reason)
    {
        row.Update(OneClickState.Failed, reason);
        _phase = OneClickPhase.Running;
        return false;
    }

    private void Present(OneClickPhase phase)
    {
        _phase = phase;
        _guide.RefreshAll();
        Presented?.Invoke(this, EventArgs.Empty);
    }

    internal void Refresh()
    {
        var releases = _guide.InstalledKeys
            .Select(key => new SetupReleaseChoice(key, TiaMcp.Versioning.TiaVersionCatalog.Get(key).Label(Loc.Current.IsChinese))).ToArray();
        // The same list instance keeps the selection of the list on screen.
        if (!releases.SequenceEqual(Releases)) Releases = releases;
        foreach (var row in Rows) row.Refresh();
        Raise(string.Empty);
    }
}
