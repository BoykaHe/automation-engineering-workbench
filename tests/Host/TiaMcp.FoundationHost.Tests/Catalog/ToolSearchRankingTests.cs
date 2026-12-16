using System.Text.Json.Nodes;
using Xunit;

[Collection(BundleSelectionCollection.Name)]
public sealed class ToolSearchRankingTests
{
    private const string BlockWord = "\u7A0B\u5E8F\u5757";
    private const string ExportWord = "\u5BFC\u51FA";

    public static IEnumerable<object[]> Releases => B3HostPortsTests.Releases;

    [Theory]
    [InlineData("14sp1", 71, 62, 41, 0, 21, 15, 151)]
    [InlineData("15.1", 87, 78, 63, 8, 21, 16, 181)]
    [InlineData("16", 93, 87, 73, 9, 21, 16, 195)]
    [InlineData("17", 99, 95, 78, 10, 23, 17, 210)]
    [InlineData("18", 104, 100, 89, 10, 24, 17, 221)]
    [InlineData("19", 128, 120, 110, 10, 28, 17, 228)]
    [InlineData("20", 134, 126, 114, 10, 29, 21, 243)]
    [InlineData("21", 141, 132, 118, 10, 30, 22, 253)]
    public async Task English_queries_keep_their_matching_sets_and_rank_core_tools_first(
        string release, int connect, int compile, int download, int watchTable, int tagTable, int exportBlock, int plc)
    {
        using var fixture = new DiscoveryFixture(release);
        var browse = await fixture.Call("FindTools", new { limit = fixture.Tools.Count });
        var roster = browse["data"]!["items"]!.AsArray().Chunk(3)
            .Select(row => (Name: ToolName(row[0]), Description: (string)row[1]!)).ToArray();
        Assert.Equal(fixture.Tools.Select(tool => tool.ProtocolTool.Name).Order(StringComparer.Ordinal), roster.Select(tool => tool.Name));
        var first = new Dictionary<string, string?>();
        foreach (var (query, count) in new[] {
            ("connect", connect), ("compile", compile), ("download", download), ("watch table", watchTable),
            ("tag table", tagTable), ("export block", exportBlock), ("plc", plc) })
        {
            var result = await Search(fixture, query);
            Assert.Equal(count, result.Count);
            Assert.Equal(ExpectedEnglishNames(roster, query), result.Names.Order(StringComparer.Ordinal));
            first[query] = result.Names.FirstOrDefault();
        }
        Assert.Equal("ConnectPortal", first["connect"]);
        // DownloadPlc first appears in V15.1 in manifest/version-tools.json.
        if (release != "14sp1") Assert.Equal("DownloadPlc", first["download"]);
        Assert.Equal("CompilePlcSoftware", first["compile"]);
    }

    // Base search requires all words to match and a name hit for multi-word queries.
    // None of these words occur in the mojibake alias.
    private static IEnumerable<string> ExpectedEnglishNames(IEnumerable<(string Name, string Description)> roster, string query)
    {
        var words = query.Split(' ');
        return roster.Where(tool => words.All(word => tool.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
                || tool.Description.Contains(word, StringComparison.OrdinalIgnoreCase))
            && (words.Length == 1 || words.Any(word => tool.Name.Contains(word, StringComparison.OrdinalIgnoreCase))))
            .Select(tool => tool.Name).Order(StringComparer.Ordinal);
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Chinese_capabilities_return_the_ordered_English_results(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        foreach (var (english, queries) in new[] {
            ("block", new[] { BlockWord }), ("import", new[] { "\u5BFC\u5165" }),
            ("tag table", new[] { "\u53D8\u91CF\u8868" }), ("watch table", new[] { "\u76D1\u63A7\u8868" }), ("download", new[] { "\u4E0B\u8F7D" }),
            ("export block", new[] { ExportWord + BlockWord, ExportWord + " " + BlockWord, ExportWord + " block",
                ExportWord + "block", ExportWord + BlockWord + " block" }),
            ("compile", new[] { "\u7F16\u8BD1", "\u7F16\u8BD1 compile" }) })
        {
            var expected = await Search(fixture, english);
            foreach (string query in queries)
            {
                var actual = await Search(fixture, query);
                Assert.Equal(expected.Count, actual.Count);
                Assert.Equal(expected.Names, actual.Names);
            }
            if (english == "compile") Assert.Equal("CompilePlcSoftware", expected.Names[0]);
        }
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Repeated_English_words_keep_multiword_matching(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        var single = await Search(fixture, "block");
        var repeated = await Search(fixture, "block block");
        var nameHits = single.Names.Where(name => name.Contains("block", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.True(nameHits.Length < single.Count);
        Assert.Equal(nameHits.Length, repeated.Count);
        Assert.Equal(nameHits, repeated.Names);
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Cjk_punctuation_separates_capability_words(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        var joined = await Search(fixture, ExportWord + BlockWord);
        Assert.NotEmpty(joined.Names);
        foreach (char separator in "\uFF0C\u3001\uFF1B\u3002\uFF01\uFF1F\uFF08\uFF09\uFF1A\u3000")
        {
            var separated = await Search(fixture, ExportWord + separator + BlockWord);
            Assert.Equal(joined.Count, separated.Count);
            Assert.Equal(joined.Names, separated.Names);
        }
        Assert.Equal(joined.Names, (await Search(fixture, "export\u3000block")).Names);
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Unmapped_Chinese_runs_preserve_aliases_and_explain_zero_matches(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        Assert.Contains("WritePlcSclSourceFile", (await Search(fixture, "\u4E71\u7801")).Names);
        foreach (string query in new[] { "\u672A\u77E5\u8BCD\u6C47", "\u5BFC\u51FA\u672A\u77E5\u8BCD\u6C47" })
        {
            var result = await Search(fixture, query);
            Assert.Equal(0, result.Count);
            Assert.Contains("No tool matches '" + query + "'", result.Summary);
            Assert.Contains("Try fewer or more general words", result.Summary);
            Assert.Contains("call FindTools with an empty query", result.Summary);
            Assert.EndsWith("Chinese words are matched through a fixed vocabulary; try English capability words such as 'block' or 'tag table'.",
                result.Summary);
        }
    }

    internal static async Task<(string[] Names, int Count, string Summary)> Search(DiscoveryFixture fixture, string query)
    {
        var result = await fixture.Call("FindTools", new { query, limit = fixture.Tools.Count });
        Assert.True((bool?)result["ok"], result.ToJsonString());
        var data = result["data"]!;
        var names = data["items"]!.AsArray().Where((_, i) => i % 3 == 0)
            .Select(ToolName).ToArray();
        int count = (int)data["matchingCount"]!;
        Assert.Equal(count, names.Length);
        return (names, count, (string)data["summary"]!);
    }

    private static string ToolName(JsonNode? signature) => ((string)signature!).Split('(')[0];
}
