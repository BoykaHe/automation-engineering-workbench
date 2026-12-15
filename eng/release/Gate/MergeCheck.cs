using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool;

internal static partial class MergeCheck
{
    private static readonly object TransportFallbackGate = new();
    internal const string ConfigurationProject = "tests/Workbench/TiaOpenness.Configuration.Tests/TiaOpenness.Configuration.Tests.csproj";
    internal const string DiagnosticsProject = "tests/Openness/TiaMcp.NativeCallDiagnostics.Tests/TiaMcp.NativeCallDiagnostics.Tests.csproj";
    internal sealed record Evaluation(string[] Inputs, string[] Projects);
    internal sealed record Job(string Name, string Executable, string[] Arguments, bool Serial = false, bool PostSuite = false, bool Isolated = false);
    internal sealed class Plan
    {
        internal bool DocsOnly { get; set; }
        internal bool Wide { get; set; }
        internal Dictionary<string, HashSet<string>> Suites { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, HashSet<string>> Builds { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, string> Derived { get; } = new(StringComparer.Ordinal);
        internal List<Job> Checks { get; } = [];
        internal bool Table => Builds.ContainsKey("eight-release-table");
    }

    internal const string SourceHostProject = "src/Host/FoundationHost/TiaMcp.FoundationHost.csproj";
    internal const string TransportFixtureProject = "tests/TestFixtures/TiaMcp.WorkerChannel.TransportFixture/TiaMcp.WorkerChannel.TransportFixture.csproj";
    internal const string ApiCompileProject = "tests/Openness/TiaMcp.Adapters.ApiCompileChecks/TiaMcp.Adapters.ApiCompileChecks.csproj";
    internal const string AdapterDiagnosticsProject = "tests/Openness/TiaMcp.Adapters.Diagnostics.Tests/TiaMcp.Adapters.Diagnostics.Tests.csproj";
    internal const string EngineHarnessProject = "tests/Host/TiaMcp.Harness.Tests/TiaMcp.Harness.Tests.csproj";
    internal const string CampaignProgram = "eng/scripts/checks/Test-CampaignInputs.cs";

    internal sealed record BuildProject(string Path, string? Properties = null);

    internal static XDocument Traversal(IEnumerable<string> projects) => Traversal(projects.Distinct(StringComparer.OrdinalIgnoreCase).Select(path => new BuildProject(path)));

    internal static XDocument Traversal(IEnumerable<BuildProject> projects) => new(new XElement("Project",
        new XElement("ItemGroup", projects.Distinct().Select(project => new XElement("MergeProject", new XAttribute("Include", project.Path),
            project.Properties == null ? null : new XElement("AdditionalProperties", project.Properties)))),
        new[] { "Restore", "Build" }.Select(target => new XElement("Target", new XAttribute("Name", target),
            new XElement("MSBuild", new XAttribute("Projects", "@(MergeProject)"), new XAttribute("Targets", target),
                new XAttribute("BuildInParallel", target == "Build" ? "true" : "false"), new XAttribute("StopOnFirstFailure", "false"))))));

    // The engine variants of the plan and their output folders.
    internal static Dictionary<string, string> VariantOutputs(Plan plan, string suiteOutput) =>
        plan.Builds.Keys.Where(key => key.StartsWith("variant:", StringComparison.Ordinal))
            .Select(key => key[8..]).Where(name => name.StartsWith("plc-exchange-worker-", StringComparison.Ordinal))
            .ToDictionary(name => name, name => Path.Combine(suiteOutput, "compiled", name), StringComparer.Ordinal);

    // MSBuild joins two builds of a project only when their global properties are equal; otherwise both compile into one obj folder at once.
    // These projects take the properties that their test references and prepare's publish pass (BuildGraphTests).
    private static readonly Dictionary<string, string> TraversalProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Tooling/PluginLauncher/TiaMcp.PluginLauncher.csproj"] = "UseAppHost=true"
    };

