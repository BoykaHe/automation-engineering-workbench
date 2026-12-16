using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core.Protocol;
using TiaMcp.Logic.V4;
using TiaMcp.McpSdk;
using TiaMcp.Shared;
using McpServer = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

namespace TiaMcp.FoundationHost;

// Adds data.nextStep to a reply whose follow-up call the server can fill in: the apply call after a preview, and the calls that attach to
// a running project. It is advice only. The call it names goes through the same admission, plan check and Workbench approval as any other.
// Caller arguments are never repeated; only plan evidence of the reply enters the hint, so it holds no secret.
internal static class NextStep
{
    internal const string Field = "nextStep";
    internal const int ByteLimit = 2048;
    internal const string ApplyNote = "Review this preview first. To apply it, repeat the call with the same other arguments and these values. "
        + "The Workbench still asks for approval when the call needs it.";
    internal const string ListNote = "Lists the running TIA Portal instances and their projects. Attach to the one that has the project open.";
    internal const string ConnectNote = "This is the only running instance. Connect to it if it is the one the user means.";
    internal const string AttachNote = "This project is open in the connected instance. Attach to it if it is the one the user means.";
    // Declared parameter and the reply fields that carry its value.
    private static readonly (string Parameter, Func<JsonObject, JsonNode?> Value)[] Hashes = {
        ("expectedPlanHash", data => data["planHash"] ?? (data["evidence"] as JsonObject)?["planHash"]),
        ("expectedInventoryHash", data => data["inventoryHash"]),
        ("expectedPackageHash", data => data["packageFingerprint"]) };

    internal static CallToolResult Attach(CallToolResult result, RequestContext<CallToolRequestParams> request, Tool declaration)
    {
        if (result.IsError == true || result.Structured() is not JsonObject body || (bool?)body["ok"] != true
            || (string?)body["meta"]?["outcome"] != "succeeded" || body["data"] is not JsonObject data || data.ContainsKey(Field)) return result;
        var arguments = JsonSerializer.SerializeToElement(request.Params?.Arguments ?? new Dictionary<string, JsonElement>());
        if (declaration.Name == "CallTool")
        {
            if (!arguments.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                || HostConfiguration.CurrentOrNull?.Catalog?.Find(name.GetString()!) is not { } target) return result;
            declaration = target.Tool;
            arguments = arguments.TryGetProperty("arguments", out var forwarded) && forwarded.ValueKind == JsonValueKind.Object
                ? forwarded : JsonSerializer.SerializeToElement(new { });
        }
        var step = declaration.Name switch {
            "InitializeEnvironment" => Text(data["recommendedNextTool"]) == "ConnectPortal" && Session() is { Project: null }
                ? Call("ListPortalProcessProjects", new JsonObject(), ListNote) : null,
            "ListPortalProcessProjects" => ForProcesses(data),
            "PreviewToolBatch" => data["previewToken"] is JsonValue token
                ? Call("ApplyToolBatch", new JsonObject { ["previewToken"] = token.DeepClone() },
                    "Review every item first. The Workbench still asks for approval when an item needs it.") : null,
            _ => ForPreview(declaration, arguments, body, data) };
        if (step == null || Encoding.UTF8.GetByteCount(step.ToJsonString()) > ByteLimit) return result;
        data[Field] = step;
        string text = body.ToJsonString();
        int limit = McpServer.ResolvedMaxResponseChars();
        if (limit > 0 && text.Length > limit - ToolCallTiming.ReservedJsonChars) return result;
        var content = result.Content.ToList();
        if (content.FirstOrDefault() is TextContentBlock first)
            content[0] = new TextContentBlock { Text = text, Meta = first.Meta, Annotations = first.Annotations };
        return new CallToolResult { IsError = result.IsError, Meta = result.Meta, StructuredContent = StructuredContentBoundary.ToElement(body),
            Content = content };
    }

