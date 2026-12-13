using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json.Nodes;
using TiaMcp.Tests.Shared;
using TiaMcp.Shared;
using Xunit;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using TiaMcp.McpSdk;

// An approved online write lists every item on its card; a call the card cannot show completely is refused before any card.
public sealed class OnlineWriteCardCompletenessTests
{
    [Theory]
    [InlineData("fixture-password")]
    [InlineData("workbench:web")]
    public async Task Web_write_with_more_items_than_the_card_lists_is_refused_before_a_card(string password)
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        using var cards = new CardRecorder();
        var body = (await fixture.Call("WritePlcWebVars", Arguments(web.Host, password, 129, preview: false))).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("/writes", (string?)body["error"]?["details"]?["parameter"]);
        Assert.Equal(PendingApproval.OnlineWriteItemsMessage, (string?)body["error"]?["message"]);
        Assert.Empty(cards.Shown);
        Assert.DoesNotContain("PlcProgram.Write", web.Methods);
    }

    [Fact]
    public async Task Web_write_value_the_card_cannot_show_in_full_is_refused_before_a_card()
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        using var cards = new CardRecorder();
        var args = Arguments(web.Host, "fixture-password", 1, preview: false);
        args["writes"]![0]!["value"] = new string('x', 4097);
        var body = (await fixture.Call("WritePlcWebVars", args)).Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("/writes", (string?)body["error"]?["details"]?["parameter"]);
        Assert.Equal(PendingApproval.OnlineWriteLongValueMessage, (string?)body["error"]?["message"]);
        Assert.Empty(cards.Shown);
        Assert.DoesNotContain("PlcProgram.Write", web.Methods);
    }

    [Fact]
    public async Task Web_write_card_lists_every_item_at_the_limit()
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        using var cards = new CardRecorder();
        await fixture.Call("WritePlcWebVars", Arguments(web.Host, "fixture-password", 128, preview: false));
        var card = Assert.Single(cards.Shown);
        var writes = Assert.IsType<JsonArray>(JsonNode.Parse(card.ParametersJson)!["writes"]);
        Assert.Equal(Enumerable.Range(0, 128).Select(Name), writes.Select(write => (string?)write!["name"]));
        Assert.DoesNotContain("$truncated", card.ParametersJson, StringComparison.Ordinal);
        Assert.DoesNotContain("PlcProgram.Write", web.Methods);
    }

    [Fact]
    public async Task Forwarded_web_write_with_more_items_than_the_card_lists_is_refused_at_the_target()
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        using var cards = new CardRecorder();
        var result = await fixture.Call("CallTool", new JsonObject { ["name"] = "WritePlcWebVars",
            ["arguments"] = Arguments(web.Host, "fixture-password", 129, preview: false) });
        var body = result.Structured()!;
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("/writes", (string?)body["error"]?["details"]?["parameter"]);
        Assert.Equal(PendingApproval.OnlineWriteItemsMessage, (string?)body["error"]?["message"]);
        Assert.Empty(cards.Shown);
        Assert.DoesNotContain("PlcProgram.Write", web.Methods);
    }

    [Fact]
    public async Task Web_write_preview_over_the_card_limit_still_runs()
    {
        await using var web = new LoopbackWebApi(false);
        using var transport = new LoopbackTransport(web.Host);
        using var targets = new OnlineTargetSettingsScope(null);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        using var cards = new CardRecorder();
        var body = (await fixture.Call("WritePlcWebVars", Arguments(web.Host, "fixture-password", 129, preview: true))).Structured()!;
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Empty(cards.Shown);
        Assert.DoesNotContain("PlcProgram.Write", web.Methods);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(129)]
    public async Task Simulator_write_through_the_foundation_tool_lists_every_value_or_is_refused(int count)
    {
        const string name = "WritePlcSimAdvancedTags";
        using var engine = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(engine, "21");
        using var simulator = new PlcSimReadinessTests.Simulator();
        var cards = new List<PendingApproval>();
        var tool = PlcSimReadinessTests.Tool(simulator, "21", name, (card, _, _) =>
        {
            cards.Add(card);
            return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        });
        var args = PlcSimReadinessTests.Arguments(name);
        args["values"] = new JsonArray(Enumerable.Range(0, count)
            .Select(index => (JsonNode)new JsonObject { ["name"] = Name(index), ["value"] = true }).ToArray());
        var request =
            new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"), new() {
                Name = name, Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(args.ToJsonString()) });
        var body = (await tool.InvokeAsync(request)).Structured()!;
        Assert.Equal(0, simulator.Executions);
        if (count == 128)
        {
            var card = Assert.Single(cards);
            Assert.Equal(128, Assert.IsType<JsonArray>(JsonNode.Parse(card.ParametersJson)!["values"]).Count);
            return;
        }
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("/values", (string?)body["error"]?["details"]?["parameter"]);
        Assert.Equal(PendingApproval.OnlineWriteItemsMessage, (string?)body["error"]?["message"]);
        Assert.Empty(cards);
        Assert.Equal(0, simulator.Previews);
    }

    private static string Name(int index) => "Tag_" + index;

    private static JsonObject Arguments(string host, string password, int count, bool preview) => new()
    {
        ["host"] = host, ["username"] = "fixture", ["password"] = password, ["confirmWrite"] = true, ["dryRun"] = preview,
        ["writes"] = new JsonArray(Enumerable.Range(0, count).Select(index => (JsonNode)new JsonObject { ["name"] = Name(index), ["value"] = index })
            .ToArray())
    };

    private sealed class CardRecorder : IDisposable
    {
        private readonly Func<PendingApproval, TiaMcp.Core.Protocol.Settings.ApprovalSettings, CancellationToken, Task<ApprovalOutcome>>? previous
            = McpServer.ApprovalWaitOverrideForTests;
        internal readonly List<PendingApproval> Shown = new();
        internal CardRecorder() => McpServer.ApprovalWaitOverrideForTests = (card, _, _) =>
        {
            Shown.Add(card);
            return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        };
        public void Dispose() => McpServer.ApprovalWaitOverrideForTests = previous;
    }
}
