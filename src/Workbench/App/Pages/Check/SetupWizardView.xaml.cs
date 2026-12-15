using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>The setup guide at the top of the Environment page; its logic lives in <see cref="SetupWizardViewModel"/>.</summary>
public partial class SetupWizardView : UserControl
{
    private SetupWizardViewModel? _model;
    private bool _recheckPending;

    public SetupWizardView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_model != null) { _model.StepPresented -= OnStepPresented; _model.PropertyChanged -= OnModelChanged; }
            _model = e.NewValue as SetupWizardViewModel;
            if (_model != null) { _model.StepPresented += OnStepPresented; _model.PropertyChanged += OnModelChanged; }
        };
    }

    /// <summary>Runs the page's recheck; the view moves focus to the step once the results are in.</summary>
    internal Action? RecheckRequested { get; set; }

    private SetupWizardViewModel Model => _model ?? throw new InvalidOperationException("The setup wizard has no model.");

    private async void OnPrimary(object sender, RoutedEventArgs e) { e.Handled = true; await Model.Execute(Model.PrimaryAction); }
    private async void OnSecondary(object sender, RoutedEventArgs e) { e.Handled = true; await Model.Execute(Model.SecondaryAction); }
    private void OnBack(object sender, RoutedEventArgs e) => Model.Back();
    private void OnNext(object sender, RoutedEventArgs e) => Model.Next();
    private void OnDismiss(object sender, RoutedEventArgs e) { Model.Dismiss(); ReopenButton.Focus(); }
    private void OnReopen(object sender, RoutedEventArgs e) => Model.Reopen();
    private void OnRecheck(object sender, RoutedEventArgs e)
    {
        _recheckPending = true;
        RecheckRequested?.Invoke();
    }

    // A recheck that finished, or a step change made with the buttons, moves focus to the step title, whose help text is the result.
    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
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
        if (WizardPanel.Visibility == Visibility.Visible) StepTitle.Focus();
        AccessibleStatus.Announce(StepStatus);
    }));
}
