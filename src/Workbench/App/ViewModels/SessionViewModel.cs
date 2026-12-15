using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Contracts.Models.Errors;

namespace TiaOpenness.Gui.ViewModels;

public sealed class ProjectProcessRow(ProjectProcessObservation observation) : ObservableObject
{
    private PortalProcessInfo Process => observation.Process;
    private TiaMcp.Versioning.TiaVersionDescriptor Version => TiaMcp.Versioning.TiaVersionCatalog.FromApiVersion(Process.Release);
    public int ProcessId => Process.ProcessId;
    public string Release => Version.Label(Loc.Current.IsChinese);
    public string ProjectPath => string.IsNullOrWhiteSpace(Process.ProjectPath) ? Loc.Current["ProcessPicker.NoProject"] : Process.ProjectPath;
    public string Details => $"PID {ProcessId} · {Version.OwnerApartment} · {UiMode} · {LeaseLabel}";
    private string UiMode => Process.UiMode switch
    {
        "WithUserInterface" => Loc.Current["Project.WithUi"],
        "WithoutUserInterface" => Loc.Current["Project.HeadlessProcess"],
        _ => Loc.Current["ProcessPicker.UnknownMode"],
    };
    private string LeaseLabel => observation.Lease switch
    {
        ProjectLeaseState.Available => Loc.Current["Project.LeaseAvailable"],
        ProjectLeaseState.Held => Loc.Current["Project.LeaseHeld"],
        _ => Loc.Current["Project.LeaseUnknown"],
    };
    public string AccessibleName => Release + " · " + ProjectPath + " · " + Details;
    internal void RefreshLanguage() { Raise(nameof(ProjectPath)); Raise(nameof(Details)); Raise(nameof(AccessibleName)); }
}

/// <summary>How a first connection from the setup guide ended.</summary>
internal enum FirstAttachOutcome { Connected, SessionJoined, Busy, NoSession, NoProcess, Cancelled, AccessDenied, ProcessInUse, Failed }

/// <param name="Detail">A localized reason for <see cref="FirstAttachOutcome.Failed"/>; otherwise empty.</param>
/// <param name="Released">True: nothing holds the TIA process, so an AI client can connect. False: it is still held. Null: unconfirmed.</param>
internal sealed record FirstAttachResult(FirstAttachOutcome Outcome, string Detail = "", bool? Released = true);

/// <summary>Owns the selected release and the shared session's project presentation.</summary>
public sealed class SessionViewModel : ObservableObject, IDisposable
{
    private readonly IProjectClient _client;
    private readonly IDialogService _dialogs;
    private readonly WorkbenchActivity _activity;
    private readonly Func<string, ProjectBinding?, Task> _loadProject;
    private bool _sessionStarted;
    private string _selectedReleaseKey;
    private bool _serviceOwnsRelease;
    private string _projectPath = string.Empty;
    private string _projectName = string.Empty;
    private string _openProjectFile = string.Empty;
    private string? _opennessVersion;
    private bool _useDemo;
    private bool _headless;
    private bool _isConnected;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _disposed;

    public SessionViewModel(IProjectClient client, IDialogService dialogs, WorkbenchActivity activity,
        Func<string, ProjectBinding?, Task> loadProject)
    {
        _client = client;
        _selectedReleaseKey = (client as McpProjectClient)?.Session.State?["releaseKey"]?.ToString() ?? TiaOpenness.Core.Environment.WorkbenchReleaseSelection
            .DefaultKey();
        _dialogs = dialogs;
        _activity = activity;
        _loadProject = loadProject;
        Connect = new AsyncCommand(ConnectAsync, () => !_activity.Busy);
        PickProcess = new AsyncCommand(PickProcessAsync, () => !_activity.Busy && _client is McpProjectClient { IsRunning: true });
        Disconnect = new AsyncCommand(DisconnectAsync, () => IsConnected && !_activity.Busy);
        OpenProject = client is McpProjectClient
            ? new McpPanelCommand(OpenProjectAsync, () => !_activity.Busy && ProjectPath.Length > 0)
            : new AsyncCommand(OpenProjectAsync, () => !_activity.Busy && ProjectPath.Length > 0);
        _client.Exited += OnSessionExited;
        _activity.PropertyChanged += OnActivityChanged;
        Loc.Current.LanguageChanged += OnLanguageChanged;
    }

