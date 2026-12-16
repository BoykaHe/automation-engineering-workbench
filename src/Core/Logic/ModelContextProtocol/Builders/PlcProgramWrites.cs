using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>
    /// The global symbols that the read exports write. An access is a read only when the export proves it: by the wire of a known input pin,
    /// by the interface of the called block or by the place in an expression. Every other access counts as a write. Places whose writes the
    /// exports do not show are named in NotSeen.
    /// </summary>
    internal sealed class PlcProgramWrites
    {
        private sealed class Write
        {
            internal IReadOnlyList<PathPart> Path = Array.Empty<PathPart>();
            internal PlcAddress? Address;
            internal string Block = "", How = "", Callee = "", Pin = "";
            internal int? Network, Line;
            // False: the direction of the access is not known.
            internal bool Certain = true;
        }

        private const string Unproven = "pin that is not known as an input: ", Indirect = " can write to a target that the export does not name";
        private static readonly HashSet<string> Expression = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "", "IF", "ELSIF", "CASE", "OF", "WHILE", "UNTIL", "TO", "BY", "NOT", "AND", "OR", "XOR", "MOD", "THEN", "ELSE", "DO" };

        private readonly PlcTagAddresses addresses;
        private readonly List<Write> writes = new List<Write>();
        // Values given to a pin of a called block; its interface decides, once all blocks are read.
        private readonly List<Write> actuals = new List<Write>();
        private readonly SortedSet<string> notSeen = new SortedSet<string>(StringComparer.Ordinal);

        internal PlcProgramWrites(PlcTagAddresses addresses) => this.addresses = addresses;

        internal void NotSeen(string place) => notSeen.Add(place);

        internal JsonArray NotSeenRows => new JsonArray(notSeen.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());

        /// <summary>Decides the pins of the called blocks. section gets caller, callee as written and pin; null or empty when it is not known.</summary>
        internal void Complete(Func<string, string, string, string?> section)
        {
            foreach (var actual in actuals)
            {
                string found = section(actual.Block, actual.Callee, actual.Pin) ?? "";
                if (found == "Input") continue;
                actual.Certain = found.Length != 0;
                actual.How = actual.Certain ? "call" + found : Unproven + actual.Callee.Trim('"') + "." + actual.Pin;
                writes.Add(actual);
            }
            actuals.Clear();
        }

        /// <summary>The place that writes the symbol or another tag at its address; a proven write before a possible one.</summary>
        internal (JsonObject Place, bool Certain)? Find(IReadOnlyList<PathPart> path)
        {
            var found = writes.Select(write =>
                {
                    bool certain;
                    bool same = write.Address != null ? PlcTagAddresses.Same(write.Address, addresses.Of(path), out certain)
                        : addresses.Same(write.Path, path, out certain);
                    return (Write: write, Same: same, Certain: certain && write.Certain);
                }).Where(f => f.Same).OrderByDescending(f => f.Certain).FirstOrDefault();
            if (found.Write == null) return null;
            var row = new JsonObject { ["block"] = found.Write.Block, ["how"] = found.Write.How };
            if (found.Write.Network.HasValue) row["network"] = found.Write.Network.Value;
            if (found.Write.Line.HasValue) row["line"] = found.Write.Line.Value;
            if (found.Write.Address != null) row["sameAddress"] = "absolute operand";
            else if (!PathPart.Overlap(found.Write.Path, path)) row["sameAddress"] = PathPart.Text(found.Write.Path);
            return (row, found.Certain);
        }

        internal void Read(BlockDocument document, XDocument? xml)
        {
            if (xml != null) ReadXml(document, xml);
            else foreach (var network in document.Networks) ReadText(document, network);
        }

        private void ReadXml(BlockDocument document, XDocument xml)
        {
            int number = 0;
            foreach (var unit in SimaticBlock(xml.Root!)!.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit"))
            {
                number++;
                string place = document.BlockName + " network " + number + ": ";
                foreach (var element in unit.Descendants().Where(e => e.Name.LocalName is "Instruction" or "Part"))
                    if ((string?)element.Attribute("Name") is { } name && PlcInstructionInputs.WritesIndirectly(name)) NotSeen(place + name + Indirect);
                if (unit.Descendants().Any(e => e.Name.LocalName == "Token" && (string?)e.Attribute("Text") == "^")) NotSeen(place + "a reference" + Indirect);
                var accesses = PlcNetworkAccess.Read(unit, out string language, out bool classified);
                if (!classified && unit.Descendants().Any(e => e.Name.LocalName == "NetworkSource" && e.HasElements))
                    NotSeen(place + language + " is not read in detail");
                var graphical = new Dictionary<XElement, GraphicalPins>();
                foreach (var access in accesses)
                {
                    if (access.Scope is not ("GlobalVariable" or "Address")) continue;
                    var write = new Write { Block = document.BlockName, Network = number };
                    if (!classified) { write.Certain = false; write.How = "access in " + language; }
                    else if (access.Source.Ancestors().FirstOrDefault(e => e.Name.LocalName == "FlgNet") is { } net)
                    {
                        if (!graphical.TryGetValue(net, out var pins)) graphical.Add(net, pins = new GraphicalPins(net));
                        if (!pins.Writes(access.Source, write)) continue;
                    }
                    else if (!TextWrites(access, write)) continue;
                    if (access.Scope == "Address")
                    {
                        write.Address = Absolute(access.Source);
                        if (write.Address == null) { NotSeen(place + "an absolute address that cannot be compared"); continue; }
                    }
                    else
                    {
                        write.Path = PathPart.Of(access.Source);
                        if (write.Path.Count == 0) { NotSeen(place + "an access without a symbol"); continue; }
                    }
                    (write.Pin.Length != 0 ? actuals : writes).Add(write);
                }
            }
        }

        private static PlcAddress? Absolute(XElement access)
        {
            var address = Child(access, "Address");
            string area = (string?)address?.Attribute("Area") switch { "Input" => "I", "Output" => "Q", "Memory" => "M", _ => "" };
            return area.Length == 0 || !long.TryParse((string?)address!.Attribute("BitOffset"), out long bit) ? null
                : PlcAddress.Parse(area + bit / 8 + "." + bit % 8, (string?)address.Attribute("Type") ?? "");
        }

        // An operand of LAD and FBD is read only when each pin on its wires is a known input.
        private sealed class GraphicalPins
        {
            private readonly ILookup<string, XElement> wires;
            private readonly Dictionary<string, XElement> elements;

            internal GraphicalPins(XElement net)
            {
                wires = net.Descendants().Where(e => e.Name.LocalName == "Wire").SelectMany(wire => wire.Elements()
                    .Where(e => e.Name.LocalName == "IdentCon").Select(e => (Id: (string?)e.Attribute("UId") ?? "", Wire: wire)))
                        .ToLookup(p => p.Id, p => p.Wire);
                elements = (Child(net, "Parts")?.Elements() ?? Enumerable.Empty<XElement>()).Where(e => e.Name.LocalName is "Part" or "Call")
                    .GroupBy(e => (string?)e.Attribute("UId") ?? "").ToDictionary(g => g.Key, g => g.First());
            }

            internal bool Writes(XElement access, Write write)
            {
                // An index inside a component.
                if (access.Parent?.Name.LocalName == "Component") return false;
                var own = wires[(string?)access.Attribute("UId") ?? ""].ToArray();
                var pins = own.SelectMany(w => w.Elements().Where(e => e.Name.LocalName == "NameCon")).ToArray();
                // An operand behind the source of its wire is the target of an output.
                bool behind = own.Any(w => w.Elements().First().Name.LocalName != "IdentCon");
                var open = pins.Where(p => !Input(p)).ToArray();
                if (pins.Length != 0 && open.Length == 0 && !behind) return false;
                write.Certain = behind || open.Any(Target);
                write.How = (write.Certain ? "" : Unproven) + (open.Concat(pins).Select(Describe).FirstOrDefault() ?? "operand without a wire");
                return true;
            }

            private XElement? Element(XElement pin) => elements.TryGetValue((string?)pin.Attribute("UId") ?? "", out var element) ? element : null;

            private static string Name(XElement pin) => (string?)pin.Attribute("Name") ?? "";

            private static string? Section(XElement call, string pin) => (string?)call.Descendants().FirstOrDefault(e => e.Name.LocalName == "Parameter"
                && (string?)e.Attribute("Name") == pin)?.Attribute("Section");

            private bool Input(XElement pin) => Element(pin) is { } element && (element.Name.LocalName == "Part"
                ? PlcInstructionInputs.Part((string?)element.Attribute("Name") ?? "", Name(pin))
                : Name(pin).Equals("en", StringComparison.OrdinalIgnoreCase) || Section(element, Name(pin)) == "Input");

            // Pins that write for certain although the operand is the source of the wire.
            private bool Target(XElement pin) => Element(pin) is { } element && (element.Name.LocalName == "Call"
                ? Section(element, Name(pin)) is "Output" or "InOut" or "Return"
                : Name(pin) == "bit" || Name(pin) == "operand"
                    && (string?)element.Attribute("Name") is "Coil" or "SCoil" or "RCoil" or "PCoil" or "NCoil" or "Sr" or "Rs");

            private string Describe(XElement pin) => ((string?)(Child(Element(pin), "CallInfo") ?? Element(pin))?.Attribute("Name") ?? "?") + "." + Name(pin);
        }

        private static bool Symbolic(XElement e) => e.Name.LocalName is not ("Blank" or "NewLine" or "LineComment" or "Comment");

        // SCL in SimaticML. Returns false for a proven read; a pin of a called block is decided later.
        private static bool TextWrites(NetworkAccess access, Write write)
        {
            if (access.Kind != "read") { write.How = access.WriteKind ?? "access"; write.Certain = access.WriteKind != null; return true; }
            var parent = access.Source.Parent!;
            if (parent.Name.LocalName == "Component") return false;
            if ((string?)access.Source.ElementsAfterSelf().FirstOrDefault(Symbolic)?.Attribute("Text") is "+=" or "-=" or "*=" or "/=")
            {
                write.How = "assignment";
                return true;
            }
            write.Certain = false;
            if (parent.Name.LocalName is "Parameter" or "NamelessParameter")
            {
                // Only a single symbol can be an InOut or a Variant; an expression is a value.
                if (parent.Elements().Count(e => Symbolic(e) && (string?)e.Attribute("Text") is not (":=" or "=>")) > 1) return false;
                var call = parent.Parent!;
                string pin = (string?)parent.Attribute("Name") ?? "", name = (string?)call.Attribute("Name") ?? "";
                if (call.Name.LocalName == "CallInfo")
                {
                    if ((string?)parent.Attribute("Section") == "Input") return false;
                    write.Callee = ReadCall(call).Callee;
                    write.Pin = pin.Length == 0 ? "?" : pin;
                    return true;
                }
                // An unnamed instruction is the call of a system instance.
                bool instance = name.Length == 0 || PlcOfflineReferences.ReferenceIndex.IecInstanceType.IsMatch(name);
                if (PlcInstructionInputs.Function(name) || instance && PlcInstructionInputs.Instance(pin)) return false;
                write.How = Unproven + (name.Length == 0 ? "system instance" : name) + "." + pin;
                return true;
            }
            // A call listed as tokens: name ( pin := operand ).
            var before = access.Source.ElementsBeforeSelf().Where(e => e.Name.LocalName == "Token").Select(e => (string?)e.Attribute("Text") ?? "").ToArray();
            int depth = before.Skip(Array.LastIndexOf(before, ";") + 1).Sum(t => t == "(" ? 1 : t == ")" ? -1 : 0);
            if (depth <= 0 || before[before.Length - 1] != ":=") return false;
            write.How = Unproven + "call";
            return true;
        }

        private void ReadText(BlockDocument document, NetworkInfo network)
        {
            var tokens = PlcSemanticHazardAnalyzer.Tokens(network, out _, new HashSet<string>());
            bool scl = network.Language.Equals("SCL", StringComparison.OrdinalIgnoreCase);
            bool known = scl || network.Language.Equals("LAD", StringComparison.OrdinalIgnoreCase)
                || network.Language.Equals("FBD", StringComparison.OrdinalIgnoreCase);
            if (!known && tokens.Count > 0) NotSeen(document.BlockName + " network " + network.Index + ": " + network.Language + " is not read in detail");
            bool At(int index, string text) => index >= 0 && index < tokens.Count && tokens[index].Is(text);
            // Open parentheses: the called block or instruction, whether it is a block or an instance, and whether it is an index.
            var open = new Stack<(string Name, bool User, bool Index)>();
            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                string place = document.BlockName + " line " + token.Line + ": ";
                if (token.Is("[")) { open.Push(("", false, true)); continue; }
                if (token.Is("("))
                {
                    var call = PathPart.Before(tokens, i);
                    bool user = call != null && (tokens[call.Value.Start].Text[0] is '#' or '"' || call.Value.Path.Count > 1);
                    string name = call == null ? "" : user ? tokens[call.Value.Start].Text : call.Value.Path[0].Name;
                    if (!user && PlcInstructionInputs.WritesIndirectly(name)) NotSeen(place + name + Indirect);
                    open.Push((name, user, false));
                    continue;
                }
                if (token.Is(")") || token.Is("]")) { if (open.Count != 0) open.Pop(); continue; }
                if (token.Is(";")) open.Clear();
                if (token.Is("^")) NotSeen(place + "a reference" + Indirect);
                bool absolute = token.Is("%") && !At(i - 1, ".");
                if (!absolute && (!token.Name || token.Text[0] != '"' || At(i - 1, "."))) continue;
                var write = new Write { Block = document.BlockName, Line = token.Line };
                int end;
                if (absolute) write.Address = Absolute(tokens, i, out end);
                else write.Path = PathPart.Read(tokens, i, out end);
                if (At(end, "(") || At(end, "{")) continue;
                var (context, called, index) = open.Count == 0 ? ("", false, false) : open.Peek();
                bool first = At(i - 1, "(") || At(i - 1, ","), named = open.Count != 0 && At(i - 1, ":=");
                // A quoted formal pin, as in "Pin" := value.
                if (!absolute && open.Count != 0 && first && (At(end, ":=") || Output(tokens, end + 2))) continue;
                if (!known) { write.Certain = false; write.How = "access in " + network.Language; }
                else if (Output(tokens, i)) write.How = "callOutput";
                else if (index) continue;
                else if (open.Count == 0)
                {
                    if (scl)
                    {
                        if (!At(end, ":=") && !(At(end + 1, "=") && tokens[end].Text is "+" or "-" or "*" or "/")) continue;
                        write.How = "assignment";
                    }
                    else
                    {
                        // The operand at the head of a rung feeds the next element.
                        if (At(i - 1, "RUNG")) continue;
                        write.Certain = false;
                        write.How = "operand outside a pin";
                    }
                }
                else
                {
                    string pin = named ? tokens[i - 2].Text.Trim('"') : "";
                    bool single = (named || first) && (At(end, ")") || At(end, ","));
                    if (scl && (!single || !called && Expression.Contains(context))) continue;
                    if (called)
                    {
                        if (pin.Equals("EN", StringComparison.OrdinalIgnoreCase)) continue;
                        write.Callee = context;
                        write.Pin = pin.Length == 0 ? "?" : pin;
                        if (!absolute || write.Address != null) actuals.Add(write);
                        continue;
                    }
                    string part = context.ToUpperInvariant();
                    if (scl ? PlcInstructionInputs.Function(context) : named ? PlcInstructionInputs.SdPart(context, pin) : part is "CONTACT" or "I_CONTACT")
                        continue;
                    write.Certain = !named && part is "COIL" or "SCOIL" or "RCOIL";
                    write.How = write.Certain ? "coil" : Unproven + context + (pin.Length == 0 ? "" : "." + pin);
                }
                if (absolute && write.Address == null) NotSeen(place + "an absolute address that cannot be compared");
                else writes.Add(write);
            }
        }

        // %Q0.0, %MW10 or %I1.3:P; null for a data block address.
        private static PlcAddress? Absolute(List<PlcSemanticHazardAnalyzer.Token> tokens, int start, out int end)
        {
            string text = "%";
            for (end = start + 1; end < tokens.Count && (tokens[end].Name || tokens[end].Number || tokens[end].Is(".")); end++)
            {
                if (end > start + 1 && tokens[end].Name && !tokens[end - 1].Is(".")) break;
                text += tokens[end].Text;
            }
            if (end + 1 < tokens.Count && tokens[end].Is(":") && tokens[end + 1].Is("P")) end += 2;
            return PlcAddress.Parse(text, null);
        }

        // => in front of the token.
        private static bool Output(List<PlcSemanticHazardAnalyzer.Token> tokens, int index) =>
            index >= 2 && index <= tokens.Count && tokens[index - 1].Is(">") && tokens[index - 2].Is("=");
    }
}
