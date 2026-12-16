using TiaMcp.Tests.Shared;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

public sealed class ReadOnlySourceContracts
{
    [Fact]
    public void Sivarc_layout_export_preview_and_import_refusal_precede_mutation()
    {
        var method = AdapterSourceList.BlockAfter(Read("src/Openness/Adapters/Native/Optional/SivarcAdapter.Definitions.cs"),
            "public HardwareAddressingReply ManageSivarcScreenLayout(");
        var export = AdapterSourceList.BlockAfter(method, "if (action == \"export\")");
        int plan = export.IndexOf("NativeFileOutput.Plan(filePath)", StringComparison.Ordinal);
        int preview = export.IndexOf("if (dryRun) return", StringComparison.Ordinal);
        int write = export.IndexOf("meta[\"mayHaveWrittenFiles\"] = true", StringComparison.Ordinal);
        int exportCall = export.IndexOf("layout.Export(file)", StringComparison.Ordinal);
        Assert.True(plan >= 0 && plan < preview && preview < write && write < exportCall);
        int firstRead = method.IndexOf("PlanImport(OptionalNativeOperations.ScreenItemRows(screen))", StringComparison.Ordinal);
        int refused = method.IndexOf("return previewOrRefusal", StringComparison.Ordinal);
        int access = method.IndexOf("_session.AcquireHmiEditAccess()", StringComparison.Ordinal);
        int guardedRead = method.IndexOf("var before = OptionalNativeOperations.ScreenItemRows(screen)", StringComparison.Ordinal);
        int guard = method.IndexOf("if (PlanImport(before) is string refusal) return refusal", StringComparison.Ordinal);
        int import = method.IndexOf("layout.Import(input)", StringComparison.Ordinal);
        int after = method.IndexOf("var after = OptionalNativeOperations.ScreenItemRows(screen)", StringComparison.Ordinal);
        Assert.True(firstRead >= 0 && firstRead < refused && refused < access && access < guardedRead);
        Assert.True(guardedRead < guard && guard < import && import < after);
    }

    [Fact]
    public void Test_suite_editor_requires_ui_and_previews_before_any_show_call()
    {
        var source = Read("src/Openness/Adapters/Native/Options/TestSuiteAdapter.cs");
        var manage = AdapterSourceList.BlockAfter(source, "public OptionalProductReply ManageTestSuiteCase(");
        int mode = manage.IndexOf("mode != TiaPortalMode.WithUserInterface", StringComparison.Ordinal);
        int preview = manage.IndexOf("if (dryRun) return \"Test Suite showInEditor preview", StringComparison.Ordinal);
        int show = manage.IndexOf("rs.ShowInEditor()", StringComparison.Ordinal);
        Assert.True(mode >= 0 && mode < preview && preview < show);
        Contains(manage, "throw new AdapterPreconditionException", "_session.PortalMode");
        Contains(Read("src/Openness/Adapters/Native/Options/OptionalProductSession.cs"), "_domains.ProjectLifecycle.ProjectPortal!.GetCurrentProcess().Mode");
    }

    [Fact]
    public void Legacy_editor_binding_check_uses_the_shared_project_requirement()
    {
        var source = Read("src/Host/Pipeline/ModelContextProtocol/Tools/McpServer.SerializedCalls.cs");
        var validation = AdapterSourceList.BlockAfter(source, "private static void ValidateReadyRuntimeTool(");
        Contains(validation, "PreflightLogic.NeedsProject(", "portal.VerifyBinding(name)");
        Contains(AdapterSourceList.BlockAfter(source, "static partial void ValidateRuntimeBinding("), "ValidateRuntimeTool(method.Name,");
    }

    [Fact]
    public void Editor_opening_keeps_exact_lookup_and_native_refusals_before_the_ui_call()
    {
        var source = Read("src/Openness/Adapters/Native/Engineering/EngineeringServices.cs");
        var show = AdapterSourceList.BlockAfter(source, "public HardwareAddressingReply ShowObjectInEditor(");
        Contains(show, "EngineeringServicesPolicy.EditorSelection(", "ExactIdentifiableObject(", "target as IShowable",
            "throw new NotSupportedException", "mode != TiaPortalMode.WithUserInterface", "throw new AdapterPreconditionException",
            "if (dryRun) return", "showable!.ShowInEditor();", "((Device)target).ShowInEditor(", "View.Device", "View.Network", "View.Topology");
        Assert.True(show.IndexOf("if (dryRun) return", StringComparison.Ordinal)
            < show.IndexOf("showable!.ShowInEditor();", StringComparison.Ordinal));
        Assert.True(show.IndexOf("if (dryRun) return", StringComparison.Ordinal)
            < show.IndexOf("((Device)target).ShowInEditor(", StringComparison.Ordinal));
        var lookup = AdapterSourceList.BlockAfter(source, "private IEngineeringObject ExactIdentifiableObject(");
        Contains(lookup, "ExactHardware(", "ExactPlcForEngineering(", "PlcObjectPath.Parts(objectPath", "PlcGroupOperations.Find(",
            "throw new PlcSoftwareException(\"NotFound\"");
        Contains(lookup, "plc.WatchAndForceTableGroup", "PlcObjectPath.Parts(objectPath", "tableParts.Last()", "\"WatchTables\" : \"ForceTables\"");
    }

    [Fact]
    public void Technology_object_type_description_uses_technology_identifiers()
    {
        string member = Sources.Member("ManageTechnologyObjectV4", tool: true);
        Assert.Contains("typeIdentifier: technology-object type identifier", member, StringComparison.Ordinal);
        Assert.Contains("TO_PositioningAxis", member, StringComparison.Ordinal);
        Assert.DoesNotContain("OrderNumber:", member, StringComparison.Ordinal);
        Assert.DoesNotContain("normalizeTypeIdentifier", member, StringComparison.Ordinal);
    }

    [Fact]
    public void Device_attribute_rows_print_the_item_path()
    {
        Contains(Read("src/Openness/Adapters/Native/Hardware/HardwareDevices.cs"),
            "DevicePathPrefix(", "[\"deviceItemPath\"] = tup.Item2", "row[\"deviceItemPath\"] = prefix + \"/\" + row[\"path\"]");
        Contains(Read("src/Openness/Adapters/Native/Hardware/HardwareAddressing.cs"), "deviceItemPath + \"/\" + child.Name");
        Contains(Read("src/Openness/Adapters/Native/Hardware/HardwareAddressingSteps.cs"), "HardwareIpNodes.Unique(nodes)",
            "node.InterfacePath = prefix + \"/\" + node.InterfacePath");
    }

    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static readonly AdapterSourceList Sources = new(Root);

