using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Tests.Shared;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class EngineeringGuidelineAuditTests : IDisposable
{
    private const string Profile = "plc-core", Sios = "81318674";
    private const string Unknown = "Set guidelineProfile to plc-core, wincc-unified or library-unit, combine them with commas (for example "
        + "plc-core,library-unit), or leave it empty.";
    private const string Optimized = "guide-optimized-access", ByValue = "guide-structured-by-value", TempRead = "guide-temp-read-before-write",
        Absolute = "guide-absolute-address", Global = "guide-global-data-access", Handshake = "guide-async-handshake";
    private const string Reusable = "Pass the data through the block interface (InOut) to keep the block reusable.";
    private readonly string root = Directory.CreateTempSubdirectory("audit-guideline-").FullName;
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static string DelayPulse => Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory),
        "content", "reference", "tool-examples", "languages", "FB_DelayPulse.scl");
    public void Dispose() => Directory.Delete(root, true);

    private string Copy(string group, string name)
    {
        string path = Path.Combine(root, name);
        File.Copy(Path.Combine(Fixtures, group, name), path);
        return path;
    }

    private void CopyAll()
    {
        foreach (string file in Directory.GetFiles(Path.Combine(Fixtures, "Guideline")).Where(f => !f.EndsWith(".md", StringComparison.Ordinal)))
            File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        Copy("SimaticMl/17", "MCP_RC_FB.xml");
        Copy("SemanticAudit", "FB_TempEdge.xml");
        File.Copy(DelayPulse, Path.Combine(root, "FB_DelayPulse.scl"));
    }

    private JsonObject Guideline(string? directory = null) =>
        EngineeringQualityAudit.Audit(directory ?? root, "[]", "", 100, guidelineProfile: Profile)["guideline"]!.AsObject();

    private static JsonObject[] Rows(JsonObject guideline, string block, string? rule = null) => guideline["findings"]!.AsArray().OfType<JsonObject>()
        .Where(f => (string?)f["blockName"] == block && (rule == null || (string?)f["rule"] == rule)).ToArray();

    private static int Line(string file, string text) =>
        Array.FindIndex(File.ReadAllLines(file), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    private static void AssertRow(JsonObject row, string rule, string domain, string severity, int? network, int? line, string? symbol)
    {
        Assert.Equal(rule, (string?)row["rule"]);
        Assert.Equal(domain, (string?)row["domain"]);
        Assert.Equal(Sios, (string?)row["siosEntryId"]);
        Assert.Equal(severity, (string?)row["severity"]);
        Assert.Equal(network, (int?)row["network"]);
        Assert.Equal(line, (int?)row["line"]);
        Assert.Equal(symbol, (string?)row["symbol"]);
        var keys = new[] { "file", "blockName", "network", "line", "rule", "domain", "siosEntryId", "severity", "symbol", "message" };
        Assert.Equal(keys.Where(row.ContainsKey), row.Select(kv => kv.Key));
    }

    public static IEnumerable<object[]> Directories() =>
        new[] { "Preflight", "SimaticMl/17", "SemanticAudit", "SimaticMl/21", "Guideline" }.Select(d => new object[] { d });

    [Theory, InlineData("Preflight", "preflight"), InlineData("SimaticMl/17", "simaticml-17")]
    public void Empty_profile_matches_the_preflight_goldens(string group, string goldenName)
    {
        string directory = Path.GetFullPath(Path.Combine(Fixtures, group));
        string pathPrefix = JsonSerializer.Serialize(directory + Path.DirectorySeparatorChar)[1..^1];
        foreach (bool semantic in new[] { false, true })
        {
            var report = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semantic, guidelineProfile: "");
            string golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "Preflight", "golden",
                goldenName + (semantic ? "-semantic" : "-default") + ".json")))!.ToJsonString();
            Assert.Equal(golden, report.ToJsonString().Replace(pathPrefix, "$FIXTURE/", StringComparison.Ordinal));
            Assert.False(report.ContainsKey("guideline"));
        }
    }

    [Theory, InlineData("SimaticMl/17"), InlineData("SemanticAudit")]
    public void Empty_profile_matches_the_semantic_audit_golden(string group)
    {
        string path = Path.GetFullPath(Path.Combine(Fixtures, group));
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "SemanticAudit", "default-audit.golden.json")))![group]!;
        foreach (var finding in golden["findings"]!.AsArray())
            finding!["file"] = Path.Combine(path, (string)finding["file"]!);
        var report = EngineeringQualityAudit.Audit(path, "[]", "", 100, guidelineProfile: "");
        Assert.Equal(golden.ToJsonString(), report.ToJsonString());
        Assert.False(report.ContainsKey("guideline"));
    }

    [Fact]
    public void Empty_profile_matches_the_cross_block_golden()
    {
        string fixtures = Path.Combine(Fixtures, "SimaticMl", "21");
        foreach (string file in Directory.GetFiles(fixtures, "*.xml")) File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(fixtures, "default-audit.golden.json")))!;
        foreach (var f in golden["findings"]!.AsArray())
        {
            f!["file"] = Path.Combine(root, (string)f["file"]!);
            f["message"] = ((string)f["message"]!).Replace("{fixture}/", root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        var report = EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: "");
        Assert.Equal(golden.ToJsonString(), report.ToJsonString());
        Assert.False(report.ContainsKey("guideline"));
    }

    [Theory, MemberData(nameof(Directories))]
    public void Guideline_output_is_separate_from_the_audit(string group)
    {
        string directory = Path.GetFullPath(Path.Combine(Fixtures, group));
        foreach (bool semantic in new[] { false, true })
        foreach (bool preflight in new[] { false, true })
        {
            var plain = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semantic, preflight, guidelineProfile: "");
            var profiled = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semantic, preflight, guidelineProfile: Profile);
            Assert.Equal("guideline", profiled.Last().Key);
            foreach (string key in new[] { "qualityPassed", "findings", "totalFindings", "failures", "dataComplete" })
                Assert.Equal(plain[key]!.ToJsonString(), profiled[key]!.ToJsonString());
            profiled.Remove("guideline");
            Assert.Equal(plain.ToJsonString(), profiled.ToJsonString());
        }
    }

    [Theory]
    [InlineData("PLC-core"), InlineData("plc-core,"), InlineData(","), InlineData(" "), InlineData("foo"), InlineData("foo,safety-f")]
    public void Unknown_profiles_are_refused(string value)
    {
        var error = Assert.Throws<AdapterPreconditionException>(() =>
            EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: value));
        Assert.Equal("guidelineProfile", error.ParamName);
        Assert.Equal(Unknown + " (Parameter 'guidelineProfile')", error.Message);
    }

    [Fact]
    public void Overlong_profile_is_refused()
    {
        string value = string.Join(",", Enumerable.Repeat(Profile, 23));
        Assert.True(value.Length > 200);
        Assert.Equal(Unknown + " (Parameter 'guidelineProfile')", Assert.Throws<AdapterPreconditionException>(() =>
            EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: value)).Message);
    }

    [Theory]
    [InlineData("wincc-unified,s7-migration", "s7-migration"), InlineData("library-unit,safety-f", "safety-f"), InlineData("safety-f", "safety-f"),
        InlineData("s7-migration", "s7-migration"), InlineData("cybersecurity-diag", "cybersecurity-diag"), InlineData("plc-core,safety-f", "safety-f")]
    public void Reserved_profiles_are_refused(string value, string name)
    {
        var error = Assert.Throws<AdapterPreconditionException>(() =>
            EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: value));
        Assert.Equal("guidelineProfile", error.ParamName);
        Assert.Equal("Guideline profile " + name + " is reserved for a later release. Use plc-core, wincc-unified or library-unit, "
            + "or combine them with commas. (Parameter 'guidelineProfile')",
            error.Message);
    }

    [Fact]
    public void Duplicate_and_padded_profiles_collapse()
    {
        var guideline = EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: " plc-core , plc-core ")["guideline"]!;
        Assert.Equal(new[] { Profile }, guideline["profiles"]!.AsArray().Select(p => (string?)p));
    }

    [Fact]
    public void Tool_wrapper_refuses_before_reading_and_adds_the_summary_sentence()
    {
        using var scope = Host.HardwareContract.UseRelease("17");
        Copy("SimaticMl/17", "MCP_RC_FB.xml");
        var tool = new Host.QualityAuditTools();
        foreach (string value in new[] { "safety-f", "foo" })
        {
            var refusal = tool.AuditEngineeringExportsV4(root, guidelineProfile: value).Structured()!;
            Assert.Equal("INVALID_ARGUMENT", (string?)refusal["error"]?["code"]);
            Assert.Equal("/guidelineProfile", (string?)refusal["error"]?["details"]?["parameter"]);
            Assert.Equal("not-started", (string?)refusal["meta"]?["execution"]);
        }
        const string summary = "Audit executed. Inspect qualityPassed, dataComplete, findings and notEvaluated rules.";
        var plain = tool.AuditEngineeringExportsV4(root, guidelineProfile: "").Structured()!;
        Assert.Equal(summary, (string?)plain["data"]!["summary"]);
        Assert.Null(plain["data"]!["guideline"]);
        var profiled = tool.AuditEngineeringExportsV4(root, guidelineProfile: Profile).Structured()!;
        Assert.True((bool)profiled["ok"]!);
        Assert.Equal(summary + " Read data.guideline for guideline hints; they do not affect qualityPassed.", (string?)profiled["data"]!["summary"]);
        Assert.NotNull(profiled["data"]!["guideline"]);
    }

    [Fact]
    public void SimaticMl_block_gets_access_parameter_address_and_global_hints()
    {
        CopyAll();
        var guideline = Guideline();
        var rows = Rows(guideline, "FB_GuideXml");
        Assert.Equal(new[] { Optimized, ByValue, ByValue, ByValue, Absolute, Global }, rows.Select(r => (string?)r["rule"]));
        AssertRow(rows[0], Optimized, "DA", "warning", null, null, null);
        Assert.Equal("FB FB_GuideXml does not use optimized block access. On an S7-1200/1500 target use optimized access unless a partner needs " +
            "absolute offsets; copies between optimized and standard blocks cost cycle time.", (string?)rows[0]["message"]);
        AssertRow(rows[1], ByValue, "PE", "info", null, null, "cfg");
        Assert.Equal("Input parameter cfg of FB FB_GuideXml has the structured type \"UDT_Config\" and is copied on every call. Declare it as " +
            "InOut to pass it by reference.", (string?)rows[1]["message"]);
        AssertRow(rows[2], ByValue, "PE", "info", null, null, "samples");
        AssertRow(rows[3], ByValue, "PE", "info", null, null, "msg");
        AssertRow(rows[4], Absolute, "RU", "warning", 1, null, "%I0.3");
        Assert.Equal("FB FB_GuideXml uses the absolute address %I0.3. Use a symbolic PLC tag or an interface parameter instead.",
            (string?)rows[4]["message"]);
        AssertRow(rows[5], Global, "RU", "info", 1, null, "\"MCP_RC_DB\".Status.Ready");
        Assert.Equal("FB FB_GuideXml reads global data \"MCP_RC_DB\" directly (\"MCP_RC_DB\".Status.Ready). " + Reusable, (string?)rows[5]["message"]);
        Assert.Equal(Path.Combine(root, "FB_GuideXml.xml"), (string?)rows[0]["file"]);

        var export = Assert.Single(Rows(guideline, "MCP_RC_FB"));
        AssertRow(export, Global, "RU", "info", 1, null, "\"MCP_RC_DB\".Status.Ready");
    }

    [Fact]
    public void Text_block_gets_temp_address_global_and_handshake_hints_past_the_guards()
    {
        CopyAll();
        string file = Path.Combine(root, "FB_Sequence.scl");
        var rows = Rows(Guideline(), "FB_Sequence");
        Assert.Equal(new[] { Optimized, TempRead, Absolute, Global, Handshake }, rows.Select(r => (string?)r["rule"]));
        AssertRow(rows[0], Optimized, "DA", "warning", null, null, null);
        AssertRow(rows[1], TempRead, "SE", "warning", null, Line(file, "#ready := #tempIndex > 0;"), "tempIndex");
        Assert.Equal("#tempIndex is read before it is assigned in this call. Assign every temporary variable before its first use.",
            (string?)rows[1]["message"]);
        AssertRow(rows[2], Absolute, "RU", "warning", null, Line(file, "%M10.0 := TRUE;"), "%M10.0");
        AssertRow(rows[3], Global, "RU", "info", null, Line(file, "\"Recipe_DB\".step"), "\"Recipe_DB\".step");
        Assert.Equal("FB FB_Sequence reads global data \"Recipe_DB\" directly (\"Recipe_DB\".step). " + Reusable, (string?)rows[3]["message"]);
        AssertRow(rows[4], Handshake, "DA", "info", null, null, null);
        string message = (string)rows[4]["message"]!;
        Assert.Contains("has no execute (edge) or enable (level) input", message, StringComparison.Ordinal);
        Assert.Contains("busy, error, status, done.", message, StringComparison.Ordinal);
        Assert.EndsWith("status reports 16#0000 when done, 16#7000 idle, 16#7001 first call after a start, 16#7002 busy, and 16#8xxx with error = TRUE.",
            message, StringComparison.Ordinal);
    }

    private JsonObject[] HandshakeRows(string name, string inputs, string outputs)
    {
        File.WriteAllText(Path.Combine(root, name + ".scl"), "FUNCTION_BLOCK \"" + name + "\"\nVERSION : 0.1\nVAR_INPUT\n" + inputs + "END_VAR\n" +
            "VAR_OUTPUT\n" + outputs + "END_VAR\nVAR\n    statStep : Int;\nEND_VAR\nBEGIN\n    CASE #statStep OF\n        0:\n" +
            "            #statStep := 10;\n        10:\n            #statStep := 0;\n    END_CASE;\nEND_FUNCTION_BLOCK\n");
        return Rows(Guideline(), name, Handshake);
    }

    [Fact]
    public void Enable_only_handshake_accepts_done_or_valid()
    {
        var row = Assert.Single(HandshakeRows("FB_Enable", "    enable : Bool;\n", "    o : Bool;\n"));
        AssertRow(row, Handshake, "DA", "info", null, null, null);
        string message = (string)row["message"]!;
        Assert.StartsWith("FB FB_Enable runs a CASE state machine over several calls but lacks the Bool/Word outputs busy, error, status, "
            + "done or valid. ", message, StringComparison.Ordinal);
        Assert.DoesNotContain("has no execute", message, StringComparison.Ordinal);
        Assert.Empty(HandshakeRows("FB_EnableValid", "    enable : Bool;\n",
            "    valid : Bool;\n    busy : Bool;\n    error : Bool;\n    status : Word;\n"));
    }

    [Fact]
    public void Execute_handshake_reports_each_missing_output()
    {
        var row = Assert.Single(HandshakeRows("FB_Execute", "    execute : Bool;\n",
            "    done : Bool;\n    error : Bool;\n    status : Word;\n"));
        Assert.StartsWith("FB FB_Execute runs a CASE state machine over several calls but lacks the Bool/Word outputs busy. ",
            (string)row["message"]!, StringComparison.Ordinal);
        Assert.Empty(HandshakeRows("FB_ExecuteDone", "    execute : Bool;\n",
            "    done : Bool;\n    busy : Bool;\n    error : Bool;\n    status : Word;\n"));
    }

    [Fact]
    public void A_block_that_fails_mid_way_keeps_no_partial_findings_or_counts()
    {
        var audit = EngineeringGuidelineAudit.Create(Profile)!;
        var doc = new OfflineAnalysisLogic.BlockDocument { Format = "SCL", BlockName = "FB_Throw", BlockType = "FB" };
        // Standard access gives the first rule a finding; the null data type then fails the structured-parameter rule.
        doc.Attributes["MemoryLayout"] = "Standard";
        doc.Members.Add(new OfflineAnalysisLogic.InterfaceMember { Section = "Input", Path = "p", Datatype = null! });
        audit.Inspect(Path.Combine(root, "FB_Throw.scl"), doc, null);
        var guideline = audit.Result();
        Assert.Empty(guideline["findings"]!.AsArray());
        Assert.Equal(0, (int)guideline["totalFindings"]!);
        Assert.All(guideline["rules"]!.AsArray(), r => Assert.Equal(0, (int)r!["blocksChecked"]!));
        var notRun = Assert.Single(guideline["notRun"]!.AsArray())!;
        Assert.Equal("*", (string?)notRun["rule"]);
        Assert.Equal("FB_Throw", (string?)notRun["blockName"]);
        Assert.StartsWith("Guideline analysis failed: ", (string)notRun["reason"]!, StringComparison.Ordinal);
    }

    [Fact]
    public void Clean_block_and_composition_blocks_follow_the_exceptions()
    {
        CopyAll();
        var guideline = Guideline();
        Assert.Empty(Rows(guideline, "FB_Axis"));
        Assert.Empty(Rows(guideline, "FB_DelayPulse"));
        var organizer = Assert.Single(Rows(guideline, "FC_Organizer"));
        AssertRow(organizer, Absolute, "RU", "warning", null, Line(Path.Combine(root, "FC_Organizer.scl"), "%Q4.0"), "%Q4.0");
        var main = Assert.Single(Rows(guideline, "OB_Main"));
        AssertRow(main, Absolute, "RU", "warning", null, Line(Path.Combine(root, "OB_Main.scl"), "%I0.0"), "%I0.0");
        Assert.Equal("OB OB_Main uses the absolute address %I0.0. Use a symbolic PLC tag or an interface parameter instead.", (string?)main["message"]);
        var db = Assert.Single(Rows(guideline, "Line_DB"));
        AssertRow(db, Optimized, "DA", "info", null, null, null);
        Assert.StartsWith("DB Line_DB does not use optimized block access.", (string)db["message"]!, StringComparison.Ordinal);
        Assert.Empty(Rows(guideline, "FB_TempEdge"));
    }

    [Fact]
    public void Rule_catalog_and_notRun_report_coverage()
    {
        CopyAll();
        var guideline = Guideline();
        Assert.Equal(new[] { "profiles", "source", "findings", "totalFindings", "truncated", "rules", "notRun", "scope" },
            guideline.Select(kv => kv.Key));
        Assert.Equal(Sios, (string?)guideline["source"]!["siosEntryId"]);
        var rules = guideline["rules"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.Equal(new[] { Optimized, ByValue, TempRead, Absolute, Global, Handshake }, rules.Select(r => (string?)r["id"]));
        Assert.Equal(new[] { "DA", "PE", "SE", "RU", "RU", "DA" }, rules.Select(r => (string?)r["domain"]));
        Assert.Equal(new[] { "DA003,PE003", "PE003,DA007", "SE002", "RU006", "RU004,DA005", "DA010,DA011,DA012,DA013,DA014" },
            rules.Select(r => string.Join(",", r["guidelineRules"]!.AsArray().Select(g => (string?)g))));
        Assert.All(rules, r => Assert.Equal(Sios, (string?)r["siosEntryId"]));
        Assert.Equal(new[] { 9, 6, 6, 8, 6, 2 }, rules.Select(r => (int)r["blocksChecked"]!));
        var notRun = Assert.Single(guideline["notRun"]!.AsArray())!;
        Assert.Equal(TempRead, (string?)notRun["rule"]);
        Assert.Equal("FB_TempEdge", (string?)notRun["blockName"]);
        Assert.Equal(Path.Combine(root, "FB_TempEdge.xml"), (string?)notRun["file"]);
        Assert.Equal("Only pure SCL blocks are checked; this block has LAD/FBD/STL/GRAPH networks.", (string?)notRun["reason"]);
        Assert.Equal(guideline["findings"]!.AsArray().Count, (int)guideline["totalFindings"]!);
        Assert.False((bool)guideline["truncated"]!);
    }

    [Fact]
    public void Instance_data_blocks_get_their_own_wording_and_skip_the_access_rule()
    {
        File.WriteAllText(Path.Combine(root, "IDB_X.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <Document><Engineering version="V17" /><SW.Blocks.InstanceDB ID="0"><AttributeList><InstanceOfName>FB_Axis</InstanceOfName>
            <MemoryLayout>Standard</MemoryLayout><Name>IDB_X</Name><Number>5</Number></AttributeList></SW.Blocks.InstanceDB></Document>
            """);
        Copy("Guideline", "FB_Axis.scl");
        File.WriteAllText(Path.Combine(root, "IDB_Axis.scl"),
            "DATA_BLOCK \"IDB_Axis\" : \"FB_Axis\"\n{ S7_Optimized_Access := 'FALSE' }\nVERSION : 0.1\nBEGIN\nEND_DATA_BLOCK\n");
        File.WriteAllText(Path.Combine(root, "DB_Typed.scl"),
            "DATA_BLOCK \"DB_Typed\" : \"UDT_Unknown\"\n{ S7_Optimized_Access := 'FALSE' }\nVERSION : 0.1\nBEGIN\nEND_DATA_BLOCK\n");
        File.WriteAllText(Path.Combine(root, "FB_User.scl"), "FUNCTION_BLOCK \"FB_User\"\nVERSION : 0.1\nVAR_OUTPUT\n    o : Bool;\n    p : Bool;\n" +
            "END_VAR\nBEGIN\n    #o := \"IDB_X\".Q;\n    #p := \"IDB_Axis\".done;\nEND_FUNCTION_BLOCK\n");
        var guideline = Guideline();
        Assert.Empty(Rows(guideline, "IDB_X"));
        Assert.Empty(Rows(guideline, "IDB_Axis"));
        AssertRow(Assert.Single(Rows(guideline, "DB_Typed")), Optimized, "DA", "info", null, null, null);
        var rows = Rows(guideline, "FB_User", Global);
        Assert.Equal(new[] {
            "FB FB_User reads the instance data block of another FB \"IDB_X\" directly (\"IDB_X\".Q). " + Reusable,
            "FB FB_User reads the instance data block of another FB \"IDB_Axis\" directly (\"IDB_Axis\".done). " + Reusable,
        }, rows.Select(r => (string?)r["message"]));
    }

    [Fact]
    public void Global_data_block_wording_and_call_actual_guard()
    {
        Copy("Guideline", "DB_Line.scl");
        File.WriteAllText(Path.Combine(root, "FC_Use.scl"), "FUNCTION \"FC_Use\" : Void\nVERSION : 0.1\nVAR_INPUT\n    i : Bool;\nEND_VAR\n" +
            "VAR_TEMP\n    tempFlag : Bool;\nEND_VAR\nBEGIN\n    \"FC_Fill\"(out => #tempFlag, data := \"Line_DB\");\n" +
            "    IF #tempFlag THEN\n        \"Line_DB\".run := #i;\n    END_IF;\nEND_FUNCTION\n");
        var rows = Rows(Guideline(), "FC_Use");
        var row = Assert.Single(rows);
        Assert.Equal("FC FC_Use accesses global data block \"Line_DB\" directly (\"Line_DB\"). " + Reusable, (string?)row["message"]);
    }

    [Fact]
    public void Named_actual_of_an_unknown_block_is_no_output_even_when_the_parameter_is_named_out()
    {
        Copy("Guideline", "DB_Line.scl");
        string file = Path.Combine(root, "FC_Use.scl");
        File.WriteAllText(file, "FUNCTION \"FC_Use\" : Void\nVERSION : 0.1\nVAR_INPUT\n    i : Bool;\nEND_VAR\n" +
            "VAR_TEMP\n    tempFlag : Bool;\nEND_VAR\nBEGIN\n    \"FC_Fill\"(out := #tempFlag, data := \"Line_DB\");\n" +
            "    IF #tempFlag THEN\n        \"Line_DB\".run := #i;\n    END_IF;\nEND_FUNCTION\n");
        var rows = Rows(Guideline(), "FC_Use");
        Assert.Equal(2, rows.Length);
        Assert.All(rows, r => Assert.Equal(file, (string?)r["file"]));
        AssertRow(rows[0], TempRead, "SE", "info", null, 10, "tempFlag");
        Assert.Equal("#tempFlag is read before it is assigned in this call. Assign every temporary variable before its first use.",
            (string?)rows[0]["message"]);
        AssertRow(rows[1], Global, "RU", "info", null, 10, "\"Line_DB\"");
        Assert.Equal("FC FC_Use accesses global data block \"Line_DB\" directly (\"Line_DB\"). " + Reusable, (string?)rows[1]["message"]);
    }

    [Fact]
    public void Named_input_reports_only_the_first_read_of_an_unassigned_temporary()
    {
        string file = Path.Combine(root, "FC_Inputs.scl");
        File.WriteAllText(file, "FUNCTION \"FC_Inputs\" : Void\nVERSION : 0.1\nVAR_TEMP\n" +
            "    tempFlag : Bool;\n    assigned : Bool;\n    filled : Bool;\n    flags : Array[0..1] of Bool;\nEND_VAR\nBEGIN\n" +
            "    #assigned := TRUE;\n    #flags[0] := TRUE;\n    \"FC_Fill\"(out => #filled);\n" +
            "    \"FC_Check\"(Input := #tempFlag);\n    \"FC_Check\"(Input := #tempFlag);\n" +
            "    \"FC_Check\"(Input := #assigned);\n    \"FC_Check\"(Input := #filled);\n    \"FC_Check\"(Input := #flags[0]);\nEND_FUNCTION\n");
        var row = Assert.Single(Rows(Guideline(), "FC_Inputs"));
        AssertRow(row, TempRead, "SE", "info", null, Line(file, "Input := #tempFlag"), "tempFlag");
        Assert.Equal("#tempFlag is read before it is assigned in this call. Assign every temporary variable before its first use.",
            (string?)row["message"]);
    }

    [Fact]
    public void Findings_are_truncated_without_touching_the_audit()
    {
        var text = new StringBuilder("FUNCTION_BLOCK \"FB_Many\"\nVERSION : 0.1\nVAR_OUTPUT\n    o : Int;\nEND_VAR\nBEGIN\n");
        for (int i = 1; i <= 2001; i++) text.Append("    #o := \"G").Append(i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture))
            .Append("\".x;\n");
        File.WriteAllText(Path.Combine(root, "FB_Many.scl"), text.Append("END_FUNCTION_BLOCK\n").ToString());
        var plain = EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: "");
        var profiled = EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: Profile);
        var guideline = profiled["guideline"]!;
        Assert.Equal(2000, guideline["findings"]!.AsArray().Count);
        Assert.Equal(2001, (int)guideline["totalFindings"]!);
        Assert.True((bool)guideline["truncated"]!);
        profiled.Remove("guideline");
        Assert.Equal(plain.ToJsonString(), profiled.ToJsonString());
    }

    [Fact]
    public void Malformed_operands_do_not_create_audit_failures()
    {
        string source = File.ReadAllText(Path.Combine(Fixtures, "Guideline", "FB_GuideXml.xml"))
            .Replace("<Address Area=\"Input\" Type=\"Bool\" BitOffset=\"3\" UId=\"83\" />", "", StringComparison.Ordinal)
            .Replace("<Component Name=\"MCP_RC_DB\" UId=\"36\" />", "", StringComparison.Ordinal)
            .Replace("<Component Name=\"Status\" UId=\"38\" />", "", StringComparison.Ordinal)
            .Replace("<Component Name=\"Ready\" UId=\"40\" />", "", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(root, "FB_Broken.xml"), source);
        var plain = EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: "");
        var profiled = EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: Profile);
        Assert.Equal(plain["failures"]!.ToJsonString(), profiled["failures"]!.ToJsonString());
        Assert.DoesNotContain(profiled["guideline"]!["findings"]!.AsArray(), f => (string?)f!["rule"] == Absolute);
    }
}
