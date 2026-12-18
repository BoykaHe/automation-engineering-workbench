using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using Xunit;

// Whoever decides on read or write uses the same proof: reference analysis, coupling and the sample's writer list.
public sealed class PlcAccessDirectionTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("access-direction-").FullName;
    public void Dispose() => Directory.Delete(directory, true);

    // The operand is the source of its wire for inputs and InOut pins, and behind the pin for outputs, as TIA exports it.
    private static string Block(string part, string pin, bool output)
    {
        const string ident = "<IdentCon UId=\"21\"/>";
        string self = $"<NameCon UId=\"22\" Name=\"{pin}\"/>";
        return $"""
            <Document><SW.Blocks.FC ID="0"><AttributeList><Name>FC_Part</Name><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList>
              <SW.Blocks.CompileUnit ID="1" CompositionName="CompileUnits"><AttributeList><NetworkSource>
                <FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5"><Parts>
                  <Access Scope="GlobalVariable" UId="21"><Symbol><Component Name="Tag"/></Symbol></Access><Part Name="{part}" UId="22"/></Parts>
                  <Wires><Wire UId="23">{(output ? self + ident : ident + self)}</Wire></Wires></FlgNet>
              </NetworkSource><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
            </ObjectList></SW.Blocks.FC></Document>
            """;
    }

    public static TheoryData<string, string, bool, string> Matrix => new()
    {
        { "Contact", "operand", false, "Read" }, { "Gt", "in1", false, "Read" }, { "TON", "IN", false, "Read" }, { "TON", "PT", false, "Read" },
        { "CTU", "PV", false, "Read" }, { "Move", "in", false, "Read" }, { "Coil", "operand", false, "Write" }, { "SCoil", "operand", false, "Write" },
        { "RCoil", "operand", false, "Write" }, { "PCoil", "operand", false, "Write" }, { "Move", "out1", true, "Write" }, { "TON", "Q", true, "Write" },
        { "TON", "ET", true, "Write" }, { "TOF", "Q", true, "Write" }, { "TP", "ET", true, "Write" }, { "TONR", "Q", true, "Write" },
        { "CTU", "CV", true, "Write" }, { "CTU", "Q", true, "Write" }, { "CTD", "CV", true, "Write" }, { "CTUD", "QU", true, "Write" },
        { "CTUD", "QD", true, "Write" }, { "Sr", "q", true, "Write" }, { "Sr", "operand", false, "ReadWrite" }, { "Rs", "operand", false, "ReadWrite" },
        { "PBox", "bit", false, "ReadWrite" }, { "NBox", "bit", false, "ReadWrite" }, { "PContact", "bit", false, "ReadWrite" },
        { "NContact", "bit", false, "ReadWrite" }, { "PContact", "operand", false, "Read" }, { "Inc", "operand", false, "ReadWrite" },
        { "Calculate", "in3", false, "Read" }, { "Sel", "in0", false, "Read" }, { "Mux", "in4", false, "Read" }, { "Shl", "n", false, "Read" },
        { "Swap", "in", false, "Read" }, { "MoveBlockI", "IN", false, "Read" }, { "BLKMOV", "SRCBLK", false, "Read" },
        { "BLKMOV", "DSTBLK", true, "Write" }, { "MoveBlockI", "OUT", true, "Write" }, { "FillBlockI", "OUT", true, "Write" },
        { "MOVE_BLK_VARIANT", "DEST", true, "Write" }, { "SET_BF", "operand", false, "Unknown" }, { "RESET_BF", "operand", false, "Unknown" },
        { "Chars_TO_Strg", "Chars", false, "Unknown" }, { "Strg_TO_Chars", "Chars", false, "Unknown" }, { "GET", "RD_1", false, "Unknown" },
        { "VendorBox", "data", false, "Unknown" },
    };

    [Theory, MemberData(nameof(Matrix))]
    public void Every_analysis_gives_the_same_direction(string part, string pin, bool output, string kind)
    {
        string file = Path.Combine(directory, "FC_Part.xml"), text = Block(part, pin, output);
        File.WriteAllText(file, text);
        JsonObject Query(string action, string target = "") => PlcOfflineReferences.Analyze(directory, action, target, 10, 0, 500);

        var accesses = Query("accesses", "\"Tag\"");
        Assert.Equal(kind, (string?)Assert.Single(accesses["rows"]!.AsArray())!["accessKind"]);
        Assert.Equal(kind == "Unknown" ? 1 : 0, (int?)accesses["unknownCount"]);
        Assert.Equal(kind == "Write" ? 1 : 0, Query("writeOnly")["rows"]!.AsArray().Count);

        var document = XDocument.Parse(text);
        var coupling = Assert.Single(PlcBlockCouplingAnalyzer.Analyze(OfflineAnalysisLogic.ParseText(text, file), document, []));
        Assert.Equal(kind, coupling.Access, StringComparer.OrdinalIgnoreCase);

        var trace = SignalTrace.Writers(directory, "Tag");
        Assert.Equal(kind is "Write" or "ReadWrite" ? 1 : 0, trace.Writers.Count);
        Assert.Equal(kind == "Unknown" ? 1 : 0, trace.PossibleWriters.Count);
    }

    [Fact]
    public void A_tag_at_an_unknown_pin_is_never_reported_as_unwritten()
    {
        File.WriteAllText(Path.Combine(directory, "Tags.xml"), """
            <Document><SW.Tags.PlcTagTable ID="0"><AttributeList><Name>Tags</Name></AttributeList><ObjectList><SW.Tags.PlcTag ID="1"><AttributeList>
              <DataTypeName>Bool</DataTypeName><LogicalAddress>%M0.0</LogicalAddress><Name>Tag</Name></AttributeList></SW.Tags.PlcTag></ObjectList>
            </SW.Tags.PlcTagTable></Document>
            """);
        File.WriteAllText(Path.Combine(directory, "Reader.xml"), Block("Contact", "operand", false).Replace("FC_Part", "FC_Reader"));
        JsonObject Unwritten() => PlcOfflineReferences.Analyze(directory, "readOnlyUnwritten", "", 10, 0, 500);
        Assert.Single(Unwritten()["rows"]!.AsArray());
        foreach (var (part, pin, output) in new[] { ("TON", "Q", true), ("VendorBox", "data", false) })
        {
            File.WriteAllText(Path.Combine(directory, "FC_Part.xml"), Block(part, pin, output));
            Assert.Empty(Unwritten()["rows"]!.AsArray());
        }
        Assert.Equal(1, (int?)Unwritten()["excludedForUnknownAccess"]);
        Assert.Contains("unknown direction", PlcOfflineReferences.Analyze(directory, "trace", "\"Tag\"", 10, 0, 500)["warnings"]!.ToJsonString());
        Assert.Contains("unknown direction", PlcOfflineReferences.Analyze(directory, "impact", "\"Tag\"", 10, 0, 500)["warnings"]!.ToJsonString());
    }

    [Fact]
    public void Trace_and_impact_list_and_follow_accesses_of_unknown_direction()
    {
        // Tag reaches Next only through a pin of unknown direction; a coil writes Next.
        string box = Block("VendorBox", "data", false), second = "<Access Scope=\"GlobalVariable\" UId=\"31\"><Symbol>"
            + "<Component Name=\"Next\"/></Symbol></Access>"
            + "<Part Name=\"Coil\" UId=\"32\"/></Parts>";
        File.WriteAllText(Path.Combine(directory, "FC_Part.xml"), box.Replace("</Parts>", second)
            .Replace("</Wires>", "<Wire UId=\"33\"><IdentCon UId=\"31\"/><NameCon UId=\"32\" Name=\"operand\"/></Wire></Wires>"));
        var hop = Assert.Single(PlcOfflineReferences.Analyze(directory, "trace", "\"Tag\"", 10, 0, 500)["rows"]!.AsArray())!;
        Assert.Equal(("\"Next\"", "Unknown", "FC_Part", 1), ((string?)hop["to"], (string?)hop["kind"], (string?)hop["blockName"], (int?)hop["network"]));
        var reader = Assert.Single(PlcOfflineReferences.Analyze(directory, "impact", "\"Tag\"", 10, 0, 500)["rows"]!.AsArray())!;
        Assert.Equal(("Unknown", "FC_Part", 1), ((string?)reader["kind"], (string?)reader["blockName"], (int?)reader["network"]));
    }

    [Fact]
    public void Unknown_operands_of_one_call_are_no_writers_of_each_other()
    {
        File.WriteAllText(Path.Combine(directory, "FC_Use.s7dcl"), "FUNCTION \"FC_Use\" : Void\n    { S7_Language := \"SCL\" }\n    NETWORK\n"
            + "        \"FC_U\"(a := \"A\", b := \"B\", c := \"C\", q => \"Q\");\n    END_NETWORK\nEND_FUNCTION\n");
        var trace = PlcOfflineReferences.Analyze(directory, "trace", "\"A\"", 10, 0, 500);
        var hop = Assert.Single(trace["rows"]!.AsArray())!;
        Assert.Equal(("\"Q\"", "Unknown", 1), ((string?)hop["to"], (string?)hop["kind"], (int?)hop["depth"]));
        Assert.Equal(0, (int?)trace["cyclesStopped"]);
        Assert.Contains("3 accesses have an unknown direction", trace["warnings"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Trace_lists_an_unknown_operand_after_a_read_once_and_does_not_follow_it()
    {
        // The contact reads Tag; Next is at a pin of unknown direction in the same network, and FC_Next copies Next to Last.
        string Access(string name, int id) => $"<Access Scope=\"GlobalVariable\" UId=\"{id}\"><Symbol><Component Name=\"{name}\"/></Symbol></Access>";
        string Wire(int access, int part, string pin) =>
            $"<Wire UId=\"{access + 10}\"><IdentCon UId=\"{access}\"/><NameCon UId=\"{part}\" Name=\"{pin}\"/></Wire>";
        File.WriteAllText(Path.Combine(directory, "FC_Part.xml"), Block("Contact", "operand", false)
            .Replace("</Parts>", Access("Next", 31) + "<Part Name=\"VendorBox\" UId=\"32\"/></Parts>").Replace("</Wires>", Wire(31, 32, "data") + "</Wires>"));
        File.WriteAllText(Path.Combine(directory, "FC_Next.xml"), Block("Contact", "operand", false)
            .Replace("FC_Part", "FC_Next").Replace("\"Tag\"", "\"Next\"")
            .Replace("</Parts>", Access("Last", 31) + "<Part Name=\"Coil\" UId=\"32\"/></Parts>").Replace("</Wires>", Wire(31, 32, "operand") + "</Wires>"));
        var hop = Assert.Single(PlcOfflineReferences.Analyze(directory, "trace", "\"Tag\"", 10, 0, 500)["rows"]!.AsArray())!;
        Assert.Equal(("\"Next\"", "Unknown"), ((string?)hop["to"], (string?)hop["kind"]));
    }

    [Fact]
    public void Impact_on_a_block_warns_about_its_own_accesses_of_unknown_direction()
    {
        File.WriteAllText(Path.Combine(directory, "FC_Part.xml"), Block("VendorBox", "data", false));
        File.WriteAllText(Path.Combine(directory, "Reader.xml"), Block("Contact", "operand", false).Replace("FC_Part", "FC_Reader"));
        var impact = PlcOfflineReferences.Analyze(directory, "impact", "FC_Part", 10, 0, 500);
        Assert.Empty(impact["rows"]!.AsArray());
        Assert.Contains("1 accesses have an unknown direction", impact["warnings"]!.ToJsonString(), StringComparison.Ordinal);
    }

    // The cyclic program and an interrupt share Tag; the interrupt writes it with a coil.
    private void Programs(string part, string pin)
    {
        static string Ob(string name, string kind, string block) => block.Replace("SW.Blocks.FC", "SW.Blocks.OB").Replace("<Name>FC_Part</Name>",
            $"<Name>{name}</Name><SecondaryType>{kind}</SecondaryType>");
        File.WriteAllText(Path.Combine(directory, "Main.xml"), Ob("Main", "ProgramCycle", Block(part, pin, false)));
        File.WriteAllText(Path.Combine(directory, "Cyclic.xml"), Ob("Cyclic", "CyclicInterrupt", Block("Coil", "operand", false)));
        File.WriteAllText(Path.Combine(directory, "Second.xml"), Block("Coil", "operand", false).Replace("FC_Part", "FC_Second"));
        File.WriteAllText(Path.Combine(directory, "Use.scl"), "FUNCTION \"FC_Use\" : Void\nVERSION : 0.1\nBEGIN\n    \"FC_Missing\"(a := \"Db\".x);\n"
            + "    \"Db\".y := TRUE;\nEND_FUNCTION\n");
    }

    [Theory]
    [InlineData("VendorBox", "data")] [InlineData("SET_BF", "operand")] [InlineData("Sel", "in0")] [InlineData("Calculate", "in1")]
    [InlineData("MoveBlockI", "IN")]
    public void An_unknown_direction_never_removes_a_finding_of_the_hazard_and_quality_rules(string part, string pin)
    {
        JsonObject Audit() => EngineeringQualityAudit.Audit(directory, "[]", "", 100, true, true, "", "plc-core", null);
        string[] Rules(JsonObject report) => report["findings"]!.AsArray().Select(f => (string?)f!["rule"] + " " + Path.GetFileName((string?)f["file"]))
            .Concat((report["guideline"]?["findings"] as JsonArray ?? []).Select(f => (string?)f!["rule"] + " " + Path.GetFileName((string?)f["file"])))
            .Order(StringComparer.Ordinal).ToArray();
        // A contact is the proven read that every one of these pins counted as before.
        Programs("Contact", "operand");
        var before = Rules(Audit());
        Assert.Contains(before, r => r.StartsWith("cross-ob-shared-write", StringComparison.Ordinal));
        Programs(part, pin);
        var report = Audit();
        Assert.Equal(before, Rules(report));
        string conflict = (string)report["findings"]!.AsArray().Single(f => (string?)f!["rule"] == "cross-ob-shared-write")!["message"]!;
        Assert.Contains(part is "VendorBox" or "SET_BF" ? "Main (read or write)" : "Main (Read)", conflict, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"Tag\" := 1;", "write")] [InlineData("\"X\" := \"Tag\" + 1;", "read")] [InlineData("\"Tag\" += 1;", "readWrite")]
    [InlineData("#t(IN := \"Tag\", PT := T#1s);", "unknown")] [InlineData("\"Db\".T.TON(IN := \"Tag\", PT := T#1s);", "read")]
    [InlineData("\"Db\".T.TON(IN := \"X\", Q => \"Tag\");", "write")] [InlineData("\"X\" := ABS(\"Tag\");", "read")]
    [InlineData("Strg_TO_Chars(Strg := \"X\", Chars := \"Tag\");", "unknown")] [InlineData("\"X\" := INT_TO_REAL(\"Tag\");", "read")]
    [InlineData("\"FB_User\"(a := \"Tag\");", "unknown")] [InlineData("\"FB_User\"(a := \"Tag\" OR \"X\");", "read")]
    [InlineData("IF (\"Tag\") THEN ; END_IF;", "read")] [InlineData("\"Arr\"[\"Tag\"] := 1;", "read")]
    public void Text_coupling_proves_its_reads(string statement, string access)
    {
        var block = OfflineAnalysisLogic.ParseText("FUNCTION \"F\" : Void\nBEGIN\n    " + statement + "\nEND_FUNCTION\n", "F.scl");
        Assert.Equal(access, PlcBlockCouplingAnalyzer.Analyze(block, null, []).First(c => c.Operand == "\"Tag\"").Access);
    }
}
