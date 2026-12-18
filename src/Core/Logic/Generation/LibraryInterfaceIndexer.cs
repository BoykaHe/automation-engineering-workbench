using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using ParsedMember = TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic.InterfaceMember;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.Logic.Generation
{
    // One component-library type as the AI sees it. Document is kept for later contract checks and comparisons.
    internal sealed class LibraryCard
    {
        internal string Reference = "";
        internal string PackageId = "";
        internal string Version = "";
        internal string TypeId = "";
        internal string Name = "";
        internal JsonObject Json = new JsonObject();
        internal OfflineAnalysisLogic.BlockDocument? Document;
    }

    internal sealed class LibraryIndexResult
    {
        internal IReadOnlyList<LibraryCard> Cards = Array.Empty<LibraryCard>();
        internal IReadOnlyList<GenerationValidationError> Errors = Array.Empty<GenerationValidationError>();
    }

    // Pure: reads only the loaded package; sources are parsed, never executed.
    internal static class LibraryInterfaceIndexer
    {
        private static readonly string[] PinSections = { "in", "out", "inOut", "static" };

        private sealed class Draft
        {
            internal int Index;
            internal LibraryPartTypesItem Type = null!;
            internal JsonElement Raw;
            internal string Name = "";
            internal OfflineAnalysisLogic.BlockDocument? Document;
            internal JsonObject Interface = new JsonObject();
            internal string InterfaceSource = "none";
            internal List<string> Warnings = new List<string>();
            internal SortedSet<string> Direct = new SortedSet<string>(StringComparer.Ordinal);
            internal JsonArray Implementations = new JsonArray();
        }

        internal static LibraryIndexResult Index(StandardPackage package)
        {
            var manifest = package.Manifest;
            var errors = new List<GenerationValidationError>();
            string? libraryPath = manifest.Parts.Library;
            if (libraryPath == null) return new LibraryIndexResult();
            var part = package.GetPart<LibraryPart>(libraryPath);
            var raw = package.Documents[libraryPath].GetProperty("types").EnumerateArray().ToArray();
            var drafts = new List<Draft>();
            for (var i = 0; i < part.Types.Count; i++)
            {
                var draft = new Draft { Index = i, Type = part.Types[i], Raw = raw[i] };
                try
                {
                    string? reason = Read(package, draft);
                    if (reason != null) errors.Add(Failure(draft, reason));
                    else drafts.Add(draft);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is XmlException || ex is FormatException || ex is GenerationValidationException
                    || ex is InvalidDataException || ex is InvalidOperationException)
                {
                    errors.Add(Failure(draft, "its source could not be parsed: " + ex.Message));
                }
            }
            var byName = new Dictionary<string, Draft>(StringComparer.OrdinalIgnoreCase);
            foreach (var draft in drafts)
                if (byName.ContainsKey(draft.Name)) errors.Add(Failure(draft, "another type of this package is also named " + draft.Name + "."));
                else byName.Add(draft.Name, draft);
            var byId = drafts.ToDictionary(d => d.Type.Id, StringComparer.Ordinal);
            foreach (var draft in drafts)
                foreach (var id in draft.Type.Requires ?? new List<string>())
                    if (byId.TryGetValue(id, out var required)) draft.Direct.Add(required.Name);
            if (errors.Count != 0) return new LibraryIndexResult { Errors = errors };
            var cards = new List<LibraryCard>();
            foreach (var draft in drafts)
            {
                var closure = new SortedSet<string>(StringComparer.Ordinal);
                var unresolved = new SortedSet<string>(StringComparer.Ordinal);
                var pending = new Stack<Draft>();
                pending.Push(draft);
                var visited = new HashSet<Draft>();
                while (pending.Count != 0)
                {
                    var current = pending.Pop();
                    if (!visited.Add(current)) continue;
                    foreach (var name in current.Direct)
                    {
                        if (!byName.TryGetValue(name, out var target)) { unresolved.Add(name); continue; }
                        if (target != draft) closure.Add(target.Name);
                        pending.Push(target);
                    }
                }
                cards.Add(new LibraryCard { Reference = "lib:" + manifest.Id + "/" + draft.Name, PackageId = manifest.Id, Version = manifest.Version,
                    TypeId = draft.Type.Id, Name = draft.Name, Document = draft.Document, Json = Card(manifest, draft, closure, unresolved) });
            }
            return new LibraryIndexResult { Cards = cards };
        }

        private static GenerationValidationError Failure(Draft draft, string reason) =>
            new GenerationValidationError("/parts/library/types/" + draft.Index, "index", "Type " + draft.Type.Id + " cannot be indexed: " + reason);

        // Returns the reason the type cannot be indexed, or null.
        private static string? Read(StandardPackage package, Draft draft)
        {
            var type = draft.Type;
            string? name = null;
            JsonObject? sourcePins = null;
            string? sourceReturn = null;
            foreach (var implementation in type.Implementations)
            {
                var row = new JsonObject { ["kind"] = implementation.Kind, ["releases"] = JsonNode.Parse(implementation.Releases.GetRawText()) };
                string current;
                OfflineAnalysisLogic.BlockDocument? document = null;
                if (implementation.Kind is "sclSource" or "plcDocument")
                {
                    row["files"] = new JsonArray(implementation.Files!.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray());
                    document = implementation.Kind == "sclSource" ? SclDocument(package, implementation, type.Kind)
                        : PlcDocument(package, implementation, type.Kind);
                    if (document == null) return "it needs exactly one source declaration of kind " + type.Kind + ".";
                    current = document.BlockName;
                    if (current.Length == 0) return "its source block has no name.";
                }
                else
                {
                    row["library"] = implementation.Library;
                    if (implementation.Kind == "globalLibrary")
                    {
                        row["typePath"] = implementation.TypePath;
                        row["versionRange"] = implementation.VersionRange;
                    }
                    else row["masterCopyPath"] = implementation.MasterCopyPath;
                    current = (implementation.TypePath ?? implementation.MasterCopyPath!).Split('/').Last();
                }
                draft.Implementations.Add(row);
                if (name != null && name != current) return "its implementations name different blocks (" + name + ", " + current + ").";
                name = current;
                if (document == null) continue;
                var pins = SourcePins(document, type.Kind);
                string? returns = Return(document);
                if (sourcePins != null && (!JsonNode.DeepEquals(sourcePins, pins) || sourceReturn != returns))
                    return "its implementations declare different interfaces.";
                if (draft.Document == null)
                {
                    draft.Document = document;
                    foreach (var reference in References(document))
                        if (!reference.Equals(current, StringComparison.OrdinalIgnoreCase)) draft.Direct.Add(reference);
                }
                sourcePins = pins;
                sourceReturn = returns;
            }
            draft.Name = name!;
            var declared = type.Interface;
            bool hasDeclared = PinSections.Any(s => (Declared(declared, s) ?? new List<InterfaceMember>()).Count != 0);
            bool returnDiffers = type.ReturnType != null && sourcePins != null && !SameType(type.ReturnType, sourceReturn ?? "Void");
            if (hasDeclared)
            {
                var differences = sourcePins == null ? new List<string>() : Differences(declared, type.Kind, draft.Document!);
                if (returnDiffers) differences.Add("return");
                if (differences.Count == 0)
                {
                    draft.InterfaceSource = "declared";
                    foreach (var section in PinSections)
                    {
                        var members = Declared(declared, section) ?? new List<InterfaceMember>();
                        if (members.Count == 0) continue;
                        draft.Interface[section] = new JsonArray(members.Select(m => (JsonNode)Pin(m.Name, m.Type,
                            Start(draft.Document, type.Kind, section, m.Name), m.Comment)).ToArray());
                    }
                }
                else
                {
                    draft.Warnings.Add("The declared interface differs from the source at " + string.Join(", ", differences)
                        + "; this card lists the source pins.");
                    draft.InterfaceSource = "source";
                    draft.Interface = sourcePins!;
                }
            }
            else if (sourcePins != null)
            {
                if (returnDiffers) draft.Warnings.Add("The declared interface differs from the source at return; this card lists the source pins.");
                draft.InterfaceSource = "source";
                draft.Interface = sourcePins;
            }
            string? returnType = sourcePins != null ? sourceReturn : type.ReturnType;
            if (returnType != null && !returnType.Equals("Void", StringComparison.OrdinalIgnoreCase)) draft.Interface["return"] = returnType;
            if (draft.InterfaceSource == "source" && type.CallContract != null)
            {
                string? missing = ContractPin(type.CallContract, draft.Interface);
                if (missing != null) return "call contract pin " + missing + " is not an in or inOut pin of the source.";
            }
            if (draft.Raw.TryGetProperty("simulation", out var simulation))
            {
                if (draft.InterfaceSource == "none") return "its simulation needs a declared interface or a source.";
                return LibrarySimulation.Check(simulation, PinNames(draft.Interface, "in"), PinNames(draft.Interface, "out"),
                    PinNames(draft.Interface, "inOut"));
            }
            return null;
        }

        private static OfflineAnalysisLogic.BlockDocument? SclDocument(StandardPackage package, LibraryPartTypesItemImplementationsItem implementation,
            string kind)
        {
            var candidates = implementation.Files!
                .SelectMany(file => GenerationScl.Declarations(package.ReadFile(file)).Select(d => (Declaration: d, File: file)))
                .Where(d => d.Declaration.Kind == kind).ToArray();
            if (candidates.Length != 1) return null;
            var document = OfflineAnalysisLogic.ParseText(candidates[0].Declaration.Content, candidates[0].File);
            return Matches(document, kind) ? document : null;
        }

        private static OfflineAnalysisLogic.BlockDocument? PlcDocument(StandardPackage package, LibraryPartTypesItemImplementationsItem implementation,
            string kind)
        {
            var names = new HashSet<string>(package.FileNames, StringComparer.Ordinal);
            var documents = new List<OfflineAnalysisLogic.BlockDocument>();
            foreach (var file in implementation.Files!)
            {
                string resources = file.Substring(0, file.Length - System.IO.Path.GetExtension(file).Length) + ".s7res";
                string? s7res = names.Contains(resources) ? Text(package.ReadFile(resources)) : null;
                var document = OfflineAnalysisLogic.ParseText(Text(package.ReadFile(file)), file, s7res);
                if (Matches(document, kind)) documents.Add(document);
            }
            return documents.Count == 1 ? documents[0] : null;
        }

        private static string Text(byte[] bytes) => new UTF8Encoding(false, true).GetString(bytes);

        private static bool Matches(OfflineAnalysisLogic.BlockDocument document, string kind) =>
            document.BlockType == (kind == "UDT" ? "PlcStruct" : kind);

        private static List<InterfaceMember>? Declared(LibraryPartTypesItemInterface declared, string section) => section switch
        {
            "in" => declared.In, "out" => declared.Out, "inOut" => declared.InOut, _ => declared.Static
        };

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

        private static string SectionOf(string section, string kind) => section switch
        {
            "in" => "Input", "out" => "Output", "inOut" => "InOut", _ => kind == "UDT" ? "None" : "Static"
        };

        private static IEnumerable<ParsedMember> Members(OfflineAnalysisLogic.BlockDocument document, string kind, string section) =>
            document.Members.Where(m => m.Section == SectionOf(section, kind) && TopLevel(m.Path));

        private static JsonObject SourcePins(OfflineAnalysisLogic.BlockDocument document, string kind)
        {
            var pins = new JsonObject();
            foreach (var section in kind == "UDT" ? new[] { "static" } : new[] { "in", "out", "inOut" })
            {
                var members = Members(document, kind, section).ToArray();
                if (members.Length != 0)
                    pins[section] = new JsonArray(members.Select(m => (JsonNode)Pin(Unquote(m.Path), m.Datatype, m.StartValue, null)).ToArray());
            }
            return pins;
        }

        private static string? Return(OfflineAnalysisLogic.BlockDocument document) =>
            document.Members.FirstOrDefault(m => m.Section == "Return")?.Datatype;

        private static JsonObject Pin(string name, string type, string? start, Dictionary<string, string>? comment)
        {
            var pin = new JsonObject { ["name"] = name, ["type"] = type };
            if (!string.IsNullOrEmpty(start)) pin["default"] = start;
            if (comment != null && comment.Count != 0)
                pin["comment"] = new JsonObject(comment.OrderBy(c => c.Key, StringComparer.Ordinal)
                    .Select(c => new KeyValuePair<string, JsonNode?>(c.Key, JsonValue.Create(c.Value))));
            return pin;
        }

        private static string? Start(OfflineAnalysisLogic.BlockDocument? document, string kind, string section, string name) => document == null ? null
            : Members(document, kind, section).FirstOrDefault(m => Unquote(m.Path).Equals(name, StringComparison.OrdinalIgnoreCase))?.StartValue;

        private static string Unquote(string path) => path.Length > 1 && path[0] == '"' && path[path.Length - 1] == '"'
            ? path.Substring(1, path.Length - 2).Replace("\"\"", "\"") : path;

        private static bool SameType(string first, string second) =>
            string.Equals(first.Trim().Trim('"'), second.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase);

        private static List<string> Differences(LibraryPartTypesItemInterface declared, string kind, OfflineAnalysisLogic.BlockDocument document)
        {
            var differences = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var section in PinSections)
            {
                var members = Declared(declared, section) ?? new List<InterfaceMember>();
                var source = Members(document, kind, section).ToDictionary(m => Unquote(m.Path), m => m.Datatype, StringComparer.OrdinalIgnoreCase);
                foreach (var member in members)
                    if (!source.TryGetValue(member.Name, out var type) || !SameType(type, member.Type)) differences.Add(member.Name);
                // Declared statics may be a subset of the source; parameter sections must match exactly.
                if (section == "static") continue;
                foreach (var name in source.Keys)
                    if (!members.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) differences.Add(name);
            }
            return differences.ToList();
        }

        private static IEnumerable<string> PinNames(JsonObject card, string section) => card[section] is JsonArray pins
            ? pins.Select(p => (string)p!["name"]!) : Enumerable.Empty<string>();

        private static string? ContractPin(LibraryPartCallContract contract, JsonObject card)
        {
            IEnumerable<string> Names(params string[] sections) => sections.SelectMany(s => PinNames(card, s));
            var inputs = new HashSet<string>(Names("in"), StringComparer.OrdinalIgnoreCase);
            var settable = new HashSet<string>(Names("in", "inOut"), StringComparer.OrdinalIgnoreCase);
            if (contract.Trigger != null && !inputs.Contains(contract.Trigger.Pin)) return contract.Trigger.Pin;
            foreach (var pin in (contract.MutuallyExclusivePins ?? new List<List<string>>()).SelectMany(g => g)
                .Concat((contract.RecommendedDefaults ?? new Dictionary<string, string>()).Keys))
                if (!settable.Contains(pin)) return pin;
            return null;
        }

        private static readonly Regex QuotedName = new Regex("\"([^\"]+)\"", RegexOptions.CultureInvariant);

        private static IEnumerable<string> References(OfflineAnalysisLogic.BlockDocument document)
        {
            foreach (var member in document.Members)
                foreach (Match match in QuotedName.Matches(member.Datatype)) yield return match.Groups[1].Value;
            foreach (var call in document.BlockCalls)
            {
                int colon = call.IndexOf(':');
                if (colon <= 0 || call.Substring(0, colon) is not ("Block" or "FB" or "FC")) continue;
                yield return call.Substring(colon + 1).Trim().Trim('"');
            }
        }

        private static JsonObject Card(StandardPackageManifest manifest, Draft draft, SortedSet<string> closure, SortedSet<string> unresolved)
        {
            var card = new JsonObject { ["ref"] = "lib:" + manifest.Id + "/" + draft.Name, ["package"] = manifest.Id, ["version"] = manifest.Version,
                ["typeId"] = draft.Type.Id, ["name"] = draft.Name, ["kind"] = draft.Type.Kind };
            if (!string.IsNullOrEmpty(draft.Document?.Language)) card["language"] = draft.Document!.Language;
            foreach (var field in new[] { "title", "description" })
                if (draft.Raw.TryGetProperty(field, out var value)) card[field] = JsonNode.Parse(value.GetRawText());
            card["implementations"] = draft.Implementations;
            card["interface"] = draft.Interface;
            card["interfaceSource"] = draft.InterfaceSource;
            if (closure.Count != 0) card["requires"] = new JsonArray(closure.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
            if (unresolved.Count != 0) card["unresolved"] = new JsonArray(unresolved.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
            if (draft.Raw.TryGetProperty("callContract", out var contract)) card["callContract"] = JsonNode.Parse(contract.GetRawText());
            foreach (var field in new[] { "simulation", "hardwareMatch" })
                if (draft.Raw.TryGetProperty(field, out var value)) card[field] = JsonNode.Parse(value.GetRawText());
            if (draft.Warnings.Count != 0) card["warnings"] = new JsonArray(draft.Warnings.Select(w => (JsonNode)JsonValue.Create(w)!).ToArray());
            return card;
        }
    }
}
