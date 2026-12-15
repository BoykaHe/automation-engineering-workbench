using System.Collections.Generic;
using System.Threading.Tasks;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>What the setup guide asks of the window: confirmations, navigation and the existing connection, MCP and Clients page flows.</summary>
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
    /// <summary>Host: uses the virtual machine's address for the client configuration and probes it. Changes nothing on this computer.</summary>
    public Task<GuidedSetupResult> ProbeRemoteAsync(string address, string port);
    /// <summary>The URL of the service this window runs; empty while it runs none.</summary>
    public string ServiceEndpoint { get; }
    /// <summary>The address and port the service of the selected release was last started with; null when none is saved.</summary>
    public (string Address, string Port)? SavedService { get; }
    /// <summary>The address and port the MCP page holds.</summary>
    public (string Address, string Port) SavedEndpoint { get; }
    public IReadOnlyList<ClientProfile> ClientCards { get; }
    /// <summary>The Clients page write with its confirmation, for this computer or for the tested address; null when the user cancelled.</summary>
    public ClientConfigurationWriter? WriteClients(IReadOnlyList<ClientProfile> profiles, (string Address, int Port)? remote);
    public void UndoClients(ClientConfigurationWriter writer);
    public IReadOnlyList<AdapterAddress> Addresses();
    public void Copy(string text);
}

public enum SetupWizardAction
{
    None, Continue, OpenSample, Later, OpenMcp, JoinGroup, AttachTia, CopyReg, RunRemoteSetup, CopyEndpoint, ProbeEndpoint, WriteClient, UndoClient,
    CopyPrompt, DisconnectTia, DetachSession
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
    public string Title { get; private set; } = "";
    public FeatureTone Tone { get; private set; } = FeatureTone.Unchecked;
    public bool Current { get; private set; }
    public string Glyph => Tone == FeatureTone.Success ? "✓" : Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string IconState => Current ? "Current" : Tone == FeatureTone.Success ? "Done" : "Wait";
    public string AccessibleName => Number + ". " + Title + " · " + Loc.Current[SetupWizardViewModel.ToneKey(Tone)];

    internal void Update(string title, FeatureTone tone, bool current)
    {
        Title = title; Tone = tone; Current = current;
        Raise(string.Empty);
    }
}

public sealed record SetupWizardAddress(string Address, string Adapter, string Description)
{
    public string Label => Address + " · " + Adapter + (Description.Length > 0 && Description != Adapter ? " · " + Description : "");
}

public sealed record SetupWizardStageCell(string Name, string Status, FeatureTone Tone, string Evidence)
{
    public string AccessibleName => Name + " · " + Status;
}

public sealed record SetupWizardClientRow(string Client, IReadOnlyList<SetupWizardStageCell> Stages, string NextStep, bool Unverified)
{
    public bool HasNextStep => NextStep.Length > 0;
}
