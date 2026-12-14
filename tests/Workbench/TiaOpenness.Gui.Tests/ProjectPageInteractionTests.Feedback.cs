using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaOpenness.Gui.Services;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using TiaMcp.Core.Protocol.Locations;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

public sealed partial class ProjectPageInteractionTests
{
    [Fact]
    public void Cancelling_a_source_read_releases_the_busy_card_and_the_same_block_can_be_read_again()
    {
        wpf.Run(() =>
        {
            var pending = new TaskCompletionSource<string>();
            FakeProjectClient client = null!;
            var model = ProjectPageTestSupport.Model(configure: fake => { client = fake; fake.LogicHandler = (_, _) => pending.Task; });
            var window = new MainWindow(model, false);
            try
            {
                window.Navigate("Engineering");
                WpfContext.ShowWindow(window);
                var editor = model.Engineering;
                window.BlocksContent.LocateControlBlock(editor.Blocks.First(row => row.Language == "SCL"));
                var read = editor.ReadFocusedBlockAsync();
                WpfContext.Drain();
                Assert.True(window.BusyCard.IsVisible && window.CancelProjectRead.IsVisible);
                Assert.Equal(editor.SourcePath, editor.ReadPath);
                UnifiedDesktopTests.ClickControl(window.CancelProjectRead);
                WpfContext.Complete(read);
                Assert.False(model.Busy);
                Assert.False(editor.SourceFailed);
                Assert.Empty(editor.SourceLines);
                Assert.Equal(Loc.Current["Session.CancelledRead"], editor.SourceStatus);
                const string source = "// retry\nRETURN;\r\n";
                client.LogicHandler = (_, _) => Task.FromResult(source);
                WpfContext.Complete(editor.ReadFocusedBlockAsync());
                string? copied = null;
                window.BlocksContent.CopyText = text => copied = text;
                UnifiedDesktopTests.ClickControl(window.BlocksContent.CopySource);
                Assert.Equal(source, copied);
                Assert.False(window.BusyCard.IsVisible);
            }
            finally { pending.TrySetResult("obsolete source"); window.Close(); }
        });
    }

    private const string SampleBlock = "MCPVerify_FC_LAD_v3";
    private const string GroupedBlock = "Program%20blocks/Line%251/" + SampleBlock;
    private static string SampleXml => Path.Combine(McpOperatorFixture.RepositoryRoot, "content", "templates", "mcp-full-e2e-verify",
        "plc", "blocks", SampleBlock + ".xml");

