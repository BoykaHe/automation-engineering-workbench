using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>An FB or FC of a library that is switched on for the AI; the service compares only with those.</summary>
public sealed record LibraryCompareChoice(string Reference, string Name, string Library)
{
    public override string ToString() => Name + " · " + Library;
}

/// <summary>The FB or FC that is open on the Project page.</summary>
public sealed record ProjectCompareBlock(string Plc, string Path, string Name);

/// <summary>
/// "对比": one library block against a block of the project or an exported file, through the operator session. Nothing is changed.
/// </summary>
public sealed class LibraryCompareViewModel : ObservableObject
{
    private const int NamePage = 100;
    private readonly ILibraryCatalog _catalog;
    private readonly McpProjectClient? _host;
    private readonly IDialogService _dialogs;
    private readonly string _wanted;
    private LibraryCompareChoice? _block;
    private LibraryComparison? _result;
    private string _file = "", _failure = "", _unavailable = "";
    private bool _useProject, _busy, _ending;
    private int _calls;
    // A changed choice makes a running comparison out of date.
    private int _request;

    /// <param name="wanted">The library block to start with: its reference, or the name of the project block.</param>
    internal LibraryCompareViewModel(ILibraryCatalog catalog, McpProjectClient? host, IDialogService dialogs, ProjectCompareBlock? project, string wanted)
    {
        _catalog = catalog; _host = host; _dialogs = dialogs; Project = project; _wanted = wanted;
        _useProject = project != null;
        Compare = new(CompareAsync, () => Blocker.Length == 0 && _calls == 0);
        ShowMore = new(ShowMoreAsync, () => Program is { HasMore: true } && _calls == 0);
        Loading = LoadAsync();
    }

    /// <summary>The read of the libraries; tests wait for it.</summary>
    internal Task Loading { get; }
    public ProjectCompareBlock? Project { get; }
    public AsyncCommand Compare { get; }
    /// <summary>Reads the next changed places of the program.</summary>
    public AsyncCommand ShowMore { get; }

    public IReadOnlyList<LibraryCompareChoice> Blocks { get; private set; } = [];
    public LibraryCompareChoice? Block { get => _block; set { if (Set(ref _block, value)) Changed(); } }

    public bool HasProject => Project != null;
    public string ProjectLabel => Project is { } project ? Loc.Current.T("Compare.ProjectBlock", project.Name) : Loc.Current["Compare.NoProjectBlock"];
    public bool UseProject { get => _useProject; set { if (Set(ref _useProject, value)) { Raise(nameof(UseFile)); Changed(); } } }
    public bool UseFile { get => !_useProject; set => UseProject = !value; }
    public string File => _file;
    public string FileLabel => _file.Length == 0 ? Loc.Current["Compare.NoFile"] : Path.GetFileName(_file);

    public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    public string Failure { get => _failure; private set { if (Set(ref _failure, value)) Raise(nameof(HasFailure)); } }
    public bool HasFailure => Failure.Length != 0;
    public string Summary => _result?.Summary ?? "";
    public IReadOnlyList<LibraryComparisonSection> Sections => _result?.Sections ?? [];
    public bool HasResult => _result != null;
    public LibraryProgramDiff? Program => _result?.Program;
    public bool HasProgram => Program != null;

    /// <summary>What is still needed before the comparison can run; empty when it can.</summary>
    public string Blocker => _ending ? Loc.Current["Compare.Ending"] : _host?.Session.SessionKey == null ? Loc.Current["Compare.NeedsSession"]
        : !_host.CanCompareWithLibrary ? Loc.Current["Compare.NeedsTool"]
        : _unavailable.Length != 0 ? _unavailable
        : Block == null ? Loc.Current["Compare.ChooseBlock"]
        : UseFile && _file.Length == 0 ? Loc.Current["Compare.ChooseFile"] : "";
    public bool HasBlocker => Blocker.Length != 0;

    internal void ChooseFile()
    {
        if (_dialogs.OpenFiles(Loc.Current["Compare.OpenFile"], Loc.Current["Compare.FileFilter"])?.FirstOrDefault() is not { } file) return;
        _file = file;
        Raise(nameof(File)); Raise(nameof(FileLabel));
        UseFile = true;
        Changed();
    }

