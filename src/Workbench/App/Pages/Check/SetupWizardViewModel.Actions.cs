using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

// The buttons and inputs of each step. Every change runs through an existing Workbench flow behind ISetupWizardShell.
public sealed partial class SetupWizardViewModel
{
    private const string GroupName = "Siemens TIA Openness", DefaultPort = "8765";
    private string _port = DefaultPort, _endpointText = "";
    // What the last action of a step said. It is shown only on that step and dropped with the role.
    private readonly Dictionary<SetupWizardStep, string> _results = [];
    private bool _portEdited, _fixRunning, _hasWrite, _hypervisorHost;
    private GuidedSetupResult? _setup, _probe, _answer;
    // The address behind a successful test of the text as it is now.
    private (string Address, int Port)? _tested;
    private SetupWizardAddress? _address;
    private IReadOnlyList<SetupWizardAddress> _addresses = [];
    private ClientProfile? _client;
    private IReadOnlyList<ClientProfile> _cards = [];
    // The writes of this run, newest last; each can be undone until the Workbench closes. A write that could not be undone steps
    // aside, so it does not block older writes to other files.
    private readonly List<ClientConfigurationWriter> _writes = [];
    private readonly HashSet<ClientConfigurationWriter> _stuck = [];

    /// <summary>Whether a TIA Portal process runs at all, to tell "not running" from "running but not reachable".</summary>
    internal Func<bool> PortalRunning { get; set; } = () => WindowsEnvironmentSources.Create().PortalOwners().Processes.Count > 0;

    public string ActionResult => _results.GetValueOrDefault(_step, "");
    public bool HasActionResult => ActionResult.Length > 0;

    public SetupWizardAction PrimaryAction => _step switch
    {
        SetupWizardStep.Path => _role == SetupWizardRole.Sample ? SetupWizardAction.OpenSample : SetupWizardAction.Continue,
        SetupWizardStep.Release => SetupWizardAction.OpenMcp,
        SetupWizardStep.Membership when Row("membership") is { Warning: true } && !_awaitingLogon => SetupWizardAction.JoinGroup,
        SetupWizardStep.AllowList => SetupWizardAction.AttachTia,
        SetupWizardStep.Deployment => SetupWizardAction.RunRemoteSetup,
        SetupWizardStep.Finish => SetupWizardAction.CopyEndpoint,
        SetupWizardStep.Endpoint => SetupWizardAction.ProbeEndpoint,
        SetupWizardStep.Client => SetupWizardAction.WriteClient,
        SetupWizardStep.FirstConnection => SetupWizardAction.CopyPrompt,
        _ => SetupWizardAction.None,
    };
    public SetupWizardAction SecondaryAction => _step switch
    {
        SetupWizardStep.Release when Tone == FeatureTone.Warning => SetupWizardAction.Later,
        SetupWizardStep.AllowList when RegText.Length > 0 => SetupWizardAction.CopyReg,
        SetupWizardStep.Client when _writes.Count > 0 => SetupWizardAction.UndoClient,
        _ => SetupWizardAction.None,
    };
    public string PrimaryLabel => ActionLabel(PrimaryAction);
    public string SecondaryLabel => ActionLabel(SecondaryAction);
    public bool HasPrimary => PrimaryAction != SetupWizardAction.None;
    public bool HasSecondary => SecondaryAction != SetupWizardAction.None;
    public bool CanPrimary => !_busy && CanRun(PrimaryAction);
    public bool CanSecondary => !_busy && CanRun(SecondaryAction);

    private static string ActionLabel(SetupWizardAction action) => action == SetupWizardAction.None ? "" : Loc.Current[action switch
    {
        SetupWizardAction.Continue => "Env.WizardContinue",
        SetupWizardAction.OpenSample => "Env.WizardOpenSample",
        SetupWizardAction.Later => "Env.WizardLater",
        SetupWizardAction.OpenMcp => "Env.WizardOpenMcp",
        SetupWizardAction.JoinGroup => "Env.WizardJoinGroup",
        SetupWizardAction.AttachTia => "Env.WizardAttachTia",
        SetupWizardAction.CopyReg => "Env.WizardCopyReg",
        SetupWizardAction.RunRemoteSetup => "Env.WizardRunRemote",
        SetupWizardAction.CopyEndpoint => "Env.WizardCopyEndpoint",
        SetupWizardAction.ProbeEndpoint => "Env.WizardProbe",
        SetupWizardAction.WriteClient => "Env.WizardWriteClient",
        SetupWizardAction.UndoClient => "Env.WizardUndoClient",
        SetupWizardAction.DisconnectTia => "Env.WizardDisconnect",
        _ => "Env.WizardCopyPrompt",
    }];

