using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>Page 7, the component libraries (ADR 0057): libraries, their blocks and the selected block's pins, or the empty state.</summary>
public partial class LibrariesView : UserControl
{
    public LibrariesView() => InitializeComponent();

    internal Action<string> CopyText { get; set; } = Clipboard.SetText;

    // Below 1200 epx the blocks move under the libraries, so the pin table keeps its width.
    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double window = ResponsiveLayout.GetWindowWidth(this);
        bool narrow = (window > 0 ? window : ActualWidth + 60) < 1200;
        LibraryColumn.Width = new(narrow ? 272 : 300);
        BlockColumn.Width = narrow ? new(1, GridUnitType.Star) : new(288);
        DetailGap.Width = new(narrow ? 0 : 12);
        DetailColumn.Width = narrow ? new(0) : new(1, GridUnitType.Star);
        StackGap.Height = new(narrow ? 12 : 0);
        StackRow.Height = narrow ? new(0.9, GridUnitType.Star) : new(0);
        Grid.SetColumn(CardsPane, narrow ? 0 : 2);
        Grid.SetRow(CardsPane, narrow ? 2 : 0);
        Grid.SetColumn(DetailPane, narrow ? 2 : 4);
        Grid.SetRowSpan(DetailPane, narrow ? 3 : 1);
        FitPanes();
    }

    // The panes fill the page. Large text or a long note in a low window scrolls the page instead of squeezing the lists away.
    private void OnPanesSizeChanged(object sender, SizeChangedEventArgs e) => FitPanes();

    private void FitPanes()
    {
        const double list = 90, blocks = 180;
        LibraryPaneRow.MinHeight = SwitchPane.ActualHeight + list;
        double least = LibraryPaneRow.MinHeight + StackGap.Height.Value + (StackRow.Height.IsStar
            ? blocks + (PickPane.Visibility == Visibility.Visible ? PickPane.ActualHeight : 0) : 0);
        LibraryPanes.Height = Math.Max(least, PanesScroll.ActualHeight - LibraryPanes.Margin.Top - LibraryPanes.Margin.Bottom);
    }

    private void OnCopyReference(object sender, RoutedEventArgs e)
    {
        if (DataContext is LibrariesViewModel { SelectedBlock: { } block } model) Copy(model, block.Block.Reference);
    }

    private void OnCopyId(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SiemensLibraryRow row || DataContext is not LibrariesViewModel model) return;
        Copy(model, row.EntryId);
    }

    private void Copy(LibrariesViewModel model, string text)
    {
        try { CopyText(text); }
        catch (ExternalException error) { model.CopyFailed(error.Message); return; }
        model.IdCopied(text);
    }
}
