using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.Runtime;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>
    /// Assembles a PLCSIM Advanced scenario with a plant model from the library blocks called in a directory of exports. Only the operand
    /// wired to a pin is used; a call that cannot be modelled is listed with the reason, never dropped. Reads only, writes nothing.
    /// </summary>
    internal static class PlcPlantModelBuilder
    {
        private const int MaxFiles = 2000, MaxFileBytes = 16 * 1024 * 1024, MaxComponents = 32, MaxBoundTags = 64, MaxListed = 500;
        private static readonly string[] Extensions = { ".xml", ".s7dcl", ".scl" };

        private static readonly IReadOnlyDictionary<string, string> Reasons = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["noTemplate"] = "The library card has no simulation template.",
            ["missingExport"] = "The export that shows what this symbol is, is missing: an instance DB, a global DB or a PLC tag table.",
            ["instanceCalledSeveralTimes"] = "The same instance is called in several places, so the wiring is not unique.",
            ["notWired"] = "The pin has no operand.",
            ["constant"] = "The pin has a constant.",
            ["negated"] = "The signal is negated between the operand and the pin.",
            ["expression"] = "The pin has an expression, a part of a word or other logic instead of one symbol.",
            ["severalContacts"] = "The pin depends on more than one contact.",
            ["severalOperands"] = "The pin writes more than one operand.",
            ["localVariable"] = "The operand is local to the calling block; parameters are not traced to its callers.",
            ["absoluteAddress"] = "The operand is an absolute address without a symbol.",
            ["variableIndex"] = "The array index is not a literal number.",
            ["specialName"] = "The symbol contains a dot, bracket or quotation mark that a scenario tag name cannot express.",
            ["unknownCallee"] = "No export shows whether this is a library block or an instance of one.",
            ["unresolvedInstance"] = "The declaration of the instance was not found, so the called block is not known.",
            ["variableInstance"] = "The index of the called instance is not a literal number.",
            ["ambiguousLibraryBlock"] = "Several enabled libraries have a block with this name. Switch one of them off.",
            ["sdGraphicalCall"] = "The wiring of LAD and FBD calls in .s7dcl files is not read. Export the block as SimaticML.",
            ["unreadLanguage"] = "The wiring of calls in this network language is not read.",
            ["writtenByProgram"] = "The program writes this tag itself, so the model must not drive it. Wire the block to the tag that is read first.",
            ["mayBeWritten"] = "The exports do not prove that the program only reads this tag, so the model does not drive it. See writtenBy.",
            ["instanceDbMember"] = "The operand belongs to an instance DB; the call of that instance overwrites it.",
        };

        private sealed class Tags
        {
            internal readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal readonly PlcTagAddresses Addresses = new PlcTagAddresses();
            internal readonly HashSet<string> Constants = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class Modelled
        {
            internal PlcLibraryContractAnalyzer.LibraryCall Call = null!;
            internal string Name = "";
            internal JsonObject Simulation = null!;
            // The first smoke pin without one usable symbol; the smoke steps of this call are then left out.
            internal (string? Pin, string? Reason) SmokeProblem;
            internal string Label => Components[0].Id;
            internal List<(string Id, JsonObject Template)> Components = new List<(string, JsonObject)>();
        }

        internal static JsonObject Build(string directory, int cycleMs, string instance, IReadOnlyCollection<string>? blocks, LibraryIndex? libraries)
        {
            if (cycleMs < 1 || cycleMs > 10000) throw new AdapterPreconditionException("Set cycleMs to the PLC cycle time, 1..10000 ms.", "cycleMs");
            try { instance = PlcSimAdvancedLogic.RequireInstanceName(instance); }
            catch (ArgumentException ex) { throw new AdapterPreconditionException(ex.Message, "instance"); }
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory) || !Directory.Exists(directory))
                throw new AdapterPreconditionException("Supply an existing absolute export directory.", "directory");
            if (libraries == null || libraries.Cards.Count == 0)
                throw AdapterPreconditionException.Failed("No component library is enabled. Enable one with ManageStandardPackage or on the Libraries page "
                    + "of the Workbench.", "component-library-required", null);

            var analyzer = new PlcLibraryContractAnalyzer(libraries);
            var tags = new Tags();
            var notRead = new JsonArray();
            var writes = new PlcProgramWrites(tags.Addresses);
            var names = Read(directory, analyzer, tags, writes, notRead);
            var calls = analyzer.Calls();
            writes.Complete(analyzer.Section);
            foreach (string block in analyzer.MissingBlocks) writes.NotSeen("block " + block + " is called but not exported");
            foreach (var row in notRead) writes.NotSeen((string?)row!["file"] + ": not read");
            var filter = new HashSet<string>((blocks ?? Array.Empty<string>()).Select(b => b.Trim().Trim('"')), StringComparer.OrdinalIgnoreCase);
            var unknown = filter.Where(b => !names.Contains(b)).OrderBy(b => b, StringComparer.Ordinal).ToArray();
            if (unknown.Length != 0)
                throw new AdapterPreconditionException("blocks must name calling blocks of the exports; not found: " + string.Join(", ", unknown) + ".",
                    "blocks");

            var repeated = new HashSet<string>(calls.Where(c => c.Instance.Length != 0).GroupBy(Key, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            var selected = calls.Where(c => filter.Count == 0 || filter.Contains(c.Caller)).ToArray();
            var modelled = new List<Modelled>();
            var notModelled = new List<JsonObject>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var call in selected)
            {
                var row = Row(call);
                if (call.Card == null || call.Problem.Length != 0) { NotModelled(row, call.Problem, null, null); continue; }
                if (call.Card.Json["simulation"] is not JsonObject simulation) { NotModelled(row, "noTemplate", null, null); continue; }
                if (call.Instance.Length != 0 && repeated.Contains(Key(call))) { NotModelled(row, "instanceCalledSeveralTimes", null, null); continue; }
                var templates = simulation["components"]!.AsArray().Select(c => c!.AsObject()).ToArray();
                var problem = FirstProblem(call, templates.SelectMany(LibrarySimulation.Pins));
                if (problem.Reason != null)
                {
                    NotModelled(row, problem.Reason, problem.Pin, Wired(call, problem.Pin!).Symbol);
                    continue;
                }
                var entry = new Modelled { Call = call, Simulation = simulation, Name = call.Instance.Length != 0 ? call.Instance : call.Card.Name };
                // The model follows the wired tags also when the block is skipped, so a conditional call is modelled. Its steps may not hold.
                if (call.Conditional) entry.SmokeProblem = (null, "The call is conditional: the block may not run when the steps expect it.");
                else if (simulation["smoke"] is JsonArray smoke)
                    entry.SmokeProblem = FirstProblem(call, smoke.SelectMany(step => LibrarySimulation.StepPins(step!.AsObject())));
                foreach (var template in templates) entry.Components.Add((Id(call, entry.Name), template));
                var written = Definition(entry).OutputTags.Select(pin => (Pin: pin, By: writes.Find(Wired(call, pin).Path))).FirstOrDefault(w => w.By != null);
                if (written.By != null)
                {
                    foreach (var (id, _) in entry.Components) ids.Remove(id);
                    row["writtenBy"] = written.By.Value.Place;
                    NotModelled(row, written.By.Value.Certain ? "writtenByProgram" : "mayBeWritten", written.Pin, Wired(call, written.Pin).Symbol);
                    continue;
                }
                modelled.Add(entry);
            }
            RequireDistinctTargets(modelled, tags.Addresses);
            RequireLimits(modelled);
            CheckSmokeWrites(modelled, writes, tags.Addresses);
            string unaddressed = string.Join(", ", modelled.SelectMany(m => Definition(m).OutputTags.Select(pin => Wired(m.Call, pin)))
                .Where(o => !analyzer.IsGlobalDb(o.Root) && tags.Addresses.Of(o.Path) == null).Select(o => o.Root)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.Ordinal));
            if (unaddressed.Length != 0)
                writes.NotSeen("no I, Q or M address in an exported tag table, so a second tag at the same address is not found: " + unaddressed);

            var result = new JsonObject { ["counts"] = new JsonObject { ["libraryCalls"] = selected.Count(c => c.Card != null),
                ["components"] = modelled.Sum(m => m.Components.Count), ["notModelled"] = notModelled.Count } };
            if (modelled.Count != 0) Assemble(result, modelled, cycleMs, instance);
            result["notModelled"] = new JsonArray(notModelled.Take(MaxListed).ToArray());
            if (notModelled.Count > MaxListed) result["notModelledTruncated"] = true;
            result["reasons"] = new JsonObject(notModelled.Select(r => (string)r["reason"]!).Distinct().OrderBy(r => r, StringComparer.Ordinal)
                .Select(r => new KeyValuePair<string, JsonNode?>(r, Reasons[r])));
            result["notRead"] = notRead;
            result["writesNotSeen"] = writes.NotSeenRows;
            result["notChecked"] = analyzer.NotRun();
            result["limits"] = new JsonArray(
                "Each template is the library author's simplification with times from the card. A passed run checks the program against this model; "
                    + "it says nothing about the machine and must not be used as evidence for a safety function.",
                "Calls are not checked for being reached from an OB.",
                "The model drives a tag only when every access to it in the read networks is a proven read. writesNotSeen names the places where a write "
                    + "could not be excluded. Writes elsewhere cannot be seen: blocks that are neither exported nor called, the HMI, other controllers.");
            return result;

            (string? Pin, string? Reason) FirstProblem(PlcLibraryContractAnalyzer.LibraryCall call, IEnumerable<string> pins) =>
                pins.Select(pin => ((string?)pin, Problem(call, pin))).FirstOrDefault(p => p.Item2 != null);

            string? Problem(PlcLibraryContractAnalyzer.LibraryCall call, string pin)
            {
                var operand = Wired(call, pin);
                if (operand.Reason.Length != 0) return operand.Reason;
                if (tags.Names.Contains(operand.Root)) return null;
                if (tags.Constants.Contains(operand.Root)) return "constant";
                if (analyzer.IsInstanceDb(operand.Root) || analyzer.IsInstanceMember(operand)) return "instanceDbMember";
                // Without its export a DB cannot be told from an instance DB. A plain symbol can only be a PLC tag or a constant.
                return !operand.Member || analyzer.IsGlobalDb(operand.Root) ? null : "missingExport";
            }

            void NotModelled(JsonObject row, string reason, string? pin, string? operand)
            {
                row["reason"] = reason;
                if (pin != null) row["pin"] = pin;
                if (!string.IsNullOrEmpty(operand)) row["operand"] = operand;
                notModelled.Add(row);
            }

            string Id(PlcLibraryContractAnalyzer.LibraryCall call, string name)
            {
                string basis = call.LocalInstance ? call.Caller + "." + name : name;
                for (int number = 1; ; number++)
                {
                    string suffix = number == 1 ? "" : "_" + number;
                    string id = basis.Substring(0, Math.Min(basis.Length, 64 - suffix.Length)).Trim() + suffix;
                    if (ids.Add(id)) return id;
                }
            }
        }

        private static string Key(PlcLibraryContractAnalyzer.LibraryCall call) => call.LocalInstance ? call.Caller + "#" + call.Instance : call.Instance;

        private static PlcLibraryContractAnalyzer.Operand Wired(PlcLibraryContractAnalyzer.LibraryCall call, string pin) =>
            call.Pins.TryGetValue(pin, out var operand) ? operand : PlcLibraryContractAnalyzer.Operand.Failed("notWired");

        private static JsonObject Row(PlcLibraryContractAnalyzer.LibraryCall call)
        {
            var row = new JsonObject { ["block"] = call.Caller };
            if (call.Network.HasValue) row["network"] = call.Network.Value;
            else if (call.Line.HasValue) row["line"] = call.Line.Value;
            if (call.Instance.Length != 0) row["instance"] = call.Instance;
            if (call.Conditional) row["conditional"] = true;
            if (call.Card == null && call.Callee.Length != 0) row["calledBlock"] = call.Callee;
            if (call.Card != null) { row["libraryBlock"] = call.Card.Reference; row["version"] = call.Card.Version; }
            return row;
        }

        private static void Assemble(JsonObject result, List<Modelled> modelled, int cycleMs, string instance)
        {
            var components = new JsonArray();
            var rows = new JsonArray();
            var steps = new JsonArray();
            var without = new JsonArray();
            foreach (var entry in modelled)
            {
                foreach (var (id, template) in entry.Components)
                {
                    components.Add(LibrarySimulation.Component(template, id, pin => Wired(entry.Call, pin).Symbol));
                    var row = Row(entry.Call);
                    row["component"] = id;
                    row["operands"] = new JsonObject(LibrarySimulation.Pins(template)
                        .Select(pin => new KeyValuePair<string, JsonNode?>(pin, Wired(entry.Call, pin).Symbol)));
                    row["fromCard"] = new JsonObject(template.Where(f => LibrarySimulation.Pin(f.Value) == null)
                        .Select(f => new KeyValuePair<string, JsonNode?>(f.Key, f.Value?.DeepClone())));
                    if ((string?)entry.Simulation["note"] is { } note) row["note"] = note;
                    rows.Add(row);
                }
                if (entry.Simulation["smoke"] is not JsonArray smoke)
                {
                    without.Add(new JsonObject { ["component"] = entry.Label, ["reason"] = "The card has no smoke steps." });
                    continue;
                }
                if (entry.SmokeProblem.Reason != null)
                {
                    var row = new JsonObject { ["component"] = entry.Label };
                    if (entry.SmokeProblem.Pin != null) row["pin"] = entry.SmokeProblem.Pin;
                    row["reason"] = Reasons.TryGetValue(entry.SmokeProblem.Reason, out var text) ? text : entry.SmokeProblem.Reason;
                    without.Add(row);
                }
                else
                    foreach (var step in smoke) steps.Add(LibrarySimulation.Step(step!.AsObject(), pin => Wired(entry.Call, pin).Symbol));
            }
            bool asserts = steps.Count != 0;
            if (!asserts) steps.Add(new JsonObject { ["cycles"] = 1 });
            var scenario = new JsonObject { ["instance"] = instance, ["mode"] = "singleStep",
                ["plantModel"] = new JsonObject { ["cycleMs"] = cycleMs, ["components"] = components }, ["steps"] = steps };
            // The same check that RunPlcSimAdvancedTestScenario and ManagePlcTestLibrary apply.
            var parsed = PlcSimAdvancedLogic.ParseScenario(scenario.ToJsonString());
            ((JsonObject)result["counts"]!)["boundTags"] = parsed.PlantModel!.BoundTagCount;
            result["scenario"] = scenario;
            result["components"] = rows;
            result["smoke"] = new JsonObject {
                ["source"] = asserts ? "library cards" : "none",
                ["message"] = asserts ? "The steps come from the library cards." : "No card supplied usable steps. The scenario only advances one cycle and "
                    + "asserts nothing: add write, waitUntil and assert steps.",
                ["without"] = without };
        }

        private static void RequireDistinctTargets(List<Modelled> modelled, PlcTagAddresses addresses)
        {
            var drivers = new List<(PlcLibraryContractAnalyzer.Operand Tag, string Driver)>();
            foreach (var entry in modelled)
                foreach (string pin in Definition(entry).OutputTags)
                {
                    var tag = Wired(entry.Call, pin);
                    string driver = Describe(entry) + " pin " + pin;
                    var other = drivers.FirstOrDefault(d => addresses.Same(d.Tag.Path, tag.Path, out bool certain) && certain);
                    if (other.Tag != null)
                        throw AdapterPreconditionException.Failed("Two models would drive the tag " + tag.Symbol
                            + (other.Tag.Symbol.Equals(tag.Symbol, StringComparison.OrdinalIgnoreCase) ? "" : " (the same address as " + other.Tag.Symbol + ")")
                            + ": " + other.Driver + " and " + driver
                            + ". Select one of the calling blocks with blocks or correct the wiring.", "duplicate-model-target", "blocks");
                    drivers.Add((tag, driver));
                }
        }

        // A step may write only a tag that neither the program nor a model sets, and not a tag that the same steps check.
        private static void CheckSmokeWrites(List<Modelled> modelled, PlcProgramWrites writes, PlcTagAddresses addresses)
        {
            var driven = modelled.SelectMany(m => Definition(m).OutputTags.Select(pin => Wired(m.Call, pin).Path)).ToArray();
            foreach (var entry in modelled.Where(m => m.SmokeProblem.Reason == null && m.Simulation["smoke"] is JsonArray))
            {
                var steps = entry.Simulation["smoke"]!.AsArray().Select(s => s!.AsObject()).ToArray();
                var read = steps.Where(s => s["write"] == null).SelectMany(LibrarySimulation.StepPins).Select(pin => Wired(entry.Call, pin).Path).ToArray();
                foreach (string pin in steps.Where(s => s["write"] != null).SelectMany(LibrarySimulation.StepPins))
                {
                    var path = Wired(entry.Call, pin).Path;
                    string? reason = writes.Find(path) != null ? "A step would write a tag that the program writes itself or may write."
                        : driven.Any(tag => addresses.Same(tag, path, out _)) ? "A step would write a tag that a model drives."
                        : read.Any(tag => addresses.Same(tag, path, out _)) ? "A step would write the tag that the steps check." : null;
                    if (reason == null) continue;
                    entry.SmokeProblem = (pin, reason);
                    break;
                }
            }
        }

        private static string Describe(Modelled entry) => entry.Name + " (" + entry.Call.Card!.Name + " in " + entry.Call.Caller + ")";

        // The tags of this definition are the pin names.
        private static PlcPlantModel.Definition Definition(Modelled entry) => new PlcPlantModel.Definition(new JsonObject { ["cycleMs"] = 1,
            ["components"] = new JsonArray(entry.Components.Select(c => (JsonNode)LibrarySimulation.Component(c.Template, c.Id, pin => pin)).ToArray()) });

        private static void RequireLimits(List<Modelled> modelled)
        {
            (int Components, int Tags) Count(IEnumerable<Modelled> entries)
            {
                var read = new HashSet<string>(StringComparer.Ordinal);
                int components = 0, driven = 0;
                foreach (var entry in entries)
                {
                    var definition = Definition(entry);
                    components += definition.ComponentCount;
                    driven += definition.OutputTags.Count;
                    read.UnionWith(definition.InputTags.Select(pin => Wired(entry.Call, pin).Symbol));
                }
                return (components, read.Count + driven);
            }
            var total = Count(modelled);
            if (total.Components <= MaxComponents && total.Tags <= MaxBoundTags) return;
            var blocks = modelled.GroupBy(m => m.Call.Caller, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, Count: Count(g)))
                .OrderByDescending(g => g.Count.Components).ThenBy(g => g.Key, StringComparer.Ordinal).ToArray();
            throw AdapterPreconditionException.Failed("The model would have " + total.Components + " components and " + total.Tags + " tags; a scenario allows "
                + MaxComponents + " components and " + MaxBoundTags + " tags. Select calling blocks with blocks: "
                + string.Join(", ", blocks.Take(40).Select(b => b.Key + " (" + b.Count.Components + " components, " + b.Count.Tags + " tags)"))
                + (blocks.Length > 40 ? " and " + (blocks.Length - 40) + " more" : "") + ".", "plant-model-too-large", "blocks");
        }

        // Returns the block names of the directory.
        private static HashSet<string> Read(string directory, PlcLibraryContractAnalyzer analyzer, Tags tags, PlcProgramWrites writes,
            JsonArray notRead)
        {
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var files = EnumerateDocuments(directory, true, Extensions);
            if (files.Count == 0) throw new AdapterPreconditionException("The directory has no PLC exports (.xml, .s7dcl or .scl).", "directory");
            if (files.Count > MaxFiles) throw new AdapterPreconditionException("The directory has more than " + MaxFiles + " exports.", "directory");
            var blocks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // A block exported in several formats is read once: SimaticML first, then SIMATIC SD, then SCL.
            foreach (string file in files.OrderBy(f => Array.IndexOf(Extensions, Path.GetExtension(f).ToLowerInvariant()))
                .ThenBy(f => f, StringComparer.Ordinal))
            {
                string id = file.Substring(root.Length).Replace('\\', '/');
                void Skip(string reason) => notRead.Add(new JsonObject { ["file"] = id, ["reason"] = reason });
                try
                {
                    if (new FileInfo(file).Length > MaxFileBytes) { Skip("The export exceeds 16 MiB."); continue; }
                    XDocument? xml = null;
                    if (Path.GetExtension(file).Equals(".xml", StringComparison.OrdinalIgnoreCase))
                    {
                        using (var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                            MaxCharactersInDocument = MaxFileBytes })) xml = XDocument.Load(reader);
                        if (SimaticBlock(xml.Root!)?.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal) != true)
                        {
                            TagNames(xml, tags);
                            continue;
                        }
                    }
                    var document = ParseFile(file);
                    if (document.BlockName.Length == 0) { Skip("No block declaration found."); continue; }
                    if (blocks.TryGetValue(document.BlockName, out var first))
                    {
                        Skip("Block " + document.BlockName + " was already read from " + first + ". Use one export directory for each PLC.");
                        continue;
                    }
                    blocks.Add(document.BlockName, id);
                    if (document.AdditionalDeclarationLine > 0)
                        Skip("Only the first block was read; line " + document.AdditionalDeclarationLine + " declares another one.");
                    analyzer.Collect(file, document, xml);
                    writes.Read(document, xml);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException || ex is ArgumentException
                    || ex is InvalidDataException || ex is InvalidOperationException)
                {
                    Skip(ex.Message);
                }
            }
            if (blocks.Count == 0) throw new AdapterPreconditionException("No block export in the directory could be read.", "directory");
            return new HashSet<string>(blocks.Keys, StringComparer.OrdinalIgnoreCase);
        }

        private static string TagAttribute(XElement tag, string name) => Child(Child(tag, "AttributeList"), name)?.Value.Trim() ?? "";

        private static void TagNames(XDocument xml, Tags tags)
        {
            foreach (var element in xml.Descendants())
            {
                var target = element.Name.LocalName == "SW.Tags.PlcTag" ? tags.Names
                    : element.Name.LocalName == "SW.Tags.PlcUserConstant" ? tags.Constants : null;
                string name = target == null ? "" : Child(Child(element, "AttributeList"), "Name")?.Value.Trim() ?? "";
                if (name.Length == 0) continue;
                target!.Add(name);
                if (target == tags.Names) tags.Addresses.Add(name, TagAttribute(element, "DataTypeName"), TagAttribute(element, "LogicalAddress"));
            }
        }
    }
}
