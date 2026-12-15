using System.Text.Json;
using System.Xml.Linq;

namespace TiaMcp.ReleaseTool;

internal static class VulnerablePackages
{
    internal const string Source = "https://api.nuget.org/v3/index.json";

    internal static List<ReviewFinding> Parse(string json, string root, string[]? expected = null)
    {
        // .NET 10 can print restore progress before its machine-readable report.
        if (!json.TrimStart().StartsWith('{') && json.IndexOf("\n{", StringComparison.Ordinal) is var start && start >= 0)
            json = json[(start + 1)..];
        using var document = JsonDocument.Parse(json);
        var report = document.RootElement;
        if (report.TryGetProperty("problems", out var problems) && problems.EnumerateArray().Any(problem =>
                problem.GetProperty("level").GetString() == "error") ||
            !report.TryGetProperty("sources", out var sources) || !sources.EnumerateArray().Any(source => source.GetString() == Source) ||
            !report.TryGetProperty("version", out var version) || version.GetInt32() != 1 ||
            !report.TryGetProperty("projects", out var projects) || projects.GetArrayLength() == 0)
            throw new ReleaseException("Incomplete NuGet vulnerability report");
        var rows = new List<ReviewFinding>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects.EnumerateArray())
        {
            if (project.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0)
                throw new ReleaseException("NuGet project scan failed");
            string path = project.GetProperty("path").GetString()!;
            if (string.IsNullOrWhiteSpace(path)) throw new ReleaseException("NuGet project path missing");
            path = Path.GetRelativePath(root, Path.GetFullPath(path.Replace('\\', '/'), Path.GetFullPath(root))).Replace('\\', '/');
            paths.Add(path);
            // A clean project has only its path, with no frameworks property.
            if (!project.TryGetProperty("frameworks", out var frameworks)) continue;
            foreach (var framework in frameworks.EnumerateArray())
            foreach (var kind in new[] { "topLevelPackages", "transitivePackages" })
            {
                if (!framework.TryGetProperty(kind, out var packages)) continue;
                foreach (var package in packages.EnumerateArray())
                {
                    if (!package.TryGetProperty("vulnerabilities", out var vulnerabilities)) continue;
                    foreach (var vulnerability in vulnerabilities.EnumerateArray())
                    {
                        string severity = vulnerability.GetProperty("severity").GetString()!;
                        if (!new[] { "Low", "Moderate", "High", "Critical" }.Contains(severity, StringComparer.OrdinalIgnoreCase))
                            throw new ReleaseException("Unknown NuGet advisory severity: " + severity);
                        string advisory = vulnerability.GetProperty("advisoryurl").GetString()!;
                        string identity = package.GetProperty("id").GetString() + "@" + package.GetProperty("resolvedVersion").GetString();
                        rows.Add(new(path, "vulnerability-" + severity.ToLowerInvariant(),
                            framework.GetProperty("framework").GetString() + ":" + identity + ":" + advisory,
                            severity + " " + identity + " " + advisory));
                    }
                }
            }
        }
        var missing = expected?.Where(path => !paths.Contains(path)).ToArray();
        if (missing is { Length: > 0 }) throw new ReleaseException("Incomplete NuGet report, missing " + string.Join(", ", missing));
        return rows.Distinct().ToList();
    }

    internal static List<ReviewFinding> Blocking(IEnumerable<ReviewFinding> rows) =>
        rows.Where(row => row.Kind is "vulnerability-high" or "vulnerability-critical").ToList();

    internal sealed record Batch(string Target, string? ReleaseKey, string[] Projects);

    private static IEnumerable<string> OwnedProjects(string root)
    {
        string git = Path.Combine(root, ".git");
        if (!File.Exists(git) && !Directory.Exists(git))
            return Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));
        var files = ReviewChangeSet.Git("git", ["ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", "*.csproj"], root);
        ProcessRunner.RequireSuccess(files, "Find projects for the NuGet scan");
        return files.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static Batch[] Plan(string root)
    {
        const string solution = "TiaPortalOpenness.slnx";
        var projects = XDocument.Load(Path.Combine(root, solution)).Descendants("Project")
            .Select(project => ((string?)project.Attribute("Path") ?? "").Replace('\\', '/')).ToArray();
        var rows = TiaReleaseMatrix.Projects(root);
        var keys = TiaReleaseMatrix.Releases(root).Select(release => release.Key).ToArray();
        foreach (string kind in new[] { "Adapter", "Worker" })
        {
            var selected = rows.Where(row => row.Kind == kind).ToArray();
            if (selected.Select(row => row.Path).Distinct().Count() != 1 || !selected.Select(row => row.Key).SequenceEqual(keys))
                throw new ReleaseException("Incomplete NuGet scan matrix for " + kind);
        }
        string worker = rows.First(row => row.Kind == "Worker").Path;
        string adapter = rows.First(row => row.Kind == "Adapter").Path;
        if (!projects.Contains(adapter) || projects.Contains(worker) || rows.Count != 2 * keys.Length)
            throw new ReleaseException("Expected the adapter in the solution and the worker in the release traversal");
        var owned = OwnedProjects(root).Where(path => !path.StartsWith("content/reference/siemens-code-snippets/", StringComparison.Ordinal));
        var missing = owned.Except(projects.Append(worker)).ToArray();
        if (missing.Length > 0) throw new ReleaseException("Projects missing from the NuGet scan: " + string.Join(", ", missing));
        return [new(solution, null, projects), .. rows.Select(row => new Batch(row.Path, row.Key, [row.Path]))];
    }

    internal static CommandResult Check(string root,
        Func<string[], string, IDictionary<string, string?>, CommandResult> run, string? output = null)
    {
        Batch[] batches;
        try { batches = Plan(root); }
        catch (Exception ex) when (ex is ReleaseException or IOException or System.ComponentModel.Win32Exception
            or UnauthorizedAccessException or System.Xml.XmlException or InvalidOperationException)
        { return Result("not run: " + ex.Message, [], [ex.Message], 2, output, []); }
        return CheckBatches(root, batches, run, output);
    }

    internal static CommandResult CheckBatches(string root, Batch[] batches,
        Func<string[], string, IDictionary<string, string?>, CommandResult> run, string? output = null)
    {
        var coverage = new List<Batch>();
        var findings = new HashSet<ReviewFinding>();
        var errors = new List<string>();
        foreach (var batch in batches)
        {
            // The adapter and worker derive separate artifacts/obj/<project>.<key> folders from the release key.
            var environment = new Dictionary<string, string?>
            {
                ["RestoreConfigFile"] = null, ["TIA_MCP_OFFLINE_NUGET_CONFIG"] = null,
                ["NuGetAudit"] = null, ["DOTNET_CLI_UI_LANGUAGE"] = "en-US",
                ["TiaReleaseKey"] = batch.ReleaseKey, ["AdapterReleaseKey"] = batch.ReleaseKey,
                ["UseReferenceAssemblyPackage"] = "true", ["TargetFramework"] = null, ["TargetFrameworks"] = null,
                ["ArtifactsProjectName"] = null, ["BaseIntermediateOutputPath"] = null, ["MSBuildProjectExtensionsPath"] = null
            };
            try
            {
                var result = run(["list", batch.Target, "package", "--vulnerable", "--include-transitive",
                    "--format", "json", "--output-version", "1", "--source", Source], root, environment);
                if (result.ExitCode != 0) throw new ReleaseException(FirstError(result.StandardOutput + "\n" + result.StandardError));
                findings.UnionWith(Parse(result.StandardOutput, root, batch.Projects));
                coverage.Add(batch);
            }
            catch (Exception ex) when (ex is ReleaseException or IOException or System.ComponentModel.Win32Exception
                or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
            {
                errors.Add(ex.Message + " (" + batch.Target + (batch.ReleaseKey == null ? "" : " " + batch.ReleaseKey) + ")");
            }
        }
        if (errors.Count != 0) return Result("not run: " + FirstError(errors[0]), findings, errors.ToArray(), 2, output, coverage);
        var unapproved = CheckChangeApprovals.Unapproved(Blocking(findings), CheckChangeApprovals.Load(root));
        return Result(unapproved.Length == 0 ? "passed" : "failed", findings,
            unapproved.Select(row => row.Path + ": " + row.Message).ToArray(), unapproved.Length == 0 ? 0 : 1, output, coverage);
    }

    private static string FirstError(string text)
    {
        try
        {
            int start = text.IndexOf('{');
            if (start >= 0)
            {
                using var document = JsonDocument.Parse(text[start..]);
                if (document.RootElement.TryGetProperty("problems", out var problems))
                    foreach (var problem in problems.EnumerateArray())
                        if (problem.GetProperty("level").GetString() == "error") return problem.GetProperty("text").GetString()!;
            }
        }
        catch (JsonException) { /* swallow(parse-fallback): Non-JSON failures still report their first error line. */ }
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return lines.FirstOrDefault(line => line.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? lines.FirstOrDefault() ?? "NuGet scan failed";
    }

    private static CommandResult Result(string status, IEnumerable<ReviewFinding> findings, string[] errors, int exitCode, string? output,
        IReadOnlyList<Batch> coverage)
    {
        var rows = findings.ToArray();
        if (output != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, JsonSerializer.Serialize(new { status, utc = DateTimeOffset.UtcNow, source = Source, findings = rows, errors, coverage },
                CheckChangeApprovals.Json) + "\n");
        }
        return new(exitCode, $"check-vulnerable-packages: {status}; {rows.Length} advisories, {Blocking(rows).Count} High/Critical\n",
            string.Join('\n', errors));
    }

    internal static int Run(string root, Options options, string dotnet)
    {
        var result = Check(root, (arguments, cwd, environment) =>
            ProcessRunner.Run(dotnet, arguments, cwd, environment, timeoutMilliseconds: 300_000), options.Get("Output"));
        Console.Write(result.StandardOutput); Console.Error.Write(result.StandardError);
        return result.ExitCode;
    }
}
