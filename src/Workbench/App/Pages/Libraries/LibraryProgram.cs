using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
        if (block.Kind == "UDT") return new(LocalizedText.Empty, [], [], Rows(source, block));
        if (source.Format == "SimaticML") return Export(source);
        if (source.Text.Length > PlcProgramRenderer.MaxNetworkSourceChars) return Nothing(LocalizedText.Key("Libraries.ProgramTooLarge"));
        return source.Format == "S7DCL" ? Document(source) : Code(source.Text, source.Format == "SCL" ? "SCL" : source.Language);
    }

    private static LibraryProgram Export(LibraryBlockSource source)
    {
        bool ladder = BlockRow.IsLadderLanguage(source.Language);
        if (!ladder && source.Language.ToUpperInvariant() is not ("SCL" or "STL"))
            return Nothing(LocalizedText.Key("Libraries.ProgramUnsupported", source.Language.Length == 0 ? "—" : source.Language));
        string listing = LadTextRenderer.Render(source.Text);
        // Every network of the listing starts with this mark; without one the renderer answers with an English sentence.
        if (!listing.StartsWith("── ", StringComparison.Ordinal)) return Nothing(LocalizedText.Key("Libraries.ProgramEmpty"));
        if (!ladder) return Code(listing, source.Language);
        var lines = Split(listing);
        LocalizedText notice;
        try
        {
            // The same source the host hands to the Project page. Above its limit, or when it cannot be drawn, that page shows the listing.
            if (PlcProgramRenderer.NetworkSource(source.Text) is { } networks)
                return new(LocalizedText.Empty, ProjectLadderNetwork.FromXml(networks, lines), [], [], source.Language);
            notice = LocalizedText.Key("Project.DiagramTooLarge");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning("A library block cannot be drawn: {0}", error);
            notice = LocalizedText.Key("Project.LadderLayoutUnavailable");
        }
        return new(notice, [], lines, [], source.Language, listing);
    }

    private static readonly Regex TextId = new("\"(MLC_[A-Za-z0-9]+)\"", RegexOptions.CultureInvariant);
    private static readonly Regex OtherLanguage = new(@"^\s+[a-z]{2,3}-[A-Za-z]{2,4}\s*:", RegexOptions.CultureInvariant);
    private static readonly Regex DrawnLanguage = new("S7_Language\\s*:=\\s*\"F?_?(?:LAD|FBD)\"", RegexOptions.CultureInvariant);

    // An S7DCL document is readable text. Its titles and comments are behind identifiers of the .s7res file; its LAD and FBD networks are
    // RUNG statements, which the renderer, made for SimaticML networks, cannot draw. Copying keeps the identifiers of the file.
    private static LibraryProgram Document(LibraryBlockSource source)
    {
        string language = Loc.Current.IsChinese ? "zh" : "en";
        var preferred = OfflineAnalysisLogic.ReadS7Res(string.Join("\n", source.Resources.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !OtherLanguage.IsMatch(line) || line.TrimStart().StartsWith(language + "-", StringComparison.OrdinalIgnoreCase))));
        var any = OfflineAnalysisLogic.ReadS7Res(source.Resources);
        string text = TextId.Replace(source.Text, match => preferred.TryGetValue(match.Groups[1].Value, out var found)
            || any.TryGetValue(match.Groups[1].Value, out found) ? "\"" + found + "\"" : match.Value);
        var notice = DrawnLanguage.IsMatch(source.Text) ? LocalizedText.Key("Libraries.ProgramNotDrawn") : LocalizedText.Empty;
        // The words of the format are those the SCL colours know.
        return new(notice, [], Split(text), [], "SCL", source.Text);
    }

    private static LibraryProgram Code(string text, string language) => new(LocalizedText.Empty, [], Split(text), [], language, text);

    private static string[] Split(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    // The card lists pins without the quotes a declaration may have.
    private static string PinName(string path) => path.Length > 2 && path[0] == '"' && path.IndexOf('"', 1) == path.Length - 1 ? path[1..^1] : path;

    private static LibraryMemberRow[] Rows(LibraryBlockSource source, LibraryBlockRow block)
    {
        // The interface card carries the comments of the top-level members.
        var comments = block.Pins.Where(pin => pin.Comment.Length != 0).DistinctBy(pin => pin.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(pin => pin.Name, pin => pin.Comment, StringComparer.OrdinalIgnoreCase);
        GridLength start = source.Members.Any(member => member.StartValue.Length != 0) ? new(1, GridUnitType.Star) : new(0);
        GridLength comment = comments.Count != 0 ? new(1.6, GridUnitType.Star) : new(0);
        return source.Members.Select(member => new LibraryMemberRow(PinName(member.Path), member.Type, member.StartValue,
            comments.GetValueOrDefault(PinName(member.Path)) ?? "", start, comment)).ToArray();
    }
}