    [Fact]
    public void Pipeline_source_is_available_to_member_lookup()
    {
        Assert.Contains(Sources.Sources.Keys, path => path.Replace('\\', '/').EndsWith("/src/Host/Pipeline/EngineeringFileNames.cs", StringComparison.Ordinal));
        Assert.Contains("Path.GetInvalidFileNameChars()", Sources.Member("MakeSafeFileName", owner: "EngineeringFileNames"));
    }

    private static string Read(string path) => SourceFamily.Read(Path.Combine(Root, path));
    private static void Contains(string source, params string[] values) {
        foreach (var value in values) Assert.Contains(value, source, StringComparison.Ordinal); }
    private static void Excludes(string source, params string[] values) {
        foreach (var value in values) Assert.DoesNotContain(value, source, StringComparison.Ordinal); }
    private static void Count(string source, string value, int expected) => Assert.Equal(expected, Regex.Matches(source, Regex.Escape(value)).Count);

    [Fact]
    public void Classic_folder_sites_use_the_shared_parser()
    {
        string source = Read("src/Openness/Adapters/Native/Hmi/ClassicHmiFoldersAdapter.cs");
        Assert.DoesNotContain("PlcGroupOperations.Parts(folderPath", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Resolve(parentPath)", source, StringComparison.Ordinal);
        string sivarc = Read("src/Openness/Adapters/Native/Optional/SivarcAdapter.cs");
        Assert.DoesNotContain("EngineeringGroupOperations.Parts(folderPath", sivarc, StringComparison.Ordinal);
    }

    [Fact]
    public void NetworkLeaseAcquisitionIsInsideTheFailureBoundaryForAllThreeTools()
    {
        var legacy = Read("src/Openness/Adapters/Native/Hardware/HardwareLegacyWrites.cs");
        foreach (string signature in new[] { "public HardwareAddressingReply HardwareEnsureSubnet(",
            "public HardwareAddressingReply HardwareAttachDeviceNodeToSubnet(" })
        {
            string body = AdapterSourceList.BlockAfter(legacy, signature);
            Assert.Contains("AcquireHmiEditAccess()", AdapterSourceList.BlockAfter(body, "try"));
            Assert.Contains("[\"mayHaveChanged\"] = false", body);
        }
        string connect = AdapterSourceList.BlockAfter(Read("src/Openness/Adapters/Native/Hardware/HardwareNetworkLegacy.cs"),
            "public string HardwareProbeConnectDeviceNodesToSubnet(");
        string guarded = AdapterSourceList.BlockAfter(connect, "EngineeringWriteJournal.RunReported(evidence, () =>");
        Assert.Contains("AcquireHmiEditAccess()", guarded);
        Assert.Contains("exclusive access refused; nothing changed", connect);
        Assert.Contains("[\"failureCode\"] = \"PRECONDITION_FAILED\"", connect);
    }

    [Fact]
    public void PlcExchangeReferencesRemoveVariantOutputProperties()
    {
        var project = XDocument.Load(Path.Combine(Root, "tests/Host/TiaMcp.PlcExchange.Tests/TiaMcp.PlcExchange.Tests.csproj"));
        var references = project.Descendants("ItemGroup").Elements("ProjectReference").ToArray();
        Assert.Equal(2, references.Length);
        Assert.All(references, reference => Assert.Equal(new[] { "EngineRelease", "OutputPath", "_CommandLineDefinedOutputPath", "IntermediateOutputPath",
            "ArtifactsPath" },
            ((string?)reference.Attribute("GlobalPropertiesToRemove"))?.Split(';')));
        Assert.Equal("EngineRelease;OutputPath;_CommandLineDefinedOutputPath;IntermediateOutputPath;ArtifactsPath",
            project.Descendants("ItemDefinitionGroup").Elements("ProjectReference").Single().Element("GlobalPropertiesToRemove")!.Value);
    }

    [Fact]
    public void DiagnosticMembershipPreservesReadinessAndNoFixRouting()
    {
        var doctor = Sources.Member("Doctor", tool: false, owner: "McpServer");
        var doctorGroup = Sources.Member("ReadOpennessGroup", tool: false, owner: "McpServer");
        var logic = Sources.Member("Run", tool: false, owner: "CapabilitySelfTestLogic");
        Contains(doctor, "if (!Runtime.OpennessReadiness.Ready)", "ReadPortalState()", "ReadOpennessGroup(fix: true)", "ReadOpennessGroup(fix: false)");
        Excludes(doctor, "Siemens.Openness.", "Siemens.Portal");
        var tokens = new CSharpLexer(doctor).Scan().Tokens;
        var pairs = MatchingPairs.Find(tokens);
        var cursor = doctor.IndexOf("if (!Runtime.OpennessReadiness.Ready)", StringComparison.Ordinal);
        var branches = new List<string>();
        foreach (var marker in new[] { "if (!Runtime.OpennessReadiness.Ready)", "else if (fix)", "else" })
        {
            Assert.StartsWith(marker, doctor[cursor..]);
            var opening = Enumerable.Range(0, tokens.Count).First(i => tokens[i].OffsetStart >= cursor + marker.Length && tokens[i].Value == "{");
            var closing = pairs[opening];
            branches.Add(doctor[tokens[opening].OffsetStart..tokens[closing].OffsetEnd]);
            cursor = tokens[closing].OffsetEnd;
            while (cursor < doctor.Length && char.IsWhiteSpace(doctor[cursor])) cursor++;
        }
        Contains(branches[0], "Runtime.OpennessReadiness.GroupOk == true");
        Excludes(branches[0], "ReadOpennessGroup(", "ReadPortalState(");
        Contains(branches[1], "await ReadOpennessGroup(fix: true)"); Contains(branches[2], "await ReadOpennessGroup(fix: false)");
        Count(doctor, "ReadOpennessGroup(", 2); Count(doctor, "ReadPortalState()", 1);
        Contains(AdapterSourceList.BlockAfter(doctor, "if (Runtime.OpennessReadiness.Ready)"), "ReadPortalState()");
        Contains(doctorGroup, "HostToolServices.Observe(fix ? \"group.fix\" : \"group\", new JsonObject())"); Excludes(doctorGroup, "Siemens.Openness.");
        var doctorSource = Read("src/Host/Pipeline/McpServer.Doctor.cs");
        Assert
            .Matches(@"\[MethodImpl\(MethodImplOptions\.NoInlining\)\]\s+private static \(bool Connected, string\? ProjectName\) ReadPortalState",
                doctorSource);
        Contains(AdapterSourceList.BlockAfter(doctorSource, "private static (bool Connected, string? ProjectName) ReadPortalState()"),
            "HostToolServices.Observe(\"session.GetState\", new JsonObject())");
        Excludes(doctorSource, "EngineServices.", "Siemens.Portal");
        Assert.Matches(@"\[MethodImpl\(MethodImplOptions\.NoInlining\)\]\s+private static Task<bool> ReadOpennessGroup", doctorSource);
        Count(logic, "opennessOk = group();", 1);
        Contains(logic, "catch (Exception ex)", "\"fail\", ex.Message", "if (!isConnected && connectIfNeeded)", "isConnected = connect();");
        Contains(Sources.Member("EnsureOpennessUserGroup", tool: false, owner: "ProjectLifecycleSessionTools"), "_service.EnsureGroup()");
    }
    [Fact]
    public void DiagnosticStartupKeepsWorkerAvailableAndNonWorkerExitExplicit()
    {
        // P8-04l: the engine entry point (src/Engine/Program.cs) is deleted; its engine-worker startup branch has no subject.
        // The host entry refuses the retired engine options first and keeps explicit argument and bundle exit codes.
        Assert.False(File.Exists(Path.Combine(Root, "src/Engine/Program.cs")));
        var source = Read("src/Host/FoundationHost/Program.cs");
        Assert.True(source.IndexOf("HostOptions.RejectEngineOptions(args, AppContext.BaseDirectory);", StringComparison.Ordinal) is >= 0 and var reject
            && reject < source.IndexOf("HostOptions.Parse(args, AppContext.BaseDirectory)", StringComparison.Ordinal));
        Contains(source, "return 64;", "return 70;", "return 2;");
        Excludes(source, "EngineWorkerHost", "--engine-worker");
        Assert.DoesNotMatch(@"Openness\.IsUserInGroup\s*\(", source);
    }
    [Fact]
    public void PromptContainersAreExplicitCompleteAndFatalOnLoadFailure()
    {
        var program = Read("src/Host/FoundationHost/SharedReleaseHost.cs");
        var registration = Sources.TypeText("McpPromptRegistration");
        var pipeline = Read("src/Host/Pipeline/ToolHostPipeline.cs");
        Excludes(Sources.AllText(), "WithPromptsFromAssembly(", "WithToolsFromAssembly failed:");
        // P8-stab-3: HTTP registers the same handlers by release key before any session catalog exists.
        Count(program, "pipeline.RegisterHandlers(mcp);", 1); Count(program, "ToolHostPipeline.RegisterHandlers(mcp, options.ReleaseKey);", 1);
        Contains(pipeline, "McpPromptRegistration.Configure(builder,",
            "ToolUsageCatalog.ProfileEntries(releaseKey)", "ReleaseCatalogData.Releases.Keys");
        Contains(registration, "var available = roster.ToHashSet(StringComparer.Ordinal)",
            "var requirements = Requirements(toolUniverse ?? available)", ".All(available.Contains)", "McpServerPrompt.Create(method,");
        Excludes(registration, "catch", "GetTypes("); Contains(registration, "builder.WithPrompts(new[] {");
        Contains(program, "WithStdioServerTransport()", "WithHttpTransport(", "WorkerShutdown.StopAll");
        var containers = new List<string>(); var promptCount = 0;
        foreach (var text in Sources.Sources.Values)
        {
            var source = Regex.Replace(text, @"^\s*//.*$", "", RegexOptions.Multiline);
            var found = Regex.Matches(source, @"\[McpServerPromptType(?:Attribute)?\]\s*public\s+(?:static\s+)?class\s+(\w+)");
            Assert.Equal(Regex.Matches(source, @"\[McpServerPromptType(?:Attribute)?\]").Count, found.Count);
            containers.AddRange(found.Select(m => m.Groups[1].Value));
            promptCount += Regex.Matches(source, @"\[McpServerPrompt\(").Count;
        }
        var registered = Regex.Matches(registration, @"WithPrompts\(new\[\] \{ typeof\((\w+)\)").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(containers.Order(), registered.Order()); Assert.Equal(registered.Length, registered.Distinct().Count()); Assert.Equal(35, promptCount);
    }
    [Fact]
    public void PromptRecipesUseV4AdmissionApprovalAndRegisteredToolNames()
    {
        var entry = Sources.Sources.Single(p => Path.GetFileName(p.Key) == "McpPrompts.cs");
        Assert.Equal(Path.GetFullPath(Path.Combine(Root, "src/Host/Pipeline/ModelContextProtocol/McpPrompts.cs")), entry.Key);
        var source = entry.Value;
        Contains(source, "private static string WithV4Rules", "ListPortalProcessProjects", "ConnectPortal with that row's processId, then AttachOpenProject",
                "schemaVersion 4 envelope", "OUTCOME_UNKNOWN", "Every registered tool can be called", "switches.approval.readOnly=true only means",
                "Do not save or close a project unless the user explicitly requested that action", "Workbench approval before dispatch", "data/logs/audit",
                "tia audit verify");
        Excludes(source, "EnsureOpennessUserGroup", "fbBlockJson", "designJson", "ConnectPortal — attach to a running", "meta.success / meta.operationSuccess",
                "SaveProject — save any pending changes first", "ConnectProject", "L5 is NOT RUN", "use candidate parameters");
        string[] tools =
            ["ListPortalProcessProjects", "ConnectPortal", "AttachOpenProject", "GetSessionState", "OpenProject", "GetProjectTree", "CloseProject",
                "SaveProject", "DisconnectPortal", "CreateProject", "SearchHardwareCatalog", "CreateHardwareDevice", "CreateHardwareCatalogDevice",
                "ConnectDeviceNodesToProfinetSubnet", "GetSoftwareTree", "ExportPlcBlocks", "ExportPlcTypes", "ExportPlcBlocksDocuments",
                "ImportPlcBlockDocuments", "ImportPlcBlocksDocuments", "BuildAndImportPlcArtifact", "CompilePlcDiagnostics", "EnsureUnifiedHmiConnection",
                "EnsureUnifiedHmiScreen", "EnsureUnifiedHmiTagTable", "EnsureUnifiedHmiTag", "EnsureUnifiedHmiScreenItem", "ApplyUnifiedHmiScreenDesign",
                "EnsureUnifiedHmiDynamization", "SetUnifiedHmiRuntimeState", "BuildUnifiedHmiLayoutDesign", "ApplyUnifiedHmiLayout", "BuildClassicHmiScreen",
                "WriteClassicHmiMinimalPackageFiles", "ValidateClassicHmiMinimalPackageFiles", "ImportHmiScreen", "ImportHmiTagTable",
                "PlanOnlineReadOnlyMonitoring", "ProbePlcMonitorOnlineCapabilities", "ListPlcWatchTables", "GetPlcWatchTableCurrentValuesReadOnly",
                "RunOfflineReleaseValidationSuite", "BuildReleaseDiagnosticReport", "BuildReleaseRunbook", "GetToolUsage"];
        var names = Directory.EnumerateFiles(Path.Combine(Root, "manifest/contracts/v4/baseline"), "*.json")
            .SelectMany(p => JsonNode.Parse(Repository.ReadSource(p))!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())).ToHashSet();
        foreach (var tool in tools) Assert.Contains(tool, names);
    }
    [Fact]
    public void OnlineTransitionsResolveThePlcWithoutTheOfflineExportPrecondition()
    {
        // GoOffline acts on an online PLC and needs no configuration; GoOnline and DownloadPlc reach R/H systems. The write
        // resolution runs the offline-export precondition (exactly Offline, standard target only), so none of them may use it.
        var adapter = Read("src/Openness/Adapters/Native/Online/OnlineDownloadAdapter.cs");
        Excludes(adapter, "ResolvePlc(softwarePath, true)");
        foreach (var entry in new[] { "public OnlineStateResult GoOnline(string softwarePath, string? ipAddress, string? password, string? userName, string? userType, string rhTarget, string? pgPcInterface, bool trustDeviceCertificate",
            "public HmiMessage GoOffline(string softwarePath)", "public OnlineDownloadResult DownloadToPlc(OnlineRequest request)" })
            Contains(AdapterSourceList.BlockAfter(adapter, entry), "_session.ResolvePlc(softwarePath, false)");
        var download = AdapterSourceList.BlockAfter(adapter, "public OnlineDownloadResult DownloadToPlc(OnlineRequest request)");
        Contains(download, "RequireDownloadOffline(softwarePath, plcSoftware, rhTarget)", "rh.Configuration",
                "downloadProvider!.Download(downloadConfig, preDelegate, postDelegate, options)");
        Excludes(download, "GetMethods(", ".Invoke(downloadProvider");
        Contains(AdapterSourceList.BlockAfter(adapter, "public HmiMessage GoOffline(string softwarePath)"),
            "OnlineTransitionPolicy.GoOfflineOutcome(softwarePath, before, after)");
        Excludes(adapter, "AttachOnlineLegitimationHandler(provider.Configuration, password, meta, true)",
                "AttachOnlineLegitimationHandler(providerConfiguration, password, meta, true)");
        Excludes(Read("src/Openness/Adapters/Native/Online/OnlineDataAdapter.cs"), "TlsSelectionToApply(true,");
    }

