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

    private string Old => Path.Combine(UserRoot, StandardPackageStore.DemoPackageId, "1.0.0");
    private const string Kept = StandardPackageStore.DemoPackageId + "-edited";

    // The demo of 4.6.5: the current one without the plant-model templates. edit stands for a change by the user.
    private void InstallOldDemo(Action<JsonObject>? edit = null)
    {
        var package = Store.DemoPackage();
        var files = package.FileNames.ToDictionary(name => name, package.ReadFile, StringComparer.Ordinal);
        var library = JsonNode.Parse(files["library.json"])!.AsObject();
        foreach (var type in library["types"]!.AsArray()) type!.AsObject().Remove("simulation");
        edit?.Invoke(library);
        files["library.json"] = CanonicalJson.Encode(CanonicalJson.Parse(library.ToJsonString()));
        var manifest = JsonNode.Parse(files["package.json"])!;
        manifest["version"] = "1.0.0";
        foreach (var file in manifest["files"]!.AsArray()) file!["sha256"] = CanonicalJson.HashBytes(files[(string)file["path"]!]);
        files["package.json"] = CanonicalJson.Encode(CanonicalJson.Parse(manifest.ToJsonString()));
        foreach (var file in files)
        {
            string path = Path.Combine(Old, file.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file.Value);
        }
    }

    private void Switch(string action, string version)
    {
        var plan = Store.Manage(action, StandardPackageStore.DemoPackageId, version, "", "", "", "", true, "");
        Store.Manage(action, StandardPackageStore.DemoPackageId, version, "", "", "", "", false, (string)plan["planHash"]!);
    }

    private JsonObject[] Demos() => Store.List()["items"]!.AsArray().Select(r => r!.AsObject())
        .Where(r => ((string)r["id"]!).StartsWith(StandardPackageStore.DemoPackageId, StringComparison.Ordinal)).ToArray();

    [Fact]
    public void An_edited_demo_stays_as_a_library_of_its_own()
    {
        InstallOldDemo(library => library["types"]![0]!["title"] = new JsonObject { ["en-US"] = "My valve", ["zh-CN"] = "My valve" });
        byte[] edited = File.ReadAllBytes(Path.Combine(Old, "library.json"));
        var result = InstallDemo(Store);
        Assert.True((bool?)result["replaces"]![0]!["edited"]);
        Assert.Equal([(StandardPackageStore.DemoPackageId, "1.1.0", true), (Kept, "1.0.0", false)],
            Demos().Select(r => ((string)r["id"]!, (string)r["version"]!, (bool)r["enabledForAi"]!)).OrderBy(r => r.Item1, StringComparer.Ordinal));
        Assert.Equal(edited, File.ReadAllBytes(Path.Combine(UserRoot, Kept, "1.0.0", "library.json")));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void A_file_in_use_leaves_the_old_demo_complete_and_the_retry_works(bool edited)
    {
        InstallOldDemo(edited ? library => library["types"]![0]!["title"] = new JsonObject { ["en-US"] = "My valve", ["zh-CN"] = "My valve" } : null);
        Store.AddPending("lib:tiamcp.demo-components/FB_MotorDol");
        string hash = Store.Load(StandardPackageStore.DemoPackageId, "1.0.0").ContentHash, state = File.ReadAllText(StateFile);
        using (new FileStream(Path.Combine(Old, "sources", "plc", "FB_MotorDol.scl"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => InstallDemo(Store));
        Assert.Equal(hash, Store.Load(StandardPackageStore.DemoPackageId, "1.0.0").ContentHash);
        Assert.Equal(state, File.ReadAllText(StateFile));
        Assert.Single(Demos());

        // A failure after the old package stepped aside puts it back as well.
        var failing = Store;
        failing.DemoBeforePublish = () => throw new IOException("disk full");
        Assert.Throws<IOException>(() => InstallDemo(failing));
        Assert.Equal(hash, Store.Load(StandardPackageStore.DemoPackageId, "1.0.0").ContentHash);
        Assert.Equal(state, File.ReadAllText(StateFile));

        InstallDemo(Store);
        Assert.Equal(edited ? 2 : 1, Demos().Length);
        Assert.True((bool?)Demos().Single(r => (string?)r["version"] == "1.1.0")["enabledForAi"]);
    }

    [Fact]
    public void The_switch_is_taken_as_the_user_last_set_it()
    {
        // An entry for 1.1.0 is left from an earlier installation; the user then switched the old demo on.
        InstallOldDemo();
        File.WriteAllText(StateFile, """{"disabled":["tiamcp.demo-components@1.1.0"],"schemaVersion":1}""");
        var preview = Store.InstallDemoComponents(true, "");
        Switch("disable", "1.0.0");
        Switch("enable", "1.0.0");
        Assert.True((bool?)Store.InstallDemoComponents(false, (string)preview["planHash"]!)["enabledForAi"]);
        Assert.True((bool?)Assert.Single(Demos())["enabledForAi"]);

        Directory.Delete(Path.Combine(UserRoot, StandardPackageStore.DemoPackageId), true);
        InstallOldDemo();
        preview = Store.InstallDemoComponents(true, "");
        Switch("disable", "1.0.0");
        Assert.False((bool?)Store.InstallDemoComponents(false, (string)preview["planHash"]!)["enabledForAi"]);
        Assert.False((bool?)Assert.Single(Demos())["enabledForAi"]);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void An_older_demo_is_replaced_and_keeps_its_switch_and_the_picks(bool enabled)
    {
        InstallOldDemo();
        string old = Old;
        const string pick = "lib:tiamcp.demo-components/FB_MotorDol";
        Store.AddPending(pick);
        if (!enabled) Switch("disable", "1.0.0");
        Assert.True(StandardPackageStore.IsOlderDemo(StandardPackageStore.DemoPackageId, "1.0.0"));
        var result = InstallDemo(Store);
        Assert.Equal("1.0.0", (string?)Assert.Single(result["replaces"]!.AsArray())!["version"]);
        Assert.False((bool?)result["replaces"]![0]!["edited"]);
        Assert.Single(Demos());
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
