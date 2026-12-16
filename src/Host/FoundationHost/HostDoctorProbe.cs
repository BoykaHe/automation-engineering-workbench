using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.Versioning;
using TiaMcp.Logic.Siemens;
using TiaMcp.Shared.Runtime;

namespace TiaMcp.FoundationHost;

// What the doctor command reads; tests substitute the installation and worker facts.
internal interface IHostDoctorProbe
{
    public string ReleaseKey { get; }
    // The release key of the installation found, or the major version of an unsupported one (Engineering.DetectReleaseKey).
    public string? DetectedRelease { get; }
    public string LogDirectory();
    public string DiagnosticsDirectory();
    public List<EnvironmentDoctor.Check> Checks();
    public bool Group(bool fix);
}

// Diagnostics never connect a Portal or open a project. Only the existing managed
// worker observations can report startup state or invoke the explicit group repair.
internal sealed class HostDoctorProbe : IHostDoctorProbe, IDisposable
{
    // The explicit worker repair that the EnsureOpennessUserGroup tool also uses; the PlcWorker refuses group.fix as an observation.
    internal const string PlcWorkerGroupRepair = "project-lifecycle.EnsureOpennessUserGroup";
    internal HostOptions Options { get; }
    public string? DetectedRelease { get; }
    public string ReleaseKey => Options.ReleaseKey;
    private readonly TiaVersionDescriptor release;
    private readonly (bool Ok, string? InstallPath, string? ResolvedDll, string? Problem) assemblies;
    private readonly string apiDirectory;
    private IDisposable? worker;
    private Func<string, JsonNode?>? observe;
    private Func<string, JsonNode?>? call;

    internal HostDoctorProbe(HostOptions options)
    {
        Options = options;
        release = TiaVersionCatalog.Get(options.ReleaseKey);
        options.ConfigureEngineeringResolver();
        // An explicit location without this release's API is refused here as at the worker start, never replaced by a found installation.
        var readiness = FoundationPassiveDiagnostics.Readiness(options.ReleaseKey,
            string.IsNullOrWhiteSpace(options.ApiDirectory) ? options.TiaPortalLocation : options.ApiDirectory, options.ApiDirectorySource,
            options.InstallationProbe);
        string? installed = (string?)readiness["environment"]?["tiaInstallPath"];
        apiDirectory = release.FindApiDirectory(options.ApiDirectory) ?? release.FindApiDirectory(installed!)
            ?? (release.InstalledAs(options.ApiDirectory) != null ? options.ApiDirectory : "");
        DetectedRelease = apiDirectory.Length > 0 ? release.InstalledAs(apiDirectory)?.Key ?? release.Key : Engineering.DetectReleaseKey();
        assemblies = ProbeAssemblies(release, apiDirectory);
    }