    // Every project the gate's build traversal names.
    internal static BuildProject[] TraversalProjects(string root, Plan plan, JsonObject catalog, IReadOnlyDictionary<string, string> variants)
    {
        var projects = plan.Builds.Keys.Where(key => key.EndsWith(".csproj", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (plan.Table) projects.UnionWith(PrepareBuild.SharedProjects);
        return [.. projects.Select(project => new BuildProject(Path.Combine(root, project), TraversalProperties.GetValueOrDefault(project))),
            .. variants.Select(pair => VariantProject(root, catalog[pair.Key]!.AsObject(), pair.Value))];
    }

    // An engine variant compiles beside the default build: its own output folder and its own artifacts root, so neither its
    // intermediate files nor its restore assets meet the default build's artifacts/ (an explicit OutputPath still wins there).
    internal static BuildProject VariantProject(string root, JsonObject suite, string output)
    {
        var arguments = suite["arguments"]!.AsArray().Select(arg => arg!.GetValue<string>()).ToArray();
        // Every engine variant names its release exactly once; a variant without it stops the traversal.
        _ = arguments.Single(arg => arg.StartsWith("-p:EngineRelease=", StringComparison.Ordinal));
        var properties = DotnetSuites.BuildArguments(arguments).Select(arg => arg[3..]);
        return new(Path.Combine(root, suite["project"]!.GetValue<string>()), string.Join(';', properties
            .Append("OutputPath=" + output + Path.DirectorySeparatorChar).Append("ArtifactsPath=" + VariantArtifacts(output))));
    }

    internal static string VariantArtifacts(string output) => Path.TrimEndingDirectorySeparator(output) + "." + ProjectOutputs.ArtifactsFolder;

    internal static string TimingHistory(string root, Func<string[], CommandResult> git)
    {
        var common = git(["rev-parse", "--path-format=absolute", "--git-common-dir"]);
        ProcessRunner.RequireSuccess(common, "Resolve timing history checkout");
        var directory = Path.GetFullPath(Path.Combine(root, common.StandardOutput.Trim()));
        return Path.Combine(Directory.GetParent(directory)!.FullName, "bin-build/check-timings");
    }

    internal sealed record Timing(string Name, double Seconds, CommandResult Result, double Start = 0, double End = 0);

    internal sealed record Prerequisites(string Api, string Python, string? NuGet);

    internal static string ResolvePublicApi(string root, string? api, Func<string[], CommandResult> git)
    {
        if (api == null)
        {
            api = Path.Combine(root, "sdk");
            if (!Directory.Exists(api))
            {
                var common = git(["rev-parse", "--path-format=absolute", "--git-common-dir"]);
                if (common.ExitCode != 0 || string.IsNullOrWhiteSpace(common.StandardOutput))
                    throw new ReleaseException("PublicAPI SDK is missing; pass -PublicApiRoot <SDK-root>. " + common.StandardError);
                api = Path.Combine(Directory.GetParent(Path.GetFullPath(Path.Combine(root, common.StandardOutput.Trim())))!.FullName, "sdk");
            }
        }
        return Path.GetFullPath(Path.Combine(root, api));
    }

    internal static Prerequisites RequirePrerequisites(string root, Options options, Func<string[], CommandResult> git,
        Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var api = options.Get("PublicApiRoot") ?? environment("TIA_MCP_TEST_PUBLIC_API_ROOT");
        api = ResolvePublicApi(root, api, git);
        try { Prepare.RequirePublicApi(root, api); }
        catch (ReleaseException ex) { throw new ReleaseException("PublicAPI SDK is missing or incomplete; pass -PublicApiRoot <SDK-root>. " + ex.Message); }
        var python = ReleaseCommands.DecoderPythonOptions(options, environment).Get("Python")!;
        if (!Path.IsPathFullyQualified(python) || !File.Exists(python))
            throw new ReleaseException("Decoder Python is missing; pass -Python <absolute-python.exe> or set TIA_MCP_DECODER_PYTHON");
        var nuget = options.Get("NuGetConfig") ?? environment("TIA_MCP_OFFLINE_NUGET_CONFIG") ?? environment("RestoreConfigFile");
        if (nuget != null)
        {
            nuget = Path.GetFullPath(Path.Combine(root, nuget));
            if (!File.Exists(nuget)) throw new ReleaseException("NuGet config is missing: " + nuget);
            if (ReleaseValidation.OfflineNuGetError(nuget) is { } error) throw new ReleaseException(error);
        }
        return new(api, python, nuget);
    }

    internal static int Run(string root, Options options, SuiteProcess? process = null, Func<string[], CommandResult>? git = null,
        Func<Options, string, int>? prepareDecoder = null)
    {
        int parallelism = FastSuites.Positive(options, "MaxParallelism", Math.Max(1, Environment.ProcessorCount - 4));
        return GateWatchdog.Run("merge-check", GateWatchdog.TimeoutMinutes(options, parallelism, 90),
            () => RunChecks(root, options, process, git, prepareDecoder, parallelism));
    }

    private static int RunChecks(string root, Options options, SuiteProcess? process, Func<string[], CommandResult>? git,
        Func<Options, string, int>? prepareDecoder, int parallelism)
    {
        var total = Stopwatch.StartNew();
        var dotnet = ReleaseCommands.Dotnet;
        process ??= DotnetSuites.RunProcess;
        git ??= args => process("git", args, root, null);
        var started = options.Has("All") && !options.Has("DryRun") ? MergeCheckRuns.CleanRevision(git) : null;
        var changes = ChangeSet(options.Get("Base", "master"), git);
        Console.WriteLine($"Selecting from {changes.Length} changed paths.");
        var registryCounts = options.Has("All") ? null : RegistryCountChange(root, options.Get("Base", "master"), changes, git);
        if (registryCounts != null)
            Console.WriteLine(SuiteRegistry + ": count-only change (" + (registryCounts.Length == 0 ? "no suite" : string.Join(", ", registryCounts)) + ").");
        bool docsOnly = !options.Has("All") && changes.All(Documentation);
        var prerequisites = docsOnly ? new Prerequisites("", "", null) : RequirePrerequisites(root, options, git);
        var (api, python, nuget) = prerequisites;
        if (!docsOnly) options = Options.Parse([.. options.Arguments(), "-Python=" + python], new HashSet<string>());
        // -Quick stops after the build: it keeps its own output so the last gate run's logs and evidence stay in place.
        bool quick = options.Has("Quick");
        var output = Path.Combine(root, quick ? QuickOutput : "bin-build/merge-check");
        var transportFallback = docsOnly ? null : TransportFallbackPath(root, git);
        var catalog = DotnetSuites.LoadCatalog(Path.Combine(root, "tests/test-suites.json"), root);
        DerivedSuiteGates.IncludeApprovedSubsets(catalog);
        var context = new PrepareContext(root, "", api, nuget, python, python, output, DateOnly.FromDateTime(DateTime.Today), parallelism);
        var table = docsOnly ? [] : PrepareBuild.VersionProjects(context).Select(row => row with { Path = Normalize(Path.GetRelativePath(root, row.Path)) }).ToArray();
        var closures = SelectionClosures(changes, options.Has("All"), catalog, table, api,
            (project, properties) => Evaluate(root, project, properties, process, dotnet), registryCounts);
        var textReferences = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var testDirectories = catalog.Select(pair => Normalize(Path.GetDirectoryName(pair.Value!["project"]!.GetValue<string>())!)).Distinct().ToArray();
        bool Mentions(string name, string directory)
        {
            if (!textReferences.TryGetValue(name, out var paths))
            {
                var result = git(["grep", "-l", "-z", "-F", "-e", name, "--", .. testDirectories, "tests/Shared"]);
                if (result.ExitCode is not (0 or 1)) ProcessRunner.RequireSuccess(result, "Read text references");
                textReferences[name] = paths = result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(Normalize).ToArray();
            }
            return paths.Any(path => Under(path, directory) || Under(path, "tests/Shared"));
        }
        var plan = Select(changes, options.Has("All"), catalog, closures, Mentions,
            docsOnly ? [] : FileBasedPrograms.Discover(root), dotnet, python, api, output, parallelism, transportFallback, registryCounts);
        if (!plan.DocsOnly) CheckLoosening.AddJobs(plan, options.Get("Base", "master"), dotnet, output);
        plan.Checks.Add(new("wrap-long-lines", dotnet,
            [typeof(Program).Assembly.Location, "wrap-long-lines", "-Check", "-Base", options.Get("Base", "master")]));
        Console.Write(Describe(plan, table));
        if (quick) Console.WriteLine("Quick check: build-free checks, the build and " + string.Join(", ", QuickChecks)
            + " only; no suite runs and the run is not recorded as a gate run.");
        if (File.Exists(transportFallback) && plan.Checks.Any(job => job.Name.StartsWith("foundation-transport", StringComparison.Ordinal)))
            Console.WriteLine("Transport release concurrency is capped at 4 by " + transportFallback
                + ". After maintainer review, delete this marker to restore the cap of 8.");
        if (options.Has("DryRun")) return 0;
        PrepareBuild.RequireOwnedTree(root, output);
        if (Directory.Exists(output)) Directory.Delete(output, true);
        Directory.CreateDirectory(Path.Combine(output, "analyzers"));
        var timings = new ConcurrentBag<Timing>();
        var selectionEnd = total.Elapsed.TotalSeconds;
        timings.Add(new("selection", selectionEnd, new(0, "", ""), 0, selectionEnd));
        CommandResult Timed(string name, Func<CommandResult> run)
        {
            using var job = GateWatchdog.BeginJob(name);
            var start = total.Elapsed.TotalSeconds;
            var watch = Stopwatch.StartNew();
            CommandResult result;
            try { result = run(); } catch (Exception ex) { result = new(1, "", ex.ToString()); }
            timings.Add(new(name, watch.Elapsed.TotalSeconds, result, start, total.Elapsed.TotalSeconds));
            File.WriteAllText(Path.Combine(output, name.Replace('/', '_').Replace(':', '_') + ".log"), result.StandardOutput + result.StandardError
                + $"\nExit code: {result.ExitCode}; elapsed: {watch.Elapsed.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)} s\n");
            return result;
        }
        var environment = new Dictionary<string, string?> { ["TIA_MCP_ANALYZER_REPORT_DIRECTORY"] = Path.Combine(output, "analyzers"),
            ["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0", ["MSBUILDDISABLENODEREUSE"] = "1", ["RestoreConfigFile"] = nuget };
        ReleaseCommands.ConfigureDecoderTestEnvironment(environment, root, options);
        void ConfigureTests(IDictionary<string, string?> env)
        {
            ReleaseCommands.ConfigureDecoderTestEnvironment(env, root, options);
            env["TIA_MCP_TEST_TREND_DIR"] = Path.Combine(output, "trend");
            // Synthetic projects created by checks must not become build-gate inputs.
            env["TIA_MCP_ANALYZER_REPORT_DIRECTORY"] = null;
        }
        string[] properties = ["-p:Configuration=Release", "-p:NuGetAudit=false", "-p:UseSharedCompilation=false", "-p:TiaPublicApiRoot=" + api,
            .. nuget == null ? Array.Empty<string>() : ["-p:RestoreConfigFile=" + nuget]];
        CommandResult Exec(string name, string exe, IEnumerable<string> args, IDictionary<string, string?>? env = null) =>
            Timed(name, () => process(exe, args, root, env ?? environment));
        var suiteOutput = Path.Combine(output, "suites");
        var variants = VariantOutputs(plan, suiteOutput);
        // Checks that need no build output run beside restore and build; a failure there or in the build stops the gate early.
        // At most four of them run at once: they share the host with msbuild.
        var early = plan.Checks.Where(BuildFree).ToArray();
        Task earlyRun = early.Length == 0 ? Task.CompletedTask : Task.Run(() => ParallelPipeline.Run(early.Select(job => (job.Name,
            (Func<PipelineResult>)(() =>
            {
                var result = Check(job); return new PipelineResult(job.Name, result.ExitCode, result.StandardOutput, result.StandardError);
            }))).ToArray(), Path.Combine(suiteOutput, "pipeline"), Math.Min(parallelism, 4), continueOnFailure: true));
        void BuildStage()
        {
            var projects = TraversalProjects(root, plan, catalog, variants);
            if (projects.Length != 0)
            {
                var traversal = Path.Combine(output, "build.proj");
                Traversal(projects).Save(traversal);
                Exec("restore", dotnet, ["msbuild", traversal, "-t:Restore", "-m:1", "-nodeReuse:false", .. properties]);
                Exec("build", dotnet, ["msbuild", traversal, "-t:Build", "-m:" + parallelism, "-nodeReuse:false", .. properties]);
            }
            if (plan.Table)
            {
                // The release traversal holds the same rows as `table`; selection evaluated them above.
                var traversal = Path.Combine(root, TiaReleaseMatrix.TraversalPath);
                Exec("restore-table", dotnet, ["msbuild", traversal, "-t:Restore", "-m:1", "-nodeReuse:false", .. properties]);
                foreach (var kind in new[] { "Adapter", "Worker" })
                    Exec("build-" + kind, dotnet, ["msbuild", traversal, "-t:Build" + kind + "s", "-p:StopOnFirstFailure=false",
                        "-m:" + parallelism, "-nodeReuse:false", .. properties]);
            }
            if (plan.Builds.ContainsKey("plc-fixtures"))
                foreach (var unit in PlcWorkerFixtures.Builds(CatalogJson.EngineKeys))
                {
                    string[] fixtureProperties = [.. unit.Properties(Path.Combine(output, "plc-fixtures")),
                        "-p:TiaReleaseKey=" + unit.Release,
                        "-p:SiemensEngineeringDirectory=" + Path.Combine(api, ReleaseCommands.PlcWorkerApi(unit.Release).Directory)];
                    Exec("fixture-restore-" + unit.Release, dotnet, ["restore", "src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj", "-m:1", "-nodeReuse:false",
                        .. properties, .. fixtureProperties]);
                    Exec("fixture-build-" + unit.Release, dotnet, ["build", "src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj", "--no-restore",
                        "-p:BuildProjectReferences=false", "-m:1", "-nodeReuse:false", .. properties, .. fixtureProperties]);
                }
            if (plan.Builds.ContainsKey("campaign-file-program"))
                Timed("plc-file-programs", () =>
                {
                    ReleaseCommands.PreparePlcReleaseFilePrograms(root, dotnet, nuget, Path.Combine(output, "file-app-builds"),
                        Path.Combine(output, "file-apps"), process);
                    return new(0, "Campaign validator built.", "");
                });
            var files = plan.Builds.Keys.Where(key => key.StartsWith("file:", StringComparison.Ordinal)).Select(key => key[5..]);
            var groups = FileBasedPrograms.BuildGroups(root, files, plan.Wide);
            if (groups.Length != 0) ParallelPipeline.Run(groups.Select((group, index) => ("file-group-" + index, (Func<PipelineResult>)(() =>
            {
                var rows = group.Select(file => Exec("file-" + file.Replace('/', '_'), dotnet, ["build", Path.Combine(root, file), "-c", "Release", "-p:TiaMcpCollectFileBasedPrograms=true",
                    .. plan.Wide ? new[] { "-p:BuildProjectReferences=false" } : [], .. properties])).ToArray();
                return new("file-group-" + index, rows.Any(row => row.ExitCode != 0) ? 1 : 0, "", "");
            }))).ToArray(), Path.Combine(output, "file-builds"), parallelism, continueOnFailure: true);
            Timed("decoder-python", () => new((prepareDecoder ?? ReleaseCommands.PrepareDecoderPython)(Options.Parse(["-Python=" + python, "-Reuse=true"], new HashSet<string>()), root), "", ""));
            // The notices must name what was just built; a failed build has nothing to compare.
            if (plan.Checks.SingleOrDefault(job => job.Name == NoticesCheck) is { } notices
                && !timings.Any(row => BuildStep(row.Name) && row.Result.ExitCode != 0)) Check(notices);
        }
        // A build-stage exception still waits for the early checks, then stops the gate with both reported and recorded.
        try { if (!plan.DocsOnly) BuildStage(); }
        catch (Exception error)
        {
            var now = total.Elapsed.TotalSeconds;
            timings.Add(new("build-stage", 0, new(1, "", error.ToString()), now, now));
            File.WriteAllText(Path.Combine(output, "build-stage.log"), error + "\nExit code: 1\n");
        }
        finally { earlyRun.GetAwaiter().GetResult(); }
        var stopped = timings.Where(row => row.Result.ExitCode != 0 && (early.Any(job => job.Name == row.Name)
                || BuildStep(row.Name) || row.Name == NoticesCheck))
            .OrderBy(row => row.Name, StringComparer.Ordinal).ToArray();
        if (stopped.Length != 0)
        {
            Console.Write(EarlyStop(stopped, output));
            File.WriteAllText(Path.Combine(output, "timeline.tsv"), Timeline(timings));
            if (quick) return QuickSummary(timings, total.Elapsed.TotalSeconds);
            Timed("test-trends", () => MergeTrends(root, output, git, timings));
            Console.Write(Summary(timings, total.Elapsed.TotalSeconds));
            MergeCheckRuns.Append(root, options, plan, timings, total.Elapsed.TotalSeconds, output, git, started);
            return 1;
        }
        CommandResult Check(Job job) => Timed(job.Name, () =>
        {
            var checkEnvironment = CheckEnvironment(job, output, api, environment);
            ConfigureTests(checkEnvironment);
            var executable = Path.GetDirectoryName(job.Executable) is { Length: > 0 }
                ? Path.GetFullPath(job.Executable, root) : job.Executable;
            var arguments = job.Arguments;
            if (job.Name == "check-analyzer-warnings")
            {
                var paths = AnalyzerWarnings.CompiledChanges(root, Path.Combine(output, "analyzers"), changes);
                arguments = [.. arguments, .. AnalyzerWarnings.CheckPathArguments(output, paths)];
            }
            var result = process(executable, arguments, root, checkEnvironment);
            return CheckResult(job.Name, result, output, transportFallback);
        });
        if (quick)
        {
            // No suite, pre-suite or post-suite job, no test trend and no scorecard row: -Quick replaces nothing in the gate.
            var after = plan.Checks.Where(job => QuickChecks.Contains(job.Name)).Select(job => (job.Name, (Func<PipelineResult>)(() =>
            {
                var result = Check(job); return new PipelineResult(job.Name, result.ExitCode, result.StandardOutput, result.StandardError);
            }))).ToArray();
            if (after.Length != 0) ParallelPipeline.Run(after, Path.Combine(output, "quick"), parallelism, continueOnFailure: true);
            File.WriteAllText(Path.Combine(output, "timeline.tsv"), Timeline(timings));
            return QuickSummary(timings, total.Elapsed.TotalSeconds);
        }
        var preSuite = UpdaterCompanionChecks(plan).Select(job => (job.Name, (Func<PipelineResult>)(() =>
        {
            var result = Check(job); return new(job.Name, result.ExitCode, result.StandardOutput, result.StandardError);
        }))).ToList();
        if (plan.Suites.ContainsKey("updater")) preSuite.Add(("updater", () =>
        {
            var result = Timed("updater-stage", () =>
            {
                ReleaseSuiteStage.Run(root, new JsonObject { ["updater"] = catalog["updater"]!.DeepClone() }, suiteOutput, api,
                    dotnet, nuget, parallelism, process, ConfigureTests,
                    prebuilt: plan.Builds.Keys.Where(key => key.EndsWith(".csproj", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase));
                return new(0, "", "");
            });
            return new("updater", result.ExitCode, result.StandardOutput, result.StandardError);
        }));
        if (preSuite.Count != 0) ParallelPipeline.Run(preSuite, Path.Combine(output, "pre-suites"), parallelism, continueOnFailure: true);
        foreach (var job in plan.Checks.Where(job => job.Serial && job.Name == "native-diagnostics")) Check(job);
        var additional = plan.Checks.Where(job => !job.Serial && !job.PostSuite && !BuildFree(job) && job.Name != NoticesCheck)
            .Select(job => (job.Name, (Func<PipelineResult>)(() =>
        {
            var result = Check(job); return new(job.Name, result.ExitCode, result.StandardOutput, result.StandardError);
        }))).ToList();
        var suites = new JsonObject();
        foreach (var name in plan.Suites.Keys
            .Where(name => !plan.Derived.ContainsKey(name) && name is not ("foundation-api" or "updater" or "workbench-gui")
                && !PooledShardSuites.Contains(name)))
            suites[name] = catalog[name]!.DeepClone();
        var priority = new List<(string Name, Func<PipelineResult> Run)>();
        if (plan.Suites.ContainsKey("foundation-api")) priority.Add(("foundation-api", () =>
        {
            var result = Timed("foundation-api", () =>
            {
                var rows = ReleaseFoundationStage.Run(root, catalog, suiteOutput, api, dotnet, nuget, parallelism,
                    ConfigureTests,
                    (opts, registrations, run) => PlainShards.Run(root, Options.Parse([.. opts.Arguments(), "-NoBuild=true",
                        "-TimingHistory=" + TimingHistory(root, git)], new HashSet<string>()), registrations,
                        (exe, args, cwd, env) => Timed("foundation-shard-" + env!["TIA_MCP_TEST_SHARD_INDEX"], () => run(exe, args, cwd, env))),
                    process: process, prebuilt: true);
                return new(rows.Values.Any(row => row.ExitCode != 0) ? 1 : 0, string.Join('\n', rows.Values.Select(row => row.StandardOutput)),
                    string.Join('\n', rows.Where(pair => pair.Value.ExitCode != 0).Select(pair => pair.Key + ": " + pair.Value.StandardError)));
            });
            return new("foundation-api", result.ExitCode, result.StandardOutput, result.StandardError);
        }));
        int variantBuild = 0;
        SuiteProcess SuiteRun = (exe, arguments, cwd, env) =>
        {
            var args = arguments.ToArray();
            string name = args[0] == "test"
                ? "suite-" + args.Single(arg => arg.StartsWith("trx;LogFileName=", StringComparison.Ordinal))[16..^4]
                : "variant-build-" + Interlocked.Increment(ref variantBuild) + "-" + Path.GetFileNameWithoutExtension(args[1]);
            env!["TIA_MCP_ANALYZER_REPORT_DIRECTORY"] = args[0] == "build" ? Path.Combine(output, "analyzers") : null;
            return Timed(name, () => process(exe, args, cwd, env));
        };
        var postSuite = new List<(string Name, Func<PipelineResult> Run)>();
        // The registered suite environment of ReleaseSuiteStage, applied to each shard process.
        void SuiteEnvironment(IDictionary<string, string?> env)
        {
            ConfigureTests(env);
            env["RestoreConfigFile"] = nuget;
            env["TIA_MCP_OFFLINE_NUGET_CONFIG"] = nuget;
            env["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            env["MSBUILDDISABLENODEREUSE"] = "1";
            env["TIA_MCP_PRODUCTION_RELEASE"] = null;
            env["TIA_MCP_BUILD_CACHE_DISABLED"] = null;
        }
        foreach (var name in PooledShardSuites.Where(plan.Suites.ContainsKey))
        {
            // The ordinary shards join the suite pool; each sensitive lane is one pool job that keeps its shards serial,
            // as PlainShards.RunLanes does. One merge over every shard TRX applies the registered gate after the pool.
            var shardOptions = Options.Parse(["-Suite=" + name, "-MaxParallelism=" + parallelism.ToString(CultureInfo.InvariantCulture),
                "-NoBuild", "-Dotnet=" + dotnet, "-ResultsDirectory=" + Path.Combine(suiteOutput, name),
                "-TimingHistory=" + TimingHistory(root, git)], Program.BooleanOptions);
            // suite-<name> keeps the meaning of the unsharded job (scorecard suite-seconds, trend timing): the wall span from
            // the first shard start to the end of the merge.
            double firstStart = double.MaxValue;
            var spanGate = new object();
            var shards = PlainShards.Plan(root, shardOptions, catalog, name, (exe, args, cwd, env) =>
            {
                SuiteEnvironment(env!);
                lock (spanGate) firstStart = Math.Min(firstStart, total.Elapsed.TotalSeconds);
                return Timed(name + "-shard-" + env!["TIA_MCP_TEST_SHARD_INDEX"], () => process(exe, args, cwd, env));
            });
            var rows = new ConcurrentBag<PipelineResult>();
            priority.AddRange(shards.Ordinary.Select(job => (job.Name, (Func<PipelineResult>)(() =>
            {
                var row = job.Run(); rows.Add(row); return row;
            }))));
            foreach (var (lane, jobs) in new[] { ("sensitive-0", shards.SensitiveZero), ("sensitive-1", shards.SensitiveOne) })
                if (jobs.Length != 0) priority.Add((name + "-" + lane, () =>
                {
                    var serial = jobs.Select(job => job.Run()).ToArray();
                    foreach (var row in serial) rows.Add(row);
                    return new(name + "-" + lane, serial.Any(row => row.ExitCode != 0) ? 1 : 0, "",
                        string.Join('\n', serial.Select(row => row.StandardError)));
                }));
            postSuite.Add((name, () =>
            {
                var result = Timed(name, () => PlainShards.Finish(shards, rows));
                double end = total.Elapsed.TotalSeconds, start;
                lock (spanGate) start = Math.Min(firstStart, end);
                timings.Add(new("suite-" + name, end - start, result, start, end));
                return new(name, result.ExitCode, result.StandardOutput, result.StandardError);
            }));
        }
        if (plan.Suites.ContainsKey("workbench-gui"))
        {
            // One shard plan: the layout shards run in the suite pool, the input shard stays a post-suite job, and one merge
            // over every shard TRX applies the registered gate after the input shard.
            var guiOptions = Options.Parse(["-Suite=workbench-gui", "-Shards=4",
                "-MaxParallelism=" + Math.Min(4, parallelism).ToString(CultureInfo.InvariantCulture), "-NoBuild",
                "-Dotnet=" + dotnet, "-ResultsDirectory=" + Path.Combine(suiteOutput, "workbench-gui"),
                "-TimingHistory=" + TimingHistory(root, git)], Program.BooleanOptions);
            var gui = PlainShards.Plan(root, guiOptions, catalog, "workbench-gui", (exe, args, cwd, env) =>
            {
                SuiteEnvironment(env!);
                ReleaseSuiteStage.ConfigureStudio(env!, api);
                return Timed("workbench-gui-shard-" + env!["TIA_MCP_TEST_SHARD_INDEX"], () => process(exe, args, cwd, env));
            });
            var layout = new ConcurrentBag<PipelineResult>();
            priority.AddRange(gui.Ordinary.Select(job => (job.Name, (Func<PipelineResult>)(() =>
            {
                var row = job.Run(); layout.Add(row); return row;
            }))));
            postSuite.Add(("workbench-gui", () =>
            {
                var result = Timed("workbench-gui", () => PlainShards.Finish(gui, layout.Concat(PlainShards.RunLanes(gui.Directory, 1, [],
                    gui.SensitiveZero, gui.SensitiveOne, sensitiveFirst: true))));
                return new("workbench-gui", result.ExitCode, result.StandardOutput, result.StandardError);
            }));
        }
        postSuite.AddRange(plan.Checks.Where(job => job.PostSuite && !BuildFree(job)).Select(job => (job.Name, (Func<PipelineResult>)(() =>
        {
            var result = Check(job); return new(job.Name, result.ExitCode, result.StandardOutput, result.StandardError);
        }))));
        Timed("suite-stage", () =>
        {
            ReleaseSuiteStage.Run(root, suites, suiteOutput, api, dotnet, nuget, parallelism, SuiteRun,
                ConfigureTests, additional,
                postSuiteJobs: postSuite,
                prebuilt: plan.Builds.Keys.Where(key => key.EndsWith(".csproj", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase),
                priorityJobs: priority, prebuiltVariants: variants);
            return new(0, "", "");
        });
        foreach (var (name, source) in plan.Derived.Where(pair => pair.Value != "foundation-api"))
            Timed("derived-" + name, () => DerivedSuiteGates.Evaluate(name, catalog[name]!.AsObject(), Path.Combine(suiteOutput, source, source + ".trx"), Path.Combine(suiteOutput, name), source));
        File.WriteAllText(Path.Combine(output, "timeline.tsv"), Timeline(timings));
        Timed("test-trends", () => MergeTrends(root, output, git, timings));
        Console.Write(Summary(timings, total.Elapsed.TotalSeconds));
        MergeCheckRuns.Append(root, options, plan, timings, total.Elapsed.TotalSeconds, output, git, started);
        return timings.Any(row => row.Result.ExitCode != 0) ? 1 : 0;
    }

    internal const string QuickOutput = "bin-build/merge-check-quick";

    // Long single-process suites whose shards share the suite pool (the GATE-SPEED-1 evidence: release-tool 442 s,
    // tool-pipeline 258 s as one job each). Their merged TRX keeps the registered minimumPassed and maximumSkipped.
    internal static readonly string[] PooledShardSuites = ["release-tool", "tool-pipeline"];

    // After the build, -Quick runs only these checks: the analyzer warnings of the changed files read the build's own reports,
    // and the proxy-identity stand-in compiles its inputs itself. Neither needs a suite build.
    internal static readonly string[] QuickChecks = ["check-analyzer-warnings", "proxy-identity"];

    private static int QuickSummary(IEnumerable<Timing> timings, double seconds)
    {
        Console.Write(Summary(timings, seconds));
        Console.WriteLine("Quick check only: no suite ran; this run is not a merge gate and is not recorded in " + MergeCheckRuns.RelativePath + ".");
        return timings.Any(row => row.Result.ExitCode != 0) ? 1 : 0;
    }

    // Checks that read only the source tree and Git; they run beside restore and build instead of in the suite stage.
    internal static bool BuildFree(Job job) => job.Name is "check-repository" or "wrap-long-lines" or "check-loosening" or "check-dead-tool-references"
        || job.Name.StartsWith("generate-", StringComparison.Ordinal) && job.Arguments.Contains("-Check");

    // Restore and build steps whose failure makes every suite fail; the gate stops after them.
    internal static bool BuildStep(string name) => name is "restore" or "build" or "restore-table" or "build-Adapter" or "build-Worker"
        or "plc-file-programs" or "build-stage" || name.StartsWith("fixture-", StringComparison.Ordinal) || name.StartsWith("file-", StringComparison.Ordinal);

    internal static string EarlyStop(IEnumerable<Timing> failed, string output) => "Stopping before the suite stage; failed before any suite started:\n"
        + string.Concat(failed.Select(row =>
        {
            var log = Path.Combine(output, row.Name.Replace('/', '_').Replace(':', '_') + ".log");
            var text = (row.Result.StandardOutput + row.Result.StandardError).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
            return $"FAIL {row.Name} (exit {row.Result.ExitCode}); log: {log}\n" + string.Concat(text.TakeLast(40).Select(line => "    " + line + "\n"));
        }));

    internal static CommandResult CheckResult(string name, CommandResult result, string output, string? transportFallback = null)
    {
        if (name.StartsWith("foundation-transport", StringComparison.Ordinal)
            && (result.StandardOutput + result.StandardError).Contains("WinError 10055", StringComparison.OrdinalIgnoreCase))
        {
            var fallback = transportFallback ?? throw new ReleaseException("Missing shared transport fallback path.");
            lock (TransportFallbackGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
                File.WriteAllText(fallback, "WinError 10055: transport release parallelism is limited to 4 until maintainer review.\n");
            }
            return result with { ExitCode = 1, StandardError = result.StandardError
                + "\nWinError 10055: transport check failed. Subsequent merge checks use at most 4 releases per transport process. Fallback: " + fallback };
        }
        if (result.ExitCode != 0) return result;
        if (name is "adapter-inputs" or "worker-isolation")
        {
            var file = name == "adapter-inputs" ? "input-results.json" : "worker-isolation-results.json";
            PrepareChecks.RequireEvidence(Path.Combine(output, name, file));
        }
        if (CatalogJson.EngineKeys.Any(key => name == "approval-v" + key + "-host"))
            ReleaseCommands.ValidateApproval(Path.Combine(output, name, "result.json"));
        if (name == "native-diagnostics")
        {
            var path = Path.Combine(output, "native-diagnostics/result.json");
            var report = JsonNode.Parse(File.ReadAllText(path))!;
            if (((int?)report["behaviorChecks"] ?? 0) < 36 || ((int?)report["rejectionChecks"] ?? 0) < 5 || (bool?)report["nativeTiaExecuted"] != false)
                return result with { ExitCode = 1, StandardError = "Native diagnostics gate failed." };
        }
        return result;
    }
}