    // P8-81c (API audit 2026-10-19, session family): each fix keeps its exact shape in the adapter, Studio and host sources.
    [Fact]
    public void SessionAuditFixesKeepTheirExactShape()
    {
        var engine = Read("src/Openness/Adapters/Native/Session/AdapterRoot.cs");
        var guards = Read("src/Openness/Adapters/Native/Session/AdapterRoot.PortalSession.cs");
        var lifecycle = Read("src/Openness/Adapters/Native/Session/ProjectLifecycleOperations.cs");
        // F5: the primary-project precheck runs before the native Open/Create.
        foreach (var entry in new[] { "public PlcMutationResult OpenProject(", "public PlcMutationResult CreateProject(" })
        {
            var body = AdapterSourceList.BlockAfter(engine, entry);
            Assert.True(body.IndexOf("RequireNoOpenProject(p, ", StringComparison.Ordinal) is >= 0 and var check
                && check < body.IndexOf("if (!dryRun)", StringComparison.Ordinal), entry + " prechecks open projects before the native call");
        }
        Contains(AdapterSourceList.BlockAfter(guards, "private void RequireNoOpenProject(TiaPortal connection, string operation)"),
            "connection.Projects.Any()", "connection.LocalSessions.Any()");
        // F2: credentials become a SecureString UmacDelegate (and the V17+ Authentication answer) for the one call; no plain-text echo.
        Contains(guards, "secret = EngineeringCredentialRules.ToSecureString(password!);", "credentials.SetPassword(secret);",
            "internal UmacDelegate? Delegate => secret == null ? null : new UmacDelegate(Fill);", "portal.Authentication += handler;",
            "portal.Authentication -= handler", "e.AuthenticationTypeProvider = AuthenticationTypeProvider.Credentials;",
                "public void Dispose() => secret?.Dispose();");
        Contains(engine, "connection.Projects.Open(input, login.Delegate)",
            "using var login = ProjectLifecycleOperations.UmacCredentialsFor(umacUserName, umacPassword, umacUserType, \"umacUserName\");");
        Contains(lifecycle, "connection.Projects.Retrieve(file, directory, login.Delegate)", "connection.Projects.RetrieveWithUpgrade(file, directory, login.Delegate)");
        Excludes(guards + engine + lifecycle, "WriteLine(password", "umacPassword +", "+ umacPassword", "password +", "UmacPassword +");
        // F17: confirmations are refused by default, notifications logged, Disposed marks the session lost.
        Contains(guards, "connection.Confirmation += OnPortalConfirmation;");
        var confirmation = AdapterSourceList.BlockAfter(Read("src/Openness/Adapters/Native/Session/AdapterRoot.PortalDialogs.cs"),
            "private void OnPortalConfirmation(object? sender, ConfirmationEventArgs e)");
        Contains(confirmation, "PortalDialogPolicy.RefusingChoice(offered)", "e.IsHandled = true;", "[\"answer\"] = refusal ?? \"unanswered\"");
        Excludes(confirmation, "ConfirmationResult.Yes", "ConfirmationResult.Ok", "ConfirmationResult.YesToAll");
        Contains(AdapterSourceList.BlockAfter(guards, "private void OnPortalDisposed(object? sender, EventArgs e)"), "portalLost = true;");
        Contains(engine, "RequirePortalAlive();", "ObservePortal(sessionContext.Portal!);");
        Contains(lifecycle, "ObservePortal(portal);", "workerStartedPortal = true;");
        // F18: one targeted lookup, never an enumeration of every process for attach.
        Contains(guards, "TiaPortal.GetProcess(processId, ProcessLookupTimeout)");
        Excludes(AdapterSourceList.BlockAfter(engine, "public PlcConnectionResult Attach(int processId)"), "GetProcesses()");
        // F13: SaveAs is refused for a non-Project instead of reporting success.
        Contains(lifecycle, "var single = project as Project ?? throw new AdapterPreconditionException(");
        Excludes(lifecycle, "(project as Project)?.SaveAs(directory);");
        // F14: ShowInEditor only with a user interface.
        Contains(Read("src/Openness/Adapters/Native/Engineering/EngineeringServices.cs"), "if (mode != TiaPortalMode.WithUserInterface)");
        // F4 round 2: a failed CloseAndCommit is never mapped to a refusal; its outcome stays unknown.
        Contains(Read("src/Openness/Adapters/Native/Session/ProjectMultiuserAdapter.cs"),
            "catch (Exception error) when (action != \"commit\" && OpennessRefusalMapping.Refusal(error, out _) != null)");
        // F19: project-kind aliases follow PROJECT_BASE / PROJECT_MULTIUSER, never the Safety define.
        foreach (var file in new[] { "src/Openness/Adapters/Native/Session/AdapterRoot.cs", "src/Openness/Adapters/Native/Engineering/EngineeringServices.cs" })
        {
            var source = Read(file);
            Contains(source, "#if PROJECT_BASE\nusing EngineeringProject = Siemens.Engineering.ProjectBase;");
            Excludes(source, "#if PLC_SAFETY\nusing EngineeringProject", "#if PLC_SAFETY\n                localSession",
                    "#if PLC_SAFETY\n            localSession");
        }
        // F15: the exclusive-access text names the running tool.
        foreach (var file in new[] { "src/Openness/Adapters/Session/AdapterRoot.WorkerSession.cs",
            "src/Openness/Adapters/Native/Hardware/HardwareNetworkPrimitives.cs", "src/Openness/Adapters/Native/Hardware/HardwareAddressingSteps.cs" })
        { var source = Read(file); Excludes(source, "MCP: verifying a precise HMI operation"); Contains(source, "ExclusiveAccess(ExclusiveAccessText())"); }
        // RunHardwareAddressStep lives in EngineeringSteps; it takes no exclusive access itself, so only the stale text is excluded there.
        Excludes(Read("src/Openness/Adapters/Native/Engineering/EngineeringSteps.cs"), "MCP: verifying a precise HMI operation");
        // F3: the Studio bridge and its client are deleted (ARCH-2B); the session owner's apartment follows the release (the Studio
        // guard that also did so was retired with the Studio native residue in ARCH-4D-5s).
        Assert.False(File.Exists(Path.Combine(Root, "src/Studio/Bridge/Program.cs")));
        Assert.False(Directory.Exists(Path.Combine(Root, "src/Studio/Bridge")));
        Assert.False(Directory.Exists(Path.Combine(Root, "src/Studio/Client")));
        foreach (var folder in new[] { "Bridge", "Client", "Openness" })
        {
            Assert.False(Directory.Exists(Path.Combine(Root, "src/Workbench", folder)));
            Assert.False(Directory.Exists(Path.Combine(Root, "src/Studio", folder)));
        }
        Contains(Read("src/Openness/Adapters/Native/Session/AdapterRoot.cs"),
            "if (Thread.CurrentThread.GetApartmentState() != PlcLifecyclePolicy.OwnerApartment(releaseKey))");
    }

