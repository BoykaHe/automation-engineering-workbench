using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

// Two builds of one project with different global properties are two MSBuild instances: a parallel traversal compiles both at once,
// and both write the same obj folder (the assembly and analyzer-warnings.sarif).
public sealed class BuildGraphTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheGateTraversalCompilesEachObjFolderWithOnePropertySet(bool wide)
    {
        var root = StaticCheckVectorTests.Root;
        var catalog = DotnetSuites.LoadCatalog(Path.Combine(root, "tests/test-suites.json"), root);
        var plan = MergeCheck.Select([Sbom.NoticesPath], wide, catalog, new Dictionary<string, HashSet<string>>(), (_, _) => false, [],
            "dotnet", "python", "sdk", "output");
        Assert.Equal(wide, plan.Wide);
        var output = Path.Combine(root, "bin-build", "build-graph-probe");
        var projects = MergeCheck.TraversalProjects(root, plan, catalog, MergeCheck.VariantOutputs(plan, output));
        Assert.Equal(wide, projects.Any(project => project.Properties?.Contains("EngineRelease=", StringComparison.Ordinal) == true));
        var builds = Evaluate(root, projects);
        // Every traversal project and its references were evaluated.
        Assert.Superset(projects.Select(project => Path.GetFullPath(project.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase),
            builds.Select(build => build.Project).ToHashSet(StringComparer.OrdinalIgnoreCase));
        Assert.Contains(builds, build => build.Project.EndsWith("TiaMcp.Core.Security.csproj", StringComparison.OrdinalIgnoreCase));
        var conflicts = Conflicts(builds);
        Assert.True(conflicts.Length == 0, string.Join("\n", conflicts));
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("UseAppHost=true", 0)]
    public void AReferenceWithOtherPropertiesThanTheTraversalIsAConflict(string properties, int conflicts)
    {
        using var tree = new StaticTree();
        const string sdk = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>";
        var tool = tree.Write("tool/tool.csproj", sdk + "</Project>");
        var user = tree.Write("user/user.csproj", sdk
            + "<ItemGroup><ProjectReference Include=\"../tool/tool.csproj\" AdditionalProperties=\"UseAppHost=true\" /></ItemGroup></Project>");
        var builds = Evaluate(tree.Root, [new(tool, properties.Length == 0 ? null : properties), new(user)]);
        Assert.Equal(conflicts, Conflicts(builds).Length);
    }

    private sealed record Build(string Instance, string Project, string Intermediate);

    private static string[] Conflicts(IEnumerable<Build> builds) => builds.GroupBy(build => build.Intermediate, StringComparer.OrdinalIgnoreCase)
        .Where(group => group.Count() > 1)
        .Select(group => $"{group.Key}: {group.Count()} builds with different global properties of "
            + string.Join(", ", group.Select(build => build.Project).Distinct(StringComparer.OrdinalIgnoreCase))).ToArray();

    // Walks the references as the SDK's ResolveProjectReferences builds them, without restore or compilation. MSBuild runs a target once
    // per project instance (path and global properties), so every instance that would compile reports one row with its own identifier.
    private static Build[] Evaluate(string root, IEnumerable<MergeCheck.BuildProject> projects)
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tia-build-graph-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string probe = Path.Combine(directory, "probe.targets"), rows = Path.Combine(directory, "rows.txt");
            File.WriteAllText(probe, """
                <Project>
                  <Target Name="TiaReferenceClosure" Returns="@(_TiaClosure)">
                    <ItemGroup><_TiaClosure Include="@(ProjectReference->'%(FullPath)')" Condition="'%(ProjectReference.ReferenceOutputAssembly)' != 'false'" /></ItemGroup>
                    <MSBuild Condition="'@(_TiaClosure)' != ''" Projects="@(_TiaClosure)" Targets="TiaReferenceClosure" BuildInParallel="true"
                             Properties="TiaClosure=true" RemoveProperties="TargetFramework">
                      <Output TaskParameter="TargetOutputs" ItemName="_TiaClosure" />
                    </MSBuild>
                  </Target>
                  <!-- Replaces the package targets that need a restore: they also turn the references of references into direct ones. -->
                  <Target Name="TiaTransitiveReferences" DependsOnTargets="TiaReferenceClosure">
                    <PropertyGroup><_TiaTransitivePaths>@(_TiaClosure->'%(FullPath)')</_TiaTransitivePaths></PropertyGroup>
                    <ItemGroup>
                      <_TiaTransitive Include="$(_TiaTransitivePaths)" KeepDuplicates="false" />
                      <_TiaTransitive Remove="@(ProjectReference->'%(FullPath)')" />
                      <ProjectReference Include="@(_TiaTransitive)" />
                    </ItemGroup>
                  </Target>
                  <Target Name="TiaGraphReferences" DependsOnTargets="PrepareProjectReferences" Condition="'$(TargetFramework)' != ''" />
                  <Target Name="TiaGraph" DependsOnTargets="TiaGraphReferences" Returns="@(_TiaGraphRow)">
                    <ItemGroup Condition="'$(TargetFramework)' == ''"><_TiaGraphFramework Include="$(TargetFrameworks)" /></ItemGroup>
                    <MSBuild Condition="'@(_TiaGraphFramework)' != ''" Projects="$(MSBuildProjectFullPath)" Targets="TiaGraph"
                             Properties="TargetFramework=%(_TiaGraphFramework.Identity)" BuildInParallel="true">
                      <Output TaskParameter="TargetOutputs" ItemName="_TiaGraphChild" />
                    </MSBuild>
                    <MSBuild Condition="'$(TargetFramework)' != '' and '%(_MSBuildProjectReferenceExistent.BuildReference)' == 'true'"
                             Projects="@(_MSBuildProjectReferenceExistent)" Targets="TiaGraph" BuildInParallel="true"
                             Properties="%(_MSBuildProjectReferenceExistent.SetConfiguration); %(_MSBuildProjectReferenceExistent.SetPlatform); %(_MSBuildProjectReferenceExistent.SetTargetFramework)"
                             RemoveProperties="%(_MSBuildProjectReferenceExistent.GlobalPropertiesToRemove)$(_GlobalPropertiesToRemoveFromProjectReferences)">
                      <Output TaskParameter="TargetOutputs" ItemName="_TiaGraphChild" />
                    </MSBuild>
                    <ItemGroup>
                      <_TiaGraphRow Condition="'$(TargetFramework)' != ''" Include="$([System.Guid]::NewGuid())"
                                    Project="$(MSBuildProjectFullPath)"
                                    Intermediate="$([MSBuild]::NormalizeDirectory('$(MSBuildProjectDirectory)', '$(IntermediateOutputPath)'))" />
                      <_TiaGraphRow Include="@(_TiaGraphChild)" KeepDuplicates="false" />
                    </ItemGroup>
                  </Target>
                </Project>
                """);
            // The traversal document of the gate itself, with its Build target calling the probe.
            var traversal = MergeCheck.Traversal(projects);
            var build = traversal.Root!.Elements("Target").Single(target => (string?)target.Attribute("Name") == "Build");
            var call = build.Element("MSBuild")!;
            call.SetAttributeValue("Targets", "TiaGraph");
            call.Add(new XElement("Output", new XAttribute("TaskParameter", "TargetOutputs"), new XAttribute("ItemName", "Row")));
            build.Add(new XElement("WriteLinesToFile", new XAttribute("File", rows), new XAttribute("Overwrite", "true"),
                new XAttribute("Lines", "@(Row->'%(Identity)|%(Project)|%(Intermediate)')")));
            var path = Path.Combine(directory, "graph.proj");
            traversal.Save(path);
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = root
            };
            foreach (var argument in new[] { "msbuild", path, "-t:Build", "-nologo", "-v:quiet", "-m:4", "-nodeReuse:false", "-p:Configuration=Release",
                "-p:CustomAfterMicrosoftCommonTargets=" + probe, "-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + probe,
                "-p:ResolvePackageDependenciesForBuildDependsOn=TiaTransitiveReferences" })
                start.ArgumentList.Add(argument);
            start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            var result = ProcessDeadline.Capture(start, 600_000);
            Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
            return File.ReadAllLines(rows).Select(line => line.Split('|')).Select(parts => new Build(parts[0], parts[1], parts[2]))
                .DistinctBy(row => row.Instance).ToArray();
        }
        finally { Directory.Delete(directory, true); }
    }
}
