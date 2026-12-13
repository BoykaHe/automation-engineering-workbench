using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.ToolPipeline.ModelContextProtocol;
using TiaMcp.McpSdk;

namespace TiaMcp.FoundationHost;

internal static class HostToolCommand
{
    internal static async Task Run(string command, ToolHostPipeline pipeline)
    {
        var arguments = JsonNode.Parse(await Console.In.ReadLineAsync() ?? "{}")!.AsObject();
        object? result;
        if (command == "CallTool")
        {
            var name = (string)arguments["name"]!;
            var selected = pipeline.AllTools.Single(t => t.ProtocolTool.Name == name);
            // A one-shot command has no MCP session; ActorScope then attributes the call to this command's own transport.
            var request = SdkRequests.ToolCall(SdkRequests.NewDetached(), new global::ModelContextProtocol.Protocol.CallToolRequestParams { Name = name,
                Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((arguments["arguments"] ?? new JsonObject()).ToJsonString()) });
            result = (await HostSessionCall.Measure(TimeProvider.System, () => selected.InvokeAsync(request))).Structured();
        }
        else if (command == "ToolMetadata")
        {
            var methods = new JsonObject();
            foreach (var method in FamilyToolDeclarations.Methods(HostConfiguration.ReleaseKey))
                methods[method.GetCustomAttribute<global::ModelContextProtocol.Server.McpServerToolAttribute>()!.Name!] = new JsonObject {
                    ["method"] = method.Name,
                    ["parameters"] = new JsonArray(method.GetParameters().Select(p => (JsonNode)new JsonObject {
                        ["name"] = p.Name, ["required"] = !p.IsOptional
                    }).ToArray())
                };
            result = methods;
        }
        else if (command == "OfflineReleaseValidationSuite")
            result = OfflineReleaseValidationSuite.Run((string?)arguments["workspaceRoot"] ?? "", (string?)arguments["reportDir"] ?? "");
        else
        {
            if (command is not ("RunOnlineMonitoringSafetySelfTest" or "GenerateAcceptanceReport" or "GenerateErrorReport"))
                throw new ArgumentException("Unknown host command: " + command);
            var method = typeof(HostMetaTools).GetMethod(command)!;
            var values = method.GetParameters().Select(p => arguments.TryGetPropertyValue(p.Name!, out var value)
                ? JsonSerializer.Deserialize(value!.ToJsonString(), p.ParameterType) : p.DefaultValue).ToArray();
            try { result = method.Invoke(new HostMetaTools(), values); }
            catch (TargetInvocationException error) when (error.InnerException != null)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
            if (result is Task task) { await task; result = task.GetType().GetProperty("Result")!.GetValue(task); }
        }
        Console.WriteLine(JsonSerializer.Serialize(result, result?.GetType() ?? typeof(object), new JsonSerializerOptions { WriteIndented = true }));
    }
}
