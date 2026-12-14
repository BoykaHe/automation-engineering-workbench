using System.Text;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Tests.Shared;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class EngineeringGuidelineUnifiedTests : IDisposable
{
    private const string Unified = "wincc-unified", Both = "plc-core,wincc-unified", Sios = "109827603";
    private const string Legacy = "guide-unified-legacy-api", TagInLoop = "guide-unified-tag-in-loop", Blocking = "guide-unified-blocking";
    private const string Unknown = "Set guidelineProfile to plc-core, wincc-unified or library-unit, combine them with commas (for example "
        + "plc-core,library-unit), or leave it empty.";
    private const string BatchAdvice = " Read or write these tags together as one tag set outside the loop.";
    private const string UnifiedScope = "Unified script hints read .js and .hmi.js files in this directory after the WinCC Unified engineering "
        + "guideline (SIOS 109827603) and the HMI style guide (SIOS 81318674). They are syntactic, never run a script and do not read scripts "
        + "stored in screen or YAML files.";
    private readonly string root = Directory.CreateTempSubdirectory("audit-guideline-unified-").FullName;
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static string ReadActualValue => Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory),
        "content", "reference", "tool-examples", "languages", "ReadActualValue.hmi.js");
    public void Dispose() => Directory.Delete(root, true);

    private string In(string name) => Path.Combine(root, name);

    private void CopyPlc()
    {
        foreach (string file in Directory.GetFiles(Path.Combine(Fixtures, "Guideline")).Where(f => !f.EndsWith(".md", StringComparison.Ordinal)))
            File.Copy(file, In(Path.GetFileName(file)));
    }

    private void CopyScripts()
    {
        foreach (string file in Directory.GetFiles(Path.Combine(Fixtures, "GuidelineUnified")).Where(f => !f.EndsWith(".md", StringComparison.Ordinal)))
            File.Copy(file, In(Path.GetFileName(file)));
        File.Copy(Path.Combine(Fixtures, "Migration", "legacy-leftovers.js"), In("legacy-leftovers.js"));
        File.Copy(Path.Combine(Fixtures, "Migration", "unified-clean.js"), In("unified-clean.js"));
        File.Copy(ReadActualValue, In("ReadActualValue.hmi.js"));
    }

    private JsonObject Audit(string profile, string? directory = null) =>
        EngineeringQualityAudit.Audit(directory ?? root, "[]", "", 100, guidelineProfile: profile);

    private JsonObject Guideline(string profile = Unified) => Audit(profile)["guideline"]!.AsObject();

    private static JsonObject[] Rows(JsonObject guideline, string block, string? rule = null) => guideline["findings"]!.AsArray().OfType<JsonObject>()
        .Where(f => (string?)f["blockName"] == block && (rule == null || (string?)f["rule"] == rule)).ToArray();

    private static int Line(string file, string text) =>
        Array.FindIndex(File.ReadAllLines(file), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    private static void AssertRow(JsonObject row, string rule, string domain, string severity, int line, string? symbol, string? message = null)
    {
        Assert.Equal(rule, (string?)row["rule"]);
        Assert.Equal(domain, (string?)row["domain"]);
        Assert.Equal(Sios, (string?)row["siosEntryId"]);
        Assert.Equal(severity, (string?)row["severity"]);
        Assert.Equal(line, (int?)row["line"]);
        Assert.Equal(symbol, (string?)row["symbol"]);
        if (message != null) Assert.Equal(message, (string?)row["message"]);
        var keys = new[] { "file", "blockName", "line", "rule", "domain", "siosEntryId", "severity", "symbol", "message" };
        Assert.Equal(keys.Where(row.ContainsKey), row.Select(kv => kv.Key));
    }

    private static JsonObject[] NotRun(JsonObject guideline) => guideline["notRun"]!.AsArray().OfType<JsonObject>().ToArray();

    [Fact]
    public void Default_and_plc_core_outputs_ignore_script_files()
    {
        CopyPlc();
        string plain = Audit("").ToJsonString(), plc = Audit("plc-core").ToJsonString();
        CopyScripts();
        Assert.Equal(plain, Audit("").ToJsonString());
        Assert.Equal(plc, Audit("plc-core").ToJsonString());
    }

    public static IEnumerable<object[]> Directories() =>
        new[] { "GuidelineUnified", "Guideline", "Preflight", "SemanticAudit", "SimaticMl/17", "SimaticMl/21" }.Select(d => new object[] { d });

    [Theory, MemberData(nameof(Directories))]
    public void Guideline_output_is_separate_from_the_audit(string group)
    {
        string directory = Path.GetFullPath(Path.Combine(Fixtures, group));
        if (group == "GuidelineUnified")
        {
            CopyScripts();
            directory = root;
        }
        foreach (bool semantic in new[] { false, true })
        foreach (bool preflight in new[] { false, true })
        {
            var plain = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semantic, preflight, guidelineProfile: "");
            foreach (string profile in new[] { Unified, Both })
            {
                var profiled = EngineeringQualityAudit.Audit(directory, "[]", "", 100, semantic, preflight, guidelineProfile: profile);
                Assert.Equal("guideline", profiled.Last().Key);
                foreach (string key in new[] { "qualityPassed", "findings", "totalFindings", "failures", "dataComplete" })
                    Assert.Equal(plain[key]!.ToJsonString(), profiled[key]!.ToJsonString());
                profiled.Remove("guideline");
                Assert.Equal(plain.ToJsonString(), profiled.ToJsonString());
            }
        }
    }

    [Theory, InlineData("wincc-unified", new[] { Unified }), InlineData("wincc-unified,plc-core", new[] { "plc-core", Unified }),
        InlineData(" wincc-unified , plc-core , wincc-unified ", new[] { "plc-core", Unified })]
    public void Accepted_profiles_are_returned_in_canonical_order(string value, string[] expected) =>
        Assert.Equal(expected, Guideline(value)["profiles"]!.AsArray().Select(p => (string?)p));

    [Theory, InlineData("WinCC-Unified"), InlineData("wincc-unified,"), InlineData("unified")]
    public void Unknown_profiles_are_refused(string value)
    {
        var error = Assert.Throws<AdapterPreconditionException>(() => Audit(value));
        Assert.Equal("guidelineProfile", error.ParamName);
        Assert.Equal(Unknown + " (Parameter 'guidelineProfile')", error.Message);
    }

    [Fact]
    public void Reserved_profile_after_wincc_unified_is_refused()
    {
        var error = Assert.Throws<AdapterPreconditionException>(() => Audit("wincc-unified,safety-f"));
        Assert.Equal("Guideline profile safety-f is reserved for a later release. Use plc-core, wincc-unified or library-unit, "
            + "or combine them with commas. (Parameter 'guidelineProfile')",
            error.Message);
    }

    [Fact]
    public void Tool_wrapper_serves_the_scripts_section_and_refuses_unknown_names()
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        CopyScripts();
        var tool = new Host.QualityAuditTools();
        var refusal = tool.AuditEngineeringExportsV4(root, guidelineProfile: "unified").Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)refusal["error"]?["code"]);
        Assert.Equal("/guidelineProfile", (string?)refusal["error"]?["details"]?["parameter"]);
        Assert.Equal("not-started", (string?)refusal["meta"]?["execution"]);
        var result = tool.AuditEngineeringExportsV4(root, guidelineProfile: Unified).Structured()!;
        Assert.True((bool)result["ok"]!);
        Assert.Equal("Audit executed. Inspect qualityPassed, dataComplete, findings and notEvaluated rules. Read data.guideline for guideline "
            + "hints; they do not affect qualityPassed.", (string?)result["data"]!["summary"]);
        Assert.Equal(5, (int)result["data"]!["guideline"]!["scripts"]!["filesFound"]!);
    }

    [Fact]
    public void Combined_profiles_keep_the_plc_core_section_and_append_script_hints()
    {
        CopyPlc();
        CopyScripts();
        var plc = Guideline("plc-core");
        var both = Guideline(Both);
        Assert.Equal(new[] { "profiles", "source", "scripts", "findings", "totalFindings", "truncated", "rules", "notRun", "scope" },
            both.Select(kv => kv.Key));
        Assert.Equal(plc["source"]!.ToJsonString(), both["source"]!.ToJsonString());
        var rules = both["rules"]!.AsArray();
        Assert.Equal(9, rules.Count);
        Assert.Equal(plc["rules"]!.ToJsonString(), new JsonArray(rules.Take(6).Select(r => r!.DeepClone()).ToArray()).ToJsonString());
        var findings = both["findings"]!.AsArray().OfType<JsonObject>().ToArray();
        int firstScript = Array.FindIndex(findings, f => ((string)f["rule"]!).StartsWith("guide-unified-", StringComparison.Ordinal));
        Assert.True(firstScript > 0);
        Assert.All(findings.Skip(firstScript), f => Assert.StartsWith("guide-unified-", (string)f["rule"]!, StringComparison.Ordinal));
        Assert.Equal(plc["findings"]!.ToJsonString(), new JsonArray(findings.Take(firstScript).Select(f => f.DeepClone()).ToArray()).ToJsonString());
        Assert.Equal((string)plc["scope"]! + " " + UnifiedScope, (string?)both["scope"]);

        var alone = Guideline();
        Assert.Equal(new[] { "profiles", "scripts", "findings", "totalFindings", "truncated", "rules", "notRun", "scope" }, alone.Select(kv => kv.Key));
        Assert.All(alone["findings"]!.AsArray(), f => Assert.StartsWith("guide-unified-", (string)f!["rule"]!, StringComparison.Ordinal));
        Assert.Equal(UnifiedScope, (string?)alone["scope"]);
        var unifiedRules = alone["rules"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.Equal(new[] { Legacy, TagInLoop, Blocking }, unifiedRules.Select(r => (string?)r["id"]));
        Assert.Equal(new[] { "ES", "PE", "PE" }, unifiedRules.Select(r => (string?)r["domain"]));
        Assert.All(unifiedRules, r => Assert.Equal(Sios, (string?)r["siosEntryId"]));
        Assert.All(unifiedRules, r => Assert.Empty(r["guidelineRules"]!.AsArray()));
        Assert.Equal(new[] { 5, 4, 4 }, unifiedRules.Select(r => (int)r["blocksChecked"]!));
        var scripts = alone["scripts"]!;
        Assert.Equal("""[{"siosEntryId":"109827603","document":"WinCC Unified Engineering Guideline"},"""
            + """{"siosEntryId":"81318674","document":"HMI Styleguide"}]""", scripts["sources"]!.ToJsonString());
        Assert.Equal((5, 5, 4), ((int)scripts["filesFound"]!, (int)scripts["filesRead"]!, (int)scripts["parsed"]!));
        Assert.False((bool)alone["truncated"]!);
    }

    [Fact]
    public void Tag_access_in_loops_is_reported_once_per_outermost_loop()
    {
        CopyScripts();
        string file = In("TagLoops.hmi.js");
        var rows = Rows(Guideline(), "TagLoops");
        Assert.Equal(new[] { TagInLoop, TagInLoop, TagInLoop }, rows.Select(r => (string?)r["rule"]));
        Assert.All(rows, r => Assert.Equal(file, (string?)r["file"]));
        AssertRow(rows[0], TagInLoop, "PE", "warning", Line(file, "Tags(\"Recipe_\""), null, "Tags() is called once per iteration of the for loop on "
            + "line " + Line(file, "for (let i = 0;") + " (2 calls in the loop)." + BatchAdvice);
        AssertRow(rows[1], TagInLoop, "PE", "warning", Line(file, "HMIRuntime.Tags(name)"), null, "Tags() is called once per iteration of the "
            + ".forEach() callback on line " + Line(file, "names.forEach") + " (1 call in the loop)." + BatchAdvice);
        AssertRow(rows[2], TagInLoop, "PE", "warning", Line(file, "Tags(\"Line_Speed\")"), "Line_Speed", "Tags() is called once per iteration of "
            + "the for...of loop on line " + Line(file, "for (const line of lines)") + " (1 call in the loop)." + BatchAdvice);
    }

    [Fact]
    public void Blocking_loops_are_reported_unless_they_exit_or_await()
    {
        CopyScripts();
        string file = In("Waits.js");
        var rows = Rows(Guideline(), "Waits");
        Assert.Equal(7, rows.Length);
        Assert.Equal(new[] { TagInLoop, TagInLoop, TagInLoop, Blocking, Blocking, Blocking, Blocking }, rows.Select(r => (string?)r["rule"]));
        AssertRow(rows[0], TagInLoop, "PE", "warning", 8, "Pump_Ready", "Tags() is called once per iteration of the while loop on line 8 "
            + "(1 call in the loop)." + BatchAdvice);
        int heartbeat = Line(file, "for (;;) {");
        AssertRow(rows[1], TagInLoop, "PE", "warning", Line(file, "Tags(\"Heartbeat\")"), "Heartbeat", "Tags() is called once per iteration of the "
            + "for loop on line " + heartbeat + " (1 call in the loop)." + BatchAdvice);
        AssertRow(rows[2], TagInLoop, "PE", "warning", 37, "Pump_Ready", "Tags() is called once per iteration of the while loop on line 37 "
            + "(1 call in the loop)." + BatchAdvice);
        int half = Line(file, "while (Date.now()");
        AssertRow(rows[3], Blocking, "PE", "warning", half, "Date.now()", "The while loop on line " + half + " waits by polling the clock "
            + "(Date.now()), which keeps the script busy. Avoid busy-wait loops; schedule the follow-up step instead.");
        int ready = Line(file, "while (!Tags(\"Pump_Ready\").Read()) { }");
        AssertRow(rows[4], Blocking, "PE", "warning", ready, "Pump_Ready", "The while loop on line " + ready + " polls a tag with Tags().Read() in "
            + "its condition, which keeps the script busy. React to the tag change in an event or check it from a timer.");
        int date = Line(file, "do { } while");
        AssertRow(rows[5], Blocking, "PE", "warning", date, "new Date()", "The do...while loop on line " + date + " waits by polling the clock "
            + "(new Date()), which keeps the script busy. Avoid busy-wait loops; schedule the follow-up step instead.");
        AssertRow(rows[6], Blocking, "PE", "warning", heartbeat, null, "The for loop on line " + heartbeat + " has no exit and never awaits, so it "
            + "keeps the script busy. Run the work from a timer or a tag change event instead.");
        Assert.Equal(new[] { half, ready, date, heartbeat }, rows.Where(r => (string?)r["rule"] == Blocking).Select(r => (int)r["line"]!));
    }

    [Fact]
    public void Legacy_patterns_are_reported_and_an_unparsed_script_lists_the_other_rules()
    {
        CopyScripts();
        string file = In("legacy-leftovers.js");
        var guideline = Guideline();
        var rows = Rows(guideline, "legacy-leftovers");
        Assert.Equal(Enumerable.Repeat(Legacy, 9), rows.Select(r => (string?)r["rule"]));
        Assert.Equal(Enumerable.Range(2, 9), rows.Select(r => (int)r["line"]!));
        Assert.Equal(new[] { "UJS001", "UJS001", "UJS002", "UJS003", "UJS004", "UJS005", "UJS005", "UJS006", "UJS007" },
            rows.Select(r => ((string)r["message"]!).Substring(0, 6)));
        Assert.All(rows.Select(r => (string)r["message"]!), m => Assert.Equal(": ", m.Substring(6, 2)));
        Assert.Equal(Enumerable.Repeat("warning", 8).Append("info"), rows.Select(r => (string?)r["severity"]));
        AssertRow(rows[0], Legacy, "ES", "warning", 2, "SmartTags(", "UJS001: Classic SmartTags access. Check the tag name and access direction. "
            + "Suggested: Tags(\"Tank_Level\").Read().");
        Assert.Equal("Dim ", (string?)rows[8]["symbol"]);
        var notRun = NotRun(guideline).Where(n => (string?)n["file"] == file).ToArray();
        Assert.Equal(new[] { TagInLoop, Blocking }, notRun.Select(n => (string?)n["rule"]));
        Assert.All(notRun, n => Assert.Equal("legacy-leftovers", (string?)n["blockName"]));
        Assert.All(notRun, n => Assert.StartsWith("JavaScript parse failed (", (string)n["reason"]!, StringComparison.Ordinal));
        Assert.All(notRun, n => Assert.EndsWith("); loop and blocking rules need a parsed script.", (string)n["reason"]!, StringComparison.Ordinal));
        Assert.Equal(2, NotRun(guideline).Length);
        Assert.Empty(Rows(guideline, "unified-clean"));
        Assert.Empty(Rows(guideline, "ReadActualValue"));
        Assert.DoesNotContain(guideline["findings"]!.AsArray(), f => ((string)f!["file"]!).EndsWith(".yml", StringComparison.Ordinal));
    }

    [Fact]
    public void Oversized_script_is_not_read_and_is_no_audit_failure()
    {
        File.WriteAllText(In("Big.js"), "//" + new string('x', 1048575));
        Assert.Equal(1048577, new FileInfo(In("Big.js")).Length);
        var report = Audit(Unified);
        var guideline = report["guideline"]!.AsObject();
        var row = Assert.Single(NotRun(guideline));
        Assert.Equal(("*", "Big", "Script file is larger than 1 MiB and was not read."),
            ((string)row["rule"]!, (string)row["blockName"]!, (string)row["reason"]!));
        Assert.Equal((1, 0), ((int)guideline["scripts"]!["filesFound"]!, (int)guideline["scripts"]!["filesRead"]!));
        Assert.Empty(report["failures"]!.AsArray());
    }

    [Fact]
    public void Deep_bracket_nesting_skips_the_parser_but_not_the_legacy_rule()
    {
        File.WriteAllText(In("Deep.js"), "x = " + new string('(', 300) + "1" + new string(')', 300) + ";");
        var guideline = Guideline();
        var rows = NotRun(guideline);
        Assert.Equal(new[] { TagInLoop, Blocking }, rows.Select(n => (string?)n["rule"]));
        Assert.All(rows, n => Assert.Equal("Bracket nesting is deeper than 256; the script was not parsed.", (string?)n["reason"]));
        Assert.Equal(new[] { 1, 0, 0 }, guideline["rules"]!.AsArray().Select(r => (int)r!["blocksChecked"]!));
    }

    [Fact]
    public void Script_findings_are_truncated_without_touching_the_audit()
    {
        var text = new StringBuilder("export function Many() {\n");
        for (int i = 0; i < 2001; i++) text.Append("    for (let i = 0; i < 1; i++) { Tags(\"T\").Read(); }\n");
        File.WriteAllText(In("Many.js"), text.Append("}\n").ToString());
        var plain = Audit("");
        var profiled = Audit(Unified);
        var guideline = profiled["guideline"]!;
        Assert.Equal(2000, guideline["findings"]!.AsArray().Count);
        Assert.Equal(2001, (int)guideline["totalFindings"]!);
        Assert.True((bool)guideline["truncated"]!);
        profiled.Remove("guideline");
        Assert.Equal(plain.ToJsonString(), profiled.ToJsonString());
    }

    [Fact]
    public void Script_findings_past_the_cap_are_counted_but_not_kept()
    {
        File.WriteAllText(In("Alerts.js"), string.Concat(Enumerable.Repeat("alert(1);", 1048576 / 9)));
        Assert.True(new FileInfo(In("Alerts.js")).Length <= 1048576);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var guideline = Guideline();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());
        Assert.Equal(2000, guideline["findings"]!.AsArray().Count);
        Assert.Equal(1048576 / 9, (int)guideline["totalFindings"]!);
        Assert.True((bool)guideline["truncated"]!);
        Assert.All(guideline["findings"]!.AsArray(), f => Assert.Equal(Legacy, (string?)f!["rule"]));
    }

    [Fact]
    public void At_most_1000_script_files_are_read()
    {
        for (int i = 0; i < 1001; i++)
            File.WriteAllText(In("S" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".js"), "let a = 1;\n");
        var guideline = Guideline();
        Assert.Equal((1001, 1000), ((int)guideline["scripts"]!["filesFound"]!, (int)guideline["scripts"]!["filesRead"]!));
        Assert.True((bool)guideline["truncated"]!);
    }

    [Fact]
    public void Deep_bracket_free_recursion_returns_without_ending_the_process()
    {
        File.WriteAllText(In("Bang.js"), "x = " + new string('!', 200000) + "1;");
        var plain = Audit("");
        var profiled = Audit(Unified);
        var guideline = profiled["guideline"]!.AsObject();
        int parsed = (int)guideline["scripts"]!["parsed"]!;
        Assert.Equal(parsed == 1 ? 0 : 2, NotRun(guideline).Length);
        profiled.Remove("guideline");
        Assert.Equal(plain.ToJsonString(), profiled.ToJsonString());
    }

    [Fact]
    public void Overlong_script_skips_the_parser_but_not_the_legacy_rule()
    {
        File.WriteAllText(In("Long.js"), "export function A() { return 1; }\n// " + new string('x', 262144) + "\n");
        var guideline = Guideline();
        var rows = NotRun(guideline);
        Assert.Equal(new[] { TagInLoop, Blocking }, rows.Select(n => (string?)n["rule"]));
        Assert.All(rows, n => Assert.Equal("Script has more than 262,144 characters and was not parsed; loop and blocking rules need a parsed script.",
            (string?)n["reason"]));
        Assert.Equal(new[] { 1, 0, 0 }, guideline["rules"]!.AsArray().Select(r => (int)r!["blocksChecked"]!));
    }
}
