using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>Finds where a block couples to physical addresses or global data instead of its interface.</summary>
    internal static class PlcBlockCouplingAnalyzer
    {
        internal enum CouplingKind { AbsoluteAddress, GlobalData }

        internal sealed class Coupling
        {
            internal CouplingKind Kind;
            internal string Operand = "";
            internal string Root = "";
            internal int? Network;
            internal int? Line;
            internal string Access = "unknown"; // read | write | unknown
            // A whole tag or data block without a member: global data only when the root is a known data block.
            internal bool SingleComponent;
        }

        private static readonly Regex AddressName = new Regex(@"^(?:(?:[IQEAM]|P[IQ])[XBWDL]?\d+|DB\d+(?:\.DB[XBWD]\d+)?)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // One record per occurrence, document order. notRead gets a reason per network the analyzer could not read.
        internal static List<Coupling> Analyze(BlockDocument block, XDocument? xml, List<string> notRead)
        {
            var result = new List<Coupling>();
            if (xml != null)
            {
                if (xml.Root == null || SimaticBlock(xml.Root) is not XElement owner) return result;
                int network = 0;
                foreach (var unit in owner.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit"))
                {
                    network++;
                    foreach (var access in PlcNetworkAccess.Read(unit)) ReadAccess(access, network, result);
                }
                return result;
            }
            foreach (var network in block.Networks)
            {
                if (network.Language.Equals("SCL", StringComparison.OrdinalIgnoreCase) || block.Format == "S7DCL")
                    ReadText(network, result);
                else notRead.Add("Network " + network.Index + " (" + network.Language + ") is not SCL or SIMATIC SD text.");
            }
            return result;
        }

        // "globalDb" | "instanceDb" | "globalData" (root not exported in this directory). blockTypes from BlockTypes.
        internal static string RootKind(string root, IReadOnlyDictionary<string, string> blockTypes) =>
            blockTypes.TryGetValue(root, out var type) ? type switch { "GlobalDB" => "globalDb", "InstanceDB" => "instanceDb", _ => "globalData" }
                : "globalData";

        // Block name to block type, first occurrence wins. A text DATA_BLOCK typed by an exported FB is an instance DB.
        internal static Dictionary<string, string> BlockTypes(IEnumerable<(string Name, string Type, string InstanceOf)> blocks)
        {
            var list = blocks.ToList();
            var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var block in list)
                if (block.Name.Length != 0 && !raw.ContainsKey(block.Name)) raw[block.Name] = block.Type;
            var result = new Dictionary<string, string>(raw, StringComparer.OrdinalIgnoreCase);
            foreach (var block in list)
            {
                string type = block.InstanceOf.Trim().Trim('"');
                if (block.Type == "GlobalDB" && type.Length != 0 && raw.TryGetValue(type, out var of) && of == "FB"
                        && raw.TryGetValue(block.Name, out var current) && current == "GlobalDB")
                    result[block.Name] = "InstanceDB";
            }
            return result;
        }

        private static void ReadAccess(NetworkAccess access, int network, List<Coupling> result)
        {
            XNamespace ns = access.Source.Name.Namespace;
            if (access.Scope == "Address")
            {
                if (access.Source.Element(ns + "Address") == null) return;
                result.Add(new Coupling { Kind = CouplingKind.AbsoluteAddress, Operand = LadTextRenderer.Operand(access.Source).text, Network = network,
                    Access = access.Kind });
                return;
            }
            if (access.Scope != "GlobalVariable") return;
            var components = access.Source.Element(ns + "Symbol")?.Elements(ns + "Component").ToList();
            if (components == null || components.Count == 0) return;
            string root = (string?)components[0].Attribute("Name") ?? "";
            if (root.Length == 0) return;
            result.Add(new Coupling { Kind = CouplingKind.GlobalData, Operand = LadTextRenderer.Operand(access.Source).text, Root = root,
                Network = network, Access = access.Kind, SingleComponent = components.Count < 2 });
        }

        private static void ReadText(NetworkInfo network, List<Coupling> result)
        {
            var tokens = PlcSemanticHazardAnalyzer.Tokens(network, out _, new HashSet<string>());
            bool scl = network.Language.Equals("SCL", StringComparison.OrdinalIgnoreCase);
            int depth = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                depth = Depth(token, depth);
                if (token.Text == "%")
                {
                    if (i > 0 && tokens[i - 1].Text == "." || i + 1 >= tokens.Count || !tokens[i + 1].Name || !AddressName.IsMatch(tokens[i + 1].Text))
                        continue;
                    string operand = "%" + tokens[i + 1].Text;
                    int next = i + 2;
                    if (next + 1 < tokens.Count && tokens[next].Text == "." && tokens[next + 1].Number)
                    {
                        operand += "." + tokens[next + 1].Text;
                        next += 2;
                    }
                    result.Add(new Coupling { Kind = CouplingKind.AbsoluteAddress, Operand = operand, Network = network.Index, Line = token.Line,
                        Access = Direction(tokens, i, next, depth, scl) });
                    for (; i < next - 1; i++) depth = Depth(tokens[i + 1], depth);
                    continue;
                }
                // A quoted name after "." is a member of the preceding operand, not a global root.
                if (!token.Name || token.Text[0] != '"' || i > 0 && tokens[i - 1].Text == ".") continue;
                int end = QuotedEnd(token.Text);
                if (end < 0) continue;
                bool member = end + 1 < token.Text.Length;
                bool indexed = i + 1 < tokens.Count && tokens[i + 1].Text == "[";
                if (i + 1 < tokens.Count && tokens[i + 1].Text == "(") continue;
                int last = SkipSelectors(tokens, i + 1);
                string path = string.Concat(tokens.Skip(i).Take(last - i).Select(t => t.Text));
                result.Add(new Coupling { Kind = CouplingKind.GlobalData, Operand = path, Root = Unquote(token.Text.Substring(0, end + 1)),
                    Network = network.Index, Line = token.Line, Access = Direction(tokens, i, i + 1, depth, scl), SingleComponent = !member && !indexed });
            }
        }

        // Write when the operand is assigned at statement level or receives an output (=>). At a pin it is read only when the pin is a known
        // input; the interface of a called user block is not looked up here.
        private static string Direction(List<PlcSemanticHazardAnalyzer.Token> tokens, int start, int next, int depth, bool scl)
        {
            if (start >= 2 && tokens[start - 2].Text == "=" && tokens[start - 1].Text == ">") return "write";
            int j = SkipSelectors(tokens, next);
            string after = j < tokens.Count ? tokens[j].Text : "", before = start > 0 ? tokens[start - 1].Text : "";
            if (depth == 0)
                return after == ":=" ? "write" : after is "+" or "-" or "*" or "/" && j + 1 < tokens.Count && tokens[j + 1].Text == "=" ? "readWrite" : "read";
            int open = start - 1;
            for (int nested = 0; open >= 0; open--)
                if (tokens[open].Text is ")" or "]") nested++;
                else if (tokens[open].Text is "(" or "[" && nested-- == 0) break;
            // An index, an expression in parentheses and a part of a longer expression are values.
            if (open < 0 || tokens[open].Text == "[" || before is not (":=" or "(" or ",") || after is not (")" or ",")) return "read";
            if (PathPart.Before(tokens, open) is not { } call) return "read";
            string pin = before == ":=" && start >= 2 ? Unquote(tokens[start - 2].Text) : "", name = call.Path[call.Path.Count - 1].Name;
            if (pin.Equals("EN", StringComparison.OrdinalIgnoreCase) || PlcInstructionInputs.SystemPin(name, pin)) return "read";
            if (tokens[call.Start].Text[0] is '#' or '"' || call.Path.Count > 1) return "unknown";
            if (scl) return SclKeywords.Contains(name) || PlcInstructionInputs.Function(name, pin) ? "read" : "unknown";
            return pin.Length != 0 ? PlcInstructionInputs.SdPart(name, pin) ? "read" : "unknown" : name.ToUpperInvariant() switch
            {
                "CONTACT" or "I_CONTACT" => "read", "COIL" or "SCOIL" or "RCOIL" => "write", "P_TRIG" or "N_TRIG" => "readWrite", _ => "unknown"
            };
        }

        // Parenthesis depth after a token; a statement end resets it.
        internal static int Depth(PlcSemanticHazardAnalyzer.Token token, int depth) =>
            token.Text == ";" ? 0 : token.Text == "(" ? depth + 1 : token.Text == ")" && depth > 0 ? depth - 1 : depth;

        // Skips [ ... ] groups, .member pairs and .%X0 slices after an operand.
        internal static int SkipSelectors(List<PlcSemanticHazardAnalyzer.Token> tokens, int j)
        {
            while (j < tokens.Count)
            {
                if (tokens[j].Text == "[")
                {
                    int nested = 0;
                    for (; j < tokens.Count; j++)
                    {
                        if (tokens[j].Text == "[") nested++;
                        else if (tokens[j].Text == "]" && --nested == 0) break;
                    }
                    j++;
                }
                else if (tokens[j].Text == "." && j + 1 < tokens.Count && tokens[j + 1].Name) j += 2;
                else if (tokens[j].Text == "." && j + 2 < tokens.Count && tokens[j + 1].Text == "%" && tokens[j + 2].Name) j += 3;
                else break;
            }
            return j;
        }

        // Index of the closing quote of a leading quoted identifier ("" escapes a quote), or -1.
        internal static int QuotedEnd(string text)
        {
            for (int k = 1; k < text.Length; k++)
            {
                if (text[k] == '$') { k++; continue; }
                if (text[k] != '"') continue;
                if (k + 1 < text.Length && text[k + 1] == '"') { k++; continue; }
                return k;
            }
            return -1;
        }

        internal static string Unquote(string text) => text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"'
            ? text.Substring(1, text.Length - 2).Replace("\"\"", "\"") : text;
    }
}
