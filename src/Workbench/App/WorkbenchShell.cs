using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui;

public partial class MainWindow
{
    internal IApprovalService Approvals { get; private set; } = null!;
    private IDiagnosticBundleService _diagnostics = null!;
    private string _page = "Engineering";
    private string _lastAgentPage = "Calls";
    internal string CurrentPage => _page;
    private string? _drawer;
    private long? _verificationStartHead;
    private long? _verifiedHead;
    private bool DetailDocked => DockedInspector.Visibility == Visibility.Visible;
    private RadioButton[] RailItems => WorkbenchPages.All.OrderBy(page => page.RailOrder)
        .Select(page => (RadioButton)FindName(page.RailName)).ToArray();
    partial void OpenCommandPalette();
    partial void ToggleSessionPopover();
    private bool _shellQueued;
    private Controls.ModalPane? _drawerFocus;
    private Controls.ModalPane? _settingsFocus;
    internal bool SettingsOpen => SettingsOverlay.Visibility == Visibility.Visible;
    private bool ConnectionLost => !_model.Session.IsConnected && !string.IsNullOrEmpty(_model.Session.OpenProjectFile);
    private bool _snapshotAlertShown;
    private bool _snapshotUpdateQueued;
    private bool HasProject => _model.Session.IsConnected && !string.IsNullOrEmpty(_model.Session.ProjectName);
    // The read-only sample shows the project pages without a session; session-bound features keep HasProject.
    private bool ShowsProject => HasProject || _model.SampleMode;

