using System;
using System.Collections.Generic;
using System.Threading;
using TiaMcp.Logic.Generation;

namespace TiaOpenness.Gui.Services;

/// <summary>A pin of a library block; <paramref name="Section"/> is the card's section name (in, out, inOut, static or return).</summary>
public sealed record LibraryPin(string Name, string Section, string Type, IReadOnlyDictionary<string, string> Comment);

/// <summary>How a library block must be called; every part is optional.</summary>
public sealed record LibraryCallContract(string TriggerPin, string TriggerKind, IReadOnlyList<string> ObClasses,
    IReadOnlyList<IReadOnlyList<string>> ExclusivePins, IReadOnlyList<(string Pin, string Value)> Defaults)
{
    public static LibraryCallContract None { get; } = new("", "", [], [], []);
}

/// <summary>A block or data type of a component library, read from its interface card.</summary>
public sealed record LibraryBlock(string Reference, string Name, string Kind, string Language, IReadOnlyDictionary<string, string> Title,
    IReadOnlyDictionary<string, string> Description, IReadOnlyList<LibraryPin> Pins, IReadOnlyList<string> Requires,
    IReadOnlyList<string> Missing, LibraryCallContract Contract, bool InterfaceDiffers);

/// <summary>An installed component library.</summary>
public sealed record ComponentLibrary(string Id, string Version, IReadOnlyDictionary<string, string> Title, string License, string Path,
    bool EnabledForAi, IReadOnlyList<LibraryBlock> Blocks)
{
    internal string Key => Id + "@" + Version;
}

/// <summary>A package that cannot be read, with the reader's own messages.</summary>
public sealed record LibraryIssue(string Location, string Message);

/// <summary>The file of the AI switches cannot be read: its content is damaged, or the file cannot be opened for the given reason.</summary>
public sealed record LibrarySwitchFault(string Location, string Message, bool Damaged);

public sealed record LibraryInventory(IReadOnlyList<ComponentLibrary> Libraries, IReadOnlyList<LibraryIssue> Issues,
    LibrarySwitchFault? SwitchFault = null);

/// <summary>The blocks a search found, as (library key, block name); <paramref name="Truncated"/> when the store returned only the first.</summary>
public sealed record LibraryMatches(IReadOnlySet<(string Library, string Block)> Blocks, bool Truncated);

/// <summary>
/// What the AI gets of a picked block: it, nothing because no version of its library is on, nothing because a version that is on cannot be
/// read, nothing because no version that is on has the block, or nothing because the list is too long.
/// </summary>
public enum LibraryPickState { Sent, LibraryOff, LibraryUnreadable, BlockMissing, NotSent }

public sealed record LibraryPick(string Reference, LibraryPickState State);

/// <summary>The component libraries on this computer. Every member reads or writes the disk; callers run it off the UI thread.</summary>
public interface ILibraryCatalog
{
    public LibraryInventory Read();
    public LibraryMatches Search(string query);
    /// <summary>The packaged source of one block; null when the package only refers to a library on the computer.</summary>
    public LibraryBlockSource? ReadSource(ComponentLibrary library, string block, CancellationToken token);
    /// <summary>Installs the built-in demo library, switched off for the AI; refused when it is already installed.</summary>
    public void InstallDemo();
    /// <summary>The pick list in its order, as the next session state shows it to the AI. Each change returns the new list.</summary>
    public IReadOnlyList<LibraryPick> ReadPicks();
    public IReadOnlyList<LibraryPick> AddPick(string reference);
    public IReadOnlyList<LibraryPick> RemovePick(string reference);
    public IReadOnlyList<LibraryPick> ClearPicks();
    /// <summary>Replaces a damaged switch file; every library stays off for the AI.</summary>
    public void RepairSwitches();
}
