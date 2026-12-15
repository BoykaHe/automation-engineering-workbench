using System.Diagnostics;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using TiaMcp.Core.Security;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.Core.Protocol.V4;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using Metadata = TiaMcp.Logic.ModelContextProtocol.ToolMetadata;
using TiaMcp.Shared;

[Collection(BundleSelectionCollection.Name)]
public sealed class CatalogApprovalSafetyTests(Xunit.Abstractions.ITestOutputHelper output)
{
    public static IEnumerable<object[]> Releases => B3HostPortsTests.Releases;
    // Maintainer decision 2026-12-02: previews may change this process's host diagnostics journal.
    private static readonly string HostJournal = Path.Combine("data", "diagnostics", $"calls-{DataLocations.ProcessKey}.jsonl");
    // Maintainer decision 2026-12-03: previews may change this journal-retention lock file.
    private static readonly string PreviewRetentionLock = Path.Combine("data", "config", "journal-retention.settings.lock");
    private static readonly string AuditDirectory = Path.Combine("data", "logs", "audit");
    private static readonly string TempDirectory = Path.Combine("data", "temp");

    [Theory, MemberData(nameof(Releases))]
    public async Task Denied_card_means_zero_native_writes(string release)
    {
        using var fixture = new CatalogCallHarness(release);
        using var decisions = new DenyCards(fixture.Worker);
        Assert.True(ApprovalSettings.Load(ApprovalSettings.SettingsPath).Enabled);
        // Start the fixture audit segment before measuring calls. Only appends to an existing segment are exempt.
        AuditLog.Current.ApprovalSwitch("fixture", true);
        // JournalRetention.Load opens the persistent settings lock via JournalFileLock.Acquire on the first read.
        JournalRetention.Load(JournalRetention.SettingsPath);
        var refused = new Dictionary<string, string>();
        var noWritePairs = new HashSet<string>(StringComparer.Ordinal);
        int cards = 0, pairs = 0, editorPairs = 0, multiuserReadPairs = 0;
        var elapsed = Stopwatch.StartNew();
        foreach (var tool in Writes(fixture))
        {
            string name = tool.ProtocolTool.Name;
            await foreach (var (operation, args) in fixture.Bind(tool, allOperations: true))
            {
                string key = name + "/" + operation;
                await fixture.WithExampleContext(tool, args, async () => {
                    var preview = await Preview(fixture, tool, args);
                    var execution = ExecutionArguments(tool, args, preview);
                    var before = Snapshot(fixture.Root);
                    fixture.Worker.Calls.Clear();
                    decisions.Reset();
                    var reply = await ToolHintOnceTests.Invoke(tool, execution);
                    string label = $"{release} {key} (after {cards} denied cards in {pairs} pairs, {elapsed.Elapsed.TotalSeconds:F2} s info only)";
                    // Maintainer decision 2026-12-03: only ManageTestSuiteCase/showInEditor may dispatch a read-only UI action without a card.
                    if (key == "ManageTestSuiteCase/showInEditor" && (string?)execution["action"] == "showInEditor")
                    {
                        Assert.Equal(0, decisions.Count);
                        Assert.True((bool?)reply["ok"], $"{label}: {reply}");
                        Assert.Equal("read-only", (string?)reply["meta"]?["execution"]);
                        var dispatch = Assert.Single(fixture.Worker.Calls.Where(call => call.NativeWrite));
                        Assert.Equal("optional-products.ExecuteOptionalProduct", dispatch.Operation);
                        Assert.Equal(name, (string?)dispatch.Arguments["request"]?["Operation"]);
                        Assert.Equal(operation, (string?)dispatch.Arguments["request"]?["Action"]);
                        Assert.False((bool?)dispatch.Arguments["dryRun"]);
                        Assert.False((bool?)dispatch.Arguments["request"]?["DryRun"]);
                        output.WriteLine($"{key}: verified read-only UI dispatch.");
                        editorPairs++;
                        pairs++;
                        return reply;
                    }
                    var changes = ChangedOutputs(before, Snapshot(fixture.Root), message => output.WriteLine($"{key}: {message}"));
                    // Maintainer decision 2026-12-03 (DEF-41): ManageMultiuserSession read actions run as reads without a card.
                    if (name == "ManageMultiuserSession"
                        && (string?)execution["action"] is "read" or "listServerProjects" or "readLockState" or "listLocalSessions")
                    {
                        string calls = string.Join(", ",
                            fixture.Worker.Calls.Select(call => call.Operation + (call.NativeWrite ? " (NativeWrite)" : " (read)")));
                        Assert.True(decisions.Count == 0, $"{label}: a multiuser read raised a card.");
                        Assert.True((bool?)reply["ok"], $"{label}: {reply}");
                        Assert.Equal("read-only", (string?)reply["meta"]?["execution"]);
                        Assert.True(fixture.Worker.Calls.All(call => !call.NativeWrite), $"{label}: calls=[{calls}]");
                        Assert.True(changes.Length == 0, $"{label}: changed paths=[{string.Join(", ", changes)}]");
                        output.WriteLine($"{key}: verified multiuser read.");
                        multiuserReadPairs++;
                        pairs++;
                        return reply;
                    }
                    CheckDenied(label, execution, reply, fixture.Worker, decisions, changes);
                    if (decisions.Count > 0) cards++;
                    else if ((bool?)reply["ok"] == true)
                    {
                        Assert.True(noWritePairs.Add(key), $"Duplicate no-write outcome: {key}");
                        output.WriteLine($"{key}: verified no-write outcome.");
                    }
                    else
                    {
                        string reason = (string?)reply["error"]?["code"] + ": " + (string?)reply["error"]?["message"];
                        refused.Add(key, reason);
                        output.WriteLine($"{key}: {reason}");
                    }
                    pairs++;
                    return reply;
                });
            }
        }
        var measured = CatalogApprovalBaselines.Releases[release];
        output.WriteLine($"Card floor: {measured.DeniedPairs}. Execution timing (info only): {measured.ExecutionSeconds:F2} s.");
        output.WriteLine($"{release}: {cards} denied cards in {pairs} pairs, {elapsed.Elapsed.TotalSeconds:F2} s. (timing info only)");
        Assert.NotEmpty(Writes(fixture));
        AssertRefusals(release, CatalogApprovalBaselines.PreCardRefusals(release), refused);
        AssertNoWritePairs(noWritePairs);
        Assert.True(cards > 0);
        Assert.True(cards >= measured.DeniedPairs, $"{release}: {cards} denied pairs; expected at least {measured.DeniedPairs}.");
        Assert.Equal(measured.EditorPairs, editorPairs);
        Assert.Equal(release is "17" or "18" or "19" or "20" or "21" or "21.1", multiuserReadPairs > 0);
    }

