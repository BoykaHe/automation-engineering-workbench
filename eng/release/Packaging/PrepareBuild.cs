using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.WorkerChannel;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool;

internal sealed class PrepareBuild
{
    private readonly PrepareContext context;
    private readonly IDictionary<string, string?> environment;
    private readonly string[] properties;
    private readonly string dotnet = Environment.GetEnvironmentVariable("DOTNET_EXE") ?? "dotnet";
    private string VersionAuditDirectory => Path.Combine(context.OutputDirectory, CatalogAudits.VersionAuditFolder);

    internal PrepareBuild(PrepareContext context, IDictionary<string, string?> environment)
    {
        this.context = context;
        this.environment = environment;
        var revision = ProcessRunner.Run("git", ["rev-parse", "HEAD"], context.Root);
        ProcessRunner.RequireSuccess(revision, "Read prepared source revision");
        var nuget = context.NuGetConfig ?? Path.Combine(context.OutputDirectory, "offline.nuget.config");
        properties = ["-p:TiaSecurityAnalysisProfile=release", "-p:NuGetAudit=false", "-p:UseSharedCompilation=false", "-p:RestoreLockedMode=true",
            "-p:TiaPublicApiRoot=" + context.PublicApiRoot,
            "-p:SourceRevisionId=" + revision.StandardOutput.Trim(),
            "-p:Version=" + context.Version, "-p:FileVersion=" + ReleaseVersions.FileVersionOf(context.Version),
            "-p:RestoreConfigFile=" + nuget];
    }

    internal void Run()
    {
        foreach (var name in new[] { "logs", "analyzers" }) Directory.CreateDirectory(Path.Combine(context.OutputDirectory, name));
        if (context.NuGetConfig == null)
            File.WriteAllText(environment["RestoreConfigFile"]!, "<configuration><packageSources><clear /></packageSources></configuration>\n", new UTF8Encoding(false));
        RequireDefaultArtifactsRoot(environment, properties);
        Prepare.Timed("runtime-clean", () => CleanRuntime(context.Root));
        Prepare.Timed("decoder-python", () => ReleaseCommands.PrepareDecoderPython(
            Options.Parse(["-Python", context.Python], new HashSet<string>()), context.Root));
        Prepare.Timed("shared-projects", () =>
        {
            foreach (var project in SharedProjects)
                Build(project, "shared-" + Path.GetFileNameWithoutExtension(project));
            CopyTree(Path.Combine(context.Root, ProjectOutputs.NativeCallWeaverDirectory), Path.Combine(context.Root, "runtime/verification"));
        });
        Prepare.Timed("bundled-dotnet", BundledDotnet);
        Prepare.Timed("workers-and-adapters", () =>
        {
            // The release traversal restores serially (TiaReleaseKey flows through references which
            // share obj directories). Shared projects are compiled once above and never written
            // from a per-version build. Adapters precede their worker consumers.
            foreach (var (name, arguments) in TraversalSteps(context))
                RunDotnet(name, [.. arguments, .. properties]);
            foreach (var key in PlcWorkerFixtures.Keys)
                VerifyAdapter(Path.Combine(context.Root, ProjectOutputs.PlcWorker(key) + $"/TiaMcp.Adapter.{key}.dll"), "copied-adapter-" + key,
                    Path.Combine(VersionAuditDirectory, $"coverage-{key}.json"));
        });
        Prepare.Timed("host", Host);
        Prepare.Timed("studio", Studio);
        Prepare.Timed("tools-and-updater", () =>
        {
            var output = Path.Combine(context.Root, "runtime/tools");
            Publish("src/Tooling/WriteGuard/TiaMcp.WriteGuard.csproj", output, "write-guard", "-p:PublishAot=false", "-p:UseAppHost=true");
            Publish("src/Tooling/PluginLauncher/TiaMcp.PluginLauncher.csproj", output, "plugin-launcher", "-p:UseAppHost=true");
            Build("src/Tooling/Updater/TiaMcp.Updater.csproj", "updater");
            foreach (var (relative, source) in PrepareBuild.UpdaterOutputs)
                File.Copy(Path.Combine(context.Root, source), Path.Combine(context.Root, relative), true);
            Launcher();
        });
        Prepare.Timed("test-producers", TestProducers);
        Prepare.Timed("runtime-public-api", () => RequireNoPublicApi(context.Root));
        Prepare.Timed("analyzer-ratchet", () =>
        {
            var result = AnalyzerWarnings.Run(context.Root, Options.Parse(["-Check", "-DiagnosticsDirectory",
                environment["TIA_MCP_ANALYZER_REPORT_DIRECTORY"]!], new HashSet<string> { "Check" }));
            if (result != 0) throw new ReleaseException("Prepared build has analyzer ratchet violations");
        });
    }

