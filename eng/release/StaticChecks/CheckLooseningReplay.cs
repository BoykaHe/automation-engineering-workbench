using System.Text.Json;

namespace TiaMcp.ReleaseTool;

// check-loosening -Replay <from>..<to>: scans every first-parent commit c in the range as c^..c, once with the previous rule
// generation (Generation2) and once with all rules, and lists the findings that only the newest rules produce. Read-only;
// renames are not applied.
internal static class CheckLooseningReplay
{
    internal sealed record Row(string Commit, string Subject, string Path, string Kind, string Identifier, string Message, int Line, bool Approved);

    internal static int Run(string root, string range, string? output, string git)
    {
        int separator = range.IndexOf("..", StringComparison.Ordinal);
        if (separator <= 0 || separator + 2 >= range.Length) throw new ReleaseException("-Replay requires <from>..<to>", 64);
        string to = range[(separator + 2)..];
        string Git(params string[] args)
        {
            var result = ReviewChangeSet.Git(git, args, root);
            ProcessRunner.RequireSuccess(result, "check-loosening replay");
            return result.StandardOutput;
        }
        var ledgerText = ReviewChangeSet.AtRevision(root, to, git)(CheckChangeApprovals.RelativePath) ??
            ReviewChangeSet.AtRevision(root, to, git)(CheckChangeApprovals.LegacyRelativePath);
        var approved = (ledgerText == null ? [] : CheckChangeApprovals.Parse(ledgerText).Items)
            .Select(row => (row.Path, row.Kind, row.Identifier)).ToHashSet();
        var commits = Git("rev-list", "--first-parent", "--reverse", range).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var rows = new List<Row>();
        foreach (string commit in commits)
        {
            string parent = commit + "^";
            string subject = Git("show", "-s", "--format=%s", commit).Trim();
            var changes = ReviewChangeSet.Read(root, parent, commit, git);
            var sources = ReviewTestSources.Create(root, ReviewChangeSet.AtRevision(root, commit, git), conditions: true);
            var previous = CheckLoosening.Scan(changes, sources, null, LooseningContext.Load(root, git, parent, commit, LooseningRules.Generation2))
                .Select(row => (row.Path, row.Kind, row.Identifier)).ToHashSet();
            var fresh = CheckLoosening.Scan(changes, sources, null, LooseningContext.Load(root, git, parent, commit))
                .Where(row => !previous.Contains((row.Path, row.Kind, row.Identifier))).ToArray();
            string shortId = commit[..9];
            Console.WriteLine($"{shortId} {subject}: {fresh.Length} new-rules-only findings");
            foreach (var row in fresh)
            {
                bool ok = approved.Contains((row.Path, row.Kind, row.Identifier));
                Console.WriteLine($"  {row.Path}:{row.Line}: {row.Kind} [{row.Identifier}] approved: {(ok ? "yes" : "no")} {row.Message}");
                rows.Add(new(commit, subject, row.Path, row.Kind, row.Identifier, row.Message, row.Line, ok));
            }
        }
        foreach (var group in rows.GroupBy(row => row.Kind).OrderBy(group => group.Key, StringComparer.Ordinal))
            Console.WriteLine($"{group.Key}: {group.Count()}");
        Console.WriteLine($"check-loosening replay: {commits.Length} commits, {rows.Count} new-rules-only findings, " +
            $"{rows.Count(row => row.Approved)} approved at {to}");
        if (output != null)
            File.WriteAllText(output, JsonSerializer.Serialize(new { range, commits = commits.Length, findings = rows }, CheckChangeApprovals.Json) + "\n");
        return 0;
    }
}
