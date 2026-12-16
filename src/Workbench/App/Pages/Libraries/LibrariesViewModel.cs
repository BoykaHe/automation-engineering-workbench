using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Threading;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>
/// Page 7, the component libraries (ADR 0057): reads them in this process when the page is shown and after a write, switches a library
/// on or off for the AI through the operator session, and installs the built-in demo library.
/// </summary>
public sealed class LibrariesViewModel : ObservableObject, IDisposable
{
    private readonly ILibraryCatalog _catalog;
    private readonly McpProjectClient? _host;
    private readonly WorkbenchActivity _activity;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private LibraryInventory? _inventory;
    private LibraryMatches? _matches;
    private LibraryRow? _selectedLibrary;
    private LibraryBlockRow? _selectedBlock;
    private LocalizedText _failure = LocalizedText.Empty;
    private string _search = "";
    // A read or search whose number is no longer current was overtaken, or the page closed: its result is dropped.
    private int _read, _query;
    private bool _shown, _loading, _applying, _disposed;

    internal LibrariesViewModel(ILibraryCatalog catalog, McpProjectClient? host, WorkbenchActivity activity)
    {
        _catalog = catalog; _host = host; _activity = activity;
        Refresh = new(() => Reading = ReadAsync());
        Switch = new(SwitchAsync, () => SwitchBlocker == null && SelectedLibrary != null && !_activity.Busy);
        InstallDemo = new(InstallDemoAsync, () => !_activity.Busy);
        Loc.Current.LanguageChanged += OnLanguageChanged;
        _activity.PropertyChanged += OnActivityChanged;
        if (_host == null) return;
        _host.Session.StateChanged += OnSessionChanged;
        _host.Session.Detached += OnSessionChanged;
    }

    public AsyncCommand Refresh { get; }
    /// <summary>Turns the selected library on or off for the AI.</summary>
    public AsyncCommand Switch { get; }
    public AsyncCommand InstallDemo { get; }

    /// <summary>The latest read and the latest search; tests wait for them.</summary>
    internal Task Reading { get; private set; } = Task.CompletedTask;
    internal Task Searching { get; private set; } = Task.CompletedTask;

    public bool Loading { get => _loading; private set => Set(ref _loading, value); }
    public bool HasLibraries => _inventory is { Libraries.Count: > 0 };
    /// <summary>Only a finished read without any component library shows the empty state.</summary>
    public bool IsEmpty => _inventory is { Libraries.Count: 0 };

    public IReadOnlyList<LibraryRow> Libraries { get; private set; } = [];
    /// <summary>The blocks of the selected library, grouped into program blocks and data types.</summary>
    public ICollectionView? Blocks { get; private set; }
    public IReadOnlyList<LibraryIssueRow> Issues { get; private set; } = [];
    public bool HasIssues => Issues.Count != 0;

    public LibraryRow? SelectedLibrary
    {
        get => _selectedLibrary;
        set { if (!_applying && value != null && !ReferenceEquals(value, _selectedLibrary)) Select(value, null); }
    }

