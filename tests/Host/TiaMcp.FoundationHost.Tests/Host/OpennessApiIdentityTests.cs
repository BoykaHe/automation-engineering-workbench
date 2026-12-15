using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.McpSdk;
using TiaMcp.Versioning;
using Xunit;
using HostDoctorProbe = TiaMcp.FoundationHost.HostDoctorProbe;

namespace TiaMcp.FoundationHost.Tests;

// Issue #31 and ADR 0060: one Openness API identity rule for server readiness and the doctor. A V21.1 installation belongs to release 21.1
// only, although it also ships the V21 compatibility API; updates without a release row (V21.2) still count as their base release.
// The V21.1 compatibility API is the OpennessCompatibilityApi fixture (Siemens.Engineering.Base 21.0.0.0, file version 2101.0.147.1, the
// values read from the V21.1 PublicAPI\V21\net48 copy) and the plain V21 API the OpennessV21Api fixture (21.0.0.0, file version
// 2100.0.121.1, from the V21 SDK); other identities are emitted per test. No Siemens binary is copied.
// The collection runs alone because one case sets the process-wide TiaPortalLocation.
[Collection(BundleSelectionCollection.Name)]
public sealed class OpennessApiIdentityTests : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "openness-api-identity-" + Guid.NewGuid().ToString("N"));
    private readonly string? previousLocation = Environment.GetEnvironmentVariable("TiaPortalLocation");
    private static readonly TiaVersionDescriptor V21 = TiaVersionCatalog.Get("21");

    private static string CompatibilityApi => Path.Combine(AppContext.BaseDirectory, "openness-compatibility-api", "Siemens.Engineering.Base.dll");
    private static string V21Api => Path.Combine(AppContext.BaseDirectory, "openness-v21-api", "Siemens.Engineering.Base.dll");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TiaPortalLocation", previousLocation);
        if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
    }

    private static TiaVersionDescriptor V211 => TiaVersionCatalog.Get("21.1");

    // A V21.1 installation as on the real machine: the native API beside the V21 compatibility copy. Returns the compatibility folder.
    private static string EmitV211(string install)
    {
        EmitApi(NativeDirectory(install), "Siemens.Engineering.Base", "21.1.0.0");
        return CopyCompatibilityApi(install);
    }

    private static string NativeDirectory(string install) => Path.Combine(install, "PublicAPI", "V21.1", "net48");

    // D2: an explicit path does not make V21.1 serve release 21; the report names 21.1 in both languages. The installation root, the
    // PublicAPI folder and the compatibility folder itself give the same answer, also in a folder without a version in its name.
    [Theory]
    [InlineData("Portal V21.1")]
    [InlineData("Portal V21_1")]
    [InlineData("TIA")]
    [InlineData("Portal V21")]
    [InlineData("Portal V21.1 new")]
    public void An_explicit_v21_1_path_never_serves_release_21(string folder)
    {
        string install = Path.Combine(scratch, folder);
        string compatibility = EmitV211(install);
        Assert.Equal(new Version(21, 0, 0, 0), AssemblyName.GetAssemblyName(CompatibilityApi).Version);
        Assert.Equal("2101.0.147.1", FileVersionInfo.GetVersionInfo(CompatibilityApi).FileVersion);
        foreach (string path in new[] { install, Path.Combine(install, "PublicAPI"), compatibility })
        {
            var readiness = FoundationPassiveDiagnostics.Readiness("21", path, "host-option",
                _ => throw new InvalidOperationException("A host API directory must not fall back to the registry."), () => true);
            Assert.False((bool)readiness["ready"]!, path);
            Assert.Null(readiness["environment"]!["tiaInstallPath"]);
            Assert.Contains("--release-key 21.1", (string?)readiness["recommendedFix"]);
            Assert.Contains("请选择 21.1", (string?)readiness["recommendedFixZh"]);
            Assert.Equal("(select release key 21.1)", (string?)readiness["recommendedNextTool"]);
            var doctor = HostDoctorProbe.ProbeAssemblies(V21, path);
            Assert.False(doctor.Ok);
            Assert.Contains("--release-key 21.1", doctor.Problem);
            var own = FoundationPassiveDiagnostics.Readiness("21.1", path, "host-option", _ => default, () => true);
            Assert.Equal(path != compatibility, (bool)own["ready"]!);
        }
        Assert.Null(TiaMcp.Logic.Siemens.Engineering.FindInstallPath(install, V21, Machine("TIAP21.1", install)));
        Assert.Equal(install, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(install, V211, Machine("TIAP21.1", install)));
    }

    // The native API decides before the folder name, also for TiaPortalLocation, the default folder and version detection.
    [Theory]
    [InlineData("Portal V21")]
    [InlineData("Portal V21.1 new")]
    public void A_v21_1_installation_in_a_differently_named_folder_serves_21_1_only(string folder)
    {
        string automation = Path.Combine(scratch, "Siemens", "Automation"), install = Path.Combine(automation, folder);
        EmitV211(install);
        Assert.Null(V211.InstalledAs(install));
        Assert.Equal("21.1", V21.InstalledAs(install)!.Key);
        foreach (var machine in new TiaMcp.Shared.OpennessEnvironment.InstallMachine[] { Machine("TIAP21.1", install),
            new(install, _ => Array.Empty<string?>(), () => Array.Empty<string>(), Array.Empty<string>()) })
        {
            Assert.Equal(install, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, V211, machine));
            Assert.Null(TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, V21, machine));
        }
        Environment.SetEnvironmentVariable("TiaPortalLocation", install);
        Assert.Equal("21.1", TiaMcp.Logic.Siemens.Engineering.DetectReleaseKey());
        Assert.Equal(NativeDirectory(install), HostOptions.Parse(new[] { "--release-key", "21.1" }, AppContext.BaseDirectory).ApiDirectory);
    }

    // Without the native V21.1 API the folder name decides.
    [Theory]
    [InlineData("Portal V21.1", "21.1")]
    [InlineData("Portal V21.1 new", "21.1")]
    [InlineData("Portal V21", "21")]
    [InlineData("Portal V21.2", "21")]
    [InlineData("TIA", "21")]
    public void The_folder_name_decides_without_a_native_v21_1_api(string folder, string owner)
    {
        string install = Path.Combine(scratch, folder);
        string api = CopyCompatibilityApi(install);
        foreach (string path in new[] { install, api, Directory.CreateDirectory(Path.Combine(install, "Bin")).FullName })
            foreach (var release in new[] { V21, V211 })
                Assert.Equal(release.Key == owner ? null : owner, release.InstalledAs(path)?.Key);
    }

    // Copied API folders beside each other (--public-api): each belongs to the release of its own assembly.
    [Fact]
    public void Sibling_sdk_copies_serve_their_own_release()
    {
        string sdk = Path.Combine(scratch, "sdk"), v21 = Path.Combine(sdk, "V21", "net48"), v211 = Path.Combine(sdk, "V21.1", "net48");
        EmitApi(v21, "Siemens.Engineering.Base", "21.0.0.0");
        EmitApi(v211, "Siemens.Engineering.Base", "21.1.0.0");
        Assert.True(V21.MatchesApiDirectory(v21));
        Assert.True(V211.MatchesApiDirectory(v211));
        Assert.False(V21.MatchesApiDirectory(v211));
        Assert.False(V211.MatchesApiDirectory(v21));
        Assert.Equal("21.1", V21.InstalledAs(v211)!.Key);
        Assert.Equal("21", V211.InstalledAs(v21)!.Key);
        Assert.Null(V21.InstalledAs(sdk));
        Assert.Null(V211.InstalledAs(sdk));
        foreach (var (key, path) in new[] { ("21", v21), ("21.1", v211) })
            Assert.True((bool)FoundationPassiveDiagnostics.Readiness(key, path, "host-option", _ => default, () => true)["ready"]!, key);
    }

    // Side by side: a worker never attaches to a process of the other release. A path that cannot be read makes no claim.
    [Fact]
    public void A_worker_attaches_only_to_processes_of_its_own_release()
    {
        string update = Path.Combine(scratch, "Portal V21.1"), v21 = Path.Combine(scratch, "Portal V21"), renamed = Path.Combine(scratch, "Other");
        EmitV211(update); EmitV211(renamed); CopyCompatibilityApi(v21);
        string Image(string install) => Path.Combine(Directory.CreateDirectory(Path.Combine(install, "Bin")).FullName, "Siemens.Automation.Portal.exe");
        Assert.Null(V21.ProcessProblem(7, Image(v21)));
        Assert.Null(V211.ProcessProblem(7, Image(update)));
        Assert.Null(V211.ProcessProblem(7, Image(renamed)));
        foreach (string install in new[] { update, renamed })
            Assert.Contains("process 7 is V21.1 (not verified on a real machine), not V21. ", V21.ProcessProblem(7, Image(install)));
        Assert.Contains("process 7 is V21, not V21.1. ", V211.ProcessProblem(7, Image(v21)));
        Assert.Contains("--release-key 21)", V211.ProcessProblem(7, Image(v21)));
        foreach (var release in new[] { V21, V211 })
            foreach (string? unknown in new[] { null, "", Path.Combine(scratch, "Elsewhere", "Bin", "Siemens.Automation.Portal.exe") })
                Assert.Null(release.ProcessProblem(7, unknown));
        Assert.Null(TiaVersionCatalog.Get("20").ProcessProblem(7, Image(update)));
    }

    // The same words mark V21.1 in readiness, the doctor and the D2 message.
    [Fact]
    public void An_unverified_release_is_marked_wherever_it_is_reported()
    {
        Assert.Equal("V21.1 (not verified on a real machine)", V211.Label(false));
        Assert.Equal("V21.1（未经真机验证）", V211.Label(true));
        Assert.All(TiaVersionCatalog.All.Where(release => release.Key != "21.1"), release => Assert.Equal(release.DisplayName, release.Label(true)));
        JsonObject Report(string key, params string[] installed) => FoundationPassiveDiagnostics.Readiness(key, null, null,
            wanted => installed.Contains(wanted) ? new(Path.Combine(scratch, wanted), "registry") : new(null, null), () => true);
        Assert.Contains(V211.Label(false), (string?)Report("21.1", "21.1")["recommendedReason"]);
        Assert.DoesNotContain("verified", (string?)Report("21", "21")["recommendedReason"]);
        Assert.Contains(V211.Label(false), (string?)Report("21.1")["cause"]);
        Assert.Contains(V211.Label(true), (string?)Report("21.1")["recommendedFixZh"]);
        Assert.Contains(V211.Label(false), (string?)Report("21", "21.1")["recommendedFix"]);
        Assert.Contains(V211.Label(true), (string?)Report("21", "21.1")["recommendedFixZh"]);
        var install = TiaMcp.Shared.Runtime.EnvironmentDoctor.RunHost("21.1", "21.1", (true, "", "", null), Array.Empty<string>(), null)
            .Single(check => check.Id == "tia-install");
        Assert.Equal("detected " + V211.Label(false), install.DetailEn);
        Assert.Contains(V211.Label(true), install.DetailZh);
    }

    // D2 without an explicit path: only V21.1 is installed, found through the registry or the default folder.
    [Fact]
    public void Readiness_of_release_21_names_21_1_when_only_v21_1_is_installed()
    {
        JsonObject Report(string key, params string[] installed) => FoundationPassiveDiagnostics.Readiness(key, null, null,
            wanted => installed.Contains(wanted) ? new(Path.Combine(scratch, wanted), "registry") : new(null, null), () => true);
        var only = Report("21", "21.1");
        Assert.False((bool)only["ready"]!);
        Assert.Contains("V21.1 (not verified on a real machine) is installed", (string?)only["cause"]);
        Assert.Contains("--release-key 21.1", (string?)only["recommendedFix"]);
        Assert.Contains("请选择 21.1", (string?)only["recommendedFixZh"]);
        Assert.True((bool)Report("21.1", "21.1")["ready"]!);
        Assert.True((bool)Report("21", "21", "21.1")["ready"]!);
        Assert.Contains("select 21 (--release-key 21)", (string?)Report("21.1", "21")["recommendedFix"]);
        Assert.Contains("Install TIA Portal V21 ", (string?)Report("21")["recommendedFix"]);
        Assert.Contains("Install TIA Portal V20 ", (string?)Report("20", "21", "21.1")["recommendedFix"]);

        // A runtime query reports a healthy installation of the other release as release-mismatch; everything else stays environment.
        JsonNode Refusal(string key, JsonObject readiness)
            => FoundationV4Result.ReadinessPrecondition(key, "ListPortalProcessProjects", "fixture", readiness).Structured()!["error"]!;
        foreach (var (key, installed) in new[] { ("21", "21.1"), ("21.1", "21") })
        {
            var error = Refusal(key, Report(key, installed));
            Assert.Equal("PRECONDITION_FAILED", (string?)error["code"]);
            Assert.Equal("release-mismatch", (string?)error["details"]!["condition"]);
            Assert.Equal("release-mismatch", (string?)error["details"]!["reasonCategory"]);
            Assert.Contains("--release-key " + installed + ")", (string?)error["message"]);
        }
        var noGroup = FoundationPassiveDiagnostics.Readiness("21", null, null, _ => new(scratch, "registry"), () => false);
        foreach (var (key, readiness) in new[] { ("21", Report("21")), ("21.1", Report("21.1")), ("20", Report("20", "21", "21.1")), ("21", noGroup) })
        {
            var error = Refusal(key, readiness);
            Assert.Equal("before-operation", (string?)error["details"]!["condition"]);
            Assert.Equal("environment", (string?)error["details"]!["reasonCategory"]);
        }
    }

    // The host keeps the explicit folder of another release visible to readiness and never starts a worker on it.
    [Fact]
    public async Task A_worker_for_release_21_refuses_a_v21_1_folder_before_it_starts()
    {
        string install = Path.Combine(scratch, "Portal V21.1");
        string compatibility = EmitV211(install);
        var options = HostOptions.Parse(new[] { "--release-key", "21", "--tia-portal-location", install }, AppContext.BaseDirectory);
        Assert.Equal(compatibility, options.ApiDirectory);
        Environment.SetEnvironmentVariable("TiaPortalLocation", install);
        Assert.Equal("", HostOptions.Parse(new[] { "--release-key", "21" }, AppContext.BaseDirectory).ApiDirectory);
        Assert.Equal(NativeDirectory(install), HostOptions.Parse(new[] { "--release-key", "21.1" }, AppContext.BaseDirectory).ApiDirectory);
        using var worker = new WorkerClient("21", Path.Combine(scratch, "missing-worker.exe"), compatibility, true);
        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => worker.Call("ReadState", new JsonObject(), CancellationToken.None));
        Assert.Contains("--release-key 21.1", refusal.ToString());
        Assert.Contains("请选择 21.1", refusal.ToString());
        // A typed refusal before the file checks (the worker file is missing here), not a worker-start failure.
        var body = FoundationV4Result.Failure("21", "GetSessionState", "fixture", false, false, null, refusal).Structured()!;
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("release-mismatch", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal("release-mismatch", (string?)body["error"]?["details"]?["reasonCategory"]);
        Assert.Contains("--release-key 21.1", (string?)body["error"]?["message"]);
        Assert.Equal("release", refusal.Data[TiaMcp.Adapters.Contracts.BeforeOperationFailure.StartStageKey]);
    }

    private static TiaMcp.Shared.OpennessEnvironment.InstallMachine Machine(string key, string path) => new(null,
        name => name == key ? new[] { (string?)path } : Array.Empty<string?>(), () => new[] { key }, Array.Empty<string>());

    [Theory]
    [InlineData("compatibility", "Siemens.Engineering.Base", "21.0.0.0", true)]
    [InlineData("v21", "Siemens.Engineering.Base", "21.0.0.0", true)]
    [InlineData("v21.1-native", "Siemens.Engineering.Base", "21.1.0.0", false)]
    [InlineData("v20-in-v21-folder", "Siemens.Engineering.Base", "20.0.0.0", false)]
    public void Doctor_and_server_readiness_agree_on_the_api_identity_in_a_v21_folder(string name, string assembly, string version, bool accepted)
    {
        string install = Path.Combine(scratch, name);
        string api = name switch {
            "compatibility" => CopyFixture(CompatibilityApi, "2101.0.147.1", install),
            "v21" => CopyFixture(V21Api, "2100.0.121.1", install),
            _ => EmitApi(ApiDirectory(install), assembly, version)
        };
        var doctor = HostDoctorProbe.ProbeAssemblies(V21, api);
        var readiness = FoundationPassiveDiagnostics.Readiness("21", install, "host-option",
            _ => new FoundationPassiveDiagnostics.InstallationLocation(null, null), () => true);
        Assert.Equal(accepted, doctor.Ok);
        Assert.Equal(accepted, (bool)readiness["ready"]!);
        if (!accepted) Assert.Contains("version mismatch", doctor.Problem);
    }

    [Fact]
    public void Every_release_accepts_its_own_api_identity_and_refuses_every_other()
    {
        var releases = TiaVersionCatalog.All.ToArray();
        foreach (var release in releases)
        {
            foreach (var other in releases)
                Assert.Equal(release.Key == other.Key, release.MatchesApiAssembly(Identity(other.ApiAssembly, other.ApiVersion)));
            // An unregistered update and a same-version assembly under another name are refused everywhere.
            Assert.False(release.MatchesApiAssembly(Identity("Siemens.Engineering.Base.dll", "21.2.0.0")));
            Assert.False(release.MatchesApiAssembly(Identity("Siemens.Engineering.Hmi.dll", release.ApiVersion)));
        }
    }

    [Fact]
    public void Lookup_finds_a_v21_2_folder_for_v21_when_portal_v21_is_absent_but_never_portal_v21_1()
    {
        string root = Path.Combine(scratch, "program-files");
        string automation = Path.Combine(root, "Siemens", "Automation");
        string own = Directory.CreateDirectory(Path.Combine(automation, "Portal V21.1")).FullName;
        Directory.CreateDirectory(Path.Combine(automation, "Portal V211"));
        var machine = new TiaInstallRoot.MachineView(null, _ => Array.Empty<string?>(), () => Array.Empty<string>(), new[] { root });
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(null, null), TiaInstallRoot.Find(V21, Existing, machine));
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(own, "default-folder"), TiaInstallRoot.Find(V211, Existing, machine));
        string newer = Directory.CreateDirectory(Path.Combine(automation, "Portal V21_2")).FullName;
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(newer, "default-folder"), TiaInstallRoot.Find(V21, Existing, machine));
        string exact = Directory.CreateDirectory(Path.Combine(automation, "Portal V21")).FullName;
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(exact, "default-folder"), TiaInstallRoot.Find(V21, Existing, machine));
        // The caller's predicate still decides: a refused minor-update folder ends the lookup without a result.
        Directory.Delete(exact);
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(null, null), TiaInstallRoot.Find(V21, (_, _) => null, machine));
    }

    [Fact]
    public void Lookup_tries_minor_update_registry_keys_after_the_exact_key_highest_first()
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["TIAP21.1"] = Path.Combine(scratch, "registry", "Portal V21.1"), ["TIAP21.2"] = Path.Combine(scratch, "registry", "Portal V21.2"),
            ["TIAP21_3"] = Path.Combine(scratch, "registry", "Portal V21_3"),
            ["TIAP20.1"] = Path.Combine(scratch, "registry", "Portal V20.1"), ["TIAP210"] = Path.Combine(scratch, "registry", "Portal V210") };
        foreach (var path in paths.Values) Directory.CreateDirectory(path);
        var asked = new List<string>();
        var machine = new TiaInstallRoot.MachineView(null, key => {
            asked.Add(key);
            return paths.TryGetValue(key, out var path) ? new[] { (string?)path } : new string?[] { null, null };
        }, () => paths.Keys.ToArray(), Array.Empty<string>());
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(paths["TIAP21_3"], "registry"), TiaInstallRoot.Find(V21, Existing, machine));
        Assert.Equal(new[] { "TIAP21", "TIAP21_3" }, asked);
        asked.Clear();
        var found = TiaInstallRoot.Find(V21, (path, source) => path == paths["TIAP21_3"] ? null : Existing(path, source), machine);
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(paths["TIAP21.2"], "registry"), found);
        Assert.Equal(new[] { "TIAP21", "TIAP21_3", "TIAP21.2" }, asked);
        asked.Clear();
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(paths["TIAP21.1"], "registry"), TiaInstallRoot.Find(V211, Existing, machine));
        Assert.Equal(new[] { "TIAP21.1" }, asked);
    }

    [Theory]
    [InlineData("15.1", "TIAP15.2", "Portal V15.2")]
    [InlineData("15.1", "TIAP15_1.1", "Portal V15_1.1")]
    [InlineData("14sp1", "TIAP14.1", "Portal V14.1")]
    public void Lookup_never_applies_the_minor_update_rule_to_v15_1_or_v14_sp1(string releaseKey, string key, string folder)
    {
        string root = Path.Combine(scratch, "program-files");
        string candidate = Directory.CreateDirectory(Path.Combine(root, "Siemens", "Automation", folder)).FullName;
        var machine = new TiaInstallRoot.MachineView(null, name => name == key ? new[] { (string?)candidate } : Array.Empty<string?>(),
            () => new[] { key }, new[] { root });
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(null, null),
            TiaInstallRoot.Find(TiaVersionCatalog.Get(releaseKey), Existing, machine));
        Assert.False(TiaInstallRoot.IsReleaseFolder(TiaVersionCatalog.Get(releaseKey), folder));
    }

    [Fact]
    public void Help_lookup_accepts_a_v21_1_folder_named_by_tia_portal_location_for_v21_1_only()
    {
        string install = Directory.CreateDirectory(Path.Combine(scratch, "Portal V21.1", "Help")).Parent!.FullName;
        Environment.SetEnvironmentVariable("TiaPortalLocation", install);
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(install, "environment"), TiaInstallRoot.Find("21.1"));
        Assert.NotEqual("environment", TiaInstallRoot.Find("21").Source);
        Assert.NotEqual("environment", TiaInstallRoot.Find("20").Source);
    }

    // The shared candidate order (OpennessEnvironment.InstallCandidates) that readiness, the runtime resolver and the Workbench walk.
    [Fact]
    public void Shared_enumeration_lists_the_candidates_in_lookup_order_and_reads_update_keys_last()
    {
        string root = Path.Combine(scratch, "program-files");
        string update = Directory.CreateDirectory(Path.Combine(root, "Siemens", "Automation", "Portal V21.3")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "Siemens", "Automation", "Portal V21.1"));
        var keysRead = 0;
        var machine = new TiaMcp.Shared.OpennessEnvironment.InstallMachine(@"E:\Env", key => key switch {
            "TIAP21" => new[] { (string?)@"R:\Exact", null },
            "TIAP21_2" => new[] { (string?)@"R:\Update2" },
            "TIAP21.4" => new[] { (string?)@"R:\Update4" },
            _ => new string?[] { @"R:\Wrong" } }, () => { keysRead++; return new[] { "TIAP21.1", "TIAP20.1", "TIAP21_2", "TIAP21", "TIAP21.4" }; }, new[] {
                root });
        var candidates = TiaMcp.Shared.OpennessEnvironment.InstallCandidates("21", 21, "Portal V21", machine).ToList();
        Assert.Equal(new (string?, string)[] {
            (@"E:\Env", "environment"), (@"R:\Exact", "registry"), (null, "registry"),
            (Path.Combine(root, "Siemens", "Automation", "Portal V21"), "default-folder"),
            (@"R:\Update4", "registry"), (@"R:\Update2", "registry"), (update, "default-folder") },
            candidates.Select(c => (c.Key, c.Value)));
        keysRead = 0;
        Assert.Equal(@"E:\Env", TiaMcp.Shared.OpennessEnvironment.InstallCandidates("21", 21, "Portal V21", machine).First().Key);
        Assert.Equal(0, keysRead);
        // V15.1 reads TIAP15_1 and its own folder only: no minor-update key or folder.
        Assert.Equal(new (string?, string)[] { (@"E:\Env", "environment"), (@"R:\Wrong", "registry"),
            (Path.Combine(root, "Siemens", "Automation", "Portal V15_1"), "default-folder") },
            TiaMcp.Shared.OpennessEnvironment.InstallCandidates("15.1", 15, "Portal V15_1", machine).Select(c => (c.Key, c.Value)));
    }

    // TiaPortalLocation naming a newer installation (Portal V18 ships PublicAPI\V17 with the original 17.0.0.0 identity) is never a
    // candidate for V17: the exact V17 installation from the registry wins in readiness, the runtime resolver and the shared order.
    [Fact]
    public void Environment_naming_a_newer_installation_with_an_older_compatibility_api_is_not_a_candidate()
    {
        var v17 = TiaVersionCatalog.Get("17");
        string newer = Path.Combine(scratch, "Portal V18");
        EmitApi(Path.Combine(newer, "PublicAPI", "V17", "net48"), "Siemens.Engineering", "17.0.0.0");
        string exact = Path.Combine(scratch, "Portal V17");
        EmitApi(Path.Combine(exact, "PublicAPI", "V17", "net48"), "Siemens.Engineering", "17.0.0.0");
        Assert.True(v17.HasOwnApi(newer));
        IReadOnlyList<string?> Paths(string key) => key == "TIAP17" ? new[] { (string?)exact } : Array.Empty<string?>();
        var machine = new TiaMcp.Shared.OpennessEnvironment.InstallMachine(newer, Paths, Array.Empty<string>, Array.Empty<string>());
        Assert.Equal(exact, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, v17, machine));
        // Readiness (FoundationPassiveDiagnostics.FindTiaInstallation) applies the same environment rule before the API identity.
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(exact, "registry"), TiaInstallRoot.Find(v17,
            (path, source) => TiaMcp.Shared.OpennessEnvironment.NamesRelease(path, source, "17") && path != null && v17.HasOwnApi(path) ? path : null,
            new TiaInstallRoot.MachineView(newer, Paths, Array.Empty<string>, Array.Empty<string>())));
        Assert.False(TiaMcp.Shared.OpennessEnvironment.NamesRelease(newer, "environment", "17"));
        // Only the environment candidate is checked; a path naming the same major (including a minor update) or no version passes.
        Assert.True(TiaMcp.Shared.OpennessEnvironment.NamesRelease(newer, "registry", "17"));
        foreach (string location in new[] { exact, Path.Combine(scratch, "Portal V17.1"), Path.Combine(scratch, "custom") })
            Assert.True(TiaMcp.Shared.OpennessEnvironment.NamesRelease(location, "environment", "17"), location);
        // "Portal V21.1" names release 21.1 and "Portal V21.2", which has no release row, names 21.
        Assert.False(TiaMcp.Shared.OpennessEnvironment.NamesRelease(@"C:\Siemens\Portal V21.1", "environment", "21"));
        Assert.True(TiaMcp.Shared.OpennessEnvironment.NamesRelease(@"C:\Siemens\Portal V21.1", "environment", "21.1"));
        Assert.True(TiaMcp.Shared.OpennessEnvironment.NamesRelease(@"C:\Siemens\Portal V21.2", "environment", "21"));
        var sameMajor = new TiaMcp.Shared.OpennessEnvironment.InstallMachine(exact, _ => Array.Empty<string?>(), Array.Empty<string>,
            Array.Empty<string>());
        Assert.Equal(exact, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, v17, sameMajor));
    }

    // The readiness lookup itself, through the process-wide TiaPortalLocation (this collection runs alone): Portal V18 carrying a
    // V17 compatibility API is not the V17 installation.
    [Fact]
    public void Readiness_lookup_does_not_take_tia_portal_location_naming_a_newer_installation()
    {
        string newer = Path.Combine(scratch, "Portal V18");
        EmitApi(Path.Combine(newer, "PublicAPI", "V17", "net48"), "Siemens.Engineering", "17.0.0.0");
        Environment.SetEnvironmentVariable("TiaPortalLocation", newer);
        Assert.NotEqual(newer, FoundationPassiveDiagnostics.FindTiaInstallation("17").Path);
    }

    // The host's API directory from TiaPortalLocation (no --public-api, no --tia-portal-location) follows the same rule: Portal V18 is
    // not used as the V17 API directory; Portal V17 is.
    [Fact]
    public void Host_options_ignore_tia_portal_location_naming_another_major_version()
    {
        string newer = Path.Combine(scratch, "Portal V18");
        EmitApi(Path.Combine(newer, "PublicAPI", "V17", "net48"), "Siemens.Engineering", "17.0.0.0");
        string exact = Path.Combine(scratch, "Portal V17");
        string exactApi = Path.Combine(exact, "PublicAPI", "V17", "net48");
        EmitApi(exactApi, "Siemens.Engineering", "17.0.0.0");
        Environment.SetEnvironmentVariable("TiaPortalLocation", newer);
        var options = HostOptions.Parse(new[] { "--release-key", "17" }, AppContext.BaseDirectory);
        Assert.False(options.ApiDirectory.StartsWith(newer, StringComparison.OrdinalIgnoreCase), options.ApiDirectory);
        Assert.NotEqual("environment", options.ApiDirectorySource);
        Environment.SetEnvironmentVariable("TiaPortalLocation", exact);
        options = HostOptions.Parse(new[] { "--release-key", "17" }, AppContext.BaseDirectory);
        Assert.Equal(exactApi, options.ApiDirectory);
        Assert.Equal("environment", options.ApiDirectorySource);
    }

    // The runtime assembly resolver (Engineering) uses the same lookup with the API identity rule: an update without its own release
    // (V21.2) serves V21 through the PublicAPI\V21 compatibility API, never through its native API, and never for another release.
    [Fact]
    public void Runtime_resolver_finds_an_unregistered_update_by_its_minor_update_key_and_api_identity()
    {
        string compatible = Path.Combine(scratch, "Portal V21.2");
        CopyCompatibilityApi(compatible);
        string native = Path.Combine(scratch, "Portal V21_3");
        EmitApi(ApiDirectory(native), "Siemens.Engineering.Base", "21.3.0.0");
        Assert.Equal(compatible, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, V21, Machine("TIAP21_2", compatible)));
        Assert.Null(TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, V21, Machine("TIAP21_3", native)));
        Assert.Null(TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, TiaVersionCatalog.Get("20"), Machine("TIAP21_2", compatible)));
        Assert.Null(TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, V211, Machine("TIAP21_2", compatible)));
        // The explicit --tia-portal-location stays unconditional except for a folder of another release of this major.
        Assert.Equal(native, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(native, V21, Machine("TIAP21_2", compatible)));
    }

    // Fails before issue #31's identity rule reached the runtime resolver: TiaPortalLocation naming V21 with only the native V21.1 API
    // in PublicAPI\V21 was taken as the V21 installation.
    [Fact]
    public void Runtime_probe_refuses_a_v21_folder_whose_api_is_the_native_v21_1_identity()
    {
        string install = Path.Combine(scratch, "Portal V21.1");
        EmitApi(ApiDirectory(install), "Siemens.Engineering.Base", "21.1.0.0");
        string previousRelease = TiaMcp.Logic.Siemens.Engineering.ReleaseKey;
        string? previousOverride = TiaMcp.Logic.Siemens.Engineering.TiaPortalLocationOverride;
        try
        {
            TiaMcp.Logic.Siemens.Engineering.ReleaseKey = "21";
            TiaMcp.Logic.Siemens.Engineering.TiaPortalLocationOverride = null;
            Environment.SetEnvironmentVariable("TiaPortalLocation", install);
            var probe = TiaMcp.Logic.Siemens.Engineering.ProbeOpennessAssemblies();
            Assert.NotEqual(install, probe.InstallPath);
        }
        finally
        {
            TiaMcp.Logic.Siemens.Engineering.ReleaseKey = previousRelease;
            TiaMcp.Logic.Siemens.Engineering.TiaPortalLocationOverride = previousOverride;
        }
    }

    // A release verified on a real machine wins over V21.1 until V21.1 is verified too; alone, V21.1 is selected.
    [Theory]
    [InlineData("TIAP21", "21")]
    [InlineData("TIAP21.1", "21.1")]
    [InlineData("TIAP21.1 TIAP21", "21")]
    [InlineData("TIAP21.1 TIAP20", "20")]
    [InlineData("TIAP21.2", "21")]
    [InlineData("TIAP14 TIAP15_1", "15.1")]
    [InlineData("TIAP14", "14sp1")]
    [InlineData("TIAP13 TIAP12", "13")]
    [InlineData("WINCC", null)]
    public void Registry_names_resolve_to_the_exact_release(string names, string? key)
        => Assert.Equal(key, TiaMcp.Logic.Siemens.Engineering.HighestRelease(names.Split(' ')));

    // The _InstalledSW subkeys of a real V21.1-only machine: no plain TIAP21, and a leftover TIAP12 of an unsupported release.
    private static readonly string[] RealV211Keys = { "Global", "HMIRTM_V11_x64", "HVWebAppService", "ProjectServer", "ProSave", "TIAAdminV3", "TIAP12",
        "TIAP21.1", "UMC64" };

    [Fact]
    public void A_v21_1_only_machine_resolves_to_release_21_1_and_never_to_21()
    {
        Assert.Equal("21.1", TiaMcp.Logic.Siemens.Engineering.HighestRelease(RealV211Keys));
        string install = Path.Combine(scratch, "Portal V21.1");
        EmitV211(install);
        var machine = new TiaMcp.Shared.OpennessEnvironment.InstallMachine(null,
            key => key == "TIAP21.1" ? new[] { (string?)install } : Array.Empty<string?>(), () => RealV211Keys, Array.Empty<string>());
        Assert.Equal(install, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, V211, machine));
        Assert.Null(TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, V21, machine));
    }

    // The Path values below TIAP21.1 are not confirmed. A leftover with a usable Path never hides the supported release.
    [Fact]
    public void A_leftover_version_never_hides_a_supported_release_without_a_usable_path()
    {
        string[] names = RealV211Keys.Where(name => name.StartsWith("TIAP", StringComparison.Ordinal)).ToArray();
        Assert.Equal("21.1", TiaMcp.Logic.Siemens.Engineering.InstalledRelease(new[] { "TIAP12" }, names));
        Assert.Equal("21.1", TiaMcp.Logic.Siemens.Engineering.InstalledRelease(new[] { "TIAP12", "TIAP21.1" }, names));
        Assert.Equal("20", TiaMcp.Logic.Siemens.Engineering.InstalledRelease(new[] { "TIAP20" }, names));
        Assert.Equal("12", TiaMcp.Logic.Siemens.Engineering.InstalledRelease(new[] { "TIAP12" }, new[] { "TIAP12" }));
        Assert.Null(TiaMcp.Logic.Siemens.Engineering.InstalledRelease(Array.Empty<string>(), names));
    }

    [Fact]
    public void An_unregistered_minor_update_is_detected_as_its_base_release()
    {
        Assert.Equal("21", TiaMcp.Logic.Siemens.Engineering.HighestRelease(new[] { "TIAP21.2", "TIAP20" }));
        string? previousOverride = TiaMcp.Logic.Siemens.Engineering.TiaPortalLocationOverride;
        try
        {
            foreach (var (folder, key) in new[] { ("Portal V14", "14sp1"), ("Portal V15_1", "15.1"), ("Portal V16", "16"), ("Portal V17", "17"),
                ("Portal V18", "18"), ("Portal V19", "19"), ("Portal V20", "20"), ("Portal V21", "21"), ("Portal V21.1", "21.1"), ("Portal V21.2", "21"),
                ("Portal V13", "13") })
            {
                TiaMcp.Logic.Siemens.Engineering.TiaPortalLocationOverride = Path.Combine(@"C:\Siemens", folder);
                Assert.Equal(key, TiaMcp.Logic.Siemens.Engineering.DetectReleaseKey());
            }
        }
        finally { TiaMcp.Logic.Siemens.Engineering.TiaPortalLocationOverride = previousOverride; }
    }

    [Theory]
    [InlineData(@"C:\Siemens\Portal V21", "21")]
    [InlineData(@"C:\Siemens\Portal V21.1", "21.1")]
    [InlineData(@"C:\Siemens\Portal V21_1\PublicAPI", "21_1")]
    [InlineData(@"C:\Siemens\Portal V18\PublicAPI\V17\net48", "17")]
    [InlineData(@"C:\V2021\custom", null)]
    public void Path_version_text_keeps_the_minor_update(string path, string? version)
        => Assert.Equal(version, TiaMcp.Shared.OpennessEnvironment.PathVersionText(path));

    [Fact]
    public void Two_releases_of_one_major_find_their_own_installation()
    {
        string exact = Path.Combine(scratch, "Portal V21");
        EmitApi(ApiDirectory(exact), "Siemens.Engineering.Base", "21.0.0.0");
        string native = Path.Combine(scratch, "Portal V21.1");
        EmitV211(native);
        var machine = new TiaMcp.Shared.OpennessEnvironment.InstallMachine(null, key => key switch {
            "TIAP21" => new[] { (string?)exact }, "TIAP21.1" => new[] { (string?)native }, _ => Array.Empty<string?>() },
            () => new[] { "TIAP21", "TIAP21.1" }, Array.Empty<string>());
        Assert.Equal(exact, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, TiaVersionCatalog.Get("21"), machine));
        Assert.Equal(native, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(null, V211, machine));
    }

    [Theory]
    [InlineData("21", "21", "exe built for V21, machine has V21", null)]
    [InlineData("21.1", "21.1", "exe built for V21.1, machine has V21.1", null)]
    [InlineData("21", "21.1", "exe built for V21, machine has V21.1", "21.1")]
    [InlineData("21.1", "21", "exe built for V21.1, machine has V21", "21")]
    public void Doctor_compares_exact_releases_of_one_major(string compiled, string detected, string detail, string? sibling)
    {
        var lookups = new List<string>();
        var check = TiaMcp.Shared.Runtime.EnvironmentDoctor.ReleaseVersionMatch(compiled, detected, key => { lookups.Add(key); return null; });
        Assert.Equal(detail, check.DetailEn);
        Assert.Equal(sibling == null, check.Ok);
        Assert.Equal(sibling == null ? Array.Empty<string>() : new[] { sibling }, lookups);
    }

    private static string? Existing(string? path, string source) => path != null && Directory.Exists(path) ? path : null;

    private static AssemblyName Identity(string file, string version) => new(Path.GetFileNameWithoutExtension(file)) { Version = new Version(version) };

    private static string ApiDirectory(string install) => Path.Combine(install, "PublicAPI", "V21", "net48");

    private static string CopyCompatibilityApi(string install) => CopyFixture(CompatibilityApi, "2101.0.147.1", install);

    // Copies a compiled fixture after checking it carries the real identity: 21.0.0.0 and the given file version resource.
    private static string CopyFixture(string fixture, string fileVersion, string install)
    {
        Assert.Equal(fileVersion, FileVersionInfo.GetVersionInfo(fixture).FileVersion);
        Assert.Equal(new Version(21, 0, 0, 0), AssemblyName.GetAssemblyName(fixture).Version);
        string api = Directory.CreateDirectory(ApiDirectory(install)).FullName;
        File.Copy(fixture, Path.Combine(api, "Siemens.Engineering.Base.dll"));
        return api;
    }

    // A real assembly with only an identity (no file version resource): what the identity rule reads, without loading it.
    private static string EmitApi(string directory, string name, string version)
    {
        Directory.CreateDirectory(directory);
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = new Version(version) }, typeof(object).Assembly);
        builder.DefineDynamicModule(name);
        builder.Save(Path.Combine(directory, name + ".dll"));
        return directory;
    }
}
