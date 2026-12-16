using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.Logic.ModelContextProtocol
{
    internal static partial class PlcLadderDrawing
    {
        /// <summary>Marks the wire an element was drawn for; removed before the drawing is returned.</summary>
        internal const string NetAttribute = "data-net";
        internal const string RightRailNet = "right:";
        /// <summary>Attribute of a drawing whose wires may overlap, because the checked routing did not succeed.</summary>
        internal const string OverlapAttribute = "data-wires";
        private const int LaneStep = 10;

        /// <summary>The grid cell of every instruction and the pins every drawn wire joins.</summary>
        internal sealed class Wiring
        {
            internal Dictionary<string, (int column, int row)> Cells = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            internal List<Net> Nets = new List<Net>();
            /// <summary>How far the routing moved the instructions down.</summary>
            internal Dictionary<string, int> Moved = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        internal sealed class Net
        {
            internal bool Rail, Open, RightRail;
            internal List<(string node, int y, bool output)> Pins = new List<(string, int, bool)>();
        }

        private sealed class Cell
        {
            internal XElement Xml = null!;
            internal string Id = "";
            internal int Column, Row, Left, Right, Top, Bottom, TextLeft, TextRight, MovedDown;
        }

        // One height at which wires may run: a pin height, or a track in the free band above a row.
        private sealed class Level
        {
            internal int Y, Row = -1, Gap = -1;
        }

        // A point on a level: a pin, a rail, or the vertical line of the same net in a channel.
        private sealed class Point
        {
            internal int Channel, Side, X; // Side: -1 left of the channel's lines, 1 right of them, 0 on one of them.
            internal Lane? Lane;
        }

        // One horizontal line of a net.
        private sealed class Run
        {
            internal Level Level = null!;
            internal List<Point> Points = new List<Point>();
        }

        private sealed class Lane
        {
            internal int Channel, X;
            internal List<Run> Runs = new List<Run>();
        }

        private sealed class Route
        {
            internal List<Run> Runs = new List<Run>();
            internal List<Lane> Lanes = new List<Lane>();

            internal Run Add(Level level, IEnumerable<Point> points)
            {
                var run = new Run { Level = level, Points = points.ToList() };
                Runs.Add(run);
                return run;
            }

            internal Lane Join(int channel, IEnumerable<Run> runs)
            {
                var lane = new Lane { Channel = channel };
                Lanes.Add(lane);
                foreach (var run in runs) Join(lane, run);
                return lane;
            }

            internal static void Join(Lane lane, Run run)
            {
                if (lane.Runs.Contains(run)) return;
                lane.Runs.Add(run);
                run.Points.Add(new Point { Channel = lane.Channel, Lane = lane });
            }

            /// <summary>Whether the horizontal line leaves the vertical one to the left (-1) or right (1).</summary>
            internal static bool Reaches(Lane lane, Run run, int side) => run.Points.Any(p => p.Lane != lane
                && (p.Channel == lane.Channel ? p.Side == side : Math.Sign(p.Channel - lane.Channel) == side));
        }

        private static (string net, bool vertical, int at, int from, int to)[] Segments(XElement svg) => svg.Elements()
            .Where(e => e.Attribute(NetAttribute) != null && (string?)e.Attribute("class") is "wire" or "branch").Select(e =>
            {
                var m = Regex.Match((string)e.Attribute("d")!, @"^M (-?\d+) (-?\d+) ([HV]) (-?\d+)$");
                int Part(int group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
                int x = Part(1), y = Part(2), to = Part(4);
                return m.Groups[3].Value == "V" ? ((string)e.Attribute(NetAttribute)!, true, x, Math.Min(y, to), Math.Max(y, to))
                    : ((string)e.Attribute(NetAttribute)!, false, y, Math.Min(x, to), Math.Max(x, to));
            }).Where(s => s.Item4 < s.Item5).ToArray();

        /// <summary>
        /// Routes the wires of a drawing that shows a false connection. False leaves the caller with its former drawing: the routing
        /// gave up, or its result did not pass the same check.
        /// </summary>
        internal static bool TryRouteWires(XElement svg, Wiring wiring)
        {
            try { return RouteWires(svg, wiring) && !NeedsRouting(svg, wiring); }
            catch (Exception error) when (error is not OutOfMemoryException) { return false; }
        }

        // Whether the lines drawn for every net join all of its pins.
        private static bool JoinsAllPins((string net, bool vertical, int at, int from, int to)[] segments, Wiring wiring,
            Dictionary<string, Cell> cells, int rightRail)
        {
            var byNet = segments.ToLookup(s => s.net, StringComparer.Ordinal);
            static bool On((string net, bool vertical, int at, int from, int to) s, int x, int y)
                => s.vertical ? s.at == x && s.from <= y && y <= s.to : s.at == y && s.from <= x && x <= s.to;
            for (int index = 0; index < wiring.Nets.Count; index++)
            {
                var net = wiring.Nets[index];
                var lines = byNet[index.ToString(CultureInfo.InvariantCulture)].ToArray();
                var pins = net.Pins.Select(p => (x: p.output ? cells[p.node].Right : cells[p.node].Left, y: p.y + cells[p.node].MovedDown)).Distinct()
                    .ToArray();
                // Spread from the rail, or from the first pin, over every line that shares an end with a reached one.
                var reached =
                    new HashSet<int>(Enumerable.Range(0, lines.Length).Where(i => net.Rail ? On(lines[i], 24, lines[i].vertical ? lines[i].from : lines[i].at)
                    : On(lines[i], pins[0].x, pins[0].y)));
                var next = new Queue<int>(reached);
                while (next.Count > 0)
                {
                    var line = lines[next.Dequeue()];
                    for (int i = 0; i < lines.Length; i++)
                        if (!reached.Contains(i) && (Ends(line).Any(p => On(lines[i], p.x, p.y)) || Ends(lines[i]).Any(p => On(line, p.x, p.y))))
                        {
                            reached.Add(i);
                            next.Enqueue(i);
                        }
                }
                if (!pins.All(p => reached.Any(i => On(lines[i], p.x, p.y)))) return false;
            }
            return segments.Where(s => s.net.StartsWith(RightRailNet, StringComparison.Ordinal)).GroupBy(s => s.net)
                .All(net => net.Any(s => s.to == rightRail));

            static (int x, int y)[] Ends((string net, bool vertical, int at, int from, int to) s)
                => s.vertical ? new[] { (s.at, s.from), (s.at, s.to) } : new[] { (s.from, s.at), (s.to, s.at) };
        }

        /// <summary>
        /// Whether lines of different wires run along or touch each other, or a wire runs through an instruction, so that the
        /// drawing shows a connection the program does not have; or a wire hides a text or misses a pin. Wires that merely cross are clear.
        /// </summary>
        internal static bool NeedsRouting(XElement svg, Wiring wiring)
        {
            var segments = Segments(svg);
            foreach (var line in segments.GroupBy(s => (s.vertical, s.at)))
            {
                var ordered = line.OrderBy(s => s.from).ToArray();
                for (int i = 0; i < ordered.Length; i++)
                    for (int j = i + 1; j < ordered.Length && ordered[j].from <= ordered[i].to; j++)
                        if (ordered[i].net != ordered[j].net && !(line.Key is (true, 24))) return true;
            }
            foreach (var h in segments.Where(s => !s.vertical))
                foreach (var v in segments
                        .Where(s => s.vertical && s.net != h.net && s.at != 24 && s.at >= h.from && s.at <= h.to && h.at >= s.from && h.at <= s.to))
                    if (v.at == h.from || v.at == h.to || h.at == v.from || h.at == v.to) return true;
            foreach (var dot in svg.Elements().Where(e => (string?)e.Attribute("class") == "junction"))
            {
                int x = (int)dot.Attribute("cx")!, y = (int)dot.Attribute("cy")!;
                string? net = (string?)dot.Attribute(NetAttribute);
                var under = segments.Where(s => s.vertical ? s.at == x && s.from <= y && y <= s.to : s.at == y && s.from <= x && x <= s.to).ToArray();
                if (x != 24 && (under.Length == 0 || under.Any(s => s.net != net))) return true;
            }
            var cells = Cells(svg, null);
            foreach (var cell in cells) cell.MovedDown = wiring.Moved.TryGetValue(cell.Id, out int down) ? down : 0;
            if (!JoinsAllPins(segments, wiring, cells.ToDictionary(c => c.Id, StringComparer.Ordinal), (int)svg.Attribute("width")!)) return true;
            bool Through(int left, int top, int right, int bottom) => segments.Any(s => s.vertical
                ? s.at > left && s.at < right && s.from < bottom && s.to > top : s.at > top && s.at < bottom && s.from < right && s.to > left);
            return cells.Any(c => Through(c.Left, c.Top, c.Right, c.Bottom)) || svg.Descendants(svg.Name.Namespace + "text").Any(text =>
            {
                var lines = text.HasElements ? text.Elements().Select(e => e.Value).ToArray() : new[] { text.Value };
                int x = (int)text.Attribute("x")!, y = (int)text.Attribute("y")!;
                return lines.Select((line, i) => (width: TextWidth(line), y: y + i * 16)).Any(line =>
                {
                    int left = (string?)text.Attribute("text-anchor") switch { "end" => x - line.width, "middle" => x - line.width / 2, _ => x };
                    return Through(left, line.y - 9, left + line.width, line.y + 3);
                });
            });
        }

        // Without wiring the box or symbol alone; with it the cell of the grid and the room its texts and pins take as well.
        private static Cell[] Cells(XElement svg, Wiring? wiring) => svg.Descendants().Where(e => e.Attribute("data-uid") != null).Select(node =>
        {
            var cell = new Cell { Xml = node, Id = (string)node.Attribute("data-uid")! };
            var box = node.Elements().FirstOrDefault(e => (string?)e.Attribute("class") == "box");
            if (box != null)
            {
                cell.Left = (int)box.Attribute("x")!; cell.Right = cell.Left + (int)box.Attribute("width")!;
                cell.Top = (int)box.Attribute("y")!; cell.Bottom = cell.Top + (int)box.Attribute("height")!;
            }
            else
            {
                var leads = Regex.Matches((string)node.Elements().First(e => (string?)e.Attribute("class") == "symbol").Attribute("d")!,
                    @"M (-?\d+) (-?\d+) H (-?\d+)").Cast<Match>().ToArray();
                int Part(Match m, int group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
                cell.Left = Part(leads[0], 1); cell.Right = Part(leads[1], 3);
                cell.Top = Part(leads[0], 2) - 12; cell.Bottom = cell.Top + 24;
            }
            if (wiring == null) return cell;
            int pins = box == null ? 0 : 24;
            cell.TextLeft = cell.Left - pins; cell.TextRight = cell.Right + pins;
            cell.Top -= 8; cell.Bottom += 8;
            foreach (var text in node.Descendants(node.Name.Namespace + "text"))
            {
                int lines = Math.Max(1, text.Elements().Count()), y = (int)text.Attribute("y")!;
                cell.Top = Math.Min(cell.Top, y - 10); cell.Bottom = Math.Max(cell.Bottom, y + (lines - 1) * 16 + 4);
            }
            (cell.TextLeft, cell.TextRight) = PlcProgramRenderer.LabelExtent(node, cell.TextLeft, cell.TextRight);
            (cell.Column, cell.Row) = wiring.Cells[(string)node.Attribute("data-uid")!];
            return cell;
        }).ToArray();

        /// <summary>
        /// Draws the wires again with one vertical line for each net between two columns. A wire that would run through an
        /// instruction or along another wire takes a free band between the rows. Columns and rows move apart where the lines need room.
        /// </summary>
        private static bool RouteWires(XElement svg, Wiring wiring)
        {
            var cells = Cells(svg, wiring);
            var columns = cells.Select(c => c.Column).Distinct().OrderBy(c => c).ToList();
            var rows = cells.Select(c => c.Row).Distinct().OrderBy(r => r).ToList();
            foreach (var cell in cells) { cell.Column = columns.IndexOf(cell.Column); cell.Row = rows.IndexOf(cell.Row); }
            var byId = cells.ToDictionary(c => (string)c.Xml.Attribute("data-uid")!, StringComparer.Ordinal);
            // A pin that the drawing continues to the right rail is a net of its own.
            var nets = wiring.Nets
                .Concat(svg.Elements().Where(e => ((string?)e.Attribute(NetAttribute))?.StartsWith(RightRailNet, StringComparison.Ordinal) == true)
                .Select(e => new Net { RightRail = true, Pins = { (((string)e.Attribute(NetAttribute)!).Substring(RightRailNet.Length),
                    int.Parse(((string)e.Attribute("d")!).Split(' ')[2], CultureInfo.InvariantCulture), true) } })).ToArray();
            var levels = new Dictionary<int, Level>();
            var taken = new List<(Level level, int from, int to, Net net)>();
            Level At((string node, int y, bool output) pin)
                => levels.TryGetValue(pin.y, out var level) ? level : levels[pin.y] = new Level { Y = pin.y, Row = byId[pin.node].Row };
            int ChannelOf((string node, int y, bool output) pin) => byId[pin.node].Column + (pin.output ? 1 : 0);
            foreach (var net in nets)
                foreach (var pin in net.Pins) taken.Add((At(pin), ChannelOf(pin), ChannelOf(pin), net));
            bool Clear(Level level, int from, int to, Net net) => !taken.Any(t => t.level == level && t.net != net && t.from <= to && t.to >= from)
                && !cells.Any(c => c.Column >= from && c.Column < to && c.Top <= level.Y && c.Bottom >= level.Y);
            int[] rowTop = rows.Select((_, r) => cells.Where(c => c.Row == r).Min(c => c.Top)).ToArray();
            int[] rowBottom = rows.Select((_, r) => cells.Where(c => c.Row == r).Max(c => c.Bottom)).ToArray();
            int BandStart(int gap) => gap == 0 ? 16 : rowBottom[gap - 1];
            var tracks = Enumerable.Range(0, rows.Count + 1).Select(_ => new List<Level>()).ToArray();
            Level Track(IEnumerable<Run> near)
            {
                int[] heights = near.Where(r => r.Level.Gap < 0).Select(r => r.Level.Y).ToArray();
                int gap = Enumerable.Range(0, tracks.Length).OrderBy(g => heights.Sum(y => Math.Abs(y - BandStart(g)))).First();
                var track = new Level { Gap = gap, Y = BandStart(gap) };
                tracks[gap].Add(track);
                return track;
            }

            var routes = new Dictionary<Net, Route>();
            int last = columns.Count;
            foreach (var net in nets)
            {
                var route = routes[net] = new Route();
                Point End((string node, int y, bool output) pin) => new Point { Channel = ChannelOf(pin), Side = pin.output ? -1 : 1,
                    X = pin.output ? byId[pin.node].Right : byId[pin.node].Left };
                var channels = net.Pins.Distinct().GroupBy(ChannelOf).OrderBy(g => g.Key).ToArray();
                if (net.Open) { route.Add(At(net.Pins[0]), new[] { End(net.Pins[0]) }); continue; }
                if (net.Rail || net.RightRail)
                {
                    int rail = net.Rail ? 0 : last;
                    Point Rail() => new Point { Channel = rail, Side = net.Rail ? -1 : 1, X = net.Rail ? 24 : int.MaxValue };
                    foreach (var channel in channels)
                    {
                        int from = Math.Min(rail, channel.Key), to = Math.Max(rail, channel.Key);
                        var blocked = new List<Run>();
                        foreach (var pins in channel.GroupBy(At))
                        {
                            var run = route.Add(pins.Key, pins.Select(End));
                            if (!Clear(run.Level, from, to, net)) { blocked.Add(run); continue; }
                            taken.Add((run.Level, from, to, net));
                            run.Points.Add(Rail());
                        }
                        if (blocked.Count > 0) route.Join(channel.Key, blocked.Append(route.Add(Track(blocked), new[] { Rail() })).ToArray());
                    }
                    continue;
                }
                Run? link = null;
                if (channels.Length > 1)
                {
                    int from = channels[0].Key, to = channels[channels.Length - 1].Key;
                    var level = net.Pins.OrderBy(p => p.output ? 0 : 1).Select(At).FirstOrDefault(l => Clear(l, from, to, net));
                    link = level == null ? route.Add(Track(net.Pins.Select(p => new Run { Level = At(p) })), Array.Empty<Point>())
                        : route.Add(level, net.Pins.Distinct().Where(p => At(p) == level).Select(End));
                    if (level != null) taken.Add((level, from, to, net));
                }
                foreach (var channel in channels)
                {
                    var runs = channel.GroupBy(At).Where(pins => pins.Key != link?.Level).Select(pins => route.Add(pins.Key, pins.Select(End))).ToList();
                    if (link != null && runs.Count > 0) runs.Add(link);
                    if (runs.Count > 1) route.Join(channel.Key, runs);
                }
            }

            var lanes = Enumerable.Range(0, last + 1).Select(channel => OrderLanes(channel, routes, Track)).ToArray();
            if (lanes.Any(ordered => ordered == null)) return false;
            // Rows first: their distance does not depend on the columns.
            int[] rowShift = new int[rows.Count];
            int down = 0;
            for (int gap = 0; gap < tracks.Length; gap++)
            {
                int start = BandStart(gap) + down, need = tracks[gap].Count == 0 ? 0 : (tracks[gap].Count + 1) * LaneStep;
                for (int i = 0; i < tracks[gap].Count; i++) tracks[gap][i].Y = start + (i + 1) * LaneStep;
                if (gap < rows.Count) down += Math.Max(0, need - (rowTop[gap] - BandStart(gap)));
                else down += need;
                if (gap < rows.Count) rowShift[gap] = down;
            }
            foreach (var level in levels.Values) level.Y += rowShift[level.Row];
            SortLanes(lanes!, routes);
            int[] columnShift = new int[columns.Count + 1];
            int across = 0, width = (int)svg.Attribute("width")!;
            for (int channel = 0; channel <= last; channel++)
            {
                int start = (channel == 0 ? 24 : cells.Where(c => c.Column == channel - 1).Max(c => c.TextRight)) + across;
                int end = (channel == last ? width : cells.Where(c => c.Column == channel).Min(c => c.TextLeft)) + across;
                int need = lanes[channel]!.Count == 0 ? 0 : (lanes[channel]!.Count + 1) * LaneStep;
                if (need > end - start) { across += need - (end - start); end = start + need; }
                columnShift[channel] = across;
                int first = channel == last ? start + LaneStep : (start + end - (lanes[channel]!.Count - 1) * LaneStep) / 2;
                for (int i = 0; i < lanes[channel]!.Count; i++) lanes[channel]![i].X = first + i * LaneStep;
            }
            width += across;
            int height = (int)svg.Attribute("height")! + down;
            foreach (var cell in cells)
            {
                Move(cell.Xml, columnShift[cell.Column], rowShift[cell.Row]);
                wiring.Moved[cell.Id] = rowShift[cell.Row];
            }
            foreach (var pair in routes)
                foreach (var point in pair.Value.Runs.SelectMany(run => run.Points))
                    if (point.Lane != null) point.X = point.Lane.X;
                    else if (point.X == int.MaxValue) point.X = width;
                    else if (point.X != 24) point.X += columnShift[point.Side < 0 ? point.Channel - 1 : point.Channel];
            foreach (var old in svg.Elements().Where(e => e.Attribute(NetAttribute) != null).ToArray()) old.Remove();
            var rails = svg.Elements().Where(e => (string?)e.Attribute("class") == "power-rail").ToArray();
            rails[0].AddAfterSelf(nets.SelectMany((net, i) => Draw(svg.Name.Namespace, net, routes[net], i < wiring.Nets.Count
                ? i.ToString(CultureInfo.InvariantCulture) : RightRailNet + net.Pins[0].node)).ToArray());
            for (int i = 0; i < rails.Length; i++) rails[i].SetAttributeValue("d", $"M {(i == 0 ? 24 : width)} 16 V {height - 16}");
            svg.SetAttributeValue("width", width); svg.SetAttributeValue("height", height);
            svg.SetAttributeValue("viewBox", $"0 0 {width} {height}");
            if (width > 640) svg.SetAttributeValue("style", $"width:{width}px;max-width:none");
            return true;
        }

        // Two nets that meet at one pin height need their lines in the order of the pins. Where nets ask for both orders, one of
        // them changes the height between two lines.
        // Every round places one line or divides one, and a line is divided once at most. Null when the pins allow no order.
        private static List<Lane>? OrderLanes(int channel, Dictionary<Net, Route> routes, Func<IEnumerable<Run>, Level> track)
        {
            var open = routes.Values.SelectMany(r => r.Lanes.Where(l => l.Channel == channel).Select(lane => (route: r, lane))).ToList();
            var ordered = new List<Lane>();
            int divisions = open.Count;
            while (open.Count > 0)
            {
                // At each height at most one line has its pin on the left and one on the right.
                var sides = new[] { new Dictionary<Level, Lane>(), new Dictionary<Level, Lane>() };
                foreach (var (_, lane) in open)
                    foreach (var run in lane.Runs)
                        for (int side = 0; side < 2; side++)
                            if (Route.Reaches(lane, run, side * 2 - 1))
                            {
                                if (sides[side].TryGetValue(run.Level, out var other) && other != lane) return null;
                                sides[side][run.Level] = lane;
                            }
                bool Meets(Lane lane, int side) => lane.Runs.Any(run => Route.Reaches(lane, run, side * 2 - 1)
                    && sides[1 - side].TryGetValue(run.Level, out var other) && other != lane);
                var free = open.Where(a => !Meets(a.lane, 1)).ToArray();
                if (free.Length > 0)
                {
                    foreach (var next in free) { open.Remove(next); ordered.Add(next.lane); }
                    continue;
                }
                if (divisions-- == 0) return null;
                var divided = open.First(a => Meets(a.lane, 0));
                var (route, left) = divided;
                var both = left.Runs.FirstOrDefault(run => Route.Reaches(left, run, -1) && Route.Reaches(left, run, 1))
                    ?? route.Add(track(left.Runs), Array.Empty<Point>());
                var moved = left.Runs.Where(run => Route.Reaches(left, run, 1) && !Route.Reaches(left, run, -1)).ToArray();
                if (moved.Length == 0) return null;
                foreach (var run in moved)
                {
                    left.Runs.Remove(run);
                    run.Points.RemoveAll(p => p.Lane == left);
                }
                Route.Join(left, both);
                open.Remove(divided); ordered.Insert(0, left);
                open.Add((route, route.Join(channel, moved.Append(both).ToArray())));
            }
            return ordered;
        }

        private static bool MustPrecede(Lane first, Lane second) => first.Runs.Any(a => second.Runs.Any(b => a.Level == b.Level
            && Route.Reaches(first, a, -1) && Route.Reaches(second, b, 1)));

        // Exchanges neighbouring lines while that removes crossings and no pin height forbids it.
        private static void SortLanes(List<Lane>[] channels, Dictionary<Net, Route> routes)
        {
            var owner = routes.Values.SelectMany(r => r.Lanes.Select(lane => (lane, r))).ToDictionary(p => p.lane, p => p.r);
            int Crossings(Lane left, Lane right) => Count(left, right, -1) + Count(right, left, 1);
            // The lines of "to" that leave on one side and cross the vertical line "over".
            int Count(Lane over, Lane to, int side)
            {
                int top = over.Runs.Min(r => r.Level.Y), bottom = over.Runs.Max(r => r.Level.Y);
                return to.Runs.Count(r => r.Level.Y > top && r.Level.Y < bottom && Route.Reaches(to, r, side));
            }
            // The order only saves crossings, so the search may stop early in a very large network.
            int steps = 1_000_000;
            foreach (var lanes in channels)
                for (int pass = 0, changed = 1; changed != 0 && pass < lanes.Count; pass++)
                {
                    changed = 0;
                    for (int i = 1; i < lanes.Count && steps > 0; i++, steps--)
                    {
                        Lane a = lanes[i - 1], b = lanes[i];
                        if (owner[a] == owner[b] || MustPrecede(a, b) || Crossings(b, a) >= Crossings(a, b)) continue;
                        lanes[i - 1] = b; lanes[i] = a; changed = 1;
                    }
                }
        }

        private static IEnumerable<XElement> Draw(XNamespace ns, Net net, Route route, string tag)
        {
            XElement Line(string kind, string path) =>
                new XElement(ns + "path", new XAttribute("class", kind), new XAttribute("d", path), new XAttribute(NetAttribute, tag));
            if (net.Open)
            {
                var (level, points) = (route.Runs[0].Level, route.Runs[0].Points);
                int x = points[0].X - points[0].Side * 18;
                yield return Line("wire", $"M {points[0].X} {level.Y} H {x}");
                yield return new XElement(ns + "circle", new XAttribute("class", "open-pin"), new XAttribute("cx", x), new XAttribute("cy", level.Y),
                        new XAttribute("r", "3"), new XAttribute(NetAttribute, tag));
                yield break;
            }
            foreach (var run in route.Runs)
            {
                // A line ends at every point of its net, as in the other drawings; lines that only cross have no end in common.
                int[] stops = run.Points.Select(p => p.X).Distinct().OrderBy(x => x).ToArray();
                for (int i = 1; i < stops.Length; i++) yield return Line("wire", $"M {stops[i - 1]} {run.Level.Y} H {stops[i]}");
            }
            foreach (var lane in route.Lanes)
            {
                int top = lane.Runs.Min(r => r.Level.Y), bottom = lane.Runs.Max(r => r.Level.Y);
                if (top < bottom) yield return Line("branch", $"M {lane.X} {top} V {bottom}");
                foreach (var run in lane.Runs)
                {
                    int ways = (run.Points.Any(p => p.X < lane.X) ? 1 : 0) + (run.Points.Any(p => p.X > lane.X) ? 1 : 0)
                        + (run.Level.Y > top ? 1 : 0) + (run.Level.Y < bottom ? 1 : 0);
                    if (ways > 2) yield return new XElement(ns + "circle", new XAttribute("class", "junction"), new XAttribute("cx", lane.X),
                        new XAttribute("cy", run.Level.Y), new XAttribute("r", "2.5"), new XAttribute(NetAttribute, tag));
                }
            }
        }

        private static void Move(XElement node, int right, int down)
        {
            if (right == 0 && down == 0) return;
            foreach (var element in node.Descendants())
            {
                foreach (var (name, by) in new[] { ("x", right), ("cx", right), ("y", down), ("cy", down) })
                    if (element.Attribute(name) != null) element.SetAttributeValue(name, (int)element.Attribute(name)! + by);
                if (element.Attribute("d") != null) element.SetAttributeValue("d", PlcProgramRenderer.ShiftPath((string)element.Attribute("d")!, right, down));
            }
        }
    }
}
