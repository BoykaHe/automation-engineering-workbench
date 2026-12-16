using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TiaMcp.Logic.Generation;
using Xunit;
using static TiaMcp.Generation.Tests.ComponentLibraryFixture;

namespace TiaMcp.Generation.Tests;

public sealed class LibraryPendingStateTests : IDisposable
{
    private const string Valve = "lib:example.components/FB_Valve2Pos";
    private const string Rc = "lib:example.components/MCP_RC_FB";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "library-pending", Guid.NewGuid().ToString("N"));
    private StandardPackageStore Store => new(Path.GetDirectoryName(Basic)!, Path.Combine(root, "user"));
    private string StateFile => Path.Combine(Store.UserRoot, "library-state.json");
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private JsonObject Manage(string action, string id = Id)
    {
        var preview = Store.Manage(action, id, PackageVersion, "", "", "", "", true, "");
        return Store.Manage(action, id, PackageVersion, "", "", "", "", false, (string)preview["planHash"]!);
    }

    private static string[] Refs(JsonObject result) => result["pending"]!.AsArray().Select(p => (string)p!["ref"]!).ToArray();

    private static string State(params string[] pending) => pending.Length == 0 ? """{"disabled":[],"schemaVersion":1}"""
        : """{"disabled":[],"pending":[""" + string.Join(",", pending.Select(p => "\"" + p + "\"")) + """],"schemaVersion":2}""";

    [Fact]
    public void Picks_write_canonical_schema_2_and_an_empty_list_writes_exact_schema_1()
    {
        Install(Store.UserRoot);
        var added = Store.AddPending(Valve);
        Assert.Equal(State(Valve), File.ReadAllText(StateFile));
        Assert.True((bool?)added["pending"]![0]!["available"]);
        Assert.Equal(new[] { Valve, Rc }, Refs(Store.AddPending(Rc)));
        Assert.Equal(new[] { Valve, Rc }, Refs(Store.AddPending(Valve)));
        Assert.Equal(State(Valve, Rc), File.ReadAllText(StateFile));
        Assert.Equal(new[] { Rc }, Refs(Store.RemovePending(Valve)));
        Assert.Equal(new[] { Rc }, Refs(Store.ReadPending()));
        Assert.Empty(Refs(Store.ClearPending()));
        Assert.Equal(State(), File.ReadAllText(StateFile));
        Assert.Null(Store.List()["stateError"]);
    }

    [Theory]
    [InlineData("lib:example.components/FB_Unknown"), InlineData("@lib:example.components/FB_Valve2Pos"), InlineData("lib:example.components/FB/Valve")]
    [InlineData("lib:/FB_Valve2Pos"), InlineData("lib:example.components/"), InlineData("lib:example.components/FB\u0001"), InlineData("example.components/FB")]
    [InlineData("lib:tiamcp.basic/FB_Valve2Pos"), InlineData("lib:example.missing/FB_Valve2Pos")]
    public void Add_refuses_malformed_references_and_blocks_that_are_not_installed_cards(string reference)
    {
        Install(Store.UserRoot);
        Assert.Throws<ArgumentException>(() => Store.AddPending(reference));
        Assert.Throws<ArgumentException>(() => Store.AddPending("lib:example.components/" + new string('N', 129)));
        Assert.False(File.Exists(StateFile));
    }

    [Fact]
    public void Picks_from_disabled_libraries_are_kept_and_marked_unavailable()
    {
        Install(Store.UserRoot);
        Write(Path.Combine(Store.UserRoot, "other"), (m, _) => m["id"] = "example.other");
        Manage("disable", "example.other");
        Store.AddPending("lib:example.other/FB_Valve2Pos");
        Store.AddPending(Valve);
        Manage("disable");
        Assert.Equal("""{"disabled":["example.components@1.0.0","example.other@1.0.0"],"pending":["lib:example.other/FB_Valve2Pos",""" + "\""
            + Valve + "\"],\"schemaVersion\":2}", File.ReadAllText(StateFile));
        Assert.All(Store.ReadPending()["pending"]!.AsArray(), p => Assert.False((bool?)p!["available"]));
        Manage("enable");
        Assert.Equal(new bool?[] { false, true }, Store.ReadPending()["pending"]!.AsArray().Select(p => (bool?)p!["available"]).ToArray());
        // Removing a package publishes through PublishOrRemoveLibrary, which drops its switch and keeps the picks.
        Manage("remove", "example.other");
        Assert.Equal(State("lib:example.other/FB_Valve2Pos", Valve), File.ReadAllText(StateFile));
        Assert.False((bool?)Store.ReadPending()["pending"]![0]!["available"]);
    }

    [Fact]
    public void The_pick_list_holds_at_most_sixteen_blocks()
    {
        Install(Store.UserRoot);
        string full = State(Enumerable.Range(1, 16).Select(i => "lib:example.components/N" + i).ToArray());
        File.WriteAllText(StateFile, full);
        Assert.Equal(16, Refs(Store.ReadPending()).Length);
        Assert.Throws<InvalidOperationException>(() => Store.AddPending(Valve));
        Assert.Equal(full, File.ReadAllText(StateFile));
    }

    // The page (ReadPending) and the session state (PendingForSession) follow one rule.
    [Fact]
    public void Pick_is_offered_only_if_an_enabled_version_has_the_block()
    {
        Install(Store.UserRoot);
        Store.AddPending(Valve);
        Store.AddPending(Rc);
        // An upgrade without the PLC document block; both versions stay installed.
        Write(Path.Combine(Store.UserRoot, Id, "2.0.0"), (manifest, library) =>
        {
            manifest["version"] = "2.0.0";
            var types = library["types"]!.AsArray();
            types.Remove(types.Single(type => (string?)type!["id"] == "fb.rc"));
        });
        Check(new[] { Valve, Rc }, null, null);
        Switch("disable", PackageVersion);
        Check(new[] { Valve }, null, "block");
        Switch("disable", "2.0.0");
        Check(Array.Empty<string>(), "library", "library");
        Switch("enable", PackageVersion);
        Check(new[] { Valve, Rc }, null, null);

        void Check(string[] offered, string? valve, string? rc)
        {
            var session = StandardPackageStore.PendingForSession(Store.UserRoot);
            Assert.Equal(offered, (session?["pending"] as JsonArray ?? new JsonArray()).Select(p => (string)p!));
            var page = Store.ReadPending()["pending"]!.AsArray();
            Assert.Equal(offered, page.Where(p => (bool)p!["available"]!).Select(p => (string)p!["ref"]!));
            Assert.Equal(new[] { valve, rc }, page.Select(p => (string?)p!["reason"]));
        }

        void Switch(string action, string version)
        {
            var preview = Store.Manage(action, Id, version, "", "", "", "", true, "");
            Store.Manage(action, Id, version, "", "", "", "", false, (string)preview["planHash"]!);
        }
    }

    [Fact]
    public void Session_state_loads_a_picked_package_once()
    {
        Install(Store.UserRoot);
        Write(Path.Combine(Store.UserRoot, "other"), (m, _) => m["id"] = "example.other");
        // A folder without a package keeps the summary from being remembered; the blocks are remembered all the same.
        Directory.CreateDirectory(Path.Combine(Store.UserRoot, "half", "1.0.0"));
        Store.AddPending(Valve);
        int before = StandardPackageStore.SessionPackageLoads;
        for (int i = 0; i < 5; i++) Assert.NotNull(StandardPackageStore.PendingForSession(Store.UserRoot));
        Store.AddPending(Rc);
        Assert.Equal(2, StandardPackageStore.PendingForSession(Store.UserRoot)!["pending"]!.AsArray().Count);
        Assert.Equal(1, StandardPackageStore.SessionPackageLoads - before);
    }

    // The manifest stays as it was, so only the changed file itself shows that the package is no longer valid.
    [Fact]
    public void Package_file_changed_in_place_withdraws_its_picks_on_both_sides()
    {
        Install(Store.UserRoot);
        Store.AddPending(Valve);
        Assert.NotNull(StandardPackageStore.PendingForSession(Store.UserRoot));
        string library = Path.Combine(Store.UserRoot, Id, PackageVersion, "library.json"), original = File.ReadAllText(library);
        File.WriteAllText(library, original.Replace("FB_Valve2Pos", "FB_ValveOther"));
        Assert.Null(StandardPackageStore.PendingForSession(Store.UserRoot));
        Assert.False((bool?)Store.ReadPending()["pending"]![0]!["available"]);
        File.WriteAllText(library, original);
        Assert.NotNull(StandardPackageStore.PendingForSession(Store.UserRoot));
        Assert.True((bool?)Store.ReadPending()["pending"]![0]!["available"]);
    }

    // The loader refuses a package with a file that its manifest does not list.
    [Fact]
    public void Unlisted_file_withdraws_the_picks_on_both_sides_until_it_is_gone()
    {
        Install(Store.UserRoot);
        Store.AddPending(Valve);
        Assert.NotNull(StandardPackageStore.PendingForSession(Store.UserRoot));
        string extra = Path.Combine(Store.UserRoot, Id, PackageVersion, "desktop.ini");
        File.WriteAllText(extra, "");
        Assert.Null(StandardPackageStore.PendingForSession(Store.UserRoot));
        Assert.Equal("unreadable", (string?)Store.ReadPending()["pending"]![0]!["reason"]);
        File.Delete(extra);
        Assert.NotNull(StandardPackageStore.PendingForSession(Store.UserRoot));
        Assert.True((bool?)Store.ReadPending()["pending"]![0]!["available"]);
        // A manifest that says nothing leaves the place in the store to tell which library it is.
        File.WriteAllText(Path.Combine(Store.UserRoot, Id, PackageVersion, "package.json"), "damaged");
        Assert.Equal("unreadable", (string?)Store.ReadPending()["pending"]![0]!["reason"]);
    }

    [Fact]
    public void Session_state_looks_at_a_package_once_however_many_blocks_are_picked()
    {
        Install(Store.UserRoot);
        var picks = new[] { Valve, Rc, "lib:example.components/FC_External", "lib:example.components/UDT_BasicStatus" };
        foreach (string pick in picks) Store.AddPending(pick);
        Assert.Equal((1, 1), Count(1, picks.Length));
        Assert.Equal((0, 3), Count(3, picks.Length));
        // A refused package is remembered as well, and tried again once something in it changes.
        string extra = Path.Combine(Store.UserRoot, Id, PackageVersion, "extra.txt");
        File.WriteAllText(extra, "");
        Assert.Equal((1, 3), Count(3, 0));
        File.Delete(extra);
        Assert.Equal((1, 2), Count(2, picks.Length));

        (int Loads, int Stamps) Count(int calls, int offered)
        {
            var (loads, stamps) = (StandardPackageStore.SessionPackageLoads, StandardPackageStore.SessionPackageStamps);
            for (int i = 0; i < calls; i++)
                Assert.Equal(offered, (StandardPackageStore.PendingForSession(Store.UserRoot)?["pending"] as JsonArray)?.Count ?? 0);
            return (StandardPackageStore.SessionPackageLoads - loads, StandardPackageStore.SessionPackageStamps - stamps);
        }
    }

    [Fact]
    public void File_in_use_is_tried_again()
    {
        Install(Store.UserRoot);
        Store.AddPending(Valve);
        using (new FileStream(Path.Combine(Store.UserRoot, Id, PackageVersion, "LICENSE"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(StandardPackageStore.PendingForSession(Store.UserRoot));
        Assert.NotNull(StandardPackageStore.PendingForSession(Store.UserRoot));
    }

    public static TheoryData<string> MalformedPickLists => new()
    {
        State(Enumerable.Range(1, 17).Select(i => "lib:example.components/N" + i).ToArray()),
        State(Valve, Valve),
        State("@lib:example.components/FB_Valve2Pos"),
        State("lib:example.components/" + new string('N', 129)),
        """{"disabled":[],"pending":[42],"schemaVersion":2}""",
        """{"disabled":[],"schemaVersion":2}""",
        """{"disabled":[],"pending":[],"schemaVersion":1}""",
        """{"disabled":[],"pending":{},"schemaVersion":2}""",
        """{"disabled":[],"pending":[],"schemaVersion":3,"x":1}""",
    };

    [Theory, MemberData(nameof(MalformedPickLists))]
    public void Malformed_pick_lists_take_the_malformed_path_and_recovery_drops_them(string malformed)
    {
        Install(Store.UserRoot);
        File.WriteAllText(StateFile, malformed);
        Assert.Equal(StateFile, (string?)Store.List()["stateError"]!["path"]);
        var pending = Store.ReadPending();
        Assert.Empty(pending["pending"]!.AsArray());
        Assert.NotNull(pending["stateError"]);
        Assert.Throws<IOException>(() => Store.AddPending(Valve));
        Assert.Throws<IOException>(() => Store.ClearPending());
        Assert.Equal(malformed, File.ReadAllText(StateFile));
        Manage("enable");
        Assert.Equal(State(), File.ReadAllText(StateFile));
    }

    [Fact]
    public void State_files_over_64_KiB_are_malformed_before_parsing()
    {
        Install(Store.UserRoot);
        string state = State(Valve);
        File.WriteAllText(StateFile, state + new string(' ', 64 * 1024 - state.Length));
        Assert.Equal(new[] { Valve }, Refs(Store.ReadPending()));
        byte[] large = Encoding.UTF8.GetBytes(state + new string(' ', 64 * 1024 + 1 - state.Length));
        File.WriteAllBytes(StateFile, large);
        Assert.Contains("65536", (string?)Store.ReadPending()["stateError"]!["message"], StringComparison.Ordinal);
        var preview = Store.Manage("enable", Id, PackageVersion, "", "", "", "", true, "");
        Assert.NotNull(preview["stateError"]);
        Manage("enable");
        Assert.Equal(State(), File.ReadAllText(StateFile));
    }

    [Fact]
    public void Search_and_summary_never_show_a_package_published_after_its_disabled_key()
    {
        Install(Store.UserRoot);
        var packages = WithInstallBetweenReads(() => Store.Search("valve"))["matches"]!.AsArray().Select(m => (string?)m!["package"]);
        Assert.Equal(new[] { Id }, packages.Distinct().ToArray());
        Directory.Delete(Path.Combine(Store.UserRoot, "example.other"), true);
        File.Delete(StateFile);
        Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""",
            WithInstallBetweenReads(() => StandardPackageStore.LibrarySummary(Store.UserRoot)!).ToJsonString());

        // An installer that writes the disabled key and then publishes, run once between the package walk and the state read.
        JsonObject WithInstallBetweenReads(Func<JsonObject> read)
        {
            StandardPackageStore.AfterLibraryWalkForTests.Value = () =>
            {
                StandardPackageStore.AfterLibraryWalkForTests.Value = null;
                File.WriteAllText(StateFile, """{"disabled":["example.other@1.0.0"],"schemaVersion":1}""");
                Write(Path.Combine(Store.UserRoot, "example.other", PackageVersion), (m, _) => m["id"] = "example.other");
            };
            try { return read(); }
            finally { StandardPackageStore.AfterLibraryWalkForTests.Value = null; }
        }
    }

    [Fact]
    public void Search_summary_and_picks_never_show_a_disabled_package_being_removed()
    {
        Install(Store.UserRoot);
        Write(Path.Combine(Store.UserRoot, "example.other", PackageVersion), (m, _) => m["id"] = "example.other");
        Manage("disable", "example.other");
        string disabled = File.ReadAllText(StateFile);
        var packages = WithRemovalBetweenReads(() => Store.Search("valve"))["matches"]!.AsArray().Select(m => (string?)m!["package"]);
        Assert.Equal(new[] { Id }, packages.Distinct().ToArray());
        Reinstall();
        Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""",
            WithRemovalBetweenReads(() => StandardPackageStore.LibrarySummary(Store.UserRoot)!).ToJsonString());
        Reinstall();
        Store.AddPending("lib:example.other/FB_Valve2Pos");
        Assert.False((bool?)WithRemovalBetweenReads(Store.ReadPending)["pending"]![0]!["available"]);

        void Reinstall()
        {
            Write(Path.Combine(Store.UserRoot, "example.other", PackageVersion), (m, _) => m["id"] = "example.other");
            File.WriteAllText(StateFile, disabled);
        }
        // The disabled package is removed (directory, then its key) between the package walk and the second state read.
        JsonObject WithRemovalBetweenReads(Func<JsonObject> read)
        {
            StandardPackageStore.AfterLibraryWalkForTests.Value = () =>
            {
                StandardPackageStore.AfterLibraryWalkForTests.Value = null;
                Manage("remove", "example.other");
            };
            try { return read(); }
            finally { StandardPackageStore.AfterLibraryWalkForTests.Value = null; }
        }
    }

    [Fact]
    public void Summary_computed_while_a_switch_changed_is_not_remembered()
    {
        Install(Store.UserRoot);
        foreach (var id in new[] { "example.othera", "example.otherb" })
            Write(Path.Combine(Store.UserRoot, id, PackageVersion), (m, _) => m["id"] = id);
        Manage("disable", "example.othera");
        // Enable othera and disable otherb during the walk, keeping the stamp (same state length, restored times): as if the
        // change had landed between the first state read and the stamp.
        StandardPackageStore.AfterLibraryWalkForTests.Value = () =>
        {
            StandardPackageStore.AfterLibraryWalkForTests.Value = null;
            var (fileTime, rootTime) = (File.GetLastWriteTimeUtc(StateFile), Directory.GetLastWriteTimeUtc(Store.UserRoot));
            Manage("enable", "example.othera");
            Manage("disable", "example.otherb");
            File.SetLastWriteTimeUtc(StateFile, fileTime);
            Directory.SetLastWriteTimeUtc(Store.UserRoot, rootTime);
        };
        try
        {
            Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""", StandardPackageStore.LibrarySummary(Store.UserRoot)!.ToJsonString());
        }
        finally { StandardPackageStore.AfterLibraryWalkForTests.Value = null; }
        Assert.Equal("""{"enabled":["example.components@1.0.0:6","example.othera@1.0.0:6"]}""",
            StandardPackageStore.LibrarySummary(Store.UserRoot)!.ToJsonString());
    }

    [Fact]
    public void Writers_refuse_a_state_over_64_KiB_and_leave_the_file_unchanged()
    {
        Install(Store.UserRoot);
        // 17 disabled keys of about 4000 characters exceed the cap; 16 stay below it.
        var ids = Enumerable.Range(1, 17).Select(i => "example.long" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture)
            + new string('x', 3990)).ToArray();
        for (int i = 0; i < ids.Length; i++)
        {
            string id = ids[i];
            Write(Path.Combine(Store.UserRoot, "long" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture), PackageVersion),
                (m, _) => m["id"] = id);
        }
        foreach (var id in ids.Take(16)) Manage("disable", id);
        string before = File.ReadAllText(StateFile);
        Assert.InRange(Encoding.UTF8.GetByteCount(before), 60 * 1024, 64 * 1024);
        Assert.Contains("65536", Assert.Throws<IOException>(() => Manage("disable", ids[16])).Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(StateFile));
        Assert.Null(Store.List()["stateError"]);
        Assert.Empty(Directory.EnumerateFiles(Store.UserRoot, ".library-state-*"));
    }

    [Fact]
    public void Concurrent_picks_and_switches_from_two_stores_keep_both_effects()
    {
        Install(Store.UserRoot);
        StandardPackageStore picks = Store, switches = Store;
        var picker = Task.Run(() =>
        {
            for (int i = 0; i < 200; i++)
            {
                Assert.Contains(Valve, Refs(picks.AddPending(Valve)));
                Assert.Contains(Valve, Refs(picks.ReadPending()));
                Assert.DoesNotContain(Valve, Refs(picks.RemovePending(Valve)));
            }
            picks.AddPending(Valve);
        });
        var switcher = Task.Run(() =>
        {
            // Each preview reads the file, so a switch lost to a concurrent pick write shows up as the wrong current state.
            for (int i = 0; i < 200; i++)
                foreach (var (action, before) in new[] { ("disable", true), ("enable", false) })
                {
                    var preview = switches.Manage(action, Id, PackageVersion, "", "", "", "", true, "");
                    Assert.Equal(before, (bool?)preview["enabledForAi"]);
                    switches.Manage(action, Id, PackageVersion, "", "", "", "", false, (string)preview["planHash"]!);
                }
            Manage("disable");
        });
        Task.WaitAll(picker, switcher);
        Assert.Equal("""{"disabled":["example.components@1.0.0"],"pending":[""" + "\"" + Valve + "\"],\"schemaVersion\":2}",
            File.ReadAllText(StateFile));
    }
}
