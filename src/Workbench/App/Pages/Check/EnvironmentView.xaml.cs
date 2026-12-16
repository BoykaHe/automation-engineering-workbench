using System;
using System.Windows;
using System.Windows.Controls;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

public sealed class DecorativeGlyph : TextBlock
{
    protected override System.Windows.Automation.Peers.AutomationPeer? OnCreateAutomationPeer() => null;
}

public partial class EnvironmentView : UserControl
{
    internal bool HasChecked { get; private set; }
    public EnvironmentView()
    {
        InitializeComponent(); DataContext = null;
        SetupWizard.RecheckRequested = Recheck;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible || HasChecked) return;
            Recheck();
        };
    }
    private CheckViewModel Model => (CheckViewModel)DataContext;
    internal void Recheck()
    {
        if (DataContext is not CheckViewModel model) return;
        HasChecked = true;
        model.Run(model.Environment.Recheck);
    }
    internal Action<FeedbackViewModel, Window?> ShowFeedback { get; set; } = FeedbackDialog.Show;
    private void OnFeedback(object sender, RoutedEventArgs e)
    {
        using var feedback = Model.CreateFeedback();
        if (feedback.Checks == ReportChecks.NotRun) Recheck();
        ShowFeedback(feedback, Window.GetWindow(this));
    }
    private void OnCopySummary(object sender, RoutedEventArgs e) => Model.CopyEnvironmentSummary();
    private void OnChangeRole(object sender, RoutedEventArgs e) => Model.Wizard.AskRoleAgain();
    private void OnRecheck(object sender, RoutedEventArgs e) => Recheck();
    private async void OnFix(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var button = (Button)sender;
        var row = (EnvironmentRow)button.DataContext;
        if (row.Check.Issue is { Endpoint: not null } issue && Window.GetWindow(this) is MainWindow shell)
        {
            await shell.ReviewEnvironmentIssue(issue);
            return;
        }
        // The same confirmation as the setup guide: the group change is shown before Windows asks for permission.
        Model.Run(() => row.Check.Id == "membership" ? Model.Wizard.JoinGroup() : Model.Environment.Fix(row.Check.Id), kind: ToastKind.Info);
    }
}
