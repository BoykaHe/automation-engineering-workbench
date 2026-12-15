using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using TiaMcp.ReleaseTool;
using Xunit;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class PrepareTests
{
    private static string GenerateDraft(StaticTree tree, string version)
    {
        var path = PrereleaseNotes.NotesPath(version);
        var marker = PrereleaseNotes.Begin + "\n" + PrereleaseNotes.End + "\n";
        tree.Write(path, "## 中文\n\n" + marker + "\n## English\n\n" + marker);
        var notes = PrereleaseNotes.Outputs(tree.Root, version)[path];
        File.WriteAllText(Path.Combine(tree.Root, path), notes);
        return notes;
    }

    /// <summary>Opens both language sections of the notes with the status line a release needs.</summary>
    private static void OpenWithStatus(StaticTree tree, string version, string date)
    {
        var path = Path.Combine(tree.Root, PrereleaseNotes.NotesPath(version));
        File.WriteAllText(path, File.ReadAllText(path).Replace("## 中文\n", $"## 中文\n\n**{date} 发布。**\n\n", StringComparison.Ordinal)
            .Replace("## English\n", $"## English\n\n**Released {date}.**\n\n", StringComparison.Ordinal));
    }

    [Fact]
    public void PrepareCommandIsRegistered()
    {
        Assert.Contains("prepare", CommandLine.Commands);
    }

    [Theory]
    [InlineData(" M eng/msbuild/Version.props", "master", "clean working tree")]
    [InlineData("?? new-file.txt", "master", "clean working tree")]
    [InlineData("M  eng/msbuild/Version.props", "master", "clean working tree")]
    [InlineData("", "refactor/NEW-REL-A", "requires master")]
    [InlineData("", "", "requires master")]
    public void RefusesUncommittedFilesAndNonMasterBranches(string status, string branch, string error)
        => Assert.Contains(error, Assert.Throws<ReleaseException>(() => Prepare.RequireRepository(status, branch)).Message);

    [Fact]
    public void AcceptsCleanMaster() => Prepare.RequireRepository("\n", "master\n");

    [Theory]
    [InlineData("master", "4.4.1", null)]
    [InlineData("master", "4.5.0-beta.1", null)]
    [InlineData("release/4.4.1\n", "4.4.1", "v4.4.0\n")]
    [InlineData("release/4.4.2", "4.4.2", "v4.4.1")]
    public void AcceptsMasterAndTheMatchingPatchReleaseBranch(string branch, string version, string? previous)
        => Assert.Equal(branch.Trim(), Prepare.RequireRepository("", branch, version: version, previousTag: () => previous));

    [Theory]
    [InlineData("release/4.4.1", "4.4.2", "v4.4.0", "requires master or release/<Version> (here release/4.4.2)")]
    [InlineData("release/4.5.0", "4.5.0", "v4.4.0", "must be cut from a final v4.5.x tag lower than v4.5.0")]
    [InlineData("release/4.4.0", "4.4.0", "v4.4.0", "must be cut from a final v4.4.x tag lower than v4.4.0")]
    [InlineData("release/4.4.1", "4.4.1", null, "previous release tag reachable from HEAD is none")]
    [InlineData("release/4.4.1", "4.4.1", "v4.4.1-rc.1", "must be cut from a final v4.4.x tag")]
    [InlineData("release/4.4.1-rc.1", "4.4.1-rc.1", "v4.4.0", "carries only final patch releases")]
    [InlineData("feature/hotfix", "4.4.1", "v4.4.0", "requires master or release/<Version>")]
    [InlineData("release/4.4.1", null, "v4.4.0", "requires master or release/<Version>")]
    public void RefusesOtherBranchesAndReleaseBranchesThatCarryNoPatch(string branch, string? version, string? previous, string error)
        => Assert.Contains(error, Assert.Throws<ReleaseException>(() =>
            Prepare.RequireRepository("", branch, version: version, previousTag: () => previous)).Message, StringComparison.Ordinal);

    [Fact]
    public void BuildOnlyAcceptsAnyBranchWithoutReadingTags()
        => Assert.Equal("feature/x", Prepare.RequireRepository("", "feature/x", buildOnly: true, version: "4.4.1",
            previousTag: () => throw new InvalidOperationException("no tag read expected")));

    [Theory]
    [InlineData("eng/msbuild/Version.props", "<Project><PropertyGroup><TiaMcpRelease>3.0.0</TiaMcpRelease></PropertyGroup></Project>", "Version.props")]
    [InlineData(".claude-plugin/plugin.json", "{\"version\":\"3.0.0\"}", "plugin.json")]
    [InlineData(".claude-plugin/marketplace.json", "{\"plugins\":[{\"version\":\"3.0.0\"}]}", "marketplace.json")]
    [InlineData(".claude-plugin/marketplace.json", "{\"plugins\":[]}", "marketplace.json")]
    [InlineData("CHANGELOG.md", "## [Unreleased]\n## [3.0.0] - 2026-11-02\n## [4.0.0-beta.6] - 2026-11-01", "Newest CHANGELOG")]
    [InlineData("CHANGELOG.md", "## [4.0.0-beta.6] - 2026-02-30", "real ISO date")]
    [InlineData("CHANGELOG.md", "## [4.0.0-beta.6] - 2026-1-1", "real ISO date")]
    public void RefusesEachReleaseInputMismatch(string path, string contents, string error)
    {
        using var tree = VersionTree();
        tree.Write(path, contents);
        Assert.Contains(error, Assert.Throws<ReleaseException>(() => Prepare.RequireVersion(tree.Root, "4.0.0-beta.6")).Message);
    }

    [Fact]
    public void UsesNewestReleaseDateAndSkipsUnreleased()
    {
        using var tree = VersionTree();
        Assert.Equal(new DateOnly(2026, 11, 2), Prepare.RequireVersion(tree.Root, "4.0.0-beta.6"));
    }

    [Fact]
    public void RefusesMissingAndStaleNotesWithoutRewritingThem()
    {
        using var tree = VersionTree();
        Assert.Contains("is missing", Assert.Throws<ReleaseException>(() => Prepare.RequireNotes(tree.Root, "4.0.0-beta.6")).Message);
        foreach (var source in new[] { PrereleaseNotes.LedgerPath, PrereleaseNotes.ChecklistPath, PrereleaseNotes.TranslationsPath,
            RealMachineStatusGenerator.Roster, RealMachineStatusGenerator.Manifest }) tree.Copy(source);
        var stale = PrereleaseNotes.Begin + "\nstale\n" + PrereleaseNotes.End + "\n";
        var path = tree.Write(PrereleaseNotes.NotesPath("4.0.0-beta.6"), "## 中文\n\n" + stale + "\n## English\n\n" + stale);
        var before = File.ReadAllText(path);
        Assert.Contains("stale", Assert.Throws<ReleaseException>(() => Prepare.RequireNotes(tree.Root, "4.0.0-beta.6")).Message);
        Assert.Equal(before, File.ReadAllText(path));
        GenerateDraft(tree, "4.0.0-beta.6");
        Prepare.RequireNotes(tree.Root, "4.0.0-beta.6");
    }

    [Theory]
    [InlineData("14sp1")]
    [InlineData("15.1")]
    [InlineData("16")]
    [InlineData("17")]
    [InlineData("18")]
    [InlineData("19")]
    [InlineData("20")]
    [InlineData("21")]
    public void EveryPublicApiRootIsRequired(string missing)
    {
        using var tree = new StaticTree();
        WriteSingleModuleMatrix(tree);
        foreach (var key in PlcWorkerFixtures.Keys)
            if (key != missing) tree.Write("sdk/" + ReleaseCommands.PlcWorkerApi(key).Directory + "/Siemens.Engineering.dll", "fixture");
        Assert.Contains("PublicAPI " + missing, Assert.Throws<ReleaseException>(() => Prepare.RequirePublicApi(tree.Root, Path.Combine(tree.Root, "sdk"))).Message);
        tree.Write("sdk/" + ReleaseCommands.PlcWorkerApi(missing).Directory + "/Siemens.Engineering.dll", "fixture");
        Prepare.RequirePublicApi(tree.Root, Path.Combine(tree.Root, "sdk"));
    }

    [Fact]
    public void CompanionPythonResolutionAndImportRefusalAreLocal()
    {
        using var tree = new StaticTree();
        var executable = Path.GetFullPath(tree.Write("TiaMcp_Output/ecosystem-python/Scripts/python.exe", "fixture"));
        var options = Options.Parse([], new HashSet<string>());
        Assert.Equal(executable, ReleaseCommands.ReleaseCompanionPython(options, tree.Root, _ => null));
        var selected = Path.GetFullPath(tree.Write("explicit/python.exe", "fixture"));
        Assert.Equal(selected, ReleaseCommands.ReleaseCompanionPython(Options.Parse(["-CompanionPython", selected], new HashSet<string>()), tree.Root, _ => executable));
        Assert.Equal(selected, ReleaseCommands.ReleaseCompanionPython(options, tree.Root, _ => selected));
        Assert.Throws<ReleaseException>(() => ReleaseCommands.ReleaseCompanionPython(
            Options.Parse(["-CompanionPython", Path.Combine(tree.Root, "missing.exe")], new HashSet<string>()), tree.Root, _ => null));
        Assert.Throws<ReleaseException>(() => ReleasePrerequisites.RequireEcosystemPython(executable,
            Path.Combine(tree.Root, "bridge.py"), executable, (exe, args, cwd, env) => new(1, "", "ModuleNotFoundError: reportlab")));
    }

    [Fact]
    public void ContentsExcludeOldBuildRecordsAndGeneratedInputs()
    {
        using var tree = new StaticTree();
        string[] files = ["README.md", "reference/schemas/standards/v1/package.schema.json", "runtime/v21/TiaMcp.FoundationHost.dll",
            "runtime/v21/Siemens.Engineering.Base.dll", "runtime/v21/debug.pdb", "runtime/verification/tool.dll",
            "manifest/configurator-build.json", "manifest/multi-version-build.json", "manifest/package-manifest.json",
            "manifest/tools-list.json", "manifest/delivery.json", "TEST-PACKAGE.txt"];
        foreach (var path in files) tree.Write(path, path);
        var contents = Prepare.Contents(tree.Root, files, DeliveryRules.Load(StaticCheckVectorTests.Root));
        Assert.Equal(new[] { "README.md", "reference/schemas/standards/v1/package.schema.json", "runtime/v21/TiaMcp.FoundationHost.dll" }, contents.Keys);
    }

    [Fact]
    public void ManifestsAreGeneratedOnlyInStageAndInventoryMatchesAllOtherFiles()
    {
        using var tree = ManifestTree();
        var context = Context(tree.Root);
        var tracked = new[] { "manifest/package-manifest.json", "manifest/tools-list.json" }
            .ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(tree.Root, path)));
        Prepare.GenerateManifests(context);
        Assert.All(Prepare.GeneratedPaths, path => Assert.True(File.Exists(Path.Combine(context.StageDirectory, path)), path));
        Assert.All(tracked, row => Assert.Equal(row.Value, File.ReadAllBytes(Path.Combine(tree.Root, row.Key))));
        Assert.False(File.Exists(Path.Combine(tree.Root, Prepare.InventoryPath)));
        Assert.False(File.Exists(Path.Combine(tree.Root, "manifest/delivery.json")));
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(context.StageDirectory, Prepare.GeneratedPaths[0])))!;
        Assert.Equal(context.Version, (string?)manifest["bundleVersion"]);
        Assert.Equal(context.PackageName, (string?)manifest["packageName"]);
        Assert.Null(manifest["checkStatus"]);
        Assert.Null(manifest["validationRecords"]?["engine"]);
        var delivery = JsonNode.Parse(File.ReadAllText(Path.Combine(context.StageDirectory, Prepare.GeneratedPaths[1])))!;
        Assert.Equal(new[] { "release", "package" }, delivery.AsObject().Select(row => row.Key));
        Assert.Empty(Prepare.InventoryErrors(context.StageDirectory));
        Assert.DoesNotContain(Prepare.InventoryPath, Prepare.Inventory(context.StageDirectory).Keys);
    }

    [Fact]
    public void StageProvidesTheHostBundleMarkerBeforeGeneratingTheCatalog()
    {
        using var tree = VersionTree();
        tree.Copy(DeliveryRules.PolicyPath);
        foreach (var path in new[] { "manifest/package-manifest.json", "manifest/tools-list.json",
            "src/Core/Logic/ModelContextProtocol/ToolProfiles.resx" }) tree.Copy(path);
        var context = Context(tree.Root);
        var original = File.ReadAllBytes(Path.Combine(tree.Root, "manifest/package-manifest.json"));
        bool invoked = false;
        var temp = Path.Combine(Path.GetTempPath(), "tmr-" + Guid.NewGuid().ToString("N")[..8]);
        var buildEnvironment = Prepare.CreateBuildEnvironment(context, temp);
        bool matrixInvoked = false;
        Prepare.Stage(context, ["manifest/package-manifest.json"], buildEnvironment, catalogProducer: (executable, arguments, workingDirectory, environment) =>
        {
            invoked = true;
            Assert.Equal(context.StageDirectory, workingDirectory);
            Assert.True(File.Exists(Path.Combine(workingDirectory, "manifest/package-manifest.json")));
            Assert.Contains("--offline", arguments);
            Assert.Contains("--bundle-root", arguments);
            File.Copy(Path.Combine(tree.Root, "manifest/tools-list.json"), Path.Combine(workingDirectory, "manifest/tools-list.json"));
            return new(0, "catalog generated", "");
        }, matrixGenerator: (toolsList, outputPath) =>
        {
            matrixInvoked = true;
            Assert.Equal(Path.Combine(context.StageDirectory, "manifest/tools-list.json"), toolsList);
            Assert.Equal(Path.Combine(context.StageDirectory, "docs/reference/tool-matrix.md"), outputPath);
            File.WriteAllText(outputPath, "generated matrix");
            return 0;
        });
        Assert.True(invoked);
        Assert.True(matrixInvoked);
        Assert.Equal("generated matrix", File.ReadAllText(Path.Combine(context.StageDirectory, "docs/reference/tool-matrix.md")));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(tree.Root, "manifest/package-manifest.json")));
        Assert.Equal(context.Version, (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(context.StageDirectory, "manifest/package-manifest.json")))!["bundleVersion"]);
        Assert.Empty(Prepare.InventoryErrors(context.StageDirectory));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("added")]
    [InlineData("removed")]
    [InlineData("duplicate")]
    [InlineData("unsafe")]
    public void InventoryRejectsEveryKindOfDrift(string drift)
    {
        using var tree = ManifestTree();
        var context = Context(tree.Root);
        Prepare.GenerateManifests(context);
        var path = Path.Combine(context.StageDirectory, "manifest/tools-list.json");
        if (drift == "changed") File.AppendAllText(path, " ");
        if (drift == "removed") File.Delete(path);
        if (drift == "added") File.WriteAllText(Path.Combine(context.StageDirectory, "extra.txt"), "extra");
        if (drift is "duplicate" or "unsafe")
        {
            var inventory = JsonNode.Parse(File.ReadAllText(Path.Combine(context.StageDirectory, Prepare.InventoryPath)))!;
            var row = inventory["files"]![0]!.DeepClone();
            if (drift == "unsafe") row["path"] = "../outside";
            inventory["files"]!.AsArray().Add(row);
            Prepare.WriteJson(Path.Combine(context.StageDirectory, Prepare.InventoryPath), inventory);
        }
        Assert.NotEmpty(Prepare.InventoryErrors(context.StageDirectory));
        Assert.Throws<ReleaseException>(() => Prepare.Archive(context));
        Assert.False(File.Exists(Path.Combine(context.OutputDirectory, context.PackageName + ".zip")));
    }

    [Theory]
    [InlineData("4.0.0-beta.6", "TIA_MCP_Delivery_v4.0.0-beta.6_20261102")]
    [InlineData("4.0.0-rc.1", "TIA_MCP_Delivery_v4.0.0-rc.1_20261102")]
    [InlineData("4.0.0", "TIA_MCP_v4.0.0_20261102")]
    [InlineData("5.1.2", "TIA_MCP_v5.1.2_20261102")]
    [InlineData("3.3.0", "TIA_MCP_Delivery_v3.3.0_20261102")]
    public void ArchiveContainsExactlyTheInventoriedBytesAndCannotBeOverwritten(string version, string package)
    {
        using var tree = ManifestTree(version);
        var context = Context(tree.Root, version);
        Prepare.GenerateManifests(context);
        var result = Prepare.Archive(context);
        Assert.Equal(package, context.PackageName);
        Assert.Equal(package + ".zip", Path.GetFileName(result.ZipPath));
        Assert.Equal(FileHash.Sha256(result.ZipPath), result.Sha256);
        Assert.Equal(new FileInfo(result.ZipPath).Length, result.Size);
        Assert.Equal(context.StageDirectory, result.StageDirectory);
        Assert.Equal(result.Sha256 + "  " + Path.GetFileName(result.ZipPath) + "\n", File.ReadAllText(Path.ChangeExtension(result.ZipPath, ".sha256")));
        using var zip = ZipFile.OpenRead(result.ZipPath);
        Assert.Equal(result.FileCount, zip.Entries.Count);
        var expectedPaths = Directory.EnumerateFiles(context.StageDirectory, "*", SearchOption.AllDirectories)
            .Select(path => context.PackageName + "/" + Path.GetRelativePath(context.StageDirectory, path).Replace('\\', '/')).Order(StringComparer.Ordinal);
        Assert.Equal(expectedPaths, zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        Assert.All(zip.Entries, entry => Assert.StartsWith(context.PackageName + "/", entry.FullName));
        Assert.Contains(zip.Entries, entry => entry.FullName == context.PackageName + "/" + Prepare.InventoryPath);
        foreach (var entry in zip.Entries)
        {
            using var input = entry.Open();
            using var actual = new MemoryStream();
            input.CopyTo(actual);
            Assert.Equal(File.ReadAllBytes(Path.Combine(context.StageDirectory, entry.FullName[(context.PackageName.Length + 1)..])), actual.ToArray());
        }
        Assert.DoesNotContain(zip.Entries, entry => entry.Name == "TEST-PACKAGE.txt");
        Assert.Throws<IOException>(() => Prepare.Archive(context));
    }

    [Fact]
    public void DeliveryCheckRejectsTestPolicyPublicApiAndTestPackageMarker()
    {
        using var tree = ManifestTree();
        var context = Context(tree.Root);
        Prepare.GenerateManifests(context);
        tree.Write(Path.GetRelativePath(tree.Root, Path.Combine(context.StageDirectory, "templates/project-blueprints/full_plc_hmi_project.json")),
            File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, "content/templates/project-blueprints/full_plc_hmi_project.json")));
        tree.Write(Path.GetRelativePath(tree.Root, Path.Combine(context.StageDirectory, "runtime/test.dll")), "TiaMcpTestPolicy");
        tree.Write(Path.GetRelativePath(tree.Root, Path.Combine(context.StageDirectory, "runtime/Siemens.Engineering.dll")), "SDK");
        tree.Write(Path.GetRelativePath(tree.Root, Path.Combine(context.StageDirectory, "TEST-PACKAGE.txt")), "test");
        var errors = Prepare.DeliveryErrors(context.StageDirectory, DeliveryRules.Load(StaticCheckVectorTests.Root));
        Assert.Contains(errors, error => error.Contains("Test-only behavior policy", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("Non-delivery file in stage: runtime/Siemens.Engineering.dll", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("Non-delivery file in stage: TEST-PACKAGE.txt", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("Missing bundle resource:", StringComparison.Ordinal));
    }

    [Fact]
    public void CleanRuntimeEmptiesTheFolderAndRejectsOutsidePaths()
    {
        using var tree = new StaticTree();
        tree.Write("runtime/README.md", "tracked readme");
        tree.Write("runtime/v21/old.dll", "old");
        tree.Write("runtime/old.log", "old");
        PrepareBuild.CleanRuntime(tree.Root);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(tree.Root, "runtime")));
        Assert.Throws<ReleaseException>(() => PrepareBuild.RequireOwnedTree(tree.Root, Path.Combine(tree.Root, "..", "outside")));
    }

    [Fact]
    public void PrepareRefusesARedirectedArtifactsRoot()
    {
        string[] properties = ["-p:NuGetAudit=false"];
        PrepareBuild.RequireDefaultArtifactsRoot(new Dictionary<string, string?> { ["ArtifactsPath"] = null }, properties, _ => null);
        foreach (var (environment, extra, process) in new (Dictionary<string, string?>, string[], string?)[]
        {
            (new() { ["ArtifactsPath"] = @"D:\elsewhere" }, [], null),
            (new() { ["artifactspath"] = @"D:\elsewhere" }, [], null),
            (new(), [@"-p:ArtifactsPath=D:\elsewhere"], null),
            (new(), [], @"D:\elsewhere"),
        })
        {
            var error = Assert.Throws<ReleaseException>(() => PrepareBuild.RequireDefaultArtifactsRoot(environment, [.. properties, .. extra],
                name => name == "ArtifactsPath" ? process : null));
            Assert.Contains("unset ArtifactsPath", error.Message);
            Assert.Contains("elsewhere", error.Message);
        }
    }

    [Fact]
    public void RuntimeCleanupRemovesBuildOutputsButKeepsTheRunningReleaseTool()
    {
        using var tree = new StaticTree();
        var stale = new List<string>();
        tree.Write("eng/release/TiaMcp.ReleaseTool.csproj", "<Project />");
        tree.Write("eng/native-call-weaver/NativeCallWeaver.csproj", "<Project />");
        foreach (var project in new[] { "TiaMcp.PlcWorker.21", "Fixture", "Dependency", "NativeCallWeaver" })
        {
            stale.Add(tree.Write(ProjectOutputs.Directory(project, "Release") + "/System.CodeDom.dll", "stale"));
            stale.Add(tree.Write(ProjectOutputs.ArtifactsFolder + "/" + ProjectOutputs.IntermediateFolder + "/" + project + "/project.assets.json", "stale"));
        }
        stale.Add(tree.Write(ProjectOutputs.Directory("TiaMcp.PlcWorker.21", "Release") + "/" + string.Join('/', Enumerable.Repeat(
            new string('x', 28), 10)) + "/System.Security.AccessControl.dll", "long-path stale"));
        stale.Add(tree.Write(ProjectOutputs.ArtifactsFolder + "/publish/Fixture/release/Fixture.dll", "stale"));
        var bootstrap = tree.Write(ProjectOutputs.Directory("TiaMcp.ReleaseTool", "Debug") + "/TiaMcp.ReleaseTool.dll", "running");
        var bootstrapObj = tree.Write(ProjectOutputs.ArtifactsFolder + "/" + ProjectOutputs.IntermediateFolder + "/TiaMcp.ReleaseTool/project.assets.json",
            "keep");
        var source = tree.Write("src/Openness/PlcWorker/Program.cs", "source");
        PrepareBuild.CleanRuntime(tree.Root);
        Assert.All(stale, path => Assert.False(File.Exists(path), path));
        Assert.Equal("running", File.ReadAllText(bootstrap));
        Assert.True(File.Exists(bootstrapObj));
        Assert.Equal("source", File.ReadAllText(source));
    }

    [Fact]
    public void VersionBuildTableRunsNinePropertyIsolatedItemsInRealMsbuild()
    {
        using var tree = new StaticTree();
        var fixture = tree.Write("fixture.proj", new XDocument(new XElement("Project", new XElement("Target", new XAttribute("Name", "Rebuild"),
            new XElement("Error", new XAttribute("Condition", "'$(BuildProjectReferences)' != 'false'"), new XAttribute("Text", "Shared projects must already be built")),
            new XElement("WriteLinesToFile", new XAttribute("File", "$(MSBuildThisFileDirectory)$(TiaReleaseKey).txt"),
                new XAttribute("Lines", "$(SiemensEngineeringDirectory)"), new XAttribute("Overwrite", "true"))))).ToString());
        tree.Copy(TiaReleaseMatrix.MatrixPath); tree.Copy(TiaReleaseMatrix.TraversalPath);
        var context = Context(tree.Root);
        var projects = PrepareBuild.VersionProjects(context).ToArray();
        Assert.Equal(18, projects.Length);
        Assert.DoesNotContain(projects, row => row.Kind == "Studio");
        Assert.DoesNotContain("src/Workbench/Core/TiaOpenness.Core.csproj", PrepareBuild.SharedProjects);
        Assert.All(PrepareBuild.VersionProjects(context with { Root = StaticCheckVectorTests.Root }), project => Assert.True(File.Exists(project.Path), project.Path));
        var workers = projects.Where(row => row.Kind == "Worker").Select(row => row with { Path = fixture }).ToArray();
        var table = tree.Write("table.proj", PrepareBuild.BuildTableDocument(workers).ToString());
        // The Windows host gate ran all eight items in 5.2 s. The Codex sandbox can deny MSBuild child-node pipe connections.
        var result = ProcessRunner.Run(Environment.GetEnvironmentVariable("DOTNET_EXE") ?? "dotnet",
            ["msbuild", table, "-t:Build", "-m:6", "-nodeReuse:false", "-nologo"], tree.Root, timeoutMilliseconds: 60_000);
        Assert.True(result.ExitCode == 0, $"MSBuild exited {result.ExitCode}.\n{result.StandardOutput}{result.StandardError}");
        foreach (var key in PlcWorkerFixtures.Keys)
            Assert.Equal(Path.Combine(context.PublicApiRoot, ReleaseCommands.PlcWorkerApi(key).Directory), File.ReadAllText(Path.Combine(tree.Root, key + ".txt")).Trim());
    }

    [Theory]
    [InlineData("14")]
    [InlineData("15")]
    [InlineData("15_1")]
    [InlineData("21.2")]
    [InlineData("21_1")]
    [InlineData("V21")]
    public void ReleaseMatrixRejectsUnknownWorkerSdkKeys(string key)
        => Assert.Equal("Unsupported precise release key: " + key, Assert.Throws<ReleaseException>(() => ReleaseCommands.PlcWorkerApi(key)).Message);

    [Fact]
    public void ReleaseMatrixKeysAndSdkFoldersMatchTheWorkerCatalog()
    {
        var root = StaticCheckVectorTests.Root;
        var releases = TiaReleaseMatrix.Releases(root);
        var catalog = TiaMcp.Adapters.Contracts.TiaRelease.All;
        Assert.Equal(catalog.Select(row => row.Key), releases.Select(row => row.Key));
        foreach (var row in catalog)
        {
            Assert.Equal(row.PublicApiDirectory, TiaReleaseMatrix.Get(root, row.Key).PublicApi);
            var modules = TiaReleaseMatrix.Modules(root, row.Key);
            Assert.Equal(row.SplitAssemblies, modules.Count > 1);
            Assert.Single(modules, module => module.ApiName == row.CoreAssemblyName && module.ExpectedIdentity == row.CoreAssemblyIdentity.FullName);
            Assert.All(modules, module => Assert.Equal(
                TiaMcp.Adapters.Contracts.OpennessAssemblyNames.Sibling(row.CoreAssemblyIdentity, module.ApiName).FullName, module.ExpectedIdentity));
        }
        Assert.Equal(PlcWorkerFixtures.Keys, releases.Select(row => row.Key));
        Assert.Equal(TiaMcp.Versioning.TiaVersionCatalog.Runnable.Select(release => release.Key).Order(StringComparer.Ordinal),
            releases.Select(row => row.Key).Order(StringComparer.Ordinal));
        foreach (var release in releases)
        {
            var (directory, core) = ReleaseCommands.PlcWorkerApi(release.Key);
            Assert.Equal(directory, release.PublicApi);
            var modules = TiaReleaseMatrix.Modules(root, release.Key);
            Assert.Contains(modules, module => module.ApiName == core && module.FileName == core + ".dll");
            Assert.All(modules, module => Assert.Equal(module.ApiName + ".dll", module.FileName));
            Assert.All(modules, module => Assert.StartsWith(module.ApiName + ", Version=", module.ExpectedIdentity, StringComparison.Ordinal));
            // The supplied V21.1 SDK has no CFC, DCC or TestSuite module (ADR 0060 D4).
            Assert.Equal(release.Key switch { "21" => 13, "21.1" => 10, _ => 1 }, modules.Count);
        }
        // The single adapter project derives its key from TiaReleaseKey and takes everything else from the matrix.
        var adapterRows = TiaReleaseMatrix.Projects(root).Where(row => row.Kind == "Adapter").ToArray();
        Assert.Equal(releases.Select(row => row.Key), adapterRows.Select(row => row.Key));
        foreach (var row in adapterRows)
        {
            Assert.Equal("src/Openness/Adapters/TiaMcp.Adapter.csproj", row.Path);
            var project = XDocument.Load(Path.Combine(root, row.Path));
            Assert.Equal("$(TiaReleaseKey)", project.Descendants("AdapterReleaseKey").Single().Value);
            Assert.Empty(project.Descendants("AdapterApi"));
            // Exactly one import of the matrix, and it is the first import (before Adapter.Common.props and the SDK).
            var imports = project.Descendants("Import").Select(import => (string?)import.Attribute("Project") ?? "").ToArray();
            var matrix = Assert.Single(imports, import => import.EndsWith("eng/msbuild/TiaReleases.props", StringComparison.Ordinal));
            Assert.Equal(matrix, imports[0]);
        }
    }

    [Fact]
    public void PublicApiPropsTakesEachSdkFolderFromItsReleaseMatrixRow()
    {
        // ARCH-TAIL-1f: TiaPublicApi.props keeps no release -> SDK folder map of its own; it reads the selected TiaRelease row.
        const string props = "eng/msbuild/TiaPublicApi.props";
        Assert.DoesNotContain("_PublicAPI", File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, props)), StringComparison.Ordinal);
        using var tree = new StaticTree();
        tree.Copy(TiaReleaseMatrix.MatrixPath); tree.Copy(props);
        // A folder moved in the matrix reaches the props without any other edit; commented-out rows before the real one (and for an
        // unknown key) never match.
        var matrix = Path.Combine(tree.Root, TiaReleaseMatrix.MatrixPath);
        const string commented = "<!-- <TiaRelease Include=\"16\" PublicApi=\"Commented/V16\" /> -->\n"
            + "    <!-- <TiaRelease Include=\"13\" PublicApi=\"Commented/V13\" /> -->\n    <TiaRelease Include=\"16\"";
        File.WriteAllText(matrix, File.ReadAllText(matrix).Replace("PublicApi=\"TIA_V16_PublicAPI/V16\"", "PublicApi=\"Moved/V16 SDK\"",
            StringComparison.Ordinal).Replace("<TiaRelease Include=\"16\"", commented, StringComparison.Ordinal));
        Assert.Contains("Commented/V16", File.ReadAllText(matrix), StringComparison.Ordinal);
        var releases = TiaReleaseMatrix.Releases(tree.Root);
        Assert.Contains(releases, row => row.Key == "16" && row.PublicApi == "Moved/V16 SDK");
        var sdk = Path.Combine(tree.Root, "sdk") + Path.DirectorySeparatorChar;
        // "15x1" proves the key is matched literally (15.1 must not match it); an unknown key selects no folder.
        foreach (var key in releases.Select(row => row.Key).Append("15x1").Append("13"))
        {
            var result = ProcessRunner.Run(Environment.GetEnvironmentVariable("DOTNET_EXE") ?? "dotnet", ["msbuild", Path.Combine(tree.Root, props),
                "-nologo", "-nodeReuse:false", "-p:TiaPublicApiReleaseKey=" + key, "-p:TiaPublicApiRoot=" + sdk,
                "-getProperty:TiaConventionalPublicApiDirectory"], tree.Root, timeoutMilliseconds: 60_000);
            Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
            var row = releases.SingleOrDefault(release => release.Key == key);
            Assert.Equal(row == null ? "" : Path.GetFullPath(Path.Combine(sdk, row.PublicApi)), result.StandardOutput.Trim());
        }
        // A key without a row fails the build with a message naming the missing row, before the SDK directory check.
        foreach (var key in new[] { "15x1", "13" })
        {
            var result = ProcessRunner.Run(Environment.GetEnvironmentVariable("DOTNET_EXE") ?? "dotnet", ["msbuild", Path.Combine(tree.Root, props),
                "-nologo", "-nodeReuse:false", "-t:RequireTiaPublicApiDirectory", "-p:TiaPublicApiReleaseKey=" + key,
                "-p:TiaPublicApiRoot=" + sdk], tree.Root, timeoutMilliseconds: 60_000);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("No TiaRelease row for key '" + key + "' in eng/msbuild/TiaReleases.props.", result.StandardOutput + result.StandardError,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PrepareTraversalStepsStopAtTheFirstFailingRow()
    {
        var context = Context(StaticCheckVectorTests.Root) with { MaxParallelism = 5 };
        var traversal = Path.Combine(context.Root, TiaReleaseMatrix.TraversalPath);
        var steps = PrepareBuild.TraversalSteps(context).ToArray();
        Assert.Equal(new[] { "restore-table", "adapters", "workers" }, steps.Select(step => step.Name));
        Assert.All(steps, step => Assert.Equal(new[] { "msbuild", traversal }, step.Arguments.Take(2)));
        Assert.All(steps, step => Assert.Contains("-p:StopOnFirstFailure=true", step.Arguments));
        Assert.All(steps, step => Assert.Contains("-nodeReuse:false", step.Arguments));
        Assert.Equal(new[] { "-t:Restore", "-m:1" }, steps[0].Arguments.Where(arg => arg.StartsWith("-t:", StringComparison.Ordinal)
            || arg.StartsWith("-m:", StringComparison.Ordinal)));
        Assert.DoesNotContain("-p:ReleaseTarget=Rebuild", steps[0].Arguments);
        foreach (var (step, target) in steps.Skip(1).Zip(new[] { "-t:BuildAdapters", "-t:BuildWorkers" }))
        {
            Assert.Contains(target, step.Arguments);
            Assert.Contains("-p:ReleaseTarget=Rebuild", step.Arguments);
            Assert.Contains("-m:5", step.Arguments);
        }
    }

    [Fact]
    public void BuildSolutionsCompilesTheNineAdapterRowsWithTheSolutionProperties()
    {
        // The solution holds the adapter project once (release 21); build-solutions adds the traversal's nine adapter rows.
        string[] properties = ["-p:NuGetAudit=false", "-p:UseSharedCompilation=false", "-m:1", "-nodeReuse:false", "-p:TiaPublicApiRoot=C:/sdk"];
        var steps = ReleaseCommands.SolutionAdapterSteps(StaticCheckVectorTests.Root, properties, 6).ToArray();
        var traversal = Path.Combine(StaticCheckVectorTests.Root, TiaReleaseMatrix.TraversalPath);
        Assert.Equal(new[] { "release-adapters-restore", "release-adapters" }, steps.Select(step => step.Name));
        Assert.All(steps, step => Assert.Equal(new[] { "msbuild", traversal }, step.Arguments.Take(2)));
        Assert.All(steps, step => Assert.All(properties.Where(property => property != "-m:1"), property => Assert.Contains(property, step.Arguments)));
        string[] Switches(string[] arguments) => arguments.Where(arg => arg.StartsWith("-t:", StringComparison.Ordinal)
            || arg.StartsWith("-m:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "-t:Restore", "-m:1" }, Switches(steps[0].Arguments));
        Assert.Equal(new[] { "-t:BuildAdapters", "-m:6" }, Switches(steps[1].Arguments));
    }

    [Fact]
    public void VersionProjectsAreTheTraversalRowsInTheFormerTableOrder()
    {
        var context = Context(StaticCheckVectorTests.Root);
        // The adapter rows are the single adapter project with the nine keys in matrix order.
        var expected = PlcWorkerFixtures.Keys.SelectMany(key =>
        {
            var api = Path.Combine(context.PublicApiRoot, ReleaseCommands.PlcWorkerApi(key).Directory);
            var properties = $"TiaReleaseKey={key};SiemensEngineeringDirectory={api}";
            return new[] { new PrepareBuild.Project("Adapter", Path.Combine(context.Root, "src/Openness/Adapters/TiaMcp.Adapter.csproj"), properties),
                new PrepareBuild.Project("Worker", Path.Combine(context.Root, "src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj"), properties) };
        });
        Assert.Equal(expected, PrepareBuild.VersionProjects(context));
    }

    [Theory]
    [InlineData("dirty", "clean working tree")]
    [InlineData("branch", "requires master")]
    [InlineData("version", "Version.props")]
    [InlineData("notes", "is missing")]
    [InlineData("api", "PublicAPI 21")]
    [InlineData("python", "Decoder Python is missing")]
    public void CreateContextEnforcesEveryPrerequisite(string refusal, string message)
    {
        using var tree = ContextTree();
        if (refusal == "version") tree.Write("eng/msbuild/Version.props",
            "<Project><PropertyGroup><TiaMcpRelease>3.0.0</TiaMcpRelease></PropertyGroup></Project>");
        if (refusal == "notes") File.Delete(Path.Combine(tree.Root, PrereleaseNotes.NotesPath("4.0.0-beta.6")));
        if (refusal == "api") File.Delete(Path.Combine(tree.Root, "sdk", ReleaseCommands.PlcWorkerApi("21").Directory, "Siemens.Engineering.dll"));
        SealRepository(tree);
        if (refusal == "dirty") tree.Write("untracked.txt", "dirty");
        if (refusal == "branch")
        {
            Git(tree, ["update-ref", "refs/heads/topic", "HEAD"]);
            Git(tree, ["symbolic-ref", "HEAD", "refs/heads/topic"]);
        }
        var options = ContextOptions(tree.Root, refusal == "python" ? "missing.exe" : "python.exe");
        Assert.Contains(message, Assert.Throws<ReleaseException>(() => Prepare.CreateContext(tree.Root, options, SuccessfulProbe)).Message);
    }

    [Theory]
    [InlineData("notes", "**2026-11-02 发布。**", "**本地候选版，2026-11-02，尚未发布。**", "still says")]
    [InlineData("notes", "**2026-11-02 发布。**", "正式版。", "must open ## 中文")]
    [InlineData("notes", "**Released 2026-11-02.**", "**Released 2026-11-03.**", "two release dates")]
    [InlineData("changelog", "2026-11-02\n", "2026-11-03\n", "is dated 2026-11-03")]
    [InlineData("changelog", "2026-11-02\n", "2026-11-02\n\n[Local candidate notes](docs/releases/v4.0.0-beta.6.md#english)\n", "still says")]
    [InlineData("changelog", "2026-11-02\n", "2026-11-02\n\n[版本说明](docs/releases/v4.0.0-beta.6.md)（尚未发布）\n", "still says")]
    [InlineData("index", ".md)", ".md)（本地候选版）", "still says")]
    [InlineData("index", ".md)", ".md)（尚未发布）", "still says")]
    public void PrepareRefusesShippedTextWithoutTheReleasedStatus(string place, string text, string replacement, string reason)
    {
        using var tree = ContextTree();
        string path = place switch { "notes" => PrereleaseNotes.NotesPath("4.0.0-beta.6"), "changelog" => "CHANGELOG.md", _ => "docs/README.md" };
        var original = File.ReadAllText(Path.Combine(tree.Root, path));
        Assert.Contains(text, original, StringComparison.Ordinal);
        Prepare.RequireReleasedWording(tree.Root, "4.0.0-beta.6");
        tree.Write(path, original.Replace(text, replacement, StringComparison.Ordinal));
        SealRepository(tree);
        var options = ContextOptions(tree.Root, "python.exe");
        var error = Assert.Throws<ReleaseException>(() => Prepare.CreateContext(tree.Root, options, SuccessfulProbe));
        Assert.StartsWith(path, error.Message, StringComparison.Ordinal);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        var local = Options.Parse([.. options.Arguments(), "-BuildOnly"], Program.BooleanOptions);
        if (reason != "is dated 2026-11-03") Assert.Equal("4.0.0-beta.6", Prepare.CreateContext(tree.Root, local, SuccessfulProbe).Version);
    }

    private static string Notes(string chinese, string english) => $"# v4.5.0\n\n## 中文\n\n{chinese}\n\n### 变更\n\n{english}\n\n## English\n\n{english}\n";

    // The openings of v4.5.0 as it was first published and as it was corrected.
    private const string FirstChinese = "**本地候选版，2026-12-13，尚未发布。** 最新公开版本为 [v4.4.5](v4.4.5.md)。本版面向 TIA Portal V14 SP1 和 V21。";
    private const string FirstEnglish = "**Local candidate dated 2026-12-13, not yet released.** The latest public release is [v4.4.5](v4.4.5.md).";
    private const string Chinese = "**2026-12-14 发布。** 上一版本为 [v4.4.5](v4.4.5.md)。本版面向 TIA Portal V14 SP1 和 V21。";
    private const string English = "**Released 2026-12-14.** The previous release is [v4.4.5](v4.4.5.md).";

    [Theory]
    [InlineData(FirstChinese, FirstEnglish, "still says")]
    [InlineData(FirstChinese, English, "still says")]
    [InlineData(Chinese, FirstEnglish, "still says")]
    [InlineData("**2026-12-13 发布。**", English, "two release dates")]
    [InlineData("正式版。", English, "must open ## 中文")]
    [InlineData(Chinese, "Final release.", "must open ## English")]
    [InlineData("2026-12-14 发布。", English, "must open ## 中文")]
    [InlineData("本版于 **2026-12-14 发布。**", English, "must open ## 中文")]
    [InlineData("**2026-02-30 发布。**", "**Released 2026-02-30.**", "must open ## 中文")]
    [InlineData("**2026-12-4 发布。**", English, "must open ## 中文")]
    [InlineData(Chinese, "**Released on 2026-12-14.**", "must open ## English")]
    [InlineData(Chinese + "\n状态：`尚未发布`。", English, "still says")]
    [InlineData(Chinese + " 适用于 TIA Portal V14 SP1 至 V21 的版本尚未发布。", English, "still says")]
    [InlineData(Chinese, English + " It is not yet released for TIA Portal V21.", "still says")]
    [InlineData(Chinese, English + "\n**Not** released yet.", "still says")]
    [InlineData(Chinese, English + "\n\nThis is a local\nrelease candidate.", "still says")]
    [InlineData(Chinese + "\n\n本地**候选**包仅供核对。", English, "still says")]
    public void NotesWithoutTheReleasedStatusAreRefused(string chinese, string english, string reason)
        => Assert.Contains(reason, Assert.Throws<ReleaseException>(() => ReleasedWording.RequireNotes("notes", Notes(chinese, english))).Message,
            StringComparison.Ordinal);

    // Below the opening paragraph only the candidate phrases are refused: what a sentence is about is the author's business.
    [Theory]
    [InlineData(Chinese, English)]
    [InlineData(Chinese + "\n\nTIA Portal V22 尚未发布。", English + "\n\nUpdate 3 is not yet released.")]
    [InlineData("**2026-12-14 发布。**", "**Released 2026-12-14.**\n\n#### Acceptance boundary for unreleased changes")]
    public void NotesWithTheReleasedStatusPass(string chinese, string english)
    {
        Assert.Equal(new DateOnly(2026, 12, 14), ReleasedWording.RequireNotes("notes", Notes(chinese, english)));
        Assert.Equal(new DateOnly(2026, 12, 14), ReleasedWording.RequireNotes("notes", Notes(chinese, english).ReplaceLineEndings("\r\n")));
    }

    [Fact]
    public void TheCorrectedNotesOfVersion450Pass() => Assert.Equal(new DateOnly(2026, 12, 14),
        ReleasedWording.RequireNotes("notes", File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, PrereleaseNotes.NotesPath("4.5.0")))));

    [Fact]
    public void OlderChangelogEntriesMayKeepTheirCandidateWording()
    {
        using var tree = ContextTree();
        tree.Write("CHANGELOG.md", "## [Unreleased]\n\n尚未发布\n\n## [4.0.0-beta.6] - 2026-11-02\n\n正式说明\n\n## [4.0.0-beta.5] - 2026-11-01\n\nLocal candidate\n");
        Prepare.RequireReleasedWording(tree.Root, "4.0.0-beta.6");
    }

    [Fact]
    public void PatchContextRequiresAReachableFinalTagBeforeTheCandidate()
    {
        using var tree = ContextTree();
        const string version = "4.4.1";
        tree.Write("eng/msbuild/Version.props", "<Project><PropertyGroup><TiaMcpRelease>4.4.1</TiaMcpRelease></PropertyGroup></Project>");
        tree.Write(".claude-plugin/plugin.json", """{"version":"4.4.1"}""");
        tree.Write(".claude-plugin/marketplace.json", """{"plugins":[{"version":"4.4.1"}]}""");
        tree.Write("CHANGELOG.md", "## [4.4.1] - 2026-12-11\n");
        tree.Write("docs/README.md", "[当前版本说明](releases/v4.4.1.md)");
        tree.Write("docs/plan/plan.md", "# Roadmap 4.4.1\n");
        tree.Write(PrereleaseNotes.NotesPath(version), "# v4.4.1\n## 中文\n正式版。\n## English\nFinal release.\n");
        OpenWithStatus(tree, version, "2026-12-11");
        SealRepository(tree);
        string Child(string parent, int n)
        {
            var treeId = Git(tree, ["write-tree"]);
            var id = Git(tree, ["hash-object", "-t", "commit", "-w", "--stdin"],
                $"tree {treeId}\nparent {parent}\nauthor Fixture <fixture@example.invalid> {n} +0000\n"
                + $"committer Fixture <fixture@example.invalid> {n} +0000\n\nfixture\n");
            var path = Path.Combine(tree.Root, ".git", "objects", id[..2], id[2..]);
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            return id;
        }
        string start = Git(tree, ["rev-parse", "HEAD"]);
        string rc = Child(start, 2);
        Git(tree, ["update-ref", "refs/tags/v4.4.1-rc.1", rc]);
        string candidate = Child(rc, 3);
        Git(tree, ["update-ref", "refs/heads/release/4.4.1", candidate]);
        Git(tree, ["symbolic-ref", "HEAD", "refs/heads/release/4.4.1"]);
        Git(tree, ["update-ref", "refs/tags/v4.4.1", candidate]);
        Git(tree, ["update-ref", "refs/tags/v5.0.0", Child(start, 4)]);
        var options = Options.Parse(["-Version", version, "-Python", Path.Combine(tree.Root, "python.exe"),
            "-CompanionPython", Path.Combine(tree.Root, "python.exe"), "-NuGetConfig", Path.Combine(tree.Root, "nuget.config")], new HashSet<string>());
        Assert.Contains("previous release tag reachable from HEAD is none",
            Assert.Throws<ReleaseException>(() => Prepare.CreateContext(tree.Root, options, SuccessfulProbe)).Message);
        Assert.Null(Prepare.PreviousFinalTag(tree.Root));
        Git(tree, ["update-ref", "refs/tags/v4.4.0", start]);
        Assert.Equal("v4.4.0", Prepare.PreviousFinalTag(tree.Root));
        var context = Prepare.CreateContext(tree.Root, options, SuccessfulProbe);
        Assert.Equal("release/4.4.1", context.Branch);
        Assert.Equal(version, context.Version);
        var before = new Dictionary<string, string> { ["CHANGELOG.md"] = FileHash.Sha256(Path.Combine(tree.Root, "CHANGELOG.md")) };
        Prepare.RequireUnchanged(context, before, buildOnly: false);
        Git(tree, ["update-ref", "refs/heads/master", candidate]);
        Git(tree, ["symbolic-ref", "HEAD", "refs/heads/master"]);
        Assert.Equal(candidate, Git(tree, ["rev-parse", "HEAD"]));
        Assert.Contains("branch changed", Assert.Throws<ReleaseException>(() => Prepare.RequireUnchanged(context, before, buildOnly: false)).Message);
    }

    [Fact]
    public void CreateContextAcceptsTheSmallCleanRepository()
    {
        using var tree = ContextTree();
        SealRepository(tree);
        tree.Write("bin-build/prepared/4.0.0-beta.6/previous.zip", "previous run");
        var context = Prepare.CreateContext(tree.Root, ContextOptions(tree.Root, "python.exe"), SuccessfulProbe);
        Assert.Equal(tree.Root, context.Root);
        Assert.Equal("4.0.0-beta.6", context.Version);
    }

    [Theory]
    [InlineData(2, null, 6, 1, 360)]
    [InlineData(6, null, 6, 2, 120)]
    [InlineData(2, "-MaxParallelism=3", 3, 3, 120)]
    [InlineData(2, "-TimeoutMinutes=17", 6, 1, 17)]
    public void Check_timeout_uses_effective_test_parallelism(int processors, string? option, int builds, int tests, int minutes)
    {
        using var tree = ContextTree();
        SealRepository(tree);
        var options = ContextOptions(tree.Root, "python.exe");
        if (option != null) options = Options.Parse([.. options.Arguments(), option], Program.BooleanOptions);
        var context = Prepare.CreateContext(tree.Root, options, SuccessfulProbe, processors);
        Assert.Equal(builds, context.MaxParallelism);
        Assert.Equal(tests, context.TestParallelism);
        Assert.Equal(minutes, context.CheckTimeoutMinutes);
    }

    [Fact]
    public void RunEnvironmentIsShortExternalAndRemovedAfterEachRun()
    {
        using var tree = new StaticTree();
        var context = Context(tree.Root);
        string? firstTemp = null;
        Prepare.WithRunEnvironment(context, () => { }, environment =>
        {
            firstTemp = environment["TEMP"]!;
            Assert.Matches(@"^tmr-[a-f0-9]{8}$", Path.GetFileName(firstTemp));
            Assert.False(firstTemp.StartsWith(tree.Root, StringComparison.OrdinalIgnoreCase));
            foreach (var key in new[] { "TMP", "TMPDIR", "DOTNET_CLI_HOME" }) Assert.Equal(firstTemp, environment[key]);
            File.WriteAllText(Path.Combine(context.OutputDirectory, "old.zip"), "old");
            return 0;
        });
        Assert.False(Directory.Exists(firstTemp));
        Prepare.WithRunEnvironment(context, () => { }, environment =>
        {
            Assert.False(File.Exists(Path.Combine(context.OutputDirectory, "old.zip")));
            File.WriteAllText(Path.Combine(context.OutputDirectory, "new.zip"), "new");
            return 0;
        });
        Assert.True(File.Exists(Path.Combine(context.OutputDirectory, "new.zip")));
        Assert.Throws<ReleaseException>(() => Prepare.CreateBuildEnvironment(context, Path.Combine(tree.Root, "temp")));
        Assert.Throws<ReleaseException>(() => Prepare.RequireExternalTempRoot(tree.Root, tree.Root));
    }

    [Fact]
    public void OriginalBuildFailureSurvivesChangedTreeAndCleanup()
    {
        using var tree = new StaticTree();
        var failure = new InvalidOperationException("original build error");
        var stdout = Console.Out;
        var stderr = Console.Error;
        using var output = new StringWriter();
        using var errors = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(errors);
            var actual = Assert.Throws<InvalidOperationException>(() => Prepare.WithRunEnvironment<int>(Context(tree.Root),
                () => throw new ReleaseException("tracked file changed"), environment => throw failure));
            Assert.Same(failure, actual);
        }
        finally { Console.SetOut(stdout); Console.SetError(stderr); }
        Assert.Contains("WARNING tracked file changed", errors.ToString());
        Assert.Contains("prepare total:", output.ToString());
    }

    [Fact]
    public void PublicApiScanChecksRuntimeBeforeDeliveryFiltering()
    {
        using var tree = new StaticTree();
        tree.Write("runtime/v21/TiaMcp.FoundationHost.dll", "runtime");
        PrepareBuild.RequireNoPublicApi(tree.Root);
        tree.Write("runtime/v21/worker/Siemens.Engineering.Base.dll", "planted SDK");
        Assert.DoesNotContain("runtime/v21/worker/Siemens.Engineering.Base.dll",
            Prepare.Contents(tree.Root, [], DeliveryRules.Load(StaticCheckVectorTests.Root)).Keys);
        Assert.Contains("PublicAPI redistribution", Assert.Throws<ReleaseException>(() => PrepareBuild.RequireNoPublicApi(tree.Root)).Message);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "P6-DEVICE:safe-v4")]
    public void WorkerMetadataMustMatchItsBuildFlavor(bool fixture, string? policy)
    {
        var metadata = new Dictionary<string, string?> { ["TiaReleaseKey"] = "21" };
        if (fixture) metadata["TiaMcpPlcWorkerSdkFixture"] = "true";
        if (policy != null) metadata["TiaMcpTestPolicy"] = policy;
        PrepareBuild.RequireWorkerMetadata(metadata, "21", fixture, policy, "worker.exe");
        Assert.Throws<ReleaseException>(() => PrepareBuild.RequireWorkerMetadata(metadata, "20", fixture, policy, "worker.exe"));
        Assert.Throws<ReleaseException>(() => PrepareBuild.RequireWorkerMetadata(metadata, "21", !fixture, policy, "worker.exe"));
        Assert.Throws<ReleaseException>(() => PrepareBuild.RequireWorkerMetadata(metadata, "21", fixture, policy == null ? "P6-DEVICE:safe-v4" : null, "worker.exe"));
    }

    [Fact]
    public void StageRefusesGrowthInUndocumentedParameters()
    {
        using var tree = VersionTree();
        foreach (var path in new[] { DeliveryRules.PolicyPath, "manifest/package-manifest.json", "manifest/tools-list.json",
                     "src/Core/Logic/ModelContextProtocol/ToolProfiles.resx" }) tree.Copy(path);
        var context = Context(tree.Root);
        var roster = JsonNode.Parse(File.ReadAllText(Path.Combine(tree.Root, "manifest/tools-list.json")))!;
        int previous = (int)roster["callDiscipline"]!["parametersUndocumented"]!;
        roster["callDiscipline"]!["parametersUndocumented"] = previous + 1;
        bool matrixInvoked = false;
        Assert.Equal($"Parameters without a [Description] went up from {previous} to {previous + 1}",
            Assert.Throws<ReleaseException>(() => Prepare.Stage(context, [], catalogProducer: (exe, args, root, env) =>
            {
                File.WriteAllText(Path.Combine(root, "manifest/tools-list.json"), roster.ToJsonString());
                return new(0, "catalog", "");
            }, matrixGenerator: (toolsList, outputPath) =>
            {
                matrixInvoked = true;
                return 0;
            })).Message);
        Assert.False(matrixInvoked);
    }

    [Fact]
    public void GeneratedInventoryUsesTheUpdaterDataMemberNames()
    {
        using var tree = ManifestTree();
        var context = Context(tree.Root);
        Prepare.GenerateManifests(context);
        var source = File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, "src/Tooling/Updater/Updater.cs"));
        var record = Regex.Match(source, @"class InventoryRecord\s*\{(?<body>.*?)\n\s*\}", RegexOptions.Singleline).Groups["body"].Value;
        string Name(string property) => Regex.Match(record, "\\[DataMember\\(Name = \"([^\"]+)\"\\)\\] public [^\\r\\n]+ " + property + " \\{").Groups[1].Value;
        var filesName = Name("Files");
        var pathName = Name("Path");
        var hashName = Name("Sha256");
        Assert.Equal("files", filesName);
        Assert.Equal("path", pathName);
        Assert.Equal("sha256", hashName);
        var inventory = JsonNode.Parse(File.ReadAllText(Path.Combine(context.StageDirectory, Prepare.InventoryPath)))!;
        Assert.NotEmpty(inventory[filesName]!.AsArray());
        Assert.All(inventory[filesName]!.AsArray(), row =>
        {
            Assert.True(File.Exists(Path.Combine(context.StageDirectory, (string)row![pathName]!)));
            Assert.Equal(FileHash.Sha256(Path.Combine(context.StageDirectory, (string)row[pathName]!)), (string?)row[hashName]);
        });
    }

    private static CommandResult SuccessfulProbe(string exe, IEnumerable<string> args, string root, IDictionary<string, string?>? environment) => new(0, "dependencies available", "");

    private static Options ContextOptions(string root, string python) => Options.Parse(["-Version", "4.0.0-beta.6",
        "-Python", Path.Combine(root, python), "-CompanionPython", Path.Combine(root, "python.exe"),
        "-NuGetConfig", Path.Combine(root, "nuget.config")], new HashSet<string>());

    [Fact]
    public void Release_tag_freezes_the_changelog_and_notes_after_the_last_publication_record()
    {
        using var tree = new StaticTree();
        var old = "https://github.com/asckye/" + RepositoryChecks.FormerRepositoryName;
        const string notes = "docs/releases/v4.0.0-beta.6.md";
        tree.Write("CHANGELOG.md", $"## [Unreleased]\n{old}\n## [4.0.0-beta.6] - 2026-11-18\n{old}\n"
            + $"## [4.0.0-beta.2] - 2026-10-27\n{old}\n[Unreleased]: {old}");
        tree.Write(notes, old);
        tree.Write("manifest/publication-v4.0.0-beta.2.json", """{"release":"v4.0.0-beta.2"}""");
        SealRepository(tree);
        string[] Errors() => RepositoryChecks.RepositoryNameErrors(tree.Root, ["CHANGELOG.md", notes]).Select(e => e.Split(": ", 2)[0]).ToArray();
        // Without tags, the dated beta.6 heading freezes both its changelog entry and its release notes.
        Assert.Equal(new[] { "CHANGELOG.md:2", "CHANGELOG.md:7" }, Errors());
        Git(tree, ["update-ref", "refs/tags/v4.0.0-beta.2", "HEAD"]);
        Assert.Equal(new[] { "CHANGELOG.md:2", "CHANGELOG.md:4", "CHANGELOG.md:7", notes + ":1" }, Errors());
        Git(tree, ["update-ref", "refs/tags/v4.0.0-beta.6", "HEAD"]);
        Assert.Equal(new[] { "CHANGELOG.md:2", "CHANGELOG.md:7" }, Errors());
    }

    [Fact]
    public void TaggedNotesStayFrozenAndEditsFailTheCheckWithoutBeingOverwritten()
    {
        using var tree = new StaticTree();
        const string version = "4.0.0-rc.2";
        var path = PrereleaseNotes.NotesPath(version);
        var notes = $"# Archive\n{PrereleaseNotes.Begin}\n{PrereleaseNotes.Heading}\nOriginal checklist.\n{PrereleaseNotes.End}\n";
        tree.Write(path, notes);
        SealRepository(tree);
        Git(tree, ["update-ref", "refs/tags/v" + version, "HEAD"]);
        Assert.Equal(notes, PrereleaseNotes.Outputs(tree.Root, version)[path]);
        Assert.Null(PrereleaseNotes.CurrentError(tree.Root, version));
        var changed = notes.Replace("Original", "Changed", StringComparison.Ordinal);
        tree.Write(path, changed);
        Assert.Contains("frozen release notes", PrereleaseNotes.CurrentError(tree.Root, version));
        Assert.Throws<ReleaseException>(() => PrereleaseNotes.Outputs(tree.Root, version));
        Assert.Equal(changed, File.ReadAllText(Path.Combine(tree.Root, path)));
    }

    private static StaticTree ContextTree()
    {
        var tree = VersionTree();
        foreach (var source in new[] { PrereleaseNotes.LedgerPath, PrereleaseNotes.ChecklistPath, PrereleaseNotes.TranslationsPath,
            RealMachineStatusGenerator.Roster, RealMachineStatusGenerator.Manifest }) tree.Copy(source);
        GenerateDraft(tree, "4.0.0-beta.6");
        OpenWithStatus(tree, "4.0.0-beta.6", "2026-11-02");
        tree.Write("python.exe", "interpreter existence fixture; process probe is injected");
        tree.Write(".gitignore", "bin-build/\n");
        tree.Write("nuget.config", "<configuration><packageSources><clear /></packageSources></configuration>");
        WriteSingleModuleMatrix(tree);
        foreach (var key in PlcWorkerFixtures.Keys)
        {
            var file = tree.Write("sdk/" + ReleaseCommands.PlcWorkerApi(key).Directory + "/Siemens.Engineering.dll", "");
            File.Copy(typeof(Prepare).Assembly.Location, file, true);
        }
        return tree;
    }

    // The release matrix shape with one Siemens.Engineering module per release (the former per-folder Release.props fixture).
    private static void WriteSingleModuleMatrix(StaticTree tree)
    {
        tree.Copy(TiaReleaseMatrix.TraversalPath);
        var rows = PlcWorkerFixtures.Keys.Select(key => $"<TiaRelease Include=\"{key}\" PublicApi=\"{ReleaseCommands.PlcWorkerApi(key).Directory}\" />");
        var modules = PlcWorkerFixtures.Keys.Select(key => $"<ItemGroup Condition=\"'$(AdapterReleaseKey)' == '{key}'\">"
            + "<AdapterApi Include=\"$(SiemensEngineeringDirectory)/Siemens.Engineering.dll\" /></ItemGroup>");
        tree.Write(TiaReleaseMatrix.MatrixPath, $"<Project><PropertyGroup><TiaReleaseKeys>{string.Join(';', PlcWorkerFixtures.Keys)}</TiaReleaseKeys>"
            + $"</PropertyGroup><ItemGroup>{string.Concat(rows)}</ItemGroup>{string.Concat(modules)}</Project>");
    }

    private static string Git(StaticTree tree, string[] arguments, string? input = null)
    {
        var result = ProcessRunner.Run("git", arguments, tree.Root, standardInput: input);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return result.StandardOutput.Trim();
    }

    // A real, tiny Git repository without invoking git add/commit or touching the
    // worktree's Git metadata. Low-level objects provide its clean HEAD fixture.
    private static void SealRepository(StaticTree tree)
    {
        var files = Directory.GetFiles(tree.Root, "*", SearchOption.AllDirectories);
        Git(tree, ["init", "--quiet", "--initial-branch=master"]);
        Git(tree, ["config", "core.autocrlf", "false"]);
        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(tree.Root, file).Replace('\\', '/');
            var hash = Git(tree, ["hash-object", "-w", "--", relative]);
            Git(tree, ["update-index", "--add", "--cacheinfo", "100644," + hash + "," + relative]);
        }
        var treeId = Git(tree, ["write-tree"]);
        var commit = Git(tree, ["hash-object", "-t", "commit", "-w", "--stdin"],
            $"tree {treeId}\nauthor Fixture <fixture@example.invalid> 1 +0000\ncommitter Fixture <fixture@example.invalid> 1 +0000\n\nfixture\n");
        Git(tree, ["update-ref", "refs/heads/master", commit]);
        // Git marks loose objects read-only on Windows; this fixture owns this
        // repository and must leave it removable by StaticTree's cleanup.
        PrepareBuild.RequireOwnedTree(StaticCheckVectorTests.Root, tree.Root);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(tree.Root, ".git"), "*", SearchOption.AllDirectories))
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
    }

    private static StaticTree VersionTree()
    {
        var tree = new StaticTree();
        tree.Write("eng/msbuild/Version.props",
            "<Project><PropertyGroup><TiaMcpRelease>4.0.0</TiaMcpRelease><TiaMcpPrerelease>beta.6</TiaMcpPrerelease></PropertyGroup></Project>");
        tree.Write(".claude-plugin/plugin.json", "{\"version\":\"4.0.0-beta.6\"}");
        tree.Write(".claude-plugin/marketplace.json", "{\"plugins\":[{\"version\":\"4.0.0-beta.6\"}]}");
        tree.Write("CHANGELOG.md", "## [Unreleased]\n\n## [4.0.0-beta.6] - 2026-11-02\n\n## [3.0.0] - 2025-11-02\n");
        tree.Write("docs/README.md", "[当前版本说明](releases/v4.0.0-beta.6.md)");
        tree.Write("docs/plan/plan.md", "# Roadmap 4.0.0-beta.6\n");
        return tree;
    }

    [Theory]
    [InlineData("3.3.0", true)]
    [InlineData("4.0.0", false)]
    public void LegacyInstallersRecognizeOnlyTheLegacyFinalPackage(string version, bool recognized)
    {
        var zip = Context("fixture", version).PackageName + ".zip";
        // v3.3.0 scripts/operations/Update-Engine.ps1 uses PowerShell's case-insensitive -match.
        Assert.Equal(recognized, Regex.IsMatch(zip, @"^TIA_MCP_Delivery_v\d+\.\d+\.\d+_\d{8}\.zip$", RegexOptions.IgnoreCase));
        // v3.3.0 tools/tia-openness-studio/src/TiaOpenness.Gui/Configuration/UpdateCheck.cs
        Assert.Equal(recognized, zip.StartsWith("TIA_MCP_Delivery_", StringComparison.OrdinalIgnoreCase)
            && zip.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
    }

    private static PrepareContext Context(string root, string version = "4.0.0-beta.6") => new(root, version, Path.Combine(root, "sdk"), null,
        "python.exe", "companion.exe", Path.Combine(root, "bin-build/prepared", version), new(2026, 11, 2));

    private static StaticTree ManifestTree(string version = "4.0.0-beta.6")
    {
        var tree = VersionTree();
        tree.Copy("manifest/package-manifest.json");
        tree.Copy("manifest/tools-list.json");
        tree.Copy("src/Core/Logic/ModelContextProtocol/ToolProfiles.resx");
        var context = Context(tree.Root, version);
        tree.Write(Path.GetRelativePath(tree.Root, Path.Combine(context.StageDirectory, "manifest/tools-list.json")),
            File.ReadAllText(Path.Combine(tree.Root, "manifest/tools-list.json")));
        return tree;
    }

    [Fact]
    public void ContentsAreTheDeliverySetWithoutVerifierSymbolsOrPublicApi()
    {
        using var tree = new StaticTree();
        var rules = DeliveryRules.Load(StaticCheckVectorTests.Root);
        string[] tracked = ["README.md", "docs/guides/a.md", "src/Core/Logic/Code.cs", "AGENTS.md", "reference/schemas/standards/v1/package.schema.json",
            "docs/guides/deleted.md"];
        foreach (var name in tracked.Where(name => name != "docs/guides/deleted.md")) tree.Write(name, name);
        foreach (var name in new[]
        {
            "runtime/v16/TiaMcp.FoundationHost.dll", "runtime/v16/TiaMcp.FoundationHost.pdb", "runtime/v16/worker/Siemens.Engineering.dll", "runtime/v16/Siemens.Simatic.S7.Webserver.API.dll",
            "runtime/v16/Siemens.Collaboration.Net.dll", "runtime/verification/NativeCallWeaver.dll", "runtime/studio/TiaOpenness.exe",
            "runtime/tools/TiaMcp.Updater.exe", "bin-build/updater/TiaMcp.Updater.exe", "bin-build/updater/TiaMcp.Updater.exe.config",
            "bin-build/updater/TiaMcp.Updater.pdb", "TiaOpenness.exe", "TiaOpenness.pdb", "bin-build/other/file.dll",
            "src/Core/Logic/bin/Release/x.dll"
        }) tree.Write(name, name);

        var contents = ReleaseCommands.Contents(tree.Root, tracked, rules.Delivered);

        Assert.Equal(
        [
            "README.md", "TiaOpenness.exe", "docs/guides/a.md", "reference/schemas/standards/v1/package.schema.json", "runtime/studio/TiaOpenness.exe",
            "runtime/tools/TiaMcp.Updater.exe", "runtime/tools/TiaMcp.Updater.exe.config", "runtime/v16/Siemens.Simatic.S7.Webserver.API.dll",
            "runtime/v16/TiaMcp.FoundationHost.dll"
        ], contents.Keys);
        // The updater is the build output in bin-build/updater, never a stale copy under runtime/tools.
        Assert.Equal(Path.Combine(tree.Root, "bin-build", "updater", "TiaMcp.Updater.exe"), contents["runtime/tools/TiaMcp.Updater.exe"]);
        Assert.All(contents.Keys, name => Assert.True(rules.Delivered(name)));
        Assert.True(ReleaseCommands.Excluded("runtime/verification/Mono.Cecil.dll"));
        Assert.True(ReleaseCommands.Excluded("runtime/studio/TiaOpenness.PDB"));
        Assert.True(ReleaseCommands.Excluded("runtime/v21/worker/Siemens.Engineering.Base.dll"));
        Assert.True(ReleaseCommands.Excluded("runtime/v21.1/worker/Siemens.Engineering.Base.dll"));
        Assert.False(ReleaseCommands.Excluded("runtime/v21.1/worker/TiaMcp.PlcWorker.21.1.exe"));
        // The package requires the same V21.1 runtime files as V21.
        string delivery = File.ReadAllText(Path.Combine(Repository.FindRoot(AppContext.BaseDirectory), "content/scripts/operations/delivery-files.json"));
        var required = JsonNode.Parse(delivery)!["requiredFiles"]!.AsArray().Select(path => (string)path!).ToArray();
        Assert.NotEmpty(required.Where(path => path.StartsWith("runtime/v21.1/", StringComparison.Ordinal)));
        Assert.Equal(required.Where(path => path.StartsWith("runtime/v21/", StringComparison.Ordinal))
            .Select(path => path.Replace("/v21/", "/v21.1/").Replace(".21.", ".21.1.")), required
                .Where(path => path.StartsWith("runtime/v21.1/", StringComparison.Ordinal)));
        Assert.DoesNotContain(required, path => path.Contains("Siemens.Engineering", StringComparison.OrdinalIgnoreCase));
        Assert.False(ReleaseCommands.Excluded("runtime/v21/worker/TiaMcp.Siemens.Helpers.dll"));
        // The redistributable Webserver API the hosts load and the Siemens licence texts ship as in a release.
        Assert.False(ReleaseCommands.Excluded("runtime/v21/Siemens.Simatic.S7.Webserver.API.dll"));
        Assert.False(ReleaseCommands.Excluded("docs/licenses/Siemens.Collaboration.Net.md"));
        Assert.False(rules.Delivered("runtime/v16/Siemens.Collaboration.Net.dll"));
    }

    [Fact]
    public void RequiredPathsIncludeTheBinariesThatTheNoBinariesValidationSkips()
    {
        var root = StaticCheckVectorTests.Root;
        var paths = ReleaseCommands.RequiredPaths(root, DeliveryRules.Load(root));
        foreach (var path in new[] { "TiaOpenness.exe", "runtime", "runtime/v21/TiaMcp.FoundationHost.exe", "runtime/tools/TiaMcp.Updater.exe", "runtime/tools/TiaMcp.Updater.exe.config", "runtime/tools/TiaMcp.WriteGuard.exe", "manifest/multi-version-build.json", "templates" })
            Assert.Contains(path, paths);
        Assert.DoesNotContain("manifest/release-build.json", paths);
    }

    [Fact]
    public void TestPolicyAssembliesAreRejected()
    {
        using var tree = new StaticTree();
        tree.Write("runtime/v16/Clean.dll", "MZ ordinary assembly");
        Assert.Empty(ReleaseCommands.TestPolicyAssemblyErrors(tree.Root));
        tree.Write("runtime/v16/worker/Policy.dll", "MZ TiaMcpTestPolicy P6-DEVICE:safe-v4");
        Assert.Single(ReleaseCommands.TestPolicyAssemblyErrors(tree.Root), error => error.EndsWith("Policy.dll", StringComparison.Ordinal));
    }
}