    public IEnumerable<TiaMcp.Versioning.TiaVersionDescriptor> Releases => TiaMcp.Versioning.TiaVersionCatalog.Runnable;

    public bool ServiceOwnsRelease
    {
        get => _serviceOwnsRelease;
        set { if (Set(ref _serviceOwnsRelease, value)) Raise(nameof(CanSelectRelease)); }
    }

    public bool CanSelectRelease => (_client is McpProjectClient ? !_client.IsRunning : !_sessionStarted) && !_activity.Busy && !ServiceOwnsRelease;

    public string ProjectFilePlaceholder => Loc.Current.T("Project.FilePlaceholder",
        TiaMcp.Adapters.Contracts.TiaRelease.Find(SelectedReleaseKey)?.ProjectSuffix ?? SelectedReleaseKey);
    public string SelectedReleaseKey
    {
        get => _selectedReleaseKey;
        set
        {
            // A release that is not on this computer cannot be chosen; the lists show the current one again.
            if (!Installed.CanSelect(value)) { Raise(); return; }
            if (CanSelectRelease && Set(ref _selectedReleaseKey, value)) { ProcessId = 0; ClearProcessList(); Raise(nameof(ProjectFilePlaceholder)); }
        }
    }

    private TiaOpenness.Core.Environment.InstalledReleases _installed = TiaOpenness.Core.Environment.InstalledReleases.Unknown;
    /// <summary>The releases on this computer as the MCP page knows them; unknown until its scan found one.</summary>
    public TiaOpenness.Core.Environment.InstalledReleases Installed { get => _installed; internal set => Set(ref _installed, value); }

    public AsyncCommand Connect { get; }
    public AsyncCommand PickProcess { get; }
    public AsyncCommand Disconnect { get; }
    [PrefillTarget(Executes = "mcp")]
    public AsyncCommand OpenProject { get; }
    private int _processId;
    public int ProcessId
    {
        get => (_client as McpProjectClient)?.ProcessId ?? _processId;
        set { if (_client is McpProjectClient project) project.ProcessId = value; _processId = value; Raise(); }
    }
    private bool _scannedProcesses;
    private IReadOnlyList<PortalProcessInfo> _processes = [];
    public IReadOnlyList<ProjectProcessRow> Processes { get; private set; } = [];
    public string ProcessListHint => _scannedProcesses ? Loc.Current["Project.NoInstances"]
        : _client is McpProjectClient && !_client.IsRunning ? Loc.Current["Project.ScanSession"] : Loc.Current["Project.ScanFirst"];
    public bool HasProcesses => Processes.Count > 0;
    public bool CanOpenConnection => !_activity.Busy;
    public bool ProcessScanAvailable => !_activity.Busy && (_client is not McpProjectClient || _client.IsRunning);
    public bool ShowConnectionForm => !LostConnection && (!IsConnected || ProjectName.Length == 0);
    public bool LostConnection => !IsConnected && OpenProjectFile.Length > 0;
    public string ConnectionLabel => IsConnected ? Loc.Current["Project.NoOpenFile"] : Loc.Current["Project.Disconnected"];

    internal async Task RefreshProcessesAsync()
    {
        if (!ProcessScanAvailable) return;
        ClearProcessList();
        string release = SelectedReleaseKey;
        await _activity.Guarded("Project.Scan", async () =>
        {
            var processes = await _client.ListProcessesAsync();
            if (release != SelectedReleaseKey || _client is McpProjectClient && !_client.IsRunning) return;
            _scannedProcesses = true; Raise(nameof(ProcessListHint));
            _processes = processes.Select(row => row.Process).ToArray();
            Processes = processes.Select(row => new ProjectProcessRow(row)).ToArray();
            Raise(nameof(Processes)); Raise(nameof(HasProcesses));
        });
    }

    internal async Task ChooseProcessAsync(bool attach, bool showEmpty = false)
    {
        await RefreshProcessesAsync();
        if (!ProcessScanAvailable || !_scannedProcesses || (!HasProcesses && !showEmpty)) return;
        if (_dialogs.PickPortalProcess(_processes) is int pid) await SelectProcessAsync(pid, attach);
    }

    internal async Task SelectProcessAsync(int pid, bool attach)
    {
        if (!ProcessScanAvailable || !_processes.Any(process => process.ProcessId == pid)) return;
        ProcessId = pid;
        if (attach) await _activity.Guarded("Status.Connecting", () => ConnectCoreAsync(true, pid));
    }

