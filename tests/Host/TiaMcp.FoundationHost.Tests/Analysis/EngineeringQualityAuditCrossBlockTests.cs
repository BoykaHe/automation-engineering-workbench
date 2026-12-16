using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

public sealed class EngineeringQualityAuditCrossBlockTests : IDisposable
{
    private const string Coil = "multi-assign-coil", Shared = "cross-ob-shared-write";
    private const string Value = "\"DB_Shared\".\"Value\"";
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticMl", "21");
    private readonly string root = Directory.CreateTempSubdirectory("audit-cross-block-").FullName;

    public EngineeringQualityAuditCrossBlockTests()
    {
        foreach (string file in Directory.GetFiles(Fixtures, "*.xml"))
            File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
    }

    public void Dispose() => Directory.Delete(root, true);

    private JsonObject Audit() => EngineeringQualityAudit.Audit(root, "[]", "", 100, semanticRules: true);
    private static JsonObject[] Findings(JsonObject report, string rule) =>
        report["findings"]!.AsArray().OfType<JsonObject>().Where(f => (string?)f["rule"] == rule).ToArray();
    private static JsonArray Gaps(JsonObject report) => report["semanticScope"]!["semanticNotCovered"]!.AsArray();

    private void Edit(string file, Action<XDocument> edit)
    {
        string path = Path.Combine(root, file + ".xml");
        var doc = XDocument.Load(path);
        edit(doc);
        doc.Save(path);
    }

    [Fact]
    public void Two_assign_coils_on_one_output_warn()
    {
        var report = Audit();
        Assert.Empty(report["failures"]!.AsArray());
        var f = Assert.Single(Findings(report, Coil));
        Assert.Equal("\"DB_Out\".\"Lamp\"", (string?)f["symbol"]);
        Assert.Equal("warning", (string?)f["severity"]);
        Assert.Equal(Path.Combine(root, "FC_CoilB.xml"), (string?)f["file"]);
        Assert.Equal("FC_CoilB", (string?)f["blockName"]);
        Assert.Equal(1, (int?)f["network"]);
        Assert.Contains("FC_CoilA", (string)f["message"]!);
        Assert.Contains("FC_CoilB", (string)f["message"]!);

        File.Copy(Path.Combine(root, "FC_CoilB.xml"), Path.Combine(root, "FC_CoilC.xml"));
        Edit("FC_CoilC", doc => doc.Root!.Element("SW.Blocks.FC")!.Element("AttributeList")!.Element("Name")!.Value = "FC_CoilC");
        var extras = Findings(Audit(), Coil);
        Assert.Equal(new[] { "FC_CoilB", "FC_CoilC" }, extras.Select(extra => (string?)extra["blockName"]));
        Assert.All(extras, extra =>
        {
            foreach (string name in new[] { "FC_CoilA", "FC_CoilB", "FC_CoilC" })
                Assert.Contains(name, (string)extra["message"]!);
        });
    }

    [Theory]
    [InlineData("%Q0.0")]
    [InlineData("%M5.3")]
    public void Tag_aliases_and_fbd_coils_share_the_output_address(string address)
    {
        foreach (string name in new[] { "FC_CoilA", "FC_CoilB" })
            Edit(name, doc =>
            {
                var operand = doc.Descendants().Single(e => (string?)e.Attribute("Scope") == "GlobalVariable");
                var components = operand.Descendants().Where(e => e.Name.LocalName == "Component").ToArray();
                components[0].SetAttributeValue("Name", name + "_Tag");
                components[1].Remove();
                if (name == "FC_CoilB")
                    foreach (var language in doc.Descendants("ProgrammingLanguage")) language.Value = "FBD";
            });
        File.WriteAllText(Path.Combine(root, "Tags.xml"), $$"""
            <Document><Engineering version="V21"/><SW.Tags.PlcTagTable ID="0"><AttributeList><Name>Outputs</Name></AttributeList><ObjectList>
            <SW.Tags.PlcTag ID="1" CompositionName="Tags"><AttributeList><DataTypeName>Bool</DataTypeName>
              <LogicalAddress>{{address}}</LogicalAddress><Name>FC_CoilA_Tag</Name></AttributeList></SW.Tags.PlcTag>
            <SW.Tags.PlcTag ID="2" CompositionName="Tags"><AttributeList><DataTypeName>Bool</DataTypeName>
              <LogicalAddress>{{address}}</LogicalAddress><Name>FC_CoilB_Tag</Name></AttributeList></SW.Tags.PlcTag>
            </ObjectList></SW.Tags.PlcTagTable></Document>
            """);
        Assert.Equal(address, (string?)Assert.Single(Findings(Audit(), Coil))["symbol"]);
    }

