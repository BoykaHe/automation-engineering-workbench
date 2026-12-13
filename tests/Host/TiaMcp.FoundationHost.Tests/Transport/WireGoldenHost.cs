using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.McpSdk;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

// Child-process entry for the wire characterisation tests (ADR 0058, 7A-1). It runs the product host through the same
// test seam as the HTTP session fixture, on stdio or HTTP. Without --wire-inject the host is unchanged, so tools/list is the
// product catalog; with it two registered foundation tools are replaced by fault tools, one of each SDK tool kind.
internal static class WireGoldenHost
{
    internal const string Argument = "--wire-golden-fixture";
    internal const string Inject = "--wire-inject";

    internal static int Run(string[] args)
    {
        var root = TiaMcp.Core.Protocol.Locations.BundleLayout.ExtractRootOption(args, out var hostArgs);
        TiaMcp.Core.Protocol.Locations.BundleLayout.Initialize(AppContext.BaseDirectory, root);
        bool inject = hostArgs.Contains(Inject);
        hostArgs = hostArgs.Where(arg => arg != Inject).ToArray();
        var options = TiaMcp.FoundationHost.HostOptions.Parse(hostArgs, AppContext.BaseDirectory);
        using var stopping = new CancellationTokenSource();
        if (options.Transport == "http")
        {
            // stdin belongs to the parent only on HTTP; its end stops the host. On stdio the SDK owns stdin and ends at EOF.
            new Thread(() => { while (Console.In.ReadLine() != null) { } stopping.Cancel(); })
                { IsBackground = true, Name = "Wire golden fixture input" }.Start();
        }
        using var logger = new TiaMcp.FoundationHost.HostFileLogger(options.ReleaseKey);
        return TiaMcp.FoundationHost.SharedReleaseHost.RunForTest(options, logger, source => source, stopping.Token,
            inject ? WireFaultTools.Install : null).GetAwaiter().GetResult();
    }
}

// The fault tools replace registered foundation tools of the V21 catalog, so it still has exactly one implementation per name.
// Each SDK tool kind is served the three ways the product serves tools, then the host adds its session layers (SessionTool,
// HostSession) as for every tool:
// - bare: nothing between the tool and those layers, so an escaping exception meets the SDK's own mapping (ADR 0058, 7A-0 section);
// - worker path: McpServer.WrapTools, as the pipeline serves worker-executed catalog tools and the session fixture tool;
// - foundation path: UsageHintTool(FoundationV4Tool), as LegacyHostToolRegistry serves foundation tools.
// Without a fault each tool returns the reply its path accepts as success, so a fault row differs from the success row only by the
// exception: a V4 envelope on the worker path and for declared tools, a legacy success reply ({"success":true}) elsewhere.
internal static class WireFaultTools
{
    internal const string BareSubclass = "ListPlcBlocks";
    internal const string BareDeclared = "GetProjectInfo";
    internal const string WorkerSubclass = "ListPlcTypes";
    internal const string WorkerDeclared = "ListPlcTagTables";
    internal const string FoundationSubclass = "GetPlcTypeInfo";
    internal static readonly string[] Names = [BareSubclass, BareDeclared, WorkerSubclass, WorkerDeclared, FoundationSubclass];
    // Files in the host's data directory (the test's WireHost.Directory) that the hang mode writes for the cancellation test.
    internal const string HangEntered = "wire-hang-entered";
    internal const string HangCancelled = "wire-hang-cancelled";

    internal static IReadOnlyList<McpServerTool> Install(TiaMcp.FoundationHost.IFoundationSessionWorker worker, IReadOnlyList<McpServerTool> tools)
    {
        foreach (string name in Names)
            if (tools.Count(tool => tool.ProtocolTool.Name == name) != 1) throw new InvalidOperationException("Missing foundation tool " + name);
        var replaced = new Dictionary<string, McpServerTool>
        {
            [BareSubclass] = new FaultTool(BareSubclass, v4: false),
            [BareDeclared] = Declared(BareDeclared),
            [WorkerSubclass] = McpServer.WrapTools(new McpServerTool[] { new FaultTool(WorkerSubclass, v4: true) }).Single(),
            [WorkerDeclared] = McpServer.WrapTools(new[] { Declared(WorkerDeclared) }).Single(),
            [FoundationSubclass] = new TiaMcp.FoundationHost.UsageHintTool(
                new TiaMcp.FoundationHost.FoundationV4Tool(new FaultTool(FoundationSubclass, v4: false), "21")),
        };
        return tools.Select(tool => replaced.GetValueOrDefault(tool.ProtocolTool.Name, tool)).ToArray();
    }

