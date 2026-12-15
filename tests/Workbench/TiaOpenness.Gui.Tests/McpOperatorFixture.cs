using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaOpenness.Gui.Services;
using TiaMcp.Core.Protocol;
using SdkMcpServer = global::ModelContextProtocol.Server.McpServer;
using TiaMcp.McpSdk;

namespace TiaOpenness.Gui.Tests;

internal sealed class McpOperatorFixture : IAsyncDisposable
{
    internal static string RepositoryRoot {
        get {
            var path = new DirectoryInfo(AppContext.BaseDirectory); while (path != null && !File.Exists(Path.Combine(path.FullName, "CLAUDE.md"))) path = path
                .Parent; return path?.FullName ?? throw new IOException("Repository root not found.");
        }
    }
    internal readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "tia-mcp-operator-fixture-" + Guid.NewGuid().ToString("N")));
    internal readonly string Key = Guid.NewGuid().ToString("N");
    internal readonly List<(string Name, JsonObject Arguments)> Calls = [];
    internal readonly List<string> Actions = [];
    internal readonly TaskCompletionSource<bool> Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource<bool> Approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource stopping = new();
    private readonly List<Task> connections = [];
    private readonly JsonObject state;
    internal readonly OperatorHost Host;
    internal bool HoldApproval, RejectPreview, RejectApply;
    internal IReadOnlyDictionary<string, string> Presets = new Dictionary<string, string>();
    internal bool CandidatePolicies;
    internal string? VciRefreshMessage;
    internal bool VciUnknownRows;
    internal bool GenerationRunActive;
    internal bool MissingCreationPlanHash;
    internal readonly HashSet<string> Refused = [];
    // details.condition of a refused call, for example openness-access-denied.
    internal string RefusalCondition = "fixture";
    internal string? RefusalCategory;
    internal JsonObject? RefusalEnvironment;
    // The host answers, but no TIA Portal process is visible to it.
    internal bool NoProcesses;
    // Runs when a tool call arrives, before its answer.
    internal Action<string>? Invoked;
    private readonly Dictionary<string, JsonObject> schemas = [];
    internal Action<ApprovalRequest>? ApprovalRequested;
    internal string? HandshakeError;
    internal string? ReturnedKey;
    internal int ExecutedWrites;
    internal SdkMcpServer? Server;
    internal Action<McpServerOptions>? ConfigureServer;
    private readonly List<SdkMcpServer> servers = [];
    internal FakeOwnedHost? Owner;
    internal ProcessStartInfo? Start;
    internal McpOperatorFixture(string release = "19")
    {
        Directory.CreateDirectory(Path.Combine(Root, "run", "hosts"));
        using var current = Process.GetCurrentProcess();
        Host = new(current.Id, current.StartTime.ToUniversalTime().Ticks, release, "fixture", Path.Combine(Root, "run", "hosts", "host.json"))
            { Transport = "stdio" };
        state = new() { ["sessionKey"] = Key, ["releaseKey"] = release, ["revision"] = 1L, ["owner"] = "mcp",
            ["participants"] = new JsonObject { ["mcpClient"] = "fixture AI", ["mcpClientVerified"] = false, ["workbench"] = 0 },
            ["worker"] = new JsonObject { ["pid"] = 123, ["generation"] = 1, ["state"] = "idle" },
            ["binding"] = null, ["lane"] = null, ["sessionState"] = new JsonObject { ["unsettled"] = new JsonArray() }, ["approvalEnabled"] = true,
                ["recentCalls"] = new JsonArray() };
        Publish();
    }
    // Publish like HostRegistration (temporary file, then replace). The client polls this file, so a replace can meet its
    // short read; retry that sharing violation briefly instead of failing the test on the fixture's own timing. As in
    // HostRegistration, MoveFileEx reports a destination the reader still holds open as access denied (error 5) as well.
    private void Publish()
    {
        var json = new JsonObject { ["version"] = 1, ["releaseKey"] = Host.ReleaseKey, ["pid"] = Host.Pid, ["startTicks"] = Host.StartTicks,
            ["pipeName"] = Host.PipeName, ["transport"] = Host.Transport, ["sessions"] = new JsonArray(state.DeepClone()) }.ToJsonString();
        var temporary = Host.RegistrationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, json);
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(temporary, Host.RegistrationPath, overwrite: true); return; }
            catch (Exception error) when ((error is IOException || error is UnauthorizedAccessException && (error.HResult & 0xffff) == 5)
                && attempt < 100) { Thread.Sleep(10); }
        }
    }
    internal McpSessionClient Client(FakeOwnedHost? owner = null, HostLifecycleTiming? timing = null)
    {
        var created = new McpSessionClient(RepositoryRoot, Root, Connect, start =>
        { Start = start; return Owner = owner ?? new FakeOwnedHost(Host.Pid); }, timing);
        lock (clients) clients.Add(created);
        return created;
    }
    // Every client handed out; a binding notice is awaited in each one attached to this session before the call replies.
    private readonly List<McpSessionClient> clients = [];
    private Task<Stream> Connect(OperatorHost host, CancellationToken token)
    {
        var left = new Pipe(); var right = new Pipe();
        Stream server = new Duplex(left.Reader.AsStream(), right.Writer.AsStream());
        Stream client = new Duplex(right.Reader.AsStream(), left.Writer.AsStream());
        connections.Add(Serve(server));
        return Task.FromResult(client);
    }
    private async Task Serve(Stream stream)
    {
        using (stream)
        {
            try
            {
                var request = await OperatorProtocol.Read<OperatorHandshake>(stream, stopping.Token);
                Actions.Add(request.Action);
                if (request.Action != "list") { state["participants"]!["workbench"] = 1; state["revision"] = (long)state["revision"]! + 1; Publish(); }
                await OperatorProtocol.Write(stream, new OperatorHandshakeResult { Accepted = HandshakeError == null, Error = HandshakeError,
                    SessionKey = request.Action == "list" ? null : ReturnedKey ?? Key, Sessions = [(JsonObject)state.DeepClone()] }, stopping.Token);
                if (request.Action == "list" || HandshakeError != null) return;
                var tools = new McpServerPrimitiveCollection<McpServerTool>();
                var baseline = JsonNode
                    .Parse(File.ReadAllText(Path.Combine(RepositoryRoot, "manifest", "contracts", "v4", "baseline", Host.ReleaseKey + ".json")))!;
                foreach (var definition in baseline["tools"]!.AsArray().OfType<JsonObject>())
                {
                    string name = (string)definition["name"]!;
                    JsonElement schema = CandidatePolicies ? CandidateSchema(name) ?? JsonSerializer.SerializeToElement(definition["inputSchema"])
                        : JsonSerializer.SerializeToElement(definition["inputSchema"]);
                    schemas[name] = JsonNode.Parse(schema.GetRawText())!.AsObject();
                    tools.Add(new FixtureTool(new Tool { Name = name,
                        InputSchema = TiaMcp.Logic.V4.ParameterPresets.Schema(name, schema, Presets) }, this));
                }
                var options = new McpServerOptions {
                    ServerInfo = new() { Name = "operator fixture", Version = "1" }, Capabilities = new() { Tools = new() }, ToolCollection = tools };
                ConfigureServer?.Invoke(options);
                await using var server = SdkMcpServer.Create(new StreamServerTransport(stream, stream, "fixture"), options);
                Server = server;
                lock (servers) servers.Add(server);
                try { await server.RunAsync(stopping.Token); }
                finally { lock (servers) servers.Remove(server); }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
            { System.Diagnostics.Trace.TraceInformation("Fixture connection ended: {0}", error.GetType().Name); }
        }
    }
    internal async Task Notify(Action<JsonObject> change)
    {
        change(state); state["revision"] = (long)state["revision"]! + 1; Publish();
        if (Server != null) await Server.SendNotificationAsync(OperatorProtocol.SessionStateNotification, state.DeepClone(), cancellationToken: stopping.Token);
        // Every attached client hears the notice, not only the last connection.
        SdkMcpServer[] others; lock (servers) others = servers.Where(server => server != Server).ToArray();
        foreach (var other in others)
        {
            // A connection that closed meanwhile must not fail the notice for the others.
            try { await other.SendNotificationAsync(OperatorProtocol.SessionStateNotification, state.DeepClone(), cancellationToken: stopping.Token); }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            { System.Diagnostics.Trace.TraceInformation("Fixture notice skipped a closed connection: {0}", error.GetType().Name); }
        }
    }
    internal JsonObject Snapshot() => (JsonObject)state.DeepClone();
    // The worker reports the project file as the file system spells it, whatever spelling opened it.
    private static string WorkerSpelling(string path)
    {
        string absolute = TiaMcp.Adapters.Contracts.ProjectFileIdentity.AbsoluteFile(path.Replace('/', '\\'));
        return new[] { @"D:\fixture\Line.ap19", @"D:\fixture\Other.ap19" }
            .FirstOrDefault(known => string.Equals(known, absolute, StringComparison.OrdinalIgnoreCase)) ?? absolute;
    }
    // DeferBindingNotice holds the notice of an attach or open until the test releases it, so the host replies before it notifies.
    internal bool DeferBindingNotice;
    // A spelling of the opened file that no lexical rule maps to the typed one, such as an 8.3 alias.
    internal string? OpenedFileAlias;
    // A second workspace listed after "git", for selection tests.
    internal string? SecondWorkspace;
    private Action<JsonObject>? deferredBinding;
    internal (Func<string, JsonObject, bool> When, Action<JsonObject> Change)? RebindAfter;
    // A whole ConnectProjectToWorkspace envelope for the preview (false) or the apply (true), in the host's reply format.
    internal Func<bool, JsonObject>? ConnectReply;
    // The same for SynchronizeVersionControlWorkspace.
    internal Func<bool, JsonObject>? SyncReply;
    private async Task Rebind(Action<JsonObject> change, CancellationToken token)
    {
        if (DeferBindingNotice) { deferredBinding = change; return; }
        await Notify(change);
        // Notice before reply: wait until every client attached to this session holds the notice, the calling one included,
        // so the test does not depend on the order in which the SDK dispatches the notification and the reply.
        long expected = (long)state["revision"]!;
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            McpSessionClient[] lagging;
            lock (clients) lagging = clients.Where(client => client.SessionKey == Key && !(client.State?["revision"] is JsonValue applied
                && applied.TryGetValue<long>(out long revision) && revision >= expected)).ToArray();
            if (lagging.Length == 0) return;
            if (DateTime.UtcNow > limit)
                throw new TimeoutException($"{lagging.Length} client(s) of session {Key} did not apply binding revision {expected}.");
            await Task.Delay(5, token);
        }
    }
    internal Task ReleaseBindingNotice() => Notify(Interlocked.Exchange(ref deferredBinding, null)
        ?? throw new InvalidOperationException("No binding notice is held."));
    internal void BindProject()
    {
        state["binding"] = new JsonObject { ["processId"] = 123, ["projectFile"] = @"D:\fixture\Line.ap19", ["bindingEpoch"] = 1 };
        Publish();
    }
    // Frozen test inputs from archive/safev4-candidates retain the client's schema-negotiation coverage.
    private static JsonElement? CandidateSchema(string tool)
    {
        using var stream = typeof(McpOperatorFixture).Assembly.GetManifestResourceStream("TiaOpenness.Gui.Tests.McpReviewedSchemas.json")!;
        using var schemas = JsonDocument.Parse(stream);
        return schemas.RootElement.TryGetProperty(tool, out var schema) ? schema.Clone() : null;
    }
    private async ValueTask<CallToolResult> Invoke(string name, CallToolRequestParams request, CancellationToken token)
    {
        var arguments = JsonSerializer.SerializeToNode(request.Arguments)!.AsObject();
        var schema = schemas[name];
        var names = TiaMcp.Logic.V4.ParameterPresets.Names(name, JsonSerializer.SerializeToElement(schema), Presets);
        if (TiaMcp.Logic.V4.ParameterPresets.Refusal(name, arguments, names, Presets) is { } presetError)
        {
            var refusal = Envelope(name, new(), "INVALID_ARGUMENT");
            refusal.EditStructured(body => body["error"] = JsonNode.Parse(TiaMcp.Core.Protocol.V4.V4Json.Serialize(presetError)));
            refusal.Content = [new TextContentBlock { Text = refusal.Structured()!.ToJsonString() }];
            return refusal;
        }
        foreach (string parameter in names.Where(parameter => TiaMcp.Logic.V4.ParameterPresets.PlcTarget(name, parameter, arguments)))
            arguments[parameter] = TiaMcp.Logic.V4.ParameterPresets.Value(Presets, parameter);
        if (arguments.Any(a => schema["properties"]?[a.Key] == null)
            || (schema["required"] as JsonArray ?? new()).Any(field => !arguments.ContainsKey((string)field!)))
            throw new InvalidDataException("Fixture request does not satisfy the advertised schema for " + name);
        lock (Calls) Calls.Add((name, arguments));
        Invoked?.Invoke(name);
        bool preview = (bool?)arguments["dryRun"] == true || (string?)arguments["mode"] == "preview",
            apply = (bool?)arguments["dryRun"] == false || (string?)arguments["mode"] == "apply";
        if (apply && schema["properties"]?["expectedPlanHash"] != null && (string?)arguments["expectedPlanHash"] != new string('a', 64))
            throw new InvalidDataException("The apply request did not preserve the reviewed plan hash.");
        if (Refused.Contains(name)) return Envelope(name, new(), "PRECONDITION_FAILED", RefusalCondition);
        if (apply)
        {
            if (GenerationRunActive) return Envelope(name, new(), "PRECONDITION_FAILED", "generation-run-active");
            if (HoldApproval) ApprovalRequested?.Invoke(FeaturePageFixtures.Request("panel-call") with { Actor = "workbench",
                ParametersJson = arguments.ToJsonString(),
                OperatorCallId = Guid.NewGuid().ToString("N"), Deadline = DateTimeOffset.UtcNow.AddMinutes(1), TimeoutSeconds = 60 });
            Pending.TrySetResult(true);
            if (HoldApproval && !await Approval.Task.WaitAsync(token)) return Envelope(name, new(), "ACCESS_DENIED");
            if (RejectApply) return Envelope(name, new(), "PLAN_STALE");
            ExecutedWrites++;
        }
        if (preview && RejectPreview) return Envelope(name, new(), "PRECONDITION_FAILED");
        JsonObject data = name switch
        {
            "ImportPlcBlock" or "ImportPlcType" or "ImportPlcTagTable" when preview => new() {
                ["evidence"] = new JsonObject { ["planHash"] = new string('a', 64) } },
            "CreateVersionControlWorkspace" when preview => new() {
                ["plannedChanges"] = new JsonObject { ["workspaceName"] = arguments["workspaceName"]?.DeepClone(),
                    ["folderPath"] = arguments["folderPath"]?.DeepClone() },
                ["planHash"] = MissingCreationPlanHash ? null : new string('a', 64),
                ["targetIdentity"] = state["binding"]?.DeepClone(),
                ["scope"] = "Normalized arguments and target identity; native validation/readback occurs during execution.",
                ["dryRun"] = true, ["mayHaveChanged"] = false },
            "ListPortalProcessProjects" when NoProcesses => new() { ["processes"] = new JsonArray() },
            "ListPortalProcessProjects" => new() {
                ["processes"] =
                    new JsonArray(new JsonObject {
                        ["processId"] = 123, ["projectPath"] = @"D:\fixture\Line.ap19", ["osStartTimeUtc"] = "2026-10-10T12:00:00.0000000Z" })
            },
            "GetProjectTree" => new() { ["value"] = "Line\n  PlcSoftware: PLC_1 [softwarePath=devices/Station/PLC_1]" },
            "ListPlcBlocks" => new() { ["items"] = new JsonArray(Block()) },
            "GetPlcBlockHierarchy" => new() { ["name"] = "Program blocks", ["blocks"] = new JsonArray(new JsonObject {
                ["name"] = "Main", ["typeName"] = "OB", ["programmingLanguage"] = "LAD" }), ["groups"] = new JsonArray() },
            "GetPlcBlockInfo" => Block(),
            "CompilePlcSoftware" => new() { ["state"] = "Success", ["errorCount"] = 0, ["warningCount"] = 0 },
            "ListVersionControlWorkspaces" => new() { ["evidence"] = new JsonObject { ["workspaces"] = new JsonArray(new[] { "git", SecondWorkspace }
                .OfType<string>().Select(workspace => (JsonNode)new JsonObject {
                    ["name"] = workspace, ["rootPath"] = Root, ["mappedObjectCount"] = 1, ["language"] = "en-US" }).ToArray()) } },
            "GetVersionControlStatus" when VciUnknownRows => new() { ["evidence"] = new JsonObject { ["total"] = 14, ["differing"] = 0,
                ["objects"] = new JsonArray(Enumerable.Range(1, 14).Select(i => (JsonNode)new JsonObject { ["name"] = "Table" + i,
                    ["compareState"] = "Unknown" }).ToArray()) } },
            "GetVersionControlStatus" when VciRefreshMessage != null => new() { ["evidence"] = new JsonObject { ["total"] = 1, ["differing"] = 0,
                ["unverifiedEqual"] = 1, ["objects"] = new JsonArray(new JsonObject {
                    ["name"] = "Main", ["filePath"] = "Main.xml", ["compareState"] = "Equal", ["refreshMessage"] = VciRefreshMessage }) } },
            "GetVersionControlStatus" => new() { ["evidence"] = new JsonObject { ["workspaceName"] = "git", ["rootPath"] = Root,
                ["total"] = 1, ["differing"] = 1, ["objects"] =
                    new JsonArray(new JsonObject { ["name"] = "Main", ["filePath"] = "Main.xml", ["compareState"] = "Unequal" }) } },
            "ConnectProjectToWorkspace" => new() { ["evidence"] = new JsonObject { ["mapped"] = 1, ["visited"] = 1 } },
            "SynchronizeVersionControlWorkspace" when VciRefreshMessage != null => new() { ["evidence"] = new JsonObject {
                ["synchronized"] = 0, ["skippedEqual"] = 0, ["unverifiedEqual"] = 1, ["dataComplete"] = false,
                ["failed"] = apply ? 1 : 0, ["notVerified"] = apply ? 1 : 0, ["wouldVerify"] = apply ? 0 : 1, ["items"] = new JsonArray(new JsonObject {
                    ["name"] = "Main", ["stateBefore"] = "Equal", ["outcome"] = apply ? "not-verified" : "verify-before-export",
                        ["filePath"] = "Main.xml", ["refreshMessage"] = VciRefreshMessage }) } },
            "SynchronizeVersionControlWorkspace" => new() { ["evidence"] = new JsonObject {
                ["synchronized"] = apply ? 1 : 0, ["wouldSynchronize"] = apply ? null : 1, ["rootPath"] = Root } },
            _ => new() { ["executed"] = apply }
        };
        if (name == "ExportPlcBlock")
        {
            string file = Path.Combine((string)arguments["exportPath"]!, "Main.xml"); data["outputFile"] = file;
            if (apply) File.WriteAllText(file, "<Document/>");
        }
        if (name is "RenderPlcBlock" or "RenderPlcProgramAtlas") File.WriteAllText((string)arguments["outputPath"]!, "<html>fixture</html>");
        if (CandidatePolicies && preview)
        {
            if (schema["properties"]?["route"] != null && string.IsNullOrEmpty((string?)arguments["route"]))
                data = new() { ["observedState"] = new JsonObject { ["routes"] = new JsonArray(new JsonObject { ["id"] =
                    name is "ListVersionControlWorkspaces" or "CreateVersionControlWorkspace" ? "vci/project/fixture"
                    : "vci/workspace/git/fixture" }) } };
            else data["plan"] = new JsonObject { ["hash"] = new string('a', 64) };
        }
        if (CandidatePolicies && name == "ExportPlcBlock" && apply)
        {
            string file = (string)data["outputFile"]!; data.Remove("outputFile");
            data["items"] = new JsonArray(new JsonObject { ["result"] = new JsonObject { ["data"] = new JsonObject {
                ["files"] = new JsonArray(new JsonObject { ["path"] = file }) } } });
        }
        // Another client's rebind that lands after the matching call has run and before it replies.
        if (RebindAfter is { } rebind && rebind.When(name, arguments))
        {
            RebindAfter = null;
            await Rebind(rebind.Change, token);
        }
        if (name == "AttachOpenProject")
            await Rebind(s => s["binding"] = new JsonObject { ["processId"] = 123, ["projectFile"] = @"D:\fixture\Line.ap19", ["bindingEpoch"] = 1 }, token);
        // Opening rebinds the session to the opened file, as the host does.
        if (name == "OpenProject" && apply)
            await Rebind(s => s["binding"] = new JsonObject { ["processId"] = 123,
                ["projectFile"] = OpenedFileAlias ?? WorkerSpelling((string)(arguments["projectPath"] ?? arguments["path"])!),
                ["bindingEpoch"] = long.Parse(s["binding"]?["bindingEpoch"]?.ToString() ?? "0") + 1 }, token);
        if (name == "DisconnectPortal")
            await Notify(s => { s["worker"]!["state"] = "disconnected"; s["endedBy"] = "workbench"; s["endReason"] = "disconnect"; });
        if (name == "ListPlcBlocks" && PageBlocks)
        {
            bool next = (string?)arguments["cursor"] == "next-page";
            var block = Block();
            block["name"] = next ? "Second" : "Main";
            block["path"] = next ? "Folder/Second" : "Main";
            data["items"] = new JsonArray(block);
            var paged = Envelope(name, data);
            paged.EditStructured(body => body["meta"]!["paging"] = new JsonObject {
                ["mode"] = "cursor", ["offset"] = null, ["limit"] = 100, ["nextOffset"] = null,
                ["cursor"] = next ? "next-page" : null, ["nextCursor"] = next ? null : "next-page", ["total"] = 2, ["complete"] = next });
            paged.Content = [new TextContentBlock { Text = paged.Structured()!.ToJsonString() }];
            return paged;
        }
        if ((name == "ConnectProjectToWorkspace" ? ConnectReply : name == "SynchronizeVersionControlWorkspace" ? SyncReply : null)
                ?.Invoke(apply) is { } scripted)
            return new() { IsError = (bool?)scripted["ok"] != true, StructuredContent = StructuredContentBoundary.ToElement(scripted),
                Content = [new TextContentBlock { Text = scripted.ToJsonString() }] };
        if (name == "SynchronizeVersionControlWorkspace" && apply && VciRefreshMessage != null) return Envelope(name, data, "NATIVE_OPERATION_FAILED");
        return Envelope(name, data);
    }
    private static JsonObject Block() => new() { ["name"] = "Main", ["typeName"] = "OB", ["programmingLanguage"] = "LAD", ["isConsistent"] = true,
        ["isKnowHowProtected"] = false, ["attributes"] = new JsonArray(new JsonObject { ["name"] = "Number", ["value"] = 1 }) };
    internal bool PageBlocks { get; init; }
    private CallToolResult Envelope(string name, JsonObject data, string? code = null, string condition = "fixture")
    {
        var envelope = new JsonObject { ["schemaVersion"] = 4, ["ok"] = code == null, ["data"] = data,
            ["error"] = code == null ? null : new JsonObject {
                ["code"] = code, ["message"] = "fixture refusal", ["details"] = code == "PRECONDITION_FAILED" ? new JsonObject {
                    ["condition"] = condition, ["target"] = null, ["parameter"] = null } : code == "PLAN_STALE" ? new JsonObject {
                    ["planHash"] = null, ["reason"] = "fixture", ["previewToken"] = null } : new JsonObject { ["operation"] = name, ["target"] = null }
            },
            ["meta"] = new JsonObject { ["timestamp"] = DateTime.UtcNow.ToString("O"), ["releaseKey"] = Host.ReleaseKey, ["tool"] = name,
                ["requestId"] = Guid.NewGuid().ToString("N"), ["outcome"] = code == null ? "succeeded" : "rejected-before-operation",
                ["execution"] = code == null ? "read-only" : "not-started", ["behaviorPolicy"] = "not-applicable",
                ["completeness"] = "complete", ["paging"] = null, ["warnings"] = new JsonArray() } };
        if (code == "PRECONDITION_FAILED" && RefusalCategory != null) envelope["error"]!["details"]!["reasonCategory"] = RefusalCategory;
        if (code == "PRECONDITION_FAILED" && RefusalEnvironment != null) data["environment"] = RefusalEnvironment.DeepClone();
        if (code == "NATIVE_OPERATION_FAILED")
        {
            envelope["error"]!["details"] = new JsonObject { ["nativeCode"] = null, ["nativeMessage"] = "Synchronization refused",
                ["evidence"] = new JsonObject() };
            envelope["meta"]!["outcome"] = "failed";
            envelope["meta"]!["execution"] = "completed";
            envelope["meta"]!["completeness"] = "partial";
        }
        return new() {
            IsError = code != null, StructuredContent = StructuredContentBoundary.ToElement(envelope), Content =
                [new TextContentBlock { Text = envelope.ToJsonString() }]
        };
    }
    private sealed class FixtureTool(Tool tool, McpOperatorFixture fixture) : McpServerTool
    {
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool => tool;
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken token = default)
            => fixture.Invoke(tool.Name, request.Params!, token);
    }
    internal sealed class FakeOwnedHost(int pid) : IOwnedOperatorHost
    {
        public int Id => pid;
        public bool HasExited => Exited.Task.IsCompleted;
        internal bool Disposed, Forced, AutoExit = true;
        internal readonly TaskCompletionSource<bool> Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> Exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Stopwatch elapsed = new();
        internal TimeSpan ForcedAfter;
        internal int WaitCalls;
        public Task WaitForExitAsync(CancellationToken token)
        {
            Interlocked.Increment(ref WaitCalls);
            elapsed.Start(); Waiting.TrySetResult(true);
            if (AutoExit) Exited.TrySetResult(true);
            return Exited.Task.WaitAsync(token);
        }
        public void Terminate() { Forced = true; ForcedAfter = elapsed.Elapsed; Exited.TrySetResult(true); }
        public void Dispose() => Disposed = true;
    }
    public async ValueTask DisposeAsync()
    {
        stopping.Cancel(); await Task.WhenAll(connections); stopping.Dispose();
        Directory.Delete(Root, recursive: true);
    }
    private sealed class Duplex(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException(); public override long Position {
            get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => write.Flush(); public override Task FlushAsync(CancellationToken token) => write.FlushAsync(token);
        public override int Read(byte[] bytes, int offset, int count) => read.Read(bytes, offset, count);
        public override Task<int> ReadAsync(byte[] bytes, int offset, int count, CancellationToken token) => read.ReadAsync(bytes, offset, count, token);
        public override ValueTask<int> ReadAsync(Memory<byte> bytes, CancellationToken token = default) => read.ReadAsync(bytes, token);
        public override void Write(byte[] bytes, int offset, int count) => write.Write(bytes, offset, count);
        public override Task WriteAsync(byte[] bytes, int offset, int count, CancellationToken token) => write.WriteAsync(bytes, offset, count, token);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token = default) => write.WriteAsync(bytes, token);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) =>
            throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { read.Dispose(); write.Dispose(); } base.Dispose(disposing); }
    }
}
