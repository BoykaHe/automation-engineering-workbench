using System.Text.RegularExpressions;

namespace TiaMcp.ReleaseTool;

/// <summary>Refuses public text that still calls this version a local candidate or unpublished, as v4.5.0 went out.</summary>
internal static partial class ReleasedWording
{
    internal static void Require(string source, string text)
    {
        if (Find(text) is { } stale)
            throw new ReleaseException($"{source} still says \"{stale}\"; describe the published release before preparing or publishing it.");
    }

    // Who the status is about decides, clause by clause. Without a subject it is this version ("尚未发布。"). Only a Siemens product is
    // exempt, and not when the same clause also names this product. "Local candidate" is never said of anything else.
    internal static string? Find(string text)
    {
        text = GeneratedBlock().Replace(text.ReplaceLineEndings("\n"), "\n\n");
        text = UnreleasedSection().Replace(text, "");
        text = Emphasis().Replace(CodeSpan().Replace(text, " "), "");
        foreach (var clause in ClauseEnd().Split(text))
        {
            if (Candidate().Match(clause) is { Success: true } candidate) return candidate.Value;
            if (Unpublished().Match(clause) is not { Success: true } status || BySiemens().IsMatch(clause)) continue;
            if (ThisProduct().IsMatch(clause) || !SiemensProduct().IsMatch(clause)) return status.Value;
        }
        return null;
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // The generated acceptance list has its own heading about unreleased changes; generate-prerelease-notes -Check keeps it current.
    [GeneratedRegex("(?s)" + PrereleaseNotes.Begin + ".*?" + PrereleaseNotes.End, Options)]
    private static partial Regex GeneratedBlock();

    // The "[Unreleased]" heading of the CHANGELOG and its compare link.
    [GeneratedRegex(@"(?m)^(?:#{1,6}[ \t]*\[?Unreleased\]?[ \t]*$|\[Unreleased\]:.*$)", Options)]
    private static partial Regex UnreleasedSection();

    [GeneratedRegex(@"`[^`\n]*`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"\*+|~~|(?<![\p{L}\p{N}])_+|_+(?![\p{L}\p{N}])")]
    private static partial Regex Emphasis();

    // A wrapped line continues its clause; a blank line, heading, list item, quote or table cell does not.
    [GeneratedRegex(@"[。！？!?；;：，|]|\.(?=\s|$)|:(?=\s)|,(?!\s*which\b)|\n(?=\s*(?:\n|[-+#>]|\d+\.\s))|\b(?:but|although|while)\b", Options)]
    private static partial Regex ClauseEnd();

    [GeneratedRegex(@"本地(?:发布)?候选版?|\blocal\s+(?:release\s+)?candidates?\b", Options)]
    private static partial Regex Candidate();

    [GeneratedRegex(@"(?:尚|还)?未(?:公开|正式|对外)*发布|\bunreleased\b|\bnot\s+yet\s+(?:been\s+)?(?:\w+ly\s+)?(?:released|published)\b", Options)]
    private static partial Regex Unpublished();

    [GeneratedRegex(@"\bby\s+Siemens\b|\bSiemens\s+has\b|西门子(?:目前|仍)?(?=尚未|还未|未)", Options)]
    private static partial Regex BySiemens();

    [GeneratedRegex(@"本版|本产品|[此该]版本|工作台|\bWorkbench\b|\bMCP\b"
        + @"|\bthis\s+(?:version|release|product|build)\b|(?<![\d.])v?[1-9]\.\d+(?:\.\d+)?(?![\d.]*\d)", Options)]
    private static partial Regex ThisProduct();

    [GeneratedRegex(@"\b(?:TIA\s+Portal|SIMATIC|STEP\s*7|WinCC|PLCSIM|SINAMICS|Siemens)\b|博途|西门子"
        + @"|(?<![\p{L}\d.])V[12]\d(?:\.\d+)?(?![\d.]*\d)|\bUpdate\s+\d+", Options)]
    private static partial Regex SiemensProduct();
}
