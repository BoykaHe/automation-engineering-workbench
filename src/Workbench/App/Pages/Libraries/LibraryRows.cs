using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>An installed component library in the left pane.</summary>
public sealed class LibraryRow(ComponentLibrary library, IReadOnlyList<LibraryBlockRow> shown)
{
    internal ComponentLibrary Library { get; } = library;
    /// <summary>The blocks the current search leaves, program blocks before data types.</summary>
    internal IReadOnlyList<LibraryBlockRow> Shown { get; } = shown;
    public string Title { get; } = Text(library.Title) is { Length: > 0 } title ? title : library.Id;
    public string Summary { get; } = string.Join(" · ", new[] { library.Version, library.License, Count(library) }.Where(part => part.Length != 0));
    public string AiState { get; } = library.EnabledForAi ? Loc.Current["Libraries.AiOn"] : Loc.Current["Libraries.AiOff"];
    public bool EnabledForAi { get; } = library.EnabledForAi;
    public override string ToString() => Title + " · " + Summary + " · " + AiState;

    private static string Count(ComponentLibrary library)
    {
        int types = library.Blocks.Count(block => block.Kind == "UDT"), blocks = library.Blocks.Count - types;
        return types == 0 ? Loc.Current.T("Libraries.BlockCount", blocks) : Loc.Current.T("Libraries.BlockAndTypeCount", blocks, types);
    }

    /// <summary>The text in the interface language, else in any language the package has.</summary>
    internal static string Text(IReadOnlyDictionary<string, string> texts)
    {
        string language = Loc.Current.IsChinese ? "zh" : "en";
        return texts.FirstOrDefault(text => text.Key.StartsWith(language, StringComparison.OrdinalIgnoreCase)).Value
            ?? texts.Values.FirstOrDefault() ?? "";
    }
}

/// <summary>A row of the pin table; the comment column has no width when no pin of the block has a comment.</summary>
public sealed record LibraryPinRow(string Name, string Direction, string Type, string Comment, GridLength CommentColumn);

/// <summary>A block or data type of the selected library, with what its detail pane shows.</summary>
public sealed class LibraryBlockRow
{
    internal LibraryBlockRow(ComponentLibrary library, LibraryBlock block)
    {
        Block = block;
        Title = LibraryRow.Text(block.Title);
        Description = LibraryRow.Text(block.Description);
        HasComments = block.Pins.Any(pin => pin.Comment.Count != 0);
        CommentColumn = HasComments ? new(1.4, GridUnitType.Star) : new(0);
        Pins = block.Pins.Select(pin => new LibraryPinRow(pin.Name.Length != 0 ? pin.Name : "—", Direction(pin.Section), pin.Type,
            LibraryRow.Text(pin.Comment), CommentColumn)).ToArray();
        Notes = CallNotes(block).ToArray();
        Details = string.Join(Environment.NewLine, block.Reference, library.Key, library.Path);
    }

    internal LibraryBlock Block { get; }
    public string Name => Block.Name;
    public string Kind => Block.Kind;
    public string LanguageSuffix => Block.Language.Length == 0 ? "" : " · " + Block.Language;
    public string Group => Kind == "UDT" ? Loc.Current["Libraries.DataTypes"] : Loc.Current["Libraries.Blocks"];
    public string Title { get; }
    public bool HasTitle => Title.Length != 0;
    public string Description { get; }
    public bool HasDescription => Description.Length != 0;
    public bool HasComments { get; }
    public GridLength CommentColumn { get; }
    public IReadOnlyList<LibraryPinRow> Pins { get; }
    public bool InterfaceDiffers => Block.InterfaceDiffers;
    public bool HasPins => Pins.Count != 0;
    public IReadOnlyList<string> Requires => Block.Requires;
    public bool HasRequires => Requires.Count != 0;
    public bool HasMissing => Block.Missing.Count != 0;
    public string Missing => Loc.Current.T("Libraries.Missing", List(Block.Missing));
    public IReadOnlyList<string> Notes { get; }
    public bool HasNotes => Notes.Count != 0;
    public string Details { get; }
    public override string ToString() => HasTitle ? Kind + " " + Name + " · " + Title : Kind + " " + Name;

    private static string List(IEnumerable<string> names) => string.Join(Loc.Current.IsChinese ? "、" : ", ", names);

    private static string Direction(string section) => section switch
    {
        "in" => Loc.Current["Libraries.PinIn"],
        "out" => Loc.Current["Libraries.PinOut"],
        "inOut" => Loc.Current["Libraries.PinInOut"],
        "return" => Loc.Current["Libraries.PinReturn"],
        _ => Loc.Current["Libraries.PinMember"],
    };

    private static IEnumerable<string> CallNotes(LibraryBlock block)
    {
        var contract = block.Contract;
        if (contract.TriggerPin.Length != 0) yield return contract.TriggerKind switch
        {
            "risingEdge" => Loc.Current.T("Libraries.TriggerRising", contract.TriggerPin),
            "fallingEdge" => Loc.Current.T("Libraries.TriggerFalling", contract.TriggerPin),
            _ => Loc.Current.T("Libraries.TriggerLevel", contract.TriggerPin),
        };
        if (contract.ObClasses.Count != 0) yield return Loc.Current.T("Libraries.ObClasses", List(contract.ObClasses));
        foreach (var pins in contract.ExclusivePins) yield return Loc.Current.T("Libraries.ExclusivePins", List(pins));
        if (contract.Defaults.Count != 0)
            yield return Loc.Current.T("Libraries.Defaults", List(contract.Defaults.Select(value => value.Pin + " = " + value.Value)));
    }
}

/// <summary>An official Siemens library: the entry number the operator looks up.</summary>
public sealed record SiemensLibraryRow(string Name, string EntryId, string Purpose)
{
    public string CopyName => Loc.Current["Libraries.CopyId"] + " " + Name + " " + EntryId;
}

/// <summary>A package that cannot be read, or the switch file.</summary>
public sealed class LibraryIssueRow(LibraryIssue issue)
{
    public string Location { get; } = issue.Location;
    public string Message { get; } = issue.SwitchFile ? Loc.Current["Libraries.SwitchFileIssue"] : issue.Message;
}