    internal static readonly string[] SharedProjects =
    [
        "eng/native-call-weaver/NativeCallWeaver.csproj",
        "src/Core/Security/TiaMcp.Core.Security.csproj",
        "src/Openness/Adapters.Contracts/TiaMcp.Adapters.Contracts.csproj",
        "src/Channels/WorkerChannel/TiaMcp.WorkerChannel.csproj",
        "src/Channels/OnlineChannels/Simulation/TiaMcp.PlcSimAdvanced.csproj"
    ];

    internal sealed record Project(string Kind, string Path, string Properties);

    // Prepare's three traversal calls: serial restore, then adapters and workers. Each stops at its first failing row,
    // as the former per-project restore and the generated Rebuild tables did.
    internal static IEnumerable<(string Name, string[] Arguments)> TraversalSteps(PrepareContext context)
    {
        var traversal = Path.Combine(context.Root, TiaReleaseMatrix.TraversalPath);
        yield return ("restore-table", ["msbuild", traversal, "-t:Restore", "-p:StopOnFirstFailure=true", "-m:1", "-nodeReuse:false", "-nologo", "-v:minimal"]);
        foreach (var (name, target) in new[] { ("adapters", "BuildAdapters"), ("workers", "BuildWorkers") })
            yield return (name, ["msbuild", traversal, "-t:" + target, "-p:ReleaseTarget=Rebuild", "-p:StopOnFirstFailure=true",
                "-m:" + context.MaxParallelism.ToString(CultureInfo.InvariantCulture), "-nodeReuse:false", "-nologo", "-v:minimal"]);
    }

    // The rows of eng/msbuild/TiaReleases.proj with the global properties that traversal gives each of them.
    internal static IEnumerable<Project> VersionProjects(PrepareContext context)
    {
        foreach (var row in TiaReleaseMatrix.Projects(context.Root))
        {
            var api = Path.Combine(context.PublicApiRoot, TiaReleaseMatrix.Get(context.Root, row.Key).PublicApi);
            yield return new(row.Kind, Path.Combine(context.Root, row.Path), $"TiaReleaseKey={row.Key};SiemensEngineeringDirectory={api}");
        }
    }

    // Generated under bin-build: MSBuild itself schedules these independent nodes.
    // The only per-item global properties are the exact release and its SDK path.
    internal static XDocument BuildTableDocument(IEnumerable<Project> projects)
    {
        return new(new XElement("Project",
            new XElement("ItemGroup", projects.Select(project => new XElement("PrepareProject", new XAttribute("Include", project.Path),
                new XElement("AdditionalProperties", project.Properties)))),
            new XElement("Target", new XAttribute("Name", "Build"),
                new XElement("MSBuild", new XAttribute("Projects", "@(PrepareProject)"), new XAttribute("Targets", "Rebuild"),
                    new XAttribute("BuildInParallel", "true"), new XAttribute("StopOnFirstFailure", "true"),
                    new XAttribute("Properties", "Configuration=Release;BuildProjectReferences=false")))));
    }

