using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        private static JsonObject AnalyzeStateMachines(IEnumerable<(string Path, string Id)> exports, string target, int offset, int limit)
        {
            var skipped = new JsonArray();
            var failures = new JsonArray();
            var page = new JsonArray();
            int rowCount = 0;
            bool truncated = false;
            foreach (var siblings in exports.GroupBy(f => Path.ChangeExtension(f.Id, null), StringComparer.OrdinalIgnoreCase))
            {
                foreach (var file in siblings.OrderByDescending(f => f.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(f => f.Path.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        if (ReadFile(file)) break;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(new JsonObject { ["file"] = file.Id, ["reason"] = ex.Message });
                    }
                }
            }
            return new JsonObject { ["action"] = "stateMachines", ["rowCount"] = rowCount, ["offset"] = offset, ["rows"] = page,
                ["hasMore"] = offset + (long)page.Count < rowCount, ["truncated"] = truncated, ["skipped"] = skipped, ["failures"] = failures,
                ["notCovered"] = new JsonArray("IF/ELSIF step chains",
                    "Writes from other blocks, IN_OUT/output parameters, HMI, OPC UA, PEEK/POKE or block moves can cause false noExit/noEntry results.",
                    "LAD/FBD/STL/GRAPH (GRAPH is the native sequence language)", "symbolic constant values not resolved",
                    "start value of the state variable not read; the lowest step is assumed to be the start",
                    "A computed state target (for example `#state := #state + 10`) can reach any state, so noEntry is not proof of a dead step "
                        + "when unresolvedTransitions > 0.") };

            bool ReadFile((string Path, string Id) file)
            {
                var block = OfflineAnalysisLogic.ParseFile(file.Path, null, readResources: file.Path.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase));
                bool xml = block.Format == "SimaticML";
                if (!xml && block.DeclarationLine == 0 && block.AdditionalDeclarationLine == 0)
                    throw new InvalidDataException("No block or type declaration found.");
                var networks = PlcSemanticHazardAnalyzer.SclNetworks(block, xml);
                if (xml && networks.Count == 0) return false;
                if (target.Length != 0 && !target.Equals(block.BlockName, StringComparison.OrdinalIgnoreCase)
                    && !target.Equals(Path.GetFileNameWithoutExtension(file.Path), StringComparison.OrdinalIgnoreCase)) return true;
                if (block.AdditionalDeclarationLine != 0)
                {
                    skipped.Add(new JsonObject { ["block"] = block.BlockName, ["file"] = file.Id, ["line"] = block.AdditionalDeclarationLine,
                        ["reason"] = "source declares more than one block; export one block per file" });
                    return true;
                }

                // Publish the file's page and counts together after every CASE in it has been read.
                var filePage = new List<JsonObject>();
                var fileSkipped = new List<JsonObject>();
                int nextCount = rowCount;
                bool fileTruncated = false;
                foreach (var row in PlcSemanticHazardAnalyzer.ExtractStateMachines(block, networks, file.Id, fileSkipped))
                {
                    if (nextCount++ >= offset && page.Count + filePage.Count < limit) filePage.Add(row);
                    fileTruncated |= (bool)row["truncated"]!;
                }
                foreach (var row in filePage) page.Add(row);
                foreach (var skip in fileSkipped) skipped.Add(skip);
                rowCount = nextCount;
                truncated |= fileTruncated;
                return true;
            }
        }
    }
}
