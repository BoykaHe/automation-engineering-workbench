using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TiaOpenness.Core;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>What the setup wizard asks of the window: confirmations, navigation and the existing MCP and Clients page flows.</summary>
internal interface ISetupWizardShell
{
    public bool Confirm(string message, string title);
    public Task OpenSampleAsync();
    public void Navigate(string page);
    /// <summary>Opens the Project page process picker for a first attach.</summary>
    public Task AttachProcessAsync();
    /// <summary>The MCP page's network permission (preview, UAC), service start and local health probe; null when cancelled or failed.</summary>
    public Task<string?> RunRemoteSetupAsync(string address);
    /// <summary>The service URL the host machine's clients use after <see cref="RunRemoteSetupAsync"/>.</summary>
    public string RemoteEndpoint { get; }
    public IReadOnlyList<ClientProfile> ClientCards { get; }
    /// <summary>The Clients page write with its confirmation; null when the user cancelled.</summary>
    public ClientConfigurationWriter? WriteClients(IReadOnlyList<ClientProfile> profiles, bool remote);
    public void UndoClients(ClientConfigurationWriter writer);
    public IReadOnlyList<AdapterAddress> Addresses();
    public void Copy(string text);
}

public enum SetupWizardAction
{
    None, OpenSample, Later, OpenMcp, JoinGroup, AttachTia, CopyReg, RunRemoteSetup, CopyEndpoint, WriteClient, UndoClient, CopyPrompt
}

/// <summary>One entry of the stepper. The instances stay, so keyboard focus survives a refresh.</summary>
public sealed class SetupWizardStepRow(SetupWizardStep step) : ObservableObject
{
    public SetupWizardStep Step { get; } = step;
    public string Title { get; private set; } = "";
    public FeatureTone Tone { get; private set; } = FeatureTone.Unchecked;
    public bool Current { get; private set; }
    public int Number => (int)Step;
    public string Glyph => Tone == FeatureTone.Success ? "✓" : Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string IconState => Current ? "Current" : Tone == FeatureTone.Success ? "Done" : "Wait";
    public string AccessibleName => Number + ". " + Title + " · " + Loc.Current[SetupWizardViewModel.ToneKey(Tone)];

    internal void Update(string title, FeatureTone tone, bool current)
    {
        Title = title; Tone = tone; Current = current;
        Raise(string.Empty);
    }
}

public sealed record SetupWizardAddress(string Address, string Adapter, bool Recommended)
{
    public string Label => Address + " · " + Adapter + (Recommended ? " · " + Loc.Current["Config.Recommended"] : "");
}

public sealed record SetupWizardStageCell(string Name, string Status, FeatureTone Tone, string Evidence)
{
    public string AccessibleName => Name + " · " + Status;
}

public sealed record SetupWizardClientRow(string Client, IReadOnlyList<SetupWizardStageCell> Stages, string NextStep, bool Unverified)
{
    public bool HasNextStep => NextStep.Length > 0;
}

/// <summary>
/// The setup guide at the top of the Environment page (WIZ-3): nine steps that explain each check in plain words, offer the
/// existing one-click repair behind a confirmation, and verify with a recheck. Its place is kept in setup-wizard.json.
/// </summary>
public sealed class SetupWizardViewModel : ObservableObject
{
    private readonly CheckViewModel _page;
    private SetupWizardStep _step = SetupWizardStep.Path;
    private bool _dismissed, _awaitingLogon, _vm, _busy;
    private string _actionResult = "", _probeResult = "";
    private SetupWizardAddress? _address;
    private IReadOnlyList<SetupWizardAddress> _addresses = [];
    private ClientProfile? _client;
    private ClientConfigurationWriter? _lastWrite;
    private IReadOnlyList<SetupWizardClientRow> _clientRows = [];
    private IReadOnlyList<(string Client, FirstConnectResult Result)> _evaluated = [];
    private IReadOnlyList<ClientProfile> _cards = [];

    internal SetupWizardViewModel(CheckViewModel page)
    {
        _page = page;
        Steps = Enum.GetValues<SetupWizardStep>().Select(step => new SetupWizardStepRow(step)).ToArray();
        RefreshAll();
    }