    private void BuildTable(string name, IEnumerable<Project> projects)
    {
        var path = Path.Combine(context.OutputDirectory, name + ".proj");
        File.WriteAllText(path, BuildTableDocument(projects).ToString() + "\n", new UTF8Encoding(false));
        RunDotnet(name, ["msbuild", path, "-t:Build", "-m:" + context.MaxParallelism.ToString(CultureInfo.InvariantCulture),
            "-nodeReuse:false", "-nologo", "-v:minimal", .. properties]);
    }

    private void Restore(Project project) => RunDotnet("restore-" + project.Kind + "-" + Path.GetFileNameWithoutExtension(project.Path) +
        "-" + project.Properties.Split(';')[0].Split('=')[1],
        ["restore", project.Path, "-m:1", "-nodeReuse:false", .. properties, .. project.Properties.Split(';').Select(p => "-p:" + p)]);

    private void Build(string project, string name, params string[] extra) => RunDotnet(name,
        ["build", Path.Combine(context.Root, project), "-c", "Release", "--no-incremental", "-m:" + context.MaxParallelism.ToString(CultureInfo.InvariantCulture),
         "-nodeReuse:false", "--nologo", .. properties, .. extra]);

    private void Publish(string project, string output, string name, params string[] extra) => RunDotnet(name,
        ["publish", Path.Combine(context.Root, project), "-c", "Release", "-o", output, "-m:" + context.MaxParallelism.ToString(CultureInfo.InvariantCulture),
         "-nodeReuse:false", "--nologo", .. properties, .. extra]);

    private CommandResult RunDotnet(string name, IEnumerable<string> arguments)
    {
        var result = ProcessRunner.Run(dotnet, arguments, context.Root, environment, Path.Combine(context.Logs, name + ".log"));
        ProcessRunner.RequireSuccess(result, name + " failed; see " + Path.Combine(context.Logs, name + ".log"));
        return result;
    }

    private void Host()
    {
        var publish = Path.Combine(context.OutputDirectory, "host");
        Publish("src/Host/FoundationHost/TiaMcp.FoundationHost.csproj", publish, "host", "-p:AppHostRelativeDotNet=../dotnet");
        foreach (var key in PlcWorkerFixtures.Keys)
        {
            var target = Path.Combine(context.Root, "runtime/v" + key);
            Directory.CreateDirectory(target);
            foreach (var file in Directory.EnumerateFiles(publish).Where(file => Path.GetExtension(file) is ".exe" or ".dll" or ".config" or ".json"))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            File.WriteAllText(Path.Combine(target, "release-key.txt"), key, new UTF8Encoding(false));
            ReleaseCommands.InstallReleasePlcWorker(context.Root, key);
            var worker = Path.Combine(target, "worker", $"TiaMcp.PlcWorker.{key}.exe");
            RequireWorkerMetadata(WorkerAssemblyMetadata.Read(worker), key, fixture: false, policy: null, worker);
            var catalog = ProcessRunner.Run(Path.Combine(target, "TiaMcp.FoundationHost.exe"),
                ["--catalog", "--offline", "--profile", "full", "--release-key", key, "--bundle-root", context.Root], context.Root,
                new Dictionary<string, string?>(environment) { ["TIA_MCP_DATA_DIRECTORY"] = Path.Combine(context.OutputDirectory, "catalog-data") },
                standardOutputEncoding: Encoding.UTF8);
            ProcessRunner.RequireSuccess(catalog, "Offline host catalog V" + key);
            File.WriteAllText(Path.Combine(VersionAuditDirectory, $"tools-{key}.json"), catalog.StandardOutput, new UTF8Encoding(false));
        }
    }

    private void Studio()
    {
        var output = Path.Combine(context.Root, "runtime/studio");
        Publish("src/Workbench/App/TiaOpenness.Gui.csproj", output, "studio");
    }

