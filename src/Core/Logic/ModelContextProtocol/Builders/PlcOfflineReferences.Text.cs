using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.Adapters.Contracts;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        internal sealed partial class ReferenceIndex
        {
            private readonly List<(string Path, string Id)> sdFiles = new();
            private readonly Dictionary<string, HashSet<string>> udtMembers = new(StringComparer.OrdinalIgnoreCase);
            private const string UnknownAccess = "One or more operand accesses could not be classified";
            internal static readonly Regex IecInstanceType = new Regex(
                @"\A(?:(?:TONR?|TOF|TP|IEC_L?TIMER)(?:_L?TIME)?|(?:CTUD?|CTD|IEC_U?[SDL]?COUNTER)(?:_U?[SDL]?INT)?|[RF]_TRIG)\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            // Stands for the called block in the context of a system instance: timer, counter or edge.
            private const string SystemInstance = "TON";

            // Defer SD until we know which sibling XML files actually supplied blocks. Resolve networks
            // only after all remaining SD declarations (including instance DBs and interfaces) are known.
            private void CompleteSd()
            {
                if (sdFiles.Count == 0) return;
                var xmlIds = new HashSet<string>(Entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
                var codeBlocks = new List<(Entry Entry, List<NetworkInfo> Networks, ILookup<string, InterfaceMember> Instances)>();
                foreach (var (path, id) in sdFiles)
                {
                    if (xmlIds.Contains(Path.ChangeExtension(id, ".xml")))
                    {
                        NotRead.Add(new JsonObject { ["file"] = id, ["reason"] = "Same block also supplied as SimaticML; SimaticML indexed" });
                        continue;
                    }
                    try
                    {
                        var doc = ReadSdDocument(path);
                        if (doc.Format != "S7DCL" || doc.BlockName.Length == 0) throw new InvalidDataException("Missing SIMATIC SD block declaration.");
                        if (doc.BlockType == "PlcStruct")
                        {
                            RememberUdt(doc.BlockName, SdMembers(doc).Select(m => m.Name));
                            NotRead.Add(new JsonObject { ["file"] = id, ["reason"] = "UDT (TYPE) is not indexed" });
                            continue;
                        }
                        var entry = ReadSdBlock(doc, path, id);
                        Entries.Add(entry);
                        if (doc.BlockType != "GlobalDB")
                        {
                            var instances = doc.Members.ToLookup(m => m.Path, StringComparer.OrdinalIgnoreCase);
                            codeBlocks.Add((entry, doc.Networks, instances));
                        }
                    }
                    catch (Exception ex)
                    {
                        SdFailure(id, ex);
                    }
                }
                sdFiles.Clear();
                Entries.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
                var names = ByName();
                foreach (var db in Entries.Where(e => e.DeclarationLine.HasValue && e.Kind == "SW.Blocks.GlobalDB" && e.InstanceOf.Length > 0))
                {
                    string declaration = db.InstanceOf;
                    string type = SdType(declaration);
                    if (udtMembers.TryGetValue(type, out var members)) db.Members.UnionWith(members);
                    else if (!type.StartsWith("Array[", StringComparison.OrdinalIgnoreCase) && !type.Equals("Array", StringComparison.OrdinalIgnoreCase)
                        && (!names.TryGetValue(type, out var targets) || targets.All(t => t.Kind == "SW.Blocks.FB")))
                    {
                        db.Kind = "SW.Blocks.InstanceDB";
                        db.InstanceOf = type;
                        // Instance DB headers also use bare names for user FBs, including missing exports.
                        db.SdSystemInstance = !names.ContainsKey(type) && !IsUserSdType(declaration) && IecInstanceType.IsMatch(type);
                        continue;
                    }
                    db.InstanceOf = "";
                }
                foreach (var (entry, networks, instances) in codeBlocks)
                    ReadSdNetworks(entry, networks, names, instances);
            }

            internal void ReadSdNetworks(Entry entry, List<NetworkInfo> networks, Dictionary<string, Entry[]> names, ILookup<string, InterfaceMember> instances)
            {
                int classified = 0;
                var unread = new List<JsonObject>();
                try
                {
                    foreach (var network in networks)
                    {
                        if (network.Language is "LAD" or "FBD" or "SCL")
                        {
                            foreach (string gap in ReadSdNetwork(entry, network, names, instances)) unread.Add(Gap(entry.Id, network.Index - 1, gap));
                            classified++;
                        }
                        else unread.Add(Gap(entry.Id, network.Index - 1, network.Language + " network source is missing or not classified"));
                    }
                }
                catch (Exception ex)
                {
                    Entries.Remove(entry);
                    SdFailure(entry.Id, ex);
                    return;
                }
                ClassifiedNetworks += classified;
                foreach (var gap in unread) NotRead.Add(gap);
            }

            private void SdFailure(string id, Exception ex)
            {
                Failures.Add(new JsonObject { ["file"] = id, ["reason"] = ex.Message });
                NotRead.Add(new JsonObject { ["file"] = id, ["reason"] = ex.Message });
            }

            private void RememberUdt(string type, IEnumerable<string> members)
            {
                if (!udtMembers.TryGetValue(type, out var fields)) udtMembers.Add(type, fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                fields.UnionWith(members);
            }

            private static IEnumerable<(string Section, string Name)> SdMembers(BlockDocument doc)
            {
                foreach (var member in doc.Members)
                {
                    string name = SdName(member.Path);
                    if (MemberPathSegment(name) == member.Path) yield return (member.Section, name);
                }
            }

            private static Entry ReadSdBlock(BlockDocument doc, string path, string id)
            {
                var entry = new Entry { Id = id, FilePath = path, Name = doc.BlockName, Language = doc.Language, DeclarationLine = doc.DeclarationLine,
                    InstanceOf = doc.InstanceOf, Kind = "SW.Blocks." + doc.BlockType };
                foreach (var (section, name) in SdMembers(doc))
                {
                    if (entry.Kind == "SW.Blocks.GlobalDB" && section == "Static") entry.Members.Add(name);
                    if (section is "Input" or "InOut") entry.Parameters[name] = section;
                }
                return entry;
            }

            private static string SdName(string token) => token.Length >= 2 && token[0] == '"' && token[token.Length - 1] == '"'
                ? token.Substring(1, token.Length - 2).Replace("\"\"", "\"") : token;

            private static string SdType(string type) => SdName(type.StartsWith("_.", StringComparison.Ordinal) ? type.Substring(2) : type);

            private static bool IsUserSdType(string type) => type.StartsWith("_.", StringComparison.Ordinal)
                || type.StartsWith("\"", StringComparison.Ordinal);

            private static readonly Regex SdArrayPrefix = new Regex(@"\A(?:Array\s*\[[^\]]+\]\s*of\s+)+",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            private static readonly Regex BareSdType = new Regex(@"\A[\p{L}_]\w*\z", RegexOptions.CultureInvariant);

            private const string Identifier = @"(?:""(?:\$[^\n]|""""|[^""$])*""|[\p{L}_]\w*)";
            private static readonly Regex SdLexeme = new Regex(
                @"'(?:\$[^\n]|''|[^'$])*('|$)|%[\w.]+|(?:U?[SDL]?INT|BYTE|WORD|DWORD|LWORD)#[+-]?[0-9][\w#]*|#?" +
                Identifier + @"|[0-9][\w#]*|:=|=>|[-+*/]=|\S", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            private static bool IsName(string text) => text.Length > 0 && (text[0] is '"' or '_' || char.IsLetter(text[0]));

            private static List<(string Text, int Line)> SdTokens(NetworkInfo network)
            {
                var tokens = new List<(string, int)>();
                var comment = BlockComment.None;
                int braces = 0;
                for (int i = 0; i < network.SourceLines.Count; i++)
                {
                    if (network.OmittedCommentDelimiters?.TryGetValue(i, out var delimiter) == true)
                        comment = delimiter.EndsWith("(*", StringComparison.Ordinal) ? BlockComment.Paren
                            : delimiter.EndsWith("/*", StringComparison.Ordinal) ? BlockComment.Slash : BlockComment.None;
                    string code = StripComments(network.SourceLines[i], ref comment, out _, simaticSd: true);
                    foreach (Match match in SdLexeme.Matches(code))
                    {
                        string token = match.Value;
                        if (token == "{") braces++;
                        else if (token == "}" && braces > 0) braces--;
                        else if (braces == 0) tokens.Add((token, network.FileLineNumbers![i]));
                    }
                }
                return tokens;
            }

            // Index subscripts are scanned again as expressions so their global operands are independent reads.
            // Paired brackets let the path reader step over nested expressions in constant time.
            private static Dictionary<int, int> BracketEnds(List<(string Text, int Line)> tokens)
            {
                var open = new Stack<int>();
                var ends = new Dictionary<int, int>();
                for (int i = 0; i < tokens.Count; i++)
                    if (tokens[i].Text == "[") open.Push(i);
                    else if (tokens[i].Text == "]" && open.Count != 0) ends.Add(open.Pop(), i);
                return ends;
            }

            private static string? SdIndices(List<(string Text, int Line)> tokens, int start, int end)
            {
                var values = new List<string>();
                for (int i = start; i < end;)
                {
                    string sign = tokens[i].Text is "+" or "-" ? tokens[i++].Text : "";
                    if (i == end) return null;
                    string? value = Site.ConstantIndex(sign + tokens[i++].Text, null);
                    if (value == null) return null;
                    values.Add(value);
                    if (i < end && (tokens[i++].Text != "," || i == end)) return null;
                }
                return values.Count == 0 ? null : "[" + string.Join(",", values) + "]";
            }

            private static string TokenAt(List<(string Text, int Line)> tokens, int i) =>
                i >= 0 && i < tokens.Count ? tokens[i].Text : "";

            private static (string[] Components, int End, string? Suffix, bool Indexed) SdPath(List<(string Text, int Line)> tokens,
                Dictionary<int, int> ends, int start)
            {
                var components = new List<string>();
                var suffix = new StringBuilder();
                bool exact = true, indexed = false;
                int end = start;
                while (true)
                {
                    string name = SdName(tokens[end++].Text.TrimStart('#'));
                    if (components.Count > 0) suffix.Append('.').Append(Site.Quote(name));
                    components.Add(name);
                    while (ends.TryGetValue(end, out var close))
                    {
                        indexed = true;
                        string? indices = SdIndices(tokens, end + 1, close);
                        exact &= indices != null;
                        suffix.Append(indices);
                        end = close + 1;
                    }
                    if (TokenAt(tokens, end) != "." || !IsName(TokenAt(tokens, end + 1))) break;
                    end++;
                }
                if (TokenAt(tokens, end) == "." && TokenAt(tokens, end + 1).StartsWith("%", StringComparison.Ordinal))
                {
                    exact = false;
                    end += 2;
                }
                return (components.ToArray(), end, exact ? suffix.ToString() : null, indexed);
            }

            private static (string Instance, string Declaration, bool CanResolve) SdLocalInstance(string[] components, string selector,
                ILookup<string, InterfaceMember> instances)
            {
                string instance = string.Join(".", components.Select(MemberPathSegment));
                var members = instances[instance].Take(2).ToArray();
                if (members.Length == 1)
                    return (instance, members[0].Datatype, members[0].Section is "Static" or "InOut");
                if (members.Length == 0 && selector.Length != 0)
                {
                    int count = components.Length - (selector.StartsWith("_.", StringComparison.Ordinal) ? 2 : 1);
                    return (string.Join(".", components.Take(count).Select(MemberPathSegment)), selector, true);
                }
                return (instance, "", false);
            }

            private static Entry? SdCall(Entry caller, string[] components, string selector, bool local, bool indexed,
                int network, int line, Dictionary<string, Entry[]> names, ILookup<string, InterfaceMember> instances, HashSet<string> gaps)
            {
                Entry? Unique(string name) => names.TryGetValue(name, out var found) && found.Length == 1 ? found[0] : null;
                string target = components[0];
                string? instance = null;
                var callee = Unique(target);
                bool globalDb = !local && callee?.Kind == "SW.Blocks.InstanceDB";
                if (local)
                {
                    var (member, declaration, canResolve) = SdLocalInstance(components, selector, instances);
                    if (indexed) declaration = SdArrayPrefix.Replace(declaration, "");
                    if (BareSdType.IsMatch(declaration)) return null;
                    instance = member;
                    target = canResolve && IsUserSdType(declaration) ? SdType(declaration) : "";
                }
                else if (components.Length == 1 && globalDb)
                {
                    instance = target;
                    target = callee!.InstanceOf;
                    if (callee.SdSystemInstance || !callee.DeclarationLine.HasValue && Unique(target)?.Kind != "SW.Blocks.FB"
                        && IecInstanceType.IsMatch(target)) return null;
                }
                if (indexed || !local && components.Length > 1)
                {
                    if (local || !IecInstanceType.IsMatch(selector)) gaps.Add("Indirect/dynamic call is not classified");
                    return null;
                }
                caller.Calls.Add((globalDb ? "" : target, network, instance, globalDb, line));
                if (instance == null) return callee;
                callee = Unique(target);
                return callee?.Kind == "SW.Blocks.FB" ? callee : null;
            }

            private static (string Access, string? Write) ClassifySdOperand(string language, (string Part, bool Call, Entry? Callee) context,
                string previous, string next, string pin, bool topLevel, bool rungHead, HashSet<string> gaps)
            {
                var (part, call, callee) = context;
                if (part == "[") return ("Read", null);
                // Only a single symbol can be an InOut or a Variant; an expression is a value.
                bool single = previous is ":=" or "(" or "," && next is ")" or ",";
                if (!topLevel && language == "SCL" && previous != "=>")
                {
                    if (!single || !call
                            && (part.Length == 0 || SclKeywords.Contains(part) || PlcInstructionInputs.Function(part, previous == ":=" ? pin : "")))
                        return ("Read", null);
                    if (!call) { gaps.Add(UnknownAccess); return ("Unknown", null); }
                }
                if (!topLevel && previous == ":=")
                {
                    if (call)
                    {
                        if (part == SystemInstance && PlcInstructionInputs.Instance(pin))
                        {
                            if (language != "SCL") gaps.Add("parameter direction not verified");
                            return ("Read", null);
                        }
                        if (language != "SCL" && callee != null && pin.Equals("EN", StringComparison.OrdinalIgnoreCase)) return ("Read", null);
                        if (callee != null && callee.Parameters.TryGetValue(pin, out var direction))
                        {
                            return direction == "InOut" ? ("ReadWrite", "callInOut") : ("Read", null);
                        }
                        // An SCL call without a callee is already listed as unresolved.
                        if (language != "SCL") gaps.Add("parameter direction not verified");
                        else if (callee != null) gaps.Add(UnknownAccess);
                        return ("Unknown", null);
                    }
                    if (PlcInstructionInputs.SdPart(part, pin)) return ("Read", null);
                    gaps.Add(UnknownAccess);
                    return ("Unknown", null);
                }
                if (language == "SCL")
                {
                    if (topLevel && next == ":=") return ("Write", "stAssign");
                    if (topLevel && next is "+=" or "-=" or "*=" or "/=") return ("ReadWrite", "stAssign");
                    if (!topLevel && previous != "=>") { gaps.Add(UnknownAccess); return ("Unknown", null); }
                    if (!topLevel && previous == "=>") return ("Write", "callOutput");
                    return ("Read", null);
                }
                if (rungHead) return ("Read", null);
                if (previous == "=>" && call) return ("Write", "callOutput");
                if (previous == "=>" && part.Length > 0) return ("Write", "partOutput");
                if (previous == "(" && next == ")")
                {
                    switch (part)
                    {
                        case "COIL": return ("Write", "assign");
                        case "SCOIL": return ("Write", "set");
                        case "RCOIL": return ("Write", "reset");
                        case "CONTACT": case "I_CONTACT": return ("Read", null);
                        // The operand keeps the last state of the signal.
                        case "P_TRIG": case "N_TRIG": return ("ReadWrite", "partOutput");
                    }
                }
                gaps.Add(UnknownAccess);
                return ("Unknown", null);
            }

            private static IEnumerable<string> ReadSdNetwork(Entry entry, NetworkInfo network, Dictionary<string, Entry[]> names,
                ILookup<string, InterfaceMember> instances)
            {
                var tokens = SdTokens(network);
                var ends = BracketEnds(tokens);
                var gaps = new HashSet<string>(StringComparer.Ordinal);
                var contexts = new Stack<(string Part, bool Call, Entry? Callee)>();
                var callStarts = new Dictionary<int, (string Part, bool Call, Entry? Callee)>();
                for (int i = 0; i < tokens.Count; i++)
                {
                    var (token, line) = tokens[i];
                    switch (token)
                    {
                        case "(": contexts.Push(callStarts.TryGetValue(i, out var call) ? call : ("", false, null)); continue;
                        case "[": contexts.Push(("[", false, null)); continue;
                        case ")": case "]": if (contexts.Count > 0) contexts.Pop(); continue;
                        case ";": contexts.Clear(); continue;
                    }
                    string previous = TokenAt(tokens, i - 1);
                    if (previous == ".") continue;
                    if (token[0] == '%') { gaps.Add("Absolute address has no symbol"); continue; }
                    bool local = token[0] == '#';
                    if (!local && token[0] != '"')
                    {
                        if (!IsName(token) || TokenAt(tokens, i + 1) != "(") continue;
                        if (network.Language != "SCL" || !names.TryGetValue(token, out var blocks)
                            || !blocks.Any(b => b.Kind is "SW.Blocks.FC" or "SW.Blocks.FB" or "SW.Blocks.InstanceDB"))
                        {
                            callStarts[i + 1] = (token.ToUpperInvariant(), false, null);
                            continue;
                        }
                    }

                    var path = SdPath(tokens, ends, i);
                    string next = TokenAt(tokens, path.End);
                    if (next == "(")
                    {
                        string selector = path.Components.Length > 1 && IsName(TokenAt(tokens, path.End - 1)) ? tokens[path.End - 1].Text : "";
                        if (selector.Length != 0 && path.Components.Length > 2 && TokenAt(tokens, path.End - 3) == "_") selector = "_." + selector;
                        var callee = SdCall(entry, path.Components, selector, local, path.Indexed, network.Index - 1, line, names, instances, gaps);
                        bool system = callee == null && (IecInstanceType.IsMatch(selector) || local
                                && SdLocalInstance(path.Components, selector, instances).Declaration is var declared && IecInstanceType
                                    .IsMatch(SdArrayPrefix.Replace(declared, ""))
                            || !local && path.Components.Length == 1 && names.TryGetValue(path.Components[0], out var dbs) && dbs.Length == 1
                                && IecInstanceType.IsMatch(dbs[0].InstanceOf));
                        callStarts[path.End] = (system ? SystemInstance : "", true, callee);
                        continue;
                    }
                    if (local || contexts.Count > 0 && next is ":=" or "=>") continue; // Local operand or quoted formal pin.
                    var context = contexts.Count > 0 ? contexts.Peek() : ("", false, (Entry?)null);
                    bool rungHead = previous.Equals("RUNG", StringComparison.OrdinalIgnoreCase) && tokens[i - 1].Line == line;
                    var (access, write) = ClassifySdOperand(network.Language, context, previous, next, SdName(TokenAt(tokens, i - 2)),
                        contexts.Count == 0, rungHead, gaps);
                    entry.Symbols.Add(new Site(entry, network.Index - 1, network.Title, network.Language, path.Components, "GlobalVariable",
                        access, write, write == "assign" ? path.Suffix : null, line));
                }
                return gaps;
            }
        }
    }
}
