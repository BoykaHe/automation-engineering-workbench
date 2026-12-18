using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ModelContextProtocol.Protocol;
using TiaMcp.Logic.Exchange;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.McpSdk;
using Xunit;

public sealed class HmiAlarmTableTests
{
    private const string Tool = "ConvertEngineeringTable", Kind = "hmiDiscreteAlarms", Sheet = "HmiDiscreteAlarms";
    private static readonly XNamespace Interface = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
    private static readonly string Tests = Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory), "tests", "Host");

    // Real V21 exports of one project and a tag table, below folders like the groups in TIA.
    private static string Exports(VersionControlAdmissionTests.FileToolFixture fixture)
    {
        string root = Path.Combine(fixture.Root, "exports"), real = Path.Combine(Tests, "TiaMcp.FoundationHost.Tests", "Fixtures", "SimaticSd", "21-xml");
        foreach (string folder in new[] { "blocks", "types", "tags" }) Directory.CreateDirectory(Path.Combine(root, folder));
        foreach (string file in Directory.GetFiles(real, "*.xml"))
            File
                .Copy(file, Path
                    .Combine(root, Path.GetFileName(file).StartsWith("UDT", StringComparison.Ordinal) ? "types" : "blocks", Path.GetFileName(file)));
        File
            .Copy(Path.Combine(Tests, "TiaMcp.ToolPipeline.Tests", "Fixtures", "TableExchange", "tags-v21.xml"), Path
                .Combine(root, "tags", "ExchangeTags.xml"));
        return root;
    }

    private static string Std(string root) => Path.Combine(root, "blocks", "DB_B2_Std.xml");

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
    private static XElement Comment(string text, string language = "zh-CN") =>
        new(Interface + "Comment", new XElement(Interface + "MultiLanguageText", new XAttribute("Lang", language), text));
    private static XElement Element(string path, params object[] content) =>
        new(Interface + "Subelement", new XAttribute("Path", path), content);

    private static async Task<JsonObject> Convert(VersionControlAdmissionTests.FileToolFixture fixture, object args) =>
        (await fixture.Call(Tool, args)).Structured()!.AsObject();

    private static async Task<(JsonObject Body, TableData Table)> ToTable(VersionControlAdmissionTests.FileToolFixture fixture, string input,
        string format = "csv", string[]? columns = null, string templatePath = "")
    {
        string file = Path.Combine(fixture.Root, Guid.NewGuid().ToString("N") + "." + format);
        var args = new JsonObject { ["kind"] = Kind, ["direction"] = "toTable", ["inputPath"] = input, ["format"] = format, ["exportFile"] = file,
            ["dryRun"] = false };
        if (templatePath.Length != 0) args["templatePath"] = templatePath;
        if (columns != null) args["columns"] = new JsonArray(columns.Select(c => (JsonNode)c).ToArray());
        var body = await Convert(fixture, args);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        return (body, format == "csv" ? TableFile.ReadCsv(File.ReadAllBytes(file)) : TableFile.ReadXlsx(File.ReadAllBytes(file), Sheet));
    }

    private static string Save(VersionControlAdmissionTests.FileToolFixture fixture, TableData table, string format = "csv")
    {
        string file = Path.Combine(fixture.Root, Guid.NewGuid().ToString("N") + "." + format);
        File.WriteAllBytes(file, format == "csv" ? TableFile.WriteCsv(table) : TableFile.WriteXlsx(table, Sheet));
        return file;
    }

    private static Task<JsonObject> FromTable(VersionControlAdmissionTests.FileToolFixture fixture, TableData table, string root, int offset = 0,
        int limit = 50, string format = "csv", bool dryRun = true)
        => Convert(fixture, new { kind = Kind, direction = "fromTable", inputPath = Save(fixture, table, format), templatePath = root, offset, limit, dryRun });

    private static string Cell(TableData table, string[] row, string column) => row[Array.IndexOf(table.Columns, column)];
    private static void Set(TableData table, string[] row, string column, string value) => row[Array.IndexOf(table.Columns, column)] = value;
    private static string[] Row(TableData table, string symbol) => Assert.Single(table.Rows, row => Cell(table, row, "PlcSymbol") == symbol);
    private static string[] Mark(TableData table, string symbol, string tag, string text = "")
    {
        var row = Row(table, symbol);
        Set(table, row, "Create", "x"); Set(table, row, "TriggerTag", tag); Set(table, row, "AlarmClass", "Errors");
        if (text.Length != 0) Set(table, row, "EventText[zh-CN]", text);
        return row;
    }
    private static string[] Names(JsonNode? group) => group!["names"]!.AsArray().Select(name => (string)name!).ToArray();
    private static string[] Skipped(JsonObject body, string reason) => Assert.Single(body["data"]!["skipped"]!["reasons"]!.AsArray(),
        row => ((string)row!["reason"]!).StartsWith(reason, StringComparison.Ordinal))!["names"]!.AsArray().Select(name => (string)name!).ToArray();

    [Fact]
    public async Task Real_exports_list_every_global_bool_with_its_comment_and_mark_nothing()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        var (body, table) = await ToTable(fixture, root);
        Assert.Equal(["Create", "AlarmName", "PlcSymbol", "DataType", "TriggerTag", "TriggerBit", "AlarmClass", "Priority", "EventText[en-US]",
            "EventText[zh-CN]", "Note", "File", "Fingerprint"], table.Columns);
        var valid = Row(table, "\"DB_B2_Std\".Pos.Valid");
        Assert.Equal("DB_B2_Std_Pos_Valid", Cell(table, valid, "AlarmName"));
        Assert.Equal("coordinate valid", Cell(table, valid, "EventText[zh-CN]"));
        Assert.Contains("PLC data type UDT_B2_Point", Cell(table, valid, "Note"));
        Assert.Contains("No comment in en-US.", Cell(table, valid, "Note"));
        Assert.Equal("run flag", Cell(table, Row(table, "\"DB_B2_Std\".Run"), "EventText[zh-CN]"));
        var tag = Row(table, "\"电机/运行\"");
        Assert.Equal(["电机/运行", "Motor run", "电机运行", "Not accessible from the HMI (ExternalAccessible is false).", "tags/ExchangeTags.xml"],
            new[] { "AlarmName", "EventText[en-US]", "EventText[zh-CN]", "Note", "File" }.Select(column => Cell(table, tag, column)));
        Assert.DoesNotContain(table.Rows, row => Cell(table, row, "PlcSymbol").Contains("Count", StringComparison.Ordinal));
        Assert.All(table.Rows, row => Assert.Equal(["", "Bool", "", "0", "", ""],
            new[] { "Create", "DataType", "TriggerTag", "TriggerBit", "AlarmClass", "Priority" }.Select(column => Cell(table, row, column))));
        Assert.Equal(["FB_B2_Fbd_DB"], Skipped(body, "instance DB"));
        Assert.Equal(["FB_B2_Fbd", "FB_B2_Scl", "FC_B2_Calc", "OB_B2_Cyclic"], Skipped(body, "other object").Order(StringComparer.Ordinal));
        // The instance DB holds the Bool pins of the FB_B2_Scl instance.
        Assert.Equal(1, (int)body["data"]!["leftOut"]!["count"]!);
        Assert.Equal("partial", (string?)body["meta"]!["completeness"]);
        Assert.Equal(root, (string?)body["data"]!["templatePath"]);

        var none = await FromTable(fixture, table, root);
        Assert.True((bool?)none["ok"], none.ToJsonString());
        Assert.Empty(none["data"]!["operations"]!.AsArray());
        Assert.Contains("No row is marked", (string?)none["data"]!["summary"]);
    }

    // Synthetic members in a real export.
    [Fact]
    public async Task Nested_members_arrays_and_missing_types_are_listed_or_named()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        Edit(Std(root), document => Section(document, "Static").Add(
            Member("Faults", "Array[1..3] of Bool", Comment("共用"), Element("2", Comment("第二个"))),
            Member("Setup", "Struct", Member("门/开", "Bool", Comment("门打开")), Member("Home", "\"UDT_B2_Point\"")),
            Member("Axes", "Array[0..1] of \"UDT_B2_Point\""),
            Member("Grid", "Array[0..1, 5..6] of Bool"),
            Member("Steps", "Array[0..1] of Struct", Member("Done", "Bool", Comment("完成"), Element("1", Comment("第一步完成"))),
                Member("Bits", "Array[0..1] of Bool", Element("0,1", Comment("嵌套")))),
            Member("Sized", "Array[0..\"MAX\"] of Bool"),
            Member("Timer", "IEC_TIMER", new XElement(Interface + "Sections", new XElement(Interface + "Section", new XAttribute("Name", "None"),
                Member("Q", "Bool")))),
            Member("Huge", "Array[0..2000000000] of Int"),
            Member("Other", "\"UDT_Missing\"")));
        var (body, table) = await ToTable(fixture, root, columns: ["zh-CN"]);
        string Text(string path) => Cell(table, Row(table, "\"DB_B2_Std\"." + path), "EventText[zh-CN]");
        string Note(string path) => Cell(table, Row(table, "\"DB_B2_Std\"." + path), "Note");
        Assert.Equal("共用", Text("Faults[1]"));
        Assert.Contains("All elements of the array share this comment.", Note("Faults[1]"));
        Assert.Equal("第二个", Text("Faults[2]"));
        Assert.Equal("", Note("Faults[2]"));
        Assert.Equal("门打开", Text("Setup.\"门/开\""));
        Assert.Equal("coordinate valid", Text("Setup.Home.Valid"));
        Assert.Equal("coordinate valid", Text("Axes[1].Valid"));
        Assert.Equal("No comment in zh-CN.", Note("Grid[1,6]"));
        Assert.Equal("DB_B2_Std_Grid_1_6", Cell(table, Row(table, "\"DB_B2_Std\".Grid[1,6]"), "AlarmName"));
        Assert.Equal("完成", Text("Steps[0].Done"));
        Assert.Equal("第一步完成", Text("Steps[1].Done"));
        Assert.Equal("", Text("Steps[0].Bits[1]"));
        Assert.DoesNotContain(table.Rows, row => Cell(table, row, "PlcSymbol") is var symbol
            && (symbol.Contains("Sized") || symbol.Contains("Timer") || symbol.Contains("Other") || symbol.Contains("Huge")));
        Assert.Equal(["\"DB_B2_Std\".Sized"], Skipped(body, "array bounds"));
        Assert.Equal(["\"DB_B2_Std\".Timer (IEC_TIMER)"], Skipped(body, "system data type"));
        Assert.Equal(["UDT_Missing"], Names(body["data"]!["missingTypes"]));
        Assert.Equal(["DB_B2_Std/Steps/Bits (1)"], Names(body["data"]!["elementComments"]));
        Assert.Equal("partial", (string?)body["meta"]!["completeness"]);
    }

    [Fact]
    public async Task Controller_alarms_text_only_exports_and_duplicates_are_named_and_not_converted()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), blocks = Path.Combine(root, "blocks");
        Edit(Path.Combine(blocks, "FB_B2_Scl.xml"), document => Section(document, "Static").Add(Member("Alarm", "Program_Alarm")));
        Edit(Path.Combine(blocks, "FC_B2_Calc.xml"), document =>
        {
            document.Descendants("Name").First(e => e.Value == "FC_B2_Calc").Value = "FC_Supervision";
            document.Descendants("ProgrammingLanguage").First().Value = "ProDiag";
        }, Path.Combine(blocks, "FC_Supervision.xml"));
        File.Copy(Path.Combine(blocks, "DB_B2_Io.xml"), Path.Combine(root, "DB_B2_Io_old.xml"));
        File
            .Copy(Path.Combine(Tests, "TiaMcp.FoundationHost.Tests", "Fixtures", "SimaticSd", "20", "FC_S42_Lad.s7dcl"), Path
                .Combine(blocks, "FC_S42_Lad.s7dcl"));
        File.WriteAllText(Path.Combine(blocks, "Broken.xml"), "<Document><SW.Blocks.GlobalDB>");
        var (body, table) = await ToTable(fixture, root);
        Assert.Equal(["FB_B2_Scl", "FC_Supervision"], Names(body["data"]!["notConverted"]));
        Assert.Equal(["DB_B2_Io (DB_B2_Io_old.xml)", "DB_B2_Io (blocks/DB_B2_Io.xml)"], Skipped(body, "exported more than once").Order(StringComparer.Ordinal));
        Assert.Equal(["FC_S42_Lad (blocks/FC_S42_Lad.s7dcl)"], Skipped(body, "SIMATIC SD text only"));
        Assert.Equal("blocks/Broken.xml", (string?)Assert.Single(body["data"]!["notRead"]!.AsArray())!["name"]);
        Assert.DoesNotContain(table.Rows, row => Cell(table, row, "PlcSymbol").StartsWith("\"DB_B2_Io\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("text-only")]
    [InlineData("bounds")]
    [InlineData("system-type")]
    public async Task Signals_that_were_left_out_make_the_result_partial(string reason)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        File.Delete(Path.Combine(root, "blocks", "FB_B2_Fbd_DB.xml"));
        Assert.Equal(0, (int)(await ToTable(fixture, root)).Body["data"]!["leftOut"]!["count"]!);
        if (reason == "duplicate") File.Copy(Std(root), Path.Combine(root, "old.xml"));
        else if (reason == "text-only")
        {
            string text = File.ReadAllText(Path.Combine(Tests, "TiaMcp.FoundationHost.Tests", "Fixtures", "SimaticSd", "21", "DB_B2_Std.s7dcl"));
            File.WriteAllText(Path.Combine(root, "DB_Text.s7dcl"), text.Replace("DB_B2_Std", "DB_Text"));
        }
        else Edit(Std(root), document => Section(document, "Static").Add(reason == "bounds" ? Member("Sized", "Array[0..\"MAX\"] of Bool")
            : Member("Timer", "IEC_TIMER", new XElement(Interface + "Sections", new XElement(Interface + "Section", new XAttribute("Name", "None"),
                Member("Q", "Bool"))))));
        var (body, _) = await ToTable(fixture, root);
        Assert.Equal("partial", (string?)body["meta"]!["completeness"]);
        Assert.False((bool?)body["data"]!["dataComplete"]);
        Assert.Equal(reason == "duplicate" ? 2 : 1, (int)body["data"]!["leftOut"]!["count"]!);
        Assert.Contains("alarms can be missing", (string?)body["data"]!["leftOut"]!["reason"]);
    }

    // Array DB and technology object: synthetic, with the attributes of the Openness object model.
    [Theory]
    [InlineData("SW.Blocks.InstanceDB", "Bool", true)]
    [InlineData("SW.Blocks.InstanceDB", "Array[0..3] of Bool", true)]
    [InlineData("SW.Blocks.InstanceDB", "\"UDT_B2_Point\"", true)]
    [InlineData("SW.Blocks.InstanceDB", "\"FB_Unknown\"", true)]
    [InlineData("SW.Blocks.InstanceDB", "Int", false)]
    [InlineData("SW.Blocks.ArrayDB", "Bool", true)]
    [InlineData("SW.Blocks.ArrayDB", "\"UDT_B2_Point\"", true)]
    [InlineData("SW.Blocks.ArrayDB", "Real", false)]
    [InlineData("SW.TechnologicalObjects.TechnologicalInstanceDB", "", true)]
    public async Task Other_data_blocks_with_bool_content_make_the_result_partial(string kind, string type, bool partial)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture), instance = Path.Combine(root, "blocks", "FB_B2_Fbd_DB.xml"), other = Path.Combine(root, "Other.xml");
        if (kind == "SW.Blocks.InstanceDB")
            Edit(instance, document =>
            {
                document.Descendants("Name").First().Value = "Other";
                Section(document, "Static").ReplaceNodes(Member("Value", type));
            }, other);
        else File.WriteAllText(other, new XElement("Document", new XElement(kind, new XElement("AttributeList",
            kind == "SW.Blocks.ArrayDB" ? new XElement("ArrayDataType", type) : null, new XElement("Name", "Other")))).ToString());
        File.Delete(instance);
        var (body, _) = await ToTable(fixture, root);
        Assert.Equal(partial ? 1 : 0, (int)body["data"]!["leftOut"]!["count"]!);
        Assert.Equal(partial ? "partial" : "complete", (string?)body["meta"]!["completeness"]);
        Assert.Equal(["Other"], Skipped(body, (kind == "SW.Blocks.InstanceDB" ? "instance DB" : "other data block")
            + (partial ? " that holds or can hold Bool signals" : " without a Bool signal")));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(12)]
    public async Task Rotated_comments_are_refused_and_a_chain_only_warns(int length)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        Edit(Std(root), document => Section(document, "Static").Add(Enumerable.Range(1, length).Select(i => Member("F" + i, "Bool", Comment("text " + i)))));
        var (_, table) = await ToTable(fixture, root);
        string Symbol(int i) => "\"DB_B2_Std\".F" + i;
        for (int i = 1; i <= length; i++) Set(table, Row(table, Symbol(i)), "EventText[zh-CN]", "text " + (i % length + 1));
        // One marked row of the cycle is enough.
        Mark(table, Symbol(2), "HMI_2");
        int first = table.Rows.IndexOf(Row(table, Symbol(1))) + 2;
        string message = (string)(await FromTable(fixture, table, root))["error"]!["message"]!;
        Assert.Contains("row " + (first + length - 1) + ",", message);
        Assert.Contains("hold each other's PLC comment", message);
        Assert.Contains(length == 3 ? $"Rows {first}, {first + 1} and {first + 2} hold" : "and 2 more hold", message);
        Set(table, Row(table, Symbol(length)), "EventText[zh-CN]", "own words");
        var chain = await FromTable(fixture, table, root);
        Assert.True((bool?)chain["ok"], chain.ToJsonString());
        Assert.Single(chain["data"]!["rowWarnings"]!.AsArray());
    }

    [Fact]
    public async Task A_comment_at_the_use_replaces_the_comment_of_the_type_and_the_note_names_both()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        XElement Point(string name, string type, params object[] valid) => Member(name, type, new XElement(Interface + "Sections",
            new XElement(Interface + "Section", new XAttribute("Name", "None"), Member("Valid", "Bool", valid))));
        var informative = Comment("from the type");
        informative.SetAttributeValue("Informative", "true");
        Edit(Std(root), document => Section(document, "Static").Add(Point("M1", "\"UDT_B2_Point\"", Comment("Motor 1 fault OWN")),
            Point("M2", "\"UDT_B2_Point\"", informative), Point("Axes", "Array[0..1] of \"UDT_B2_Point\"", Element("1", Comment("Axis 1 OWN")))));
        var (body, table) = await ToTable(fixture, root, columns: ["zh-CN"]);
        (string Text, string Note) Signal(string path)
        {
            var row = Row(table, "\"DB_B2_Std\"." + path);
            return (Cell(table, row, "EventText[zh-CN]"), Cell(table, row, "Note"));
        }
        Assert.Equal(("Motor 1 fault OWN", "Own comment in zh-CN; the PLC data type UDT_B2_Point has \"coordinate valid\"."), Signal("M1.Valid"));
        Assert.Equal(("coordinate valid", "Comment of the PLC data type UDT_B2_Point, the same for each use."), Signal("M2.Valid"));
        Assert.Equal("coordinate valid", Signal("Axes[0].Valid").Text);
        Assert.Equal("Axis 1 OWN", Signal("Axes[1].Valid").Text);
        Assert.DoesNotContain("All elements", Signal("Axes[1].Valid").Note);
        Assert.Equal(0, (int)body["data"]!["elementComments"]!["count"]!);
    }

    [Fact]
    public async Task Signals_out_of_reach_and_safety_data_have_a_note()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        static XElement Hidden() => new(Interface + "AttributeList", new XElement(Interface + "BooleanAttribute", new XAttribute("Name", "ExternalAccessible"),
            "false"));
        Edit(Std(root), document => Section(document, "Static").Add(Member("Secret", "Bool", Hidden()),
            Member("Group", "Struct", Hidden(), Member("Inner", "Bool"))));
        Edit(Path.Combine(root, "blocks", "DB_B2_Io.xml"), document =>
        {
            document.Descendants("ProgrammingLanguage").Single().Value = "F_DB";
            Section(document, "Static").Add(Member("Stop", "Bool"));
        });
        var (_, table) = await ToTable(fixture, root);
        string Note(string symbol) => Cell(table, Row(table, symbol), "Note");
        Assert.Contains("Not accessible from the HMI", Note("\"DB_B2_Std\".Secret"));
        Assert.Contains("Not accessible from the HMI", Note("\"DB_B2_Std\".Group.Inner"));
        Assert.Contains("Not accessible from the HMI", Note("\"电机/运行\""));
        Assert.DoesNotContain("Not accessible", Note("\"DB_B2_Std\".Run"));
        Assert.Contains("no safety function", Note("\"DB_B2_Io\".Stop"));
        Assert.DoesNotContain("safety", Note("\"DB_B2_Std\".Run"));
    }

    [Fact]
    public async Task Moved_comments_are_refused_when_swapped_and_named_otherwise()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        const string run = "\"DB_B2_Std\".Run", ready = "\"DB_B2_Std\".Ready";
        var (_, table) = await ToTable(fixture, root);
        Mark(table, run, "HMI_Run", "ready flag");
        int number = table.Rows.IndexOf(Row(table, run)) + 2;
        var one = await FromTable(fixture, table, root);
        Assert.True((bool?)one["ok"], one.ToJsonString());
        var warning = Assert.Single(one["data"]!["rowWarnings"]!.AsArray())!;
        Assert.Equal(number, (int)warning["row"]!);
        Assert.Contains("comment of " + ready, (string?)warning["message"]);
        Assert.Contains("1 rowWarnings", (string?)one["data"]!["summary"]);
        Set(table, Row(table, ready), "EventText[zh-CN]", "run flag");
        var swapped = await FromTable(fixture, table, root);
        Assert.Contains("Rows " + number + " and " + (number + 1) + " hold each other's PLC comment", (string?)swapped["error"]!["message"]);
        // Own words in both rows are no sign of a moved cell.
        Set(table, Row(table, run), "EventText[zh-CN]", "电机运行故障"); Set(table, Row(table, ready), "EventText[zh-CN]", "电机未就绪");
        Assert.Empty((await FromTable(fixture, table, root))["data"]!["rowWarnings"]!.AsArray());
    }

    [Fact]
    public async Task One_export_reads_its_types_from_the_template_directory()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        var (body, table) = await ToTable(fixture, Std(root), templatePath: root);
        Assert.Equal(["\"DB_B2_Std\".Run", "\"DB_B2_Std\".Ready", "\"DB_B2_Std\".Pos.Valid"], table.Rows.Select(row => Cell(table, row, "PlcSymbol")));
        Assert.Equal(0, (int)body["data"]!["skipped"]!["count"]!);
        Mark(table, "\"DB_B2_Std\".Run", "HMI_Run");
        var alarms = await FromTable(fixture, table, (string)body["data"]!["templatePath"]!);
        Assert.Single(alarms["data"]!["operations"]!.AsArray());

        var (alone, _) = await ToTable(fixture, Std(root));
        Assert.Equal(["UDT_B2_Point"], Names(alone["data"]!["missingTypes"]));
        var outside = await Convert(fixture, new { kind = Kind, direction = "toTable", inputPath = Std(root), templatePath = Path.Combine(root, "types") });
        Assert.Contains("inside the templatePath directory", (string?)outside["error"]!["message"]);
        var code = await Convert(fixture, new { kind = Kind, direction = "toTable", inputPath = Path.Combine(root, "blocks", "FC_B2_Calc.xml") });
        Assert.Contains("no Bool signal", (string?)code["error"]!["message"]);
        var language = await Convert(fixture, new { kind = Kind, direction = "toTable", inputPath = root, columns = new[] { "de-DE" } });
        Assert.Contains("de-DE", (string?)language["error"]!["message"]);
    }

    [Theory]
    [InlineData("csv")]
    [InlineData("xlsx")]
    public async Task Marked_rows_become_create_calls_that_pass_the_schema_and_write_no_file(string format)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        string root = Exports(fixture);
        var (_, table) = await ToTable(fixture, root, format);
        const string formula = "=故障 + 1\n-第二行";
        var run = Mark(table, "\"DB_B2_Std\".Run", "HMI_Run", formula);
        Set(table, run, "EventText[en-US]", "@fault"); Set(table, run, "AlarmName", "Motor fault"); Set(table, run, "Priority", "8");
        Mark(table, "\"电机/运行\"", "HMI_Motor");
        // A language that the PLC program does not have.
        var wider = new TableData([.. table.Columns, "EventText[de-DE]"], table.Rows.Select(row => row.Append(row == run ? "Motorstörung" : "").ToArray()));
        var files = Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).Length;
        var body = await FromTable(fixture, wider, root, format: format, dryRun: false);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal(files + 1, Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(7, body["data"]!["notChecked"]!.AsArray().Count);
        Assert.Contains("same name", body["data"]!["notChecked"]!.ToJsonString());
        Assert.Contains("format fields", body["data"]!["notChecked"]!.ToJsonString());
        var warning = Assert.Single(body["data"]!["rowWarnings"]!.AsArray())!;
        Assert.Equal("EventText[en-US]", (string?)warning["column"]);
        Assert.Contains("contains @", (string?)warning["message"]);
        var operations = body["data"]!["operations"]!.AsArray();
        Assert.Equal(2, operations.Count);
        var expected = JsonNode.Parse("""
            {"softwarePath":"<exact Unified HMI softwarePath>","category":"discreteAlarms","name":"Motor fault","action":"create",
             "properties":{"RaisedStateTag":"HMI_Run","RaisedStateTagBitNumber":0,"AlarmClass":"Errors","Priority":8},
             "texts":{"EventText":{"en-US":"@fault","zh-CN":"=故障 + 1\n-第二行","de-DE":"Motorstörung"}},"dryRun":true}
            """);
        Assert.True(JsonNode.DeepEquals(expected, operations[0]!["arguments"]), operations[0]!.ToJsonString());
        Assert.False(operations[1]!["arguments"]!["properties"]!.AsObject().ContainsKey("Priority"));
        var schema =
            new InputSchema(TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.AllToolDescriptors()["ManageUnifiedEngineeringObject"].Tool.InputSchema);
        Assert.All(operations, operation =>
        {
            Assert.Equal("ManageUnifiedEngineeringObject", (string?)operation!["name"]);
            Assert.Null(schema.Validate(JsonSerializer.Deserialize<JsonElement>(operation["arguments"]!.ToJsonString()), "arguments"));
        });
    }

    [Fact]
    public async Task Operations_come_in_pages_of_fifty()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        Edit(Std(root), document => Section(document, "Static").Add(Member("Faults", "Array[1..60] of Bool", Comment("故障"))));
        var (_, table) = await ToTable(fixture, root);
        for (int i = 1; i <= 51; i++) Mark(table, "\"DB_B2_Std\".Faults[" + i + "]", "HMI_Fault_" + i);
        var first = await FromTable(fixture, table, root);
        Assert.Equal(50, first["data"]!["operations"]!.AsArray().Count);
        Assert.Equal(50, (int?)first["meta"]!["paging"]!["nextOffset"]);
        var second = await FromTable(fixture, table, root, offset: 50);
        Assert.Equal("DB_B2_Std_Faults_51", (string?)Assert.Single(second["data"]!["operations"]!.AsArray())!["arguments"]!["name"]);
        Assert.Null((int?)second["meta"]!["paging"]!["nextOffset"]);
        var large = await FromTable(fixture, table, root, limit: 51);
        Assert.Contains("1..50", (string?)large["error"]!["message"]);
        Assert.Equal("/limit", (string?)large["error"]!["details"]!["parameter"]);
    }

    [Fact]
    public async Task A_faulty_row_refuses_the_table_and_is_named_by_its_row_number()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        const string run = "\"DB_B2_Std\".Run", ready = "\"DB_B2_Std\".Ready";
        async Task Refused(string reason, string column, string value)
        {
            var (_, table) = await ToTable(fixture, root);
            Mark(table, ready, "HMI_Ready");
            var row = Mark(table, run, "HMI_Run");
            int number = table.Rows.IndexOf(row) + 2;
            Set(table, row, column, value);
            var body = await FromTable(fixture, table, root);
            Assert.False((bool?)body["ok"], reason);
            Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]!["code"]);
            Assert.Contains("row " + number + ",", (string?)body["error"]!["message"]);
            Assert.Contains(reason, (string?)body["error"]!["message"]);
            Assert.Null(body["data"]?["operations"]);
        }
        await Refused("needs the HMI tag", "TriggerTag", "");
        await Refused("needs an AlarmClass", "AlarmClass", " ");
        await Refused("needs an EventText", "EventText[zh-CN]", "");
        await Refused("needs an AlarmName", "AlarmName", "");
        await Refused("TriggerBit must be 0", "TriggerBit", "1");
        await Refused("whole number", "Priority", "high");
        await Refused("Enter x", "Create", "maybe");
        await Refused("not in blocks/DB_B2_Std.xml", "PlcSymbol", "\"DB_B2_Std\".Gone");
        await Refused("DataType must stay Bool", "DataType", "Word");
        await Refused("templatePath directory", "File", "blocks/Gone.xml");
        async Task Second(string column, string value, string reason)
        {
            var (_, table) = await ToTable(fixture, root);
            Mark(table, run, "HMI_Run"); Mark(table, ready, "HMI_Ready");
            Set(table, Row(table, run), column, value); Set(table, Row(table, ready), column, value.ToUpperInvariant());
            string message = (string)(await FromTable(fixture, table, root))["error"]!["message"]!;
            Assert.Contains("row " + (table.Rows.IndexOf(Row(table, ready)) + 2) + ",", message);
            Assert.Contains(reason, message);
        }
        await Second("AlarmName", "Fault", "already uses this AlarmName");
        await Second("TriggerTag", "Fault", "already uses bit 0");
        var (_, spaced) = await ToTable(fixture, root);
        Mark(spaced, run, "HMI_Fault"); Mark(spaced, ready, " hmi_fault ");
        Assert.Contains("already uses bit 0", (string?)(await FromTable(fixture, spaced, root))["error"]!["message"]);
        Set(spaced, Row(spaced, ready), "TriggerTag", " HMI_Ready ");
        var trimmed = (await FromTable(fixture, spaced, root))["data"]!["operations"]!.AsArray();
        Assert.Equal("HMI_Ready", (string?)trimmed[1]!["arguments"]!["properties"]!["RaisedStateTag"]);
        var (_, original) = await ToTable(fixture, root);
        var repeated = await FromTable(fixture, new TableData(original.Columns, original.Rows.Append(Row(original, run))), root);
        Assert.Contains("Duplicate row", (string?)repeated["error"]!["message"]);
        foreach (string header in new[] { "EventText[german]", "InfoText[zh-CN]" })
        {
            var unknown = await FromTable(fixture, new TableData([.. original.Columns, header], original.Rows.Select(row => row.Append("").ToArray())), root);
            Assert.Contains("Unknown column or language: " + header, (string?)unknown["error"]!["message"]);
        }
    }

    [Fact]
    public async Task Partly_sorted_tables_and_changed_exports_are_refused()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string root = Exports(fixture);
        const string run = "\"DB_B2_Std\".Run", ready = "\"DB_B2_Std\".Ready";
        async Task<string> Message(TableData table) => (string)(await FromTable(fixture, table, root))["error"]!["message"]!;
        void Swap(TableData table, params string[] columns)
        {
            string[] first = Row(table, run), second = Row(table, ready);
            foreach (int index in columns.Select(column => Array.IndexOf(table.Columns, column))) (first[index], second[index]) = (second[index], first[index]);
        }
        var (_, symbols) = await ToTable(fixture, root);
        Swap(symbols, "PlcSymbol");
        Assert.Contains("Fingerprint of another signal", await Message(symbols));
        // Symbol, text, file and fingerprint moved together: the name that belongs to the other signal shows it.
        var (_, rows) = await ToTable(fixture, root);
        Mark(rows, run, "HMI_Run");
        Swap(rows, "PlcSymbol", "File", "Fingerprint", "EventText[zh-CN]");
        Assert.Contains("This AlarmName belongs to " + run, await Message(rows));

        var (_, table) = await ToTable(fixture, root);
        Mark(table, run, "HMI_Run");
        string udt = Path.Combine(root, "types", "UDT_B2_Point.xml");
        byte[] before = File.ReadAllBytes(udt);
        Edit(udt, document => Section(document, "None").Elements().Single(e => (string?)e.Attribute("Name") == "Valid")
            .Descendants(Interface + "MultiLanguageText").Single().Value = "changed");
        Assert.Contains("changed after toTable", await Message(table));
        File.WriteAllBytes(udt, before);
        Assert.True((bool?)(await FromTable(fixture, table, root))["ok"]);
        Edit(Std(root), document => Section(document, "Static").Add(Member("New", "Int")));
        Assert.Contains("changed after toTable", await Message(table));
    }

    public static IEnumerable<object[]> Releases() => CanonicalParameterRound2Tests.Releases();

    [Theory, MemberData(nameof(Releases))]
    public async Task Unified_releases_serve_the_kind_and_the_others_refuse_it_with_the_reason(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        string root = Exports(fixture);
        bool unified = release is "19" or "20" or "21" or "21.1";
        var catalog = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.AllToolDescriptors();
        Assert.Equal(unified, catalog.ContainsKey("ManageUnifiedEngineeringObject"));
        var examples = TiaMcp.Logic.ToolUsageCatalog
            .Examples(release, "plc-foundation", catalog.Keys, exampleId: "sequence/unified-alarms-from-plc", exampleKind: "sequence",
            schemaFor: name => catalog.TryGetValue(name, out var tool) ? JsonNode.Parse(tool.Tool.InputSchema.GetRawText())!.AsObject() : null);
        Assert.Equal(unified ? 1 : 0, examples["examples"]!.AsArray().Count);
        var preview = await Convert(fixture, new { kind = Kind, direction = "toTable", inputPath = root });
        if (unified)
        {
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            Assert.Equal("ConvertEngineeringTable.exports.Alarms.xlsx", Path.GetFileName((string)preview["data"]!["exportFile"]!));
            Assert.True((bool)examples["examples"]![0]!["available"]!);
            foreach (var step in examples["examples"]![0]!["steps"]!.AsArray())
                Assert.Null(new InputSchema(catalog[(string)step!["tool"]!].Tool.InputSchema)
                    .Validate(JsonSerializer.Deserialize<JsonElement>(step["arguments"]!.ToJsonString()), "arguments"));
            return;
        }
        var reading = await Convert(fixture, new { kind = Kind, direction = "fromTable", inputPath = Path.Combine(root, "table.xlsx"), templatePath = root });
        Assert.All(new[] { preview, reading }, body =>
        {
            Assert.Equal("UNSUPPORTED_CAPABILITY", (string?)body["error"]!["code"]);
            Assert.Contains("requires V19 or later", (string?)body["error"]!["message"]);
            Assert.Contains("Classic WinCC has no Openness API", (string?)body["error"]!["message"]);
            Assert.Equal("rejected-before-operation", (string?)body["meta"]!["outcome"]);
        });
        Assert.True((bool?)(await Convert(fixture, new { kind = "plcComments", direction = "toTable", inputPath = root }))["ok"]);
    }
}
