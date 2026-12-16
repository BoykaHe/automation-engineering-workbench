using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using Xunit;

namespace TiaOpenness.Gui.Tests;

public sealed partial class ProjectPageInteractionTests
{
    [Fact]
    public void Project_page_draws_parallel_contacts_comparison_and_move_from_the_export()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "content", "templates", "mcp-full-e2e-verify", "plc", "blocks", "MCPVerify_FC_LAD.xml");
        var networks = ProjectLadderNetwork.FromXml(File.ReadAllText(file));
        wpf.Run(() =>
        {
            var panel = new ProjectLadderDiagram { DataContext = networks[1] };
            panel.Measure(new Size(400, 250));
            panel.Arrange(new Rect(panel.DesiredSize));
            string[] Labels() => panel.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains("#OUT_OR", Labels());
            Assert.Contains("#A", Labels());
            Assert.Contains("#B", Labels());
            Assert.Contains(networks[1].Diagram!.Descendants(), e => (string?)e.Attribute("class") == "branch");
            panel.DataContext = networks[4];
            Assert.Contains(">", Labels());
            Assert.Contains("#OUT_GT", Labels());
            panel.DataContext = networks[5];
            Assert.Contains("MOVE", Labels());
            Assert.Contains("42", Labels());
            Assert.Contains("#DST", Labels());
            panel.DataContext = null;
            Assert.Empty(panel.Children);
        });
    }

    // Baseline for the ladder rendering plan: each review sample draws at its viewBox size, one WPF element per SVG
    // primitive or text line, with every label inside the panel, and late tag metadata changes no geometry.
    [Theory]
    [InlineData("content/templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FC_LAD.xml")]
    [InlineData("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BranchShapes.xml")]
    [InlineData("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Parts/BoxParts.xml")]
    [InlineData("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/ReceiveBranches.xml")]
    [InlineData("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/Conveyor53.xml")]
    [InlineData("tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/LongerOccupied.xml")]
    public void Review_samples_draw_at_their_canvas_size_and_keep_geometry_when_metadata_arrives(string relative)
    {
        var block = XDocument.Load(Path.Combine(McpOperatorFixture.RepositoryRoot, relative));
        var networks = ProjectLadderNetwork.FromXml(block.ToString()).Where(n => n.HasDiagram).ToArray();
        Assert.NotEmpty(networks);
        var tagged = ProjectLadderNetwork.WithMetadata(networks, [new TagInfo { Name = "Gate", LogicalAddress = "%M1.3" }], (_, _, _) => "Input");
        wpf.Run(() =>
        {
            for (int index = 0; index < networks.Length; index++)
            {
                var svg = networks[index].Diagram!;
                var view = ((string)svg.Attribute("viewBox")!).Split(' ')
                    .Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                int primitives = svg.Descendants().Count(e => e.Name.LocalName is "path" or "rect" or "circle")
                    + svg.Descendants().Where(e => e.Name.LocalName == "text").Sum(e => Math.Max(1, e.Elements().Count(t => t.Name.LocalName == "tspan")));
                (Size, int, Rect[]) Draw(ProjectLadderNetwork network)
                {
                    var panel = new ProjectLadderDiagram { DataContext = network };
                    var size = new Size(panel.Width, panel.Height);
                    panel.Measure(size);
                    panel.Arrange(new Rect(size));
                    var labels = panel.Children.OfType<TextBlock>().Select(t => new Rect(VisualTreeHelper.GetOffset(t).X, VisualTreeHelper.GetOffset(t).Y,
                        t.ActualWidth, t.ActualHeight)).ToArray();
                    foreach (var label in labels)
                    {
                        Assert.InRange(label.Left, 0, size.Width - label.Width);
                        Assert.InRange(label.Top, 0, size.Height - label.Height);
                    }
                    Assert.Equal(1, panel.Scale);
                    return (size, panel.Children.Count, labels);
                }
                var before = Draw(networks[index]);
                Assert.Equal(new Size(view[2], view[3]), before.Item1);
                Assert.Equal(primitives, before.Item2);
                var after = Draw(tagged[index]);
                Assert.Equal((before.Item1, before.Item2), (after.Item1, after.Item2));
                Assert.Equal(before.Item3, after.Item3);
            }
        });
    }

    [Fact]
    public void Project_page_keeps_unrecognised_instructions_in_the_diagram_and_identifies_them()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests",
            "Fixtures", "PlcRender", "Parts", "BoxParts.xml");
        var networks = ProjectLadderNetwork.FromXml(File.ReadAllText(file));
        var unknown = Assert.Single(networks, n => n.GenericParts.Contains("VendorMystery"));
        Assert.True(unknown.HasDiagram);
        Assert.Contains(unknown.Diagram!.Descendants(), e => e.Name.LocalName == "text" && e.Value == "VendorMystery");
    }

    [Fact]
    public void Over_budget_network_keeps_its_summary_and_does_not_hide_the_next_diagram()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "content", "templates", "mcp-full-e2e-verify", "plc", "blocks", "MCPVerify_FC_LAD.xml");
        var block = XDocument.Load(file);
        var parts = block.Descendants().First(e => e.Name.LocalName == "Parts");
        for (int index = 0; index <= TiaMcp.Logic.ModelContextProtocol.PlcProgramRenderer.MaxElements; index++)
            parts.Add(new XElement(parts.Name.Namespace + "Part", new XAttribute("Name", "Contact"), new XAttribute("UId", index + 1000)));
        var networks = ProjectLadderNetwork.FromXml(block.ToString());
        Assert.True(networks[0].DiagramUnavailable);
        Assert.Null(networks[0].Diagram);
        Assert.Contains(networks[0].Rungs, r => r.Description.Contains("#OUT_AND"));
        Assert.All(networks[0].Rungs, r => Assert.True(r.IsText));
        Assert.True(networks[1].HasDiagram);
    }

    [Fact]
    public void Project_page_draws_the_receive_call_and_all_three_processing_paths()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests",
            "Fixtures", "PlcRender", "ReceiveBranches.xml");
        var networks = ProjectLadderNetwork.FromXml(File.ReadAllText(file));
        wpf.Run(() =>
        {
            var panel = new ProjectLadderDiagram { DataContext = networks[0] };
            Assert.Contains(panel.Children.OfType<TextBlock>(), t => t.Text == "RCV_PTP");
            panel.DataContext = networks[1];
            var bounds = new Size(panel.Width, panel.Height);
            panel.Measure(bounds);
            panel.Arrange(new Rect(bounds));
            var labels = panel.Children.OfType<TextBlock>().ToArray();
            var gate = Assert.Single(labels, t => t.Text == "#Gate");
            var moves = labels.Where(t => t.Text == "MOVE").OrderBy(t => VisualTreeHelper.GetOffset(t).Y).ToArray();
            Assert.Equal(2, moves.Length);
            var convert = Assert.Single(labels, t => t.Text == "Chars_TO_Strg");
            var strg = Assert.Single(labels, t => t.Text == "Strg");
            Assert.True(VisualTreeHelper.GetOffset(gate).X < VisualTreeHelper.GetOffset(moves[0]).X);
            Assert.True(VisualTreeHelper.GetOffset(moves[1]).Y < VisualTreeHelper.GetOffset(convert).Y);
            Assert.True(VisualTreeHelper.GetOffset(strg).X > VisualTreeHelper.GetOffset(convert).X);
            foreach (var label in labels)
            {
                var position = VisualTreeHelper.GetOffset(label);
                Assert.InRange(position.X, 0, panel.Width - label.ActualWidth);
                Assert.InRange(position.Y, 0, panel.Height - label.ActualHeight);
            }
            DesktopCapture.Save(panel, "project-ladder-receive-branches");
        });
    }

    [Fact]
    public void Project_page_keeps_terminal_labels_between_the_rails_and_names_unconnected_pins()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests",
            "Fixtures", "PlcRender", "ReceiveTerminal.xml");
        var networks = ProjectLadderNetwork.FromXml(File.ReadAllText(file));
        Assert.Equal(4, networks.Count);
        wpf.Run(() =>
        {
            var language = Loc.Current.Language;
            try
            {
                for (int index = 0; index < networks.Count; index++)
                {
                    var panel = new ProjectLadderDiagram { DataContext = networks[index] };
                    var bounds = new Size(panel.Width, panel.Height);
                    panel.Measure(bounds);
                    panel.Arrange(new Rect(bounds));
                    DesktopCapture.Save(panel, "project-ladder-receive-terminal-" + (index + 1));
                    var rails = networks[index].Diagram!.Elements().Where(e => (string?)e.Attribute("class") == "power-rail")
                        .Select(e => double.Parse(((string)e.Attribute("d")!).Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    foreach (var label in panel.Children.OfType<TextBlock>())
                    {
                        double left = VisualTreeHelper.GetOffset(label).X;
                        Assert.True(left > rails.Min() && left + label.ActualWidth < rails.Max(), $"N{index + 1} {label.Text}: {left} + {label.ActualWidth}");
                    }
                }
                var first = new ProjectLadderDiagram { DataContext = networks[0] };
                var marks = first.Children.OfType<TextBlock>().Where(t => t.Text == "×").ToArray();
                Assert.Equal(4, marks.Length);
                foreach (var (chosen, text) in new[] { (AppLanguage.English, ": not connected"), (AppLanguage.Chinese, "：未外接变量") })
                {
                    Loc.Current.Language = chosen;
                    var expected = new[] { "NDR", "ERROR", "STATUS", "LENGTH" }.Select(pin => pin + text).ToArray();
                    Assert.Equal(expected, marks.Select(mark => (string)mark.ToolTip));
                    Assert.Equal(expected, marks.Select(System.Windows.Automation.AutomationProperties.GetName));
                }
                // The full stroke of the right rail lies inside the scrolled extent.
                var rail = first.Children.OfType<System.Windows.Shapes.Path>().Select(p => p.Data.GetRenderBounds(new Pen(Brushes.Black, p.StrokeThickness)))
                    .Where(b => b.Height > first.Height - 40 && b.Width <= 2).MaxBy(b => b.Right);
                Assert.Equal(first.Width, rail.Right, 6);
            }
            finally { Loc.Current.Language = language; }
        });
    }

    [Theory]
    [InlineData(AppLanguage.English, "× pin not connected", "? operand could not be resolved")]
    [InlineData(AppLanguage.Chinese, "× 引脚未外接变量", "? 无法解析操作数")]
    public void Ladder_legend_explains_only_the_marks_that_the_block_shows(AppLanguage language, string open, string unresolved)
    {
        string fixtures = Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests", "Fixtures", "PlcRender");
        var missing = XDocument.Load(Path.Combine(fixtures, "ReceiveTerminal.xml"));
        missing.Descendants().First(e => e.Name.LocalName == "Access" && (string?)e.Attribute("UId") == "22").Remove();
        wpf.RunWithLanguage(language, () =>
        {
            string[] Legend(string xml)
            {
                using var page = OpenLadder(xml, 900);
                return page.Blocks.LadderLegend.Children.OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text).ToArray();
            }
            Assert.Equal([open], Legend(File.ReadAllText(Path.Combine(fixtures, "ReceiveTerminal.xml"))));
            Assert.Equal([open, unresolved], Legend(missing.ToString()));
            Assert.Empty(Legend(File.ReadAllText(Path.Combine(fixtures, "Parts", "BranchShapes.xml"))));
        });
    }

    [Fact]
    public void Project_page_shows_the_declared_pin_names_and_the_conversion_destination_type()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests",
            "Fixtures", "PlcRender", "ReceiveBranches.xml");
        var networks = ProjectLadderNetwork.FromXml(File.ReadAllText(file));
        string[] Texts(int network, string id, string kind) => networks[network].Diagram!.Descendants()
            .Single(e => (string?)e.Attribute("data-uid") == id).Elements()
            .Where(e => (string?)e.Attribute("class") == kind).Select(e => e.Value).OrderBy(v => v, System.StringComparer.Ordinal).ToArray();
        Assert.Contains("EN_R", Texts(0, "10", "pin-name"));
        Assert.Equal(new[] { "Chars", "Cnt", "EN", "ENO", "Strg", "pChars" }, Texts(1, "17", "pin-name"));
        Assert.Equal(new[] { "String" }, Texts(1, "17", "instruction-type"));
        wpf.Run(() =>
        {
            var panel = new ProjectLadderDiagram { DataContext = networks[1] };
            var labels = panel.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
            foreach (string text in new[] { "Chars", "pChars", "Cnt", "Strg", "String" }) Assert.Contains(text, labels);
            Assert.DoesNotContain("Variant → String", labels);
        });
    }

    [Fact]
    public void Diagram_resolves_a_global_contact_address_from_xml_without_needing_parsed_listing_elements()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests",
            "Fixtures", "PlcRender", "ReceiveBranches.xml");
        var block = XDocument.Load(file);
        Assert.DoesNotContain(ProjectLadderNetwork.FromXml(block.ToString(), []), n => n.NeedsTagMetadata);
        var gate = block.Descendants().Single(e => e.Name.LocalName == "Component" && (string?)e.Attribute("Name") == "Gate");
        gate.Ancestors().First(e => e.Name.LocalName == "Access").SetAttributeValue("Scope", "GlobalVariable");
        var networks = ProjectLadderNetwork.FromXml(block.ToString(), []);
        Assert.True(networks[1].NeedsTagMetadata);
        var tagged = ProjectLadderNetwork.WithMetadata(networks, [new TagInfo { Name = "Gate", LogicalAddress = "%M1.3" }], (_, _, _) => null);
        wpf.Run(() =>
        {
            var diagram = new ProjectLadderDiagram { DataContext = tagged[1] };
            Assert.Contains(diagram.Children.OfType<TextBlock>(), t => t.Text == "\"Gate\"" && (string?)t.ToolTip == "\"Gate\" · %M1.3");
        });
    }

    [Fact]
    public void Compact_cookbook_drawings_keep_every_label_inside_the_panel()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "content", "templates", "mcp-full-e2e-verify", "plc", "blocks", "MCPVerify_FC_LAD.xml");
        var networks = ProjectLadderNetwork.FromXml(File.ReadAllText(file)).Where(n => n.HasDiagram).ToArray();
        // The cookbook draws these on the 640-pixel canvas with their output annotations inside the right rail.
        Assert.All(networks, n => Assert.Equal("0 0 640 " + (string?)n.Diagram!.Attribute("height"), (string?)n.Diagram!.Attribute("viewBox")));
        wpf.Run(() =>
        {
            foreach (var network in networks)
            {
                var panel = new ProjectLadderDiagram { DataContext = network };
                var bounds = new Size(panel.Width, panel.Height);
                panel.Measure(bounds);
                panel.Arrange(new Rect(bounds));
                foreach (var label in panel.Children.OfType<TextBlock>())
                {
                    var position = VisualTreeHelper.GetOffset(label);
                    Assert.InRange(position.X, 0, panel.Width - label.ActualWidth);
                    Assert.InRange(position.Y, 0, panel.Height - label.ActualHeight);
                }
            }
        });
    }

    [Fact]
    public void Safety_ladder_networks_are_drawn_from_their_F_LAD_export()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "content", "templates", "mcp-full-e2e-verify", "plc", "blocks", "MCPVerify_FC_LAD.xml");
        var block = XDocument.Load(file);
        foreach (var language in block.Descendants().Where(e => e.Name.LocalName == "ProgrammingLanguage" && e.Value == "LAD"))
            language.Value = "F_LAD";
        var networks = ProjectLadderNetwork.FromXml(block.ToString());
        Assert.True(networks[1].HasDiagram);
        Assert.Equal("F_LAD", networks[1].Language);
        Assert.True(new BlockRow(new BlockInfo { Name = "Safety", ProgrammingLanguage = "F_LAD" }).HasLadderOrFbd);
        Assert.True(new BlockRow(new BlockInfo { Name = "Safety", ProgrammingLanguage = "F_FBD" }).HasLadderOrFbd);
    }

    [Fact]
    public void Blocks_over_the_atlas_network_budget_keep_their_listing()
    {
        string file = Path.Combine(McpOperatorFixture.RepositoryRoot, "content", "templates", "mcp-full-e2e-verify", "plc", "blocks", "MCPVerify_FC_LAD.xml");
        var block = XDocument.Load(file);
        var unit = block.Descendants().First(e => e.Name.LocalName == "SW.Blocks.CompileUnit");
        var units = block.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit").Count();
        for (int index = units; index <= TiaMcp.Logic.ModelContextProtocol.PlcProgramRenderer.MaxNetworks; index++)
            unit.AddAfterSelf(new XElement(unit));
        var networks = ProjectLadderNetwork.FromXml(block.ToString());
        Assert.Equal(TiaMcp.Logic.ModelContextProtocol.PlcProgramRenderer.MaxNetworks + 1, networks.Count);
        Assert.DoesNotContain(networks, n => n.HasDiagram);
        Assert.Contains(networks[0].Rungs, r => r.Description.Contains("#OUT_AND"));
    }
}
