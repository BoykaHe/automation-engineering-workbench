using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed partial class PlcProgramRendererLayoutTests
    {
        private static XElement Part(int id, string name) => new("Part", new XAttribute("UId", id), new XAttribute("Name", name));
        private static XElement Call(int id, string name, string instance = "") => new("Call", new XAttribute("UId", id), new XElement("CallInfo",
            new XAttribute("Name", name), new XAttribute("BlockType", instance.Length == 0 ? "FC" : "FB"), instance.Length == 0 ? null : Instance(instance),
            new XElement("Parameter", new XAttribute("Name", "Speed"), new XAttribute("Section", "Input"), new XAttribute("Type", "Int")),
            new XElement("Parameter", new XAttribute("Name", "Running"), new XAttribute("Section", "Output"), new XAttribute("Type", "Bool"))));
        private static XElement Instance(string name)
            => new("Instance", new XAttribute("Scope", "LocalVariable"), new XElement("Component", new XAttribute("Name", name)));

        // Ends are "rail" or "<UId>.<pin>"; "open" adds an open connector and "missing" an operand without its Access.
        private static XElement Wire(params string[] ends) => new("Wire", ends.Select(end => end switch
        {
            "rail" => new XElement("Powerrail"), "open" => new XElement("OpenCon", new XAttribute("UId", 900)),
            "missing" => new XElement("IdentCon", new XAttribute("UId", 901)),
            _ => new XElement("NameCon", new XAttribute("UId", end.Split('.')[0]), new XAttribute("Name", end.Split('.')[1]))
        }));
        private static XElement Network(XElement[] parts, params XElement[] wires)
            => new("FlgNet", new XElement("Parts", parts.Cast<object>()), new XElement("Wires", wires.Cast<object>()));
        private static XElement Draw(XElement network) => PlcProgramRenderer.RenderLadderNetwork(network, new HashSet<string>());

        private static (int x, int y, char way, int to)[] Lines(XElement svg, string kind) => Kind(svg, kind).SelectMany(e =>
            Regex.Matches((string)e.Attribute("d")!, @"M (-?\d+) (-?\d+) ([HV]) (-?\d+)").Cast<Match>())
            .Select(m => (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Value[0], int.Parse(m.Groups[4].Value))).ToArray();

        // The points where a wire may attach to an instruction: the box edge of each pin, or the lead ends of a symbol.
        private static Dictionary<(int x, int y), string> Terminals(XElement svg)
        {
            var result = new Dictionary<(int, int), string>();
            foreach (var node in svg.Descendants().Where(e => e.Attribute("data-uid") != null))
            {
                string id = (string)node.Attribute("data-uid")!;
                var box = node.Elements().FirstOrDefault(e => (string?)e.Attribute("class") == "box");
                if (box == null)
                {
                    var leads = Lines(node, "symbol").Where(l => l.way == 'H').ToArray();
                    result.Add((leads[0].x, leads[0].y), id + ".in");
                    result.Add((leads[1].to, leads[1].y), id + ".out");
                    continue;
                }
                int left = (int)box.Attribute("x")!, right = left + (int)box.Attribute("width")!;
                foreach (var label in node.Elements().Where(e => (string?)e.Attribute("class") == "pin-name"))
                {
                    bool input = (string?)label.Attribute("text-anchor") == "start";
                    result.Add((input ? left : right, (int)label.Attribute("y")! - 4), id + "." + label.Value.ToLowerInvariant());
                }
            }
            return result;
        }

        // Follows the drawn wires and returns every set of connected terminals, as "left rail|9.in" or "9.out|10.en".
        private static string[] Connections(XElement svg, string where)
        {
            var terminals = Terminals(svg);
            var (left, right) = Rails(svg);
            var lines = Lines(svg, "wire").Concat(Lines(svg, "branch")).Where(l => l.to != (l.way == 'H' ? l.x : l.y)).ToArray();
            var ends = lines.Select(l => new[] { (l.x, l.y), l.way == 'H' ? (l.to, l.y) : (l.x, l.to) }).ToArray();
            bool On((int x, int y) p, (int x, int y, char way, int to) l) => l.way == 'H'
                ? p.y == l.y && p.x >= Math.Min(l.x, l.to) && p.x <= Math.Max(l.x, l.to)
                : p.x == l.x && p.y >= Math.Min(l.y, l.to) && p.y <= Math.Max(l.y, l.to);
            int[] set = Enumerable.Range(0, lines.Length).ToArray();
            int Root(int i) => set[i] == i ? i : set[i] = Root(set[i]);
            // Every wire leaving the left rail is its own connection, so two rungs are not joined by the rail.
            for (int i = 0; i < lines.Length; i++)
                for (int j = 0; j < lines.Length; j++)
                    if (i != j && ends[i].Any(p => p.Item1 != left && p.Item1 != right && On(p, lines[j]))) set[Root(i)] = Root(j);
            for (int i = 0; i < lines.Length; i++)
                foreach (var p in ends[i])
                    Assert.True(p.Item1 == left || p.Item1 == right || terminals.ContainsKey(p)
                        || Enumerable.Range(0, lines.Length).Any(j => j != i && On(p, lines[j]))
                        || Kind(svg, "open-pin").Any(e => ((int)e.Attribute("cx")!, (int)e.Attribute("cy")!) == p), $"{where}: loose wire end {p}");
            return Enumerable.Range(0, lines.Length).GroupBy(Root).Select(group => string.Join("|", group.SelectMany(i => ends[i])
                .Select(p => p.Item1 == left ? "left rail" : p.Item1 == right ? "right rail" : terminals.TryGetValue(p, out string? name) ? name : "")
                .Where(n => n.Length > 0).Distinct().OrderBy(n => n, StringComparer.Ordinal))).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        private static void AssertClear(XElement svg, string where)
        {
            var nodes = svg.Descendants().Where(e => e.Attribute("data-uid") != null).Select(node =>
            {
                var box = node.Elements().FirstOrDefault(e => (string?)e.Attribute("class") == "box");
                if (box != null)
                    return new Box("box", (string)node.Attribute("data-uid")!, (int)box.Attribute("x")!, (int)box.Attribute("y")!,
                        (int)box.Attribute("x")! + (int)box.Attribute("width")!, (int)box.Attribute("y")! + (int)box.Attribute("height")!);
                var leads = Lines(node, "symbol").Where(l => l.way == 'H').ToArray();
                return new Box("symbol", (string)node.Attribute("data-uid")!, leads[0].x, leads[0].y - 12, leads[1].to, leads[0].y + 12);
            }).ToArray();
            for (int i = 0; i < nodes.Length; i++)
            {
                for (int j = i + 1; j < nodes.Length; j++) Assert.False(nodes[i].Overlaps(nodes[j]), $"{where}: {nodes[i]} overlaps {nodes[j]}");
                foreach (var conductor in Conductors(svg))
                    Assert.False(nodes[i].Overlaps(conductor), $"{where}: {conductor} runs through {nodes[i]}");
            }
        }

        private static void AssertDrawing(XElement network, string where, params string[] connections)
        {
            var svg = Draw(network);
            Assert.Equal(connections.OrderBy(n => n, StringComparer.Ordinal), Connections(svg, where));
            AssertClear(svg, where);
            AssertLabels(svg, where);
        }

        [Fact]
        public void Generated_networks_connect_exactly_the_exported_pins_for_every_name_length()
        {
            const string letters = "FB_ConveyorCtrl12_TransportSectionNorthEa";
            for (int length = 1; length <= 40; length++)
            {
                string name = letters.Substring(0, length), other = letters.Substring(0, 41 - length), where = "name length " + length;
                AssertDrawing(Network(new[] { Part(1, "Contact"), Call(2, name), Part(3, "Move"), Part(4, "Coil") },
                    Wire("rail", "1.in"), Wire("1.out", "2.en"), Wire("2.eno", "3.en"), Wire("3.eno", "4.in")), where + ", series",
                    "1.in|left rail", "1.out|2.en", "2.eno|3.en", "3.eno|4.in", "4.out|right rail");
                AssertDrawing(Network(new[] { Part(1, "Contact"), Call(2, name, other), Call(3, other, name), Part(4, "Coil") },
                    Wire("rail", "1.in"), Wire("1.out", "2.en", "3.en"), Wire("2.eno", "3.eno", "4.in")), where + ", parallel",
                    "1.in|left rail", "1.out|2.en|3.en", "2.eno|3.eno|4.in", "4.out|right rail");
                AssertDrawing(Network(new[] { Part(1, "Contact"), Call(2, name), Part(3, "Move"), Call(4, other), Part(5, "Coil") },
                    Wire("rail", "1.in"), Wire("1.out", "2.en", "4.en", "5.in"), Wire("2.eno", "3.en")), where + ", branches",
                    "1.in|left rail", "1.out|2.en|4.en|5.in", "2.eno|3.en", "3.eno|right rail", "5.out|right rail");
                var timer = Part(2, "TON");
                timer.Add(Instance(name));
                AssertDrawing(Network(new[] { Part(1, "Contact"), timer, Call(3, other), Part(4, "Coil") },
                    Wire("rail", "1.in"), Wire("1.out", "2.IN"), Wire("2.Q", "3.en"), Wire("3.eno", "4.in")), where + ", timer",
                    "1.in|left rail", "1.out|2.in", "2.q|3.en", "3.eno|4.in", "4.out|right rail");
                var second = new XElement(timer);
                second.SetAttributeValue("UId", 3);
                XElement Access(int id, string tag) => new("Access", new XAttribute("UId", id), new XAttribute("Scope", "LocalVariable"),
                    new XElement("Symbol", new XElement("Component", new XAttribute("Name", tag))));
                XElement Operand(int id, int part, string pin) => new("Wire", new XElement("IdentCon", new XAttribute("UId", id)),
                    new XElement("NameCon", new XAttribute("UId", part), new XAttribute("Name", pin)));
                AssertDrawing(Network(new[] { Access(50, name), Access(51, other), timer, second },
                    Wire("rail", "2.IN"), Wire("2.Q", "3.IN"), Operand(50, 2, "PT"), Operand(51, 2, "ET"), Operand(50, 3, "PT"), Operand(51, 3, "ET")),
                    where + ", two timers", "2.in|left rail", "2.q|3.in", "3.q|right rail");
            }
        }

        [Fact]
        public void A_first_column_box_reserves_room_for_its_instance_name_and_lower_operand()
        {
            const string instance = "输送线北段第一台电机启动延时定时器背景数";
            Assert.Equal(20, instance.Length);
            foreach (string name in new[] { "TON", "TOF", "PBox" })
            {
                var first = Part(1, name);
                first.Add(Instance(instance));
                string input = name == "PBox" ? "in" : "IN", output = name == "PBox" ? "out" : "Q";
                var access = new XElement("Access", new XAttribute("UId", 5), new XAttribute("Scope", "LocalVariable"),
                    new XElement("Symbol", new XElement("Component", new XAttribute("Name", instance))));
                var wires = new List<XElement> { Wire("rail", "1." + input), Wire("1." + output, "2.in") };
                if (name == "PBox") wires.Add(new XElement("Wire", new XElement("IdentCon", new XAttribute("UId", 5)),
                    new XElement("NameCon", new XAttribute("UId", 1), new XAttribute("Name", "bit"))));
                var svg = Draw(Network(new[] { first, Part(2, "Coil"), access }, wires.ToArray()));
                AssertLabels(svg, name);
            }
        }

        [Fact]
        public void An_entry_without_a_wire_is_marked_and_an_unresolved_operand_is_not_called_unconnected()
        {
            (string kind, string mark, string title)[] Marks(XElement svg) => svg.Descendants()
                .Where(e => (string?)e.Attribute("class") is "pin-open" or "pin-unresolved")
                .Select(e => ((string)e.Attribute("class")!, e.Value, e.Parent!.Elements().Single(t => t.Name.LocalName == "title").Value)).ToArray();

            Assert.Contains(("pin-open", "×", "EN: not connected"), Marks(Draw(Network(new[] { Part(1, "Move") }))));
            Assert.Contains(("pin-open", "×", "CU: not connected"), Marks(Draw(Network(new[] { Part(1, "CTU") }))));
            // A wired entry carries no mark, and an explicitly open one keeps its open wire end.
            var wired = Marks(Draw(Network(new[] { Part(1, "Move") }, Wire("rail", "1.en"))));
            Assert.DoesNotContain(wired, m => m.title.StartsWith("EN:", StringComparison.Ordinal));
            var open = Draw(Network(new[] { Part(1, "TON") }, Wire("1.IN", "open")));
            Assert.DoesNotContain(Marks(open), m => m.title.StartsWith("IN:", StringComparison.Ordinal));
            Assert.Single(Kind(open, "open-pin"));

            var unresolved = Marks(Draw(Network(new[] { Part(1, "Move") }, Wire("rail", "1.en"), Wire("missing", "1.in"), Wire("1.out1", "missing"))));
            Assert.Equal(new[] { ("pin-unresolved", "?", "IN: operand could not be resolved"), ("pin-unresolved", "?", "OUT1: operand could not be resolved") },
                unresolved.OrderBy(m => m.title, StringComparer.Ordinal));
        }
    }
}
