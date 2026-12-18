using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed partial class PlcProgramRendererLayoutTests
    {
        private static XElement TallCall(int id, string instance, int extraInputs)
        {
            var call = Call(id, "FB_Check", instance);
            for (int i = 0; i < extraInputs; i++)
                call.Element("CallInfo")!.Add(new XElement("Parameter", new XAttribute("Name", "Signal" + i.ToString("D2")),
                    new XAttribute("Section", "Input"), new XAttribute("Type", "Bool")));
            return call;
        }

        [Fact]
        public void Compact_contacts_before_a_tall_call_keep_crossed_outputs_separate()
        {
            XElement Circuit(int inputs) => Network(new[] { Part(1, "Contact"), Part(2, "Contact"), Part(3, "Contact"),
                    Part(8, "O"), Part(9, "Contact"), Block(13, inputs, 0), Block(10, 0, 2), Block(11, 2, 0), Part(12, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.in", "3.in"), Wire("2.out", "8.in1"), Wire("3.out", "8.in2"),
                Wire("8.out", "9.in"), Wire("9.out", "13.en"), Wire("13.eno", "10.en"), Wire("10.eno", "11.en"),
                Wire("10.Q1", "11.I2"), Wire("10.Q2", "11.I1"), Wire("11.eno", "12.in"));
            int Gap(int inputs)
            {
                var network = Circuit(inputs);
                AssertMergedWires(network, "compact contacts and crossed call pins");
                var terminals = Terminals(Draw(network));
                int Y(string pin) => terminals.Single(t => t.Value == pin).Key.y;
                return Y("3.in") - Y("2.in");
            }
            Assert.Equal(Gap(1), Gap(8));
        }

        [Fact]
        public void Branches_on_either_side_of_series_calls_keep_their_local_spacing()
        {
            XElement Render(int count) => Draw(Network(new[] { Part(1, "Contact"), Part(2, "Contact"), Part(3, "Contact"),
                    Part(4, "O"), TallCall(5, "InfeedCheck", count), TallCall(6, "OutfeedCheck", count + 2),
                    Part(7, "Coil"), Part(8, "Contact"), Part(9, "SCoil") },
                Wire("rail", "1.in"), Wire("1.out", "2.in", "3.in"), Wire("2.out", "4.in1"), Wire("3.out", "4.in2"),
                Wire("4.out", "5.en"), Wire("5.eno", "6.en"), Wire("6.eno", "7.in", "8.in"), Wire("8.out", "9.in")));

            // Keep the pin name widths identical so only the call height changes.
            var shortCalls = Render(2);
            var tallCalls = Render(14);
            foreach (var svg in new[] { shortCalls, tallCalls })
            {
                const string where = "input choice and output fan-out";
                Assert.Equal(new[] { "1.in|left rail", "1.out|2.in|3.in", "2.out|3.out|5.en", "5.eno|6.en",
                    "6.eno|7.in|8.in", "7.out|right rail", "8.out|9.in", "9.out|right rail" }, Connections(svg, where));
                AssertClear(svg, where);
                AssertLabels(svg, where);
                var pins = Terminals(svg);
                int Y(string pin) => pins.Single(pair => pair.Value == pin).Key.y;
                Assert.True(Y("3.in") > Y("2.in"));
                Assert.Equal(Y("3.in"), Y("8.in"));
                Assert.Equal(Y("8.in"), Y("9.in"));
                Assert.Equal(Y("5.eno"), Y("6.en"));
            }
            Assert.Equal(Lines(shortCalls, "branch"), Lines(tallCalls, "branch"));
        }

        [Fact]
        public void A_shorter_parallel_leg_may_cross_an_otherwise_empty_call_column()
        {
            var network = Network(new[] { Part(1, "Contact"), Part(2, "Contact"), TallCall(3, "InfeedCheck", 14),
                    Part(4, "Contact"), Part(5, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.in", "4.in"), Wire("2.out", "3.en"),
                Wire("3.eno", "4.out", "5.in"));
            AssertDrawing(network, "wire spanning call", "1.in|left rail", "1.out|2.in|4.in", "2.out|3.en",
                "3.eno|4.out|5.in", "5.out|right rail");
        }

        [Fact]
        public void Branch_bypassing_a_tall_call_still_clears_the_box()
        {
            var network = Network(new[] { Part(1, "Contact"), TallCall(2, "InfeedCheck", 14), Part(3, "Contact"), Part(4, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.en", "3.in"), Wire("2.eno", "3.out", "4.in"));
            AssertDrawing(network, "bypass", "1.in|left rail", "1.out|2.en|3.in", "2.eno|3.out|4.in", "4.out|right rail");
            var svg = Draw(network);
            var box = Kind(svg, "box").Single();
            int y = Terminals(svg).Single(pair => pair.Value == "3.in").Key.y;
            Assert.True(y > (int)box.Attribute("y")! + (int)box.Attribute("height")!);
        }
    }
}