    [Fact]
    public void Assign_coils_with_case_variant_symbol_paths_share_one_finding()
    {
        Edit("FC_CoilB", doc =>
        {
            foreach (var component in doc.Descendants().Where(e => e.Name.LocalName == "Component"))
                component.SetAttributeValue("Name", ((string)component.Attribute("Name")!).ToLowerInvariant());
        });
        var finding = Assert.Single(Findings(Audit(), Coil));
        Assert.Equal("\"DB_Out\".\"Lamp\"", (string?)finding["symbol"]);
        Assert.Equal("FC_CoilB", (string?)finding["blockName"]);
    }

    [Theory]
    [InlineData("Lamp", "Bool", null, "\"DB_Out\".\"Lamp\"")]
    [InlineData("Lamp.Status", "Word", "x3", "\"DB_Out\".\"Lamp.Status\".%X3")]
    public void First_coil_with_variant_case_uses_definition_spelling_in_symbol_and_message(
        string member, string type, string? slice, string expected)
    {
        File.WriteAllText(Path.Combine(root, "DB_Out.s7dcl"), $"DATA_BLOCK DB_Out\nVAR\n\"{member}\" : {type};\nEND_VAR\nEND_DATA_BLOCK");
        foreach (string block in new[] { "FC_CoilA", "FC_CoilB" })
            Edit(block, doc =>
            {
                var component = doc.Descendants().Single(e => (string?)e.Attribute("Name") == "Lamp");
                component.SetAttributeValue("Name", block == "FC_CoilA" ? member.ToLowerInvariant() : member);
                component.SetAttributeValue("SliceAccessModifier", slice);
            });
        var finding = Assert.Single(Findings(Audit(), Coil));
        Assert.Equal("FC_CoilB", (string?)finding["blockName"]);
        Assert.Equal(expected, (string?)finding["symbol"]);
        Assert.Contains("Assign coils drive " + expected + " at ", (string)finding["message"]!);
    }

    [Fact]
    public void Definition_spelling_preserves_a_coil_suffix_that_omits_the_source_member()
    {
        const string suffix = ".\"Other\"[2].%X3";
        var site = new PlcOfflineReferences.Site(new PlcOfflineReferences.Entry(), 0, "", "LAD",
            new[] { "db_out", "lamp" }, "GlobalVariable", "Write", "assign", suffix, null);

        site.UseDefinitionSpelling("DB_Out", "Lamp");

        Assert.Equal(suffix, site.CoilSuffix);
        Assert.Equal("\"DB_Out\".\"Lamp\"", site.Name);
    }

    [Fact]
    public void Set_reset_pairs_and_scl_assignments_are_not_multi_assign()
    {
        Assert.Equal(new[] { "\"DB_Out\".\"Lamp\"" }, Findings(Audit(), Coil).Select(f => (string?)f["symbol"]));
    }

