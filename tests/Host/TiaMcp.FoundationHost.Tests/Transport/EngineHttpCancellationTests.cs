using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.FoundationHost;
using TiaMcp.McpSdk;
using TiaMcp.Tests.Shared;
using Xunit;

public sealed partial class EngineHttpSessionTestsPlc
{
    // Exercise the two signals synchronously, without yielding to the detach continuation before the response ends.
    [Theory, InlineData("abort-after-send"), InlineData("abort-at-send"), InlineData("reply-first"), InlineData("timeout-first")]
    public async Task Http_disconnect_orders_the_guard_before_publishing_the_final_reply(string order)
    {
        var late = new LateCalls();
        var unsettled = new UnsettledCalls();
        using var aborted = new CancellationTokenSource();
        using var call = late.CreateInvocation("SaveProject", "outer", CancellationToken.None);
        using var scope = call.Enter();
        string digest = UnsettledCalls.WriteDigest("SaveProject", SaveArguments(), "C:/fixture.ap21");
        await using (call.WatchPost(unsettled, write => FoundationV4Result.LateFailure("21", write.Tool, write.RequestId), aborted.Token))
        {
            LateCalls.IdentifyWrite(digest);
            if (order == "abort-at-send") aborted.Cancel();
            LateCalls.ObserveWriteDispatch("write", "SaveProject");
            if (order == "timeout-first")
                LateCalls.Detach(new JsonObject { ["requestId"] = "write", ["tool"] = "SaveProject", ["sinceUtc"] = DateTimeOffset.UtcNow.ToString("O") });
            if (order != "reply-first") aborted.Cancel();
        }
        bool disconnectedWrite = order is "abort-after-send" or "abort-at-send";
        Assert.Equal(order == "abort-at-send", call.Token.IsCancellationRequested);
        Assert.Equal(disconnectedWrite, call.DisconnectedResult != null);
        Assert.Equal(disconnectedWrite ? 1 : 0, unsettled.Snapshot().Count);
        call.Complete(FoundationV4Result.Composite("21", "SaveProject", "write", new JsonObject(), Outcome.Succeeded, Execution.Completed), unsettled);
        if (order == "reply-first") aborted.Cancel();
        Assert.Empty(unsettled.Snapshot());
        Assert.Null(late.Running);
        Assert.Equal(order == "reply-first" ? null : "write", late.FindUnread(digest));
        Assert.Equal("succeeded", (string?)late.Read("21", "write", unsettled)?.Structured()?["meta"]?["outcome"]);
        Assert.Null(late.FindUnread(digest));
    }

    [Fact]
    public async Task Http_disconnect_keeps_real_unknown_write_evidence_for_read_back()
    {
        var late = new LateCalls();
        var unsettled = new UnsettledCalls();
        using var aborted = new CancellationTokenSource();
        using var call = late.CreateInvocation("CreatePlcTagTable", "outer", CancellationToken.None);
        using var scope = call.Enter();
        var args = new JsonObject { ["plc"] = "PLC_1", ["name"] = "Tags", ["dryRun"] = false };
        string digest = UnsettledCalls.WriteDigest("CreatePlcTagTable", args, "C:/fixture.ap21");
        await using (call.WatchPost(unsettled, write => FoundationV4Result.LateFailure("21", write.Tool, write.RequestId), aborted.Token))
        {
            LateCalls.IdentifyWrite(digest);
            LateCalls.ObserveWriteDispatch("write", "CreatePlcTagTable");
            aborted.Cancel();
            await call.Detachment.WaitAsync(TestDeadlines.Hang);
            Assert.Null(Assert.Single(unsettled.Snapshot()).Target);
            unsettled.Record("write", "CreatePlcTagTable", digest, DateTimeOffset.UtcNow, args);
        }
        call.Complete(FoundationV4Result.LateFailure("21", "CreatePlcTagTable", "write"), unsettled);
        var retained = Assert.Single(unsettled.Snapshot());
        Assert.Equal(new SettlementTarget("ReadTagTableNames", "PLC_1", "Tags"), retained.Target);
        Assert.Equal(retained, unsettled.FindWrite(digest));
        Assert.Equal("write", late.FindUnread(digest));
        Assert.Equal("unknown", (string?)late.Read("21", "write", unsettled)?.Structured()?["meta"]?["outcome"]);
        Assert.Equal(retained, Assert.Single(unsettled.Snapshot()));
    }

    private const string WriteRpcId = "disconnect-write";

    private static JsonObject SaveArguments() => new() { ["dryRun"] = false, ["confirm"] = true, ["expectedProjectFile"] = "C:/fixture.ap21" };

    private static async Task<int> OpenFixtureProject(Session session)
    {
        await session.Initialize();
        await session.Tool("ConnectPortal", new() { ["processId"] = 343 });
        await session.Tool("AttachOpenProject", new() { ["projectName"] = "fixture", ["expectedProjectFile"] = "C:/fixture.ap21" });
        return (int)(await session.Tool(SessionFixtureTool.Name))["data"]!["fixturePid"]!;
    }

    private static int Saves(Fixture host, int pid) =>
        File.ReadLines(Path.Combine(host.DataDirectory, "leases", "trace-" + pid + ".jsonl")).Select(line => JsonNode.Parse(line)!)
            .Count(frame => (string?)frame["method"] == "adapter.SaveProject" && (bool?)frame["arguments"]?["dryRun"] == false);

