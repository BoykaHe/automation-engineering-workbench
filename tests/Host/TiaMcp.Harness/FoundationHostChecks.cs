using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

// The net48 harness cannot load the net10 host. Exercise its published process
// through the same transport client used by release validation instead.
internal static class FoundationHostChecks
{
    private static string Root => HostPortRunner.RepositoryRoot();
    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    internal static int Run(Assembly engine, string? apiDirectory, bool stdioOnly = false)
    {
        string release = Program.ReleaseKey(engine);
        string output = Path.Combine(Root, "bin-build", "foundation-host-check-" + Guid.NewGuid().ToString("N"));
        string host = Path.Combine(Program.HostDirectory(engine), "TiaMcp.FoundationHost.exe");
        string workerArgs;
        if (release == "20" || release == "21")
        {
            string apiRoot = Environment.GetEnvironmentVariable("TIA_MCP_TEST_PUBLIC_API_ROOT") ?? Path.Combine(Root, "sdk");
            if (apiDirectory != null)
            {
                var directory = new DirectoryInfo(apiDirectory);
                while (directory.Name != "TIA_V" + release + "_PublicAPI" && directory.Parent != null)
                    directory = directory.Parent;
                apiRoot = directory.Parent?.FullName ?? Path.GetFullPath(apiDirectory);
            }
            string fixture = Path.Combine(TiaMcp.Tests.Shared.TestPaths.ReleaseOutputUnder(
                Path.Combine(Root, "bin-build", "merge-check", "plc-fixtures", "sdk"), "TiaMcp.PlcWorker", release, "Release"),
                "TiaMcp.PlcWorker." + release + ".exe");
            workerArgs = " --plc-worker --plc-sdk-worker " + Quote(release + "=" + fixture) + " --public-api-root " + Quote(apiRoot);
        }
        else
        {
            workerArgs = " --fixture " + Quote(Path.Combine(Root,
                TiaMcp.Tests.Shared.TestPaths.ProjectOutput("TiaMcp.WorkerChannel.TransportFixture", "Release"),
                "TiaMcp.WorkerChannel.TransportFixture.exe"));
        }
        return Process(TiaMcp.ReleaseTool.PythonResolver.ForScript(),
            Quote(Path.Combine(Root, "eng", "scripts", "checks", "Test-FoundationTransport.py")) + " --releases " + release
            + " --host-exe " + Quote(host) + workerArgs
            + " --output " + Quote(output) + " --temp-root " + Quote(Path.Combine(output, "transport-temp"))
            + (stdioOnly ? " --stdio-only" : ""));
    }

    internal static int Suites(string suite) => Process("dotnet", "run --project " + Quote(Path.Combine(Root, "eng", "release"))
        + " -c Release --no-build -- test-suites -Suite " + suite
        + (Environment.GetEnvironmentVariable("TIA_MCP_CHECK_NO_BUILD") == "1"
            ? " -NoBuild -Shards 1 -MaxParallelism 1 -ResultsDirectory " + Quote(Path.Combine(Root, "bin-build", "harness-suites-" + Guid.NewGuid().ToString("N"))) : "")
        + " -DotnetArg=--disable-build-servers -DotnetArg=-m:1 -DotnetArg=-nodeReuse:false"
        + " -DotnetArg=-p:UseSharedCompilation=false -DotnetArg=-p:NuGetAudit=false");

    private static int Process(string executable, string arguments)
    {
        using var process = System.Diagnostics.Process.Start(new ProcessStartInfo(executable, arguments) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root,
            RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Could not start Foundation host checks.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Console.Write(output.GetAwaiter().GetResult());
        Console.Error.Write(errors.GetAwaiter().GetResult());
        return process.ExitCode;
    }
}
