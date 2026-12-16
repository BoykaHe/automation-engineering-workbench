using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    // Finding calls: every form of a call is a site, or is named with the reason why it is not.
    internal sealed partial class PlcLibraryContractAnalyzer
    {
        private static readonly HashSet<string> ControlStart = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "IF", "CASE", "FOR", "WHILE", "REPEAT" };
        private static readonly HashSet<string> ControlEnd = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "END_IF", "END_CASE", "END_FOR", "END_WHILE", "END_REPEAT" };
        private static readonly Regex ArrayPrefix = new Regex(@"\A(?:Array\s*\[[^\]]*\]\s*of\s+)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Masked =
            new Regex("\"[^\"\\n]*\"|//[^\\n]*|\\(\\*[\\s\\S]*?\\*\\)|/\\*[\\s\\S]*?\\*/|'(?:\\$.|''|[^'$])*'|\\{[^}]*\\}|(?i:\\bREGION(?![\\w.])[^\\n]*)",
            RegexOptions.CultureInvariant);
        private static readonly Regex CallLike =
            new Regex("(?:\"[^\"\\n]*\"|#\\w+|\\])(?:\\s*\\.\\s*(?:\\w+|\"[^\"\\n]*\"))*\\s*\\(", RegexOptions.CultureInvariant);

        private readonly Dictionary<string, List<InterfaceMember>> members = new Dictionary<string, List<InterfaceMember>>(StringComparer.OrdinalIgnoreCase);
        private readonly SortedSet<string> called = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> callDifferences = new List<string>();
        private int handled;

        // Blocks that the exports call but do not contain; library blocks write through their pins only.
        internal IEnumerable<string> MissingBlocks => called.Where(n => !blockTypes.ContainsKey(n) && !cards.ContainsKey(n) && !ambiguous.Contains(n));

        // A second, simpler count of the places that look like a call. A difference is reported instead of a silently missing call.
        private void CompareCalls(BlockDocument doc, int expected, int read)
        {
            if (expected != read) callDifferences.Add(doc.BlockName + ": " + expected + " places look like a block call, " + read + " were read");
        }

        private static int CallLikePlaces(BlockDocument doc)
        {
            string source = File.Exists(doc.SourcePath) ? File.ReadAllText(doc.SourcePath, Encoding.UTF8)
                : string.Join("\n", doc.Networks.SelectMany(n => n.SourceLines));
            return CallLike.Matches(Masked.Replace(source, m => m.Value[0] == '"' ? m.Value : " ")).Count;
        }

        private static HashSet<XElement> ConditionalCalls(XElement block)
        {
            var calls = new HashSet<XElement>();
            bool jumped = false;
            foreach (var text in block.Descendants().Where(e => e.Name.LocalName is "StructuredText" or "FlgNet"))
            {
                if (text.Name.LocalName == "FlgNet")
                {
                    if (jumped) calls.UnionWith(text.Descendants().Where(e => e.Name.LocalName == "CallInfo"));
                    jumped |= text.Descendants().Any(e => e.Name.LocalName == "Part" && JumpPart.IsMatch((string?)e.Attribute("Name") ?? ""));
                    continue;
                }
                int depth = jumped ? 1 : 0;
                foreach (var element in text.Descendants())
                {
                    string token = element.Name.LocalName == "Token" ? (string?)element.Attribute("Text") ?? "" : "";
                    // The level of a return is never closed: everything behind it is conditional.
                    if (ControlStart.Contains(token) || JumpStatement.Contains(token)) depth++;
                    else if (ControlEnd.Contains(token)) depth--;
                    else if (depth > 0 && element.Name.LocalName == "CallInfo") calls.Add(element);
                    jumped |= JumpStatement.Contains(token);
                }
            }
            return calls;
        }

        // Behind a jump or a return nothing is certain to run.
        private static readonly Regex JumpPart = new Regex(@"\A(?:Jump|Jmp|Return|Ret\z|Switch)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly HashSet<string> JumpStatement = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "RETURN", "GOTO" };

        private static bool EnabledBySignal(XElement info)
        {
            string uid = (string?)info.Parent?.Attribute("UId") ?? "";
            bool Enable(XElement e) => e.Name.LocalName == "NameCon" && (string?)e.Attribute("UId") == uid && (string?)e.Attribute("Name") == "en";
            return info.Ancestors().First(e => e.Name.LocalName == "FlgNet").Descendants().Where(e => e.Name.LocalName == "Wire" && e.Elements().Any(Enable))
                .SelectMany(w => w.Elements()).Any(e => !Enable(e) && e.Name.LocalName is not ("OpenCon" or "Powerrail"));
        }

        private static string MemberType(IEnumerable<InterfaceMember> interfaceMembers, string path, bool instances = false) => interfaceMembers
            .FirstOrDefault(m => m.Path.Equals(path, StringComparison.OrdinalIgnoreCase) && (!instances || m.Section is "Static" or "InOut"))?.Datatype is {
                } type
                ? ArrayPrefix.Replace(type.Trim(), "") : "";

        private static string MemberPath(IEnumerable<PathPart> path) => string.Join(".", path.Select(p => MemberPathSegment(p.Name)));

        // Null when the parenthesis belongs to a keyword, an instruction or a block that is no library block.
        private CallSite? TextSite(BlockDocument doc, PlcSemanticHazardAnalyzer.Token start, IReadOnlyList<PathPart> path, bool scl)
        {
            bool local = start.Text[0] == '#', bare = !local && start.Text[0] != '"';
            if (!bare || path.Any(p => p.Index.Length != 0)) handled++;
            if (bare && (!scl || path.Count == 1 && SclKeywords.Contains(path[0].Name))) return null;
            // "DB".Timer.TON(...) names the instruction of a system instance.
            if (path.Count > 1 && PlcOfflineReferences.ReferenceIndex.IecInstanceType.IsMatch(path[path.Count - 1].Name)) return null;
            var site = new CallSite { File = doc.SourcePath, Caller = doc.BlockName, Line = start.Line, Form = bare ? "bare" : "text",
                InstanceName = PathPart.Text(path), LocalInstance = local };
            if (path.Any(p => p.Index == PathPart.Any)) site.Problem = "variableInstance";
            if (!local)
            {
                site.PendingDb = path[0].Name;
                site.InstanceMember = MemberPath(path.Skip(1));
                if (!bare) called.Add(site.PendingDb);
                return site;
            }
            string type = MemberType(doc.Members, MemberPath(path), instances: true);
            // #Inst._.FB_Motor(...) names the block type behind the instance.
            if (type.Length == 0 && path.Count > 1) type = path[path.Count - 1].Name is var selector && path[path.Count - 2].Name == "_" ? "\"" + selector
                + "\""
                : MemberType(doc.Members, MemberPath(path.Take(path.Count - 1)), instances: true) is { Length: > 0 } before && TypeName(before)
                    .Equals(selector, StringComparison.OrdinalIgnoreCase) ? before : "";
            if (type.Length == 0)
            {
                unresolved++;
                site.Unnamed = true;
                site.Problem = "unresolvedInstance";
                return site;
            }
            site.Callee = TypeName(type);
            if (cards.ContainsKey(site.Callee) || ambiguous.Contains(site.Callee)) return site;
            if (type[0] == '"' || type.StartsWith("_.", StringComparison.Ordinal)) called.Add(site.Callee);
            return null;
        }

        /// <summary>The interface section of a pin. callee is written as in the program: a block name, "DB" or #Instance. Null: block not known.</summary>
        internal string? Section(string caller, string callee, string pin)
        {
            // "DB".Timer.TON(...), #Timer(...) of type TON_TIME and "IEC_Timer_0_DB"(...): the pins of the system instance are known.
            bool SystemPin(string type) => PlcInstructionInputs.Instance(pin) && PlcOfflineReferences.ReferenceIndex.IecInstanceType.IsMatch(type);
            if (SystemPin(callee.Substring(callee.LastIndexOf('.') + 1).Trim('"', '#'))) return "Input";
            if (callee.StartsWith("#", StringComparison.Ordinal))
                callee = members.TryGetValue(caller, out var own) ? TypeName(MemberType(own, callee.Substring(1), instances: true)) : "";
            else if (callee.IndexOf("\".", StringComparison.Ordinal) is var dot && dot > 0)
                callee = members.TryGetValue(callee.Substring(1, dot - 1), out var db) ? TypeName(MemberType(db, callee.Substring(dot + 2))) : "";
            else callee = callee.Trim('"');
            if (instanceDbs.TryGetValue(callee, out var fb)) callee = fb;
            if (SystemPin(callee)) return "Input";
            if (cards.TryGetValue(callee, out var card) && card.Json["interface"] is System.Text.Json.Nodes.JsonObject pins)
                return Find(pins, pin).Section switch { "inOut" => "InOut", "in" => "Input", "out" => "Output", _ => "" };
            return members.TryGetValue(callee, out var list)
                ? list.FirstOrDefault(m => m.Path.Equals(MemberPathSegment(pin), StringComparison.OrdinalIgnoreCase))?.Section ?? "" : null;
        }
    }
}
