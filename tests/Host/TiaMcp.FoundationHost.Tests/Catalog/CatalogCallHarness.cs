using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.FoundationHost.Tests;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.PlcWorker;
using TiaMcp.Generation.Planning.Tests;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.Testing;
using TiaMcp.Versioning;
using TiaMcp.Core.Protocol.Locations;
using Engine = TiaMcp.FoundationHost;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Shared;

internal sealed class CatalogCallHarness : IDisposable
{
    private const string DownloadTarget = "192.0.2.10";
    private readonly string root = Path.Combine(DataLocations.Current.OutputRoot, "ce-" + Guid.NewGuid().ToString("N"));
    private readonly DiscoveryFixture fixture;
    private readonly WorkbenchControlHostTests.FakeServer workbench = new();
    internal RecordingWorker Worker { get; }
    internal string Root => root;
    internal IDisposable EnterSession() => fixture.EnterSession();
    internal IReadOnlyList<McpServerTool> Tools => fixture.Tools;
    private readonly string release;
    private int exampleIndex;
    private readonly CatalogExampleFiles files;
    private readonly DataLocations? previousData = DataLocations.OverrideForTests.Value;
    private readonly OnlineTargetSettingsScope targets;

    internal CatalogCallHarness(string release)
    {
        this.release = release;
        Directory.CreateDirectory(root);
        var data = Path.Combine(root, "data");
        DataLocations.OverrideForTests.Value = DataLocations.Resolve(root, data, data, data);
        targets = new OnlineTargetSettingsScope("");
        new PlcTestLibrary(DataLocations.Current.TestLibraryDirectory).Save(PlcTestCaseDocument.Parse(PlcTestLibraryTests.Scenario));
        new PlcTestRunRecord { ReleaseKey = release, HostVersion = "4.0.0.0", Status = "completed" }.Save(DataLocations.Current.TestRunsDirectory);
        Worker = new RecordingWorker(release, GenerationProjectPath.CreationFile(release, Path.Combine(root, "Projects"), "Line1"));
        Directory.CreateDirectory(Path.GetDirectoryName(Worker.Project)!);
        File.WriteAllText(Worker.Project, "");
        files = new(release, root, Worker.Project);
        fixture = new DiscoveryFixture(release, Worker, WorkbenchControlHostTests.Client(workbench));
        Worker.Observations = FoundationHostPorts.CreateServices(Worker, release, () => Worker.Snapshot()["readiness"]!.AsObject(), null);
        Worker.Observations.Roster = () => Tools;
        using var session = fixture.EnterSession();
        Worker.StagingOwner = Host.McpServer.SharedStagingOwner;
        var invoker = (Engine.WorkerToolInvoker)Host.McpServer.ToolInvoker;
        invoker.SetLocalTarget(typeof(Host.EcosystemTools), new Host.EcosystemTools {
            CompanionRun = (_, _, _, _, _) => Task.FromResult(new JsonObject { ["success"] = true, ["exitCode"] = 0,
                ["timedOut"] = false, ["stdout"] = "PLC tools fixture help", ["stderr"] = "", ["outputTruncated"] = false,
                ["dataComplete"] = true, ["effectsMayHaveOccurred"] = false })
        });
        invoker.SetLocalTarget(typeof(Host.RuntimeChannelTools), new Host.RuntimeChannelTools {
            Exchange = (_, _, _, _, _) => new() { ConnectionFailure = TiaMcp.OnlineChannels.Runtime.OpenPipeConnectionFailure.NotFound,
                Error = "Fixture pipe absent." }
        });
    }

