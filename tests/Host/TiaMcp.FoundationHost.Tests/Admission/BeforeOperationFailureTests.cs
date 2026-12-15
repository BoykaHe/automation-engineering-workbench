using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.V4;
using Xunit;
using TiaMcp.McpSdk;

// NATIVE-DIAG-1: diagnostics and the untyped pre-dispatch fallback never read as an approval or certification gate.
public sealed class BeforeOperationFailureTests
{
    private const string Secret = "SECRET C:\\Users\\someone\\project.ap21";

    [Theory, InlineData("14sp1"), InlineData("15.1"), InlineData("16"), InlineData("17"), InlineData("18"), InlineData("19"), InlineData("20"),
        InlineData("21"), InlineData("21.1")]
    public void Passive_diagnostics_mark_scope_markers_as_not_a_gate(string release)
    {
        var result = FoundationPassiveDiagnostics.Inspect(release, true, Array.Empty<McpServerTool>());
        Assert.False((bool)result["nativeCertified"]!);
        Assert.False((bool)result["host"]!["productionAccepted"]!);
        Assert.Equal("not-probed", (string?)result["probes"]!["nativeAcceptance"]);
        const string notAGate = "Scope marker only: verification status, not a certification gate. It does not change Workbench write approval.";
        Assert.Equal(notAGate, (string?)result["host"]!["notAGate"]);
        Assert.Equal(notAGate, (string?)result["selectedRelease"]!["notAGate"]);
        string summary = (string)result["notAGate"]!;
        foreach (var marker in new[] { "nativeCertified", "host.productionAccepted", "probes.nativeAcceptance", "upstreamResponseCompatible" })
            Assert.Contains(marker, summary);
        Assert.Contains(notAGate, summary);
        Assert.DoesNotContain("pending", result.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("RunCapabilitySelfTest", (string?)result["recommendedNextTool"]);
    }

    [Fact]
    public void Current_behavior_disclosure_is_not_an_acceptance_gate()
    {
        Assert.DoesNotContain("pending", BehaviorCapabilities.CurrentDisclosure, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not change Workbench write approval", BehaviorCapabilities.CurrentDisclosure);
        Assert.StartsWith("Native behaviorPolicy=current;", BehaviorCapabilities.CurrentDisclosure);
    }

    [Fact]
    public void Untyped_pre_dispatch_exception_is_before_operation_without_its_text()
    {
        var body = FoundationV4Result.Failure("21", "ListPlcBlocks", "fixture", false, false, null, new InvalidOperationException(Secret)).Structured()!;
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("before-operation", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal("internal", (string?)body["error"]?["details"]?["reasonCategory"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        string message = (string)body["error"]!["message"]!;
        Assert.Contains("nothing in the project changed", message);
        Assert.Contains("not an approval or certification refusal; Workbench write approval is unchanged", message);
        Assert.Contains("diagnostic bundle", message);
        Assert.DoesNotContain("SECRET", body.ToJsonString());
        Assert.DoesNotContain("someone", body.ToJsonString());
        Assert.DoesNotContain("native-admission", body.ToJsonString());
    }

    public static IEnumerable<object?[]> Categories => new[]
    {
        new object?[] { Marked(new IOException(Secret), BeforeOperationFailure.WorkerStart), null, null, "worker-start" },
        new object?[] { new Win32Exception(5, Secret), "ConnectPortal", null, "process-discovery" },
        new object?[] { new InvalidOperationException(Secret), "ListPortalProcessProjects", null, "process-discovery" },
        new object?[] { BeforeOperationFailure.ReleaseMismatchRefusal("21"), "ListPortalProcessProjects", null, "release-mismatch" },
        new object?[] { new AdapterPreconditionException(Secret, "session", false), "ListPlcBlocks", null, "project-state" },
        new object?[] { new InvalidOperationException(Secret), null, nameof(AdapterPreconditionException), "project-state" },
        new object?[] { AdapterPreconditionException.Failed(Secret, "worker-data-root", null), null, null, "environment" },
        new object?[] { AdapterPreconditionException.Failed(Secret, "worker-faulted", null), null, null, "worker-start" },
        new object?[] { new FileNotFoundException(Secret), "ListPlcBlocks", null, "environment" },
        new object?[] { new InvalidOperationException(Secret, new UnauthorizedAccessException(Secret)), null, null, "environment" },
        new object?[] { new InvalidOperationException(Secret), "ListPlcBlocks", "FileLoadException", "environment" },
        new object?[] { new InvalidOperationException(Secret), "ListPlcBlocks", null, "internal" },
        new object?[] { null, null, null, "internal" },
    };

    private static Exception Marked(Exception error, string category)
    {
        BeforeOperationFailure.Mark(error.Data, category);
        return error;
    }

    [Theory, MemberData(nameof(Categories))]
    public void Reason_category_maps_types_marks_and_tools(Exception? error, string? tool, string? reportedType, string expected)
    {
        string category = BeforeOperationFailure.Category(error, tool, reportedType);
        Assert.Equal(expected, category);
        var details = Assert.IsType<PreconditionFailedDetails>(HostBehavior.BeforeOperation(null, reasonCategory: category).Details);
        Assert.Equal("before-operation", details.Condition);
        Assert.Equal(expected, details.ReasonCategory);
        Assert.DoesNotContain("SECRET", HostBehavior.BeforeOperation(null, reasonCategory: category).Message);
    }

    [Fact]
    public void Each_category_names_a_next_step_and_denies_a_gate()
    {
        Assert.Equal(new[] { "worker-start", "process-discovery", "release-mismatch", "project-state", "environment", "internal" },
            BeforeOperationFailure.Categories);
        var messages = BeforeOperationFailure.Categories.Select(BeforeOperationFailure.Message).ToArray();
        Assert.Equal(messages.Length, messages.Distinct().Count());
        foreach (var message in messages)
        {
            Assert.Contains("not an approval or certification refusal; Workbench write approval is unchanged", message);
            Assert.Contains("nothing in the project changed", message);
        }
        Assert.Contains("Possible cause", BeforeOperationFailure.Message("release-mismatch"));
        Assert.DoesNotContain("V21.1", BeforeOperationFailure.Message("release-mismatch"));
        Assert.Contains("InitializeEnvironment", BeforeOperationFailure.Message("environment"));
        Assert.Contains("diagnostic bundle", BeforeOperationFailure.Message("internal"));
        Assert.Contains("Retry once. If it fails again, stop retrying: export a diagnostic bundle", BeforeOperationFailure.Message("worker-start"));
        Assert.Throws<ArgumentException>(() => new PreconditionFailedDetails("before-operation", null, null, "approval"));
    }

    [Fact]
    public void Typed_conditions_keep_their_message_and_omit_the_category()
    {
        var error = HostBehavior.FailureError(TiaMcp.Shared.HostFailureKind.Precondition, null, new Dictionary<string, JsonElement>(),
            "Connect first.", condition: "worker-data-root", reasonCategory: "environment");
        var details = Assert.IsType<PreconditionFailedDetails>(error.Details);
        Assert.Equal("worker-data-root", details.Condition);
        Assert.Null(details.ReasonCategory);
        Assert.Equal("Connect first.", error.Message);
        Assert.DoesNotContain("reasonCategory", V4Json.Serialize(error));
        Assert.Contains("\"reasonCategory\":\"internal\"", V4Json.Serialize(HostBehavior.BeforeOperation(null)));
    }

    [Fact]
    public void Release_mismatch_refusal_is_a_precondition_with_its_category()
    {
        var refusal = BeforeOperationFailure.ReleaseMismatchRefusal("21");
        Assert.False(refusal.IsArgument);
        Assert.Equal("release-mismatch", refusal.Condition);
        Assert.Contains("V21", refusal.Message);
        Assert.Contains("Possible cause", refusal.Message);
        // V21.1 has its own release key and is labelled; the two releases of major 21 name each other, no other release names V21.1.
        Assert.Contains("If V21.1 (not verified on a real machine) is running, use its own server release: select 21.1 (--release-key 21.1).",
            refusal.Message);
        Assert.DoesNotContain("planned", refusal.Message);
        string native = BeforeOperationFailure.ReleaseMismatchRefusal("21.1").Message;
        Assert.Contains("than this server, V21.1 (not verified on a real machine).", native);
        Assert.Contains("If V21 is running, use its own server release: select 21 (--release-key 21).", native);
        foreach (var other in TiaRelease.All.Where(row => row.MajorVersion != 21))
            Assert.DoesNotContain("V21.1", BeforeOperationFailure.ReleaseMismatchRefusal(other.Key).Message);
        var body = FoundationV4Result.Failure("21", "ListPortalProcessProjects", "fixture", false, false, null, refusal).Structured()!;
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("release-mismatch", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal("release-mismatch", (string?)body["error"]?["details"]?["reasonCategory"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
    }

    [Fact]
    public void Refusal_log_line_names_the_cause_without_message_or_paths()
    {
        var envelope = JsonNode.Parse(JsonSerializer.Serialize(new {
            schemaVersion = 4, ok = false,
            data = new { environment = new { ready = false, cause = "TIA Portal V21 or its Openness API files were not found. C:\\Users\\someone\\x" } },
            error = new { code = "PRECONDITION_FAILED", message = Secret, details = new { condition = "before-operation", reasonCategory = "environment" } },
            meta = new { outcome = "rejected-before-operation", execution = "not-started", requestId = "r-1", tool = "GetSessionState" } }));
        string line = TiaMcpServer.ModelContextProtocol.InvocationJournal.RefusalLogLine("GetSessionState", "fallback", envelope)!;
        Assert.StartsWith("call-refused tool=\"GetSessionState\" requestId=\"r-1\"", line);
        Assert.Contains("code=\"PRECONDITION_FAILED\"", line);
        Assert.Contains("condition=\"before-operation\"", line);
        Assert.Contains("reasonCategory=\"environment\"", line);
        Assert.Contains("readinessCause=\"TIA Portal V21 or its Openness API files were not found.", line);
        Assert.DoesNotContain("SECRET", line);
        Assert.DoesNotContain("someone", line);
        var internalError = JsonNode.Parse("""{"error":{"code":"INTERNAL_ERROR","details":{"diagnosticId":"abc123"}},"meta":{"outcome":"read-failed"}}""");
        Assert.Contains("diagnosticId=\"abc123\"", TiaMcpServer.ModelContextProtocol.InvocationJournal.RefusalLogLine("X", "id-2", internalError));
        var succeeded = JsonNode.Parse("""{"ok":true,"error":null,"meta":{"outcome":"succeeded"}}""");
        Assert.Null(TiaMcpServer.ModelContextProtocol.InvocationJournal.RefusalLogLine("X", "id-3", succeeded));
        Assert.Null(TiaMcpServer.ModelContextProtocol.InvocationJournal.RefusalLogLine("X", "id-4", null));
        var callerRefusal = JsonNode.Parse(
            """{"error":{"code":"NOT_FOUND","details":{"target":null}},"meta":{"outcome":"rejected-before-operation"}}""");
        Assert.Null(TiaMcpServer.ModelContextProtocol.InvocationJournal.RefusalLogLine("X", "id-5", callerRefusal, " exceptionType=\"X\""));
    }

    [Theory, InlineData("openness-access-denied"), InlineData("missing-products"), InlineData("license-not-found"), InlineData("worker-faulted"),
        InlineData("tia-not-responding")]
    public void Typed_environment_refusal_writes_a_log_line(string condition)
    {
        string? line = TypedRefusalLine(condition);
        Assert.NotNull(line);
        Assert.StartsWith("call-refused tool=\"OpenProject\" requestId=\"fixture\"", line);
        Assert.Contains("condition=\"" + condition + "\"", line);
        Assert.DoesNotContain("SECRET", line);
        Assert.DoesNotContain("someone", line);
    }

    [Theory, InlineData("umac-credentials-required"), InlineData("not-found"), InlineData("target-changed"), InlineData("export-plan"),
        InlineData("project-closed"), InlineData("worker-call-running")]
    public void Typed_caller_plan_or_session_refusal_writes_no_log_line(string condition) => Assert.Null(TypedRefusalLine(condition));

    private static string? TypedRefusalLine(string condition)
    {
        var refusal = AdapterPreconditionException.Failed(Secret, condition, null);
        var body = FoundationV4Result.Failure("21", "OpenProject", "fixture", false, true, null, refusal).Structured();
        Assert.Equal("rejected-before-operation", (string?)body?["meta"]?["outcome"]);
        return TiaMcpServer.ModelContextProtocol.InvocationJournal.RefusalLogLine("OpenProject", "fixture", body,
            TiaMcpServer.ModelContextProtocol.InvocationJournal.FailureFacts(refusal));
    }

    [Fact]
    public async Task Offline_native_refusal_is_an_environment_failure()
    {
        using var client = new WorkerClient("21", Path.Combine(Path.GetTempPath(), "absent-worker.exe"), "", false);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Call("ReadState", new JsonObject(), CancellationToken.None));
        var body = FoundationV4Result.Failure("21", "GetSessionState", "fixture", false, false, null, error).Structured()!;
        Assert.Equal("before-operation", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal("environment", (string?)body["error"]?["details"]?["reasonCategory"]);
    }

    [Theory]
    [InlineData("21", "21.01", true)] [InlineData("21", "21.1.0.0", true)] [InlineData("21", "V21.01", true)] [InlineData("21", "20.0.0.4", true)]
    [InlineData("21", "21.0.0.0", false)] [InlineData("21", "21.0.2101.1", false)] [InlineData("21", null, false)] [InlineData("21", "", false)]
    [InlineData("21", "2100.0.121.1", false)] [InlineData("21", "2101.0.1.1", true)] [InlineData("20", "2100.0.121.1", true)]
    [InlineData("15.1", "1501.0.0.1", false)] [InlineData("14sp1", "1401.0.0.1", false)] [InlineData("14sp1", "1501.0.0.1", true)]
    [InlineData("21", "unknown", false)] [InlineData("15.1", "15.1.0.0", false)] [InlineData("15.1", "15.0.0.0", true)]
    [InlineData("14sp1", "14.0.1.0", false)] [InlineData("17", "17.0.0.0 (build 5)", false)] [InlineData("17", "18.0", true)]
    [InlineData("21.1", "2101.0.1.1", false)] [InlineData("21.1", "21.01", false)] [InlineData("21.1", "2100.0.121.1", true)]
    public void Portal_file_version_mismatch(string release, string? version, bool mismatch)
        => Assert.Equal(mismatch, BeforeOperationFailure.PortalVersionMismatch(release, version));

    [Fact]
    public void Release_mismatch_needs_every_readable_portal_to_name_another_release()
    {
        Assert.True(BeforeOperationFailure.OnlyOtherReleasesRunning("21", new[] { "21.01" }));
        Assert.True(BeforeOperationFailure.OnlyOtherReleasesRunning("21", new[] { "21.01", "2000.0.1.1" }));
        Assert.False(BeforeOperationFailure.OnlyOtherReleasesRunning("21", new[] { "21.01", null, "21.1.0.0" }));
        Assert.False(BeforeOperationFailure.OnlyOtherReleasesRunning("21", new[] { "21.01", "unknown" }));
        Assert.False(BeforeOperationFailure.OnlyOtherReleasesRunning("21", new[] { "21.01", "21.0.0.0" }));
        Assert.False(BeforeOperationFailure.OnlyOtherReleasesRunning("21", new string?[] { null }));
        Assert.False(BeforeOperationFailure.OnlyOtherReleasesRunning("21", Array.Empty<string?>()));
    }
}
