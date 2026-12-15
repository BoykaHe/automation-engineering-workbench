using System.Globalization;
using System.Text.RegularExpressions;
using TiaMcp.Core.Security;
using TiaMcp.Versioning;

namespace TiaMcp.ReleaseTool;

// clean-local: the local retention policy of docs/manuals/workflow.md ("本机清理"). It touches only paths inside <repo>/bin-build and
// worktrees from `git worktree list` below the folder that holds the main checkout. The default lists; -Apply deletes.
internal static partial class CleanLocal
{
    internal sealed record Entry(string Action, string Path, long Bytes, string Reason);

    internal const string Delete = "delete", RemoveWorktree = "remove-worktree", Keep = "keep", Skip = "skip", List = "list";
    internal static readonly TimeSpan MergedOutputGrace = TimeSpan.FromDays(3), RunLogAge = TimeSpan.FromDays(7),
        ReportAge = TimeSpan.FromDays(14), ResidueAge = TimeSpan.FromHours(1), WorktreeIdle = TimeSpan.FromDays(1);

    // Evidence, trend data, the latest gate and the inbox stay, whatever another rule would select.
    internal static readonly string[] KeptPaths = ["vm-test", "exports", "refactor/evidence", "refactor/research", "refactor/competitors",
        "refactor/reviews", "trend.jsonl", "scorecard", "merge-check", "doc-audit", "usage-stats",
        "refactor/tasks/followups.md"];

    // Scratch directories tests create with a GUID suffix (top level), and folders whose GUID children are test scratch.
    internal static readonly string[] ResiduePrefixes = ["recovery-", "running-", "takeover-", "robustness-gate-", "disconnect-gate-",
        "disconnect-row-", "settlement-budget-", "r2-worker-"];
    internal static readonly string[] ResidueFolders = ["plugin-launcher-tests", "suite-hang-self-tests", "P7-07a-tests", "relay-tests",
        "wire-golden-tests", "generation-execution"];

    [GeneratedRegex("^[0-9a-f]{8,32}$")]
    private static partial Regex GuidName();

    internal static int Run(string root, Options options)
    {
        var git = options.Get("Git", "git");
        var apply = options.Has("Apply");
        var entries = Plan(root, DateTime.UtcNow, git, options.Get("Base", "master"));
        Console.WriteLine($"clean-local {(apply ? "-Apply" : "(dry run; pass -Apply to delete)")}: {root}");
        Print(entries, Console.Out);
        return apply ? Execute(root, entries, git, Console.Out) : 0;
    }

