using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed partial class PlcProgramRendererLayoutTests
    {
        // Three paths join before a common interlock. The bottom path starts on the middle one.
        private static XElement NestedPaths(string label, bool timer)
        {
            var tag = new XElement("Access", new XAttribute("UId", 50), new XAttribute("Scope", "LocalVariable"),
                new XElement("Symbol", new XElement("Component", new XAttribute("Name", label))));
            var operand = new XElement("Wire", new XElement("IdentCon", new XAttribute("UId", 50)),
                new XElement("NameCon", new XAttribute("UId", 5), new XAttribute("Name", "operand")));
            return Network(new[] { tag, Part(1, "Contact"), Part(2, timer ? "TON" : "Contact"), Part(3, "Contact"),
                    Part(4, "Contact"), Part(5, "Contact"), Part(6, "O"), Part(7, "Contact"), Part(8, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", timer ? "2.IN" : "2.in", "3.in"), Wire("3.out", "4.in", "5.in"),
                Wire(timer ? "2.Q" : "2.out", "6.in1"), Wire("4.out", "6.in2"), Wire("5.out", "6.in3"),
                Wire("6.out", "7.in"), Wire("7.out", "8.in"), operand);
        }

        [Fact]
        public void Nested_legs_with_a_shared_join_keep_two_crossed_call_outputs_distinct()
        {
            var network = Network(new[] { Part(1, "Contact"), Part(2, "Contact"), Part(3, "Contact"), Part(4, "Contact"),
                    Part(5, "Contact"), Part(6, "Contact"), Part(7, "Contact"), Part(8, "O"), Part(9, "Contact"),
                    Block(10, 0, 2), Block(11, 2, 0), Part(12, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.in", "3.in"), Wire("2.out", "4.in", "5.in"), Wire("3.out", "7.in", "6.in"),
                Wire("4.out", "8.in1"), Wire("5.out", "8.in2"), Wire("7.out", "8.in3"), Wire("6.out", "8.in4"),
                Wire("8.out", "9.in"), Wire("9.out", "10.en"), Wire("10.eno", "11.en"),
                Wire("10.Q1", "11.I2"), Wire("10.Q2", "11.I1"), Wire("11.eno", "12.in"));
            AssertMergedWires(network, "nested contacts and crossed call pins");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Nested_contact_rows_follow_label_height_and_keep_one_join(bool timer)
        {
            int Gap(string label)
            {
                var svg = Draw(NestedPaths(label, timer));
                Assert.Equal(new[] { "1.in|left rail", "1.out|2.in|3.in", (timer ? "2.q" : "2.out") + "|4.out|5.out|7.in",
                    "3.out|4.in|5.in", "7.out|8.in", "8.out|right rail" }, Connections(svg, label));
                AssertClear(svg, label);
                AssertLabels(svg, label);
                var pins = Terminals(svg);
                int Y(string name) => pins.Single(p => p.Value == name).Key.y;
                var join = Lines(svg, "branch").Single(l => l.y == Y("2.in") && l.to == Y("5.in"));
                Assert.Equal(3, Kind(svg, "junction").Count(e => (int)e.Attribute("cx")! == join.x));
                Assert.True(Y("4.in") > Y("2.in"));
                if (timer)
                {
                    var box = Kind(svg, "box").Single();
                    Assert.True(Y("4.in") > (int)box.Attribute("y")! + (int)box.Attribute("height")!);
                }
                return Y("5.in") - Y("4.in");
            }

            int shortGap = Gap("Permit");
            int wrappedGap = Gap("StartPermittedWithAReallyLongInterlockName");
            Assert.InRange(shortGap, 60, 90);
            Assert.True(wrappedGap > shortGap);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_wrapped_contact_comment_only_expands_the_gap_below_its_row(bool negated)
        {
            const string note = "二号缓存位空闲并收到下游接收许可后，允许本批物料转入该缓存位";
            (int above, int below, int last) Gaps(string comment, bool secondComment = false)
            {
                var lane = Part(4, "Contact");
                if (negated) lane.Add(new XElement("Negated", new XAttribute("Name", "operand")));
                if (comment.Length > 0) lane.Add(new XElement("Comment", new XElement("Text", comment)));
                var enable = Part(3, "Contact");
                if (secondComment) enable.Add(new XElement("Comment", new XElement("Text", "允许缓存")));
                var tag = new XElement("Access", new XAttribute("UId", 50), new XAttribute("Scope", "LocalVariable"),
                    new XElement("Symbol", new XElement("Component", new XAttribute("Name", "OverflowEnabled"))));
                var operand = new XElement("Wire", new XElement("IdentCon", new XAttribute("UId", 50)),
                    new XElement("NameCon", new XAttribute("UId", 5), new XAttribute("Name", "operand")));
                var svg = Draw(Network(new[] { tag, Part(1, "Contact"), Part(2, "Contact"), enable, lane, Part(5, "Contact"),
                        Part(6, "Contact"), Part(7, "Contact"), Part(8, "O"), Part(9, "Coil") },
                    Wire("rail", "1.in"), Wire("1.out", "2.in", "3.in"), Wire("3.out", "4.in", "5.in"),
                    Wire("5.out", "6.in", "7.in"), Wire("2.out", "8.in1"), Wire("4.out", "8.in2"),
                    Wire("6.out", "8.in3"), Wire("7.out", "8.in4"), Wire("8.out", "9.in"), operand));
                AssertClear(svg, comment);
                AssertLabels(svg, comment);
                Assert.Contains("2.out|4.out|6.out|7.out|9.in", Connections(svg, comment));
                if (comment.Length > 0)
                {
                    var text = Kind(svg, "symbol-comment").Single(t => t.Value == comment);
                    Assert.Equal(comment == note ? 2 : 1, Lines(text).Length);
                    Assert.True(Labels(svg).Where(l => l.Kind == "symbol-comment").Max(l => l.Bottom)
                        < Labels(svg).Single(l => l.Kind == "operand").Top);
                }
                var pins = Terminals(svg);
                int Y(string name) => pins.Single(p => p.Value == name).Key.y;
                return (Y("4.in") - Y("2.in"), Y("6.in") - Y("4.in"), Y("7.in") - Y("6.in"));
            }

            var plain = Gaps("");
            var single = Gaps("二号缓存位就绪");
            var wrapped = Gaps(note);
            Assert.Equal(plain.above, wrapped.above);
            Assert.Equal(plain.last, wrapped.last);
            Assert.True(single.below > plain.below);
            Assert.Equal(16, wrapped.below - single.below);
            Assert.Equal(wrapped, Gaps(note, secondComment: true));
        }

        [Fact]
        public void Three_legs_from_one_fork_keep_the_spacing_of_a_simple_parallel_pair()
        {
            var two = Draw(Network(new[] { Part(1, "Contact"), Part(2, "Contact"), Part(3, "Contact"), Part(5, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.in", "3.in"), Wire("2.out", "3.out", "5.in")));
            var three = Draw(Network(new[] { Part(1, "Contact"), Part(2, "Contact"), Part(3, "Contact"), Part(4, "Contact"), Part(5, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.in", "3.in", "4.in"), Wire("2.out", "3.out", "4.out", "5.in")));
            int Y(XElement drawing, string pin) => Terminals(drawing).Single(p => p.Value == pin).Key.y;
            int spacing = Y(two, "3.in") - Y(two, "2.in");
            Assert.Equal(spacing, Y(three, "3.in") - Y(three, "2.in"));
            Assert.Equal(spacing, Y(three, "4.in") - Y(three, "3.in"));
        }
    }
}
