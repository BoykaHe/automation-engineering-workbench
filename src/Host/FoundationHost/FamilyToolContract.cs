using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using TiaMcpServer.ModelContextProtocol;
using OptionalPorts = TiaMcp.Shared;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.ToolPipeline.Siemens.Services;
using TiaMcp.McpSdk;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

namespace TiaMcp.FoundationHost;

// Declarations, availability and the existing Foundation session lane are shared
// by every port. Only the typed service factory is specific to a family.
internal static class FamilyToolContract
{
    // LastFailure describes the final dispatch. Read-only follow-ups may still need an earlier domain refusal.
    internal sealed class WorkerDispatch(IFoundationWorker worker, CancellationToken token)
    {
        internal Exception? LastFailure { get; private set; }
        private Exception? lastCaughtFailure;
        internal JsonObject? LastReply { get; private set; }
        internal JsonObject? Diagnostics { get; private set; }
        internal bool Dispatched { get; private set; }
        internal bool MayHaveChanged { get; private set; }
        private bool failedWriteMayHaveChanged;

        private void RecordFailure(Exception error, bool mayWrite)
        {
            lastCaughtFailure = LastFailure = error;
            var workerError = error as WorkerOperationException;
            var retained = workerError?.EvidenceJson is string json ? JsonNode.Parse(json) : null;
            if (workerError?.Outcome == "rejected-before-operation" && retained is JsonObject deviceEvidence
                && deviceEvidence["status"]?.ToString() == "Ambiguous" && deviceEvidence["target"] != null)
                error.Data["nativeResultEvidence"] = deviceEvidence;
            if (workerError != null)
                Diagnostics = FoundationV4Result.NativeDiagnostics(new JsonObject { ["Failure"] = new JsonObject {
                    ["Message"] = workerError.Message, ["Evidence"] = retained } }, Diagnostics);
            MayHaveChanged |= TiaMcp.Shared.HostFailurePolicy.PriorMutation(error);
            bool unchanged = (workerError?.KnownNoMutation == true || error.Data["foundationRequestSent"] is false
                || TiaMcp.Shared.HostFailurePolicy.KnownNoMutation(error)) && !TiaMcp.Shared.HostFailurePolicy.WorkerOutcomeUnknown(error);
            error.Data["foundationStepKnownNoMutation"] = unchanged;
            error.Data["foundationKnownNoMutation"] = !MayHaveChanged && unchanged;
            failedWriteMayHaveChanged = mayWrite && !unchanged;
        }
        internal CallToolResult? CaughtRefusal(string release, string tool, string id, bool mutation, bool isError)
        {
            if (MayHaveChanged) return null;
            if (lastCaughtFailure is WorkerOperationException { KnownNoMutation: true, Parameter: "softwarePath" } selection
                && selection.Data["foundationRequestSent"] is false)
                return FoundationV4Result.Failure(release, tool, id, false, mutation, null, selection);
            if (tool == "ListPlcForceTables" && CanonicalBatchTools.CurrentExportRoot.Value != null
                && LastReply?["Failure"]?["Evidence"] is JsonObject inventory && (string?)inventory["parameter"] == "softwarePath"
                && HostBehavior.KnownRefusal(inventory, false, release, tool) is { } refusal)
                return FoundationV4Result.Reject(release, tool, id, refusal);
            if (tool == "ValidateAutomationContext"
                && lastCaughtFailure is WorkerOperationException { KnownNoMutation: true, Condition: "not-found" } missing)
                return FoundationV4Result.Reject(release, tool, id,
                    new Error(HostBehavior.SafeDiagnostic(missing.Message) ?? "Expected software was not found.",
                        new NotFoundDetails(missing.Parameter ?? "softwarePath")), false);
            if (isError && lastCaughtFailure is WorkerOperationException { CapabilityRefused: true } capability)
                return FoundationV4Result.Failure(release, tool, id, true, mutation, null, capability);
            return null;
        }

        internal JsonNode? Call(string operation, JsonObject input)
        {
            MayHaveChanged |= failedWriteMayHaveChanged;
            failedWriteMayHaveChanged = false;
            LastFailure = null;
            LastReply = null;
            bool mayWrite = !FoundationWorkerRequest.IsReadOnly(operation, input);
            if (mayWrite) lastCaughtFailure = null;
            try
            {
                Dispatched = true;
                if (mayWrite) InvocationJournal.NativeCallStarted();
                var reply = worker.Call(operation, input, token).GetAwaiter().GetResult();
                var objectReply = reply as JsonObject;
                LastReply = objectReply;
                Diagnostics = FoundationV4Result.NativeDiagnostics(reply, Diagnostics);
                MayHaveChanged |= mayWrite && (bool?)objectReply?[nameof(MayHaveChanged)] != false;
                return reply;
            }
            catch (WorkerOperationException error) when (FamilyToolContract.IsDeviceRefusal(operation, error))
            {
                RecordFailure(error, mayWrite);
                throw FamilyToolContract.DeviceRefusal(error);
            }
            catch (Exception error)
            {
                if (error is TiaMcp.WorkerChannel.ChannelFaultException && TiaMcp.PlcWorker.WorkerOperations.IsSimulatorRead(operation, input))
                {
                    // A lost transport can leave the read unanswered, but the simulator received no mutation.
                    var readFailure = new WorkerOperationException(error.Message, -32603, "read-failed");
                    if (error.Data["foundationRequestSent"] is bool sent) readFailure.Data["foundationRequestSent"] = sent;
                    RecordFailure(readFailure, false);
                    throw readFailure;
                }
                RecordFailure(error, mayWrite);
                throw;
            }
        }
    }

    // Device creation refuses before a native create, or after a TIA refusal verified by an unchanged device
    // inventory. The worker sends both as a typed precondition; keep it typed for the hardware contract, which reports the second,
    // marked phase=create and verifiedAbsent in its evidence, as a failed call (HostBehavior.CreationRefusal).
    private static readonly HashSet<string> DeviceCreationOperations = new(StringComparer.Ordinal) {
        "hardware-devices.HardwareCreateDevice", "hardware-devices.HardwareCreateDeviceFallback",
        "hardware-devices.HardwareCreateGsdDevice", "hardware-devices.HardwareCreateCatalogDevice" };
    internal static bool IsDeviceRefusal(string operation, WorkerOperationException error)
        => DeviceCreationOperations.Contains(operation) && error.KnownNoMutation && error.Outcome == "rejected-before-operation"
            && error.ExceptionType == nameof(TiaMcp.Adapters.Contracts.AdapterPreconditionException);
    internal static TiaMcp.Adapters.Contracts.AdapterPreconditionException DeviceRefusal(WorkerOperationException error)
    {
        string message = error.Message;
        string suffix = error.Parameter == null ? "" : " (Parameter '" + error.Parameter + "')";
        if (suffix.Length > 0 && message.EndsWith(suffix, StringComparison.Ordinal)) message = message[..^suffix.Length];
        return new TiaMcp.Adapters.Contracts.AdapterPreconditionException(message, error.Parameter, error.Code == -32602, error);
    }
    internal readonly record struct FamilyServices(Func<string, JsonObject, JsonNode?> Call, Func<bool> HasProject, Func<string> Identity);

