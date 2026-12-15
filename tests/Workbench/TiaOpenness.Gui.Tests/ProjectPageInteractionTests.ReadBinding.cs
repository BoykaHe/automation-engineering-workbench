using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

public sealed partial class ProjectPageInteractionTests
{
    private const string OtherProject = @"D:\Fixture\Other.ap21";

    // Two pages or rows of everything the project page reads in a loop.
    private static DocumentSession ReadLoopSession(Action<DocumentSession, string, IReadOnlyDictionary<string, object?>> during)
    {
        var session = new DocumentSession((tool, args) => tool switch
        {
            "GetProjectTree" => """{"value":"PlcSoftware: PLC [softwarePath=Line/PLC]\nHmiSoftware: Panel [softwarePath=Line/Panel]"}""",
            "ListPlcBlocks" => new JsonObject { ["items"] = new JsonArray(new JsonObject { ["name"] = args.ContainsKey("cursor") ? "Second" : "First",
                ["typeName"] = "FC" }) }.ToJsonString(),
            "GetPlcBlockInfo" => new JsonObject { ["name"] = (string?)args["blockPath"], ["typeName"] = "FC" }.ToJsonString(),
            "ListPlcTagTables" => """{"items":["Inputs","Outputs"]}""",
            "ListPlcTags" => """{"items":[{"path":"Inputs/Start","name":"Start","dataType":"Bool","value":"%I0.0"}]}""",
            "ListPlcSoftwareUnits" when Equals(args["offset"], 0) => """{"evidence":{"records":[{"name":"Motion"}],"nextOffset":1}}""",
            "ListPlcSoftwareUnits" => """{"evidence":{"records":[{"name":"Fan"}],"nextOffset":null}}""",
            "ListHmiScreens" => """{"items":["Overview"]}""",
            "ListHmiTags" => """{"items":["Start"]}""",
            "GetUnifiedAlarmCommon" => """{"evidence":{"expectedCount":17}}""",
            "OpenProject" => "{}",
            _ => throw new InvalidOperationException(tool),
        });
        session.Paging = (tool, data) =>
        {
            if (tool != "ListPlcBlocks") return null;
            bool first = (string?)data["items"]![0]!["name"] == "First";
            return new JsonObject { ["mode"] = "cursor", ["offset"] = null, ["limit"] = 100, ["nextOffset"] = null,
                ["cursor"] = first ? null : "next-page", ["nextCursor"] = first ? "next-page" : null, ["total"] = 2, ["complete"] = !first };
        };
        session.BeforeResponse = (tool, args, _) => { during(session, tool, args); return Task.CompletedTask; };
        return session;
    }

    private static Task ReadLoop(McpProjectClient client, string loop) => loop switch
    {
        "blocks" => client.ListBlocksAsync("Line/PLC"),
        "tags" => client.ListPlcTagsAsync("Line/PLC", "", includeUnits: true),
        "units" => client.ListUnitsAsync("Line/PLC"),
        "hmi" => client.HmiCountsAsync(new() { Id = "Line/Panel", TypeName = "WinCC Unified", Category = "Hmi" }),
        _ => client.InspectAsync("Line/PLC", null),
    };

    // Another client binds another project, or the same file in a reopened TIA process, while one call of the loop runs.
    [Theory]
    [InlineData("blocks", "ListPlcBlocks", 1, 1, false)]
    [InlineData("blocks", "ListPlcBlocks", 2, 2, true)]
    [InlineData("tags", "ListPlcTagTables", 1, 1, false)]
    [InlineData("tags", "ListPlcTags", 1, 2, false)]
    [InlineData("tags", "ListPlcTags", 2, 3, true)]
    [InlineData("units", "ListPlcSoftwareUnits", 1, 1, false)]
    [InlineData("units", "ListPlcSoftwareUnits", 2, 2, true)]
    [InlineData("hmi", "ListHmiTags", 1, 1, false)]
    [InlineData("hmi", "GetUnifiedAlarmCommon", 1, 2, true)]
    [InlineData("inspect", "GetPlcBlockInfo", 1, 3, false)]
    public async Task A_project_switch_stops_every_read_loop(string loop, string tool, int occurrence, int calls, bool sameFile)
    {
        int seen = 0;
        var session = ReadLoopSession((session, name, _) =>
        {
            if (name != tool || ++seen != occurrence) return;
            if (sameFile) session.ProcessId = 5150;
            else session.BoundFile = OtherProject;
        });
        using var client = new McpProjectClient(session);
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => ReadLoop(client, loop));
        Assert.Equal(Loc.Current["Project.ReadBindingChanged"], error.Message);
        Assert.Equal(calls, session.Calls.Count);

