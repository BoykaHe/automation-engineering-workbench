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
            internal bool TagTable;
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
                            string name = OfflineAnalysisLogic.ParseFile(path, null, readResources: false).BlockName;
                            if (!exported.Contains(name))
                                Skip("SIMATIC SD text only: export this object as SimaticML XML", name + " (" + Relative(path) + ")");
                            continue;
                        }
                        Read(PlcCommentExchange.Load(path), Relative(path), selected(path), exported, Skip);
                    }
                    catch (Exception error) when (PlcCommentExchange.UnreadableFile(error)) { Unreadable(path, error.Message); }
                }
                foreach (var twice in Sources.GroupBy(source => (source.TagTable, source.Name.ToUpperInvariant())).Where(group => group.Count() > 1).ToArray())
                    foreach (var source in twice)
                    {
                        Skips.Add("exported more than once: keep only the current export", source.Name + " (" + source.File + ")");
                        Sources.Remove(source);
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
                        Cultures = PlcDocumentEditing.Cultures(document),
                        Content = table ? string.Join("\n", members.Select(e => e.ToString(SaveOptions.DisableFormatting)))
                            : PlcDocumentEditing.Canonical(document) });
                }
                else if (PlcDocumentEditing.IsInstanceDb(item)) skip("instance DB: only global DBs and PLC tag tables are listed", name);
                else skip("other object: only global DBs and PLC tag tables are listed", name);
            }

            // A tag in the shape of a DB member, so that tags and members with a PLC data type are read alike.
            private static XElement[] Tags(XElement table) => table.Elements().Where(e => e.Name.LocalName == "ObjectList").Elements()
                .Where(e => e.Name.LocalName == "SW.Tags.PlcTag").Select(tag =>
                {
                    var attributes = PlcDocumentEditing.Child(tag, "AttributeList");
                    return new XElement("Member", new XAttribute("Name", PlcDocumentEditing.Value(attributes, "Name")),
                        new XAttribute("Datatype", PlcDocumentEditing.Value(attributes, "DataTypeName")),
                        new XAttribute("Address", PlcDocumentEditing.Value(attributes, "LogicalAddress")),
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
                        return 0;
                    }
                    foreach (var bound in bounds) count = Math.Min(count * ((long)bound[1] - bound[0] + 1), int.MaxValue);
                    return count;
                }
                if (type.Equals("Struct", StringComparison.OrdinalIgnoreCase)) return Members(member).Sum(child => Count(child, path, active));
                if (UdtName(type) is not { } udt)
                {
                    if (member.Descendants().Any(e => e.Name.LocalName == "Member" && IsBool(Type(e))))
                        Skips.Add("system data type or instance: its Bool members are not listed", path + " (" + type + ")");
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
                var read = new HashSet<XElement>();
                foreach (var member in source.Members)
                    Add(source.TagTable ? new Position(member, Type(member), DataBlockLayoutExchange.Quote(Name(member)), Name(member))
                        : new Position(member, Type(member), root + "." + DataBlockLayoutExchange.SymbolSegment(Name(member)),
                            source.Name + "_" + Name(member)));
                // Comments of single elements that could not be assigned to a row, for example in nested arrays.
                foreach (var (owner, members) in used.Select(name => (name, types[name]!.Value.Members)).Prepend((source.Name, source.Members)))
                    foreach (var group in members.SelectMany(e => e.DescendantsAndSelf()).Where(e => e.Name.LocalName == "Subelement" && !read.Contains(e)
                            && Type(e.Parent!).EndsWith("Bool", StringComparison.OrdinalIgnoreCase) && Comment(e).Count != 0
                            && !e.Elements().Any(c => c.Name.LocalName == "Comment" && (string?)c.Attribute("Informative") == "true"))
                        .GroupBy(e => e.Parent!))
                        ElementComments[owner + "/" + PlcDocumentEditing.EncodedMemberPath(PlcDocumentEditing.MemberNames(group.Key))] = group.Count();
                return bits;

                void Add(Position at)
                {
                    if (IsBool(at.Type))
                    {
                        // With one enclosing array the path of a Subelement is the index; the format below several arrays is not confirmed.
                        var element = at.Depth != 1 ? null : at.Member.Elements().FirstOrDefault(e => e.Name.LocalName == "Subelement"
                            && ((string?)e.Attribute("Path") ?? "").Trim('[', ']').Replace(" ", "") == at.Index);
                        var own = Comment(element);
                        if (own.Count != 0) read.Add(element!);
                        var texts = Comment(at.Member);
                        bool shared = at.InArray && texts.Keys.Any(culture => !own.ContainsKey(culture));
                        foreach (var text in own) texts[text.Key] = text.Value;
                        bits.Add(new Bit { Symbol = at.Symbol, Name = at.Name, Texts = texts,
                            Fingerprint = PlcDocumentEditing.HashText(content + "\n" + at.Symbol),
                            Note = (shared ? "All elements of the array share this comment. " : "")
                                + (at.Udt.Length != 0 && texts.Count != 0 ? "Comment of the PLC data type " + at.Udt + ", the same for each use. " : "") });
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

            private static IEnumerable<string> Indices(int[][] bounds)
                => bounds.Aggregate((IEnumerable<string>)new[] { "" }, (left, bound) => left.SelectMany(text => Enumerable.Range(0, bound[1] - bound[0] + 1)
                    .Select(i => (text.Length == 0 ? "" : text + ",") + (bound[0] + i).ToString(CultureInfo.InvariantCulture))));
        }

        private sealed class Position
        {
            internal readonly XElement Member;
            internal readonly string Type, Symbol, Name;
            internal string Index = "", Udt = "";
            // Number of arrays around this member within the document that declares it.
            internal int Depth;
            internal bool InArray;
            internal Position(XElement member, string type, string symbol, string name) { Member = member; Type = type; Symbol = symbol; Name = name; }

            internal Position Element(string type, string index)
                => new Position(Member, type, Symbol + "[" + index + "]", Name + "_" + index.Replace(',', '_'))
                    { Index = index, Udt = Udt, Depth = Depth + 1, InArray = true };

            internal Position Child(XElement member, string type, string name, string? udt)
                => new Position(member, type, Symbol + "." + DataBlockLayoutExchange.SymbolSegment(name), Name + "_" + name)
                    { Index = udt == null ? Index : "", Depth = udt == null ? Depth : 0, Udt = udt ?? Udt, InArray = InArray };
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
                    exports.Limited = true;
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
            if (exports.Limited || exports.NotRead.Count != 0 || exports.MissingTypes.Count != 0) data["dataComplete"] = false;
            if (rows.Count == 0)
                throw new ArgumentException("The exports contain no Bool signal of a global DB or PLC tag table. "
                    + "See skipped, missingTypes and notRead for what was left out.", nameof(inputPath));
            string[] languages = PlcCommentExchange.SelectCultures(rows.Select(row => row.Source).Distinct().SelectMany(source => source.Cultures), columns);
            data["cultures"] = Strings(languages);
            data["signals"] = rows.Count;
            data["withoutComment"] = rows.Count(row => row.Bit.Texts.Count == 0);
            data["nextStep"] = "Nothing is marked: enter x in Create only for the signals that are alarms. Fill in TriggerTag (the HMI tag), AlarmClass and "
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
            }

            var proposed = signals.Values.SelectMany(bits => bits.Values).ToLookup(bit => bit.Name, bit => bit.Symbol, StringComparer.OrdinalIgnoreCase);
            var alarmRows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var triggerRows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var operations = new List<JsonObject>();
            for (int r = 0; r < table.Rows.Count; r++)
            {
                string mark = Cell(r, "Create").Trim().ToLowerInvariant();
                if (mark is "" or "no" or "false" or "0") continue;
                if (mark is not ("x" or "yes" or "true" or "1")) throw At(r, "Create", "Enter x for an alarm or leave the cell empty.");
                string name = Cell(r, "AlarmName"), tag = Cell(r, "TriggerTag"), alarmClass = Cell(r, "AlarmClass"), priority = Cell(r, "Priority").Trim();
                if (string.IsNullOrWhiteSpace(name)) throw At(r, "AlarmName", "A marked row needs an AlarmName.");
                if (proposed.Contains(name) && !proposed[name].Contains(Cell(r, "PlcSymbol")))
                    throw At(r, "AlarmName", "This AlarmName belongs to " + proposed[name].First() + ". Sort whole rows only, or enter another name.");
                if (alarmRows.TryGetValue(name, out int other)) 
                    throw At(r, "AlarmName", "Row " + table.RowNumber(other) + " already uses this AlarmName: " + name);
                alarmRows.Add(name, r);
                if (string.IsNullOrWhiteSpace(tag)) throw At(r, "TriggerTag", "A marked row needs the HMI tag that is bound to " + Cell(r, "PlcSymbol") + ".");
                if (Cell(r, "TriggerBit").Trim() != "0") throw At(r, "TriggerBit", "TriggerBit must be 0 for a Bool signal.");
                if (triggerRows.TryGetValue(tag, out other))
                    throw At(r, "TriggerTag", "Row " + table.RowNumber(other) + " already uses bit 0 of this TriggerTag: " + tag);
                triggerRows.Add(tag, r);
                if (string.IsNullOrWhiteSpace(alarmClass)) throw At(r, "AlarmClass", "A marked row needs an AlarmClass that exists in the HMI.");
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
                "Whether the alarm classes exist and whether the alarm names are still free.",
                "Whether the texts still stand beside their signal: text cells that were moved on their own cannot be detected.",
                "Whether a signal is 1 while the alarm is present. TIA Portal sets the trigger mode; a signal that is 0 then needs TriggerMode "
                    + "OnFallingEdge." });
            return operations;
        }
    }
}