    private static readonly IReadOnlyDictionary<string, Func<FamilyServices, object>> Targets =
        new Dictionary<string, Func<FamilyServices, object>>(StringComparer.Ordinal)
        {
            [nameof(SafetyValidationTools)] = s => new SafetyValidationTools(new SafetyValidationService(s.Call, s.Identity)),
            [nameof(SivarcTools)] = s => new SivarcTools(new SivarcService(s.Call, s.Identity)),
            [nameof(OptionalEngineeringTools)] = s => new OptionalEngineeringTools(new OptionalEngineeringService(s.Call, s.Identity)),
            [nameof(StartdriveTools)] = s => new StartdriveTools(new StartdriveService(s.Call, s.Identity)),
            [nameof(DccTools)] = s => new DccTools(new DccService(s.Call, s.Identity)),
            [nameof(SafetyManagementTools)] = s => new SafetyManagementTools(new SafetyManagementService(s.Call, s.Identity)),
            [nameof(AlarmsTools)] = s => new AlarmsTools(new AlarmsService(s.Call, s.Identity)),
            [nameof(OpcUaTools)] = s => new OpcUaTools(new OpcUaService(s.Call, s.Identity)),
            [nameof(EngineeringAuditTools)] = s => new EngineeringAuditTools(new EngineeringAuditService(s.Call, s.Identity)),
            [nameof(SoftwareUnitDeepTools)] = s => new SoftwareUnitDeepTools(new SoftwareUnitDeepService(s.Call, s.Identity)),
            [nameof(SpecializedExchangeTools)] = s => new SpecializedExchangeTools(new SpecializedExchangeService(s.Call, s.Identity)),
            [nameof(PlcProDiagTools)] = s => new PlcProDiagTools(new PlcB5PortService(s.Call, s.Identity)),
            [nameof(PlcTechnologyTools)] = s => new PlcTechnologyTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(PlcMotionTools)] = s => new PlcMotionTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(PlcWatchTools)] = s => new PlcWatchTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(PlcCausalTraceTools)] = s => new PlcCausalTraceTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(PlcIntegrityTools)] = s => new PlcIntegrityTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(LibraryTools)] = s => new LibraryTools(new LibraryPortService(s.Call, s.Identity)),
            [nameof(ProjectUserManagementTools)] = s =>
                new ProjectUserManagementTools(new ProjectUserManagementPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(CertificateManagementTools)] = s =>
                new CertificateManagementTools(new CertificateManagementPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(HardwareServicesTools)] = s => new HardwareServicesTools(new HardwareSecurityPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(HardwareSecurityTools)] = s => new HardwareSecurityTools(new DeviceUserPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(SecurityDeepTools)] = s => new SecurityDeepTools(new SecurityDeepPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(ProjectSecurityTools)] = s => new ProjectSecurityTools(new ProjectLifecyclePortService(s.Call, s.HasProject, s.Identity)),
            [nameof(ProjectLifecycleSessionTools)] = s =>
                new ProjectLifecycleSessionTools(new ProjectLifecyclePortService(s.Call, s.HasProject, s.Identity)),
            [nameof(ProjectLifecycleProjectTools)] = s =>
                new ProjectLifecycleProjectTools(new ProjectLifecyclePortService(s.Call, s.HasProject, s.Identity)),
            [nameof(ProjectLifecycleInspectionTools)] = s =>
                new ProjectLifecycleInspectionTools(new ProjectLifecyclePortService(s.Call, s.HasProject, s.Identity)),
            [nameof(ProjectLifecycleDeviceTools)] = s =>
                new ProjectLifecycleDeviceTools(new ProjectLifecyclePortService(s.Call, s.HasProject, s.Identity)),
            [nameof(ProjectLifecycleExchangeTools)] = s =>
                new ProjectLifecycleExchangeTools(new ProjectLifecyclePortService(s.Call, s.HasProject, s.Identity)),
            [nameof(ProjectProtectionTools)] = s => new ProjectProtectionTools(new ProjectProtectionPortService(s.Call, s.HasProject)),
            [nameof(PlcSimAdvancedTools)] = s => new PlcSimAdvancedTools(new PlcSimAdvancedPortService(s.Call)),
            [nameof(OnlineDownloadTools)] = s => new OnlineDownloadTools(new OnlineDownloadService(s.Call, s.Identity)),
            [nameof(NativeExchangeTools)] = s => new NativeExchangeTools(new OnlineDownloadService(s.Call, s.Identity)),
            [nameof(OnlineDataTools)] = s => new OnlineDataTools(new OnlineDownloadService(s.Call, s.Identity)),
            [nameof(VersionControlTools)] = s => new VersionControlTools(new VersionControlPortService(s.Call, s.Identity)),
            [nameof(TeamcenterTools)] = s => new TeamcenterTools(new TeamcenterPortService(s.Call, s.Identity)),
            [nameof(GitWorkflowTools)] = _ => new GitWorkflowTools(),
            [nameof(CfcTools)] = s => new CfcTools(new OptionalPorts.CfcPortService(s.Call, s.Identity)),
            [nameof(TestSuiteTools)] = s => new TestSuiteTools(new OptionalPorts.TestSuitePortService(s.Call, s.Identity)),
            [nameof(V20OptionsTools)] = s => new V20OptionsTools(new OptionalPorts.OptionalProductsPortService(s.Call, s.Identity)),
            [nameof(EngineeringServicesTools)] = s => new EngineeringServicesTools(new EngineeringServicesPortService(s.Call, s.Identity)),
            [nameof(HmiDescribeTools)] = s => new HmiDescribeTools(new HmiDescribeService(s.Call, s.Identity)),
            [nameof(UnifiedObjectServicesTools)] = s => new UnifiedObjectServicesTools(new UnifiedObjectServicesService(s.Call, s.Identity)),
            [nameof(UnifiedUiModelTools)] = s => new UnifiedUiModelTools(new UnifiedUiModelService(s.Call, s.Identity)),
            [nameof(UnifiedEngineeringTools)] = s => new UnifiedEngineeringTools(new UnifiedEngineeringService(s.Call, s.Identity)),
            [nameof(UnifiedEventsTools)] = s => new UnifiedEventsTools(new UnifiedEventsService(s.Call, s.Identity)),
            [nameof(UnifiedExchangeTools)] = s => new UnifiedExchangeTools(new UnifiedExchangeService(s.Call, s.Identity)),
            [nameof(GlobalScriptEditTools)] = s => new GlobalScriptEditTools(new GlobalScriptEditService(s.Call, s.Identity)),
            [nameof(GraphicSelectionTools)] = s => new GraphicSelectionTools(new GraphicSelectionService(s.Call, s.Identity)),
            [nameof(RuntimeSettingsTools)] = s => new RuntimeSettingsTools(new RuntimeSettingsService(s.Call, s.Identity)),
            [nameof(MigrationReadTools)] = s => new MigrationReadTools(new MigrationReadService(s.Call, s.Identity)),
            [nameof(HmiExchangeTools)] = s => new HmiExchangeTools(new HmiExchangeService(s.Call, s.Identity)),
            [nameof(HmiInspectionPortTools)] = s => new HmiInspectionPortTools(new HmiInspectionPortService(s.Call, s.Identity)),
            [nameof(UnifiedHmiTools)] = s => new UnifiedHmiTools(new UnifiedHmiService(s.Call, s.Identity)),
            [nameof(UnifiedHmiGroupsTools)] = s => new UnifiedHmiGroupsTools(new UnifiedHmiGroupsService(s.Call, s.Identity)),
            [nameof(UnifiedScreenItemsTools)] = s => new UnifiedScreenItemsTools(new UnifiedScreenItemsService(s.Call, s.Identity)),
            [nameof(HmiInspectionTools)] = s => new HmiInspectionTools(new HmiInspectionService(s.Call, s.Identity)),
            [nameof(HmiTagDeletionTools)] = s => new HmiTagDeletionTools(new HmiTagDeletionService(s.Call, s.Identity)),
            [nameof(ClassicHmiFoldersTools)] = s => new ClassicHmiFoldersTools(new ClassicHmiFoldersService(s.Call, s.Identity)),
            [nameof(MotionProDiagClassicHmiTools)] = s => new MotionProDiagClassicHmiTools(new MotionProDiagClassicHmiService(s.Call, s.Identity)),
            [nameof(ReflectionTools)] = s => new ReflectionTools(new ReflectionPortService(s.Call, s.Identity)),
            [nameof(PlcCompilePortTools)] = s => new PlcCompilePortTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(PlcBuildTools)] = s => new PlcBuildTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(PlcReadModifyTools)] = s => new PlcReadModifyTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(PlcOrganisationTools)] = s => new PlcOrganisationTools(new PlcOrganisationPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(HardwareDevicesTools)] = s => new HardwareDevicesTools(new HardwareDevicesService(s.Call, s.HasProject, s.Identity)),
            [nameof(ModulesTools)] = s => new ModulesTools(new HardwareModulesService(s.Call, s.HasProject, s.Identity)),
            [nameof(HardwareManagementTools)] = s => new HardwareManagementTools(new HardwareManagementService(s.Call, s.HasProject, s.Identity)),
            [nameof(HardwareNetworkTools)] = s => new HardwareNetworkTools(new HardwareNetworkPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(HardwareServicesPortTools)] = s => new HardwareServicesPortTools(new HardwareServicesPortService(s.Call, s.HasProject, s.Identity)),
            [nameof(HardwareAmlTools)] = s => new HardwareAmlTools(new HardwareAmlService(s.Call, s.HasProject, s.Identity)),
            [nameof(AddressesTools)] = s => new AddressesTools(new HardwareAddressingService(s.Call, s.HasProject, s.Identity)),
        };

    internal static object CreateTarget(Type declaringType, FamilyServices services) =>
        Targets.TryGetValue(declaringType.Name, out var factory) ? factory(services)
            : throw new InvalidOperationException("No ported target factory for " + declaringType.FullName + ".");

    private static readonly HashSet<string> HostedFamilies = new(StringComparer.Ordinal)
    {
        "F04", "F05", "F06", "F07", "F08", "F09", "F10", "F11",
        "F12", "F13", "F14", "F15", "F16", "F17", "F18", "F19",
        "F20", "F21", "F22", "F23", "F24", "F25", "F26", "F27",
        "F28", "F29", "F30", "F31", "F32", "F33", "F34", "F35",
    };

    // V20/V21 B1 declarations belong to the full ToolPipeline catalog. The
    // bounded plc-foundation profile includes F18/F19/F20/F21 hardware ports.
    internal static IEnumerable<ReleaseToolFamilies.Family> Families(string release) =>
        ReleaseToolFamilies.All
            .Where(family => HostedFamilies.Contains(family.Name) && family.Available(release))
            .Select(family => new ReleaseToolFamilies.Family(family.Name, family.OperationPrefix, family.Releases,
                TiaMcp.PlcWorker.WorkerOperations.FamilyTools(family), family.Actions));
    // The primary module operation comes first; previews and fallback reads are
    // also part of the wiring. Pure builders do not read session state.
    internal static string[] WiredOperations(string tool, string release = "21") => tool switch
    {
        "ListPlcSimAdvancedInstances" or "ManagePlcSimAdvancedInstance" or "GetPlcSimAdvancedTags" or "WritePlcSimAdvancedTags" or "RunPlcSimAdvancedTestScenario" =>
            new[] { "runtime-channels.ExecutePlcSimAdvanced" },
        "CheckDownloadReadiness" or "CompareSoftwareToOnline" or "ConnectOnlinePlc" or "DisconnectOnlinePlc" or "DisconnectOnlinePlcs" or "DownloadPlc" or "DownloadPlcToFolder" or "GeneratePlcLoadableFile" or "GetOnlineState" or "GetPlcBlockFingerprints" or "ListTransferRoutes" or "ManagePlcDataBlockSnapshot" or "ScanAccessibleDevices" or "UploadDeviceParameters" or "UploadStationFromPlc" =>
            new[] { "plc-online.ExecuteOnline", "ReadState" },
        "ListSafetyActivationTests" or "ManageSafetyActivationTest" or "ManageSafetyActivationTestGroup" or "ManageSafetyFunction" or "ManageSafetyFunctionCondition" =>
            new[] { "plc-safety.ExecuteSafetyValidation", "ReadState" },
        "ExportSafetyPrintout" or "GetSafetyBlockSignatures" or "ManagePlcSafety" or "ManageSafetyGlobalSettings" => new[] {
            "plc-safety.ExecuteSafety", "ReadState" },
        "GenerateSivarc" or "GetSivarcRuleTree" or "ListSivarcBlockDefinitions" or "ListSivarcRules" or "ManageSivarcBlockDefinition" or "ManageSivarcRule" or "ManageSivarcRuleContainer" or "ManageSivarcScreenLayout" or "ManageSivarcTableRule" or "ResolveSivarcExpression" or "UpgradeSivarcDefinitions" =>
            new[] { "sivarc.ExecuteSivarc", "ReadState" },
        "GetDccObject" or "ListDccCharts" or "ManageDcbLibraries" or "ManageDccBlock" or "ManageDccChart" or "ManageDccChartInterface" or "ManageDccChartPartition" or "ManageDccPin" =>
            new[] { "startdrive.ExecuteDcc", "ReadState" },
        "GetDriveParameters" or "GetOnlineDriveParameters" or "ListDriveObjects" or "ManageDriveFunctions" or "ManageDriveHardwareModule" or "ManageDriveSafetyAcceptanceTest" or "ManageDriveSecurity" or "ManageDriveTelegrams" or "ManageOnlineDriveFunctions" or "ManageStartdriveParameter" or "ManageTechnologyExtensions" =>
            new[] { "startdrive.ExecuteStartdrive", "ReadState" },
        "ArchiveSavedProject" => new[] { "project-lifecycle.ArchiveSavedProject", "ReadState" },
        "BuildProjectScaffold" => new[] { "project-lifecycle.ExecuteProjectScaffoldPrimitive", "ReadState" },
        "ConnectIsolatedPortal" => new[] { "project-lifecycle.ConnectIsolatedPortal", "ReadState" },
        "EnsureOpennessUserGroup" => new[] { "project-lifecycle.EnsureOpennessUserGroup", "ReadState" },
        "GetPortalInfo" => new[] { "project-lifecycle.ReadPortalInfo", "ReadState" },
        "ManageMultiuserSession" => new[] { "project-lifecycle.ExecuteMultiuserSession", "ReadState" },
        "RetrieveProjectArchive" => new[] { "project-lifecycle.RetrieveProjectArchive", "ReadState" },
        "ExchangeCfcCharts" or "ManageCfcChartProtection" => new[] { "cfc-charts.ExecuteOptionalProduct", "ReadState" },
        "ListTestSuiteCases" or "ManageTestSuiteCase" or "ExchangeTestSuiteCase" or "RunTestSuiteCase" or "ExportScadaData" or "ImportSinumerikAlarmTexts" or "ManageSinumerikArchive" or "ManageSinumerikSafetyMode" or "InitializeSimotionScripting" =>
            new[] { "optional-products.ExecuteOptionalProduct", "ReadState" },
        "SaveProjectCopy" => new[] { "project-lifecycle.ArchiveSaveProjectCopy", "ReadState" },
        "ValidateAutomationContext" => new[] { "project-lifecycle.ValidateAutomationContext", "ReadState" },
        "GetProjectUserManagement" or "ManageProjectUserManagement" => new[] { "project-security.ExecuteProjectUsers", "ReadState" },
        "ManagePlcProtection" or "GetPlcPutGetAccess" or "SetPlcPutGetAccess" or "ManageWatchForceTableWebAccess" => new[] {
            "project-security.ExecuteHardwareSecurity", "ReadState" },
                "ManageDeviceUsers" => new[] { "project-security.ExecuteDeviceUsers", "ReadState" },
                "ManagePlcCertificate" => new[] { "project-security.ExecuteCertificate", "ReadState" },
        "ManageSyslogServers" or "ManagePasswordPolicy" or "ManageUmcUsers" => new[] { "project-security.ExecuteSecurityDeep", "ReadState" },
        "GetProjectProtection" => new[] { "project-security.ReadProjectProtection", "ReadState" },
        "ManagePlcGitRepository" => Array.Empty<string>(),
        "ManageTeamcenterConnection" or "ManageTeamcenterDataset" or "ManageTeamcenterWorkflow" => new[] { "version-control.ExecuteTeamcenter", "ReadState" },
        "ConnectProjectToWorkspace" or "CreateVersionControlWorkspace" or "GetVersionControlStatus" or "ListVersionControlWorkspaces" or "SynchronizeVersionControlWorkspace" =>
            new[] { "version-control.ExecuteVersionControl", "ReadState" },
        "ExportPlcBlockDocuments" or "ExportPlcBlocksDocuments" or "GetPlcBlockScopes" or "ImportPlcBlockDocuments" or "ImportPlcBlocksDocuments" or "ManagePlcBlockDocuments" or "ManagePlcDocuments" =>
            new[] { "plc-documents.ExecutePlcB5", "ReadState" },
        "ExchangePlcAlarmTextLists" or "ExchangePlcSupervisions" or "ExportAlarmClasses" or "ExportAlarmInstanceTexts" or "ExportAlarmTextLists" or "ExportPlcProDiagInfo" or "ImportAlarmClasses" or "ImportAlarmTextLists" or "ImportPlcAlarmInstanceTexts" or "ManagePlcAlarmTextList" or "ManagePlcSupervision" =>
            new[] { "plc-alarms.ExecutePlcB5", "ReadState" },
        "ExportOpcUaInterface" or "GenerateOpcUaModelledInterface" or "GetOpcUaAccessControl" or "GetPlcOpcUaConfiguration" or "ImportOpcUaInterface" or "ManageOpcUaAccessControl" or "ManageOpcUaInterface" or "SetOpcUaInterfaceEnabled" =>
            new[] { "plc-opcua.ExecutePlcB5", "ReadState" },
        "ConfigureMotionHardwareConnection" or "ExchangeMotionCamData" or "ExportTechnologyObjectsToDirectory" or "GetMotionAxisConfiguration" or "GetTechnologyObjectTree" or "ImportTechnologyObject" or "ImportTechnologyObjectsFromDirectory" or "ManageMotionAxis" or "ManageTechnologyObject" =>
            new[] { "plc-technology.ExecutePlcOrganisation", "ReadState" },
        "ExportPlcWatchTablesToDirectory" or "GetPlcWatchTableCurrentValuesReadOnly" or "ImportPlcWatchTableOffline" or "ListPlcForceTables"
            or "ManagePlcTableEntries" or "MonitorPlcWatchTableS7" or "ProbePlcMonitorOnlineCapabilities" or "SetPlcWatchTableModifyValue" or "TraceTagCause" =>
            new[] { "plc-watch.ExecutePlcOrganisation", "ReadState" },
        "TraceTagCauseLive" => new[] { "plc-watch.ExecutePlcOrganisation", "runtime-channels.ExecutePlcSimAdvanced", "ReadState" },
        "PlanOnlineReadOnlyMonitoring" or "PlanOnlineReadOnlyDataProvider" => Array.Empty<string>(),
        "GetDeviceAddressing" => new[] { "hardware-addressing.ReadHardwareAddressing", "ReadState" },
        "GetDeviceIpAddress" => new[] { "hardware-addressing.ReadHardwareIpAddress", "ReadState" },
        "GetDeviceItemIoAddresses" => new[] { "hardware-addressing.ReadHardwareIoAddresses", "hardware-addressing.DescribeHardwareIoChildren", "ReadState" },
        "SetDeviceAddress" => new[] { "hardware-addressing.UpdateHardwareAddress", "ReadState" },
        "SetDeviceItemIoAddress" => new[] { "hardware-addressing.SetHardwareIoAddress", "hardware-addressing.ReadHardwareIoAddresses", "ReadState" },
        "ExportDeviceAml" => new[] { "hardware-aml.ExportHardwareAml", "ReadState" },
        "ImportDeviceAml" => new[] { "hardware-aml.ImportHardwareAml", "ReadState" },
        "BuildDeviceAmlDocument" => Array.Empty<string>(),
        "CreateDevice" => release is "14sp1" or "15.1" or "16" or "17"
            ? new[] { "hardware-devices.HardwareCreateDevice", "ReadState" }
            : new[] { "AddDeviceWithFallback", "hardware-devices.HardwareCreateDevice", "ReadState" },
        "CreateGsdDevice" => new[] { "hardware-devices.HardwareCreateGsdDevice", "ReadState" },
        "CreateHardwareCatalogDevice" => new[] { "AddDeviceWithFallback", "ReadState" },
        "ListDevices" => new[] { "hardware-devices.HardwareDescribeDevices", "hardware-devices.HardwareReadPlcNames", "ReadState" },
        "GetDeviceInfo" => new[] { "hardware-devices.HardwareDescribeDeviceAt", "ReadState" },
        "GetDeviceItemInfo" => new[] { "hardware-devices.HardwareDescribeItemAt", "ReadState" },

        "GetDeviceItemTree" => new[] { "hardware-devices.HardwareReadItemTree", "ReadState" },
        "SearchInstalledGsdDevices" => new[] { "hardware-devices.HardwareLegacySearchInstalledGsdDevices", "ReadState" },
        "GetDeviceAttributes" => new[] { "hardware-devices.HardwareLegacyDumpDeviceAttributes", "ReadState" },
        "SetDeviceItemAttribute" => new[] { "hardware-devices.HardwareLegacySetDeviceItemAttribute", "hardware-devices.HardwareDescribeItemAt", "ReadState" },
        "SetPlcCpuSettings" => new[] { "hardware-devices.HardwareLegacySetCpuCommonSettings", "ReadState" },
        "GetDevicePlugLocations" => new[] { "hardware-devices.HardwareReadPlugLocations", "ReadState" },
        "PlugDeviceItem" => new[] { "hardware-devices.HardwarePlugModule", "ReadState" },
        "ManageHardwareObject" => new[] { "hardware-devices.HardwareManageHardwareObject", "ReadState" },
        "ManageDeviceUserGroup" => new[] { "hardware-devices.HardwareManageDeviceUserGroup", "ReadState" },
        "GetHardwareFeatures" => new[] { "hardware-devices.HardwareReadHardwareFeatures", "ReadState" },
        "ManageDeviceServiceObjects" => new[] { "hardware-devices.HardwareManageDeviceServiceObjects", "ReadState" },
        "ManageHardwareUtilities" => new[] { "hardware-devices.HardwareManageHardwareUtilities", "ReadState" },
        "ExchangeSystemDiagnosticsSettings" => new[] { "hardware-devices.HardwareExchangeSystemDiagnosticsSettings", "ReadState" },
        "ListIoSystems" => new[] { "hardware-network.HardwareReadIoSystems", "ReadState" },
        "ManageIoSystem" => new[] { "hardware-network.HardwareManageIoSystem", "ReadState" },
        "ListNetworkDomains" => new[] { "hardware-network.HardwareReadNetworkDomains", "ReadState" },
        "ManageNetworkDomain" => new[] { "hardware-network.HardwareManageNetworkDomain", "ReadState" },
        "ListTransferAreas" => new[] { "hardware-network.HardwareReadTransferAreas", "ReadState" },
        "ManageTransferArea" => new[] { "hardware-network.HardwareManageTransferArea", "ReadState" },
        "ListDeviceItemChannels" => new[] { "hardware-network.HardwareReadDeviceItemChannels", "ReadState" },
        "SetDeviceItemChannel" => new[] { "hardware-network.HardwareUpdateDeviceItemChannel", "ReadState" },
        "ManagePortInterconnection" => new[] { "hardware-network.HardwareManagePortInterconnection", "ReadState" },
        "GetDeviceItemNetworkInfo" => new[] { "hardware-network.HardwareGetDeviceItemNetworkInfo", "ReadState" },
        "ConnectDeviceNodesToProfinetSubnet" => new[] { "hardware-network.HardwareProbeConnectDeviceNodesToSubnet", "ReadState" },
        "PlanHardwareNetworkConfiguration" => Array.Empty<string>(),
        "EnsureSubnet" => new[] { "hardware-network.HardwareEnsureSubnet", "ReadState" },
        "AttachDeviceNodeToSubnet" => new[] { "hardware-network.HardwareAttachDeviceNodeToSubnet", "ReadState" },
        "ProbeHardwareHmiConnectionOwnerCandidates" => new[] { "hardware-network.ReadHardwareOwnerCandidates", "ReadState" },
        "ProbeHardwareHmiConnectionWhitelistedServices" => new[] { "hardware-network.ReadHardwareWhitelistedServices", "ReadState" },
        "GetProjectTopology" => new[] { "hardware-network.HardwareGetProjectTopology", "ReadState" },
        "ListCommunicationConnections" => new[] { "hardware-network.HardwareReadCommunicationConnections", "ReadState" },
        "ManageCommunicationConnection" => new[] { "hardware-network.HardwareManageCommunicationConnection", "ReadState" },
        "GetLibraryOverview" or "GetLibraryType" or "ManageLibraryType" or "CheckLibraryUpdates" or "SynchronizeLibrary" or "CompareLibraryObjects" or "ManageLibraryTypeVersion" or "CreateLibraryMasterCopy" or "ManageLibraryMasterCopy" or "ImportLibraryTypeDocuments" or "ManageGlobalLibrary" or "ManageLibraryFolder" or "ProbeGlobalLibrary" or "ImportMasterCopyFromGlobalLibrary" =>
            new[] { "libraries.ExecuteLibrary", "ReadState" },
        "RunToolTransaction" => new[] {
            "engineering-services.BeginEngineeringTransaction", "engineering-services.ReadEngineeringTransaction",
                "engineering-services.CommitEngineeringTransaction", "engineering-services.DisposeEngineeringTransaction", "ReadState"
        },
        "ManageProjectLanguage" or "ExportProjectTexts" or "ImportProjectTexts" or "CompareLibraries" or "CompareProjects" or "GetProjectSettings" or "GetObjectIdentifier" or "ShowObjectInEditor" or "ManageProjectCompilationSettings" =>
            new[] { "engineering-services.ExecuteEngineeringServices", "ReadState" },
        "GetHmiProgramInfo" or "DescribeHmiSoftware" or "DescribeHmiScreen" or "DescribeHmiTagTable" or "DescribeHmiTag" or "DescribeHmiScreenItem" or "ListHmiScreens" or "ListHmiTagTables" or "ListHmiTags" or "ListHmiConnections" or "ExportHmiScreen" or "ExportHmiTagTable" or "ExportHmiConnection" or "ExportHmiProgram" or "ImportHmiScreen" or "ImportHmiTagTable" or "ImportHmiConnection" or "ImportHmiScreensFromDirectory" or "ImportHmiTagTablesFromDirectory" or "GetHmiScreenSnapshot" or "ListHmiScreenPaths" or "DeleteHmiTag" =>
            new[] { "hmi-generic.ExecuteHmi", "ReadState" },
        "ApplyUnifiedHmiLayout" or "ApplyUnifiedHmiScreenDesign" or "ApplyUnifiedHmiTheme" or "BindUnifiedHmiButtonPressedTag" or "BindUnifiedHmiTagDynamization" or "DeleteEmptyUnifiedHmiScreenGroup" or "DeleteUnifiedHmiButtonEvent" or "DeleteUnifiedHmiDynamization" or "DescribeUnifiedHmiButtonEventScript" or "EnsureUnifiedHmiButtonAction" or "EnsureUnifiedHmiButtonEventHandler" or "EnsureUnifiedHmiConnection" or "EnsureUnifiedHmiDynamization" or "EnsureUnifiedHmiScreen" or "EnsureUnifiedHmiScreenItem" or "EnsureUnifiedHmiTag" or "EnsureUnifiedHmiTagTable" or "GetUnifiedHmiButtonEvent" or "GetUnifiedHmiDynamization" or "GetUnifiedHmiTexts" or "ManageUnifiedHmiGroup" or "ManageUnifiedScreenItem" or "SetUnifiedHmiButtonEventScriptCode" or "SetUnifiedHmiRuntimeState" =>
            new[] { "hmi-unified.ExecuteUnifiedHmi", "ReadState" },
        "ListUnifiedHmiApiTypes" or "DescribeUnifiedScreenItemType" => new[] { "hmi-unified.ExecuteUnifiedHmiMetadata" },
        "GetUnifiedObjectProperties" or "SetUnifiedObjectProperties" or "SetUnifiedMultilingualProperty" or "ValidateUnifiedObject" or "GetUnifiedCrossReferences" or "ExportUnifiedEngineeringList" or "ManageUnifiedLoggingTag" or "SetUnifiedLogDuration" or "ManageUnifiedOpcUaAlarmType" or "GetUnifiedPlantObject" or "ManageUnifiedPlantNode" or "SetUnifiedPlantObject" or "GetUnifiedObjectEvents" or "ManageUnifiedObjectParts" or "ManageUnifiedDynamization" or "ManageUnifiedScreenLayout" or "ManageUnifiedListEntries" or "GetUnifiedAlarmCommon" or "GetUnifiedAuditSettings" or "ImportUnifiedEngineeringList" or "ListUnifiedEngineeringObjects" or "ManageUnifiedEngineeringObject" or "ManageUnifiedEvent" =>
            new[] { "hmi-unified-model.ExecuteUnified", "ReadState" },
        "ExchangeUnifiedTags" or "ExchangeUnifiedScriptModules" or "ImportUnifiedOpcUaAlarms" or "SetUnifiedGlobalScript" or "GetUnifiedGraphicSelection" or "GetUnifiedRuntimeSettings" or "SetUnifiedRuntimeSettings" or "ListUnifiedGlobalScripts" or "GetUnifiedGlobalScript" or "ListUnifiedTagDefinitions" or "GetUnifiedScreenBranch" or "GetUnifiedLibraryType" or "ListUnifiedLibraryFolderEntries" or "GetUnifiedFaceplateInstance" =>
            new[] { "hmi-unified-exchange.ExecuteUnified", "ReadState" },
        "CompareUnifiedGraphicSelections" => Array.Empty<string>(),
        "ReleaseUnifiedReadCursor" => new[] { "hmi-unified-exchange.ReleaseUnifiedReadCursor" },
        "GetClassicHmiScreenTree" or "ManageClassicHmiScreenObject" or "ManageClassicHmiFolder" or "ManageClassicHmiGraphic" or "ListClassicHmiScripts" or "ManageClassicHmiScript" or "ManageClassicHmiCycle" or "ManageClassicHmiTextGraphicList" or "GetClassicHmiGlobalization" or "ListClassicHmiFaceplates" =>
            new[] { "hmi-classic.ExecuteHmi", "ReadState" },
        "DescribeObject" or "DescribeObjectProperty" or "DescribeService" or "GetObjectProperty" or "ListObjectChildren" or "InvokeObject" or "InvokeService" =>
            new[] { "openness-reflection.ExecuteOpennessReflection", "ReadState" },
        "CreatePlcBlockGroup" or "CreatePlcTypeGroup" or "DeleteEmptyPlcBlockGroup" or "DeletePlcBlock" or "DeletePlcTagTable" or "DeletePlcType" or "ManagePlcBlockProtection" or "ManagePlcUserGroup" or "MovePlcBlockToGroup" or "ListPlcSystemGroups" =>
            new[] { "plc-organisation.ExecutePlcOrganisation", "ReadState" },
        "ManagePlcTagDefinition" => new[] { "CreateTag", "CreateUserConstant", "plc-software.ExecutePlcOrganisation", "ReadState" },
        "CreatePlcInstanceDb" or "SetPlcProgram" or "GetPlcTagTableConstants" or "ImportPlcBlockVerified" or "BuildAndImportPlcArtifact"
            or "DescribePlcBlockLogic"
            or "RepairAndReimportPlcBlock" or "ImportPlcTagTablesFromDirectory" =>
            new[] { "plc-software.ExecutePlcOrganisation", "ReadState" },
        "SeedProjectFromReference" => new[] { "plc-software.ExecutePlcOrganisation", "plc-software.SeedReferenceHmi", "ReadState" },
        "ListPlcSoftwareUnits" or "ManagePlcSoftwareUnit" or "SetPlcUnitObjectAccess" or "GetPlcChecksums" or "GetPlcObjectFingerprints" or "ManagePlcBlockWriteProtection" =>
            new[] { "plc-integrity.ExecutePlcOrganisation", "ReadState" },
        "CompileDevice" or "CompileHmiDiagnostics" => new[] { "plc-compile.ExecutePlcOrganisation", "ReadState" },
        "GetPlcBlockEditCapabilities" => new[] { "plc-analysis.ExportBlockDocument", "ReadState" },
        "ManagePlcExternalSources" => new[] {
            "ImportPlcExternalSource", "DeletePlcExternalSource", "GenerateBlocksFromExternalSource", "plc-organisation.ExecutePlcOrganisation",
                "plc-sources.ExecutePlcOrganisation", "ReadState"
        },
        "GeneratePlcSourceFromBlocks" or "GetPlcCrossReferences" => new[] { "plc-sources.ExecutePlcOrganisation", "ReadState" },
        _ when ReleaseToolFamilies.Contains(tool) && ReleaseToolFamilies.ForTool(tool).Name is "F01" or "F02" or "F03" or "F04" => Array.Empty<string>(),
        _ => throw new NotSupportedException("Unregistered ported tool: " + tool)
    };


    internal static IEnumerable<McpServerTool> Create(IFoundationWorker worker, string release)
    {
        var admittedTools = new HashSet<string>(Families(release).SelectMany(family => family.Tools), StringComparer.Ordinal);
        foreach (var method in FamilyToolDeclarations.Methods(release))
        {
            string name = method.GetCustomAttribute<McpServerToolAttribute>()!.Name!;
            // The four SIMATIC SD candidate entries already belong to Foundation.
            // Retain their admitted schemas and policies while the raw engine
            // callbacks use the new document port.
            if (ReleaseToolFamilies.ForTool(name).Name == "F10" && FoundationTools.Definitions.Any(d =>
                FoundationTools.Available(d, release) && d.Name == name)) continue;
            if (ReleaseToolFamilies.ForTool(name).Name == "F04" && method.DeclaringType!.Name != "PlcSimAdvancedTools") continue;
            if (admittedTools.Contains(name))
                yield return new FoundationTool(worker, release, method, name);
        }
    }
}

