using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using TiaMcp.Logic.Generation;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    internal sealed partial class PlcLibraryContractAnalyzer
    {
        // The one global symbol wired to a pin, or the reason there is none.
        internal sealed class Operand
        {
            internal string Root = "", Symbol = "", Reason = "";
            internal bool Member => Symbol.Length != Root.Length;
            internal static Operand Failed(string reason) => new Operand { Reason = reason };
        }

        internal sealed class LibraryCall
        {
            internal string File = "", Caller = "", Instance = "";
            internal int? Network, Line;
            internal bool LocalInstance;
            // Null when the instance DB is missing from the exports.
            internal LibraryCard? Card;
            internal Dictionary<string, Operand> Pins = new Dictionary<string, Operand>(StringComparer.OrdinalIgnoreCase);
        }

        internal bool IsInstanceDb(string name) => instanceDbs.ContainsKey(name)
            || blockTypes.TryGetValue(name, out var type) && type == "InstanceDB"
            || sites.Any(s => !s.LocalInstance && s.InstanceName.Equals(name, StringComparison.OrdinalIgnoreCase));

        internal bool IsGlobalDb(string name) => blockTypes.TryGetValue(name, out var type) && type == "GlobalDB" && !IsInstanceDb(name);

        /// <summary>Every call of a library block and every call whose instance DB is missing. Use instead of Finish, after all Collect calls.</summary>
        internal IReadOnlyList<LibraryCall> Calls()
        {
            var calls = new List<LibraryCall>();
            foreach (var site in sites)
            {
                LibraryCard? card = null;
                if (ResolveCallee(site, out bool missing) ? !cards.TryGetValue(site.Callee, out card) : !missing) continue;
                var call = new LibraryCall { File = site.File, Caller = site.Caller, Instance = site.InstanceName, LocalInstance = site.LocalInstance,
                    Network = site.Network, Line = site.Line, Card = card };
                foreach (var pin in site.Pins) call.Pins[pin.Name] = pin.Wired;
                calls.Add(call);
            }
            return calls;
        }

        private static Operand SclOperand(XElement[]? value)
        {
            if (value == null || value.Length == 0) return Operand.Failed("notWired");
            if (value[0].Name.LocalName == "Token" && ((string?)value[0].Attribute("Text") ?? "").Equals("NOT", StringComparison.OrdinalIgnoreCase))
                return Operand.Failed("negated");
            return value.Length == 1 ? AccessOperand(value[0]) : Operand.Failed("expression");
        }

        private static Operand GraphicalOperand(string uid, string pin, XElement? parts, XElement[] wires)
        {
            bool Is(XElement connection, string part, string name) => connection.Name.LocalName == "NameCon"
                && (string?)connection.Attribute("UId") == part && (string?)connection.Attribute("Name") == name;
            XElement? Part(XElement connection) => parts?.Elements().FirstOrDefault(p => (string?)p.Attribute("UId") == (string?)connection.Attribute("UId"));
            // The first connection of a wire is its source.
            XElement[]? Wire(string part, string name)
            {
                var found = wires.Where(w => w.Elements().Any(c => Is(c, part, name))).ToArray();
                return found.Length == 1 ? found[0].Elements().ToArray() : null;
            }
            static bool Negated(XElement part) => part.Elements().Any(e => e.Name.LocalName == "Negated");

            if (!wires.Any(w => w.Elements().Any(c => Is(c, uid, pin)))) return Operand.Failed("notWired");
            var wire = Wire(uid, pin);
            if (wire == null) return Operand.Failed("expression");
            if (wire.Any(c => c.Name.LocalName == "OpenCon")) return Operand.Failed("notWired");
            if (Is(wire[0], uid, pin))
            {
                if (wire.Length < 2) return Operand.Failed("notWired");
                if (wire.Length > 2) return Operand.Failed("severalOperands");
                if (wire[1].Name.LocalName == "IdentCon") return AccessOperand(Part(wire[1]));
                var coil = Part(wire[1]);
                if ((string?)coil?.Attribute("Name") != "Coil" || (string?)wire[1].Attribute("Name") != "in") return Operand.Failed("expression");
                return Negated(coil!) ? Operand.Failed("negated") : PartOperand(coil!);
            }
            var source = wire[0];
            if (source.Name.LocalName == "Powerrail") return Operand.Failed("constant");
            if (source.Name.LocalName == "IdentCon") return AccessOperand(Part(source));
            var contact = Part(source);
            string kind = (string?)contact?.Attribute("Name") ?? "";
            if (kind == "O") return Operand.Failed("severalContacts");
            if (kind == "Not") return Operand.Failed("negated");
            if (kind != "Contact") return Operand.Failed("expression");
            if (Negated(contact!)) return Operand.Failed("negated");
            return Wire((string?)contact!.Attribute("UId") ?? "", "in")?[0].Name.LocalName == "Powerrail" ? PartOperand(contact)
                : Operand.Failed("severalContacts");

            Operand PartOperand(XElement part)
            {
                var operand = Wire((string?)part.Attribute("UId") ?? "", "operand")?[0];
                return operand?.Name.LocalName == "IdentCon" ? AccessOperand(Part(operand)) : Operand.Failed("expression");
            }
        }

        private static Operand AccessOperand(XElement? access)
        {
            if (access?.Name.LocalName != "Access") return Operand.Failed("expression");
            string scope = (string?)access.Attribute("Scope") ?? "";
            if (scope.EndsWith("Constant", StringComparison.Ordinal)) return Operand.Failed("constant");
            if (scope == "LocalVariable") return Operand.Failed("localVariable");
            if (scope == "Address") return Operand.Failed("absoluteAddress");
            if (scope != "GlobalVariable") return Operand.Failed("expression");
            var path = new List<(string Name, string Index)>();
            foreach (var component in Child(access, "Symbol")?.Elements().Where(e => e.Name.LocalName == "Component") ?? Enumerable.Empty<XElement>())
            {
                string slice = (string?)component.Attribute("SliceAccessModifier") ?? "";
                if (slice.Length != 0 && slice != "undef") return Operand.Failed("expression");
                var indexes = new List<string>();
                foreach (var index in component.Elements().Where(e => e.Name.LocalName == "Access"))
                {
                    string value = Child(Child(index, "Constant"), "ConstantValue")?.Value.Trim() ?? "";
                    if ((string?)index.Attribute("Scope") != "LiteralConstant"
                        || !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number))
                        return Operand.Failed("variableIndex");
                    indexes.Add(number.ToString(CultureInfo.InvariantCulture));
                }
                path.Add(((string?)component.Attribute("Name") ?? "", string.Join(",", indexes)));
            }
            return Global(path);
        }

        private static Operand TextOperand(List<PlcSemanticHazardAnalyzer.Token> tokens, int start)
        {
            int end = start;
            for (int depth = 0; end < tokens.Count; end++)
            {
                if (tokens[end].Is("(") || tokens[end].Is("[")) depth++;
                else if (depth == 0 && (tokens[end].Is(",") || tokens[end].Is(")"))) break;
                else if (tokens[end].Is(")") || tokens[end].Is("]")) depth--;
            }
            if (end == start) return Operand.Failed("notWired");
            var first = tokens[start];
            if (first.Is("NOT")) return Operand.Failed("negated");
            if (first.Is("%")) return Operand.Failed("absoluteAddress");
            if (Enumerable.Range(start, end - start).All(i => !tokens[i].Name || tokens[i].Is("TRUE") || tokens[i].Is("FALSE")))
                return Operand.Failed("constant");
            if (first.Text[0] != '#' && first.Text[0] != '"') return Operand.Failed("expression");
            var path = new List<(string Name, string Index)>();
            bool variable = false;
            for (int i = start; i < end; i++)
            {
                if (!tokens[i].Name) return Operand.Failed("expression");
                path.AddRange(Segments(tokens[i].Text.TrimStart('#')).Select(name => (name, "")));
                if (i + 1 < end && tokens[i + 1].Is("["))
                {
                    int close = i + 2;
                    while (close < end && !tokens[close].Is("]")) close++;
                    if (close >= end) return Operand.Failed("expression");
                    var index = Enumerable.Range(i + 2, close - i - 2).Select(k => tokens[k]).ToArray();
                    variable |= index.Length == 0 || index.Any(t => !t.Number && !t.Is(",") && !t.Is("-"));
                    path[path.Count - 1] = (path[path.Count - 1].Name, string.Concat(index.Select(t => t.Text)));
                    i = close;
                }
                if (i + 1 >= end) break;
                if (!tokens[++i].Is(".") || i + 1 >= end) return Operand.Failed("expression");
            }
            return first.Text[0] == '#' ? Operand.Failed("localVariable") : variable ? Operand.Failed("variableIndex") : Global(path);
        }

        // "DB"."Member".Field; a dot inside quotes belongs to the name.
        private static IEnumerable<string> Segments(string path)
        {
            for (int i = 0; i < path.Length;)
            {
                int start = i;
                if (path[i] == '"') i = path.IndexOf('"', i + 1) + 1;
                else while (i < path.Length && path[i] != '.') i++;
                if (i <= start) { yield return path.Substring(start); yield break; }
                yield return path.Substring(start, i - start).Trim('"');
                i++;
            }
        }

        // PLCSIM Advanced names tags without quotes: DB.Member[1].Field.
        private static Operand Global(IReadOnlyList<(string Name, string Index)> path)
        {
            if (path.Count == 0 || path.Any(p => p.Name.Length == 0)) return Operand.Failed("expression");
            if (path.Any(p => p.Name.IndexOfAny(new[] { '.', '[', ']', '"' }) >= 0)) return Operand.Failed("specialName");
            string symbol = string.Join(".", path.Select(p => p.Index.Length == 0 ? p.Name : p.Name + "[" + p.Index + "]"));
            return new Operand { Root = path[0].Name, Symbol = symbol };
        }
    }
}
