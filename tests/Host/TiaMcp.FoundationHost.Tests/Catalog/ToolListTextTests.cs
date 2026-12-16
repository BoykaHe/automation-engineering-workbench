using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.V4;
using Xunit;
using Xunit.Abstractions;
using Data = TiaMcp.FoundationHost.ReleaseCatalogData;

[Collection(BundleSelectionCollection.Name)]
public sealed class ToolListTextTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Releases => B3HostPortsTests.Releases;

    internal static async Task<(Tool[] Tools, int Bytes)> Served(string release, string profile)
    {
        using var fixture = new OperatorSessionTestsPlc.Fixture(release, profile);
        using var session = await SharedReleaseHost.CreateHostSessionForTest(fixture.Options, false, source => source, CancellationToken.None);
        var tools = session.Tools.Select(tool => tool.ProtocolTool).ToArray();
        return (tools, JsonSerializer.SerializeToUtf8Bytes(new ListToolsResult { Tools = tools }, McpJsonUtilities.DefaultOptions).Length);
    }

    // A note leaves the list only because GetToolUsage of the same release holds it, word for word.
    [Theory, MemberData(nameof(Releases))]
    public async Task Every_text_left_out_of_the_list_is_in_the_usage_of_that_tool(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        int moved = 0;
        foreach (var tool in fixture.Tools.Select(entry => entry.ProtocolTool))
        {
            string listed = tool.Description!;
            string usage = (string)(await fixture.Call("GetToolUsage", new { toolName = tool.Name }))["data"]!["description"]!;
            Assert.Equal(listed, ToolListText.Listed(usage));
            if (BehaviorCapabilities.EntryPolicy(typeof(ToolListTextTests).Assembly, release, tool.Name, BehaviorPolicy.NotApplicable)
                == BehaviorPolicy.Current)
                Assert.Contains(BehaviorCapabilities.CurrentDisclosure, usage, StringComparison.Ordinal);
            foreach (string note in ToolListText.Notes.Where(note => usage.Contains(note, StringComparison.Ordinal)))
            {
                moved++;
                Assert.DoesNotContain(note, listed, StringComparison.Ordinal);
            }
            foreach (var (full, brief) in ToolListText.Shortened.Where(pair => usage.Contains(pair.Full, StringComparison.Ordinal)))
            {
                Assert.DoesNotContain(full, listed, StringComparison.Ordinal);
                Assert.Contains(brief, listed, StringComparison.Ordinal);
            }
            // The list names the operation kind and repeats none of the old disclaimers.
            Assert.Matches(@"^(\[[^\]]+\])*\[(SESSION|READ|WRITE|FILE|OFFLINE|ONLINE|ONLINE-WRITE|EXECUTE|UI)\]", listed);
            Assert.DoesNotMatch("behaviorPolicy=current; |native unverified|Native unverified|[Nn]ative acceptance NOT RUN", listed);
        }
        Assert.True(moved > fixture.Tools.Count, release + " moved " + moved);
    }

    // What a call does to a project, a PLC or a file is never a side note.
    [Theory, MemberData(nameof(Releases))]
    public void Safety_words_of_a_left_out_text_stay_in_the_list(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        using var session = fixture.EnterSession();
        var complete = HostConfiguration.Current.Catalog!.All;
        foreach (var tool in fixture.Tools.Select(entry => entry.ProtocolTool))
        {
            string full = complete[tool.Name].Tool.Description!.Replace(BehaviorCapabilities.CurrentDisclosure, "");
            foreach (string word in new[] { "delet", "irreversible", "undone", "never repl", "go online", "goes online", "must not", "approved and audited",
                "Workbench approval", "stops the CPU" })
                if (full.Contains(word, StringComparison.OrdinalIgnoreCase))
                    Assert.True(tool.Description!.Contains(word, StringComparison.OrdinalIgnoreCase), $"{release}/{tool.Name}: {word}");
        }
    }

    [Fact]
    public void Every_note_still_belongs_to_a_tool()
    {
        var unused = ToolListText.Notes.Concat(ToolListText.Shortened.Select(pair => pair.Full)).ToHashSet(StringComparer.Ordinal);
        foreach (string release in Releases.Select(row => (string)row[0]))
        {
            using var fixture = new DiscoveryFixture(release);
            using var session = fixture.EnterSession();
            foreach (var tool in HostConfiguration.Current.Catalog!.All.Values)
                unused.RemoveWhere(note => tool.Tool.Description!.Contains(note, StringComparison.Ordinal));
        }
        Assert.Empty(unused);
    }

    [Fact]
    public void Examples_keep_their_spaces()
    {
        Assert.Equal("[FILE] Write. Example: {\"a\":\"VAR\\n  x  : INT\"}. Examples: GetToolUsage(toolName).",
            ToolListText.Listed("[PLC foundation; native unverified][FILE] [v17-project-safe-v1] Write. Native unverified. "
                + "Example: {\"a\":\"VAR\\n  x  : INT\"} (Sample targets require binding; "
                + "GetToolUsage explains this release's parameters and results.). Examples: GetToolUsage(toolName). "
                + BehaviorCapabilities.CurrentDisclosure));
        Assert.Equal("No save.", ToolListText.Listed("Native unverified. No save; native acceptance NOT RUN."));
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task The_compact_list_is_small_and_reaches_every_tool(string release)
    {
        var (tools, bytes) = await Served(release, "compact");
        output.WriteLine($"{release} compact ({tools.Length} tools): {bytes} bytes");
        Assert.Equal(Data.CompactNames, tools.Select(tool => tool.Name));
        Assert.InRange(tools.Length, 24, 29);
        foreach (string bridge in new[] { "FindTools", "CallTool", "PreviewToolCall", "RunReadOnlyToolBatch" }) Assert.Contains(bridge, Data.CompactNames);
        Assert.All(tools, tool => Assert.Null(tool.OutputSchema));
        Assert.True(bytes < 40_000, $"{release} compact tools/list: {bytes}");
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task The_instructions_name_only_tools_that_compact_lists_or_CallTool_reaches(string release)
    {
        var known = (await Served(release, "full")).Tools.Select(tool => tool.Name).ToHashSet(StringComparer.Ordinal);
        static string[] Names(string text) => Regex.Matches(text, @"\b[A-Z][a-z]+(?:[A-Z][A-Za-z0-9]*)+\b").Select(match => match.Value).ToArray();
        Assert.Empty(Names(Data.Releases[release].Instructions).Except(known));
        // The call chains work without a detour.
        string chains = Data.Releases[release].Instructions.Split("SHORTEST CALL CHAINS")[1].Split("LOOK UP")[0];
        Assert.True(Names(chains).Length > 10);
        Assert.Empty(Names(chains).Except(Data.CompactNames));
    }

    [Fact]
    public async Task The_full_list_keeps_the_output_schema_and_the_short_lists_leave_it_out()
    {
        Assert.All((await Served("21", "full")).Tools, tool => Assert.Equal(EnvelopeSchema.Value.GetRawText(), tool.OutputSchema!.Value.GetRawText()));
        Assert.All((await Served("21", "lite")).Tools, tool => Assert.Null(tool.OutputSchema));
    }

    // NextStep reads the same two session values for its "via" field.
    [Theory, InlineData("compact", false), InlineData("lite", true)]
    public async Task FindTools_marks_the_tools_this_session_does_not_list(string profile, bool listed)
    {
        using var fixture = new OperatorSessionTestsPlc.Fixture("21", profile);
        using var session = await SharedReleaseHost.CreateHostSessionForTest(fixture.Options, false, source => source, CancellationToken.None);
        var find = session.Tools.Single(tool => tool.ProtocolTool.Name == "FindTools");
        async Task<string> Line(string name) => (string)(await ToolHintOnceTests.Invoke(find, new { query = name, limit = 1 }))["data"]!["items"]![0]!;
        Assert.EndsWith(listed ? "[already listed - call it directly]" : "[call via CallTool]", await Line("OpenProject"));
        Assert.EndsWith("[already listed - call it directly]", await Line("ImportPlcBlock"));
        Assert.EndsWith("[call via CallTool]", await Line("GeneratePlcSourceFromBlocks"));
    }

    // A client meets tools outside its list here first, so the complete description with its side notes is useful.
    [Fact]
    public async Task FindTools_returns_the_complete_description()
    {
        using var fixture = new DiscoveryFixture("21");
        string line = (string)(await fixture.Call("FindTools", new { query = "ImportPlcBlock", limit = 1 }))["data"]!["items"]![1]!;
        string usage = (string)(await fixture.Call("GetToolUsage", new { toolName = "ImportPlcBlock" }))["data"]!["description"]!;
        Assert.Equal(usage, line.Trim());
        Assert.Contains("Root behavior is unchanged when absent.", line, StringComparison.Ordinal);
    }

    // Limits a caller runs into must be in the list itself, not only in GetToolUsage.
    [Theory, InlineData("CompileHmiDiagnostics", "including its hardware"), InlineData("RestartOpennessWorker", "Detaches the attached"),
        InlineData("ExportPlcTypes", "whole selection, not only this page"), InlineData("WritePlcSclSourceFile", "such as Chinese comments"),
        InlineData("ApplyGenerationPlan", "4 hours or 10000 steps"), InlineData("GetCallResult", "Only the latest 16 ordinary results"),
        InlineData("ConnectPortal", "takeOver never takes"), InlineData("BuildPlcLadFcBlock", "MC_ prefix are reserved"),
        InlineData("ListPlcTags", "Safety units are excluded"), InlineData("ListPlcUserConstants", "Safety units are excluded"),
        InlineData("ListPlcSystemConstants", "Safety units are excluded")]
    public void Limits_stay_in_the_list(string tool, string words)
    {
        using var fixture = new DiscoveryFixture("21");
        Assert.Contains(words, fixture.Tools.Single(entry => entry.ProtocolTool.Name == tool).ProtocolTool.Description, StringComparison.Ordinal);
    }
}