    internal static (bool Ok, string? InstallPath, string? ResolvedDll, string? Problem) ProbeAssemblies(TiaVersionDescriptor release, string apiDirectory)
    {
        if (apiDirectory.Length == 0) return Engineering.ProbeOpennessAssemblies();
        string dll = Path.Combine(apiDirectory, release.ApiAssembly);
        if (release.InstalledAs(apiDirectory) is { } other) return (false, apiDirectory, dll, apiDirectory + ": " + other.SelectInsteadOf(release, false));
        try
        {
            var identity = AssemblyName.GetAssemblyName(dll);
            // The same identity rule as server readiness (FoundationPassiveDiagnostics.ApiMatchesRelease).
            if (!release.MatchesApiAssembly(identity))
                return (false, apiDirectory, dll, "Openness API version mismatch: selected " + release.Label(false) + ", assembly " + identity.FullName + ".");
            return (true, apiDirectory, dll, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or System.Security.SecurityException)
        { return (false, apiDirectory, dll, error.Message); }
    }

    public string LogDirectory() => TiaMcp.Core.Protocol.Locations.DataLocations.Current.LogDirectory(Options.ReleaseKey);
    public string DiagnosticsDirectory() => TiaMcp.Core.Protocol.Locations.DataLocations.Current.DiagnosticsDirectory;

    public List<EnvironmentDoctor.Check> Checks()
    {
        JsonObject? startup = null;
        // The full read-only checks remain available on a damaged/missing installation.
        // A valid API additionally permits the worker to report its real startup state.
        if (assemblies.Ok && Options.NativeEnabled)
        {
            try { startup = Observe("status")?["readiness"]?.DeepClone().AsObject()
                ?? throw new InvalidDataException("Worker status did not contain readiness."); }
            catch (Exception error)
            {
                startup = new JsonObject { ["ready"] = false, ["cause"] = error.Message,
                    ["recommendedFix"] = "Repair this release's worker and Openness installation; run `tia doctor` again.",
                    ["recommendedFixZh"] = "请修复所选版本的 worker 与 Openness 安装，然后重新运行 `tia doctor`。" };
            }
        }
        string executable = Options.WorkerExe;
        var checks = EnvironmentDoctor.RunHost(Options.ReleaseKey, DetectedRelease, assemblies,
            new[] { AppContext.BaseDirectory, Path.GetDirectoryName(executable)! }, startup);
        if (ProtectedFolder(TiaMcp.Core.Protocol.Locations.DataLocations.Current) is { } folder) checks.Add(folder);
        return checks;
    }

    // A finding only: the service works, but TIA Portal cannot write its exports there. Null when normal programs can write to the product folder.
    internal static EnvironmentDoctor.Check? ProtectedFolder(TiaMcp.Core.Protocol.Locations.DataLocations data)
    {
        if (data.ProtectedFolder is not { } folder) return null;
        string detail = "Normal programs such as TIA Portal cannot write to " + folder + ". " + (data.OutputRootIsKept
            ? "TIA_MCP_DATA_DIRECTORY selects it, so it stays in use and exports can fail."
            : "Exports and temporary files go to the user folder instead: " + data.OutputRoot);
        const string fix = "Move the product folder to a place where you can write without administrator rights, not Program Files, "
            + "or set TIA_MCP_DATA_DIRECTORY to such a folder. Then restart.";
        return new EnvironmentDoctor.Check { Id = "product-folder", Ok = false, Gating = false, NameEn = "Product folder", NameZh = "Product folder",
            DetailEn = detail, DetailZh = detail, FixEn = fix, FixZh = fix };
    }

    public bool Group(bool fix)
    {
        if (fix) return (bool?)Repair() == true;
        return observe != null ? (bool?)Observe("group") == true : EnvironmentDoctor.CurrentUserInOpennessGroup();
    }

    private JsonNode? Repair()
    {
        Start();
        return call!(PlcWorkerGroupRepair);
    }

    private JsonNode? Observe(string operation)
    {
        Start();
        return observe!(operation);
    }

    private void Start()
    {
        if (observe != null) return;
        if (!Options.NativeEnabled)
            throw new InvalidOperationException("Worker observations are unavailable with --offline; rerun doctor without --offline for --fix.");
        var plc = new WorkerClient(Options.ReleaseKey, Options.WorkerExe, apiDirectory, true, Options.WorkerTimeoutSeconds, Options.WorkerTimeoutConfig)
            { Bundled = Options.BundledWorker, SharedSession = true, TiaPortalLocation = Options.TiaPortalLocation,
                InstallationProbe = Options.InstallationProbe };
        worker = plc;
        observe = name => plc.Observe(name, new JsonObject(), CancellationToken.None).GetAwaiter().GetResult();
        call = name => plc.Call(name, new JsonObject(), CancellationToken.None).GetAwaiter().GetResult();
    }

    public void Dispose() => worker?.Dispose();
}

// The outcome of `doctor --fix` for `--json`. The PlcWorker repair fails with one of the five result codes that start
// WindowsOpennessGroup.Result.Message (approved 2026-10-18 with P8-76); a success there means effective membership.
internal static class HostDoctorGroupOutcome
{
    internal static readonly IReadOnlyDictionary<string, string> Codes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OPENNESS_GROUP_RELOGON_REQUIRED"] = "PendingLogon",
        ["OPENNESS_GROUP_ADDED_RELOGON_REQUIRED"] = "AddedPendingLogon",
        ["OPENNESS_GROUP_ELEVATION_DECLINED"] = "ElevationDeclined",
        ["OPENNESS_GROUP_MISSING"] = "MissingGroup",
        ["OPENNESS_GROUP_ADD_FAILED"] = "AddFailed",
    };

    // Null without --fix. "Unknown" is a failure without a result code.
    internal static (string? Outcome, string? Code) Classify(bool fix, bool ok, string? failure)
    {
        if (!fix) return (null, null);
        if (failure == null) return (ok ? "Ready" : "Unknown", null);
        var code = Regex.Match(failure, "OPENNESS_GROUP_[A-Z_]+(?=:)");
        return code.Success && Codes.TryGetValue(code.Value, out var outcome) ? (outcome, code.Value) : ("Unknown", null);
    }
}