    private void ClearProcessList()
    {
        _scannedProcesses = false; Raise(nameof(ProcessListHint));
        _processes = [];
        Processes = [];
        Raise(nameof(Processes)); Raise(nameof(HasProcesses)); Raise(nameof(ProcessScanAvailable));
    }
    private ProjectBinding? _loadedSharedBinding;
    public async Task ApplySharedStateAsync(JsonObject? state)
    {
        if (_client is not McpProjectClient project) return;
        Raise(nameof(ProcessScanAvailable)); Raise(nameof(ProcessListHint));
        PickProcess.RaiseCanExecuteChanged();
        if ((string?)state?["releaseKey"] is { } release && Set(ref _selectedReleaseKey, release, nameof(SelectedReleaseKey)))
            Raise(nameof(ProjectFilePlaceholder));
        Raise(nameof(CanSelectRelease));
        if (state == null || (string?)state["worker"]?["state"] == "disconnected")
        {
            IsConnected = false;
            if (!(state == null && project.LostTransport) && (string?)state?["endReason"] != "worker-restart") OpenProjectFile = "";
            ProjectName = ""; _loadedSharedBinding = null; SetOpennessVersion(null);
            return;
        }
        ProcessId = (int?)state["binding"]?["processId"] ?? 0;
        IsConnected = ProcessId > 0;
        string file = (string?)state["binding"]?["projectFile"] ?? "";
        project.ExpectedProjectFile = file;
        SetOpennessVersion((string?)state["releaseKey"]);
        OpenProjectFile = file;
        // The guide's connection only makes TIA Portal ask for permission and is released at once: do not load a project for it.
        if (file.Length == 0 || _guideAttaching) { ProjectName = ""; _loadedSharedBinding = null; return; }
        ProjectPath = file; ProjectName = System.IO.Path.GetFileNameWithoutExtension(file);
        var binding = BindingKey(state["binding"]?["processId"]?.ToString(), state["binding"]?["bindingEpoch"]?.ToString(), file)!;
        if (_loadedSharedBinding == binding) return;
        _loadedSharedBinding = binding;
        try { await _loadProject(ProjectName, binding); }
        catch (Exception error)
        {
            _activity.AppendLocalized("Log.Error", error.Message);
            _activity.Notify(ToastKind.Error, LocalizedText.Literal(error.Message), "project-load");
        }
    }

    /// <summary>
    /// One binding of the shared project. The project is the session, TIA process and file, so a TIA restart or another
    /// process is a new project; the epoch counts the rebinds of one project. A provisional binding is one the UI named
    /// before the session state did: its pages load, but version control waits for the host's notice.
    /// </summary>
    public sealed record ProjectBinding(string Process, string File, string? Epoch, bool Provisional = false)
    {
        /// <summary>The session, TIA process and file.</summary>
        public string Project => Process + ":" + File;
    }

    /// <summary>Names one binding of the shared project. Null without a shared MCP session.</summary>
    private ProjectBinding? BindingKey(string? processId, string? epoch, string file) => _client is McpProjectClient project
        ? new(project.Session.SessionKey + ":" + processId, McpProjectClient.ProjectFileKey(file), epoch) : null;

    /// <summary>The process and epoch of the session's binding, taken before an open or attach call.</summary>
    private (string? Process, string? Epoch) BindingMark()
    {
        var bound = (_client as McpProjectClient)?.Session.State?["binding"];
        return (bound?["processId"]?.ToString(), bound?["bindingEpoch"]?.ToString());
    }

    /// <summary>
    /// The binding the UI open and attach load with after the reply. If the session state already names this TIA process
    /// with a binding newer than the one before the call, the host's notice has arrived: its file and binding are adopted,
    /// whatever spelling was typed, and the shared-state path sees that binding as loaded. Otherwise the process and file
    /// come from the call; the epoch only when the state names that file, else the binding stays provisional until the
    /// notice arrives.
    /// </summary>
    private ProjectBinding? ReplyBinding((string? Process, string? Epoch) before)
    {
        if (ProjectName.Length == 0) return null;
        var bound = (_client as McpProjectClient)?.Session.State?["binding"];
        string process = ProcessId.ToString();
        string? epoch = bound?["bindingEpoch"]?.ToString();
        string? boundFile = (string?)bound?["projectFile"];
        if (bound?["processId"]?.ToString() == process && !string.IsNullOrEmpty(boundFile) && epoch != null
            && (before.Process != process || before.Epoch != epoch))
        {
            OpenProjectFile = ProjectPath = boundFile;
            ProjectName = System.IO.Path.GetFileNameWithoutExtension(boundFile);
            return _loadedSharedBinding = BindingKey(process, epoch, boundFile);
        }
        bool current = bound?["processId"]?.ToString() == process
            && McpProjectClient.ProjectFileKey(boundFile) == McpProjectClient.ProjectFileKey(OpenProjectFile);
        var binding = BindingKey(process, current ? epoch : null, OpenProjectFile);
        return current || binding is null ? binding : binding with { Provisional = true };
    }

