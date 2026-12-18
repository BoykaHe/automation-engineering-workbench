using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.Logic.Exchange
{
    internal sealed class PlcCommentChange
    {
        internal string File { get; }
        internal string Kind { get; }
        internal string Name { get; }
        internal XDocument Document { get; }
        internal PlcCommentChange(string file, string kind, string name, XDocument document)
        { File = file; Kind = kind; Name = name; Document = document; }
    }

    // A comment table for a directory of PLC exports. Only texts that TIA does not derive from another object get a row: an instance DB shows
    // the comments of its FB, and a member of a UDT or of an instance shows the comment of that type.
    internal static class PlcCommentExchange
    {
        internal const string Sheet = "PlcComments";
        private const int HintLength = 300;
        private static readonly string[] FixedColumns =
            { "Kind", "Object", "Target", "Section", "Path", "DataType", "LogicHint", "File", "Fingerprint" };
        private static readonly string[] CodeLanguages = { "LAD", "FBD", "SCL", "STL" };
        internal static readonly Regex CultureName = new Regex(@"^[a-zA-Z]{2}(-[a-zA-Z]{4})?-[a-zA-Z]{2}$", RegexOptions.CultureInvariant);
        private static readonly Regex InlineStruct = new Regex(@"^(Array\s*\[.+\]\s*of\s+)?Struct$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex QuotedType = new Regex("\"((?:[^\"]|\"\")+)\"", RegexOptions.CultureInvariant);

        private sealed class Row
        {
            internal string Target = "", Section = "", Path = "", DataType = "", LogicHint = "";
            internal Dictionary<string, string> Titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal Dictionary<string, string> Comments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal (string, string, string) Key => (Target, Section, Path);
        }

        private sealed class Source
        {
            internal string Kind = "", Name = "", Fingerprint = "";
            internal HashSet<string> Cultures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal List<Row> Rows = new List<Row>();
            internal int Folded, ReadOnly;
            internal HashSet<string> Types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal List<(string Path, int Count)> Elements = new List<(string, int)>();
        }

        internal sealed class Skips
        {
            private readonly SortedDictionary<string, List<string>> reasons = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            internal void Add(string reason, string name)
            {
                if (!reasons.TryGetValue(reason, out var names)) reasons.Add(reason, names = new List<string>());
                names.Add(name);
            }
            internal JsonObject Json() => new JsonObject { ["count"] = reasons.Sum(pair => pair.Value.Count),
                ["reasons"] = new JsonArray(reasons.Select(pair => (JsonNode)new JsonObject { ["reason"] = pair.Key, ["count"] = pair.Value.Count,
                    ["names"] = new JsonArray(pair.Value.Select(name => (JsonNode)JsonValue.Create(name)!).ToArray()) }).ToArray()) };
        }

        internal static XDocument Load(string path) => PlcDocumentEditing.LoadDocument(PlcDocumentEditing.Read(path), LoadOptions.PreserveWhitespace);

        internal static bool UnreadableFile(Exception error) => error is IOException or UnauthorizedAccessException or System.Xml.XmlException
            or ArgumentException or InvalidOperationException;

        private static string KindOf(XElement block) => block.Name.LocalName == "SW.Types.PlcStruct" ? "UDT"
            : block.Name.LocalName.Substring("SW.Blocks.".Length);

        // Null when the object belongs in the table; otherwise the reason and the object's name for the reply.
        private static (string Reason, string Name)? Skip(XDocument document, string release)
        {
            if (document.Root?.Name.LocalName != "Document") throw new ArgumentException("One SimaticML Document is required.");
            var objects = document.Root.Elements().Where(e => e.Name.LocalName is not ("Engineering" or "DocumentInfo")).ToArray();
            if (objects.Length != 1) throw new ArgumentException("Exactly one exported object per file is required.");
            var block = objects[0];
            string type = block.Name.LocalName;
            var attributes = block.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
            string name = attributes == null ? "" : PlcDocumentEditing.Value(attributes, "Name");
            if (attributes != null && PlcDocumentEditing.IsInstanceDb(block))
                return ("instance DB: TIA takes its comments from the FB or UDT", name + " -> " + PlcDocumentEditing.InstanceOwner(block));
            if (type == PlcTechnologyDocument.ObjectType) return ("technology instance DB", name);
            if (type == "SW.Tags.PlcTagTable") return ("PLC tag table: use kind=plcTagTable", name);
            if (type is not ("SW.Types.PlcStruct" or "SW.Blocks.FB" or "SW.Blocks.FC" or "SW.Blocks.OB" or "SW.Blocks.GlobalDB"))
                return ("object kind without a comment table", name.Length == 0 ? type : name + " (" + type + ")");
            PlcDocumentEditing.ValidateBlockDocument(document, editable: true);
            if (PlcDocumentEditing.LibraryBound(document)) return ("bound to a library type: change the type version in the library", name);
            if (attributes!.Elements().Any(e => (e.Name.LocalName.IndexOf("KnowHow", StringComparison.OrdinalIgnoreCase) >= 0
                    || e.Name.LocalName.IndexOf("Protection", StringComparison.OrdinalIgnoreCase) >= 0)
                && e.Value.Trim().Length != 0 && !e.Value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase)))
                return ("protected block", name);
            if (type == "SW.Types.PlcStruct") return null;
            string language = PlcDocumentEditing.Value(attributes, "ProgrammingLanguage");
            if (type == "SW.Blocks.GlobalDB" ? language is not ("" or "DB") : !CodeLanguages.Contains(language))
                return ("programming language that ImportPlcBlockVerified does not import", name + " (" + language + ")");
            return SimaticMlImportWindow.BlockContent(release, document) == "native-xml" ? null
                : ("SCL export without a complete program for this release", name);
        }

        internal static Dictionary<string, string> Texts(XElement owner, string field)
        {
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in owner.Elements().Where(e => e.Name.LocalName == "ObjectList").Elements()
                .Where(e => e.Name.LocalName == "MultilingualText" && (string?)e.Attribute("CompositionName") == field)
                .Descendants().Where(e => e.Name.LocalName == "MultilingualTextItem"))
            {
                var attributes = PlcDocumentEditing.Child(item, "AttributeList");
                texts.Add(PlcDocumentEditing.Value(attributes, "Culture"), PlcDocumentEditing.Value(attributes, "Text"));
            }
            return texts;
        }

        private static Source Read(XDocument document)
        {
            var block = PlcDocumentEditing.Block(document);
            var source = new Source { Kind = KindOf(block), Name = PlcDocumentEditing.Name(document), Cultures = PlcDocumentEditing.Cultures(document),
                Fingerprint = PlcDocumentEditing.HashText(PlcDocumentEditing.Canonical(document)) };
            source.Rows.Add(new Row { Target = "Block", Titles = Texts(block, "Title"), Comments = Texts(block, "Comment") });
            var members = PlcDocumentEditing.Child(block, "AttributeList").Elements().SingleOrDefault(e => e.Name.LocalName == "Interface");
            if (members != null)
                foreach (var section in members.Elements().Where(e => e.Name.LocalName == "Sections").Elements()
                    .Where(e => e.Name.LocalName == "Section" && (string?)e.Attribute("Name") != "Base"))
                    AddMembers(source, section, (string?)section.Attribute("Name") ?? "");
            int network = 0;
            foreach (var unit in PlcDocumentEditing.Networks(document))
                source.Rows.Add(new Row { Target = "Network", Path = (++network).ToString(CultureInfo.InvariantCulture),
                    DataType = PlcDocumentEditing.Value(PlcDocumentEditing.Child(unit, "AttributeList"), "ProgrammingLanguage"),
                    LogicHint = LadTextRenderer.Hint(unit, HintLength), Titles = Texts(unit, "Title"), Comments = Texts(unit, "Comment") });
            return source;
        }

        private static void AddMembers(Source source, XElement owner, string section)
        {
            foreach (var member in owner.Elements().Where(e => e.Name.LocalName == "Member"))
            {
                string type = (string?)member.Attribute("Datatype") ?? "";
                source.Types.UnionWith(QuotedTypes(type));
                bool inline = InlineStruct.IsMatch(type.Trim());
                var comment = member.Elements().SingleOrDefault(e => e.Name.LocalName == "Comment");
                if (PlcDocumentEditing.ReadOnlyMember(member)
                    || string.Equals((string?)comment?.Attribute("Informative"), "true", StringComparison.OrdinalIgnoreCase)) source.ReadOnly++;
                else
                {
                    var row = new Row { Target = "Member", Section = section, DataType = type,
                        Path = PlcDocumentEditing.EncodedMemberPath(PlcDocumentEditing.MemberNames(member)) };
                    foreach (var text in comment?.Elements().Where(e => e.Name.LocalName == "MultiLanguageText") ?? Enumerable.Empty<XElement>())
                        row.Comments.Add((string?)text.Attribute("Lang") ?? "", text.Value);
                    source.Rows.Add(row);
                }
                // A comment of one array element belongs to this variable, but the patch tool addresses whole members only.
                int elements = (inline ? member.Elements() : member.Descendants()).Where(e => e.Name.LocalName == "Subelement")
                    .SelectMany(e => e.Elements().Where(text => text.Name.LocalName == "Comment"))
                    .Count(text => !string.Equals((string?)text.Attribute("Informative"), "true", StringComparison.OrdinalIgnoreCase)
                        && text.Value.Trim().Length != 0);
                if (elements != 0) source.Elements.Add((PlcDocumentEditing.EncodedMemberPath(PlcDocumentEditing.MemberNames(member)), elements));
                // TIA expands the pins of an instance and the members of a UDT under the variable; their comments belong to the type.
                if (inline) AddMembers(source, member, section);
                else source.Folded += member.Descendants().Count(e => e.Name.LocalName == "Member");
            }
        }

        internal static bool SdText(string path) => path.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase);

        // The XML exports first: an object that also exists as SIMATIC SD text is read from its XML.
        internal static IEnumerable<string> ExportFiles(DirectoryInfo root, Action limit, Action<string, string> notRead)
        {
            var files = DataBlockLayoutFiles.Files(root, true, name => SdText(name) || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase), limit,
                (path, error) => notRead(path, error.Message)).ToList();
            files.Sort(StringComparer.Ordinal);
            if (files.Count > DataBlockLayoutFiles.MaximumFiles)
            {
                files.RemoveRange(DataBlockLayoutFiles.MaximumFiles, files.Count - DataBlockLayoutFiles.MaximumFiles);
                limit();
            }
            return files.OrderBy(SdText);
        }

        internal static TableData ToTable(string inputPath, string release, string[]? columns, JsonObject data)
        {
            if (!Path.IsPathRooted(inputPath) || !Directory.Exists(inputPath))
                throw new ArgumentException("plcComments requires an absolute directory with PLC exports.", nameof(inputPath));
            var root = new DirectoryInfo(inputPath);
            int prefix = root.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1;
            string Relative(string path) => path.Length < prefix ? "." : path.Substring(prefix).Replace('\\', '/');
            var skips = new Skips(); var notRead = new JsonArray(); bool limited = false;
            void NotRead(string path, string reason) => notRead.Add(new JsonObject { ["name"] = Relative(path), ["reason"] = reason });
            void Limit() { limited = true; NotRead(root.FullName, "search limit"); }
            var sources = new List<(string File, Source Source)>();
            var exported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var textOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long bytes = 0; int rows = 0;
            foreach (string path in ExportFiles(root, Limit, NotRead))
            {
                try
                {
                    bytes += new FileInfo(path).Length;
                    if (bytes > DataBlockLayoutFiles.MaximumBytes) { if (!limited) Limit(); break; }
                    if (SdText(path))
                    {
                        // The reader of SIMATIC SD text does not separate the languages in .s7res, so these comments cannot be edited here.
                        var text = OfflineAnalysisLogic.ParseFile(path, null, readResources: false);
                        if (exported.Contains(text.BlockName)) continue;
                        textOnly.Add(text.BlockName);
                        if (text.InstanceOf.Length != 0 || text.BlockType == "InstanceDB")
                            skips.Add("instance DB: TIA takes its comments from the FB or UDT", text.BlockName + " -> '" + text.InstanceOf.Trim('"') + "'");
                        else skips.Add("SIMATIC SD text only: export this object as SimaticML XML", text.BlockName + " (" + Relative(path) + ")");
                        continue;
                    }
                    var document = Load(path);
                    if (Skip(document, release) is { } skip)
                    {
                        skips.Add(skip.Reason, skip.Name.Length == 0 ? Relative(path) : skip.Name);
                        exported.Add(skip.Name);
                        continue;
                    }
                    var source = Read(document);
                    exported.Add(source.Name);
                    if (rows + source.Rows.Count > TableFile.MaximumRows)
                    {
                        limited = true;
                        skips.Add("more than 10000 table rows: convert a smaller directory", source.Name + " (" + Relative(path) + ")");
                        continue;
                    }
                    rows += source.Rows.Count; sources.Add((Relative(path), source));
                }
                catch (Exception error) when (UnreadableFile(error)) { NotRead(path, error.Message); }
            }
            data["skipped"] = skips.Json(); data["notRead"] = notRead;
            data["folded"] = sources.Sum(item => item.Source.Folded); data["readOnlyMembers"] = sources.Sum(item => item.Source.ReadOnly);
            data["objects"] = sources.Count;
            data["elementComments"] = new JsonObject { ["count"] = sources.Sum(item => item.Source.Elements.Sum(element => element.Count)),
                ["reason"] = "Comments of single array elements are not in the table; edit them in TIA Portal.",
                ["names"] = new JsonArray(sources.SelectMany(item => item.Source.Elements.Select(element =>
                    (JsonNode)JsonValue.Create(item.Source.Name + "/" + element.Path + " (" + element.Count + ")")!)).ToArray()) };
            string[] missing = sources.SelectMany(item => item.Source.Types).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(name => !exported.Contains(name) && !textOnly.Contains(name)).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            data["missingTypes"] = new JsonObject { ["count"] = missing.Length,
                ["reason"] = "The comments of these UDTs and FBs are not in the table. Export them to this directory too and run toTable again.",
                ["names"] = new JsonArray(missing.Select(name => (JsonNode)JsonValue.Create(name)!).ToArray()) };
            if (limited || notRead.Count != 0 || missing.Length != 0) data["dataComplete"] = false;
            if (sources.Count == 0) throw new ArgumentException("The directory contains no PLC export with comments to edit.", nameof(inputPath));
            string[] languages = SelectCultures(sources.SelectMany(item => item.Source.Cultures), columns);
            data["cultures"] = new JsonArray(languages.Select(culture => (JsonNode)JsonValue.Create(culture)!).ToArray());
            string Text(Dictionary<string, string> texts, string culture) => texts.TryGetValue(culture, out var text) ? text : "";
            var headers = FixedColumns.Take(7).Concat(languages.Select(c => "Title[" + c + "]")).Concat(languages.Select(c => "Comment[" + c + "]"))
                .Concat(FixedColumns.Skip(7)).ToArray();
            return new TableData(headers, sources.OrderBy(item => item.Source.Kind switch { "UDT" => 0, "GlobalDB" => 2, _ => 1 })
                .ThenBy(item => item.Source.Name, StringComparer.Ordinal).ThenBy(item => item.File, StringComparer.Ordinal)
                .SelectMany(item => item.Source.Rows.Select(row =>
                    new[] { item.Source.Kind, item.Source.Name, row.Target, row.Section, row.Path, row.DataType, row.LogicHint }
                        .Concat(languages.Select(c => Text(row.Titles, c))).Concat(languages.Select(c => Text(row.Comments, c)))
                        .Concat(new[] { item.File, row.Target == "Block" ? item.Source.Fingerprint : "" }).ToArray())));
        }

        internal static string[] SelectCultures(IEnumerable<string> cultures, string[]? columns)
        {
            var found = new SortedSet<string>(cultures, StringComparer.OrdinalIgnoreCase);
            if (columns == null || columns.Length == 0)
                return found.Count != 0 ? found.ToArray()
                    : throw new ArgumentException("The exports contain no culture. Name the project language in columns, for example [\"zh-CN\"].",
                        nameof(columns));
            foreach (string culture in columns)
                if (culture == null || !CultureName.IsMatch(culture) || found.Count != 0 && !found.Contains(culture))
                    throw new ArgumentException("culture " + culture + " does not occur in these exports; found: " + string.Join(", ", found) + ".",
                        nameof(columns));
            return columns.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static List<PlcCommentChange> FromTable(TableData table, string templatePath, string release, JsonObject data)
        {
            if (!Path.IsPathRooted(templatePath) || !Directory.Exists(templatePath))
                throw new ArgumentException("plcComments fromTable requires the original export directory.", nameof(templatePath));
            TableFile.Validate(table);
            var column = table.Columns.Select((name, index) => (name, index)).ToDictionary(item => item.name, item => item.index, StringComparer.Ordinal);
            foreach (string name in FixedColumns)
                if (!column.ContainsKey(name)) throw TableFile.Located(new ArgumentException("Missing column: " + name), table.HeaderRowNumber, 1);
            var editable = new List<(int Index, string Field, string Culture)>();
            foreach (var item in column.Where(item => !FixedColumns.Contains(item.Key)))
            {
                var match = Regex.Match(item.Key, @"^(Title|Comment)\[(.+)\]$", RegexOptions.CultureInvariant);
                if (!match.Success || !CultureName.IsMatch(match.Groups[2].Value))
                    throw TableFile.Located(new ArgumentException("Unknown column or culture: " + item.Key), table.HeaderRowNumber, item.Value + 1);
                editable.Add((item.Value, match.Groups[1].Value, match.Groups[2].Value));
            }
            var notRead = new JsonArray(); var sample = new JsonArray(); var changed = new List<PlcCommentChange>();
            var references = new List<(string Name, string[] References, PlcCommentChange? Change)>();
            int updated = 0, unchanged = 0;
            foreach (var file in Enumerable.Range(0, table.Rows.Count).GroupBy(r => table.Rows[r][column["File"]], StringComparer.OrdinalIgnoreCase))
            {
                ArgumentException At(int row, string name, string message)
                    => TableFile.Located(new ArgumentException(message), table.RowNumber(row), column[name] + 1);
                int first = file.First();
                if (!RelativeXml(file.Key)) throw At(first, "File", "File must be the relative .xml path written by toTable.");
                var heads = file.Where(r => table.Rows[r][column["Target"]] == "Block").ToArray();
                if (heads.Length != 1) throw At(first, "Target", "Keep exactly one Block row for each file; it holds the fingerprint.");
                XDocument document; (string Reason, string Name)? skip; Source? source = null;
                try
                {
                    document = Load(Path.Combine(templatePath, file.Key.Replace('/', Path.DirectorySeparatorChar)));
                    skip = Skip(document, release);
                    if (skip == null) source = Read(document);
                }
                catch (Exception error) when (UnreadableFile(error))
                {
                    notRead.Add(new JsonObject { ["name"] = file.Key, ["reason"] = error.Message });
                    continue;
                }
                if (skip != null) throw At(first, "File", "Comments of " + skip.Value.Name + " cannot be edited: " + skip.Value.Reason + ".");
                if (table.Rows[heads[0]][column["Fingerprint"]] != source!.Fingerprint)
                    throw At(heads[0], "Fingerprint", "The export " + file.Key + " changed after toTable. Create the table again from the current exports.");
                var rows = source.Rows.ToDictionary(row => row.Key);
                var seen = new HashSet<(string, string, string)>(); var edits = new JsonArray();
                foreach (int r in file)
                {
                    var cells = table.Rows[r];
                    var key = (cells[column["Target"]], cells[column["Section"]], cells[column["Path"]]);
                    if (!rows.TryGetValue(key, out var row)) throw At(r, "Path", "This row does not exist in the table of " + file.Key + ".");
                    if (!seen.Add(key)) throw At(r, "Path", "Duplicate row.");
                    // Sorting only some columns in Excel would give the comments of one row to another object, member or network.
                    foreach (var (name, expected) in new[] { ("Kind", source.Kind), ("Object", source.Name), ("DataType", row.DataType),
                        ("LogicHint", row.LogicHint), ("Fingerprint", row.Target == "Block" ? source.Fingerprint : "") })
                        if (cells[column[name]] != expected)
                            throw At(r, name, name + " does not match " + file.Key
                                + ". Change only the Title and Comment cells and sort whole rows only; nothing was written.");
                    int before = updated;
                    foreach (var (index, field, culture) in editable)
                    {
                        var texts = field == "Title" ? row.Titles : row.Comments;
                        bool present = texts.TryGetValue(culture, out var text);
                        // Excel and text editors may write CRLF inside a cell; XML always reads LF.
                        string old = text ?? "", value = LineFeeds(cells[index]);
                        if (value == LineFeeds(old)) continue;
                        if (source.Cultures.Count != 0 && !source.Cultures.Contains(culture))
                            throw At(r, table.Columns[index], "culture " + culture + " does not occur in " + file.Key + ".");
                        if (row.Target == "Member" ? field == "Title" : !present)
                            throw At(r, table.Columns[index], row.Target == "Member" ? "A member has no title; use the Comment column."
                                : "The export has no " + field + " entry for " + culture + "; add this text in TIA Portal.");
                        edits.Add(Edit(row, field, culture, old, value));
                        if (++updated <= 50) sample.Add(new JsonObject { ["object"] = source.Name, ["target"] = row.Target, ["section"] = row.Section,
                            ["path"] = row.Path, ["column"] = table.Columns[index], ["old"] = old, ["new"] = value });
                    }
                    if (updated == before) unchanged++;
                }
                PlcCommentChange? change = null;
                if (edits.Count != 0)
                {
                    PlcDocumentEditing.Patch(document, () => edits, source.Fingerprint, int.MaxValue);
                    changed.Add(change = new PlcCommentChange(file.Key, source.Kind, source.Name, document));
                }
                references.Add((source.Name, References(document), change));
            }
            data["notRead"] = notRead;
            if (notRead.Count != 0) data["dataComplete"] = false;
            data["changes"] = new JsonObject { ["updated"] = updated, ["unchangedRows"] = unchanged, ["files"] = changed.Count, ["rows"] = sample };
            if (changed.Count == 0) throw new ArgumentException("The table changes no comment; nothing to write.");
            return ImportOrder(changed, references);
        }

        internal static string LineFeeds(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

        internal static bool RelativeXml(string file) => file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && file.IndexOf(':') < 0
            && file.Split('/', '\\').All(part => part.Length != 0 && part != "." && part != "..");

        private static JsonObject Edit(Row row, string field, string culture, string old, string value)
        {
            var edit = new JsonObject { ["culture"] = culture, ["expectedValue"] = old, ["value"] = value,
                ["action"] = row.Target == "Member" ? "setMemberComment" : row.Target == "Network" ? "setNetworkText" : "setBlockText" };
            if (row.Target == "Member") { edit["section"] = row.Section; edit["memberPath"] = row.Path; }
            else edit["field"] = field;
            if (row.Target == "Network") edit["networkIndex"] = int.Parse(row.Path, CultureInfo.InvariantCulture) - 1;
            return edit;
        }

        // Types before their users and called blocks before their callers, otherwise the usual order of kinds. The path from one changed
        // object to another may lead through objects of the table that did not change.
        private static List<PlcCommentChange> ImportOrder(List<PlcCommentChange> changed,
            List<(string Name, string[] References, PlcCommentChange? Change)> objects)
        {
            var byName = objects.ToLookup(item => item.Name, StringComparer.OrdinalIgnoreCase);
            var ordered = new List<PlcCommentChange>(); var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Visit(string name)
            {
                if (!visited.Add(name)) return;
                foreach (string reference in byName[name].SelectMany(item => item.References)) Visit(reference);
                ordered.AddRange(byName[name].Where(item => item.Change != null).Select(item => item.Change!));
            }
            foreach (var item in changed.OrderBy(item => item.Kind == "UDT" ? -1 : PlcImportOrder.BlockRank(item.Kind))
                .ThenBy(item => item.Name, StringComparer.Ordinal).ThenBy(item => item.File, StringComparer.Ordinal)) Visit(item.Name);
            return ordered;
        }

        internal static IEnumerable<string> QuotedTypes(string type) => QuotedType.Matches(type).Cast<Match>()
            .Select(match => match.Groups[1].Value.Replace("\"\"", "\""));

        private static string[] References(XDocument document) => document.Descendants().Where(e => e.Name.LocalName == "Member")
            .SelectMany(e => QuotedTypes((string?)e.Attribute("Datatype") ?? ""))
            .Concat(document.Descendants().Where(e => e.Name.LocalName == "CallInfo").Select(e => OfflineAnalysisLogic.ReadCall(e).Callee))
            .Where(name => name.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }
}
