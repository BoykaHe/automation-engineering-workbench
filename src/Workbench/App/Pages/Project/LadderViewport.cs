using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>
/// The workbench view state of the open block's ladder networks: manual zoom or fit width, the Ctrl+wheel pointer anchor,
/// the viewport width and the collapsed networks. Zooming only rescales drawings that are already laid out; it never parses
/// the block or computes network geometry again, and nothing here reaches the XML, the single-block page or the atlas.
/// </summary>
public sealed class LadderViewport : IDisposable
{
    public static readonly RoutedCommand ZoomOutCommand = new(nameof(ZoomOutCommand), typeof(LadderViewport),
        [new KeyGesture(Key.OemMinus, ModifierKeys.Control), new KeyGesture(Key.Subtract, ModifierKeys.Control)]);
    public static readonly RoutedCommand ZoomInCommand = new(nameof(ZoomInCommand), typeof(LadderViewport),
        [new KeyGesture(Key.OemPlus, ModifierKeys.Control), new KeyGesture(Key.OemPlus, ModifierKeys.Control | ModifierKeys.Shift),
            new KeyGesture(Key.Add, ModifierKeys.Control)]);
    public static readonly RoutedCommand FitWidthCommand = new(nameof(FitWidthCommand), typeof(LadderViewport),
        [new KeyGesture(Key.W, ModifierKeys.Control | ModifierKeys.Shift)]);
    public static readonly RoutedCommand ActualSizeCommand = new(nameof(ActualSizeCommand), typeof(LadderViewport),
        [new KeyGesture(Key.D0, ModifierKeys.Control), new KeyGesture(Key.NumPad0, ModifierKeys.Control)]);