    [Theory]
    [InlineData("1", "2", "", "", null)]
    [InlineData("1", "1", "", "", "\"DB_Out\".\"Lamps\"[1]")]
    [InlineData("", "", "x0", "x1", null)]
    [InlineData("", "", "x0", "X0", "\"DB_Out\".\"StatusWord\".%X0")]
    [InlineData("1,2", "2,1", "", "", null)]
    [InlineData("1,2", "1,2", "", "", "\"DB_Out\".\"Lamps\"[1,2]")]
    [InlineData("16#0A", "10", "", "", "\"DB_Out\".\"Lamps\"[10]")]
    [InlineData("INT#1", "1", "", "", "\"DB_Out\".\"Lamps\"[1]")]
    [InlineData("DINT#16#A", "10", "", "", "\"DB_Out\".\"Lamps\"[10]")]
    [InlineData("1", "1", "x0", "x1", null)]
    [InlineData("variable", "variable", "", "", null)]
    [InlineData("expression", "expression", "", "", null)]
    public void Coil_operands_use_only_comparable_elements(string a, string b, string sliceA, string sliceB, string? expected)
    {
        SetOperand("FC_CoilA", a, sliceA);
        SetOperand("FC_CoilB", b, sliceB);
        var report = Audit();
        Assert.Empty(report["failures"]!.AsArray());
        Assert.Equal(expected == null ? Array.Empty<string>() : new[] { expected }, Findings(report, Coil).Select(f => (string?)f["symbol"]));
        Assert.DoesNotContain(Gaps(report), gap => ((string)gap!["block"]!).StartsWith("FC_Coil", StringComparison.Ordinal));

        void SetOperand(string file, string indices, string slice) => Edit(file, doc =>
        {
            var component = doc.Descendants().Single(e => (string?)e.Attribute("Name") == "Lamp");
            var ns = component.Name.Namespace;
            component.SetAttributeValue("Name", indices.Length == 0 ? "StatusWord" : "Lamps");
            if (slice.Length != 0) component.SetAttributeValue("SliceAccessModifier", slice);
            if (indices.Length == 0) return;
            component.SetAttributeValue("AccessModifier", "Array");
            foreach (string index in indices.Split(','))
            {
                bool typed = char.IsLetter(index[0]) && index.Contains('#');
                var literal = new XElement(ns + "Constant", typed ? null : new XElement(ns + "ConstantType", "DInt"),
                    new XElement(ns + "ConstantValue", index));
                var access = new XElement(ns + "Access", new XAttribute("Scope", typed ? "TypedConstant" : "LiteralConstant"), literal);
                if (index == "variable")
                    access = new XElement(ns + "Access", new XAttribute("Scope", "LocalVariable"),
                        new XElement(ns + "Symbol", new XElement(ns + "Component", new XAttribute("Name", "i"))));
                if (index == "expression")
                    access = new XElement(ns + "Access", new XAttribute("Scope", "Expression"),
                        new XElement(ns + "Expression", new XElement(ns + "Access", new XAttribute("Scope", "LiteralConstant"),
                            new XElement(ns + "Constant", new XElement(ns + "ConstantValue", 1)))));
                component.Add(access);
            }
        });
    }

    [Theory]
    [InlineData(false, "Not in supplied exports")]
    [InlineData(true, "Ambiguous")]
    public void Reachable_unresolved_calls_report_the_caller_and_target(bool ambiguous, string reason)
    {
        if (ambiguous) File.Copy(Path.Combine(root, "FB_Main.xml"), Path.Combine(root, "Second_Main.xml"));
        else Edit("FB_Main", doc => doc.Root!.Element("SW.Blocks.FB")!.Element("AttributeList")!.Element("Name")!.Value = "DifferentFB");
        Edit("OB_Cyclic", doc => doc.Descendants("SecondaryType").Single().Value = "Startup");
        var gap = Assert.Single(Gaps(Audit()), g => (string?)g!["block"] == "OB_Main.xml" && ((string)g["reason"]!).Contains("unresolved call"))!;
        Assert.Equal("OB_S42_Cyclic", (string?)gap["blockName"]);
        Assert.Contains("FB_Main", (string)gap["reason"]!);
        Assert.Contains(reason, (string)gap["reason"]!);
    }

    [Fact]
    public void Unresolved_calls_in_the_interrupt_tree_are_reported_once()
    {
        Edit("OB_Main", doc => doc.Descendants("SecondaryType").Single().Value = "Startup");
        Edit("OB_Unknown", doc => doc.Root!.Element("SW.Blocks.OB")!.Element("AttributeList")!.Add(new XElement("SecondaryType", "CyclicInterrupt")));
        var call = XDocument.Load(Path.Combine(root, "OB_Cyclic.xml")).Descendants().Single(e => (string?)e.Attribute("Scope") == "Call");
        call.Descendants().Single(e => e.Name.LocalName == "CallInfo").SetAttributeValue("Name", "MissingFB");
        Edit("FB_Cyclic", doc => doc.Descendants().Single(e => e.Name.LocalName == "StructuredText").ReplaceNodes(call));
        Edit("FB_Main", doc => doc.Descendants().Single(e => e.Name.LocalName == "StructuredText").ReplaceNodes(call));
        var gaps = Gaps(Audit());
        var missing = Assert.Single(gaps, g => ((string)g!["reason"]!).Contains("MissingFB", StringComparison.Ordinal))!;
        Assert.Equal("FB_Cyclic.xml", (string?)missing["block"]);
        Assert.Contains("Network 1", (string)missing["reason"]!);
    }

