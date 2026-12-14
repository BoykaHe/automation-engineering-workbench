using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;
using static TiaMcp.Logic.ModelContextProtocol.PlcBlockCouplingAnalyzer;
using TiaMcp.Logic.Siemens;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>Opt-in offline hints after Siemens programming and WinCC Unified guidelines; never part of qualityPassed.</summary>
    internal sealed class EngineeringGuidelineAudit
    {
        private const string SiosEntryId = "81318674", UnifiedSiosEntryId = "109827603", LibrarySiosEntryId = "109747503";
        private const string PlcCore = "plc-core", WinccUnified = "wincc-unified", LibraryUnit = "library-unit";
        private const int MaxFindings = 2000, MaxNotRun = 500, MaxScriptFiles = 1000, MaxScriptBytes = 1024 * 1024;
        private const string OptimizedAccess = "guide-optimized-access", StructuredByValue = "guide-structured-by-value",
            TempReadBeforeWrite = "guide-temp-read-before-write", AbsoluteAddress = "guide-absolute-address",
            GlobalDataAccess = "guide-global-data-access", AsyncHandshake = "guide-async-handshake", LibraryClosure = "guide-library-closure";
        private static readonly string[] AcceptedProfiles = { PlcCore, WinccUnified, LibraryUnit };
        private static readonly string[] ReservedProfiles = { "safety-f", "s7-migration", "cybersecurity-diag" };
        private static readonly (string Id, string Profile, string Domain, string SiosEntryId, string[] GuidelineRules)[] Rules =
        {
            (OptimizedAccess, PlcCore, "DA", SiosEntryId, new[] { "DA003", "PE003" }),
            (StructuredByValue, PlcCore, "PE", SiosEntryId, new[] { "PE003", "DA007" }),
            (TempReadBeforeWrite, PlcCore, "SE", SiosEntryId, new[] { "SE002" }),
            (AbsoluteAddress, PlcCore, "RU", SiosEntryId, new[] { "RU006" }),
            (GlobalDataAccess, PlcCore, "RU", SiosEntryId, new[] { "RU004", "DA005" }),
            (AsyncHandshake, PlcCore, "DA", SiosEntryId, new[] { "DA010", "DA011", "DA012", "DA013", "DA014" }),
            (UnifiedScriptGuideline.LegacyApi, WinccUnified, "ES", UnifiedSiosEntryId, Array.Empty<string>()),
            (UnifiedScriptGuideline.TagInLoop, WinccUnified, "PE", UnifiedSiosEntryId, Array.Empty<string>()),
            (UnifiedScriptGuideline.Blocking, WinccUnified, "PE", UnifiedSiosEntryId, Array.Empty<string>()),
            (LibraryClosure, LibraryUnit, "RU", LibrarySiosEntryId, Array.Empty<string>()),
        };
        private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex StringType = new Regex(@"^W?String\s*(?:\[\s*(?<length>[^\]]*?)\s*\])?$", IgnoreCase);
        private static readonly Regex ArrayType = new Regex(@"^Array\s*\[(?<bounds>[^\]]*)\]\s*of\s+(?<element>.+)$", IgnoreCase);
        private static readonly Regex Bound = new Regex(@"^\s*(?<low>[+-]?\d+)\s*\.\.\s*(?<high>[+-]?\d+)\s*$", IgnoreCase);

        private sealed class Entry
        {
            internal string File = "";
            internal BlockDocument Block = new BlockDocument();
            internal List<Coupling> Couplings = new List<Coupling>();
            internal List<string> NotRead = new List<string>();
        }

        private readonly IReadOnlyList<string> profiles;
        private readonly string directory;
        private readonly bool plcCore, unified, library;
        private readonly List<(string Name, string Type, string InstanceOf)> declared = new List<(string, string, string)>();
        private readonly List<Entry> entries = new List<Entry>();
        private readonly List<JsonObject> notRun = new List<JsonObject>();
        private int totalFindings;

        private EngineeringGuidelineAudit(IReadOnlyList<string> profiles, string directory)
        {
            this.profiles = profiles;
            this.directory = directory;
            plcCore = profiles.Contains(PlcCore, StringComparer.Ordinal);
            unified = profiles.Contains(WinccUnified, StringComparer.Ordinal);
            library = profiles.Contains(LibraryUnit, StringComparer.Ordinal);
        }

        /// <summary>Parses guidelineProfile; empty selects nothing. Tokens are checked in input order and the first bad one decides.</summary>
        internal static IReadOnlyList<string> Parse(string value)
        {
            if (string.IsNullOrEmpty(value)) return Array.Empty<string>();
            const string Unknown = "Set guidelineProfile to plc-core, wincc-unified or library-unit, combine them with commas (for example "
                + "plc-core,library-unit), or leave it empty.";
            if (value.Length > 200) throw new AdapterPreconditionException(Unknown, "guidelineProfile");
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (string part in value.Split(','))
            {
                string token = part.Trim(' ', '\t', '\r', '\n', '\v', '\f');
                if (ReservedProfiles.Contains(token, StringComparer.Ordinal))
                    throw new AdapterPreconditionException("Guideline profile " + token + " is reserved for a later release. Use plc-core, "
                        + "wincc-unified or library-unit, or combine them with commas.",
                        "guidelineProfile");
                if (!AcceptedProfiles.Contains(token, StringComparer.Ordinal)) throw new AdapterPreconditionException(Unknown, "guidelineProfile");
                selected.Add(token);
            }
            return AcceptedProfiles.Where(selected.Contains).ToArray();
        }

        internal static EngineeringGuidelineAudit? Create(string value, string directory = "")
        {
            var parsed = Parse(value);
            return parsed.Count == 0 ? null : new EngineeringGuidelineAudit(parsed, directory);
        }

        internal void Inspect(string file, BlockDocument doc, XDocument? xml)
        {
            if (!plcCore) return;
            if (doc.BlockName.Length == 0) return;
            try
            {
                declared.Add((doc.BlockName, doc.BlockType, doc.InstanceOf));
                if (doc.BlockType is not ("FB" or "FC" or "OB" or "GlobalDB")) return;
                var entry = new Entry { File = file, Block = doc };
                if (doc.BlockType != "GlobalDB") entry.Couplings = Analyze(doc, xml, entry.NotRead);
                entries.Add(entry);
            }
            catch (Exception ex)
            {
                // A hint failure must not mark the audit incomplete; it is reported in data.guideline.notRun instead.
                NotRun("*", file, doc.BlockName, "Guideline analysis failed: " + ex.Message);
            }
        }

        internal JsonObject Result()
        {
            var findings = new List<JsonObject>();
            totalFindings = 0;
            var selected = Rules.Where(r => profiles.Contains(r.Profile, StringComparer.Ordinal)).ToArray();
            var checkedBlocks = selected.ToDictionary(r => r.Id, _ => 0, StringComparer.Ordinal);
            if (plcCore) CheckBlocks(findings, checkedBlocks);
            JsonObject? scripts = unified ? CheckScripts(findings, checkedBlocks) : null;
            JsonObject? libraryUnit = library ? CheckLibrary(findings, checkedBlocks) : null;
            var result = new JsonObject { ["profiles"] = new JsonArray(profiles.Select(p => (JsonNode)p).ToArray()) };
            if (plcCore)
                result["source"] = new JsonObject { ["siosEntryId"] = SiosEntryId, ["documents"] = new JsonArray(
                    "Programming Guideline for S7-1200/1500", "Programming Style Guide for S7-1200/1500") };
            if (scripts != null) result["scripts"] = scripts;
            if (libraryUnit != null) result["library"] = libraryUnit;
            result["findings"] = new JsonArray(findings.Select(f => (JsonNode)f).ToArray());
            result["totalFindings"] = totalFindings;
            result["truncated"] = totalFindings > MaxFindings || notRun.Count > MaxNotRun || (int?)scripts?["filesFound"] > MaxScriptFiles;
            result["rules"] = new JsonArray(selected.Select(r => (JsonNode)new JsonObject {
                ["id"] = r.Id, ["domain"] = r.Domain, ["siosEntryId"] = r.SiosEntryId,
                ["guidelineRules"] = new JsonArray(r.GuidelineRules.Select(g => (JsonNode)g).ToArray()), ["blocksChecked"] = checkedBlocks[r.Id] })
                .ToArray());
            result["notRun"] = new JsonArray(notRun.Take(MaxNotRun).Select(n => (JsonNode)n).ToArray());
            var scope = new List<string>();
            if (plcCore)
                scope.Add("Offline hints after the Siemens programming guideline and style guide for S7-1200/1500 (SIOS " + SiosEntryId + "). Not " +
                    "counted in findings or qualityPassed and not a certification. The CPU family is not part of block exports; optimized-access " +
                    "hints assume an S7-1200/1500 target.");
            if (unified)
                scope.Add("Unified script hints read .js and .hmi.js files in this directory after the WinCC Unified engineering guideline (SIOS " +
                    UnifiedSiosEntryId + ") and the HMI style guide (SIOS " + SiosEntryId + "). They are syntactic, never run a script and do not " +
                    "read scripts stored in screen or YAML files.");
            if (library)
                scope.Add("Library-unit hints read .xml, .scl, .udt and .s7dcl exports in this directory after the guideline on library handling " +
                    "(SIOS " + LibrarySiosEntryId + "): an FB or FC whose call or PLC data type closure needs a block or type that is not exported " +
                    "here is reported. System instructions are not members; Software Unit rules are not checked.");
            result["scope"] = string.Join(" ", scope);
            return result;
        }

        // Counts every finding; at most MaxFindings rows are kept across PLC and script findings.
        private bool KeepNextFinding(List<JsonObject> findings)
        {
            totalFindings++;
            return findings.Count < MaxFindings;
        }

        private void CheckBlocks(List<JsonObject> findings, Dictionary<string, int> checkedBlocks)
        {
            var blockTypes = BlockTypes(declared);
            foreach (var entry in entries)
            {
                try
                {
                    // A block's findings and counts are kept only when all its rules complete.
                    var blockFindings = new List<JsonObject>();
                    var evaluatedRules = new List<string>();
                    foreach (var rule in Rules.Where(r => r.Profile == PlcCore))
                    {
                        bool evaluated = rule.Id switch {
                            OptimizedAccess => CheckOptimizedAccess(entry, blockTypes, blockFindings),
                            StructuredByValue => CheckStructuredByValue(entry, blockTypes, blockFindings),
                            TempReadBeforeWrite => CheckTempReadBeforeWrite(entry, blockFindings),
                            AbsoluteAddress => CheckAbsoluteAddress(entry, blockFindings),
                            GlobalDataAccess => CheckGlobalDataAccess(entry, blockTypes, blockFindings),
                            _ => CheckAsyncHandshake(entry, blockFindings)
                        };
                        if (evaluated) evaluatedRules.Add(rule.Id);
                    }
                    foreach (var row in blockFindings)
                        if (KeepNextFinding(findings)) findings.Add(row);
                    foreach (string id in evaluatedRules) checkedBlocks[id]++;
                }
                catch (Exception ex)
                {
                    // Same as in Inspect: a hint failure is reported here and never reaches the audit failures.
                    NotRun("*", entry.File, entry.Block.BlockName, "Guideline analysis failed: " + ex.Message);
                }
            }
        }

        // Unified script files are enumerated here, apart from the audit's own file list, so its counts and caps stay unchanged.
        private JsonObject CheckScripts(List<JsonObject> findings, Dictionary<string, int> checkedBlocks)
        {
            var files = EnumerateDocuments(directory, true, new[] { ".js" });
            int read = 0, parsed = 0;
            foreach (string file in files.Take(MaxScriptFiles))
            {
                string name = Path.GetFileName(file);
                string blockName = name.EndsWith(".hmi.js", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 7)
                    : name.Substring(0, name.Length - 3);
                try
                {
                    if (new FileInfo(file).Length > MaxScriptBytes)
                    {
                        NotRun("*", file, blockName, "Script file is larger than 1 MiB and was not read.");
                        continue;
                    }
                    var hits = UnifiedScriptGuideline.Analyze(File.ReadAllText(file, new UTF8Encoding(false)), out string? notParsed);
                    if (notParsed != null)
                        foreach (string rule in new[] { UnifiedScriptGuideline.TagInLoop, UnifiedScriptGuideline.Blocking })
                            NotRun(rule, file, blockName, notParsed);
                    // Rows past the cap are only counted, never built.
                    foreach (var h in hits)
                        if (KeepNextFinding(findings)) findings.Add(Finding(file, blockName, h.Rule, h.Severity, h.Message, null, h.Line, h.Symbol));
                    read++;
                    if (notParsed == null) parsed++;
                }
                catch (Exception ex)
                {
                    // Same as in Inspect: a script that cannot be read or analysed is reported here and never reaches the audit failures.
                    NotRun("*", file, blockName, "Guideline analysis failed: " + ex.Message);
                }
            }
            checkedBlocks[UnifiedScriptGuideline.LegacyApi] = read;
            checkedBlocks[UnifiedScriptGuideline.TagInLoop] = parsed;
            checkedBlocks[UnifiedScriptGuideline.Blocking] = parsed;
            return new JsonObject {
                ["sources"] = new JsonArray(
                    new JsonObject { ["siosEntryId"] = UnifiedSiosEntryId, ["document"] = "WinCC Unified Engineering Guideline" },
                    new JsonObject { ["siosEntryId"] = SiosEntryId, ["document"] = "HMI Styleguide" }),
                ["filesFound"] = files.Count, ["filesRead"] = read, ["parsed"] = parsed
            };
        }

        // The extractor enumerates the directory itself, apart from the audit's own file list, so its counts and caps stay unchanged.
        private JsonObject CheckLibrary(List<JsonObject> findings, Dictionary<string, int> checkedBlocks)
        {
            var summary = new JsonObject { ["siosEntryId"] = LibrarySiosEntryId, ["document"] = "Guideline on Library Handling in TIA Portal" };
            ReusableBlockExtractor.Scan scan;
            try { scan = ReusableBlockExtractor.Read(directory); }
            catch (Exception ex)
            {
                // A directory over the extractor limits is reported here and never reaches the audit failures.
                NotRun(LibraryClosure, directory, "", "Library closure not checked: " + ex.Message);
                checkedBlocks[LibraryClosure] = 0;
                summary["blocksRead"] = 0;
                return summary;
            }
            foreach (var failure in scan.Failures.OfType<JsonObject>())
                NotRun(LibraryClosure, Path.Combine(scan.Directory, (string)failure["file"]!), "", "Export not read: " + (string?)failure["error"]);
            foreach (var candidate in scan.Candidates)
            {
                var block = candidate.Block;
                foreach (var missing in candidate.Missing)
                {
                    if (!KeepNextFinding(findings)) continue;
                    string what = missing.Kind == "type" ? "the PLC data type, FB type or global constant" : "the block";
                    string via = missing.From.Equals(block.Name, StringComparison.OrdinalIgnoreCase) ? "" : " (through " + missing.From + ")";
                    string reason = missing.Reason == ReusableBlockExtractor.NotExported ? "which is not exported in this directory"
                        : "which cannot be resolved: " + missing.Reason;
                    findings.Add(Finding(block.Path, block.Name, LibraryClosure, "warning", block.Kind + " " + block.Name + " needs " + what + " \""
                        + missing.Name + "\"" + via + ", " + reason + ". Export it with the block or keep the block out of the library.", null, null,
                        missing.Name));
                }
            }
            checkedBlocks[LibraryClosure] = scan.Candidates.Count;
            summary["blocksRead"] = scan.Members.Count;
            return summary;
        }

        private static bool CheckOptimizedAccess(Entry entry, IReadOnlyDictionary<string, string> blockTypes, List<JsonObject> findings)
        {
            var block = entry.Block;
            if (block.BlockType == "GlobalDB" && blockTypes.TryGetValue(block.BlockName, out var type) && type == "InstanceDB") return false;
            if (Optimized(block)) return true;
            findings.Add(Finding(entry, OptimizedAccess, block.BlockType == "GlobalDB" ? "info" : "warning", TypeLabel(block) + " " + block.BlockName
                + " does not use optimized block access. On an S7-1200/1500 target use optimized access unless a partner needs absolute offsets; "
                + "copies between optimized and standard blocks cost cycle time."));
            return true;
        }

        private static bool CheckStructuredByValue(Entry entry, IReadOnlyDictionary<string, string> blockTypes, List<JsonObject> findings)
        {
            var block = entry.Block;
            if (block.BlockType != "FB") return false;
            foreach (var member in TopLevel(block).Where(m => m.Section is "Input" or "Output"))
            {
                string type = member.Datatype.Trim();
                if (!CopiedByValue(type, blockTypes)) continue;
                findings.Add(Finding(entry, StructuredByValue, "info", member.Section + " parameter " + member.Path + " of FB " + block.BlockName
                    + " has the structured type " + type + " and is copied on every call. Declare it as InOut to pass it by reference.",
                    symbol: member.Path));
            }
            return true;
        }

        private static bool CopiedByValue(string type, IReadOnlyDictionary<string, string> blockTypes)
        {
            if (type.Equals("Struct", StringComparison.OrdinalIgnoreCase)) return true;
            if (Quoted(type)) return !(blockTypes.TryGetValue(Unquote(type), out var kind) && kind == "FB");
            if (StringType.Match(type) is { Success: true } text)
            {
                string length = text.Groups["length"].Value;
                if (!text.Groups["length"].Success) return true;
                return int.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 32;
            }
            var array = ArrayType.Match(type);
            if (!array.Success) return false;
            string bounds = array.Groups["bounds"].Value.Trim();
            if (bounds == "*" || bounds.Split(',').Any(b => b.Trim() == "*")) return false;
            string element = array.Groups["element"].Value.Trim();
            bool elementary = !Quoted(element) && !element.Equals("Struct", StringComparison.OrdinalIgnoreCase) && !StringType.IsMatch(element)
                && !ArrayType.IsMatch(element);
            if (!elementary) return true;
            long count = 1;
            foreach (string dimension in bounds.Split(','))
            {
                var bound = Bound.Match(dimension);
                if (!bound.Success || !long.TryParse(bound.Groups["low"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long low)
                        || !long.TryParse(bound.Groups["high"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long high))
                    return true;
                count *= Math.Max(0, high - low + 1);
                if (count > 16) return true;
            }
            return false;
        }

        private bool CheckTempReadBeforeWrite(Entry entry, List<JsonObject> findings)
        {
            var block = entry.Block;
            if (block.BlockType is not ("FB" or "FC")) return false;
            var temps = TopLevel(block).Where(m => m.Section == "Temp").ToList();
            bool simaticMl = block.Format == "SimaticML";
            bool pure = block.Networks.All(n => simaticMl ? n.StructuredText : n.Language.Equals("SCL", StringComparison.OrdinalIgnoreCase));
            if (!pure)
            {
                if (temps.Count != 0)
                    NotRun(TempReadBeforeWrite, entry.File, block.BlockName,
                        "Only pure SCL blocks are checked; this block has LAD/FBD/STL/GRAPH networks.");
                return false;
            }
            var pending = new Dictionary<string, InterfaceMember>(StringComparer.OrdinalIgnoreCase);
            foreach (var temp in temps) pending[Unquote(temp.Path)] = temp;
            bool optimized = Optimized(block);
            foreach (var network in block.Networks)
            {
                if (pending.Count == 0) break;
                var tokens = PlcSemanticHazardAnalyzer.Tokens(network, out _, new HashSet<string>());
                int depth = 0;
                for (int i = 0; i < tokens.Count && pending.Count != 0; i++)
                {
                    var token = tokens[i];
                    int before = depth;
                    depth = Depth(token, depth);
                    if (!token.Name || token.Text[0] != '#') continue;
                    string root = LocalRoot(token.Text.Substring(1));
                    if (!pending.TryGetValue(root, out var member)) continue;
                    int next = SkipSelectors(tokens, i + 1);
                    bool write = next < tokens.Count && tokens[next].Text == ":=" && before == 0
                        || i >= 2 && tokens[i - 2].Text == "=" && tokens[i - 1].Text == ">";
                    pending.Remove(root);
                    if (write) continue;
                    string severity = !optimized || !Elementary(member.Datatype) ? "warning" : "info";
                    findings.Add(Finding(entry, TempReadBeforeWrite, severity, "#" + member.Path + " is read before it is assigned in this call. "
                        + "Assign every temporary variable before its first use.", simaticMl ? network.Index : null, token.Line, member.Path));
                }
            }
            return true;
        }

        private bool CheckAbsoluteAddress(Entry entry, List<JsonObject> findings)
        {
            var block = entry.Block;
            if (block.BlockType is not ("FB" or "FC" or "OB")) return false;
            ReportNotRead(entry, AbsoluteAddress);
            var seen = new HashSet<(int?, string)>();
            foreach (var coupling in entry.Couplings.Where(c => c.Kind == CouplingKind.AbsoluteAddress))
            {
                if (!seen.Add((coupling.Network, coupling.Operand))) continue;
                findings.Add(Finding(entry, AbsoluteAddress, "warning", TypeLabel(block) + " " + block.BlockName + " uses the absolute address "
                    + coupling.Operand + ". Use a symbolic PLC tag or an interface parameter instead.", Network(entry, coupling), coupling.Line,
                    coupling.Operand));
            }
            return true;
        }

        private bool CheckGlobalDataAccess(Entry entry, IReadOnlyDictionary<string, string> blockTypes, List<JsonObject> findings)
        {
            var block = entry.Block;
            if (block.BlockType is not ("FB" or "FC") || !HasInterface(block)) return false;
            ReportNotRead(entry, GlobalDataAccess);
            var seen = new HashSet<(int?, string)>();
            foreach (var coupling in entry.Couplings.Where(c => c.Kind == CouplingKind.GlobalData))
            {
                string kind = RootKind(coupling.Root, blockTypes);
                if (coupling.SingleComponent && kind == "globalData") continue;
                if (!seen.Add((coupling.Network, coupling.Root.ToUpperInvariant()))) continue;
                string verb = coupling.Access switch { "read" => "reads", "write" => "writes", _ => "accesses" };
                string wording = kind switch { "globalDb" => "global data block", "instanceDb" => "the instance data block of another FB",
                    _ => "global data" };
                findings.Add(Finding(entry, GlobalDataAccess, "info", TypeLabel(block) + " " + block.BlockName + " " + verb + " " + wording + " \""
                    + coupling.Root + "\" directly (" + coupling.Operand + "). Pass the data through the block interface (InOut) to keep the block "
                    + "reusable.", Network(entry, coupling), coupling.Line, coupling.Operand));
            }
            return true;
        }

        private static bool CheckAsyncHandshake(Entry entry, List<JsonObject> findings)
        {
            var block = entry.Block;
            if (block.BlockType != "FB" || !HasInterface(block)) return false;
            var networks = PlcSemanticHazardAnalyzer.SclNetworks(block, block.Format == "SimaticML");
            if (!PlcSemanticHazardAnalyzer.ExtractStateMachines(block, networks, entry.File, new List<JsonObject>()).Any()) return false;
            var members = TopLevel(block).ToList();
            bool Has(string section, string name, string type) => members.Any(m => m.Section == section
                && Unquote(m.Path).Equals(name, StringComparison.OrdinalIgnoreCase) && m.Datatype.Trim().Equals(type, StringComparison.OrdinalIgnoreCase));
            bool execute = Has("Input", "execute", "Bool"), enable = Has("Input", "enable", "Bool");
            var missing = new List<string>();
            foreach (var (name, type) in new[] { ("busy", "Bool"), ("error", "Bool"), ("status", "Word") })
                if (!Has("Output", name, type)) missing.Add(name);
            if (execute || !enable)
            {
                if (!Has("Output", "done", "Bool")) missing.Add("done");
            }
            else if (!Has("Output", "done", "Bool") && !Has("Output", "valid", "Bool")) missing.Add("done or valid");
            if ((execute || enable) && missing.Count == 0) return true;
            var parts = new List<string>();
            if (!execute && !enable) parts.Add("has no execute (edge) or enable (level) input");
            if (missing.Count != 0) parts.Add("lacks the Bool/Word outputs " + string.Join(", ", missing));
            findings.Add(Finding(entry, AsyncHandshake, "info", "FB " + block.BlockName + " runs a CASE state machine over several calls but "
                + string.Join(" and ", parts) + ". Use execute or enable as input and done (or valid), busy, error and status as outputs; status "
                + "reports 16#0000 when done, 16#7000 idle, 16#7001 first call after a start, 16#7002 busy, and 16#8xxx with error = TRUE."));
            return true;
        }

        private void ReportNotRead(Entry entry, string rule)
        {
            foreach (string reason in entry.NotRead) NotRun(rule, entry.File, entry.Block.BlockName, reason);
        }

        private void NotRun(string rule, string file, string blockName, string reason) =>
            notRun.Add(new JsonObject { ["rule"] = rule, ["file"] = file, ["blockName"] = blockName, ["reason"] = reason });

        // Text findings carry the source line only; SimaticML findings also carry the network.
        private static int? Network(Entry entry, Coupling coupling) => entry.Block.Format == "SimaticML" ? coupling.Network : null;

        private static JsonObject Finding(Entry entry, string rule, string severity, string message, int? network = null, int? line = null,
            string? symbol = null) => Finding(entry.File, entry.Block.BlockName, rule, severity, message, network, line, symbol);

        private static JsonObject Finding(string file, string blockName, string rule, string severity, string message, int? network, int? line,
            string? symbol)
        {
            var row = new JsonObject { ["file"] = file, ["blockName"] = blockName };
            if (network.HasValue) row["network"] = network.Value;
            if (line.HasValue) row["line"] = line.Value;
            row["rule"] = rule;
            var entry = Rules.First(r => r.Id == rule);
            row["domain"] = entry.Domain;
            row["siosEntryId"] = entry.SiosEntryId;
            row["severity"] = severity;
            if (symbol != null) row["symbol"] = symbol;
            row["message"] = message;
            return row;
        }

        private static IEnumerable<InterfaceMember> TopLevel(BlockDocument block) => block.Members.Where(m => m.IsDeclared && !Nested(m.Path));

        private static bool Nested(string path)
        {
            bool quoted = false;
            foreach (char c in path)
            {
                if (c == '"') quoted = !quoted;
                else if (c == '.' && !quoted) return true;
            }
            return false;
        }

        private static bool HasInterface(BlockDocument block) => TopLevel(block).Any(m => m.Section is "Input" or "Output" or "InOut"
            || m.Section == "Return" && !m.Datatype.Trim().Equals("Void", StringComparison.OrdinalIgnoreCase));

        private static bool Optimized(BlockDocument block) =>
            !(block.Attributes.TryGetValue("MemoryLayout", out var layout) && layout == "Standard"
                || block.Attributes.TryGetValue("S7_Optimized", out var text) && text.Equals("FALSE", StringComparison.OrdinalIgnoreCase));

        private static bool Elementary(string type)
        {
            type = type.Trim();
            return !Quoted(type) && !type.Equals("Struct", StringComparison.OrdinalIgnoreCase) && !StringType.IsMatch(type) && !ArrayType.IsMatch(type);
        }

        private static bool Quoted(string type) => type.Length >= 2 && type[0] == '"' && type[type.Length - 1] == '"';

        private static string TypeLabel(BlockDocument block) => block.BlockType == "GlobalDB" ? "DB" : block.BlockType;

        // The local variable a #name token starts with: text before the first member or index separator, quotes removed.
        private static string LocalRoot(string name)
        {
            if (name.Length != 0 && name[0] == '"')
            {
                int end = QuotedEnd(name);
                return end < 0 ? name : Unquote(name.Substring(0, end + 1));
            }
            int dot = name.IndexOfAny(new[] { '.', '[' });
            return dot < 0 ? name : name.Substring(0, dot);
        }
    }
}
