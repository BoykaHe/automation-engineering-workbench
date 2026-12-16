using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Xml.Linq;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Tests.Shared;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>The program tab of a library block: the packaged source with the Project page's drawing and source lines.</summary>
[Collection(WpfCollection.Name)]
public sealed class LibraryProgramTests(WpfContext wpf)
{
    private static string Repository => TestPaths.RepositoryRoot(AppContext.BaseDirectory);
    private static string Sample(string name) => File.ReadAllText(
        Path.Combine(Repository, "content", "reference", "samples", "aew-sample-v21", "blocks", name));

    private static string Document(string name) => Path.Combine(Repository, "tests", "Host", "TiaMcp.FoundationHost.Tests", "Fixtures", "SimaticSd",
        name.StartsWith("FC_S42", StringComparison.Ordinal) ? "20" : "21", name);

    private static readonly XNamespace Flg = "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4";

    private static XElement Symbol(int id, string name, bool local = false) => new(Flg + "Access",
        new XAttribute("Scope", local ? "LocalVariable" : "GlobalVariable"), new XAttribute("UId", id),
        new XElement(Flg + "Symbol", name.Split('.').Select(part => new XElement(Flg + "Component", new XAttribute("Name", part)))));
    private static XElement Literal(int id, string value) => new(Flg + "Access", new XAttribute("Scope", "TypedConstant"), new XAttribute("UId", id),
        new XElement(Flg + "Constant", new XElement(Flg + "ConstantValue", value)));
    private static XElement Part(int id, string name, params object[] content) =>
        new(Flg + "Part", new XAttribute("Name", name), new XAttribute("UId", id), content);
    private static XElement Closed(int id) => Part(id, "Contact", new XElement(Flg + "Negated", new XAttribute("Name", "operand")));

    /// <summary>Wires as "from&gt;to&gt;to"; "rail" is the power rail, "?" an open end, "7" an operand and "8.out" a pin.</summary>
    private static XElement Wires(params string[] wires)
    {
        int id = 200;
        XElement End(string end) => end switch
        {
            "rail" => new(Flg + "Powerrail"),
            "?" => new(Flg + "OpenCon", new XAttribute("UId", ++id)),
            _ when end.Split('.') is [var part, var pin] => new(Flg + "NameCon", new XAttribute("UId", part), new XAttribute("Name", pin)),
            _ => new(Flg + "IdentCon", new XAttribute("UId", end)),
        };
        return new(Flg + "Wires", wires.Select(wire => new XElement(Flg + "Wire", new XAttribute("UId", ++id), wire.Split('>').Select(End))));
    }

    private static XElement Texts(string composition, string text) => new("MultilingualText", new XAttribute("ID", composition),
        new XAttribute("CompositionName", composition), new XElement("ObjectList", new XElement("MultilingualTextItem", new XElement("AttributeList",
            new XElement("Culture", "zh-CN"), new XElement("Text", text)))));

    private static XElement Network(int id, string title, string comment, XElement[] parts, XElement wires) => new("SW.Blocks.CompileUnit",
        new XAttribute("ID", id), new XAttribute("CompositionName", "CompileUnits"),
        new XElement("AttributeList", new XElement("NetworkSource", new XElement(Flg + "FlgNet", new XElement(Flg + "Parts", parts), wires)),
            new XElement("ProgrammingLanguage", "LAD")),
        new XElement("ObjectList", Texts("Comment", comment), Texts("Title", title)));

