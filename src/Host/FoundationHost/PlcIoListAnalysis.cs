using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Exchange;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Core.Protocol.V4;

namespace TiaMcp.FoundationHost;

internal static class PlcIoListAnalysis
{
    private const string ReadAddressing = "hardware-addressing.ReadHardwareAddressing";
    private const string Scope = "Only addresses registered at this controller and tag tables of the selected group are covered. "
        + "HMI, other controllers, iDevice transfer areas, F-I/O addresses outside the process image and DB-mapped signals are excluded. "
        + "An empty list is not proof that wiring is complete.";
    private const int RowLimit = 500;
    internal static readonly Definition Definition = new("AnalyzePlcIoList", "AnalyzePlcIoList",
        "[L2][Hardware][READ] Align PLC tags with hardware addresses in a read-only call. Writes io-list.xlsx, address-conflicts.csv, "
        + "tags-without-hardware.csv and hardware-without-tags.csv in a fresh session directory. "
        + "With hardware rules in an enabled component library, libraryMatches names the blocks their author recommends for a module. " + Scope,
        [
            new Argument("softwarePath", Description: FoundationTools.ExactSoftwarePath),
            new Argument("devicePath", "array", Description: "Exact device name segments from GetProjectTree for the CPU station."),
            new Argument("itemPath", "array", Description: "Exact item name segments from the device to the address-controller CPU."),
            new Argument("groupPath", "string", false, "", "Exact tag-table group path relative to the selected PLC or software unit root."),
            new Argument("recursive", "boolean", false, true, "Include tag tables in subgroups."),
            new Argument("maxTables", "integer", false, 128, "Maximum number of tag tables in the export inventory (1..256).", 1, 256),
            new Argument("commentCulture", "string", false, "", "Tag comment culture. Empty selects the first exported culture in ordinal order."),
            new Argument("fileLanguage", "string", false, "zh-CN", "Workbook and CSV header language (zh-CN or en)."),
            new Argument("unitName", "string", false, "", "Exact standard software unit from V16 onward. Empty selects the PLC root.")
        ], "IoListAnalysis");

    internal static FoundationTool Create(IFoundationWorker worker, string release) => new(FoundationTools.ForRelease(Definition, release), worker);

    private sealed class OutputRoot
    {
        internal readonly string Path = System.IO.Path.Combine(TiaMcp.Core.Protocol.Locations.DataLocations.Current.ReportsDirectory,
            "io-lists", Guid.NewGuid().ToString("N"));
    }
    private static readonly ConditionalWeakTable<IFoundationWorker, OutputRoot> Roots = new();

    private static void ValidateOptions(int maxTables, string fileLanguage)
    {
        if (maxTables is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(maxTables), "maxTables must be 1..256.");
        if (fileLanguage is not ("zh-CN" or "en")) throw new ArgumentException("fileLanguage must be zh-CN or en.", nameof(fileLanguage));
    }

