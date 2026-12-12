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
    private void OnCompileStatus(object sender, RoutedEventArgs e)
    {
        NavigateGuarded("Engineering");
        if (_page == "Engineering") BlocksContent.ShowCompileTab();
    }

    private void OnProjectStatus(object sender, RoutedEventArgs e) => ToggleSessionPopover();
    private void OnApprovalChipKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter || (e.Key == Key.Space && e.IsRepeat)) e.Handled = true;
    }

    private async void OnApprovalStatus(object sender, RoutedEventArgs e)
    {
        if (!ApprovalStatusButton.IsEnabled || Approvals is Services.ApprovalService { ChannelAvailable: false }
            || ControlGuard.ShouldBlock(ApprovalStatusButton) || ShellModalOpen) return;
        bool restoreFocus = ApprovalStatusButton.IsKeyboardFocused;
        bool manual = !Approvals.Enabled;
        _savingApprovalMode = true;
        ApprovalStatusButton.IsEnabled = false;
        try
        {
            await SettingsContent.SaveApproval(() => Approvals.Enabled = manual, manual ? ToastKind.Success : ToastKind.Warning,
                manual ? "Shell.ManualEnabled" : "Shell.AutoEnabled");
        }
        finally
        {
            _savingApprovalMode = false;
            UpdateShell();
            if (restoreFocus && ApprovalStatusButton.IsEnabled && !ShellModalOpen && (Keyboard.FocusedElement == null || IsKeyboardFocused))
                ApprovalStatusButton.Focus();
        }
    }

    private void OnCanOpenPalette(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = OverlayHost != null && !ShellModalOpen;
    private void OnCommandPalette(object sender, ExecutedRoutedEventArgs e) => OpenCommandPalette();

    private void HidePageOptions()
    {
        OperationsContent.HideOptions();
        BlocksContent.HideOptions();
        VersionControlContent.HideOptions();
    }

    private void OpenDrawer(string name)
    {
        if (name is "Approvals" or "Settings") { Navigate(name); return; }
        bool dock = CanDockDetail;
        if (!dock) HidePageOptions();
        _drawerFocus?.Dispose();
        _drawerFocus = null;
        _drawer = dock ? null : name;
        var target = dock ? DockedInspector : DrawerOverlay;
        if (DrawerPanel.Parent != target)
        {
            ((Panel)DrawerPanel.Parent).Children.Remove(DrawerPanel);
            target.Children.Add(DrawerPanel);
        }
        DrawerPanel.Width = dock ? DockedInspector.Width : 520;
        DrawerPanel.Margin = dock ? new Thickness(0) : new Thickness(0, 8, 8, 8);
        Features.SetVisibility(_page == "Calls", _page == "Audit", _page == "Approvals", true);
        DrawerCallResult.Visibility = CallDetailContent.Visibility = Visibility.Visible;
        DockedInspector.Visibility = dock ? Visibility.Visible : Visibility.Collapsed;
        DrawerOverlay.Visibility = dock ? Visibility.Collapsed : Visibility.Visible;
        UpdateShell();
        if (!dock) _drawerFocus = new Controls.ModalPane(DrawerOverlay, DrawerTitle, CloseDrawer);
        QueueControlSnapshot();
    }

    private void OnApprovals(object sender, RoutedEventArgs e) => Navigate("Approvals");
    private void OnCloseDrawer(object sender, RoutedEventArgs e) => CloseDrawer();
    private void OnDrawerBackdrop(object sender, MouseButtonEventArgs e) => CloseDrawer();
    private void CloseDrawer()
    {
        _drawer = null;
        Features.SetVisibility(_page == "Calls", _page == "Audit", _page == "Approvals");
        DockedInspector.Visibility = DrawerOverlay.Visibility = Visibility.Collapsed;
        _drawerFocus?.Dispose(); _drawerFocus = null;
        QueueControlSnapshot();
    }
    private void OnToggleTheme(object sender, RoutedEventArgs e)
    {
        Themes.ThemeManager.Current.Theme = Themes.ThemeManager.Current.Theme == Themes.AppTheme.Dark
            ? Themes.AppTheme.Light
            : Themes.AppTheme.Dark;
    }

    private void OnDiagnostics(object sender, RoutedEventArgs e)
    {
        Features.CheckPage.Export();
    }
}
