using System.Text.Json;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

[Trait("Category", "StaticChecks")]
public sealed class AnalyzerWarningTests
{
    private const string Source = "internal class C { void M() { throw new System.Exception(\"fixture\"); } }\n";
    private static AnalyzerWarning Warning(StaticTree tree, string source = Source, string rule = "CA2201")
    {
        var start = source.IndexOf("new System.Exception", StringComparison.Ordinal);
        var line = source[..start].Count(c => c == '\n') + 1;
        var column = start - source.LastIndexOf('\n', start) ;
        return AnalyzerWarnings.Describe(tree.Root, "src/C.cs", line, column, line, column + "new System.Exception".Length, rule, "Fixture warning", source);
    }

    private static AnalyzerWarningCollection Collection(params AnalyzerWarning[] entries) => new(entries, new HashSet<string> { "src/C.cs" });

    [Fact]
    public void ReportDirectoriesMayLeaveTheCheckoutButMustBeLocal()
    {
        // check-all -Clean builds in a detached checkout and writes its reports into the caller's output directory.
        using var tree = new StaticTree(); using var outside = new StaticTree();
        var reports = Path.Combine(outside.Root, "check-all", "build", "analyzer-warnings");
        Assert.Equal(Path.GetFullPath(reports), AnalyzerWarnings.LocalDirectory(reports));
        AnalyzerWarnings.RememberDirectory(tree.Root, reports);
        Assert.Equal(Path.GetFullPath(reports), AnalyzerWarnings.DefaultDirectory(tree.Root));
        var inside = Path.Combine(tree.Root, "bin-build", "analyzer-warnings", "observed");
        AnalyzerWarnings.RememberDirectory(tree.Root, inside);
        Assert.Equal("bin-build/analyzer-warnings/observed\n", File.ReadAllText(Path.Combine(tree.Root, "bin-build/analyzer-warnings/last-directory.txt")));
        // UNC network paths exist only on Windows; elsewhere the same text is an ordinary relative name.
        if (OperatingSystem.IsWindows()) Assert.Throws<ReleaseException>(() => AnalyzerWarnings.LocalDirectory(@"\\server\share\reports"));
        Assert.Throws<ReleaseException>(() => AnalyzerWarnings.LocalDirectory("https://example.invalid/reports"));
        // Source paths and reviewed data stay inside the repository.
        Assert.Throws<ReleaseException>(() => AnalyzerWarnings.RepositoryPath(tree.Root, reports));
    }

    [Fact]
    public void NewWarningFailsAndDisappearanceRequiresBaselineUpdate()
    {
        using var tree = new StaticTree(); tree.Write("src/C.cs", Source);
        var entry = Warning(tree) with { Reason = "test-fixture" };
        Assert.Empty(AnalyzerWarnings.Compare(tree.Root, Collection(entry), [entry], true));
        Assert.Contains(AnalyzerWarnings.Compare(tree.Root, Collection(entry), [], true), issue => issue.StartsWith("NEW "));
        Assert.Contains(AnalyzerWarnings.Compare(tree.Root, Collection(), [entry], true), issue => issue.StartsWith("STALE "));
    }

    [Fact]
    public void MovingLinesAndStatementsInTheSameMemberPreservesIdentity()
    {
        using var tree = new StaticTree(); tree.Write("src/C.cs", Source);
        var entry = Warning(tree) with { Reason = "test-fixture" };
        var moved = Warning(tree, Source.Replace("throw ", "\n        int x = 0;\n        throw ", StringComparison.Ordinal));
        Assert.Equal(entry.Fingerprint, moved.Fingerprint);
        Assert.NotEqual(entry.Line, moved.Line);
        Assert.Empty(AnalyzerWarnings.Compare(tree.Root, Collection(moved), [entry], true));
        var otherMember = Warning(tree, Source.Replace("M()", "N()", StringComparison.Ordinal));
        Assert.NotEqual(entry.Fingerprint, otherMember.Fingerprint);
        Assert.Contains(AnalyzerWarnings.Compare(tree.Root, Collection(otherMember), [entry], true), issue => issue.StartsWith("NEW "));
    }

    [Fact]
    public void DuplicateWarningsCannotConsumeTheSameReviewedAllowance()
    {
        using var tree = new StaticTree(); tree.Write("src/C.cs", Source);
        var entry = Warning(tree) with { Reason = "test-fixture" };
        Assert.Single(AnalyzerWarnings.Compare(tree.Root, Collection(entry, entry with { Line = 2 }), [entry], true));
    }

    [Fact]
    public void BuildCollectionsKeepDistinctMessagesAndMergeIdenticalLocations()
    {
        using var tree = new StaticTree(); var entry = Warning(tree) with { Contexts = ["release"] };
        var same = entry with { Contexts = ["debug"] };
        var other = Warning(tree, rule: "CA1416") with { Contexts = ["release"] };
        var combined = AnalyzerWarnings.Combine([Collection(entry), Collection(same, other)]);
        Assert.Equal(2, combined.Entries.Length);
        Assert.Equal(new[] { "debug", "release" }, combined.Entries.Single(e => e.Rule == entry.Rule).Contexts);
    }

    [Fact]
    public void CompleteBuildRequiresTheReviewedCompilationContext()
    {
        using var tree = new StaticTree(); tree.Write("src/C.cs", Source);
        var entry = Warning(tree) with { Reason = "test-fixture", Contexts = ["ordinary|C|net10.0|NET"] };
        var other = new AnalyzerWarningCollection([], new HashSet<string> { "src/C.cs" },
            new Dictionary<string, HashSet<string>> { ["src/C.cs"] = ["ordinary|Other|net10.0|NET"] });
        Assert.Empty(AnalyzerWarnings.Compare(tree.Root, other, [entry], false));
        Assert.Contains(AnalyzerWarnings.Compare(tree.Root, other, [entry], true),
            issue => issue == "Analyzer baseline warning context was not built: src/C.cs");
        var covered = other with { Coverage = new() { ["src/C.cs"] = ["ordinary|C|net10.0|NET"] } };
        Assert.Contains(AnalyzerWarnings.Compare(tree.Root, covered, [entry], true), issue => issue.StartsWith("STALE "));
    }

    [Fact]
    public void LegacyIntermediateDirectoryUsesTheSameCompilationContext()
    {
        using var tree = new StaticTree(); var reports = Reports(tree); Reports(tree, suffix: "b");
        var generated = tree.Write("obj/check-all/fixture.g.cs", "// generated\n");
        File.AppendAllText(Path.Combine(reports, "b.inputs"), generated + "|" + FileHash.Sha256(generated) + "\n");
        var collected = AnalyzerWarnings.Collect(tree.Root, reports);
        Assert.Equal(new[] { "ordinary|C.csproj|net10.0|NET" }, Assert.Single(collected.Entries).Contexts);
        Assert.Equal(new[] { "ordinary|C.csproj|net10.0|NET" }, collected.Coverage!["src/C.cs"]);
    }

