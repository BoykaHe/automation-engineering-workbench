using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.PlcWorker;
using Xunit;

public sealed class OlderProjectRulesTests
{
    [Theory]
    [InlineData("21.1", @"C:\P\Line1.ap21", "21")]
    [InlineData("21.1", @"C:\P\Line1.ALS21", "21")]
    [InlineData("21.1", @"C:\P\Line1.ap21_1", null)]
    [InlineData("21.1", @"C:\P\Line1.ap20", null)]
    [InlineData("21.1", @"C:\P\Line1.zap21", null)]
    [InlineData("21", @"C:\P\Line1.ap21", null)]
    [InlineData("21", @"C:\P\Line1.ap21_1", null)]
    [InlineData("21.1", null, null)]
    public void Only_an_earlier_file_version_of_the_same_major_is_older(string release, string? file, string? older)
        => Assert.Equal(older, OlderProjectRules.Older(release, file)?.Key);

    [Fact]
    public void Every_release_binds_its_own_files_and_only_V21_1_also_those_of_V21()
    {
        foreach (var own in TiaRelease.All)
            foreach (var other in TiaRelease.All)
            {
                string file = @"C:\P\Line1.ap" + other.ProjectSuffix;
                bool bind = own == other || own.Key == "21.1" && other.Key == "21";
                Assert.Equal(bind, Record.Exception(() => PlcLifecyclePolicy.IsOpenSessionFile(own.Key, file)) == null);
                Assert.Equal(own == other, Record.Exception(() => PlcLifecyclePolicy.IsSessionFile(own.Key, file)) == null);
            }
        Assert.True(PlcLifecyclePolicy.IsOpenSessionFile("21.1", "Line1.als21"));
        string refusal = Assert.Throws<AdapterPreconditionException>(() => PlcLifecyclePolicy.IsSessionFile("21.1", "Line1.ap21")).Message;
        Assert.Contains("AttachOpenProject", refusal);
        Assert.DoesNotContain("AttachOpenProject",
            Assert.Throws<AdapterPreconditionException>(() => PlcLifecyclePolicy.IsSessionFile("20", "Line1.ap21")).Message);
    }

    // Every operation the V21.1 worker registers, applied without a preview: the list is what may run while a V21 project is bound.
    [Fact]
    public void An_applied_worker_operation_runs_only_when_it_leaves_the_project_alone()
    {
        var names = WorkerOperations.FacadesFor("21.1").SelectMany(row => row.Names.Select(name => row.Prefix.Length == 0 ? name : row.Prefix + "." + name));
        string[] allowed = names.Where(name => OlderProjectRules.WorkerAllows(name, WorkerOperations.IsReadOnly(name), "", "", false)
            && !WorkerOperations.IsReadOnly(name)).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(Expected, allowed);
    }

    private static readonly string[] Expected =
    {
        "Attach", "BindProject", "CloseProject", "CreateProject", "Disconnect", "ExportAsDocuments", "ExportBlock", "ExportBlocks",
        "ExportBlocksAsDocuments", "ExportPlcWatchTable", "ExportTagTable", "ExportTagTables", "ExportTechnologyObject", "ExportType",
        "ExportTypes", "OpenProject", "ReleaseClosedProject", "engineering-services.DisposeEngineeringTransaction",
        "hardware-devices.HardwareReadCommunicationConnections", "project-lifecycle.ConnectIsolatedPortal",
        "project-lifecycle.EnsureOpennessUserGroup"
    };

    [Theory]
    [InlineData("plc-documents.ExecutePlcB5", "ExportPlcTagTable", "", true)]
    [InlineData("plc-documents.ExecutePlcB5", "ManagePlcDocuments", "export", true)]
    [InlineData("plc-documents.ExecutePlcB5", "ManagePlcDocuments", "import", false)]
    [InlineData("plc-software.ExecutePlcOrganisation", "GeneratePlcSourceFromBlocks", "", true)]
    [InlineData("plc-software.ExecutePlcOrganisation", "ListPlcSystemGroups", "", true)]
    [InlineData("plc-software.ExecutePlcOrganisation", "DeletePlcBlock", "", false)]
    [InlineData("plc-online.ExecuteOnline", "DownloadPlc", "", false)]
    [InlineData("plc-online.ExecuteOnline", "ConnectOnlinePlc", "", false)]
    [InlineData("version-control.ExecuteVersionControl", "SynchronizeVersionControlWorkspace", "export", false)]
    [InlineData("project-lifecycle.ExecuteMultiuserSession", "", "readLockState", true)]
    [InlineData("project-lifecycle.ExecuteMultiuserSession", "", "commit", false)]
    [InlineData("future-module.ExecuteSomething", "SomethingNew", "", false)]
    public void Mixed_operations_are_decided_by_operation_and_action(string name, string operation, string action, bool allowed)
    {
        Assert.Equal(allowed, OlderProjectRules.WorkerAllows(name, false, operation, action, false));
        Assert.True(OlderProjectRules.WorkerAllows(name, true, operation, action, false));
    }

    [Theory]
    [InlineData("SaveProject")]
    [InlineData("project-lifecycle.ArchiveSaveProjectCopy")]
    [InlineData("project-lifecycle.ArchiveSavedProject")]
    [InlineData("engineering-services.BeginEngineeringTransaction")]
    [InlineData("engineering-services.CommitEngineeringTransaction")]
    public void Saving_operations_are_refused_also_as_a_preview(string name) => Assert.False(OlderProjectRules.WorkerAllows(name, true, "", "", true));
}