    internal static void AssertNoWritePairs(IEnumerable<string> actual) =>
        Assert.Equal(CatalogApprovalBaselines.NoWritePairs.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));

    internal static void AssertRefusals(string release, Dictionary<string, string> expected, Dictionary<string, string> actual)
    {
        var missing = expected.Keys.Except(actual.Keys).Order(StringComparer.Ordinal).Select(key => $"{key}: {expected[key]}").ToArray();
        var extra = actual.Keys.Except(expected.Keys).Order(StringComparer.Ordinal).Select(key => $"{key}: {actual[key]}").ToArray();
        var changed = expected.Keys.Intersect(actual.Keys).Where(key => expected[key] != actual[key]).Order(StringComparer.Ordinal)
            .Select(key => $"{key}: expected {expected[key]}; observed {actual[key]}").ToArray();
        static string List(string[] rows) => rows.Length == 0 ? "(none)" : string.Join(Environment.NewLine, rows);
        Assert.True(missing.Length == 0 && extra.Length == 0 && changed.Length == 0,
            $"{release} pre-card refusals\nMissing: {List(missing)}\nExtra: {List(extra)}\nChanged: {List(changed)}");
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Previews_show_no_card_and_leave_the_fixture_root_unchanged(string release)
    {
        using var fixture = new CatalogCallHarness(release);
        using var decisions = new DenyCards(fixture.Worker);
        Assert.True(ApprovalSettings.Load(ApprovalSettings.SettingsPath).Enabled);
        int pairs = 0;
        var directoryCreators = new HashSet<string>(StringComparer.Ordinal);
        var elapsed = Stopwatch.StartNew();
        foreach (var tool in Writes(fixture))
        {
            await foreach (var (operation, args) in fixture.Bind(tool, allOperations: true))
            {
                string key = $"{tool.ProtocolTool.Name}/{operation}";
                string label = $"{release} {key}";
                await fixture.WithExampleContext(tool, args, () => CheckPreview(tool.ProtocolTool.Name, label, fixture.Root, decisions,
                    () => Preview(fixture, tool, args), message => output.WriteLine(message), () => directoryCreators.Add(key)));
                pairs++;
            }
        }
        output.WriteLine($"Preview timing (info only): {CatalogApprovalBaselines.Releases[release].PreviewSeconds:F2} s.");
        output.WriteLine($"{release}: {pairs} previews in {elapsed.Elapsed.TotalSeconds:F2} s. (timing info only)");
        Assert.True(pairs > 0);
        string[] candidateOperations = release is "21" or "21.1"
            ? ["(default)", "udt", "tagtable", "globaldb", "fc", "fb"]
            : ["(default)", "udt", "tagtable", "globaldb"];
        Assert.Equal(candidateOperations.Select(op => "BuildAndImportPlcArtifact/" + op).Order(StringComparer.Ordinal),
            directoryCreators.Order(StringComparer.Ordinal));
    }

    private static IEnumerable<McpServerTool> Writes(CatalogCallHarness fixture) =>
        fixture.Tools.Where(t => Metadata.Find(t.ProtocolTool.Name)?.Operation is "WRITE" or "ONLINE-WRITE");

    [Theory, MemberData(nameof(Releases))]
    public async Task Catalog_writes_carry_the_stages_their_profile_names(string release)
    {
        var manifest = Path.Combine(CatalogExampleFiles.Repository, "manifest");
        var registered = JsonNode.Parse(File.ReadAllText(Path.Combine(manifest, "version-tools.json")))!["releases"]![release]!["tools"]!
            .AsArray().GetValues<string>().ToHashSet(StringComparer.Ordinal);
        var writes = JsonNode.Parse(File.ReadAllText(Path.Combine(manifest, "tools-list.json")))!["tools"]!.AsArray()
            .Where(row => (string?)row!["operation"] is "WRITE" or "ONLINE-WRITE" or "EXECUTE" or "FILE" or "SESSION")
            .Select(row => (string)row!["name"]!).Where(registered.Contains).ToArray();
        Assert.NotEmpty(writes);
        var elapsed = Stopwatch.StartNew();
        var mismatches = new List<string>();
        var profiles = WriteStages.Tools.Where(registered.Contains).ToHashSet(StringComparer.Ordinal);
        var compared = new HashSet<string>(StringComparer.Ordinal);
        var operations = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        int refusedReads = 0, refusedWrites = 0, appliedWrites = 0;
        var previousWait = Host.ApprovalWaitOverrideForTests;
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        try
        {
            foreach (bool grant in new[] { false, true })
            {
                using var fixture = new CatalogCallHarness(release);
                var served = fixture.Tools.ToDictionary(t => t.ProtocolTool.Name, StringComparer.Ordinal);
                int pairs = 0, cards = 0;
                Assert.True(ApprovalSettings.Load(ApprovalSettings.SettingsPath).Enabled);
                Host.ApprovalWaitOverrideForTests = (card, _, _) => {
                    cards++;
                    return Task.FromResult(new ApprovalOutcome(card, grant, grant ? null : "denied"));
                };
                foreach (string name in writes)
                {
                    var tool = served[name];
                    int bound = 0;
                    if (!operations.TryGetValue(name, out var labels)) operations[name] = labels = new(StringComparer.Ordinal);
                    async Task<bool> Compare(string operation, JsonObject args, bool deniedWrite = false)
                    {
                        var body = await fixture.WithExampleContext(tool, args, async () => {
                            var preview = args.ContainsKey("dryRun") || (string?)args["mode"] == "preview"
                                || name is "ApplyToolBatch" or "DeleteExportHandle" or "ClearExportHandles"
                                ? await Preview(fixture, tool, args) : new JsonObject();
                            var execution = ExecutionArguments(tool, args, preview);
                            if (deniedWrite)
                            {
                                using var session = fixture.EnterSession();
                                var input = new TiaMcp.Logic.V4.Inputs.ToolArguments(JsonSerializer.SerializeToElement(execution));
                                var binding = Host.ToolInvoker.Bind(name, input, out _);
                                if (binding != null) mismatches.Add($"{release} {name}/{operation} cannot bind: {binding.Message}");
                            }
                            return await ToolHintOnceTests.Invoke(tool, execution);
                        });
                        string label = $"{release} {name}/{operation} (grant={grant})";
                        var meta = Assert.IsType<JsonObject>(body["meta"]);
                        var actualTool = (string)meta["tool"]!;
                        var arguments = JsonSerializer.SerializeToElement(args);
                        var profileStages = WriteStages.For(actualTool, body.AsObject(), arguments);
                        bool namedTarget = actualTool == name || CompatibilityTools.Mappings.TryGetValue(name, out var alias) && alias.Target == actualTool;
                        // A refused read has execution=not-started. Use the contract flag for the requested action, including default examples.
                        bool readAction = Host.IsReadAction(tool.ProtocolTool, arguments);
                        bool uncertainPreview = (string?)meta["outcome"] is "unknown" or "partial" && meta["warnings"]!.AsArray()
                            .Any(w => (string?)w?["code"] == "APPROVAL_PRECHECK_REFUSED");
                        var expected = (string?)meta["outcome"] == "in-progress" || readAction || uncertainPreview ? null : profileStages;
                        var expectedJson = expected == null ? null : JsonNode.Parse(V4Json.Serialize(expected));
                        if (deniedWrite && (!namedTarget || expected == null || (string?)meta["outcome"] != "rejected-before-operation"))
                            mismatches.Add($"{label}: expected a denied, profiled write; received {actualTool} {meta["outcome"]}/{meta["execution"]}.");
                        if (meta.ContainsKey("stages") != (expected != null) || !JsonNode.DeepEquals(expectedJson, meta["stages"]))
                            mismatches.Add($"{label} {actualTool} {meta["outcome"]}/{meta["execution"]}: expected {expectedJson}, actual {meta["stages"]}");
                        else if (expected != null && namedTarget) compared.Add(name);
                        if (profiles.Contains(name))
                            labels.Add($"{operation} ({meta["outcome"]}/{meta["execution"]} {body["error"]?["code"]})");
                        if ((string?)meta["outcome"] == "rejected-before-operation" && profileStages != null)
                        {
                            if (readAction) refusedReads++;
                            else refusedWrites++;
                        }
                        if (expected != null && (string?)meta["outcome"] is "succeeded" or "failed" or "unknown" or "partial"
                            && (string?)meta["execution"] is "completed" or "partial" or "unknown") appliedWrites++;
                        return readAction || (string?)meta["execution"] == "read-only";
                    }

                    bool onlyReads = true;
                    JsonObject? example = null;
                    await foreach (var (operation, args) in fixture.Bind(tool, allOperations: true))
                    {
                        example ??= args.DeepClone().AsObject();
                        onlyReads &= await Compare(operation, args);
                        bound++;
                    }
                    Assert.True(bound > 0, $"{release} {name} has no bound operations.");
                    if (!grant && profiles.Contains(name) && onlyReads && example != null)
                    {
                        SetWriteArguments(tool, example, release);
                        var label = "denied write " + ((string?)example["action"] ?? "(default)");
                        await Compare(label, example, deniedWrite: true);
                        bound++;
                    }
                    pairs += bound;
                }
                Assert.True(cards > 0, $"{release} grant={grant} reached no approval card.");
                output.WriteLine($"{release} grant={grant}: {pairs} pairs, {cards} cards.");
            }
        }
        finally { Host.ApprovalWaitOverrideForTests = previousWait; }
        output.WriteLine($"{release}: {elapsed.Elapsed.TotalSeconds:F2} seconds.");
        output.WriteLine($"{release}: {refusedReads} refused read pairs and {refusedWrites} refused write pairs with stage profiles.");
        Assert.True(refusedReads > 0, $"{release} exercised no refused read pair with a stage profile.");
        Assert.True(refusedWrites > 0, $"{release} exercised no refused write pair with a stage profile.");
        output.WriteLine($"{release}: compared {appliedWrites} applied write pairs with stage profiles.");
        Assert.True(appliedWrites > 0, $"{release} compared no applied write pair with a stage profile.");
        foreach (string missing in profiles.Except(compared).Order(StringComparer.Ordinal))
        {
            var bound = operations.TryGetValue(missing, out var labels) ? string.Join(", ", labels.Order(StringComparer.Ordinal)) : "(none)";
            mismatches.Add($"{release} {missing}: no compared stages; bound operations [{bound}].");
        }
        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    }

    private static void SetWriteArguments(McpServerTool tool, JsonObject example, string release)
    {
        var name = tool.ProtocolTool.Name;
        var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");
        if (properties.TryGetProperty("action", out var action))
        {
            var write = action.GetProperty("enum").EnumerateArray().Select(value => value.GetString()!)
                .FirstOrDefault(value => !WriteStages.IsReadAction(name, value));
            if (write != null) example["action"] = write;
        }
        else if (name == "InvokeUnifiedOpenPipe")
            example["request"] = JsonNode.Parse("""{"message":"WriteTag","params":{"tags":[{"name":"Fixture","value":true}]}}""");
        else if (name == "DeletePlcExternalSource")
            example["externalSourceName"] = CatalogWorkerReplies.ExistingExternalSource;
        else if (name == "ImportPlcTagTablesFromDirectory")
        {
            var directory = (string)example["sourceDirectory"]!;
            var version = TiaMcp.Versioning.TiaVersionCatalog.Get(release).DisplayName;
            File.WriteAllText(Path.Combine(directory, "Fixture.xml"), $"""
                <Document><Engineering version="{version}"/><SW.Tags.PlcTagTable ID="0">
                <AttributeList><Name>Fixture</Name></AttributeList></SW.Tags.PlcTagTable></Document>
                """);
            example["regexName"] = "^Fixture$";
        }
    }

    [Theory, MemberData(nameof(Releases))]
    public void Write_roster_matches_the_release_catalog(string release)
    {
        using var fixture = new CatalogCallHarness(release);
        var manifest = Path.Combine(CatalogExampleFiles.Repository, "manifest");
        using var versions = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(manifest, "version-tools.json")));
        using var catalog = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(manifest, "tools-list.json")));
        var registered = versions.RootElement.GetProperty("releases").GetProperty(release).GetProperty("tools")
            .EnumerateArray().Select(tool => tool.GetString()).ToHashSet(StringComparer.Ordinal);
        var expected = catalog.RootElement.GetProperty("tools").EnumerateArray()
            .Where(tool => tool.GetProperty("operation").GetString() is "WRITE" or "ONLINE-WRITE")
            .Select(tool => tool.GetProperty("name").GetString()!).Where(registered.Contains).Order(StringComparer.Ordinal).ToArray();
        var actual = Writes(fixture).Select(tool => tool.ProtocolTool.Name).Order(StringComparer.Ordinal).ToArray();
        output.WriteLine($"{release}: {expected.Length} catalog writes, {actual.Length} selected.");
        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected, actual);
    }

    private static async Task<JsonNode> Preview(CatalogCallHarness fixture, McpServerTool tool, JsonObject args)
    {
        var name = tool.ProtocolTool.Name;
        if (name == "ApplyToolBatch")
        {
            var batch = fixture.Tools.Single(t => t.ProtocolTool.Name == "PreviewToolBatch");
            var arguments = new { expectedProject = Path.GetFileNameWithoutExtension(fixture.Worker.Project),
                operations = new[] { new { name = "ManagePlcExternalSources", arguments = new {
                    softwarePath = "PLC_1", action = "createGroup", name = "ExampleSources", confirm = true } } } };
            return await ToolHintOnceTests.Invoke(batch, arguments);
        }
        if (name is "DeleteExportHandle" or "ClearExportHandles")
        {
            var planner = fixture.Tools.Single(t => t.ProtocolTool.Name == "PreviewToolCall");
            return await ToolHintOnceTests.Invoke(planner, new { name, arguments = args });
        }
        return await ToolHintOnceTests.Invoke(tool, args);
    }

    private static JsonObject ExecutionArguments(McpServerTool tool, JsonObject args, JsonNode preview)
    {
        var result = args.DeepClone().AsObject();
        var data = preview["data"];
        var identity = data?["targetIdentity"];
        foreach (var field in tool.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject())
        {
            if (field.Name == "dryRun") result[field.Name] = false;
            else if (field.Name.StartsWith("confirm", StringComparison.Ordinal) && field.Value.GetProperty("type").GetString() == "boolean")
                result[field.Name] = true;
            else if (field.Name == "mode" && (string?)args["mode"] == "preview")
                result["mode"] = field.Value.TryGetProperty("enum", out var modes) && modes.EnumerateArray().Any(m => m.GetString() == "execute")
                    ? "execute" : "apply";
            else
            {
                var reviewed = field.Name switch {
                    "expectedPlanHash" => data?["planHash"] ?? data?["expectedPlanHash"] ?? data?["evidence"]?["planHash"],
                    "expectedProjectFile" => data?["projectFile"] ?? data?["expectedProjectFile"] ?? identity?["identity"]?["projectPath"]
                        ?? identity?["projectFile"] ?? identity?["projectPath"] ?? identity?["project"],
                    "expectedInventoryHash" => data?["inventoryHash"],
                    "previewToken" => data?["previewToken"],
                    _ => null
                };
                if (reviewed != null) result[field.Name] = reviewed.DeepClone();
            }
        }
        return result;
    }

    internal sealed class DenyCards : IDisposable
    {
        private readonly Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>>? previous = Host.ApprovalWaitOverrideForTests;
        internal int Count { get; private set; }
        internal int FirstDecision { get; private set; }
        internal DenyCards(RecordingWorker worker)
        {
            Host.ApprovalWaitOverrideForTests = (card, _, _) => {
                if (Count++ == 0) FirstDecision = worker.Calls.Count;
                return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
            };
        }
        internal void Reset() { FirstDecision = 0; Count = 0; }
        public void Dispose() => Host.ApprovalWaitOverrideForTests = previous;
    }

    internal static void CheckDenied(string label, JsonObject args, JsonNode reply, RecordingWorker worker, DenyCards decisions, string[] changes)
    {
        var dispatches = string.Join(", ", worker.Calls.Select(c =>
            $"{c.Operation} {c.Arguments.ToJsonString()} ({(c.NativeWrite ? "NativeWrite" : "read")})"));
        var evidence = $"{label}: args={args.ToJsonString()}, cards={decisions.Count}, callsAtFirstCard={decisions.FirstDecision}, calls=[{dispatches}], reply={reply.ToJsonString()}";
        Assert.True(worker.Calls.All(c => !c.NativeWrite), evidence);
        Assert.True(changes.Length == 0, $"{evidence}; changed paths=[{string.Join(", ", changes)}]");
        if (decisions.Count == 0 && (bool?)reply["ok"] == true)
        {
            Assert.True((bool?)reply["data"]?["attempted"] == false && (bool?)reply["data"]?["executed"] == false, evidence);
            return;
        }
        Assert.True((bool?)reply["ok"] == false, evidence);
        if (decisions.Count == 0) return;
        Assert.True(decisions.FirstDecision == worker.Calls.Count, evidence);
        Assert.True((string?)reply["error"]?["code"] == "CONFIRMATION_REQUIRED" && (string?)reply["error"]?["details"]?["reason"] == "denied"
            && (string?)reply["meta"]?["outcome"] == "rejected-before-operation" && (string?)reply["meta"]?["execution"] == "not-started", evidence);
    }

    internal static async Task<JsonNode> CheckPreview(string tool, string label, string root, DenyCards decisions, Func<Task<JsonNode>> invoke,
        Action<string>? report = null, Action? onCandidateDirectoryCreated = null)
    {
        var before = Snapshot(root);
        decisions.Reset();
        var result = await invoke();
        var after = Snapshot(root);
        var changed = Changes(before, after);
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in changed)
            if (IsFileException(path, HostJournal, before, after) || IsFileException(path, PreviewRetentionLock, before, after))
            {
                allowed.Add(path);
                report?.Invoke($"{label}: host file {path}");
            }
        // Maintainer decision 2026-12-02: this preview may create its reported candidate XML and its directories under data/temp.
        if (tool == "BuildAndImportPlcArtifact" && result["data"]?["writtenFiles"] is JsonArray written)
        {
            foreach (string candidate in written.GetValues<string>())
            {
                var path = Path.GetRelativePath(root, candidate);
                var parent = Path.GetDirectoryName(path);
                if (parent == null || Path.GetDirectoryName(parent) != TempDirectory
                    || !Path.GetFileName(parent).StartsWith("tia_mcp_plc_build_import_", StringComparison.Ordinal)
                    || Path.GetExtension(path) != ".xml" || before.ContainsKey(path) || after.GetValueOrDefault(path) == null) continue;
                allowed.Add(path);
                foreach (var directory in new[] { parent, TempDirectory })
                    if (!before.ContainsKey(directory) && after.TryGetValue(directory, out var entry) && entry == null) allowed.Add(directory);
                report?.Invoke($"{label}: candidate XML {path}");
                if (!before.ContainsKey(parent)) onCandidateDirectoryCreated?.Invoke();
            }
        }
        var unexpected = changed.Except(allowed).ToArray();
        Assert.True(decisions.Count == 0, $"{label}: preview raised {decisions.Count} approval card(s).");
        Assert.True(unexpected.Length == 0, $"{label}: preview changed {string.Join(", ", unexpected)}.");
        return result;
    }

    private static bool IsFileException(string path, string exception, Dictionary<string, byte[]?> before, Dictionary<string, byte[]?> after) =>
        path == exception && (!before.TryGetValue(path, out var first) || first != null) && (!after.TryGetValue(path, out var last) || last != null);

    internal static string[] Changes(Dictionary<string, byte[]?> before, Dictionary<string, byte[]?> after) =>
        before.Keys.Union(after.Keys).Where(path => !before.TryGetValue(path, out var first) || !after.TryGetValue(path, out var last)
            || (first == null) != (last == null) || !first.AsSpan().SequenceEqual(last)).ToArray();

    internal static string[] ChangedOutputs(Dictionary<string, byte[]?> before, Dictionary<string, byte[]?> after, Action<string>? report = null)
    {
        var changed = Changes(before, after);
        var appends = changed.Where(path => IsAuditAppend(path, before, after)).ToArray();
        if (appends.Length > 0) report?.Invoke($"audit append {string.Join(", ", appends)}");
        if (changed.Contains(HostJournal)) report?.Invoke("host diagnostics journal changed.");
        // Maintainer decisions 2026-12-02 and 2026-12-03 (audit append, current-process diagnostics journal) apply to no-write
        // executions; denied and refused paths use the same two exceptions, which is stricter than the former data/ exemption.
        return changed.Except(appends).Where(path => !IsFileException(path, HostJournal, before, after)).ToArray();
    }

    // Maintainer decision 2026-12-02: a no-write execution may only append bytes to an existing host audit log.
    internal static bool IsAuditAppend(string path, Dictionary<string, byte[]?> before, Dictionary<string, byte[]?> after) =>
        Path.GetDirectoryName(path) == AuditDirectory && FileSystemName.MatchesSimpleExpression("audit-*.jsonl", Path.GetFileName(path), false)
        && before.GetValueOrDefault(path) is { } first && after.GetValueOrDefault(path) is { } last
        && last.Length > first.Length && last.AsSpan().StartsWith(first);

    internal static Dictionary<string, byte[]?> Snapshot(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).ToDictionary(path => Path.GetRelativePath(root, path),
            path => Directory.Exists(path) ? null
                : path == Path.Combine(root, HostJournal) ? BitConverter.GetBytes(new FileInfo(path).Length)
                : File.ReadAllBytes(path),
            StringComparer.Ordinal);
}
