using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TiaMcp.Logic.Generation;
using TiaMcp.Tests.Shared;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>The Libraries page (ADR 0057): browsing, search, the AI switch through the operator session, and the demo library.</summary>
[Collection(WpfCollection.Name)]
public sealed class LibrariesPageTests(WpfContext wpf)
{
    private static readonly string PlanHash = new('d', 64);
    private static readonly IReadOnlyDictionary<string, string> NoText = new Dictionary<string, string>();
    private static Dictionary<string, string> Text(string en, string zh) => new() { ["en-US"] = en, ["zh-CN"] = zh };
    private static LibraryPin Pin(string name, string section, string type, string en = "", string zh = "")
        => new(name, section, type, en.Length == 0 ? NoText : Text(en, zh));
    private static LibraryBlock Plain(string name, string kind = "FB")
        => new("lib:line.parts/" + name, name, kind, "SCL", NoText, NoText, [Pin("Enable", "in", "Bool")], [], [], LibraryCallContract.None, false);

    private static readonly LibraryBlock Belt = new("lib:line.parts/FB_Belt", "FB_Belt", "FB", "SCL", Text("Belt with jam detection", "皮带机，带堵料检测"),
        Text("Starts and stops one belt. A jam switches the belt off until it is acknowledged.", "控制一条皮带的启停。堵料时停机，确认后才能再启动。"),
        [
            Pin("Enable", "in", "Bool", "Belt may run", "允许运行"),
            Pin("JamSensor", "in", "Bool", "1 = material at the sensor", "1 = 传感器处有料"),
            Pin("Ack", "in", "Bool", "Acknowledge a fault", "确认故障"),
            Pin("JamTime", "in", "Time", "How long material may stand still", "物料允许停留的时间"),
            Pin("Running", "out", "Bool", "Belt runs", "正在运行"),
            Pin("Fault", "out", "Bool", "Jam or drive fault", "堵料或驱动故障"),
            Pin("Drive", "inOut", "\"UDT_BeltDrive\"", "Drive data of this belt", "这条皮带的驱动数据"),
        ], ["FC_LimitSpeed", "UDT_BeltDrive"], ["FB_PlantAlarm"],
        new("Ack", "risingEdge", ["CyclicInterrupt"], [["Enable", "Ack"]], [("JamTime", "T#3S")]), true);

    private static ComponentLibrary Library(string id = "line.parts", bool enabled = true, params LibraryBlock[] blocks) => new(id, "1.2.0",
        Text("Conveyor parts", "输送线标准件"), "Company", @"C:\ProgramData\TIA MCP\standards\" + id + @"\1.2.0", enabled,
        blocks.Length != 0 ? blocks : [Belt, Plain("FC_LimitSpeed", "FC"), Plain("UDT_BeltDrive", "UDT")]);

    private sealed class Catalog(params ComponentLibrary[] libraries) : ILibraryCatalog
    {
        internal ComponentLibrary[] Libraries = libraries;
        internal LibraryIssue[] Issues = [];
        internal LibrarySwitchFault? Fault;
        internal Func<string, LibraryMatches>? OnSearch;
        internal Func<LibraryInventory>? OnRead;
        internal int Reads, ReadThread;
        public LibraryInventory Read()
        {
            Reads++; ReadThread = Environment.CurrentManagedThreadId;
            return OnRead?.Invoke() ?? new(Libraries, Issues, Fault);
        }
        public LibraryMatches Search(string query) => OnSearch?.Invoke(query) ?? Matches(Libraries, query);
        public void RepairSwitches() => throw new InvalidOperationException("not used");
        public void InstallDemo() => throw new InvalidOperationException("not used");
        public LibraryBlockSource? ReadSource(ComponentLibrary library, string block, CancellationToken token) => null;
        public IReadOnlyList<LibraryPick> ReadPicks() => [];
        public IReadOnlyList<LibraryPick> AddPick(string reference) => throw new InvalidOperationException("not used");
        public IReadOnlyList<LibraryPick> RemovePick(string reference) => throw new InvalidOperationException("not used");
        public IReadOnlyList<LibraryPick> ClearPicks() => throw new InvalidOperationException("not used");
        internal static LibraryMatches Matches(ComponentLibrary[] libraries, string query) => new(libraries.SelectMany(library => library.Blocks
            .Where(block => block.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(block => (library.Id + "@" + library.Version, block.Name)))
            .ToHashSet(), false);
    }

