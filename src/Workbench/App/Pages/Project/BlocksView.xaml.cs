using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

public sealed partial class BlocksView : UserControl, IDisposable
{
    public static readonly DependencyProperty AtlasProperty = DependencyProperty.Register(
        nameof(Atlas), typeof(AtlasPresentation), typeof(BlocksView));
    public AtlasPresentation? Atlas { get => (AtlasPresentation?)GetValue(AtlasProperty); private set => SetValue(AtlasProperty, value); }
    private MainViewModel Model => (MainViewModel)DataContext;
    public BlocksView()
    {
        InitializeComponent();
        Options.LocalScrim.Source = BlockBackdrop;
        LadderView = new LadderViewport(LadderPanel, LadderNetworks);
        LadderView.Changed += (_, _) => ShowZoom();
        Localization.Loc.Current.PropertyChanged += OnLanguage;
        Bind(LadderViewport.ZoomOutCommand, () => LadderView.ZoomOut(), () => LadderView.CanZoomOut);
        Bind(LadderViewport.ZoomInCommand, () => LadderView.ZoomIn(), () => LadderView.CanZoomIn);
        Bind(LadderViewport.FitWidthCommand, () => LadderView.FitToWidth(), () => !LadderView.FitWidth);
        Bind(LadderViewport.ActualSizeCommand, () => LadderView.ActualSize(), () => !LadderView.IsActualSize);
        DataContextChanged += (_, change) =>
        {
            if (change.OldValue is MainViewModel old)
            {
                old.Engineering.PropertyChanged -= OnDocumentChanged;
                old.Engineering.NetworkRequested -= ShowNetwork;
            }
            Atlas?.Dispose();
            Atlas = DataContext is MainViewModel model ? CreateAtlas(model, model.AtlasService) : null;
            if (DataContext is MainViewModel current)
            {
                current.Engineering.PropertyChanged += OnDocumentChanged;
                current.Engineering.NetworkRequested += ShowNetwork;
                UpdateEditor();
            }
        };
    }

    internal MenuItem ViewLadderAtlas => (MenuItem)FindName("ViewLadderAtlas");
    /// <summary>The zoom and collapsed networks of the open block; kept across metadata and mode changes, cleared for another block.</summary>
    internal LadderViewport LadderView { get; }

    // Graphic commands and their shortcuts only act on drawn networks in the graphic mode, never from a text field or the options sheet.
    private bool GraphicActive => LadderPanel.Visibility == Visibility.Visible && !Options.IsOpen
        && DataContext is MainViewModel model && model.Engineering.Networks.Any(network => network.HasDiagram);
    private void Bind(RoutedCommand command, Action execute, Func<bool> enabled) => CommandBindings.Add(new CommandBinding(command,
        (_, e) => { execute(); e.Handled = true; CommandManager.InvalidateRequerySuggested(); },
        (_, e) =>
        {
            e.CanExecute = GraphicActive && e.OriginalSource is not TextBoxBase && enabled();
            e.Handled = true;
        }));

    private void OnLanguage(object? sender, PropertyChangedEventArgs e) => ShowZoom();

    // One live status text, so a screen reader hears each new level.
    private void ShowZoom() => ZoomLevel.Text = LadderView.FitWidth ? Localization.Loc.Current["Project.LadderFitWidth"]
        : string.Format(CultureInfo.InvariantCulture, "{0:0}%", LadderView.Zoom * 100);

    private void OnNetworkToggleLoaded(object sender, RoutedEventArgs e) => ShowCollapsed((ToggleButton)sender, null);
    private void OnNetworkToggle(object sender, RoutedEventArgs e) => ShowCollapsed((ToggleButton)sender, ((ToggleButton)sender).IsChecked == true);