    internal static List<Entry> Plan(string root, DateTime nowUtc, string git = "git", string baseBranch = "master")
    {
        root = Path.GetFullPath(root);
        var entries = new List<Entry>();
        var branches = Lines(Git(git, root, "for-each-ref", "--format=%(refname:short)", "refs/heads"));
        var merged = Lines(Git(git, root, "for-each-ref", "--merged", baseBranch, "--format=%(refname:short)", "refs/heads"))
            .ToHashSet(StringComparer.Ordinal);
        var unmerged = branches.Where(branch => !merged.Contains(branch)).ToArray();
        var worktrees = Worktrees(Git(git, root, "worktree", "list", "--porcelain"));
        // Every non-main worktree is open, merged or not (implementers never commit, so their tip is already in master), and so is
        // every unmerged branch. Names are compared normalised, since gate folders (arch7/7A-2) and worktrees (ARCH-7A-2) differ.
        var openTasks = unmerged.Select(branch => branch[(branch.LastIndexOf('/') + 1)..])
            .Concat(worktrees.Skip(1).SelectMany(w => new[] { Path.GetFileName(w.Path.TrimEnd('\\', '/')),
                w.Branch is { } b ? b[(b.LastIndexOf('/') + 1)..] : "" }))
            .Select(TaskKey).Where(key => key.Length > 0).ToHashSet(StringComparer.Ordinal);

        var binBuild = Path.Combine(root, "bin-build");
        if (Directory.Exists(binBuild))
        {
            if (new DirectoryInfo(binBuild).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ReleaseException("bin-build is a link; clean-local touches only a real bin-build folder: " + binBuild);
            var tags = Lines(Git(git, root, "tag", "--list", "v*"));
            BinBuild(root, binBuild, nowUtc, openTasks, tags, entries);
        }
        WorktreeEntries(root, worktrees, merged, nowUtc, git, baseBranch, entries);
        return entries;
    }

    private static void BinBuild(string root, string binBuild, DateTime nowUtc, HashSet<string> openTasks, IEnumerable<string> tags, List<Entry> entries)
    {
        void Add(string action, string path, string reason)
        {
            path = Path.GetFullPath(path);
            if (action != List && Kept(binBuild, path) || !Contained(binBuild, path)) return;
            entries.Add(new(action, path, action == Delete || action == List ? Size(path) : 0, reason));
        }
        bool Old(string path, TimeSpan age) => nowUtc - LastWriteUtc(path) >= age;
        var top = Directories(binBuild);

        // Gate output of finished tasks: arch*/<task> whose task branch is gone or merged.
        foreach (var stage in top.Where(d => Path.GetFileName(d).StartsWith("arch", StringComparison.OrdinalIgnoreCase)))
            foreach (var task in Directories(stage))
            {
                var key = TaskKey(Path.GetFileName(task));
                // Two-way: an open key naming the folder (ARCH-7A-2 for 7A-2) or the folder naming an open key (7A-2-retry).
                if (key.Length < 2 || openTasks.Any(open => open.Contains(key, StringComparison.Ordinal)
                    || open.Length >= 2 && key.Contains(open, StringComparison.Ordinal)))
                    Add(Keep, task, "a worktree or unmerged branch may still own this task");
                else if (Old(task, MergedOutputGrace)) Add(Delete, task, "gate output; no worktree or unmerged branch names the task, older than 3 days");
            }

        // Candidates of published releases (tag v<version>, or a prerelease whose final release is tagged) older than the latest
        // published release. That release, newer ones and never-tagged versions (an unpublished patch line) stay.
        var publishedVersions = tags.Select(tag => ProductReleaseVersion.TryParseTag(tag, out var version) ? version : null)
            .OfType<ProductReleaseVersion>().ToList();
        var latest = publishedVersions.OrderDescending().FirstOrDefault();
        var tagged = publishedVersions.Select(v => v.Label).ToHashSet(StringComparer.Ordinal);
        if (latest != null)
            foreach (var candidate in Directories(Path.Combine(binBuild, "prepared")))
                if (ProductReleaseVersion.TryParse(Path.GetFileName(candidate), out var version) && version!.CompareTo(latest) < 0
                    && (tagged.Contains(version.Label) || version.IsPrerelease && tagged.Contains(version.Core)))
                    Add(Delete, candidate, "published release older than the latest published " + latest);

        // Test results and analyzer reports older than 14 days; the newest of each stays.
        foreach (var (folder, pattern) in new[] { ("test-results", TestResultName()), ("analyzer-warnings", AnalyzerReportName()) })
            foreach (var report in Directories(Path.Combine(binBuild, folder)).Where(d => pattern.IsMatch(Path.GetFileName(d)))
                .OrderByDescending(d => LastWriteUtc(d)).Skip(1).Where(d => Old(d, ReportAge)))
                Add(Delete, report, "run report older than 14 days, not the newest");

        foreach (var runner in LocalScratch.StaleRunners(Path.Combine(root, LocalScratch.RunnersFolder), nowUtc))
            Add(Delete, runner, "runner copy older than 2 days, not in use");

        foreach (var directory in top)
        {
            var name = Path.GetFileName(directory);
            var prefix = ResiduePrefixes.FirstOrDefault(p => name.StartsWith(p, StringComparison.Ordinal));
            if (prefix != null && GuidName().IsMatch(name[prefix.Length..]) && Old(directory, ResidueAge))
                Add(Delete, directory, "test scratch directory");
        }
        foreach (var folder in ResidueFolders)
            foreach (var directory in Directories(Path.Combine(binBuild, folder)))
                if (GuidName().IsMatch(Path.GetFileName(directory)) && Old(directory, ResidueAge)) Add(Delete, directory, "test scratch directory");

        var refactor = Path.Combine(binBuild, "refactor");
        if (Directory.Exists(refactor))
        {
            foreach (var log in Directory.EnumerateFiles(refactor, "*.log").Where(f => Old(f, RunLogAge)))
                Add(Delete, log, "run log older than 7 days");
            foreach (var report in Directory.EnumerateFiles(refactor, "*.result.md").Where(f => Old(f, ReportAge)))
                Add(Delete, report, "hand-back report older than 14 days");
            var tasks = Path.Combine(refactor, "tasks");
            if (Directory.Exists(tasks))
            {
                int count = Directory.EnumerateFiles(tasks, "*", SearchOption.AllDirectories).Count();
                Add(List, tasks, count.ToString("N0", CultureInfo.InvariantCulture)
                    + " files; task briefs need plan context and are never deleted here");
            }
        }

        // Scratch roots that runs fill concurrently are never empty-directory candidates; the others go non-recursively.
        var selected = entries.Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roots = ScratchRoots.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in top)
            if (!selected.Contains(directory) && !roots.Contains(Path.GetFileName(directory)) && !IsLink(directory) && Empty(directory))
                Add(Delete, directory, EmptyReason);
    }

