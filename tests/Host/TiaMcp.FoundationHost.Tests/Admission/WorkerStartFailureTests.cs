using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.FoundationHost;
using TiaMcp.McpSdk;
using TiaMcp.Tests.Shared;
using Xunit;
using Journal = TiaMcpServer.ModelContextProtocol.InvocationJournal;
using Server = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

// NATIVE-DIAG-1 review: a worker that fails before its hello is verified is worker-start, and the host log names the stage.
[Collection(BundleSelectionCollection.Name)]
public sealed class WorkerStartFailureTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "worker-start-" + Guid.NewGuid().ToString("N"));
    private readonly DataLocations? previousData = DataLocations.OverrideForTests.Value;
    private readonly string? previousLog = Environment.GetEnvironmentVariable("TIA_FIXTURE_LOG");
    private readonly string? previousFault = Environment.GetEnvironmentVariable("TIA_FIXTURE_FAULT");
    private string Exe => Path.Combine(root, "worker", "TiaMcp.WorkerChannel.TransportFixture.exe");
    private string Adapter => Path.Combine(root, "worker", "TiaMcp.Adapter.21.dll");

    public WorkerStartFailureTests()
    {
        string source = Path.GetDirectoryName(TestPaths.WorkerFixture("TiaMcp.WorkerChannel.TransportFixture",
            "TiaMcp.WorkerChannel.TransportFixture.exe"))!;
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(root, "worker", Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        File.WriteAllText(Adapter, "offline fixture identity");
        DataLocations.OverrideForTests.Value = DataLocations.Resolve(root, root, root, root);
        Environment.SetEnvironmentVariable("TIA_FIXTURE_LOG", Path.Combine(root, "fixture.jsonl"));
    }

    public void Dispose()
    {
        DataLocations.OverrideForTests.Value = previousData;
        Environment.SetEnvironmentVariable("TIA_FIXTURE_LOG", previousLog);
        Environment.SetEnvironmentVariable("TIA_FIXTURE_FAULT", previousFault);
        for (int attempt = 0; Directory.Exists(root); attempt++)
            try { Directory.Delete(root, true); }
            catch (Exception error) when (attempt < 20 && error is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
    }

    private WorkerClient Client(string? api = null, string? config = null)
        => new("21", Exe, api ?? root, true, 120, config) { Bundled = false };

    // The production failure mapping plus the production log writer.
    private async Task<(JsonObject Body, string Line)> Call(WorkerClient client, string tool, string operation)
    {
        string id = Guid.NewGuid().ToString("N");
        using var span = Journal.Observe(id, tool, "host", "21", false, () => "{}");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => client.Call(operation, new JsonObject(), CancellationToken.None));
        Assert.Equal(false, error.Data["foundationRequestSent"]);
        var body = FoundationV4Result.Failure("21", tool, id, false, false, null, error).Structured()!.AsObject();
        span.Complete(() => body.ToJsonString());
        string line = Assert.Single(Directory.GetFiles(root, "TiaMcpServer*.log", SearchOption.AllDirectories).SelectMany(File.ReadAllLines),
            row => row.Contains(id, StringComparison.Ordinal));
        Assert.DoesNotContain(root, line);
        Assert.DoesNotContain("TransportFixture", line);
        return (body, line);
    }

    private static void IsWorkerStart(JsonObject body)
    {
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("before-operation", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal("worker-start", (string?)body["error"]?["details"]?["reasonCategory"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
    }

    [Theory]
    [InlineData("ListPortalProcessProjects", "ReadPortalProcessProjects", "startup-exit")]
    [InlineData("GetSessionState", "ReadState", "startup-exit")]
    [InlineData("ListPortalProcessProjects", "ReadPortalProcessProjects", "unhandled")]
    [InlineData("GetSessionState", "ReadState", "unhandled")]
    [InlineData("GetSessionState", "ReadState", "nonce")]
    public async Task Failure_before_hello_is_worker_start_on_the_first_and_second_call(string tool, string operation, string fault)
    {
        Environment.SetEnvironmentVariable("TIA_FIXTURE_FAULT", fault);
        using var client = Client();
        for (int call = 0; call < 2; call++)
        {
            var (body, line) = await Call(client, tool, operation);
            IsWorkerStart(body);
            Assert.Contains("startStage=\"handshake\"", line);
            Assert.Matches("exceptionType=\"[A-Za-z]+\" hResult=\"0x[0-9A-F]{8}\"", line);
            if (fault == "startup-exit") Assert.EndsWith(" exitCode=0 exitCodeHex=\"0x00000000\"", line);
            if (fault == "unhandled") Assert.EndsWith(" exitCode=86 exitCodeHex=\"0x00000056\"", line);
            Assert.DoesNotContain("Forced transport fixture fault", line);
        }
    }

    [Fact]
    public async Task A_worker_that_cannot_load_an_assembly_is_identified_by_type_and_hresult_only()
    {
        string fixture = TestPaths.WorkerFixture("TiaMcp.PlcWorker.FaultFixture", "TiaMcp.PlcWorker.FaultFixture.exe");
        string directory = Path.Combine(root, "plc");
        Directory.CreateDirectory(directory);
        foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(fixture)!))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(directory, "TiaMcp.Adapter.21.dll"), "offline fixture identity");
        string? previous = Environment.GetEnvironmentVariable("TIA_MCP_FIXTURE_LOAD_FAILURE");
        Environment.SetEnvironmentVariable("TIA_MCP_FIXTURE_LOAD_FAILURE", "1");
        try
        {
            using var client = new WorkerClient("21", Path.Combine(directory, Path.GetFileName(fixture)), root, true) { Bundled = false };
            for (int call = 0; call < 2; call++)
            {
                var (body, line) = await Call(client, "GetSessionState", "ReadState");
                IsWorkerStart(body);
                Assert.Contains("startStage=\"handshake\"", line);
                Assert.Contains("exitCodeHex=\"0xE0434352\" workerExceptionType=\"FileNotFoundException\" workerHResult=\"0x80070002\"", line);
                foreach (string text in new[] { "MissingDependency", "Unhandled", "PLC_WORKER" })
                {
                    Assert.DoesNotContain(text, line);
                    Assert.DoesNotContain(text, body.ToJsonString());
                }
                Assert.DoesNotContain("FileNotFoundException", body["error"]!.ToJsonString());
            }
        }
        finally { Environment.SetEnvironmentVariable("TIA_MCP_FIXTURE_LOAD_FAILURE", previous); }
    }

    [Fact]
    public async Task Hello_timeout_is_worker_start_and_caller_cancellation_is_not()
    {
        Environment.SetEnvironmentVariable("TIA_FIXTURE_FAULT", "missing-hello");
        using (var client = Client(config: "{\"default\":1}"))
        {
            var (body, line) = await Call(client, "GetSessionState", "ReadState");
            IsWorkerStart(body);
            Assert.Contains("startStage=\"handshake\" exceptionType=\"TimeoutException\"", line);
        }
        using var cancelled = Client();
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.Call("ReadState", new JsonObject(), source.Token));
        Assert.Null(error.Data[BeforeOperationFailure.CategoryKey]);
        Assert.Null(error.Data[BeforeOperationFailure.StartStageKey]);
    }

    [Theory]
    [InlineData("worker-file", "FileNotFoundException")]
    [InlineData("adapter-file", "FileNotFoundException")] [InlineData("hash", "IOException")] [InlineData("launch", "Win32Exception")]
    public async Task Each_start_stage_is_logged_without_text(string stage, string type)
    {
        FileStream? held = null;
        if (stage == "worker-file") File.Delete(Exe);
        if (stage == "adapter-file") File.Delete(Adapter);
        if (stage == "hash") held = new FileStream(Adapter, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (stage == "launch") File.WriteAllText(Exe, "not an executable");
        using var lockedAdapter = held;
        using var client = Client();
        var (body, line) = await Call(client, "GetSessionState", "ReadState");
        IsWorkerStart(body);
        Assert.Contains("startStage=\"" + stage + "\" exceptionType=\"" + type + "\"", line);
        if (stage == "launch") Assert.Matches(" win32=[0-9]+$", line);
    }

    // A configured folder that does not exist is the user's environment, not a worker that cannot start.
    [Fact]
    public async Task A_missing_api_directory_is_an_environment_problem_logged_without_text()
    {
        using var client = Client(Path.Combine(root, "absent-api"));
        var (body, line) = await Call(client, "GetSessionState", "ReadState");
        Assert.Equal("before-operation", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal("environment", (string?)body["error"]?["details"]?["reasonCategory"]);
        Assert.Contains("--tia-portal-location", (string?)body["error"]?["message"]);
        Assert.Contains("startStage=\"api-directory\" exceptionType=\"AdapterPreconditionException\"", line);
        Assert.DoesNotContain("absent-api", line);
    }

    [Fact]
    public void Internal_error_line_has_the_failure_type_next_to_its_diagnostic_id()
    {
        const string id = "internal-fixture";
        using var span = Journal.Observe(id, "GetSessionState", "host", "21", false, () => "{}");
        var reply = FoundationV4Result.HostFailure("21", "GetSessionState", id,
            error: new InvalidOperationException("SECRET C:\\Users\\someone", new Win32Exception(5, "SECRET")));
        span.Complete(() => reply.Structured()!.ToJsonString());
        string line = Assert.Single(Directory.GetFiles(root, "TiaMcpServer*.log", SearchOption.AllDirectories).SelectMany(File.ReadAllLines),
            row => row.Contains(id, StringComparison.Ordinal));
        Assert.Contains("code=\"INTERNAL_ERROR\" diagnosticId=\"" + id + "\" exceptionType=\"Win32Exception\" hResult=\"0x80004005\" win32=5", line);
        Assert.DoesNotContain("SECRET", line);
        Assert.DoesNotContain("someone", line);
        Assert.DoesNotContain("exceptionType", reply.Structured()!["error"]!.ToJsonString());
    }

    [Fact]
    public void Data_root_stage_keeps_its_typed_condition()
    {
        var refusal = AdapterPreconditionException.Failed("SECRET", "worker-data-root", null);
        refusal.Data[BeforeOperationFailure.StartStageKey] = "data-root";
        Assert.Equal("environment", BeforeOperationFailure.Category(refusal));
        Assert.StartsWith(" startStage=\"data-root\" exceptionType=\"AdapterPreconditionException\"", Journal.FailureFacts(refusal));
        Assert.DoesNotContain("SECRET", Journal.FailureFacts(refusal));
    }

    [Theory]
    [InlineData("target-changed", "PLAN_STALE")] [InlineData("project-closed", "PROJECT_NOT_BOUND")] [InlineData(null, "PRECONDITION_FAILED")]
    public void Hardware_refusals_map_conditions_like_the_other_tools(string? condition, string code)
    {
        var refusal = condition == null ? new AdapterPreconditionException("Connect first.", "session", false)
            : AdapterPreconditionException.Failed("Refused.", condition, null);
        var body = TiaMcp.ToolPipeline.ModelContextProtocol.HardwareContract.Run("CreateDevice", () => throw refusal, true, false).Structured()!;
        Assert.Equal(code, (string?)body["error"]?["code"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
    }

    [Fact]
    public void Session_write_refusal_hides_an_untyped_exception_message()
    {
        var error = new InvalidOperationException("SECRET project");
        error.Data["foundationKnownNoMutation"] = true;
        var hidden = TiaMcp.ToolPipeline.ModelContextProtocol.SessionToolContract.Failure("ConnectPortal", error, true, true, false).Structured()!;
        Assert.Equal("PRECONDITION_FAILED", (string?)hidden["error"]?["code"]);
        Assert.DoesNotContain("SECRET", hidden.ToJsonString());
        var typed = TiaMcp.ToolPipeline.ModelContextProtocol.SessionToolContract.Failure("ConnectPortal",
            AdapterPreconditionException.Failed("Authored refusal.", "session", null), true, true, false).Structured()!;
        Assert.Contains("Authored refusal.", (string?)typed["error"]?["message"]);
        var untypedWorker = new WorkerOperationException("SECRET native", -32603, "rejected-before-operation",
            "{\"exceptionType\":\"InvalidOperationException\"}");
        untypedWorker.Data["foundationKnownNoMutation"] = true;
        Assert.DoesNotContain("SECRET", TiaMcp.ToolPipeline.ModelContextProtocol.SessionToolContract
            .Failure("SaveProjectCopy", untypedWorker, true, true).Structured()!.ToJsonString());
    }

    [Theory, MemberData(nameof(Releases))]
    public void No_write_description_claims_that_approval_is_not_needed(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        using var session = fixture.EnterSession();
        var claim = new Regex(@"\b(no|without|not? needs?|needs no)( \w+)? approval\b|approval( is)? not (needed|required)|no administrator action",
            RegexOptions.IgnoreCase);
        int writes = 0;
        foreach (var tool in fixture.Tools.Select(entry => entry.ProtocolTool))
        {
            string? operation = Server.CatalogView.Find(tool.Name)?.Classification.Operation;
            if (operation is not ("WRITE" or "ONLINE-WRITE")) continue;
            writes++;
            Assert.False(claim.IsMatch(tool.Description ?? ""), tool.Name + ": " + claim.Match(tool.Description ?? "").Value);
        }
        Assert.True(writes > 50, release + ": " + writes);
    }

    [Theory, MemberData(nameof(Releases))]
    public void Each_description_states_the_verification_status_at_most_once(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        using var session = fixture.EnterSession();
        var repeated = fixture.Tools.Select(entry => entry.ProtocolTool)
            .Where(tool => Regex.Matches(tool.Description ?? "", "verification status: see behaviorCapabilities", RegexOptions.IgnoreCase).Count > 1
                || Regex.Matches(tool.Description ?? "", @"Native behaviorPolicy|native policy;|policy remains current", RegexOptions.IgnoreCase).Count > 1
                || (tool.Description ?? "").Contains("current;  ", StringComparison.Ordinal))
            .Select(tool => tool.Name).ToArray();
        Assert.True(repeated.Length == 0, release + " (" + repeated.Length + "): " + string.Join(", ", repeated));
    }

    public static IEnumerable<object[]> Releases => TiaRelease.All.Select(row => new object[] { row.Key });
}