    // Keep the POST on its own socket. Closing it cannot cancel a different call on the fixture's connection pool.
    private static async Task SendSave(TcpClient socket, Fixture host, Session session, bool forwarded)
    {
        var input = new JsonObject { ["name"] = "SaveProject", ["arguments"] = SaveArguments() };
        if (forwarded) input = new JsonObject { ["name"] = "CallTool", ["arguments"] = input };
        var endpoint = new Uri(host.Url);
        await socket.ConnectAsync(IPAddress.Loopback, endpoint.Port);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id = WriteRpcId, method = "tools/call", @params = input });
        var headers = $"POST /mcp HTTP/1.1\r\nHost: {endpoint.Authority}\r\nMcp-Session-Id: {session.Id}\r\n"
            + $"Accept: application/json, text/event-stream\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\n\r\n";
        await socket.GetStream().WriteAsync(Encoding.ASCII.GetBytes(headers));
        await socket.GetStream().WriteAsync(payload);
    }

    private static async Task WaitForDispatch(Fixture host)
    {
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (!File.Exists(Path.Combine(host.DataDirectory, "running-gate", "dispatched"))) await Task.Delay(10, deadline.Token);
    }

    private static async Task WaitForQueue(Session session, int expected)
    {
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (true)
        {
            var worker = (await session.Tool("GetOpennessWorkerStatus"))["data"]!["evidence"]!["worker"]!;
            Assert.Equal(1, (int?)worker["active"]);
            if ((int?)worker["queued"] == expected) return;
            await Task.Delay(20, deadline.Token);
        }
    }

    [Theory, InlineData(false, false), InlineData(true, false), InlineData(false, true)]
    public async Task Http_cancel_before_dispatch_removes_only_that_queued_write(bool forwarded, bool explicitCancel)
    {
        using var host = await Fixture.Start("21");
        using var session = new Session(host);
        int pid = await OpenFixtureProject(session);
        using var other = new Session(host);
        await other.Initialize();
        var read = session.Tool(SessionFixtureTool.Name, new() { ["hang"] = true });
        await WaitForDispatch(host);
        using var socket = new TcpClient();
        await SendSave(socket, host, session, forwarded);
        await WaitForQueue(session, 1);
        if (explicitCancel)
        {
            using var client = host.CreateClient();
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
            client.DefaultRequestHeaders.Add("Mcp-Session-Id", session.Id);
            using var response = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", method = "notifications/cancelled",
                @params = new { requestId = WriteRpcId } });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }
        else socket.Close();
        await WaitForQueue(session, 0);
        Assert.False(read.IsCompleted);
        Assert.NotEqual(pid, (int)(await other.Tool(SessionFixtureTool.Name))["data"]!["fixturePid"]!);
        host.ReleaseRunning();
        Assert.Equal(pid, (int?)(await read)["data"]?["fixturePid"]);
        Assert.Empty((await session.Tool("GetSessionState"))["data"]!["sessionState"]!["unsettled"]!.AsArray());
        Assert.Equal(0, Saves(host, pid));
        await session.End();
        await other.End();
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Http_disconnect_after_dispatch_keeps_the_write_until_its_late_result(bool forwarded)
    {
        using var host = await Fixture.Start("21");
        using var session = new Session(host);
        int pid = await OpenFixtureProject(session);
        File.WriteAllText(Path.Combine(host.DataDirectory, "leases", "block-save"), "");
        using var socket = new TcpClient();
        await SendSave(socket, host, session, forwarded);
        await WaitForDispatch(host);
        Assert.Equal(1, Saves(host, pid));
        socket.Close();

        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        // GetSessionState can take the worker lane until the host has published the disconnected write.
        while ((await session.Tool("GetOpennessWorkerStatus"))["data"]!["evidence"]!["worker"]!["running"] == null)
            await Task.Delay(20, deadline.Token);
        JsonNode state;
        while (true)
        {
            state = (await session.Tool("GetSessionState"))["data"]!["sessionState"]!;
            if (state["unsettled"]!.AsArray().Count != 0) break;
            await Task.Delay(20, deadline.Token);
        }
        var pending = Assert.Single(state["unsettled"]!.AsArray())!;
        string id = (string)pending["requestId"]!;
        Assert.Equal("SaveProject", (string?)pending["tool"]);
        Assert.Equal(id, (string?)state["running"]?["requestId"]);
        var unknown = await session.Tool("GetCallResult", new() { ["requestId"] = id }, ok: false);
        Assert.Equal("unknown", (string?)unknown["meta"]?["outcome"]);
        Assert.Equal("OUTCOME_UNKNOWN", (string?)unknown["error"]?["code"]);

        async Task Refused()
        {
            var refused = await session.Tool("SaveProject", SaveArguments(), ok: false);
            Assert.Equal("same-call-unsettled", (string?)refused["error"]?["details"]?["condition"]);
            Assert.Equal(id, (string?)refused["error"]?["details"]?["target"]);
            Assert.Equal("not-started", (string?)refused["meta"]?["execution"]);
        }
        await Refused();
        host.ReleaseRunning();
        await session.WaitForIdle();
        await Refused();
        var completed = await session.Tool("GetCallResult", new() { ["requestId"] = id });
        Assert.Equal("succeeded", (string?)completed["meta"]?["outcome"]);
        Assert.Equal(id, (string?)completed["meta"]?["requestId"]);
        Assert.Empty((await session.Tool("GetSessionState"))["data"]!["sessionState"]!["unsettled"]!.AsArray());
        Assert.Equal(1, Saves(host, pid));
        await session.End();
    }
}
