using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Core.Security;
using TiaMcpServer.ModelContextProtocol;
using TiaOpenness.Core.Environment;
using Xunit;

namespace TiaOpenness.Core.Tests;

// WIZ-2: each first-connect stage is decided only by recorded evidence. Journal rows come from the real writer under the real
// actor scope and are read back by CallJournalReader; sessions use the participants shape HostSession.Snapshot publishes.
[Collection("Call journal")]
public sealed class FirstConnectEvaluatorTests : IDisposable
{
    private const string Written = "4b1f0c9e2d7a6b3c5e8f0a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f";
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "first-connect-tests", Guid.NewGuid().ToString("N"));

    public FirstConnectEvaluatorTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void Without_any_request_no_stage_is_confirmed()
    {
        var result = Evaluate(new FirstConnectInput { ClientId = "claude-code", ClientNames = ["claude-code"] });
        Assert.All(result.Stages, stage => Assert.Equal(FirstConnectStatus.Unconfirmed, stage.Status));
        Assert.Equal(FirstConnectNextStep.WriteConfig, result.NextStep);
        Assert.Equal(Enumerable.Range(1, 5), result.Stages.Select(s => (int)s.Stage));

        // A listening own service and a written configuration still do not confirm any session stage.
        result = Evaluate(Input(port: Port(EnvironmentFindingStatus.Pass, "OwnService")));
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(result, FirstConnectStage.ConfigWritten).Status);
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(result, FirstConnectStage.ServiceReachable).Status);
        Assert.All(result.Stages.Skip(2), stage => Assert.Equal(FirstConnectStatus.Unconfirmed, stage.Status));
        Assert.Equal(FirstConnectNextStep.RestartClient, result.NextStep);
    }

    [Fact]
    public void Config_stage_compares_the_written_hash_with_the_file_now()
    {
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(Evaluate(Input()), FirstConnectStage.ConfigWritten).Status);
        var none = Stage(Evaluate(Input(written: null)), FirstConnectStage.ConfigWritten);
        Assert.Equal((FirstConnectStatus.Unconfirmed, FirstConnectNextStep.WriteConfig), (none.Status, none.NextStep));
        var changed = Stage(Evaluate(Input(current: "00" + Written.Substring(2))), FirstConnectStage.ConfigWritten);
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.RewriteConfig), (changed.Status, changed.NextStep));
        Assert.Contains("changed after the Workbench wrote it", changed.Evidence);
        var missing = Stage(Evaluate(Input(current: null)), FirstConnectStage.ConfigWritten);
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.RewriteConfig), (missing.Status, missing.NextStep));
        var input = Input(current: null);
        input.CurrentReadError = "The process cannot access the file.";
        var unreadable = Stage(Evaluate(input), FirstConnectStage.ConfigWritten);
        Assert.Equal(FirstConnectStatus.Unconfirmed, unreadable.Status);
        Assert.Contains("The process cannot access the file.", unreadable.Evidence);
    }

    [Fact]
    public void Service_stage_uses_a_session_or_the_port_finding()
    {
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(Evaluate(Input(sessions: [Session("a", "claude-code")])),
            FirstConnectStage.ServiceReachable).Status);
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(Evaluate(Input(port: Port(EnvironmentFindingStatus.Pass, "OwnService"))),
            FirstConnectStage.ServiceReachable).Status);
        var used = Evaluate(Input(port: Port(EnvironmentFindingStatus.Fail, "PortUsed")));
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.FreePort),
            (Stage(used, FirstConnectStage.ServiceReachable).Status, Stage(used, FirstConnectStage.ServiceReachable).NextStep));
        Assert.Equal(FirstConnectNextStep.FreePort, used.NextStep);
        // A free port only says nothing listens yet.
        Assert.Equal(FirstConnectStatus.Unconfirmed, Stage(Evaluate(Input(port: Port(EnvironmentFindingStatus.Pass, "Pass"))),
            FirstConnectStage.ServiceReachable).Status);
    }

    [Fact]
    public void Session_stage_needs_a_session_that_names_this_client()
    {
        var confirmed = Evaluate(Input(sessions: [Session("a", "claude-code")]));
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(confirmed, FirstConnectStage.SessionEstablished).Status);
        var other = Evaluate(Input(sessions: [Session("b", "codex-mcp-client"), Session("c", null), Session("d", "claude-code", owner: "workbench"),
            Session("e", "claude-ai"), Session("f", "claude-code-preview"), Session("g", "my-claude-code")]));
        Assert.Equal(FirstConnectStatus.Unconfirmed, Stage(other, FirstConnectStage.SessionEstablished).Status);
        Assert.Equal(FirstConnectNextStep.RestartClient, Stage(other, FirstConnectStage.SessionEstablished).NextStep);
        var blocked = Evaluate(Input(port: Port(EnvironmentFindingStatus.Fail, "PortUsed")));
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.FreePort),
            (Stage(blocked, FirstConnectStage.SessionEstablished).Status, Stage(blocked, FirstConnectStage.SessionEstablished).NextStep));
    }

    [Fact]
    public void A_self_declared_client_name_is_marked_unverified()
    {
        var result = Evaluate(Input(sessions: [Session("a", "claude-code")]));
        Assert.False(result.AttributionVerified);
        Assert.Contains("self-declared, unverified", Stage(result, FirstConnectStage.SessionEstablished).Evidence);
        Assert.False(Evaluate(Input()).AttributionVerified);
    }

    [Fact]
    public void Tools_stage_reads_the_stamp_of_an_attributed_session_only()
    {
        var listed = Evaluate(Input(sessions: [Session("a", "claude-code", listed: Now.AddMinutes(-1))]));
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(listed, FirstConnectStage.ToolsListed).Status);
        var elsewhere = Evaluate(Input(sessions: [Session("a", "claude-code"), Session("b", "codex", listed: Now)]));
        Assert.Equal((FirstConnectStatus.Unconfirmed, FirstConnectNextStep.ListTools),
            (Stage(elsewhere, FirstConnectStage.ToolsListed).Status, Stage(elsewhere, FirstConnectStage.ToolsListed).NextStep));
        var ended = Evaluate(Input(sessions: [Session("a", "claude-code", ended: true)]));
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.ReconnectClient),
            (Stage(ended, FirstConnectStage.ToolsListed).Status, Stage(ended, FirstConnectStage.ToolsListed).NextStep));
    }

    [Fact]
    public void Read_stage_counts_only_a_successful_read_of_the_client_in_its_own_session()
    {
        var session = Session("a", "claude-code", listed: Now);
        var confirmed = Evaluate(Input(sessions: [session], calls: Calls(("a", false, false, "succeeded", Read))));
        var stage = Stage(confirmed, FirstConnectStage.FirstReadSucceeded);
        Assert.Equal(FirstConnectStatus.Confirmed, stage.Status);
        Assert.Contains("GetPlcBlockInfo succeeded", stage.Evidence);
        Assert.All(confirmed.Stages, s => Assert.Equal(FirstConnectStatus.Confirmed, s.Status));
        Assert.Equal(FirstConnectNextStep.None, confirmed.NextStep);

        // Another session's read, a write, a Workbench read in the same session, and a successful export or compile (not READ tools,
        // though not writes either) do not count.
        foreach (var call in new[] { ("b", false, false, "succeeded", Read), ("a", true, false, "succeeded", Read), ("a", false, true, "succeeded", Read),
            ("a", false, false, "succeeded", "ExportPlcBlocks"), ("a", false, false, "succeeded", "CompilePlcSoftware") })
        {
            var other = Stage(Evaluate(Input(sessions: [session], calls: Calls(call))), FirstConnectStage.FirstReadSucceeded);
            Assert.Equal((FirstConnectStatus.Unconfirmed, FirstConnectNextStep.RunReadOnlyQuery), (other.Status, other.NextStep));
        }

        var failed = Stage(Evaluate(Input(sessions: [session], calls: Calls(("a", false, false, "read-failed", Read)))), FirstConnectStage.FirstReadSucceeded);
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.CheckFailedRead), (failed.Status, failed.NextStep));
        Assert.Contains("read-failed", failed.Evidence);
        // A failed read before a successful one still confirms the stage.
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(Evaluate(Input(sessions: [session],
            calls: Calls(("a", false, false, "read-failed", Read), ("a", false, false, "succeeded", Read)))), FirstConnectStage.FirstReadSucceeded).Status);
    }

    [Fact]
    public void Snapshot_participants_are_read_as_the_host_publishes_them()
    {
        var snapshot = Snapshot("a", "claude-code", "mcp", Now, null);
        var session = FirstConnectSession.FromSnapshot(snapshot);
        Assert.Equal(("claude-code", false, ActorScope.SessionHash("a"), Now), (session.McpClient, session.McpClientVerified, session.McpSessionHash,
            session.ToolsListedUtc!.Value));
        Assert.False(session.Ended);
        Assert.Equal(Now.AddMinutes(-5), session.CreatedUtc);
        var unlisted = FirstConnectSession.FromSnapshot(Snapshot("a", null, "mcp", null, "session-ended"));
        Assert.Null(unlisted.ToolsListedUtc); Assert.Null(unlisted.McpClient); Assert.True(unlisted.Ended);
        // TIA detached from the worker: the AI session is still open, so a missing tools/list is not yet a failure.
        foreach (string reason in new[] { "disconnect", "worker-restart" })
        {
            var detached = FirstConnectSession.FromSnapshot(Snapshot("a", "claude-code", "mcp", null, reason));
            Assert.False(detached.Ended);
            Assert.Equal(FirstConnectStatus.Unconfirmed, Stage(Evaluate(Input(sessions: [detached])), FirstConnectStage.ToolsListed).Status);
        }
    }

    [Fact]
    public void Session_evidence_notes_a_session_that_started_before_the_recorded_write()
    {
        var early = Session("a", "claude-code", listed: Now.AddMinutes(-1), created: Now.AddMinutes(-10));
        var result = Evaluate(Input(sessions: [early], calls: Calls(("a", false, false, "succeeded", Read)), writtenUtc: Now.AddMinutes(-5)));
        foreach (var stage in new[] { FirstConnectStage.SessionEstablished, FirstConnectStage.ToolsListed, FirstConnectStage.FirstReadSucceeded })
        {
            Assert.Contains("started before the recorded write", Stage(result, stage).Evidence);
            Assert.True(Stage(result, stage).BeforeWrite);
        }
        Assert.True(Stage(result, FirstConnectStage.ServiceReachable).BeforeWrite);
        Assert.False(Stage(result, FirstConnectStage.ConfigWritten).BeforeWrite);
        var late = Session("a", "claude-code", listed: Now.AddMinutes(-1), created: Now.AddMinutes(-2));
        // A session from after the write decides alone; the older one no longer colours the result.
        result = Evaluate(Input(sessions: [early, late], writtenUtc: Now.AddMinutes(-5)));
        Assert.All(result.Stages, stage => Assert.False(stage.BeforeWrite));
        result = Evaluate(Input(sessions: [late], writtenUtc: Now.AddMinutes(-5)));
        Assert.All(result.Stages, stage => Assert.DoesNotContain("started before the recorded write", stage.Evidence));
    }

    [Fact]
    public void Client_names_match_exactly_or_by_an_explicit_prefix()
    {
        Assert.True(FirstConnectEvaluator.NameMatches(["claude-code"], "Claude-Code"));
        Assert.False(FirstConnectEvaluator.NameMatches(["claude-code"], "claude-code-preview"));
        Assert.False(FirstConnectEvaluator.NameMatches(["claude-code"], "claude-ai"));
        Assert.True(FirstConnectEvaluator.NameMatches(["Visual Studio Code - *"], "Visual Studio Code - Insiders"));
        Assert.False(FirstConnectEvaluator.NameMatches(["Visual Studio Code - *"], "cursor-vscode"));
        Assert.False(FirstConnectEvaluator.NameMatches(["*"], "anything"));
        Assert.False(FirstConnectEvaluator.NameMatches(["claude-code"], null));
    }

    private static FirstConnectResult Evaluate(FirstConnectInput input) => FirstConnectEvaluator.Evaluate(input, Now);

    private static FirstConnectStageResult Stage(FirstConnectResult result, FirstConnectStage stage) => result.Stages.Single(s => s.Stage == stage);

    private static FirstConnectInput Input(string? written = Written, string? current = Written, EnvironmentFinding? port = null,
        FirstConnectSession[]? sessions = null, IReadOnlyList<JournalCall>? calls = null, DateTimeOffset? writtenUtc = null)
        => new() {
            ClientId = "claude-code", ClientNames = ["claude-code"], WrittenSha256 = written, WrittenUtc = writtenUtc, CurrentSha256 = current,
            PortFinding = port, Sessions = sessions ?? [], Calls = calls ?? [], IsReadTool = tool => tool == "GetPlcBlockInfo" };

    private static EnvironmentFinding Port(EnvironmentFindingStatus status, string result)
        => new("port", status, result, "http://127.0.0.1:8050/\nconfig\\http.json");

    private static FirstConnectSession Session(string mcpSessionId, string? client, string owner = "mcp", DateTimeOffset? listed = null,
        bool ended = false, DateTimeOffset? created = null)
        => FirstConnectSession.FromSnapshot(Snapshot(mcpSessionId, client, owner, listed, ended ? "session-ended" : null, created));

    // The shape of HostSession.Snapshot, reduced to the fields the evaluator reads and their neighbours.
    // endReason: null, "session-ended" (HostSession.Dispose), or "disconnect" / "worker-restart" (the TIA worker; the session stays open).
    private static JsonObject Snapshot(string mcpSessionId, string? client, string owner, DateTimeOffset? listed, string? endReason,
        DateTimeOffset? created = null) => new() {
        ["sessionKey"] = Guid.NewGuid().ToString("N"), ["releaseKey"] = "21", ["createdUtc"] = (created ?? Now.AddMinutes(-5)).ToString("O"),
        ["revision"] = 3, ["owner"] = owner, ["endedBy"] = endReason == null ? null : "mcp", ["endReason"] = endReason,
        ["participants"] = new JsonObject { ["mcpClient"] = client, ["mcpClientVerified"] = false, ["workbench"] = 0,
            ["mcpSessionHash"] = ActorScope.SessionHash(mcpSessionId), ["toolsListedUtc"] = listed?.ToString("O") },
        ["worker"] = new JsonObject { ["pid"] = null, ["generation"] = 1, ["state"] = endReason == null ? "idle" : "disconnected" } };

    private const string Read = "GetPlcBlockInfo";

    // Journal rows from the real writer: (MCP session id, write, Workbench actor, outcome, tool).
    private IReadOnlyList<JournalCall> Calls(params (string Session, bool Write, bool Workbench, string Outcome, string Tool)[] calls)
    {
        var rows = new List<string>();
        InvocationJournal.ConfigureOutput(rows.Add);
        try
        {
            int index = 0;
            foreach (var (session, write, workbench, outcome, tool) in calls)
            {
                using var actor = workbench ? ActorScope.EnterWorkbench(session) : ActorScope.EnterCall(session);
                using var call = InvocationJournal.Observe("first-connect-" + index++, tool, "foundation", "21", write, () => "{}");
                call.Complete(() => Envelope(outcome));
            }
        }
        finally { InvocationJournal.ConfigureOutput(null); }
        string path = Path.Combine(root, "calls-" + Guid.NewGuid().ToString("N") + ".jsonl");
        File.WriteAllLines(path, rows);
        using var reader = new CallJournalReader(root, false);
        File.Delete(path);
        Assert.Equal(calls.Length, reader.Calls.Count);
        return reader.Calls;
    }

    private static string Envelope(string outcome) => new JsonObject {
        ["schemaVersion"] = 4, ["ok"] = outcome == "succeeded", ["data"] = new JsonObject(),
        ["error"] = outcome == "succeeded" ? null : new JsonObject { ["code"] = "TARGET_NOT_FOUND", ["message"] = "failure" },
        ["meta"] = new JsonObject { ["requestId"] = Guid.NewGuid().ToString("N"), ["outcome"] = outcome, ["execution"] = "read-only",
            ["completeness"] = outcome == "succeeded" ? "complete" : "none" } }.ToJsonString();
}
