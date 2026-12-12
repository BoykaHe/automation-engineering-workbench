using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    internal static class PlcProgramImport
    {
        internal static string ClassifyPlcXml(string file, out string subKind, out string objectName)
        {
            var fallbackName = Path.GetFileNameWithoutExtension(file);
            try
            {
                return ClassifyPlcXml(TiaMcp.Adapters.Contracts.SafeXml.Load(file), fallbackName, out subKind, out objectName);
            }
            catch
            {
                /* swallow(parse-fallback): Unreadable XML remains unknown to the batch import. */
                subKind = "";
                objectName = fallbackName;
                return "unknown";
            }
        }

        internal static string ClassifyPlcXml(XDocument doc, string fallbackName, out string subKind, out string objectName)
        {
            var obj = doc.Root?.Elements().FirstOrDefault(e =>
                e.Name.LocalName.StartsWith("SW.Types.", StringComparison.OrdinalIgnoreCase) ||
                e.Name.LocalName.StartsWith("SW.Tags.", StringComparison.OrdinalIgnoreCase) ||
                e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.OrdinalIgnoreCase) ||
                e.Name.LocalName.StartsWith("SW.TechnologicalObjects.", StringComparison.OrdinalIgnoreCase));
            subKind = obj?.Name.LocalName ?? "";
            var name = obj?.Element("AttributeList")?.Element("Name")?.Value;
            objectName = string.IsNullOrWhiteSpace(name) ? fallbackName : name!.Trim();
            if (subKind.StartsWith("SW.Types.", StringComparison.OrdinalIgnoreCase)) return "type";
            if (string.Equals(subKind, "SW.Tags.PlcTagTable", StringComparison.OrdinalIgnoreCase)) return "tagtable";
            if (subKind.StartsWith("SW.Blocks.", StringComparison.OrdinalIgnoreCase)) return "block";
            if (subKind.StartsWith("SW.TechnologicalObjects.", StringComparison.OrdinalIgnoreCase)) return "technology";
            return "unknown";
        }

        internal static ResponsePlcProgramImport BuildPlcProgramImportResponse(
            string sourceDir,
            bool dryRun,
            List<string> discoveredTypes,
            List<string> discoveredTagTables,
            List<string> discoveredTechnologyObjects,
            List<string> discoveredBlocks,
            List<string> importedTypes,
            List<string> importedTagTables,
            List<string> importedTechnologyObjects,
            List<string> importedBlocks,
            List<ImportFailure> failed,
            ResponseCompile? compile)
        {
            var compileOk = compile == null || (compile.Meta?["success"]?.GetValue<bool>() ?? false);
            var success = failed.Count == 0 && compileOk;
            return new ResponsePlcProgramImport
            {
                Message = dryRun
                    ? $"PLC program dry-run from '{sourceDir}': types={discoveredTypes.Count}, tagTables={discoveredTagTables.Count}, technologyObjects={discoveredTechnologyObjects.Count}, blocks={discoveredBlocks.Count}, failed={failed.Count}"
                    : $"PLC program import from '{sourceDir}': types={importedTypes.Count}, tagTables={importedTagTables.Count}, technologyObjects={importedTechnologyObjects.Count}, blocks={importedBlocks.Count}, failed={failed.Count}, compileState={compile?.State ?? "-"}",
                DryRun = dryRun,
                DiscoveredTypes = discoveredTypes,
                DiscoveredTagTables = discoveredTagTables,
                DiscoveredTechnologyObjects = discoveredTechnologyObjects,
                DiscoveredBlocks = discoveredBlocks,
                ImportedTypes = importedTypes,
                ImportedTagTables = importedTagTables,
                ImportedTechnologyObjects = importedTechnologyObjects,
                ImportedBlocks = importedBlocks,
                Failed = failed,
                Compile = compile,
                Meta = ResponseMeta.Basic(DateTime.Now, success, ("importOrdering", ImportSelectionPolicy.OrderingDescription), ("dependencyResolution", false))
            };
        }
    }
}