    /// <summary>A conveyor in the shape of a TIA Portal export: a latched start, a jam timer and the call of a drive block.</summary>
    internal static string Conveyor()
    {
        XNamespace ns = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
        XElement Section(string name, params (string Name, string Type)[] members) => new(ns + "Section", new XAttribute("Name", name),
            members.Select(m => new XElement(ns + "Member", new XAttribute("Name", m.Name), new XAttribute("Datatype", m.Type))));
        static XElement Parameter(string name, string section, string type) =>
            new(Flg + "Parameter", new XAttribute("Name", name), new XAttribute("Section", section), new XAttribute("Type", type));
        var start = Network(3, "启动与停止", "按启动后自保持，停止或故障时停机。",
            [Symbol(21, "Start", true), Symbol(22, "Running", true), Symbol(23, "Stop", true), Symbol(24, "Fault", true),
                Part(25, "Contact"), Part(26, "Contact"), Part(27, "O", new XElement(Flg + "TemplateValue", new XAttribute("Name", "Card"),
                    new XAttribute("Type", "Cardinality"), "2")), Closed(28), Closed(29), Part(30, "Coil")],
            Wires("rail>25.in>26.in", "21>25.operand", "22>26.operand", "25.out>27.in1", "26.out>27.in2", "27.out>28.in", "23>28.operand",
                "28.out>29.in", "24>29.operand", "29.out>30.in", "22>30.operand"));
        var jam = Network(4, "堵料检测", "",
            [Symbol(21, "Running", true), Symbol(22, "JamSensor", true), Literal(23, "T#3S"), Symbol(24, "Fault", true),
                Part(25, "Contact"), Part(26, "Contact"),
                Part(27, "TON", new XAttribute("Version", "1.0"), new XElement(Flg + "Instance", new XAttribute("Scope", "LocalVariable"),
                    new XAttribute("UId", 28), new XElement(Flg + "Component", new XAttribute("Name", "JamTimer"))),
                    new XElement(Flg + "TemplateValue", new XAttribute("Name", "time_type"), new XAttribute("Type", "Type"), "Time")),
                Part(29, "SCoil")],
            Wires("rail>25.in", "21>25.operand", "25.out>26.in", "22>26.operand", "26.out>27.IN", "23>27.PT", "27.Q>29.in", "27.ET>?", "24>29.operand"));
        var drive = Network(5, "驱动", "",
            [Symbol(21, "Running", true), Symbol(22, "SpeedSetpoint", true), Literal(23, "T#500MS"), Symbol(24, "DriveReady"),
                Symbol(25, "ActualSpeed", true), Symbol(26, "Drive", true), Part(27, "Contact"),
                new XElement(Flg + "Call", new XAttribute("UId", 28), new XElement(Flg + "CallInfo", new XAttribute("Name", "FB_Drive"),
                    new XAttribute("BlockType", "FB"), new XElement(Flg + "Instance", new XAttribute("Scope", "GlobalVariable"),
                        new XAttribute("UId", 29), new XElement(Flg + "Component", new XAttribute("Name", "DB_Drive_1"))),
                    Parameter("Speed", "Input", "Real"), Parameter("RampTime", "Input", "Time"), Parameter("Reverse", "Input", "Bool"),
                    Parameter("Ready", "Output", "Bool"), Parameter("ActualSpeed", "Output", "Real"), Parameter("ErrorId", "Output", "Word"),
                    Parameter("Axis", "InOut", "\"UDT_Drive\"")))],
            Wires("rail>27.in", "21>27.operand", "27.out>28.en", "22>28.Speed", "23>28.RampTime", "?>28.Reverse", "26>28.Axis", "28.Ready>24",
                "28.ActualSpeed>25", "28.ErrorId>?"));
        return new XDocument(new XElement("Document", new XElement("Engineering", new XAttribute("version", "V21")),
            new XElement("SW.Blocks.FB", new XAttribute("ID", 0), new XElement("AttributeList",
                new XElement("Interface", new XElement(ns + "Sections",
                    Section("Input", ("Start", "Bool"), ("Stop", "Bool"), ("JamSensor", "Bool"), ("SpeedSetpoint", "Real")),
                    Section("Output", ("Running", "Bool"), ("Fault", "Bool"), ("ActualSpeed", "Real")), Section("InOut", ("Drive", "\"UDT_Drive\"")),
                    Section("Static", ("JamTimer", "TON_TIME")), Section("Temp"), Section("Constant"))),
                new XElement("MemoryLayout", "Optimized"), new XElement("Name", "FB_Conveyor"), new XElement("Number", 10),
                new XElement("ProgrammingLanguage", "LAD")), new XElement("ObjectList", start, jam, drive)))).ToString();
    }

    private const string Ramp = """
        FUNCTION "FC_LimitSpeed" : Real
        { S7_Optimized_Access := 'TRUE' }
        VERSION : 0.1
           VAR_INPUT
              Setpoint : Real;   // 要求的速度 (m/min)
              Maximum : Real := 60.0;   // 允许的最高速度
           END_VAR

        BEGIN
           (* 超出范围时按上限或 0 输出 *)
           IF #Setpoint > #Maximum THEN
              #FC_LimitSpeed := #Maximum;
           ELSIF #Setpoint < 0.0 THEN
              #FC_LimitSpeed := 0.0;
           ELSE
              #FC_LimitSpeed := #Setpoint;
           END_IF;
        END_FUNCTION

        """;

    private const string DriveType = """
        TYPE "UDT_Drive"
        VERSION : 0.1
           STRUCT
              Enable : Bool;
              Speed : Real := 30.0;
              Limits : Struct
                 Minimum : Real := 5.0;
                 Maximum : Real := 60.0;
              END_STRUCT;
              ErrorId : Word;
           END_STRUCT;
        END_TYPE

        """;

    private static readonly string Parts = ("// 输送线通用功能\n" + Ramp + "\n// 驱动的数据\n" + DriveType).ReplaceLineEndings("\r\n");

