using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.Tests.Redaction;
using Xunit;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.McpSdk;

namespace TiaMcp.ToolPipeline.Tests;

// Pins the security reply sanitizer and the exact or contained password/token removals of the session and PLC
// contracts to goldens generated before the sensitive-name vocabulary moved to one source.
// Regenerate only with TIA_MCP_UPDATE_GOLDEN=1 on unchanged code.
public sealed class RedactionEquivalenceTests
{
    private const string Project = "tests/Host/TiaMcp.ToolPipeline.Tests";
    private static readonly string[] Secrets = { "hunter2" };
    private static readonly string[] NameColumns = { "securityReplyHidden", "sessionReplyHidden", "plcReplyHidden" };

    [Fact]
    public void Name_predicates_match_the_golden()
    {
        using var release = HardwareContract.UseRelease("21");
        var rows = RedactionGolden.Names().Select(name => new KeyValuePair<string, bool[]>(name, new[]
        {
            !Security(new JsonObject { ["operationSuccess"] = true, [name] = RedactionGolden.Plain }).Contains(RedactionGolden.Plain),
            !Session(new JsonObject { [name] = RedactionGolden.Plain }).Contains(RedactionGolden.Plain),
            !Plc(new JsonObject { [name] = RedactionGolden.Plain }).Contains(RedactionGolden.Plain)
        }));
        RedactionGolden.Verify(Project, "name-predicates.json", RedactionGolden.FlagTable(NameColumns, rows));
    }

    [Fact]
    public void Payload_outputs_match_the_golden()
    {
        using var release = HardwareContract.UseRelease("21");
        var outputs = new List<KeyValuePair<string, string>>();
        foreach (var (id, payload) in RedactionGolden.Payloads())
        {
            JsonObject Meta() => Parse(payload) is JsonObject obj ? obj : new JsonObject { ["nativeMessage"] = payload };
            outputs.Add(new(id + " | SecurityToolContract.MapResult", RedactionGolden.Capture(() => Security(Meta()))));
            outputs.Add(new(id + " | SessionToolContract.Map", RedactionGolden.Capture(() => Session(Meta()))));
            outputs.Add(new(id + " | PlcToolContract.Map", RedactionGolden.Capture(() => Plc(Meta()))));
        }
        RedactionGolden.Verify(Project, "payload-outputs.json", RedactionGolden.Outputs(outputs));
    }

    private static JsonNode? Parse(string payload)
    {
        try { return JsonNode.Parse(payload); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static string Security(JsonObject meta)
        => Body(SecurityToolContract.MapResult("ManageUmcUsers", new ResponseMessage { Message = "done", Meta = meta }, true, false, Secrets));

    private static string Session(JsonObject meta)
        => Body(SessionToolContract.Map("SaveProject", new ResponseMessage { Message = "done", Meta = meta }, false, false));

    private static string Plc(JsonObject meta)
        => Body(PlcToolContract.Map("GetPlcSoftwareInfo", new ResponseMessage { Message = "done", Meta = meta }, false, false));

    // Meta carries timestamps and correlation identifiers; data and error carry the sanitized reply.
    // The per-process diagnostic identifier is replaced by a placeholder.
    private static string Body(CallToolResult result)
    {
        var body = result.Structured()!;
        string text = (body["data"]?.ToJsonString() ?? "null") + "\n-- error: " + (body["error"]?.ToJsonString() ?? "null");
        return System.Text.RegularExpressions.Regex.Replace(text, "\"diagnosticId\":\"[0-9a-f]+\"", "\"diagnosticId\":\"<id>\"");
    }
}