    // F10 (retired with the Studio session in ARCH-4D-5s) lives on in the engine: attach resolves exactly the requested process id
    // with the targeted lookup, then attaches that process; it never enumerates, starts or picks another TIA instance.
    [Fact]
    public void Attach_resolves_exactly_the_requested_process_id()
    {
        var attach = AdapterSourceList.BlockAfter(Read("src/Openness/Adapters/Native/Session/AdapterRoot.cs"),
            "public PlcConnectionResult Attach(int processId)");
        int find = attach.IndexOf("var process = FindProcess(processId);", StringComparison.Ordinal);
        int native = attach.IndexOf("process.Attach()", StringComparison.Ordinal);
        Assert.True(find >= 0 && find < native, "Attach looks up the requested process id before the native attach");
        Excludes(attach, "GetProcesses(", "new TiaPortal(", "TiaPortal.GetProcess(");
        var lookup = AdapterSourceList.BlockAfter(Read("src/Openness/Adapters/Native/Session/AdapterRoot.PortalSession.cs"),
            "private static TiaPortalProcess FindProcess(int processId)");
        Contains(lookup, "process = TiaPortal.GetProcess(processId, ProcessLookupTimeout);",
            "return process ?? throw new AdapterPreconditionException(");
        Excludes(lookup, "GetProcesses(", "new TiaPortal(", ".Attach(");
    }

