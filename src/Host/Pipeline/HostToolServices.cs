using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    internal interface IHostToolServices
    {
        public Task<JsonNode?> Observe(string operation, JsonObject arguments, CancellationToken token);
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token);
    }

    // Host tools consume managed observations and adapter operations, never native objects.
    internal static class HostToolServices
    {
        private static readonly AsyncLocal<Func<string, JsonObject, JsonNode?>?> Overrides = new AsyncLocal<Func<string, JsonObject, JsonNode?>?>();
        internal static Func<string, JsonObject, JsonNode?>? Override { get => Overrides.Value; set => Overrides.Value = value; }
        internal static JsonNode? Observe(string operation, JsonObject? arguments = null)
        {
            if (Override != null) return Override(operation, arguments ?? new JsonObject());
#if TOOL_PIPELINE_HOST
            return ((IHostToolServices)McpServer.Worker).Observe(operation, arguments ?? new JsonObject(), McpServer.WorkerDispatchCancellation).GetAwaiter()
                .GetResult();
#else
            throw new InvalidOperationException("Host observations are unavailable in this process.");
#endif
        }

        internal static (string TempDir, string XmlPath) ExportBlockDocument(string softwarePath, string blockPath)
        {
            if (string.IsNullOrWhiteSpace(softwarePath)) throw new ArgumentException("softwarePath is required for block-path mode.")
                { Data = { ["foundationKnownNoMutation"] = true } };
            if (string.IsNullOrWhiteSpace(blockPath)) throw new ArgumentException("blockPath is required for block-path mode.")
                { Data = { ["foundationKnownNoMutation"] = true } };
#if TOOL_PIPELINE_HOST
            var response = ((IHostToolServices)McpServer.Worker).Call("plc-analysis.ExportBlockDocument", new JsonObject {
                ["softwarePath"] = softwarePath, ["blockPath"] = blockPath
            }, McpServer.WorkerDispatchCancellation).GetAwaiter().GetResult()!.AsObject();
            if ((string?)response["Status"] == TiaMcp.Adapters.Contracts.AdapterPreconditionException.FolderNotWritableCondition)
            {
                var refusal = TiaMcp.Adapters.Contracts.AdapterPreconditionException.Failed((string)response["Message"]!, (string)response["Status"]!, null);
                refusal.Data["foundationKnownNoMutation"] = true;
                throw refusal;
            }
            if (response["Status"] != null)
            {
                var error = new TiaMcpServer.Siemens.PortalException(
                    (TiaMcp.Adapters.Contracts.Siemens.PortalErrorCode)Enum.Parse(typeof(TiaMcp.Adapters.Contracts.Siemens.PortalErrorCode),
                        (string)response["Status"]!), (string)response["Message"]!);
                if (response["MayHaveChanged"] is JsonValue changed && changed.TryGetValue<bool>(out var mayHaveChanged) && !mayHaveChanged)
                    error.Data["foundationKnownNoMutation"] = true;
                throw error;
            }
            return ((string)response["TempDir"]!, (string)response["XmlPath"]!);
#else
            var response = Observe("ExportBlockDocument", new JsonObject { ["softwarePath"] = softwarePath, ["blockPath"] = blockPath })!;
            return ((string)response["TempDir"]!, (string)response["XmlPath"]!);
#endif
        }
    }
}
