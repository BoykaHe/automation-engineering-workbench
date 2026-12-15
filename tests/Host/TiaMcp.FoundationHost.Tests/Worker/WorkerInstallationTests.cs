using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using TiaMcp.McpSdk;
using TiaMcp.Tests.Shared;
using TiaMcp.Versioning;
using Xunit;

namespace TiaMcp.FoundationHost.Tests;

// HOTFIX-API-DIR: a worker starts with the installation that readiness reports. In 4.0.0-4.6.0 a host without --public-api,
// --tia-portal-location and TiaPortalLocation reported a healthy installation as ready and then refused every worker start.
// The collection runs alone because the cases set the process-wide TiaPortalLocation.
[Collection(BundleSelectionCollection.Name)]
public sealed class WorkerInstallationTests : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "worker-installation-" + Guid.NewGuid().ToString("N"));
    private readonly string? previousLocation = Environment.GetEnvironmentVariable("TiaPortalLocation");

    public static IEnumerable<object[]> Releases() => TiaVersionCatalog.All.Select(release => new object[] { release.Key });

    public WorkerInstallationTests() => Environment.SetEnvironmentVariable("TiaPortalLocation", null);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TiaPortalLocation", previousLocation);
        for (int attempt = 0; Directory.Exists(scratch); attempt++)
            try { Directory.Delete(scratch, true); }
            catch (Exception error) when (attempt < 50 && error is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
    }

    // The real host process without a location option. TIA Portal is installed only after the host has started, so nothing the host
    // read at its start names the directory: the first call must look it up.
    [Theory, MemberData(nameof(Releases))]
    public void A_host_without_a_location_starts_the_worker_in_the_installation_found_at_the_first_call(string release)
    {
        string install = Path.Combine(scratch, TiaVersionCatalog.Get(release).InstallFolder), log = Path.Combine(scratch, "fixture.jsonl");
        string worker = FixtureWorker(release);
        var start = new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(typeof(WorkerClient).Assembly.Location)!, "TiaMcp.FoundationHost.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "--bundle-root", TestPaths.RepositoryRoot(AppContext.BaseDirectory), "--release-key", release,
            "--worker-exe", worker, "--transport", "stdio", "--profile", "full", "--logging", "0" }) start.ArgumentList.Add(argument);
        start.Environment["TiaPortalLocation"] = install;
        start.Environment["TIA_FIXTURE_LOG"] = log;
        start.Environment["TIA_MCP_DATA_DIRECTORY"] = Directory.CreateDirectory(Path.Combine(scratch, "data")).FullName;
        using var host = Process.Start(start)!;
        try
        {
            host.ErrorDataReceived += (_, _) => { };
            host.BeginErrorReadLine();
            JsonObject Rpc(int id, string method, JsonObject parameters)
            {
                host.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }
                    .ToJsonString());
                while (host.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult() is { } line)
                    if (JsonNode.Parse(line) is JsonObject reply && (int?)reply["id"] == id) return reply;
                throw new IOException("The host closed its output.");
            }
            Rpc(1, "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "worker-installation", ["version"] = "1" } });
            host.StandardInput.WriteLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            string api = Install(install, release);
            var answer = Rpc(2, "tools/call", new JsonObject { ["name"] = "ListPortalProcessProjects", ["arguments"] = new JsonObject() });
            Assert.True(File.Exists(log), "No worker was started: " + answer.ToJsonString());
            var started = JsonNode.Parse(File.ReadLines(log).First())!;
            Assert.Equal(api, (string?)started["args"]![2]);
        }
        finally
        {
            host.StandardInput.Close();
            if (!host.WaitForExit(15000)) { host.Kill(); host.WaitForExit(); }
        }
    }

    // FindTiaInstallation on a simulated machine: its registry or default folder holds the installation, or neither does.
    private FoundationPassiveDiagnostics.InstallationLocation Find(string release, string machine, string install)
    {
        string root = Path.Combine(scratch, "program-files");
        string key = "TIAP" + (TiaMcp.Adapters.Contracts.TiaRelease.Find(release)!.RegistrySuffix);
        var view = new TiaInstallRoot.MachineView(Environment.GetEnvironmentVariable("TiaPortalLocation"),
            name => machine == "registry" && name == key ? new[] { (string?)install } : Array.Empty<string?>(),
            () => machine == "registry" ? new[] { key } : Array.Empty<string>(), new[] { root });
        return FoundationPassiveDiagnostics.FindTiaInstallation(release, view);
    }

    private HostOptions Options(string release, string machine, string install, params string[] more)
    {
        var options = HostOptions.Parse(new[] { "--bundle-root", TestPaths.RepositoryRoot(AppContext.BaseDirectory), "--release-key", release }
            .Concat(more).ToArray(), AppContext.BaseDirectory);
        options.InstallationProbe = key => Find(key, machine, install);
        return options;
    }

    private static JsonObject Readiness(HostOptions options)
    {
        var (directory, source) = SharedReleaseHost.ReadinessInstallation(options);
        return FoundationPassiveDiagnostics.Readiness(options.ReleaseKey, directory, source, options.InstallationProbe, () => true);
    }

    public static IEnumerable<object[]> Machines() => TiaVersionCatalog.All.SelectMany(release =>
        new[] { "registry", "default-folder", "environment", "none" }.Select(machine => new object[] { release.Key, machine }));

    [Theory, MemberData(nameof(Machines))]
    public void The_worker_directory_is_the_one_readiness_reports(string release, string machine)
    {
        var row = TiaVersionCatalog.Get(release);
        string install = machine == "default-folder" ? Path.Combine(scratch, "program-files", "Siemens", "Automation", row.InstallFolder)
            : Path.Combine(scratch, machine, row.InstallFolder);
        string? api = machine == "none" ? null : Install(install, release);
        if (machine == "environment") Environment.SetEnvironmentVariable("TiaPortalLocation", install);
        var options = Options(release, machine, install);
        var report = Readiness(options);
        using var worker = SharedReleaseHost.CreateWorker(options);
        var location = worker.ApiLocation();
        Assert.Equal(api != null, (bool)report["ready"]!);
        Assert.Equal(api, location.Path);
        Assert.Equal((string?)report["environment"]!["installSource"], location.Source);
        Assert.Equal(machine == "none" ? null : machine, location.Source);
        if ((string?)report["environment"]!["tiaInstallPath"] is { } reported) Assert.Equal(api, row.FindApiDirectory(reported));
        using var doctor = new HostDoctorProbe(options);
        if (api != null) Assert.Equal(release, doctor.DetectedRelease);
    }

    // What the user configured is never replaced: a folder without the API, a missing folder and the folder of the other release.
    [Theory]
    [InlineData("empty")]
    [InlineData("missing")]
    public async Task An_explicit_wrong_location_is_refused_although_an_installation_exists(string folder)
    {
        string install = Path.Combine(scratch, "registry", "Portal V21"), wrong = Path.Combine(scratch, folder);
        Install(install, "21");
        if (folder == "empty") Directory.CreateDirectory(wrong);
        var options = Options("21", "registry", install, "--tia-portal-location", wrong, "--worker-exe", FixtureWorker("21"));
        var report = Readiness(options);
        Assert.False((bool)report["ready"]!);
        Assert.Equal("host-option", (string?)report["environment"]!["installSource"]);
        Assert.Contains("in the folder this server was started with", (string?)report["cause"]);
        var refusal = await Refusal(options);
        Assert.Equal(("before-operation", "environment"), (refusal.Condition, refusal.Category));
        Assert.Contains("apiSource=\"host-option\"", refusal.Facts);
        Assert.DoesNotContain(scratch, refusal.Facts);
        var machine = new TiaMcp.Shared.OpennessEnvironment.InstallMachine(null, _ => new[] { (string?)install }, () => new[] { "TIAP21" },
            Array.Empty<string>());
        Assert.NotEqual(install, TiaMcp.Logic.Siemens.Engineering.FindInstallPath(wrong, TiaVersionCatalog.Get("21"), machine));
    }

    // The explicit folder gets its API only after the host has started: the worker start looks again, as readiness does.
    [Theory, MemberData(nameof(Releases))]
    public void An_explicit_location_is_checked_again_at_each_worker_start(string release)
    {
        string install = Path.Combine(scratch, "explicit", TiaVersionCatalog.Get(release).InstallFolder);
        var options = Options(release, "none", "", "--tia-portal-location", install, "--worker-exe", FixtureWorker(release));
        using var worker = SharedReleaseHost.CreateWorker(options);
        Assert.Null(worker.ApiLocation().Path);
        Assert.False((bool)Readiness(options)["ready"]!);
        string api = Install(install, release);
        Assert.True((bool)Readiness(options)["ready"]!);
        Assert.Equal((api, "host-option"), (worker.ApiLocation().Path, worker.ApiLocation().Source));
    }

    // The fix names what selected the wrong folder. Setting TiaPortalLocation would change nothing while the option is present.
    [Fact]
    public async Task A_wrong_explicit_location_is_fixed_by_correcting_or_removing_the_option()
    {
        var options = Options("21", "none", "", "--tia-portal-location", Path.Combine(scratch, "missing"), "--worker-exe", FixtureWorker("21"));
        var report = Readiness(options);
        Assert.Contains("or remove it", (string?)report["recommendedFix"]);
        Assert.Contains("--tia-portal-location", (string?)report["recommendedFix"]);
        Assert.Contains("--tia-portal-location", (string?)report["recommendedFixZh"]);
        Assert.DoesNotContain("set TiaPortalLocation", (string?)report["recommendedFix"]);
        Assert.Contains((string)report["recommendedFix"]!, (await Refusal(options)).Message);
    }

    [Theory, InlineData("option"), InlineData("environment")]
    public async Task A_configured_folder_deleted_while_the_host_runs_is_an_environment_problem(string configured)
    {
        string install = Path.Combine(scratch, configured, "Portal V21");
        Install(install, "21");
        if (configured == "environment") Environment.SetEnvironmentVariable("TiaPortalLocation", install);
        var options = Options("21", "none", "", configured == "option" ? ["--tia-portal-location", install, "--worker-exe", FixtureWorker("21")]
            : ["--worker-exe", FixtureWorker("21")]);
        Assert.NotEqual("", options.ApiDirectory);
        Directory.Delete(install, true);
        var refusal = await Refusal(options);
        Assert.Equal(("before-operation", "environment"), (refusal.Condition, refusal.Category));
        Assert.Contains(configured == "option" ? "--tia-portal-location" : "the TiaPortalLocation environment variable", refusal.Message);
    }

    [Fact]
    public async Task Without_an_installation_the_refusal_is_an_environment_problem_with_its_fix()
    {
        var refusal = await Refusal(Options("21", "none", "", "--worker-exe", FixtureWorker("21")));
        Assert.Equal(("before-operation", "environment"), (refusal.Condition, refusal.Category));
        Assert.Contains("were not found. Install TIA Portal V21", refusal.Message);
        Assert.Contains("请安装 TIA Portal V21", refusal.Message);
        Assert.Contains("startStage=\"api-directory\"", refusal.Facts);
        Assert.Contains("apiSource=\"none\"", refusal.Facts);
    }

    [Fact]
    public async Task Release_21_on_a_machine_with_only_v21_1_is_refused_with_the_other_key()
    {
        string install = Path.Combine(scratch, "program-files", "Siemens", "Automation", "Portal V21.1");
        Install(install, "21.1");
        var options = Options("21", "default-folder", install, "--worker-exe", FixtureWorker("21"));
        var refusal = await Refusal(options);
        Assert.Equal(("release-mismatch", "release-mismatch"), (refusal.Condition, refusal.Category));
        Assert.Contains("--release-key 21.1", refusal.Message);
        Assert.Equal("(select release key 21.1)", (string?)Readiness(options)["recommendedNextTool"]);
    }

    private static async Task<(string? Condition, string? Category, string? Message, string Facts)> Refusal(HostOptions options)
    {
        using var worker = SharedReleaseHost.CreateWorker(options);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => worker.Call("ReadState", new JsonObject(), CancellationToken.None));
        var body = FoundationV4Result.Failure(options.ReleaseKey, "GetSessionState", "fixture", false, false, null, error).Structured()!;
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]!["code"]);
        Assert.Equal("not-started", (string?)body["meta"]!["execution"]);
        return ((string?)body["error"]!["details"]!["condition"], (string?)body["error"]!["details"]!["reasonCategory"],
            (string?)body["error"]!["message"], TiaMcpServer.ModelContextProtocol.InvocationJournal.FailureFacts(error));
    }

    private string FixtureWorker(string release)
    {
        const string name = "TiaMcp.WorkerChannel.TransportFixture.exe";
        string source = Path.GetDirectoryName(TestPaths.WorkerFixture("TiaMcp.WorkerChannel.TransportFixture", name))!;
        string target = Directory.CreateDirectory(Path.Combine(scratch, "worker")).FullName;
        foreach (string file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(target, "TiaMcp.Adapter." + release + ".dll"), "offline fixture identity");
        return Path.Combine(target, name);
    }

    // An installation of one release as the lookup reads it: its own core assembly with the release's identity. Returns the API folder.
    private static string Install(string root, string release)
    {
        var row = TiaVersionCatalog.Get(release);
        string folder = Path.Combine(root, "PublicAPI", row.ApiFolder);
        if (row.MajorVersion >= 21) folder = Path.Combine(folder, "net48");
        Directory.CreateDirectory(folder);
        string name = Path.GetFileNameWithoutExtension(row.ApiAssembly);
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = new Version(row.ApiVersion) }, typeof(object).Assembly);
        builder.DefineDynamicModule(name);
        builder.Save(Path.Combine(folder, row.ApiAssembly));
        return folder;
    }
}
