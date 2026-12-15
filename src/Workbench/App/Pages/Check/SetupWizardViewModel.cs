using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>
/// The setup guide at the top of the Environment page (WIZ-3). It first asks what this computer is and then shows only the steps
/// that role needs. Each step explains a check in plain words, offers the existing one-click repair behind a confirmation, and
/// verifies with a recheck. The role and the current step are kept in setup-wizard.json.
/// </summary>
public sealed partial class SetupWizardViewModel : ObservableObject
{
    private readonly CheckViewModel _page;
    private SetupWizardRole _role;
    private SetupWizardStep _step = SetupWizardStep.Path;
    private bool _dismissed, _awaitingLogon, _busy, _pageVisible = true;

    internal SetupWizardViewModel(CheckViewModel page)
    {
        _page = page;
        BuildSteps();
        RefreshAll();
    }

    internal ISetupWizardShell? Shell { get; set; }
    internal SetupWizardStore Store { get; set; } = new(null);
    internal FirstConnectStore FirstConnect { get; set; } = new();
    internal Func<string> CurrentUser { get; set; } = () => WindowsIdentity.GetCurrent().Name;
    internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Raised after a step change the view announces and moves focus for.</summary>
    internal event EventHandler? StepPresented;

    /// <summary>True when no state exists yet: the first launch.</summary>
    internal bool Load()
    {
        var state = Store.Load();
        if (state != null)
        {
            (_role, _step, _dismissed, _awaitingLogon) = state;
            BuildSteps();
            _page.OnRoleChanged();
        }
        EnterStep();
        RefreshAll();
        return state == null;
    }

    /// <summary>Stores the current place, so the next start is no longer a first launch. False when it could not be stored.</summary>
    internal bool MarkSeen(bool putAway = false) { _dismissed |= putAway; RefreshAll(); return Save(); }

    private bool Save() => Store.Save(new SetupWizardState(_role, _step, _dismissed, _awaitingLogon));

    /// <summary>The page shows this guide. While it is hidden or put away, nothing is read or evaluated.</summary>
    internal bool PageVisible
    {
        get => _pageVisible;
        set
        {
            if (_pageVisible == value) return;
            _pageVisible = value;
            if (value) { EnterStep(); RefreshAll(); }
        }
    }
    internal bool Active => _pageVisible && !_dismissed;

    public bool Visible => !_dismissed;
    public bool Collapsed => _dismissed;
    public SetupWizardRole Role => _role;
    public IReadOnlyList<SetupWizardRoleRow> Roles { get; } = new[] { SetupWizardRole.SameComputer, SetupWizardRole.VirtualMachine, SetupWizardRole.Host,
        SetupWizardRole.Sample }.Select(role => new SetupWizardRoleRow(role)).ToArray();
    public bool IsPath => _step == SetupWizardStep.Path;
    public SetupWizardStep Step => _step;
    public IReadOnlyList<SetupWizardStepRow> Steps { get; private set; } = [];
    private void BuildSteps() => Steps = SetupWizardStore.StepsOf(_role).Select((step, index) => new SetupWizardStepRow(step, index + 1)).ToArray();
    private int Index => Steps.TakeWhile(row => row.Step != _step).Count();
    public bool ShowSteps => Steps.Count > 1;
    public SetupWizardStepRow? SelectedStep
    {
        get => Steps[Index];
        set { if (value != null && value.Step != _step) GoTo(value.Step); }
    }
    public string Progress => ShowSteps ? Loc.Current.T("Env.WizardProgress", Index + 1, Steps.Count) : "";
    public string Title => StepTitle(_step);
    public string Explanation => Loc.Current[_step switch
    {
        SetupWizardStep.Path => "Env.WizardPathHelp",
        SetupWizardStep.Release => "Env.WizardReleaseHelp",
        SetupWizardStep.Framework => "Env.WizardFrameworkHelp",
        SetupWizardStep.Membership => "Env.WizardMembershipHelp",
        SetupWizardStep.TiaUser => "Env.WizardTiaUserHelp",
        SetupWizardStep.AllowList => "Env.WizardAllowListHelp",
        SetupWizardStep.Deployment => "Env.WizardDeploymentHelp",
        SetupWizardStep.Finish => Configured ? "Env.WizardFinishHelp" : "Env.WizardFinishOpenHelp",
        SetupWizardStep.Endpoint => "Env.WizardEndpointStepHelp",
        SetupWizardStep.Client => _role == SetupWizardRole.Host ? "Env.WizardClientHostHelp" : "Env.WizardClientHelp",
        _ => _role == SetupWizardRole.Host ? "Env.WizardFirstConnectionHostHelp" : "Env.WizardFirstConnectionHelp",
    }];
    public FeatureTone Tone => StepTone(_step);
    public string ToneText => Loc.Current[ToneKey(Tone)];

