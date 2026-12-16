using TiaMcp.Logic.V4.Domain;
using ModelContextProtocol.Protocol;
using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.Siemens;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class QualityAuditTools
    {
        private const string CrossBlockRulesDescription =
            "Supply exports from one PLC per directory. multi-assign-coil checks global operands (DB members and PLC tags) only. It warns on " +
            "repeated LAD/FBD assign coils on the same element or slice. It excludes variable or expression indices, set/reset coils, " +
            "SCL assignments (statement nesting is not tracked), and call or part outputs. cross-ob-shared-write compares only ProgramCycle " +
            "and CyclicInterrupt OB call trees. It warns when both access overlapping global operands and either writes. It excludes unknown " +
            "access directions and interrupt-to-interrupt comparisons. Startup and PullOrPlugOfModules are excluded. " +
            "semanticScope.semanticNotCovered lists the remaining OB classes, including error OBs.";
        private const string SemanticRulesDescription =
            "true adds semantic hazard rules: stateful-on-temp (timers, counters, edge detectors or edge memory in Temp) and state-machine-deadend " +
            "(CASE jumps to an undefined state, or a state without exit), multi-assign-coil and cross-ob-shared-write. " +
            "Supply exports from one PLC per directory.";
        private const string PreflightDescription =
            "true runs the offline import preflight: SCL syntax lint, SimaticML XSD (with schemaDirectory), duplicate block names and numbers, " +
            "the semantic rules and, with enabled component libraries, calls to their blocks. Read data.preflight.passed with each check's " +
            "notRun. Checks files only; the import preview still checks the project.";
        private const string SchemaDirectoryDescription =
            "Absolute local PublicAPI Schemas folder of the target release, used by preflight for fragment XSD checks; empty skips them. " +
            "Siemens schemas are not shipped. Requires preflight=true; <=128 XSD files, no reparse paths.";
        private const string GuidelineProfileDescription =
            "Comma-separated guideline profiles: plc-core (programming and style guide hints), wincc-unified (also reads .js/.hmi.js scripts), " +
            "library-unit (FB/FC blocks that need a block or type missing from the directory). Hints go to data.guideline and never change " +
            "findings or qualityPassed. Empty adds nothing.";

        [McpServerTool(Name = "AuditEngineeringExports"),
                Description("[L2][Validation][FILE] Independent offline engineering quality checks: block names (optional regex policy), duplicate names, " +
                "block/network comments, metadata, network count, plus configurable XML XPath rules for hardware, library or other export metadata. " +
                "rules=[{id,files?:regex,xpath:element-selector,minCount?:0,maxCount?:number,valuePattern?:regex,severity?:info|warning|error}]. Use " +
                "local-name() in XPath for namespaced XML. Unmatched rules are explicitly notEvaluated. Bounded 1000 files/2000 findings; failures and " +
                "truncation mark dataComplete=false. Optional NEW absolute .html or .pdf report; PDF requires the companion Python environment (ReportLab). " +
                "success means the audit executed; qualityPassed is the policy verdict. Does not query native cross references, connect to TIA, certify " +
                "hardware or compile. Enable semanticRules to check for stateful instances or edge memory in Temp and CASE state-machine dead ends. " +
                CrossBlockRulesDescription + " guidelineProfile=plc-core adds programming-guideline hints and " +
                "wincc-unified adds Unified script hints for .js files in data.guideline, outside qualityPassed. " +
                "preflight=true is the offline check before a directory batch import.")]
        public CallToolResult AuditEngineeringExportsV4(
            [Description("Existing absolute directory of exported XML/SCL/S7DCL/AML files.")] string directoryPath,
            [Description("XPath checks on the files: id and xpath, optionally files, minCount, maxCount, valuePattern and severity.")] XPathRule[]? rules =
                null,
            [Description("Optional regex naming policy; empty disables naming-policy findings.")] string blockNamePattern = "",
            [Description("Maximum networks per block before a warning, 1..10000.")] int maxNetworks = 100,
            [Description("Optional new absolute .html/.pdf report path; empty returns JSON only.")] string reportPath = "",
            [Description(SemanticRulesDescription)] bool semanticRules = false,
            [Description(PreflightDescription)] bool preflight = false,
            [Description(SchemaDirectoryDescription)] string schemaDirectory = "",
            [Description(GuidelineProfileDescription)] string guidelineProfile = "")
            => OfflineContracts
                .Run("AuditEngineeringExports", () =>
                    AuditEngineeringExports(directoryPath, OfflineContracts.Domain(rules, "[]"), blockNamePattern, maxNetworks, reportPath,
                        semanticRules, preflight, schemaDirectory, guidelineProfile),
                    writes: !string.IsNullOrWhiteSpace(reportPath), current: false);

        public ResponseMessage AuditEngineeringExports([Description("Existing absolute directory of exported XML/SCL/S7DCL/AML files.")] string directoryPath,
                [Description("JSON array of explicit XPath count/value policies; unmatched rules are unevaluated.")] string rulesJson = "[]",
                [Description("Optional regex naming policy; empty disables naming-policy findings.")] string blockNamePattern = "",
                [Description("Maximum networks per block before a warning, 1..10000.")] int maxNetworks = 100,
                [Description("Optional new absolute .html/.pdf report path; empty returns JSON only.")] string reportPath = "",
                [Description(SemanticRulesDescription)] bool semanticRules = false,
                [Description(PreflightDescription)] bool preflight = false,
                [Description(SchemaDirectoryDescription)] string schemaDirectory = "",
                [Description(GuidelineProfileDescription)] string guidelineProfile = "")
            => OfflineToolExecution.RunOfflineAnalysisTool("AuditEngineeringExports", (meta, beginWrite) =>
            {
                var output = string.IsNullOrEmpty(reportPath) ? null : OfflineToolExecution.PlanOutput(reportPath, nameof(reportPath),
                    "Supply a new absolute reportPath in an existing directory; existing outputs cannot be overwritten.");
                bool pdf = reportPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
                if (output != null && !pdf && !reportPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    throw new AdapterPreconditionException("Set reportPath to a new .html or .pdf file.", "reportPath");
                var result = EngineeringQualityAudit.Audit(directoryPath, rulesJson, blockNamePattern, maxNetworks, semanticRules, preflight, schemaDirectory,
                    guidelineProfile, componentLibraries: true);
                foreach (var item in result) meta[item.Key] = item.Value?.DeepClone();
                if (output != null)
                {
                    if (pdf)
                    {
                        string root = EcosystemFiles.RepositoryRoot();
                        string bridge = TiaMcp.Core.Protocol.Locations.BundleLayout.RequirePath(root, "scripts/ecosystem/plc_tools_bridge.py");
                        string python = TiaMcp.Core.Protocol.Locations.DataLocations.Current.EcosystemPythonExecutable;
                        if (!Path.IsPathRooted(python) || !File.Exists(python))
                            throw new AdapterPreconditionException("Install the companion Python environment with tia install-plc-tools before requesting a " +
                                "PDF report.",
                                    "reportPath");
                        var request = new JsonObject { ["mode"] = "audit-pdf", ["outputPath"] = output.FullName, ["report"] = result.DeepClone() };
                        beginWrite();
                        var render = EcosystemFiles.Run(python, new[] { "-I", "-X", "utf8", bridge }, output.DirectoryName!, request.ToJsonString(), 60)
                            .GetAwaiter().GetResult();
                        meta["pdfRenderer"] = render;
                        if (render["success"]?.GetValue<bool>() != true) throw new InvalidOperationException("PDF renderer failed: " + render["stderr"]);
                    }
                    else
                    {
                        beginWrite();
                        using (var stream = new FileStream(output.FullName, FileMode.CreateNew, FileAccess.Write))
                        using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) writer.Write(EngineeringQualityAudit.Html(result));
                    }
                    meta["report"] = NativeFileOutput.Verify(output);
                }
                const string summary = "Audit executed. Inspect qualityPassed, dataComplete, findings and notEvaluated rules";
                string text = summary + (preflight ? " and data.preflight.passed, checks and notRun." : ".");
                return string.IsNullOrEmpty(guidelineProfile) ? text : text + " Read data.guideline for guideline hints; they do not affect qualityPassed.";
            });
    }
}
