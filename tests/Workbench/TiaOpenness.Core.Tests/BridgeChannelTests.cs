using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using TiaMcp.WorkerChannel;
using Xunit;

namespace TiaOpenness.Core.Tests;

public sealed class BridgeChannelTests
{
    [Fact]
    public void Raw_error_data_and_progress_payload_survive_the_channel_envelope()
    {
        const string rpc = "{\"code\":-32002,\"message\":\"故障\",\"data\":{\"type\":\"NativeFailure\",\"stack\":\"original stack\",\"inner\":\"inner message\"}}";
        var identity = new ChannelIdentity("21", new string('a', 64), new string('b', 64), 1, new string('c', 64));
        using var output = new MemoryStream();
        Action<int, string?>? retained = null;
        var server = new ChannelServer(Stream.Null, output, identity, () => new ChannelBinding(0, false), request =>
        {
            retained = request.ReportProgress;
            request.ReportProgress(50, "{\"operation\":\"导出\",\"current\":1,\"total\":2,\"message\":\"块\"}");
            return ChannelResponse.Error(new ChannelFailureException("故障", -32603, ChannelOutcome.ReadFailed, rpcErrorJson: rpc));
        }, ChannelProfile.Workbench);
        server.WriteHello();
        server.Handle(Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tag.list\",\"params\":{},\"bindingEpoch\":0}"));
        var frames = Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(JObject.Parse).ToArray();
        Assert.True(JToken.DeepEquals(JObject.Parse(rpc), frames[2]["error"]!["data"]!["rpc"]));
        Assert.Equal("ReadFailed", frames[2]["error"]!["data"]!.Value<string>("outcome"));
        Assert.Equal("导出", frames[1]["params"]!["payload"]!.Value<string>("operation"));
        Assert.Throws<ChannelFaultException>(() => retained!(100, "{}"));
        Assert.True(server.Poisoned);
    }
}
