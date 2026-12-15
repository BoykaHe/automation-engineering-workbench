using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TiaMcp.ReleaseTool;

// usage-stats: a maintainer snapshot of GitHub's repository statistics. Traffic is kept by GitHub for 14 days only and release
// download counts are cumulative, so each run appends today's numbers to CSV files under bin-build/usage-stats (never cleaned).
// Maintainer tooling: it reads through the authenticated `gh` CLI, sends nothing, and ships nothing.
internal static class UsageStats
{
    internal const string DefaultRepository = "asckye/automation-engineering-workbench";
    internal const string ReleasesFile = "releases.csv", RepoFile = "repo.csv", TrafficFile = "traffic.csv",
        ReferrersFile = "referrers.csv", PathsFile = "paths.csv";

    internal sealed record ReleaseRow(string Tag, long ZipDownloads);
    internal sealed record RepoRow(long Stars, long Forks, long Watchers, long OpenIssues, long TotalDownloads);
    internal sealed record TrafficDay(string Day, long Views, long ViewUniques, long Clones, long CloneUniques);
    internal sealed record Referrer(string Name, long Count, long Uniques);
    internal sealed record PopularPath(string Path, string Title, long Count, long Uniques);
    internal sealed record Snapshot(string Date, IReadOnlyList<ReleaseRow> Releases, RepoRow Repo, IReadOnlyList<TrafficDay> Traffic,
        long ViewCount, long ViewUniques, long CloneCount, long CloneUniques, IReadOnlyList<Referrer> Referrers, IReadOnlyList<PopularPath> Paths);

    internal static int Run(string root, Options options)
    {
        var repository = options.Get("Repository", DefaultRepository);
        var output = Path.GetFullPath(options.Get("Output") ?? Path.Combine(root, "bin-build", "usage-stats"));
        return Run(repository, output, DateTime.UtcNow, args => ProcessRunner.Run("gh", args, root), Console.Out);
    }

