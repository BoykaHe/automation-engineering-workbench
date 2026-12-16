using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Logic.Generation;
using Xunit;
using static TiaMcp.Generation.Tests.ComponentLibraryFixture;

namespace TiaMcp.Generation.Tests;

public sealed class LibraryBrowseTests : IDisposable
{
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "library-browse", Guid.NewGuid().ToString("N"));
    private string UserRoot => Path.Combine(root, "user");
    private StandardPackageStore Store => new(Path.GetDirectoryName(Basic)!, UserRoot);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private void Disable()
    {
        var preview = Store.Manage("disable", Id, PackageVersion, "", "", "", "", true, "");
        Store.Manage("disable", Id, PackageVersion, "", "", "", "", false, (string)preview["planHash"]!);
    }

    private static string[] Names(JsonObject result) => result["matches"]!.AsArray().Select(m => (string)m!["name"]!).ToArray();

    [Fact]
    public void LibraryCards_lists_a_disabled_library_that_search_hides()
    {
        Install(UserRoot);
        var enabled = Store.LibraryCards(Id, PackageVersion);
        Assert.True((bool?)enabled["enabledForAi"]);
        Assert.Equal(6, enabled["cards"]!.AsArray().Count);
        Disable();
        var cards = Store.LibraryCards(Id, PackageVersion);
        Assert.False((bool?)cards["enabledForAi"]);
        Assert.Equal(Store.Load(Id, PackageVersion).ContentHash, (string?)cards["contentHash"]);
        Assert.Equal(enabled["cards"]!.ToJsonString(), cards["cards"]!.ToJsonString());
        Assert.Contains("lib:example.components/FB_Valve2Pos", cards["cards"]!.AsArray().Select(c => (string?)c!["ref"]));
        Assert.Empty(cards["issues"]!.AsArray());
        Assert.False(cards.ContainsKey("stateError"));
        Assert.Empty(Store.Search("valve")["matches"]!.AsArray());
    }

    [Fact]
    public void Libraries_lists_every_component_library_with_its_cards_and_the_packages_that_cannot_be_read()
    {
        Install(UserRoot);
        Disable();
        string broken = Path.Combine(UserRoot, "broken.package", "1.0.0");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "package.json"), "{}");
        var result = Store.Libraries();
        // The repository package is a standard package, not a component library.
        var library = Assert.Single(result["items"]!.AsArray())!;
        Assert.Equal(Id, (string?)library["id"]);
        Assert.False((bool?)library["enabledForAi"]);
        Assert.Equal(Path.Combine(UserRoot, Id, PackageVersion), (string?)library["path"]);
        Assert.Equal(Store.LibraryCards(Id, PackageVersion)["cards"]!.ToJsonString(), library["cards"]!.ToJsonString());
        Assert.Empty(library["issues"]!.AsArray());
        var invalid = Assert.Single(result["invalid"]!.AsArray())!;
        Assert.Equal(broken, (string?)invalid["path"]);
        Assert.NotEmpty(invalid["errors"]!.AsArray());
        Assert.False(result.ContainsKey("stateError"));
        File.WriteAllText(Path.Combine(UserRoot, "library-state.json"), "{}");
        Assert.NotNull(Store.Libraries()["stateError"]);
    }

    [Fact]
    public void Repair_replaces_only_a_damaged_state_file_and_leaves_every_library_off()
    {
        Install(UserRoot);
        Write(Path.Combine(UserRoot, "other"), (m, _) => m["id"] = "example.other");
        string state = Path.Combine(UserRoot, "library-state.json");
        Store.RepairLibraryState();
        Assert.False(File.Exists(state));
        File.WriteAllText(state, "{}");
        Assert.True((bool?)Store.Libraries()["stateDamaged"]);
        Store.RepairLibraryState();
        var repaired = Store.Libraries();
        Assert.False(repaired.ContainsKey("stateError"));
        Assert.Equal(2, repaired["items"]!.AsArray().Count);
        Assert.All(repaired["items"]!.AsArray(), row => Assert.False((bool?)row!["enabledForAi"]));
        // A folder in the place of the file cannot be opened; nothing is replaced.
        File.Delete(state);
        Directory.CreateDirectory(state);
        Assert.False((bool?)Store.Libraries()["stateDamaged"]);
        Assert.ThrowsAny<IOException>(() => Store.RepairLibraryState());
        Assert.True(Directory.Exists(state));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Libraries_honor_a_disable_or_state_error_even_if_recovered_during_the_walk(bool malformed)
    {
        Install(UserRoot);
        if (malformed) File.WriteAllText(Path.Combine(UserRoot, "library-state.json"), "{}");
        else Disable();
        var reader = Store;
        reader.BetweenLibraryReads = () =>
        {
            var preview = Store.Manage("enable", Id, PackageVersion, "", "", "", "", true, "");
            Store.Manage("enable", Id, PackageVersion, "", "", "", "", false, (string)preview["planHash"]!);
        };
        var result = reader.Libraries();
        Assert.Equal(malformed, result.ContainsKey("stateError"));
        Assert.False((bool?)Assert.Single(result["items"]!.AsArray())!["enabledForAi"]);
        Assert.True((bool?)Store.LibraryCards(Id, PackageVersion)["enabledForAi"]);
    }

    [Theory]
    [InlineData("list", false), InlineData("list", true)]
    [InlineData("cards", false), InlineData("cards", true)]
    [InlineData("browse", false), InlineData("browse", true)]
    [InlineData("enabledOnly", false), InlineData("enabledOnly", true)]
    public void Readers_honor_a_disable_or_state_error_even_if_recovered_during_the_walk(string read, bool malformed)
    {
        Install(UserRoot);
        string state = Path.Combine(UserRoot, "library-state.json");
        if (malformed) File.WriteAllText(state, "{}");
        else Disable();
        var reader = Store;
        int changes = 0;
        reader.BetweenLibraryReads = () =>
        {
            var preview = Store.Manage("enable", Id, PackageVersion, "", "", "", "", true, "");
            Assert.False((bool?)preview["enabledForAi"]);
            var applied = Store.Manage("enable", Id, PackageVersion, "", "", "", "", false, (string)preview["planHash"]!);
            Assert.True((bool?)applied["enabledForAi"]);
            changes++;
        };
        var result = read switch {
            "list" => reader.List(),
            "cards" => reader.LibraryCards(Id, PackageVersion),
            _ => reader.Browse("valve", includeDisabled: read != "enabledOnly")
        };
        Assert.Equal(1, changes);
        Assert.True((bool?)Store.LibraryCards(Id, PackageVersion)["enabledForAi"]);
        if (malformed) Assert.Equal(state, (string?)result["stateError"]?["path"]);
        else Assert.Null(result["stateError"]);
        if (read == "list") Assert.False((bool?)result["items"]!.AsArray().Single(r => (string?)r!["id"] == Id)!["enabledForAi"]);
        else if (read == "cards") Assert.False((bool?)result["enabledForAi"]);
        else if (read == "enabledOnly") Assert.Empty(result["matches"]!.AsArray());
        else
        {
            Assert.NotEmpty(result["matches"]!.AsArray());
            Assert.All(result["matches"]!.AsArray(), m => Assert.False((bool?)m!["enabledForAi"]));
        }
    }

    [Fact]
    public void Browse_finds_disabled_cards_and_ranks_like_search()
    {
        Install(UserRoot);
        var search = Store.Search("valve");
        var browse = Store.Browse("valve");
        Assert.Equal(Names(search), Names(browse));
        Assert.Equal((int?)search["total"], (int?)browse["total"]);
        // Search output keeps its shape; only Browse marks the AI switch.
        Assert.All(search["matches"]!.AsArray(), m => Assert.False(m!.AsObject().ContainsKey("enabledForAi")));
        foreach (var (found, card) in browse["matches"]!.AsArray().Zip(search["matches"]!.AsArray()))
        {
            Assert.True((bool?)found!["enabledForAi"]);
            var copy = found.DeepClone().AsObject();
            copy.Remove("enabledForAi");
            Assert.Equal(card!.ToJsonString(), copy.ToJsonString());
        }

        Disable();
        var disabled = Store.Browse(" valve ", includeDisabled: true);
        Assert.Equal("valve", (string?)disabled["query"]);
        Assert.Equal(Names(search), Names(disabled));
        Assert.All(disabled["matches"]!.AsArray(), m => Assert.False((bool?)m!["enabledForAi"]));
        Assert.Empty(Store.Browse("valve", includeDisabled: false)["matches"]!.AsArray());
        Assert.Empty(Store.Search("valve")["matches"]!.AsArray());
    }

    [Fact]
    public void Browse_with_an_empty_query_lists_every_card_and_refuses_an_overlong_query()
    {
        Assert.Empty(Store.Browse("")["matches"]!.AsArray());
        Install(UserRoot);
        var all = Store.Browse("  ");
        Assert.Equal(6, (int?)all["total"]);
        Assert.False((bool?)all["truncated"]);
        Assert.Equal(Store.LibraryCards(Id, PackageVersion)["cards"]!.AsArray().Select(c => (string)c!["name"]!).OrderBy(n => n, StringComparer.Ordinal),
            Names(all));
        Assert.Equal("query", Assert.Throws<ArgumentException>(() => Store.Browse(new string('a', 201))).ParamName);
        Assert.Equal(0, (int?)Store.Browse(new string('a', 200))["total"]);
    }

    [Fact]
    public void Browse_reports_a_broken_package_and_LibraryCards_refuses_other_packages()
    {
        Write(Path.Combine(UserRoot, Id, PackageVersion),
            (_, _) => File.WriteAllText(Path.Combine(UserRoot, Id, PackageVersion, "sources/plc/FB_Valve2Pos.scl"), "not an SCL declaration\n"));
        var result = Store.Browse("valve");
        Assert.Empty(result["matches"]!.AsArray());
        var issue = Assert.Single(result["issues"]!.AsArray())!;
        Assert.Equal(Id, (string?)issue["package"]);
        Assert.True((bool?)issue["enabledForAi"]);
        Assert.Equal("index", (string?)issue["errors"]![0]!["rule"]);
        var cards = Store.LibraryCards(Id, PackageVersion);
        Assert.Empty(cards["cards"]!.AsArray());
        Assert.Equal("index", (string?)Assert.Single(cards["issues"]!.AsArray())!["rule"]);

        Assert.Contains("component libraries", Assert.Throws<ArgumentException>(() => Store.LibraryCards("tiamcp.basic", "1.0.0")).Message);
        Assert.Throws<ArgumentException>(() => Store.LibraryCards("example.missing", "1.0.0"));
    }

    [Fact]
    public void Browse_and_LibraryCards_report_an_unreadable_state_with_every_library_disabled()
    {
        Install(UserRoot);
        File.WriteAllText(Path.Combine(UserRoot, "library-state.json"), "{}");
        var browse = Store.Browse("valve");
        Assert.NotNull(browse["stateError"]);
        Assert.All(browse["matches"]!.AsArray(), m => Assert.False((bool?)m!["enabledForAi"]));
        Assert.NotEmpty(browse["matches"]!.AsArray());
        var cards = Store.LibraryCards(Id, PackageVersion);
        Assert.False((bool?)cards["enabledForAi"]);
        Assert.NotNull(cards["stateError"]);
    }
}
