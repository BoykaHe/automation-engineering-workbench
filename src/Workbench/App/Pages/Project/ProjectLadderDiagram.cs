using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Xml.Linq;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Views;

/// <summary>
/// Displays the shared ladder renderer's geometry in WPF. Only its drawing primitives are interpreted. The primitives keep
/// their viewBox coordinates; the workbench zoom is one outer layout transform, so the scroll container sees the scaled extent.
/// </summary>
public sealed class ProjectLadderDiagram : Panel
{
    public static readonly DependencyProperty ViewportProperty = LadderViewport.ViewportProperty.AddOwner(typeof(ProjectLadderDiagram),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, (d, _) => ((ProjectLadderDiagram)d).UpdateScale()));

    public ProjectLadderDiagram()
    {
        Width = Height = 0;
        SetResourceReference(BackgroundProperty, "Primer.card");
        DataContextChanged += (_, e) => Draw(e.NewValue as ProjectLadderNetwork);
    }

    /// <summary>The current workbench scale. The drawing's own width and height stay in viewBox units.</summary>
    public double Scale { get; private set; } = 1;

    internal void UpdateScale()
    {
        double scale = (GetValue(ViewportProperty) as LadderViewport)?.ScaleFor(this) ?? 1;
        if (scale == Scale) return;
        Scale = scale;
        if (scale == 1) { LayoutTransform = Transform.Identity; return; }
        var transform = new ScaleTransform(scale, scale);
        transform.Freeze();
        LayoutTransform = transform;
    }

    /// <summary>Inserts the pin name into the localized meaning of its mark.</summary>
    private sealed class PinMeaning : IValueConverter
    {
        internal static readonly PinMeaning Instance = new();
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => string.Format(culture, (string)value, parameter);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed record Anchor(double X, double Baseline, string Alignment);

    private void Draw(ProjectLadderNetwork? network)
    {
        Children.Clear();
        if (network?.Diagram is not { } svg) { Width = Height = 0; UpdateScale(); return; }
        // Primitives are drawn unscaled in viewBox coordinates.
        var view = ((string)svg.Attribute("viewBox")!).Split(' ');
        Width = double.Parse(view[2], CultureInfo.InvariantCulture);
        Height = double.Parse(view[3], CultureInfo.InvariantCulture);
        foreach (var element in svg.Descendants())
        {
            string kind = (string?)element.Attribute("class") ?? "";
            switch (element.Name.LocalName)
            {
                case "path":
                    var geometry = Geometry.Parse((string)element.Attribute("d")!);
                    // The right rail lies on the canvas edge; one unit inwards keeps its full stroke inside the scrolled extent.
                    if (kind == "power-rail" && geometry.Bounds.Left >= Width)
                        (geometry = geometry.Clone()).Transform = new TranslateTransform(-1, 0);
                    AddShape(geometry, kind, null, (double?)element.Attribute("stroke-width"));
                    break;
                case "rect":
                    var bounds = new Rect(Position(element), new Size((double)element.Attribute("width")!, (double)element.Attribute("height")!));
                    double radius = (double?)element.Attribute("rx") ?? 0;
                    AddShape(new RectangleGeometry(bounds, radius, radius), kind, kind == "finding" ? "Primer.warnBg" : "Primer.card");
                    break;
                case "circle":
                    double r = (double)element.Attribute("r")!;
                    var center = new Point((double)element.Attribute("cx")!, (double)element.Attribute("cy")!);
                    AddShape(new EllipseGeometry(center, r, r), kind, kind == "finding" ? "Primer.warn" : "Primer.text");
                    break;
                case "text":
                    AddLabel(element, kind, network);
                    break;
            }
        }
        AutomationProperties.SetName(this, network.NumberLabel + " " + network.Title);
        UpdateScale();
    }

    private static Point Position(XElement element) => new((double)element.Attribute("x")!, (double)element.Attribute("y")!);

    private void AddShape(Geometry geometry, string kind, string? fill, double? strokeWidth = null)
    {
        geometry.Freeze();
        var path = new Path { Data = geometry, StrokeThickness = strokeWidth ?? (kind is "symbol" or "power-rail" ? 2 : 1.4) };
        path.SetResourceReference(Shape.StrokeProperty, kind == "finding" ? "Primer.warn" : "Primer.text");
        if (fill != null) path.SetResourceReference(Shape.FillProperty, fill);
        Children.Add(path);
    }

    private void AddLabel(XElement element, string kind, ProjectLadderNetwork network)
    {
        var point = Position(element);
        string anchor = (string?)element.Attribute("text-anchor") ?? "start";
        string tip = element.Value;
        if (network.TagLabel(kind, tip) is string other)
            tip += " · " + other;
        void Line(string value, double x)
        {
            var label = new TextBlock
            {
                Text = value, FontWeight = kind is "instruction-name" or "symbol-mark" ? FontWeights.SemiBold : FontWeights.Normal,
                Tag = new Anchor(x, point.Y, anchor), ToolTip = tip
            };
            label.SetResourceReference(TextBlock.FontFamilyProperty, "Ui.FontMono");
            if ((double?)element.Attribute("font-size") is double size) label.FontSize = size;
            else label.SetResourceReference(TextBlock.FontSizeProperty, "Ui.FontSize.12");
            label.SetResourceReference(TextBlock.ForegroundProperty, kind switch
            {
                "operand" or "pin-value" or "compare-operand" => "Primer.accent",
                "symbol-comment" or "instruction-type" or "pin-open" or "pin-unresolved" => "Primer.textMuted",
                _ => "Primer.text"
            });
            if (kind is "pin-open" or "pin-unresolved")
            {
                // The mark is a symbol, not text of the block: its pin and meaning are named in the workbench language.
                var meaning = kind == "pin-open" ? TrExtension.CreateBinding("Project.LadderPinNotConnected")
                    : TrExtension.CreateBinding("Project.LadderPinUnresolved");
                meaning.Converter = PinMeaning.Instance;
                meaning.ConverterParameter = (string?)element.Parent?.Attribute("data-pin") ?? "";
                label.SetBinding(ToolTipProperty, meaning);
                label.SetBinding(AutomationProperties.NameProperty, meaning);
            }
            Children.Add(label);
        }
        if (!element.HasElements) { Line(element.Value, point.X); return; }
        foreach (var span in element.Elements().Where(e => e.Name.LocalName == "tspan"))
        {
            point.Y += (double?)span.Attribute("dy") ?? 0;
            Line(span.Value, (double?)span.Attribute("x") ?? point.X);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var natural = new Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (UIElement child in Children) child.Measure(natural);
        return new Size(Width, Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in Children)
        {
            if (child is TextBlock { Tag: Anchor at } label)
            {
                double width = label.DesiredSize.Width;
                double offset = at.Alignment == "end" ? width : at.Alignment == "middle" ? width / 2 : 0;
                double baseline = double.IsNaN(label.BaselineOffset) ? label.FontFamily.Baseline * label.FontSize : label.BaselineOffset;
                label.Arrange(new Rect(new Point(at.X - offset, at.Baseline - baseline), label.DesiredSize));
            }
            else child.Arrange(new Rect(finalSize));
        }
        return finalSize;
    }
}
