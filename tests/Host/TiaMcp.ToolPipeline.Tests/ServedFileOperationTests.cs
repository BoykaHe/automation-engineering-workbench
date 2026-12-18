using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Tests.Shared;
using TiaMcp.Logic.Exchange;
using TiaMcp.Logic.Generation;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.ToolPipeline.ModelContextProtocol;

namespace TiaMcp.ToolPipeline.Tests;

public sealed class ServedFileOperationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("served-file-operations-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    [Theory, InlineData("14sp1"), InlineData("15.1"), InlineData("16"), InlineData("17")]
    [InlineData("18"), InlineData("19"), InlineData("20"), InlineData("21")]
    public void Published_artifact_cleanup_previews_only_the_named_staging_directory(string release)
    {
        string artifact = Directory.CreateDirectory(Path.Combine(root, "artifacts", "staging", "gen-" + new string('a', 64))).FullName;
        var store = new GenerationArtifacts(root);
        var requests = new ServedToolOperations(release).For("ManageGenerationArtifacts").ToArray();
        Assert.NotEmpty(requests);
        foreach (var (_, usage) in requests)
        {
            var args = usage["example"]!["request"]!["params"]!["arguments"]!;
            Assert.True((bool?)args["dryRun"]);
            var result = store.Manage((string)args["action"]!, (string?)args["artifactId"] ?? "", true, (string?)args["expectedPlanHash"] ?? "");
            Assert.False((bool?)result["executed"]);
            Assert.True(Directory.Exists(artifact));
        }
    }

    [Theory, InlineData("17"), InlineData("18"), InlineData("19"), InlineData("20"), InlineData("21")]
    public void Published_cwc_inspection_and_build_previews_validate_a_control_package(string release)
    {
        Directory.CreateDirectory(Path.Combine(root, "control"));
        File.WriteAllText(Path.Combine(root, "control", "index.html"), "<html><body>Control</body></html>");
        File.WriteAllText(Path.Combine(root, "manifest.json"), """
            {"mver":"1.2.0","control":{"identity":{"name":"Test","displayname":"Test","version":"1.0","type":"guid://551BF148-2F0D-4293-8E10-C9C3A1A6A073"}}}
            """);
        var requests = new ServedToolOperations(release).For("ManageUnifiedCwcPackage").ToArray();
        Assert.NotEmpty(requests);
        foreach (var (_, usage) in requests)
        {
            var args = usage["example"]!["request"]!["params"]!["arguments"]!;
            Assert.True(Path.IsPathFullyQualified((string)args["sourceDirectory"]!));
            Assert.True((bool?)args["dryRun"]);
            var result = UnifiedCwcPackage.Run(root, (string)args["action"]!, (string?)args["exportFile"] ?? "", true,
                (string?)args["expectedPackageHash"] ?? "");
            Assert.False((bool?)result["written"]);
        }
    }

    [Theory, InlineData("14sp1"), InlineData("15.1"), InlineData("16"), InlineData("17")]
    [InlineData("18"), InlineData("19"), InlineData("20"), InlineData("21")]
    public void Published_table_conversions_accept_the_corresponding_xml_and_workbooks(string release)
    {
        // The tool reads the host release, so the examples of each release run under that release.
        using var selected = HardwareContract.UseRelease(release);
        string fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "TableExchange");
        File.Copy(Path.Combine(fixtures, "tags-v21.xml"), Path.Combine(root, "Tags.xml"));
        File.Copy(Path.Combine(fixtures, "db-v21.xml"), Path.Combine(root, "DB_HMI_Interface.xml"));
        // The dataBlockLayout example names the UDT export directory; it holds the MotorType UDT the DB uses.
        Directory.CreateDirectory(Path.Combine(root, "exports"));
        File.Copy(Path.Combine(fixtures, "udt-motortype.xml"), Path.Combine(root, "exports", "MotorType.xml"));
        Directory.CreateDirectory(Path.Combine(root, "PLC_1"));
        File.Copy(Path.Combine(fixtures, "udt-motortype.xml"), Path.Combine(root, "PLC_1", "MotorType.xml"));
        var tools = new TiaMcp.ToolPipeline.ModelContextProtocol.PlcOfflineTools();
        var requests = new ServedToolOperations(release).For("ConvertEngineeringTable").ToArray();
        Assert.NotEmpty(requests);
        string Input(string path)
        {
            if (path == "") return "";
            Assert.True(Path.IsPathFullyQualified(path));
            return Path.Combine(root, Path.GetFileName(path));
        }
        // Materialize the three matching workbook fixtures through the same writer before checking any previews.
        foreach (var (_, usage) in requests.Where(row => row.Operation is "toTable" or "dbToTable" or "rowsToTable"))
            Convert(usage, fixture: true);
        // The comment table gets one new comment, because fromTable refuses a table without changes.
        foreach (var (_, usage) in requests.Where(row => row.Operation == "commentsToTable")) Convert(usage, fixture: true);
        string comments = Path.Combine(root, "PLC_1-comments.xlsx");
        var table = TableFile.ReadXlsx(File.ReadAllBytes(comments), "PlcComments");
        table.Rows.First(row => row[2] == "Member")[Array.IndexOf(table.Columns, "Comment[zh-CN]")] = "电机转速";
        File.WriteAllBytes(comments, TableFile.WriteXlsx(table, "PlcComments"));
        // The alarm table gets one marked signal. Its examples are served only on the releases with WinCC Unified.
        File.Copy(Path.Combine(fixtures, "tags-v21.xml"), Path.Combine(root, "PLC_1", "Tags.xml"));
        var alarmRequests = requests.Where(row => row.Operation is "alarmsToTable" or "alarmsFromTable").ToArray();
        Assert.Equal(release is "19" or "20" or "21" ? 2 : 0, alarmRequests.Length);
        foreach (var (_, usage) in alarmRequests.Where(row => row.Operation == "alarmsToTable"))
        {
            Convert(usage, fixture: true);
            string alarms = Path.Combine(root, "PLC_1-alarms.xlsx");
            table = TableFile.ReadXlsx(File.ReadAllBytes(alarms), HmiAlarmExchange.Sheet);
            foreach (var (column, value) in new[] { ("Create", "x"), ("TriggerTag", "HMI_Motor"), ("AlarmClass", "Errors") })
                table.Rows[0][Array.IndexOf(table.Columns, column)] = value;
            File.WriteAllBytes(alarms, TableFile.WriteXlsx(table, HmiAlarmExchange.Sheet));
        }
        foreach (var (_, usage) in requests) Convert(usage, fixture: false);

        void Convert(JsonObject usage, bool fixture)
        {
            var args = usage["example"]!["request"]!["params"]!["arguments"]!;
            string Text(string field) => (string?)args[field] ?? "";
            Assert.True((bool?)args["dryRun"]);
            var output = Input(Text("exportFile"));
            if (!fixture && output != "") output = Path.Combine(root, "preview-" + Path.GetFileName(output));
            var result = tools.ConvertEngineeringTable(Text("kind"), Text("direction"), Input(Text("inputPath")), Input(Text("templatePath")),
                args["rows"]?.Deserialize<JsonElement[]>(), args["columns"]?.Deserialize<string[]>(), (string?)args["format"] ?? "xlsx",
                output, (int?)args["offset"] ?? 0, (int?)args["limit"] ?? 50, dryRun: !fixture);
            Assert.True((bool?)result.Meta!["operationSuccess"], result.Message);
        }
    }
}
