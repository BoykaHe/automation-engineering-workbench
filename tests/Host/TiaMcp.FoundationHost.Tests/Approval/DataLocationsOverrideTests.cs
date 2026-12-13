using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.Settings;
using Xunit;

// Logic, FoundationHost and ToolPipeline share the protocol library's single DataLocations, so one test override redirects them all.
public sealed class DataLocationsOverrideTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void TestHostSetsBothDirectoriesBeforeTheProtocolResolvesPaths()
    {
        string? data = Environment.GetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY");
        string? diagnostics = Environment.GetEnvironmentVariable("TIA_MCP_DIAGNOSTICS_DIRECTORY");
        Assert.False(string.IsNullOrWhiteSpace(data));
        Assert.False(string.IsNullOrWhiteSpace(diagnostics));
        output.WriteLine($"Test host {Environment.ProcessId} data={data} diagnostics={diagnostics}");
        output.WriteLine($"Test evidence {TiaMcp.Tests.Shared.TestProcessPaths.Root}");
        Assert.Equal(Path.GetFullPath(data), DataLocations.Current.Root);
        Assert.Equal(Path.Combine(Path.GetFullPath(data), "config", "approval.settings"), ApprovalSettings.SettingsPath);
        Assert.Equal(Path.Combine(Path.GetFullPath(data), "exports"), DataLocations.Current.OutputRoot);
        Assert.Equal(diagnostics, DataLocations.Current.DiagnosticsDirectory);
    }

    [Fact]
    public void LogicApprovalSettingsFollowTheProtocolOverride()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "tia-locations-override-" + Guid.NewGuid().ToString("N"));
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(scratch, scratch, scratch, scratch);
            Assert.Equal("TiaMcp.Core.Protocol", typeof(DataLocations).Assembly.GetName().Name);
            Assert.Equal(Path.Combine(scratch, "config", "approval.settings"), ApprovalSettings.SettingsPath);
        }
        finally
        {
            DataLocations.OverrideForTests.Value = previous;
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }
}
