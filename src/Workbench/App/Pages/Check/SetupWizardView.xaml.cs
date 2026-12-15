using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>The setup guide at the top of the Environment page; its logic lives in <see cref="SetupWizardViewModel"/>.</summary>
public partial class SetupWizardView : UserControl
{
    private SetupWizardViewModel? _model;
    private bool _recheckPending;
    // The connection evidence comes from the service process, so it is read again while a step shows it.
    private readonly DispatcherTimer _evidence = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };

    public SetupWizardView()
    {
        InitializeComponent();
        OneClick.Closed = () => ReopenButton.Focus();
        DataContextChanged += (_, e) =>
        {
            if (_model != null) { _model.StepPresented -= OnStepPresented; _model.PropertyChanged -= OnModelChanged; }
            _model = e.NewValue as SetupWizardViewModel;
            if (_model != null)
            {
                _model.PageVisible = IsVisible;
                _model.StepPresented += OnStepPresented; _model.PropertyChanged += OnModelChanged;
            }
            UpdateEvidenceTimer();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (_model != null) _model.PageVisible = IsVisible;
            UpdateEvidenceTimer();
        };
        _evidence.Tick += (_, _) => _model?.RefreshEvidence();
    }

    /// <summary>Runs the page's recheck; the view moves focus to the step once the results are in.</summary>
    internal Action? RecheckRequested { get; set; }

    private SetupWizardViewModel Model => _model ?? throw new InvalidOperationException("The setup wizard has no model.");

    internal bool EvidenceTimerRuns => _evidence.IsEnabled;
    private void UpdateEvidenceTimer() => _evidence.IsEnabled = _model is { EvidenceVisible: true };

    private void OnRole(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SetupWizardRoleRow row) Model.ChooseRole(row.Role);
    }
    private void OnOpenStep(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SetupWizardStepRow row) Model.GoTo(row.Step);
    }
    private async void OnDetachSession(object sender, RoutedEventArgs e) { e.Handled = true; await Run((Button)sender, SetupWizardAction.DetachSession); }
    private async void OnDisconnectTia(object sender, RoutedEventArgs e) { e.Handled = true; await Run((Button)sender, SetupWizardAction.DisconnectTia); }
    private async void OnPrimary(object sender, RoutedEventArgs e) { e.Handled = true; await Run((Button)sender, Model.PrimaryAction); }
    private async void OnCopyAddress(object sender, RoutedEventArgs e) { e.Handled = true; await Run((Button)sender, SetupWizardAction.CopyEndpoint); }
    private async void OnSecondary(object sender, RoutedEventArgs e) { e.Handled = true; await Run((Button)sender, Model.SecondaryAction); }

    // The button is disabled while its action runs, which drops keyboard focus. Give it back, and announce what happened.
    private async Task Run(Button button, SetupWizardAction action)
    {
        var step = Model.Step;
        bool focused = button.IsKeyboardFocusWithin || button.IsFocused;
        await Model.Execute(action);
        if (!IsVisible || Model.Step != step || Model.Collapsed) return;
        if (focused && !IsKeyboardFocusWithin)
        {
            if (button.IsVisible && button.IsEnabled) button.Focus(); else StepTitle.Focus();
        }
        AccessibleStatus.Announce(action == SetupWizardAction.CopyEndpoint && Model.AddressCopied ? step == SetupWizardStep.Connect ? ConnectUrlCopied
            : ServiceUrlCopied : Model.HasActionResult ? ActionResult : StepStatus);
    }
    private void OnBack(object sender, RoutedEventArgs e) => Model.Back();
    private void OnNext(object sender, RoutedEventArgs e) => Model.Next();
    private void OnDismiss(object sender, RoutedEventArgs e) { Model.Dismiss(); ReopenButton.Focus(); }
    private void OnOneClick(object sender, RoutedEventArgs e) => Model.OpenOneClick();
    private void OnShowTia(object sender, RoutedEventArgs e)
    {
        Model.ShowTia();
        if (Model.HasActionResult) AccessibleStatus.Announce(ActionResult);
    }
    private void OnReopen(object sender, RoutedEventArgs e) => Model.Reopen();
    private void OnRecheck(object sender, RoutedEventArgs e)
    {
        _recheckPending = true;
        RecheckRequested?.Invoke();
    }

    // A recheck that finished, or a step change made with the buttons, moves focus to the step title, whose help text is the result.
    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateEvidenceTimer();
        if (!_recheckPending || Model.Checking) return;
        _recheckPending = false;
        PresentStep();
    }

    private void OnStepPresented(object? sender, EventArgs e)
    {
        // Moving with the arrow keys inside the stepper keeps focus there.
        if (StepList.IsKeyboardFocusWithin) return;
        PresentStep();
    }

    private void PresentStep() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        if (!IsVisible) return;
        if (Model.ShowOneClick) { OneClick.FocusTitle(); return; }
        if (WizardPanel.Visibility == Visibility.Visible) StepTitle.Focus();
        AccessibleStatus.Announce(StepStatus);
    }));
}
