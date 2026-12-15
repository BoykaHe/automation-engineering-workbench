using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using Xunit;
using LadTextRenderer = TiaMcp.Logic.ModelContextProtocol.LadTextRenderer;

namespace TiaOpenness.Gui.Tests;

// LADDER-1 stage 1: zoom, fit width, 100 % and network collapse in the workbench only. The drawings keep their viewBox
// coordinates, so every check compares against the canvas width from the shared renderer instead of a fixed 640.
public sealed partial class ProjectPageInteractionTests
{
    private static string LadderFixture(string name) => name switch
    {
        "Basic" => Path.Combine(McpOperatorFixture.RepositoryRoot, "content", "templates", "mcp-full-e2e-verify", "plc", "blocks", "MCPVerify_FC_LAD.xml"),
        _ => Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests", "Fixtures", "PlcRender", "Parts", name + ".xml"),
    };

    // The box sample fits the 640 canvas. A contact with a long operand before its MOVE needs a wider one: 696 and 710 units here.
    private static string CanvasesOfDifferentWidth()
    {
        var block = XDocument.Load(LadderFixture("BoxParts"));
        var sample = block.Descendants().Single(e => e.Name.LocalName == "Component" && (string?)e.Attribute("Name") == "Destination")
            .Ancestors().Single(e => e.Name.LocalName == "SW.Blocks.CompileUnit");
        foreach (string operand in new[] { "LongContactOperandA", "LongContactOperandABC" })
        {
            var unit = new XElement(sample);
            unit.Descendants().Single(e => (string?)e.Attribute("Name") == "Source").SetAttributeValue("Name", "LongSourceOperand");
            var parts = unit.Descendants().Single(e => e.Name.LocalName == "Parts");
            var ns = parts.Name.Namespace;
            parts.Add(new XElement(ns + "Part", new XAttribute("Name", "Contact"), new XAttribute("UId", 9)), new XElement(ns + "Access",
                new XAttribute("UId", 1003), new XAttribute("Scope", "LocalVariable"), new XElement(ns + "Symbol", new XElement(ns + "Component",
                new XAttribute("Name", operand)))));
            XElement Pin(int part, string name) => new(ns + "NameCon", new XAttribute("UId", part), new XAttribute("Name", name));
            unit.Descendants().Single(e => e.Name.LocalName == "Powerrail").Parent!.ReplaceWith(
                new XElement(ns + "Wire", new XAttribute("UId", 103), new XElement(ns + "Powerrail"), Pin(9, "in")),
                new XElement(ns + "Wire", new XAttribute("UId", 104), Pin(9, "out"), Pin(10, "en")),
                new XElement(ns + "Wire", new XAttribute("UId", 105), new XElement(ns + "IdentCon", new XAttribute("UId", 1003)), Pin(9, "operand")));
            sample.AddAfterSelf(unit);
        }
        return block.ToString();
    }

    private sealed class LadderPage : IDisposable
    {
        internal required FakeProjectClient Client { get; init; }
        internal required MainViewModel Model { get; init; }
        internal required Window Window { get; init; }
        internal required BlocksView Blocks { get; init; }
        internal Task? Reading { get; init; }
        internal EngineeringViewModel Editor => Model.Engineering;
        internal LadderViewport View => Blocks.LadderView;
        internal FrameworkElement[] Networks => View.Networks().ToArray();
        internal ProjectLadderDiagram[] Diagrams => Networks.Select(LadderViewport.Diagram).OfType<ProjectLadderDiagram>().ToArray();

        internal void Settle()
        {
            WpfContext.Drain();
            Window.UpdateLayout();
            WpfContext.Drain();
            Window.UpdateLayout();
        }

        internal static ToggleButton Toggle(FrameworkElement network) =>
            DesktopCapture.Descendants<ToggleButton>(network).Single(toggle => toggle.Name == "NetworkToggle");
        internal static FrameworkElement Part(FrameworkElement network, string name) =>
            DesktopCapture.Descendants<FrameworkElement>(network).Single(element => element.Name == name);

