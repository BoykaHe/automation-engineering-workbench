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
using TiaMcp.Logic.V4.Inputs;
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
    internal const string PreviewAgainNote = "The flags in confirm are part of the plan. Ask the user first. If the user agrees, preview again with the "
        + "same other arguments and these flags set to true, and apply that new plan.";
    internal const string ListNote = "Lists the running TIA Portal instances and their projects. Attach to the one that has the project open.";
    internal const string ConnectNote = "This is the only running instance. Connect to it if it is the one the user means.";
    internal const string AttachNote = "This project is open in the connected instance. Attach to it if it is the one the user means.";
    // Declared parameter and the reply fields that carry its value.
    private static readonly (string Parameter, Func<JsonObject, JsonNode?> Value)[] Evidence = {
        ("expectedPlanHash", data => data["planHash"] ?? (data["evidence"] as JsonObject)?["planHash"]),
        ("expectedInventoryHash", data => data["inventoryHash"]),
        ("expectedPackageHash", data => data["packageFingerprint"]),
        ("previewToken", data => data["previewToken"] ?? (data["evidence"] as JsonObject)?["previewToken"]) };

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
        if (step != null && HostConfiguration.CurrentOrNull is { } host && host.IsLiteProfile() && !host.LiteToolNames.Contains((string)step["tool"]!))
            step["via"] = "CallTool";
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
            || False("canApply") || False("targetBound") || !WholePlanSeen(body["meta"]!.AsObject()) || EmptyPlan(declaration.Name, body, data)) return null;
        var properties = declaration.InputSchema.GetProperty("properties");
        bool Declared(string name) => properties.TryGetProperty(name, out _);
        bool Supplied(string name) => IsSupplied(arguments, name);
        // An inspected package is not built, and the build needs a target file.
        if (declaration.Name == "ManageUnifiedCwcPackage"
            && (!arguments.TryGetProperty("action", out var action) || action.GetString() != "build" || !Supplied("outputPath"))) return null;
        if (NeededFlags(declaration, arguments, data) is not { } flags) return null;
        // plannedChanges holds the arguments that the plan hash covers. Setting such a flag later makes the reviewed hash stale.
        if (data["plannedChanges"] is JsonObject planArguments && flags.Any(planArguments.ContainsKey))
        {
            var again = Call(declaration.Name, new JsonObject { ["dryRun"] = true }, PreviewAgainNote);
            again["keepOtherArguments"] = true;
            again["confirm"] = Names(flags);
            return again;
        }
        var call = new JsonObject { ["dryRun"] = false };
        bool planned = PendingApproval.IsHash(Text(data["planHash"]));
        foreach (var (parameter, read) in Evidence.Where(entry => Declared(entry.Parameter)))
        {
            if (Text(read(data)) is not { Length: > 0 } value) return null;
            call[parameter] = value;
            planned |= parameter != "previewToken";
        }
        if (!planned) return null;
        if (Declared("expectedProjectFile") && !Supplied("expectedProjectFile"))
            call["expectedProjectFile"] = Text(data["expectedProjectFile"]) ?? Text(data["projectFile"])
                ?? McpServer.PlanProjectFile(data["targetIdentity"] as JsonObject) ?? Session()?.Project;
        // Whatever else apply compares with the preview must be in the call already.
        if (properties.EnumerateObject().Any(property => property.Name.StartsWith("expected", StringComparison.Ordinal)
            && !Supplied(property.Name) && Text(call[property.Name]) is not { Length: > 0 })) return null;
        var step = Call(declaration.Name, call, ApplyNote);
        step["keepOtherArguments"] = true;
        // A person's or the model's decision, never filled in here.
        if (flags.Length != 0) step["confirm"] = Names(flags);
        if (Declared("importOrder") && !Supplied("importOrder"))
        {
            var order = data["importOrder"] as JsonArray ?? new JsonArray((data["items"] as JsonArray ?? new JsonArray())
                .Select(item => item?["target"]?.DeepClone()).ToArray());
            if (order.Count == 0 || order.Any(item => Text(item) is not { Length: > 0 })) return null;
            call["importOrder"] = order.DeepClone();
            if (Encoding.UTF8.GetByteCount(step.ToJsonString()) > ByteLimit)
            {
                call.Remove("importOrder");
                step["copyFromPreview"] = new JsonArray(data["importOrder"] is JsonArray ? "importOrder" : "importOrder (items[].target in this order)");
            }
        }
        return step;
    }

    private static bool IsSupplied(JsonElement arguments, string name) => arguments.TryGetProperty(name, out var value)
        && (value.ValueKind == JsonValueKind.String ? value.GetString()!.Length != 0 : value.ValueKind == JsonValueKind.True
            || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() != 0);

    // A later page starts at an offset that apply refuses, and the first page alone is only part of the plan.
    private static bool WholePlanSeen(JsonObject meta)
        => Text(meta["completeness"]) is null or "complete" && (meta["paging"] is not JsonObject paging
            || (bool?)paging["complete"] != false && ((int?)paging["offset"] ?? 0) == 0 && Text(paging["cursor"]) is null or "");

    private static bool EmptyPlan(string tool, JsonObject body, JsonObject data)
    {
        if (HostBehavior.PreviewHasNoEffect(body) || data["items"] is JsonArray { Count: 0 }) return true;
        int? Count(string key) => (int?)(data["evidence"] as JsonObject)?[key] ?? (int?)data[key];
        // MovePlcBlockToGroup into the group that already holds the block.
        if (Count("plannedChangeCount") == 0) return true;
        if (tool != "SynchronizeVersionControlWorkspace") return false;
        return (Count("wouldSynchronize") ?? 0) + (Count("wouldVerify") ?? 0) == 0;
    }

    // Confirmation flags that this action needs and the caller has not set. Null: the action accepts no apply fields.
    private static string[]? NeededFlags(Tool declaration, JsonElement arguments, JsonObject data)
    {
        var missing = declaration.InputSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name)
            .Where(name => name.StartsWith("confirm", StringComparison.Ordinal) && !IsSupplied(arguments, name)).ToArray();
        if (TiaMcp.Adapters.Contracts.ReleaseToolFamilies.CompatibilityTargets.ContainsKey(declaration.Name)
            && declaration.Name is "ManagePlcExternalSources" or "ManagePlcTagDefinition")
        {
            var confirmed = JsonObject.Create(arguments)!;
            var needed = new List<string>();
            while (true)
            {
                var (reviewed, _, error) = CompatibilityActionConfirmation.Check(declaration.Name,
                    JsonSerializer.SerializeToElement(confirmed), executing: true);
                if (!reviewed) return null;
                if (error?.Details is not TiaMcp.Core.Protocol.V4.InvalidArgumentDetails { Parameter: { } field }) return needed.ToArray();
                field = field.TrimStart('/');
                if (!missing.Contains(field) || needed.Contains(field)) return null;
                needed.Add(field);
                confirmed[field] = true;
            }
        }
        string? action = arguments.TryGetProperty("action", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return missing.Where(name => name switch {
            "confirmPhysicalTarget" => data["requiresPhysicalConfirmation"] is not JsonValue physical || (bool)physical,
            "confirmDelete" => action == null || action.StartsWith("delete", StringComparison.Ordinal),
            _ => true }).ToArray();
    }

    private static JsonArray Names(string[] names) => new(names.Select(name => (JsonNode)name).ToArray());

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
