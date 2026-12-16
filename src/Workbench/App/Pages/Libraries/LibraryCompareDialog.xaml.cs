using System;
using System.Windows;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>"对比": choose the two blocks, then read the differences and the points to improve.</summary>
internal partial class LibraryCompareDialog : Window
{
    internal LibraryCompareDialog(LibraryCompareViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        Owner = Application.Current?.MainWindow is { IsVisible: true } main ? main : null;
        MaxHeight = HeightFor(Owner?.ActualHeight ?? SystemParameters.WorkArea.Height);
        Loaded += (_, _) => BlockChoice.Focus();
    }

    /// <summary>The dialog may grow nearly as high as the window behind it.</summary>
    internal static double HeightFor(double window) => Math.Max(480, window - 64);

    internal static void Show(LibraryCompareViewModel model) => WorkbenchMessageBox.ShowModal(new LibraryCompareDialog(model));

    private void OnBrowse(object sender, RoutedEventArgs e) => ((LibraryCompareViewModel)DataContext).ChooseFile();
    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
