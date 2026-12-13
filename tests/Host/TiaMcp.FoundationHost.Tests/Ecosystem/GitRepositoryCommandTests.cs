using System.Diagnostics;
using ModelContextProtocol.Protocol;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using Xunit;
using TiaMcp.McpSdk;

// GIT-SAFE-1: a repository from outside must not run a command of its own through ManagePlcGitRepository.
// Every configured command only appends to a marker file inside the temporary directory of the test.
[Collection(GitProcessEnvironmentCollection.Name)]
public sealed class GitRepositoryCommandTests
{
    [Theory]
    [InlineData("status")]
    [InlineData("diff")]
    public async Task Repository_local_clean_filter_is_refused_before_it_can_run(string action)
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        temp.Git("config", "filter.x.clean", temp.MarkerCommand("filter"));
        temp.TouchCommittedFile();
        var result = await Call(temp.Root, action);
        Assert.True(result.IsError, result.Structured()?.ToJsonString());
        Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
        Assert.Contains("filter.x.clean (local config)", (string?)result.Structured()?["error"]?["message"]);
        Assert.False(temp.MarkerExists("filter"));
    }

    [Fact]
    public async Task Clean_filter_from_the_global_configuration_is_allowed()
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        string global = Path.Combine(temp.Directory, "global.gitconfig");
        File.WriteAllText(global, "[filter \"x\"]\n\tclean = " + temp.MarkerCommand("global") + "\n");
        temp.TouchCommittedFile();
        string? previous = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL");
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", global);
        try
        {
            var result = await Call(temp.Root, "status");
            Assert.False(result.IsError, result.Structured()?.ToJsonString());
            Assert.Contains("a.scl", result.Structured()!.ToJsonString());
        }
        finally { Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", previous); }
    }

    [Fact]
    public async Task Local_fsmonitor_and_external_diff_stay_allowed_and_do_not_run()
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        temp.Git("config", "core.fsmonitor", temp.MarkerCommand("fsmonitor"));
        temp.Git("config", "diff.external", temp.MarkerCommand("external"));
        File.AppendAllText(Path.Combine(temp.Root, "a.scl"), "changed\n");
        foreach (string action in new[] { "status", "diff" })
        {
            var result = await Call(temp.Root, action);
            Assert.False(result.IsError, result.Structured()?.ToJsonString());
        }
        Assert.False(temp.MarkerExists("fsmonitor"));
        Assert.False(temp.MarkerExists("external"));
    }

    [Fact]
    public async Task Submodule_filter_does_not_run_from_the_superproject()
    {
        using var temp = new TempRepository();
        temp.AddSubmoduleWithFilter();
        foreach (string action in new[] { "status", "diff" })
        {
            var result = await Call(temp.Root, action);
            Assert.False(result.IsError, result.Structured()?.ToJsonString());
        }
        // A commit with nothing to commit prints a status that would run git status inside the submodule.
        foreach (string action in new[] { "stage", "commit" })
            foreach (bool dryRun in new[] { true, false })
            {
                var result = await new Host.GitWorkflowTools().ManagePlcGitRepositoryV4(temp.Root, action, new[] { ".gitmodules" },
                    message: "GIT-SAFE-1 submodule fixture", dryRun: dryRun);
                Assert.True(result.IsError, result.Structured()?.ToJsonString());
                Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
                Assert.Contains("contains submodules (lib)", (string?)result.Structured()?["error"]?["message"]);
            }
        Assert.False(temp.MarkerExists("submodule"));
    }

    [Fact]
    public async Task Working_tree_folder_named_NUL_does_not_provide_hooks()
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        // A folder named NUL needs the \\?\ form; core.hooksPath=NUL used to resolve to it.
        string hooks = @"\\?\" + Path.Combine(temp.Root, "NUL");
        System.IO.Directory.CreateDirectory(hooks);
        try
        {
            foreach (string hook in new[] { "pre-commit", "post-commit", "post-index-change" })
                File.WriteAllText(Path.Combine(hooks, hook), "#!/bin/sh\necho ran >> '" + temp.MarkerPath("nul-hook") + "'\nexit 1\n");
            File.AppendAllText(Path.Combine(temp.Root, "a.scl"), "changed\n");
            var result = await new Host.GitWorkflowTools().ManagePlcGitRepositoryV4(temp.Root, "commit", new[] { "a.scl" },
                message: "GIT-SAFE-1 NUL fixture", dryRun: false);
            Assert.False(result.IsError, result.Structured()?.ToJsonString());
            Assert.Equal(0, (int?)result.Structured()?["data"]?["exitCode"]);
            Assert.Contains("GIT-SAFE-1 NUL fixture", temp.Git("log", "-1", "--format=%s"));
            Assert.False(temp.MarkerExists("nul-hook"));
        }
        finally { System.IO.Directory.Delete(hooks, true); }
    }

    [Fact]
    public async Task Unreadable_local_configuration_is_refused()
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        File.AppendAllText(Path.Combine(temp.Root, ".git", "config"), "[filter \"x\"\n\tclean");
        var result = await Call(temp.Root, "status");
        Assert.True(result.IsError, result.Structured()?.ToJsonString());
        Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
        Assert.Contains("could not be read", (string?)result.Structured()?["error"]?["message"]);
    }

    // Config-defined hooks (Git 2.54+) run regardless of core.hooksPath; status and add refresh the index (post-index-change).
    [Theory]
    [InlineData("post-index-change", "status")]
    [InlineData("post-index-change", "stage")]
    [InlineData("pre-commit", "commit")]
    [InlineData("post-commit", "commit")]
    public async Task Repository_local_config_hook_is_refused_before_it_can_run(string hookEvent, string action)
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        File.AppendAllText(Path.Combine(temp.Root, "a.scl"), "changed\n");
        temp.TouchCommittedFile();
        temp.Git("config", "hook.x.event", hookEvent);
        temp.Git("config", "hook.x.command", temp.MarkerCommand("hook"));
        var result = await new Host.GitWorkflowTools().ManagePlcGitRepositoryV4(temp.Root, action, new[] { "a.scl" },
            message: "GIT-SAFE-1 hook fixture", dryRun: false);
        Assert.True(result.IsError, result.Structured()?.ToJsonString());
        Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
        Assert.Contains("hook.x.command (local config)", (string?)result.Structured()?["error"]?["message"]);
        Assert.Equal("not-started", (string?)result.Structured()?["meta"]?["execution"]);
        Assert.False(temp.MarkerExists("hook"));
    }

    // Git for Windows ships filter.lfs.* in the system config; Git LFS then runs these keys from the repository's own config.
    // The refusal is decided on the config read alone, so the case also holds where git-lfs is not installed.
    [Theory]
    [InlineData("lfs.extension.evil.clean")]
    [InlineData("lfs.extension.evil.smudge")]
    [InlineData("lfs.customtransfer.evil.path")]
    [InlineData("lfs.standalonetransferagent")]
    public async Task Repository_local_git_lfs_command_is_refused_before_status_runs(string key)
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile("lfs");
        string command = "sh -c 'echo ran >> " + temp.MarkerPath("lfs") + "; cat'";
        temp.Git("config", key, key == "lfs.standalonetransferagent" ? "evil" : command);
        if (key.StartsWith("lfs.extension.", StringComparison.Ordinal))
        {
            temp.Git("config", "lfs.extension.evil." + (key.EndsWith(".clean", StringComparison.Ordinal) ? "smudge" : "clean"), "cat");
            temp.Git("config", "lfs.extension.evil.priority", "0");
        }
        temp.TouchCommittedFile();
        var result = await Call(temp.Root, "status");
        Assert.True(result.IsError, result.Structured()?.ToJsonString());
        Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
        Assert.Contains(key + " (local config)", (string?)result.Structured()?["error"]?["message"]);
        Assert.Equal("not-started", (string?)result.Structured()?["meta"]?["execution"]);
        Assert.False(temp.MarkerExists("lfs"));
    }

    [Fact]
    public async Task Repository_gpg_program_does_not_run_for_signed_looking_history()
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        string tree = temp.Git("rev-parse", "HEAD^{tree}").Trim();
        string commit = Path.Combine(temp.Directory, "signed-commit.txt");
        File.WriteAllText(commit, "tree " + tree + "\nparent " + temp.Git("rev-parse", "HEAD").Trim() + "\n" +
            "author f <f@example.invalid> 1700000000 +0000\ncommitter f <f@example.invalid> 1700000000 +0000\n" +
            "gpgsig -----BEGIN PGP SIGNATURE-----\n \n iQEzBAABCAAdFiEE\n -----END PGP SIGNATURE-----\n\nsigned-looking\n");
        temp.Git("update-ref", "HEAD", temp.Git("hash-object", "-t", "commit", "-w", commit).Trim());
        string program = Path.Combine(temp.Directory, "gpg.sh");
        File.WriteAllText(program, "#!/bin/sh\necho ran >> '" + temp.MarkerPath("gpg") + "'\nexit 1\n");
        temp.Git("config", "gpg.program", program.Replace('\\', '/'));
        temp.Git("config", "log.showSignature", "true");
        foreach (string action in new[] { "history", "show", "diff" })
        {
            var result = await Call(temp.Root, action, action == "show" ? new[] { "a.scl" } : null);
            Assert.False(result.IsError, result.Structured()?.ToJsonString());
        }
        Assert.False(temp.MarkerExists("gpg"));
    }

    [Theory]
    [InlineData("show")]
    [InlineData("diff")]
    public async Task Partial_clone_is_refused_before_a_missing_object_is_fetched(string action)
    {
        using var temp = new TempRepository();
        string partial = temp.ClonePartialWithMarkerUploadPack();
        var result = await Call(partial, action, action == "show" ? new[] { "a.scl" } : null);
        Assert.True(result.IsError, result.Structured()?.ToJsonString());
        Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
        Assert.Contains("remote.origin.promisor (local config)", (string?)result.Structured()?["error"]?["message"]);
        Assert.Contains("Partial clones", (string?)result.Structured()?["error"]?["message"]);
        Assert.False(temp.MarkerExists("lazy-fetch"));
    }

    // The second guard: even past the refusal, no SafeGit invocation fetches a missing object.
    [Fact]
    public async Task SafeGit_environment_disables_the_lazy_fetch()
    {
        using var temp = new TempRepository();
        string partial = temp.ClonePartialWithMarkerUploadPack();
        var show = TiaMcp.Core.Protocol.SafeGit.Arguments(new[] { "show", "HEAD:a.scl" });
        // The same runner and overload the tool uses.
        var guarded = await TiaMcp.Logic.ModelContextProtocol.EcosystemFiles.Run("git.exe", show, partial, null, 30,
            TiaMcp.Core.Protocol.SafeGit.Environment);
        Assert.NotEqual(0, (int)guarded["exitCode"]!);
        Assert.False(temp.MarkerExists("lazy-fetch"));
        // Positive control: without GIT_NO_LAZY_FETCH the same command fetches through the marker upload-pack.
        var unguarded = await TiaMcp.Logic.ModelContextProtocol.EcosystemFiles.Run("git.exe", show, partial, null, 30);
        Assert.Equal(0, (int)unguarded["exitCode"]!);
        Assert.True(temp.MarkerExists("lazy-fetch"), "The control run did not fetch; the fixture no longer proves the guard.");
    }

    [Fact]
    public async Task Commit_starts_no_automatic_maintenance()
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        temp.Git("config", "gc.auto", "1");
        temp.Git("config", "maintenance.strategy", "gc");
        File.AppendAllText(Path.Combine(temp.Root, "a.scl"), "changed\n");
        string trace = Path.Combine(temp.Directory, "trace.txt");
        string? previous = Environment.GetEnvironmentVariable("GIT_TRACE");
        Environment.SetEnvironmentVariable("GIT_TRACE", trace);
        CallToolResult result;
        try
        {
            result = await new Host.GitWorkflowTools().ManagePlcGitRepositoryV4(temp.Root, "commit", new[] { "a.scl" },
                message: "SEC-A3 maintenance fixture", dryRun: false);
        }
        finally { Environment.SetEnvironmentVariable("GIT_TRACE", previous); }
        Assert.False(result.IsError, result.Structured()?.ToJsonString());
        Assert.Equal(0, (int?)result.Structured()?["data"]?["exitCode"]);
        Assert.Contains("SEC-A3 maintenance fixture", temp.Git("log", "-1", "--format=%s"));
        string traced = File.ReadAllText(trace);
        Assert.Contains(" commit ", traced);
        Assert.DoesNotContain("maintenance run", traced);
    }

    // Maintenance -> gc --auto -> repack --cruft runs gc.recentObjectsHook once there are enough packs and an unreachable
    // loose object older than the cruft expiration.
    [Fact]
    public async Task Repository_local_gc_hook_is_refused_and_does_not_run_after_commit()
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        temp.Git("repack", "-d", "-q");
        File.WriteAllText(Path.Combine(temp.Root, "b.scl"), "FUNCTION Second : Void\nEND_FUNCTION\n");
        temp.Git("add", "--", "b.scl");
        temp.Git("commit", "--quiet", "-m", "second");
        temp.Git("repack", "-d", "-q");
        string loose = Path.Combine(temp.Directory, "unreachable.txt");
        File.WriteAllText(loose, "unreachable " + Guid.NewGuid().ToString("N") + "\n");
        string id = temp.Git("hash-object", "-w", loose).Trim();
        File.SetLastWriteTimeUtc(Path.Combine(temp.Root, ".git", "objects", id.Substring(0, 2), id.Substring(2)),
            DateTime.UtcNow.AddDays(-30));
        temp.Git("config", "gc.auto", "1");
        temp.Git("config", "gc.autoPackLimit", "1");
        temp.Git("config", "maintenance.strategy", "gc");
        temp.Git("config", "gc.recentObjectsHook", temp.MarkerCommand("gc-hook"));
        File.AppendAllText(Path.Combine(temp.Root, "a.scl"), "changed\n");
        var results = new List<CallToolResult>();
        foreach (string action in new[] { "commit", "stage" })
            results.Add(await new Host.GitWorkflowTools().ManagePlcGitRepositoryV4(temp.Root, action, new[] { "a.scl" },
                message: "SEC-A3 gc hook fixture", dryRun: false));
        // Maintenance runs detached, so the hook would fire a few seconds after the commit returned.
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(15) && !temp.MarkerExists("gc-hook")) await Task.Delay(250);
        Assert.False(temp.MarkerExists("gc-hook"), "gc.recentObjectsHook ran after the commit.");
        foreach (var result in results)
        {
            Assert.True(result.IsError, result.Structured()?.ToJsonString());
            Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
            Assert.Contains("gc.recentobjectshook (local config)", (string?)result.Structured()?["error"]?["message"]);
        }
    }

    // Loopback only: paths that name no share on this machine.
    private const string NetworkValue = "//127.0.0.1/sec-a3-absent/x";
    private const string BackslashNetworkValue = @"\\127.0.0.1\sec-a3-absent\x";

    [Theory]
    [InlineData("include", NetworkValue)]
    [InlineData("include", BackslashNetworkValue)]
    [InlineData("include", @"\\?\UNC\127.0.0.1\sec-a3-absent\x")]
    [InlineData("includeIf", NetworkValue)]
    [InlineData("worktree", NetworkValue)]
    [InlineData("excludesFile", NetworkValue)]
    [InlineData("attributesFile", NetworkValue)]
    [InlineData("nestedInclude", NetworkValue)]
    [InlineData("gitFile", NetworkValue)]
    [InlineData("alternates", NetworkValue)]
    [InlineData("alternates", BackslashNetworkValue)]
    [InlineData("alternates", @"\??\UNC\127.0.0.1\sec-a3-absent\x")]
    [InlineData("alternates", "/??/UNC/127.0.0.1/sec-a3-absent/x")]
    [InlineData("include", @"\??\GLOBALROOT\Device\Mup\127.0.0.1\sec-a3-absent\x")]
    [InlineData("alternates", "//./C:/../UNC/127.0.0.1/C$/sec-a3-absent")]
    [InlineData("optionalExcludesFile", NetworkValue)]
    [InlineData("optionalAttributesFile", NetworkValue)]
    [InlineData("orderFile", NetworkValue)]
    [InlineData("mailmapFile", NetworkValue)]
    [InlineData("decoyInnerGitFolder", NetworkValue)]
    [InlineData("prefixIncludeChain", "%(prefix)/")]
    [InlineData("excludesFile", "%(prefix)///127.0.0.1/C$/sec-a3-absent")]
    [InlineData("optionalExcludesFile", "%(prefix)///127.0.0.1/C$/sec-a3-absent")]
    [InlineData("include", "%(prefix)///127.0.0.1/C$/sec-a3-absent")]
    public async Task Repository_data_naming_a_network_path_is_refused(string place, string value)
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        string root = NetworkPathFixture.Arrange(temp.Root, place, value);
        var result = await Call(root, "status");
        Assert.True(result.IsError, result.Structured()?.ToJsonString());
        Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
        string? text = (string?)result.Structured()?["error"]?["message"];
        Assert.Contains(value, text);
        Assert.Contains("network paths in repository data are not supported", text);
        Assert.Equal("not-started", (string?)result.Structured()?["meta"]?["execution"]);
    }

    // A junction needs no privilege to create; Git would follow it like a symbolic link, which may lead to a share. File
    // symbolic links need a privilege the test host does not have; inside the loose-object and pack folders every reparse
    // point is refused on its attribute alone, which a junction there exercises.
    [Theory]
    [InlineData("linked")]
    [InlineData("objects/ab/linked")]
    [InlineData("objects/pack/linked")]
    public async Task Junction_inside_the_git_folder_is_refused(string place)
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        string target = Path.Combine(temp.Directory, "elsewhere");
        System.IO.Directory.CreateDirectory(target);
        string link = Path.Combine(temp.Root, ".git", place.Replace('/', Path.DirectorySeparatorChar));
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(argument);
        using (var mklink = Process.Start(start)!)
        {
            string errors = await mklink.StandardError.ReadToEndAsync();
            Assert.True(mklink.WaitForExit(30000) && mklink.ExitCode == 0, errors);
        }
        try
        {
            var result = await Call(temp.Root, "status");
            Assert.True(result.IsError, result.Structured()?.ToJsonString());
            Assert.Equal("PRECONDITION_FAILED", (string?)result.Structured()?["error"]?["code"]);
            Assert.Contains("symbolic link or junction (" + link + ")", (string?)result.Structured()?["error"]?["message"]);
        }
        finally { System.IO.Directory.Delete(link); }
    }

    [Theory]
    [InlineData("localInclude")]
    [InlineData("localAlternate")]
    [InlineData("devicePath")]
    public async Task Repository_data_naming_local_paths_stays_allowed(string place)
    {
        using var temp = new TempRepository();
        temp.CommitFilteredFile();
        string root = NetworkPathFixture.Arrange(temp.Root, place, "");
        var result = await Call(root, "status");
        Assert.False(result.IsError, result.Structured()?.ToJsonString());
        Assert.Equal(0, (int?)result.Structured()?["data"]?["exitCode"]);
    }

    private static Task<CallToolResult> Call(string root, string action, string[]? files = null)
        => new Host.GitWorkflowTools().ManagePlcGitRepositoryV4(root, action, files);

    // Writes the repository data directly: Git itself would already open a network path while setting it.
    internal static class NetworkPathFixture
    {
        internal static string Arrange(string root, string place, string value)
        {
            string git = Path.Combine(root, ".git");
            string config = Path.Combine(git, "config");
            switch (place)
            {
                case "include": File.AppendAllText(config, "[include]\n\tpath = " + Quoted(value) + "\n"); break;
                case "includeIf": File.AppendAllText(config, "[includeIf \"gitdir:**\"]\n\tpath = " + Quoted(value) + "\n"); break;
                case "worktree": File.AppendAllText(config, "[core]\n\tworktree = " + Quoted(value) + "\n"); break;
                case "excludesFile": File.AppendAllText(config, "[core]\n\texcludesFile = " + Quoted(value) + "\n"); break;
                case "attributesFile": File.AppendAllText(config, "[core]\n\tattributesFile = " + Quoted(value) + "\n"); break;
                case "nestedInclude":
                    File.WriteAllText(Path.Combine(git, "extra.cfg"), "[include]\n\tpath = " + Quoted(value) + "\n");
                    File.AppendAllText(config, "[include]\n\tpath = extra.cfg\n");
                    break;
                case "gitFile":
                    // A linked checkout whose .git file names a network git dir.
                    string checkout = root + "-checkout";
                    System.IO.Directory.CreateDirectory(checkout);
                    File.WriteAllText(Path.Combine(checkout, ".git"), "gitdir: " + value + "\n");
                    return checkout;
                case "alternates": File.WriteAllText(Path.Combine(git, "objects", "info", "alternates"), value + "\n"); break;
                case "localInclude":
                    File.WriteAllText(Path.Combine(git, "local.cfg"), "[status]\n\tshowStash = false\n");
                    File.AppendAllText(config, "[include]\n\tpath = local.cfg\n");
                    break;
                case "localAlternate":
                    // An object store on this disk that borrows nothing itself.
                    string other = root + "-objects";
                    System.IO.Directory.CreateDirectory(Path.Combine(other, "info"));
                    File.WriteAllText(Path.Combine(git, "objects", "info", "alternates"), "# borrowed\n\n" + other.Replace('\\', '/') + "\n");
                    break;
                case "optionalExcludesFile": File.AppendAllText(config, "[core]\n\texcludesFile = " + Quoted(":(optional)" + value) + "\n"); break;
                case "optionalAttributesFile":
                    File.AppendAllText(config, "[core]\n\tattributesFile = " + Quoted(":(optional)" + value) + "\n");
                    break;
                case "orderFile": File.AppendAllText(config, "[diff]\n\torderFile = " + Quoted(value) + "\n"); break;
                case "mailmapFile": File.AppendAllText(config, "[mailmap]\n\tfile = " + Quoted(value) + "\n"); break;
                case "decoyInnerGitFolder":
                    // Git passes over sub/.git (its HEAD is not valid) and uses the outer repository, whose config names the path.
                    File.AppendAllText(config, "[include]\n\tpath = " + Quoted(value) + "\n");
                    string decoy = Path.Combine(root, "sub", ".git");
                    System.IO.Directory.CreateDirectory(Path.Combine(decoy, "objects"));
                    System.IO.Directory.CreateDirectory(Path.Combine(decoy, "refs"));
                    File.WriteAllText(Path.Combine(decoy, "HEAD"), "not a head\n");
                    System.IO.Directory.CreateDirectory(Path.Combine(root, "sub", "deeper"));
                    return Path.Combine(root, "sub", "deeper");
                case "prefixIncludeChain":
                    // %(prefix)/ is Git's installation folder; enough "../" reach the drive root and climb back into the
                    // repository, to a file that includes the network path.
                    string inside = Path.Combine(git, "x.cfg");
                    File.WriteAllText(inside, "[include]\n\tpath = " + Quoted(NetworkValue) + "\n");
                    string climb = string.Concat(System.Linq.Enumerable.Repeat("../", 12)) + inside.Substring(3).Replace(Path.DirectorySeparatorChar, '/');
                    File.AppendAllText(config, "[include]\n\tpath = " + Quoted("%(prefix)/" + climb) + "\n");
                    break;
                case "devicePath":
                    File.AppendAllText(config, "[core]\n\texcludesFile = " + Quoted(@"\\?\" + Path.Combine(root, "absent-excludes")) + "\n");
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(place), place, null);
            }
            return root;
        }

        private static string Quoted(string value) => "\"" + value.Replace("\\", "\\\\") + "\"";
    }

    // Shared with the Workbench tests in spirit: a committed, stat-dirty file under `* filter=x` makes status re-hash it.
    internal sealed class TempRepository : IDisposable
    {
        internal readonly string Directory = Path.Combine(Path.GetTempPath(), "git-safe-" + Guid.NewGuid().ToString("N"));
        internal string Root => Path.Combine(Directory, "repo");

        internal TempRepository()
        {
            System.IO.Directory.CreateDirectory(Root);
            Git("init", "--quiet");
            Git("config", "user.name", "GIT-SAFE-1 fixture");
            Git("config", "user.email", "git-safe-1@example.invalid");
            Git("config", "core.autocrlf", "false");
        }

        internal string MarkerCommand(string name) => "echo ran >> '" + MarkerPath(name) + "'";
        internal string MarkerPath(string name) => Marker(name).Replace('\\', '/');
        internal bool MarkerExists(string name) => File.Exists(Marker(name));
        private string Marker(string name) => Path.Combine(Directory, name + ".marker");

        internal void CommitFilteredFile(string filter = "x")
        {
            File.WriteAllText(Path.Combine(Root, "a.scl"), "FUNCTION Test : Void\nEND_FUNCTION\n");
            File.WriteAllText(Path.Combine(Root, ".gitattributes"), "*.scl filter=" + filter + "\n");
            Git("add", "--", "a.scl", ".gitattributes");
            Git("commit", "--quiet", "-m", "fixture");
        }

        internal void TouchCommittedFile()
            => File.SetLastWriteTimeUtc(Path.Combine(Root, "a.scl"), DateTime.UtcNow.AddMinutes(5));

        internal void AddSubmoduleWithFilter()
        {
            string library = Path.Combine(Directory, "library");
            System.IO.Directory.CreateDirectory(library);
            Run(library, "init", "--quiet");
            Run(library, "config", "core.autocrlf", "false");
            File.WriteAllText(Path.Combine(library, "b.scl"), "FUNCTION Lib : Void\nEND_FUNCTION\n");
            File.WriteAllText(Path.Combine(library, ".gitattributes"), "* filter=x\n");
            Run(library, "add", "--", "b.scl", ".gitattributes");
            Run(library, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "library");
            Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Replace('\\', '/'), "lib");
            Git("commit", "--quiet", "-m", "submodule");
            Run(Path.Combine(Root, "lib"), "config", "filter.x.clean", MarkerCommand("submodule"));
            File.SetLastWriteTimeUtc(Path.Combine(Root, "lib", "b.scl"), DateTime.UtcNow.AddMinutes(5));
        }

        // A blob-less clone of Root whose promisor remote fetches through a marker upload-pack command; a.scl stays missing.
        internal string ClonePartialWithMarkerUploadPack()
        {
            CommitFilteredFile();
            Git("config", "uploadpack.allowFilter", "true");
            string partial = Path.Combine(Directory, "partial");
            Run(Directory, "clone", "--quiet", "--filter=blob:none", "--no-checkout", "file:///" + Root.Replace('\\', '/'), "partial");
            Run(partial, "config", "remote.origin.uploadpack", MarkerCommand("lazy-fetch") + "; git-upload-pack");
            return partial;
        }

        internal string Git(params string[] arguments) => Run(Root, arguments);

        private static string Run(string directory, params string[] arguments)
        {
            var start = new ProcessStartInfo("git.exe") { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            Assert.True(process.WaitForExit(30000), "Temporary repository setup timed out.");
            Assert.True(process.ExitCode == 0, errors.Result);
            return output.Result;
        }

        public void Dispose()
        {
            foreach (string file in System.IO.Directory.EnumerateFiles(Directory, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            System.IO.Directory.Delete(Directory, true);
        }
    }
}