    internal sealed record Worktree(string Path, string? Head, string? Branch, bool Locked, bool Prunable);

    internal static List<Worktree> Worktrees(string porcelain)
    {
        var list = new List<Worktree>();
        foreach (var block in porcelain.Replace("\r", "", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string? Value(string key) => lines.FirstOrDefault(l => l.StartsWith(key + " ", StringComparison.Ordinal))?[(key.Length + 1)..];
            var path = Value("worktree");
            if (path == null) continue;
            var branch = Value("branch");
            if (branch?.StartsWith("refs/heads/", StringComparison.Ordinal) == true) branch = branch["refs/heads/".Length..];
            list.Add(new(Path.GetFullPath(path), Value("HEAD"), branch,
                lines.Any(l => l == "locked" || l.StartsWith("locked ", StringComparison.Ordinal)),
                lines.Any(l => l == "prunable" || l.StartsWith("prunable ", StringComparison.Ordinal))));
        }
        return list;
    }

    private static void WorktreeEntries(string root, List<Worktree> worktrees, HashSet<string> merged, DateTime nowUtc, string git, string baseBranch,
        List<Entry> entries)
    {
        if (worktrees.Count == 0) return;
        var main = worktrees[0].Path;
        var parent = Path.GetDirectoryName(main.TrimEnd('\\', '/')) ?? main;
        foreach (var worktree in worktrees.Skip(1))
        {
            var path = worktree.Path;
            if (!PathContainment.IsWithin(path, parent, false, StringComparison.OrdinalIgnoreCase))
                entries.Add(new(Keep, path, 0, "outside " + parent));
            else if (string.Equals(path.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                entries.Add(new(Keep, path, 0, "the checkout running this command"));
            else if (worktree.Locked || worktree.Prunable || !Directory.Exists(path))
                entries.Add(new(Keep, path, 0, worktree.Locked ? "locked worktree" : "missing worktree; see git worktree prune"));
            else if (worktree.Branch != null && !merged.Contains(worktree.Branch))
                entries.Add(new(Keep, path, 0, "branch " + worktree.Branch + " is not merged into " + baseBranch));
            else if (worktree.Branch == null && (worktree.Head == null ||
                ProcessRunner.Run(git, ["merge-base", "--is-ancestor", worktree.Head, baseBranch], root).ExitCode != 0))
                entries.Add(new(Keep, path, 0, "detached HEAD is not in " + baseBranch));
            else if (Lines(Git(git, path, "--no-optional-locks", "status", "--porcelain", "--untracked-files=all")) is { Length: > 0 } changes)
                entries.Add(new(Skip, path, 0, "dirty worktree (" + changes.Length + " changes); ask before removing"));
            else if (nowUtc - HeadMovedUtc(git, path) < WorktreeIdle)
                entries.Add(new(Keep, path, 0, "created or moved within the last day"));
            else if (UnrebuildableOutput(path) is { } held)
                entries.Add(new(Keep, path, 0, "bin-build holds " + held + "; git worktree remove would delete this ignored output"));
            else
                entries.Add(new(RemoveWorktree, path, Size(path), (worktree.Branch != null ? "branch " + worktree.Branch : "detached HEAD")
                    + " merged into " + baseBranch + ", clean"));
        }
    }

    internal static int Execute(string root, IEnumerable<Entry> entries, string git, TextWriter output)
    {
        var binBuild = Path.Combine(Path.GetFullPath(root), "bin-build");
        int failures = 0;
        foreach (var entry in entries)
        {
            if (entry.Action == Delete)
            {
                if (Kept(binBuild, entry.Path) || !Contained(binBuild, entry.Path))
                { output.WriteLine("refused (outside bin-build or kept): " + entry.Path); failures++; continue; }
                if (entry.Reason == EmptyReason) { if (!DeleteEmpty(entry.Path, output)) failures++; }
                else foreach (var error in DeleteTree(entry.Path)) { output.WriteLine("not deleted: " + error); failures++; }
            }
            else if (entry.Action == RemoveWorktree)
            {
                // Without --force: Git itself refuses a worktree that became dirty since the plan.
                var result = ProcessRunner.Run(git, ["worktree", "remove", entry.Path], root);
                if (result.ExitCode != 0) { output.WriteLine("worktree not removed: " + entry.Path + ": " + result.StandardError.Trim()); failures++; }
            }
        }
        output.WriteLine(failures == 0 ? "clean-local: done" : $"clean-local: {failures} item(s) not removed");
        return failures == 0 ? 0 : 1;
    }

    internal static void Print(IReadOnlyList<Entry> entries, TextWriter output)
    {
        foreach (var entry in entries)
            output.WriteLine($"{entry.Action,-15} {(entry.Bytes > 0 ? Format(entry.Bytes) : "-"),10}  {entry.Path}  {entry.Reason}");
        var freed = entries.Where(e => e.Action is Delete or RemoveWorktree).ToArray();
        output.WriteLine($"Total: {freed.Length} item(s) to remove, {Format(freed.Sum(e => e.Bytes))}; "
            + $"{entries.Count(e => e.Action == Skip)} skipped, {entries.Count(e => e.Action == Keep)} kept.");
    }

    // A bin-build path: textually inside bin-build and reached without passing through a link below it.
    internal static bool Contained(string binBuild, string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        var root = Path.GetFullPath(binBuild).TrimEnd('\\', '/');
        if (!PathContainment.IsWithin(full, root, false, StringComparison.OrdinalIgnoreCase)) return false;
        for (var parent = Path.GetDirectoryName(full); parent != null && parent.Length > root.Length; parent = Path.GetDirectoryName(parent))
            if (new DirectoryInfo(parent).Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    internal static bool Kept(string binBuild, string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        return KeptPaths.Any(kept =>
        {
            var keep = Path.GetFullPath(Path.Combine(binBuild, kept)).TrimEnd('\\', '/');
            return PathContainment.IsWithin(full, keep, true, StringComparison.OrdinalIgnoreCase)
                || PathContainment.IsWithin(keep, full, false, StringComparison.OrdinalIgnoreCase);
        });
    }

    // Deletes files and directories without following links: a link is removed itself, its target stays.
    internal static List<string> DeleteTree(string path)
    {
        var errors = new List<string>();
        void Remove(string item)
        {
            try
            {
                var info = new FileInfo(item);
                if (!info.Attributes.HasFlag(FileAttributes.Directory)) { info.Attributes = FileAttributes.Normal; info.Delete(); return; }
                if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    foreach (var child in Directory.EnumerateFileSystemEntries(item).ToArray()) Remove(child);
                Directory.Delete(item, false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { errors.Add(item + ": " + error.Message); }
        }
        if (File.Exists(path) || Directory.Exists(path)) Remove(path);
        return errors;
    }

    internal const string EmptyReason = "empty directory";
    internal static readonly string[] ScratchRoots = [.. ResidueFolders, "check-runners", "merge-check-quick", "test-results", "analyzer-warnings"];

    [GeneratedRegex("^[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}$")]
    private static partial Regex TestResultName();
    [GeneratedRegex("^solutions-[0-9a-f]{32}$")]
    private static partial Regex AnalyzerReportName();

    // A task name for comparison: lower case, letters and digits only, without the "arch" stage prefix.
    internal static string TaskKey(string name)
    {
        var key = new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return key.StartsWith("arch", StringComparison.Ordinal) ? key[4..] : key;
    }

    // The first bin-build entry of a worktree that a rebuild or rerun cannot restore, or null. Removing a worktree also deletes its
    // ignored files, so only build output, runner copies, quick-gate output, test scratch and empty folders may go with it.
    internal static string? UnrebuildableOutput(string worktree)
    {
        var binBuild = Path.Combine(worktree, "bin-build");
        if (!Directory.Exists(binBuild)) return null;
        var rebuildable = new HashSet<string>(["check-runners", "merge-check-quick", .. ResidueFolders], StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Directory.EnumerateFileSystemEntries(binBuild))
        {
            var name = Path.GetFileName(entry);
            if (rebuildable.Contains(name) || Directory.Exists(entry) && (Empty(entry)
                || ResiduePrefixes.FirstOrDefault(p => name.StartsWith(p, StringComparison.Ordinal)) is { } prefix
                    && GuidName().IsMatch(name[prefix.Length..])))
                continue;
            return name;
        }
        return null;
    }

    // Folders only, deepest first, each non-recursively: a directory a concurrent run has just filled is no longer empty and stays.
    // False only when access was denied; that counts as a failure and the rest of -Apply continues.
    private static bool DeleteEmpty(string path, TextWriter output)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(path, "*", new EnumerationOptions
                { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).OrderByDescending(d => d.Length).ToArray())
                Directory.Delete(directory, false);
            Directory.Delete(path, false);
        }
        catch (IOException)
        { /* swallow(cleanup): a concurrent run wrote into it; the directory stays */ output.WriteLine("kept (no longer empty): " + path); }
        catch (UnauthorizedAccessException error)
        { output.WriteLine("not deleted: " + path + ": " + error.Message); return false; }
        return true;
    }

    private static bool IsLink(string path) => new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static string[] Directories(string path) => Directory.Exists(path) ? Directory.GetDirectories(path) : [];

    private static bool Empty(string directory) => !Directory.EnumerateFiles(directory, "*", new EnumerationOptions
        { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).Any();

    private static DateTime LastWriteUtc(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : LocalScratch.LastWriteUtc(path);

    private static long Size(string path) => File.Exists(path) ? new FileInfo(path).Length
        : IsLink(path) ? 0 : new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).Sum(f => f.Length);

    // The worktree's own reflog moves on creation, checkout and commit, never on status; a fresh task worktree is still at master.
    private static DateTime HeadMovedUtc(string git, string worktree)
    {
        var gitDir = Git(git, worktree, "rev-parse", "--absolute-git-dir").Trim();
        var log = Path.Combine(gitDir, "logs", "HEAD");
        return File.GetLastWriteTimeUtc(File.Exists(log) ? log : Path.Combine(gitDir, "HEAD"));
    }

    private static string Git(string git, string directory, params string[] arguments)
    {
        var result = ProcessRunner.Run(git, arguments, directory);
        ProcessRunner.RequireSuccess(result, "git " + string.Join(' ', arguments));
        return result.StandardOutput;
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Format(long bytes) => bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
        : (bytes / (double)(1L << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
}
