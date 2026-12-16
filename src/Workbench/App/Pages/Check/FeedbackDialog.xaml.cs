using System.Windows;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>"反馈问题": shows the text to share. Every action is a click of the user; nothing is sent from here.</summary>
internal partial class FeedbackDialog : Window
{
    internal FeedbackDialog(FeedbackViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        Loaded += (_, _) => Description.Focus();
    }

    private FeedbackViewModel Model => (FeedbackViewModel)DataContext;

    internal static void Show(FeedbackViewModel model, Window? owner)
    {
        var dialog = new FeedbackDialog(model);
        if (owner?.IsVisible == true) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WorkbenchMessageBox.ShowModal(dialog);
    }

    private void OnCopy(object sender, RoutedEventArgs e) => Model.Copy();
    private void OnIssue(object sender, RoutedEventArgs e) => Model.OpenIssue();
    private void OnExport(object sender, RoutedEventArgs e) => Model.Export();
    private void OnFolder(object sender, RoutedEventArgs e) => Model.OpenFolder();
}
