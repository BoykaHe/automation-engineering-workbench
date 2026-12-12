using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-5D: product sources are compiled once, so no project needs an extern alias to tell two copies apart.
public sealed class TestAliasSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);

    // Built from parts so this contract does not name the removed alias itself.
    private static readonly string WorkbenchLogicAlias = "Plc" + "Rendering";

    private static readonly string[] ProcessHelpers = ["Core/Shared/LocalProcess.cs", "Core/Shared/ProcessArguments.cs"];

    private static IEnumerable<string> Files(string directory, params string[] patterns) =>
        patterns.SelectMany(pattern => Directory.EnumerateFiles(Path.Combine(Root, directory), pattern, SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder));

    // Evaluated through MSBuild for every target framework, so a link that a props or targets import adds is seen too.
    private static string[] CompiledSources(string project)
    {
        JsonNode Evaluate(params string[] arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, WorkingDirectory = Root };
            foreach (var argument in new[] { "msbuild", Path.Combine(Root, project), "-nologo", "-nodeReuse:false" }.Concat(arguments))
                start.ArgumentList.Add(argument);
            var process = ProcessDeadline.Capture(start, 120000);
            Assert.True(process.ExitCode == 0, project + " evaluation failed: " + process.StandardError + process.StandardOutput);
            return JsonNode.Parse(process.StandardOutput)!;
        }
        // Two properties keep the output JSON (one property prints its bare value).
        var outer = Evaluate("-getProperty:TargetFrameworks", "-getProperty:TargetFramework")["Properties"]!;
        var frameworks = ((string?)outer["TargetFrameworks"] is { Length: > 0 } list ? list : (string?)outer["TargetFramework"] ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.NotEmpty(frameworks);
        return frameworks.SelectMany(framework => Evaluate("-p:TargetFramework=" + framework, "-getItem:Compile")["Items"]!["Compile"]!
                .AsArray().Select(item => Path.GetRelativePath(Root, (string)item!["FullPath"]!).Replace('\\', '/')))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void No_project_or_source_declares_the_workbench_logic_alias()
    {
        var offenders = new[] { "src", "tests", "eng" }
            .SelectMany(directory => Files(directory, "*.cs", "*.csproj", "*.props", "*.targets"))
            .Where(path => File.ReadAllText(Path.Combine(Root, path)).Contains(WorkbenchLogicAlias, StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_process_helpers_are_compiled_by_core_protocol_and_not_by_logic_or_workbench_core()
    {
        foreach (string helper in ProcessHelpers)
        {
            Assert.Contains("src/" + helper, CompiledSources("src/Core/Protocol/TiaMcp.Core.Protocol.csproj"));
            Assert.DoesNotContain("src/" + helper, CompiledSources("src/Core/Logic/TiaMcp.Logic.csproj"));
            Assert.DoesNotContain("src/" + helper, CompiledSources("src/Workbench/Core/TiaOpenness.Core.csproj"));
        }
    }

    // ARCH-TAIL-1b: a source that one referenced project owns lives in that project and is compiled once.
    [Fact]
    public void Single_owner_sources_live_in_their_owning_project()
    {
        string[] gui = CompiledSources("src/Workbench/App/TiaOpenness.Gui.csproj");
        Assert.Contains("src/Workbench/Core/Environment/WindowsFirewallRule.cs", CompiledSources("src/Workbench/Core/TiaOpenness.Core.csproj"));
        Assert.DoesNotContain(gui, path => path.EndsWith("/WindowsFirewallRule.cs", StringComparison.Ordinal));
        Assert.Contains("src/Core/Logic/ModelContextProtocol/ToolUsageCatalog.cs", CompiledSources("src/Core/Logic/TiaMcp.Logic.csproj"));
        foreach (string moved in new[] { "ToolUsageCatalog.cs", "ToolUsageData.json", "WindowsFirewallRule.cs" })
            Assert.False(File.Exists(Path.Combine(Root, "src/Core/Shared", moved)), moved);
        Assert.False(Directory.Exists(Path.Combine(Root, "src/Core/Shared/Host")));
    }

    // ARCH-5D-4: the remaining aliases are fixture families (one test process needs two builds of the same type names, which is what
    // extern alias is for). ARCH-TAIL-1f removed the plcsim alias: TiaMcp.PlcSimAdvanced exposes no type that the worker also sees.
    // The set only shrinks: a new alias needs the maintainer's approval.
    private static readonly string[] AllowedAliasDeclarations =
    [
        // PlcWorker.FaultFixture builds the worker slice against two stand-in builds.
        "tests/TestFixtures/TiaMcp.PlcWorker.FaultFixture/TiaMcp.PlcWorker.FaultFixture.csproj|nativewrites|TiaMcp.NativeWrites.Fixture",
        // One test talks to several builds of the engine slice that each define the same types.
        "tests/Openness/TiaMcp.Adapters.Contracts.Tests/TiaMcp.Adapters.Contracts.Tests.csproj|caxfixture|TiaMcp.CaxTransfer.Fixture",
        "tests/Openness/TiaMcp.Adapters.Contracts.Tests/TiaMcp.Adapters.Contracts.Tests.csproj|legacycax|TiaMcp.CaxLegacy.Fixture",
        "tests/Openness/TiaMcp.Adapters.Contracts.Tests/TiaMcp.Adapters.Contracts.Tests.csproj|plcpathfixture|TiaMcp.PlcPath.Fixture",
        "tests/Openness/TiaMcp.Adapters.Contracts.Tests/TiaMcp.Adapters.Contracts.Tests.csproj|unifiedworkerfixture|TiaMcp.UnifiedWorker.Fixture",
        // The real SDK's exception types next to the project's stand-ins.
        "tests/Openness/TiaMcp.VciExport.Net48.Tests/TiaMcp.VciExport.Net48.Tests.csproj|vciSdk|Siemens.Engineering",
        "tests/Openness/TiaMcp.VerifiedImport.Net48.Tests/TiaMcp.VerifiedImport.Net48.Tests.csproj|plcpathfixture|TiaMcp.PlcPath.Fixture",
        // FoundationHost.Tests uses fixture builds next to the host. offlinefixture is the offline fixture's own partial McpServer, which
        // cannot be replaced by a reference to the real ToolPipeline without changing the class under test.
        "tests/Host/TiaMcp.FoundationHost.Tests/TiaMcp.FoundationHost.Tests.csproj|adaptertests|TiaMcp.Adapters.Contracts.Tests",
        "tests/Host/TiaMcp.FoundationHost.Tests/TiaMcp.FoundationHost.Tests.csproj|offlinefixture|TiaMcp.Offline.Fixtures",
        "tests/Host/TiaMcp.FoundationHost.Tests/TiaMcp.FoundationHost.Tests.csproj|plcpathfixture|TiaMcp.PlcPath.Fixture",
        "tests/Host/TiaMcp.FoundationHost.Tests/TiaMcp.FoundationHost.Tests.csproj|validationfixture|TiaMcp.UnifiedWorker.Fixture",
    ];

    // Ratchet: source files per alias measured on 2026-12-10 (34 test files; the 2 product plcsim files lost the alias in ARCH-TAIL-1f).
    // A count may fall, never rise.
    private static readonly Dictionary<string, int> MaximumAliasFiles = new(StringComparer.Ordinal)
    {
        ["adaptertests"] = 19, ["caxfixture"] = 1, ["offlinefixture"] = 3, ["legacycax"] = 1, ["nativewrites"] = 2,
        ["plcpathfixture"] = 9, ["unifiedworkerfixture"] = 1, ["validationfixture"] = 2, ["vciSdk"] = 1,
    };

    // Directories that hold test sources without a project of their own: linked helpers and the root of a project family.
    // Only tests/Shared holds helper folders; the other two roots exempt their own loose files, not their sub-folders.
    private static readonly string[] SharedTestRoots = ["tests/Shared"];

    private static readonly string[] LooseTestRoots = ["tests/Workbench", "tests/Openness/TiaMcp.Adapters.Native.Tests"];

    private static readonly string[] RetiredTestFolders =
        ["tests/Host/TiaMcp.Engine.Tests", "tests/Host/TiaMcp.Engine.PlcExchange.Tests", "tests/Host/Windows",
            "tests/FoundationHost/TiaMcp.Engine.Tests", "tests/FoundationHost/TiaMcp.Engine.PlcExchange.Tests", "tests/FoundationHost/Windows"];

    private static readonly Regex ExternAlias = new(@"^[ \t]*extern[ \t]+alias[ \t]+(\w+)[ \t]*;", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static Dictionary<string, string[]> AliasFiles() =>
        new[] { "src", "tests", "eng" }.SelectMany(directory => Files(directory, "*.cs"))
            .SelectMany(path => ExternAlias.Matches(File.ReadAllText(Path.Combine(Root, path)))
                .Select(match => (Alias: match.Groups[1].Value, Path: path)).Distinct())
            .GroupBy(pair => pair.Alias, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Path).Order(StringComparer.Ordinal).ToArray());

    // Aliases as an attribute or as a child element, on a project, assembly or package reference.
    private static readonly Regex ReferenceElement = new(
        @"<(?:ProjectReference|Reference|PackageReference)\b(?:[^>]*/>|[^>]*>.*?</(?:ProjectReference|Reference|PackageReference)>)",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static string[] AliasDeclarations() =>
        new[] { "src", "tests", "eng" }.SelectMany(directory => Files(directory, "*.csproj", "*.props", "*.targets"))
            .SelectMany(path => ReferenceElement.Matches(File.ReadAllText(Path.Combine(Root, path))).Select(element =>
            {
                var include = Regex.Match(element.Value, "\\b(?:Include|Update)=\"([^\"]*)\"");
                var aliases = Regex.Match(element.Value, "\\bAliases=\"([^\"]*)\"|<Aliases>([^<]*)</Aliases>");
                return (Path: path, Include: include.Groups[1].Value.Replace('\\', '/'),
                    Aliases: aliases.Success ? aliases.Groups[1].Success ? aliases.Groups[1].Value : aliases.Groups[2].Value : null);
            }).Where(reference => reference.Aliases is not null)
            .SelectMany(reference => reference.Aliases!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(alias => alias != "global").Select(alias =>
                    path + "|" + alias + "|" + Regex.Replace(reference.Include[(reference.Include.LastIndexOf('/') + 1)..], @"\.csproj$", ""))))
            .Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void The_declared_aliases_are_exactly_the_allow_listed_fixture_aliases()
    {
        Assert.Equal(AllowedAliasDeclarations.Order(StringComparer.Ordinal), AliasDeclarations());
    }

    [Fact]
    public void Every_extern_alias_in_a_source_is_declared_by_a_project_that_compiles_it_and_never_exceeds_its_measured_count()
    {
        var used = AliasFiles();
        Assert.Empty(used.Keys.Except(MaximumAliasFiles.Keys, StringComparer.Ordinal));
        var compiled = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var alias in used)
        {
            var projects = AllowedAliasDeclarations.Select(row => row.Split('|')).Where(row => row[1] == alias.Key)
                .Select(row => row[0]).Where(row => row.EndsWith(".csproj", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(projects);
            foreach (var project in projects) if (!compiled.ContainsKey(project)) compiled[project] = CompiledSources(project);
            foreach (var file in alias.Value)
                Assert.True(projects.Any(project => compiled[project].Contains(file, StringComparer.Ordinal)),
                    file + " declares extern alias " + alias.Key + " but no project that declares the alias compiles it");
        }
        foreach (var alias in used)
            Assert.True(alias.Value.Length <= MaximumAliasFiles[alias.Key],
                alias.Key + " is used by " + alias.Value.Length + " files: " + string.Join(", ", alias.Value));
    }

    [Fact]
    public void Every_test_folder_with_sources_belongs_to_a_project_or_is_a_listed_shared_root()
    {
        var orphans = Files("tests", "*.cs").Select(path => path[..path.LastIndexOf('/')]).Distinct(StringComparer.Ordinal)
            .Where(directory => !LooseTestRoots.Contains(directory) && !SharedTestRoots.Any(shared =>
                directory == shared || directory.StartsWith(shared + "/", StringComparison.Ordinal)))
            .Where(directory =>
            {
                // A project must sit in the folder or in an ancestor below tests/<area>.
                for (var current = directory; current.Count(character => character == '/') >= 2; current = current[..current.LastIndexOf('/')])
                    if (Directory.EnumerateFiles(Path.Combine(Root, current), "*.csproj").Any()) return false;
                return true;
            }).Order(StringComparer.Ordinal).ToArray();
        Assert.Empty(orphans);
    }

    [Fact]
    public void The_retired_test_folders_hold_no_files()
    {
        foreach (var folder in RetiredTestFolders)
            Assert.True(!Directory.Exists(Path.Combine(Root, folder)) || !Files(folder, "*").Any(), "Retired test folder still has files: " + folder);
    }
}
