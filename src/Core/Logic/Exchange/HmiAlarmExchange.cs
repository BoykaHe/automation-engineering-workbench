using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Core.Security;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.Logic.Exchange
{
    // A table of the Bool signals in PLC exports, in which the user marks those that become WinCC Unified discrete alarms.
    // The exports cannot tell an alarm from a status bit, and they do not know the HMI tags, so neither is guessed.
    internal static class HmiAlarmExchange
    {
        internal const string Kind = "hmiDiscreteAlarms", Sheet = "HmiDiscreteAlarms", AlarmTool = "ManageUnifiedEngineeringObject";
        internal const int MaximumPage = 50;
        private static readonly string[] Leading =
            { "Create", "AlarmName", "PlcSymbol", "DataType", "TriggerTag", "TriggerBit", "AlarmClass", "Priority" };
        private static readonly string[] Trailing = { "Note", "File", "Fingerprint" };
        private static readonly Regex TextColumn = new Regex(@"^EventText\[(.+)\]$", RegexOptions.CultureInvariant);

        private sealed class Bit
        {
            internal string Symbol = "", Name = "", Note = "", Fingerprint = "";
            internal Dictionary<string, string> Texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class Source
        {
            internal string File = "", Name = "", Content = "";
            internal bool TagTable, Safety;
            internal XElement[] Members = Array.Empty<XElement>();
            internal HashSet<string> Cultures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsBool(string type) => type.Equals("Bool", StringComparison.OrdinalIgnoreCase);
        private static string Type(XElement member) => ((string?)member.Attribute("Datatype") ?? "").Trim();
        private static string Name(XElement member) => (string?)member.Attribute("Name") ?? "";
        private static IEnumerable<XElement> Members(XElement owner) => owner.Elements().Where(e => e.Name.LocalName == "Member");

        private static Dictionary<string, string> Comment(XElement? owner)
        {
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var text in owner?.Elements().Where(e => e.Name.LocalName == "Comment").Elements()
                .Where(e => e.Name.LocalName == "MultiLanguageText" && e.Value.Trim().Length != 0) ?? Enumerable.Empty<XElement>())
                texts[(string?)text.Attribute("Lang") ?? ""] = text.Value;
            return texts;
        }

        private static bool Informative(XElement owner)
            => owner.Elements().Any(e => e.Name.LocalName == "Comment" && ((string?)e.Attribute("Informative") ?? "").Trim() is "true" or "1");

        // Null when the export does not state it; TIA leaves out the default, which is true.
        private static bool? Accessible(XElement member)
        {
            string? value = member.Elements().Where(e => e.Name.LocalName == "AttributeList").Elements()
                .FirstOrDefault(e => (string?)e.Attribute("Name") == "ExternalAccessible")?.Value.Trim();
            return value == null ? null : !value.Equals("false", StringComparison.OrdinalIgnoreCase);
        }

        private static XElement[] Interface(XElement block) => PlcDocumentEditing.Child(block, "AttributeList").Elements()
            .Where(e => e.Name.LocalName == "Interface").Elements().Where(e => e.Name.LocalName == "Sections").Elements()
            .Where(e => e.Name.LocalName == "Section").SelectMany(Members).ToArray();

        // Program_Alarm calls and instances, and ProDiag supervisions.
        private static bool HasControllerAlarm(XElement block)
            => PlcDocumentEditing.Value(PlcDocumentEditing.Child(block, "AttributeList"), "ProgrammingLanguage")
                    .StartsWith("ProDiag", StringComparison.OrdinalIgnoreCase)
                || block.Descendants().Any(e => e.Name.LocalName is "BlockTypeSupervision" or "BlockInstSupervision"
                    || ((string?)e.Attribute("Name") ?? "").Equals("Program_Alarm", StringComparison.OrdinalIgnoreCase)
                    || ((string?)e.Attribute("Datatype") ?? "").Equals("Program_Alarm", StringComparison.OrdinalIgnoreCase));

        // Everything the exports below one directory say about Bool signals. selected limits the report and the sources, never the UDT search.
        private sealed class Exports
        {
            internal readonly List<Source> Sources = new List<Source>();
            internal readonly PlcCommentExchange.Skips Skips = new PlcCommentExchange.Skips();
            internal readonly JsonArray NotRead = new JsonArray();
            internal readonly SortedSet<string> ControllerAlarms = new SortedSet<string>(StringComparer.Ordinal);
            internal readonly SortedSet<string> MissingTypes = new SortedSet<string>(StringComparer.Ordinal);
            internal readonly SortedDictionary<string, int> ElementComments = new SortedDictionary<string, int>(StringComparer.Ordinal);
            internal bool Limited;
            // Null for a type that was exported more than once.
            private readonly Dictionary<string, (XElement[] Members, string Content, HashSet<string> Cultures)?> types =
                new Dictionary<string, (XElement[], string, HashSet<string>)?>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, long> typeCounts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<XElement, long> memberCounts = new Dictionary<XElement, long>();
            private readonly Dictionary<XElement, Dictionary<string, XElement>> elements = new Dictionary<XElement, Dictionary<string, XElement>>();
            private readonly HashSet<XElement> readElements = new HashSet<XElement>();
            // Skipped objects and members that hold, or can hold, global Bool signals.
            internal int LeftOut;
            private readonly Dictionary<string, XElement[]> functionBlocks = new Dictionary<string, XElement[]>(StringComparer.OrdinalIgnoreCase);
            // Data blocks without rows. Whether they hold a Bool is known only after all types have been read.
            private readonly List<(string Kind, string Name, XElement[] Members)> otherDataBlocks = new List<(string, string, XElement[])>();

            internal Exports(string directory, Func<string, bool> selected)
            {
                var root = new DirectoryInfo(directory);
                int prefix = root.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1;
                string Relative(string path) => path.Length < prefix ? "." : path.Substring(prefix).Replace('\\', '/');
                void Unreadable(string path, string reason) => NotRead.Add(new JsonObject { ["name"] = Relative(path), ["reason"] = reason });
                void Limit() { Limited = true; Unreadable(root.FullName, "search limit"); }
                var exported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long bytes = 0;
                foreach (string path in PlcCommentExchange.ExportFiles(root, Limit, Unreadable))
                {
                    void Skip(string reason, string name) { if (selected(path)) Skips.Add(reason, name); }
                    try
                    {
                        bytes += new FileInfo(path).Length;
                        if (bytes > DataBlockLayoutFiles.MaximumBytes) { if (!Limited) Limit(); break; }
                        if (PlcCommentExchange.SdText(path))
                        {
                            // The reader of SIMATIC SD text does not separate the languages in .s7res.
                            var text = OfflineAnalysisLogic.ParseFile(path, null, readResources: false);
                            if (exported.Contains(text.BlockName)) continue;
                            Skip("SIMATIC SD text only: export this object as SimaticML XML", text.BlockName + " (" + Relative(path) + ")");
                            if (selected(path) && text.BlockType is not ("FB" or "FC" or "OB" or "PlcStruct")) LeftOut++;
                            continue;
                        }
                        Read(PlcCommentExchange.Load(path), Relative(path), selected(path), exported, Skip);
                    }
                    catch (Exception error) when (PlcCommentExchange.UnreadableFile(error)) { Unreadable(path, error.Message); }
                }
                foreach (var (kind, name, members) in otherDataBlocks)
                {
                    bool holds = members.Length == 0 || HoldsBool(members, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    Skips.Add(kind + (holds ? " that holds or can hold Bool signals: they are not in the table, which lists only global DBs and PLC tag tables"
                        : " without a Bool signal"), name);
                    if (holds) LeftOut++;
                }
                foreach (var twice in Sources.GroupBy(source => (source.TagTable, source.Name.ToUpperInvariant())).Where(group => group.Count() > 1).ToArray())
                    foreach (var source in twice)
                    {
                        Skips.Add("exported more than once: keep only the current export", source.Name + " (" + source.File + ")");
                        Sources.Remove(source);
                        LeftOut++;
                    }
            }

            private void Read(XDocument document, string file, bool selected, HashSet<string> exported, Action<string, string> skip)
            {
                if (document.Root?.Name.LocalName != "Document") throw new ArgumentException("One SimaticML Document is required.");
                var objects = document.Root.Elements().Where(e => e.Name.LocalName is not ("Engineering" or "DocumentInfo")).ToArray();
                if (objects.Length != 1) throw new ArgumentException("Exactly one exported object per file is required.");
                var item = objects[0];
                string type = item.Name.LocalName, name = PlcDocumentEditing.Value(PlcDocumentEditing.Child(item, "AttributeList"), "Name");
                if (name.Length == 0) throw new ArgumentException("The exported object has no name.");
                exported.Add(name);
                if (selected && type.StartsWith("SW.Blocks.", StringComparison.Ordinal) && HasControllerAlarm(item)) ControllerAlarms.Add(name);
                if (type == "SW.Types.PlcStruct")
                {
                    if (types.ContainsKey(name)) types[name] = null;
                    else types.Add(name, (Interface(item), PlcDocumentEditing.Canonical(document), PlcDocumentEditing.Cultures(document)));
                }
                else if (type is "SW.Blocks.GlobalDB" or "SW.Tags.PlcTagTable")
                {
                    if (!selected) return;
                    bool table = type == "SW.Tags.PlcTagTable";
                    var members = table ? Tags(item) : Interface(item);
                    Sources.Add(new Source { File = file, Name = name, TagTable = table, Members = members,
                        Safety = PlcDocumentEditing.Value(PlcDocumentEditing.Child(item, "AttributeList"), "ProgrammingLanguage")
                            .StartsWith("F_", StringComparison.OrdinalIgnoreCase),
                        Cultures = PlcDocumentEditing.Cultures(document),
                        Content = table ? string.Join("\n", members.Select(e => e.ToString(SaveOptions.DisableFormatting)))
                            : PlcDocumentEditing.Canonical(document) });
                }
                else if (type.EndsWith("DB", StringComparison.Ordinal))
                {
                    if (!selected) return;
                    var members = Interface(item);
                    string elementType = PlcDocumentEditing.Value(PlcDocumentEditing.Child(item, "AttributeList"), "ArrayDataType");
                    if (elementType.Length != 0)
                        members = members.Append(new XElement("Member", new XAttribute("Name", name), new XAttribute("Datatype", elementType))).ToArray();
                    otherDataBlocks.Add((PlcDocumentEditing.IsInstanceDb(item) ? "instance DB" : "other data block", name, members));
                }
                else
                {
                    if (type == "SW.Blocks.FB") functionBlocks[name] = Interface(item);
                    skip("other object: only global DBs and PLC tag tables are listed", name);
                }
            }

            // True also for a type whose content the exports do not show.
            private bool HoldsBool(IEnumerable<XElement> members, HashSet<string> seen) => members.Any(member =>
            {
                string type = Type(member);
                for (var array = DataBlockLayoutExchange.ArrayType.Match(type); array.Success; array = DataBlockLayoutExchange.ArrayType.Match(type))
                    type = array.Groups[2].Value.Trim();
                if (IsBool(type)) return true;
                var expanded = Members(member).Concat(member.Elements().Where(e => e.Name.LocalName == "Sections").Elements().SelectMany(Members)).ToArray();
                if (expanded.Length != 0) return HoldsBool(expanded, seen);
                // Only system types carry a version.
                if (UdtName(type) is not { } name) return member.Attribute("Version") != null;
                if (!seen.Add(name)) return false;
                if (types.TryGetValue(name, out var udt)) return udt == null || HoldsBool(udt.Value.Members, seen);
                return !functionBlocks.TryGetValue(name, out var block) || HoldsBool(block, seen);
            });

            // A tag in the shape of a DB member, so that tags and members with a PLC data type are read alike.
            private static XElement[] Tags(XElement table) => table.Elements().Where(e => e.Name.LocalName == "ObjectList").Elements()
                .Where(e => e.Name.LocalName == "SW.Tags.PlcTag").Select(tag =>
                {
                    var attributes = PlcDocumentEditing.Child(tag, "AttributeList");
                    return new XElement("Member", new XAttribute("Name", PlcDocumentEditing.Value(attributes, "Name")),
                        new XAttribute("Datatype", PlcDocumentEditing.Value(attributes, "DataTypeName")),
                        new XAttribute("Address", PlcDocumentEditing.Value(attributes, "LogicalAddress")),
                        new XElement("AttributeList", attributes.Elements().Where(e => e.Name.LocalName == "ExternalAccessible")
                            .Select(e => new XElement("BooleanAttribute", new XAttribute("Name", "ExternalAccessible"), e.Value))),
                        new XElement("Comment", PlcCommentExchange.Texts(tag, "Comment").OrderBy(text => text.Key, StringComparer.Ordinal)
                            .Select(text => new XElement("MultiLanguageText", new XAttribute("Lang", text.Key), text.Value))));
                }).ToArray();

            private static string? UdtName(string type) => type.Length > 2 && type[0] == '"' ? PlcCommentExchange.QuotedTypes(type).FirstOrDefault() : null;

            private static int[][]? Bounds(Match array)
            {
                var bounds = array.Groups[1].Value.Split(',').Select(dimension =>
                {
                    var range = DataBlockLayoutExchange.Range.Match(dimension);
                    return range.Success && int.TryParse(range.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int first)
                        && int.TryParse(range.Groups[2].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int last) && last >= first
                        ? new[] { first, last } : null;
                }).ToArray();
                return bounds.Any(bound => bound == null) ? null : bounds!;
            }

            // Counting first keeps large arrays without a Bool, and tables beyond the row limit, from being expanded.
            private long Count(XElement member, string type, string path, HashSet<string> active)
            {
                if (IsBool(type)) return 1;
                var array = DataBlockLayoutExchange.ArrayType.Match(type);
                if (array.Success)
                {
                    long count = Count(member, array.Groups[2].Value.Trim(), path, active);
                    if (count == 0) return 0;
                    var bounds = Bounds(array);
                    if (bounds == null)
                    {
                        Skips.Add("array bounds that are not numbers: its elements are not listed", path);
                        LeftOut++;
                        return 0;
                    }
                    foreach (var bound in bounds) count = Math.Min(count * ((long)bound[1] - bound[0] + 1), int.MaxValue);
                    return count;
                }
                if (type.Equals("Struct", StringComparison.OrdinalIgnoreCase)) return Members(member).Sum(child => Count(child, path, active));
                if (UdtName(type) is not { } udt)
                {
                    if (member.Descendants().Any(e => e.Name.LocalName == "Member" && IsBool(Type(e))))
                    {
                        Skips.Add("system data type or instance: its Bool members are not listed", path + " (" + type + ")");
                        LeftOut++;
                    }
                    return 0;
                }
                if (typeCounts.TryGetValue(udt, out long known)) return known;
                if (!types.TryGetValue(udt, out var definition)) { MissingTypes.Add(udt); return 0; }
                if (definition == null) throw new ArgumentException("The PLC data type " + udt + " is exported more than once. Keep only the current export.");
                if (!active.Add(udt)) throw new ArgumentException("The PLC data type " + udt + " contains itself.");
                long total = definition.Value.Members.Sum(child => Count(child, DataBlockLayoutExchange.Quote(udt), active));
                active.Remove(udt);
                return typeCounts[udt] = total;
            }

            private long Count(XElement member, string owner, HashSet<string> active)
                => memberCounts[member] = Count(member, Type(member), owner + (owner.Length == 0 ? DataBlockLayoutExchange.Quote(Name(member))
                    : "." + DataBlockLayoutExchange.SymbolSegment(Name(member))), active);

            // Null when the source has more signals than a table can hold.
            internal List<Bit>? Expand(Source source)
            {
                string root = source.TagTable ? "" : DataBlockLayoutExchange.Quote(source.Name);
                long count = source.Members.Sum(member => Count(member, root, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
                if (count > TableFile.MaximumRows) return null;
                var used = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                var open = new Stack<XElement>(source.Members);
                while (open.Count != 0)
                    foreach (string name in open.Pop().DescendantsAndSelf().Where(e => e.Name.LocalName == "Member")
                        .SelectMany(member => PlcCommentExchange.QuotedTypes(Type(member))).ToArray())
                        if (types.TryGetValue(name, out var type) && type != null && used.Add(name))
                            foreach (var member in type.Value.Members) open.Push(member);
                string content = PlcDocumentEditing.HashText(string.Join("\n",
                    used.Select(name => types[name]!.Value.Content).Prepend(source.Content)));
                foreach (string name in used) source.Cultures.UnionWith(types[name]!.Value.Cultures);
                var bits = new List<Bit>();
                foreach (var member in source.Members)
                {
                    var views = new[] { new View(member, "") };
                    Add(source.TagTable ? new Position(views, Type(member), DataBlockLayoutExchange.Quote(Name(member)), Name(member), hidden: false)
                        : new Position(views, Type(member), root + "." + DataBlockLayoutExchange.SymbolSegment(Name(member)),
                            source.Name + "_" + Name(member), hidden: false));
                }
                // Comments of single elements that could not be assigned to a row, for example in nested arrays.
                foreach (var (owner, members) in used.Select(name => (name, types[name]!.Value.Members)).Prepend((source.Name, source.Members)))
                    foreach (var group in members.SelectMany(e => e.DescendantsAndSelf())
                            .Where(e => e.Name.LocalName == "Subelement" && !readElements.Contains(e)
                            && Type(e.Parent!).EndsWith("Bool", StringComparison.OrdinalIgnoreCase) && Comment(e).Count != 0
                            && !Informative(e))
                        .GroupBy(e => e.Parent!))
                        ElementComments[owner + "/" + PlcDocumentEditing.EncodedMemberPath(PlcDocumentEditing.MemberNames(group.Key))] = group.Count();
                return bits;

                void Add(Position at)
                {
                    if (IsBool(at.Type))
                    {
                        bits.Add(Read(at, source.Safety, content));
                        return;
                    }
                    if (memberCounts[at.Member] == 0) return;
                    var array = DataBlockLayoutExchange.ArrayType.Match(at.Type);
                    if (array.Success)
                    {
                        foreach (string index in Indices(Bounds(array)!))
                            Add(at.Element(array.Groups[2].Value.Trim(), index));
                        return;
                    }
                    string? udt = UdtName(at.Type);
                    foreach (var child in udt == null ? Members(at.Member) : types[udt]!.Value.Members) Add(at.Child(child, Type(child), Name(child), udt));
                }
            }

            // With one enclosing array the path of a Subelement is the index; the format below several arrays is not confirmed.
            private XElement? ElementComment(View view)
            {
                if (view.Depth != 1) return null;
                if (!elements.TryGetValue(view.Member, out var byIndex))
                {
                    byIndex = new Dictionary<string, XElement>(StringComparer.Ordinal);
                    foreach (var element in view.Member.Elements().Where(e => e.Name.LocalName == "Subelement" && Comment(e).Count != 0))
                        byIndex[((string?)element.Attribute("Path") ?? "").Trim('[', ']').Replace(" ", "")] = element;
                    elements.Add(view.Member, byIndex);
                }
                return byIndex.TryGetValue(view.Index, out var found) ? found : null;
            }

            // A comment written at the use replaces the comment of the type, and the comment of one element that of the array.
            private Bit Read(Position at, bool safety, string content)
            {
                var chosen = new SortedDictionary<string, (string Text, string Owner, bool Shared)>(StringComparer.OrdinalIgnoreCase);
                var replaced = new SortedDictionary<string, (string Text, string Owner)>(StringComparer.OrdinalIgnoreCase);
                foreach (var view in Enumerable.Reverse(at.Views))
                {
                    var element = ElementComment(view);
                    if (element != null) readElements.Add(element);
                    foreach (var owner in new[] { view.Member, element })
                    {
                        // TIA marks the text of the type in an expanded member as informative.
                        if (owner == null || view.Member != at.Member && Informative(owner)) continue;
                        foreach (var text in Comment(owner))
                        {
                            if (chosen.TryGetValue(text.Key, out var before) && before.Owner != view.Owner) replaced[text.Key] = (before.Text, before.Owner);
                            chosen[text.Key] = (text.Value, view.Owner, at.InArray && owner == view.Member);
                        }
                    }
                }
                string note = chosen.Values.Any(text => text.Shared) ? "All elements of the array share this comment. " : "";
                foreach (var type in chosen.Where(text => text.Value.Owner.Length != 0).GroupBy(text => text.Value.Owner))
                    note += "Comment" + (type.Count() == chosen.Count ? "" : " in " + string.Join(", ", type.Select(text => text.Key)))
                        + " of the PLC data type " + type.Key + ", the same for each use. ";
                foreach (var text in replaced.Where(text => text.Value.Text != chosen[text.Key].Text))
                    note += "Own comment in " + text.Key + "; the PLC data type " + text.Value.Owner + " has \"" + text.Value.Text + "\". ";
                if (at.Hidden) note += "Not accessible from the HMI (ExternalAccessible is false). ";
                if (safety) note += "Safety data: for display only, the alarm is no safety function. ";
                return new Bit { Symbol = at.Symbol, Name = at.Name, Note = note, Fingerprint = PlcDocumentEditing.HashText(content + "\n" + at.Symbol),
                    Texts = chosen.ToDictionary(text => text.Key, text => text.Value.Text, StringComparer.OrdinalIgnoreCase) };
            }

            private static IEnumerable<string> Indices(int[][] bounds)
                => bounds.Aggregate((IEnumerable<string>)new[] { "" }, (left, bound) => left.SelectMany(text => Enumerable.Range(0, bound[1] - bound[0] + 1)
                    .Select(i => (text.Length == 0 ? "" : text + ",") + (bound[0] + i).ToString(CultureInfo.InvariantCulture))));
        }

        // The member as one document shows it: the type that declares it, or an export in which TIA expanded that type.
        private sealed class View
        {
            internal readonly XElement Member;
            // The PLC data type of the document; empty for the DB or tag table.
            internal readonly string Owner;
            internal readonly string Index;
            // Number of arrays around this member within the document.
            internal readonly int Depth;
            internal View(XElement member, string owner, string index = "", int depth = 0) { Member = member; Owner = owner; Index = index; Depth = depth; }
        }

        private sealed class Position
        {
            // The DB or tag table first, the declaring document last.
            internal readonly View[] Views;
            internal readonly string Type, Symbol, Name;
            internal bool InArray, Hidden;
            internal XElement Member => Views[Views.Length - 1].Member;

            internal Position(View[] views, string type, string symbol, string name, bool hidden)
            {
                Views = views; Type = type; Symbol = symbol; Name = name;
                Hidden = hidden || views.Select(view => Accessible(view.Member)).FirstOrDefault(value => value != null) == false;
            }

            internal Position Element(string type, string index)
                => new Position(Views.Select(view => new View(view.Member, view.Owner, index, view.Depth + 1)).ToArray(), type,
                    Symbol + "[" + index + "]", Name + "_" + index.Replace(',', '_'), Hidden) { InArray = true };

            internal Position Child(XElement member, string type, string name, string? udt)
            {
                var views = new List<View>();
                foreach (var view in udt == null ? Views.Take(Views.Length - 1) : Views)
                    if (Members(view.Member).Concat(view.Member.Elements().Where(e => e.Name.LocalName == "Sections").Elements().SelectMany(Members))
                        .FirstOrDefault(e => HmiAlarmExchange.Name(e) == name) is { } expanded)
                        views.Add(new View(expanded, view.Owner, view.Index, view.Depth));
                var last = Views[Views.Length - 1];
                views.Add(udt == null ? new View(member, last.Owner, last.Index, last.Depth) : new View(member, udt));
                return new Position(views.ToArray(), type, Symbol + "." + DataBlockLayoutExchange.SymbolSegment(name), this.Name + "_" + name, Hidden)
                    { InArray = InArray };
            }
        }

        internal static TableData ToTable(string inputPath, string templatePath, string[]? columns, JsonObject data)
        {
            bool single = File.Exists(inputPath);
            if (!Path.IsPathRooted(inputPath) || !single && !Directory.Exists(inputPath)
                || single && !inputPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(Kind + " requires the absolute path of one SimaticML XML export (global DB or PLC tag table) or of a directory "
                    + "with such exports.", nameof(inputPath));
            string input = Path.GetFullPath(inputPath);
            string root = templatePath.Length == 0 ? single ? Path.GetDirectoryName(input)! : input : templatePath;
            input = input.TrimEnd(Path.DirectorySeparatorChar);
            if (!Path.IsPathRooted(root) || !Directory.Exists(root))
                throw new ArgumentException(Kind + " requires an absolute directory with the exports as templatePath.", nameof(templatePath));
            root = Path.GetFullPath(root);
            if (!PathContainment.IsWithin(input, root.TrimEnd(Path.DirectorySeparatorChar), allowRoot: !single, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("inputPath must be inside the templatePath directory, because fromTable reads the same exports from there.",
                    nameof(templatePath));
            var exports = new Exports(root, path => PathContainment.IsWithin(path, input, allowRoot: true, StringComparison.OrdinalIgnoreCase));
            data["templatePath"] = root;
            data["notRead"] = exports.NotRead;
            var rows = new List<(Source Source, Bit Bit)>();
            foreach (var source in exports.Sources.OrderBy(source => source.TagTable).ThenBy(source => source.Name, StringComparer.Ordinal))
            {
                List<Bit>? bits;
                try { bits = exports.Expand(source); }
                catch (ArgumentException error)
                {
                    exports.NotRead.Add(new JsonObject { ["name"] = source.File, ["reason"] = error.Message });
                    continue;
                }
                if (bits == null || rows.Count + bits.Count > TableFile.MaximumRows)
                {
                    exports.Limited = true; exports.LeftOut++;
                    exports.Skips.Add("more than 10000 table rows: convert a smaller directory", source.Name + " (" + source.File + ")");
                }
                else rows.AddRange(bits.Select(bit => (source, bit)));
            }
            data["skipped"] = exports.Skips.Json();
            data["notConverted"] = Named(exports.ControllerAlarms, "Program_Alarm and ProDiag supervisions are not converted.");
            data["missingTypes"] = Named(exports.MissingTypes,
                "The Bool members of these PLC data types are not in the table. Export the types to the templatePath directory and run toTable again.");
            data["elementComments"] = new JsonObject { ["count"] = exports.ElementComments.Values.Sum(),
                ["reason"] = "These comments of single array elements could not be assigned to a row. Check the texts of these rows.",
                ["names"] = Strings(exports.ElementComments.Select(item => item.Key + " (" + item.Value.ToString(CultureInfo.InvariantCulture) + ")")) };
            int leftOut = exports.LeftOut + exports.MissingTypes.Count + exports.NotRead.Count;
            data["leftOut"] = new JsonObject { ["count"] = leftOut, ["reason"] = leftOut == 0 ? "" : "Signals of these objects and members are not in the "
                + "table, so alarms can be missing. See skipped, missingTypes and notRead." };
            if (leftOut != 0) data["dataComplete"] = false;
            if (rows.Count == 0)
                throw new ArgumentException("The exports contain no Bool signal of a global DB or PLC tag table. "
                    + "See skipped, missingTypes and notRead for what was left out.", nameof(inputPath));
            string[] languages = PlcCommentExchange.SelectCultures(rows.Select(row => row.Source).Distinct().SelectMany(source => source.Cultures), columns);
            data["cultures"] = Strings(languages);
            data["signals"] = rows.Count;
            data["withoutComment"] = rows.Count(row => row.Bit.Texts.Count == 0);
            data["nextStep"] = (leftOut == 0 ? "" : "The table is not complete: alarms can be missing, see leftOut. ")
                + "Nothing is marked: enter x in Create only for the signals that are alarms. Fill in TriggerTag (the HMI tag), AlarmClass and "
                + "missing texts, then run fromTable with the returned templatePath.";
            var names = rows.GroupBy(row => row.Bit.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(),
                StringComparer.OrdinalIgnoreCase);
            return new TableData(Leading.Concat(languages.Select(culture => "EventText[" + culture + "]")).Concat(Trailing).ToArray(), rows.Select(row =>
            {
                string[] missing = languages.Where(culture => !row.Bit.Texts.ContainsKey(culture)).ToArray();
                string note = row.Bit.Note + (missing.Length == 0 ? "" : "No comment in " + string.Join(", ", missing) + ". ")
                    + (names[row.Bit.Name] == 1 ? "" : "Another signal has the same AlarmName; change one. ");
                return new[] { "", row.Bit.Name, row.Bit.Symbol, "Bool", "", "0", "", "" }
                    .Concat(languages.Select(culture => row.Bit.Texts.TryGetValue(culture, out var text) ? text : ""))
                    .Concat(new[] { note.TrimEnd(), row.Source.File, row.Bit.Fingerprint }).ToArray();
            }));
        }

        // The shortest way from a row over the rows whose comments it and they hold back to the same row; empty without one.
        private static List<int> Cycle(int start, Func<int, IEnumerable<int>> next)
        {
            var from = new Dictionary<int, int>();
            var open = new Queue<int>(new[] { start });
            while (open.Count != 0)
            {
                int row = open.Dequeue();
                foreach (int other in next(row))
                {
                    if (from.ContainsKey(other)) continue;
                    from.Add(other, row);
                    if (other != start) { open.Enqueue(other); continue; }
                    var cycle = new List<int> { start };
                    for (int at = row; at != start; at = from[at]) cycle.Add(at);
                    return cycle;
                }
            }
            return new List<int>();
        }

        private static JsonArray Strings(IEnumerable<string> values) => new JsonArray(values.Select(value => (JsonNode)JsonValue.Create(value)!).ToArray());
        private static JsonObject Named(ICollection<string> names, string reason)
            => new JsonObject { ["count"] = names.Count, ["reason"] = reason, ["names"] = Strings(names) };

        // One create call of the Unified alarm tool for each marked row. The whole table is checked on every page.
        internal static List<JsonObject> FromTable(TableData table, string templatePath, JsonObject data)
        {
            if (!Path.IsPathRooted(templatePath) || !Directory.Exists(templatePath))
                throw new ArgumentException(Kind + " fromTable requires the export directory that toTable returned as templatePath.", nameof(templatePath));
            TableFile.Validate(table);
            var column = table.Columns.Select((name, index) => (name, index)).ToDictionary(item => item.name, item => item.index, StringComparer.Ordinal);
            foreach (string name in Leading.Concat(Trailing))
                if (!column.ContainsKey(name)) throw TableFile.Located(new ArgumentException("Missing column: " + name), table.HeaderRowNumber, 1);
            var languages = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in column.Where(item => !Leading.Contains(item.Key) && !Trailing.Contains(item.Key)))
            {
                var match = TextColumn.Match(item.Key);
                if (!match.Success || !PlcCommentExchange.CultureName.IsMatch(match.Groups[1].Value) || languages.ContainsKey(match.Groups[1].Value))
                    throw TableFile.Located(new ArgumentException("Unknown column or language: " + item.Key), table.HeaderRowNumber, item.Value + 1);
                languages.Add(match.Groups[1].Value, item.Value);
            }
            string Cell(int row, string name) => table.Rows[row][column[name]];
            ArgumentException At(int row, string name, string message)
                => TableFile.Located(new ArgumentException(message), table.RowNumber(row), column[name] + 1);

            var exports = new Exports(Path.GetFullPath(templatePath), _ => true);
            var rowSignals = new List<Bit>();
            var signals = new Dictionary<string, Dictionary<string, Bit>>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int r = 0; r < table.Rows.Count; r++)
            {
                string file = Cell(r, "File"), symbol = Cell(r, "PlcSymbol");
                if (!signals.TryGetValue(file, out var bits))
                {
                    var source = exports.Sources.SingleOrDefault(item => item.File.Equals(file, StringComparison.OrdinalIgnoreCase))
                        ?? throw At(r, "File", "This export is not in the templatePath directory, or it can no longer be used: " + file);
                    List<Bit>? expanded;
                    try { expanded = exports.Expand(source); }
                    catch (ArgumentException error) { throw At(r, "File", file + ": " + error.Message); }
                    signals.Add(file, bits = (expanded ?? throw At(r, "File", file + " now has more than 10000 Bool signals."))
                        .GroupBy(bit => bit.Symbol, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal));
                }
                if (!bits.TryGetValue(symbol, out var signal))
                    throw At(r, "PlcSymbol", "This signal is not in " + file + ": " + symbol + ". Create the table again from the current exports.");
                if (!seen.Add(file.ToUpperInvariant() + "\n" + symbol)) throw At(r, "PlcSymbol", "Duplicate row: " + symbol);
                // Sorting only some columns in Excel would give an alarm the signal of another row.
                if (Cell(r, "DataType") != "Bool")
                    throw At(r, "DataType", "DataType must stay Bool. Do not change PlcSymbol, DataType, File or Fingerprint.");
                string fingerprint = Cell(r, "Fingerprint");
                if (fingerprint != signal.Fingerprint)
                    throw At(r, "Fingerprint", bits.Values.Any(bit => bit.Fingerprint == fingerprint)
                        ? "This row holds the Fingerprint of another signal. Sort whole rows only."
                        : "The export " + file + " or a PLC data type in it changed after toTable. Create the table again from the current exports.");
                rowSignals.Add(signal);
            }
            bool Marked(int row) => Cell(row, "Create").Trim().ToLowerInvariant() is not ("" or "no" or "false" or "0");
            var warnings = new JsonArray();
            void Warn(int row, string name, string message)
                => warnings.Add(new JsonObject { ["row"] = table.RowNumber(row), ["column"] = name, ["message"] = message });
            foreach (var language in languages)
            {
                string header = table.Columns[language.Value];
                string Text(int row) => PlcCommentExchange.LineFeeds(table.Rows[row][language.Value]);
                string Own(Bit bit) => bit.Texts.TryGetValue(language.Key, out var text) ? PlcCommentExchange.LineFeeds(text) : "";
                var owners = signals.Values.SelectMany(bits => bits.Values).Where(bit => Own(bit).Length != 0).ToLookup(Own, bit => bit.Symbol);
                var changed = Enumerable.Range(0, table.Rows.Count).Where(row => Text(row).Trim().Length != 0 && Text(row) != Own(rowSignals[row])).ToArray();
                var byOwn = changed.Where(row => Own(rowSignals[row]).Length != 0).ToLookup(row => Own(rowSignals[row]));
                foreach (int row in changed.Where(row => owners.Contains(Text(row))))
                {
                    if (!Marked(row)) continue;
                    var cycle = Cycle(row, next => byOwn[Text(next)]);
                    if (cycle.Count != 0)
                    {
                        string[] numbers = cycle.OrderBy(item => item).Select(item => table.RowNumber(item).ToString(CultureInfo.InvariantCulture)).ToArray();
                        throw At(cycle.Max(), header, "Rows " + (numbers.Length > 10 ? string.Join(", ", numbers.Take(10)) + " and " + (numbers.Length - 10)
                                + " more" : string.Join(", ", numbers.Take(numbers.Length - 1)) + " and " + numbers.Last())
                            + " hold each other's PLC comment. Sort whole rows only, or write other texts.");
                    }
                    Warn(row, header, "This text is the PLC comment of " + owners[Text(row)].First() + ", not of " + rowSignals[row].Symbol + ".");
                }
                foreach (int row in Enumerable.Range(0, table.Rows.Count).Where(row => Marked(row) && Text(row).IndexOf('@') >= 0))
                    Warn(row, header,
                            "This text contains @. TIA Portal can read @...@ as a format field; this is not verified. Check the alarm text in TIA Portal.");
            }

            var proposed = signals.Values.SelectMany(bits => bits.Values).ToLookup(bit => bit.Name, bit => bit.Symbol, StringComparer.OrdinalIgnoreCase);
            var alarmRows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var triggerRows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var operations = new List<JsonObject>();
            for (int r = 0; r < table.Rows.Count; r++)
            {
                if (!Marked(r)) continue;
                if (Cell(r, "Create").Trim().ToLowerInvariant() is not ("x" or "yes" or "true" or "1"))
                    throw At(r, "Create", "Enter x for an alarm or leave the cell empty.");
                // Names that differ only in case or outer spaces are treated as the same object.
                string name = Cell(r, "AlarmName").Trim(), tag = Cell(r, "TriggerTag").Trim(), alarmClass = Cell(r, "AlarmClass").Trim(),
                    priority = Cell(r, "Priority").Trim();
                if (name.Length == 0) throw At(r, "AlarmName", "A marked row needs an AlarmName.");
                if (proposed.Contains(name) && !proposed[name].Contains(Cell(r, "PlcSymbol")))
                    throw At(r, "AlarmName", "This AlarmName belongs to " + proposed[name].First() + ". Sort whole rows only, or enter another name.");
                if (alarmRows.TryGetValue(name, out int other))
                    throw At(r, "AlarmName", "Row " + table.RowNumber(other) + " already uses this AlarmName: " + name);
                alarmRows.Add(name, r);
                if (tag.Length == 0) throw At(r, "TriggerTag", "A marked row needs the HMI tag that is bound to " + Cell(r, "PlcSymbol") + ".");
                if (Cell(r, "TriggerBit").Trim() != "0") throw At(r, "TriggerBit", "TriggerBit must be 0 for a Bool signal.");
                if (triggerRows.TryGetValue(tag, out other))
                    throw At(r, "TriggerTag", "Row " + table.RowNumber(other) + " already uses bit 0 of this TriggerTag: " + tag);
                triggerRows.Add(tag, r);
                if (alarmClass.Length == 0) throw At(r, "AlarmClass", "A marked row needs an AlarmClass that exists in the HMI.");
                var properties = new JsonObject { ["RaisedStateTag"] = tag, ["RaisedStateTagBitNumber"] = 0, ["AlarmClass"] = alarmClass };
                if (priority.Length != 0)
                    properties["Priority"] = int.TryParse(priority, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number
                        : throw At(r, "Priority", "Priority must be a whole number or empty.");
                var texts = new JsonObject();
                foreach (var language in languages)
                    if (!string.IsNullOrWhiteSpace(table.Rows[r][language.Value]))
                        texts[language.Key] = PlcCommentExchange.LineFeeds(table.Rows[r][language.Value]);
                if (texts.Count == 0)
                    throw At(r, languages.Count == 0 ? "AlarmName" : table.Columns[languages.Values.Min()],
                        "A marked row needs an EventText in at least one language.");
                operations.Add(new JsonObject { ["name"] = AlarmTool, ["arguments"] = new JsonObject {
                    ["softwarePath"] = "<exact Unified HMI softwarePath>", ["category"] = "discreteAlarms", ["name"] = name, ["action"] = "create",
                    ["properties"] = properties, ["texts"] = new JsonObject { ["EventText"] = texts }, ["dryRun"] = true } });
            }
            data["notChecked"] = Strings(new[] {
                "Whether each TriggerTag exists and is bound to the PlcSymbol in the same row.",
                "Whether the connection of the TriggerTag leads to the PLC of these exports. Two PLCs can have a DB with the same name.",
                "Whether the alarm classes exist and whether the alarm names are still free.",
                "Whether cells in Create, AlarmClass and Priority were moved to another row on their own.",
                "Whether texts that are not a PLC comment stand beside their signal. rowWarnings names texts that are the comment of another signal.",
                "Whether TIA Portal accepts texts with several lines, format fields (@...@) and the length of the texts.",
                "Whether a signal is 1 while the alarm is present. TIA Portal sets the trigger mode; a signal that is 0 then needs TriggerMode "
                    + "OnFallingEdge." });
            data["rowWarnings"] = warnings;
            return operations;
        }
    }
}
