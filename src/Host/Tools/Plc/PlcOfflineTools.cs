using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Contracts.Siemens;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Core.Security;
using TiaMcp.Logic.V4.Domain;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Logic.Exchange;
using static TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.Siemens;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class PlcOfflineTools
    {
        internal Func<FileInfo, JsonObject> VerifyOutput { get; set; } = NativeFileOutput.Verify;

        [McpServerTool(Name = "AnalyzePlcReferences"),
                Description("[L2][Validation][OFFLINE] Query SimaticML block/tag-table exports and V20/V21 SIMATIC SD .s7dcl files recursively " +
                "(max 2000 files / 64 MiB). Actions: " +
                "summary, callers, callees, callPaths, unreachable, references, accesses, writeOnly, unresolved, trace, impact, " +
                "unusedDefinitions, readOnlyUnwritten, stateMachines. stateMachines lists SCL CASE transitions by block with source lines and Mermaid. " +
                "For same-name siblings it uses SimaticML with an SCL network first, then single-block .s7dcl, then .scl. " +
                "unusedDefinitions lists definitions without observed references and requires indexed blocks. readOnlyUnwritten lists reads without " +
                "observed writes, including paths below top-level DB members with kind globalDbMember. " +
                "Trace follows reads to writes in the same network. Impact lists readers and transitive callers. Sites include access direction, network " +
                "and, for .s7dcl, file line. For indexed actions SimaticML takes precedence over a sibling .s7dcl with the same basename. " +
                "Indexed actions report missing or ambiguous callees, failures, cycles and truncation. Their coverage.notRead includes UDTs and .scl files. " +
                "Their coverageComplete and safeToDelete are always false. " +
                "An empty result is not proof of no references. No TIA calls or writes.")]
        public CallToolResult AnalyzePlcReferencesV4(
            [Description("Absolute directory of exports from one PLC/scope, scanned recursively.")] string directory,
            [Description("summary | callers | callees | callPaths | unreachable | references | accesses | writeOnly | unresolved | trace | impact | " +
                "unusedDefinitions | readOnlyUnwritten | stateMachines (SCL CASE sequences)")]
            string action = "summary",
            [Description("Exact block name or relative file ID. For quoted symbol paths such as \"Motor\".\"Run\", " +
                "references matches exactly, accesses also lists members, and trace and impact include reads of whole parents and members. " +
                "unusedDefinitions and readOnlyUnwritten ignore target. stateMachines matches a block name or file base name exactly, ignoring case.")]
            string target = "",
            [Description("Maximum hop depth for callPaths, trace or impact, 1..50. Direct readers and direct callers are one hop from the target.")]
            int maxDepth = 10,
            [Description("Zero-based result offset.")] int offset = 0,
            [Description("Page size, 1..500.")] int limit = 100)
            => PlcToolContract.Run("AnalyzePlcReferences", false, false, () => AnalyzePlcReferences(directory, action, target, maxDepth, offset, limit));

        public ResponseMessage AnalyzePlcReferences(
            string directory,
            string action = "summary",
            string target = "",
            int maxDepth = 10,
            int offset = 0,
            int limit = 100)
            => OfflineToolExecution.RunOfflineAnalysisTool("AnalyzePlcReferences", meta => {
                meta["mayHaveWrittenFiles"] = false;
                meta["data"] = PlcOfflineReferences.Analyze(directory, action, target, maxDepth, offset, limit);
                meta["dataComplete"] = false;
                if (action == "stateMachines") return "Offline SCL CASE query completed. Inspect skipped, failures and notCovered.";
                return "Partial offline reference query completed. Inspect failures, unresolvedCalls and scope; never use it alone to justify deletion.";
            });

        [McpServerTool(Name = "PatchPlcBlockDocument"),
                Description("[L2][PLC-Builders][FILE] Patch an exported single-block or single-UDT SimaticML file into a NEW file, preserving all unrelated " +
                    "XML. Requires "
                        +
                "expectedDocumentHash from GetPlcBlockEditCapabilities. changes array: setBlockText(field Title/Comment,culture,expectedValue,value), " +
                "setNetworkText(same plus zero-based networkIndex), setMemberStartValue(section,memberPath slash-separated,expectedValue,value), " +
                "setMemberComment(section,memberPath,culture,expectedValue,value), e.g. Static/Motor/Speed in zh-CN with expectedValue=\"\". " +
                "Copy section and memberPath from the same capabilities row. An expanded UDT member can use section None with memberPath Grp/Inner/Speed. " +
                "StartValue and block/network text must exist; member comments may be added or removed. Use a culture contained in the export, or an explicit "
                    +
                "culture when it contains none; no guessed defaults, library-connected blocks or read-only members. An instance DB refuses " +
                "setMemberComment and setNetworkText: change its FB or UDT and compile. UDTs return with ImportPlcType " +
                    "overwrite=true; "
                    +
                "overwrite makes dependent DBs and blocks inconsistent until compiled. " +
                "Default dryRun=true previews; false writes outputPath. No native calls/import/compile; input remains unchanged.")]
        public CallToolResult PatchPlcBlockDocumentV4(
            [Description("Absolute existing single-block or single-UDT SimaticML XML file.")] string filePath,
            [Description("JSON array of objects with action=setBlockText/setNetworkText/setMemberStartValue/setMemberComment, exact target fields, " +
                "expectedValue and value. "
                        +
                "The selector key is action. Example: " +
                    "[{\"action\":\"setMemberComment\",\"section\":\"Static\",\"memberPath\":\"Motor/Speed\",\"culture\":\"zh-CN\","
                    +
                "\"expectedValue\":\"\",\"value\":\"Motor speed\"}]. UDT members use section=None; empty value removes that culture's " +
                    "comment.")] BlockEdit[] changes,
            [Description("documentFingerprint returned by GetPlcBlockEditCapabilities for this input.")] string expectedDocumentHash,
            [Description("New absolute output file; existing parent directory required when dryRun=false.")] string outputPath = "",
            [Description("Preview only by default; false writes a new file, never imports into TIA.")] bool dryRun = true)
            => PlcToolContract.Run("PatchPlcBlockDocument", !dryRun, false, () =>
                PatchPlcBlockDocument(filePath, V4Json.Serialize(changes), expectedDocumentHash, outputPath, dryRun));

        public ResponseMessage PatchPlcBlockDocument(
            string filePath,
            string changesJson,
            string expectedFingerprint,
            string outputPath = "",
            bool dryRun = true)
            => OfflineToolExecution.RunOfflineAnalysisTool("PatchPlcBlockDocument", meta => {
                meta["mayHaveWrittenFiles"] = false;
                var xml = OfflineToolExecution.ReadDocument(nameof(filePath), () => PlcDocumentEditing.Read(filePath));
                var edited = PlcDocumentEditing.Patch(xml, changesJson, expectedFingerprint);
                meta["dryRun"] = dryRun; meta["result"] = PlcDocumentEditing.Inspect(edited);
                var document = SimaticMlImportWindow.Load(Encoding.UTF8.GetBytes(edited));
                if (PlcDocumentEditing.Block(document).Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal)
                    && SimaticMlImportWindow.BlockContent(HardwareContract.ReleaseKey, document) != "native-xml")
                    meta["warnings"] = new JsonArray("This patch edits the XML only. The document cannot establish or restore the SCL implementation.");
                meta["nativeImportValidated"] = false;
                if (dryRun && !string.IsNullOrWhiteSpace(outputPath) && (File.Exists(outputPath) || Directory.Exists(outputPath)))
                {
                    const string reason = "The requested exportFile already exists. Supply a new absolute output file in an existing directory.";
                    meta["applyBlocked"] = true;
                    meta["applyBlockedReason"] = reason;
                    return reason;
                }
                if (!dryRun) {
                    if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentException("New absolute outputPath required.");
                    var output = OfflineToolExecution.PlanOutput(outputPath, nameof(outputPath), "Supply a new absolute output file in an existing directory.");
                    OfflineToolExecution.WriteNewDocument(output, edited, new UTF8Encoding(true), meta);
                    meta["output"] = VerifyOutput(output);
                }
                string summary = dryRun ? "Offline patch preview validated. No file or project changed."
                    : "Patched document written; native import/compilation remain unverified.";
                return meta["warnings"] is JsonArray warnings ? summary + " " + warnings[0] : summary;
            });

        [McpServerTool(Name = "ConvertEngineeringTable"),
            Description("[L2][PLC-Builders][FILE] Offline conversion of plcTagTable, dataBlockStartValues, dataBlockLayout, plcComments, " +
                "hmiDiscreteAlarms or rows. " +
                "plcComments toTable lists the missing and existing comments of a directory of PLC exports once: no instance DBs, library-bound or " +
                "protected blocks, instance pins or UDT members outside their UDT; each network has a logicHint. fromTable writes only exports with " +
                "changed comments to a new directory and returns the ordered import steps and one compile. " +
                "hmiDiscreteAlarms (WinCC Unified, V19 and later; classic WinCC has no alarm API) toTable lists the Bool members and tags of PLC exports " +
                "with their comments; fromTable returns one create call for each row that the user marked and writes no file. " +
                "dataBlockLayout writes absolute S7 addresses for a standard global DB using its export and UDT declarations (toTable only). " +
                "64-bit scalar types (including LInt, ULInt, LWord, LReal, LTime, LTOD, LDT and DT) return unsupportedType " +
                "until the VM offset table confirms their alignment. " +
                "One malformed XML file in the UDT search folder or a compiled DB Offset that differs from the computed byte offset refuses the table. " +
                "Nested array elements keep computed addresses; each inner array path gets one notRead entry for its unconfirmed start-value index format. " +
                "Compiled Subelement offsets for those elements are excluded from comparison on all releases. " +
                "plcTagTable uses one exported SimaticML table; fromTable requires its templatePath. Fixed columns Kind, Name, DataType, Address, " +
                "Value, then template scalar attributes in first-seen order and Comment[culture] ordered by culture. Culture syntax " +
                "^[a-zA-Z]{2}(-[a-zA-Z]{4})?-[a-zA-Z]{2}$. Kind is Tag, Constant or read-only SystemConstant; (Kind,Name) is an exact key, " +
                "never renamed. Merge updates/adds rows; omitted rows are kept, empty editable cells remove attributes/comments to TIA defaults. " +
                "Unknown columns, case-insensitive name collisions and Kind changes refuse. Constants never emit ExternalAccessible. " +
                "dataBlockStartValues accepts one non-library global DB: columns Section, MemberPath, DataType, StartValue; exact section/path keys, " +
                "encoded path segments (split then decode), unchanged DataType, no new members. Elementary scalar members are listed; " +
                "arrays, structs, UDT/FB types and read-only/informative members are excluded and counted in notEditable. " +
                "References (ConstantName) and bulk (IsBulkValue) are excluded; notEditableReasons lists each excluded member and reason. " +
                "Existing plain literals also allow HW_IO, HW_ANY, HW_DEVICE, HW_MODULE, HW_SUBMODULE, DB_ANY and String/WString[constant]; " +
                "these types require an existing value. DB edits validate and normalize typed literals before planning: Bool true/false, " +
                "range-checked decimal integers (radix only when evidenced by that member's export), invariant Real/LReal, prefixed time/date " +
                "literals, and quoted Char/String. Precision loss refuses with a suggested value. Empty DB cells cannot reset to the default; " +
                "new type-default values refuse because TIA omits them on export; existing explicit defaults may remain unchanged. Missing StartValue " +
                "may be added for elementary scalars; omitted rows remain unchanged. The file route allows 10000 rows, including over 100 edits; " +
                "PatchPlcBlockDocument retains its 100-change/existing-StartValue rule. Header, DocumentInfo and unrelated XML are preserved. " +
                "Delete explicitly through " +
                "ManagePlcTagDefinition/ApplyToolBatch. rows toTable accepts 1..1000 flat scalar objects and optional column order; " +
                "fromTable returns strings with offset/limit 1..200 (default 50), columns, total and V4 paging; writes no file. " +
                "CSV is UTF-8 BOM, comma, all cells quoted with doubled quotes and LF; accepts no BOM and CR/LF/CRLF; rejects NUL, broken quotes, " +
                "uneven nonempty rows and empty/duplicate headers. XML kinds ignore every empty row; rows trims only trailing empty rows. " +
                "Trailing empty styled XLSX cells are ignored. CSV export adds one apostrophe before = + - @, tab or CR, including when preceded " +
                "by leading apostrophes; import removes exactly one such prefix. XLSX preserves apostrophes unchanged without a formula guard. " +
                "Use XLSX when Excel's locale uses semicolon separators. " +
                "XLSX uses one sheet PlcTagTable/DataBlockStartValues/DataBlockLayout/Rows, all inline text cells; " +
                "reads that sheet or the only sheet, shared/inline " +
                    "strings, raw numbers, "
                    +
                "booleans and formula cached values; refuses formulas without cache, errors, ambiguous sheets, .xls/.xlsm and encrypted files. " +
                "Errors retain original CSV physical line/XLSX row numbers, including skipped empty rows. " +
                "Limits: 16 MiB uncompressed, 10000 data rows, 1024 columns, 65536 CSV/32767 XLSX characters per cell, 64 Mi logical XLSX characters. " +
                "Default dryRun=true validates and previews columns/counts, changes (first 50 old/new rows) and planned exportFile without writing. " +
                "false creates a new file, never overwrites; returns path, bytes and SHA-256. Omitted exportFile uses the session output directory, " +
                "with stable name ConvertEngineeringTable.<encoded source table/block name>.<ext> (Rows for rows, .Layout before the layout extension). " +
                "If it exists, pass exportFile with a new file path; no automatic suffix or overwrite. " +
                "Output extension must match format (xlsx default/csv), or xml for XML fromTable. For dataBlockStartValues use ImportPlcBlockVerified " +
                    "preview with evidenceDirectory, then execute with its "
                    +
                "previewToken; GetPlcBlockEditCapabilities readback and compile. For plcTagTable import the XML with ImportPlcTagTable " +
                "overwrite=true after preview/approval, binding folderPath to the original table folder; then ListPlcTags readback and compile " +
                "affected blocks. No TIA calls, imports or compilation.")]
        public CallToolResult ConvertEngineeringTableV4(
            [Description("plcTagTable | dataBlockStartValues | dataBlockLayout | plcComments | hmiDiscreteAlarms (V19 and later) | rows.")] string kind,
            [Description("toTable | fromTable. dataBlockLayout requires toTable; offset and limit page its preview.")] string direction,
            [Description("Exported XML for toTable (standard-access global DB for dataBlockLayout), or .csv/.xlsx for fromTable. Use an absolute path. " +
                "plcComments toTable: the export directory, searched recursively. hmiDiscreteAlarms toTable: such a directory, or the XML export of one " +
                "global DB or PLC tag table.")]
                string inputPath = "",
            [Description("Original exported XML for fromTable. For dataBlockLayout, optional UDT XML file or recursive export directory " +
                "(default: top level of the inputPath folder only). Limits: 256 directories, 4096 entries, 2000 XML files and 64 MiB. " +
                "plcComments fromTable: the same export directory as toTable. hmiDiscreteAlarms: the directory that holds inputPath and the PLC data " +
                "types it uses (default: inputPath or its folder); for fromTable the templatePath that toTable returned.")]
                string templatePath = "",
            [Description("1..1000 flat scalar objects for rows toTable; numbers use invariant text, booleans true/false, null empty.")]
                JsonElement[]? rows = null,
            [Description("Optional unique column order for rows toTable; must include every supplied property. plcComments and hmiDiscreteAlarms " +
                "toTable: the languages to list, such as zh-CN; default all languages in the exports.")] string[]? columns = null,
            [Description("xlsx | csv for toTable; default xlsx, text cells preserve addresses and leading zeros.")] string format = "xlsx",
            [Description("New absolute .xlsx/.csv output, or .xml for XML fromTable; omitted uses the session directory and stable encoded table name. "
                        +
                "Pass a new exportFile if the default exists. plcComments fromTable: a new directory in an existing one. " +
                "Not used by hmiDiscreteAlarms and rows fromTable, which write no file.")]
                string exportFile = "",
            [Description("Zero-based offset for rows and hmiDiscreteAlarms fromTable.")] int offset = 0,
            [Description("Page size 1..200 for rows fromTable, 1..50 for hmiDiscreteAlarms fromTable; default 50 for PreviewToolBatch.")] int limit = 50,
            [Description("Validate and preview without writing by default; false creates a new file, never imports.")] bool dryRun = true)
            => PlcToolContract.Run("ConvertEngineeringTable", !dryRun && !(kind is "rows" or HmiAlarmExchange.Kind && direction == "fromTable"), false, () => {
                var response = ConvertEngineeringTable(kind, direction, inputPath, templatePath, rows, columns, format, exportFile, offset, limit, dryRun);
                var data = response.Meta?["data"]?.DeepClone(); response.Meta?.Remove("data");
                return new { response.Message, response.Meta, Data = data };
            });

        public ResponseMessage ConvertEngineeringTable(string kind, string direction, string inputPath = "", string templatePath = "",
            JsonElement[]? rows = null, string[]? columns = null, string format = "xlsx", string exportFile = "", int offset = 0, int limit = 50,
            bool dryRun = true)
            => OfflineToolExecution.RunOfflineAnalysisTool("ConvertEngineeringTable", meta => {
                meta["mayHaveChanged"] = false;
                bool layout = kind == "dataBlockLayout";
                bool comments = kind == "plcComments", alarms = kind == HmiAlarmExchange.Kind;
                string unavailable = ToolVersionPolicy.CallProblem(HardwareContract.ReleaseKey, "ConvertEngineeringTable", key => key == "kind" ? kind : null);
                if (unavailable.Length != 0)
                {
                    meta["nativeMessage"] = unavailable;
                    throw new TiaMcpServer.Siemens.PortalException(PortalErrorCode.NotSupportedOnVersion, unavailable);
                }
                if (!layout && !comments && !alarms && kind != "plcTagTable" && kind != "dataBlockStartValues" && kind != "rows")
                    throw new ArgumentException("Expected plcTagTable, dataBlockStartValues, dataBlockLayout, plcComments, hmiDiscreteAlarms or rows.",
                        nameof(kind));
                if (layout && direction != "toTable")
                {
                    const string reason = "dataBlockLayout requires direction toTable.";
                    meta["data"] = new JsonObject { ["kind"] = kind, ["direction"] = direction, ["reason"] = reason };
                    throw new ArgumentException(reason, nameof(direction));
                }
                if (direction != "toTable" && direction != "fromTable") throw new ArgumentException("Expected toTable or fromTable.", nameof(direction));
                T Checked<T>(string file, string parameter, Func<T> action)
                {
                    try { return action(); }
                    catch (Exception error) when (error is ArgumentException || error is InvalidOperationException
                        || error is OverflowException || error is System.Xml.XmlException)
                    {
                        int row = error.Data["tableRow"] is int r ? r : 1, column = error.Data["tableColumn"] is int c ? c : 1;
                        if (layout && error is XmlException xml && Uri.TryCreate(xml.SourceUri, UriKind.Absolute, out var source) && source.IsFile)
                        {
                            file = source.LocalPath;
                            parameter = nameof(templatePath);
                            row = Math.Max(1, xml.LineNumber); column = Math.Max(1, xml.LinePosition);
                        }
                        string message = TableFile.Error(Path.GetFileName(file), row, column,
                            error.Data["tableReason"] as string ?? error.Message).Message;
                        if (meta["data"] is JsonObject evidence)
                        {
                            evidence["location"] = new JsonObject { ["file"] = file, ["row"] = row, ["column"] = column };
                            if (layout) evidence["reason"] = error.Data["tableReason"] as string ?? error.Message;
                        }
                        meta["nativeMessage"] = message;
                        string? sourceParameter = (error as ArgumentException)?.ParamName;
                        throw new ArgumentException(message, sourceParameter is "rows" or "columns" or "inputPath" or "templatePath" or "exportFile"
                            ? sourceParameter : parameter);
                    }
                }
                byte[] Read(string path, string parameter)
                {
                    if (!Path.IsPathRooted(path)) throw new ArgumentException("Absolute input path required.", parameter);
                    var file = new FileInfo(path);
                    if (!file.Exists || file.Length > TableFile.MaximumBytes)
                        throw TableFile.Error(path, 1, 1, "File missing or exceeds 16 MiB.");
                    return File.ReadAllBytes(path);
                }
                System.Xml.Linq.XDocument Xml(string path, string parameter)
                    => kind == "dataBlockStartValues"
                        ? DataBlockStartValueExchange.Parse(Encoding.UTF8.GetString(Read(path, parameter)).TrimStart('\ufeff'))
                        : PlcTagTableExchange.Parse(Encoding.UTF8.GetString(Read(path, parameter)).TrimStart('\ufeff'));
                string sheet = kind switch {
                    "plcTagTable" => "PlcTagTable", "dataBlockStartValues" => "DataBlockStartValues", "dataBlockLayout" => "DataBlockLayout",
                    "plcComments" => PlcCommentExchange.Sheet, HmiAlarmExchange.Kind => HmiAlarmExchange.Sheet, _ => "Rows"
                };
                TableData table;
                byte[]? outputBytes = null;
                var data = new JsonObject { ["kind"] = kind, ["direction"] = direction, ["dryRun"] = dryRun };
                meta["data"] = data;
                if (direction == "toTable")
                {
                    if (format != "xlsx" && format != "csv") throw new ArgumentException("Expected xlsx or csv.", nameof(format));
                    if (kind == "rows") table = Checked(exportFile, nameof(rows), () => ScalarTable(rows, columns));
                    else table = Checked(inputPath, nameof(inputPath), () => {
                        if (comments) return PlcCommentExchange.ToTable(inputPath, HardwareContract.ReleaseKey, columns, data);
                        if (alarms) return HmiAlarmExchange.ToTable(inputPath, templatePath, columns, data);
                        if (layout)
                        {
                            if (!Path.GetExtension(inputPath).Equals(".xml", StringComparison.OrdinalIgnoreCase))
                                throw new ArgumentException("A global DB XML export is required.", nameof(inputPath));
                            var db = DataBlockLayoutExchange.Parse(Encoding.UTF8.GetString(Read(inputPath, nameof(inputPath))).TrimStart('\ufeff'));
                            string root = DataBlockLayoutFiles.SearchRoot(inputPath, templatePath);
                            return DataBlockLayoutExchange.ToTable(db, () => LayoutTypeExports(root, !string.IsNullOrEmpty(templatePath), data), data);
                        }
                        var document = Xml(inputPath, nameof(inputPath));
                        if (kind == "plcTagTable") return PlcTagTableExchange.ToTable(document);
                        var reasons = DataBlockStartValueExchange.NotEditableReasons(document);
                        data["notEditable"] = reasons.Count; data["notEditableReasons"] = reasons;
                        return DataBlockStartValueExchange.ToTable(document);
                    });
                    if (layout) PreviewRows(table, data, offset, limit);
                    outputBytes = Checked(exportFile, nameof(exportFile), () => format == "csv"
                        ? TableFile.WriteCsv(table, exportFile) : TableFile.WriteXlsx(table, sheet, exportFile));
                }
                else
                {
                    string extension = Path.GetExtension(inputPath);
                    table = Checked(inputPath, nameof(inputPath), () => {
                        byte[] input = Read(inputPath, nameof(inputPath));
                        var emptyRows = kind == "rows" ? EmptyTableRows.TrimTrailing : EmptyTableRows.Skip;
                        return extension.Equals(".csv", StringComparison.OrdinalIgnoreCase)
                            ? TableFile.ReadCsv(input, inputPath, emptyRows: emptyRows) : TableFile.ReadXlsx(input, sheet, inputPath, emptyRows);
                    });
                    if (comments)
                    {
                        var changed = Checked(inputPath, nameof(inputPath),
                            () => PlcCommentExchange.FromTable(table, templatePath, HardwareContract.ReleaseKey, data));
                        data["rowCount"] = table.Rows.Count;
                        return WriteComments(changed, templatePath, exportFile, dryRun, meta, data);
                    }
                    if (alarms)
                    {
                        var operations = Checked(inputPath, nameof(inputPath), () => HmiAlarmExchange.FromTable(table, templatePath, data));
                        return AlarmOperations(operations, table, offset, limit, meta, data);
                    }
                    if (kind == "rows") PreviewRows(table, data, offset, limit);
                    else
                    {
                        var template = Checked(templatePath, nameof(templatePath), () => {
                            var document = Xml(templatePath, nameof(templatePath));
                            if (kind == "plcTagTable") PlcTagTableExchange.ToTable(document);
                            else DataBlockStartValueExchange.ToTable(document);
                            return document;
                        });
                        var document = Checked(inputPath, nameof(inputPath), () => {
                            if (kind == "plcTagTable")
                            {
                                var edited = PlcTagTableExchange.FromTable(template, table); data["changes"] = edited.Summary;
                                return edited.Document;
                            }
                            var db = DataBlockStartValueExchange.FromTable(template, table); data["changes"] = db.Summary;
                            data["notEditable"] = db.Summary["notEditable"]!.DeepClone();
                            data["notEditableReasons"] = db.Summary["notEditableReasons"]!.DeepClone();
                            return db.Document;
                        });
                        outputBytes = Checked(exportFile, nameof(exportFile), () => XmlBytes(document));
                        if (outputBytes.Length > TableFile.MaximumBytes) throw new ArgumentException("Merged XML exceeds 16 MiB.");
                    }
                }
                data["columns"] = new JsonArray(table.Columns.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
                data["rowCount"] = table.Rows.Count;
                if (outputBytes != null)
                {
                    string expectedExtension = direction == "fromTable" ? ".xml" : "." + format;
                    if (!string.Equals(Path.GetExtension(exportFile), expectedExtension, StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("exportFile must end with " + expectedExtension + ".", nameof(exportFile));
                    if (File.Exists(exportFile) || Directory.Exists(exportFile))
                    {
                        const string conflict = "Output already exists; overwrite refused. Pass exportFile with a new file path.";
                        meta["nativeMessage"] = conflict; throw new IOException(conflict);
                    }
                    var output = NativeFileOutput.Plan(exportFile, nameof(exportFile));
                    data["exportFile"] = output.FullName;
                    if (kind == "plcTagTable" && direction == "fromTable") data["nextStep"] = new JsonObject {
                        ["tool"] = "ImportPlcTagTable", ["requiresBinding"] = true,
                        ["arguments"] = new JsonObject { ["softwarePath"] = "<original PLC software path>",
                            ["folderPath"] = "<original table folder>", ["importPath"] = output.FullName,
                            ["overwrite"] = true, ["dryRun"] = true } };
                    if (kind == "dataBlockStartValues" && direction == "fromTable") data["nextStep"] = new JsonObject {
                        ["tool"] = "ImportPlcBlockVerified", ["requiresBinding"] = true,
                        ["arguments"] = new JsonObject { ["softwarePath"] = "<original PLC software path>", ["blockPath"] = "<original block path>",
                            ["importPath"] = output.FullName, ["evidenceDirectory"] = "<existing evidence directory>", ["dryRun"] = true },
                        ["execution"] = "Review the import preview, then execute with its previewToken and the same bound arguments." };
                    if (!dryRun)
                    {
                        meta["mayHaveChanged"] = true;
                        using (var stream = new FileStream(output.FullName, FileMode.CreateNew, FileAccess.Write))
                            stream.Write(outputBytes, 0, outputBytes.Length);
                        data["output"] = TiaMcp.Logic.Siemens.NativeFileOutput.Verify(output);
                    }
                }
                return dryRun ? "Table conversion preview validated; no file written." : "Offline table conversion completed; native import unverified.";
            });

        private static byte[] XmlBytes(XDocument document)
        {
            using var buffer = new MemoryStream();
            using (var writer = XmlWriter.Create(buffer, new XmlWriterSettings {
                Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize })) document.Save(writer);
            return buffer.ToArray();
        }

        private static string ResolvedDirectory(string path)
        {
            string full = Path.GetFullPath(path);
            return full == Path.GetPathRoot(full) ? full
                : ProjectFileCanonicalizer.Canonical(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        // Only exports whose comments changed reach the new directory, under the same relative paths.
        private static string WriteComments(IReadOnlyList<PlcCommentChange> changed, string source, string exportFile, bool dryRun,
            JsonObject meta, JsonObject data)
        {
            if (File.Exists(exportFile) || Directory.Exists(exportFile))
            {
                const string conflict = "Output already exists; overwrite refused. Pass exportFile with a new directory.";
                meta["nativeMessage"] = conflict; throw new IOException(conflict);
            }
            string root = NativeFileOutput.Plan(exportFile, nameof(exportFile)).FullName;
            // A later toTable would read the edited copies as further exports. The output is new, so it cannot contain the source.
            if (PathContainment.IsWithin(ResolvedDirectory(root), ResolvedDirectory(source), allowRoot: true, StringComparison.OrdinalIgnoreCase))
                throw new AdapterPreconditionException("Choose an exportFile directory outside the export directory in templatePath.", nameof(exportFile));
            string Target(PlcCommentChange item) => Path.GetFullPath(Path.Combine(root, item.File.Replace('/', Path.DirectorySeparatorChar)));
            data["exportFile"] = root;
            const string software = "<original PLC software path>";
            var steps = new JsonArray(changed.Select(item => (JsonNode)(item.Kind == "UDT"
                ? new JsonObject { ["tool"] = "ImportPlcType", ["object"] = item.Name, ["requiresBinding"] = true,
                    ["arguments"] = new JsonObject { ["softwarePath"] = software, ["groupPath"] = "<original type group>", ["importPath"] = Target(item),
                        ["overwrite"] = true, ["dryRun"] = true } }
                : new JsonObject { ["tool"] = "ImportPlcBlockVerified", ["object"] = item.Name, ["requiresBinding"] = true,
                    ["arguments"] = new JsonObject { ["softwarePath"] = software, ["blockPath"] = "<original block path>", ["importPath"] = Target(item),
                        ["evidenceDirectory"] = "<existing evidence directory>", ["dryRun"] = true } })).ToArray());
            steps.Add((JsonNode)new JsonObject { ["tool"] = "CompilePlcSoftware", ["requiresBinding"] = true,
                ["arguments"] = new JsonObject { ["softwarePath"] = software, ["dryRun"] = true } });
            data["nextSteps"] = steps;
            data["execution"] = "Run the steps in this order: review each preview, then execute it with the same bound arguments. If a preview reports "
                + "block-inconsistent after an earlier import, run CompilePlcSoftware and preview that block again. The final compile updates the "
                + "instance DBs; never import over an instance DB. Objects that are not in the steps did not change and must already be in the project.";
            if (dryRun) return "Table conversion preview validated; no file written.";
            meta["mayHaveChanged"] = true; meta["mayHaveWrittenFiles"] = true; meta["filePath"] = root;
            Directory.CreateDirectory(root);
            var outputs = new JsonArray();
            foreach (var item in changed)
            {
                var file = new FileInfo(Target(item));
                file.Directory!.Create();
                byte[] bytes = XmlBytes(item.Document);
                using (var stream = new FileStream(file.FullName, FileMode.CreateNew, FileAccess.Write)) stream.Write(bytes, 0, bytes.Length);
                outputs.Add((JsonNode)NativeFileOutput.Verify(file));
            }
            data["outputs"] = outputs;
            return "Offline table conversion completed; native import unverified.";
        }

        private static string AlarmOperations(List<JsonObject> operations, TableData table, int offset, int limit, JsonObject meta,
            JsonObject data)
        {
            ArgumentException Refused(string message, string parameter) { meta["nativeMessage"] = message; return new ArgumentException(message, parameter); }
            if (offset < 0 || offset > operations.Count) throw Refused("Offset must be within the marked rows.", nameof(offset));
            if (limit < 1 || limit > HmiAlarmExchange.MaximumPage)
                throw Refused("Limit must be 1.." + HmiAlarmExchange.MaximumPage + " for " + HmiAlarmExchange.Kind + ".", nameof(limit));
            data["rowCount"] = table.Rows.Count; data["offset"] = offset; data["limit"] = limit; data["total"] = operations.Count;
            data["operations"] = new JsonArray(operations.Skip(offset).Take(limit).Select(operation => (JsonNode)operation).ToArray());
            if (operations.Count == 0) return "No row is marked in Create, so there is no alarm to create. Nothing was written.";
            data["nextStep"] = new JsonObject { ["tool"] = "PreviewToolBatch", ["requiresBinding"] = true,
                ["arguments"] = new JsonObject { ["expectedProject"] = "<exact project name>", ["operations"] = "<data.operations of this page>" } };
            data["execution"] = "Replace the softwarePath placeholder in every operation. Before the preview, read ListUnifiedTagDefinitions and "
                + "GetUnifiedAlarmCommon to check what notChecked lists. Apply this page before the next one, then compile the HMI.";
            return "Alarm calls prepared; no file was written and no project was changed. Tag bindings, alarm classes and existing alarm names are "
                + "not checked; notChecked lists everything that is not."
                + (data["rowWarnings"] is JsonArray { Count: > 0 } warnings ? " Check the " + warnings.Count + " rowWarnings first." : "");
        }

        private static void PreviewRows(TableData table, JsonObject data, int offset, int limit)
        {
            if (offset < 0 || offset > table.Rows.Count) throw new ArgumentException("Offset must be within the table.", nameof(offset));
            if (limit < 1 || limit > 200) throw new ArgumentException("Limit must be 1..200.", nameof(limit));
            data["offset"] = offset; data["limit"] = limit; data["total"] = table.Rows.Count;
            data["rows"] = new JsonArray(table.Rows.Skip(offset).Take(limit).Select(row => (JsonNode)new JsonObject(
                table.Columns.Select((column, i) => new KeyValuePair<string, JsonNode?>(column, JsonValue.Create(row[i]))))).ToArray());
        }

        private static IEnumerable<XDocument> LayoutTypeExports(string templatePath, bool recursive, JsonObject data)
            => DataBlockLayoutFiles.Read(templatePath, recursive, (path, stream) => {
                using var reader = XmlReader.Create(stream, new XmlReaderSettings {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = DataBlockLayoutFiles.MaximumBytes },
                    new Uri(path).AbsoluteUri);
                return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            }, () => data["notRead"]!.AsArray().Add(new JsonObject { ["name"] = templatePath, ["reason"] = "search limit" }));

        private static TableData ScalarTable(JsonElement[]? rows, string[]? columns)
        {
            if (rows == null || rows.Length < 1 || rows.Length > 1000) throw new ArgumentException("Expected 1..1000 rows.", nameof(rows));
            var objects = new List<Dictionary<string, string>>();
            foreach (var row in rows)
            {
                if (row.ValueKind != JsonValueKind.Object) throw new ArgumentException("Every row must be a flat object.", nameof(rows));
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var property in row.EnumerateObject())
                {
                    if (values.ContainsKey(property.Name)) throw new ArgumentException("Duplicate row property: " + property.Name, nameof(rows));
                    values.Add(property.Name, property.Value.ValueKind switch {
                        JsonValueKind.String => property.Value.GetString()!, JsonValueKind.Number => property.Value.GetRawText(),
                        JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Null => "",
                        _ => throw new ArgumentException("Rows must contain scalar values only: " + property.Name, nameof(rows)) });
                }
                objects.Add(values);
            }
            columns ??= objects.SelectMany(row => row.Keys).Distinct(StringComparer.Ordinal).ToArray();
            if (objects.SelectMany(row => row.Keys).Any(key => !columns.Contains(key)))
                throw new ArgumentException("columns must include every supplied property.", nameof(columns));
            var table = new TableData(columns, objects.Select(row => columns.Select(c => row.TryGetValue(c, out var value) ? value : "").ToArray()));
            TableFile.Validate(table); return table;
        }

        [McpServerTool(Name = "WritePlcSclSourceFile"),
                Description("[L1][PLC-Software][OFFLINE] Write complete SCL text to a local .scl file without connecting to TIA Portal. " +
                "Plain ASCII is written without a BOM for ImportPlcExternalSource then GenerateBlocksFromExternalSource. Other text uses UTF-8 " +
                "with BOM to avoid Chinese mojibake; the tool importers refuse it. Import it manually in TIA: project tree → 'External source files' → " +
                "'Add new external file', then right-click the source → 'Generate blocks from source'. This is also the fallback when XML block " +
                "import rejects another release's SimaticML tokens. sclContent must contain complete FUNCTION_BLOCK, FUNCTION, DATA_BLOCK or TYPE " +
                "declarations. Returns a V4 envelope; inspect outcome, execution and completeness. Native policy remains current; real-machine verification " +
                    "status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult WritePlcSclSourceFileV4(
            [Description("sclContent: the full SCL source text (complete FUNCTION_BLOCK / FUNCTION / DATA_BLOCK / TYPE declarations). This is written " +
                "verbatim; plain ASCII omits the BOM for tool import, other text uses UTF-8 BOM and requires manual TIA import.")] string sclContent,
            [Description("outputPath: .scl only target file path. If a directory is given (or the path has no extension), the file is named after the first " +
                "block found in the source. Empty means a temp file under %TEMP%\\tia_mcp_scl.")] string outputPath =
                "")
        {
            return PlcExchangeContract.Run("WritePlcSclSourceFile", () => WritePlcSclSourceFile(sclContent, outputPath), write: true, current: true);
        }

        public ResponseMessage WritePlcSclSourceFile(
            [Description("sclContent: the full SCL source text (complete FUNCTION_BLOCK / FUNCTION / DATA_BLOCK / TYPE declarations). This is written " +
                "verbatim; plain ASCII omits the BOM for tool import, other text uses UTF-8 BOM and requires manual TIA import.")] string sclContent,
            [Description("outputPath: .scl only target file path. If a directory is given (or the path has no extension), the file is named after the first " +
                "block found in the source. Empty means a temp file under %TEMP%\\tia_mcp_scl.")] string outputPath =
                "")
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sclContent))
                    throw new McpProtocolException("sclContent is empty — provide the full SCL source text to write.", McpErrorCode.InvalidParams);

                if (!string.IsNullOrWhiteSpace(outputPath))
                {
                    int drivePrefix = outputPath.Length >= 2 && char.IsLetter(outputPath[0]) && outputPath[1] == ':' ? 2 : 0;
                    if (outputPath.IndexOf(':', drivePrefix) >= 0 || outputPath.EndsWith(".", StringComparison.Ordinal)
                        || outputPath.EndsWith(" ", StringComparison.Ordinal))
                        throw new McpProtocolException("outputPath must be .scl only; alternate streams and trailing dots or spaces are not allowed.",
                                McpErrorCode
                                .InvalidParams);
                    bool directory = Directory.Exists(outputPath) || outputPath.EndsWith("\\", StringComparison.Ordinal)
                        || outputPath.EndsWith("/", StringComparison.Ordinal);
                    string extension = Path.GetExtension(outputPath);
                    if (!directory && extension.Length != 0 && !extension.Equals(".scl", StringComparison.OrdinalIgnoreCase))
                        throw new McpProtocolException("outputPath must be .scl only, a directory, or a path without an extension.", McpErrorCode
                                .InvalidParams);
                }

                // Derive a default file name from the first block declaration in the source.
                var nameMatch = Regex.Match(sclContent,
                    "(?:FUNCTION_BLOCK|FUNCTION|DATA_BLOCK|TYPE)\\s+\"?([A-Za-z_][A-Za-z0-9_]*)\"?",
                    RegexOptions.IgnoreCase);
                var defaultName = EngineeringFileNames.MakeSafeFileName(nameMatch.Success ? nameMatch.Groups[1].Value : "MCP_Source");

                string finalPath;
                if (string.IsNullOrWhiteSpace(outputPath))
                {
                    var dir = Path.Combine(TiaMcp.Core.Protocol.Locations.DataLocations.Current.TempDirectory, "tia_mcp_scl");
                    finalPath = Path.Combine(dir, defaultName + ".scl");
                }
                else if (Directory.Exists(outputPath) ||
                         outputPath.EndsWith("\\", StringComparison.Ordinal) ||
                         outputPath.EndsWith("/", StringComparison.Ordinal))
                {
                    finalPath = Path.Combine(outputPath, defaultName + ".scl");
                }
                else
                {
                    finalPath = string.IsNullOrEmpty(Path.GetExtension(outputPath))
                        ? outputPath + ".scl"
                        : outputPath;
                }

                var parent = Path.GetDirectoryName(finalPath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                // Preserve BOM for non-ASCII text; automated import currently accepts only plain ASCII.
                bool importable = sclContent.All(c => c == '\t' || c == '\r' || c == '\n' || c >= 32 && c <= 126);
                PlcExchangeContract.StartWrite("scl-file-write");
                File.WriteAllText(finalPath, sclContent, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: !importable));
                PlcExchangeContract.ConfirmWrite();

                return new ResponseMessage
                {
                    Message =
                        $"SCL source written to '{finalPath}'. To import in TIA Portal: project tree → " +
                        "'External source files' → 'Add new external file' → select this .scl → " +
                        "right-click the source → 'Generate blocks from source'. " +
                        (importable ? "(Or call ImportPlcExternalSource then GenerateBlocksFromExternalSource if connected.)"
                            : "The tool importers refuse this non-ASCII source. Use the manual TIA steps above."),
                    Meta = new JsonObject
                    {
                        ["timestamp"] = DateTime.Now,
                        ["success"] = true,
                        ["path"] = finalPath,
                        ["encoding"] = importable ? "ascii" : "utf-8-bom",
                        ["importableByTool"] = importable,
                        ["blockName"] = nameMatch.Success ? nameMatch.Groups[1].Value : null,
                        ["bytes"] = new System.IO.FileInfo(finalPath).Length
                    }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpProtocolException($"Unexpected error writing SCL source file: {ex.Message}{McpHints.Recovery(ex)}", ex, McpErrorCode
                        .InternalError);
            }
        }
    }
}