    // The header keeps the number, the name and, for a network that could not be drawn, its warning.
    private void ShowCollapsed(ToggleButton toggle, bool? collapsed)
    {
        if (toggle.DataContext is not ProjectLadderNetwork network) return;
        if (collapsed is bool value) LadderView.SetCollapsed(network, value);
        toggle.IsChecked = LadderView.IsCollapsed(network);
        if (toggle.FindName("NetworkIssue") is UIElement issue)
            issue.Visibility = toggle.IsChecked == true && network.DiagramUnavailable ? Visibility.Visible : Visibility.Collapsed;
    }
    internal event Action<Services.ToastNotice>? AtlasNotice;
    internal event Action? ClearAtlasNotice;
    private AtlasPresentation CreateAtlas(MainViewModel model, IAtlasService service, Action<string>? open = null)
    {
        var atlas = new AtlasPresentation(model, service, open, notice => AtlasNotice?.Invoke(notice));
        atlas.ClearNotice += () => ClearAtlasNotice?.Invoke();
        return atlas;
    }
    internal Action<string> CopyText { get; set; } = Clipboard.SetText;
    private void OnCopySource(object sender, RoutedEventArgs e)
    {
        try { CopyText(Model.Engineering.SourceText); }
        catch (System.Runtime.InteropServices.ExternalException error)
        {
            Model.Activity.Notify(ToastKind.Error, Localization.LocalizedText.Literal(error.Message), "copy-source");
        }
    }
    private async void OnOpenUnitMember(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is Services.UnitBlockInfo member) await Model.Engineering.OpenUnitBlockAsync(member.Unit, member.Name);
    }
    private void OnLadderMode(object sender, RoutedEventArgs e) => UpdateEditor();

    /// <summary>A traced writer opens its block in the graphic mode, scrolled to the writing network.</summary>
    private void ShowNetwork(int number)
    {
        if (Model.Engineering.FocusedBlock?.HasLadderOrFbd != true) return;
        VisualTab.IsChecked = true;
        UpdateEditor();
        UpdateLayout();
        LadderView.ScrollToNetwork(number);
    }

    private void OnDocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EngineeringViewModel.FocusedBlock))
        {
            LadderView.Clear();
            UpdateEditor();
            ControlSelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        if (e.PropertyName is nameof(EngineeringViewModel.Document) or nameof(EngineeringViewModel.EmptyBlockList)
            or nameof(EngineeringViewModel.EmptyDeviceList) or nameof(EngineeringViewModel.SourceFailed) or nameof(EngineeringViewModel.Xml)
            or nameof(EngineeringViewModel.Screens) or nameof(EngineeringViewModel.SelectedUnit)) UpdateEditor();
        if (e.PropertyName == nameof(EngineeringViewModel.Networks)) CommandManager.InvalidateRequerySuggested();
    }
    private void UpdateEditor()
    {
        var doc = Model.Engineering.Document;
        bool hmi = doc == ProjectDocument.Hmi;
        bool node = hmi || doc == ProjectDocument.SoftwareUnit;
        NodeDocument.Visibility = node ? Visibility.Visible : Visibility.Collapsed;
        BlocksCard.Visibility = node ? Visibility.Collapsed : Visibility.Visible;
        if (node)
        {
            NodeKind.Text = hmi ? "HMI" : "SU";
            NodeBadge.SetResourceReference(Border.BackgroundProperty, hmi ? "Primer.blkHmBg" : "Primer.blkSuBg");
            NodeKind.SetResourceReference(TextBlock.ForegroundProperty, hmi ? "Primer.blkHmFg" : "Primer.blkSuFg");
            HmiMetrics.Visibility = HmiReadOnlyBadge.Visibility = hmi ? Visibility.Visible : Visibility.Collapsed;
            UnitMembers.Visibility = hmi ? Visibility.Collapsed : Visibility.Visible;
            NodeSubtitle.Text = hmi ? Model.Engineering.SelectedDevice?.TypeName : Model.Engineering.SelectedUnit?.NamespacePreset;
            NodeTitle.Text = hmi ? Model.Engineering.SelectedDevice?.Name : Model.Engineering.SelectedUnit?.Name;
            NodeHeading.SetBinding(TextBlock.TextProperty, hmi ? Localization.TrExtension.CreateBinding("Project.HmiScreens")
                : Localization.TrExtension.CreateBinding("Project.SoftwareUnit"));
            NodeKind.ToolTip = hmi ? NodeKind.Text : Localization.Loc.Current["Project.SoftwareUnit"];
            NodeDescription.Text = hmi ? Model.Engineering.HmiScreens == null ? Localization.Loc.Current["Project.HmiUnknown"]
                : Model.Engineering.HmiScreens == 0 ? Localization.Loc.Current["Project.NoScreens"] : ""
                : Localization.Loc.Current["Project.UnitBlocks"];
            NodeItems.ItemsSource = hmi ? Model.Engineering.Screens : null;
        }
        bool ladder = doc == ProjectDocument.Render && Model.Engineering.FocusedBlock?.HasLadderOrFbd == true;
        bool visualNetwork = ladder && VisualTab.IsChecked == true;
        TextActions.Visibility = visualNetwork ? Visibility.Collapsed : Visibility.Visible;
        GraphicActions.Visibility = visualNetwork ? Visibility.Visible : Visibility.Collapsed;
        LadderModes.Visibility = ladder ? Visibility.Visible : Visibility.Collapsed;
        LadderPanel.Visibility = visualNetwork ? Visibility.Visible : Visibility.Collapsed;
        bool empty = (Model.Engineering.EmptyBlockList || Model.Engineering.EmptyDeviceList) && doc == ProjectDocument.Render;
        bool error = Model.Engineering.SourceFailed && Model.Engineering.Xml.Length == 0 && doc == ProjectDocument.Render;
        EmptyBlocks.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SourceError.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
        BlockChooser.Visibility = !empty && Model.Engineering.FocusedBlock == null ? Visibility.Visible : Visibility.Collapsed;
        BlocksHeaderCard.Visibility = doc == ProjectDocument.Render && !empty && !error
            ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = doc == ProjectDocument.Compile || empty || error ? Visibility.Collapsed : Visibility.Visible;
        CodePanel.Visibility = doc == ProjectDocument.Render && !empty && !error && !visualNetwork
            ? Visibility.Visible : Visibility.Collapsed;
        InterfacePanel.Visibility = doc == ProjectDocument.Interface ? Visibility.Visible : Visibility.Collapsed;
        CommandManager.InvalidateRequerySuggested();
    }

    private async void OnChooseBlock(object sender, MouseButtonEventArgs e) => await OpenChosenAsync();
    private async void OnChooserKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await OpenChosenAsync();
    }
    private async Task OpenChosenAsync()
    {
        if (BlockChooser.SelectedItem is not BlockRow row) return;
        LocateControlBlock(row);
        await Model.Engineering.ReadFocusedBlockAsync();
    }
    internal void SetAtlasService(IAtlasService service, Action<string>? open = null)
    {
        Atlas?.Dispose();
        Atlas = CreateAtlas(Model, service, open);
    }
    internal void ShowCompileTab() => Model.Engineering.Document = ProjectDocument.Compile;
    internal void HideOptions() => Options.Hide();
    internal bool OptionsOpen => Options.IsOpen;
    internal event EventHandler? ControlSelectionChanged;
    internal BlockRow? ControlFocusedBlock => (DataContext as MainViewModel)?.Engineering.FocusedBlock;
    internal void LocateControlBlock(BlockRow row)
    {
        Model.Engineering.Document = ProjectDocument.Render;
        Model.Engineering.FocusedBlock = row;
    }
    internal event Action<bool>? FilterPendingChanged;
    internal void SetControlPrefillMarker(bool filter, bool selection)
    {
        if ((filter && FilterMarker.Visibility != Visibility.Visible) || (selection && SelectionMarker.Visibility != Visibility.Visible))
            Model.Engineering.Document = ProjectDocument.Render;
        FilterMarker.SetPending(filter);
        FilterPendingChanged?.Invoke(filter);
        SelectionMarker.SetPending(selection);
    }
    internal event EventHandler? TransferOptionsRequested;
    internal void OpenTransferOptions() => TransferOptionsRequested?.Invoke(this, EventArgs.Empty);
    internal async void GenerateAtlas(object? sender, RoutedEventArgs e)
    {
        if (Atlas != null) await Atlas.GenerateAsync(false);
    }
    public void Dispose()
    {
        if (DataContext is MainViewModel model)
        {
            model.Engineering.PropertyChanged -= OnDocumentChanged;
            model.Engineering.NetworkRequested -= ShowNetwork;
        }
        Localization.Loc.Current.PropertyChanged -= OnLanguage;
        LadderView.Dispose();
        Atlas?.Dispose();
        Atlas = null;
    }
}
