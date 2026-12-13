using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.McpSdk;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

// The net48 engine harness delegates its moved host checks to this net10 process.
// The normal registered test runner still executes every test in this assembly.
internal static class DomainShapeProgram
{
    private static int Main(string[] args) => TiaMcp.Tests.Shared.FixtureCrashGuard.Run(() =>
    {
        if (args.Length < 2 || args[^2] != "--bundle-directory") return Run(args);

        // Load the checks in the same context as the bundle. Their strongly typed
        // attributes, configuration statics and reflected types must share identity.
        var context = new BundleContext(Path.GetFullPath(args[^1]));
        var helper = context.LoadFromAssemblyPath(typeof(DomainShapeProgram).Assembly.Location);
        using var scope = context.EnterContextualReflection();
        var run = helper.GetType(typeof(DomainShapeProgram).FullName!, true)!.GetMethod(nameof(Run), BindingFlags.Static | BindingFlags.NonPublic)!;
        return run.CreateDelegate<Func<string[], int>>()(args[..^2]);
    });

    private sealed class BundleContext(string directory) : AssemblyLoadContext
    {
        protected override Assembly Load(AssemblyName name)
        {
            string path = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(path)) return LoadFromAssemblyPath(path);

            // Only the shared frameworks this process runs on may supply a missing dependency, as for the bundle's own host.
            // The helper's app-local package copies win the default context when they are newer than the installed
            // framework, so the framework file is located directly and loaded here; the whole framework set then
            // binds inside this context (only CoreLib stays shared, as the runtime requires).
            string? framework = FrameworkDirectories.Select(folder => Path.Combine(folder, name.Name + ".dll")).FirstOrDefault(File.Exists);
            if (framework == null) throw new FileNotFoundException("Missing bundle dependency: " + path, path);
            return LoadFromAssemblyPath(framework);
        }

        private static readonly string SharedRoot = Directory.GetParent(Path.GetDirectoryName(typeof(object).Assembly.Location)!)!.Parent!.FullName;