    internal async IAsyncEnumerable<(string Operation, JsonObject Arguments)> Bind(McpServerTool tool, bool allOperations = false)
    {
        string name = tool.ProtocolTool.Name;
        var fields = tool.ProtocolTool.InputSchema.GetProperty("properties");
        bool dryRun = fields.TryGetProperty("dryRun", out _);
        bool previewMode = fields.TryGetProperty("mode", out var mode) && (mode.TryGetProperty("default", out var value)
            && value.ToString() == "preview" || mode.TryGetProperty("enum", out var choices) && choices.EnumerateArray().Any(v => v.ToString() == "preview"));
        var classification = TiaMcp.Logic.ModelContextProtocol.ToolMetadata.Find(name)?.Operation;
        bool read = tool.ProtocolTool.Annotations?.ReadOnlyHint == true || classification is "READ" or "OFFLINE";
        var select = allOperations || dryRun || previewMode || read ? static (JsonObject _) => true : ReadOrPreviewSelector(name);
        if (select == null) yield break;
        var usage = await fixture.Call("GetToolUsage", new { toolName = name });
        var data = usage["data"]!;
        var operations = data["operations"]!.AsArray().Select(row => (string)row!["operation"]!);
        var namedExamples = (data["namedExamples"] as JsonArray)?.Select(row => (string)row!) ?? [];
        foreach (string operation in operations.Union(namedExamples, StringComparer.Ordinal).Prepend(""))
        {
            var selected = operation.Length == 0 ? usage : await fixture.Call("GetToolUsage", new { toolName = name, operation });
            var args = selected["data"]?["example"]?["request"]?["params"]?["arguments"]?.DeepClone().AsObject()
                ?? throw new InvalidDataException($"{name}/{operation} has no maintained arguments.");
            if (!select(args)) continue;
            if (dryRun) args["dryRun"] = true;
            if (previewMode) args["mode"] = "preview";
            if (name == "RestartOpennessWorker") args["confirmRestart"] = false;
            var label = operation.Length == 0 ? "(default)" : operation;
            files.Bind(name, args, Path.Combine(root, (++exampleIndex).ToString("x3")));
            Worker.Project = files.BoundProject;
            BindIdentities(name, args);
            yield return (label, args);
        }
    }

    // The protocol hints describe the most destructive action of a mixed tool. Select its read/preview examples by their actual arguments.
    private Func<JsonObject, bool>? ReadOrPreviewSelector(string name) => name switch
    {
        "RestartOpennessWorker" or "PreviewToolCall" => _ => true,
        "GetEnvironmentDiagnostics" => args => (bool?)args["fix"] != true,
        "ManagePlcTestLibrary" => args => (string?)args["action"] is null or "list" or "read" or "listRuns" or "readRun",
        "AuditEngineeringExports" or "ScanPlcSourceAnnotations" or "RenderPlcBlockDocument" => args => !ApprovalOutputTargets.Arguments(name, args).Any(),
        "CallTool" => args => args["name"] is JsonValue target && args["arguments"] is JsonObject nested &&
            Tools.Any(t => t.ProtocolTool.Name == (string)target! && (t.ProtocolTool.Annotations?.ReadOnlyHint == true
                || (bool?)nested["dryRun"] == true || (string?)nested["mode"] == "preview")),
        _ => null
    };