    /// <summary>
    /// The pill beside the product name. Before a session exists there is nothing truthful to
    /// put there, so it shows a dash rather than guessing at an installed version.
    /// </summary>
    public string OpennessBadge => _opennessVersion is null
        ? Loc.Current["Badge.NoVersion"]
        : Loc.Current.T("Badge.Version", _opennessVersion);

    public string ProjectPath
    {
        get => _projectPath;
        set { if (Set(ref _projectPath, value)) OpenProject.RaiseCanExecuteChanged(); }
    }

    public string ProjectName { get => _projectName; private set { if (Set(ref _projectName, value)) Raise(nameof(ShowConnectionForm)); } }
    public string OpenProjectFile
    {
        get => _openProjectFile;
        private set { if (Set(ref _openProjectFile, value)) { Raise(nameof(LostConnection)); Raise(nameof(ShowConnectionForm)); RaiseOlderProject(); } }
    }
    /// <summary>Why an open project in an older file version can only be read; empty for every other project.</summary>
    public string OlderProjectNote
    {
        get
        {
            string release = (string?)(_client as McpProjectClient)?.Session.State?["releaseKey"] ?? SelectedReleaseKey;
            return IsConnected && TiaMcp.Adapters.Contracts.OlderProjectRules.Older(release, OpenProjectFile) is { } older
                ? Loc.Current.T("Project.OlderVersion", older.DisplayName, TiaMcp.Adapters.Contracts.TiaRelease.Get(release).DisplayName) : "";
        }
    }
    public bool HasOlderProject => OlderProjectNote.Length != 0;
    private void RaiseOlderProject() { Raise(nameof(OlderProjectNote)); Raise(nameof(HasOlderProject)); }
    public string BoundProjectFile => (_client as McpProjectClient)?.ExpectedProjectFile ?? ProjectPath;

    public bool IsConnected
    {
        get => _isConnected;
        private set { if (Set(ref _isConnected, value))
            {
                Raise(nameof(ConnectionLabel)); Raise(nameof(LostConnection)); Raise(nameof(ShowConnectionForm)); Disconnect.RaiseCanExecuteChanged();
                RaiseOlderProject();
            } }
    }

    public bool UseDemo
    {
        get => _useDemo;
        set { if (Set(ref _useDemo, value)) Raise(nameof(ModeLabel)); }
    }

    public bool Headless
    {
        get => _headless;
        set { if (Set(ref _headless, value)) Raise(nameof(ModeLabel)); }
    }

    /// <summary>
    /// The right-hand end of the status bar: which of the two session modes is in force, if
    /// either. Mock wins when both are set, because it is the one that decides whether anything
    /// real is touched at all.
    /// </summary>
    public string ModeLabel
    {
        get
        {
            if (UseDemo) return Loc.Current["Status.MockMode"];
            return Headless ? Loc.Current["Status.HeadlessMode"] : string.Empty;
        }
    }

    private async Task ConnectAsync() => await _activity.Guarded("Status.Connecting", async () =>
    {
        await ConnectCoreAsync(adoptOpenProject: true);
    });

    private async Task PickProcessAsync() => await _activity.Guarded("Status.Connecting", async () =>
    {
        var client = (McpProjectClient)_client;
        var key = client.Session.SessionKey;
        var processes = await ScanProcessesAsync();
        int? pid = _dialogs.PickPortalProcess(processes, ScanProcessesAsync);
        if (pid.HasValue && key != null && key == client.Session.SessionKey)
            await ConnectCoreAsync(adoptOpenProject: true, pid);
    });

    private bool _guideAttaching;
    /// <summary>The TIA Portal the guide connects to; it may be waiting with its question.</summary>
    internal int? GuideProcessId { get; private set; }