    public LibraryBlockRow? SelectedBlock
    {
        get => _selectedBlock;
        set { if (!_applying && value != null) Set(ref _selectedBlock, value); }
    }
    public bool HasSelectedBlock => _selectedBlock != null;

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value)) Searching = SearchAsync(); }
    }

    /// <summary>Why the list is empty or shortened by the search; empty when neither.</summary>
    public string SearchNote => _matches == null ? "" : Libraries.Count == 0 ? Loc.Current.T("Libraries.NoMatch", _search.Trim())
        : _matches.Truncated ? Loc.Current.T("Libraries.Truncated", _matches.Blocks.Count) : "";
    public bool HasSearchNote => SearchNote.Length != 0;

    /// <summary>The last read or write that did not work, until the next one.</summary>
    public string Failure => _failure.Resolve();
    public bool HasFailure => Failure.Length != 0;

    public bool EnabledForAi => SelectedLibrary?.EnabledForAi == true;
    private string? SwitchBlocker => _host?.Session.SessionKey == null ? Loc.Current["Libraries.SwitchNeedsSession"]
        : !_host.CanSwitchLibrary ? Loc.Current["Libraries.SwitchNeedsTool"] : null;
    /// <summary>What the switch does, or why it is unavailable and what to do (NAV-05).</summary>
    public string SwitchHint => SwitchBlocker ?? Loc.Current["Libraries.SwitchHelp"];

    /// <summary>The official Siemens libraries to look up in SIOS; text only, nothing is fetched.</summary>
    public IReadOnlyList<SiemensLibraryRow> SiemensLibraries =>
    [
        new("LBC", "109792175", Loc.Current["Libraries.SiemensLbc"]),
        new("LGF", "109479728", Loc.Current["Libraries.SiemensLgf"]),
        new("LPMLV2022", "109821198", Loc.Current["Libraries.SiemensLpml"]),
        new("LAxisCtrl", "109925893", Loc.Current["Libraries.SiemensAxis"]),
        new("LSINAExt", "109747655", Loc.Current["Libraries.SiemensSina"]),
        new("LCommSuite", "109780503", Loc.Current["Libraries.SiemensComm"]),
    ];

    /// <summary>Showing the page reads the libraries; leaving it drops whatever is still running.</summary>
    internal void SetShown(bool shown)
    {
        if (_disposed) return;
        _shown = shown;
        if (shown) Reading = ReadAsync();
        else Stop();
    }

    /// <summary>A library was saved from the Project page; a hidden page reads again when it is shown.</summary>
    internal void OnLibrarySaved(object? sender, ComponentLibraryChangedEventArgs e) { if (_shown) Reading = ReadAsync(); }

    private async Task ReadAsync()
    {
        int read = ++_read;
        Loading = true;
        try
        {
            var inventory = await Task.Run(_catalog.Read);
            if (read != _read) return;
            _inventory = inventory;
            Fail(LocalizedText.Empty);
            // The blocks may have changed under a search, so it runs again on the new list.
            if (_search.Trim().Length != 0) await (Searching = SearchAsync());
            else Apply();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (read == _read) Fail(LocalizedText.Key("Libraries.ReadFailed", error.Message));
        }
        finally { if (read == _read) Loading = false; }
    }

    private async Task SearchAsync()
    {
        int query = ++_query;
        string text = _search.Trim();
        if (text.Length == 0) { _matches = null; Apply(); return; }
        try
        {
            var matches = await Task.Run(() => _catalog.Search(text));
            if (query != _query) return;
            _matches = matches;
            Apply();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (query == _query) Fail(LocalizedText.Key("Libraries.ReadFailed", error.Message));
        }
    }

    // Rebuilds the rows from the last read and search in the current language and keeps the selection where it still exists.
    private void Apply()
    {
        if (_inventory == null) return;
        string? library = _selectedLibrary?.Library.Key, block = _selectedBlock?.Name;
        Libraries = _inventory.Libraries.Select(Row).Where(row => _matches == null || row.Shown.Count != 0).ToArray();
        Issues = _inventory.Issues.Select(issue => new LibraryIssueRow(issue)).ToArray();
        _applying = true;
        try { Raise(nameof(Libraries)); }
        finally { _applying = false; }
        Select(Libraries.FirstOrDefault(row => row.Library.Key == library) ?? Libraries.FirstOrDefault(), block);
        foreach (string name in new[] { nameof(Issues), nameof(HasIssues), nameof(HasLibraries), nameof(IsEmpty), nameof(SearchNote),
            nameof(HasSearchNote) }) Raise(name);

        LibraryRow Row(ComponentLibrary item) => new(item, item.Blocks.Where(card => _matches == null || _matches.Blocks.Contains((item.Key, card.Name)))
            .OrderBy(card => card.Kind == "UDT").ThenBy(card => card.Name, StringComparer.OrdinalIgnoreCase)
            .Select(card => new LibraryBlockRow(item, card)).ToArray());
    }

    private void Select(LibraryRow? library, string? block)
    {
        _selectedLibrary = library;
        var rows = library?.Shown ?? [];
        var view = new ListCollectionView(rows.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(LibraryBlockRow.Group)));
        Blocks = view;
        // The list clears its selection when its items change; that is not the operator's choice.
        _applying = true;
        try { Raise(nameof(SelectedLibrary)); Raise(nameof(Blocks)); }
        finally { _applying = false; }
        _selectedBlock = rows.FirstOrDefault(row => row.Name == block) ?? rows.FirstOrDefault();
        Raise(nameof(SelectedBlock));
        Raise(nameof(HasSelectedBlock));
        Raise(nameof(EnabledForAi));
        Switch.RaiseCanExecuteChanged();
    }

    private async Task SwitchAsync()
    {
        if (SelectedLibrary is not { } row || _host == null) return;
        var library = row.Library;
        bool enable = !library.EnabledForAi;
        Fail(LocalizedText.Empty);
        await _activity.Guarded("Libraries.Switching", async () =>
        {
            try
            {
                await _host.SwitchLibraryAsync(library.Id, library.Version, enable);
                if (enable) _activity.SetStatus("Libraries.SwitchedOn", ToastKind.Success, row.Title);
                else _activity.SetStatus("Libraries.SwitchedOff", ToastKind.Success, row.Title);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Fail(LocalizedText.Key("Libraries.SwitchFailed", error.Data["McpErrorRefusal"] as string ?? error.Message));
                _activity.SetStatus("Libraries.SwitchFailed", (ToastKind?)null, error.Message);
            }
            _activity.AppendStatus();
        }, row.Title);
        // The switch already moved under the pointer; it goes back to what the store says until the read below confirms the change.
        Raise(nameof(EnabledForAi));
        // A refused or unconfirmed write may still have reached the store, so the page shows what is really there.
        if (_shown) await KeepFailure(ReadAsync);
    }

    private async Task InstallDemoAsync()
    {
        Fail(LocalizedText.Empty);
        await _activity.Guarded("Libraries.DemoInstalling", async () =>
        {
            try
            {
                await Task.Run(_catalog.InstallDemo);
                _activity.SetStatus("Libraries.DemoInstalled", ToastKind.Success);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Fail(LocalizedText.Key("Libraries.DemoFailed", error.Message));
                _activity.SetStatus("Libraries.DemoFailed", (ToastKind?)null, error.Message);
            }
            _activity.AppendStatus();
        });
        if (_shown) await KeepFailure(ReadAsync);
    }

    // The read after a write clears the failure of an earlier read, not the one the write just reported.
    private async Task KeepFailure(Func<Task> read)
    {
        var failure = _failure;
        await (Reading = read());
        if (failure.Resolve().Length != 0 && !HasFailure) Fail(failure);
    }

    internal void IdCopied(string id) => _activity.Notify(ToastKind.Success, LocalizedText.Key("Libraries.IdCopied", id), "library-id");
    internal void CopyFailed(string message) => _activity.Notify(ToastKind.Error, LocalizedText.Literal(message), "library-id");

    private void Fail(LocalizedText failure) { _failure = failure; Raise(nameof(Failure)); Raise(nameof(HasFailure)); }

    private void OnActivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkbenchActivity.Busy)) return;
        Switch.RaiseCanExecuteChanged();
        InstallDemo.RaiseCanExecuteChanged();
    }

    // The session client reports from its own thread.
    private void OnSessionChanged(object? sender, object e) => _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
    {
        if (_disposed) return;
        Raise(nameof(SwitchHint));
        Switch.RaiseCanExecuteChanged();
    }));

    private void OnLanguageChanged(object? sender, EventArgs e) { Apply(); Raise(null); }

    private void Stop() { _read++; _query++; Loading = false; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shown = false;
        Stop();
        Loc.Current.LanguageChanged -= OnLanguageChanged;
        _activity.PropertyChanged -= OnActivityChanged;
        if (_host == null) return;
        _host.Session.StateChanged -= OnSessionChanged;
        _host.Session.Detached -= OnSessionChanged;
    }
}
