using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class EngineeringQualityAuditSemanticTests : IDisposable
{
    private const string Stateful = "stateful-on-temp";
    private const string Deadend = "state-machine-deadend";
    private readonly string root = Directory.CreateTempSubdirectory("semantic-audit-").FullName;
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    public void Dispose() => Directory.Delete(root, true);

    private string Copy(string file)
    {
        string path = Path.Combine(root, file);
        File.Copy(Path.Combine(Fixtures, "SemanticAudit", file), path);
        return path;
    }

    private JsonObject Audit(string? fixture = null)
    {
        if (fixture != null) Copy(fixture);
        var report = EngineeringQualityAudit.Audit(root, "[]", "", 100, semanticRules: true);
        Assert.Empty(report["failures"]!.AsArray());
        Assert.True((bool)report["semanticScope"]!["semanticRules"]!);
        return report;
    }

    private static JsonObject[] Semantic(JsonNode report) => report["findings"]!.AsArray().OfType<JsonObject>()
        .Where(f => (string?)f["rule"] is Stateful or Deadend).ToArray();

    [Fact]
    public void Timer_and_trigger_instances_in_Temp_are_errors()
    {
        var findings = Semantic(Audit("FB_TempTimer.xml"));
        Assert.Equal(new[] { "tDelay", "edges" }, findings.Select(f => (string?)f["symbol"]));
        Assert.All(findings, f =>
        {
            Assert.Equal(Stateful, (string?)f["rule"]);
            Assert.Equal("error", (string?)f["severity"]);
            Assert.Equal("FB_TempTimer", (string?)f["blockName"]);
            Assert.False(f.ContainsKey("network") || f.ContainsKey("line"));
        });
    }

    [Fact]
    public void Edge_memory_on_a_Temp_bit_is_an_error()
    {
        var f = Assert.Single(Semantic(Audit("FB_TempEdge.xml")));
        Assert.Equal(Stateful, (string?)f["rule"]);
        Assert.Equal("error", (string?)f["severity"]);
        Assert.Equal("FB_TempEdge", (string?)f["blockName"]);
        Assert.Equal(1, (int?)f["network"]);
        Assert.Equal("edgeMem", (string?)f["symbol"]);
        Assert.Contains("PContact", (string)f["message"]!);
        Assert.False(f.ContainsKey("line"));
    }

    [Fact]
    public void Case_jump_to_an_undefined_state_is_a_warning()
    {
        var report = Audit("FB_Case.xml");
        var f = Assert.Single(Semantic(report), f => (string?)f["severity"] == "warning");
        Assert.Equal(Deadend, (string?)f["rule"]);
        Assert.Equal("FB_Case", (string?)f["blockName"]);
        Assert.Equal("state", (string?)f["symbol"]);
        Assert.Equal(1, (int?)f["network"]);
        Assert.Equal(4, (int?)f["line"]);
        Assert.Contains("30", (string)f["message"]!);
        Assert.False((bool)report["qualityPassed"]!);
    }

    [Fact]
    public void Case_branch_without_exit_is_info_and_idle_state_is_exempt()
    {
        var f = Assert.Single(Semantic(Audit("FB_Case.xml")), f => (string?)f["severity"] == "info");
        Assert.Equal(Deadend, (string?)f["rule"]);
        Assert.Equal(6, (int?)f["line"]);
        Assert.Contains("20", (string)f["message"]!);
    }

    [Fact]
    public void Complete_state_machine_has_no_semantic_findings()
    {
        var report = Audit("FB_CaseGood.xml");
        Assert.Empty(Semantic(report));
        Assert.Empty(report["semanticScope"]!["skipped"]!.AsArray());
        Assert.True((bool)report["qualityPassed"]!);
    }

    [Fact]
    public void Named_case_labels_are_reported_as_not_evaluated()
    {
        var report = Audit("FB_CaseNamed.xml");
        Assert.Empty(Semantic(report));
        var skipped = Assert.Single(report["semanticScope"]!["skipped"]!.AsArray());
        Assert.Equal("FB_CaseNamed", (string?)skipped!["blockName"]);
        Assert.Contains("label", (string)skipped["reason"]!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Text_scl_input_gets_the_same_rules()
    {
        var findings = Semantic(Audit("FB_Text.scl"));
        Assert.Collection(findings,
            f => { Assert.Equal(Stateful, (string?)f["rule"]); Assert.Equal("t", (string?)f["symbol"]); },
            f => { Assert.Equal("warning", (string?)f["severity"]); Assert.Equal(19, (int?)f["line"]); },
            f => { Assert.Equal("info", (string?)f["severity"]); Assert.Equal(21, (int?)f["line"]); });
    }

    [Theory]
    [InlineData("SimaticMl/17")]
    [InlineData("SemanticAudit")]
    public void Default_output_is_byte_identical_without_semanticRules(string directory)
    {
        string path = Path.GetFullPath(Path.Combine(Fixtures, directory));
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "SemanticAudit", "default-audit.golden.json")))![directory]!;
        foreach (var finding in golden["findings"]!.AsArray())
            finding!["file"] = Path.Combine(path, (string)finding["file"]!);

        var report = EngineeringQualityAudit.Audit(path, "[]", "", 100);
        Assert.Equal(golden.ToJsonString(), report.ToJsonString());
        Assert.False(report.ContainsKey("semanticScope"));
        Assert.Equal(report.ToJsonString(), EngineeringQualityAudit.Audit(path, "[]", "", 100, semanticRules: false).ToJsonString());
        Assert.Empty(Semantic(report));
        Assert.Equal(System.Text.Json.JsonValueKind.String, report["scope"]!.GetValueKind());
        Assert.All(report["findings"]!.AsArray(), f =>
            Assert.Equal(new[] { "file", "rule", "severity", "message" }, f!.AsObject().Select(kv => kv.Key)));
    }

    [Theory, MemberData(nameof(OfflineToolRefusalTests.Releases), MemberType = typeof(OfflineToolRefusalTests))]
    public void Tool_wrapper_passes_semanticRules(string releaseKey)
    {
        using var release = Host.HardwareContract.UseRelease(releaseKey);
        Copy("FB_Case.xml");
        var body = new Host.QualityAuditTools().AuditEngineeringExportsV4(root, semanticRules: true).Structured()!;
        Assert.True((bool)body["ok"]!);
        Assert.True((bool)body["data"]!["semanticScope"]!["semanticRules"]!);
        Assert.Equal(EngineeringQualityAudit.Audit(root, "[]", "", 100)["scope"]!.GetValue<string>(), (string?)body["data"]!["scope"]);
        Assert.Empty(body["data"]!["semanticScope"]!["skipped"]!.AsArray());
        Assert.Equal(2, Semantic(body["data"]!).Length);
    }

    private JsonObject WithBody(string body)
    {
        string path = Copy("FB_Text.scl");
        string source = File.ReadAllText(path);
        File.WriteAllText(path, source.Substring(0, source.IndexOf("BEGIN", StringComparison.Ordinal)) + "BEGIN\n" + body + "\nEND_FUNCTION_BLOCK");
        return Audit();
    }

    [Fact]
    public void Ranges_lists_nested_controls_and_outside_reset_are_scoped_to_their_case()
    {
        var report = WithBody("""
            case #state of
                5, 10..12: IF #go THEN #state := 11; ELSE #state := -1; END_IF;
                -1: ; // idle
                20: CASE #other OF 0: ; 1: ; ELSE #other := 3; END_CASE;
                30: #msg := 'CASE #state OF 40: #state := 90; END_CASE'; (* #state := 9; *)
            end_case;
            #state := 0;
            """);
        var f = Assert.Single(Semantic(report), f => (string?)f["rule"] == Deadend);
        Assert.Equal("other", (string?)f["symbol"]);
        Assert.Equal("info", (string?)f["severity"]);
        Assert.Equal(19, (int?)f["line"]);
        Assert.Empty(report["semanticScope"]!["skipped"]!.AsArray());
    }

    [Theory]
    [InlineData("0: #state := 19; 10: #state := 1 + 9;")]
    [InlineData("0: #state := 19; 10 + 1: ;")]
    public void A_nonliteral_invalidates_the_whole_case(string branches)
    {
        var report = WithBody("CASE #state OF " + branches + " END_CASE;");
        Assert.DoesNotContain(Semantic(report), f => (string?)f["rule"] == Deadend);
        Assert.Single(report["semanticScope"]!["skipped"]!.AsArray());
    }

    [Fact]
    public void Text_findings_point_to_original_file_lines_across_blank_lines_and_comment_delimiters()
    {
        var report = WithBody("""
            (*
            CASE #fake OF 0: #fake := 99; END_CASE;
            *)

            CASE #state OF
                0: ;
                10: #time := TOD#12:30:00; IF #go THEN #state := 0; ELSE #state := 30; END_IF;

                20: ;
            END_CASE;
            """);
        var findings = Semantic(report).Where(f => (string?)f["rule"] == Deadend);
        Assert.Collection(findings,
            f => { Assert.Equal("warning", (string?)f["severity"]); Assert.Equal(22, (int?)f["line"]); },
            f => { Assert.Equal("info", (string?)f["severity"]); Assert.Equal(24, (int?)f["line"]); });
    }

    [Fact]
    public void Split_state_machines_resolve_literal_targets_against_labels_in_the_same_block()
    {
        var report = WithBody("""
            CASE #state OF 0: #state := 11; 1: #state := 31; END_CASE;
            CASE state OF 10..12, 30: #state := 1; END_CASE;
            CASE #other OF 31: ; END_CASE;
            """);
        var warning = Assert.Single(Semantic(report), f => (string?)f["rule"] == Deadend);
        Assert.Equal("state", (string?)warning["symbol"]);
        Assert.Equal("warning", (string?)warning["severity"]);
        Assert.Contains("31", (string)warning["message"]!);
        Assert.Empty(report["semanticScope"]!["skipped"]!.AsArray());
    }

    [Theory]
    [InlineData("CASE state OF 20: ; 21: state := #next; END_CASE;")]
    [InlineData("CASE state OF 10..12: ; #Named: ; END_CASE;")]
    public void Skipped_cases_cannot_supply_targets_or_report_their_own_labels(string skippedCase)
    {
        var report = WithBody($"""
            CASE #state OF 0: state := 11; 1: state := 20; END_CASE;
            {skippedCase}
            CASE state OF 2: #state := 20; END_CASE;
            CASE other OF 0: other := 99; END_CASE;
            CASE spare OF 0: ; 40: ; #Named: ; END_CASE;
            """);
        var incomplete = Semantic(report).Where(f => (string?)f["rule"] == Deadend).ToArray();
        Assert.DoesNotContain(incomplete, f => (string?)f["severity"] == "warning" && (string?)f["symbol"] == "state");
        Assert.DoesNotContain(incomplete, f => (string?)f["severity"] == "info");
        var warning = Assert.Single(incomplete);
        Assert.Equal("Assignment to other jumps to undefined state 99.", (string?)warning["message"]);
        Assert.Equal("warning", (string?)warning["severity"]);
        Assert.Equal(19, (int?)warning["line"]);
        Assert.Equal(2, report["semanticScope"]!["skipped"]!.AsArray().Count);
        Assert.Equal(new[] { 17, 20 }, report["semanticScope"]!["skipped"]!.AsArray().Select(s => (int)s!["line"]!));

        // With the skipped CASE removed, both targets can be proven undefined for state.
        string path = Path.Combine(root, "FB_Text.scl");
        File.WriteAllText(path, File.ReadAllText(path).Replace(skippedCase, ""));
        var findings = Semantic(Audit()).Where(f => (string?)f["rule"] == Deadend && (string?)f["symbol"] == "state").ToArray();
        Assert.Collection(findings,
            f => { Assert.Equal("warning", (string?)f["severity"]); Assert.Contains("undefined state 11", (string)f["message"]!); },
            f => { Assert.Equal("warning", (string?)f["severity"]); Assert.Contains("undefined state 20", (string)f["message"]!); });
        Assert.All(findings, f => Assert.Equal(16, (int?)f["line"]));
    }

    [Fact]
    public void Repeated_undefined_targets_are_attributed_to_the_first_assignment_per_variable()
    {
        var report = WithBody("""
            CASE #state OF 0: state := 99; END_CASE;
            CASE state OF 1: #state := 99; 2: state := 99; END_CASE;
            CASE other OF 0: other := 99; END_CASE;
            """);
        var findings = Semantic(report).Where(f => (string?)f["rule"] == Deadend).ToArray();
        Assert.Equal(new[] { "state", "other" }, findings.Select(f => (string?)f["symbol"]));
        Assert.Equal(new[] { 16, 18 }, findings.Select(f => (int)f["line"]!));
        Assert.All(findings, f => Assert.Equal("warning", (string?)f["severity"]));
    }

    [Fact]
    public void Overlapping_no_exit_labels_are_attributed_to_the_first_evaluated_branch()
    {
        var report = WithBody("""
            CASE state OF 0: ; 10..14: ; #Named: ; END_CASE;
            CASE state OF 0: ; 10..12: ; END_CASE;
            CASE #state OF 0: ; 11..14: ; 14: ; END_CASE;
            """);
        var findings = Semantic(report).Where(f => (string?)f["rule"] == Deadend).ToArray();
        Assert.Collection(findings,
            f => { Assert.Equal(17, (int?)f["line"]); Assert.Contains("branch 10..12 ", (string)f["message"]!); },
            f => { Assert.Equal(18, (int?)f["line"]); Assert.Contains("branch 13..14 ", (string)f["message"]!); });
        Assert.All(findings, f => Assert.Equal("info", (string?)f["severity"]));
        Assert.Single(report["semanticScope"]!["skipped"]!.AsArray());
    }

    [Fact]
    public void Branch_messages_render_full_and_partial_label_coverage_as_merged_decimal_ranges()
    {
        var report = WithBody("""
            CASE state OF 0: ; 10, 10: ; 1..5, 3..4: ; DINT#19, 2#10001..16#12, 16: ; END_CASE;
            CASE state OF 0: ; 16#09..16#0C, 11..14: ; END_CASE;
            """);
        var findings = Semantic(report).Where(f => (string?)f["rule"] == Deadend).ToArray();
        Assert.Equal(new[] { "10", "1..5", "16..19", "9,11..14" }.Select(s => $"CASE branch {s} does not assign state and has no observed exit."),
            findings.Select(f => (string?)f["message"]));
        Assert.Empty(report["semanticScope"]!["skipped"]!.AsArray());
    }

    [Fact]
    public void Text_and_SimaticML_CASE_messages_use_bare_names()
    {
        Copy("FB_Text.scl");
        Copy("FB_Case.xml");
        var findings = Semantic(Audit()).Where(f => (string?)f["rule"] == Deadend).ToArray();
        foreach (string block in new[] { "FB_Text", "FB_Case" })
            Assert.Equal(new[] { "Assignment to state jumps to undefined state 30.", "CASE branch 20 does not assign state and has no observed exit." },
                findings.Where(f => (string?)f["blockName"] == block).Select(f => (string?)f["message"]));
    }

    [Fact]
    public void SimaticML_distinguishes_local_and_bare_CASE_symbols_in_findings_and_skips()
    {
        string path = Copy("FB_Case.xml");
        var file = XDocument.Load(path);
        var local = file.Descendants("SW.Blocks.CompileUnit").Single();
        var bare = new XElement(local);
        foreach (var component in bare.Descendants().Where(e => e.Name.LocalName == "Component" && (string?)e.Attribute("Name") == "state").ToArray())
        {
            var access = component.Parent!.Parent!;
            access.ReplaceWith(new XElement(access.Name.Namespace + "Token", access.Attribute("UId"), new XAttribute("Text", "state")));
        }
        local.AddAfterSelf(bare);
        file.Save(path);

        var findings = Semantic(Audit()).Where(f => (string?)f["rule"] == Deadend).ToArray();
        Assert.Equal(new[] { "#state", "#state", "state", "state" }, findings.Select(f => (string?)f["symbol"]));
        foreach (var finding in findings)
            Assert.Contains(" " + (string)finding["symbol"]! + " ", (string)finding["message"]!);

        var named = XDocument.Load(Path.Combine(Fixtures, "SemanticAudit", "FB_CaseNamed.xml"));
        bare.AddAfterSelf(named.Descendants("SW.Blocks.CompileUnit").Single());
        file.Save(path);
        var report = Audit();
        Assert.Equal("#state", (string?)Assert.Single(report["semanticScope"]!["skipped"]!.AsArray())!["symbol"]);
        var warning = Assert.Single(Semantic(report), f => (string?)f["severity"] == "warning");
        Assert.Equal("state", (string?)warning["symbol"]);
        Assert.Equal(2, (int?)warning["network"]);
    }

    [Fact]
    public void Text_selectors_assignments_and_resets_accept_both_local_variable_spellings()
    {
        var report = WithBody("""
            CASE #state OF 0: ; 10: STATE := 19; 20: ; END_CASE;
            state := 0;
            CASE other OF 0: #OTHER := 20; END_CASE;
            """);
        var findings = Semantic(report).Where(f => (string?)f["rule"] == Deadend).ToArray();
        Assert.Equal(new[] { "state", "other" }, findings.Select(f => (string?)f["symbol"]));
        Assert.All(findings, f => Assert.Equal("warning", (string?)f["severity"]));
        Assert.Empty(report["semanticScope"]!["skipped"]!.AsArray());
    }

    [Theory]
    [InlineData("#states[#i]")]
    [InlineData("(#state)")]
    [InlineData("GetState(#i)")]
    [InlineData("(state)")]
    [InlineData("INT_TO_DINT(state)")]
    public void A_non_variable_selector_is_reported_and_its_nested_case_is_still_evaluated(string selector)
    {
        var report = WithBody($"""
            CASE {selector} OF
                0: CASE #inner OF 0: #inner := 99; 1: ; END_CASE;
            END_CASE;
            CASE state OF 0: state := 80; END_CASE;
            """);
        var skipped = Assert.Single(report["semanticScope"]!["skipped"]!.AsArray())!;
        Assert.Equal("FB_Text", (string?)skipped["blockName"]);
        Assert.Equal(1, (int?)skipped["network"]);
        Assert.Equal(16, (int?)skipped["line"]);
        Assert.Contains("selector", (string)skipped["reason"]!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Semantic(report), f => (string?)f["rule"] == Deadend && (string?)f["severity"] == "warning");
        Assert.Equal("inner", (string?)Assert.Single(Semantic(report), f => (string?)f["rule"] == Deadend)["symbol"]);
        var info = Assert.Single(Semantic(report), f => (string?)f["severity"] == "info");
        Assert.Equal("CASE branch 1 does not assign inner and has no observed exit.", (string?)info["message"]);
        Assert.Equal(17, (int?)info["line"]);
    }

    [Fact]
    public void A_non_variable_selector_in_a_later_network_suppresses_warnings_only_in_its_block()
    {
        string path = Copy("FB_Case.xml");
        var file = XDocument.Load(path);
        var unit = file.Descendants("SW.Blocks.CompileUnit").Single();
        var later = new XElement(unit.Name, new XAttribute("ID", "A"), unit.Attribute("CompositionName"), unit.Element("AttributeList"));
        var selector = later.Descendants().First(e => e.Name.LocalName == "Access");
        XName token = selector.Name.Namespace + "Token";
        selector.AddBeforeSelf(new XElement(token, new XAttribute("Text", "("), new XAttribute("UId", "100")));
        selector.AddAfterSelf(new XElement(token, new XAttribute("Text", ")"), new XAttribute("UId", "101")));
        unit.AddAfterSelf(later);
        file.Save(path);

        var report = Audit("FB_Text.scl");
        var skipped = Assert.Single(report["semanticScope"]!["skipped"]!.AsArray())!;
        Assert.Equal("FB_Case", (string?)skipped["blockName"]);
        Assert.Equal(2, (int?)skipped["network"]);
        var warning = Assert.Single(Semantic(report), f => (string?)f["severity"] == "warning");
        Assert.Equal("FB_Text", (string?)warning["blockName"]);
        Assert.Equal("Assignment to state jumps to undefined state 30.", (string?)warning["message"]);
    }

    [Fact]
    public void Each_unterminated_case_is_reported_at_its_opening_line()
    {
        var report = WithBody("CASE #outer OF\n  0: CASE #inner OF\n      0: #inner := 99;");
        Assert.DoesNotContain(Semantic(report), f => (string?)f["rule"] == Deadend);
        var skipped = report["semanticScope"]!["skipped"]!.AsArray().OrderBy(row => (int)row!["line"]!).ToArray();
        Assert.Equal(new[] { "outer", "inner" }, skipped.Select(row => (string?)row!["symbol"]));
        Assert.Equal(new[] { 16, 17 }, skipped.Select(row => (int)row!["line"]!));
        Assert.All(skipped, row => Assert.Contains("END_CASE", (string)row!["reason"]!));
        Assert.All(skipped, row => Assert.Contains("line " + (int)row!["line"]!, (string)row["reason"]!));
    }

    [Fact]
    public void A_write_in_another_network_exempts_no_exit_but_not_an_undefined_target()
    {
        string path = Copy("FB_Case.xml");
        var file = XDocument.Load(path);
        var other = XDocument.Load(Path.Combine(Fixtures, "SemanticAudit", "FB_CaseGood.xml"));
        var unit = file.Descendants("SW.Blocks.CompileUnit").Single();
        unit.AddAfterSelf(other.Descendants("SW.Blocks.CompileUnit").Single());
        file.Save(path);
        var finding = Assert.Single(Semantic(Audit()));
        Assert.Equal("warning", (string?)finding["severity"]);
        Assert.Equal(1, (int?)finding["network"]);
        Assert.Contains("30", (string)finding["message"]!);
    }

    [Fact]
    public void Semantic_errors_share_the_report_cap_and_keep_the_total_count()
    {
        string path = Copy("FB_Text.scl");
        string timers = string.Join("\n", Enumerable.Range(0, 2001).Select(i => "    timer" + i + " : TON;"));
        File.WriteAllText(path, File.ReadAllText(path).Replace("    t : TON;", timers));
        var baseline = EngineeringQualityAudit.Audit(root, "[]", "", 100);
        var report = Audit();
        Assert.Equal(2000, report["findings"]!.AsArray().Count);
        Assert.Equal((int)baseline["totalFindings"]! + 2001 + 2, (int)report["totalFindings"]!);
        Assert.False((bool)report["dataComplete"]!);
        Assert.False((bool)report["qualityPassed"]!);
    }

    [Fact]
    public void Quoted_FB_instances_are_resolved_from_other_exports()
    {
        string path = Copy("FB_CaseGood.xml");
        File.WriteAllText(path, File.ReadAllText(path).Replace("<Section Name=\"Temp\" />", """
            <Section Name="Temp"><Member Name="group" Datatype="Struct">
              <Member Name="child" Datatype="Array[0..2] of &quot;FB_Text&quot;" />
              <Member Name="udt" Datatype="&quot;OtherType&quot;" />
            </Member></Section>
            """));
        Copy("FB_Text.scl");
        var f = Assert.Single(Semantic(Audit()), f => (string?)f["blockName"] == "FB_CaseGood");
        Assert.Equal("group.child", (string?)f["symbol"]);
        Assert.Equal(Stateful, (string?)f["rule"]);
    }
}