    [Theory]
    [InlineData("STL", true, "STL")]
    [InlineData("GRAPH", false, "GRAPH")]
    [InlineData("GRAPH", true, "SCL")]
    public void Reachable_unread_code_is_reported(string language, bool withNetwork, string networkLanguage)
    {
        Edit("FB_Main", doc =>
        {
            doc.Root!.Element("SW.Blocks.FB")!.Element("AttributeList")!.Element("ProgrammingLanguage")!.Value = language;
            foreach (var lang in doc.Descendants("SW.Blocks.CompileUnit").Descendants("ProgrammingLanguage")) lang.Value = networkLanguage;
            if (!withNetwork) doc.Descendants("SW.Blocks.CompileUnit").Remove();
        });
        // The same unread block outside a classified tree does not limit that tree's coverage.
        File.Copy(Path.Combine(root, "FB_Main.xml"), Path.Combine(root, "Unused.xml"));
        Edit("Unused", doc => doc.Descendants("SW.Blocks.FB").Single().Element("AttributeList")!.Element("Name")!.Value = "Unused");
        var gaps = Gaps(Audit());
        Assert.Contains(gaps, g => (string?)g!["block"] == "FB_Main.xml" && ((string)g["reason"]!).Contains(language, StringComparison.Ordinal));
        Assert.DoesNotContain(gaps, g => (string?)g!["block"] == "Unused.xml");
    }

    [Fact]
    public void Duplicate_block_names_report_possible_mixed_programs()
    {
        File.Copy(Path.Combine(root, "FC_CoilA.xml"), Path.Combine(root, "OtherPLC.xml"));
        var gap = Assert.Single(Gaps(Audit()), g => (string?)g!["block"] == ".")!;
        Assert.Contains("FC_CoilA", (string)gap["reason"]!);
        Assert.Contains("PLC or unit", (string)gap["reason"]!);
        Assert.Contains("mix programs", (string)gap["reason"]!);
    }

    [Fact]
    public void Cross_block_findings_use_the_same_enumerated_paths_as_block_findings()
    {
        var report = EngineeringQualityAudit.Audit(Path.Combine(root, "."), "[]", "", 100, semanticRules: true);
        foreach (string rule in new[] { Coil, Shared })
        {
            var cross = Assert.Single(Findings(report, rule));
            string name = (string)cross["blockName"]! + ".xml";
            var local = Assert.Single(Findings(report, "metadata-Author"), f => Path.GetFileName((string?)f["file"]) == name);
            Assert.Equal((string?)local["file"], (string?)cross["file"]);
        }
    }

    [Fact]
    public void Interrupt_write_overlapping_a_cycle_read_warns()
    {
        var f = Assert.Single(Findings(Audit(), Shared));
        Assert.Equal(Value, (string?)f["symbol"]);
        Assert.Equal("FB_Cyclic", (string?)f["blockName"]);
        Assert.Equal(Path.Combine(root, "FB_Cyclic.xml"), (string?)f["file"]);
        Assert.Equal("warning", (string?)f["severity"]);
        Assert.Equal(1, (int?)f["network"]);
        Assert.Contains("Interrupt OB OB_Cyclic ", (string)f["message"]!);
        Assert.Contains("FB_Main", (string)f["message"]!);

        File.Copy(Path.Combine(root, "OB_Cyclic.xml"), Path.Combine(root, "OB_Timer.xml"));
        Edit("OB_Timer", doc => doc.Root!.Element("SW.Blocks.OB")!.Element("AttributeList")!.Element("Name")!.Value = "OB_Timer");
        var contexts = Findings(Audit(), Shared);
        Assert.Collection(contexts, first => Assert.Contains("Interrupt OB OB_Cyclic ", (string)first["message"]!),
            second => Assert.Contains("Interrupt OB OB_Timer ", (string)second["message"]!));
        Edit("OB_Main", doc => doc.Descendants("SecondaryType").Single().Value = "CyclicInterrupt");
        Assert.Empty(Findings(Audit(), Shared));
    }

