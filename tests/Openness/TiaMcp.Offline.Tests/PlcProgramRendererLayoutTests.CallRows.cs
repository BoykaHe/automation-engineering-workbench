using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    /// <summary>Pin rows of block calls (issue #39): every row is as high as its own operands.</summary>
    public sealed partial class PlcProgramRendererLayoutTests
    {
        private const string CallRows = Fixtures + "CallRows.xml";
        private static readonly string[] CallIds = { "10", "11" };

        private sealed record CallPin(string Name, bool Output, int Y, string Value, int Lines, int FirstBaseline);

        // The fixture, or the fixture with two more member names in the operand of the first block's pin Occupied.
        private static XDocument CallRowsBlock(bool longer)
        {
            var block = XDocument.Load(Absolute(CallRows));
            if (longer)
            {
                var member = block.Descendants().Single(e => e.Name.LocalName == "Component" && (string?)e.Attribute("Name") == "EntrySide");
                member.AddAfterSelf(new XElement(member.Name, new XAttribute("Name", "UpperSensorPair")),
                    new XElement(member.Name, new XAttribute("Name", "FilteredSignal")));
            }
            return block;
        }

        private static XElement DrawCallRows(bool longer) => Draw(CallRowsBlock(longer).Descendants().Single(e => e.Name.LocalName == "FlgNet"));

        private static XElement CallBox(XElement svg, string id) => svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == id)
            .Elements().Single(e => (string?)e.Attribute("class") == "box");

        // The pins of one box from top to bottom, inputs first, each with the operand whose centre lies on the pin.
        private static CallPin[] CallPins(XElement svg, string id)
        {
            var node = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == id);
            var values = Kind(node, "pin-value").Select(text => (output: (string?)text.Attribute("text-anchor") == "start",
                first: (int)text.Attribute("y")!, lines: Lines(text), element: text)).ToList();
            Assert.All(values, v => Assert.Equal(v.element.Elements().Select((_, i) => i == 0 ? 0 : 16),
                v.element.Elements().Select(t => (int)t.Attribute("dy")!)));
            var pins = Kind(node, "pin-name").Select(label =>
            {
                bool output = (string?)label.Attribute("text-anchor") == "end";
                int y = (int)label.Attribute("y")! - 4;
                var own = values.Where(v => v.output == output && v.first - 4 + (v.lines.Length - 1) * 8 == y).ToArray();
                Assert.True(own.Length < 2);
                values.RemoveAll(own.Contains);
                return own.Length == 0 ? new CallPin(label.Value, output, y, "", 1, y + 4)
                    : new CallPin(label.Value, output, y, string.Concat(own[0].lines), own[0].lines.Length, own[0].first);
            }).OrderBy(p => p.Output).ThenBy(p => p.Y).ToArray();
            Assert.Empty(values);
            return pins;
        }

        private static void AssertRows(XElement svg, string id)
        {
            var pins = CallPins(svg, id);
            var rows = pins.GroupBy(p => p.Y).OrderBy(g => g.Key).Select(g => (y: g.Key, lines: g.Max(p => p.Lines))).ToArray();
            Assert.Equal(Math.Max(pins.Count(p => p.Output), pins.Count(p => !p.Output)), rows.Length);
            for (int i = 1; i < rows.Length; i++)
                Assert.Equal(28 + (rows[i - 1].lines - 1) * 8 + (rows[i].lines - 1) * 8, rows[i].y - rows[i - 1].y);
            var node = svg.Descendants().Single(e => (string?)e.Attribute("data-uid") == id);
            int divider = int.Parse(((string)Kind(node, "box-divider").Single().Attribute("d")!).Split(' ')[2]);
            var box = CallBox(svg, id);
            int bottom = (int)box.Attribute("y")! + (int)box.Attribute("height")!;
            Assert.All(pins, p => Assert.True(p.FirstBaseline - 9 > divider && p.FirstBaseline + (p.Lines - 1) * 16 + 3 < bottom,
                $"{id}.{p.Name} leaves the pin area {divider} to {bottom}"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Call_pin_rows_are_as_high_as_their_own_operands_and_keep_every_pin_and_wire(bool longer)
        {
            var block = CallRowsBlock(longer);
            string input = Path.Combine(Path.GetTempPath(), "plc-layout-" + Guid.NewGuid().ToString("N") + ".xml");
            string html;
            try { block.Save(input); html = AtlasHtml(input); }
            finally { File.Delete(input); }
            var svg = DrawCallRows(longer);
            int start = html.IndexOf("<svg", StringComparison.Ordinal), end = html.IndexOf("</svg>", StringComparison.Ordinal) + "</svg>".Length;
            Assert.Equal(svg.ToString(SaveOptions.DisableFormatting),
                XElement.Parse(html.Substring(start, end - start)).ToString(SaveOptions.DisableFormatting));

            AssertLabels(svg, "call rows", CallIds);
            AssertClear(svg, "call rows");
            Assert.Equal(new[] { "10.eno|11.en", "10.en|left rail", "11.eno|12.in|14.in|16.in", "12.out|13.in", "13.out|right rail", "14.out|15.in",
                "15.out|right rail", "16.out|right rail" }, Connections(svg, "call rows"));
            foreach (string id in CallIds)
            {
                AssertRows(svg, id);
                var parameters = block.Descendants().Single(e => e.Name.LocalName == "Call" && (string?)e.Attribute("UId") == id).Descendants()
                    .Where(e => e.Name.LocalName == "Parameter")
                    .Select(e => ((string)e.Attribute("Name")!, (string?)e.Attribute("Section") == "Output")).ToArray();
                Assert.Equal(new[] { ("EN", false) }.Concat(parameters.Where(p => !p.Item2)).Append(("ENO", true)).Concat(parameters.Where(p => p.Item2)),
                    CallPins(svg, id).Select(p => (p.Name, p.Output)));
            }
            var operands = CallIds.SelectMany(id => CallPins(svg, id)).Where(p => p.Value.Length > 0).ToArray();
            Assert.Equal(53, operands.Length);
            Assert.Equal(longer ? 7 : 6, operands.Max(p => p.Lines));
        }

        [Fact]
        public void A_longer_operand_raises_only_its_own_row_and_moves_what_follows()
        {
            XElement plain = DrawCallRows(false), longer = DrawCallRows(true);
            // With one common pitch these boxes were 1224 and 1630 high; the longer operand raised the first one to 1644.
            Assert.Equal(new[] { 646, 750 }, CallIds.Select(id => (int)CallBox(plain, id).Attribute("height")!));
            Assert.Equal(new[] { 678, 750 }, CallIds.Select(id => (int)CallBox(longer, id).Attribute("height")!));
            Assert.Equal((string?)plain.Attribute("width"), (string?)longer.Attribute("width"));
            CallPin[] before = CallPins(plain, "10"), after = CallPins(longer, "10");
            int changed = before.Single(p => p.Name == "Occupied").Y;
            Assert.Equal(before.Select(p => p.Y + (p.Y < changed ? 0 : p.Y == changed ? 16 : 32)), after.Select(p => p.Y));
            Assert.Equal(CallPins(plain, "11"), CallPins(longer, "11"));
        }

        [Fact]
        public void A_first_row_with_several_operand_lines_stays_below_the_header_and_on_its_enable_line()
        {
            // Without a wire at ENO the first output shares the row of EN; Q would otherwise continue to the rail through its operand.
            XElement Access(int id, params string[] names) => new("Access", new XAttribute("UId", id), new XAttribute("Scope", "GlobalVariable"),
                new XElement("Symbol", names.Select(n => new XElement("Component", new XAttribute("Name", n)))));
            var call = new XElement("Call", new XAttribute("UId", 2), new XElement("CallInfo", new XAttribute("Name", "FC_Check"),
                new XAttribute("BlockType", "FC"),
                new[] { ("Speed", "Input"), ("Q", "Output"), ("Done", "Output") }.Select(p =>
                    new XElement("Parameter", new XAttribute("Name", p.Item1), new XAttribute("Section", p.Item2), new XAttribute("Type", "Bool")))));
            XElement Operand(int access, string pin) => new("Wire", new XElement("IdentCon", new XAttribute("UId", access)),
                new XElement("NameCon", new XAttribute("UId", 2), new XAttribute("Name", pin)));
            foreach (int lines in new[] { 2, 3, 4 })
            {
                var names = new[] { "DB_LineStations", "EntryLightBarrier", "BeamInterrupted", "FilteredSignal" }.Take(lines).ToArray();
                var svg = Draw(Network(new[] { Access(50, names), Access(51, "Short"), Part(1, "Contact"), call, Part(3, "Coil") },
                    Wire("rail", "1.in"), Wire("1.out", "2.en", "3.in"), Operand(50, "Q"), Operand(51, "Done"), Operand(51, "Speed")));
                AssertLabels(svg, lines + " lines", new[] { "2" });
                AssertClear(svg, lines + " lines");
                AssertRows(svg, "2");
                Assert.Equal(lines, CallPins(svg, "2").Single(p => p.Name == "Q").Lines);
                Assert.Equal(new[] { "1.in|left rail", "1.out|2.en|3.in", "3.out|right rail" }, Connections(svg, lines + " lines"));
            }
        }
    }
}
