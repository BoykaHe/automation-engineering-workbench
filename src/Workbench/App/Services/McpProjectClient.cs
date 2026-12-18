using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Contracts.Models.Errors;
using TiaOpenness.Core.Abstractions;
using TiaOpenness.Core.Inspection;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaMcp.Core.Security;

namespace TiaOpenness.Gui.Services;

/// <summary>What happened to one file of an import batch.</summary>
public enum ItemOutcome
{
    /// <summary>The file was imported.</summary>
    Done,
    /// <summary>The host reported a failure; nothing about the file is uncertain.</summary>
    Failed,
    /// <summary>The batch stopped before the file was sent.</summary>
    NotRun,
    /// <summary>The apply was sent and its outcome is not confirmed.</summary>
    Unknown,
}

/// <summary>
/// One import batch as the workbench reports it: the frozen <see cref="ExportResult"/>, whose Failed counts only failures the host
/// reported, and the outcome of each of its items in the same order, which the frozen contract has no field for.
/// </summary>
internal sealed record ImportBatch(ExportResult Result, IReadOnlyList<ItemOutcome> Outcomes)
{
    internal int Unknown => Outcomes.Count(outcome => outcome == ItemOutcome.Unknown);
    internal int NotRun => Outcomes.Count(outcome => outcome == ItemOutcome.NotRun);

    /// <summary>A result from another client, whose items are only done or failed.</summary>
    internal static ImportBatch From(ExportResult result)
        => new(result, result.Items.Select(item => item.Succeeded ? ItemOutcome.Done : ItemOutcome.Failed).ToArray());
}

public sealed partial class McpProjectClient : IProjectClient
{
    public sealed record Receipt(string Tool, string Phase, string Json) : ListRow
    { public string Label => Tool + " · " + Phase; }
    public ObservableCollection<Receipt> Receipts { get; } = [];
    public IMcpSessionClient Session { get; }
    public int ProcessId { get; set; }
    public string ExpectedProjectFile { get; set; } = "";
    public string LastEnvelope { get; private set; } = "";
    public event EventHandler? ResultChanged;
    public bool IsRunning => Session.SessionKey != null;
    public bool IsDemo => false;
    public event EventHandler<ProjectLogEventArgs>? Log;
    public event EventHandler<ProgressEventArgs>? Progress { add { } remove { } }
    public event EventHandler? Exited;
    public McpProjectClient(IMcpSessionClient session) { Session = session; session.Detached += OnDetached; }
    internal bool LostTransport { get; private set; }
    private void OnDetached(object? sender, EventArgs args)
    {
        LostTransport = args is SessionTransportLostEventArgs;
        Exited?.Invoke(this, args);
    }
    public void AttachSession(bool demo, string opennessVersion)
    {
        if (demo) throw new InvalidOperationException(Loc.Current["Session.StartDemo"]);
        if (!IsRunning) throw new InvalidOperationException("Select and attach an MCP session first.");
    }
    internal async Task<JsonObject> Read(string tool, Dictionary<string, object?>? arguments = null, CancellationToken token = default)
        => (await ReadEnvelopeAsync(tool, arguments, token))["data"] as JsonObject ?? new();

    private async Task<JsonObject> ReadEnvelopeAsync(string tool, Dictionary<string, object?>? arguments = null, CancellationToken token = default)
    {
        var envelope = await Session.CallAsync(tool, arguments ?? new(), token);
        LastEnvelope = envelope.ToJsonString(new() { WriteIndented = true });
        string phase = arguments?.TryGetValue("mode", out var mode) == true ? mode?.ToString() ?? "result"
            : arguments?.TryGetValue("dryRun", out var dryRun) == true ? dryRun is true ? "preview" : "apply" : "result";
        Receipts.Add(new(tool, phase, LastEnvelope));
        while (Receipts.Count > 100) Receipts.RemoveAt(0);
        ResultChanged?.Invoke(this, EventArgs.Empty);
        Log?.Invoke(this, new() { Line = tool + ": " + envelope.ToJsonString() });
        if ((bool?)envelope["ok"] != true)
        {
            string code = (string?)envelope["error"]?["code"] ?? "INTERNAL_ERROR";
            if (tool == "CompilePlcSoftware" && phase == "apply" && code == "COMPILE_ERRORS"
                && (string?)envelope["meta"]?["execution"] == "completed")
                throw new CompilerErrors(envelope);
            var failure = new InvalidOperationException(code + ": " + ToolResultText.Error(code) + " " + (string?)envelope["error"]?["message"]);
            failure.Data["McpErrorCode"] = code;
            failure.Data["McpErrorRefusal"] = ToolResultText.Refusal(envelope);
            failure.Data["McpErrorCondition"] = (string?)(envelope["error"]?["details"] as JsonObject)?["condition"];
            failure.Data[McpExecution] = (string?)envelope["meta"]?["execution"];
            // A failed VCI apply may have written files and mappings first; its data says which.
            if (tool is "SynchronizeVersionControlWorkspace" or "ConnectProjectToWorkspace" && phase == "apply"
                && code is "NATIVE_OPERATION_FAILED" or "PARTIAL_FAILURE" or "OUTCOME_UNKNOWN")
                failure.Data["VciResult"] = envelope["data"];
            throw failure;
        }
        return envelope;
    }
    private bool Supports(string tool, string parameter) => Session.ToolSchema(tool)?["properties"]?[parameter] != null;
    internal Task<JsonObject> Write(string tool, Dictionary<string, object?> arguments, CancellationToken token = default, string? expectedProject = null)
        => PreviewThenApply(tool, arguments, expectedProject ?? (string?)Session.State?["binding"]?["projectFile"] ?? ExpectedProjectFile, null, token);

