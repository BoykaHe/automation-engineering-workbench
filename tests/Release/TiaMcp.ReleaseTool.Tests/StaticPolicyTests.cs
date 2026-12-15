using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

internal sealed class StaticTree(bool tolerateLockedCleanup = false) : IDisposable
{
    internal string Root { get; } = Directory.CreateDirectory(Path.Combine(StaticCheckVectorTests.Root, "bin-build", "static-check-" + Guid.NewGuid().ToString("N"))).FullName;

    internal string Write(string name, string source)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, source);
        return path;
    }

    internal void Copy(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(StaticCheckVectorTests.Root, PackageMap.Load(StaticCheckVectorTests.Root).ToSource(name)), path, true);
    }

    public void Dispose()
    {
        for (int attempt = 0; ; attempt++)
        {
            try { Directory.Delete(Root, true); return; }
            catch (Exception error) when (tolerateLockedCleanup && (error is IOException || error is UnauthorizedAccessException))
            {
                // The process-exit fixture has already asserted termination. A scanner
                // can keep its executable open briefly after both processes exit.
                if (attempt == 9)
                {
                    Console.Error.WriteLine("Process fixture cleanup left locked files at " + Root + ": " + error.Message);
                    return;
                }
                Thread.Sleep(100);
            }
        }
    }
}

