using System.Collections.Generic;
using System.Linq;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Configuration;

/// <summary>
/// Typed state and controlled commands of the MCP configuration page. The view binds its inputs to these properties,
/// reacts to their changes and runs every button through one of the commands, so a failure reaches the page's own
/// report (activity log and toast) instead of an unobserved <c>async void</c>. Public because WPF bindings resolve
/// properties on public types only.
/// </summary>
public sealed class ConfigurationViewModel : ObservableObject
{
    private string? releaseKey;
    private InstalledReleases installed = InstalledReleases.Unknown;
    private string releaseNote = "", installName = "", installProblem = "";
    private bool installReady, editingInstall, markMissing;
    private IReadOnlyList<TiaVersionDescriptor> installedChoices = [];
    private bool releaseEnabled = true;
    private bool remote = true;
    private string address = "";
    private string port = "8765";
    private string tiaPath = "";
    private UpdateInfo? latestUpdate;
    private string serviceProblem = "";
    private string autoStartNote = "";
    private bool portInUse, startWithWorkbench, addressCopied;

    /// <summary>Catalogue key of the selected release (the checked release tile).</summary>
    public string? ReleaseKey
    {
        get => releaseKey;
        set
        {
            // A release that is not on this computer cannot be chosen; the controls show the current one again.
            if (value != null && !Installed.CanSelect(value)) Raise(); else SetRelease(value);
        }
    }

    /// <summary>Follows a release that was decided elsewhere: the session, the saved settings or the installations.</summary>
    internal void SetRelease(string? key) { if (Set(ref releaseKey, key, nameof(ReleaseKey))) Raise(nameof(SelectedRelease)); }

    /// <summary>The releases that can be selected; unknown, and then all, until a scan found one and always in the remote mode.</summary>
    public InstalledReleases Installed { get => installed; internal set => Set(ref installed, value); }
    /// <summary>Releases that are not on this computer are marked as such.</summary>
    public bool MarkMissing { get => markMissing; internal set => Set(ref markMissing, value); }
    /// <summary>The releases to choose from after a start was refused because the selected one is not installed here.</summary>
    public IReadOnlyList<TiaVersionDescriptor> InstalledChoices { get => installedChoices; internal set => Set(ref installedChoices, value); }
    /// <summary>Which release replaced which, and why; empty when nothing was corrected.</summary>
    public string ReleaseNote { get => releaseNote; internal set { if (Set(ref releaseNote, value)) Raise(nameof(HasReleaseNote)); } }
    public bool HasReleaseNote => releaseNote.Length > 0;

    /// <summary>Runnable catalogue entry for <see cref="ReleaseKey"/>, or null while nothing is selected.</summary>
    public TiaVersionDescriptor? SelectedRelease =>
        releaseKey == null ? null : TiaVersionCatalog.Runnable.FirstOrDefault(release => release.Key == releaseKey);

    public bool ReleaseEnabled { get => releaseEnabled; set => Set(ref releaseEnabled, value); }

    /// <summary>
    /// The service listens on a network address for another computer; otherwise on this computer's own address. RemoteNav binds it;
    /// the view keeps LocalNav opposite.
    /// </summary>
    public bool IsRemote { get => remote; set => Set(ref remote, value); }

    /// <summary>Network address as typed; validation happens where the endpoint is used. This computer's own address is never typed.</summary>
    public string Address { get => address; set => Set(ref address, value ?? ""); }

    /// <summary>Endpoint port as typed, so an invalid entry stays visible and is reported where it is used.</summary>
    public string Port { get => port; set => Set(ref port, value ?? ""); }

    public string TiaPath { get => tiaPath; set => Set(ref tiaPath, value ?? ""); }
    /// <summary>"TIA Portal V21" for the selected release.</summary>
    public string InstallName { get => installName; internal set => Set(ref installName, value); }
    /// <summary>The folder holds the selected release. Neither ready nor a problem: it is still being looked at.</summary>
    public bool InstallReady { get => installReady; internal set => Set(ref installReady, value); }
    /// <summary>Why the folder cannot be used and what helps; empty otherwise.</summary>
    public string InstallProblem { get => installProblem; internal set { if (Set(ref installProblem, value)) Raise(nameof(HasInstallProblem)); } }
    public bool HasInstallProblem => installProblem.Length > 0;
    /// <summary>The field for the folder is open: the user asked for it, or the folder has a problem.</summary>
    public bool EditingInstall { get => editingInstall; set => Set(ref editingInstall, value); }

    /// <summary>Why the service did not start or ended by itself; empty otherwise.</summary>
    public string ServiceProblem { get => serviceProblem; internal set { if (Set(ref serviceProblem, value)) Raise(nameof(HasServiceProblem)); } }
    public bool HasServiceProblem => serviceProblem.Length > 0;
    /// <summary>The problem is a port another program uses, so the page offers to change it.</summary>
    public bool PortInUse { get => portInUse; internal set => Set(ref portInUse, value); }
    /// <summary>Start the service on this computer's own address together with the Workbench.</summary>
    public bool StartWithWorkbench { get => startWithWorkbench; set => Set(ref startWithWorkbench, value); }
    /// <summary>What the switch starts, or why it starts nothing.</summary>
    public string AutoStartNote { get => autoStartNote; internal set => Set(ref autoStartNote, value); }
    /// <summary>The address shown now is the one that was copied last.</summary>
    public bool AddressCopied { get => addressCopied; internal set => Set(ref addressCopied, value); }
    public ServiceConnectionsViewModel Connections { get; } = new();

    /// <summary>Last successful update check.</summary>
    public UpdateInfo? LatestUpdate { get => latestUpdate; set => Set(ref latestUpdate, value); }

    public required AsyncCommand TestConnection { get; init; }
    public required AsyncCommand CopyEndpoint { get; init; }
    public required AsyncCommand CopyExample { get; init; }
    public required AsyncCommand OpenConnectionGuide { get; init; }
    public required AsyncCommand OpenApprovalSettings { get; init; }
    public required AsyncCommand StartService { get; init; }
    public required AsyncCommand StopService { get; init; }
    public required AsyncCommand EditPort { get; init; }
    public required AsyncCommand SaveStartWithWorkbench { get; init; }
    public required AsyncCommand ConfigureNetwork { get; init; }
    public required AsyncCommand BrowseInstallation { get; init; }
    public required AsyncCommand DetectInstallation { get; init; }
    public required AsyncCommand ClearLog { get; init; }
    public required AsyncCommand RefreshHosts { get; init; }
    public required AsyncCommand CheckUpdate { get; init; }
    public required AsyncCommand RunUpdate { get; init; }
    public required AsyncCommand OpenReleases { get; init; }
    public required AsyncCommand OpenProjectPage { get; init; }
}
