using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Generation;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>
    /// Offline comparison of one user FB/FC with one enabled component-library card. The library is the left side and the user block
    /// the right side of every reused comparison. Reads only the user document and the enabled package store; writes nothing.
    /// </summary>
    internal static class LibraryBlockComparison
    {
        internal const int MaxReferenceLength = 300;
        private const int MaxDocumentBytes = 16 * 1024 * 1024;
        private const int MaxGaps = 256, MaxMachines = 20, MaxListEntries = 50, MaxFindings = 200, MaxOptimizations = 200, MaxNotRun = 50;
        private const int ContextLines = 2;
        private const string SiosEntryId = "81318674";
        private const string DiffBound = "Documents exceed the diff bound";
        private static readonly Regex Reference = new Regex(
            @"^lib:[A-Za-z0-9][A-Za-z0-9_.-]*/(?!\.{1,2}\z)[^/\\@\s\p{Cc}]+(?: +[^/\\@\s\p{Cc}]+)*\z", RegexOptions.CultureInvariant);
        private static readonly string[] PinSections = { "in", "out", "inOut", "static" };
        private static readonly string[] GapKinds = { "missing", "extra", "typeDiffers", "directionDiffers", "defaultDiffers", "returnDiffers" };

        private sealed class Pin
        {
            internal string Name = "", Section = "", Type = "", Default = "";
        }

        internal static void ValidateArguments(string libraryBlock, string guidelineProfile, int offset, int limit)
        {
            if (string.IsNullOrEmpty(libraryBlock) || libraryBlock.Length > MaxReferenceLength || !Reference.IsMatch(libraryBlock))
                throw new AdapterPreconditionException("Set libraryBlock to a card ref lib:<packageId>/<name>; copy data.matches[].ref from "
                    + "ListStandardPackages(query).", "libraryBlock");
            GuidelineSelected(guidelineProfile);
            ValidatePage(offset, limit);
        }

        // The audit grammar applies (duplicates collapse); this tool accepts plc-core only and words every other refusal itself.
        private static bool GuidelineSelected(string guidelineProfile)
        {
            const string Only = "Set guidelineProfile to plc-core or leave it empty for this tool.";
            IReadOnlyList<string> profiles;
            try { profiles = EngineeringGuidelineAudit.Parse(guidelineProfile); }
            catch (AdapterPreconditionException error) when (error.ParamName == "guidelineProfile"
                && guidelineProfile.Split(',').Any(t => t.Trim() != "plc-core"))
            {
                throw new AdapterPreconditionException(Only, "guidelineProfile");
            }
            if (profiles.Any(p => p != "plc-core")) throw new AdapterPreconditionException(Only, "guidelineProfile");
            return profiles.Count != 0;
        }

        internal static LibraryCard Resolve(StandardPackageStore store, string libraryBlock)
        {
            var index = store.EnabledIndex();
            if (index.StateError != null)
                throw new AdapterPreconditionException("The component-library state file cannot be read; check it with ListStandardPackages.",
                    "libraryBlock");
            var card = index.Find(libraryBlock);
            if (card == null)
            {
                string package = libraryBlock.Substring(4, libraryBlock.IndexOf('/') - 4);
                if (index.Issues.Any(i => (string?)i?["package"] == package))
                    throw new AdapterPreconditionException("Component library " + package + " cannot be indexed; check it with ValidateStandardPackage or "
                        + "ListStandardPackages.", "libraryBlock");
                throw new AdapterPreconditionException("No enabled component library has " + libraryBlock + ". Search with ListStandardPackages(query) "
                    + "and copy data.matches[].ref.", "libraryBlock");
            }
            if ((string?)card.Json["kind"] == "UDT")
                throw new AdapterPreconditionException(libraryBlock + " is a PLC data type; compare an FB or FC library block.", "libraryBlock");
            return card;
        }

        internal static JsonObject Compare(LibraryCard card, string documentPath, string documentParameter, string guidelineProfile, int offset,
            int limit)
        {
            bool guidelineSelected = GuidelineSelected(guidelineProfile);
            var (block, xml) = ReadDocument(documentPath, documentParameter);
            var notRun = new JsonArray();
            var library = card.Document;
            string libraryKind = (string?)card.Json["kind"] ?? "";

            var gaps = InterfaceGaps(card, block, notRun, out var gapRows);
            var metrics = new JsonObject();
            var blockMetrics = MetricRow(block);
            var libraryMetrics = library == null ? null : MetricRow(library);
            if (library == null) NotRun(notRun, "metrics.library", SourceLess(card));
            metrics["library"] = libraryMetrics;
            metrics["block"] = blockMetrics;
            metrics["delta"] = Delta(libraryMetrics, blockMetrics);

            bool truncated = false;
            JsonArray libraryMachines;
            if (library == null)
            {
                libraryMachines = new JsonArray();
                NotRun(notRun, "stateMachines.library", SourceLess(card));
            }
            else libraryMachines = Machines(library, "stateMachines.library", notRun, ref truncated);
            var blockMachines = Machines(block, "stateMachines.block", notRun, ref truncated);
            var deadendRows = PlcSemanticHazardAnalyzer.Analyze(block, xml, new HashSet<string>(StringComparer.OrdinalIgnoreCase), new JsonArray())
                .Where(f => (string?)f["rule"] == "state-machine-deadend").ToList();
            truncated |= deadendRows.Count > MaxFindings;
            var findings = new JsonArray(deadendRows.Take(MaxFindings).Select(f => (JsonNode)Keep(f, "rule", "severity", "symbol", "network", "line",
                "message")).ToArray());

            bool blockTypeMatches = libraryKind == block.BlockType;
            var optimizations = new List<JsonObject>();
            if (!blockTypeMatches)
                optimizations.Add(Item("compare-block-type", "DA", "warning", null, null, "The library block is an " + libraryKind + "; this block is an "
                    + block.BlockType + ". Callers of the library block expect its block type."));
            optimizations.AddRange(InterfaceItems(card, block, gapRows));
            foreach (var machine in blockMachines.Select(m => m!.AsObject())) optimizations.AddRange(MachineItems(machine));
            optimizations.AddRange(MetricItems(libraryMetrics, blockMetrics));
            if (gaps["compared"]!.GetValue<bool>() && blockTypeMatches
                && !gapRows.Any(g => g.Kind is "missing" or "typeDiffers" or "directionDiffers" or "returnDiffers"))
                optimizations.Add(Item("compare-reuse", "RU", "info", null, null, "The interface matches " + card.Reference + " (" + card.Version
                    + "). Consider calling the library block instead of maintaining this copy."));

            JsonObject? guideline = null;
            if (guidelineSelected)
            {
                var audit = EngineeringGuidelineAudit.Create("plc-core")!;
                // The block name labels the audit entry so no temporary export path can reach its rows.
                audit.Inspect(block.BlockName, block, xml);
                var audited = audit.Result();
                var rules = audited["rules"]!.AsArray().Select(r => r!.AsObject()).ToList();
                foreach (var finding in audited["findings"]!.AsArray().Select(f => f!.AsObject()))
                {
                    string rule = (string)finding["rule"]!;
                    var item = new JsonObject { ["id"] = rule, ["domain"] = finding["domain"]?.DeepClone(), ["severity"] = finding["severity"]?.DeepClone(),
                        ["basis"] = "guideline", ["siosEntryId"] = finding["siosEntryId"]?.DeepClone(),
                        ["guidelineRules"] = rules.FirstOrDefault(r => (string?)r["id"] == rule)?["guidelineRules"]?.DeepClone() };
                    foreach (var key in new[] { "network", "line", "symbol", "message" })
                        if (finding[key] != null) item[key] = finding[key]!.DeepClone();
                    optimizations.Add(item);
                }
                guideline = new JsonObject { ["profiles"] = audited["profiles"]!.DeepClone(), ["totalFindings"] = audited["totalFindings"]!.DeepClone(),
                    ["rules"] = new JsonArray(rules.Select(r => (JsonNode)new JsonObject { ["id"] = r["id"]!.DeepClone(),
                        ["blocksChecked"] = r["blocksChecked"]!.DeepClone() }).ToArray()),
                    ["notRun"] = new JsonArray(audited["notRun"]!.AsArray().Select(n => (JsonNode)Keep(n!.AsObject(), "rule", "blockName", "reason"))
                        .ToArray()) };
            }

            JsonObject? diff = null;
            if (library == null) NotRun(notRun, "diff", SourceLess(card));
            else diff = LineDiff(() => OfflineAnalysisLogic.Compare(library, block, offset, limit, ContextLines, "libraryBlock", documentParameter),
                notRun);
            if (diff != null && (HasCutLines(library!) || HasCutLines(block)))
                NotRun(notRun, "diff", "Lines are compared up to " + MaxLineLength + " characters; at least one line is longer.");

            var result = new JsonObject
            {
                ["library"] = LibraryJson(card),
                ["block"] = new JsonObject { ["blockName"] = block.BlockName, ["blockType"] = block.BlockType, ["format"] = block.Format,
                    ["language"] = block.Language },
                ["blockTypeMatches"] = blockTypeMatches,
                ["interfaceGaps"] = gaps,
                ["metrics"] = metrics,
                ["stateMachines"] = new JsonObject { ["library"] = libraryMachines, ["block"] = blockMachines, ["findings"] = findings,
                    ["truncated"] = truncated },
                ["optimizations"] = new JsonArray(optimizations.Take(MaxOptimizations).Select(o => (JsonNode)o).ToArray()),
                ["totalOptimizations"] = optimizations.Count,
                ["optimizationsTruncated"] = optimizations.Count > MaxOptimizations,
            };
            if (guideline != null) result["guideline"] = guideline;
            result["diff"] = diff;
            result["notRun"] = new JsonArray(notRun.Take(MaxNotRun).Select(n => n!.DeepClone()).ToArray());
            result["scope"] = "Offline comparison with a user-supplied component library card. Interface gaps, metrics and state machines describe the "
                + "exports only; they are not a Siemens verdict and do not replace compilation. Style-guide domain tags and rule numbers cite the Siemens "
                + "programming style guide for S7-1200/1500 (SIOS " + SiosEntryId + ").";
            return result;
        }

        // The diff bound is reported as a skipped part; any other failure propagates.
        internal static JsonObject? LineDiff(Func<JsonObject> compare, JsonArray notRun)
        {
            JsonObject compared;
            try { compared = compare(); }
            catch (ArgumentException error) when (error.Message.StartsWith(DiffBound, StringComparison.Ordinal))
            {
                NotRun(notRun, "diff", error.Message);
                return null;
            }
            var diff = Keep(compared, "identicalAfterNormalization", "formatMismatch", "lineStats", "hunkCount", "offset", "limit", "hunks", "dataComplete");
            if (compared["warning"] != null) diff["warning"] = compared["warning"]!.DeepClone();
            return diff;
        }

        private static (BlockDocument Block, XDocument? Xml) ReadDocument(string path, string parameter)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".xml" or ".scl" or ".s7dcl"))
                throw new AdapterPreconditionException("Supply an exported FB or FC as .xml, .scl or .s7dcl.", parameter);
            if (new FileInfo(path).Length > MaxDocumentBytes) throw new AdapterPreconditionException("The document exceeds 16 MiB.", parameter);
            XDocument? xml = null;
            BlockDocument block;
            if (extension == ".xml")
            {
                using (var reader = XmlReader.Create(path, new XmlReaderSettings {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxDocumentBytes }))
                    xml = XDocument.Load(reader);
                string? kind = xml.Root == null ? null : SimaticBlock(xml.Root)?.Name.LocalName;
                if (kind is not ("SW.Blocks.FB" or "SW.Blocks.FC")) throw new AdapterPreconditionException("Supply one exported FB or FC.", parameter);
                block = ParseFile(path, out _);
            }
            else
            {
                block = ParseFile(path, out _);
                if (block.AdditionalDeclarationLine != 0) throw new AdapterPreconditionException("Export one block per file.", parameter);
            }
            if (block.BlockType is not ("FB" or "FC") || block.BlockName.Length == 0)
                throw new AdapterPreconditionException("Supply one exported FB or FC.", parameter);
            return (block, xml);
        }

        private static JsonObject LibraryJson(LibraryCard card)
        {
            var implementation = card.Json["implementations"] is JsonArray rows && rows.Count != 0 ? (string?)rows[0]!["kind"] : null;
            return new JsonObject { ["ref"] = card.Reference, ["package"] = card.PackageId, ["version"] = card.Version, ["typeId"] = card.TypeId,
                ["name"] = card.Name, ["kind"] = card.Json["kind"]?.DeepClone(), ["interfaceSource"] = card.Json["interfaceSource"]?.DeepClone(),
                ["implementation"] = implementation, ["format"] = card.Document?.Format };
        }

        private static string SourceLess(LibraryCard card)
        {
            string kind = card.Json["implementations"] is JsonArray rows && rows.Count != 0 ? (string?)rows[0]!["kind"] ?? "" : "";
            return "The library type has no source in the package (" + kind + "); only its declared card is compared.";
        }

        private static void NotRun(JsonArray notRun, string part, string reason) =>
            notRun.Add(new JsonObject { ["part"] = part, ["reason"] = reason });

        // ------------------------------------------------------------------ interface

        private sealed class Gap
        {
            internal string Kind = "";
            internal Pin? Library, Block;
            internal string LibraryReturn = "", BlockReturn = "";
        }

        private static JsonObject InterfaceGaps(LibraryCard card, BlockDocument block, JsonArray notRun, out List<Gap> gaps)
        {
            gaps = new List<Gap>();
            var counts = new JsonObject();
            var declared = card.Json["interface"] as JsonObject;
            // A card without a pin section (for example a global-library card with only a return type) has no pins to compare.
            if (declared == null || (string?)card.Json["interfaceSource"] == "none" || !PinSections.Any(s => declared[s] is JsonArray))
            {
                NotRun(notRun, "interfaceGaps", "The library card declares no interface; pins are not compared.");
                foreach (var kind in GapKinds) counts[kind] = 0;
                return new JsonObject { ["compared"] = false, ["gaps"] = new JsonArray(), ["counts"] = counts, ["truncated"] = false };
            }
            var libraryPins = new List<Pin>();
            foreach (var section in PinSections)
                if (declared[section] is JsonArray pins)
                    foreach (var pin in pins.Select(p => p!.AsObject()))
                        libraryPins.Add(new Pin { Name = (string)pin["name"]!, Section = section, Type = (string)pin["type"]!,
                            Default = (string?)pin["default"] ?? "" });
            var blockPins = BlockPins(block);
            var matched = new HashSet<Pin>();
            foreach (var pin in libraryPins)
            {
                var same = blockPins.FirstOrDefault(b => b.Section == pin.Section && Same(b.Name, pin.Name));
                var found = same ?? blockPins.FirstOrDefault(b => Same(b.Name, pin.Name));
                if (found == null) { gaps.Add(new Gap { Kind = "missing", Library = pin }); continue; }
                matched.Add(found);
                if (found.Section != pin.Section) gaps.Add(new Gap { Kind = "directionDiffers", Library = pin, Block = found });
                if (!SameType(pin.Type, found.Type)) gaps.Add(new Gap { Kind = "typeDiffers", Library = pin, Block = found });
                if (pin.Default.Trim().Length != 0 && found.Default.Trim().Length != 0 && !Same(pin.Default.Trim(), found.Default.Trim()))
                    gaps.Add(new Gap { Kind = "defaultDiffers", Library = pin, Block = found });
            }
            foreach (var pin in blockPins.Where(p => p.Section != "static" && !matched.Contains(p)))
                gaps.Add(new Gap { Kind = "extra", Block = pin });
            string libraryReturn = (string?)declared["return"] ?? "Void";
            string blockReturn = block.Members.FirstOrDefault(m => m.Section == "Return")?.Datatype ?? "Void";
            if (!SameType(libraryReturn, blockReturn))
                gaps.Add(new Gap { Kind = "returnDiffers", LibraryReturn = libraryReturn, BlockReturn = blockReturn });
            foreach (var kind in GapKinds) counts[kind] = gaps.Count(g => g.Kind == kind);
            return new JsonObject { ["compared"] = true, ["gaps"] = new JsonArray(gaps.Take(MaxGaps).Select(g => (JsonNode)GapJson(g)).ToArray()),
                ["counts"] = counts, ["truncated"] = gaps.Count > MaxGaps };
        }

        private static JsonObject GapJson(Gap gap)
        {
            var row = new JsonObject { ["kind"] = gap.Kind, ["pin"] = gap.Library?.Name ?? gap.Block?.Name ?? "Ret_Val" };
            if (gap.Kind == "returnDiffers")
            {
                row["libraryType"] = gap.LibraryReturn;
                row["blockType"] = gap.BlockReturn;
                return row;
            }
            if (gap.Library != null) row["librarySection"] = gap.Library.Section;
            if (gap.Block != null) row["blockSection"] = gap.Block.Section;
            if (gap.Kind == "defaultDiffers")
            {
                row["libraryDefault"] = gap.Library!.Default;
                row["blockDefault"] = gap.Block!.Default;
                return row;
            }
            if (gap.Library != null) row["libraryType"] = gap.Library.Type;
            if (gap.Block != null) row["blockType"] = gap.Block.Type;
            return row;
        }

        private static List<Pin> BlockPins(BlockDocument block)
        {
            var sections = new Dictionary<string, string>(StringComparer.Ordinal)
                { ["Input"] = "in", ["Output"] = "out", ["InOut"] = "inOut", ["Static"] = "static" };
            return block.Members.Where(m => m.IsDeclared && sections.ContainsKey(m.Section) && TopLevel(m.Path))
                .Select(m => new Pin { Name = Unquote(m.Path), Section = sections[m.Section], Type = m.Datatype, Default = m.StartValue ?? "" }).ToList();
        }

        // Top-level members only; a dot outside quotes marks a nested member.
        private static bool TopLevel(string path)
        {
            bool quoted = false;
            foreach (char c in path)
            {
                if (c == '"') quoted = !quoted;
                else if (c == '.' && !quoted) return false;
            }
            return true;
        }

        private static string Unquote(string path) => path.Length > 1 && path[0] == '"' && path[path.Length - 1] == '"'
            ? path.Substring(1, path.Length - 2).Replace("\"\"", "\"") : path;

        private static bool SameType(string first, string second) =>
            string.Equals(first.Trim().Trim('"'), second.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase);

        private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<JsonObject> InterfaceItems(LibraryCard card, BlockDocument block, List<Gap> gaps)
        {
            bool extraReported = false;
            foreach (var gap in gaps)
            {
                switch (gap.Kind)
                {
                    case "missing" when gap.Library!.Section == "static":
                        yield return Item("compare-static-missing", "DA", "info", null, gap.Library.Name, "The library block keeps " + gap.Library.Name
                            + " : " + gap.Library.Type + " in its static data (for example the HMI interface). Keep the same structure to stay compatible "
                            + "with its faceplates and callers.");
                        break;
                    case "missing":
                        yield return Item("compare-pin-missing", "DA", "info", null, gap.Library!.Name, "The library block has " + gap.Library.Section
                            + " pin " + gap.Library.Name + " : " + gap.Library.Type + ". Add it, or note why this block does not need it.");
                        break;
                    case "typeDiffers":
                        yield return Item("compare-pin-type", "DA", "warning", null, gap.Library!.Name, "Pin " + gap.Library.Name + " is "
                            + gap.Library.Type + " in the library block and " + gap.Block!.Type + " here. Use the library type so callers and instance data "
                            + "stay compatible.");
                        break;
                    case "directionDiffers":
                        bool byReference = gap.Library!.Section == "inOut" && gap.Block!.Section is "in" or "out";
                        yield return Item("compare-pin-direction", byReference ? "PE" : "DA", "info", byReference ? "PE003" : null, gap.Library.Name,
                            "Pin " + gap.Library.Name + " is " + gap.Library.Section + " in the library block and " + gap.Block!.Section + " here."
                            + (byReference ? " Structured data is passed by reference as InOut." : ""));
                        break;
                    case "extra" when !extraReported:
                        extraReported = true;
                        var extra = gaps.Where(g => g.Kind == "extra").Select(g => g.Block!.Name).ToList();
                        yield return Item("compare-pin-extra", "DA", "info", null, null, "This block has " + extra.Count + " pin(s) the library block does "
                            + "not have (" + string.Join(", ", extra.Take(10)) + "). Prefer the library interface, or group additional settings in a PLC "
                            + "data type passed as InOut.");
                        break;
                    case "returnDiffers":
                        yield return Item("compare-return", "DA", "warning", null, null, "The library function returns " + gap.LibraryReturn
                            + "; this block returns " + gap.BlockReturn + ".");
                        break;
                }
            }
            if (card.Json["callContract"] is not JsonObject contract) yield break;
            var pins = BlockPins(block);
            if (contract["trigger"] is JsonObject trigger && (string?)trigger["pin"] is string triggerPin)
            {
                string kind = (string?)trigger["kind"] ?? "";
                if (!pins.Any(p => p.Section == "in" && Same(p.Name, triggerPin) && SameType(p.Type, "Bool")))
                {
                    string? rule = kind is "risingEdge" or "fallingEdge" ? "DA012" : kind == "level" ? "DA011" : null;
                    yield return Item("compare-trigger", "DA", "info", rule, triggerPin, "The library block is started by " + triggerPin + " (" + kind
                        + "). Provide a Bool input " + triggerPin + " with the same trigger so the block can be swapped.");
                }
            }
            if (contract["recommendedDefaults"] is JsonObject defaults)
                foreach (var pair in defaults)
                {
                    var pin = pins.FirstOrDefault(p => p.Section is "in" or "inOut" && Same(p.Name, pair.Key));
                    string value = (string?)pair.Value ?? "";
                    if (pin == null || Same(pin.Default.Trim(), value.Trim())) continue;
                    yield return Item("compare-recommended-default", "DA", "info", null, pin.Name, "The library recommends " + pair.Key + " := " + value
                        + "; this block starts with " + (pin.Default.Trim().Length == 0 ? "the type default" : pin.Default.Trim()) + ".");
                }
        }

        // ------------------------------------------------------------------ metrics

        private static readonly string[] DeltaKeys =
            { "networkCount", "sourceLines", "commentLines", "maxNesting", "blockCallCount", "instructionCount", "distinctInstructions", "interfaceMembers" };

        private static JsonObject MetricRow(BlockDocument document)
        {
            var metrics = Metrics(document);
            var row = Keep(metrics, "format", "networkCount", "sourceLines", "commentLines", "commentRatio", "maxNesting", "nestingDerivable",
                "blockCallCount", "instructionCount", "distinctInstructions");
            row["interfaceMembers"] = metrics["interfaceMembers"]!["total"]!.DeepClone();
            return row;
        }

        private static JsonObject? Delta(JsonObject? library, JsonObject block)
        {
            if (library == null) return null;
            var delta = new JsonObject();
            foreach (var key in DeltaKeys)
            {
                if (key == "maxNesting" && (library["nestingDerivable"]?.GetValue<bool>() != true || block["nestingDerivable"]?.GetValue<bool>() != true))
                    continue;
                if (library[key] is JsonValue left && block[key] is JsonValue right) delta[key] = right.GetValue<int>() - left.GetValue<int>();
            }
            return delta;
        }

        private static IEnumerable<JsonObject> MetricItems(JsonObject? library, JsonObject block)
        {
            if (library == null) yield break;
            if (library["nestingDerivable"]?.GetValue<bool>() == true && block["nestingDerivable"]?.GetValue<bool>() == true)
            {
                int left = library["maxNesting"]!.GetValue<int>(), right = block["maxNesting"]!.GetValue<int>();
                if (right > left && right >= 4)
                    yield return Item("compare-nesting", "DA", "info", null, null, "Control structures nest " + right + " deep here and " + left
                        + " deep in the library block. Move inner branches into a CASE step or a called FC.");
            }
            int librarySource = library["sourceLines"]!.GetValue<int>(), blockSource = block["sourceLines"]!.GetValue<int>();
            if (librarySource <= 0 || blockSource <= 0) yield break;
            if (blockSource > 2 * librarySource && blockSource - librarySource >= 50)
                yield return Item("compare-size", "DA", "info", null, null, "This block has " + blockSource + " source lines; the library block has "
                    + librarySource + ". Check for duplicated logic the library already covers.");
            double libraryRatio = library["commentRatio"]?.GetValue<double>() ?? 0, blockRatio = block["commentRatio"]?.GetValue<double>() ?? 0;
            if (libraryRatio > 0 && blockRatio < libraryRatio / 2)
                yield return Item("compare-comments", "NF", "info", "NF002", null, "Comment ratio is " + blockRatio.ToString(CultureInfo.InvariantCulture)
                    + " here and " + libraryRatio.ToString(CultureInfo.InvariantCulture) + " in the library block. Comment networks and non-obvious "
                    + "statements.");
        }

        // ------------------------------------------------------------------ state machines

        private static JsonArray Machines(BlockDocument document, string part, JsonArray notRun, ref bool truncated)
        {
            var networks = PlcSemanticHazardAnalyzer.SclNetworks(document, document.Format == "SimaticML");
            if (networks.Count == 0)
            {
                NotRun(notRun, part, "No SCL network; CASE state machines are read from SCL only.");
                return new JsonArray();
            }
            var rows = PlcSemanticHazardAnalyzer.ExtractStateMachines(document, networks, document.SourcePath, new List<JsonObject>()).ToList();
            truncated |= rows.Count > MaxMachines;
            var machines = new JsonArray();
            foreach (var row in rows.Take(MaxMachines))
            {
                var targets = row["undefinedTargets"]!.AsArray().Select(t => t!["value"]!).ToList();
                var undefined = new HashSet<string>(targets.Select(Text), StringComparer.Ordinal);
                // A computed target can reach any state, so no state is provably unreachable.
                var deadSteps = row["unresolvedTransitions"]!.GetValue<int>() > 0 ? new List<string>()
                    : row["noEntry"]!.AsArray().Select(s => (string)s!).ToList();
                var deadEnds = row["noExit"]!.AsArray().Select(s => (string)s!).Where(s => !undefined.Contains(s)).ToList();
                truncated |= deadSteps.Count > MaxListEntries || deadEnds.Count > MaxListEntries || targets.Count > MaxListEntries;
                machines.Add(new JsonObject { ["variable"] = row["variable"]!.DeepClone(), ["network"] = row["network"]?.DeepClone(),
                    ["stateCount"] = row["stateCount"]!.DeepClone(), ["transitionCount"] = row["transitionCount"]!.DeepClone(),
                    ["deadSteps"] = Strings(deadSteps.Take(MaxListEntries)), ["deadEnds"] = Strings(deadEnds.Take(MaxListEntries)),
                    ["undefinedTargets"] = new JsonArray(targets.Take(MaxListEntries).Select(t => t.DeepClone()).ToArray()),
                    ["unresolvedTransitions"] = row["unresolvedTransitions"]!.DeepClone() });
            }
            return machines;
        }

        private static string Text(JsonNode value) => value is JsonValue number && number.TryGetValue<decimal>(out var d)
            ? d.ToString(CultureInfo.InvariantCulture) : value.ToString();

        private static JsonArray Strings(IEnumerable<string> values) => new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

        private static IEnumerable<JsonObject> MachineItems(JsonObject machine)
        {
            string variable = (string)machine["variable"]!;
            int unresolved = machine["unresolvedTransitions"]!.GetValue<int>();
            if (unresolved > 0)
                yield return Item("compare-dead-step-unknown", "DA", "info", null, variable, unresolved + " transition(s) of " + variable
                    + " have a computed target; unreachable steps cannot be determined.");
            foreach (var state in machine["deadSteps"]!.AsArray().Select(s => (string)s!))
                yield return Item("compare-dead-step", "DA", "warning", "DA009", variable, "State " + state + " of " + variable + " is never entered. "
                    + "Remove it or add the transition that reaches it.");
            foreach (var state in machine["deadEnds"]!.AsArray().Select(s => (string)s!))
                yield return Item("compare-dead-end", "DA", "info", null, variable, "State " + state + " of " + variable + " is never left. Add an exit "
                    + "(done, error or reset) unless it is a final state.");
            foreach (var value in machine["undefinedTargets"]!.AsArray())
                yield return Item("compare-undefined-target", "DA", "warning", null, variable, variable + " is set to " + Text(value!)
                    + ", which no CASE branch handles.");
        }

        // ------------------------------------------------------------------ shared

        private static JsonObject Item(string id, string domain, string severity, string? rule, string? symbol, string message)
        {
            var item = new JsonObject { ["id"] = id, ["domain"] = domain, ["severity"] = severity, ["basis"] = "library" };
            if (rule != null)
            {
                item["siosEntryId"] = SiosEntryId;
                item["guidelineRules"] = new JsonArray(rule);
            }
            if (symbol != null) item["symbol"] = symbol;
            item["message"] = message;
            return item;
        }

        private static JsonObject Keep(JsonObject source, params string[] keys)
        {
            var result = new JsonObject();
            foreach (var key in keys)
                if (source.ContainsKey(key)) result[key] = source[key]?.DeepClone();
            return result;
        }
    }
}
