using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.PlcWorker;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using Services = TiaMcp.ToolPipeline.Siemens.Services;
using TiaMcp.McpSdk;

public sealed class TagTablePreviewTests
{
    [Theory]
    [InlineData("tags", "userConstants", true)]
    [InlineData("isDefault", "tags[].name", false)]
    [InlineData("tags[].address", "systemConstants", true)]
    public void Unread_fields_qualify_the_approval_summary_even_when_cross_references_are_available(
        string firstField, string secondField, bool countsAreLowerBounds)
    {
        string warning = $"Some fields could not be read ({firstField}, {secondField}).";
        if (countsAreLowerBounds) warning += " The counts shown are lower bounds.";
        using var release = Host.HardwareContract.UseRelease("19");
        var service = new Services.PlcOrganisationPortService((_, _) => JsonNode.Parse(WorkerJson.Serialize(new PlcSoftwareReply {
            Data = new() {
                ["resolvedTagTablePath"] = "Group/Table", ["tagCount"] = 0, ["userConstantCount"] = 0, ["systemConstantCount"] = 2,
                ["crossReferenceQueried"] = true, ["crossReferenceAvailable"] = true, ["crossReferenceCount"] = 0,
                ["dataComplete"] = false, ["unavailableFields"] = new[] { firstField, secondField }, ["warnings"] = new[] { warning }
            }
        })), () => true, () => "C:/Project/Example.ap19");

        var body = new Host.PlcOrganisationTools(service).DeletePlcTagTableV4("PLC", "Group/Table", crossReferences: true).Structured()!;

        Assert.True((bool?)body["ok"]);
        Assert.Equal("partial", (string?)body["meta"]!["completeness"]);
        Assert.Contains(body["meta"]!["warnings"]!.AsArray(), entry => (string?)entry?["code"] == "INCOMPLETE_DATA");
        var data = body["data"]!;
        Assert.False((bool?)data["dataComplete"]);
        Assert.True((bool?)data["crossReferenceAvailable"]);
        Assert.Equal(new[] { firstField, secondField }, data["unavailableFields"]!.AsArray().Select(field => (string?)field));
        Assert.Contains(warning, data["warnings"]!.AsArray().Select(entry => (string?)entry));
        Assert.Contains(warning, (string?)data["summary"]);
        string summary = data["summary"]!.GetValue<string>();
        Assert.Equal(countsAreLowerBounds, summary.Contains("lower bounds"));
        Assert.Equal(countsAreLowerBounds, summary.Contains("(observed "));
    }
}