    [Fact]
    public void DeviceWalksShareOneEnumerationIncludingTheUngroupedDevicesGroup()
    {
        // devices-and-hardware skill: devices sit in Project.Devices, the nested DeviceGroups and UngroupedDevicesGroup.Devices.
        var walk = Read("src/Openness/Adapters/Native/Hardware/ProjectDeviceWalk.cs");
        Contains(walk, "internal static IEnumerable<Located> Walk(IEnumerable<Device>? root, IEnumerable<DeviceUserGroup>? groups, DeviceGroup? ungrouped,",
            "Group(group, new[] { Name(group, onError) }, 0, onError)", "Devices(ungrouped, onError)",
            "new Located(device, new[] { ungroupedName }, true)", "internal string[] GroupNames { get; }",
            "foreach (var device in Each(root, onError))", "Walk(root, groups, ungrouped).Select(located => located.Device)",
            "internal const string UngroupedSegment = \"$ungrouped\";", "root.Concat(ungroupedDevices)");
        var resolver = AdapterSourceList.BlockAfter(walk, "internal static Device? ResolveDevice(");
        Contains(resolver, "var all = Walk(root, groups, ungrouped).ToArray();", "bool loose = Same(path[0], UngroupedSegment);",
            "if (loose) devices = path.Length == 2 ? ungrouped?.Devices : null;",
            "var group = groups?.FirstOrDefault(g => Same(g.Name, path[0]));",
            "group = group.Groups.FirstOrDefault(g => Same(g.Name, path[i]));", "devices = group?.Devices;");
        // One source file, linked into every assembly that walks devices: adapter (all eight); the Studio Openness projects and the engine are deleted.
        Contains(Read("src/Openness/Adapters/build/Adapter.Sources.props"), "Adapters/Native/Hardware/ProjectDeviceWalk.cs");
        Assert.False(Directory.Exists(Path.Combine(Root, "src/Studio/Openness")));
        foreach (var engineProject in new[] { "src/Engine/TiaMcp.Engine.V20.csproj", "src/Engine/TiaMcp.Engine.V21.csproj" })
            Assert.False(File.Exists(Path.Combine(Root, engineProject)));
        const string Uses = "ProjectDeviceWalk.";
        var location = Read("src/Openness/Adapters/Native/Hardware/HardwareObjectLocation.cs");
        Contains(location, "ProjectDeviceWalk.FindDevice(project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, devicePath)",
            "ProjectDeviceWalk.Devices(project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup)",
            "ProjectDeviceWalk.FindItem(project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, deviceItemPath)");
        Excludes(location, "EnumerateGroupDevices", "GetDeviceItemFromDevice");
        var devices = Read("src/Openness/Adapters/Native/Hardware/HardwareDevices.cs");
        Contains(AdapterSourceList.BlockAfter(devices, "public List<Device> HardwareReadDevicesRaw(string regexName = \"\")"), "EnumerateAllDevices()");
        Contains(AdapterSourceList.BlockAfter(devices, "private IEnumerable<SoftwareContainer> HardwareEnumerateSoftwareContainers()"),
            "EnumerateAllDevices()");
        var network = Read("src/Openness/Adapters/Native/Hardware/HardwareNetworkLegacy.cs");
        Contains(AdapterSourceList.BlockAfter(network, "public Dictionary<string, object?> HardwareGetProjectTopology()"), "ProjectDeviceWalk.Walk(project!.Devices, project.DeviceGroups, project.UngroupedDevicesGroup)");
        Contains(AdapterSourceList.BlockAfter(network, "private List<string> HardwareBuildSubnetReadbackLines(string subnetName)"), "EnumerateAllDevices()");
        Excludes(network, "foreach (var device in project.Devices)", "foreach (Device device in project!.Devices)",
                "Devices placed inside device groups are not enumerated here");
        var exact = AdapterSourceList.BlockAfter(Read("src/Openness/Adapters/Native/Hardware/HardwareAddressingSteps.cs"),
            "internal HardwareObject ExactHardware(");
        Contains(exact, Uses + "ResolveDevice(",
            "project!.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, devicePath, legacyText: false)",
            "?? throw Native.Hardware." + Uses + "MissingDevice(",
            "project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, devicePath)");
        Contains(Read("src/Openness/Adapters/Native/Hardware/HardwareAml.cs"), "meta[\"deviceCountBefore\"] = EnumerateAllDevices().Count();");
        Contains(Read("src/Openness/Adapters/Native/Session/ProjectAutomationContext.cs"),
            Uses + "Walk(project!.Devices, project.DeviceGroups, project.UngroupedDevicesGroup)");
        var services = Read("src/Openness/Adapters/Native/Engineering/EngineeringServices.cs");
        var exactInProject = AdapterSourceList.BlockAfter(services, "private HardwareObject ExactHardwareInProject(");
        Contains(exactInProject, Uses + "ResolveDevice(",
            "project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, devicePath, legacyText: false)",
            "?? throw Native.Hardware." + Uses + "MissingDevice(",
            "project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, devicePath)");
        Excludes(services, "EnumerateGroupDevices(");
    }

