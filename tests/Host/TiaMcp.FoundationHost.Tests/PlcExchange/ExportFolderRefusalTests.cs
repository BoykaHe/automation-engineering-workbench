using System.Text.Json.Nodes;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Logic.V4;
using TiaMcp.McpSdk;
using Xunit;

namespace TiaMcp.FoundationHost.Tests.PlcExchange;

// The service may write where TIA Portal may not (#37). TIA's refusal has no type or code, so the rights of the folder decide.
public sealed class ExportFolderRefusalTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tia-export-folder-" + Guid.NewGuid().ToString("N"))).FullName;

    private static void Protect(string folder) => DataLocations.OverrideForTests.Value = DataLocations.Resolve(AppContext.BaseDirectory,
        Path.Combine(Path.GetTempPath(), "tia-export-data"), Path.GetTempPath(), Path.GetTempPath(),
        path => !path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));

    public void Dispose() { DataLocations.OverrideForTests.Value = null!; Directory.Delete(root, true); }

    [Theory]
    [InlineData("xml")]
    [InlineData("document")]
    [InlineData("documents")]
    public void An_export_that_TIA_cannot_write_is_refused_and_leaves_no_staging_folder(string route)
    {
        bool partial = false;
        void Export(string folder)
        {
            if (partial) File.WriteAllText(Path.Combine(folder, "export.xml"), "<Document>");
            throw new InvalidOperationException("Localized refusal.");
        }
        string output = Path.Combine(root, "Result");
        string? Run() => route switch
        {
            "xml" => PlcExportPublication.Publish(new FileInfo(output + ".xml"), file => Export(file.DirectoryName!)),
            "document" => Document(dry: false, Document(dry: true, "").PlanHash).Status,
            _ => Documents(dry: false, Documents(dry: true, "").PlanHash).Status
        };
        PlcDocumentExportResult Document(bool dry, string hash) => PlcDocumentExportPolicy.Run("21", "C:/Line.ap21", "PLC_1", "Main", output, "LAD",
            true, dry, hash, () => { }, (folder, _) => { Export(folder.FullName); return []; }, (_, _) => { });
        PlcBatchDocumentExportResult Documents(bool dry, string hash) => PlcBatchDocumentExportPolicy.Run("21", "C:/Line.ap21", "PLC_1", "", false, output, 8,
            dry, hash, [new() { Path = "Main", Language = "LAD", Consistent = true, Export = (folder, _) => { Export(folder.FullName); return []; } }],
            () => { }, (_, _) => { });

        Protect(root);
        var refusal = Assert.Throws<AdapterPreconditionException>(Run);
        Assert.Equal(AdapterPreconditionException.FolderNotWritableCondition, refusal.Condition);
        Assert.Contains(root, refusal.Message);
        Assert.Contains("Choose a folder", refusal.Message);
        Assert.Empty(Directory.GetFileSystemEntries(root));

        // A staged file is evidence: the export stays a failure and keeps its folder.
        partial = true;
        Assert.IsNotType<AdapterPreconditionException>(Record.Exception(Run));
        Assert.Single(Directory.GetFiles(root, "export.xml", SearchOption.AllDirectories));
        // Another failure in a folder that TIA can write stays a failure too.
        DataLocations.OverrideForTests.Value = null!;
        partial = false;
        Assert.IsNotType<AdapterPreconditionException>(Record.Exception(Run));
    }

    [Fact]
    public void The_refusal_reaches_the_client_as_ACCESS_DENIED_with_the_folder()
    {
        var refusal = AdapterPreconditionException.ExportFolderNotWritable(root);
        // A worker error, as ExportPlcBlocks or ExportPlcWatchTable raises it.
        var error = new WorkerOperationException(refusal.Message, -32603, "rejected-before-operation", new JsonObject {
            ["exceptionType"] = nameof(AdapterPreconditionException), ["condition"] = refusal.Condition, ["isArgument"] = false }.ToJsonString());
        var body = FoundationV4Result.Failure("21", "ExportPlcWatchTable", "call", true, true, null, error).Structured()!;
        Assert.Equal("ACCESS_DENIED", (string?)body["error"]!["code"]);
        Assert.Contains(root, (string?)body["error"]!["message"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]!["outcome"]);

        // The evidence of a step, as the alarm, supervision, OPC UA, HMI and project archive exports return it.
        var evidence = new Dictionary<string, object?> { ["mayHaveChanged"] = false, ["mayHaveWrittenFiles"] = true };
        ExportFolderRefusal.Record(refusal, evidence);
        var documented = HostBehavior.DocumentedRefusal(System.Text.Json.JsonSerializer.SerializeToNode(evidence)!.AsObject(), true, out bool unconfirmed)!;
        Assert.False(unconfirmed);
        Assert.Equal("ACCESS_DENIED", (string?)JsonNode.Parse(TiaMcp.Core.Protocol.V4.V4Json.Serialize(documented))!["code"]);
        Assert.Equal(refusal.Message, documented.Message);
    }
}