        // Read again on the new binding: complete, and an epoch notice of the same project does not stop it.
        session.BeforeResponse = (_, _, _) => { session.Epoch++; return Task.CompletedTask; };
        await ReadLoop(client, loop);
    }

    // The host answered this client's open before its binding notice: the notice lands between two pages and names the opened project.
    [Fact]
    public async Task The_notice_of_our_own_open_does_not_stop_the_read_but_a_later_switch_does()
    {
        string? notice = OtherProject;
        var session = ReadLoopSession((session, tool, args) =>
        {
            if (tool != "ListPlcBlocks" || args.ContainsKey("cursor") || notice == null) return;
            session.BoundFile = notice;
            session.Epoch++;
        });
        using var client = new McpProjectClient(session) { ProcessId = session.ProcessId };
        await client.OpenProjectAsync(OtherProject);
        Assert.Equal(new[] { "First", "Second" }, (await client.ListBlocksAsync("Line/PLC")).Select(block => block.Name));

        notice = DocumentSession.Project;
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => client.ListBlocksAsync("Line/PLC"));
        Assert.Equal(Loc.Current["Project.ReadBindingChanged"], error.Message);
    }

    // Before our own notice the previous project gets another epoch: still the previous project, and the notice is still ours.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_epoch_of_the_previous_project_does_not_end_the_wait_for_our_notice(bool duringTheOpen)
    {
        string? notice = OtherProject;
        var session = ReadLoopSession((session, tool, args) =>
        {
            if (tool == "OpenProject" && duringTheOpen) session.Epoch++;
            if (tool == "ListPlcBlocks" && !args.ContainsKey("cursor") && notice != null) { session.BoundFile = notice; session.Epoch++; }
        });
        using var client = new McpProjectClient(session) { ProcessId = session.ProcessId };
        await client.OpenProjectAsync(OtherProject);
        if (!duringTheOpen) session.Epoch++;
        Assert.Equal(2, (await client.ListBlocksAsync("Line/PLC")).Count);

        notice = DocumentSession.Project;
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => client.ListBlocksAsync("Line/PLC"));
        Assert.Equal(Loc.Current["Project.ReadBindingChanged"], error.Message);
    }

    // The client's own process number may be unset or left over from another TIA process; the bound project is bound all the same.
    [Theory]
    [InlineData(0)]
    [InlineData(5150)]
    public async Task Reopening_the_bound_project_keeps_its_reads_checked(int process)
    {
        var session = ReadLoopSession((session, tool, _) => { if (tool == "ListPlcBlocks") session.BoundFile = OtherProject; });
        using var client = new McpProjectClient(session) { ProcessId = process };
        await client.OpenProjectAsync(DocumentSession.Project.Replace('\\', '/').ToUpperInvariant());
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => client.ListBlocksAsync("Line/PLC"));
        Assert.Equal(Loc.Current["Project.ReadBindingChanged"], error.Message);
    }

    // ADR 0060 D3: a V21 project in TIA Portal V21.1 can be read; the page says why it offers no change, compile or save.
    [Theory]
    [InlineData("21.1", @"D:\Fixture\Line.ap21", true)]
    [InlineData("21.1", @"D:\Fixture\Line.ap21_1", false)]
    [InlineData("21", @"D:\Fixture\Line.ap21", false)]
    public void An_older_file_version_disables_saving_and_says_why(string release, string file, bool older) => wpf.Run(() =>
    {
        var session = new DocumentSession((_, _) => """{"items":[]}""") { Release = release, BoundFile = file };
        var model = new MainViewModel(new McpProjectClient(session), new FakeDialogService());
        var window = new MainWindow(model, false);
        try
        {
            window.Navigate("Engineering");
            WpfContext.ShowWindow(window);
            var applied = model.Session.ApplySharedStateAsync(session.State);
            WpfContext.Drain();
            Assert.True(applied.IsCompletedSuccessfully);
            model.Engineering.SelectedDevice = new() { Id = "Line/PLC", Name = "PLC", Category = "Plc" };
            WpfContext.Drain();
            Assert.Equal(!older, model.Engineering.Save.CanExecute(null));
            Assert.Equal(!older, model.Engineering.Compile.CanExecute(null));
            Assert.Equal(!older, model.Engineering.Import.CanExecute(null));
            Assert.Equal(older, window.OperationsContent.OlderProjectBanner.IsVisible);
            Assert.Equal(older ? Loc.Current.T("Project.OlderVersion", "V21", "V21.1") : "", window.OperationsContent.OlderProjectText.Text);
        }
        finally { window.Close(); }
    });

    // The workspaces and their status are two reads, and the compare may run much later than the list.
    [Theory]
    [InlineData("ListVersionControlWorkspaces", false)]
    [InlineData("GetVersionControlStatus", false)]
    [InlineData("GetVersionControlStatus", true)]
    [InlineData("", true)]
    public void Version_control_shows_no_status_of_the_project_switched_to(string tool, bool deferred) => wpf.Run(() =>
    {
        bool switching = !deferred;
        var session = new DocumentSession((name, _) => name == "ListVersionControlWorkspaces"
            ? """{"evidence":{"workspaces":[{"name":"git","rootPath":"D:\\workspace"}]}}"""
            : """{"evidence":{"total":1,"differing":1,"objects":[{"name":"Main","compareState":"Unequal"}]}}""");
        session.BeforeResponse = (name, _, _) => { if (switching && name == tool) session.BoundFile = OtherProject; return Task.CompletedTask; };
        using var activity = new WorkbenchActivity();
        using var model = new VersionControlViewModel(new McpVersionControlClient(new McpProjectClient(session)), new FakeDialogService(), activity,
            () => null);
        WpfContext.Complete(model.RefreshWorkspaceAsync(requested: false, compare: !deferred));
        if (deferred)
        {
            Assert.Single(model.Workspaces);
            if (tool.Length == 0) session.BoundFile = OtherProject;
            switching = true;
            WpfContext.Complete(model.EnsureStatusAsync());
        }
        Assert.Equal(Loc.Current["Project.ReadBindingChanged"], activity.Status);
        Assert.Empty(model.VcStatusItems);
        Assert.False(model.HasStatus);
        Assert.Equal(tool == "ListVersionControlWorkspaces" ? 0 : 1, model.Workspaces.Count);
        Assert.Equal(tool == "GetVersionControlStatus" ? 2 : 1, session.Calls.Count);

        // A refresh reads both from the project bound now.
        switching = false;
        WpfContext.Complete(model.VcRefreshAsync());
        Assert.True(model.HasStatus);
    });

    [Theory]
    [InlineData("GetProjectTree", "Plc")]
    [InlineData("ListPlcBlocks", "Plc")]
    [InlineData("ListPlcSoftwareUnits", "Plc")]
    [InlineData("ListHmiScreens", "Hmi")]
    public void The_project_page_shows_no_parts_of_the_project_switched_to(string tool, string category) => wpf.Run(() =>
    {
        bool switching = false;
        var session = ReadLoopSession((session, name, _) => { if (switching && name == tool) session.BoundFile = OtherProject; });
        using var activity = new WorkbenchActivity();
        using var model = new EngineeringViewModel(new McpProjectClient(session), new FakeDialogService(), activity);
        switching = true;
        if (tool == "GetProjectTree")
        {
            var error = Assert.ThrowsAny<InvalidOperationException>(() => WpfContext.Complete(model.LoadDevicesAsync("Line")));
            Assert.Equal(Loc.Current["Project.ReadBindingChanged"], error.Message);
            Assert.Empty(model.Devices);
            Assert.Equal(tool, Assert.Single(session.Calls).Tool);
            return;
        }
        model.SelectedDevice = new DeviceInfo { Id = category == "Plc" ? "Line/PLC" : "Line/Panel", Name = "Device", Category = category,
            TypeName = category == "Plc" ? "" : "WinCC Unified" };
        WpfContext.Drain();
        Assert.False(activity.Busy);
        Assert.Equal(Loc.Current["Project.ReadBindingChanged"], activity.Status);
        Assert.Equal(tool, session.Calls.Last().Tool);
        // Blocks read whole before the switch stay; nothing read during or after it is shown.
        Assert.Equal(tool == "ListPlcSoftwareUnits" ? new[] { "First", "Second" } : [], model.Blocks.Select(row => row.Name));
        Assert.Empty(model.Screens);
        Assert.Null(model.HmiTags);
    });

    // The interfaces of the called blocks and the tags complete one diagram, so they belong to the load of its block.
    [Fact]
    public void A_diagram_is_not_completed_with_another_projects_interfaces() => wpf.Run(() =>
    {
        const string listing = "── 程序段 1  [LAD]\n   当 [\"Enable\"] 时: CALL \"FB_User\"[\"DB_User\"](Command=\"Run\")";
        DocumentSession? session = null;
        session = new DocumentSession((tool, _) =>
        {
            if (tool == "DescribePlcBlockLogic") return new JsonObject { ["readable"] = listing }.ToJsonString();
            if (tool == "RenderPlcBlockDocument")
            {
                session!.BoundFile = OtherProject;
                return """{"evidence":{"markdown":"| Section | Name | Datatype |\n|---|---|---|\n| Input | `Command` | Bool |\n"}}""";
            }
            return """{"items":[]}""";
        });
        using var activity = new WorkbenchActivity();
        using var model = new EngineeringViewModel(new McpProjectClient(session), new FakeDialogService(), activity);
        model.SelectedDevice = new() { Category = "Plc", Name = "PLC", Id = "Line/PLC" };
        WpfContext.Drain();
        model.Blocks.Add(new BlockRow(new() { Name = "FB_User", Path = "FB_User", Kind = BlockKind.FB, IsConsistent = true }));
        model.FocusedBlock = new BlockRow(new() { Name = "Main", Path = "Main", ProgrammingLanguage = "LAD", IsConsistent = true });
        session.Calls.Clear();
        WpfContext.Complete(model.ReadFocusedBlockAsync());
        Assert.Equal(new[] { "DescribePlcBlockLogic", "RenderPlcBlockDocument" }, session.Calls.Select(call => call.Tool));
        Assert.True(model.SourceFailed);
        Assert.Equal(Loc.Current["Project.ReadBindingChanged"], model.SourceStatus);
        Assert.Empty(model.Networks);
    });
}
