using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Logic.Documentation
{
    // Why indexComplete is false (closed set; empty when the index is complete).
    public static class HelpIndexReason
    {
        public const string TimeBudget = "time-budget";
        public const string IndexSizeLimit = "index-size-limit";
        public const string IndexPageLimit = "index-page-limit";
        // A help zip or index segment is locked, denied or damaged, or one segment could not be written while others were; a later
        // call reads or rebuilds it.
        public const string FileUnavailable = "file-unavailable";
        public const string Busy = "busy";
        // The cache folder cannot be written or is refused, so no progress is kept.
        public const string CacheUnavailable = "cache-unavailable";

        public static bool Retryable(string reason) => reason is TimeBudget or FileUnavailable or Busy;
    }

    public sealed class OfflineHelpBuildResult
    {
        public bool HelpAvailable { get; internal set; }
        public string Reason { get; internal set; } = string.Empty;
        public string Culture { get; internal set; } = string.Empty;
        public bool IndexComplete => HelpAvailable && IncompleteReason.Length == 0;
        // A HelpIndexReason; empty when the index is complete.
        public string IncompleteReason { get; internal set; } = string.Empty;
        public int ZipsTotal { get; internal set; }
        public int ZipsIndexed { get; internal set; }
        public int ZipsRead { get; internal set; }
        public int Pages { get; internal set; }
        public long IndexBytes { get; internal set; }
        public long IndexBytesLimit { get; internal set; }
        public int PagesLimit { get; internal set; }
        // Segment files opened and hit pages read by the last search.
        public int SegmentsOpened { get; internal set; }
        public int PagesLoaded { get; internal set; }
        public IReadOnlyList<string> InstalledCultures { get; internal set; } = Array.Empty<string>();
        public List<string> Warnings { get; } = new List<string>();
    }

    // A refused cache or index location (UNC, network drive, link or reparse point). Only this, or a refused install/help location,
    // disables the help; every other problem skips an entry or a zip with a warning.
    internal sealed class HelpLocationException : Exception
    {
        internal HelpLocationException(string message) : base(message) { }
    }

    // Offline index of the TIA Portal help installed as <installRoot>\Help\<culture>\*.zip (layout verified on V20 and V21).
    // Each topic zip holds <packageId>/<pageId>.htm XHTML pages and a "Toc\Default.xml" table of contents whose nodes carry title,
    // parentid and tocorder; a package's top-level nodes point to a parent in another zip. The index lives in
    // <dataRoot>/cache/help/<release>/<culture>/<install root key>/ as one self-contained segment file per zip (HelpSegmentFile) plus a
    // manifest (zip path + size + last write time, the segment name, and the zip's top-level Toc nodes for chapter paths across zips).
    // Builds index missing zips within a wall-time budget per call and resume on the next call; searches stream the segments
    // one at a time. Read-only towards the installation; no background thread, no cache, no network. Every zip is read under hard caps
    // (zip size, entry count, bytes actually decompressed per entry and per zip, compression ratio of the bytes actually read, pages,
    // index size, regex time per page).
    public sealed partial class OfflineHelpIndex
    {
        public const int FormatVersion = 4;
        public const string LayoutNotRecognised = "help layout not recognised";
        public const string InstallationNotFound = "TIA Portal installation not found";
        internal const string ManifestName = "manifest.json";
        private const int MaximumWarnings = 50;
        internal static readonly Regex CulturePattern = new Regex("^[a-z]{2,3}-[A-Z]{2}$", RegexOptions.CultureInvariant);
        private static readonly ConcurrentDictionary<string, object> BuildGates = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly string? installRoot;
        private readonly OfflineDocumentationLimits limits;

        public string ReleaseKey { get; }
        public string Culture { get; }
        public string CacheDirectory { get; }

        public OfflineHelpIndex(string? installRoot, string releaseKey, string culture, string dataRoot, OfflineDocumentationLimits? limits = null)
        {
            if (culture == null || !CulturePattern.IsMatch(culture)) throw new ArgumentException("Use a culture such as en-US or zh-CN.", nameof(culture));
            ReleaseKey = TiaMcp.Versioning.TiaVersionCatalog.Get(releaseKey).Key;
            Culture = culture;
            this.installRoot = installRoot;
            this.limits = limits ?? new OfflineDocumentationLimits();
            string data = LocalPathGuard.RequireLocal(dataRoot, nameof(dataRoot));
            CacheDirectory = Path.Combine(data, "cache", "help", ReleaseKey, Culture, RootKey(installRoot));
        }

        // Culture folders under <installRoot>\Help that hold at least one zip; empty when the layout is not the verified one.
        // Linked (reparse point) culture folders are not listed.
        public static IReadOnlyList<string> InstalledCultures(string installRoot)
        {
            string help = Path.Combine(LocalPathGuard.RequireLocal(installRoot, nameof(installRoot)), "Help");
            if (!Directory.Exists(help)) return Array.Empty<string>();
            var cultures = new List<string>();
            foreach (var folder in new DirectoryInfo(help).EnumerateDirectories())
            {
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0 || !CulturePattern.IsMatch(folder.Name)) continue;
                if (folder.EnumerateFiles("*.zip").Any()) cultures.Add(folder.Name);
            }
            cultures.Sort(StringComparer.Ordinal);
            return cultures;
        }

        public OfflineHelpBuildResult Build(CancellationToken cancellation = default)
        {
            var result = new OfflineHelpBuildResult {
                Culture = Culture, IndexBytesLimit = limits.MaximumIndexBytes, PagesLimit = limits.MaximumPages };
            string? directory = HelpDirectory(result);
            if (directory == null) return result;
            result.HelpAvailable = true;
            lock (BuildGates.GetOrAdd(CacheDirectory, _ => new object()))
            {
                try
                {
                    // The reason if the next step throws; replaced by the outcome below.
                    result.IncompleteReason = HelpIndexReason.FileUnavailable;
                    var zips = Zips(directory, result);
                    result.IncompleteReason = HelpIndexReason.CacheUnavailable;
                    result.ZipsTotal = zips.Count;
                    Guard(CacheDirectory);
                    Directory.CreateDirectory(CacheDirectory);
                    Guard(CacheDirectory);
                    using var processLock = TryLock(result);
                    bool owner = processLock != null, saved = true;
                    string unfinished;
                    var entries = LoadManifest(directory, result, owner);
                    entries.RemoveAll(e => !zips.Any(z => Same(e, z)) || !SegmentPresent(e));
                    if (owner)
                    {
                        DeleteUnreferenced(entries);
                        try { unfinished = Extend(entries, zips, result, cancellation); }
                        finally { saved = SaveManifest(directory, entries, result); }
                    }
                    else
                    {
                        // Waiting for the other process does not help an index that is already at its cap.
                        unfinished = zips.Any(z => Pending(entries, z)) ? string.Empty : Cap(entries, zips);
                        if (unfinished.Length == 0) unfinished = HelpIndexReason.Busy;
                    }
                    // A zip that the cap kept out entirely is in the manifest only with the room it needs.
                    var keptOut = entries.Where(e => e.CutBytes != 0 && e.Segment.Length == 0).ToList();
                    result.ZipsIndexed = entries.Count - keptOut.Count;
                    result.Pages = entries.Sum(e => e.Pages);
                    result.IndexBytes = entries.Sum(e => e.Bytes);
                    // Without a saved manifest nothing indexed now is kept, so that reason comes before all others.
                    result.IncompleteReason = saved ? unfinished : HelpIndexReason.CacheUnavailable;
                    if (unfinished == HelpIndexReason.IndexPageLimit) result.Warnings.Add("Help index page cap " + limits.MaximumPages + " reached.");
                    if (unfinished == HelpIndexReason.IndexSizeLimit)
                        result.Warnings.Add("Help index size cap of " + limits.MaximumIndexBytes + " bytes reached.");
                    foreach (var entry in entries.Except(keptOut)) result.Warnings.AddRange(entry.Skipped);
                }
                catch (HelpLocationException ex)
                {
                    result.HelpAvailable = false;
                    result.Reason = "Help index location refused: " + ex.Message;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
                {
                    result.Warnings.Add("The help index could not be updated now (" + ex.GetType().Name + "): " + ex.Message);
                }
            }
            if (result.Warnings.Count > MaximumWarnings)
            {
                int more = result.Warnings.Count - MaximumWarnings;
                result.Warnings.RemoveRange(MaximumWarnings, more);
                result.Warnings.Add("… and " + more + " more help index warnings.");
            }
            return result;
        }

        // Cross-process guard for the cache folder; null when another process holds it (that call then only reads the index).
        private FileStream? TryLock(OfflineHelpBuildResult result)
        {
            try { return new FileStream(Path.Combine(CacheDirectory, "build.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex)
            {
                result.Warnings.Add("The help index is in use by another process; partial results are returned (" + ex.GetType().Name + ").");
                return null;
            }
        }

        // Ranked hits. Each segment is opened once to read the postings of the query terms (binary search in its term table); pages are
        // then scored with document frequencies over all segments, and only the top `limit` pages are read for title, text and chapter
        // path. A damaged segment is deleted, its zip is reindexed on a later call, and a warning is returned; an unreadable segment is
        // skipped with a warning. A search opens every segment once (about 2,000 small files on a full V21 install); that cost is
        // accepted in exchange for a small, stateless index.
        internal List<DocumentationHit> Search(IReadOnlyList<string> terms, int limit, int excerptLength, OfflineHelpBuildResult result,
            CancellationToken cancellation = default)
        {
            var hits = new List<DocumentationHit>();
            if (!result.HelpAvailable || terms.Count == 0) return hits;
            string? directory = HelpDirectory(new OfflineHelpBuildResult());
            if (directory == null) return hits;
            lock (BuildGates.GetOrAdd(CacheDirectory, _ => new object()))
            {
                try
                {
                    if (!Directory.Exists(CacheDirectory)) return hits;
                    using var processLock = TryLock(new OfflineHelpBuildResult());
                    var entries = LoadManifest(directory, new OfflineHelpBuildResult(), processLock != null)
                        .Where(e => e.Segment.Length != 0 && SegmentPresent(e)).ToList();
                    var found = terms.Select(_ => new List<(int Entry, Posting Posting)>()).ToList();
                    var failed = new Failures();
                    for (int e = 0; e < entries.Count; e++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        result.SegmentsOpened++;
                        int current = e;
                        Segment(entries[e], failed, result, segment => {
                            for (int t = 0; t < terms.Count; t++)
                                if (segment.Find(terms[t]) is { } range)
                                    foreach (var posting in segment.Postings(range.Start, range.Count)) found[t].Add((current, posting));
                        });
                    }
                    var skip = new HashSet<int>(failed.All.Select(d => entries.IndexOf(d)));
                    int total = entries.Where((_, i) => !skip.Contains(i)).Sum(e => e.Pages);
                    var nodes = new Nodes(this, entries, failed, result);
                    foreach (var (entry, page, score, best) in Rank(terms, found, total, skip, limit))
                        Segment(entries[entry], failed, result, segment => {
                            var hit = segment.ReadPage(page);
                            result.PagesLoaded++;
                            hits.Add(new DocumentationHit {
                                Source = "tiaHelp", Title = hit.Title, ChapterPath = nodes.Chapter(hit.TocId, segment), File = entries[entry].Name,
                                PageId = hit.PageId, Score = Math.Round(score, 3), Excerpt = DocumentationRanking.Excerpt(hit.Text, best, excerptLength) });
                        });
                    // A segment that could not be read is work for the next call, also when the index is otherwise at a cap.
                    if (failed.All.Count != 0 && !HelpIndexReason.Retryable(result.IncompleteReason)
                        && result.IncompleteReason != HelpIndexReason.CacheUnavailable) result.IncompleteReason = HelpIndexReason.FileUnavailable;
                    if (failed.Damaged.Count != 0) Drop(directory, failed.Damaged, processLock != null, result);
                }
                catch (HelpLocationException ex) { Unreadable(ex); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Unreadable(ex); }
            }
            return hits;

            void Unreadable(Exception ex)
            {
                // An unusable cache found by the build stays the reason: another call meets it again.
                if (result.IncompleteReason != HelpIndexReason.CacheUnavailable)
                    result.IncompleteReason = ex is HelpLocationException ? HelpIndexReason.CacheUnavailable : HelpIndexReason.FileUnavailable;
                result.Warnings.Add("The help index could not be read now (" + ex.GetType().Name + "): " + ex.Message);
            }
        }

        private sealed class Failures
        {
            internal List<ManifestEntry> All { get; } = new List<ManifestEntry>();
            internal List<ManifestEntry> Damaged { get; } = new List<ManifestEntry>();
        }

        // Opens one segment for an action. A damaged segment is recorded for removal, an unreadable one (locked, denied) only skipped;
        // either is skipped for the rest of the search with one warning.
        private void Segment(ManifestEntry entry, Failures failed, OfflineHelpBuildResult result, Action<HelpSegmentFile> action)
        {
            if (failed.All.Contains(entry)) return;
            try
            {
                using var segment = HelpSegmentFile.Open(Path.Combine(CacheDirectory, entry.Segment));
                action(segment);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException or FileNotFoundException)
            {
                failed.All.Add(entry);
                failed.Damaged.Add(entry);
                result.Warnings.Add("Index segment for " + entry.Name + " was damaged and is rebuilt on the next search (" + ex.Message + ")");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.All.Add(entry);
                result.Warnings.Add("Index segment for " + entry.Name + " could not be read now and was skipped (" + ex.GetType().Name + ").");
            }
        }

        // Removes damaged segments and their manifest entries (only with the cache lock); the zips are indexed again by the next build.
        private void Drop(string directory, List<ManifestEntry> damaged, bool owner, OfflineHelpBuildResult result)
        {
            if (!owner) return;
            var entries = LoadManifest(directory, result, true);
            entries.RemoveAll(m => damaged.Any(d => d.Segment == m.Segment));
            foreach (var entry in damaged) TryDelete(Path.Combine(CacheDirectory, entry.Segment));
            SaveManifest(directory, entries, result);
        }

        // BM25-like scores (idf from the document frequency over all segments, saturated term frequency, title bonus, squared share of
        // query terms found); the best `limit` pages, each with the highest-idf term it contains for its excerpt.
        private static List<(int Entry, int Page, double Score, string Best)> Rank(IReadOnlyList<string> terms,
            List<List<(int Entry, Posting Posting)>> found, int total, ISet<int> skip, int limit)
        {
            var pages = new Dictionary<long, (double Score, int Matched, double BestIdf, string? Best)>();
            for (int t = 0; t < terms.Count; t++)
            {
                var live = found[t].Where(f => !skip.Contains(f.Entry)).ToList();
                double idf = Math.Log(1 + (total - live.Count + 0.5) / (live.Count + 0.5));
                foreach (var (entry, posting) in live)
                {
                    long key = ((long)entry << 32) | (uint)posting.Page;
                    pages.TryGetValue(key, out var page);
                    page.Score += idf * (posting.Frequency / (posting.Frequency + 1.2) + (posting.InTitle ? 1.5 : 0));
                    page.Matched++;
                    if (page.Best == null || posting.Frequency > 0 && idf > page.BestIdf)
                    {
                        page.BestIdf = posting.Frequency > 0 ? idf : -1;
                        page.Best = terms[t];
                    }
                    pages[key] = page;
                }
            }
            return pages.Select(p => (Entry: (int)(p.Key >> 32), Page: (int)(p.Key & 0xFFFFFFFF),
                    Score: p.Value.Score * Math.Pow((double)p.Value.Matched / terms.Count, 2), Best: p.Value.Best ?? string.Empty))
                .OrderByDescending(p => p.Score).ThenBy(p => p.Entry).ThenBy(p => p.Page).Take(limit).ToList();
        }

        // Toc node lookup for chapter paths during one search: the hit's segment, then the manifest's top-level nodes, then the other
        // live segments by binary search (the segment of the last remote find first), memoised per id. At most `limit` hits × 32 levels.
        private sealed class Nodes
        {
            private readonly OfflineHelpIndex index;
            private readonly List<ManifestEntry> entries;
            private readonly Failures failed;
            private readonly OfflineHelpBuildResult result;
            private readonly Dictionary<string, TocNode> tops = new Dictionary<string, TocNode>(StringComparer.Ordinal);
            private readonly Dictionary<string, TocNode?> remote = new Dictionary<string, TocNode?>(StringComparer.Ordinal);
            private int last;

            internal Nodes(OfflineHelpIndex index, List<ManifestEntry> entries, Failures failed, OfflineHelpBuildResult result)
            {
                this.index = index; this.entries = entries; this.failed = failed; this.result = result;
                foreach (var node in entries.SelectMany(e => e.Tops)) if (!tops.ContainsKey(node.Id)) tops.Add(node.Id, node);
            }

            // Ancestor titles of a Toc node, outermost first.
            internal IReadOnlyList<string> Chapter(string tocId, HelpSegmentFile segment)
            {
                var path = new List<string>();
                if (tocId.Length == 0) return path;
                var seen = new HashSet<string>(StringComparer.Ordinal) { tocId };
                string parent = Find(tocId, segment)?.ParentId ?? string.Empty;
                while (path.Count < 32 && parent.Length != 0 && seen.Add(parent) && Find(parent, segment) is { } up)
                {
                    if (up.Title.Length != 0) path.Insert(0, up.Title);
                    parent = up.ParentId;
                }
                return path;
            }

            private TocNode? Find(string id, HelpSegmentFile segment)
            {
                if (segment.FindNode(id) is { } local) return local;
                if (tops.TryGetValue(id, out var top)) return top;
                if (remote.TryGetValue(id, out var known)) return known;
                TocNode? node = null;
                foreach (int i in new[] { last }.Concat(Enumerable.Range(0, entries.Count)).Where(i => i < entries.Count).Distinct())
                {
                    index.Segment(entries[i], failed, result, other => node = other.FindNode(id));
                    if (node != null) { last = i; break; }
                }
                remote[id] = node;
                return node;
            }
        }

        private string? HelpDirectory(OfflineHelpBuildResult result)
        {
            if (string.IsNullOrWhiteSpace(installRoot)) { result.Reason = InstallationNotFound; return null; }
            string install, help, culture;
            try
            {
                install = LocalPathGuard.RequireLocal(installRoot!, nameof(installRoot));
                help = Path.Combine(install, "Help");
                culture = Path.Combine(help, Culture);
                LocalPathGuard.Safe(culture);
                if (!Directory.Exists(help)) { result.Reason = LayoutNotRecognised; return null; }
                if (Directory.Exists(culture) && Directory.EnumerateFiles(culture, "*.zip").Any()) return culture;
                result.InstalledCultures = InstalledCultures(install);
            }
            catch (ArgumentException ex) { result.Reason = "Help location refused: " + ex.Message; return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Reason = "Help location unreadable: " + ex.Message;
                return null;
            }
            result.Reason = result.InstalledCultures.Count == 0 ? LayoutNotRecognised
                : "help culture " + Culture + " not installed; installed: " + string.Join(", ", result.InstalledCultures);
            return null;
        }

        private static void Guard(string path)
        {
            try { LocalPathGuard.Safe(path); }
            catch (ArgumentException ex) { throw new HelpLocationException(ex.Message); }
        }

        private List<ZipFile> Zips(string directory, OfflineHelpBuildResult result)
        {
            var zips = new List<ZipFile>();
            foreach (string path in Directory.EnumerateFiles(directory, "*.zip", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) { result.Warnings.Add("Skipped linked help file " + info.Name + "."); continue; }
                if (zips.Count == limits.MaximumZips)
                {
                    result.Warnings.Add("Only the first " + limits.MaximumZips + " help zips are indexed.");
                    break;
                }
                zips.Add(new ZipFile(info.FullName, info.Name, info.Length, info.LastWriteTimeUtc.Ticks));
            }
            return zips;
        }

        private bool SegmentPresent(ManifestEntry entry)
        {
            if (entry.Segment.Length == 0) return true;
            var file = new FileInfo(Path.Combine(CacheDirectory, entry.Segment));
            return file.Exists && file.Length == entry.Bytes;
        }

        private void DeleteUnreferenced(List<ManifestEntry> entries)
        {
            var referenced = new HashSet<string>(entries.Select(e => e.Segment), StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(CacheDirectory).ToArray())
            {
                string name = Path.GetFileName(file);
                if ((name.EndsWith(".seg", StringComparison.Ordinal) || name.EndsWith(".tmp", StringComparison.Ordinal)) && !referenced.Contains(name))
                    TryDelete(file);
            }
        }

        private enum ZipOutcome { Done, OutOfTime, ZipUnavailable, SegmentNotWritten }

        internal sealed class ZipBudget
        {
            internal long Remaining;
            internal bool Exhausted => Remaining <= 0;
        }

        private sealed class ZipFile
        {
            internal ZipFile(string path, string name, long size, long modified) { Path = path; Name = name; Size = size; Modified = modified; }
            internal string Path { get; }
            internal string Name { get; }
            internal long Size { get; }
            internal long Modified { get; }
        }

        private sealed class ManifestEntry
        {
            internal string Path = string.Empty;
            internal string Name = string.Empty;
            internal long Size;
            internal long Modified;
            internal string Segment = string.Empty;
            internal int Pages;
            internal long Bytes;
            internal List<string> Skipped = new List<string>();
            // Not 0 when a cap cut this zip off: the size its segment needs to take in at least one more page.
            internal long CutBytes;
            // Toc nodes whose parent is outside this zip (the package's top level), for chapter paths across zips.
            internal List<TocNode> Tops = new List<TocNode>();
        }

        internal sealed class TocNode
        {
            internal string Id = string.Empty;
            internal string ParentId = string.Empty;
            internal string Title = string.Empty;
        }
    }
}
