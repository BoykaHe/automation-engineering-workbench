using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.McpSdk;
using TiaMcp.Shared;
using Xunit;
using Data = TiaMcp.FoundationHost.ReleaseCatalogData;

public sealed class NextStepTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Project = "C:/Projects/original.ap21";
    private static readonly string Hash = new('b', 64);

    private sealed class SessionWorker(bool connected, int? processId, string? project) : IHostWorker
    {
        public bool Faulted => false;
        public JsonNode? Binding => null;
        public object SessionKey { get; } = new();
        public JsonObject Snapshot() => new() { ["sessionState"] = new JsonObject { ["connected"] = connected,
            ["binding"] = processId == null ? null : new JsonObject { ["identity"] = new JsonObject {
                ["processId"] = processId, ["projectPath"] = project } } } };
        public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(Snapshot());
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new NotSupportedException();
        public Task<IDisposable> Acquire(CancellationToken token) => throw new NotSupportedException();
        public Task<HostWorkerReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token)
            => throw new NotSupportedException();
        public void Dispose() { }
    }

    private static RequestContext<CallToolRequestParams> Request(string name, object args) =>
        new(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new CallToolRequestParams {
            Name = name, Arguments = JsonSerializer.SerializeToElement(args).Deserialize<Dictionary<string, JsonElement>>() });

    private static CallToolResult Reply(string tool, JsonObject data, bool ok = true, string outcome = "succeeded", JsonObject? paging = null,
        string completeness = "complete")
    {
        var body = new JsonObject { ["schemaVersion"] = 4, ["ok"] = ok, ["data"] = data, ["error"] = null,
            ["meta"] = new JsonObject { ["tool"] = tool, ["outcome"] = outcome, ["completeness"] = completeness,
                ["paging"] = paging } };
        return new CallToolResult { IsError = !ok, StructuredContent = StructuredContentBoundary.ToElement(body),
            Content = new[] { new TextContentBlock { Text = body.ToJsonString() } } };
    }

    private static (JsonObject Body, JsonObject? Step) Attach(string tool, JsonObject data, object args, bool ok = true, string outcome = "succeeded",
        bool viaCallTool = false, bool connected = true, int? processId = 123, string? project = Project, JsonObject? paging = null,
        string completeness = "complete", bool lite = false)
    {
        using var worker = new SessionWorker(connected, processId, project);
        using var foundation = new FakeWorker();
        var shared = LegacyHostToolRegistry.Create(foundation, "21", false, hostPorts: false);
        using var pipeline = new ToolHostPipeline("21", worker, shared);
        using var session = pipeline.EnterSession();
        if (lite)
        {
            HostConfiguration.Current.IsLiteProfile = () => true;
            HostConfiguration.Current.LiteToolNames = new HashSet<string> { "ImportPlcBlock" };
        }
        Tool Declaration(string name) => pipeline.Tools.Single(entry => entry.ProtocolTool.Name == name).ProtocolTool;
        var result = viaCallTool
            ? NextStep.Attach(Reply(tool, data, ok, outcome, paging, completeness), Request("CallTool", new { name = tool, arguments = args }),
                Declaration("CallTool"))
            : NextStep.Attach(Reply(tool, data, ok, outcome, paging, completeness), Request(tool, args), Declaration(tool));
        var body = result.Structured()!.AsObject();
        Assert.Equal(body.ToJsonString(), ((TextContentBlock)result.Content.Single()).Text);
        return (body, body["data"]![NextStep.Field] as JsonObject);
    }

    private static JsonObject Plan() => new() { ["planHash"] = Hash, ["dryRun"] = true,
        ["targetIdentity"] = new JsonObject { ["identity"] = new JsonObject { ["projectPath"] = Project } } };

    [Theory, InlineData(false), InlineData(true)]
    public void A_preview_carries_the_apply_call_with_its_hash_and_project(bool viaCallTool)
    {
        var (body, step) = Attach("CreateDevice", Plan(), new { typeIdentifier = "OrderNumber:X", dryRun = true }, viaCallTool: viaCallTool);
        Assert.Equal("CreateDevice", (string?)step!["tool"]);
        Assert.Equal($$"""{"dryRun":false,"expectedPlanHash":"{{Hash}}","expectedProjectFile":"{{Project}}"}""", step["arguments"]!.ToJsonString());
        Assert.True((bool?)step["keepOtherArguments"]);
        // The confirmation stays the caller's decision.
        Assert.Equal("""["confirm"]""", step["confirm"]!.ToJsonString());
        Assert.Contains("Workbench still asks for approval", (string?)step["note"]);
        Assert.Equal(new[] { "schemaVersion", "ok", "data", "error", "meta" }, body.Select(pair => pair.Key));
        Assert.Equal(new[] { "tool", "outcome", "completeness", "paging" }, body["meta"]!.AsObject().Select(pair => pair.Key));
    }

    [Fact]
    public void Caller_arguments_never_enter_the_hint()
    {
        var (_, step) = Attach("CreateDevice", Plan(), new { deviceName = "secret-value", dryRun = true });
        Assert.DoesNotContain("secret-value", step!.ToJsonString());
    }

    [Fact]
    public void The_single_import_hash_is_read_from_its_evidence_and_the_project_from_the_session()
    {
        var (_, step) = Attach("ImportPlcBlock", new JsonObject { ["evidence"] = new JsonObject { ["planHash"] = Hash } },
            new { softwarePath = "PLC_1", groupPath = "", importPath = "C:/x.xml" });
        Assert.Equal(Hash, (string?)step!["arguments"]!["expectedPlanHash"]);
        Assert.Equal(Project, (string?)step["arguments"]!["expectedProjectFile"]);
    }

    [Fact]
    public void An_export_preview_fills_the_inventory_hash()
    {
        var (_, step) = Attach("ExportPlcBlocks", new JsonObject { ["inventoryHash"] = Hash }, new { softwarePath = "PLC_1", dryRun = true });
        Assert.Equal(Hash, (string?)step!["arguments"]!["expectedInventoryHash"]);
    }

    [Theory, InlineData(2), InlineData(200)]
    public void A_directory_import_fills_a_short_order_and_names_a_long_one(int files)
    {
        var data = Plan();
        data["items"] = new JsonArray(Enumerable.Range(0, files).Select(i => (JsonNode)new JsonObject { ["target"] = $"Block_{i}.xml" }).ToArray());
        var (_, step) = Attach("ImportPlcProgramFromDirectory", data, new { softwarePath = "PLC_1", sourceDir = "C:/x" });
        Assert.InRange(Encoding.UTF8.GetByteCount(step!.ToJsonString()), 1, NextStep.ByteLimit);
        if (files == 2) Assert.Equal("""["Block_0.xml","Block_1.xml"]""", step["arguments"]!["importOrder"]!.ToJsonString());
        else
        {
            Assert.Null(step["arguments"]!["importOrder"]);
            Assert.StartsWith("importOrder", (string?)step["copyFromPreview"]![0]);
        }
    }

    [Fact]
    public void No_hint_follows_an_unknown_refused_blocked_unbound_or_applied_call()
    {
        JsonObject With(string key, JsonNode value) { var data = Plan(); data[key] = value; return data; }
        object preview = new { dryRun = true };
        Assert.Null(Attach("CreateDevice", Plan(), preview, ok: false, outcome: "unknown").Step);
        Assert.Null(Attach("CreateDevice", Plan(), preview, outcome: "unknown").Step);
        Assert.Null(Attach("CreateDevice", Plan(), preview, ok: false, outcome: "rejected-before-operation").Step);
        Assert.Null(Attach("CreateDevice", Plan(), new { dryRun = false }).Step);
        Assert.Null(Attach("CreateDevice", With("applyBlocked", true), preview).Step);
        Assert.Null(Attach("CreateDevice", With("targetBound", false), preview).Step);
        Assert.Null(Attach("CreateDevice", With("canApply", false), preview).Step);
        Assert.Null(Attach("CreateDevice", With("readOnlyInvocation", true), preview).Step);
        Assert.Null(Attach("CreateDevice", new JsonObject(), preview).Step);
        Assert.Null(Attach("GetProjectTree", Plan(), new { }).Step);
    }

    [Fact]
    public void A_hint_that_would_not_fit_is_left_out()
    {
        var long_ = new string('p', NextStep.ByteLimit);
        Assert.Null(Attach("CreateDevice", new JsonObject { ["planHash"] = Hash, ["projectFile"] = long_ }, new { dryRun = true }).Step);
        var full = Plan(); full["text"] = new string('x', TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.ResolvedMaxResponseChars());
        Assert.Null(Attach("CreateDevice", full, new { dryRun = true }).Step);
    }

    [Fact]
    public void A_preview_that_was_only_partly_reviewed_has_no_hint()
    {
        object args = new { softwarePath = "PLC_1", dryRun = true };
        JsonObject Page(int offset, bool complete) => new() { ["mode"] = "offset", ["offset"] = offset, ["complete"] = complete };
        JsonObject Data() => new() { ["inventoryHash"] = Hash };
        Assert.NotNull(Attach("ExportPlcTypes", Data(), args, paging: Page(0, true)).Step);
        Assert.Null(Attach("ExportPlcTypes", Data(), args, paging: Page(0, false)).Step);
        Assert.Null(Attach("ExportPlcTypes", Data(), args, paging: Page(32, true)).Step);
        Assert.Null(Attach("ExportPlcTypes", Data(), args, completeness: "partial").Step);
    }

    [Fact]
    public void An_empty_plan_has_no_hint()
    {
        JsonObject Sync(int? objects) { var data = new JsonObject { ["planHash"] = Hash, ["items"] = new JsonArray("FB | skipped"),
            ["evidence"] = new JsonObject { ["wouldVerify"] = 0 } }; if (objects != null) data["evidence"]!["wouldSynchronize"] = objects; return data; }
        Assert.NotNull(Attach("SynchronizeVersionControlWorkspace", Sync(1), new { dryRun = true }).Step);
        Assert.Null(Attach("SynchronizeVersionControlWorkspace", Sync(null), new { dryRun = true }).Step);
        var none = Plan(); none["items"] = new JsonArray();
        Assert.Null(Attach("ImportPlcProgramFromDirectory", none, new { softwarePath = "PLC_1", sourceDir = "C:/x" }).Step);
    }

    [Theory, InlineData(0), InlineData(1)]
    public void A_move_into_the_present_group_has_no_hint(int planned)
    {
        // The reply PlcToolContract.Map builds from the adapter's move preview.
        var data = new JsonObject { ["summary"] = "Move preview; no export, import or deletion.", ["evidence"] = new JsonObject {
            ["planHash"] = Hash, ["dryRun"] = true, ["operationSuccess"] = true, ["mayHaveChanged"] = false, ["plannedChangeCount"] = planned,
            ["projectFile"] = Project } };
        var step = Attach("MovePlcBlockToGroup", data, new { softwarePath = "PLC_1", blockName = "FC_A", targetGroupPath = "G", dryRun = true }).Step;
        Assert.Equal(planned == 0, step == null);
    }

    [Theory, InlineData("SetUnifiedRuntimeSettings"), InlineData("SetUnifiedGlobalScript")]
    public void A_required_preview_token_is_filled_or_there_is_no_hint(string tool)
    {
        object args = new { softwarePath = "HMI_1", expectedProject = "original", dryRun = true };
        Assert.Null(Attach(tool, Plan(), args).Step);
        var data = Plan(); data["evidence"] = new JsonObject { ["previewToken"] = "content-token" };
        Assert.Equal("content-token", (string?)Attach(tool, data, args).Step!["arguments"]!["previewToken"]);
        // An apply comparison that is neither filled nor supplied leaves the call incomplete.
        Assert.Null(Attach(tool, data.DeepClone().AsObject(), new { softwarePath = "HMI_1", dryRun = true }).Step);
    }

    [Fact]
    public void A_tool_outside_the_served_profile_is_called_through_CallTool()
    {
        Assert.Equal("CallTool", (string?)Attach("CreateDevice", Plan(), new { dryRun = true }, viaCallTool: true, lite: true).Step!["via"]);
        Assert.Null(Attach("ImportPlcBlock", Plan(), new { dryRun = true }, lite: true).Step!["via"]);
        Assert.Null(Attach("CreateDevice", Plan(), new { dryRun = true }).Step!["via"]);
    }

    [Theory, InlineData("createFromFile", "confirm"), InlineData("deleteGroup", "confirmDelete,confirm"), InlineData("delete", "confirmDelete")]
    public void Only_the_flags_that_the_action_needs_are_listed(string action, string flags)
    {
        var step = Attach("ManagePlcExternalSources", Plan(), new { softwarePath = "PLC_1", action, name = "Source" }).Step!;
        Assert.Equal(flags, string.Join(",", step["confirm"]!.AsArray().Select(flag => (string?)flag)));
        Assert.Null(Attach("ManagePlcTableEntries", Plan(), new { action = "createTable" }).Step!["confirm"]);
    }

    [Fact]
    public void A_simulator_download_needs_no_physical_confirmation()
    {
        var data = Plan(); data["plannedChanges"] = new JsonObject { ["confirmPhysicalTarget"] = false }; data["requiresPhysicalConfirmation"] = false;
        var step = Attach("DownloadPlc", data, new { softwarePath = "PLC_1" }).Step!;
        Assert.False((bool?)step["arguments"]!["dryRun"]);
        Assert.Null(step["confirm"]);
    }

    // Walks every tool with a confirmation flag and compares the hint with what the flag really does to the plan hash.
    [Theory, MemberData(nameof(Releases))]
    public async Task Every_confirmation_flag_in_the_plan_hash_leads_to_a_new_preview(string release)
    {
        using var fixture = new CatalogCallHarness(release);
        var again = new HashSet<string>(StringComparer.Ordinal);
        var apply = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in fixture.Tools)
        {
            string name = tool.ProtocolTool.Name;
            var flags = tool.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name)
                .Where(property => property.StartsWith("confirm", StringComparison.Ordinal)).ToArray();
            if (flags.Length == 0) continue;
            await foreach (var (operation, bound) in fixture.Bind(tool, allOperations: true))
            {
                var args = bound.DeepClone().AsObject();
                foreach (string flag in flags) args.Remove(flag);
                Task<JsonNode> Preview() => fixture.WithExampleContext(tool, args, () => ToolHintOnceTests.Invoke(tool, args));
                var first = await Preview();
                if (first["data"]?[NextStep.Field] is not JsonObject step || step["confirm"] is not JsonArray needed) continue;
                foreach (var flag in needed) args[(string)flag!] = true;
                var second = await Preview();
                string label = $"{release} {name}/{operation}";
                Assert.True((bool?)second["ok"], label + ": " + second);
                static string? PlanHash(JsonNode reply) => (string?)(reply["data"]!["planHash"] ?? reply["data"]!["inventoryHash"]
                    ?? reply["data"]!["evidence"]?["planHash"]);
                bool hashed = PlanHash(first) != PlanHash(second);
                Assert.True(hashed == (bool?)step["arguments"]!["dryRun"], label + ": " + step);
                Assert.Equal(!hashed, step["arguments"]!.AsObject().Any(pair => pair.Key.EndsWith("Hash", StringComparison.Ordinal)));
                var confirmed = second["data"]![NextStep.Field]!;
                Assert.False((bool?)confirmed["arguments"]!["dryRun"], label);
                Assert.Null(confirmed["confirm"]);
                (hashed ? again : apply).Add(name);
            }
        }
        output.WriteLine($"{release}: new preview: {string.Join(", ", again.Order())}; apply: {string.Join(", ", apply.Order())}");
        string[] expected = release switch {
            "14sp1" => [],
            "15.1" or "16" => ["DownloadPlc", "ManageOnlineDriveFunctions"],
            _ => ["DownloadPlc", "ManageOnlineDriveFunctions", "ManagePlcTableEntries"] };
        Assert.Equal(expected, again.Order(StringComparer.Ordinal));
        Assert.Contains("ImportPlcBlock", apply);
    }

    private static JsonObject Processes(params (int Id, string? Project)[] rows) => new() { ["processes"] = new JsonArray(rows.Select(row =>
        (JsonNode)new JsonObject { ["processId"] = row.Id, ["projectPath"] = row.Project }).ToArray()) };

    [Fact]
    public void An_unconnected_session_is_led_to_the_only_running_instance()
    {
        var ready = new JsonObject { ["recommendedNextTool"] = "ConnectPortal" };
        Assert.Equal("ListPortalProcessProjects",
            (string?)Attach("InitializeEnvironment", ready, new { }, connected: false, processId: null).Step!["tool"]);
        Assert.Null(Attach("InitializeEnvironment", ready.DeepClone().AsObject(), new { }).Step);
        Assert.Null(Attach("InitializeEnvironment", new JsonObject { ["recommendedNextTool"] = "(install TIA Portal)" }, new { },
            connected: false, processId: null).Step);

        var step = Attach("ListPortalProcessProjects", Processes((77, Project)), new { }, connected: false, processId: null).Step!;
        Assert.Equal("ConnectPortal", (string?)step["tool"]);
        Assert.Equal("""{"processId":77}""", step["arguments"]!.ToJsonString());
        Assert.Equal("""{"tool":"AttachOpenProject","arguments":{"projectName":"original","expectedProjectFile":"C:/Projects/original.ap21"}}""",
            step["then"]!.ToJsonString());
        // Several instances are the user's choice.
        Assert.Null(Attach("ListPortalProcessProjects", Processes((77, Project), (78, null)), new { }, connected: false, processId: null).Step);
        Assert.Null(Attach("ListPortalProcessProjects", Processes(), new { }, connected: false, processId: null).Step);
    }

    [Fact]
    public void A_connected_session_without_a_project_is_led_to_the_project_of_its_instance()
    {
        var rows = Processes((77, "C:/Projects/other.ap21"), (123, Project));
        var step = Attach("ListPortalProcessProjects", rows, new { }, project: null).Step!;
        Assert.Equal("AttachOpenProject", (string?)step["tool"]);
        Assert.Equal(Project, (string?)step["arguments"]!["expectedProjectFile"]);
        Assert.Null(Attach("ListPortalProcessProjects", rows.DeepClone().AsObject(), new { }).Step);
    }

    [Fact]
    public async Task A_served_preview_carries_the_hint_and_the_hinted_hash_is_the_previewed_one()
    {
        using var worker = new SessionWorker(true, 123, Project);
        using var foundation = new FakeWorker();
        var shared = LegacyHostToolRegistry.Create(foundation, "21", false, hostPorts: false);
        using var pipeline = new ToolHostPipeline("21", worker, shared);
        var tool = pipeline.Tools.Single(entry => entry.ProtocolTool.Name == "DeletePlcExternalSource");
        var body = (await tool.InvokeAsync(Request("DeletePlcExternalSource",
            new { softwarePath = "PLC", externalSourceName = "Source.scl", groupPath = "", dryRun = true }))).Structured()!;
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal((string?)body["data"]!["planHash"], (string?)body["data"]![NextStep.Field]!["arguments"]!["expectedPlanHash"]);
    }

    public static TheoryData<string> Releases() => new(Data.Releases.Keys);

    [Theory, MemberData(nameof(Releases))]
    public void Instructions_keep_every_hard_rule_in_a_short_list(string release)
    {
        string text = Data.Releases[release].Instructions;
        Assert.InRange(text.Split('\n').Length, 20, 35);
        Assert.InRange(Encoding.UTF8.GetByteCount(text), 1, 2800);
        Assert.DoesNotContain('\r', text);
        foreach (string rule in new[] { "Attach first,", "Offline first.", "Preview first.", "You cannot approve them.",
            "After OUTCOME_UNKNOWN never repeat the call.", "By default WRITE", "offline values, not process values",
            "switches.approval.readOnly=true only means that you cannot change the approval switch.", "Every registered tool can be called.",
            "expectedInventoryHash", "expectedProjectFile", "required confirm flags", "never as JSON-encoded strings" })
            Assert.Contains(rule, text);
        Assert.Equal(3, text.Split('\n').Count(line => line.Length > 2 && char.IsDigit(line[0]) && line[1] == '.'));
        // Every tool that the text names exists in this release.
        var registered = TiaMcp.Logic.ToolUsageCatalog.ProfileEntries(release).Select(row => (string)row!["currentName"]!)
            .Append("GetCallResult").ToHashSet(StringComparer.Ordinal);
        var known = Data.Releases.Keys.SelectMany(key => TiaMcp.Logic.ToolUsageCatalog.ProfileEntries(key))
            .Select(row => (string)row!["currentName"]!).ToHashSet(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match word in System.Text.RegularExpressions.Regex.Matches(text, @"\b[A-Z][A-Za-z0-9]+\b"))
            if (known.Contains(word.Value)) Assert.Contains(word.Value, registered);
    }
}
