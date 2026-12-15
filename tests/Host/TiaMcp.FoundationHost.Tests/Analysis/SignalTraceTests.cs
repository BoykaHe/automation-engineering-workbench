using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Tests.Shared;
using Xunit;

public sealed class SignalTraceTests
{
    private static string Root => TestPaths.RepositoryRoot(AppContext.BaseDirectory);
    private static string Sample => Path.Combine(Root, "content", "reference", "samples", "aew-sample-v21");
    private static string Golden => Path.Combine(Root, "tests", "Host", "TiaMcp.FoundationHost.Tests", "Fixtures", "SignalTrace",
        "aew-sample-v21.golden.json");
    private static JsonObject Manifest => JsonNode.Parse(File.ReadAllText(Path.Combine(Sample, "sample.json")))!.AsObject();

    [Fact]
    public void Sample_trace_targets_match_the_golden_bytes()
    {
        var traces = new JsonObject();
        foreach (var target in Manifest["traceTargets"]!.AsArray())
        {
            string symbol = (string)target!["symbol"]!;
            traces[symbol] = SignalTrace.ToJson(SignalTrace.Writers(Path.Combine(Sample, "blocks"), symbol));
        }
        string actual = traces.ToJsonString(new JsonSerializerOptions { WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n") + "\n";
        if (Environment.GetEnvironmentVariable("TIA_MCP_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Golden)!);
            File.WriteAllText(Golden, actual);
            Assert.Fail("The SignalTrace golden was regenerated. Unset TIA_MCP_UPDATE_GOLDEN and rerun to verify.");
        }
        Assert.Equal(File.ReadAllText(Golden), actual);
    }

    [Fact]
    public void Every_trace_target_finds_the_writers_its_manifest_names()
    {
        foreach (var target in Manifest["traceTargets"]!.AsArray())
        {
            var trace = SignalTrace.Writers(Path.Combine(Sample, "blocks"), (string)target!["symbol"]!);
            var expected = target["writers"]!.AsArray().Select(w => ((string)w!["block"]!, (int)w["network"]!)).ToArray();
            Assert.Equal(expected, trace.Writers.Select(w => (w.Block, w.Network)).ToArray());
            Assert.Equal(SignalTrace.PlcSymbol, Assert.Single(trace.Path).Kind);
        }
    }

    [Fact]
    public void Manifest_lists_every_export_with_its_block_attributes()
    {
        var blocks = Manifest["blocks"]!.AsArray().OfType<JsonObject>().ToArray();
        var files = Directory.GetFiles(Path.Combine(Sample, "blocks")).Select(f => "blocks/" + Path.GetFileName(f)).Order(StringComparer.Ordinal);
        Assert.Equal(files, blocks.Select(b => (string)b["file"]!).Order(StringComparer.Ordinal));
        foreach (var block in blocks)
        {
            var root = XDocument.Load(Path.Combine(Sample, (string)block["file"]!)).Root!.Elements()
                .Single(e => e.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal));
            var attributes = root.Element("AttributeList")!;
            Assert.Equal((string?)attributes.Element("Name"), (string)block["name"]!);
            Assert.Equal(root.Name.LocalName, (string)block["type"]!);
            Assert.Equal((string?)attributes.Element("ProgrammingLanguage"), (string?)block["language"]);
        }
    }

    [Fact]
    public void Quote_keeps_quoted_paths_and_quotes_each_component()
    {
        Assert.Equal("\"DB_Out\".\"Lamp\"", SignalTrace.Quote("DB_Out.Lamp"));
        Assert.Equal("\"B2_Lamp\"", SignalTrace.Quote(" B2_Lamp "));
        Assert.Equal("\"DB_Out\".\"Lamp\"", SignalTrace.Quote("\"DB_Out\".\"Lamp\""));
        Assert.Throws<ArgumentException>(() => SignalTrace.Quote(" "));
    }

    [Fact]
    public void Network_source_keeps_the_bytes_the_host_parked_before_it_was_shared()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Sample, "blocks"), "*.xml"))
        {
            string xml = File.ReadAllText(file);
            // The host's former inline form of ParkNetworks.
            var units = TiaMcp.Adapters.Contracts.SafeXml.ParseDocument(xml).Descendants().Where(node => node.Name.LocalName == "SW.Blocks.CompileUnit");
            string previous = new XElement("Document", units).ToString(SaveOptions.DisableFormatting);
            Assert.Equal(previous, PlcProgramRenderer.NetworkSource(xml));
        }
    }
}