    private void BundledDotnet()
    {
        var pin = JsonNode.Parse(File.ReadAllText(Path.Combine(context.Root, "eng/bundled-dotnet.json")))!;
        var folder = "dotnet-" + (string)pin["version"]!;
        var common = ProcessRunner.Run("git", ["rev-parse", "--path-format=absolute", "--git-common-dir"], context.Root);
        ProcessRunner.RequireSuccess(common, "Locate cached .NET archives");
        var caches = new[] { Path.Combine(context.Root, "bin-build/cache", folder),
            Path.Combine(Directory.GetParent(common.StandardOutput.Trim())!.FullName, "bin-build/cache", folder) };
        var archives = pin["archives"]!.AsArray().Select(row =>
        {
            var name = (string)row!["name"]!;
            var path = caches.Select(cache => Path.Combine(cache, name)).FirstOrDefault(File.Exists)
                ?? throw new ReleaseException("Bundled .NET archive missing (offline): " + name);
            return new XElement("RuntimeArchive", new XAttribute("Include", path), new XElement("Sha512", (string)row["sha512"]!));
        });
        var target = Path.Combine(context.Root, "runtime/dotnet");
        var project = new XDocument(new XElement("Project", new XElement("ItemGroup", archives),
            new XElement("Target", new XAttribute("Name", "Build"),
                new XElement("VerifyFileHash", new XAttribute("File", "%(RuntimeArchive.Identity)"),
                    new XAttribute("Hash", "%(RuntimeArchive.Sha512)"), new XAttribute("Algorithm", "SHA512")),
                new XElement("Unzip", new XAttribute("SourceFiles", "@(RuntimeArchive)"), new XAttribute("DestinationFolder", target)))));
        var path = Path.Combine(context.OutputDirectory, "bundled-dotnet.proj");
        File.WriteAllText(path, project.ToString() + "\n", new UTF8Encoding(false));
        RunDotnet("bundled-dotnet", ["msbuild", path, "-t:Build", "-nologo", "-m:1", "-nodeReuse:false"]);
        var errors = ReleaseCommands.BundledRuntimeProblems(context.Root);
        if (errors.Count != 0) throw new ReleaseException(string.Join("\n", errors));
    }