    private bool CanRun(SetupWizardAction action) => action switch
    {
        SetupWizardAction.None => false,
        SetupWizardAction.Continue => _role is not (SetupWizardRole.None or SetupWizardRole.Sample),
        SetupWizardAction.Later or SetupWizardAction.CopyReg or SetupWizardAction.CopyPrompt => true,
        SetupWizardAction.DetachSession => ShowJoinedSession,
        SetupWizardAction.CopyEndpoint => ServiceReady,
        _ => FixesAvailable && Shell != null && action switch
        {
            SetupWizardAction.JoinGroup => Row("membership")?.Check.CanRepair == true && !_fixRunning,
            SetupWizardAction.AttachTia => !ShowJoinedSession,
            SetupWizardAction.RunRemoteSetup => _address != null && _port.Trim().Length > 0,
            SetupWizardAction.ProbeEndpoint => _endpointText.Trim().Length > 0,
            SetupWizardAction.WriteClient => _client != null && !NeedsTest,
            SetupWizardAction.DisconnectTia => HoldsTia,
            _ => true,
        },
    };

    // Virtual machine: the address and port of the service.
    public bool IsDeployment => _step == SetupWizardStep.Deployment;
    public IReadOnlyList<SetupWizardAddress> Addresses => _addresses;
    public SetupWizardAddress? SelectedAddress
    {
        get => _address;
        set
        {
            if (value == null || value == _address) return;
            // The last result answered for the previous address.
            _address = value; _setup = null;
            RefreshAll();
        }
    }
    public string Port
    {
        get => _port;
        set { if (_port == value) return; _port = value; _portEdited = true; _setup = null; RefreshAll(); }
    }
    public string AddressNote => _addresses.Count switch
    {
        0 => Loc.Current["Env.WizardNoAddress"],
        1 => Loc.Current["Env.WizardOneAddress"],
        _ => Loc.Current["Env.WizardChooseAddress"],
    };
    /// <summary>Hypervisor adapters of a host computer were found although the user said this is the virtual machine.</summary>
    public bool LooksLikeHost => IsDeployment && _hypervisorHost;
    public string ServiceUrl => Shell?.ServiceEndpoint ?? "";
    // A service that does not answer, or still runs on the old address, is nothing to take to the host.
    private bool ServiceReady => ServiceUrl.Length > 0 && _answer is { Ready: true } && _setup?.Ready != false;

    /// <summary>Completes when the running check of the service is done.</summary>
    internal Task ServiceCheck { get; private set; } = Task.CompletedTask;
    private void CheckService()
    {
        if (Shell == null || ServiceUrl.Length == 0 || !Active || !ServiceCheck.IsCompleted) return;
        ServiceCheck = Run(Shell);
        async Task Run(ISetupWizardShell shell)
        {
            string url = ServiceUrl;
            var answer = await shell.ProbeServiceAsync();
            if (url == ServiceUrl) _answer = answer;
            RefreshAll();
        }
    }
    public bool ShowServiceUrl => _step == SetupWizardStep.Finish && ServiceReady;

    // Host: the virtual machine's service URL.
    public bool IsEndpoint => _step == SetupWizardStep.Endpoint;
    public string EndpointText
    {
        get => _endpointText;
        set { if (_endpointText == value) return; _endpointText = value; _probe = null; _tested = null; RefreshAll(); }
    }

    public bool IsClient => _step == SetupWizardStep.Client;
    // On the host, the client gets exactly the address that answered.
    private bool NeedsTest => _role == SetupWizardRole.Host && _tested == null;
    public IReadOnlyList<ClientProfile> ClientCards => _cards;
    public ClientProfile? SelectedClient { get => _client; set { if (value != null && Set(ref _client, value)) RefreshAll(); } }

    /// <summary>The administrator's AllowList import text from the unredacted finding; empty when none is offered.</summary>
    internal string RegText
    {
        get
        {
            string evidence = Finding("openness-allowlist") is { Status: EnvironmentFindingStatus.Fail } finding ? finding.Evidence : "";
            int start = evidence.IndexOf("Windows Registry Editor Version 5.00", StringComparison.Ordinal);
            return start < 0 ? "" : evidence[start..];
        }
    }

