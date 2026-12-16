using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using TiaMcp.Logic.V4;
using TiaMcpServer.ModelContextProtocol;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using SdkMcpServer = global::ModelContextProtocol.Server.McpServer;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

[assembly: InternalsVisibleTo("TiaMcp.FoundationHost")]
[assembly: InternalsVisibleTo("TiaMcp.ToolPipeline.Tests")]
[assembly: InternalsVisibleTo("TiaMcp.PlcExchange.Tests")]
[assembly: InternalsVisibleTo("TiaMcp.FoundationHost.Tests")]

namespace TiaMcp.FoundationHost
{
    public sealed record HostWorkerReply(CallToolResult Result, bool NativeCallIssued, JsonNode? Binding, JsonNode? Session, string? NativeFault);

    public interface IHostWorker : IDisposable
    {
        public bool Faulted { get; }
        public UnsettledCalls Unsettled => UnsettledCalls.For(this);
        public LateCalls LateResults => LateCalls.For(this);
        public Task<JsonObject?> ReadSimulatorInstances(CancellationToken token) => Task.FromResult<JsonObject?>(null);
        public JsonNode? Binding { get; }
        public object SessionKey { get; }
        public JsonObject Snapshot();
        public bool RequiresOpennessInstallation => true;
        public JsonObject EnvironmentReadiness() => Snapshot()["readiness"]!.AsObject();
        public Task<JsonObject> Status(CancellationToken token);
        public Task<JsonObject> StartForStatus(CancellationToken token) => Status(token);
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token);
        public Task<IDisposable> Acquire(CancellationToken token);
        public Task<HostWorkerReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token);
        // In-process workers receive the request at Invoke. A transport observes its own send boundary.
        public Task<HostWorkerReply> DispatchWrite(string id, string name, JsonObject arguments, Action sending, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            sending();
            return Invoke(id, name, arguments, false, token);
        }
    }
    public interface IHostWorkerProgress
    {
        public IDisposable UseProgress(Action<string>? report);
    }
    internal static class HostConfiguration
    {
        internal static string ReleaseKey = "21";
        private static readonly AsyncLocal<HostSessionContext?> Session = new();
        internal static readonly AsyncLocal<HostSessionContext?> OperatorSession = new();
        internal static HostSessionContext Current => Session.Value is { Ended: false } context ? context
            : throw new InvalidOperationException("The MCP engine session is unavailable; initialize a new session.");
        internal static HostSessionContext? CurrentOrNull => Session.Value is { Ended: false } context ? context : null;
        // Journal lines written outside an engine session (a worker disconnect after the session ended) carry no binding.
        internal static JsonObject? SessionBinding => CurrentOrNull?.Worker.Binding as JsonObject;
        internal static IHostWorker Worker { get => Current.Worker; set => Session.Value = new HostSessionContext(value); }
        internal static Func<TiaMcp.Logic.ModelContextProtocol.ImportStagingSession> StagingOwner {
            get => Current.StagingOwner!; set => Current.StagingOwner = value; }
        internal static IDisposable Enter(HostSessionContext context)
        {
            var previous = Session.Value;
            Session.Value = context;
            return new SessionScope(() => Session.Value = previous);
        }
        private sealed class SessionScope(Action restore) : IDisposable { public void Dispose() => restore(); }
    }

    internal sealed class HostSessionContext(IHostWorker worker)
    {
        internal IReadOnlyDictionary<string, string> Presets = ParameterPresets.Empty;
        internal IHostWorker Worker { get; } = worker;
        internal string WorkerBaseDirectory = AppContext.BaseDirectory;
        internal Func<TiaMcp.Logic.ModelContextProtocol.ImportStagingSession>? StagingOwner;
        internal IToolCatalogView? Catalog;
        internal IToolInvoker? Invoker;
        // True for lite and compact: some tools are reached only through CallTool. LiteToolNames then holds the listed names.
        internal Func<bool> IsLiteProfile = () => false;
        internal ISet<string> LiteToolNames = new HashSet<string>(StringComparer.Ordinal);
        private readonly ConditionalWeakTable<object, BatchPlanStore> batchPlans = new();
        internal BatchPlanStore BatchPlans => batchPlans.GetValue(Worker.SessionKey, _ => new BatchPlanStore());
        internal SessionExports Exports { get; set; } = new();
        internal GenerationExecutionSession Generation { get; } = new();
        internal string? HttpSessionId;
        internal string? ExportDirectory;
        internal Func<string?> OutputRoot = () => TiaMcp.Core.Protocol.Locations.DataLocations.Current.OutputRoot;
        private readonly object exportDirectoryGate = new();
        private readonly string exportSession = Guid.NewGuid().ToString("N");
        private bool exportDirectoryPrepared;
        internal string? GetExportDirectory(bool prepare)
        {
            lock (exportDirectoryGate)
            {
                if (ExportDirectory == null)
                {
                    string? root = OutputRoot();
                    if (root == null) return null;
                    ExportDirectory = Path.Combine(root, exportSession);
                    exportDirectoryPrepared = false;
                }
                if (prepare && !exportDirectoryPrepared)
                {
                    Directory.CreateDirectory(ExportDirectory);
                    exportDirectoryPrepared = true;
                }
                return ExportDirectory;
            }
        }
        internal volatile bool Ended;
    }

    public sealed class ToolHostPipeline : IDisposable
    {
        private readonly ImportStagingHostLifetime stagingLifetime = new();
        private readonly HostSessionContext context;
        public string Instructions { get; }
        public JsonArray BehaviorCapabilities { get; }
        public IList<McpServerTool> Tools { get; }
        public IReadOnlyList<McpServerTool> AllTools { get; }
        // Only the authenticated operator transport selects this view. Nested bridge calls
        // retain this exact context without changing the SDK's MCP session id.
        internal IReadOnlyList<McpServerTool> OperatorTools
        {
            get
            {
                using var session = EnterSession();
                var advertised = Tools.ToDictionary(tool => tool.ProtocolTool.Name, StringComparer.Ordinal);
                return AllTools.Select(tool =>
                {
                    string name = tool.ProtocolTool.Name;
                    var inner = ((SessionTool)advertised.GetValueOrDefault(name, tool)).Inner;
                    if (!advertised.ContainsKey(name) && context.Catalog!.All[name].Execution != "foundation")
                        inner = McpServer.WrapTools(new[] { inner }).Single();
                    return (McpServerTool)new OperatorSessionTool(this, inner);
                }).ToArray();
            }
        }

        public ToolHostPipeline(string path, string workerPath, string releaseKey, IHostWorker worker, string profile,
            IReadOnlyList<McpServerTool>? sharedTools = null, ISet<string>? sharedEssentials = null,
            IReadOnlyDictionary<string, string>? presets = null)
            : this(path, workerPath, releaseKey, worker, profile, sharedTools, sharedEssentials, null, presets) { }

        // Only in-process tests supply a transform of the host-built catalog.
        internal ToolHostPipeline(string path, string workerPath, string releaseKey, IHostWorker worker, string profile,
            IReadOnlyList<McpServerTool>? sharedTools, ISet<string>? sharedEssentials,
            Func<IToolCatalogView, IToolCatalogView>? catalogForTest, IReadOnlyDictionary<string, string>? presets = null)
        {
            HostConfiguration.ReleaseKey = releaseKey;
            context = new HostSessionContext(worker) { WorkerBaseDirectory = Path.GetDirectoryName(Path.GetFullPath(workerPath))!,
                Presets = presets ?? ParameterPresets.Empty };
            using var session = EnterSession();
            HostConfiguration.StagingOwner = () => stagingLifetime.Session;
            var catalog = new FoundationCatalog(releaseKey, sharedTools ?? Array.Empty<McpServerTool>(), sharedEssentials);
            IToolCatalogView published = catalog;
            if (catalogForTest != null) published = catalogForTest(published);
            Instructions = catalog.Instructions;
            BehaviorCapabilities = catalog.BehaviorCapabilities;
            McpServer.SetProfileOverride(profile);
            // The profile is read once: the advertised list never changes during a session.
            string roster = McpServer.ResolvedProfile();
            bool partial = roster != "full";
            var selected = roster switch {
                "full" => published.All.Values.ToArray(),
                "compact" => ReleaseCatalogData.CompactNames.Where(published.All.ContainsKey).Select(name => published.All[name]).ToArray(),
                _ => published.Lite };
            McpServer.ConfigureToolBridge(published, new WorkerToolInvoker(published, worker, stagingLifetime, sharedTools), () => partial,
                new HashSet<string>((partial ? selected : published.Lite).Select(t => t.Name), StringComparer.Ordinal));
            InvocationJournal.BindingSnapshot = () => HostConfiguration.SessionBinding;
            foreach (var descriptor in published.All.Values.Where(t => t.Execution == "foundation"))
                if (sharedTools == null || sharedTools.Count(t => t.ProtocolTool.Name == descriptor.Name) != 1)
                    throw new InvalidDataException("Foundation implementation coverage mismatch: " + descriptor.Name);
            Tools = selected.SelectMany(t => t.Execution == "foundation"
                ? new[] { sharedTools!.Single(s => s.ProtocolTool.Name == t.Name) }
                : McpServer.WrapTools(new[] { McpServer.ToolInvoker.CreateTool(t) }))
                .Select(t => (McpServerTool)new SessionTool(this, t, Advertised(t.ProtocolTool, outputSchema: !partial))).ToList();
            AllTools = published.All.Values.Select(t => t.Execution == "foundation"
                ? sharedTools!.Single(s => s.ProtocolTool.Name == t.Name) : McpServer.ToolInvoker.CreateTool(t))
                .Select(t => (McpServerTool)new SessionTool(this, t)).ToArray();
        }

        internal ToolHostPipeline(string releaseKey, IHostWorker worker, IReadOnlyList<McpServerTool> sharedTools,
            IReadOnlyDictionary<string, string>? presets = null)
        {
            HostConfiguration.ReleaseKey = releaseKey;
            context = new HostSessionContext(worker) { Presets = presets ?? ParameterPresets.Empty };
            using var session = EnterSession();
            context.StagingOwner = () => stagingLifetime.Session;
            var catalog = new FoundationCatalog(releaseKey, sharedTools);
            Instructions = catalog.Instructions;
            BehaviorCapabilities = catalog.BehaviorCapabilities;
            McpServer.ConfigureToolBridge(catalog, new WorkerToolInvoker(catalog, worker, stagingLifetime, sharedTools),
                () => false, new HashSet<string>(catalog.Lite.Select(t => t.Name), StringComparer.Ordinal));
            InvocationJournal.BindingSnapshot = () => HostConfiguration.SessionBinding;
            // Sparse in-process fixtures can inspect native contracts without implementations.
            // The public runtime constructor above still requires complete Foundation coverage.
            var tools = catalog.All.Values.SelectMany(t => t.Execution == "foundation" && sharedTools.Any(s => s.ProtocolTool.Name == t.Name)
                ? new[] { sharedTools.Single(s => s.ProtocolTool.Name == t.Name) }
                : McpServer.WrapTools(new[] { McpServer.ToolInvoker.CreateTool(t) })).ToArray();
            Tools = tools.Select(t => (McpServerTool)new SessionTool(this, t, Advertised(t.ProtocolTool, outputSchema: true))).ToList();
            AllTools = tools.Select(t => (McpServerTool)new SessionTool(this, t)).ToArray();
        }

        internal IDisposable EnterSession()
        {
            if (context.Ended) throw new InvalidOperationException("The MCP engine session has ended; initialize a new session.");
            return HostConfiguration.Enter(context);
        }

        internal IDisposable EnterOperatorSession()
        {
            var session = EnterSession();
            var previous = HostConfiguration.OperatorSession.Value;
            HostConfiguration.OperatorSession.Value = context;
            return new OperatorScope(session, ImportStagingTools.UseOwnedSession(context.StagingOwner!()), previous);
        }
        private sealed class OperatorScope(IDisposable session, IDisposable staging, HostSessionContext? previous) : IDisposable
        {
            public void Dispose()
            {
                staging.Dispose(); HostConfiguration.OperatorSession.Value = previous; session.Dispose();
            }
        }
        private async Task<(JsonObject? Instances, JsonObject Network)?> DownloadEvidence(
            RequestContext<CallToolRequestParams> request, CancellationToken token)
        {
            string name = request.Params?.Name ?? "";
            var args = JsonSerializer.SerializeToNode(request.Params?.Arguments ?? new Dictionary<string, JsonElement>())!.AsObject();
            if (name == "CallTool")
            {
                if (args["name"] is not JsonValue targetName || !targetName.TryGetValue<string>(out var requested)) return null;
                name = requested;
                args = args["arguments"] as JsonObject ?? new JsonObject();
            }
            if (name != "DownloadPlc" || args["targetIpAddress"] is not JsonValue value || !value.TryGetValue<string>(out var target)) return null;
            // Admission reports the credential error below. A rejected download must not probe the simulator first.
            if (HostBehavior.CredentialArgumentRefusal(name, JsonSerializer.SerializeToElement(args)) != null) return null;
            var online = new TiaMcp.Adapters.Contracts.OnlineRequest { Operation = name, TargetIpAddress = target };
            if (TiaMcp.Adapters.Contracts.OnlineCapabilities.Unsupported(HostConfiguration.ReleaseKey, online) != null) return null;
            TiaMcp.Adapters.Contracts.OnlineTargetList? targets;
            try { targets = TiaMcp.Core.Protocol.Settings.OnlineTargetSettings.Load(TiaMcp.Core.Protocol.Settings.OnlineTargetSettings.SettingsPath); }
            catch (Exception) /* swallow(env-probe): normal admission below produces the typed invalid-list refusal before any worker call. */ { return null; }
            if (TiaMcp.Adapters.Contracts.OnlineTargetPolicy.Refusal(online, targets) != null) return null;
            JsonObject? instances = null;
            try { instances = await context.Worker.ReadSimulatorInstances(token).ConfigureAwait(false); }
            catch (Exception) /* swallow(env-probe): missing local simulator evidence leaves the target physical unless the subnet proves simulation. */ { }
            return (instances, TiaMcp.Logic.Siemens.DownloadTargetPolicy.NetworkSnapshot(target));
        }

        private sealed class OperatorSessionTool(ToolHostPipeline owner, McpServerTool inner) : McpServerTool
        {
            public override Tool ProtocolTool { get; } = Advertised(inner.ProtocolTool, outputSchema: true);
            public override IReadOnlyList<object> Metadata => inner.Metadata;
            public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken =
                    default)
            {
                using var session = owner.EnterOperatorSession();
                var evidence = await owner.DownloadEvidence(request, cancellationToken).ConfigureAwait(false);
                using var target = evidence is { } observed
                    ? TiaMcp.Logic.Siemens.DownloadTargetPolicy.UseSources(() => observed.Instances, _ => observed.Network) : null;
                return await CanonicalParameterTool.InvokeWithDefaults(inner, request, cancellationToken).ConfigureAwait(false);
            }
        }
        internal void ResetExports()
        {
            context.Exports.Dispose();
            context.Exports = new SessionExports();
        }
        // What tools/list shows. AllTools keeps the complete declaration, which GetToolUsage returns. Every tool has the same output schema,
        // the V4 envelope, so the short lists leave this optional field out; replies are still built and checked as V4 envelopes.
        private static Tool Advertised(Tool tool, bool outputSchema) => new()
        {
            Name = tool.Name, Title = tool.Title, Description = TiaMcp.Logic.ModelContextProtocol.ToolListText.Listed(tool.Description),
            InputSchema = tool.InputSchema, OutputSchema = outputSchema ? tool.OutputSchema : null, Annotations = tool.Annotations, Meta = tool.Meta
        };
        private sealed class SessionTool(ToolHostPipeline owner, McpServerTool inner, Tool? advertised = null) : McpServerTool
        {
            internal McpServerTool Inner => inner;
            public override Tool ProtocolTool => advertised ?? inner.ProtocolTool;
            public override IReadOnlyList<object> Metadata => inner.Metadata;
            public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken =
                    default)
            {
                if (owner.context.HttpSessionId != null && request.Server.SessionId != owner.context.HttpSessionId
                    && !ReferenceEquals(HostConfiguration.OperatorSession.Value, owner.context))
                    throw new InvalidOperationException("The tool belongs to a different MCP engine session.");
                using var session = owner.EnterSession();
                var evidence = await owner.DownloadEvidence(request, cancellationToken).ConfigureAwait(false);
                using var target = evidence is { } observed
                    ? TiaMcp.Logic.Siemens.DownloadTargetPolicy.UseSources(() => observed.Instances, _ => observed.Network) : null;
                var result = await CanonicalParameterTool.InvokeWithDefaults(inner, request, cancellationToken).ConfigureAwait(false);
                return NextStep.Attach(result, request, inner.ProtocolTool);
            }
        }
        internal IDisposable RegisterStagingSession(string id) => RegisterStagingSession(id, false);
        public IDisposable RegisterHttpSession(string id) => RegisterStagingSession(id, true);
        private IDisposable RegisterStagingSession(string id, bool http)
        {
            if (http) { ImportStagingTools.HttpTransport = true; context.HttpSessionId = id; }
            var session = new TiaMcp.Logic.ModelContextProtocol.ImportStagingSession(id);
            context.StagingOwner = () => session;
            ImportStagingTools.RegisterHttpSession(session);
            return new HttpSession(session);
        }
        private sealed class HttpSession(TiaMcp.Logic.ModelContextProtocol.ImportStagingSession session) : IDisposable
        {
            public void Dispose() { ImportStagingTools.RemoveHttpSession(session); session.Dispose(); }
        }
        public void Dispose() {
            TiaMcp.Shared.GenerationWriteFence.Shutdown(context.Worker.SessionKey); context.Worker.Unsettled.Clear(); context.Ended = true; context.Exports
                .Dispose(); stagingLifetime
                .Dispose();
        }

        public void RegisterHandlers(IMcpServerBuilder builder)
            => RegisterHandlers(builder, HostConfiguration.ReleaseKey);

        internal static void RegisterHandlers(IMcpServerBuilder builder, string releaseKey)
        {
            if (!ReleaseCatalogData.Releases[releaseKey].RegisterDiscoveryHandlers) return;
            McpPromptRegistration.Configure(builder, TiaMcp.Logic.ToolUsageCatalog.ProfileEntries(releaseKey)
                .Select(row => (string)row!["currentName"]!), ReleaseCatalogData.Releases.Keys
                .SelectMany(key => TiaMcp.Logic.ToolUsageCatalog.ProfileEntries(key)).Select(row => (string)row!["currentName"]!));
            builder
                .WithListResourcesHandler((_, token) => {
                    token.ThrowIfCancellationRequested();
                    return new ValueTask<ListResourcesResult>(new ListResourcesResult { Resources = Array.Empty<Resource>() });
                });
            builder
                .WithListResourceTemplatesHandler((_, token) => {
                    token.ThrowIfCancellationRequested();
                    return new ValueTask<ListResourceTemplatesResult>(new ListResourceTemplatesResult { ResourceTemplates = Array.Empty<ResourceTemplate>() });
                });
        }
    }
}

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    public static partial class McpServer
    {
        internal static string ReleaseKey => TiaMcp.FoundationHost.HostConfiguration.ReleaseKey;
        internal static TiaMcp.FoundationHost.IHostWorker Worker => TiaMcp.FoundationHost.HostConfiguration.Worker;
        internal static CancellationToken WorkerDispatchCancellation => McpDispatchCancellation.Value;
        internal static SdkMcpServer? CurrentCallServer => ProgressRequest.Value?.Server;
        internal static Action<string>? WorkerProgressRelay()
        {
            var request = ProgressRequest.Value;
            var token = request?.Params?.ProgressToken;
            if (token == null) return null;
            var progressToken = JsonSerializer.SerializeToNode(token, global::ModelContextProtocol.McpJsonUtilities.DefaultOptions);
            var matcher = CredentialScope.CurrentMatcher;
            var capturedSender = ProgressHeartbeat.CaptureSender();
            var progressAllowed = TiaMcp.FoundationHost.LateCalls.CaptureProgress();
            long fallbackProgress = 0;
            return json => {
                if (!progressAllowed()) return;
                try
                {
                    var parsed = JsonNode.Parse(json)!.AsObject();
                    var payload = matcher?.Scrub(parsed)!.AsObject() ?? parsed;
                    payload["progressToken"] = progressToken!.DeepClone();
                    payload["progress"] = Interlocked.Increment(ref fallbackProgress);
                    payload.Remove("total");
                    // A cancelled/disconnected MCP client cannot poison the native pipe.
                    _ = (capturedSender != null ? capturedSender(payload)
                        : request!.Server.SendNotificationAsync("notifications/progress", payload, cancellationToken: CancellationToken.None))
                        .ContinueWith(t => { _ = t.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                }
                catch (Exception error)
                {
                    InvocationJournal
                        .Write(InvocationJournal.CorrelationId, request!.Params!.Name, "PROGRESS_DELIVERY_FAILED", details: new JsonObject {
                            ["exceptionType"] = error.GetType().Name });
                }
            };
        }
        internal static string? BoundProjectFile => (string?)Worker.Binding?["identity"]?["projectPath"] ?? (string?)Worker.Binding?["projectPath"];
        internal static string PrepareWriteDigest(string tool, JsonObject arguments)
            => Worker.Unsettled.PrepareWriteDigest(tool, arguments, BoundProjectFile);
        internal static void RecordUnsettled(string requestId, string tool, string? digest)
        {
            Worker.Unsettled.Record(requestId, tool, digest, DateTimeOffset.UtcNow);
        }
        internal static TiaMcp.Logic.ModelContextProtocol.ImportStagingSession SharedStagingOwner => TiaMcp.FoundationHost.HostConfiguration
            .StagingOwner();
        static partial void RecordBridgeEvent(string id, string name, string phase);
        static partial void RecordCallRejection(string name, TiaMcp.Logic.V4.Inputs.ToolArguments arguments, CallToolResult result);
        static partial void ApprovalSessionKey(ref object? key) => key = Worker.SessionKey;
        static partial void ApprovalBindingIdentity(ref string? identity)
            => identity = ReadApprovalIdentityAsync().GetAwaiter().GetResult();
        static partial void ApprovalBindingIdentityAsync(ref Task<string?>? pending) => pending = ReadApprovalIdentityAsync();
        private static async Task<string?> ReadApprovalIdentityAsync()
        {
            _ = await Worker.Status(WorkerDispatchCancellation).ConfigureAwait(false);
            return Worker.Binding?.ToJsonString();
        }
        internal static void ValidateRuntimeTool(string name, string? description, string? operation = null)
            => ValidateRuntimeToolAsync(name, description, operation).GetAwaiter().GetResult();
        internal static async Task ValidateRuntimeToolAsync(string name, string? description, string? operation = null)
        {
            if (ToolTaxonomy.UsesOpennessLane(name) && !(TiaMcp.Adapters.Contracts.ReleaseToolFamilies.Contains(name)
                && TiaMcp.Adapters.Contracts.ReleaseToolFamilies.ForTool(name).Name == "F04"))
                _ = await Worker.Status(WorkerDispatchCancellation).ConfigureAwait(false);
        }
        static partial void ReadSessionState(ref bool? connected, ref string? project)
            => (connected, project) = ReadBridgeSessionStateAsync().GetAwaiter().GetResult();
        static partial void ReadSessionStateAsync(ref Task<(bool? Connected, string? Project)>? pending) => pending = ReadBridgeSessionStateAsync();
        private static async Task<(bool? Connected, string? Project)> ReadBridgeSessionStateAsync()
        {
            var status = await Worker.Status(CancellationToken.None).ConfigureAwait(false);
            return ((bool?)status["session"]?["isConnected"], (string?)status["session"]?["project"]);
        }
    }
}
