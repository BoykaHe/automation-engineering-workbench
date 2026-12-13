using System.Collections.Concurrent;

namespace TiaMcp.ReleaseTool;

// What check-loosening knows beyond the changed files: the rule set, full-tree test indexes at the merge base and at HEAD,
// and the suite registries of both sides.
internal sealed class LooseningContext
{
    private static readonly string[] StandardTestAttributes = ["Fact", "Theory", "TestMethod"];
    internal static readonly LooseningContext Legacy = new(LooseningRules.Legacy, TestIndex.Empty, TestIndex.Empty, null, null);
    private static readonly ConcurrentDictionary<string, TestIndex> Revisions = new(StringComparer.Ordinal);

    internal LooseningRules Rules { get; }
    internal TestIndex Base { get; }
    internal TestIndex Head { get; }
    internal SuiteRegistry? BaseSuites { get; }
    internal SuiteRegistry? HeadSuites { get; }
    internal HashSet<string> TestAttributes { get; }
    // Project files and transitive imports of the registered test projects on either side.
    internal HashSet<string> TestScope { get; } = new(StringComparer.Ordinal);
    // Merge-base analyzer configuration and MSBuild settings (analyzer-coverage rule).
    internal AnalyzerBase BaseAnalyzer { get; private set; } = AnalyzerBase.Empty;

