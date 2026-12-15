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
using TiaMcp.Logic.ModelContextProtocol;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class SampleProjectTests(WpfContext wpf)
{
    internal static string SampleManifest => Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
        "content", "reference", "samples", "aew-sample-v21", "sample.json");

    /// <summary>Records every session operation; none of them may run in sample mode.</summary>
    private sealed class RecordingSession : IMcpSessionClient
    {
        public List<string> Operations { get; } = [];
        public string? SessionKey => null;
        public JsonObject? State => null;
        public JsonObject? ToolSchema(string tool) => null;
        public event EventHandler<JsonObject>? StateChanged { add { } remove { } }
        public event EventHandler? Detached { add { } remove { } }
        public Task<IReadOnlyList<OperatorSession>> DiscoverAsync(string releaseKey, CancellationToken token = default)
            => Task.FromResult<IReadOnlyList<OperatorSession>>([]);
        public Task AttachAsync(OperatorSession session, CancellationToken token = default) => Record("attach");
        public Task CreateAsync(string releaseKey, CancellationToken token = default) => Record("create");
        public Task<JsonObject> CallAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken token = default)
        {
            Operations.Add(tool);
            return Task.FromException<JsonObject>(new InvalidOperationException("No MCP call in sample mode."));
        }
        private Task Record(string operation) { Operations.Add(operation); return Task.FromException(new InvalidOperationException(operation)); }
        public Task DetachAsync() => Task.CompletedTask;
        public void CancelPending() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static T Find<T>(MainWindow window, string name) => (T)ProjectPageTestSupport.Find(window, name);

    [Fact]
    public void Sample_flag_opens_the_project_page_disconnected_and_traces_a_tag_to_its_ladder_network() => wpf.Run(() =>
    {
        Assert.True(MainViewModel.SampleRequested(["--sample"]));
        Assert.False(MainViewModel.OfflineDemoRequested(["--sample"]));
        var session = new RecordingSession();
        // Every confirmation answers OK, so a refusal comes from the sample and not from the dialog.
        var model = new MainViewModel(new McpProjectClient(session), new FakeDialogService { Result = DialogResult.OK })
            { SampleSource = () => new SampleProjectClient(SampleManifest) };
        var window = new MainWindow(model, false, diagnostics: new FeaturePageFixtures.Diagnostics());
        try
        {
            WpfContext.ShowWindow(window);
            WpfContext.Complete(model.ApplyStartupAsync(["--sample"]));
            window.Navigate("Engineering");
            Assert.True(model.SampleMode);
            Assert.False(model.Session.IsConnected);
            Assert.False(model.OfflineDemo);
            Assert.True(((RadioButton)window.FindName("RailEngineering")).IsEnabled);
            Assert.False(model.ShowConnectionForm);
            Assert.True(model.CanReadProject);
            Assert.Equal(Visibility.Visible, Find<FrameworkElement>(window, "SampleBanner").Visibility);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("BlocksContent")).Visibility);
            Assert.Contains(model.Activity.Entries, entry => entry.Key == "Sample.Opened");
            Assert.Equal("PLC_1", model.Engineering.SelectedDevice?.Name);
            Assert.Contains(model.Engineering.Blocks, row => row.Name == "FC_CoilA");

            model.Engineering.TraceSymbol = "DB_Out.Lamp";
            Assert.Equal(new[] { ("FC_CoilA", 1), ("FC_CoilB", 1) },
                model.Engineering.TraceWriters.Select(row => (row.Writer.Block, row.Writer.Network)).ToArray());
            int? requested = null;
            model.Engineering.NetworkRequested += number => requested = number;
            WpfContext.Complete(model.Engineering.OpenWriterAsync(model.Engineering.TraceWriters[0]));
            Assert.Equal("FC_CoilA", model.Engineering.FocusedBlock?.Name);
            Assert.Equal(1, requested);
            Assert.Contains(model.Engineering.Networks, network => network.Number == 1 && network.HasDiagram);
            Assert.True(Find<ToggleButton>(window, "VisualTab").IsChecked);
            model.Engineering.TraceSymbol = "DB_Out.Latched";
            WpfContext.Complete(model.Engineering.OpenWriterAsync(model.Engineering.TraceWriters[1]));
            Assert.Equal(("FC_Latch", 2), (model.Engineering.FocusedBlock?.Name, requested));
            var blocks = (BlocksView)window.FindName("BlocksContent");
            Assert.True(blocks.LadderView.ScrollToNetwork(2));
            Assert.False(blocks.LadderView.ScrollToNetwork(3));

            model.Engineering.TraceSymbol = "B2_Start";
            Assert.Empty(model.Engineering.TraceWriters);
            Assert.True(model.Engineering.TraceEmpty);

            // The page never offers a write, transfer or compile on the sample; the client refusal below is the backstop.
            Assert.False(model.Engineering.CanPreviewDownload);
            model.Engineering.OutputDirectory = Path.GetTempPath();
            foreach (var command in new[] { model.Engineering.Compile, model.Engineering.Inspect, model.Engineering.Save,
                model.Engineering.Export, model.Engineering.Import, model.Engineering.SaveToLibrary })
                Assert.False(command.CanExecute(null));
            Assert.False(Find<Button>(window, "ToolbarCompile").IsEnabled);

            // External control sees no device or block of the sample, even with a block checked.
            model.Engineering.Blocks[0].Selected = true;
            WpfContext.Settle(window);
            var snapshot = window.ControlSurface.Snapshot;
            Assert.Null(snapshot.Read(new TiaMcp.Core.Protocol.WorkbenchReadStateArguments()).Device);
            var selection = snapshot.Read(new TiaMcp.Core.Protocol.WorkbenchReadSelectionArguments());
            Assert.Null(selection.Device);
            Assert.Null(selection.FocusedBlock);
            Assert.Empty(selection.CheckedBlocks!);

            // Closing the sample returns the page to its disconnected state.
            Find<Button>(window, "CloseSampleButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WpfContext.Settle(window);
            Assert.False(model.SampleMode);
            Assert.True(model.ShowConnectionForm);
            Assert.Empty(model.Engineering.Blocks);
            Assert.Contains(model.Activity.Entries, entry => entry.Key == "Sample.Closed");
            Assert.Empty(session.Operations);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Sample_button_opens_only_while_disconnected_and_a_connection_ends_the_sample() => wpf.Run(() =>
    {
        var model = ProjectPageTestSupport.Model(connected: false);
        model.SampleSource = () => new SampleProjectClient(SampleManifest);
        var window = new MainWindow(model, false, diagnostics: new FeaturePageFixtures.Diagnostics());
        try
        {
            WpfContext.ShowWindow(window);
            window.Navigate("Engineering");
            var button = Find<Button>(window, "OpenSampleButton");
            Assert.True(button.IsVisible);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WpfContext.Settle(window, () => model.SampleMode && !model.Busy);
            Assert.True(model.SampleMode);
            Assert.False(model.Session.IsConnected);
            model.Session.Connect.Execute(null);
            WpfContext.Settle(window, () => model.Session.IsConnected && !model.Busy);
            Assert.True(model.Session.IsConnected);
            Assert.False(model.SampleMode);
            Assert.Contains(model.Activity.Entries, entry => entry.Key == "Sample.Closed");
            WpfContext.Complete(model.OpenSampleAsync());
            Assert.False(model.SampleMode);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_malformed_sample_manifest_is_reported_and_leaves_the_page_disconnected() => wpf.Run(() =>
    {
        string folder = Directory.CreateTempSubdirectory("aew-sample-").FullName;
        try
        {
            string manifest = Path.Combine(folder, "sample.json");
            File.WriteAllText(manifest, "{ \"name\": \"Broken\" }");
            var model = ProjectPageTestSupport.Model(connected: false);
            model.SampleSource = () => new SampleProjectClient(manifest);
            WpfContext.Complete(model.OpenSampleAsync());
            Assert.False(model.SampleMode);
            Assert.True(model.ShowConnectionForm);
            Assert.Contains(model.Activity.Entries, entry => entry.Key == "Sample.Invalid");
        }
        finally { Directory.Delete(folder, true); }
    });

    [Fact]
    public async Task Every_write_session_and_transfer_path_of_the_sample_is_refused()
    {
        using var sample = new SampleProjectClient(SampleManifest);
        string refused = Loc.Current["Sample.ReadOnly"];
        void Refused(Action action) => Assert.Equal(refused, Assert.Throws<InvalidOperationException>(action).Message);
        Refused(() => sample.AttachSession(false, "21"));
        Refused(() => sample.ConnectAsync(false));
        Refused(() => sample.DisconnectAsync());
        Refused(() => sample.OpenProjectAsync("x.ap21"));
        Refused(() => sample.SaveProjectAsync());
        Refused(() => sample.CompileAsync("PLC_1"));
        Refused(() => sample.InspectAsync("PLC_1", null));
        Refused(() => sample.ExportBlocksAsync("PLC_1", ["FC_CoilA"], Path.GetTempPath(), ExportFormat.SimaticMl));
        Refused(() => sample.ImportBlocksAsync("PLC_1", ["FC_CoilA.xml"], true));
        Assert.Equal(11, (await sample.ListBlocksAsync("PLC_1")).Count);
        Assert.Equal(["B2_Start", "B2_Lamp", "B2_Out"], (await sample.ListPlcTagsAsync("PLC_1", "", true)).Select(tag => tag.Name));
        Assert.Contains(await sample.ReadInterfaceAsync("PLC_1", "FC_CoilA"), member => member is { Section: "Input", Name: "In1" });
    }

    [Fact]
    public async Task Sample_block_logic_equals_what_the_host_hands_the_diagram()
    {
        using var sample = new SampleProjectClient(SampleManifest);
        foreach (var block in await sample.ListBlocksAsync("PLC_1"))
        {
            string xml = File.ReadAllText(Path.Combine(sample.BlocksDirectory, block.Name + ".xml"));
            var logic = await sample.ReadBlockLogicAsync("PLC_1", block.Path!);
            // DescribePlcBlockLogic's readable text and the network source ParkNetworks holds for the Workbench.
            Assert.Equal(LadTextRenderer.Render(xml), logic.Readable);
            bool diagram = block.ProgrammingLanguage is "LAD" or "FBD";
            Assert.Equal(diagram ? PlcProgramRenderer.NetworkSource(xml) : null, logic.NetworkXml);
            if (!diagram) continue;
            var lines = logic.Readable.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
            Assert.All(ProjectLadderNetwork.FromXml(logic.NetworkXml!, lines), network => Assert.True(network.HasDiagram, block.Name));
        }
    }
}
