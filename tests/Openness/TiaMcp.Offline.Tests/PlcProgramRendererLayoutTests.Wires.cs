using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    /// <summary>The wires between instructions: every net has lines of its own, whatever the pins it joins.</summary>
    public sealed partial class PlcProgramRendererLayoutTests
    {
        private static XElement Access(int id, string name) => new("Access", new XAttribute("UId", id), new XAttribute("Scope", "LocalVariable"),
            new XElement("Symbol", new XElement("Component", new XAttribute("Name", name))));
        private static XElement Operand(int access, int part, string pin) => new("Wire", new XElement("IdentCon", new XAttribute("UId", access)),
            new XElement("NameCon", new XAttribute("UId", part), new XAttribute("Name", pin)));
        private static XElement Block(int id, int inputs, int outputs) => new("Call", new XAttribute("UId", id), new XElement("CallInfo",
            new XAttribute("Name", "FC_" + id), new XAttribute("BlockType", "FC"),
            Enumerable.Range(1, inputs)
                .Select(i => new XElement("Parameter", new XAttribute("Name", "I" + i), new XAttribute("Section", "Input"), new XAttribute("Type", "Bool"))),
            Enumerable.Range(1, outputs)
                .Select(i => new XElement("Parameter", new XAttribute("Name", "Q" + i), new XAttribute("Section", "Output"), new XAttribute("Type", "Bool")))));

        // The drawn connections; the rungs that leave the left rail are one net.
        private static string[] Nets(XElement svg, string where)
        {
            var drawn = Connections(svg, where).Select(n => n.Split('|').ToList()).ToList();
            var rail = drawn.Where(n => n.Contains("left rail")).ToArray();
            return Sorted(drawn.Except(rail).Append(rail.SelectMany(n => n).Distinct().ToList()));
        }
        private static string[] Sorted(IEnumerable<List<string>> nets) => nets.Where(n => n.Count > 0)
            .Select(n => string.Join("|", n.OrderBy(p => p, StringComparer.Ordinal))).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        private static void AssertJunctions(XElement svg, string where)
        {
            var (left, right) = Rails(svg);
            var lines = Lines(svg, "wire").Concat(Lines(svg, "branch")).Where(l => l.to != (l.way == 'H' ? l.x : l.y)).ToArray();
            var dots = Kind(svg, "junction").Select(e => (x: (int)e.Attribute("cx")!, y: (int)e.Attribute("cy")!)).ToArray();
            var ends = lines.SelectMany(l => new[] { (x: l.x, y: l.y), l.way == 'H' ? (x: l.to, y: l.y) : (x: l.x, y: l.to) }).Distinct()
                .Where(p => p.x != left && p.x != right).ToArray();
            int Ways((int x, int y) p)
            {
                var h = lines.Where(l => l.way == 'H' && l.y == p.y && Math.Min(l.x, l.to) <= p.x && Math.Max(l.x, l.to) >= p.x).ToArray();
                var v = lines.Where(l => l.way == 'V' && l.x == p.x && Math.Min(l.y, l.to) <= p.y && Math.Max(l.y, l.to) >= p.y).ToArray();
                return (h.Any(l => Math.Min(l.x, l.to) < p.x) ? 1 : 0) + (h.Any(l => Math.Max(l.x, l.to) > p.x) ? 1 : 0)
                    + (v.Any(l => Math.Min(l.y, l.to) < p.y) ? 1 : 0) + (v.Any(l => Math.Max(l.y, l.to) > p.y) ? 1 : 0);
            }
            Assert.All(ends.Where(p => Ways(p) > 2), p => Assert.True(dots.Contains(p), $"{where}: no dot at the junction {p}"));
            // A net of three pins also marks the corner where it ends; a dot never lies on a crossing.
            Assert.All(dots.Where(p => p.x != left), p => Assert.True(ends.Contains(p), $"{where}: the dot {p} is not on a junction"));
        }

        private static void AssertWires(XElement[] parts, XElement[] wires, string where)
        {
            var svg = Draw(Network(parts, wires));
            var expected = wires.Where(w => !w.Elements().Any(e => e.Name.LocalName == "IdentCon")).Select(w => w.Elements()
                .Select(e => e.Name.LocalName == "Powerrail" ? "left rail" : (string)e.Attribute("UId")! + "." + ((string)e.Attribute("Name")!)
                        .ToLowerInvariant())
                    .ToList()).ToList();
            // A coil and the ENO of a last block run on to the right rail; that line is drawn for pins without another wire.
            var drawn = Nets(svg, where);
            foreach (var pin in drawn.Where(n => n.EndsWith("|right rail", StringComparison.Ordinal)).Select(n => n.Split('|')))
            {
                Assert.True(pin.Length == 2 && !expected.Any(n => n.Contains(pin[0])), $"{where}: {string.Join("|", pin)}");
                expected.Add(pin.ToList());
            }
            Assert.Equal(Sorted(expected), drawn);
            AssertClear(svg, where);
            AssertLabels(svg, where, parts.Where(p => p.Name.LocalName == "Call").Select(p => (string)p.Attribute("UId")!).ToArray());
            AssertJunctions(svg, where);
            Assert.DoesNotContain(svg.Descendants(), e => e.Attribute("data-net") != null);
        }

        [Fact]
        public void Contacts_at_two_inputs_of_a_call_have_separate_vertical_lines()
        {
            var parts = new[] { Part(1, "Contact"), Block(2, 2, 0), Part(3, "Contact"), Part(4, "Contact"), Part(5, "Coil") };
            AssertWires(parts, new[] { Wire("rail", "1.in", "3.in", "4.in"), Wire("1.out", "2.en"), Wire("3.out", "2.I1"), Wire("4.out", "2.I2"),
                Wire("2.eno", "5.in") }, "two inputs");
            // EN at the rail beside a contact on the same line, and outputs that cross to the inputs of the next call.
            AssertWires(new[] { Part(1, "Contact"), Block(2, 2, 2), Block(3, 2, 0) }, new[] { Wire("rail", "1.in", "2.en"), Wire("1.out", "2.I1"),
                Wire("2.eno", "3.en"), Wire("2.Q1", "3.I2"), Wire("2.Q2", "3.I1") }, "crossed outputs");
        }

        [Fact]
        public void Generated_networks_never_show_a_connection_between_two_nets()
        {
            for (int seed = 0; seed < 500; seed++)
            {
                var random = new SeededSequence(seed);
                var parts = new List<XElement>();
                var sinks = new List<(int layer, string pin)>();
                var sources = new List<(int layer, string pin)>();
                var wires = new List<XElement>();
                int id = 0, layers = random.Next(2, 6);
                for (int layer = 0; layer < layers; layer++)
                    for (int n = random.Next(1, 5); n > 0; n--)
                    {
                        int part = ++id, kind = layer == layers - 1 ? random.Next(2, 5) : random.Next(0, 4);
                        if (kind < 2) { parts.Add(Part(part, "Contact")); sinks.Add((layer, part + ".in")); sources.Add((layer, part + ".out")); }
                        else if (kind == 4) { parts.Add(Part(part, "Coil")); sinks.Add((layer, part + ".in")); }
                        else
                        {
                            int inputs = random.Next(0, 5), outputs = random.Next(0, 5);
                            parts.Add(Block(part, inputs, outputs));
                            sinks.Add((layer, part + ".en")); sources.Add((layer, part + ".eno"));
                            for (int i = 1; i <= inputs; i++)
                                if (random.Next(3) == 0) {
                                    parts.Add(Access(1000 + parts.Count, "Operand_" + i)); wires.Add(Operand(999 + parts.Count, part, "I" + i)); }
                                else sinks.Add((layer, part + ".I" + i));
                            for (int i = 1; i <= outputs; i++) sources.Add((layer, part + ".Q" + i));
                        }
                    }
                var nets = new Dictionary<string, List<string>> { ["rail"] = new() { "rail" } };
                foreach (var (layer, pin) in sinks)
                {
                    var before = sources.Where(s => s.layer < layer).ToArray();
                    string source = before.Length == 0 || random.Next(6) == 0 ? "rail" : before[random.Next(before.Length)].pin;
                    if (!nets.TryGetValue(source, out var net)) nets[source] = net = new() { source };
                    net.Add(pin);
                }
                // Parallel branches: several outputs of contacts at one net.
                foreach (var free in sources.Where(s => s.pin.EndsWith(".out", StringComparison.Ordinal) && !nets.ContainsKey(s.pin)))
                {
                    var target = nets.Where(n => n.Key != "rail" && sinks.Where(s => n.Value.Contains(s.pin)).All(s => s.layer > free.layer))
                        .Select(n => n.Value).FirstOrDefault();
                    target?.Insert(0, free.pin);
                }
                AssertWires(parts.ToArray(), wires.Concat(nets.Values.Where(n => n.Count > 1).Select(n => Wire(n.ToArray()))).ToArray(), "seed " + seed);
            }
        }

        // Draws within the time limit and compares the drawn nets with the wires of the export; an O joins the wires it merges.
        private static void AssertMergedWires(XElement network, string where)
        {
            XElement? svg = null;
            Assert.True(Task.Run(() => svg = Draw(network)).Wait(TimeSpan.FromSeconds(10)), where + ": the drawing does not end");
            Assert.False(PlcProgramRenderer.MayOverlap(svg!), where);
            var ors = network.Descendants("Part").Where(e => (string?)e.Attribute("Name") == "O").Select(e => (string)e.Attribute("UId")!).ToHashSet();
            var nets = new List<HashSet<string>>();
            foreach (var wire in network.Descendants("Wire").Where(w => !w.Elements("IdentCon").Any()))
            {
                var ends = wire.Elements().Select(e => e.Name.LocalName == "Powerrail" ? "left rail" : ors.Contains((string)e.Attribute("UId")!)
                    ? "O" + (string)e.Attribute("UId")! : (string)e.Attribute("UId")! + "." + ((string)e.Attribute("Name")!).ToLowerInvariant()).ToHashSet();
                foreach (var net in nets.Where(n => n.Overlaps(ends)).ToArray()) { ends.UnionWith(net); nets.Remove(net); }
                nets.Add(ends);
            }
            foreach (var net in nets) net.RemoveWhere(e => e[0] == 'O');
            var drawn = Nets(svg!, where).Select(n => n.Replace(" (?)", "")).ToArray();
            foreach (string pin in drawn.Where(n => n.EndsWith("|right rail", StringComparison.Ordinal)).Select(n => n.Split('|')[0]))
                if (!nets.Any(n => n.Contains(pin))) nets.Add(new HashSet<string> { pin, "right rail" });
            Assert.True(Sorted(nets.Where(n => n.Count > 1).Select(n => n.ToList())).SequenceEqual(drawn.OrderBy(n => n, StringComparer.Ordinal)),
                $"{where}\nexported {string.Join("  ", Sorted(nets.Select(n => n.ToList())))}\ndrawn    {string.Join("  ", drawn)}");
            AssertClear(svg!, where);
            AssertLabels(svg!, where, network.Descendants("Call").Select(p => (string)p.Attribute("UId")!).ToArray());
            AssertJunctions(svg!, where);
        }

        private static XElement MixedNetwork(int seed)
        {
            var random = new SeededSequence(seed);
            bool fbd = random.Next(3) == 0, feedback = random.Next(3) == 0;
            var parts = new List<XElement>();
            var sinks = new List<(int layer, string pin)>();
            var sources = new List<(int layer, string pin)>();
            int id = 0, layers = random.Next(1, 6);
            for (int layer = 0; layer < layers; layer++)
                for (int n = random.Next(1, 5); n > 0; n--)
                {
                    int part = ++id, kind = random.Next(fbd ? 2 : 0, 6);
                    if (kind < 2) { parts.Add(Part(part, "Contact")); sinks.Add((layer, part + ".in")); sources.Add((layer, part + ".out")); }
                    else if (kind == 2) {
                        parts.Add(Part(part, "Coil")); sinks.Add((layer, part + ".in")); if (random.Next(3) == 0) sources.Add((layer, part + ".out")); }
                    else if (kind == 3 && fbd)
                    {
                        // A gate of the function block diagram: a box without EN.
                        parts.Add(Part(part, random.Next(2) == 0 ? "A" : "X"));
                        for (int i = random.Next(2, 5); i > 0; i--) sinks.Add((layer, part + ".in" + i));
                        sources.Add((layer, part + ".out"));
                    }
                    else
                    {
                        int inputs = random.Next(0, 6), outputs = random.Next(0, 5);
                        parts.Add(Block(part, inputs, outputs));
                        sinks.Add((layer, part + ".en"));
                        if (random.Next(2) == 0) sources.Add((layer, part + ".eno"));
                        for (int i = 1; i <= inputs; i++) sinks.Add((layer, part + ".I" + i));
                        for (int i = 1; i <= outputs; i++) sources.Add((layer, part + ".Q" + i));
                    }
                }
            // Each net joins one source, or several through an O, to its inputs. The O may also take the rail.
            var free = sources.Select(s => s.pin).OrderBy(_ => random.Next()).ToList();
            var layerOf = sources.ToDictionary(s => s.pin, s => s.layer);
            var nets = new List<(List<string> from, List<string> to)> { (new List<string> { "rail" }, new List<string>()) };
            foreach (var (layer, pin) in sinks.OrderBy(_ => random.Next()))
            {
                if (random.Next(8) == 0) continue;
                bool Fits(string source) => source == "rail" || feedback || layerOf[source] < layer;
                var known = nets.Where(n => n.from.All(Fits)).ToArray();
                string? next = free.FirstOrDefault(Fits);
                if (next != null && random.Next(3) > 0)
                {
                    free.Remove(next);
                    var from = new List<string> { next };
                    while (random.Next(3) == 0 && free.FirstOrDefault(Fits) is { } more) { free.Remove(more); from.Add(more); }
                    nets.Add((from, new List<string> { pin }));
                }
                else known[random.Next(known.Length)].to.Add(pin);
            }
            var wires = new List<XElement>();
            var rail = new List<string> { "rail" };
            rail.AddRange(nets[0].to);
            foreach (var (from, to) in nets.Skip(1))
            {
                bool joinsRail = random.Next(8) == 0;
                if (from.Count == 1 && !joinsRail) { wires.Add(Wire(from.Concat(to).ToArray())); continue; }
                int or = ++id, input = 0;
                parts.Insert(random.Next(parts.Count + 1), Part(or, "O"));
                // Some inputs branch off before the O.
                int before = random.Next(to.Count);
                foreach (string source in from)
                    wires.Add(Wire(new[] { source }.Concat(input == 0 ? to.Take(before) : Array.Empty<string>()).Append(or + ".in" + ++input).ToArray()));
                if (joinsRail) rail.Add(or + ".in" + ++input);
                wires.Add(Wire(new[] { or + ".out" }.Concat(to.Skip(before)).ToArray()));
            }
            if (rail.Count > 1) wires.Insert(random.Next(wires.Count + 1), Wire(rail.ToArray()));
            return Network(parts.ToArray(), wires.ToArray());
        }

        [Fact]
        public void A_rail_joined_with_the_output_of_a_call_is_drawn()
        {
            // The layout gave two contacts one cell, and the order of the lines between the columns was never found.
            var network = XDocument.Load(Absolute(Fixtures + "RailJoin.xml")).Descendants("FlgNet").Single();
            AssertMergedWires(network, "rail join");
        }

        [Fact]
        public void A_routing_that_fails_is_reported_and_its_drawing_says_that_lines_may_overlap()
        {
            var network = XDocument.Load(Absolute(Fixtures + "RailJoin.xml")).Descendants("FlgNet").Single();
            var drawing = XElement.Parse(PlcLadderDrawing.NetworkSvg(network, _ => null, null, out _, out var wiring));
            // A pin that the drawing does not have stands for any failure of the routing.
            wiring.Nets[0].Pins.Add(("missing", 5, true));
            Assert.False(PlcLadderDrawing.TryRouteWires(new XElement(drawing), wiring));
            Assert.False(PlcProgramRenderer.MayOverlap(drawing));
            drawing.SetAttributeValue(PlcLadderDrawing.OverlapAttribute, "overlap");
            Assert.True(PlcProgramRenderer.MayOverlap(drawing));
        }

        [Fact]
        public void Generated_networks_with_merges_feedback_and_gates_are_drawn_as_exported()
        {
            for (int seed = 0; seed < 600; seed++) AssertMergedWires(MixedNetwork(seed), "seed " + seed);
        }
    }
}
