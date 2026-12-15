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
    private void OnStorageSettings(object? sender, EventArgs e) => OpenSettings("Service");

    internal void OpenSettings(string section)
    {
        OpenSettings();
        if (SettingsOpen) SettingsContent.ShowSection(section);
    }

    private void ShowSettings()
    {
        if (SettingsOpen || ApprovalsContent.ConfirmationSheet.IsVisible || OverlayHost.Visibility == Visibility.Visible) return;
        EnsureConfiguration();
        CloseSessionPopover();
        if (_drawer != null) CloseDrawer();
        HidePageOptions();
        SettingsContent.LoadPaths();
        SettingsContent.ShowSection("Appearance");
        ResizeSettingsCard();
        SettingsButton.IsChecked = true;
        SettingsOverlay.Visibility = Visibility.Visible;
        var mouseOrigin = _beforeMouseDown;
        if (mouseOrigin == null && (Keyboard.FocusedElement == SettingsButton || Keyboard.FocusedElement == null))
            mouseOrigin = CurrentRail;
        _beforeMouseDown = null;
        _settingsFocus = new Controls.ModalPane(SettingsOverlay, () => (ListBoxItem)SettingsContent.SectionList.SelectedItem,
            CloseSettings, ToastStack, mouseOrigin == null ? null : () => RestoreMouseFocus(mouseOrigin));
        UpdateShell();
        QueueControlSnapshot();
    }

    private void OnSettingsCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var card = (Border)sender;
        double radius = card.CornerRadius.TopLeft;
        card.Clip = new System.Windows.Media.RectangleGeometry(new Rect(e.NewSize), radius, radius);
    }

    private void RestoreMouseFocus(UIElement origin)
    {
        if (Root.IsAncestorOf(origin) && origin.IsVisible && origin.IsEnabled && origin.Focusable
            && KeyboardNavigation.GetIsTabStop(origin) && origin.Focus()) return;
        CurrentRail.Focus();
    }

    private void ResizeSettingsCard()
    {
        SettingsCard.Width = NarrowContent ? Root.ActualWidth * 0.94 : 840;
        double availableHeight = Root.ActualHeight > 0 ? Root.ActualHeight * 0.88 : 584;
        SettingsCard.Height = NarrowContent ? availableHeight : Math.Min(584, availableHeight);
    }

    private void CloseSettings()
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
        CurrentRail.IsChecked = true;
        UpdateShell();
        _settingsFocus?.Dispose();
        _settingsFocus = null;
        UpdateDetailDocking();
        QueueControlSnapshot();
    }

    private void OnSettingsBackdrop(object sender, MouseButtonEventArgs e)
    {
        CloseSettings();
        e.Handled = true;
    }
}
