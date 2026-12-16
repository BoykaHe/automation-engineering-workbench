using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TiaMcp.Logic.Generation;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>The pick list of the Libraries page and the comparison with a library block.</summary>
[Collection(WpfCollection.Name)]
public sealed class LibraryToolsTests(WpfContext wpf)
{
    private const string Conveyor = "lib:line.conveyor/FB_Conveyor", Limit = "lib:line.conveyor/FC_LimitSpeed";

    private void WithPage(Action<LibrariesViewModel, LibraryCatalogService, string> test, IMcpSessionClient? session = null, Dialogs? dialogs = null,
        ProjectCompareBlock? project = null) => LibrariesPageTests.WithStore((user, store) => wpf.RunWithLanguage(AppLanguage.Chinese, () =>
        {
            LibraryProgramTests.Install(user);
            using var activity = new WorkbenchActivity();
            using var model = new LibrariesViewModel(store, session == null ? null : new McpProjectClient(session), activity, dialogs, () => project);
            model.SetShown(true);
            WpfContext.Complete(model.Reading);
            test(model, store, user);
        }));

    private static void Select(LibrariesViewModel model, string block) =>
        model.SelectedBlock = model.Blocks!.Cast<LibraryBlockRow>().Single(row => row.Name == block);

    private static void Execute(AsyncCommand command)
    {
        Assert.True(command.CanExecute(null));
        command.Execute(null);
        WpfContext.Settle(new Border(), () => !command.IsRunning);
    }

    private static string[] ForAi(string user) =>
        (StandardPackageStore.PendingForSession(user)?["pending"] as JsonArray ?? []).Select(item => (string)item!).ToArray();

    [Fact]
    public void Picked_blocks_are_what_the_next_session_state_gives_the_AI() => WithPage((model, _, user) =>
    {
        Assert.False(model.HasPicks);
        Select(model, "FB_Conveyor");
        Assert.Equal("加入待用", model.PickLabel);
        Execute(model.TogglePick);
        Assert.Equal("移出待用", model.PickLabel);
        Select(model, "FC_LimitSpeed");
        Execute(model.TogglePick);
        Assert.Equal([Conveyor, Limit], ForAi(user));
        Assert.Equal(["FB_Conveyor", "FC_LimitSpeed"], model.Picks.Select(pick => pick.Name));
        Assert.All(model.Picks, pick => Assert.False(pick.HasState));
        Assert.Equal("待用清单（2/16）", model.PickTitle);
        // The row and the button of the selected block take it out; the order of the others stays.
        Execute(model.Picks[0].Remove);
        Assert.Equal([Limit], ForAi(user));
        Execute(model.TogglePick);
        Assert.Empty(ForAi(user));
        Assert.Equal("加入待用", model.PickLabel);
        Execute(model.TogglePick);
        Execute(model.ClearPicks);
        Assert.False(model.HasPicks);
        Assert.Empty(ForAi(user));
        Assert.False(model.HasFailure, model.Failure);
    });

    [Fact]
    public void Pick_that_the_AI_does_not_get_says_why() => WithPage((model, store, user) =>
    {
        Select(model, "FB_Conveyor");
        Execute(model.TogglePick);
        var packages = new StandardPackageStore(Path.Combine(Path.GetDirectoryName(user)!, "repository"), user);
        Switch("disable");
        Execute(model.Refresh);
        Assert.Equal("不可用：这个库已停用或移除", Assert.Single(model.Picks).State);
        Assert.Equal(Loc.Current["Libraries.PickLibraryOff"], model.PickHint);
        Assert.Empty(ForAi(user));
        Switch("enable");
        Execute(model.Refresh);
        Assert.False(Assert.Single(model.Picks).HasState);
        Assert.Equal([Conveyor], ForAi(user));
        Assert.Equal("未发给 AI：清单太长", new LibraryPickRow(new(Conveyor, LibraryPickState.NotSent), () => Task.CompletedTask).State);

        void Switch(string action)
        {
            var preview = packages.Manage(action, "line.conveyor", "1.0.0", "", "", "", "", true, "");
            packages.Manage(action, "line.conveyor", "1.0.0", "", "", "", "", false, (string)preview["planHash"]!);
        }
    });

    // The block is only in one of two installed versions; which one is on decides what the AI gets.
    [Theory, InlineData(true), InlineData(false)]
    public void Pick_counts_only_if_a_version_that_is_on_has_the_block(bool dropped) => WithPage((model, store, user) =>
    {
        Select(model, "FB_Conveyor");
        Execute(model.TogglePick);
        AddVersion(user, "2.0.0", "fb.conveyor");
        // An upgrade that dropped the block is on alone, or both versions are on.
        File.WriteAllText(Path.Combine(user, "library-state.json"), "{\"disabled\":[" + (dropped ? "\"line.conveyor@1.0.0\"" : "")
            + "],\"pending\":[\"" + Conveyor + "\"],\"schemaVersion\":2}");
        Execute(model.Refresh);
        Assert.Equal(dropped ? [] : [Conveyor], ForAi(user));
        Assert.Equal(dropped ? "不可用：已启用的版本里没有这个块" : "", Assert.Single(model.Picks).State);
    });