    private string ReleaseName => TiaMcp.Versioning.TiaVersionCatalog.Get(_page.Host.Release).DisplayName;
    private EnvironmentFinding? Finding(string id) => _page.Environment.Findings.FirstOrDefault(f => f.Id == id);
    private string? ReleaseState(string id) => Finding(id)?.ReleaseStates.GetValueOrDefault(_page.Host.Release);
    private EnvironmentRow? Row(string id) => _page.EnvironmentRows.FirstOrDefault(row => row.Check.Id == id);

    /// <summary>What is known about this step now, in one or two sentences.</summary>
    public string Status
    {
        get
        {
            switch (_step)
            {
                case SetupWizardStep.Path:
                    return _role == SetupWizardRole.None ? Loc.Current["Env.WizardRoleOpen"] : Roles.Single(row => row.Role == _role).Title;
                case SetupWizardStep.Release when Known("installations") is { } installed:
                    if (ReleaseState("installations") != null) return Loc.Current.T("Env.WizardReleaseInstalled", ReleaseName);
                    return installed.ReleaseStates.Count == 0 ? Loc.Current.T("Env.WizardReleaseNone", ReleaseName)
                        : Loc.Current.T("Env.WizardReleaseOther", ReleaseName, string.Join(Loc.Current["Config.ListSeparator"],
                            installed.ReleaseStates.Keys.Select(key => TiaMcp.Versioning.TiaVersionCatalog.Get(key).DisplayName)));
                case SetupWizardStep.Membership when _awaitingLogon && Row("membership") is { Passed: false }:
                    return Loc.Current["Env.WizardSignOut"];
                case SetupWizardStep.AllowList when Known("openness-allowlist") != null:
                    return ReleaseState("openness-allowlist") switch
                    {
                        "match" => Loc.Current.T("Env.WizardAccessAllowed", ReleaseName),
                        "missing" => Loc.Current.T("Env.WizardAccessMissing", ReleaseName),
                        null => Loc.Current.T("Env.WizardAccessUnknown", ReleaseName),
                        _ => Loc.Current.T("Env.WizardAccessStale", ReleaseName),
                    };
                case SetupWizardStep.Deployment:
                    return _setup?.Message ?? (ServiceUrl.Length > 0 ? ServiceStatus : Loc.Current["Env.WizardVmPending"]);
                case SetupWizardStep.Finish:
                    return Configured ? Loc.Current["Env.WizardConfiguredVm"] : ServiceStatus;
                case SetupWizardStep.Endpoint:
                    return _probe?.Message ?? Loc.Current["Env.WizardEndpointPending"];
                case SetupWizardStep.Client when NeedsTest:
                    return Loc.Current["Env.WizardClientNeedsTest"];
                case SetupWizardStep.Client:
                    return Loc.Current[_hasWrite ? "Env.WizardClientWritten" : "Env.WizardClientPending"];
                case SetupWizardStep.FirstConnection:
                    if (!_evidenceRead) return Loc.Current["Env.Checking"];
                    if (Configured) return Loc.Current[_role == SetupWizardRole.Host ? "Env.WizardConfiguredHost" : "Env.WizardConfigured"];
                    return _clientRows.Count == 0 ? Loc.Current["Env.WizardNoClients"] : Loc.Current.T("Env.WizardClientCount", _clientRows.Count);
            }
            return CheckId(_step) is { } id && Row(id) is { } row ? row.Result : Loc.Current["Env.Unchecked"];
        }
    }

    private string ServiceStatus => ServiceUrl.Length == 0 ? Loc.Current["Env.WizardServiceStopped"] : _answer == null ? Loc.Current["Env.Checking"]
        : _answer.Ready ? Loc.Current["Env.WizardServiceRuns"] : _answer.Message;
    /// <summary>The technical part of the status, for its tooltip; null when there is none.</summary>
    public string? StatusDetail => _step switch
    {
        SetupWizardStep.Deployment => _setup?.Detail,
        SetupWizardStep.Finish => _answer?.Detail,
        SetupWizardStep.Endpoint => _probe?.Detail,
        _ => null,
    } is { Length: > 0 } detail ? detail : null;

