using System;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed partial class PlcProgramRendererLayoutTests
    {
        private const string Conveyor = Fixtures + "Conveyor53.xml";
        private const string LongerOccupied = Fixtures + "LongerOccupied.xml";

        private static XElement CallBox(XElement svg, string instance)
            => Assert.Single(Kind(svg, "instance"), e => e.Value == instance).Parent!;

        [Theory]
        [InlineData(Conveyor)]
        [InlineData(LongerOccupied)]
        public void Unequal_pin_counts_preserve_both_call_interfaces_and_the_three_output_branches(string fixture)
        {
            var svg = Assert.Single(Page(fixture));
            var xml = XDocument.Load(Absolute(fixture));
            foreach (var call in xml.Descendants().Where(e => e.Name.LocalName == "Call"))
            {
                var node = Assert.Single(svg.Descendants(), e => (string?)e.Attribute("data-uid") == (string)call.Attribute("UId")!);
                var parameters = call.Descendants().Where(e => e.Name.LocalName == "Parameter").ToArray();
                int[] CheckSide(string section, string anchor, string enable)
                {
                    var expected = parameters.Where(p => (string?)p.Attribute("Section") == section)
                        .Select(p => (string)p.Attribute("Name")!).Prepend(enable);
                    var actual = Kind(node, "pin-name").Where(p => (string?)p.Attribute("text-anchor") == anchor)
                        .OrderBy(p => (int)p.Attribute("y")!).ToArray();
                    Assert.Equal(expected, actual.Select(p => p.Value));
                    var rows = actual.Select(p => (int)p.Attribute("y")!).ToArray();
                    string opposite = anchor == "start" ? "end" : "start";
                    var values = Kind(node, "pin-value").Where(p => (string?)p.Attribute("text-anchor") == opposite);
                    Assert.Equal(rows.Skip(1), values.Select(p => (int)p.Attribute("y")!).Order());
                    return rows;
                }
                var left = CheckSide("Input", "start", "EN");
                var right = CheckSide("Output", "end", "ENO");
                Assert.All(left.Zip(right), row => Assert.Equal(row.First, row.Second));
            }
            Assert.Equal(53, Kind(svg, "pin-value").Count());
            Assert.Equal(2, Kind(svg, "coil").Count());
            Assert.Single(Kind(svg, "coil-set"));
            Assert.Equal(new[]
            {
                "10.in|left rail", "10.out|11.in|12.in", "11.out|12.out|20.en", "20.eno|30.en",
                "30.eno|40.in|41.in|44.in|45.in", "40.out|right rail", "41.out|42.in", "42.out|43.in",
                "43.out|right rail", "44.out|45.out|47.in", "47.out|right rail"
            }, Connections(svg, fixture));
            AssertClear(svg, fixture);
        }

        [Theory]
        [InlineData(Conveyor)]
        [InlineData(LongerOccupied)]
        public void Wrapped_values_are_centred_on_their_pins_and_clear_the_bottom_of_each_call(string fixture)
        {
            var svg = Assert.Single(Page(fixture));
            Assert.True(XNode.DeepEquals(svg, Assert.Single(Atlas(fixture))));
            foreach (var instance in new[] { "#InfeedCheck", "#OutfeedCheck" })
            {
                var call = CallBox(svg, instance);
                var box = Assert.Single(Kind(call, "box"));
                int bottom = (int)box.Attribute("y")! + (int)box.Attribute("height")!;
                foreach (var value in Kind(call, "pin-value"))
                {
                    var lines = PositionedLines(value).ToArray();
                    Assert.True(lines.Last().Baseline + 3 < bottom, $"{fixture}: {value.Value} crosses {instance} bottom");
                    Assert.Equal(2 * (int)value.Attribute("y")!, lines.First().Baseline + lines.Last().Baseline);
                }
            }
            AssertLabels(svg, fixture);
        }

        [Fact]
        public void Lengthening_one_operand_only_grows_its_own_row()
        {
            var original = Assert.Single(Page(Conveyor));
            var longer = Assert.Single(Page(LongerOccupied));
            var first = CallBox(original, "#InfeedCheck");
            var second = CallBox(longer, "#InfeedCheck");

            static int Height(XElement call) => (int)Assert.Single(Kind(call, "box")).Attribute("height")!;
            static int Row(XElement call, string name)
                => (int)Assert.Single(Kind(call, "pin-name"), p => p.Value == name).Attribute("y")!;
            static int LinesAtInput(XElement call) => Lines(Assert.Single(Kind(call, "pin-value"),
                p => p.Value.EndsWith(".ProductDetected", StringComparison.Ordinal))).Length;

            int addedLines = LinesAtInput(second) - LinesAtInput(first);
            Assert.Equal(2, addedLines);
            Assert.Equal(addedLines * 16, Height(second) - Height(first));
            Assert.Equal(Row(first, "EN"), Row(second, "EN"));
            Assert.Equal(28, Row(first, "ZoneId") - Row(first, "Reset"));
            Assert.Equal(addedLines * 8, Row(second, "Occupied") - Row(first, "Occupied"));
            foreach (var name in Kind(first, "pin-name").Select(p => p.Value).Except(new[] { "EN", "ENO", "Occupied", "Ready" }))
                Assert.Equal(addedLines * 16, Row(second, name) - Row(first, name));
            Assert.Equal(Height(CallBox(original, "#OutfeedCheck")), Height(CallBox(longer, "#OutfeedCheck")));
        }
    }
}
