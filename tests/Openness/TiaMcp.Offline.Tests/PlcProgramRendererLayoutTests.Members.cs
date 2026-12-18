using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed partial class PlcProgramRendererLayoutTests
    {
        private const string MemberPaths = Fixtures + "ConveyorN5N6.xml";

        [Fact]
        public void Quoted_dots_and_array_indices_belong_to_their_member()
        {
            var tag = XElement.Parse("""
                <Access Scope="GlobalVariable" UId="1">
                  <Symbol>
                    <Component Name="Line.01"/>
                    <Component Name="Conveyor_BUFFER">
                      <Access Scope="LiteralConstant"><Constant><ConstantType>DInt</ConstantType><ConstantValue>12</ConstantValue></Constant></Access>
                    </Component>
                    <Component Name="Station.B"/>
                    <Component Name="VeryLong_UnbrokenMemberName"/>
                  </Symbol>
                </Access>
                """);
            var operand = XElement.Parse("<Wire><IdentCon UId='1'/><NameCon UId='2' Name='operand'/></Wire>");
            var svg = Draw(Network(new[] { tag, Part(2, "Contact"), Part(3, "Coil") },
                Wire("rail", "2.in"), Wire("2.out", "3.in"), operand));
            Assert.Equal(new[] { "\"Line.01\"", ".Conveyor_BUFFER[12]", ".\"Station.B\"", ".VeryLong_UnbrokenMemberName" },
                Lines(Assert.Single(Kind(svg, "operand"))));
            AssertLabels(svg, "quoted global operand");
        }

        [Fact]
        public void Moving_a_leading_dot_does_not_add_a_line_to_a_full_pin_operand()
        {
            var pins = Kind(DrawCallRows(false), "pin-value").ToArray();
            Assert.Equal(new[] { "\"DB_EventHistory\"", ".Stations[2]", ".LatestMessage.Code" },
                Lines(Assert.Single(pins, p => p.Value == "\"DB_EventHistory\".Stations[2].LatestMessage.Code")));
            Assert.Equal(new[] { "\"DB_Interlocks\"", ".Zone[5].BufferFull" },
                Lines(Assert.Single(pins, p => p.Value == "\"DB_Interlocks\".Zone[5].BufferFull")));
        }

        [Fact]
        public void A_short_DB_path_fits_on_one_line()
        {
            var tag = XElement.Parse("<Access Scope='GlobalVariable' UId='1'><Symbol><Component Name='DB'/><Component Name='Run'/></Symbol></Access>");
            var operand = XElement.Parse("<Wire><IdentCon UId='1'/><NameCon UId='2' Name='operand'/></Wire>");
            var svg = Draw(Network(new[] { tag, Part(2, "Coil") }, Wire("rail", "2.in"), operand));
            Assert.Equal(new[] { "\"DB\".Run" }, Lines(Assert.Single(Kind(svg, "operand"))));
        }

        [Fact]
        public void Long_DB_paths_pair_adjacent_members_from_the_leaf_when_they_fit()
        {
            var networks = Page(MemberPaths);
            string[] Rows(int network, string tag) => Lines(Assert.Single(networks[network].Descendants(),
                element => element.Name.LocalName == "text" && element.Value == tag));

            Assert.Equal(new[] { "\"ConveyorData\"", ".Status.MotorRunning" }, Rows(0, "\"ConveyorData\".Status.MotorRunning"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".ManualControl", ".Status.JogPermitted" },
                Rows(1, "\"ConveyorData\".ManualControl.Status.JogPermitted"));
            Assert.Equal(new[] { "\"ConveyorTimers\"", ".InfeedStable.Q" }, Rows(1, "\"ConveyorTimers\".InfeedStable.Q"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".Buffer.ReleaseEnabled" }, Rows(1, "\"ConveyorData\".Buffer.ReleaseEnabled"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".Interlock", ".StartPermitted" }, Rows(0, "\"ConveyorData\".Interlock.StartPermitted"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".Timing", ".InfeedFilterTime" }, Rows(0, "\"ConveyorData\".Timing.InfeedFilterTime"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".EdgeMemory", ".PreviousRunningForRise" },
                Rows(0, "\"ConveyorData\".EdgeMemory.PreviousRunningForRise"));
        }

        [Fact]
        public void Conveyor_labels_keep_each_long_member_whole_in_both_renderers()
        {
            var page = Page(MemberPaths);
            var atlas = Atlas(MemberPaths);
            Assert.Equal(2, page.Length);
            Assert.Equal(page.Length, atlas.Length);
            for (int i = 0; i < page.Length; i++)
            {
                var svg = page[i];
                Assert.True(XNode.DeepEquals(svg, atlas[i]));
                var operands = Kind(svg, "operand").Concat(Kind(svg, "pin-value"))
                    .Concat(Kind(svg, "instance")).Concat(Kind(svg, "edge-memory")).ToArray();
                Assert.Equal(i == 0 ? 15 : 12, operands.Length);
                foreach (var label in operands)
                {
                    var rows = Lines(label);
                    Assert.Equal(label.Value.Split('.')[0], rows[0]);
                    Assert.All(rows.Skip(1), row =>
                    {
                        Assert.StartsWith(".", row);
                        Assert.InRange(row.Count(c => c == '.'), 1, 2);
                        Assert.DoesNotContain("..", row);
                        Assert.False(row.EndsWith(".", System.StringComparison.Ordinal));
                    });
                }
                Assert.Equal(i == 0 ? "\"ConveyorData\".EdgeMemory.PreviousRunningForRise"
                    : "\"ConveyorData\".EdgeMemory.PreviousRunningForFall", Kind(svg, "edge-memory").Single().Value);
                string[] expectedConnections = i == 0
                    ? new[] { "10.in|left rail", "10.out|11.in|17.in", "11.out|12.in|16.in", "12.out|13.in|14.in",
                        "13.out|19.in", "14.out|15.in", "15.out|16.out|18.out|19.q|21.in", "17.out|18.in", "21.out|22.in", "22.out|right rail" }
                    : new[] { "10.in|left rail", "10.out|11.in|13.in", "11.out|12.in", "12.out|14.out|17.out|18.out|21.in",
                        "13.out|14.in|15.in", "15.out|16.in|18.in", "16.out|17.in", "21.out|22.in", "22.out|right rail" };
                Assert.Equal(expectedConnections, Connections(svg, MemberPaths));
                AssertLabels(svg, MemberPaths);
                AssertClear(svg, MemberPaths);
            }
        }
    }
}
