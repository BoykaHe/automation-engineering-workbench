using System.Diagnostics;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using InvocationJournal = TiaMcpServer.ModelContextProtocol.InvocationJournal;
using TiaMcp.Shared;

[Collection(BundleSelectionCollection.Name)]
public sealed class CatalogExampleTests(Xunit.Abstractions.ITestOutputHelper output)
{
    public static IEnumerable<object[]> Releases => TiaMcp.Adapters.Contracts.ReleaseRange.All.Select(release => new object[] { release });
    private const string All = "14sp1 15.1 16 17 18 19 20 21 21.1";
    private sealed record Expected(string Releases, string Signature, string Reason)
    {
        internal bool On(string release) => Releases.Split(' ').Contains(release);
    }

    private static readonly Dictionary<string, int> MinimumWorkerCases = new() {
        ["14sp1"] = 392, ["15.1"] = 484, ["16"] = 565, ["17"] = 658,
        ["18"] = 760, ["19"] = 898, ["20"] = 933, ["21"] = 1012, ["21.1"] = 953
    };
    private static readonly Dictionary<string, Expected> KnownExampleDefects = new();
    private static readonly Dictionary<string, Expected> OfflineHarnessLimits = new() {
        ["CheckProductUpdate/(default)"] = new(All, "RESOURCE_UNAVAILABLE delivery.json",
            "The offline fixture has no delivery bundle for the external update check."),
        ["SetDeviceItemChannel/(default)"] = new(All, "INVALID_ARGUMENT /attributes",
            "Selecting a writable channel attribute requires the target device's channel metadata.")
    };

    [Theory, MemberData(nameof(Releases))]
    public async Task Maintained_examples_pass_the_real_wrapper(string release)
    {
        var watch = Stopwatch.StartNew();
        using var fixture = new CatalogCallHarness(release);
        var previousWait = Host.ApprovalWaitOverrideForTests;
        Host.ApprovalWaitOverrideForTests = (card, _, _) => Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        try
        {
            var defects = new Dictionary<string, string>();
            var limits = new Dictionary<string, string>();
            var refusals = new Dictionary<string, int> { ["PRECONDITION_FAILED"] = 0, ["NOT_FOUND"] = 0, ["UNSUPPORTED_CAPABILITY"] = 0 };
            var failedReplies = new List<string>();
            var tracked = new HashSet<string>();
            int reached = 0, invoked = 0;
            foreach (var tool in fixture.Tools)
            {
                string name = tool.ProtocolTool.Name;
                await foreach (var (operation, args) in fixture.Bind(tool))
                {
                    using var journal = InvocationJournal.BeginNativeCallScope();
                    var result = await fixture.CheckExample(tool, args);
                    invoked++;
                    if (result.ReachedWorker) reached++;
                    if (result.Code != null && refusals.ContainsKey(result.Code)) refusals[result.Code]++;
                    var key = name + "/" + operation;
                    if (name is "GetPlcSimAdvancedTags" or "ListPlcSimAdvancedInstances")
                    {
                        tracked.Add(key);
                        var read = Assert.Single(fixture.Worker.Calls, call => call.Operation == "runtime-channels.ExecutePlcSimAdvanced");
                        Assert.False(read.NativeWrite);
                        Assert.False(journal.NativeCallIssued, key + " recorded a native write in the host journal.");
                        Assert.Equal(name == "GetPlcSimAdvancedTags" ? "ReadPlcSimAdvancedTags" : "ReadPlcSimAdvancedInstances",
                            (string?)read.Arguments["request"]?["operation"]);
                    }
                    if (result.Problem != null)
                    {
                        var findings = OfflineHarnessLimits.ContainsKey(key) ? limits : defects;
                        findings.Add(key, result.Signature);
                        output.WriteLine($"{key} [{result.Signature}] {result.Problem}");
                    }
                    if (result.BrokenFixture) failedReplies.Add(key + " " + result.Problem);
                    if (name == "RestartOpennessWorker")
                    {
                        Assert.False((bool?)args["confirmRestart"]);
                        Assert.Null(result.Code);
                    }
                    if (name == "RunOnlineMonitoringSafetySelfTest")
                    {
                        Assert.Null(result.Code);
                        Assert.Contains(fixture.Worker.Calls, call => call.Operation == "HostObserve" && (string?)call.Arguments["operation"] == "reflection");
                    }
                    if (name is "AnalyzePlcCrossReferences" or "ApplyUnifiedHmiTheme" && operation == "(default)")
                    {
                        tracked.Add(name);
                        output.WriteLine($"{key}: {result.Code ?? "ok"}, {string.Join(", ", fixture.Worker.Calls.Select(c => c.Operation))}. {result.Problem}");
                    }
                }
            }
            output.WriteLine($"{release}: {invoked} invoked, {reached} reached the worker in {watch.Elapsed.TotalSeconds:F2} s. (timing info only)");
            output.WriteLine($"TREND {release} accepted refusals: {string.Join(", ", refusals.Select(pair => $"{pair.Key}={pair.Value}"))}");
            Assert.Contains("AnalyzePlcCrossReferences", tracked);
            Assert.Contains("GetPlcSimAdvancedTags/(default)", tracked);
            Assert.Contains("ListPlcSimAdvancedInstances/(default)", tracked);
            Assert.Equal(release is "19" or "20" or "21" or "21.1", tracked.Contains("ApplyUnifiedHmiTheme"));
            Assert.True(failedReplies.Count == 0, string.Join(Environment.NewLine, failedReplies));
            AssertExact(release, KnownExampleDefects, defects);
            AssertExact(release, OfflineHarnessLimits, limits);
            Assert.True(reached >= MinimumWorkerCases[release], $"{release}: {reached} reached the worker, expected at least {MinimumWorkerCases[release]}.");
        }
        finally { Host.ApprovalWaitOverrideForTests = previousWait; }
    }

    private void AssertExact(string release, Dictionary<string, Expected> known, Dictionary<string, string> actual)
    {
        var expected = known.Where(p => p.Value.On(release)).ToDictionary(p => p.Key, p => p.Value.Signature);
        foreach (var pair in known.Where(p => p.Value.On(release) && actual.GetValueOrDefault(p.Key) != p.Value.Signature))
            output.WriteLine($"{pair.Key}: expected {pair.Value.Signature} ({pair.Value.Reason}), observed {actual.GetValueOrDefault(pair.Key) ?? "none"}.");
        Assert.Equal(expected.OrderBy(p => p.Key, StringComparer.Ordinal), actual.OrderBy(p => p.Key, StringComparer.Ordinal));
    }
}
