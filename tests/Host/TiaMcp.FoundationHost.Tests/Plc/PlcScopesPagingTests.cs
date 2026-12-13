using System.Text.Json.Nodes;
using Xunit;
using TiaMcp.McpSdk;

public sealed class PlcScopesPagingTests
{
    [Fact]
    public void Expected_count_fills_meta_paging()
    {
        var response = new TiaMcp.ToolPipeline.ModelContextProtocol.ResponseJsonReport {
            Ok = true, Message = "Scopes read", Meta = JsonNode.Parse(
                "{\"success\":true,\"records\":[],\"expectedCount\":195,\"actualCount\":8,\"offset\":0,"
                + "\"limit\":8,\"nextOffset\":8,\"truncated\":true,\"dataComplete\":false}")!.AsObject() };
        var result = TiaMcp.ToolPipeline.ModelContextProtocol.OfflineContracts.Map("GetPlcBlockScopes", response).Structured()!;
        Assert.Equal(195, (int?)result["meta"]?["paging"]?["total"]);
        Assert.Equal(8, (int?)result["meta"]?["paging"]?["nextOffset"]);
        Assert.Null(result["data"]?["nextOffset"]);
    }
}
