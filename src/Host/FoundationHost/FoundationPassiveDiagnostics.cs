using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using ModelContextProtocol.Server;
using TiaMcp.Versioning;
using TiaMcp.PlcWorker;

namespace TiaMcp.FoundationHost;

// Registration checks are pure managed; Bootstrap readiness probes only local registry/files and the current Windows token.
internal static class FoundationPassiveDiagnostics
{
    internal const string Contract = "legacy-host-passive-diagnostics-v1";
    internal const int MaxTools = 1024;
    internal const int RosterPageLimit = 50;
    // The fixed false/plc-foundation/not-probed values below describe this diagnostic's scope; they never gate a call.
    internal const string NotAGate = "Scope marker only: verification status, not a certification gate. It does not change Workbench write approval.";
    internal const string ScopeMarkers = "upstreamResponseCompatible, nativeCertified, host.productionAccepted, selectedRelease.catalogState and "
        + "probes.nativeAcceptance are fixed scope markers of this structural check. " + NotAGate
        + " Real-machine verification status: see the behavior ledger in data.behaviorCapabilities.";
    // recommendedNextTool when the machine or the selected folder holds the other release of this major (V21 and V21.1).
    private const string SelectRelease = "(select release key ";
    internal static bool OtherReleaseInstalled(JsonObject readiness)
        => ((string?)readiness["recommendedNextTool"])?.StartsWith(SelectRelease, StringComparison.Ordinal) == true;
    private const int RosterPageCharacters = 16384;
    internal readonly record struct InstallationLocation(string? Path, string? Source);
    internal static bool RequiresOpennessInstallation(IFoundationWorker worker)
        => worker is IFoundationSessionWorker { Bundled: true } || worker is WorkerClient client && client.IsReleasePlcWorker();
    internal static JsonObject Readiness(string releaseKey) => Readiness(releaseKey, (string?)null, (string?)null);
    internal static JsonObject Readiness(string releaseKey, string? hostApiDirectory, string? hostApiDirectorySource,
        Func<string, InstallationLocation>? installationProbe = null)
        => Readiness(releaseKey, hostApiDirectory, hostApiDirectorySource, installationProbe ?? FindTiaInstallation, CurrentUserInOpennessGroup);
    internal static JsonObject Readiness(string releaseKey, Func<string, string?> installationProbe, Func<bool> groupProbe)
        => Readiness(releaseKey, null, null, key => {
            var path = installationProbe(key);
            return new InstallationLocation(path, path == null ? null : "registry");
        }, groupProbe);
    internal static JsonObject Readiness(string releaseKey, string? hostApiDirectory, string? hostApiDirectorySource,
        Func<string, InstallationLocation> installationProbe, Func<bool> groupProbe)
    {
        var release = TiaVersionCatalog.Get(releaseKey);
        InstallationLocation installation;
        if (!string.IsNullOrWhiteSpace(hostApiDirectory))
            installation = new InstallationLocation(ExactApiDirectory(release, hostApiDirectory), hostApiDirectorySource ?? "host-option");
        else installation = installationProbe(releaseKey);
        string? installPath = installation.Path;
        bool installed = !string.IsNullOrWhiteSpace(installPath);
        // ADR 0060 D2: the machine (or the explicit folder) holds another release of this major, e.g. V21.1 while 21 is selected.
        var other = installed ? null : !string.IsNullOrWhiteSpace(hostApiDirectory) ? release.InstalledAs(hostApiDirectory)
            : TiaVersionCatalog.All.FirstOrDefault(row => row.MajorVersion == release.MajorVersion && row.Key != release.Key
                && !string.IsNullOrWhiteSpace(installationProbe(row.Key).Path));
        bool groupOk = groupProbe();
        bool ready = installed && groupOk;
        string cause = other != null
            ? $"TIA Portal {other.Label(false)} is installed; release key {release.Key} does not use it."
            : !installed
            ? $"TIA Portal {release.Label(false)} or its Openness API files were not found"
                + (string.IsNullOrWhiteSpace(hostApiDirectory) ? "." : " in the folder this server was started with.")
            : groupOk ? "" : "Current user is not in the required Siemens TIA Openness group.";
        // What names the wrong folder is corrected or removed; only without one is the installation itself missing.
        string? wrong = installed || string.IsNullOrWhiteSpace(hostApiDirectory) ? null
            : hostApiDirectorySource == "environment" ? "the TiaPortalLocation environment variable" : "the --tia-portal-location option (or --public-api)";
        string fix = other != null ? other.SelectInsteadOf(release, false)
            : wrong != null
            ? $"Correct {wrong} to the TIA Portal {release.Label(false)} folder, or remove it so that the installation is found automatically; "
                + "run `tia doctor` for details."
            : !installed
            ? $"Install TIA Portal {release.Label(false)} with the Openness option, or set TiaPortalLocation to its installation folder; run `tia doctor` for details."
            : groupOk ? "" : "Add the current Windows user to the local 'Siemens TIA Openness' group, sign out and back in, then restart the MCP client.";
        string wrongZh = hostApiDirectorySource == "environment" ? "TiaPortalLocation" : "--tia-portal-location / --public-api";
        string fixZh = other != null ? other.SelectInsteadOf(release, true)
            : wrong != null
            ? $"请将 {wrongZh} 改为 TIA Portal {release.Label(true)} 的目录，或删除该设置以自动查找安装目录；运行 `tia doctor` 查看详情。"
            : !installed
            ? $"请安装 TIA Portal {release.Label(true)} 并选择 Openness 选项，或将 TiaPortalLocation 设置为安装目录；运行 `tia doctor` 查看详情。"
            : groupOk ? "" : "请将当前 Windows 用户添加到本机“Siemens TIA Openness”组，注销并重新登录，然后重启 MCP 客户端。";
        string next = other != null ? SelectRelease + other.Key + ")" : !installed ? "(install TIA Portal)" : !groupOk ? "EnsureOpennessUserGroup"
            : "ConnectPortal";
        string reason = ready ? "TIA Portal" + (release.RealMachineVerified ? "" : " " + release.Label(false))
            + " and Openness group are ready. Call ConnectPortal to connect to a TIA Portal process." : cause + " " + fix;
        var environment = new JsonObject
        {
            ["tiaVersionInUse"] = release.MajorVersion, ["tiaVersionDetected"] = installed ? release.MajorVersion : null,
            ["opennessGroupOk"] = groupOk, ["tiaInstallPath"] = installed ? installPath : null,
            ["installSource"] = installation.Source,
            ["serverVersion"] = TiaMcp.Logic.ModelContextProtocol.UpdateLogic.InstalledVersion(
                typeof(FoundationPassiveDiagnostics).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
                System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(
                    typeof(FoundationPassiveDiagnostics).Assembly)?.InformationalVersion),
            ["transport"] = Environment.GetEnvironmentVariable("MCP_TRANSPORT") ?? "stdio",
            ["ready"] = ready, ["cause"] = ready ? null : cause,
            ["recommendedFix"] = ready ? null : fix, ["recommendedFixZh"] = ready ? null : fixZh
        };
        return new JsonObject
        {
            ["ready"] = ready, ["environment"] = environment,
            ["recommendedNextTool"] = next, ["recommendedReason"] = reason,
            ["cause"] = ready ? null : cause, ["recommendedFix"] = ready ? null : fix,
            ["recommendedFixZh"] = ready ? null : fixZh
        };
    }

