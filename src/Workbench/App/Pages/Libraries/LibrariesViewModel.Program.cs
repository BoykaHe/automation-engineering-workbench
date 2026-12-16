using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>The program tab of the selected block. Its source is read and drawn only while the tab is open; a newer selection wins.</summary>
public sealed partial class LibrariesViewModel
{
    private sealed record ProgramRequest(Services.ComponentLibrary Library, LibraryBlockRow Block)
    {
        internal (string, string) Key => (Library.Key, Block.Name);
    }

    // Holding an arrow key passes many blocks; only the one it rests on is loaded.
    internal static TimeSpan ProgramDelay { get; } = TimeSpan.FromMilliseconds(150);

    private bool _showProgram, _readingProgram, _programLoop;
    private LibraryProgram? _program;
    // The block the view was opened for, and the one whose source is shown or asked for; the second is forgotten when the libraries are read again.
    private (string Library, string Block)? _programView, _programOf;
    private ProgramRequest? _programWanted;
    private CancellationTokenSource? _programLoad;

    /// <summary>The loop that reads programs; tests wait for it.</summary>
    internal Task ProgramReading { get; private set; } = Task.CompletedTask;
    /// <summary>Another block opens: the view starts again at its own zoom with every network unfolded.</summary>
    internal event EventHandler? ProgramOpened;

    public bool ShowProgram
    {
        get => _showProgram;
        set
        {
            if (!Set(ref _showProgram, value)) return;
            Raise(nameof(ShowInterface));
            OpenProgram();
        }
    }
    public bool ShowInterface { get => !_showProgram; set => ShowProgram = !value; }

    public bool ReadingProgram { get => _readingProgram; private set => Set(ref _readingProgram, value); }
    public IReadOnlyList<ProjectLadderNetwork> ProgramNetworks => _program?.Networks ?? [];
    public bool HasProgramNetworks => ProgramNetworks.Count != 0;
    public bool HasUnconnectedPins => ProgramNetworks.Any(network => network.HasPinMark(unresolved: false));
    public bool HasUnresolvedPins => ProgramNetworks.Any(network => network.HasPinMark(unresolved: true));
    public IReadOnlyList<string> ProgramLines => _program?.Lines ?? [];
    public bool HasProgramLines => ProgramLines.Count != 0;
    public string ProgramLanguage => _program?.Language ?? "";
    internal string ProgramText => _program?.Text ?? "";
    public IReadOnlyList<LibraryMemberRow> ProgramMembers => _program?.Members ?? [];
    public bool HasProgramMembers => ProgramMembers.Count != 0;
    public GridLength StartValueColumn => HasProgramMembers ? ProgramMembers[0].StartValueColumn : new(0);
    public GridLength MemberCommentColumn => HasProgramMembers ? ProgramMembers[0].CommentColumn : new(0);
    public bool HasMemberStartValues => StartValueColumn.Value > 0;
    public bool HasMemberComments => MemberCommentColumn.Value > 0;
    public string ProgramNotice => _program?.Notice.Resolve() ?? "";
    public bool HasProgramNotice => ProgramNotice.Length != 0;
    /// <summary>How much is shown, next to the tools: networks, lines or members.</summary>
    public string ProgramSize => HasProgramNetworks ? Loc.Current.T("Libraries.NetworkCount", ProgramNetworks.Count)
        : HasProgramLines ? Loc.Current.T("Project.Lines", ProgramLines.Count)
        : HasProgramMembers ? Loc.Current.T("Libraries.MemberCount", ProgramMembers.Count) : "";

    private void OpenProgram()
    {
        if (!_showProgram || _disposed || _selectedLibrary is not { } library || _selectedBlock is not { } block) return;
        var request = new ProgramRequest(library.Library, block);
        if (_programOf == request.Key) return;
        _programOf = request.Key;
        // Reading the same block again, after a switch or a change of language, keeps its zoom, folded networks and position.
        if (_programView != request.Key)
        {
            _programView = request.Key;
            SetProgram(null);
            ProgramOpened?.Invoke(this, EventArgs.Empty);
        }
        _programWanted = request;
        _programLoad?.Cancel();
        ReadingProgram = true;
        if (!_programLoop) ProgramReading = ReadProgramsAsync();
    }

    // A library that is read again may carry another source for the same block.
    private void ForgetProgram()
    {
        _programWanted = null;
        _programLoad?.Cancel();
        _programOf = null;
        ReadingProgram = false;
    }

    // The only loop that loads sources: one at a time, always the newest request, none after the page closed.
    private async Task ReadProgramsAsync()
    {
        _programLoop = true;
        try
        {
            while (_programWanted is { } request)
            {
                await Task.Delay(ProgramDelay);
                if (_programWanted != request) continue;
                using var load = _programLoad = new CancellationTokenSource();
                var program = await Task.Run(() => Load(request, load.Token));
                _programLoad = null;
                if (_programWanted != request) continue;
                _programWanted = null;
                ReadingProgram = false;
                SetProgram(program);
            }
        }
        finally { _programLoop = false; }
    }

    // A cancelled load ends in the last line; its request is no longer wanted, so the result is dropped.
    private LibraryProgram Load(ProgramRequest request, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var source = _catalog.ReadSource(request.Library, request.Block.Name, token);
            token.ThrowIfCancellationRequested();
            return LibraryProgram.From(source, request.Block);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return LibraryProgram.Nothing(LocalizedText.Key("Libraries.ProgramFailed", error.Message)); }
    }

    private void SetProgram(LibraryProgram? program)
    {
        _program = program;
        foreach (string name in new[] { nameof(ProgramNetworks), nameof(HasProgramNetworks), nameof(HasUnconnectedPins), nameof(HasUnresolvedPins),
            nameof(ProgramLanguage), nameof(ProgramLines), nameof(HasProgramLines), nameof(StartValueColumn), nameof(MemberCommentColumn),
            nameof(HasMemberStartValues), nameof(HasMemberComments), nameof(ProgramMembers), nameof(HasProgramMembers), nameof(ProgramNotice),
            nameof(HasProgramNotice), nameof(ProgramSize) }) Raise(name);
    }
}