    // A step of a pinned batch: the host refuses the write if the project binding differs from the pinned file.
    internal Task<JsonObject> Write(string tool, Dictionary<string, object?> arguments, BindingPin pin)
        => PreviewThenApply(tool, arguments, pin.ProjectFile, pin, CancellationToken.None);

    // A step of a run that is not pinned yet writes as an unpinned call does; once pinned it is a pinned step.
    private Task<JsonObject> WriteStep(string tool, Dictionary<string, object?> arguments, BindingPin? pin)
        => pin == null ? Write(tool, arguments, CancellationToken.None) : Write(tool, arguments, pin);

    private const string ApplyDispatched = "McpApplyDispatched", McpExecution = "McpExecution";

    private async Task<JsonObject> PreviewThenApply(string tool, Dictionary<string, object?> arguments, string binding, BindingPin? pin,
        CancellationToken token)
    {
        bool candidate = Supports(tool, "mode");
        if (Supports(tool, "expectedProjectFile")) arguments["expectedProjectFile"] = binding;
        if (Supports(tool, "confirm")) arguments["confirm"] = false;
        arguments[candidate ? "mode" : "dryRun"] = candidate ? "preview" : true;
        var preview = await Read(tool, arguments, token);
        if (Supports(tool, "expectedPlanHash"))
            arguments["expectedPlanHash"] = (string?)preview["plan"]?["hash"] ?? (string?)preview["planHash"]
                ?? (string?)preview["evidence"]?["planHash"]
                ?? throw new InvalidDataException("The preview did not return the required plan hash.");
        if (Supports(tool, "expectedInventoryHash") && preview["inventoryHash"] is JsonValue inventory)
            arguments["expectedInventoryHash"] = inventory.GetValue<string>();
        arguments[candidate ? "mode" : "dryRun"] = candidate ? "apply" : false;
        if (Supports(tool, "confirm")) arguments["confirm"] = true;
        // A pinned batch applies only while the session, TIA process and project are still the ones it started with.
        Verify(pin);
        // Approval is performed by the host's ordinary FoundationV4Tool; the panel cannot grant it.
        try { return await Read(tool, arguments, token); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            error.Data[ApplyDispatched] = true;
            throw;
        }
    }

    /// <summary>
    /// The session, TIA process and project file a batch runs against. A revision, progress or binding-epoch notice is not part of
    /// it, and the file compares as the host's write digest does.
    /// </summary>
    internal sealed record BindingPin(string SessionKey, string ProcessId, string FileKey, string ProjectFile);

    internal BindingPin? CurrentBinding()
    {
        var bound = Session.State?["binding"];
        string? key = Session.SessionKey, process = bound?["processId"]?.ToString(), file = (string?)bound?["projectFile"];
        return string.IsNullOrEmpty(key) || process is null or "" or "0" || string.IsNullOrWhiteSpace(file) ? null
            : new(key, process, ProjectFileKey(file), file);
    }

    /// <summary>Takes the binding a write batch runs against; without a bound session, process and project it does not start.</summary>
    internal BindingPin PinBinding() => CurrentBinding() ?? throw new InvalidOperationException(Loc.Current["Project.BindingMissing"]);

    internal bool Holds(BindingPin pin) => CurrentBinding() is { } now && now with { ProjectFile = pin.ProjectFile } == pin;

    internal void Verify(BindingPin? pin)
    {
        if (pin != null && !Holds(pin)) throw new BindingChangedException();
    }

    // A run that starts unbound pins the first binding it sees; once pinned, every later step verifies it.
    private BindingPin? Pin(BindingPin? pin)
    {
        if (pin == null) return CurrentBinding();
        Verify(pin);
        return pin;
    }

    internal sealed class BindingChangedException(string? message = null)
        : InvalidOperationException(message ?? Loc.Current["Project.BindingChanged"]);

    // The host may answer an open or attach of this client before its binding notice. Until then the session still names the previous
    // project, and a read pins nothing: that notice is this client's own open, not a switch by another one. Only another session,
    // process or file ends the wait; a new epoch of the previous project does not. An open runs in the session's own process, so
    // only an attach names one to compare. Reopening the bound project under a spelling no rule maps to it (an 8.3 alias) keeps
    // waiting, so the next switch is then taken for the notice.
    private BindingPin? superseded;
    private void Opened(string file, BindingPin? before, int? process = null)
        => superseded = before != null && Holds(before) && (before.FileKey != ProjectFileKey(file)
            || process is { } id && before.ProcessId != id.ToString(System.Globalization.CultureInfo.InvariantCulture)) ? before : null;

    // The same for the steps of a read: its pages and rows all come from one project, or the read stops.
    // Limit: a read reply names no project, process or epoch, so this compares the session state the host pushes. A notice that arrives
    // after the reply is seen at the next step; one that arrives after the last reply is not seen by this read, only by the reload the
    // notice itself starts. Closing that gap needs a binding epoch in the reply's meta, which is a contract change.
    private BindingPin? PinRead(BindingPin? pin)
    {
        if (pin == null)
        {
            var current = CurrentBinding();
            if (superseded != null && (current == null || Holds(superseded))) return null;
            superseded = null;
            return current;
        }
        return Holds(pin) ? pin : throw new BindingChangedException(Loc.Current["Project.ReadBindingChanged"]);
    }

    /// <inheritdoc/>
    public Action TrackProject()
    {
        var pin = PinRead(null);
        return () => pin = PinRead(pin);
    }

