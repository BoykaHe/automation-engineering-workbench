using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Data;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

public enum ProjectDocument { Render, Compile, Tags, Interface, Hmi, SoftwareUnit }

/// <summary>Owns devices, block selection and engineering operations.</summary>
public sealed partial class EngineeringViewModel : ObservableObject, IDisposable
{
    private readonly IProjectClient _host;
    // The read-only sample replaces the host for every read while it is open; the session keeps the host.
    private SampleProjectClient? _sample;
    private IProjectClient Client => _sample ?? _host;
    private readonly IDialogService _dialogs;
    private readonly WorkbenchActivity _activity;
    private string _outputDirectory = string.Empty;
    private string _blockFilter = string.Empty;
    internal const string DefaultNamePattern = "^(OB|FB|FC|DB|UDT)_";
    private string _namePattern = DefaultNamePattern;
    private DeviceInfo? _selectedDevice;
    private bool _sourceFormat;
    private bool _suppressDeviceLoad;
    private bool _loadDeviceWhenIdle;
    private Task _blockLoad = Task.CompletedTask;
    private DeviceNode? _activeNode;
    private int _readGeneration;
    private int _tagGeneration;
    private IReadOnlyList<TagInfo> _plcTags = [];
    private LocalizedText _tagStatus = LocalizedText.Empty;
    private string _tagTable = "";
    public string TagTable { get => _tagTable; set => Set(ref _tagTable, value); }
    private ProjectDocument _document;
    public ProjectDocument Document { get => _document; set => Set(ref _document, value); }
    private BlockRow? _focusedBlock;
    public BlockRow? FocusedBlock
    {
        get => _focusedBlock;
        set
        {
            if (_focusedBlock == value) return;
            if (_focusedBlock != null) _focusedBlock.IsFocused = false;
            if (value != null) value.IsFocused = true;
            Set(ref _focusedBlock, value);
            VerifyImport = false; Raise(nameof(CanVerifyImport));
            ResetSource();
        }
    }
    public IReadOnlyList<TagInfo> PlcTags { get => _plcTags; private set => Set(ref _plcTags, value); }
    public string TagStatus => _tagStatus.Resolve();
    public bool CanReadTags => !_activity.Busy && SelectedDevice?.Category == "Plc";

    public async Task ReadTagsAsync()
    {
        if (SelectedDevice is not { Category: "Plc" } device) return;
        int generation = _tagGeneration;
        await _blockLoad;
        if (generation != _tagGeneration || !CanReadTags) return;
        await ReadDocumentAsync("Project.LoadingTags", string.IsNullOrEmpty(TagTable) ? device.Name ?? "" : device.Name + "/" + TagTable, async token =>
        {
            PlcTags = [];
            TagCount = null;
            Set(ref _tagStatus, LocalizedText.Working("Project.LoadingTags"), nameof(TagStatus));
            try
            {
                var tags = await Client.ListPlcTagsAsync(device.Id ?? "", TagTable, includeUnits: true, token);
                token.ThrowIfCancellationRequested();
                if (generation != _tagGeneration) return;
                PlcTags = tags;
                TagCount = tags.Count;
                Set(ref _tagStatus, tags.Count == 0 ? LocalizedText.Key("Project.EmptyTags") : LocalizedText.Empty, nameof(TagStatus));
                _activity.SetStatus("Project.TagsRead", kind: null, tags.Count);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (generation == _tagGeneration) Set(ref _tagStatus, LocalizedText.Key("Session.CancelledRead"), nameof(TagStatus));
                throw;
            }
            catch (Exception error)
            {
                if (generation != _tagGeneration) return;
                Set(ref _tagStatus, LocalizedText.Literal(error.Message), nameof(TagStatus));
                throw;
            }
        });
    }

