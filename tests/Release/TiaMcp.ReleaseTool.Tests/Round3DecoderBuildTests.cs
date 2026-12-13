using System.Text.Json.Nodes;
using TiaMcp.BuildCommon;
using TiaMcp.Tests.Shared;
using TiaMcp.Logic.ModelContextProtocol;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class Round3DecoderBuildTests
{
    private static Options Args(params string[] args) => Options.Parse(args, new HashSet<string>());

    [Fact]
    public void Release_and_check_builds_share_explicit_configuration_without_PATH_fallback()
    {
        var fromEnvironment = ReleaseCommands.DecoderPythonOptions(Args(), name => name == ReleaseCommands.DecoderPythonVariable ? "configured-python.exe" : null);
        Assert.Equal("configured-python.exe", fromEnvironment.Get("Python"));
        var explicitChoice = ReleaseCommands.DecoderPythonOptions(Args("-Python", "explicit-python.exe"), _ => "other-python.exe");
        Assert.Equal("explicit-python.exe", explicitChoice.Get("Python"));
        var error = Assert.Throws<ReleaseException>(() => ReleaseCommands.DecoderPythonOptions(Args(), _ => null));
        Assert.Contains(ReleaseCommands.DecoderPythonVariable, error.Message);
        Assert.Contains(DecoderRuntime.Version, error.Message);
        Assert.Contains("No PATH fallback", error.Message);
    }

    [Theory]
    [InlineData("decoder", "normal", "test", "decoder")]
    [InlineData(" ", "normal", "test", "normal")]
    [InlineData(null, "", "test", "test")]
    public void Decoder_options_select_the_first_nonempty_configuration(string? decoder, string normal, string test, string expected)
    {
        string? Read(string key) => key switch
        {
            ReleaseCommands.DecoderPythonVariable => decoder,
            "PYTHON" => normal,
            "TIA_MCP_TEST_PYTHON" => test,
            _ => throw new InvalidOperationException("Decoder must not inspect " + key)
        };
        Assert.Equal(expected, ReleaseCommands.DecoderPythonOptions(Args("-Python="), Read).Get("Python"));
        Assert.Equal("chosen", ReleaseCommands.DecoderPythonOptions(Args("-Python", "chosen"), Read).Get("Python"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToolsList_uses_the_selected_python_even_without_a_PATH_interpreter(bool useOption)
    {
        using var tree = new StaticTree();
        string python = ReleaseCommands.DecoderPythonOptions(Args()).Get("Python")!;
        string missing = Path.Combine(tree.Root, "missing.exe");
        var environment = new Dictionary<string, string?>
        {
            ["PATH"] = tree.Root, [ReleaseCommands.DecoderPythonVariable] = useOption ? missing : python,
            ["PYTHON"] = null, ["TIA_MCP_TEST_PYTHON"] = null
        };
        var command = new List<string> { typeof(ReleaseCommands).Assembly.Location, "check-tools-list" };
        if (useOption) command.AddRange(["-Python", python]);
        var result = ProcessRunner.Run(ReleaseCommands.Dotnet, command, Repository.FindRoot(), environment);
        Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
        Assert.Contains("0 unexplained differences", result.StandardOutput);
    }

    [Fact]
    public void Script_search_skips_empty_current_invalid_and_WindowsApps_entries_in_directory_order()
    {
        using var tree = new StaticTree();
        string name = OperatingSystem.IsWindows() ? "python.exe" : "python";
        string Interpreter(string folder, string file)
        {
            string directory = Directory.CreateDirectory(Path.Combine(tree.Root, folder)).FullName;
            File.Copy(Environment.ProcessPath!, Path.Combine(directory, file));
            return directory;
        }
        string alias = Interpreter("wInDoWsApPs", name);
        string current = Interpreter("current", name);
        string firstName = OperatingSystem.IsWindows() ? name : "python3";
        string first = Interpreter("first", firstName);
        string last = Interpreter("last", name);
        tree.Write("empty/" + name, "");
        string path = string.Join(Path.PathSeparator, "", ".", alias, Path.Combine(tree.Root, "empty"), first, last);
        string? Read(string key) => key == "PATH" ? path : null;
        Assert.Equal(Path.Combine(first, firstName), PythonResolver.ForScript(environment: Read));
        Assert.Equal(Path.Combine(first, firstName), PythonResolver.FindOnPath(current + Path.PathSeparator + path, current));
        var error = Assert.Throws<ReleaseException>(() => ReleaseCommands.DecoderPythonOptions(Args(), Read));
        Assert.Contains("No PATH fallback", error.Message);
    }

    [Fact]
    public void Missing_or_invalid_script_configuration_reports_the_options_without_falling_through()
    {
        using var tree = new StaticTree();
        string alias = tree.Write("WindowsApps/python.exe", "alias");
        string? Read(string key) => key == "PYTHON" ? Environment.ProcessPath : null;
        Assert.Equal(Environment.ProcessPath, PythonResolver.ForScript(environment: Read));
        foreach (string invalid in new[] { alias, Path.Combine(tree.Root, "missing.exe") })
        {
            var error = Assert.Throws<InvalidOperationException>(() => PythonResolver.ForScript(invalid, Read));
            Assert.Contains(invalid, error.Message);
        }
        Assert.Throws<ReleaseException>(() => ReleaseCommands.DecoderPythonOptions(Args("-Python", alias), Read));
        var result = ProcessRunner.Run(ReleaseCommands.Dotnet,
            [typeof(ReleaseCommands).Assembly.Location, "check-tools-list", "-Python", alias], Repository.FindRoot());
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(alias, result.StandardError);
        Assert.Contains("-Python", result.StandardError);
        Assert.DoesNotContain("Unhandled exception", result.StandardError);
        var missing = Assert.Throws<InvalidOperationException>(() => PythonResolver.ForScript(environment: _ => null));
        foreach (string key in new[] { "-Python", "TIA_MCP_DECODER_PYTHON", "PYTHON", "TIA_MCP_TEST_PYTHON" })
            Assert.Contains(key, missing.Message);
    }

    [Fact]
    public void Decoder_python_resolves_the_environment_without_an_explicit_option()
    {
        var previous = Environment.GetEnvironmentVariable(ReleaseCommands.DecoderPythonVariable);
        var python = Path.Combine(Path.GetTempPath(), "pinned-python", "python.exe");
        try
        {
            Environment.SetEnvironmentVariable(ReleaseCommands.DecoderPythonVariable, python);
            Assert.Equal(python, ReleaseCommands.DecoderPythonOptions(Args()).Get("Python"));
            Assert.Equal("explicit-python.exe", ReleaseCommands.DecoderPythonOptions(Args("-Python", "explicit-python.exe")).Get("Python"));
        }
        finally { Environment.SetEnvironmentVariable(ReleaseCommands.DecoderPythonVariable, previous); }
    }

    [Fact]
    public void Check_jobs_receive_the_absolute_prepared_runtime_and_selected_pin()
    {
        string root = Repository.FindRoot();
        var environment = new Dictionary<string, string?> { ["TIA_MCP_TEST_PUBLIC_API_ROOT"] = "suite-sdk" };
        ReleaseCommands.ConfigureDecoderTestEnvironment(environment, root, Args("-Python", "selected-python.exe"));
        Assert.Equal(DecoderRuntimeFixture.RuntimeVariable, ReleaseCommands.DecoderRuntimeVariable);
        Assert.Equal(Path.GetFullPath(Path.Combine(root, DecoderRuntime.RelativeDirectory)), environment[DecoderRuntimeFixture.RuntimeVariable]);
        Assert.Equal("selected-python.exe", environment[ReleaseCommands.DecoderPythonVariable]);
        Assert.Equal(typeof(ReleaseCommands).Assembly.Location, environment["TIA_MCP_TEST_DECODER_PREPARE_TOOL"]);
        Assert.Equal("suite-sdk", environment["TIA_MCP_TEST_PUBLIC_API_ROOT"]);
    }

    [Fact]
    public void Prepared_fixture_verifies_the_receipt_without_starting_a_release_tool()
    {
        using var tree = new StaticTree();
        string directory = Path.GetFullPath(Path.Combine(tree.Root, DecoderRuntime.RelativeDirectory));
        Directory.CreateDirectory(directory);
        foreach (string file in Directory.EnumerateFiles(DecoderRuntimeFixture.Ensure())) File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        string missingTool = Path.Combine(tree.Root, "not-built.dll");
        Assert.False(File.Exists(missingTool));
        Assert.Equal(directory, DecoderRuntimeFixture.Prepare(tree.Root, directory, missingTool));
        File.WriteAllText(Path.Combine(directory, "runtime.json"), "{}");
        var error = Assert.Throws<InvalidOperationException>(() => DecoderRuntimeFixture.Prepare(tree.Root, directory, missingTool));
        Assert.Contains(DecoderRuntimeFixture.RuntimeVariable, error.Message);
        Assert.IsType<DecoderRuntimeException>(error.InnerException);
    }

    [Theory]
    [InlineData("")]
    [InlineData("runtime/decoder-python")]
    public void Configured_fixture_runtime_must_be_absolute_and_never_falls_back(string directory)
    {
        var error = Assert.Throws<InvalidOperationException>(() => DecoderRuntimeFixture.Prepare(Repository.FindRoot(), directory, typeof(ReleaseCommands).Assembly.Location));
        Assert.Contains(DecoderRuntimeFixture.RuntimeVariable, error.Message);
        Assert.Contains("absolute", error.Message);
    }

    [Fact]
    public void Standalone_fixture_names_the_preparation_command_when_the_tool_is_not_built()
    {
        using var tree = new StaticTree();
        var error = Assert.Throws<InvalidOperationException>(() => DecoderRuntimeFixture.Prepare(tree.Root, null, null));
        Assert.Contains("dotnet run --project eng/release -- prepare-decoder-python -Python", error.Message);
        Assert.Contains(DecoderRuntimeFixture.RuntimeVariable, error.Message);
    }

    [Fact]
    public void Standalone_fixture_uses_an_existing_assembly_without_rebuilding_it()
    {
        string tool = typeof(ReleaseCommands).Assembly.Location;
        string hash = FileHash.Sha256(tool);
        var written = File.GetLastWriteTimeUtc(tool);
        Assert.Equal(Path.GetFullPath(Path.Combine(Repository.FindRoot(), DecoderRuntime.RelativeDirectory)), DecoderRuntimeFixture.Prepare(Repository.FindRoot(), null, tool));
        Assert.Equal(hash, FileHash.Sha256(tool));
        Assert.Equal(written, File.GetLastWriteTimeUtc(tool));
    }

    [Fact]
    public void Fixture_reuse_validates_the_pin_and_receipt_and_repairs_incomplete_outputs()
    {
        string prepared = DecoderRuntimeFixture.Ensure();
        string root = Path.Combine(Repository.FindRoot(), "bin-build", "decoder-build-" + Guid.NewGuid().ToString("N"));
        string runtime = Path.Combine(root, DecoderRuntime.RelativeDirectory);
        Directory.CreateDirectory(runtime);
        try
        {
            foreach (string file in Directory.EnumerateFiles(prepared)) File.Copy(file, Path.Combine(runtime, Path.GetFileName(file)));
            string interpreter = Path.Combine(runtime, "python.exe");
            var timestamp = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(interpreter, timestamp);
            var options = ReleaseCommands.DecoderPythonOptions(Args("-Reuse=true"));
            Assert.Equal(0, ReleaseCommands.PrepareDecoderPython(options, root));
            Assert.Equal(timestamp, File.GetLastWriteTimeUtc(interpreter));
            File.WriteAllText(Path.Combine(runtime, "runtime.json"), "{}");
            File.WriteAllText(Path.Combine(runtime, "stale.pyd"), "stale");
            Assert.Equal(0, ReleaseCommands.PrepareDecoderPython(options, root));
            Assert.Equal(interpreter, DecoderRuntime.Require(root));
            Assert.False(File.Exists(Path.Combine(runtime, "stale.pyd")));
            var absent = Args("-Python", Path.Combine(root, "absent-python.exe"), "-Reuse=true");
            Assert.Throws<ReleaseException>(() => ReleaseCommands.PrepareDecoderPython(absent, root));
            Assert.Equal(interpreter, DecoderRuntime.Require(root));
        }
        finally { Directory.Delete(root, true); }
    }
}