    /// <summary>
    /// One spelling per project file, as the host's write digest compares them: the absolute Windows path with one
    /// separator, no dot segments and upper case. A path the identity rules reject keeps its own upper-case spelling.
    /// </summary>
    internal static string ProjectFileKey(string? file)
    {
        if (string.IsNullOrEmpty(file)) return string.Empty;
        try { return TiaMcp.Adapters.Contracts.ProjectFileIdentity.AbsoluteFile(Path.GetFullPath(file)).ToUpperInvariant(); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { /* swallow(parse-fallback): an unparsable path still names itself, it just matches no other spelling. */
            return file.ToUpperInvariant(); }
    }
    public async Task<IReadOnlyList<ProjectProcessObservation>> ListProcessesAsync()
    {
        var data = await Read("ListPortalProcessProjects");
        var records = ProcessRecords(data);
        var rows = await ProcessRowsAsync(data, records);
        foreach (var record in records) _processStarts[(int)record["processId"]!] = (string?)record["osStartTimeUtc"];
        return rows.Select((row, i) => new ProjectProcessObservation(row, ObserveLease(TiaMcp.Core.Protocol.Locations.DataLocations.Current.LeasesDirectory,
            row.ProcessId, (string?)records[i]["osStartTimeUtc"]))).ToArray();
    }

    // OS start times of the processes listed last: a lease file is named after the process ID and its start time.
    private readonly Dictionary<int, string?> _processStarts = [];
    /// <summary>Who holds a listed TIA process now, read from its lease file; needs no session.</summary>
    internal ProjectLeaseState LeaseOf(int processId) => ObserveLease(TiaMcp.Core.Protocol.Locations.DataLocations.Current.LeasesDirectory, processId,
        _processStarts.GetValueOrDefault(processId));

    internal static ProjectLeaseState ObserveLease(string directory, int pid, string? startTime)
    {
        if (pid <= 0 || !DateTimeOffset.TryParseExact(startTime, "O", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var start)) return ProjectLeaseState.Unknown;
        // FoundationProcessLease owns PID/start-time files with FileShare.None. Discovery only reads an existing file.
        string name = FormattableString.Invariant($"{pid}-{start.UtcTicks}.lease");
        try
        {
            using var reader = File.Open(Path.Combine(directory, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ProjectLeaseState.Available;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (error is FileNotFoundException or DirectoryNotFoundException) return ProjectLeaseState.Available;
            if (error is IOException && (error.HResult & 0xffff) == 32) return ProjectLeaseState.Held;
            System.Diagnostics.Trace.TraceInformation("Cannot observe the lease for PID {0}: {1}", pid, error.Message);
            return ProjectLeaseState.Unknown;
        }
    }

    private static JsonObject[] ProcessRecords(JsonObject data) =>
        (data["processes"] as JsonArray ?? data["items"] as JsonArray ?? new()).Select(Decode).OfType<JsonObject>().ToArray();

    private async Task<PortalProcessInfo[]> ProcessRowsAsync(JsonObject data, JsonObject[] processes)
    {
        if (processes.Length == 0) return [];
        var info = await Read("GetPortalInfo", new() { ["includeProcesses"] = true, ["includeSessions"] = false, ["includeProducts"] = false });
        var modes = (info["evidence"]?["processes"] as JsonArray ?? new()).Select(Decode).OfType<JsonObject>()
            .ToDictionary(p => (int)p["id"]!, p => (string?)p["mode"]);
        return processes.Select(p => new PortalProcessInfo
        {
            ProcessId = (int)p["processId"]!, ProjectPath = (string?)p["projectPath"],
            Release = (string?)data["releaseKey"] ?? (string?)Session.State?["releaseKey"] ?? "",
            UiMode = modes.TryGetValue((int)p["processId"]!, out var mode) ? mode : null,
        }).ToArray();
    }

    public async Task<SessionState> ConnectAsync(bool withUserInterface, int? processId = null)
    {
        var data = await Read("ListPortalProcessProjects");
        var processes = ProcessRecords(data);
        int requested = processId ?? ProcessId;
        var selected = processes.Where(p => requested != 0 ? (int?)p["processId"] == requested :
            !string.IsNullOrEmpty(ExpectedProjectFile) && string.Equals((string?)p["projectPath"], ExpectedProjectFile, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        if (requested == 0 && selected.Length != 1 && processes.Length > 1)
        {
            throw new PortalProcessSelectionRequiredException(await ProcessRowsAsync(data, processes));
        }
        if (selected.Length != 1) throw new InvalidOperationException("Choose a TIA process ID and exact project file. Start TIA manually if none is listed.");
        int pid = (int)selected[0]["processId"]!;
        string file = (string?)selected[0]["projectPath"] ?? "";
        ProcessId = pid;
        if (Supports("ConnectPortal", "mode"))
            await Write("ConnectPortal", CandidateProcess(selected[0]), expectedProject: "");
        else await Read("ConnectPortal", new() { ["processId"] = pid });
        ProjectInfo? project = null;
        if (!string.IsNullOrWhiteSpace(file))
        {
            var before = CurrentBinding();
            if (Supports("AttachOpenProject", "mode"))
            {
                var arguments = CandidateProcess(selected[0]); arguments["projectPath"] = file; arguments["reuseOpen"] = true;
                await Write("AttachOpenProject", arguments, expectedProject: file);
            }
            else await Read("AttachOpenProject", new() { ["projectName"] = Path.GetFileNameWithoutExtension(file), ["expectedProjectFile"] = file });
            Opened(file, before, pid);
            ExpectedProjectFile = file; project = new() { Path = file, Name = Path.GetFileNameWithoutExtension(file) };
        }
        return new() { Connected = true, OpennessVersion = (string?)Session.State?["releaseKey"] ?? "", OpenProject = project! };
    }
    /// <summary>Connects to one TIA process without opening or attaching a project.</summary>
    internal async Task ConnectProcessAsync(int processId)
    {
        var process = ProcessRecords(await Read("ListPortalProcessProjects")).SingleOrDefault(p => (int?)p["processId"] == processId)
            ?? throw new InvalidOperationException("The chosen TIA process is no longer running.");
        ProcessId = processId;
        if (Supports("ConnectPortal", "mode")) await Write("ConnectPortal", CandidateProcess(process), expectedProject: "");
        else await Read("ConnectPortal", new() { ["processId"] = processId });
    }
    private static Dictionary<string, object?> CandidateProcess(JsonObject process)
        => new() { ["processId"] = (int)process["processId"]!, ["processStartUtc"] = (string?)process["osStartTimeUtc"]
            ?? throw new InvalidOperationException("The selected process has no observed OS start time. Refresh its metadata before connecting.") };
    public async Task<SessionState> DisconnectAsync()
    {
        if (Supports("DisconnectPortal", "mode")) await Write("DisconnectPortal", new());
        else await Read("DisconnectPortal");
        return new() { Connected = false };
    }
    public async Task<ProjectInfo> OpenProjectAsync(string path)
    {
        var before = CurrentBinding();
        if (Supports("OpenProject", "projectPath"))
        {
            var processes = await Read("ListPortalProcessProjects");
            var process = (processes["processes"] as JsonArray ?? new()).Select(Decode).OfType<JsonObject>().Single(p => (int?)p["processId"] == ProcessId);
            var arguments = CandidateProcess(process); arguments["projectPath"] = path;
            await Write("OpenProject", arguments, expectedProject: path);
        }
        else await Write("OpenProject", new() { ["path"] = path });
        Opened(path, before);
        ExpectedProjectFile = path; return new() { Path = path, Name = Path.GetFileNameWithoutExtension(path) };
    }
    public async Task SaveProjectAsync() => await Write("SaveProject", new());
    public async Task<List<DeviceInfo>> ListDevicesAsync()
    {
        var data = await Read("GetProjectTree");
        string tree = (string?)data["value"] ?? (string?)data["projectTree"] ?? "";
        var devices = new List<DeviceInfo>();
        foreach (Match match in Regex.Matches(tree, @"(PlcSoftware|HmiTarget|HmiSoftware): (.*?) \[softwarePath=(.*?)\]"))
            devices.Add(new() { Id = match.Groups[3].Value, Name = match.Groups[2].Value, DisplayName = match.Groups[2].Value,
                TypeName = match.Groups[1].Value switch { "HmiSoftware" => "WinCC Unified", "HmiTarget" => "WinCC Classic", _ => "" },
                Category = match.Groups[1].Value == "PlcSoftware" ? "Plc" : "Hmi" });
        return devices;
    }
    public async Task<IReadOnlyList<string>?> ListScreensAsync(string hmi)
    {
        if (!Supports("ListHmiScreens", "softwarePath")) return null;
        var data = await Read("ListHmiScreens", new() { ["softwarePath"] = hmi });
        return (data["items"] as JsonArray)?.Select(n => n!.GetValue<string>()).ToArray();
    }

    public async Task<(int? Tags, int? Alarms)> HmiCountsAsync(DeviceInfo hmi)
    {
        int? tags = null, alarms = null;
        var pin = PinRead(null);
        if (Supports("ListHmiTags", "softwarePath"))
        {
            var inventory = await Read("ListHmiTags", new() { ["softwarePath"] = hmi.Id });
            tags = (inventory["items"] as JsonArray)?.Count;
            pin = PinRead(pin);
        }
        if (hmi.TypeName == "WinCC Unified" && Supports("GetUnifiedAlarmCommon", "category"))
        {
            var inventory = await Read("GetUnifiedAlarmCommon", new() { ["softwarePath"] = hmi.Id, ["category"] = "discreteAlarms", ["limit"] = 1 });
            alarms = (int?)inventory["evidence"]?["expectedCount"];
            PinRead(pin);
        }
        return (tags, alarms);
    }

    public async Task<IReadOnlyList<SoftwareUnitInfo>> ListUnitsAsync(string plc)
    {
        if (!Supports("ListPlcSoftwareUnits", "includeContents")
            || !TiaMcp.Adapters.Contracts.OpennessApi.PlcUnits.Includes((string?)Session.State?["releaseKey"] ?? "")) return [];
        var units = new List<SoftwareUnitInfo>();
        int offset = 0;
        BindingPin? pin = null;
        while (true)
        {
            JsonObject data;
            pin = PinRead(pin);
            try { data = await Read("ListPlcSoftwareUnits", new() { ["softwarePath"] = plc, ["offset"] = offset, ["includeContents"] = true }); }
            catch (InvalidOperationException error) when (offset == 0 && Equals(error.Data["McpErrorCode"], "UNSUPPORTED_CAPABILITY"))
            {
                // The release advertises units even when this PLC has no PlcUnitProvider. The host receipt retains the capability result.
                return [];
            }
            pin = PinRead(pin);
            var page = data["evidence"] ?? data;
            foreach (var row in (page["records"] as JsonArray ?? []).Select(Decode).OfType<JsonObject>())
            {
                var blocks = (row["blockGroup"]?["blocks"] as JsonArray ?? []).Select(n => n!.GetValue<string>()).ToArray();
                units.Add(new(row["name"]!.GetValue<string>(), (string?)row["namespacePreset"] ?? "", blocks));
            }
            if (page["nextOffset"]?.GetValue<int>() is not int next) return units;
            if (next <= offset) throw new InvalidOperationException("The software-unit inventory returned a repeated page.");
            offset = next;
        }
    }

    public async Task<IReadOnlyList<BlockMember>> ReadInterfaceAsync(string plc, string block, CancellationToken token = default)
    {
        if (!Supports("RenderPlcBlockDocument", "blockPath") || !TiaMcp.Adapters.Contracts.OpennessApi.PlcDocuments.Includes(
            (string?)Session.State?["releaseKey"] ?? "")) return [];
        token.ThrowIfCancellationRequested();
        var page = await Read("RenderPlcBlockDocument", new() { ["softwarePath"] = plc, ["blockPath"] = block }, CancellationToken.None);
        string markdown = (string?)page["evidence"]?["markdown"] ?? "";
        var members = new List<BlockMember>();
        bool table = false;
        foreach (string line in markdown.Split('\n'))
        {
            if (!table) { table = line.TrimEnd() == "| Section | Name | Datatype |"; continue; }
            if (line.StartsWith("|---", StringComparison.Ordinal)) continue;
            var match = Regex.Match(line, @"^\| ([^|]*) \| \x60(.*)\x60 \| (.*) \|\r?$");
            if (!match.Success) break;
            members.Add(new(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value.Replace(@"\|", "|"), ""));
        }
        return members;
    }

    internal static JsonNode? Decode(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out string? json) && json
        .StartsWith("{", StringComparison.Ordinal)
        ? JsonNode.Parse(json) : node;
    internal static BlockInfo Block(JsonObject data, string path)
    {
        string name = (string?)data["name"] ?? "";
        var attributes = (data["attributes"] as JsonArray ?? new()).OfType<JsonObject>();
        string? Attribute(string field) => attributes.FirstOrDefault(a => (string?)a["name"] == field)?["value"]?.ToString();
        string kind = (string?)data["typeName"] ?? (string?)data["kind"] ?? "";
        return new() { Name = name, Path = path, FolderPath = path.Contains('/') ? path[..path.LastIndexOf('/')] : "",
            Kind = kind.Contains("OB", StringComparison.Ordinal) ? BlockKind.OB : kind.Contains("FB", StringComparison.Ordinal) ? BlockKind.FB
                : kind.Contains("FC", StringComparison.Ordinal) ? BlockKind.FC : kind.Contains("DB", StringComparison.Ordinal) ? BlockKind.DB : BlockKind
                    .Unknown,
            Number = int.TryParse(data["number"]?.ToString() ?? Attribute("Number"), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int number) ? number : null,
            IsConsistent = (bool?)data["isConsistent"] == true, IsKnowHowProtected = (bool?)data["isKnowHowProtected"] == true,
            ProgrammingLanguage = (string?)data["programmingLanguage"] ?? "", HeaderAuthor = Attribute("HeaderAuthor") ?? "" };
    }
    private static string Escape(string name) => Uri.EscapeDataString(name);
    public async Task<string> DescribeBlockLogicAsync(string softwarePath, string blockPath, CancellationToken token = default)
        => (await ReadBlockLogicAsync(softwarePath, blockPath, token)).Readable;

    public async Task<ProjectBlockLogic> ReadBlockLogicAsync(string softwarePath, string blockPath, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var sessionKey = Session.SessionKey;
        var data = await Read("DescribePlcBlockLogic", new() { ["softwarePath"] = softwarePath, ["blockPath"] = blockPath }, CancellationToken.None);
        if (data["export"]?["id"] is JsonValue saved && data["continuation"] != null)
        {
            string full = await ReadExportTextAsync(saved.GetValue<string>(), sessionKey, token);
            data = JsonNode.Parse(full)?["data"] as JsonObject ?? throw new InvalidDataException(Loc.Current["Project.IncompleteDiagram"]);
        }
        if ((string?)data["evidence"]?["xmlContent"] == "interface-only")
            throw new InvalidOperationException((string?)data["summary"] ?? Loc.Current["Project.NoSource"]);
        string readable = (string?)data["readable"] ?? "";
        if (data["networkSourceId"] is not JsonValue id) return new(readable);
        // The drawing is optional. Any failure to read its source, including the transport, keeps the listing.
        try { return new(readable, await ReadExportTextAsync(id.GetValue<string>(), sessionKey, token,
            TiaMcp.Logic.ModelContextProtocol.PlcProgramRenderer.MaxNetworkSourceChars)); }
        catch (Exception error) when (Session.SessionKey == sessionKey && !token.IsCancellationRequested && error is not OutOfMemoryException)
        { return new(readable, DiagramReadError: error.Message); }
    }

    private async Task<string> ReadExportTextAsync(string id, string? sessionKey, CancellationToken token, int maxLength = int.MaxValue)
    {
        var text = new StringBuilder();
        int? total = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var offset = text.Length;
            if (Session.SessionKey != sessionKey) throw new InvalidDataException(Loc.Current["Project.IncompleteDiagram"]);
            // The call journal already records each read. Do not copy raw PLC network XML into GUI activity logs.
            var page = await Session.CallAsync("GetExportContent", new Dictionary<string, object?> { ["exportId"] = id, ["offset"] = offset }, token);
            if ((bool?)page["ok"] != true)
                throw new InvalidDataException((string?)page["error"]?["message"] ?? Loc.Current["Project.IncompleteDiagram"]);
            var paging = page["meta"]?["paging"];
            var data = page["data"];
            total ??= (int?)paging?["total"];
            if (total > maxLength) throw new InvalidDataException(Loc.Current["Project.DiagramTooLarge"]);
            if (Session.SessionKey != sessionKey || (string?)data?["export"]?["id"] != id || (int?)paging?["offset"] != offset
                || total is null || (int?)paging?["total"] != total || data?["text"]?.GetValue<string>() is not { } chunk
                || (int?)data["returned"] != chunk.Length || chunk.Length > total - offset)
                throw new InvalidDataException(Loc.Current["Project.IncompleteDiagram"]);
            text.Append(chunk);
            if ((bool?)paging["complete"] == true && total == text.Length) return text.ToString();
            if (chunk.Length == 0 || (int?)paging["nextOffset"] != text.Length)
                throw new InvalidDataException(Loc.Current["Project.IncompleteDiagram"]);
        }
    }

    public async Task<List<TagInfo>> ListPlcTagsAsync(string plc, string table, bool includeUnits, CancellationToken token = default)
    {
        bool supportsUnits = Supports("ListPlcTags", "includeUnits");
        var pin = PinRead(null);
        // Older releases require a table for each declaration read. Their table inventory returns root names.
        var tables = new List<string> { table };
        if (table.Length == 0 && !(supportsUnits && includeUnits))
        {
            var inventory = await Read("ListPlcTagTables", new() { ["softwarePath"] = plc }, token);
            tables = inventory["items"]!.AsArray()
                .Select(item => TiaMcp.Adapters.Contracts.ObjectPathEncoding.EncodeSegment(item!.GetValue<string>())).ToList();
        }
        var tags = new List<TagInfo>();
        foreach (string path in tables)
        {
            var args = new Dictionary<string, object?> { ["plc"] = plc, ["table"] = path };
            if (supportsUnits) args["includeUnits"] = includeUnits;
            pin = PinRead(pin);
            var data = await Read("ListPlcTags", args, token);
            foreach (var item in data["items"]!.AsArray())
            {
                string identity = item!["path"]!.GetValue<string>();
                tags.Add(new() { Name = item["name"]!.GetValue<string>(), DataType = item["dataType"]!.GetValue<string>(),
                    LogicalAddress = item["value"]!.GetValue<string>(), TableName = identity[..identity.LastIndexOf('/')],
                    Comment = (string?)item["comment"] ?? "" });
            }
        }
        PinRead(pin);
        return tags;
    }

    public async Task<List<BlockInfo>> ListBlocksAsync(string deviceId) => (await ListBlocksAsync(deviceId, null, PinRead)).Blocks;

    // The listing checks the binding before each page and after the last, so its pages come from one project. The caller's check says
    // whether a change stops a batch or a read.
    private async Task<(List<BlockInfo> Blocks, BindingPin? Pin)> ListBlocksAsync(string deviceId, BindingPin? pin, Func<BindingPin?, BindingPin?> check)
    {
        var result = new List<BlockInfo>();
        string? cursor = null;
        do
        {
            pin = check(pin);
            var arguments = new Dictionary<string, object?> { ["softwarePath"] = deviceId, ["limit"] = 100 };
            if (cursor != null) arguments["cursor"] = cursor;
            var envelope = await ReadEnvelopeAsync("ListPlcBlocks", arguments);
            foreach (var block in (envelope["data"]?["items"] as JsonArray ?? new()).OfType<JsonObject>())
                result.Add(Block(block, (string?)block["path"] ?? Escape((string?)block["name"] ?? "")));
            cursor = (string?)envelope["meta"]?["paging"]?["nextCursor"];
        } while (!string.IsNullOrEmpty(cursor));
        return (result, check(pin));
    }
    public Task<ExportResult> ExportBlocksAsync(string deviceId, IEnumerable<string> blocks, string outputDirectory, ExportFormat format)
        => ExportAsync(deviceId, blocks, outputDirectory, format, CancellationToken.None);
    internal async Task<ExportResult> ExportAsync(string deviceId, IEnumerable<string> blocks, string outputDirectory, ExportFormat format,
            CancellationToken token, bool stripVolatile = false, IProgress<Stubs.AtlasProgress>? progress = null)
    {
        // One binding for the whole export: a change of session, TIA process or project stops it rather than mix two projects' files.
        // A run that starts unbound pins the first binding it sees; until then the host refuses the export itself.
        var pin = CurrentBinding();
        Directory.CreateDirectory(outputDirectory);
        if (format == ExportFormat.Source)
        {
            var sourcePaths = blocks.ToArray();
            if (sourcePaths.Length == 0)
            {
                (var listed, pin) = await ListBlocksAsync(deviceId, pin, Pin);
                sourcePaths = listed.Select(b => b.Path).OfType<string>().ToArray();
            }
            string filePath = Path.Combine(outputDirectory, "blocks.scl");
            var arguments = new Dictionary<string, object?> { ["softwarePath"] = deviceId, ["blockPaths"] = sourcePaths, ["filePath"] = filePath };
            token.ThrowIfCancellationRequested();
            pin = Pin(pin);
            await WriteStep("GeneratePlcSourceFromBlocks", arguments, pin);
            // The tool takes no expectedProjectFile, so the host cannot refuse a rebind: a change seen after the apply leaves the
            // project the source came from unknown.
            if (pin != null && !Holds(pin))
                throw new InvalidOperationException(Loc.Current.T("Project.BatchUnknown", Loc.Current["Project.BindingChanged"]));
            return new() { OutputDirectory = outputDirectory, Requested = sourcePaths.Length, Succeeded = sourcePaths.Length,
                Items = sourcePaths.Select(path => new ExportedItem { BlockPath = path, FilePath = filePath, Succeeded = true }).ToList() };
        }
        var paths = blocks.ToArray();
        if (paths.Length == 0)
        {
            (var listed, pin) = await ListBlocksAsync(deviceId, pin, Pin);
            paths = listed.Select(b => b.Path).OfType<string>().ToArray();
        }
        var result = new ExportResult { OutputDirectory = outputDirectory, Requested = paths.Length };
        foreach (string path in paths)
        {
            progress?.Report(new(result.Succeeded, result.Requested, path));
            token.ThrowIfCancellationRequested();
            pin = Pin(pin);
            string file = await ExportBlockXmlAsync(deviceId, path, outputDirectory, null, stripVolatile, preservePath: true, pin);
            result.Items.Add(new() { BlockPath = path, FilePath = file, Succeeded = true }); result.Succeeded++;
        }
        Pin(pin);
        return result;
    }
    internal bool SupportsVolatileFilter => Supports("ExportPlcBlock", "stripVolatile");
    internal bool SupportsUnitExport => Supports("ExportPlcBlock", "unitName");
    // The host previews only new XML files in existing directories. Validate the entire object path before creating any group.
    private static void PrepareExportGroups(string directory, string path)
    {
        string[] names = path.Split('/').Select(TiaMcp.Adapters.Contracts.ObjectPathEncoding.DecodeSegment).ToArray();
        char[] invalid = Path.GetInvalidFileNameChars();
        if (names.Length > 64 || names.Any(name => string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(invalid) >= 0)
            || names.SkipLast(1).Any(name => name.EndsWith(' ') || name.EndsWith('.')))
            throw new InvalidDataException(Loc.Current["Project.InvalidExportPath"]);

        // Leave missing roots and existing files to the host's normal preview refusal.
        if (names.Length == 1 || !Directory.Exists(directory)) return;
        var root = new DirectoryInfo(directory);
        string prefix = root.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string output = Path.GetFullPath(Path.Combine(root.FullName, Path.Combine(names) + ".xml"));
        if (!PathContainment.IsWithin(output, prefix, allowRoot: false, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.Current["Project.InvalidExportPath"]);
        var parent = new DirectoryInfo(Path.GetDirectoryName(output)!);
        for (var current = parent; current != null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(Loc.Current["Project.InvalidExportPath"]);
        parent.Create();
    }

    internal Task<string> ExportBlockXmlAsync(string plc, string path, string directory, string? unit, bool stripVolatile, bool preservePath)
        => ExportBlockXmlAsync(plc, path, directory, unit, stripVolatile, preservePath, null);

    private async Task<string> ExportBlockXmlAsync(string plc, string path, string directory, string? unit, bool stripVolatile, bool preservePath,
        BindingPin? pin)
    {
        var arguments = new Dictionary<string, object?> { ["softwarePath"] = plc, ["blockPath"] = path, ["exportPath"] = directory,
            ["preservePath"] = preservePath };
        if (unit != null)
        {
            if (!SupportsUnitExport) throw new InvalidOperationException(Loc.Current["Project.MissingExport"]);
            arguments["unitName"] = unit;
        }
        if (stripVolatile && SupportsVolatileFilter) arguments["stripVolatile"] = true;
        if (preservePath) PrepareExportGroups(directory, path);
        var data = await WriteStep("ExportPlcBlock", arguments, pin);
        return (string?)data["outputFile"] ?? (string?)data["filePath"] ?? (string?)data["items"]?[0]?["result"]?["data"]?["files"]?[0]?["path"] ?? "";
    }

    internal bool SupportsVerifiedImport => Supports("ImportPlcBlockVerified", "previewToken");
    internal async Task<bool> ImportVerifiedAsync(string plc, string block, string file, string directory, Func<string, bool> review)
    {
        var arguments = new Dictionary<string, object?> { ["softwarePath"] = plc, ["blockPath"] = block, ["importPath"] = file,
            ["evidenceDirectory"] = directory, ["dryRun"] = true };
        var preview = await Read("ImportPlcBlockVerified", arguments);
        var evidence = preview["evidence"];
        string? token = (string?)evidence?["token"];
        string? backup = (string?)evidence?["backup"]?["path"];
        string? planned = (string?)evidence?["plannedPath"];
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(backup) || string.IsNullOrEmpty(planned))
            throw new InvalidDataException(Loc.Current["Project.ImportEvidenceMissing"]);
        if (!review(string.Join("\n", plc + " / " + block, file, backup, planned))) return false;
        arguments["dryRun"] = false;
        arguments["previewToken"] = token;
        var applied = await Read("ImportPlcBlockVerified", arguments);
        if ((bool?)applied["evidence"]?["verificationSuccess"] != true)
            throw new InvalidDataException(Loc.Current["Project.ReadbackFailed"]);
        return true;
    }

    /// <summary>
    /// Imports the files one by one into the project bound when the batch starts. Every write names that project, and a change of
    /// session, TIA process or project stops the batch, and so does a failure: each file is then done, failed, not executed or, when
    /// its apply was sent and the outcome is not confirmed, unknown. Unknown is never counted as failed. Nothing is retried or rolled back.
    /// </summary>
    public async Task<ExportResult> ImportBlocksAsync(string deviceId, IEnumerable<string> files, bool overwrite)
        => (await ImportAsync(deviceId, files, overwrite)).Result;

    internal async Task<ImportBatch> ImportAsync(string deviceId, IEnumerable<string> files, bool overwrite)
    {
        var pin = PinBinding();
        var result = new ExportResult();
        var outcomes = new List<ItemOutcome>();
        string? stopped = null;
        foreach (string file in files)
        {
            result.Requested++;
            if (stopped == null && !Holds(pin)) stopped = Loc.Current["Project.BindingChanged"];
            if (stopped != null) { Add(file, ItemOutcome.NotRun, Loc.Current.T("Project.BatchNotRun", stopped)); continue; }
            try
            {
                await Write("ImportPlcBlock", new() { ["softwarePath"] = deviceId, ["groupPath"] = "", ["importPath"] = file, ["overwrite"] = overwrite },
                    pin);
                Add(file, ItemOutcome.Done, null);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                bool changed = error is BindingChangedException, uncertain = !changed && Uncertain(error);
                // The files after the stop say why it stopped: a binding change, an unconfirmed result or a failure.
                stopped = changed ? error.Message
                    : uncertain ? Loc.Current["Project.BatchEarlierUnknown"] : Loc.Current["Project.BatchEarlierFailure"];
                if (changed) Add(file, ItemOutcome.NotRun, Loc.Current.T("Project.BatchNotRun", error.Message));
                else if (uncertain) Add(file, ItemOutcome.Unknown, Loc.Current.T("Project.BatchUnknown", error.Message));
                else Add(file, ItemOutcome.Failed, error.Message);
            }
        }
        return new(result, outcomes);

        void Add(string file, ItemOutcome outcome, string? error)
        {
            if (outcome == ItemOutcome.Done) result.Succeeded++;
            else if (outcome == ItemOutcome.Failed) result.Failed++;
            result.Items.Add(new() { FilePath = file, Succeeded = outcome == ItemOutcome.Done, Error = error });
            outcomes.Add(outcome);
        }
    }

    // A sent apply is settled only when the host reports that it did not start, only read, or completed; anything else, a transport
    // failure included, leaves the project's state unconfirmed.
    internal static bool Uncertain(Exception error)
        => error.Data[ApplyDispatched] is true && error.Data[McpExecution] is not ("not-started" or "read-only" or "completed");
    public async Task<CompileResult> CompileAsync(string deviceId)
    {
        JsonObject data;
        JsonNode? details = null;
        try { data = await Write("CompilePlcSoftware", new() { ["softwarePath"] = deviceId }); }
        catch (CompilerErrors error)
        {
            data = error.Envelope["data"] as JsonObject ?? new();
            details = error.Envelope["error"]?["details"];
        }
        var evidence = data["evidence"];
        var diagnostics = data["attempt"]?["diagnostics"];
        var result = new CompileResult
        {
            State = details != null ? "Error" : (string?)evidence?["effectiveState"] ?? (string?)data["state"] ?? (string?)diagnostics?["state"] ?? "Unknown",
            ErrorCount = (int?)details?["errorCount"] ?? (int?)data["errorCount"]
                ?? (int?)evidence?["rootCounts"]?["errors"] ?? (int?)diagnostics?["rootErrorCount"] ?? 0,
            WarningCount = (int?)details?["warningCount"] ?? (int?)data["warningCount"]
                ?? (int?)evidence?["rootCounts"]?["warnings"] ?? (int?)diagnostics?["rootWarningCount"] ?? 0,
        };
        var messages = data["diagnosticMessages"] ?? evidence?["nodes"] ?? data["nodes"] ?? diagnostics?["messages"] ?? data["messages"];
        if (messages is JsonArray array) ParseCompilerMessages(array, result.Messages, "");
        if (details?["errors"] is JsonArray failures && !result.Messages.Any(m => m.Severity == CompileSeverity.Error))
            foreach (var item in failures.OfType<JsonObject>())
                result.Messages.Add(new() { Severity = CompileSeverity.Error, Target = (string?)item["path"] ?? "",
                    Description = (string?)item["description"] ?? (string?)item["message"] ?? "" });
        return result;
    }

    private sealed class CompilerErrors(JsonObject envelope) : Exception((string?)envelope["error"]?["message"])
    {
        internal JsonObject Envelope { get; } = envelope;
    }

    private static void ParseCompilerMessages(JsonArray nodes, List<CompileMessage> messages, string parent)
    {
        var descendants = nodes.OfType<JsonObject>().Select(node => (string?)node["parentPath"]).ToHashSet(StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            string? state, description, path, code = null;
            if (node is JsonObject fields)
            {
                state = (fields["State"] ?? fields["state"])?.ToString();
                description = (fields["Description"] ?? fields["description"])?.ToString();
                code = fields["ErrorCode"]?.ToString();
                path = (fields["Path"] ?? fields["path"] ?? fields["ObjectPath"])?.ToString();
                if (string.IsNullOrEmpty(path))
                    path = paths.GetValueOrDefault((string?)fields["parentPath"] ?? "", parent);
                if (fields["treePath"] is JsonValue address)
                {
                    // The native collector emits parents first and locates children by collection path.
                    string collection = address + "/messages";
                    paths[collection] = path;
                    if (descendants.Contains(collection)) continue;
                }
                if ((fields["Messages"] ?? fields["messages"]) is JsonArray { Count: > 0 } children)
                {
                    ParseCompilerMessages(children, messages, path);
                    continue;
                }
            }
            else
            {
                // Native descriptions may contain semicolons. Split only at a named diagnostic field.
                string line = node?.ToString() ?? "";
                string Field(string key) => Regex.Match(line,
                    @"(?:^|; )" + key + @"=(.*?)(?=; (?:State|Description|Path|DateTime|ErrorCount|WarningCount)=|$)", RegexOptions.Singleline).Groups[1].Value;
                state = Field("State");
                description = line.StartsWith("State=", StringComparison.Ordinal) ? Field("Description") : line;
                path = Field("Path");
            }
            if (string.IsNullOrWhiteSpace(description)) continue;
            messages.Add(new()
            {
                Target = string.IsNullOrEmpty(path) ? parent : path, Description = description, ErrorCode = code ?? "",
                Severity = Enum.TryParse<CompileSeverity>(state, true, out var severity) ? severity : CompileSeverity.Information,
            });
        }
    }
    public async Task<InspectionReport> InspectAsync(string deviceId, string? blockNamePattern)
    {
        var (blocks, pin) = await ListBlocksAsync(deviceId, null, PinRead);
        var facts = new List<BlockInfo>();
        foreach (var block in blocks)
        {
            facts.Add(Block(await Read("GetPlcBlockInfo", new() { ["softwarePath"] = deviceId, ["blockPath"] = block.Path }), block.Path ?? ""));
            pin = PinRead(pin);
        }
        return InspectionEngine.Run(deviceId, facts, new InspectionOptions { BlockNamePattern = blockNamePattern }, referencedNames: null);
    }
    public void Dispose() { Session.Detached -= OnDetached; }
}