    /// <summary>Inherited by every drawing in the ladder panel, so a regenerated network starts at the current scale.</summary>
    public static readonly DependencyProperty ViewportProperty = DependencyProperty.RegisterAttached("Viewport", typeof(LadderViewport),
        typeof(LadderViewport), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));
    public static LadderViewport? GetViewport(DependencyObject element) => (LadderViewport?)element.GetValue(ViewportProperty);
    public static void SetViewport(DependencyObject element, LadderViewport? value) => element.SetValue(ViewportProperty, value);

    // Manual steps. Fit width never enlarges and stops at the smallest step, beyond which labels become unreadable.
    internal static readonly double[] Steps = [0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3];
    internal static double MinimumScale => Steps[0];
    private const double Tolerance = 0.001;

    private readonly ScrollViewer _panel;
    private readonly ItemsControl _networks;
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private double? _inset;

    public LadderViewport(ScrollViewer panel, ItemsControl networks)
    {
        _panel = panel;
        _networks = networks;
        SetViewport(panel, this);
        panel.SizeChanged += OnPanelSizeChanged;
        panel.PreviewMouseWheel += OnPanelWheel;
    }

    public event EventHandler? Changed;
    /// <summary>The zoom as the toolbar shows it, in the workbench language.</summary>
    internal string ZoomText => FitWidth ? Localization.Loc.Current["Project.LadderFitWidth"]
        : string.Format(CultureInfo.InvariantCulture, "{0:0}%", Zoom * 100);

    /// <summary>Lets the view run the zoom commands and their shortcuts while its drawings are shown, never from a text field.</summary>
    internal void BindCommands(UIElement view, Func<bool> active)
    {
        Bind(ZoomOutCommand, ZoomOut, () => CanZoomOut);
        Bind(ZoomInCommand, ZoomIn, () => CanZoomIn);
        Bind(FitWidthCommand, FitToWidth, () => !FitWidth);
        Bind(ActualSizeCommand, ActualSize, () => !IsActualSize);

        void Bind(RoutedCommand command, Action execute, Func<bool> enabled) => view.CommandBindings.Add(new CommandBinding(command,
            (_, e) => { execute(); e.Handled = true; CommandManager.InvalidateRequerySuggested(); },
            (_, e) =>
            {
                e.CanExecute = active() && e.OriginalSource is not TextBoxBase && enabled();
                e.Handled = true;
            }));
    }

    public bool FitWidth { get; private set; }
    public double Zoom { get; private set; } = 1;
    public bool IsActualSize => !FitWidth && Math.Abs(Zoom - 1) < Tolerance;
    public bool CanZoomIn => FitWidth || Zoom < Steps[^1] - Tolerance;
    // Command state is queried on every input; in fit width it reads the largest scale recorded while rescaling.
    public bool CanZoomOut => (FitWidth ? _largestFit : Zoom) > MinimumScale + Tolerance;
    private double _largestFit;

    /// <summary>The scale of one drawing: the manual zoom, or the share of its own available width it needs to fit.</summary>
    internal double ScaleFor(ProjectLadderDiagram diagram)
    {
        if (!FitWidth) return Zoom;
        double canvas = diagram.Width, available = AvailableWidth(diagram);
        double scale = !(canvas > 0) || double.IsNaN(available) || available >= canvas ? 1 : Math.Max(MinimumScale, available / canvas);
        _largestFit = Math.Max(_largestFit, scale);
        return scale;
    }

    /// <summary>
    /// The width a network can show without horizontal scrolling. The panel's own scroll bar is always reserved, so its
    /// appearance after a rescale cannot change the result and start another rescale. One device pixel absorbs layout rounding.
    /// </summary>
    internal double AvailableWidth(ProjectLadderDiagram diagram)
    {
        if (_panel.ActualWidth <= 0) return double.NaN;
        double panel = _panel.ActualWidth - (_panel.ComputedVerticalScrollBarVisibility == Visibility.Visible ? ScrollBarWidth() : 0);
        if (Host(diagram) is { ActualWidth: > 0 } host) _inset = panel - host.ActualWidth;
        if (_inset is not double inset) return double.NaN;
        return _panel.ActualWidth - ScrollBarWidth() - inset - 1 / VisualTreeHelper.GetDpi(_panel).DpiScaleX;
    }

    private double ScrollBarWidth() => _panel.Template?.FindName("PART_VerticalScrollBar", _panel) is ScrollBar { Width: > 0 and var width }
        ? width : SystemParameters.VerticalScrollBarWidth;

    public void ZoomIn() => Step(+1);
    public void ZoomOut() => Step(-1);

    public void FitToWidth()
    {
        if (FitWidth) return;
        AnchorNetwork(() => FitWidth = true);
    }

    /// <summary>Restores 100 %, keeping the reading position inside the current network.</summary>
    public void ActualSize()
    {
        if (IsActualSize) return;
        AnchorNetwork(() => (FitWidth, Zoom) = (false, 1));
    }

    private void Step(int direction)
    {
        double next = NextStep(FitWidth ? CurrentScale() : Zoom, direction);
        if (!FitWidth && Math.Abs(next - Zoom) < Tolerance) return;
        AnchorNetwork(() => (FitWidth, Zoom) = (false, next));
    }

    // From fit width the steps continue from the scale the network is shown at.
    private static double NextStep(double current, int direction) => direction > 0
        ? Steps.FirstOrDefault(step => step > current + Tolerance, Steps[^1])
        : Steps.LastOrDefault(step => step < current - Tolerance, Steps[0]);

    private double CurrentScale() => CurrentNetwork() is { } network && Diagram(network) is { } diagram ? diagram.Scale : 1;

    /// <summary>Ctrl+wheel zooms around the pointer; a plain wheel keeps scrolling vertically.</summary>
    internal bool Wheel(ModifierKeys modifiers, int delta, DependencyObject? source, Point inPanel)
    {
        if ((modifiers & ModifierKeys.Control) == 0 || delta == 0 || !_panel.IsVisible) return false;
        var diagram = Ancestor<ProjectLadderDiagram>(source);
        double next = NextStep(FitWidth ? diagram?.Scale ?? CurrentScale() : Zoom, delta);
        if (!FitWidth && Math.Abs(next - Zoom) < Tolerance) return true;
        if (diagram == null) { AnchorNetwork(() => (FitWidth, Zoom) = (false, next)); return true; }
        // The drawing point under the pointer is in viewBox units, so it is the same point at the new scale.
        var local = _panel.TranslatePoint(inPanel, diagram);
        var host = Host(diagram);
        double hostX = host == null ? 0 : diagram.TranslatePoint(local, host).X;
        Apply(() => (FitWidth, Zoom) = (false, next));
        KeepAt(diagram, local, inPanel.Y);
        if (host == null) return true;
        host.ScrollToHorizontalOffset(host.HorizontalOffset + diagram.TranslatePoint(local, host).X - hostX);
        _panel.UpdateLayout();
        return true;
    }

    private void OnPanelWheel(object sender, MouseWheelEventArgs e)
    {
        if (Wheel(Keyboard.Modifiers, e.Delta, e.OriginalSource as DependencyObject, e.GetPosition(_panel))) e.Handled = true;
    }

    private void OnPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && FitWidth) Rescale();
    }

    // The network keeps the same share of its height at the top of the viewport, or wherever keyboard focus is.
    private void AnchorNetwork(Action change)
    {
        var network = CurrentNetwork();
        if (network == null || !_panel.IsVisible) { Apply(change); return; }
        var top = network.TranslatePoint(new Point(), _panel);
        double y = Math.Clamp(-top.Y, 0, network.ActualHeight), share = network.ActualHeight > 0 ? y / network.ActualHeight : 0;
        Apply(change);
        _panel.UpdateLayout();
        KeepAt(network, new Point(0, share * network.ActualHeight), top.Y + y);
    }

    private void KeepAt(UIElement element, Point local, double viewportY)
    {
        _panel.UpdateLayout();
        _panel.ScrollToVerticalOffset(_panel.VerticalOffset + element.TranslatePoint(local, _panel).Y - viewportY);
        _panel.UpdateLayout();
    }

    private void Apply(Action change)
    {
        change();
        Rescale();
    }

    private void Rescale()
    {
        _largestFit = 0;
        foreach (var diagram in Diagrams(_networks)) diagram.UpdateScale();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal IEnumerable<FrameworkElement> Networks() => Enumerable.Range(0, _networks.Items.Count)
        .Select(index => _networks.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement)
        .OfType<FrameworkElement>().Where(network => network.IsVisible);

    /// <summary>The network that holds keyboard focus, otherwise the one at the top of the viewport.</summary>
    internal FrameworkElement? CurrentNetwork()
    {
        var networks = Networks().ToArray();
        return networks.FirstOrDefault(network => network.IsKeyboardFocusWithin)
            ?? networks.FirstOrDefault(network => network.TranslatePoint(new Point(0, network.ActualHeight), _panel).Y > 0)
            ?? networks.LastOrDefault();
    }

    internal static ProjectLadderDiagram? Diagram(DependencyObject network) => Diagrams(network).FirstOrDefault();

    private static IEnumerable<ProjectLadderDiagram> Diagrams(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ProjectLadderDiagram diagram) yield return diagram;
            else foreach (var nested in Diagrams(child)) yield return nested;
        }
    }

    internal static ScrollViewer? Host(DependencyObject diagram) => Ancestor<ScrollViewer>(VisualTreeHelper.GetParent(diagram));

    private static T? Ancestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element != null && element is not T) element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as T;
    }

    /// <summary>Brings the network with this one-based number to the top of the viewport; false when it is not drawn.</summary>
    public bool ScrollToNetwork(int number)
    {
        var network = Networks().FirstOrDefault(element => element.DataContext is ProjectLadderNetwork { Number: var n } && n == number);
        if (network == null) return false;
        KeepAt(network, new Point(), 0);
        return true;
    }

    private static string NetworkKey(ProjectLadderNetwork network) => network.Number > 0 ? "#" + network.Number : network.Title;
    public bool IsCollapsed(ProjectLadderNetwork network) => _collapsed.Contains(NetworkKey(network));

    public void SetCollapsed(ProjectLadderNetwork network, bool collapsed)
    {
        if (collapsed) _collapsed.Add(NetworkKey(network));
        else _collapsed.Remove(NetworkKey(network));
    }

    /// <summary>Forgets the zoom and the collapsed networks when another block opens.</summary>
    public void Clear()
    {
        _collapsed.Clear();
        if (IsActualSize) return;
        (FitWidth, Zoom) = (false, 1);
        Rescale();
    }

    public void Dispose()
    {
        _panel.SizeChanged -= OnPanelSizeChanged;
        _panel.PreviewMouseWheel -= OnPanelWheel;
        _collapsed.Clear();
        Changed = null;
    }
}
