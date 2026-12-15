using TiaMcp.Tests.Shared;
using System.Xml.Linq;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

public sealed partial class VersionCatalogWiring
{
    [Fact]
    public void FaultFixtureDoesNotPropagateSdkFixturePropertyToWorkerChannel()
    {
        var project = XDocument.Load(Path.Combine(ROOT, "tests/TestFixtures/TiaMcp.PlcWorker.FaultFixture/TiaMcp.PlcWorker.FaultFixture.csproj"));
        var reference = Assert.Single(project.Descendants("ProjectReference"), node =>
            (node.Attribute("Include")?.Value ?? "").Replace('\\', '/').EndsWith("/WorkerChannel/TiaMcp.WorkerChannel.csproj", StringComparison.Ordinal));
        Assert.Equal("TiaMcpPlcWorkerSdkFixture", reference.Attribute("GlobalPropertiesToRemove")?.Value);
    }

    [Fact]
    public void ConfiguratorUsesKeysNotIndices()
    {
        var source = SourceFamily.Read(Path.Combine(ROOT, "src/Workbench/App/Configuration/ConfigurationView.xaml.cs"));
        var selected = Split(Split(source, "private string SelectedVersion", 1)[1], "private string StatePath", 1)[0];
        Assert.Contains("selected.Key", selected); Assert.DoesNotContain("SelectedIndex", selected);
        // The release tiles are the only list of releases on the page. Code fills them from the catalogue; a tile selects its key.
        Assert.Contains("foreach (var release in TiaVersionCatalog.All.Where(release => release.IsRunnable))", source);
        Assert.Contains("Model.ReleaseKey = release.Key;", source);
        var page = XDocument.Load(Path.Combine(ROOT, "src/Workbench/App/Configuration/ConfigurationView.xaml"));
        var tiles = page.Descendants().Single(n => n.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "ReleaseTiles");
        Assert.Empty(tiles.Elements()); Assert.DoesNotContain(page.Descendants(), n => n.Name.LocalName == "ComboBox");
    }
    [Fact]
    public void SharedSourceBuildAndPackageInputs()
    {
        var build = SourceFamily.Read(Path.Combine(ROOT, "eng/release/Gate/MergeCheck.cs"));
        Assert.Contains("TiaOpenness.Configuration.Tests.csproj", build);
        Assert.DoesNotContain("/main:TiaMcpConfigurator.Tests", build);
        var project = XDocument.Load(Path.Combine(ROOT, "tests/Openness/TiaMcp.Offline.Tests/TiaMcp.Offline.Tests.csproj"));
        var linked = project.Descendants("Compile").Select(n => (n.Attribute("Include")?.Value ?? "").Replace('\\', '/')).ToArray();
        var fixture = XDocument.Load(Path.Combine(ROOT, "tests/TestFixtures/TiaMcp.Offline.Fixtures/OfflineFixtureSources.props"));
        var references = project.Descendants("ProjectReference").Concat(fixture.Descendants("ProjectReference"))
            .Select(n => (n.Attribute("Include")?.Value ?? "").Replace('\\', '/')).ToArray();
        Assert.Contains(references, p => p.EndsWith("/Logic/TiaMcp.Logic.csproj", StringComparison.Ordinal));
        foreach (var (suffix, home) in new[] { ("TiaVersionCatalog.cs", Path.Combine(ROOT, "src/Core/Protocol/Locations/TiaVersionCatalog.cs")),
            ("Siemens/Capability.cs", Path.Combine(LOGIC, "Siemens/Capability.cs")), ("CliOptions.cs", Path.Combine(LOGIC, "CliOptions.cs")) })
        { Assert.DoesNotContain(linked, p => p.EndsWith(suffix, StringComparison.Ordinal)); Assert.True(File.Exists(home), suffix); }
        Assert.Contains("CheckSuite.Run(nameof(TiaVersionCatalogTests), Run)", Read(Path.Combine(ROOT, "tests/Openness/TiaMcp.Offline.Tests/TiaVersionCatalogTests.cs")));
    }
}
