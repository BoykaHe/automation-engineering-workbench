using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using Pipeline = TiaMcp.FoundationHost;
using Protocol = TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

[Collection(BundleSelectionCollection.Name)]
public sealed class BridgeApprovalTests
{
    private const string Write = "CreatePlcTag";
    private const string Probe = "CreateApprovalFixture";

    private static string BridgeArguments(string arguments) =>
        JsonSerializer.Serialize(new { name = Write, arguments = JsonNode.Parse(arguments) });

    [Theory, InlineData(false), InlineData(true)]
    public async Task Build_import_precheck_leaves_the_candidate_for_execution_to_generate(bool approve)
    {
        using var fixture = new CatalogCallHarness("15.1");
        var tool = fixture.Tools.Single(t => t.ProtocolTool.Name == "BuildAndImportPlcArtifact");
        var args = new { softwarePath = "PLC_1", kind = "udt", spec = new { name = "Drive", members = new[] { new { name = "Speed", datatype = "Real" } } },
            dryRun = false, compileAfter = false };
        string temp = Path.Combine(fixture.Root, "data", "temp");
        string[] Entries() => Directory.Exists(temp) ? Directory.GetFileSystemEntries(temp, "*", SearchOption.AllDirectories) : [];
        var before = Entries();
        var previous = Host.ApprovalWaitOverrideForTests;
        string[]? atCard = null;
        Host.ApprovalWaitOverrideForTests = (card, _, _) => {
            atCard = Entries();
            return Task.FromResult(new ApprovalOutcome(card, approve, approve ? null : "denied"));
        };
        try
        {
            var reply = await ToolHintOnceTests.Invoke(tool, args);
            Assert.NotNull(atCard);
            Assert.Equal(before, atCard);
            if (approve)
            {
                Assert.True((bool?)reply["ok"], reply.ToJsonString());
                string file = Assert.Single(reply["data"]!["writtenFiles"]!.AsArray()).GetValue<string>();
                Assert.Equal("Drive.xml", Path.GetFileName(file));
                Assert.True(File.Exists(file));
                Assert.Contains(fixture.Worker.Calls, call => call.NativeWrite);
            }
            else
            {
                Assert.Equal("denied", (string?)reply["error"]?["details"]?["reason"]);
                Assert.Equal("not-started", (string?)reply["meta"]?["execution"]);
                Assert.Equal(before, Entries());
                Assert.DoesNotContain(fixture.Worker.Calls, call => call.NativeWrite);
            }
        }
        finally { Host.ApprovalWaitOverrideForTests = previous; }
    }

    [Theory]
    [InlineData("""{"plan":{"operations":[]}}""")]
    [InlineData("""{"inventoryComplete":true,"items":[]}""")]
    public async Task Empty_precheck_returns_no_attempt_in_both_MCP_representations(string data)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var result = await Host.PrecheckBeforeApproval(Write, """{"dryRun":false}""",
            _ => Task.FromResult(Host.V4Result(Write, JsonNode.Parse(data)!.AsObject())), CancellationToken.None);
        Assert.NotNull(result);
        Assert.False((bool?)result.Structured()?["data"]?["attempted"]);
        Assert.False((bool?)result.Structured()?["data"]?["executed"]);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.True(JsonNode.DeepEquals(result.Structured(), JsonNode.Parse(text)));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Worker_restart_previews_preserve_binding_and_only_confirmed_restarts_queue_a_card(bool bridged)
    {
        using var fixture = new CatalogCallHarness("21");
        using var decisions = new CatalogApprovalSafetyTests.DenyCards(fixture.Worker);
        const string name = "RestartOpennessWorker";
        var tool = fixture.Tools.Single(t => t.ProtocolTool.Name == (bridged ? "CallTool" : name));
        Task<JsonNode> Call(JsonObject args) => ToolHintOnceTests.Invoke(tool, bridged ? new JsonObject { ["name"] = name, ["arguments"] = args } : args);
        var binding = fixture.Worker.Binding!.DeepClone();
        foreach (var args in new[] { new JsonObject(), new JsonObject { ["confirmRestart"] = false } })
        {
            var result = await Call(args);
            Assert.True((bool?)result["ok"], result.ToJsonString());
            Assert.Equal("Worker restart preview evaluated.", (string?)result["data"]?["summary"]);
            Assert.Equal(0, decisions.Count);
            Assert.True(JsonNode.DeepEquals(binding, fixture.Worker.Binding));
        }
        var refusal = await Call(new JsonObject { ["confirmRestart"] = true });
        Assert.Equal("CONFIRMATION_REQUIRED", (string?)refusal["error"]?["code"]);
        Assert.Equal("not-started", (string?)refusal["meta"]?["execution"]);
        Assert.Equal(1, decisions.Count);
        Assert.DoesNotContain(fixture.Worker.Calls, call => call.NativeWrite);
    }

