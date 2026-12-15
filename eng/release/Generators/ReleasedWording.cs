using System.Globalization;
using System.Text.RegularExpressions;

namespace TiaMcp.ReleaseTool;

/// <summary>
/// v4.5.0 went public calling itself an unpublished local candidate. The notes of a release therefore open each language section with
/// a fixed, dated status line, and a few phrases are refused without judging what a sentence is about.
/// </summary>
internal static partial class ReleasedWording
{
    /// <summary>Requires the status line in both languages with one date, and returns that date.</summary>
    internal static DateOnly RequireNotes(string source, string notes)
    {
        notes = notes.ReplaceLineEndings("\n");
        RequireNoCandidate(source, notes);
        int split = PrereleaseNotes.RequireLanguages(notes);
        var chinese = Status(source, notes[..split], PrereleaseNotes.Chinese, ChineseStatus(), "**YYYY-MM-DD 发布。**");
        var english = Status(source, notes[split..], PrereleaseNotes.English, EnglishStatus(), "**Released YYYY-MM-DD.**");
        if (chinese != english)
            throw new ReleaseException($"{source} gives two release dates: {chinese:yyyy-MM-dd} under {PrereleaseNotes.Chinese} and "
                + $"{english:yyyy-MM-dd} under {PrereleaseNotes.English}.");
        return chinese;
    }

    /// <summary>Refuses text that calls the version a local candidate anywhere.</summary>
    internal static void RequireNoCandidate(string source, string text) => Refuse(source, Candidate().Match(Plain(text)));

    /// <summary>Refuses a short text about the version itself that says it is not released.</summary>
    internal static void RequireReleased(string source, string text)
    {
        RequireNoCandidate(source, text);
        Refuse(source, Unpublished().Match(Plain(text)));
    }

    /// <summary>The text up to the first blank line.</summary>
    internal static string Opening(string text) => BlankLine().Split(text.ReplaceLineEndings("\n").Trim('\n', ' '), 2)[0];

    private static DateOnly Status(string source, string section, string heading, Regex pattern, string expected)
    {
        var opening = Opening(section[(section.IndexOf(heading, StringComparison.Ordinal) + heading.Length)..]);
        RequireReleased(source, opening);
        var status = pattern.Match(opening);
        if (!status.Success || !DateOnly.TryParseExact(status.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date))
            throw new ReleaseException($"{source} must open {heading} with the status line {expected} and a valid date; found: {opening.Split('\n')[0]}");
        return date;
    }

    private static void Refuse(string source, Match stale)
    {
        if (stale.Success)
            throw new ReleaseException($"{source} still says \"{stale.Value}\"; describe the published release before preparing or publishing it.");
    }

    // Emphasis and code marks do not change what a text says.
    private static string Plain(string text) => Marks().Replace(text, "");

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"\A\*\*(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2}) 发布。\*\*")]
    private static partial Regex ChineseStatus();

    [GeneratedRegex(@"\A\*\*Released (?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})\.\*\*")]
    private static partial Regex EnglishStatus();

    [GeneratedRegex(@"本地候选|\blocal\s+(?:release\s+)?candidate", Options)]
    private static partial Regex Candidate();

    [GeneratedRegex(@"尚未发布|\bnot\s+(?:yet\s+released|released\s+yet)\b", Options)]
    private static partial Regex Unpublished();

    [GeneratedRegex(@"\n[ \t]*\n")]
    private static partial Regex BlankLine();

    [GeneratedRegex("[*_`~]")]
    private static partial Regex Marks();
}