    internal static void AddReadiness(JsonObject result, JsonObject readiness)
    {
        foreach (var pair in readiness) result[pair.Key] = pair.Value?.DeepClone();
        if (result["probes"] is JsonObject probes && readiness["environment"] is JsonObject environment)
        {
            probes["installedTia"] = environment["tiaInstallPath"] == null ? "not-found" : "found";
            probes["groupMembership"] = environment["opennessGroupOk"]?.GetValue<bool>() == true ? "member" : "not-member";
        }
    }

    internal static InstallationLocation FindTiaInstallation(string releaseKey)
    {
        var release = TiaVersionCatalog.Get(releaseKey);
        return TiaInstallRoot.Find(release, Accept(release));
    }

    internal static InstallationLocation FindTiaInstallation(string releaseKey, TiaInstallRoot.MachineView machine)
    {
        var release = TiaVersionCatalog.Get(releaseKey);
        return TiaInstallRoot.Find(release, Accept(release), machine);
    }

    private static Func<string?, string, string?> Accept(TiaVersionDescriptor release)
        => (root, source) => TiaMcp.Shared.OpennessEnvironment.NamesRelease(root, source, release.Key) ? ExactApiPath(release, root) : null;

    private static string? ExactApiPath(TiaVersionDescriptor release, string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || root.StartsWith("\\\\", StringComparison.Ordinal)) return null;
        try
        {
            string full = Path.GetFullPath(root);
            string? driveRoot = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(driveRoot) || new DriveInfo(driveRoot).DriveType == DriveType.Network) return null;
            var apiDirectory = release.FindApiDirectory(full);
            return apiDirectory == null || !ApiMatchesRelease(release, apiDirectory) ? null : full;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security
                .SecurityException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            /* swallow(env-probe): an unusable local install path is not evidence of a matching release installation. */
            return null;
        }
    }

    internal static string? ExactApiDirectory(TiaVersionDescriptor release, string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || directory.StartsWith("\\\\", StringComparison.Ordinal)) return null;
        try
        {
            string full = Path.GetFullPath(directory);
            string? driveRoot = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(driveRoot) || new DriveInfo(driveRoot).DriveType == DriveType.Network) return null;
            var apiDirectory = release.FindApiDirectory(full);
            return apiDirectory != null && ApiMatchesRelease(release, apiDirectory) ? apiDirectory : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security
                .SecurityException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            /* swallow(env-probe): an unusable host API directory cannot establish release readiness. */
            return null;
        }
    }

    // The doctor's identity rule (TiaVersionDescriptor.MatchesApiAssembly), never the file version: a V21.1 installation's V21
    // compatibility API is 21.0.0.0 with file version 2101. Shared with the runtime resolver and the Workbench detection.
    private static bool ApiMatchesRelease(TiaVersionDescriptor release, string apiDirectory) => release.MatchesApiDirectory(apiDirectory);

    private static bool CurrentUserInOpennessGroup()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.Groups == null) return false;
            foreach (var sid in identity.Groups)
            {
                try
                {
                    string? name = sid.Translate(typeof(NTAccount)).Value;
                    if (string.Equals(name, "Siemens TIA Openness", StringComparison.OrdinalIgnoreCase)
                        || name?.EndsWith("\\Siemens TIA Openness", StringComparison.OrdinalIgnoreCase) == true) return true;
                }
                catch (IdentityNotMappedException) /* swallow(env-probe): an unresolved token SID cannot establish group membership. */ { }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security
                .SecurityException or InvalidOperationException or PlatformNotSupportedException)
        {
            /* swallow(env-probe): unavailable token group data is not proof of Openness group membership. */
            return false;
        }
        return false;
    }

    internal static JsonObject Inspect(string releaseKey, bool nativeSessionConfigured, IReadOnlyList<McpServerTool> tools,
        IReadOnlySet<string>? sourceOperations = null, int offset = 0, int limit = RosterPageLimit)
    {
        var release = TiaVersionCatalog.Get(releaseKey);
        if (tools.Count > MaxTools) throw new InvalidOperationException();
        if (offset < 0 || offset > tools.Count || limit < 1 || limit > RosterPageLimit) throw new ArgumentOutOfRangeException();
        sourceOperations ??= WorkerOperations.Names.Concat(new[] { "plc-analysis.ExportBlockDocument", WorkerOperations.BlockPage })
            .Concat(TiaMcp.Adapters.Contracts.ReleaseToolFamilies.All.SelectMany(
            family => WorkerOperations.FamilyNames(family.Name).Select(operation => family.OperationPrefix + "." + operation)))
            .ToHashSet(StringComparer.Ordinal);
        var families = FamilyToolContract.Families(releaseKey).ToArray();
        var names = tools.Select(t => t.ProtocolTool.Name).ToArray();
        if (names.Any(name => name.Length > 128)) throw new InvalidOperationException();
        bool unique = names.Distinct(StringComparer.Ordinal).Count() == names.Length;
        bool schemas = tools.All(t => ObjectSchema(t.ProtocolTool.InputSchema));
        bool mappings = FoundationTools.Definitions.Where(d => FoundationTools.Available(d, releaseKey))
            .All(d => names.Contains(d.Name, StringComparer.Ordinal) && (d.ResponseMember == "ImportStaging" || sourceOperations.Contains(d.Operation)))
            && families.SelectMany(family => family.Tools.Where(name => TiaMcp.Adapters.Contracts.ReleaseToolFamilies.Available(releaseKey, name)))
                .All(name => names.Contains(name, StringComparer.Ordinal)
                    && FamilyToolContract.WiredOperations(name, releaseKey).All(sourceOperations.Contains));
        var roster = new JsonArray();
        int rosterCharacters = 2;
        foreach (var tool in tools.OrderBy(t => t.ProtocolTool.Name, StringComparer.Ordinal).Skip(offset).Take(limit))
        {
            var name = tool.ProtocolTool.Name;
            var definition = FoundationTools.Definitions.SingleOrDefault(d => d.Name == name);
            bool familyTool = TiaMcp.Adapters.Contracts.ReleaseToolFamilies.IsMigratedDeclaration(name)
                && !TiaMcp.Adapters.Contracts.ReleaseToolFamilies.UsesFoundationCandidate(name);
            var operations = familyTool ? FamilyToolContract.WiredOperations(name, releaseKey) : null;
            bool engineWorker = !familyTool && definition == null && HostConfiguration.CurrentOrNull?.Catalog?.Find(name)?.Execution == "worker";
            var row = new JsonObject {
                ["name"] = name, ["execution"] = familyTool && operations!.Length != 0 || definition != null && definition.ResponseMember != "ImportStaging"
                    || engineWorker ? "worker-protocol" : "host-only", ["wiredOperation"] = familyTool ? operations!.FirstOrDefault() : definition?
                    .ResponseMember == "ImportStaging" ? null : definition?.Operation ?? (engineWorker ? "engine.invoke" : null),
                    ["objectSchemaContractValid"] = ObjectSchema(tool.ProtocolTool.InputSchema)
            };
            if (familyTool) row["wiredOperations"] = new JsonArray(operations!.Select(operation => (JsonNode)JsonValue.Create(operation)!).ToArray());
            int rowCharacters = row.ToJsonString().Length + 1;
            if (roster.Count != 0 && rosterCharacters + rowCharacters > RosterPageCharacters) break;
            roster.Add(row);
            rosterCharacters += rowCharacters;
        }
        var probes = new JsonObject();
        foreach (var key in new[] {
                "installedTia", "installedPublicApi", "sdkCompatibility", "groupMembership", "permission", "connectReadiness", "workerAvailability",
                    "connectionState", "portalProcesses", "projectState", "automationContext", "nativeAcceptance"
            })
            probes[key] = "not-probed";
        return new JsonObject {
            ["contract"] = Contract, ["scope"] = "managed host registration and structural schema checks only",
            ["upstreamResponseCompatible"] = false, ["nativeCertified"] = false, ["notAGate"] = ScopeMarkers,
            ["selectedRelease"] = new JsonObject {
                ["key"] = release.Key, ["displayName"] = release.Label(false), ["catalogState"] = "plc-foundation", ["catalogMeaning"] =
                    "Build-target metadata only; not installed or accepted capability.", ["notAGate"] = NotAGate
            },
            ["host"] = new JsonObject {
                ["profile"] = "plc-foundation", ["productionAccepted"] = false, ["nativeSessionConfigured"] = nativeSessionConfigured,
                    ["nativeCallsDisabledByDefault"] = false, ["nativeCallsDisabledByConfiguration"] = !nativeSessionConfigured, ["nativeGateMeaning"] =
                    "Configuration only; this diagnostic never invokes the worker even when enabled.", ["notAGate"] = NotAGate
            },
            ["checks"] = new JsonObject {
                ["uniqueRegisteredNames"] = unique, ["objectSchemaContracts"] = schemas, ["foundationOperationsInSourceAllowlist"] = mappings, ["passed"] =
                    unique && schemas && mappings, ["meaning"] =
                    "Structural checks only; not complete JSON Schema validation, tool execution, PLC semantics or native readiness."
            },
            ["registeredToolCount"] = tools.Count, ["registeredTools"] = roster, ["probes"] = probes,
            ["nextOffset"] = offset + roster.Count < tools.Count ? offset + roster.Count : null,
            ["sideEffects"] = new JsonObject {
                ["workerInvoked"] = false, ["tiaLaunchedOrAttached"] = false, ["groupInspectedOrRepaired"] = false, ["persistentSettingsChanged"] = false },
            ["recommendedNextTool"] = "RunCapabilitySelfTest"
        };
    }
    // Deliberately bounded structural contract, not a JSON Schema evaluator.
    private static bool ObjectSchema(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("type", out var type) || type.GetString() != "object" || !schema
                .TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object || !schema
                .TryGetProperty("additionalProperties", out var extra) || extra.ValueKind != JsonValueKind.False)
            return false;
        if (!schema.TryGetProperty("required", out var required)) return true;
        return required.ValueKind == JsonValueKind.Array && required.EnumerateArray()
            .All(x => x.ValueKind == JsonValueKind.String && props.TryGetProperty(x.GetString()!, out _));
    }
}