    [Fact]
    public void OB1_and_an_interrupt_passing_the_same_SCL_InOut_report_a_shared_write()
    {
        File.WriteAllText(Path.Combine(root, "Data.s7dcl"), "DATA_BLOCK DB_S42_Data\nVAR\nRun : Bool;\nEND_VAR\nEND_DATA_BLOCK");
        Edit("OB_Main", doc =>
        {
            var attributes = doc.Descendants("SW.Blocks.OB").Single().Element("AttributeList")!;
            attributes.Element("Name")!.Value = "OB1";
            attributes.Element("Number")!.Value = "1";
        });
        Edit("OB_Cyclic", doc =>
        {
            var call = doc.Descendants().Single(e => e.Name.LocalName == "CallInfo");
            call.SetAttributeValue("Name", "FB_Main");
            var parameter = call.Elements().Single(e => e.Name.LocalName == "Parameter");
            foreach (var component in parameter.Descendants().Where(e => e.Name.LocalName == "Component"))
                component.SetAttributeValue("Name", ((string)component.Attribute("Name")!).ToLowerInvariant());
        });
        Assert.Empty(Findings(Audit(), Shared));

        Edit("FB_Main", doc =>
        {
            var sections = doc.Descendants().Where(e => e.Name.LocalName == "Section");
            var enable = sections.Single(s => (string?)s.Attribute("Name") == "Input").Elements().Single();
            enable.Remove();
            sections.Single(s => (string?)s.Attribute("Name") == "InOut").Add(enable);
        });
        var finding = Assert.Single(Findings(Audit(), Shared));
        const string actual = "\"DB_S42_Data\".\"Run\"";
        Assert.Equal(actual, (string?)finding["symbol"]);
        Assert.Equal("OB_Cyclic", (string?)finding["blockName"]);
        Assert.Contains("OB_Cyclic (ReadWrite) accesses " + actual, (string)finding["message"]!);
        Assert.Contains("OB1 (ReadWrite) accesses " + actual, (string)finding["message"]!);
    }

    [Fact]
    public void Case_variant_writes_from_two_OBs_report_one_shared_symbol()
    {
        void WriteGlobals(string ob, params string[] names) => Edit(ob, doc =>
        {
            var text = doc.Descendants().Single(e => e.Name.LocalName == "StructuredText");
            var ns = text.Name.Namespace;
            text.RemoveNodes();
            foreach (string name in names)
                text.Add(new XElement(ns + "Access", new XAttribute("Scope", "GlobalVariable"),
                        new XElement(ns + "Symbol", new XElement(ns + "Component", new XAttribute("Name", name)))),
                    new XElement(ns + "Token", new XAttribute("Text", ":=")),
                    new XElement(ns + "Access", new XAttribute("Scope", "LiteralConstant"),
                        new XElement(ns + "Constant", new XElement(ns + "ConstantValue", "1"))),
                    new XElement(ns + "Token", new XAttribute("Text", ";")));
        });
        WriteGlobals("OB_Main", "Shared");
        WriteGlobals("OB_Cyclic", "shared", "SHARED");
        var finding = Assert.Single(Findings(Audit(), Shared));
        Assert.Equal("\"shared\"", (string?)finding["symbol"]);
        Assert.Equal("OB_Cyclic", (string?)finding["blockName"]);
    }

    [Fact]
    public void Whole_component_prefix_only()
    {
        // Read Value itself alongside the cyclic writes to Value and ValueX.
        Edit("FB_Main", doc =>
        {
            var hi = doc.Descendants().Single(e => (string?)e.Attribute("Name") == "Hi");
            hi.ElementsBeforeSelf().Last().Remove();
            hi.Remove();
        });
        Assert.Equal(new[] { Value }, Findings(Audit(), Shared).Select(f => (string?)f["symbol"]));
        Edit("FB_Cyclic", doc => doc.Descendants().Single(e => (string?)e.Attribute("Name") == "Value").SetAttributeValue("Name", "ValueX"));
        Assert.Empty(Findings(Audit(), Shared));
    }

    [Fact]
    public void Cross_ob_overlap_remains_conservative_for_indexed_components()
    {
        foreach (string block in new[] { "FB_Cyclic", "FB_Main" })
            Edit(block, doc =>
            {
                var component = doc.Descendants().Single(e => (string?)e.Attribute("Name") == "Value");
                var ns = component.Name.Namespace;
                int index = block == "FB_Cyclic" ? 1 : 2;
                component.SetAttributeValue("AccessModifier", "Array");
                component.Add(new XElement(ns + "Access", new XAttribute("Scope", "LiteralConstant"),
                    new XElement(ns + "Constant", new XElement(ns + "ConstantType", "DInt"), new XElement(ns + "ConstantValue", index))));
            });
        Assert.Equal(Value, (string?)Assert.Single(Findings(Audit(), Shared))["symbol"]);
    }

