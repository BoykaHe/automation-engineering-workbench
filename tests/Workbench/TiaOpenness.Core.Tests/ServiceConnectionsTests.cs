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

    private static IReadOnlyList<ServiceConnection> Evaluate(FirstConnectSession[] sessions, JournalCall[] calls, IEnumerable<ServiceConnection>? known = null)
        => ServiceConnections.Evaluate(sessions, calls, tool => tool.StartsWith("Get", StringComparison.Ordinal), known);

    // The fields of HostSession.Snapshot the evidence reads.
    private static FirstConnectSession Session(string id, string owner = "mcp", DateTimeOffset? listed = null, DateTimeOffset? created = null,
        string? endReason = null) => FirstConnectSession.FromSnapshot(new JsonObject {
            ["sessionKey"] = "key-" + id, ["createdUtc"] = (created ?? Now).ToString("O"), ["owner"] = owner, ["endReason"] = endReason,
            ["participants"] = new JsonObject { ["mcpClient"] = "client " + id, ["mcpClientVerified"] = false, ["mcpSessionHash"] = "hash-" + id,
                ["toolsListedUtc"] = listed?.ToString("O") } });

    private static JournalCall Call(string session, string tool, string outcome, string actor = "mcp", bool write = false)
        => new() { McpSession = "hash-" + session, Tool = tool, Outcome = outcome, Actor = actor, IsWrite = write, Time = Now.AddMinutes(2) };
}