    internal LooseningContext(LooseningRules rules, TestIndex basis, TestIndex head, SuiteRegistry? baseSuites, SuiteRegistry? headSuites)
    {
        (Rules, Base, Head, BaseSuites, HeadSuites) = (rules, basis, head, baseSuites, headSuites);
        TestAttributes = new(StandardTestAttributes, StringComparer.Ordinal);
        if (!Has(LooseningRules.Discoverability)) return;
        // Attribute classes deriving, transitively and by name, from FactAttribute or TheoryAttribute.
        var types = basis.Types.Concat(head.Types).ToArray();
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var type in types.Where(type => type.Bases.Select(AttributeName).Any(name => name is "Fact" or "Theory" || TestAttributes.Contains(name))))
                changed |= TestAttributes.Add(AttributeName(type.Name));
        }
    }

    internal static string AttributeName(string name) => name.EndsWith("Attribute", StringComparison.Ordinal) && name.Length > 9 ? name[..^9] : name;

    internal bool Has(LooseningRules rule) => (Rules & rule) == rule;

    // Helper calls count as assertions only inside test sources: tests/**, check scripts and check programs.
    internal TestIndex? Helpers(bool before, string path) => Has(LooseningRules.AssertionHelpers) &&
        (path.StartsWith("tests/", StringComparison.Ordinal) || CheckLoosening.CheckScript(path) || TestIndex.CheckProgram(path))
        ? before ? Base : Head : null;

    // Unit-test entry: the changed files stand for the whole tree on each side.
    internal static LooseningContext ForChanges(IEnumerable<CheckChange> changes, SuiteRegistry? baseSuites = null, SuiteRegistry? headSuites = null,
        LooseningRules rules = LooseningRules.All)
    {
        var rows = changes.ToArray();
        return new(rules, TestIndex.FromTexts(rows.Where(row => row.Before != null).Select(row => (row.OldPath, row.Before!))),
            TestIndex.FromTexts(rows.Where(row => row.After != null).Select(row => (row.Path, row.After!))), baseSuites, headSuites)
        {
            BaseAnalyzer = AnalyzerBase.From(rows.Where(row => row.Before != null && AnalyzerBase.Relevant(row.OldPath))
                .Select(row => (row.OldPath, row.Before!)))
        };
    }

    // head == null reads HEAD from the working tree (tracked and untracked, not ignored).
    internal static LooseningContext Load(string root, string git, string basis, string? head, LooseningRules rules = LooseningRules.All)
    {
        var baseRead = ReviewChangeSet.AtRevision(root, basis, git);
        var headRead = head == null ? ReviewTestSources.WorkingTree(root) : ReviewChangeSet.AtRevision(root, head, git);
        var context = new LooseningContext(rules, AtRevision(root, git, basis), head == null ? WorkingTree(root, git) : AtRevision(root, git, head),
            SuiteRegistry.Load(root, baseRead), SuiteRegistry.Load(root, headRead));
        if (context.Has(LooseningRules.AnalyzerCoverage)) context.BaseAnalyzer = Analyzer(root, git, basis);
        ReviewTestSources.Projects(root, baseRead, files: context.TestScope);
        ReviewTestSources.Projects(root, headRead, files: context.TestScope);
        return context;
    }

    private static TestIndex AtRevision(string root, string git, string revision)
    {
        var commit = ReviewChangeSet.Git(git, ["rev-parse", "--verify", revision + "^{commit}"], root);
        ProcessRunner.RequireSuccess(commit, "Test index revision: " + revision);
        return Revisions.GetOrAdd(commit.StandardOutput.Trim(), sha =>
        {
            var sources = TestIndex.Sources(ReviewTestSources.Create(root, ReviewChangeSet.AtRevision(root, sha, git)));
            var listing = ReviewChangeSet.Git(git, ["ls-tree", "-r", "-z", sha], root);
            ProcessRunner.RequireSuccess(listing, "Test index listing: " + sha);
            var blobs = listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(entry => (Header: entry[..entry.IndexOf('\t')].Split(' '), Path: entry[(entry.IndexOf('\t') + 1)..]))
                .Where(entry => entry.Header[1] == "blob" && sources(entry.Path)).Select(entry => (entry.Path, Blob: entry.Header[2])).ToArray();
            var texts = Blobs(root, git, blobs.Select(blob => blob.Blob).Distinct().ToArray());
            return TestIndex.FromTexts(blobs.Select(blob => (blob.Path, texts[blob.Blob])));
        });
    }

    private static AnalyzerBase Analyzer(string root, string git, string revision)
    {
        var listing = ReviewChangeSet.Git(git, ["ls-tree", "-r", "-z", revision], root);
        ProcessRunner.RequireSuccess(listing, "Analyzer configuration listing: " + revision);
        var files = listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => (Header: entry[..entry.IndexOf('\t')].Split(' '), Path: entry[(entry.IndexOf('\t') + 1)..]))
            .Where(entry => entry.Header[1] == "blob" && AnalyzerBase.Relevant(entry.Path) &&
                !entry.Path.Split('/').Any(TiaMcp.BuildCommon.ProjectOutputs.IsOutputFolder))
            .Select(entry => (entry.Path, Blob: entry.Header[2])).ToArray();
        var texts = Blobs(root, git, files.Select(file => file.Blob).Distinct().ToArray());
        return AnalyzerBase.From(files.Select(file => (file.Path, texts[file.Blob])));
    }

    private static TestIndex WorkingTree(string root, string git)
    {
        var sources = TestIndex.Sources(ReviewTestSources.Create(root));
        var listing = ReviewChangeSet.Git(git, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], root);
        ProcessRunner.RequireSuccess(listing, "Test index listing");
        return TestIndex.FromTexts(listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)
            .Where(path => sources(path) && File.Exists(Path.Combine(root, path)))
            .Select(path => (path, File.ReadAllText(Path.Combine(root, path)))).ToArray());
    }

    private static readonly ConcurrentDictionary<string, string> BlobCache = new(StringComparer.Ordinal);

    // Reads blobs through one git cat-file --batch process.
    private static Dictionary<string, string> Blobs(string root, string git, string[] ids)
    {
        var missing = ids.Where(id => !BlobCache.ContainsKey(id)).ToArray();
        if (missing.Length != 0)
        {
            var start = new System.Diagnostics.ProcessStartInfo(git)
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("cat-file");
            start.ArgumentList.Add("--batch");
            using var process = System.Diagnostics.Process.Start(start) ?? throw new ReleaseException("Could not start git");
            var writer = Task.Run(() =>
            {
                foreach (string id in missing) process.StandardInput.Write(id + "\n");
                process.StandardInput.Close();
            });
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.BaseStream;
            foreach (string id in missing)
            {
                string header = ReadLine(output);
                var parts = header.Split(' ');
                if (parts.Length != 3 || parts[1] != "blob") throw new ReleaseException("git cat-file failed for " + id + ": " + header);
                var buffer = new byte[int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture)];
                output.ReadExactly(buffer);
                output.ReadByte();
                BlobCache[id] = System.Text.Encoding.UTF8.GetString(buffer).TrimStart('﻿');
            }
            writer.GetAwaiter().GetResult();
            process.WaitForExit();
            _ = error.GetAwaiter().GetResult();
        }
        return ids.ToDictionary(id => id, id => BlobCache[id], StringComparer.Ordinal);
    }

    private static string ReadLine(Stream stream)
    {
        var bytes = new List<byte>();
        for (int value = stream.ReadByte(); value is not (-1 or '\n'); value = stream.ReadByte()) bytes.Add((byte)value);
        return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
    }
}
