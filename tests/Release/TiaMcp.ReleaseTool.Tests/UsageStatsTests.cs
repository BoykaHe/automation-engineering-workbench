using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class UsageStatsTests
{
    private const string Repo = """{"stargazers_count":12,"forks_count":3,"subscribers_count":2,"open_issues_count":5}""";
    private const string Referrers = """[{"referrer":"github.com","count":129,"uniques":72}]""";
    private const string Paths = """[{"path":"/a/b","title":"Over, \"view\"","count":8,"uniques":4}]""";

    private static string Releases(int zip = 9) => $$"""
        [[{"tag_name":"v2","draft":false,"assets":[{"name":"p.zip","download_count":{{zip}}},{"name":"p.sha256","download_count":5}]}],
         [{"tag_name":"v1","assets":[{"name":"a.zip","download_count":4},{"name":"b.ZIP","download_count":1},{"name":"a.txt","download_count":100}]},
          {"tag_name":"v3-draft","draft":true,"assets":[{"name":"d.zip","download_count":50}]}]]
        """;

    private static string Series(string array, params (string Day, int Count, int Uniques)[] days) =>
        "{\"count\":9,\"uniques\":4,\"" + array + "\":[" + string.Join(",", days.Select(d =>
            $"{{\"timestamp\":\"{d.Day}T00:00:00Z\",\"count\":{d.Count},\"uniques\":{d.Uniques}}}")) + "]}";

    private static Func<string[], CommandResult> Gh(int zip = 9, int viewCount = 1) => args =>
    {
        var path = args[^1];
        return new(0, path switch
        {
            var p when p.EndsWith("/releases?per_page=100") => Releases(zip),
            var p when p.EndsWith("/traffic/views") => Series("views", ("2026-12-13", viewCount, 1), ("2026-12-14", 2, 2)),
            var p when p.EndsWith("/traffic/clones") => Series("clones", ("2026-12-13", 7, 3), ("2026-12-14", 8, 4)),
            var p when p.EndsWith("/referrers") => Referrers,
            var p when p.EndsWith("/paths") => Paths,
            _ => Repo,
        }, "");
    };

    [Fact]
    public void ReleaseTotalsSumOnlyZipAssetsAndSkipDrafts()
    {
        var snapshot = UsageStats.Parse("2026-12-14", Repo, Releases(), Series("views"), Series("clones"), Referrers, Paths);
        Assert.Equal([new("v2", 9), new("v1", 5)], snapshot.Releases);
        Assert.Equal(9 + 5 + 4 + 1 + 100, snapshot.Repo.TotalDownloads);
        Assert.Equal(new UsageStats.RepoRow(12, 3, 2, 5, snapshot.Repo.TotalDownloads), snapshot.Repo);
    }

    [Fact]
    public void TrafficMergeKeepsOldDaysAndUpdatesOverlappingDays()
    {
        UsageStats.TrafficDay[] stored = [new("2026-11-01", 1, 1, 2, 2), new("2026-12-13", 3, 3, 4, 4)];
        UsageStats.TrafficDay[] fresh = [new("2026-12-13", 30, 10, 40, 20), new("2026-12-14", 5, 5, 6, 6)];
        Assert.Equal([stored[0], fresh[0], fresh[1]], UsageStats.MergeTraffic(stored, fresh));
    }

    [Fact]
    public void RepeatedRunOnTheSameDayReplacesThatDaysRows()
    {
        using var folder = new TempFolder();
        Assert.Equal(0, UsageStats.Run("o/r", folder.Path, new(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc), Gh(zip: 7), new StringWriter()));
        Assert.Equal(0, UsageStats.Run("o/r", folder.Path, new(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc), Gh(zip: 9), new StringWriter()));
        var summary = new StringWriter();
        Assert.Equal(0, UsageStats.Run("o/r", folder.Path, new(2026, 12, 14, 20, 0, 0, DateTimeKind.Utc), Gh(zip: 11, viewCount: 6), summary));

        var repo = File.ReadAllLines(Path.Combine(folder.Path, UsageStats.RepoFile));
        Assert.Equal(["date,stars,forks,watchers,openIssues,totalDownloads", "2026-12-13,12,3,2,5,117", "2026-12-14,12,3,2,5,121"], repo);
        var releases = File.ReadAllLines(Path.Combine(folder.Path, UsageStats.ReleasesFile));
        Assert.Contains("2026-12-13,v2,7", releases);
        Assert.Contains("2026-12-14,v2,11", releases);
        Assert.DoesNotContain("2026-12-14,v2,9", releases);
        Assert.Equal(1, File.ReadAllLines(Path.Combine(folder.Path, UsageStats.TrafficFile)).Count(l => l.StartsWith("2026-12-13,")));
        Assert.Contains("2026-12-13,6,1,7,3", File.ReadAllLines(Path.Combine(folder.Path, UsageStats.TrafficFile)));
        Assert.Contains("\"Over, \"\"view\"\"\"", File.ReadAllText(Path.Combine(folder.Path, UsageStats.PathsFile)));
        Assert.Equal(1, File.ReadAllLines(Path.Combine(folder.Path, UsageStats.PathsFile)).Count(l => l.StartsWith("2026-12-14,")));
        Assert.DoesNotContain('\r', File.ReadAllText(Path.Combine(folder.Path, UsageStats.RepoFile)));
        Assert.Contains("v2", summary.ToString());
        Assert.Contains("+4", summary.ToString());
        Assert.Empty(Directory.GetFiles(folder.Path, "*.tmp"));
    }

    [Fact]
    public void MissingOrUnauthenticatedGhFailsClearlyAndWritesNothing()
    {
        using var folder = new TempFolder();
        var output = Path.Combine(folder.Path, "out");
        var missing = Assert.Throws<ReleaseException>(() => UsageStats.Run("o/r", output, DateTime.UtcNow,
            _ => throw new ReleaseException("Could not start gh: not found"), new StringWriter()));
        Assert.Contains("GitHub CLI", missing.Message);
        var unauthenticated = Assert.Throws<ReleaseException>(() => UsageStats.Run("o/r", output, DateTime.UtcNow,
            args => args[^1].EndsWith("/traffic/clones") ? new(1, "", "HTTP 403") : Gh()(args), new StringWriter()));
        Assert.Contains("403", unauthenticated.Message);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void CommandIsRegisteredAndKeptByCleanLocal()
    {
        Assert.Contains("usage-stats", CommandLine.Commands);
        Assert.Contains("usage-stats", CleanLocal.KeptPaths);
        Assert.True(CleanLocal.Kept(Path.Combine("x", "bin-build"), Path.Combine("x", "bin-build", "usage-stats", "repo.csv")));
    }

    private static readonly DateTime Day14 = new(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void DuplicateStoredDaysAndTagsDoNotThrowAndTheLastRowWins()
    {
        Assert.Equal([new("2026-12-13", 3, 3, 4, 4)], UsageStats.MergeTraffic(
            [new("2026-12-13", 1, 1, 1, 1), new("2026-12-13", 3, 3, 4, 4)], []));
        using var folder = new TempFolder();
        File.WriteAllText(Path.Combine(folder.Path, UsageStats.RepoFile),
            "date,stars,forks,watchers,openIssues,totalDownloads\n2026-12-13,1,1,1,1,1\n2026-12-13,10,3,2,5,100\n");
        File.WriteAllText(Path.Combine(folder.Path, UsageStats.ReleasesFile), "date,tag,zipDownloads\n2026-12-13,v2,1\n2026-12-13,v2,3\n");
        var summary = new StringWriter();
        Assert.Equal(0, UsageStats.Run("o/r", folder.Path, Day14, Gh(zip: 9), summary));
        Assert.Contains("stars +2", summary.ToString());
        Assert.Contains("(+6)", summary.ToString());
        Assert.DoesNotContain("Warning", summary.ToString());
    }

    [Fact]
    public void MalformedStoredRowsAreKeptUnchangedAndReported()
    {
        using var folder = new TempFolder();
        var traffic = Path.Combine(folder.Path, UsageStats.TrafficFile);
        File.WriteAllText(traffic, "day,views,viewUniques,clones,cloneUniques\n2026-11-01,1,1,2,2\n2026-11-02,5\n2026-11-03,x,1,1,1\n");
        File.WriteAllText(Path.Combine(folder.Path, UsageStats.RepoFile),
            "date,stars,forks,watchers,openIssues,totalDownloads\n2026-12-14,abc,1,1,1,1\n2026-12-13,10,3,2,5,100\n");
        var summary = new StringWriter();
        Assert.Equal(0, UsageStats.Run("o/r", folder.Path, Day14, Gh(), summary));
        var lines = File.ReadAllLines(traffic);
        Assert.Contains("2026-11-01,1,1,2,2", lines);
        Assert.Contains("2026-11-02,5", lines);
        Assert.Contains("2026-11-03,x,1,1,1", lines);
        Assert.Contains("2026-12-14,abc,1,1,1,1", File.ReadAllLines(Path.Combine(folder.Path, UsageStats.RepoFile)));
        Assert.Contains("Warning: 3 malformed row(s)", summary.ToString());
    }

    [Theory]
    [InlineData("owner/name", true)]
    [InlineData("a.b-c_d/e.f", true)]
    [InlineData("../name", false)]
    [InlineData("owner/..", false)]
    [InlineData("owner", false)]
    [InlineData("owner/name/extra", false)]
    [InlineData("owner/na me", false)]
    [InlineData("owner/name?x=1", false)]
    public void RepositoryNameIsValidated(string repository, bool accepted)
    {
        if (accepted) UsageStats.RequireRepository(repository);
        else Assert.Contains("-Repository", Assert.Throws<ReleaseException>(() => UsageStats.RequireRepository(repository)).Message);
    }

    [Fact]
    public void ShapeErrorsNameTheEndpointAndOldGhIsExplained()
    {
        var shape = Assert.Throws<ReleaseException>(() => UsageStats.Parse("2026-12-14", Repo, Releases(), "[]", Series("clones"), Referrers, "{\"a\":1}"));
        Assert.Contains("traffic/views", shape.Message);
        Assert.Contains("traffic/popular/paths", Assert.Throws<ReleaseException>(() => UsageStats.Parse(
            "2026-12-14", Repo, Releases(), Series("views"), Series("clones"), Referrers, "{\"a\":1}")).Message);
        Assert.Contains("repository", Assert.Throws<ReleaseException>(() => UsageStats.Parse(
            "2026-12-14", "not json", Releases(), Series("views"), Series("clones"), Referrers, Paths)).Message);
        var old = Assert.Throws<ReleaseException>(() => UsageStats.Collect("o/r", "2026-12-14",
            args => args.Contains("--slurp") ? new(1, "", "unknown flag: --slurp") : Gh()(args)));
        Assert.Contains("gh 2.48 or later is required", old.Message);
    }

    [Fact]
    public void TextStartingLikeAFormulaIsPrefixedButNumbersAreNot()
    {
        using var folder = new TempFolder();
        var gh = Gh();
        CommandResult Answer(string[] args) => args[^1].EndsWith("/referrers")
            ? new(0, """[{"referrer":"=HYPERLINK(1)","count":-5,"uniques":2},{"referrer":"-x","count":1,"uniques":1}]""", "") : gh(args);
        Assert.Equal(0, UsageStats.Run("o/r", folder.Path, Day14, Answer, new StringWriter()));
        var rows = File.ReadAllLines(Path.Combine(folder.Path, UsageStats.ReferrersFile));
        Assert.Contains("2026-12-14,'=HYPERLINK(1),-5,2", rows);
        Assert.Contains("2026-12-14,'-x,1,1", rows);
    }

    [Fact]
    public void OldTemporaryFilesAreRemovedAndFreshOnesStay()
    {
        using var folder = new TempFolder();
        var old = Path.Combine(folder.Path, "repo.csv.1.tmp");
        var fresh = Path.Combine(folder.Path, "repo.csv.2.tmp");
        File.WriteAllText(old, "x");
        File.WriteAllText(fresh, "x");
        File.SetLastWriteTimeUtc(old, Day14.AddHours(-2));
        File.SetLastWriteTimeUtc(fresh, Day14.AddMinutes(-10));
        Assert.Equal(0, UsageStats.Run("o/r", folder.Path, Day14, Gh(), new StringWriter()));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    private sealed class TempFolder : IDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "usage-stats-" + Guid.NewGuid().ToString("N"));
        public TempFolder() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
