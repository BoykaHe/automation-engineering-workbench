using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;
using static TiaMcp.Logic.ModelContextProtocol.PlcBlockCouplingAnalyzer;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>Finds exported FB/FC blocks that can move into a component library: couplings, call and data-type closure, missing members.</summary>
    internal static class ReusableBlockExtractor
    {
        internal const int MaxDocuments = 2000;
        private const int MaxFolders = 4000;
        private const long MaxFileBytes = 16L * 1024 * 1024, MaxTotalBytes = 64L * 1024 * 1024;
        internal const string NotExported = "Not in supplied exports";
        private static readonly string[] Extensions = { ".xml", ".scl", ".s7dcl", ".udt" };
        private static readonly string[] Kinds = { "FB", "FC", "OB", "GlobalDB", "InstanceDB", "PlcStruct" };
        private static readonly Regex QuotedName = new Regex("\"((?:[^\"]|\"\")+)\"", RegexOptions.CultureInvariant);
        private static readonly Regex KnowHowProtect = new Regex(@"^\s*KNOW_HOW_PROTECT\s*;?\s*$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>One exported block or PLC data type. Id is the file path relative to the scanned directory with '/' separators.</summary>
        internal sealed class Member
        {
            internal string Id = "", Name = "", Kind = "", Path = "";
            internal bool KnowHowProtected;
            // Line of a second block declaration in the same text source; 0 when the file declares one block.
            internal int AdditionalDeclarationLine;
            // The bytes that were analysed, and the companion .s7res bytes of an .s7dcl source; a package reuses them unchanged.
            internal byte[] Bytes = Array.Empty<byte>();
            internal byte[]? Resources;
            // Only couplings that make the block impure: absolute addresses, global/instance DB roots other than the block itself and whole
            // global PLC tags or constants. Kind: absoluteAddress | globalDb | instanceDb | globalData (DB member, DB not exported here) | globalTag.
            internal List<(Coupling Coupling, string Kind)> Couplings = new List<(Coupling, string)>();
            internal List<string> NotRead = new List<string>();
            internal List<string> Types = new List<string>();
            internal List<Missing> Missing = new List<Missing>();
            internal HashSet<string> GlobalInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal PlcOfflineReferences.Entry Entry = new PlcOfflineReferences.Entry();
            internal bool Clean => Couplings.Count == 0 && NotRead.Count == 0 && AdditionalDeclarationLine == 0;
            internal string MultipleBlocks => "The file " + Id + " declares more than one block (line " + AdditionalDeclarationLine
                + "); export one block per file.";
        }

        internal sealed class Missing
        {
            internal string Name = "", Kind = "", From = "", Reason = "";
        }

        internal sealed class Candidate
        {
            internal Member Block = null!;
            internal List<Member> Blocks = new List<Member>(), Types = new List<Member>();
            internal List<Missing> Missing = new List<Missing>();
            // Closure blocks other than the candidate that have couplings or unread networks.
            internal List<Member> ImpureMembers = new List<Member>();
            // Pure needs a clean block, clean closure blocks and a complete closure: a missing member cannot be checked.
            internal bool Pure => Reasons.Count == 0;
            internal bool NearCandidate => Block.Clean && ImpureMembers.Count != 0;

            internal List<string> Reasons
            {
                get
                {
                    var reasons = new List<string>();
                    if (Block.Couplings.Count != 0) reasons.Add("The block couples to global data or addresses; see couplings.");
                    if (Block.NotRead.Count != 0) reasons.Add("Part of the block was not read; see notRead.");
                    if (Block.AdditionalDeclarationLine != 0) reasons.Add(Block.MultipleBlocks);
                    foreach (var member in ImpureMembers)
                        reasons.Add(member.AdditionalDeclarationLine != 0 ? "Closure member " + member.Name + ": " + member.MultipleBlocks
                            : "Closure member " + member.Name + " couples to global data or addresses or was not read completely.");
                    foreach (var missing in Missing)
                        reasons.Add("Closure member \"" + missing.Name + "\" needed by " + missing.From + " is missing: " + missing.Reason + ".");
                    return reasons;
                }
            }
        }

        /// <summary>Selected blocks with their closure; a package needs Refused, Impure and Missing all empty.</summary>
        internal sealed class Selection
        {
            internal List<Member> Blocks = new List<Member>();
            // Selected blocks, closure blocks and PLC data types; ordinal by Id.
            internal List<Member> Members = new List<Member>();
            internal List<string> Files => Members.Select(m => m.Id).ToList();
            internal List<Missing> Missing = new List<Missing>();
            internal List<Member> Impure = new List<Member>();
            internal List<(string Name, string Reason)> Refused = new List<(string, string)>();
        }

        internal sealed class Scan
        {
            internal string Directory = "";
            internal int FileCount;
            internal List<Member> Members = new List<Member>();
            internal List<Candidate> Candidates = new List<Candidate>();
            internal JsonArray Failures = new JsonArray();
            internal Dictionary<string, Member[]> ByName = new Dictionary<string, Member[]>(StringComparer.OrdinalIgnoreCase);

            /// <summary>Resolves block names to candidates and unions their closures.</summary>
            internal Selection Select(IEnumerable<string> names)
            {
                var selection = new Selection();
                var members = new Dictionary<string, Member>(StringComparer.Ordinal);
                var missing = new HashSet<(string, string)>();
                var impure = new HashSet<string>(StringComparer.Ordinal);
                foreach (string raw in names)
                {
                    string name = raw.Trim().Trim('"');
                    if (!ByName.TryGetValue(name, out var found)) { selection.Refused.Add((raw, NotExported)); continue; }
                    if (found.Length != 1) { selection.Refused.Add((raw, "Ambiguous name across supplied exports")); continue; }
                    var block = found[0];
                    if (block.Kind is not ("FB" or "FC")) { selection.Refused.Add((raw, "Only FB and FC blocks can be selected")); continue; }
                    if (block.KnowHowProtected) { selection.Refused.Add((raw, "Know-how-protected blocks are not candidates")); continue; }
                    var candidate = Candidates.First(c => ReferenceEquals(c.Block, block));
                    if (selection.Blocks.Contains(block)) continue;
                    selection.Blocks.Add(block);
                    foreach (var member in candidate.Blocks.Concat(candidate.Types)) members[member.Id] = member;
                    foreach (var member in candidate.Blocks.Where(m => !m.Clean).Concat(candidate.Types.Where(m => m.AdditionalDeclarationLine != 0)))
                        if (impure.Add(member.Id)) selection.Impure.Add(member);
                    foreach (var item in candidate.Missing)
                        if (missing.Add((item.From, item.Name))) selection.Missing.Add(item);
                }
                selection.Members = members.Values.OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
                return selection;
            }

            internal JsonObject ToJson() => new JsonObject
            {
                ["fileCount"] = FileCount,
                ["indexedBlocks"] = Members.Count,
                ["candidates"] = new JsonArray(Candidates.Select(c => (JsonNode)CandidateJson(c)).ToArray()),
                ["knowHowProtected"] = Strings(Members.Where(m => m.KnowHowProtected).Select(m => m.Name)),
                ["failures"] = Failures.DeepClone(),
                ["scope"] = "Reads SimaticML .xml, SCL .scl/.udt and SIMATIC SD .s7dcl exports. Couplings are absolute addresses, accesses to " +
                    "global or instance data blocks (including calls through a global instance DB) and whole global PLC tags or constants. The " +
                    "closure follows explicit block calls, multi-instance types and PLC data types of the interface; system instructions and " +
                    "unquoted system types are not members. A candidate is pure only when it, every closure block and the complete closure are " +
                    "free of couplings and missing members. Know-how-protected blocks are never candidates."
            };
        }

        internal static JsonObject Analyze(string directory) => Read(directory).ToJson();

        internal static Scan Read(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory) || !System.IO.Directory.Exists(directory))
                throw new AdapterPreconditionException("Supply an existing absolute export directory.", "directoryPath");
            directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string prefix = directory + Path.DirectorySeparatorChar;
            var files = Files(directory);
            var scan = new Scan { Directory = directory, FileCount = files.Count };
            var parsed = new List<(Member Member, BlockDocument Doc, XDocument? Xml)>();
            var couplings = new Dictionary<Member, List<Coupling>>();
            long bytes = 0;
            foreach (string path in files)
            {
                string id = path.Substring(prefix.Length).Replace('\\', '/');
                try
                {
                    long length = new FileInfo(path).Length;
                    bytes += length;
                    if (bytes > MaxTotalBytes) throw new AdapterPreconditionException("Export set exceeds 64 MiB.", "directoryPath");
                    if (length > MaxFileBytes) throw new InvalidDataException("Export exceeds 16 MiB.");
                    // One read per file: the same bytes are parsed, hashed and packaged.
                    byte[] content = File.ReadAllBytes(path);
                    if (content.LongLength > MaxFileBytes) throw new InvalidDataException("Export exceeds 16 MiB.");
                    string text = Decode(content);
                    string resourcePath = System.IO.Path.ChangeExtension(path, ".s7res");
                    byte[]? resources = !resourcePath.Equals(path, StringComparison.OrdinalIgnoreCase) && File.Exists(resourcePath)
                        ? File.ReadAllBytes(resourcePath) : null;
                    var doc = ParseText(text, path, resources == null ? null : Decode(resources));
                    if (doc.BlockName.Length == 0 || !Kinds.Contains(doc.BlockType, StringComparer.Ordinal)) continue;
                    string body = text.TrimStart('\uFEFF');
                    var xml = LooksLikeXml(body) ? SafeXml.ParseDocument(body) : null;
                    var member = new Member { Id = id, Name = doc.BlockName, Kind = doc.BlockType, Path = path,
                        KnowHowProtected = KnowHow(doc, xml == null ? text : null), AdditionalDeclarationLine = doc.AdditionalDeclarationLine,
                        Bytes = content, Resources = path.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase) ? resources : null };
                    if (member.Kind is "FB" or "FC" or "OB" && !member.KnowHowProtected)
                        couplings[member] = PlcBlockCouplingAnalyzer.Analyze(doc, xml, member.NotRead);
                    if (member.KnowHowProtected) member.NotRead.Add("Know-how protected; the code cannot be read.");
                    foreach (var item in doc.Members)
                        foreach (Match match in QuotedName.Matches(item.Datatype ?? ""))
                        {
                            string type = match.Groups[1].Value.Replace("\"\"", "\"");
                            if (!type.Equals(member.Name, StringComparison.OrdinalIgnoreCase) && !member.Types.Contains(type, StringComparer.OrdinalIgnoreCase))
                                member.Types.Add(type);
                        }
                    parsed.Add((member, doc, xml));
                }
                catch (AdapterPreconditionException) { throw; }
                catch (Exception ex)
                {
                    scan.Failures.Add(new JsonObject { ["file"] = id, ["error"] = ex.Message });
                }
            }
            var blockTypes = BlockTypes(parsed.Select(p => (p.Member.Name, p.Member.Kind, InstanceOf(p.Doc))));
            foreach (var (member, doc, _) in parsed)
            {
                if (member.Kind == "GlobalDB" && blockTypes.TryGetValue(member.Name, out var type) && type == "InstanceDB") member.Kind = "InstanceDB";
                member.Entry = new PlcOfflineReferences.Entry { Id = member.Id, Name = member.Name, FilePath = member.Path, InstanceOf = InstanceOf(doc),
                    Kind = (member.Kind == "PlcStruct" ? "SW.Types." : "SW.Blocks.") + member.Kind };
                scan.Members.Add(member);
            }
            scan.ByName = scan.Members.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
            foreach (var (member, doc, xml) in parsed)
            {
                if (couplings.TryGetValue(member, out var found))
                    foreach (var coupling in found)
                        if (CouplingKindOf(coupling, member.Name, blockTypes) is string kind) member.Couplings.Add((coupling, kind));
                if (xml != null) AddGlobalInstanceCalls(member, xml);
                AddCalls(member, doc, blockTypes, scan.ByName);
            }
            var byId = scan.Members.ToDictionary(m => m.Id, StringComparer.Ordinal);
            var names = scan.Members.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(m => m.Entry).ToArray(), StringComparer.OrdinalIgnoreCase);
            var edges = PlcOfflineReferences.CallEdges(scan.Members.Select(m => m.Entry).ToList(), names, (caller, target, _, _, reason) =>
                AddMissing(byId[caller.Id], target ?? "", "block", reason));
            foreach (var member in scan.Members)
                foreach (string type in member.Types)
                {
                    if (!scan.ByName.TryGetValue(type, out var found)) AddMissing(member, type, "type", NotExported);
                    else if (found.Length != 1) AddMissing(member, type, "type", "Ambiguous name across supplied exports");
                    else if (found[0].Kind is "PlcStruct" or "FB") edges.Add((member.Id, found[0].Id, 0, null));
                }
            var adjacency = PlcOfflineReferences.Adjacency(edges);
            foreach (var member in scan.Members.Where(m => m.Kind is "FB" or "FC" && !m.KnowHowProtected))
            {
                var reached = PlcOfflineReferences.Reachable(adjacency, new[] { member.Id });
                var closure = scan.Members.Where(m => reached.Contains(m.Id)).ToList();
                var candidate = new Candidate { Block = member };
                candidate.Blocks.Add(member);
                candidate.Blocks.AddRange(closure.Where(m => m != member && m.Kind is "FB" or "FC"));
                candidate.Types.AddRange(closure.Where(m => m.Kind == "PlcStruct"));
                candidate.ImpureMembers.AddRange(candidate.Blocks.Where(m => m != member && !m.Clean)
                    .Concat(candidate.Types.Where(m => m.AdditionalDeclarationLine != 0)));
                candidate.Missing.AddRange(new[] { member }.Concat(closure.Where(m => m != member)).SelectMany(m => m.Missing));
                scan.Candidates.Add(candidate);
            }
            return scan;
        }

        // Recursive export enumeration with the reference-query limits: no reparse points, at most 2000 documents and 4000 folders.
        private static List<string> Files(string directory)
        {
            var files = new List<string>();
            var pending = new Stack<string>();
            pending.Push(directory);
            int folders = 0;
            while (pending.Count > 0)
            {
                string folder = pending.Pop();
                if (++folders > MaxFolders) throw new AdapterPreconditionException("Directory traversal limit exceeded.", "directoryPath");
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new AdapterPreconditionException("Reparse directories refused.", "directoryPath");
                foreach (string file in System.IO.Directory.EnumerateFiles(folder))
                {
                    if (!Extensions.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        throw new AdapterPreconditionException("Reparse files refused.", "directoryPath");
                    files.Add(file);
                    if (files.Count > MaxDocuments) throw new AdapterPreconditionException("Maximum 2000 export documents.", "directoryPath");
                }
                foreach (string sub in System.IO.Directory.EnumerateDirectories(folder)) pending.Push(sub);
            }
            files.Sort(StringComparer.Ordinal);
            return files;
        }

        // Same decoding as File.ReadAllText(path, Encoding.UTF8): a byte order mark selects the encoding and is removed.
        private static string Decode(byte[] bytes)
        {
            using var reader = new StreamReader(new MemoryStream(bytes, false), System.Text.Encoding.UTF8, true);
            return reader.ReadToEnd();
        }

        private static string InstanceOf(BlockDocument doc)
        {
            string type = doc.InstanceOf.Length != 0 ? doc.InstanceOf
                : doc.Attributes.TryGetValue("InstanceOfName", out var name) ? name : "";
            return type.Trim().Trim('"');
        }

        // UNVERIFIED: neither marker has been checked against a real export of a know-how-protected block. IsKnowHowProtected follows the
        // Openness PlcBlock attribute name, KNOW_HOW_PROTECT the STEP 7 source keyword.
        internal static bool KnowHow(BlockDocument doc, string? text) =>
            doc.Attributes.TryGetValue("IsKnowHowProtected", out var value) && value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text != null && KnowHowProtect.IsMatch(text);

        // The library kind of a coupling, or null when it does not make the block impure. Unlike guide-global-data-access, a whole global
        // PLC tag or constant without a member counts (globalTag). The plc-core rules keep their own filter.
        private static string? CouplingKindOf(Coupling coupling, string owner, IReadOnlyDictionary<string, string> blockTypes)
        {
            if (coupling.Kind == CouplingKind.AbsoluteAddress) return "absoluteAddress";
            if (coupling.Root.Equals(owner, StringComparison.OrdinalIgnoreCase)) return null;
            if (blockTypes.TryGetValue(coupling.Root, out var type))
                return type switch { "GlobalDB" => "globalDb", "InstanceDB" => "instanceDb", _ => null };
            return coupling.SingleComponent ? "globalTag" : "globalData";
        }

        // SimaticML FB calls through a global instance DB: CallInfo BlockType="FB" with <Instance Scope="GlobalVariable">, read as in
        // PlcOfflineReferences.ReadNetwork. A named CallInfo has no selector, so the Instance child is read directly.
        private static void AddGlobalInstanceCalls(Member member, XDocument xml)
        {
            if (member.Kind is not ("FB" or "FC" or "OB") || xml.Root == null || SimaticBlock(xml.Root) is not XElement block) return;
            int network = 0;
            foreach (var unit in block.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit"))
            {
                network++;
                foreach (var call in unit.Descendants().Where(e => e.Name.LocalName == "CallInfo"))
                {
                    var instance = Child(call, "Instance");
                    if ((string?)call.Attribute("BlockType") != "FB" || (string?)instance?.Attribute("Scope") != "GlobalVariable") continue;
                    string db = ComponentPath(instance);
                    if (db.Length == 0 || db.Equals(member.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    member.GlobalInstances.Add(db);
                    if (member.Couplings.Any(c => c.Coupling.Network == network && c.Coupling.Root.Equals(db, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    member.Couplings.Add((new Coupling { Kind = CouplingKind.GlobalData, Operand = "\"" + db + "\"", Root = db, Network = network,
                        Access = "unknown" }, "instanceDb"));
                }
            }
        }

        // BlockCalls labels: "FB:Name"/"FC:Name" (SimaticML CallInfo), "Block:Name" (quoted call), "Instance:member[.sub]" (#member( call).
        private static void AddCalls(Member member, BlockDocument doc, IReadOnlyDictionary<string, string> blockTypes,
            Dictionary<string, Member[]> byName)
        {
            if (member.Kind is not ("FB" or "FC" or "OB")) return;
            foreach (string call in doc.BlockCalls.Distinct(StringComparer.Ordinal))
            {
                int colon = call.IndexOf(':');
                if (colon <= 0) continue;
                string label = call.Substring(0, colon), target = call.Substring(colon + 1).Trim().Trim('"');
                if (target.Length == 0) continue;
                if (label is "FB" or "FC") member.Entry.Calls.Add((target, 0, null, false, null));
                else if (label == "Block")
                {
                    // The rendered SCL of a SimaticML global instance call: the typed CallInfo label already carries the FB.
                    if (member.GlobalInstances.Contains(target)) continue;
                    // A quoted call of a data block runs the FB of a global instance DB: an edge to that FB and an instance-DB coupling.
                    if (blockTypes.TryGetValue(target, out var kind) && kind is "GlobalDB" or "InstanceDB")
                    {
                        member.Entry.Calls.Add(("", 0, target, true, null));
                        if (!target.Equals(member.Name, StringComparison.OrdinalIgnoreCase))
                            member.Couplings.Add((new Coupling { Kind = CouplingKind.GlobalData, Operand = "\"" + target + "\"", Root = target,
                                Access = "unknown" }, RootKind(target, blockTypes)));
                        continue;
                    }
                    member.Entry.Calls.Add((target, 0, null, false, null));
                    // A text call of an unexported name is an FC or a global instance DB; a member access on the same root ("X".done)
                    // proves a data block, so the call and those accesses become instance-DB couplings. It stays a missing member too.
                    if (byName.ContainsKey(target) || !member.Couplings.Any(c => !c.Coupling.SingleComponent
                            && c.Coupling.Root.Equals(target, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    member.Couplings = member.Couplings.Select(c => c.Coupling.Root.Equals(target, StringComparison.OrdinalIgnoreCase)
                        ? (c.Coupling, "instanceDb") : c).ToList();
                    member.Couplings.Add((new Coupling { Kind = CouplingKind.GlobalData, Operand = "\"" + target + "\"", Root = target,
                        Access = "unknown" }, "instanceDb"));
                }
                else if (label == "Instance")
                {
                    // Only a quoted multi-instance type is a user FB; unquoted types (TON_TIME, IEC_TIMER ...) are system instructions.
                    var declared = doc.Members.FirstOrDefault(m => Unquote(m.Path).Equals(target, StringComparison.OrdinalIgnoreCase))
                        ?? doc.Members.FirstOrDefault(m => Unquote(m.Path).Equals(target.Split('.')[0], StringComparison.OrdinalIgnoreCase));
                    string type = (declared?.Datatype ?? "").Trim();
                    if (type.Length > 2 && type[0] == '"' && type[type.Length - 1] == '"')
                        member.Entry.Calls.Add((Unquote(type), 0, target, false, null));
                }
            }
        }

        private static void AddMissing(Member member, string name, string kind, string reason)
        {
            if (reason.StartsWith(NotExported, StringComparison.Ordinal)) reason = NotExported;
            if (member.Missing.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return;
            member.Missing.Add(new Missing { Name = name, Kind = kind, From = member.Name, Reason = reason });
        }

        private static JsonObject CandidateJson(Candidate candidate)
        {
            var block = candidate.Block;
            return new JsonObject
            {
                ["name"] = block.Name, ["kind"] = block.Kind, ["file"] = block.Id, ["pure"] = candidate.Pure, ["reasons"] = Strings(candidate.Reasons),
                ["couplings"] = Couplings(block),
                ["closure"] = new JsonObject {
                    ["blocks"] = Strings(candidate.Blocks.Select(m => m.Name)), ["types"] = Strings(candidate.Types.Select(m => m.Name)) },
                ["missing"] = new JsonArray(candidate.Missing.Select(m => (JsonNode)new JsonObject {
                    ["name"] = m.Name, ["kind"] = m.Kind, ["from"] = m.From, ["reason"] = m.Reason }).ToArray()),
                ["nearCandidate"] = candidate.NearCandidate,
                ["impureMembers"] = new JsonArray(candidate.ImpureMembers.Select(m => (JsonNode)new JsonObject {
                    ["name"] = m.Name, ["kind"] = m.Kind, ["file"] = m.Id, ["couplings"] = Couplings(m), ["notRead"] = Strings(m.NotRead) }).ToArray()),
                ["notRead"] = Strings(block.NotRead)
            };
        }

        private static JsonArray Couplings(Member member)
        {
            return new JsonArray(member.Couplings.Select(found =>
            {
                var c = found.Coupling;
                var row = new JsonObject { ["kind"] = found.Kind, ["operand"] = c.Operand };
                if (c.Root.Length != 0) row["root"] = c.Root;
                if (c.Network.HasValue) row["network"] = c.Network.Value;
                if (c.Line.HasValue) row["line"] = c.Line.Value;
                row["access"] = c.Access;
                return (JsonNode)row;
            }).ToArray());
        }

        private static JsonArray Strings(IEnumerable<string> values) => new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
    }
}