    /// <summary>
    /// The setup guide's first connection: it makes TIA Portal ask for the Openness permission and then lets go of TIA Portal, whatever
    /// the outcome, because a TIA process has one owner at a time (ADR 0011) and the AI client needs it next. Without a session it
    /// creates the Workbench's own ("Create own session"), lists the processes, lets the user pick one and connects without opening a
    /// project; then it disconnects and ends that session, so the next attempt runs in a new worker and TIA Portal asks again.
    /// The guide acts only in a session it created: while any other session is joined, an AI client's or the user's own, it does nothing.
    /// </summary>
    internal async Task<FirstAttachResult> AttachFirstAsync(McpSessionPanel panel)
    {
        if (panel.Attached || IsConnected) return new(FirstAttachOutcome.SessionJoined);
        if (_activity.Busy || _client is not McpProjectClient client) return new(FirstAttachOutcome.Busy);
        if (!await panel.CreateOwnSessionAsync()) return new(FirstAttachOutcome.NoSession);
        var result = new FirstAttachResult(FirstAttachOutcome.Failed);
        await _activity.Guarded("Status.Connecting", async () =>
        {
            // Set before the call: a call that fails can still have reached TIA Portal.
            int? attempted = null;
            bool connected = false;
            _guideAttaching = true;
            try
            {
                var observed = await _client.ListProcessesAsync();
                if (observed.Count == 0) { result = new(FirstAttachOutcome.NoProcess); return; }
                int? pid = _dialogs.PickPortalProcess(observed.Select(row => row.Process).ToArray(), ScanProcessesAsync);
                if (!pid.HasValue) { result = new(FirstAttachOutcome.Cancelled); return; }
                // Another session already works with this TIA process; a second attach would be refused.
                if (observed.FirstOrDefault(row => row.Process.ProcessId == pid)?.Lease == ProjectLeaseState.Held)
                { result = new(FirstAttachOutcome.ProcessInUse); return; }
                attempted = GuideProcessId = pid;
                await client.ConnectProcessAsync(pid.Value);
                connected = true;
                result = new(FirstAttachOutcome.Connected);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // The guide shows the reason in its step; the activity log keeps the service's own words.
                _activity.AppendLocalized("Log.Error", error.Message);
                string condition = error.Data["McpErrorCondition"] as string ?? "";
                result = condition == "openness-access-denied" ? new(FirstAttachOutcome.AccessDenied)
                    : new(FirstAttachOutcome.Failed, error.Data["McpErrorRefusal"] as string ?? "");
            }
            finally
            {
                result = result with { Released = await ReleaseGuideSession(client, panel, attempted, connected) };
                _guideAttaching = false;
                GuideProcessId = null;
                _activity.SetStatus("Status.NotConnected", kind: null);
            }
        });
        return result;
    }

    internal TimeSpan ReleaseWait { get; set; } = TimeSpan.FromSeconds(5);

    // Disconnects what the guide connected and ends the session it created. The lease file of the TIA process then tells whether it is
    // really free: the replies alone do not, because a call that failed or timed out can have attached.
    private async Task<bool?> ReleaseGuideSession(McpProjectClient client, McpSessionPanel panel, int? attempted, bool connected)
    {
        if (connected)
        {
            try { await client.DisconnectAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException) { _activity.AppendLocalized("Log.Error", error.Message); }
        }
        try { await panel.LeaveAsync(); }
        catch (Exception error) when (error is not OutOfMemoryException) { _activity.AppendLocalized("Log.Error", error.Message); }
        if (attempted is not { } pid) return true;
        // The worker process ends shortly after its host.
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        var lease = client.LeaseOf(pid);
        while (lease == ProjectLeaseState.Held && deadline.Elapsed < ReleaseWait) { await Task.Delay(100); lease = client.LeaseOf(pid); }
        return lease switch { ProjectLeaseState.Available => true, ProjectLeaseState.Held => false, _ => null };
    }

    /// <summary>Disconnects TIA Portal from the guide's last page, with the Project page's own confirmation.</summary>
    internal Task DisconnectFromGuideAsync() => IsConnected && !_activity.Busy ? DisconnectAsync() : Task.CompletedTask;