    [Theory]
    [InlineData("../outside.cs")]
    [InlineData("src/../../outside.cs")]
    [InlineData("https://example.invalid/source.cs")]
    public void ExternalPathsAreRefused(string path)
    {
        using var tree = new StaticTree();
        Assert.Throws<ReleaseException>(() => AnalyzerWarnings.RepositoryPath(tree.Root, path));
    }

    [Fact]
    public void PartialBuildChecksCoveredFilesAndDeletionIsAlwaysStale()
    {
        using var tree = new StaticTree(); var path = tree.Write("src/C.cs", Source);
        var entry = Warning(tree) with { Reason = "pending-port", Retirement = "B9" };
        var partial = new AnalyzerWarningCollection([], []);
        Assert.Empty(AnalyzerWarnings.Compare(tree.Root, partial, [entry], false));
        Assert.NotEmpty(AnalyzerWarnings.Compare(tree.Root, partial, [entry], true));
        File.Delete(path);
        Assert.Contains(AnalyzerWarnings.Compare(tree.Root, partial, [entry], false), issue => issue.StartsWith("STALE "));
    }

    private static string Reports(StaticTree tree, bool warning = true, string suffix = "a")
    {
        var source = tree.Write("src/C.cs", Source);
        var entry = Warning(tree);
        var result = new { ruleId = entry.Rule, level = "warning", message = new { text = entry.Message },
            locations = new[] { new { physicalLocation = new { artifactLocation = new { uri = new Uri(source).AbsoluteUri },
                region = new { startLine = entry.Line, startColumn = entry.Column, endLine = entry.EndLine, endColumn = entry.EndColumn } } } } };
        tree.Write("reports/" + suffix + ".sarif",
            JsonSerializer.Serialize(new { version = "2.1.0", runs = new[] { new { results = warning ? new[] { result } : [] } } }));
        tree.Write("reports/" + suffix + ".inputs",
            "context|" + Path.Combine(tree.Root, "C.csproj") + "|net10.0|NET\n" + source + "|" + FileHash.Sha256(source) + "\n");
        return Path.Combine(tree.Root, "reports");
    }

    [Fact]
    public void FrameworkAndVariantReportsDeduplicateButChangedInputsFail()
    {
        using var tree = new StaticTree(); var reports = Reports(tree); Reports(tree, suffix: "b");
        Assert.Single(AnalyzerWarnings.Collect(tree.Root, reports).Entries);
        tree.Write("src/C.cs", "\n" + Source);
        Assert.Throws<ReleaseException>(() => AnalyzerWarnings.Collect(tree.Root, reports));
    }