[Trait("Category", "StaticChecks")]
public sealed class StaticPolicyTests
{
    [Fact]
    public void Retired_repository_names_fail_in_live_files_and_contracts()
    {
        using var tree = new StaticTree();
        var slug = RepositoryChecks.FormerRepositoryName;
        var old = "asckye/" + slug;
        var upstream = "https://github.com/bulaofen0036-coder/" + slug;
        var files = new Dictionary<string, string>
        {
            ["CHANGELOG.md"] = $"## [Unreleased]\n{old}\n## [4.0.0-rc.1] - 2026-11-22\n{old}\n[Unreleased]: https://github.com/{old}",
            ["docs/archive/note.md"] = old, ["docs/releases/v4.0.0-rc.1.md"] = old,
            ["manifest/history/record.json"] = old, ["manifest/publication-v3.3.0.json"] = old,
            ["manifest/publication-v4.0.0-rc.1.json"] = """{"release":"v4.0.0-rc.1"}""",
            ["docs/releases/v4.0.0.md"] = "git@github.com:" + old + ".git", ["docs/new.txt"] = slug.ToLowerInvariant(),
            ["manifest/contracts/v4/baseline/21.json"] = old, ["plugin/new.toml"] = upstream + " " + old,
            ["NOTICE.md"] = upstream, ["local.config"] = @"D:\Code\" + slug + @"\bin",
            ["templates/standards/tiamcp.basic/NOTICE.md"] = old, ["templates/standards/tiamcp.basic/sources.json"] = old,
            ["tests/Release/TiaMcp.ReleaseTool.Tests/Fixtures/PublishedReleaseNotes/Beta6.cs"] = old,
            ["tests/Release/TiaMcp.ReleaseTool.Tests/PrereleaseTests.cs"] = "https://github.com/" + old + "/issues"
        };
        foreach (var (name, content) in files) tree.Write(name, content);
        var errors = RepositoryChecks.RepositoryNameErrors(tree.Root, files.Keys);
        Assert.Equal(new[] { "CHANGELOG.md:2", "CHANGELOG.md:5", "docs/new.txt:1", "docs/releases/v4.0.0.md:1",
            "manifest/contracts/v4/baseline/21.json:1", "plugin/new.toml:1", "tests/Release/TiaMcp.ReleaseTool.Tests/PrereleaseTests.cs:1" },
            errors.Select(error => error.Split(": ", 2)[0]));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" - 2026-11-31")]
    public void Package_uses_dated_changelog_entries_to_freeze_published_notes_without_git_tags(string draftDate)
    {
        using var tree = new StaticTree();
        var old = "https://github.com/asckye/" + RepositoryChecks.FormerRepositoryName;
        const string draft = "docs/releases/v4.0.0.md", rc = "docs/releases/v4.0.0-rc.1.md", beta = "docs/releases/v4.0.0-beta.6.md";
        tree.Write("CHANGELOG.md", $"## [Unreleased]\n{old}\n## [4.0.0]{draftDate}\n{old}\n## [4.0.0-rc.1] - 2026-11-22\n{old}\n"
            + $"## [4.0.0-beta.6] - 2026-11-18\n{old}\n## [4.0.0-beta.2] - 2026-10-27\n{old}\n[Unreleased]: {old}");
        tree.Write("manifest/publication-v4.0.0-beta.2.json", """{"release":"v4.0.0-beta.2"}""");
        foreach (var note in new[] { draft, rc, beta }) tree.Write(note, old);
        var errors = RepositoryChecks.RepositoryNameErrors(tree.Root, ["CHANGELOG.md", draft, rc, beta]);
        Assert.Equal(new[] { "CHANGELOG.md:2", "CHANGELOG.md:4", "CHANGELOG.md:11", draft + ":1" }, errors.Select(e => e.Split(": ", 2)[0]));
    }

    [Fact]
    public void Frozen_history_advances_only_when_a_publication_is_recorded()
    {
        using var tree = new StaticTree();
        var old = "https://github.com/asckye/" + RepositoryChecks.FormerRepositoryName;
        var notes = "docs/releases/v5.1.0-beta.10.md";
        var changelog = $"## [Unreleased]\n{old}\n## [5.1.0-beta.10]\n{old}\n## [5.1.0-beta.9]\n{old}\n[Unreleased]: {old}";
        tree.Write("CHANGELOG.md", changelog);
        tree.Write(notes, old);
        tree.Write("manifest/publication-v5.1.0-beta.9.json", """{"release":"v5.1.0-beta.9"}""");
        string[] Errors() => RepositoryChecks.RepositoryNameErrors(tree.Root, ["CHANGELOG.md", notes]).Select(e => e.Split(": ", 2)[0]).ToArray();
        Assert.Equal(new[] { "CHANGELOG.md:2", "CHANGELOG.md:4", "CHANGELOG.md:7", notes + ":1" }, Errors());
        tree.Write("manifest/publication-v5.1.0-beta.10.json", """{"release":"v5.1.0-beta.10"}""");
        Assert.Equal(new[] { "CHANGELOG.md:2", "CHANGELOG.md:7" }, Errors());
    }

    [Theory]
    [InlineData(@".\work\{0}\bin")]
    [InlineData(@"\\server\share\{0}\src")]
    [InlineData(@"D:\Engineering (old)\{0}")]
    [InlineData("D:/Old projects/{0}/src")]
    [InlineData("cd ~/src/{0}")]
    [InlineData("cd ../{0}")]
    [InlineData("cd '/opt/Engineering Projects/{0}'")]
    public void Local_checkout_paths_do_not_hide_a_repository_reference_on_the_same_line(string format)
    {
        using var tree = new StaticTree();
        tree.Write("CHANGELOG.md", "## [Unreleased]");
        string folder = string.Format(format, RepositoryChecks.FormerRepositoryName);
        tree.Write("notes.txt", folder + "\n" + folder + " https://github.com/asckye/" + RepositoryChecks.FormerRepositoryName);
        Assert.StartsWith("notes.txt:2:", Assert.Single(RepositoryChecks.RepositoryNameErrors(tree.Root, ["notes.txt"])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Non_git_scan_uses_the_source_or_package_inventory_and_leaves_local_notes_alone(bool packaged)
    {
        using var tree = new StaticTree();
        tree.Copy(DeliveryRules.PolicyPath);
        tree.Write("CHANGELOG.md", "## [Unreleased]");
        var live = packaged ? "docs/guides/shipped.md" : "docs/guides/version-control.md";
        if (packaged) tree.Write("manifest/release-file-hashes.json", new JsonObject
            { ["files"] = new JsonObject { [live] = new string('a', 64) } }.ToJsonString());
        string[] names = [live, "docs/guides/my-local-notes.md", "scratch.txt"];
        foreach (var path in names) tree.Write(path, RepositoryChecks.FormerRepositoryName);
        var selected = RepositoryChecks.NonGitRepositoryNameFiles(tree.Root, names, DeliveryRules.Load(tree.Root));
        Assert.StartsWith(live + ":1:", Assert.Single(RepositoryChecks.RepositoryNameErrors(tree.Root, selected)));
    }

    [Fact]
    public void TiaFeatureCasesNoLongerIncludeStudioOpennessProjects()
    {
        var cases = TiaFeatures.ProjectCases(StaticCheckVectorTests.Root);
        Assert.Contains(cases, row => row.Project.StartsWith("src/Openness/Adapters/", StringComparison.Ordinal));
        Assert.DoesNotContain(cases, row => row.Project.StartsWith("src/Workbench/", StringComparison.Ordinal));
    }

    [Fact]
    public void TiaFeatureCasesRefuseAnAdapterProjectMissingFromTheTraversal()
    {
        using var tree = new StaticTree();
        tree.Copy(TiaReleaseMatrix.MatrixPath); tree.Copy(TiaReleaseMatrix.TraversalPath);
        tree.Write("tests/unit/unit.csproj", "<Project />");
        tree.Write("tests/test-suites.json", new JsonObject
        {
            ["offline"] = new JsonObject { ["project"] = "tests/unit/unit.csproj", ["arguments"] = new JsonArray() }
        }.ToJsonString());
        foreach (var row in TiaReleaseMatrix.Projects(tree.Root).Where(row => row.Kind == "Adapter")) tree.Write(row.Path, "<Project />");
        Assert.Equal(8, TiaFeatures.ProjectCases(tree.Root).Count(row => row.Project.StartsWith("src/Openness/Adapters/", StringComparison.Ordinal)));
        tree.Write("src/Openness/Adapters/V22/Adapter.22.csproj", "<Project />");
        Assert.Contains("src/Openness/Adapters/V22/Adapter.22.csproj", Assert.Throws<ReleaseException>(() => TiaFeatures.ProjectCases(tree.Root)).Message);
    }

    [Fact]
    public void TiaFeatureCasesEvaluateTheAdapterProjectOncePerReleaseKey()
    {
        var root = StaticCheckVectorTests.Root;
        var keys = TiaReleaseMatrix.Releases(root).Select(release => release.Key).ToArray();
        Assert.Equal(8, keys.Length);
        var cases = TiaFeatures.ProjectCases(root).Where(row => row.Project.StartsWith("src/Openness/Adapters/", StringComparison.Ordinal)).ToArray();
        // Fewer than eight distinct releases would mean that a release is silently not evaluated.
        Assert.Equal(8, cases.Select(row => row.Properties.GetValueOrDefault("TiaReleaseKey")).Distinct(StringComparer.Ordinal).Count());
        Assert.All(cases, row => Assert.Equal("src/Openness/Adapters/TiaMcp.Adapter.csproj", row.Project));
        Assert.All(cases, row => Assert.Equal(["TiaReleaseKey"], row.Properties.Keys));
        Assert.Equal(keys.Order(StringComparer.Ordinal), cases.Select(row => row.Properties["TiaReleaseKey"]).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("14sp1", "")]
    [InlineData("21", "15.1")]
    public void TiaFeatureCasesRefuseAdapterRowsThatDoNotCoverEachReleaseOnce(string key, string replacement)
    {
        using var tree = new StaticTree();
        tree.Copy(TiaReleaseMatrix.MatrixPath); tree.Copy(TiaReleaseMatrix.TraversalPath);
        tree.Write("tests/unit/unit.csproj", "<Project />");
        tree.Write("tests/test-suites.json", new JsonObject
        {
            ["offline"] = new JsonObject { ["project"] = "tests/unit/unit.csproj", ["arguments"] = new JsonArray() }
        }.ToJsonString());
        // Seven adapter rows (one removed), or two rows with one key (one re-keyed).
        var traversal = Path.Combine(tree.Root, TiaReleaseMatrix.TraversalPath);
        var document = System.Xml.Linq.XDocument.Load(traversal);
        var row = document.Descendants("TiaReleaseProject")
            .Single(element => (string?)element.Attribute("Kind") == "Adapter" && (string?)element.Attribute("TiaReleaseKey") == key);
        if (replacement.Length == 0) row.Remove(); else row.SetAttributeValue("TiaReleaseKey", replacement);
        document.Save(traversal);
        foreach (var adapter in TiaReleaseMatrix.Projects(tree.Root).Where(project => project.Kind == "Adapter")) tree.Write(adapter.Path, "<Project />");
        Assert.Contains("adapter rows must cover each release key exactly once",
            Assert.Throws<ReleaseException>(() => TiaFeatures.ProjectCases(tree.Root)).Message);
    }

    [Fact]
    public void SharedAdapterPathSwitchIsDeletedFromTheBuild()
    {
        var root = StaticCheckVectorTests.Root;
        Assert.False(File.Exists(Path.Combine(root, "eng/msbuild/TiaSharedAdapterPaths.props")));
        foreach (var file in new[] { "eng/release/Packaging/PrepareBuild.cs", "src/Workbench/Directory.Build.props",
            "src/Workbench/Core/TiaOpenness.Core.csproj", ".github/workflows/offline-checks.yml" })
            Assert.DoesNotContain("TiaSharedAdapterPaths", File.ReadAllText(Path.Combine(root, file)), StringComparison.Ordinal);
    }

    [Fact]
    public void CSharpFeatureCasesDeduplicateExactConfigurationsAndKeepDifferentProperties()
    {
        using var tree = new StaticTree();
        tree.Copy(TiaReleaseMatrix.MatrixPath); tree.Copy(TiaReleaseMatrix.TraversalPath);
        const string project = "tests/unit/unit.csproj";
        tree.Write(project, "<Project><PropertyGroup><DefineConstants>FIXTURE</DefineConstants></PropertyGroup></Project>");
        var suites = new JsonObject
        {
            ["offline"] = new JsonObject { ["project"] = project, ["arguments"] = new JsonArray() },
            ["offline"] = new JsonObject { ["project"] = project, ["arguments"] = new JsonArray("-p:DefineConstants=TIA_V20") }
        };
        tree.Write("tests/test-suites.json", suites.ToJsonString());
        var actual = TiaFeatures.ProjectCases(tree.Root);
        Assert.Equal(2, actual.Count(row => row.Project == project));
        Assert.Contains(actual, row => row.Project == project && row.Properties.Count == 0);
        Assert.Contains(actual, row => row.Project == project && row.Properties.GetValueOrDefault("DefineConstants") == "TIA_V20");
    }

    [Fact]
    public void Plugin_guard_repository_check_detects_a_legacy_only_matcher()
    {
        using var tree = new StaticTree();
        tree.Copy(".claude-plugin/plugin.json"); tree.Write("hooks/hooks.json", File.ReadAllText(Path.Combine(Root, "content/hooks/hooks.json")));
        Assert.Empty(RepositoryChecks.PluginWriteGuardErrors(tree.Root));
        var path = Path.Combine(tree.Root, "hooks/hooks.json");
        var hooks = JsonNode.Parse(File.ReadAllText(path))!;
        hooks["hooks"]!["PreToolUse"]![0]!["matcher"] = "mcp__tia-portal__.*";
        File.WriteAllText(path, hooks.ToJsonString());
        Assert.Contains(RepositoryChecks.PluginWriteGuardErrors(tree.Root), error => error.Contains("plugin_", StringComparison.Ordinal));
    }

    private static string Root => StaticCheckVectorTests.Root;

    private static string Source(string name) => Repository.ReadSource(Path.Combine(Root, name));

    [Theory]
    [InlineData("Reference", "System.Xml.Linq", false)]
    [InlineData("Reference", "System.Text.Json", true)]
    [InlineData("PackageReference", "System.Text.Json", true)]
    [InlineData("Reference", "Newtonsoft.Json", true)]
    [InlineData("PackageReference", "Newtonsoft.Json", true)]
    [InlineData("ProjectReference", "TiaMcp.Logic.csproj", true)]
    [InlineData("ProjectReference", "$(Unresolved)/Other.csproj", true)]
    public void AdapterReferenceSentinels(string kind, string name, bool fails)
    {
        using var tree = new StaticTree();
        tree.Write("src/Openness/Adapters/Adapter.csproj", $"<Project><ItemGroup><{kind} Include=\"{name}\" /></ItemGroup></Project>");
        Assert.Equal(fails, AdapterBoundary.Check(tree.Root).Count > 0);
    }

    [Fact]
    public void AdapterChecksTransitiveReferencesAndSourceButIgnoresBuildHelpers()
    {
        using var tree = new StaticTree();
        tree.Write("src/Openness/Adapters/Adapter.csproj",
            "<Project><ItemGroup><ProjectReference Include=\"$(MSBuildThisFileDirectory)Dependency.csproj\" /></ItemGroup></Project>");
        tree.Write("src/Openness/Adapters/Dependency.csproj", "<Project><ItemGroup><PackageReference Include=\"System.Text.Json\" /></ItemGroup></Project>");
        Assert.Single(AdapterBoundary.Check(tree.Root));
        tree.Write("src/Openness/Adapters/Dependency.csproj", "<Project />");
        tree.Write("src/Openness/Adapters/build/Test-AdapterInputs.cs", "using System.Text.Json;");
        tree.Write("src/Openness/Adapters/build/Test-WorkerIsolation.cs", "using TiaMcp.Logic;");
        tree.Write("src/Openness/Adapters/obj/Generated.cs", "using System.Text.Json;");
        Assert.Empty(AdapterBoundary.Check(tree.Root));
        tree.Write("src/Openness/Adapters/Native.cs", "using System.Text.Json;");
        Assert.Single(AdapterBoundary.Check(tree.Root));
    }

    // ARCH-6B-1a: src/Core/Logic sources linked into the adapter declare TiaMcp.Logic.* namespaces; only those namespaces may appear in adapter sources.
    private static StaticTree LinkedLogicTree()
    {
        var tree = new StaticTree();
        tree.Write("src/Core/Logic/Siemens/Policy.cs", "namespace TiaMcp.Logic.Siemens { internal static class Policy { } }");
        tree.Write("src/Core/Logic/V4/Envelope.cs", "namespace TiaMcp.Logic.V4 { internal static class Envelope { } }");
        tree.Write("src/Openness/Adapters/Adapter.csproj",
            "<Project><PropertyGroup><SourceRoot>$(MSBuildThisFileDirectory)../../</SourceRoot></PropertyGroup>" +
            "<ItemGroup><AdapterSource Include=\"$(SourceRoot)Core/Logic/Siemens/Policy.cs\" /></ItemGroup></Project>");
        return tree;
    }

    [Fact]
    public void AdapterBoundaryAllowsTheNamespaceOfALinkedLogicSource()
    {
        using var tree = LinkedLogicTree();
        tree.Write("src/Openness/Adapters/Native.cs",
            "using TiaMcp.Logic.Siemens;\nnamespace TiaMcp.Adapters { class N { object p = typeof(TiaMcp.Logic.Siemens.Policy); } }");
        Assert.Empty(AdapterBoundary.Check(tree.Root));
    }

    [Fact]
    public void AdapterBoundaryRefusesALogicNamespaceThatNoLinkedSourceDeclares()
    {
        using var tree = LinkedLogicTree();
        tree.Write("src/Openness/Adapters/Native.cs", "namespace TiaMcp.Adapters { class N { object p = typeof(TiaMcp.Logic.V4.Envelope); } }");
        Assert.Single(AdapterBoundary.Check(tree.Root));
        tree.Write("src/Openness/Adapters/Native.cs", "using TiaMcp.Logic.Unknown;");
        Assert.Single(AdapterBoundary.Check(tree.Root));
        tree.Write("src/Openness/Adapters/Native.cs", "using TiaMcp.Logic;");
        Assert.Single(AdapterBoundary.Check(tree.Root));
    }

    [Fact]
    public void AdapterBoundaryStillRefusesAProjectReferenceToLogicNextToALinkedSource()
    {
        using var tree = LinkedLogicTree();
        tree.Write("src/Core/Logic/TiaMcp.Logic.csproj", "<Project />");
        tree.Write("src/Openness/Adapters.Contracts/Contracts.csproj",
            "<Project><ItemGroup><ProjectReference Include=\"../Core/Logic/TiaMcp.Logic.csproj\" /></ItemGroup></Project>");
        Assert.Contains(AdapterBoundary.Check(tree.Root), error => error.Contains("forbidden ProjectReference", StringComparison.Ordinal));
    }

    [Fact]
    public void AdapterBoundaryStillRefusesJsonLibrariesNextToALinkedLogicNamespace()
    {
        using var tree = LinkedLogicTree();
        tree.Write("src/Openness/Adapters/Native.cs", "using Newtonsoft.Json;\nusing TiaMcp.Logic.Siemens;");
        Assert.Single(AdapterBoundary.Check(tree.Root));
    }

    [Fact]
    public void AdapterBoundaryScansTheCoreSecurityLibrary()
    {
        using var tree = new StaticTree();
        tree.Write("src/Core/Security/Library.csproj", "<Project />");
        tree.Write("src/Core/Security/Primitive.cs", "namespace TiaMcp.Core.Security;");
        Assert.Empty(AdapterBoundary.Check(tree.Root));
        tree.Write("src/Core/Security/Primitive.cs", "using System.Text.Json;");
        Assert.Single(AdapterBoundary.Check(tree.Root));
        tree.Write("src/Core/Security/Primitive.cs", "namespace TiaMcp.Core.Security;");
        tree.Write("src/Core/Security/Library.csproj", "<Project><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" /></ItemGroup></Project>");
        Assert.Single(AdapterBoundary.Check(tree.Root));
    }

    [Fact]
    public void AdapterBoundaryRejectsTheJsonProtocolLibraryInTheAdapterClosure()
    {
        using var tree = new StaticTree();
        tree.Write("src/Openness/Adapters/Adapter.csproj", "<Project />");
        tree.Write("src/Core/Protocol/TiaMcp.Core.Protocol.csproj",
            "<Project><ItemGroup><PackageReference Include=\"System.Text.Json\" /></ItemGroup></Project>");
        Assert.Empty(AdapterBoundary.Check(tree.Root));
        tree.Write("src/Openness/Adapters/Adapter.csproj",
            "<Project><ItemGroup><ProjectReference Include=\"../Core/Protocol/TiaMcp.Core.Protocol.csproj\" /></ItemGroup></Project>");
        tree.Write("src/Core/Protocol/TiaMcp.Core.Protocol.csproj",
            "<Project><ItemGroup><PackageReference Include=\"System.Text.Json\" /></ItemGroup></Project>");
        Assert.Single(AdapterBoundary.Check(tree.Root));
    }

    [Fact]
    public void ContractsAndAdaptersDoNotReferenceTheProtocolLibrary()
    {
        foreach (var folder in new[] { "src/Openness/Adapters", "src/Openness/Adapters.Contracts", "src/Core/Security" })
            foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, folder), "*", SearchOption.AllDirectories)
                .Where(p => Path.GetExtension(p) is ".csproj" or ".props" or ".targets"
                    && !Path.GetRelativePath(Root, p).Replace('\\', '/').Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)))
                Assert.DoesNotContain("TiaMcp.Core.Protocol", Repository.ReadSource(path), StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public void ExternalInstallerMatchesUpstreamToml()
    {
        var expected = Directory.EnumerateFiles(Path.Combine(Root, "third_party/siemens-plc-tools"), "pyproject.toml", SearchOption.AllDirectories).SelectMany(p => ProjectDependencies.Read(Repository.ReadSource(p))).ToHashSet();
        var installer = Source("src/Host/FoundationHost/Cli/InstallPlcToolsCommand.cs");
        var actual = Regex.Match(installer, @"ExternalPackages\s*=\s*\{(.*?)\n\s*\};", RegexOptions.Singleline);
        Assert.True(actual.Success);
        Assert.True(expected.SetEquals(Regex.Matches(actual.Groups[1].Value, "\"([^\"\\n]+)\"").Select(m => m.Groups[1].Value)));
        foreach (var name in new[] { "pytest", "pytest-asyncio", "pytest-cov", "reportlab" }) Assert.Contains("\"" + name + "\"", installer);
    }
    [Fact]
    public void Package_cli_targets_the_host_subset_and_the_host_ships_the_installer()
    {
        var cli = new JsonObject();
        CatalogGenerator.WriteHostCli(cli);
        Assert.Equal("runtime/v21/TiaMcp.FoundationHost.exe", (string?)cli["exe"]);
        Assert.Equal(new[] { "doctor", "audit verify", "test report", "schema", "version", "config", "install-plc-tools", "help" },
            cli["verbs"]!.AsArray().Select(v => (string)v!));
        Assert.Equal(new[] { "0", "2", "3", "4", "5", "64", "70" }, cli["exitCodes"]!.AsObject().Select(p => p.Key));
        Assert.Equal("rejected, doctor not ready or no successful config writes", (string?)cli["exitCodes"]?["2"]);
        Assert.Contains("install-plc-tools preserves pip's exit status.", (string?)cli["description"]);
        // P8-04l: the engine projects that also linked the installer are deleted; the host keeps it.
        Assert.True(File.Exists(Path.Combine(Root, "src/Host/FoundationHost/Cli/InstallPlcToolsCommand.cs")));
        var hostProject = Source("src/Host/FoundationHost/TiaMcp.FoundationHost.csproj");
        Assert.DoesNotContain("EnableDefaultCompileItems", hostProject, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Compile Remove", hostProject, StringComparison.OrdinalIgnoreCase);
        foreach (var project in new[] { "src/Engine/TiaMcp.Engine.V20.csproj", "src/Engine/TiaMcp.Engine.V21.csproj" })
            Assert.False(File.Exists(Path.Combine(Root, project)));
        Assert.Contains("WriteHostCli(package[\"cli\"]!.AsObject())", Source("eng/release/Generators/CatalogGenerator.cs"));
    }

    [Theory]
    [InlineData("third_party/TiaGitAddIn.Core/LICENSE", "TiaGitAddIn.Core-LICENSE.txt")]
    [InlineData("third_party/SiemensOpcUaModelled/LICENSE.md", "SiemensOpcUaModelled-LICENSE.md")]
    [InlineData("third_party/eido-import-planner/LICENSE", "Eido-LICENSE.txt")]
    [InlineData("third_party/tia-openness-studio/LICENSE", "TiaOpennessStudio-LICENSE.txt")]
    [InlineData("content/reference/siemens-code-snippets/LICENSE.md", "SiemensCodeSnippets-LICENSE.md")]
    public void ShippedLicensesMatchSources(string source, string copy) => Assert.Equal(Source(source), Source("docs/licenses/" + copy));

    [Fact]
    public void RetiredWorkbenchFontLicenceIsAbsentAndExcluded()
    {
        const string licence = "docs/licenses/MapleMono-CN-OFL.txt";
        Assert.False(File.Exists(Path.Combine(Root, licence)));
        var rules = DeliveryRules.Load(Root);
        Assert.False(rules.Delivered(licence));
        Assert.DoesNotContain(licence, DeliveryRules.Strings(rules.Data["include"]!["files"]));
        Assert.Contains(licence, DeliveryRules.Strings(rules.Data["exclude"]!["files"]));
    }

    [Fact]
    public void SharedThemeDictionariesAreRequiredWithoutPrivateFonts()
    {
        string[] names = ["Themes/Primer.xaml", "Themes/Shell.xaml", "Themes/Approvals.xaml", "Themes/Pages.xaml", "Themes/Palette.HighContrast.xaml", "Themes/Palette.Light.xaml", "Themes/Palette.Dark.xaml", "Controls/WorkbenchLogView.cs", "Controls/WorkbenchMessageBox.cs", "Controls/ResultPresentation.cs", "Controls/LogTailView.cs"];
        foreach (var name in names)
        {
            Assert.True(File.Exists(Path.Combine(Root, "src/Workbench/App", name)));
        }
        Assert.False(Directory.Exists(Path.Combine(Root, "src/Workbench/App/Fonts"))
            && Directory.EnumerateFiles(Path.Combine(Root, "src/Workbench/App/Fonts")).Any());
        Assert.False(File.Exists(Path.Combine(Root, "docs/licenses/MapleMono-CN-OFL.txt")));
        Assert.False(File.Exists(Path.Combine(Root, "docs/licenses/Manrope-OFL.txt")));
    }

    [Theory]
    [InlineData("TiaOpenness.exe", true)]
    [InlineData("runtime/v21/TiaMcp.FoundationHost.exe", true)]
    [InlineData("runtime/v21/worker/TiaMcp.PlcWorker.21.exe", true)]
    [InlineData("runtime/v21/worker/TiaMcp.Engine.V21.exe", false)]
    [InlineData("runtime/tools/TiaMcp.Updater.exe", true)]
    [InlineData("runtime/tools/TiaMcp.Updater.exe.config", true)]
    [InlineData("runtime/dotnet/LICENSE.txt", true)]
    [InlineData("runtime/dotnet/ThirdPartyNotices.txt", true)]
    [InlineData(".claude-plugin/plugin.json", true)]
    [InlineData("hooks/hooks.json", true)]
    [InlineData("reference/schemas/standards/v1/package.schema.json", true)]
    [InlineData("schemas/standards/v1/package.schema.json", false)]
    [InlineData("runtime/README.md", true)]
    [InlineData("runtime/tools/TiaMcp.WriteGuard.exe", true)]
    [InlineData("plugin/skill/SKILL.md", true)]
    [InlineData("third_party/siemens-plc-tools/packages/plc-code/src/plc_code/cli.py", true)]
    [InlineData("third_party/simaticml-decoder/src/simaticml_decoder/parse.py", true)]
    [InlineData("runtime/verification/NativeCallWeaver.dll", false)]
    [InlineData("runtime/verification/Mono.Cecil.dll", false)]
    [InlineData("AGENTS.md", false)]
    [InlineData(".editorconfig", false)]
    [InlineData("Directory.Build.props", false)]
    [InlineData("src/Shared/CodeAnalysis.props", false)]
    [InlineData("src/Shared/DependencyVersions.props", false)]
    [InlineData("src/Shared/ReproducibleBuild.props", false)]
    [InlineData("eng/msbuild/CodeAnalysis.props", false)]
    [InlineData("eng/msbuild/DependencyVersions.props", false)]
    [InlineData("eng/msbuild/ReproducibleBuild.props", false)]
    [InlineData("Version.props", false)]
    [InlineData("RELEASE_STATUS.txt", false)]
    [InlineData(".github/workflows/release.yml", false)]
    [InlineData("TiaMcp.Updater.exe", false)]
    [InlineData("TiaMcp.Updater.exe.config", false)]
    [InlineData("src/Engine/Program.cs", false)]
    [InlineData("docs/standards/design.md", false)]
    [InlineData("eng/release/TiaMcp.ReleaseTool.csproj", false)]
    [InlineData("reference/tool-examples/README.md", false)]
    [InlineData("manifest/contracts/tools.json", false)]
    [InlineData("manifest/history/old.json", false)]
    [InlineData("third_party/siemens-plc-tools/packages/plc-code/tests/test_cli.py", false)]
    [InlineData("third_party/simaticml-decoder/pyproject.toml", false)]
    [InlineData("runtime-other/file.dll", false)]
    [InlineData("templates-other/file.json", false)]
    [InlineData("README.md.bak", false)]
    [InlineData("runtime/../private.key", false)]
    [InlineData("/runtime/file.dll", false)]
    [InlineData("runtime\\file.dll", false)]
    [InlineData("scripts/operations/Update-Engine.ps1", false)]
    public void DeliverySentinels(string name, bool expected) => Assert.Equal(expected, DeliveryRules.Load(Root).Delivered(name));

    [Fact]
    public void BundleTableValidatorAndLauncherRejectUnreviewedMutations()
    {
        var layout = Source(BundleLayoutChecks.Source); var validator = Source(BundleLayoutChecks.Validator);
        var launcher = Source(BundleLayoutChecks.Launcher); var project = Source(BundleLayoutChecks.GuiProject);
        var rules = DeliveryRules.Load(Root);
        foreach (var path in BundleLayoutChecks.ResourcePaths(layout)) { Assert.Contains(path, BundleLayoutChecks.ValidatedPaths(validator)); Assert.True(rules.Resource(path)); }
        Assert.Equal(new[] { "runtime/studio/TiaOpenness.exe" }, BundleLayoutChecks.LauncherPaths(layout, launcher, project));
        foreach (var changed in new[] { launcher.Replace("\"studio\"", "\"other\""), launcher.Replace("\"TiaOpenness.exe\"", "\"Other.exe\""), launcher + "\nPath.Combine(root, \"other\", \"TiaOpenness.exe\");", launcher.Replace("File.Exists(desktop)", "File.Exists(\"other.exe\")") }) Assert.Throws<ReleaseException>(() => BundleLayoutChecks.LauncherPaths(layout, changed, project));
        Assert.Throws<ReleaseException>(() => BundleLayoutChecks.LauncherPaths(layout.Replace("\"runtime/studio\"", "\"runtime/desktop\""), launcher, project));
        Assert.Throws<ReleaseException>(() => BundleLayoutChecks.LauncherPaths(layout, launcher, project.Replace("<AssemblyName>TiaOpenness", "<AssemblyName>Other")));
        foreach (var path in new[] { "../outside", "/absolute", "C:/absolute", "manifest//file", "manifest/./file" }) Assert.Throws<ReleaseException>(() => BundleLayoutChecks.ResourcePaths(layout.Replace("manifest/package-manifest.json", path)));
        Assert.Throws<ReleaseException>(() => BundleLayoutChecks.ResourcePaths(layout.Replace("{ BundleResource.PackageManifest,", "{ BundleResource.Templates,")));
        Assert.Throws<ReleaseException>(() => BundleLayoutChecks.ResourcePaths(layout.Replace("\"manifest/package-manifest.json\"", "ComputePath()")));
        Assert.Throws<ReleaseException>(() => BundleLayoutChecks.ResourcePaths(layout.Replace("enum BundleResource", "enum BundleResourceKind")));
        Assert.Throws<ReleaseException>(() => BundleLayoutChecks.ResourcePaths(layout + "\ninternal enum BundleResource { Extra }\n"));
        Assert.Throws<ReleaseException>(() => BundleLayoutChecks.ResourcePaths(layout.Replace("#else\n    internal enum BundleResource\n#endif\n", "")));
        Assert.Throws<ReleaseException>(() =>
            BundleLayoutChecks.ResourcePaths(layout.Replace("#if TIA_CORE_PROTOCOL\n    public enum BundleResource\n#else\n", "")));
        Assert.Throws<ReleaseException>(() => BundleLayoutChecks.ValidatedPaths(validator.Replace("=> BundleResourcePaths", "=> Array.Empty<string>()")));
    }

    [Fact]
    public void MissingUntrackedAndUnvalidatedResourcesFail()
    {
        using var tree = new StaticTree();
        foreach (var name in new[] { BundleLayoutChecks.Source, BundleLayoutChecks.Validator, BundleLayoutChecks.Launcher, BundleLayoutChecks.GuiProject, DeliveryRules.PolicyPath }) tree.Copy(name);
        var paths = BundleLayoutChecks.ResourcePaths(Source(BundleLayoutChecks.Source));
        var tracked = new HashSet<string>();
        foreach (var path in paths) { var name = path is "templates" or "reference/siemens-openness/skills" ? path + "/fixture.md" : path; tree.Write(name, "fixture"); tracked.Add(name); }
        Assert.Empty(BundleLayoutChecks.Check(tree.Root, tracked).Errors);
        File.Delete(Path.Combine(tree.Root, "manifest/delivery.json"));
        Assert.Contains("Missing resource: manifest/delivery.json", BundleLayoutChecks.Check(tree.Root, tracked).Errors);
        tracked.Remove("templates/fixture.md");
        Assert.Contains("Resource is not in the Git file set: templates", BundleLayoutChecks.Check(tree.Root, tracked).Errors);
        Assert.DoesNotContain(BundleLayoutChecks.Check(tree.Root, null).Errors, e => e.Contains("Git file set"));
        tree.Write(BundleLayoutChecks.Validator, Source(BundleLayoutChecks.Validator).Replace("\"templates\"", "\"unrelated\""));
        Assert.Contains("Resource is not checked by the C# bundle validator: templates", BundleLayoutChecks.Check(tree.Root, tracked).Errors);
        tracked.Add("runtime/source.cs");
        Assert.Contains("Shipped runtime/hook tree contains source: runtime/source.cs", BundleLayoutChecks.Check(tree.Root, tracked).Errors);
    }

    [Fact]
    public void SampleContentAllowsOnlyPlainExportsWithinTheCap()
    {
        Assert.Empty(RepositoryChecks.SampleContentErrors(Root));
        using var tree = new StaticTree();
        string sample = RepositoryChecks.SamplesFolder + "/demo/";
        tree.Write(sample + "sample.json", "{}");
        tree.Write(sample + "README.md", "# Demo");
        tree.Write(sample + "blocks/FC_1.xml", "<Document xmlns=\"http://www.siemens.com/automation\"><Author></Author></Document>");
        Assert.Empty(RepositoryChecks.SampleContentErrors(tree.Root));
        tree.Write(sample + "Demo.al20", "archive");
        Assert.Single(RepositoryChecks.SampleContentErrors(tree.Root), e => e.Contains("TIA project or archive file", StringComparison.Ordinal));
        File.Delete(Path.Combine(tree.Root, sample + "Demo.al20"));
        foreach (var (name, text, error) in new[] {
            ("Demo.zap21", "x", "TIA project or archive file"), ("notes.txt", "x", "is not .xml, .json or .md"),
            ("blocks/FC_2.xml", "<Path>C:\\Users\\me\\Project</Path>", "absolute path"),
            ("blocks/FC_3.xml", "<Path>\\\\server\\share</Path>", "absolute path"),
            ("blocks/FC_4.xml", "<HeaderAuthor>Someone</HeaderAuthor>", "names an author"),
            ("notes.md", "Exported from D:\\Projects\\Line.ap21", "absolute path"),
            ("meta.json", "{ \"author\": \"Someone\" }", "names an author") })
        {
            tree.Write(sample + name, text);
            Assert.Single(RepositoryChecks.SampleContentErrors(tree.Root), e => e.Contains(error, StringComparison.Ordinal));
            File.Delete(Path.Combine(tree.Root, sample + name));
        }
        // A link is refused, not followed: its target can neither hide content nor escape the size cap.
        var outside = Path.Combine(tree.Root, "outside");
        tree.Write("outside/big.json", new string(' ', (int)RepositoryChecks.MaxSampleBytes));
        var link = Path.GetFullPath(Path.Combine(tree.Root, sample + "linked"));
        if (OperatingSystem.IsWindows())
            ProcessRunner.RequireSuccess(ProcessRunner.Run("cmd", ["/c", "mklink", "/J", link, outside], tree.Root), "junction");
        else Directory.CreateSymbolicLink(link, outside);
        Assert.Equal(["Sample contains a link or reparse point: " + RepositoryChecks.SamplesFolder + "/demo/linked"],
            RepositoryChecks.SampleContentErrors(tree.Root));
        Directory.Delete(link);
        tree.Write(sample + "large.json", new string(' ', (int)RepositoryChecks.MaxSampleBytes));
        Assert.Single(RepositoryChecks.SampleContentErrors(tree.Root), e => e.Contains("above the", StringComparison.Ordinal));
    }

    [Fact]
    public void RepositoryProductArchiveChangelogAndLinkSentinels()
    {
        using var tree = new StaticTree();
        var oldEngine = "TiaMcp" + "Server"; var old = oldEngine + ".exe"; var launcher = "TiaMcp" + "Configurator.exe";
        var cases = new Dictionary<string, string> { ["scripts/start.ps1"] = old, ["src/find.cs"] = old.ToUpperInvariant(), ["docs/current.md"] = launcher, ["manifest/current.json"] = old, ["docs/releases/v3.md"] = old, ["manifest/contracts/v4/responses/21.json"] = old, ["src/namespace.cs"] = "namespace " + oldEngine + "; namespace TiaMcp" + "Configurator;", ["scripts/current.ps1"] = "TiaMcp.Engine.V20.exe TiaMcp.Engine.V21.exe TiaMcp.FoundationHost.exe TiaOpenness.exe", ["scripts/process.ps1"] = "Get-Process -Name \"" + oldEngine + "\"", ["src/identity.csproj"] = "<AssemblyName>" + oldEngine + "</AssemblyName>", ["scripts/dumps.ps1"] = "-match '^(Portal|" + oldEngine + ")\\.'", ["scripts/build/Build-Release.ps1"] = old + "; runtime/v21/" + old, [launcher] = "retired launcher filename" };
        foreach (var pair in cases) tree.Write(pair.Key, pair.Value);
        Assert.Equal(9, RepositoryChecks.ProductNames(tree.Root, cases.Keys).Count);
        Assert.Single(RepositoryChecks.ProductNames(tree.Root, ["runtime/v21/" + old]));
        Assert.Equal(4, RepositoryChecks.ForbiddenScripts(["scripts/old.ps1", "hooks/old.PSM1", "scripts/old.bat", "scripts/old.cmd", "scripts/current.py"]).Count);
        Assert.Empty(RepositoryChecks.ForbiddenScripts(["scripts/current.py"]));
        tree.Write("eng/msbuild/Version.props", "<Project><TiaMcpRelease>3.3.0</TiaMcpRelease></Project>");
        tree.Write("CHANGELOG.md", "# Changes\n\n## [3.3.0] - 2026-10-03\n");
        Assert.Empty(RepositoryChecks.ChangelogErrors(tree.Root));
        tree.Write("CHANGELOG.md", "## [4.0.0] - draft\n## [3.3.0]\n");
        Assert.Single(RepositoryChecks.ChangelogErrors(tree.Root));
        var document = tree.Write("docs/README.md", "fixture"); tree.Write("README.md", "fixture");
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, document, "../README.md#anchor"));
        Assert.Null(RepositoryChecks.LocalTarget(tree.Root, document, "https://example.invalid"));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, document, "../__missing__.md"));
        Assert.NotNull(RepositoryChecks.LocalTarget(tree.Root, document, "../../../__outside__.md"));
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "manifest/history/contracts-v3"), "*", SearchOption.AllDirectories)) tree.Copy(Path.GetRelativePath(Root, path));
        Assert.Empty(RepositoryChecks.ArchiveErrors(tree.Root));
        var archived = "manifest/history/contracts-v3/baseline/21.json";
        tree.Write(archived, Source(archived) + "\n"); Assert.NotEmpty(RepositoryChecks.ArchiveErrors(tree.Root)); tree.Copy(archived);
        tree.Write("manifest/history/contracts-v3/extra.json", "{}"); Assert.NotEmpty(RepositoryChecks.ArchiveErrors(tree.Root)); File.Delete(Path.Combine(tree.Root, "manifest/history/contracts-v3/extra.json"));
        tree.Write("manifest/contracts/baseline/21.json", "{}"); Assert.NotEmpty(RepositoryChecks.ArchiveErrors(tree.Root));
        tree.Write("manifest/history/contracts-v3/provenance.json", "{}"); Assert.NotEmpty(RepositoryChecks.ArchiveErrors(tree.Root));
    }

    [Theory]
    [InlineData("CallTool(\"missing\", new {});", 1)]
    [InlineData("await client.CallToolAsync(\"missing\", args);", 1)]
    [InlineData("new { tool = \"missing\", args = new {} };", 1)]
    [InlineData("new JsonObject { [\"name\"] = \"missing\", [\"arguments\"] = new JsonObject() };", 1)]
    [InlineData("journal.Call(\"native.member\", () => Openness());", 0)]
    [InlineData("Call(\"missing.member\", args);", 1)]
    [InlineData("Call(\"missing\", () => F());", 1)]
    [InlineData("Call(\"tools/list\", args);", 0)]
    [InlineData("Call(\"{\\\"jsonrpc\\\":\\\"2.0\\\"}\", args);", 0)]
    [InlineData("// Call(\"missing\", args);\nCall(\"known\", args);", 0)]
    public void CSharpScriptCallsRejectLiteralUnknownTools(string source, int count) => Assert.Equal(count, ScriptToolCalls.Check("scripts/example.cs", source, new HashSet<string> { "known" }).Count);

    [Theory]
    [InlineData("call('RemovedTool', {})")]
    [InlineData("call('removedtool', {})")]
    [InlineData("call('Removed-Tool', {})")]
    [InlineData("S('RemovedTool', x=1)")]
    [InlineData("p.rpc('tools/call', {'name': 'known', 'arguments': {'name': 'RemovedTool', 'arguments': {}}})")]
    [InlineData("cases = [('RemovedTool', 'probe', {})]")]
    [InlineData("cases = [('probe', 'RemovedTool', {}, 'ok')]")]
    [InlineData("calls = {'RemovedTool': {}}")]
    [InlineData("TOOLS = ['RemovedTool']\nfor name in TOOLS: call(name, {})")]
    [InlineData("TOOLS = ['RemovedTool']\nfor name in TOOLS:\n    client.call(name, {})")]
    [InlineData("call('Removed\\u0054ool', {})")]
    [InlineData("call('Removed' 'Tool', {})")]
    public void PythonScriptCallsRejectUnknownToolsAcrossHelpersRequestsAndTables(string source) =>
        Assert.Contains(ScriptToolCalls.Check("scripts/example.py", source, new HashSet<string> { "known" }), call => call.Name.Contains("ool", StringComparison.Ordinal));

    [Theory]
    [InlineData("resources/templates/list")]
    [InlineData("resources/list")]
    [InlineData("prompts/list")]
    public void McpDiscoveryProtocolMethodsAreNotToolCalls(string method)
    {
        Assert.Empty(ScriptToolCalls.Check("scripts/example.py", "client.call('" + method + "', {})", new HashSet<string>()));
        Assert.Empty(ScriptToolCalls.Check("scripts/example.cs", "Call(\"" + method + "\", args);", new HashSet<string>()));
    }

    [Theory]
    [InlineData("call('known', {'methodName': 'GetCrossReferences'}) # call('RemovedTool')")]
    [InlineData("call('\\x6bno\\167n', {})")]
    [InlineData("call('Siemens::Read()')\ncall('{\"fixture\":true}')")]
    [InlineData("'''call('RemovedTool')'''\n# call('RemovedTool')\ncall('tools/list', {})")]
    [InlineData("TOOLS = ['RemovedTool']\nfor name in TOOLS:\n    print(name)\ncall('known', {})")]
    [InlineData("call(f'{name}', {})\ncall(b'RemovedTool', {})")]
    [InlineData("call('System.Void ' + name + '::.ctor()', 2, 'System.Void', 'newobj')")]
    [InlineData("OPEN = '('\nDATA = ['Label', 'RemovedTool', '{']\ncall('known', {})")]
    [InlineData("{'name': prefix + 'RemovedTool', 'arguments': {}}")]
    public void PythonScriptCallsIgnorePayloadsCommentsAndUndispatchedTables(string source) =>
        Assert.Empty(ScriptToolCalls.Check("scripts/example.py", source, new HashSet<string> { "known" }));

    [Theory]
    [InlineData("Call 'RemovedTool' @{calls=@(@{name='RemovedNested';arguments=@{}})}", 2)]
    [InlineData("client.exe call RemovedTool", 1)]
    [InlineData("$client bridge RemovedTool", 1)]
    [InlineData("python probe.py --tool RemovedTool", 1)]
    [InlineData("$url + '?name=' + [Uri]::EscapeDataString($name)", 0)]
    public void PowerShellScriptCallsRejectUnknownTools(string source, int count) =>
        Assert.Equal(count, ScriptToolCalls.Check("scripts/example.ps1", source, new HashSet<string>()).Count);

    [Theory]
    [InlineData("py", "call('RemovedTool', {})")]
    [InlineData("ps1", "Call 'RemovedTool' @{}")]
    public void ScriptCallCommandScansPythonAndPowerShellFiles(string extension, string source)
    {
        using var tree = new StaticTree();
        tree.Copy("src/Core/Logic/ModelContextProtocol/ToolProfiles.resx");
        tree.Write("eng/scripts/probe." + extension, source);
        Assert.Equal(1, ScriptToolCalls.Run(tree.Root));
        tree.Write("eng/scripts/probe." + extension, source.Replace("RemovedTool", "GetSessionState", StringComparison.Ordinal));
        Assert.Equal(0, ScriptToolCalls.Run(tree.Root));
    }

    [Fact]
    public void ScriptJsonPlansAndHistoricalAllowlist()
    {
        const string source = "{\"steps\":[{\"tool\":\"missing\",\"args\":{}},{\"name\":\"known\",\"arguments\":{}}]}";
        Assert.Single(ScriptToolCalls.Check("scripts/plans/example.json", source, new HashSet<string> { "known" }));
        Assert.Empty(ScriptToolCalls.Check(ScriptToolCalls.DataAllowlist[0], source, new HashSet<string>()));
    }

}

