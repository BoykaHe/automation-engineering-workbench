using ModelContextProtocol.Protocol;
using TiaMcp.Logic.V4.Inputs;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.ToolPipeline.Siemens.Services;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class PlcCausalTraceTools
    {
        private readonly PlcOrganisationPortService _session;
        public PlcCausalTraceTools(PlcOrganisationPortService service) => _session = service;
        [McpServerTool(Name = "TraceTagCause"),
                Description("[L2][Online-Monitoring] Answer 'why is tag X this value / what sets it' by static analysis of the OFFLINE project. Read-only: exports code blocks to SimaticML and finds every network that WRITES the tag (LAD coils S/R/=, or StructuredText ':=' assignments) plus the gating condition operands in those networks. Cross-reference service is not needed. Then live-read the returned gatingConditions with GetPlcLiveValuesS7 to see which condition is currently driving the value. Tip: pass blockScope to limit which blocks are scanned (faster). NOTE: block export needs the project OFFLINE in TIA — Openness cannot export blocks while it is connected online to the PLC. Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult TraceTagCauseV4(
            [Description("softwarePath: PLC software path from GetProjectTree, e.g. '安全PLC'.")] string softwarePath,
            [Description("tag: symbol to trace. Accepts a full path ('Crew_Data.Saddle_locationX') or a member name ('故障代码'). Quotes/whitespace are ignored.")] string tag,
            [Description("blockScope: optional regex to limit scanned code blocks by name (e.g. 'FC|Main'). Empty scans all code blocks.")] string blockScope =
                "")
            => RuntimeToolContract.Run("TraceTagCause", true, true, () =>
            {
                return TraceTagCause(softwarePath, tag, blockScope);
            });

        public ResponseJsonReport TraceTagCause(string softwarePath, string tag, string blockScope = "")
        {
            try
            {
                var result = _session.TraceTagCause(softwarePath, tag, blockScope);
                result.Meta = ResponseMeta.Basic(DateTime.Now, result.Ok == true);
                return result;
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpProtocolException($"TraceTagCause failed: {ex.Message}{McpHints.Recovery(ex)}", ex, McpErrorCode.InternalError);
            }
        }

        [McpServerTool(Name = "TraceTagCauseLive"),
                Description("[L2][Online-Monitoring] Find the writers of a tag with TraceTagCause and read their gating conditions. " +
                "Block export requires the project offline in TIA. The default s7 channel reads absolute addresses from the PLC tag table " +
                "over a separate read-only S7 connection (port 102). A configured online-target list requires a listed IPv4 literal. " +
                "For operands without an absolute address, use channel plcsimAdvanced in simulation. On a physical CPU, use OPC UA for symbolic reads. " +
                "plcsimAdvanced reads global symbols, including optimized DB members, from a running PLCSIM Advanced instance without an IP " +
                "or a physical PLC. The instance must run the program of this project. Block-local (#) operands stay unresolved. " +
                "The offline trace drops variable array indexes and cannot distinguish dots inside names from component separators. " +
                "These names cannot be reconstructed. Inspect per-tag errors. For an offline-only trace use TraceTagCause. " +
                "Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult TraceTagCauseLiveV4(
            [Description("softwarePath: PLC software path from GetProjectTree, e.g. '安全PLC'.")] string softwarePath,
            [Description("tag: symbol to trace (full path or member name; quotes/whitespace ignored).")] string tag,
            [Description("ip: CPU IP address, e.g. '192.168.0.32'. Required for s7. Must be empty for plcsimAdvanced.")] string ip = "",
            [Description("rack: S7 hardware rack (0 for S7-1200/1500). Ignored for plcsimAdvanced.")] int rack = 0,
            [Description("slot: S7 hardware slot (1 for S7-1200/1500). Ignored for plcsimAdvanced.")] int slot = 1,
            [Description("blockScope: optional regex to limit scanned code blocks by name. Empty scans all.")] string blockScope = "",
            [Description("expectModuleContains: optional S7 identity guard substring (e.g. '1211C'). Must be empty for plcsimAdvanced.")]
            string expectModuleContains = "",
            [Description("channel: s7 (default) reads by absolute address using ip. plcsimAdvanced reads by symbol using instanceName.")] string channel = "s7",
            [Description("instanceName: registered, powered-on PLCSIM Advanced instance. Required for plcsimAdvanced. Must be empty for s7.")]
            string instanceName = "")
            => RuntimeToolContract.Run("TraceTagCauseLive", true, true,
                () => TraceTagCauseLive(softwarePath, tag, ip, rack, slot, blockScope, expectModuleContains, channel, instanceName));

        public ResponseJsonReport TraceTagCauseLive(string softwarePath, string tag, string ip = "", int rack = 0, int slot = 1, string blockScope = "",
                string expectModuleContains = "", string channel = "s7", string instanceName = "")
        {
            try
            {
                var result = _session.TraceTagCauseLive(softwarePath, tag, ip, rack, slot, blockScope, expectModuleContains, channel, instanceName);
                result.Meta = ResponseMeta.Basic(DateTime.Now, result.Ok == true);
                return result;
            }
            catch (Exception ex) when (ex is not McpException and not RuntimeToolContract.InputFailureException)
            {
                throw new McpProtocolException($"TraceTagCauseLive failed: {ex.Message}{McpHints.Recovery(ex)}", ex, McpErrorCode.InternalError);
            }
        }

    }
}