    private void Launcher()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var framework = Path.Combine(windows, "Microsoft.NET/Framework64/v4.0.30319");
        var sdk = RunDotnet("compiler-path", ["msbuild", Path.Combine(context.Root, "eng/release/TiaMcp.ReleaseTool.csproj"),
            "-nologo", "-getProperty:MSBuildToolsPath"]).StandardOutput.Trim();
        var version = ReleaseVersions.Require(context.Version, "Invalid version");
        var metadata = Path.Combine(context.OutputDirectory, "DesktopVersion.cs");
        File.WriteAllText(metadata, "using System.Reflection;\n[assembly: AssemblyTitle(\"TIA Portal Workbench\")]\n" +
            "[assembly: AssemblyDescription(\"Unified TIA Portal engineering, MCP service and AI client desktop\")]\n" +
            $"[assembly: AssemblyVersion(\"{version.Core}\")]\n[assembly: AssemblyFileVersion(\"{version.FileVersion}\")]\n" +
            $"[assembly: AssemblyInformationalVersion(\"{version.Label}\")]\n[assembly: AssemblyMetadata(\"TiaMcpRelease\", \"{version.Label}\")]\n", new UTF8Encoding(false));
        RunDotnet("launcher", LauncherArguments(context.Root, sdk, framework, metadata));
    }

    internal static string[] LauncherArguments(string root, string sdk, string framework, string metadata)
    {
        string[] frameworkFiles = ["mscorlib", "System", "System.Windows.Forms", "System.Web.Extensions", "System.Security", "System.Core", "System.Xaml"];
        string[] wpfFiles = ["WindowsBase", "PresentationFramework", "PresentationCore"];
        return [Path.Combine(sdk, "Roslyn/bincore/csc.dll"), "/nologo", "/noconfig", "/nostdlib+", "/langversion:5",
            "/deterministic+", "/pathmap:" + root + "=/_/repo", "/target:winexe", "/optimize+", "/utf8output",
            "/win32icon:" + Path.Combine(root, "eng/assets/AppIcon.ico"), "/out:" + Path.Combine(root, "TiaOpenness.exe"),
            .. frameworkFiles.Select(name => "/r:" + Path.Combine(framework, name + ".dll")),
            .. wpfFiles.Select(name => "/r:" + Path.Combine(framework, "WPF", name + ".dll")),
            Path.Combine(root, "src/Workbench/Launcher/Launcher.cs"), Path.Combine(root, "src/Core/Shared/ProcessArguments.cs"), metadata];
    }

    private void TestProducers()
    {
        Build("tests/Host/TiaMcp.Harness/TiaMcp.Harness.csproj", "harness");
        var fixtures = new List<Project>();
        foreach (var unit in PlcWorkerFixtures.Builds(PlcWorkerFixtures.Keys))
        {
            var props = string.Join(';', new[] { "TiaReleaseKey=" + unit.Release,
                "SiemensEngineeringDirectory=" + Path.Combine(context.PublicApiRoot, ReleaseCommands.PlcWorkerApi(unit.Release).Directory) }
                .Concat(unit.Properties(Path.Combine(context.Logs, "plc-fixtures")).Select(p => p[3..])));
            var project = new Project("Fixture", Path.Combine(context.Root, "src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj"), props);
            Restore(project);
            fixtures.Add(project);
        }
        BuildTable("plc-fixtures", fixtures);
        foreach (var unit in PlcWorkerFixtures.Builds(PlcWorkerFixtures.Keys))
        {
            var worker = unit.Worker(Path.Combine(context.Logs, "plc-fixtures"));
            RequireWorkerMetadata(WorkerAssemblyMetadata.Read(worker), unit.Release, fixture: true, policy: null, worker);
            VerifyAdapter(Path.Combine(Path.GetDirectoryName(worker)!, $"TiaMcp.Adapter.{unit.Release}.dll"),
                "fixture-adapter-" + unit.Release + "-" + unit.Variant);
        }
    }

    internal static void RequireWorkerMetadata(IReadOnlyDictionary<string, string?> metadata, string key, bool fixture, string? policy, string worker)
    {
        if (metadata.GetValueOrDefault("TiaReleaseKey") != key
            || (metadata.GetValueOrDefault("TiaMcpPlcWorkerSdkFixture") == "true") != fixture
            || metadata.GetValueOrDefault("TiaMcpTestPolicy") != policy)
            throw new ReleaseException("PlcWorker metadata differs from its build unit: " + worker);
    }

    private void VerifyAdapter(string adapter, string log, params string[] report) => RunDotnet(log,
        [Path.Combine(context.Root, ProjectOutputs.NativeCallWeaver), "verify", adapter, .. report]);

    internal static void RequireNoPublicApi(string root)
    {
        var runtime = Path.Combine(root, "runtime");
        if (Directory.EnumerateFiles(runtime, "*", SearchOption.AllDirectories)
            .Any(path => Path.GetFileName(path).StartsWith("Siemens.Engineering", StringComparison.OrdinalIgnoreCase)
                && Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase)))
            throw new ReleaseException("Siemens PublicAPI redistribution is forbidden");
    }

    // Cleanup and every packaging lookup read <root>/artifacts (ProjectOutputs). MSBuild turns an ArtifactsPath environment variable into a
    // property, so a redirected root would build elsewhere and package stale outputs: refuse it from the environment or as a global property.
    internal static void RequireDefaultArtifactsRoot(IDictionary<string, string?> environment, IEnumerable<string> properties,
        Func<string, string?>? processVariable = null)
    {
        processVariable ??= Environment.GetEnvironmentVariable;
        var redirected = environment.Where(pair => string.Equals(pair.Key, "ArtifactsPath", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(pair.Value)).Select(pair => "environment " + pair.Key + "=" + pair.Value)
            .Concat(string.IsNullOrEmpty(processVariable("ArtifactsPath")) ? [] : ["process environment ArtifactsPath=" + processVariable("ArtifactsPath")])
            .Concat(properties.Where(property => property.StartsWith("-p:ArtifactsPath=", StringComparison.OrdinalIgnoreCase)
                || property.StartsWith("/p:ArtifactsPath=", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (redirected.Length != 0)
            throw new ReleaseException("prepare builds into <root>/" + ProjectOutputs.ArtifactsFolder + " and cleans and packages from there; "
                + "unset ArtifactsPath (" + string.Join("; ", redirected) + ")");
    }

    internal static void CleanRuntime(string root)
    {
        // Start from source on every prepare. Old dependency closures in artifacts/
        // must not leak into the worker payload; the running release tool stays.
        var artifacts = Path.GetFullPath(Path.Combine(root, ProjectOutputs.ArtifactsFolder));
        RequireOwnedTree(root, artifacts);
        if (Directory.Exists(artifacts))
        {
            var tools = ReleaseToolProjects(root);
            foreach (var directory in Directory.EnumerateDirectories(artifacts))
                if (Path.GetFileName(directory) is ProjectOutputs.OutputFolder or ProjectOutputs.IntermediateFolder)
                {
                    foreach (var project in Directory.EnumerateDirectories(directory))
                        if (!tools.Contains(Path.GetFileName(project))) Directory.Delete(project, true);
                }
                else Directory.Delete(directory, true);
            foreach (var file in Directory.EnumerateFiles(artifacts)) File.Delete(file);
        }
        var runtime = Path.GetFullPath(Path.Combine(root, "runtime"));
        RequireOwnedTree(root, runtime);
        if (!Directory.Exists(runtime)) { Directory.CreateDirectory(runtime); return; }
        foreach (var file in Directory.EnumerateFiles(runtime))
            File.Delete(file);
        foreach (var directory in Directory.EnumerateDirectories(runtime)) Directory.Delete(directory, true);
    }

    // The eng/ projects (artifacts project name = project file name) except the native-call weaver, which prepare rebuilds:
    // the release tool runs from them while prepare cleans.
    internal static HashSet<string> ReleaseToolProjects(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "eng"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(root, path).Replace('\\', '/').StartsWith("eng/native-call-weaver/", StringComparison.Ordinal))
            .Select(path => Path.GetFileNameWithoutExtension(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static void RequireOwnedTree(string root, string directory)
    {
        var prefix = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(directory);
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new ReleaseException("Output leaves this worktree: " + full);
        for (var parent = new DirectoryInfo(full); parent != null && parent.FullName.Length >= prefix.Length; parent = parent.Parent)
            if (parent.Exists && parent.LinkTarget != null) throw new ReleaseException("Output contains a directory link: " + parent.FullName);
        if (!Directory.Exists(full)) return;
        var pending = new Stack<string>();
        pending.Push(full);
        while (pending.TryPop(out var current))
            foreach (var child in Directory.EnumerateFileSystemEntries(current))
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) throw new ReleaseException("Output contains a link: " + child);
                if (Directory.Exists(child)) pending.Push(child);
            }
    }

    private static void CopyTree(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, true);
        }
    }

    internal static readonly IReadOnlyDictionary<string, string> UpdaterOutputs = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["runtime/tools/TiaMcp.Updater.exe"] = "bin-build/updater/TiaMcp.Updater.exe",
        ["runtime/tools/TiaMcp.Updater.exe.config"] = "bin-build/updater/TiaMcp.Updater.exe.config"
    };
}
