using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>The program of a library block with the Project page's drawing, source lines and zoom. Read-only.</summary>
public partial class LibraryProgramView : UserControl
{
    public LibraryProgramView()
    {
        InitializeComponent();
        LadderView = new LadderViewport(NetworkPanel, Networks);
        LadderView.Changed += (_, _) => ShowZoom();
        LadderView.BindCommands(this, () => DataContext is LibrariesViewModel { ShowProgram: true, HasProgramNetworks: true });
        Loaded += (_, _) => { Loc.Current.PropertyChanged += OnLanguage; ShowZoom(); };
        Unloaded += (_, _) => Loc.Current.PropertyChanged -= OnLanguage;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is LibrariesViewModel old) old.ProgramOpened -= OnProgramOpened;
            if (e.NewValue is LibrariesViewModel current) current.ProgramOpened += OnProgramOpened;
        };
        FitNetworks();
    }

    internal LadderViewport LadderView { get; }
    internal Action<string> CopyText { get; set; } = Clipboard.SetText;

    private void OnProgramOpened(object? sender, EventArgs e)
    {
        FitNetworks();
        NetworkPanel.ScrollToTop();
        SourcePanel.ScrollToTop();
        SourcePanel.ScrollToLeftEnd();
        MemberPanel.ScrollToTop();
        CommandManager.InvalidateRequerySuggested();
    }

    // This pane is narrower than the Project page, so a block opens with its networks fitted to the width.
    private void FitNetworks()
    {
        LadderView.Clear();
        LadderView.FitToWidth();
        ShowZoom();
    }

    private void OnLanguage(object? sender, PropertyChangedEventArgs e) => ShowZoom();

    // Fitted to the width, its own command already shows the state.
    private void ShowZoom() => ZoomLevel.Text = LadderView.FitWidth ? "" : LadderView.ZoomText;

    private void OnCopySource(object sender, RoutedEventArgs e)
    {
        if (DataContext is not LibrariesViewModel model) return;
        try { CopyText(model.ProgramText); }
        catch (ExternalException error) { model.CopyFailed(error.Message); }
    }
}