    /// <summary>An operator session that answers ManageStandardPackage against the fake catalog.</summary>
    private sealed class SwitchSession(Catalog catalog) : IMcpSessionClient
    {
        internal readonly List<IReadOnlyDictionary<string, object?>> Calls = [];
        internal bool HasTool = true;
        internal string? Key = "fixture", Refusal;
        internal bool DropAfterApply, Unconfirmed;
        public string? SessionKey => Key;
        public JsonObject State => new() { ["releaseKey"] = "21" };
        public JsonObject? ToolSchema(string tool)
        {
            if (!HasTool || tool != "ManageStandardPackage") return null;
            var properties = new JsonObject();
            foreach (string name in new[] { "action", "packageId", "version", "dryRun", "expectedPlanHash" }) properties[name] = new JsonObject();
            return new() { ["properties"] = properties };
        }
        public Task<JsonObject> CallAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken token = default)
        {
            Assert.Equal("ManageStandardPackage", tool);
            Calls.Add(new Dictionary<string, object?>(arguments));
            bool apply = arguments["dryRun"] is false, enable = (string?)arguments["action"] == "enable";
            if (apply && Refusal != null) return Task.FromResult(new JsonObject { ["ok"] = false, ["data"] = null,
                ["error"] = new JsonObject { ["code"] = "APPROVAL_DENIED", ["message"] = Refusal },
                ["meta"] = new JsonObject { ["execution"] = "not-started" } });
            if (apply) catalog.Libraries = catalog.Libraries
                .Select(item => item.Id == (string?)arguments["packageId"] ? item with { EnabledForAi = enable } : item).ToArray();
            if (apply && DropAfterApply) throw new IOException("The connection was closed.");
            return Task.FromResult(new JsonObject { ["ok"] = true, ["error"] = null, ["meta"] = new JsonObject(), ["data"] = new JsonObject {
                ["planHash"] = PlanHash, ["executed"] = apply && !Unconfirmed, ["enabledForAi"] = apply ? enable : !enable } });
        }
        internal event EventHandler? DetachedNow;
        public event EventHandler<JsonObject>? StateChanged { add { } remove { } }
        public event EventHandler? Detached { add => DetachedNow += value; remove => DetachedNow -= value; }
        internal void End() { Key = null; DetachedNow?.Invoke(this, EventArgs.Empty); }
        public Task<IReadOnlyList<OperatorSession>> DiscoverAsync(string releaseKey, CancellationToken token = default) => throw new NotSupportedException();
        public Task AttachAsync(OperatorSession session, CancellationToken token = default) => throw new NotSupportedException();
        public Task CreateAsync(string releaseKey, CancellationToken token = default) => throw new NotSupportedException();
        public Task DetachAsync() => Task.CompletedTask;
        public void CancelPending() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private void WithModel(ILibraryCatalog catalog, IMcpSessionClient? session, Action<LibrariesViewModel, WorkbenchActivity> test,
        AppLanguage language = AppLanguage.Chinese) => wpf.RunWithLanguage(language, () =>
        {
            using var activity = new WorkbenchActivity();
            using var model = new LibrariesViewModel(catalog, session == null ? null : new McpProjectClient(session), activity);
            test(model, activity);
        });

    private static void Show(LibrariesViewModel model) { model.SetShown(true); WpfContext.Complete(model.Reading); }
    private static string[] Names(LibrariesViewModel model) => model.Blocks!.Cast<LibraryBlockRow>().Select(row => row.Name).ToArray();

    private static void Execute(LibrariesViewModel model, TiaOpenness.Gui.Common.AsyncCommand command)
    {
        command.Execute(null);
        WpfContext.Settle(new Border(), () => !command.IsRunning);
        WpfContext.Complete(model.Reading);
    }

    [Fact]
    public void Blocks_are_grouped_before_data_types_and_the_read_leaves_the_UI_thread()
    {
        var catalog = new Catalog(Library(), Library("other.parts", false, Plain("FB_Other")));
        WithModel(catalog, null, (model, _) =>
        {
            Assert.False(model.IsEmpty);
            Show(model);
            Assert.NotEqual(Environment.CurrentManagedThreadId, catalog.ReadThread);
            Assert.False(model.Loading);
            Assert.Equal(["1.2.0 · Company · 2 个块，1 个类型", "1.2.0 · Company · 1 个块"], model.Libraries.Select(row => row.Summary));
            Assert.Equal(["AI 可用", "AI 停用"], model.Libraries.Select(row => row.AiState));
            Assert.Equal(["FB_Belt", "FC_LimitSpeed", "UDT_BeltDrive"], Names(model));
            Assert.Equal(["程序块", "数据类型"], model.Blocks!.Groups.Cast<System.Windows.Data.CollectionViewGroup>().Select(group => group.Name));
            Assert.Equal("FB_Belt", model.SelectedBlock!.Name);
            model.SelectedLibrary = model.Libraries[1];
            Assert.Equal(["FB_Other"], Names(model));
            Assert.False(model.EnabledForAi);
            // A read keeps the selection.
            Execute(model, model.Refresh);
            Assert.Equal("other.parts", model.SelectedLibrary!.Library.Id);
        });
    }

    [Fact]
    public void Selected_block_shows_its_pins_needs_and_call_notes()
    {
        WithModel(new Catalog(Library()), null, (model, _) =>
        {
            Show(model);
            var block = model.SelectedBlock!;
            Assert.Equal(["输入", "输入", "输入", "输入", "输出", "输出", "输入输出"], block.Pins.Select(pin => pin.Direction));
            Assert.Equal(("JamTime", "Time", "物料允许停留的时间"), (block.Pins[3].Name, block.Pins[3].Type, block.Pins[3].Comment));
            Assert.Equal(["FC_LimitSpeed", "UDT_BeltDrive"], block.Requires);
            Assert.Equal("库里没有，要自己准备：FB_PlantAlarm", block.Missing);
            Assert.Equal(["Ack 由 0 变 1 时启动。", "放在这类 OB 里调用：CyclicInterrupt。", "不要同时置位：Enable、Ack。", "建议值：JamTime = T#3S。"], block.Notes);
            Assert.True(block.InterfaceDiffers);
            Assert.StartsWith("lib:line.parts/FB_Belt", block.Details);
            // No pin of this block has a comment, so the table has no comment column.
            model.SelectedBlock = model.Blocks!.Cast<LibraryBlockRow>().Single(row => row.Name == "UDT_BeltDrive");
            Assert.Equal(0, model.SelectedBlock!.CommentColumn.Value);
            Loc.Current.Language = AppLanguage.English;
            Assert.Equal("UDT_BeltDrive", model.SelectedBlock!.Name);
            Assert.Equal("1.2.0 · Company · blocks: 2, types: 1", model.Libraries[0].Summary);
        });
    }

