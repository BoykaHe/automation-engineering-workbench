using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaGitAddIn.Models.Lad;
using TiaGitAddIn.Models.Sact;
using TiaGitAddIn.Services;
using TiaGitAddIn.Services.SimaticMl;

namespace TiaMcp.Logic.ModelContextProtocol
{
    internal static partial class PlcLadderDrawing
    {
        private sealed class DiagramPin
        {
            internal string Name = "", Label = "", Value = "", Type = "";
            internal bool Output, Connected, Open, Assigned;
            internal string Mark = ""; // OpenPinClass or UnresolvedPinClass when the pin has no operand to show.
            internal int Y;
        }

        private sealed class DiagramNode
        {
            internal XElement Xml = null!;
            internal string Id = "", Name = "", Title = "", Symbol = "", Operand = "", LowerOperand = "", Instance = "", Comment = "", Finding = "", Preset =
                "";
            internal List<DiagramPin> Pins = new List<DiagramPin>();
            internal int Column, Row, X, Y, Left, Right, Top, Bottom, BoxWidth, Above, Below, CellWidth, LeftExtent, RightExtent, Resize;
            // Distance of each pin row from the first one, and the room a centred operand needs beyond the outer rows.
            internal int[] PinRows = Array.Empty<int>();
            internal int PinSpan, RowsAbove, RowsBelow;
            internal bool IsBox => Symbol.Length == 0;
            internal bool IsCall => Xml.Name.LocalName == "Call";
            /// <summary>A block call on the enable line spaces its pin rows by their own text and centres the operands on their pins.</summary>
            internal bool HasOwnRowHeights => IsCall && Pins.Any(p => p.Name.Equals("en", StringComparison.OrdinalIgnoreCase)
                || p.Name.Equals("eno", StringComparison.OrdinalIgnoreCase));
            internal int SymbolHalfWidth => Symbol == "compare" ? 42 : Symbol == "not" ? 36 : 30;
            internal IEnumerable<DiagramPin> Side(bool output) => Pins.Where(p => p.Output == output);
        }

        private static readonly HashSet<string> BoxInstructions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Move", "Add", "Sub", "Mul", "Div", "Mod", "Inc", "Dec", "Neg", "Abs", "Calculate", "Convert", "Conv",
            "And", "Xor", "Invert", "Shl", "Shr", "Rol", "Ror", "Min", "Max", "Limit", "Sel", "Mux", "Demux",
            "Sqr", "Sqrt", "Exp", "Ln", "Sin", "Cos", "Tan", "Asin", "Acos", "Atan", "Trunc", "Round", "Ceil", "Floor",
            "FillBlockI", "MoveBlockI", "Chars_TO_Strg", "RCV_PTP",
            "Scale_X", "Norm_X", "TON", "TOF", "TP", "TONR", "CTU", "CTD", "CTUD", "PBox", "NBox"
        };

        // Instructions whose TIA box names only the destination type below the title.
        private static readonly HashSet<string> DestinationTypeOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Chars_TO_Strg" };

        /// <summary>Class of the mark beside an unconnected data pin. The mark is a drawing symbol, never a value of the export.</summary>
        internal const string OpenPinClass = "pin-open";
        private const string OpenPinMark = "×";

        /// <summary>Class of the mark beside a pin whose operand is missing from the export.</summary>
        internal const string UnresolvedPinClass = "pin-unresolved";
        private const string UnresolvedPinMark = "?";

        /// <summary>The fixed width the presentation gives a TON box.</summary>
        internal const int TimerWidth = 150;

        internal static string NetworkSvg(NetworkSourceDefinition network, Func<string, string?> callLink, ISet<string>? unknownParts = null)
            => NetworkSvg(SafeXml.ParseElement(network.RawXml!), callLink, unknownParts, out _, out _);

