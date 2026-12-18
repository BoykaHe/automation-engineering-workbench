using System.ComponentModel;
using System.Linq;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    internal sealed partial class OfflineAnalysisTools
    {
        private const string BuildPlantModelDescription =
            "[L2][Simulation][OFFLINE] Build a PLCSIM Advanced scenario with a plant model from the component-library blocks called in a directory of " +
            "PLC exports. The library card of a block supplies the model of its actuator; the operands wired in the program supply the tags. Returns " +
            "scenario, ready for RunPlcSimAdvancedTestScenario(dryRun=true) or ManagePlcTestLibrary(action=save), and lists every call that was not " +
            "modelled with the reason. Only a PLC tag or a global DB member wired directly to a pin is used; parameters are not traced through blocks. " +
            "The model is the library author's simplification: a passed run proves nothing about the machine or a safety function. Steps come only " +
            "from the cards. More than 32 components or 64 tags are refused with the counts per calling block. Writes nothing and needs neither TIA " +
            "Portal nor PLCSIM Advanced.";

        [McpServerTool(Name = "BuildPlcPlantModel"), Description(BuildPlantModelDescription)]
        public CallToolResult BuildPlcPlantModelV4(
            [Description("Absolute directory with the block exports of one PLC (.xml, .s7dcl or .scl), read recursively. Include the global DBs, " +
                "instance DBs and PLC tag tables.")] string directory,
            [Description("Cycle time of the PLC in ms, 1..10000. The model advances by this time in every cycle.")] int cycleMs,
            [Description("Name of the PLCSIM Advanced instance to write into the scenario.")] string instance,
            [Description("Names of the calling blocks to model, for example one station FB. Omit to model every call.")] string[]? blocks = null)
            => OfflineContracts.Run("BuildPlcPlantModel", () => BuildPlcPlantModel(directory, cycleMs, instance, blocks));

        public ResponseMessage BuildPlcPlantModel(string directory, int cycleMs, string instance, string[]? blocks = null)
            => OfflineToolExecution.RunOfflineAnalysisTool("BuildPlcPlantModel", meta =>
            {
                meta["mayHaveWrittenFiles"] = false;
                var result = PlcPlantModelBuilder.Build(directory, cycleMs, instance, blocks, PlcLibraryContractAnalyzer.LoadEnabled());
                foreach (var field in result.ToList()) meta[field.Key] = field.Value?.DeepClone();
                meta["apiCallSuccess"] = true;
                var counts = result["counts"]!;
                return "Modelled " + counts["components"] + " component(s) from " + counts["libraryCalls"] + " library call(s); " + counts["notModelled"]
                    + " call(s) not modelled." + (result["scenario"] == null ? " There is nothing to simulate: see notModelled." : "");
            });
    }
}
