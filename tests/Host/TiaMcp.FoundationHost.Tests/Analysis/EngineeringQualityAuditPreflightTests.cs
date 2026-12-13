using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Tests.Shared;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class EngineeringQualityAuditPreflightTests : IDisposable
{
    private const string Interface = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
    private const string SchemaFile = "SW.InterfaceSections_v5.xsd";
    private const string Schema = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" elementFormDefault="qualified">
          <xs:element name="Sections"><xs:complexType><xs:sequence>
            <xs:element name="Section"><xs:complexType><xs:attribute name="Name" use="required"/></xs:complexType></xs:element>
          </xs:sequence></xs:complexType></xs:element>
        </xs:schema>
        """;
    private readonly string root = Directory.CreateTempSubdirectory("audit-preflight-").FullName;
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static string Golden(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "Preflight", "golden", name + ".json")))!.ToJsonString();
    private static string SimaticSd => Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory),
        "tests/Host/TiaMcp.FoundationHost.Tests/Fixtures/SimaticSd");
    public void Dispose() => Directory.Delete(root, true);

    private string Copy(string name, string group = "Preflight")
    {
        string path = Path.Combine(root, name);
        File.Copy(Path.Combine(Fixtures, group, name), path);
        return path;
    }

    private string Schemas(string source = Schema)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, "Schemas")).FullName;
        File.WriteAllText(Path.Combine(path, SchemaFile), source);
        return path;
    }

    private JsonObject Audit(string schemaDirectory = "") =>
        EngineeringQualityAudit.Audit(root, "[]", "", 100, preflight: true, schemaDirectory: schemaDirectory);
    private static JsonNode Check(JsonNode report, string id) =>
        Assert.Single(report["preflight"]!["checks"]!.AsArray(), c => (string?)c!["id"] == id)!;
    private static IEnumerable<string?> NotRun(JsonNode result) => result["notRun"]!.AsArray().Select(n => (string?)n);
    private static IEnumerable<JsonObject> Findings(JsonNode report, string rule) =>
        report["findings"]!.AsArray().OfType<JsonObject>().Where(f => (string?)f["rule"] == rule);

    [Fact]
    public void Clean_directory_passes_all_three_checks()
    {
        Copy("FC_Add.scl");
        Copy("MCP_RC_FB.xml");
        var report = Audit();
        Assert.Empty(report["failures"]!.AsArray());
        Assert.True((bool)report["preflight"]!["passed"]!);
        Assert.True((bool)report["semanticScope"]!["semanticRules"]!);
        Assert.Equal(new[] { "syntax", "schemaAndNames", "semantic" }, report["preflight"]!["checks"]!.AsArray().Select(c => (string?)c!["id"]));
        Assert.All(report["preflight"]!["checks"]!.AsArray(), c => Assert.Equal("passed", (string?)c!["status"]));
        Assert.Contains("xsd: no schemaDirectory", NotRun(report["preflight"]!));
        Assert.Contains("SCL lint of .s7dcl / SimaticML SCL networks", NotRun(Check(report, "syntax")));
        Assert.Contains("block numbers of text sources", NotRun(Check(report, "schemaAndNames")));
    }

    [Fact]
    public void Scl_lint_errors_and_warnings_fail_the_syntax_check()
    {
        Copy("FC_AddBroken.scl");
        var report = Audit();
        Assert.False((bool)report["preflight"]!["passed"]!);
        Assert.Equal("failed", (string?)Check(report, "syntax")["status"]);
        var error = Assert.Single(Findings(report, "SCL001"));
        var warning = Assert.Single(Findings(report, "SCL003"));
        Assert.Equal(("error", 12), ((string?)error["severity"], (int)error["line"]!));
        Assert.Equal(("warning", 11), ((string?)warning["severity"], (int)warning["line"]!));
    }

    [Fact]
    public void Unparseable_xml_fails_the_syntax_check()
    {
        Copy("FC_Add.scl");
        File.WriteAllText(Path.Combine(root, "broken.xml"), "<Document>");
        var report = Audit();
        Assert.Single(report["failures"]!.AsArray());
        Assert.Equal("failed", (string?)Check(report, "syntax")["status"]);
        Assert.False((bool)report["preflight"]!["passed"]!);
    }

    [Fact]
    public void Xsd_issue_fails_schemaAndNames_with_a_line()
    {
        Copy("FC_Add.scl");
        File.WriteAllText(Path.Combine(root, "fragments.xml"), $"""
            <Document>
              <Sections xmlns="{Interface}"><Section Name="Input"/></Sections>
              <Sections xmlns="{Interface}"><Section/></Sections>
              <Sections xmlns="{Interface}"><Section/></Sections>
            </Document>
            """);
        var report = Audit(Schemas());
        var issues = Findings(report, "xsd").ToArray();
        Assert.Equal(new[] { 3, 4 }, issues.Select(f => (int)f["line"]!));
        Assert.All(issues, f => Assert.Equal("error", (string?)f["severity"]));
        Assert.Equal(2, (int)Check(report, "schemaAndNames")["findings"]!);
        Assert.Equal("failed", (string?)Check(report, "schemaAndNames")["status"]);
        Assert.False((bool)report["preflight"]!["passed"]!);
    }

    [Fact]
    public void Missing_schemaDirectory_is_reported_not_run()
    {
        Copy("MCP_RC_FB.xml");
        var report = Audit();
        Assert.Contains("xsd: no schemaDirectory", NotRun(report["preflight"]!));
        Assert.Empty(Findings(report, "xsd"));
    }

    [Fact]
    public void Duplicate_number_and_duplicate_name_fail_schemaAndNames()
    {
        string path = Copy("MCP_RC_FB.xml");
        Copy("MCP_RC_FB_Copy.xml");
        File.Copy(path, Path.Combine(root, "third.xml"));
        var report = Audit();
        Assert.Single(Findings(report, "duplicate-block-name"));
        Assert.NotEmpty(Findings(report, "duplicate-block-number"));
        Assert.All(Findings(report, "duplicate-block-number"), f => Assert.Equal("warning", (string?)f["severity"]));
        Assert.Equal("failed", (string?)Check(report, "schemaAndNames")["status"]);
    }

    [Theory, InlineData(true, true), InlineData(false, true), InlineData(true, false)]
    public void Duplicate_numbers_with_auto_number_on_both_are_skipped(bool firstAuto, bool secondAuto)
    {
        SetAuto(Copy("MCP_RC_FB.xml"), firstAuto);
        SetAuto(Copy("MCP_RC_FB_Copy.xml"), secondAuto);
        var report = Audit();
        Assert.Equal(firstAuto && secondAuto, (bool)report["preflight"]!["passed"]!);
        Assert.Equal(firstAuto && secondAuto ? 0 : 1, Findings(report, "duplicate-block-number").Count());

        static void SetAuto(string path, bool auto) =>
            File.WriteAllText(path, File.ReadAllText(path).Replace("<Number>", $"<AutoNumber>{(auto ? "true" : "false")}</AutoNumber><Number>"));
    }

    [Fact]
    public void Xsd_runs_on_udt_exports_and_skipped_fragments_are_listed_not_run()
    {
        string source = Path.Combine(SimaticSd, "21-xml/UDT_B2_Point.xml");
        File.Copy(source, Path.Combine(root, "point.xml"));
        File.Copy(source, Path.Combine(root, "duplicate.xml"));
        string schemas = Schemas();
        File.Move(Path.Combine(schemas, SchemaFile), Path.Combine(schemas, "SW.InterfaceSections_v4.xsd"));
        var report = Audit(schemas);
        Assert.Equal(1, (int)report["blocksInspected"]!);
        Assert.Single(Findings(report, "duplicate-block-name"));
        Assert.Contains("xsd: 2 fragments without an exact schema", NotRun(Check(report, "schemaAndNames")));
        Assert.Contains("xsd: no fragment validated", NotRun(Check(report, "schemaAndNames")));
    }

    [Fact]
    public void Text_and_xml_exports_of_the_same_udt_share_the_name_check()
    {
        foreach (string file in new[] { "21-xml/UDT_B2_Point.xml", "21/UDT_B2_Point.s7dcl", "21/UDT_B2_Point.s7res" })
            File.Copy(Path.Combine(SimaticSd, file), Path.Combine(root, Path.GetFileName(file)));
        var report = Audit();
        Assert.Single(Findings(report, "duplicate-block-name"));
        Assert.Empty(Findings(report, "duplicate-block-number"));
        Assert.Equal(0, (int)Check(report, "syntax")["findings"]!);
        Assert.Contains("block numbers of text sources", NotRun(Check(report, "schemaAndNames")));
        Assert.False((bool)report["preflight"]!["passed"]!);
    }

    [Fact]
    public void Empty_directory_does_not_pass_the_preflight()
    {
        var report = Audit();
        Assert.Equal(0, (int)report["blocksInspected"]!);
        Assert.False((bool)report["preflight"]!["passed"]!);
    }

    [Fact]
    public void Only_blocks_in_the_same_number_space_conflict()
    {
        foreach (string type in new[] { "FB", "FC", "OB", "ArrayDB", "GlobalDB", "InstanceDB" })
        {
            string block = $"<SW.Blocks.{type}><AttributeList><Name>Block_{type}</Name><Number>1</Number></AttributeList></SW.Blocks.{type}>";
            File.WriteAllText(Path.Combine(root, type + ".xml"), "<Document>" + block + "</Document>");
        }
        var report = Audit();
        var conflicts = Findings(report, "duplicate-block-number").ToArray();
        Assert.Equal(3, conflicts.Length);
        Assert.All(conflicts, f => Assert.Contains("DB 1", (string)f["message"]!));
    }

    [Fact]
    public void Info_findings_are_counted_and_truncation_prevents_a_pass()
    {
        string path = Copy("FC_Add.scl");
        File.AppendAllText(path, "\n// TODO\n");
        var clean = Audit();
        Assert.True((bool)clean["preflight"]!["passed"]!);
        Assert.Equal(1, (int)Check(clean, "syntax")["findings"]!);
        File.AppendAllText(path, string.Concat(Enumerable.Repeat("// TODO\n", 2000)));
        var truncated = Audit();
        Assert.False((bool)truncated["preflight"]!["passed"]!);
        Assert.Equal("passed", (string?)Check(truncated, "syntax")["status"]);
        Assert.Equal(2001, (int)Check(truncated, "syntax")["findings"]!);
        Assert.Equal(2000, truncated["findings"]!.AsArray().Count);
        Assert.Contains("findings truncated", NotRun(truncated["preflight"]!));
    }

    [Fact]
    public void File_truncation_is_reported_with_a_clean_inspected_block()
    {
        Copy("FC_Add.scl");
        for (int i = 0; i < 1000; i++)
            File.WriteAllText(Path.Combine(root, $"metadata-{i}.aml"), "<CAEXFile/>");
        var report = Audit();
        Assert.Equal(1, (int)report["blocksInspected"]!);
        Assert.Equal(1000, (int)report["filesInspected"]!);
        Assert.Contains("files truncated (>1000)", NotRun(report["preflight"]!));
        Assert.False((bool)report["preflight"]!["passed"]!);
    }

    [Fact]
    public void Skipped_semantic_cases_are_counted_in_notRun()
    {
        Copy("FB_CaseNamed.xml", "SemanticAudit");
        var report = Audit();
        int count = report["semanticScope"]!["skipped"]!.AsArray().Count;
        Assert.True(count > 0);
        Assert.Contains($"semantic: {count} skipped", NotRun(report["preflight"]!));
    }

    [Fact]
    public void SchemaDirectory_without_preflight_is_refused()
    {
        var error = Assert.Throws<AdapterPreconditionException>(() =>
            EngineeringQualityAudit.Audit(root, "[]", "", 100, schemaDirectory: Schemas()));
        Assert.Equal("schemaDirectory", error.ParamName);
        Assert.Contains("schemaDirectory belongs to preflight", error.Message);
    }

    [Fact]
    public void Bad_schemaDirectory_is_refused_before_file_work()
    {
        foreach (string path in new[] { "relative", Path.Combine(root, "missing"), Schemas("<xs:schema") })
            Assert.Equal("schemaDirectory", Assert.Throws<AdapterPreconditionException>(() => Audit(path)).ParamName);
        var first = Assert.Throws<AdapterPreconditionException>(() =>
            EngineeringQualityAudit.Audit(Path.Combine(root, "absent-exports"), "[]", "", 100, preflight: true, schemaDirectory: "relative"));
        Assert.Equal("schemaDirectory", first.ParamName);
        string invalid = Schemas(Schema.Replace("xs:sequence", "xs:notASequence"));
        Assert.Equal("schemaDirectory", Assert.Throws<AdapterPreconditionException>(() => Audit(invalid)).ParamName);
        string schemas = Schemas();
        if (OperatingSystem.IsWindows())
            Assert.Equal("schemaDirectory", Assert.Throws<AdapterPreconditionException>(() => Audit(schemas.Substring(2))).ParamName);
        File.WriteAllText(Path.Combine(schemas, "dependency.xsd"), "<Document/>");
        Assert.Equal("schemaDirectory", Assert.Throws<AdapterPreconditionException>(() => Audit(schemas)).ParamName);
    }

    [Fact]
    public void Semantic_finding_fails_the_semantic_check()
    {
        Copy("FB_TempTimer.xml", "SemanticAudit");
        var report = Audit();
        Assert.Equal(2, Findings(report, "stateful-on-temp").Count());
        Assert.Equal("failed", (string?)Check(report, "semantic")["status"]);
        Assert.False((bool)report["preflight"]!["passed"]!);
    }

    [Fact]
    public void Style_findings_do_not_fail_the_preflight()
    {
        Copy("FC_Add.scl");
        var report = Audit();
        Assert.Single(Findings(report, "block-comment"));
        Assert.False((bool)report["qualityPassed"]!);
        Assert.True((bool)report["preflight"]!["passed"]!);
    }

    [Theory, InlineData("Preflight", "preflight"), InlineData("SimaticMl/17", "simaticml-17")]
    public void Default_output_is_byte_identical_without_preflight(string group, string goldenName)
    {
        string directory = Path.GetFullPath(Path.Combine(Fixtures, group));
        string pathPrefix = JsonSerializer.Serialize(directory + Path.DirectorySeparatorChar)[1..^1];
        foreach (bool semantic in new[] { false, true })
        {
            var omitted = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semantic);
            var disabled = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semantic, preflight: false);
            Assert.Equal(omitted.ToJsonString(), disabled.ToJsonString());
            Assert.Equal(Golden(goldenName + (semantic ? "-semantic" : "-default")),
                disabled.ToJsonString().Replace(pathPrefix, "$FIXTURE/", StringComparison.Ordinal));
            Assert.False(disabled.ContainsKey("preflight"));
            Assert.DoesNotContain(disabled["findings"]!.AsArray(), f => (string?)f!["rule"] is "xsd" or "duplicate-block-number"
                || ((string)f["rule"]!).StartsWith("SCL", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Tool_wrapper_passes_preflight_and_schemaDirectory()
    {
        using var scope = Host.HardwareContract.UseRelease("17");
        Copy("MCP_RC_FB.xml");
        var tool = new Host.QualityAuditTools();
        const string summary = "Audit executed. Inspect qualityPassed, dataComplete, findings and notEvaluated rules";
        var disabled = tool.AuditEngineeringExportsV4(root, preflight: false).Structured()!;
        Assert.Equal(summary + ".", (string?)disabled["data"]!["summary"]);
        var result = tool.AuditEngineeringExportsV4(root, preflight: true, schemaDirectory: Schemas()).Structured()!;
        Assert.True((bool)result["ok"]!);
        Assert.Equal(summary + " and data.preflight.passed, checks and notRun.", (string?)result["data"]!["summary"]);
        Assert.NotEmpty(Findings(result["data"]!, "xsd"));
        Assert.Equal("failed", (string?)Check(result["data"]!, "schemaAndNames")["status"]);
        var refusal = tool.AuditEngineeringExportsV4(root, preflight: true, schemaDirectory: "relative").Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)refusal["error"]?["code"]);
        Assert.Equal("/schemaDirectory", (string?)refusal["error"]?["details"]?["parameter"]);
        Assert.Equal("not-started", (string?)refusal["meta"]?["execution"]);
    }

    [Fact]
    public void Validate_output_is_unchanged_after_the_schema_loading_split()
    {
        string file = Path.Combine(root, "interface.xml");
        File.WriteAllText(file, $"<Document>\n<Sections xmlns='{Interface}'><Section Name='Input'/></Sections>\n</Document>");
        var report = PlcSchemaValidation.Validate(file, Schemas());
        var expected = new JsonObject {
            ["validatedFragments"] = new JsonArray(new JsonObject { ["element"] = "{" + Interface + "}Sections", ["sourceLine"] = 2,
                ["schema"] = SchemaFile, ["schemaSha256"] = PlcDocumentEditing.HashText(Schema), ["passed"] = true }),
            ["skippedFragments"] = new JsonArray(), ["issues"] = new JsonArray(), ["errorCount"] = 0, ["warningCount"] = 0,
            ["issuesTruncated"] = false, ["fragmentSchemasPassed"] = true, ["wholeDocumentValidated"] = false, ["nativeImportValidated"] = false,
            ["networkAccessed"] = false,
            ["scope"] = "Only recognized interface/network fragments against supplied local XSDs. No full Document, cross-object semantic, CPU, native " +
                "import or compilation validation. No missing schema is treated as a pass."
        };
        Assert.Equal(expected.ToJsonString(), report.ToJsonString());
    }

    [Theory]
    [InlineData("v5", "<Section/>", "xsd-invalid")]
    [InlineData("v6", "<Section Name='Input'/>", "xsd-unknown-version")]
    public void Validate_keeps_base_diagnostics_for_invalid_and_unsupported_fragments(string version, string section, string goldenName)
    {
        string file = Path.Combine(root, "interface.xml");
        string ns = "http://www.siemens.com/automation/Openness/SW/Interface/" + version;
        File.WriteAllText(file, $"<Document>\n<Sections xmlns='{ns}'>{section}</Sections>\n</Document>");
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            Assert.Equal(Golden(goldenName), PlcSchemaValidation.Validate(file, Schemas()).ToJsonString());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }
}