    // McpServerTool.Create through DeclaredToolMetadata.CreateToolCore, the product's declared-tool path (OfflineHelpTool, GenerationTool).
    private static McpServerTool Declared(string name)
    {
        var method = typeof(WireFaultTools).GetMethod(nameof(DeclaredFault), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        return DeclaredToolMetadata.CreateToolCore(method, new McpServerToolCreateOptions { Name = name, Description = "Wire golden declared fault fixture." },
            _ => null!, "21");
    }

    // The SDK passes a returned CallToolResult through unchanged and binds the request context without a schema entry.
    [Description("Wire golden declared fault fixture.")]
    private static CallToolResult DeclaredFault(RequestContext<CallToolRequestParams> request, [Description("Fault to raise.")] string mode)
    {
        Raise(mode, "declared");
        return V4Success(request.Params!.Name, "declared", mode);
    }

    private static void Raise(string mode, string kind)
    {
        switch (mode)
        {
            case "coded-invalid-params":
                throw new McpProtocolException("Wire fixture invalid params from the " + kind + " tool.", null, McpErrorCode.InvalidParams);
            case "coded-internal": throw new McpProtocolException("Wire fixture internal error from the " + kind + " tool.", null, McpErrorCode.InternalError);
            case "uncoded": throw new McpException("Wire fixture uncoded error from the " + kind + " tool.");
            case "unexpected": throw new InvalidOperationException("Wire fixture unexpected error from the " + kind + " tool.");
        }
    }

    // A worker-shaped V4 success: structuredContent and its text mirror, built as the fixture worker builds its reply
    // (EngineSessionFixture: called tool name, request id, the unverified-behaviour warning of the current behaviour policy).
    private static CallToolResult V4Success(string tool, string kind, string mode)
    {
        var body = Envelope.Create(new JsonObject { ["kind"] = kind, ["mode"] = mode }, null, new Meta(DateTimeOffset.UtcNow, "21",
            tool, Guid.NewGuid().ToString("N"), Outcome.Succeeded, Execution.ReadOnly, BehaviorPolicy.Current, Completeness.Complete, null,
            new[] { new Warning(WarningCode.UnverifiedBehavior, "Wire fixture behavior.", new Dictionary<string, JsonElement>()) }));
        string text = V4Json.Serialize(body);
        return new CallToolResult {
            IsError = false, StructuredContent = StructuredContentBoundary.ToElement(JsonNode.Parse(text)), Content = [new TextContentBlock { Text = text }] };
    }

    // McpServerTool subclass, the shape of most product tools.
    private sealed class FaultTool(string name, bool v4) : McpServerTool
    {
        private readonly Tool tool = new()
        {
            Name = name, Description = "[L1][Diagnostics][READ] Wire golden subclass fault fixture.",
            InputSchema = JsonSerializer.SerializeToElement(new JsonObject { ["type"] = "object", ["properties"] = new JsonObject {
                ["mode"] = new JsonObject { ["type"] = "string" } }, ["additionalProperties"] = false }),
        };
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool => tool;
        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken =
                default)
        {
            string mode = request.Params?.Arguments is { } args && args.TryGetValue("mode", out var value) ? value.GetString() ?? "" : "";
            Raise(mode, "subclass");
            if (mode == "progress")
            {
                // The product's worker progress relay (set up by WrapTools), as a worker reports progress during a call.
                var relay = McpServer.WorkerProgressRelay() ?? throw new InvalidOperationException("No progress token.");
                relay("{\"progress\":1,\"total\":4,\"message\":\"first\"}");
                relay("{\"progress\":3,\"total\":4,\"message\":\"second\"}");
            }
            if (mode == "hang")
            {
                string directory = Environment.GetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY")!;
                File.WriteAllText(Path.Combine(directory, HangEntered), "");
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                finally { if (cancellationToken.IsCancellationRequested) File.WriteAllText(Path.Combine(directory, HangCancelled), ""); }
            }
            return v4 ? V4Success(name, "subclass", mode)
                : new CallToolResult { Content = [new TextContentBlock { Text = "{\"success\":true,\"value\":\"" + mode + "\"}" }] };
        }
    }
}
