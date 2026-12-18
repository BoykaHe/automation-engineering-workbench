using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Logic.Generation;
using TiaMcp.Core.Protocol.Locations;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    // Import preflight: checks calls to enabled component-library blocks against their interface cards and call contracts.
    // Reads cards and exports only; values other than constant TRUE are not evaluated. Calls lists the same calls with their wired operands.
    internal sealed partial class PlcLibraryContractAnalyzer
    {
        private const string Pin = "library-contract-pin", Type = "library-contract-type", Trigger = "library-contract-trigger",
            Exclusive = "library-contract-exclusive", ObClass = "library-contract-ob";

        private sealed class CallPin
        {
            internal string Name = "", Direction = "", Section = "", Type = "";
            internal bool ConstTrue;
            internal int? Line;
            internal Operand Wired = Operand.Failed("notWired");
        }

        private sealed class CallSite
        {
            internal string File = "", Caller = "", Callee = "", PendingDb = "", Form = "";
            // The instance DB or the path of a multi-instance; empty for an FC.
            internal string InstanceName = "";
            internal bool LocalInstance;
            // Why the call cannot be used although it was found. Unnamed: nothing shows which block it calls.
            internal string Problem = "";
            internal bool Unnamed;
            // Under IF, CASE or a loop, or with a wired EN.
            internal bool Conditional;
            // The member of a global DB that holds the instance.
            internal string InstanceMember = "";
            internal int? Network, Line;
            internal bool Instance;
            internal List<CallPin> Pins = new List<CallPin>();
        }

        private readonly Dictionary<string, LibraryCard> cards = new Dictionary<string, LibraryCard>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> indexFailures = new List<string>(), ambiguity = new List<string>();
        private readonly Dictionary<string, string> blockTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> instanceDbs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<CallSite> sites = new List<CallSite>();
        private readonly List<string> noInterface = new List<string>();
        private int unresolved, outside;
        private bool untypedCalls, constantPins, pinsWithoutSection, sdGraphicalCalls, obClassGaps;
        private readonly SortedSet<string> unclassifiedObs = new SortedSet<string>(StringComparer.Ordinal);

        internal PlcLibraryContractAnalyzer(LibraryIndex index)
        {
            foreach (var issue in index.Issues.OfType<JsonObject>().OrderBy(i => (string?)i["package"], StringComparer.Ordinal)
                .ThenBy(i => (string?)i["version"] ?? "", StandardPackageStore.SemVerComparer))
            {
                string package = (string?)issue["package"] ?? "";
                indexFailures.Add(package == "*" ? "component libraries could not be read: " + (string?)issue["errors"]?[0]?["message"]
                    : "library " + package + "@" + (string?)issue["version"] + ": index failed");
            }
            foreach (var group in index.Cards.Where(c => (string?)c.Json["kind"] is "FB" or "FC")
                .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            {
                var packages = group.Select(c => c.PackageId).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                if (packages.Length > 1)
                {
                    ambiguous.Add(group.Key);
                    ambiguity.Add("ambiguous library block " + group.Key + ": " + string.Join(", ", packages));
                    continue;
                }
                cards[group.Key] = group.OrderByDescending(c => c.Version, StandardPackageStore.SemVerComparer).First();
            }
        }

        internal static LibraryIndex? LoadEnabled() => LoadEnabled(DataLocations.Current.Root, StandardPackageStore.Create);

        internal static LibraryIndex? LoadEnabled(string? dataRoot, Func<StandardPackageStore> store)
        {
            if (dataRoot == null || StandardPackageStore.LibrarySummary(Path.Combine(dataRoot, "standards")) == null) return null;
            try { return store().EnabledIndex(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException
                || ex is GenerationValidationException || ex is System.Text.Json.JsonException || ex is InvalidDataException)
            {
                var issue = new JsonObject { ["package"] = "*", ["version"] = "",
                    ["errors"] = new JsonArray(new JsonObject { ["message"] = ex.Message }) };
                return new LibraryIndex { Issues = new JsonArray(issue) };
            }
        }

        internal void Collect(string file, BlockDocument doc, XDocument? xml)
        {
            if (!blockTypes.ContainsKey(doc.BlockName)) { blockTypes[doc.BlockName] = doc.BlockType; members[doc.BlockName] = doc.Members; }
            string instanceOf = doc.BlockType == "InstanceDB" && doc.Attributes.TryGetValue("InstanceOfName", out var fb) ? fb
                : doc.BlockType == "GlobalDB" ? doc.InstanceOf : "";
            instanceOf = TypeName(instanceOf);
            if (instanceOf.Length != 0 && !instanceDbs.ContainsKey(doc.BlockName)) instanceDbs[doc.BlockName] = instanceOf;
            if (xml != null) CollectXml(doc, xml);
            else CollectText(doc);
        }

        private static string TypeName(string type)
        {
            type = type.Trim();
            if (type.StartsWith("_.", StringComparison.Ordinal)) type = type.Substring(2);
            return type.Trim('"');
        }

        private void CollectXml(BlockDocument doc, XDocument xml)
        {
            var block = SimaticBlock(xml.Root!);
            if (block == null) return;
            int network = 0;
            var conditional = ConditionalCalls(block);
            int before = handled;
            foreach (var unit in block.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit"))
            {
                network++;
                foreach (var info in unit.Descendants().Where(e => e.Name.LocalName == "CallInfo"))
                {
                    bool scl = info.Ancestors().Any(e => e.Name.LocalName == "StructuredText");
                    bool graphical = !scl && info.Ancestors().Any(e => e.Name.LocalName == "FlgNet");
                    handled++;
                    var call = ReadCall(info);
                    var site = new CallSite { File = doc.SourcePath, Caller = doc.BlockName, Network = network, Form = scl ? "sclXml" : "graphical" };
                    var instance = Child(info, "Instance");
                    var instancePath = instance == null ? Array.Empty<PathPart>() : PathPart.Of(instance);
                    site.InstanceName = PathPart.Text(instancePath);
                    if (instancePath.Any(part => part.Index == PathPart.Any)) site.Problem = "variableInstance";
                    if (!scl && !graphical) site.Problem = "unreadLanguage";
                    site.Conditional = conditional.Contains(info) || graphical && EnabledBySignal(info);
                    site.LocalInstance = instance != null && (string?)instance.Attribute("Scope") != "GlobalVariable";
                    if (call.Callee.Length != 0) { site.Callee = call.Callee; called.Add(call.Callee); }
                    else if (call.InstancePath?.Length > 0 && !call.LocalInstance) { site.PendingDb = call.InstancePath!; site.Instance = true; }
                    else
                    {
                        // Only an FB call through #inst with no type is an instance miss; other unnamed calls cannot reach a card.
                        if (call.LocalInstance && (scl || graphical)) unresolved++;
                        site.Unnamed = true;
                        site.Problem = "unresolvedInstance";
                        sites.Add(site);
                        continue;
                    }
                    if (scl) SclPins(info, site);
                    else if (graphical) GraphicalPins(info, site);
                    sites.Add(site);
                }
            }
            CompareCalls(doc, block.Descendants().Count(e => e.Name.LocalName == "CallInfo"), handled - before);
        }

        private static void SclPins(XElement info, CallSite site)
        {
            foreach (var parameter in info.Elements().Where(e => e.Name.LocalName == "Parameter"))
            {
                string name = (string?)parameter.Attribute("Name") ?? "";
                if (Ignored(name)) continue;
                var tokenElement = parameter.Elements().FirstOrDefault(e => e.Name.LocalName == "Token");
                string token = (string?)tokenElement?.Attribute("Text") ?? "";
                // Only a value that is exactly one TRUE literal counts; TRUE AND #x is an expression.
                var value = tokenElement?.ElementsAfterSelf()
                    .Where(e => e.Name.LocalName is not ("Blank" or "NewLine" or "LineComment" or "Comment")).ToArray();
                site.Pins.Add(new CallPin { Name = name, Direction = token == ":=" ? "in" : token == "=>" ? "out" : "",
                    ConstTrue = value?.Length == 1 && value[0].Name.LocalName == "Access" && IsTrue(value[0]), Wired = SclOperand(value) });
            }
        }

        private void GraphicalPins(XElement info, CallSite site)
        {
            var call = info.Parent;
            var net = info.Ancestors().First(e => e.Name.LocalName == "FlgNet");
            string uid = (string?)call?.Attribute("UId") ?? "";
            var parts = net.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts");
            var wires = net.Elements().FirstOrDefault(e => e.Name.LocalName == "Wires")?.Elements().ToArray() ?? Array.Empty<XElement>();
            foreach (var parameter in info.Elements().Where(e => e.Name.LocalName == "Parameter"))
            {
                string name = (string?)parameter.Attribute("Name") ?? "";
                if (Ignored(name)) continue;
                var pin = new CallPin { Name = name, Section = (string?)parameter.Attribute("Section") ?? "",
                    Type = (string?)parameter.Attribute("Type") ?? "" };
                if (pin.Section.Length == 0) pinsWithoutSection = true;
                // A negated pin receives FALSE from a TRUE source.
                bool negated = call?.Elements().Any(e => e.Name.LocalName == "Negated" && (string?)e.Attribute("Name") == name) == true;
                foreach (var wire in wires.Where(w => !negated && w.Elements().Any(c => c.Name.LocalName == "NameCon"
                    && (string?)c.Attribute("UId") == uid && (string?)c.Attribute("Name") == name)))
                    foreach (var source in wire.Elements())
                        if (source.Name.LocalName == "Powerrail") pin.ConstTrue = true;
                        else if (source.Name.LocalName == "IdentCon" && parts != null)
                            pin.ConstTrue |= IsTrue(parts.Elements().FirstOrDefault(a => a.Name.LocalName == "Access"
                                && (string?)a.Attribute("UId") == (string?)source.Attribute("UId")));
                pin.Wired = negated ? Operand.Failed("negated") : GraphicalOperand(uid, name, parts, wires);
                site.Pins.Add(pin);
            }
        }

        private static bool Ignored(string name) => name.Length == 0 || name.Equals("EN", StringComparison.OrdinalIgnoreCase)
            || name.Equals("ENO", StringComparison.OrdinalIgnoreCase);

        private static bool IsTrue(XElement? access)
        {
            if (access == null) return false;
            string scope = (string?)access.Attribute("Scope") ?? "";
            string value = access.Elements().FirstOrDefault(e => e.Name.LocalName == "Constant")?.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "ConstantValue")?.Value.Trim() ?? "";
            return scope == "LiteralConstant" ? value.Equals("TRUE", StringComparison.OrdinalIgnoreCase)
                : scope == "TypedConstant" && value.Equals("Bool#TRUE", StringComparison.OrdinalIgnoreCase);
        }

        private void CollectText(BlockDocument doc)
        {
            if (doc.Format == "S7DCL" && doc.Networks.Any(n => !n.Language.Equals("SCL", StringComparison.OrdinalIgnoreCase)
                    && n.Language.Length != 0 && HasCallToken(PlcSemanticHazardAnalyzer.Tokens(n, out _, new HashSet<string>()))))
                sdGraphicalCalls = true;
            int before = handled, depth = 0;
            foreach (var network in doc.Networks)
            {
                bool scl = network.Language.Equals("SCL", StringComparison.OrdinalIgnoreCase);
                var tokens = PlcSemanticHazardAnalyzer.Tokens(network, out _, new HashSet<string>());
                for (int i = 0; i < tokens.Count; i++)
                {
                    if (tokens[i].Name && (ControlStart.Contains(tokens[i].Text) || JumpStatement.Contains(tokens[i].Text)
                        || !scl && JumpPart.IsMatch(tokens[i].Text))) depth++;
                    else if (tokens[i].Name && ControlEnd.Contains(tokens[i].Text)) depth--;
                    if (!tokens[i].Is("(") || PathPart.Before(tokens, i) is not { } found) continue;
                    var site = TextSite(doc, tokens[found.Start], found.Path, scl);
                    if (site == null) continue;
                    site.Conditional = depth > 0;
                    if (scl) TextPins(tokens, i, site);
                    else if (site.Problem.Length == 0) { site.Form = "sdGraphical"; site.Problem = "sdGraphicalCall"; }
                    sites.Add(site);
                }
            }
            CompareCalls(doc, CallLikePlaces(doc), handled - before);
        }

        private static bool HasCallToken(List<PlcSemanticHazardAnalyzer.Token> tokens)
        {
            for (int i = 0; i + 1 < tokens.Count; i++)
                if (tokens[i].Name && tokens[i + 1].Is("(")) return true;
            return false;
        }

        private static void TextPins(List<PlcSemanticHazardAnalyzer.Token> tokens, int open, CallSite site)
        {
            int depth = 0;
            for (int i = open; i < tokens.Count; i++)
            {
                if (tokens[i].Is("(")) depth++;
                else if (tokens[i].Is(")") && --depth == 0) return;
                if (depth != 1 || !tokens[i].Name || i + 1 >= tokens.Count || !(tokens[i - 1].Is("(") || tokens[i - 1].Is(","))) continue;
                string direction = tokens[i + 1].Is(":=") ? "in"
                    : tokens[i + 1].Is("=") && i + 2 < tokens.Count && tokens[i + 2].Is(">") ? "out" : "";
                if (direction.Length == 0) continue;
                int value = i + (direction == "in" ? 2 : 3);
                bool constTrue = direction == "in" && value + 1 < tokens.Count && tokens[value].Is("TRUE")
                    && (tokens[value + 1].Is(",") || tokens[value + 1].Is(")"));
                string name = tokens[i].Text.Trim('"');
                if (!Ignored(name)) site.Pins.Add(new CallPin { Name = name, Direction = direction, ConstTrue = constTrue, Line = tokens[i].Line,
                    Wired = TextOperand(tokens, value) });
            }
        }

        internal IEnumerable<JsonObject> Finish(PlcOfflineReferences.ReferenceIndex index)
        {
            var rows = new List<JsonObject>();
            var obCalls = new List<(CallSite Site, LibraryCard Card)>();
            var obPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var site in sites)
            {
                // Calls without a name were counted when they were read; the pins of .s7dcl LAD and FBD calls are not read.
                if (site.Unnamed || site.Form == "sdGraphical" || !ResolveCallee(site, out _) || site.Problem == "unreadLanguage") continue;
                if (!cards.TryGetValue(site.Callee, out var card)) continue;
                if (site.Form != "graphical") untypedCalls = true;
                var contract = card.Json["callContract"] as JsonObject;
                if (contract?["trigger"] != null || contract?["mutuallyExclusivePins"] != null) constantPins = true;
                Check(site, card, contract, rows);
                if (contract?["requiredObClasses"] is JsonArray && obPairs.Add(site.Caller + "\n" + card.Reference)) obCalls.Add((site, card));
            }
            if (obCalls.Count > 0) rows.AddRange(ObClasses(index, obCalls));
            return rows;
        }

        // Names the called block of a call through an instance DB. reason: why it is not known; empty when it is no call of a block.
        private bool ResolveCallee(CallSite site, out string reason)
        {
            reason = "";
            if (site.Callee.Length != 0) return true;
            blockTypes.TryGetValue(site.PendingDb, out var type);
            if (site.InstanceMember.Length != 0) return ResolveMember(site, type, out reason);
            if (instanceDbs.TryGetValue(site.PendingDb, out var fb)) { site.Callee = fb; return true; }
            if (type == null && (cards.TryGetValue(site.PendingDb, out var card) && (string?)card.Json["kind"] == "FC" || ambiguous.Contains(site.PendingDb)))
            {
                site.Callee = site.PendingDb;
                site.InstanceName = "";
                return true;
            }
            if (type is not (null or "GlobalDB" or "InstanceDB")) return false;
            bool missing = type != null || site.Instance || DbShaped(site.PendingDb);
            if (missing) unresolved++;
            else if (site.Form == "bare") return false;
            else outside++;
            reason = missing ? "missingExport" : "unknownCallee";
            return false;
        }

        // "Io".Motor(...): the instance is a member of a global DB, or of the FB of an instance DB.
        private bool ResolveMember(CallSite site, string? type, out string reason)
        {
            string owner = instanceDbs.TryGetValue(site.PendingDb, out var fb) ? fb : site.PendingDb;
            unresolved++;
            reason = type == null || !members.ContainsKey(owner) ? "missingExport" : "unresolvedInstance";
            string datatype = members.TryGetValue(owner, out var list) ? TypeName(MemberType(list, site.InstanceMember)) : "";
            if (datatype.Length == 0) return false;
            unresolved--;
            reason = "";
            site.Callee = datatype;
            return true;
        }

        // Instance DB naming: DB_x, DB12, IDB_x, x_DB, x_IDB.
        private static bool DbShaped(string name) =>
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^(I?DB(_|\d|$)|.*_I?DB$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private void Check(CallSite site, LibraryCard card, JsonObject? contract, List<JsonObject> rows)
        {
            string prefix = "Call to " + card.Reference + " (" + card.Version + "): ";
            var pins = card.Json["interface"] as JsonObject ?? new JsonObject();
            bool typed = (string?)card.Json["interfaceSource"] != "none";
            if (!typed && !noInterface.Contains(card.Reference)) noInterface.Add(card.Reference);
            if (typed)
                foreach (var pin in site.Pins)
                {
                    if (pin.Section == "Return")
                    {
                        string declared = (string?)pins["return"] ?? "";
                        if (pin.Type.Length != 0 && declared.Length != 0 && !SameType(pin.Type, declared))
                            rows.Add(Row(site, Type, "error", pin.Name, prefix + "return value has type " + pin.Type + "; the card lists "
                                + declared + ".", pin.Line));
                        continue;
                    }
                    var (section, cardPin) = Find(pins, pin.Name);
                    if (cardPin == null)
                    {
                        rows.Add(Row(site, Pin, "error", pin.Name, prefix + "pin \"" + pin.Name + "\" is not on the card.", pin.Line));
                        continue;
                    }
                    string expected = section == "in" ? "Input" : section == "out" ? "Output" : "InOut";
                    if (site.Form == "graphical" ? pin.Section.Length != 0 && !pin.Section.Equals(expected, StringComparison.OrdinalIgnoreCase)
                            : (pin.Direction == "in" && section == "out") || (pin.Direction == "out" && section != "out"))
                    {
                        string used = site.Form == "graphical" ? "wired as " + pin.Section : pin.Direction == "in" ? "assigned with :=" : "read with =>";
                        rows.Add(Row(site, Pin, "error", pin.Name, prefix + "pin \"" + pin.Name + "\" is " + used
                            + "; the card lists it under " + section + ".", pin.Line));
                    }
                    string cardType = (string?)cardPin["type"] ?? "";
                    if (site.Form == "graphical" && pin.Type.Length != 0 && cardType.Length != 0 && !SameType(pin.Type, cardType))
                        rows.Add(Row(site, Type, "error", pin.Name, prefix + "pin \"" + pin.Name + "\" has type " + pin.Type + "; the card lists "
                            + cardType + ".", pin.Line));
                }
            if (contract?["trigger"] is JsonObject trigger && (string?)trigger["kind"] is "risingEdge" or "fallingEdge")
            {
                string name = (string?)trigger["pin"] ?? "";
                var pin = site.Pins.FirstOrDefault(p => p.ConstTrue && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (pin != null)
                    rows.Add(Row(site, Trigger, "error", pin.Name, prefix + "pin \"" + pin.Name + "\" is held at constant TRUE, but the block acts on its "
                        + ((string?)trigger["kind"] == "risingEdge" ? "rising" : "falling") + " edge.", pin.Line));
            }
            if (contract?["mutuallyExclusivePins"] is JsonArray groups)
                foreach (var group in groups.OfType<JsonArray>())
                {
                    var held = group.Select(n => (string?)n ?? "")
                        .Where(n => site.Pins.Any(p => p.ConstTrue && p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToArray();
                    if (held.Length > 1)
                        rows.Add(Row(site, Exclusive, "error", string.Join(",", held), prefix + "pins " + string.Join(", ", held)
                            + " are all held at constant TRUE; the card marks them as mutually exclusive.", site.Line));
                }
        }

        private static (string Section, JsonObject? Pin) Find(JsonObject pins, string name)
        {
            foreach (string section in new[] { "in", "out", "inOut" })
                if (pins[section] is JsonArray list && list.OfType<JsonObject>()
                        .FirstOrDefault(p => ((string?)p["name"] ?? "").Equals(name, StringComparison.OrdinalIgnoreCase)) is { } pin)
                    return (section, pin);
            return ("", null);
        }

        private static bool SameType(string first, string second)
        {
            static string Clean(string value) => new string(value.Where(c => c != '"' && !char.IsWhiteSpace(c)).ToArray());
            return Clean(first).Equals(Clean(second), StringComparison.OrdinalIgnoreCase);
        }

        private IEnumerable<JsonObject> ObClasses(PlcOfflineReferences.ReferenceIndex index, List<(CallSite Site, LibraryCard Card)> calls)
        {
            var names = index.ByName();
            var adjacency = PlcOfflineReferences.Adjacency(PlcOfflineReferences.CallEdges(index.Entries, names));
            var obs = index.Entries.Where(e => e.Kind == "SW.Blocks.OB").ToArray();
            foreach (var ob in obs.Where(o => o.SecondaryType.Length == 0)) unclassifiedObs.Add(ob.Name);
            var reach = obs.Where(o => o.SecondaryType.Length != 0)
                .Select(o => (Ob: o, Blocks: PlcOfflineReferences.Reachable(adjacency, new[] { o.Id }))).ToArray();
            foreach (var (site, card) in calls)
            {
                if (!names.TryGetValue(site.Caller, out var entries) || entries.Length != 1) { obClassGaps = true; continue; }
                var roots = reach.Where(r => r.Blocks.Contains(entries[0].Id)).Select(r => r.Ob).ToArray();
                if (roots.Length == 0) { obClassGaps = true; continue; }
                var required = card.Json["callContract"]!["requiredObClasses"]!.AsArray().Select(n => (string?)n ?? "").ToArray();
                var wrong = roots.Where(o => !required.Contains(o.SecondaryType, StringComparer.OrdinalIgnoreCase))
                    .OrderBy(o => o.Name, StringComparer.Ordinal).ToArray();
                if (wrong.Length == 0) continue;
                yield return Row(site, ObClass, "warning", card.Reference, "Call to " + card.Reference + " (" + card.Version + ") from " + site.Caller
                    + " runs in " + string.Join(", ", wrong.Select(o => o.Name + " (" + o.SecondaryType + ")")) + "; the card requires "
                    + string.Join(", ", required) + ".", site.Line);
            }
        }

        private static JsonObject Row(CallSite site, string rule, string severity, string symbol, string message, int? line)
        {
            var row = new JsonObject { ["file"] = site.File, ["rule"] = rule, ["severity"] = severity, ["message"] = message,
                ["blockName"] = site.Caller, ["symbol"] = symbol };
            if (site.Network.HasValue) row["network"] = site.Network.Value;
            else if ((line ?? site.Line).HasValue) row["line"] = (line ?? site.Line)!.Value;
            return row;
        }

        // Call after Finish.
        internal JsonArray NotRun()
        {
            var notRun = new List<string>(indexFailures);
            notRun.AddRange(ambiguity);
            notRun.AddRange(noInterface.Select(r => "card " + r + " has no interface"));
            if (unresolved > 0) notRun.Add(unresolved + " calls with an unresolved instance");
            if (outside > 0) notRun.Add(outside + " text calls to blocks not in the directory");
            notRun.AddRange(callDifferences);
            if (sdGraphicalCalls) notRun.Add("calls in .s7dcl LAD/FBD networks");
            if (untypedCalls) notRun.Add("pin types of SCL and text calls");
            if (pinsWithoutSection) notRun.Add("graphical pins without Section");
            if (constantPins) notRun.Add("values other than constant TRUE");
            if (obClassGaps) notRun.Add("OB classes: .scl sources and callers not in the call graph");
            if (unclassifiedObs.Count > 0) notRun.Add("OB without SecondaryType: " + string.Join(", ", unclassifiedObs));
            return new JsonArray(notRun.Distinct(StringComparer.Ordinal).Select(t => (JsonNode)JsonValue.Create(t)!).ToArray());
        }
    }
}