    private static JsonObject? ForPreview(Tool declaration, JsonElement arguments, JsonObject body, JsonObject data)
    {
        var (hasDryRun, defaultPreview) = McpServer.PreviewPolicy(declaration);
        bool True(string key) => data[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
        bool False(string key) => data[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && !flag;
        bool preview = arguments.TryGetProperty("dryRun", out var dryRun) ? dryRun.ValueKind == JsonValueKind.True : defaultPreview;
        if (!hasDryRun || !preview || McpServer.IsReadAction(declaration, arguments) || True("readOnlyInvocation") || True("applyBlocked")
            || False("canApply") || False("targetBound") || HostBehavior.PreviewHasNoEffect(body)) return null;
        var properties = declaration.InputSchema.GetProperty("properties");
        bool Declared(string name) => properties.TryGetProperty(name, out _);
        bool Supplied(string name) => arguments.TryGetProperty(name, out var value)
            && (value.ValueKind == JsonValueKind.String ? value.GetString()!.Length != 0 : value.ValueKind == JsonValueKind.True
                || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() != 0);
        var call = new JsonObject { ["dryRun"] = false };
        bool planned = PendingApproval.IsHash(Text(data["planHash"]));
        foreach (var (parameter, read) in Hashes.Where(hash => Declared(hash.Parameter)))
        {
            if (Text(read(data)) is not { Length: > 0 } hash) return null;
            call[parameter] = hash;
            planned = true;
        }
        if (!planned) return null;
        if (Declared("expectedProjectFile") && !Supplied("expectedProjectFile"))
        {
            string? project = Text(data["expectedProjectFile"]) ?? Text(data["projectFile"])
                ?? McpServer.PlanProjectFile(data["targetIdentity"] as JsonObject) ?? Session()?.Project;
            if (project == null) return null;
            call["expectedProjectFile"] = project;
        }
        var step = Call(declaration.Name, call, ApplyNote);
        step["keepOtherArguments"] = true;
        var confirm = properties.EnumerateObject().Where(property =>
            (property.Name.StartsWith("confirm", StringComparison.Ordinal) || property.Name == "allowWrite") && !Supplied(property.Name))
                .Select(property => (JsonNode)property.Name).ToArray();
        // A person's or the model's decision, never filled in here.
        if (confirm.Length != 0) step["confirm"] = new JsonArray(confirm);
        if (Declared("importOrder") && !Supplied("importOrder"))
        {
            var order = data["importOrder"] as JsonArray ?? new JsonArray((data["items"] as JsonArray ?? new JsonArray())
                .Select(item => item?["target"]?.DeepClone()).ToArray());
            call["importOrder"] = order.DeepClone();
            if (Encoding.UTF8.GetByteCount(step.ToJsonString()) > ByteLimit)
            {
                call.Remove("importOrder");
                step["copyFromPreview"] = new JsonArray(data["importOrder"] is JsonArray ? "importOrder" : "importOrder (items[].target in this order)");
            }
        }
        return step;
    }

    private static JsonObject? ForProcesses(JsonObject data)
    {
        var rows = (data["processes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(row => row["processId"] is JsonValue).ToArray();
        if (Session() is not { Project: null } session) return null;
        JsonObject? AttachCall(JsonObject row) => Text(row["projectPath"]) is { Length: > 0 } file
            ? new JsonObject { ["projectName"] = Path.GetFileNameWithoutExtension(file), ["expectedProjectFile"] = file } : null;
        if (session.ProcessId is int bound)
            return rows.FirstOrDefault(row => (int)row["processId"]! == bound) is { } current && AttachCall(current) is { } attach
                ? Call("AttachOpenProject", attach, AttachNote) : null;
        if (session.Connected || rows.Length != 1) return null;
        var step = Call("ConnectPortal", new JsonObject { ["processId"] = rows[0]["processId"]!.DeepClone() }, ConnectNote);
        if (AttachCall(rows[0]) is { } next) step["then"] = new JsonObject { ["tool"] = "AttachOpenProject", ["arguments"] = next };
        return step;
    }

    private static (bool Connected, int? ProcessId, string? Project)? Session()
    {
        if (HostConfiguration.CurrentOrNull?.Worker.Snapshot()["sessionState"] is not JsonObject state) return null;
        var identity = state["binding"]?["identity"];
        return ((bool?)state["connected"] == true, (int?)identity?["processId"], (string?)identity?["projectPath"]);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonObject Call(string tool, JsonObject arguments, string note)
        => new() { ["tool"] = tool, ["arguments"] = arguments, ["note"] = note };
}