    [Fact]
    public void Pick_of_a_library_that_cannot_be_read_says_so() => WithPage((model, _, user) =>
    {
        Select(model, "FB_Conveyor");
        Execute(model.TogglePick);
        File.WriteAllText(Path.Combine(user, "line.conveyor", "1.0.0", "desktop.ini"), "");
        Execute(model.Refresh);
        Assert.Equal("不可用：这个库读不出来，可能已损坏", Assert.Single(model.Picks).State);
        Assert.Empty(ForAi(user));
    });

    // A copy of the package under another version without one of its types.
    private static void AddVersion(string user, string version, string without)
    {
        string from = Path.Combine(user, "line.conveyor", "1.0.0"), to = Path.Combine(user, "line.conveyor", version);
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        var library = JsonNode.Parse(File.ReadAllText(Path.Combine(to, "library.json")))!;
        var types = library["types"]!.AsArray();
        types.Remove(types.Single(type => (string?)type!["id"] == without));
        Save("library.json", library);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(to, "package.json")))!;
        manifest["version"] = version;
        manifest["files"]!.AsArray().Single(file => (string?)file!["path"] == "library.json")!["sha256"] =
            CanonicalJson.HashBytes(File.ReadAllBytes(Path.Combine(to, "library.json")));
        Save("package.json", manifest);

        void Save(string name, JsonNode value) =>
            File.WriteAllBytes(Path.Combine(to, name), CanonicalJson.Encode(CanonicalJson.Parse(value.ToJsonString())));
    }

    [Fact]
    public void Picks_beyond_the_size_the_AI_gets_are_marked() => WithPage((model, store, user) =>
    {
        foreach (var row in model.Blocks!.Cast<LibraryBlockRow>().ToArray()) store.AddPick(row.Block.Reference);
        Execute(model.Refresh);
        var sent = ForAi(user);
        Assert.Equal(sent, model.Picks.Where(pick => !pick.HasState).Select(pick => pick.Reference));
        Assert.Equal(model.Blocks!.Cast<LibraryBlockRow>().Count(), model.Picks.Count);
    });

    [Fact]
    public void Full_list_and_a_damaged_file_refuse_with_a_sentence() => WithPage((model, _, user) =>
    {
        Select(model, "FB_Conveyor");
        string state = Path.Combine(user, "library-state.json");
        File.WriteAllText(state, "{\"disabled\":[],\"pending\":[" + string.Join(",", Enumerable.Range(1, 16).Select(i => "\"lib:line.other/FB_" + i + "\""))
            + "],\"schemaVersion\":2}");
        Execute(model.Refresh);
        Assert.Equal(16, model.Picks.Count);
        Assert.False(model.TogglePick.CanExecute(null));
        Assert.Equal("待用清单最多 16 个块，先移出一个。", model.PickHint);
        File.WriteAllText(state, "damaged");
        Execute(model.ClearPicks);
        Assert.StartsWith("待用清单没有更改：", model.Failure);
        Assert.Equal("damaged", File.ReadAllText(state));
    });

    /// <summary>Records the file question and what the dialog would show.</summary>
    private sealed class Dialogs : IDialogService
    {
        internal string? File;
        internal LibraryCompareViewModel? Shown;
        public int? PickPortalProcess(IReadOnlyList<TiaOpenness.Contracts.Models.PortalProcessInfo> processes) => null;
        public DialogResult ShowMessage(string text, string caption, DialogButtons buttons, DialogIcon icon) => DialogResult.Cancel;
        public string[]? OpenFiles(string title, string filter, bool multiselect = false) => File == null ? null : [File];
        public string? OpenFolder(string title) => null;
        public void ShowLibraryCompare(LibraryCompareViewModel model) => Shown = model;
    }

    /// <summary>An operator session that answers the comparison with a reply in the shape of the tool.</summary>
    private sealed class CompareSession : IMcpSessionClient
    {
        internal readonly List<IReadOnlyDictionary<string, object?>> Calls = [];
        internal bool HasTool = true;
        internal string? Key = "fixture", Refusal;
        internal Func<Task>? Wait;
        /// <summary>Answers instead of the fixed reply; gets the arguments of the call.</summary>
        internal Func<IReadOnlyDictionary<string, object?>, JsonObject>? Answer;
        public string? SessionKey => Key;
        public JsonObject State => new() { ["releaseKey"] = "21" };
        public JsonObject? ToolSchema(string tool) => HasTool && tool == "ComparePlcBlockWithLibrary" ? new() { ["properties"] = new JsonObject() } : null;
        public async Task<JsonObject> CallAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken token = default)
        {
            Assert.Equal("ComparePlcBlockWithLibrary", tool);
            Calls.Add(new Dictionary<string, object?>(arguments));
            if (Wait != null) await Wait();
            return Refusal != null
                ? new() { ["ok"] = false, ["data"] = null, ["meta"] = new JsonObject { ["execution"] = "not-started" },
                    ["error"] = new JsonObject { ["code"] = "INVALID_ARGUMENT", ["message"] = Refusal } }
                : new() { ["ok"] = true, ["error"] = null, ["meta"] = new JsonObject(), ["data"] = Answer?.Invoke(arguments) ?? Reply() };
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

    // The fields and identifiers of LibraryBlockComparison.Compare, with the messages it writes.
    private static JsonObject Reply() => JsonNode.Parse("""
        {"library":{"ref":"lib:line.conveyor/FB_Conveyor","name":"FB_Conveyor","kind":"FB","version":"1.0.0"},
         "block":{"blockName":"FB_Belt7","blockType":"FB","format":"SimaticML","language":"SCL"},"blockTypeMatches":true,
         "interfaceGaps":{"compared":true,"truncated":false,"gaps":[
           {"kind":"missing","pin":"SpeedSetpoint","librarySection":"in","libraryType":"Real"},
           {"kind":"missing","pin":"JamTimer","librarySection":"static","libraryType":"TON_TIME"},
           {"kind":"typeDiffers","pin":"ActualSpeed","librarySection":"out","blockSection":"out","libraryType":"Real","blockType":"Int"},
           {"kind":"directionDiffers","pin":"Drive","librarySection":"inOut","blockSection":"in","libraryType":"UDT_Drive","blockType":"UDT_Drive"},
           {"kind":"defaultDiffers","pin":"Stop","librarySection":"in","blockSection":"in","libraryDefault":"TRUE","blockDefault":"FALSE"},
           {"kind":"extra","pin":"Mode","blockSection":"in","blockType":"Int"}]},
         "metrics":{"library":{"maxNesting":2,"sourceLines":120},"block":{"maxNesting":5,"sourceLines":340}},
         "stateMachines":{"library":[],"block":[{"variable":"#Step","deadSteps":["40","50"],"deadEnds":["90"],"undefinedTargets":[]}]},
         "optimizations":[
           {"id":"compare-pin-missing","symbol":"SpeedSetpoint","message":"The library block has in pin SpeedSetpoint : Real."},
           {"id":"compare-dead-step","symbol":"#Step","message":"State 40 of #Step is never entered."},
           {"id":"compare-nesting","message":"Control structures nest 5 deep here and 2 deep in the library block."},
           {"id":"guide-absolute-address","symbol":"%M10.0","network":2,"message":"FB FB_Belt7 uses the absolute address %M10.0."},
           {"id":"guide-absolute-address","symbol":"%M10.0","network":5,"message":"FB FB_Belt7 uses the absolute address %M10.0."},
           {"id":"guide-structured-by-value","symbol":"Drive","message":"Input parameter Drive of FB FB_Belt7 has a structured type."}],
         "optimizationsTruncated":false,"notRun":[{"part":"stateMachines.library","reason":"No SCL network; CASE state machines are read from SCL only."}]}
        """)!.AsObject();

    [Fact]
    public void Reply_becomes_a_short_list_in_the_interface_language() => wpf.RunWithLanguage(AppLanguage.Chinese, () =>
    {
        var comparison = LibraryComparison.From(Reply());
        Assert.Equal("FB_Belt7 与 FB_Conveyor 的接口有 6 处不同。", comparison.Summary);
        Assert.Equal(["缺少的引脚", "类型不同", "方向不同", "初始值不同", "多出的引脚", "可以改进", "没有对比"], comparison.Sections.Select(s => s.Heading));
        Assert.Equal(["SpeedSetpoint：Real（输入）", "JamTimer：TON_TIME（静态变量）"], comparison.Sections[0].Lines);
        Assert.Equal(["ActualSpeed：库里 Real，这里 Int"], comparison.Sections[1].Lines);
        Assert.Equal(["Drive：库里 输入输出，这里 输入"], comparison.Sections[2].Lines);
        Assert.Equal(["#Step：进入不了的步 40、50", "#Step：离开不了的步 90", "嵌套 5 层，库块 2 层；把内层分支拆开。",
            "绝对地址 %M10.0 改用符号。（网络 2、网络 5）", "结构 Drive 改用 InOut 传递，避免每次调用都复制。"], comparison.Sections[5].Lines);
        // A point this version does not know keeps the service's own sentence.
        var unknown = Reply();
        unknown["optimizations"]!.AsArray().Add(new JsonObject { ["id"] = "compare-new", ["message"] = "Something new." });
        Assert.Contains("Something new.", LibraryComparison.From(unknown).Sections[5].Lines);
        var same = Reply();
        same["interfaceGaps"]!["gaps"] = new JsonArray();
        Assert.Equal("FB_Belt7 与 FB_Conveyor 的接口一致，程序没有对比。", LibraryComparison.From(same).Summary);
    });

    [Fact]
    public void Shortened_and_skipped_parts_are_named_with_their_reason() => wpf.RunWithLanguage(AppLanguage.Chinese, () =>
    {
        var reply = Reply();
        reply["interfaceGaps"]!["truncated"] = true;
        reply["interfaceGaps"]!["counts"] = new JsonObject { ["missing"] = 300, ["extra"] = 12 };
        reply["optimizationsTruncated"] = true;
        reply["totalOptimizations"] = 240;
        reply["stateMachines"]!["truncated"] = true;
        reply["notRun"] = JsonNode.Parse("""
            [{"part":"diff","reason":"Documents exceed the diff bound (60000 lines per side)."},
             {"part":"stateMachines.library","reason":"The library type has no source in the package (globalLibrary); only its declared card is compared."},
             {"part":"diff","reason":"Something else."}]
            """);
        reply["guideline"] = JsonNode.Parse("""
            {"notRun":[{"rule":"guide-temp-read-before-write","reason":"Only pure SCL blocks are checked; this block has LAD/FBD/STL/GRAPH networks."}]}
            """);
        var comparison = LibraryComparison.From(reply);
        Assert.Equal("FB_Belt7 与 FB_Conveyor 的接口有 312 处不同。", comparison.Summary);
        Assert.Equal(["引脚差异没有全部列出，共 312 处。", "改进点没有全部列出，共 240 条。", "步序或步没有全部列出。"],
            comparison.Sections.Single(section => section.Heading == "有省略").Lines);
        Assert.Equal(["程序：行数超过对比上限", "程序：库里没有这个块的源码", "程序：Something else.",
            "编程规则：有 1 项没有检查。临时变量检查只支持全部用 SCL 编写的块。"], comparison.Sections.Single(section => section.Heading == "没有对比").Lines);
    });

    // What the tool itself answers for this file and the library block FC_LimitSpeed.
    private static JsonObject Compared(string user, string file, int offset, int limit)
    {
        // The comparison is internal to the service's library, and this project compiles types of its own with the same names as others there.
        var tool = typeof(StandardPackageStore).Assembly.GetType("TiaMcp.Logic.ModelContextProtocol.LibraryBlockComparison", throwOnError: true)!;
        object Call(string name, params object[] arguments) =>
            tool.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, arguments)!;
        var card = Call("Resolve", new StandardPackageStore(Path.Combine(Path.GetDirectoryName(user)!, "repository"), user), Limit);
        return (JsonObject)Call("Compare", card, file, "filePath", "plc-core", offset, limit);
    }

    private static string Export(string user, Func<string, string> edit)
    {
        string source = File.ReadAllText(Path.Combine(user, "line.conveyor", "1.0.0", "Parts.scl"));
        string file = Path.Combine(Path.GetDirectoryName(user)!, "FC_LimitSpeed.scl");
        File.WriteAllText(file, edit(source[..(source.IndexOf("END_FUNCTION", StringComparison.Ordinal) + "END_FUNCTION".Length)]));
        return file;
    }

    // Two changed places that leave the interface as it is.
    private static string ChangedLogic(string source) => source.Replace("// 要求的速度 (m/min)", "// 目标速度")
        .Replace("#FC_LimitSpeed := #Setpoint;", "#FC_LimitSpeed := #Setpoint * 0.5;");

    [Fact]
    public void Same_interface_with_changed_logic_never_looks_the_same()
    {
        var session = new CompareSession();
        var dialogs = new Dialogs();
        WithPage((model, _, user) =>
        {
            string file = Export(user, ChangedLogic);
            var comparison = LibraryComparison.From(Compared(user, file, 0, LibraryComparison.DiffPage));
            Assert.Equal("FC_LimitSpeed 与 FC_LimitSpeed 的接口一致，但程序不同。", comparison.Summary);
            Assert.Equal((2, 2), (comparison.Program!.Places, comparison.Program.Read));
            var lines = comparison.Program.Lines.Select(line => (line.Kind, line.Text!.Trim())).ToArray();
            Assert.Contains(lines, line => line.Kind == TiaOpenness.Contracts.Models.DiffLineKind.Removed
                && line.Item2.EndsWith("#FC_LimitSpeed := #Setpoint;"));
            Assert.Contains(lines, line => line.Kind == TiaOpenness.Contracts.Models.DiffLineKind.Added && line.Item2.Contains("#Setpoint * 0.5"));
            var all = comparison.Sections.SelectMany(section => section.Lines).ToArray();
            Assert.Contains(Loc.Current["Compare.ReuseLogicDiffers"], all);
            Assert.DoesNotContain(all, line => line.Contains("可以直接调用", StringComparison.Ordinal));

            // The dialog reads the places page by page with the tool's offset and limit.
            session.Answer = arguments => Compared(user, file, (int)arguments["offset"]!, session.Calls.Count == 1 ? 1 : (int)arguments["limit"]!);
            dialogs.File = file;
            Select(model, "FC_LimitSpeed");
            var compare = Open(model.CompareBlock, dialogs);
            compare.ChooseFile();
            Execute(compare.Compare);
            Assert.True(compare.Program!.HasMore);
            int first = compare.Program.Lines.Count;
            Execute(compare.ShowMore);
            Assert.False(compare.Program.HasMore);
            Assert.True(compare.Program.Lines.Count > first);
            Assert.Equal(["第 1 处", "第 2 处"], compare.Program.Lines.Where(line => line.Kind == TiaOpenness.Contracts.Models.DiffLineKind.Hunk)
                .Select(line => line.Text));
            // The places already shown are read again, so that a change of the block shows.
            Assert.Equal([(0, LibraryComparison.DiffPage), (0, 1 + LibraryComparison.DiffPage)],
                session.Calls.Select(call => ((int)call["offset"]!, (int)call["limit"]!)));
            Assert.False(compare.ShowMore.CanExecute(null));
        }, session, dialogs);
    }

    [Fact]
    public void Reply_of_the_real_tool_is_read_for_equal_and_for_different_blocks() => WithPage((model, _, user) =>
    {
        var same = LibraryComparison.From(Compared(user, Export(user, source => source), 0, 5));
        Assert.Equal("FC_LimitSpeed 与 FC_LimitSpeed 的接口和程序都相同。", same.Summary);
        Assert.Equal("程序相同。", same.Program!.Summary);
        Assert.Contains(Loc.Current["Compare.Reuse"], same.Sections.SelectMany(section => section.Lines));
        var other = LibraryComparison.From(Compared(user, Export(user, source => source.Replace("Setpoint : Real;", "Setpoint : Int;")
            .Replace("Maximum : Real := 60.0;", "Highest : Real := 60.0;").Replace("#Maximum", "#Highest")), 0, 5));
        Assert.Equal("FC_LimitSpeed 与 FC_LimitSpeed 的接口有 3 处不同。", other.Summary);
        Assert.Equal(["Maximum：Real（输入）"], other.Sections.Single(section => section.Heading == "缺少的引脚").Lines);
        Assert.Equal(["Setpoint：库里 Real，这里 Int"], other.Sections.Single(section => section.Heading == "类型不同").Lines);
        Assert.Equal(["Highest：Real（输入）"], other.Sections.Single(section => section.Heading == "多出的引脚").Lines);
        Assert.True(other.Program!.Places > 0);
    });

    private static string Renamed(string source) => source.Replace("FC_LimitSpeed", "FC_SlowDown");

    [Fact]
    public void Renamed_copy_is_the_same_program_under_another_name()
    {
        var session = new CompareSession();
        var dialogs = new Dialogs();
        WithPage((model, _, user) =>
        {
            var renamed = LibraryComparison.From(Compared(user, Export(user, Renamed), 0, LibraryComparison.DiffPage));
            Assert.Equal("FC_SlowDown 与 FC_LimitSpeed 只有名称不同，接口和程序都相同。", renamed.Summary);
            Assert.Equal("程序相同，只有名称不同：库里 FC_LimitSpeed，这里 FC_SlowDown。", renamed.Program!.Summary);
            Assert.False(renamed.Program.HasLines || renamed.Program.HasMore);
            Assert.Contains(Loc.Current["Compare.Reuse"], renamed.Sections.SelectMany(section => section.Lines));
            var changed = LibraryComparison.From(Compared(user, Export(user, source => Renamed(ChangedLogic(source))), 0, LibraryComparison.DiffPage));
            Assert.Equal("FC_SlowDown 与 FC_LimitSpeed 的接口一致，但程序不同。", changed.Summary);
            Assert.True(changed.Program!.HasLines);

            // While only the name differs in the places read, the others are read too.
            foreach (bool different in new[] { false, true })
            {
                string file = Export(user, source => Renamed(different ? source.Replace(":= #Setpoint;", ":= #Setpoint * 0.5;") : source));
                session.Calls.Clear();
                session.Answer = arguments => Compared(user, file, (int)arguments["offset"]!, session.Calls.Count == 1 ? 1 : (int)arguments["limit"]!);
                dialogs.File = file;
                Select(model, "FC_LimitSpeed");
                var compare = Open(model.CompareBlock, dialogs);
                compare.ChooseFile();
                Execute(compare.Compare);
                Assert.Equal(2, session.Calls.Count);
                Assert.Equal(different, compare.Program!.HasLines);
                Assert.Equal(different, compare.Summary.Contains("但程序不同", StringComparison.Ordinal));
            }
        }, session, dialogs);
    }

    [Fact]
    public void Difference_behind_the_compared_part_of_a_line_is_never_the_same_program() => WithPage((model, _, user) =>
    {
        // The library block has the long line too; the two differ only after its 400th character.
        string source = Path.Combine(user, "line.conveyor", "1.0.0", "Parts.scl"), manifest = Path.Combine(user, "line.conveyor", "1.0.0", "package.json");
        string Long(string text, string end) => text.Replace("#FC_LimitSpeed := #Setpoint;",
            "#FC_LimitSpeed := #Setpoint" + string.Concat(Enumerable.Repeat(" + 0.0", 80))
            + end + ";");
        string original = File.ReadAllText(source);
        File.WriteAllText(source, Long(original, " + 1.0"));
        var files = JsonNode.Parse(File.ReadAllText(manifest))!;
        files["files"]!.AsArray().Single(file => (string?)file!["path"] == "Parts.scl")!["sha256"] = CanonicalJson.HashBytes(File.ReadAllBytes(source));
        File.WriteAllText(manifest, files.ToJsonString());
        string copy = Export(user, text => text.Replace(" + 1.0;", " + 2.0;"));
        var comparison = LibraryComparison.From(Compared(user, copy, 0, 5));
        Assert.Equal(0, comparison.Program!.Places);
        Assert.Equal("FC_LimitSpeed 与 FC_LimitSpeed 的接口一致。程序里过长的行没有对比到末尾，仍可能不同。", comparison.Summary);
        Assert.Equal("没有发现不同，但过长的行没有对比到末尾。", comparison.Program.Summary);
        var lines = comparison.Sections.SelectMany(section => section.Lines).ToArray();
        Assert.Contains(Loc.Current["Compare.PartCut"], lines);
        Assert.Contains(Loc.Current["Compare.ReuseLogicUnknown"], lines);
        Assert.DoesNotContain(Loc.Current["Compare.Reuse"], lines);
    });

    [Fact]
    public void Block_changed_between_two_pages_is_compared_again_from_the_start()
    {
        var session = new CompareSession();
        var dialogs = new Dialogs();
        WithPage((model, _, user) =>
        {
            string file = Export(user, ChangedLogic);
            session.Answer = arguments => Compared(user, file, (int)arguments["offset"]!, session.Calls.Count == 1 ? 1 : (int)arguments["limit"]!);
            dialogs.File = file;
            Select(model, "FC_LimitSpeed");
            var compare = Open(model.CompareBlock, dialogs);
            compare.ChooseFile();
            Execute(compare.Compare);
            // As many changed places and lines as before, with another text in the place that is already shown.
            Export(user, source => ChangedLogic(source).Replace("目标速度", "期望速度"));
            Execute(compare.ShowMore);
            Assert.Equal(Loc.Current["Compare.BlockChanged"], compare.Failure);
            Assert.Contains(compare.Program!.Lines, line => line.Text!.Contains("期望速度", StringComparison.Ordinal));
            Assert.DoesNotContain(compare.Program.Lines, line => line.Text!.Contains("目标速度", StringComparison.Ordinal));
            Assert.False(compare.Program.HasMore);
            Assert.False(compare.Busy);
        }, session, dialogs);
    }

    private static LibraryCompareViewModel Open(AsyncCommand entry, Dialogs dialogs)
    {
        entry.Execute(null);
        WpfContext.Complete(dialogs.Shown!.Loading);
        return dialogs.Shown;
    }

    [Fact]
    public void Project_block_and_file_are_sent_to_the_read_only_tool()
    {
        var session = new CompareSession();
        var dialogs = new Dialogs { File = @"D:\Export\FB_Belt7.xml" };
        WithPage((model, _, _) =>
        {
            Select(model, "FB_Conveyor");
            var compare = Open(model.CompareBlock, dialogs);
            Assert.Equal(Conveyor, compare.Block!.Reference);
            // Only blocks can be compared, not data types.
            Assert.DoesNotContain(compare.Blocks, choice => choice.Name == "UDT_Drive");
            Assert.True(compare.UseProject);
            Execute(compare.Compare);
            Assert.Equal(("Line/PLC", "Program blocks/FB_Belt7", Conveyor, "plc-core"), ((string)session.Calls[0]["softwarePath"]!,
                (string)session.Calls[0]["blockPath"]!, (string)session.Calls[0]["libraryBlock"]!, (string)session.Calls[0]["guidelineProfile"]!));
            Assert.False(session.Calls[0].ContainsKey("filePath"));
            Assert.True(compare.HasResult);
            compare.ChooseFile();
            Assert.True(compare.UseFile);
            Assert.False(compare.HasResult);
            Execute(compare.Compare);
            Assert.Equal(@"D:\Export\FB_Belt7.xml", session.Calls[1]["filePath"]);
            Assert.False(session.Calls[1].ContainsKey("blockPath"));
            session.Refusal = "Supply one exported FB or FC.";
            Execute(compare.Compare);
            Assert.Equal("对比没有成功：Supply one exported FB or FC.", compare.Failure);
            Assert.False(compare.HasResult);
            Select(model, "UDT_Drive");
            Assert.False(model.CompareBlock.CanExecute(null));
        }, session, dialogs, new("Line/PLC", "Program blocks/FB_Belt7", "FB_Belt7"));
    }

    [Fact]
    public void Project_page_starts_with_the_library_block_of_the_same_name()
    {
        var dialogs = new Dialogs();
        WithPage((model, _, _) =>
        {
            var compare = Open(model.CompareFromProject, dialogs);
            Assert.Equal(Limit, compare.Block!.Reference);
            Assert.Equal("工程里的块 fc_limitspeed", compare.ProjectLabel);
        }, new CompareSession(), dialogs, new("Line/PLC", "fc_limitspeed", "fc_limitspeed"));
    }

    [Fact]
    public void Dialog_says_what_is_missing_and_runs_nothing()
    {
        var dialogs = new Dialogs();
        WithPage((model, store, user) =>
        {
            Select(model, "FB_Conveyor");
            var compare = Open(model.CompareBlock, dialogs);
            Assert.Equal(Loc.Current["Compare.NeedsSession"], compare.Blocker);
            Assert.False(compare.Compare.CanExecute(null));
        }, null, dialogs);
        var session = new CompareSession { HasTool = false };
        WithPage((model, store, user) =>
        {
            Select(model, "FB_Conveyor");
            Assert.Equal(Loc.Current["Compare.NeedsTool"], Open(model.CompareBlock, dialogs).Blocker);
            session.HasTool = true;
            // No block is open on the Project page, so a file is needed.
            var compare = Open(model.CompareBlock, dialogs);
            Assert.False(compare.HasProject);
            Assert.Equal(Loc.Current["Compare.ChooseFile"], compare.Blocker);
            File.WriteAllText(Path.Combine(user, "library-state.json"), """{"disabled":["line.conveyor@1.0.0"],"schemaVersion":1}""");
            Assert.Equal(Loc.Current["Compare.NoEnabledLibrary"], Open(model.CompareBlock, dialogs).Blocker);
        }, session, dialogs);
        Assert.Empty(session.Calls);
    }

    [Fact]
    public void Result_of_an_earlier_choice_is_dropped()
    {
        var answer = new TaskCompletionSource();
        var session = new CompareSession { Wait = () => answer.Task };
        var dialogs = new Dialogs();
        WithPage((model, _, _) =>
        {
            Select(model, "FB_Conveyor");
            var compare = Open(model.CompareBlock, dialogs);
            compare.Compare.Execute(null);
            Assert.True(compare.Busy);
            compare.Block = compare.Blocks.Single(choice => choice.Reference == Limit);
            Assert.False(compare.Busy);
            Assert.Equal("上一次对比正在结束，请稍候。", compare.Blocker);
            Assert.False(compare.Compare.CanExecute(null));
            answer.SetResult();
            WpfContext.Settle(new Border(), () => !compare.Compare.IsRunning);
            Assert.False(compare.HasResult);
            Assert.Equal("", compare.Blocker);
            Assert.True(compare.Compare.CanExecute(null));
        }, session, dialogs, new("Line/PLC", "FB_Belt7", "FB_Belt7"));
    }

    // Keyboard order follows the layout: the choices, the result, then the buttons, although the buttons come first in the markup.
    [Fact]
    public void Dialog_is_walked_from_top_to_bottom()
    {
        var dialogs = new Dialogs();
        WithPage((model, _, _) =>
        {
            Select(model, "FB_Conveyor");
            var dialog = new LibraryCompareDialog(Open(model.CompareBlock, dialogs));
            WpfContext.ShowWindow(dialog);
            try
            {
                Execute(dialogs.Shown!.Compare);
                WpfContext.Settle(dialog);
                var order = new List<string>();
                dialog.BlockChoice.Focus();
                while (Keyboard.FocusedElement is FrameworkElement focused && order.Count < 10)
                {
                    order.Add(focused.Name);
                    focused.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    if (ReferenceEquals(Keyboard.FocusedElement, dialog.BlockChoice)) break;
                }
                Assert.Equal(["BlockChoice", "ProjectChoice", "FileChoice", "BrowseFile", "ResultScroll", "CloseAction", "CompareAction"], order);
            }
            finally { dialog.Close(); }
        }, new CompareSession(), dialogs, new("Line/PLC", "Program blocks/FB_Belt7", "FB_Belt7"));
    }

    /// <summary>Lays out the pick list and the dialog; TIA_WORKBENCH_RENDER_DIR keeps the pictures.</summary>
    [Theory, InlineData(1360, 812), InlineData(1024, 640)]
    public void Pick_list_and_comparison_fit(int width, int height) => LibrariesPageTests.WithStore((user, store) =>
    {
        LibraryProgramTests.Install(user);
        foreach (string reference in new[] { Conveyor, Limit }) store.AddPick(reference);
        string state = Path.Combine(user, "library-state.json");
        File.WriteAllText(state, File.ReadAllText(state).Replace("\"pending\":[", "\"pending\":[\"lib:line.old/FB_Lift\","));
        string? render = Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR");
        string? output = string.IsNullOrWhiteSpace(render) ? null : Path.GetFullPath(render);
        foreach (var theme in output == null ? new[] { AppTheme.Light } : [AppTheme.Light, AppTheme.Dark])
            wpf.RunWithLanguage(AppLanguage.Chinese, () =>
            {
                using var trace = new BindingPathTests.BindingTrace();
                var previous = ThemeManager.Current.Theme;
                ThemeManager.Current.Theme = theme;
                string suffix = $"-zh-{theme.ToString().ToLowerInvariant()}-{width}x{height}.png";
                try
                {
                    LibraryProgramTests.Render(store, width, height, (window, host) =>
                    {
                        var view = (LibrariesView)window.FindName("LibrariesContent");
                        var model = (LibrariesViewModel)view.DataContext;
                        Select(model, "FB_Conveyor");
                        WpfContext.Settle(host);
                        Assert.Equal(3, DesktopCapture.Descendants<ButtonBase>(view.PickList).Count());
                        Assert.True(view.BlockList.ActualHeight >= 72, "blocks " + view.BlockList.ActualHeight);
                        foreach (var button in DesktopCapture.Descendants<ButtonBase>(view.PickPane))
                            Assert.True(button.ActualHeight >= 24 && button.ActualWidth >= 24, button.ToString());
                        // A row with a state is as high as the others, and each remove button is level with its block name.
                        var rows = DesktopCapture.Descendants<DockPanel>(view.PickList).ToArray();
                        Assert.Equal(["不可用", "", ""], model.Picks.Select(pick => pick.StateLabel));
                        Assert.Single(rows.Select(row => row.ActualHeight).Distinct());
                        foreach (var row in rows)
                        {
                            double Middle(FrameworkElement part) => part.TranslatePoint(new Point(0, part.ActualHeight / 2), row).Y;
                            var name = DesktopCapture.Descendants<TextBlock>(row).Single(text => text.Text == ((LibraryPickRow)row.DataContext).Name);
                            Assert.InRange(Middle(name) - Middle(DesktopCapture.Descendants<ButtonBase>(row).Single()), -1, 1);
                        }
                        if (output != null) WorkbenchRenderTests.SaveRender(host, Path.Combine(output, "picks" + suffix), width, height);
                    });
                    var dialogs = new Dialogs();
                    var session = new CompareSession();
                    using var activity = new WorkbenchActivity();
                    foreach (string name in new[] { "compare", "compare-logic", "compare-no-session" })
                    {
                        var host = name != "compare-no-session" ? new McpProjectClient(session) : null;
                        string changed = Export(user, ChangedLogic);
                        session.Answer = name == "compare-logic" ? arguments => Compared(user, changed, (int)arguments["offset"]!, 1) : null;
                        using var model = new LibrariesViewModel(store, host, activity, dialogs, () => new("Line/PLC", "Program blocks/FB_Belt7", "FB_Belt7"));
                        model.SetShown(true);
                        WpfContext.Complete(model.Reading);
                        Select(model, name == "compare-logic" ? "FC_LimitSpeed" : "FB_Conveyor");
                        var dialog = new LibraryCompareDialog(Open(model.CompareBlock, dialogs)) { MaxHeight = LibraryCompareDialog.HeightFor(height) };
                        WpfContext.ShowWindow(dialog);
                        try
                        {
                            if (host != null) Execute(dialogs.Shown!.Compare);
                            WpfContext.Settle(dialog);
                            Assert.True(dialog.ActualHeight <= height - 64, "dialog " + dialog.ActualHeight);
                            // This reply is longer than the dialog; the other one fits whole.
                            if (name == "compare")
                                Assert.True(dialog.ResultScroll.ActualHeight >= (height > 700 ? 380 : 200), "result " + dialog.ResultScroll.ActualHeight);
                            Assert.Equal(host != null, dialog.ResultPane.IsVisible);
                            Assert.Equal(host == null, dialog.BlockerText.IsVisible);
                            if (output != null)
                                WorkbenchRenderTests.SaveRender((FrameworkElement)dialog.Content, Path.Combine(output, name + suffix),
                                    (int)dialog.ActualWidth, (int)dialog.ActualHeight);
                        }
                        finally { dialog.Close(); }
                    }
                }
                finally { ThemeManager.Current.Theme = previous; }
                Assert.True(string.IsNullOrWhiteSpace(trace.Text), trace.Text);
            });
    });
}
