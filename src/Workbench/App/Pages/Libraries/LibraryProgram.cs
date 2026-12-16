using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.ModelContextProtocol;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>A member of a PLC data type in the program tab; a column without any value has no width.</summary>
public sealed record LibraryMemberRow(string Name, string Type, string StartValue, string Comment, GridLength StartValueColumn,
    GridLength CommentColumn);

/// <summary>
/// What the program tab shows of one library block: networks, source lines, or the members of a data type. Notice is the one sentence
/// that says why there is nothing, or what is left out.
/// </summary>
public sealed record LibraryProgram(LocalizedText Notice, IReadOnlyList<ProjectLadderNetwork> Networks, IReadOnlyList<string> Lines,
    IReadOnlyList<LibraryMemberRow> Members, string Language = "", string Text = "")
{
    internal static LibraryProgram Nothing(LocalizedText reason) => new(reason, [], [], []);

    /// <summary>
    /// Turns the packaged source into what the Project page shows for the same block: LAD and FBD as networks, all other code as its
    /// readable listing or its own text.
    /// </summary>
    internal static LibraryProgram From(LibraryBlockSource? source, LibraryBlockRow block)
    {
        if (source == null) return Nothing(LocalizedText.Key("Libraries.ProgramNotIncluded"));
        if (source.KnowHowProtected) return Nothing(LocalizedText.Key("Libraries.ProgramProtected"));
        if (source.Text.Length > PlcProgramRenderer.MaxNetworkSourceChars) return Nothing(LocalizedText.Key("Libraries.ProgramTooLarge"));
        if (block.Kind == "UDT") return new(LocalizedText.Empty, [], [], Rows(source, block));
        if (source.Format != "SimaticML") return Code(source.Text, source.Format == "SCL" ? "SCL" : source.Language);
        if (BlockRow.IsLadderLanguage(source.Language))
        {
            var lines = Split(LadTextRenderer.Render(source.Text));
            // The same source the host hands to the Project page; above its limit that page shows the listing too.
            return PlcProgramRenderer.NetworkSource(source.Text) is { } networks
                ? new(LocalizedText.Empty, ProjectLadderNetwork.FromXml(networks, lines), [], [], source.Language)
                : new(LocalizedText.Key("Project.DiagramTooLarge"), [], lines, [], source.Language, string.Join("\n", lines));
        }
        return source.Language.ToUpperInvariant() is "SCL" or "STL" ? Code(LadTextRenderer.Render(source.Text), source.Language)
            : Nothing(LocalizedText.Key("Libraries.ProgramUnsupported", source.Language.Length == 0 ? "—" : source.Language));
    }

    private static LibraryProgram Code(string text, string language) => new(LocalizedText.Empty, [], Split(text), [], language, text);

    private static string[] Split(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private static LibraryMemberRow[] Rows(LibraryBlockSource source, LibraryBlockRow block)
    {
        // The interface card carries the comments of the top-level members.
        var comments = block.Pins.Where(pin => pin.Comment.Length != 0).DistinctBy(pin => pin.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(pin => pin.Name, pin => pin.Comment, StringComparer.OrdinalIgnoreCase);
        GridLength start = source.Members.Any(member => member.StartValue.Length != 0) ? new(1, GridUnitType.Star) : new(0);
        GridLength comment = comments.Count != 0 ? new(1.6, GridUnitType.Star) : new(0);
        return source.Members.Select(member => new LibraryMemberRow(member.Path, member.Type, member.StartValue,
            comments.GetValueOrDefault(member.Path) ?? "", start, comment)).ToArray();
    }
}