internal sealed partial class FoundationTool
{
    private readonly MethodInfo? familyMethod;
    private readonly string? familyRelease;
    private readonly ToolDescriptor? familyDescriptor;
    internal bool IsFamilyTool => familyMethod != null;
    internal MethodInfo? FamilyMethod => familyMethod;

    internal FoundationTool(IFoundationWorker worker, string release, MethodInfo method, string name)
    {
        this.worker = worker; familyMethod = method; familyRelease = release;
        // A private copy of the process-level declaration; its tool is this instance's own declaration to finish below.
        var descriptor = DeclaredToolCache.Describe(name, method, release);
        var declaration = descriptor.Tool;
        DeclaredToolMetadata.V4(declaration, foundation: true);
        var schema = JsonNode.Parse(declaration.InputSchema.GetRawText())!.AsObject();
        TiaMcp.Logic.ModelContextProtocol.SchemaHintsLogic.DeclareArgumentEnums(name, schema);
        declaration.InputSchema = JsonSerializer.SerializeToElement(schema);
        familyDescriptor = descriptor; tool = declaration;
        definition = new Definition(name, ReleaseToolFamilies.ForTool(name).OperationPrefix, descriptor.RawDescription,
            descriptor.Parameters.Select(p => new Argument(p.Name, p.FriendlyType, p.Required)).ToArray(), ReleaseToolFamilies.ForTool(name).Name);
    }