    /// <summary>On the last page, the steps without confirmation, in order; each is a link to its step.</summary>
    public IReadOnlyList<SetupWizardStepRow> OpenSteps { get; private set; } = [];
    public bool HasOpenSteps => OpenSteps.Count > 0;
    private bool IsLastStep => ShowSteps && !CanNext;
    /// <summary>Nothing is open and the service answers: the only state the guide calls configured.</summary>
    public bool Configured => IsLastStep && !HasOpenSteps && _step switch
    {
        SetupWizardStep.Finish => ServiceReady,
        SetupWizardStep.FirstConnection when _role == SetupWizardRole.Host => _probe is { Ready: true },
        _ => Tone == FeatureTone.Success,
    };
    /// <summary>On the last page: this Workbench still holds TIA Portal, which keeps the AI client out.</summary>
    public bool HoldsTia => IsLastStep && Shell?.HoldsTia == true;

    // The finding once its check has an answer; null before the first check, while it runs and when it could not tell.
    private EnvironmentFinding? Known(string id) => !Checking && Finding(id) is { } finding
        && (id == "openness-allowlist" || finding.Status != EnvironmentFindingStatus.Unknown) ? finding : null;

    /// <summary>What to do when the step is not confirmed.</summary>
    public string Guidance
    {
        get
        {
            if (Tone == FeatureTone.Success) return "";
            switch (_step)
            {
                case SetupWizardStep.Release:
                    return Known("installations") == null ? "" : Loc.Current["Env.WizardReleaseInstall"];
                case SetupWizardStep.Membership:
                    // A failed or declined repair explains itself in its evidence.
                    string reason = Finding("membership") is { Result: "FixFailed" } failed ? failed.Evidence + "\n" : "";
                    return _awaitingLogon ? "" : reason + Loc.Current["Config.AskAdministrator"];
                case SetupWizardStep.AllowList:
                    return RegText.Length > 0 ? Loc.Current["Env.WizardAccessAdministrator"] : "";
                case SetupWizardStep.Framework or SetupWizardStep.TiaUser:
                    return Row(CheckId(_step)!) is { Passed: false, Check.Status: not (CheckStatus.Unchecked or CheckStatus.Checking) }
                        ? EnvironmentCheckCatalogue.Fix(CheckId(_step)!).Resolve() : "";
                default:
                    return "";
            }
        }
    }
    public bool HasGuidance => Guidance.Length > 0;
    public bool SampleMode => Shell?.SampleMode == true;
    public bool FixesAvailable => _page.Environment.CanFix && !SampleMode;
    /// <summary>True while the checks run again.</summary>
    public bool Checking => _page.Environment.Groups.SelectMany(g => g.Rows).Any(r => r.Status == CheckStatus.Checking);
    public string BlockedNote => !_page.Environment.CanFix ? Loc.Current["Session.OfflineDemo"] : SampleMode ? Loc.Current["Env.WizardSampleBlocked"] : "";
    public bool HasBlockedNote => BlockedNote.Length > 0;
    public bool CanBack => Index > 0;
    public bool CanNext => Index < Steps.Count - 1;

    internal static string ToneKey(FeatureTone tone) => tone switch
    {
        FeatureTone.Success => "Env.WizardDone",
        FeatureTone.Warning or FeatureTone.Error => "Env.WizardAttention",
        FeatureTone.Accent => "Env.Checking",
        _ => "Env.WizardStepOpen",
    };

    private static string StepTitle(SetupWizardStep step) => Loc.Current[step switch
    {
        SetupWizardStep.Path => "Env.WizardPath",
        SetupWizardStep.Release => "Env.WizardRelease",
        SetupWizardStep.Framework => "Env.WizardFramework",
        SetupWizardStep.Membership => "Env.WizardMembership",
        SetupWizardStep.TiaUser => "Env.WizardTiaUser",
        SetupWizardStep.AllowList => "Env.WizardAllowList",
        SetupWizardStep.Deployment => "Env.WizardDeployment",
        SetupWizardStep.Finish => "Env.WizardFinish",
        SetupWizardStep.Endpoint => "Env.WizardEndpointStep",
        SetupWizardStep.Client => "Env.WizardClient",
        _ => "Env.WizardFirstConnection",
    }];

    private static string? CheckId(SetupWizardStep step) => step switch
    {
        SetupWizardStep.Release => "installations",
        SetupWizardStep.Framework => "framework",
        SetupWizardStep.Membership => "membership",
        SetupWizardStep.TiaUser => "tia-process-user",
        SetupWizardStep.AllowList => "openness-allowlist",
        _ => null,
    };

