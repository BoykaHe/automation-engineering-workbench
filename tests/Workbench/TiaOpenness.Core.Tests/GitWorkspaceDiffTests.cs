using System;
using System.Diagnostics;
using System.IO;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Core.Inspection;
using Xunit;

namespace TiaOpenness.Core.Tests;

public sealed class GitWorkspaceDiffTests
{
    [Fact]
    public void Tracked_block_edit_reports_added_and_removed_lines()
    {
        var root = CreateRepository();
        var file = Path.Combine(root, "FB_Axis.s7dcl");
        File.WriteAllText(file, "old block body\n");
        Git(root, "add", "FB_Axis.s7dcl");
        File.WriteAllText(file, "new block body\n");
        var diff = GitWorkspaceDiff.Read("test", root, "FB_Axis");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.Removed && l.Text == "-old block body");
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.Added && l.Text == "+new block body");
    }

    [Fact]
    public void New_mapped_block_without_extension_resolves_actual_unicode_filename()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "FB 轴.s7dcl"), "new mapped source\n");
        File.WriteAllText(Path.Combine(root, "unrelated.s7dcl"), "unrelated source\n");
        var diff = GitWorkspaceDiff.Read("test", root, Path.Combine(root, "FB 轴"));
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.Added && l.Text == "+new mapped source");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+unrelated source");
    }

    [Fact]
    public void Whole_workspace_shows_new_files_alongside_tracked_changes()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "existing.s7dcl"), "before\n");
        Git(root, "add", "existing.s7dcl");
        File.WriteAllText(Path.Combine(root, "existing.s7dcl"), "after\n");
        File.WriteAllText(Path.Combine(root, "new.s7dcl"), "new source\n");
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+after");
        Assert.Contains(diff.Lines, l => l.Text == "+new source");
    }

    [Fact]
    public void Staged_only_block_is_visible_before_the_first_commit()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Staged.scl"), "staged source body\n");
        Git(root, "add", "Staged.scl");
        var diff = GitWorkspaceDiff.Read("test", root, "Staged");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+staged source body");
    }

    [Fact]
    public void StemDoesNotMatchSiblingPrefix()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Motor.xml"), "motor source\n");
        File.WriteAllText(Path.Combine(root, "Motor2.xml"), "second motor source\n");
        File.WriteAllText(Path.Combine(root, "Motor_Old.xml"), "old motor source\n");
        var diff = GitWorkspaceDiff.Read("test", root, "Motor");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+motor source");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+second motor source");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+old motor source");
    }

    [Fact]
    public void DottedStemFindsItsXml()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "PLC.Line.Axis.xml"), "axis source\n");
        File.WriteAllText(Path.Combine(root, "PLC.Line.Axis.Sub.xml"), "sub axis source\n");
        var diff = GitWorkspaceDiff.Read("test", root, "PLC.Line.Axis");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+axis source");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+sub axis source");
    }

    [Fact]
    public void File_format_excludes_other_export_formats_of_the_same_stem()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Main.s7dcl"), "declaration source\n");
        File.WriteAllText(Path.Combine(root, "Main.s7res"), "resource source\n");
        File.WriteAllText(Path.Combine(root, "Main.xml"), "xml source\n");
        var xml = GitWorkspaceDiff.Read("test", root, "Main", "SimaticML");
        Assert.True(xml.Available, xml.Detail);
        Assert.Contains(xml.Lines, l => l.Text == "+xml source");
        Assert.DoesNotContain(xml.Lines, l => l.Text == "+declaration source");
        Assert.DoesNotContain(xml.Lines, l => l.Text == "+resource source");
        // A format that names none of the files keeps every file of the stem.
        var unknown = GitWorkspaceDiff.Read("test", root, "Main", "json");
        Assert.Contains(unknown.Lines, l => l.Text == "+xml source");
        Assert.Contains(unknown.Lines, l => l.Text == "+declaration source");
        Assert.Contains(unknown.Lines, l => l.Text == "+resource source");
    }

    [Theory]
    [InlineData("s7dcl")]
    [InlineData("SimaticSd")]
    public void Sd_block_keeps_its_resource_file_beside_the_declaration(string format)
    {
        // A comment-only change touches only the .s7res file of a SIMATIC SD block.
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Main.s7dcl"), "declaration source\n");
        File.WriteAllText(Path.Combine(root, "Main.s7res"), "old comment\n");
        File.WriteAllText(Path.Combine(root, "Main.xml"), "xml source\n");
        Git(root, "add", "--", ".");
        Git(root, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "fixture");
        File.WriteAllText(Path.Combine(root, "Main.s7res"), "new comment\n");
        File.WriteAllText(Path.Combine(root, "Main.xml"), "changed xml source\n");
        var diff = GitWorkspaceDiff.Read("test", root, "Main", format);
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "-old comment");
        Assert.Contains(diff.Lines, l => l.Text == "+new comment");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+changed xml source");
    }

    [Fact]
    public void No_matching_workspace_file_is_not_reported_as_no_change()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Other.s7dcl"), "other source\n");
        var diff = GitWorkspaceDiff.Read("test", root, "Missing");
        Assert.False(diff.Available);
        Assert.Empty(diff.Lines);
        Assert.Contains("No workspace file matches Missing", diff.Detail);
    }

    [Fact]
    public void Case_mismatch_uses_the_real_file_name()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Motor.s7dcl"), "old motor body\n");
        Git(root, "add", "--", "Motor.s7dcl");
        File.WriteAllText(Path.Combine(root, "Motor.s7dcl"), "new motor body\n");
        foreach (var file in new[] { "motor", "motor.s7dcl", "MOTOR" })
        {
            var diff = GitWorkspaceDiff.Read("test", root, file);
            Assert.True(diff.Available, diff.Detail);
            Assert.Contains(diff.Lines, l => l.Text == "-old motor body");
            Assert.Contains(diff.Lines, l => l.Text == "+new motor body");
        }
    }

    [Fact]
    public void Workspace_in_a_repository_subfolder_finds_a_staged_deletion()
    {
        var repository = CreateRepository();
        var root = Path.Combine(repository, "ws");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Gone.s7dcl"), "gone body\n");
        File.WriteAllText(Path.Combine(root, "Kept.s7dcl"), "kept body\n");
        Git(repository, "add", "--", ".");
        Git(repository, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "fixture");
        Git(repository, "rm", "--quiet", "--", "ws/Gone.s7dcl");
        File.AppendAllText(Path.Combine(root, "Kept.s7dcl"), "kept change\n");
        var diff = GitWorkspaceDiff.Read("test", root, "Gone");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "-gone body");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+kept change");
    }

    [Fact]
    public void Exact_path_is_used_when_the_file_exists()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Exact"), "exact source\n");
        File.WriteAllText(Path.Combine(root, "Exact.xml"), "extension source\n");
        var diff = GitWorkspaceDiff.Read("test", root, "Exact");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+exact source");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+extension source");
    }

    [Fact]
    public void Chinese_and_spaced_stem_in_a_subdirectory_finds_its_tracked_change()
    {
        var root = CreateRepository();
        var folder = Path.Combine(root, "程序 块", "Line 1");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "FB 轴.s7dcl"), "old axis body\n");
        File.WriteAllText(Path.Combine(folder, "FB 轴2.s7dcl"), "sibling body\n");
        Git(root, "add", "--", ".");
        File.WriteAllText(Path.Combine(folder, "FB 轴.s7dcl"), "new axis body\n");
        File.WriteAllText(Path.Combine(folder, "FB 轴2.s7dcl"), "changed sibling body\n");
        var diff = GitWorkspaceDiff.Read("test", root, Path.Combine(folder, "FB 轴"));
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "-old axis body");
        Assert.Contains(diff.Lines, l => l.Text == "+new axis body");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "+changed sibling body");
        Assert.Contains("程序 块/Line 1/FB 轴.s7dcl", diff.ChangedFiles);
    }

    [Fact]
    public void Deleted_workspace_file_shows_its_removed_lines()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Removed.s7dcl"), "removed body\n");
        File.WriteAllText(Path.Combine(root, "Removed2.s7dcl"), "kept body\n");
        Git(root, "add", "--", ".");
        Git(root, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "fixture");
        File.Delete(Path.Combine(root, "Removed.s7dcl"));
        File.Delete(Path.Combine(root, "Removed2.s7dcl"));
        var diff = GitWorkspaceDiff.Read("test", root, "Removed");
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "-removed body");
        Assert.DoesNotContain(diff.Lines, l => l.Text == "-kept body");
        Git(root, "rm", "--quiet", "--cached", "--", "Removed.s7dcl");
        var staged = GitWorkspaceDiff.Read("test", root, "Removed");
        Assert.True(staged.Available, staged.Detail);
        Assert.Contains(staged.Lines, l => l.Text == "-removed body");
    }

    [Fact]
    public void DiffFailureIsNotAnEmptySuccess()
    {
        // The committed blob is gone: status still compares object ids, but diff has to read the old content and fails.
        var root = CreateRepository();
        Git(root, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(root, "Broken.s7dcl"), "committed body\n");
        Git(root, "add", "--", "Broken.s7dcl");
        Git(root, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "fixture");
        var blob = GitOutput(root, "rev-parse", "HEAD:Broken.s7dcl");
        var objectFile = Path.Combine(root, ".git", "objects", blob.Substring(0, 2), blob.Substring(2));
        File.SetAttributes(objectFile, FileAttributes.Normal);
        File.Delete(objectFile);
        File.WriteAllText(Path.Combine(root, "Broken.s7dcl"), "changed body that is longer\n");
        foreach (var file in new[] { "Broken", null })
        {
            var diff = GitWorkspaceDiff.Read("test", root, file);
            Assert.False(diff.Available);
            Assert.Empty(diff.Lines);
            Assert.Contains("git diff failed", diff.Detail);
        }
    }

    [Fact]
    public void Relative_workspace_path_still_reads_the_real_repository()
    {
        var root = CreateRepository();
        File.WriteAllText(Path.Combine(root, "Relative.scl"), "relative workspace source\n");
        var relative = Path.GetRelativePath(System.Environment.CurrentDirectory, root);
        var diff = GitWorkspaceDiff.Read("test", relative, null);
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, line => line.Text == "+relative workspace source");
    }

    [Fact]
    public void Repository_local_clean_filter_is_refused_before_status_runs_it()
    {
        var root = CreateRepository();
        var marker = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-filter.marker");
        CommitFilteredFile(root);
        Git(root, "config", "filter.x.clean", MarkerCommand(marker));
        File.SetLastWriteTimeUtc(Path.Combine(root, "a.scl"), DateTime.UtcNow.AddMinutes(5));
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.False(diff.Available);
        Assert.Contains("filter.x.clean (local config)", diff.Detail);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Partial_clone_is_refused_before_a_missing_object_is_fetched()
    {
        var source = CreateRepository();
        CommitFilteredFile(source);
        Git(source, "config", "uploadpack.allowFilter", "true");
        var root = source + "-partial";
        var marker = source + "-lazy-fetch.marker";
        Git(Path.GetDirectoryName(source)!, "clone", "--quiet", "--filter=blob:none", "--no-checkout",
            "file:///" + source.Replace('\\', '/'), Path.GetFileName(root));
        Git(root, "config", "remote.origin.uploadpack", MarkerCommand(marker) + "; git-upload-pack");
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.False(diff.Available);
        Assert.Contains("remote.origin.promisor (local config)", diff.Detail);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Repository_local_config_hook_is_refused_before_status_runs_it()
    {
        // Config-defined hooks (Git 2.54+) ignore core.hooksPath; status refreshes the index and fires post-index-change.
        var root = CreateRepository();
        var marker = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-hook.marker");
        CommitFilteredFile(root);
        Git(root, "config", "hook.x.event", "post-index-change");
        Git(root, "config", "hook.x.command", MarkerCommand(marker));
        File.SetLastWriteTimeUtc(Path.Combine(root, "a.scl"), DateTime.UtcNow.AddMinutes(5));
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.False(diff.Available);
        Assert.Contains("hook.x.command (local config)", diff.Detail);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Local_fsmonitor_and_external_diff_stay_allowed_and_do_not_run()
    {
        var root = CreateRepository();
        var monitor = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-fsmonitor.marker");
        var external = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-external.marker");
        CommitFilteredFile(root);
        Git(root, "config", "core.fsmonitor", MarkerCommand(monitor));
        Git(root, "config", "diff.external", MarkerCommand(external));
        File.AppendAllText(Path.Combine(root, "a.scl"), "changed body\n");
        File.WriteAllText(Path.Combine(root, "new.scl"), "new body\n");
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.True(diff.Available, diff.Detail);
        Assert.Contains(diff.Lines, l => l.Text == "+changed body");
        Assert.Contains(diff.Lines, l => l.Text == "+new body");
        Assert.False(File.Exists(monitor));
        Assert.False(File.Exists(external));
    }

    [Fact]
    public void Submodule_filter_does_not_run_from_the_superproject()
    {
        var root = CreateRepository();
        var library = CreateRepository();
        var marker = Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-submodule.marker");
        CommitFilteredFile(library);
        Git(root, "-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Replace('\\', '/'), "lib");
        Git(root, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "submodule");
        Git(Path.Combine(root, "lib"), "config", "filter.x.clean", MarkerCommand(marker));
        File.SetLastWriteTimeUtc(Path.Combine(root, "lib", "a.scl"), DateTime.UtcNow.AddMinutes(5));
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.True(diff.Available, diff.Detail);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Unreadable_local_configuration_leaves_the_review_unavailable()
    {
        // The repository checks before rev-parse fail closed on this configuration, and rev-parse fails on it as well.
        var root = CreateRepository();
        File.AppendAllText(Path.Combine(root, ".git", "config"), "[filter \"x\"\n\tclean");
        var diff = GitWorkspaceDiff.Read("test", root, null);
        Assert.False(diff.Available);
        Assert.Empty(diff.Lines);
    }

    // Loopback only: paths that name no share on this machine.
    private const string NetworkValue = "//127.0.0.1/sec-a3-absent/x";
    private const string BackslashNetworkValue = @"\\127.0.0.1\sec-a3-absent\x";

    [Theory]
    [InlineData("include", NetworkValue)]
    [InlineData("include", BackslashNetworkValue)]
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
    public void Repository_data_naming_a_network_path_leaves_the_review_unavailable(string place, string value)
    {
        var root = CreateRepository();
        try
        {
            CommitFilteredFile(root);
            var diff = GitWorkspaceDiff.Read("test", ArrangeNetworkPath(root, place, value), null);
            Assert.False(diff.Available);
            Assert.Contains(value, diff.Detail);
            Assert.Contains("network paths in repository data are not supported", diff.Detail);
        }
        finally { DeleteRepository(root); }
    }

    [Theory]
    [InlineData("localInclude")]
    [InlineData("localAlternate")]
    [InlineData("devicePath")]
    public void Repository_data_naming_local_paths_keeps_the_review_available(string place)
    {
        var root = CreateRepository();
        try
        {
            CommitFilteredFile(root);
            File.AppendAllText(Path.Combine(root, "a.scl"), "changed body\n");
            var diff = GitWorkspaceDiff.Read("test", ArrangeNetworkPath(root, place, ""), null);
            Assert.True(diff.Available, diff.Detail);
            Assert.Contains(diff.Lines, l => l.Text == "+changed body");
        }
        finally { DeleteRepository(root); }
    }

    // Writes the repository data directly: Git itself would already open a network path while setting it.
    private static string ArrangeNetworkPath(string root, string place, string value)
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
                var checkout = root + "-checkout";
                Directory.CreateDirectory(checkout);
                File.WriteAllText(Path.Combine(checkout, ".git"), "gitdir: " + value + "\n");
                return checkout;
            case "alternates": File.WriteAllText(Path.Combine(git, "objects", "info", "alternates"), value + "\n"); break;
            case "localInclude":
                File.WriteAllText(Path.Combine(git, "local.cfg"), "[status]\n\tshowStash = false\n");
                File.AppendAllText(config, "[include]\n\tpath = local.cfg\n");
                break;
            case "localAlternate":
                // An object store on this disk that borrows nothing itself.
                var other = root + "-objects";
                Directory.CreateDirectory(Path.Combine(other, "info"));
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

    private static void DeleteRepository(string root)
    {
        foreach (var folder in new[] { root, root + "-checkout", root + "-objects" })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, true);
        }
    }

    // Every configured command only appends to a marker beside the temporary repository.
    private static string MarkerCommand(string marker) => "echo ran >> '" + marker.Replace('\\', '/') + "'";

    private static void CommitFilteredFile(string root)
    {
        Git(root, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(root, "a.scl"), "FUNCTION Test : Void\nEND_FUNCTION\n");
        File.WriteAllText(Path.Combine(root, ".gitattributes"), "* filter=x\n");
        Git(root, "add", "--", "a.scl", ".gitattributes");
        Git(root, "-c", "user.name=f", "-c", "user.email=f@example.invalid", "commit", "--quiet", "-m", "fixture");
    }

    private static string CreateRepository()
    {
        var root = Path.Combine(Path.GetTempPath(), "studio-git-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Git(root, "init", "--quiet");
        return root;
    }

    private static string GitOutput(string root, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30000), "Temporary repository query timed out.");
        System.Threading.Tasks.Task.WaitAll(output, errors);
        Assert.True(process.ExitCode == 0, errors.Result);
        return output.Result.Trim();
    }

    private static void Git(string root, params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30000), "Temporary repository setup timed out.");
        System.Threading.Tasks.Task.WaitAll(output, errors);
        Assert.True(process.ExitCode == 0, errors.Result);
    }
}
