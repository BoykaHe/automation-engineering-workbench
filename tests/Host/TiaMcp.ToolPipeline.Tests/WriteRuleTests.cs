using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.V4;
using TiaMcp.McpSdk;
using TiaMcp.Tests.Shared;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using Xunit;

// The host release key is process-wide. Compare the served catalog with the original rules for each release in isolation.
[Collection(nameof(ProcessCacheTests))]
public sealed class WriteRuleTests
{
    private static JsonObject Manifest(string file) => JsonNode.Parse(File.ReadAllText(
        Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "manifest", file)))!.AsObject();

    [Fact]
    public void Both_published_tool_indexes_have_reviewed_operations()
    {
        Assert.False(ToolTaxonomy.IsWriteOperation(null));
        var tools = Manifest("tools-list.json")["tools"]!.AsArray();
        var versions = Manifest("version-tools.json")["tools"]!.AsArray();
        Assert.Equal(versions.Select(row => (string)row!["name"]!).Order(), tools.Select(row => (string)row!["name"]!).Order());
        foreach (var row in tools)
        {
            string name = (string)row!["name"]!;
            Assert.Equal((name, (string?)row["operation"]), (name, ToolMetadata.Find(name)?.Operation));
        }
    }

    [Theory, MemberData(nameof(ProcessCacheTests.Releases), MemberType = typeof(ProcessCacheTests))]
    public void Served_write_rules_and_approval_status_match_the_original_expressions(string release)
    {
        string previous = HostConfiguration.ReleaseKey;
        HostConfiguration.ReleaseKey = release;
        try
        {
            using var worker = new MetadataWorker();
            var shared = LegacyHostToolRegistry.Create(worker, release, false, hostPorts: false);
            var catalog = new FoundationCatalog(release, shared);
            using var session = HostConfiguration.Enter(new HostSessionContext(worker) { Catalog = catalog });
            var contracts = Manifest($"contracts/v4/baseline/{release}.json")["tools"]!.AsArray();
            var published = Manifest("version-tools.json")["releases"]![release]!["tools"]!.AsArray();
            Assert.Equal(contracts.Select(row => (string)row!["name"]!).Order(), catalog.All.Keys.Order());
            Assert.Equal(published.Select(row => (string)row!).Order(), catalog.All.Keys.Order());

            foreach (var method in ReleaseCatalogData.Releases[release].Declarations(release))
                Assert.False(method.IsDefined(typeof(ToolClassificationAttribute), false), method.Name);
            foreach (var (name, descriptor) in catalog.All)
            {
                var metadata = ToolMetadata.Find(name);
                Assert.True(metadata != null, name);
                Assert.Equal((name, metadata.Operation), (name, descriptor.Classification?.Operation));
                Assert.Equal((name, metadata.Operation), (name, ToolTaxonomy.OperationOf(name, null).Operation));
                Assert.Equal(ToolTaxonomy.OperationOf(name, null), ToolTaxonomy.OperationOf(name, descriptor.RawDescription));
                Assert.Equal(OriginalWrite(metadata.Operation), ToolTaxonomy.IsWriteOperation(metadata.Operation));
                Assert.Equal(OriginalWrite(descriptor.Classification?.Operation), ToolTaxonomy.IsWriteOperation(descriptor.Classification?.Operation));
                Assert.Equal((name, OriginalApprovalWrite(name)), (name, ToolTaxonomy.IsApprovalWrite(name)));
                Assert.Equal((name, OriginalApprovalWrite(name)), (name, McpServer.IsWriteTool(name)));

                var specs = McpServer.SpecsOf(descriptor);
                var report = PreflightLogic.Analyze(specs, new JsonObject());
                var hints = PreflightLogic.Precautions(metadata.Operation, metadata.Domain, report, metadata.ReadOnlyHint == true, specs, name);
                Assert.Equal((name, report.DryRunSupported && OriginalWrite(metadata.Operation)),
                    (name, hints.Any(hint => hint.StartsWith("dryRun=true previews", StringComparison.Ordinal))));
            }
            foreach (var tool in FoundationTools.Create(worker, release).Cast<FoundationTool>())
                Assert.Equal((tool.ProtocolTool.Name, OriginalApprovalWrite(tool.ProtocolTool.Name)), (tool.ProtocolTool.Name, tool.IsWrite));

            foreach (string name in new[] { "StageImportFiles", "CleanupStagedImportFiles" })
            {
                Assert.Equal("FILE", catalog.All[name].Classification!.Operation);
                Assert.Equal(WriteApprovalOperation.ImportStaging, HostBehavior.ApprovalWriteCandidate(name,
                    new JsonObject { ["dryRun"] = false }, McpServer.IsWriteTool(name), true, true));
            }

            VerifyPresetAndSimulatorPolicy(worker, catalog);
            var expected = catalog.All.Keys.Where(name => name == "CloseProject" || ToolTaxonomy.OperationOf(name, null).Operation == "ONLINE-WRITE"
                && name is not ("ManagePlcSimAdvancedInstance" or "WritePlcSimAdvancedTags" or "RunPlcSimAdvancedTestScenario"));
            var actual = McpServer.GetApprovalStatus().Structured()!["data"]!["alwaysConfirmed"]!["tools"]!.AsArray();
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(expected.Order(StringComparer.Ordinal)), JsonSerializer.SerializeToUtf8Bytes(actual));
        }
        finally { HostConfiguration.ReleaseKey = previous; }
    }

    private static void VerifyPresetAndSimulatorPolicy(IHostWorker worker, FoundationCatalog catalog)
    {
        var presets = new Dictionary<string, string> { ["expectedProjectFile"] = Path.Combine(AppContext.BaseDirectory, "Preset.ap21") };
        using var unbound = HostConfiguration.Enter(new HostSessionContext(worker) { Presets = presets, Catalog = catalog });
        var args = new JsonObject { ["path"] = presets["expectedProjectFile"], ["expectedProjectFile"] = presets["expectedProjectFile"] };
        foreach (var (name, descriptor) in catalog.All)
        {
            // SaveProjectCopy also checks binding in its own target-path guard.
            bool needsBinding = name is "SaveProject" or "CloseProject" or "SaveProjectCopy"
                || OriginalWrite(descriptor.Classification?.Operation) || OriginalWrite(ToolMetadata.Find(name)?.Operation);
            Assert.Equal((name, needsBinding), (name, PresetProjectGuard.Check(name, args) != null));
        }
        Assert.NotNull(PresetProjectGuard.Check("StageImportFiles", args, requireBound: true));
        using (HostConfiguration.Enter(new HostSessionContext(worker) { Presets = presets }))
        {
            Assert.NotNull(PresetProjectGuard.Check("DeletePlcBlock", args));
            Assert.Null(PresetProjectGuard.Check("StageImportFiles", args));
        }
        foreach (string name in new[] { "ManagePlcSimAdvancedInstance", "WritePlcSimAdvancedTags", "RunPlcSimAdvancedTestScenario" })
        {
            Assert.Equal("ONLINE-WRITE", catalog.All[name].Classification!.Operation);
            Assert.Equal(WriteApprovalOperation.SimulatorWrite, HostBehavior.AppliedWriteOperation(name, new JsonObject(), null));
            Assert.True(HostBehavior.IsReadOnlyInvocation(name, JsonSerializer.SerializeToElement(new { dryRun = true })));
            Assert.False(HostBehavior.IsReadOnlyInvocation(name, JsonSerializer.SerializeToElement(new { dryRun = false })));
        }
    }

    private static bool OriginalWrite(string? operation) => operation is "WRITE" or "ONLINE-WRITE";
    private static bool OriginalApprovalWrite(string name) => OriginalWrite(ToolTaxonomy.OperationOf(name, null).Operation)
        || name is "StageImportFiles" or "CleanupStagedImportFiles";

    private sealed class MetadataWorker : IFoundationWorker, IHostWorker
    {
        public bool Faulted => false;
        public JsonNode? Binding => null;
        public object SessionKey { get; } = new();
        public JsonObject Snapshot() => throw new InvalidOperationException();
        public Task<JsonObject> Status(CancellationToken token) => throw new InvalidOperationException();
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new InvalidOperationException();
        public Task<IDisposable> Acquire(CancellationToken token) => throw new InvalidOperationException();
        public Task<HostWorkerReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token)
            => throw new InvalidOperationException();
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token) => throw new InvalidOperationException();
        public void Dispose() { }
    }
}