// Only the upstream project's dependency string arrays are consumed. Reject
// unfamiliar array syntax instead of silently omitting a runtime dependency.
internal static class ProjectDependencies
{
    internal static string[] Read(string source)
    {
        var dependencies = new List<string>();
        var table = "";
        var index = 0;
        while (index < source.Length)
        {
            var end = source.IndexOf('\n', index);
            if (end < 0) end = source.Length;
            var line = source[index..end].Trim();
            if (line.StartsWith('[')) table = line.Split('#', 2)[0].Trim();
            var match = Regex.Match(line, @"\A(dependencies|opcua|web)\s*=\s*");
            if (match.Success && (table == "[project]" && match.Groups[1].Value == "dependencies" || table == "[project.optional-dependencies]" && match.Groups[1].Value is "opcua" or "web"))
            {
                var opening = index + source[index..end].IndexOf('=') + 1;
                var result = ReadArray(source, opening);
                dependencies.AddRange(result.Rows);
                index = result.End;
            }
            else index = end;
            if (index < source.Length && source[index] == '\n') index++;
        }
        return dependencies.Where(d => !d.StartsWith("plc-", StringComparison.Ordinal)).ToArray();
    }
    private static (List<string> Rows, int End) ReadArray(string source, int cursor)
    {
        var rows = new List<string>();
        void Space()
        {
            while (cursor < source.Length)
            {
                if (char.IsWhiteSpace(source[cursor])) cursor++;
                else if (source[cursor] == '#') { while (cursor < source.Length && source[cursor] != '\n') cursor++; }
                else break;
            }
        }
        Space();
        if (cursor >= source.Length || source[cursor++] != '[') throw new ReleaseException("Expected TOML dependency string array");
        Space();
        while (cursor < source.Length && source[cursor] != ']')
        {
            var quote = source[cursor++];
            if (quote is not ('\'' or '"') || cursor + 1 < source.Length && source[cursor] == quote && source[cursor + 1] == quote) throw new ReleaseException("Unsupported TOML dependency string syntax");
            var text = new StringBuilder();
            while (cursor < source.Length && source[cursor] != quote)
            {
                var c = source[cursor++];
                if (c is '\r' or '\n') throw new ReleaseException("Unterminated TOML dependency string");
                if (c == '\\' && quote == '"')
                {
                    if (cursor >= source.Length) throw new ReleaseException("Unterminated TOML escape");
                    var escape = source[cursor++];
                    if (escape is 'u' or 'U')
                    {
                        var width = escape == 'u' ? 4 : 8;
                        if (cursor + width > source.Length || !Regex.IsMatch(source.Substring(cursor, width), "\\A[0-9a-fA-F]+\\z")) throw new ReleaseException("Invalid TOML Unicode escape");
                        text.Append(char.ConvertFromUtf32(Convert.ToInt32(source.Substring(cursor, width), 16))); cursor += width;
                    }
                    else text.Append(escape switch { 'b' => '\b', 't' => '\t', 'n' => '\n', 'f' => '\f', 'r' => '\r', '"' => '"', '\\' => '\\', _ => throw new ReleaseException("Invalid TOML escape") });
                }
                else text.Append(c);
            }
            if (cursor >= source.Length) throw new ReleaseException("Unterminated TOML dependency string");
            cursor++; rows.Add(text.ToString()); Space();
            if (cursor < source.Length && source[cursor] == ',') { cursor++; Space(); }
            else if (cursor >= source.Length || source[cursor] != ']') throw new ReleaseException("Expected comma in TOML dependency array");
        }
        if (cursor >= source.Length) throw new ReleaseException("Unterminated TOML dependency array");
        return (rows, ++cursor);
    }
}