    [Theory]
    [InlineData("accepted", 0)]
    [InlineData("rejected", 1)]
    public void OnlyAcceptedSuppressionsAreAbsentFromCompilerWarnings(string status, int expected)
    {
        using var tree = new StaticTree(); var reports = Reports(tree);
        var path = Path.Combine(reports, "a.sarif");
        var data = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        data["runs"]![0]!["results"]![0]!["suppressions"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["kind"] = "inSource", ["status"] = status });
        File.WriteAllText(path, data.ToJsonString());
        Assert.Equal(expected, AnalyzerWarnings.Collect(tree.Root, reports).Entries.Length);
    }

    [Fact]
    public void ReportsOutsideTheCheckoutAreCollectedButTheirSourcesStayInside()
    {
        // check-all -Clean compiles a detached checkout and collects the reports from the caller's output directory.
        using var outside = new StaticTree(); using var tree = new StaticTree();
        var external = Path.Combine(outside.Root, "check-all", "build", "analyzer-warnings");
        Directory.CreateDirectory(Path.GetDirectoryName(external)!);
        Directory.Move(Reports(tree), external);
        Assert.Single(AnalyzerWarnings.Collect(tree.Root, external).Entries);
        var receipt = Path.Combine(external, "a.inputs");
        var foreign = outside.Write("src/C.cs", Source);
        File.WriteAllText(receipt, File.ReadAllText(receipt).Replace(Path.Combine(tree.Root, "src/C.cs"), foreign));
        Assert.Throws<ReleaseException>(() => AnalyzerWarnings.Collect(tree.Root, external));
        Assert.Throws<ReleaseException>(() => AnalyzerWarnings.ReportFile(external, Path.Combine(outside.Root, "a.sarif")));
    }

    [Fact]
    public void TestSdkAuxiliaryInputCannotAuthorizeAnExternalWarning()
    {
        using var outside = new StaticTree(); using var tree = new StaticTree();
        var reports = Reports(tree);
        var template = outside.Write("microsoft.net.test.sdk/1/build/net10.0/Microsoft.NET.Test.Sdk.Program.cs",
            "// <auto-generated> SDK template </auto-generated>\n");
        File.AppendAllText(Path.Combine(reports, "a.inputs"), template + "|" + FileHash.Sha256(template) + "\n");
        Assert.Single(AnalyzerWarnings.Collect(tree.Root, reports).Entries);
        var path = Path.Combine(reports, "a.sarif");
        var data = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        data["runs"]![0]!["results"]![0]!["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"] = new Uri(template).AbsoluteUri;
        File.WriteAllText(path, data.ToJsonString());
        Assert.Throws<ReleaseException>(() => AnalyzerWarnings.Collect(tree.Root, reports));
    }

    [Theory]
    [InlineData("C:\\Users\\fixture\\AppData\\Local\\Temp\\dotnet\\runfile")]
    [InlineData("/home/fixture/.local/share/dotnet/runfile")]
    public void RunfileInputsRequireTheExactSdkLayoutAndProgram(string directory)
    {
        var prefix = directory + "/Probe-" + new string('a', 64) + "/obj/release/";
        Assert.Equal(directory.Replace('\\', '/'), AnalyzerWarnings.RunfileInputDirectory(prefix + "Probe.cs.GlobalUsings.g.cs"));
        Assert.Null(AnalyzerWarnings.RunfileInputDirectory("https://example.invalid/dotnet/runfile/Probe.cs"));
        Assert.Null(AnalyzerWarnings.RunfileInputDirectory(directory.Replace("dotnet", "../dotnet", StringComparison.Ordinal) + "/Probe.cs"));
        foreach (var file in new[] { "Probe.cs.GlobalUsings.g.cs", "Probe.cs.AssemblyInfo.cs", ".NETCoreApp,Version=v10.0.AssemblyAttributes.cs" })
            Assert.True(AnalyzerWarnings.RunfileInput(prefix + file, "scripts/Probe.cs", "net10.0", directory));
        foreach (var path in new[] { prefix + "source.cs", prefix + "../Probe.cs.GlobalUsings.g.cs",
            prefix.Replace("/obj/release/", "/bin/release/") + "Probe.cs.GlobalUsings.g.cs",
            prefix.Replace(new string('a', 64), "short") + "Probe.cs.GlobalUsings.g.cs" })
            Assert.False(AnalyzerWarnings.RunfileInput(path, "scripts/Probe.cs", "net10.0", directory));
        Assert.False(AnalyzerWarnings.RunfileInput(prefix + "Probe.cs.GlobalUsings.g.cs", "scripts/Other.cs", "net10.0", directory));
        Assert.False(AnalyzerWarnings.RunfileInput(prefix + ".NETCoreApp,Version=v9.0.AssemblyAttributes.cs", "Probe.cs", "net10.0", directory));
        Assert.False(AnalyzerWarnings.RunfileInput(prefix + "Probe.cs.GlobalUsings.g.cs", "Probe.cs", "net10.0", directory + "/other"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RunfileAuxiliaryInputCannotAuthorizeAnExternalWarning(bool windowsUri)
    {
        using var tree = new StaticTree(); var reports = Reports(tree);
        var name = "AnalyzerFixture" + Guid.NewGuid().ToString("N");
        // A compiler can use a different TEMP from preflight's checking process.
        var temporary = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "analyzer-sdk-" + Guid.NewGuid().ToString("N"))).FullName;
        var directory = Path.Combine(temporary, "dotnet/runfile", AnalyzerWarnings.RunfileProgramDirectory(Path.Combine(tree.Root, name + ".cs")));
        var template = Path.Combine(directory, "obj/release/" + name + ".cs.GlobalUsings.g.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(template)!);
        try
        {
            File.WriteAllText(template, "// <auto-generated/>\nglobal using System;\n");
            var receipt = Path.Combine(reports, "a.inputs");
            File.WriteAllText(receipt, File.ReadAllText(receipt).Replace("C.csproj", name + ".cs.csproj", StringComparison.Ordinal) +
                template + "|" + FileHash.Sha256(template) + "\n");
            var collected = AnalyzerWarnings.Collect(tree.Root, reports);
            Assert.Single(collected.Entries);
            Assert.DoesNotContain(collected.Sources, path => path.Contains("GlobalUsings", StringComparison.Ordinal));
            var path = Path.Combine(reports, "a.sarif");
            var data = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            var foreign = (windowsUri ? "file:///C:/Users/fixture/AppData/Local/Temp" : "file:///home/fixture/.local/share") +
                "/dotnet/runfile/" + name + "-" + new string('a', 64) + "/obj/release/" + name + ".cs.GlobalUsings.g.cs";
            data["runs"]![0]!["results"]![0]!["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"] = foreign;
            File.WriteAllText(path, data.ToJsonString());
            Assert.Throws<ReleaseException>(() => AnalyzerWarnings.Collect(tree.Root, reports));
            data["runs"]![0]!["results"]![0]!["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"] = new Uri(template).AbsoluteUri;
            File.WriteAllText(path, data.ToJsonString());
            Assert.Throws<ReleaseException>(() => AnalyzerWarnings.Collect(tree.Root, reports));
            Reports(tree, warning: false);
            File
                .WriteAllText(receipt, File.ReadAllText(receipt).Replace("C.csproj", name + ".cs.csproj", StringComparison.Ordinal) + template + "|"
                    + new string('0', 64) + "\n");
            Assert.Throws<ReleaseException>(() => AnalyzerWarnings.Collect(tree.Root, reports));
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }

    [Fact]
    public void ForeignRunfileInputsAreIgnoredButStaleInputsOfThisCheckoutStillFail()
    {
        using var tree = new StaticTree(); using var foreign = new StaticTree();
        var reports = Reports(tree);
        var program = "scripts/Probe.cs";
        var runfile = Path.Combine(tree.Root, "temp/dotnet/runfile");
        var ownDirectory = AnalyzerWarnings.RunfileProgramDirectory(Path.Combine(tree.Root, program));
        var foreignDirectory = AnalyzerWarnings.RunfileProgramDirectory(Path.Combine(foreign.Root, program));
        Assert.NotEqual(ownDirectory, foreignDirectory);
        var own = tree.Write("temp/dotnet/runfile/" + ownDirectory + "/obj/release/Probe.cs.AssemblyInfo.cs", "// generated input\n");
        var other = tree.Write("temp/dotnet/runfile/" + foreignDirectory + "/obj/release/Probe.cs.AssemblyInfo.cs", "// foreign generated input\n");
        var missing = Path.Combine(runfile, foreignDirectory, "obj/release/Probe.cs.GlobalUsings.g.cs");
        var receipt = Path.Combine(reports, "a.inputs");
        var original = File.ReadAllText(receipt).Replace("C.csproj", program + ".csproj", StringComparison.Ordinal);
        File
            .WriteAllText(receipt, original + other + "|" + new string('0', 64) + "\n" + missing + "|" + new string('0', 64) + "\n" + own + "|" + FileHash
                .Sha256(own) + "\n");
        Assert.True(File.Exists(other));
        Assert.False(File.Exists(missing));
        Assert.Single(AnalyzerWarnings.Collect(tree.Root, reports).Entries);
        File.AppendAllText(own, "// stale input\n");
        var error = Assert.Throws<ReleaseException>(() => AnalyzerWarnings.Collect(tree.Root, reports));
        Assert.Contains("Stale or invalid file-based SDK generated input: " + own, error.Message);
    }

    [Fact]
    public void FileProgramDiscoveryIncludesDirectivesAndUnprojectedStatements()
    {
        using var tree = new StaticTree();
        tree.Write("eng/scripts/a.cs", "Console.WriteLine(1);\n");
        tree.Write("eng/scripts/project/p.csproj", "<Project/>\n");
        tree.Write("eng/scripts/project/p.cs", "Console.WriteLine(1);\n");
        tree.Write("eng/scripts/project/app.cs", "#:property PublishAot=false\nConsole.WriteLine(1);\n");
        tree.Write("tests/test.cs", "#!/usr/bin/env dotnet\nConsole.WriteLine(1);\n");
        tree.Write("eng/scripts/obj/generated.cs", "Console.WriteLine(1);\n");
        tree.Write("content/scripts/operations/watch/watch.cs", "#:property PublishAot=false\nConsole.WriteLine(1);\n");
        tree.Write("content/reference/siemens-code-snippets/sample.cs", "#:property PublishAot=false\nConsole.WriteLine(1);\n");
        Assert.Equal(new[] { "content/scripts/operations/watch/watch.cs", "eng/scripts/a.cs", "eng/scripts/project/app.cs", "tests/test.cs" },
            FileBasedPrograms.Discover(tree.Root));
    }

    [Fact]
    public void OrdinaryScriptRunsLeaveCollectedReportsIdenticalAndPlantedWarningsFail()
    {
        using var tree = new StaticTree();
        tree.Copy(".editorconfig"); tree.Copy("eng/msbuild/CodeAnalysis.props"); tree.Copy("Directory.Build.props");
        tree.Copy("eng/msbuild/DependencyVersions.props"); tree.Copy("eng/msbuild/ReproducibleBuild.props");
        tree.Copy("eng/msbuild/ArtifactsOutput.props");
        tree.Copy("Directory.Packages.props");
        var config = tree.Write("offline.config", "<configuration><packageSources><clear /></packageSources></configuration>");
        var source = "#!/usr/bin/env dotnet\n#:property PublishAot=false\nConsole.WriteLine(1);\n";
        var program = tree.Write("scripts/fixture.cs", source);
        var reports = Path.Combine(tree.Root, "reports");
        var environment = new Dictionary<string, string?> { ["TIA_MCP_ANALYZER_REPORT_DIRECTORY"] = reports,
            ["RestoreConfigFile"] = config, ["NuGetAudit"] = "false", ["UseSharedCompilation"] = "false" };
        void Run(params string[] arguments) => ProcessRunner
            .RequireSuccess(ProcessRunner.Run("dotnet", arguments, tree.Root, environment), "Analyzer compilation fixture");
        void Build() => Run("build", program, "-c", "Release", "-p:TiaMcpCollectFileBasedPrograms=true");
        Build();
        var before = Directory.GetFiles(reports).ToDictionary(path => Path.GetFileName(path)!, FileHash.Sha256);
        Run("run", program, "--no-restore", "--", "fixture");
        var after = Directory.GetFiles(reports).ToDictionary(path => Path.GetFileName(path)!, FileHash.Sha256);
        Assert.Equal(before.OrderBy(pair => pair.Key), after.OrderBy(pair => pair.Key));
        Assert.Empty(AnalyzerWarnings.Collect(tree.Root, reports).Entries);
        tree.Write("scripts/fixture.cs", source + "class PlantedScriptWarning { }\n");
        Build();
        var scriptWarnings = AnalyzerWarnings.Collect(tree.Root, reports);
        Assert
            .Contains(AnalyzerWarnings.Compare(tree.Root, scriptWarnings, [], false), issue => issue
                .StartsWith("NEW IDE0040 scripts/fixture.cs", StringComparison.Ordinal));
        tree
            .Write("project/project.csproj",
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        tree.Write("project/C.cs", "class PlantedProjectWarning { }\n");
        Run("build", Path.Combine(tree.Root, "project/project.csproj"), "-c", "Release");
        Assert.Contains(AnalyzerWarnings.Compare(tree.Root, AnalyzerWarnings.Collect(tree.Root, reports), [], false),
            issue => issue.StartsWith("NEW IDE0040 project/C.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void UpdateOnlyShrinksAndRefusesGrowthWithoutWriting()
    {
        using var tree = new StaticTree(); var reports = Reports(tree);
        var entry = AnalyzerWarnings.Collect(tree.Root, reports).Entries.Single() with { Reason = "test-fixture" };
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        var review = tree.Write("review.json", JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, [entry]), json));
        var baseline = Path.Combine(tree.Root, "baseline.json");
        string[] arguments = ["-Root", tree.Root, "-DiagnosticsDirectory", reports, "-Baseline", baseline];
        int Run(params string[] args) => StaticCheckVectorTests.RunCommand("check-analyzer-warnings", [.. arguments, .. args]).ExitCode;
        Assert.Equal(0, Run("-Initialize", "-ReviewData", review));
        Assert.Equal(0, Run("-Check", "-Complete"));
        Assert.Equal(64, Run("-Initialize", "-ReviewData", review));
        Reports(tree, warning: false);
        Assert.Equal(1, Run("-Check", "-Complete"));
        Assert.Equal(0, Run("-UpdateBaseline", "-Complete"));
        var bytes = File.ReadAllBytes(baseline);
        Reports(tree);
        Assert.Equal(1, Run("-UpdateBaseline", "-Complete"));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        Assert.Equal(64, Run("-Check", "-UpdateBaseline", "-Complete"));
    }

    [Fact]
    public void OrdinaryOnlyBaselinePassesCheckAndStillRefusesGrowth()
    {
        using var tree = new StaticTree(); var reports = Reports(tree);
        var entry = AnalyzerWarnings.Collect(tree.Root, reports).Entries.Single() with { Reason = "test-fixture", Retirement = "review-note" };
        Assert.Equal(new[] { "ordinary|C.csproj|net10.0|NET" }, entry.Contexts);
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        var baseline = tree.Write("baseline.json", JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, [entry]), json));
        string[] arguments = ["-Root", tree.Root, "-DiagnosticsDirectory", reports, "-Baseline", baseline];
        int Run(params string[] args) => StaticCheckVectorTests.RunCommand("check-analyzer-warnings", [.. arguments, .. args]).ExitCode;
        var bytes = File.ReadAllBytes(baseline);
        Assert.Equal(0, Run("-Check", "-Complete"));
        Assert.Equal(64, Run("-UpdateBaseline"));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        Reports(tree, suffix: "b");
        var path = Path.Combine(reports, "b.sarif");
        var data = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        data["runs"]![0]!["results"]![0]!["ruleId"] = "CA2202";
        File.WriteAllText(path, data.ToJsonString());
        Assert.Equal(1, Run("-UpdateBaseline", "-Complete"));
        Assert.Equal(1, Run("-UpdateBaseline", "-Complete", "-UpdatePath", "src/C.cs"));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
    }

    [Fact]
    public void ScopedUpdateRetainsOtherSourcesAndRequiresSelectedCompilationContext()
    {
        using var tree = new StaticTree(); var reports = Reports(tree);
        var entry = AnalyzerWarnings.Collect(tree.Root, reports).Entries.Single() with { Reason = "test-fixture" };
        tree.Write("src/Other.cs", Source);
        var other = AnalyzerWarnings.Describe(tree.Root, "src/Other.cs", entry.Line, entry.Column, entry.EndLine, entry.EndColumn,
            entry.Rule, entry.Message, Source) with { Reason = "untouched-review", Contexts = entry.Contexts };
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        var baseline = tree.Write("baseline.json", JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, [entry, other]), json));
        string[] arguments = ["-Root", tree.Root, "-DiagnosticsDirectory", reports, "-Baseline", baseline];
        int Run(params string[] args) => StaticCheckVectorTests.RunCommand("check-analyzer-warnings", [.. arguments, .. args]).ExitCode;
        Assert.Equal(0, Run("-Check"));
        Assert.Equal(0, Run("-Check", "-CheckPath", "src/C.cs"));
        Assert.Equal(1, Run("-Check", "-CheckPath", "src/Other.cs"));
        Reports(tree, warning: false);
        var bytes = File.ReadAllBytes(baseline);
        Assert.Equal(64, Run("-UpdateBaseline", "-Complete", "-UpdatePath", "src/Unreviewed.cs"));
        Assert.Equal(64, Run("-Check", "-UpdatePath", "src/C.cs"));
        Assert.Equal(64, Run("-Initialize", "-UpdatePath", "src/C.cs"));
        Assert.Equal(64, Run("-Capture", Path.Combine(tree.Root, "capture.json"), "-UpdatePath", "src/C.cs"));
        Assert.Equal(1, Run("-UpdateBaseline", "-Complete", "-UpdatePath", "src/Other.cs"));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        Assert.Equal(0, Run("-UpdateBaseline", "-Complete", "-UpdatePath", "src/C.cs"));
        var retained = JsonSerializer.Deserialize<AnalyzerWarningBaseline>(File.ReadAllText(baseline), json)!;
        Assert.Equal(JsonSerializer.Serialize(other, json), JsonSerializer.Serialize(Assert.Single(retained.Entries), json));
    }

    [Fact]
    public void ChangedSourceRequiresAReviewedContextOnlyWhenItWasCompiled()
    {
        using var tree = new StaticTree();
        var reports = Reports(tree);
        var compiled = AnalyzerWarnings.Collect(tree.Root, reports).Entries.Single() with { Reason = "fixture" };
        tree.Write("scripts/Net48Only.cs", Source);
        var unbuilt = AnalyzerWarnings.Describe(tree.Root, "scripts/Net48Only.cs", compiled.Line, compiled.Column,
            compiled.EndLine, compiled.EndColumn, compiled.Rule, compiled.Message, Source) with { Reason = "fixture", Contexts = compiled.Contexts };
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        void Baseline(AnalyzerWarning first) =>
            tree.Write("baseline.json", JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, [first, unbuilt]), json));
        int Run(params string[] args) => StaticCheckVectorTests.RunCommand("check-analyzer-warnings",
            ["-Root", tree.Root, "-Check", "-Baseline", Path.Combine(tree.Root, "baseline.json"), "-DiagnosticsDirectory", reports, .. args]).ExitCode;
        var paths = AnalyzerWarnings.CompiledChanges(tree.Root, reports, [unbuilt.Path, compiled.Path, "README.md"]);
        Assert.Equal(new[] { compiled.Path }, paths);
        string[] checkPaths = paths.SelectMany(path => new[] { "-CheckPath", path }).ToArray();
        Baseline(compiled);
        Assert.Equal(0, Run(checkPaths));
        Assert.Equal(1, Run("-CheckPath", unbuilt.Path));

        Reports(tree, warning: false);
        Baseline(compiled with { Contexts = ["ordinary|Net48.csproj|net48|NET48"] });
        Assert.Equal(0, Run());
        Assert.Equal(1, Run(checkPaths));
    }

    [Fact]
    public void LongMergeCheckPathListReachesTheAnalyzerAcrossTheProcessBoundary()
    {
        using var tree = new StaticTree();
        var reports = Reports(tree, warning: false);
        var paths = Enumerable.Range(0, 1024).Select(i => $"src/Folder with spaces/编译/Source{i:D4}.cs").Append("src/C.cs").ToArray();
        Assert.True(string.Join(' ', paths).Length > 32767);
        var arguments = AnalyzerWarnings.CheckPathArguments(tree.Root, paths);
        Assert.Equal(2, arguments.Length);
        Assert.Equal(paths, JsonSerializer.Deserialize<string[]>(File.ReadAllText(arguments[1])));

        var baseline = tree.Write("baseline.json", """{"format":1,"entries":[]}""");
        CommandResult Check() => ProcessRunner.Run("dotnet", [typeof(Program).Assembly.Location, "check-analyzer-warnings",
            "-Check", "-Root", tree.Root, "-DiagnosticsDirectory", reports, "-Baseline", baseline, .. arguments], StaticCheckVectorTests.Root);
        var pass = Check();
        Assert.True(pass.ExitCode == 0, pass.StandardOutput + pass.StandardError);

        var entry = Warning(tree) with { Reason = "fixture", Contexts = ["ordinary|C.csproj|net48|NET48"] };
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        File.WriteAllText(baseline, JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, [entry]), json));
        var fail = Check();
        Assert.Equal(1, fail.ExitCode);
        Assert.Contains("Analyzer baseline warning context was not built: src/C.cs", fail.StandardOutput + fail.StandardError);
    }

    [Fact]
    public void ScopedUpdateStillRefusesNewWarningsOutsideTheSelectedSource()
    {
        using var tree = new StaticTree(); var reports = Reports(tree);
        var entry = AnalyzerWarnings.Collect(tree.Root, reports).Entries.Single() with { Reason = "test-fixture" };
        var otherSource = tree.Write("src/Other.cs", Source);
        var other = AnalyzerWarnings.Describe(tree.Root, "src/Other.cs", entry.Line, entry.Column, entry.EndLine, entry.EndColumn,
            entry.Rule, entry.Message, Source) with { Reason = "test-fixture", Contexts = entry.Contexts };
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        var baseline = tree.Write("baseline.json", JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, [entry, other]), json));
        Reports(tree, suffix: "b"); Reports(tree, warning: false);
        string receipt = Path.Combine(reports, "b.inputs"), sarif = Path.Combine(reports, "b.sarif");
        File.WriteAllText(receipt, File.ReadAllText(receipt).Replace(Path.Combine(tree.Root, "src/C.cs"), otherSource));
        var data = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(sarif))!;
        data["runs"]![0]!["results"]![0]!["ruleId"] = "CA2202";
        data["runs"]![0]!["results"]![0]!["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"] = new Uri(otherSource).AbsoluteUri;
        File.WriteAllText(sarif, data.ToJsonString());
        var bytes = File.ReadAllBytes(baseline);
        Assert.Equal(1, StaticCheckVectorTests.RunCommand("check-analyzer-warnings", ["-Root", tree.Root, "-DiagnosticsDirectory", reports,
            "-Baseline", baseline, "-UpdateBaseline", "-Complete", "-UpdatePath", "src/C.cs"]).ExitCode);
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
    }

    [Theory]
    [InlineData("-Check")]
    [InlineData("-UpdateBaseline")]
    [InlineData("-Initialize")]
    public void CaptureCannotBypassAGate(string mode)
    {
        using var tree = new StaticTree(); var reports = Reports(tree);
        var capture = Path.Combine(tree.Root, "capture.json");
        var result = StaticCheckVectorTests.RunCommand("check-analyzer-warnings",
            ["-Root", tree.Root, "-DiagnosticsDirectory", reports, "-Capture", capture, mode]);
        Assert.Equal(64, result.ExitCode);
        Assert.False(File.Exists(capture));
    }

    [Fact]
    public void CaptureCannotOverwriteReviewedData()
    {
        using var tree = new StaticTree(); var reports = Reports(tree);
        var path = tree.Write("review.json", "reviewed bytes");
        var result = StaticCheckVectorTests.RunCommand("check-analyzer-warnings",
            ["-Root", tree.Root, "-DiagnosticsDirectory", reports, "-Capture", path]);
        Assert.Equal(64, result.ExitCode);
        Assert.Equal("reviewed bytes", File.ReadAllText(path));
    }

    [Fact]
    public void FileProgramsWithProjectReferencesKeepOneWriterLane()
    {
        using var tree = new StaticTree();
        tree.Write("scripts/a.cs", "#:project ../shared/shared.csproj\nConsole.WriteLine(1);\n");
        tree.Write("scripts/b.cs", "#:project ../shared/shared.csproj\nConsole.WriteLine(2);\n");
        tree.Write("scripts/c.cs", "Console.WriteLine(3);\n");
        tree.Write("scripts/d.cs", "Console.WriteLine(4);\n");
        var groups = FileBasedPrograms.BuildGroups(tree.Root, ["scripts/a.cs", "scripts/b.cs", "scripts/c.cs", "scripts/d.cs"]);
        Assert.Equal(3, groups.Length);
        Assert.Equal(new[] { "scripts/a.cs", "scripts/b.cs" }, groups[0]);
        Assert.All(groups.Skip(1), group => Assert.Single(group));
    }

    // -RecaptureContexts: one report per compilation context (project and compile symbols) for the same CA2201 fixture warning.
    private static string ContextReport(StaticTree tree, string project, string defines, string path, string framework = "net10.0",
        string? report = null)
    {
        var reports = Directory.CreateDirectory(Path.Combine(tree.Root, "reports")).FullName;
        var name = report ?? Path.GetFileNameWithoutExtension(project);
        foreach (var stale in Directory.GetFiles(reports, name + ".*")) File.Delete(stale);
        var full = tree.Write(path, OldNamespace);
        var start = OldNamespace.IndexOf("new System.Exception", StringComparison.Ordinal);
        var line = OldNamespace[..start].Count(c => c == '\n') + 1; var column = start - OldNamespace.LastIndexOf('\n', start);
        var results = new[] { new { ruleId = "CA2201", level = "warning", message = new { text = "Fixture warning" },
            locations = new[] { new { physicalLocation = new { artifactLocation = new { uri = new Uri(full).AbsoluteUri },
                region = new { startLine = line, startColumn = column, endLine = line, endColumn = column + "new System.Exception".Length } } } } } };
        tree.Write("reports/" + name + ".sarif", JsonSerializer.Serialize(new { version = "2.1.0", runs = new[] { new { results } } }));
        tree.Write("reports/" + name + ".inputs", "context|" + Path.Combine(tree.Root, project) + "|" + framework + "|" + defines + "\n"
            + full + "|" + FileHash.Sha256(full) + "\n");
        return reports;
    }

    private static string[] Contexts(string baseline) => Entries(baseline).Single().Contexts!;

    [Fact]
    public void RecaptureContextsRewritesOnlyTheNamedProjectsContextsAndIsIdempotent()
    {
        using var tree = new StaticTree();
        ContextReport(tree, "A.csproj", "NET,OLD", "src/C.cs");
        var (run, baseline) = RemapFixture(tree, ContextReport(tree, "B.csproj", "NET", "src/C.cs"));
        var before = Entries(baseline).Single();
        Assert.Equal(new[] { "ordinary|A.csproj|net10.0|NET,OLD", "ordinary|B.csproj|net10.0|NET" }, before.Contexts);
        // A changes its compile symbols: the warning is still reviewed, but A's recorded context is stale.
        ContextReport(tree, "A.csproj", "NET,NEW", "src/C.cs");
        Assert.Equal(0, run(["-RecaptureContexts", "A.csproj"]));
        var after = Entries(baseline).Single();
        Assert.Equal(new[] { "ordinary|A.csproj|net10.0|NET,NEW", "ordinary|B.csproj|net10.0|NET" }, after.Contexts);
        Assert.Equal(before with { Contexts = null }, after with { Contexts = null });
        Assert.Equal(before.Fingerprint, after.Fingerprint);
        var bytes = File.ReadAllBytes(baseline);
        Assert.Equal(0, run(["-RecaptureContexts", "A.csproj"]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        Assert.Equal(0, run(["-Check", "-Complete"]));
    }

    [Fact]
    public void RecaptureContextsRefusesAProjectThisCaptureDidNotBuild()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, ContextReport(tree, "A.csproj", "NET", "src/C.cs"));
        var bytes = File.ReadAllBytes(baseline);
        Assert.Equal(1, run(["-RecaptureContexts", "Missing.csproj"]));
        Assert.Equal(1, run(["-RecaptureContexts", "A.csproj", "-RecaptureContexts", "Missing.csproj"]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
    }

    [Fact]
    public void RecaptureContextsDropsOnlyExplicitlyDeadProjectsAndKeepsOtherContexts()
    {
        using var tree = new StaticTree();
        ContextReport(tree, "Gone.csproj", "NET", "src/C.cs");
        ContextReport(tree, "B.csproj", "NET", "src/C.cs");
        var (run, baseline) = RemapFixture(tree, ContextReport(tree, "A.csproj", "NET", "src/C.cs"));
        foreach (var report in Directory.GetFiles(Path.Combine(tree.Root, "reports"), "Gone.*")) File.Delete(report);
        var bytes = File.ReadAllBytes(baseline);
        // B was built in this capture, so it is not dead; a dead project cannot also be recaptured.
        Assert.Equal(1, run(["-RecaptureContexts", "A.csproj", "-DropDeadContexts", "B.csproj"]));
        Assert.NotEqual(0, run(["-DropDeadContexts", "Gone.csproj"]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        // Without the drop the unbuilt Gone context is kept unchanged; with it, it is removed and reported.
        Assert.Equal(0, run(["-RecaptureContexts", "A.csproj"]));
        Assert.Contains("ordinary|Gone.csproj|net10.0|NET", Contexts(baseline));
        Assert.Equal(0, run(["-RecaptureContexts", "A.csproj", "-DropDeadContexts", "Gone.csproj"]));
        Assert.Equal(new[] { "ordinary|A.csproj|net10.0|NET", "ordinary|B.csproj|net10.0|NET" }, Contexts(baseline));
        Assert.Single(Entries(baseline));
    }

    [Theory]
    [InlineData("net10.0", "K2,NET")]
    [InlineData("net48", "K1,NET")]
    public void RecaptureContextsRefusesAPartlyBuiltProjectUnlessTheMissingContextIsRetired(string framework, string defines)
    {
        using var tree = new StaticTree();
        // The baseline records A with two contexts: two release keys (K1, K2), or two framework pivots.
        ContextReport(tree, "A.csproj", "K1,NET", "src/C.cs", report: "A-1");
        var (run, baseline) = RemapFixture(tree, ContextReport(tree, "A.csproj", defines, "src/C.cs", framework, report: "A-2"));
        var missing = "ordinary|A.csproj|" + framework + "|" + defines;
        Assert.Contains(missing, Contexts(baseline));
        // This run builds A for one of them only.
        foreach (var report in Directory.GetFiles(Path.Combine(tree.Root, "reports"), "A-2.*")) File.Delete(report);
        var bytes = File.ReadAllBytes(baseline);
        Assert.Equal(1, run(["-RecaptureContexts", "A.csproj"]));
        Assert.Equal(1, run(["-RecaptureContexts", "A.csproj", "-DropContext", "ordinary|A.csproj|net10.0|K9,NET"]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        Assert.Equal(0, run(["-RecaptureContexts", "A.csproj", "-DropContext", missing]));
        Assert.Equal(new[] { "ordinary|A.csproj|net10.0|K1,NET" }, Contexts(baseline));
    }

    [Fact]
    public void RecaptureContextsRefusesAnUnreviewedWarning()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, ContextReport(tree, "A.csproj", "NET", "src/C.cs"));
        var bytes = File.ReadAllBytes(baseline);
        ContextReport(tree, "B.csproj", "NET", "src/D.cs");
        Assert.Equal(1, run(["-RecaptureContexts", "B.csproj"]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
    }

    // -Remap: one report directory holding a CA2201 warning on "new System.Exception" in each given (path, source).
    private static string RemapReports(StaticTree tree, string suffix, params (string Path, string Source)[] files)
    {
        Directory.CreateDirectory(Path.Combine(tree.Root, "reports"));
        foreach (var stale in Directory.GetFiles(Path.Combine(tree.Root, "reports"))) File.Delete(stale);
        var results = new List<object>(); var inputs = "context|" + Path.Combine(tree.Root, "C.csproj") + "|net10.0|NET\n";
        foreach (var (relative, source) in files)
        {
            var full = tree.Write(relative, source);
            for (var start = source.IndexOf("new System.Exception", StringComparison.Ordinal); start >= 0;
                start = source.IndexOf("new System.Exception", start + 1, StringComparison.Ordinal))
            {
                var line = source[..start].Count(c => c == '\n') + 1; var column = start - source.LastIndexOf('\n', start);
                results.Add(new { ruleId = "CA2201", level = "warning", message = new { text = "Fixture warning" },
                    locations = new[] { new { physicalLocation = new { artifactLocation = new { uri = new Uri(full).AbsoluteUri },
                        region = new { startLine = line, startColumn = column, endLine = line, endColumn = column + "new System.Exception".Length } } } } });
            }
            inputs += full + "|" + FileHash.Sha256(full) + "\n";
        }
        tree.Write("reports/" + suffix + ".sarif", JsonSerializer.Serialize(new { version = "2.1.0", runs = new[] { new { results } } }));
        tree.Write("reports/" + suffix + ".inputs", inputs);
        return Path.Combine(tree.Root, "reports");
    }

    private static (Func<string[], int> Run, string Baseline) RemapFixture(StaticTree tree, string reports)
    {
        var entries = AnalyzerWarnings.Collect(tree.Root, reports).Entries.Select(entry => entry with { Reason = "test-fixture" }).ToArray();
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        var baseline = tree.Write("baseline.json", JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, entries), json));
        return (args => StaticCheckVectorTests.RunCommand("check-analyzer-warnings",
            ["-Root", tree.Root, "-DiagnosticsDirectory", reports, "-Baseline", baseline, .. args]).ExitCode, baseline);
    }

    private static AnalyzerWarning[] Entries(string baseline) => JsonSerializer.Deserialize<AnalyzerWarningBaseline>(File.ReadAllText(baseline),
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!.Entries;

    private const string OldNamespace = "namespace Old.Home\n{\n    internal class C { void M() { throw new System.Exception(\"fixture\"); } }\n}\n";
    private const string NewNamespace =
        "namespace New.Home.Root\n{\n    internal class C\n    {\n        void M() { throw new System.Exception(\"fixture\"); }\n    }\n}\n";

    [Fact]
    public void RemapFollowsAPathRenameAndKeepsTheReview()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, RemapReports(tree, "a", ("src/Old/C.cs", Source)));
        var before = Entries(baseline).Single();
        File.Delete(Path.Combine(tree.Root, "src/Old/C.cs"));
        RemapReports(tree, "a", ("src/New/C.cs", "\n" + Source));
        Assert.Equal(1, run(["-Check", "-Complete"]));
        var map = tree.Write("map.json", "{\"paths\":[{\"from\":\"src/Old/\",\"to\":\"src/New/\"}]}");
        Assert.Equal(0, run(["-Remap", map]));
        var after = Entries(baseline).Single();
        Assert.Equal(("src/New/C.cs", before.Line + 1, before.Member, "test-fixture"), (after.Path, after.Line, after.Member, after.Reason));
        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        Assert.Equal(0, run(["-Check", "-Complete"]));
    }

    [Fact]
    public void RemapFollowsANamespaceRenameInMemberNames()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, RemapReports(tree, "a", ("src/C.cs", OldNamespace)));
        Assert.StartsWith("Old . Home/C/M", Entries(baseline).Single().Member);
        RemapReports(tree, "a", ("src/C.cs", NewNamespace));
        Assert.Equal(1, run(["-Check", "-Complete"]));
        var map = tree.Write("map.json", "{\"names\":[{\"from\":\"Old.Home\",\"to\":\"New.Home.Root\",\"path\":\"src/\"}]}");
        Assert.Equal(0, run(["-Remap", map]));
        Assert.StartsWith("New . Home . Root/C/M", Entries(baseline).Single().Member);
        Assert.Equal(0, run(["-Check", "-Complete"]));
    }

    [Fact]
    public void RemapRefusesAnEntryWithoutExactlyOneObservedWarning()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, RemapReports(tree, "a", ("src/C.cs", OldNamespace)));
        var bytes = File.ReadAllBytes(baseline);
        RemapReports(tree, "a", ("src/C.cs", NewNamespace));
        var wrong = tree.Write("wrong.json", "{\"names\":[{\"from\":\"Old.Home\",\"to\":\"New.Home\"}]}");
        Assert.Equal(1, run(["-Remap", wrong]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        // Two observed warnings for one reviewed entry are ambiguous as well.
        RemapReports(tree, "a", ("src/C.cs", NewNamespace.Replace("void M() {", "void M() { if (true) throw new System.Exception(\"fixture\");")));
        var right = tree.Write("right.json", "{\"names\":[{\"from\":\"Old.Home\",\"to\":\"New.Home.Root\"}]}");
        Assert.Equal(1, run(["-Remap", right]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
    }

    [Fact]
    public void RemapRefusesARenameThatMergesTwoEntries()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, RemapReports(tree, "a", ("src/A/C.cs", Source), ("src/B/C.cs", Source)));
        var bytes = File.ReadAllBytes(baseline);
        RemapReports(tree, "a", ("src/C/C.cs", Source + Source.Replace("class C", "class D")));
        var map = tree.Write("map.json", "{\"paths\":[{\"from\":\"src/A/\",\"to\":\"src/C/\"},{\"from\":\"src/B/\",\"to\":\"src/C/\"}]}");
        Assert.Equal(1, run(["-Remap", map]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
    }

    [Fact]
    public void RemapKeepsTheEntryCountAndExcludesOtherModes()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, RemapReports(tree, "a", ("src/Old/A.cs", OldNamespace), ("src/Old/B.cs", Source)));
        Assert.Equal(2, Entries(baseline).Length);
        foreach (var name in new[] { "src/Old/A.cs", "src/Old/B.cs" }) File.Delete(Path.Combine(tree.Root, name));
        RemapReports(tree, "a", ("src/New/A.cs", NewNamespace), ("src/New/B.cs", Source));
        var map = tree.Write("map.json",
            "{\"paths\":[{\"from\":\"src/Old/\",\"to\":\"src/New/\"}],\"names\":[{\"from\":\"Old.Home\",\"to\":\"New.Home.Root\"}]}");
        var bytes = File.ReadAllBytes(baseline);
        foreach (var mode in new[] { "-Check", "-UpdateBaseline", "-Initialize", "-AllowGrowth" }) Assert.Equal(64, run(["-Remap", map, mode]));
        Assert.Equal(64, run(["-Remap", map, "-Capture", Path.Combine(tree.Root, "capture.json")]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        Assert.Equal(0, run(["-Remap", map]));
        Assert.Equal(new[] { "src/New/A.cs", "src/New/B.cs" }, Entries(baseline).Select(entry => entry.Path).Order());
        Assert.All(Entries(baseline), entry => Assert.Equal("test-fixture", entry.Reason));
        Assert.Equal(0, run(["-Check", "-Complete"]));
    }

    [Fact]
    public void RemapKeepsUncompiledEntriesOnlyWhenTheMapLeavesThemUnchanged()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, RemapReports(tree, "a", ("src/A/C.cs", Source), ("src/B/C.cs", OldNamespace)));
        var bytes = File.ReadAllBytes(baseline);
        RemapReports(tree, "a", ("src/A/C.cs", "\n" + Source));
        var touchesB = tree.Write("b.json", "{\"names\":[{\"from\":\"Old.Home\",\"to\":\"New.Home.Root\"}]}");
        Assert.Equal(1, run(["-Remap", touchesB]));
        Assert.Equal(bytes, File.ReadAllBytes(baseline));
        var other = tree.Write("other.json", "{\"names\":[{\"from\":\"Unused.Name\",\"to\":\"Other.Name\"}]}");
        Assert.Equal(0, run(["-Remap", other]));
        var entries = Entries(baseline);
        Assert.Equal(2, entries.Length);
        Assert.Equal(2, entries.Single(entry => entry.Path == "src/A/C.cs").Line);
        Assert.Equal(3, entries.Single(entry => entry.Path == "src/B/C.cs").Line);
    }

    [Fact]
    public void RemapWritesMemberTokensForASingleSegmentNamespace()
    {
        using var tree = new StaticTree();
        var (run, baseline) = RemapFixture(tree, RemapReports(tree, "a", ("src/C.cs", OldNamespace.Replace("Old.Home", "Legacy"))));
        Assert.StartsWith("Legacy/C/M", Entries(baseline).Single().Member);
        RemapReports(tree, "a", ("src/C.cs", NewNamespace));
        var map = tree.Write("map.json", "{\"names\":[{\"from\":\"Legacy\",\"to\":\"New.Home.Root\"}]}");
        Assert.Equal(0, run(["-Remap", map]));
        Assert.StartsWith("New . Home . Root/C/M", Entries(baseline).Single().Member);
        Assert.Equal(0, run(["-Check", "-Complete"]));
    }

    [Fact]
    public void RemapKeepRowLeavesAKeptNameInsideARenamedPrefix()
    {
        using var tree = new StaticTree();
        var map = AnalyzerWarnings.ReadRemap(tree.Write("map.json",
            "{\"names\":[{\"from\":\"Old.Home\",\"to\":\"New.Home.Root\"},{\"from\":\"Old.Home.Kept\",\"to\":\"Old.Home.Kept\"}]}"));
        Assert.Equal("Old . Home . Kept/M( )", AnalyzerWarnings.RemapNames(map, "src/C.cs", "Old . Home . Kept/M( )", tokens: true));
        Assert.Equal("New . Home . Root . C/M( )", AnalyzerWarnings.RemapNames(map, "src/C.cs", "Old . Home . C/M( )", tokens: true));
        Assert.Equal("'Old.Home.Kept.M()' and 'New.Home.Root.C'",
            AnalyzerWarnings.RemapNames(map, "src/C.cs", "'Old.Home.Kept.M()' and 'Old.Home.C'", tokens: false));
    }

    [Fact]
    public void RemapNameScopeEndsAtAPathSegmentBoundary()
    {
        using var tree = new StaticTree();
        var map = AnalyzerWarnings.ReadRemap(tree.Write("map.json", "{\"names\":[{\"from\":\"Old.Home\",\"to\":\"New.Home\",\"path\":\"src/Core/Logic\"}]}"));
        Assert.Equal("New . Home/C", AnalyzerWarnings.RemapNames(map, "src/Core/Logic/C.cs", "Old . Home/C", tokens: true));
        Assert.Equal("Old . Home/C", AnalyzerWarnings.RemapNames(map, "src/Core/LogicX/C.cs", "Old . Home/C", tokens: true));
    }

    [Fact]
    public void RemapRefusesAnEntryWithoutContextsInsteadOfThrowing()
    {
        using var tree = new StaticTree(); tree.Write("src/C.cs", Source);
        var entry = Warning(tree) with { Reason = "test-fixture" };
        Assert.Null(entry.Contexts);
        var map = AnalyzerWarnings.ReadRemap(tree.Write("map.json", "{\"paths\":[{\"from\":\"src/\",\"to\":\"lib/\"}]}"));
        var (entries, _, errors) = AnalyzerWarnings.Remap(map, [entry], Collection(entry));
        Assert.Contains(errors, error => error.StartsWith("NO-CONTEXT ", StringComparison.Ordinal));
        Assert.Empty(entries);
    }
}
