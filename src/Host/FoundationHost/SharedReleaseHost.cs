using System.Security.Cryptography;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.McpSdk;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using SdkMcpServer = global::ModelContextProtocol.Server.McpServer;

namespace TiaMcp.FoundationHost;

internal static class SharedReleaseHost
{
    internal static System.Text.Json.Nodes.JsonObject CatalogDocument(string release, IEnumerable<Tool> tools,
        System.Text.Json.Nodes.JsonArray behaviorCapabilities, System.Text.Json.Nodes.JsonObject callDiscipline)
        => new() {
            ["releaseKey"] = release, ["profile"] = ReleaseCatalogData.Releases[release].ProfileName,
            ["behaviorCapabilities"] = behaviorCapabilities.DeepClone(), ["callDiscipline"] = callDiscipline.DeepClone(),
            ["tools"] = System.Text.Json.JsonSerializer.SerializeToNode(tools, global::ModelContextProtocol.McpJsonUtilities.DefaultOptions)
        };

    internal static Task<int> Run(HostOptions options, HostFileLogger logger, CancellationToken stoppingToken = default)
        => RunCore(options, logger, null, stoppingToken);

    // No CLI/environment switch reaches this seam; only the friend test assembly calls it.
    internal static Task<int> RunForTest(HostOptions options, HostFileLogger logger, Func<IToolCatalogView, IToolCatalogView> catalogForTest,
            CancellationToken stoppingToken, Func<IFoundationSessionWorker, IReadOnlyList<McpServerTool>, IReadOnlyList<McpServerTool>>? toolsForTest = null) =>
        RunCore(options, logger, catalogForTest, stoppingToken, toolsForTest);