        internal static string NetworkSvg(XElement xml, Func<string, string?> callLink, ISet<string>? unknownParts, out bool compact,
            out Wiring wiring)
        {
            wiring = new Wiring();
            if (xml.Name.LocalName != "FlgNet") throw new ArgumentException("Expected one FlgNet network.");
            var elements = xml.Elements().Where(e => e.Name.LocalName == "Parts").Elements()
                .Where(e => e.Name.LocalName is "Call" or "Part").ToArray();
            if (elements.Length > PlcProgramRenderer.MaxElements) throw new ArgumentException("Network exceeds the rendering element limit.");
            var wires = xml.Descendants().Where(e => e.Name.LocalName == "Wire").ToArray();
            var routingIds =
                new HashSet<string>(elements.Where(e => IsRoutingPart(e, wires)).Select(e => (string)e.Attribute("UId")!), StringComparer.Ordinal);
            var joinedWires = JoinRoutingWires(routingIds, wires).ToArray();
            var accesses = xml.Descendants().Where(e => e.Name.LocalName == "Access" && e.Attribute("UId") != null)
                .GroupBy(e => (string)e.Attribute("UId")!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => LadTextRenderer.Operand(g.First()), StringComparer.Ordinal);
            var nodes = new List<DiagramNode>();
            foreach (var element in elements)
            {
                string id = (string?)element.Attribute("UId") ?? throw new ArgumentException("Instruction UId is missing.");
                if (routingIds.Contains(id)) continue;
                var comment = element.Elements().FirstOrDefault(e => e.Name.LocalName == "Comment");
                var call = element.Descendants().FirstOrDefault(e => e.Name.LocalName == "CallInfo");
                var instance = element.Descendants().FirstOrDefault(e => e.Name.LocalName == "Instance");
                var node = new DiagramNode { Xml = element, Id = id, Name = (string?)call?.Attribute("Name") ?? (string?)element.Attribute("Name") ?? "?",
                    Comment = comment == null ? "" : string.Join(" ", comment.DescendantNodes().OfType<XText>()
                        .Select(t => t.Value.Trim()).Where(t => t.Length > 0)),
                    Instance = instance == null ? "" : LadTextRenderer.Operand(instance).text };
                node.Symbol = SymbolKind(element);
                node.Title = node.IsCall ? node.Name : node.Name switch
                {
                    "PBox" => "P_TRIG", "NBox" => "N_TRIG", "FillBlockI" => "FILL_BLK", "MoveBlockI" => "MOVE_BLK",
                    "Chars_TO_Strg" => "Chars_TO_Strg", _ => BoxInstructions.Contains(node.Name) ? node.Name.ToUpperInvariant() : node.Name
                };
                var types = element.Descendants().Where(e => e.Name.LocalName == "TemplateValue" && (string?)e.Attribute("Type") == "Type").ToArray();
                // TIA heads a destination-typed conversion box with its destination type only.
                var destination = DestinationTypeOnly.Contains(node.Name) && !node.IsCall
                    ? types.FirstOrDefault(e => (string?)e.Attribute("Name") == "DstType") : null;
                node.Preset = destination?.Value ?? string.Join(" → ", types.Select(e => e.Value).Distinct());
                if (!node.IsCall && node.IsBox && !BoxInstructions.Contains(node.Name)) unknownParts?.Add(node.Name);
                var parameters = element.Descendants().Where(e => e.Name.LocalName == "Parameter").ToArray();
                var pinNames = DefaultPins(node).Concat(parameters.Select(e => (string?)e.Attribute("Name") ?? ""))
                    .Concat(wires.SelectMany(w => w.Elements().Where(e => e.Name.LocalName == "NameCon" && (string?)e.Attribute("UId") == id)
                        .Select(e => (string?)e.Attribute("Name") ?? ""))).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (string name in pinNames)
                {
                    var declaration = parameters.FirstOrDefault(p => string.Equals((string?)p.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase));
                    string section = (string?)declaration?.Attribute("Section") ?? "";
                    var pin = new DiagramPin { Name = name, Output = section == "Output" || section == "Return"
                        || (section.Length == 0 && IsOutputPin(node.Name, name)), Type = (string?)declaration?.Attribute("Type") ?? "" };
                    pin.Label = name.Equals("pre", StringComparison.OrdinalIgnoreCase) ? "" : PinLabel(node, name);
                    // A vendor pin without declaration or standard terminal name has no proven data direction.
                    if (section.Length == 0 && node.IsBox && !BoxInstructions.Contains(node.Name) && !pin.Output
                        && !name.Equals("en", StringComparison.OrdinalIgnoreCase) && !name.Equals("pre", StringComparison.OrdinalIgnoreCase)
                        && !NumberedPin(name, "in")) pin.Label += " (?)";
                    if (node.Name == "PBox" || node.Name == "NBox") pin.Label = name.Equals("in", StringComparison.OrdinalIgnoreCase) ? "CLK" : name
                        .Equals("out", StringComparison.OrdinalIgnoreCase) ? "Q" : pin.Label;
                    foreach (var wire in wires
                            .Where(w => w.Elements()
                                .Any(e => e.Name.LocalName == "NameCon" && (string?)e.Attribute("UId") == id && string
                                    .Equals((string?)e.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase))))
                    {
                        pin.Open |= wire.Elements().Any(e => e.Name.LocalName == "OpenCon" || e.Name.LocalName == "Openbranch");
                        pin.Connected |= wire.Elements()
                            .Any(e => e.Name.LocalName == "Powerrail" || e.Name.LocalName == "NameCon" && ((string?)e.Attribute("UId") != id
                                || !string.Equals((string?)e.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase)));
                        var access = wire.Elements().FirstOrDefault(e => e.Name.LocalName == "IdentCon");
                        pin.Assigned |= access != null;
                        if (access == null || !accesses.TryGetValue((string?)access.Attribute("UId") ?? "", out var value)) continue;
                        pin.Value = value.text;
                        if (name.Equals("operand", StringComparison.OrdinalIgnoreCase))
                        {
                            node.Operand = value.text;
                            if (node.Symbol.StartsWith("contact-", StringComparison.Ordinal) && value.literal)
                            {
                                bool truth = value.text == "1" || value.text.Equals("true", StringComparison.OrdinalIgnoreCase);
                                bool falsity = value.text == "0" || value.text.Equals("false", StringComparison.OrdinalIgnoreCase);
                                node.Finding = truth || falsity
                                    ? ((truth != (node.Symbol == "contact-nc")) ? "Finding: constant closed contact" : "Finding: constant open contact")
                                    : "Finding: constant contact";
                            }
                        }
                    }
                    if (node.Symbol == "compare" && name.Equals("in1", StringComparison.OrdinalIgnoreCase)) node.Operand = pin.Value;
                    if (node.Symbol == "compare" && name.Equals("in2", StringComparison.OrdinalIgnoreCase)) node.LowerOperand = pin.Value;
                    bool edge = node.Symbol.EndsWith("positive", StringComparison.Ordinal) || node.Symbol.EndsWith("negative", StringComparison.Ordinal) || node
                        .Name == "PBox" || node.Name == "NBox";
                    if (edge && name.Equals("bit", StringComparison.OrdinalIgnoreCase)) node.LowerOperand = pin.Value;
                    else if (!name.Equals("operand", StringComparison.OrdinalIgnoreCase)) node.Pins.Add(pin);
                }
                // A pre connector carries rung flow, not a visible parameter. Route it through EN or the Boolean entry.
                var pre = node.Pins.FirstOrDefault(p => p.Name.Equals("pre", StringComparison.OrdinalIgnoreCase));
                var entry = EntryPin(node);
                if (pre != null && entry != null)
                {
                    entry.Connected |= pre.Connected; entry.Open |= pre.Open; entry.Assigned |= pre.Assigned;
                    if (entry.Value.Length == 0) entry.Value = pre.Value;
                    if (!node.IsCall && !BoxInstructions.Contains(node.Name) && !entry.Name.Equals("en", StringComparison.OrdinalIgnoreCase)) entry.Label = "";
                    node.Pins.RemoveAll(p => p.Name.Equals("pre", StringComparison.OrdinalIgnoreCase));
                }
                // Actual XML names/sections take precedence over the comparison layout's generic IN/OUT labels.
                node.Pins = node.Pins
                    .OrderBy(p => p.Name.Equals("en", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("eno", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ToList();
                // An explicitly open power-flow pin keeps its open wire end; every other box pin without a wire or operand is marked
                // as unconnected, and a wired operand that the export does not contain as unresolved.
                if (node.IsBox)
                    foreach (var pin in node.Pins.Where(p => !p.Connected && p.Value.Length == 0
                        && (p.Assigned || !(p.Open && (p.Output ? IsFlowOutput(p.Name) : p == entry)))))
                    {
                        pin.Mark = pin.Assigned ? UnresolvedPinClass : OpenPinClass;
                        pin.Value = pin.Assigned ? UnresolvedPinMark : OpenPinMark;
                    }
                Measure(node);
                nodes.Add(node);
            }
            // Contract pure routing before applying the shared layout, so routing names cannot become false roots.
            var layout = NetworkLayout(nodes, joinedWires);
            var positions = layout.Elements.ToDictionary(e => e.UId, StringComparer.Ordinal);
            var cells = new HashSet<(int column, int row)>();
            int nextRow = layout.Elements.Select(e => e.Row).DefaultIfEmpty(-1).Max() + 1;
            foreach (var node in nodes)
            {
                positions.TryGetValue(node.Id, out var position);
                node.Column = position?.Column ?? 1;
                node.Row = position?.Row ?? nextRow++;
                // With feedback or a merge at the rail the layout can give two instructions one cell; the second takes a row of its own.
                if (!cells.Add((node.Column, node.Row))) cells.Add((node.Column, node.Row = nextRow++));
                wiring.Cells[node.Id] = (node.Column, node.Row);
            }
            var byId = nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            int width = 52;
            var occupied = new List<(int center, int left, int right, int resize)>();
            foreach (var column in nodes.GroupBy(n => n.Column).OrderBy(g => g.Key))
            {
                int cellWidth = column.Max(n => n.CellWidth);
                foreach (var node in column) node.X = width + cellWidth / 2;
                occupied.Add((width + cellWidth / 2, column.Max(n => n.LeftExtent), column.Max(n => n.RightExtent), column.Max(n => n.Resize)));
                width += cellWidth;
            }
            width = Math.Max(640, width + 28);
            // Compacting only the node centres used to squeeze unscaled pin labels into the neighbouring box.
            // The first column must likewise keep its left labels clear of the left rail.
            compact = occupied.Count == 0
                || (long)(occupied[0].center - 24) * (640 - 48) >= (long)(occupied[0].left + Math.Max(2, 8 - occupied[0].resize)) * (width - 48);
            for (int i = 1; i < occupied.Count && compact; i++)
            {
                var prev = occupied[i - 1];
                var next = occupied[i];
                int gap = Math.Max(2, 12 - prev.resize - next.resize);
                if ((long)(next.center - prev.center) * (640 - 48) < (long)(prev.right + next.left + gap) * (width - 48))
                    compact = false;
            }
            int height = 22;
            foreach (var row in nodes.GroupBy(n => n.Row).OrderBy(g => g.Key))
            {
                int above = row.Max(n => n.Above), below = row.Max(n => n.Below);
                foreach (var node in row)
                {
                    node.Y = height + above;
                    node.Left = node.X - (node.IsBox ? node.BoxWidth / 2 : node.SymbolHalfWidth);
                    node.Right = node.X + (node.IsBox ? node.BoxWidth / 2 : node.SymbolHalfWidth);
                    node.Top = node.Y - node.RowsAbove - HeaderHeight(node) - 16;
                    node.Bottom = node.Y + node.PinSpan + node.RowsBelow + 18;
                    foreach (bool output in new[] { false, true })
                    {
                        int index = 0;
                        foreach (var pin in node.Side(output)) pin.Y = node.Y + node.PinRows[index++];
                    }
                }
                height += above + below + 28;
            }
            height = CompactNestedBranches(nodes, layout, height);
            height = Math.Max(120, height + 12);
            var b = new StringBuilder();
            b.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" role=\"img\" aria-label=\"Static ladder network\" width=\"").Append(width)
                .Append("\" height=\"").Append(height).Append("\" viewBox=\"0 0 ").Append(width).Append(' ').Append(height).Append("\">");
            Path(b, "power-rail", "M 24 16 V " + (height - 16));
            foreach (var wire in joinedWires) DrawWire(b, wire, byId, wiring.Nets);
            foreach (var node in nodes)
            {
                string? target = node.Xml.Name.LocalName == "Call" ? callLink(node.Name) : null;
                if (target != null) b.Append("<a href=\"").Append(E(target)).Append("\">");
                b.Append("<g data-uid=\"").Append(E(node.Id)).Append("\" class=\"").Append(node.IsBox ? "instruction" : node.Symbol).Append("\"><title>")
                    .Append(E(string.Join("\n", new[] { node.Name, node.Operand, node.Comment, node.Finding }.Where(s => s.Length > 0)))).Append("</title>");
                if (node.IsBox) DrawBox(b, node);
                else DrawSymbol(b, node);
                b.Append("</g>");
                if (target != null) b.Append("</a>");
            }
            return b.Append("</svg>").ToString();
        }

        private static int HeaderHeight(DiagramNode node) => 28 + (Wrap(node.Title, 22).Count() - 1) * 16 + Wrap(node.Preset, 22).Count() * 16;

        internal static int TextWidth(string line) => line.Sum(c => c <= 255 ? 7 : 14);
        private static int LabelWidth(string value, int wrap)
            => Wrap(value, wrap).Select(TextWidth).DefaultIfEmpty(0).Max();

        private static void Measure(DiagramNode node)
        {
            node.BoxWidth = Math
                .Max(132, Math.Min(200, Math.Max(node.Title.Length, node.Pins.Select(p => p.Label.Length * 2).DefaultIfEmpty(0).Max()) * 7 + 28));
            int operandLines = Wrap(node.Operand, 22).Count(), commentLines = Wrap(node.Comment, 24).Count();
            int instanceLines = Wrap(node.Instance, 24).Count();
            MeasurePinRows(node);
            int lowerLines = Wrap(node.LowerOperand, 22).Count();
            node.Above = node.IsBox ? HeaderHeight(node) + 28 + node.RowsAbove + instanceLines * 16
                : Math.Max(42, operandLines * 16 + (node.Symbol == "compare" ? 36 : 22));
            node.Below = node.IsBox ? Math.Max(0, node.PinSpan) + node.RowsBelow + 30
                + (commentLines + lowerLines) * 16
                : Math.Max(34, (commentLines + lowerLines) * 16 + (node.Symbol == "compare" ? 46 : 26));
            int left = node.Side(false).Select(p => LabelWidth(p.Value, 18) + 22).DefaultIfEmpty(28).Max();
            int right = node.Side(true).Select(p => LabelWidth(p.Value, 18) + 22).DefaultIfEmpty(28).Max();
            int symbolText = Math.Max(LabelWidth(node.LowerOperand, 22), Math.Max(LabelWidth(node.Operand, 22), LabelWidth(node.Comment, 24)));
            int pinNames = node.Side(false).Select(p => LabelWidth(p.Label, 100)).DefaultIfEmpty(0).Max()
                + node.Side(true).Select(p => LabelWidth(p.Label, 100)).DefaultIfEmpty(0).Max();
            node.BoxWidth = Math.Max(node.BoxWidth, Math.Max(pinNames + 24, LabelWidth(node.Title, 22) + 16));
            // The box is centred on whole units, so its edges and its wires only meet when the width is even.
            node.BoxWidth += node.BoxWidth % 2;
            // A TON is later drawn at its own width; that growth may use up the spare distance to the neighbouring column.
            int half = Math.Max(node.BoxWidth, node.Title == "TON" ? TimerWidth : 0) / 2;
            node.Resize = half - node.BoxWidth / 2;
            int boxText = Math.Max(symbolText, Math.Max(LabelWidth(node.Instance, 24), LabelWidth(node.Preset, 22)));
            node.LeftExtent = node.IsBox ? Math.Max(half + left, (boxText + 1) / 2) : Math.Max(node.SymbolHalfWidth, (symbolText + 1) / 2);
            node.RightExtent = node.IsBox ? Math.Max(half + right, (boxText + 1) / 2) : node.LeftExtent;
            node.CellWidth = node.IsBox ? Math.Max(node.BoxWidth + 2 * Math.Max(left, right), boxText) + 24 : Math.Max(140, symbolText + 24);
        }

        // Left and right pins share a row in their order. The pin lies in the middle of a row as high as its longest operand.
        private static void MeasurePinRows(DiagramNode node)
        {
            var sides = new[] { false, true }.Select(output => node.Side(output).Select(p => Wrap(p.Value, 18).Count()).ToArray()).ToArray();
            node.PinRows = new int[sides.Max(side => side.Length)];
            if (!node.HasOwnRowHeights)
            {
                int pitch = Math.Max(28, node.Pins.Select(p => Wrap(p.Value, 18).Count() * 15 + 8).DefaultIfEmpty(28).Max());
                for (int i = 0; i < node.PinRows.Length; i++) node.PinRows[i] = i * pitch;
                node.PinSpan = (node.PinRows.Length - 1) * pitch;
                return;
            }
            int[] heights = node.PinRows.Select((_, i) => Math.Max(28, sides.Max(side => i < side.Length ? side[i] : 0) * 15 + 8)).ToArray();
            for (int i = 1; i < heights.Length; i++) node.PinRows[i] = node.PinRows[i - 1] + heights[i - 1] - heights[i - 1] / 2 + heights[i] / 2;
            node.PinSpan = node.PinRows[heights.Length - 1];
            node.RowsAbove = heights[0] / 2 - 14;
            node.RowsBelow = heights[heights.Length - 1] - heights[heights.Length - 1] / 2 - 14;
        }

        private static string SymbolKind(XElement node)
        {
            if (node.Name.LocalName == "Call") return "";
            bool negated = PlcDocumentationLogic.HasNegatedOperand(node);
            return (string?)node.Attribute("Name") switch
            {
                "Contact" => negated ? "contact-nc" : "contact-no",
                "PContact" or "Contact_P" => "contact-positive", "NContact" or "Contact_N" => "contact-negative",
                "Coil" => negated ? "coil-negated" : "coil",
                "PCoil" => "coil-positive", "NCoil" => "coil-negative",
                "SCoil" or "SetCoil" => "coil-set", "RCoil" or "ResetCoil" => "coil-reset",
                "Not" => "not", "Eq" or "Ne" or "Gt" or "Ge" or "Lt" or "Le" => "compare", _ => ""
            };
        }

        private static bool IsRoutingPart(XElement element, XElement[] wires)
        {
            if (element.Name.LocalName != "Part") return false;
            string name = (string?)element.Attribute("Name") ?? "";
            if (name is "O" or "Or" or "Wire" or "BranchWire") return true;
            // Only contract a bare connector. Any other named instruction may compute a value, even
            // if its only exported pins are in and out (for example an unfamiliar boolean operation).
            if (name.Length > 0 && name != "Connector") return false;
            if (element.Elements().Any(e => e.Name.LocalName != "TemplateValue" || (string?)e.Attribute("Type") != "Cardinality")) return false;
            string? id = (string?)element.Attribute("UId");
            var connected = wires.Where(w => w.Elements().Any(e => e.Name.LocalName == "NameCon" && (string?)e.Attribute("UId") == id)).ToArray();
            if (connected.Any(w => w.Elements().Any(e => e.Name.LocalName == "IdentCon"))) return false;
            var pins = connected.SelectMany(w => w.Elements().Where(e => e.Name.LocalName == "NameCon" && (string?)e.Attribute("UId") == id))
                .Select(e => ((string?)e.Attribute("Name") ?? "").ToLowerInvariant()).ToArray();
            bool Port(string pin, string prefix) => pin.StartsWith(prefix, StringComparison.Ordinal) && pin.Substring(prefix.Length).All(char.IsDigit);
            return pins.Any(p => Port(p, "in")) && pins.Any(p => Port(p, "out")) && pins.All(p => Port(p, "in") || Port(p, "out"));
        }

        private static IEnumerable<XElement> JoinRoutingWires(IEnumerable<string> routingIds, IEnumerable<XElement> wires)
        {
            var joined = wires.ToList();
            foreach (string id in routingIds)
            {
                var connected = joined.Where(w => w.Elements().Any(e => e.Name.LocalName == "NameCon" && (string?)e.Attribute("UId") == id)).ToArray();
                if (connected.Length == 0) continue;
                var connections = connected.SelectMany(w => w.Elements()).Where(e => e.Name.LocalName != "NameCon" || (string?)e.Attribute("UId") != id)
                    .GroupBy(e => e.Name.LocalName + ":" + (string?)e.Attribute("UId") + ":" + (string?)e.Attribute("Name"))
                    .Select(g => new XElement(g.First()));
                var merged = new XElement(connected[0].Name, connections);
                int index = joined.IndexOf(connected[0]);
                joined.RemoveAll(w => connected.Contains(w));
                joined.Insert(index, merged);
            }
            return joined;
        }

        private static LadNetworkLayout NetworkLayout(List<DiagramNode> nodes, XElement[] wires)
        {
            var graph = new Dictionary<string, SactComponentData>(StringComparer.Ordinal);
            if (wires.Any(w => w.Elements().Any(e => e.Name.LocalName == "Powerrail")))
                graph.Add("Powerrail", new SactComponentData { UId = "Powerrail", Name = "BranchWireData", DisplayName = "Powerrail", IsStartElement = true });
            var byId = nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            foreach (var node in nodes)
                graph.Add(node.Id, new SactComponentData { UId = node.Id, Name = "LadBoxData", DisplayName = node.Name, Comment = node.Comment });
            int edge = 0;
            foreach (var wire in wires)
            {
                if (wire.Elements().Any(e => e.Name.LocalName == "IdentCon")) continue;
                var ends = new List<(string id, string pin, bool output)>();
                foreach (var connection in wire.Elements())
                {
                    if (connection.Name.LocalName == "Powerrail") ends.Add(("Powerrail", "", true));
                    else if (connection.Name.LocalName == "NameCon" && byId.TryGetValue((string?)connection.Attribute("UId") ?? "", out var node))
                    {
                        string name = (string?)connection.Attribute("Name") ?? "";
                        var pin = node.Pins.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                        ends.Add((node.Id, name, pin?.Output ?? IsOutputPin(node.Name, name)));
                    }
                }
                // A collapsed merge can have several sources; each contributes an edge to every downstream input.
                foreach (var source in ends.Where(e => e.output))
                    foreach (var target in ends.Where(e => !e.output && e.id != source.id))
                    {
                        string output = "render-" + edge + "-out", input = "render-" + edge++ + "-in";
                        graph[source.id].OutputConnectors.Add(new SactConnectorData { UId = output, PinName = source.pin, PartnerUId = input });
                        graph[target.id].InputConnectors.Add(new SactConnectorData { UId = input, PinName = target.pin, PartnerUId = output });
                    }
            }
            return LadLayoutEngine.LayoutBody(graph, CompareState.Equal);
        }

        private static IEnumerable<string> DefaultPins(DiagramNode node)
        {
            if (node.IsCall || !node.IsBox || !BoxInstructions.Contains(node.Name)) return Array.Empty<string>();
            switch (node.Name.ToUpperInvariant())
            {
                case "FILLBLOCKI": case "MOVEBLOCKI": return new[] { "en", "eno", "in", "count", "out" };
                case "CHARS_TO_STRG": return new[] { "en", "eno", "Chars", "pChars", "Cnt", "Strg" };
                case "RCV_PTP": return new[] { "en", "eno", "EN_R", "PORT", "BUFFER", "NDR", "ERROR", "STATUS", "LENGTH" };
                case "PBOX": case "NBOX": return new[] { "in", "out" };
                case "TON": case "TOF": case "TP": return new[] { "IN", "PT", "Q", "ET" };
                case "TONR": return new[] { "IN", "R", "PT", "Q", "ET" };
                case "CTU": return new[] { "CU", "R", "PV", "Q", "CV" };
                case "CTD": return new[] { "CD", "LD", "PV", "Q", "CV" };
                case "CTUD": return new[] { "CU", "CD", "R", "LD", "PV", "QU", "QD", "CV" };
            }
            var pins = new List<string> { "en", "eno" };
            int count = node.Name.Equals("Move", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
            var cardinality = node.Xml.Elements().FirstOrDefault(e => e.Name.LocalName == "TemplateValue" && (string?)e.Attribute("Type") == "Cardinality");
            if (cardinality != null && int
                    .TryParse(cardinality.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value))
                count = value;
            if (count < 1 || count > PlcProgramRenderer.MaxElements) throw new ArgumentException("Instruction pin cardinality exceeds the render budget.");
            if (node.Name.Equals("Move", StringComparison.OrdinalIgnoreCase))
            {
                pins.Add("in");
                pins.AddRange(Enumerable.Range(1, count).Select(i => "out" + i));
            }
            else if (new[] { "ADD", "SUB", "MUL", "DIV", "MOD", "AND", "XOR" }.Contains(node.Name.ToUpperInvariant()))
            {
                pins.AddRange(Enumerable.Range(1, count).Select(i => "in" + i));
                pins.Add("out");
            }
            return pins;
        }

        // TIA shows an instruction's declared parameter names. The default pin lists above carry that casing; an export name that is
        // not all lower case is already declared. Remaining lower-case instruction names (en, in, out1, count …) are declared in upper case.
        private static string PinLabel(DiagramNode node, string name)
        {
            if (node.IsCall) return name.Equals("en", StringComparison.OrdinalIgnoreCase) || name.Equals("eno", StringComparison.OrdinalIgnoreCase)
                ? name.ToUpperInvariant() : name;
            return name.Any(char.IsUpper) ? name : name.ToUpperInvariant();
        }

        private static DiagramPin? EntryPin(DiagramNode node)
            => node.Pins.FirstOrDefault(p => p.Name.Equals("en", StringComparison.OrdinalIgnoreCase))
                ?? node.Pins.FirstOrDefault(p => !p.Output && (p.Type.Equals("Bool", StringComparison.OrdinalIgnoreCase)
                    || p.Type.Length == 0 && new[] { "IN", "CLK", "CU", "CD" }.Contains(p.Name.ToUpperInvariant())));

        private static bool IsFlowOutput(string name) => name.ToUpperInvariant() is "ENO" or "Q" or "QU" or "QD";

        private static bool NumberedPin(string name, string prefix)
            => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Skip(prefix.Length).All(char.IsDigit);

        private static bool IsOutputPin(string instruction, string name)
            => instruction.Equals("Chars_TO_Strg", StringComparison.OrdinalIgnoreCase) && name.Equals("strg", StringComparison.OrdinalIgnoreCase)
                || instruction.Equals("RCV_PTP", StringComparison.OrdinalIgnoreCase) && name.ToUpperInvariant() is "NDR" or "ERROR" or "STATUS" or "LENGTH"
                || new[] { "out", "eno", "q", "qu", "qd", "et", "cv", "ret_val", "output" }.Any(p => name.Equals(p, StringComparison.OrdinalIgnoreCase))
                || NumberedPin(name, "out");

        // Only contact legs move. Boxes, unrelated rungs and outputs beyond the shared join
        // keep their original positions and still contribute to the canvas height.
        private static int CompactNestedBranches(List<DiagramNode> nodes, LadNetworkLayout layout, int height)
        {
            if (nodes.Count == 0 || nodes.Any(n => n.Row >= layout.RowCount)) return height;
            int main = nodes.Min(n => n.Row);
            var rows = nodes.ToLookup(n => n.Row);
            var vertical = layout.Wires.Where(w => w.FromColumn == w.ToColumn).ToArray();
            var returns = vertical.Where(w => w.ToRow == main && w.FromRow > main).GroupBy(w => w.ToColumn);
            foreach (var join in returns)
            {
                // All legs must feed one single-input symbol. A fan-out at one column is not nested.
                if (!rows[main].Any(n => n.Column == join.Key &&
                    (IsBranchContact(n) || n.Symbol.StartsWith("coil", StringComparison.Ordinal)))) continue;
                var legs = join.Select(w => w.FromRow).Distinct().OrderBy(r => r).ToArray();
                if (legs.Length < 2 || legs.Last() - legs.First() + 1 != legs.Length) continue;
                bool InGroup(int row) => row >= legs[0] && row <= legs[legs.Length - 1];
                var forks = vertical.Where(w => w.FromRow < w.ToRow && InGroup(w.ToRow)).ToArray();
                if (forks.Select(w => w.FromColumn).Distinct().Count() < 2 ||
                    forks.Any(w => w.FromRow != main && !InGroup(w.FromRow))) continue;
                int start = forks.Min(w => w.FromColumn);
                // Never pull a later group through an intervening rung or its continuation to the rail.
                if (nodes.Any(n => n.Row > main && n.Row < legs[0] && n.Column < join.Key)) continue;
                if (legs.Any(r => !rows[r].Any() ||
                    rows[r].Any(n => n.Column <= start || n.Column >= join.Key || !IsBranchContact(n)))) continue;

                var previous = rows[main].Where(n => n.Column > start && n.Column < join.Key);
                int y = rows[main].First().Y;
                foreach (int leg in legs)
                {
                    var row = rows[leg];
                    // Retain the original clearance below a timer, comparator or other instruction.
                    int original = row.First().Y;
                    int top = NextBranchTop(previous, y, original);
                    y = Math.Min(original, top + row.Max(n => n.Above));
                    foreach (var contact in row) contact.Y = y;
                    previous = row;
                }
            }
            return nodes.Max(n => n.Y + n.Below) + 28;
        }

        private static bool IsBranchContact(DiagramNode node)
            => (node.Symbol is "contact-no" or "contact-nc") && node.Finding.Length == 0;

        private static int NextBranchTop(IEnumerable<DiagramNode> row, int y, int fallback)
        {
            const int contactDepth = 16, labelGap = 12;
            int depth = contactDepth;
            foreach (var node in row)
            {
                if (!IsBranchContact(node)) return fallback;
                // Measure already includes every wrapped comment line. Contacts on the same
                // row share that space, so only the deepest comment sets the next row's top.
                if (node.Comment.Length > 0) depth = Math.Max(depth, node.Below);
            }
            return y + depth + labelGap;
        }

        private static void DrawWire(StringBuilder b, XElement wire, Dictionary<string, DiagramNode> nodes, List<Net> nets)
        {
            if (wire.Elements().Any(e => e.Name.LocalName == "IdentCon")) return;
            var ends = new List<(int x, int y, bool output)>();
            var net = new Net();
            bool marked = false;
            foreach (var connection in wire.Elements().Where(e => e.Name.LocalName == "NameCon"))
            {
                if (!nodes.TryGetValue((string?)connection.Attribute("UId") ?? "", out var node)) continue;
                string name = (string?)connection.Attribute("Name") ?? "";
                var pin = name.Equals("pre", StringComparison.OrdinalIgnoreCase) ? EntryPin(node) : null;
                pin ??= node.Pins.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                bool output = pin?.Output ?? IsOutputPin(node.Name, name);
                marked |= node.IsBox ? pin?.Mark == OpenPinClass : output && !IsFlowOutput(name);
                ends.Add((output ? node.Right : node.Left, node.IsBox ? pin?.Y ?? node.Y : node.Y, output));
                net.Pins.Add((node.Id, ends[ends.Count - 1].y, output));
            }
            string tag = " " + NetAttribute + "=\"" + nets.Count.ToString(CultureInfo.InvariantCulture) + "\"";
            bool rail = net.Rail = wire.Elements().Any(e => e.Name.LocalName == "Powerrail");
            if (rail && ends.Count > 0) ends.Insert(0, (24, ends[0].y, true));
            if (ends.Count == 1 && wire.Elements().Any(e => e.Name.LocalName == "OpenCon" || e.Name.LocalName == "Openbranch"))
            {
                if (marked) return; // Unconnected data pins carry the mark beside the pin instead of an open wire end.
                net.Open = true; nets.Add(net);
                var end = ends[0]; int x = end.x + (end.output ? 18 : -18);
                Path(b, "wire", $"M {end.x} {end.y} H {x}", tag);
                b.Append("<circle class=\"open-pin\" cx=\"").Append(x).Append("\" cy=\"").Append(end.y).Append("\" r=\"3\"").Append(tag).Append("/>");
                return;
            }
            if (ends.Count < 2) return;
            nets.Add(net);
            var sources = ends.Where(e => e.output).ToArray(); var targets = ends.Where(e => !e.output).ToArray();
            int bus = rail ? 24 : sources.Length > 0 && targets.Length > 0 ? (sources.Max(e => e.x) + targets.Min(e => e.x)) / 2 : ends.Min(e => e.x) - 20;
            foreach (var end in ends) Path(b, "wire", $"M {end.x} {end.y} H {bus}", tag);
            int top = ends.Min(e => e.y), bottom = ends.Max(e => e.y);
            if (top != bottom) Path(b, "branch", $"M {bus} {top} V {bottom}", tag);
            if (ends.Count > 2)
                foreach (int y in ends.Select(e => e.y).Distinct()) b.Append("<circle class=\"junction\" cx=\"").Append(bus).Append("\" cy=\"").Append(y)
                    .Append("\" r=\"2.5\"").Append(tag).Append("/>");
        }

        private static void DrawSymbol(StringBuilder b, DiagramNode node)
        {
            int x = node.X, y = node.Y;
            Text(b, "operand", x, y - (node.Symbol == "compare" ? 39 : 25) - (Wrap(node.Operand, 22).Count() - 1) * 16, node.Operand, "middle", 22);
            if (node.Symbol == "compare" || node.Symbol == "not")
            {
                int plate = node.Symbol == "compare" ? 26 : 22, halfHeight = node.Symbol == "compare" ? 26 : 15;
                Path(b, "symbol",
                        $"M {node.Left} {y} H {x - plate} M {x + plate} {y} H {node.Right} M {x - plate} {y - halfHeight} V {y + halfHeight} M {x + plate} {y - halfHeight} V {y + halfHeight}");
                string mark = node.Name switch { "Eq" => "==", "Ne" => "<>", "Gt" => ">", "Ge" => ">=", "Lt" => "<", "Le" => "<=", _ => "NOT" };
                Text(b, "symbol-mark", x, y + (node.Symbol == "compare" ? -4 : 5), mark, "middle");
                if (node.Symbol == "compare") Text(b, "instruction-type", x, y + 17, node.Preset, "middle", 12);
            }
            else if (node.Symbol.StartsWith("contact-", StringComparison.Ordinal))
            {
                Path(b, "symbol", $"M {x - 30} {y} H {x - 8} M {x + 8} {y} H {x + 30} M {x - 8} {y - 15} V {y + 15} M {x + 8} {y - 15} V {y + 15}");
                if (node.Symbol == "contact-nc") Path(b, "symbol", $"M {x - 7} {y + 12} L {x + 7} {y - 12}");
                if (node.Symbol == "contact-positive" || node.Symbol == "contact-negative")
                    Text(b, "symbol-mark", x, y + 5, node.Symbol == "contact-positive" ? "P" : "N", "middle");
            }
            else
            {
                Path(b, "symbol",
                        $"M {x - 30} {y} H {x - 15} M {x + 15} {y} H {x + 30} M {x - 6} {y - 15} Q {x - 24} {y} {x - 6} {y + 15} M {x + 6} {y - 15} Q {x + 24} {y} {x + 6} {y + 15}");
                if (node.Symbol == "coil-negated") Path(b, "symbol", $"M {x - 6} {y + 12} L {x + 6} {y - 12}");
                string mark = node.Symbol switch { "coil-set" => "S", "coil-reset" => "R", "coil-positive" => "P", "coil-negative" => "N", _ => "" };
                Text(b, "symbol-mark", x, y + 5, mark, "middle");
            }
            int lowerY = y + (node.Symbol == "compare" ? 49 : 34);
            Text(b, node.Symbol == "compare" ? "compare-operand" : "edge-memory", x, lowerY, node.LowerOperand, "middle", 22);
            Text(b, "symbol-comment", x, lowerY + Wrap(node.LowerOperand, 22).Count() * 16, node.Comment, "middle", 24);
            if (node.Finding.Length > 0) b.Append("<circle class=\"finding\" cx=\"").Append(x + 23).Append("\" cy=\"").Append(y - 18)
                .Append("\" r=\"4\"><title>").Append(E(node.Finding)).Append("</title></circle>");
        }

        private static void DrawBox(StringBuilder b, DiagramNode node)
        {
            int header = HeaderHeight(node), bottom = Math.Max(node.Top + header + 32, node.Bottom);
            b.Append("<rect class=\"box\" x=\"").Append(node.Left).Append("\" y=\"").Append(node.Top).Append("\" width=\"").Append(node.Right - node.Left)
                .Append("\" height=\"").Append(bottom - node.Top).Append("\"/>");
            Path(b, "box-divider", $"M {node.Left} {node.Top + header} H {node.Right}");
            Text(b, "instance", node.X, node.Top - 12 - (Wrap(node.Instance, 24).Count() - 1) * 16, node.Instance, "middle", 24);
            Text(b, "instruction-name", node.X, node.Top + 19, node.Title, "middle", 22);
            if (node.Preset.Length > 0)
                Text(b, "instruction-type", node.X, node.Top + header - 7 - (Wrap(node.Preset, 22).Count() - 1) * 16, node.Preset, "middle", 22);
            foreach (var pin in node.Pins)
            {
                int edge = pin.Output ? node.Right : node.Left, outer = edge + (pin.Output ? 16 : -16);
                Path(b, "pin", $"M {edge} {pin.Y} H {outer}");
                Text(b, "pin-name", edge + (pin.Output ? -8 : 8), pin.Y + 4, pin.Label, pin.Output ? "end" : "start");
                // The pin name lets a reader of the drawing name the pin in its own language.
                string label = pin.Label.Length > 0 ? pin.Label : pin.Name;
                if (pin.Mark.Length > 0) b.Append("<g data-pin=\"").Append(E(label)).Append("\"><title>").Append(E(label))
                    .Append(pin.Mark == OpenPinClass ? ": not connected" : ": operand could not be resolved").Append("</title>");
                int first = pin.Y + 4 - (node.HasOwnRowHeights ? Math.Max(0, Wrap(pin.Value, 18).Count() - 1) * 8 : 0);
                Text(b, pin.Mark.Length > 0 ? pin.Mark : "pin-value", outer + (pin.Output ? 5 : -5), first, pin.Value, pin.Output ? "start" : "end", 18);
                if (pin.Mark.Length > 0) b.Append("</g>");
            }
            Text(b, "edge-memory", node.X, bottom + 20, node.LowerOperand, "middle", 22);
            Text(b, "symbol-comment", node.X, bottom + 20 + Wrap(node.LowerOperand, 22).Count() * 16, node.Comment, "middle", 24);
        }

        private static void Path(StringBuilder b, string kind, string path, string attributes = "")
            => b.Append("<path class=\"").Append(kind).Append("\" d=\"").Append(path).Append('"').Append(attributes).Append("/>");

        private static void Text(StringBuilder b, string kind, int x, int y, string value, string anchor, int wrap = 100)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            b.Append("<text class=\"").Append(kind).Append("\" x=\"").Append(x).Append("\" y=\"").Append(y).Append("\" text-anchor=\"").Append(anchor)
                .Append("\">");
            var lines = Wrap(value, wrap).ToArray();
            if (lines.Length == 1) b.Append(E(lines[0]));
            else for (int i = 0; i < lines.Length; i++) b.Append("<tspan x=\"").Append(x).Append("\" dy=\"").Append(i == 0 ? 0 : 16).Append("\">")
                .Append(E(lines[i])).Append("</tspan>");
            b.Append("</text>");
        }

        // Lines hold at most width characters. A line ends after '.' or '_', or before '%' or an opening quote, when one is in
        // reach, so names break between their words; otherwise it ends at the full width. Joining the lines restores the text.
        private static IEnumerable<string> Wrap(string text, int width)
        {
            foreach (string source in text.Replace("\r", "").TrimEnd('\n').Split('\n'))
            {
                var line = new List<string>();
                int breakAt = 0; bool quoted = false;
                for (var e = StringInfo.GetTextElementEnumerator(source); e.MoveNext();)
                {
                    string next = e.GetTextElement();
                    if (line.Count > 0 && (next == "%" || next == "\"" && !quoted || line[line.Count - 1] is "." or "_")) breakAt = line.Count;
                    if (line.Count == width)
                    {
                        int end = breakAt > 0 ? breakAt : width;
                        yield return string.Concat(line.Take(end));
                        line.RemoveRange(0, end); breakAt = 0;
                    }
                    if (next == "\"") quoted = !quoted;
                    line.Add(next);
                }
                if (line.Count > 0 || source.Length == 0 && text.Length > 0) yield return string.Concat(line);
            }
        }
    }
}
