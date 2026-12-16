using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Tests.Shared;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

[Collection(BundleSelectionCollection.Name)]
public sealed class SimaticSdReferenceTests : IDisposable
{
    private static string Fixtures => Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory),
        "tests/Host/TiaMcp.FoundationHost.Tests/Fixtures/SimaticSd");
    private static string Sd => Path.Combine(Fixtures, "21");
    private static string Xml => Path.Combine(Fixtures, "21-xml");
    private readonly string directory = Directory.CreateTempSubdirectory("sd-references-").FullName;
    public void Dispose() => Directory.Delete(directory, true);

    private static JsonObject Query(string directory, string action, string target = "") =>
        PlcOfflineReferences.Analyze(directory, action, target, 10, 0, 500);
    private static JsonObject[] Rows(JsonObject result) => result["rows"]!.AsArray().OfType<JsonObject>().ToArray();
    private static JsonArray Gaps(JsonObject result) => result["coverage"]!["notRead"]!.AsArray();
    private static IEnumerable<JsonObject> Sites(string path) =>
        Rows(Query(path, "blocks")).SelectMany(b => b["referenceSites"]!.AsArray().OfType<JsonObject>());
    private static string SiteKey(JsonObject s) => string.Join(" ", s["blockName"], s["network"], s["symbol"], s["accessKind"], s["writeKind"]).TrimEnd();
    private static PlcOfflineReferences.ReferenceIndex Index(string path)
    {
        var index = new PlcOfflineReferences.ReferenceIndex();
        foreach (string file in Directory.GetFiles(path).Where(p => Path.GetExtension(p) is ".xml" or ".s7dcl").OrderDescending(StringComparer.Ordinal))
            index.Read(file, Path.GetFileName(file));
        index.Complete();
        return index;
    }

    private void Copy(string from, string name) => File.Copy(Path.Combine(from, name), Path.Combine(directory, name));
    private void Write(string name, string source) => File.WriteAllText(Path.Combine(directory, name), source);

    [Theory]
    [InlineData("SCL", "TON", "#t", "VAR")]
    [InlineData("SCL", "TOF_LTIME", "#t", "VAR")]
    [InlineData("SCL", "TP_TIME", "#t", "VAR")]
    [InlineData("SCL", "F_TRIG", "#t", "VAR_TEMP")]
    [InlineData("LAD", "R_TRIG", "#t", "VAR")]
    [InlineData("LAD", "TONR", "#t", "VAR")]
    [InlineData("LAD", "Bool", "#t.TON{ t := Time }", "VAR")]
    [InlineData("LAD", "IEC_LTIMER", "#t", "VAR")]
    [InlineData("LAD", "IEC_DCOUNTER", "#t", "VAR")]
    [InlineData("LAD", "IEC_COUNTER", "#t", "VAR")]
    [InlineData("LAD", "CTU_SINT", "#t", "VAR")]
    [InlineData("LAD", "CTD", "#t", "VAR")]
    [InlineData("LAD", "ctud_udint", "#t", "VAR_IN_OUT")]
    [InlineData("FBD", "Bool", "\"T1\"", "VAR")]
    public void IEC_instances_keep_their_operands_without_creating_call_edges(string language, string type, string call, string section)
    {
        Write("T1.s7dcl", "DATA_BLOCK T1 : TON_TIME\nEND_DATA_BLOCK");
        string invocation = call + "(IN := \"X\", Q => \"Y\")";
        Write("Caller.s7dcl", $$"""
            FUNCTION_BLOCK Caller
                {{section}}
                    t : {{type}};
                END_VAR
                { S7_Language := "{{language}}" }
                NETWORK
                    {{(language == "SCL" ? invocation + ";" : "RUNG\n" + invocation + "\nEND_RUNG")}}
                END_NETWORK
            END_FUNCTION_BLOCK
            """);
        var result = Query(directory, "summary");
        Assert.Empty(result["failures"]!.AsArray());
        Assert.Equal(0, (int?)Rows(result).Single(b => (string?)b["name"] == "Caller")["explicitCalls"]);
        Assert.Empty(result["unresolvedCalls"]!.AsArray());
        Assert.Empty(Rows(Query(directory, "unresolved")));
        Assert.Empty(Rows(Query(directory, "callees", "Caller")));
        var sites = Sites(directory).ToArray();
        Assert.Equal(new[] { "\"X\"", "\"Y\"" }, sites.Select(s => (string?)s["symbol"]));
        Assert.Equal(new[] { "Read", "Write" }, sites.Select(s => (string?)s["accessKind"]));
        Assert.Equal("callOutput", (string?)sites[1]["writeKind"]);
        if (language == "SCL") Assert.Empty(Gaps(result));
        else Assert.Equal("parameter direction not verified", (string?)Assert.Single(Gaps(result))!["reason"]);
    }

    [Theory]
    [InlineData("\"TON\"", "TON", "#inst")]
    [InlineData("_.TON_x", "TON_x", "#inst")]
    [InlineData("Bool", "TON", "#inst.\"TON\"")]
    [InlineData("Bool", "TON_x", "#inst._.TON_x")]
    [InlineData("\"TON\"", "TON", "\"Db\"")]
    [InlineData("_.TON_x", "TON_x", "\"Db\"")]
    public void User_instance_types_keep_the_call_and_callee_pin_direction(string declaration, string fb, string call)
    {
        Write("FB.s7dcl", $"FUNCTION_BLOCK \"{fb}\"\nVAR_IN_OUT\nPin : Bool;\nEND_VAR\nEND_FUNCTION_BLOCK");
        Write("DB.s7dcl", $"DATA_BLOCK Db : {declaration}\nEND_DATA_BLOCK");
        Write("Caller.s7dcl", InstanceCaller("inst : " + declaration + ";", call));
        var result = Query(directory, "callees", "Caller");
        Assert.Equal("FB.s7dcl", (string?)Assert.Single(Rows(result))["callee"]);
        Assert.Empty(result["unresolvedCalls"]!.AsArray());
        Assert.Empty(Gaps(result));
        Assert.Equal("callInOut", (string?)Assert.Single(Sites(directory))["writeKind"]);
    }

    private static string InstanceCaller(string declaration, string call) => $$"""
        FUNCTION_BLOCK Caller
        VAR
            {{declaration}}
        END_VAR
        { S7_Language := "FBD" }
        NETWORK
            RUNG wire#powerrail
                {{call}}(Pin := "Actual")
            END_RUNG
        END_NETWORK
        END_FUNCTION_BLOCK
        """;

    [Theory]
    [InlineData("\"TON\"", "TON")]
    [InlineData("TSEND_C", "TSEND_C")]
    [InlineData("MC_Power", "MC_Power")]
    [InlineData("FB_S42_Scl", "FB_S42_Scl")]
    public void Missing_instance_DB_type_keeps_the_unresolved_call(string declaration, string expectedType)
    {
        Write("DB.s7dcl", $"DATA_BLOCK Db : {declaration}\nEND_DATA_BLOCK");
        Write("Caller.s7dcl", InstanceCaller("unused : Bool;", "\"Db\""));
        var result = Query(directory, "summary");
        Assert.Empty(result["failures"]!.AsArray());
        var unresolved = Assert.Single(result["unresolvedCalls"]!.AsArray())!;
        Assert.Equal(expectedType, (string?)unresolved["name"]);
        Assert.Equal("Not in supplied exports (may be a system instruction or missing block)", (string?)unresolved["reason"]);
        Assert.Equal(1, (int?)Rows(result).Single(b => (string?)b["name"] == "Caller")["explicitCalls"]);
        Assert.Equal("parameter direction not verified", (string?)Assert.Single(Gaps(result))!["reason"]);
        // "Pin" is no known input and the interface is not exported, so the pin can be an InOut.
        Assert.Equal("Unknown", (string?)Sites(directory).Single(s => (string?)s["symbol"] == "\"Actual\"")["accessKind"]);
    }

    [Theory]
    [InlineData("TSEND_C", "#inst")]
    [InlineData("MC_Power", "#inst")]
    [InlineData("TON_TIME", "\"Db\"")]
    [InlineData("\"UserFB\"", "#inst.MC_Power")]
    public void Bare_system_instance_types_keep_only_the_parameter_direction_gap(string declaration, string call)
    {
        Write("DB.s7dcl", $"DATA_BLOCK Db : {declaration}\nEND_DATA_BLOCK");
        Write("Caller.s7dcl", InstanceCaller("inst : " + declaration + ";", call));
        AssertSystemInstruction();
    }

    private void AssertSystemInstruction()
    {
        var result = Query(directory, "summary");
        Assert.Empty(result["failures"]!.AsArray());
        Assert.Empty(result["unresolvedCalls"]!.AsArray());
        Assert.Equal(0, (int?)Rows(result).Single(b => (string?)b["name"] == "Caller")["explicitCalls"]);
        Assert.Equal("parameter direction not verified", (string?)Assert.Single(Gaps(result))!["reason"]);
        // "Pin" is no known input and the interface is not exported, so the pin can be an InOut.
        Assert.Equal("Unknown", (string?)Sites(directory).Single(s => (string?)s["symbol"] == "\"Actual\"")["accessKind"]);
    }

    [Fact]
    public void Undeclared_local_instance_named_TON_keeps_the_missing_type_reason()
    {
        Write("Caller.s7dcl", InstanceCaller("unused : Bool;", "#TON"));
        var result = Query(directory, "summary");
        var unresolved = Assert.Single(result["unresolvedCalls"]!.AsArray())!;
        Assert.Equal("TON", (string?)unresolved["name"]);
        Assert.Equal("The declared FB type of the multi-instance is required", (string?)unresolved["reason"]);
        Assert.Equal("parameter direction not verified", (string?)Assert.Single(Gaps(result))!["reason"]);
    }

    [Fact]
    public void Nested_local_instance_uses_the_type_of_the_full_interface_path()
    {
        Write("FB.s7dcl", "FUNCTION_BLOCK Worker\nVAR_IN_OUT\nPin : Bool;\nEND_VAR\nEND_FUNCTION_BLOCK");
        Write("Caller.s7dcl", InstanceCaller("group : Struct;\n\"child.inst\" : _.Worker;\nEND_STRUCT;", "#group.\"child.inst\""));
        var result = Query(directory, "callees", "Caller");
        Assert.Equal("FB.s7dcl", (string?)Assert.Single(Rows(result))["callee"]);
        Assert.Empty(result["unresolvedCalls"]!.AsArray());
        Assert.Empty(Gaps(result));
        Assert.Equal("callInOut", (string?)Assert.Single(Sites(directory))["writeKind"]);
    }

    [Theory]
    [InlineData("TON_TIME")]
    [InlineData("TSEND_C")]
    public void System_instance_arrays_keep_the_index_read_and_only_the_parameter_direction_gap(string type)
    {
        Write("Caller.s7dcl", InstanceCaller($"timers : Array[0..3] of {type};", "#timers[\"Index\" + ABS(#i)]"));
        AssertSystemInstruction();
        Assert.Equal("Read", (string?)Sites(directory).Single(s => (string?)s["symbol"] == "\"Index\"")["accessKind"]);
    }

    [Fact]
    public void Variable_index_on_a_user_instance_array_keeps_the_dynamic_call_gap()
    {
        Write("Caller.s7dcl", InstanceCaller("workers : Array[0..3] of \"TON\";", "#workers[#i]"));
        var result = Query(directory, "callees", "Caller");
        Assert.Empty(Rows(result));
        Assert.Empty(result["unresolvedCalls"]!.AsArray());
        Assert.Contains(Gaps(result), g => (string?)g!["reason"] == "Indirect/dynamic call is not classified");
    }

    [Fact]
    public void Known_callee_enable_pins_have_standard_directions()
    {
        Copy(Sd, "FB_B2_Scl.s7dcl");
        string source = File.ReadAllText(Path.Combine(Sd, "FB_B2_Fbd.s7dcl"));
        Write("FB_B2_Fbd.s7dcl", source.Replace("Enable :=", "en :=").Replace("Busy =>", "ENO =>"));
        var result = Query(directory, "blocks");
        // The called FB has an unresolved call of its own.
        Assert.All(Gaps(result), g => Assert.Equal("FB_B2_Scl.s7dcl", (string?)g!["file"]));
        var caller = Rows(result).Single(b => (string?)b["name"] == "FB_B2_Fbd");
        Assert.Single(caller["callees"]!.AsArray());
        var pins = caller["referenceSites"]!.AsArray().Where(s => (int?)s!["network"] == 2).ToArray();
        Assert.Equal(new[] { "Read", "Write" }, pins.Select(s => (string?)s!["accessKind"]));
        Assert.Equal("callOutput", (string?)pins[1]!["writeKind"]);
    }

    [Theory]
    [InlineData("s7dcl")]
    [InlineData("xml")]
    public void Typed_data_blocks_resolve_members_after_all_declarations_are_read(string typeFormat)
    {
        string typeFile = "0_Type." + typeFormat;
        File.Copy(Path.Combine(typeFormat == "xml" ? Xml : Sd, "UDT_B2_Point." + typeFormat), Path.Combine(directory, typeFile));
        Write("A.s7dcl", "DATA_BLOCK A : _.UDT_B2_Point\nEND_DATA_BLOCK");
        Write("B.s7dcl", "DATA_BLOCK B : Array[0..3] of Int\nEND_DATA_BLOCK");
        var index = Index(directory);
        Assert.Equal(2, index.Entries.Count);
        Assert.All(index.Entries, e => Assert.Equal("SW.Blocks.GlobalDB", e.Kind));
        Assert.Equal(new[] { "Valid", "X", "Y" }, index.Entries.Single(e => e.Name == "A").Members.Order(StringComparer.Ordinal));
        Assert.Contains(index.NotRead, n => (string?)n!["file"] == typeFile);
    }

    [Fact]
    public void SD_coverage_applies_only_when_an_SD_block_is_indexed()
    {
        Copy(Xml, "FB_B2_Fbd.xml");
        var xml = Query(directory, "summary");
        Copy(Sd, "FB_B2_Fbd.s7dcl");
        var superseded = Query(directory, "summary");
        Assert.Equal((string?)xml["scope"], (string?)superseded["scope"]);
        Assert.True(JsonNode.DeepEquals(xml["coverage"]!["notCovered"], superseded["coverage"]!["notCovered"]));
        Assert.DoesNotContain(superseded["coverage"]!["notCovered"]!.AsArray(), n => ((string)n!).Contains("multi-assign-coil", StringComparison.Ordinal));
        Assert.Equal("FB_B2_Fbd.s7dcl", (string?)Assert.Single(Gaps(superseded))!["file"]);
        Copy(Sd, "FB_B2_Scl.s7dcl");
        var mixed = Query(directory, "summary");
        Assert.Contains(".s7dcl", (string?)mixed["scope"]);
        Assert.Contains(mixed["coverage"]!["notCovered"]!.AsArray(), n =>
            ((string)n!).Contains(".%X0", StringComparison.Ordinal) && ((string)n!).Contains("multi-assign-coil", StringComparison.Ordinal));
    }

    [Fact]
    public void Network_read_failure_discards_only_the_failed_file_and_its_partial_counts()
    {
        var index = new PlcOfflineReferences.ReferenceIndex();
        var doc = OfflineAnalysisLogic.ParseFile(Path.Combine(Sd, "FB_B2_Fbd.s7dcl"));
        var failed = new PlcOfflineReferences.Entry { Id = "Broken.s7dcl", Name = "Broken" };
        index.Entries.Add(failed);
        // The second network has a source line without its file location.
        doc.Networks[1].FileLineNumbers = new List<int>();
        index.ReadSdNetworks(failed, doc.Networks, index.ByName(), doc.Members.ToLookup(m => m.Path));
        index.Read(Path.Combine(Sd, "FC_B2_Calc.s7dcl"), "FC_B2_Calc.s7dcl");
        index.Complete();
        Assert.Equal("FC_B2_Calc", Assert.Single(index.Entries).Name);
        Assert.Equal(1, index.ClassifiedNetworks);
        var failure = Assert.Single(index.Failures)!;
        Assert.Equal("Broken.s7dcl", (string?)failure["file"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)failure["reason"]));
        Assert.True(JsonNode.DeepEquals(failure, Assert.Single(index.NotRead)));
    }

    [Fact]
    public void Native_V21_calls_sites_and_lines_match_the_export()
    {
        var result = Query(Sd, "summary");
        Assert.Empty(result["failures"]!.AsArray());
        Assert.True((bool)result["inputParsedCompletely"]!);
        Assert.Equal(7, (int?)result["indexedBlocks"]);
        Assert.Equal(5, (int?)result["coverage"]!["classifiedNetworks"]);
        var gap = Assert.Single(Gaps(result))!;
        Assert.Equal("UDT_B2_Point.s7dcl", (string?)gap["file"]);
        Assert.Equal("UDT (TYPE) is not indexed", (string?)gap["reason"]);
        Assert.Empty(result["unresolvedCalls"]!.AsArray());
        Assert.Empty(Rows(Query(Sd, "unreachable")));
        Assert.Contains(".s7dcl", (string?)result["scope"]);
        Assert.Contains(result["coverage"]!["notCovered"]!.AsArray(), g => (string?)g == "text SCL external sources (.scl)");
        var fbd = Rows(Query(Sd, "blocks")).Single(b => (string?)b["name"] == "FB_B2_Fbd");
        Assert.Equal(7, (int?)fbd["line"]);
        Assert.Equal("line", fbd.Last().Key);
        Assert.Equal(10, (int?)Assert.Single(fbd["callers"]!.AsArray())!["line"]);
        Assert.Equal(23, (int?)Assert.Single(fbd["callees"]!.AsArray())!["line"]);

        foreach (var (caller, callee, network, line) in new[] {
            ("OB_B2_Cyclic", "FB_B2_Fbd", 1, 10), ("FB_B2_Fbd", "FB_B2_Scl", 2, 23), ("FB_B2_Scl", "FC_B2_Calc", 1, 25) })
        {
            var edge = Assert.Single(Rows(Query(Sd, "callees", caller)));
            Assert.Equal(caller + ".s7dcl", (string?)edge["caller"]);
            Assert.Equal(callee + ".s7dcl", (string?)edge["callee"]);
            Assert.Equal(network, (int?)edge["network"]);
            Assert.Equal(network - 1, (int?)edge["networkIndex"]);
            Assert.Equal(line, (int?)edge["line"]);
            Assert.Equal("line", edge.Last().Key);
            Assert.Equal(edge.ToJsonString(), Assert.Single(Rows(Query(Sd, "callers", callee))).ToJsonString());
        }

        string[] expected = {
            "FB_B2_Fbd 1 \"DB_B2_Std\".\"Run\" Read @15", "FB_B2_Fbd 1 \"B2_Start\" Read @16", "FB_B2_Fbd 1 \"B2_Lamp\" Write assign @17",
            "FB_B2_Fbd 2 \"DB_B2_Std\".\"Ready\" Read @24", "FB_B2_Fbd 2 \"DB_B2_Io\".\"Lamp\" Write callOutput @25",
            "FB_B2_Scl 1 \"B2_Start\" Read @24", "FB_B2_Scl 1 \"DB_B2_Std\".\"Count\" Read @25", "FB_B2_Scl 1 \"B2_Out\" Write stAssign @27",
            "FB_B2_Scl 1 \"DB_B2_Io\".\"Result\" Write stAssign @28", "FB_B2_Scl 1 \"DB_B2_Std\".\"Speed\" Read @28" };
        var sites = Sites(Sd).ToArray();
        Assert.Equal(expected.Order(), sites.Select(s => SiteKey(s) + " @" + s["line"]).Order());
        Assert.All(sites, s =>
        {
            Assert.Equal("line", s.Last().Key);
            Assert.Equal("", (string?)s["networkTitle"]);
            Assert.Equal((string?)s["blockName"] == "FB_B2_Fbd" ? "FBD" : "SCL", (string?)s["language"]);
        });
        var lamp = Assert.Single(Rows(Query(Sd, "accesses", "\"DB_B2_Io\".\"Lamp\"")));
        Assert.Equal("callOutput", (string?)lamp["writeKind"]);
        Assert.Equal(25, (int?)lamp["line"]);
        var db = Index(Sd).Entries.Single(e => e.Name == "DB_B2_Std");
        Assert.Contains("Label", db.Members);
        Assert.Empty(db.Symbols);
    }

    [Fact]
    public void V21_text_and_XML_have_identical_edges_sites_and_coil_identity()
    {
        static IEnumerable<string> Edges(string path) => Rows(Query(path, "blocks")).SelectMany(block => block["callees"]!.AsArray()
            .Select(edge => block["name"] + " " + Path.GetFileNameWithoutExtension((string?)edge!["callee"]) + " " + edge["network"])).Order();
        Assert.Equal(Edges(Xml), Edges(Sd));
        Assert.Equal(Sites(Xml).Select(SiteKey).Order(), Sites(Sd).Select(SiteKey).Order());
        static string? Coil(string path) => Index(path).Entries.SelectMany(e => e.Symbols).Single(s => s.WriteKind == "assign").CoilSuffix;
        Assert.Equal("", Coil(Xml));
        Assert.Equal(Coil(Xml), Coil(Sd));
        Assert.All(Sites(Xml), site => Assert.False(site.ContainsKey("line")));
    }

    [Fact]
    public void Same_folder_prefers_only_successfully_indexed_XML_blocks_and_audit_uses_the_same_sites()
    {
        foreach (string file in Directory.GetFiles(Sd)) Copy(Sd, Path.GetFileName(file));
        Copy(Xml, "FB_B2_Fbd.xml");
        // A UDT XML with the same basename as the SD FC cannot supersede the FC.
        File.Copy(Path.Combine(Xml, "UDT_B2_Point.xml"), Path.Combine(directory, "FC_B2_Calc.xml"));
        var result = Query(directory, "blocks");
        Assert.Equal(7, (int?)result["indexedBlocks"]);
        Assert.Equal("FC_B2_Calc.xml", (string?)Assert.Single(result["failures"]!.AsArray())!["file"]);
        Assert.Contains(Gaps(result), g => (string?)g!["file"] == "FB_B2_Fbd.s7dcl"
            && (string?)g["reason"] == "Same block also supplied as SimaticML; SimaticML indexed");
        Assert.Empty(result["unresolvedCalls"]!.AsArray());
        Assert.Equal(Sites(Xml).Select(SiteKey).Order(), Sites(directory).Select(SiteKey).Order());
        var audit = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semanticRules: true);
        Assert.DoesNotContain(audit["findings"]!.AsArray(), f => (string?)f!["rule"] == "multi-assign-coil");
        Assert.Contains(audit["findings"]!.AsArray(), f => (string?)f!["rule"] == "duplicate-block-name");
        Assert.Contains(audit["semanticScope"]!["semanticNotCovered"]!.AsArray(), g =>
            (string?)g!["block"] == "OB_B2_Cyclic.s7dcl" && (string?)g["reason"] == "Missing OB SecondaryType");

        string other = Directory.CreateDirectory(Path.Combine(directory, "other")).FullName;
        File.Copy(Path.Combine(Sd, "FB_B2_Fbd.s7dcl"), Path.Combine(other, "FB_B2_Fbd.s7dcl"));
        Assert.Contains(Query(directory, "summary")["unresolvedCalls"]!.AsArray(), c => (string?)c!["name"] == "FB_B2_Fbd"
            && ((string)c["reason"]!).Contains("Ambiguous", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_global_instance_DB_keeps_the_OB_call_unresolved_at_its_source_line()
    {
        foreach (string file in Directory.GetFiles(Sd).Where(p => Path.GetFileName(p) != "FB_B2_Fbd_DB.s7dcl")) Copy(Sd, Path.GetFileName(file));
        var call = Assert.Single(Query(directory, "summary")["unresolvedCalls"]!.AsArray())!;
        Assert.Equal("OB_B2_Cyclic.s7dcl", (string?)call["caller"]);
        Assert.Equal("FB_B2_Fbd_DB", (string?)call["name"]);
        Assert.Contains("Not in supplied exports", (string)call["reason"]!);
        Assert.Equal(10, (int?)call["line"]);
    }

    [Fact]
    public void V20_LAD_has_three_networks_and_only_local_operands()
    {
        string path = Path.Combine(Fixtures, "20");
        var result = Query(path, "blocks");
        Assert.True((bool)result["inputParsedCompletely"]!);
        Assert.Empty(result["failures"]!.AsArray());
        Assert.Empty(Gaps(result));
        Assert.Empty(result["unresolvedCalls"]!.AsArray());
        Assert.Equal(3, (int?)result["coverage"]!["classifiedNetworks"]);
        Assert.Equal(3, Rows(result).Length);
        Assert.Empty(Sites(path));
        Assert.Contains(Rows(result), r => (string?)r["kind"] == "SW.Blocks.InstanceDB" && (string?)r["name"] == "FB_S42_Scl_DB");
        var doc = OfflineAnalysisLogic.ParseFile(Path.Combine(path, "FC_S42_Lad.s7dcl"));
        Assert.Contains(doc.Members, m => m.Section == "Input" && m.Path == "In1");
        Assert.DoesNotContain("MLC_", doc.Networks[0].Title);
        Assert.NotEmpty(doc.Networks[0].Title);
    }

    [Fact]
    public void Unsupported_networks_and_unrecognized_operands_produce_coverage_gaps()
    {
        Write("Gaps.s7dcl", """
            FUNCTION "Gaps" : Void
            { S7_Language := "STL" }
            NETWORK
                A "Other"
            END_NETWORK
            { S7_Language := "LAD" }
            NETWORK
                RUNG wire#powerrail
                    UnknownForm("Probe")
                    Contact(%M10.0)
                    #timer.TON{ t := Time }(PT := #"B", ET => )
                END_RUNG
            END_NETWORK
            END_FUNCTION
            """);
        var result = Query(directory, "blocks");
        Assert.Empty(result["failures"]!.AsArray());
        Assert.Contains(Gaps(result), g => (int?)g!["network"] == 1 && (string?)g["reason"] == "STL network source is missing or not classified");
        Assert.Contains(Gaps(result), g => (int?)g!["network"] == 2 && (string?)g["reason"] == "One or more operand accesses could not be classified");
        Assert.Contains(Gaps(result), g => (int?)g!["network"] == 2 && (string?)g["reason"] == "Absolute address has no symbol");
        var site = Assert.Single(Sites(directory));
        Assert.Equal("\"Probe\"", (string?)site["symbol"]);
        Assert.Equal("Unknown", (string?)site["accessKind"]);
    }

    [Fact]
    public void Trace_and_impact_follow_the_V21_network_and_global_instance_call()
    {
        const string ready = "\"DB_B2_Std\".\"Ready\"";
        var hop = Assert.Single(Rows(Query(Sd, "trace", ready)));
        Assert.Equal("\"DB_B2_Io\".\"Lamp\"", (string?)hop["to"]);
        Assert.Equal("FB_B2_Fbd", (string?)hop["blockName"]);
        Assert.Equal(2, (int?)hop["network"]);
        Assert.Equal("callOutput", (string?)hop["viaWriteKind"]);
        var impact = Rows(Query(Sd, "impact", ready));
        Assert.Equal(new[] { "reader", "caller" }, impact.Select(r => (string?)r["kind"]));
        Assert.Equal(new[] { "FB_B2_Fbd", "OB_B2_Cyclic" }, impact.Select(r => (string?)r["blockName"]));
    }

    [Theory]
    [InlineData("FBD", "ReadWrite", "callInOut")]
    [InlineData("SCL", "ReadWrite", "callInOut")]
    public void Named_actual_uses_the_callee_interface_in_graphical_and_SCL_networks(string language, string kind, string? write)
    {
        bool fbd = language == "FBD";
        Copy(Sd, fbd ? "FB_B2_Fbd.s7dcl" : "FB_B2_Scl.s7dcl");
        string callee = fbd ? "FB_B2_Scl.xml" : "FC_B2_Calc.xml";
        var xml = XDocument.Load(Path.Combine(Xml, callee));
        var sections = xml.Descendants().Where(e => e.Name.LocalName == "Section");
        var parameter = sections.Single(s => (string?)s.Attribute("Name") == "Input").Elements()
            .Single(m => (string?)m.Attribute("Name") == (fbd ? "Enable" : "B"));
        parameter.Remove();
        sections.Single(s => (string?)s.Attribute("Name") == "InOut").Add(parameter);
        xml.Save(Path.Combine(directory, callee));
        var result = Query(directory, "accesses", fbd ? "\"DB_B2_Std\".\"Ready\"" : "\"DB_B2_Std\".\"Count\"");
        var actual = Assert.Single(Rows(result));
        Assert.Equal(kind, (string?)actual["accessKind"]);
        Assert.Equal(write, (string?)actual["writeKind"]);
        // The called FB has an unresolved call of its own.
        Assert.All(Gaps(result), g => Assert.Equal("FB_B2_Scl.xml", (string?)g!["file"]));
    }

    [Fact]
    public void SCL_named_input_is_read_with_the_callee_export_and_unknown_without_it()
    {
        Copy(Sd, "FB_B2_Scl.s7dcl");
        JsonObject Accesses() => Query(directory, "accesses", "\"DB_B2_Std\".\"Count\"");
        var unknown = Accesses();
        Assert.Single(unknown["unresolvedCalls"]!.AsArray());
        Copy(Xml, "FC_B2_Calc.xml");
        var known = Accesses();
        Assert.Empty(known["unresolvedCalls"]!.AsArray());
        foreach (var (result, kind, gaps) in new[] { (unknown, "Unknown", 1), (known, "Read", 0) })
        {
            var actual = Assert.Single(Rows(result));
            Assert.Equal(kind, (string?)actual["accessKind"]);
            Assert.Null(actual["writeKind"]);
            Assert.Equal(gaps, Gaps(result).Count);
        }
    }

    [Fact]
    public void Missing_callee_interface_is_unknown_with_one_network_gap()
    {
        Copy(Sd, "FB_B2_Fbd.s7dcl");
        var result = Query(directory, "accesses", "\"DB_B2_Std\".\"Ready\"");
        Assert.Equal("Unknown", (string?)Assert.Single(Rows(result))["accessKind"]);
        var gap = Assert.Single(Gaps(result))!;
        Assert.Equal(2, (int?)gap["network"]);
        Assert.Equal("parameter direction not verified", (string?)gap["reason"]);
    }

    [Fact]
    public void Constant_index_and_quoted_component_have_the_same_coil_suffix_as_XML()
    {
        const string field = "Lamp.1";
        const string form = "Coil( \"B2_Lamp\" )";
        var source = File.ReadAllText(Path.Combine(Sd, "FB_B2_Fbd.s7dcl"));
        Write("Text.s7dcl", source.Replace(form, """Coil( "B2_Lamp"."Lamp.1"[INT#16#0A] )"""));
        var xml = XDocument.Load(Path.Combine(Xml, "FB_B2_Fbd.xml"));
        var root = xml.Descendants().Single(e => e.Name.LocalName == "Component" && (string?)e.Attribute("Name") == "B2_Lamp");
        var ns = root.Name.Namespace;
        root.AddAfterSelf(new XElement(ns + "Component", new XAttribute("Name", field), new XAttribute("AccessModifier", "Array"),
            new XElement(ns + "Access", new XAttribute("Scope", "TypedConstant"), new XElement(ns + "Constant",
                new XElement(ns + "ConstantType", "Int"), new XElement(ns + "ConstantValue", "INT#16#0A")))));
        xml.Save(Path.Combine(directory, "Other.xml"));
        var coils = Index(directory).Entries.SelectMany(e => e.Symbols).Where(s => s.WriteKind == "assign").ToArray();
        Assert.Equal(2, coils.Length);
        Assert.All(coils, s => Assert.Equal(".\"Lamp.1\"[10]", s.CoilSuffix));
    }

    [Theory]
    [InlineData("LAD")]
    [InlineData("FBD")]
    public void MOVE_remains_a_part_when_a_user_FC_is_named_Move(string language)
    {
        Write("Move.s7dcl", "FUNCTION Move : Void\nEND_FUNCTION");
        Write("Caller.s7dcl", $$"""
            FUNCTION Caller : Void
            { S7_Language := "{{language}}" }
            NETWORK
                RUNG wire#powerrail
                    MOVE(in := "Source", out1 => "Destination")
                END_RUNG
            END_NETWORK
            END_FUNCTION
            """);
        var graph = Query(directory, "callees", "Caller");
        Assert.Equal(2, (int?)graph["indexedBlocks"]);
        Assert.Empty(Rows(graph));
        Assert.Empty(graph["unresolvedCalls"]!.AsArray());
        Assert.Empty(Gaps(graph));
        var sites = Sites(directory);
        Assert.Equal(new (string, string, string?)[] {
            ("\"Source\"", "Read", null), ("\"Destination\"", "Write", "partOutput")
        }, sites.Select(s => ((string)s["symbol"]!, (string)s["accessKind"]!, (string?)s["writeKind"])));
    }

    [Fact]
    public void Subscripts_are_reads_and_dynamic_or_sliced_coils_have_no_exact_suffix()
    {
        Write("Paths.s7dcl", """
            FUNCTION "Paths" : Void
            { S7_Language := "FBD" }
            NETWORK
                RUNG "Head"
                    Coil("Outputs"["Index"]."Field")
                    SCoil("Set")
                    RCoil("Reset")
                    Coil("Sliced".%X0)
                    I_Contact("NormallyClosed")
                    P_Trig("Memory")
                    GT_Contact{ SrcType := Int }( in1 := "A", in2 := "B" )
                    MOVE(in := "A", out1 => "Result")
                END_RUNG
            END_NETWORK
            END_FUNCTION
            """);
        var index = Index(directory);
        Assert.Empty(index.NotRead);
        var sites = Assert.Single(index.Entries).Symbols;
        Assert.Equal(12, sites.Count);
        Assert.All(sites.Where(s => s.WriteKind == "assign"), s => Assert.Null(s.CoilSuffix));
        Assert.Equal(new[] { "\"Outputs\".\"Field\"", "\"Sliced\"" }, sites.Where(s => s.WriteKind == "assign").Select(s => s.Name));
        Assert.Equal("Read", sites.Single(s => s.Root == "Index").AccessKind);
        Assert.Equal("set", sites.Single(s => s.Root == "Set").WriteKind);
        Assert.Equal("reset", sites.Single(s => s.Root == "Reset").WriteKind);
        Assert.Equal("partOutput", sites.Single(s => s.Root == "Result").WriteKind);
        Assert.All(sites.Where(s => s.Root is "A" or "B" or "NormallyClosed"), s => Assert.Equal("Read", s.AccessKind));
        // P_TRIG keeps the last state of the signal in its operand.
        Assert.Equal("ReadWrite", sites.Single(s => s.Root == "Memory").AccessKind);
    }

    [Fact]
    public void SCL_preserves_lines_across_comments_and_skips_strings_locals_and_formal_pins()
    {
        Write("Strings.s7dcl", """
            FUNCTION "Strings" : Void
            { S7_Language := "SCL" }
            NETWORK
                #"B" := '"Ignored"';
                (*
                "Ignored" := "Other";
                *)
                "DB"."Value"["Offset"] := "FC"("Input" := "Tag//name", Out => "Output");
                #text := 'it$'s // "Ignored"'; "After" := TRUE;
            END_NETWORK
            END_FUNCTION
            """);
        var sites = Sites(directory).ToArray();
        Assert.Equal(new[] { "\"DB\".\"Value\"", "\"Offset\"", "\"Tag//name\"", "\"Output\"", "\"After\"" }, sites.Select(s => (string?)s["symbol"]));
        Assert.Equal(new string?[] { "stAssign", null, null, "callOutput", "stAssign" }, sites.Select(s => (string?)s["writeKind"]));
        Assert.Equal(new[] { 8, 8, 8, 8, 9 }, sites.Select(s => (int)s["line"]!));
    }

    [Theory, MemberData(nameof(B3HostPortsTests.Releases), MemberType = typeof(B3HostPortsTests))]
    public async Task Tool_usage_and_SD_accesses_are_available_on_each_host_release(string release)
    {
        using var host = new DiscoveryFixture(release);
        var usage = await host.Call("GetToolUsage", new { toolName = "AnalyzePlcReferences" });
        Assert.True((bool?)usage["ok"]);
        Assert.Contains(".s7dcl", (string?)usage["data"]!["description"]);
        var result = await host.Call("AnalyzePlcReferences", new { sourceDirectory = Sd, action = "accesses", target = "\"B2_Out\"" });
        Assert.True((bool?)result["ok"], result["error"]?.ToJsonString());
        var site = Assert.Single(result["data"]!["evidence"]!["data"]!["rows"]!.AsArray())!;
        Assert.Equal("stAssign", (string?)site["writeKind"]);
        Assert.Equal(27, (int?)site["line"]);
    }

    [Fact]
    public void Semantic_SCL_finding_in_SD_reports_the_file_line()
    {
        string source = File.ReadAllText(Path.Combine(Sd, "FB_B2_Scl.s7dcl"));
        Write("FB_B2_Scl.s7dcl", source.Replace("\"B2_Out\" := #Cnt;", "CASE #Cnt OF 0: #Cnt := 9; END_CASE;"));
        var audit = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semanticRules: true);
        var warning = Assert.Single(audit["findings"]!.AsArray(), f => (string?)f!["rule"] == "state-machine-deadend" && (string?)f["severity"] == "warning")!;
        Assert.Equal(27, (int?)warning["line"]);
        Assert.Equal(1, (int?)warning["network"]);
    }
}
