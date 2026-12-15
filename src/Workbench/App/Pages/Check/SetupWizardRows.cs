using System.Collections.Generic;
using System.Threading.Tasks;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>What the setup guide asks of the window: confirmations, navigation and the existing connection and MCP page flows.</summary>
internal interface ISetupWizardShell
{
    public bool Confirm(string message, string title);
    public Task OpenSampleAsync();
    public void Navigate(string page);
    /// <summary>The read-only sample project is open: nothing may connect to TIA or change this computer.</summary>
    public bool SampleMode { get; }
    /// <summary>Connects to a TIA process the user picks, so TIA Portal asks for permission, and releases it again.</summary>
    public Task<FirstAttachResult> AttachProcessAsync();
    /// <summary>The panel is joined to a session, an AI client's or the user's own. The guide does nothing in it.</summary>
    public bool SessionJoined { get; }
    /// <summary>The session popover's "Detach panel only".</summary>
    public void DetachSession();
    /// <summary>This Workbench is connected to a TIA Portal in its own session, so no AI client can connect to it.</summary>
    public bool HoldsTia { get; }
    public Task DisconnectTiaAsync();
    /// <summary>Whether the service this window runs answers now.</summary>
    public Task<GuidedSetupResult> ProbeServiceAsync();
    /// <summary>Virtual machine: port check, network permission (preview, UAC), service start and local probe.</summary>
    public Task<GuidedSetupResult> RunRemoteSetupAsync(string address, string port);
    /// <summary>Host: probes the virtual machine's address and keeps one that answered. Changes nothing on this computer's network.</summary>
    public Task<GuidedSetupResult> ProbeRemoteAsync(string address, string port);
    /// <summary>The URL of the service this window runs; empty while it runs none.</summary>
    public string ServiceEndpoint { get; }
    /// <summary>The address and port the service of the selected release was last started with; null when none is saved.</summary>
    public (string Address, string Port)? SavedService { get; }
    /// <summary>The address and port the MCP page holds.</summary>
    public (string Address, string Port) SavedEndpoint { get; }
    /// <summary>Same computer: starts the service on 127.0.0.1 and probes it. Nothing elevates; a busy port names its owner.</summary>
    public Task<GuidedSetupResult> StartLocalServiceAsync(string port);
    /// <summary>Whether exactly this release and port start together with the Workbench.</summary>
    public bool AutoStarts(string release, int port);
    public void SetAutoStart(bool start, int port);
    /// <summary>Changes to a project wait for the user's approval in this Workbench.</summary>
    public bool ApprovalEnabled { get; }
    /// <summary>Who uses the service of this window; null while the window has no MCP page yet.</summary>
    public ServiceConnectionsViewModel? Connections { get; }
    public Task RefreshConnectionsAsync();
    public IReadOnlyList<AdapterAddress> Addresses();
    /// <summary>Uses another installed release; refused while a session or the service holds the present one.</summary>
    public void SelectRelease(string key);
    /// <summary>Asks Windows to bring the window of the TIA Portal being connected, or the question it waits with, to the front. Nothing in
    /// it is operated. False when Windows refused or no window was found.</summary>
    public bool ShowTiaWindow();
    /// <summary>Whether Windows lets other computers reach this address: the URL reservation and the firewall rule. Null: not readable.</summary>
    public Task<NetworkPermission> ReadNetworkPermissionAsync(string address, string port);
    /// <summary>Opens the document with the entries for each AI client.</summary>
    public void OpenConnectionGuide();
    public void Copy(string text);
}

/// <summary>
/// BlockedBy: the name of a firewall rule that blocks the service. MaybeBlockedBy: one that can be meant for another network, because Windows
/// does not list the network of the address. UrlTaken: another Windows user holds the reservation. NotReadReason: why nothing could be read.
/// A class, so that no empty value exists beside the ones made here.
/// </summary>
public sealed record NetworkPermission(bool? Url, bool? Firewall, string BlockedBy = "", bool UrlTaken = false, string NotReadReason = "",
    string MaybeBlockedBy = "")
{
    internal static NetworkPermission NotRead(string reason) => new(null, null, NotReadReason: reason);
}

public enum SetupWizardAction
{
    None, Continue, OpenSample, Later, OpenMcp, JoinGroup, AttachTia, CopyReg, RunRemoteSetup, StartLocal, CopyEndpoint,
    ProbeEndpoint, CopyPrompt, DisconnectTia, DetachSession
}

/// <summary>One answer to "what is this computer?".</summary>
public sealed class SetupWizardRoleRow(SetupWizardRole role) : ObservableObject
{
    public SetupWizardRole Role { get; } = role;
    public bool Selected { get; private set; }
    public string Title => Loc.Current[Role switch
    {
        SetupWizardRole.SameComputer => "Env.WizardRoleSame",
        SetupWizardRole.VirtualMachine => "Env.WizardRoleVm",
        SetupWizardRole.Host => "Env.WizardRoleHost",
        _ => "Env.WizardRoleSample",
    }];
    public string Help => Loc.Current[Role switch
    {
        SetupWizardRole.SameComputer => "Env.WizardRoleSameHelp",
        SetupWizardRole.VirtualMachine => "Env.WizardRoleVmHelp",
        SetupWizardRole.Host => "Env.WizardRoleHostHelp",
        _ => "Env.WizardRoleSampleHelp",
    }];
    internal void Update(bool selected) { Selected = selected; Raise(string.Empty); }
}

/// <summary>One entry of the stepper. The instances stay while the role stays, so keyboard focus survives a refresh.</summary>
public sealed class SetupWizardStepRow(SetupWizardStep step, int number) : ObservableObject
{
    public SetupWizardStep Step { get; } = step;
    public int Number { get; } = number;
    /// <summary>The goal of the step; the list shows its short name.</summary>
    public string Title { get; private set; } = "";
    public string ShortTitle => SetupWizardViewModel.ShortTitle(Step);
    public FeatureTone Tone { get; private set; } = FeatureTone.Unchecked;
    public bool Current { get; private set; }
    public string Glyph => Tone == FeatureTone.Success ? "✓" : Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string IconState => Current ? "Current" : Tone == FeatureTone.Success ? "Done" : "Wait";
    public string AccessibleName => Number + ". " + ShortTitle + " · " + Loc.Current[SetupWizardViewModel.ToneKey(Tone)];

    internal void Update(string title, FeatureTone tone, bool current)
    {
        Title = title; Tone = tone; Current = current;
        Raise(string.Empty);
    }
}

public sealed record SetupWizardAddress(string Address, string Adapter, string Description)
{
    /// <summary>The most likely one of several; the user can choose another.</summary>
    public bool Suggested { get; init; }
    public string Label => Address + (Suggested ? " (" + Loc.Current["Env.OneClickSuggested"] + ")" : "") + " · " + Adapter
        + (Description.Length > 0 && Description != Adapter ? " · " + Description : "");
}