    public async Task Execute(SetupWizardAction action)
    {
        if (_busy || !CanRun(action)) return;
        // The user can open another step or choose another role while the action runs.
        var (role, step) = (_role, _step);
        _busy = true; _results.Remove(step); RefreshAll();
        string result = "";
        try { result = await Run(action, Shell!, role); }
        catch (Exception error) when (error is not OutOfMemoryException) { result = error.Message; }
        finally
        {
            if (result.Length > 0 && role == _role) _results[step] = result;
            _busy = false;
            RefreshAll();
        }
    }

    // Returns what the step shows about the action; empty when its state already says it.
    private async Task<string> Run(SetupWizardAction action, ISetupWizardShell shell, SetupWizardRole role)
    {
        switch (action)
        {
            case SetupWizardAction.Continue:
                Next();
                return "";
            case SetupWizardAction.OpenSample:
                await shell.OpenSampleAsync();
                return "";
            case SetupWizardAction.Later:
                Dismiss();
                return "";
            case SetupWizardAction.OpenMcp:
                shell.Navigate("Mcp");
                return "";
            case SetupWizardAction.JoinGroup:
                return JoinGroup().Resolve();
            case SetupWizardAction.AttachTia:
                string attached = await AttachMessage(await shell.AttachProcessAsync());
                // The access check reads the registry, so it shows at once whether the choice was remembered.
                _page.Run(_page.Environment.Recheck);
                return attached;
            case SetupWizardAction.DetachSession:
                shell.DetachSession();
                return "";
            case SetupWizardAction.CopyReg:
                return Copy(RegText);
            case SetupWizardAction.RunRemoteSetup:
                var address = _address!;
                string port = _port;
                _setup = null;
                var setup = await shell.RunRemoteSetupAsync(address.Address, port.Trim());
                if (role != _role || address != _address || port != _port) return "";
                _setup = setup;
                _answer = setup.Ready ? setup : null;
                return "";
            case SetupWizardAction.CopyEndpoint:
                return Copy(ServiceUrl);
            case SetupWizardAction.ProbeEndpoint:
                string text = _endpointText;
                var endpoint = ParseEndpoint(text);
                var probe = endpoint is { } parsed ? await shell.ProbeRemoteAsync(parsed.Address, parsed.Port)
                    : new(false, Loc.Current["Env.WizardEndpointInvalid"]);
                // The answer belongs to the address and the role it was asked for.
                if (role != _role || text != _endpointText) return "";
                _probe = probe;
                _tested = probe.Ready ? (endpoint!.Value.Address, int.Parse(endpoint.Value.Port, CultureInfo.InvariantCulture)) : null;
                return "";
            case SetupWizardAction.WriteClient:
                var writer = shell.WriteClients([_client!], _role == SetupWizardRole.Host ? _tested : null);
                if (writer?.CanUndo == true) _writes.Add(writer);
                return writer == null ? Loc.Current["Env.WizardCancelled"]
                    : string.Join("\n", writer.Errors.Append(writer.CanUndo ? Loc.Current["Env.WizardUndoNote"] : "").Where(line => line.Length > 0));
            case SetupWizardAction.UndoClient:
                return UndoNewest(shell);
            case SetupWizardAction.CopyPrompt:
                return Copy(Prompt);
            case SetupWizardAction.DisconnectTia:
                await shell.DisconnectTiaAsync();
                return "";
            default:
                return "";
        }
    }

    /// <summary>
    /// Adds the current user to the Openness group, for this guide and for the repair button of the check row: nothing elevated runs
    /// before the user has seen exactly what changes and how to undo it.
    /// </summary>
    internal LocalizedText JoinGroup()
    {
        if (SampleMode) return LocalizedText.Key("Env.WizardSampleBlocked");
        if (Shell is not { } shell || !_page.Environment.CanFix) return _page.Environment.Fix("membership");
        string user = CurrentUser();
        string message = Loc.Current.T("Env.WizardJoinConfirm", GroupName, user, "net localgroup \"" + GroupName + "\" \"" + user + "\" /add")
            + "\n\n" + Loc.Current["Config.AskAdministrator"];
        if (!shell.Confirm(message, Loc.Current["Env.WizardJoinGroup"])) return LocalizedText.Key("Env.WizardCancelled");
        _fixRunning = true;
        return _page.Environment.Fix("membership");
    }