        public void Dispose()
        {
            Window.Close();
            Blocks.Dispose();
            Model.Dispose();
        }
    }

    // A shown window hosts the real BlocksView; the block's network source is read like a live block.
    private static LadderPage OpenLadder(string xml, double width, double height = 640, double dpi = 1,
        Task<List<TagInfo>>? tags = null, bool read = true)
    {
        var client = new FakeProjectClient { NetworkSource = xml, LogicHandler = (_, _) => Task.FromResult(LadTextRenderer.Render(xml)) };
        client.Blocks.Single().ProgrammingLanguage = "LAD";
        client.Blocks.Add(new BlockInfo { Name = "Other", Path = "Other", Kind = BlockKind.FC, IsConsistent = true, ProgrammingLanguage = "LAD" });
        var asked = new TaskCompletionSource();
        if (tags != null) client.TagHandler = _ => { asked.TrySetResult(); return tags; };
        var model = new MainViewModel(client, new FakeDialogService(), versionControl: client);
        WpfContext.Complete(model.Engineering.LoadDevicesAsync("Line"));
        var blocks = new BlocksView();
        var window = new Window { Content = blocks, DataContext = model, Width = width, Height = height };
        WpfContext.ShowWindow(window);
        VisualTreeHelper.SetRootDpi(window, new DpiScale(dpi, dpi));
        model.Engineering.Document = ProjectDocument.Render;
        model.Engineering.FocusedBlock = model.Engineering.Blocks.Single(row => row.Name == "Main");
        var reading = read ? model.Engineering.ReadFocusedBlockAsync() : null;
        // With pending metadata the drawings are already shown when the tag request starts.
        if (reading != null) WpfContext.Complete(tags == null ? reading : asked.Task);
        var page = new LadderPage { Client = client, Model = model, Window = window, Blocks = blocks, Reading = reading };
        page.Settle();
        return page;
    }

    private static double Right(FrameworkElement element, UIElement to) => element.TranslatePoint(new Point(element.ActualWidth, 0), to).X;
    // Layout rounding moves edges by less than one device pixel at 150 % and 200 %.
    private static void Near(double expected, double actual) => Assert.InRange(actual, expected - 1, expected + 1);

