using System.Text.Json.Nodes;
using System.Xml.Linq;
using ModelContextProtocol.Protocol;
using TiaMcp.Logic.Exchange;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.McpSdk;
using Xunit;

public sealed class PlcCommentTableTests
{
    private const string Tool = "ConvertEngineeringTable";
    private static readonly XNamespace Interface = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
    private static readonly string Fixtures = Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
        "tests", "Host", "TiaMcp.FoundationHost.Tests", "Fixtures");

    // The V21 exports of one real project, below a folder like the block groups in TIA.
    private static string Exports(VersionControlAdmissionTests.FileToolFixture fixture)
    {
        string root = Path.Combine(fixture.Root, "exports");
        Directory.CreateDirectory(Path.Combine(root, "blocks"));
        Directory.CreateDirectory(Path.Combine(root, "types"));
        foreach (string file in Directory.GetFiles(Path.Combine(Fixtures, "SimaticSd", "21-xml"), "*.xml"))
            File.Copy(file, Path.Combine(root, Path.GetFileName(file).StartsWith("UDT", StringComparison.Ordinal) ? "types" : "blocks",
                Path.GetFileName(file)));
        return root;
    }

    private static void Edit(string path, Action<XDocument> edit, string? target = null)
    {
        var document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
        edit(document);
        document.Save(target ?? path, SaveOptions.DisableFormatting);
    }

    private static XElement Section(XDocument document, string name) => document.Descendants(Interface + "Section")
        .First(e => (string?)e.Attribute("Name") == name && e.Parent!.Parent!.Name == "Interface");

    private static XElement Member(string name, string type, params object[] content) =>
        new(Interface + "Member", new XAttribute("Name", name), new XAttribute("Datatype", type), content);

    private static XElement Expansion(string section, params object[] members) =>
        new(Interface + "Sections", new XElement(Interface + "Section", new XAttribute("Name", section), members));

    private static JsonObject Body(CallToolResult result) => result.Structured()!.AsObject();

    private static async Task<JsonObject> Convert(VersionControlAdmissionTests.FileToolFixture fixture, object args) =>
        Body(await fixture.Call(Tool, args));

    private static async Task<(JsonObject Body, TableData Table)> ToTable(VersionControlAdmissionTests.FileToolFixture fixture, string directory,
        string format = "csv", string[]? columns = null)
    {
        string file = Path.Combine(fixture.Root, Guid.NewGuid().ToString("N") + "." + format);
        var args = new JsonObject { ["kind"] = "plcComments", ["direction"] = "toTable", ["inputPath"] = directory, ["format"] = format,
            ["exportFile"] = file, ["dryRun"] = false };
        if (columns != null) args["columns"] = new JsonArray(columns.Select(c => (JsonNode)c).ToArray());
        var body = await Convert(fixture, args);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        return (body, format == "csv" ? TableFile.ReadCsv(File.ReadAllBytes(file)) : TableFile.ReadXlsx(File.ReadAllBytes(file), "PlcComments"));
    }

    private static string Save(VersionControlAdmissionTests.FileToolFixture fixture, TableData table, string format = "csv")
    {
        string file = Path.Combine(fixture.Root, Guid.NewGuid().ToString("N") + "." + format);
        File.WriteAllBytes(file, format == "csv" ? TableFile.WriteCsv(table) : TableFile.WriteXlsx(table, "PlcComments"));
        return file;
    }

    private static string Cell(TableData table, string[] row, string column) => row[Array.IndexOf(table.Columns, column)];
    private static void Set(TableData table, string[] row, string column, string value) => row[Array.IndexOf(table.Columns, column)] = value;
    private static string[] Row(TableData table, string name, string target, string path = "") => Assert.Single(table.Rows, row =>
        Cell(table, row, "Object") == name && Cell(table, row, "Target") == target && Cell(table, row, "Path") == path);
    private static string[] Paths(TableData table, string name) => table.Rows.Where(row => Cell(table, row, "Object") == name
        && Cell(table, row, "Target") == "Member").Select(row => Cell(table, row, "Path")).ToArray();
    private static string[] Skipped(JsonObject body, string reason) => Assert.Single(body["data"]!["skipped"]!["reasons"]!.AsArray(),
        row => ((string)row!["reason"]!).StartsWith(reason, StringComparison.Ordinal))!["names"]!.AsArray().Select(name => (string)name!).ToArray();

    [Fact]
    public async Task Real_exports_list_types_code_and_global_dbs_once_with_a_logic_hint_per_network()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var (body, table) = await ToTable(fixture, Exports(fixture));
        Assert.Equal(["Kind", "Object", "Target", "Section", "Path", "DataType", "LogicHint", "Title[en-US]", "Title[zh-CN]",
            "Comment[en-US]", "Comment[zh-CN]", "File", "Fingerprint"], table.Columns);
        Assert.Equal(["UDT_B2_Point", "FB_B2_Fbd", "FB_B2_Scl", "FC_B2_Calc", "OB_B2_Cyclic", "DB_B2_Io", "DB_B2_Std"],
            table.Rows.Select(row => Cell(table, row, "Object")).Distinct());
        Assert.Equal(["FB_B2_Fbd_DB -> FB 'FB_B2_Fbd'"], Skipped(body, "instance DB"));
        Assert.Equal(1, (int)body["data"]!["skipped"]!["count"]!);
        Assert.Empty(body["data"]!["notRead"]!.AsArray());
        Assert.Equal("complete", (string?)body["meta"]!["completeness"]);
        Assert.Equal("x coordinate", Cell(table, Row(table, "UDT_B2_Point", "Member", "X"), "Comment[zh-CN]"));
        var network = Row(table, "FB_B2_Fbd", "Network", "2");
        Assert.Equal("FBD", Cell(table, network, "DataType"));
        Assert.Contains("SclInst", Cell(table, network, "LogicHint"));
        string scl = Cell(table, Row(table, "FC_B2_Calc", "Network", "1"), "LogicHint");
        Assert.Contains("FC_B2_Calc := ", scl);
        Assert.DoesNotContain("\n", scl);
        Assert.All(table.Rows, row => Assert.Equal(Cell(table, row, "Target") == "Block" ? 64 : 0, Cell(table, row, "Fingerprint").Length));
        Assert.Equal("types/UDT_B2_Point.xml", Cell(table, Row(table, "UDT_B2_Point", "Block"), "File"));
    }

    [Fact]
    public async Task Instance_pins_and_udt_members_fold_into_their_variable_while_inline_structs_stay()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        Edit(Path.Combine(root, "blocks", "FB_B2_Fbd.xml"), document =>
        {
            var statics = Section(document, "Static");
            statics.Elements().Single(e => (string?)e.Attribute("Name") == "SclInst").Add(Expansion("Static", Member("Cnt", "Int")));
            statics.Add(Member("Delay", "TON_TIME", new XAttribute("Version", "1.0"), Expansion("None", Member("PT", "Time"), Member("ET", "Time"))),
                Member("Timer", "IEC_TIMER", new XAttribute("Version", "1.0"), Expansion("None", Member("IN", "Bool"))),
                Member("Target", "\"UDT_B2_Point\"", Expansion("None", Member("X", "Real"), Member("Y", "Real"))),
                Member("Axes", "Array[0..3] of \"UDT_B2_Point\"", Expansion("None", Member("X", "Real"))),
                Member("Setup", "Struct", Member("Speed/Max", "Real"), Member("Home", "\"UDT_B2_Point\"", Expansion("None", Member("X", "Real")))),
                Member("Steps", "Array[0..1] of Struct", Member("Time", "Time")),
                Member("Fixed", "Int", new XAttribute("Informative", "true")));
        });
        Edit(Path.Combine(root, "blocks", "DB_B2_Std.xml"), document =>
            Section(document, "Static").Add(Member("Point", "\"UDT_B2_Point\"", Expansion("None", Member("X", "Real"), Member("Y", "Real")))));
        var (body, table) = await ToTable(fixture, root);
        Assert.Equal(["SclInst", "Delay", "Timer", "Target", "Axes", "Setup", "Setup/Speed%2FMax", "Setup/Home", "Steps", "Steps/Time"],
            Paths(table, "FB_B2_Fbd"));
        Assert.Contains("Point", Paths(table, "DB_B2_Std"));
        Assert.DoesNotContain(Paths(table, "DB_B2_Std"), path => path.StartsWith("Point/", StringComparison.Ordinal));
        Assert.Equal(["X", "Y", "Valid"], Paths(table, "UDT_B2_Point"));
        // Ten members above and the three of the UDT member that the DB already exports expanded.
        Assert.Equal(13, (int)body["data"]!["folded"]!);
        // Fixed and the two system inputs of the OB.
        Assert.Equal(3, (int)body["data"]!["readOnlyMembers"]!);
    }

    [Fact]
    public async Task Skipped_objects_are_named_with_the_reason_and_unreadable_files_do_not_stop_the_others()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), blocks = Path.Combine(root, "blocks"), calc = Path.Combine(blocks, "FC_B2_Calc.xml");
        void Variant(string name, string element, string value) => Edit(calc, document =>
        {
            var list = document.Root!.Element("SW.Blocks.FC")!.Element("AttributeList")!;
            list.Element("Name")!.Value = name;
            if (list.Element(element) is { } existing) existing.Value = value;
            else list.Add(new XElement(element, value));
        }, Path.Combine(blocks, name + ".xml"));
        Variant("FC_Library", "LibraryTypeVersionGuid", "0a0b6b2e-8f1d-4a0e-9b53-0c3a0c6b7d11");
        Variant("FC_Protected", "IsKnowHowProtected", "true");
        Variant("FC_Open", "IsKnowHowProtected", "false");
        Variant("FC_Safety", "ProgrammingLanguage", "F_LAD");
        File.WriteAllText(Path.Combine(blocks, "Axis.xml"), "<Document><Engineering version='V21'/>"
            + "<SW.TechnologicalObjects.TechnologicalInstanceDB ID='0'><AttributeList><Name>Axis_1</Name></AttributeList>"
            + "</SW.TechnologicalObjects.TechnologicalInstanceDB></Document>");
        File.WriteAllText(Path.Combine(blocks, "Tags.xml"), "<Document><Engineering version='V21'/><SW.Tags.PlcTagTable ID='0'>"
            + "<AttributeList><Name>Inputs</Name></AttributeList></SW.Tags.PlcTagTable></Document>");
        File.WriteAllText(Path.Combine(blocks, "Broken.xml"), "<Document><SW.Blocks.FB>");
        string sd = Path.Combine(Fixtures, "SimaticSd");
        File.Copy(Path.Combine(sd, "21", "FC_B2_Calc.s7dcl"), Path.Combine(blocks, "FC_B2_Calc.s7dcl"));
        File.Copy(Path.Combine(sd, "20", "FC_S42_Lad.s7dcl"), Path.Combine(blocks, "FC_S42_Lad.s7dcl"));
        File.Copy(Path.Combine(sd, "20", "FB_S42_Scl_DB.s7dcl"), Path.Combine(blocks, "FB_S42_Scl_DB.s7dcl"));
        string locked = Path.Combine(blocks, "Locked.xml");
        File.Copy(calc, locked);
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        var (body, table) = await ToTable(fixture, root);
        Assert.Equal(["FC_Library"], Skipped(body, "bound to a library type"));
        Assert.Equal(["FC_Protected"], Skipped(body, "protected block"));
        Assert.Equal(["FC_Safety (F_LAD)"], Skipped(body, "programming language"));
        Assert.Equal(["Axis_1"], Skipped(body, "technology instance DB"));
        Assert.Equal(["Inputs"], Skipped(body, "PLC tag table"));
        Assert.Equal(["FC_S42_Lad (blocks/FC_S42_Lad.s7dcl)"], Skipped(body, "SIMATIC SD text only"));
        Assert.Equal(2, Skipped(body, "instance DB").Length);
        Assert.Equal(8, (int)body["data"]!["skipped"]!["count"]!);
        Assert.Equal(["blocks/Broken.xml", "blocks/Locked.xml"], body["data"]!["notRead"]!.AsArray().Select(row => (string)row!["name"]!));
        Assert.Equal("partial", (string?)body["meta"]!["completeness"]);
        Assert.Contains(table.Rows, row => Cell(table, row, "Object") == "FC_Open");
        Assert.DoesNotContain(table.Rows, row => Cell(table, row, "Object") is "FC_Library" or "FC_Protected" or "FC_Safety" or "FC_S42_Lad");
    }

    [Theory]
    [InlineData("csv")]
    [InlineData("xlsx")]
    public async Task Round_trip_writes_only_changed_exports_and_changes_nothing_but_the_comments(string format)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), output = Path.Combine(fixture.Root, "commented");
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllBytes);
        var (_, table) = await ToTable(fixture, root, format);
        var unedited = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = Save(fixture, table, format),
            templatePath = root, exportFile = output, dryRun = false });
        Assert.False((bool?)unedited["ok"]);
        Assert.Contains("changes no comment", unedited.ToJsonString());
        Assert.False(Directory.Exists(output));

        const string formula = "=计数 + 1\n-第二行";
        Set(table, Row(table, "FB_B2_Scl", "Member", "Cnt"), "Comment[zh-CN]", formula);
        Set(table, Row(table, "FB_B2_Scl", "Member", "Cnt"), "Comment[en-US]", "@counter");
        Set(table, Row(table, "FB_B2_Scl", "Network", "1"), "Title[zh-CN]", "读取并输出");
        Set(table, Row(table, "FB_B2_Scl", "Block"), "Comment[en-US]", "Sample block");
        Set(table, Row(table, "UDT_B2_Point", "Member", "X"), "Comment[zh-CN]", "");
        var args = new JsonObject { ["kind"] = "plcComments", ["direction"] = "fromTable", ["inputPath"] = Save(fixture, table, format),
            ["templatePath"] = root, ["exportFile"] = output };
        var preview = await Convert(fixture, args);
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        Assert.False(Directory.Exists(output));
        Assert.Equal(5, (int)preview["data"]!["changes"]!["updated"]!);
        Assert.Equal(2, (int)preview["data"]!["changes"]!["files"]!);
        args["dryRun"] = false;
        var written = await Convert(fixture, args);
        Assert.True((bool?)written["ok"], written.ToJsonString());
        string fb = Path.Combine(output, "blocks", "FB_B2_Scl.xml"), udt = Path.Combine(output, "types", "UDT_B2_Point.xml");
        Assert.Equal([fb, udt], Directory.GetFiles(output, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Equal(2, written["data"]!["outputs"]!.AsArray().Count);
        Assert.All(before, pair => Assert.Equal(pair.Value, File.ReadAllBytes(pair.Key)));

        var members = PlcDocumentEditing.Inspect(File.ReadAllText(fb))["members"]!.AsArray();
        var comments = members.Single(m => (string?)m!["memberPath"] == "Cnt")!["comments"]!;
        Assert.Equal(formula, (string?)comments["zh-CN"]);
        Assert.Equal("@counter", (string?)comments["en-US"]);
        Assert.Empty(PlcDocumentEditing.Inspect(File.ReadAllText(udt))["members"]![0]!["comments"]!.AsObject());
        static string WithoutTexts(string file)
        {
            var document = XDocument.Load(file);
            document.Descendants(Interface + "Comment").Remove();
            document.Descendants("MultilingualText").Remove();
            return PlcDocumentEditing.NormalizeEmptyElements(document.Root!).ToString(SaveOptions.DisableFormatting);
        }
        Assert.Equal(WithoutTexts(Path.Combine(root, "blocks", "FB_B2_Scl.xml")), WithoutTexts(fb));
        Assert.Equal(WithoutTexts(Path.Combine(root, "types", "UDT_B2_Point.xml")), WithoutTexts(udt));
        var again = await Convert(fixture, args);
        Assert.False((bool?)again["ok"]);
        Assert.Contains("new directory", again.ToJsonString());
    }

    [Fact]
    public async Task Import_steps_run_types_then_called_blocks_then_dbs_and_obs_with_one_compile_last()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        // The outer type sorts before the type it contains, so only the dependency gives the right order.
        Edit(Path.Combine(root, "types", "UDT_B2_Point.xml"), document =>
        {
            document.Descendants("Name").Single().Value = "UDT_A_Path";
            Section(document, "None").Add(Member("Start", "Array[0..1] of \"UDT_B2_Point\""));
        }, Path.Combine(root, "types", "UDT_A_Path.xml"));
        var (_, table) = await ToTable(fixture, root);
        foreach (var row in table.Rows.Where(row => Cell(table, row, "Target") == "Block")) Set(table, row, "Comment[en-US]", "Reviewed");
        string output = Path.Combine(fixture.Root, "commented");
        var body = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = Save(fixture, table),
            templatePath = root, exportFile = output });
        Assert.True((bool?)body["ok"], body.ToJsonString());
        var steps = body["data"]!["nextSteps"]!.AsArray();
        Assert.Equal(["UDT_B2_Point", "UDT_A_Path", "FC_B2_Calc", "FB_B2_Scl", "FB_B2_Fbd", "DB_B2_Io", "DB_B2_Std", "OB_B2_Cyclic", null],
            steps.Select(step => (string?)step!["object"]));
        Assert.Equal(["ImportPlcType", "ImportPlcType", .. Enumerable.Repeat("ImportPlcBlockVerified", 6), "CompilePlcSoftware"],
            steps.Select(step => (string)step!["tool"]!));
        Assert.Equal(Path.Combine(output, "types", "UDT_B2_Point.xml"), (string?)steps[0]!["arguments"]!["importPath"]);
        Assert.All(steps, step => Assert.True((bool)step!["arguments"]!["dryRun"]!));
    }

    [Fact]
    public async Task Changed_sources_wrong_cultures_and_rows_outside_the_table_are_refused_without_output()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), output = Path.Combine(fixture.Root, "commented");
        async Task<string> Refused(Action<TableData> edit, Action? change = null)
        {
            var (_, table) = await ToTable(fixture, root);
            edit(table);
            string file = Save(fixture, table);
            change?.Invoke();
            var body = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = file, templatePath = root,
                exportFile = output, dryRun = false });
            Assert.False((bool?)body["ok"], body.ToJsonString());
            Assert.Equal("not-started", (string?)body["meta"]!["execution"]);
            Assert.False(Directory.Exists(output));
            return (string)body["error"]!["message"]!;
        }
        void Comment(TableData table) => Set(table, Row(table, "FB_B2_Scl", "Member", "Cnt"), "Comment[zh-CN]", "计数");
        Assert.Contains("does not occur in blocks/FB_B2_Scl.xml", await Refused(table =>
        {
            table.Rows.RemoveAll(row => Cell(table, row, "Object") != "FB_B2_Scl");
            table.Columns[Array.IndexOf(table.Columns, "Comment[en-US]")] = "Comment[de-DE]";
            Set(table, Row(table, "FB_B2_Scl", "Member", "Cnt"), "Comment[de-DE]", "Zähler");
        }));
        Assert.Contains("Unknown column or culture", await Refused(table =>
            table.Columns[Array.IndexOf(table.Columns, "Comment[en-US]")] = "Comment[german]"));
        Assert.Contains("does not exist in the table", await Refused(table =>
        {
            Comment(table);
            Set(table, Row(table, "FB_B2_Fbd", "Member", "SclInst"), "Path", "SclInst/Cnt");
        }));
        Assert.Contains("relative .xml path", await Refused(table =>
        {
            foreach (var row in table.Rows) Set(table, row, "File", "../" + Cell(table, row, "File"));
        }));
        Assert.Contains("instance DB", await Refused(table =>
        {
            var row = Row(table, "DB_B2_Io", "Block");
            table.Rows.Clear();
            table.Rows.Add(row);
            Set(table, row, "File", "blocks/FB_B2_Fbd_DB.xml");
            Set(table, row, "Comment[zh-CN]", "背景");
        }));
        Assert.Contains("no title", await Refused(table => Set(table, Row(table, "FB_B2_Scl", "Member", "Cnt"), "Title[zh-CN]", "计数")));
        Assert.Contains("changed after toTable", await Refused(Comment, () => Edit(Path.Combine(root, "blocks", "FB_B2_Scl.xml"),
            document => Section(document, "Static").Add(Member("Added", "Int")))));
        var culture = await Convert(fixture, new { kind = "plcComments", direction = "toTable", inputPath = root, columns = new[] { "de-DE" } });
        Assert.False((bool?)culture["ok"]);
        Assert.Contains("found: en-US, zh-CN", culture.ToJsonString());
        var (_, chosen) = await ToTable(fixture, root, columns: ["zh-CN"]);
        Assert.DoesNotContain("Comment[en-US]", chosen.Columns);
    }

    [Fact]
    public async Task A_source_that_cannot_be_read_is_listed_and_the_other_changes_are_written()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), output = Path.Combine(fixture.Root, "commented");
        var (_, table) = await ToTable(fixture, root);
        Set(table, Row(table, "FB_B2_Scl", "Member", "Cnt"), "Comment[zh-CN]", "计数");
        File.Delete(Path.Combine(root, "blocks", "DB_B2_Io.xml"));
        var body = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = Save(fixture, table), templatePath = root,
            exportFile = output, dryRun = false });
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal("blocks/DB_B2_Io.xml", (string?)Assert.Single(body["data"]!["notRead"]!.AsArray())!["name"]);
        Assert.Equal("partial", (string?)body["meta"]!["completeness"]);
        Assert.Equal([Path.Combine(output, "blocks", "FB_B2_Scl.xml")], Directory.GetFiles(output, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task More_edits_than_one_patch_call_allows_are_applied_to_one_block()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), source = Path.Combine(root, "blocks", "DB_B2_Io.xml"), output = Path.Combine(fixture.Root, "commented");
        Edit(source, document => Section(document, "Static").Add(Enumerable.Range(0, 150).Select(i => Member("Signal" + i, "Bool"))));
        var (_, table) = await ToTable(fixture, root);
        for (int i = 0; i < 150; i++) Set(table, Row(table, "DB_B2_Io", "Member", "Signal" + i), "Comment[zh-CN]", "信号 " + i);
        var body = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = Save(fixture, table), templatePath = root,
            exportFile = output, dryRun = false });
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal(150, (int)body["data"]!["changes"]!["updated"]!);
        Assert.Equal(50, body["data"]!["changes"]!["rows"]!.AsArray().Count);
        Assert.Contains("信号 149", File.ReadAllText(Path.Combine(output, "blocks", "DB_B2_Io.xml")));
    }

    [Fact]
    public void Large_directories_stop_at_the_file_and_row_limits_and_say_so()
    {
        string root = Path.Combine(Path.GetTempPath(), "plc-comments-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            void Db(string file, string name, int members) => File.WriteAllText(Path.Combine(root, file + ".xml"),
                "<Document><Engineering version='V21'/><SW.Blocks.GlobalDB ID='0'><AttributeList><Interface>"
                + "<Sections xmlns='" + Interface + "'><Section Name='Static'>"
                + string.Concat(Enumerable.Range(0, members).Select(i => "<Member Name='M" + i + "' Datatype='Bool'/>"))
                + "</Section></Sections></Interface><Name>" + name + "</Name><ProgrammingLanguage>DB</ProgrammingLanguage></AttributeList>"
                + "</SW.Blocks.GlobalDB></Document>");
            Db("0", "First", 6000);
            Db("1", "Second", 6000);
            Db("2", "Third", 1);
            var data = new JsonObject();
            var table = PlcCommentExchange.ToTable(root, "21", ["zh-CN"], data);
            Assert.Equal(6003, table.Rows.Count);
            Assert.False((bool)data["dataComplete"]!);
            Assert.Contains("Second (1.xml)", data["skipped"]!.ToJsonString());
            for (int i = 0; i < 2001; i++) Db("x" + i, "X" + i, 0);
            data = new JsonObject();
            PlcCommentExchange.ToTable(root, "21", ["zh-CN"], data);
            Assert.Equal("search limit", (string?)Assert.Single(data["notRead"]!.AsArray())!["reason"]);
            Assert.Equal(1999, (int)data["objects"]!);
        }
        finally { Directory.Delete(root, true); }
    }

    public static IEnumerable<object[]> Releases() => CanonicalParameterRound2Tests.Releases();

    [Theory, MemberData(nameof(Releases))]
    public async Task Every_release_serves_the_kind_its_default_targets_and_the_sequence(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        string root = Exports(fixture);
        var preview = await Convert(fixture, new { kind = "plcComments", direction = "toTable", inputPath = root });
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        Assert.Equal("ConvertEngineeringTable.exports.Comments.xlsx", Path.GetFileName((string)preview["data"]!["exportFile"]!));
        // V14 SP1 cannot import the program of an SCL block, so the four SCL blocks stay out of its table.
        Assert.Equal(release == "14sp1" ? 4 : 7, (int)preview["data"]!["objects"]!);
        var (_, table) = await ToTable(fixture, root);
        Set(table, Row(table, "DB_B2_Io", "Block"), "Comment[zh-CN]", "输出");
        var merge = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = Save(fixture, table), templatePath = root });
        Assert.True((bool?)merge["ok"], merge.ToJsonString());
        Assert.Equal("ConvertEngineeringTable.exports.Comments", Path.GetFileName((string)merge["data"]!["exportFile"]!));
        var catalog = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.AllToolDescriptors();
        Assert.Contains("plcComments", catalog[Tool].Parameters.Single(p => p.Name == "kind").AllowedValues);
        var examples = TiaMcp.Logic.ToolUsageCatalog.Examples(release, "plc-foundation", catalog.Keys, exampleId: "sequence/plc-comments",
            schemaFor: name => catalog.TryGetValue(name, out var tool) ? JsonNode.Parse(tool.Tool.InputSchema.GetRawText())!.AsObject() : null);
        var sequence = Assert.Single(examples["examples"]!.AsArray());
        Assert.True((bool)sequence!["available"]!, sequence.ToJsonString());
        Assert.Equal("CompilePlcSoftware", (string?)sequence["steps"]!.AsArray().Last()!["tool"]);
    }

    [Fact]
    public async Task Instance_db_comment_edits_are_refused_and_name_the_fb()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string file = Path.Combine(Exports(fixture), "blocks", "FB_B2_Fbd_DB.xml");
        var capabilities = Body(await fixture.Call("GetPlcBlockEditCapabilities", new { filePath = file }));
        Assert.True((bool?)capabilities["ok"], capabilities.ToJsonString());
        var inspected = capabilities["data"]!["evidence"]!["data"]!;
        Assert.Equal("FB_B2_Fbd", (string?)inspected["instanceOfName"]);
        Assert.DoesNotContain("support comment edits", (string)inspected["scope"]!);
        Assert.Contains("commentRoute", (string)inspected["scope"]!);
        Assert.Equal(["setBlockText", "setMemberStartValue"], inspected["supportedPatchActions"]!.AsArray().Select(a => (string)a!));
        foreach (object change in new object[] {
            new { action = "setMemberComment", section = "Static", memberPath = "SclInst", culture = "zh-CN", expectedValue = "", value = "实例" },
            new { action = "setNetworkText", networkIndex = 0, field = "Title", culture = "zh-CN", expectedValue = "", value = "标题" } })
        {
            var patch = Body(await fixture.Call("PatchPlcBlockDocument", new { filePath = file, changes = new[] { change },
                expectedDocumentHash = (string)inspected["documentFingerprint"]! }));
            Assert.False((bool?)patch["ok"]);
            Assert.Equal("INVALID_ARGUMENT", (string?)patch["error"]!["code"]);
            string message = (string)patch["error"]!["message"]!;
            Assert.Contains("FB 'FB_B2_Fbd'", message);
            Assert.Contains("plcComments", message);
            Assert.Contains("CompilePlcSoftware", message);
            Assert.Equal("/changes/0/action", (string?)patch["error"]!["details"]!["parameter"]);
        }
        string source = file.Replace("_DB.xml", ".xml", StringComparison.Ordinal);
        var fb = Body(await fixture.Call("GetPlcBlockEditCapabilities", new { filePath = source }))["data"]!["evidence"]!["data"]!;
        Assert.False(fb.AsObject().ContainsKey("instanceOfName"));
        Assert.Contains("setMemberComment", fb["supportedPatchActions"]!.ToJsonString());
    }

    [Fact]
    public async Task Rows_of_a_partly_sorted_table_are_refused_with_their_row_number()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), output = Path.Combine(fixture.Root, "commented"), calc = Path.Combine(root, "blocks", "FC_B2_Calc.xml");
        Edit(calc, document => document.Descendants("Name").First(e => e.Value == "FC_B2_Calc").Value = "FC_B2_Other",
            Path.Combine(root, "blocks", "FC_B2_Other.xml"));
        async Task<string> Refused(Action<TableData> edit)
        {
            var (_, table) = await ToTable(fixture, root);
            Set(table, Row(table, "FC_B2_Calc", "Network", "1"), "Title[zh-CN]", "计算");
            edit(table);
            var body = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = Save(fixture, table),
                templatePath = root, exportFile = output, dryRun = false });
            Assert.False((bool?)body["ok"], body.ToJsonString());
            Assert.False(Directory.Exists(output));
            return (string)body["error"]!["message"]!;
        }
        // File and Fingerprint sorted without the other columns: every key still exists in the other FC.
        int line = 0;
        string swapped = await Refused(table =>
        {
            line = table.Rows.FindIndex(row => Cell(table, row, "Object") == "FC_B2_Calc") + 2;
            string[] calcPrint = Row(table, "FC_B2_Calc", "Block"), otherPrint = Row(table, "FC_B2_Other", "Block");
            string first = Cell(table, calcPrint, "Fingerprint"), second = Cell(table, otherPrint, "Fingerprint");
            foreach (var row in table.Rows.Where(row => Cell(table, row, "Object") is "FC_B2_Calc" or "FC_B2_Other"))
                Set(table, row, "File", Cell(table, row, "Object") == "FC_B2_Calc" ? "blocks/FC_B2_Other.xml" : "blocks/FC_B2_Calc.xml");
            Set(table, calcPrint, "Fingerprint", second);
            Set(table, otherPrint, "Fingerprint", first);
        });
        Assert.Contains("Object does not match blocks/FC_B2_Other.xml", swapped);
        Assert.Contains("row " + line, swapped, StringComparison.OrdinalIgnoreCase);
        foreach (string column in new[] { "Kind", "Object", "DataType", "LogicHint", "Fingerprint" })
            Assert.Contains(column + " does not match blocks/FC_B2_Calc.xml", await Refused(table =>
                Set(table, Row(table, "FC_B2_Calc", "Network", "1"), column, "FB")));
    }

    [Fact]
    public async Task An_output_directory_inside_the_exports_is_refused_also_through_a_junction()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), link = Path.Combine(fixture.Root, "linked");
        var (_, table) = await ToTable(fixture, root);
        Set(table, Row(table, "DB_B2_Io", "Block"), "Comment[zh-CN]", "输出");
        string file = Save(fixture, table);
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"))
            { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in new[] { "/c", "mklink", "/J", link, root }) start.ArgumentList.Add(argument);
        if (OperatingSystem.IsWindows())
            using (var mklink = System.Diagnostics.Process.Start(start)!) Assert.True(mklink.WaitForExit(30000) && mklink.ExitCode == 0);
        else Directory.CreateSymbolicLink(link, root);
        try
        {
            foreach (var (source, output) in new[] { (root, Path.Combine(root, "new")),
                (root + Path.DirectorySeparatorChar, Path.Combine(root, "blocks", "new")),
                (root, Path.Combine(link, "new")), (link, Path.Combine(root, "new")), (root, fixture.Root) })
            foreach (bool dryRun in new[] { true, false })
            {
                var body = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = file, templatePath = source,
                    exportFile = output, dryRun });
                Assert.False((bool?)body["ok"], output + " " + body.ToJsonString());
                Assert.Contains(output == fixture.Root ? "already exists" : "outside the export directory", (string)body["error"]!["message"]!);
                if (output == fixture.Root) continue;
                Assert.Equal("not-started", (string?)body["meta"]!["execution"]);
                Assert.False(Directory.Exists(output));
            }
            // A sibling whose name starts like the export directory is outside it.
            var sibling = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = file, templatePath = root,
                exportFile = root + "-commented" });
            Assert.True((bool?)sibling["ok"], sibling.ToJsonString());
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task Comments_of_array_elements_are_counted_and_named()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        static XElement Text(string value) => new(Interface + "Comment", new XElement(Interface + "MultiLanguageText",
            new XAttribute("Lang", "zh-CN"), value));
        static XElement Element(string path, params object[] content) => new(Interface + "Subelement", new XAttribute("Path", path), content);
        Edit(Path.Combine(root, "blocks", "DB_B2_Std.xml"), document =>
        {
            foreach (var element in document.Descendants(Interface + "Subelement").Where(e => (string?)e.Attribute("Path") is "0" or "2"))
                element.AddFirst(Text("元素"));
            Section(document, "Static").Add(
                Member("Axes", "Array[0..1] of \"UDT_B2_Point\"", Expansion("None", Member("X", "Real", Element("1", Text("轴")),
                    Element("0", new XElement(Interface + "Comment", new XAttribute("Informative", "true"), "type"))))),
                Member("Steps", "Array[0..1] of Struct", Member("Time", "Time", Element("0", Text("步")), Element("1"))));
        });
        var (body, table) = await ToTable(fixture, root);
        var elements = body["data"]!["elementComments"]!;
        Assert.Equal(4, (int)elements["count"]!);
        Assert.Equal(["DB_B2_Std/Arr (2)", "DB_B2_Std/Axes (1)", "DB_B2_Std/Steps/Time (1)"],
            elements["names"]!.AsArray().Select(name => (string)name!));
        Assert.DoesNotContain(table.Rows, row => row.Contains("元素"));
        Assert.Equal("complete", (string?)body["meta"]!["completeness"]);
    }

    [Fact]
    public async Task Types_that_are_not_in_the_export_are_named_and_make_the_result_partial()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        var (full, _) = await ToTable(fixture, root);
        Assert.Equal(0, (int)full["data"]!["missingTypes"]!["count"]!);
        Assert.Equal("complete", (string?)full["meta"]!["completeness"]);
        File.Delete(Path.Combine(root, "types", "UDT_B2_Point.xml"));
        File.Delete(Path.Combine(root, "blocks", "FB_B2_Scl.xml"));
        var (body, _) = await ToTable(fixture, root);
        var missing = body["data"]!["missingTypes"]!;
        Assert.Equal(["FB_B2_Scl", "UDT_B2_Point"], missing["names"]!.AsArray().Select(name => (string)name!));
        Assert.Equal(2, (int)missing["count"]!);
        Assert.Contains("Export them", (string)missing["reason"]!);
        Assert.Equal("partial", (string?)body["meta"]!["completeness"]);
    }

    [Fact]
    public async Task Line_breaks_from_excel_are_written_as_line_feeds()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), output = Path.Combine(fixture.Root, "commented");
        var (_, table) = await ToTable(fixture, root);
        Set(table, Row(table, "FB_B2_Scl", "Member", "Cnt"), "Comment[zh-CN]", "一\r\n二\r三");
        Set(table, Row(table, "FB_B2_Scl", "Network", "1"), "Title[zh-CN]", "一\r\n二");
        var body = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = Save(fixture, table), templatePath = root,
            exportFile = output, dryRun = false });
        Assert.True((bool?)body["ok"], body.ToJsonString());
        string xml = File.ReadAllText(Path.Combine(output, "blocks", "FB_B2_Scl.xml"));
        Assert.DoesNotContain("&#xD;", xml);
        Assert.Contains("一\n二\n三", xml.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task Import_order_follows_dependencies_through_unchanged_objects()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), point = Path.Combine(root, "types", "UDT_B2_Point.xml");
        void Type(string name, string member) => Edit(point, document =>
        {
            document.Descendants("Name").Single().Value = name;
            Section(document, "None").Add(Member("Inner", "\"" + member + "\""));
        }, Path.Combine(root, "types", name + ".xml"));
        Type("UDT_A", "UDT_M");
        Type("UDT_M", "UDT_B2_Point");
        var (_, table) = await ToTable(fixture, root);
        Set(table, Row(table, "UDT_A", "Block"), "Comment[en-US]", "Outer");
        Set(table, Row(table, "UDT_B2_Point", "Block"), "Comment[en-US]", "Inner");
        var body = await Convert(fixture, new { kind = "plcComments", direction = "fromTable", inputPath = Save(fixture, table),
            templatePath = root, exportFile = Path.Combine(fixture.Root, "commented") });
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal(["UDT_B2_Point", "UDT_A", null], body["data"]!["nextSteps"]!.AsArray().Select(step => (string?)step!["object"]));
        Assert.Contains("must already be in the project", (string)body["data"]!["execution"]!);
    }

    [Fact]
    public async Task Batch_and_transaction_calls_refuse_a_comment_edit_of_an_instance_db()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        string file = Path.Combine(Exports(fixture), "blocks", "FB_B2_Fbd_DB.xml"), output = Path.Combine(fixture.Root, "edited.xml");
        var call = new { name = "PatchPlcBlockDocument", arguments = new { filePath = file, outputPath = output,
            changes = new[] { new { action = "setMemberComment", section = "Static", memberPath = "SclInst", culture = "zh-CN", expectedValue = "",
                value = "实例" } },
            expectedDocumentHash = (string)PlcDocumentEditing.Inspect(File.ReadAllText(file))["documentFingerprint"]! } };
        var batch = Body(await fixture.Call("PreviewToolBatch", new { operations = new[] { call }, expectedProject = "Fixture" }));
        var transaction = Body(await fixture.Call("RunToolTransaction", new { calls = new[] { call }, text = "Comments", dryRun = true }));
        var single = Body(await fixture.Call("CallTool", new { name = call.name, arguments = call.arguments }));
        foreach (var body in new[] { batch, transaction, single })
        {
            Assert.False((bool?)body["ok"], body.ToJsonString());
            Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]!["code"]);
            Assert.Equal("not-started", (string?)body["meta"]!["execution"]);
        }
        // Batches and transactions do not admit the patch tool at all; CallTool reaches its own refusal.
        Assert.Equal("PatchPlcBlockDocument is not marked batch-writable.", (string?)batch["error"]!["message"]);
        Assert.Equal("/calls", (string?)transaction["error"]!["details"]!["parameter"]);
        Assert.Contains("FB 'FB_B2_Fbd'", (string)single["error"]!["message"]!);
        Assert.False(File.Exists(output));
    }
}
