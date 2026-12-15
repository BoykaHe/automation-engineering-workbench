using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TiaOpenness.Gui.ControlChannel;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol;

namespace TiaOpenness.Gui;

public partial class MainWindow
{
    internal WorkbenchControlSurface ControlSurface { get; private set; } = null!;
    internal ControlInputGuard ControlGuard { get; set; } = new();
    private WorkbenchControlServer? _controlServer;
    private readonly PrefillRegistry _prefills = new();
    private readonly Dictionary<WorkbenchPrefillForm, Action> _prefillRestore = [];
    private readonly HashSet<BlockRow> _controlRows = [];
    private int _controlQueued;
    private volatile bool _controlClosing;
    private string? _controlProjectPath;
    internal Func<DateTimeOffset> ControlNow { get; set; } = () => DateTimeOffset.UtcNow;
    private INotifyPropertyChanged? _controlFeatures, _controlJournal;
    private string? _controlDetailRequestId;
    private Controls.ModalPane? _controlCallDrawer;
    private bool _controlOpenedOptions, _prefillCardDismissed, _applyingControl;
    private static readonly DependencyPropertyDescriptor OptionsVisibility =
        DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Grid));
    private readonly DispatcherTimer _inputIdleTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    static MainWindow()
    {
        // An owned dialog can open without activating the owner, and pipe readers use a frozen snapshot.
        EventManager.RegisterClassHandler(typeof(Window), SizeChangedEvent, new SizeChangedEventHandler(OnControlDialogSized));
    }

    private static void OnControlDialogSized(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Window { Owner: MainWindow owner } dialog || e.PreviousSize != default) return;
        owner.UpdateToastPresentation();
        owner.QueueControlSnapshot();
        dialog.IsVisibleChanged -= owner.OnControlWindowChanged;
        dialog.IsVisibleChanged += owner.OnControlWindowChanged;
        dialog.Closed -= owner.OnControlDialogClosed;
        dialog.Closed += owner.OnControlDialogClosed;
    }

    private void OnControlDialogClosed(object? sender, EventArgs e)
    {
        var dialog = (Window)sender!;
        dialog.IsVisibleChanged -= OnControlWindowChanged;
        dialog.Closed -= OnControlDialogClosed;
        UpdateToastPresentation();
        QueueControlSnapshot();
    }

    private void InitializeControl()
    {
        _controlProjectPath = HasProject ? _model.Session.BoundProjectFile : null;
        ControlSurface = new WorkbenchControlSurface(ApplyControl, CaptureControlSnapshot());
        foreach (var source in new INotifyPropertyChanged[] { _model, _model.Session, _model.Engineering, _model.Activity })
            source.PropertyChanged += OnControlChanged;
        HookControlFeatures();
        _model.Engineering.Blocks.CollectionChanged += OnControlBlocksChanged;
        BlocksContent.ControlSelectionChanged += OnControlSelectionChanged;
        ObserveControlRows();
        SettingsContent.ControlEnabledChanged += OnControlEnabledChanged;
        AddHandler(Controls.PrefillMarker.ConfirmRequestedEvent, new RoutedEventHandler(OnFieldPrefillRequested));
        AddHandler(Controls.PrefillMarker.ClearRequestedEvent, new RoutedEventHandler(OnFieldPrefillRequested));
        PreviewMouseDown += OnControlMouseButton;
        PreviewMouseUp += OnControlMouseButton;
        PreviewMouseMove += OnControlMouseMove;
        PreviewMouseWheel += OnControlMouseWheel;
        PreviewKeyDown += OnControlKeyDown;
        _inputIdleTimer.Tick += OnInputIdleTick;
        IsEnabledChanged += OnControlWindowChanged;
        ApprovalsContent.ConfirmationSheet.IsVisibleChanged += OnControlWindowChanged;
        foreach (var panel in ControlOptionsPanels())
            OptionsVisibility.AddValueChanged(panel, OnControlOptionsChanged);
        Loc.Current.LanguageChanged += OnControlLanguageChanged;
        if (!_loadExistingConfiguration || _model.OfflineDemo) return;
        try
        {
            string root = BundleLayout.RequireWorkbenchRoot(AppContext.BaseDirectory);
            _controlServer = new WorkbenchControlServer(ControlSurface, Dispatcher,
                release => BundleLayout.WorkbenchHostPath(root, release, AppContext.BaseDirectory));
            _controlServer.ListenerFailed += OnControlListenerFailed;
            _controlServer.Start();
            SetControlChannelAvailable(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _controlServer?.Dispose();
            System.Diagnostics.Trace.TraceWarning("Workbench control unavailable: {0}", ex.GetType().Name);
            SetControlChannelAvailable(false);
        }
    }
    private void OnControlListenerFailed() => Dispatcher.BeginInvoke(() =>
    {
        if (!_controlClosing) SetControlChannelAvailable(false);
    });
    internal void SetControlChannelAvailable(bool available)
    {
        if (available) _toasts.Remove("ai-channel");
        else ShowToast(ToastKind.Warning, LocalizedText.Key("Control.ChannelImpact"), "ai-channel",
            title: LocalizedText.Key("Control.Unavailable"), sticky: true);
    }
    private void HookControlFeatures()
    {
        if (_controlFeatures != null) _controlFeatures.PropertyChanged -= OnControlChanged;
        if (_controlJournal != null) _controlJournal.PropertyChanged -= OnControlChanged;
        _controlFeatures = Features; _controlJournal = Features.Journal;
        _controlFeatures.PropertyChanged += OnControlChanged;
        _controlJournal.PropertyChanged += OnControlChanged;
    }
    private void OnControlChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == _model.Session && (e.PropertyName == nameof(SessionViewModel.ProjectName)
            || _model.HasMcpPanel && e.PropertyName == nameof(SessionViewModel.ProjectPath)))
        {
            string? boundProject = HasProject ? _model.Session.BoundProjectFile : null;
            if (!string.Equals(_controlProjectPath, boundProject, StringComparison.OrdinalIgnoreCase))
            {
                _controlProjectPath = boundProject;
                ConfirmControlPrefill();
            }
        }
        if (sender == _controlFeatures && e.PropertyName == nameof(CollaborationViewModel.SelectedCall)) _ = UpdateControlDetail();
        QueueControlSnapshot();
    }
    // ReadControlDetailAsync logs its own failure, so callers may discard the returned task.
    private System.Threading.Tasks.Task UpdateControlDetail()
    {
        string? id = _controlDetailRequestId = Features.CollaborationPage.SelectedCall?.Record.RequestId;
        CallDetailContent.SetControlActivity("");
        if (id == null) return System.Threading.Tasks.Task.CompletedTask;
        return ReadControlDetailAsync(id, () => WorkbenchControlLog.ReadActivity(id));
    }
    internal async System.Threading.Tasks.Task ReadControlDetailAsync(string id,
        Func<WorkbenchControlLog.Activity?> read)
    {
        try
        {
            var activity = await System.Threading.Tasks.Task.Run(read);
            if (!_controlClosing && _controlDetailRequestId == id && activity != null)
                CallDetailContent.SetControlActivity(Loc.Current.T("Control.Record", activity.Operation, activity.Status));
        }
        catch (Exception error)
        {
            _model.Activity.AppendLocalized("Log.Error", error.Message);
        }
    }
    private void OnControlBlocksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var row in _controlRows) row.PropertyChanged -= OnControlChanged;
            _controlRows.Clear(); ObserveControlRows();
        }
        else
        {
            if (e.OldItems != null)
                foreach (BlockRow row in e.OldItems)
                    if (_controlRows.Remove(row)) row.PropertyChanged -= OnControlChanged;
            if (e.NewItems != null)
                foreach (BlockRow row in e.NewItems)
                    if (_controlRows.Add(row)) row.PropertyChanged += OnControlChanged;
        }
        QueueControlSnapshot();
    }
    private void OnControlSelectionChanged(object? sender, EventArgs e) => QueueControlSnapshot();
    private void ObserveControlRows()
    {
        foreach (var row in _model.Engineering.Blocks)
            if (_controlRows.Add(row)) row.PropertyChanged += OnControlChanged;
    }
    private void QueueControlSnapshot()
    {
        if (ControlSurface == null || _controlClosing || Interlocked.Exchange(ref _controlQueued, 1) != 0) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Interlocked.Exchange(ref _controlQueued, 0);
            if (!_controlClosing) ControlSurface.Publish(CaptureControlSnapshot());
        }));
    }
    private WorkbenchPage? ControlPage => WorkbenchPages.ToProtocol(_page);
    private static string ShellPage(WorkbenchPage page) => WorkbenchPages.FromProtocol(page);
    private static WorkbenchBlock ControlBlock(BlockRow row)
        => new() { Path = row.Path, Name = row.Name, Kind = row.Kind, Number = row.Info.Number ?? 0 };
    private WorkbenchDevice? ControlDevice => _model.Engineering.SelectedDevice is { } device
        ? new() { Id = device.Id ?? "", DisplayName = device.DisplayName ?? device.Name ?? "" } : null;
    private Grid[] ControlOptionsPanels() =>
        [OperationsContent.Options.OptionsOverlay, BlocksContent.Options.OptionsOverlay, VersionControlContent.Options.OptionsOverlay];

    private void OnControlOptionsChanged(object? sender, EventArgs e)
    {
        if (sender is Grid { Visibility: not Visibility.Visible }) RestoreDismissedPrefill();
        // Prefill owns one opening of the operations panel. A later human opening gets the normal modal guard.
        if (sender == OperationsContent.Options.OptionsOverlay) _controlOpenedOptions = false;
        QueueControlSnapshot();
    }
    private (string Condition, string Reason)? ControlBlocker()
    {
        if (!App.Settings.WorkbenchControlEnabled) return ("workbench-control-disabled", "control-disabled");
        if (!IsEnabled || OwnedWindows.OfType<Window>().Any(window => window.IsVisible)) return ("workbench-modal-open", "dialog");
        if (OverlayHost.Visibility == Visibility.Visible) return ("workbench-modal-open", "command-palette");
        if (ApprovalsContent.ConfirmationSheet.IsVisible) return ("workbench-modal-open", "confirmation-sheet");
        if (SettingsOpen) return ("workbench-modal-open", "settings");
        if (_page == "Approvals") return ("workbench-modal-open", "approvals");
        if (_drawer != null && (_controlCallDrawer == null || _drawerFocus != _controlCallDrawer))
            return ("workbench-modal-open", "call-drawer");
        if ((OperationsContent.OptionsOpen && !_controlOpenedOptions) || BlocksContent.OptionsOpen || VersionControlContent.OptionsOpen)
            return ("workbench-modal-open", "options");
        if (ControlGuard.HumanActive) return ("workbench-user-active", "user-active");
        if (_model.Busy) return ("workbench-busy", "busy");
        return null;
    }

    private WorkbenchSnapshot CaptureControlSnapshot()
    {
        var info = ControlResponse.Info; info.ControlEnabled = App.Settings.WorkbenchControlEnabled;
        info.BlockedBy = ControlBlocker()?.Reason;
        // The read-only sample is not a project an agent may act on: publish no device or block from it.
        bool sample = _model.SampleMode;
        var device = sample ? null : ControlDevice;
        return new WorkbenchSnapshot(new()
        {
            Workbench = info, Page = ControlPage, Release = _model.SelectedReleaseKey, Device = device,
            Session = new() { Source = _model.HasMcpPanel ? WorkbenchSessionSource.SharedMcpSession : WorkbenchSessionSource.WorkbenchBridge,
                SessionKey = _model.Panel?.SessionKey, Connected = _model.Session.IsConnected,
                Project = HasProject ? new() { Name = _model.Session.ProjectName, Path = _controlProjectPath ?? _model.Session.ProjectPath } : null },
            Busy = _model.Busy, Prefill = _prefills.Latest,
        }, new()
        {
            Page = ControlPage, Device = device,
            FocusedBlock = !sample && BlocksContent.ControlFocusedBlock is { } row ? ControlBlock(row) : null,
            CheckedBlocks = sample ? [] : _model.Engineering.Blocks.Where(row => row.Selected).Select(ControlBlock).ToArray(),
            SelectedCall = Features.CollaborationPage.SelectedCall is { } call ? new() { RequestId = call.Record.RequestId,
                Tool = call.Record.Tool, Result = call.Record.Result.ToString().ToLowerInvariant() } : null,
        });
    }
    private void UpdateControlPrefill()
    {
        _prefillCardDismissed = false;
        if (_prefills.Latest == null) _toasts.Remove("ai-prefill");
        else ShowPendingPrefill();
        UpdateControlMarkers();
    }
    private void RestoreDismissedPrefill()
    {
        if (_applyingControl || !_prefillCardDismissed || _prefills.Latest == null) return;
        _prefillCardDismissed = false;
        ShowPendingPrefill();
    }

    private void ShowPendingPrefill()
    {
        var forms = PrefillRegistry.Targets.Where(target => _prefills.Contains(target.Form))
            .Select(target => target.Description).ToArray();
        ShowToast(ToastKind.Info, LocalizedText.Lines(forms), "ai-prefill", ConfirmControlPrefill,
            LocalizedText.Key("Control.PrefillTitle"), "Control.Confirm", sticky: true, secondAction: OnClearControlPrefill,
            secondActionKey: LocalizedText.Key("Control.Clear"), onDismiss: () => _prefillCardDismissed = true);
    }

    private void UpdateControlMarkers()
    {
        BlocksContent.SetControlPrefillMarker(_prefills.Contains(WorkbenchPrefillForm.BlockFilter), _prefills.Contains(WorkbenchPrefillForm.BlockSelection));
        OperationsContent.SetControlPrefillMarker(_prefills.Contains(WorkbenchPrefillForm.InspectionRules));
        OperationsContent.SetMcpPrefillMarkers(_prefills.Contains(WorkbenchPrefillForm.ConnectProject),
            _prefills.Contains(WorkbenchPrefillForm.ExportBlocks), _prefills.Contains(WorkbenchPrefillForm.ImportBlocks));
    }
    private Action CaptureControlSelection()
    {
        var selected = _model.Engineering.Blocks.ToDictionary(row => row, row => row.Selected);
        return () => { foreach (var row in _model.Engineering.Blocks) row.Selected = selected.TryGetValue(row, out bool value) && value; };
    }
    private void OnClearControlPrefill()
    {
        foreach (var restore in _prefillRestore.Values) restore();
        ConfirmControlPrefill();
    }
    private void OnFieldPrefillRequested(object sender, RoutedEventArgs e)
    {
        if (ControlGuard.ClickGuardActive) { e.Handled = true; return; }
        if (e.OriginalSource is not Controls.PrefillMarker { Tag: string formName } || !Enum.TryParse<WorkbenchPrefillForm>(formName, out var form)) return;
        if (!_prefillRestore.Remove(form, out var restore)) return;
        if (e.RoutedEvent == Controls.PrefillMarker.ClearRequestedEvent) restore();
        _prefills.ClearByHuman(form); UpdateControlPrefill(); QueueControlSnapshot();
    }
    private void ConfirmControlPrefill() { _prefillRestore.Clear(); _prefills.ClearByHuman(); UpdateControlPrefill(); QueueControlSnapshot(); }
    private void OnControlEnabledChanged(object? sender, EventArgs e) => QueueControlSnapshot();
    private void OnControlWindowChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateToastPresentation();
        QueueControlSnapshot();
    }
    private void TrackControlInput()
    {
        if (_inputIdleTimer.IsEnabled || !ControlGuard.HumanActive) return;
        QueueControlSnapshot();
        _inputIdleTimer.Start();
    }
    private void OnInputIdleTick(object? sender, EventArgs e)
    {
        if (ControlGuard.HumanActive) return;
        _inputIdleTimer.Stop();
        QueueControlSnapshot();
    }
    private void RecordHumanInput()
    {
        ControlGuard.HumanInput();
        TrackControlInput();
    }
    private void OnControlMouseButton(object sender, MouseButtonEventArgs e)
    {
        if (ControlGuard.ShouldBlock(e.OriginalSource as DependencyObject)) e.Handled = true;
        RecordHumanInput();
    }
    private void OnControlMouseMove(object sender, MouseEventArgs e)
    {
        ControlGuard.MouseMove();
        TrackControlInput();
    }
    private void OnControlMouseWheel(object sender, MouseWheelEventArgs e) => RecordHumanInput();
    private void OnControlKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && (ControlGuard.ShouldBlock(e.OriginalSource as DependencyObject) || ControlGuard.ClickGuardActive)) e.Handled =
            true;
        if (ControlGuard.ClickGuardActive && (e.Key == Key.System || e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Alt))) e.Handled = true;
        if (ControlGuard.ClickGuardActive && e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Control) && e.Key is Key.S or Key.B) e.Handled = true;
        RecordHumanInput();
    }
    private sealed record ControlActivityAge(Func<DateTimeOffset> Now, DateTimeOffset Started)
    {
        public override string ToString() => Math.Max(0, (int)(Now() - Started).TotalSeconds).ToString(System.Globalization.CultureInfo.CurrentCulture);
    }
    private void OnControlLanguageChanged(object? sender, EventArgs e) { UpdateControlMarkers(); _ = UpdateControlDetail(); }
    private static string ControlTool(WorkbenchControlOperation operation) => operation switch
    {
        WorkbenchControlOperation.DisplayPage => "ShowWorkbenchPage", WorkbenchControlOperation.DisplayBlock => "ShowWorkbenchBlock",
        WorkbenchControlOperation.DisplayCall => "ShowWorkbenchCall", WorkbenchControlOperation.DisplayLadder => "ShowWorkbenchLadder",
        WorkbenchControlOperation.DisplayAtlas => "ShowWorkbenchAtlas", _ => "PrefillWorkbenchForm",
    };
    private void DisposeControl()
    {
        _controlClosing = true;
        if (_controlServer != null)
        {
            _controlServer.ListenerFailed -= OnControlListenerFailed;
            _controlServer.Dispose();
        }
        _inputIdleTimer.Stop();
        _inputIdleTimer.Tick -= OnInputIdleTick;
        IsEnabledChanged -= OnControlWindowChanged;
        ApprovalsContent.ConfirmationSheet.IsVisibleChanged -= OnControlWindowChanged;
        foreach (var panel in ControlOptionsPanels())
            OptionsVisibility.RemoveValueChanged(panel, OnControlOptionsChanged);
        CloseSessionPopover(false);
        if (_paletteFocus != null) CloseCommandPalette();
        Loc.Current.LanguageChanged -= OnControlLanguageChanged;
        foreach (var source in new INotifyPropertyChanged[] { _model, _model.Session, _model.Engineering, _model.Activity })
            source.PropertyChanged -= OnControlChanged;
        if (_controlFeatures != null) _controlFeatures.PropertyChanged -= OnControlChanged;
        if (_controlJournal != null) _controlJournal.PropertyChanged -= OnControlChanged;
        foreach (var row in _controlRows) row.PropertyChanged -= OnControlChanged;
        _controlRows.Clear();
        _model.Engineering.Blocks.CollectionChanged -= OnControlBlocksChanged;
        BlocksContent.ControlSelectionChanged -= OnControlSelectionChanged;
        SettingsContent.ControlEnabledChanged -= OnControlEnabledChanged;
        RemoveHandler(Controls.PrefillMarker.ConfirmRequestedEvent, new RoutedEventHandler(OnFieldPrefillRequested));
        RemoveHandler(Controls.PrefillMarker.ClearRequestedEvent, new RoutedEventHandler(OnFieldPrefillRequested));
        PreviewMouseDown -= OnControlMouseButton; PreviewMouseUp -= OnControlMouseButton;
        PreviewMouseMove -= OnControlMouseMove; PreviewMouseWheel -= OnControlMouseWheel; PreviewKeyDown -= OnControlKeyDown;
    }
}