    public EngineeringViewModel(IProjectClient client, IDialogService dialogs, WorkbenchActivity activity)
    {
        _host = client;
        _dialogs = dialogs;
        _activity = activity;
        Blocks = new ObservableCollection<BlockRow>();
        BlocksView = CollectionViewSource.GetDefaultView(Blocks);
        BlocksView.Filter = FilterBlock;
        Devices.CollectionChanged += (_, _) => Raise(nameof(HasDevices));
        Blocks.CollectionChanged += OnBlocksChanged;
        Loc.Current.LanguageChanged += OnLanguageChanged;
        _activity.PropertyChanged += OnActivityChanged;
        ((INotifyCollectionChanged)_activity.Entries).CollectionChanged += OnResultEntry;

        RetrySource = new AsyncCommand(ReadFocusedBlockAsync, () => SourceFailed && !_activity.Busy);
        Refresh = new AsyncCommand(RefreshBlocksAsync, () => !_activity.Busy && SelectedDevice is not null);
        // The read-only sample never offers a write, transfer or compile; SampleProjectClient refuses them as well. A project in an older
        // file version offers no write, compile or save; the host refuses them as well.
        Export = Command(ExportAsync, () => !_activity.Busy && !IsSample && SelectedDevice?.Category == "Plc" && OutputDirectory.Length > 0);
        Import = Command(ImportAsync, () => !_activity.Busy && !IsReadOnlyProject && SelectedDevice?.Category == "Plc");
        Compile = new AsyncCommand(CompileAsync, () => !_activity.Busy && !IsReadOnlyProject && SelectedDevice?.Category == "Plc");
        Inspect = new AsyncCommand(InspectAsync, () => !_activity.Busy && !IsSample && SelectedDevice?.Category == "Plc");
        Save = new AsyncCommand(SaveAsync, () => !_activity.Busy && !IsReadOnlyProject && SelectedDevice is not null);
    }

    public ObservableCollection<DeviceInfo> Devices { get; } = [];

    public ObservableCollection<BlockRow> Blocks { get; }

    public IReadOnlyList<string> Screens { get; private set; } = [];
    public int? HmiScreens { get; private set; }
    public int? HmiTags { get; private set; }
    public int? HmiAlarms { get; private set; }
    private void ClearHmi()
    {
        Screens = []; HmiScreens = HmiTags = HmiAlarms = null;
        Raise(nameof(Screens)); Raise(nameof(HmiScreens)); Raise(nameof(HmiTags)); Raise(nameof(HmiAlarms));
    }

    private IReadOnlyList<SoftwareUnitInfo> _units = [];
    private SoftwareUnitInfo? _selectedUnit;
    public SoftwareUnitInfo? SelectedUnit { get => _selectedUnit; internal set { if (Set(ref _selectedUnit, value)) ClearUnitSource(); } }

    public ICollectionView BlocksView { get; }

    /// <summary>The active PLC’s unfiled blocks, user folders and other software categories.</summary>
    public ObservableCollection<BlockNode> BlockTree { get; } = [];

    /// <summary>The devices as TIA shows them: the project, its device groups, then the devices.</summary>
    public ObservableCollection<DeviceNode> DeviceTree { get; } = [];
    public IEnumerable<DeviceNode> ProjectDevices => DeviceTree.SelectMany(root => root.Children).OrderBy(node => node.Category == "Hmi");

    public AsyncCommand RetrySource { get; }
    public AsyncCommand Refresh { get; }
    private AsyncCommand Command(Func<Task> execute, Func<bool> enabled) => _host is McpProjectClient
        ? new McpPanelCommand(execute, enabled) : new AsyncCommand(execute, enabled);
    [PrefillTarget(Executes = "mcp")]
    public AsyncCommand Export { get; }
    [PrefillTarget(Executes = "mcp")]
    public AsyncCommand Import { get; }
    private string _importPathsText = "";
    private bool _importOverwrite;
    public string ImportPathsText { get => _importPathsText; set => Set(ref _importPathsText, value); }
    public bool ImportOverwrite
    {
        get => _importOverwrite;
        set { if (Set(ref _importOverwrite, value)) { VerifyImport = false; Raise(nameof(CanVerifyImport)); } }
    }
    private bool _verifyImport;
    public bool VerifyImport { get => _verifyImport; set => Set(ref _verifyImport, value); }
    public bool CanVerifyImport => ImportOverwrite && FocusedBlock != null && Client is McpProjectClient { SupportsVerifiedImport: true };
    private CompileResult? _lastCompile;
    public CompileResult? LastCompile
    {
        get => _lastCompile;
        private set
        {
            if (!Set(ref _lastCompile, value)) return;
            Raise(nameof(CompileSummary));
            Raise(nameof(DiagnosticCount));
            Raise(nameof(CompilerMessages));
        }
    }

