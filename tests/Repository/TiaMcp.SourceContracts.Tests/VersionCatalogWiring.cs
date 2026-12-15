using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

public sealed partial class VersionCatalogWiring
{
    private static readonly string ROOT = Repository.FindRoot(AppContext.BaseDirectory);
    private static readonly string LOGIC = Path.Combine(ROOT, "src/Core/Logic");
    private static readonly AdapterSourceList Sources = new(ROOT);
    private static string Read(string path) => Repository.ReadSource(path);
    private static bool Has(string source, string value) => source.Contains(value, StringComparison.Ordinal);
    private static int Count(string source, string value) => Regex.Matches(source, Regex.Escape(value)).Count;
    private static int Find(string source, string value, int start = 0)
    {
        var index = source.IndexOf(value, start, StringComparison.Ordinal);
        Assert.True(index >= 0, "Missing source fragment: " + value); return index;
    }
    private static string[] FindAll(string pattern, string source) => Regex.Matches(source, pattern).Select(m => m.Groups[1].Value).ToArray();
    private static string[] Split(string source, string separator, int limit = int.MaxValue) => source
        .Split(new[] { separator }, limit == int.MaxValue ? limit : limit + 1, StringSplitOptions.None);

    [Fact]
    public void PolicyWrapsFoundationDispatch()
    {
        var wiring = Sources.Member("WrapTools");
        Assert.DoesNotContain("IsolatedWorkerHost", wiring, StringComparison.Ordinal);
        Assert.Contains("WrapWithSerializedCalls(WrapWithResponseGuard(tools))",
            wiring, StringComparison.Ordinal);
        Assert.Contains("WrapWithVersionPolicy(Dispatch.OpennessReadinessGuard.Wrap(guarded),", wiring, StringComparison.Ordinal);
        Assert.Contains("WrapWithAuditCalls(WrapWithVersionPolicy(Dispatch.OpennessReadinessGuard.Wrap(guarded),", wiring, StringComparison.Ordinal);
        Assert.Contains("name => TiaMcp.Logic.Siemens.ToolVersionPolicy.ToolProblem(ReleaseKey, name), ReleaseKey))", wiring, StringComparison.Ordinal);
        var wrapper = Sources.Member("InvokeAsync", owner: "VersionPolicyTool");
        Assert.True(Find(wrapper, "V4Admission") < Find(wrapper, "return inner.InvokeAsync"));
        Assert.DoesNotContain("VersionCallProblem", wrapper, StringComparison.Ordinal);
        var profile = (Sources.Member("GetLiteTools") + Sources.Member("GetAllTools"));
        Assert.Contains("CatalogView.Lite", profile, StringComparison.Ordinal);
        Assert.Contains("CatalogView.All", profile, StringComparison.Ordinal);
        Assert.Equal("=> CallToolAsync(name, arguments).GetAwaiter().GetResult();",
            Sources.Member("CallTool", tool: true, bodyOnly: true).Trim());
        Assert.Equal("=> CallToolCoreAsync(name, arguments);", Sources.Member("CallToolAsync", bodyOnly: true).Trim());
        var bridge = Sources.Member("CallToolCoreAsync");
        var bridgeBinding = Find(bridge, "ToolInvoker.Bind(name, arguments ?? EmptyArguments(), out var call)");
        var refusal = Find(bridge, "if (error != null)");
        var approval = Find(bridge, "ApprovedBridgeCallAsync");
        var dispatch = Find(bridge, "call!.InvokeAsync(ApprovalPreviewDepth.Value > 0)");
        Assert.True(((bridgeBinding < refusal) && (refusal < approval) && (approval < dispatch)));
        Assert.Contains("return AuditBridgeResult(audit, rejected, disabled);", bridge[bridgeBinding..approval], StringComparison.Ordinal);
        Assert.Equal("=> PreviewToolCallAsync(name, arguments).GetAwaiter().GetResult();",
            Sources.Member("PreviewToolCall", tool: true, bodyOnly: true).Trim());
        Assert.Contains("ToolInvoker.Bind", Sources.Member("PreviewToolCallAsync"), StringComparison.Ordinal);
        Assert.Equal("=> PreflightToolCallAsync(name, argumentsJson).GetAwaiter().GetResult();",
            Sources.Member("PreflightToolCall", signature: "string argumentsJson)", bodyOnly: true).Trim());
        Assert.Contains("versionAvailable", Sources.Member("PreflightToolCallAsync", signature: "string argumentsJson)"), StringComparison.Ordinal);
    }

