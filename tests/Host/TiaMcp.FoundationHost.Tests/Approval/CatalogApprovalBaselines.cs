internal static class CatalogApprovalBaselines
{
    internal sealed record Measurement(int DeniedPairs, int EditorPairs, double ExecutionSeconds, double PreviewSeconds);

    // Timings are informational only. Pass conditions use the measured counts and sets.
    internal static readonly Dictionary<string, Measurement> Releases = new(StringComparer.Ordinal) {
        ["14sp1"] = new(213, 0, 11.56, 6.79),
        ["15.1"] = new(278, 0, 15.35, 9.65),
        ["16"] = new(346, 0, 20.37, 12.77),
        ["17"] = new(421, 1, 21.26, 12.83),
        ["18"] = new(519, 1, 28.23, 14.44),
        ["19"] = new(622, 1, 39.23, 25.99),
        ["20"] = new(657, 1, 34.70, 21.88),
        ["21"] = new(734, 1, 35.48, 25.63),
        ["21.1"] = new(681, 0, 38.84, 25.63),
    };

    internal static readonly string[] NoWritePairs = [
        "DeletePlcExternalSource/(default)", "ImportPlcTagTablesFromDirectory/(default)", "ManagePlcExternalSources/delete"
    ];

    internal static Dictionary<string, string> PreCardRefusals(string release)
    {
        const string All = "14sp1 15.1 16 17 18 19 20 21";
        string version = release == "14sp1" ? "14 SP1" : release;
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        // V21.1 has the V21 tools without the CFC, DCC and Test Suite families (ADR 0060 D4) and refuses like V21.
        string row = release == "21.1" ? "21" : release;
        void Expect(string releases, string reason, params string[] pairs)
        {
            if (!releases.Split(' ').Contains(row, StringComparer.Ordinal)) return;
            foreach (string pair in pairs)
            {
                string tool = pair[..pair.IndexOf('/')];
                if (release != "21.1" || !TiaMcp.Adapters.Contracts.ReleaseToolFamilies.Contains(tool)
                    || TiaMcp.Adapters.Contracts.ReleaseToolFamilies.Available(release, tool)) expected.Add(pair, reason);
            }
        }

        Expect(All,
            "PRECONDITION_FAILED: Plan is not in this MCP session; replan.",
            "ApplyGenerationPlan/(default)");
        Expect("14sp1 15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: BuildAndImportPlcArtifact.fb is unavailable on TIA V{version}. The V21 FlgNet FC/FB builder format is available on V21 only; UDT, tag-table and global DB XML use the release-specific import header. Minimum release for this request is V21.",
            "BuildAndImportPlcArtifact/fb");
        Expect("14sp1 15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: BuildAndImportPlcArtifact.fc is unavailable on TIA V{version}. The V21 FlgNet FC/FB builder format is available on V21 only; UDT, tag-table and global DB XML use the release-specific import header. Minimum release for this request is V21.",
            "BuildAndImportPlcArtifact/fc");
        Expect("18",
            $"UNSUPPORTED_CAPABILITY: ExchangeCfcCharts.exportInstructionData is unavailable on TIA V{version}. ExportInstructionData requires V19 or later. Unavailable on all supported releases.",
            "ExchangeCfcCharts/exportInstructionData");
        Expect("16",
            $"UNSUPPORTED_CAPABILITY: ExchangePlcAlarmTextLists.export is unavailable on TIA V{version}. V16 terminates TIA when the PLC has no text lists. V17 added a defined error; requires V17 Minimum release for this request is V17.",
            "ExchangePlcAlarmTextLists/export");
        Expect("17 18 19",
            $"UNSUPPORTED_CAPABILITY: ExchangeTestSuiteCase.importTestSets is unavailable on TIA V{version}. Application test sets require V20 or later. Minimum release for this request is V20.",
            "ExchangeTestSuiteCase/importTestSets");
        Expect("19 20 21",
            "UNSUPPORTED_CAPABILITY: no Openness API for screen-item instantiation from a master copy. "
                + "Use the documented XML/document import path (ImportHmiScreen) with a document exported for the target release.",
            "ImportMasterCopyFromGlobalLibrary/(default)");
        Expect("20 21",
            "INVALID_ARGUMENT: Execution requires the exact expectedProjectFile. (Parameter 'expectedProjectFile')",
            "ImportPlcBlocksDocuments/(default)");
        Expect(All,
            "INVALID_ARGUMENT: Apply requires importOrder from a reviewed preview.",
            "ImportPlcProgramFromDirectory/(default)");
        Expect("16 17",
            $"UNSUPPORTED_CAPABILITY: ManageDcbLibraries.read is unavailable on TIA V{version}. Reading drive DCB libraries requires V18 or later; extension-library import is available from V16. Minimum release for this request is V18.",
            "ManageDcbLibraries/read");
        Expect("16 17",
            $"UNSUPPORTED_CAPABILITY: ManageDccChart.create is unavailable on TIA V{version}. The requested DCC chart creation overload requires V18 or later. Minimum release for this request is V18.",
            "ManageDccChart/create");
        Expect("16 17",
            $"UNSUPPORTED_CAPABILITY: ManageDccChart.showEditor is unavailable on TIA V{version}. DriveControlChart.ShowDccEditor requires V18 or later. Minimum release for this request is V18.",
            "ManageDccChart/showEditor");
        Expect("18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManageDeviceServiceObjects.delete is unavailable on TIA V{version}. DefaultWebPagesFeature requires V21. Minimum release for this request is V21.",
            "ManageDeviceServiceObjects/delete");
        Expect("18 19",
            $"UNSUPPORTED_CAPABILITY: ManageDeviceServiceObjects.export is unavailable on TIA V{version}. DefaultWebPagesFeature requires V21. Minimum release for this request is V21.",
            "ManageDeviceServiceObjects/export");
        Expect("18 19",
            $"UNSUPPORTED_CAPABILITY: ManageDeviceServiceObjects.import is unavailable on TIA V{version}. DefaultWebPagesFeature requires V21. Minimum release for this request is V21.",
            "ManageDeviceServiceObjects/import");
        Expect("18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManageDeviceServiceObjects.setDefault is unavailable on TIA V{version}. DefaultWebPagesFeature requires V21. Minimum release for this request is V21.",
            "ManageDeviceServiceObjects/setDefault");
        Expect("16 17",
            $"UNSUPPORTED_CAPABILITY: ManageDeviceUsers.rename is unavailable on TIA V{version}. Simple web users require V18 or later. Minimum release for this request is V18.",
            "ManageDeviceUsers/rename");
        Expect("16 17",
            $"UNSUPPORTED_CAPABILITY: ManageDeviceUsers.setActive is unavailable on TIA V{version}. Simple web users require V18 or later. Minimum release for this request is V18.",
            "ManageDeviceUsers/setActive");
        Expect("15.1 16 17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageDriveFunctions.activateFunction is unavailable on TIA V{version}. The requested drive function requires V20 or later. Minimum release for this request is V20.",
            "ManageDriveFunctions/activateFunction");
        Expect("15.1 16 17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageDriveFunctions.deactivateFunction is unavailable on TIA V{version}. The requested drive function requires V20 or later. Minimum release for this request is V20.",
            "ManageDriveFunctions/deactivateFunction");
        Expect("15.1 16 17 18",
            $"UNSUPPORTED_CAPABILITY: ManageDriveFunctions.setEncoderType is unavailable on TIA V{version}. The requested drive configuration/safety checksum function requires V19 or later. Minimum release for this request is V19.",
            "ManageDriveFunctions/setEncoderType");
        Expect("15.1 16 17 18",
            $"UNSUPPORTED_CAPABILITY: ManageDriveFunctions.setEquivalentCircuitDiagramData is unavailable on TIA V{version}. The requested drive configuration/safety checksum function requires V19 or later. Minimum release for this request is V19.",
            "ManageDriveFunctions/setEquivalentCircuitDiagramData");
        Expect("15.1 16 17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageDriveFunctions.setMotorCode is unavailable on TIA V{version}. The requested drive function requires V20 or later. Minimum release for this request is V20.",
            "ManageDriveFunctions/setMotorCode");
        Expect("15.1 16 17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageDriveFunctions.setSIAxisType is unavailable on TIA V{version}. The requested drive function requires V20 or later. Minimum release for this request is V20.",
            "ManageDriveFunctions/setSIAxisType");
        Expect("15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManageDriveFunctions.setSimoGearMlfb is unavailable on TIA V{version}. DriveFunctionInterface.Commissioning.SetSimoGearMlfb requires V17 or later. Minimum release for this request is V17.",
            "ManageDriveFunctions/setSimoGearMlfb");
        Expect("15.1 16 17 18",
            $"UNSUPPORTED_CAPABILITY: ManageDriveFunctions.updateCheckSums is unavailable on TIA V{version}. The requested drive configuration/safety checksum function requires V19 or later. Minimum release for this request is V19.",
            "ManageDriveFunctions/updateCheckSums");
        Expect("19 20",
            $"UNSUPPORTED_CAPABILITY: ManageDriveHardwareModule.changeType is unavailable on TIA V{version}. DriveItemHardwareModule writes require V21. Minimum release for this request is V21.",
            "ManageDriveHardwareModule/changeType");
        Expect("19 20",
            $"UNSUPPORTED_CAPABILITY: ManageDriveHardwareModule.setPositionNumber is unavailable on TIA V{version}. DriveItemHardwareModule writes require V21. Minimum release for this request is V21.",
            "ManageDriveHardwareModule/setPositionNumber");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageDriveTelegrams.changeNumber is unavailable on TIA V{version}. V14 SP1 Startdrive is PilotAccess (not available for public use); writes are refused pending VM evidence. Minimum release for this request is V15.1.",
            "ManageDriveTelegrams/changeNumber");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageDriveTelegrams.changeSize is unavailable on TIA V{version}. V14 SP1 Startdrive is PilotAccess (not available for public use); writes are refused pending VM evidence. Minimum release for this request is V15.1.",
            "ManageDriveTelegrams/changeSize");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageDriveTelegrams.check is unavailable on TIA V{version}. V14 SP1 Startdrive is PilotAccess (not available for public use); writes are refused pending VM evidence. Minimum release for this request is V15.1.",
            "ManageDriveTelegrams/check");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageDriveTelegrams.connectTechnologyObject is unavailable on TIA V{version}. V14 SP1 Startdrive is PilotAccess (not available for public use); writes are refused pending VM evidence. Minimum release for this request is V19.",
            "ManageDriveTelegrams/connectTechnologyObject");
        Expect("15.1 16 17 18",
            $"UNSUPPORTED_CAPABILITY: ManageDriveTelegrams.connectTechnologyObject is unavailable on TIA V{version}. Telegram actor/sensor/encoder connections require V19; torque connections require V20. Minimum release for this request is V19.",
            "ManageDriveTelegrams/connectTechnologyObject");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageDriveTelegrams.erase is unavailable on TIA V{version}. V14 SP1 Startdrive is PilotAccess (not available for public use); writes are refused pending VM evidence. Minimum release for this request is V15.1.",
            "ManageDriveTelegrams/erase");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageDriveTelegrams.insert is unavailable on TIA V{version}. V14 SP1 Startdrive is PilotAccess (not available for public use); writes are refused pending VM evidence. Minimum release for this request is V15.1.",
            "ManageDriveTelegrams/insert");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageGlobalLibrary.archive is unavailable on TIA V{version}. Library archive/retrieve/SaveAs requires V15.1 or later. Minimum release for this request is V15.1.",
            "ManageGlobalLibrary/archive");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageGlobalLibrary.retrieve is unavailable on TIA V{version}. Library archive/retrieve/SaveAs requires V15.1 or later. Minimum release for this request is V15.1.",
            "ManageGlobalLibrary/retrieve");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageGlobalLibrary.saveAs is unavailable on TIA V{version}. Library archive/retrieve/SaveAs requires V15.1 or later. Minimum release for this request is V15.1.",
            "ManageGlobalLibrary/saveAs");
        Expect("14sp1 15.1 16 17",
            $"UNSUPPORTED_CAPABILITY: ManageHardwareObject.changeType is unavailable on TIA V{version}. DeviceItem.ChangeType requires V18. Minimum release for this request is V18.",
            "ManageHardwareObject/changeType");
        Expect("14sp1 15.1 16 17",
            $"UNSUPPORTED_CAPABILITY: ManageLibraryMasterCopy.compare is unavailable on TIA V{version}. Library comparison requires V18 or later. Minimum release for this request is V18.",
            "ManageLibraryMasterCopy/compare");
        Expect("14sp1 15.1 16 17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageLibraryTypeVersion.discard is unavailable on TIA V{version}. Library version editing/release/discard requires V20 or later. Minimum release for this request is V20.",
            "ManageLibraryTypeVersion/discard");
        Expect("14sp1 15.1 16 17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageLibraryTypeVersion.edit is unavailable on TIA V{version}. Library version editing/release/discard requires V20 or later. Minimum release for this request is V20.",
            "ManageLibraryTypeVersion/edit");
        Expect("14sp1 15.1 16 17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageLibraryTypeVersion.release is unavailable on TIA V{version}. Library version editing/release/discard requires V20 or later. Minimum release for this request is V20.",
            "ManageLibraryTypeVersion/release");
        Expect("14sp1 15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManageLibraryTypeVersion.setDefault is unavailable on TIA V{version}. Library version SetAsDefault requires V17 or later. Minimum release for this request is V17.",
            "ManageLibraryTypeVersion/setDefault");
        Expect("14sp1 15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManageMotionAxis.connectIdent is unavailable on TIA V{version}. InterpreterMappings, IdentTechnologicalObjectProvider and SuperimposingAxes require V21. Minimum release for this request is V21.",
            "ManageMotionAxis/connectIdent");
        Expect("14sp1 15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManageMotionAxis.createMapping is unavailable on TIA V{version}. InterpreterMappings, IdentTechnologicalObjectProvider and SuperimposingAxes require V21. Minimum release for this request is V21.",
            "ManageMotionAxis/createMapping");
        Expect("14sp1 15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManageMotionAxis.deleteMapping is unavailable on TIA V{version}. InterpreterMappings, IdentTechnologicalObjectProvider and SuperimposingAxes require V21. Minimum release for this request is V21.",
            "ManageMotionAxis/deleteMapping");
        Expect("14sp1 15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManageMotionAxis.updateMapping is unavailable on TIA V{version}. InterpreterMappings, IdentTechnologicalObjectProvider and SuperimposingAxes require V21. Minimum release for this request is V21.",
            "ManageMotionAxis/updateMapping");
        Expect("15.1 16 17 18 19 20 21",
            "PLAN_STALE: This plan no longer matches the preview: arguments, target, input files or the TIA binding differ. "
                + "A reconnect or a host restart also changes the binding. Nothing ran; preview again.",
            "ManageOnlineDriveFunctions/(default)", "ManageOnlineDriveFunctions/read");
        Expect("15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManagePlcDataBlockSnapshot.createSnapshot is unavailable on TIA V{version}. ValueService is available in V21 only; snapshot read/export use InterfaceSnapshot (15.1+). Minimum release for this request is V21.",
            "ManagePlcDataBlockSnapshot/createSnapshot");
        Expect("15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManagePlcDataBlockSnapshot.loadSnapshotAsActualValues is unavailable on TIA V{version}. ValueService is available in V21 only; snapshot read/export use InterfaceSnapshot (15.1+). Minimum release for this request is V21.",
            "ManagePlcDataBlockSnapshot/loadSnapshotAsActualValues");
        Expect("15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManagePlcDataBlockSnapshot.loadStartValuesAsActualValues is unavailable on TIA V{version}. ValueService is available in V21 only; snapshot read/export use InterfaceSnapshot (15.1+). Minimum release for this request is V21.",
            "ManagePlcDataBlockSnapshot/loadStartValuesAsActualValues");
        Expect(All,
            "INVALID_ARGUMENT: Canonical confirmation fields apply only to forwarded actions.",
            "ManagePlcExternalSources/(default)", "ManagePlcExternalSources/list", "ManagePlcExternalSources/read",
            "ManagePlcTagDefinition/(default)", "ManagePlcTagDefinition/delete", "ManagePlcTagDefinition/read");
        Expect(All,
            "PLAN_STALE: The reviewed action or project binding changed. Preview again.",
            "ManagePlcExternalSources/createFromMasterCopy");
        Expect("14sp1 15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManagePlcExternalSources.renameGroup is unavailable on V{version}; requires V21.",
            "ManagePlcExternalSources/renameGroup");
        Expect("15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManagePlcProtection.changeMasterSecret is unavailable on TIA V{version}. PLC master secret requires V17 or later. Minimum release for this request is V17.",
            "ManagePlcProtection/changeMasterSecret");
        Expect("15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManagePlcProtection.protectAllConfiguration is unavailable on TIA V{version}. All-configuration protection requires V21. Minimum release for this request is V21.",
            "ManagePlcProtection/protectAllConfiguration");
        Expect("15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManagePlcProtection.protectMasterSecret is unavailable on TIA V{version}. PLC master secret requires V17 or later. Minimum release for this request is V17.",
            "ManagePlcProtection/protectMasterSecret");
        Expect("15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManagePlcProtection.resetMasterSecret is unavailable on TIA V{version}. PLC master secret requires V17 or later. Minimum release for this request is V17.",
            "ManagePlcProtection/resetMasterSecret");
        Expect("15.1 16 17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManagePlcProtection.unprotectAllConfiguration is unavailable on TIA V{version}. All-configuration protection requires V21. Minimum release for this request is V21.",
            "ManagePlcProtection/unprotectAllConfiguration");
        Expect("15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManagePlcProtection.unprotectMasterSecret is unavailable on TIA V{version}. PLC master secret requires V17 or later. Minimum release for this request is V17.",
            "ManagePlcProtection/unprotectMasterSecret");
        Expect("17",
            $"UNSUPPORTED_CAPABILITY: ManagePlcSafety is unavailable on TIA V{version}. The requested runtime group action requires V18 or later.",
            "ManagePlcSafety/createRuntimeGroup", "ManagePlcSafety/deleteRuntimeGroup", "ManagePlcSafety/generateGlobalFIOStatusBlock");
        Expect("17 18 19 20",
            $"UNSUPPORTED_CAPABILITY: ManagePlcSafety is unavailable on TIA V{version}. SafetyBaseIdProvider requires V21.",
            "ManagePlcSafety/generateBaseId");
        Expect("15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManagePlcTableEntries.deleteEntry is unavailable on TIA V{version}. Typed watch/force entry evidence requires V17; only createTable and createComment are available on this release. Minimum release for this request is V17.",
            "ManagePlcTableEntries/deleteEntry");
        Expect("15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManagePlcTableEntries.deleteTable is unavailable on TIA V{version}. Typed watch/force entry evidence requires V17; only createTable and createComment are available on this release. Minimum release for this request is V17.",
            "ManagePlcTableEntries/deleteTable");
        Expect("15.1 16",
            $"UNSUPPORTED_CAPABILITY: ManagePlcTableEntries.read is unavailable on TIA V{version}. Typed watch/force entry evidence requires V17; only createTable and createComment are available on this release. Minimum release for this request is V17.",
            "ManagePlcTableEntries/read");
        Expect("14sp1 15.1 16 17 18",
            $"UNSUPPORTED_CAPABILITY: ManagePlcUserGroup.rename is unavailable on TIA V{version}. Renaming blocks user groups requires V21: the group Name has no public setter on this release. Minimum release for this request is V21.",
            "ManagePlcUserGroup/rename");
        Expect("17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageProjectUserManagement.deleteDeviceRight is unavailable on TIA V{version}. CustomDeviceFunctionRight.Delete requires V20 or later. Minimum release for this request is V20.",
            "ManageProjectUserManagement/deleteDeviceRight");
        Expect("16",
            $"UNSUPPORTED_CAPABILITY: ManageSafetyGlobalSettings is unavailable on TIA V{version}. GlobalSettings getters require V17 or later.",
            "ManageSafetyGlobalSettings/read");
        Expect("17",
            $"UNSUPPORTED_CAPABILITY: ManageSinumerikArchive.fAddressArchive is unavailable on TIA V{version}. CreateFAddressAssignmentArchive is absent on V17. Supported releases: V16, V18, V19, V20.",
            "ManageSinumerikArchive/fAddressArchive");
        Expect("15.1",
            $"UNSUPPORTED_CAPABILITY: ManageSivarcRule.create is unavailable on TIA V{version}. SiVArc rule Create(string) requires V16 or later; read/update/delete are available. Minimum release for this request is V16.",
            "ManageSivarcRule/create");
        Expect("14sp1",
            $"UNSUPPORTED_CAPABILITY: ManageStartdriveParameter.write is unavailable on TIA V{version}. V14 SP1 Startdrive is PilotAccess (not available for public use); writes are refused pending VM evidence. Minimum release for this request is V15.1.",
            "ManageStartdriveParameter/write");
        Expect("19",
            $"UNSUPPORTED_CAPABILITY: ManageSyslogServers.assignModule is unavailable on TIA V{version}. Project-global SyslogServerProvider.Servers requires V20 or later. Minimum release for this request is V20.",
            "ManageSyslogServers/assignModule");
        Expect("19",
            $"UNSUPPORTED_CAPABILITY: ManageSyslogServers.create is unavailable on TIA V{version}. Project-global SyslogServerProvider.Servers requires V20 or later. Minimum release for this request is V20.",
            "ManageSyslogServers/create");
        Expect("19",
            $"UNSUPPORTED_CAPABILITY: ManageSyslogServers.delete is unavailable on TIA V{version}. Project-global SyslogServerProvider.Servers requires V20 or later. Minimum release for this request is V20.",
            "ManageSyslogServers/delete");
        Expect("19",
            $"UNSUPPORTED_CAPABILITY: ManageSyslogServers.unassignModule is unavailable on TIA V{version}. Project-global SyslogServerProvider.Servers requires V20 or later. Minimum release for this request is V20.",
            "ManageSyslogServers/unassignModule");
        Expect("18 19",
            $"UNSUPPORTED_CAPABILITY: ManageTechnologyExtensions.installAndGetIdentifier is unavailable on TIA V{version}. InstallAndGetIdentifier requires V20 or later. Minimum release for this request is V20.",
            "ManageTechnologyExtensions/installAndGetIdentifier");
        Expect("15.1 16 17 18",
            $"UNSUPPORTED_CAPABILITY: ManageTransferArea.createReceiver is unavailable on TIA V{version}. Multicast transfer area mutations require V19. Minimum release for this request is V19.",
            "ManageTransferArea/createReceiver");
        Expect("17",
            $"UNSUPPORTED_CAPABILITY: ManageUmcUsers.checkConsistency is unavailable on TIA V{version}. UMC consistency/synchronization requires V18 or later. Minimum release for this request is V18.",
            "ManageUmcUsers/checkConsistency");
        Expect("17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageUmcUsers.createOffline is unavailable on TIA V{version}. UmcUserComposition.CreateOfflineUmcUser and UmcUserGroupComposition.CreateOfflineUmcUserGroup require V20 or later. Minimum release for this request is V20.",
            "ManageUmcUsers/createOffline");
        Expect("17 18 19",
            $"UNSUPPORTED_CAPABILITY: ManageUmcUsers.rename is unavailable on TIA V{version}. Offline UMC renaming requires V20 or later. Minimum release for this request is V20.",
            "ManageUmcUsers/rename");
        Expect("17",
            $"UNSUPPORTED_CAPABILITY: ManageUmcUsers.synchronize is unavailable on TIA V{version}. UMC consistency/synchronization requires V18 or later. Minimum release for this request is V18.",
            "ManageUmcUsers/synchronize");
        Expect("20 21",
            $"UNSUPPORTED_CAPABILITY: ManageUnifiedListEntries.create is unavailable on TIA V{version}. Unified list entry Create/Update/Delete is not exposed by the public API; use native file exchange. Unavailable on all supported releases.",
            "ManageUnifiedListEntries/create");
        Expect("20 21",
            $"UNSUPPORTED_CAPABILITY: ManageUnifiedListEntries.delete is unavailable on TIA V{version}. Unified list entry Create/Update/Delete is not exposed by the public API; use native file exchange. Unavailable on all supported releases.",
            "ManageUnifiedListEntries/delete");
        Expect("20 21",
            $"UNSUPPORTED_CAPABILITY: ManageUnifiedListEntries.update is unavailable on TIA V{version}. Unified list entry Create/Update/Delete is not exposed by the public API; use native file exchange. Unavailable on all supported releases.",
            "ManageUnifiedListEntries/update");
        Expect(All,
            "CONFIRMATION_REQUIRED: Batch approval was not granted.",
            "RepairAndReimportPlcBlock/(default)");
        Expect(All,
            "PRECONDITION_FAILED: The companion cannot be limited to listed hosts; mode=run is refused while an online-target list is configured.",
            "RunPlcCompanionTool/run");
        Expect(All,
            "PRECONDITION_FAILED: Provide manifest.json or at least one XML file directly under plc/types, plc/blocks, hmi/tags or hmi/screens.",
            "SeedProjectFromReference/(default)");
        Expect(All,
            "INVALID_ARGUMENT: Input does not satisfy the declared contract.",
            "SetDeviceItemChannel/(default)");
        Expect(All,
            "PRECONDITION_FAILED: The target must use an IPv4 literal in the online-target list; edit the list in the Workbench.",
            "SetPlcWebOperatingMode/(default)", "SetPlcWebOperatingMode/stop", "WritePlcWebVars/(default)");
        Expect("19 20 21",
            $"UNSUPPORTED_CAPABILITY: SetUnifiedGlobalScript.create is unavailable on TIA V{version}. Script module creation is not yet verified on real TIA Portal. Create the module in TIA, then use action=update. Unavailable on all supported releases.",
            "SetUnifiedGlobalScript/create");
        Expect("14sp1 15.1 16",
            $"UNSUPPORTED_CAPABILITY: SynchronizeLibrary.cleanUp is unavailable on TIA V{version}. Library harmonization/cleanup requires V17 or later. Minimum release for this request is V17.",
            "SynchronizeLibrary/cleanUp");
        Expect("14sp1 15.1 16",
            $"UNSUPPORTED_CAPABILITY: SynchronizeLibrary.harmonizeProject is unavailable on TIA V{version}. Library harmonization/cleanup requires V17 or later. Minimum release for this request is V17.",
            "SynchronizeLibrary/harmonizeProject");
        Expect("21",
            "PRECONDITION_FAILED: The address '192.0.2.10' is outside the online-target list; edit the list in the Workbench.",
            "UploadDeviceParameters/(default)");
        Expect("15.1 16 17 18 19 20 21",
            "PRECONDITION_FAILED: The address '192.0.2.10' is outside the online-target list; edit the list in the Workbench.",
            "UploadStationFromPlc/(default)");
        Expect(All,
            "PRECONDITION_FAILED: The runtime target could not be reached.",
            "WriteUnifiedRuntimeTags/(default)");
        return expected;
    }
}
