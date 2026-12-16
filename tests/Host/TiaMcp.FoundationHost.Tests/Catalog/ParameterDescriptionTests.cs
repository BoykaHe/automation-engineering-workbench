using Xunit;
using Catalog = TiaMcp.FoundationHost.FoundationCatalog;
using Data = TiaMcp.FoundationHost.ReleaseCatalogData;
using Configuration = TiaMcp.FoundationHost.HostConfiguration;

namespace TiaMcp.FoundationHost.Tests;

[Collection(BundleSelectionCollection.Name)]
public sealed class ParameterDescriptionTests : IDisposable
{
    private readonly string previousRelease = Configuration.ReleaseKey;
    public void Dispose() => Configuration.ReleaseKey = previousRelease;

    [Theory, InlineData("14sp1"), InlineData("15.1"), InlineData("16"), InlineData("17"),
        InlineData("18"), InlineData("19"), InlineData("20"), InlineData("21"), InlineData("21.1")]
    public void Served_parameters_have_meaningful_descriptions(string release)
    {
        Configuration.ReleaseKey = release;
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var shared = LegacyHostToolRegistry.Create(worker, release, false, hostPorts: false);
        var host = new Catalog(release, shared);
        foreach (var descriptor in host.All.Values)
        foreach (var property in descriptor.Tool.InputSchema.GetProperty("properties").EnumerateObject())
        {
            string id = $"{release}/{descriptor.Name}/{property.Name}";
            string? text = property.Value.TryGetProperty("description", out var description) ? description.GetString()?.Trim() : null;
            if (TiaMcp.Core.Protocol.CredentialParameters.IsCredential(descriptor.Name, property.Name))
                Assert.Contains("Or pass workbench:<name>; the value is then typed in the Workbench approval card and never passes through the AI.", text);
            Assert.False(string.IsNullOrEmpty(text), id + " is missing a description.");
            Assert.False(text.StartsWith("Exact foundation argument", StringComparison.OrdinalIgnoreCase), id + " has a placeholder.");
            Assert.False(string.Equals(property.Name, text.Trim(' ', '.', ':'), StringComparison.OrdinalIgnoreCase), id + " only repeats its name.");
        }
    }

    [Fact]
    public void Foundation_uses_argument_then_preview_then_vocabulary_text()
    {
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var tools = FoundationTools.Create(worker, "21").ToDictionary(tool => tool.ProtocolTool.Name);
        var attach = tools["AttachOpenProject"].ProtocolTool.InputSchema.GetProperty("properties");
        var projectFile = FoundationTools.Definitions.Single(tool => tool.Name == "AttachOpenProject")
            .Arguments.Single(argument => argument.Name == "expectedProjectFile");
        Assert.Equal(projectFile.Description, attach.GetProperty(projectFile.Name).GetProperty("description").GetString());
        var compile = tools["CompilePlcSoftware"].ProtocolTool.InputSchema.GetProperty("properties");
        Assert.Equal(CompatibilityTools.PreviewParameterDescriptions["dryRun"], compile.GetProperty("dryRun").GetProperty("description").GetString());
        Assert.Equal(TiaMcp.Logic.ModelContextProtocol.ParameterVocabulary.Describe("softwarePath"),
            compile.GetProperty("softwarePath").GetProperty("description").GetString());
    }

    [Fact]
    public void Missing_foundation_text_names_the_tool_and_argument_at_construction()
    {
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var definition = new Definition("ExampleTool", "ExampleOperation", "Example tool.", [new Argument("unknownArgument")]);
        var error = Assert.Throws<InvalidOperationException>(() => new FoundationTool(definition, worker));
        Assert.Contains("ExampleTool.unknownArgument", error.Message);
    }

    [Fact]
    public void Every_release_explains_parameter_conventions()
    {
        foreach (var (release, catalog) in Data.Releases)
        foreach (string parameter in new[] { "softwarePath", "expectedPlanHash", "dryRun" })
            Assert.True(catalog.Instructions.Contains(parameter, StringComparison.Ordinal), $"{release}/instructions/{parameter}");
    }
}
