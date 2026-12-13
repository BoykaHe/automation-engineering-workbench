using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Generation.Tests;
using TiaMcp.Logic.Generation;
using TiaMcp.Core.Protocol.Settings;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

public sealed class ExtractComponentLibraryToolTests : IDisposable
{
    private const string Name = "ExtractComponentLibrary";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "extract-library", Guid.NewGuid().ToString("N"));
    private string Exports => Path.Combine(root, "exports");
    private PackageLoadLimits limits = new();
    private StandardPackageStore Store => new(Path.GetDirectoryName(ComponentLibraryFixture.Basic)!, Path.Combine(root, "user")) {
        ExtractLimits = limits };
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "LibraryUnit");

    public ExtractComponentLibraryToolTests()
    {
        Directory.CreateDirectory(Exports);
        foreach (string file in Directory.GetFiles(Fixtures).Where(f => !f.EndsWith(".md", StringComparison.Ordinal)))
            File.Copy(file, Path.Combine(Exports, Path.GetFileName(file)));
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static RequestContext<CallToolRequestParams> Request(string name, JsonObject arguments)
        => new(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new CallToolRequestParams {
            Name = name, Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments.ToJsonString()) });

    private async Task<JsonNode> Call(string name, JsonObject arguments, string release = "21")
        => (await new GenerationTool(name, release, () => Store).InvokeAsync(Request(name, arguments))).Structured()!;

    private FoundationV4Tool Approved(string release, Action<PendingApproval> observe)
        => new(new GenerationTool(Name, release, () => Store), release, () => new ApprovalSettings(true, 1),
            (pending, _, _) => { observe(pending); return Task.FromResult(new ApprovalOutcome(pending, false, null)); });

    private JsonObject Selection(string block, string id = "example.cylinder", string version = "1.0.0") => new() {
        ["sourceDirectory"] = Exports, ["blockNames"] = new JsonArray(block), ["packageId"] = id, ["version"] = version };

    [Fact]
    public async Task Without_block_names_the_reply_is_the_extractor_candidate_report()
    {
        var result = await Call(Name, new JsonObject { ["sourceDirectory"] = Exports });
        Assert.True((bool?)result["ok"], result.ToJsonString());
        Assert.Equal("read-only", (string?)result["meta"]!["execution"]);
        Assert.Equal(ReusableBlockExtractor.Analyze(Exports).ToJsonString(), result["data"]!.ToJsonString());
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Theory, MemberData(nameof(GenerationToolTests.Releases), MemberType = typeof(GenerationToolTests))]
    public async Task Pure_cylinder_previews_a_validated_component_library_with_its_closure(string release)
    {
        var result = await Call(Name, Selection("FB_Cylinder"), release);
        Assert.True((bool?)result["ok"], result.ToJsonString());
        var data = result["data"]!;
        Assert.False((bool)data["executed"]!);
        Assert.StartsWith("sha256:", (string?)data["planHash"]);
        var manifest = data["manifest"]!;
        Assert.Equal("componentLibrary", (string?)manifest["kind"]);
        Assert.Equal(new[] { release }, manifest["targets"]!["releases"]!.AsArray().Select(r => (string)r!));
        Assert.Empty(data["indexErrors"]!.AsArray());
        Assert.Empty(data["warnings"]!.AsArray());
        Assert.Empty(data["emptyCards"]!.AsArray());
        Assert.Equal(new[] { "FB_Cylinder", "UDT_CylinderCfg", "UDT_CylinderLimits" },
            data["cards"]!.AsArray().Select(c => (string)c!["name"]!).OrderBy(n => n, StringComparer.Ordinal));
        var sources = data["sources"]!.AsArray().Select(s => s!.AsObject()).ToArray();
        Assert.Equal(new[] { "FB_Cylinder.scl", "UDT_CylinderCfg.xml", "UDT_CylinderLimits.udt" }, sources.Select(s => (string)s["source"]!));
        Assert.Equal(new[] { "plc/FB_Cylinder.scl", "plc/UDT_CylinderCfg.xml", "plc/UDT_CylinderLimits.udt.scl" },
            sources.Select(s => (string)s["path"]!));
        foreach (var source in sources)
            Assert.Equal(CanonicalJson.HashBytes(File.ReadAllBytes(Path.Combine(Exports, (string)source["source"]!))), (string?)source["sha256"]);
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Fact]
    public async Task Library_types_carry_requires_from_the_closure_and_validate_as_a_package()
    {
        var data = (await Call(Name, Selection("FB_Cylinder")))["data"]!;
        Assert.Equal(new[] { "library.json", "plc/FB_Cylinder.scl", "plc/UDT_CylinderCfg.xml", "plc/UDT_CylinderLimits.udt.scl", "sources.json" },
            data["manifest"]!["files"]!.AsArray().Select(f => (string)f!["path"]!));
        var cards = data["cards"]!.AsArray().ToDictionary(c => (string)c!["name"]!, c => c!);
        Assert.Equal("lib:example.cylinder/FB_Cylinder", (string?)cards["FB_Cylinder"]["ref"]);
        Assert.Equal(new[] { "extend" }, cards["FB_Cylinder"]["interface"]!["in"]!.AsArray().Select(p => (string)p!["name"]!));
        Assert.Equal(new[] { "UDT_CylinderCfg", "UDT_CylinderLimits" }, cards["FB_Cylinder"]["requires"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { "UDT_CylinderLimits" }, cards["UDT_CylinderCfg"]["requires"]!.AsArray().Select(n => (string)n!));
        Assert.Null(cards["UDT_CylinderLimits"]["requires"]);
    }

    [Theory]
    [InlineData("FC_ValveOut", "FC_ValveOut (FC_ValveOut.scl) couples")]
    [InlineData("FB_Station", "FC_ValveOut (FC_ValveOut.scl) couples")]
    [InlineData("FB_Feeder", "\"FC_Missing\" needed by FB_Feeder is missing")]
    [InlineData("FB_Nope", "\"FB_Nope\": Not in supplied exports")]
    [InlineData("UDT_CylinderCfg", "Only FB and FC blocks can be selected")]
    public async Task Impure_near_missing_and_unknown_selections_are_refused_with_their_reasons(string block, string reason)
    {
        var result = await Call(Name, Selection(block));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains(reason, (string?)result["error"]?["message"]);
        Assert.Equal("not-started", (string?)result["meta"]?["execution"]);
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong")]
    [InlineData("identity")]
    public async Task Publishing_without_the_preview_hash_or_identity_is_refused_before_approval(string mistake)
    {
        int waits = 0;
        var tool = Approved("21", _ => waits++);
        var args = Selection("FB_Cylinder");
        args["dryRun"] = false;
        if (mistake == "wrong") args["expectedPlanHash"] = "sha256:" + new string('a', 64);
        if (mistake == "identity")
        {
            var preview = await Call(Name, Selection("FB_Cylinder"));
            args.Remove("packageId");
            args["expectedPlanHash"] = preview["data"]!["planHash"]!.DeepClone();
        }
        var result = (await tool.InvokeAsync(Request(Name, args))).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        // A missing hash passes the preview precheck, so approval is asked before the call itself refuses; nothing is written.
        Assert.Equal(mistake == "missing" ? 1 : 0, waits);
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Fact]
    public async Task Approved_publish_installs_an_enabled_library_once_without_absolute_paths()
    {
        int waits = 0;
        var tool = Approved("19", pending => { waits++; Assert.Equal(Name, pending.Tool); });
        var preview = (await tool.InvokeAsync(Request(Name, Selection("FB_Cylinder")))).Structured()!;
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        var args = Selection("FB_Cylinder");
        args["dryRun"] = false;
        args["expectedPlanHash"] = preview["data"]!["planHash"]!.DeepClone();
        var result = (await tool.InvokeAsync(Request(Name, args))).Structured()!;
        Assert.True((bool?)result["ok"], result.ToJsonString());
        Assert.True((bool)result["data"]!["executed"]!);
        Assert.Empty(result["data"]!["emptyCards"]!.AsArray());
        Assert.Equal(1, waits);

        string installed = Path.Combine(Store.UserRoot, "example.cylinder", "1.0.0");
        foreach (string name in new[] { "FB_Cylinder.scl", "UDT_CylinderCfg.xml" })
            Assert.Equal(File.ReadAllBytes(Path.Combine(Exports, name)), File.ReadAllBytes(Path.Combine(installed, "plc", name)));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Exports, "UDT_CylinderLimits.udt")),
            File.ReadAllBytes(Path.Combine(installed, "plc", "UDT_CylinderLimits.udt.scl")));
        foreach (string file in Directory.GetFiles(Store.UserRoot, "*", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            foreach (string forbidden in new[] { root, root.Replace('\\', '/'), root.Replace("\\", "\\\\"), Environment.UserName })
                Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }

        var listed = Assert.Single((await Call("ListStandardPackages", new JsonObject()))["data"]!["items"]!.AsArray(),
            item => (string?)item!["id"] == "example.cylinder")!;
        Assert.Equal("componentLibrary", (string?)listed["kind"]);
        Assert.True((bool?)listed["enabledForAi"]);
        var search = await Call("ListStandardPackages", new JsonObject { ["query"] = "FB_Cylinder" });
        Assert.Contains(search["data"]!["matches"]!.AsArray(), match => (string?)match!["ref"] == "lib:example.cylinder/FB_Cylinder");
        var described = await Call("DescribeStandardPackage", new JsonObject { ["packageId"] = "example.cylinder", ["version"] = "1.0.0" });
        Assert.Equal(new[] { "fb.FB_Cylinder", "udt.UDT_CylinderCfg", "udt.UDT_CylinderLimits" },
            described["data"]!["library"]!["types"]!.AsArray().Select(t => (string)t!["id"]!));
        var types = described["data"]!["library"]!["types"]!.AsArray().ToDictionary(t => (string)t!["id"]!, t => t!);
        Assert.Equal(new[] { "udt.UDT_CylinderCfg" }, types["fb.FB_Cylinder"]["requires"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { "udt.UDT_CylinderLimits" }, types["udt.UDT_CylinderCfg"]["requires"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("plcDocument", (string?)types["fb.FB_Cylinder"]["implementations"]![0]!["kind"]);
        Assert.Contains(described["data"]!["notices"]!.AsArray(), notice => (string?)notice!["path"] == "sources.json");

        var again = (await tool.InvokeAsync(Request(Name, Selection("FB_Cylinder")))).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)again["error"]?["code"]);
        Assert.Contains("already exists", (string?)again["error"]?["message"]);
        Assert.Equal(1, waits);
    }

    private const string MultiBlockSource = """
        TYPE "UDT_Multi"
        VERSION : 0.1
           STRUCT
              speed : Real;
           END_STRUCT;

        END_TYPE

        DATA_BLOCK "DB_Multi"
        { S7_Optimized_Access := 'TRUE' }
        VERSION : 0.1
        NON_RETAIN
           VAR
              run : Bool;
           END_VAR

        BEGIN

        END_DATA_BLOCK

        FUNCTION_BLOCK "FB_Multi"
        { S7_Optimized_Access := 'TRUE' }
        VERSION : 0.1
        VAR_INPUT
            run : Bool;
        END_VAR
        BEGIN
            ;
        END_FUNCTION_BLOCK
        """;

    private void WriteSource(string file, string text) => File.WriteAllText(Path.Combine(Exports, file), text.Replace("\r\n", "\n"));

    private static string Block(string name, string inOutType) => $$"""
        FUNCTION_BLOCK "{{name}}"
        { S7_Optimized_Access := 'TRUE' }
        VERSION : 0.1
        VAR_IN_OUT
            data : "{{inOutType}}";
        END_VAR
        BEGIN
            ;
        END_FUNCTION_BLOCK
        """;

    [Fact]
    public async Task A_closure_type_from_a_file_with_several_blocks_is_not_pure_and_is_refused()
    {
        WriteSource("UDT_Multi.scl", MultiBlockSource);
        WriteSource("FB_UsesMulti.scl", Block("FB_UsesMulti", "UDT_Multi"));
        var candidate = Assert.Single((await Call(Name, new JsonObject { ["sourceDirectory"] = Exports }))["data"]!["candidates"]!.AsArray(),
            c => (string?)c!["name"] == "FB_UsesMulti")!;
        Assert.False((bool)candidate["pure"]!);
        Assert.Contains(candidate["reasons"]!.AsArray(), r => ((string)r!).Contains("declares more than one block", StringComparison.Ordinal));
        var result = await Call(Name, Selection("FB_UsesMulti"));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains("UDT_Multi.scl declares more than one block (line 9); export one block per file.", (string?)result["error"]?["message"]);
    }

    [Fact]
    public async Task A_block_from_a_file_with_several_blocks_is_not_pure_and_is_refused()
    {
        WriteSource("FB_First.scl", Block("FB_First", "UDT_CylinderCfg") + "\n" + MultiBlockSource);
        var candidate = Assert.Single((await Call(Name, new JsonObject { ["sourceDirectory"] = Exports }))["data"]!["candidates"]!.AsArray(),
            c => (string?)c!["name"] == "FB_First")!;
        Assert.False((bool)candidate["pure"]!);
        Assert.False((bool)candidate["nearCandidate"]!);
        Assert.Contains(candidate["reasons"]!.AsArray(), r => ((string)r!).Contains("FB_First.scl declares more than one block",
            StringComparison.Ordinal));
        var result = await Call(Name, Selection("FB_First"));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains("export one block per file", (string?)result["error"]?["message"]);
    }

    [Fact]
    public async Task Two_exports_that_map_to_one_package_path_are_refused_naming_both()
    {
        File.WriteAllText(Path.Combine(Exports, "UDT_CylinderLimits.udt.scl"),
            File.ReadAllText(Path.Combine(Exports, "UDT_CylinderLimits.udt")).Replace("\"UDT_CylinderLimits\"", "\"UDT_Shadow\""));
        WriteSource("FB_Pair.scl", Block("FB_Pair", "UDT_CylinderLimits").Replace("END_VAR", "    shadow : \"UDT_Shadow\";\nEND_VAR"));
        var result = await Call(Name, Selection("FB_Pair"));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains("UDT_CylinderLimits.udt and UDT_CylinderLimits.udt.scl would both be packaged as plc/UDT_CylinderLimits.udt.scl",
            (string?)result["error"]?["message"]);
    }

    // A static-only FB (read through its instance DB) and a container FB holding only a multi-instance are usable library blocks.
    private const string HeartbeatSource = """
        FUNCTION_BLOCK "FB_Heartbeat"
        { S7_Optimized_Access := 'TRUE' }
        VERSION : 0.1
        VAR
            count : Int;
        END_VAR
        BEGIN
            #count := #count + 1;
        END_FUNCTION_BLOCK
        """;

    private const string ContainerSource = """
        FUNCTION_BLOCK "FB_Container"
        { S7_Optimized_Access := 'TRUE' }
        VERSION : 0.1
        VAR
            beat : "FB_Heartbeat";
        END_VAR
        BEGIN
            #beat();
        END_FUNCTION_BLOCK
        """;

    // Sources without any pin or static member: an SCL block without declaration sections and a SimaticML block exported without
    // its interface.
    private const string NoSectionsSource = """
        FUNCTION_BLOCK "FB_NoPins"
        { S7_Optimized_Access := 'TRUE' }
        VERSION : 0.1
        BEGIN
            ;
        END_FUNCTION_BLOCK
        """;

    private const string NoInterfaceDocument = """
        <?xml version="1.0" encoding="utf-8"?>
        <Document>
          <Engineering version="V21" />
          <SW.Blocks.FB ID="0">
            <AttributeList>
              <MemoryLayout>Optimized</MemoryLayout>
              <Name>FB_NoPins</Name>
              <Namespace />
              <Number>1</Number>
              <ProgrammingLanguage>SCL</ProgrammingLanguage>
            </AttributeList>
          </SW.Blocks.FB>
        </Document>
        """;

    [Fact]
    public async Task Static_only_blocks_are_not_empty_cards_and_publish()
    {
        WriteSource("FB_Heartbeat.scl", HeartbeatSource);
        WriteSource("FB_Container.scl", ContainerSource);
        var preview = await Call(Name, Selection("FB_Container", "example.container"));
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        Assert.Equal(new[] { "FB_Container", "FB_Heartbeat" },
            preview["data"]!["cards"]!.AsArray().Select(c => (string)c!["name"]!).OrderBy(n => n, StringComparer.Ordinal));
        Assert.All(preview["data"]!["cards"]!.AsArray(), card => Assert.Empty(card!["interface"]!.AsObject()));
        Assert.Empty(preview["data"]!["emptyCards"]!.AsArray());

        var args = Selection("FB_Container", "example.container");
        args["dryRun"] = false;
        args["expectedPlanHash"] = preview["data"]!["planHash"]!.DeepClone();
        var result = await Call(Name, args);
        Assert.True((bool?)result["ok"], result.ToJsonString());
        Assert.True((bool)result["data"]!["executed"]!);
        Assert.True(Directory.Exists(Path.Combine(Store.UserRoot, "example.container", "1.0.0")));
    }

    [Theory]
    [InlineData("FB_NoPins.scl")]
    [InlineData("FB_NoPins.xml")]
    public async Task A_card_without_source_pins_is_listed_in_the_preview_and_refuses_the_publish(string file)
    {
        WriteSource(file, file.EndsWith(".xml", StringComparison.Ordinal) ? NoInterfaceDocument : NoSectionsSource);
        var preview = await Call(Name, Selection("FB_NoPins", "example.nopins"));
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        var card = Assert.Single(preview["data"]!["cards"]!.AsArray())!;
        Assert.Equal("source", (string?)card["interfaceSource"]);
        Assert.Empty(card["interface"]!.AsObject());
        Assert.Equal(new[] { "FB_NoPins" }, preview["data"]!["emptyCards"]!.AsArray().Select(n => (string)n!));

        var args = Selection("FB_NoPins", "example.nopins");
        args["dryRun"] = false;
        args["expectedPlanHash"] = preview["data"]!["planHash"]!.DeepClone();
        var result = await Call(Name, args);
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains("interface cards list no pins or static members read from the source: FB_NoPins.",
            (string?)result["error"]?["message"]);
        Assert.Equal("not-started", (string?)result["meta"]?["execution"]);
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Theory]
    [InlineData("files", "would hold 6 files; the package limit is 5")]
    [InlineData("fileBytes", "bytes per file")]
    [InlineData("totalBytes", "bytes; the package limit is 4000 bytes")]
    [InlineData("archive", "The package zip would be")]
    public async Task Package_limits_refuse_the_preview(string limit, string reason)
    {
        limits = limit switch {
            "files" => new PackageLoadLimits(maximumFiles: 5),
            "fileBytes" => new PackageLoadLimits(maximumFileBytes: 500, maximumTotalBytes: 500),
            "totalBytes" => new PackageLoadLimits(maximumFileBytes: 4000, maximumTotalBytes: 4000),
            _ => new PackageLoadLimits(maximumArchiveBytes: 512)
        };
        var result = await Call(Name, Selection("FB_Cylinder"));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains(reason, (string?)result["error"]?["message"]);
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Fact]
    public async Task An_export_changed_after_the_preview_invalidates_the_plan_hash()
    {
        var preview = await Call(Name, Selection("FB_Cylinder"));
        File.AppendAllText(Path.Combine(Exports, "FB_Cylinder.scl"), "// changed after the preview\n");
        var args = Selection("FB_Cylinder");
        args["dryRun"] = false;
        args["expectedPlanHash"] = preview["data"]!["planHash"]!.DeepClone();
        var result = await Call(Name, args);
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains("expectedPlanHash", (string?)result["error"]?["message"]);
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Fact]
    public void Tool_is_registered_on_all_eight_releases_and_absent_from_lite()
    {
        foreach (var release in GenerationToolTests.Releases.Select(r => (string)r[0]))
            Assert.Single(GenerationTool.Create(release), tool => tool.ProtocolTool.Name == Name);
        string repository = TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(repository, "manifest", "version-tools.json")))!;
        foreach (var (key, release) in catalog["releases"]!.AsObject())
            Assert.Contains(Name, release!["tools"]!.AsArray().Select(t => (string)t!));
        Assert.DoesNotContain(Name, File.ReadAllText(Path.Combine(repository, "content", "reference", "tool-catalog", "lite-groups.json")));
    }
}
