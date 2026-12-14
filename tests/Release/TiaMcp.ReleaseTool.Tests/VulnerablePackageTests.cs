using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

[Trait("Category", "StaticChecks")]
public sealed class VulnerablePackageTests
{
    private const string Solution = "TiaPortalOpenness.slnx";
    private const string Adapter = "src/Openness/Adapters/TiaMcp.Adapter.csproj";
    private const string Worker = "src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj";
    private const string Extra = "src/Channels/Simulation.csproj";
    private const string Output = "scan.json";

    [Fact]
    public void SolutionAndReleaseTraversalCoverEveryRepositoryProject()
    {
        string root = StaticCheckVectorTests.Root;
        var solution = XDocument.Load(Path.Combine(root, Solution));
        var projects = solution.Descendants("Project").Select(p => (string)p.Attribute("Path")!).ToArray();
        var owned = Repository.GitFiles(root, "*.csproj")
            .Where(path => !path.StartsWith("content/reference/siemens-code-snippets/", StringComparison.Ordinal));
        Assert.Equal(owned.Order(StringComparer.Ordinal), projects.Append(Worker).Order(StringComparer.Ordinal));
        var files = solution.Descendants("File").Select(f => (string)f.Attribute("Path")!).ToArray();
        Assert.Contains(Worker, files);
        Assert.Contains(TiaReleaseMatrix.TraversalPath, files);
        Assert.Contains(Adapter, projects);
        var filter = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "eng/TiaPortalOpenness.Offline.slnf")))!;
        Assert.All(filter["solution"]!["projects"]!.AsArray(), item => Assert.Contains((string)item!, projects));
        Assert.DoesNotContain(solution.Descendants("Folder"), folder => (string?)folder.Attribute("Name") is "/Engine/" or "/PlcAdapters/");
    }

    private static void Inventory(StaticTree tree)
    {
        tree.Copy(TiaReleaseMatrix.MatrixPath);
        tree.Copy(TiaReleaseMatrix.TraversalPath);
        tree.Write(CheckChangeApprovals.RelativePath, """{"format":2,"tasks":[]}""");
        foreach (string path in new[] { Adapter, Worker, Extra }) tree.Write(path, "<Project />");
        tree.Write(Solution, $"""
            <Solution><Folder Name="/Openness/">
              <Project Path="{Adapter}" /><Project Path="{Extra}" />
              <File Path="{Worker}" /><File Path="{TiaReleaseMatrix.TraversalPath}" />
            </Folder></Solution>
            """);
    }

    private static string Report(params object[] projects) =>
        JsonSerializer.Serialize(new { version = 1, sources = new[] { VulnerablePackages.Source }, projects });

    private static object High(string path) => new {
        path, frameworks = new[] { new { framework = "net48", transitivePackages = new[] {
            new { id = "Indirect", resolvedVersion = "2.0", vulnerabilities = new[] {
                new { severity = "High", advisoryurl = "https://example.test/high" } } }
        } } }
    };

    private static CommandResult Clean(string target, string root) => new(0, target == Solution
        ? Report(new { path = Adapter }, new { path = Path.Combine(root, Extra) })
        : Report(new { path = target.Replace('/', '\\') }), "");

    [Fact]
    public void FullScanChecksAllReleaseRowsAndAcceptsCleanProjectsWithoutFrameworks()
    {
        using var tree = new StaticTree();
        Inventory(tree);
        var expected = TiaReleaseMatrix.Projects(tree.Root);
        var calls = new List<(string, string?)>();
        CommandResult Run(string[] args, string root, IDictionary<string, string?> env)
        {
            Assert.Equal(tree.Root, root);
            Assert.Equal(new[] { "list", args[1], "package", "--vulnerable", "--include-transitive", "--format", "json",
                "--output-version", "1", "--source", VulnerablePackages.Source }, args);
            Assert.Null(env["RestoreConfigFile"]);
            Assert.Null(env["TIA_MCP_OFFLINE_NUGET_CONFIG"]);
            Assert.Null(env["NuGetAudit"]);
            Assert.Equal("en-US", env["DOTNET_CLI_UI_LANGUAGE"]);
            var key = env["TiaReleaseKey"];
            Assert.Equal(key, env["AdapterReleaseKey"]);
            Assert.Equal("true", env["UseReferenceAssemblyPackage"]);
            Assert.Null(env["TargetFramework"]);
            Assert.Null(env["ArtifactsProjectName"]);
            Assert.Null(env["MSBuildProjectExtensionsPath"]);
            calls.Add((args[1], key));
            return Clean(args[1], root);
        }
        string output = Path.Combine(tree.Root, Output);
        Assert.Equal(0, VulnerablePackages.Check(tree.Root, Run, output).ExitCode);
        Assert.Equal(expected.Select(row => (row.Path, (string?)row.Key)).Prepend((Solution, null)), calls);
        Assert.Equal(8, calls.Count(c => c.Item1 == Worker));
        Assert.Equal(8, calls.Count(c => c.Item1 == Adapter));
        var coverage = JsonNode.Parse(File.ReadAllText(output))!["coverage"]!.AsArray();
        Assert.Equal(calls, coverage.Select(b => ((string)b!["target"]!, (string?)b["releaseKey"])));
        Assert.Equal(new[] { Adapter, Extra }, coverage[0]!["projects"]!.AsArray().Select(p => (string)p!));
        Assert.All(coverage.Skip(1), b => Assert.Equal((string?)b!["target"], (string?)Assert.Single(b["projects"]!.AsArray())));
    }

    [Theory]
    [InlineData("omitted"), InlineData("invalid"), InlineData("empty"), InlineData("failed")]
    public void EveryBatchMustReturnItsOwnCompleteReport(string fault)
    {
        using var tree = new StaticTree();
        Inventory(tree);
        int count = TiaReleaseMatrix.Projects(tree.Root).Count + 1;
        for (int invalid = 0; invalid < count; invalid++)
        {
            int calls = 0;
            CommandResult Run(string[] args, string root, IDictionary<string, string?> env)
            {
                if (calls++ != invalid) return Clean(args[1], root);
                return fault switch {
                    "failed" => new(1, "error: restore failed", ""),
                    "invalid" => new(0, "{broken", ""),
                    "empty" => new(0, Report(), ""),
                    _ => new(0, Report(new { path = args[1] == Adapter ? Worker : Adapter }), "")
                };
            }
            var result = VulnerablePackages.Check(tree.Root, Run);
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("not run:", result.StandardOutput);
            Assert.True(calls > invalid);
        }
    }

    [Theory]
    [InlineData("new"), InlineData("missing"), InlineData("partial")]
    public void MissingProjectsOrIncompleteReleaseTraversalAreNotScanned(string issue)
    {
        using var tree = new StaticTree();
        Inventory(tree);
        if (issue == "new") tree.Write("tests/NewProject.csproj", "<Project />");
        else if (issue == "missing") File.Delete(Path.Combine(tree.Root, TiaReleaseMatrix.TraversalPath));
        else
        {
            string path = Path.Combine(tree.Root, TiaReleaseMatrix.TraversalPath);
            var rows = XDocument.Load(path);
            rows.Descendants("TiaReleaseProject").Last().Remove();
            rows.Save(path);
        }
        var result = VulnerablePackages.Check(tree.Root, (args, root, _) => Clean(args[1], root));
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("not run:", result.StandardOutput);
    }

    [Fact]
    public void PrepareRequiresEveryBatchUnlessBuildOnly()
    {
        using var tree = new StaticTree();
        Inventory(tree);
        int count = TiaReleaseMatrix.Projects(tree.Root).Count + 1;
        int omitted = -1, calls = 0;
        CommandResult Run(string[] args, string root, IDictionary<string, string?> env) =>
            calls++ == omitted ? new(0, Report(new { path = "other.csproj" }), "") : Clean(args[1], root);
        void PrepareScan(params string[] flags) =>
            Prepare.RequireVulnerabilityScan(tree.Root, Options.Parse(flags, Program.BooleanOptions), tree.Root, Run);

        PrepareScan("-BuildOnly");
        Assert.Equal(0, calls);
        PrepareScan();
        Assert.Equal(count, calls);
        for (omitted = 0; omitted < count; omitted++)
        {
            calls = 0;
            var error = Assert.Throws<ReleaseException>(() => PrepareScan());
            Assert.Equal(2, error.ExitCode);
            Assert.Contains("not run:", error.Message);
            Assert.Equal(count, calls);
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(tree.Root, "vulnerable-packages.json")))!;
            Assert.Equal(count - 1, report["coverage"]!.AsArray().Count);
        }
    }

    [Fact]
    public void FinalWorkerAdvisoryBlocksAndOnlyExactApprovalPermitsTheDeduplicatedFinding()
    {
        using var tree = new StaticTree();
        Inventory(tree);
        string output = Path.Combine(tree.Root, Output);
        bool duplicate = false;
        CommandResult Run(string[] args, string root, IDictionary<string, string?> env) =>
            args[1] == Worker && (duplicate || env["TiaReleaseKey"] == "21") ? new(0, Report(High(Worker)), "") : Clean(args[1], root);
        Assert.Equal(1, VulnerablePackages.Check(tree.Root, Run, output).ExitCode);
        var finding = Assert.Single(VulnerablePackages.Parse(Report(High(Worker)), tree.Root));
        CheckChangeApprovals.Record(tree.Root, "REVIEW-1", "2026-11-02", "REVIEW-1 test exception", [finding with { Path = Adapter }], null);
        Assert.Equal(1, VulnerablePackages.Check(tree.Root, Run, output).ExitCode);
        CheckChangeApprovals.Record(tree.Root, "REVIEW-2", "2026-11-02", "REVIEW-2 test exception", [finding], null);
        duplicate = true;
        Assert.Equal(0, VulnerablePackages.Check(tree.Root, Run, output).ExitCode);
        Assert.Single(JsonNode.Parse(File.ReadAllText(output))!["findings"]!.AsArray());
    }
}