    // Every gh call happens before the first write, so a missing or unauthenticated gh leaves the output folder untouched.
    internal static int Run(string repository, string output, DateTime nowUtc, Func<string[], CommandResult> gh, TextWriter console)
    {
        var snapshot = Collect(repository, nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), gh);
        var previous = Store(output, snapshot, out var changes);
        Summarize(snapshot, previous, changes, output, console);
        return 0;
    }

    internal static Snapshot Collect(string repository, string date, Func<string[], CommandResult> gh)
    {
        string Api(string path, params string[] extra)
        {
            CommandResult result;
            try { result = gh(["api", .. extra, $"repos/{repository}{path}"]); }
            catch (ReleaseException error)
            { throw new ReleaseException("usage-stats needs the GitHub CLI (gh) on PATH, signed in with push access (gh auth login): " + error.Message); }
            if (result.ExitCode != 0)
                throw new ReleaseException($"gh api repos/{repository}{path} failed (exit {result.ExitCode}); check gh auth status and push access: "
                    + result.StandardError.Trim());
            return result.StandardOutput;
        }
        var repo = Api("");
        var releases = Api("/releases?per_page=100", "--paginate", "--slurp");
        var views = Api("/traffic/views");
        var clones = Api("/traffic/clones");
        var referrers = Api("/traffic/popular/referrers");
        var paths = Api("/traffic/popular/paths");
        return Parse(date, repo, releases, views, clones, referrers, paths);
    }

    // Pure parsing of the five API answers; `releases` is the --slurp form (an array of pages) or a plain array of releases.
    internal static Snapshot Parse(string date, string repoJson, string releasesJson, string viewsJson, string clonesJson,
        string referrersJson, string pathsJson)
    {
        using var repo = JsonDocument.Parse(repoJson);
        using var releases = JsonDocument.Parse(releasesJson);
        using var views = JsonDocument.Parse(viewsJson);
        using var clones = JsonDocument.Parse(clonesJson);
        using var referrers = JsonDocument.Parse(referrersJson);
        using var paths = JsonDocument.Parse(pathsJson);

        var rows = new List<ReleaseRow>();
        long total = 0;
        foreach (var release in Flatten(releases.RootElement))
        {
            if (Bool(release, "draft")) continue;
            long zips = 0;
            if (release.TryGetProperty("assets", out var assets))
                foreach (var asset in assets.EnumerateArray())
                {
                    var count = Number(asset, "download_count");
                    total += count;
                    if (Text(asset, "name").EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) zips += count;
                }
            rows.Add(new(Text(release, "tag_name"), zips));
        }

        var byDay = new SortedDictionary<string, long[]>(StringComparer.Ordinal);
        void Days(JsonElement root, string array, int offset)
        {
            if (!root.TryGetProperty(array, out var list)) return;
            foreach (var item in list.EnumerateArray())
            {
                var day = Text(item, "timestamp");
                if (day.Length >= 10) day = day[..10];
                if (!byDay.TryGetValue(day, out var slot)) byDay[day] = slot = [0, 0, 0, 0];
                slot[offset] = Number(item, "count");
                slot[offset + 1] = Number(item, "uniques");
            }
        }
        Days(views.RootElement, "views", 0);
        Days(clones.RootElement, "clones", 2);

        return new(date, rows,
            new(Number(repo.RootElement, "stargazers_count"), Number(repo.RootElement, "forks_count"),
                Number(repo.RootElement, "subscribers_count"), Number(repo.RootElement, "open_issues_count"), total),
            [.. byDay.Select(p => new TrafficDay(p.Key, p.Value[0], p.Value[1], p.Value[2], p.Value[3]))],
            Number(views.RootElement, "count"), Number(views.RootElement, "uniques"),
            Number(clones.RootElement, "count"), Number(clones.RootElement, "uniques"),
            [.. referrers.RootElement.EnumerateArray().Select(r => new Referrer(Text(r, "referrer"), Number(r, "count"), Number(r, "uniques")))],
            [.. paths.RootElement.EnumerateArray().Select(p => new PopularPath(Text(p, "path"), Text(p, "title"), Number(p, "count"), Number(p, "uniques")))]);
    }

    // Merges today's per-day arrays into the stored ones by day: stored days GitHub no longer reports stay, reported days win.
    internal static List<TrafficDay> MergeTraffic(IEnumerable<TrafficDay> stored, IEnumerable<TrafficDay> fresh)
    {
        var merged = stored.ToDictionary(d => d.Day, StringComparer.Ordinal);
        foreach (var day in fresh) merged[day.Day] = day;
        return [.. merged.Values.OrderBy(d => d.Day, StringComparer.Ordinal)];
    }

    // Rows of other dates stay, rows of this date are replaced: running twice on one day never duplicates.
    internal static List<string[]> ReplaceDate(IEnumerable<string[]> stored, string date, IEnumerable<string[]> fresh) =>
        [.. stored.Where(row => row.Length == 0 || row[0] != date), .. fresh];

    // Writes the five files and returns the previous snapshot day (null on the first run) with the rows needed for the comparison.
    private static string? Store(string output, Snapshot snapshot, out (List<string[]> Releases, List<string[]> Repo) previousRows)
    {
        var date = snapshot.Date;
        var releases = ReplaceDate(ReadRows(Path.Combine(output, ReleasesFile)), date,
            snapshot.Releases.Select(r => new[] { date, r.Tag, Num(r.ZipDownloads) }));
        var repo = ReplaceDate(ReadRows(Path.Combine(output, RepoFile)), date,
            [[date, Num(snapshot.Repo.Stars), Num(snapshot.Repo.Forks), Num(snapshot.Repo.Watchers), Num(snapshot.Repo.OpenIssues),
                Num(snapshot.Repo.TotalDownloads)]]);
        var traffic = MergeTraffic(ReadRows(Path.Combine(output, TrafficFile)).Where(r => r.Length >= 5)
            .Select(r => new TrafficDay(r[0], Long(r[1]), Long(r[2]), Long(r[3]), Long(r[4]))), snapshot.Traffic);
        var referrers = ReplaceDate(ReadRows(Path.Combine(output, ReferrersFile)), date,
            snapshot.Referrers.Select(r => new[] { date, r.Name, Num(r.Count), Num(r.Uniques) }));
        var paths = ReplaceDate(ReadRows(Path.Combine(output, PathsFile)), date,
            snapshot.Paths.Select(p => new[] { date, p.Path, p.Title, Num(p.Count), Num(p.Uniques) }));

        var previousDate = repo.Select(r => r[0]).Where(d => string.CompareOrdinal(d, date) < 0).OrderBy(d => d, StringComparer.Ordinal).LastOrDefault();
        previousRows = (releases.Where(r => r[0] == previousDate).ToList(), repo.Where(r => r[0] == previousDate).ToList());

        Directory.CreateDirectory(output);
        WriteAll([
            (Path.Combine(output, ReleasesFile), "date,tag,zipDownloads", releases),
            (Path.Combine(output, RepoFile), "date,stars,forks,watchers,openIssues,totalDownloads", repo),
            (Path.Combine(output, TrafficFile), "day,views,viewUniques,clones,cloneUniques",
                traffic.Select(d => new[] { d.Day, Num(d.Views), Num(d.ViewUniques), Num(d.Clones), Num(d.CloneUniques) }).ToList()),
            (Path.Combine(output, ReferrersFile), "date,referrer,count,uniques", referrers),
            (Path.Combine(output, PathsFile), "date,path,title,count,uniques", paths)]);
        return previousDate;
    }

    private static void Summarize(Snapshot s, string? previousDate, (List<string[]> Releases, List<string[]> Repo) previous, string output, TextWriter console)
    {
        console.WriteLine($"usage-stats {s.Date}: {output}");
        console.WriteLine($"Stars {s.Repo.Stars}, forks {s.Repo.Forks}, watchers {s.Repo.Watchers}, open issues {s.Repo.OpenIssues}, "
            + $"release downloads {s.Repo.TotalDownloads} (all assets)");
        if (previousDate == null) console.WriteLine("No earlier snapshot; changes appear from the next run.");
        else
        {
            var old = previous.Repo.FirstOrDefault();
            if (old is { Length: >= 6 })
                console.WriteLine($"Since {previousDate}: stars {Signed(s.Repo.Stars - Long(old[1]))}, forks {Signed(s.Repo.Forks - Long(old[2]))}, "
                    + $"downloads {Signed(s.Repo.TotalDownloads - Long(old[5]))}");
            var before = previous.Releases.Where(r => r.Length >= 3).ToDictionary(r => r[1], r => Long(r[2]), StringComparer.Ordinal);
            console.WriteLine("Zip downloads per release (change since " + previousDate + "):");
            foreach (var release in s.Releases)
                console.WriteLine($"  {release.Tag,-14} {release.ZipDownloads,6} ({(before.TryGetValue(release.Tag, out var was) ? Signed(release.ZipDownloads - was) : "new")})");
        }
        console.WriteLine($"Last 14 days: views {s.ViewCount} ({s.ViewUniques} unique), clones {s.CloneCount} ({s.CloneUniques} unique)");
        console.WriteLine("Top referrers: " + (s.Referrers.Count == 0 ? "none" : string.Join(", ", s.Referrers.Take(3).Select(r => $"{r.Name} {r.Count}"))));
        console.WriteLine("Top paths: " + (s.Paths.Count == 0 ? "none" : string.Join(", ", s.Paths.Take(3).Select(p => $"{p.Path} {p.Count}"))));
    }

    private static IEnumerable<JsonElement> Flatten(JsonElement root)
    {
        foreach (var item in root.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Array) foreach (var inner in item.EnumerateArray()) yield return inner;
            else yield return item;
    }

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Bool(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string Num(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static long Long(string text) => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static string Signed(long delta) => (delta >= 0 ? "+" : "") + delta.ToString(CultureInfo.InvariantCulture);

    // CSV: UTF-8 without BOM, LF, fields quoted only when they hold a comma, quote or line break.
    internal static string Field(string value) => value.IndexOfAny([',', '"', '\n', '\r']) < 0
        ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    internal static List<string[]> ReadRows(string path)
    {
        var rows = new List<string[]>();
        if (!File.Exists(path)) return rows;
        var text = File.ReadAllText(path, new UTF8Encoding(false));
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, any = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') { quoted = true; any = true; }
            else if (c == ',') { fields.Add(field.ToString()); field.Clear(); any = true; }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (any || field.Length > 0) { fields.Add(field.ToString()); rows.Add([.. fields]); }
                fields.Clear(); field.Clear(); any = false;
            }
            else { field.Append(c); any = true; }
        }
        if (any || field.Length > 0) { fields.Add(field.ToString()); rows.Add([.. fields]); }
        if (rows.Count > 0) rows.RemoveAt(0); // header
        return rows;
    }

    // Each file is written to a sibling temporary file first and moved over the target, so a failed run leaves no half-written CSV.
    private static void WriteAll(IEnumerable<(string Path, string Header, List<string[]> Rows)> files)
    {
        var staged = new List<(string Temporary, string Target)>();
        try
        {
            foreach (var (path, header, rows) in files)
            {
                var builder = new StringBuilder(header).Append('\n');
                foreach (var row in rows) builder.Append(string.Join(',', row.Select(Field))).Append('\n');
                var temporary = path + "." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".tmp";
                File.WriteAllText(temporary, builder.ToString(), new UTF8Encoding(false));
                staged.Add((temporary, path));
            }
            foreach (var (temporary, target) in staged) File.Move(temporary, target, overwrite: true);
            staged.Clear();
        }
        finally { foreach (var (temporary, _) in staged) File.Delete(temporary); }
    }
}
