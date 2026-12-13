using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-5D-1: the host tests use the host assemblies instead of re-compiling their sources, so no test needs an alias for them.
public sealed class HostTestAliasSources
{
    private const string HostTests = "tests/Host/TiaMcp.FoundationHost.Tests/TiaMcp.FoundationHost.Tests.csproj";
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static readonly Regex HostAlias = new(@"\b(toolpipeline|foundationhost)\b", RegexOptions.CultureInvariant);

    private static string[] Files(string directory, params string[] patterns) =>
        patterns.SelectMany(pattern => Directory.EnumerateFiles(Path.Combine(Root, directory), pattern, SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)).Order(StringComparer.Ordinal).ToArray();

    private static string[] Compiled(string project)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, WorkingDirectory = Root };
        foreach (var argument in new[] { "msbuild", Path.Combine(Root, project), "-nologo", "-nodeReuse:false", "-getItem:Compile" })
            start.ArgumentList.Add(argument);
        var process = ProcessDeadline.Capture(start, 120000);
        Assert.True(process.ExitCode == 0, project + " evaluation failed: " + process.StandardError);
        return JsonNode.Parse(process.StandardOutput)!["Items"]!["Compile"]!.AsArray()
            .Select(item => Path.GetRelativePath(Root, (string)item!["FullPath"]!).Replace('\\', '/')).ToArray();
    }

    [Fact]
    public void No_source_declares_or_uses_the_host_aliases()
    {
        foreach (var file in new[] { "src", "tests", "eng" }.SelectMany(directory => Files(directory, "*.cs")))
        {
            var text = File.ReadAllText(Path.Combine(Root, file));
            Assert.False(Regex.IsMatch(text, @"extern\s+alias\s+(toolpipeline|foundationhost)\s*;")
                || Regex.IsMatch(text, @"\b(toolpipeline|foundationhost)::"), "Host alias in " + file);
        }
    }

    [Fact]
    public void No_project_reference_carries_the_host_aliases()
    {
        foreach (var file in new[] { "src", "tests", "eng" }.SelectMany(directory => Files(directory, "*.csproj", "*.props", "*.targets")))
            foreach (Match alias in Regex.Matches(File.ReadAllText(Path.Combine(Root, file)), "Aliases=\"([^\"]*)\""))
                Assert.False(HostAlias.IsMatch(alias.Groups[1].Value), "Host alias in " + file + ": " + alias.Value);
    }

    [Fact]
    public void The_host_tests_compile_no_source_that_a_referenced_host_assembly_compiles()
    {
        var tests = Compiled(HostTests);
        Assert.NotEmpty(tests);
        Assert.DoesNotContain(tests, path => path.StartsWith("src/Host/FoundationHost/", StringComparison.Ordinal));
        var host = Compiled("src/Host/FoundationHost/TiaMcp.FoundationHost.csproj").Concat(Compiled("src/Host/TiaMcp.ToolPipeline.csproj"))
            .Where(path => !path.Split('/').SkipLast(1).Any(part => part == ProjectOutputs.IntermediateFolder))
            .ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(tests, host.Contains);
    }

    // ARCH-TAIL-2b: the ToolPipeline project file sits in src/Host beside FoundationHost. It compiles its two roots (Pipeline, Tools)
    // and the named src/Core/Shared links only: no FoundationHost source, nothing else under src/Host, and its former folder is gone.
    [Fact]
    public void The_tool_pipeline_compiles_only_its_two_roots_and_the_shared_links()
    {
        Assert.False(Directory.Exists(Path.Combine(Root, "src/Host/ToolPipeline")));
        var compiled = Compiled("src/Host/TiaMcp.ToolPipeline.csproj");
        Assert.Contains("src/Host/Pipeline/ToolHostPipeline.cs", compiled);
        Assert.Contains("src/Host/Tools/Plc/PlcOfflineTools.cs", compiled);
        Assert.Empty(compiled.Where(path => !path.StartsWith("src/Host/Pipeline/", StringComparison.Ordinal)
            && !path.StartsWith("src/Host/Tools/", StringComparison.Ordinal) && !path.StartsWith("src/Core/Shared/", StringComparison.Ordinal)
            && !path.Split('/').SkipLast(1).Any(part => part == ProjectOutputs.IntermediateFolder)));
        Assert.Equal(5, compiled.Count(path => path.StartsWith("src/Core/Shared/", StringComparison.Ordinal)));
        Assert.Contains("src/Core/Shared/CallJournalPayload.cs", compiled);
        Assert.Contains("src/Core/Shared/EnvironmentDoctor.cs", compiled);
        Assert.Contains("src/Core/Shared/InvocationJournal.cs", compiled);
        Assert.Contains("src/Core/Shared/StructuredContentBoundary.cs", compiled);
        Assert.Contains("src/Core/Shared/UnifiedHmiPropertyPolicy.cs", compiled);
        Assert.Equal(compiled.Length, compiled.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_folded_test_folders_are_gone()
    {
        Assert.False(Directory.Exists(Path.Combine(Root, "tests/FoundationHost/Windows")));
        Assert.False(Directory.Exists(Path.Combine(Root, "tests/FoundationHost/TiaMcp.Engine.PlcExchange.Tests")));
        Assert.False(Directory.Exists(Path.Combine(Root, "tests/Host/Windows")));
        Assert.False(Directory.Exists(Path.Combine(Root, "tests/Host/TiaMcp.Engine.PlcExchange.Tests")));
    }
}