    [Fact]
    public void DocumentExchangeFindsPlcsInGroupedAndUngroupedDevices()
    {
        // The document export/import PLC discovery walked the root devices and user groups only.
        var discovery = AdapterSourceList.BlockAfter(Read("src/Openness/Adapters/Native/Plc/PlcB5DocumentExchange.cs"),
            "private List<PlcSoftware> AllDocumentPlcs()");
        Contains(discovery, "ProjectDeviceWalk.Walk(project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, _ => { })",
            "Collect(located.Device.DeviceItems)");
        Excludes(discovery, "WalkDevices(", "WalkGroups(", "foreach (var device in devices)");
    }

    [Fact]
    public void UnifiedHmiPlcFamilyFallbackFindsGroupedAndUngroupedDevices()
    {
        // P8-81e F8 removes guessed PLC-family/driver writes; exact partner resolution must still find every device location.
        var connection = AdapterSourceList.BlockAfter(Read("src/Openness/Adapters/Native/Hmi/UnifiedHmiAdapter.cs"),
            "public HmiDescribe EnsureUnifiedHmiConnection(string hmiSoftwarePath, string connectionName = \"HMI_Connection_1\", string plcName = \"PLC_1\")");
        Contains(connection, "_session.GetSoftwareContainer(plcName)?.Parent as DeviceItem",
                "HmiExchangePolicy.RequireConnection(connection, expectedPartner)");
        Excludes(connection, "TryInferPlcFamily", "_session.CurrentProject.Devices", "foreach (var device in");
        Contains(Read("src/Openness/Adapters/Native/Hmi/HmiSession.cs"),
            "internal SoftwareContainer? GetSoftwareContainer(string path) => session.GetSoftwareContainer(path);");
        Contains(Read("src/Openness/Adapters/Native/Engineering/AdapterRoot.WorkerFamilyCallbacks.cs"),
            "ResolveEngineeringSoftwareContainer = path => session.ReadContainer(path);");
        var organisation = Read("src/Openness/Adapters/Native/Plc/PlcSessionPort.cs");
        Contains(organisation,
            "public SoftwareContainer? GetSoftwareContainer(string path) => domains.HardwareNetwork.ResolveEngineeringSoftwareContainer != null",
            "? domains.HardwareNetwork.ResolveEngineeringSoftwareContainer(path) as SoftwareContainer : ReadContainer(path);");
        var discovery = AdapterSourceList.BlockAfter(organisation, "internal SoftwareContainer ReadContainer(string path)");
        Contains(discovery, "foreach (var device in project.Devices) Device(device, Array.Empty<string>(), \"devices\");",
            "foreach (var group in project.DeviceGroups) Group(group, Array.Empty<string>(), \"device-groups\", 0);",
            "foreach (var device in project.UngroupedDevicesGroup.Devices) Device(device, Array.Empty<string>(), \"ungrouped\");",
            "foreach (var child in group.Groups) Group(child, groups, exact + \"/groups\", depth + 1);",
            "foreach (var device in group.Devices) Device(device, groups, exact + \"/devices\");",
            "foreach (var child in item.DeviceItems) Item(child, device, groups, exact, depth + 1);",
            "var selected = PlcReadPathPolicy.Select(values, path);", "return selected.Value;");
    }