    private void BindIdentities(string name, JsonObject args)
    {
        switch (name)
        {
            case "CleanupStagedImportFiles" when ((string?)args["batchId"])?.StartsWith('<') == true:
                var store = new ImportStagingStore(root, release, Worker.StagingOwner!);
                var staged = store.Stage([new StagedTextFile { FileName = "FC_Add.scl", Kind = "scl",
                    Content = File.ReadAllText(Path.Combine(CatalogExampleFiles.Repository, "content/reference/tool-examples/languages/FC_Add.scl")) }],
                dryRun: false);
                args["batchId"] = staged["batchId"]!.DeepClone();
                break;
            case "DownloadPlc" when ((string?)args["targetIpAddress"])?.StartsWith('<') == true:
                args["targetIpAddress"] = DownloadTarget;
                break;
            case "ManageGenerationArtifacts" when (string?)args["action"] == "cleanup" && System.Text.RegularExpressions.Regex
                .IsMatch((string?)args["artifactId"] ?? "", @"\Agen-[0-9a-f]{64}\z"):
                Directory.CreateDirectory(Path.Combine(DataLocations.Current.Root, "generation/artifacts/staging", (string)args["artifactId"]!));
                break;
            case "ManageStandardPackage" when (string?)args["action"] == "remove":
                var definition = new PlanningFixture(release);
                string idToRemove = (string)args["packageId"]!;
                definition.Emits[0]!["type"] = "lib:" + idToRemove + "/fb.motor@^1";
                var removable = definition.Package(idToRemove);
                string packageDir = Path.Combine(StandardPackageStore.Create().UserRoot, removable.Manifest.Id, removable.Manifest.Version);
                foreach (string entry in removable.FileNames)
                {
                    string file = Path.Combine(packageDir, entry);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllBytes(file, removable.ReadFile(entry));
                }
                break;
            case "ManageStandardPackage" when (string?)args["action"] is "enable" or "disable":
                TiaMcp.Generation.Tests.ComponentLibraryFixture.Install(StandardPackageStore.Create().UserRoot);
                break;
            case "ComparePlcBlockWithLibrary":
                TiaMcp.Generation.Tests.ComponentLibraryFixture.Install(StandardPackageStore.Create().UserRoot);
                break;
            case "BuildPlcPlantModel":
                TiaMcp.Generation.Tests.ComponentLibraryFixture.InstallDemo(StandardPackageStore.Create().UserRoot);
                break;
            case "SearchOfflineHelp":
                string manuals = Directory.CreateDirectory(Path.Combine(DataLocations.Current.Root, "manuals")).FullName;
                File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Manuals", "line-notes.md"), Path.Combine(manuals, "line-notes.md"), true);
                break;
            case "GetGenerationRun" or "PublishGenerationRecord" when Guid.TryParseExact((string?)args["runId"], "N", out var runId):
                string runsRoot = Directory.CreateDirectory(Path.Combine(DataLocations.Current.Root, "generation/runs")).FullName;
                string id = runId.ToString("N");
                string journal = Path.Combine(runsRoot, id + ".jsonl");
                if (File.Exists(journal)) break;
                var plan = new PlanningFixture(release).Build().Plan;
                var row = new JsonObject { ["schema"] = "tiamcp.run/1", ["event"] = "begin", ["utc"] = "2026-10-09T00:00:00Z",
                    ["runId"] = id, ["project"] = Worker.Project, ["release"] = release, ["steps"] = new JsonArray(), ["planId"] = plan.PlanId,
                    ["plan"] = JsonNode.Parse(GenerationDocuments.Canonical(plan)), ["parentRequestId"] = "catalog-fixture" };
                File.WriteAllText(journal, row.ToJsonString() + "\n");
                new GenerationRunStore(runsRoot).Append(id, new JsonObject { ["event"] = "end", ["status"] = "succeeded" });
                break;
        }
    }

    internal sealed record Finding(bool ReachedWorker, string? Problem, string? Code, string Signature, bool BrokenFixture);
    internal Task<Finding> CheckExample(McpServerTool tool, JsonObject args)
        => WithExampleContext(tool, args, () => Check(tool, args, Worker));