    internal ISetupWizardShell? Shell { get; set; }
    internal SetupWizardStore Store { get; set; } = new(null);
    internal FirstConnectStore FirstConnect { get; set; } = new();
    internal Func<IReadOnlyList<JsonObject>> Sessions { get; set; } = () =>
        new HostLifecycleService(TiaMcp.Core.Protocol.Locations.DataLocations.Current.WorkbenchDataDirectory, MainViewModel.AppVersion).SessionSnapshots();
    internal Func<IReadOnlyList<JournalCall>> Calls { get; set; } = () => { using var reader = new CallJournalReader(null, false, true); return reader.Calls; };
    /// <summary>The client cards whose records are evaluated in step 9.</summary>
    internal Func<IReadOnlyList<ClientProfile>> Cards { get; set; } = ClientProfiles.Catalogue;
    internal Func<string> CurrentUser { get; set; } = () => WindowsIdentity.GetCurrent().Name;
    internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Raised after a state change the view should announce and move focus for (a recheck result or a new step).</summary>
    internal event EventHandler? StepPresented;

    /// <summary>True when no wizard state exists yet: the first launch.</summary>
    internal bool Load()
    {
        var state = Store.Load();
        if (state != null)
        {
            _step = state.Step; _dismissed = state.Dismissed; _awaitingLogon = state.AwaitingLogon; _vm = state.VirtualMachine;
            if (_step == SetupWizardStep.Client) LoadCards();
            if (_vm && _step == SetupWizardStep.Deployment) ScanAddresses();
            if (_step == SetupWizardStep.FirstConnection) RefreshFirstConnection();
        }
        RefreshAll();
        return state == null;
    }

    /// <summary>Stores the current place, so the next start is no longer a first launch.</summary>
    internal void MarkSeen() => Save();

    private void Save() => Store.Save(new SetupWizardState(_step, _dismissed, _awaitingLogon, _vm));

    public bool Visible => !_dismissed;
    public bool Collapsed => _dismissed;
    public SetupWizardStep Step => _step;
    public IReadOnlyList<SetupWizardStepRow> Steps { get; }
    public SetupWizardStepRow? SelectedStep
    {
        get => Steps[(int)_step - 1];
        set { if (value != null && value.Step != _step) GoTo(value.Step); }
    }
    public string Progress => Loc.Current.T("Env.WizardProgress", (int)_step, Steps.Count);
    public string Title => StepTitle(_step);
    public string Explanation => Loc.Current[_step switch
    {
        SetupWizardStep.Path => "Env.WizardPathHelp",
        SetupWizardStep.Release => "Env.WizardReleaseHelp",
        SetupWizardStep.Framework => "Env.WizardFrameworkHelp",
        SetupWizardStep.Membership => "Env.WizardMembershipHelp",
        SetupWizardStep.TiaUser => "Env.WizardTiaUserHelp",
        SetupWizardStep.AllowList => "Env.FirstConnectionHelp",
        SetupWizardStep.Deployment => "Env.WizardDeploymentHelp",
        SetupWizardStep.Client => "Env.WizardClientHelp",
        _ => "Env.WizardFirstConnectionHelp",
    }];
    public FeatureTone Tone => StepTone(_step);
    public string ToneText => Loc.Current[ToneKey(Tone)];
    /// <summary>The check result behind this step, as the check rows show it.</summary>
    public string Status
    {
        get
        {
            if (_step == SetupWizardStep.Membership && _awaitingLogon && Row("membership") is { Passed: false })
                return Loc.Current["Env.WizardSignOut"];
            if (_step == SetupWizardStep.Deployment)
                return !_vm ? Loc.Current["Env.WizardSameMachineReady"] : _probeResult.Length > 0 ? _probeResult : Loc.Current["Env.WizardVmPending"];
            if (_step == SetupWizardStep.Client)
                return HasWrite ? Loc.Current["Env.WizardClientWritten"] : Loc.Current["Env.WizardClientPending"];
            if (_step == SetupWizardStep.FirstConnection)
                return _clientRows.Count == 0 ? Loc.Current["Env.WizardNoClients"] : Loc.Current.T("Env.WizardClientCount", _clientRows.Count);
            return CheckId(_step) is { } id && Row(id) is { } row ? row.Result : Loc.Current["Env.Unchecked"];
        }
    }
    /// <summary>The existing repair guidance of the check behind this step (guidance-only steps rely on it).</summary>
    public string Guidance => CheckId(_step) is { } id && Row(id) is { Passed: false } && _step is not (SetupWizardStep.Path or SetupWizardStep.Membership)
        ? EnvironmentCheckCatalogue.Fix(id, _page.Environment.Findings.Any(f => f.Id == id && f.Result == "NewLogon")).Resolve() : "";
    public bool HasGuidance => Guidance.Length > 0;
    public string ActionResult => _actionResult;
    public bool HasActionResult => _actionResult.Length > 0;
    public bool FixesAvailable => _page.Environment.CanFix;
    /// <summary>True while the checks run again.</summary>
    public bool Checking => _page.Environment.Groups.SelectMany(g => g.Rows).Any(r => r.Status == CheckStatus.Checking);
    public bool OfflineNote => !FixesAvailable;

