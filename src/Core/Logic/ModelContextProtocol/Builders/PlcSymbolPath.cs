using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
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
