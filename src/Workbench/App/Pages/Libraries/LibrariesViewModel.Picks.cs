using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TiaMcp.Logic.Generation;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>A block of the pick list with what the AI sees of it.</summary>
public sealed class LibraryPickRow(LibraryPick pick, bool blockExists, Func<Task> remove)
{
    public string Reference { get; } = pick.Reference;
    public string Name { get; } = pick.Reference[(pick.Reference.IndexOf('/') + 1)..];
    /// <summary>Why the AI does not use this block now; empty when it does.</summary>
    public string State { get; } = pick.State switch
    {
        LibraryPickState.Unavailable => Loc.Current["Libraries.PickUnavailable"],
        _ when !blockExists => Loc.Current["Libraries.PickGone"],
        LibraryPickState.NotSent => Loc.Current["Libraries.PickNotSent"],
        _ => "",
    };
    public bool HasState => State.Length != 0;
    /// <summary>The state in a word, so that every row stays one line; the remove button carries the whole sentence.</summary>
    public string StateLabel => !HasState ? "" : pick.State == LibraryPickState.NotSent && blockExists ? Loc.Current["Libraries.PickNotSentShort"]
        : Loc.Current["Libraries.PickUnavailableShort"];
    public string RemoveName => Loc.Current["Libraries.Unpick"] + " " + Name;
    public AsyncCommand Remove { get; } = new(remove);
    public override string ToString() => HasState ? Name + " · " + State : Name;
}

/// <summary>
/// The pick list (ADR 0057, items 4 and 5): blocks the operator wants the AI to prefer. It is kept in the store and written in this
/// process under the store's lock; every MCP service reads it again for each session state.
/// </summary>
public sealed partial class LibrariesViewModel
{
    private IReadOnlyList<LibraryPick> _picks = [];
    // Counts finished writes; a read that started before a write does not bring the older list back.
    private int _pickWrites;

    public IReadOnlyList<LibraryPickRow> Picks { get; private set; } = [];
    public bool HasPicks => Picks.Count != 0;
    public string PickTitle => Loc.Current.T("Libraries.PickTitle", Picks.Count, StandardPackageStore.MaximumPending);
    /// <summary>Adds the selected block to the pick list or takes it out.</summary>
    public AsyncCommand TogglePick { get; private set; } = null!;
    public AsyncCommand ClearPicks { get; private set; } = null!;

    public bool IsPicked => _selectedBlock is { } block && _picks.Any(pick => pick.Reference == block.Block.Reference);
    private bool PickListFull => !IsPicked && _picks.Count >= StandardPackageStore.MaximumPending;
    public string PickLabel => IsPicked ? Loc.Current["Libraries.Unpick"] : Loc.Current["Libraries.Pick"];
    /// <summary>What the pick list is for, or why this block cannot be added.</summary>
    public string PickHint => PickListFull ? Loc.Current.T("Libraries.PickFull", StandardPackageStore.MaximumPending)
        : _selectedLibrary is { EnabledForAi: false } ? Loc.Current["Libraries.PickLibraryOff"] : Loc.Current["Libraries.PickHelp"];

    private void InitializePicks()
    {
        TogglePick = new(() => _selectedBlock is not { } block ? Task.CompletedTask
            : IsPicked ? ChangePicksAsync(() => _catalog.RemovePick(block.Block.Reference)) : ChangePicksAsync(() => _catalog.AddPick(block.Block.Reference)),
            () => _selectedBlock != null && !PickListFull);
        ClearPicks = new(() => ChangePicksAsync(_catalog.ClearPicks), () => HasPicks);
    }

    private async Task ChangePicksAsync(Func<IReadOnlyList<LibraryPick>> change)
    {
        Fail(ref _writeFailure, LocalizedText.Empty);
        try
        {
            var picks = await Task.Run(change);
            _pickWrites++;
            if (!_shown) return;
            _picks = picks;
            ShowPicks();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Fail(ref _writeFailure, LocalizedText.Key("Libraries.PickFailed", error.Message));
        }
    }

    private void ShowPicks()
    {
        var blocks = _inventory?.Libraries.SelectMany(library => library.Blocks).Select(block => block.Reference).ToHashSet(StringComparer.Ordinal) ?? [];
        Picks = _picks.Select(pick => new LibraryPickRow(pick, blocks.Contains(pick.Reference),
            () => ChangePicksAsync(() => _catalog.RemovePick(pick.Reference)))).ToArray();
        foreach (string name in new[] { nameof(Picks), nameof(HasPicks), nameof(PickTitle) }) Raise(name);
        ClearPicks.RaiseCanExecuteChanged();
        ShowPickOfSelection();
    }

    private void ShowPickOfSelection()
    {
        foreach (string name in new[] { nameof(IsPicked), nameof(PickLabel), nameof(PickHint) }) Raise(name);
        TogglePick.RaiseCanExecuteChanged();
    }
}
