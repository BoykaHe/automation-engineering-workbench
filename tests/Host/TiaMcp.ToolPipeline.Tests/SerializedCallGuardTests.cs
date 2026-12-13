using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using Xunit;
using TiaMcp.McpSdk;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

// The direct SDK dispatch guard: SerializedCallTool turns an SDK tool's exception, legacy result or pre-call cancellation into one typed V4 error
// without leaking arguments. Moved from the net48 engine harness (DispatchGuardChecks.SerializedCallGuardTests), which can no longer load the
// net10 tool pipeline; the scenarios and the 13 checks are unchanged. No native call runs.
[Collection(ApprovalSettingsCollection.Name)]
public sealed class SerializedCallGuardTests(ApprovalDataDirectory data)
{

    private sealed class SdkGuardFixture(bool write, bool legacy) : McpServerTool
    {
        internal int Calls;
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool => new() { Name = write ? "RestartOpennessWorker" : "GetSessionState" };
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (legacy) return new ValueTask<CallToolResult>(new CallToolResult {
                Content = [new TextContentBlock { Text = "{\"message\":\"old\",\"meta\":{\"success\":true}}" }] });
            throw new McpProtocolException("SECRET-fixture-argument", McpErrorCode.InternalError);
        }
    }

    private sealed class GuardWorker : IHostWorker
    {
        public bool Faulted => false;
        public object SessionKey { get; } = new();
        public JsonNode? Binding => null;
        public JsonObject Snapshot() => new() { ["readiness"] = new JsonObject { ["ready"] = true } };
        public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(Snapshot());
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new InvalidOperationException("No restart expected.");
        // Like the real worker lease, a cancelled token is never granted the Openness lane.
        public Task<IDisposable> Acquire(CancellationToken token)
            => token.IsCancellationRequested ? Task.FromCanceled<IDisposable>(token) : Task.FromResult<IDisposable>(new Lease());
        public Task<HostWorkerReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token)
            => throw new InvalidOperationException("No worker dispatch expected: " + name);
        public void Dispose() { }
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    [Theory]
    [InlineData("read-exception")]
    [InlineData("write-exception")]
    [InlineData("legacy-result")]
    [InlineData("cancel-before-call")]
    public async Task Direct_SDK_dispatch_guard_returns_V4(string scenario)
    {
        // The harness wrote enabled=false, timeoutSeconds=120 into a private data directory. This test flow uses the collection's
        // fixture-data folder whatever the process-wide DataLocations cache resolved first; the settings file there is restored afterwards.
        DataLocations.OverrideForTests.Value = DataLocations.Resolve(AppContext.BaseDirectory, data.Directory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.GetTempPath());
        Assert.StartsWith(data.Directory, ApprovalSettings.SettingsPath, StringComparison.OrdinalIgnoreCase);
        var previous = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        new ApprovalSettings(false, 120).Save(ApprovalSettings.SettingsPath);
        try { await Guard(scenario); }
        finally { previous.Save(ApprovalSettings.SettingsPath); }
    }

    private static async Task Guard(string scenario)
    {
        Assert.False(ApprovalSettings.Load(ApprovalSettings.SettingsPath).Enabled);
        // Each scenario is its own session: an unissued write exception leaves the reset observation false (P8-60).
        // The in-process host needs a session context; its worker refuses any dispatch, since the guard must never reach it.
        using var context = HostConfiguration.Enter(new HostSessionContext(new GuardWorker()));
        // The release-21 catalog classifies GetSessionState as a read and RestartOpennessWorker as a write.
        var catalog = new PipelineTests.Catalog("21", false);
        using var lifetime = new ImportStagingHostLifetime();
        McpServer.ConfigureToolBridge(catalog, new WorkerToolInvoker(catalog, HostConfiguration.Worker, lifetime), () => true,
            new HashSet<string>(catalog.All.Keys));
        var session = new object();
        // An AsyncLocal override: it lasts for this test method's flow only and needs no reset.
        McpServer.ApprovalSessionKeyForTests = () => session;
        var fixture = new SdkGuardFixture(scenario == "write-exception", scenario == "legacy-result");
        var tool = new SerializedCallTool(fixture);
        using var cancellation = new CancellationTokenSource();
        if (scenario == "cancel-before-call") cancellation.Cancel();
        var request = new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), null!)
        {
            // RestartOpennessWorker is a write only with confirmRestart=true (HostBehavior.IsReadOnlyInvocation); without it the call is a read.
            Params = new() { Name = tool.ProtocolTool.Name, Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                scenario == "write-exception" ? "{\"confirmRestart\":true}" : "{}") }
        };
        var result = await tool.InvokeAsync(request, cancellation.Token);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        var body = JsonNode.Parse(text)!.AsObject();
        Assert.True(JsonNode.DeepEquals(result.Structured(), body) && (int?)body["schemaVersion"] == 4 && (bool?)body["ok"] == false
            && result.IsError == true, "SDK guard is not a matching V4 error");
        var error = body["error"]!.AsObject();
        var meta = body["meta"]!.AsObject();
        bool unknown = scenario == "write-exception", cancelled = scenario == "cancel-before-call";
        Assert.True((string?)error["code"] == (unknown ? "OUTCOME_UNKNOWN" : cancelled ? "CANCELLED" : "INTERNAL_ERROR")
            && (string?)meta["outcome"] == (unknown ? "unknown" : cancelled ? "rejected-before-operation" : "read-failed")
            && (string?)meta["execution"] == (unknown ? "unknown" : cancelled ? "not-started" : "read-only")
            && !meta.ContainsKey("requiresSessionReset"), "SDK guard lost typed outcome details: " + scenario + " " + text);
        Assert.True(fixture.Calls == (cancelled ? 0 : 1) && !text.Contains("SECRET", StringComparison.Ordinal) && !body.ContainsKey("message"),
            "SDK guard leaked arguments or dispatched cancellation");
        if (unknown)
            Assert.True(meta["warnings"]!.AsArray().Count(warning => (string?)warning!["code"] == "APPROVAL_DISABLED") == 1,
                "SDK guard omitted or duplicated the disabled approval warning: " + text);
    }
}