    [Fact]
    public void Search_narrows_libraries_and_blocks_and_clearing_it_restores_them()
    {
        WithModel(new Catalog(Library(), Library("other.parts", false, Plain("FB_Other"))), null, (model, _) =>
        {
            Show(model);
            model.Search = "other"; WpfContext.Complete(model.Searching);
            Assert.Equal("other.parts", Assert.Single(model.Libraries).Library.Id);
            Assert.Equal(["FB_Other"], Names(model));
            Assert.Equal("FB_Other", model.SelectedBlock!.Name);
            model.Search = "nothing"; WpfContext.Complete(model.Searching);
            Assert.Empty(model.Libraries);
            Assert.Empty(Names(model));
            Assert.Null(model.SelectedBlock);
            Assert.Equal("没有找到“nothing”。", model.SearchNote);
            Assert.True(model.HasLibraries);
            Assert.False(model.IsEmpty);
            model.Search = ""; WpfContext.Complete(model.Searching);
            Assert.Equal(2, model.Libraries.Count);
            Assert.False(model.HasSearchNote);
        });
    }

    [Fact]
    public void Overtaken_search_and_read_never_replace_the_newer_result()
    {
        using var gate = new ManualResetEventSlim();
        ComponentLibrary[] old = [Library()], current = [Library(blocks: Plain("FB_New"))];
        var catalog = new Catalog(old);
        catalog.OnSearch = query => { if (query == "Belt") gate.Wait(TimeSpan.FromSeconds(30)); return Catalog.Matches(catalog.Libraries, query); };
        WithModel(catalog, null, (model, _) =>
        {
            Show(model);
            model.Search = "Belt";
            var slow = model.Searching;
            model.Search = "Limit"; WpfContext.Complete(model.Searching);
            Assert.Equal(["FC_LimitSpeed"], Names(model));
            gate.Set(); WpfContext.Complete(slow);
            Assert.Equal(["FC_LimitSpeed"], Names(model));

            model.Search = ""; WpfContext.Complete(model.Searching);
            gate.Reset();
            catalog.OnRead = () => { gate.Wait(TimeSpan.FromSeconds(30)); return new(old, []); };
            model.SetShown(true);
            var slowRead = model.Reading;
            // The slow read already runs; the next one answers at once.
            WpfContext.Settle(new Border(), () => catalog.Reads == 2);
            catalog.OnRead = () => new(current, []);
            Show(model);
            Assert.Equal(["FB_New"], Names(model));
            gate.Set(); WpfContext.Complete(slowRead);
            Assert.Equal(["FB_New"], Names(model));
        });
    }

    [Fact]
    public void Leaving_or_closing_the_page_drops_a_running_read_and_a_save_refreshes_only_the_shown_page()
    {
        using var gate = new ManualResetEventSlim();
        var catalog = new Catalog(Library());
        catalog.OnRead = () => { gate.Wait(TimeSpan.FromSeconds(30)); return new(catalog.Libraries, []); };
        WithModel(catalog, null, (model, _) =>
        {
            model.SetShown(true);
            Assert.True(model.Loading);
            var running = model.Reading;
            model.SetShown(false);
            Assert.False(model.Loading);
            gate.Set(); WpfContext.Complete(running);
            Assert.False(model.HasLibraries);
            int reads = catalog.Reads;
            model.OnLibrarySaved(null, new("line.parts", "1.2.0"));
            Assert.Equal(reads, catalog.Reads);
            // The page reads when it is opened, so a package saved meanwhile is there.
            Show(model);
            Assert.True(model.HasLibraries);
            catalog.Libraries = [Library(), Library("saved.parts", true, Plain("FB_Saved"))];
            model.OnLibrarySaved(null, new("saved.parts", "1.2.0")); WpfContext.Complete(model.Reading);
            Assert.Equal(2, model.Libraries.Count);
            reads = catalog.Reads;
            model.Dispose();
            model.SetShown(true);
            model.OnLibrarySaved(null, new("line.parts", "1.2.0"));
            Assert.Equal(reads, catalog.Reads);
        });
    }

