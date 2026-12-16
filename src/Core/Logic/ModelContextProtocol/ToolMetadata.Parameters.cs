using System;
using System.Collections.Generic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static partial class ToolMetadata
    {
        // One file per domain of the tool's classification; a key listed twice fails at startup.
        private static readonly Dictionary<string, ParameterHint> Parameters = Merge(
            DiagnosticsParameters(), HardwareParameters(), HmiParameters(), HmiUnifiedParameters(), LibraryParameters(),
            OnlineParameters(), PlcObjectsParameters(), PlcSoftwareParameters(), ProjectParameters(), SafetyParameters());

        private static Dictionary<string, ParameterHint> Merge(params Dictionary<string, ParameterHint>[] domains)
        {
            var merged = new Dictionary<string, ParameterHint>(StringComparer.Ordinal);
            foreach (var domain in domains)
                foreach (var row in domain) merged.Add(row.Key, row.Value);
            return merged;
        }
    }
}