    internal async Task<T> WithExampleContext<T>(McpServerTool tool, JsonObject args, Func<Task<T>> invoke)
    {
        if (tool.ProtocolTool.Name == "DownloadPlc" && (string?)args["targetIpAddress"] == DownloadTarget)
        {
            using var listed = new OnlineTargetSettingsScope("target=" + DownloadTarget);
            return await invoke();
        }
        if (tool.ProtocolTool.Name == "RunPlcCompanionTool")
        {
            const string variable = "TIA_MCP_PLC_TOOLS_PYTHON";
            string? previousPython = Environment.GetEnvironmentVariable(variable);
            try
            {
                string marker = Path.Combine(root, "companion-fixture");
                File.WriteAllText(marker, "");
                Environment.SetEnvironmentVariable(variable, marker);
                return await invoke();
            }
            finally { Environment.SetEnvironmentVariable(variable, previousPython); }
        }
        if (tool.ProtocolTool.Name is not ("CheckProductUpdate" or "CleanupStagedImportFiles" or "ListStagedImportFiles" or "StageImportFiles"))
            return await invoke();
        // A selected package without delivery.json refuses the update check before its GitHub HTTP request.
        const string selection = "TiaOpenness.Shared.BundleLayout.v4";
        var previous = AppDomain.CurrentDomain.GetData(selection);
        string previousBase = Host.McpServer.HostBaseDirectory;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "manifest"));
            File.WriteAllText(Path.Combine(root, "manifest", "package-manifest.json"), "{}");
            Host.McpServer.HostBaseDirectory = Path.Combine(root, "runtime", TiaVersionCatalog.Get(Engine.HostConfiguration.ReleaseKey).RuntimeDirectory);
            AppDomain.CurrentDomain.SetData(selection, root);
            return await invoke();
        }
        finally
        {
            Host.McpServer.HostBaseDirectory = previousBase;
            AppDomain.CurrentDomain.SetData(selection, previous);
        }
    }
    internal static async Task<Finding> Check(McpServerTool tool, JsonObject args, RecordingWorker worker)
    {
        string name = tool.ProtocolTool.Name;
        worker.Calls.Clear();
        var schemaError = new InputSchema(tool.ProtocolTool.InputSchema).Validate(JsonSerializer.SerializeToElement(args), "arguments");
        JsonNode? body = null;
        string? problem = null;
        try { body = await ToolHintOnceTests.Invoke(tool, args); }
        catch (Exception error) { problem = error.GetBaseException().Message; }
        var envelope = body as JsonObject;
        var errorBody = envelope?["error"] as JsonObject;
        var code = (string?)errorBody?["code"];
        var problems = new List<string>();
        var signatures = new List<string>();
        void Fail(string signature, string detail)
        {
            signatures.Add(signature);
            problems.Add(detail);
        }
        if (schemaError != null) Fail("schema", schemaError.Message);
        foreach (var call in worker.Calls)
        {
            if (call.NativeWrite) Fail("NativeWrite " + call.Operation, "NativeWrite " + call.Operation);
            if (call.Failure != null) Fail("fixture " + call.Operation, call.Operation + ": " + call.Failure.Message);
        }
        bool normalReply = worker.Calls.All(c => c.Failure == null);
        if (problem != null) Fail("exception", problem);
        if (envelope == null) Fail("envelope", "Missing structured response");
        if ((bool?)envelope?["ok"] == false && string.IsNullOrEmpty(code)) Fail("envelope", "Rejected without a structured error");
        if (code != null && code is not ("PRECONDITION_FAILED" or "UNSUPPORTED_CAPABILITY" or "NOT_FOUND")
            && (code != "OUTCOME_UNKNOWN" || normalReply))
        {
            var parameter = (string?)errorBody?["details"]?["parameter"];
            string message = (string?)errorBody?["message"] ?? "";
            string signature = string.IsNullOrEmpty(parameter) ? code : code + " " + parameter;
            if (code == "INVALID_ARGUMENT" && string.IsNullOrEmpty(parameter)) signature += " " + message;
            if (code == "RESOURCE_UNAVAILABLE" && (string?)errorBody?["details"]?["resource"] is string resource)
            {
                const string prefix = "Expected bundle resource at ";
                int path = message.IndexOf(prefix, StringComparison.Ordinal);
                signature += " " + (path >= 0 ? Path.GetFileName(message[(path + prefix.Length)..]) : resource);
            }
            Fail(signature, message);
        }
        if ((string?)envelope?["meta"]?["outcome"] == "unknown" && normalReply) Fail("meta.outcome=unknown", "meta.outcome=unknown");
        return new(worker.Calls.Count > 0, problems.Count == 0 ? null : name + ": " + string.Join(" | ", problems),
            code, string.Join(" + ", signatures), worker.Calls.Any(c => c.Failure != null));
    }

    public void Dispose()
    {
        try
        {
            fixture.Dispose();
            workbench.Dispose();
            targets.Dispose();
        }
        finally { DataLocations.OverrideForTests.Value = previousData; }
        FixtureDirectory.Delete(root);
    }
}

internal sealed class NoFixtureReply(string operation) : Exception("No fixture reply for " + operation);