    [Fact]
    public async Task Dry_run_writes_do_not_queue_for_approval()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        const string preview = """{"dryRun":true}""";
        const string execute = """{"dryRun":false}""";
        Assert.False(Host.ApprovalWrite(Write, preview));
        Assert.False(Host.ApprovalWrite(Write, "{}"));
        Assert.False(Host.ApprovalResultWrite("CallTool", BridgeArguments(preview)));
        Assert.False(Host.ApprovalResultWrite("CallTool", BridgeArguments("{}")));
        Assert.True(Host.ApprovalWrite(Write, execute));
        Assert.True(Host.ApprovalResultWrite("CallTool", BridgeArguments(execute)));
        int waits = 0;
        var previous = Host.ApprovalWaitOverrideForTests;
        Host.ApprovalWaitOverrideForTests = (card, _, _) => { waits++; return Task.FromResult(new ApprovalOutcome(card, false, "denied")); };
        try
        {
            Assert.Null(await Host.WaitForApproval(Write, "{}", CancellationToken.None));
            Assert.Equal(0, waits);
            Assert.Equal("denied", (await Host.WaitForApproval(Write, execute, CancellationToken.None))?.Reason);
            Assert.Equal(1, waits);
        }
        finally { Host.ApprovalWaitOverrideForTests = previous; }
    }

    [Theory, InlineData("\"true\""), InlineData("\"false\""), InlineData("1"), InlineData("null"), InlineData("{}")]
    public void A_present_non_boolean_dry_run_is_a_write_on_the_bridge_path(string dryRun)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        string args = "{\"dryRun\":" + dryRun + "}";
        Assert.True(Host.ApprovalWrite(Write, args));
        Assert.True(Host.ApprovalResultWrite("CallTool", BridgeArguments(args)));
        Assert.False(Host.ApprovalWrite(Write, """{"dryRun":true}"""));
        Assert.False(Host.ApprovalWrite(Write, "{}"));
    }

    [Fact]
    public async Task CallTool_write_target_refuses_before_dispatch_when_workbench_is_unavailable()
    {
        using var fixture = new CatalogCallHarness("21");
        var bridge = fixture.Tools.Single(t => t.ProtocolTool.Name == "CallTool");
        var previous = Host.ApprovalWaitOverrideForTests;
        int? atWait = null;
        Host.ApprovalWaitOverrideForTests = (pending, settings, _) => {
            Assert.True(settings.Enabled);
            Assert.Equal(Write, pending.Tool);
            Assert.Null(atWait);
            atWait = fixture.Worker.Calls.Count;
            return Task.FromResult(new ApprovalOutcome(pending, false, "workbench-unavailable"));
        };
        try
        {
            var reply = await ToolHintOnceTests.Invoke(bridge, new { name = Write, arguments = new {
                plc = "PLC_1", table = "T", name = "Ready", dataType = "Bool", address = "%M0.0",
                dryRun = false, confirm = true, expectedProjectFile = fixture.Worker.Project } });
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)reply["error"]?["code"]);
            Assert.Equal("workbench-unavailable", (string?)reply["error"]?["details"]?["reason"]);
            Assert.Equal("rejected-before-operation", (string?)reply["meta"]?["outcome"]);
            Assert.Equal("not-started", (string?)reply["meta"]?["execution"]);
            Assert.Equal(fixture.Worker.Calls.Count, atWait);
            Assert.Single(fixture.Worker.Calls, c => c.Operation == "CreateTag" && (bool?)c.Arguments["dryRun"] == true);
            Assert.DoesNotContain(fixture.Worker.Calls, c => c.NativeWrite);
        }
        finally { Host.ApprovalWaitOverrideForTests = previous; }
    }

    [Fact]
    public async Task File_export_cannot_disable_approval_even_when_ordinary_file_tools_are_not_gated()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        string path = Path.Combine(fixture.Root, "approval.settings");
        new ApprovalSettings().Save(path);
        byte[] bytes = File.ReadAllBytes(path);
        foreach (string file in new[] { "approval.settings", "approval.settings::$DATA", "APPROV~1.SET" })
        {
            string args = JsonSerializer.Serialize(new { exportId = "fixture", outputPath = Path.Combine(fixture.Root, file) });
            var decision = await Host.WaitForApproval("SaveExportContent", args, CancellationToken.None);
            Assert.NotNull(decision);
            var body = Host.ApprovalRefusal(decision).Structured()!;
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)body["error"]?["code"]);
            Assert.Equal("denied", (string?)body["error"]?["details"]?["reason"]);
            Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
            Assert.True(ApprovalSettings.Load(path).Enabled);
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        string exportId = TiaMcp.FoundationHost.SessionExportStore.PutAndSlice("fixture", "test", "export payload", 4).id;
        var entries = Directory.GetFileSystemEntries(fixture.Root).Order(StringComparer.Ordinal).ToArray();
        int cards = 0;
        var previous = Host.ApprovalWaitOverrideForTests;
        Host.ApprovalWaitOverrideForTests = (pending, _, _) => { cards++; return Task.FromResult(new ApprovalOutcome(pending, false, "denied")); };
        try
        {
            foreach (string file in new[] { "approval.settings. ", "approval.settings\t\r\n" })
            {
                var arguments = new { exportId, outputPath = Path.Combine(fixture.Root, file) };
                var direct = (await fixture.Call("SaveExportContent", arguments)).Structured()!;
                var bridged = (await fixture.Call("CallTool", new { name = "SaveExportContent", arguments })).Structured()!;
                Assert.Equal(0, cards);
                Assert.Equal(entries, Directory.GetFileSystemEntries(fixture.Root).Order(StringComparer.Ordinal));
                Assert.Equal(bytes, File.ReadAllBytes(path));
                foreach (var body in new[] { direct, bridged })
                {
                    Assert.False((bool?)body["ok"], body.ToJsonString());
                    Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
                    Assert.True((string?)body["error"]?["code"] == "INVALID_ARGUMENT",
                        $"direct={direct.ToJsonString()}, bridge={bridged.ToJsonString()}");
                }
            }
        }
        finally { Host.ApprovalWaitOverrideForTests = previous; }
        var ordinary = Path.Combine(fixture.Root, "export.txt");
        File.WriteAllText(ordinary, "fixture");
        Assert.False(ApprovalSettings.IsAdministrativeTarget(ordinary));
    }

    [Fact]
    public async Task CallTool_rejects_whitespace_in_target_specific_filesystem_arguments_before_approval()
    {
        using var fixture = new CatalogCallHarness("21");
        using var decisions = new CatalogApprovalSafetyTests.DenyCards(fixture.Worker);
        var bridge = fixture.Tools.Single(tool => tool.ProtocolTool.Name == "CallTool");
        fixture.Worker.Calls.Clear();
        var reply = await ToolHintOnceTests.Invoke(bridge, new { name = "CreateVersionControlWorkspace", arguments = new {
            workspaceName = "Example", folderPath = Path.Combine(fixture.Root, "workspace") + " ", dryRun = false } });
        Assert.Equal("INVALID_ARGUMENT", (string?)reply["error"]?["code"]);
        Assert.Equal("/folderPath", (string?)reply["error"]?["details"]?["parameter"]);
        Assert.Equal("not-started", (string?)reply["meta"]?["execution"]);
        Assert.Equal(0, decisions.Count);
        Assert.Empty(fixture.Worker.Calls);
    }

    [Theory, InlineData(""), InlineData(" ")]
    public async Task CallTool_rejects_itself_before_approval(string suffix)
    {
        using var fixture = new CatalogCallHarness("21");
        using var decisions = new CatalogApprovalSafetyTests.DenyCards(fixture.Worker);
        var bridge = fixture.Tools.Single(tool => tool.ProtocolTool.Name == "CallTool");
        fixture.Worker.Calls.Clear();
        var reply = await ToolHintOnceTests.Invoke(bridge, new { name = "CallTool", arguments = new {
            name = "CreateVersionControlWorkspace", arguments = new {
                workspaceName = "Example", folderPath = Path.Combine(fixture.Root, "workspace") + suffix, dryRun = false } } });
        Assert.Equal(0, decisions.Count);
        Assert.Empty(fixture.Worker.Calls);
        Assert.Equal("INVALID_ARGUMENT", (string?)reply["error"]?["code"]);
        Assert.Equal("/name", (string?)reply["error"]?["details"]?["parameter"]);
        Assert.Equal("not-started", (string?)reply["meta"]?["execution"]);
    }

    [Fact]
    public async Task Switch_persists_and_warning_retains_the_original_result()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        string path = Path.Combine(fixture.Root, "approval.settings");
        var log = new AuditLog(Path.Combine(fixture.Root, "audit"));
        Assert.True(ApprovalSettings.Load(path).Enabled);
        new ApprovalSettings(false, 300).Save(path, log);
        var settings = ApprovalSettings.Load(path);
        Assert.False(settings.Enabled);
        Assert.Equal(300, settings.TimeoutSeconds);
        var pending = PendingApproval.Create("fixture", "21", Write, "{}", null, 1);
        var disabled = await ApprovalClient.Wait(pending, settings, CancellationToken.None, "absent", log);
        Assert.True(disabled.Disabled);
        Assert.Null(disabled.Reason);
        var result = Host.FinishApproval(Host.V4Reject(Write, new Error("No project.", new ProjectNotBoundDetails())), disabled);
        var body = result.Structured()!;
        Assert.Equal("PROJECT_NOT_BOUND", (string?)body["error"]?["code"]);
        Assert.Contains(body["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "APPROVAL_DISABLED");
        new ApprovalSettings(true, 300).Save(path, log);
        Assert.Equal(2, log.Read().Count(row => row.Event == "approval-switch"));
        File.WriteAllText(path, "enabled=false\ncorrupted=true\n");
        Assert.True(ApprovalSettings.Load(path).Enabled);
    }

    [Theory, InlineData("success", "succeeded"), InlineData("refusal", "rejected-before-operation"), InlineData("failure", "failed"),
        InlineData("unknown", "unknown"), InlineData("throw", "unknown"), InlineData("cancel", "unknown")]
    public async Task Disabled_approval_warning_covers_bridge_and_batch_write_exits(string outcome, string expected)
    {
        using var scope = new ProbeSession(false);
        var direct = (await Host.CallToolAsync(Probe, Args(new { target = "direct", dryRun = false, outcome }))).Structured()!;
        Assert.Equal(expected, (string?)direct["meta"]?["outcome"]);
        DisabledWarning(direct);
        Assert.DoesNotContain("private fixture input", direct.ToJsonString());
        Assert.DoesNotContain("private-fixture-input", direct.ToJsonString());
        if (outcome == "unknown") Assert.Contains("Fixture I/O interruption", (string?)direct["error"]?["details"]?["evidence"]?["workerMessage"]);
        var items = await Apply(scope, outcome);
        var first = items[0]!["result"]!;
        Assert.Equal(expected, (string?)first["meta"]?["outcome"]);
        DisabledWarning(first);
        DisabledWarning(items[1]!["result"]!);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Applied_batch_gates_each_write_while_internal_previews_remain_read_only(bool enabled)
    {
        using var scope = new ProbeSession(enabled);
        scope.Decision = "workbench-unavailable";
        var items = await Apply(scope, "success");
        var first = items[0]!["result"]!;
        if (enabled)
        {
            Assert.Equal(new[] { Probe }, scope.Cards);
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)first["error"]?["code"]);
            Assert.Equal("workbench-unavailable", (string?)first["error"]?["details"]?["reason"]);
            Assert.Equal("rejected-before-operation", (string?)first["meta"]?["outcome"]);
            Assert.Equal("not-started", (string?)first["meta"]?["execution"]);
            Assert.Equal("NOT_EXECUTED", (string?)items[1]!["result"]?["error"]?["code"]);
            Assert.Empty(scope.Worker.Writes);
        }
        else
        {
            Assert.Empty(scope.Cards);
            Assert.Equal(new[] { "first", "second" }, scope.Worker.Writes);
            DisabledWarning(first);
        }
        var invalid = (await Host.CallToolAsync(Probe, Args(new { __invalid = true, dryRun = false }))).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)invalid["error"]?["code"]);
        Assert.Equal(!enabled, invalid["meta"]!["warnings"]!.AsArray().Any(w => (string?)w?["code"] == "APPROVAL_DISABLED"));
        var readBatch = await Host.ReadToolBatchAsync([new("GetSessionState", Args(new { })), new(Probe, Args(new { target = "first" }))]);
        Assert.Equal("INVALID_ARGUMENT", (string?)readBatch.Structured()?["error"]?["code"]);
    }

    private static ToolArguments Args(object args) => new(JsonSerializer.SerializeToElement(args));
    private static void DisabledWarning(JsonNode body) =>
        Assert.Single(body["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "APPROVAL_DISABLED");

    private static async Task<JsonArray> Apply(ProbeSession scope, string outcome)
    {
        var writes = scope.Worker.Writes.ToArray();
        int cards = scope.Cards.Count;
        ToolCall[] calls = [new(Probe, Args(new { target = "first", outcome })), new(Probe, Args(new { target = "second" }))];
        var preview = (await Host.PreviewToolBatchAsync(calls, "Line1")).Structured()!;
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        Assert.Equal(cards, scope.Cards.Count);
        Assert.Equal(writes, scope.Worker.Writes);
        var applied = (await Host.ApplyToolBatchAsync((string)preview["data"]!["token"]!)).Structured()!;
        return applied["data"]!["items"]!.AsArray();
    }

    [Theory, InlineData("SaveProject"), InlineData("SaveProjectCopy"), InlineData("CloseProject")]
    public async Task Session_save_and_close_targets_are_gated_but_connect_and_disconnect_are_not(string tool)
    {
        using var scope = new ProbeSession(true);
        var descriptor = scope.Catalog.All[tool];
        var fields = descriptor.Tool.InputSchema.GetProperty("properties");
        var args = new JsonObject();
        if (fields.TryGetProperty("confirm", out _)) args["confirm"] = true;
        if (fields.TryGetProperty("expectedPlanHash", out _)) args["expectedPlanHash"] = new string('a', 64);
        if (fields.TryGetProperty("expectedProjectFile", out _)) args["expectedProjectFile"] = scope.Project;
        if (fields.TryGetProperty("mode", out _)) args["mode"] = "apply";
        if (fields.TryGetProperty("dryRun", out _)) args["dryRun"] = false;
        if (tool == "SaveProjectCopy") args["newProjectPath"] = Path.Combine(Path.GetDirectoryName(scope.Project)!, "copy.ap21");
        Assert.True(Host.ApprovalWrite(tool, args.ToJsonString()));
        Assert.True(Host.ApprovalResultWrite("CallTool", JsonSerializer.Serialize(new { name = tool, arguments = args })));
        foreach (string sessionTool in new[] { "ConnectPortal", "DisconnectPortal" })
        {
            Assert.False(Host.ApprovalWrite(sessionTool, "{}"));
            Assert.False(Host.ApprovalResultWrite("CallTool", JsonSerializer.Serialize(new { name = sessionTool, arguments = new { } })));
            Assert.Null(await Host.WaitForApproval(sessionTool, "{}", CancellationToken.None));
        }
        scope.Decision = "workbench-unavailable";
        var absent = (await Host.CallToolAsync(tool, Args(args))).Structured()!;
        Assert.Equal("CONFIRMATION_REQUIRED", (string?)absent["error"]?["code"]);
        Assert.Equal("not-started", (string?)absent["meta"]?["execution"]);
        Assert.Empty(scope.Worker.Writes);
        scope.Decision = null;
        var granted = (await Host.CallToolAsync(tool, Args(args))).Structured()!;
        Assert.True((bool?)granted["ok"], granted.ToJsonString());
        Assert.Equal(new[] { tool }, scope.Worker.Writes);
        scope.SetEnabled(false);
        var disabled = (await Host.CallToolAsync(tool, Args(args))).Structured()!;
        DisabledWarning(disabled);
        Assert.Equal(new[] { tool, tool }, scope.Worker.Writes);
        Assert.Equal(new[] { tool, tool }, scope.Cards);
    }

    [Theory, InlineData("workbench-unavailable"), InlineData("timeout")]
    public async Task Absent_and_timeout_are_not_started_and_audited(string reason)
    {
        using var scope = new ProbeSession(true);
        string directory = Path.Combine(scope.Root, "bridge-audit");
        // The audit chain uses numbered segments. Force rollover so request, decision and end span different files.
        var audit = new AuditLog(directory, maxBytes: 1);
        using var log = AuditInvocation.UseLog(audit);
        string pipe = "t3-41-" + Guid.NewGuid().ToString("N");
        using var server = reason == "timeout" ? ApprovalPipe.CreateServer(pipe, ApprovalPipe.CurrentSid, true) : null;
        using var cancel = new CancellationTokenSource();
        var connected = server?.WaitForConnectionAsync(cancel.Token);
        string? id = null;
        Host.ApprovalWaitOverrideForTests = (pending, settings, token) => {
            id = pending.RequestId;
            if (server != null) pending.Deadline = DateTimeOffset.UtcNow.AddMilliseconds(400);
            return ApprovalClient.Wait(pending, settings, token, pipe, audit);
        };
        try
        {
            var reply = (await Host.CallToolAsync(Probe, Args(new { target = "absent-or-expired", dryRun = false }))).Structured()!;
            if (connected != null) await connected.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)reply["error"]?["code"]);
            Assert.Equal(reason, (string?)reply["error"]?["details"]?["reason"]);
            Assert.Equal("rejected-before-operation", (string?)reply["meta"]?["outcome"]);
            Assert.Equal("not-started", (string?)reply["meta"]?["execution"]);
            Assert.NotNull(id);
            Assert.Equal(id, (string?)reply["meta"]?["requestId"]);
            Assert.True(Directory.GetFiles(directory, "audit-*.jsonl").Length >= 3);
            var rows = audit.Read().Where(r => r.RequestId == id);
            Assert.Equal(new[] { "request", reason == "timeout" ? "approval-timeout" : "approval-denied", "end" }, rows.Select(r => r.Event));
            Assert.Empty(scope.Worker.Writes);
        }
        finally { cancel.Cancel(); }
    }

    private sealed class ProbeSession : IDisposable
    {
        private readonly CatalogCallHarness fixture = new("21");
        private readonly IDisposable session;
        private readonly Protocol.ImportStagingHostLifetime lifetime = new();
        private readonly Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>>? previous = Host.ApprovalWaitOverrideForTests;
        private readonly bool previousContext;
        private readonly string settingsPath;
        private readonly byte[]? settings;
        internal ProbeWorker Worker { get; }
        internal ProbeCatalog Catalog { get; }
        internal string Root => fixture.Root;
        internal string Project => fixture.Worker.Project;
        internal List<string> Cards { get; } = new();
        internal string? Decision { get; set; }

        internal ProbeSession(bool enabled)
        {
            session = fixture.EnterSession();
            Worker = new(fixture.Worker);
            Catalog = new(Pipeline.HostConfiguration.Current.Catalog!);
            Host.ConfigureToolBridge(Catalog, new Pipeline.WorkerToolInvoker(Catalog, Worker, lifetime), () => false, new HashSet<string>());
            settingsPath = ApprovalSettings.SettingsPath;
            settings = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
            SetEnabled(enabled);
            previousContext = Host.EnterMcpApprovalContext();
            Host.ApprovalWaitOverrideForTests = (pending, loaded, _) => {
                if (loaded.Enabled) Cards.Add(pending.Tool);
                return Task.FromResult(new ApprovalOutcome(pending, !loaded.Enabled, loaded.Enabled ? Decision : null));
            };
        }

        internal void SetEnabled(bool enabled) => new ApprovalSettings(enabled, 1).Save(settingsPath);
        public void Dispose()
        {
            Host.ApprovalWaitOverrideForTests = previous;
            Host.LeaveMcpApprovalContext(previousContext);
            if (settings == null) File.Delete(settingsPath);
            else File.WriteAllBytes(settingsPath, settings);
            lifetime.Dispose();
            session.Dispose();
            fixture.Dispose();
        }
    }

    private sealed class ProbeCatalog : Protocol.IToolCatalogView
    {
        public IReadOnlyDictionary<string, Protocol.ToolDescriptor> All { get; }
        public IReadOnlyDictionary<string, Protocol.ToolDescriptor> IncludingUnavailable => All;
        public IReadOnlyList<Protocol.ToolDescriptor> Lite => All.Values.ToArray();
        public JsonArray BehaviorCapabilities => new();
        public Protocol.ToolDescriptor? Find(string name, bool includeUnavailable = false) => All.GetValueOrDefault(name);
        internal ProbeCatalog(Protocol.IToolCatalogView original)
        {
            var rows = original.All.ToDictionary();
            Protocol.DeclaredToolMetadata.Create(Probe, typeof(ProbeCatalog).GetMethod(nameof(WriteProbe))!, _ => this, out var probe, "21");
            rows.Add(Probe, probe);
            foreach (string name in new[] { "SaveProject", "SaveProjectCopy", "CloseProject" })
            {
                if (!rows.TryGetValue(name, out var d)) continue;
                rows[name] = new(d.Name, d.RawDescription, d.Tool, d.Classification, d.Signature, d.Parameters, d.DryRun, d.CandidateFamily, "worker");
            }
            All = rows;
        }
        [McpServerTool(Name = Probe), TiaMcp.Logic.ModelContextProtocol.ToolClassification("L2", "Meta", "WRITE", batchWrite: true)]
        public static CallToolResult WriteProbe(string target, bool dryRun = true, string outcome = "success") =>
            throw new InvalidOperationException("The probe is dispatched through the fixture worker.");
    }

    private sealed class ProbeWorker(RecordingWorker state) : Pipeline.IHostWorker
    {
        internal List<string> Writes { get; } = new();
        public bool Faulted => false;
        public bool RequiresOpennessInstallation => false;
        public object SessionKey => state.SessionKey;
        public JsonNode? Binding => state.Binding;
        public JsonObject Snapshot() => state.Snapshot();
        public Task<JsonObject> Status(CancellationToken token) => state.Status(token);
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => state.Restart(confirmed, token);
        public Task<IDisposable> Acquire(CancellationToken token) => state.Acquire(token);
        public void Dispose() { }
        public Task<Pipeline.HostWorkerReply> Invoke(string id, string name, JsonObject args, bool preview, CancellationToken token)
        {
            string target = (string?)args["target"] ?? name;
            bool write = !preview && (bool?)args["dryRun"] != true && (string?)args["mode"] != "preview";
            if (write) Writes.Add(target);
            var result = (write ? (string?)args["outcome"] : null) switch {
                "throw" => throw new InvalidOperationException("private fixture input"),
                "cancel" => throw new OperationCanceledException("private fixture input"),
                "unknown" => Host.TargetFailure(name, new IOException("Fixture I/O interruption; token=private-fixture-input"), true),
                "refusal" => Host.V4Reject(name, new Error("Fixture rejected.", new PreconditionFailedDetails("fixture", null))),
                "failure" => Host.V4Result(name, null, new Error("Fixture failed.", new InternalErrorDetails(null)),
                    Outcome.Failed, Execution.Completed, Completeness.None),
                _ => Host.V4Result(name, new JsonObject { ["target"] = target }, completed: write)
            };
            return Task.FromResult(new Pipeline.HostWorkerReply(result, write, Binding, null, null));
        }
    }
}
