using System.Text.Json.Nodes;
using Xunit;
using TiaMcp.Tests.Shared;

// WIZ-2: on stdio, tools/list stamps toolsListedUtc for the host session before any tool call, and the session's published
// mcpSessionHash is the journal's mcpSession for that session's calls.
public sealed class StdioFirstConnectTests
{
    [Fact]
    public async Task Tools_list_on_stdio_stamps_the_session_and_its_hash_matches_the_journal()
    {
        using var host = await WireHost.Start("21", "stdio");
        await host.Request(WireRequests.Initialize(1, "2025-06-18"), 1);
        await host.Send(WireRequests.Initialized);
        string hosts = Path.Combine(host.Directory, "run", "hosts");
        JsonObject Participants() => (JsonObject)Assert.Single(Directory.GetFiles(hosts, "*.json").SelectMany(path =>
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonNode.Parse(file)!["sessions"]!.AsArray();
        }))!["participants"]!;
        Assert.Null(Participants()["toolsListedUtc"]);

        await host.Request(WireRequests.Method(2, "tools/list", "{}"), 2);
        var listed = Participants();
        Assert.True(DateTimeOffset.TryParse((string?)listed["toolsListedUtc"], out _), listed.ToJsonString());
        Assert.Equal("wire-golden", (string?)listed["mcpClient"]);
        string hash = (string)listed["mcpSessionHash"]!;

        await host.Request(WireRequests.Call(3, "GetToolUsage", "{\"toolName\":\"GetSessionState\"}"), 3);
        string diagnostics = Path.Combine(host.Directory, "diagnostics");
        static string[] Lines(string path)
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        bool Journaled() => Directory.Exists(diagnostics) && Directory.GetFiles(diagnostics, "calls-*.jsonl*").SelectMany(Lines)
            .Any(line => line.StartsWith('{') && JsonNode.Parse(line) is JsonObject row && (string?)row["tool"] == "GetToolUsage"
                && (string?)row["mcpSession"] == hash && (string?)row["actor"] == "mcp");
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (!Journaled()) await Task.Delay(20, deadline.Token);
        Assert.Equal((string?)listed["toolsListedUtc"], (string?)Participants()["toolsListedUtc"]);
    }
}