    [Fact]
    public void VciWorkspaceWalkPutsUngroupedDevicesUnderTheFixedFolder()
    {
        // Decided 2026-10-19: UngroupedDevicesGroup devices under 'UngroupedDevices'; a root device or group owning that folder is
        // refused (PRECONDITION_FAILED); a native VCI refusal of an ungrouped device is a failure and is never walked past.
        var adapter = Read("src/Openness/Adapters/Native/Vci/VersionControlAdapter.cs");
        var children = AdapterSourceList.BlockAfter(adapter, "private static List<VcNode> TypedChildren(VcNode node)");
        Contains(children, "var ungrouped = PortVci.UngroupedDevicesGroup(proj);", "if (owner != null) throw VciWorkspaceLayout.UngroupedFolderTaken(owner);",
            "Label = node.Label + \"/\" + VciWorkspaceLayout.UngroupedFolder,", "Structural = true,", "case DeviceSystemGroup system:",
            "UngroupedDevice = node.Structural && o is Device,", "UngroupedRoot = node.UngroupedDevice ? node : node.UngroupedRoot,");
        var connect = AdapterSourceList.BlockAfter(adapter, "public VersionControlResult ConnectProjectToWorkspace(");
        Contains(connect, "if (!node.Structural)", "lines.Add(VciWorkspaceLayout.NativeRefusal(node.Label, EngineeringFailureDetail.Diagnostic(ex)));",
            "catch (Exception ex) when (!(ex is AdapterPreconditionException))", "lines.Add(VciWorkspaceLayout.NothingMappable(device.Label));");
        Contains(adapter, ": error is AdapterPreconditionException ? \"PRECONDITION_FAILED\"");
        Contains(Read("src/Openness/Adapters/Native/Vci/LegacyVciPortPrimitives.cs"),
            "internal static DeviceSystemGroup UngroupedDevicesGroup(Project project) => project.UngroupedDevicesGroup;");
        Contains(Read("src/Openness/Adapters/Native/Vci/VersionControlPrimitives.cs"),
            "public static DeviceSystemGroup UngroupedDevicesGroup(ProjectBase project) => project.UngroupedDevicesGroup;");
        Contains(Read("src/Host/Tools/VersionControl/VersionControlTools.cs"), "fixed workspace folder 'UngroupedDevices'");
    }

    [Fact]
    public void DeviceCreationCreatesOnlyTheRequestedTypeOnce()
    {
        // Decided 2026-10-19: exactly the requested type identifier, version and name; no version stepping, model list or renaming.
        var devices = Read("src/Openness/Adapters/Native/Hardware/HardwareDevices.cs");
        Excludes(devices, "\"21.0.0.0\"", "\"V21.0.0.0\"", "\"Device_1\"", "\"Station_1\"", "\"6ES7516-3AN03-0AB0\"", "\"6AV2123-3GB32-0AW0\"",
            "versionVariants", "orderVariants", "TryFormatMlfbWithSpaces", "MakeEngineeringName", "HardwareSearchHardwareCatalog(preferredMlfb");
        Count(devices, "HardwarePrimitives.CreateWithItem(", 1);
        var create = AdapterSourceList.BlockAfter(devices,
            "private Device HardwareCreateExactDevice(string typeIdentifier, string deviceName, string parameter)");
        Contains(create, "DeviceCreationRules.RequireFreeName(ProjectDeviceWalk.OccupiedNames(", "DeviceCreationRules.SameInventory(before, after)",
            "throw DeviceCreationRules.TiaRefusal(typeIdentifier, deviceName, ShortExceptionMessage(error), HardwareCatalogCandidates(typeIdentifier), parameter, error);");
        foreach (var entry in new[] { "HardwareLegacyAddHardwareCatalogDeviceWithProbe(string keyword, string deviceName, string preferredText = \"\")",
            "HardwareLegacyAddGsdDeviceWithProbe(string keyword, string deviceName, string preferredDap = \"\")" })
        {
            var probe = AdapterSourceList.BlockAfter(devices, entry);
            Contains(probe, "DeviceCreationRules.ExactCandidate(candidates.Select(c => c.TypeIdentifier), keyword,", "HardwareCreateExactDevice(exact, deviceName, \"keyword\")");
            Excludes(probe, "foreach (var candidate in candidates");
        }
        // Plugging resolves one documented identifier (ModuleInformationProvider.FindModuleTypes) instead of spelling/version variants.
        var modules = Read("src/Openness/Adapters/Native/Hardware/HardwareModules.cs");
        Contains(modules, "provider.FindModuleTypes(partial)", "var typeIdentifiers = new List<string> { resolved.TypeIdentifier };");
        Excludes(modules, "BuildPlugTypeIdentifiers", "TryFormatMlfbWithSpaces");
        // The scaffold passes the requested version and the HMI type; there is no empty family default create.
        var scaffold = Read("src/Host/Tools/Session/ProjectLifecycleProjectTools.cs");
        Contains(scaffold, "_service.AddDeviceWithFallback(plcMlfb, plcVersion, plcName, plcFamily)",
                "_service.AddDeviceWithFallback(hmiMlfb, hmiVersion, hmiName, hmiFamily)",
            "DeviceCreationRules.SpecProblem(plcMlfb, plcVersion, \"plcMlfb\", \"plcVersion\")");
        Excludes(scaffold, "AddDeviceWithFallback(\"\", \"\", hmiName, hmiFamily)", "AddDeviceWithFallback(plcMlfb, \"\", plcName, plcFamily)");
        // Typed refusals from the worker stay typed preconditions for exactly the creation operations.
        Contains(Read("src/Host/FoundationHost/FamilyToolContract.cs"),
            "catch (WorkerOperationException error) when (FamilyToolContract.IsDeviceRefusal(operation, error))");
    }

