using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool;
internal static partial class MergeCheck
{

    private static bool ResourceDiscoveryInput(string path) => path is "eng/scripts/checks/Test-ResourceDiscovery.py"
        or "eng/scripts/checks/offline_fixtures.py" or "eng/scripts/checks/tool_usage_checks.py" or "eng/scripts/mcp_results.py";

    // release_tool_families also validates these keys against TiaReleases.props, already covered by WidePath.
    private static bool ReleaseKeysInput(string path) => path is "eng/scripts/checks/release_tool_families.py"
        or "src/Openness/Adapters.Contracts/Releases/OpennessApi.AssemblyIdentity.cs";

    // Transport and usage import Snapshot's engine_overrides. Only the Snapshot CLI loads the migration helpers.
    private static bool ContractRuntimeInput(string path) => ResourceDiscoveryInput(path)
        || ReleaseKeysInput(path) || path is "eng/scripts/checks/Snapshot-ToolContracts.py"
            or "src/Openness/Adapters.Contracts/Releases/ReleaseToolFamilies.cs";

    private static bool TransportScriptInput(string path) => ContractRuntimeInput(path)
        || path is "eng/scripts/checks/Test-FoundationTransport.py" or "eng/scripts/checks/Test-StdioFraming.py" or "eng/scripts/checks/call_latency.py";

    private static bool CampaignInput(string path) => ResourceDiscoveryInput(path) || path is "eng/scripts/checks/Test-CampaignInputs.py" or CampaignProgram;

    internal const string NoticesCheck = "check-notices";

    // Shipped components change only through these: project files, the decoder runtime, the notices and the comparison itself.
    // Package versions, third_party/ and content/ are wide already.
    internal static bool NoticesInput(string path) => path is Sbom.NoticesPath or "eng/release/Packaging/Sbom.cs"
            or "eng/release/Packaging/DecoderPython.cs" or "src/Core/Logic/ModelContextProtocol/DecoderRuntime.cs"
        || Under(path, "src") && (Path.GetExtension(path) is ".csproj" or ".props" or ".targets" || Path.GetFileName(path) == "packages.lock.json");

