using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class PublishPreparedTests
{
    [Fact]
    public void Publish_commands_default_to_the_renamed_repository()
    {
        var options = Options.Parse(["-Version", "4.0.0-rc.2"], Program.BooleanOptions);
        Assert.Equal("asckye/automation-engineering-workbench", ReleaseCommands.PreparedPublishOptions(options).Repository);
    }

    [Theory]
    [InlineData("old-draft-body", "run upload-draft")]
    [InlineData("missing", "no candidate")]
    [InlineData("head", "HEAD differs")]
    [InlineData("dirty", "dirty tree")]
    [InlineData("hash", "ZIP hash differs")]
    [InlineData("local-sidecar", "sidecar")]
    [InlineData("local-sbom", "SBOM differs from candidate")]
    [InlineData("no-sbom", "SBOM differs from candidate")]
    [InlineData("no-sbom-hash", "no SBOM hash; run prepare again")]
    [InlineData("no-draft", "no draft")]
    [InlineData("404", "no draft")]
    [InlineData("size", "asset size or digest differs")]
    [InlineData("digest", "asset size or digest differs")]
    [InlineData("sidecar", "asset size or digest differs")]
    [InlineData("sbom", "asset size or digest differs")]
    [InlineData("sbom-missing", "asset size or digest differs")]
    [InlineData("duplicate", "asset size or digest differs")]
    [InlineData("asset-id", "asset size or digest differs")]
    [InlineData("state", "asset size or digest differs")]
    public async Task RefusalsNeverPushTagOrPublish(string fault, string message)
    {
        using var f = new Fixture { Fault = fault };
        if (fault == "missing") File.Delete(f.CandidatePath);
        if (fault == "hash") { var bytes = File.ReadAllBytes(f.ZipPath); bytes[0] ^= 1; File.WriteAllBytes(f.ZipPath, bytes); }
        if (fault == "local-sidecar") File.WriteAllText(f.Sidecar, new string('0', 64) + "  " + f.ZipName + "\n");
        if (fault == "local-sbom") File.AppendAllText(f.SbomPath, " ");
        if (fault == "no-sbom") File.Delete(f.SbomPath);
        if (fault == "no-sbom-hash")
        {
            var old = JsonNode.Parse(File.ReadAllText(f.CandidatePath))!.AsObject();
            old.Remove("sbomSha256");
            File.WriteAllText(f.CandidatePath, old.ToJsonString());
        }
        if (fault == "no-draft") f.SaveCandidate(false);
        var error = await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("push", f.Events);
        Assert.DoesNotContain("tag", f.Events);
        Assert.DoesNotContain("publish", f.Events);
    }

    [Fact]
    public async Task VerifiesBeforePushAndUsesThePublishedUrlNeverTheDeadDraftUrl()
    {
        using var f = new Fixture();
        Assert.Equal(0, await f.Publish());
        Assert.Equal(new[] { "head", "status", "release", "ref", "push", "tag", "publish", "reachable" }, f.Events);
        Assert.Equal("refs/tags/v4.0.0-beta.3", f.Tag!["ref"]!.GetValue<string>());
        Assert.Equal(Fixture.Commit, f.Tag["sha"]!.GetValue<string>());
        Assert.False(f.Patch!["draft"]!.GetValue<bool>());
        Assert.True(f.Patch["prerelease"]!.GetValue<bool>());
        Assert.Equal("false", f.Patch["make_latest"]!.GetValue<string>());
        Assert.DoesNotContain("dead-draft-url", f.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DifferentTagCommitRefusesBeforePushIncludingAnnotatedTags(bool annotated)
    {
        using var f = new Fixture { TagCommit = "different", Annotated = annotated };
        Assert.Contains("tag", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("push", f.Events);
        Assert.DoesNotContain("tag", f.Events);
        Assert.DoesNotContain("publish", f.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingPreparedTagContinuesWithoutAnotherPost(bool annotated)
    {
        using var f = new Fixture { TagCommit = Fixture.Commit, Annotated = annotated };
        Assert.Equal(0, await f.Publish());
        Assert.DoesNotContain("tag", f.Events);
        Assert.Contains("publish", f.Events);
    }

    [Fact]
    public async Task LostTagResponseReadsTheRefAndContinues()
    {
        using var f = new Fixture { Fault = "lost-tag" };
        Assert.Equal(0, await f.Publish());
        Assert.Equal(2, f.Events.Count(e => e == "ref"));
        Assert.Single(f.Events, e => e == "tag");
        Assert.Contains("publish", f.Events);
    }

    [Fact]
    public async Task FailedTagCreationWithNoRefReportsRecoveryStateAndDoesNotFlip()
    {
        using var f = new Fixture { Fault = "tag-fail" };
        Assert.Contains("state unknown or draft not public", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Equal(2, f.Events.Count(e => e == "ref"));
        Assert.DoesNotContain("publish", f.Events);
    }

    [Fact]
    public async Task FailedFlipCanBeCompletedByRerunningTheSameCommand()
    {
        using var f = new Fixture { FlipFailures = 3 };
        var error = await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.Contains("state unknown or draft not public, rerun this command", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, f.Events.Count(e => e == "publish"));
        Assert.Equal(new[] { 5d, 5d }, f.Delays.Select(d => d.TotalSeconds));
        Assert.Equal(0, await f.Publish());
        Assert.Single(f.Events, e => e == "tag");
    }

    [Fact]
    public async Task FlipRetriesTwiceThenSucceeds()
    {
        using var f = new Fixture { FlipFailures = 2 };
        Assert.Equal(0, await f.Publish());
        Assert.Equal(3, f.Events.Count(e => e == "publish"));
        Assert.Equal(new[] { 5d, 5d }, f.Delays.Select(d => d.TotalSeconds));
    }

    [Theory]
    [InlineData("published")]
    [InlineData("lost-flip")]
    public async Task PublicRerunOnlyConfirmsCurrentAssetsAndTheirUrl(string mode)
    {
        using var f = new Fixture { Public = mode == "published", TagCommit = Fixture.Commit };
        if (mode == "lost-flip")
        {
            f.Fault = mode;
            f.ExpireAt = "publish";
            await Assert.ThrowsAsync<ReleaseException>(f.Publish);
            Assert.True(f.Public);
            f.Events.Clear(); f.Fault = ""; f.ExpireAt = ""; f.Seconds = 0;
        }
        Assert.Equal(0, await f.Publish());
        Assert.Equal(new[] { "head", "status", "release", "ref", "reachable" }, f.Events);
    }

    [Theory]
    [InlineData("digest")]
    [InlineData("different-tag")]
    [InlineData("missing-tag")]
    public async Task PublicReleaseWithDifferentAssetsOrTagRefusesWithoutWrites(string fault)
    {
        using var f = new Fixture {
            Public = true, TagCommit = fault == "missing-tag" ? null : fault == "different-tag" ? "different" : Fixture.Commit, Fault = fault };
        await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.DoesNotContain("push", f.Events);
        Assert.DoesNotContain("tag", f.Events);
        Assert.DoesNotContain("publish", f.Events);
        Assert.DoesNotContain("reachable", f.Events);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("release")]
    [InlineData("push")]
    public async Task ExpiredBudgetBeforeTagNeverPublishes(string expireAt)
    {
        using var f = new Fixture { ExpireAt = expireAt };
        Assert.Contains("budget", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.DoesNotContain("tag", f.Events);
        Assert.DoesNotContain("publish", f.Events);
    }

    [Theory]
    [InlineData(150, true)]
    [InlineData(151, false)]
    public async Task TagStartsOnlyWithinThe150SecondWindow(int seconds, bool allowed)
    {
        using var f = new Fixture { Seconds = seconds };
        if (allowed) Assert.Equal(0, await f.Publish());
        else Assert.Contains("150-second", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Equal(allowed, f.Events.Contains("tag"));
    }

    [Fact]
    public async Task FirstFlipStillRunsAfterTagButExpiredBudgetPreventsReachability()
    {
        using var f = new Fixture { ExpireAt = "tag" };
        var error = await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.Single(f.Events, e => e == "publish");
        Assert.DoesNotContain("reachable", f.Events);
        Assert.Contains("public, download not confirmed", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExpiredBudgetAfterFailedFirstFlipPreventsRetryAndNamesUnknownState()
    {
        using var f = new Fixture { FlipFailures = 3, ExpireAt = "publish" };
        Assert.Contains("state unknown or draft not public", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Single(f.Events, e => e == "publish");
        Assert.Empty(f.Delays);
    }

    [Fact]
    public async Task RetryDelayIsCappedAtTheTimeRemaining()
    {
        using var f = new Fixture { FlipFailures = 3, FirstFlipSeconds = 298 };
        Assert.Contains("state unknown or draft not public", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(2), Assert.Single(f.Delays));
        Assert.Equal(300, f.Seconds);
        Assert.Single(f.Events, e => e == "publish");
    }

    [Fact]
    public async Task DownloadRetriesUsePublishedUrlAndGrowingDelays()
    {
        using var f = new Fixture { DownloadFailures = 4 };
        Assert.Equal(0, await f.Publish());
        Assert.Equal(5, f.Events.Count(e => e == "reachable"));
        Assert.Equal(new[] { 10d, 20d, 40d, 80d }, f.Delays.Select(d => d.TotalSeconds));
    }

    [Fact]
    public async Task UnconfirmedDownloadReportsLiveReleaseAndCanBeRerun()
    {
        using var f = new Fixture { DownloadFailures = 5 };
        Assert.Contains("public, download not confirmed", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Equal(5, f.Events.Count(e => e == "reachable"));
        f.Events.Clear();
        Assert.Equal(0, await f.Publish());
        Assert.DoesNotContain("push", f.Events);
        Assert.DoesNotContain("tag", f.Events);
        Assert.DoesNotContain("publish", f.Events);
    }

    [Fact]
    public async Task ReachabilityStopsAtTheHardDeadline()
    {
        using var f = new Fixture { DownloadFailures = 5, FirstFlipSeconds = 299 };
        Assert.Contains("public, download not confirmed", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Equal(300, f.Seconds);
        Assert.Equal(TimeSpan.FromSeconds(1), Assert.Single(f.Delays));
        Assert.Single(f.Events, e => e == "reachable");
    }

    [Fact]
    public async Task FailedPushDoesNotCreateTag()
    {
        using var f = new Fixture { Fault = "push" };
        await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.DoesNotContain("tag", f.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UploadCreatesOrReusesADraftAndRemovesStaleDuplicates(bool reuse)
    {
        using var f = new Fixture { Reuse = reuse };
        f.Assets.Add(f.Asset(10, f.ZipName, [1]));
        f.Assets.Add(f.Asset(11, f.ZipName, [2]));
        f.Assets.Add(f.Asset(12, "unrelated.txt", [3]));
        await f.Upload();
        Assert.Equal(new[] { f.ZipName, Path.GetFileName(f.Sidecar), Path.GetFileName(f.SbomPath) }, f.Assets.Select(a => a["name"]!.GetValue<string>()));
        Assert.Equal("master", f.DraftBody!["target_commitish"]!.GetValue<string>());
        Assert.True(f.DraftBody["draft"]!.GetValue<bool>());
        Assert.True(f.DraftBody["prerelease"]!.GetValue<bool>());
        Assert.Equal("false", f.DraftBody["make_latest"]!.GetValue<string>());
        Assert
            .Contains("https://fixture.invalid/acme/project/blob/" + Fixture.Commit + "/docs/releases/../guides/check.md", f.DraftBody["body"]!
                .GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(Fixture.Hash(File.ReadAllBytes(f.ZipPath)), f.DraftBody["body"]!.GetValue<string>(), StringComparison.Ordinal);
        var candidate = JsonNode.Parse(File.ReadAllText(f.CandidatePath))!;
        Assert.Equal(42, candidate["draftReleaseId"]!.GetValue<int>());
        Assert.Equal(f.Assets[0]["id"]!.GetValue<long>(), candidate["draftAssetId"]!.GetValue<long>());
        Assert.Equal(123, candidate["fileCount"]!.GetValue<int>());
        Assert.DoesNotContain("push", f.Events);
        Assert.DoesNotContain("tag", f.Events);
        Assert.DoesNotContain("publish", f.Events);
    }

    [Fact]
    public async Task DraftBodyNamesTheSbomAndTheScanResultInBothLanguages()
    {
        using var f = new Fixture();
        await f.Upload();
        var body = f.DraftBody!["body"]!.GetValue<string>();
        int split = PrereleaseNotes.RequireLanguages(body);
        string sbom = "`" + Path.GetFileName(f.SbomPath) + "`", hash = Fixture.Hash(File.ReadAllBytes(f.SbomPath));
        const string criteria = "](https://fixture.invalid/acme/project/blob/" + Fixture.Commit
            + "/docs/releases/../manuals/validation.md#安全规则和漏洞扫描)";
        foreach (var section in new[] { body[..split], body[split..] })
        {
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(section, ReleaseEvidence.Begin));
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(section, ReleaseEvidence.End));
            Assert.Contains(sbom, section, StringComparison.Ordinal);
            Assert.Contains(hash, section, StringComparison.Ordinal);
            Assert.Contains("2026-12-14", section, StringComparison.Ordinal);
            Assert.Contains("`https://api.nuget.org/v3/index.json`", section, StringComparison.Ordinal);
            Assert.Contains("Critical 0, High 1, Moderate 2, Low 0", section, StringComparison.Ordinal);
            Assert.Contains(criteria, section, StringComparison.Ordinal);
        }
        Assert.Contains("NuGet 依赖扫描", body[..split], StringComparison.Ordinal);
        Assert.Contains("不覆盖随包的 .NET 和 Python 运行时及第三方源码", body[..split], StringComparison.Ordinal);
        Assert.Contains("NuGet dependency scan", body[split..], StringComparison.Ordinal);
        Assert.Contains("does not cover the bundled .NET and Python runtimes or the vendored sources", body[split..], StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedUploadRetriesAndVerifiedZipIsNotUploadedAgain()
    {
        using var f = new Fixture { Reuse = true, UploadFailures = 1 };
        f.Assets.Add(f.Asset(50, f.ZipName, File.ReadAllBytes(f.ZipPath)));
        await f.Upload();
        Assert.DoesNotContain("upload:" + f.ZipName, f.Events);
        Assert.Equal(2, f.Events.Count(e => e == "upload:" + Path.GetFileName(f.Sidecar)));
        Assert.Equal(3, f.Assets.Count);
        Assert.All(f.Assets, asset => Assert.Equal("uploaded", asset["state"]!.GetValue<string>()));
    }

    [Fact]
    public async Task FirstZipUploadFailureIsRetriedAndBothAssetsAreVerified()
    {
        using var f = new Fixture { UploadFailures = 1 };
        await f.Upload();
        Assert.Equal(2, f.Events.Count(e => e == "upload:" + f.ZipName));
        Assert.Single(f.Events, e => e == "upload:" + Path.GetFileName(f.Sidecar));
        Assert.Equal(3, f.Assets.Count);
        Assert.All(f.Assets, asset => Assert.Equal("uploaded", asset["state"]!.GetValue<string>()));
    }

    [Fact]
    public async Task VerifiedDuplicatesAreRemovedWithoutReuploadingTheVerifiedFiles()
    {
        using var f = new Fixture { Reuse = true };
        f.Assets.Add(f.Asset(50, f.ZipName, File.ReadAllBytes(f.ZipPath)));
        f.Assets.Add(f.Asset(51, f.ZipName, File.ReadAllBytes(f.ZipPath)));
        f.Assets.Add(f.Asset(52, Path.GetFileName(f.Sidecar), File.ReadAllBytes(f.Sidecar)));
        f.Assets.Add(f.Asset(53, Path.GetFileName(f.SbomPath), File.ReadAllBytes(f.SbomPath)));
        await f.Upload();
        Assert.Equal(3, f.Assets.Count);
        Assert.DoesNotContain(f.Events, e => e.StartsWith("upload:", StringComparison.Ordinal));
        Assert.Equal(50, f.Assets[0]["id"]!.GetValue<long>());
    }

    [Fact]
    public async Task MissingGeneratedNotesRefusesBeforeCredentialsOrRequests()
    {
        using var f = new Fixture();
        File.WriteAllText(f.Notes, "# No generated section\n");
        var options = f.Options with { Token = "", GitExecutable = "must-not-run" };
        Assert
            .Contains("Not verified on a real TIA Portal",
                (await Assert.ThrowsAsync<ReleaseException>(() => ReleasePublisher.UploadDraftAsync(f.Root, f.CandidatePath, options, f.Client))).Message,
                StringComparison.Ordinal);
        Assert.Empty(f.Events);
    }

    [Theory]
    [InlineData("TIA_MCP_Delivery_v4.0.0_20261103")]
    [InlineData("TIA_MCP_v4.0.1_20261103")]
    [InlineData("TIA_MCP_v4.0.0_20261303")]
    public async Task BothCommandsRefuseFinalWithWrongPackageBeforeGitOrGitHub(string package)
    {
        using var f = new Fixture("4.0.0", package);
        Assert.Contains("Invalid final release package name", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Contains("Invalid final release package name", (await Assert.ThrowsAsync<ReleaseException>(f.Upload)).Message, StringComparison.Ordinal);
        Assert.Empty(f.GitCommands);
        Assert.Equal(0, f.Requests);
        Assert.Empty(f.Events);
    }

    [Fact]
    public async Task InvalidVersionIsRejectedByBothCommandsBeforeCandidateLookup()
    {
        using var f = new Fixture();
        var options = f.Options with { Version = "4.0.0-alpha.1" };
        var publish = await Assert.ThrowsAsync<ReleaseException>(() => PublishPrepared.RunAsync(f.Root, options, f.Client, elapsed: () => TimeSpan.Zero));
        var upload = await Assert.ThrowsAsync<ReleaseException>(() => ReleasePublisher.UploadDraftAsync(f.Root, f.CandidatePath, options, f.Client));
        Assert.Contains("-Version must be", publish.Message, StringComparison.Ordinal);
        Assert.Contains("-Version must be", upload.Message, StringComparison.Ordinal);
        Assert.Equal(0, f.Requests);
    }

    [Theory]
    [InlineData(null, "Missing release notes")]
    [InlineData("## English\nEnglish only.", "require ## 中文 followed by ## English")]
    [InlineData("## 中文\n仅中文。", "require ## 中文 followed by ## English")]
    public async Task BothCommandsRequireBilingualLocalFinalNotes(string? notes, string error)
    {
        using var f = new Fixture("4.0.0", "TIA_MCP_v4.0.0_20261103");
        if (notes == null) File.Delete(f.Notes); else File.WriteAllText(f.Notes, notes);
        Assert.Contains(error, (await Assert.ThrowsAsync<ReleaseException>(f.Upload)).Message, StringComparison.Ordinal);
        Assert.Contains(error, (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Empty(f.GitCommands);
        Assert.Equal(0, f.Requests);
    }

    [Theory]
    [InlineData("**本地候选版，2026-12-13，尚未发布。**", "**Released 2026-12-14.**", "still says")]
    [InlineData("**2026-12-14 发布。**", "**Local candidate dated 2026-12-13, not yet released.**", "still says")]
    [InlineData("正式版。", "**Released 2026-12-14.**", "must open ## 中文")]
    [InlineData("**2026-12-14 发布。**", "**Released 2026-12-13.**", "two release dates")]
    public async Task BothCommandsRefuseFinalNotesWithoutTheReleasedStatus(string chinese, string english, string reason)
    {
        using var f = new Fixture("4.5.0", "TIA_MCP_v4.5.0_20261214");
        File.WriteAllText(f.Notes, "# v4.5.0\n## 中文\n" + chinese + "\n## English\n" + english + "\n");
        Assert.Contains(reason, (await Assert.ThrowsAsync<ReleaseException>(f.Upload)).Message, StringComparison.Ordinal);
        Assert.Contains(reason, (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Empty(f.GitCommands);
        Assert.Equal(0, f.Requests);
    }

    // The draft body is what becomes public: corrected local notes do not excuse a draft uploaded before the correction.
    [Theory]
    [InlineData("4.5.0", "正式版。", "本版尚未发布。", "still says")]
    [InlineData("4.5.0", "**2026-11-03 发布。** ", "", "must open ## 中文")]
    [InlineData("4.0.0-beta.3", "**Released 2026-11-03.**", "Pre-release.", "must open ## English")]
    public async Task PublishRefusesADraftBodyWithoutTheReleasedStatus(string version, string text, string replacement, string reason)
    {
        using var f = version == "4.5.0" ? new Fixture(version, "TIA_MCP_v4.5.0_20261214") : new Fixture();
        await f.Upload();
        string body = f.DraftBody!["body"]!.GetValue<string>();
        Assert.Contains(text, body, StringComparison.Ordinal);
        f.DraftBody["body"] = body.Replace(text, replacement, StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(f.GitCommands, command => command.StartsWith("push", StringComparison.Ordinal));
        Assert.False(f.Public);
    }

    [Fact]
    public async Task FinalPublishesAsLatestFromThePreparedDraft()
    {
        using var f = new Fixture("4.0.0", "TIA_MCP_v4.0.0_20261103");
        await f.Upload();
        Assert.True(f.DraftBody!["draft"]!.GetValue<bool>());
        Assert.False(f.DraftBody["prerelease"]!.GetValue<bool>());
        Assert.Equal("false", f.DraftBody["make_latest"]!.GetValue<string>());
        Assert.Equal(new[] { "TIA_MCP_v4.0.0_20261103.zip", "TIA_MCP_v4.0.0_20261103.sha256", "TIA_MCP_v4.0.0_20261103.cdx.json" },
            f.Assets.Select(a => a["name"]!.GetValue<string>()));
        Assert.Equal(0, await f.Publish());
        Assert.Equal("refs/tags/v4.0.0", f.Tag!["ref"]!.GetValue<string>());
        Assert.False(f.Patch!["draft"]!.GetValue<bool>());
        Assert.False(f.Patch["prerelease"]!.GetValue<bool>());
        Assert.Equal("true", f.Patch["make_latest"]!.GetValue<string>());
        Assert.Equal("reachable", f.Events.Last());
        f.Events.Clear();
        Assert.Equal(0, await f.Publish());
        Assert.Equal(new[] { "head", "status", "release", "ref", "reachable" }, f.Events);
    }

    [Fact]
    public async Task ReleaseBranchCandidatePushesItsBranchAndTheDraftTargetsIt()
    {
        using var f = new Fixture("4.4.1", "TIA_MCP_v4.4.1_20261211") { Branch = "release/4.4.1", Published = [Final("v4.4.0")] };
        await f.Upload();
        Assert.Equal("release/4.4.1", f.DraftBody!["target_commitish"]!.GetValue<string>());
        Assert.Equal("false", f.DraftBody["make_latest"]!.GetValue<string>());
        f.Events.Clear();
        Assert.Equal(0, await f.Publish());
        Assert.Equal(new[] { "rev-parse HEAD", "status --porcelain --untracked-files=all", "push origin " + Fixture.Commit + ":refs/heads/release/4.4.1" },
            f.GitCommands);
        Assert.Equal(new[] { "rev-parse HEAD", "branch --show-current", "status --porcelain --untracked-files=all",
            "push origin " + Fixture.Commit + ":refs/heads/release/4.4.1" }, f.AllGitCommands);
        Assert.Equal("refs/tags/v4.4.1", f.Tag!["ref"]!.GetValue<string>());
        Assert.Equal(Fixture.Commit, f.Tag["sha"]!.GetValue<string>());
        Assert.Equal(Fixture.Commit, f.Patch!["target_commitish"]!.GetValue<string>());
        Assert.Equal(new[] { "head", "status", "release", "ref", "list", "push", "tag", "publish", "reachable" }, f.Events);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("master")]
    public async Task MasterAndOlderCandidatesWithoutABranchPushMasterAndNeverListReleases(string? branch)
    {
        using var f = new Fixture("4.0.0", "TIA_MCP_v4.0.0_20261103") { Branch = branch, Published = [Final("v9.0.0")] };
        await f.Upload();
        Assert.Equal("master", f.DraftBody!["target_commitish"]!.GetValue<string>());
        Assert.Equal(0, await f.Publish());
        Assert.Equal("push origin " + Fixture.Commit + ":refs/heads/master", f.GitCommands[^1]);
        Assert.Equal("true", f.Patch!["make_latest"]!.GetValue<string>());
        Assert.DoesNotContain("list", f.Events);
    }

    [Theory]
    [InlineData("4.4.1", "true", new[] { "v4.4.0", "v4.3.2", "v4.5.0-beta.1" })]
    [InlineData("4.4.1", "true", new[] { "v4.4.0", "draft:v4.5.0", "prerelease:v4.5.0" })]
    [InlineData("4.4.1", "false", new[] { "v4.4.0", "v4.5.0" })]
    [InlineData("4.4.1", "false", new[] { "v4.4.1" })]
    [InlineData("4.3.3", "false", new[] { "v4.4.0", "v4.3.2" })]
    public async Task BranchReleaseIsLatestOnlyAboveEveryPublishedFinal(string version, string latest, string[] releases)
    {
        using var f = new Fixture(version, "TIA_MCP_v" + version + "_20261211") { Branch = "release/" + version, Published = releases.Select(Final).ToArray() };
        await f.Upload();
        Assert.Equal(0, await f.Publish());
        Assert.Equal(latest, f.Patch!["make_latest"]!.GetValue<string>());
        Assert.Single(f.Events, e => e == "list");
    }

    [Fact]
    public async Task BranchReleaseListingPagesThroughEveryPublishedRelease()
    {
        using var f = new Fixture("4.4.1", "TIA_MCP_v4.4.1_20261211") { Branch = "release/4.4.1" };
        f.Published = Enumerable.Range(0, 100).Select(n => Final("v3.0." + n)).Append(Final("v4.5.0")).ToArray();
        await f.Upload();
        Assert.Equal(0, await f.Publish());
        Assert.Equal("false", f.Patch!["make_latest"]!.GetValue<string>());
        Assert.Equal(2, f.Events.Count(e => e == "list"));
    }

    [Theory]
    [InlineData("4.4.1", "feature/hotfix")]
    [InlineData("4.4.1", "release/4.4.2")]
    [InlineData("4.0.0-beta.3", "release/4.0.0-beta.3")]
    public async Task CandidateWithAnotherBranchRefusesBeforeGitOrGitHub(string version, string branch)
    {
        using var f = new Fixture(version, version.Contains('-') ? "TIA_MCP_Delivery_v" + version + "_20261103" : "TIA_MCP_v" + version + "_20261211")
            { Branch = branch };
        Assert.Contains("Invalid candidate branch", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message, StringComparison.Ordinal);
        Assert.Contains("Invalid candidate branch", (await Assert.ThrowsAsync<ReleaseException>(f.Upload)).Message, StringComparison.Ordinal);
        Assert.Empty(f.GitCommands);
        Assert.Empty(f.AllGitCommands);
        Assert.Equal(0, f.Requests);
    }

    private static object Final(string release) => new
    {
        tag_name = release.Split(':')[^1], draft = release.StartsWith("draft:", StringComparison.Ordinal),
        prerelease = release.StartsWith("prerelease:", StringComparison.Ordinal) || release.Contains('-')
    };

    [Theory]
    [InlineData(null, "release/4.4.1")]
    [InlineData("master", "")]
    [InlineData("release/4.4.1", "master")]
    [InlineData("release/4.4.1", "release/4.4.2")]
    [InlineData("release/4.4.1", "")]
    public async Task CandidateRequiresTheSameCheckedOutBranchBeforeAnyHttp(string? branch, string current)
    {
        using var f = new Fixture("4.4.1", "TIA_MCP_v4.4.1_20261211") { Branch = branch, Checkout = current };
        var error = await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.Contains("branch", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { "rev-parse HEAD", "branch --show-current" }, f.AllGitCommands);
        Assert.Equal(0, f.Requests);
    }

    [Fact]
    public async Task FailedCheckoutQueryUsesTheRemainingBudgetAndStopsBeforeAnyHttp()
    {
        using var f = new Fixture { Seconds = 37, Fault = "branch" };
        var error = await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.Contains("git branch", error.Message);
        Assert.Equal(new[] { "rev-parse HEAD", "branch --show-current" }, f.AllGitCommands);
        Assert.Equal(263000, f.BranchTimeout);
        Assert.Equal(0, f.Requests);
    }

    [Fact]
    public async Task PatchDraftRetryTargetsTheRecordedBranchAndKeepsTheVerifiedAssets()
    {
        using var f = new Fixture("4.4.1", "TIA_MCP_v4.4.1_20261211") { Branch = "release/4.4.1" };
        f.SaveCandidate(false);
        await f.Upload();
        Assert.Equal("release/4.4.1", f.DraftBody!["target_commitish"]!.GetValue<string>());
        f.Events.Clear();
        f.Reuse = true;
        await f.Upload();
        Assert.Equal(new[] { "POST", "PATCH" }, f.DraftMethods);
        Assert.Equal("release/4.4.1", f.DraftBody!["target_commitish"]!.GetValue<string>());
        Assert.Equal("false", f.DraftBody["make_latest"]!.GetValue<string>());
        Assert.Equal("release/4.4.1", (string?)JsonNode.Parse(File.ReadAllText(f.CandidatePath))!["branch"]);
        Assert.DoesNotContain(f.Events, e => e.StartsWith("upload:", StringComparison.Ordinal));
        Assert.Empty(f.AllGitCommands);
    }

    [Theory]
    [InlineData("list-http", false)]
    [InlineData("list-json", true)]
    [InlineData("list-shape", false)]
    [InlineData("list-item", false)]
    [InlineData("list-tag", false)]
    public async Task UnreadableReleaseListStopsBeforePushAndReportsTheTagState(string fault, bool tagged)
    {
        using var f = new Fixture("4.4.1", "TIA_MCP_v4.4.1_20261211") { Branch = "release/4.4.1", Fault = fault,
            TagCommit = tagged ? Fixture.Commit : null };
        var error = await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.StartsWith((tagged ? PublicationBudget.TagState : "nothing published") + ": ", error.Message);
        Assert.Equal("list", f.Events.Last());
        Assert.DoesNotContain("push", f.Events);
        Assert.Null(f.Tag);
        Assert.Null(f.Patch);
    }

    [Fact]
    public async Task BudgetExpiredDuringTheReleaseListPreventsWrites()
    {
        using var f = new Fixture("4.4.1", "TIA_MCP_v4.4.1_20261211") { Branch = "release/4.4.1", ExpireAt = "list" };
        Assert.Contains("budget", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message);
        Assert.Equal("list", f.Events.Last());
        Assert.DoesNotContain("push", f.Events);
        Assert.Null(f.Tag);
        Assert.Null(f.Patch);
    }

    [Fact]
    public async Task AlreadyPublicPatchOnlyChecksItsTagAndDownload()
    {
        using var f = new Fixture("4.4.1", "TIA_MCP_v4.4.1_20261211") { Branch = "release/4.4.1", Public = true,
            TagCommit = Fixture.Commit, Fault = "list-http" };
        Assert.Equal(0, await f.Publish());
        Assert.Equal(new[] { "head", "status", "release", "ref", "reachable" }, f.Events);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("\"\"")]
    [InlineData("\"release/4.4.0\"")]
    public async Task OnlyMissingBranchMetadataCanDefaultToMaster(string value)
    {
        using var f = new Fixture("4.4.0", "TIA_MCP_v4.4.0_20261211");
        var candidate = JsonNode.Parse(File.ReadAllText(f.CandidatePath))!.AsObject();
        candidate["branch"] = JsonNode.Parse(value);
        File.WriteAllText(f.CandidatePath, candidate.ToJsonString());
        Assert.Contains("Invalid candidate branch", (await Assert.ThrowsAsync<ReleaseException>(f.Publish)).Message);
        Assert.Contains("Invalid candidate branch", (await Assert.ThrowsAsync<ReleaseException>(f.Upload)).Message);
        Assert.Empty(f.AllGitCommands);
        Assert.Equal(0, f.Requests);
    }

    [Fact]
    public async Task FinalWithSingleLanguageDraftRefusesBeforePush()
    {
        using var f = new Fixture("4.0.0", "TIA_MCP_v4.0.0_20261103") { Fault = "old-draft-body" };
        var error = await Assert.ThrowsAsync<ReleaseException>(f.Publish);
        Assert.Contains("require ## 中文 followed by ## English", error.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { "head", "status", "release" }, f.Events);
    }

    [Fact]
    public async Task OnlyExpectedGitCommandsCanStartAndThereIsNoBuildTestOrPackagingProcess()
    {
        using var f = new Fixture();
        Assert.Equal(0, await f.Publish());
        Assert
            .Equal(new[] { "rev-parse HEAD", "status --porcelain --untracked-files=all", "push origin " + Fixture.Commit + ":refs/heads/master" }, f
                .GitCommands);
        Assert.Equal(new[] { "rev-parse HEAD", "branch --show-current", "status --porcelain --untracked-files=all",
            "push origin " + Fixture.Commit + ":refs/heads/master" }, f.AllGitCommands);
        var source = File
            .ReadAllText(Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
                "eng/release/Packaging/PublishPrepared.cs"));
        Assert.Equal(2, source.Split("ProcessRunner.Run", StringSplitOptions.None).Length);
        Assert.Contains("git ??=", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Process.Start(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\"dotnet\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Package-Release", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryOutcomePrintsTotalSeconds(bool fail)
    {
        using var f = new Fixture { Fault = fail ? "head" : "" };
        var saved = Console.Out;
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        try { Console.SetOut(output); if (fail) await Assert.ThrowsAsync<ReleaseException>(f.Publish); else Assert.Equal(0, await f.Publish()); }
        finally { Console.SetOut(saved); }
        Assert.Contains("Total seconds:", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("success", "offline-checks success.", false)]
    [InlineData("failure", "offline-checks failure.", true)]
    [InlineData("in_progress", "offline-checks in_progress.", true)]
    [InlineData("missing", "no workflow run.", true)]
    [InlineData("local-only", "candidate commit is not on the remote yet.", true)]
    [InlineData("commit-unreadable", "status unavailable", true)]
    [InlineData("other-commit", "no matching workflow run.", true)]
    [InlineData("forbidden", "status unavailable", true)]
    [InlineData("malformed", "status unavailable", true)]
    [InlineData("slow", "status unavailable", true)]
    public async Task ReportsLatestCiWithoutBlockingPublication(string ci, string expected, bool warning)
    {
        using var f = new Fixture { CiResult = ci };
        var saved = Console.Out;
        using var output = new StringWriter();
        try { Console.SetOut(output); Assert.Equal(0, await f.Publish()); }
        finally { Console.SetOut(saved); }
        string prefix = (warning ? "WARNING " : "") + "GitHub CI for " + Fixture.Commit;
        Assert.Contains(prefix + ": " + expected, output.ToString());
        Assert.True(f.Public);
        Assert.Equal(new[] { "head", "status" }, f.EventsAtCi);
        Assert.Empty(f.Delays);
        Assert.Single(f.CiRequests);
        Assert.Equal(ci is "missing" or "other-commit" or "local-only" or "commit-unreadable" ? 1 : 0, f.CommitLookups);
        if (ci == "success") Assert.DoesNotContain("WARNING GitHub CI", output.ToString());
        if (ci == "missing") Assert.Contains("offline-checks.yml, validate.yml, vulnerability-scan.yml", output.ToString());
        if (ci == "commit-unreadable") Assert.DoesNotContain("not on the remote", output.ToString());
        if (ci == "slow") Assert.True(f.CiRequests[0].IsCancellationRequested);
    }

    [Fact]
    public async Task ReportsTheLatestAttemptOfEachWorkflowAndNamesMissingPushWorkflows()
    {
        using var f = new Fixture();
        var first = Enumerable.Range(1, 99).Select(number => WorkflowRun("offline-checks", "offline-checks", "failure", number))
            .Append(WorkflowRun("offline-checks", "offline-checks", "success", 99, 2)).ToArray();
        f.CiPages = [first, [WorkflowRun("validate", "validate-bundle", "failure", 10), WorkflowRun("validate", "validate-bundle", "success", 9),
            WorkflowRun("validate", "validate-bundle", "success", 20, sha: new string('b', 40)), WorkflowRun("extra", "Additional checks", "success")]];
        var saved = Console.Out;
        using var output = new StringWriter();
        try { Console.SetOut(output); Assert.Equal(0, await f.Publish()); }
        finally { Console.SetOut(saved); }
        var lines = output.ToString().Split(Environment.NewLine);
        string label = $"GitHub CI for {Fixture.Commit}: ";
        Assert.Contains(label + "offline-checks success.", lines);
        Assert.Contains("WARNING " + label + "validate-bundle failure.", lines);
        Assert.Contains("WARNING " + label + "vulnerability-scan.yml has no workflow run.", lines);
        Assert.Contains(label + "Additional checks success.", lines);
        Assert.Equal(4, lines.Count(line => line.Contains(label, StringComparison.Ordinal)));
        Assert.Equal(2, f.CiRequests.Count);
        Assert.Equal(0, f.CommitLookups);
        Assert.True(f.Public);
    }

    private static object WorkflowRun(string file, string name, string status, int number = 1, int attempt = 1, string sha = Fixture.Commit) =>
        new { name, path = ".github/workflows/" + file + ".yml", head_sha = sha, run_number = number, run_attempt = attempt,
            status = status == "in_progress" ? status : "completed", conclusion = status == "in_progress" ? null : status };

    private sealed class Fixture : HttpMessageHandler
    {
        internal const string Commit = "0123456789abcdef0123456789abcdef01234567";
        internal string Root { get; } = Path
            .Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory), "bin-build/refactor", "publish-prepared-" + Guid.NewGuid()
                .ToString("N"));
        internal string CandidatePath => Path.Combine(Root, "bin-build/prepared", Options.Version, "candidate.json");
        internal string ZipName { get; }
        internal string ZipPath => Path.Combine(Path.GetDirectoryName(CandidatePath)!, ZipName);
        internal string Sidecar => Path.ChangeExtension(ZipPath, ".sha256");
        internal string SbomPath => Path.ChangeExtension(ZipPath, ".cdx.json");
        internal string Notes => Path.Combine(Root, PrereleaseNotes.NotesPath(Options.Version));
        internal PublishOptions Options { get; }
        internal int Requests { get; private set; }
        internal HttpClient Client { get; }
        internal List<string> Events { get; } = [];
        internal List<string> GitCommands { get; } = [];
        internal List<TimeSpan> Delays { get; } = [];
        internal List<JsonObject> Assets { get; } = [];
        internal JsonObject? Tag { get; private set; }
        internal JsonObject? Patch { get; private set; }
        internal JsonObject? DraftBody { get; private set; }
        internal string Fault { get; set; } = "";
        internal string CiResult { get; set; } = "success";
        internal object[][]? CiPages { get; set; }
        internal int CommitLookups { get; private set; }
        internal List<CancellationToken> CiRequests { get; } = [];
        internal string[] EventsAtCi { get; private set; } = [];
        internal string ExpireAt { get; set; } = "";
        internal string? TagCommit { get; set; }
        internal bool Annotated { get; set; }
        internal bool Public { get; set; }
        internal bool Reuse { get; set; }
        internal int FlipFailures { get; set; }
        internal int DownloadFailures { get; set; }
        internal int UploadFailures { get; set; }
        internal double Seconds { get; set; }
        internal double FirstFlipSeconds { get; set; }
        internal string? Branch { get => branch; set { branch = value; SaveCandidate(true); } }
        internal object[]? Published { get; set; }
        private string? branch;
        internal string? Checkout { get; init; }
        internal int BranchTimeout { get; private set; }
        internal List<string> AllGitCommands { get; } = [];
        internal List<string> DraftMethods { get; } = [];
        private bool uploading;

        internal Fixture(string version = "4.0.0-beta.3", string package = "TIA_MCP_Delivery_v4.0.0-beta.3_20261103")
        {
            Options = new(version, "fake-token", "acme/project", "https://fixture.invalid", false, false, RetryDelaySeconds: 0);
            ZipName = package + ".zip";
            Directory.CreateDirectory(Path.GetDirectoryName(CandidatePath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(Notes)!);
            File.WriteAllText(Notes, !version.Contains('-') ? "# v" + version + "\n## 中文\n**2026-11-03 发布。** 正式版。\n"
                    + "## English\n**Released 2026-11-03.** Final release.\n"
                : "# Release\n## 中文\n**2026-11-03 发布。**\n\n" + PrereleaseNotes.Begin + "\n" + PrereleaseNotes.ChineseHeading
                + "\n1. 未验收。\n" + PrereleaseNotes.End + "\n## English\n**Released 2026-11-03.** [Checklist](../guides/check.md)\n\n"
                + PrereleaseNotes.Begin + "\n" + PrereleaseNotes.Heading + "\n\n1. Not run.\n" + PrereleaseNotes.End + "\n");
            File.WriteAllBytes(ZipPath, [0x50, 0x4b, 5, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
            File.WriteAllText(Sidecar, Hash(File.ReadAllBytes(ZipPath)) + "  " + ZipName + "\n");
            File.WriteAllText(SbomPath, "{\"bomFormat\":\"CycloneDX\"}\n");
            SaveCandidate(true);
            Client = new HttpClient(this);
        }

        internal void SaveCandidate(bool draft)
        {
            var candidate = JsonSerializer.SerializeToNode(new
            {
                version = Options.Version, commit = Commit, zip = ZipName, zipSha256 = Hash(File.ReadAllBytes(ZipPath)), zipSize = new FileInfo(ZipPath).Length,
                    fileCount = 123, sbomSha256 = Hash(File.ReadAllBytes(SbomPath)),
                vulnerabilityScan = new { status = "passed", utc = "2026-12-14T10:00:00Z", source = "https://api.nuget.org/v3/index.json",
                    critical = 0, high = 1, moderate = 2, low = 0 },
                suites = new { unit = new { passed = 10, skipped = 0 } }, checks = new[] { "preflight" }, finishedUtc = "2026-11-03T00:00:00Z",
                draftReleaseId = draft ? 42 : (int?)null, draftAssetId = draft ? 50 : (int?)null
            })!.AsObject();
            // Records written before release branches have no branch field at all.
            if (branch != null) candidate["branch"] = branch;
            File.WriteAllText(CandidatePath, candidate.ToJsonString());
        }
        internal Task<int> Publish() => PublishPrepared
            .RunAsync(Root, Options, Client, GitWithBranches, () => TimeSpan.FromSeconds(ExpireAt == "start" ? 301 : Seconds), Delay);
        internal Task Upload() => ReleasePublisher.UploadDraftAsync(Root, CandidatePath, Options, Client);
        private Task Delay(TimeSpan delay, CancellationToken token) {
            token.ThrowIfCancellationRequested(); Delays.Add(delay); Seconds += delay.TotalSeconds; return Task.CompletedTask; }
        private CommandResult GitWithBranches(string[] args, int timeout)
        {
            Assert.True(timeout is > 0 and <= 300000);
            AllGitCommands.Add(string.Join(" ", args));
            if (args[0] == "branch")
            {
                Assert.Equal(new[] { "branch", "--show-current" }, args);
                Assert.Equal("rev-parse HEAD", AllGitCommands[^2]);
                BranchTimeout = timeout;
                return new(Fault == "branch" ? 1 : 0, Checkout ?? Branch ?? "master", "");
            }
            if (args[0] == "push" && Branch is not (null or "master"))
            {
                Assert.Equal(new[] { "push", "origin", Commit + ":refs/heads/" + Branch }, args);
                GitCommands.Add(string.Join(" ", args));
                Record("push");
                return new(Fault == "push" ? 1 : 0, "", "");
            }
            return Git(args, timeout);
        }
        private CommandResult Git(string[] args, int timeout)
        {
            Assert.True(timeout is > 0 and <= 300000); GitCommands.Add(string.Join(" ", args));
            if (args[0] == "rev-parse") { Record("head"); return new(0, Fault == "head" ? "wrong" : Commit, ""); }
            if (args[0] == "status") { Record("status"); return new(0, Fault == "dirty" ? " M file" : "", ""); }
            Assert.Equal(new[] { "push", "origin", Commit + ":refs/heads/master" }, args); Record("push");
            return new(Fault == "push" ? 1 : 0, "", "");
        }
        private void Record(string action) { Events.Add(action); if (ExpireAt == action) Seconds = 301; }
        internal JsonObject Asset(long id, string name, byte[] bytes) => new()
        {
            ["id"] = id, ["name"] = name, ["state"] = "uploaded", ["size"] = bytes.LongLength, ["digest"] = "sha256:" + Hash(bytes),
            ["browser_download_url"] = "https://fixture.invalid/download/untagged-" + name
        };
        private void EnsureAssets()
        {
            if (Assets.Count != 0 || uploading) return;
            Assets.Add(Asset(50, ZipName, File.ReadAllBytes(ZipPath))); Assets.Add(Asset(51, Path.GetFileName(Sidecar), File.ReadAllBytes(Sidecar)));
            if (Fault != "sbom-missing") Assets.Add(Asset(52, Path.GetFileName(SbomPath), File.ReadAllBytes(SbomPath)));
            if (Fault == "sbom") Assets[2]["digest"] = "sha256:bad";
            if (Fault == "size") Assets[0]["size"] = 999;
            if (Fault == "digest") Assets[0]["digest"] = "sha256:bad";
            if (Fault == "sidecar") Assets[1]["digest"] = "sha256:bad";
            if (Fault == "duplicate") Assets.Add((JsonObject)Assets[0].DeepClone());
            if (Fault == "asset-id") Assets[0]["id"] = 99;
            if (Fault == "state") Assets[0]["state"] = "starter";
        }
        private object Release()
        {
            var assets = Assets.Select(a => (JsonObject)a.DeepClone()).ToArray();
            if (Public) foreach (var a in assets) a["browser_download_url"] = "https://fixture.invalid/download/published-" + a["name"]!.GetValue<string>();
            var body = Fault == "old-draft-body" ? "Single-language notes" : (string?)DraftBody?["body"] ?? File.ReadAllText(Notes);
            return new { id = 42, tag_name = "v" + Options.Version, draft = !Public,
                prerelease = (bool?)(Patch ?? DraftBody)?["prerelease"] ?? Options.Version.Contains('-'),
                upload_url = "https://fixture.invalid/upload{?name,label}", body, assets };
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            var path = request.RequestUri!.AbsolutePath; var method = request.Method.Method;
            if (path == "/repos/acme/project/actions/runs")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("fixture.invalid", request.RequestUri.Host);
                int page = CiPages == null ? 1 : CiRequests.Count + 1;
                Assert.Equal("?head_sha=" + Commit + "&per_page=100&page=" + page, request.RequestUri.Query);
                EventsAtCi = Events.ToArray();
                CiRequests.Add(token);
                if (CiResult == "slow") await Task.Delay(Timeout.InfiniteTimeSpan, token);
                if (CiResult == "forbidden") return Reply(new { }, HttpStatusCode.Forbidden);
                if (CiResult == "malformed") return Reply(new { workflow_runs = "unexpected" });
                if (CiPages != null) return Reply(new { workflow_runs = CiPages[page - 1] });
                string sha = CiResult == "other-commit" ? new string('a', 40) : Commit;
                object[] runs = CiResult is "missing" or "local-only" or "commit-unreadable" ? [] :
                    [WorkflowRun("offline-checks", "offline-checks", CiResult, sha: sha), WorkflowRun("validate", "validate-bundle", "success", sha: sha),
                    WorkflowRun("vulnerability-scan", "vulnerability-scan", "success", sha: sha)];
                return Reply(new { workflow_runs = runs });
            }
            if (path == "/repos/acme/project/git/commits/" + Commit)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("fixture.invalid", request.RequestUri.Host);
                CommitLookups++;
                return Reply(new { sha = Commit }, CiResult switch
                {
                    "local-only" => HttpStatusCode.NotFound, "commit-unreadable" => HttpStatusCode.Forbidden, _ => HttpStatusCode.OK
                });
            }
            if (path.StartsWith("/download/untagged-", StringComparison.Ordinal)) { Record("dead-draft-url"); return Reply(new { }, HttpStatusCode.NotFound); }
            if (path == "/download/published-" + ZipName) {
                Record("reachable"); Assert.True(token.CanBeCanceled);
                return Reply(new { }, DownloadFailures-- > 0 ? HttpStatusCode.NotFound : HttpStatusCode.OK);
            }
            if (path.Contains("/git/ref/tags/", StringComparison.Ordinal)) {
                Record("ref"); return TagCommit == null ? Reply(new { }, HttpStatusCode.NotFound)
                    : Reply(new { @object = new { type = Annotated ? "tag" : "commit", sha = Annotated ? "annotated-object" : TagCommit } });
            }
            if (path.EndsWith("/git/tags/annotated-object", StringComparison.Ordinal)) return Reply(new { @object = new { type = "commit", sha = TagCommit } });
            if (path.EndsWith("/git/refs", StringComparison.Ordinal))
            {
                Record("tag"); Tag = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!.AsObject();
                if (Fault == "tag-fail") return Reply(new { }, HttpStatusCode.ServiceUnavailable);
                TagCommit = Commit;
                if (Fault == "lost-tag") throw new HttpRequestException("lost tag response");
                return Reply(new { });
            }
            if (method == "DELETE") {
                var id = long.Parse(path.Split('/')[^1], System.Globalization.CultureInfo.InvariantCulture); Assets
                    .RemoveAll(a => a["id"]!.GetValue<long>() == id); return Reply(new { });
            }
            if (path == "/upload")
            {
                var name = Uri.UnescapeDataString(request.RequestUri.Query["?name=".Length..]); Record("upload:" + name);
                if (UploadFailures-- > 0) return Reply(new { }, HttpStatusCode.ServiceUnavailable);
                var asset = Asset(100 + Assets.Count, name, await request.Content!.ReadAsByteArrayAsync(token)); Assets.Add(asset); return Reply(asset);
            }
            if (path.Contains("/releases/assets/", StringComparison.Ordinal))
                return Reply(Assets.Single(a => a["id"]!.GetValue<long>().ToString(System.Globalization.CultureInfo.InvariantCulture) == path.Split('/')[^1]));
            if (path.EndsWith("/assets", StringComparison.Ordinal)) { EnsureAssets(); return Reply(Assets); }
            if (path.EndsWith("/releases", StringComparison.Ordinal) && method == "GET")
            {
                if (Events.LastOrDefault() is "ref" or "list") return ReleaseListPage(request.RequestUri.Query);
                uploading = true; return Reply(Reuse ? new[] { Release() } : []);
            }
            if (method is "POST" or "PATCH")
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!.AsObject();
                if (body["draft"]!.GetValue<bool>()) { DraftMethods.Add(method); DraftBody = body; }
                else
                {
                    Patch = body; Record("publish"); if (FirstFlipSeconds > 0) Seconds = FirstFlipSeconds;
                    if (FlipFailures-- > 0) return Reply(new { }, HttpStatusCode.ServiceUnavailable);
                    Public = true;
                    if (Fault == "lost-flip") throw new HttpRequestException("lost flip response");
                }
                return Reply(Release());
            }
            Record("release"); if (Fault == "404") return Reply(new { }, HttpStatusCode.NotFound);
            EnsureAssets(); return Reply(Release());
        }
        private HttpResponseMessage ReleaseListPage(string query)
        {
            Record("list");
            int page = int.Parse(query.Split("page=")[^1], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal("?per_page=100&page=" + page, query);
            return Fault switch
            {
                "list-http" => Reply(new { }, HttpStatusCode.ServiceUnavailable),
                "list-json" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") },
                "list-shape" => Reply(new { }),
                "list-item" => Reply(new[] { new { tag_name = "v4.4.0" } }),
                "list-tag" => Reply(new[] { Final("invalid") }),
                _ => Reply((Published ?? []).Skip((page - 1) * 100).Take(100).ToArray())
            };
        }
        private static HttpResponseMessage Reply(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
        internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        protected override void Dispose(bool disposing) { if (disposing) Directory.Delete(Root, true); base.Dispose(disposing); }
    }
}
