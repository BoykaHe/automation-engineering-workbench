using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.ToolPipeline.ModelContextProtocol;

// FindTools intent search: Chinese vocabulary and partial credit for queries of three or more typed words (AI-DX-1).
// The served per-release path is covered in TiaMcp.FoundationHost.Tests (IntentSearchServedTests).
public sealed partial class PipelineTests
{
    private static string RepositoryRootPath() => TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);

    private static JsonArray ProductTools()
        => JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryRootPath(), "manifest", "tools-list.json")))!["tools"]!.AsArray();

    // The fixture catalog is the frozen engine declaration set with empty descriptions. Replace it by the shipped roster
    // (manifest/tools-list.json: name, layer, domain, operation and the description a client reads), limited to the tools the
    // release registers (its contract baseline), so the search sees what a client sees.
    private static void UseProductCatalog(Fixture fixture, string release = "21")
    {
        var all = (IDictionary<string, ToolDescriptor>)fixture.Catalog.All;
        all.Clear();
        var roster = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryRootPath(), "manifest", "contracts", "v4", "baseline", release + ".json")))!
            ["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToHashSet(StringComparer.Ordinal);
        foreach (var tool in ProductTools())
        {
            string name = (string)tool!["name"]!;
            if (!roster.Contains(name)) continue;
            string description = (string)tool["description"]!;
            var schema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { } });
            var classification = new ToolDescriptorClassification((string)tool["layer"]!, (string)tool["domain"]!, (string)tool["operation"]!, false, false);
            all[name] = new ToolDescriptor(name, description,
                new ModelContextProtocol.Protocol.Tool { Name = name, Description = description, InputSchema = schema },
                classification, name + "()", Array.Empty<ToolParameterDescriptor>(), new ToolDryRunDescriptor(false, true), null, "host");
        }
    }

    private static string[] TopTools(string query, int limit = 5)
        => McpServer.FindTools(query, limit: limit).Items!.Where((_, i) => i % 3 == 0)
            .Select(line => line.Substring(0, line.IndexOf('('))).ToArray();

    [Theory]
    // Chinese intents
    [InlineData("21", "状态机 图", "AnalyzePlcReferences")]
    [InlineData("21", "梯形图 双线圈", "AuditEngineeringExports")]
    [InlineData("21", "组件库 检索", "ListStandardPackages")]
    [InlineData("21", "对标 库块", "ComparePlcBlockWithLibrary")]
    [InlineData("21", "plant model library", "BuildPlcPlantModel")]
    [InlineData("21", "触摸屏 脚本 检查", "ManageClassicHmiScript")]
    [InlineData("21", "关系图集", "RenderPlcProgramAtlas")]
    [InlineData("21", "点表", "AnalyzePlcIoList")]
    [InlineData("21", "下载 检查", "CheckDownloadReadiness")]
    [InlineData("21", "流程图", "RenderPlcBlockDocument")]
    [InlineData("21", "状态图", "AnalyzePlcReferences")]
    [InlineData("21", "槽号", "GetDevicePlugLocations")]
    [InlineData("21", "录波 变量", "TraceTagCause")]
    [InlineData("21", "气缸模型", "RunPlcSimAdvancedTestScenario")]
    [InlineData("21", "编程指南 检查", "AuditEngineeringExports")]
    [InlineData("21", "断链", "AnalyzePlcReferences")]
    [InlineData("21", "软件单元 列出", "ListPlcSoftwareUnits")]
    [InlineData("21", "帮助", "GetOpennessGuidance")]
    [InlineData("21", "手册", "GetOpennessGuidance")]
    [InlineData("21", "批量导入", "ImportPlcBlocksFromDirectory")]
    [InlineData("21", "母版 创建", "CreateLibraryMasterCopy")]
    [InlineData("21", "全局库", "ManageGlobalLibrary")]
    [InlineData("21", "轴", "ManageMotionAxis")]
    [InlineData("21", "审批 状态", "GetApprovalStatus")]
    [InlineData("21", "背景数据块 创建", "CreatePlcInstanceDb")]
    [InlineData("21", "编译 软件", "CompilePlcSoftware")]
    [InlineData("21", "下载 检查 就绪", "CheckDownloadReadiness")]
    [InlineData("21", "写保护", "ManagePlcBlockWriteProtection")]
    // Mixed Chinese and English
    [InlineData("21", "hmi 脚本 列出", "ListClassicHmiScripts")]
    [InlineData("21", "compare 库块", "ComparePlcBlockWithLibrary")]
    // English intents; the last word of the longer queries is a modifier no tool carries
    [InlineData("21", "compare plc block library", "ComparePlcBlockWithLibrary")]
    [InlineData("21", "export watch table quickly", "ExportPlcWatchTable")]
    [InlineData("21", "show ladder workbench please", "ShowWorkbenchLadder")]
    // The release's own roster
    [InlineData("20", "组件库 检索", "ListStandardPackages")]
    [InlineData("20", "对标 库块", "ComparePlcBlockWithLibrary")]
    public void Intent_queries_find_the_expected_tool_in_the_first_five(string release, string query, string expected)
    {
        using var fixture = new Fixture(release, all: true);
        UseProductCatalog(fixture, release);
        Assert.True(fixture.Catalog.All.ContainsKey(expected), expected + " is not in the V" + release + " roster");
        Assert.Contains(expected, TopTools(query));
    }

    [Theory]
    [InlineData("20")]
    [InlineData("21")]
    public void Chinese_help_and_component_library_queries_reach_both_offline_tools_and_existing_matches(string release)
    {
        using var fixture = new Fixture(release, all: true);
        UseProductCatalog(fixture, release);
        foreach (string query in new[] { "帮助", "手册" })
        {
            var matches = TopTools(query);
            Assert.Contains("SearchOfflineHelp", matches);
            Assert.Contains("GetOpennessGuidance", matches);
        }
        Assert.Contains("ListStandardPackages", TopTools("组件库检索"));
        Assert.Contains("SearchOfflineHelp", TopTools("搜索离线帮助"));
        Assert.Contains("SearchOfflineHelp", TopTools("查找离线的手册"));
        Assert.Contains("SearchOfflineHelp", TopTools("Search离线的帮助"));
        Assert.Contains("ExtractComponentLibrary", TopTools("组件库"));
        Assert.Contains("ExtractComponentLibrary", TopTools("提炼"));
        Assert.Contains("ExtractComponentLibrary", TopTools("外挂库"));
        Assert.Contains("ExtractComponentLibrary", TopTools("提炼组件库"));
        Assert.Contains("ExtractComponentLibrary", TopTools("提炼我的外挂库"));
        Assert.Contains("ExtractComponentLibrary", TopTools("extract组件库"));
    }

    [Fact]
    public void Chinese_segmentation_preserves_longest_matches_unknown_runs_and_flat_term_order()
    {
        const string query = "PLC批量导入，变量表的𠀀HMI；提炼组件库、外挂库，帮助 手册 plc";
        var groups = ToolSearchTerms.ExpandGroups(query);
        Assert.Equal(new[] { "plc", "batch import", "tag table", "的𠀀", "hmi", "extract", "component library package", "help manual" },
            groups.Select(group => string.Join(" ", group.Terms)));
        Assert.Equal(new[] { false, true, true, true, false, true, true, true }, groups.Select(group => group.Chinese));
        var terms = ToolSearchTerms.Expand(query, out bool containsCjk);
        Assert.True(containsCjk);
        Assert.Equal(new[] { "plc", "batch", "import", "tag", "table", "的𠀀", "hmi", "extract", "component", "library", "package", "help", "manual" },
            terms);
        Assert.Equal(terms, groups.SelectMany(group => group.Terms));
        Assert.Equal(new[] { "help", "manual" }, ToolSearchTerms.Expand("help manual帮助", out bool mixed));
        Assert.True(mixed);
        Assert.Equal(new[] { "block", "block" }, ToolSearchTerms.Expand("BLOCK block", out bool english));
        Assert.False(english);
    }

    [Fact]
    public void Unrecognized_chinese_words_count_against_the_same_missing_word_limit()
    {
        using var fixture = new Fixture(all: true);
        UseProductCatalog(fixture);
        Assert.Empty(TopTools("罕词帮助"));
        Assert.Empty(TopTools("罕词提炼蓝莓组件库"));
        Assert.Contains("ExtractComponentLibrary", TopTools("提炼蓝莓组件库"));
        Assert.Equal(TopTools("读取 变量 状态"), TopTools("读取变量状态"));
        Assert.Equal(TopTools("获取 报警 信息"), TopTools("获取报警信息"));
    }

    [Fact]
    public void Partial_credit_counts_typed_words_and_leaves_short_queries_strict()
    {
        using var fixture = new Fixture(all: true);
        UseProductCatalog(fixture);
        Assert.Contains("ComparePlcBlockWithLibrary", TopTools("compare library block nonexistent-capability"));
        // Two typed words keep all-terms-must-match; three typed words allow no more than one entirely missing word.
        Assert.Empty(McpServer.FindTools("compare nonexistent-capability").Items ?? Array.Empty<string>());
        Assert.Empty(McpServer.FindTools("compare nonexistent-one nonexistent-two").Items ?? Array.Empty<string>());
        Assert.Empty(McpServer.FindTools("uniqueincidentalneedle secondneedle thirdneedle").Items ?? Array.Empty<string>());
        // A tool that matches every word outranks one that misses one.
        Assert.Equal("ComparePlcBlockWithLibrary", TopTools("compare library block nonexistent-capability", 100)[0]);

        // One Chinese word is one typed word: every term of its expansion must match, as in an English query of one or two words.
        var haystack = ProductTools().ToDictionary(t => (string)t!["name"]!, t => ((string)t!["name"]! + " " + (string)t["description"]!).ToLowerInvariant());
        var stateMachine = TopTools("状态机", 1000);
        Assert.Contains("AnalyzePlcReferences", stateMachine);
        Assert.All(stateMachine, name => Assert.True(
            haystack[name].Contains("analyze") && haystack[name].Contains("state") && haystack[name].Contains("machine"), name));
        Assert.DoesNotContain("AnalyzePlcSclSource", stateMachine);
        Assert.DoesNotContain("AnalyzePlcCrossReferences", stateMachine);
    }

    [Fact]
    public void Generic_verbs_never_supply_the_name_hit_that_unlocks_partial_credit()
    {
        using var fixture = new Fixture(all: true);
        UseProductCatalog(fixture);
        // 读取 = get, 变量 = tag, 状态 = status: a tag tool leads, the status tools do not outrank it.
        var variableStatus = TopTools("读取 变量 状态", 12);
        int firstTag = Array.FindIndex(variableStatus, name => name.Contains("Tag", StringComparison.Ordinal));
        Assert.InRange(firstTag, 0, 4);
        foreach (string status in new[] { "GetApprovalStatus", "GetOpennessWorkerStatus" })
            Assert.True(Array.IndexOf(variableStatus, status) is var at && (at < 0 || at > firstTag), status + " ranks above the first tag tool");
        // 点表 must not reach tools whose names merely contain the letters "io".
        Assert.DoesNotContain("ListHmiConnections", TopTools("点表"));
        // 获取 报警 信息 = get alarm info: alarm tools first; GetSivarcRuleTree (matches only the verb) is not among them.
        var alarmInfo = TopTools("获取 报警 信息");
        Assert.Contains("Alarm", alarmInfo[0], StringComparison.Ordinal);
        Assert.DoesNotContain("GetSivarcRuleTree", alarmInfo);
    }

    // The scoring rule of master before AI-DX-1, kept here as the oracle for one- and two-word English queries.
    private static int MasterSearchScore(ToolDescriptor tool, string? query, string[] terms, out int tokenCount)
    {
        tokenCount = 0;
        if (terms.Length == 0) return 1;
        if (string.Equals(tool.Name, query?.Trim(), StringComparison.OrdinalIgnoreCase)) return int.MaxValue;
        var tokens = Regex.Split(tool.Name, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])");
        tokenCount = tokens.Length;
        string name = tool.Name.ToLowerInvariant();
        string aliases = ToolMetadata.SearchAliases(tool.Name).ToLowerInvariant();
        string description = McpServer.ToolDescription(tool).ToLowerInvariant();
        int score = 0;
        bool capabilityHit = false;
        foreach (string term in terms)
        {
            int weight;
            if (!name.Contains(term)) weight = aliases.Contains(term) ? 12 : description.Contains(term) ? 3 : 0;
            else if (tokens.Contains(term, StringComparer.OrdinalIgnoreCase)) weight = 30;
            else if (term.Length >= 3 && tokens.Any(token => token.StartsWith(term, StringComparison.OrdinalIgnoreCase))) weight = 25;
            else weight = 20;
            if (weight == 0) return 0;
            score += weight;
            if (weight >= 12) capabilityHit = true;
        }
        if (terms.Length == 1) return score >= 3 ? score : 0;
        return capabilityHit && score >= 6 ? score : 0;
    }

    [Theory]
    [InlineData("list")] [InlineData("get")] [InlineData("delete")] [InlineData("list blocks")] [InlineData("get alarm")]
    [InlineData("generate report")] [InlineData("connect")] [InlineData("compile")] [InlineData("download")]
    [InlineData("watch table")] [InlineData("tag table")] [InlineData("export block")] [InlineData("block block")] [InlineData("get list")]
    public void English_queries_of_one_or_two_words_rank_exactly_as_before(string query)
    {
        using var fixture = new Fixture(all: true);
        UseProductCatalog(fixture);
        var lite = (ISet<string>)typeof(McpServer)
            .GetProperty("BridgeLiteToolNames", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var terms = ToolSearchTerms.Expand(query, out _);
        var expected = fixture.Catalog.All.Values
            .Select(tool => (Score: MasterSearchScore(tool, query, terms, out int tokens), Lite: lite.Contains(tool.Name), Tokens: tokens, tool.Name))
            .Where(hit => hit.Score > 0)
            .OrderByDescending(hit => hit.Score).ThenByDescending(hit => hit.Lite).ThenBy(hit => hit.Tokens)
            .ThenBy(hit => hit.Name.Length).ThenBy(hit => hit.Name, StringComparer.Ordinal).Select(hit => hit.Name).ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, TopTools(query, 100000));
    }

    // Whole words of tool names and descriptions: lower-cased words plus their camel-case parts.
    private static HashSet<string> SearchableWords(IEnumerable<string> texts)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (string text in texts)
            foreach (string word in Regex.Split(text, "[^A-Za-z0-9]+").Where(w => w.Length > 0))
            {
                words.Add(word.ToLowerInvariant());
                foreach (string part in Regex.Split(word, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")) words.Add(part.ToLowerInvariant());
            }
        return words;
    }

    [Fact]
    public void Every_English_word_of_the_search_vocabulary_is_a_whole_word_of_a_current_tool_name_or_description()
    {
        var vocabulary = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(
            RepositoryRootPath(), "src", "Core", "Logic", "ModelContextProtocol", "ToolSearchTerms.json")))!;
        Assert.True(vocabulary.Count >= 140, "vocabulary entries: " + vocabulary.Count);
        string text = string.Join("\n", ProductTools().Select(tool => ((string)tool!["name"]! + " " + (string)tool["description"]!).ToLowerInvariant()));
        var words = SearchableWords(ProductTools().Select(tool => (string)tool!["name"]! + " " + (string)tool["description"]!));
        using var fixture = new Fixture(all: true);
        UseProductCatalog(fixture);
        var problems = new List<string>();
        foreach (var entry in vocabulary)
        {
            // A plural in the tool text counts as its singular.
            foreach (string word in entry.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (!words.Contains(word) && !words.Contains(word + "s") && !words.Contains(word + "es") && !(word.Contains('-') && text.Contains(word)))
                    problems.Add($"'{entry.Key}' maps to '{word}', which is no whole word of any V21 tool name or description");
            // Together the mapped words must still select at least one tool, otherwise the entry cannot lead anywhere.
            if (!McpServer.FindTools(entry.Key, limit: 1).Items!.Any())
                problems.Add($"'{entry.Key}' ({entry.Value}) finds no tool");
        }
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