    private async Task<IReadOnlyList<PortalProcessInfo>> ScanProcessesAsync(CancellationToken token = default)
    {
        var client = (McpProjectClient)_client;
        var data = await client.Read("ListPortalProcessProjects", token: token);
        var rows = (data["processes"] as JsonArray ?? data["items"] as JsonArray ?? []).Select(McpProjectClient.Decode).OfType<JsonObject>().ToArray();
        if (rows.Length == 0) return [];
        var info = await client.Read("GetPortalInfo", new() { ["includeProcesses"] = true, ["includeSessions"] = false, ["includeProducts"] = false }, token);
        var modes = (info["evidence"]?["processes"] as JsonArray ?? []).Select(McpProjectClient.Decode).OfType<JsonObject>()
            .ToDictionary(p => (int)p["id"]!, p => (string?)p["mode"]);
        return rows.Select(p => new PortalProcessInfo
        {
            ProcessId = (int)p["processId"]!, ProjectPath = (string?)p["projectPath"],
            Release = (string?)data["releaseKey"] ?? SelectedReleaseKey,
            UiMode = modes.GetValueOrDefault((int)p["processId"]!),
        }).ToArray();
    }

    private async Task DisconnectAsync() => await _activity.Guarded("Pages.Disconnecting", async () =>
    {
        if (_client is McpProjectClient project)
        {
            var decision = _dialogs.ShowMessage(
                Loc.Current.T("Session.DisconnectWarning", (string?)project.Session.State?["participants"]?["mcpClient"] ?? "MCP"),
                Loc.Current["Pages.Disconnect"], DialogButtons.OKCancel, DialogIcon.Warning,
                new(ConfirmationAction.EndSharedSession));
            if (decision == DialogResult.Detach) { await project.Session.DetachAsync(); _activity.SetStatus("Session.Detached"); return; }
            if (decision != DialogResult.OK) return;
        }
        await _client.DisconnectAsync();
        IsConnected = false;
        OpenProjectFile = string.Empty;
        ProjectName = string.Empty;
        SetOpennessVersion(null);
        _activity.SetStatus("Status.NotConnected");
        _activity.AppendStatus();
    });

    /// <summary>
    /// Opens the session. Shared with <see cref="OpenProjectAsync"/>, which connects on the
    /// operator's behalf rather than making them discover the ordering.
    /// </summary>
    /// <param name="adoptOpenProject">
    /// Take over whatever project a running TIA already had open. Right when the operator asked
    /// only to connect; wrong when they named a project to open, which would be overwritten.
    /// </param>
    private async Task<bool> ConnectCoreAsync(bool adoptOpenProject, int? processId = null)
    {
        EnsureSession();
        var before = BindingMark();
        if (_client is McpProjectClient project) project.ExpectedProjectFile = ProjectPath;
        SessionState state;
        int? selectedPid = processId;
        try { state = await _client.ConnectAsync(!Headless, processId ?? (ProcessId > 0 ? ProcessId : null)); }
        catch (PortalProcessSelectionRequiredException selection) when (!selectedPid.HasValue)
        {
            processId = _client is McpProjectClient ? _dialogs.PickPortalProcess(selection.Processes, ScanProcessesAsync)
                : _dialogs.PickPortalProcess(selection.Processes);
            if (!processId.HasValue) { _activity.SetStatus("Status.NotConnected", ToastKind.Warning); return false; }
            state = await _client.ConnectAsync(!Headless, processId);
        }
        if (processId.HasValue) ProcessId = processId.Value;
        IsConnected = true;
        SetOpennessVersion(state.OpennessVersion);
        _activity.SetStatus("Status.Connected", ToastKind.Success, state.Mode, state.OpennessVersion);

        if (adoptOpenProject && state.OpenProject == null)
        {
            OpenProjectFile = ""; ProjectName = "";
        }
        // Attaching to a running TIA inherits whatever project it already had open.
        if (adoptOpenProject && state.OpenProject is not null)
        {
            OpenProjectFile = ProjectPath = state.OpenProject.Path ?? string.Empty;
            ProjectName = state.OpenProject.Name ?? string.Empty;
            _activity.AppendLocalized("Log.Attached", state.OpenProject.Name);
            await _loadProject(ProjectName, ReplyBinding(before));
        }
        else if (adoptOpenProject && selectedPid.HasValue)
        {
            OpenProjectFile = ProjectName = string.Empty;
            if (_client is McpProjectClient selected) selected.ExpectedProjectFile = string.Empty;
        }
        return true;
    }

    private void SetOpennessVersion(string? version)
    {
        _opennessVersion = string.IsNullOrWhiteSpace(version) ? null : "V" + version;
        Raise(nameof(OpennessBadge));
    }

