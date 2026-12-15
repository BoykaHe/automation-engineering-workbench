using TiaMcp.Logic.V4.Domain;
using TiaMcp.Logic.Exchange;
using TiaMcp.Adapters.Contracts;
using ModelContextProtocol.Protocol;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using static TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.Siemens;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class PlcDocumentationTools
    {
        internal Func<FileInfo, JsonObject> VerifyOutput { get; set; } = NativeFileOutput.Verify;

        [McpServerTool(Name = "RenderPlcBlockDocument"),
                Description("[L2][Validation][READ] Render ONE exported PLC block document as Markdown: header (type/number/language/title/comment), interface table, then one section per network — SCL networks as a ```scl listing reconstructed from the StructuredText tokens, LAD/FBD networks as a part listing plus a ```mermaid flowchart (power rail, parts with instance/template, operands, pin-labelled wires). Source is EITHER filePath (absolute; SimaticML .xml, .s7dcl with sibling .s7res, or .scl) OR softwarePath + blockPath (block exported to a temp directory that is deleted afterwards; this native export branch retains behaviorPolicy=current (real-machine verification status: see behaviorCapabilities)). mermaidDirection LR (default) or TD. Returns the Markdown in data.markdown (truncated to maxChars, default 60000, full length in data.markdownLength); outputPath (optional, NEW absolute .md file) writes the complete text and returns bytes+sha256. The Mermaid graph follows the wires in the export (branches/feedback are edges, not a ladder drawing); nothing is saved, compiled or downloaded.")]
        public CallToolResult RenderPlcBlockDocumentV4(
            [Description("filePath: See the operation description and its bounds.")] string filePath = "",
            [Description("softwarePath: See the operation description and its bounds.")] string softwarePath = "",
            [Description("blockPath: See the operation description and its bounds.")] string blockPath = "",
            [Description("mermaidDirection: direction of the generated Mermaid diagram - TB or LR.")] string mermaidDirection = "LR",
            [Description("outputPath: See the operation description and its bounds.")] string outputPath = "",
            [Description("maxChars: cap on characters rendered.")] int maxChars = 60000)
            => OfflineContracts
                .Run("RenderPlcBlockDocument", () => RenderPlcBlockDocument(filePath, softwarePath, blockPath, mermaidDirection, outputPath, maxChars), writes
                    : !string.IsNullOrWhiteSpace(outputPath) || !string.IsNullOrWhiteSpace(blockPath), current: !string.IsNullOrWhiteSpace(blockPath));

        public ResponseMessage RenderPlcBlockDocument(
            string filePath = "",
            string softwarePath = "",
            string blockPath = "",
            [Description("mermaidDirection: direction of the generated Mermaid diagram - TB or LR.")] string mermaidDirection = "LR",
            string outputPath = "",
            [Description("maxChars: cap on characters rendered.")] int maxChars = 60000)
            => OfflineToolExecution.RunOfflineAnalysisTool("RenderPlcBlockDocument", (meta, beginWrite) =>
            {
                if (string.IsNullOrWhiteSpace(blockPath)) meta["mayHaveWrittenFiles"] = false;
                if (maxChars < 1000 || maxChars > 2000000) throw new ArgumentException("maxChars must be between 1000 and 2000000.");
                var output = string.IsNullOrWhiteSpace(outputPath) ? null : OfflineToolExecution.PlanOutput(outputPath, nameof(outputPath));
                string? temp = null;
                try
                {
                    var hasFile = !string.IsNullOrWhiteSpace(filePath);
                    var hasBlock = !string.IsNullOrWhiteSpace(blockPath);
                    if (hasFile == hasBlock) throw new ArgumentException("Exactly one of filePath or blockPath (with softwarePath) must be given.");
                    string path;
                    if (hasFile)
                    {
                        OfflineToolExecution.RequireDocumentFile(filePath, nameof(filePath));
                        path = filePath;
                        meta["source"] = new JsonObject { ["mode"] = "file", ["path"] = filePath };
                    }
                    else
                    {
                        beginWrite();
                        var export = OfflineToolExecution.ExportBlockDocument(softwarePath, blockPath, meta);
                        temp = export.TempDir; path = export.XmlPath;
                        meta["source"] = new JsonObject {
                            ["mode"] = "block", ["softwarePath"] = softwarePath, ["blockPath"] = blockPath, ["tempExportDeleted"] = true };
                    }
                    var rendered = OfflineToolExecution.ReadDocument(hasFile ? nameof(filePath) : null,
                        () => PlcDocumentationLogic.RenderFile(path, mermaidDirection ?? "LR"));
                    var md = rendered.Markdown;
                    meta["blockName"] = rendered.Document.BlockName; meta["blockType"] = rendered.Document.BlockType; meta["language"] = rendered.Document
                        .Language;
                    meta["networkCount"] = rendered.Networks.Count; meta["graphicalNetworks"] = rendered.GraphicalNetworks; meta["textNetworks"] = rendered
                        .TextNetworks;
                    meta["interfaceMembers"] = rendered.Document.Members.Count;
                    meta["markdownLength"] = md.Length;
                    meta["markdown"] = md.Length > maxChars ? md.Substring(0, maxChars) : md;
                    meta["truncated"] = md.Length > maxChars;
                    if (output != null)
                    {
                        beginWrite();
                        OfflineToolExecution.WriteNewDocument(output, md, new UTF8Encoding(false), meta);
                        meta["output"] = VerifyOutput(output);
                    }
                    meta["apiCallSuccess"] = true; meta["dataComplete"] = md.Length <= maxChars || output != null;
                    return "Rendered " + rendered.Document.BlockType + " '" + rendered.Document.BlockName + "': " + rendered.Networks.Count + " network(s) ("
                        + rendered.GraphicalNetworks + " graphical, " + rendered.TextNetworks + " text), " + md.Length + " Markdown characters"
                        + (output != null ? ", written to " + output.FullName : "") + ".";
                }
                finally { OfflineToolExecution.DeleteAnalysisTempDir(temp); }
            });

        [McpServerTool(Name = "GeneratePlcDocumentation"),
                Description("[L2][Validation][FILE] Generate ONE Markdown program handbook from a directory of exported PLC documents (absolute path; recursive by default; extensions default [\".xml\",\".s7dcl\",\".scl\"]): an index table (block, type, number, language, networks, interface members, calls), a call cross-reference (called block → callers, flagged when the callee is not in the export), then every block rendered as by RenderPlcBlockDocument (interface table, SCL listings, Mermaid LAD/FBD graphs). outputPath must be a NEW absolute .md file (existing files are refused); returns bytes+sha256, block counts and per-file parse failures.[[ExportPlcBlocksDocuments| Typical input: the folder written by ExportPlcBlocksDocuments.]] No TIA Portal connection; nothing is saved, compiled or downloaded.")]
        public CallToolResult GeneratePlcDocumentationV4(
            [Description("directory: See the operation description and its bounds.")] string directory,
            [Description("outputPath: See the operation description and its bounds.")] string outputPath,
            [Description("title: document title.")] string title = "",
            [Description("recursive: true also scans subfolders.")] bool recursive = true,
            [Description("extensions: string[]. Supply the structured value directly; exact camelCase fields, no null or JSON string encoding.")] string[]
                ? extensions = null,
            [Description("mermaidDirection: direction of the generated Mermaid diagram - TB or LR.")] string mermaidDirection = "LR")
            => OfflineContracts
                .Run("GeneratePlcDocumentation", () =>
                    GeneratePlcDocumentation(directory, outputPath, title, recursive, OfflineContracts.Names(extensions, ""), mermaidDirection), writes: true,
                    current: false);

        public ResponseMessage GeneratePlcDocumentation(
            string directory,
            string outputPath,
            [Description("title: document title.")] string title = "",
            [Description("recursive: true also scans subfolders.")] bool recursive = true,
            [Description("extensionsJson: JSON array of file extensions to include, e.g. ['.scl','.s7dcl'].")] string extensionsJson = "",
            [Description("mermaidDirection: direction of the generated Mermaid diagram - TB or LR.")] string mermaidDirection = "LR")
            => OfflineToolExecution.RunOfflineAnalysisTool("GeneratePlcDocumentation", meta =>
            {
                meta["mayHaveWrittenFiles"] = false;
                var output = OfflineToolExecution.PlanOutput(outputPath, nameof(outputPath));
                var extensions = OfflineAnalysisLogic.ParseExtensions(extensionsJson);
                var hb = PlcDocumentationLogic.RenderHandbook(directory, recursive, extensions, title ?? "", mermaidDirection ?? "LR");
                OfflineToolExecution.WriteNewDocument(output, hb.Markdown, new UTF8Encoding(false), meta);
                meta["directory"] = directory; meta["recursive"] = recursive;
                meta["documentCount"] = hb.Entries.Count; meta["renderedBlocks"] = hb.Entries.Count - hb.Failed; meta["failedDocuments"] = hb.Failed;
                meta["failures"] =
                    new JsonArray(hb.Entries.Where(e => e.Block == null).Select(e => (JsonNode)new JsonObject { ["file"] = e.File, ["error"] = e.Error })
                        .ToArray());
                meta["blocks"] = new JsonArray(hb.Entries.Where(e => e.Block != null).Select(e => (JsonNode)new JsonObject
                {
                    ["name"] = e.Block!.Document.BlockName, ["type"] = e.Block.Document.BlockType, ["language"] = e.Block.Document.Language,
                    ["networks"] = e.Block.Networks.Count, ["calls"] = e.Block.Document.BlockCalls.Distinct().Count()
                }).ToArray());
                meta["output"] = VerifyOutput(output);
                meta["markdownLength"] = hb.Markdown.Length;
                meta["apiCallSuccess"] = true; meta["dataComplete"] = hb.Failed == 0;
                return "Documented " + (hb.Entries.Count - hb.Failed) + " block(s) from " + hb.Entries.Count + " document(s)"
                    + (hb.Failed > 0 ? " (" + hb.Failed + " failed to parse)" : "") + " into " + output.FullName + ".";
            });

        [McpServerTool(Name = "AnalyzePlcSclSource"),
                Description("[L2][Validation][OFFLINE] Heuristic pre-check of SCL source BEFORE [[ImportPlcBlocksDocuments|ImportPlcBlocksDocuments / " +
                    "]]WritePlcSclSourceFile: block " +
                "keyword pairing (IF/END_IF, CASE, FOR, WHILE, REPEAT, REGION, FUNCTION[_BLOCK], ORGANIZATION_BLOCK, DATA_BLOCK, TYPE, STRUCT, " +
                "VAR*/END_VAR), unbalanced ( ) [ ], '=' at statement level instead of ':=', statement before ELSE/ELSIF/UNTIL/END_* without ';', GOTO, WHILE " +
                "TRUE, nesting depth, line length, tabs/trailing whitespace, ';;', unterminated (* comment, TODO/FIXME markers. Input is EITHER sourceText " +
                "OR filePath (absolute .scl/.txt; UTF-8). rules optional, e.g. " +
                "{\"disabled\":[\"SCL007\",\"SCL008\"],\"maxLineLength\":120,\"maxNesting\":5,\"markers\":[\"TODO\"]}. Returns findings {rule, severity " +
                "error|warning|info, line, message, text} sorted by line, counts per severity and the rule catalog. Heuristics only: 'data.ok' means no " +
                "finding, NOT that TIA will compile the source; the TIA compiler (CompilePlcSoftware) remains the verdict. Nothing is saved, compiled or " +
                "downloaded. language=stl reports STL/AWL blocks, networks, labels, jumps and migration risks. language=unifiedJs reports Classic VBScript " +
                "and browser leftovers in WinCC Unified JavaScript as hints only.")]
        public CallToolResult LintPlcSclSourceV4(
            [Description("sourceText: the SCL source text to lint.")] string sourceText = "",
            [Description("filePath: See the operation description and its bounds.")] string filePath = "",
            [Description("rules: LintRules. Supply the structured value directly; exact camelCase fields, no null or JSON string encoding.")] LintRules? rules =
                null,
            [Description("limit: See the operation description and its bounds.")] int limit = 500,
            [Description("language: scl (default) | stl | unifiedJs.")] string language = "scl")
            => OfflineContracts
                .Run("AnalyzePlcSclSource", () => LintPlcSclSource(sourceText, filePath, OfflineContracts.Domain(rules, "{}"), limit, language),
                    writes: false, current: false);

        public ResponseMessage LintPlcSclSource(
            [Description("sourceText: the SCL source text to lint.")] string sourceText = "",
            string filePath = "",
            [Description("rulesJson: JSON object of lint rules to enable / disable ('{}' = defaults).")] string rulesJson = "",
            int limit = 500,
            [Description("language: scl (default) | stl | unifiedJs.")] string language = "scl")
            => OfflineToolExecution.RunOfflineAnalysisTool("AnalyzePlcSclSource", meta =>
            {
                meta["mayHaveWrittenFiles"] = false;
                if (limit < 1 || limit > 5000) throw new ArgumentException("limit must be between 1 and 5000.");
                if (language is not ("scl" or "stl" or "unifiedJs"))
                    throw new AdapterPreconditionException("Set language to scl, stl or unifiedJs.", nameof(language));
                var hasText = !string.IsNullOrWhiteSpace(sourceText);
                var hasFile = !string.IsNullOrWhiteSpace(filePath);
                if (hasText == hasFile) throw new ArgumentException("Exactly one of sourceText or filePath must be given.");
                string source;
                if (hasFile)
                {
                    if (!Path.IsPathRooted(filePath)) throw new ArgumentException("filePath must be absolute.");
                    if (!File.Exists(filePath)) throw new FileNotFoundException("filePath not found: " + filePath, filePath);
                    source = File.ReadAllText(filePath, Encoding.UTF8);
                    meta["filePath"] = filePath;
                }
                else source = sourceText;
                if (source.Length > 4_000_000) throw new ArgumentException("Source exceeds 4 MB.");
                if (language != "scl")
                {
                    var migration = new MigrationFindings(rulesJson, limit);
                    if (language == "stl")
                        return StlSourceAnalyzer.Analyze(source, hasFile ? nameof(filePath) : nameof(sourceText),
                            () => ReadStlSymbols(filePath), migration, meta);
                    return migration.AnalyzeUnifiedJs(source, meta);
                }
                var options = PlcDocumentationLogic.ParseLintOptions(rulesJson);
                var findings = PlcDocumentationLogic.LintScl(source, options);
                meta["lineCount"] = source.Replace("\r\n", "\n").Split('\n').Length;
                meta["findingCount"] = findings.Count;
                meta["errors"] = findings.Count(f => f.Severity == "error");
                meta["warnings"] = findings.Count(f => f.Severity == "warning");
                meta["infos"] = findings.Count(f => f.Severity == "info");
                meta["findings"] = new JsonArray(findings.Take(limit).Select(f => (JsonNode)PlcDocumentationLogic.FindingJson(f)).ToArray());
                meta["truncated"] = findings.Count > limit;
                meta["disabledRules"] = new JsonArray(options.Disabled.Select(d => (JsonNode)d).ToArray());
                meta["rules"] = PlcDocumentationLogic.RuleCatalog();
                meta["ok"] = findings.All(f => f.Severity != "error");
                meta["verdictNote"] = "Heuristic pre-check only; CompilePlcSoftware is the compiler verdict.";
                meta["apiCallSuccess"] = true; meta["dataComplete"] = findings.Count <= limit;
                return findings.Count == 0 ? "No findings in " + meta["lineCount"] + " line(s)."
                    : findings.Count + " finding(s): " + meta["errors"] + " error(s), " + meta["warnings"] + " warning(s), " + meta["infos"] + " info.";
            });

        private static StlSourceAnalyzer.Symbols ReadStlSymbols(string filePath)
        {
            var symbols = new StlSourceAnalyzer.Symbols { Requested = !string.IsNullOrWhiteSpace(filePath) };
            if (!symbols.Requested) return symbols;
            var files = Directory.GetFiles(Path.GetDirectoryName(filePath)!, "*.xml");
            Array.Sort(files, StringComparer.Ordinal);
            symbols.SkippedFiles = Math.Max(0, files.Length - 50);
            foreach (string path in files.Take(50))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length > TableFile.MaximumBytes) { symbols.SkippedFiles++; continue; }
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var table = PlcTagTableExchange.ToTable(PlcTagTableExchange.Parse(reader.ReadToEnd()));
                    int kind = Array.IndexOf(table.Columns, "Kind");
                    int address = Array.IndexOf(table.Columns, "Address");
                    int name = Array.IndexOf(table.Columns, "Name");
                    foreach (var row in table.Rows.Where(r => r[kind] == "Tag")) symbols.Add(row[address], row[name]);
                    symbols.Tables.Add(Path.GetFileName(path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                    or InvalidOperationException or System.Xml.XmlException)
                {
                    symbols.SkippedFiles++;
                }
            }
            return symbols;
        }
    }
}