    private static void AddChecks(Plan plan, string[] changes, string dotnet, string python, string api, string output)
    {
        void Tool(string name, params string[] args) => plan.Checks.Add(new(name, dotnet, [typeof(Program).Assembly.Location, name, .. args]));
        void Py(string name, string script, params string[] args) => plan.Checks.Add(new(name, python, ["eng/scripts/checks/" + script, .. args]));
        foreach (var name in new[] { "generate-catalogs", "generate-tool-usage", "generate-release-migration", "generate-tool-capability-matrix" }) Tool(name, "-Check");
        foreach (var name in new[] { "check-tools-list", "check-script-tool-calls", "check-adapter-boundary", "check-tia-features" }) Tool(name);
        Tool("check-analyzer-warnings", "-Check", "-DiagnosticsDirectory", Path.Combine(output, "analyzers"));
        Py("contract-verify", "Snapshot-ToolContracts.py", "verify");
        plan.Checks.Add(new("match-plc-name", dotnet, ["run", "eng/scripts/checks/Test-MatchPlcName.cs", "--", "-SourceOnly"]));
        bool Changed(params string[] names) => plan.Wide || changes.Any(path => names.Any(name => path == "eng/scripts/checks/" + name));
        // The managed proxy-identity stand-in compiles its production inputs unchanged; it runs when one of them changes.
        if (plan.Wide || changes.Any(FoundationProxyIdentity.Inputs.Contains))
            plan.Checks.Add(new("proxy-identity", dotnet, ["run", FoundationProxyIdentity.Program, "--", "-WorkDir", Path.Combine(output, "proxy-identity")]));
        void SelfTest(string script, bool dependencyChanged = false)
        {
            if (dependencyChanged || Changed(script)) Py(Path.GetFileNameWithoutExtension(script), script, "--self-test");
        }
        bool resources = changes.Any(ResourceDiscoveryInput);
        SelfTest("Test-ReleaseApprovalGate.py", resources);
        SelfTest("Test-RelocatedBundle.py", resources || changes.Any(ReleaseKeysInput));
        SelfTest("Test-ReleaseSmoke.py", resources || Changed("Test-ReleaseApprovalGate.py"));
        SelfTest("Compare-NativeCallOrder.py");
        SelfTest("Test-NativeLifecycle.py", Changed("offline_fixtures.py"));
        SelfTest("Test-NativeMcpSession.py", Changed("offline_fixtures.py") || changes.Contains("eng/scripts/mcp_results.py"));
        // The manifests and example inputs are already covered by RuleSixPath.
        SelfTest("Test-RealTasks.py", changes.Contains("eng/scripts/mcp_results.py"));
        SelfTest("Test-ResourceDiscovery.py", resources);
        if (plan.Wide || changes.Any(TransportScriptInput))
            Py("Test-FoundationTransport", "Test-FoundationTransport.py", "--self-test");
        if (changes.Any(ContractRuntimeInput) || Changed("phase6_groups.py", "snapshot_text_migration.py"))
            Py("contract-self-test", "Snapshot-ToolContracts.py", "self-test");
        if (resources || Changed("Test-V21Ecosystem.py"))
            Py("ecosystem-self-test", "Test-V21Ecosystem.py", "--self-test", "--output", Path.Combine(output, "ecosystem"));
        var campaignInputs = changes.Where(CampaignInput).ToArray();
        if (plan.Wide || campaignInputs.Length != 0)
        {
            foreach (var path in campaignInputs) Reason(plan.Builds, "file:" + CampaignProgram, path);
            if (plan.Wide) Reason(plan.Builds, "file:" + CampaignProgram, "wide change");
            Py("campaign-self-test", "Test-CampaignInputs.py", "--self-test");
            Py("campaign-validator-self-test", "Test-CampaignInputs.py", "--validator-self-test");
        }
        var notices = plan.Wide ? ["wide change"] : changes.Where(NoticesInput).ToArray();
        if (notices.Length != 0)
        {
            Tool(NoticesCheck);
            foreach (var path in notices)
                foreach (var build in new[] { "eight-release-table", SourceHostProject }.Concat(Sbom.BuiltPrograms.Select(row => row.Project)))
                    Reason(plan.Builds, build, path);
        }
        if (plan.Wide || changes.Any(path => new[] { "src/Openness/Adapters", "src/Openness/Adapters.Contracts",
            "src/Openness/PlcWorker" }.Any(dir => Under(path, dir))
            || CoreInput(path)))
        {
            plan.Checks.Add(new("adapter-inputs", dotnet, ["run", "--no-build", "-c", "Release", "src/Openness/Adapters/build/Test-AdapterInputs.cs", "--",
                "--source-root", "src", "--public-api-root", api, "--evidence-directory", Path.Combine(output, "adapter-inputs")], true));
            plan.Checks.Add(new("worker-isolation", dotnet, ["run", "--no-build", "-c", "Release", "src/Openness/Adapters/build/Test-WorkerIsolation.cs", "--",
                "--evidence-directory", Path.Combine(output, "worker-isolation"), "--native-call-weaver",
                    ProjectOutputs.NativeCallWeaver], true));
            Reason(plan.Builds, "file:src/Openness/Adapters/build/Test-AdapterInputs.cs", "adapter-inputs");
            Reason(plan.Builds, "file:src/Openness/Adapters/build/Test-WorkerIsolation.cs", "worker-isolation");
            Reason(plan.Builds, "eight-release-table", "worker-isolation");
        }
        if (plan.Wide || plan.Builds.ContainsKey(DiagnosticsProject) || changes.Any(path => Under(path, "src/Openness/Adapters") || Under(path,
            "eng/native-call-weaver")) || Changed("Test-NativeDiagnostics.py"))
        {
            Reason(plan.Builds, DiagnosticsProject, "native-diagnostics");
            Reason(plan.Builds, "eng/native-call-weaver/NativeCallWeaver.csproj", "native-diagnostics");
            plan.Checks.Add(new("native-diagnostics", python, ["eng/scripts/checks/Test-NativeDiagnostics.py", "--fixture",
                ProjectOutputs.Directory("TiaMcp.NativeCallDiagnostics.Tests", "Release") + "/TiaMcp.NativeCallDiagnostics.Tests.exe",
                "--weaver", ProjectOutputs.NativeCallWeaver, "--output", Path.Combine(output, "native-diagnostics")], true));
        }
    }

