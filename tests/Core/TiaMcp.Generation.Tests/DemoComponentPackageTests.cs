using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Logic.Generation;
using Xunit;
using static TiaMcp.Generation.Tests.ComponentLibraryFixture;

namespace TiaMcp.Generation.Tests;

public sealed class DemoComponentPackageTests : IDisposable
{
    private const string DemoKey = StandardPackageStore.DemoPackageId + "@" + StandardPackageStore.DemoPackageVersion;
    private static readonly string[] Sources = {
        "FB_AnalogIn", "FB_DigitalSensor", "FB_MotorDol", "FB_Valve2Pos", "FC_BasicScaleLimit", "UDT_AnalogInHmi", "UDT_AnalogInStatus",
        "UDT_BasicStatus", "UDT_DigitalSensorHmi", "UDT_DigitalSensorStatus", "UDT_MotorDolHmi", "UDT_MotorDolStatus", "UDT_Valve2PosHmi",
        "UDT_Valve2PosStatus" };
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "demo-components", Guid.NewGuid().ToString("N"));
    private string UserRoot => Path.Combine(root, "user");
    private string StateFile => Path.Combine(UserRoot, "library-state.json");
    private string Target => Path.Combine(UserRoot, StandardPackageStore.DemoPackageId, StandardPackageStore.DemoPackageVersion);
    private StandardPackageStore Store => new(Path.GetDirectoryName(Basic)!, UserRoot);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static JsonObject InstallDemo(StandardPackageStore store) =>
        store.InstallDemoComponents(false, (string)store.InstallDemoComponents(true, "")["planHash"]!);

    [Fact]
    public void Demo_package_is_deterministic_and_contains_only_allow_listed_MIT_sources()
    {
        var first = Store.InstallDemoComponents(true, "");
        var second = new StandardPackageStore(Path.GetDirectoryName(Basic)!, Path.Combine(root, "other")).InstallDemoComponents(true, "");
        Assert.Equal((string?)first["contentHash"], (string?)second["contentHash"]);
        Assert.Equal((string?)first["planHash"], (string?)second["planHash"]);
        Assert.False((bool?)first["executed"]);
        Assert.False((bool?)first["enabledForAi"]);
        Assert.False(Directory.Exists(UserRoot));

        var package = Store.DemoPackage();
        Assert.Equal((string?)first["contentHash"], package.ContentHash);
        var expected = new[] { "LICENSE", "library.json", "package.json", "sources.json" }
            .Concat(Sources.Select(s => "sources/plc/" + s + ".scl")).OrderBy(p => p, StringComparer.Ordinal);
        Assert.Equal(expected, package.FileNames.OrderBy(p => p, StringComparer.Ordinal));
        Assert.DoesNotContain(package.FileNames, p => new[] { ".al", ".zal", ".tps", ".pdf" }
            .Any(e => Path.GetExtension(p).StartsWith(e, StringComparison.OrdinalIgnoreCase)));
        foreach (var path in package.FileNames.Where(p => p == "LICENSE" || p.StartsWith("sources/", StringComparison.Ordinal)))
            Assert.Equal(File.ReadAllBytes(Path.Combine(Basic, path)), package.ReadFile(path));
        Assert.Equal("componentLibrary", package.Manifest.Kind);
        Assert.Equal("MIT", (string?)JsonNode.Parse(package.ReadFile("package.json"))!["license"]);
        Assert.All(JsonNode.Parse(package.ReadFile("sources.json"))!["files"]!.AsArray(), f => Assert.Equal("MIT", (string?)f!["license"]));

        var cards = first["cards"]!.AsArray();
        Assert.Equal(Sources.Length, cards.Count);
        Assert.All(cards, c => Assert.Equal("declared", (string?)c!["interfaceSource"]));
        Assert.All(cards, c => Assert.Null(c!["warnings"]));
        // Every pin of every card says what it is for in both languages.
        var pins = cards.SelectMany(c => c!["interface"]!.AsObject().Where(section => section.Value is JsonArray)
            .SelectMany(section => section.Value!.AsArray())).ToArray();
        Assert.NotEmpty(pins);
        Assert.All(pins, pin => Assert.Equal(new[] { "en-US", "zh-CN" },
            pin!["comment"]!.AsObject().Select(text => text.Key).Order(StringComparer.Ordinal)));
        Assert.All(cards, c => Assert.Null(c!["unresolved"]));
        var analog = cards.Single(c => (string?)c!["name"] == "FB_AnalogIn")!;
        Assert.Contains("FC_BasicScaleLimit", analog["requires"]!.AsArray().Select(r => (string?)r));
        Assert.Equal(new[] { "FB_MotorDol", "FB_Valve2Pos" },
            cards.Where(c => c!["simulation"] != null).Select(c => (string?)c!["name"]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Nothing_is_pre_installed()
    {
        Assert.Equal(RepositoryOnlyList(Store).ToJsonString(), Store.List().ToJsonString());
        Assert.Null(StandardPackageStore.LibrarySummary(UserRoot));
    }

    [Fact]
    public void Install_writes_the_disabled_switch_before_the_package_appears_and_stays_hidden_from_the_AI()
    {
        var store = Store;
        bool observed = false;
        store.DemoBeforePublish = () =>
        {
            Assert.Equal("""{"disabled":["tiamcp.demo-components@1.1.0"],"schemaVersion":1}""", File.ReadAllText(StateFile));
            Assert.False(Directory.Exists(Target));
            observed = true;
        };
        var result = InstallDemo(store);
        Assert.True(observed);
        Assert.True((bool?)result["executed"]);
        Assert.False((bool?)result["enabledForAi"]);
        Assert.True(Directory.Exists(Target));
        Assert.Equal((string?)result["contentHash"], Store.Load(StandardPackageStore.DemoPackageId, StandardPackageStore.DemoPackageVersion).ContentHash);
        var row = Store.List()["items"]!.AsArray().Single(r => (string?)r!["id"] == StandardPackageStore.DemoPackageId)!;
        Assert.Equal("componentLibrary", (string?)row["kind"]);
        Assert.False((bool?)row["enabledForAi"]);
        Assert.Null(StandardPackageStore.LibrarySummary(UserRoot));
        Assert.Empty(Store.Search("valve")["matches"]!.AsArray());
        Assert.Contains(Store.Browse("valve")["matches"]!.AsArray(), m => (string?)m!["package"] == StandardPackageStore.DemoPackageId);
        Assert.Equal(Sources.Length, Store.LibraryCards(StandardPackageStore.DemoPackageId, StandardPackageStore.DemoPackageVersion)["cards"]!
            .AsArray().Count);
    }

    [Fact]
    public void Second_install_and_a_stale_plan_are_refused()
    {
        var preview = Store.InstallDemoComponents(true, "");
        Assert.Equal("expectedPlanHash", Assert.Throws<ArgumentException>(() => Store.InstallDemoComponents(false, "stale")).ParamName);
        Assert.False(Directory.Exists(UserRoot));
        Store.InstallDemoComponents(false, (string)preview["planHash"]!);
        string state = File.ReadAllText(StateFile);
        Assert.Contains("already installed", Assert.Throws<ArgumentException>(() => Store.InstallDemoComponents(true, "")).Message);
        Assert.Contains("already installed",
            Assert.Throws<ArgumentException>(() => Store.InstallDemoComponents(false, (string)preview["planHash"]!)).Message);
        Assert.Equal(state, File.ReadAllText(StateFile));
    }

    [Fact]
    public void Install_keeps_other_switches_and_refuses_an_unreadable_state()
    {
        Install(UserRoot);
        var disable = Store.Manage("disable", Id, PackageVersion, "", "", "", "", true, "");
        Store.Manage("disable", Id, PackageVersion, "", "", "", "", false, (string)disable["planHash"]!);
        InstallDemo(Store);
        Assert.Equal("{\"disabled\":[\"" + Id + "@" + PackageVersion + "\",\"" + DemoKey + "\"],\"schemaVersion\":1}", File.ReadAllText(StateFile));

        string other = Path.Combine(root, "broken");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "library-state.json"), "{}");
        var broken = new StandardPackageStore(Path.GetDirectoryName(Basic)!, other);
        var preview = broken.InstallDemoComponents(true, "");
        Assert.Throws<IOException>(() => broken.InstallDemoComponents(false, (string)preview["planHash"]!));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(other, "library-state.json")));
        Assert.False(Directory.Exists(Path.Combine(other, StandardPackageStore.DemoPackageId)));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void An_older_demo_is_replaced_and_keeps_its_switch_and_the_picks(bool enabled)
    {
        // The current package under an older version number stands for the former demo.
        string old = Path.Combine(UserRoot, StandardPackageStore.DemoPackageId, "1.0.0");
        var package = Store.DemoPackage();
        foreach (string name in package.FileNames)
        {
            string path = Path.Combine(old, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] bytes = package.ReadFile(name);
            if (name == "package.json")
            {
                var manifest = JsonNode.Parse(bytes)!;
                manifest["version"] = "1.0.0";
                bytes = CanonicalJson.Encode(CanonicalJson.Parse(manifest.ToJsonString()));
            }
            File.WriteAllBytes(path, bytes);
        }
        const string pick = "lib:tiamcp.demo-components/FB_MotorDol";
        Store.AddPending(pick);
        if (!enabled)
        {
            var disable = Store.Manage("disable", StandardPackageStore.DemoPackageId, "1.0.0", "", "", "", "", true, "");
            Store.Manage("disable", StandardPackageStore.DemoPackageId, "1.0.0", "", "", "", "", false, (string)disable["planHash"]!);
        }
        Assert.True(StandardPackageStore.IsOlderDemo(StandardPackageStore.DemoPackageId, "1.0.0"));
        var result = InstallDemo(Store);
        Assert.Equal("1.0.0", (string?)Assert.Single(result["replaces"]!.AsArray())!["version"]);
        Assert.False(Directory.Exists(old));
        var row = Store.List()["items"]!.AsArray().Single(r => (string?)r!["id"] == StandardPackageStore.DemoPackageId)!;
        Assert.Equal((StandardPackageStore.DemoPackageVersion, enabled), ((string?)row["version"], (bool?)row["enabledForAi"]));
        Assert.Equal(pick, (string?)Assert.Single(Store.ReadPending()["pending"]!.AsArray())!["ref"]);
        Assert.DoesNotContain("1.0.0", File.ReadAllText(StateFile));
        Assert.Contains("already installed", Assert.Throws<ArgumentException>(() => Store.InstallDemoComponents(true, "")).Message);
    }

    // A reader that walked the store before an install completes must not pair the new package with older switches.
    private StandardPackageStore ReaderInstallingInBetween()
    {
        var reader = Store;
        reader.BetweenLibraryReads = () =>
        {
            reader.BetweenLibraryReads = null;
            InstallDemo(Store);
        };
        return reader;
    }

    [Fact]
    public void List_never_shows_the_demo_enabled_while_it_is_being_installed()
    {
        Directory.CreateDirectory(UserRoot);
        var list = ReaderInstallingInBetween().List();
        Assert.True(Directory.Exists(Target));
        Assert.DoesNotContain(list["items"]!.AsArray(),
            r => (string?)r!["id"] == StandardPackageStore.DemoPackageId && (bool?)r["enabledForAi"] == true);
    }

    [Fact]
    public void Browse_never_shows_the_demo_enabled_while_it_is_being_installed()
    {
        Directory.CreateDirectory(UserRoot);
        var browse = ReaderInstallingInBetween().Browse("valve");
        Assert.True(Directory.Exists(Target));
        Assert.DoesNotContain(browse["matches"]!.AsArray(),
            m => (string?)m!["package"] == StandardPackageStore.DemoPackageId && (bool?)m["enabledForAi"] == true);
        Assert.All(Store.Browse("valve")["matches"]!.AsArray(), m => Assert.False((bool?)m!["enabledForAi"]));
    }

    [Fact]
    public void LibraryCards_reads_the_switch_after_finding_the_package()
    {
        Install(UserRoot);
        var reader = Store;
        reader.BetweenLibraryReads = () =>
        {
            var disable = Store.Manage("disable", Id, PackageVersion, "", "", "", "", true, "");
            Store.Manage("disable", Id, PackageVersion, "", "", "", "", false, (string)disable["planHash"]!);
        };
        Assert.False((bool?)reader.LibraryCards(Id, PackageVersion)["enabledForAi"]);
    }
}