    private FeatureTone StepTone(SetupWizardStep step)
    {
        switch (step)
        {
            case SetupWizardStep.Path:
                return _role == SetupWizardRole.None ? FeatureTone.Unchecked : FeatureTone.Success;
            // Judged by the selected release: another installed release does not help this setup.
            case SetupWizardStep.Release when Known("installations") != null:
                return ReleaseState("installations") != null ? FeatureTone.Success : FeatureTone.Warning;
            case SetupWizardStep.AllowList when Known("openness-allowlist") != null:
                return ReleaseState("openness-allowlist") switch { "match" => FeatureTone.Success, null => FeatureTone.Unchecked, _ => FeatureTone.Warning };
            // A TIA Portal that is not running proves nothing about its user.
            case SetupWizardStep.TiaUser when Finding("tia-process-user")?.Result == "NotRunning":
                return FeatureTone.Unchecked;
            case SetupWizardStep.Deployment:
                return _setup is { Ready: false } ? FeatureTone.Warning : ServiceTone;
            case SetupWizardStep.Finish:
                return Configured ? FeatureTone.Success : ServiceTone == FeatureTone.Success ? FeatureTone.Unchecked : ServiceTone;
            case SetupWizardStep.Endpoint:
                return _probe == null ? FeatureTone.Unchecked : _probe.Ready ? FeatureTone.Success : FeatureTone.Warning;
            case SetupWizardStep.Client:
                return _hasWrite ? FeatureTone.Success : FeatureTone.Unchecked;
            case SetupWizardStep.FirstConnection when !_evidenceRead:
                return step == _step ? FeatureTone.Accent : FeatureTone.Unchecked;
            case SetupWizardStep.FirstConnection:
                return _clientRows.Any(row => row.Stages.All(stage => stage.Tone == FeatureTone.Success)) ? FeatureTone.Success
                    : _clientRows.Any(row => row.Stages.Any(stage => stage.Tone == FeatureTone.Warning)) ? FeatureTone.Warning : FeatureTone.Unchecked;
        }
        return CheckId(step) is { } id && Row(id) is { } row ? row.Tone : FeatureTone.Unchecked;
    }

    private FeatureTone ServiceTone => ServiceUrl.Length == 0 || _answer == null ? FeatureTone.Unchecked
        : _answer.Ready ? FeatureTone.Success : FeatureTone.Warning;

    private static readonly string[] TiaChecks = ["installations", "membership", "openness-readiness", "tia-process-user", "openness-allowlist", "framework"],
        ServiceChecks = ["port", "url", "firewall"];
    // The role says there is no TIA Portal here, but one is installed.
    private bool TiaContradictsRole => _role is SetupWizardRole.Host or SetupWizardRole.Sample
        && Finding("installations") is { Status: EnvironmentFindingStatus.Pass };
    // The role says the service runs in the virtual machine, but this product's service runs here.
    private bool ServiceContradictsRole => _role == SetupWizardRole.Host && (ServiceUrl.Length > 0 || Finding("port")?.Result == "OwnService");

    /// <summary>
    /// The checks this computer does not need in its role. A host only runs the AI client; without TIA Portal nothing is set up at all.
    /// What is found on the computer counts more than the answer: checks of an installed TIA Portal or a running service come back.
    /// </summary>
    internal IReadOnlyCollection<string> ChecksNotNeeded => _role is not (SetupWizardRole.Host or SetupWizardRole.Sample) ? []
        : [.. TiaContradictsRole ? [] : TiaChecks, .. ServiceContradictsRole ? [] : ServiceChecks,
            .. _role == SetupWizardRole.Sample ? ["proxy-remote"] : Array.Empty<string>()];
    public string RoleConflict => TiaContradictsRole && ServiceContradictsRole ? Loc.Current["Env.WizardConflictBoth"]
        : TiaContradictsRole ? Loc.Current["Env.WizardConflictTia"] : ServiceContradictsRole ? Loc.Current["Env.WizardConflictService"] : "";
    public bool HasRoleConflict => RoleConflict.Length > 0;

    /// <summary>Opens the guide at its first question; the current role stays until another one is chosen.</summary>
    internal void AskRoleAgain() { _step = SetupWizardStep.Path; Reopen(); }

    private string _roleConflict = "";
    /// <summary>The service of this window started or stopped: the checks that count can change.</summary>
    internal void RefreshRoleChecks()
    {
        if (_roleConflict == RoleConflict) return;
        _roleConflict = RoleConflict;
        _page.OnRoleChanged();
        RefreshAll();
    }

    private bool _joined;
    /// <summary>The panel joined or left a session.</summary>
    internal void RefreshSession() { if (_joined != (Shell?.SessionJoined == true)) RefreshAll(); }
    /// <summary>On the access step: a session is joined, so the guide leaves TIA Portal alone and offers to detach the panel.</summary>
    public bool ShowJoinedSession => _step == SetupWizardStep.AllowList && Shell?.SessionJoined == true;

