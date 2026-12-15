using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.BuildCommon;
using TiaMcp.Tests.Shared;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-6C-2 (ADR 0056 "构建输出只有一个根"): every repository project builds into artifacts/ through eng/msbuild/ArtifactsOutput.props,
// imported before Sdk.props by the four props roots. The evaluation covers every project of the solution, the 16 release traversal rows
// with their keys and every test fixture project; the per-release adapter and PlcWorker get one pivot per key.
public sealed class ArtifactsOutputSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static readonly string Artifacts = Path.Combine(Root, ProjectOutputs.ArtifactsFolder) + Path.DirectorySeparatorChar;
    private const string Traversal = "eng/msbuild/TiaReleases.proj";
    private const string Snippets = "content/reference/siemens-code-snippets/";

    // Projects whose OutputPath is not artifacts/bin/..., each with its declared folder and reason (ARCH-6C constraint 1: "each exception
    // justified and pinned by a check"). Their intermediate files and restore assets are still under artifacts/obj.
    private static readonly Dictionary<string, (string OutputPath, string Reason)> Exceptions = new(StringComparer.Ordinal)
    {
        ["src/Tooling/Updater/TiaMcp.Updater.csproj"] = ("bin-build/updater/", "the project sets OutputPath to bin-build/updater, the folder prepare and "
            + "the bundle manifest read the updater from (bin-build/ stays a development root, D-C1)"),
    };

    private static string Relative(string path) => Path.GetRelativePath(Root, path).Replace('\\', '/');

    // Every tracked project file except the third-party snippets (their own test pins that nothing builds them).
    private static string[] BuiltProjects() => Tracked("*.csproj").Where(path => !path.StartsWith(Snippets, StringComparison.Ordinal))
        .Order(StringComparer.Ordinal).ToArray();

    private static IEnumerable<(string Project, string Key)> ReleaseRows() => XDocument.Load(Path.Combine(Root, Traversal))
        .Descendants("TiaReleaseProject").Select(row => (((string)row.Attribute("Include")!).Replace("$(_TiaReleaseRoot)", "", StringComparison.Ordinal),
            (string)row.Attribute("TiaReleaseKey")!));

    private static IEnumerable<string> Tracked(params string[] patterns)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = Root, UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var argument in new[] { "ls-files", "-z", "--" }.Concat(patterns)) start.ArgumentList.Add(argument);
        using var git = System.Diagnostics.Process.Start(start)!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static readonly Lazy<IReadOnlyList<ArtifactsProbe.Row>> Rows = new(() =>
    {
        // The adapter and the PlcWorker are evaluated as their 16 keyed traversal rows; every other project once without properties.
        var keyed = ReleaseRows().Select(row => row.Project).ToHashSet(StringComparer.Ordinal);
        var requests = BuiltProjects().Where(project => !keyed.Contains(project))
            .Select(project => new ArtifactsProbe.Request(Path.Combine(Root, project)))
            .Concat(ReleaseRows().Select(row => new ArtifactsProbe.Request(Path.Combine(Root, row.Project), "Configuration=Release;TiaReleaseKey=" + row.Key)))
            .ToArray();
        return ArtifactsProbe.Evaluate(Root, requests);
    });

    private static string Expected(ArtifactsProbe.Row row, string folder, bool multiTarget) =>
        Artifacts + folder + Path.DirectorySeparatorChar + row.ArtifactsProjectName + Path.DirectorySeparatorChar
        + ProjectOutputs.Pivot(row.Request.Properties.Contains("Configuration=Release", StringComparison.Ordinal) ? "Release" : "Debug",
            multiTarget ? row.TargetFramework : null) + Path.DirectorySeparatorChar;

    [Fact]
    public void Every_project_builds_into_artifacts_with_the_sdk_pivot()
    {
        var rows = Rows.Value;
        Assert.Equal(BuiltProjects(), rows.Select(row => Relative(row.Request.Project)).Distinct().Order(StringComparer.Ordinal));
        Assert.All(Tracked("*.csproj").Except(BuiltProjects()), project => Assert.StartsWith(Snippets, project, StringComparison.Ordinal));
        var multiTargeted = rows.GroupBy(row => row.Request).Where(group => group.Select(row => row.TargetFramework).Distinct().Count() > 1)
            .Select(group => group.Key).ToHashSet();
        string Output(ArtifactsProbe.Row row) => Exceptions.TryGetValue(Relative(row.Request.Project), out var exception)
            ? Path.GetFullPath(Path.Combine(Root, exception.OutputPath)) : Expected(row, ProjectOutputs.OutputFolder, multiTargeted.Contains(row.Request));
        var failures = rows.Where(row => row.UseArtifactsOutput != "true"
                || !string.Equals(row.OutputPath, Output(row), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(row.IntermediateOutputPath, Expected(row, ProjectOutputs.IntermediateFolder, multiTargeted.Contains(row.Request)),
                    StringComparison.OrdinalIgnoreCase)
                || !row.ProjectAssetsFile.StartsWith(Artifacts + ProjectOutputs.IntermediateFolder + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
            .Select(row => Relative(row.Request.Project) + " [" + row.Request.Properties + "|" + row.TargetFramework + "]: UseArtifactsOutput="
                + row.UseArtifactsOutput + " OutputPath=" + row.OutputPath + " IntermediateOutputPath=" + row.IntermediateOutputPath).ToArray();
        Assert.True(failures.Length == 0, "Outside artifacts/ or not the SDK pivot:\n" + string.Join("\n", failures));
        Assert.All(Exceptions, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value.Reason), pair.Key));
    }

    // The tables name projects and pivots by hand (ProjectOutputs/TestPaths callers, BundleLayout.DevelopmentOutput, MSBuild and Python
    // anchors, ReleaseTestStage.RegisteredOutput for every registered suite). Each name must be an evaluated artifacts project name with
    // the pivot the table assumes: single-targeted unless the caller names a framework.
    private static readonly Regex[] NameSites =
    [
        new(@"(?<!\w)Directory\(\s*""(?<name>[^""]+)""\s*,\s*""\w+""(?:\s*,\s*""(?<framework>[^""]+)"")?"),
        new(@"TestPaths\.ProjectOutput\(\s*""(?<name>[^""]+)""\s*,\s*[^,)]+\)"),
        new(@"TestPaths\.MultiTargetOutput\(\s*""(?<name>[^""]+)""\s*,\s*""\w+""\s*,\s*""(?<framework>[^""]+)"""),
        new(@"ReleaseProjectName\(\s*""(?<name>[^""]+)"""),
        new(@"ReleaseOutput\(\s*""(?<name>[^""]+)"""),
        new(@"ReleaseOutputUnder\(\s*(?:[^,()]|\([^()]*\))+,\s*""(?<name>[^""]+)"""),
        new(@"(?<!\w)WorkerFixture\(\s*""(?<name>[^""]+)"""),
        new(@"new DevelopmentOutput\(""(?<name>[^""]+)"""),
        new(@"(?:artifacts|\$\(ArtifactsPath\))[/\\]bin[/\\](?<name>[A-Za-z][\w.]*?)[/\\](?:release|debug|\$\(Configuration)"),
    ];

    private static IEnumerable<(string Name, string? Framework, string Site)> HardCodedNames()
    {
        var files = Tracked("eng/*.cs", "src/*.cs", "tests/Shared/*.cs", "tests/Host/*.cs", "tests/Openness/*.cs", "tests/Tooling/*.cs",
                "tests/Channels/*.cs", "*.csproj", "*.props", "*.targets", "eng/scripts/*.py")
            .Where(path => !path.StartsWith(Snippets, StringComparison.Ordinal) && !path.EndsWith("BundleLayoutTests.cs", StringComparison.Ordinal)
                && !path.EndsWith("BundleRootTests.cs", StringComparison.Ordinal) && !path.EndsWith("WorkbenchControlHostTests.cs", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var text = File.ReadAllText(Path.Combine(Root, file));
            foreach (var site in NameSites)
                foreach (Match match in site.Matches(text))
                    yield return (match.Groups["name"].Value, match.Groups["framework"].Success ? match.Groups["framework"].Value : null, file);
        }
        foreach (var suite in System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "tests/test-suites.json")))!.AsObject())
            yield return (Path.GetFileNameWithoutExtension(suite.Value!["project"]!.GetValue<string>()), null, "tests/test-suites.json:" + suite.Key);
    }

    [Fact]
    public void Hard_coded_project_names_are_evaluated_names_with_the_assumed_pivot()
    {
        var rows = Rows.Value;
        var keys = ReleaseRows().Select(row => row.Key).Distinct().ToArray();
        var names = HardCodedNames().ToArray();
        foreach (var sentinel in new[] { "TiaMcp.FoundationHost", "NativeCallWeaver", "TiaOpenness.Gui", "TiaMcp.Harness", "TiaMcp.FoundationHost.Tests",
            "TiaOpenness.Configuration.Tests", "Fixture", "TiaMcp.PlcWorker.FaultFixture", "TiaMcp.WriteGuard", "TiaMcp.ReleaseTool" })
            Assert.Contains(names, name => name.Name == sentinel);
        var failures = new List<string>();
        foreach (var (name, framework, site) in names)
        {
            // The adapter and the PlcWorker are named per release key (ReleaseProjectName / ReleaseOutput / "<name>." + key).
            var expanded = name is "TiaMcp.PlcWorker" or "TiaMcp.Adapter" || name.EndsWith('.')
                ? keys.Select(key => name.TrimEnd('.') + "." + key).ToArray() : [name];
            foreach (var expected in expanded)
            {
                var matching = rows.Where(row => row.ArtifactsProjectName == expected).ToArray();
                var frameworks = matching.Select(row => row.TargetFramework).Distinct().ToArray();
                if (matching.Length == 0) failures.Add(site + ": " + expected + " is not an evaluated artifacts project name");
                else if (framework == null ? frameworks.Length != 1 : !frameworks.Contains(framework, StringComparer.OrdinalIgnoreCase)
                    || frameworks.Length < 2)
                    failures.Add(site + ": " + expected + " pivot assumes " + (framework ?? "a single framework") + ", evaluated "
                        + string.Join(",", frameworks));
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Distinct()));
    }

    [Fact]
    public void Distinct_projects_never_share_an_artifacts_project_name()
    {
        var clashes = Rows.Value.GroupBy(row => row.ArtifactsProjectName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(row => row.Request.Project).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(group => group.Key + ": " + string.Join(", ", group.Select(row => Relative(row.Request.Project)).Distinct())).ToArray();
        Assert.True(clashes.Length == 0, string.Join("\n", clashes));
    }

    [Theory]
    [InlineData("src/Openness/Adapters/TiaMcp.Adapter.csproj", "TiaMcp.Adapter")]
    [InlineData("src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj", "TiaMcp.PlcWorker")]
    public void Each_release_row_has_its_own_outputs_and_restore_assets(string project, string name)
    {
        var rows = Rows.Value.Where(row => Relative(row.Request.Project) == project && row.Request.Properties.Contains("TiaReleaseKey=",
            StringComparison.Ordinal)).ToArray();
        var keys = XDocument.Load(Path.Combine(Root, "eng/msbuild/TiaReleases.props")).Descendants("TiaRelease")
            .Select(row => (string)row.Attribute("Include")!).ToArray();
        Assert.Equal(9, keys.Length);
        Assert.Equal(keys, rows.Select(row => row.Request.Properties.Split("TiaReleaseKey=")[1]));
        Assert.All(rows.Zip(keys), pair => Assert.Equal(ProjectOutputs.ReleaseProjectName(name, pair.Second), pair.First.ArtifactsProjectName));
        foreach (var property in new Func<ArtifactsProbe.Row, string>[] { row => row.OutputPath, row => row.IntermediateOutputPath,
            row => row.ProjectAssetsFile })
            Assert.Equal(9, rows.Select(property).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        if (name == "TiaMcp.PlcWorker")
            Assert.All(rows.Zip(keys), pair => Assert.Equal(Path.GetFullPath(Path.Combine(Root, ProjectOutputs.PlcWorker(pair.Second)))
                + Path.DirectorySeparatorChar, pair.First.OutputPath, ignoreCase: true));
    }

    [Fact]
    public void Release_restore_stays_serial()
    {
        var restore = XDocument.Load(Path.Combine(Root, Traversal)).Descendants("Target").Single(target => (string?)target.Attribute("Name") == "Restore")
            .Descendants("MSBuild").Single();
        Assert.Equal("false", (string?)restore.Attribute("BuildInParallel"));
    }

    [Fact]
    public void A_plc_worker_fixture_root_is_its_own_artifacts_root()
    {
        var fixture = Path.Combine(Root, "bin-build", "artifacts-probe", "sdk");
        var row = Assert.Single(ArtifactsProbe.Evaluate(Root, [new(Path.Combine(Root, "src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj"),
            "Configuration=Release;TiaReleaseKey=21;TiaMcpPlcWorkerFixtureRoot=" + fixture)]));
        Assert.Equal(Path.GetFullPath(Path.Combine(Root, ProjectOutputs.PlcWorker("21", fixture))) + Path.DirectorySeparatorChar, row.OutputPath,
            ignoreCase: true);
        Assert.StartsWith(fixture + Path.DirectorySeparatorChar, row.IntermediateOutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(fixture + Path.DirectorySeparatorChar, row.ProjectAssetsFile, StringComparison.OrdinalIgnoreCase);
    }

    // Throwaway projects that tests and gates generate under bin-build/ (no repository project lives there) keep the SDK's own bin/obj
    // beside them: their tests read those folders, and their names never enter the repository's artifacts/.
    [Fact]
    public void Throwaway_projects_under_bin_build_keep_their_own_output_folders()
    {
        var directory = Path.Combine(Root, "bin-build", "artifacts-probe-" + Guid.NewGuid().ToString("N"), "Throwaway");
        Directory.CreateDirectory(directory);
        try
        {
            var project = Path.Combine(directory, "Throwaway.csproj");
            File.WriteAllText(project,
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            var row = Assert.Single(ArtifactsProbe.Evaluate(Root, [new(project)]));
            Assert.NotEqual("true", row.UseArtifactsOutput);
            Assert.StartsWith(directory + Path.DirectorySeparatorChar, row.OutputPath, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(directory + Path.DirectorySeparatorChar, row.IntermediateOutputPath, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(Path.GetDirectoryName(directory)!, true); }
        Assert.DoesNotContain(Tracked("bin-build/*"), path => path.EndsWith("proj", StringComparison.Ordinal));
    }

    // The four props roots import the switch before Sdk.props: Directory.Build.props files are imported by Sdk.props itself,
    // the adapter imports Adapter.Common.props ahead of its explicit Sdk.props import.
    [Theory]
    [InlineData("Directory.Build.props")]
    [InlineData("src/Workbench/Directory.Build.props")]
    [InlineData("src/Openness/PlcWorker/Directory.Build.props")]
    [InlineData("src/Openness/Adapters/build/Adapter.Common.props")]
    public void The_props_roots_import_the_switch(string file)
    {
        Assert.Contains(XDocument.Load(Path.Combine(Root, file)).Root!.Elements("Import"),
            import => ((string)import.Attribute("Project")!).EndsWith("eng/msbuild/ArtifactsOutput.props", StringComparison.Ordinal));
        var adapter = XDocument.Load(Path.Combine(Root, "src/Openness/Adapters/TiaMcp.Adapter.csproj")).Root!.Elements("Import")
            .Select(import => (string)import.Attribute("Project")!).ToList();
        Assert.True(adapter.IndexOf("build/Adapter.Common.props") < adapter.IndexOf("Sdk.props"));
    }

    // Third-party sample code kept as reference content (6A-2): no solution, project, traversal or release-tool command builds it, so its own
    // Directory.Build.props (which does not import the switch) never produces outputs.
    [Fact]
    public void The_siemens_code_snippets_are_built_by_no_project()
    {
        Assert.NotEmpty(Tracked(Snippets + "*.csproj"));
        var builders = Tracked("*.slnx", "*.slnf", "*.sln", "*.csproj", "*.proj", "*.props", "*.targets", "eng/release/*.cs", "eng/scripts/*.py")
            .Where(path => !path.StartsWith(Snippets, StringComparison.Ordinal))
            .Where(path => Regex.IsMatch(File.ReadAllText(Path.Combine(Root, path)), @"siemens-code-snippets[/\\](?:src|Directory\.Build)"))
            .ToArray();
        Assert.Empty(builders);
        Assert.DoesNotContain(XDocument.Load(Path.Combine(Root, Snippets + "Directory.Build.props")).Descendants("Import"),
            import => ((string?)import.Attribute("Project") ?? "").Contains("ArtifactsOutput", StringComparison.Ordinal));
    }
}
