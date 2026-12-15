using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TiaOpenness.Gui.Controls;

/// <summary>A path on one line. Without room for all of it the middle is left out, because the drive and the last folder tell installations apart.</summary>
public sealed class PathText : Decorator
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(nameof(Path), typeof(string), typeof(PathText),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure, OnPathChanged));
    private readonly TextBlock text = new() { TextTrimming = TextTrimming.None };

    public PathText()
    {
        text.SetResourceReference(StyleProperty, "Primer.Mono.textFaint");
        Child = text;
    }

    public string Path { get => (string)GetValue(PathProperty); set => SetValue(PathProperty, value); }
    /// <summary>What is drawn: the path, or its beginning and end.</summary>
    internal string ShownText => text.Text;

    // The whole path stays in the tooltip and the accessible name.
    private static void OnPathChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var element = (PathText)sender;
        element.ToolTip = e.NewValue;
        AutomationProperties.SetName(element.text, (string)e.NewValue ?? "");
    }

    protected override Size MeasureOverride(Size constraint)
    {
        text.Text = Fit(Path ?? "", constraint.Width);
        return base.MeasureOverride(constraint);
    }

    private string Fit(string path, double width)
    {
        if (double.IsInfinity(width) || TextWidth(path) <= width) return path;
        int fits = 0, tooLong = path.Length;
        while (tooLong - fits > 1)
        {
            int kept = (fits + tooLong) / 2;
            if (TextWidth(Shorten(path, kept)) <= width) fits = kept; else tooLong = kept;
        }
        return Shorten(path, fits);
    }

    private static string Shorten(string path, int kept) => path[..(kept / 2)] + "…" + path[(path.Length - (kept - kept / 2))..];

    private double TextWidth(string value)
    {
        text.Text = value;
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return text.DesiredSize.Width;
    }
}