internal static class LegacyHostToolRegistry
{
    internal static IReadOnlyList<McpServerTool> Create(IFoundationWorker worker, string releaseKey, bool nativeSessionConfigured,
        string? apiDirectory = null, string? apiDirectorySource = null, Func<JsonObject>? readinessProvider = null,
        Func<IReadOnlyList<McpServerTool>>? usageRoster = null, Func<string, string>? exampleProfile = null, bool hostPorts = true,
        IReadOnlyDictionary<string, string>? presets = null)
    {
        TiaVersionCatalog.Get(releaseKey);
        var tools = FoundationTools.Create(worker, releaseKey).Concat(FamilyToolContract.Create(worker, releaseKey)).Concat(OfflineXmlTools.Create())
            .Concat(OfflineCompositionTools.Create()).Concat(OfflineBlockCompositionTools.Create()).Concat(OfflineSymbolManifestTools.Create())
            .Concat(OfflineLadderTools.Create()).ToList();
        tools.RemoveAll(t => TiaMcp.Adapters.Contracts.ReleaseToolFamilies.Contains(t.ProtocolTool.Name)
            && !TiaMcp.Adapters.Contracts.ReleaseToolFamilies.Available(releaseKey, t.ProtocolTool.Name));
        tools.Add(PlcCrossReferenceAnalysis.Create(worker, releaseKey));
        tools.Add(PlcIoListAnalysis.Create(worker, releaseKey));
        tools.Add(new ImportOrderTool());
        tools.AddRange(WorkbenchControlTools.Create(worker, releaseKey));
        tools.AddRange(GenerationTool.Create(releaseKey));
        tools.AddRange(OfflineHelpTool.Create(releaseKey));
        Func<JsonObject> readiness = readinessProvider ?? (() => worker is WorkerClient plc
            ? plc.Readiness(() => FoundationPassiveDiagnostics.Readiness(releaseKey, apiDirectory, apiDirectorySource))
            : FoundationPassiveDiagnostics.Readiness(releaseKey, apiDirectory, apiDirectorySource));
        tools.AddRange(FoundationPassiveDiagnosticTools.Create(releaseKey, nativeSessionConfigured, usageRoster ?? (() => tools), readiness));
        tools.Add(new ToolUsageTool(releaseKey, usageRoster ?? (() => tools), exampleProfile ?? ReleaseCatalogData.Releases[releaseKey].ExampleProfile));
        var wrapped = new McpServerTool[tools.Count];
        Func<JsonObject>? readinessForTool = FoundationPassiveDiagnostics.RequiresOpennessInstallation(worker) ? readiness : null;
        Parallel.For(0, tools.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            wrapped[i] = new UsageHintTool(new FoundationV4Tool(tools[i], releaseKey, readinessForTest: readinessForTool,
                sharedSession: worker is IFoundationSessionWorker { SharedSession: true }, readinessProvider: readiness));
        });
        tools.Clear(); tools.AddRange(wrapped);
        CompatibilityTools.Apply(tools, releaseKey, () => SharedSessionState.For(worker).Identity);
        CanonicalBatchTools.Apply(tools, releaseKey, () => SharedSessionState.For(worker).Identity, SharedSessionState.For(worker).Unsettled);
        presets ??= TiaMcp.Logic.V4.ParameterPresets.Empty;
        for (int i = 0; i < tools.Count; i++)
            if (TiaMcp.Logic.V4.CanonicalToolParameters.Aliases(tools[i].ProtocolTool.Name).Count != 0
                || TiaMcp.Logic.V4.CanonicalToolParameters.HasStringDevice(tools[i].ProtocolTool.Name)
                || presets.ContainsKey("expectedProjectFile")
                || TiaMcp.Logic.V4.ParameterPresets.Names(tools[i].ProtocolTool.Name, tools[i].ProtocolTool.InputSchema, presets).Length != 0)
                tools[i] = new CanonicalParameterTool(tools[i], releaseKey, presets: presets);
        if (hostPorts)
        {
            var all = FoundationHostPorts.Create(worker, releaseKey, tools.AsReadOnly(), readiness, apiDirectory);
            tools.Clear(); tools.AddRange(all);
        }
        foreach (var tool in tools)
            tool.ProtocolTool.Description = TiaMcp.Logic.V4.BehaviorCapabilities.Describe(releaseKey,
                tool.ProtocolTool.Name, tool.ProtocolTool.Description);
        return tools.AsReadOnly();
    }
}
