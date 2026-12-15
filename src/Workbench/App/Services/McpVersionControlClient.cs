using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Core.Inspection;

namespace TiaOpenness.Gui.Services;

/// <summary>
/// VCI follows the tool registration advertised by the attached MCP session. UI thread only: the reviewed-preview slot is not
/// synchronised.
/// </summary>
internal sealed class McpVersionControlClient(McpProjectClient project) : IVersionControlClient
{
    private bool McpReads => new[] { "ListVersionControlWorkspaces", "GetVersionControlStatus" }
        .All(tool => project.Session.ToolSchema(tool) != null);
    internal string? BoundReleaseKey => (string?)project.Session.State?["releaseKey"];
    internal bool ToolsMissing => !McpReads && project.Session.SessionKey != null && (int?)project.Session.State?["binding"]?["processId"] > 0;
    public bool CanRead => project.Session.SessionKey != null && McpReads
        && (int?)project.Session.State?["binding"]?["processId"] > 0;
    public bool CanWrite => CanRead && McpReads && project.OlderProject == null
        && new[] { "CreateVersionControlWorkspace", "ConnectProjectToWorkspace", "SynchronizeVersionControlWorkspace" }
        .All(tool => project.Session.ToolSchema(tool) != null);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() } };
    private static T Model<T>(JsonObject data) where T : new() => data.Deserialize<T>(Json) ?? new();
    private static JsonObject Evidence(JsonObject data) => data["evidence"] as JsonObject
        ?? data["attempt"]?["nativeResult"] as JsonObject ?? data;
    private async Task<JsonObject> Read(string tool, Dictionary<string, object?> arguments)
    {
        if (!CanRead) throw new InvalidOperationException("The attached session has no readable VCI binding.");
        if (project.Session.ToolSchema(tool)?["properties"]?["mode"] != null)
            return await project.Write(tool, await CandidateArguments(tool, arguments));
        return await project.Read(tool, arguments);
    }
    private Dictionary<string, object?> Target(string tool, string? name)
    {
        var arguments = new Dictionary<string, object?>();
        var properties = project.Session.ToolSchema(tool)?["properties"];
        if (properties?["route"] != null) arguments["route"] = name ?? "";
        else if (properties?["workspaceName"] != null) arguments["workspaceName"] = name ?? "";
        return arguments;
    }
    // The most recent reviewed preview: its tool and arguments and the binding it ran on. Its apply runs only on the same session,
    // TIA process and project; a mismatch stops that one apply and empties the slot. A new preview replaces it, and another session
    // drops it.
    private (string Key, McpProjectClient.BindingPin Pin)? reviewed;
    private static string ReviewKey(string tool, Dictionary<string, object?> arguments)
        => JsonSerializer.Serialize(new { tool, arguments = new SortedDictionary<string, object?>(arguments, StringComparer.Ordinal) });
    private async Task<JsonObject> Write(string tool, Dictionary<string, object?> arguments, bool dryRun)
    {
        if (!CanWrite) throw new InvalidOperationException("VCI writes require the MCP VCI tools.");
        string key = ReviewKey(tool, arguments);
        if (!dryRun) return await Apply(tool, arguments, key);
        var pin = project.CurrentBinding();
        arguments = await CandidateArguments(tool, arguments, pin);
        bool candidate = project.Session.ToolSchema(tool)?["properties"]?["mode"] != null;
        arguments[candidate ? "mode" : "dryRun"] = candidate ? "preview" : true;
        if (project.Session.ToolSchema(tool)?["properties"]?["expectedProjectFile"] != null)
            arguments["expectedProjectFile"] = pin?.ProjectFile ?? (string?)project.Session.State?["binding"]?["projectFile"] ?? "";
        var preview = await project.Read(tool, arguments);
        reviewed = pin == null ? null : (key, pin);
        return preview;
    }
    private async Task<Dictionary<string, object?>> CandidateArguments(string tool, Dictionary<string, object?> arguments,
        McpProjectClient.BindingPin? pin = null)
    {
        if (project.Session.ToolSchema(tool)?["properties"]?["route"] == null) return arguments;
        string name = arguments.TryGetValue("route", out var selected) ? selected?.ToString() ?? "" : "";
        var discovery = new Dictionary<string, object?>(arguments) { ["mode"] = "preview", ["route"] = "",
            ["expectedProjectFile"] = pin?.ProjectFile ?? (string?)project.Session.State?["binding"]?["projectFile"] ?? "" };
        var data = await project.Read(tool, discovery);
        project.Verify(pin);
        string prefix = tool is "CreateVersionControlWorkspace" or "ListVersionControlWorkspaces" ? "vci/project/"
            : "vci/workspace/" + Uri.EscapeDataString(name) + "/";
        var routes = (data["observedState"]?["routes"] as JsonArray ?? new()).OfType<JsonObject>()
            .Select(r => (string?)r["id"]).Where(r => r != null && r.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if (routes.Length != 1) throw new InvalidOperationException("Select one exact VCI workspace route from the refreshed MCP inventory.");
        arguments["route"] = routes[0];
        return arguments;
    }
    private async Task<JsonObject> Apply(string tool, Dictionary<string, object?> arguments, string key)
    {
        // The apply runs on the binding of the user's command: the host previews and applies it in one call, and a rebind between them
        // stops it before the apply. A preview the user reviewed earlier must come from the same binding.
        var pin = project.PinBinding();
        var previewed = reviewed;
        reviewed = null;
        if (previewed is { } last && last.Key == key && last.Pin.SessionKey == pin.SessionKey && !project.Holds(last.Pin))
            throw new McpProjectClient.BindingChangedException();
        var properties = project.Session.ToolSchema(tool)?["properties"];
        if (properties?["mode"] != null || properties?["dryRun"] != null)
            return await project.Write(tool, await CandidateArguments(tool, arguments, pin), pin);
        if (properties?["expectedProjectFile"] != null) arguments["expectedProjectFile"] = pin.ProjectFile;
        string binding = project.Session.SessionKey + ":" + project.Session.State?["binding"];
        var preview = await project.Read("PreviewToolCall", new() { ["name"] = tool, ["arguments"] = new Dictionary<string, object?>(arguments) });
        if ((bool?)preview["ok"] == false)
            throw new InvalidOperationException("The VCI call did not pass the MCP argument preview.");
        if (binding != project.Session.SessionKey + ":" + project.Session.State?["binding"])
            throw new InvalidOperationException("The shared project changed after preview.");
        project.Verify(pin);
        return await project.Read(tool, arguments);
    }
    public Action TrackProject() => project.TrackProject();
    public Task<bool> VcSupportedAsync() => Task.FromResult(CanRead);
    public async Task<List<WorkspaceInfo>> VcListWorkspacesAsync()
    {
        var data = Evidence(await Read("ListVersionControlWorkspaces", new()));
        return (data["workspaces"] as JsonArray ?? data["items"] as JsonArray ?? new())
            .Select(McpProjectClient.Decode).OfType<JsonObject>().Select(Model<WorkspaceInfo>).ToList();
    }
    public async Task<WorkspaceInfo> VcCreateWorkspaceAsync(string name, string folderPath)
    {
        await Write("CreateVersionControlWorkspace", new() { ["workspaceName"] = name, ["folderPath"] = folderPath }, false);
        return new() { Name = name, RootPath = folderPath };
    }
    public async Task<VcMappingOutcome> VcMapProjectAsync(string? name, string? deviceId, bool dryRun)
    {
        const string tool = "ConnectProjectToWorkspace";
        var arguments = Target(tool, name); arguments["deviceFilter"] = deviceId ?? "";
        JsonObject reply;
        string? failure = null;
        try { reply = await Write(tool, arguments, dryRun); }
        // A failed apply that wrote files or mappings first is kept: its outcome is unknown, not a plain failure.
        catch (InvalidOperationException error) when (error.Data["VciResult"] is JsonObject failed
            && (WroteBeforeFailure(Evidence(failed)) || OutcomeUnknown(error, Evidence(failed))))
        {
            reply = failed;
            failure = error.Message;
        }
        var data = Evidence(reply);
        var summary = (JsonObject)data.DeepClone(); summary.Remove("items");
        var result = Model<VcMappingOutcome>(summary); result.DryRun = dryRun;
        result.WorkspaceName ??= name ?? "";
        result.FailureMessage = failure;
        result.Lines.AddRange(TextLines(reply, data));
        result.WrittenFiles.AddRange((data["writtenFilesAfterFailure"] as JsonArray ?? new()).OfType<JsonObject>()
            .Select(file => ((string?)file["fileName"] ?? "", (string?)file["mappingState"] ?? "unknown")));
        result.Incomplete = result.Truncated || (bool?)data["formatEvidenceTruncated"] == true || (bool?)data["dataComplete"] == false
            || !ReplyComplete();
        result.Items = (data["items"] as JsonArray ?? new()).OfType<JsonObject>().Select(row => new MappingItem
        {
            Target = (string?)row["target"] ?? (string?)row["object"] ?? "",
            Outcome = (string?)row["outcome"] ?? (string?)row["state"] ?? (string?)row["execution"] ?? "",
            FileFormat = (string?)row["fileFormat"] ?? (string?)row["format"] ?? "",
            Directory = (string?)row["directory"] ?? "", Error = (string?)row["error"] ?? "",
        }).ToList();
        // Row-shaped replies carry no counts; a failure's evidence carries mapped and failed without visited.
        if (data["visited"] == null && data["mapped"] == null)
        {
            result.Visited = result.Items.Count;
            result.Mapped = result.Items.Count(i => i.Outcome is "mapped" or "completed");
            result.AlreadyMapped = result.Items.Count(i => i.Outcome is "already mapped" or "already-mapped");
            result.Unsupported = result.Items.Count(i => i.Outcome == "unsupported");
            result.Failed = result.Items.Count(i => i.Outcome is "failed" or "unknown");
        }
        return result;
    }
    private static bool WroteBeforeFailure(JsonObject evidence) => (int?)evidence["filesWritten"] > 0 || (int?)evidence["unconfirmed"] > 0
        || (int?)evidence["mappedAfterFailure"] > 0 || (evidence["writtenFilesAfterFailure"] as JsonArray)?.Count > 0;
    // The host could not tell whether the write happened, or says it may have changed something.
    private static bool OutcomeUnknown(Exception error, JsonObject evidence) => error.Data["McpErrorCode"] as string == "OUTCOME_UNKNOWN"
        || (bool?)evidence["writeOutcomeUnknown"] == true || (bool?)evidence["mayHaveChanged"] == true;
    // data.items carries the per-object text lines (failures, refusals, unsupported objects); older replies carry rows instead.
    private static IEnumerable<string> TextLines(JsonObject reply, JsonObject data)
        => new[] { reply["items"], data == reply ? null : data["items"] }.OfType<JsonArray>()
            .SelectMany(items => items.OfType<JsonValue>()).Select(line => line.TryGetValue<string>(out var text) ? text : null)
            .OfType<string>().Where(text => text.Length > 0);
    // The receipt of the call that produced the reply: the client keeps its envelope, whose meta the data does not carry.
    private bool ReplyComplete()
        => project.LastEnvelope.Length == 0 || (string?)JsonNode.Parse(project.LastEnvelope)?["meta"]?["completeness"] is null or "complete";
    public async Task<WorkspaceStatusReport> VcStatusAsync(string? name, bool changedOnly)
    {
        const string tool = "GetVersionControlStatus";
        var arguments = Target(tool, name); arguments["changedOnly"] = changedOnly;
        var data = Evidence(await Read(tool, arguments));
        var summary = (JsonObject)data.DeepClone(); summary.Remove("items");
        var report = Model<WorkspaceStatusReport>(summary);
        report.Items = (data["objects"] as JsonArray ?? data["items"] as JsonArray ?? new()).OfType<JsonObject>().Select(row =>
        {
            var item = Model<MappedObjectInfo>(row);
            item.Name ??= (string?)row["object"] ?? "";
            item.CompareState = Enum.TryParse((string?)row["compareState"] ?? (string?)row["state"], true, out VcCompareState state)
                ? state : VcCompareState.Unknown;
            return item;
        }).ToList();
        report.WorkspaceName ??= name ?? "";
        if (data["total"] == null) report.Total = report.Items.Count;
        if (data["unknown"] == null) report.Unknown = report.Items.Count(i => i.CompareState == VcCompareState.Unknown);
        if (data["differing"] == null)
            report.Differing = report.Items.Count(i => i.CompareState is VcCompareState.Unequal or VcCompareState.WorkspaceFileMissing);
        return report;
    }
    public async Task<WorkspaceDiff> VcDiffAsync(string? name, string? file, string? fileFormat = null)
    {
        var workspace = (await VcListWorkspacesAsync()).SingleOrDefault(w => w.Name == name);
        return workspace == null ? new() { Available = false }
            : GitWorkspaceDiff.Read(workspace.Name ?? "", workspace.RootPath ?? "", file, fileFormat);
    }
    public async Task<SyncResult> VcSyncAsync(string? name, SyncDirection direction, bool dryRun)
    {
        const string tool = "SynchronizeVersionControlWorkspace";
        var arguments = Target(tool, name); arguments["direction"] = direction.ToString();
        JsonObject reply;
        string? failure = null;
        try { reply = await Write(tool, arguments, dryRun); }
        catch (InvalidOperationException error) when (error.Data["VciResult"] is JsonObject failed
            && ((int?)Evidence(failed)["failed"] > 0 || OutcomeUnknown(error, Evidence(failed))))
        {
            reply = failed;
            if (OutcomeUnknown(error, Evidence(failed))) failure = error.Message;
        }
        var data = Evidence(reply);
        var summary = (JsonObject)data.DeepClone(); summary.Remove("items");
        var result = Model<VcSyncOutcome>(summary);
        result.Direction = direction; result.DryRun = dryRun;
        result.WorkspaceName ??= name ?? "";
        result.FailureMessage = failure;
        result.Lines.AddRange(TextLines(reply, data));
        if (failure != null || !ReplyComplete()) result.DataComplete = false;
        result.Items = (data["items"] as JsonArray ?? new()).OfType<JsonObject>().Select(row =>
        {
            var item = Model<SyncItem>(row);
            item.Name ??= (string?)row["object"] ?? "";
            item.Outcome ??= (string?)row["execution"] ?? "";
            item.Error ??= (string?)row["reason"] ?? (item.Outcome is "failed" or "not-verified" ? item.NativeMessage : null);
            return item;
        }).ToList();
        if (data["synchronized"] == null)
        {
            result.Synchronized = result.Items.Count(i => i.Outcome == "completed");
            result.Failed = result.Items.Count(i => i.Outcome is "failed" or "unknown" or "not-verified");
            result.SkippedEqual = result.Items.Count(i => i.Outcome == "verified-equal" || i.StateBefore == "Equal"
                && i.RefreshMessage == null && i.Outcome is not ("verify-before-export" or "not-verified" or "failed"));
        }
        if (dryRun && data["wouldSynchronize"] is JsonValue planned) result.Synchronized = (int)planned;
        return result;
    }
    public void Dispose() { }
}
