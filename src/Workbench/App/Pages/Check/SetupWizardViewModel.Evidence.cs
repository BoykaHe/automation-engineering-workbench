using System.Threading.Tasks;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

// Connecting the AI client: the address to enter, and what the service of this window sees of the client (ADR 0061 D5).
public sealed partial class SetupWizardViewModel
{
    private static readonly ServiceConnectionsViewModel NoConnections = new();
    private bool _disposed;

    public bool IsConnect => _step == SetupWizardStep.Connect;
    /// <summary>The address this computer's AI client needs: the service started here, or the virtual machine's one that answered.</summary>
    public string ConnectUrl => _role == SetupWizardRole.Host ? _tested is { } tested ? "http://" + tested.Address + ":" + tested.Port + "/mcp" : ""
        : RoleUrl;
    public bool HasConnectUrl => IsConnect && ConnectUrl.Length > 0;
    public string Prompt => Loc.Current["Env.WizardPrompt"];
    /// <summary>On the host the sessions and calls are in the virtual machine.</summary>
    public bool HostEvidence => IsConnect && _role == SetupWizardRole.Host;

    public ServiceConnectionsViewModel Connections => Shell?.Connections ?? NoConnections;
    /// <summary>The service of this window is the one this step is about.</summary>
    public bool ShowConnections => (_step is SetupWizardStep.Connect or SetupWizardStep.Finish) && _role != SetupWizardRole.Host && RoleUrl.Length > 0;
    /// <summary>The view refreshes the evidence on a timer while this is true.</summary>
    internal bool EvidenceVisible => Active && ShowConnections && (!_oneClick || OneClick.IsDone);

    /// <summary>Completes when the running refresh is done.</summary>
    internal Task EvidenceRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>Reads the live evidence; does nothing while it is not on screen.</summary>
    internal void RefreshEvidence()
    {
        if (!EvidenceVisible || _disposed || Shell is not { } shell || !EvidenceRefresh.IsCompleted) return;
        EvidenceRefresh = Run(shell);
        async Task Run(ISetupWizardShell source)
        {
            await source.RefreshConnectionsAsync();
            if (!_disposed) RefreshAll();
        }
    }

    internal void Dispose() => _disposed = true;
}
