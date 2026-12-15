using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Themes;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// Selected text must stay readable in every text control. The colours are read from the rendered picture: WPF can draw the selection above
// the text, and then the brushes of the style say nothing about what the user sees.
[Collection(WpfCollection.Name)]
public sealed class SelectedTextTests(WpfContext wpf)
{
    public static TheoryData<string, AppTheme> Cases()
    {
        var data = new TheoryData<string, AppTheme>();
        foreach (string control in new[] { "Primer.Input", "Primer.MonoInput", "Primer.IdeSearch", "Primer.ProjectInput", "read-only", "plain", "wrapped",
            "password", "log" })
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark }) data.Add(control, theme);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Selected_text_is_visible(string control, AppTheme theme) => wpf.Run(() =>
    {
        var themes = ThemeManager.Current;
        var previous = themes.Theme;
        themes.Theme = theme;
        const string text = "HHHH 192.168.216.128";
        Style Find(string key) => (Style)Application.Current.FindResource(key);
        Control element = control switch
        {
            "password" => new PasswordBox { Style = Find("Primer.SecretInput"), Password = text },
            "log" => new WorkbenchLogView { Style = Find("Primer.LogDocument"), LogText = "09:30:00   " + text + "\n09:30:01   " + text },
            "plain" => new TextBox { Text = text },
            "read-only" => new TextBox { Style = Find("Primer.MonoInput"), IsReadOnly = true, Text = text },
            "wrapped" => new TextBox { Style = Find("Primer.MonoInput"), TextWrapping = TextWrapping.Wrap, Height = 60, Text = text + "\n" + text },
            _ => new TextBox { Style = Find(control), Text = text },
        };
        element.Width = 520; element.FontSize = 24; element.MinHeight = 60;
        var surface = (Brush)Application.Current.FindResource(control == "log" ? "Primer.codeBg" : "Primer.card");
        var root = new AdornerDecorator { Child = new Border { Background = surface, Child = element } };
        var window = new Window { Width = 580, Height = 220, Content = root };
        try
        {
            WpfContext.ShowWindow(window);
            Assert.True(element.Focus());
            (element as WorkbenchLogView)?.FlushPending();
            // The focus frame and the rows of the log are drawn before the selection is compared.
            WpfContext.Drain(); window.UpdateLayout(); WpfContext.Drain();
            var unselected = Pixels(root);
            if (element is PasswordBox password) password.SelectAll(); else ((TextBoxBase)element).SelectAll();
            WpfContext.Drain(); window.UpdateLayout(); WpfContext.Drain();
            if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is { Length: > 0 } output)
            {
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Bitmap(root)));
                using var file = File.Create(Path.Combine(Directory.CreateDirectory(output).FullName, $"selected-{control}-{theme}.png"));
                encoder.Save(file);
            }
            var selected = Pixels(root);
            // The selection is the colour that covers most of what changed; the glyphs are what stands out from it there.
            var changed = Enumerable.Range(0, selected.Length).Where(i => selected[i] != unselected[i]).ToArray();
            Assert.True(changed.Length > 500, "The selection is not shown.");
            var selection = changed.GroupBy(i => selected[i]).OrderByDescending(group => group.Count()).First().Key;
            Assert.NotEqual(unselected[changed.First(i => selected[i] == selection)], selection);
            int readable = changed.Count(i => Contrast(selected[i], selection) >= 4.5);
            Assert.True(readable > 60, $"{control} {theme}: only {readable} pixels of the selected text stand out from {selection}.");
            // The log writes its time stamps in the muted colour.
            int width = (int)root.ActualWidth;
            if (control == "log") Assert.True(changed.Count(i => i % width < 85 && Contrast(selected[i], selection) >= 4.5) > 30, "The time stamps fade.");
        }
        finally { window.Close(); themes.Theme = previous; }
    });

    private static RenderTargetBitmap Bitmap(FrameworkElement root)
    {
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        return bitmap;
    }

    private static Color[] Pixels(FrameworkElement root)
    {
        var bitmap = Bitmap(root);
        var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0);
        return Enumerable.Range(0, bytes.Length / 4).Select(i => Color.FromRgb(bytes[i * 4 + 2], bytes[i * 4 + 1], bytes[i * 4])).ToArray();
    }

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte value) { double c = value / 255d; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
        static double Luminance(Color c) => .2126 * Channel(c.R) + .7152 * Channel(c.G) + .0722 * Channel(c.B);
        double first = Luminance(a), second = Luminance(b);
        return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
    }
}
