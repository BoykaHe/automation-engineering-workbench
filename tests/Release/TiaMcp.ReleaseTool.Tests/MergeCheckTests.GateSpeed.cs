using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using TiaMcp.BuildCommon;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed partial class MergeCheckTests
{
    private const string FixtureProject = "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";

    [Theory]
    [InlineData("none", false)]
    [InlineData("build", false)]
    [InlineData("wrap-long-lines", false)]
    [InlineData("check-analyzer-warnings", false)]
    [InlineData("none", true)]
    [InlineData("proxy-identity", true)]
    public void QuickStopsAfterTheBuildAndItsChecksAndRecordsNoGateRun(string failure, bool all)
    {
        using var tree = new StaticTree();
        foreach (var folder in new[] { "src", "eng" }) Directory.CreateDirectory(Path.Combine(tree.Root, folder));
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        tree.Write("source.cs", "public class Source {}\n");
        tree.Write("tests/test-suites.json", new JsonObject
        {
            ["fixture"] = Suite("tests/one.csproj"), ["source-contracts"] = Suite("tests/two.csproj")
        }.ToJsonString());
        tree.Write("tests/one.csproj", FixtureProject);
        tree.Write("tests/two.csproj", FixtureProject);
        var calls = new ConcurrentQueue<string[]>();
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray(); calls.Enqueue(args);
            if (args.Any(arg => arg.StartsWith("-getItem:", StringComparison.Ordinal)))
                return new(0, new JsonObject
                {
                    ["Items"] = new JsonObject { ["Compile"] = args[1].EndsWith("one.csproj", StringComparison.Ordinal)
                        ? new JsonArray(new JsonObject { ["FullPath"] = Path.Combine(root, "source.cs") }) : new JsonArray() },
                    ["Properties"] = new JsonObject { ["MSBuildAllProjects"] = "" }
                }.ToJsonString(), "");
            bool build = args[0] == "msbuild" && args.Contains("-t:Build");
            bool failed = failure == "build" ? build
                : failure == "proxy-identity" ? args.Contains(FoundationProxyIdentity.Program) : args.Length > 1 && args[1] == failure;
            return new(failed ? 1 : 0, "", failed ? "fixture failure" : "");
        }
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "abc"
            : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
            : args[0] == "rev-parse" ? "revision"
            : args[0] == "diff" && args[^1] == "HEAD" ? "source.cs\0" : "", "");
        string[] options = ["-Quick", "-PublicApiRoot", sdk, "-Python", python, .. all ? new[] { "-All" } : []];
        var result = MergeCheck.Run(tree.Root, Options.Parse(options, Program.BooleanOptions), Process, Git, (_, _) => 0);
        var snapshot = calls.ToArray();
        Assert.Equal(failure == "none" ? 0 : 1, result);
        // No suite, no other check after the build, no test trend and no gate record; the last gate run's output stays untouched.
        Assert.DoesNotContain(snapshot, args => args[0] == "test");
        Assert.DoesNotContain(snapshot, args => args.Contains("check-tools-list") || args.Contains("check-tia-features")
            || args.Any(arg => arg.EndsWith(".py", StringComparison.Ordinal)));
        Assert.False(File.Exists(Path.Combine(tree.Root, MergeCheckRuns.RelativePath)));
        Assert.False(Directory.Exists(Path.Combine(tree.Root, "bin-build/merge-check")));
        Assert.True(File.Exists(Path.Combine(tree.Root, MergeCheck.QuickOutput, "wrap-long-lines.log")));
        Assert.True(File.Exists(Path.Combine(tree.Root, MergeCheck.QuickOutput, "timeline.tsv")));
        int built = Array.FindIndex(snapshot, args => args[0] == "msbuild" && args.Contains("-t:Build"));
        int analyzers = Array.FindIndex(snapshot, args => args.Length > 1 && args[1] == "check-analyzer-warnings");
        int proxy = Array.FindIndex(snapshot, args => args.Contains(FoundationProxyIdentity.Program));
        Assert.True(built >= 0);
        if (failure is "build" or "wrap-long-lines")
        {
            Assert.Equal(-1, analyzers);
            Assert.Equal(-1, proxy);
            Assert.True(File.Exists(Path.Combine(tree.Root, MergeCheck.QuickOutput, failure + ".log")));
            return;
        }
        Assert.True(analyzers > built);
        // The proxy-identity stand-in is a planned check only on a wide plan or when one of its inputs changes.
        Assert.Equal(all, proxy > built);
        if (failure != "none") Assert.True(File.Exists(Path.Combine(tree.Root, MergeCheck.QuickOutput, failure + ".log")));
    }

    [Theory]
    [InlineData("docs/licenses/THIRD-PARTY-NOTICES.md", false, true)]
    [InlineData("src/Workbench/App/TiaOpenness.Gui.csproj", false, true)]
    [InlineData("src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj", false, true)]
    [InlineData("src/Host/FoundationHost/packages.lock.json", false, true)]
    [InlineData("eng/release/Packaging/Sbom.cs", false, true)]
    [InlineData("Directory.Packages.props", true, true)]
    [InlineData("third_party/simaticml-decoder/UPSTREAM.json", true, true)]
    [InlineData("eng/release/Packaging/CleanLocal.cs", false, false)]
    [InlineData("tests/Release/TiaMcp.ReleaseTool.Tests/TiaMcp.ReleaseTool.Tests.csproj", false, false)]
    public void NoticesInputsSelectTheComparisonAndEveryBuildItReads(string path, bool wide, bool selected)
    {
        // The closure maps every path, so only a wide rule can make the plan wide.
        var plan = Select([path], closures: new Dictionary<string, HashSet<string>> { ["release-tool"] = [path] });
        Assert.False(plan.DocsOnly);
        Assert.Equal(wide, plan.Wide);
        Assert.Equal(selected, plan.Checks.Any(job => job.Name == "check-notices"));
        if (!selected) return;
        Assert.Contains("eight-release-table", plan.Builds.Keys);
        Assert.Contains(MergeCheck.SourceHostProject, plan.Builds.Keys);
        foreach (var (project, _) in Sbom.BuiltPrograms)
        {
            Assert.Contains(project, plan.Builds.Keys);
            Assert.True(File.Exists(Path.Combine(StaticCheckVectorTests.Root, project)), project);
        }
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("check-notices", false)]
    [InlineData("check-notices", true)]
    [InlineData("build-Worker", false)]
    public void NoticesAreComparedAfterTheBuildsAndAMismatchStopsBeforeTheSuites(string failure, bool quick)
    {
        using var tree = new StaticTree();
        foreach (var folder in new[] { "src", "eng" }) Directory.CreateDirectory(Path.Combine(tree.Root, folder));
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        tree.Write("tests/test-suites.json", new JsonObject { ["source-contracts"] = Suite("tests/two.csproj") }.ToJsonString());
        tree.Write("tests/two.csproj", FixtureProject);
        var calls = new ConcurrentQueue<string[]>();
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray(); calls.Enqueue(args);
            if (args.Any(arg => arg.StartsWith("-getItem:", StringComparison.Ordinal)))
                return new(0, """{"Items":{},"Properties":{"MSBuildAllProjects":""}}""", "");
            if (args[0] == "test")
            {
                var directory = args[Array.IndexOf(args, "--results-directory") + 1];
                WriteTrx(Path.Combine(directory, args.Single(arg => arg.StartsWith("trx;LogFileName=", StringComparison.Ordinal))[16..]), ["Fixture"]);
            }
            bool failed = failure == "build-Worker" ? args.Contains("-t:BuildWorkers") : args.Length > 1 && args[1] == failure;
            return new(failed ? 1 : 0, "", failed ? "fixture failure" : "");
        }
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "abc"
            : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
            : args[0] == "rev-parse" ? "revision"
            : args[0] == "diff" && args[^1] == "HEAD" ? Sbom.NoticesPath + "\0" : "", "");
        string[] options = ["-PublicApiRoot", sdk, "-Python", python, .. quick ? new[] { "-Quick" } : []];
        var result = MergeCheck.Run(tree.Root, Options.Parse(options, Program.BooleanOptions), Process, Git, (_, _) => 0);
        var snapshot = calls.ToArray();
        Assert.Equal(failure == "none" ? 0 : 1, result);
        int notices = Array.FindIndex(snapshot, args => args.Length > 1 && args[1] == "check-notices");
        if (failure == "build-Worker") Assert.Equal(-1, notices);
        else
        {
            Assert.Single(snapshot, args => args.Length > 1 && args[1] == "check-notices");
            Assert.True(notices > Array.FindLastIndex(snapshot, args => args[0] == "msbuild"));
        }
        Assert.Equal(failure == "none", snapshot.Any(args => args[0] == "test"));
        if (failure == "none") Assert.True(notices < Array.FindIndex(snapshot, args => args[0] == "test"));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("minimum")]
    [InlineData("shard")]
    public void ReleaseToolAndToolPipelineShardInTheSuitePoolWithTheirRegisteredTotals(string failure)
    {
        using var tree = new StaticTree();
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        Directory.CreateDirectory(Path.Combine(tree.Root, "eng"));
        var registrations = DotnetSuites.LoadCatalog(Path.Combine(StaticCheckVectorTests.Root, "tests/test-suites.json"), StaticCheckVectorTests.Root);
        var catalog = new JsonObject();
        foreach (var name in MergeCheck.PooledShardSuites) catalog[name] = registrations[name]!.DeepClone();
        catalog["ordinary"] = Suite("tests/ordinary.csproj");
        foreach (string project in catalog.Select(pair => (string)pair.Value!["project"]!).Distinct()) tree.Write(project, FixtureProject);
        tree.Write("tests/test-suites.json", catalog.ToJsonString());
        int Minimum(string name) => (int)catalog[name]!["minimumPassed"]!;
        // The first ordinary shard of each long suite and the ordinary suite share the pool: none finishes unless all three run at once.
        using var pooled = new Barrier(3);
        var shardCounts = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        var shardCalls = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray();
            WriteApprovalEvidence(args);
            WriteCheckEvidence(args);
            if (args[0] != "test") return new(0, "Passed: 157\n", "");
            var directory = args[Array.IndexOf(args, "--results-directory") + 1];
            var name = args.Single(arg => arg.StartsWith("trx;LogFileName=", StringComparison.Ordinal))[16..^4];
            if (name == "ordinary")
            {
                Assert.True(pooled.SignalAndWait(TiaMcp.Tests.Shared.TestDeadlines.Hang));
                WriteTrx(Path.Combine(directory, name + ".trx"), [name]);
                return new(0, "fixture", "");
            }
            // Every run of a long suite is a shard: never one unsharded process.
            Assert.Contains(name, MergeCheck.PooledShardSuites);
            Assert.Contains("--no-build", args);
            int index = int.Parse(env!["TIA_MCP_TEST_SHARD_INDEX"]!, System.Globalization.CultureInfo.InvariantCulture);
            int count = int.Parse(env["TIA_MCP_TEST_SHARD_COUNT"]!, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal("1", env["TIA_MCP_TEST_RESERVE_SENSITIVE_SHARD"]);
            Assert.Null(env["TIA_MCP_ANALYZER_REPORT_DIRECTORY"]);
            Assert.Equal("1", env["MSBUILDDISABLENODEREUSE"]);
            shardCounts[name] = env["TIA_MCP_TEST_SHARD_COUNT"]!;
            shardCalls.AddOrUpdate(name, 1, (_, calls) => calls + 1);
            if (index == 0) Assert.True(pooled.SignalAndWait(TiaMcp.Tests.Shared.TestDeadlines.Hang));
            // The registered minimum spread over every shard, so the merged TRX holds exactly the registered total.
            int rows = Minimum(name) / count + (index < Minimum(name) % count ? 1 : 0)
                - (failure == "minimum" && name == "release-tool" && index == 0 ? 1 : 0);
            WriteTrx(Path.Combine(directory, name + ".trx"), Enumerable.Repeat(name.Replace("-", "", StringComparison.Ordinal), rows).ToArray());
            return new(failure == "shard" && name == "tool-pipeline" && index == 1 ? 1 : 0, "fixture", "");
        }
        var result = MergeCheck.Run(tree.Root, Options.Parse(["-All", "-MaxParallelism=4", "-PublicApiRoot=" + sdk, "-Python=" + python],
            Program.BooleanOptions), Process, args => new(0, args[0] == "merge-base" ? "abc"
                : args[0] == "rev-parse" ? Path.Combine(tree.Root, ".git") : "", ""), (_, _) => 0);
        Assert.Equal(failure == "none" ? 0 : 1, result);
        var output = Path.Combine(tree.Root, "bin-build/merge-check/suites");
        foreach (var name in MergeCheck.PooledShardSuites)
        {
            // No timing history yet: eight ordinary shards and the reserved time-sensitive shard.
            Assert.Equal("9", shardCounts[name]);
            Assert.Equal(9, shardCalls[name]);
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(output, name, name + ".json")))!;
            Assert.Equal(Minimum(name), (int)report["minimumPassed"]!);
            Assert.Equal((int)catalog[name]!["maximumSkipped"]!, (int)report["maximumSkipped"]!);
            Assert.Equal(9, report["shards"]!.AsArray().Count);
            bool missing = failure == "minimum" && name == "release-tool";
            Assert.Equal(Minimum(name) - (missing ? 1 : 0), (int)report["passed"]!);
            Assert.Equal(missing, report["errors"]!.AsArray().Count > 0);
        }
        // suite-<name> keeps the unsharded meaning: one wall span from the first shard start to the end of the merge.
        var timeline = File.ReadAllLines(Path.Combine(tree.Root, "bin-build/merge-check/timeline.tsv")).Skip(1)
            .Select(line => line.Split('\t')).Select(fields => (Name: fields[0],
                Start: double.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture),
                End: double.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        foreach (var name in MergeCheck.PooledShardSuites)
        {
            var span = Assert.Single(timeline, row => row.Name == "suite-" + name);
            var parts = timeline.Where(row => row.Name.StartsWith(name + "-shard-", StringComparison.Ordinal)).ToArray();
            Assert.Equal(9, parts.Length);
            Assert.All(parts, part => Assert.True(span.Start <= part.Start && part.End <= span.End, part.Name));
            Assert.True(timeline.Single(row => row.Name == name).End <= span.End);
        }
        var run = JsonNode.Parse(File.ReadAllLines(Path.Combine(tree.Root, MergeCheckRuns.RelativePath)).Last())!;
        foreach (var name in MergeCheck.PooledShardSuites) Assert.True(run["jobs"]!.AsObject().ContainsKey("suite-" + name));
        var failed = run["failed"]!.AsArray().Select(name => (string)name!).ToArray();
        Assert.Equal(failure != "none", failed.Contains("suite-stage"));
        if (failure == "minimum") Assert.Contains("release-tool", failed);
        if (failure == "shard") Assert.Contains("tool-pipeline-shard-1", failed);
    }

    private static void WriteCheckEvidence(string[] args)
    {
        if (args[0].EndsWith("Test-NativeDiagnostics.py", StringComparison.Ordinal))
        {
            var directory = args[Array.IndexOf(args, "--output") + 1];
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "result.json"), "{\"behaviorChecks\":36,\"rejectionChecks\":5,\"nativeTiaExecuted\":false}");
        }
        var index = Array.IndexOf(args, "--evidence-directory");
        if (args[0] != "run" || index < 0) return;
        Directory.CreateDirectory(args[index + 1]);
        string file = args.Contains("src/Openness/Adapters/build/Test-AdapterInputs.cs") ? "input-results.json" : "worker-isolation-results.json";
        File.WriteAllText(Path.Combine(args[index + 1], file), "{}");
    }
}
