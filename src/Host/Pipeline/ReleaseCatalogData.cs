using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModelContextProtocol.Server;
using TiaMcp.Logic;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.ToolPipeline.ModelContextProtocol;

namespace TiaMcp.FoundationHost;

// Presentation is selected here; FoundationCatalog never branches on a release key.
internal sealed record ReleaseCatalogData(string Instructions, bool HasLite, bool RetainUnavailable,
    bool UseDeclaredDiscovery, IReadOnlyList<string> ManifestSupplementaryReleases, StringComparer NameComparer,
    string DefaultExampleProfile, IReadOnlyDictionary<string, string> ExampleProfiles,
    IReadOnlyDictionary<string, string> ManifestReturnTypes)
{
    internal string ProfileName { get; init; } = "plc-foundation";
    internal bool RegisterDiscoveryHandlers { get; init; }
    internal bool CatalogCallDiscipline { get; init; }
    internal bool HasManifestCatalog { get; init; }
    internal bool SharedSession { get; init; } = true;
    internal bool ExtendedWorkerStatus { get; init; } = true;
    internal bool StartSupervisorOnRead { get; init; }
    internal bool NativeObservations { get; init; } = true;
    internal IReadOnlyList<string> ObservationSet { get; init; } = new[] {
        "environment", "group", "group.fix", "assemblies", "tool-names", "reflection", "reflection-deny",
        "session.GetState", "session.ListPortalProcessProjects", "session.GetProjectTree", "session.ConnectPortal",
        "session.ValidateAutomationContext" };

    // Direct V20/V21 ports publish declaration errors, check caller files at the host and page at the client text limit.
    // Earlier direct ports retain Foundation argument errors, worker-side file access and the worker channel size limit.
    private static readonly string[] DeclaredPortReleases = TiaMcp.Adapters.Contracts.ReleaseRange.Since("20");
    internal static bool DeclaredPortInputAndPaging(string release) => DeclaredPortReleases.Contains(release, StringComparer.Ordinal);

    // Sent once to every client: rules first, then the shortest call chains. Background belongs in GetToolUsage.
    private const string DiscoveryInstructions = """
        HARD RULES
        - Attach first, to the running TIA Portal that has the project open. Use OpenProject only when no running instance has it open. If several match, let the user choose.
        - Offline first. Before changing PLC or hardware structure, check GetOnlineState. If the PLC is online, ask the user before DisconnectOnlinePlc.
        - Preview first. For a tool with dryRun, preview with dryRun=true. If the tool supports apply, repeat the same inputs with dryRun=false, copy the declared expectedPlanHash, expectedInventoryHash and expectedProjectFile values from the preview and set the required confirm flags to true. data.nextStep, when present, names the follow-up call with the values the server knows.
        - Approval. By default WRITE and ONLINE-WRITE calls wait for a person in the Workbench. You cannot approve them. After a denial or timeout, stop and ask.
        - Unknown outcome. After OUTCOME_UNKNOWN never repeat the call. Read GetCallResult(requestId) and inspect the target first.
        - Save, close and download only when the user asks, each as its own call.
        - Live values. Project data and block exports are offline values, not process values. For a running CPU use a live-value tool such as GetPlcLiveValuesS7. One reading is a snapshot.

        DO NOT MISREAD
        - switches.approval.readOnly=true only means that you cannot change the approval switch. The session and the project are not read-only.
        - Every registered tool can be called. The server itself refuses what it cannot do (UNSUPPORTED_CAPABILITY, PRECONDITION_FAILED). UNVERIFIED_BEHAVIOR and NOT RUN describe test evidence; they do not forbid a call.

        SHORTEST CALL CHAINS
        1. Connect: InitializeEnvironment > ListPortalProcessProjects > ConnectPortal(processId) > AttachOpenProject(projectName, expectedProjectFile) > GetProjectTree
        2. Change a block: ExportPlcBlock > GetPlcBlockEditCapabilities > PatchPlcBlockDocument > ImportPlcBlock > CompilePlcSoftware
        3. Anything else: FindTools (complete catalog) > GetToolUsage(toolName, operation) > the tool, or CallTool when it is not listed

        LOOK UP
        - Every reply is a V4 envelope: ok, data, error, meta. Check meta.outcome, meta.completeness and meta.warnings.
        - GetToolUsage gives this release's call examples, input origins and result interpretation.
        - Parameters: softwarePath is the PLC or HMI software path exactly as GetProjectTree shows it. devicePath and itemPath are arrays of exact names from GetProjectTree. Pass typed values as their schema types, never as JSON-encoded strings.
        - When GetSessionState data.libraries lists enabled component libraries, search them with ListStandardPackages(query) and reuse a matching block's interface card before writing a new PLC block. data.libraries.pending lists blocks the operator picked; prefer them.
        """;

    private static readonly Lazy<MethodInfo[]> s_attributedMethods = new(() => typeof(ToolHostPipeline).Assembly
        .GetTypes().SelectMany(type => type.GetMethods())
        .Where(method => method.GetCustomAttribute<McpServerToolAttribute>() != null).ToArray());

    // The compact profile: the call chains of the instructions plus lists, compile, save, state, results and usage, then the way to every
    // other tool. The tools are the same on every release. ToolListTextTests keeps the list below 40 KB.
    internal static readonly IReadOnlyList<string> CompactNames = [
        "InitializeEnvironment", "ListPortalProcessProjects", "ConnectPortal", "AttachOpenProject", "GetProjectTree", "GetSessionState",
        "GetOnlineState", "GetSoftwareTree", "ListPlcBlocks", "GetPlcBlockInfo", "ListPlcTagTables", "ListPlcTags",
        "ExportPlcBlock", "GetPlcBlockEditCapabilities", "PatchPlcBlockDocument", "ImportPlcBlock", "CompilePlcSoftware", "CompilePlcDiagnostics",
        "SaveProject", "GetApprovalStatus", "GetCallResult", "GetExportContent", "GetToolUsage",
        "FindTools", "CallTool", "PreviewToolCall", "RunReadOnlyToolBatch"];

    internal sealed record Roster(IReadOnlyList<string> PreferredOrder, IReadOnlyList<string> LiteNames);

    internal static IReadOnlyDictionary<string, Roster> Rosters { get; } =
        TiaMcp.Adapters.Contracts.ReleaseRange.All.ToDictionary(key => key, key =>
        {
            var entries = ToolUsageCatalog.ProfileEntries(key);
            var names = entries.Select(row => (string)row!["currentName"]!);
            var lite = entries.Where(row => row!["profiles"]!.AsArray().Any(profile => (string?)profile == "lite"))
                .Select(row => (string)row!["currentName"]!);
            return new Roster(
                names.Append("GetCallResult").Append("GetApprovalStatus").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
                lite.Append("GetCallResult").Append("GetApprovalStatus").Distinct(StringComparer.Ordinal).ToArray());
        }, StringComparer.Ordinal);

    private static readonly ReleaseCatalogData Presentation = new(DiscoveryInstructions, true, true, true,
        TiaMcp.Adapters.Contracts.ReleaseRange.All, StringComparer.Ordinal,
        "plc-foundation", new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ManagePlcGitRepository"] = "CallToolResult",
            ["RunPlcCompanionTool"] = "CallToolResult",
            ["DecodePlcSimaticMl"] = "CallToolResult",
            ["CheckProductUpdate"] = "CallToolResult",
            ["GenerateAcceptanceReport"] = "CallToolResult",
            ["GetEnvironmentDiagnostics"] = "CallToolResult"
        }) { RegisterDiscoveryHandlers = true, CatalogCallDiscipline = true, HasManifestCatalog = true };

    internal static IReadOnlyDictionary<string, ReleaseCatalogData> Releases { get; } =
        Rosters.Keys.ToDictionary(key => key, _ => Presentation, StringComparer.Ordinal);

    internal static IReadOnlyList<string> KnownIssueLinks(string displayName)
    {
        const string V21Hotfix = "https://docs.tia.siemens.cloud/r/en-us/v21.0/tia-portal-hotfixes-readme/improvements-in-update-2-hotfix-1/";
        return displayName switch
        {
            "V20" => ["https://docs.tia.siemens.cloud/r/en-us/v20-updates/tia-portal-updates-readme/improvements-in-step-7/improvements-in-update-4"],
            "V21" => [V21Hotfix + "program-stability-when-using-eigen-engineering-agent",
                V21Hotfix + "deletion-of-invalid-networks-during-compilation"],
            _ => []
        };
    }

    internal string ExampleProfile(string name) => ExampleProfiles.GetValueOrDefault(name, DefaultExampleProfile);

    internal IEnumerable<MethodInfo> Declarations(string release)
    {
        var familyMethods = FamilyToolDeclarations.Methods(release, RetainUnavailable).ToArray();
        var names = familyMethods.Select(Name).ToHashSet(StringComparer.Ordinal);
        var order = Rosters[release].PreferredOrder;
        var discovery = order.Count == 0 ? Enumerable.Empty<MethodInfo>() : s_attributedMethods.Value
            .Where(method => !names.Contains(Name(method)) && order.Contains(Name(method), StringComparer.Ordinal));
        return familyMethods.Concat(discovery).Where(method => UseDeclaredDiscovery || ToolExecution.Table[Name(method)] == "host");
    }

    internal static string Name(MethodInfo method) => method.GetCustomAttribute<McpServerToolAttribute>()!.Name ?? method.Name;
}