    private static async Task<int> RunCore(HostOptions options, HostFileLogger logger, Func<IToolCatalogView, IToolCatalogView>? catalogForTest,
            CancellationToken stoppingToken, Func<IFoundationSessionWorker, IReadOnlyList<McpServerTool>, IReadOnlyList<McpServerTool>>? toolsForTest = null)
    {
        if (options.Transport == "http" && !options.CatalogOnly && options.HostCommand == null)
        {
            // HTTP discovery metadata is release data; only an initialized MCP session needs a tool catalog and worker client.
            // Constructing and discarding a probe here put cold schema generation ahead of Kestrel on every launch.
            HostConfiguration.ReleaseKey = options.ReleaseKey;
            await RunHttp(options, logger, catalogForTest, stoppingToken, toolsForTest);
            return 0;
        }
        LocalStabilityTelemetry.StartupStage("host.catalog.begin");
        using var session = CreateSession(options, catalogForTest, toolsForTest);
        LocalStabilityTelemetry.StartupStage("host.catalog.end");
        var pipeline = session.Pipeline;
        if (options.CatalogOnly)
        {
            using var engineContext = pipeline.EnterSession();
            var data = ReleaseCatalogData.Releases[options.ReleaseKey];
            if (options.CatalogToolsList != null && data.HasManifestCatalog)
            {
                HostToolsListWriter.Write(options, pipeline);
                return 0;
            }
            var catalog = CatalogDocument(options.ReleaseKey, pipeline.Tools.Select(t => t.ProtocolTool),
                pipeline.BehaviorCapabilities, McpServer.SchemaHintStatistics());
            Console.WriteLine(catalog.ToJsonString(global::ModelContextProtocol.McpJsonUtilities.DefaultOptions));
            return 0;
        }
        if (options.HostCommand != null)
        {
            using var context = pipeline.EnterSession();
            await HostToolCommand.Run(options.HostCommand, pipeline);
            return 0;
        }
        await using var operatorEndpoint = OperatorEndpoint
            .Start(options, async token => await CreateHostSessionCore(options, true, catalogForTest, token, toolsForTest));
        LocalStabilityTelemetry.StartupStage("host.operator.started");
        using var operatorStopping = stoppingToken.Register(() => operatorEndpoint?.Stop());
        if (options.Transport == "operator")
        {
            session.Dispose();
            await operatorEndpoint!.Completion;
            return 0;
        }
        {
            using var engineContext = pipeline.EnterSession();
            using var hostSession = CreateHostSession(options, session);
            using var registration = operatorEndpoint?.Register(hostSession);
            var builder = Host.CreateEmptyApplicationBuilder(settings: null);
            builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
            builder.Logging.AddProvider(logger);
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            var mcp = builder.Services.AddMcpServer(o => o.ServerInstructions = pipeline.Instructions).WithStdioServerTransport().WithTools(hostSession.Tools)
                .WithToolErrors().WithRequestFilters(filters => filters.AddListToolsFilter(hostSession.ListToolsFilter));
            mcp.WithCallToolHandler(new NativeDiagnosticProbeTool(session.Worker, options.ReleaseKey).Handler(hostSession));
            // Preserve the SDK's cancellable stdin and EOF lifetime while owning complete stdout frames here.
            builder.Services.Replace(ServiceDescriptor.Singleton<ITransport>(services => new StdioFrameTransport(
                new StdioServerTransport(services.GetRequiredService<Microsoft.Extensions.Options.IOptions<McpServerOptions>>().Value,
                    services.GetRequiredService<ILoggerFactory>()), Console.OpenStandardOutput())));
            pipeline.RegisterHandlers(mcp);
            using var host = builder.Build();
            using var stopping = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(WorkerShutdown.StopAll);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, operatorEndpoint?.ShutdownToken ?? CancellationToken.None);
            // Registration is visible before transport startup. A control request
            // during startup must join normal shutdown after StartAsync completes.
            await host.StartAsync(stoppingToken);
            await host.WaitForShutdownAsync(lifetime.Token);
        }
        return 0;
    }

    internal static (string? Directory, string? Source) ReadinessInstallation(HostOptions options)
    {
        if (!options.PublicApiOption && !string.IsNullOrWhiteSpace(options.ApiDirectory))
            return (options.ApiDirectory, options.ApiDirectorySource);
        if (string.IsNullOrWhiteSpace(options.TiaPortalLocation)) return (null, null);
        // A folder without this release's API stays visible: readiness refuses it and never takes a found installation instead.
        return (TiaMcp.Versioning.TiaVersionCatalog.Get(options.ReleaseKey).FindApiDirectory(options.TiaPortalLocation) ?? options.TiaPortalLocation,
            "host-option");
    }

    internal static WorkerClient CreateWorker(HostOptions options) =>
        new WorkerClient(options.ReleaseKey, options.WorkerExe, options.ApiDirectory, options.NativeEnabled, options.WorkerTimeoutSeconds, options
            .WorkerTimeoutConfig)
        { Bundled = options.BundledWorker, WithUi = options.WithUi, TiaPortalLocation = options.TiaPortalLocation,
            ApiDirectorySource = options.ApiDirectorySource, InstallationProbe = options.InstallationProbe,
            PresetProjectFile = options.Presets.GetValueOrDefault("expectedProjectFile"),
            SharedSession = ReleaseCatalogData.Releases[options.ReleaseKey].SharedSession };

    private static Session CreateSession(HostOptions options, Func<IToolCatalogView, IToolCatalogView>? catalogForTest = null, Func<IFoundationSessionWorker,
            IReadOnlyList<McpServerTool>, IReadOnlyList<McpServerTool>>? toolsForTest = null)
    {
        options.ConfigureEngineeringResolver();
        HostConfiguration.ReleaseKey = options.ReleaseKey;
        WorkerClient worker = CreateWorker(options);
        LocalStabilityTelemetry.StartupStage("session.worker.created");
        try
        {
            var data = ReleaseCatalogData.Releases[options.ReleaseKey];
            IReadOnlyList<McpServerTool>? roster = null;
            var (installation, installationSource) = ReadinessInstallation(options);
            Func<System.Text.Json.Nodes.JsonObject> readiness = () =>
            {
                var report = worker.Readiness(() => FoundationPassiveDiagnostics.Readiness(options.ReleaseKey, installation, installationSource,
                    options.InstallationProbe));
                report["environment"]!["transport"] = options.Transport;
                return report;
            };
            var shared = LegacyHostToolRegistry.Create(worker, options.ReleaseKey, options.NativeEnabled, options.ApiDirectory,
                options.ApiDirectorySource, readiness, () => roster!, data.ExampleProfile, hostPorts: false, presets: options.Presets);
            LocalStabilityTelemetry.StartupStage("session.registry.created");
            if (toolsForTest != null) shared = toolsForTest(worker, shared);
            var services = FoundationHostPorts.CreateServices(worker, options.ReleaseKey, readiness, options.ApiDirectory);
            LocalStabilityTelemetry.StartupStage("session.services.created");
            var pipeline = new ToolHostPipeline("", options.WorkerExe, options.ReleaseKey, services,
                options.Profile, shared, null, catalogForTest, options.Presets);
            LocalStabilityTelemetry.StartupStage("session.pipeline.created");
            services.Roster = () => roster!;
            services.ResetExports = pipeline.ResetExports;
            roster = pipeline.AllTools;
            worker.StagingProvider = () => { using var scope = pipeline.EnterSession(); return McpServer.SharedStagingOwner; };
            return new Session(worker, services, pipeline);
        }
        catch { worker.Dispose(); throw; }
    }
    private static HostSession CreateHostSession(HostOptions options, Session session, bool operatorOwned = false)
    {
        var host = new HostSession(options.ReleaseKey, session.Pipeline.Instructions, operatorOwned, session.Pipeline.Tools.ToArray(),
            session.Pipeline.OperatorTools, () => session.Services.OperatorSnapshot(), session.Dispose,
            lateResults: session.Worker.LateResults, unsettled: session.Worker.Unsettled, clock: options.SessionClock);
        session.Worker.OwnerSession = host;
        // HTTP assigns the caller's key on bind. Discard ownership and Workbench control must see that same current key.
        SharedSessionState.For(session.Worker).HostSessionKey = () => session.Worker.OwnerSession?.SessionKey;
        if (operatorOwned || options.Transport == "stdio") host.RegisterSession(host.SessionKey, session.Pipeline.RegisterStagingSession);
        else host.RegisterSessionOnBind(session.Pipeline.RegisterHttpSession);
        return host;
    }
    internal static Task<HostSession> CreateHostSession(HostOptions options, bool operatorOwned, CancellationToken token = default)
        => CreateHostSessionCore(options, operatorOwned, null, token);

    internal static Task<HostSession> CreateHostSessionForTest(HostOptions options, bool operatorOwned, Func<IToolCatalogView, IToolCatalogView> catalogForTest,
            CancellationToken token, Func<IFoundationSessionWorker, IReadOnlyList<McpServerTool>, IReadOnlyList<McpServerTool>>? toolsForTest = null) =>
        CreateHostSessionCore(options, operatorOwned, catalogForTest, token, toolsForTest);

    private static Task<HostSession> CreateHostSessionCore(HostOptions options, bool operatorOwned, Func<IToolCatalogView, IToolCatalogView>? catalogForTest,
            CancellationToken token, Func<IFoundationSessionWorker, IReadOnlyList<McpServerTool>, IReadOnlyList<McpServerTool>>? toolsForTest = null)
    {
        token.ThrowIfCancellationRequested();
        var session = CreateSession(options, catalogForTest, toolsForTest);
        try { return Task.FromResult(CreateHostSession(options, session, operatorOwned)); }
        catch { session.Dispose(); throw; }
    }

    private sealed class Session(WorkerClient worker, FoundationHostPorts.Services services, ToolHostPipeline pipeline) : IDisposable
    {
        private int disposed;
        internal WorkerClient Worker => worker;
        internal FoundationHostPorts.Services Services => services;
        internal ToolHostPipeline Pipeline => pipeline;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            worker.Dispose(); pipeline.Dispose();
        }
    }

    // The stateful transport creates a server (and issues an id) even when the SDK rejects initialize.
    // Keep the configured tool roster passive until the SDK sends the original handshake's success response.
    private sealed class HttpSession(Session engine, HostSession host, OperatorEndpoint? endpoint, CancellationToken initializeAborted)
    {
        private enum State { New, Initializing, Ready, Closed }
        private readonly object sync = new();
        private volatile State state;
        private JsonRpcMessageContext? handshake;
        private CancellationToken stopping;
        private IDisposable? registration;

        internal McpMessageHandler Receive(McpMessageHandler next) => async (context, token) => {
            if (state == State.Ready || context.JsonRpcMessage is not JsonRpcRequest request || request.Method == RequestMethods.Ping)
            {
                await next(context, token);
                return;
            }
            lock (sync)
            {
                if (state != State.New || request.Method != RequestMethods.Initialize || request.Context == null)
                    throw new McpProtocolException("Initialize a new MCP session before sending requests.", McpErrorCode.InvalidRequest);
                handshake = request.Context;
                state = State.Initializing;
            }
            // The SDK awaits sending the response inside next. A rejected or interrupted handshake is terminal.
            bool completed = false;
            try { await next(context, token); completed = true; }
            finally
            {
                lock (sync)
                {
                    handshake = null;
                    initializeAborted = default;
                }
                if (!completed || state != State.Ready) Close();
            }
        };

        internal McpMessageHandler Send(McpMessageHandler next) => (context, token) => {
            // The SDK copies the POST's message context onto the response. Request ids alone can be reused.
            if (state == State.Initializing && context.JsonRpcMessage is JsonRpcResponse { Context: { } response })
            {
                lock (sync)
                {
                    if (state == State.Initializing && ReferenceEquals(response, handshake))
                    {
                        stopping.ThrowIfCancellationRequested();
                        initializeAborted.ThrowIfCancellationRequested();
                        token.ThrowIfCancellationRequested();
                        host.BindAi(context.Server);
                        registration = endpoint?.Register(host);
                        state = State.Ready;
                    }
                }
            }
            return next(context, token);
        };

        internal async Task Run(SdkMcpServer server, CancellationToken token)
        {
            stopping = token;
            using var scope = engine.Pipeline.EnterSession();
            try { await server.RunAsync(token); }
            finally { Close(); }
        }

        private void Close()
        {
            lock (sync)
            {
                if (state == State.Closed) return;
                state = State.Closed;
            }
            try { registration?.Dispose(); }
            finally { host.Dispose(); }
        }
    }

    private static async Task RunHttp(HostOptions options, HostFileLogger logger,
        Func<IToolCatalogView, IToolCatalogView>? catalogForTest, CancellationToken stoppingToken, Func<IFoundationSessionWorker, IReadOnlyList<McpServerTool>,
            IReadOnlyList<McpServerTool>>? toolsForTest = null)
    {
        await using var operatorEndpoint = OperatorEndpoint
            .Start(options, async token => await CreateHostSessionCore(options, true, catalogForTest, token, toolsForTest));
        using var operatorStopping = stoppingToken.Register(() => operatorEndpoint?.Stop());
        LocalStabilityTelemetry.StartupStage("host.operator.started");
        LocalStabilityTelemetry.StartupStage("http.builder.begin");
        var builder = WebApplication.CreateBuilder(HttpHostOptions.Create());
        LocalStabilityTelemetry.StartupStage("http.builder.end");
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.AddProvider(logger);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseSetting("urls", options.HttpPrefix);
        builder.Services.AddHttpContextAccessor();
        var mcp = builder.Services.AddMcpServer(o => o.ServerInstructions = ReleaseCatalogData.Releases[options.ReleaseKey].Instructions)
            .WithToolErrors()
            .WithHttpTransport(o => {
            // ADR 0058 D1: every HTTP client keeps an initialize session with its own worker; never inherit the SDK default (Stateless).
            o.SessionMode = HttpServerSessionMode.Stateful;
            o.ConfigureSessionOptions = (context, server, token) => {
                var session = CreateSession(options, catalogForTest, toolsForTest);
                var hostSession = CreateHostSession(options, session);
                try
                {
                    using var scope = session.Pipeline.EnterSession();
                    var tools = new McpServerPrimitiveCollection<McpServerTool>();
                    foreach (var tool in hostSession.Tools) tools.Add(tool);
                    // Keep the resource and prompt capabilities registered on the server builder; only the tools are per session.
                    server.Capabilities ??= new ServerCapabilities();
                    server.Capabilities.Tools ??= new ToolsCapability();
                    server.ToolCollection = tools;
                    // Stateful transport restores each POST's execution context. Never keep the initialize request in the session.
                    var requests = context.RequestServices.GetRequiredService<IHttpContextAccessor>();
                    server.Filters.Request.CallToolFilters.Add(next => (request, cancellation) => {
                        if (requests.HttpContext is { } post) request.Items[HostSession.PostAbortKey] = post.RequestAborted;
                        return next(request, cancellation);
                    });
                    server.Filters.Request.ListToolsFilters.Add(hostSession.ListToolsFilter);
                    server.Handlers.CallToolHandler = new NativeDiagnosticProbeTool(session.Worker, options.ReleaseKey).Handler(hostSession);
                    var http = new HttpSession(session, hostSession, operatorEndpoint, token);
                    server.Filters.Message.IncomingFilters.Add(http.Receive);
                    server.Filters.Message.OutgoingFilters.Add(http.Send);
                    context.Items[typeof(HttpSession)] = http;
                    return Task.CompletedTask;
                }
                catch { hostSession.Dispose(); throw; }
            };
            // RunSessionHandler is experimental in the current SDK (MCPEXP002); the host needs it to bind each session to its worker
            // and Operator registration for the session's lifetime (ADR 0058 D7: suppressed at this use site only).
#pragma warning disable MCPEXP002
            o.RunSessionHandler = (context, server, token) => ((HttpSession)context.Items[typeof(HttpSession)]!).Run(server, token);
#pragma warning restore MCPEXP002
        });
        ToolHostPipeline.RegisterHandlers(mcp, options.ReleaseKey);
        var app = builder.Build();
        LocalStabilityTelemetry.StartupStage("http.app.built");
        var boundary = new HttpRequestBoundary(options);
        app.Use(boundary.Invoke);
        app.MapMcp("/mcp");
        app
            .MapGet("/mcp/health", () => new {
                status = "ok", fileVersion = typeof(HostOptions).Assembly.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>()
                    .Single(attribute => attribute.Key == "TiaMcpRelease").Value, releaseKey = options.ReleaseKey, profile = ReleaseCatalogData
                    .Releases[options.ReleaseKey].ProfileName
            });
        app.MapGet("/mcp/ready", () => new { mcpHostReady = true, releaseKey = options.ReleaseKey, nativeAcceptance = "NOT RUN" });
        using var stopping = app.Lifetime.ApplicationStopping.Register(WorkerShutdown.StopAll);
        using var started = app.Lifetime.ApplicationStarted.Register(() => LocalStabilityTelemetry.StartupStage("http.listening"));
        LocalStabilityTelemetry.StartupStage("http.run.begin");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, operatorEndpoint?.ShutdownToken ?? CancellationToken.None);
        // Console's synchronized reader can block even from ReadLineAsync. It must
        // never hold up HTTP startup or shutdown; this reader ends with the process.
        try
        {
            await app.StartAsync(stoppingToken);
            if (Environment.GetEnvironmentVariable("TIA_MCP_WORKBENCH_STARTED") == "1" && Console.IsInputRedirected)
                _ = Task.Run(() => ReadOwnedControl(operatorEndpoint, lifetime.Token));
            await app.WaitForShutdownAsync(lifetime.Token);
        }
        finally { lifetime.Cancel(); await app.DisposeAsync(); }
    }

    private static async Task ReadOwnedControl(OperatorEndpoint? endpoint, CancellationToken token)
    {
        try
        {
            while (await Console.In.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                // The launcher owns this redirected input handle; EOF alone never stops an HTTP host.
                if (line == "tiamcp.host-control/1 shutdown")
                {
                    if (endpoint?.ShutdownFromOwnedInput() == true) return;
                    Console.Error.WriteLine("Host control: HOST_BUSY");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) /* swallow(teardown): host shutdown cancels its owned control reader */ { }
        catch (IOException error) { OperatorEndpoint.Report(error); }
    }

}