internal sealed class RecordingWorker(string release, string project, Action<JsonNode?>? changeReply = null) : IFoundationSessionWorker, Engine.IHostWorker,
    Host.IHostToolServices
{
    internal sealed record Dispatch(string Operation, JsonObject Arguments, bool NativeWrite)
    {
        internal Exception? Failure { get; set; }
    }
    internal List<Dispatch> Calls { get; } = new();
    internal string Project { get; set; } = project;
    internal FoundationHostPorts.Services Observations { get; set; } = null!;
    public object SessionKey { get; } = new();
    public bool Faulted => false;
    public bool Bundled => false;
    public bool SharedSession => false;
    public string ApprovalIdentity => Binding!.ToJsonString();
    public ImportStagingSession? StagingOwner { get; internal set; }
    public IDisposable? EnterRequest(ModelContextProtocol.Server.RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams> request) => null;
    public Task<IDisposable?> AcquireLane(CancellationToken token) => Task.FromResult<IDisposable?>(new Lane());
    public void ActivateLane(IDisposable? lane) { }
    public bool RequiresOpennessInstallation => false;
    public JsonNode? Binding => Snapshot()["binding"];
    public JsonObject Snapshot() => new() { ["readiness"] = new JsonObject { ["ready"] = true },
        ["session"] = new JsonObject { ["isConnected"] = true, ["project"] = Path.GetFileNameWithoutExtension(Project) },
        ["binding"] = new JsonObject { ["identity"] = new JsonObject { ["tiaMajorVersion"] = TiaVersionCatalog.Get(release).MajorVersion,
            ["processId"] = 123, ["processStartUtc"] = "2026-10-09T00:00:00Z", ["projectPath"] = Project,
            ["projectName"] = Path.GetFileNameWithoutExtension(Project), ["generation"] = 1 } } };
    public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(Snapshot());
    public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => confirmed ? throw new InvalidOperationException("Unexpected restart.")
        : Task.FromResult(TiaMcp.Logic.ModelContextProtocol.ResponseMeta.Unstamped(true, ("dryRun", JsonValue.Create(true)), ("worker", Snapshot())));
    public Task<IDisposable> Acquire(CancellationToken token) => Task.FromResult<IDisposable>(new Lane());
    private sealed class Lane : IDisposable { public void Dispose() { } }
    public void Dispose() { } // The pipeline owns the shared staging session.

    public Task<JsonNode?> Observe(string operation, JsonObject arguments, CancellationToken token)
    {
        // The roster and assembly list come from the host. WorkerClient sends native facts via HostObserve.
        if (operation is "tool-names" or "assemblies" || !Engine.ReleaseCatalogData.Releases[release].NativeObservations
                && operation != "session.ValidateAutomationContext")
            return Observations.Observe(operation, arguments, token);
        var request = new JsonObject { ["operation"] = operation, ["arguments"] = arguments.DeepClone() };
        return Task.FromResult(Reply("HostObserve", request, false));
    }

    public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
    {
        // Classify recorded calls independently of the host dispatch decision; simulator reads are judged by their request.
        bool readOnly = operation == "runtime-channels.ExecutePlcSimAdvanced"
            ? (arguments["request"] as JsonObject)?["operation"]?.ToString() is "ReadPlcSimAdvancedTags" or "ReadPlcSimAdvancedInstances"
            : WorkerOperations.IsReadOnly(operation);
        // A preview flag may sit on the dispatch or inside the port request; either one makes the call a preview.
        var nestedDryRun = operation switch {
            "runtime-channels.ExecutePlcSimAdvanced" => arguments["request"]?["arguments"]?["dryRun"],
            "project-lifecycle.ExecuteMultiuserSession" or "project-lifecycle.RetrieveProjectArchive" => arguments["request"]?["DryRun"],
            _ => null
        };
        bool preview = (bool?)arguments["dryRun"] == true || (bool?)nestedDryRun == true;
        bool nativeWrite = !readOnly && !preview && !PlcCrossReferenceAnalysis.IsAnalysisExport(operation, arguments);
        return Task.FromResult(Reply(operation, arguments, nativeWrite));
    }

    public Task<Engine.HostWorkerReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token)
    {
        var result = Reply(name, arguments, !preview);
        return Task.FromResult(new Engine.HostWorkerReply(Host.McpServer.V4Result(name, result!.AsObject(), completed: true), false, Binding, null, null));
    }

    private JsonNode? Reply(string operation, JsonObject arguments, bool nativeWrite)
    {
        var call = new Dispatch(operation, arguments.DeepClone().AsObject(), nativeWrite);
        Calls.Add(call);
        try
        {
            var reply = CatalogWorkerReplies.Create(operation, arguments, release, Project);
            changeReply?.Invoke(reply);
            WorkerProtocol.ValidateExchangeResult(operation, arguments, reply);
            return reply;
        }
        catch (Exception failure) { call.Failure = failure; throw; }
    }
}
