using System.Text.Json;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.BuildCommon;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed partial class MergeCheckTests
{
    [Theory]
    [InlineData("none")]
    [InlineData("minimum")]
    [InlineData("skip")]
    [InlineData("source")]
    public void StudioGuiIsShardedInMergeCheckWithItsOwnGates(string failure)
    {
        using var tree = new StaticTree();
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        Directory.CreateDirectory(Path.Combine(tree.Root, "eng"));
        var registrations = DotnetSuites.LoadCatalog(Path.Combine(StaticCheckVectorTests.Root, "tests/test-suites.json"), StaticCheckVectorTests.Root);
        string[] derived = ["crash-evidence", "mcp-panel", "workbench-control", "workbench-vci-prefill"];
        var catalog = new JsonObject();
        foreach (string name in derived.Prepend("workbench-gui")) catalog[name] = registrations[name]!.DeepClone();
        int Minimum(string name) => (int)catalog[name]!["minimumPassed"]!;
        // Four shards of Layout rows alone reach the workbench-gui minimum, so only the derived suites decide the "minimum" case.
        int layout = (Minimum("workbench-gui") + 3) / 4;
        catalog["ordinary"] = Suite("tests/ordinary.csproj");
        catalog["updater"] = Suite("tests/updater.csproj");
        foreach (string project in catalog.Select(pair => (string)pair.Value!["project"]!).Distinct())
            tree.Write(project, "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        tree.Write("tests/test-suites.json", catalog.ToJsonString());
        using var guiEntered = new ManualResetEventSlim();
        using var transportsEntered = new CountdownEvent(2);
        // The three layout shards and the ordinary suite share the suite pool; none finishes unless all four run at once.
        using var layoutBesideOrdinary = new Barrier(4);
        int updaterFinished = 0, ordinaryFinished = 0, layoutFinished = 0, guiCalls = 0;
        var mergedTrx = Path.Combine(tree.Root, "bin-build/merge-check/suites/workbench-gui/workbench-gui.trx");
        var environments = new ConcurrentBag<string>();
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray();
            WriteApprovalEvidence(args);
            if (args[0] == "test")
            {
                var directory = args[Array.IndexOf(args, "--results-directory") + 1];
                if (env!.ContainsKey("TIA_MCP_TEST_SHARD_INDEX") && env["TIA_MCP_TEST_SHARD_INDEX"] != null)
                {
                    bool input = env["TIA_MCP_TEST_SHARD_INDEX"] == "3";
                    Assert.Equal(1, Volatile.Read(ref updaterFinished));
                    Assert.Equal("4", env["TIA_MCP_TEST_SHARD_COUNT"]);
                    Assert.Equal("1", env["TIA_MCP_TEST_SENSITIVE_SHARDS"]);
                    Assert.Equal("1", env["TIA_MCP_CHECK_NO_BUILD"]);
                    Assert.Equal(sdk, env["TIA_MCP_TEST_PUBLIC_API_ROOT"]);
                    Assert.Equal(env["TEMP"], env["TIA_MCP_RELEASE_TEMP_ROOT"]);
                    Assert.Null(env["TIA_MCP_BUNDLE_ROOT"]);
                    Assert.Null(env["TIA_MCP_ANALYZER_REPORT_DIRECTORY"]);
                    Assert.Equal("enabled=true\ntimeoutSeconds=120\n", File.ReadAllText(Path.Combine(env["TIA_MCP_DATA_DIRECTORY"]!, "config/approval.settings")));
                    Assert.Contains("--no-build", args);
                    environments.Add(env["TEMP"]!);
                    if (input)
                    {
                        // The input shard is a post-suite job: after the pool, beside the transports, before the one merge.
                        Assert.Equal(1, Volatile.Read(ref ordinaryFinished));
                        Assert.Equal(3, Volatile.Read(ref layoutFinished));
                        Assert.False(File.Exists(mergedTrx));
                        guiEntered.Set();
                        Assert.True(transportsEntered.Wait(TiaMcp.Tests.Shared.TestDeadlines.Hang));
                    }
                    else Assert.True(layoutBesideOrdinary.SignalAndWait(TiaMcp.Tests.Shared.TestDeadlines.Hang));
                    string path = Path.Combine(directory, "workbench-gui.trx");
                    var classes = Enumerable.Repeat("Layout", layout);
                    if (env["TIA_MCP_TEST_SHARD_INDEX"] == "3") classes = classes
                        .Concat(Enumerable.Repeat("CrashEvidencePortTests", Minimum("crash-evidence")))
                        .Concat(Enumerable.Repeat("McpPanelTests", Minimum("mcp-panel")))
                        .Concat(Enumerable.Repeat("WorkbenchControlTests", Minimum("workbench-control") - (failure == "minimum" ? 1 : 0)))
                        .Concat(Enumerable.Repeat("VciPanelTests", Minimum("workbench-vci-prefill")));
                    WriteTrx(path, classes.ToArray());
                    if (failure == "skip" && env["TIA_MCP_TEST_SHARD_INDEX"] == "0")
                    {
                        var document = XDocument.Load(path);
                        foreach (var row in document.Descendants().Where(row => row.Name.LocalName == "UnitTestResult").Take(5))
                            row.SetAttributeValue("outcome", "NotExecuted");
                        var counters = document.Descendants().Single(row => row.Name.LocalName == "Counters");
                        counters.SetAttributeValue("passed", layout - 5); counters.SetAttributeValue("executed", layout - 5);
                        counters.SetAttributeValue("notExecuted", 5);
                        document.Save(path);
                    }
                    Interlocked.Increment(ref guiCalls);
                    if (!input) Interlocked.Increment(ref layoutFinished);
                    return new(failure == "source" && env["TIA_MCP_TEST_SHARD_INDEX"] == "0" ? 1 : 0, "fixture", "");
                }
                string name = Path.GetFileName(directory);
                if (name == "updater") Volatile.Write(ref updaterFinished, 1);
                if (name == "ordinary")
                {
                    Assert.True(layoutBesideOrdinary.SignalAndWait(TiaMcp.Tests.Shared.TestDeadlines.Hang));
                    Volatile.Write(ref ordinaryFinished, 1);
                }
                WriteTrx(Path.Combine(directory, name + ".trx"), [name]);
            }
            if (args[0].EndsWith("Test-FoundationTransport.py", StringComparison.Ordinal) && !args.Contains("--self-test"))
            {
                Assert.Equal(1, Volatile.Read(ref updaterFinished));
                Assert.Equal(1, Volatile.Read(ref ordinaryFinished));
                Assert.True(guiEntered.Wait(TiaMcp.Tests.Shared.TestDeadlines.Hang));
                transportsEntered.Signal();
            }
            if (args[0].EndsWith("Test-NativeDiagnostics.py", StringComparison.Ordinal))
            {
                var directory = args[Array.IndexOf(args, "--output") + 1];
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "result.json"), "{\"behaviorChecks\":36,\"rejectionChecks\":5,\"nativeTiaExecuted\":false}");
            }
            if (args[0] == "run")
            {
                var index = Array.IndexOf(args, "--evidence-directory");
                if (index >= 0)
                {
                    Directory.CreateDirectory(args[index + 1]);
                    string file = args.Contains("src/Openness/Adapters/build/Test-AdapterInputs.cs") ? "input-results.json" : "worker-isolation-results.json";
                    File.WriteAllText(Path.Combine(args[index + 1], file), "{}");
                }
            }
            return new(0, args.SequenceEqual(new[] { "--self-test" })
                ? "COMPLETE: 1 native harness safety checks passed; live TIA tests NOT RUN" : "Passed: 157\n", "");
        }
        var result = MergeCheck.Run(tree.Root, Options.Parse(["-All", "-MaxParallelism=4", "-PublicApiRoot=" + sdk, "-Python=" + python], Program.BooleanOptions),
            Process, args => new(0, args[0] == "merge-base" ? "abc" : args[0] == "rev-parse" ? Path.Combine(tree.Root, ".git") : "", ""), (_, _) => 0);
        Assert.Equal(failure == "none" ? 0 : 1, result);
        Assert.True(File.Exists(Path.Combine(tree.Root, "bin-build/merge-check/suites/pipeline/wrap-long-lines.log")));
        Assert.Equal(4, guiCalls); Assert.Equal(4, environments.Distinct().Count());
        var output = Path.Combine(tree.Root, "bin-build/merge-check/suites");
        Assert.True(File.Exists(Path.Combine(output, "workbench-gui/workbench-gui.trx")));
        foreach (string name in derived.Prepend("workbench-gui"))
        {
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(output, name, name + ".json")))!;
            Assert.Equal((int)catalog[name]!["minimumPassed"]!, (int)report["minimumPassed"]!);
            Assert.Equal((int)catalog[name]!["maximumSkipped"]!, (int)report["maximumSkipped"]!);
            if (name != "workbench-gui") Assert.Equal("workbench-gui", (string?)report["derivedFrom"]);
            else Assert.Equal(4, report["shards"]!.AsArray().Count);
            bool failed = failure == "skip" && name == "workbench-gui" || failure == "minimum" && name == "workbench-control";
            Assert.Equal(failed, report["errors"]!.AsArray().Count > 0);
        }
    }

    private static void WriteApprovalEvidence(string[] args)
    {
        if (args.Contains("--product") && args.Contains("engine"))
        {
            var directory = args[Array.IndexOf(args, "--output") + 1];
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "result.json"), JsonSerializer.Serialize(new
            {
                checksPassed = 8, checksExpected = 8, status = "passed", workbenchConnected = false, tiaConnected = false,
                results = new { CreateDevice = "before-operation; no approval card; not-started",
                    direct = "refused-before-dispatch; read-succeeded", CallTool = "refused-before-dispatch" }
            }));
        }
    }

    private static JsonObject Suite(string project, params string[] arguments) => new()
    {
        ["project"] = project, ["arguments"] = new JsonArray(arguments.Select(arg => (JsonNode?)JsonValue.Create(arg)).ToArray()),
        ["minimumPassed"] = 1, ["maximumSkipped"] = 0
    };

    private static JsonObject Catalog() => new()
    {
        ["foundation-api"] = Suite("tests/foundation.csproj"), ["foundation"] = Suite("tests/foundation.csproj", "--filter", "FullyQualifiedName~Foundation"),
        ["workbench-gui"] = Suite("tests/gui.csproj"), ["workbench-control"] = Suite("tests/gui.csproj", "--filter", "FullyQualifiedName~Control"),
        ["workbench-core"] = Suite("tests/core.csproj"), ["adapter-contracts"] = Suite("tests/adapter.csproj"),
        ["offline"] = Suite("tests/kept.csproj"), ["plc-exchange-worker-v20"] = Suite("tests/plc.csproj", "-p:TiaReleaseKey=20"),
        ["plc-exchange-worker-v21"] = Suite("tests/plc.csproj", "-p:TiaReleaseKey=21"),
        ["source-contracts"] = Suite("tests/source.csproj"), ["release-tool"] = Suite("tests/release.csproj"),
        ["configuration-page"] = Suite(MergeCheck.ConfigurationProject), ["adapter-diagnostics"] = Suite(MergeCheck.AdapterDiagnosticsProject),
        ["harness"] = Suite(MergeCheck.EngineHarnessProject)
    };

    private static MergeCheck.Plan Select(string[] paths, JsonObject? catalog = null,
        Dictionary<string, HashSet<string>>? closures = null, bool all = false, Func<string, string, bool>? mentions = null) =>
        MergeCheck.Select(paths, all, catalog ?? Catalog(), closures ?? new(), mentions ?? ((_, _) => false),
            ["eng/scripts/checks/a.cs"], "dotnet", "python", "sdk", "output");

    [Theory]
    [InlineData("src/Host/FoundationHost/FoundationTools.cs", true)]
    [InlineData("src/Core/Logic/Approval/ApprovalSettings.cs", true)]
    [InlineData("eng/msbuild/CodeAnalysis.props", true)]
    [InlineData("eng/release/Packaging/PrepareContents.cs", true)]
    [InlineData("eng/release/TrendNotice.cs", false)]
    [InlineData("tests/Host/TiaMcp.Harness/TestApproval.cs", false)]
    [InlineData("eng/scripts/checks/Test-ReleaseApprovalGate.py", false)]
    [InlineData("eng/scripts/checks/Test-ResourceDiscovery.py", false)]
    [InlineData("eng/release/ApprovalChecks.cs", true)]
    [InlineData("eng/release/Packaging/PrepareBuild.cs", true)]
    [InlineData("eng/release/Packaging/TiaReleaseMatrix.cs", true)]
    [InlineData("eng/release/Packaging/BundleLayoutChecks.cs", true)]
    [InlineData("eng/release/Packaging/BundleManifestRequirements.cs", true)]
    [InlineData("eng/release/Packaging/PlcReleaseChecks.cs", true)]
    [InlineData("eng/release/Packaging/ReleaseCommands.cs", true)]
    [InlineData("eng/release/Packaging/PackageDependencies.cs", true)]
    [InlineData("eng/release/StaticChecks/CheckChangeApprovals.cs", true)]
    [InlineData("eng/release/Gate/MergeCheck.cs", false)]
    [InlineData("eng/release/Packaging/PrepareNext.cs", true)]
    [InlineData("eng/release/Packaging/BundleNext.cs", true)]
    [InlineData("eng/release/PrepareNext.cs", true)]
    [InlineData("eng/release/BundleNext.cs", true)]
    [InlineData("eng/release/Packaging/ReleasePublisher.cs", false)]
    [InlineData("eng/release/baselines/approved-check-changes.json", false)]
    [InlineData("eng/common/TiaMcp.BuildCommon/ApprovalText.cs", false)]
    [InlineData("src/Core/Protocol/Audit/AuditLog.cs", true)]
    [InlineData("src/Core/Protocol/Settings/ApprovalSettings.cs", true)]
    public void ApprovalHostChecksFollowAffectedInputs(string path, bool expected)
    {
        var plan = Select([path]);
        foreach (var key in new[] { "20", "21", "21.1" })
            Assert.Equal(expected, plan.Checks.Any(check => check.Name == "approval-v" + key + "-host"));
    }

    [Theory]
    [InlineData("eng/release/New.cs")]
    [InlineData("eng/release/Gate/New.cs")]
    [InlineData("eng/release/Packaging/New.cs")]
    [InlineData("eng/release/StaticChecks/New.cs")]
    [InlineData("eng/release/Generators/New.cs")]
    [InlineData("eng/release/Scorecard/New.cs")]
    [InlineData("eng/scripts/checks/New.py")]
    [InlineData("eng/scripts/diagnostics/New.cs")]
    public void ReleaseToolFoldersSelectTheReleaseToolSuiteWithoutGoingWide(string path)
    {
        var plan = Select([path]);
        Assert.False(plan.Wide);
        Assert.Contains("release-tool", plan.Suites.Keys);
        Assert.Contains(path, plan.Suites["release-tool"]);
    }

    [Theory]
    [InlineData(PrereleaseNotes.LedgerPath, true)]
    [InlineData(PrereleaseNotes.ChecklistPath, true)]
    [InlineData(PrereleaseNotes.TranslationsPath, true)]
    [InlineData("docs/manuals/release.md", false)]
    public void TranslationSourceChangesSelectCoverageWithoutRequiringADraft(string path, bool expected)
    {
        var plan = Select([path]);
        var job = plan.Checks.SingleOrDefault(job => job.Name == "generate-prerelease-notes");
        Assert.Equal(expected, job != null);
        if (job != null) Assert.Equal(new[] { "-Check", "-TranslationsOnly" }, job.Arguments.Skip(2));
        if (path == PrereleaseNotes.ChecklistPath)
        {
            Assert.True(plan.DocsOnly);
            Assert.Empty(plan.Builds);
        }
    }

    [Theory]
    [InlineData("Directory.Build.props", false)]
    [InlineData("manifest/package-manifest.json", false)]
    [InlineData("src/mapped.cs", true)]
    public void WideChangeEvaluatesNoClosures(string path, bool all)
    {
        var catalog = Catalog();
        int evaluations = 0;
        var closures = MergeCheck.SelectionClosures([path], all, catalog, [], "sdk", (_, _) =>
        {
            evaluations++; return new([], []);
        });
        Assert.Empty(closures); Assert.Equal(0, evaluations);
        var complete = catalog.ToDictionary(pair => pair.Key, _ => new HashSet<string> { path });
        Assert.Equal(MergeCheck.Describe(Select([path], catalog, complete, all)), MergeCheck.Describe(Select([path], catalog, closures, all)));
    }

    [Fact]
    public void TableRestoreUsesOneProcessInTableOrder()
    {
        // The fixed release traversal replaces the generated table-restore.proj: one serial MSBuild task over the table rows.
        using var tree = new StaticTree();
        foreach (var file in new[] { TiaReleaseMatrix.MatrixPath, TiaReleaseMatrix.TraversalPath, "eng/msbuild/TiaPublicApi.props" }) tree.Copy(file);
        const string project = "<Project><Target Name=\"Restore\"><Message Importance=\"high\" Text=\"FG_ORDER:TiaReleaseKey=$(TiaReleaseKey);"
            + "SiemensEngineeringDirectory=$(SiemensEngineeringDirectory):$(MSBuildProjectName):$(Configuration):$(ReleaseTarget)$(StopOnFirstFailure)\" " +
                "/></Target></Project>";
        foreach (var row in TiaReleaseMatrix.Projects(tree.Root)) tree.Write(row.Path, project);
        var document = XDocument.Load(Path.Combine(tree.Root, TiaReleaseMatrix.TraversalPath));
        var task = Assert.Single(document.Descendants("Target").Single(target => (string?)target.Attribute("Name") == "Restore").Elements("MSBuild"));
        Assert.Equal("Restore", (string?)task.Attribute("Targets"));
        Assert.Equal("false", (string?)task.Attribute("BuildInParallel"));
        Assert.Equal("$(StopOnFirstFailure)", (string?)task.Attribute("StopOnFirstFailure"));
        Assert.Equal("@(_TiaReleaseBuild)", (string?)task.Attribute("Projects"));
        // merge-check semantics: without an explicit property every row is attempted.
        Assert.Equal("false", document.Descendants("StopOnFirstFailure").Single(element =>
            (string?)element.Attribute("Condition") == "'$(StopOnFirstFailure)' == ''").Value);
        var sdk = Path.Combine(tree.Root, "sdk");
        var rows = PrepareBuild.VersionProjects(new PrepareContext(tree.Root, "", sdk, null, "python.exe", "python.exe", tree.Root,
            new(2026, 12, 9))).ToArray();
        Assert.Equal(18, rows.Length);
        var path = Path.Combine(tree.Root, TiaReleaseMatrix.TraversalPath);
        var result = ProcessRunner.Run("dotnet", ["msbuild", path, "-t:Restore", "-m:1", "-nodeReuse:false", "-nologo", "-p:TiaPublicApiRoot=" + sdk],
            tree.Root);
        Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
        Assert.Equal(rows.Select(row => "FG_ORDER:" + row.Properties + ":" + Path.GetFileNameWithoutExtension(row.Path) + ":Release:"),
            result.StandardOutput.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("FG_ORDER:", StringComparison.Ordinal)));
    }

    [Fact]
    public void ReleaseTraversalBuildsAdaptersThenWorkersWithTheTableProperties()
    {
        using var tree = new StaticTree();
        foreach (var file in new[] { TiaReleaseMatrix.MatrixPath, TiaReleaseMatrix.TraversalPath, "eng/msbuild/TiaPublicApi.props" }) tree.Copy(file);
        string Target(string name) => $"<Target Name=\"{name}\">"
            + "<Error Condition=\"'$(BuildProjectReferences)' != 'false'\" Text=\"Shared projects must already be built\" />"
            + $"<Message Importance=\"high\" Text=\"FG_BUILD:{name}:TiaReleaseKey=$(TiaReleaseKey);SiemensEngineeringDirectory=$(SiemensEngineeringDirectory)"
            + ":$(MSBuildProjectName):$(Configuration):$(ReleaseTarget)$(StopOnFirstFailure)\" /></Target>";
        foreach (var row in TiaReleaseMatrix.Projects(tree.Root)) tree.Write(row.Path, "<Project>" + Target("Build") + Target("Rebuild") + "</Project>");
        var sdk = Path.Combine(tree.Root, "sdk");
        var rows = PrepareBuild.VersionProjects(new PrepareContext(tree.Root, "", sdk, null, "python.exe", "python.exe", tree.Root,
            new(2026, 12, 9))).ToArray();
        var path = Path.Combine(tree.Root, TiaReleaseMatrix.TraversalPath);
        foreach (var (arguments, target) in new[] { (new[] { "-t:Build" }, "Build"), (new[] { "-t:BuildAdapters;BuildWorkers", "-p:ReleaseTarget=Rebuild",
            "-p:StopOnFirstFailure=true" }, "Rebuild") })
        {
            var result = ProcessRunner.Run("dotnet", ["msbuild", path, "-m:4", "-nodeReuse:false", "-nologo", "-p:TiaPublicApiRoot=" + sdk, .. arguments],
                tree.Root, timeoutMilliseconds: 120_000);
            Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
            var lines = result.StandardOutput.Split('\n').Select(line => line.Trim())
                .Where(line => line.StartsWith("FG_BUILD:", StringComparison.Ordinal)).ToArray();
            string Line(PrepareBuild.Project row) => $"FG_BUILD:{target}:{row.Properties}:{Path.GetFileNameWithoutExtension(row.Path)}:Release:";
            // Parallel inside each kind; every adapter is built before the first worker.
            Assert.Equal(rows.Where(row => row.Kind == "Adapter").Select(Line).Order(StringComparer.Ordinal), lines.Take(9).Order(StringComparer.Ordinal));
            Assert.Equal(rows.Where(row => row.Kind == "Worker").Select(Line).Order(StringComparer.Ordinal), lines.Skip(9).Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData("src/Openness/Adapters/build/Adapter.Common.targets", false)]
    [InlineData("src/Openness/Adapters/TiaMcp.Adapter.csproj", false)]
    [InlineData("eng/msbuild/TiaReleases.props", true)]
    [InlineData("eng/msbuild/TiaReleases.proj", true)]
    [InlineData("eng/msbuild/TiaPublicApi.props", true)]
    public void ReleaseMatrixAndTraversalChangesBuildEveryRelease(string path, bool wide)
    {
        var plan = Select([path]);
        Assert.True(plan.Table);
        Assert.Equal(wide, plan.Wide);
        foreach (var name in new[] { "foundation-api", "adapter-contracts", "offline", "plc-exchange-worker-v20", "plc-exchange-worker-v21" })
            Assert.Contains(name, plan.Suites.Keys);
        foreach (var key in new[] { "20", "21", "21.1" }) Assert.Contains(plan.Checks, job => job.Name == "approval-v" + key + "-host");
    }

    [Fact]
    public void TraversalCarriesVariantProperties()
    {
        using var tree = new StaticTree();
        var projects = new[] { "20", "21", "21.1" }.Select(key => MergeCheck.VariantProject(tree.Root,
            Suite("tests/plc.csproj", "-p:EngineRelease=" + key), Path.Combine(tree.Root, "compiled", "v" + key))).ToArray();
        var document = MergeCheck.Traversal(projects);
        var items = document.Descendants("MergeProject").ToArray();
        Assert.Equal(3, items.Length);
        foreach (var (item, key) in items.Zip(new[] { "20", "21", "21.1" }))
        {
            Assert.Equal(Path.Combine(tree.Root, "tests/plc.csproj"), (string?)item.Attribute("Include"));
            var properties = item.Element("AdditionalProperties")!.Value.Split(';');
            Assert.Contains("EngineRelease=" + key, properties);
            Assert.Contains("OutputPath=" + Path.Combine(tree.Root, "compiled", "v" + key) + Path.DirectorySeparatorChar, properties);
            Assert.Contains("ArtifactsPath=" + Path.Combine(tree.Root, "compiled", "v" + key + ".artifacts"), properties);
            Assert.DoesNotContain(properties, property => property.StartsWith("IntermediateOutputPath=", StringComparison.Ordinal));
        }
    }

    // ARCH-6C-2: under UseArtifactsOutput the variant's explicit OutputPath still wins, and its intermediate files and restore assets stay
    // below the variant's own artifacts root (evaluated on the registered suites, not on synthetic projects).
    [Theory]
    [InlineData("plc-exchange-worker-v20")]
    [InlineData("plc-exchange-worker-v21")]
    public void VariantBuildsKeepTheirOutputAndArtifactsUnderArtifactsOutput(string name)
    {
        string root = StaticCheckVectorTests.Root;
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "tests/test-suites.json")))!.AsObject();
        string output = Path.Combine(root, "bin-build", "variant-probe", name);
        var project = MergeCheck.VariantProject(root, catalog[name]!.AsObject(), output);
        var row = Assert.Single(TiaMcp.Tests.Shared.ArtifactsProbe.Evaluate(root, [new(project.Path, project.Properties!)]));
        Assert.Equal("true", row.UseArtifactsOutput);
        Assert.Equal(output + Path.DirectorySeparatorChar, row.OutputPath, ignoreCase: true);
        Assert.StartsWith(MergeCheck.VariantArtifacts(output) + Path.DirectorySeparatorChar, row.IntermediateOutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(MergeCheck.VariantArtifacts(output) + Path.DirectorySeparatorChar, row.ProjectAssetsFile, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TimelineHasEveryTimedJob()
    {
        using var tree = new StaticTree();
        tree.Write("tests/test-suites.json", new JsonObject { ["fixture"] = Suite("tests/one.csproj") }.ToJsonString());
        tree.Write("tests/one.csproj", "<Project />");
        var result = MergeCheck.Run(tree.Root, Options.Parse([], Program.BooleanOptions), (_, _, _, _) => new(0, "", ""),
            args => new(0, args[0] == "merge-base" ? "abc" : args[0] == "diff" ? "README.md\0"
                : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
                : args.Contains("HEAD") ? "revision" : "", ""));
        Assert.Equal(0, result);
        var rows = File.ReadAllLines(Path.Combine(tree.Root, "bin-build/merge-check/timeline.tsv"));
        Assert.Equal("name\tstart_seconds\tend_seconds\telapsed_seconds\texit_code", rows[0]);
        var expected = new[] { "selection", "suite-stage", "check-repository", "check-dead-tool-references", "generate-tool-counts",
            "generate-real-machine-status", "wrap-long-lines" };
        Assert.Equal(expected.Order(), rows.Skip(1).Select(row => row.Split('\t')[0]).Order());
        foreach (var row in rows.Skip(1))
        {
            var fields = row.Split('\t');
            double Number(int index) => double.Parse(fields[index], System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(Number(1) <= Number(2)); Assert.True(Number(3) >= 0);
            Assert.Equal("0", fields[4]);
        }
        Assert.Equal("name\tstart_seconds\tend_seconds\telapsed_seconds\texit_code\nfixture\t1.250\t3.500\t2.250\t7\n",
            MergeCheck.Timeline([new("fixture", 2.25, new(7, "", ""), 1.25, 3.5)]));
    }

    [Fact]
    public void TimingHistoryUsesTheCommonCheckout()
    {
        using var tree = new StaticTree();
        Assert.Equal(Path.Combine(tree.Root, "main", "bin-build/check-timings"), MergeCheck.TimingHistory(tree.Root, args =>
        {
            Assert.Equal(new[] { "rev-parse", "--path-format=absolute", "--git-common-dir" }, args);
            return new(0, Path.Combine(tree.Root, "main", ".git") + "\n", "");
        }));
    }

    [Fact]
    public void SharedTransportFallbackPrintsItsPathAndRemovalInstructionOnce()
    {
        using var tree = new StaticTree();
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        tree.Write("tests/test-suites.json", new JsonObject { ["fixture"] = Suite("tests/one.csproj") }.ToJsonString());
        tree.Write("tests/one.csproj", "<Project />");
        Directory.CreateDirectory(Path.Combine(tree.Root, "eng"));
        var fallback = Path.GetFullPath(tree.Write("main/bin-build/transport-parallelism-4.txt", "WinError 10055\n"));
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "abc"
            : args[0] == "rev-parse" ? Path.Combine(tree.Root, "main", ".git") : "", "");
        using var captured = new StringWriter();
        var previous = Console.Out;
        try
        {
            Console.SetOut(captured);
            Assert.Equal(0, MergeCheck.Run(tree.Root,
                Options.Parse(["-All", "-DryRun", "-MaxParallelism=16", "-PublicApiRoot=" + sdk, "-Python=" + python], Program.BooleanOptions),
                (_, _, _, _) => throw new InvalidOperationException("Dry run must not launch checks."), Git));
        }
        finally { Console.SetOut(previous); }
        var line = Assert.Single(captured.ToString().Split('\n'),
            candidate => candidate.Contains("Transport release concurrency is capped at 4", StringComparison.Ordinal));
        Assert.Contains(fallback, line);
        Assert.Contains("After maintainer review, delete this marker to restore the cap of 8.", line);
    }

    [Fact]
    public void PreSuiteProgramsAlwaysBuildBeforeNoBuildRunsOnNarrowPlans()
    {
        var plan = Select(["src/Openness/Adapters/Policy/changed.cs"]);
        Assert.False(plan.Wide);
        foreach (var name in new[] { "adapter-inputs", "worker-isolation" })
        {
            var job = Assert.Single(plan.Checks, job => job.Name == name);
            Assert.True(job.Serial); Assert.Contains("--no-build", job.Arguments);
            Assert.Equal("Release", job.Arguments[Array.IndexOf(job.Arguments, "-c") + 1]);
            var source = job.Arguments.Single(arg => arg.EndsWith(".cs", StringComparison.Ordinal));
            Assert.Contains("file:" + source, plan.Builds.Keys);
        }
    }

    [Fact]
    public void WideFileProgramsBuildAsIndependentGroups()
    {
        using var tree = new StaticTree();
        tree.Write("scripts/a.cs", "#:project ../shared.csproj\nConsole.WriteLine(1);");
        tree.Write("scripts/b.cs", "#:project ../shared.csproj\nConsole.WriteLine(2);");
        var groups = FileBasedPrograms.BuildGroups(tree.Root, ["scripts/b.cs", "scripts/a.cs"], prebuiltReferences: true);
        Assert.Equal(2, groups.Length);
        Assert.All(groups, group => Assert.Single(group));
        Assert.Equal(new[] { "scripts/a.cs", "scripts/b.cs" }, groups.SelectMany(group => group));
    }

    [Fact]
    public void NarrowFileProgramsKeepTheSerialGroup()
    {
        using var tree = new StaticTree();
        tree.Write("scripts/a.cs", "#:project ../shared.csproj\nConsole.WriteLine(1);");
        tree.Write("scripts/b.cs", "#:project ../shared.csproj\nConsole.WriteLine(2);");
        var group = Assert.Single(FileBasedPrograms.BuildGroups(tree.Root, ["scripts/b.cs", "scripts/a.cs"]));
        Assert.Equal(new[] { "scripts/a.cs", "scripts/b.cs" }, group);
    }

    [Fact]
    public void PreSuiteChecksOverlapAndFinishBeforeThePool() => RunOverlappingPreSuiteChecks(updater: false);

    [Fact]
    public void UpdaterRunsBesideThePreSuiteChecksInMergeCheck() => RunOverlappingPreSuiteChecks(updater: true);

    [Fact]
    public void UpdaterOverlapContainsNoBundleNamedProcesses()
    {
        var plan = Select(["Directory.Build.props"]);
        var rules = DeliveryRules.Load(StaticCheckVectorTests.Root).Data;
        var bundleNames = DeliveryRules.Strings(rules["requiredFiles"])
            .Concat(DeliveryRules.Strings(rules["include"]!["files"]))
            .Concat(DeliveryRules.Strings(rules["legacyCleanup"]!["files"]))
            .Where(path => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("python", bundleNames);
        var companions = MergeCheck.UpdaterCompanionChecks(plan).ToArray();
        Assert.Equal(new[] { "adapter-inputs", "worker-isolation" }, companions.Select(job => job.Name));
        Assert.All(companions, job => Assert.DoesNotContain(Path.GetFileNameWithoutExtension(job.Executable), bundleNames));
        var diagnostics = Assert.Single(plan.Checks, job => job.Name == "native-diagnostics");
        Assert.Contains(Path.GetFileNameWithoutExtension(diagnostics.Executable), bundleNames);
    }

    [Theory]
    [InlineData("updater-exit")]
    [InlineData("updater-minimum")]
    [InlineData("pre-suite")]
    public void MergeFailsWhenAnOverlappingCheckFails(string failure) => RunOverlappingPreSuiteChecks(true, failure);

    private static void RunOverlappingPreSuiteChecks(bool updater, string? failure = null)
    {
        using var tree = new StaticTree();
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        tree.Write("scripts/a.cs", "#:project ../shared.csproj\nConsole.WriteLine(1);");
        tree.Write("scripts/b.cs", "#:project ../shared.csproj\nConsole.WriteLine(2);");
        tree.Write("src/Openness/Adapters/build/Test-AdapterInputs.cs", "Console.WriteLine(1);");
        tree.Write("src/Openness/Adapters/build/Test-WorkerIsolation.cs", "#:project ../../shared.csproj\nConsole.WriteLine(1);");
        Directory.CreateDirectory(Path.Combine(tree.Root, "eng"));
        const string project = "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
        tree.Write("tests/ordinary.csproj", project); tree.Write("tests/updater.csproj", project); tree.Write("tests/plc.csproj", project);
        var catalog = new JsonObject { ["ordinary"] = Suite("tests/ordinary.csproj"),
            ["plc-exchange-worker-v20"] = Suite("tests/plc.csproj", "-p:EngineRelease=20"),
            ["plc-exchange-worker-v21"] = Suite("tests/plc.csproj", "-p:EngineRelease=21") };
        if (updater) catalog["updater"] = Suite("tests/updater.csproj");
        if (failure == "updater-minimum") catalog["updater"]!["minimumPassed"] = 2;
        tree.Write("tests/test-suites.json", catalog.ToJsonString());
        int finished = 0, updaterRuns = 0;
        int expected = updater ? 4 : 3;
        using var overlap = new Barrier(expected - 1);
        var calls = new ConcurrentQueue<string[]>();
        void PreSuite()
        {
            Assert.True(overlap.SignalAndWait(TimeSpan.FromSeconds(120)));
            Interlocked.Increment(ref finished);
        }
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray(); calls.Enqueue(args);
            Assert.DoesNotContain(args, arg => arg.StartsWith("-getItem:", StringComparison.Ordinal));
            var check = args.FirstOrDefault(arg => arg.EndsWith("Test-AdapterInputs.cs", StringComparison.Ordinal)
                || arg.EndsWith("Test-WorkerIsolation.cs", StringComparison.Ordinal) || arg.EndsWith("Test-NativeDiagnostics.py", StringComparison.Ordinal));
            if (check != null && args[0] != "build")
            {
                if (check.EndsWith(".cs", StringComparison.Ordinal))
                {
                    PreSuite();
                    Assert.Contains("--no-build", args);
                    var directory = args[Array.IndexOf(args, "--evidence-directory") + 1];
                    Directory.CreateDirectory(directory);
                    var file = check.EndsWith("Test-AdapterInputs.cs", StringComparison.Ordinal) ? "input-results.json" : "worker-isolation-results.json";
                    File.WriteAllText(Path.Combine(directory, file), "{}");
                }
                else
                {
                    Assert.Equal(expected - 1, Volatile.Read(ref finished));
                    var directory = args[Array.IndexOf(args, "--output") + 1];
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(Path.Combine(directory, "result.json"), "{\"behaviorChecks\":36,\"rejectionChecks\":5,\"nativeTiaExecuted\":false}");
                    Interlocked.Increment(ref finished);
                }
            }
            WriteApprovalEvidence(args);
            if (failure == "pre-suite" && check?.EndsWith("Test-AdapterInputs.cs", StringComparison.Ordinal) == true && args[0] != "build")
                return new(1, "", "pre-suite fixture failure");
            if (args[0] == "test")
            {
                var directory = args[Array.IndexOf(args, "--results-directory") + 1];
                var name = Path.GetFileName(directory);
                if (name == "updater") { Interlocked.Increment(ref updaterRuns); PreSuite(); }
                else Assert.Equal(expected, Volatile.Read(ref finished));
                if (name.StartsWith("plc-exchange-worker-", StringComparison.Ordinal))
                    Assert.Equal(Path.GetFullPath(Path.Combine(tree.Root, "bin-build/merge-check/suites/compiled", name)), Path.GetFullPath(args[Array.IndexOf(args, "--output") + 1]));
                WriteTrx(Path.Combine(directory, name + ".trx"), [name]);
                if (name == "updater" && failure == "updater-exit") return new(1, "", "updater fixture failure");
            }
            if (args[0] == "build" && args.Contains("-p:TiaMcpCollectFileBasedPrograms=true")) Assert.Contains("-p:BuildProjectReferences=false", args);
            return new(0, args.SequenceEqual(new[] { "--self-test" })
                ? "COMPLETE: 1 native harness safety checks passed; live TIA tests NOT RUN" : "Passed: 157\n", "");
        }
        var result = MergeCheck.Run(tree.Root, Options.Parse(["-All", "-MaxParallelism=4", "-PublicApiRoot=" + sdk, "-Python=" + python], Program.BooleanOptions),
            Process, args => new(0, args[0] == "merge-base" ? "abc"
                : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
                : args.Contains("HEAD") ? "revision" : "", ""), (_, _) => 0);
        if (failure == null) Assert.Equal(0, result);
        else Assert.Equal(1, result);
        Assert.Equal(expected, finished); Assert.Equal(updater ? 1 : 0, updaterRuns);
        var snapshot = calls.ToArray();
        Assert.Single(snapshot, args => args.Length > 1 && args[0] == "msbuild"
            && Path.GetFullPath(args[1]) == Path.GetFullPath(Path.Combine(tree.Root, TiaReleaseMatrix.TraversalPath)) && args.Contains("-t:Restore"));
        Assert.DoesNotContain(snapshot, args => args[0] == "build" && args[1].EndsWith("plc.csproj", StringComparison.Ordinal));
        var traversal = XDocument.Load(Path.Combine(tree.Root, "bin-build/merge-check/build.proj"));
        var properties = traversal.Descendants("AdditionalProperties").Select(node => node.Value).ToArray();
        Assert.Equal(2, properties.Count(value => value.StartsWith("EngineRelease=", StringComparison.Ordinal)));
        Assert.Equal("UseAppHost=true", Assert.Single(properties, value => !value.StartsWith("EngineRelease=", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComposedToolArgumentsParseWithTheRealOptionTable(bool docsOnly)
    {
        var plan = Select(docsOnly ? ["README.md"] : ["Directory.Build.props"]);
        var jobs = plan.Checks.Where(job => job.Arguments[0] == typeof(Program).Assembly.Location).ToArray();
        Assert.NotEmpty(jobs);
        foreach (var job in jobs)
        {
            Assert.Contains(job.Arguments[1], CommandLine.Commands);
            Options.Parse(job.Arguments[2..], Program.BooleanOptions);
        }
    }

    [Theory]
    [InlineData("adapter-inputs", "input-results.json")]
    [InlineData("worker-isolation", "worker-isolation-results.json")]
    public void SuccessfulEvidenceJobRequiresItsResultFile(string name, string file)
    {
        using var tree = new StaticTree();
        var result = new CommandResult(0, "passed", "");
        Assert.Contains(file, Assert.Throws<ReleaseException>(() => MergeCheck.CheckResult(name, result, tree.Root)).Message);
        tree.Write(name + "/" + file, "{}");
        Assert.Equal(result, MergeCheck.CheckResult(name, result, tree.Root));
        Assert.Equal(7, MergeCheck.CheckResult(name, result with { ExitCode = 7 }, tree.Root).ExitCode);
    }

    [Fact]
    public void ChangeSetUnionsCommittedWorkingAndUntrackedPathsAndRequiresMergeBase()
    {
        var calls = new List<string[]>();
        CommandResult Git(string[] args)
        {
            calls.Add(args);
            return new(0, args[0] == "merge-base" ? "abc\n" : args[0] == "ls-files" ? "new.cs\0" : args[^1] == "HEAD" ? "work.cs\0same.cs\0" : "committed.cs\0same.cs\0", "");
        }
        Assert.Equal(new[] { "committed.cs", "new.cs", "same.cs", "work.cs" }, MergeCheck.ChangeSet("main", Git));
        Assert.Equal(new[] { "merge-base", "main", "HEAD" }, calls[0]);
        Assert.Equal(new[] { "diff", "--no-renames", "--name-only", "-z", "abc..HEAD" }, calls[1]);
        Assert.Throws<ReleaseException>(() => MergeCheck.ChangeSet("missing", _ => new(1, "", "unknown revision")));
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/manuals/example.md")]
    [InlineData("docs/eng/scripts/checks/offline_fixtures.py")]
    [InlineData("")]
    public void DocsPlanHasExactlyFourChecksAndNoBuildsOrSuites(string path)
    {
        var plan = Select(path.Length == 0 ? [] : [path]);
        Assert.True(plan.DocsOnly);
        Assert.Empty(plan.Builds);
        Assert.Empty(plan.Suites);
        Assert.Equal(new[] { "check-repository", "check-dead-tool-references", "generate-tool-counts", "generate-real-machine-status" },
            plan.Checks.Select(job => job.Name));
        Assert.False(plan.Checks[2].PostSuite);
        Assert.True(plan.Checks[3].PostSuite);
        Assert.DoesNotContain("-NoAnalyzer", plan.Checks[0].Arguments);
    }

    [Theory]
    [InlineData("reference/x.md")]
    [InlineData("reference/tool-examples/metadata.json")]
    [InlineData("manifest/contracts/v4/responses/example.json")]
    [InlineData("manifest/package-manifest.json")]
    [InlineData("hooks/hooks.json")]
    [InlineData("schemas/input.json")]
    [InlineData("plugin/entry.json")]
    [InlineData(".claude-plugin/plugin.json")]
    [InlineData("third_party/library/source.cs")]
    [InlineData("scripts/ecosystem/tool.py")]
    [InlineData("scripts/operations/tool.py")]
    [InlineData("content/scripts/ecosystem/tool.py")]
    [InlineData("content/scripts/operations/tool.py")]
    [InlineData("templates/standards/tiamcp.basic/README.md")]
    [InlineData("content/templates/standards/tiamcp.basic/README.md")]
    [InlineData("content/hooks/hooks.json")]
    [InlineData("content/plugin/skill/SKILL.md")]
    [InlineData("content/reference/x.md")]
    [InlineData("content/reference/tool-examples/metadata.json")]
    [InlineData("docs/reference/real-machine-ledger.md")]
    [InlineData("docs/reference/version-tool-catalog.md")]
    [InlineData("docs/reference/tool-matrix.md")]
    [InlineData("docs/releases/v4.0.0-tool-migration.md")]
    public void UnmappedAndGeneratedDocumentsSelectEverythingAndNameTheirReason(string path)
    {
        var plan = Select([path], closures: new() { ["release-tool"] = new() { path } }, mentions: (_, _) => true);
        Assert.False(plan.DocsOnly);
        Assert.True(plan.Wide);
        Assert.Equal(Catalog().Count, plan.Suites.Count);
        Assert.Contains(path, plan.Builds["eight-release-table"]);
        Assert.Contains(path, MergeCheck.Describe(plan));
    }

    [Theory]
    [InlineData("Directory.Build.props")]
    [InlineData("Directory.Build.targets")]
    [InlineData("Directory.Packages.props")]
    [InlineData("global.json")]
    [InlineData("NuGet.Config")]
    [InlineData(".editorconfig")]
    [InlineData("Version.props")]
    [InlineData("eng/msbuild/Version.props")]
    [InlineData("TiaPortalOpenness.slnx")]
    [InlineData("tests/test-suites.json")]
    [InlineData("src/Core/Shared/Adapter.Sources.props")]
    [InlineData("eng/msbuild/CodeAnalysis.props")]
    [InlineData("tests/Shared/new.cs")]
    [InlineData("eng/common/new.cs")]
    [InlineData("eng/common/TiaMcp.BuildCommon/Repository.cs")]
    public void EveryWideRuleSelectsAllRegisteredSuitesAndProductBuilds(string path)
    {
        var plan = Select([path]);
        Assert.True(plan.Wide);
        Assert.Equal(Catalog().Count, plan.Suites.Count);
        Assert.True(plan.Table);
        Assert.Contains(MergeCheck.ConfigurationProject, plan.Builds.Keys);
        Assert.Contains(MergeCheck.DiagnosticsProject, plan.Builds.Keys);
        Assert.Contains("file:eng/scripts/checks/a.cs", plan.Builds.Keys);
    }

    [Fact]
    public void EvaluatedClosureIncludesTransitiveAndGlobbedInputsOncePerPropertyPair()
    {
        var catalog = new JsonObject { ["one"] = Suite("tests/one.csproj"), ["same"] = Suite("tests/one.csproj"), ["two"] = Suite("tests/two.csproj") };
        var calls = new ConcurrentDictionary<string, int>();
        MergeCheck.Evaluation Evaluate(string project, string[] props)
        {
            calls.AddOrUpdate(project, 1, (_, count) => count + 1);
            return project switch
            {
                "tests/one.csproj" => new([], ["src/dependency.csproj"]),
                "src/dependency.csproj" => new(["src/globbed-new.cs"], []),
                _ => new([], [])
            };
        }
        var closures = MergeCheck.Closures(catalog, [], "sdk", Evaluate);
        Assert.Equal(1, calls["tests/one.csproj"]);
        Assert.Contains("src/globbed-new.cs", closures["same"]);
        var plan = Select(["README.md", "src/globbed-new.cs"], catalog, closures);
        Assert.False(plan.Wide);
        Assert.Equal(new[] { "one", "same" }, plan.Suites.Keys.Order());
        Assert.Equal(new[] { "two" }, Select(["tests/two.csproj"], catalog, closures).Suites.Keys);
    }

    [Fact]
    public void RealUnmappedPropsFileStaysWideDespiteTextMentions()
    {
        const string path = "src/Workbench/Directory.Build.props";
        Assert.True(File.Exists(Path.Combine(StaticCheckVectorTests.Root, path)));
        var plan = Select([path], mentions: (_, _) => true);
        Assert.True(plan.Wide);
        Assert.Equal(Catalog().Count, plan.Suites.Count);
        Assert.Contains(path, plan.Builds["eight-release-table"]);
    }

    [Theory]
    [InlineData("src/DeletedGlobbedSource.cs")]
    [InlineData("src/Workbench/App/RenamedAway.xaml")]
    [InlineData("new-top-level/file.cs")]
    public void TextMentionsCannotMapAnOtherwiseUnknownPath(string path)
    {
        var plan = Select([path], mentions: (_, _) => true);
        Assert.True(plan.Wide);
        Assert.Equal(Catalog().Count, plan.Suites.Count);
        Assert.Contains(path, plan.Builds["eight-release-table"]);
    }

    [Fact]
    public void TextMentionsAddSuitesWhenAClosureAlreadyMapsThePath()
    {
        var catalog = new JsonObject { ["one"] = Suite("tests/one/a.csproj"), ["two"] = Suite("tests/two/b.csproj"), ["three"] = Suite("tests/three/c.csproj") };
        var plan = Select(["src/shared.cs"], catalog, new() { ["one"] = new() { "src/shared.cs" } },
            mentions: (name, directory) => name == "shared.cs" && directory == "tests/two");
        Assert.False(plan.Wide);
        Assert.Equal(new[] { "one", "two" }, plan.Suites.Keys.Order());
    }

    [Fact]
    public void EvaluationReadsEveryItemKindIncludingWpfInputs()
    {
        using var tree = new StaticTree();
        var items = new JsonObject();
        string[] kinds = ["Compile", "EmbeddedResource", "None", "Content", "Page", "ApplicationDefinition", "Resource", "ProjectReference"];
        foreach (var kind in kinds)
            items[kind] = new JsonArray(new JsonObject { ["FullPath"] = Path.Combine(tree.Root, kind), ["DefiningProjectFullPath"] = Path.Combine(tree.Root, "test.csproj") });
        var result = MergeCheck.Evaluate(tree.Root, "test.csproj", [], (_, args, _, _) =>
        {
            Assert.Contains("-getItem:Compile,EmbeddedResource,None,Content,Page,ApplicationDefinition,Resource,ProjectReference", args);
            return new(0, new JsonObject { ["Items"] = items, ["Properties"] = new JsonObject { ["MSBuildAllProjects"] = "" } }.ToJsonString(), "");
        }, "dotnet");
        Assert.Equal(new[] { "ProjectReference" }, result.Projects);
        Assert.Equal(kinds.Where(kind => kind != "ProjectReference").Append("test.csproj").Order(StringComparer.Ordinal), result.Inputs.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Page", "src/Workbench/App/Views/Pane.xaml")]
    [InlineData("ApplicationDefinition", "src/Workbench/App/App.xaml")]
    [InlineData("Resource", "src/Workbench/App/Resources/Icon.png")]
    public void WpfItemsSelectTheirOwningSuiteWithoutGoingWide(string kind, string path)
    {
        using var tree = new StaticTree();
        var catalog = new JsonObject { ["gui"] = Suite("tests/gui.csproj"), ["other"] = Suite("tests/other.csproj") };
        var closures = MergeCheck.Closures(catalog, [], "sdk", (project, properties) => MergeCheck.Evaluate(tree.Root, project, properties,
            (_, _, _, _) => new(0, new JsonObject
            {
                ["Items"] = new JsonObject { [kind] = project == "tests/gui.csproj" ? new JsonArray(new JsonObject { ["FullPath"] = Path.Combine(tree.Root, path) }) : new JsonArray() },
                ["Properties"] = new JsonObject { ["MSBuildAllProjects"] = "" }
            }.ToJsonString(), ""), "dotnet"));
        var plan = Select([path], catalog, closures);
        Assert.False(plan.Wide);
        Assert.Equal(new[] { "gui" }, plan.Suites.Keys);
    }

    // ARCH-5D-1: a multi-targeting library's outer evaluation has no Compile items; a file it compiles in any one framework
    // still selects every suite whose project references the library, not only projects that link the file.
    [Theory]
    [InlineData("net10.0")]
    [InlineData("net48")]
    public void MultiTargetLibrarySourcesSelectEveryReferencingSuite(string framework)
    {
        using var tree = new StaticTree();
        const string path = "src/Core/Logic/Siemens/StartdriveLogic.cs", library = "src/Core/Logic/TiaMcp.Logic.csproj";
        var catalog = new JsonObject { ["tool-pipeline"] = Suite("tests/pipeline.csproj"), ["other"] = Suite("tests/other.csproj") };
        JsonArray Rows(params string[] paths) => new(paths.Select(p => (JsonNode)new JsonObject { ["FullPath"] = Path.Combine(tree.Root, p) }).ToArray());
        var closures = MergeCheck.Closures(catalog, [], "sdk", (project, properties) => MergeCheck.Evaluate(tree.Root, project, properties,
            (_, args, _, _) =>
            {
                var inner = args.FirstOrDefault(arg => arg.StartsWith("-p:TargetFramework=", StringComparison.Ordinal))?["-p:TargetFramework=".Length..];
                var items = new JsonObject { ["Compile"] = Rows(), ["ProjectReference"] = Rows() };
                var values = new JsonObject { ["MSBuildAllProjects"] = "", ["TargetFramework"] = inner ?? "", ["TargetFrameworks"] = "" };
                if (project == "tests/pipeline.csproj") items["ProjectReference"] = Rows(library);
                else if (project == library && inner == null) values["TargetFrameworks"] = "net10.0;net48";
                else if (project == library && inner == framework) items["Compile"] = Rows(path);
                return new(0, new JsonObject { ["Items"] = items, ["Properties"] = values }.ToJsonString(), "");
            }, "dotnet"));
        var plan = Select([path], catalog, closures);
        Assert.False(plan.Wide);
        Assert.Contains("tool-pipeline", plan.Suites.Keys);
        Assert.DoesNotContain("other", plan.Suites.Keys);
    }

    [Theory]
    [InlineData("eng/scripts/checks/Test-CampaignInputs.py")]
    [InlineData("eng/scripts/checks/Test-CampaignInputs.cs")]
    [InlineData("eng/scripts/checks/Test-ResourceDiscovery.py")]
    [InlineData("eng/scripts/checks/offline_fixtures.py")]
    [InlineData("eng/scripts/checks/tool_usage_checks.py")]
    [InlineData("eng/scripts/mcp_results.py")]
    public void CampaignSelfTestsAlwaysBuildTheValidator(string path)
    {
        var plan = Select([path]);
        Assert.False(plan.Wide);
        Assert.Contains(path, plan.Builds["file:eng/scripts/checks/Test-CampaignInputs.cs"]);
        Assert.Contains(plan.Checks, job => job.Name == "campaign-self-test");
        Assert.Contains(plan.Checks, job => job.Name == "campaign-validator-self-test");
    }

    [Theory]
    [InlineData("eng/scripts/checks/Test-ToolUsage.py")]
    [InlineData("eng/scripts/checks/Test-CampaignInputs.py")]
    [InlineData("eng/scripts/checks/Test-CampaignInputs.cs")]
    [InlineData("eng/scripts/checks/Snapshot-ToolContracts.py")]
    [InlineData("eng/scripts/checks/release_tool_families.py")]
    [InlineData("eng/scripts/checks/Test-ResourceDiscovery.py")]
    [InlineData("eng/scripts/checks/offline_fixtures.py")]
    [InlineData("eng/scripts/checks/tool_usage_checks.py")]
    [InlineData("eng/scripts/mcp_results.py")]
    public void WorkerScriptInputsBuildAndRunBothReleaseFixtures(string path)
    {
        var plan = Select([path]);
        Assert.False(plan.Wide);
        foreach (var suite in new[] { "adapter-diagnostics", "harness", "release-tool" })
            Assert.Contains(path, plan.Suites[suite]);
        foreach (var build in new[] { "eight-release-table", "plc-fixtures", MergeCheck.SourceHostProject, MergeCheck.ApiCompileProject,
            "campaign-file-program", MergeCheck.EngineHarnessProject, MergeCheck.AdapterDiagnosticsProject })
            Assert.Contains(path, plan.Builds[build]);
        foreach (var key in new[] { "20", "21", "21.1" })
        {
            Assert.Contains(plan.Checks, job => job.Name == "usage-v" + key + "-plc");
            Assert.Contains(plan.Checks, job => job.Name == "campaign-inputs-v" + key + "-plc");
            Assert.DoesNotContain(plan.Checks, job => job.Name == "approval-v" + key + "-host");
        }
    }

    [Theory]
    [InlineData("eng/scripts/checks/Test-RealTasks.py")]
    [InlineData("eng/scripts/mcp_results.py")]
    [InlineData("manifest/tools-list.json")]
    [InlineData("manifest/version-tools.json")]
    [InlineData("manifest/real-machine-status.json")]
    [InlineData("manifest/contracts/v4/baseline/20.json")]
    [InlineData("manifest/contracts/v4/baseline/21.json")]
    [InlineData("content/reference/tool-examples/calls.json")]
    [InlineData("content/reference/tool-examples/languages/FC_Add.scl")]
    public void RealTaskInputsSelectTheOfflineSelfTest(string path)
    {
        AssertRealTaskSelfTest(Select([path]));
    }

    [Fact]
    public void RealTaskInputsAndFullChecksNeverDuplicateTheOfflineSelfTest()
    {
        AssertRealTaskSelfTest(Select(["eng/scripts/checks/Test-RealTasks.py", "eng/scripts/mcp_results.py"]));
        AssertRealTaskSelfTest(Select(["manifest/tools-list.json", "manifest/contracts/v4/baseline/20.json",
            "content/reference/tool-examples/calls.json", "eng/scripts/checks/Test-RealTasks.py"]));
        AssertRealTaskSelfTest(Select([], all: true));
    }

    private static void AssertRealTaskSelfTest(MergeCheck.Plan plan)
    {
        const string script = "eng/scripts/checks/Test-RealTasks.py";
        var job = Assert.Single(plan.Checks, check => check.Name == "Test-RealTasks" || check.Arguments.Contains(script));
        Assert.Equal("Test-RealTasks", job.Name);
        Assert.Equal("python", job.Executable);
        Assert.Equal(new[] { script, "--self-test" }, job.Arguments);
    }

    [Theory]
    [InlineData("eng/scripts/other/Test-RealTasks.py")]
    [InlineData("eng/scripts/checks/mcp_results.py")]
    [InlineData("eng/scripts/other/tools-list.json")]
    [InlineData("eng/scripts/other/version-tools.json")]
    [InlineData("eng/scripts/other/real-machine-status.json")]
    [InlineData("eng/scripts/other/20.json")]
    [InlineData("eng/scripts/other/21.json")]
    [InlineData("eng/scripts/other/calls.json")]
    [InlineData("eng/scripts/other/FC_Add.scl")]
    [InlineData("eng/scripts/other/run.json")]
    [InlineData("eng/scripts/other/calls.jsonl")]
    public void UnrelatedFilesDoNotSelectRealTasks(string path)
    {
        var plan = Select([path]);
        Assert.False(plan.Wide);
        Assert.DoesNotContain(plan.Checks, job => job.Name == "Test-RealTasks" || job.Arguments.Contains("eng/scripts/checks/Test-RealTasks.py"));
    }

    [Theory]
    [InlineData("eng/scripts/checks/Test-ResourceDiscovery.py")]
    [InlineData("eng/scripts/checks/offline_fixtures.py")]
    [InlineData("eng/scripts/checks/tool_usage_checks.py")]
    [InlineData("eng/scripts/mcp_results.py")]
    public void ResourceDiscoveryImportsSelectEachDependentSelfTest(string path)
    {
        var plan = Select([path]);
        foreach (var name in new[] { "Test-ResourceDiscovery", "Test-ReleaseApprovalGate", "Test-ReleaseSmoke", "Test-RelocatedBundle" })
            Assert.Equal(new[] { "eng/scripts/checks/" + name + ".py", "--self-test" }, Assert.Single(plan.Checks, job => job.Name == name).Arguments);
        Assert.Contains(plan.Checks, job => job.Name == "ecosystem-self-test" && job.Arguments.Contains("--self-test"));
        Assert.Contains(plan.Checks, job => job.Name == "contract-self-test" && job.Arguments.Contains("self-test"));
        Assert.Contains(plan.Checks, job => job.Name == "contract-verify" && job.Arguments.Contains("verify"));
        Assert.Equal(path == "eng/scripts/checks/offline_fixtures.py", plan.Checks.Any(job => job.Name == "Test-NativeLifecycle"));
        Assert.Equal(path is "eng/scripts/checks/offline_fixtures.py" or "eng/scripts/mcp_results.py",
            plan.Checks.Any(job => job.Name == "Test-NativeMcpSession"));
    }

    [Theory]
    [InlineData("eng/scripts/checks/Test-ReleaseApprovalGate.py", "Test-ReleaseApprovalGate", "Test-ReleaseSmoke")]
    [InlineData("eng/scripts/checks/Test-ReleaseSmoke.py", "Test-ReleaseSmoke")]
    [InlineData("eng/scripts/checks/Test-RelocatedBundle.py", "Test-RelocatedBundle")]
    [InlineData("eng/scripts/checks/Test-V21Ecosystem.py", "ecosystem-self-test")]
    [InlineData("eng/scripts/checks/Test-NativeLifecycle.py", "Test-NativeLifecycle")]
    [InlineData("eng/scripts/checks/Test-NativeMcpSession.py", "Test-NativeMcpSession")]
    [InlineData("eng/scripts/checks/Compare-NativeCallOrder.py", "Compare-NativeCallOrder")]
    [InlineData("eng/scripts/checks/phase6_groups.py", "contract-self-test")]
    [InlineData("eng/scripts/checks/snapshot_text_migration.py", "contract-self-test")]
    [InlineData("eng/scripts/other/offline_fixtures.py")]
    [InlineData("eng/scripts/checks/mcp_results.py")]
    [InlineData("eng/scripts/call_latency.py")]
    public void StandaloneAndUnrelatedScriptsKeepTheNarrowPlan(string path, params string[] selfTests)
    {
        var plan = Select([path]);
        Assert.False(plan.Wide);
        Assert.Equal(new[] { "release-tool", "source-contracts" }, plan.Suites.Keys.Order());
        Assert.Equal(new[] { "tests/release.csproj", "tests/source.csproj" }, plan.Builds.Keys.Order());
        Assert.DoesNotContain(plan.Checks, job => job.Isolated);
        Assert.Contains(plan.Checks, job => job.Name == "contract-verify");
        Assert.Equal(selfTests.Order(), plan.Checks.Where(job => job.Arguments.Contains("--self-test") || job.Arguments.Contains("self-test"))
            .Select(job => job.Name).Order());
    }

    [Theory]
    [InlineData("eng/scripts/checks/Test-FoundationTransport.py", false, false, false)]
    [InlineData("eng/scripts/checks/Test-StdioFraming.py", false, false, false)]
    [InlineData("eng/scripts/checks/call_latency.py", false, false, false)]
    [InlineData("eng/scripts/checks/Snapshot-ToolContracts.py", true, true, false)]
    [InlineData("eng/scripts/checks/release_tool_families.py", true, true, true)]
    public void TransportScriptsOnlySelectTheirOwnDependents(string path, bool worker, bool snapshot, bool relocated)
    {
        var plan = Select([path]);
        Assert.False(plan.Wide);
        Assert.Equal(worker, plan.Builds.ContainsKey(MergeCheck.ApiCompileProject));
        Assert.Equal(snapshot, plan.Checks.Any(job => job.Name == "contract-self-test"));
        Assert.Equal(relocated, plan.Checks.Any(job => job.Name == "Test-RelocatedBundle"));
        Assert.DoesNotContain("file:eng/scripts/checks/Test-CampaignInputs.cs", plan.Builds.Keys);
        Assert.DoesNotContain(plan.Checks, job => job.Name is "campaign-self-test" or "campaign-validator-self-test" or "Test-ResourceDiscovery"
            or "approval-v20-host" or "approval-v21-host" or "approval-v21.1-host");
    }

    [Theory]
    [InlineData("src/Openness/Adapters.Contracts/Releases/OpennessApi.AssemblyIdentity.cs", false, true, true)]
    [InlineData("src/Openness/Adapters.Contracts/Releases/ReleaseToolFamilies.cs", false, false, true)]
    [InlineData("eng/scripts/checks/release_tool_families.py", false, true, false)]
    [InlineData("eng/msbuild/TiaReleases.props", true, true, true)]
    public void ReleaseTableInputsSelectContractAndTransportConsumers(string path, bool wide, bool relocated, bool approval)
    {
        var plan = Select([path]);
        Assert.Equal(wide, plan.Wide);
        Assert.True(MergeCheck.WorkerChange(false, [path]));
        Assert.Contains("eight-release-table", plan.Builds.Keys);
        Assert.Contains("plc-fixtures", plan.Builds.Keys);
        Assert.Contains(MergeCheck.ApiCompileProject, plan.Builds.Keys);
        Assert.Contains("adapter-diagnostics", plan.Suites.Keys);
        Assert.Contains("harness", plan.Suites.Keys);
        string[] Arguments(string name)
        {
            var job = Assert.Single(plan.Checks, candidate => candidate.Name == name);
            Assert.Equal("python", job.Executable);
            return job.Arguments;
        }
        Assert.Equal(new[] { "eng/scripts/checks/Snapshot-ToolContracts.py", "verify" }, Arguments("contract-verify"));
        Assert.Equal(new[] { "eng/scripts/checks/Snapshot-ToolContracts.py", "self-test" }, Arguments("contract-self-test"));
        Assert.Equal(new[] { "eng/scripts/checks/Test-FoundationTransport.py", "--self-test" }, Arguments("Test-FoundationTransport"));
        Assert.Equal(relocated, plan.Checks.Any(job => job.Name == "Test-RelocatedBundle"));
        if (relocated) Assert.Equal(new[] { "eng/scripts/checks/Test-RelocatedBundle.py", "--self-test" }, Arguments("Test-RelocatedBundle"));
        foreach (var key in new[] { "20", "21", "21.1" })
        {
            var usage = Arguments("usage-v" + key + "-plc");
            Assert.Equal("eng/scripts/checks/Test-ToolUsage.py", usage[0]);
            Assert.Equal(key, usage[Array.IndexOf(usage, "--releases") + 1]);
            Assert.Equal(approval, plan.Checks.Any(job => job.Name == "approval-v" + key + "-host"));
        }
        var transport = Arguments("foundation-transport-plc");
        Assert.Equal("eng/scripts/checks/Test-FoundationTransport.py", transport[0]);
        Assert.Contains("--plc-worker", transport);
        Assert.Equal(new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21", "21.1" },
            transport[(Array.IndexOf(transport, "--releases") + 1)..Array.IndexOf(transport, "--plc-sdk-worker")]);
        Assert.Equal(wide, plan.Checks.Any(job => job.Name == "Test-ResourceDiscovery"));
        Assert.Equal(wide, plan.Checks.Any(job => job.Name == "campaign-self-test"));
    }

    [Theory]
    [InlineData("eng/scripts/checks/Test-FoundationProxyIdentity.cs")]
    [InlineData("eng/common/TiaMcp.BuildCommon/FoundationProxyIdentity.cs")]
    [InlineData("src/Openness/PlcWorker/WorkerOperations.cs")]
    [InlineData("src/Openness/Adapters/Native/Plc/PlcBatchImport.cs")]
    [InlineData("src/Openness/Adapters/Native/Plc/PlcExternalSourceDelete.cs")]
    [InlineData("src/Openness/Adapters.Contracts/Common/IWorkerOperationReply.cs")]
    [InlineData("src/Core/Shared/NativePathSelection.cs")]
    [InlineData("src/Core/Shared/NativeInputPolicy.cs")]
    public void ProxyIdentityInputsSelectTheManagedStandIn(string path)
    {
        var check = Assert.Single(Select([path]).Checks, job => job.Name == "proxy-identity");
        Assert.Equal(new[] { "run", "eng/scripts/checks/Test-FoundationProxyIdentity.cs", "--", "-WorkDir", Path.Combine("output", "proxy-identity") },
            check.Arguments);
        Assert.DoesNotContain(Select(["src/Openness/Adapters/Native/Hmi/UnifiedWorker.cs"]).Checks, job => job.Name == "proxy-identity");
    }

    [Fact]
    public void ProxyIdentityInputsExist()
    {
        foreach (var path in FoundationProxyIdentity.Inputs) Assert.True(File.Exists(Path.Combine(StaticCheckVectorTests.Root, path)), path);
    }

    [Theory]
    [InlineData("eng/scripts/checks/Test-FoundationTransport.py")]
    [InlineData("eng/scripts/checks/Test-ResourceDiscovery.py")]
    [InlineData("Directory.Build.props")]
    [InlineData("eng/scripts/checks/Test-StdioFraming.py")]
    [InlineData("eng/scripts/checks/offline_fixtures.py")]
    [InlineData("eng/scripts/checks/tool_usage_checks.py")]
    [InlineData("eng/scripts/mcp_results.py")]
    [InlineData("eng/scripts/checks/release_tool_families.py")]
    [InlineData("eng/scripts/checks/call_latency.py")]
    [InlineData("eng/scripts/checks/Snapshot-ToolContracts.py")]
    public void TransportClientChangesSelectLoopbackSelfTests(string path)
    {
        var plan = Select([path]);
        var check = Assert.Single(plan.Checks, job => job.Name == "Test-FoundationTransport");
        Assert.Equal(new[] { "eng/scripts/checks/Test-FoundationTransport.py", "--self-test" }, check.Arguments);
        Assert.Contains(plan.Checks, job => job.Name == "foundation-transport");
        Assert.Contains(plan.Checks, job => job.Name == "foundation-transport-plc");
        Assert.Contains(plan.Checks, job => job.Name == "stdio-framing");
    }

    [Theory]
    [InlineData("src/Host/FoundationHost/StdioFrameTransport.cs")]
    [InlineData("src/Host/Pipeline/ToolHostPipeline.cs")]
    [InlineData("src/Channels/WorkerChannel/Channel.cs")]
    [InlineData("src/Openness/PlcWorker/Program.cs")]
    [InlineData("src/Core/Shared/ProgressHeartbeat.cs")]
    [InlineData("src/Host/Pipeline/ProgressHeartbeat.cs")]
    [InlineData("tests/TestFixtures/TiaMcp.WorkerChannel.TransportFixture/Program.cs")]
    [InlineData("eng/scripts/checks/Test-FoundationTransport.py")]
    [InlineData("eng/scripts/checks/Test-ResourceDiscovery.py")]
    [InlineData("eng/scripts/checks/Test-StdioFraming.py")]
    [InlineData("src/Openness/Adapters/Diagnostics/NativeCallDiagnostics.cs")]
    [InlineData("src/Openness/Adapters/Session/AdapterRoot.WorkerSession.cs")]
    [InlineData("src/Openness/Adapters/Native/Session/SessionCallbackPrimitives.cs")]
    [InlineData("src/Openness/Adapters/Native/Session/SessionProcessIdentity.cs")]
    [InlineData("eng/scripts/checks/offline_fixtures.py")]
    [InlineData("eng/scripts/checks/tool_usage_checks.py")]
    [InlineData("eng/scripts/mcp_results.py")]
    [InlineData("eng/scripts/checks/release_tool_families.py")]
    [InlineData("eng/scripts/checks/call_latency.py")]
    [InlineData("eng/scripts/checks/Snapshot-ToolContracts.py")]
    public void TransportInputsSelectTheRealStdioFramingJob(string path)
    {
        var plan = Select([path], closures: new() { ["foundation-api"] = new(StringComparer.OrdinalIgnoreCase) { path } });
        Assert.False(plan.Wide);
        var job = Assert.Single(plan.Checks, job => job.Name == "stdio-framing");
        Assert.Equal("python", job.Executable);
        Assert.True(job.PostSuite);
        Assert.True(job.Isolated);
        Assert.DoesNotContain("--self-test", job.Arguments);
        Assert.Equal(new[] { "eng/scripts/checks/Test-StdioFraming.py", "--exe",
            "artifacts/bin/TiaMcp.FoundationHost/release/TiaMcp.FoundationHost.exe", "--release", "19", "--iterations", "2000",
            "--output", Path.Combine("output", "stdio-framing") }, job.Arguments);
        Assert.Contains(MergeCheck.SourceHostProject, plan.Builds.Keys);
        Assert.Contains(MergeCheck.TransportFixtureProject, plan.Builds.Keys);
        foreach (var build in new[] { "eight-release-table", "plc-fixtures", MergeCheck.SourceHostProject, MergeCheck.TransportFixtureProject })
            Assert.Contains(path, plan.Builds[build]);
        Assert.Contains(plan.Checks, candidate => candidate.Name == "foundation-transport");
        Assert.Contains(plan.Checks, candidate => candidate.Name == "foundation-transport-plc");
    }

    [Theory]
    [InlineData("src/Core/Shared/Host/McpServer.Worker.cs")]
    [InlineData("src/Host/Pipeline/McpServer.Worker.cs")]
    public void PipelineInputsSelectWorkerAndApprovalChecks(string path)
    {
        var plan = Select([path], closures: new() { ["foundation-api"] = new() { path } });
        Assert.False(plan.Wide);
        Assert.Contains("foundation-api", plan.Suites.Keys);
        // The native safety self-tests are labeled rows of the harness suite, selected wherever the native jobs were.
        Assert.Contains("harness", plan.Suites.Keys);
        Assert.Contains(MergeCheck.EngineHarnessProject, plan.Builds.Keys);
        Assert.True(plan.Table);
        foreach (var key in new[] { "20", "21", "21.1" })
        {
            Assert.DoesNotContain(plan.Checks, job => job.Name == "native-safety-v" + key + "-plc");
            Assert.Contains(plan.Checks, job => job.Name == "approval-v" + key + "-host");
        }
    }

    // E-SEL for ARCH-6E-1: src/Core/Logic and src/Core/Shared select exactly what src/Logic and src/Shared selected before they moved under src/Core.
    [Theory]
    [InlineData("src/Core/Logic/Siemens/PortalProcessLease.cs", false)]
    [InlineData("src/Core/Logic/V4/HostBehavior.cs", false)]
    [InlineData("src/Core/Shared/InvocationJournal.cs", true)]
    [InlineData("src/Core/Shared/Host/McpServer.Worker.cs", true)]
    public void LogicAndSharedUnderCoreSelectWhatTheirFormerFoldersSelected(string path, bool shared)
    {
        var plan = Select([path], closures: new() { ["foundation-api"] = new() { path } });
        Assert.False(plan.Wide);
        Assert.Contains("foundation-api", plan.Suites.Keys);
        // The worker inputs also select the harness suite; src/Core/Logic did not.
        Assert.Equal(shared, plan.Suites.ContainsKey("harness"));
        // Neither folder selected the adapter input checks (only the other src/Core folders do).
        Assert.DoesNotContain(plan.Checks, job => job.Name is "adapter-inputs" or "worker-isolation");
        string[] workerAndTransport = ["foundation-transport", "foundation-transport-plc", "stdio-framing",
            "approval-v20-host", "approval-v21-host", "approval-v21.1-host", "usage-v20-plc", "usage-v21-plc", "usage-v21.1-plc", "campaign-inputs-v20-plc",
                "campaign-inputs-v21-plc",
            "campaign-inputs-v21.1-plc"];
        foreach (var name in workerAndTransport)
            Assert.Equal(shared, plan.Checks.Any(job => job.Name == name));
        Assert.Equal(shared, plan.Builds.ContainsKey(MergeCheck.TransportFixtureProject));
        Assert.Equal(shared, plan.Builds.ContainsKey(MergeCheck.ApiCompileProject));
    }

    // The other src/Core folders still select the adapter input checks.
    [Fact]
    public void OtherCoreFoldersSelectTheAdapterInputChecks()
    {
        var plan = Select(["src/Core/Protocol/Locations/BundleLayout.cs"]);
        Assert.Contains(plan.Checks, job => job.Name == "adapter-inputs");
        Assert.Contains(plan.Checks, job => job.Name == "worker-isolation");
        Assert.Contains(plan.Checks, job => job.Name == "foundation-transport");
    }

    // E-SEL for ARCH-6E-2: the folders moved under src/Openness and src/Host select exactly what their former top-level folders selected
    // (measured with MergeCheck.Select on the base commit). src/Host now also contains FoundationHost and ToolPipeline, so the
    // pipeline and tool folders (unchanged controls) must still not select the adapter input or native diagnostics jobs.
    [Theory]
    [InlineData("src/Openness/Adapters/Native/Plc/PlcBlockPrimitives.cs", true, true, false)]
    [InlineData("src/Openness/Adapters/Policy/PlcLifecyclePolicy.cs", true, true, false)]
    [InlineData("src/Openness/Adapters/build/Adapter.Common.props", true, true, false)]
    [InlineData("src/Openness/Adapters/Diagnostics/NativeCallDiagnostics.cs", true, true, true)]
    [InlineData("src/Openness/Adapters/Session/AdapterRoot.WorkerSession.cs", true, true, true)]
    [InlineData("src/Openness/Adapters.Contracts/Releases/OpennessApi.cs", true, false, false)]
    [InlineData("src/Openness/PlcWorker/Program.cs", true, false, true)]
    [InlineData("src/Openness/PlcWorker/Directory.Build.props", true, false, true)]
    [InlineData("src/Host/FoundationHost/FoundationTools.cs", false, false, true)]
    [InlineData("src/Host/FoundationHost/StdioFrameTransport.cs", false, false, true)]
    [InlineData("src/Host/Pipeline/ToolHostPipeline.cs", false, false, true)]
    [InlineData("src/Host/Pipeline/McpServer.Worker.cs", false, false, true)]
    [InlineData("src/Host/Tools/Plc/PlcOfflineTools.cs", false, false, true)]
    public void OpennessAndHostFoldersSelectWhatTheirFormerFoldersSelected(string path, bool adapterInputs, bool nativeDiagnostics, bool transport)
    {
        var plan = Select([path], closures: new() { ["foundation-api"] = new() { path } });
        Assert.False(plan.Wide);
        Assert.Contains("foundation-api", plan.Suites.Keys);
        Assert.True(plan.Table);
        Assert.Contains("eight-release-table", plan.Builds.Keys);
        foreach (var name in new[] { "adapter-inputs", "worker-isolation" })
            Assert.Equal(adapterInputs, plan.Checks.Any(job => job.Name == name));
        Assert.Equal(nativeDiagnostics, plan.Checks.Any(job => job.Name == "native-diagnostics"));
        Assert.Equal(nativeDiagnostics, plan.Builds.ContainsKey(MergeCheck.DiagnosticsProject));
        foreach (var name in new[] { "foundation-transport", "foundation-transport-plc", "stdio-framing" })
            Assert.Equal(transport, plan.Checks.Any(job => job.Name == name));
        Assert.Equal(transport, plan.Builds.ContainsKey(MergeCheck.TransportFixtureProject));
    }

    // E-SEL for ARCH-6E-3a: the test folders mirror the source folders. Each row is a file whose former path selected exactly these suites,
    // builds and checks on the base commit (measured with MergeCheck.Select, only the suites whose project directory holds the file compile it).
    // The suite keys follow the D-E2 renames (studio-gui is workbench-gui). None of the rows selects the adapter, worker or transport jobs.
    private static (MergeCheck.Plan Plan, JsonObject Catalog) SelectWithRegisteredCatalog(string path)
    {
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, "tests/test-suites.json")))!.AsObject();
        var closures = new Dictionary<string, HashSet<string>>();
        foreach (var suite in catalog)
        {
            var directory = Path.GetDirectoryName(suite.Value!["project"]!.GetValue<string>())!.Replace((char)92, '/');
            closures[suite.Key] = path.StartsWith(directory + "/", StringComparison.Ordinal) ? new() { path } : new();
        }
        return (Select([path], catalog, closures), catalog);
    }

    [Theory]
    [InlineData("tests/Channels/TiaMcp.WorkerChannel.Tests/CallRunningTests.cs", "source-contracts,worker-channel", false,
        "tests/Channels/TiaMcp.WorkerChannel.Tests/TiaMcp.WorkerChannel.Tests.csproj")]
    [InlineData("tests/Core/TiaMcp.Generation.Tests/BasicPackageModelTests.cs", "generation-model,source-contracts", false,
        "tests/Core/TiaMcp.Generation.Tests/TiaMcp.Generation.Tests.csproj")]
    [InlineData("tests/Host/TiaMcp.FoundationHost.Tests/Adapters/AdapterLatchTests.cs",
        "foundation,foundation-api,operator-host,shared-lifecycle-plc,shared-pipeline,source-contracts,workbench-control-host,worker-robustness", true,
        "tests/Host/TiaMcp.FoundationHost.Tests/TiaMcp.FoundationHost.Tests.csproj")]
    [InlineData("tests/Openness/TiaMcp.Adapters.Contracts.Tests/AdapterContractTests.cs", "adapter-contracts,source-contracts", false,
        "tests/Openness/TiaMcp.Adapters.Contracts.Tests/TiaMcp.Adapters.Contracts.Tests.csproj")]
    [InlineData("tests/Tooling/TiaMcp.Updater.Tests/InstallRootLayoutTests.cs", "source-contracts,updater", false,
        "tests/Tooling/TiaMcp.Updater.Tests/TiaMcp.Updater.Tests.csproj")]
    [InlineData("tests/Workbench/TiaOpenness.Gui.Tests/AccessibilityTests.cs",
        "crash-evidence,mcp-panel,source-contracts,workbench-control,workbench-gui,workbench-vci-prefill", false,
        "tests/Workbench/TiaOpenness.Gui.Tests/TiaOpenness.Gui.Tests.csproj")]
    public void MirroredTestFoldersSelectWhatTheirFormerFoldersSelected(string path, string suites, bool table, string project)
    {
        var (plan, catalog) = SelectWithRegisteredCatalog(path);
        Assert.False(plan.Wide);
        Assert.Equal(table, plan.Table);
        Assert.Equal(suites.Split(','), plan.Suites.Keys.Order(StringComparer.Ordinal));
        Assert.True(plan.Builds.ContainsKey(project));
        Assert.True(plan.Builds.ContainsKey("tests/Repository/TiaMcp.SourceContracts.Tests/TiaMcp.SourceContracts.Tests.csproj"));
        Assert.Equal(table, plan.Builds.ContainsKey("eight-release-table"));
        foreach (var name in new[] { "adapter-inputs", "worker-isolation", "native-diagnostics", "foundation-transport", "stdio-framing" })
            Assert.DoesNotContain(plan.Checks, job => job.Name == name);
        Assert.DoesNotContain(MergeCheck.TransportFixtureProject, plan.Builds.Keys);
        Assert.DoesNotContain(MergeCheck.DiagnosticsProject, plan.Builds.Keys);
        Assert.NotEmpty(catalog);
    }

    // The former tests/Shared/TiaMcp.WorkbenchControl.Tests was a wide path (tests/Shared); it keeps selecting everything at its new place.
    // Another project of the same first-level folder (tests/Core) must stay narrow.
    [Theory]
    [InlineData("tests/Core/TiaMcp.WorkbenchControl.Tests/ActorTests.cs", true)]
    [InlineData("tests/Core/TiaMcp.Generation.Tests/BasicPackageModelTests.cs", false)]
    [InlineData("tests/Core/TiaMcp.Generation.Planning.Tests/BasicPackageFixture.cs", false)]
    public void OnlyTheWorkbenchControlTestProjectStaysWideUnderCore(string path, bool wide)
    {
        var (plan, _) = SelectWithRegisteredCatalog(path);
        Assert.Equal(wide, plan.Wide);
        Assert.Equal(wide, plan.Suites.ContainsKey("release-tool"));
    }

    // E-SEL for ARCH-TAIL-1b: a file moved out of src/Shared (now src/Core/Shared) selects at least the checks its old path selected.
    [Theory]
    [InlineData(ToolUsageGenerator.Output, "src/Core/Shared/ToolUsageData.json")]
    [InlineData("src/Core/Logic/ModelContextProtocol/ToolUsageCatalog.cs", "src/Core/Shared/ToolUsageCatalog.cs")]
    [InlineData("src/Workbench/Core/Environment/WindowsFirewallRule.cs", "src/Core/Shared/WindowsFirewallRule.cs")]
    public void SourcesMovedOutOfSharedKeepTheirWorkerTransportAndApprovalChecks(string moved, string former)
    {
        var plan = Select([moved], closures: new() { ["source-contracts"] = new() { moved } });
        var before = Select([former], closures: new() { ["source-contracts"] = new() { former } });
        Assert.Subset(plan.Checks.Select(job => job.Name).ToHashSet(StringComparer.Ordinal),
            before.Checks.Select(job => job.Name).ToHashSet(StringComparer.Ordinal));
        Assert.Contains(MergeCheck.ApiCompileProject, plan.Builds.Keys);
        Assert.Contains(plan.Checks, job => job.Name == "foundation-transport");
        foreach (var key in new[] { "20", "21", "21.1" })
        {
            Assert.Contains(plan.Checks, job => job.Name == "usage-v" + key + "-plc");
            Assert.Contains(plan.Checks, job => job.Name == "campaign-inputs-v" + key + "-plc");
            Assert.Contains(plan.Checks, job => job.Name == "approval-v" + key + "-host");
        }
    }

    [Theory]
    [InlineData("tests/Host/TiaMcp.Harness/SafetyShapeChecks.cs")]
    [InlineData("tests/Host/TiaMcp.Harness.Tests/EngineHarnessChecks.cs")]
    [InlineData("tests/Host/TiaMcp.ToolPipeline.Tests/DomainShapeProgram.cs")]
    [InlineData("tests/Openness/TiaMcp.Adapters.Native.Tests/Program.cs")]
    public void HarnessAndNativeSafetyInputsRunTheEngineHarnessSuiteOnTheEightReleaseTable(string path)
    {
        // Mapped to another suite only: the explicit harness rule, not the project closure, selects harness.
        var plan = Select([path], closures: new() { ["source-contracts"] = new() { path } });
        Assert.False(plan.Wide);
        Assert.Contains("harness", plan.Suites.Keys);
        Assert.True(plan.Table);
        Assert.Contains(MergeCheck.EngineHarnessProject, plan.Builds.Keys);
        Assert.DoesNotContain(plan.Checks, job => job.Name.StartsWith("native-safety-", StringComparison.Ordinal));
        Assert.DoesNotContain(Select([path], all: true).Checks, job => job.Name.StartsWith("native-safety-", StringComparison.Ordinal));
    }

    [Fact]
    public void EngineHarnessClosureImpliesTheEightReleaseTable()
    {
        const string path = "src/Core/Logic/x.cs";
        var plan = Select([path], closures: new() { ["harness"] = new() { path } });
        Assert.False(plan.Wide);
        Assert.Contains("harness", plan.Suites.Keys);
        Assert.Contains(path, plan.Builds["eight-release-table"]);
    }

    [Theory]
    [InlineData("src/Openness/Adapters/TiaMcp.Adapter.csproj")]
    [InlineData("src/Openness/Adapters/Native/x.cs")]
    [InlineData("src/Openness/PlcWorker/new.cs")]
    [InlineData("src/Core/Security/LocalPipeSecurity.cs")]
    public void AdapterChangesBuildEightReleasesAndSelectSourceReaders(string path)
    {
        var plan = Select([path]);
        Assert.True(plan.Table);
        Assert.False(plan.Wide);
        foreach (var name in new[] { "foundation-api", "adapter-contracts", "offline", "plc-exchange-worker-v20", "plc-exchange-worker-v21" }) Assert.Contains(name, plan.Suites.Keys);
        Assert.Contains(MergeCheck.ConfigurationProject, Select([path], closures: new() { ["configuration-page"] = new() { path } }).Builds.Keys);
        Assert.Equal(path.StartsWith("src/Openness/Adapters/", StringComparison.Ordinal), plan.Builds.ContainsKey(MergeCheck.DiagnosticsProject));
    }

    [Theory]
    [InlineData("src/Openness/PlcWorker/x.cs")]
    [InlineData("src/Openness/Adapters/Native/x.cs")]
    [InlineData("src/Openness/Adapters/Diagnostics/x.cs")]
    [InlineData("eng/msbuild/TiaReleases.props")]
    [InlineData("tests/Openness/TiaMcp.Adapters.Diagnostics.Tests/x.cs")]
    public void WorkerAndMatrixInputsRunAdapterDiagnosticsOnTheEightReleaseTable(string path)
    {
        var plan = Select([path], closures: new() { ["adapter-diagnostics"] = new() { path } });
        Assert.Equal(path == "eng/msbuild/TiaReleases.props", plan.Wide);
        Assert.Contains("adapter-diagnostics", plan.Suites.Keys);
        Assert.True(plan.Table);
        Assert.Contains(MergeCheck.AdapterDiagnosticsProject, plan.Builds.Keys);
    }

    [Fact]
    public void AdapterDiagnosticsClosureImpliesTheEightReleaseTable()
    {
        const string path = "src/Core/Logic/x.cs";
        var plan = Select([path], closures: new() { ["adapter-diagnostics"] = new() { path } });
        Assert.False(plan.Wide);
        Assert.Contains("adapter-diagnostics", plan.Suites.Keys);
        Assert.Contains(path, plan.Builds["eight-release-table"]);
    }

    [Theory]
    [InlineData("src/Workbench/App/x.cs", false)]
    [InlineData("tests/Workbench/TiaOpenness.Configuration.Tests/Tests.cs", false)]
    [InlineData("tests/Shared/new.cs", true)]
    public void ConfigurationPageRunsAsTheRegisteredSuiteNotAConsoleJob(string path, bool wide)
    {
        var plan = Select([path], closures: new() { ["configuration-page"] = new() { path } });
        Assert.Equal(wide, plan.Wide);
        Assert.Contains("configuration-page", plan.Suites.Keys);
        Assert.Contains(MergeCheck.ConfigurationProject, plan.Builds.Keys);
        Assert.DoesNotContain(plan.Checks, job => job.Name == "configuration-page");
        Assert.DoesNotContain(Select([path], all: true).Checks, job => job.Name == "configuration-page");
    }

    [Theory]
    [InlineData("eng/native-call-weaver/Weaver.cs")]
    [InlineData("eng/native-call-weaver/Program.cs")]
    public void WeaverChangesBuildEightReleasesAndTheNativeDiagnosticsFixture(string path)
    {
        var plan = Select([path]);
        Assert.True(plan.Table);
        Assert.False(plan.Wide);
        foreach (var name in new[] { "foundation-api", "adapter-contracts", "offline", "plc-exchange-worker-v20", "plc-exchange-worker-v21" })
            Assert.Contains(name, plan.Suites.Keys);
        Assert.Contains(MergeCheck.DiagnosticsProject, plan.Builds.Keys);
        Assert.Contains("eng/native-call-weaver/NativeCallWeaver.csproj", plan.Builds.Keys);
        Assert.Single(plan.Checks, job => job.Name == "native-diagnostics");
    }

    [Theory]
    [InlineData("src/Core/Security/JournalFileLock.cs")]
    [InlineData("src/Core/Security/SensitiveNames.cs")]
    public void CoreLibraryChangesSelectAdapterInputsAndWorkerIsolation(string path)
    {
        var plan = Select([path]);
        Assert.False(plan.Wide);
        foreach (var name in new[] { "adapter-inputs", "worker-isolation" }) Assert.Single(plan.Checks, job => job.Name == name);
    }

    [Fact]
    public void LogicFoundationAndSharedClosureReachTheWholeTable()
    {
        Assert.True(Select(["src/Core/Logic/a.cs"], closures: new() { ["foundation-api"] = new() { "src/Core/Logic/a.cs" } }).Table);
        Assert.True(Select(["src/Core/Protocol/Locations/BundleLayout.cs"],
            closures: new() { ["table:0"] = new() { "src/Core/Protocol/Locations/BundleLayout.cs" } }).Table);
        var plan = Select(["named-source.cs"], mentions: (name, _) => name == "named-source.cs");
        Assert.True(plan.Wide);
        Assert.Equal(Catalog().Count, plan.Suites.Count);
        Assert.Contains("offline", plan.Suites.Keys);
    }

    [Fact]
    public void ProtocolLibraryInTheFoundationClosureSelectsTransportAndApprovalChecks()
    {
        const string path = "src/Core/Protocol/ToolCallTiming.cs";
        var plan = Select([path], closures: new() { ["foundation-api"] = new() { path } });
        Assert.False(plan.Wide);
        Assert.Contains("foundation-api", plan.Suites.Keys);
        Assert.Contains(plan.Checks, job => job.Name == "foundation-transport");
        Assert.Contains(plan.Checks, job => job.Name == "foundation-transport-plc");
        foreach (var key in new[] { "20", "21", "21.1" }) Assert.Contains(plan.Checks, job => job.Name == "approval-v" + key + "-host");
    }

    [Theory]
    [InlineData("src/Core/Logic/a.cs", false)]
    [InlineData("src/Host/FoundationHost/a.cs", false)]
    [InlineData("src/Core/Protocol/V4/a.cs", true)]
    [InlineData("src/Core/Protocol/Audit/AuditLog.cs", true)]
    [InlineData("src/Workbench/a.cs", true)]
    [InlineData("src/Core/Shared/a.cs", true)]
    [InlineData("Directory.Build.props", true)]
    [InlineData("reference/x", true)]
    [InlineData("content/reference/x", true)]
    public void D1OnlyDropsGuiForExclusivelyHostOrLogicReasons(string path, bool gui)
    {
        var closures = new Dictionary<string, HashSet<string>> { ["workbench-gui"] = new() { "src/Core/Logic/a.cs", path },
            ["workbench-control"] = new() { "src/Core/Logic/a.cs", path } };
        var plan = Select(["src/Core/Logic/a.cs", path], closures: closures);
        Assert.Equal(gui, plan.Suites.ContainsKey("workbench-gui"));
        Assert.Equal(gui, plan.Suites.ContainsKey("workbench-control"));
    }

    [Fact]
    public void CompanionWithoutSupersetKeepsRegisteredFilterAndGate()
    {
        var catalog = Catalog();
        catalog["release-tool"]!["companions"] = new JsonArray("workbench-control");
        var plan = Select(["eng/release/New.cs"], catalog);
        Assert.Contains("workbench-control", plan.Suites.Keys);
        Assert.DoesNotContain("workbench-gui", plan.Suites.Keys);
        Assert.DoesNotContain("workbench-control", plan.Derived.Keys);
        Assert.Equal("FullyQualifiedName~Control", (string?)catalog["workbench-control"]!["arguments"]![1]);
    }

    [Fact]
    public void FoundationSubsetsUseTheirOwnMinimumOnSyntheticRows()
    {
        using var tree = new StaticTree();
        var catalog = Catalog();
        var names = new[] { "foundation", "worker-robustness", "workbench-control-host", "shared-pipeline", "shared-lifecycle-plc" };
        foreach (var name in names) catalog[name] = Suite("tests/foundation.csproj", "--filter", "FullyQualifiedName~" + name.Replace('-', '_'));
        var plan = Select(["src/Core/Logic/a.cs"], catalog, new() { ["foundation-api"] = new() { "src/Core/Logic/a.cs" } });
        Assert.Equal(names.Order(), plan.Derived.Keys.Order());
        var trx = Path.Combine(tree.Root, "source.trx");
        WriteTrx(trx, names.Select(name => name.Replace('-', '_')).ToArray());
        Assert.Empty(DotnetSuites.EvaluateTrx(trx, 5, 0).Errors);
        foreach (var name in names) Assert.Equal(0, DerivedSuiteGates.Evaluate(name, catalog[name]!.AsObject(), trx, Path.Combine(tree.Root, name), "foundation-api").ExitCode);
        catalog["shared-pipeline"]!["minimumPassed"] = 2;
        Assert.Equal(1, DerivedSuiteGates.Evaluate("shared-pipeline", catalog["shared-pipeline"]!.AsObject(), trx, Path.Combine(tree.Root, "failed"), "foundation-api").ExitCode);
    }

    [Fact]
    public void TraversalHasSeparateRestoreAndBuildTargets()
    {
        var document = MergeCheck.Traversal(["one.csproj", MergeCheck.ConfigurationProject, MergeCheck.DiagnosticsProject, "one.csproj"]);
        Assert.Equal(3, document.Descendants("MergeProject").Count());
        var tasks = document.Descendants("MSBuild").ToArray();
        Assert.Equal(new[] { "Restore", "Build" }, tasks.Select(task => (string?)task.Attribute("Targets")));
        Assert.Equal("false", (string?)tasks[0].Attribute("BuildInParallel"));
        Assert.Equal("true", (string?)tasks[1].Attribute("BuildInParallel"));
    }

    [Fact]
    public void ThreeLanesRespectCapacityAndContinueAfterFailure()
    {
        using var tree = new StaticTree();
        var active = new int[3]; var peak = new int[3]; var completed = 0;
        var gate = new object();
        (string, Func<PipelineResult>)[] Jobs(int lane) => Enumerable.Range(0, 6).Select(index => ($"lane{lane}-{index}", (Func<PipelineResult>)(() =>
        {
            lock (gate) { active[lane]++; peak[lane] = Math.Max(peak[lane], active[lane]); }
            Thread.Sleep(10);
            lock (gate) active[lane]--;
            Interlocked.Increment(ref completed);
            return new($"lane{lane}-{index}", index == 0 ? 1 : 0, "", "fixture");
        }))).ToArray();
        var result = PlainShards.RunLanes(tree.Root, 2, Jobs(0), Jobs(1), Jobs(2));
        Assert.Equal(18, completed);
        Assert.Equal(18, result.Count);
        Assert.InRange(peak[0], 1, 2); Assert.Equal(1, peak[1]); Assert.Equal(1, peak[2]);
    }

    [Fact]
    public void MissingShardTrxFailsPlainMergedGateAndAllShardsRun()
    {
        using var tree = new StaticTree();
        int calls = 0;
        var catalog = new JsonObject { ["fixture"] = Suite("tests/fixture.csproj") };
        catalog["fixture"]!["minimumPassed"] = 100;
        var options = Options.Parse(["-Suite=fixture", "-Shards=3", "-MaxParallelism=2", "-ResultsDirectory=" + tree.Root], new HashSet<string>());
        var result = PlainShards.Run(tree.Root, options, catalog, (_, args, _, env) =>
        {
            Interlocked.Increment(ref calls);
            Assert.Equal("test", args.First()); Assert.Contains("--no-build", args);
            int index = int.Parse(env!["TIA_MCP_TEST_SHARD_INDEX"]!);
            if (index != 1) WriteTrx(Path.Combine(tree.Root, "fixture", "shard-" + index, "fixture.trx"), ["Class" + index]);
            return new(0, "", "");
        });
        Assert.Equal(3, calls);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("missing shard TRX", result.StandardError);
    }

    [Fact]
    public void SummarySortsSecondsAndNamesEveryFailure()
    {
        var summary = MergeCheck.Summary([new("fast", 1, new(1, "", "failed suite")), new("slow", 9, new(1, "", "failed build")), new("middle", 5, new(1, "", "failed check"))], 10);
        Assert.StartsWith("slow: 9.000 s\nmiddle: 5.000 s\nfast: 1.000 s", summary);
        foreach (var name in new[] { "slow", "middle", "fast" }) Assert.Contains("FAIL " + name, summary);
    }

    [Fact]
    public void StandaloneChecksEnforceCountsAndRejectNativeExecution()
    {
        using var tree = new StaticTree();
        var success = new CommandResult(0, "Passed: 157\n", "");
        // The configuration page floor of 157 is now the registered suite's TRX minimum; no console count is parsed.
        var registered = JsonNode.Parse(File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, "tests/test-suites.json")))!["configuration-page"]!;
        Assert.True((int)registered["minimumPassed"]! >= 157 && (int)registered["maximumSkipped"]! == 0);
        var unparsed = success with { StandardOutput = "Passed: 156\n" };
        Assert.Equal(unparsed, MergeCheck.CheckResult("configuration-page", unparsed, tree.Root));
        var report = new JsonObject { ["behaviorChecks"] = 36, ["rejectionChecks"] = 5, ["nativeTiaExecuted"] = false };
        tree.Write("native-diagnostics/result.json", report.ToJsonString());
        Assert.Equal(0, MergeCheck.CheckResult("native-diagnostics", success, tree.Root).ExitCode);
        report["behaviorChecks"] = 35;
        tree.Write("native-diagnostics/result.json", report.ToJsonString());
        Assert.Equal(1, MergeCheck.CheckResult("native-diagnostics", success, tree.Root).ExitCode);
        report["behaviorChecks"] = 36; report["nativeTiaExecuted"] = true;
        tree.Write("native-diagnostics/result.json", report.ToJsonString());
        Assert.Equal(1, MergeCheck.CheckResult("native-diagnostics", success, tree.Root).ExitCode);
    }

    [Fact]
    public void NativeSafetyCountIsTheEngineHarnessSuiteFloor()
    {
        // The console COMPLETE regex is gone: each release's 25 labeled self-test rows (plus a row proving COMPLETE equals them)
        // are TRX rows of the registered harness suite, which allows no skipped row.
        var registered = JsonNode.Parse(File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, "tests/test-suites.json")))!["harness"]!;
        Assert.Equal(MergeCheck.EngineHarnessProject, (string)registered["project"]!);
        Assert.True((int)registered["minimumPassed"]! >= 2 * 25 && (int)registered["maximumSkipped"]! == 0 && (bool)registered["publicApiRoot"]!);
        using var tree = new StaticTree();
        var unparsed = new CommandResult(0, "Process finished without its completion count.", "");
        Assert.Equal(unparsed, MergeCheck.CheckResult("native-safety-v20-plc", unparsed, tree.Root));
    }

    private static string WriteSdk(StaticTree tree, string directory = "sdk")
    {
        tree.Copy(TiaReleaseMatrix.MatrixPath); tree.Copy(TiaReleaseMatrix.TraversalPath);
        foreach (var key in PlcWorkerFixtures.Keys)
            foreach (var api in TiaReleaseMatrix.Modules(tree.Root, key))
                tree.Write(Path.Combine(directory, ReleaseCommands.PlcWorkerApi(key).Directory, api.FileName), "existence-only SDK fixture");
        return Path.Combine(tree.Root, directory);
    }

    [Fact]
    public void WorktreeSdkFallsBackToTheCommonCheckoutAndExplicitPathsWin()
    {
        using var tree = new StaticTree();
        var sdk = WriteSdk(tree, "checkout/sdk");
        var python = tree.Write("python.exe", "fixture");
        var common = Path.Combine(tree.Root, "checkout/.git");
        CommandResult Git(string[] args)
        {
            Assert.Equal(new[] { "rev-parse", "--path-format=absolute", "--git-common-dir" }, args);
            return new(0, common, "");
        }
        var found = MergeCheck.RequirePrerequisites(tree.Root, Options.Parse(["-Python", python], new HashSet<string>()), Git, _ => null);
        Assert.Equal(Path.GetFullPath(sdk), found.Api);
        Assert.Equal(python, found.Python);
        var local = WriteSdk(tree);
        var localFound = MergeCheck.RequirePrerequisites(tree.Root, Options.Parse(["-Python", python], new HashSet<string>()), _ => throw new InvalidOperationException("Local SDK needs no fallback"), _ => null);
        Assert.Equal(Path.GetFullPath(local), localFound.Api);
        var explicitFound = MergeCheck.RequirePrerequisites(tree.Root, Options.Parse(["-PublicApiRoot", sdk, "-Python", python], new HashSet<string>()),
            _ => throw new InvalidOperationException("Explicit SDK needs no fallback"), name => name == "TIA_MCP_TEST_PUBLIC_API_ROOT" ? local : null);
        Assert.Equal(Path.GetFullPath(sdk), explicitFound.Api);
    }

    [Fact]
    public void MissingPrerequisitesFailBeforeEvaluationOrBuild()
    {
        using var tree = new StaticTree();
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        var badSdk = Assert.Throws<ReleaseException>(() => MergeCheck.RequirePrerequisites(tree.Root,
            Options.Parse(["-PublicApiRoot", Path.Combine(tree.Root, "missing"), "-Python", python], new HashSet<string>()), _ => throw new InvalidOperationException(), _ => null));
        Assert.Contains("PublicAPI SDK", badSdk.Message);
        var missingPython = Assert.Throws<ReleaseException>(() => MergeCheck.RequirePrerequisites(tree.Root,
            Options.Parse(["-PublicApiRoot", sdk], new HashSet<string>()), _ => throw new InvalidOperationException(), _ => null));
        Assert.Contains("-Python", missingPython.Message);
        var envFound = MergeCheck.RequirePrerequisites(tree.Root, Options.Parse([], new HashSet<string>()), _ => throw new InvalidOperationException(),
            name => name == "TIA_MCP_TEST_PUBLIC_API_ROOT" ? sdk : name == ReleaseCommands.DecoderPythonVariable ? python : null);
        Assert.Equal(python, envFound.Python);
        tree.Write("tests/test-suites.json", new JsonObject { ["fixture"] = Suite("tests/one.csproj") }.ToJsonString());
        tree.Write("tests/one.csproj", "<Project />");
        Assert.Throws<ReleaseException>(() => MergeCheck.Run(tree.Root,
            Options.Parse(["-PublicApiRoot", sdk, "-Python", "python"], new HashSet<string>()),
            (_, _, _, _) => throw new InvalidOperationException("No process should run before validation"),
            args => new(0, args[0] == "merge-base" ? "abc" : args[0] == "diff" ? "source.cs\0" : "", ""), (_, _) => 0));
        Assert.False(Directory.Exists(Path.Combine(tree.Root, "bin-build/merge-check")));
    }

    [Fact]
    public void DocsOnlyRunNeedsNeitherSdkNorPython()
    {
        using var tree = new StaticTree();
        tree.Write("tests/test-suites.json", new JsonObject { ["fixture"] = Suite("tests/one.csproj") }.ToJsonString());
        tree.Write("tests/one.csproj", "<Project />");
        var commands = new ConcurrentQueue<string>();
        var longLineCommands = new ConcurrentQueue<string[]>();
        var result = MergeCheck.Run(tree.Root, Options.Parse(["-Base", "review-base"], new HashSet<string>()), (_, arguments, _, _) =>
        {
            if (arguments.ElementAt(1) == "wrap-long-lines")
            {
                Assert.Equal(new[] { "-Check", "-Base", "review-base" }, arguments.Skip(2));
                longLineCommands.Enqueue(arguments.ToArray());
            }
            else commands.Enqueue(arguments.ElementAt(1));
            return new(0, "", "");
        }, args => new(0, args[0] == "merge-base" ? "abc" : args[0] == "diff" ? "README.md\0"
            : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
            : args.Contains("HEAD") ? "revision" : "", ""),
            (_, _) => throw new InvalidOperationException("No decoder preparation for docs"));
        Assert.Equal(0, result);
        Assert.Equal(new[] { "check-dead-tool-references", "check-repository", "generate-real-machine-status", "generate-tool-counts" }, commands.Order());
        Assert.Single(longLineCommands);
        Assert.True(File.Exists(Path.Combine(tree.Root, "bin-build/merge-check/suites/pipeline/wrap-long-lines.log")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrendFilesAreMergedAfterTheStage(bool failedCheck)
    {
        using var tree = new StaticTree();
        tree.Write("tests/test-suites.json", new JsonObject { ["fixture"] = Suite("tests/one.csproj") }.ToJsonString());
        tree.Write("tests/one.csproj", "<Project />");
        string output = Path.Combine(tree.Root, "bin-build/merge-check");
        string main = Path.Combine(tree.Root, "main");
        string history = tree.Write("main/bin-build/trend.jsonl", "{\"metric\":\"previous\",\"value\":1,\"unit\":\"ms\"}\n");
        const string head = "0123456789012345678901234567890123456789";
        int calls = 0, longLineCalls = 0;
        CommandResult Process(string executable, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            Assert.False(File.Exists(Path.Combine(output, "trend.jsonl")));
            string directory = Assert.IsType<string>(env!["TIA_MCP_TEST_TREND_DIR"]);
            Assert.Equal(Path.Combine(output, "trend"), directory);
            if (arguments.Contains("wrap-long-lines"))
            {
                Interlocked.Increment(ref longLineCalls);
                return new(0, "", "");
            }
            Directory.CreateDirectory(directory);
            int call = Interlocked.Increment(ref calls);
            File.WriteAllText(Path.Combine(directory, "trend-" + call + ".jsonl"),
                new JsonObject { ["metric"] = "sample-" + call, ["value"] = call * 1_000_000, ["unit"] = "ms" }.ToJsonString() + "\n");
            return new(failedCheck && arguments.Contains("check-repository") ? 7 : 0, "", "");
        }
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "base" : args[0] == "diff" ? "README.md\0"
            : args.Contains("--git-common-dir") ? Path.Combine(main, ".git") : args.Contains("HEAD") ? head : "", "");
        int result = MergeCheck.Run(tree.Root, Options.Parse([], new HashSet<string>()), Process, Git);
        Assert.Equal(failedCheck ? 1 : 0, result);
        Assert.Equal(4, calls);
        Assert.Equal(1, longLineCalls);
        string[] rows = File.ReadAllLines(Path.Combine(output, "trend.jsonl"));
        Assert.Equal(4, rows.Count(row => ((string?)JsonNode.Parse(row)!["metric"])!.StartsWith("sample-", StringComparison.Ordinal)));
        string[] successfulJobs = failedCheck
            ? ["selection", "check-dead-tool-references", "generate-tool-counts", "generate-real-machine-status", "wrap-long-lines"]
            : ["selection", "check-dead-tool-references", "generate-tool-counts", "generate-real-machine-status",
                "check-repository", "suite-stage", "wrap-long-lines"];
        Assert.Equal(successfulJobs.Order(), rows.Select(row => (string)JsonNode.Parse(row)!["metric"]!)
            .Where(metric => metric.StartsWith("timing:", StringComparison.Ordinal)).Select(metric => metric[7..]).Order());
        Assert.All(rows, row => Assert.False(JsonNode.Parse(row)!.AsObject().ContainsKey("head")));
        string[] accumulated = File.ReadAllLines(history);
        Assert.Equal(rows.Length + 1, accumulated.Length);
        Assert.Equal("previous", (string?)JsonNode.Parse(accumulated[0])!["metric"]);
        foreach (string row in accumulated.Skip(1))
        {
            var value = JsonNode.Parse(row)!;
            Assert.Equal(head, (string?)value["head"]);
            Assert.True(DateTimeOffset.TryParse((string?)value["utc"], out var utc));
            Assert.Equal(TimeSpan.Zero, utc.Offset);
        }
        Assert.Equal(rows.Select(row => (string?)JsonNode.Parse(row)!["metric"]),
            accumulated.Skip(1).Select(row => (string?)JsonNode.Parse(row)!["metric"]));
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(null, true, false)]
    [InlineData("build", false, false)]
    [InlineData("suite", false, false)]
    [InlineData("suite", true, false)]
    [InlineData("check", false, false)]
    [InlineData("decoder", false, false)]
    [InlineData(null, false, true)]
    [InlineData("suite", false, true)]
    public void EndToEndAccountsForEachFailureAndCanSucceed(string? failure, bool variant, bool foundation)
    {
        using var tree = new StaticTree();
        foreach (var folder in new[] { "content/scripts", "src", "eng" }) Directory.CreateDirectory(Path.Combine(tree.Root, folder));
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        tree.Write("source.cs", "public class Source {}\n");
        var catalog = new JsonObject
        {
            [foundation ? "foundation-api" : "fixture"] = Suite("tests/one.csproj", variant ? ["-p:FixtureRoot=" + tree.Root + new string('x', 240)] : []),
            ["source-contracts"] = Suite("tests/two.csproj")
        };
        tree.Write("tests/test-suites.json", catalog.ToJsonString());
        tree.Write("tests/one.csproj", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        tree.Write("tests/two.csproj", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        var calls = new ConcurrentQueue<string[]>();
        var environments = new ConcurrentQueue<(string Kind, string? Reports)>();
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray(); calls.Enqueue(args);
            // The release traversal builds the table with -t:BuildAdapters and -t:BuildWorkers (formerly -t:Build on table-*.proj).
            bool buildTarget = args.Any(arg => arg is "-t:Build" or "-t:BuildAdapters" or "-t:BuildWorkers");
            var kind = args[0] == "test" ? "test" : args[0] == "build" || buildTarget || args.Contains("-t:Restore") ? "build" : "check";
            environments.Enqueue((kind, env is not null && env.TryGetValue("TIA_MCP_ANALYZER_REPORT_DIRECTORY", out var reports) ? reports : null));
            if (args[0] == "test" || args.Contains("check-tools-list"))
                Assert.Equal(python, env![ReleaseCommands.DecoderPythonVariable]);
            if (args.Any(arg => arg.StartsWith("-getItem:", StringComparison.Ordinal)))
                return new(0, new JsonObject
                {
                    ["Items"] = new JsonObject { ["Compile"] = args[1].EndsWith("one.csproj", StringComparison.Ordinal) || args[1].EndsWith("two.csproj", StringComparison.Ordinal)
                        ? new JsonArray(new JsonObject { ["FullPath"] = Path.Combine(root, "source.cs") }) : new JsonArray() },
                    ["Properties"] = new JsonObject { ["MSBuildAllProjects"] = "" }
                }.ToJsonString(), "");
            if (args[0] == "test")
            {
                var directory = args[Array.IndexOf(args, "--results-directory") + 1];
                var name = args.Single(arg => arg.StartsWith("trx;LogFileName=", StringComparison.Ordinal))[16..];
                WriteTrx(Path.Combine(directory, name), ["Fixture"]);
                return new(failure == "suite" && args[1].EndsWith("one.csproj", StringComparison.Ordinal) ? 1 : 0, "", "");
            }
            return new(failure == "build" && buildTarget || failure == "check" && args.Contains("check-tools-list") ? 1 : 0, "", "");
        }
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "abc"
            : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
            : args[0] == "rev-parse" ? "revision"
            : args[0] == "diff" && args[^1] == "HEAD" ? "source.cs\0" : "", "");
        int decoderCalls = 0;
        var result = MergeCheck.Run(tree.Root, Options.Parse(["-PublicApiRoot", sdk, "-Python", python], new HashSet<string>()), Process, Git,
            (options, root) =>
            {
                decoderCalls++;
                Assert.True(options.Has("Reuse")); Assert.Equal(python, options.Get("Python")); Assert.Equal(tree.Root, root);
                return failure == "decoder" ? 1 : 0;
            });
        Assert.Equal(failure == null ? 0 : 1, result);
        Assert.Equal(1, decoderCalls);
        var snapshot = calls.ToArray();
        Assert.True(Array.FindIndex(snapshot, args => args.Contains("-t:Restore")) < Array.FindIndex(snapshot, args => args.Contains("-t:Build")));
        if (failure != "build") Assert.Equal(2, snapshot.Count(args => args[0] == "test"));
        // A failed build stops the gate before the suite stage and its pool checks.
        else Assert.DoesNotContain(snapshot, args => args[0] == "test" || args.Contains("check-tools-list") || args.Contains("check-tia-features"));
        if (foundation) Assert.DoesNotContain(snapshot, args => args[0] == "build" && args[1].EndsWith("one.csproj", StringComparison.Ordinal));
        if (failure != "build")
        {
            Assert.Contains(snapshot, args => args.Contains("check-tools-list"));
            Assert.Contains(snapshot, args => args.Contains("check-tia-features"));
        }
        Assert.All(environments.Where(row => row.Kind == "build"), row => Assert.Equal(Path.GetFullPath(Path.Combine(tree.Root, "bin-build/merge-check/analyzers")), Path.GetFullPath(row.Reports!)));
        Assert.All(environments.Where(row => row.Kind != "build"), row => Assert.Null(row.Reports));
    }

    [Fact]
    public void WorkerChecksBuildFixturesAfterTheTableAndRunTransportAfterSuites()
    {
        using var tree = new StaticTree();
        foreach (var folder in new[] { "content/scripts", "src", "eng" }) Directory.CreateDirectory(Path.Combine(tree.Root, folder));
        var sdk = WriteSdk(tree);
        var python = tree.Write("python.exe", "fixture");
        const string source = "src/Channels/WorkerChannel/Channel.cs";
        const string uncompiled = "eng/scripts/checks/Uncompiled.cs";
        var compiledPath = tree.Write(source, "class Channel { }");
        var project = tree.Write("tests/one.csproj", "<Project />");
        tree.Write("tests/test-suites.json", new JsonObject { ["fixture"] = Suite("tests/one.csproj") }.ToJsonString());
        var calls = new ConcurrentQueue<string[]>();
        CommandResult Process(string exe, IEnumerable<string> arguments, string root, IDictionary<string, string?>? env)
        {
            var args = arguments.ToArray();
            WriteApprovalEvidence(args);
            calls.Enqueue(args);
            if (args[0] == "msbuild" && Path.GetFileName(args[1]) == "build.proj" && args.Contains("-t:Build"))
            {
                var directory = env!["TIA_MCP_ANALYZER_REPORT_DIRECTORY"]!;
                File.WriteAllText(Path.Combine(directory, "channel.sarif"), """{"version":"2.1.0","runs":[{"results":[]}]}""");
                File.WriteAllText(Path.Combine(directory, "channel.inputs"),
                    $"context|{project}|net10.0|NET|merge\n{compiledPath}|{FileHash.Sha256(compiledPath)}\n");
            }
            if (args.Any(arg => arg.StartsWith("-getItem:", StringComparison.Ordinal)))
                return new(0, new JsonObject
                {
                    ["Items"] = new JsonObject { ["Compile"] = args[1].EndsWith("one.csproj", StringComparison.Ordinal)
                        ? new JsonArray(new JsonObject { ["FullPath"] = Path.Combine(root, source) }) : new JsonArray() },
                    ["Properties"] = new JsonObject { ["MSBuildAllProjects"] = "" }
                }.ToJsonString(), "");
            if (args.SequenceEqual(new[] { "--self-test" }))
            {
                Assert.True(Path.IsPathFullyQualified(exe));
                Assert.StartsWith(Path.GetFullPath(tree.Root) + Path.DirectorySeparatorChar, exe);
                Assert.NotEqual(Path.GetFullPath(tree.Root), Path.GetFullPath(Environment.CurrentDirectory));
            }
            if (args[0] == "test")
            {
                var directory = args[Array.IndexOf(args, "--results-directory") + 1];
                WriteTrx(Path.Combine(directory, "fixture.trx"), ["Fixture"]);
            }
            if (args[0].EndsWith("Test-FoundationTransport.py", StringComparison.Ordinal))
            {
                Assert.Contains("--host-exe", args);
                Assert.Equal("artifacts/bin/TiaMcp.FoundationHost/release/TiaMcp.FoundationHost.exe", args[Array.IndexOf(args, "--host-exe") + 1]);
                Assert.StartsWith(Path.GetFullPath(Path.Combine(tree.Root, "bin-build/merge-check/checks/foundation-transport")), env!["TIA_MCP_DATA_DIRECTORY"]);
                Assert.True(File.Exists(Path.Combine(env["TIA_MCP_DATA_DIRECTORY"]!, "config/approval.settings")));
                Assert.Equal(env["TEMP"], env["TMP"]);
                Assert.Null(env["TIA_MCP_BUNDLE_ROOT"]);
            }
            return new(0, args.SequenceEqual(new[] { "--self-test" })
                ? "COMPLETE: 1 native harness safety checks passed; live TIA tests NOT RUN" : "", "");
        }
        CommandResult Git(string[] args) => new(0, args[0] == "merge-base" ? "abc"
            : args[0] == "diff" && args[^1] == "HEAD" ? source + "\0" + uncompiled + "\0"
            : args.Contains("--git-common-dir") ? Path.Combine(tree.Root, ".git")
            : args.Contains("HEAD") ? "revision" : "", "");
        var result = MergeCheck.Run(tree.Root, Options.Parse(["-PublicApiRoot", sdk, "-Python", python], Program.BooleanOptions), Process, Git, (_, _) => 0);
        Assert.True(result == 0, string.Join("\n", Directory.EnumerateFiles(Path.Combine(tree.Root, "bin-build/merge-check"), "*.log")
            .Select(File.ReadAllText).Where(text => text.Contains("Exit code: 1", StringComparison.Ordinal))));
        var snapshot = calls.ToArray();
        var analyzer = Assert.Single(snapshot, args => args.Contains("check-analyzer-warnings"));
        Assert.Equal(new[] { source }, Options.Parse(analyzer.Skip(2).ToArray(), Program.BooleanOptions).All("CheckPath"));
        int table = Array.FindIndex(snapshot, args => args.Any(arg => arg.EndsWith("TiaReleases.proj", StringComparison.Ordinal))
            && args.Contains("-t:BuildWorkers"));
        Assert.True(table >= 0);
        var fixtures = snapshot.Select((args, index) => (args, index)).Where(row => row.args.Contains("-p:BuildProjectReferences=false")).ToArray();
        Assert.Equal(3, fixtures.Length);
        Assert.All(fixtures, row => Assert.True(row.index > table));
        Assert
            .Equal(new[] { "20", "21", "21.1" }, fixtures
                .Select(row => row.args.Single(arg => arg.StartsWith("-p:TiaReleaseKey=", StringComparison.Ordinal))[17..]));
        int suite = Array.FindLastIndex(snapshot, args => args[0] == "test");
        var transports = snapshot.Select((args, index) => (args, index))
            .Where(row => row.args[0].EndsWith("Test-FoundationTransport.py", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, transports.Length);
        Assert.All(transports, row => Assert.True(row.index > suite));
    }

    private static void WriteTrx(string path, string[] classes)
    {
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        var ids = classes.Select(_ => Guid.NewGuid().ToString()).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        new XDocument(new XElement(ns + "TestRun",
            new XElement(ns + "TestDefinitions", classes.Select((cls, i) => new XElement(ns + "UnitTest", new XAttribute("id", ids[i]),
                new XElement(ns + "TestMethod", new XAttribute("className", cls), new XAttribute("name", "Test"))))),
            new XElement(ns + "Results", classes.Select((cls, i) => new XElement(ns + "UnitTestResult", new XAttribute("testId", ids[i]),
                new XAttribute("executionId", Guid.NewGuid()), new XAttribute("testName", cls + ".Test"), new XAttribute("outcome", "Passed")))),
            new XElement(ns + "ResultSummary", new XAttribute("outcome", "Completed"), new XElement(ns + "Counters",
                new XAttribute("total", classes.Length), new XAttribute("executed", classes.Length), new XAttribute("passed", classes.Length),
                new XAttribute("failed", 0), new XAttribute("notExecuted", 0))))).Save(path);
    }
}