    [Fact]
    public void SupplementaryReadsUseExplicitSourcesTypedAccessAndReadOnlyDispatch()
    {
        var sources = XDocument.Parse(Read("src/Openness/Adapters/build/Adapter.Sources.props")).Descendants("AdapterSource").ToArray();
        string Full(XElement n) => Path
            .GetFullPath(Path.Combine(Root, "src", n.Attribute("Include")!.Value.Replace("$(AdapterSourceRoot)/", "", StringComparison.Ordinal)));
        var files = sources.Where(n => (string?)n.Attribute("Primitive") != "true").Select(Full).ToList();
        // The domain primitives (formerly src/Core/Shared/shared-native) are the AdapterSource items marked Primitive="true".
        foreach (var node in sources.Where(n => (string?)n.Attribute("Primitive") == "true")) files.Add(Full(node));
        var simulation = Path.Combine(Root, "src/Channels/OnlineChannels/Simulation");
        foreach (var node in XDocument.Load(Path.Combine(simulation, "TiaMcp.PlcSimAdvanced.csproj")).Descendants("Compile"))
            if (node.Attribute("Include") is { } include && !include.Value.Contains("..", StringComparison.Ordinal))
                files.Add(Path.GetFullPath(Path.Combine(simulation, include.Value)));
        foreach (var path in Directory.EnumerateFiles(simulation, "*.cs")) Assert.Contains(Path.GetFullPath(path), files);
        Assert.Equal(files.Count, files.Distinct().Count()); foreach (var path in files) Assert.True(File.Exists(path), path);
        foreach (var folder in new[] { "Native", "Policy" }) foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "src/Openness/Adapters", folder),
            "*.cs", SearchOption.AllDirectories)) Assert.Contains(Path.GetFullPath(path), files);
        // Every worker registry row (WorkerOperations.Facades) names public methods declared in the source of that row's facade type:
        // the adapter sources for the engine rows, the PLCSIM Advanced sources for F04 and the worker's ProjectTextProbeWorker.cs.
        string table = Read("src/Openness/PlcWorker/WorkerOperations.cs");
        static string Between(string text, string start, string end)
        {
            string tail = text[(text.IndexOf(start, StringComparison.Ordinal) + start.Length)..];
            return tail[..tail.IndexOf(end, StringComparison.Ordinal)];
        }
        string engine = Regex.Match(table, "private static readonly string Engine = \"([^\"]+)\";").Groups[1].Value;
        var rows = Regex.Matches(Between(table, "internal static readonly WorkerFacade[] Facades = {", "};"),
                @"new WorkerFacade\(\s*""([^""]*)"",\s*""([^""]*)"",\s*(Engine|""[^""]+""),([^)]*)\)")
            .Select(m => (Prefix: m.Groups[1].Value, Facade: m.Groups[3].Value == "Engine" ? engine : m.Groups[3].Value.Trim('"'),
                Names: Regex.Matches(m.Groups[4].Value, "\"([A-Za-z0-9]+)\"").Select(n => n.Groups[1].Value).ToArray())).ToArray();
        Assert.NotEmpty(engine);
        Assert.Equal(Regex.Matches(table, @"new WorkerFacade\(").Count, rows.Length);
        var facadeSources = files.Where(p => Path.GetFileName(p) != "OpennessAdapter.cs")
            .Append(Path.GetFullPath(Path.Combine(Root, "src/Openness/PlcWorker/ProjectTextProbeWorker.cs"))).Distinct().ToArray();
        HashSet<string> FacadeMethods(string facade)
        {
            string ns = facade[..facade.LastIndexOf('.')], type = facade[(facade.LastIndexOf('.') + 1)..];
            var sources = facadeSources.Select(Repository.ReadSource)
                .Where(s => Regex.IsMatch(s, @"\bclass\s+" + type + @"\b") && Regex.IsMatch(s, @"\bnamespace\s+" + Regex.Escape(ns) + @"\s*[;{]"))
                .ToArray();
            Assert.True(sources.Length > 0, "No source declares the registry facade " + facade);
            return Regex.Matches(string.Join("\n", sources), @"public\s+(?:[\w<>?\[\],]+\s+)+([A-Za-z][A-Za-z0-9]*)\s*\(")
                .Select(m => m.Groups[1].Value).ToHashSet();
        }
        foreach (var row in rows)
        {
            var declared = FacadeMethods(row.Facade);
            Assert.True(row.Names.Length > 0, "Registry row without names: " + row.Prefix + " " + row.Facade);
            foreach (var name in row.Names) Assert.True(declared.Contains(name), row.Facade + " declares no public " + name + " (row " + row.Prefix + ")");
        }
        // Every quoted operation name in WorkerOperations.cs belongs to a row, except the two simulator reads that IsSimulatorRead
        // inspects inside the F04 request; those must be public methods of the F04 facade itself.
        var operations = Regex.Matches(table, "\"([A-Z][A-Za-z]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        var simulatorReads = Regex.Matches(Between(table, "IsSimulatorRead(JsonObject? request)", ";"), "\"([A-Z][A-Za-z]+)\"")
            .Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Equal(new[] { "ReadPlcSimAdvancedInstances", "ReadPlcSimAdvancedTags" }, simulatorReads.Order(StringComparer.Ordinal));
        Assert.Empty(operations.Except(rows.SelectMany(row => row.Names)).Except(simulatorReads));
        var simulator = FacadeMethods(rows.Single(row => row.Prefix == "runtime-channels" && row.Names.Contains("ExecutePlcSimAdvanced")).Facade);
        Assert.Empty(simulatorReads.Except(simulator));
        var native = Read("src/Openness/Adapters/Native/Plc/PlcSupplementaryRead.cs");
        Count(native, "PlcSupplementaryReadPolicy.RequireRelease(ReleaseKey", 2); Count(native, "PlcSupplementaryReadPolicy.ReadSnapshot(", 2);
        Excludes(native, ".ForceTables", "GetType().Get", "GetAttributeInfos", "GetAttribute(", "SetAttribute(", "IEngineeringObject", "NativeCalls.Attribute(",
                "NativeCalls.SetAttribute(");
        Contains(native, "()=>item.OfSystemLibElement,()=>item.OfSystemLibVersion", "PlcSupplementaryReadPolicy.TechnologyMetadata(NativeCalls.Name(item)");
        Assert.DoesNotMatch(@"item\.OfSystemLib(?:Element|Version)\s*=(?!=)", native);
        Contains(Read("src/Openness/PlcWorker/FoundationWorkerDispatcher.cs"), "WorkerOperations.IsReadOnly(name)");
        var readOnly = Regex.Match(Read("src/Openness/PlcWorker/WorkerOperations.cs"), @"IsReadOnly\(string name\)\s*=>(.*?);",
            RegexOptions.Singleline).Groups[1].Value;
        foreach (var name in new[] { "ReadWatchTableNames", "ReadTechnologyObjects", "ReadState", "ReadPortalProcessProjects", "ReadPortalConnectReadiness" })
            Contains(readOnly, $"name==\"{name}\"");
    }
    [Theory]
    [InlineData("V14Sp1", false, false)] [InlineData("V15_1", true, false)] [InlineData("V16", true, false)] [InlineData("V17", true, false)]
    [InlineData("V18", true, false)] [InlineData("V19", true, true)] [InlineData("V20", true, true)] [InlineData("V21", true, true)]
    public void SupplementaryReleaseSymbols(string release, bool watch, bool technology)
    {
        // The labels are the former version folders; each maps to its release key of the single adapter project.
        string key = release switch { "V14Sp1" => "14sp1", "V15_1" => "15.1", _ => release[1..] };
        var constants = DefineConstants(Path.Combine(Root, "src/Openness/Adapters/TiaMcp.Adapter.csproj"), "-p:TiaReleaseKey=" + key).Split(';');
        Assert.Equal(watch, constants.Contains("PLC_WATCH_READ")); Assert.Equal(technology, constants.Contains("PLC_TECH_GROUP_READ"));
    }

    // The same MSBuild evaluation as the release tool's TiaFeatures.Evaluate, without referencing the release tool project:
    // building that reference rewrote the running release tool's output during the release pipeline (locked BuildCommon.dll).
    private static string DefineConstants(string project, params string[] properties)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = Root };
        foreach (var argument in new[] { "msbuild", project, "-nologo", "-getProperty:DefineConstants", "-p:Configuration=Release" }.Concat(properties))
            start.ArgumentList.Add(argument);
        var process = ProcessDeadline.Capture(start, 120000);
        string output = process.StandardOutput;
        Assert.True(process.ExitCode == 0, project + " evaluation failed: " + process.StandardError);
        return output.Trim();
    }
}