    private async Task LoadAsync()
    {
        try
        {
            var libraries = (await Task.Run(_catalog.Read)).Libraries;
            Blocks = libraries.Where(library => library.EnabledForAi).SelectMany(library => library.Blocks.Where(block => block.Kind is "FB" or "FC")
                .Select(block => new LibraryCompareChoice(block.Reference, block.Name, LibraryRow.Name(library))))
                .DistinctBy(choice => choice.Reference).OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (Blocks.Count == 0) _unavailable = Loc.Current["Compare.NoEnabledLibrary"];
            else if (_wanted.StartsWith("lib:", StringComparison.Ordinal) && Blocks.All(choice => choice.Reference != _wanted))
                _unavailable = Loc.Current["Compare.LibraryOff"];
            _block = Blocks.FirstOrDefault(choice => choice.Reference == _wanted)
                ?? Blocks.FirstOrDefault(choice => string.Equals(choice.Name, _wanted, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Failure = Loc.Current.T("Libraries.ReadFailed", error.Message); }
        Raise(nameof(Blocks)); Raise(nameof(Block));
        RaiseBlocker();
    }

    private void Changed()
    {
        _request++;
        // A call that has been sent runs to its end in the service; until then no other can start.
        _ending = _calls != 0;
        _unavailable = Blocks.Count == 0 ? _unavailable : "";
        Busy = false;
        Failure = "";
        Show(null);
        RaiseBlocker();
    }

    private async Task CompareAsync()
    {
        int request = ++_request;
        Failure = "";
        Show(null);
        Busy = true;
        try
        {
            if (await ReadAsync(request) is { } result) Show(result);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (request == _request) Failure = Loc.Current.T("Compare.Failed", error.Data["McpErrorRefusal"] as string ?? error.Message);
        }
        finally { if (request == _request) Busy = false; }
    }

    // Null when the choice changed meanwhile.
    private async Task<LibraryComparison?> ReadAsync(int request)
    {
        var result = LibraryComparison.From(await CallAsync(0, LibraryComparison.DiffPage));
        // A renamed function has its name in many places; whether anything else differs shows only after them.
        while (request == _request && result.Program is { OnlyName: true, HasMore: true, Read: < LibraryComparison.LargestPage })
        {
            var (offset, limit) = result.Next(NamePage);
            var reply = await CallAsync(offset, limit);
            result = result.WithMore(reply) ?? throw new InvalidOperationException(Loc.Current["Compare.BlockChanging"]);
        }
        return request == _request ? result : null;
    }

    private async Task ShowMoreAsync()
    {
        if (_result is not { Program.HasMore: true } result) return;
        int request = _request;
        Failure = "";
        Busy = true;
        try
        {
            var (offset, limit) = result.Next(LibraryComparison.DiffPage);
            var reply = await CallAsync(offset, limit);
            if (request != _request) return;
            if (result.WithMore(reply) is { } more) { Show(more); return; }
            Show(null);
            if (await ReadAsync(request) is not { } again) return;
            Show(again);
            Failure = Loc.Current["Compare.BlockChanged"];
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (request == _request) Failure = Loc.Current.T("Compare.Failed", error.Data["McpErrorRefusal"] as string ?? error.Message);
        }
        finally { if (request == _request) Busy = false; }
    }

    private async Task<JsonObject> CallAsync(int offset, int limit)
    {
        var source = UseProject && Project is { } project ? new LibraryCompareSource("", project.Plc, project.Path) : new LibraryCompareSource(_file);
        _calls++;
        try { return await _host!.CompareWithLibraryAsync(Block!.Reference, source, offset, limit); }
        finally
        {
            _calls--;
            _ending = false;
            RaiseBlocker();
        }
    }

    private void Show(LibraryComparison? result)
    {
        _result = result;
        Raise(nameof(HasResult)); Raise(nameof(Summary)); Raise(nameof(Sections)); Raise(nameof(Program)); Raise(nameof(HasProgram));
        ShowMore.RaiseCanExecuteChanged();
    }

    private void RaiseBlocker() { Raise(nameof(Blocker)); Raise(nameof(HasBlocker)); Compare.RaiseCanExecuteChanged(); ShowMore.RaiseCanExecuteChanged(); }
}