    private static string ExportXml(IReadOnlyDictionary<string, object?> args)
    {
        string[] names = ((string)args["blockPath"]!).Split('/').Select(Uri.UnescapeDataString).ToArray();
        string relative = args["preservePath"] is true ? Path.Combine(names) : names[^1];
        string file = Path.Combine((string)args["exportPath"]!, relative + ".xml");
        if (!Directory.Exists(Path.GetDirectoryName(file)) || File.Exists(file)) throw new InvalidOperationException("Invalid export target");
        if (args["dryRun"] is false) File.Copy(SampleXml, file);
        return new JsonObject { ["outputFile"] = file }.ToJsonString();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public void Cancel_during_XML_export_waits_for_apply_and_shows_its_result(bool unit, bool fail, bool pausePreview)
    {
        wpf.Run(() =>
        {
            var dir = Directory.CreateTempSubdirectory("project-export-");
            string file = Path.Combine(dir.FullName, "MCPVerify_FC_LAD_v3.xml");
            var pending = new TaskCompletionSource();
            var tokens = new List<CancellationToken>();
            var session = new DocumentSession((tool, args) =>
            {
                if (tool != "ExportPlcBlock") return """{"items":[],"evidence":{"records":[]}}""";
                return ExportXml(args);
            });
            session.BeforeResponse = (tool, args, token) =>
            {
                if (tool != "ExportPlcBlock") return Task.CompletedTask;
                tokens.Add(token);
                return Equals(args["dryRun"], pausePreview) ? pending.Task : Task.CompletedTask;
            };
            var model = new MainViewModel(new McpProjectClient(session), new FakeDialogService { Folder = dir.FullName });
            var window = new MainWindow(model, false);
            try
            {
                WpfContext.ShowWindow(window);
                var editor = model.Engineering;
                editor.SelectedDevice = new() { Category = "Plc", Name = "PLC", Id = "Line/PLC" };
                editor.FocusedBlock = new BlockRow(new() { Name = "MCPVerify_FC_LAD_v3", Path = GroupedBlock, ProgrammingLanguage = "LAD" });
                var export = unit ? editor.OpenUnitBlockAsync(new("Motion", "Line", ["MCPVerify_FC_LAD_v3"]), "MCPVerify_FC_LAD_v3")
                    : editor.OpenXmlAsync(true);
                WpfContext.Drain();
                Assert.True(window.CancelProjectRead.IsVisible);
                UnifiedDesktopTests.ClickControl(window.CancelProjectRead);
                Assert.False(export.IsCompleted);
                Assert.True(model.Busy);
                if (fail) session.FailureCode = "EXPORT_FAILED";
                pending.SetResult();
                WpfContext.Complete(export);
                Assert.Equal(new[] { CancellationToken.None, CancellationToken.None }, tokens);
                var exports = session.Calls.Where(call => call.Tool == "ExportPlcBlock").ToArray();
                Assert.Equal(new object?[] { true, false }, exports.Select(call => call.Args["dryRun"]));
                Assert.All(exports, call => Assert.Equal(unit, call.Args.ContainsKey("unitName")));
                Assert.All(exports, call => Assert.Equal(false, call.Args["preservePath"]));
                Assert.Empty(dir.GetDirectories());
                Assert.Empty(editor.Xml);
                Assert.Empty(editor.UnitSource);
                Assert.False(model.Busy);
                Assert.NotEqual(Loc.Current["Session.CancelledRead"], model.Activity.Status);
                if (fail) Assert.Contains("EXPORT_FAILED", model.Activity.Status);
                else
                {
                    Assert.True(File.Exists(file));
                    Assert.Equal(Loc.Current.T("Toast.Exported", file), model.Activity.Status);
                    Assert.Equal(model.Activity.Status, window.ToastMessage.Text);
                }
            }
            finally { pending.TrySetResult(); window.Close(); dir.Delete(true); }
        });
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Opening_one_XML_uses_the_selected_folder_or_a_local_unit_file(bool unit, bool supportsExport)
    {
        wpf.Run(() =>
        {
            var dir = Directory.CreateTempSubdirectory("project-open-");
            try
            {
                var session = new DocumentSession((tool, args) => tool == "ExportPlcBlock" ? ExportXml(args) : """{"items":[]}""")
                    { AdvertiseTools = supportsExport };
                var dialogs = new FakeDialogService { Folder = dir.FullName, Files = [SampleXml] };
                using var activity = new WorkbenchActivity();
                using var editor = new EngineeringViewModel(new McpProjectClient(session), dialogs, activity);
                editor.SelectedDevice = new() { Category = "Plc", Name = "PLC", Id = "Line/PLC" };
                editor.FocusedBlock = new BlockRow(new() { Name = SampleBlock, Path = GroupedBlock, ProgrammingLanguage = "LAD" });
                WpfContext.Complete(unit ? editor.OpenUnitBlockAsync(new("Motion", "Line", [SampleBlock]), SampleBlock) : editor.OpenXmlAsync(true));
                Assert.Equal(File.ReadAllText(SampleXml), unit ? editor.UnitSource : editor.Xml);
                Assert.Empty(dir.GetDirectories());
                var exports = session.Calls.Where(c => c.Tool == "ExportPlcBlock").ToArray();
                if (!supportsExport)
                {
                    Assert.Empty(exports);
                    Assert.Empty(dialogs.FolderRequests);
                    Assert.Single(dialogs.FileRequests);
                    Assert.Equal(SampleXml, editor.UnitSourceFile);
                    Assert.Empty(dir.GetFiles());
                    return;
                }
                Assert.Equal(Path.Combine(dir.FullName, SampleBlock + ".xml"), Assert.Single(dir.GetFiles()).FullName);
                Assert.Equal(new object?[] { true, false }, exports.Select(c => c.Args["dryRun"]));
                Assert.All(exports, c =>
                {
                    Assert.Equal(false, c.Args["preservePath"]);
                    Assert.Equal(unit ? SampleBlock : GroupedBlock, c.Args["blockPath"]);
                    Assert.Equal(unit ? "Motion" : null, c.Args.GetValueOrDefault("unitName"));
                    Assert.Equal(dir.FullName, c.Args["exportPath"]);
                });
            }
            finally { dir.Delete(true); }
        });
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Cancelling_the_folder_or_refusing_preview_leaves_no_group_or_file(bool cancelFolder)
    {
        wpf.Run(() =>
        {
            var dir = Directory.CreateTempSubdirectory("project-refusal-");
            try
            {
                var session = new DocumentSession((_, _) => """{"items":[]}""");
                using var activity = new WorkbenchActivity();
                var dialogs = new FakeDialogService { Folder = cancelFolder ? null : dir.FullName };
                using var editor = new EngineeringViewModel(new McpProjectClient(session), dialogs, activity);
                editor.SelectedDevice = new() { Category = "Plc", Name = "PLC", Id = "Line/PLC" };
                editor.FocusedBlock = new BlockRow(new() { Name = SampleBlock, Path = GroupedBlock, ProgrammingLanguage = "LAD" });
                session.FailureCode = "EXPORT_REFUSED";
                WpfContext.Complete(editor.OpenXmlAsync(true));
                var exports = session.Calls.Where(c => c.Tool == "ExportPlcBlock").ToArray();
                if (cancelFolder) Assert.Empty(exports);
                else
                {
                    var preview = Assert.Single(exports);
                    Assert.Equal(true, preview.Args["dryRun"]);
                    Assert.Equal(false, preview.Args["preservePath"]);
                    Assert.Contains("EXPORT_REFUSED", activity.Status);
                }
                Assert.Empty(editor.Xml);
                Assert.Empty(dir.GetFileSystemInfos());
            }
            finally { dir.Delete(true); }
        });
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Both_atlas_services_render_grouped_exports_under_the_read_only_bundle_fallback(bool renderOnHost)
    {
        var dir = Directory.CreateTempSubdirectory("project-atlas-");
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            var locations = ProjectPageTestSupport.ReadOnlyBundle(dir.FullName);
            Assert.Null(locations.Root);
            DataLocations.OverrideForTests.Value = locations;
            var session = new DocumentSession((tool, args) =>
            {
                if (tool == "ExportPlcBlock") return ExportXml(args);
                Assert.Equal("RenderPlcBlock", tool);
                Assert.True(File.Exists((string)args["inputPath"]!));
                File.WriteAllText((string)args["outputPath"]!, "<!doctype html><title>Block</title>");
                return "{}";
            });
            using var client = new McpProjectClient(session);
            IAtlasService service = renderOnHost ? new McpAtlasService(client) : new AtlasService(client);
            var result = await service.GenerateAsync(new(DocumentSession.Project, "PLC", [GroupedBlock], true),
                new Progress<AtlasProgress>(), CancellationToken.None);
            Assert.Null(result.Error);
            Assert.True(File.Exists(result.HtmlPath));
            string output = Path.GetDirectoryName(result.HtmlPath!)!;
            Assert.Equal(Path.Combine(dir.FullName, "temp", "TiaMcpReports"), Path.GetDirectoryName(output));
            Assert.True(File.Exists(Path.Combine(output, "exports", "Program blocks", "Line%1", SampleBlock + ".xml")));
            Assert.Equal(renderOnHost ? 1 : 0, session.Calls.Count(c => c.Tool == "RenderPlcBlock"));
        }
        finally
        {
            DataLocations.OverrideForTests.Value = previous;
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task Batch_XML_keeps_distinct_groups_and_does_not_overwrite_existing_files()
    {
        var dir = Directory.CreateTempSubdirectory("project-batch-");
        try
        {
            var session = new DocumentSession((_, args) => ExportXml(args));
            using var client = new McpProjectClient(session);
            string kept = Path.Combine(dir.FullName, "existing.txt");
            File.WriteAllText(kept, "untouched");
            string[] paths = [GroupedBlock, "Other/" + SampleBlock];
            var result = await client.ExportBlocksAsync("Line/PLC", paths, dir.FullName, ExportFormat.SimaticMl);
            Assert.Equal(2, result.Succeeded);
            Assert.Equal(new[] { Path.Combine(dir.FullName, "Program blocks", "Line%1", SampleBlock + ".xml"),
                Path.Combine(dir.FullName, "Other", SampleBlock + ".xml") }, result.Items.Select(i => i.FilePath));
            Assert.Equal(new object?[] { true, false, true, false }, session.Calls.Select(c => c.Args["dryRun"]));
            Assert.All(session.Calls, call =>
            {
                Assert.Equal("ExportPlcBlock", call.Tool);
                Assert.Equal(true, call.Args["preservePath"]);
                Assert.Equal(dir.FullName, call.Args["exportPath"]);
            });
            string prior = result.Items.First().FilePath!;
            File.WriteAllText(prior, "original");
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.ExportBlocksAsync("Line/PLC", paths, dir.FullName, ExportFormat.SimaticMl));
            Assert.Equal(true, session.Calls.Last().Args["dryRun"]);
            Assert.Equal("original", File.ReadAllText(prior));
            Assert.Equal("untouched", File.ReadAllText(kept));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Export_of_all_blocks_stops_when_the_project_changes_during_paging()
    {
        var dir = Directory.CreateTempSubdirectory("project-paging-");
        try
        {
            var session = new DocumentSession((tool, args) => tool == "ListPlcBlocks"
                ? new JsonObject { ["items"] = new JsonArray(new JsonObject { ["name"] = args.ContainsKey("cursor") ? "Second" : "First",
                    ["typeName"] = "FC" }) }.ToJsonString()
                : ExportXml(args));
            session.Paging = (tool, data) =>
            {
                if (tool != "ListPlcBlocks") return null;
                bool first = (string?)data["items"]![0]!["name"] == "First";
                return new JsonObject { ["mode"] = "cursor", ["offset"] = null, ["limit"] = 100, ["nextOffset"] = null,
                    ["cursor"] = first ? null : "next-page", ["nextCursor"] = first ? "next-page" : null, ["total"] = 2, ["complete"] = !first };
            };
            // Another client binds another project while the second page is read: that page lists the other project's blocks.
            session.BeforeResponse = (tool, args, _) =>
            {
                if (tool == "ListPlcBlocks" && args.ContainsKey("cursor")) session.BoundFile = @"D:\Fixture\Other.ap21";
                return Task.CompletedTask;
            };
            using var client = new McpProjectClient(session);
            var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(
                () => client.ExportBlocksAsync("Line/PLC", [], dir.FullName, ExportFormat.SimaticMl));
            Assert.Equal(Loc.Current["Project.BindingChanged"], error.Message);
            Assert.Equal(new[] { "ListPlcBlocks", "ListPlcBlocks" }, session.Calls.Select(call => call.Tool));
            Assert.Empty(dir.GetFileSystemInfos());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Atlas_stops_without_rendering_when_the_binding_changes_between_exports(bool renderOnHost, bool sameFile)
    {
        var dir = Directory.CreateTempSubdirectory("project-atlas-rebind-");
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = ProjectPageTestSupport.ReadOnlyBundle(dir.FullName);
            DocumentSession? session = null;
            session = new DocumentSession((tool, args) =>
            {
                Assert.Equal("ExportPlcBlock", tool);
                string result = ExportXml(args);
                // The first block's export has run; then the session is rebound to another project or a reopened TIA process.
                if (args["dryRun"] is false)
                {
                    if (sameFile) session!.ProcessId = 5150;
                    else session!.BoundFile = @"D:\Fixture\Other.ap21";
                }
                return result;
            });
            using var client = new McpProjectClient(session);
            IAtlasService service = renderOnHost ? new McpAtlasService(client) : new AtlasService(client);
            var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => service.GenerateAsync(
                new(DocumentSession.Project, "PLC", [GroupedBlock, "Other/" + SampleBlock], false), new Progress<AtlasProgress>(), CancellationToken.None));
            Assert.Equal(Loc.Current["Project.BindingChanged"], error.Message);
            Assert.Equal(new object?[] { true, false }, session.Calls.Select(call => call.Args["dryRun"]));
            Assert.All(session.Calls, call => Assert.Equal(GroupedBlock, call.Args["blockPath"]));
            Assert.Empty(Directory.GetFiles(dir.FullName, "*.html", SearchOption.AllDirectories));
        }
        finally
        {
            DataLocations.OverrideForTests.Value = previous;
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task Source_export_reports_an_unknown_result_when_the_binding_changes_during_its_apply()
    {
        var dir = Directory.CreateTempSubdirectory("project-source-rebind-");
        try
        {
            var session = new DocumentSession((_, _) => "{}");
            session.BeforeResponse = (tool, args, _) =>
            {
                if (tool == "GeneratePlcSourceFromBlocks" && args["dryRun"] is false) session.BoundFile = @"D:\Fixture\Other.ap21";
                return Task.CompletedTask;
            };
            using var client = new McpProjectClient(session);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ExportBlocksAsync("Line/PLC", ["Main"], dir.FullName,
                ExportFormat.Source));
            Assert.Equal(Loc.Current.T("Project.BatchUnknown", Loc.Current["Project.BindingChanged"]), error.Message);
            Assert.Equal(new object?[] { true, false }, session.Calls.Select(call => call.Args["dryRun"]));
        }
        finally { dir.Delete(true); }
    }

    /// <summary>A bound session whose import calls succeed unless a refusal or a transport failure is scripted for them.</summary>
    private sealed class ImportSession : IMcpSessionClient
    {
        internal readonly List<(string Tool, IReadOnlyDictionary<string, object?> Args)> Calls = [];
        // A host refusal of one call with its error code and meta.execution (null leaves execution out).
        internal Func<string, IReadOnlyDictionary<string, object?>, (string Code, string? Execution)?>? Refuse;
        internal Func<string, IReadOnlyDictionary<string, object?>, Exception?>? Transport;
        public string SessionKey => "fixture";
        public JsonObject State => new() { ["releaseKey"] = "21",
            ["binding"] = new JsonObject { ["projectFile"] = DocumentSession.Project, ["bindingEpoch"] = 1, ["processId"] = 4204 } };
        public JsonObject? ToolSchema(string tool) => new() { ["properties"] = new JsonObject { ["softwarePath"] = new JsonObject() } };
        public Task<JsonObject> CallAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken token = default)
        {
            Calls.Add((tool, new Dictionary<string, object?>(arguments)));
            if (Transport?.Invoke(tool, arguments) is { } failure) return Task.FromException<JsonObject>(failure);
            var meta = new JsonObject { ["tool"] = tool };
            if (Refuse?.Invoke(tool, arguments) is { } refusal)
            {
                if (refusal.Execution != null) meta["execution"] = refusal.Execution;
                return Task.FromResult(new JsonObject { ["schemaVersion"] = 4, ["ok"] = false, ["data"] = null,
                    ["error"] = new JsonObject { ["code"] = refusal.Code, ["message"] = "Host refusal" }, ["meta"] = meta });
            }
            var data = tool == "ListPlcBlocks" ? new JsonObject { ["items"] = new JsonArray() } : new JsonObject();
            return Task.FromResult(new JsonObject { ["schemaVersion"] = 4, ["ok"] = true, ["data"] = data, ["error"] = null, ["meta"] = meta });
        }
        public event EventHandler<JsonObject>? StateChanged { add { } remove { } }
        public event EventHandler? Detached { add { } remove { } }
        public Task<IReadOnlyList<OperatorSession>> DiscoverAsync(string releaseKey, CancellationToken token = default) => throw new NotSupportedException();
        public Task AttachAsync(OperatorSession session, CancellationToken token = default) => throw new NotSupportedException();
        public Task CreateAsync(string releaseKey, CancellationToken token = default) => throw new NotSupportedException();
        public Task DetachAsync() => Task.CompletedTask;
        public void CancelPending() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static readonly string[] ImportFiles = [@"D:\Input\First.xml", @"D:\Input\Second.xml", @"D:\Input\Third.xml"];
    private static bool ImportApply(string tool, IReadOnlyDictionary<string, object?> args) => tool == "ImportPlcBlock" && args["dryRun"] is false;

    [Theory]
    [InlineData("transport", null, ItemOutcome.Unknown)]
    [InlineData("NATIVE_OPERATION_FAILED", "unknown", ItemOutcome.Unknown)]
    [InlineData("NATIVE_OPERATION_FAILED", "partial", ItemOutcome.Unknown)]
    [InlineData("NATIVE_OPERATION_FAILED", "completed", ItemOutcome.Failed)]
    [InlineData("PLAN_STALE", "not-started", ItemOutcome.Failed)]
    [InlineData("PLAN_STALE", "read-only", ItemOutcome.Failed)]
    public async Task Import_apply_outcome_is_classified_and_the_remaining_files_are_not_run(string code, string? execution, ItemOutcome outcome)
    {
        var session = new ImportSession();
        if (code == "transport") session.Transport = (tool, args) => ImportApply(tool, args) ? new IOException("pipe broken") : null;
        else session.Refuse = (tool, args) => ImportApply(tool, args) ? (code, execution) : null;
        using var client = new McpProjectClient(session);
        var result = await client.ImportBlocksAsync("Line/PLC", ImportFiles, overwrite: true);
        Assert.Equal(new object?[] { true, false }, session.Calls.Select(call => call.Args["dryRun"]));
        Assert.All(session.Calls, call => Assert.Equal(ImportFiles[0], call.Args["importPath"]));
        Assert.Equal(new[] { outcome, ItemOutcome.NotRun, ItemOutcome.NotRun }, result.Items.Select(item => item.Outcome));
        Assert.Equal((3, 0, outcome == ItemOutcome.Failed ? 1 : 0, outcome == ItemOutcome.Unknown ? 1 : 0, 2),
            (result.Requested, result.Succeeded, result.Failed, result.Unknown, result.NotRun));
        Assert.All(result.Items, item => Assert.False(item.Succeeded));
        Assert.Equal(outcome == ItemOutcome.Unknown, result.Items[0].Error!.StartsWith(Loc.Current.T("Project.BatchUnknown", ""), StringComparison.Ordinal));
        Assert.All(result.Items.Skip(1), item =>
            Assert.Equal(Loc.Current.T("Project.BatchNotRun",
                Loc.Current[outcome == ItemOutcome.Unknown ? "Project.BatchEarlierUnknown" : "Project.BatchEarlierFailure"]), item.Error));
    }

    [Fact]
    public async Task Import_preview_failure_is_a_clean_failure_and_sends_no_apply()
    {
        var session = new ImportSession
        {
            Refuse = (tool, args) => tool == "ImportPlcBlock" && args["dryRun"] is true ? ("INVALID_ARGUMENT", "not-started") : null,
        };
        using var client = new McpProjectClient(session);
        var result = await client.ImportBlocksAsync("Line/PLC", ImportFiles, overwrite: false);
        Assert.Equal(true, Assert.Single(session.Calls).Args["dryRun"]);
        Assert.Equal(new[] { ItemOutcome.Failed, ItemOutcome.NotRun, ItemOutcome.NotRun }, result.Items.Select(item => item.Outcome));
        Assert.Equal((3, 0, 1, 0, 2), (result.Requested, result.Succeeded, result.Failed, result.Unknown, result.NotRun));
        Assert.Contains("INVALID_ARGUMENT", result.Items[0].Error);
    }

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Chinese)]
    public void Import_page_logs_unknown_and_not_run_files_apart_from_failures(AppLanguage language) => wpf.RunWithLanguage(language, () =>
    {
        var session = new ImportSession
        {
            Refuse = (tool, args) => ImportApply(tool, args) ? ("NATIVE_OPERATION_FAILED", "unknown") : null,
        };
        var activity = new WorkbenchActivity();
        var dialogs = new FakeDialogService { Result = DialogResult.Yes, Files = ImportFiles };
        using var model = new EngineeringViewModel(new McpProjectClient(session), dialogs, activity);
        var device = new DeviceInfo { Id = "Line/PLC", Name = "PLC", Category = "Plc" };
        model.Devices.Add(device);
        model.SelectedDevice = device;
        Assert.True(model.Import.CanExecute(null));
        model.Import.Execute(null);
        Assert.False(model.Import.IsRunning);
        var keys = activity.Entries.Select(entry => entry.Key).ToArray();
        Assert.Equal(1, keys.Count(key => key == "Log.Unknown"));
        Assert.Equal(2, keys.Count(key => key == "Log.NotRun"));
        Assert.DoesNotContain("Log.Failed", keys);
        // The block refresh after the import replaces the status line; the import's status stays in the log.
        Assert.Equal(1, keys.Count(key => key == "Status.ImportedUnknown"));
        Assert.DoesNotContain("Status.Imported", keys);
        Assert.Contains(Loc.Current.T("Status.ImportedUnknown", 0, 3, 1), activity.Log);
        activity.Dispose();
    });

    [Fact]
    public async Task Export_pins_a_binding_that_appears_during_the_run_and_stops_when_it_then_changes()
    {
        var dir = Directory.CreateTempSubdirectory("project-late-binding-");
        try
        {
            DocumentSession? session = null;
            session = new DocumentSession((_, args) =>
            {
                string result = ExportXml(args);
                if (args["dryRun"] is false)
                {
                    // The first export runs unbound; a project is bound after it, and another one after the second.
                    if (session!.BoundFile.Length == 0) session.BoundFile = DocumentSession.Project;
                    else session.BoundFile = @"D:\Fixture\Other.ap21";
                }
                return result;
            }) { BoundFile = "" };
            using var client = new McpProjectClient(session);
            string[] paths = ["A/" + SampleBlock, "B/" + SampleBlock, "C/" + SampleBlock];
            var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(
                () => client.ExportBlocksAsync("Line/PLC", paths, dir.FullName, ExportFormat.SimaticMl));
            Assert.Equal(Loc.Current["Project.BindingChanged"], error.Message);
            Assert.Equal(new object?[] { "A/" + SampleBlock, "A/" + SampleBlock, "B/" + SampleBlock, "B/" + SampleBlock },
                session.Calls.Select(call => call.Args["blockPath"]));
            Assert.False(Directory.Exists(Path.Combine(dir.FullName, "C")) && Directory.GetFiles(Path.Combine(dir.FullName, "C")).Length > 0);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Invalid_encoded_names_are_rejected_before_creating_any_group_or_contacting_the_host()
    {
        var dir = Directory.CreateTempSubdirectory("project-unsafe-");
        try
        {
            var session = new DocumentSession((_, _) => "{}");
            using var client = new McpProjectClient(session);
            foreach (string path in new[] { "A//FB", "A/./FB", "A/%2E%2E/FB", "A/%20/FB", "A/B%2FC/FB", "A/B%5CC/FB",
                "A/%00/FB", "A/FB%3A", "A/..%20/FB", "/B/FB", @"C:\B\FB", "A/C:/FB", "A/FB%2F", "A/FB%5C",
                string.Join("/", Enumerable.Repeat("A", 65)) })
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => client.ExportBlocksAsync("Line/PLC", [path], dir.FullName, ExportFormat.SimaticMl));
                Assert.Empty(dir.GetFileSystemInfos());
                Assert.Empty(session.Calls);
            }
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("RenderPlcBlockDocument")]
    [InlineData("DescribePlcBlockLogic")]
    public async Task MCP_block_reads_that_export_a_temporary_file_do_not_cancel_the_native_step(string tool)
    {
        using var stop = new CancellationTokenSource();
        var session = new DocumentSession((_, _) => """{"readable":"RETURN;","evidence":{"markdown":"| Section | Name | Datatype |"}}""");
        CancellationToken observed = stop.Token;
        session.BeforeResponse = (_, _, token) =>
        {
            observed = token;
            stop.Cancel();
            return Task.CompletedTask;
        };
        using var client = new McpProjectClient(session);
        async Task Read()
        {
            if (tool == "RenderPlcBlockDocument") Assert.Empty(await client.ReadInterfaceAsync("PLC", "Main", stop.Token));
            else Assert.Equal("RETURN;", await client.DescribeBlockLogicAsync("PLC", "Main", stop.Token));
        }
        await Read();
        Assert.Equal(CancellationToken.None, observed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Read);
        Assert.Equal(tool, Assert.Single(session.Calls).Tool);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mcp_atlas_stops_between_exports_and_finishes_a_started_HTML_write(bool stopDuringRender)
    {
        using var stop = new CancellationTokenSource();
        var session = new DocumentSession((tool, args) =>
        {
            if (tool == "ExportPlcBlock")
            {
                Assert.Equal(true, args["preservePath"]);
                return ExportXml(args);
            }
            Assert.Equal("RenderPlcProgramAtlas", tool);
            File.WriteAllText((string)args["outputPath"]!, "<!doctype html><title>Atlas</title>");
            return "{}";
        });
        var tokens = new List<CancellationToken>();
        session.BeforeResponse = (tool, args, token) =>
        {
            tokens.Add(token);
            if (stopDuringRender ? tool == "RenderPlcProgramAtlas" : tool == "ExportPlcBlock" && Equals(args["dryRun"], false)) stop.Cancel();
            return Task.CompletedTask;
        };
        using var client = new McpProjectClient(session);
        var generate = new McpAtlasService(client).GenerateAsync(new(DocumentSession.Project, "PLC", ["First", "Next"], false),
            new Progress<AtlasProgress>(), stop.Token);
        if (stopDuringRender)
        {
            var result = await generate;
            Assert.True(File.Exists(result.HtmlPath));
            Assert.Null(result.Error);
            Assert.Equal(new[] { "ExportPlcBlock", "ExportPlcBlock", "ExportPlcBlock", "ExportPlcBlock", "RenderPlcProgramAtlas" },
                session.Calls.Select(call => call.Tool));
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generate);
            Assert.Equal(new object?[] { true, false }, session.Calls.Select(call => call.Args["dryRun"]));
            Assert.All(session.Calls, call => Assert.Equal("First", call.Args["blockPath"]));
        }
        Assert.True(stop.IsCancellationRequested);
        Assert.All(tokens, token => Assert.Equal(CancellationToken.None, token));
    }

    private sealed class AtlasAttempts(bool writing = false) : IAtlasService
    {
        internal readonly List<AtlasRequest> Requests = [];
        internal TaskCompletionSource<AtlasResult> Result = new();
        internal IProgress<AtlasProgress> Progress = null!;
        public Task<AtlasResult> GenerateAsync(AtlasRequest request, IProgress<AtlasProgress> progress, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Progress = progress;
            Result = new();
            return writing ? Result.Task : Result.Task.WaitAsync(cancellationToken);
        }
    }

    [Fact]
    public void Cancelling_during_an_atlas_write_preserves_a_renderer_timeout()
    {
        wpf.Run(() =>
        {
            var model = ProjectPageTestSupport.Model();
            var window = new MainWindow(model, false);
            try
            {
                WpfContext.ShowWindow(window);
                var service = new AtlasAttempts(writing: true);
                window.BlocksContent.SetAtlasService(service);
                var atlas = window.BlocksContent.Atlas!;
                var generation = atlas.GenerateAsync(false);
                UnifiedDesktopTests.ClickControl(window.CancelAtlas);
                Assert.True(atlas.Running);
                Assert.False(generation.IsCompleted);
                service.Result.SetException(new OperationCanceledException("renderer timed out"));
                WpfContext.Complete(generation);
                Assert.True(atlas.Failed);
                Assert.Equal("renderer timed out", window.ToastMessage.Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Atlas_progress_cancels_and_a_sticky_failure_retries_only_unprotected_blocks()
    {
        wpf.Run(() =>
        {
            var model = ProjectPageTestSupport.Model(configure: client => client.Blocks[1].IsKnowHowProtected = true);
            TimeSpan now = TimeSpan.Zero;
            var window = new MainWindow(model, false, toastClock: () => now);
            try
            {
                window.Navigate("Engineering");
                WpfContext.ShowWindow(window);
                var service = new AtlasAttempts();
                string? opened = null;
                window.BlocksContent.SetAtlasService(service, path => opened = path);
                var atlas = window.BlocksContent.Atlas!;
                var first = atlas.GenerateAsync(false);
                var protectedPath = model.Engineering.Blocks[1].Path;
                service.Progress.Report(new(1, 9, protectedPath));
                WpfContext.Drain();
                Assert.True(window.AtlasBar.IsVisible && window.CancelAtlas.IsVisible);
                Assert.Equal(protectedPath, atlas.Detail);
                UnifiedDesktopTests.ClickControl(window.CancelAtlas);
                WpfContext.Complete(first);
                Assert.False(atlas.Visible);
                UnifiedDesktopTests.ClickControl(window.OperationsContent.GenerateAtlasItem);
                service.Result.SetResult(new(null, "protected source"));
                WpfContext.Drain();
                now += TimeSpan.FromMinutes(1);
                window.TickToast();
                Assert.Equal("protected source", window.ToastMessage.Text);
                UnifiedDesktopTests.ClickControl(window.ToastAction);
                Assert.True(atlas.Running);
                Assert.Equal(service.Requests[1].BlockPaths.Where(path => path != protectedPath), service.Requests[2].BlockPaths);
                string html = Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests",
                    "Fixtures", "PlcRender", "Parts", "BoxParts.xml.html");
                foreach (bool folder in new[] { false, true })
                {
                    if (folder) UnifiedDesktopTests.ClickControl(window.OperationsContent.GenerateAtlasItem);
                    service.Result.SetResult(new(html, null));
                    WpfContext.Drain();
                    UnifiedDesktopTests.ClickControl(folder ? window.ToastSecondAction : window.ToastAction);
                    Assert.Equal(folder ? Path.GetDirectoryName(html) : html, opened);
                }
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Atlas_open_failure_keeps_the_generated_path_and_retries_open_without_exporting(bool folder)
    {
        wpf.Run(() =>
        {
            using var model = ProjectPageTestSupport.Model();
            var service = new AtlasAttempts();
            ToastNotice? toast = null;
            var opened = new List<string>();
            string html = Path.Combine(McpOperatorFixture.RepositoryRoot, "tests", "Openness", "TiaMcp.Offline.Tests",
                "Fixtures", "PlcRender", "Parts", "BoxParts.xml.html");
            using var atlas = new Views.AtlasPresentation(model, service, path =>
            {
                opened.Add(path);
                if (opened.Count == 1) throw new IOException("viewer unavailable");
            }, notice => toast = notice);
            var generate = atlas.GenerateAsync(false);
            service.Result.SetResult(new(html, null));
            WpfContext.Complete(generate);
            atlas.Open();
            Assert.True(atlas.Failed);
            Assert.Equal(html, atlas.Detail);
            Assert.NotNull(toast);
            Assert.True(toast.Sticky);
            Assert.Equal(Loc.Current["Project.AtlasOpenFailed"], atlas.Label);
            Assert.Equal(Loc.Current["Project.OpenFolder"], toast.ActionLabel.Resolve());
            Assert.Equal(Loc.Current["Project.RetryOpenAtlas"], toast.SecondActionKey.Resolve());
            (folder ? toast.Action : toast.SecondAction)!.Invoke();
            Assert.True(atlas.Done);
            Assert.Equal(new[] { html, folder ? Path.GetDirectoryName(html) : html }, opened);
            Assert.Single(service.Requests);
        });
    }

    [Fact]
    public void The_tag_scope_overflow_loads_the_entered_table()
    {
        wpf.Run(() =>
        {
            FakeProjectClient client = null!;
            var model = ProjectPageTestSupport.Model(configure: fake => client = fake);
            var window = new MainWindow(model, false);
            try
            {
                WpfContext.ShowWindow(window);
                window.Navigate("Engineering");
                UnifiedDesktopTests.ClickControl(window.OperationsContent.TagsTab);
                WpfContext.Drain();
                var editor = model.Engineering;
                var tags = (Views.PlcTagsView)window.PlcTagsContent.Content;
                UnifiedDesktopTests.ClickControl(tags.TableOptions);
                WpfContext.Drain();
                Assert.True(tags.TableMenu.IsOpen);
                tags.TablePath.Text = "root/tag-tables/Mixer";
                UnifiedDesktopTests.ClickControl(tags.ReloadTags);
                Assert.Equal("root/tag-tables/Mixer", editor.TagTable);
                tags.TableMenu.IsOpen = false;
                Assert.Contains(client.Calls, call => call.Name == "Tags" && Equals(call.Arguments[1], editor.TagTable));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Detailed_session_controls_open_from_the_status_popover_and_follow_its_lifetime()
    {
        wpf.Run(() =>
        {
            var session = new DocumentSession((_, _) => "{}");
            var model = new MainViewModel(new Services.McpProjectClient(session), new FakeDialogService());
            var window = new MainWindow(model, false);
            try
            {
                WpfContext.ShowWindow(window);
                UnifiedDesktopTests.ClickControl(window.SessionStatusButton);
                var popover = Assert.Single(window.Root.Children.OfType<Controls.SessionPopover>());
                Assert.Null(popover.SessionDetails.Content);
                popover.SessionDetailsLink.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
                WpfContext.Drain();
                var details = Assert.IsType<Controls.ProjectSessionDetails>(popover.SessionDetails.Content);
                Assert.True(details.SessionPicker.IsVisible);
                Assert.Same(model.Panel!.Sessions, details.SessionPicker.ItemsSource);
                Assert.Same(details.SessionPicker, window.OperationsContent.FindName("SessionPicker"));
                UnifiedDesktopTests.ClickControl(window.SessionStatusButton);
                Assert.Null(popover.SessionDetails.Content);
                Assert.Empty(window.Root.Children.OfType<Controls.SessionPopover>());
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Enabled_rule_labels_and_unit_groups_follow_the_current_pattern_and_filter()
    {
        wpf.Run(() =>
        {
            using var model = ProjectPageTestSupport.Model(configure: client =>
                client.Units = [new("Motion", "Line.Motion", ["Home"]), new("Washing", "Area.Cleaning", ["Rinse"])]);
            var editor = model.Engineering;
            var device = Assert.Single(editor.ProjectDevices);
            Assert.Equal(2, Assert.Single(device.ProjectChildren.OfType<SoftwareUnitGroup>()).Units.Count);
            editor.BlockFilter = "Area.Cleaning";
            Assert.True(device.MatchesFilter);
            Assert.Equal("Washing", Assert.Single(Assert.Single(device.ProjectChildren.OfType<SoftwareUnitGroup>()).Units).Name);
            editor.BlockFilter = "Home";
            Assert.Equal("Motion", Assert.Single(Assert.Single(device.ProjectChildren.OfType<SoftwareUnitGroup>()).Units).Name);
            editor.BlockFilter = "Absent";
            Assert.Empty(device.ProjectChildren.OfType<SoftwareUnitGroup>());
            var expected = new[] { "Project.RuleNaming", "Project.RuleBuild", "Project.RuleProtection", "Project.RuleAuthors" };
            Assert.Equal(expected.Select(key => Loc.Current[key]), editor.EnabledRules);
            editor.NamePattern = "";
            Assert.Equal(expected.Skip(1).Select(key => Loc.Current[key]), editor.EnabledRules);
        });
    }

    [Fact]
    public void Block_review_opens_only_the_matching_pending_request()
    {
        wpf.Run(() =>
        {
            var model = ProjectPageTestSupport.Model(release: "21");
            var approvals = new ApprovalServiceStub();
            var window = new MainWindow(model, false, approvals, new FeaturePageFixtures.Diagnostics());
            try
            {
                WpfContext.ShowWindow(window);
                var button = window.OperationsContent.BlockReviewButton;
                var block = model.Engineering.Blocks.First();
                window.BlocksContent.LocateControlBlock(block);
                Assert.False(button.IsVisible);
                var match = new ApprovalRequest("matching", "MCP", "stdio", "local", "21", model.Session.OpenProjectFile,
                    model.Engineering.SelectedDevice!.Id!, [], [], "", 120, DateTimeOffset.UtcNow.AddMinutes(2),
                    ApprovalState.Pending, new JsonObject { ["blockPath"] = block.Path }.ToJsonString());
                approvals.Receive(match with { Id = "other", Plc = "other" });
                Assert.False(button.IsVisible);
                approvals.Receive(match);
                Assert.True(button.IsVisible);
                Assert.Equal(Loc.Current["Project.PendingReview"], button.Content);
                foreach (int width in new[] { 1360, 1044, 1024 })
                {
                    window.Width = window.Root.Width = width;
                    window.UpdateLayout(); WpfContext.Drain();
                    var ops = window.OperationsContent;
                    double left = button.TranslatePoint(new Point(), ops.ProjectToolbar).X;
                    Assert.True(ops.CompileTab.TranslatePoint(new Point(ops.CompileTab.ActualWidth, 0), ops.ProjectToolbar).X <= left);
                    Assert.InRange(left + button.ActualWidth, left + 1, ops.ProjectToolbar.ActualWidth);
                }
                model.Engineering.FocusedBlock = model.Engineering.Blocks[1];
                Assert.False(button.IsVisible);
                model.Engineering.FocusedBlock = block;
                UnifiedDesktopTests.ClickControl(button);
                Assert.Equal("Approvals", window.CurrentPage);
                Assert.Equal(match.Id, window.Features.CollaborationPage.SelectedRequest!.Request.Id);
                Assert.Equal(2, approvals.PendingCount);
                window.Navigate("Engineering");
                approvals.Transition(match.Id, ApprovalState.TimedOut);
                Assert.False(button.IsVisible);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("14sp1")]
    [InlineData("21")]
    public void Offline_demo_does_not_display_the_release_unavailable_explanation(string release)
    {
        wpf.Run(() =>
        {
            var fake = new FakeProjectClient();
            using var model = new MainViewModel(fake, new FakeDialogService(), offlineDemo: true, versionControl: fake) { SelectedReleaseKey = release };
            Assert.False(model.VersionControlPageVisible);
            Assert.False(model.ShowVersionControlReleaseNote);
        });
    }

    [Theory]
    [InlineData("14sp1", true)]
    [InlineData("15.1", true)]
    [InlineData("21", false)]
    public void The_active_plc_tree_explains_unavailable_version_control(string release, bool unavailable)
    {
        wpf.Run(() =>
        {
            using var model = ProjectPageTestSupport.Model(release: release, configure: client =>
                client.Devices.Insert(0, new() { Name = "Operator panel", Id = "Panel", Category = "Hmi" }));
            var window = new MainWindow(model, false);
            try
            {
                window.Navigate("Engineering");
                WpfContext.ShowWindow(window);
                var tree = window.ProjectExplorer.Nodes;
                var plc = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.Equal("Plc", Assert.IsType<DeviceNode>(plc.Header).Category);
                Assert.Equal("Hmi", Assert.IsType<DeviceNode>(tree.Items[1]).Category);
                plc.IsExpanded = true;
                WpfContext.Drain();
                tree.UpdateLayout();
                var link = Assert.Single(DesktopCapture.Descendants<TreeViewItem>(plc), item => item.Header is ProjectLink { IsVersionControl: true });
                var text = Assert.Single(DesktopCapture.Descendants<TextBlock>(link), item => item.Text == Loc.Current["Shell.VersionControlUnavailable"]);
                Assert.Equal(unavailable, text.IsVisible);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Unsupported_direction_is_explained_and_cannot_be_selected_by_focus_or_automation()
    {
        wpf.Run(() =>
        {
            var model = ProjectPageTestSupport.Model(release: "21");
            var window = new MainWindow(model, false);
            try
            {
                window.Navigate("VersionControl");
                WpfContext.ShowWindow(window);
                var view = window.VersionControlContent;
                Assert.False(view.ToProject.IsEnabled);
                Assert.False(view.ToProject.Focus());
                Assert.True(ToolTipService.GetShowOnDisabled(view.ToProject));
                Assert.Equal(Loc.Current["Project.UnsupportedDirection"], view.ToProject.ToolTip);
                var peer = new RadioButtonAutomationPeer(view.ToProject);
                var provider = Assert.IsAssignableFrom<ISelectionItemProvider>(peer.GetPattern(PatternInterface.SelectionItem));
                Assert.Throws<ElementNotEnabledException>(provider.Select);
                Assert.True(view.ToWorkspace.IsChecked);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Navigating_to_an_unread_MCP_workspace_twice_does_not_discover_or_read_it()
    {
        wpf.Run(() =>
        {
            var session = new DocumentSession((_, _) => """{"value":""}""");
            var model = new MainViewModel(new McpProjectClient(session), new FakeDialogService());
            var window = new MainWindow(model, false);
            try
            {
                WpfContext.Complete(model.Session.ApplySharedStateAsync(session.State));
                Assert.True(model.Session.IsConnected);
                Assert.False(model.VersionControl.HasStatus);
                session.Calls.Clear();
                for (int visit = 0; visit < 2; visit++)
                {
                    window.Navigate("VersionControl");
                    WpfContext.Drain();
                    Assert.Equal("VersionControl", window.CurrentPage);
                    Assert.Empty(session.Calls);
                    window.Navigate("Engineering");
                }
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Reopening_version_control_keeps_the_cached_status_and_issues_no_client_calls()
    {
        wpf.Run(() =>
        {
            FakeProjectClient client = null!;
            var model = ProjectPageTestSupport.Model(release: "21", configure: fake => client = fake);
            var window = new MainWindow(model, false);
            try
            {
                var vc = model.VersionControl;
                foreach (var equal in vc.VcStatusItems.Where(item => item.CompareState == VcCompareState.Equal).ToArray())
                    vc.VcStatusItems.Remove(equal);
                Assert.True(vc.HasStatus && vc.VcStatusItems.Count < vc.MappedCount);
                Assert.False(vc.VcShowAll);
                client.Calls.Clear();
                for (int visit = 0; visit < 2; visit++)
                {
                    window.Navigate("Engineering");
                    window.Navigate("VersionControl");
                    WpfContext.Drain();
                    Assert.True(model.IsVcTab);
                    Assert.Empty(client.Calls);
                    Assert.False(vc.VcShowAll);
                }
                var all = DesktopCapture.Descendants<RadioButton>(window.VersionControlContent.SyncCard).Single(button => button.Tag == null);
                UnifiedDesktopTests.ClickControl(all);
                Assert.True(vc.VcShowAll);
                Assert.Contains(client.Calls, call => call.Name == "VcStatus" && Equals(false, call.Arguments[1]));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Changing_the_workspace_in_options_refreshes_the_selected_workspace_and_filters_its_files()
    {
        wpf.Run(() =>
        {
            FakeProjectClient client = null!;
            var model = ProjectPageTestSupport.Model(release: "21", configure: fake =>
            {
                client = fake;
                client.Workspaces.Add(new() { Name = "Commissioning", RootPath = @"D:\Commissioning" });
                client.StatusItems.Add(new() { Name = "Missing", FilePath = "Missing.xml", CompareState = VcCompareState.WorkspaceFileMissing });
            });
            var window = new MainWindow(model, false);
            try
            {
                WpfContext.ShowWindow(window);
                window.Navigate("VersionControl");
                var view = window.VersionControlContent;
                UnifiedDesktopTests.ClickControl(view.WorkspaceOptionsButton);
                Assert.True(view.Options.IsOpen);
                client.Calls.Clear();
                view.Options.WorkspacePicker.SelectedIndex = 1;
                WpfContext.Drain();
                Assert.Equal("Commissioning", model.VersionControl.SelectedWorkspace!.Name);
                Assert.Contains(client.Calls, call => call.Name == "VcStatus" && Equals(call.Arguments[0], "Commissioning"));
                view.HideOptions();
                var filters = DesktopCapture.Descendants<RadioButton>(view.SyncCard).ToArray();
                UnifiedDesktopTests.ClickControl(filters.Single(button => Equals(button.Tag, "WorkspaceFileMissing")));
                Assert.Equal("Missing", Assert.Single(view.MappedList.Items.Cast<MappedObjectInfo>()).Name);
                UnifiedDesktopTests.ClickControl(filters.Single(button => Equals(button.Tag, "Unequal")));
                Assert.Equal(4, view.MappedList.Items.Count);
                UnifiedDesktopTests.ClickControl(filters.Single(button => button.Tag == null));
                Assert.Equal(client.StatusItems.Count, view.MappedList.Items.Count);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(AppLanguage.English, "1 to synchronize · 1 to skip")]
    [InlineData(AppLanguage.Chinese, "将同步 1 · 跳过 1")]
    public void Clean_preview_counts_describe_planned_work(AppLanguage language, string counts) => wpf.RunWithLanguage(language, () =>
    {
        using var model = ProjectPageTestSupport.Model(configure: client => client.SyncHandler = (direction, preview) =>
            Task.FromResult(new SyncResult { Direction = direction, DryRun = preview, Synchronized = 1, SkippedEqual = 1 }));
        model.VersionControl.VcPush.Execute(null);
        Assert.Equal(counts, model.VersionControl.SyncCounts);
    });

    [Theory]
    [InlineData(AppLanguage.English, "Sync", "Synchronized", "Skipped", "Failed", "Other result")]
    [InlineData(AppLanguage.Chinese, "同步", "已同步", "已跳过", "失败", "其他结果")]
    public void Preview_dispositions_use_reported_outcomes_and_unambiguous_workspace_state(AppLanguage language,
        string sync, string completed, string skipped, string failed, string other)
    {
        wpf.RunWithLanguage(language, () =>
        {
            var model = ProjectPageTestSupport.Model(configure: client =>
            {
                client.StatusItems.Clear();
                client.StatusItems.Add(new() { Name = "Motion", FilePath = "Motion.xml", CompareState = VcCompareState.Unequal });
                client.StatusItems.Add(new() { Name = "New", FilePath = "New.xml", CompareState = VcCompareState.WorkspaceFileMissing });
                client.SyncHandler = (direction, preview) => Task.FromResult(new SyncResult
                {
                    Direction = direction, DryRun = preview, Synchronized = 2, SkippedEqual = 1, Failed = 1,
                    Items = preview ? [new() { Name = "Motion.xml", Outcome = "planned" }, new() { Name = "New", Outcome = "would sync ProjectToWorkspace" },
                        new() { Name = "Equal", Outcome = "skipped" }, new() { Name = "Unknown", Outcome = "failed", Error = "denied" }]
                        : [new() { Name = "Motion", Outcome = "synchronized" }, new() { Name = "New", Outcome = "completed" },
                            new() { Name = "Equal", Outcome = "skipped-equal" }, new() { Name = "Denied", Outcome = "failed", Error = "denied" },
                            new() { Name = "Unknown", Outcome = "VendorDisposition" }]
                });
            });
            using (model)
            {
                var vc = model.VersionControl;
                Assert.Equal(2, vc.MappedCount);
                vc.VcPush.Execute(null);
                Assert.Equal(new[] { "UPDATE", "CREATE", "SKIP", sync }, vc.SyncRows.Select(row => row.Outcome));
                Assert.Equal("denied", vc.SyncRows.Last().Error);
                Assert.Empty(vc.ElapsedLabel);
                Assert.Equal(language == AppLanguage.English ? "2 to synchronize · 1 to skip · preview errors: 1" : "将同步 2 · 跳过 1 · 预演错误 1", vc.SyncCounts);
                vc.VcDryRun = false;
                vc.VcPush.Execute(null);
                Assert.Equal(new[] { completed, completed, skipped, failed, other }, vc.SyncRows.Select(row => row.Outcome));
                Assert.Equal("VendorDisposition", vc.SyncRows.Last().RawOutcome);
                Assert.Equal("denied", vc.SyncRows.Single(row => row.Name == "Denied").Error);
                Assert.NotEmpty(vc.ElapsedLabel);
                Assert.Equal(Loc.Current.T("Project.SyncCounts", 2, 1, 1), vc.SyncCounts);
            }
        });
    }
}