    private static readonly (string Id, string Kind, string? File, string Text)[] Types =
    [
        ("fb.conveyor", "FB", "FB_Conveyor.xml", Conveyor()),
        ("fb.graph", "FB", "FB_Sequence.xml", Conveyor().Replace("FB_Conveyor", "FB_Sequence").Replace(">LAD<", ">GRAPH<")),
        ("fb.fbd", "FB", "FB_B2_Fbd.xml", ""), ("fb.scl", "FB", "FB_B2_Scl.xml", ""),
        // One file with two declarations: each block shows only its own.
        ("fc.limit", "FC", "Parts.scl", Parts), ("udt.drive", "UDT", "Parts.scl", Parts),
        ("fc.secret", "FC", "FC_Secret.scl", Ramp.Replace("FC_LimitSpeed", "FC_Secret").Replace("VERSION : 0.1", "VERSION : 0.1\nKNOW_HOW_PROTECT")),
        ("fc.external", "FC", null, ""),
        // Exports of TIA Portal V20 and V21 as documents, each with its .s7res.
        ("fc.document", "FC", "FC_S42_Lad.s7dcl", ""), ("fc.calc", "FC", "FC_B2_Calc.s7dcl", ""),
    ];

    internal static void Install(string user)
    {
        string basic = Path.Combine(Repository, "content", "templates", "standards", "tiamcp.basic");
        string folder = Path.Combine(user, "line.conveyor", "1.0.0");
        Directory.CreateDirectory(folder);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(basic, "package.json")))!.AsObject();
        var releases = manifest["targets"]!["releases"]!.AsArray();
        manifest["kind"] = "componentLibrary"; manifest["id"] = "line.conveyor"; manifest["version"] = "1.0.0";
        manifest["title"] = new JsonObject { ["en-US"] = "Conveyor parts", ["zh-CN"] = "输送线标准件" };
        manifest["targets"]!["hmi"] = new JsonArray();
        manifest["parts"] = new JsonObject { ["library"] = "library.json" };
        var types = new JsonArray();
        foreach (var (id, kind, file, text) in Types)
        {
            if (file?.EndsWith(".s7dcl", StringComparison.Ordinal) == true)
                foreach (string part in new[] { file, Path.ChangeExtension(file, ".s7res") }) File.Copy(Document(part), Path.Combine(folder, part));
            else if (file != null) File.WriteAllText(Path.Combine(folder, file), text.Length != 0 ? text : Sample(file));
            var implementation = file == null
                ? new JsonObject { ["kind"] = "globalLibrary", ["library"] = "example.external", ["typePath"] = "Types/FC_External", ["versionRange"] = "^1" }
                : new JsonObject { ["kind"] = file.EndsWith(".scl", StringComparison.Ordinal) ? "sclSource" : "plcDocument", ["files"] = new JsonArray(file) };
            implementation["releases"] = releases.DeepClone();
            types.Add(new JsonObject { ["id"] = id, ["kind"] = kind, ["version"] = "1.0.0", ["interface"] = new JsonObject(),
                ["implementations"] = new JsonArray(implementation) });
        }
        var names = new JsonObject();
        foreach (string release in releases.Select(release => (string)release!))
            names[release] = "External" + TiaMcp.Logic.ToolUsageCatalog.LibraryExtension(release);
        Save("library.json", new JsonObject { ["types"] = types, ["libraries"] = new JsonArray(new JsonObject { ["id"] = "example.external",
            ["provision"] = "external", ["fileNames"] = names }) });
        File.Copy(Path.Combine(basic, "LICENSE"), Path.Combine(folder, "LICENSE"));
        manifest["files"] = new JsonArray(Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).Select(name =>
            (JsonNode)new JsonObject { ["path"] = name, ["sha256"] = CanonicalJson.HashBytes(File.ReadAllBytes(Path.Combine(folder, name!))) }).ToArray());
        Save("package.json", manifest);

        void Save(string name, JsonNode value) =>
            File.WriteAllBytes(Path.Combine(folder, name), CanonicalJson.Encode(CanonicalJson.Parse(value.ToJsonString())));
    }

    /// <summary>The installed package, with a hook before each source is read.</summary>
    private sealed class Catalog(ILibraryCatalog store) : ILibraryCatalog
    {
        internal Action<string>? BeforeSource;
        internal int Sources, SourceThread;
        public LibraryInventory Read() => store.Read();
        public LibraryMatches Search(string query) => store.Search(query);
        public void InstallDemo() => store.InstallDemo();
        public void RepairSwitches() => store.RepairSwitches();
        public IReadOnlyList<LibraryPick> ReadPicks() => store.ReadPicks();
        public IReadOnlyList<LibraryPick> AddPick(string reference) => store.AddPick(reference);
        public IReadOnlyList<LibraryPick> RemovePick(string reference) => store.RemovePick(reference);
        public IReadOnlyList<LibraryPick> ClearPicks() => store.ClearPicks();
        internal int Running, MostRunning;
        public LibraryBlockSource? ReadSource(ComponentLibrary library, string block, CancellationToken token)
        {
            Interlocked.Increment(ref Sources);
            SourceThread = Environment.CurrentManagedThreadId;
            MostRunning = Math.Max(MostRunning, Interlocked.Increment(ref Running));
            try
            {
                BeforeSource?.Invoke(block);
                return store.ReadSource(library, block, token);
            }
            finally { Interlocked.Decrement(ref Running); }
        }
    }

    private void WithPage(Action<LibrariesViewModel, Catalog> test, AppLanguage language = AppLanguage.Chinese) =>
        LibrariesPageTests.WithStore((user, store) => wpf.RunWithLanguage(language, () =>
        {
            Install(user);
            var catalog = new Catalog(store);
            using var activity = new WorkbenchActivity();
            using var model = new LibrariesViewModel(catalog, null, activity);
            model.SetShown(true);
            WpfContext.Complete(model.Reading);
            Assert.Empty(model.Issues.Select(issue => issue.Message));
            test(model, catalog);
        }));

    internal static void Render(ILibraryCatalog catalog, int width, int height, Action<MainWindow, Border> test)
    {
        var fake = new FakeProjectClient();
        var model = new MainViewModel(fake, new FakeDialogService(), versionControl: fake, libraries: catalog);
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

    private static void Open(LibrariesViewModel model, string block)
    {
        model.SelectedBlock = model.Blocks!.Cast<LibraryBlockRow>().Single(row => row.Name == block);
        model.ShowProgram = true;
        WpfContext.Complete(model.ProgramReading);
    }

    [Fact]
    public void Ladder_and_function_block_diagram_are_the_drawing_of_the_Project_page() => WithPage((model, _) =>
    {
        foreach (var (block, xml) in new[] { ("FB_Conveyor", Conveyor()), ("FB_B2_Fbd", Sample("FB_B2_Fbd.xml")) })
        {
            Open(model, block);
            Assert.False(model.HasProgramNotice, model.ProgramNotice);
            Assert.All(model.ProgramNetworks, network => Assert.Null(network.DiagramError));
            // The Project page reads the listing and the network source that the host takes from the same export.
            var client = new FakeProjectClient { NetworkSource = PlcProgramRenderer.NetworkSource(xml),
                LogicHandler = (_, _) => Task.FromResult(LadTextRenderer.Render(xml)) };
            client.Blocks.Single().ProgrammingLanguage = "LAD";
            using var project = new MainViewModel(client, new FakeDialogService(), versionControl: client);
            WpfContext.Complete(project.Engineering.LoadDevicesAsync("Line"));
            project.Engineering.FocusedBlock = project.Engineering.Blocks.Single();
            WpfContext.Complete(project.Engineering.ReadFocusedBlockAsync());
            Assert.Equal(project.Engineering.Networks.Select(Drawn), model.ProgramNetworks.Select(Drawn));
            Assert.All(model.ProgramNetworks, network => Assert.True(network.HasDiagram));
        }
        Open(model, "FB_Conveyor");
        Assert.Equal(["启动与停止", "堵料检测", "驱动"], model.ProgramNetworks.Select(network => network.Title));
        Assert.Equal("3 个网络", model.ProgramSize);
        Assert.True(model.HasUnconnectedPins);
        Assert.False(model.HasUnresolvedPins);
        Assert.Empty(model.ProgramLines);

        static (int, string, string, string?) Drawn(ProjectLadderNetwork network) =>
            (network.Number, network.Title, network.Comment, network.Diagram?.ToString());
    });

    [Fact]
    public void Structured_text_shows_only_the_source_of_the_selected_block() => WithPage((model, _) =>
    {
        Open(model, "FC_LimitSpeed");
        Assert.Equal("SCL", model.ProgramLanguage);
        Assert.Equal(["// 输送线通用功能", "FUNCTION \"FC_LimitSpeed\" : Real"], model.ProgramLines.Take(2));
        Assert.Equal("END_FUNCTION", model.ProgramLines[^1]);
        Assert.DoesNotContain(model.ProgramLines, line => line.Contains("UDT_Drive", StringComparison.Ordinal));
        // Copying gives the part of the file as it is, line ends and the comment above included.
        Assert.Equal(("// 输送线通用功能\n" + Ramp).TrimEnd('\n').ReplaceLineEndings("\r\n") + "\r\n", model.ProgramText);
        Assert.False(model.HasProgramNetworks);
        // SCL from a TIA Portal export is the listing the Project page shows.
        Open(model, "FB_B2_Scl");
        Assert.Equal(LadTextRenderer.Render(Sample("FB_B2_Scl.xml")).TrimEnd('\n').Split('\n'), model.ProgramLines);
    });

    [Fact]
    public void Data_type_shows_its_members_with_start_values() => WithPage((model, _) =>
    {
        Open(model, "UDT_Drive");
        Assert.Contains(("Speed", "Real", "30.0"), model.ProgramMembers.Select(row => (row.Name, row.Type, row.StartValue)));
        Assert.Contains(("Limits.Maximum", "Real", "60.0"), model.ProgramMembers.Select(row => (row.Name, row.Type, row.StartValue)));
        Assert.True(model.HasMemberStartValues);
        Assert.False(model.HasMemberComments);
        Assert.False(model.HasProgramLines);
        Assert.False(model.HasProgramNotice);
    });

    [Fact]
    public void Missing_protected_unsupported_and_unreadable_programs_say_so_and_keep_the_interface() => WithPage((model, catalog) =>
    {
        foreach (var (block, notice) in new[] { ("FC_External", Loc.Current["Libraries.ProgramNotIncluded"]),
            ("FC_Secret", Loc.Current["Libraries.ProgramProtected"]), ("FB_Sequence", Loc.Current.T("Libraries.ProgramUnsupported", "GRAPH")) })
        {
            Open(model, block);
            Assert.Equal(notice, model.ProgramNotice);
            Assert.False(model.HasProgramNetworks || model.HasProgramLines || model.HasProgramMembers);
        }
        Assert.NotEmpty(model.SelectedBlock!.Pins);
        catalog.BeforeSource = _ => throw new IOException("The disk is gone.");
        Open(model, "FC_LimitSpeed");
        Assert.Equal("程序读不出来：The disk is gone.", model.ProgramNotice);
        Assert.Equal(["Setpoint", "Maximum", "—"], model.SelectedBlock!.Pins.Select(pin => pin.Name));
        Assert.False(model.HasFailure);
    });

    [Fact]
    public void Source_is_read_off_the_UI_thread_only_for_an_open_tab_and_once_per_block() => WithPage((model, catalog) =>
    {
        model.SelectedBlock = model.Blocks!.Cast<LibraryBlockRow>().Single(row => row.Name == "FC_LimitSpeed");
        Assert.Equal(0, catalog.Sources);
        Open(model, "FC_LimitSpeed");
        Assert.Equal(1, catalog.Sources);
        Assert.NotEqual(Environment.CurrentManagedThreadId, catalog.SourceThread);
        model.ShowInterface = true;
        Open(model, "FC_LimitSpeed");
        Assert.Equal(1, catalog.Sources);
        // After a new read of the libraries the open tab reads its source again.
        model.Refresh.Execute(null);
        WpfContext.Complete(model.Reading);
        WpfContext.Complete(model.ProgramReading);
        Assert.Equal(2, catalog.Sources);
        Assert.True(model.HasProgramLines);
    });

    [Fact]
    public void Running_through_the_list_loads_one_source_at_a_time_and_only_the_newest_is_shown() => WithPage((model, catalog) =>
    {
        using var gate = new ManualResetEventSlim();
        catalog.BeforeSource = block => { if (block == "FB_Conveyor") gate.Wait(TimeSpan.FromSeconds(30)); };
        var rows = model.Blocks!.Cast<LibraryBlockRow>().ToArray();
        model.ShowProgram = true;
        model.SelectedBlock = rows.Single(row => row.Name == "FB_Conveyor");
        WpfContext.Settle(new Border(), () => catalog.Sources == 1);
        Assert.True(model.ReadingProgram);
        // The slow load is still running while the selection passes every other block.
        foreach (var row in rows) model.SelectedBlock = row;
        Assert.Equal(1, catalog.Sources);
        gate.Set(); WpfContext.Complete(model.ProgramReading);
        Assert.Equal(2, catalog.Sources);
        Assert.Equal(1, catalog.MostRunning);
        Assert.Equal("UDT_Drive", model.SelectedBlock!.Name);
        Assert.True(model.HasProgramMembers);
        Assert.False(model.ReadingProgram || model.HasProgramNetworks);
    });

    [Fact]
    public void Leaving_the_page_stops_the_running_load_and_starts_no_other() => WithPage((model, catalog) =>
    {
        using var gate = new ManualResetEventSlim();
        catalog.BeforeSource = _ => gate.Wait(TimeSpan.FromSeconds(30));
        model.ShowProgram = true;
        model.SelectedBlock = model.Blocks!.Cast<LibraryBlockRow>().Single(row => row.Name == "FB_Conveyor");
        WpfContext.Settle(new Border(), () => catalog.Sources == 1);
        model.SelectedBlock = model.Blocks!.Cast<LibraryBlockRow>().Single(row => row.Name == "FC_LimitSpeed");
        model.SetShown(false);
        Assert.False(model.ReadingProgram);
        gate.Set(); WpfContext.Complete(model.ProgramReading);
        Assert.Equal(1, catalog.Sources);
        Assert.False(model.HasProgramNetworks || model.HasProgramLines || model.HasProgramNotice);
    });

    [Fact]
    public void Source_comes_from_the_package_alone_and_only_from_the_store() => LibrariesPageTests.WithStore((user, store) =>
    {
        Install(user);
        var library = Assert.Single(store.Read().Libraries);
        // Another package that cannot be loaded does not matter, because it is not read.
        string broken = Path.Combine(user, "broken", "1.0.0");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "package.json"), "{");
        Assert.NotNull(store.ReadSource(library, "FB_Conveyor", default));
        string outside = Path.Combine(Path.GetDirectoryName(user)!, "outside");
        Directory.Move(library.Path, outside);
        Assert.Throws<ArgumentException>(() => store.ReadSource(library with { Path = outside }, "FB_Conveyor", default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Directory.Move(outside, library.Path);
        Assert.Throws<OperationCanceledException>(() => store.ReadSource(library, "FB_Conveyor", cancelled.Token));
    });

    [Fact]
    public void Document_of_TIA_Portal_shows_its_titles_and_says_that_ladder_stays_text()
    {
        WithPage((model, _) =>
        {
            Open(model, "FC_S42_Lad");
            Assert.Equal(Loc.Current["Libraries.ProgramNotDrawn"], model.ProgramNotice);
            Assert.Contains(model.ProgramLines, line => line.Trim() == "S7_NetworkTitle := \"与逻辑\"");
            Assert.Contains(model.ProgramLines, line => line.Trim() == "{ S7_MLC := \"输入一\" }");
            Assert.DoesNotContain(model.ProgramLines, line => line.Contains("MLC_", StringComparison.Ordinal));
            Assert.Equal("SCL", model.ProgramLanguage);
            // Copying keeps the file, which can be imported again.
            Assert.Equal(File.ReadAllText(Document("FC_S42_Lad.s7dcl")), model.ProgramText);
            // SCL in a document has nothing to draw.
            Open(model, "FC_B2_Calc");
            Assert.False(model.HasProgramNotice);
            Assert.Contains(model.ProgramLines, line => line.Contains("operand A", StringComparison.Ordinal));
        });
        WithPage((model, _) =>
        {
            Open(model, "FC_S42_Lad");
            Assert.Contains(model.ProgramLines, line => line.Trim() == "S7_NetworkTitle := \"AND logic\"");
        }, AppLanguage.English);
    }

    private static LibraryBlockRow Row(string kind = "FB", params LibraryPin[] pins)
    {
        var none = new Dictionary<string, string>();
        var block = new LibraryBlock("lib:a/B", "B", kind, "", none, none, pins, [], [], LibraryCallContract.None, false);
        return new(new ComponentLibrary("a", "1.0.0", none, "", "", true, [block]), block);
    }

    [Fact]
    public void Too_large_undrawable_and_empty_sources_fall_back_like_the_Project_page() => wpf.RunWithLanguage(AppLanguage.Chinese, () =>
    {
        string xml = Conveyor();
        // Above the limit of the drawing the listing is shown.
        string title = new('x', PlcProgramRenderer.MaxNetworkSourceChars);
        var large = LibraryProgram.From(new() { Format = "SimaticML", Language = "LAD", Text = xml.Replace("堵料检测", title) }, Row());
        Assert.Equal(Loc.Current["Project.DiagramTooLarge"], large.Notice.Resolve());
        Assert.Empty(large.Networks);
        Assert.Contains(large.Lines, line => line.StartsWith("── 程序段 1", StringComparison.Ordinal));
        // Above the network count the networks keep their listing without a drawing.
        var document = XDocument.Parse(xml);
        var unit = document.Descendants("SW.Blocks.CompileUnit").First();
        for (int i = 0; i < PlcProgramRenderer.MaxNetworks; i++) unit.AddAfterSelf(new XElement(unit));
        var many = LibraryProgram.From(new() { Format = "SimaticML", Language = "LAD", Text = document.ToString() }, Row());
        Assert.Equal(PlcProgramRenderer.MaxNetworks + 3, many.Networks.Count);
        Assert.All(many.Networks, network => Assert.False(network.HasDiagram));
        // Text has a limit of its own; one character less is shown.
        var text = new LibraryBlockSource { Format = "SCL", Language = "SCL", Text = title + "x" };
        Assert.Equal(Loc.Current["Libraries.ProgramTooLarge"], LibraryProgram.From(text, Row()).Notice.Resolve());
        Assert.Single(LibraryProgram.From(new() { Format = "SCL", Language = "SCL", Text = title }, Row()).Lines);
        // A block without networks says so in the interface language.
        document = XDocument.Parse(xml);
        document.Descendants("SW.Blocks.CompileUnit").Remove();
        var empty = LibraryProgram.From(new() { Format = "SimaticML", Language = "LAD", Text = document.ToString() }, Row());
        Assert.Equal("这个块没有网络。", empty.Notice.Resolve());
        Assert.Empty(empty.Lines);
    });

    [Fact]
    public void Drawing_that_fails_keeps_the_listing_for_the_network_or_the_block() => wpf.RunWithLanguage(AppLanguage.Chinese, () =>
    {
        // One network with more elements than a drawing may have: the others are drawn.
        string xml = Conveyor();
        var document = XDocument.Parse(xml);
        document.Descendants(Flg + "Parts").First().Add(Enumerable.Range(1000, PlcProgramRenderer.MaxElements + 1).Select(id => Part(id, "Contact")));
        var one = LibraryProgram.From(new() { Format = "SimaticML", Language = "LAD", Text = document.ToString() }, Row());
        Assert.Equal([false, true, true], one.Networks.Select(network => network.HasDiagram));
        Assert.True(one.Networks[0].DiagramUnavailable);
        Assert.NotEmpty(one.Networks[0].Rungs);
        // A comment line that looks like a network header with a number no integer holds stops the drawing of the whole block.
        string comment = "按启动后自保持\n── 程序段 99999999999999 · 旧编号  [LAD]";
        var none = LibraryProgram.From(new() { Format = "SimaticML", Language = "LAD", Text = xml.Replace("按启动后自保持，停止或故障时停机。", comment) }, Row());
        Assert.Equal(Loc.Current["Project.LadderLayoutUnavailable"], none.Notice.Resolve());
        Assert.Empty(none.Networks);
        Assert.Contains(none.Lines, line => line.StartsWith("── 程序段 3", StringComparison.Ordinal));
    });

    [Fact]
    public void Quoted_member_keeps_its_comment() => wpf.RunWithLanguage(AppLanguage.Chinese, () =>
    {
        var source = new LibraryBlockSource { Format = "SCL", Language = "SCL", Text = "x", Members = [new() { Path = "\"On Time\"", Type = "Time" },
            new() { Path = "\"Limits\".\"High\"", Type = "Real" }] };
        var rows = LibraryProgram.From(source, Row("UDT", new LibraryPin("On Time", "static", "Time", new Dictionary<string, string> { ["zh-CN"] = "接通时间" })))
            .Members;
        Assert.Equal([("On Time", "接通时间"), ("\"Limits\".\"High\"", "")], rows.Select(row => (row.Name, row.Comment)));
    });

    // A shown window: the folded state is applied when a network header loads.
    [Fact]
    public void Reading_the_same_block_again_keeps_its_zoom_and_folded_networks() => WithPage((model, catalog) =>
    {
        var view = new LibraryProgramView { DataContext = model };
        var window = new Window { Content = view, Width = 900, Height = 700 };
        WpfContext.ShowWindow(window);
        try
        {
            Open(model, "FB_Conveyor");
            WpfContext.Settle(window);
            UnifiedDesktopTests.ClickControl(DesktopCapture.Descendants<LadderNetworkToggle>(view).ElementAt(1));
            view.LadderView.ActualSize();
            // The AI switch ends with this read; the language reads the source again too.
            model.Refresh.Execute(null);
            WpfContext.Complete(model.Reading); WpfContext.Complete(model.ProgramReading);
            Loc.Current.Language = AppLanguage.English;
            WpfContext.Complete(model.ProgramReading);
            WpfContext.Settle(window);
            Assert.Equal(3, catalog.Sources);
            Assert.Equal("100%", view.ZoomLevel.Text);
            Assert.Equal([Visibility.Visible, Visibility.Collapsed, Visibility.Visible], DesktopCapture.Descendants<StackPanel>(view)
                .Where(body => body.Name == "NetworkBody").Select(body => body.Visibility));
            Open(model, "FB_B2_Fbd");
            WpfContext.Settle(window);
            Assert.True(view.LadderView.FitWidth);
            Assert.All(DesktopCapture.Descendants<StackPanel>(view).Where(body => body.Name == "NetworkBody"),
                body => Assert.Equal(Visibility.Visible, body.Visibility));
        }
        finally { window.Close(); }
    });

    /// <summary>Lays out the tab for each kind of program; TIA_WORKBENCH_RENDER_DIR keeps the pictures.</summary>
    [Theory, InlineData(1360, 812), InlineData(1024, 640)]
    public void Program_tab_fits_the_pane_with_the_tools_of_the_Project_page(int width, int height) => LibrariesPageTests.WithStore((user, store) =>
    {
        Install(user);
        string? render = Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR");
        string? output = string.IsNullOrWhiteSpace(render) ? null : Path.GetFullPath(render);
        if (output != null) Directory.CreateDirectory(output);
        foreach (var language in output == null ? new[] { AppLanguage.English } : [AppLanguage.Chinese, AppLanguage.English])
        foreach (var theme in output == null ? new[] { AppTheme.Light } : [AppTheme.Light, AppTheme.Dark])
            wpf.RunWithLanguage(language, () =>
            {
                using var trace = new BindingPathTests.BindingTrace();
                var previous = ThemeManager.Current.Theme;
                ThemeManager.Current.Theme = theme;
                try
                {
                    Render(store, width, height, (window, host) =>
                    {
                        var view = (LibrariesView)window.FindName("LibrariesContent");
                        var model = (LibrariesViewModel)view.DataContext;
                        foreach (var (name, block) in new[] { ("ladder", "FB_Conveyor"), ("fbd", "FB_B2_Fbd"), ("scl", "FC_LimitSpeed"),
                            ("udt", "UDT_Drive"), ("document", "FC_S42_Lad"), ("protected", "FC_Secret") })
                        {
                            string context = $"{name}-{(language == AppLanguage.Chinese ? "zh" : "en")}-{theme.ToString().ToLowerInvariant()}-{width}x{height}";
                            Open(model, block);
                            WpfContext.Settle(host);
                            Assert.Equal(Visibility.Collapsed, view.DetailScroll.Visibility);
                            Assert.Equal((false, true), (view.InterfaceTab.IsChecked, view.ProgramTab.IsChecked));
                            var program = view.Program;
                            foreach (var button in DesktopCapture.Descendants<ButtonBase>(program).Where(button => button.ActualWidth > 0))
                            {
                                var right = button.TranslatePoint(new Point(button.ActualWidth, 0), view.DetailPane).X;
                                Assert.True(right <= view.DetailPane.ActualWidth && button.ActualHeight >= 24, context + ": " + button);
                            }
                            if (model.HasProgramNetworks)
                            {
                                var drawings = DesktopCapture.Descendants<ProjectLadderDiagram>(program).ToArray();
                                Assert.Equal(model.ProgramNetworks.Count, drawings.Length);
                                Assert.All(drawings, drawing => Assert.InRange(drawing.Scale, LadderViewport.MinimumScale, 1));
                                Assert.True(program.LadderView.FitWidth);
                            }
                            if (output == null) continue;
                            WorkbenchRenderTests.SaveRender(host, Path.Combine(output, context + ".png"), width, height);
                            if (name != "ladder") continue;
                            view.Program.NetworkPanel.ScrollToEnd();
                            WpfContext.Settle(host);
                            WorkbenchRenderTests.SaveRender(host, Path.Combine(output, "ladder-box" + context[6..] + ".png"), width, height);
                        }
                    });
                }
                finally { ThemeManager.Current.Theme = previous; }
                Assert.True(string.IsNullOrWhiteSpace(trace.Text), trace.Text);
            });
    });

    [Fact]
    public void Zoom_and_folded_networks_belong_to_the_open_block() => LibrariesPageTests.WithStore((user, store) =>
    {
        Install(user);
        wpf.RunWithLanguage(AppLanguage.Chinese, () => Render(store, 1360, 812, (window, host) =>
        {
            var view = (LibrariesView)window.FindName("LibrariesContent");
            var model = (LibrariesViewModel)view.DataContext;
            Open(model, "FB_Conveyor");
            WpfContext.Settle(host);
            var toggle = DesktopCapture.Descendants<LadderNetworkToggle>(view.Program).First();
            UnifiedDesktopTests.ClickControl(toggle);
            view.Program.LadderView.ActualSize();
            WpfContext.Settle(host);
            Assert.True(view.Program.LadderView.IsCollapsed(model.ProgramNetworks[0]));
            Assert.Equal("100%", view.Program.ZoomLevel.Text);
            Assert.Equal([Visibility.Collapsed, Visibility.Visible, Visibility.Visible], DesktopCapture.Descendants<StackPanel>(view.Program)
                .Where(body => body.Name == "NetworkBody").Select(body => body.Visibility));
            Open(model, "FB_B2_Fbd");
            WpfContext.Settle(host);
            Assert.True(view.Program.LadderView.FitWidth);
            Assert.False(view.Program.LadderView.IsCollapsed(model.ProgramNetworks[0]));
            string copied = "";
            view.Program.CopyText = text => copied = text;
            Open(model, "FC_LimitSpeed");
            WpfContext.Settle(host);
            UnifiedDesktopTests.ClickControl(view.Program.CopySource);
            Assert.Equal(model.ProgramText, copied);
        }));
    });
}
