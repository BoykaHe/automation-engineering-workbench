using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.McpSdk;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;

namespace TiaMcp.FoundationHost.Tests;

// Issue 32: the served answer of the offline builders names the wrong field, directly and through the preview.
public sealed class InputErrorReasonHostTests
{
    private const string Ready = """[{"op":"assign","target":"#Ready","literalValue":"TRUE"}]""";
    private static string Block(string operations, string extra = "") => "{\"blockName\":\"MCP_Test\",\"blockNumber\":4,\"inputs\":[],"
        + "\"outputs\":[{\"name\":\"Ready\",\"datatype\":\"Bool\"}]," + extra + "\"structuredText\":{\"operations\":" + operations + "}}";

    public static IEnumerable<object[]> Cases()
    {
        foreach (var (tool, field) in new[] { ("BuildPlcFbBlock", "fbBlock"), ("BuildPlcFcBlock", "fcBlock") })
        {
            yield return [tool, field, Block("[]"), "/structuredText/operations", "at least 1 item", ""];
            yield return [tool, field, Block(Ready, "\"title\":\"x\","), "", "declared member name", "titleZhCn"];
            yield return [tool, field, Block(Ready.Replace("assign", "asign")), "/structuredText/operations/0/op", "one of the allowed values", "line"];
        }
        yield return ["BuildPlcGlobalDb", "globalDb", """{"dbName":"MCP_Test_DB","dbNumber":10,"staticMembers":[]}""", "/staticMembers", "at least 1 item", ""];
        yield return ["BuildPlcGlobalDb", "globalDb",
            """{"dbName":"MCP_Test_DB","dbNumber":10,"staticMembers":[{"name":"Ready","datatype":"Bool"}],"members":[]}""",
            "", "declared member name", "staticMembers"];
    }

    [Theory, MemberData(nameof(Cases))]
    public async Task Builder_refusals_name_the_wrong_field(string tool, string field, string value, string pointer, string expected, string allowed)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var arguments = new JsonObject { ["outputReleaseKey"] = "21", [field] = JsonNode.Parse(value) };
        void Check(JsonNode body)
        {
            var error = body["error"]!;
            Assert.Equal("INVALID_ARGUMENT", (string?)error["code"]);
            Assert.True("/" + field + pointer == (string?)error["details"]!["parameter"], error.ToJsonString());
            Assert.Equal(expected, (string?)error["details"]!["expected"]);
            if (allowed.Length > 0) Assert.Contains(allowed, error["details"]!["allowedValues"]!.AsArray().Select(v => (string?)v));
        }
        Check((await fixture.Call(tool, arguments)).Structured()!);
        if (expected == "at least 1 item") return;
        var preview = Host.McpServer.PreviewToolCall(tool, new ToolArguments(JsonSerializer.SerializeToElement(arguments))).Structured()!;
        Check(preview);
    }
}