        // The host lists the app's deps file and one per resolved shared framework (Microsoft.NETCore.App, Microsoft.AspNetCore.App).
        private static readonly string[] FrameworkDirectories = (AppContext.GetData("APP_CONTEXT_DEPS_FILES") as string
                ?? throw new InvalidOperationException("The host did not set APP_CONTEXT_DEPS_FILES; the shared framework folders are unknown."))
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(file => Path.GetDirectoryName(Path.GetFullPath(file))!)
            .Where(folder => folder.StartsWith(SharedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private static int Run(string[] args)
    {
        var results = new List<object>();
        int failed = 0;
        Checks(args, (ok, name) => { results.Add(new { ok, name }); if (!ok) failed++; });
        Console.WriteLine("HOST-DOMAIN:" + JsonSerializer.Serialize(results));
        return failed == 0 ? 0 : 1;
    }

    // The harness reads these results as a HOST-DOMAIN receipt; DomainShapeChecks rows call them in-process.
    internal static void Checks(string[] args, Action<bool, string> Check)
    {
        if (args.Length == 2 && args[0] is ("--hardware-contracts" or "--engineering-shape"))
        {
            HostConfiguration.ReleaseKey = args[1];
            var pipeline = typeof(McpServer).Assembly;
            if (args[0] == "--hardware-contracts") HardwareContractsTests.Run(pipeline, Check);
            else
            {
                PilotToolChecks.RunHost(pipeline, Check);
                CfcShapeChecks.RunHost(pipeline, Check);
                SafetyShapeChecks.RunHost(pipeline, Check);
                SecurityDeepShapeChecks.RunHost(pipeline, Check);
                SessionToolChecks.Run(pipeline, Check);
                MotionProDiagClassicHmiShapeChecks.RunHost(pipeline, Check);
                HardwareNetworkShapeChecks.RunHost(pipeline, Check);
                TechnologyMappingShapeChecks.RunHost(pipeline, Check);
                UnifiedHmiDomainShapeChecks.Run(pipeline, Check);
                SivarcShapeChecks.RunHost(pipeline, Check, args[1] == "20");
                DomainShapeChecks.RunHost(pipeline, Check, args[1]);
            }
            return;
        }
        if (args.Length == 1 && args[0] == "--runtime-channel-api-shape")
        {
            RuntimeChannelsShapeChecks.RunApi(Check);
            return;
        }
        if (args.Length == 1 && args[0] == "--runtime-assembly-shape")
        {
            // The net10 host's protocol assembly; the worker side of these rows stays in the net48 harness.
            var protocol = typeof(TiaMcp.OnlineChannels.Runtime.S7LiveReader).Assembly;
            foreach (var name in new[] { "S7LiveReader", "OpcUaLiveReader", "S7WebApiChannel", "UnifiedOpenPipeChannel" })
                Check(protocol.GetType("TiaMcp.OnlineChannels.Runtime." + name) != null,
                    name + " belongs to the protocol assembly with its namespace preserved");
            Check(protocol.GetType("TiaMcp.OnlineChannels.Runtime.PlcSimAdvancedChannel") == null,
                "PlcSimAdvancedChannel stays out of the host protocol assembly");
            Check(!protocol.GetReferencedAssemblies().Any(reference => reference.Name!.StartsWith("Siemens.Engineering", StringComparison.Ordinal)
                || reference.Name.StartsWith("Siemens.Simatic.Simulation", StringComparison.Ordinal) || reference.Name
                    .StartsWith("TiaMcp.Engine.", StringComparison.Ordinal)),
                "Runtime assembly has no engineering dependency");
            Check(!protocol.GetTypes().Any(type => type.FullName!.Contains("NativeCall")), "Runtime assembly is not woven");
            return;
        }
        if (args.Length != 1 || args[0] is not ("--domain-shape" or "--runtime-channel-shape")) throw new ArgumentException("Expected a domain shape mode.");
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var catalog = new EmptyCatalog();
        using var lifetime = new ImportStagingHostLifetime();
        var invoker = new WorkerToolInvoker(catalog, null!, lifetime);
        var local = (IReadOnlyDictionary<string, MethodInfo>)typeof(WorkerToolInvoker).GetField("local", all)!.GetValue(invoker)!;
        if (args[0] == "--runtime-channel-shape")
        {
            foreach (var name in new[] { "GetPlcWebVars", "GetPlcWebDiagnostics", "GetUnifiedRuntimeTags", "GetUnifiedRuntimeAlarms" })
                Check(local.ContainsKey(name) && local[name].GetParameters().All(p => p.Name != "dryRun"), name + " exposed (read-only, no dryRun)");
            foreach (var name in new[] { "WritePlcWebVars", "WriteUnifiedRuntimeTags", "InvokeUnifiedOpenPipe" })
            {
                var method = local[name];
                Check(Equals(method.GetParameters().Single(p => p.Name == "dryRun").DefaultValue, true), name + " defaults to preview");
                Check(Equals(method.GetParameters().Single(p => p.Name == "confirmWrite").DefaultValue, false), name + " requires explicit confirmWrite");
            }
            var modeTool = local["SetPlcWebOperatingMode"];
            Check(Equals(modeTool.GetParameters().Single(p => p.Name == "dryRun").DefaultValue, true), "SetPlcWebOperatingMode defaults to preview");
            Check(Equals(modeTool.GetParameters().Single(p => p.Name == "confirmModeChange").DefaultValue, false),
                    "SetPlcWebOperatingMode requires explicit confirmModeChange");
            foreach (var name in new[] { "GetPlcWebVars", "WritePlcWebVars", "GetPlcWebDiagnostics", "SetPlcWebOperatingMode" })
                Check(Equals(local[name].GetParameters().Single(p => p.Name == "ignoreCertificateErrors").DefaultValue, false), name
                        + " validates certificates by default");
            return;
        }
        var callback = new CallbackInvoker();
        HostConfiguration.Worker = null!;
        McpServer.ConfigureToolBridge(catalog, callback, () => false, new HashSet<string>());
        foreach (var domain in new[] {
                (Type: typeof(RuntimeTools), Count: 5), (Type: typeof(RuntimeChannelTools), Count: 8), (Type: typeof(PlcSimAdvancedTools), Count: 5) })
        {
            var type = domain.Type;
            var target = invoker.LocalTarget(type);
            Check(type.IsSealed && !typeof(IDisposable).IsAssignableFrom(type), type.Name + " tools are sealed and non-disposable");
            Check(ReferenceEquals(target, invoker.LocalTarget(type)), type.Name + " tools are singletons");
            var methods = type.GetMethods(all).Where(method => method.GetCustomAttribute<McpServerToolAttribute>() != null).ToArray();
            Check(methods.Length == domain.Count, type.Name + " runtime tool count");
            foreach (var method in methods)
            {
                var name = method.GetCustomAttribute<McpServerToolAttribute>()!.Name!;
                Check(!method.IsStatic && local[name] == method && ReferenceEquals(target, invoker.LocalTarget(method.DeclaringType!)), type.Name
                        + " instance ownership: " + method.Name);
                Check(typeof(McpServer).GetMethod(method.Name, all) == null, method.Name + " has no CLI caller or static forwarder");
            }
            if (type == typeof(RuntimeTools))
            {
                var putGet = (Func<string, JsonObject>)type.GetField("_putGet", all)!.GetValue(target)!;
                // PutGetResult preserves the node. Crossing the SDK's JsonElement boundary preserves its contents.
                var data = new JsonObject();
                var body = new JsonObject { ["data"] = data };
                bool sameNode = ReferenceEquals(RuntimeTools.PutGetResult("fixture-device", body), data);
                bool Dispatched(string path, int call)
                {
                    var actual = putGet(path);
                    return callback.Calls == call && callback.Name == "GetPlcPutGetAccess" && callback.Path == path
                        && (int?)actual["call"] == call && JsonNode.DeepEquals(actual, callback.Data);
                }
                bool first = Dispatched("fixture-device", 1);
                bool second = Dispatched("other-device", 2);
                Check(sameNode && first && second, "Runtime project reads share the current engineering session through its dispatcher");
            }
            else if (type == typeof(PlcSimAdvancedTools))
                Check(type.GetFields(all).Single(field => field.Name == "_service").FieldType.Name == "PlcSimAdvancedPortService"
                    && !type.GetFields(all).Any(field => field.FieldType.Name == "IEngineeringSession"), type.Name
                        + " uses its worker port and needs no engineering session");
            else Check(type.GetConstructors().All(constructor => constructor.GetParameters().Length == 0), type.Name + " needs no engineering session");
        }
        var runtime = typeof(TiaMcp.OnlineChannels.Runtime.S7LiveReader).Assembly;
        Check(runtime.GetType("TiaMcp.OnlineChannels.Runtime.PlcSimAdvancedChannel") == null, "net10 host protocol assembly excludes PlcSimAdvancedChannel");
        Check(runtime.GetType("TiaMcp.PlcWorker.Runtime.PlcSimAdvancedAdapter") == null, "net10 host protocol assembly excludes PlcSimAdvancedAdapter");
    }

    private sealed class EmptyCatalog : IToolCatalogView
    {
        public IReadOnlyDictionary<string, ToolDescriptor> All { get; } = new Dictionary<string, ToolDescriptor>();
        public IReadOnlyDictionary<string, ToolDescriptor> IncludingUnavailable => All;
        public IReadOnlyList<ToolDescriptor> Lite { get; } = Array.Empty<ToolDescriptor>();
        public JsonArray BehaviorCapabilities { get; } = new();
        public ToolDescriptor? Find(string name, bool includeUnavailable = false) => null;
    }

    private sealed class CallbackInvoker : IToolInvoker
    {
        internal JsonObject Data { get; private set; } = new();
        internal int Calls { get; private set; }
        internal string? Name, Path;
        public ToolInvocationResult Invoke(string name, ToolArguments arguments, bool preview)
        {
            Name = name; Path = arguments.Json.GetProperty("devicePath").GetString();
            Data = new JsonObject { ["call"] = ++Calls, ["marker"] = Guid.NewGuid().ToString("N") };
            return new ToolInvocationResult(new CallToolResult { StructuredContent = StructuredContentBoundary.ToElement(new JsonObject { ["data"] = Data }) },
                    false);
        }
        public Task<ToolInvocationResult> InvokeAsync(string name, ToolArguments arguments, bool preview) => Task.FromResult(Invoke(name, arguments, preview));
        public Error? Bind(string name, ToolArguments arguments, out IBoundToolCall? call) => throw new NotSupportedException();
        public Error? ValidateArguments(ToolDescriptor tool, JsonElement arguments, JsonElement schema, bool typedFamiliesOnly = false) =>
            throw new NotSupportedException();
        public McpServerTool CreateTool(ToolDescriptor tool) => throw new NotSupportedException();
    }
}
