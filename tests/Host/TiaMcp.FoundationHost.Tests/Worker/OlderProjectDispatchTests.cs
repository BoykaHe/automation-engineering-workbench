using System.Text.Json.Nodes;
using Xunit;

// ADR 0060 D3: the product dispatcher (net48 fault fixture) with a V21 project bound by the V21.1 worker.
public sealed class OlderProjectDispatchTests
{
    private static JsonObject Run(string scenario) => SafetyLoginFrameworkTests.RunFixture("project-closed", scenario);

    [Theory]
    [InlineData("older-save")]
    [InlineData("older-save-preview")]
    [InlineData("older-write")]
    public void A_save_or_write_is_refused_before_any_native_call(string scenario)
    {
        var row = Run(scenario);
        Assert.Equal("RejectedBeforeNative", (string?)row["outcome"]);
        Assert.Equal("project-version-required", (string?)row["evidence"]?["condition"]);
        Assert.False((bool?)row["evidence"]?["mayHaveChanged"]);
        Assert.Contains("older file version V21.", (string?)row["message"]);
        Assert.Contains("never upgrades a project", (string?)row["message"]);
        Assert.Equal(0, (int?)row["operationCalls"]);
        Assert.Equal(0, (int?)row["probes"]);
    }

    [Theory]
    [InlineData("older-read")]
    [InlineData("older-export")]
    [InlineData("older-own-save")]
    public void Reads_exports_and_the_release_that_wrote_the_project_keep_working(string scenario)
    {
        var row = Run(scenario);
        Assert.Null(row["message"]);
        Assert.Equal(1, (int?)row["operationCalls"]);
    }
}
