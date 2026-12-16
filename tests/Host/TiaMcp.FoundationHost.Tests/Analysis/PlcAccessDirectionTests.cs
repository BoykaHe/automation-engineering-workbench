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
