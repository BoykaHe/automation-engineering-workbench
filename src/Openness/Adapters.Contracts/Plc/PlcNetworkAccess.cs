using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace TiaMcp.Adapters.Contracts
{
    public sealed class NetworkAccess
    {
        internal NetworkAccess(XElement source, string operand, string language)
        {
            Source = source;
            Operand = operand;
            Scope = (string?)source.Attribute("Scope") ?? "";
            Language = language;
        }

        public XElement Source { get; }
        public string Operand { get; }
        public string Scope { get; }
        public string Language { get; }
        public string Kind { get; internal set; } = "unknown";
        public string? WriteKind { get; internal set; }
    }

    public static class PlcNetworkAccess
    {
        private static IEnumerable<XElement> Children(XElement? parent, string name) =>
            parent?.Elements().Where(e => e.Name.LocalName == name) ?? Enumerable.Empty<XElement>();

        public static IReadOnlyList<NetworkAccess> Read(XElement compileUnit) => Read(compileUnit, out _, out _);

        public static IReadOnlyList<NetworkAccess> Read(XElement compileUnit, out string language, out bool classified)
        {
            var attributes = Children(compileUnit, "AttributeList").FirstOrDefault();
            var source = compileUnit.Descendants().FirstOrDefault(e => e.Name.LocalName == "NetworkSource")?.Elements().FirstOrDefault();
            string? shape = source?.Name.LocalName;
            language = Children(attributes, "ProgrammingLanguage").FirstOrDefault()?.Value.Trim() ?? "";
            if (language.Length == 0)
            {
                var block = compileUnit.Ancestors().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
                string? blockLanguage = Children(Children(block, "AttributeList").FirstOrDefault(), "ProgrammingLanguage").FirstOrDefault()?.Value;
                language = shape switch {
                    "StructuredText" => "SCL", "FlgNet" => blockLanguage == "FBD" ? "FBD" : "LAD",
                    "StatementList" => "STL", "Graph" => "GRAPH", _ => blockLanguage ?? shape ?? "Unknown"
                };
            }
            classified = (shape is "StructuredText" or "FlgNet") && language.ToUpperInvariant() is not ("STL" or "GRAPH");

            var occurrences = new List<NetworkAccess>();
            var byElement = new Dictionary<XElement, NetworkAccess>();
            foreach (var element in compileUnit.Descendants().Where(e => e.Name.LocalName == "Access"))
            {
                var operand = ResolveOperand(element, out bool literal);
                if (literal || operand == null && (string?)element.Attribute("Scope") is not ("GlobalVariable" or "GlobalConstant" or "Address")) continue;
                var access = new NetworkAccess(element, operand ?? "", language);
                occurrences.Add(access);
                byElement.Add(element, access);
            }
            if (classified && shape == "StructuredText") ClassifyText(source!, byElement);
            if (classified && shape == "FlgNet") ClassifyWires(source!, byElement);
            return occurrences;
        }

        internal static string? ResolveOperand(XElement access, out bool isLiteral)
        {
            isLiteral = false;
            string scope = access.Attribute("Scope")?.Value ?? "";
            if (scope == "LiteralConstant" || scope == "TypedConstant")
            {
                isLiteral = true;
                return access.Descendants().FirstOrDefault(e => e.Name.LocalName == "ConstantValue")?.Value ?? "";
            }

            var symbol = access.Elements().FirstOrDefault(e => e.Name.LocalName == "Symbol");
            if (symbol == null) return null;

            var sb = new StringBuilder();
            foreach (var comp in symbol.Elements().Where(e => e.Name.LocalName == "Component"))
            {
                if (sb.Length > 0) sb.Append('.');
                sb.Append(comp.Attribute("Name")?.Value ?? "");
                var idx = comp.Elements().FirstOrDefault(e => e.Name.LocalName == "Access");
                if (idx != null)
                {
                    var iv = idx.Descendants().FirstOrDefault(e => e.Name.LocalName == "ConstantValue")?.Value;
                    if (iv != null) sb.Append('[').Append(iv).Append(']');
                }
            }
            string result = sb.ToString();
            if (scope == "LocalVariable") result = "#" + result;
            return result;
        }

        internal static IEnumerable<List<XElement>> Statements(XElement text)
        {
            var statement = new List<XElement>();
            foreach (var child in text.Elements())
            {
                if (child.Name.LocalName == "Token" && (string?)child.Attribute("Text") == ";")
                {
                    if (statement.Count > 0) yield return statement;
                    statement = new List<XElement>();
                }
                else if (child.Name.LocalName is "Token" or "Access") statement.Add(child);
            }
            if (statement.Count > 0) yield return statement;
        }

        internal static (XElement? Target, int Operator) Assignment(IReadOnlyList<XElement> statement, bool statementLevelOnly)
        {
            XElement? previous = null;
            int depth = 0;
            for (int i = 0; i < statement.Count; i++)
            {
                var token = statement[i];
                if (token.Name.LocalName == "Access") previous = token;
                else switch ((string?)token.Attribute("Text"))
                {
                    case "(": depth++; break;
                    case ")": depth--; break;
                    case ":=" when depth == 0 || !statementLevelOnly: return (previous, i);
                }
            }
            return (null, -1);
        }

        private static readonly HashSet<string> ClauseBoundaries = new(StringComparer.OrdinalIgnoreCase) { "THEN", "DO", "ELSE", "REPEAT" };

        private static IEnumerable<List<XElement>> AssignmentClauses(List<XElement> statement)
        {
            int start = 0;
            for (int i = 0; i < statement.Count; i++)
            {
                var element = statement[i];
                if (element.Name.LocalName != "Token" || !ClauseBoundaries.Contains((string?)element.Attribute("Text") ?? "")) continue;
                if (start < i) yield return statement.GetRange(start, i - start);
                start = i + 1;
            }
            if (start < statement.Count) yield return start == 0 ? statement : statement.GetRange(start, statement.Count - start);
        }

        private static void ClassifyText(XElement text, Dictionary<XElement, NetworkAccess> accesses)
        {
            foreach (var element in text.Descendants())
                if (accesses.TryGetValue(element, out var access)) access.Kind = "read";

            foreach (var statement in Statements(text))
            {
                foreach (var clause in AssignmentClauses(statement))
                {
                    var assignment = Assignment(clause, statementLevelOnly: true);
                    if (assignment.Target != null && accesses.TryGetValue(assignment.Target, out var lhs))
                    {
                        lhs.Kind = "write";
                        lhs.WriteKind = "stAssign";
                    }
                }
                MarkCallOutputs(statement, accesses, inParameter: false);
            }
            foreach (var parameter in text.Descendants().Where(e => e.Name.LocalName == "Parameter"
                && e.Parent?.Name.LocalName is "CallInfo" or "Instruction"))
                MarkCallOutputs(parameter.Elements(), accesses, inParameter: true);
            foreach (var access in accesses.Values.Where(a => a.Kind == "read"))
                if (Compound(access.Source)) { access.Kind = "readWrite"; access.WriteKind = "stAssign"; }
                else if (!ProvenRead(access.Source)) access.Kind = "unknown";
        }

        private static bool Compound(XElement source) =>
            (string?)source.ElementsAfterSelf().FirstOrDefault(Significant)?.Attribute("Text") is "+=" or "-=" or "*=" or "/=";

        private static bool Significant(XElement e) => e.Name.LocalName is not ("Blank" or "NewLine" or "LineComment" or "Comment");

        // An operand of SCL that is no target is read, except where the pin of a call or an instruction can write it.
        private static bool ProvenRead(XElement source)
        {
            var parent = source.Parent;
            if (parent == null || parent.Name.LocalName == "Component") return true;
            if (parent.Name.LocalName is "Parameter" or "NamelessParameter")
            {
                // Only a single symbol can be an InOut or a Variant; an expression is a value.
                if (parent.Elements().Count(e => Significant(e) && (string?)e.Attribute("Text") is not (":=" or "=>")) > 1) return true;
                string pin = (string?)parent.Attribute("Name") ?? "", name = (string?)parent.Parent?.Attribute("Name") ?? "";
                if (pin.Equals("EN", StringComparison.OrdinalIgnoreCase)) return true;
                if (parent.Parent?.Name.LocalName == "CallInfo") return (string?)parent.Attribute("Section") == "Input";
                // An unnamed instruction is the call of a system instance.
                return PlcInstructionInputs.Function(name, pin)
                    || (name.Length == 0 ? PlcInstructionInputs.Instance(pin) : PlcInstructionInputs.SystemPin(name, pin));
            }
            // A call listed as tokens: name ( pin := operand ).
            var before = source.ElementsBeforeSelf().Where(e => e.Name.LocalName == "Token").Select(e => (string?)e.Attribute("Text") ?? "").ToArray();
            int depth = before.Skip(Array.LastIndexOf(before, ";") + 1).Sum(t => t == "(" ? 1 : t == ")" ? -1 : 0);
            return depth <= 0 || before[before.Length - 1] != ":=";
        }

        private static void MarkCallOutputs(IEnumerable<XElement> tokens, Dictionary<XElement, NetworkAccess> accesses, bool inParameter)
        {
            int depth = 0;
            bool output = false;
            foreach (var token in tokens)
            {
                if (token.Name.LocalName == "Token")
                {
                    string? op = (string?)token.Attribute("Text");
                    if (op == "(") depth++;
                    if (op == ")") depth--;
                    output = op == "=>" && (inParameter || depth > 0);
                }
                else if (token.Name.LocalName == "Access")
                {
                    if (output && accesses.TryGetValue(token, out var actual))
                    {
                        actual.Kind = "write";
                        actual.WriteKind = "callOutput";
                    }
                    output = false;
                }
            }
        }

        // Keep wire order within each pin and part order across pins for TraceTagCause.
        private static ILookup<string, (string Pin, XElement Wire)> PinWires(XElement flg) =>
            (from wire in Children(Children(flg, "Wires").FirstOrDefault(), "Wire")
             from pin in Children(wire, "NameCon")
             where pin.Attribute("UId") != null
             select (Id: (string)pin.Attribute("UId")!, Pin: (string?)pin.Attribute("Name") ?? "", Wire: wire))
            .ToLookup(p => p.Id, p => (p.Pin, p.Wire), StringComparer.Ordinal);

        private static string? CoilKind(XElement part, string pin) => part.Name.LocalName == "Part" && pin == "operand"
            ? ((string?)part.Attribute("Name")) switch { "Coil" => "assign", "SCoil" => "set", "RCoil" => "reset", _ => null } : null;

        internal static IEnumerable<(string OperandId, string WriteKind)> CoilOperands(XElement flg)
        {
            var wiring = PinWires(flg);
            foreach (var part in Children(Children(flg, "Parts").FirstOrDefault(), "Part"))
            {
                string? kind = CoilKind(part, "operand");
                string? id = (string?)part.Attribute("UId");
                if (kind == null || string.IsNullOrEmpty(id)) continue;
                foreach (var pin in wiring[id!].Where(p => p.Pin == "operand"))
                {
                    string? operand = (string?)Children(pin.Wire, "IdentCon").FirstOrDefault()?.Attribute("UId");
                    if (string.IsNullOrEmpty(operand)) continue;
                    yield return (operand!, kind);
                    break;
                }
            }
        }

        private static void ClassifyWires(XElement flg, Dictionary<XElement, NetworkAccess> accesses)
        {
            var parts = Children(flg, "Parts").FirstOrDefault();
            if (parts == null) return;
            foreach (var index in parts.Descendants().Where(e => e.Name.LocalName == "Access" && e.Parent?.Name.LocalName == "Component"))
                if (accesses.TryGetValue(index, out var access)) access.Kind = "read";
            var operands = Children(parts, "Access").Where(a => a.Attribute("UId") != null && accesses.ContainsKey(a))
                .ToLookup(a => (string)a.Attribute("UId")!, a => accesses[a], StringComparer.Ordinal);
            var instructions = Children(parts, "Part").ToLookup(p => (string?)p.Attribute("UId"));
            var callPins = (from call in Children(parts, "Call")
                            from parameter in Children(Children(call, "CallInfo").FirstOrDefault(), "Parameter")
                            select (Key: ((string?)call.Attribute("UId"), (string?)parameter.Attribute("Name")),
                                Section: (string?)parameter.Attribute("Section")))
                .ToLookup(p => p.Key, p => p.Section);
            var found = new Dictionary<NetworkAccess, (bool Read, bool Unknown)>();
            foreach (var wire in Children(Children(flg, "Wires").FirstOrDefault(), "Wire"))
            {
                bool read = false, unknown = false, pins = false;
                string? write = null;
                foreach (var pin in Children(wire, "NameCon"))
                {
                    pins = true;
                    string? id = (string?)pin.Attribute("UId");
                    string name = (string?)pin.Attribute("Name") ?? "";
                    var instruction = instructions[id].FirstOrDefault();
                    string part = (string?)instruction?.Attribute("Name") ?? "";
                    string? section = callPins[(id, name)].FirstOrDefault();
                    string? kind = instruction == null ? section switch { "Output" or "Return" => "callOutput", "InOut" => "callInOut", _ => null }
                        : PartWriteKind(instruction, name);
                    bool input = instruction == null ? section == "Input" || name.Equals("en", StringComparison.OrdinalIgnoreCase)
                        : PlcInstructionInputs.Part(part, name);
                    // The first connection is the source of the wire: an operand behind an output pin receives its value.
                    if (kind == null && !input && pin == wire.Elements().First()) kind = instruction == null ? "callOutput" : "partOutput";
                    read |= kind == "callInOut" || kind == null && input || PlcInstructionInputs.Memory(part, name);
                    unknown |= kind == null && !input;
                    write ??= kind;
                }
                foreach (var ident in Children(wire, "IdentCon"))
                foreach (var operand in operands[(string?)ident.Attribute("UId") ?? ""])
                {
                    found.TryGetValue(operand, out var before);
                    var now = found[operand] = (before.Read || read || operand.Kind == "read", before.Unknown || unknown || !pins);
                    operand.WriteKind ??= write;
                    // A proven write stays one next to an unknown pin. Without a write an unknown pin may be one.
                    operand.Kind = operand.WriteKind != null ? now.Item1 ? "readWrite" : "write" : now.Item2 ? "unknown" : "read";
                }
            }
        }

        private static string? PartWriteKind(XElement instruction, string pin)
        {
            if (pin.StartsWith("out", StringComparison.Ordinal) && pin.Skip(3).All(c => c >= '0' && c <= '9')) return "partOutput";
            string name = (string?)instruction.Attribute("Name") ?? "";
            return CoilKind(instruction, pin)
                ?? (PlcInstructionInputs.Memory(name, pin) || name is "PCoil" or "NCoil" && pin == "operand" ? "partOutput" : null);
        }
    }
}