    [Fact]
    public void Read_only_sharing_is_not_reported()
    {
        var findings = Findings(Audit(), Shared);
        Assert.DoesNotContain(findings, f => ((string)f["symbol"]!).Contains("ReadOnly", StringComparison.Ordinal));
        Assert.Equal(Value, (string?)Assert.Single(findings)["symbol"]);
    }

    [Fact]
    public void Cycle_write_overlapping_an_interrupt_read_warns_at_the_writer()
    {
        Edit("OB_Main", doc => doc.Descendants("SecondaryType").Single().Value = "CyclicInterrupt");
        Edit("OB_Cyclic", doc => doc.Descendants("SecondaryType").Single().Value = "ProgramCycle");
        var f = Assert.Single(Findings(Audit(), Shared));
        Assert.Equal(Value, (string?)f["symbol"]);
        Assert.Equal("FB_Cyclic", (string?)f["blockName"]);
        Assert.Contains("FB_Main", (string)f["message"]!);
    }

    [Theory]
    [InlineData("Startup")]
    [InlineData("PullOrPlugOfModules")]
    [InlineData("ProgrammingError")]
    [InlineData("IOAccessError")]
    [InlineData("DiagnosticErrorInterrupt")]
    [InlineData("RackOrStationFailure")]
    [InlineData("TimeError")]
    [InlineData("TimeDelayInterrupt")]
    [InlineData("HardwareInterrupt")]
    [InlineData("TimeOfDay")]
    [InlineData("TimeOfDayInterrupt")]
    [InlineData("StatusInterrupt")]
    [InlineData("UpdateInterrupt")]
    [InlineData("ManufacturerSpecificInterrupt")]
    [InlineData("SynchronousCycle")]
    [InlineData("ModuleAccessError")]
    [InlineData("DiagnosticInterrupt")]
    public void Startup_and_unknown_ob_classes_are_not_contexts(string secondaryType)
    {
        Edit("OB_Cyclic", doc => doc.Descendants("SecondaryType").Single().Value = secondaryType);
        File.WriteAllText(Path.Combine(root, "Text.scl"), "FUNCTION Text : Void\nBEGIN\nEND_FUNCTION");
        File.Copy(Path.Combine(root, "OB_Cyclic.xml"), Path.Combine(root, "Future.xml"));
        Edit("Future", doc =>
        {
            doc.Descendants("SecondaryType").Single().Value = "FutureClass";
            doc.Root!.Element("SW.Blocks.OB")!.Element("AttributeList")!.Element("Name")!.Value = "Future";
        });
        var report = Audit();
        Assert.Empty(Findings(report, Shared));
        var gaps = report["semanticScope"]!["semanticNotCovered"]!.AsArray();
        var expected = new List<string> { "Future.xml", "OB_Unknown.xml", "Text.scl" };
        if (secondaryType is not ("Startup" or "PullOrPlugOfModules"))
        {
            expected.Add("OB_Cyclic.xml");
            var unknown = Assert.Single(gaps, g => (string?)g!["blockName"] == "OB_Cyclic")!;
            Assert.Equal("OB class not analysed: " + secondaryType, (string?)unknown["reason"]);
        }
        Assert.Equal(expected.Order(), gaps.Select(g => (string?)g!["block"]).Order());
        Assert.All(gaps, g => Assert.False(string.IsNullOrWhiteSpace((string?)g!["reason"])));
        var missing = Assert.Single(gaps, g => (string?)g!["block"] == "OB_Unknown.xml")!;
        Assert.Equal("OB_Unknown", (string?)missing["blockName"]);
        Assert.Equal("Missing OB SecondaryType", (string?)missing["reason"]);
        Assert.Equal("OB class not analysed: FutureClass", (string?)Assert.Single(gaps, g => (string?)g!["blockName"] == "Future")!["reason"]);
    }

    [Fact]
    public void Cross_block_rules_are_off_without_semanticRules()
    {
        var golden = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures, "default-audit.golden.json")))!;
        foreach (var f in golden["findings"]!.AsArray())
        {
            f!["file"] = Path.Combine(root, (string)f["file"]!);
            f["message"] = ((string)f["message"]!).Replace("{fixture}/", root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        Assert.Equal(golden.ToJsonString(), EngineeringQualityAudit.Audit(root, "[]", "", 100).ToJsonString());
        Assert.Equal(golden.ToJsonString(), EngineeringQualityAudit.Audit(root, "[]", "", 100, semanticRules: false).ToJsonString());
    }
}
