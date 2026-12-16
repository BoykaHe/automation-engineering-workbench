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
    private bool _portEdited, _fixRunning, _hypervisorHost;
    private GuidedSetupResult? _setup, _probe, _answer;
    internal GuidedSetupResult? Setup => _setup;
    // The address behind a successful test of the text as it is now.
    private (string Address, int Port)? _tested;
    private SetupWizardAddress? _address;
    private IReadOnlyList<SetupWizardAddress> _addresses = [];

    /// <summary>Whether a TIA Portal process runs at all, to tell "not running" from "running but not reachable".</summary>
    internal Func<bool> PortalRunning { get; set; } = () => WindowsEnvironmentSources.Create().PortalOwners().Processes.Count > 0;
    /// <summary>Whether one of them belongs to this user in this Windows session, so that another user's does not matter.</summary>
    internal Func<bool> PortalUsable { get; set; } = () => WindowsEnvironmentSources.Create().PortalOwners() is var owners
        && owners.Processes.Any(process => !owners.OtherUser(process) && !owners.OtherSession(process) && !owners.LikelyElevated(process));

    public string ActionResult => _results.GetValueOrDefault(_step, "");
    public bool HasActionResult => ActionResult.Length > 0;

    public SetupWizardAction PrimaryAction => _step switch
    {
        SetupWizardStep.Path => _role == SetupWizardRole.Sample ? SetupWizardAction.OpenSample : SetupWizardAction.Continue,
        SetupWizardStep.Release => SetupWizardAction.OpenMcp,
        SetupWizardStep.Membership when Row("membership") is { Warning: true } && !_awaitingLogon => SetupWizardAction.JoinGroup,
        SetupWizardStep.AllowList => SetupWizardAction.AttachTia,
        SetupWizardStep.Deployment => SetupWizardAction.RunRemoteSetup,
        SetupWizardStep.Endpoint => SetupWizardAction.ProbeEndpoint,
        SetupWizardStep.Service => SetupWizardAction.StartLocal,
        SetupWizardStep.Connect => SetupWizardAction.CopyPrompt,
        _ => SetupWizardAction.None,
    };
    public SetupWizardAction SecondaryAction => _step switch
    {
        SetupWizardStep.Release when Tone == FeatureTone.Warning => SetupWizardAction.Later,
        SetupWizardStep.AllowList when RegText.Length > 0 => SetupWizardAction.CopyReg,
        _ => SetupWizardAction.None,
    };
    public string PrimaryLabel => ActionLabel(PrimaryAction);
    public string SecondaryLabel => ActionLabel(SecondaryAction);
    public bool HasPrimary => PrimaryAction != SetupWizardAction.None;
    public bool HasSecondary => SecondaryAction != SetupWizardAction.None;
    public bool CanCopyReg => SecondaryAction == SetupWizardAction.CopyReg;
    public bool ShowSecondary => HasSecondary && !CanCopyReg;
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
        SetupWizardAction.ProbeEndpoint => "Env.WizardProbe",
        SetupWizardAction.StartLocal => "Env.WizardStartLocal",
        SetupWizardAction.DisconnectTia => "Env.WizardDisconnect",
        _ => "Env.WizardCopyPrompt",
    }];

    internal bool CanRun(SetupWizardAction action) => action switch
    {
        SetupWizardAction.None => false,
        SetupWizardAction.Continue => _role is not (SetupWizardRole.None or SetupWizardRole.Sample),
        SetupWizardAction.Later or SetupWizardAction.CopyReg or SetupWizardAction.CopyPrompt => true,
        SetupWizardAction.DetachSession => ShowJoinedSession,
        SetupWizardAction.CopyEndpoint => IsConnect && _role == SetupWizardRole.Host ? _tested != null : ServiceReady,
        _ => FixesAvailable && Shell != null && action switch
        {
            SetupWizardAction.JoinGroup => Row("membership")?.Check.CanRepair == true && !_fixRunning,
            SetupWizardAction.AttachTia => !ShowJoinedSession,
            SetupWizardAction.RunRemoteSetup => _address != null && _port.Trim().Length > 0,
            SetupWizardAction.ProbeEndpoint => _endpointText.Trim().Length > 0,
            SetupWizardAction.StartLocal => _port.Trim().Length > 0,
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
            _address = value; _setup = null; LostAddress = "";
            OneClick.ReadPermission();
            RefreshAll();
        }
    }
    public string Port
    {
        get => _port;
        set { if (_port == value) return; _port = value; _portEdited = true; _setup = null; RefreshAll(); }
    }
    // Same computer: the port of the service on 127.0.0.1 and whether it starts together with the Workbench.
    public bool IsService => _step == SetupWizardStep.Service;
    private int? PortNumber => int.TryParse(_port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535
        ? port : null;
    public bool CanAutoStart => FixesAvailable && Shell != null && PortNumber != null;
    /// <summary>The question names exactly what would start, so a later change of the release or port is visible.</summary>
    public string AutoStartQuestion => Loc.Current.T("Env.WizardAutoStart", ReleaseName + " · " + ConfigCore.LoopbackAddress + ":" + _port.Trim());
    public bool AutoStart
    {
        get => IsService && PortNumber is { } port && Shell?.AutoStarts(_page.Host.Release, port) == true;
        set
        {
            if (CanAutoStart && PortNumber is { } port && value != AutoStart) Shell!.SetAutoStart(value, port);
            RefreshAll();
        }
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
    private bool ServiceReady => RoleUrl.Length > 0 && _answer is { Ready: true } && _setup?.Ready != false;

    /// <summary>
    /// The running service when it is the one this role sets up. A virtual machine's service must be reachable from the host, and the
    /// service for an AI client on this computer stays on 127.0.0.1; the other kind is no progress of this guide.
    /// </summary>
    internal string RoleUrl => Uri.TryCreate(ServiceUrl, UriKind.Absolute, out var url) && url.IsLoopback == (_role == SetupWizardRole.SameComputer)
        ? ServiceUrl : "";

    /// <summary>Completes when the running check of the service is done.</summary>
    internal Task ServiceCheck { get; private set; } = Task.CompletedTask;
    private void CheckService(bool working = false)
    {
        if (Shell == null || ServiceUrl.Length == 0 || !Active && !working || !ServiceCheck.IsCompleted) return;
        ServiceCheck = Run(Shell);
        async Task Run(ISetupWizardShell shell)
        {
            string url = ServiceUrl;
            var answer = await shell.ProbeServiceAsync();
            if (url == ServiceUrl) _answer = answer;
            RefreshAll();
        }
    }
    // The address a step shows with its own copy button, and whether that address is the one copied last.
    private string ShownAddress => IsConnect ? ConnectUrl : ServiceUrl;
    private string _copiedAddress = "";
    public bool CanCopyAddress => !_busy && CanRun(SetupWizardAction.CopyEndpoint);
    public bool AddressCopied => (IsConnect || ShowServiceUrl) && _copiedAddress.Length > 0 && _copiedAddress == ShownAddress;

    /// <summary>Who reaches the service and whether changes are asked for, with the approval setting as it is now.</summary>
    public string LocalExposure => Loc.Current[Shell?.ApprovalEnabled == false ? "Config.LocalExposureOpen" : "Config.LocalExposure"];
    public string NetworkExposure => Loc.Current["Config.NetworkExposure"]
        + (Shell?.ApprovalEnabled == false ? "\n" + Loc.Current["Config.RemoteExposureOpen"] : "");
    internal void RefreshExposure() { Raise(nameof(LocalExposure)); Raise(nameof(NetworkExposure)); }

    public bool ShowServiceUrl => _step == SetupWizardStep.Finish && ServiceReady;

    // Host: the virtual machine's service URL.
    public bool IsEndpoint => _step == SetupWizardStep.Endpoint;
    public string EndpointText
    {
        get => _endpointText;
        set { if (_endpointText == value) return; _endpointText = value; _probe = null; _tested = null; RefreshAll(); }
    }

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
                // The one-button setup named this change before its button was clicked.
                return JoinGroup(confirm: !OneClick.Running).Resolve();
            case SetupWizardAction.AttachTia:
                LastAttach = null;
                LastAttach = await shell.AttachProcessAsync();
                string attached = await AttachMessage(LastAttach);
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
            case SetupWizardAction.StartLocal:
                string local = _port;
                _setup = null;
                var service = await shell.StartLocalServiceAsync(local.Trim());
                if (role != _role || local != _port) return "";
                _setup = service;
                _answer = service.Ready ? service : null;
                return "";
            case SetupWizardAction.CopyEndpoint:
                Copy(ShownAddress);
                _copiedAddress = ShownAddress;
                return "";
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
    internal LocalizedText JoinGroup(bool confirm = true)
    {
        if (SampleMode) return LocalizedText.Key("Env.WizardSampleBlocked");
        if (Shell is not { } shell || !_page.Environment.CanFix) return _page.Environment.Fix("membership");
        if (confirm && !shell.Confirm(JoinDetail, Loc.Current["Env.WizardJoinGroup"])) return LocalizedText.Key("Env.WizardCancelled");
        _fixRunning = true;
        return _page.Environment.Fix("membership");
    }

    /// <summary>The exact change that joining the group makes, and how to undo it.</summary>
    internal string JoinDetail
    {
        get
        {
            string user = CurrentUser();
            return Loc.Current.T("Env.WizardJoinConfirm", GroupName, user, "net localgroup \"" + GroupName + "\" \"" + user + "\" /add")
                + "\n\n" + Loc.Current["Config.AskAdministrator"];
        }
    }

    /// <summary>The outcome of the last connection to TIA Portal.</summary>
    internal FirstAttachResult? LastAttach { get; private set; }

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

    /// <summary>On the access step: brings TIA Portal to the front, or says in the step that Windows did not allow it.</summary>
    public void ShowTia()
    {
        _results.Remove(SetupWizardStep.AllowList);
        if (Shell?.ShowTiaWindow() == false) _results[SetupWizardStep.AllowList] = Loc.Current["Env.OneClickTiaRefused"];
        RefreshAll();
    }

    private string Copy(string text)
    {
        if (Shell != null) Shell.Copy(text); else _page.CopyText(text);
        return Loc.Current["Toast.Copied"];
    }

    private void LoadEndpoint()
    {
        if (_endpointText.Length == 0 && Shell?.SavedEndpoint is { Address.Length: > 0 } saved)
            _endpointText = "http://" + saved.Address + ":" + saved.Port + "/mcp";
    }

    // A service that was set up on this computer before keeps its port, so AI clients that have the address keep working.
    private void LoadLocalPort()
    {
        if (_portEdited) return;
        _port = RoleUrl.Length > 0 ? new Uri(RoleUrl).Port.ToString(CultureInfo.InvariantCulture)
            : Shell?.SavedService is { Address: ConfigCore.LoopbackAddress } saved ? saved.Port : DefaultPort;
    }

    // Inside a virtual machine the network cards have ordinary names, so a name cannot recommend one: a single address is selected,
    // and with several the user compares them with the host's.
    /// <summary>The address that was chosen and no longer exists; empty once another one is chosen.</summary>
    internal string LostAddress { get; private set; } = "";
    internal void ScanAddresses() { FindAddresses(); if (ShowOneClick) OneClick.ReadPermission(); }
    private void FindAddresses()
    {
        var all = Shell?.Addresses() ?? [];
        var shown = _addresses;
        _hypervisorHost = all.Any(a => a.HypervisorHost);
        _addresses = all.Where(a => a.Eligible).OrderBy(a => a.Name, StringComparer.Ordinal)
            .Select(a => new SetupWizardAddress(a.Address.ToString(), a.Name, a.Description)).Distinct().ToArray();
        // The one-button setup proposes the address saved before, else the network made for the host, else the one with a gateway.
        var likely = all.Where(a => a.Eligible).OrderByDescending(a => a.Address.ToString() == Shell?.SavedService?.Address)
            .ThenByDescending(a => a.Recommended).ThenByDescending(a => a.Gateway).FirstOrDefault(a => a.Recommended || a.Gateway
                || a.Address.ToString() == Shell?.SavedService?.Address);
        if (_oneClick && _addresses.Count > 1)
            _addresses = _addresses.Select(a => a.Address == likely?.Address.ToString() ? a with { Suggested = true } : a).ToArray();
        // An unchanged address stays the same row of the list.
        _addresses = _addresses.Select(a => shown.FirstOrDefault(a.Equals) ?? a).ToArray();
        var kept = _addresses.FirstOrDefault(a => a.Address == (_address?.Address ?? LostAddress));
        if (kept != null) LostAddress = "";
        if (kept == null) _setup = null;
        // A service that was set up before keeps its address and port, so clients that use them keep working.
        var saved = Shell?.SavedService;
        if (!_portEdited && saved is { } service) _port = service.Port;
        if (!_portEdited && Uri.TryCreate(RoleUrl, UriKind.Absolute, out var running)) _port = running.Port.ToString(CultureInfo.InvariantCulture);
        // The card the user chose is gone. Another one may be in another network, so only the user takes it.
        if (_oneClick && kept == null && (_address?.Address ?? LostAddress) is { Length: > 0 } lost) { _address = null; LostAddress = lost; return; }
        kept ??= _addresses.FirstOrDefault(a => a.Address == saved?.Address);
        _address = kept ?? (_addresses.Count == 1 ? _addresses[0] : _addresses.FirstOrDefault(a => a.Suggested));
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
