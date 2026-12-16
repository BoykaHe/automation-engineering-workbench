using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    /// <summary>
    /// Geometry of the labels beside the right rail. The project page draws the element of
    /// <see cref="PlcProgramRenderer.RenderLadderNetwork(XElement, ISet{string})"/>, the atlas embeds the same drawing in HTML.
    /// </summary>
    public sealed partial class PlcProgramRendererLayoutTests
    {
        private const string Fixtures = "tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/";
        private const string Terminal = Fixtures + "ReceiveTerminal.xml";

        private sealed record Box(string Kind, string Text, int Left, int Top, int Right, int Bottom)
        {
            internal bool Overlaps(Box other) => Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;
        }

        private static string Absolute(string relative)
        {
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (repository != null && !File.Exists(Path.Combine(repository.FullName, "eng/msbuild/Version.props"))) repository = repository.Parent;
            Assert.NotNull(repository);
            return Path.GetFullPath(Path.Combine(repository!.FullName, relative));
        }

        private static XElement[] Page(string relative) => XDocument.Load(Absolute(relative)).Descendants().Where(e => e.Name.LocalName == "FlgNet")
            .Where(e => e.Descendants().Any(p => p.Name.LocalName is "Part" or "Call"))
            .Select(e => PlcProgramRenderer.RenderLadderNetwork(e, new HashSet<string>())).ToArray();

        private static XElement[] Atlas(string relative) => Regex.Matches(AtlasHtml(Absolute(relative)), "<svg\\b.*?</svg>", RegexOptions.Singleline)
            .Cast<Match>().Select(m => XElement.Parse(m.Value)).ToArray();

        private static string AtlasHtml(string input)
        {
            string output = Path.Combine(Path.GetTempPath(), "plc-layout-" + Guid.NewGuid().ToString("N") + ".html");
            try
            {
                var result = PlcProgramRenderer.Write(input, output, true, "16");
                Assert.True(result.Ok, result.Error?.Message);
                return File.ReadAllText(output);
            }
            finally { File.Delete(output); }
        }

        private static IEnumerable<XElement> Kind(XElement svg, string kind) => svg.Descendants().Where(e => (string?)e.Attribute("class") == kind);
        private static string[] Lines(XElement text) => text.HasElements ? text.Elements().Select(e => e.Value).ToArray() : new[] { text.Value };

        private static (int left, int right) Rails(XElement svg)
        {
            var rails = Kind(svg, "power-rail").Select(e => int.Parse(((string)e.Attribute("d")!).Split(' ')[1])).OrderBy(x => x).ToArray();
            Assert.Equal(2, rails.Length);
            return (rails[0], rails[1]);
        }

        private static IEnumerable<(string Text, int Baseline)> PositionedLines(XElement text)
        {
            int y = (int)text.Attribute("y")!;
            if (!text.HasElements) yield return (text.Value, y);
            foreach (var span in text.Elements())
            {
                y += (int)span.Attribute("dy")!;
                yield return (span.Value, y);
            }
        }

        // One box per drawn text line, at the 7 units per Latin character the layout reserves.
        private static Box[] Labels(XElement svg) => svg.Descendants().Where(e => e.Name.LocalName == "text").SelectMany(text =>
        {
            int x = (int)text.Attribute("x")!;
            return PositionedLines(text).Select(line =>
            {
                int width = line.Text.Sum(c => c <= 255 ? 7 : 14);
                int left = (string?)text.Attribute("text-anchor") switch { "end" => x - width, "middle" => x - width / 2, _ => x };
                return new Box((string)text.Attribute("class")!, line.Text, left, line.Baseline - 9, left + width, line.Baseline + 3);
            });
        }).ToArray();

        // Wires and branches as boxes of no thickness; a label that merely touches one does not overlap it.
        private static Box[] Conductors(XElement svg) => svg.Elements().Where(e => (string?)e.Attribute("class") is "wire" or "branch").Select(e =>
        {
            var m = Regex.Match((string)e.Attribute("d")!, @"^M (-?\d+) (-?\d+) ([HV]) (-?\d+)$");
            Assert.True(m.Success);
            int x = int.Parse(m.Groups[1].Value), y = int.Parse(m.Groups[2].Value), to = int.Parse(m.Groups[4].Value);
            return m.Groups[3].Value == "H" ? new Box("wire", "", Math.Min(x, to), y, Math.Max(x, to), y)
                : new Box("branch", "", x, Math.Min(y, to), x, Math.Max(y, to));
        }).ToArray();

        private static void AssertLabels(XElement svg, string where)
        {
            var (left, right) = Rails(svg);
            var view = ((string)svg.Attribute("viewBox")!).Split(' ').Select(int.Parse).ToArray();
            Assert.Equal(right, view[2]);
            Assert.Equal(right, (int)svg.Attribute("width")!);
            var labels = Labels(svg);
            foreach (var label in labels)
                Assert.True(label.Left > left && label.Right < right, $"{where}: {label} is not between the rails {left} and {right}");
            for (int i = 0; i < labels.Length; i++)
                for (int j = i + 1; j < labels.Length; j++)
                    Assert.False(labels[i].Overlaps(labels[j]), $"{where}: {labels[i]} overlaps {labels[j]}");
            foreach (var conductor in Conductors(svg))
                foreach (var label in labels)
                    Assert.False(label.Overlaps(conductor), $"{where}: {label} overlaps {conductor}");
            // A value or mark starts five units beyond the end of its own pin.
            var ends = Kind(svg, "pin").Select(e => ((string)e.Attribute("d")!).Split(' '))
                .Select(d => (x: int.Parse(d[4]), y: int.Parse(d[2]))).ToArray();
            foreach (var text in Kind(svg, "pin-value").Concat(Kind(svg, "pin-open")))
            {
                int side = (string?)text.Attribute("text-anchor") == "end" ? -5 : 5;
                Assert.Contains(((int)text.Attribute("x")! - side, (int)text.Attribute("y")! - 4), ends);
            }
        }

        [Theory]
        [InlineData(Terminal)]
        [InlineData(Fixtures + "ReceiveBranches.xml")]
        [InlineData(Fixtures + "Catalog/Primer.xml")]
        [InlineData(Fixtures + "Parts/BoxParts.xml")]
        [InlineData(Fixtures + "Parts/EdgeParts.xml")]
        [InlineData(Fixtures + "Parts/RoutingParts.xml")]
        [InlineData(Fixtures + "Parts/BranchShapes.xml")]
        [InlineData("content/templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FC_LAD.xml")]
        [InlineData("content/templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FC_LAD_v2.xml")]
        [InlineData("content/templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FC_LAD_v3.xml")]
        [InlineData("content/templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FB_LAD_v3.xml")]
        public void Every_label_lies_between_the_rails_beside_its_pin_and_clear_of_labels_and_wires(string relative)
        {
            foreach (var (name, drawings) in new[] { ("page", Page(relative)), ("atlas", Atlas(relative)) })
            {
                Assert.NotEmpty(drawings);
                for (int i = 0; i < drawings.Length; i++) AssertLabels(drawings[i], $"{relative} {name} N{i + 1}");
            }
        }

        [Fact]
        public void Terminal_receive_box_keeps_its_enable_line_and_branch_structure_beside_long_labels()
        {
            var drawings = Page(Terminal);
            Assert.Equal(4, drawings.Length);
            foreach (var svg in drawings)
            {
                var receive = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == "10");
                var box = receive.Elements().Single(e => (string?)e.Attribute("class") == "box");
                int right = (int)box.Attribute("x")! + (int)box.Attribute("width")!;
                int y = (int)receive.Elements().Single(e => (string?)e.Attribute("class") == "pin-name" && e.Value == "ENO").Attribute("y")! - 4;
                Assert.Single(Kind(svg, "wire"), e => (string?)e.Attribute("d") == $"M {right} {y} H {Rails(svg).right}");
            }
            Assert.Equal(640, Rails(drawings[0]).right);
            var branch = Assert.Single(Kind(drawings[2], "branch"));
            var coil = drawings[2].Descendants().Single(e => (string?)e.Attribute("data-uid") == "11");
            string symbol = (string)coil.Elements().Single(e => (string?)e.Attribute("class") == "symbol").Attribute("d")!;
            var leads = Regex.Matches(symbol, @"M (-?\d+) (-?\d+) H (-?\d+)");
            string coilY = leads[0].Groups[2].Value;
            Assert.EndsWith(" V " + coilY, (string)branch.Attribute("d")!, StringComparison.Ordinal);
            Assert.Contains(Kind(drawings[2], "wire"), e => (string?)e.Attribute("d") == $"M {leads[1].Groups[3].Value} {coilY} H {Rails(drawings[2]).right}");
        }

        [Fact]
        public void A_rung_that_does_not_fit_widens_the_drawing_for_horizontal_scrolling()
        {
            // Two contacts, a MOVE and the receive box with their labels need more than the 640-unit canvas.
            var network = XDocument.Load(Absolute(Terminal)).Descendants().Where(e => e.Name.LocalName == "FlgNet").ElementAt(3);
            var svg = PlcProgramRenderer.RenderLadderNetwork(network, new HashSet<string>());
            int width = Rails(svg).right;
            Assert.True(width > 640);
            Assert.Equal($"width:{width}px;max-width:none", (string?)svg.Attribute("style"));
        }

        [Fact]
        public void Unconnected_data_pins_carry_a_mark_with_a_tooltip_and_never_a_value()
        {
            string[] Marked(XElement svg) => Kind(svg, "pin-open").Select(mark =>
            {
                Assert.Equal("×", mark.Value);
                int right = (string?)mark.Attribute("text-anchor") == "start" ? 1 : -1;
                var node = mark.Ancestors().Single(e => e.Attribute("data-uid") != null);
                string pin = node.Elements().Single(e => (string?)e.Attribute("class") == "pin-name"
                    && (string?)e.Attribute("y") == (string?)mark.Attribute("y")
                    && Math.Sign((int)mark.Attribute("x")! - (int)e.Attribute("x")!) == right
                    && (string?)e.Attribute("text-anchor") == (right > 0 ? "end" : "start")).Value;
                Assert.Equal(pin + ": not connected", mark.Parent!.Elements().Single(e => e.Name.LocalName == "title").Value);
                return pin;
            }).ToArray();
            foreach (var drawings in new[] { Page(Terminal), Atlas(Terminal) })
            {
                // NDR, ERROR and STATUS end in an open connector, LENGTH has no wire in the export.
                Assert.Equal(new[] { "NDR", "ERROR", "STATUS", "LENGTH" }, Marked(drawings[0]));
                Assert.Empty(Marked(drawings[1]));
                Assert.Empty(Marked(drawings[2]));
                Assert.Equal(new[] { "PORT" }, Marked(drawings[3]));
                Assert.All(drawings, svg => Assert.DoesNotContain(svg.Descendants(), e => e.Value == "..."));
                Assert.All(drawings, svg => Assert.Empty(Kind(svg, "open-pin")));
            }
        }

        [Fact]
        public void The_atlas_explains_its_pin_marks_only_where_it_draws_them()
        {
            string[] Legends(string html) => Regex.Matches(html, "<p class=\"scope legend\">(.*?)</p>").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
            string html = AtlasHtml(Absolute(Terminal));
            Assert.Equal(new[] { "× pin not connected" }, Legends(html));
            Assert.True(html.IndexOf("scope legend", StringComparison.Ordinal) < html.IndexOf("<svg", StringComparison.Ordinal));
            Assert.Empty(Legends(AtlasHtml(Absolute(Fixtures + "Parts/BranchShapes.xml"))));

            // Without the Access of PORT in the first network the operand is named as unresolved, not as unconnected.
            string input = Path.Combine(Path.GetTempPath(), "plc-layout-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                var block = XDocument.Load(Absolute(Terminal));
                block.Descendants().First(e => e.Name.LocalName == "Access" && (string?)e.Attribute("UId") == "22").Remove();
                block.Save(input);
                html = AtlasHtml(input);
            }
            finally { File.Delete(input); }
            Assert.Equal(new[] { "× pin not connected · ? operand could not be resolved" }, Legends(html));
            Assert.Contains("<title>PORT: operand could not be resolved</title>", html);
        }

        [Fact]
        public void Labels_break_after_a_separator_or_before_an_address_and_keep_their_text()
        {
            string[] Operand(string name)
            {
                var flg = new XElement("FlgNet", new XElement("Parts",
                    new XElement("Access", new XAttribute("Scope", "GlobalConstant"), new XAttribute("UId", 1),
                        new XElement("Constant", new XAttribute("Name", name))),
                    new XElement("Part", new XAttribute("Name", "Move"), new XAttribute("UId", 2))), new XElement("Wires",
                    new XElement("Wire", new XElement("IdentCon", new XAttribute("UId", 1)),
                        new XElement("NameCon", new XAttribute("UId", 2), new XAttribute("Name", "in")))));
                return Lines(Assert.Single(Kind(PlcProgramRenderer.RenderLadderNetwork(flg, new HashSet<string>()), "pin-value")));
            }
            var receive = Page(Terminal)[0];
            Assert.Equal(new[] { "\"Data\".RecBuffer_", "Char" },
                Lines(Kind(receive, "pin-value").Single(e => e.Value.StartsWith("\"Data\"", StringComparison.Ordinal))));
            foreach (string name in new[] { "Data.RecBuffer_Char", "SerialReceiveBufferCharacters", "Receive Port %ID1234567", "Exactly_18_letters",
                "A_VeryLongNameWithoutBreaks" })
            {
                var lines = Operand(name);
                Assert.Equal(name, string.Concat(lines).Trim('"'));
                Assert.All(lines, line => Assert.InRange(line.Length, 1, 18));
            }
            // Without a separator in reach the line breaks at the full width, as before.
            Assert.Equal(18, Operand("SerialReceiveBufferCharacters")[0].Length);
            Assert.EndsWith("Port ", Operand("Receive Port %ID1234567")[0], StringComparison.Ordinal);
        }
    }
}
