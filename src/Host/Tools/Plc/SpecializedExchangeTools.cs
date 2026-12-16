using System;
using ModelContextProtocol.Protocol;
using TiaMcp.Logic.V4.Domain;
using System.ComponentModel;
using ModelContextProtocol.Server;
using TiaMcp.ToolPipeline.Siemens.Services;
namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class SpecializedExchangeTools
    {
        private readonly SpecializedExchangeService _specializedExchange;

        public SpecializedExchangeTools(SpecializedExchangeService specializedExchange) => _specializedExchange = specializedExchange;

        [McpServerTool(Name="ExchangePlcSupervisions"),
                Description("[L2][PLC-Software][WRITE] ProDiag XLSX export/import/importSettings, explicit native options and diagnostic state. Import " +
                "requires offline PLC; output is new and hashed. Default preview; no save/compile/download. Native behaviorPolicy=current; " +
                "real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ExchangePlcSupervisions(
            string softwarePath,
            [Description("action: the operation to perform - export | import | importSettings.")] string action,
            [Description("filePath: absolute XLSX file for native ProDiag supervision exchange; new output or existing import file.")] string filePath,
            [Description("import and importSettings only: None (default) | Override.")] string importOptions="None",
            bool dryRun=true)
            => OptionalPackageContract
                .Run("ExchangePlcSupervisions", !dryRun, () => _specializedExchange.ExchangePlcSupervisions(softwarePath,action,filePath,importOptions,dryRun));
    }
}
