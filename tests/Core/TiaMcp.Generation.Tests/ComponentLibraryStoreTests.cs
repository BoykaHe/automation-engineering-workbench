using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Logic.Generation;
using Xunit;
using static TiaMcp.Generation.Tests.ComponentLibraryFixture;

namespace TiaMcp.Generation.Tests;

public sealed class ComponentLibraryStoreTests : IDisposable
{
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "component-store", Guid.NewGuid().ToString("N"));
    private StandardPackageStore Store => new(Path.GetDirectoryName(Basic)!, Path.Combine(root, "user"));
    private string Source => Path.Combine(root, "source");
    private string StateFile => Path.Combine(Store.UserRoot, "library-state.json");
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private JsonObject Manage(string action, string? hash = null, string id = Id) => Store.Manage(action, action == "import" ? "" : id,
        action == "import" ? "" : PackageVersion, action == "import" ? Source : "", "", "", "", hash == null, hash ?? "");
    private JsonObject Execute(string action) => Manage(action, (string)Manage(action)["planHash"]!);
    private JsonNode Row(string id = Id) => Store.List()["items"]!.AsArray().Single(r => (string?)r!["id"] == id)!;
    private static JsonNode DocumentType(JsonObject library) => library["types"]!.AsArray().Single(t => (string?)t!["id"] == "fb.rc")!;

    [Fact]
    public void Component_library_with_only_a_library_part_imports_and_lists_enabled()
    {
        Write(Source);
        var preview = Manage("import");
        Assert.False((bool?)preview["executed"]);
        Assert.False(Directory.Exists(Store.UserRoot));
        Assert.True((bool?)Manage("import", (string)preview["planHash"]!)["executed"]);
        var row = Row();
        Assert.Equal("componentLibrary", (string?)row["kind"]);
        Assert.True((bool?)row["enabledForAi"]);
        Assert.Equal("componentLibrary", Store.Load(Id, PackageVersion).Manifest.Kind);
        Assert.Equal((string?)preview["contentHash"], Store.Load(Id, PackageVersion).ContentHash);
        Assert.Equal((string?)row["contentHash"], Store.Load(Id, PackageVersion).ContentHash);
        Assert.Empty(Store.Validate(Id, PackageVersion)["selfChecks"]!.AsArray());
        Assert.False(File.Exists(StateFile));
    }

    [Theory, InlineData("rules"), InlineData("extends"), InlineData("dependsOn"), InlineData("library")]
    public void Component_library_refuses_generation_parts_and_dependencies(string property)
    {
        Write(Source, (m, _) => {
            var reference = new JsonObject { ["package"] = "tiamcp.basic", ["version"] = "^1" };
            if (property == "rules") m["parts"]!["rules"] = new JsonArray();
            else if (property == "library") m["parts"]!.AsObject().Remove("library");
            else m[property] = property == "extends" ? reference : new JsonArray(reference);
        });
        var error = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(Source));
        Assert.Contains(error.Errors, e => e.Rule == "kind");
    }

    [Theory, InlineData("extends"), InlineData("dependsOn")]
    public void Standard_package_cannot_resolve_a_component_library_as_a_dependency(string relation)
    {
        Install(Store.UserRoot);
        Write(Source, (m, l) => {
            m["kind"] = "standardPackage";
            m["id"] = "example.parent";
            l["types"]!.AsArray().Remove(DocumentType(l));
            var reference = new JsonObject { ["package"] = Id, ["version"] = PackageVersion };
            m[relation] = relation == "extends" ? reference : new JsonArray(reference);
        });
        var error = Assert.Throws<GenerationValidationException>(() => Store.Effective(StandardPackageLoader.LoadDirectory(Source)));
        Assert.Contains(error.Errors, e => e.Rule == "kind" && e.Message == "Component libraries are not generation dependencies.");
    }

    [Theory, InlineData("standardPackage", Xml, "kind"), InlineData("componentLibrary", "LICENSE", "extension")]
    [InlineData("componentLibrary", "block.txt", "extension"), InlineData("componentLibrary", null, "required")]
    public void PlcDocument_is_component_library_only_and_checks_extensions(string kind, string? file, string rule)
    {
        Write(Source, (m, l) => {
            m["kind"] = kind;
            var impl = DocumentType(l)["implementations"]![0]!.AsObject();
            if (file == null) impl.Remove("files");
            else
            {
                if (file == "block.txt") File.Copy(Path.Combine(Source, Xml), Path.Combine(Source, file));
                impl["files"] = new JsonArray(file);
            }
        });
        var error = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(Source));
        Assert.Contains(error.Errors, e => e.Rule == rule && e.Path.Contains("implementations", StringComparison.Ordinal));
    }

    [Fact]
    public void Enable_and_disable_preview_then_execute_and_persist()
    {
        Install(Store.UserRoot);
        string content = Store.Load(Id, PackageVersion).ContentHash;
        var preview = Manage("disable");
        Assert.False((bool?)preview["executed"]);
        Assert.True((bool?)preview["enabledForAi"]);
        Assert.False(File.Exists(StateFile));
        Assert.Throws<ArgumentException>(() => Manage("disable", "stale"));
        Assert.False(File.Exists(StateFile));
        Assert.False((bool?)Manage("disable", (string)preview["planHash"]!)["enabledForAi"]);
        Assert.Equal("""{"disabled":["example.components@1.0.0"],"schemaVersion":1}""", File.ReadAllText(StateFile));
        Assert.False((bool?)Row()["enabledForAi"]);
        Assert.Throws<ArgumentException>(() => Manage("disable", (string)preview["planHash"]!));
        Assert.True((bool?)Execute("enable")["enabledForAi"]);
        Assert.True((bool?)Row()["enabledForAi"]);
        Assert.Equal(content, Store.Load(Id, PackageVersion).ContentHash);
        Assert.Contains("Only component libraries have an AI switch.", Assert.Throws<ArgumentException>(() => Manage("enable", id: "tiamcp.basic")).Message);
    }

    [Fact]
    public void Remove_deletes_the_switch_entry()
    {
        Install(Store.UserRoot);
        Execute("disable");
        Assert.True((bool?)Execute("remove")["executed"]);
        Assert.Empty(JsonNode.Parse(File.ReadAllBytes(StateFile))!["disabled"]!.AsArray());
        Install(Store.UserRoot);
        Assert.True((bool?)Row()["enabledForAi"]);
    }

    [Fact]
    public void Reimport_after_manual_deletion_enables_only_the_reinstalled_library()
    {
        Write(Source);
        Execute("import");
        Write(Path.Combine(Store.UserRoot, "other"), (m, _) => m["id"] = "example.other");
        Manage("disable", (string)Manage("disable", id: "example.other")["planHash"]!, "example.other");
        Execute("disable");
        Directory.Delete(Path.Combine(Store.UserRoot, Id, PackageVersion), true);
        string disabled = File.ReadAllText(StateFile);
        var preview = Manage("import");
        Assert.Equal(disabled, File.ReadAllText(StateFile));
        Assert.True((bool?)Manage("import", (string)preview["planHash"]!)["executed"]);
        Assert.True((bool?)Row()["enabledForAi"]);
        Assert.False((bool?)Row("example.other")["enabledForAi"]);
    }

    [Theory, InlineData("copy"), InlineData("fork")]
    public void Copy_or_fork_to_a_deleted_library_enables_only_the_new_identity(string action)
    {
        Install(Store.UserRoot);
        const string newId = "example.copy", newVersion = "2.0.0";
        string target = Path.Combine(Store.UserRoot, newId, newVersion);
        Write(target, (m, _) => { m["id"] = newId; m["version"] = newVersion; });
        Execute("disable");
        var disable = Store.Manage("disable", newId, newVersion, "", "", "", "", true, "");
        Store.Manage("disable", newId, newVersion, "", "", "", "", false, (string)disable["planHash"]!);
        Directory.Delete(target, true);
        string disabled = File.ReadAllText(StateFile);

        var preview = Store.Manage(action, Id, PackageVersion, "", "", newId, newVersion, true, "");
        Assert.False((bool?)preview["executed"]);
        Assert.False(Directory.Exists(target));
        Assert.Equal(disabled, File.ReadAllText(StateFile));
        var applied = Store.Manage(action, Id, PackageVersion, "", "", newId, newVersion, false, (string)preview["planHash"]!);
        Assert.True((bool?)applied["executed"]);
        Assert.True((bool?)Row(newId)["enabledForAi"]);
        Assert.Equal(newVersion, (string?)Row(newId)["version"]);
        Assert.False((bool?)Row()["enabledForAi"]);
    }

    [Fact]
    public void Import_leaves_existing_state_untouched_when_the_library_has_no_entry()
    {
        Write(Source);
        Write(Path.Combine(Store.UserRoot, "other"), (m, _) => m["id"] = "example.other");
        Manage("disable", (string)Manage("disable", id: "example.other")["planHash"]!, "example.other");
        File.SetLastWriteTimeUtc(StateFile, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var timestamp = File.GetLastWriteTimeUtc(StateFile);
        Execute("import");
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(StateFile));
        Assert.True((bool?)Row()["enabledForAi"]);
        Assert.False((bool?)Row("example.other")["enabledForAi"]);
    }

    [Fact]
    public void Empty_user_root_creates_no_files_and_lists_unchanged()
    {
        var result = Store.List();
        Assert.Equal(RepositoryOnlyList(Store).ToJsonString(), result.ToJsonString());
        Assert.All(result["items"]!.AsArray(), row => Assert.Equal(
            new[] { "id", "version", "contentHash", "manifest", "source", "readOnly", "path", "valid" }, row!.AsObject().Select(p => p.Key)));
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Fact]
    public void Invalid_user_package_is_listed_invalid_and_does_not_block_others()
    {
        string first = Path.Combine(Store.UserRoot, "a"), duplicate = Path.Combine(Store.UserRoot, "b"), broken = Path.Combine(Store.UserRoot, "c");
        Write(first); Write(duplicate); Write(broken, (m, _) => m["id"] = "example.broken");
        File.AppendAllText(Path.Combine(broken, Xml), " ");
        string unreadable = Path.Combine(Store.UserRoot, "d");
        Write(unreadable, (m, _) => m["id"] = "example.unreadable");
        using var locked = File.Open(Path.Combine(unreadable, Xml), FileMode.Open, FileAccess.Read, FileShare.None);
        var list = Store.List()["items"]!.AsArray();
        Assert.Equal(first, (string?)Row()["path"]);
        Assert.Equal(3, list.Count(r => (bool?)r!["valid"] == false));
        foreach (var (path, rule) in new[] { (broken, "file-hash"), (duplicate, "duplicate-id"), (unreadable, "io") })
        {
            var row = list.Single(r => (string?)r!["path"] == path)!;
            Assert.Equal("user", (string?)row["source"]);
            Assert.Equal("Delete this directory manually; it is not loaded.", (string?)row["message"]);
            Assert.Contains(row["errors"]!.AsArray(), e => (string?)e!["rule"] == rule);
        }
        Assert.Equal("tiamcp.basic", (string?)Store.Describe("tiamcp.basic", PackageVersion)["id"]);
        Assert.Contains("not installed", Assert.Throws<ArgumentException>(() => Store.Load("example.broken", PackageVersion)).Message);
    }

    [Fact]
    public void User_package_with_1025_files_is_invalid_without_blocking_the_repository()
    {
        string directory = Path.Combine(Store.UserRoot, Id, PackageVersion);
        Write(directory);
        for (int i = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length; i < 1025; i++)
            File.WriteAllBytes(Path.Combine(directory, $"padding-{i}"), Array.Empty<byte>());
        var row = Store.List()["items"]!.AsArray().Single(r => (string?)r!["path"] == directory)!;
        Assert.False((bool?)row["valid"]);
        Assert.Equal("file-count", (string?)row["errors"]![0]!["rule"]);
        Assert.Equal("tiamcp.basic", (string?)Store.Describe("tiamcp.basic", PackageVersion)["id"]);
        var repository = new StandardPackageStore(directory, Path.Combine(root, "empty"));
        Assert.Contains(Assert.Throws<GenerationValidationException>(() => repository.List()).Errors, e => e.Rule == "file-count");
    }

    [Theory, InlineData(false, "Too many package directories."), InlineData(true, "Too many installed packages.")]
    public void Store_limits_still_refuse_inventory(bool packages, string message)
    {
        for (int i = 0; i < 257; i++)
        {
            string parent = packages ? Path.Combine(Store.UserRoot, $"group-{i / 128}") : Store.UserRoot;
            var directory = Directory.CreateDirectory(Path.Combine(parent, $"item-{i}"));
            if (packages) File.WriteAllText(Path.Combine(directory.FullName, "package.json"), "{}");
        }
        Assert.Equal(message, Assert.Throws<ArgumentException>(() => Store.List()).Message);
    }

    private static void CreateDirectoryLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "/d", "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, target);
    }

    [Fact]
    public void User_package_directory_that_is_a_link_is_listed_invalid_and_not_followed()
    {
        Write(Source);
        Directory.CreateDirectory(Store.UserRoot);
        string link = Path.Combine(Store.UserRoot, "linked");
        CreateDirectoryLink(link, Source);
        try
        {
            var row = Store.List()["items"]!.AsArray().Single(r => (string?)r!["path"] == link)!;
            Assert.False((bool?)row["valid"]);
            Assert.Equal("link", (string?)row["errors"]![0]!["rule"]);
            Assert.Contains("not installed", Assert.Throws<ArgumentException>(() => Store.Load(Id, PackageVersion)).Message);
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Linked_user_root_refuses_inventory()
    {
        Install(Source);
        string link = Store.UserRoot;
        CreateDirectoryLink(link, Source);
        try
        {
            var error = Assert.Throws<ArgumentException>("path", () => Store.List());
            Assert.Contains("reparse", error.Message);
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void User_root_that_cannot_be_enumerated_refuses_inventory()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Store.UserRoot, "ordinary file");
        Assert.ThrowsAny<IOException>(() => Store.List());
    }

    [Theory, InlineData("bad"), InlineData("{}"), InlineData("""{"schemaVersion":1,"disabled":[42]}""")]
    public void Malformed_state_file_reports_stateError_and_disables_all_component_libraries(string malformed)
    {
        Install(Store.UserRoot);
        Write(Path.Combine(Store.UserRoot, "other"), (m, _) => m["id"] = "example.other");
        var old = Manage("disable");
        File.WriteAllText(StateFile, malformed);
        Assert.Equal(StateFile, (string?)Store.List()["stateError"]!["path"]);
        Assert.False((bool?)Row()["enabledForAi"]);
        Assert.False((bool?)Row("example.other")["enabledForAi"]);
        var preview = Manage("enable");
        Assert.False((bool?)preview["enabledForAi"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)preview["stateError"]!["message"]));
        Assert.Throws<ArgumentException>(() => Manage("disable", (string)old["planHash"]!));
        Assert.Equal(malformed, File.ReadAllText(StateFile));
        File.WriteAllText(StateFile, malformed + "!");
        Assert.Throws<ArgumentException>(() => Manage("enable", (string)preview["planHash"]!));
        Execute("enable");
        Assert.Null(Store.List()["stateError"]);
        Assert.True((bool?)Row()["enabledForAi"]);
        Assert.False((bool?)Row("example.other")["enabledForAi"]);
    }

    [Theory, InlineData("import"), InlineData("extract"), InlineData("remove")]
    public void Malformed_state_blocks_library_publication_or_removal_without_losing_package_or_picks(string action)
    {
        Install(Store.UserRoot);
        string installedHash = Store.Load(Id, PackageVersion).ContentHash;
        Store.AddPending("lib:example.components/FB_Valve2Pos");
        string valid = File.ReadAllText(StateFile);
        File.WriteAllText(StateFile, valid + "!");
        byte[] damaged = File.ReadAllBytes(StateFile);
        const string incoming = "example.incoming";
        if (action == "import") Write(Source, (manifest, _) => manifest["id"] = incoming);
        if (action == "extract")
        {
            Directory.CreateDirectory(Source);
            File.WriteAllText(Path.Combine(Source, "FC_Copy.scl"), "FUNCTION \"FC_Copy\" : Void\nVERSION : 0.1\nVAR_INPUT\n    Value : Int;\n" +
                "END_VAR\nVAR_OUTPUT\n    Result : Int;\nEND_VAR\nBEGIN\n    #Result := #Value;\nEND_FUNCTION\n");
        }
        JsonObject Run(string? hash = null) => action == "extract"
            ? Store.Extract(Source, new[] { "FC_Copy" }, incoming, PackageVersion, "21", hash == null, hash ?? "")
            : Manage(action, hash);

        var preview = Run();
        Assert.False((bool?)preview["executed"]);
        Assert.Equal(damaged, File.ReadAllBytes(StateFile));
        string message = (string)Store.List()["stateError"]!["message"]!;
        Assert.Equal(message, Assert.Throws<IOException>(() => Run((string)preview["planHash"]!)).Message);
        Assert.Equal(damaged, File.ReadAllBytes(StateFile));
        Assert.Equal(installedHash, Store.Load(Id, PackageVersion).ContentHash);
        Assert.False(Directory.Exists(Path.Combine(Store.UserRoot, incoming)));
        File.WriteAllText(StateFile, valid);
        Assert.Equal("lib:example.components/FB_Valve2Pos", (string?)Assert.Single(Store.ReadPending()["pending"]!.AsArray())!["ref"]);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void State_directory_or_junction_disables_libraries_and_refuses_switches(bool junction)
    {
        Install(Store.UserRoot);
        Write(Path.Combine(Store.UserRoot, "other"), (m, _) => m["id"] = "example.other");
        string enableHash = (string)Manage("enable")["planHash"]!, disableHash = (string)Manage("disable")["planHash"]!;
        Write(Source, (m, _) => m["id"] = "example.incoming");
        string linkTarget = Path.Combine(root, "junction-target");
        if (junction) CreateDirectoryLink(StateFile, Directory.CreateDirectory(linkTarget).FullName);
        else Directory.CreateDirectory(StateFile);
        try
        {
            var error = Store.List()["stateError"];
            Assert.Equal(StateFile, (string?)error?["path"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)error?["message"]));
            Assert.False((bool?)Row()["enabledForAi"]);
            Assert.False((bool?)Row("example.other")["enabledForAi"]);
            foreach (var (action, hash) in new[] { ("enable", enableHash), ("disable", disableHash) })
            {
                Assert.Throws<IOException>(() => Manage(action));
                Assert.Throws<IOException>(() => Manage(action, hash));
            }
            var preview = Manage("import");
            Assert.False((bool?)preview["executed"]);
            Assert.Throws<IOException>(() => Manage("import", (string)preview["planHash"]!));
            Assert.False(Directory.Exists(Path.Combine(Store.UserRoot, "example.incoming")));
            Assert.DoesNotContain(Store.List()["items"]!.AsArray(), row => (string?)row!["id"] == "example.incoming");
            Assert.True(Directory.Exists(StateFile));
            if (junction) Assert.Empty(Directory.GetFileSystemEntries(linkTarget));
        }
        finally { Directory.Delete(StateFile); }
    }

    [Fact]
    public void Safe_probes_a_child_of_a_regular_file_as_absent()
    {
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "ordinary-file");
        File.WriteAllText(file, "unchanged");
        StandardPackageStore.Safe(Path.Combine(file, "child"));
        Assert.Equal("unchanged", File.ReadAllText(file));
    }

    [Fact]
    public void Component_libraries_refuse_bundled_global_libraries()
    {
        Write(Source, (_, library) => {
            var reference = library["libraries"]![0]!;
            reference["provision"] = "bundled";
            // Keep every file reference valid so the test isolates the provision rule.
            foreach (var release in reference["fileNames"]!.AsObject().Select(p => p.Key).ToArray())
                reference["fileNames"]![release] = "LICENSE";
        });
        var errors = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(Source)).Errors;
        Assert.Contains(errors, e => e.Rule == "kind" && e.Path == "/parts/library/libraries/provision");
    }

    [Theory, InlineData("DB"), InlineData("tagTable"), InlineData("device"), InlineData("deviceItem")]
    public void Component_library_types_are_FB_FC_or_UDT_only(string kind)
    {
        Write(Source, (_, l) => DocumentType(l)["kind"] = kind);
        var error = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(Source));
        Assert.Contains(error.Errors, e => e.Rule == "kind" && e.Path.Contains("/types", StringComparison.Ordinal));
    }

    [Fact]
    public void S7dcl_sibling_s7res_is_accepted_in_files()
    {
        Write(Source, (_, l) => {
            foreach (var file in new[] { "FB_LadStart.s7dcl", "FB_LadStart.s7res" })
                File.Copy(Path.Combine(Repository, "content", "reference", "tool-examples", "languages", file), Path.Combine(Source, file));
            DocumentType(l)["implementations"]![0]!["files"] = new JsonArray("FB_LadStart.s7dcl");
        });
        var package = StandardPackageLoader.LoadDirectory(Source);
        Assert.Contains("FB_LadStart.s7res", package.FileNames);
    }

    [Fact]
    public void Machine_and_effective_planning_refuse_component_libraries()
    {
        Install(Store.UserRoot);
        var package = Store.Load(Id, PackageVersion);
        Assert.Same(package, Store.Effective(package));
        var error = Assert.Throws<GenerationValidationException>(() => Store.Machine("validate", Id, PackageVersion, "{}", "", "", "json", true, ""));
        Assert.Contains(error.Errors, e => e.Path == "/standard/package" && e.Rule == "kind");
        var planning = Assert.Throws<GenerationValidationException>(() => Store.GenerationPackage(Id, PackageVersion));
        Assert.Equal(error.Message, planning.Message);
        var description = Store.Describe(Id, PackageVersion);
        Assert.False(description.ContainsKey("cpuSelection"));
        Assert.False(description.ContainsKey("deviceTypes"));
    }

    [Fact]
    public void Repository_component_library_refuses_inventory()
    {
        Write(Source);
        var error = Assert.Throws<GenerationValidationException>(() => new StandardPackageStore(Source, Store.UserRoot).List());
        Assert.Contains(error.Errors, e => e.Rule == "kind");
    }

    [Fact]
    public void Component_library_at_the_user_root_refuses_inventory()
    {
        Write(Store.UserRoot);
        var error = Assert.Throws<GenerationValidationException>(() => Store.List());
        Assert.Contains(error.Errors, e => e.Path == "/kind" && e.Rule == "kind");
        var loadError = Assert.Throws<GenerationValidationException>(() => Store.Load(Id, PackageVersion));
        Assert.Equal(error.Message, loadError.Message);
    }

    [Fact]
    public void Invalid_package_at_the_user_root_propagates_its_validation_error()
    {
        Write(Store.UserRoot);
        File.AppendAllText(Path.Combine(Store.UserRoot, Xml), " ");
        var error = Assert.Throws<GenerationValidationException>(() => Store.List());
        Assert.Contains(error.Errors, e => e.Rule == "file-hash");
    }

    [Fact]
    public void Repository_identity_at_the_user_root_propagates_the_duplicate_error()
    {
        var store = Store;
        using var archive = new MemoryStream();
        store.Load("tiamcp.basic", PackageVersion).WriteCanonicalZip(archive);
        archive.Position = 0;
        System.IO.Compression.ZipFile.ExtractToDirectory(archive, store.UserRoot);
        var error = Assert.Throws<GenerationValidationException>(() => store.List());
        Assert.Contains(error.Errors, e => e.Path == "/id" && e.Rule == "duplicate-id");
    }

    [Fact]
    public void Repository_component_library_under_id_and_version_refuses_inventory()
    {
        Install(Source);
        var store = new StandardPackageStore(Source, Store.UserRoot);
        Assert.Contains(Assert.Throws<GenerationValidationException>(() => store.List()).Errors, e => e.Rule == "kind");
    }
}