    private static void AddWorkerChecks(Plan plan, string[] changes, bool all, int parallelism, string dotnet, string python, string api, string output,
        string? transportFallback)
    {
        bool transport = plan.Wide || changes.Any(path =>
            new[] { "src/Host/FoundationHost", "src/Host/Pipeline", "src/Channels/WorkerChannel", "src/Openness/PlcWorker", "src/Core/Shared", "src/Host",
                "eng/msbuild",
                "src/Openness/Adapters/Diagnostics", "src/Openness/Adapters/Session",
                    "tests/TestFixtures/TiaMcp.WorkerChannel.TransportFixture" }.Any(dir => Under(path, dir))
            || CoreInput(path)
            || FormerSharedSources.Contains(path)
            || TransportScriptInput(path)
            || path is "src/Openness/Adapters/Native/Session/SessionCallbackPrimitives.cs"
                or "src/Openness/Adapters/Native/Session/SessionProcessIdentity.cs");
        bool worker = WorkerChange(plan.Wide, changes);
        bool approval = all || changes.Any(path =>
            new[] { "src/Host/FoundationHost", "src/Host/Pipeline", "src/Channels/WorkerChannel", "src/Openness/PlcWorker", "src/Openness/Adapters",
                "src/Openness/Adapters.Contracts", "src/Core/Shared", "src/Host", "eng/msbuild" }.Any(dir => Under(path, dir))
            || CoreInput(path)
            || FormerSharedSources.Contains(path)
            || (Under(path, "src") || Under(path, "eng/release")) && path.Contains("Approval", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("eng/release/Packaging/Prepare", StringComparison.Ordinal)
            || path.StartsWith("eng/release/Packaging/Bundle", StringComparison.Ordinal)
            || path.StartsWith("eng/release/Prepare", StringComparison.Ordinal)
            || path.StartsWith("eng/release/Bundle", StringComparison.Ordinal)
            || path is "eng/release/Packaging/PlcReleaseChecks.cs" or "eng/release/Packaging/ReleaseCommands.cs"
                or "eng/release/Packaging/PackageDependencies.cs" or "eng/release/Packaging/TiaReleaseMatrix.cs");
        if (!transport && !worker && !approval) return;
        var reason = plan.Wide ? "wide change" : string.Join(", ", changes);
        Reason(plan.Builds, "eight-release-table", reason);
        Reason(plan.Builds, SourceHostProject, reason);
        Reason(plan.Builds, "plc-fixtures", reason);
        var host = ProjectOutputs.FoundationHost + "/TiaMcp.FoundationHost.exe";
        void Py(string name, string script, bool post, params string[] args) =>
            plan.Checks.Add(new(name, python, ["eng/scripts/checks/" + script, .. args], PostSuite: post, Isolated: true));
        if (approval)
        {
            foreach (var key in new[] { "20", "21" })
            {
                var name = "approval-v" + key + "-host";
                var sdk = Path.Combine(api, ReleaseCommands.PlcWorkerApi(key).Directory);
                Py(name, "Test-ReleaseApprovalGate.py", false, "--product", "engine", "--major", key, "--exe", host,
                    "--portal-root", sdk, "--public-api", sdk, "--plc-worker", ReleaseCommands.ReleasePlcFixture(output, key),
                    // Short temp root: the gate copies the whole PublicAPI tree below it, and long worktree names otherwise exceed MAX_PATH.
                    "--temp-root", Path.Combine(output, "ag" + key), "--output", Path.Combine(output, name));
            }
        }
        if (transport)
        {
            Reason(plan.Builds, TransportFixtureProject, reason);
            var maxParallel = TransportParallelism(transportFallback, parallelism).ToString(CultureInfo.InvariantCulture);
            var fixture = ProjectOutputs.Directory("TiaMcp.WorkerChannel.TransportFixture", "Release")
                + "/TiaMcp.WorkerChannel.TransportFixture.exe";
            Py("foundation-transport", "Test-FoundationTransport.py", true, "--max-parallel", maxParallel, "--host-exe", host, "--fixture", fixture,
                "--releases", "14sp1", "15.1", "16", "17", "18", "19", "--temp-root", Path.Combine(output, "transport-temp"),
                "--output", Path.Combine(output, "transport"));
            Py("foundation-transport-plc", "Test-FoundationTransport.py", true, ["--max-parallel", maxParallel, "--host-exe", host, "--fixture", fixture,
                "--plc-worker", "--releases", .. CatalogJson.Keys,
                "--plc-sdk-worker", "20=" + ReleaseCommands.ReleasePlcFixture(output, "20"),
                "--plc-sdk-worker", "21=" + ReleaseCommands.ReleasePlcFixture(output, "21"),
                "--public-api-root", api, "--temp-root", Path.Combine(output, "transport-plc-temp"), "--output", Path.Combine(output, "transport-plc")]);
            Py("stdio-framing", "Test-StdioFraming.py", true, "--exe", host, "--release", "19", "--iterations", "2000",
                "--output", Path.Combine(output, "stdio-framing"));
        }
        if (!worker) return;
        Reason(plan.Builds, ApiCompileProject, reason);
        Reason(plan.Builds, "campaign-file-program", reason);
        // The V20/V21 native safety self-tests run as labeled rows of the harness suite, which builds Native.Tests.
        foreach (var key in new[] { "20", "21" })
        {
            Py("usage-v" + key + "-plc", "Test-ToolUsage.py", false, "--foundation-host", host,
                "--plc-worker", key + "=" + ReleaseCommands.ReleasePlcFixture(output, key), "--public-api-root", api,
                "--releases", key, "--evidence", Path.Combine(output, "usage-v" + key + "-plc"),
                "--coverage-output", Path.Combine(output, "usage-v" + key + "-plc.json"));
            Py("campaign-inputs-v" + key + "-plc", "Test-CampaignInputs.py", false, "--exe", host, "--major", key,
                "--public-api", Path.Combine(api, ReleaseCommands.PlcWorkerApi(key).Directory),
                "--plc-worker", ReleaseCommands.ReleasePlcFixture(output, key), "--output", Path.Combine(output, "campaign-v" + key + "-plc"));
        }
    }

    // The engine harness, its host domain helper and the native safety programs select the harness suite.
    internal static bool EngineHarnessChange(string[] changes) => changes.Any(path =>
        new[] { "tests/Host/TiaMcp.Harness", "tests/Host/TiaMcp.Harness.Tests" }.Any(dir => Under(path, dir))
        || path == "tests/Host/TiaMcp.ToolPipeline.Tests/DomainShapeProgram.cs");

    // src/Core as it was before Logic and Shared moved under it: those two select only through their own former src/Logic and src/Shared entries.
    private static bool CoreInput(string path) => Under(path, "src/Core") && !Under(path, "src/Core/Logic") && !Under(path, "src/Core/Shared");

    // ARCH-TAIL-1b moved these out of src/Shared (now src/Core/Shared); they keep selecting the transport, worker and approval checks they selected there.
    internal static readonly string[] FormerSharedSources = [ToolUsageGenerator.Output, "src/Core/Logic/ModelContextProtocol/ToolUsageCatalog.cs",
        "src/Workbench/Core/Environment/WindowsFirewallRule.cs"];

    // Worker inputs select the worker checks and the adapter-diagnostics and harness suites (both read the eight-release table).
    internal static bool WorkerChange(bool wide, string[] changes) => wide || changes.Any(path =>
        new[] { "src/Openness/PlcWorker", "src/Channels/WorkerChannel", "src/Openness/Adapters", "src/Openness/Adapters.Contracts", "src/Host/Pipeline",
            "src/Host/FoundationHost",
            "src/Core/Shared", "src/Host", "eng/msbuild", "content/reference/tool-catalog", "content/reference/tool-examples",
                "eng/native-call-weaver",
            "tests/Openness/TiaMcp.Adapters.Native.Tests", "tests/Openness/TiaMcp.Adapters.ApiCompileChecks",
            "tests/Openness/TiaMcp.Adapters.Diagnostics.Tests" }.Any(dir => Under(path, dir))
        || CoreInput(path)
        || FormerSharedSources.Contains(path)
        || ContractRuntimeInput(path) || CampaignInput(path)
        || path is "eng/scripts/checks/Test-ToolUsage.py"
            or "eng/release/Generators/CatalogGenerator.cs" or "eng/release/Generators/CatalogData.cs"
            or "eng/release/Generators/ToolUsageGenerator.cs" or "eng/release/Generators/ToolCountGenerator.cs");

    internal static string TransportFallbackPath(string root, Func<string[], CommandResult> git) =>
        Path.Combine(Path.GetDirectoryName(TimingHistory(root, git))!, "transport-parallelism-4.txt");

    internal static int TransportParallelism(string? transportFallback, int parallelism) =>
        Math.Min(File.Exists(transportFallback) ? 4 : 8, parallelism);

    internal static IDictionary<string, string?> CheckEnvironment(Job job, string output, string api,
        IDictionary<string, string?> environment)
    {
        var result = new Dictionary<string, string?>(environment, StringComparer.OrdinalIgnoreCase);
        if (!job.Isolated) return result;
        var directory = Path.GetFullPath(Path.Combine(output, "checks", job.Name));
        foreach (var child in new[] { "config", "temp", "local-app-data", "app-data" }) Directory.CreateDirectory(Path.Combine(directory, child));
        // The approval host checks take a short --temp-root that must already exist (other scripts create their own and refuse an existing one).
        int tempRoot = Array.IndexOf(job.Arguments, "--temp-root");
        if (job.Name.StartsWith("approval-v", StringComparison.Ordinal) && job.Name.EndsWith("-host", StringComparison.Ordinal)
            && tempRoot >= 0 && tempRoot + 1 < job.Arguments.Length) Directory.CreateDirectory(job.Arguments[tempRoot + 1]);
        File.WriteAllText(Path.Combine(directory, "config/approval.settings"), "enabled=true\ntimeoutSeconds=120\n");
        result["TIA_MCP_DATA_DIRECTORY"] = directory;
        result["TIA_MCP_DIAGNOSTICS_DIRECTORY"] = Path.Combine(directory, "diagnostics");
        result["TEMP"] = result["TMP"] = result["TMPDIR"] = Path.Combine(directory, "temp");
        result["LOCALAPPDATA"] = Path.Combine(directory, "local-app-data");
        result["APPDATA"] = Path.Combine(directory, "app-data");
        result["TIA_MCP_RELEASE_TEMP_ROOT"] = Path.GetFullPath(output);
        result["TIA_MCP_TEST_PUBLIC_API_ROOT"] = api;
        result["TIA_MCP_WRITE_GUARD"] = "1";
        result["TIA_MCP_BUNDLE_ROOT"] = result["CLAUDE_PLUGIN_ROOT"] = null;
        result[ReleaseCommands.PlcReleaseSystemTempVariable] = Path.GetFullPath(Path.Combine(output, "file-apps"));
        return result;
    }

    // Python is a bundle process name, so native diagnostics must finish outside the updater group.
    internal static IEnumerable<Job> UpdaterCompanionChecks(Plan plan) =>
        plan.Checks.Where(job => job.Serial && job.Name != "native-diagnostics");
}
