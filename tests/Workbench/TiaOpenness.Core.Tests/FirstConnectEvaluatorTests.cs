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
        var result = Evaluate(new FirstConnectInput { ClientId = "claude-code", ClientNames = ["claude"] });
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
        var other = Evaluate(Input(sessions: [Session("b", "codex-mcp-client"), Session("c", null), Session("d", "claude-code", owner: "workbench")]));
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
        var confirmed = Evaluate(Input(sessions: [session], calls: Calls(("a", false, false, "succeeded"))));
        var stage = Stage(confirmed, FirstConnectStage.FirstReadSucceeded);
        Assert.Equal(FirstConnectStatus.Confirmed, stage.Status);
        Assert.Contains("GetPlcBlockInfo succeeded", stage.Evidence);
        Assert.All(confirmed.Stages, s => Assert.Equal(FirstConnectStatus.Confirmed, s.Status));
        Assert.Equal(FirstConnectNextStep.None, confirmed.NextStep);

        // Another session's read, a write, and a Workbench read in the same session do not count.
        foreach (var call in new[] { ("b", false, false, "succeeded"), ("a", true, false, "succeeded"), ("a", false, true, "succeeded") })
        {
            var other = Stage(Evaluate(Input(sessions: [session], calls: Calls(call))), FirstConnectStage.FirstReadSucceeded);
            Assert.Equal((FirstConnectStatus.Unconfirmed, FirstConnectNextStep.RunReadOnlyQuery), (other.Status, other.NextStep));
        }

        var failed = Stage(Evaluate(Input(sessions: [session], calls: Calls(("a", false, false, "read-failed")))), FirstConnectStage.FirstReadSucceeded);
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.CheckFailedRead), (failed.Status, failed.NextStep));
        Assert.Contains("read-failed", failed.Evidence);
        // A failed read before a successful one still confirms the stage.
        Assert.Equal(FirstConnectStatus.Confirmed, Stage(Evaluate(Input(sessions: [session],
            calls: Calls(("a", false, false, "read-failed"), ("a", false, false, "succeeded")))), FirstConnectStage.FirstReadSucceeded).Status);
    }

    [Fact]
    public void Snapshot_participants_are_read_as_the_host_publishes_them()
    {
        var snapshot = Snapshot("a", "claude-code", "mcp", Now, ended: false);
        var session = FirstConnectSession.FromSnapshot(snapshot);
        Assert.Equal(("claude-code", false, ActorScope.SessionHash("a"), Now), (session.McpClient, session.McpClientVerified, session.McpSessionHash,
            session.ToolsListedUtc!.Value));
        Assert.False(session.Ended);
        var unlisted = FirstConnectSession.FromSnapshot(Snapshot("a", null, "mcp", null, ended: true));
        Assert.Null(unlisted.ToolsListedUtc); Assert.Null(unlisted.McpClient); Assert.True(unlisted.Ended);
    }

    private static FirstConnectResult Evaluate(FirstConnectInput input) => FirstConnectEvaluator.Evaluate(input, Now);

    private static FirstConnectStageResult Stage(FirstConnectResult result, FirstConnectStage stage) => result.Stages.Single(s => s.Stage == stage);

    private static FirstConnectInput Input(string? written = Written, string? current = Written, EnvironmentFinding? port = null,
        FirstConnectSession[]? sessions = null, IReadOnlyList<JournalCall>? calls = null)
        => new() {
            ClientId = "claude-code", ClientNames = ["claude"], WrittenSha256 = written, CurrentSha256 = current, PortFinding = port,
            Sessions = sessions ?? [], Calls = calls ?? [] };

    private static EnvironmentFinding Port(EnvironmentFindingStatus status, string result)
        => new("port", status, result, "http://127.0.0.1:8050/\nconfig\\http.json");

    private static FirstConnectSession Session(string mcpSessionId, string? client, string owner = "mcp", DateTimeOffset? listed = null,
        bool ended = false) => FirstConnectSession.FromSnapshot(Snapshot(mcpSessionId, client, owner, listed, ended));

    // The shape of HostSession.Snapshot, reduced to the fields the evaluator reads and their neighbours.
    private static JsonObject Snapshot(string mcpSessionId, string? client, string owner, DateTimeOffset? listed, bool ended) => new() {
        ["sessionKey"] = Guid.NewGuid().ToString("N"), ["releaseKey"] = "21", ["createdUtc"] = Now.AddMinutes(-5).ToString("O"), ["revision"] = 3,
        ["owner"] = owner, ["endedBy"] = ended ? "mcp" : null, ["endReason"] = ended ? "session-ended" : null,
        ["participants"] = new JsonObject { ["mcpClient"] = client, ["mcpClientVerified"] = false, ["workbench"] = 0,
            ["mcpSessionHash"] = ActorScope.SessionHash(mcpSessionId), ["toolsListedUtc"] = listed?.ToString("O") },
        ["worker"] = new JsonObject { ["pid"] = null, ["generation"] = 1, ["state"] = ended ? "disconnected" : "idle" } };

    // Journal rows from the real writer: (MCP session id, write, Workbench actor, outcome).
    private IReadOnlyList<JournalCall> Calls(params (string Session, bool Write, bool Workbench, string Outcome)[] calls)
    {
        var rows = new List<string>();
        InvocationJournal.ConfigureOutput(rows.Add);
        try
        {
            int index = 0;
            foreach (var (session, write, workbench, outcome) in calls)
            {
                using var actor = workbench ? ActorScope.EnterWorkbench(session) : ActorScope.EnterCall(session);
                using var call = InvocationJournal.Observe("first-connect-" + index++, "GetPlcBlockInfo", "foundation", "21", write, () => "{}");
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