    /// <summary>Answers "what is this computer?". The steps follow the role; nothing on this computer changes.</summary>
    public void ChooseRole(SetupWizardRole role)
    {
        if (_role == role) return;
        _role = role; _step = SetupWizardStep.Path;
        // The group membership belongs to the Windows user, not to the role: a sign-out that is due stays due.
        _awaitingLogon = Finding("membership") is { } membership ? membership.Result == "NewLogon" : _awaitingLogon;
        _results.Clear(); _setup = null; _answer = null; _probe = null; _tested = null; _evaluated = []; _evidenceRead = false;
        BuildSteps();
        Save();
        _roleConflict = RoleConflict;
        _page.OnRoleChanged();
        RefreshAll();
    }

    public void Back() { if (CanBack) GoTo(Steps[Index - 1].Step); }
    public void Next() { if (CanNext) GoTo(Steps[Index + 1].Step); }
    public void Dismiss() { _dismissed = true; Save(); RefreshAll(); }

    /// <summary>Opens the guide again (Settings › About and updates, or the first-launch notice) at its saved step.</summary>
    public void Reopen()
    {
        _dismissed = false;
        Save();
        EnterStep();
        RefreshAll();
        StepPresented?.Invoke(this, EventArgs.Empty);
    }

    public void GoTo(SetupWizardStep step)
    {
        if (!Steps.Any(row => row.Step == step)) return;
        // A result that is still on its way stays with the step it belongs to.
        if (step != _step) _results.Remove(_step);
        _step = step;
        Save();
        EnterStep();
        RefreshAll();
        StepPresented?.Invoke(this, EventArgs.Empty);
    }

    // Reads what the open step shows; nothing is read while the guide is not on screen.
    private void EnterStep()
    {
        if (!Active) return;
        if (_step == SetupWizardStep.Deployment) ScanAddresses();
        if (_step is SetupWizardStep.Deployment or SetupWizardStep.Finish) CheckService();
        if (_step == SetupWizardStep.Endpoint) LoadEndpoint();
        if (_step == SetupWizardStep.Client) LoadCards();
        if (_step == SetupWizardStep.FirstConnection) RefreshFirstConnection();
    }

    /// <summary>After the checks or a repair ran: the group step follows the membership, and the open step reads its data again.</summary>
    internal void OnChecksChanged()
    {
        if (!Checking)
        {
            RefreshRoleChecks();
            // The repair that was running has finished; its outcome is in the finding now.
            if (_fixRunning) { _fixRunning = false; _results.Remove(SetupWizardStep.Membership); }
            string? membership = Finding("membership")?.Result;
            if (membership == "NewLogon" && !_awaitingLogon && Steps.Any(row => row.Step == SetupWizardStep.Membership))
            { _awaitingLogon = true; _step = SetupWizardStep.Membership; Save(); }
            // Passed, or still no member after signing in again: the sign-out advice no longer applies.
            else if (_awaitingLogon && (membership is "Fail" or "FixFailed" || Row("membership")?.Check.Status == CheckStatus.Pass))
            { _awaitingLogon = false; Save(); }
            if (_step is SetupWizardStep.FirstConnection or SetupWizardStep.Deployment or SetupWizardStep.Finish) EnterStep();
        }
        RefreshAll();
    }

    internal void RefreshAll()
    {
        _joined = Shell?.SessionJoined == true;
        // Put away or on another page: keep the last values and read nothing. Presenting the guide refreshes it.
        if (Active) _hasWrite = FirstConnect.Load().Values.Any(record => record.WrittenSha256 != null);
        _clientRows = _evaluated.Select(row => ClientRow(row.Client, row.Result)).ToArray();
        foreach (var row in Roles) row.Update(row.Role == _role);
        var open = IsLastStep ? Steps.Where(row => row.Step != _step && StepTone(row.Step) != FeatureTone.Success).ToArray() : [];
        // The same list instance keeps the keyboard focus on a link while the evidence refreshes.
        if (!open.SequenceEqual(OpenSteps)) OpenSteps = open;
        foreach (var row in Steps) row.Update(StepTitle(row.Step), StepTone(row.Step), row.Step == _step);
        Raise(string.Empty);
    }

    internal void OnLanguageChanged()
    {
        // Messages of finished actions were written in the old language.
        // The host's tested address stays tested; only its text goes.
        _results.Clear(); _setup = null;
        if (_probe != null) _probe = _probe.Ready ? new(true, Loc.Current["Env.WizardEndpointTested"]) : null;
        if (_answer?.Ready == false) { _answer = null; CheckService(); }
        RefreshAll();
    }
}
