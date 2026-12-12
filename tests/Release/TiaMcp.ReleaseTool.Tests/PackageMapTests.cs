using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class PackageMapTests
{
    private static string Root => StaticCheckVectorTests.Root;
    private const string PinnedPaths = "tests/Release/TiaMcp.ReleaseTool.Tests/Vectors/PackageMap/mapped-package-paths.txt";

    private static string Map(params (string Source, string Package)[] rows) =>
        new JsonObject
        {
            ["schemaVersion"] = 1,
            ["rows"] = new JsonArray(rows.Select(row => (JsonNode)new JsonObject { ["source"] = row.Source, ["package"] = row.Package }).ToArray())
        }.ToJsonString();

    [Theory]
    [InlineData("content/templates/", "templates/", "content/templates/x/", "other/")]
    [InlineData("content/a/", "templates/", "content/b/", "templates/")]
    [InlineData("content/a/", "templates/", "content/b/", "templates/sub/")]
    [InlineData("content/a/", "a/", "a/b/", "b/")]
    [InlineData("content/a/", "content/a/", "content/b/", "b/")]
    [InlineData("content/a", "a/", "content/b/", "b/")]
    [InlineData("content/../a/", "a/", "content/b/", "b/")]
    public void Parser_refuses_overlapping_self_or_malformed_rows(string source1, string package1, string source2, string package2)
    {
        Assert.Throws<ReleaseException>(() => PackageMap.Parse(Map((source1, package1), (source2, package2))));
    }

    [Fact]
    public void Parser_refuses_other_schemas_and_empty_maps()
    {
        Assert.Throws<ReleaseException>(() => PackageMap.Parse("{\"schemaVersion\":2,\"rows\":[{\"source\":\"content/a/\",\"package\":\"a/\"}]}"));
        Assert.Throws<ReleaseException>(() => PackageMap.Parse("{\"schemaVersion\":1,\"rows\":[]}"));
        Assert.Throws<ReleaseException>(() => PackageMap.Parse("{\"schemaVersion\":1,\"rows\":[{\"source\":\"content/a/\",\"package\":\"a/\",\"x\":1}]}"));
    }

    [Fact]
    public void Map_translates_both_ways_on_folder_boundaries_only()
    {
        var map = PackageMap.Parse(Map(("content/templates/", "templates/"), ("content/hooks/", "hooks/")));
        Assert.Equal("templates/hmi/a.json", map.ToPackage("content/templates/hmi/a.json"));
        Assert.Equal("templates", map.ToPackage("content/templates"));
        Assert.Equal("content/templatesX/a", map.ToPackage("content/templatesX/a"));
        Assert.Equal("docs/templates/a.md", map.ToPackage("docs/templates/a.md"));
        Assert.Equal("content/hooks/hooks.json", map.ToSource("hooks/hooks.json"));
        Assert.Equal("content/templates", map.ToSource("templates"));
        Assert.Equal("content/templates/", map.ToSource("templates/"));
        Assert.Equal("hooksX/a", map.ToSource("hooksX/a"));
    }

    [Fact]
    public void Tracked_set_refuses_empty_rows_and_files_at_mapped_package_paths()
    {
        var map = PackageMap.Parse(Map(("content/templates/", "templates/"), ("content/hooks/", "hooks/")));
        Assert.Empty(map.Errors(["content/templates/a.md", "content/hooks/hooks.json", "docs/templates/b.md"]));
        Assert.Contains(map.Errors(["content/templates/a.md"]), error => error.Contains("content/hooks/", StringComparison.Ordinal));
        var stray = map.Errors(["content/templates/a.md", "content/hooks/hooks.json", "templates/a.md"]);
        Assert.Contains("templates/a.md", Assert.Single(stray), StringComparison.Ordinal);
        Assert.Throws<ReleaseException>(() => map.Require(["content/templates/a.md", "content/hooks/hooks.json", "hooks/x.json"]));
    }

    [Fact]
    public void Real_tree_maps_its_delivered_files_to_the_pinned_package_paths()
    {
        Assert.True(PackageMap.IsDevelopmentRoot(Root));
        var map = PackageMap.Load(Root);
        Assert.Equal(new[] { ("content/templates/", "templates/"), ("content/hooks/", "hooks/"), ("content/plugin/", "plugin/"),
            ("content/reference/", "reference/"), ("content/scripts/ecosystem/", "scripts/ecosystem/"),
            ("content/scripts/operations/", "scripts/operations/") }, map.Rows);
        var tracked = Repository.GitFiles(Root);
        Assert.Empty(map.Errors(tracked));
        var rules = DeliveryRules.Load(Root);
        var packaged = tracked.Select(map.ToPackage).ToArray();
        Assert.Equal(packaged.Length, packaged.Distinct(StringComparer.Ordinal).Count());
        foreach (var file in tracked.Where(file => !file.StartsWith("content/", StringComparison.Ordinal)))
            Assert.Equal(file, map.ToPackage(file));
        var mapped = packaged.Where(path => map.Rows.Any(row => path.StartsWith(row.Package, StringComparison.Ordinal)) && rules.Delivered(path))
            .Order(StringComparer.Ordinal).ToArray();
        var pinned = File.ReadAllLines(Path.Combine(Root, PinnedPaths)).Where(line => line.Length > 0).ToArray();
        Assert.Equal(pinned, mapped);
        // The stage copy uses the same mapping: every pinned path is staged from its content/ source.
        var contents = ReleaseCommands.Contents(Root, tracked, rules.Delivered);
        foreach (var path in pinned)
            Assert.Equal(Path.Combine(Root, map.ToSource(path).Replace('/', Path.DirectorySeparatorChar)), contents[path]);
    }

    [Fact]
    public void Package_map_marks_only_a_checkout_and_is_never_delivered()
    {
        var rules = DeliveryRules.Load(Root);
        Assert.False(rules.Delivered(PackageMap.MapPath));
        Assert.False(rules.Resource(PackageMap.MapPath));
        var contents = ReleaseCommands.Contents(Root, Repository.GitFiles(Root), rules.Delivered);
        Assert.DoesNotContain(contents.Keys, path => path.EndsWith("package-map.json", StringComparison.Ordinal));
        // BundleLayout uses the same file as its development marker, never the solution file that older packages shipped.
        var layout = Repository.ReadSource(Path.Combine(Root, BundleLayoutChecks.Source));
        var marker = Regex.Match(layout, @"public static bool IsDevelopmentRoot\(string root\)\s*\{[^}]*Path\.Combine\(root, ((?:""[^""]+"",?\s*)+)\)");
        Assert.True(marker.Success);
        Assert.Equal(PackageMap.MapPath, string.Join("/", Regex.Matches(marker.Groups[1].Value, "\"([^\"]+)\"").Select(match => match.Groups[1].Value)));
        Assert.DoesNotContain("slnx", marker.Value, StringComparison.Ordinal);
        using var tree = new StaticTree();
        tree.Write("TiaPortalOpenness.slnx", "<Solution />");
        Assert.Same(PackageMap.Identity, PackageMap.Load(tree.Root));
    }

    [Fact]
    public void Plugin_manifest_paths_resolve_inside_the_staged_package()
    {
        var map = PackageMap.Load(Root);
        var rules = DeliveryRules.Load(Root);
        Assert.Empty(RepositoryChecks.PluginPathErrors(Root, rules, map));
        using var tree = new StaticTree();
        tree.Write(PackageMap.MapPath, Map(("content/hooks/", "hooks/"), ("content/plugin/", "plugin/")));
        tree.Copy(".claude-plugin/plugin.json"); tree.Copy(".claude-plugin/marketplace.json");
        tree.Write("content/hooks/hooks.json", File.ReadAllText(Path.Combine(Root, "content/hooks/hooks.json")));
        tree.Write("content/plugin/skill/SKILL.md", "fixture");
        var treeMap = PackageMap.Load(tree.Root);
        Assert.Empty(RepositoryChecks.PluginPathErrors(tree.Root, rules, treeMap));
        var plugin = Path.Combine(tree.Root, ".claude-plugin/plugin.json");
        string original = File.ReadAllText(plugin);
        foreach (var wrong in new[] { "./content/plugin", "./missing", "./docs/../plugin", "./eng" })
        {
            var node = JsonNode.Parse(original)!;
            node["skills"] = wrong;
            File.WriteAllText(plugin, node.ToJsonString());
            Assert.Contains(RepositoryChecks.PluginPathErrors(tree.Root, rules, treeMap), error => error.Contains("skills", StringComparison.Ordinal));
        }
        File.WriteAllText(plugin, original.Replace("/runtime/tools/TiaMcp.PluginLauncher.exe", "/tools/TiaMcp.PluginLauncher.exe", StringComparison.Ordinal));
        Assert.Contains(RepositoryChecks.PluginPathErrors(tree.Root, rules, treeMap), error => error.Contains("mcpServers", StringComparison.Ordinal));
        File.WriteAllText(plugin, original);
        var hooks = Path.Combine(tree.Root, "content/hooks/hooks.json");
        File.WriteAllText(hooks, File.ReadAllText(hooks).Replace("/runtime/tools/TiaMcp.WriteGuard.exe", "/content/hooks/guard.exe", StringComparison.Ordinal));
        Assert.Contains(RepositoryChecks.PluginPathErrors(tree.Root, rules, treeMap), error => error.Contains("hooks.json command", StringComparison.Ordinal));
        var marketplace = Path.Combine(tree.Root, ".claude-plugin/marketplace.json");
        File.WriteAllText(marketplace, File.ReadAllText(marketplace).Replace("\"source\": \"./\"", "\"source\": \"./content\"", StringComparison.Ordinal));
        Assert.Contains(RepositoryChecks.PluginPathErrors(tree.Root, rules, treeMap), error => error.Contains("marketplace.json", StringComparison.Ordinal));
    }

    [Fact]
    public void Bundle_layout_content_folders_equal_the_map_rows()
    {
        var source = Repository.ReadSource(Path.Combine(Root, BundleLayoutChecks.Source));
        var literal = Regex.Match(source, @"private static readonly string\[\] ContentFolders = \{([^}]*)\};");
        Assert.True(literal.Success);
        var folders = Regex.Matches(literal.Groups[1].Value, "\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
        var map = PackageMap.Load(Root);
        Assert.Equal(map.Rows.Select(row => row.Package.TrimEnd('/')), folders);
        Assert.All(map.Rows, row => Assert.Equal("content/" + row.Package, row.Source));
    }

    [Fact]
    public void Plugin_skills_and_hooks_resolve_through_the_map()
    {
        var map = PackageMap.Load(Root);
        var plugin = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, ".claude-plugin/plugin.json")))!;
        var skills = plugin["skills"]!.GetValue<string>();
        Assert.StartsWith("./", skills, StringComparison.Ordinal);
        var skillFolder = Path.Combine(Root, map.ToSource(skills[2..]));
        Assert.True(File.Exists(Path.Combine(skillFolder, "skill", "SKILL.md")), skillFolder);
        Assert.True(File.Exists(Path.Combine(Root, map.ToSource("hooks/hooks.json"))));
        Assert.False(Directory.Exists(Path.Combine(Root, skills[2..])));
        Assert.False(Directory.Exists(Path.Combine(Root, "hooks")));
    }

    [Fact]
    public void Development_contents_stage_content_files_at_package_paths_and_refuse_stray_root_copies()
    {
        using var tree = new StaticTree();
        tree.Write("TiaPortalOpenness.slnx", "<Solution />");
        tree.Write(PackageMap.MapPath, Map(("content/templates/", "templates/")));
        string[] files = ["content/templates/README.md", "README.md", "src/a.cs"];
        foreach (var path in files) tree.Write(path, path);
        var contents = ReleaseCommands.Contents(tree.Root, files, path => path is "templates/README.md" or "README.md");
        Assert.Equal(new[] { "README.md", "templates/README.md" }, contents.Keys);
        Assert.Equal(Path.Combine(tree.Root, "content", "templates", "README.md"), contents["templates/README.md"]);
        tree.Write("templates/README.md", "stray");
        Assert.Throws<ReleaseException>(() => ReleaseCommands.Contents(tree.Root, [.. files, "templates/README.md"], _ => true));
    }

    [Fact]
    public void Content_documents_resolve_links_from_their_package_location()
    {
        using var tree = new StaticTree();
        tree.Write(PackageMap.MapPath, Map(("content/templates/", "templates/")));
        tree.Write("docs/guide.md", "# Guide\n\n## Part\n");
        var readme = tree.Write("content/templates/README.md", "fixture");
        tree.Write("content/templates/plc/README.md", "# Plc\n");
        var developer = tree.Write("docs/standards/x.md", "fixture");
        var map = PackageMap.Load(tree.Root);
        // Only shipped documents (here templates/ and docs/guide.md) are read in package space.
        Func<string, bool> delivered = path => path.StartsWith("templates/", StringComparison.Ordinal) || path == "docs/guide.md";
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, readme, "../docs/guide.md", map, delivered));
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, readme, "plc/README.md", map, delivered));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, readme, "plc/missing.md", map, delivered));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, readme, "../../docs/guide.md", map, delivered));
        // A document that is not shipped links by checkout path: a package-space link fails there.
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, developer, "../../templates/plc/README.md", map, delivered));
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, developer, "../../content/templates/plc/README.md", map, delivered));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, developer, "../../content/templates/missing.md", map, delivered));
        // Archived documents keep the links of the layout they were written for.
        var archived = tree.Write("docs/archive/old.md", "fixture");
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, archived, "../../templates/plc/README.md", map, delivered));
        Func<string, string> locate = file => RepositoryChecks.ResolveLink(tree.Root, readme, file, map, delivered).File;
        Assert.Null(DocumentationLinks.AnchorError(readme, "../docs/guide.md#part", locate));
        Assert.NotNull(DocumentationLinks.AnchorError(readme, "../docs/guide.md#missing", locate));
        // A package keeps no map: the same document reads as a package path there.
        Assert.Same(PackageMap.Identity, PackageMap.Load(Path.Combine(tree.Root, "docs")));
    }

    [Fact]
    public void Archived_documents_follow_the_moved_developer_scripts_and_version_source()
    {
        using var tree = new StaticTree();
        tree.Write(PackageMap.MapPath, Map(("content/templates/", "templates/")));
        tree.Write("eng/scripts/checks/Test-Example.py", "fixture");
        tree.Write("eng/scripts/README.md", "fixture");
        tree.Write("eng/msbuild/Version.props", "<Project />");
        var archived = tree.Write("docs/archive/development/old.md", "fixture");
        var developer = tree.Write("docs/standards/x.md", "fixture");
        var map = PackageMap.Load(tree.Root);
        Func<string, bool> delivered = _ => false;
        foreach (var link in new[] { "../../../scripts/checks/Test-Example.py", "../../../scripts/checks", "../../../scripts/README.md",
                     "../../../Version.props" })
            Assert.Null(RepositoryChecks.LocalTarget(tree.Root, archived, link, map, delivered));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, archived, "../../../scripts/checks/Missing.py", map, delivered));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, archived, "../../../scripts/ecosystem/bridge.py", map, delivered));
        // Current documents link by today's checkout path only.
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, developer, "../../scripts/checks/Test-Example.py", map, delivered));
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, developer, "../../eng/scripts/checks/Test-Example.py", map, delivered));
    }

    [Fact]
    public void Archived_documents_follow_the_source_folders_moved_under_core_channels_and_tooling()
    {
        using var tree = new StaticTree();
        tree.Write(PackageMap.MapPath, Map(("content/templates/", "templates/")));
        foreach (var path in new[] { "src/Core/Logic/V4/Error.cs", "src/Core/Shared/LocalProcess.cs", "src/Channels/WorkerChannel/ChannelClient.cs",
                     "src/Channels/OnlineChannels/S7LiveReader.cs", "src/Tooling/Updater/Updater.cs", "src/Tooling/PluginLauncher/Program.cs",
                     "src/Tooling/WriteGuard/Program.cs" })
            tree.Write(path, "fixture");
        var archived = tree.Write("docs/archive/development/old.md", "fixture");
        var developer = tree.Write("docs/standards/x.md", "fixture");
        var map = PackageMap.Load(tree.Root);
        Func<string, bool> delivered = _ => false;
        foreach (var link in new[] { "../../../src/Logic/V4/Error.cs", "../../../src/Shared/LocalProcess.cs", "../../../src/WorkerChannel/ChannelClient.cs",
                     "../../../src/OnlineChannels/S7LiveReader.cs", "../../../src/Updater/Updater.cs", "../../../src/Tools/PluginLauncher/Program.cs",
                     "../../../src/Tools/WriteGuard/Program.cs" })
            Assert.Null(RepositoryChecks.LocalTarget(tree.Root, archived, link, map, delivered));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, archived, "../../../src/Logic/V4/Missing.cs", map, delivered));
        // Current documents link by today's checkout path only.
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, developer, "../../src/Logic/V4/Error.cs", map, delivered));
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, developer, "../../src/Core/Logic/V4/Error.cs", map, delivered));
    }

    [Fact]
    public void Archived_links_to_deleted_logic_copies_resolve_to_the_surviving_owner()
    {
        using var tree = new StaticTree();
        tree.Write(PackageMap.MapPath, Map(("content/templates/", "templates/")));
        tree.Write("src/Openness/Adapters/Native/Hmi/HmiReadSafety.cs", "fixture");
        tree.Write("src/Openness/Adapters.Contracts/PlcExchange/WatchTableImportValidation.cs", "fixture");
        var archived = tree.Write("docs/archive/development/old.md", "fixture");
        var developer = tree.Write("docs/standards/x.md", "fixture");
        var map = PackageMap.Load(tree.Root);
        Func<string, bool> delivered = _ => false;
        foreach (var link in new[] { "../../../src/Logic/Siemens/Hmi/HmiReadSafety.cs", "../../../src/Logic/Siemens/WatchTableImportValidation.cs" })
            Assert.Null(RepositoryChecks.LocalTarget(tree.Root, archived, link, map, delivered));
        // The rows map these files only; the rest of the folder still follows src/Logic -> src/Core/Logic.
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, archived, "../../../src/Logic/Siemens/WatchTableEntryXml.cs", map, delivered));
        // Current documents link by today's checkout path only.
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, developer, "../../src/Logic/Siemens/Hmi/HmiReadSafety.cs", map, delivered));
    }

    [Fact]
    public void Archived_documents_follow_the_source_folders_moved_under_openness_and_host()
    {
        using var tree = new StaticTree();
        tree.Write(PackageMap.MapPath, Map(("content/templates/", "templates/")));
        foreach (var path in new[] { "src/Openness/Adapters/Native/Plc/PlcBlockPrimitives.cs", "src/Openness/Adapters.Contracts/Releases/OpennessApi.cs",
                     "src/Openness/PlcWorker/Program.cs", "src/Host/FoundationHost/Program.cs", "src/Host/Pipeline/SharedToolCatalog.cs" })
            tree.Write(path, "fixture");
        var archived = tree.Write("docs/archive/development/old.md", "fixture");
        var developer = tree.Write("docs/standards/x.md", "fixture");
        var map = PackageMap.Load(tree.Root);
        Func<string, bool> delivered = _ => false;
        foreach (var link in new[] { "../../../src/Adapters/Native/Plc/PlcBlockPrimitives.cs", "../../../src/Adapters.Contracts/Releases/OpennessApi.cs",
                     "../../../src/PlcWorker/Program.cs", "../../../src/FoundationHost/Program.cs", "../../../src/ToolPipeline/SharedToolCatalog.cs" })
            Assert.Null(RepositoryChecks.LocalTarget(tree.Root, archived, link, map, delivered));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, archived, "../../../src/Adapters/Native/Plc/Missing.cs", map, delivered));
        // Current documents link by today's checkout path only.
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, developer, "../../src/PlcWorker/Program.cs", map, delivered));
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, developer, "../../src/Openness/PlcWorker/Program.cs", map, delivered));
    }
}
