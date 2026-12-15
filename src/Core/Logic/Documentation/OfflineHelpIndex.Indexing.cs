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
    public sealed partial class OfflineHelpIndex
    {
        // Indexes missing zips in name order, and again those cut off by a cap that have room for more now (the cut-off segment stays in
        // use until its replacement is written). The budget is wall time for the whole call (zip reads, Toc reads, page indexing,
        // segment writes); the caller saves the manifest once at the end. Returns why the index is incomplete, or an empty string.
        // At a cap every remaining zip is read once to learn how much room it needs; that is recorded, so later calls read it again
        // only when it can gain at least one page. Each such read adds pages, so repeated calls settle and then read nothing.
        // Order of the reasons: while a zip is pending a retry can do something, so the spent budget or a locked zip is returned and the
        // cap only when nothing is pending. Failed segment writes come first when this call wrote nothing: a retry would fail again.
        private string Extend(List<ManifestEntry> entries, List<ZipFile> zips, OfflineHelpBuildResult result, CancellationToken cancellation)
        {
            var now = limits.StartClock();
            bool started = false, written = false, notWritten = false, unavailable = false;
            foreach (var zip in zips)
            {
                if (!Pending(entries, zip)) continue;
                // A cancelled call stops between zips; the zips indexed so far are kept by the manifest save in Build.
                cancellation.ThrowIfCancellationRequested();
                if (now() >= limits.BuildBudget) return OutOfTime();
                var cutOff = entries.Find(e => Same(e, zip));
                int pages = entries.Sum(e => e.Pages) - (cutOff?.Pages ?? 0);
                long bytes = entries.Sum(e => e.Bytes) - (cutOff?.Bytes ?? 0);
                var entry = new ManifestEntry { Path = zip.Path, Name = zip.Name, Size = zip.Size, Modified = zip.Modified };
                var outcome = IndexZip(zip, entry, limits.MaximumPages - pages, limits.MaximumIndexBytes - bytes, now, !started && !notWritten, result);
                if (outcome == ZipOutcome.OutOfTime) return OutOfTime();
                if (outcome == ZipOutcome.ZipUnavailable) { unavailable = true; continue; }
                if (outcome == ZipOutcome.SegmentNotWritten) { notWritten = true; continue; }
                started = true;
                written |= entry.Segment.Length != 0;
                if (cutOff != null)
                {
                    // Too slow for one call: keep the part that is indexed already.
                    if (entry.Segment.Length == 0)
                    {
                        entry.Segment = cutOff.Segment; entry.Pages = cutOff.Pages; entry.Bytes = cutOff.Bytes; entry.Tops = cutOff.Tops;
                    }
                    entries.Remove(cutOff);
                }
                entries.Add(entry);
            }
            if (!zips.Any(z => Pending(entries, z))) return Cap(entries, zips);
            // Other segments were written, so the cache works and one blocked file can recover; if not, the next call writes nothing.
            return notWritten && !written ? HelpIndexReason.CacheUnavailable
                : notWritten || unavailable ? HelpIndexReason.FileUnavailable : HelpIndexReason.TimeBudget;

            string OutOfTime() => notWritten && !written ? HelpIndexReason.CacheUnavailable : HelpIndexReason.TimeBudget;
        }

        // A zip that another call could index, or index further, within the caps.
        private bool Pending(List<ManifestEntry> entries, ZipFile zip)
        {
            var entry = entries.Find(e => Same(e, zip));
            if (entry != null && entry.CutBytes == 0) return false;
            long room = limits.MaximumIndexBytes - entries.Sum(e => e.Bytes) + (entry?.Bytes ?? 0);
            return entries.Sum(e => e.Pages) < limits.MaximumPages && room >= (entry?.CutBytes ?? HelpSegmentFile.SmallestBytes);
        }

        // The cap that keeps zips or parts of zips out when none is pending, or an empty string when nothing is missing.
        private string Cap(List<ManifestEntry> entries, List<ZipFile> zips)
        {
            if (zips.All(z => entries.Any(e => Same(e, z) && e.CutBytes == 0))) return string.Empty;
            return entries.Sum(e => e.Pages) >= limits.MaximumPages ? HelpIndexReason.IndexPageLimit : HelpIndexReason.IndexSizeLimit;
        }

        // Indexes one zip. OutOfTime, ZipUnavailable and SegmentNotWritten are not recorded: the call's wall budget ran out in a zip that
        // did not start the call (locked attempts before it do not count, failed segment writes do), the zip is locked or denied, or its
        // segment could not be written. A zip that started the call and alone uses the whole budget is recorded as too large.
        private ZipOutcome IndexZip(ZipFile zip, ManifestEntry entry, int pageRoom, long byteRoom, Func<TimeSpan> now, bool startsCall,
            OfflineHelpBuildResult result)
        {
            string tooLarge = "Skipped help zip " + zip.Name + ": larger than " + limits.MaximumZipBytes + " bytes.";
            if (zip.Size > limits.MaximumZipBytes) { entry.Skipped.Add(tooLarge); return ZipOutcome.Done; }
            byte[] bytes;
            try
            {
                using var stream = new FileStream(zip.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                result.ZipsRead++;
                bytes = ReadBounded(stream, limits.MaximumZipBytes);
                limits.AfterZipRead?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Warnings.Add("Help zip " + zip.Name + " could not be read now and is retried on a later search if the index has room ("
                    + ex.GetType().Name + ").");
                return ZipOutcome.ZipUnavailable;
            }
            if (bytes.Length > limits.MaximumZipBytes) { entry.Skipped.Add(tooLarge); return ZipOutcome.Done; }
            var pages = new List<DocumentationPage>();
            var nodes = new List<(TocNode Node, List<string> Values)>();
            var budget = new ZipBudget { Remaining = limits.MaximumZipDecompressedBytes };
            try
            {
                using var archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
                if (archive.Entries.Count > limits.MaximumEntriesPerZip)
                {
                    entry.Skipped.Add("Skipped help zip " + zip.Name + ": more than " + limits.MaximumEntriesPerZip + " entries.");
                    return ZipOutcome.Done;
                }
                foreach (var item in archive.Entries.Where(IsToc))
                {
                    byte[]? content = ReadEntry(item, zip.Name, entry, budget);
                    if (content != null) nodes.AddRange(ReadToc(content, zip.Name, entry));
                }
                var byId = new Dictionary<string, TocNode>(StringComparer.Ordinal);
                foreach (var (node, _) in nodes) if (node.Id.Length != 0 && !byId.ContainsKey(node.Id)) byId.Add(node.Id, node);
                var size = new HelpSegmentFile.SizeMeter(nodes.Select(n => n.Node));
                foreach (var item in archive.Entries.Where(IsPage).OrderBy(PageId, StringComparer.Ordinal))
                {
                    if (now() >= limits.BuildBudget)
                    {
                        if (!startsCall) return ZipOutcome.OutOfTime;
                        entry.Skipped.Clear();
                        entry.Skipped.Add("Skipped help zip " + zip.Name + ": too large to index within the time budget of "
                            + limits.BuildBudget.TotalSeconds + " s.");
                        return ZipOutcome.Done;
                    }
                    if (budget.Exhausted)
                    {
                        entry.Skipped.Add("Skipped the rest of help zip " + zip.Name + ": more than " + limits.MaximumZipDecompressedBytes
                            + " bytes decompressed.");
                        break;
                    }
                    if (pages.Count >= pageRoom)
                    {
                        entry.Skipped.Add("Help index page cap " + limits.MaximumPages + " reached in " + zip.Name + ".");
                        entry.CutBytes = size.Bytes + 1;
                        break;
                    }
                    try
                    {
                        byte[]? content = ReadEntry(item, zip.Name, entry, budget);
                        if (content == null) continue;
                        var page = MakePage(PageId(item), HelpPageText.Decode(content), byId, nodes);
                        long added = size.Cost(page);
                        if (size.Bytes + added > byteRoom)
                        {
                            entry.Skipped.Add("Help index size cap of " + limits.MaximumIndexBytes + " bytes reached in " + zip.Name + ".");
                            entry.CutBytes = size.Bytes + added;
                            break;
                        }
                        pages.Add(page);
                        size.Add(page, added);
                    }
                    catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException)
                    {
                        entry.Skipped.Add("Skipped help page " + zip.Name + "/" + item.FullName + ": " + ex.GetType().Name + ".");
                    }
                    finally
                    {
                        limits.AfterPage?.Invoke();
                    }
                }
                if (pages.Count == 0 && nodes.Count != 0 && entry.CutBytes == 0 && size.Bytes > byteRoom)
                {
                    entry.Skipped.Add("Help index size cap of " + limits.MaximumIndexBytes + " bytes reached in " + zip.Name + ".");
                    entry.CutBytes = size.Bytes;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException)
            {
                entry.CutBytes = 0;
                entry.Skipped.Add("Skipped help zip " + zip.Name + ": " + ex.Message);
                return ZipOutcome.Done;
            }
            if (pages.Count == 0 && nodes.Count == 0) return ZipOutcome.Done;
            var ids = new HashSet<string>(nodes.Select(n => n.Node.Id), StringComparer.Ordinal);
            entry.Tops.AddRange(nodes.Select(n => n.Node).Where(n => n.Id.Length != 0 && !ids.Contains(n.ParentId)));
            // Nothing but chapter names fits: leave the room to zips whose pages fit.
            if (pages.Count == 0 && entry.CutBytes != 0) return ZipOutcome.Done;
            string name = SegmentName(zip.Path), path = Path.Combine(CacheDirectory, name), temp = path + ".tmp";
            try
            {
                Guard(path);
                entry.Bytes = HelpSegmentFile.Write(temp, pages, nodes.Select(n => n.Node).ToList());
                MoveIntoPlace(temp, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(temp);
                result.Warnings.Add("Help index segment for " + zip.Name + " could not be written now (" + ex.GetType().Name + ").");
                return ZipOutcome.SegmentNotWritten;
            }
            entry.Segment = name;
            entry.Pages = pages.Count;
            return ZipOutcome.Done;
        }

        // A virus scanner can hold the new file briefly, so the move is tried again for about 300 ms. What fails after that does not
        // go away by itself as a rule (full disk, missing rights), so a call that wrote no segment is not reported as retryable.
        private void MoveIntoPlace(string temp, string path)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { limits.MoveSegment(temp, path); return; }
                catch (Exception ex) when (attempt < 4 && (ex is IOException || ex is UnauthorizedAccessException)) { Thread.Sleep(50 * attempt); }
            }
        }

        private DocumentationPage MakePage(string fileId, string html, Dictionary<string, TocNode> byId, List<(TocNode Node, List<string> Values)> nodes)
        {
            var regex = new RegexBudget(limits.PageRegexBudget);
            var node = Match(fileId, html, byId, nodes, regex);
            string body = HelpPageText.Body(html, regex);
            string title = node?.Title ?? string.Empty;
            if (title.Length == 0) title = HelpPageText.PageTitle(html, regex);
            if (title.Length == 0) title = fileId;
            return new DocumentationPage {
                Source = "tiaHelp", PageId = fileId, TocId = node?.Id ?? string.Empty, Title = title,
                Text = body.Length > limits.MaximumStoredTextCharacters ? body.Substring(0, limits.MaximumStoredTextCharacters) : body,
                Terms = HelpTokenizer.Frequencies(body),
                TitleTerms = new HashSet<string>(HelpTokenizer.Tokenize(title), StringComparer.Ordinal) };
        }

        private static bool IsToc(ZipArchiveEntry item) =>
            item.FullName.Equals("Toc\\Default.xml", StringComparison.OrdinalIgnoreCase) || item.FullName
                .Equals("Toc/Default.xml", StringComparison.OrdinalIgnoreCase);

        private static bool IsPage(ZipArchiveEntry item) =>
            item.FullName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || item.FullName.EndsWith(".html", StringComparison.OrdinalIgnoreCase);

        // Page id from the entry name without Path APIs (entry names may hold characters that are invalid in paths).
        private static string PageId(ZipArchiveEntry item)
        {
            string name = item.FullName;
            name = name.Substring(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1);
            int dot = name.LastIndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }

        // Reads one entry while counting the bytes actually decompressed: the declared sizes are checked first, then the read stops as
        // soon as the real output passes the entry cap, the compression ratio of the declared compressed size, or the zip's remaining
        // decompression budget. A header that understates the size therefore gains nothing.
        private byte[]? ReadEntry(ZipArchiveEntry item, string zipName, ManifestEntry entry, ZipBudget budget)
        {
            string label = "Skipped entry " + zipName + "/" + item.FullName;
            long ratioLimit = (long)limits.MaximumCompressionRatio * item.CompressedLength;
            if (item.Length > limits.MaximumEntryBytes) { entry.Skipped.Add(label + ": larger than " + limits.MaximumEntryBytes + " bytes."); return null; }
            if (item.Length > ratioLimit) { entry.Skipped.Add(label + ": compression ratio above " + limits.MaximumCompressionRatio + "."); return null; }
            try
            {
                using var stream = item.Open();
                byte[]? content = ReadCounted(stream, limits.MaximumEntryBytes, ratioLimit, budget, out long actual);
                if (content != null) return content;
                entry.Skipped.Add(label + (actual > limits.MaximumEntryBytes ? ": larger than " + limits.MaximumEntryBytes + " bytes."
                    : actual > ratioLimit ? ": compression ratio above " + limits.MaximumCompressionRatio + " (actual bytes)."
                    : ": zip decompression budget of " + limits.MaximumZipDecompressedBytes + " bytes exceeded."));
                return null;
            }
            catch (InvalidDataException ex) { entry.Skipped.Add(label + ": " + ex.Message); return null; }
        }

        // Copies a decompressing stream while counting the bytes it really produces; null (and the count so far) once the count passes
        // the entry cap, the ratio limit or the zip's remaining budget. An exhausted budget is marked so the zip stops.
        internal static byte[]? ReadCounted(Stream stream, long entryCap, long ratioLimit, ZipBudget budget, out long actual)
        {
            long allowed = Math.Min(Math.Min(entryCap, ratioLimit), budget.Remaining);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            actual = 0;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                actual += read;
                budget.Remaining -= read;
                if (actual > allowed)
                {
                    if (budget.Remaining <= 0) budget.Remaining = -1;
                    return null;
                }
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }

        private List<(TocNode Node, List<string> Values)> ReadToc(byte[] content, string zipName, ManifestEntry entry)
        {
            var nodes = new List<(TocNode, List<string>)>();
            try
            {
                XDocument document;
                using (var reader = SafeXml.Open(new MemoryStream(content, false), limits.MaximumEntryBytes)) document = XDocument.Load(reader);
                foreach (var element in document.Descendants())
                {
                    var title = element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase));
                    if (title == null) continue;
                    string Attribute(string name) => element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                        ?.Value.Trim() ?? string.Empty;
                    string text;
                    try { text = HelpPageText.Clean(title.Value, new RegexBudget(limits.PageRegexBudget)); }
                    catch (RegexMatchTimeoutException ex)
                    {
                        entry.Skipped.Add("Skipped a table of contents title in " + zipName + " (" + ex.GetType().Name + ").");
                        text = string.Empty;
                    }
                    nodes.Add((new TocNode { Id = Attribute("id"), ParentId = Attribute("parentid"), Title = text },
                        element.Attributes().Select(a => a.Value).ToList()));
                }
            }
            catch (XmlException ex) { entry.Skipped.Add("Skipped table of contents in " + zipName + ": " + ex.Message); }
            return nodes;
        }

        // Toc node of a page: node id equal to the page id, else a node id named in the page's <meta content>, else a node attribute
        // that contains the page id as a whole number. (The VM sample masked the node id format; all three are tolerated.)
        private static TocNode? Match(string fileId, string html, Dictionary<string, TocNode> byId, List<(TocNode Node, List<string> Values)> nodes,
            RegexBudget regex)
        {
            if (byId.TryGetValue(fileId, out var direct)) return direct;
            foreach (string value in HelpPageText.MetaValues(html, regex)) if (byId.TryGetValue(value, out var fromMeta)) return fromMeta;
            foreach (var (node, values) in nodes) if (values.Any(v => ContainsId(v, fileId))) return node;
            return null;
        }

        private static bool ContainsId(string value, string id)
        {
            for (int at = value.IndexOf(id, StringComparison.Ordinal); at >= 0; at = value.IndexOf(id, at + 1, StringComparison.Ordinal))
            {
                bool before = at == 0 || !char.IsLetterOrDigit(value[at - 1]);
                bool after = at + id.Length == value.Length || !char.IsLetterOrDigit(value[at + id.Length]);
                if (before && after) return true;
            }
            return false;
        }

        private static byte[] ReadBounded(Stream stream, long maximum)
        {
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > maximum) break;
            }
            return memory.ToArray();
        }

        private static bool Same(ManifestEntry entry, ZipFile zip) =>
            entry.Path.Equals(zip.Path, StringComparison.OrdinalIgnoreCase) && entry.Size == zip.Size && entry.Modified == zip.Modified;
    }
}