    public SetupWizardAction PrimaryAction => _step switch
    {
        SetupWizardStep.Path => SetupWizardAction.OpenSample,
        SetupWizardStep.Release => SetupWizardAction.OpenMcp,
        SetupWizardStep.Membership when Row("membership") is { Warning: true } && !_awaitingLogon => SetupWizardAction.JoinGroup,
        SetupWizardStep.AllowList => SetupWizardAction.AttachTia,
        SetupWizardStep.Deployment when _vm => SetupWizardAction.RunRemoteSetup,
        SetupWizardStep.Client => SetupWizardAction.WriteClient,
        SetupWizardStep.FirstConnection => SetupWizardAction.CopyPrompt,
        _ => SetupWizardAction.None,
    };
    public SetupWizardAction SecondaryAction => _step switch
    {
        SetupWizardStep.Path => SetupWizardAction.Later,
        SetupWizardStep.AllowList when RegText.Length > 0 => SetupWizardAction.CopyReg,
        SetupWizardStep.Deployment when _vm && _probeResult.Length > 0 => SetupWizardAction.CopyEndpoint,
        SetupWizardStep.Client when _lastWrite?.CanUndo == true => SetupWizardAction.UndoClient,
        _ => SetupWizardAction.None,
    };
    public string PrimaryLabel => ActionLabel(PrimaryAction);
    public string SecondaryLabel => ActionLabel(SecondaryAction);
    public bool HasPrimary => PrimaryAction != SetupWizardAction.None;
    public bool HasSecondary => SecondaryAction != SetupWizardAction.None;
    public bool CanPrimary => !_busy && CanRun(PrimaryAction);
    public bool CanSecondary => !_busy && CanRun(SecondaryAction);
    public bool CanBack => _step > SetupWizardStep.Path;
    public bool CanNext => _step < SetupWizardStep.FirstConnection;

    // Step 7
    public bool IsDeployment => _step == SetupWizardStep.Deployment;
    public bool VirtualMachine
    {
        get => _vm;
        set
        {
            if (_vm == value) return;
            _vm = value; _probeResult = "";
            Save();
            if (value) ScanAddresses();
            RefreshAll();
        }
    }
    public bool SameMachine { get => !_vm; set => VirtualMachine = !value; }
    public bool ShowAddresses => IsDeployment && _vm;
    public IReadOnlyList<SetupWizardAddress> Addresses => _addresses;
    public SetupWizardAddress? SelectedAddress { get => _address; set
        {
            if (value == null || value == _address) return;
            // The probe answered for the previous address.
            _address = value; _probeResult = "";
            RefreshAll();
        }
    }
    public string AddressNote => _addresses.Count == 0 ? Loc.Current["Env.WizardNoHostOnly"]
        : _addresses.Count(a => a.Recommended) == 1 && _addresses[0].Recommended ? Loc.Current.T("Env.WizardHostOnlyChosen", _addresses[0].Adapter)
        : Loc.Current["Env.WizardChooseAddress"];
    public string Endpoint => _probeResult.Length > 0 && Shell != null ? Shell.RemoteEndpoint : "";
    public bool HasEndpoint => Endpoint.Length > 0;

    // Step 8
    public bool IsClient => _step == SetupWizardStep.Client;
    public IReadOnlyList<ClientProfile> ClientCards => _cards;
    public ClientProfile? SelectedClient { get => _client; set { if (value != null && Set(ref _client, value)) RefreshAll(); } }
    private bool _hasWrite;
    private bool HasWrite => _hasWrite;

    // Step 9
    public bool IsFirstConnection => _step == SetupWizardStep.FirstConnection;
    public IReadOnlyList<SetupWizardClientRow> ClientRows => _clientRows;
    public string Prompt => Loc.Current["Env.WizardPrompt"];

