using TiaMcp.Logic.V4.Construction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TiaMcpServer.Siemens;


using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.ToolPipeline.Siemens.Services;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class PlcBuildTools
    {
        private readonly PlcArtifactPortSession _session;

        internal const string BeforeImportEvidence = "plcBuildBeforeImport";
        internal delegate string Classifier(string file, out string subKind, out string objectName);
        internal Classifier ClassifyDocument { get; set; } = PlcProgramImport.ClassifyPlcXml;

        private sealed class CandidateFileException : IOException
        {
            internal string FilePath { get; }
            internal CandidateFileException(string path, Exception cause)
                : base("Inspect the generated XML file before repeating the build: " + path, cause) => FilePath = path;
        }

        public PlcBuildTools(PlcOrganisationPortService service) => _session = new PlcArtifactPortSession(service, "BuildAndImportPlcArtifact");

        [McpServerTool(Name = "BuildAndImportPlcArtifact"), Description("[L1][PLC-Software] MAIN tool for creating new PLC blocks from natural language. Build one PLC artifact (UDT/tag table/GlobalDB/FC/FB) from structured JSON, then optionally import and compile. Use dryRun=true first to validate. Workflow: describe block in JSON → dryRun → review → dryRun=false to import. Replaces the multi-step Build*Xml + ImportPlcBlock sequence. kind fc|fb writes the V21 document format and is available on V21 only; udt, tagtable and globaldb use the serving release's header. overwrite=false (default) refuses an existing object of the same name before the import (Siemens.Engineering.ImportOptions.None); overwrite=true replaces it (Siemens.Engineering.ImportOptions.Override). With overwrite=true and softwarePath, dryRun needs a bound project (else PROJECT_NOT_BOUND) and returns data.evidence.targetState and data.evidence.planHash for the object the artifact would replace; replacing an existing object requires that planHash as expectedPlanHash and returns PLAN_STALE if the object changed since the preview. Native behaviorPolicy remains current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult PlcBuildAndImportV4(
            [Description("softwarePath: PLC software path, e.g. 'PLC_1'. Required only when dryRun=false.")] string softwarePath,
            [Description("kind: udt|tagtable|globaldb|fc|fb")] string kind,
            [Description("spec: PlcArtifactSpec(kind). Supply the structured value directly; exact camelCase fields, no null or JSON string " +
                "encoding.")] PlcArtifactSpec spec,
            [Description("typeGroupPath: PLC data type group path for kind=udt.")] string typeGroupPath = "",
            [Description("tagFolderPath: PLC tag table group path for kind=tagtable.")] string tagFolderPath = "",
            [Description("blockGroupPath: PLC block group path for kind=globaldb|fc.")] string blockGroupPath = "",
            [Description("compileAfter: compile PLC after import when dryRun=false.")] bool compileAfter = true,
            [Description("dryRun: true writes temporary candidate XML and returns the import plan without importing/compiling.")] bool dryRun = true,
            [Description("overwrite: false (default) refuses an existing object of the same name before the import; true replaces it " +
                "(Siemens.Engineering.ImportOptions.Override).")] bool overwrite =
                false,
            [Description("expectedPlanHash: data.evidence.planHash of a dryRun=true, overwrite=true preview of the same call; required when " +
                "dryRun=false replaces an existing object.")] string expectedPlanHash = "")
            => OfflineContracts.Run("BuildAndImportPlcArtifact", () =>
            {
                try
                {
                    return PlcBuildAndImport(softwarePath, kind, OfflineContracts.Artifact(kind, spec, "spec"), typeGroupPath, tagFolderPath,
                        blockGroupPath, compileAfter, dryRun, overwrite, expectedPlanHash);
                }
                catch (CandidateFileException failure)
                {
                    var meta = new JsonObject { ["operationSuccess"] = false, ["mayHaveWrittenFiles"] = true };
                    OfflineToolExecution.RecordUnconfirmedOutput(meta, failure.FilePath);
                    return new ResponsePlcProgramImport { Message = failure.Message, Meta = meta };
                }
            }, writes: true, current: true);

        public ResponsePlcProgramImport PlcBuildAndImport(
            [Description("softwarePath: PLC software path, e.g. 'PLC_1'. Required only when dryRun=false.")] string softwarePath,
            [Description("kind: udt|tagtable|globaldb|fc|fb")] string kind,
            [Description("json: structured JSON matching the corresponding BuildPlc* tool.")] string json,
            [Description("typeGroupPath: PLC data type group path for kind=udt.")] string typeGroupPath = "",
            [Description("tagFolderPath: PLC tag table group path for kind=tagtable.")] string tagFolderPath = "",
            [Description("blockGroupPath: PLC block group path for kind=globaldb|fc.")] string blockGroupPath = "",
            [Description("compileAfter: compile PLC after import when dryRun=false.")] bool compileAfter = true,
            [Description("dryRun: true writes temporary candidate XML and returns the import plan without importing/compiling.")] bool dryRun = true,
            bool overwrite = false,
            string expectedPlanHash = "")
        {
            var failed = new List<ImportFailure>();
            var importedTypes = new List<string>();
            var importedTagTables = new List<string>();
            var importedBlocks = new List<string>();
            ResponseCompile? compile = null;
            string? xmlPath = null;
            var fileState = new JsonObject();
            bool importStarted = false;

            try
            {
                var normalizedKind = NormalizePlcBuildKind(kind);
                _session.RequireBuildFormat(normalizedKind);
                var capability = AnalyzePlcBuildCapability(normalizedKind, json);
                var build = BuildPlcArtifact(normalizedKind, json);
                var xml = build["xml"]?.ToString() ?? "";
                ConstructionAdapter.VerifyOutput(xml, false);
                var document = TiaMcp.Adapters.Contracts.SimaticMlImportWindow.Load(System.Text.Encoding.UTF8.GetBytes(xml));
                TiaMcp.Adapters.Contracts.SimaticMlImportWindow.RequireBlockProgram(HardwareContract.ReleaseKey, document, "spec");
                var classifiedKind = PlcProgramImport.ClassifyPlcXml(document, normalizedKind, out var subKind, out var classifiedObjectName);
                // Only the implicit approval check validates in memory. Execution builds its own file for import.
                bool precheck = dryRun && McpServer.IsReadOnlyApprovalPreview && TiaMcp.Core.Protocol.Audit.AuditInvocation.IsReadOnlyPreview;
                string? tempDir = null;
                if (!precheck)
                {
                    tempDir = Path.GetFullPath(Path.Combine(TiaMcp.Core.Protocol.Locations.DataLocations.Current.TempDirectory,
                        "tia_mcp_plc_build_import_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")));
                    var fileName = EngineeringFileNames.MakeSafeFileName(classifiedObjectName) + ".xml";
                    xmlPath = Path.Combine(tempDir, fileName);
                    Directory.CreateDirectory(tempDir);
                    OfflineToolExecution.WriteNewDocument(new FileInfo(xmlPath), xml, System.Text.Encoding.UTF8, fileState);
                    classifiedKind = ClassifyDocument(xmlPath, out subKind, out classifiedObjectName);
                }
                if (classifiedKind == "unknown")
                {
                    failed.Add(new ImportFailure
                    {
                        Path = xmlPath ?? "spec",
                        Error = "Generated XML could not be classified as a supported PLC XML artifact."
                    });
                }

                var plan = overwrite && failed.Count == 0 && classifiedKind is "type" or "tagtable" or "block"
                    && (!dryRun || softwarePath.Length != 0)
                    ? ReplacementPlan(softwarePath, classifiedKind, classifiedKind == "type" ? typeGroupPath : classifiedKind == "tagtable" ? tagFolderPath
                        : blockGroupPath, classifiedObjectName, xml, dryRun, precheck, expectedPlanHash) : null;

                var discoveredTypes = classifiedKind == "type" ? new List<string> { classifiedObjectName } : new List<string>();
                var discoveredTagTables = classifiedKind == "tagtable" ? new List<string> { classifiedObjectName } : new List<string>();
                var discoveredBlocks = classifiedKind == "block" ? new List<string> { classifiedObjectName } : new List<string>();

                if (!dryRun && failed.Count == 0)
                    compile =
                        PlcBuildAndImportApply(softwarePath, typeGroupPath, tagFolderPath, blockGroupPath, compileAfter, xmlPath!, classifiedKind,
                            classifiedObjectName, importedTypes, importedTagTables, importedBlocks, failed, overwrite, () => importStarted = true,
                            expectedPlanHash);

                var response = PlcProgramImport.BuildPlcProgramImportResponse(
                    tempDir ?? "",
                    dryRun,
                    discoveredTypes,
                    discoveredTagTables,
                    new List<string>(),
                    discoveredBlocks,
                    importedTypes,
                    importedTagTables,
                    new List<string>(),
                    importedBlocks,
                    failed,
                    compile);
                response.BuildKind = normalizedKind;
                response.CapabilityDecision = capability.Decision;
                response.CapabilityWarnings = capability.Warnings;
                response.RecommendedNextActions = capability.NextActions;
                response.GeneratedDirectory = tempDir;
                response.WrittenFiles = xmlPath == null ? Array.Empty<string>() : new[] { xmlPath };
                response.Message = precheck ? $"PLC build/import precheck kind={normalizedKind}: classified={classifiedKind}/{subKind}, failed={failed.Count}"
                    : dryRun
                    ? $"PLC build/import dry-run kind={normalizedKind}: generated '{xmlPath}', classified={classifiedKind}/{subKind}, failed={failed.Count}"
                    : $"PLC build/import kind={normalizedKind}: generated '{xmlPath}', importedTypes={importedTypes.Count}, importedTagTables={importedTagTables.Count}, importedBlocks={importedBlocks.Count}, failed={failed.Count}, compileState={compile?.State ?? "-"}";
                response.Meta ??= new JsonObject();
                if (!importStarted && failed.Count > 0 && xmlPath != null) OfflineToolExecution.RecordUnconfirmedOutput(response.Meta, xmlPath);
                response.Meta["offlineBuildOk"] = build["ok"]?.GetValue<bool>() == true;
                response.Meta["classifiedKind"] = classifiedKind;
                response.Meta["classifiedSubKind"] = subKind;
                response.Meta["capabilityDecision"] = capability.Decision;
                response.Meta["capabilityWarnings"] = new JsonArray(capability.Warnings.Select(x => (JsonNode)x).ToArray());
                response.Meta["recommendedNextActions"] = new JsonArray(capability.NextActions.Select(x => (JsonNode)x).ToArray());
                if (plan != null && dryRun) response.Meta["evidence"] = plan;
                return response;
            }
            catch (Exception error) when (!importStarted
                && error is OperationCanceledException or TiaMcp.Adapters.Contracts.AdapterPreconditionException or OfflineContracts.Rejected)
            {
                if ((string?)fileState["filePath"] is string path) OfflineToolExecution.RecordOutputCleanup(fileState, path);
                error.Data[BeforeImportEvidence] = fileState;
                throw;
            }
            catch (Exception error) when (xmlPath == null
                && error is ArgumentException or InvalidOperationException or System.Xml.XmlException or System.Text.Json.JsonException)
            {
                throw new TiaMcp.Adapters.Contracts.AdapterPreconditionException(error.Message, "spec");
            }
            catch (Exception error) when (!importStarted && xmlPath != null)
            {
                if ((bool?)fileState["mayHaveWrittenFiles"] != true)
                    throw new TiaMcp.Core.Protocol.Locations.DataLocationIOException(xmlPath, "Could not create the candidate XML");
                throw new CandidateFileException(xmlPath, error);
            }
            catch (Exception ex) when (ex is not McpException && ex is not NotSupportedException && ex is not TiaMcp.Adapters.Contracts
                    .AdapterPreconditionException)
            {
                throw new McpProtocolException($"Unexpected error running BuildAndImportPlcArtifact: {ex.Message}", ex, McpErrorCode.InvalidParams);
            }
        }

        private ResponseCompile? PlcBuildAndImportApply(
            string softwarePath,
            string typeGroupPath,
            string tagFolderPath,
            string blockGroupPath,
            bool compileAfter,
            string xmlPath,
            string classifiedKind,
            string classifiedObjectName,
            List<string> importedTypes,
            List<string> importedTagTables,
            List<string> importedBlocks,
            List<ImportFailure> failed,
            bool overwrite,
            Action beforeDispatch,
            string expectedPlanHash)
        {
            if (classifiedKind == "type")
            {
                try
                {
                    _session.ImportType(softwarePath, typeGroupPath, xmlPath, overwrite, beforeDispatch, expectedPlanHash);
                    importedTypes.Add(classifiedObjectName);
                }
                catch (PortalException pex) { failed.Add(new ImportFailure { Path = xmlPath, Error = pex.Message }); }
            }
            else if (classifiedKind == "tagtable")
            {
                try
                {
                    _session.ImportPlcTagTable(softwarePath, tagFolderPath, xmlPath, overwrite, beforeDispatch, expectedPlanHash);
                    importedTagTables.Add(classifiedObjectName);
                }
                catch (PortalException pex) { failed.Add(new ImportFailure { Path = xmlPath, Error = pex.Message }); }
            }
            else if (classifiedKind == "block")
            {
                try
                {
                    _session.ImportBlock(softwarePath, blockGroupPath, xmlPath, overwrite, beforeDispatch, expectedPlanHash);
                    importedBlocks.Add(classifiedObjectName);
                }
                catch (PortalException pex) { failed.Add(new ImportFailure { Path = xmlPath, Error = pex.Message }); }
            }
            else
            {
                failed.Add(new ImportFailure { Path = xmlPath, Error = "Unsupported classified kind: " + classifiedKind });
            }

            if (!compileAfter || failed.Count != 0)
                return null;

            try
            {
                var result = _session.CompileSoftware(softwarePath);
                return PlcArtifactPortSession.BuildCompileResponse(softwarePath, result);
            }
            catch (PortalException pex)
            {
                failed.Add(new ImportFailure { Path = softwarePath, Error = $"[{pex.Code}] {pex.Message}" });
                return null;
            }
        }

        // A replacing build binds the generated XML and the object it would replace. A preview reads the target and issues the plan hash;
        // the approval precheck and an apply compare the argument half here, and the worker compares the target half before import.
        private JsonObject? ReplacementPlan(string softwarePath, string kind, string group, string name, string xml, bool dryRun, bool precheck,
            string expectedPlanHash)
        {
            if (dryRun && !_session.HasProject)
                throw new OfflineContracts.Rejected(new TiaMcp.Core.Protocol.V4.Error("No project is bound.",
                    new TiaMcp.Core.Protocol.V4.ProjectNotBoundDetails()));
            try { return ReadReplacementPlan(softwarePath, kind, group, name, xml, dryRun, precheck, expectedPlanHash); }
            catch (Exception error) when (error is not (TiaMcp.Adapters.Contracts.AdapterPreconditionException or OperationCanceledException))
            {
                // Nothing was imported: the replaced object could not be read, so no plan is issued or checked.
                throw new TiaMcp.Adapters.Contracts.AdapterPreconditionException("The object this artifact would replace could not be read before " +
                    "the import: " + error.Message, null, false, error);
            }
        }

        private JsonObject? ReadReplacementPlan(string softwarePath, string kind, string group, string name, string xml, bool dryRun, bool precheck,
            string expectedPlanHash)
        {
            string input = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(xml))).ToLowerInvariant();
            string arguments = TiaMcp.Adapters.Contracts.TargetStatePolicy.ArgumentsDigest(HardwareContract.ReleaseKey, _session.BoundProject,
                "BuildAndImportPlcArtifact:" + kind, softwarePath, "", group, true, null, null, input);
            if (!dryRun)
            {
                if (expectedPlanHash.Length != 0 && TiaMcp.Adapters.Contracts.TargetStatePolicy.Mismatch(expectedPlanHash,
                    arguments + expectedPlanHash.Substring(Math.Min(32, expectedPlanHash.Length))) is string changed)
                    throw TiaMcp.Adapters.Contracts.TargetStatePolicy.Stale(changed);
                return null;
            }
            var (states, digest) = _session.ReadTarget(softwarePath, group, kind, name);
            string planHash = arguments + digest;
            if (precheck)
            {
                if (expectedPlanHash.Length == 0 && states.Count != 0) throw TiaMcp.Adapters.Contracts.TargetStatePolicy.PreviewRequired();
                if (expectedPlanHash.Length != 0 && TiaMcp.Adapters.Contracts.TargetStatePolicy.Mismatch(expectedPlanHash, planHash) is string reason)
                    throw TiaMcp.Adapters.Contracts.TargetStatePolicy.Stale(reason);
            }
            return new JsonObject { ["planHash"] = planHash, ["targetState"] = states };
        }

        private static string NormalizePlcBuildKind(string kind)
        {
            var normalized = (kind ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "").Replace("_", "");
            return normalized switch
            {
                "udt" => "udt",
                "type" => "udt",
                "plcstruct" => "udt",
                "tagtable" => "tagtable",
                "plctagtable" => "tagtable",
                "globaldb" => "globaldb",
                "db" => "globaldb",
                "fc" => "fc",
                "function" => "fc",
                "fb" => "fb",
                "functionblock" => "fb",
                _ => throw new ArgumentException("Unsupported PLC build kind. Supported values: udt|tagtable|globaldb|fc|fb.")
            };
        }

        private static JsonObject BuildPlcArtifact(string kind, string json)
        {
            string outputRelease = HardwareContract.ReleaseKey;
            return kind switch
            {
                "udt" => PlcBuilderToolJson.BuildUdt(json, outputRelease),
                "tagtable" => PlcBuilderToolJson.BuildTagTableForRelease(json, outputRelease),
                "globaldb" => PlcBuilderToolJson.BuildGlobalDb(json, outputRelease),
                "fc" => PlcBuilderToolJson.ComposeFcBlock(json),
                "fb" => PlcBuilderToolJson.ComposeFbBlock(json),
                _ => throw new ArgumentException("Unsupported PLC build kind: " + kind)
            };
        }

        private static PlcBuildCapabilityDecision AnalyzePlcBuildCapability(string kind, string json)
        {
            var result = new PlcBuildCapabilityDecision();
            if (kind != "fc" && kind != "fb")
            {
                result.Decision = "declaration-xml";
                result.NextActions.Add("Import generated declaration XML in dependency order, then run CompilePlcDiagnostics.");
                return result;
            }

            JsonObject? root = null;
            try
            {
                root = JsonNode.Parse(json) as JsonObject;
            }
            catch
            { /* swallow(parse-fallback): Capability analysis reports a warning; the builder still performs authoritative JSON validation. */
                result.Warnings.Add("PLC JSON could not be parsed for capability analysis; builder will still validate the schema.");
                result.NextActions.Add("Fix JSON parsing/schema errors before importing into TIA Portal.");
                return result;
            }

            var structuredText = root?["structuredText"] as JsonObject;
            var operations = structuredText?["operations"] as JsonArray;
            if (operations == null)
            {
                if (root?["structuredTextInnerXml"] != null || root?["structuredTextXml"] != null || root?["sclInnerXml"] != null)
                {
                    result.Decision = "raw-structuredtext-xml";
                    result.Warnings
                        .Add("Raw StructuredText XML was supplied. This path is only safe when cloned from a TIA export or generated by a verified builder.");
                    result.NextActions.Add("Dry-run first, import into a disposable project, then require CompilePlcDiagnostics errors=0.");
                }
                return result;
            }

            var risky = new List<string>();
            for (var i = 0; i < operations.Count; i++)
            {
                if (operations[i] is not JsonObject op) continue;
                foreach (var name in new[] { "condition", "source", "sym", "name" })
                {
                    if (op[name] is JsonNode n && LooksLikeSclExpression(n.ToString()))
                        risky.Add($"$.structuredText.operations[{i}].{name}='{n}'");
                }
            }

            if (risky.Count > 0)
            {
                result.Decision = "external-scl-recommended";
                result.Warnings.Add("The PLC XML DSL is intentionally narrow. Complex SCL expressions were detected: " + string.Join("; ", risky.Take(8)));
                result.NextActions
                    .Add("Prefer a native .scl/.s7dcl external source and import via ImportPlcBlockDocuments/ImportPlcBlocksDocuments, or use a verified SCL " +
                    "template from templates/plc/scl-examples.");
                result.NextActions
                    .Add("If you still use XML DSL, split expressions into verified primitive operations and run dryRun=true plus CompilePlcDiagnostics.");
            }
            else
            {
                result.NextActions.Add("Run dryRun=true first, then import with compileAfter=true and require CompilePlcDiagnostics errors=0.");
            }

            return result;
        }

        private static bool LooksLikeSclExpression(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            var s = value.Trim();
            if (s.StartsWith("\"", StringComparison.Ordinal) && s.EndsWith("\"", StringComparison.Ordinal)) return false;
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (string.Equals(s, "TRUE", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "FALSE", StringComparison.OrdinalIgnoreCase)) return true;
            return s.Any(IsComplexSclToken);
        }

        private static bool IsComplexSclToken(char ch)
        {
            return char.IsWhiteSpace(ch) || ch == '(' || ch == ')' || ch == '+' || ch == '-' || ch == '*' || ch == '/' ||
                   ch == '<' || ch == '>' || ch == '=' || ch == ':' || ch == ';' || ch == ',';
        }

        private sealed class PlcBuildCapabilityDecision
        {
            public string Decision { get; set; } = "xml-dsl";
            public List<string> Warnings { get; } = new();
            public List<string> NextActions { get; } = new();
        }
    }
}