    private bool IsReadOnlyProject => IsSample || Client is McpProjectClient { OlderProject: not null };
    public AsyncCommand Compile { get; }
    public AsyncCommand Inspect { get; }
    public AsyncCommand Save { get; }

    public string OutputDirectory
    {
        get => _outputDirectory;
        set { if (Set(ref _outputDirectory, value)) Export.RaiseCanExecuteChanged(); }
    }

    public string NamePattern
    {
        get => _namePattern;
        set
        {
            if (Set(ref _namePattern, value)) { Raise(nameof(RulePatternStatus)); Raise(nameof(EnabledRules)); }
        }
    }
    public IEnumerable<string> EnabledRules
    {
        get
        {
            var options = new TiaOpenness.Core.Abstractions.InspectionOptions { BlockNamePattern = NamePattern };
            if (!string.IsNullOrWhiteSpace(options.BlockNamePattern)) yield return Loc.Current["Project.RuleNaming"];
            if (options.FlagInconsistentBlocks) yield return Loc.Current["Project.RuleBuild"];
            yield return Loc.Current["Project.RuleProtection"];
            if (options.RequireBlockComment) yield return Loc.Current["Project.RuleAuthors"];
        }
    }
    public string RulePatternStatus
    {
        get
        {
            if (string.IsNullOrWhiteSpace(NamePattern)) return Loc.Current["Project.RuleEmpty"];
            try
            {
                _ = new Regex(NamePattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                return Loc.Current["Project.RuleValid"];
            }
            catch (ArgumentException error) { return error.Message; }
        }
    }

    public bool SourceFormat { get => _sourceFormat; set { if (Set(ref _sourceFormat, value)) Raise(nameof(CanStripVolatile)); } }
    private bool _stripVolatile;
    public bool StripVolatile { get => _stripVolatile; set => Set(ref _stripVolatile, value); }
    public bool CanStripVolatile => !SourceFormat && Client is McpProjectClient { SupportsVolatileFilter: true };

    public bool HasDevices => Devices.Count > 0;

    public bool HasBlocks => Blocks.Count > 0;
    private string? _loadedDeviceId;
    internal string? LoadedDeviceId
    {
        get => _loadedDeviceId;
        private set { if (Set(ref _loadedDeviceId, value)) Raise(nameof(EmptyBlockList)); }
    }
    private bool _emptyDeviceList;
    public bool EmptyDeviceList { get => _emptyDeviceList; private set => Set(ref _emptyDeviceList, value); }
    public bool EmptyBlockList => LoadedDeviceId != null && Blocks.Count == 0;

    public string BlockFilter
    {
        get => _blockFilter;
        set
        {
            if (!Set(ref _blockFilter, value)) return;
            BlocksView.Refresh();
            RebuildTree();
        }
    }

    public DeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!Set(ref _selectedDevice, value)) return;
            Raise(nameof(CanReadTags));
            Raise(nameof(CanStripVolatile));
            Raise(nameof(CanExportXml));
            ResetDownloadTarget();
            _readGeneration++;
            _tagGeneration++;
            Document = ProjectDocument.Render;
            FocusedBlock = null;
            SelectedUnit = null;
            _units = [];
            ClearHmi();
            PlcTags = [];
            Set(ref _tagStatus, LocalizedText.Empty, nameof(TagStatus));
            TagCount = null;
            LastCompile = null;
            TagTable = "";
            LoadedDeviceId = null;
            foreach (var row in Blocks) row.PropertyChanged -= OnRowChanged;
            Blocks.Clear();
            BlockTree.Clear();
            if (_activeNode != null)
            {
                _activeNode.IsActive = false;
                _activeNode.HasSafetyBlocks = false;
                _activeNode.IsExpanded = false;
                _activeNode.ShowBlocks([]);
                _activeNode.ShowUnits([]);
            }
            _activeNode = DeviceTree.SelectMany(root => root.DeviceNodes()).FirstOrDefault(node => node.Device == value);
            if (_activeNode != null) { _activeNode.IsActive = true; _activeNode.IsExpanded = true; }
            Raise(nameof(CanPreviewDownload));
            foreach (var command in new[] { Refresh, Export, Import, Compile, Inspect, Save, RetrySource, SaveToLibrary })
            {
                command.RaiseCanExecuteChanged();
            }
            // A device picked in the list loads its blocks. Suppressed while the app selects one
            // itself, where the caller awaits the load instead of racing this fire-and-forget one.
            _loadDeviceWhenIdle = value is not null && !_suppressDeviceLoad && _activity.Busy;
            if (value is not null && !_suppressDeviceLoad && !_loadDeviceWhenIdle) _ = RefreshBlocksAsync();
        }
    }

    public string SelectionSummary
    {
        get
        {
            var selected = Blocks.Count(b => b.Selected);
            return selected == 0
                ? Loc.Current.T("Blocks.Count", Blocks.Count)
                : Loc.Current.T("Blocks.Selected", selected, Blocks.Count);
        }
    }

    private void OnBlocksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Raise(nameof(HasBlocks));
        Raise(nameof(EmptyBlockList));
        Raise(nameof(SelectionSummary));
    }


    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BlockRow.Selected)) return;

        Raise(nameof(SelectionSummary));

        // Folders show what their blocks add up to, so ticking one block can change the tick of
        // every folder above it.
        foreach (var node in BlockTree) node.Refresh();
    }



    public void SelectAll(bool selected)
    {
        foreach (var row in BlocksView.Cast<BlockRow>()) row.Selected = selected;
    }

    public void BrowseOutput()
    {
        var folder = _dialogs.OpenFolder(Loc.Current["Dialog.Export.Title"]);
        if (folder is not null) OutputDirectory = folder;
    }

    internal void ClearPresentation()
    {
        LastCompile = null;
        EmptyDeviceList = false;
        LoadedDeviceId = null;
        SelectedDevice = null;
        Devices.Clear();
        foreach (var row in Blocks) row.PropertyChanged -= OnRowChanged;
        Blocks.Clear();
        BlockTree.Clear();
        DeviceTree.Clear();
        Raise(nameof(ProjectDevices));
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Raise(nameof(RulePatternStatus)); Raise(nameof(EnabledRules)); Raise(nameof(LogicModeLabel));
        Raise(nameof(TagStatus));
        Raise(nameof(SourceStatus)); Raise(nameof(SourceErrorTitle));
        Raise(nameof(LineCountLabel));
        Raise(nameof(CompileSummary));
        Raise(nameof(SelectionSummary));
        foreach (var row in Blocks) row.RefreshLocalizedText();
        // The tree carries TIA's category names, which are captured when it is built.
        RebuildTree();
    }

    private void OnActivityChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(WorkbenchActivity.Busy)) return;
        if (!_activity.Busy && _loadDeviceWhenIdle)
        {
            _loadDeviceWhenIdle = false;
            _ = RefreshBlocksAsync();
        }
        Raise(nameof(CanReadTags));
        Raise(nameof(CanPreviewDownload));
        foreach (var command in new[] { Refresh, Export, Import, Compile, Inspect, Save, RetrySource, SaveToLibrary }) command.RaiseCanExecuteChanged();
    }
    private void OnResultEntry(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems?.OfType<WorkbenchActivity.Entry>().Any(entry => entry.Key is "Status.CompileResult" or "Status.InspectResult") == true)
            Document = ProjectDocument.Compile;
    }
    public void Dispose()
    {
        CancelDocumentRead();
        _sourceRequest++;
        Loc.Current.LanguageChanged -= OnLanguageChanged;
        _activity.PropertyChanged -= OnActivityChanged;
        ((INotifyCollectionChanged)_activity.Entries).CollectionChanged -= OnResultEntry;
    }
}