    internal static async Task<Envelope> Run(IFoundationWorker worker, JsonObject values, string? release, string id, CancellationToken token)
    {
        int maxTables = (int)values["maxTables"]!;
        string fileLanguage = (string)values["fileLanguage"]!;
        ValidateOptions(maxTables, fileLanguage);
        var addressing = await worker.Call(ReadAddressing, new JsonObject {
            ["devicePath"] = values["devicePath"]!.DeepClone(), ["itemPath"] = values["itemPath"]!.DeepClone(), ["offset"] = 0, ["limit"] = 100
        }, token).ConfigureAwait(false);
        HardwareAddressingWire.Validate(ReadAddressing, addressing);
        var meta = addressing!["Meta"]!;
        if ((bool?)meta["success"] != true) throw new IOException((string?)meta["nativeMessage"] ?? (string?)addressing["Message"]);
        if ((bool?)meta["isAddressController"] != true)
            throw AdapterPreconditionException.Failed("Select the CPU item that provides AddressController.", "address-controller-required", "itemPath");
        var hardware = (meta["registeredAddresses"] as JsonArray ?? throw new InvalidDataException("Missing controller address inventory."))
            .Select(row => HardwareRange(row!)).ToArray();
        string directory = Path.Combine(Roots.GetValue(worker, _ => new OutputRoot()).Path, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var notRead = new List<IoNotRead>();
        JsonObject export;
        JsonArray items;
        List<(string Name, TableData Data)> tables;
        bool keepExport = false;
        try
        {
            export = await ExportTables(worker, values, directory, maxTables, token).ConfigureAwait(false);
            var ownerPath = meta["ownerPath"]?.Deserialize<string[]>();
            string software = (string)export["SoftwarePath"]!;
            if (ownerPath is not { Length: >= 2 } || !software.Split('/').TakeLast(ownerPath.Length)
                    .Select(ObjectPathEncoding.DecodeSegment).SequenceEqual(ownerPath, StringComparer.Ordinal))
                throw AdapterPreconditionException.Failed("Select PLC software belonging to the address-controller CPU.",
                    "software-controller-mismatch", "softwarePath");
            items = export["Items"]!.AsArray();
            tables = ReadTables(items, directory, notRead, token);
            if (items.Count > 0 && tables.Count == 0)
            {
                var evidence = new { softwarePath = software, controllerPath = ownerPath, notRead, scope = Scope,
                    counts = new { selectedTables = items.Count, readTables = 0, notRead = notRead.Count } };
                bool exported = items.Any(item => (string?)item!["Status"] == "exported");
                var failure = new Error("No selected tag table could be read. Inspect notRead.",
                    new IoFailedDetails(exported ? "read-plc-tag-tables" : "export-plc-tag-tables", null));
                return Envelope.Create(evidence, failure, Metadata(release, id, Outcome.ReadFailed, Execution.ReadOnly));
            }
            keepExport = true;
        }
        finally
        {
            if (!keepExport) Directory.Delete(directory, true);
        }
        var list = IoListBuilder.BuildFromTables(hardware, tables, (string)values["commentCulture"]!);
        notRead.AddRange(list.NotRead);
        var files = new Dictionary<string, string>();
        foreach (var (name, bytes) in list.WriteFiles(fileLanguage))
        {
            string path = Path.Combine(directory, name);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(bytes);
            files.Add(name, path);
        }
        var counts = new Dictionary<string, int>(list.Counts) { ["notRead"] = notRead.Count, ["selectedTables"] = items.Count, ["readTables"] = tables.Count };
        object report = new {
            softwarePath = (string)export["SoftwarePath"]!, controllerPath = meta["ownerPath"],
            groupPath = (string)export["GroupPath"]!, recursive = (bool)export["Recursive"]!, unitName = (string?)values["unitName"] ?? "",
            exportDirectory = directory, files, counts, rows = list.Rows.Take(RowLimit), rowsTruncated = list.Rows.Count > RowLimit,
            list.AddressConflicts, list.TagsWithoutHardware, list.HardwareWithoutTags, notRead, list.CommentCulture, scope = Scope
        };
        if (LibraryMatches(hardware, PlcLibraryContractAnalyzer.LoadEnabled()) is { } libraryMatches)
        {
            var extended = JsonNode.Parse(V4Json.Serialize(report))!.AsObject();
            extended["libraryMatches"] = libraryMatches;
            report = extended;
        }
        int notAttempted = items.Count(item => (string?)item!["Status"] == "not-attempted");
        int failedTables = items.Count - tables.Count - notAttempted;
        // Attribute and address evidence alone has no failed table operation.
        int succeeded = failedTables + notAttempted > 0 ? tables.Count : 0;
        var error = notRead.Count == 0 ? null : new Error("Some tables or address attributes could not be read. Inspect notRead.",
            new PartialFailureDetails(succeeded, failedTables, notAttempted));
        return Envelope.Create(report, error, Metadata(release, id, error == null ? Outcome.Succeeded : Outcome.Partial,
            error == null ? Execution.Completed : Execution.Partial));
    }

    // One row for each module that a hardware rule of an enabled library matches. Null without such rules: the reply then has no field for it.
    internal static JsonArray? LibraryMatches(IEnumerable<IoHardwareRange> hardware, LibraryIndex? libraries)
    {
        if (libraries == null || !LibraryHardwareMatch.HasRules(libraries.Cards)) return null;
        // The highest enabled version of each block, as for every lib: reference.
        var cards = libraries.Cards.Where(card => libraries.Find(card.Reference) == card).ToArray();
        var rows = new JsonArray();
        static string ModulePath(IoHardwareRange range) =>
            string.Join("/", (range.SlotPath.Length > 0 ? range.SlotPath : range.OwnerPath).Select(ObjectPathEncoding.EncodeSegment));
        foreach (var module in hardware.GroupBy(ModulePath, StringComparer.Ordinal))
        {
            var slot = module.First();
            var matches = LibraryHardwareMatch.Find(cards, new LibraryHardwareMatch.Module(slot.OrderNumber, slot.TypeIdentifier));
            if (matches.Length == 0) continue;
            rows.Add(new JsonObject { ["module"] = module.Key, ["orderNumber"] = slot.OrderNumber, ["typeIdentifier"] = slot.TypeIdentifier,
                ["recommendations"] = new JsonArray(matches.Select(match =>
                {
                    var row = match.Json();
                    row["libraryBlock"] = match.Card.Reference;
                    row["version"] = match.Card.Version;
                    return (JsonNode)row;
                }).ToArray()) });
        }
        return rows;
    }

    private static async Task<JsonObject> ExportTables(IFoundationWorker worker, JsonObject values, string directory, int maxTables, CancellationToken token)
    {
        var previewArgs = new JsonObject {
            ["softwarePath"] = values["softwarePath"]!.DeepClone(), ["unitName"] = (string?)values["unitName"] ?? "",
            ["groupPath"] = values["groupPath"]!.DeepClone(), ["recursive"] = values["recursive"]!.DeepClone(),
            ["maxItems"] = maxTables, ["exportPath"] = directory, ["dryRun"] = true, ["expectedInventoryHash"] = ""
        };
        var (preview, apply) = await worker.CallWithResolvedArguments("ExportTagTables", previewArgs, token).ConfigureAwait(false);
        var plan = BatchExportContract.Validate(preview, true);
        apply["expectedInventoryHash"] = plan["InventoryHash"]!.DeepClone();
        apply["expectedProjectFile"] = plan["ProjectFile"]!.DeepClone();
        apply["confirm"] = true;
        apply["dryRun"] = false;
        token.ThrowIfCancellationRequested();
        var result = await worker.Call("ExportTagTables", apply, token).ConfigureAwait(false);
        return BatchExportContract.Validate(result, false);
    }

    private static Meta Metadata(string? release, string id, Outcome outcome, Execution execution)
    {
        var details = new Dictionary<string, JsonElement>();
        var warnings = new[] {
            new Warning(WarningCode.UnverifiedBehavior,
                    "Native controller and tag-table export real-machine verification is open; this does not change Workbench write approval.",
                    details),
            new Warning(WarningCode.IncompleteData, Scope, details) };
        return new Meta(DateTimeOffset.UtcNow, release, Definition.Name, id, outcome, execution, BehaviorPolicy.Current, Completeness.Partial, null, warnings);
    }

    private static IoHardwareRange HardwareRange(JsonNode row)
    {
        string source = (string?)row["slotSource"] ?? throw new InvalidDataException("Missing slot evidence.");
        var path = row["ownerPath"]!.Deserialize<string[]>()!;
        var notRead = row["slotNotRead"]?.Deserialize<string[]>() ?? throw new InvalidDataException("Missing slot evidence.");
        // Older workers cannot distinguish an unsupported owner attribute from a failed read.
        if (row.AsObject().TryGetPropertyValue("ownerUnsupported", out var evidence))
        {
            var unsupported = evidence?.Deserialize<string[]>() ?? throw new InvalidDataException("Missing owner evidence.");
            var owner = row["ownerNotRead"]?.Deserialize<string[]>() ?? throw new InvalidDataException("Missing owner evidence.");
            if (owner.Any(name => name is not ("PositionNumber" or "TypeIdentifier" or "OrderNumber" or "TypeName")
                    || !row.AsObject().TryGetPropertyValue("owner" + name, out var value) || value != null)
                || unsupported.Except(owner, StringComparer.Ordinal).Any()
                || (source == "owner" || (int?)row["slotDepth"] == 0)
                    && unsupported.Any(name => row["slot" + name] != null || !notRead.Contains(name, StringComparer.Ordinal)))
                throw new InvalidDataException("Inconsistent owner evidence.");
            notRead = notRead.Union(owner.Except(unsupported, StringComparer.Ordinal), StringComparer.Ordinal).ToArray();
        }
        if (source == "not-found") notRead = [.. notRead, "slot"];
        return new IoHardwareRange(path.FirstOrDefault() ?? "", path, (int?)row["slotPositionNumber"], (string)row["ioType"]!,
            (int)row["startAddress"]!, (int)row["length"]!, (string?)row["slotTypeName"], (string?)row["slotOrderNumber"],
            (string?)row["slotTypeIdentifier"], notRead, row["slotPath"]?.Deserialize<string[]>());
    }

    private static List<(string Name, TableData Data)> ReadTables(JsonArray items, string directory, List<IoNotRead> notRead, CancellationToken token)
    {
        var tables = new List<(string, TableData)>();
        string exportDirectory = Path.GetFullPath(directory);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            string name = (string)item!["ObjectPath"]!;
            string status = (string)item["Status"]!;
            if (status != "exported")
            {
                notRead.Add(new IoNotRead(name, "", "Tag-table export: " + status));
                continue;
            }
            var file = new FileInfo((string)item["OutputFile"]!);
            if (file.DirectoryName is not string parent || !string.Equals(Path.GetFullPath(parent), exportDirectory, comparison))
                throw new InvalidDataException("Exported file lies outside the session export directory.");
            try
            {
                if (file.Length > TableFile.MaximumBytes) throw new InvalidDataException("Tag-table XML exceeds 16 MiB.");
                var document = PlcTagTableExchange.Parse(File.ReadAllText(file.FullName));
                tables.Add((name, PlcTagTableExchange.ToTable(document)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException or InvalidDataException)
            {
                notRead.Add(new IoNotRead(name, "", ex.Message));
            }
        }
        return tables;
    }
}
