using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>The setup behind one button; its logic lives in <see cref="OneClickSetupViewModel"/>.</summary>
public partial class OneClickSetupView : UserControl
{
    private OneClickSetupViewModel? _model;
    private (OneClickPhase Phase, bool YesOnly, bool Cancelled) _shown;
    private (OneClickPhase, bool, bool) Screen => (Model.Phase, Model.YesOnly, Model.Stopping);

    public OneClickSetupView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_model != null) _model.Presented -= OnPresented;
            _model = e.NewValue as OneClickSetupViewModel;
            if (_model == null) return;
            _shown = Screen;
            _model.Presented += OnPresented;
        };
    }

    /// <summary>Runs after the user put the guide away, so that the focus can follow.</summary>
    internal Action? Closed { get; set; }
    internal void FocusTitle() => ScreenTitle.Focus();

    private OneClickSetupViewModel Model => _model ?? throw new InvalidOperationException("The one-button setup has no model.");

    private void OnHere(object sender, RoutedEventArgs e) => Model.Choose(SetupWizardRole.SameComputer);
    private void OnElsewhere(object sender, RoutedEventArgs e) => Model.Choose(SetupWizardRole.VirtualMachine);
    private void OnStart(object sender, RoutedEventArgs e) => Model.Start();
    private void OnCancel(object sender, RoutedEventArgs e) => Model.Cancel();
    private void OnConnectAgain(object sender, RoutedEventArgs e) => Model.ConnectAgain();
    private void OnShowTia(object sender, RoutedEventArgs e)
    {
        Model.ShowTia();
        if (Model.TiaRefused) AccessibleStatus.Announce(TiaRefusedNote);
    }
    private void OnManual(object sender, RoutedEventArgs e) => Model.Guide.LeaveOneClick();
    private void OnFixManually(object sender, RoutedEventArgs e) => Model.Guide.LeaveOneClick(Model.FallbackStep);
    private void OnHostPath(object sender, RoutedEventArgs e)
    {
        Model.Guide.ChooseRole(SetupWizardRole.Host);
        Model.Guide.LeaveOneClick(SetupWizardStep.Endpoint);
    }
    private void OnChooseFolder(object sender, RoutedEventArgs e) => Model.Guide.Shell?.Navigate("Mcp");
    private async void OnSample(object sender, RoutedEventArgs e) { if (Model.Guide.Shell is { } shell) await shell.OpenSampleAsync(); }
    private void OnHow(object sender, RoutedEventArgs e) => Model.Guide.Shell?.OpenConnectionGuide();
    private void OnClose(object sender, RoutedEventArgs e) { Model.Guide.Dismiss(); Closed?.Invoke(); }
    private async void OnCopy(object sender, RoutedEventArgs e)
    {
        await Model.Guide.Execute(SetupWizardAction.CopyEndpoint);
        // The button was disabled for a moment, which drops the focus.
        if (IsVisible && !IsKeyboardFocusWithin) CopyAddress.Focus();
        AccessibleStatus.Announce(AddressCopied);
    }

    // The focus goes to the title of a screen that needs the user or ends the setup. Somebody who works on another page is not disturbed.
    private void OnPresented(object? sender, EventArgs e)
    {
        bool another = _shown != Screen || Model.HasFailure;
        _shown = Screen;
        if (!another || !IsVisible) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!IsVisible) return;
            if (Model.YesOnly && !Model.Stopping) { ConnectAgainButton.Focus(); AccessibleStatus.Announce(YesOnlyText); return; }
            // With a failure, the help text of the title and the live rows carry the reason.
            ScreenTitle.Focus();
            AccessibleStatus.Announce(ScreenTitle);
            if (Model.HasFailure) AccessibleStatus.Announce(RowList);
            else if (Model.ShowResumed) AccessibleStatus.Announce(ResumedNote);
        });
    }
}