    private async Task OpenProjectAsync() => await _activity.Guarded("Status.OpeningProject", async () =>
    {
        EnsureSession();

        // Opening implies connecting, the way `tia devices --project ...` does on the command
        // line. Leaving the ordering to the operator only ever produced "Not connected. Call
        // session.connect first." - a rule the app knows and can follow itself.
        if (!IsConnected)
        {
            if (!await ConnectCoreAsync(adoptOpenProject: false)) return;
            _activity.SetStatus("Status.OpeningProject", kind: null);
        }

        var before = BindingMark();
        var project = await _client.OpenProjectAsync(ProjectPath);
        OpenProjectFile = project.Path ?? ProjectPath;
        ProjectName = project.Name ?? string.Empty;
        _activity.AppendLocalized("Log.Opened", project.Name, project.Path);
        _activity.SetStatus("Status.ProjectOpen", ToastKind.Success, project.Name);
        await _loadProject(ProjectName, ReplyBinding(before));
    });

    /// <summary>
    /// Starts or attaches the session on first use rather than at construction, so the window opens even
    /// when the session cannot start and the error lands in the log instead of a startup crash.
    /// </summary>
    public void EnsureSession()
    {
        if (_sessionStarted && _client.IsRunning)
        {
            if (UseDemo != _client.IsDemo) throw new InvalidOperationException(Loc.Current["Session.RestartMode"]);
            return;
        }

        _client.AttachSession(demo: UseDemo, opennessVersion: SelectedReleaseKey);
        _sessionStarted = true;
        Raise(nameof(CanSelectRelease));
        if (_client is McpProjectClient project) _activity.AppendLocalized("Session.Attached", project.Session.SessionKey);
    }

    public void BrowseProject()
    {
        var files = _dialogs.OpenFiles(Loc.Current["Dialog.OpenProject.Title"], Loc.Current["Dialog.OpenProject.Filter"]);
        if (files is not null) ProjectPath = files[0];
    }

    public async Task ApplyStartupAsync(string[] args)
    {
        if (_client is McpProjectClient && args.Any(a => string.Equals(a, "--mock", StringComparison.OrdinalIgnoreCase)))
        { _activity.Append("--mock: select an offline operator fixture session for demonstrations."); return; }
        if (args.Any(a => string.Equals(a, "--mock", StringComparison.OrdinalIgnoreCase))) UseDemo = true;
        var index = Array.FindIndex(args, a => string.Equals(a, "--project", StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && index + 1 < args.Length) ProjectPath = args[index + 1];
        else if (UseDemo) ProjectPath = System.IO.Path
            .Combine(TiaMcp.Core.Protocol.Locations.DataLocations.Current.TempDirectory, "TiaOpennessStudioMock", "Line.ap21");

        if (!UseDemo) return;
        await ConnectAsync();
        if (ProjectPath.Length > 0) await OpenProjectAsync();
    }

    private void OnSessionExited(object? sender, EventArgs e)
    {
        if (!_dispatcher.CheckAccess())
        { _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => OnSessionExited(sender, e))); return; }
        if (_disposed) return;
        if (_client is McpProjectClient && _client.IsRunning) return;
        IsConnected = false;
        ClearProcessList();
        if (_client is McpProjectClient) _activity.AppendLocalized("Session.Detached");
    }

    private void OnActivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkbenchActivity.Busy))
        {
            Raise(nameof(CanSelectRelease));
            Raise(nameof(CanOpenConnection));
            Raise(nameof(ProcessScanAvailable)); Raise(nameof(ConnectionLabel)); Raise(nameof(LostConnection));
            Disconnect.RaiseCanExecuteChanged();
            Connect.RaiseCanExecuteChanged();
            PickProcess.RaiseCanExecuteChanged();
            OpenProject.RaiseCanExecuteChanged();
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Raise(nameof(OpennessBadge));
        RaiseOlderProject();
        Raise(nameof(ProjectFilePlaceholder)); Raise(nameof(ModeLabel)); Raise(nameof(ConnectionLabel)); Raise(nameof(ProcessListHint));
        foreach (var process in Processes) process.RefreshLanguage();
    }

    public void Dispose()
    {
        _disposed = true;
        _client.Exited -= OnSessionExited;
        _activity.PropertyChanged -= OnActivityChanged;
        Loc.Current.LanguageChanged -= OnLanguageChanged;
    }
}