    [Fact]
    public void Switch_is_disabled_without_a_session_or_the_tool_and_says_what_to_do()
    {
        var catalog = new Catalog(Library());
        WithModel(catalog, null, (model, _) =>
        {
            Show(model);
            Assert.False(model.Switch.CanExecute(null));
            Assert.Equal(Loc.Current["Libraries.SwitchNeedsSession"], model.SwitchHint);
        });
        var session = new SwitchSession(catalog) { HasTool = false };
        WithModel(catalog, session, (model, _) =>
        {
            Show(model);
            Assert.False(model.Switch.CanExecute(null));
            Assert.Equal(Loc.Current["Libraries.SwitchNeedsTool"], model.SwitchHint);
            session.HasTool = true;
            Assert.True(model.Switch.CanExecute(null));
            Assert.Equal(Loc.Current["Libraries.SwitchHelp"], model.SwitchHint);
            var raised = new List<string?>();
            model.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            session.End(); WpfContext.Drain();
            Assert.Contains(nameof(model.SwitchHint), raised);
            Assert.False(model.Switch.CanExecute(null));
        });
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void Switch_previews_then_applies_with_the_plan_hash_and_shows_the_new_state()
    {
        var catalog = new Catalog(Library());
        var session = new SwitchSession(catalog);
        WithModel(catalog, session, (model, activity) =>
        {
            Show(model);
            Execute(model, model.Switch);
            Assert.Equal(2, session.Calls.Count);
            Assert.All(session.Calls, call => Assert.Equal(("disable", "line.parts", "1.2.0"),
                ((string)call["action"]!, (string)call["packageId"]!, (string)call["version"]!)));
            Assert.Equal(true, session.Calls[0]["dryRun"]);
            Assert.False(session.Calls[0].ContainsKey("expectedPlanHash"));
            Assert.Equal(false, session.Calls[1]["dryRun"]);
            Assert.Equal(PlanHash, session.Calls[1]["expectedPlanHash"]);
            Assert.False(model.EnabledForAi);
            Assert.Equal("AI 停用", model.SelectedLibrary!.AiState);
            Assert.False(model.HasFailure);
            Assert.Contains("输送线标准件", activity.Log);
        });
    }

    [Fact]
    public void Refused_switch_shows_the_reason_and_returns_to_the_stored_state()
    {
        var catalog = new Catalog(Library());
        var session = new SwitchSession(catalog) { Refusal = "The operator denied the request." };
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Render(catalog, session, 1360, 812, (window, host) =>
        {
            var view = (LibrariesView)window.FindName("LibrariesContent");
            var model = (LibrariesViewModel)view.DataContext;
            Assert.True(view.AiSwitch.IsChecked);
            UnifiedDesktopTests.ClickControl(view.AiSwitch);
            WpfContext.Settle(host, () => !model.Switch.IsRunning);
            Assert.Equal("开关没有更改：The operator denied the request.", view.FailureText.Text);
            Assert.Equal(Visibility.Visible, view.FailureNote.Visibility);
            Assert.True(view.AiSwitch.IsChecked);
            Assert.True(model.EnabledForAi);
            session.Refusal = null;
            UnifiedDesktopTests.ClickControl(view.AiSwitch);
            WpfContext.Settle(host, () => !model.Switch.IsRunning);
            Assert.False(view.AiSwitch.IsChecked);
            Assert.Equal(Visibility.Collapsed, view.FailureNote.Visibility);
        }));
    }

    [Fact]
    public void Empty_state_needs_a_finished_read_without_a_component_library()
    {
        var catalog = new Catalog { Issues = [new(@"C:\standards\broken\1.0.0", "Expected schemaVersion.")] };
        WithModel(catalog, null, (model, _) =>
        {
            Assert.False(model.IsEmpty);
            Show(model);
            Assert.True(model.IsEmpty);
            Assert.Equal(("Expected schemaVersion.", @"C:\standards\broken\1.0.0"), (model.Issues[0].Message, model.Issues[0].Location));
            catalog.Libraries = [Library()];
            Show(model);
            Assert.False(model.IsEmpty);
            // A read that fails keeps what is shown and says why.
            catalog.OnRead = () => throw new IOException("The bundle data directory is unavailable.");
            Show(model);
            Assert.True(model.HasLibraries);
            Assert.Equal("组件库读不了：The bundle data directory is unavailable.", model.Failure);
            catalog.OnRead = null;
            Show(model);
            Assert.False(model.HasFailure);
        });
    }