    private string UndoNewest(ISetupWizardShell shell)
    {
        // Once every remaining write has refused, start again from the newest.
        if (_writes.All(_stuck.Contains)) _stuck.Clear();
        var writer = _writes.Last(write => !_stuck.Contains(write));
        string error = "";
        try { shell.UndoClients(writer); }
        catch (Exception refused) when (refused is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        { error = refused.Message; }
        if (!writer.CanUndo) _writes.Remove(writer); else _stuck.Add(writer);
        return error.Length == 0 ? Loc.Current["Config.ClientsUndone"]
            : _writes.Any(write => !_stuck.Contains(write)) ? error + "\n" + Loc.Current["Env.WizardUndoOlder"] : error;
    }

    private async Task<string> AttachMessage(FirstAttachResult result)
    {
        if (result.Outcome == FirstAttachOutcome.NoProcess)
        {
            bool running;
            try { running = await Task.Run(PortalRunning); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
            {
                /* swallow(env-probe): an unreadable process list leaves the general "not running" advice */
                running = false;
            }
            return Loc.Current.T(running ? "Env.WizardAttachInvisible" : "Env.WizardAttachNotRunning", ReleaseName);
        }
        string message = Loc.Current[result.Outcome switch
        {
            FirstAttachOutcome.Connected => result.Released == true ? "Env.WizardAttachConnected" : "Env.WizardAttachWorked",
            FirstAttachOutcome.SessionJoined => "Env.WizardSessionJoined",
            FirstAttachOutcome.Busy => "Env.WizardAttachBusy",
            FirstAttachOutcome.NoSession => "Env.WizardAttachNoSession",
            FirstAttachOutcome.Cancelled => "Env.WizardAttachCancelled",
            FirstAttachOutcome.AccessDenied => "Env.WizardAttachDenied",
            FirstAttachOutcome.ProcessInUse => "Env.WizardAttachInUse",
            _ => "Env.WizardAttachFailed",
        }];
        // Never say that TIA Portal is free without having seen it.
        string held = result.Released switch
        {
            true => "", false => Loc.Current["Env.WizardStillHeld"], _ => Loc.Current["Env.WizardReleaseUnknown"],
        };
        return string.Join("\n", new[] { message, result.Detail, held }.Where(line => line.Length > 0));
    }

    private string Copy(string text)
    {
        if (Shell != null) Shell.Copy(text); else _page.CopyText(text);
        return Loc.Current["Toast.Copied"];
    }

    private void LoadCards()
    {
        _cards = Shell?.ClientCards ?? [];
        _client = _cards.FirstOrDefault(card => card.Id == _client?.Id) ?? _cards.FirstOrDefault(card => card.Detected) ?? _cards.FirstOrDefault();
    }

    private void LoadEndpoint()
    {
        if (_endpointText.Length == 0 && Shell?.SavedEndpoint is { Address.Length: > 0 } saved)
            _endpointText = "http://" + saved.Address + ":" + saved.Port + "/mcp";
    }

    // Inside a virtual machine the network cards have ordinary names, so a name cannot recommend one: a single address is selected,
    // and with several the user compares them with the host's.
    private void ScanAddresses()
    {
        var all = Shell?.Addresses() ?? [];
        _hypervisorHost = all.Any(a => a.HypervisorHost);
        _addresses = all.Where(a => a.Eligible).OrderBy(a => a.Name, StringComparer.Ordinal)
            .Select(a => new SetupWizardAddress(a.Address.ToString(), a.Name, a.Description)).Distinct().ToArray();
        var kept = _addresses.FirstOrDefault(a => a.Address == _address?.Address);
        if (kept == null) _setup = null;
        // A service that was set up before keeps its address and port, so clients that use them keep working.
        var saved = Shell?.SavedService;
        if (!_portEdited && saved is { } service) _port = service.Port;
        kept ??= _addresses.FirstOrDefault(a => a.Address == saved?.Address);
        _address = kept ?? (_addresses.Count == 1 ? _addresses[0] : null);
    }

    // "http://192.168.56.10:8765/mcp", "192.168.56.10:8765" or "192.168.56.10"; null for anything else.
    internal static (string Address, string Port)? ParseEndpoint(string text)
    {
        var match = Regex.Match(text.Trim(), @"\A(?:http://)?(?<address>\d{1,3}(?:\.\d{1,3}){3})(?::(?<port>\d{1,5}))?(?:/mcp)?/?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success || !IPAddress.TryParse(match.Groups["address"].Value, out var address)) return null;
        string port = match.Groups["port"].Success ? match.Groups["port"].Value : DefaultPort;
        return int.Parse(port, CultureInfo.InvariantCulture) is > 0 and <= 65535 ? (address.ToString(), port) : null;
    }
}
