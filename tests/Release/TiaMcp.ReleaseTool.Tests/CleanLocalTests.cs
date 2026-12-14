using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class CleanLocalTests
{
    private const string Guid1 = "0123456789abcdef0123456789abcdef", Guid2 = "fedcba9876543210fedcba9876543210";

    // Every bin-build rule, the kept paths and the worktree states, laid out once; the expectations below name each item.
    private static readonly string[] Removed =
    [
        "bin-build/arch6/MERGED-1", "bin-build/prepared/4.4.0", "bin-build/check-runners/" + Guid1, "bin-build/recovery-" + Guid1,
        "bin-build/running-" + Guid2, "bin-build/plugin-launcher-tests/" + Guid1, "bin-build/refactor/old.log",
        "bin-build/refactor/old.result.md", "bin-build/approval-chip", "bin-build/takeover-" + Guid2,
    ];
    private static readonly string[] Retained =
    [
        "bin-build/arch6/OPEN-1/gate.log", "bin-build/prepared/4.4.5/package.zip", "bin-build/prepared/4.5.0/package.zip",
        "bin-build/refactor/new.log", "bin-build/refactor/new.result.md", "bin-build/refactor/tasks/T-1.md", "bin-build/refactor/tasks/followups.md",
        "bin-build/vm-test/run/evidence.txt", "bin-build/exports", "bin-build/refactor/evidence/e.txt", "bin-build/refactor/research/r.md",
        "bin-build/refactor/competitors/c.md", "bin-build/refactor/reviews/v.md", "bin-build/trend.jsonl", "bin-build/scorecard/s.json",
        "bin-build/merge-check/m.log", "bin-build/doc-audit/DOC-AUDIT.md", "bin-build/recovery-notaguid/x.txt", "README.md",
        "artifacts/recovery-" + Guid1 + "/x.txt",
    ];

    [Fact]
    public void DryRunListsWithoutDeleting()
    {
        using var layout = new Layout();
        var output = new StringWriter();
        var entries = CleanLocal.Plan(layout.Repo, DateTime.UtcNow);
        CleanLocal.Print(entries, output);

        foreach (var path in Removed)
            Assert.Contains(entries, e => e.Action == CleanLocal.Delete && SamePath(e.Path, layout.Full(path)));
        Assert.Contains(entries, e => e.Action == CleanLocal.RemoveWorktree && SamePath(e.Path, layout.Worktree("finished")));
        Assert.Contains(entries, e => e.Action == CleanLocal.List && SamePath(e.Path, layout.Full("bin-build/refactor/tasks")));
        Assert.Contains(layout.Full("bin-build/check-runners/" + Guid1), output.ToString());
        Assert.Contains("Total: " + (Removed.Length + 1) + " item(s) to remove", output.ToString());
        foreach (var path in Removed.Concat(Retained)) Assert.True(layout.Exists(path), path);
        foreach (var name in new[] { "finished", "dirty", "unmerged" }) Assert.True(Directory.Exists(layout.Worktree(name)), name);
    }

    [Fact]
    public void ApplyDeletesOnlyTheAllowedItemsAndKeepsDirtyAndUnmergedWorktrees()
    {
        using var layout = new Layout();
        var entries = CleanLocal.Plan(layout.Repo, DateTime.UtcNow);
        var output = new StringWriter();
        Assert.Equal(0, CleanLocal.Execute(layout.Repo, entries, "git", output));

        foreach (var path in Removed) Assert.False(layout.Exists(path), path);
        foreach (var path in Retained) Assert.True(layout.Exists(path), path);
        Assert.False(Directory.Exists(layout.Worktree("finished")));
        Assert.Contains(entries, e => e.Action == CleanLocal.Skip && SamePath(e.Path, layout.Worktree("dirty")) && e.Reason.Contains("dirty"));
        Assert.True(File.Exists(Path.Combine(layout.Worktree("dirty"), "pending.txt")));
        Assert.Contains(entries, e => e.Action == CleanLocal.Keep && SamePath(e.Path, layout.Worktree("unmerged")) && e.Reason.Contains("fix/OPEN-1"));
        Assert.True(File.Exists(Path.Combine(layout.Worktree("unmerged"), "README.md")));
        Assert.Contains(entries, e => e.Action == CleanLocal.Keep && SamePath(e.Path, layout.Full("bin-build/arch6/OPEN-1")));
        Assert.DoesNotContain("fix/MERGED-WT", layout.Git("worktree", "list"));
    }

    [Fact]
    public void LinksBelowBinBuildAreRemovedWithoutTouchingTheirTargets()
    {
        using var layout = new Layout();
        // A residue-named link, a task folder link and a residue folder link all point outside bin-build.
        layout.Link("bin-build/recovery-" + Guid2, "outside/one");
        layout.Link("bin-build/arch6/LINKED", "outside/two");
        layout.Link("bin-build/relay-tests", "outside/three");
        // The links themselves are new: plan as if they had aged past the three-day grace.
        var entries = CleanLocal.Plan(layout.Repo, DateTime.UtcNow.AddDays(5));
        Assert.DoesNotContain(entries, e => e.Path.Contains("outside", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, e => SamePath(e.Path, layout.Full("bin-build/relay-tests/" + Guid1)));
        Assert.Equal(0, CleanLocal.Execute(layout.Repo, entries, "git", new StringWriter()));

        Assert.False(layout.Exists("bin-build/recovery-" + Guid2));
        Assert.False(layout.Exists("bin-build/arch6/LINKED"));
        foreach (var target in new[] { "outside/one/keep.txt", "outside/two/keep.txt", "outside/three/" + Guid1 + "/keep.txt" })
            Assert.True(File.Exists(Path.Combine(layout.Root, target)), target);
        Assert.True(layout.Exists("bin-build/relay-tests/" + Guid1 + "/keep.txt"));
    }

    [Fact]
    public void ExecuteRefusesPathsOutsideBinBuildOrKept()
    {
        using var layout = new Layout();
        var binBuild = layout.Full("bin-build");
        Assert.False(CleanLocal.Contained(binBuild, layout.Full("README.md")));
        Assert.False(CleanLocal.Contained(binBuild, layout.Full("bin-build")));
        Assert.False(CleanLocal.Contained(binBuild, layout.Full("bin-build-other/x")));
        Assert.True(CleanLocal.Kept(binBuild, layout.Full("bin-build/refactor")));
        Assert.True(CleanLocal.Kept(binBuild, layout.Full("bin-build/vm-test/run")));
        var forged = new[] { "README.md", "bin-build/vm-test", "bin-build/refactor/tasks/followups.md", "../outside/one" }
            .Select(path => new CleanLocal.Entry(CleanLocal.Delete, layout.Full(path), 0, "forged")).ToArray();
        Directory.CreateDirectory(Path.Combine(layout.Root, "outside/one"));
        Assert.Equal(1, CleanLocal.Execute(layout.Repo, forged, "git", new StringWriter()));
        Assert.True(layout.Exists("README.md"));
        Assert.True(layout.Exists("bin-build/vm-test/run/evidence.txt"));
        Assert.True(layout.Exists("bin-build/refactor/tasks/followups.md"));
        Assert.True(Directory.Exists(Path.Combine(layout.Root, "outside/one")));
    }

    [Fact]
    public void YoungOutputAndRunnersInUseStay()
    {
        using var layout = new Layout();
        Layout.Age(layout.Full("bin-build/arch6/MERGED-1"), TimeSpan.FromHours(1));
        Layout.Age(layout.Full("bin-build/recovery-" + Guid1), TimeSpan.FromMinutes(1));
        var runner = layout.Full("bin-build/check-runners/" + Guid1);
        using (new FileStream(Path.Combine(runner, "TiaMcp.ReleaseTool.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(LocalScratch.InUse(runner));
            var entries = CleanLocal.Plan(layout.Repo, DateTime.UtcNow);
            Assert.DoesNotContain(entries, e => SamePath(e.Path, runner));
            Assert.DoesNotContain(entries, e => SamePath(e.Path, layout.Full("bin-build/arch6/MERGED-1")));
            Assert.DoesNotContain(entries, e => SamePath(e.Path, layout.Full("bin-build/recovery-" + Guid1)));
        }
        Assert.False(LocalScratch.InUse(runner));
    }

    [Fact]
    public void RunnerPruneRemovesOnlyOldIdleSiblings()
    {
        using var tree = new StaticTree();
        var runners = Path.Combine(tree.Root, "check-runners");
        var own = Path.Combine(runners, "own");
        tree.Write("check-runners/own/TiaMcp.ReleaseTool.dll", "own");
        tree.Write("check-runners/old/TiaMcp.ReleaseTool.dll", "old");
        tree.Write("check-runners/busy/TiaMcp.ReleaseTool.dll", "busy");
        tree.Write("check-runners/recent/TiaMcp.ReleaseTool.dll", "recent");
        foreach (var name in new[] { "own", "old", "busy" }) Layout.Age(Path.Combine(runners, name), TimeSpan.FromDays(3));
        using (new FileStream(Path.Combine(runners, "busy/TiaMcp.ReleaseTool.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            LocalScratch.PruneRunners(runners, own, DateTime.UtcNow);
        Assert.Equal(["busy", "own", "recent"], Directory.GetDirectories(runners).Select(Path.GetFileName).Order().ToArray());
        Assert.True(LocalScratch.DeleteBestEffort(own));
        Assert.False(Directory.Exists(own));
    }

    [Fact]
    public void GateOutputOfAnOpenWorktreeStaysEvenWhenItsBranchIsAtMaster()
    {
        using var layout = new Layout();
        // An implementer worktree never commits: its branch tip is already in master, yet the task is open.
        layout.AddWorktree("ARCH-7A-2", "codex/450-vm-observations");
        layout.Write("bin-build/arch7/7A-2/gate.log", "open");
        layout.Write("bin-build/arch7/7-close/gate.log", "finished");
        layout.Write("bin-build/arch7/7A-2-retry/gate.log", "retry of the open task");
        Layout.Age(layout.Full("bin-build/arch7"), TimeSpan.FromDays(30));
        var entries = CleanLocal.Plan(layout.Repo, DateTime.UtcNow);
        Assert.Contains(entries, e => e.Action == CleanLocal.Keep && SamePath(e.Path, layout.Full("bin-build/arch7/7A-2")));
        Assert.Contains(entries, e => e.Action == CleanLocal.Keep && SamePath(e.Path, layout.Full("bin-build/arch7/7A-2-retry")));
        Assert.Contains(entries, e => e.Action == CleanLocal.Delete && SamePath(e.Path, layout.Full("bin-build/arch7/7-close")));
        Assert.Equal("7a2", CleanLocal.TaskKey("ARCH-7A-2"));
    }

    [Fact]
    public void MergedWorktreeWithUnrebuildableOutputStays()
    {
        using var layout = new Layout();
        layout.AddWorktree("evidence", "fix/EVIDENCE", "bin-build/vm-test/run/evidence.txt");
        layout.AddWorktree("scratch", "fix/SCRATCH", "bin-build/check-runners/" + Guid1 + "/x.dll", "bin-build/recovery-" + Guid1 + "/x.txt");
        var entries = CleanLocal.Plan(layout.Repo, DateTime.UtcNow);
        Assert.Contains(entries, e => e.Action == CleanLocal.Keep && SamePath(e.Path, layout.Worktree("evidence")) && e.Reason.Contains("vm-test"));
        Assert.Contains(entries, e => e.Action == CleanLocal.RemoveWorktree && SamePath(e.Path, layout.Worktree("scratch")));
        Assert.Equal(0, CleanLocal.Execute(layout.Repo, entries, "git", new StringWriter()));
        Assert.True(File.Exists(Path.Combine(layout.Worktree("evidence"), "bin-build/vm-test/run/evidence.txt")));
        Assert.False(Directory.Exists(layout.Worktree("scratch")));
    }

    [Fact]
    public void OnlyTaggedReleasesAndTheirPrereleasesArePruned()
    {
        using var layout = new Layout();
        foreach (var version in new[] { "4.4.3", "4.4.0-rc.1", "4.4.4-beta.1" }) layout.Write("bin-build/prepared/" + version + "/package.zip", "zip");
        Layout.Age(layout.Full("bin-build/prepared"), TimeSpan.FromDays(30));
        var deleted = CleanLocal.Plan(layout.Repo, DateTime.UtcNow).Where(e => e.Action == CleanLocal.Delete)
            .Select(e => Path.GetFileName(e.Path)).Where(name => name.StartsWith("4.", StringComparison.Ordinal)).Order().ToArray();
        // 4.4.3 and 4.4.4-beta.1 were never tagged (an unpublished patch line); 4.4.0-rc.1 precedes the tagged 4.4.0.
        Assert.Equal(["4.4.0", "4.4.0-rc.1"], deleted);
    }

    [Fact]
    public void EmptyScratchRootsAreNotCandidatesAndReportsKeepTheNewest()
    {
        using var layout = new Layout();
        Directory.CreateDirectory(layout.Full("bin-build/check-runners/" + Guid2));
        Directory.Delete(layout.Full("bin-build/check-runners/" + Guid2));
        Directory.Delete(layout.Full("bin-build/check-runners/" + Guid1), true);
        layout.Write("bin-build/test-results/c480de33-c8e0-463c-8c74-68209c84ad56/a.trx", "old");
        layout.Write("bin-build/test-results/d3eac819-5fdc-4802-9aaf-b0060be83834/b.trx", "newest");
        layout.Write("bin-build/analyzer-warnings/solutions-" + Guid1 + "/w.log", "old");
        layout.Write("bin-build/analyzer-warnings/solutions-" + Guid2 + "/w.log", "newest");
        Layout.Age(layout.Full("bin-build/test-results"), TimeSpan.FromDays(30));
        Layout.Age(layout.Full("bin-build/analyzer-warnings"), TimeSpan.FromDays(30));
        Layout.Age(layout.Full("bin-build/test-results/d3eac819-5fdc-4802-9aaf-b0060be83834"), TimeSpan.FromDays(20));
        Layout.Age(layout.Full("bin-build/analyzer-warnings/solutions-" + Guid2), TimeSpan.FromDays(20));
        var entries = CleanLocal.Plan(layout.Repo, DateTime.UtcNow);
        Assert.DoesNotContain(entries, e => SamePath(e.Path, layout.Full("bin-build/check-runners")));
        Assert.Contains(entries, e => e.Action == CleanLocal.Delete
            && SamePath(e.Path, layout.Full("bin-build/test-results/c480de33-c8e0-463c-8c74-68209c84ad56")));
        Assert.Contains(entries, e => e.Action == CleanLocal.Delete && SamePath(e.Path, layout.Full("bin-build/analyzer-warnings/solutions-" + Guid1)));
        Assert.DoesNotContain(entries, e => e.Path.Contains("d3eac819", StringComparison.Ordinal)
            || e.Path.Contains("solutions-" + Guid2, StringComparison.Ordinal));

        // An empty-directory entry is removed non-recursively: once a run has written into it, it stays.
        var empty = Assert.Single(entries, e => e.Reason == CleanLocal.EmptyReason);
        layout.Write("bin-build/approval-chip/nested/new.txt", "written by a concurrent run");
        var output = new StringWriter();
        CleanLocal.Execute(layout.Repo, [empty], "git", output);
        Assert.True(layout.Exists("bin-build/approval-chip/nested/new.txt"));
        Assert.Contains("no longer empty", output.ToString());
    }

    [Fact]
    public void CommandIsRegisteredWithItsApplySwitch()
    {
        Assert.Contains("clean-local", CommandLine.Commands);
        Assert.Contains("Apply", Program.BooleanOptions);
        Assert.True(Options.Parse(["-Apply"], Program.BooleanOptions).Has("Apply"));
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left).TrimEnd('\\', '/'), Path.GetFullPath(right).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private sealed class Layout : IDisposable
    {
        private readonly StaticTree tree = new(tolerateLockedCleanup: true);
        internal string Root => tree.Root;
        internal string Repo => Path.Combine(Root, "repo");

        internal Layout()
        {
            Directory.CreateDirectory(Repo);
            Git("init", "--quiet", "--initial-branch=master");
            File.WriteAllText(Path.Combine(Repo, ".gitignore"), "bin-build/\nartifacts/\n");
            File.WriteAllText(Path.Combine(Repo, "README.md"), "fixture\n");
            Git("add", ".gitignore", "README.md");
            Git("commit", "--quiet", "-m", "Initial");
            Git("tag", "v4.4.0");
            Git("commit", "--quiet", "--allow-empty", "-m", "Second");
            Git("tag", "v4.4.5");
            Git("worktree", "add", "--quiet", "-b", "fix/MERGED-WT", Worktree("finished"));
            Git("worktree", "add", "--quiet", "-b", "fix/DIRTY", Worktree("dirty"));
            File.WriteAllText(Path.Combine(Worktree("dirty"), "pending.txt"), "work in progress\n");
            Git("worktree", "add", "--quiet", "-b", "fix/OPEN-1", Worktree("unmerged"));
            WorktreeGit(Worktree("unmerged"), "commit", "--quiet", "--allow-empty", "-m", "Unmerged work");

            foreach (var path in Removed.Where(p => !p.EndsWith(".log", StringComparison.Ordinal) && !p.EndsWith(".md", StringComparison.Ordinal)
                && !p.EndsWith("approval-chip", StringComparison.Ordinal)))
                Write(path + "/TiaMcp.ReleaseTool.dll", "scratch");
            Write("bin-build/refactor/old.log", "log");
            Write("bin-build/refactor/old.result.md", "report");
            Directory.CreateDirectory(Full("bin-build/approval-chip/nested"));
            Directory.CreateDirectory(Full("bin-build/exports"));
            foreach (var path in Retained.Where(p => p != "bin-build/exports" && p != "README.md")) Write(path, "keep");

            // Everything is old except the files that must stay young.
            Age(Full("bin-build"), TimeSpan.FromDays(30));
            foreach (var young in new[] { "bin-build/refactor/new.log", "bin-build/refactor/new.result.md" })
                File.SetLastWriteTimeUtc(Full(young), DateTime.UtcNow.AddDays(young.EndsWith(".log", StringComparison.Ordinal) ? -6 : -13));
            foreach (var name in new[] { "finished", "dirty", "unmerged" })
                Age(Path.Combine(Repo, ".git", "worktrees", name), TimeSpan.FromDays(2));
        }

        internal string Worktree(string name) => Path.Combine(Root, "wt", name);

        // A clean worktree whose branch is at master, idle for two days, with ignored files below it.
        internal void AddWorktree(string name, string branch, params string[] ignored)
        {
            Git("worktree", "add", "--quiet", "-b", branch, Worktree(name));
            foreach (var file in ignored)
            {
                var path = Path.Combine(Worktree(name), file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "ignored");
            }
            Age(Path.Combine(Repo, ".git", "worktrees", name), TimeSpan.FromDays(2));
        }
        internal string Full(string relative) => Path.GetFullPath(Path.Combine(Repo, relative));
        internal bool Exists(string relative) => File.Exists(Full(relative)) || Directory.Exists(Full(relative));

        internal void Write(string relative, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
            File.WriteAllText(Full(relative), text);
        }

        internal void Link(string relative, string target)
        {
            var targetPath = Path.GetFullPath(Path.Combine(Root, target));
            Directory.CreateDirectory(targetPath);
            File.WriteAllText(Path.Combine(targetPath, "keep.txt"), "outside");
            if (target == "outside/three") tree.Write(target + "/" + Guid1 + "/keep.txt", "outside");
            var link = Full(relative);
            if (OperatingSystem.IsWindows())
                ProcessRunner.RequireSuccess(ProcessRunner.Run("cmd", ["/c", "mklink", "/J", link, targetPath], Root), "junction");
            else Directory.CreateSymbolicLink(link, targetPath);
            Age(targetPath, TimeSpan.FromDays(30));
        }

        internal static void Age(string path, TimeSpan age)
        {
            var time = DateTime.UtcNow - age;
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, time);
            foreach (var directory in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories).Append(path))
                Directory.SetLastWriteTimeUtc(directory, time);
        }

        internal string Git(params string[] args) => WorktreeGit(Repo, args);

        private static string WorktreeGit(string directory, params string[] args)
        {
            var result = ProcessRunner.Run("git",
                ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "core.autocrlf=false", .. args], directory);
            ProcessRunner.RequireSuccess(result, "Clean-local fixture");
            return result.StandardOutput.Trim();
        }

        public void Dispose()
        {
            foreach (var file in Directory.EnumerateFiles(Root, "*", new EnumerationOptions
                { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                File.SetAttributes(file, FileAttributes.Normal);
            tree.Dispose();
        }
    }
}