    internal static void WithStore(Action<string, LibraryCatalogService> test)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "libraries-page", Guid.NewGuid().ToString("N"));
        string standards = Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "content", "templates", "standards");
        try { test(Path.Combine(root, "user"), new(() => new StandardPackageStore(standards, Path.Combine(root, "user")))); }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Demo_library_installs_once_and_stays_off_for_the_AI() => WithStore((user, catalog) => WithModel(catalog, null, (model, activity) =>
    {
        Show(model);
        // The built-in standard package is not a component library.
        Assert.True(model.IsEmpty);
        Execute(model, model.InstallDemo);
        Assert.False(model.HasFailure, model.Failure);
        var demo = Assert.Single(model.Libraries);
        Assert.Equal("演示组件", demo.Title);
        Assert.Equal("1.1.0 · MIT · 5 个块，9 个类型", demo.Summary);
        Assert.False(demo.EnabledForAi);
        Assert.Contains("tiamcp.demo-components@1.1.0", File.ReadAllText(Path.Combine(user, "library-state.json")));
        Assert.Contains(Loc.Current["Libraries.DemoInstalled"], activity.Log);
        Execute(model, model.InstallDemo);
        Assert.Equal("没有生成演示组件包：The demo component package is already installed.", model.Failure);
        Assert.Single(model.Libraries);

        model.Search = "motor"; WpfContext.Complete(model.Searching);
        Assert.Equal(["FB_MotorDol", "UDT_MotorDolHmi", "UDT_MotorDolStatus"], Names(model));
        var motor = model.SelectedBlock!;
        Assert.Equal(["Permit", "Feedback", "Overload", "CycleMs", "FeedbackTimeoutMs", "Run"], motor.Pins.Select(pin => pin.Name));
        Assert.Equal(("输出", "Bool"), (motor.Pins[^1].Direction, motor.Pins[^1].Type));
    }));

    [Fact]
    public void An_older_demo_library_offers_its_update() => WithStore((user, catalog) => WithModel(catalog, null, (model, activity) =>
    {
        Show(model);
        Assert.False(model.DemoOutdated);
        Execute(model, model.InstallDemo);
        Assert.False(model.DemoOutdated);
        // The same package under an older version number.
        string folder = Path.Combine(user, "tiamcp.demo-components"), manifest = Path.Combine(folder, "1.0.0", "package.json");
        Directory.Move(Path.Combine(folder, "1.1.0"), Path.Combine(folder, "1.0.0"));
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"version\":\"1.1.0\"", "\"version\":\"1.0.0\"", StringComparison.Ordinal));
        Execute(model, model.Refresh);
        Assert.True(model.DemoOutdated);
        Assert.Contains("1.1.0", model.DemoNote, StringComparison.Ordinal);
        Execute(model, model.InstallDemo);
        Assert.False(model.HasFailure, model.Failure);
        Assert.False(model.DemoOutdated);
        // The changed version number makes it an edited package, which is kept next to the new one.
        Assert.Equal(["1.0.0", "1.1.0"], model.Libraries.Select(library => library.Summary[..5]).Order(StringComparer.Ordinal));
        Assert.Contains(Loc.Current["Libraries.DemoUpdated"], activity.Log);
    }));

    [Fact]
    public void Default_catalog_finds_the_shipped_standards_from_the_workbench_directory()
        => Assert.DoesNotContain(new LibraryCatalogService().Read().Libraries, library => library.Id == "tiamcp.basic");

    [Fact]
    public void Unreadable_package_is_listed_next_to_the_readable_libraries() => WithStore((user, catalog) =>
    {
        catalog.InstallDemo();
        string broken = Path.Combine(user, "broken.parts", "1.0.0");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "package.json"), "{}");
        var inventory = catalog.Read();
        Assert.Equal("tiamcp.demo-components", Assert.Single(inventory.Libraries).Id);
        var issue = Assert.Single(inventory.Issues);
        Assert.Equal(broken, issue.Location);
        Assert.NotEmpty(issue.Message);
        File.WriteAllText(Path.Combine(user, "library-state.json"), "{}");
        Assert.True(catalog.Read().SwitchFault!.Damaged);
        Assert.Single(catalog.Read().Issues);
    });

    [Theory, InlineData(false), InlineData(true)]
    public void Change_without_a_confirmed_result_says_so_and_shows_the_state_read_now(bool answered)
    {
        var catalog = new Catalog(Library());
        var session = new SwitchSession(catalog) { DropAfterApply = !answered, Unconfirmed = answered };
        WithModel(catalog, session, (model, activity) =>
        {
            Show(model);
            Execute(model, model.Switch);
            Assert.Equal(Loc.Current.T("Libraries.SwitchUncertain", answered ? Loc.Current["Libraries.SwitchNotApplied"] : "The connection was closed.")
                + "\n" + Loc.Current["Libraries.SwitchReadNow"], model.Failure);
            Assert.DoesNotContain(Loc.Current.T("Libraries.SwitchFailed", ""), activity.Log);
            Assert.False(model.EnabledForAi);
            // Without a new read the page claims no fresh state.
            catalog.OnRead = () => throw new IOException("disk");
            Execute(model, model.Switch);
            Assert.DoesNotContain(Loc.Current["Libraries.SwitchReadNow"], model.Failure);
            Assert.Contains(Loc.Current.T("Libraries.ReadFailed", "disk"), model.Failure);
        });
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Damaged_switch_file_is_repaired_in_the_page_and_leaves_every_library_off(bool withLibrary) => WithStore((user, catalog) =>
    {
        if (withLibrary) InstallParts(user);
        Directory.CreateDirectory(user);
        File.WriteAllText(Path.Combine(user, "library-state.json"), "damaged");
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Render(catalog, null, 1360, 812, (window, host) =>
        {
            var view = (LibrariesView)window.FindName("LibrariesContent");
            var model = (LibrariesViewModel)view.DataContext;
            Assert.Equal(!withLibrary, model.IsEmpty);
            Assert.Equal(Visibility.Visible, view.SwitchFaultNote.Visibility);
            Assert.Equal(Visibility.Collapsed, view.IssuesNote.Visibility);
            Assert.Equal(Loc.Current["Libraries.SwitchFileDamaged"], view.SwitchFaultText.Text);
            UnifiedDesktopTests.ClickControl(view.RepairButton);
            WpfContext.Settle(host, () => !model.RepairSwitches.IsRunning);
            Assert.False(model.HasFailure, model.Failure);
            Assert.Equal(Visibility.Collapsed, view.SwitchFaultNote.Visibility);
            Assert.All(model.Libraries, row => Assert.False(row.EnabledForAi));
            Assert.Equal(withLibrary ? 1 : 0, model.Libraries.Count);
            if (withLibrary) return;
            Execute(model, model.InstallDemo);
            Assert.False(Assert.Single(model.Libraries).EnabledForAi);
        }));
    });

    [Fact]
    public void Locked_switch_file_keeps_its_reason_and_offers_no_repair() => WithStore((user, catalog) => WithModel(catalog, null, (model, _) =>
    {
        InstallParts(user);
        string state = Path.Combine(user, "library-state.json");
        File.WriteAllText(state, """{"disabled":[],"schemaVersion":1}""");
        using (new FileStream(state, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Show(model);
            Assert.True(model.HasSwitchFault);
            Assert.False(model.CanRepairSwitches);
            Assert.Equal(Loc.Current.T("Libraries.SwitchFileUnreadable", catalog.Read().SwitchFault!.Message), model.SwitchFault);
            Assert.Contains("library-state.json", model.SwitchFault);
            Assert.False(model.EnabledForAi);
            Execute(model, model.RepairSwitches);
            Assert.StartsWith("没有修复：", model.Failure);
        }
        Show(model);
        Assert.False(model.HasSwitchFault);
        Assert.True(model.EnabledForAi);
    }));

    [Fact]
    public void Failed_search_is_cleared_by_the_next_one_that_works()
    {
        var catalog = new Catalog(Library());
        catalog.OnSearch = query => query == "bad" ? throw new IOException("busy") : Catalog.Matches(catalog.Libraries, query);
        WithModel(catalog, null, (model, _) =>
        {
            Show(model);
            model.Search = "bad"; WpfContext.Complete(model.Searching);
            Assert.Equal("搜索没有成功：busy", model.Failure);
            model.Search = "Belt"; WpfContext.Complete(model.Searching);
            Assert.False(model.HasFailure);
            model.Search = "bad"; WpfContext.Complete(model.Searching);
            Assert.True(model.HasFailure);
            model.Search = ""; WpfContext.Complete(model.Searching);
            Assert.False(model.HasFailure);
        });
    }

    /// <summary>A real package in the store: an FB with declared pins, comments and a call contract, and an FC that returns a value.</summary>
    private static void InstallParts(string user)
    {
        string basic = Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "content", "templates", "standards", "tiamcp.basic");
        string folder = Path.Combine(user, "line.parts", "1.2.0");
        Directory.CreateDirectory(folder);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(basic, "package.json")))!.AsObject();
        string releases = manifest["targets"]!["releases"]!.ToJsonString();
        manifest["kind"] = "componentLibrary"; manifest["id"] = "line.parts"; manifest["version"] = "1.2.0";
        // Two tags that differ only in case are valid in a package.
        manifest["title"] = new JsonObject { ["en-US"] = "Line parts", ["zh-CN"] = "产线部件", ["zh-cn"] = "重复" };
        manifest["targets"]!["hmi"] = new JsonArray();
        manifest["parts"] = new JsonObject { ["library"] = "library.json" };
        File.WriteAllText(Path.Combine(folder, "FB_Lift.scl"), """
            FUNCTION_BLOCK "FB_Lift"
            VERSION : 1.0
            VAR_INPUT
                Start : Bool;
                Speed : Int := 5;
            END_VAR
            VAR_OUTPUT
                Busy : Bool;
            END_VAR
            VAR_IN_OUT
                Drive : "UDT_Missing";
            END_VAR
            BEGIN
                #Busy := #Start;
            END_FUNCTION_BLOCK
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(folder, "FC_Sum.scl"), """
            FUNCTION "FC_Sum" : Int
            VERSION : 1.0
            VAR_INPUT
                A : Int;
            END_VAR
            BEGIN
                #FC_Sum := #A;
            END_FUNCTION
            """.ReplaceLineEndings("\n"));
        Save("library.json", JsonNode.Parse($$"""
            {"types":[
              {"id":"fb.lift","kind":"FB","version":"1.0.0","title":{"en-US":"Lift","zh-CN":"提升机"},"description":{"en-US":"One lift"},
               "interface":{"in":[{"name":"Start","type":"Bool","role":"Start","comment":{"en-US":"Go","zh-CN":"启动"} },
                 {"name":"Speed","type":"Int","role":"Speed"}],"out":[{"name":"Busy","type":"Bool","role":"Busy"}],
                 "inOut":[{"name":"Drive","type":"UDT_Missing","role":"Drive"}]},
               "callContract":{"trigger":{"pin":"Start","kind":"risingEdge"},"requiredObClasses":["ProgramCycle"],
                 "mutuallyExclusivePins":[["Start","Speed"]],"recommendedDefaults":{"Speed":"5"} },
               "simulation":{"components":[{"kind":"feedback","command":{"pin":"Busy"},"feedback":{"pin":"Start"} }]},
               "hardwareMatch":[{"orderNumberPrefix":"6SL3210"}],
               "implementations":[{"releases":{{releases}},"kind":"sclSource","files":["FB_Lift.scl"]}]},
              {"id":"fc.sum","kind":"FC","version":"1.0.0","interface":{"in":[{"name":"Other","type":"Int","role":"Other"}]},
               "implementations":[{"releases":{{releases}},"kind":"sclSource","files":["FC_Sum.scl"]}]}],
             "libraries":[]}
            """)!);
        File.Copy(Path.Combine(basic, "LICENSE"), Path.Combine(folder, "LICENSE"));
        manifest["files"] = new JsonArray(new[] { "FB_Lift.scl", "FC_Sum.scl", "LICENSE", "library.json" }.Select(name => (JsonNode)new JsonObject {
            ["path"] = name, ["sha256"] = CanonicalJson.HashBytes(File.ReadAllBytes(Path.Combine(folder, name))) }).ToArray());
        Save("package.json", manifest);

        void Save(string name, JsonNode value) =>
            File.WriteAllBytes(Path.Combine(folder, name), CanonicalJson.Encode(CanonicalJson.Parse(value.ToJsonString())));
    }

    [Fact]
    public void Card_of_a_real_package_maps_comments_return_value_missing_parts_warning_and_call_contract() => WithStore((user, catalog) =>
    {
        InstallParts(user);
        var inventory = catalog.Read();
        Assert.Empty(inventory.Issues);
        var library = Assert.Single(inventory.Libraries);
        Assert.Contains(library.Title["zh-CN"], new[] { "产线部件", "重复" });
        Assert.Equal(("MIT", true), (library.License, library.EnabledForAi));
        var lift = library.Blocks.Single(block => block.Name == "FB_Lift");
        Assert.Equal(("lib:line.parts/FB_Lift", "FB", "提升机", "One lift"), (lift.Reference, lift.Kind, lift.Title["zh-CN"], lift.Description["en-US"]));
        Assert.Equal([("Start", "in"), ("Speed", "in"), ("Busy", "out"), ("Drive", "inOut")], lift.Pins.Select(pin => (pin.Name, pin.Section)));
        Assert.Equal("启动", lift.Pins[0].Comment["zh-CN"]);
        Assert.Empty(lift.Pins[1].Comment);
        Assert.Equal(["UDT_Missing"], lift.Missing);
        Assert.False(lift.InterfaceDiffers);
        Assert.Equal(("Start", "risingEdge"), (lift.Contract.TriggerPin, lift.Contract.TriggerKind));
        Assert.Equal(["ProgramCycle"], lift.Contract.ObClasses);
        Assert.Equal(["Start", "Speed"], Assert.Single(lift.Contract.ExclusivePins));
        Assert.Equal(("Speed", "5"), Assert.Single(lift.Contract.Defaults));
        var sum = library.Blocks.Single(block => block.Name == "FC_Sum");
        Assert.True(sum.InterfaceDiffers);
        Assert.Equal([("A", "in", "Int"), ("", "return", "Int")], sum.Pins.Select(pin => (pin.Name, pin.Section, pin.Type)));
        Assert.Same(LibraryCallContract.None, sum.Contract);
    });

    [Fact]
    public void Page_follows_navigation_and_every_row_and_control_has_a_name()
    {
        var catalog = new Catalog(Library());
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Render(catalog, null, 1360, 812, (window, host) =>
        {
            var view = (LibrariesView)window.FindName("LibrariesContent");
            var rows = DesktopCapture.Descendants<ListBoxItem>(view).Select(AutomationProperties.GetName).ToArray();
            Assert.Contains("输送线标准件 · 1.2.0 · Company · 2 个块，1 个类型 · AI 可用", rows);
            Assert.Contains("FB FB_Belt · 皮带机，带堵料检测", rows);
            Assert.Contains("UDT UDT_BeltDrive", rows);
            Assert.Equal(Loc.Current["Libraries.Switch"], UIElementAutomationPeer.CreatePeerForElement(view.AiSwitch)!.GetName());
            Assert.Equal(Loc.Current["Libraries.SwitchNeedsSession"], AutomationProperties.GetHelpText(view.AiSwitch));
            Assert.False(view.AiSwitch.IsEnabled);
            Assert.Equal(Visibility.Collapsed, view.EmptyPage.Visibility);
            int reads = catalog.Reads;
            window.Navigate("Log"); window.Navigate("Libraries");
            WpfContext.Complete(((LibrariesViewModel)view.DataContext).Reading);
            Assert.Equal(reads + 1, catalog.Reads);
        }));
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Render(new Catalog(), null, 1360, 812, (window, host) =>
        {
            var view = (LibrariesView)window.FindName("LibrariesContent");
            Assert.Equal(Visibility.Visible, view.EmptyPage.Visibility);
            Assert.Equal(Visibility.Collapsed, view.PanesScroll.Visibility);
            string copied = "";
            view.CopyText = text => copied = text;
            var copy = DesktopCapture.Descendants<Button>(view.SiemensList).First(button => AutomationProperties.GetName(button).Contains("LGF"));
            Assert.Equal("复制编号 LGF 109479728", AutomationProperties.GetName(copy));
            UnifiedDesktopTests.ClickControl(copy);
            Assert.Equal("109479728", copied);
        }));
    }

    private static void Render(ILibraryCatalog catalog, IMcpSessionClient? session, int width, int height, Action<MainWindow, Border> test)
    {
        var fake = new FakeProjectClient();
        IProjectClient client = session == null ? fake : new McpProjectClient(session);
        var model = new MainViewModel(client, new FakeDialogService(), versionControl: fake, libraries: catalog);
        var window = new MainWindow(model, false, FeaturePageFixtures.Approvals(false), new FeaturePageFixtures.Diagnostics());
        try
        {
            window.Navigate("Libraries");
            WpfContext.Complete(model.Libraries.Reading);
            var host = WorkbenchRenderTests.CreateHost(window, width, height);
            WpfContext.Settle(host);
            test(window, host);
        }
        finally { window.Close(); WpfContext.Drain(); }
    }

    private static LibraryInventory DemoData(LibraryCatalogService store)
    {
        store.InstallDemo();
        return new([Library(), .. store.Read().Libraries], []);
    }

    /// <summary>Lays the page out in every language, theme and width; TIA_WORKBENCH_RENDER_DIR also keeps the pictures.</summary>
    [Theory]
    [InlineData(1360, 812)]
    [InlineData(1024, 640)]
    public void Filled_empty_and_issue_states_fit_every_language_theme_and_width(int width, int height) => WithStore((_, store) =>
    {
        string? render = Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR");
        string? output = string.IsNullOrWhiteSpace(render) ? null : Path.Combine(Path.GetFullPath(render), "libraries");
        if (output != null) Directory.CreateDirectory(output);
        var filled = new Catalog([.. DemoData(store).Libraries]);
        var issues = new Catalog(filled.Libraries) { Issues = [new(@"C:\ProgramData\TIA MCP\standards\old.parts\0.9.0",
            "File sources/plc/FB_Lift.scl does not match its recorded hash.")] };
        var damaged = new Catalog { Fault = new(@"C:\ProgramData\TIA MCP\standards\library-state.json", "damaged", true) };
        foreach (var language in new[] { AppLanguage.Chinese, AppLanguage.English })
        // A theme changes no layout; without a render directory the plain and the double text size cover it.
        foreach (string look in output == null ? new[] { "Light", "Text200" } : ["Light", "Dark", "HighContrast", "Text200"])
        foreach (var (name, catalog, session) in new (string, Catalog, IMcpSessionClient?)[] { ("filled", filled, new SwitchSession(filled)),
            ("demo", filled, null), ("damaged", damaged, null), ("issues", issues, null), ("empty", new Catalog(), null) })
            wpf.RunWithLanguage(language, () =>
            {
                using var trace = new BindingPathTests.BindingTrace();
                var previous = ThemeManager.Current.Theme;
                ThemeManager.Current.HighContrastOverride = look == "HighContrast";
                ThemeManager.Current.Theme = look == "Dark" ? AppTheme.Dark : AppTheme.Light;
                string context = $"{name}-{(language == AppLanguage.Chinese ? "zh" : "en")}-{look.ToLowerInvariant()}-{width}x{height}";
                try
                {
                    Render(catalog, session, width, height, (window, host) =>
                    {
                        var view = (LibrariesView)window.FindName("LibrariesContent");
                        if (look == "Text200")
                        {
                            foreach (string key in new[] { "Caption", "Control", "SmallTitle", "Section", "Title", "Subtitle", "Heading" })
                                host.Resources["Ui.FontSize." + key] = (double)Application.Current.FindResource("Ui.FontSize." + key) * 2;
                            WpfContext.Settle(host);
                        }
                        if (name == "demo")
                        {
                            view.LibraryList.SelectedIndex = 1;
                            WpfContext.Settle(host);
                            Assert.Equal("FB_AnalogIn", view.BlockName.Text);
                            // The absent comment column takes no room, and its heading does not wrap into the others.
                            Assert.True(view.PinHeader.ActualHeight < 48, context + ": " + view.PinHeader.ActualHeight);
                        }
                        bool narrow = width < 1200;
                        if (name is not ("empty" or "damaged"))
                        {
                            var libraries = view.PackagesPane.TranslatePoint(new Point(0, view.PackagesPane.ActualHeight), host);
                            var blocks = view.CardsPane.TranslatePoint(new Point(), host);
                            Assert.True(narrow ? blocks.Y >= libraries.Y : blocks.Y < libraries.Y, context + ": blocks at " + blocks);
                            Assert.True(view.DetailPane.ActualWidth >= 480, context + ": details " + view.DetailPane.ActualWidth);
                            Assert.True(view.LibraryList.ActualHeight >= 60 && view.BlockList.ActualHeight >= 100, context + ": lists too low");
                        }
                        foreach (var button in DesktopCapture.Descendants<ButtonBase>(view).Where(item => item.ActualWidth > 0))
                            Assert.True(button.ActualHeight >= 24 && button.ActualWidth >= 24, context + ": " + button);
                        if (output != null) WorkbenchRenderTests.SaveRender(host, Path.Combine(output, context + ".png"), width, height);
                    });
                }
                catch (TimeoutException error) { throw new InvalidOperationException(context + ": " + error.Message, error); }
                finally { ThemeManager.Current.HighContrastOverride = null; ThemeManager.Current.Theme = previous; }
                Assert.True(string.IsNullOrWhiteSpace(trace.Text), context + ": " + trace.Text);
            });
    });
}