    [Theory]
    [InlineData("narrow", 1.0, AppLanguage.English)]
    [InlineData("narrow", 1.5, AppLanguage.Chinese)]
    [InlineData("narrow", 2.0, AppLanguage.English)]
    [InlineData("equal", 1.0, AppLanguage.Chinese)]
    [InlineData("equal", 1.5, AppLanguage.English)]
    [InlineData("equal", 2.0, AppLanguage.Chinese)]
    [InlineData("wider", 1.0, AppLanguage.English)]
    [InlineData("wider", 2.0, AppLanguage.Chinese)]
    [InlineData("tiny", 1.5, AppLanguage.English)]
    public void Fit_width_scales_each_network_by_its_own_canvas_and_keeps_the_label_beside_the_right_rail_reachable(string window,
        double dpi, AppLanguage language)
    {
        wpf.RunWithLanguage(language, () =>
        {
            using var page = OpenLadder(CanvasesOfDifferentWidth(), window switch { "tiny" => 330, "wider" => 1200, _ => 560 },
                dpi: dpi);
            var wide = page.Diagrams.Single(d => d.Width == 710);
            Assert.Contains(page.Diagrams, d => d.Width == 696);
            Assert.Contains(page.Diagrams, d => d.Width == 640);
            var host = LadderViewport.Host(wide)!;
            if (window == "equal")
            {
                page.View.FitToWidth();
                page.Window.Width += 710 - page.View.AvailableWidth(wide) + 1;
                page.Blocks.LadderView.ActualSize();
                page.Settle();
            }
            var networks = page.Editor.Networks;
            var drawn = page.Diagrams.ToDictionary(d => d, d => d.Children[0]);
            Assert.All(page.Diagrams, d => Assert.Equal(1, d.Scale));
            UnifiedDesktopTests.ClickControl(page.Blocks.FitWidthButton);
            page.Settle();
            Assert.True(page.View.FitWidth);
            Assert.Equal(Loc.Current["Project.LadderFitWidth"], page.Blocks.ZoomLevel.Text);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(page.Blocks.ZoomLevel));
            Assert.Equal(page.Blocks.ZoomLevel.Text, Controls.AccessibleStatus.GetText(page.Blocks.ZoomLevel));
            // Zooming rescales the existing drawings: no new parse, no redraw.
            Assert.Same(networks, page.Editor.Networks);
            Assert.All(page.Diagrams, d => Assert.Same(drawn[d], d.Children[0]));
            foreach (var diagram in page.Diagrams)
            {
                double available = page.View.AvailableWidth(diagram);
                double expected = available >= diagram.Width ? 1 : Math.Max(LadderViewport.MinimumScale, available / diagram.Width);
                Assert.Equal(expected, diagram.Scale, 6);
                var box = LadderViewport.Host(diagram)!;
                // The scroll container receives the scaled extent of the original canvas.
                Near(diagram.Width * diagram.Scale, box.ExtentWidth);
                if (window == "tiny") Assert.True(box.ScrollableWidth > 0);
                else Assert.Equal(0, box.ScrollableWidth);
            }
            if (window == "wider" || window == "equal") Assert.All(page.Diagrams, d => Assert.Equal(1, d.Scale));
            else Assert.True(wide.Scale < 1);
            // The pin value beside the right rail is part of the 710 canvas and stays within the visible width.
            var label = wide.Children.OfType<TextBlock>().Single(t => t.Text == "#Destination");
            host.ScrollToRightEnd();
            page.Settle();
            Assert.InRange(Right(label, host), 0, host.ViewportWidth + 1 / dpi);
            Assert.InRange(label.TranslatePoint(new Point(), host).X, 0, host.ViewportWidth);
        });
    }

    // The panel's scroll bar is reserved, so a rescale that removes it cannot widen the networks and start another rescale.
    [Fact]
    public void Fit_width_is_the_same_with_and_without_the_panel_scroll_bar()
    {
        wpf.Run(() =>
        {
            double[] Fit(double height)
            {
                using var page = OpenLadder(File.ReadAllText(LadderFixture("BoxParts")), 560, height);
                UnifiedDesktopTests.ClickControl(page.Blocks.FitWidthButton);
                page.Settle();
                Assert.Equal(height > 2000 ? Visibility.Collapsed : Visibility.Visible, page.Blocks.LadderPanel.ComputedVerticalScrollBarVisibility);
                return page.Diagrams.Select(d => d.Scale).ToArray();
            }
            var scrolled = Fit(480);
            Assert.Contains(scrolled, scale => scale < 1);
            Assert.Equal(scrolled, Fit(4000));
        });
    }

    [Fact]
    public void Zoom_steps_scale_every_drawing_once_and_report_the_scaled_extent_without_redrawing()
    {
        wpf.Run(() =>
        {
            using var page = OpenLadder(File.ReadAllText(LadderFixture("Basic")), 900);
            var drawn = page.Diagrams.ToDictionary(d => d, d => (d.Children.Count, First: d.Children[0], d.Width, d.Height));
            var networks = page.Editor.Networks;
            Assert.False(page.Blocks.ActualSizeButton.IsEnabled);
            Assert.True(page.Blocks.ZoomInButton.IsEnabled);
            UnifiedDesktopTests.ClickControl(page.Blocks.ZoomInButton);
            UnifiedDesktopTests.ClickControl(page.Blocks.ZoomInButton);
            page.Settle();
            Assert.Equal(1.25, page.View.Zoom);
            Assert.Equal("125%", page.Blocks.ZoomLevel.Text);
            Assert.True(page.Blocks.ActualSizeButton.IsEnabled);
            foreach (var diagram in page.Diagrams)
            {
                Assert.Equal(1.25, diagram.Scale);
                Assert.Equal((drawn[diagram].Count, drawn[diagram].First, drawn[diagram].Width, drawn[diagram].Height),
                    (diagram.Children.Count, diagram.Children[0], diagram.Width, diagram.Height));
                Assert.Equal(new Size(diagram.Width * 1.25, diagram.Height * 1.25), diagram.DesiredSize);
                Near(diagram.Width * 1.25, LadderViewport.Host(diagram)!.ExtentWidth);
            }
            Assert.Same(networks, page.Editor.Networks);
            for (int i = 0; i < LadderViewport.Steps.Length; i++) UnifiedDesktopTests.ClickControl(page.Blocks.ZoomOutButton);
            page.Settle();
            Assert.Equal(LadderViewport.MinimumScale, page.View.Zoom);
            Assert.False(page.Blocks.ZoomOutButton.IsEnabled);
            for (int i = 0; i < LadderViewport.Steps.Length; i++) UnifiedDesktopTests.ClickControl(page.Blocks.ZoomInButton);
            page.Settle();
            Assert.Equal(LadderViewport.Steps[^1], page.View.Zoom);
            Assert.False(page.Blocks.ZoomInButton.IsEnabled);
        });
    }

    [Fact]
    public void Ctrl_wheel_zooms_around_the_pointer_and_a_plain_wheel_leaves_the_zoom_alone()
    {
        wpf.Run(() =>
        {
            using var page = OpenLadder(File.ReadAllText(LadderFixture("BoxParts")), 729, 420);
            var panel = page.Blocks.LadderPanel;
            var diagram = page.Diagrams[4];
            // A point near the middle can stay under the pointer; at the right edge the scroll range ends first.
            var label = diagram.Children.OfType<TextBlock>().OrderBy(t => Math.Abs(t.TranslatePoint(new Point(), diagram).X - diagram.Width / 2)).First();
            var point = new Point(label.TranslatePoint(new Point(), diagram).X + 4, label.TranslatePoint(new Point(), diagram).Y + 4);
            panel.ScrollToVerticalOffset(diagram.TranslatePoint(new Point(), panel).Y + panel.VerticalOffset - 120);
            page.Settle();
            var pointer = diagram.TranslatePoint(point, panel);
            Assert.False(page.View.Wheel(ModifierKeys.None, 120, label, pointer));
            Assert.Equal(1, page.View.Zoom);
            foreach (double zoom in new[] { 1.1, 1.25, 1.5, 1.75, 2 })
            {
                Assert.True(page.View.Wheel(ModifierKeys.Control, 120, label, pointer));
                page.Settle();
                Assert.Equal(zoom, page.View.Zoom);
                var now = diagram.TranslatePoint(point, panel);
                Near(pointer.X, now.X);
                Near(pointer.Y, now.Y);
            }
            Assert.True(LadderViewport.Host(diagram)!.HorizontalOffset > 0);
            Assert.True(page.View.Wheel(ModifierKeys.Control, -120, label, pointer));
            page.Settle();
            Assert.Equal(1.75, page.View.Zoom);
            Near(pointer.Y, diagram.TranslatePoint(point, panel).Y);
        });
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void Actual_size_restores_100_percent_at_the_reading_position_of_the_current_network(double dpi)
    {
        wpf.Run(() =>
        {
            using var page = OpenLadder(File.ReadAllText(LadderFixture("BoxParts")), 700, 420, dpi);
            var panel = page.Blocks.LadderPanel;
            foreach (var _ in new[] { 1.1, 1.25, 1.5, 1.75, 2 }) UnifiedDesktopTests.ClickControl(page.Blocks.ZoomInButton);
            page.Settle();
            var current = page.Networks[6];
            double share = 0.4;
            panel.ScrollToVerticalOffset(current.TranslatePoint(new Point(0, current.ActualHeight * share), panel).Y + panel.VerticalOffset);
            page.Settle();
            Assert.Same(current, page.View.CurrentNetwork());
            Near(0, current.TranslatePoint(new Point(0, current.ActualHeight * share), panel).Y);
            UnifiedDesktopTests.ClickControl(page.Blocks.ActualSizeButton);
            page.Settle();
            Assert.Equal(1, page.View.Zoom);
            Assert.All(page.Diagrams, d => Assert.Equal(1, d.Scale));
            Assert.Same(current, page.View.CurrentNetwork());
            Near(0, current.TranslatePoint(new Point(0, current.ActualHeight * share), panel).Y);
        });
    }

    [Theory]
    [InlineData(AppLanguage.Chinese, false)]
    [InlineData(AppLanguage.English, false)]
    [InlineData(AppLanguage.Chinese, true)]
    [InlineData(AppLanguage.English, true)]
    public void Collapsed_networks_keep_their_header_and_focus_and_survive_metadata_and_mode_switches_until_the_block_changes(
        AppLanguage language, bool contrast)
    {
        wpf.RunWithLanguage(language, () =>
        {
            var themes = ThemeManager.Current;
            var previous = themes.HighContrastOverride;
            themes.HighContrastOverride = contrast;
            var block = XDocument.Load(LadderFixture("Basic"));
            var parts = block.Descendants().First(e => e.Name.LocalName == "Parts");
            for (int index = 0; index <= TiaMcp.Logic.ModelContextProtocol.PlcProgramRenderer.MaxElements; index++)
                parts.Add(new XElement(parts.Name.Namespace + "Part", new XAttribute("Name", "Contact"), new XAttribute("UId", index + 1000)));
            block.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit").ElementAt(1).Descendants()
                .First(e => e.Name.LocalName == "Access" && (string?)e.Attribute("Scope") == "LocalVariable").SetAttributeValue("Scope", "GlobalVariable");
            var metadata = new TaskCompletionSource<List<TagInfo>>();
            try
            {
                using var page = OpenLadder(block.ToString(), 900, 520, tags: metadata.Task);
                var editor = page.Editor;
                var row = editor.FocusedBlock;
                var before = editor.Networks;
                Assert.True(before[0].DiagramUnavailable);
                Assert.True(before[1].NeedsTagMetadata);
                var broken = page.Networks[0];
                var toggle = LadderPage.Toggle(broken);
                string first = Loc.Current["Project.Network"] + " 1";
                Assert.Equal(first, before[0].NumberLabel);
                var peer = UIElementAutomationPeer.CreatePeerForElement(toggle)!;
                Assert.Equal(Loc.Current.T("Project.LadderCollapseNetwork", first), peer.GetName());
                Assert.Null(peer.GetPattern(PatternInterface.Toggle));
                var expander = (IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)!;
                Assert.Equal(ExpandCollapseState.Expanded, expander.ExpandCollapseState);
                Assert.Equal(Loc.Current.T("Project.LadderCollapseNetwork", Loc.Current["Project.Network"] + " 2"),
                    AutomationProperties.GetName(LadderPage.Toggle(page.Networks[1])));
                Assert.Equal(Visibility.Collapsed, LadderPage.Part(broken, "NetworkIssue").Visibility);
                toggle.Focus();
                WpfContext.PressSpace(toggle);
                page.Settle();
                Assert.True(toggle.IsKeyboardFocused);
                Assert.Equal(ExpandCollapseState.Collapsed, expander.ExpandCollapseState);
                Assert.Equal(Loc.Current.T("Project.LadderExpandNetwork", first), peer.GetName());
                Assert.Equal(Visibility.Collapsed, LadderPage.Part(broken, "NetworkBody").Visibility);
                var issue = (TextBlock)LadderPage.Part(broken, "NetworkIssue");
                Assert.True(issue.IsVisible);
                Assert.Equal(Loc.Current["Project.LadderNetworkIssue"], issue.Text);
                Assert.Same(page.Blocks.FindResource("Primer.warn"), issue.Foreground);
                Assert.True(DesktopCapture.Descendants<TextBlock>(broken)
                    .Single(t => string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)) == first).IsVisible);
                ((IExpandCollapseProvider)UIElementAutomationPeer.CreatePeerForElement(LadderPage.Toggle(page.Networks[2]))!
                    .GetPattern(PatternInterface.ExpandCollapse)!).Collapse();
                UnifiedDesktopTests.ClickControl(page.Blocks.ZoomInButton);
                UnifiedDesktopTests.ClickControl(page.Blocks.ZoomInButton);
                page.Settle();
                var panel = page.Blocks.LadderPanel;
                panel.ScrollToVerticalOffset(page.Networks[3].TranslatePoint(new Point(), panel).Y + panel.VerticalOffset);
                page.Settle();
                double offset = panel.VerticalOffset;
                Assert.True(offset > 0);
                panel.Focus();
                var current = page.Networks.ToList().IndexOf(page.View.CurrentNetwork()!);
                Assert.Equal(3, current);

                metadata.SetResult([new TagInfo { Name = "A", LogicalAddress = "%M0.0" }]);
                WpfContext.Complete(page.Reading!);
                page.Settle();
                Assert.NotSame(before, editor.Networks);
                Assert.Same(row, editor.FocusedBlock);
                void Kept()
                {
                    Assert.Equal(new[] { true, false, true }, page.Networks.Take(3).Select(n => LadderPage.Toggle(n).IsChecked == true));
                    Assert.Equal(Visibility.Collapsed, LadderPage.Part(page.Networks[2], "NetworkBody").Visibility);
                    Assert.True(LadderPage.Part(page.Networks[0], "NetworkIssue").IsVisible);
                    Assert.All(page.Diagrams, d => Assert.Equal(1.25, d.Scale));
                    Near(offset, panel.VerticalOffset);
                    Assert.Equal(current, page.Networks.ToList().IndexOf(page.View.CurrentNetwork()!));
                }
                Kept();
                UnifiedDesktopTests.ClickControl(page.Blocks.XmlTab);
                page.Settle();
                Assert.Equal(Visibility.Collapsed, page.Blocks.GraphicActions.Visibility);
                UnifiedDesktopTests.ClickControl(page.Blocks.VisualTab);
                page.Settle();
                Assert.Equal(Visibility.Visible, page.Blocks.GraphicActions.Visibility);
                Kept();

                editor.FocusedBlock = editor.Blocks.Single(r => r.Name == "Other");
                Assert.Equal((false, 1.0), (page.View.FitWidth, page.View.Zoom));
                Assert.DoesNotContain(before, page.View.IsCollapsed);
                editor.FocusedBlock = row;
                WpfContext.Complete(editor.ReadFocusedBlockAsync());
                page.Settle();
                Assert.All(page.Networks, n => Assert.False(LadderPage.Toggle(n).IsChecked));
                Assert.All(page.Diagrams, d => Assert.Equal(1, d.Scale));
                Assert.Equal("100%", page.Blocks.ZoomLevel.Text);
            }
            finally { themes.HighContrastOverride = previous; }
        });
    }

    [Fact]
    public void Graphic_shortcuts_follow_the_keyboard_only_in_the_graphic_mode()
    {
        wpf.Run(() =>
        {
            using var page = OpenLadder(File.ReadAllText(LadderFixture("BranchShapes")), 900);
            var panel = page.Blocks.LadderPanel;
            void Press(Key key, bool shift = false) => WpfContext.WithControlPressed(() => panel.RaiseEvent(
                new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel), 0, key) { RoutedEvent = Keyboard.KeyDownEvent }), shift);
            Press(Key.OemPlus);
            Press(Key.Add);
            Press(Key.OemPlus, shift: true);
            page.Settle();
            Assert.Equal(1.5, page.View.Zoom);
            Press(Key.OemMinus);
            Press(Key.OemMinus);
            page.Settle();
            Assert.Equal(1.1, page.View.Zoom);
            Press(Key.D0);
            page.Settle();
            Assert.Equal(1, page.View.Zoom);
            Assert.All(page.Diagrams, d => Assert.Equal(1, d.Scale));
            Press(Key.W, shift: true);
            page.Settle();
            Assert.True(page.View.FitWidth);
            Press(Key.D0);
            page.Settle();
            Assert.False(page.View.FitWidth);
            foreach (var button in new ButtonBase[] { page.Blocks.ZoomOutButton, page.Blocks.ZoomInButton, page.Blocks.FitWidthButton,
                page.Blocks.ActualSizeButton })
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetAcceleratorKey(button)));
                Assert.Contains(AutomationProperties.GetAcceleratorKey(button), (string)button.ToolTip);
            }
            UnifiedDesktopTests.ClickControl(page.Blocks.XmlTab);
            page.Settle();
            Press(Key.OemPlus);
            page.Settle();
            Assert.Equal(1, page.View.Zoom);
            Assert.False(LadderViewport.ZoomInCommand.CanExecute(null, panel));
        });
    }

    // The options sheet sits over the ladder inside the same view; its text fields keep Ctrl+- and Ctrl+0 to themselves.
    [Fact]
    public void Zoom_shortcuts_typed_in_an_options_field_leave_the_ladder_alone()
    {
        wpf.Run(() =>
        {
            using var page = OpenLadder(File.ReadAllText(LadderFixture("BranchShapes")), 900);
            UnifiedDesktopTests.ClickControl(page.Blocks.ZoomInButton);
            UnifiedDesktopTests.ClickControl(page.Blocks.ZoomInButton);
            page.Settle();
            Assert.Equal(1.25, page.View.Zoom);
            page.Blocks.Options.Show("Export");
            page.Settle();
            var field = (TextBox)page.Blocks.Options.FindName("ControlOutputDirectory");
            Assert.True(field.IsVisible);
            Assert.True(field.Focus());
            foreach (var (key, shift) in new[] { (Key.OemMinus, false), (Key.D0, false), (Key.W, true), (Key.OemPlus, false) })
                WpfContext.WithControlPressed(() => field.RaiseEvent(
                    new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(field), 0, key) { RoutedEvent = Keyboard.KeyDownEvent }), shift);
            page.Settle();
            Assert.Equal((false, 1.25), (page.View.FitWidth, page.View.Zoom));
            Assert.All(page.Diagrams, d => Assert.Equal(1.25, d.Scale));
        });
    }

    [Fact]
    public void A_summary_without_drawings_can_still_collapse_but_has_no_zoom_commands()
    {
        wpf.Run(() =>
        {
            using var page = OpenLadder(File.ReadAllText(LadderFixture("Basic")), 900, read: false);
            page.Client.NetworkSource = null;
            WpfContext.Complete(page.Editor.ReadFocusedBlockAsync());
            page.Settle();
            Assert.NotEmpty(page.Editor.Networks);
            Assert.DoesNotContain(page.Editor.Networks, n => n.HasDiagram);
            Assert.Empty(page.Diagrams);
            Assert.All(new ButtonBase[] { page.Blocks.ZoomOutButton, page.Blocks.ZoomInButton, page.Blocks.FitWidthButton,
                page.Blocks.ActualSizeButton }, button => Assert.False(button.IsEnabled));
            var network = page.Networks[0];
            UnifiedDesktopTests.ClickControl(LadderPage.Toggle(network));
            page.Settle();
            Assert.Equal(Visibility.Collapsed, LadderPage.Part(network, "NetworkBody").Visibility);
            Assert.True(page.View.IsCollapsed(page.Editor.Networks[0]));
        });
    }
}