internal sealed record WorkerSupervisorState(System.Text.Json.Nodes.JsonObject Legacy, bool Faulted, bool Started,
    long Generation, int Active, int Queued, double TimeoutSeconds, System.Text.Json.Nodes.JsonNode? TimeoutPolicy,
    System.Text.Json.Nodes.JsonNode? Fault, System.Text.Json.Nodes.JsonNode? Readiness,
    System.Text.Json.Nodes.JsonNode? Binding, System.Text.Json.Nodes.JsonArray PreviousGenerations);

internal static class WorkerSupervisorReplies
{
    internal static System.Text.Json.Nodes.JsonObject Fault(Exception error, string operation, bool dispatched,
        long? bindingEpoch, long? channelRequestId, int? processId)
        => new() { ["cause"] = error.GetType().Name, ["message"] = error.Message,
            ["operation"] = operation, ["dispatched"] = dispatched, ["outcome"] = dispatched ? "unknown" : "not-started",
            ["observedUtc"] = DateTimeOffset.UtcNow.ToString("O"), ["bindingEpoch"] = bindingEpoch,
            ["channelRequestId"] = channelRequestId, ["processId"] = processId };

    internal static System.Text.Json.Nodes.JsonObject Snapshot(string release, WorkerSupervisorState state)
    {
        if (!ReleaseCatalogData.Releases[release].ExtendedWorkerStatus)
        {
            var legacy = (System.Text.Json.Nodes.JsonObject)state.Legacy.DeepClone();
            legacy["readiness"] = state.Readiness?.DeepClone();
            return legacy;
        }
        return new System.Text.Json.Nodes.JsonObject { ["enabled"] = true,
            ["state"] = state.Faulted ? "Faulted" : state.Active > 0 ? "Busy" : state.Started ? "Ready" : "NotStarted",
            ["generation"] = state.Generation, ["active"] = state.Active, ["queued"] = state.Queued,
            ["timeoutSeconds"] = state.TimeoutSeconds, ["timeoutPolicy"] = state.TimeoutPolicy?.DeepClone(),
            ["fault"] = state.Fault?.DeepClone(), ["readiness"] = state.Readiness?.DeepClone(),
            ["binding"] = state.Binding?.DeepClone(), ["previousGenerations"] = state.PreviousGenerations.DeepClone() };
    }
    internal static System.Text.Json.Nodes.JsonObject Restart(bool confirmed, bool success,
        System.Text.Json.Nodes.JsonObject worker)
    {
        var result = ResponseMeta.Unstamped(success);
        if (!confirmed) result["dryRun"] = true;
        else if (success) result["restarted"] = true;
        result["worker"] = worker;
        return result;
    }
}
