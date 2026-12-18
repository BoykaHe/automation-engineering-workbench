using System.Xml.Linq;
using Xunit;
using static TiaMcp.Logic.ModelContextProtocol.PlcBlockCouplingAnalyzer;
using TiaMcp.Logic.ModelContextProtocol;

public sealed class PlcBlockCouplingAnalyzerTests : IDisposable
{
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Guideline");
    private readonly string root = Directory.CreateTempSubdirectory("coupling-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    private static List<Coupling> Read(string file, List<string>? notRead = null)
    {
        var doc = OfflineAnalysisLogic.ParseFile(file);
        var xml = file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? XDocument.Load(file) : null;
        return Analyze(doc, xml, notRead ?? new List<string>());
    }

    private static int Line(string file, string text) =>
        Array.FindIndex(File.ReadAllLines(file), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    private List<Coupling> ReadScl(string body)
    {
        string file = Path.Combine(root, "FB_Body.scl");
        File.WriteAllText(file, "FUNCTION_BLOCK \"FB_Body\"\nVERSION : 0.1\nVAR\n    w : Word;\nEND_VAR\nBEGIN\n" + body + "\nEND_FUNCTION_BLOCK\n");
        return Read(file);
    }

    [Fact]
    public void SimaticMl_export_yields_address_and_global_records_per_network()
    {
        var records = Read(Path.Combine(Fixtures, "FB_GuideXml.xml"));
        var address = Assert.Single(records, r => r.Kind == CouplingKind.AbsoluteAddress);
        Assert.Equal("%I0.3", address.Operand);
        Assert.Equal(1, address.Network);
        Assert.Null(address.Line);
        Assert.Equal("read", address.Access);
        Assert.Equal("", address.Root);
        var globals = records.Where(r => r.Kind == CouplingKind.GlobalData).ToList();
        Assert.Equal(new[] { "\"MCP_RC_DB\".Status.Ready", "\"MCP_RC_DB\".Count" }, globals.Select(g => g.Operand));
        Assert.All(globals, g =>
        {
            Assert.Equal("MCP_RC_DB", g.Root);
            Assert.Equal(1, g.Network);
            Assert.False(g.SingleComponent);
        });
        Assert.Equal("read", globals[0].Access);
    }

    [Fact]
    public void Text_source_yields_lines_and_directions_but_skips_comments_strings_slices_and_calls()
    {
        string file = Path.Combine(Fixtures, "FB_Sequence.scl");
        var notRead = new List<string>();
        var records = Read(file, notRead);
        Assert.Empty(notRead);
        Assert.Collection(records,
            r =>
            {
                Assert.Equal(CouplingKind.AbsoluteAddress, r.Kind);
                Assert.Equal("%M10.0", r.Operand);
                Assert.Equal(Line(file, "%M10.0 := TRUE;"), r.Line);
                Assert.Equal(1, r.Network);
                Assert.Equal("write", r.Access);
            },
            r =>
            {
                Assert.Equal(CouplingKind.GlobalData, r.Kind);
                Assert.Equal("Recipe_DB", r.Root);
                Assert.Equal("\"Recipe_DB\".step", r.Operand);
                Assert.Equal(Line(file, "\"Recipe_DB\".step"), r.Line);
                Assert.Equal("read", r.Access);
                Assert.False(r.SingleComponent);
            });
    }

    [Fact]
    public void Text_directions_cover_slices_indexes_and_call_outputs()
    {
        var records = ReadScl("    \"Tag\".%X0 := TRUE;\n    \"DB\".a[1].b := 1;\n    \"FC\"(x => \"Out\".y, z := \"In\".v);\n    #w := %DB1.DBW2;\n" +
            "    %Q0.1 := \"Flag\";\n    #w := %IW4;\n    #arr[1].\"x\".y := 1;\n    #w := \"DB\".arr[1].\"x\";");
        Assert.Equal(new[] { "\"Tag\".%X0", "\"DB\".a[1].b", "\"Out\".y", "\"In\".v", "%DB1.DBW2", "%Q0.1", "\"Flag\"", "%IW4",
            "\"DB\".arr[1].\"x\"" }, records.Select(r => r.Operand));
        // z can be an InOut of FC: its interface is not read here.
        Assert.Equal(new[] { "write", "write", "write", "unknown", "read", "write", "read", "read", "read" }, records.Select(r => r.Access));
        Assert.Equal(new[] { true, false, false, false, false, false, true, false, false }, records.Select(r => r.SingleComponent));
        Assert.Equal(new[] { "Tag", "DB", "Out", "In", "", "", "Flag", "", "DB" }, records.Select(r => r.Root));
        Assert.DoesNotContain(records, r => r.Kind == CouplingKind.GlobalData && r.Root == "x");
    }

    [Fact]
    public void Non_text_networks_are_reported_as_not_read()
    {
        var doc = new OfflineAnalysisLogic.BlockDocument { Format = "SCL", BlockName = "FB_Lad", BlockType = "FB" };
        doc.Networks.Add(new OfflineAnalysisLogic.NetworkInfo { Index = 1, Language = "LAD" });
        var notRead = new List<string>();
        Assert.Empty(Analyze(doc, null, notRead));
        Assert.Equal("Network 1 (LAD) is not SCL or SIMATIC SD text.", Assert.Single(notRead));
    }

    [Fact]
    public void Root_kind_uses_the_exported_block_types()
    {
        var types = BlockTypes(new[] {
            ("Line_DB", "GlobalDB", ""), ("IDB_X", "InstanceDB", ""), ("FB_Axis", "FB", ""), ("IDB_Axis", "GlobalDB", "\"FB_Axis\""),
            ("DB_Typed", "GlobalDB", "\"UDT_X\""), ("DB_Orphan", "GlobalDB", "\"FB_Missing\""), ("line_db", "FC", ""),
        });
        Assert.Equal("globalDb", RootKind("Line_DB", types));
        Assert.Equal("globalDb", RootKind("LINE_DB", types));
        Assert.Equal("instanceDb", RootKind("IDB_X", types));
        Assert.Equal("instanceDb", RootKind("IDB_Axis", types));
        Assert.Equal("globalDb", RootKind("DB_Typed", types));
        Assert.Equal("globalDb", RootKind("DB_Orphan", types));
        Assert.Equal("globalData", RootKind("Recipe_DB", types));
        Assert.Equal("globalData", RootKind("FB_Axis", types));
    }
}
