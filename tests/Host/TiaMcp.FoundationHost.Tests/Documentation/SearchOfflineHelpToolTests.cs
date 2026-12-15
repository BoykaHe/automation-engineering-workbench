using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.Documentation;
using TiaMcp.Versioning;
using TiaMcp.Core.Protocol.Locations;
using Xunit;
using HelpTools = TiaMcp.ToolPipeline.ModelContextProtocol.OfflineHelpTools;
using Server = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using TiaMcp.McpSdk;

// SearchOfflineHelp (FEAT-PROD-d2) through the served tool roster. The installation is a temporary folder named by TiaPortalLocation
// holding synthetic help zips in the verified V20/V21 layout (<install>\Help\<culture>\*.zip); the data root is temporary and gets
// the authored manual from Fixtures/Manuals. The collection runs alone because TiaPortalLocation is process-wide.
[Collection(BundleSelectionCollection.Name)]
public sealed class SearchOfflineHelpToolTests : IDisposable
{
    private const string Name = "SearchOfflineHelp";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "offline-help-tool", Guid.NewGuid().ToString("N"));
    private readonly DataLocations? previousData = DataLocations.OverrideForTests.Value;
    private readonly string? previousLocation = Environment.GetEnvironmentVariable("TiaPortalLocation");
    private string Install => Path.Combine(root, "Portal V21");
    private string Data => Path.Combine(root, "data");
    private readonly List<string> links = new();

    public SearchOfflineHelpToolTests()
    {
        Directory.CreateDirectory(Data);
        DataLocations.OverrideForTests.Value = DataLocations.Resolve(root, Data, Data, Data);
    }

    public void Dispose()
    {
        DataLocations.OverrideForTests.Value = previousData!;
        Environment.SetEnvironmentVariable("TiaPortalLocation", previousLocation);
        foreach (string link in links) if (Directory.Exists(link)) Directory.Delete(link);
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private async Task<JsonNode> Call(object args, string release = "21")
    {
        using var host = new DiscoveryFixture(release);
        using var session = host.EnterSession();
        return await host.Call(Name, args);
    }

    private void UseInstall(bool english = true, bool chinese = false)
    {
        Directory.CreateDirectory(Install);
        Environment.SetEnvironmentVariable("TiaPortalLocation", Install);
        if (english)
            WriteZip("en-US", "SynthCtrlenUS.zip", new() {
                ["Toc\\Default.xml"] = Toc(("synthetic-node-pkg-01", "Synthetic controllers", "outside"),
                    ("synthetic-node-page-02", "Invented Modbus client", "synthetic-node-pkg-01")),
                ["900000000001/900000000002.htm"] = Page("synthetic-node-page-02", "Invented Modbus client",
                    "The invented MB_CLIENT example lists the made-up parameter REQ and reports STATUS 16#80C4 on an invented timeout.") });
        if (chinese)
            WriteZip("zh-CN", "SynthCtrlzhCN.zip", new() {
                ["Toc\\Default.xml"] = Toc(("synthetic-node-page-02", "虚构的通信客户端", "outside")),
                ["900000000001/900000000002.htm"] = Page("synthetic-node-page-02", "虚构的通信客户端", "这是一个虚构的通信超时示例页面。") });
    }

    private void UseManual()
    {
        Directory.CreateDirectory(Path.Combine(Data, "manuals"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Manuals", "line-notes.md"), Path.Combine(Data, "manuals", "line-notes.md"));
    }

    private static string[] Sources(JsonNode reply) => reply["data"]!["hits"]!.AsArray().Select(h => (string)h!["source"]!).ToArray();

    [Theory]
    [InlineData("MB_CLIENT")]
    [InlineData("16#80C4")]
    [InlineData("W#16#80C4")]
    public async Task Instruction_names_and_status_codes_find_help_and_manual_together(string query)
    {
        UseInstall();
        UseManual();
        var reply = await Call(new { query });
        Assert.True((bool?)reply["ok"], reply.ToJsonString());
        var data = reply["data"]!;
        Assert.True((bool)data["helpAvailable"]!);
        Assert.True((bool)data["indexComplete"]!);
        Assert.True((bool)data["manualsAvailable"]!);
        Assert.Equal("en-US", (string?)data["culture"]);
        Assert.Null(data["notRun"]);
        Assert.Equal(new[] { "manuals", "tiaHelp" }, Sources(reply).Order(StringComparer.Ordinal));
        var help = data["hits"]!.AsArray().Single(h => (string?)h!["source"] == "tiaHelp")!;
        Assert.Equal("Invented Modbus client", (string?)help["title"]);
        Assert.Equal(new[] { "Synthetic controllers" }, help["chapterPath"]!.AsArray().Select(p => (string)p!));
        Assert.Equal("SynthCtrlenUS.zip", (string?)help["file"]);
        Assert.Equal("900000000002", (string?)help["pageId"]);
        Assert.True((double)help["score"]! > 0);
        var manual = data["hits"]!.AsArray().Single(h => (string?)h!["source"] == "manuals")!;
        Assert.Equal("Modbus client", (string?)manual["title"]);
        Assert.Equal("complete", (string?)reply["meta"]!["completeness"]);
        Assert.True(Directory.Exists(Path.Combine(Data, "cache", "help", "21", "en-US")));
    }

    [Fact]
    public async Task Chinese_query_selects_the_installed_chinese_help_by_default()
    {
        UseInstall(chinese: true);
        UseManual();
        var reply = await Call(new { query = "通信超时" });
        Assert.True((bool?)reply["ok"], reply.ToJsonString());
        Assert.Equal("zh-CN", (string?)reply["data"]!["culture"]);
        Assert.Equal(new[] { "manuals", "tiaHelp" }, Sources(reply).Order(StringComparer.Ordinal));
        Assert.Contains("通信超时", (string?)reply["data"]!["hits"]!.AsArray().Single(h => (string?)h!["source"] == "tiaHelp")!["excerpt"]);
    }

    [Fact]
    public async Task Source_filters_search_one_side_and_report_the_other_as_not_run()
    {
        UseInstall();
        UseManual();
        var help = await Call(new { query = "MB_CLIENT", source = "tiaHelp" });
        Assert.True((bool?)help["ok"], help.ToJsonString());
        Assert.Equal(new[] { "tiaHelp" }, Sources(help));
        Assert.Equal(new[] { "manuals" }, help["data"]!["notRun"]!.AsArray().Select(s => (string)s!));
        Assert.Null(help["data"]!["manualsAvailable"]);

        Environment.SetEnvironmentVariable("TiaPortalLocation", Path.Combine(root, "absent"));
        var manuals = await Call(new { query = "MB_CLIENT", source = "manuals", limit = 1 });
        Assert.True((bool?)manuals["ok"], manuals.ToJsonString());
        Assert.Equal(new[] { "manuals" }, Sources(manuals));
        Assert.Equal(new[] { "tiaHelp" }, manuals["data"]!["notRun"]!.AsArray().Select(s => (string)s!));
        Assert.Null(manuals["data"]!["helpAvailable"]);
    }

    [Fact]
    public async Task Without_installed_help_all_returns_manuals_only_and_tia_help_is_unavailable()
    {
        Environment.SetEnvironmentVariable("TiaPortalLocation", Path.Combine(root, "absent"));
        UseManual();
        var all = await Call(new { query = "MB_CLIENT" }, "17");
        Assert.True((bool?)all["ok"], all.ToJsonString());
        Assert.False((bool)all["data"]!["helpAvailable"]!);
        Assert.False(string.IsNullOrEmpty((string?)all["data"]!["helpReason"]));
        Assert.Null(all["data"]!["indexComplete"]);
        Assert.Equal(new[] { "manuals" }, Sources(all));

        var help = await Call(new { query = "MB_CLIENT", source = "tiaHelp" }, "17");
        Assert.False((bool?)help["ok"]);
        Assert.Equal("RESOURCE_UNAVAILABLE", (string?)help["error"]!["code"]);
        Assert.Equal("tia-help", (string?)help["error"]!["details"]!["resource"]);
        Assert.Equal("read-only", (string?)help["meta"]!["execution"]);
        Assert.False((bool)help["data"]!["helpAvailable"]!);
        Assert.Contains((string)help["data"]!["helpReason"]!, (string?)help["error"]!["message"]);
    }

    [Fact]
    public async Task Help_without_the_verified_layout_is_reported_with_its_reason()
    {
        Directory.CreateDirectory(Path.Combine(Install, "Help", "en-US"));
        Environment.SetEnvironmentVariable("TiaPortalLocation", Install);
        var help = await Call(new { query = "MB_CLIENT", source = "tiaHelp" });
        Assert.Equal("RESOURCE_UNAVAILABLE", (string?)help["error"]!["code"]);
        Assert.Equal("help layout not recognised", (string?)help["data"]!["helpReason"]);
    }

    [Fact]
    public async Task An_empty_or_missing_manuals_folder_is_silent()
    {
        UseInstall();
        var missing = await Call(new { query = "MB_CLIENT" });
        Assert.True((bool?)missing["ok"], missing.ToJsonString());
        Assert.False((bool)missing["data"]!["manualsAvailable"]!);
        Assert.Null(missing["data"]!["warnings"]);
        Directory.CreateDirectory(Path.Combine(Data, "manuals"));
        var empty = await Call(new { query = "MB_CLIENT", source = "manuals" });
        Assert.True((bool?)empty["ok"], empty.ToJsonString());
        Assert.False((bool)empty["data"]!["manualsAvailable"]!);
        Assert.Empty(empty["data"]!["hits"]!.AsArray());
        Assert.Null(empty["data"]!["warnings"]);
    }

    [Theory]
    [InlineData("{\"query\":\"\"}", "query")]
    [InlineData("{\"query\":\"MB_CLIENT\",\"limit\":0}", "limit")]
    [InlineData("{\"query\":\"MB_CLIENT\",\"limit\":51}", "limit")]
    [InlineData("{\"query\":\"MB_CLIENT\",\"source\":\"web\"}", "source")]
    [InlineData("{\"query\":\"MB_CLIENT\",\"culture\":\"english\"}", "culture")]
    [InlineData("{\"query\":\"MB_CLIENT\",\"source\":\"manuals\",\"culture\":\"en_US\"}", "culture")]
    public async Task Invalid_arguments_are_refused_before_any_read(string args, string parameter)
    {
        UseInstall();
        var served = await Call(JsonNode.Parse(args)!.AsObject());
        Assert.Equal("INVALID_ARGUMENT", (string?)served["error"]?["code"]);
        Assert.Contains(parameter, (string?)served["error"]!["details"]!["parameter"]);
        Assert.Equal("not-started", (string?)served["meta"]!["execution"]);
        // The tool itself (behind any schema check of the served wrapper) neither probes the installation nor opens the data directory.
        int probes = 0;
        DataLocations.OverrideForTests.Value = DataLocations.Resolve(root, Path.Combine(root, "unused-data"), root, root);
        var reply = await ToolHintOnceTests.Invoke(new OfflineHelpTool(Name, "21", () => { probes++; return Install; }), JsonNode.Parse(args)!);
        Assert.Equal("INVALID_ARGUMENT", (string?)reply["error"]?["code"]);
        Assert.Equal("not-started", (string?)reply["meta"]!["execution"]);
        Assert.Equal(0, probes);
        Assert.False(Directory.Exists(Path.Combine(root, "unused-data")));
        Assert.False(Directory.Exists(Path.Combine(Data, "cache")));
    }

    [Fact]
    public async Task A_refused_data_directory_is_unavailable_not_an_invalid_argument()
    {
        string target = Directory.CreateDirectory(Path.Combine(root, "real-data")).FullName;
        string link = Path.Combine(root, "linked-data");
        CreateDirectoryLink(link, target);
        DataLocations.OverrideForTests.Value = DataLocations.Resolve(root, link, link, link);
        var reply = await Call(new { query = "MB_CLIENT", source = "manuals" });
        Assert.Equal("RESOURCE_UNAVAILABLE", (string?)reply["error"]?["code"]);
        Assert.Equal("data-directory", (string?)reply["error"]!["details"]!["resource"]);
        Assert.Equal("not-started", (string?)reply["meta"]!["execution"]);
        Assert.False(Directory.Exists(Path.Combine(target, "cache")));
    }

    [Fact]
    public async Task A_cancelled_request_reaches_the_search_and_returns_cancelled()
    {
        UseInstall();
        using var cancelled = new CancellationTokenSource();
        // Cancel during the call, after the framework has started it: the probe runs inside the tool method before the search.
        var tool = new OfflineHelpTool(Name, "21", () => { cancelled.Cancel(); return Install; });
        var request =
            new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                Name = Name, Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{\"query\":\"MB_CLIENT\"}") });
        var reply = (await tool.InvokeAsync(request, cancelled.Token)).Structured()!;
        Assert.Equal("CANCELLED", (string?)reply["error"]?["code"]);
        Assert.Equal("read-only", (string?)reply["meta"]!["execution"]);
        string cache = Path.Combine(Data, "cache");
        Assert.Empty(Directory.Exists(cache) ? Directory.GetFiles(cache, "*.seg", SearchOption.AllDirectories) : Array.Empty<string>());
    }

    [Theory]
    [InlineData("MB_CLIENT", "zh-CN", "en-US zh-CN", "zh-CN")]
    [InlineData("通信", "en-US", "en-US zh-CN", "zh-CN")]
    [InlineData("通信", "en-US", "en-US", "en-US")]
    [InlineData("MB_CLIENT", "de-AT", "de-DE en-US", "de-DE")]
    [InlineData("MB_CLIENT", "fr-FR", "de-DE en-US", "en-US")]
    [InlineData("MB_CLIENT", "", "", "en-US")]
    public void Default_culture_follows_the_query_then_the_ui_culture_then_english(string query, string ui, string installed, string expected)
        => Assert.Equal(expected, HelpTools.Resolve(query, installed.Split(' ', StringSplitOptions.RemoveEmptyEntries), ui));

    [Fact]
    public async Task Ui_culture_selects_the_installed_help_culture()
    {
        UseInstall(english: true, chinese: true);
        var tool = new OfflineHelpTool(Name, "21", () => Install, () => "zh-CN");
        var reply = await ToolHintOnceTests.Invoke(tool, new { query = "MB_CLIENT", source = "tiaHelp" });
        Assert.Equal("zh-CN", (string?)reply["data"]!["culture"]);
    }

    [Fact]
    public async Task A_reached_limit_never_asks_to_call_again_and_a_used_up_time_budget_does()
    {
        UseInstall();
        WriteZip("en-US", "SynthMoreenUS.zip", new() {
            ["900000000003/900000000004.htm"] = Page("none", "Invented lamps", "An invented page about LAMP_Test.") });
        async Task<JsonNode> Search(OfflineDocumentationLimits limits) => await ToolHintOnceTests.Invoke(
            new OfflineHelpTool(Name, "21", () => Install, limits: limits), new { query = "MB_CLIENT", source = "tiaHelp" });
        static (JsonNode Index, string Message) Incomplete(JsonNode reply)
        {
            Assert.True((bool?)reply["ok"], reply.ToJsonString());
            Assert.Equal("partial", (string?)reply["meta"]!["completeness"]);
            Assert.False((bool)reply["data"]!["indexComplete"]!);
            var warning = Assert.Single(reply["meta"]!["warnings"]!.AsArray())!;
            Assert.Equal("INCOMPLETE_DATA", (string?)warning["code"]);
            return (reply["data"]!["helpIndex"]!, (string)warning["message"]!);
        }

        double clock = 0;
        var (index, message) = Incomplete(await Search(new OfflineDocumentationLimits {
            BuildBudget = TimeSpan.FromSeconds(1), StartClock = () => () => TimeSpan.FromSeconds(clock), AfterPage = () => clock += 2 }));
        Assert.Equal("time-budget", (string?)index["reason"]);
        Assert.True((bool)index["retryable"]!);
        Assert.Contains("call again", message);

        long size = (long)(await Search(new OfflineDocumentationLimits()))["data"]!["helpIndex"]!["indexBytes"]!;
        Directory.Delete(Path.Combine(Data, "cache"), true);
        foreach (var (limits, reason, raise) in new[] {
            (new OfflineDocumentationLimits { MaximumIndexBytes = size - 1 }, "index-size-limit", true),
            (new OfflineDocumentationLimits { MaximumPages = 1 }, "index-page-limit", false) })
        {
            var reply = await Search(limits);
            (index, message) = Incomplete(reply);
            Assert.Equal(reason, (string?)index["reason"]);
            Assert.False((bool)index["retryable"]!);
            Assert.Equal(limits.MaximumIndexBytes, (long?)index["indexBytesLimit"]);
            Assert.Equal(limits.MaximumPages, (int?)index["pagesLimit"]);
            Assert.DoesNotContain("again", message);
            Assert.DoesNotContain("again", reply["data"]!["warnings"]!.ToJsonString());
            Assert.Contains("limit of " + (raise ? limits.MaximumIndexBytes + " bytes" : limits.MaximumPages + " pages"), message);
            Assert.Contains("cap", reply["data"]!["warnings"]!.ToJsonString());
            Assert.Contains("1 of 2 help files are indexed and searchable", message);
            Assert.Contains("does not mean that the help is not installed", message);
            Assert.Equal(raise, message.Contains("TIA_MCP_HELP_INDEX_MB"));
            Assert.Single(reply["data"]!["hits"]!.AsArray());
        }
    }

    [Theory]
    [InlineData(null, 1024, false)]
    [InlineData(" ", 1024, false)]
    [InlineData("64", 64, false)]
    [InlineData(" 1024 ", 1024, false)]
    [InlineData(" 256 ", 256, false)]
    [InlineData("2048", 2048, false)]
    [InlineData("63", 1024, true)]
    [InlineData("2049", 1024, true)]
    [InlineData("-1", 1024, true)]
    [InlineData("99999999999", 1024, true)]
    [InlineData("512MB", 1024, true)]
    public async Task The_index_size_comes_from_the_environment_and_a_bad_value_is_reported(string? value, int megabytes, bool warned)
    {
        UseInstall();
        string? previous = Environment.GetEnvironmentVariable("TIA_MCP_HELP_INDEX_MB");
        try
        {
            Environment.SetEnvironmentVariable("TIA_MCP_HELP_INDEX_MB", value);
            var reply = await Call(new { query = "MB_CLIENT" });
            Assert.True((bool?)reply["ok"], reply.ToJsonString());
            Assert.Equal(megabytes * 1024L * 1024, (long?)reply["data"]!["helpIndex"]!["indexBytesLimit"]);
            string warnings = reply["data"]!["warnings"]?.ToJsonString() ?? "";
            Assert.Equal(warned, warnings.Contains("TIA_MCP_HELP_INDEX_MB"));
        }
        finally { Environment.SetEnvironmentVariable("TIA_MCP_HELP_INDEX_MB", previous); }
    }

    [Fact]
    public void Tool_is_registered_on_all_eight_releases_and_in_lite()
    {
        foreach (string release in new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" })
        {
            using var host = new DiscoveryFixture(release);
            using var session = host.EnterSession();
            var tool = host.Tools.Single(t => t.ProtocolTool.Name == Name).ProtocolTool;
            Assert.StartsWith("[L1][Guide][READ] ", tool.Description);
            Assert.Equal(new[] { "query" }, tool.InputSchema.GetProperty("required").EnumerateArray().Select(v => v.GetString()));
            Assert.Equal(new[] { "query", "source", "culture", "limit" }, tool.InputSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
            Assert.Contains(Server.CatalogView.Lite, entry => entry.Name == Name);
        }
        string repository = TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(repository, "manifest", "version-tools.json")))!;
        foreach (var (_, release) in catalog["releases"]!.AsObject())
            Assert.Contains(Name, release!["tools"]!.AsArray().Select(t => (string)t!));
    }

    [Fact]
    public void Readiness_keeps_requiring_the_openness_api_while_help_accepts_the_plain_installation()
    {
        string withApi = Path.Combine(root, "Portal V19");
        string api = Path.Combine(withApi, "PublicAPI", "V19");
        Directory.CreateDirectory(api);
        Directory.CreateDirectory(Path.Combine(withApi, "Help"));
        File.WriteAllText(Path.Combine(api, "Siemens.Engineering.dll"), "V19 API fixture");
        Environment.SetEnvironmentVariable("TiaPortalLocation", withApi);
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(withApi, "environment"), FoundationPassiveDiagnostics.FindTiaInstallation("19"));
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(withApi, "environment"), TiaInstallRoot.Find("19"));
        var readiness = FoundationPassiveDiagnostics.Readiness("19", null, null, FoundationPassiveDiagnostics.FindTiaInstallation, () => true);
        Assert.Equal(withApi, (string?)readiness["environment"]!["tiaInstallPath"]);
        Assert.Equal("environment", (string?)readiness["environment"]!["installSource"]);

        Directory.CreateDirectory(Path.Combine(Install, "Help"));
        Environment.SetEnvironmentVariable("TiaPortalLocation", Install);
        Assert.NotEqual("environment", FoundationPassiveDiagnostics.FindTiaInstallation("21").Source);
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(Install, "environment"), TiaInstallRoot.Find("21"));
    }

    [Fact]
    public void Help_lookup_goes_on_past_another_release_a_folder_without_help_and_links()
    {
        var release = TiaVersionCatalog.Get("21");
        string other = Directory.CreateDirectory(Path.Combine(root, "other", "Portal V20", "Help")).Parent!.FullName;
        string withoutHelp = Directory.CreateDirectory(Path.Combine(root, "bare", "Portal V21")).FullName;
        string real = Directory.CreateDirectory(Path.Combine(root, "real", "Portal V21", "Help")).Parent!.FullName;
        string linkedRoot = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "link")).FullName, "Portal V21");
        CreateDirectoryLink(linkedRoot, real);
        string linkedHelp = Directory.CreateDirectory(Path.Combine(root, "linked-help", "Portal V21")).FullName;
        CreateDirectoryLink(Path.Combine(linkedHelp, "Help"), Path.Combine(real, "Help"));
        foreach (string candidate in new[] { other, withoutHelp, linkedRoot, linkedHelp })
        {
            Environment.SetEnvironmentVariable("TiaPortalLocation", candidate);
            var probed = new List<string>();
            // The real registry and Program Files are not under test control: record that they are still asked after the refusal.
            var found = TiaInstallRoot.Find(release, (path, source) => {
                probed.Add(source);
                return TiaInstallRoot.HelpRoot(release, path, source) ?? (source == "default-folder" ? "fallback" : null);
            });
            Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation("fallback", "default-folder"), found);
            Assert.Equal(new[] { "environment", "registry", "default-folder" }, probed.Distinct());
            Assert.NotEqual("environment", TiaInstallRoot.Find("21").Source);
        }
        Environment.SetEnvironmentVariable("TiaPortalLocation", real + "\\");
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(real, "environment"), TiaInstallRoot.Find("21"));
        Assert.Null(TiaInstallRoot.HelpRoot(release, @"\\server\share\Portal V21", "registry"));
        Assert.Null(TiaInstallRoot.HelpRoot(release, "", "registry"));
        // Registry and default-folder candidates are release-specific already; their folder name is not checked.
        string custom = Directory.CreateDirectory(Path.Combine(root, "custom", "TIA21", "Help")).Parent!.FullName;
        Assert.Equal(custom, TiaInstallRoot.HelpRoot(release, custom, "registry"));
        Assert.Null(TiaInstallRoot.HelpRoot(release, custom, "environment"));
    }

    // Readiness output of FindTiaInstallation for a fixed fake install, as master produced it before the lookup was shared. The absent
    // case assumes no TIA Portal V19 in the registry or Program Files of the test machine. Machine-specific values are normalized.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Readiness_output_for_a_fixed_install_is_unchanged(bool publicApi)
    {
        string install = Directory.CreateDirectory(Path.Combine(root, "pin", "Portal V19")).FullName;
        if (publicApi)
        {
            string api = Directory.CreateDirectory(Path.Combine(install, "PublicAPI", "V19")).FullName;
            File.WriteAllText(Path.Combine(api, "Siemens.Engineering.dll"), "V19 API fixture");
        }
        Environment.SetEnvironmentVariable("TiaPortalLocation", install);
        var readiness = FoundationPassiveDiagnostics.Readiness("19", null, null, FoundationPassiveDiagnostics.FindTiaInstallation, () => true);
        var environment = readiness["environment"]!.AsObject();
        environment["serverVersion"] = "<serverVersion>";
        environment["transport"] = "<transport>";
        if ((string?)environment["tiaInstallPath"] == install) environment["tiaInstallPath"] = "<install>";
        Assert.Equal(publicApi ? ReadyPin : MissingPin, readiness.ToJsonString());
    }

    private const string ReadyPin = """
        {"ready":true,"environment":{"tiaVersionInUse":19,"tiaVersionDetected":19,"opennessGroupOk":true,"tiaInstallPath":"\u003Cinstall\u003E","installSource":"environment","serverVersion":"\u003CserverVersion\u003E","transport":"\u003Ctransport\u003E","ready":true,"cause":null,"recommendedFix":null,"recommendedFixZh":null},"recommendedNextTool":"ConnectPortal","recommendedReason":"TIA Portal and Openness group are ready. Call ConnectPortal to connect to a TIA Portal process.","cause":null,"recommendedFix":null,"recommendedFixZh":null}
        """;
    private const string MissingPin = """
        {"ready":false,"environment":{"tiaVersionInUse":19,"tiaVersionDetected":null,"opennessGroupOk":true,"tiaInstallPath":null,"installSource":null,"serverVersion":"\u003CserverVersion\u003E","transport":"\u003Ctransport\u003E","ready":false,"cause":"TIA Portal V19 or its Openness API files were not found.","recommendedFix":"Install TIA Portal V19 with the Openness option, or set TiaPortalLocation to its installation folder; run \u0060tia doctor\u0060 for details.","recommendedFixZh":"\u8BF7\u5B89\u88C5 TIA Portal V19 \u5E76\u9009\u62E9 Openness \u9009\u9879\uFF0C\u6216\u5C06 TiaPortalLocation \u8BBE\u7F6E\u4E3A\u5B89\u88C5\u76EE\u5F55\uFF1B\u8FD0\u884C \u0060tia doctor\u0060 \u67E5\u770B\u8BE6\u60C5\u3002"},"recommendedNextTool":"(install TIA Portal)","recommendedReason":"TIA Portal V19 or its Openness API files were not found. Install TIA Portal V19 with the Openness option, or set TiaPortalLocation to its installation folder; run \u0060tia doctor\u0060 for details.","cause":"TIA Portal V19 or its Openness API files were not found.","recommendedFix":"Install TIA Portal V19 with the Openness option, or set TiaPortalLocation to its installation folder; run \u0060tia doctor\u0060 for details.","recommendedFixZh":"\u8BF7\u5B89\u88C5 TIA Portal V19 \u5E76\u9009\u62E9 Openness \u9009\u9879\uFF0C\u6216\u5C06 TiaPortalLocation \u8BBE\u7F6E\u4E3A\u5B89\u88C5\u76EE\u5F55\uFF1B\u8FD0\u884C \u0060tia doctor\u0060 \u67E5\u770B\u8BE6\u60C5\u3002"}
        """;

    private void CreateDirectoryLink(string link, string target)
    {
        links.Add(link);
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "/d", "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private void WriteZip(string culture, string name, Dictionary<string, byte[]> entries)
    {
        string directory = Directory.CreateDirectory(Path.Combine(Install, "Help", culture)).FullName;
        using var archive = ZipFile.Open(Path.Combine(directory, name), ZipArchiveMode.Create);
        foreach (var entry in entries)
        {
            using var stream = archive.CreateEntry(entry.Key, CompressionLevel.Optimal).Open();
            stream.Write(entry.Value, 0, entry.Value.Length);
        }
    }

    private static byte[] Toc(params (string Id, string Title, string Parent)[] nodes)
    {
        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Toc xmlns=\"urn:synthetic:toc\">");
        int order = 0;
        foreach (var node in nodes)
            xml.Append("<Node id=\"").Append(node.Id).Append("\" title=\"").Append(node.Title).Append("\" lang=\"en\" parentid=\"").Append(node.Parent)
                .Append("\" tocorder=\"").Append(++order).Append("\" isdefault=\"false\" flags=\"0\" />");
        return new UTF8Encoding(false).GetBytes(xml.Append("</Toc>").ToString());
    }

    // XHTML topic page with a UTF-8 BOM and a head naming the Toc node, as in the installed help zips.
    private static byte[] Page(string tocId, string title, string body) => new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<html xmlns=\"http://www.w3.org/1999/xhtml\"><head>"
        + "<meta name=\"synthetic-b\" content=\"" + tocId + "\" /><title>" + title + "</title></head><body><h1>" + title + "</h1><p>" + body
        + "</p></body></html>")).ToArray();
}
