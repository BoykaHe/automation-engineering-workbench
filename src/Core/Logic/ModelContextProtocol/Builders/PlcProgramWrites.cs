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
    /// The global symbols that the read exports write: call outputs and InOut pins, coils, box outputs and assignments. An access whose
    /// direction cannot be classified counts as a write. Writes the exports cannot show are named in NotSeen.
    /// </summary>
    internal sealed class PlcProgramWrites
    {
        private sealed class Write
        {
            internal IReadOnlyList<PathPart> Path = Array.Empty<PathPart>();
            internal string Block = "", How = "", Callee = "", Pin = "";
            internal int? Network, Line;
        }

        private static readonly HashSet<string> ReadingParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "CONTACT", "I_CONTACT", "P_TRIG", "N_TRIG" };

        private readonly List<Write> writes = new List<Write>();
        // A value given to a pin with := is written only when the pin is an InOut; that needs the interface of the called block.
        private readonly List<Write> actuals = new List<Write>();
        private readonly SortedSet<string> notSeen = new SortedSet<string>(StringComparer.Ordinal);

        internal void NotSeen(string place) => notSeen.Add(place);

        internal JsonArray NotSeenRows => new JsonArray(notSeen.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());

        /// <summary>Adds the InOut actuals. section gets caller, callee as written and pin; it returns null when the called block is not known.</summary>
        internal void Complete(Func<string, string, string, string?> section)
        {
            foreach (var actual in actuals)
            {
                string? found = section(actual.Block, actual.Callee, actual.Pin);
                if (found == "InOut") writes.Add(actual);
                else if (found == null)
                    NotSeen(Place(actual) + ": whether pin " + actual.Pin + " of " + (actual.Callee.Length == 0 ? "the called block" : actual.Callee)
                        + " writes its operand");
            }
            actuals.Clear();
        }

        internal JsonObject? Find(IReadOnlyList<PathPart> path)
        {
            var write = writes.FirstOrDefault(w => PathPart.Overlap(w.Path, path));
            if (write == null) return null;
            var row = new JsonObject { ["block"] = write.Block, ["how"] = write.How };
            if (write.Network.HasValue) row["network"] = write.Network.Value;
            if (write.Line.HasValue) row["line"] = write.Line.Value;
            return row;
        }

        private static string Place(Write write) => write.Block + (write.Network.HasValue ? " network " + write.Network : "")
            + (write.Line.HasValue ? " line " + write.Line : "");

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
                foreach (var access in PlcNetworkAccess.Read(unit, out string language, out bool classified))
                {
                    var write = new Write { Block = document.BlockName, Network = number,
                        How = classified && access.Kind != "unknown" ? access.WriteKind ?? "" : "possible write in " + language };
                    if (access.Scope == "Address")
                    {
                        if (access.Kind != "read") NotSeen(Place(write) + ": an absolute address without a symbol");
                        continue;
                    }
                    if (access.Scope != "GlobalVariable") continue;
                    write.Path = PathPart.Of(access.Source);
                    if (write.Path.Count == 0) continue;
                    if (access.Kind != "read") { writes.Add(write); continue; }
                    var parameter = access.Source.Parent;
                    if (parameter?.Name.LocalName != "Parameter" || parameter.Parent?.Name.LocalName != "CallInfo" || parameter.Attribute("Section") != null)
                        continue;
                    write.Callee = ReadCall(parameter.Parent!).Callee;
                    write.Pin = (string?)parameter.Attribute("Name") ?? "";
                    write.How = "callInOut";
                    actuals.Add(write);
                }
            }
        }

        private void ReadText(BlockDocument document, NetworkInfo network)
        {
            var tokens = PlcSemanticHazardAnalyzer.Tokens(network, out _, new HashSet<string>());
            bool scl = network.Language.Equals("SCL", StringComparison.OrdinalIgnoreCase);
            if (!scl && !network.Language.Equals("LAD", StringComparison.OrdinalIgnoreCase) && !network.Language
                    .Equals("FBD", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Count > 0) NotSeen(document.BlockName + " network " + network.Index + ": language " + network.Language);
                return;
            }
            // Open parentheses with the called block or box; user is false for a box, an instruction and an expression.
            var open = new Stack<(string Name, bool User)>();
            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (token.Is("(") || token.Is("["))
                {
                    var call = token.Is("(") ? PathPart.Before(tokens, i) : null;
                    bool user = call != null && tokens[call.Value.Start].Text[0] is '#' or '"';
                    open.Push((call == null ? "" : user ? tokens[call.Value.Start].Text : string.Join(".", call.Value.Path.Select(p => p.Name)), user));
                    continue;
                }
                if (token.Is(")") || token.Is("]")) { if (open.Count != 0) open.Pop(); continue; }
                if (token.Is(";")) open.Clear();
                if (token.Is("%") && (i == 0 || !tokens[i - 1].Is(".")))
                {
                    bool written = scl ? open.Count == 0 && i + 2 < tokens.Count && tokens.Skip(i + 1).Take(4).Any(t => t.Is(":="))
                        || Output(tokens, i) : Output(tokens, i) || open.Count != 0 && !ReadingParts.Contains(open.Peek().Name);
                    if (written) NotSeen(document.BlockName + " line " + token.Line + ": an absolute address without a symbol");
                    continue;
                }
                if (!token.Name || token.Text[0] != '"' || i > 0 && tokens[i - 1].Is(".")) continue;
                var path = PathPart.Read(tokens, i, out int end);
                bool At(int index, string text) => index >= 0 && index < tokens.Count && tokens[index].Is(text);
                if (At(end, "(")) continue;
                // A quoted formal pin, as in "Pin" := value.
                if (open.Count != 0 && (At(end, ":=") || Output(tokens, end + 2)) && i > 0 && (tokens[i - 1].Is("(") || tokens[i - 1].Is(","))) continue;
                var write = new Write { Path = path, Block = document.BlockName, Line = token.Line };
                if (Output(tokens, i)) write.How = "callOutput";
                else if (scl && open.Count == 0 && (At(end, ":=") || At(end + 1, "=") && tokens[end].Text is "+" or "-" or "*" or "/")) write.How =
                    "assignment";
                else if (At(i - 1, ":=") && open.Count != 0)
                {
                    if (!open.Peek().User) continue;
                    write.How = "callInOut";
                    write.Callee = open.Peek().Name;
                    write.Pin = tokens[i - 2].Text.Trim('"');
                    actuals.Add(write);
                    continue;
                }
                else if (!scl && open.Count != 0 && At(i - 1, "(") && !ReadingParts.Contains(open.Peek().Name))
                    write.How = open.Peek().Name.IndexOf("coil", StringComparison.OrdinalIgnoreCase) >= 0 ? "coil" : "possible write";
                else continue;
                writes.Add(write);
            }
        }

        // => in front of the token.
        private static bool Output(List<PlcSemanticHazardAnalyzer.Token> tokens, int index) =>
            index >= 2 && index <= tokens.Count && tokens[index - 1].Is(">") && tokens[index - 2].Is("=");
    }

    /// <summary>One component of a symbol. Index is empty without an index and Any when it is not a literal.</summary>
    internal readonly struct PathPart
    {
        internal const string Any = "*";
        internal readonly string Name, Index;
        internal PathPart(string name, string index = "") { Name = name; Index = index; }

        // True when one symbol contains the other or both can be the same.
        internal static bool Overlap(IReadOnlyList<PathPart> first, IReadOnlyList<PathPart> second)
        {
            for (int i = 0; i < Math.Min(first.Count, second.Count); i++)
                if (!first[i].Name.Equals(second[i].Name, StringComparison.OrdinalIgnoreCase)
                    || first[i].Index.Length != 0 && second[i].Index.Length != 0 && first[i].Index != Any && second[i].Index != Any
                        && first[i].Index != second[i].Index) return false;
            return first.Count != 0 && second.Count != 0;
        }

        internal static string Text(IEnumerable<PathPart> path) =>
            string.Join(".", path.Select(p => p.Index.Length == 0 ? p.Name : p.Name + "[" + p.Index + "]"));

        // The components of an Access or Instance element.
        internal static IReadOnlyList<PathPart> Of(XElement element) => ((Child(element, "Symbol") ?? element).Elements()
            .Where(e => e.Name.LocalName == "Component").Select(component =>
            {
                var indexes = component.Elements().Where(e => e.Name.LocalName == "Access").Select(index =>
                    (string?)index.Attribute("Scope") is "LiteralConstant" or "TypedConstant"
                        ? PlcOfflineReferences.Site.ConstantIndex(Child(Child(index, "Constant"), "ConstantValue")?.Value ?? "",
                            Child(Child(index, "Constant"), "ConstantType")?.Value) : null).ToArray();
                // An index expression has operators between the Access elements.
                bool expression = component.Elements().Any(e => e.Name.LocalName == "Token" && (string?)e.Attribute("Text") is not ("[" or "]" or ","));
                bool array = indexes.Length != 0 || (string?)component.Attribute("AccessModifier") == "Array";
                return new PathPart((string?)component.Attribute("Name") ?? "", !array ? "" : expression || indexes.Length == 0 || indexes.Contains(null)
                    ? Any : string.Join(",", indexes));
            })).ToArray();

        // Reads the path that starts at a name token; end is the first token after it, behind a slice such as .%X3.
        internal static IReadOnlyList<PathPart> Read(List<PlcSemanticHazardAnalyzer.Token> tokens, int start, out int end)
        {
            var path = Segments(tokens[start].Text.TrimStart('#')).Select(name => new PathPart(name)).ToList();
            end = start + 1;
            while (end < tokens.Count)
            {
                if (tokens[end].Is("["))
                {
                    int close = Close(tokens, end);
                    if (close < 0) break;
                    path[path.Count - 1] = new PathPart(path[path.Count - 1].Name, Literal(tokens, end + 1, close) ?? Any);
                    end = close + 1;
                }
                else if (tokens[end].Is(".") && end + 1 < tokens.Count && tokens[end + 1].Name)
                {
                    path.AddRange(Segments(tokens[end + 1].Text).Select(name => new PathPart(name)));
                    end += 2;
                }
                else if (tokens[end].Is(".") && end + 2 < tokens.Count && tokens[end + 1].Is("%")) { end += 3; break; }
                else break;
            }
            return path;
        }

        // The path that ends directly before an opening parenthesis, or null when an operator or keyword stands there.
        internal static (int Start, IReadOnlyList<PathPart> Path)? Before(List<PlcSemanticHazardAnalyzer.Token> tokens, int parenthesis)
        {
            int last = parenthesis;
            // "DB"{ attributes }( ... )
            if (last > 0 && tokens[last - 1].Is("}"))
                do last--; while (last > 0 && !tokens[last].Is("{"));
            int start = last - 1;
            while (start >= 0)
            {
                if (tokens[start].Is("]"))
                {
                    int depth = 0;
                    for (; start >= 0; start--)
                        if (tokens[start].Is("]")) depth++;
                        else if (tokens[start].Is("[") && --depth == 0) break;
                    start--;
                    continue;
                }
                if (!tokens[start].Name) return null;
                if (start == 0 || !tokens[start - 1].Is(".")) break;
                start -= 2;
            }
            if (start < 0) return null;
            var path = Read(tokens, start, out int end);
            return end == last ? (start, path) : null;
        }

        private static int Close(List<PlcSemanticHazardAnalyzer.Token> tokens, int open)
        {
            int depth = 0;
            for (int i = open; i < tokens.Count; i++)
                if (tokens[i].Is("[")) depth++;
                else if (tokens[i].Is("]") && --depth == 0) return i;
            return -1;
        }

        // Literal numbers separated by commas; anything else, also 3-1, is an expression.
        private static string? Literal(List<PlcSemanticHazardAnalyzer.Token> tokens, int start, int end)
        {
            var values = new List<string>();
            for (int i = start; i < end; i++)
            {
                string sign = tokens[i].Is("-") ? "-" : "";
                if (sign.Length != 0) i++;
                string? value = i < end && tokens[i].Number ? PlcOfflineReferences.Site.ConstantIndex(sign + tokens[i].Text, null) : null;
                if (value == null || ++i < end && !tokens[i].Is(",") || i == end - 1) return null;
                values.Add(value);
            }
            return values.Count == 0 ? null : string.Join(",", values);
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
    }
}
