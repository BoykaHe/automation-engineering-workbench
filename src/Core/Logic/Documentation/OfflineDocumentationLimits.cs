using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace TiaMcp.Logic.Documentation
{
    // Hard caps for the offline help and manuals index (4.5 batch 2, Q13). Checked against the V21 listing: 2008 topic zips, about
    // 1.45 GB compressed, largest zip about 29 MiB; V20 has 2549 zips. Tests lower the numbers to exercise each cap.
    public sealed class OfflineDocumentationLimits
    {
        // Index size cap in MiB for one release, culture and installation. 256 held 551 of 889 zips of a V21.1 installation (40 % of the
        // compressed help); all of it needs about 650 to 720. Only the disk holds the index: a build keeps one zip in memory.
        public const string IndexMegabytesVariable = "TIA_MCP_HELP_INDEX_MB";
        public const int DefaultIndexMegabytes = 1024;
        public const int LowestIndexMegabytes = 64;
        public const int HighestIndexMegabytes = 2048;

        public int MaximumZips { get; set; } = 5000;
        public long MaximumZipBytes { get; set; } = 64L * 1024 * 1024;
        public long MaximumEntryBytes { get; set; } = 4L * 1024 * 1024;
        public int MaximumCompressionRatio { get; set; } = 100;
        public int MaximumPages { get; set; } = 300_000;
        public long MaximumIndexBytes { get; set; } = DefaultIndexMegabytes * 1024L * 1024;
        // Set when IndexMegabytesVariable holds an unusable value; returned with every help search.
        public string? ConfigurationWarning { get; private set; }
        public int MaximumEntriesPerZip { get; set; } = 20_000;
        // Bytes actually decompressed from one zip (all pages and the table of contents together).
        public long MaximumZipDecompressedBytes { get; set; } = 256L * 1024 * 1024;
        // Wall-time budget of one build call, checked before every zip and every page. A zip that started the call and alone uses
        // the whole budget is recorded as skipped.
        public TimeSpan BuildBudget { get; set; } = TimeSpan.FromSeconds(20);
        // Time shared by all regexes applied to one page.
        public TimeSpan PageRegexBudget { get; set; } = TimeSpan.FromMilliseconds(250);
        // Body text kept per page for excerpts; every word of the page is still indexed.
        public int MaximumStoredTextCharacters { get; set; } = 16 * 1024;
        public int MaximumExcerptCharacters { get; set; } = 400;
        public int MaximumManualFiles { get; set; } = 200;
        public long MaximumManualFileBytes { get; set; } = 8L * 1024 * 1024;
        public long MaximumManualBytes { get; set; } = 64L * 1024 * 1024;

        public static OfflineDocumentationLimits FromEnvironment() =>
            WithIndexMegabytes(Environment.GetEnvironmentVariable(IndexMegabytesVariable));

        // Unset, not a whole number or out of range: the default applies, the last two with a warning.
        internal static OfflineDocumentationLimits WithIndexMegabytes(string? value)
        {
            var limits = new OfflineDocumentationLimits();
            if (string.IsNullOrWhiteSpace(value)) return limits;
            if (int.TryParse(value!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int megabytes)
                && megabytes >= LowestIndexMegabytes && megabytes <= HighestIndexMegabytes)
                limits.MaximumIndexBytes = megabytes * 1024L * 1024;
            else
                limits.ConfigurationWarning = IndexMegabytesVariable + " must be a whole number from " + LowestIndexMegabytes + " to "
                    + HighestIndexMegabytes + " (MiB); the default " + DefaultIndexMegabytes + " is used.";
            return limits;
        }

        // Time source of a build call (tests replace it with a fake clock) and hooks after each zip read and each indexed page.
        internal Func<Func<TimeSpan>> StartClock { get; set; } = () => { var clock = Stopwatch.StartNew(); return () => clock.Elapsed; };
        internal Action? AfterZipRead { get; set; }
        internal Action? AfterPage { get; set; }
        internal Action<string, string> MoveSegment { get; set; } = File.Move;
        internal Action<string, string> ReplaceManifest { get; set; } = (temp, target) => File.Replace(temp, target, null);
    }
}