    private void InitializeShell(IApprovalService? approvals, IDiagnosticBundleService? diagnostics)
    {
        foreach (var (scrim, view) in new[] { (ProjectOptionsRailScrim, OperationsContent.Options),
            (BlockOptionsRailScrim, BlocksContent.Options), (WorkspaceOptionsScrim, VersionControlContent.Options) })
        {
            // The workbench covers the full frame. Standalone views use their own page-sized scrim.
            view.LocalScrim.Visibility = Visibility.Collapsed;
            scrim.ForegroundSurface = view.OptionsPanel;
            scrim.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = view.OptionsOverlay });
        }
        ApprovalsContent.LocalScrim.Visibility = Visibility.Collapsed;
        ConfirmationFrameScrim.ForegroundSurface = ApprovalsContent.ConfirmationCard;
        ConfirmationFrameScrim.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = ApprovalsContent.ConfirmationSheet });
        Approvals = approvals ?? (_model.OfflineDemo ? new ApprovalServiceStub() : new Services.ApprovalService());
        _diagnostics = diagnostics ?? new Services.DiagnosticBundleService();
        InitializeFeaturePages();
        SettingsContent.Initialize(Approvals, _model.Panel);
        SettingsContent.CloseSettingsButton.Click += (_, _) => CloseSettings();
        SettingsContent.ReopenSetupGuide.Click += (_, _) => OpenSetupWizard();
        SettingsContent.OpenSetupSteps.Click += (_, _) => { OpenSetupWizard(); Features.CheckPage.Wizard.LeaveOneClick(); };
        if (_model.Panel != null) _model.Panel.PropertyChanged += OnShellSessionChanged;
        EngineeringSideContent.InspectionRulesRequested += OnInspectionRulesRequested;
        BlocksContent.TransferOptionsRequested += OnTransferOptionsRequested;
        Approvals.PropertyChanged += OnApprovalChanged;
        Activated += OnActivatedReloadApproval;
        _model.Session.PropertyChanged += OnShellSessionChanged;
        _model.Engineering.PropertyChanged += OnShellSessionChanged;
        Loc.Current.LanguageChanged += OnShellLanguageChanged;
        Root.SizeChanged += OnShellSizeChanged;
        UpdateLanguage();
        UpdateShell();
        Navigate(_model.OfflineDemo ? "Environment" : "Engineering");
        InitializeControl();
    }

    private void DisposeShell()
    {
        _settingsFocus?.Dispose();
        _drawerFocus?.Dispose();
        DisposeControl();
        DisposeFeaturePages();
        SettingsContent.Dispose();
        if (_model.Panel != null) _model.Panel.PropertyChanged -= OnShellSessionChanged;
        EngineeringSideContent.InspectionRulesRequested -= OnInspectionRulesRequested;
        BlocksContent.TransferOptionsRequested -= OnTransferOptionsRequested;
        Root.SizeChanged -= OnShellSizeChanged;
        Approvals.PropertyChanged -= OnApprovalChanged;
        Activated -= OnActivatedReloadApproval;
        _model.Session.PropertyChanged -= OnShellSessionChanged;
        _model.Engineering.PropertyChanged -= OnShellSessionChanged;
        Loc.Current.LanguageChanged -= OnShellLanguageChanged;
        // Every handler is detached before the service is released, so a failing release leaves no listener behind.
        (Approvals as IDisposable)?.Dispose();
    }

    private void OnApprovalChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(IApprovalService.Enabled) or nameof(IApprovalService.PendingCount)
            or nameof(Services.ApprovalService.ChannelAvailable))) return;
        if (_shellQueued) return;
        _shellQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { _shellQueued = false; UpdateShell(); UpdateExposure(); }));
    }
    // Another Workbench window can have changed the setting meanwhile.
    private void OnActivatedReloadApproval(object? sender, EventArgs e)
    { if (Approvals is Services.ApprovalService service) _ = service.ReloadSettingsAsync(); }
    // The address is described with the approval setting as it is now.
    private void UpdateExposure()
    {
        Configuration?.UpdateExposure();
        if (!_featuresDisposed) Features.CheckPage.Wizard.RefreshExposure();
    }
    private void OnInspectionRulesRequested(object? sender, EventArgs e) => OperationsContent.ShowControlInspectionRules();
    private void OnTransferOptionsRequested(object? sender, EventArgs e) => OperationsContent.ShowTransferOptions();

    private void OnShellSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool paneHadFocus = ProjectTree.IsKeyboardFocusWithin || ApprovalsContent.RequestListPane.IsKeyboardFocusWithin;
        ResizeSettingsCard();
        UpdateLeftPane();
        if (paneHadFocus && !Controls.Ux.GetLeftPaneOpen(Root)) LeftPaneToggle.Focus();
        if (!SettingsOpen) UpdateDetailDocking();
    }

    private void UpdateDetailDocking()
    {
        if ((_drawer == "CallDetail" || DetailDocked) && DetailDocked != CanDockDetail) OpenDrawer("CallDetail");
    }

    private bool _leftPaneFlyoutOpen;
    private bool NarrowContent => Root.ActualWidth > 0 && Root.ActualWidth <= 1024;

    private void UpdateLeftPane()
    {
        bool hasLeftPane = _page is "Engineering" or "VersionControl" or "Approvals";
        LeftPaneToggle.IsEnabled = hasLeftPane;
        if (!NarrowContent || !hasLeftPane) _leftPaneFlyoutOpen = false;
        Controls.Ux.SetLeftPaneOpen(Root, App.Settings.LeftPaneOpen);
        Controls.Ux.SetNarrow(Root, NarrowContent);
        var secondary = NarrowContent ? Visibility.Collapsed : Visibility.Visible;
        BrandVersion.Visibility = secondary;
        bool hasParticipants = !string.IsNullOrWhiteSpace(ClientStatus.Text) || TiaProcessStatus.Visibility == Visibility.Visible;
        ParticipantStatus.Visibility = !NarrowContent && _model.Panel?.Attached == true && hasParticipants ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLeftPaneToggle(object sender, RoutedEventArgs e)
    {
        App.Settings.LeftPaneOpen = !App.Settings.LeftPaneOpen;
        _leftPaneFlyoutOpen = NarrowContent && App.Settings.LeftPaneOpen;
        UpdateLeftPane();
        if (!_leftPaneFlyoutOpen) return;
        Root.UpdateLayout();
        if (_page == "Approvals") { ApprovalsContent.RequestList.Focus(); return; }
        if (ProjectTree.Content is UIElement content && content.Focus()) return;
        if (!ProjectTree.HasContent || !ProjectTree.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) ProjectTree.Focus();
    }

    private void CloseLeftPaneFlyout()
    {
        _leftPaneFlyoutOpen = false;
        App.Settings.LeftPaneOpen = false;
        UpdateLeftPane();
        LeftPaneToggle.Focus();
    }

    private bool CanDockDetail => _page == "Calls" && Root.ActualWidth - Sider.Width >= 1200;

    /// <summary>Moves the shell's audit-head and environment-alert hooks to the new feature pages, when the pages are bound.</summary>
    private void ReplaceShellFeatures(FeaturePagesViewModel? old, FeaturePagesViewModel? current)
    {
        if (old != null)
        {
            old.CheckPage.PropertyChanged -= OnVerificationChanged;
            old.AuditPage.PropertyChanged -= OnVerificationChanged;
            old.Audit.PropertyChanged -= OnAuditChanged;
        }
        _verifiedHead = _verificationStartHead = null;
        if (current != null)
        {
            current.CheckPage.PropertyChanged += OnVerificationChanged;
            current.AuditPage.PropertyChanged += OnVerificationChanged;
            current.Audit.PropertyChanged += OnAuditChanged;
            UpdateAuditHead();
            UpdateEnvironmentAlert();
        }
    }

    private void OnVerificationChanged(object? sender, PropertyChangedEventArgs e)
    {
        var audit = Features.AuditPage;
        if (e.PropertyName == nameof(CheckViewModel.EnvironmentRows)) UpdateEnvironmentAlert(findingsRefreshed: true);
        if (e.PropertyName == nameof(AuditViewModel.Verifying) && audit.Verifying)
        {
            _verificationStartHead = AuditIndex;
            _verifiedHead = null;
        }
        else if (e.PropertyName == nameof(AuditViewModel.HasVerification))
        {
            if (!audit.HasVerification || audit.VerificationBroken) _verifiedHead = null;
            else if (audit.Verifying && audit.VerificationTone == FeatureTone.Success) _verifiedHead = _verificationStartHead;
        }
        else return;
        UpdateAuditHead();
    }

    private long? AuditIndex => Features.Audit.Events.Max(row => (long?)row.Index);

    private void OnAuditChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(Features.Audit.Events))
            Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(UpdateAuditHead));
    }

    private void UpdateAuditHead()
    {
        if (_featuresDisposed) return;
        var index = AuditIndex;
        AuditHead.Visibility = index.HasValue ? Visibility.Visible : Visibility.Collapsed;
        var audit = Features.AuditPage;
        string verified = index.HasValue && index == _verifiedHead && audit.HasVerification && !audit.VerificationBroken ? " ✓" : "";
        AuditHead.Text = index.HasValue ? $"Audit #{index}{verified}" : "";
        AuditHead.Tag = index.HasValue ? Loc.Current.T("Shell.AuditHead", index) + verified : "";
    }

    private void OnShellSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == _model.Engineering && e.PropertyName is not (null or "" or nameof(EngineeringViewModel.LastCompile)
            or nameof(EngineeringViewModel.IsSample))) return;
        if (!HasProject && _page == "VersionControl") Navigate("Engineering", userNavigation: false);
        if (sender == _model.Panel) Features.CheckPage.Wizard.RefreshSession();
        if (sender == _model.Engineering && e.PropertyName == nameof(EngineeringViewModel.IsSample)
            || sender == _model.Session && e.PropertyName == nameof(SessionViewModel.IsConnected)) Features.CheckPage.Wizard.RefreshAll();
        UpdateShell();
        CommandManager.InvalidateRequerySuggested();
    }
    private void OnShellLanguageChanged(object? sender, EventArgs e) { UpdateLanguage(); UpdateShell(); RenderToast(); }
    private void UpdateLanguage()
    {
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(Loc.Current.Language == AppLanguage.Chinese ? "zh-CN" : "en-US");
    }
    private void UpdateShell()
    {
        if (_featuresDisposed) return;
        if (Approvals.PendingCount == 0) _approvalNotification.Hide();
        PendingBadge.Content = Approvals.PendingCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
        string pending = Loc.Current.T("Shell.Pending", Approvals.PendingCount);
        string agent = Loc.Current["Rail.Agent"];
        if (Approvals.PendingCount > 0) agent += " · " + pending;
        AutomationProperties.SetName(RailAgent, agent);
        PendingBadge.Visibility = Approvals.PendingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (AutomationProperties.GetName(PendingBadge) != pending)
        {
            AutomationProperties.SetName(PendingBadge, pending);
            if (Approvals.PendingCount > 0) Controls.AccessibleStatus.Announce(PendingBadge);
        }
        UpdateMcpStatus();
        bool available = Approvals is not Services.ApprovalService { ChannelAvailable: false };
        ApprovalsContent.DecisionArea.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        SettingsContent.AiPanel.IsEnabled = available;
        ApprovalStatusButton.IsEnabled = available && !_savingApprovalMode && !_model.OfflineDemo;
        string mode = Loc.Current[!available ? "Shell.ApprovalUnavailable" : Approvals.Enabled ? "Shell.ApprovalOnStatus" : "Shell.ApprovalOffStatus"];
        if (ApprovalStatusText.Text != mode)
        {
            ApprovalStatusText.Text = mode;
            Controls.AccessibleStatus.Announce(ApprovalStatusText);
        }
        UpdateSessionGlyph();
        if (_snapshotAlertShown != ConnectionLost && !_snapshotUpdateQueued)
        {
            // Normal disconnect clears the project file after changing IsConnected.
            _snapshotUpdateQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(UpdateSnapshotAlert));
        }
        ApprovalStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, available && Approvals.Enabled ? "Primer.ok" : "Primer.warn");
        foreach (var item in RailItems)
        {
            var reason = PageUnavailable(ResolvePage((string)item.Tag));
            item.IsEnabled = reason == null;
            item.ToolTip = (reason?.Resolve() ?? AutomationProperties.GetName(item)) + " (" + AutomationProperties.GetAcceleratorKey(item) + ")";
            item.IsTabStop = item.IsChecked == true;
        }
        CommandPaletteButton.ToolTip = Loc.Current["Shell.CommandPalette"] + " (" + AutomationProperties.GetAcceleratorKey(CommandPaletteButton) + ")";
        RailVersion.Text = MainViewModel.AppVersion;
        var result = _model.Engineering.LastCompile;
        CompileStatus.Visibility = result == null ? Visibility.Collapsed : Visibility.Visible;
        if (result != null)
        {
            string glyph = result.ErrorCount > 0 ? "✕" : "✓";
            CompileStatus.Text = $"{glyph} {result.ErrorCount} ! {result.WarningCount}";
            CompileWarningGlyph.PositionStart = CompileStatus.Text.IndexOf('!');
            CompileStatus.Tag = Loc.Current.T("Shell.CompileCounts", result.ErrorCount, result.WarningCount);
            CompileOkGlyph.PositionCount = result.ErrorCount == 0 ? 1 : 0;
            CompileErrorGlyph.PositionCount = result.ErrorCount > 0 ? 1 : 0;
        }
        var panel = _model.Panel;
        ClientStatus.Text = panel?.ClientStatus ?? "";
        TiaProcessStatus.Text = Loc.Current.T("Shell.TiaProcessStatus", _model.Session.ProcessId.ToString());
        TiaProcessStatus.Visibility = _model.Session.IsConnected && _model.Session.ProcessId > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateAuditHead();
        UpdateLeftPane();
        BlocksContent.Visibility = _page == "Engineering" && ShowsProject ? Visibility.Visible : Visibility.Collapsed;
        string crumb = Loc.Current[WorkbenchPages.ForView(_page)?.TitleKey ?? "Shell.Engineering"];
        CurrentPageTitle.Text = _model.SampleMode && _page == "Engineering" ? crumb + " · " + _model.Engineering.SampleName
            : HasProject && _page is ("Engineering" or "VersionControl") ? crumb + " · " + ProjectFileName
            : _page == "Engineering" && !_model.Session.IsConnected ? crumb + " · " + Loc.Current["Shell.Disconnected"] : crumb;
        Title = CurrentPageTitle.Text + " – " + Loc.Current["App.Title"];
        UpdateEnvironmentAlert();
        if (_drawer != null || DetailDocked)
        {
            DrawerTitle.Text = Features.CollaborationPage.SelectedCall?.Tool ?? Loc.Current["Calls.Detail"];
            DrawerTitle.SetResourceReference(TextBlock.FontFamilyProperty, "Ui.FontMono");
        }
        Features.CollaborationPage.Release = _model.SelectedReleaseKey;
    }

    private void UpdateSnapshotAlert()
    {
        _snapshotUpdateQueued = false;
        if (_featuresDisposed || _snapshotAlertShown == ConnectionLost) return;
        _snapshotAlertShown = ConnectionLost;
        if (!ConnectionLost) { _toasts.Remove("session-lost"); return; }
        var release = TiaMcp.Versioning.TiaVersionCatalog.Get(_model.SelectedReleaseKey).Label(Loc.Current.IsChinese);
        var title = _model.Session.ProcessId > 0 ? LocalizedText.Key("Project.ProcessExited", release, _model.Session.ProcessId)
            : LocalizedText.Key("Project.SessionLost", release);
        ShowToast(ToastKind.Error, LocalizedText.Key("Project.ReconnectHint"), "session-lost",
            RescanAfterDisconnect, title, sticky: true,
            actionLabel: LocalizedText.Key("Project.RescanProcesses"),
            secondAction: () => Navigate("Log"), secondActionKey: LocalizedText.Key("Project.ViewLogs"));
    }

    private void RescanAfterDisconnect()
    {
        if (_model.Session.ProcessScanAvailable) _ = _model.Session.ChooseProcessAsync(attach: true, showEmpty: true);
        else ShowToast(ToastKind.Warning, _model.Busy ? LocalizedText.Key("Status.Working", _model.Activity.Status)
            : LocalizedText.Key("Project.ScanSession"), "session-scan");
    }

    private void UpdateSessionGlyph()
    {
        SessionGlyph.Text = !_model.Session.IsConnected ? "✕" : _model.Busy ? "◌" : "✓";
        SessionGlyph.SetResourceReference(TextBlock.ForegroundProperty,
            !_model.Session.IsConnected ? "Ant.colorError" : _model.Busy ? "Primer.warn" : "Primer.ok");
    }

    private LocalizedText? PageUnavailable(string page)
    {
        if (_model.OfflineDemo && WorkbenchPages.View(page)?.AvailableOffline != true)
            return LocalizedText.Key("Shell.OfflineUnavailable");
        if (page == "VersionControl" && !_model.VersionControlPageVisible)
            return LocalizedText.Key("Shell.VersionControlUnavailable");
        if (page == "VersionControl" && !HasProject) return LocalizedText.Key("Shell.NoProject");
        return null;
    }

    private string ResolvePage(string page) => WorkbenchPages.ResolveAlias(page) switch
    {
        WorkbenchPages.Agent => Approvals.PendingCount > 0 ? "Approvals" : _lastAgentPage,
        var resolved => resolved,
    };

    internal void Navigate(string page, bool userNavigation = true)
    {
        // Blocks remains a protocol alias for Project; it is not a second navigation target.
        page = ResolvePage(page);
        if (PageUnavailable(page) is { } reason)
        {
            ShowToast(ToastKind.Warning, reason, "navigation", title: LocalizedText.Key("Shell.PageUnavailable"));
            return;
        }
        if (page == "Settings") { ShowSettings(); return; }
        if (userNavigation && SettingsOpen) CloseSettings();
        if (page == "Mcp") EnsureConfiguration();
        if (_drawer != null || DetailDocked) CloseDrawer();
        HidePageOptions();
        _leftPaneFlyoutOpen = false;
        if (_page != page) RestoreDismissedPrefill();
        _page = page;
        if (WorkbenchPages.ForView(page)?.Id == WorkbenchPages.Agent) _lastAgentPage = page;
        Features.SetVisibility(page == "Calls", page == "Audit", page == "Approvals");
        OperationsContent.Visibility = page == "Engineering" ? Visibility.Visible : Visibility.Collapsed;
        BlocksContent.Visibility = page == "Engineering" && ShowsProject ? Visibility.Visible : Visibility.Collapsed;
        EngineeringSideContent.Visibility = page == "Engineering" ? Visibility.Visible : Visibility.Collapsed;
        VersionControlContent.Visibility = page == "VersionControl" ? Visibility.Visible : Visibility.Collapsed;
        LogContent.Visibility = page == "Log" ? Visibility.Visible : Visibility.Collapsed;
        LibrariesContent.Visibility = page == "Libraries" ? Visibility.Visible : Visibility.Collapsed;
        _model.Libraries.SetShown(page == "Libraries");
        _model.IsConfigurationPage = page == "Mcp";
        ConfigurationHost.Visibility = page == "Mcp" ? Visibility.Visible : Visibility.Collapsed;
        ProjectOverview.Visibility = page == "Engineering" ? Visibility.Visible : Visibility.Collapsed;
        EngineeringPage.Visibility = page is "Engineering" or "VersionControl" ? Visibility.Visible : Visibility.Collapsed;
        CallsPage.Visibility = CallsContent.Visibility = page == "Calls" ? Visibility.Visible : Visibility.Collapsed;
        AuditContent.Visibility = page == "Audit" ? Visibility.Visible : Visibility.Collapsed;
        EnvironmentContent.Visibility = page == "Environment" ? Visibility.Visible : Visibility.Collapsed;
        ApprovalsContent.Visibility = page == "Approvals" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "VersionControl") _model.IsVcTab = true;
        else if (page == "Log") _model.IsLogTab = true;
        else if (page == "Engineering") _model.IsBlocksTab = true;
        else _model.ShowOtherPage();
        QueueControlSnapshot();
        CurrentRail.IsChecked = true;
        UpdateShell();
        if (IsLoaded && !SettingsOpen) CurrentPageTitle.Focus();
    }

    private void OnRailKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not RadioButton current || e.Key is not (Key.Up or Key.Left or Key.Down or Key.Right or Key.Home or Key.End)) return;
        var items = RailItems.Where(item => item.IsEnabled).ToArray();
        int direction = e.Key is Key.Up or Key.Left ? -1 : 1;
        var next = e.Key switch
        {
            Key.Home => items[0],
            Key.End => items[^1],
            _ => items[(Array.IndexOf(items, current) + items.Length + direction) % items.Length],
        };
        NavigateGuarded((string)next.Tag);
        if (!SettingsOpen) next.Focus();
        e.Handled = true;
    }
    private void OnNavigateExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        string page = (string)e.Parameter;
        if (e.OriginalSource is Views.AgentPagePill && page is "Approvals" or "ApprovalHistory")
        {
            NavigateGuarded("Approvals");
            if (_page == "Approvals" && !ShellModalOpen)
            {
                Features.CollaborationPage.HandledRequests = page == "ApprovalHistory";
                Features.CollaborationPage.HistoryDetailOpen = false;
            }
        }
        else NavigateGuarded(page);
        if (!SettingsOpen && e.OriginalSource is RadioButton { GroupName: "Pages" } rail && Equals(rail.CommandParameter, e.Parameter)) rail.Focus();
    }
    // Disabled menu entries still have executable shortcuts, so the reason can be announced in a toast.
    private void OnCanNavigate(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = true;
    private void NavigateGuarded(string page)
    {
        try { Navigate(page); }
        catch (Exception ex) {
            ShowToast(ToastKind.Error, LocalizedText.Literal(ex.Message), "navigation"); }
    }

    internal void OpenEnvironmentCheck()
    {
        // Showing the page for the first time already starts a check.
        bool needsRecheck = EnvironmentContent.HasChecked || EnvironmentContent.IsVisible;
        NavigateGuarded("Environment");
        if (_page == "Environment" && EnvironmentContent.IsVisible && needsRecheck) EnvironmentContent.Recheck();
    }

    // An unknown id has no rail button (null), as before the catalogue.
    private RadioButton CurrentRail => WorkbenchPages.ForView(_page)?.RailName is { } rail ? (RadioButton)FindName(rail) : null!;

    internal void OpenSettings() => Navigate("Settings");

    private bool _savingApprovalMode;
}
