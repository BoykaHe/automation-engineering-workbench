using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Tests.Shared;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

[Collection(BundleSelectionCollection.Name)]
public sealed class PlcReferenceAuditTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory),
        "tests/Host/TiaMcp.FoundationHost.Tests/Fixtures");
    private readonly string directory = Directory.CreateTempSubdirectory("reference-audit-").FullName;

    public PlcReferenceAuditTests()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Fixtures, "ReferenceAudit"), "*.xml"))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
    }

    public void Dispose() => Directory.Delete(directory, true);

    private JsonObject Query(string action, int offset = 0, int limit = 500) =>
        PlcOfflineReferences.Analyze(directory, action, "ignored target", 10, offset, limit);

    private static Dictionary<string, JsonObject> Symbols(JsonObject result) =>
        result["rows"]!.AsArray().OfType<JsonObject>().ToDictionary(row => (string)row["symbol"]!);

    private void Write(string name, string source) => File.WriteAllText(Path.Combine(directory, name), source);

    private void SclNetwork(string statements) => Write("More.s7dcl", $$"""
        FUNCTION_BLOCK More
            VAR_TEMP
                value : Real;
            END_VAR
            { S7_Language := "SCL" }
            NETWORK
                {{statements}}
            END_NETWORK
        END_FUNCTION_BLOCK
        """);

    [Theory, MemberData(nameof(B3HostPortsTests.Releases), MemberType = typeof(B3HostPortsTests))]
    public async Task Each_release_serves_and_executes_both_audit_actions(string release)
    {
        using var host = new DiscoveryFixture(release);
        foreach (string action in new[] { "unusedDefinitions", "readOnlyUnwritten" })
        {
            var usage = await host.Call("GetToolUsage", new { toolName = "AnalyzePlcReferences", operation = action });
            Assert.True((bool?)usage["ok"], usage["error"]?.ToJsonString());
            var args = usage["data"]!["example"]!["request"]!["params"]!["arguments"]!.AsObject();
            Assert.Equal(action, (string?)args["action"]);
            Assert.False(args.ContainsKey("target"));
            args["sourceDirectory"] = directory;
            var result = await host.Call("AnalyzePlcReferences", args);
            Assert.True((bool?)result["ok"], result["error"]?.ToJsonString());
            var data = result["data"]!["evidence"]!["data"]!;
            Assert.Equal(action, (string?)data["action"]);
            Assert.Contains(data["rows"]!.AsArray(), row => (string?)row!["symbol"] == (action == "unusedDefinitions" ? "\"Limit\"" : "\"Count\""));
        }
    }

    [Fact]
    public void Unused_definitions_name_their_export_and_include_only_top_level_definitions()
    {
        File.Copy(Path.Combine(Fixtures, "SimaticSd/21-xml/DB_B2_Io.xml"), Path.Combine(directory, "Other.xml"));
        var result = Query("unusedDefinitions");
        var rows = Symbols(result);
        Assert.Equal(13, rows.Count);
        Assert.Equal(new JsonObject { ["symbol"] = "\"Limit\"", ["kind"] = "constant", ["table"] = "ExchangeTags",
            ["file"] = "tags-v21.xml" }.ToJsonString(), rows["\"Limit\""].ToJsonString());
        Assert.Equal("tag", (string?)rows["\"电机/运行\""]["kind"]);
        Assert.Equal(new JsonObject { ["symbol"] = "\"DB_B2_Io\"", ["kind"] = "globalDb", ["db"] = "DB_B2_Io",
            ["file"] = "Other.xml" }.ToJsonString(), rows["\"DB_B2_Io\""].ToJsonString());
        Assert.Equal("globalDbMember", (string?)rows["\"DB_B2_Io\".\"Lamp\""]["kind"]);
        Assert.Equal("DB_B2_Std.xml", (string?)rows["\"DB_B2_Std\".\"Pos\""]["file"]);
        Assert.DoesNotContain("\"DB_B2_Std\".\"Pos\".\"X\"", rows.Keys);
        Assert.DoesNotContain("\"DB_B2_Std\"", rows.Keys);
        Assert.DoesNotContain("\"DB_B2_Std\".\"Count\"", rows.Keys);
        Assert.DoesNotContain("\"DB_B2_Std\".\"Ready\"", rows.Keys);
        Assert.DoesNotContain("\"LocalModule\"", rows.Keys);
        Assert.DoesNotContain("\"Count\"", rows.Keys);
    }

    [Fact]
    public void Read_only_rows_count_exact_reads_and_locate_the_first_read()
    {
        SclNetwork("#value := \"Count\";");
        var rows = Symbols(Query("readOnlyUnwritten"));
        Assert.Equal(2, rows.Count);
        Assert.Equal(new JsonObject { ["symbol"] = "\"Count\"", ["kind"] = "tag", ["readSites"] = 2,
            ["file"] = "FB_ReferenceAudit.xml" }.ToJsonString(), rows["\"Count\""].ToJsonString());
        Assert.Equal(new JsonObject { ["symbol"] = "\"DB_B2_Std\".\"Ready\"", ["kind"] = "globalDbMember",
            ["readSites"] = 1, ["file"] = "FB_ReferenceAudit.xml" }.ToJsonString(), rows["\"DB_B2_Std\".\"Ready\""].ToJsonString());
    }

    [Theory]
    [InlineData("\"DB_B2_Std\".Pos", "\"DB_B2_Std\".Pos.X")]
    [InlineData("\"DB_B2_Std\".Pos.X", "\"DB_B2_Std\".Pos")]
    [InlineData("\"DB_B2_Std\"", "\"DB_B2_Std\".Pos.X")]
    public void Writes_to_a_parent_or_member_exclude_the_read_path(string written, string read)
    {
        SclNetwork($"#value := {read};\n{written} := #value;");
        var rows = Symbols(Query("readOnlyUnwritten"));
        Assert.Equal(written == "\"DB_B2_Std\"" ? 1 : 2, rows.Count);
        Assert.Contains("\"Count\"", rows.Keys);
        Assert.DoesNotContain("\"DB_B2_Std\".\"Pos\"", Symbols(Query("unusedDefinitions")).Keys);
        if (written == "\"DB_B2_Std\"")
            Assert.DoesNotContain(Symbols(Query("unusedDefinitions")).Values, row => row["db"] != null);
    }

    [Fact]
    public void A_sibling_write_does_not_exclude_a_read_inside_the_same_structure()
    {
        SclNetwork("#value := \"DB_B2_Std\".Pos.X;\n\"DB_B2_Std\".Pos.Y := #value;");
        Assert.Contains("\"DB_B2_Std\".\"Pos\".\"X\"", Symbols(Query("readOnlyUnwritten")).Keys);
    }

    [Theory]
    [InlineData("%I0.1")]
    [InlineData("%IB2")]
    [InlineData("%IW4:P")]
    [InlineData("%ID8")]
    public void Inputs_and_constants_and_non_data_block_roots_are_excluded(string address)
    {
        var path = Path.Combine(directory, "tags-v21.xml");
        var table = XDocument.Load(path);
        table.Descendants("LogicalAddress").Single(e => e.Value == "%MW10").Value = address;
        table.Save(path);
        Write("Instance.s7dcl", "DATA_BLOCK Instance : _.FB_ReferenceAudit\nEND_DATA_BLOCK");
        SclNetwork("""
            #value := "Count";
            #value := "Limit";
            #value := "LocalModule";
            #value := "Instance".Count;
            #value := "FB_ReferenceAudit".Count;
            #value := "Missing";
            #value := "DB_B2_Std".Missing;
            """);
        Assert.Equal("\"DB_B2_Std\".\"Ready\"", Assert.Single(Symbols(Query("readOnlyUnwritten"))).Key);
        Assert.DoesNotContain("\"Limit\"", Symbols(Query("unusedDefinitions")).Keys);
    }

    [Fact]
    public void SimaticML_global_constant_scope_excludes_a_read_even_when_the_table_lists_a_tag()
    {
        var file = Path.Combine(directory, "FB_ReferenceAudit.xml");
        var fb = XDocument.Load(file);
        var access = fb.Descendants().Single(e => e.Name.LocalName == "Access" && (string?)e.Attribute("UId") == "27");
        access.SetAttributeValue("Scope", "GlobalConstant");
        access.ReplaceNodes(new XElement(access.Name.Namespace + "Constant", new XAttribute("Name", "Count")));
        fb.Save(file);
        Assert.DoesNotContain("\"Count\"", Symbols(Query("readOnlyUnwritten")).Keys);
    }

    [Theory]
    [InlineData("GlobalConstant", false)]
    [InlineData("LocalConstant", true)]
    public void LAD_named_constant_access_uses_only_the_global_definition(string scope, bool unused)
    {
        string table = Path.Combine(directory, "tags-v21.xml");
        Write("tags-v21.xml", File.ReadAllText(table).Replace("<Name>Limit</Name>", "<Name>max_value</Name>"));
        string rung = Path.Combine(directory, "constant.xml");
        Write("constant.xml", File.ReadAllText(rung).Replace("Scope=\"GlobalConstant\"", $"Scope=\"{scope}\""));
        Assert.Equal(unused, Symbols(Query("unusedDefinitions")).ContainsKey("\"max_value\""));
        var references = PlcOfflineReferences.Analyze(directory, "references", "\"MAX_VALUE\"", 10, 0, 500);
        Assert.Empty(references["rows"]!.AsArray());
        foreach (string action in new[] { "trace", "impact" })
            Assert.Empty(PlcOfflineReferences.Analyze(directory, action, "\"MAX_VALUE\"", 10, 0, 500)["rows"]!.AsArray());
    }

    [Theory]
    [InlineData("ReferenceAudit/FB_ReferenceAudit.xml", "Array[0..\"LIMIT\"] of Int", null)]
    [InlineData("SimaticSd/21-xml/UDT_B2_Point.xml", "String[\"limit\"]", null)]
    [InlineData("ReferenceAudit/DB_B2_Std.xml", "Int", "\"Limit\"")]
    [InlineData("ReferenceAudit/DB_B2_Std.xml", "Int", "ConstantName")]
    public void SimaticML_interface_types_and_start_values_reference_global_constants(string source, string datatype, string? start)
    {
        var doc = XDocument.Load(Path.Combine(Fixtures, source));
        var member = doc.Descendants().First(e => e.Name.LocalName == "Member");
        member.SetAttributeValue("Datatype", datatype);
        member.Elements().Where(e => e.Name.LocalName == "StartValue").Remove();
        if (start != null)
        {
            var value = new XElement(member.Name.Namespace + "StartValue", start == "ConstantName" ? "10" : start);
            if (start == "ConstantName") value.SetAttributeValue("ConstantName", "Limit");
            member.Add(value);
        }
        doc.Save(Path.Combine(directory, Path.GetFileName(source)));
        Assert.DoesNotContain("\"Limit\"", Symbols(Query("unusedDefinitions")).Keys);
    }

    [Theory]
    [InlineData("FB", "value : Array[0..\"LIMIT\"] of Int;", "", true)]
    [InlineData("UDT", "value : String[\"limit\"];", "", true)]
    [InlineData("FB", "value : Int := \"Limit\";", "", true)]
    [InlineData("DB", "value : Int;", "value := \"LIMIT\";", true)]
    [InlineData("DB", "value : Int;", "value :=\n    \"Limit\";", true)]
    [InlineData("FB", "value : Array[0..\n    \"Limit\"] of Int;", "", true)]
    [InlineData("DB", "\"Limit\" : String[20];", "\"Limit\" := '\"Limit\"'; // \"Limit\"", false)]
    [InlineData("FB", "value : Array[0..#\"Limit\"] of Int; // \"Limit\"", "", false)]
    [InlineData("FB", "value : String[\"Limited\"];", "", false)]
    [InlineData("FB", "value : Int; \"Limit\" : Int;", "", false)]
    [InlineData("FB", "\"Limit\" :\n    Int;", "", false)]
    [InlineData("FB", "\"Limit\" { S7_MLC := \"label}:text\" } :\n    Int;", "", false)]
    [InlineData("FB", "\"Other\"\"\" : Array[0..\"Limit\"] of Int;", "", true)]
    [InlineData("FB", "\"Other\" : Int :=\n    \"Limit\";", "", true)]
    public void SD_declarations_match_quoted_global_names(string kind, string member, string initializers, bool used)
    {
        string source = kind switch {
            "UDT" => $"TYPE\nAuditType : STRUCT\n{member}\nEND_STRUCT;\nEND_TYPE",
            "DB" => $"DATA_BLOCK AuditDB\nVAR\n{member}\nEND_VAR\n{initializers}\nEND_DATA_BLOCK",
            _ => $"FUNCTION_BLOCK AuditFB\nVAR\n{member}\nEND_VAR\nEND_FUNCTION_BLOCK"
        };
        Write("Declarations.s7dcl", source);
        Assert.Equal(!used, Symbols(Query("unusedDefinitions")).ContainsKey("\"Limit\""));
    }

    [Fact]
    public void A_shadowed_SD_export_does_not_supply_declaration_references()
    {
        Write("FB_ReferenceAudit.s7dcl", "FUNCTION_BLOCK FB_ReferenceAudit\nVAR\nvalue : Int := \"Limit\";\nEND_VAR\nEND_FUNCTION_BLOCK");
        var result = Query("unusedDefinitions");
        Assert.Contains("\"Limit\"", Symbols(result).Keys);
        Assert.Contains(result["coverage"]!["notRead"]!.AsArray(), row => (string?)row!["file"] == "FB_ReferenceAudit.s7dcl");
    }

    [Theory]
    [InlineData("\"FB_Motor\"")]
    [InlineData("fb_motor")]
    public void SD_SCL_call_resolves_the_InOut_actual_and_the_caller(string call)
    {
        Write("Motor.s7dcl", "FUNCTION_BLOCK FB_Motor\nVAR_IN_OUT\nIO : Word;\nEND_VAR\nEND_FUNCTION_BLOCK");
        SclNetwork($"{call}(io := \"Count\");\nUnknownInstruction(in := \"Other\");");
        var accesses = PlcOfflineReferences.Analyze(directory, "accesses", "\"Count\"", 10, 0, 500);
        var actual = Assert.Single(accesses["rows"]!.AsArray(), r => (string?)r!["block"] == "More.s7dcl")!;
        Assert.Equal("ReadWrite", (string?)actual["accessKind"]);
        Assert.Equal("callInOut", (string?)actual["writeKind"]);
        Assert.DoesNotContain("\"Count\"", Symbols(Query("readOnlyUnwritten")).Keys);
        // Only the operand of the unknown instruction stays open.
        Assert.Equal("One or more operand accesses could not be classified",
            (string?)Assert.Single(accesses["coverage"]!["notRead"]!.AsArray(), r => (string?)r!["file"] == "More.s7dcl")!["reason"]);
        var callees = PlcOfflineReferences.Analyze(directory, "callees", "More", 10, 0, 500);
        Assert.Equal("Motor.s7dcl", (string?)Assert.Single(callees["rows"]!.AsArray())!["callee"]);
        Assert.DoesNotContain(callees["unresolvedCalls"]!.AsArray(), r => (string?)r!["caller"] == "More.s7dcl");
        var impact = PlcOfflineReferences.Analyze(directory, "impact", "FB_Motor", 10, 0, 500);
        Assert.Equal("More.s7dcl", (string?)Assert.Single(impact["rows"]!.AsArray())!["block"]);
    }

    [Fact]
    public async Task Unused_definitions_requires_indexed_block_exports()
    {
        string tables = Directory.CreateDirectory(Path.Combine(directory, "Tables")).FullName;
        File.Copy(Path.Combine(directory, "tags-v21.xml"), Path.Combine(tables, "tags.xml"));
        using var host = new DiscoveryFixture("21");
        var result = await host.Call("AnalyzePlcReferences", new { sourceDirectory = tables, action = "unusedDefinitions" });
        Assert.False((bool?)result["ok"]);
        Assert.Equal("rejected-before-operation", (string?)result["meta"]!["outcome"]);
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]!["code"]);
        Assert.Contains("block exports", (string?)result["error"]!["message"], StringComparison.OrdinalIgnoreCase);
        Assert.Empty(PlcOfflineReferences.Analyze(tables, "readOnlyUnwritten", "", 10, 0, 10)["rows"]!.AsArray());
    }

    [Fact]
    public void Unknown_is_a_reference_and_excludes_a_read_just_as_an_InOut_write_does()
    {
        Write("Callee.s7dcl", "FUNCTION_BLOCK Callee\nVAR_IN_OUT\nPin : Bool;\nEND_VAR\nEND_FUNCTION_BLOCK");
        Write("Graph.s7dcl", """
            FUNCTION_BLOCK Graph
                VAR
                    inst : _.Callee;
                END_VAR
                { S7_Language := "FBD" }
                NETWORK
                    RUNG wire#powerrail
                        UnknownForm("Count")
                        UnknownForm("Limit")
                        #inst(Pin := "DB_B2_Std".Ready)
                    END_RUNG
                END_NETWORK
            END_FUNCTION_BLOCK
            """);
        var result = Query("readOnlyUnwritten");
        Assert.Equal(1, (int?)result["excludedForUnknownAccess"]);
        Assert.Empty(Symbols(result));
        Assert.DoesNotContain("\"Limit\"", Symbols(Query("unusedDefinitions")).Keys);
    }

    [Fact]
    public void A_typed_SD_global_DB_uses_the_completed_UDT_member_index()
    {
        File.Copy(Path.Combine(Fixtures, "SimaticSd/21/UDT_B2_Point.s7dcl"), Path.Combine(directory, "Point.s7dcl"));
        Write("Position.s7dcl", "DATA_BLOCK Position : _.UDT_B2_Point\nEND_DATA_BLOCK");
        SclNetwork("#value := \"Position\".X;");
        var rows = Symbols(Query("unusedDefinitions"));
        Assert.Equal("Position.s7dcl", (string?)rows["\"Position\".\"Y\""]["file"]);
        Assert.DoesNotContain("\"Position\".\"X\"", rows.Keys);
        Assert.Contains("\"Position\".\"X\"", Symbols(Query("readOnlyUnwritten")).Keys);
    }

    [Theory]
    [InlineData("unusedDefinitions")]
    [InlineData("readOnlyUnwritten")]
    public void Queries_page_results_and_report_their_own_coverage_limits(string action)
    {
        Write("External.scl", "FUNCTION External : Void\nBEGIN\n\"Count\" := INT_TO_WORD(\"Limit\");\nEND_FUNCTION");
        var all = Query(action);
        var page = Query(action, 1, 1);
        Assert.False((bool)all["safeToDelete"]!);
        Assert.False((bool)all["coverageComplete"]!);
        Assert.False((bool)all["dataComplete"]!);
        Assert.Equal("External.scl", (string?)Assert.Single(all["failures"]!.AsArray())!["file"]);
        Assert.Equal(all["rowCount"]!.GetValue<int>(), (int?)page["rowCount"]);
        Assert.True(JsonNode.DeepEquals(all["rows"]![1], Assert.Single(page["rows"]!.AsArray())));
        Assert.Equal((int)all["rowCount"]! > 2, (bool)page["hasMore"]!);
        var summary = Query("summary");
        Assert.Null(summary["notCovered"]);
        Assert.True(JsonNode.DeepEquals(summary["coverage"]!["notCovered"], all["coverage"]!["notCovered"]));
        string gaps = all["notCovered"]!.ToJsonString();
        foreach (var source in new[] { "HMI", "OPC UA", "PUT/GET", "web", "clock", "system memory", "Variant", "ANY", "DB_ANY", "PEEK",
            "POKE", "Serialize", "absolute", "overlapping tag addresses", ".scl", "STL", "GRAPH", "unclassified", "start values" })
            Assert.Contains(source, gaps, StringComparison.OrdinalIgnoreCase);
        if (action == "readOnlyUnwritten") Assert.Contains("\"Count\"", Symbols(all).Keys);
        if (action == "unusedDefinitions")
        {
            Assert.Contains("\"Limit\"", Symbols(all).Keys);
            Assert.Contains("other PLCs", gaps, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("unindexed blocks", gaps, StringComparison.OrdinalIgnoreCase);
            foreach (var scope in new[] { "UDT", "nested", "instance", "FB statics" }) Assert.Contains(scope, gaps, StringComparison.OrdinalIgnoreCase);
        }
    }
}
