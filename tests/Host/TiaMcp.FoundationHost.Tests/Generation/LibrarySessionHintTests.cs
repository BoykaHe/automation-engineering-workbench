using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Generation.Tests;
using TiaMcp.Logic.Generation;
using TiaMcp.Core.Protocol.Locations;
using Xunit;
using Data = TiaMcp.FoundationHost.ReleaseCatalogData;
using TiaMcp.McpSdk;

public sealed class LibrarySessionHintTests : IDisposable
{
    private const string Name = "ListStandardPackages";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "library-hint", Guid.NewGuid().ToString("N"));
    private StandardPackageStore Store => new(Path.GetDirectoryName(ComponentLibraryFixture.Basic)!, Path.Combine(root, "standards"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static RequestContext<CallToolRequestParams> Request(string name, object args) =>
        new(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new CallToolRequestParams {
            Name = name, Arguments = JsonSerializer.SerializeToElement(args).Deserialize<Dictionary<string, JsonElement>>() });

    private JsonObject SessionData()
    {
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(AppContext.BaseDirectory, root, root, root);
            using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
            return SharedSessionState.For(worker).RuntimeData("21");
        }
        finally { DataLocations.OverrideForTests.Value = previous; }
    }

    [Fact]
    public void Session_data_has_no_libraries_field_for_an_empty_store()
    {
        Directory.CreateDirectory(Path.Combine(root, "standards"));
        Assert.False(SessionData().ContainsKey("libraries"));
    }

    [Fact]
    public void Session_data_lists_enabled_libraries_only()
    {
        ComponentLibraryFixture.Install(Store.UserRoot);
        ComponentLibraryFixture.Write(Path.Combine(Store.UserRoot, "example.other", "1.0.0"), (m, _) => m["id"] = "example.other");
        var preview = Store.Manage("disable", "example.other", "1.0.0", "", "", "", "", true, "");
        Store.Manage("disable", "example.other", "1.0.0", "", "", "", "", false, (string)preview["planHash"]!);
        var data = SessionData();
        Assert.Equal("libraries", data.Last().Key);
        Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""", data["libraries"]!.ToJsonString());
    }

    [Fact]
    public void Session_data_lists_picks_fresh_on_every_call_and_hides_picks_from_disabled_libraries()
    {
        ComponentLibraryFixture.Install(Store.UserRoot);
        ComponentLibraryFixture.Write(Path.Combine(Store.UserRoot, "example.componentz", "1.0.0"), (m, _) => m["id"] = "example.componentz");
        const string Enabled = """{"enabled":["example.components@1.0.0:6","example.componentz@1.0.0:6"]""";
        Store.AddPending("lib:example.components/FB_Valve2Pos");
        Assert.Equal(Enabled + ""","pending":["lib:example.components/FB_Valve2Pos"]}""", SessionData()["libraries"]!.ToJsonString());
        // A second write in the same tick, of the same length: the summary memo stays valid, the picks are read again.
        string state = Path.Combine(Store.UserRoot, "library-state.json");
        var (fileTime, rootTime) = (File.GetLastWriteTimeUtc(state), Directory.GetLastWriteTimeUtc(Store.UserRoot));
        Store.ClearPending();
        Store.AddPending("lib:example.componentz/FB_Valve2Pos");
        File.SetLastWriteTimeUtc(state, fileTime);
        Directory.SetLastWriteTimeUtc(Store.UserRoot, rootTime);
        Assert.Equal(Enabled + ""","pending":["lib:example.componentz/FB_Valve2Pos"]}""", SessionData()["libraries"]!.ToJsonString());
        var preview = Store.Manage("disable", "example.componentz", "1.0.0", "", "", "", "", true, "");
        Store.Manage("disable", "example.componentz", "1.0.0", "", "", "", "", false, (string)preview["planHash"]!);
        Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""", SessionData()["libraries"]!.ToJsonString());
    }

    [Fact]
    public void Session_data_keeps_picks_from_libraries_beyond_the_summary_budget()
    {
        for (int i = 1; i <= 20; i++)
        {
            string id = "example.p" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            ComponentLibraryFixture.Write(Path.Combine(Store.UserRoot, id, "1.0.0"), (m, _) => m["id"] = id);
        }
        Store.AddPending("lib:example.p20/FB_Valve2Pos");
        var libraries = SessionData()["libraries"]!.AsObject();
        Assert.True((int?)libraries["more"] > 0);
        Assert.DoesNotContain("example.p20", libraries["enabled"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("""["lib:example.p20/FB_Valve2Pos"]""", libraries["pending"]!.ToJsonString());
    }

    [Fact]
    public void Session_data_bounds_the_picks_to_512_bytes_with_pendingMore()
    {
        ComponentLibraryFixture.Install(Store.UserRoot);
        var picks = Enumerable.Range(1, 16).Select(i => "lib:example.components/" + new string('N', 100) + i).ToArray();
        File.WriteAllText(Path.Combine(Store.UserRoot, "library-state.json"),
            """{"disabled":[],"pending":[""" + string.Join(",", picks.Select(p => "\"" + p + "\"")) + """],"schemaVersion":2}""");
        var libraries = SessionData()["libraries"]!.AsObject();
        Assert.Equal("""["example.components@1.0.0:6"]""", libraries["enabled"]!.ToJsonString());
        // The library lacks the picked blocks, so none is listed until a package that has them is in its place.
        Assert.Null(libraries["pending"]);
        ComponentLibraryFixture.Write(Path.Combine(Store.UserRoot, "example.components", "1.0.0"), (_, library) =>
        {
            var types = library["types"]!.AsArray();
            var external = types.Single(type => (string?)type!["id"] == "fc.external")!;
            for (int i = 0; i < picks.Length; i++)
            {
                var type = external.DeepClone();
                type["id"] = "fc.long" + i;
                type["implementations"]![0]!["typePath"] = "Types/" + picks[i].Split('/')[1];
                types.Add(type);
            }
        });
        libraries = SessionData()["libraries"]!.AsObject();
        var pending = libraries["pending"]!.AsArray().Select(p => (string)p!).ToArray();
        Assert.Equal(picks.Take(pending.Length), pending);
        Assert.Equal(16 - pending.Length, (int?)libraries["pendingMore"]);
        Assert.InRange(new JsonObject { ["pending"] = libraries["pending"]!.DeepClone(), ["pendingMore"] = 16 - pending.Length }.ToJsonString().Length, 1, 512);
        Assert.InRange(pending.Length, 1, 15);
    }

    [Fact]
    public async Task ListStandardPackages_query_returns_cards_through_the_served_tool()
    {
        ComponentLibraryFixture.Install(Store.UserRoot);
        var tool = new FoundationV4Tool(new GenerationTool(Name, "21", () => Store), "21");
        var query = tool.ProtocolTool.InputSchema.GetProperty("properties").GetProperty("query");
        Assert.Equal("string", query.GetProperty("type").GetString());
        var result = (await tool.InvokeAsync(Request(Name, new { query = "valve" }))).Structured()!;
        Assert.True((bool?)result["ok"], result.ToJsonString());
        var first = result["data"]!["matches"]![0]!;
        Assert.Equal("FB_Valve2Pos", (string?)first["name"]);
        Assert.Equal("lib:example.components/FB_Valve2Pos", (string?)first["ref"]);
        var refused = (await tool.InvokeAsync(Request(Name, new { query = "   " }))).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)refused["error"]?["code"]);
        Assert.Equal("not-started", (string?)refused["meta"]?["execution"]);
    }

    [Fact]
    public async Task ListStandardPackages_without_query_is_unchanged()
    {
        var tool = new GenerationTool(Name, "21", () => Store);
        foreach (var args in new object[] { new { }, new { query = "" } })
        {
            var result = (await tool.InvokeAsync(Request(Name, args))).Structured()!;
            Assert.Equal(ComponentLibraryFixture.RepositoryOnlyList(Store).ToJsonString(), result["data"]!.ToJsonString());
        }
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Theory, MemberData(nameof(GenerationToolTests.Releases), MemberType = typeof(GenerationToolTests))]
    public void ListStandardPackages_is_lite_on_every_release(string release)
        => Assert.Contains(Name, Data.Rosters[release].LiteNames);

    [Theory, MemberData(nameof(GenerationToolTests.Releases), MemberType = typeof(GenerationToolTests))]
    public void Instructions_contain_the_library_hint(string release)
        => Assert.Contains("When GetSessionState data.libraries lists enabled component libraries, search them with ListStandardPackages(query) and "
            + "reuse a matching block's interface card before writing a new PLC block.", Data.Releases[release].Instructions);

    [Theory, MemberData(nameof(GenerationToolTests.Releases), MemberType = typeof(GenerationToolTests))]
    public void Instructions_point_the_AI_at_the_pick_list(string release)
        => Assert.Contains("block's interface card before writing a new PLC block. data.libraries.pending lists blocks the operator picked; prefer them.",
            Data.Releases[release].Instructions);
}