    [Fact]
    public void VersionExclusionsHaveRealRegisteredNames()
    {
        var policy = Split(Read(Path.Combine(LOGIC, "Siemens/ToolVersionPolicy.cs")), "internal static string ToolProblem", 1)[0];
        var excluded = FindAll("\\[\"([^\"]+)\"\\]\\s*=", policy);
        // P8-81e F4: both project graphics tools are registered on all eight releases.
        Assert.Equal(12, (excluded).Count());
        var registered = (FindAll("McpServerTool\\(Name\\s*=\\s*\"([^\"]+)\"", Sources.AllText())).ToHashSet();
        Assert.False((excluded).ToHashSet().Except(registered).Any());
        Assert.Contains("exercise_engine", Read(Path.Combine(ROOT, "eng/scripts/checks/Test-FoundationTransport.py")), StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyContractRemainsUnbound()
    {
        var source = Sources.TypeText("OpennessReleaseContract");
        Assert.Contains("expectedIdentity == null", source, StringComparison.Ordinal);
        Assert.Contains("EngineeringAssemblyIdentity.RequireMatch", source, StringComparison.Ordinal);
        Assert.Contains("HW.ISoftwareContainer", source, StringComparison.Ordinal);
        Assert.Contains("HW.Features.SoftwareContainer", source, StringComparison.Ordinal);
        Assert.Contains("typeof(string) : typeof(FileInfo)", source, StringComparison.Ordinal);
        Assert.Contains("\"Siemens.Engineering.IEngineeringObject\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Assembly.Load", source, StringComparison.Ordinal);
    }

    [Fact]
    public void MoveRefusalAndRecoveryPrecedeCleanup()
    {
        var source = new AdapterSourceList(ROOT, "src/Openness/Adapters/Native/Plc").Member("MoveBlockToGroup", owner: "PlcOrganisationAdapter", tool: false);
        Assert.True(Find(source, "if (block is OB)") < Find(source, "var plan ="));
        Assert.True(Find(source, "if (block is OB)") < Find(source, "PlcMovePolicy.ExportDeleteImportRestore"));
        Assert.Contains("object.Equals(parent, target)", source, StringComparison.Ordinal);
        Assert.Contains("Recovery export retained", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PreciseKeysAndExistingEngines()
    {
        var source = Read(Path.Combine(ROOT, "src/Core/Protocol/Locations/TiaVersionCatalog.cs"));
        var catalog = Read(Path.Combine(ROOT, "src/Openness/Adapters.Contracts/Releases/OpennessApi.AssemblyIdentity.cs"));
        var keys = FindAll("new TiaRelease\\(\"([0-9.a-z]+)\",", catalog);
        Assert.Equal(new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21", "21.1" }, keys);

        static IEnumerable<string> Tokens(string code) => new CSharpLexer(code).Scan().Tokens.Select(token => token.Value);
        var rows = AdapterSourceList.BlockAfter(catalog, "Array.AsReadOnly(new[]");
        Assert.Equal(Tokens("""
            {
                new TiaRelease("14sp1", "V14 SP1", 14, "14", "14.1", "14.0.1.0", false, "Siemens.Engineering", "d29ec89bac048f84",
                    "Portal V14", "V14 SP1", "TIA_V14SP1_PublicAPI/V14 SP1", "v14sp1", ApartmentState.STA),
                new TiaRelease("15.1", "V15.1", 15, "15_1", "15.1", "15.1.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
                    "Portal V15_1", "V15.1", "TIA_V15.1_PublicAPI/V15.1", "v15.1", ApartmentState.STA),
                new TiaRelease("16", "V16", 16, "16", "16", "16.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
                    "Portal V16", "V16", "TIA_V16_PublicAPI/V16", "v16", ApartmentState.STA),
                new TiaRelease("17", "V17", 17, "17", "17", "17.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
                    "Portal V17", "V17", "TIA_V17_PublicAPI/V17", "v17", ApartmentState.STA),
                new TiaRelease("18", "V18", 18, "18", "18", "18.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
                    "Portal V18", "V18", "TIA_V18_PublicAPI/V18", "v18", ApartmentState.STA),
                new TiaRelease("19", "V19", 19, "19", "19", "19.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
                    "Portal V19", "V19", "TIA_V19_PublicAPI/V19", "v19", ApartmentState.STA),
                new TiaRelease("20", "V20", 20, "20", "20", "20.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
                    "Portal V20", "V20", "TIA_V20_PublicAPI/V20", "v20", ApartmentState.MTA),
                new TiaRelease("21", "V21", 21, "21", "21", "21.0.0.0", true, "Siemens.Engineering.Base", "29bfe5fdf4ba5d3b",
                    "Portal V21", "V21", "TIA_V21_PublicAPI/V21/net48", "v21", ApartmentState.MTA),
                new TiaRelease("21.1", "V21.1", 21, "21_1", "21.1", "21.1.0.0", true, "Siemens.Engineering.Base", "29bfe5fdf4ba5d3b",
                    "Portal V21.1", "V21.1", "TIA_V21.1_PublicAPI/V21.1/net48", "v21.1", ApartmentState.MTA)
                    { RegistrySuffix = "21.1", RealMachineVerified = false }
            }
            """), Tokens(rows));
        var row = AdapterSourceList.BlockAfter(catalog, "internal TiaRelease(");
        Assert.Equal(Tokens("""
            {
                Key = key; DisplayName = displayName; MajorVersion = majorVersion; ApiVersion = apiVersion; SplitAssemblies = splitAssemblies;
                CoreAssemblyName = coreAssemblyName; PublicKeyToken = publicKeyToken; InstallFolder = installFolder; ApiFolder = apiFolder;
                PublicApiDirectory = publicApiDirectory; RuntimeDirectory = runtimeDirectory; ProjectSuffix = projectSuffix;
                EngineeringVersion = engineeringVersion; OwnerApartment = ownerApartment;
            }
            """), Tokens(row));
        var entries = Split(Split(source, "ReadOnlyCollection<TiaVersionDescriptor> Entries =", 1)[1], ";", 1)[0];
        Assert.Equal(Tokens("Array.AsReadOnly(TiaRelease.All.Select(row => new TiaVersionDescriptor(row)).ToArray())"), Tokens(entries));
        var descriptor = AdapterSourceList.BlockAfter(source, "internal TiaVersionDescriptor(TiaRelease release)");
        Assert.Equal(Tokens("{ Release = release; }"), Tokens(descriptor));
        var properties = source[Find(source, "internal TiaRelease Release")..Find(source, "public bool MatchesApiAssembly")];
        Assert.Equal(Tokens("""
            internal TiaRelease Release { get; }
            public string Key => Release.Key;
            public string DisplayName => Release.DisplayName;
            public int MajorVersion => Release.MajorVersion;
            public ApartmentState OwnerApartment => Release.OwnerApartment;
            public bool IsRunnable => true;
            public bool RealMachineVerified => Release.RealMachineVerified;
            public string RuntimeDirectory => Release.RuntimeDirectory;
            public string HostKind { get { return "foundation"; } }
            public string ApiVersion => Release.ApiVersion;
            public string ApiFolder => Release.ApiFolder;
            public string InstallFolder => Release.InstallFolder;
            public string ApiAssembly => Release.CoreAssemblyName + ".dll";
            """), Tokens(properties));
        var runnable = AdapterSourceList.BlockAfter(source, "IEnumerable<TiaVersionDescriptor> Runnable");
        Assert.Equal(Tokens("{ get { return Entries.Where(v => v.IsRunnable).Reverse(); } }"), Tokens(runnable));
        Assert.DoesNotContain("EngineOutputDirectory", source, StringComparison.Ordinal);
    }

    // ADR 0060 D3: both native saves go through the typed refusal, and no source names the upgrading save mode.
    [Fact]
    public void AttachChecksTheProcessReleaseBetweenTheLookupAndTheNativeAttach()
    {
        string source = Read(Path.Combine(ROOT, "src/Openness/Adapters/Native/Session/AdapterRoot.cs"));
        string attach = source[source.IndexOf("public PlcConnectionResult Attach(int processId)", StringComparison.Ordinal)..];
        int lookup = attach.IndexOf("FindProcess(processId)", StringComparison.Ordinal);
        int check = attach.IndexOf(".ProcessProblem(processId, ProcessImagePath(processId))", StringComparison.Ordinal);
        int native = attach.IndexOf("process.Attach()", StringComparison.Ordinal);
        Assert.True(lookup >= 0 && lookup < check && check < native);
    }

    [Fact]
    public void ProjectAndGlobalLibrarySavesNeverUpgradeTheFile()
    {
        Assert.Equal(1, Count(Read(Path.Combine(ROOT, "src/Openness/Adapters/Native/Session/AdapterRoot.Project.cs")),
            "OpennessRefusalMapping.Save(() => ((Project)p).Save());"));
        Assert.Equal(1, Count(Read(Path.Combine(ROOT, "src/Openness/Adapters/Native/Session/AdapterRoot.Project.cs")),
            "OpennessRefusalMapping.Save(() => sessionContext.LocalSession.Save());"));
        Assert.Equal(1, Count(Read(Path.Combine(ROOT, "src/Openness/Adapters/Native/Libraries/LibraryService.Global.cs")),
            "OpennessRefusalMapping.Save(() => library!.Save());"));
        foreach (var path in Directory.GetFiles(Path.Combine(ROOT, "src/Openness/Adapters"), "*.cs", SearchOption.AllDirectories))
        {
            var code = new CSharpLexer(Read(path)).Scan().Tokens.Select(token => token.Value).ToArray();
            Assert.DoesNotContain("SaveAsNewVersion", code);
            Assert.DoesNotContain("ProjectSaveMode", code);
        }
    }

    [Fact]
    public void XmlBuilderDescriptionsListTheExactOutputReleases()
    {
        var source = Read(Path.Combine(ROOT, "src/Host/Tools/Generation/XmlBuilderTools.cs"));
        Assert.Equal(4, Count(source, "outputReleaseKey: 14sp1|15.1|16|17|18|19|20|21|21.1."));
        Assert.Equal(2, Count(source, "outputReleaseKey supports 14sp1, 15.1, 16-21 and 21.1;"));
    }

    [Fact]
    public void WorkerStartsTheOwnerInTheRegisteredApartment()
    {
        var worker = Read(Path.Combine(ROOT, "src/Openness/PlcWorker/Program.cs"));
        Assert.Contains("[STAThread]", worker);
        var apartment = Find(worker, "var apartment = TiaMcp.Versioning.TiaVersionCatalog.Get(options.ReleaseKey).OwnerApartment;");
        var sta = Find(worker, "if (apartment == System.Threading.ApartmentState.STA) return Run(options);");
        var mta = Find(worker, "owner.SetApartmentState(apartment);");
        Assert.True(apartment < sta && sta < mta && mta < Find(worker, "owner.Start();"));
        Assert.True(Find(worker, "owner.Join();") < Find(worker, "ExceptionDispatchInfo.Capture(failure).Throw();"));
    }

    [Fact]
    public void GuardPrecedesResolutionAndNativeHost()
    {
        // P8-04l: the engine Main (assembly resolver, Openness.Initialize) is deleted. The host keeps the release guard
        // before the runnable check and before the API directory is resolved.
        var source = ReadHost("HostOptions.cs");
        var guard = Find(source, "TiaVersionCatalog.RequireMatchingRelease(release, packaged)");
        Assert.True(guard < Find(source, "TiaVersionCatalog.RequireRunnable(release)"));
        Assert.True(Find(source, "TiaVersionCatalog.RequireRunnable(release)") < Find(source, "version.FindApiDirectory("));
        Assert.DoesNotContain("assembly load will likely fail", source, StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnosticsRemainReachable()
    {
        // P8-04l: the host CLI subset (D1) is the successor of the engine CLI; doctor runs before the server options are parsed.
        var source = ReadHost("Program.cs");
        Assert.True(Find(source, "HostCliOptions.IsCommand(args)") < Find(source, "HostOptions.Parse(args, AppContext.BaseDirectory)"));
        var doctor = ReadHost("HostCliCommands.cs");
        Assert.Contains("case \"doctor\":", doctor, StringComparison.Ordinal);
        Assert.Contains("ready &= supported;", doctor, StringComparison.Ordinal);
    }

    [Fact]
    public void RegistrationReusesSelectedVersion()
    {
        // P8-04l: the host config command writes the entry for the selected release key (no second detection).
        var source = Split(ReadHost("HostCliCommands.cs"), "private static int Config(string[] args, string ver)", 2)[1];
        source = Split(source, "internal static int WriteConfig(", 2)[0];
        Assert.Contains("McpConfigInstaller.ExeForVersion(ver)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DetectTiaMajorVersion", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DetectReleaseKey", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Opt(args", source, StringComparison.Ordinal);
    }

    private static string ReadHost(string name) => File.ReadAllText(Path.Combine(ROOT, "src/Host/FoundationHost", name));
}