    /// <summary>The administrator's AllowList import text from the unredacted finding (step 6); empty when none is offered.</summary>
    internal string RegText
    {
        get
        {
            string evidence = _page.Environment.Findings.FirstOrDefault(f => f.Id == "openness-allowlist"
                && f.Status == Core.Environment.EnvironmentFindingStatus.Fail)?.Evidence ?? "";
            int start = evidence.IndexOf("Windows Registry Editor Version 5.00", StringComparison.Ordinal);
            return start < 0 ? "" : evidence[start..];
        }
    }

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
        SetupWizardStep.Client => "Env.WizardClient",
        _ => "Env.WizardFirstConnection",
    }];

    private static string ActionLabel(SetupWizardAction action) => action == SetupWizardAction.None ? "" : Loc.Current[action switch
    {
        SetupWizardAction.OpenSample => "Env.WizardOpenSample",
        SetupWizardAction.Later => "Env.WizardLater",
        SetupWizardAction.OpenMcp => "Env.WizardOpenMcp",
        SetupWizardAction.JoinGroup => "Env.WizardJoinGroup",
        SetupWizardAction.AttachTia => "Env.WizardAttachTia",
        SetupWizardAction.CopyReg => "Env.WizardCopyReg",
        SetupWizardAction.RunRemoteSetup => "Env.WizardRunRemote",
        SetupWizardAction.CopyEndpoint => "Env.WizardCopyEndpoint",
        SetupWizardAction.WriteClient => "Env.WizardWriteClient",
        SetupWizardAction.UndoClient => "Env.WizardUndoClient",
        _ => "Env.WizardCopyPrompt",
    }];

    private static string? CheckId(SetupWizardStep step) => step switch
    {
        SetupWizardStep.Path or SetupWizardStep.Release => "installations",
        SetupWizardStep.Framework => "framework",
        SetupWizardStep.Membership => "membership",
        SetupWizardStep.TiaUser => "tia-process-user",
        SetupWizardStep.AllowList => "openness-allowlist",
        _ => null,
    };

    private EnvironmentRow? Row(string id) => _page.EnvironmentRows.FirstOrDefault(row => row.Check.Id == id);

    private FeatureTone StepTone(SetupWizardStep step)
    {
        switch (step)
        {
            case SetupWizardStep.Deployment:
                return !_vm || _probeResult.Length > 0 ? FeatureTone.Success : FeatureTone.Unchecked;
            case SetupWizardStep.Client:
                return HasWrite ? FeatureTone.Success : FeatureTone.Unchecked;
            case SetupWizardStep.FirstConnection:
                return _clientRows.Any(row => row.Stages.All(stage => stage.Tone == FeatureTone.Success)) ? FeatureTone.Success
                    : _clientRows.Any(row => row.Stages.Any(stage => stage.Tone == FeatureTone.Warning)) ? FeatureTone.Warning : FeatureTone.Unchecked;
        }
        var row = CheckId(step) is { } id ? Row(id) : null;
        return row == null ? FeatureTone.Unchecked : row.Tone;
    }

    private bool CanRun(SetupWizardAction action) => action switch
    {
        SetupWizardAction.None => false,
        SetupWizardAction.OpenSample => FixesAvailable && Row("installations") is not { Passed: true },
        SetupWizardAction.JoinGroup => FixesAvailable && Row("membership")?.Check.CanRepair == true,
        SetupWizardAction.AttachTia or SetupWizardAction.RunRemoteSetup or SetupWizardAction.WriteClient or SetupWizardAction.UndoClient
            or SetupWizardAction.OpenMcp => FixesAvailable && Shell != null
            && (action != SetupWizardAction.RunRemoteSetup || _address != null) && (action != SetupWizardAction.WriteClient || _client != null),
        _ => true,
    };

    public void Back() { if (CanBack) GoTo(_step - 1); }
    public void Next() { if (CanNext) GoTo(_step + 1); }
    public void Dismiss() { _dismissed = true; Save(); RefreshAll(); }

    /// <summary>Opens the wizard again (Settings › About and updates, or the first-launch notice) at its saved step.</summary>
    public void Reopen() { _dismissed = false; Save(); RefreshAll(); StepPresented?.Invoke(this, EventArgs.Empty); }

    public void GoTo(SetupWizardStep step)
    {
        if (!Enum.IsDefined(step)) return;
        _step = step; _actionResult = "";
        if (step == SetupWizardStep.Deployment && _vm && _addresses.Count == 0) ScanAddresses();
        if (step == SetupWizardStep.Client) LoadCards();
        Save();
        if (step == SetupWizardStep.FirstConnection) RefreshFirstConnection();
        RefreshAll();
        StepPresented?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>After the checks ran again: the group step leaves the sign-out state once the membership passes.</summary>
    internal void OnChecksChanged()
    {
        if (_awaitingLogon && Row("membership") is { Passed: true }) { _awaitingLogon = false; Save(); }
        if (Row("membership") is { } membership && membership.Check.Status != CheckStatus.Checking
            && _page.Environment.Findings.Any(f => f.Id == "membership" && f.Result == "NewLogon") && !_awaitingLogon)
        {
            _awaitingLogon = true; _step = SetupWizardStep.Membership; Save();
        }
        if (!Checking && _step == SetupWizardStep.FirstConnection) RefreshFirstConnection();
        if (!Checking && ShowAddresses) ScanAddresses();
        RefreshAll();
    }

    public async Task Execute(SetupWizardAction action)
    {
        if (_busy || !CanRun(action)) return;
        _busy = true; _actionResult = ""; RefreshAll();
        try { await Run(action); }
        catch (Exception error) { _actionResult = error.Message; }
        finally { _busy = false; RefreshAll(); }
    }

    private async Task Run(SetupWizardAction action)
    {
        var shell = Shell;
        switch (action)
        {
            case SetupWizardAction.OpenSample:
                await shell!.OpenSampleAsync();
                break;
            case SetupWizardAction.Later:
                Dismiss();
                break;
            case SetupWizardAction.OpenMcp:
                shell!.Navigate("Mcp");
                break;
            case SetupWizardAction.JoinGroup:
                // Nothing elevated runs before the user has seen exactly what changes and how to undo it.
                string user = CurrentUser();
                string message = Loc.Current.T("Env.WizardJoinConfirm", "Siemens TIA Openness", user,
                    "net localgroup \"Siemens TIA Openness\" \"" + user + "\" /add");
                if (!shell!.Confirm(message, Loc.Current["Env.WizardJoinGroup"])) return;
                _actionResult = _page.Environment.Fix("membership").Resolve();
                break;
            case SetupWizardAction.AttachTia:
                await shell!.AttachProcessAsync();
                break;
            case SetupWizardAction.CopyReg:
                Copy(RegText);
                break;
            case SetupWizardAction.RunRemoteSetup:
                _probeResult = await shell!.RunRemoteSetupAsync(_address!.Address) ?? "";
                break;
            case SetupWizardAction.CopyEndpoint:
                Copy(Endpoint);
                break;
            case SetupWizardAction.WriteClient:
                var writer = shell!.WriteClients([_client!], _vm);
                if (writer?.CanUndo == true) { _lastWrite = writer; _actionResult = Loc.Current["Env.WizardClientWritten"]; }
                break;
            case SetupWizardAction.UndoClient:
                shell!.UndoClients(_lastWrite!);
                _actionResult = Loc.Current["Config.ClientsUndone"];
                break;
            case SetupWizardAction.CopyPrompt:
                Copy(Prompt);
                break;
        }
    }

    private void Copy(string text)
    {
        if (Shell != null) Shell.Copy(text); else _page.CopyText(text);
        _actionResult = Loc.Current["Toast.Copied"];
    }

    private void LoadCards()
    {
        _cards = Shell?.ClientCards ?? [];
        _client = _cards.FirstOrDefault(card => card.Id == _client?.Id) ?? _cards.FirstOrDefault(card => card.Detected) ?? _cards.FirstOrDefault();
    }

    private void ScanAddresses()
    {
        var found = (Shell?.Addresses() ?? []).Where(a => a.Eligible).OrderByDescending(a => a.Recommended).ThenBy(a => a.Name, StringComparer.Ordinal)
            .Select(a => new SetupWizardAddress(a.Address.ToString(), a.Name, a.Recommended)).ToArray();
        _addresses = found;
        var kept = found.FirstOrDefault(a => a.Address == _address?.Address);
        if (kept == null) _probeResult = "";
        _address = kept ?? (found.Count(a => a.Recommended) == 1 ? found[0] : null);
    }

    /// <summary>Completes when the running evaluation and any refresh requested meanwhile are done.</summary>
    internal Task FirstConnectionRefresh { get; private set; } = Task.CompletedTask;
    private bool _refreshAgain;

    /// <summary>Evaluates the five first-connect stages of every client the Workbench configured (step 9), off the UI thread.</summary>
    internal void RefreshFirstConnection()
    {
        if (!FirstConnectionRefresh.IsCompleted) { _refreshAgain = true; return; }
        FirstConnectionRefresh = EvaluateClients();
    }

    private async Task EvaluateClients()
    {
        do
        {
            _refreshAgain = false;
            var port = _page.Environment.Findings.FirstOrDefault(f => f.Id == "port");
            try { _evaluated = await Task.Run(() => Evaluate(port)); }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { _actionResult = error.Message; }
            RefreshAll();
        }
        while (_refreshAgain);
    }

    private IReadOnlyList<(string Client, FirstConnectResult Result)> Evaluate(Core.Environment.EnvironmentFinding? port)
    {
        var records = FirstConnect.Load();
        var cards = Cards().Where(card => records.TryGetValue(FirstConnectStore.Key(card), out var record) && record.WrittenSha256 != null)
            .GroupBy(FirstConnectStore.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        if (cards.Length == 0) return [];
        var sessions = Sessions();
        var calls = Calls();
        return cards.Select(group => (string.Join(" / ", group.Select(card => card.DisplayName)),
            FirstConnect.Evaluate(group.First(), port, sessions, calls, Now()))).ToArray();
    }

    private static SetupWizardClientRow ClientRow(string client, FirstConnectResult result) => new(client, result.Stages.Select(Cell).ToArray(),
        NextStepText(result.NextStep), !result.AttributionVerified
            && result.Stages.Any(s => s.Stage >= FirstConnectStage.SessionEstablished && s.Status == FirstConnectStatus.Confirmed));

    private static SetupWizardStageCell Cell(FirstConnectStageResult stage) => new(Loc.Current[stage.Stage switch
    {
        FirstConnectStage.ConfigWritten => "Env.WizardStageConfig",
        FirstConnectStage.ServiceReachable => "Env.WizardStageService",
        FirstConnectStage.SessionEstablished => "Env.WizardStageSession",
        FirstConnectStage.ToolsListed => "Env.WizardStageTools",
        _ => "Env.WizardStageRead",
    }], Loc.Current[stage.Status switch
    {
        FirstConnectStatus.Confirmed => "Env.WizardConfirmed",
        FirstConnectStatus.Failed => "Env.WizardFailed",
        _ => "Env.WizardUnconfirmed",
    }], stage.Status switch
    {
        FirstConnectStatus.Confirmed => FeatureTone.Success, FirstConnectStatus.Failed => FeatureTone.Warning, _ => FeatureTone.Unchecked,
    }, stage.Evidence);

    // The FirstConnectNextStep names are the stable keys (WIZ-2); each maps to one string key named here.
    internal static string NextStepText(FirstConnectNextStep step) => step == FirstConnectNextStep.None ? "" : Loc.Current[step switch
    {
        FirstConnectNextStep.WriteConfig => "Env.WizardNextWriteConfig",
        FirstConnectNextStep.RewriteConfig => "Env.WizardNextRewriteConfig",
        FirstConnectNextStep.FreePort => "Env.WizardNextFreePort",
        FirstConnectNextStep.RestartClient => "Env.WizardNextRestartClient",
        FirstConnectNextStep.ReconnectClient => "Env.WizardNextReconnectClient",
        FirstConnectNextStep.ListTools => "Env.WizardNextListTools",
        FirstConnectNextStep.RunReadOnlyQuery => "Env.WizardNextRunReadOnlyQuery",
        _ => "Env.WizardNextCheckFailedRead",
    }];

    internal void RefreshAll()
    {
        _hasWrite = FirstConnect.Load().Values.Any(record => record.WrittenSha256 != null);
        _clientRows = _evaluated.Select(row => ClientRow(row.Client, row.Result)).ToArray();
        foreach (var row in Steps) row.Update(StepTitle(row.Step), StepTone(row.Step), row.Step == _step);
        Raise(string.Empty);
    }

    internal void OnLanguageChanged()
    {
        // Messages of finished actions were written in the old language.
        _actionResult = "";
        RefreshAll();
    }
}
