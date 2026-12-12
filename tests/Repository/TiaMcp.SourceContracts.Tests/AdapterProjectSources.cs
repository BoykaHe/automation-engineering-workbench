using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-4E-2: one parameterised adapter project replaces the eight version projects.
public sealed class AdapterProjectSources
{
    private const string Project = "src/Openness/Adapters/TiaMcp.Adapter.csproj";
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);

    [Fact]
    public void The_single_adapter_project_is_the_only_adapter_project()
    {
        var adapters = Path.Combine(Root, "src", "Openness", "Adapters");
        Assert.Empty(Directory.EnumerateDirectories(adapters, "V*"));
        var projects = Directory.EnumerateFiles(adapters, "*.csproj", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)).ToArray();
        Assert.Equal(new[] { Project }, projects);
    }

    [Fact]
    public void Every_traversal_adapter_row_names_the_single_project_once_per_release()
    {
        var keys = XDocument.Load(Path.Combine(Root, "eng/msbuild/TiaReleases.props")).Descendants("TiaRelease")
            .Select(row => (string)row.Attribute("Include")!).ToArray();
        Assert.Equal(8, keys.Length);
        var rows = XDocument.Load(Path.Combine(Root, "eng/msbuild/TiaReleases.proj")).Descendants("TiaReleaseProject")
            .Where(row => (string?)row.Attribute("Kind") == "Adapter").ToArray();
        Assert.All(rows, row => Assert.Equal("$(_TiaReleaseRoot)" + Project, (string?)row.Attribute("Include")));
        Assert.Equal(keys, rows.Select(row => (string)row.Attribute("TiaReleaseKey")!));
    }

    [Fact]
    public void Without_properties_the_adapter_project_is_release_21()
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, WorkingDirectory = Root };
        foreach (var argument in new[] { "msbuild", Path.Combine(Root, Project), "-nologo", "-nodeReuse:false",
            "-getProperty:AssemblyName", "-getProperty:AdapterReleaseKey", "-getProperty:TiaReleaseKey" }) start.ArgumentList.Add(argument);
        var process = ProcessDeadline.Capture(start, 120000);
        Assert.True(process.ExitCode == 0, Project + " evaluation failed: " + process.StandardError);
        var properties = JsonNode.Parse(process.StandardOutput)!["Properties"]!;
        // The InternalsVisibleTo identity in src/Openness/Adapters.Contracts/AssemblyInfo.cs.
        Assert.Equal("TiaMcp.Adapter.21", (string?)properties["AssemblyName"]);
        Assert.Equal("21", (string?)properties["AdapterReleaseKey"]);
        Assert.Equal("21", (string?)properties["TiaReleaseKey"]);
    }

    // ARCH-TAIL-1g: the adapter skips Directory.Build.props, so it imports the repository analyzers itself; merge-check and prepare
    // then collect its analyzer reports like every other product project's.
    [Theory]
    [InlineData("14sp1")]
    [InlineData("21")]
    public void The_adapter_project_runs_the_repository_analyzers(string key)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, WorkingDirectory = Root };
        foreach (var argument in new[] { "msbuild", Path.Combine(Root, Project), "-nologo", "-nodeReuse:false", "-p:TiaReleaseKey=" + key,
            "-getProperty:TiaMcpCodeAnalysisImported", "-getProperty:EnableNETAnalyzers", "-getProperty:EnforceCodeStyleInBuild",
            "-getProperty:TiaSecurityAnalysisProfile" }) start.ArgumentList.Add(argument);
        var process = ProcessDeadline.Capture(start, 120000);
        Assert.True(process.ExitCode == 0, Project + " evaluation failed: " + process.StandardError);
        var properties = JsonNode.Parse(process.StandardOutput)!["Properties"]!;
        Assert.Equal("true", (string?)properties["TiaMcpCodeAnalysisImported"]);
        Assert.Equal("true", (string?)properties["EnableNETAnalyzers"]);
        Assert.Equal("true", (string?)properties["EnforceCodeStyleInBuild"]);
        Assert.Equal("merge", (string?)properties["TiaSecurityAnalysisProfile"]);
    }

    // ARCH-4E-3: the shared-native relay files are folded into the adapter's one source list, grouped by domain (Q9: explicit files).
    private const string Sources = "src/Openness/Adapters/build/Adapter.Sources.props";

    private static string Relative(XElement item) =>
        ((string)item.Attribute("Include")!).Replace("$(AdapterSourceRoot)/", "", StringComparison.Ordinal);

    [Fact]
    public void Shared_native_is_folded_into_the_adapter_sources()
    {
        Assert.False(Directory.Exists(Path.Combine(Root, "src/Core/Shared/shared-native")));
        var props = XDocument.Load(Path.Combine(Root, Sources));
        Assert.Empty(props.Descendants("Import"));
        Assert.Empty(props.Descendants("TiaSharedNativePrimitive"));
    }

    [Fact]
    public void Adapter_sources_sit_in_the_group_labelled_with_their_domain()
    {
        var groups = XDocument.Load(Path.Combine(Root, Sources)).Root!.Elements("ItemGroup")
            .Where(group => group.Elements("AdapterSource").Any()).ToArray();
        Assert.All(groups, group => Assert.False(string.IsNullOrEmpty((string?)group.Attribute("Label"))));
        var labels = groups.Select(group => (string)group.Attribute("Label")!).ToArray();
        Assert.Equal(labels.Length, labels.Distinct(StringComparer.Ordinal).Count());
        var domains = Directory.EnumerateDirectories(Path.Combine(Root, "src/Openness/Adapters/Native")).Select(path => Path.GetFileName(path))
            .Order(StringComparer.Ordinal).ToArray();
        // One group per Native domain folder; the other groups (Policy, Session, other roots) never take a domain name.
        Assert.Equal(domains, labels.Where(domains.Contains).Order(StringComparer.Ordinal));
        foreach (var group in groups)
        {
            string label = (string)group.Attribute("Label")!;
            foreach (var item in group.Elements("AdapterSource"))
            {
                var parts = Relative(item).Split('/');
                if (parts is ["Openness", "Adapters", "Native", _, ..]) Assert.Equal(parts[3], label);
                else Assert.DoesNotContain(label, domains);
            }
        }
    }

    [Fact]
    public void Adapter_sources_name_files_never_patterns()
    {
        // Item includes and import paths alike: the shared-native import was a *.props pattern.
        var includes = XDocument.Load(Path.Combine(Root, Sources)).Descendants()
            .SelectMany(item => new[] { (string?)item.Attribute("Include"), (string?)item.Attribute("Project") }).OfType<string>().ToArray();
        Assert.NotEmpty(includes);
        Assert.All(includes, include => Assert.True(include.IndexOfAny(new[] { '*', '?' }) < 0, include));
    }

    // The same rule for every repository file the adapter project evaluates: the import chain is followed from the project file
    // (SDK imports excepted), so a glob or folder import added to any of them, or a new repository import, is caught.
    [Fact]
    public void Every_repository_file_the_adapter_project_evaluates_names_files_never_patterns()
    {
        var files = AdapterImportChain(Path.Combine(Root, Project));
        foreach (var name in new[] { Project, "src/Openness/Adapters/build/Adapter.Common.props", "src/Openness/Adapters/build/Adapter.Common.targets",
            Sources })
            Assert.Contains(Path.GetFullPath(Path.Combine(Root, name)), files);
        foreach (var file in files)
        {
            var directory = Path.GetDirectoryName(file)!;
            foreach (var element in XDocument.Load(file).Descendants())
                foreach (var value in new[] { (string?)element.Attribute("Include"), (string?)element.Attribute("Project") }.OfType<string>())
                {
                    string where = Path.GetRelativePath(Root, file) + ": " + value;
                    Assert.True(value.IndexOfAny(new[] { '*', '?' }) < 0, where);
                    Assert.False(value.EndsWith('/') || value.EndsWith('\\'), where);
                    string? path = Resolve(value, directory);
                    Assert.False(path != null && Directory.Exists(path), where);
                }
        }
    }

    private static string? Resolve(string value, string directory)
    {
        if (value.StartsWith("$(MSBuildThisFileDirectory)", StringComparison.Ordinal))
            return Path.GetFullPath(Path.Combine(directory, value["$(MSBuildThisFileDirectory)".Length..]));
        if (value.StartsWith("$(AdapterSourceRoot)/", StringComparison.Ordinal))
            return Path.GetFullPath(Path.Combine(Root, "src", value["$(AdapterSourceRoot)/".Length..]));
        return value.Contains("$(", StringComparison.Ordinal) || value.Contains("@(", StringComparison.Ordinal)
            || value.Contains("%(", StringComparison.Ordinal) ? null : Path.GetFullPath(Path.Combine(directory, value));
    }

    private static HashSet<string> AdapterImportChain(string project)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(project));
        while (pending.Count > 0)
        {
            string file = pending.Pop();
            if (!seen.Add(file)) continue;
            foreach (var import in XDocument.Load(file).Descendants("Import").Where(import => import.Attribute("Sdk") == null))
            {
                string value = (string)import.Attribute("Project")!;
                string? path = Resolve(value, Path.GetDirectoryName(file)!);
                // Every repository import must resolve to one existing file; an unresolvable path could hide a pattern.
                Assert.True(path != null && File.Exists(path), Path.GetRelativePath(Root, file) + " imports " + value);
                pending.Push(path!);
            }
        }
        return seen;
    }

    [Fact]
    public void Every_native_and_policy_source_is_listed_exactly_once()
    {
        var listed = XDocument.Load(Path.Combine(Root, Sources)).Descendants("AdapterSource").Select(Relative).ToArray();
        foreach (var folder in new[] { "Native", "Policy" })
            foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "src/Openness/Adapters", folder), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(Path.Combine(Root, "src"), path).Replace('\\', '/');
                Assert.True(listed.Count(item => item == relative) == 1, relative);
            }
    }
}
