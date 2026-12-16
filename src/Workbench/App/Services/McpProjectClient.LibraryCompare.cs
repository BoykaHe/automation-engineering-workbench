using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace TiaOpenness.Gui.Services;

/// <summary>The block that is compared with a library block: an exported file, or a block of the open project.</summary>
public sealed record LibraryCompareSource(string File, string Plc = "", string BlockPath = "");

public sealed partial class McpProjectClient
{
    private const string CompareTool = "ComparePlcBlockWithLibrary";

    internal bool CanCompareWithLibrary => Session.SessionKey != null && Session.ToolSchema(CompareTool) != null;

    /// <summary>Compares with the card of an enabled library; the service exports a project block to a temporary folder of its own.</summary>
    internal Task<JsonObject> CompareWithLibraryAsync(string reference, LibraryCompareSource source, int offset, int limit)
    {
        var arguments = new Dictionary<string, object?> { ["libraryBlock"] = reference, ["guidelineProfile"] = "plc-core",
            ["offset"] = offset, ["limit"] = limit };
        if (source.File.Length != 0) arguments["filePath"] = source.File;
        else
        {
            arguments["softwarePath"] = source.Plc;
            arguments["blockPath"] = source.BlockPath;
        }
        return Read(CompareTool, arguments, CancellationToken.None);
    }
}
