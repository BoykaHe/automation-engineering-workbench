using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace TiaOpenness.Core.Tests;

// ADR 0061 D5: connection evidence comes only from sessions and calls of the own service and knows no AI client.
public sealed class ServiceConnectionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("mcp", false, "GetProjectInfo", "succeeded", true)]
    [InlineData("mcp", false, "GetProjectInfo", "failed", false)]
    // The Workbench's own call in the AI client's session, a write and a tool outside the READ category prove nothing about the client.
    [InlineData("workbench", false, "GetProjectInfo", "succeeded", false)]
    [InlineData("mcp", true, "GetProjectInfo", "succeeded", false)]
    [InlineData("mcp", false, "CompileSoftware", "succeeded", false)]
    // A call that is still running has no outcome.
    [InlineData("mcp", false, "GetProjectInfo", "", false)]
    public void Only_a_successful_READ_of_the_client_itself_confirms_the_first_query(string actor, bool write, string tool, string outcome, bool confirmed)
    {
        var connection = Assert.Single(Evaluate([Session("a")], [Call("a", tool, outcome, actor, write)]));
        Assert.Equal(confirmed, connection.FirstRead != null);
        Assert.Equal(outcome == "failed", connection.FailedRead != null);
    }

    [Fact]
    public void A_call_of_another_session_does_not_count()
    {
        var connections = Evaluate([Session("a"), Session("b", listed: Now, created: Now.AddMinutes(1))], [Call("b", "GetProjectInfo", "succeeded"),
            Call("gone", "GetProjectInfo", "succeeded")]);
        Assert.Equal(new[] { "client a", "client b" }, connections.Select(c => c.Client));
        Assert.Equal(new[] { false, true }, connections.Select(c => c.FirstRead != null));
        Assert.Equal(new DateTimeOffset?[] { null, Now }, connections.Select(c => c.ToolsListedUtc));
    }

    [Fact]
    public void Workbench_sessions_and_ended_sessions_are_no_connections()
        => Assert.Empty(Evaluate([Session("a", owner: "workbench"), Session("b", endReason: "session-ended")], []));

    [Fact]
    public void The_first_read_stays_known_while_its_session_lives()
    {
        var first = Evaluate([Session("a")], [Call("a", "GetProjectInfo", "succeeded")]);
        // The journal rotated, and the client's latest query failed.
        var later = Assert.Single(Evaluate([Session("a")], [Call("a", "GetBlocks", "failed")], first));
        Assert.Equal("GetProjectInfo", later.FirstRead!.Tool);
        Assert.Null(later.FailedRead);
        Assert.Null(Assert.Single(Evaluate([Session("b")], [], first)).FirstRead);
    }

    [Fact]
    public void The_newest_read_tells_how_a_session_stands_now()
    {
        var first = Evaluate([Session("a")], [Call("a", "GetProjectInfo", "succeeded")]);
        Assert.Equal("succeeded", Assert.Single(first).LatestRead!.Outcome);
        var later = Evaluate([Session("a")], [Call("a", "GetProjectInfo", "succeeded"), Call("a", "GetBlocks", "failed", minute: 3)], first);
        Assert.Equal(("GetProjectInfo", "GetBlocks"), (later[0].FirstRead!.Tool, later[0].LatestRead!.Tool));
        // The journal rotated: what was seen last stays known.
        Assert.Equal("GetBlocks", Assert.Single(Evaluate([Session("a")], [], later)).LatestRead!.Tool);
        Assert.Equal("GetDevices", Evaluate([Session("a")], [Call("a", "GetDevices", "succeeded", minute: 4)], later)[0].LatestRead!.Tool);
        Assert.Null(Assert.Single(Evaluate([Session("b")], [])).LatestRead);
    }

    [Fact]
    public void The_last_activity_is_the_newest_thing_the_client_did()
    {
        Assert.Equal(Now, Assert.Single(Evaluate([Session("a")], [])).LastActivityUtc);
        Assert.Equal(Now.AddMinutes(1), Assert.Single(Evaluate([Session("a", listed: Now.AddMinutes(1))], [])).LastActivityUtc);
        // Any call of the client counts, also one that needs no TIA Portal.
        Assert.Equal(Now.AddMinutes(2), Assert.Single(Evaluate([Session("a")], [Call("a", "FindTools", "succeeded")])).LastActivityUtc);
        Assert.Equal(Now, Assert.Single(Evaluate([Session("a")], [Call("a", "GetProjectInfo", "succeeded", "workbench")])).LastActivityUtc);
    }

    private static IReadOnlyList<ServiceConnection> Evaluate(ServiceSession[] sessions, JournalCall[] calls, IEnumerable<ServiceConnection>? known = null)
        => ServiceConnections.Evaluate(sessions, calls, tool => tool.StartsWith("Get", StringComparison.Ordinal), known);

    // The fields of HostSession.Snapshot the evidence reads.
    private static ServiceSession Session(string id, string owner = "mcp", DateTimeOffset? listed = null, DateTimeOffset? created = null,
        string? endReason = null) => ServiceSession.FromSnapshot(new JsonObject {
            ["sessionKey"] = "key-" + id, ["createdUtc"] = (created ?? Now).ToString("O"), ["owner"] = owner, ["endReason"] = endReason,
            ["participants"] = new JsonObject { ["mcpClient"] = "client " + id, ["mcpClientVerified"] = false, ["mcpSessionHash"] = "hash-" + id,
                ["toolsListedUtc"] = listed?.ToString("O") } });

    private static JournalCall Call(string session, string tool, string outcome, string actor = "mcp", bool write = false, int minute = 2)
        => new() { McpSession = "hash-" + session, Tool = tool, Outcome = outcome, Actor = actor, IsWrite = write, Time = Now.AddMinutes(minute) };
}