    internal JsonElement CapabilityInput(JsonElement arguments)
    {
        // A missing online address is refused by the target policy after capability admission. Validate every other field first.
        if (arguments.ValueKind == JsonValueKind.Object && OnlineTargetPolicy.AddressParameter(tool.Name) is { } parameter
            && parameter is "ipAddress" or "targetIpAddress"
            && !arguments.TryGetProperty(parameter, out _))
        {
            var input = JsonNode.Parse(arguments.GetRawText())!.AsObject();
            input[parameter] = "";
            return JsonSerializer.SerializeToElement(input);
        }
        return arguments;
    }
    internal bool HasDuplicateUnifiedInput(JsonElement arguments)
        => ReleaseToolFamilies.ForTool(tool.Name).Name is "F27" or "F28" && UnifiedInputCodec.HasDuplicateKeys(arguments);

    internal Error? ValidateFamilyInput(JsonElement arguments)
        => WorkerToolInvoker.ValidateToolArguments(familyDescriptor!, arguments, tool.InputSchema);

    private static readonly IReadOnlyDictionary<string, string> UnifiedParameters = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["softwarePath"] = nameof(UnifiedRequest.SoftwarePath),
        ["objectPath"] = nameof(UnifiedRequest.ObjectPathJson),
        ["offset"] = nameof(UnifiedRequest.Offset),
        ["limit"] = nameof(UnifiedRequest.Limit),
        ["properties"] = nameof(UnifiedRequest.PropertiesJson),
        ["texts"] = nameof(UnifiedRequest.TextsJson),
        ["expectedPlanHash"] = nameof(UnifiedRequest.ExpectedPlanHash),
        ["expectedProjectFile"] = nameof(UnifiedRequest.ExpectedProjectFile),
        ["overwrite"] = nameof(UnifiedRequest.Overwrite),
        ["dryRun"] = nameof(UnifiedRequest.DryRun),
        ["property"] = nameof(UnifiedRequest.Property),
        ["culture"] = nameof(UnifiedRequest.Culture),
        ["rawText"] = nameof(UnifiedRequest.RawText),
        ["filter"] = nameof(UnifiedRequest.Filter),
        ["category"] = nameof(UnifiedRequest.Category),
        ["name"] = nameof(UnifiedRequest.Name),
        ["destinationDirectory"] = nameof(UnifiedRequest.DestinationDirectory),
        ["tagPath"] = nameof(UnifiedRequest.TagPathJson),
        ["action"] = nameof(UnifiedRequest.Action),
        ["durationPath"] = nameof(UnifiedRequest.DurationPathJson),
        ["kind"] = nameof(UnifiedRequest.Kind),
        ["days"] = nameof(UnifiedRequest.Days),
        ["hours"] = nameof(UnifiedRequest.Hours),
        ["minutes"] = nameof(UnifiedRequest.Minutes),
        ["seconds"] = nameof(UnifiedRequest.Seconds),
        ["hundredNanoseconds"] = nameof(UnifiedRequest.HundredNanoseconds),
        ["nodeId"] = nameof(UnifiedRequest.NodeId),
        ["connection"] = nameof(UnifiedRequest.Connection),
        ["plantPath"] = nameof(UnifiedRequest.PlantPath),
        ["plantObjectType"] = nameof(UnifiedRequest.PlantObjectType),
        ["collectionProperty"] = nameof(UnifiedRequest.CollectionProperty),
        ["partName"] = nameof(UnifiedRequest.PartName),
        ["partIndex"] = nameof(UnifiedRequest.PartIndex),
        ["partKind"] = nameof(UnifiedRequest.PartKind),
        ["confirmDelete"] = nameof(UnifiedRequest.ConfirmDelete),
        ["propertyName"] = nameof(UnifiedRequest.PropertyName),
        ["dynamizationKind"] = nameof(UnifiedRequest.DynamizationKind),
        ["mappingEntries"] = nameof(UnifiedRequest.MappingEntriesJson),
        ["listName"] = nameof(UnifiedRequest.ListName),
        ["entryKey"] = nameof(UnifiedRequest.EntryKey),
        ["entry"] = nameof(UnifiedRequest.EntryJson),
        ["filePath"] = nameof(UnifiedRequest.FilePath),
        ["expectedNames"] = nameof(UnifiedRequest.ExpectedNamesJson),
        ["eventType"] = nameof(UnifiedRequest.EventType),
        ["scriptProperties"] = nameof(UnifiedRequest.ScriptPropertiesJson),
        ["directory"] = nameof(UnifiedRequest.Directory),
        ["tagTable"] = nameof(UnifiedRequest.TagTable),
        ["fileName"] = nameof(UnifiedRequest.FileName),
        ["expectedTagNames"] = nameof(UnifiedRequest.ExpectedTagNamesJson),
        ["moduleName"] = nameof(UnifiedRequest.ModuleName),
        ["connectionName"] = nameof(UnifiedRequest.ConnectionName),
        ["xmlPath"] = nameof(UnifiedRequest.XmlPath),
        ["displayName"] = nameof(UnifiedRequest.DisplayName),
        ["expectedProject"] = nameof(UnifiedRequest.ExpectedProject),
        ["scriptCode"] = nameof(UnifiedRequest.ScriptCode),
        ["screenPath"] = nameof(UnifiedRequest.ScreenPath),
        ["itemNames"] = nameof(UnifiedRequest.ItemNamesJson),
        ["cursor"] = nameof(UnifiedRequest.Cursor),
        ["budgetMs"] = nameof(UnifiedRequest.BudgetMs),
        ["beforePages"] = nameof(UnifiedRequest.BeforePagesJson),
        ["afterPages"] = nameof(UnifiedRequest.AfterPagesJson),
        ["fields"] = nameof(UnifiedRequest.FieldsJson),
        ["changes"] = nameof(UnifiedRequest.ChangesJson),
        ["itemName"] = nameof(UnifiedRequest.ItemName),
        ["branch"] = nameof(UnifiedRequest.BranchJson),
        ["typePath"] = nameof(UnifiedRequest.TypePath),
        ["version"] = nameof(UnifiedRequest.Version),
        ["folderPath"] = nameof(UnifiedRequest.FolderPath),
        ["previewToken"] = nameof(UnifiedRequest.ExpectedToken)
    };

    internal static UnifiedRequest BindUnifiedRequest(string operation, System.Reflection.MethodInfo method,
        IReadOnlyDictionary<string, JsonElement> arguments)
    {
        var request = new UnifiedRequest { Operation = operation };
        bool paged = operation is "GetUnifiedGraphicSelection" or "ListUnifiedGlobalScripts" or "GetUnifiedGlobalScript"
            or "ListUnifiedTagDefinitions" or "GetUnifiedScreenBranch" or "GetUnifiedLibraryType"
            or "ListUnifiedLibraryFolderEntries" or "GetUnifiedFaceplateInstance";
        foreach (var parameter in method.GetParameters())
        {
            var name = parameter.Name!;
            var propertyName = name == "limit" && paged ? nameof(UnifiedRequest.PageSize)
                : UnifiedParameters.TryGetValue(name, out var mapped) ? mapped
                : throw new InvalidOperationException("Unified parameter has no request mapping: " + operation + "." + name);
            var property = typeof(UnifiedRequest).GetProperty(propertyName)!;
            if (arguments.TryGetValue(name, out var value))
                property.SetValue(request, property.PropertyType == typeof(string) && value.ValueKind != JsonValueKind.String
                    ? value.GetRawText() : JsonSerializer.Deserialize(value.GetRawText(), property.PropertyType));
            else if (parameter.DefaultValue != null && property.PropertyType.IsInstanceOfType(parameter.DefaultValue))
                property.SetValue(request, parameter.DefaultValue);
        }
        if (operation == "GetUnifiedRuntimeSettings" && request.FieldsJson.Length == 0)
            request.FieldsJson = UnifiedRuntimeSettingsFields.DefaultFieldsJson;
        return request;
    }

    internal CallToolResult? RefuseFamilyCapability(IReadOnlyDictionary<string, JsonElement> arguments)
    {
        using var release = HardwareContract.UseRelease(familyRelease!);
        var family = ReleaseToolFamilies.ForTool(tool.Name);
        string actionName = arguments.TryGetValue("action", out var action) ? action.GetString() ?? "" : "";
        Error UnsupportedError(string reason)
        {
            var input = JsonSerializer.SerializeToNode(arguments)!.AsObject();
            var schemaProperties = JsonSerializer.SerializeToNode(tool.InputSchema.GetProperty("properties"))!.AsObject();
            return TiaMcp.Logic.ReleaseCapabilityQuery.Error(tool.Name, familyRelease!,
                TiaMcp.Logic.ReleaseCapabilityQuery.WithSelectorDefaults(input, schemaProperties), reason);
        }
        CallToolResult Unsupported(string reason) => HardwareToolContract.Unsupported(tool.Name, UnsupportedError(reason));
        if (!ReleaseToolFamilies.Available(familyRelease!, tool.Name) || arguments.ContainsKey("action") && !family.SupportsAction(familyRelease!, actionName))
            return HardwareContract.Unsupported(tool.Name, UnsupportedError("The release capability table excludes this operation."));
        string scope = arguments.TryGetValue("family", out var requestedFamily) ? requestedFamily.GetString() ?? "" : arguments
            .TryGetValue("kind", out var requestedKind) ? requestedKind.GetString() ?? "" : tool.Name == "ShowObjectInEditor" ? "device" : "";
        if (HardwareCapabilities.Unsupported(familyRelease!, tool.Name, actionName, scope,
            arguments.TryGetValue("positionNumber", out var position) ? position.GetInt32() : -1,
            arguments.TryGetValue("extendedPositionNumber", out var extendedPosition) ? extendedPosition.GetInt32() : -1,
            arguments.TryGetValue("password", out var password) && !string.IsNullOrEmpty(password.GetString()),
            arguments.TryGetValue("type", out var transferType) && transferType.ValueKind == JsonValueKind.String ? transferType.GetString()! : "")
            is string hardwareReason)
            return tool.Name == "ManageDeviceServiceObjects" ? CapabilityRefusal(hardwareReason)
                : Unsupported(hardwareReason);
        if (PlcSoftwareCapabilities.Unsupported(familyRelease!, tool.Name, actionName, scope,
            arguments.TryGetValue("unitName", out var unit) ? unit.GetString() ?? "" : "",
            arguments.TryGetValue("unitKind", out var unitKind) ? unitKind.GetString() ?? "unit" : "unit",
            arguments.TryGetValue("targetKind", out var targetKind) ? targetKind.GetString() ?? "" : "",
            arguments.TryGetValue("copyMode", out var copyMode) ? copyMode.GetString() ?? "" : "",
            arguments.TryGetValue("generateOption", out var generateOption) ? generateOption.GetString() ?? "None" : "None") is string softwareReason)
            return tool.Name == "ManagePlcUserGroup" ? CapabilityRefusal(softwareReason)
                : Unsupported(softwareReason);
        CallToolResult CapabilityRefusal(string reason) => McpServer.V4TargetReject(tool.Name,
            UnsupportedError(reason), current: true);
        string Text(string name) => arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        string TextPath(string name) => arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? string.Join("/", value.EnumerateArray().Select(segment => segment.GetString())) : Text(name);
        string? channel = arguments.ContainsKey("channel") ? Text("channel") : null;
        if (McpServer.TraceChannelInputError(tool.Name, channel, Text) is { } channelError)
            return McpServer.V4TargetReject(tool.Name, channelError, current: true);
        string? addressParameter = OnlineTargetPolicy.AddressParameter(tool.Name, channel);
        if (addressParameter is "ip" or "host" or "endpointUrl"
            && TiaMcp.Core.Protocol.Settings.OnlineTargetSettings.RuntimeRefusal(tool.Name, Text(addressParameter)) is { } runtimeTarget)
            return McpServer.V4TargetReject(tool.Name,
                new Error(runtimeTarget.Message, new PreconditionFailedDetails(runtimeTarget.Condition!, null)), current: true);
        var b4 = new PlcSoftwareRequest { Operation = tool.Name, Action = actionName,
            TypeIdentifier = Text("typeIdentifier"), Version = Text("version") };
        if (family.Name == "F26")
        {
            if (UnifiedHmiCapabilities.Unsupported(familyRelease!, tool.Name, actionName, Text("itemType"), Text("dynamizationType")) is string hmiReason)
                return Unsupported(hmiReason);
            foreach (var name in new[] { "design", "layout" })
                if (arguments.TryGetValue(name, out var design) && design.ValueKind == JsonValueKind.Object
                    && design.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    foreach (var item in items.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("type", out var type)
                            && type.ValueKind == JsonValueKind.String
                            && UnifiedHmiCapabilities.Unsupported(familyRelease!, tool.Name, actionName, type.GetString()!) is string itemReason)
                            return Unsupported(itemReason);
        }
        if (family.Name == "F22")
        {
            var online = new OnlineRequest {
                Operation = tool.Name, Action = actionName, RhTarget = Text("rhTarget"), Password = Text("password"),
                UserName = Text("userName"), UserType = Text("userType"), IpAddress = Text("ipAddress"),
                TargetIpAddress = Text("targetIpAddress"), ObjectKind = Text("objectKind") };
            if (OnlineCapabilities.Unsupported(familyRelease!, online) is string onlineReason)
                return Unsupported(onlineReason);
            if (OnlineTargetPolicy.AddressParameter(tool.Name) != null)
            {
                OnlineTargetList? targets;
                try { targets = TiaMcp.Core.Protocol.Settings.OnlineTargetSettings.Load(TiaMcp.Core.Protocol.Settings.OnlineTargetSettings.SettingsPath); }
                catch (Exception) /* swallow(env-probe): unexpected settings/path failures become a typed invalid-list refusal for address tools. */
                {
                    targets = OnlineTargetList.Invalid;
                }
                if (OnlineTargetPolicy.Refusal(online, targets) is { } targetRefusal)
                    return McpServer.V4TargetReject(tool.Name, new Error(targetRefusal.Message,
                        targetRefusal.Condition == null ? McpServer.ArgumentDetails(tool.Name, targetRefusal.Parameter)
                            : new PreconditionFailedDetails(targetRefusal.Condition, null)), current: true);
            }
            if (tool.Name == "DownloadPlc" && arguments.TryGetValue("dryRun", out var downloadPreview)
                && downloadPreview.ValueKind == JsonValueKind.False
                && HostBehavior.DownloadTargetKind(Text("targetIpAddress"), Text("pgPcInterface")) == "physical"
                && (!arguments.TryGetValue("confirmPhysicalTarget", out var physicalConfirmation)
                    || physicalConfirmation.ValueKind != JsonValueKind.True))
                return McpServer.TargetFailure(tool.Name, new AdapterPreconditionException(
                    "DownloadPlc changes a real PLC; set confirmPhysicalTarget=true to execute.", null, false), false);
        }
        if (family.Name is "F27" or "F28")
        {
            var unified = BindUnifiedRequest(tool.Name, familyMethod!, arguments);
            UnifiedPortService.DecodeInputs(unified);
            if (UnifiedCapabilities.InvalidRuntimeSettings(unified, out var unknownNames) is string invalidSettings)
                return McpServer.V4TargetReject(tool.Name, UnifiedPortService.RuntimeSettingsError(
                    tool.Name == "GetUnifiedRuntimeSettings" ? "fields" : "changes", invalidSettings, unknownNames), current: true);
            if (UnifiedCapabilities.Unsupported(familyRelease!, unified) is string unifiedReason)
                return tool.Name is "SetUnifiedGlobalScript" or "ManageUnifiedEngineeringObject" or "GetUnifiedRuntimeSettings" or "SetUnifiedRuntimeSettings"
                    || UnifiedCapabilities.WritesRuntimeSettings(unified)
                    ? McpServer.V4TargetReject(tool.Name,
                        UnsupportedError(unifiedReason), current: true)
                    : Unsupported(unifiedReason);
            if (tool.Name is "ManageUnifiedEngineeringObject" or "SetUnifiedGlobalScript" or "SetUnifiedRuntimeSettings" && !unified.DryRun)
                foreach (var field in new[] { "expectedPlanHash", "expectedProjectFile" })
                    if (!arguments.TryGetValue(field, out var value) || value.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(value.GetString()))
                        return McpServer.V4TargetReject(tool.Name, McpServer.InvalidInput(field), current: true);
            return null;
        }
        if (family.Name == "F07" && SecurityCapabilities.Unsupported(familyRelease!, tool.Name, actionName,
            tool.Name == "ManageSyslogServers" ? (Text("scope").Length == 0 ? "project" : Text("scope")) : scope,
            Text("category"), Text("filePath")) is string securityReason)
            return Unsupported(securityReason);
        b4.Aspect = Text(tool.Name == "ConfigureMotionHardwareConnection" ? "interfaceKind" : "aspect");
        if (family.Name == "F13") b4.Path = Text("objectPath");
        b4.GroupPath = TextPath(tool.Name.StartsWith("ImportTechnologyObject", StringComparison.Ordinal) ? "folderPath" : "groupPath");
        if (tool.Name == "ManagePlcSoftwareUnit" && arguments.TryGetValue("properties", out var properties)
            && properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty("NamespacePreset", out _))
            b4.Properties["NamespacePreset"] = new HardwareScalar();
        if ((family.Name is "F10" or "F14" or "F15") && PlcB5Capabilities.Unsupported(familyRelease!, new PlcB5Request {
            Operation = tool.Name, Action = actionName, UnitName = Text("unitName"), UnitKind = Text("unitKind"), InterfaceType = Text("interfaceType"),
                ObjectKind = Text("objectKind").Length == 0 ? "document" : Text("objectKind"), CopyMode = Text("copyMode") }) is string b5Reason)
            return Unsupported(b5Reason);
        if (HmiCapabilities.Unsupported(familyRelease!, tool.Name) is string hmiToolReason)
            return Unsupported(hmiToolReason);
        if (PlcB4Capabilities.Unsupported(familyRelease!, b4) is string b4Reason)
            return McpServer.V4TargetReject(tool.Name,
                UnsupportedError(b4Reason), current: true);
        if (OptionalProductCapabilities.Unsupported(familyRelease!, tool.Name,
            arguments.TryGetValue("category", out var optionalCategory) ? optionalCategory.GetString() ?? "" : "",
            arguments.TryGetValue("kind", out var optionalKind) ? optionalKind.GetString() ?? "" : "", actionName,
            arguments.TryGetValue("executionMode", out var executionMode) ? executionMode.GetString() ?? "" : "",
            arguments.TryGetValue("password", out var optionalPassword) ? optionalPassword.GetString() ?? "" : "") is string optionalReason)
            return Unsupported(optionalReason);
        var engineeringUnavailable = EngineeringServicesCapabilities.Unsupported(familyRelease!, tool.Name, scope,
            arguments.TryGetValue("customIdentityKey", out var customIdentity) ? customIdentity.GetString() ?? "" : "",
            arguments.TryGetValue("properties", out var engineeringProperties) && engineeringProperties.ValueKind == JsonValueKind.Object
                  ? engineeringProperties.EnumerateObject().Select(p => p.Name) : null,
              arguments.TryGetValue("view", out var editorView) ? editorView.GetString() ?? "" : "");
        if (engineeringUnavailable != null)
            return Unsupported(engineeringUnavailable);
        if (LibraryCapabilities.Unsupported(familyRelease!, tool.Name, actionName,
            arguments.TryGetValue("sourceKind", out var sourceKind) ? sourceKind.GetString() ?? "" : "",
            arguments.TryGetValue("properties", out var libraryProperties) && libraryProperties.ValueKind == JsonValueKind.Object ? libraryProperties
                .EnumerateObject().Select(p => p.Name) : null,
            arguments.TryGetValue("forceUpdateMode", out var forceMode) ? forceMode.GetString() ?? "" : "SetOnlyHigherUpdatedVersionAsDefault",
            arguments.TryGetValue("deleteUnusedVersionsMode", out var deleteMode) ? deleteMode.GetString() ?? "" : "DoNotDelete",
            arguments.TryGetValue("structureConflictResolutionMode", out var structureMode) ? structureMode.GetString() ?? "" : "RetainStructure",
            arguments.TryGetValue("copyMode", out var libraryCopyMode) ? libraryCopyMode.GetString() ?? "" : "",
            arguments.TryGetValue("updatePathsMode", out var libraryPathsMode) ? libraryPathsMode.GetString() ?? "" : "") is string libraryReason)
            return Unsupported(libraryReason);
        return null;
    }

    private async ValueTask<CallToolResult> InvokeFamilyAsync(RequestContext<CallToolRequestParams> request, JsonElement? original, CancellationToken token)
    {
        IReadOnlyDictionary<string, JsonElement> arguments = (request.Params?.Arguments ?? new Dictionary<string, JsonElement>()).AsReadOnly();
        var inputArguments = original ?? JsonSerializer.SerializeToElement(arguments);
        using var diagnostics = NativeFailureDiagnostics.Begin(InvocationJournal.CorrelationId, inputArguments);
        using var release = HardwareContract.UseRelease(familyRelease!);
        if (RefuseFamilyCapability(arguments) is { } refusal) return refusal;
        // ReadState is managed lifecycle data, never an Openness lookup. Keep it in
        // the same lane as the eventual request so approval cannot race a rebind.
        using var lane = await AcquireLane(token);
        ActivateLane(lane);
        JsonNode? state;
        try
        {
            state = FamilyToolContract.WiredOperations(tool.Name, familyRelease!).Contains("ReadState", StringComparer.Ordinal)
                ? await worker.Call("ReadState", new JsonObject(), token) : null;
        }
        catch (WorkerOperationException error) when (error.Condition == "worker-call-running")
        {
            return FoundationV4Result.Failure(familyRelease!, tool.Name, Meta.Correlate(InvocationJournal.CorrelationId),
                false, false, null, error);
        }
        Func<bool> hasProject = () => !string.IsNullOrEmpty((string?)state?["ProjectFile"]);
        Func<string> identity = () => (string?)state?["ProjectFile"] ?? "";
        bool missingPortal = state != null && state["ProcessId"] == null && (bool?)state["IsAttached"] != true && !hasProject()
            && worker is not IFoundationSessionWorker { HasPendingRebindTarget: true };
        bool portalDispatchRefused = false;
        var dispatch = new FamilyToolContract.WorkerDispatch(worker, token);
        JsonNode? Call(string operation, JsonObject input)
        {
            if (missingPortal && TiaMcp.PlcWorker.WorkerOperations.RequiresPortal(operation))
            {
                portalDispatchRefused = true;
                throw new InvalidOperationException(TiaMcp.Shared.SessionBehavior.PortalRequired);
            }
            return dispatch.Call(operation, input);
        }
        Func<string, JsonObject, JsonNode?> call = Call;
        object target = FamilyToolContract.CreateTarget(familyMethod!.DeclaringType!,
            new FamilyToolContract.FamilyServices(call, hasProject, identity));
        // A request-context parameter lets a V4 method tell an omitted option from an explicit default.
        var values = familyMethod!.GetParameters().Select(p => p.ParameterType == typeof(RequestContext<CallToolRequestParams>) ? request
            : arguments.TryGetValue(p.Name!, out var value)
            ? JsonSerializer
                .Deserialize(value.GetRawText(), p.ParameterType, new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = false })
                // The plan hashes the effective family but displays only a caller-supplied label.
                : tool.Name == "CreateDevice" && p.Name == "family" ? null : p.DefaultValue).ToArray();
        using var nativeCalls = InvocationJournal.BeginNativeCallScope();
        bool mutation = familyDescriptor!.Classification?.Operation is not ("READ" or "OFFLINE")
            && !(familyDescriptor.DryRun.Present && (arguments.TryGetValue("dryRun", out var preview)
                ? preview.ValueKind == JsonValueKind.True : familyDescriptor.DryRun.Default))
            && !HostBehavior.IsReadOnlyInvocation(tool.Name, inputArguments);
        try
        {
            var invocation = familyMethod.Invoke(target, values)!;
            var result = invocation is Task<CallToolResult> pending ? pending.GetAwaiter().GetResult() : (CallToolResult)invocation;
            // The trace has already recorded the failed observation alongside its completed offline evidence.
            if (tool.Name == "TraceTagCauseLive" && dispatch.LastFailure != null && !dispatch.MayHaveChanged
                && result.IsError != true && result.Structured()?["data"]?["liveReadError"] != null)
                return FoundationV4Result.ReconcileWorker(result, dispatch.Diagnostics, tool.Name);
            // Preserve typed refusals and offline previews. A missing session can
            // make legacy write wrappers report unknown even though no operation
            // started; use the retired engine's no-native-call projection for all ports.
            if (missingPortal && !nativeCalls.NativeCallIssued
                && FamilyToolContract.WiredOperations(tool.Name, familyRelease!).Any(TiaMcp.PlcWorker.WorkerOperations.RequiresPortal)
                && (portalDispatchRefused || (string?)result.Structured()?["meta"]?["outcome"] == "unknown"))
                return McpServer.V4Result(tool.Name, result.Structured()?["data"] is JsonObject data ? (JsonObject)data.DeepClone() : null,
                    new Error(TiaMcp.Shared.SessionBehavior.PortalRequired, new PreconditionFailedDetails("ConnectPortal", null)),
                    Outcome.RejectedBeforeOperation, Execution.NotStarted, Completeness.None, current: true);
            bool claimsNotStarted = (string?)result.Structured()?["meta"]?["outcome"] == "rejected-before-operation"
                || (string?)result.Structured()?["meta"]?["execution"] is "not-started" or "read-only";
            if (claimsNotStarted && dispatch.LastFailure != null && dispatch.MayHaveChanged)
            {
                dispatch.LastFailure.Data["foundationPriorMutation"] = true;
                return FoundationV4Result.Failure(familyRelease!, tool.Name, Meta.Correlate(InvocationJournal.CorrelationId),
                    true, true, dispatch.LastReply, dispatch.LastFailure);
            }
            if (claimsNotStarted && dispatch.LastFailure?.Data["workerReadTimeout"] is true)
                return FoundationV4Result.Failure(familyRelease!, tool.Name, Meta.Correlate(InvocationJournal.CorrelationId),
                    true, false, null, dispatch.LastFailure);
            if (dispatch.CaughtRefusal(familyRelease!, tool.Name, Meta.Correlate(InvocationJournal.CorrelationId), mutation, result.IsError == true)
                is { } caughtRefusal) return caughtRefusal;
            result = FoundationV4Result.WorkerFailure(result, familyRelease!, tool.Name, Meta.Correlate(InvocationJournal.CorrelationId), mutation,
                dispatch.LastFailure, dispatch.MayHaveChanged);
            // Preserve the tool's step report while retaining evidence of the earlier mutation.
            if (dispatch.MayHaveChanged && result.Structured() is JsonObject body && (string?)body["meta"]?["outcome"] == "unknown")
            {
                body["data"] ??= new JsonObject();
                body["data"]!["earlierMutationMayHaveChanged"] = true;
                result.SetStructured(body);
                result.Content = new[] { new TextContentBlock { Text = body.ToJsonString() } };
            }
            return FoundationV4Result.ReconcileWorker(result, dispatch.Diagnostics, tool.Name,
                dispatch.MayHaveChanged ? null : dispatch.LastFailure);
        }
        catch (TargetInvocationException error) when (error.InnerException != null)
        {
            if (FoundationV4Result.Classified(dispatch.LastReply))
            {
                if (tool.Name == "SetUnifiedGlobalScript" && (string?)dispatch.LastReply!["meta"]?["outcome"] == "unknown")
                {
                    var facts = HostBehavior.ScriptImportEvidence(dispatch.LastReply["error"]?["details"]?["evidence"] as JsonObject ?? new JsonObject());
                    return FoundationV4Result.UnknownScriptImport(familyRelease!, Meta.Correlate(InvocationJournal.CorrelationId),
                        facts, dispatch.MayHaveChanged);
                }
                return FoundationV4Result.ReconcileWorker(new CallToolResult { IsError = (bool?)dispatch.LastReply!["ok"] != true,
                    StructuredContent = StructuredContentBoundary.ToElement(dispatch.LastReply.DeepClone()), Content = new[] {
                        new TextContentBlock { Text = dispatch.LastReply.ToJsonString() } } },
                    dispatch.Diagnostics);
            }
            var cause = dispatch.LastFailure ?? error.InnerException;
            if (dispatch.LastFailure == null && dispatch.LastReply?["Failure"] is JsonObject failure)
            {
                string code = (string?)failure["Code"] ?? cause.LegacyTypeName();
                bool changed = (bool?)dispatch.LastReply["MayHaveChanged"] == true;
                var evidence = failure["Evidence"] is JsonObject retained ? (JsonObject)retained.DeepClone() : new JsonObject();
                evidence["exceptionType"] ??= code;
                cause = new WorkerOperationException((string?)failure["Message"] ?? cause.Message,
                    code == nameof(ArgumentException) ? -32602 : -32603,
                    changed ? "unknown" : mutation ? "rejected-before-operation" : "read-failed",
                    evidence.ToJsonString());
            }
            if (!dispatch.Dispatched && cause is global::ModelContextProtocol.McpProtocolException {
                    ErrorCode: global::ModelContextProtocol.McpErrorCode.InvalidParams
                })
                cause = new WorkerOperationException(cause.Message, -32602, "rejected-before-operation");
            if (dispatch.MayHaveChanged) cause.Data["foundationPriorMutation"] = true;
            var result = FoundationV4Result.Failure(familyRelease!, tool.Name, Meta.Correlate(InvocationJournal.CorrelationId),
                dispatch.Dispatched && (cause.Data["foundationRequestSent"] is bool sent ? sent
                    : cause is WorkerOperationException || nativeCalls.NativeCallIssued), mutation,
                dispatch.LastReply?["Failure"] != null ? dispatch.LastReply : null, cause);
            return FoundationV4Result.ReconcileWorker(result, dispatch.Diagnostics, tool.Name,
                dispatch.MayHaveChanged ? null : dispatch.LastFailure);
        }
    }
}
