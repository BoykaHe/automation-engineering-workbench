using TiaMcp.Adapters.Contracts;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>Composes the workbench and owns navigation and window-wide services.</summary>
public sealed class MainViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private readonly IProjectClient _client;
    private readonly IMcpSessionClient? _mcp;
    private MainView _view = MainView.Blocks;
    private bool _isConfigurationPage;

    public MainViewModel() : this(new McpProjectClient(new McpSessionClient()), new WpfDialogService()) { }

    internal MainViewModel(bool offlineDemo)
        : this(new McpProjectClient(offlineDemo ? new OfflineSessionClient() : new McpSessionClient()), new WpfDialogService(), offlineDemo) { }

    public MainViewModel(IProjectClient client, IDialogService dialogs, bool offlineDemo = false, IVersionControlClient? versionControl = null,
        ILibraryCatalog? libraries = null)
    {
        OfflineDemo = offlineDemo;
        _client = client;
        AtlasService = client is McpProjectClient mcpProject ? new McpAtlasService(mcpProject) : new Services.Stubs.AtlasService(client);
        Activity = new WorkbenchActivity();
        Engineering = new EngineeringViewModel(client, dialogs, Activity);
        Session = new SessionViewModel(client, dialogs, Activity, LoadProjectAsync);
        // ConnectProjectToWorkspace matches deviceFilter against the device name, never the software path in DeviceInfo.Id.
        VersionControl = versionControl != null ? new VersionControlViewModel(versionControl, dialogs, Activity,
                () => Engineering.SelectedDevice?.Name, () => SelectedReleaseKey)
            : client is McpProjectClient vcProject
            ? new VersionControlViewModel(new McpVersionControlClient(vcProject), dialogs, Activity, () => null)
            : throw new ArgumentException("The Workbench project client must be the MCP operator client.", nameof(client));
        if (client is McpProjectClient project)
        {
            _mcp = project.Session;
            Panel = new McpSessionPanel(_mcp, () => SelectedReleaseKey, Activity, Session.ApplySharedStateAsync);
            project.ResultChanged += OnMcpResult;
        }
        Libraries = new LibrariesViewModel(libraries ?? new LibraryCatalogService(), client as McpProjectClient, Activity, dialogs,
            () => Engineering is { SelectedDevice: { Category: "Plc", Id: { } plc }, FocusedBlock: { Kind: "FB" or "FC" } block }
                ? new(plc, block.Path, block.Name) : null);
        Engineering.ComponentLibraryChanged += Libraries.OnLibrarySaved;
        Session.PropertyChanged += OnSessionChanged;
        Engineering.PropertyChanged += OnEngineeringChanged;
        Activity.PropertyChanged += OnActivityChanged;
        _client.Log += OnClientLog;
        _client.Progress += OnBridgeProgress;
        _versionControlVisible = VersionControlPageVisible;
    }

    public McpSessionPanel? Panel { get; }
    public bool OfflineDemo { get; }
    internal static bool OfflineDemoRequested(string[] args) => args
        .Any(a => a.Equals("--mock", StringComparison.OrdinalIgnoreCase) || a.Equals("--demo", StringComparison.OrdinalIgnoreCase));
    public bool HasMcpPanel => Panel != null && !OfflineDemo;
    internal static bool SampleRequested(string[] args) => args.Any(a => a.Equals("--sample", StringComparison.OrdinalIgnoreCase));

    /// <summary>The read-only sample project is open; the session stays disconnected.</summary>
    public bool SampleMode => Engineering.IsSample;
    public bool ShowConnectionForm => Session.ShowConnectionForm && !SampleMode;
    /// <summary>Project documents can be read: from a connected session or from the sample.</summary>
    public bool CanReadProject => Session.IsConnected || SampleMode;
    /// <summary>Where the sample comes from; the installed package by default.</summary>
    internal Func<SampleProjectClient?> SampleSource { get; set; } = () => SampleProjectClient.FromBundle(AppContext.BaseDirectory);

    /// <summary>Opens the shipped read-only sample in place of a TIA project. Only while disconnected; the demo has no project page.</summary>
    public async Task OpenSampleAsync()
    {
        if (OfflineDemo || SampleMode) return;
        if (Session.IsConnected)
        {
            Activity.Notify(ToastKind.Warning, Localization.LocalizedText.Key("Sample.DisconnectFirst"), "sample");
            return;
        }
        SampleProjectClient? sample;
        // Any fault in the shipped files (missing members, bad JSON, unreadable exports) is a message, never a crash.
        try { sample = SampleSource(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Activity.Notify(ToastKind.Error, Localization.LocalizedText.Key("Sample.Invalid", error.Message), "sample");
            Activity.AppendLocalized("Sample.Invalid", error.Message);
            return;
        }
        if (sample == null)
        {
            Activity.Notify(ToastKind.Error, Localization.LocalizedText.Key("Sample.Missing"), "sample");
            return;
        }
        try { await Engineering.OpenSampleAsync(sample); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Engineering.CloseSample();
            Activity.Notify(ToastKind.Error, Localization.LocalizedText.Key("Sample.Invalid", error.Message), "sample");
            Activity.AppendLocalized("Sample.Invalid", error.Message);
        }
    }

    /// <summary>Leaves the sample; the project page returns to its disconnected state.</summary>
    public void CloseSample() => Engineering.CloseSample();
    public IEnumerable<McpProjectClient.Receipt> Receipts => (_client as McpProjectClient)?.Receipts ?? [];
    private McpProjectClient.Receipt? _selectedReceipt;
    public McpProjectClient.Receipt? SelectedReceipt
    {
        get => _selectedReceipt;
        set { if (Set(ref _selectedReceipt, value)) Raise(nameof(LastEnvelope)); }
    }
    public string LastEnvelope => SelectedReceipt?.Json ?? (_client as McpProjectClient)?.LastEnvelope ?? "";
    private void OnMcpResult(object? sender, EventArgs args)
    { SelectedReceipt = (_client as McpProjectClient)?.Receipts.LastOrDefault(); Raise(nameof(LastEnvelope)); }
    public SessionViewModel Session { get; }
    public EngineeringViewModel Engineering { get; }
    public VersionControlViewModel VersionControl { get; }
    public LibrariesViewModel Libraries { get; }
    public WorkbenchActivity Activity { get; }
    internal Services.Stubs.IAtlasService AtlasService { get; }

    // Shared with the window chrome and the configuration page.
    public IEnumerable<TiaMcp.Versioning.TiaVersionDescriptor> Releases => Session.Releases;
    public TiaOpenness.Core.Environment.InstalledReleases Installed => Session.Installed;
    public string SelectedReleaseKey { get => Session.SelectedReleaseKey; set => Session.SelectedReleaseKey = value; }
    public bool ServiceOwnsRelease { get => Session.ServiceOwnsRelease; set => Session.ServiceOwnsRelease = value; }
    public bool CanSelectRelease => Session.CanSelectRelease;
    public bool Busy => Activity.Busy;
    public bool ShowVersionControlReleaseNote => !OfflineDemo && !OpennessApi.VersionControl.Includes(SelectedReleaseKey);
    public bool VersionControlPageVisible => !OfflineDemo && OpennessApi.VersionControl.Includes(SelectedReleaseKey);

    public bool IsEngineeringPage => !_isConfigurationPage;
    public bool IsConfigurationPage
    {
        get => _isConfigurationPage;
        internal set
        {
            _isConfigurationPage = value;
            // Re-selecting the current page also restores the menu's radio check after its click toggle.
            Raise(nameof(IsEngineeringPage));
            Raise(nameof(IsConfigurationPage));
        }
    }

    /// <summary>Shown at the foot of the sidebar, from the assembly the app was built as.</summary>
    public static string AppVersion { get; } =
        "v" + (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0");

    // The views are one choice, so they are one field with a bindable face each; independent
    // bools would let all of them be false and show nothing at all.
    private MainView View
    {
        get => _view;
        set
        {
            if (_view == value) return;
            _view = value;
            if (value == MainView.VersionControl) _ = VersionControl.EnsureStatusAsync();
            Raise(nameof(IsBlocksTab));
            Raise(nameof(IsVcTab));
            Raise(nameof(IsLogTab));
        }
    }

    public bool IsBlocksTab
    {
        get => _view == MainView.Blocks;
        set { if (value) View = MainView.Blocks; }
    }

    public bool IsVcTab
    {
        get => _view == MainView.VersionControl;
        set { if (value) View = MainView.VersionControl; }
    }

    public bool IsLogTab
    {
        get => _view == MainView.Log;
        set { if (value) View = MainView.Log; }
    }

    /// <summary>A page outside the project views is shown, so none of them counts as visible.</summary>
    internal void ShowOtherPage() => View = MainView.Other;

    internal Task RefreshDeviceTreeAsync() => Busy || !Session.IsConnected || Session.ProjectName.Length == 0
        ? Task.CompletedTask : Activity.Guarded("Project.ReloadTree", () => Engineering.LoadDevicesAsync(Session.ProjectName));

    /// <param name="binding">The session's binding of the project; null without a shared MCP binding.</param>
    private async Task LoadProjectAsync(string projectName, SessionViewModel.ProjectBinding? binding)
    {
        // Another project drops the previous one's pages first, so a failed device read cannot leave them on screen.
        // A new epoch of the same session, process and file keeps them and only re-reads version control. The host's
        // binding that follows a provisional one of the same process is that same open, whatever spelling the UI used,
        // so it takes over without a second clear.
        bool confirmsProvisional = _projectBinding is { Provisional: true } && binding is { Provisional: false }
            && binding.Process == _projectBinding.Process;
        if (binding?.Project != _projectBinding?.Project && !confirmsProvisional)
        {
            Engineering.ClearPresentation();
            VersionControl.ClearPresentation();
            _versionControlBinding = null;
        }
        _projectBinding = binding;
        try { await Engineering.LoadDevicesAsync(projectName); }
        finally { await LoadVersionControlAsync(); }
    }

    private SessionViewModel.ProjectBinding? _projectBinding;
    private bool _versionControlVisible;
    private SessionViewModel.ProjectBinding? _versionControlBinding;

    /// <summary>
    /// Reads version-control support and workspaces once per binding, so the page needs no Refresh. The status
    /// compare reads every mapped object, so it waits until the page is shown. The UI open and the shared-state notice
    /// that follows it name the same binding and read it only once; a newer epoch reads it once more.
    /// </summary>
    private async Task LoadVersionControlAsync()
    {
        // A provisional binding may still have the previous project's file in the session, so its read would target that.
        if (_projectBinding is null or { Provisional: true } || _projectBinding == _versionControlBinding || !VersionControlPageVisible
            || !VersionControl.CanRead) return;
        bool sameProject = _versionControlBinding?.Project == _projectBinding.Project;
        _versionControlBinding = _projectBinding;
        await VersionControl.LoadForProjectAsync(sameProject);
        if (IsVcTab) await VersionControl.EnsureStatusAsync();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A connection ends the sample before the session's project loads; a disconnected sample keeps its pages.
        if (e.PropertyName == nameof(SessionViewModel.IsConnected) && Session.IsConnected) Engineering.CloseSample();
        if (e.PropertyName is nameof(SessionViewModel.IsConnected) or nameof(SessionViewModel.ShowConnectionForm))
        { Raise(nameof(ShowConnectionForm)); Raise(nameof(CanReadProject)); }
        if (!SampleMode && (e.PropertyName == nameof(SessionViewModel.IsConnected) && !Session.IsConnected
            || e.PropertyName == nameof(SessionViewModel.ProjectName) && Session.ProjectName.Length == 0))
        {
            if (Session.LostConnection) Engineering.CaptureSnapshot(Session.OpenProjectFile);
            Engineering.ClearPresentation();
            VersionControl.ClearPresentation();
            _projectBinding = _versionControlBinding = null;
        }
        if (e.PropertyName == nameof(SessionViewModel.OpenProjectFile) && Session.OpenProjectFile != Engineering.Snapshot?.File
            || e.PropertyName == nameof(SessionViewModel.IsConnected) && Session.IsConnected) Engineering.ClearSnapshot();
        if (e.PropertyName == nameof(Installed)) Raise(nameof(Installed));
        if (e.PropertyName is nameof(SelectedReleaseKey) or nameof(ServiceOwnsRelease) or nameof(CanSelectRelease))
        {
            Raise(e.PropertyName);
            Raise(nameof(VersionControlPageVisible));
            Raise(nameof(ShowVersionControlReleaseNote));
            VersionControl.RefreshCommands();
            // Only a release that gains version control loads it; every shared-state apply raises these names.
            bool visible = VersionControlPageVisible;
            if (visible && !_versionControlVisible) _ = LoadVersionControlAsync();
            _versionControlVisible = visible;
        }
    }

    private void OnEngineeringChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EngineeringViewModel.IsSample)) return;
        Raise(nameof(SampleMode)); Raise(nameof(ShowConnectionForm)); Raise(nameof(CanReadProject));
    }

    private void OnActivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkbenchActivity.Busy)) { Raise(nameof(Busy)); VersionControl.RefreshCommands(); }
    }

    private void OnClientLog(object? sender, ProjectLogEventArgs e) => Activity.Append("MCP: " + e.Line);
    private void OnBridgeProgress(object? sender, ProgressEventArgs e) => Activity.OnProgress(e.Progress);

    /// <summary>Applies the initial view, then lets the session handle mock/project startup.</summary>
    public async Task ApplyStartupAsync(string[] args)
    {
        if (OfflineDemo) { Activity.AppendLocalized("Session.OfflineDemo"); return; }
        if (SampleRequested(args)) { await OpenSampleAsync(); return; }
        var tab = Array.FindIndex(args, a => string.Equals(a, "--tab", StringComparison.OrdinalIgnoreCase));
        if (tab >= 0 && tab + 1 < args.Length)
        {
            View = args[tab + 1].ToLowerInvariant() switch
            {
                "vc" or "version-control" => MainView.VersionControl,
                "log" => MainView.Log,
                _ => MainView.Blocks,
            };
        }
        await Session.ApplyStartupAsync(args);
    }

    private void PrepareDispose()
    {
        Session.PropertyChanged -= OnSessionChanged;
        Engineering.PropertyChanged -= OnEngineeringChanged;
        Activity.PropertyChanged -= OnActivityChanged;
        _client.Log -= OnClientLog;
        _client.Progress -= OnBridgeProgress;
        Engineering.ComponentLibraryChanged -= Libraries.OnLibrarySaved;
        Libraries.Dispose();
        Session.Dispose();
        Engineering.Dispose();
        VersionControl.Dispose();
        Activity.Dispose();
        if (_client is McpProjectClient project) project.ResultChanged -= OnMcpResult;
        Panel?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        PrepareDispose();
        // Retain the UI context: client disposal must follow MCP detach on the owning thread.
        if (_mcp != null) await _mcp.DisposeAsync();
        _client.Dispose();
    }

    public void Dispose()
    {
        PrepareDispose();
        // Synchronous compatibility for non-UI callers. The window uses DisposeAsync.
        // McpSessionClient detaches with ConfigureAwait(false), so this cannot capture its caller's context.
        _mcp?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _client.Dispose();
    }
}
