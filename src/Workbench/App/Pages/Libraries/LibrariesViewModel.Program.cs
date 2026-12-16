using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>The program tab of the selected block. Its source is read and drawn only while the tab is open; a newer selection wins.</summary>
public sealed partial class LibrariesViewModel
{
    private bool _showProgram, _readingProgram;
    private int _programRead;
    private LibraryProgram? _program;
    // The library and block the shown or running read belongs to.
    private (string Library, string Block)? _programOf;

    /// <summary>The latest read of a program; tests wait for it.</summary>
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
        if (!_showProgram || _selectedLibrary is not { } library || _selectedBlock is not { } block) return;
        var key = (library.Library.Key, block.Name);
        if (_programOf == key) return;
        _programOf = key;
        ProgramReading = ReadProgramAsync(library.Library, block);
    }

    // A library that is read again may carry another source for the same block.
    private void ForgetProgram()
    {
        _programRead++;
        _programOf = null;
        ReadingProgram = false;
    }

    private async Task ReadProgramAsync(Services.ComponentLibrary library, LibraryBlockRow block)
    {
        int read = ++_programRead;
        SetProgram(null);
        ProgramOpened?.Invoke(this, EventArgs.Empty);
        ReadingProgram = true;
        LibraryProgram program;
        try { program = await Task.Run(() => LibraryProgram.From(_catalog.ReadSource(library.Id, library.Version, block.Name), block)); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { program = LibraryProgram.Nothing(LocalizedText.Key("Libraries.ProgramFailed", error.Message)); }
        if (read != _programRead) return;
        ReadingProgram = false;
        SetProgram(program);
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
