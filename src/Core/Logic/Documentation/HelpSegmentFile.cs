using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaMcp.Logic.Documentation
{
    internal struct Posting
    {
        internal int Page;
        internal int Frequency;
        internal bool InTitle;
    }

    // One self-contained index file per help zip:
    //   "TMHS" | version | 7 sections (offset, length) | counts (terms, postings, pages, nodes) | sections:
    //   0 term index (string offset, string length, first posting, posting count; sorted by term) | 1 term strings |
    //   2 postings (page, frequency, in title) | 3 page index (offset, length) | 4 pages (id, title, Toc id, text) |
    //   5 node index (offset, length; sorted by node id) | 6 nodes (id, parent id, title).
    // Opening validates the header against the file length; every record is checked before its bytes are read, so a damaged file
    // raises InvalidDataException and never causes a large allocation. Terms and nodes are found by binary search with seeks.
    internal sealed class HelpSegmentFile : IDisposable
    {
        private const string Magic = "TMHS";
        private const int Version = 3;
        private const int Sections = 7, HeaderBytes = 8 + Sections * 16 + 16;
        private const int TermRecord = 20, PostingRecord = 9, IndexRecord = 12;
        // A segment with one page without words; with less room no zip can be indexed.
        internal const int SmallestBytes = HeaderBytes + IndexRecord + 4;
        private const int MaximumTermBytes = 1024, MaximumNodeBytes = 1024 * 1024, MaximumPageBytes = 8 * 1024 * 1024;
        private readonly FileStream stream;
        private readonly BinaryReader reader;
        private readonly long[] offsets = new long[Sections], lengths = new long[Sections];
        private int termCount, postingCount, nodeCount;

        internal int PageCount { get; private set; }

        private HelpSegmentFile(string path)
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        }

        internal static HelpSegmentFile Open(string path)
        {
            var file = new HelpSegmentFile(path);
            try
            {
                file.ReadHeader();
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        private void ReadHeader()
        {
            long length = stream.Length;
            if (length < HeaderBytes) throw Corrupt("shorter than its header");
            if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != Magic || reader.ReadInt32() != Version) throw Corrupt("unknown format");
            for (int i = 0; i < Sections; i++)
            {
                offsets[i] = reader.ReadInt64(); lengths[i] = reader.ReadInt64();
                if (offsets[i] < HeaderBytes || lengths[i] < 0 || offsets[i] > length || lengths[i] > length - offsets[i])
                    throw Corrupt("section out of range");
            }
            termCount = reader.ReadInt32(); postingCount = reader.ReadInt32(); PageCount = reader.ReadInt32(); nodeCount = reader.ReadInt32();
            if (termCount < 0 || postingCount < 0 || PageCount < 0 || nodeCount < 0 || lengths[0] != (long)TermRecord * termCount
                || lengths[2] != (long)PostingRecord * postingCount || lengths[3] != (long)IndexRecord * PageCount
                    || lengths[5] != (long)IndexRecord * nodeCount)
                throw Corrupt("counts do not match the sections");
        }

        // First posting and count of a term, or null.
        internal (int Start, int Count)? Find(string term)
        {
            int low = 0, high = termCount - 1;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                stream.Position = offsets[0] + (long)TermRecord * middle;
                long at = reader.ReadInt64(); int size = reader.ReadInt32(), start = reader.ReadInt32(), count = reader.ReadInt32();
                if (size < 0 || size > MaximumTermBytes || at < 0 || at > lengths[1] - size || start < 0 || count < 0 || start > postingCount - count)
                    throw Corrupt("term record out of range");
                stream.Position = offsets[1] + at;
                int order = string.CompareOrdinal(Encoding.UTF8.GetString(reader.ReadBytes(size)), term);
                if (order == 0) return (start, count);
                if (order < 0) low = middle + 1; else high = middle - 1;
            }
            return null;
        }

        internal List<Posting> Postings(int start, int count)
        {
            stream.Position = offsets[2] + (long)PostingRecord * start;
            var postings = new List<Posting>(count);
            for (int i = 0; i < count; i++)
            {
                var posting = new Posting { Page = reader.ReadInt32(), Frequency = reader.ReadInt32(), InTitle = reader.ReadByte() != 0 };
                if (posting.Page < 0 || posting.Page >= PageCount || posting.Frequency < 0) throw Corrupt("posting out of range");
                postings.Add(posting);
            }
            return postings;
        }

        internal DocumentationPage ReadPage(int page)
        {
            if (page < 0 || page >= PageCount) throw Corrupt("page out of range");
            using var record = Record(3, 4, page, MaximumPageBytes);
            return new DocumentationPage {
                Source = "tiaHelp", PageId = record.ReadString(), Title = record.ReadString(), TocId = record.ReadString(), Text = record.ReadString() };
        }

        internal OfflineHelpIndex.TocNode? FindNode(string id)
        {
            int low = 0, high = nodeCount - 1;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                using var record = Record(5, 6, middle, MaximumNodeBytes);
                var node = new OfflineHelpIndex.TocNode { Id = record.ReadString(), ParentId = record.ReadString(), Title = record.ReadString() };
                int order = string.CompareOrdinal(node.Id, id);
                if (order == 0) return node;
                if (order < 0) low = middle + 1; else high = middle - 1;
            }
            return null;
        }

        // Reader over one (offset, length) record of a blob section, checked against the section and a size limit before reading.
        private BinaryReader Record(int index, int blob, int ordinal, int maximum)
        {
            stream.Position = offsets[index] + (long)IndexRecord * ordinal;
            long at = reader.ReadInt64(); int size = reader.ReadInt32();
            if (size < 0 || size > maximum || at < 0 || at > lengths[blob] - size) throw Corrupt("record out of range");
            stream.Position = offsets[blob] + at;
            return new BinaryReader(new MemoryStream(reader.ReadBytes(size), false), Encoding.UTF8);
        }

        private static InvalidDataException Corrupt(string what) => new InvalidDataException("Help index segment is damaged: " + what + ".");

        public void Dispose()
        {
            reader.Dispose();
            stream.Dispose();
        }

        // The exact length that Write gives the segment, page by page.
        internal sealed class SizeMeter
        {
            private readonly HashSet<string> terms = new HashSet<string>(StringComparer.Ordinal);

            internal long Bytes { get; private set; } = HeaderBytes;

            internal SizeMeter(IEnumerable<OfflineHelpIndex.TocNode> nodes)
            {
                foreach (var node in nodes.Where(n => n.Id.Length != 0).GroupBy(n => n.Id, StringComparer.Ordinal).Select(g => g.First()))
                    Bytes += IndexRecord + Text(node.Id) + Text(node.ParentId) + Text(node.Title);
            }

            // Bytes the page adds: its record, one posting per word, and the words that no earlier page has.
            internal long Cost(DocumentationPage page)
            {
                long cost = IndexRecord + Text(page.PageId) + Text(page.Title) + Text(page.TocId) + Text(page.Text);
                foreach (string term in Words(page))
                    cost += PostingRecord + (terms.Contains(term) ? 0 : TermRecord + Encoding.UTF8.GetByteCount(term));
                return cost;
            }

            internal void Add(DocumentationPage page, long cost)
            {
                Bytes += cost;
                terms.UnionWith(Words(page));
            }

            private static IEnumerable<string> Words(DocumentationPage page) =>
                page.Terms.Keys.Concat(page.TitleTerms.Where(t => !page.Terms.ContainsKey(t)));

            // BinaryWriter string: the byte count in groups of seven bits, then UTF-8.
            private static long Text(string value)
            {
                int bytes = Encoding.UTF8.GetByteCount(value), prefix = 1;
                for (int rest = bytes >> 7; rest != 0; rest >>= 7) prefix++;
                return prefix + bytes;
            }
        }

        // Writes a segment to a new file (flushed to disk) and returns its length.
        internal static long Write(string path, IReadOnlyList<DocumentationPage> pages, IReadOnlyList<OfflineHelpIndex.TocNode> nodes)
        {
            var postings = new Dictionary<string, List<Posting>>(StringComparer.Ordinal);
            void Post(string term, Posting posting)
            {
                if (!postings.TryGetValue(term, out var list)) postings.Add(term, list = new List<Posting>());
                list.Add(posting);
            }
            for (int p = 0; p < pages.Count; p++)
            {
                foreach (var term in pages[p].Terms)
                    Post(term.Key, new Posting { Page = p, Frequency = term.Value, InTitle = pages[p].TitleTerms.Contains(term.Key) });
                foreach (string term in pages[p].TitleTerms)
                    if (!pages[p].Terms.ContainsKey(term)) Post(term, new Posting { Page = p, Frequency = 0, InTitle = true });
            }
            var section = Enumerable.Range(0, Sections).Select(_ => new MemoryStream()).ToArray();
            var writers = section.Select(s => new BinaryWriter(s, Encoding.UTF8)).ToArray();
            int posted = 0;
            foreach (var term in postings.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                byte[] text = Encoding.UTF8.GetBytes(term.Key);
                writers[0].Write(section[1].Length); writers[0].Write(text.Length); writers[0].Write(posted); writers[0].Write(term.Value.Count);
                writers[1].Write(text);
                foreach (var posting in term.Value) { writers[2].Write(posting.Page); writers[2].Write(posting.Frequency); writers[2].Write(posting.InTitle); }
                posted += term.Value.Count;
            }
            foreach (var page in pages) Blob(writers[3], writers[4], section[4], page.PageId, page.Title, page.TocId, page.Text);
            var sorted = nodes.Where(n => n.Id.Length != 0).GroupBy(n => n.Id, StringComparer.Ordinal).Select(g => g.First())
                .OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
            foreach (var node in sorted) Blob(writers[5], writers[6], section[6], node.Id, node.ParentId, node.Title);
            foreach (var writer in writers) writer.Flush();

            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var header = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
            header.Write(Encoding.ASCII.GetBytes(Magic)); header.Write(Version);
            long offset = HeaderBytes;
            foreach (var part in section) { header.Write(offset); header.Write(part.Length); offset += part.Length; }
            header.Write(postings.Count); header.Write(posted); header.Write(pages.Count); header.Write(sorted.Count);
            foreach (var part in section) { part.Position = 0; part.CopyTo(output); }
            header.Flush();
            output.Flush(true);
            return output.Length;
        }

        private static void Blob(BinaryWriter index, BinaryWriter blob, MemoryStream blobStream, params string[] values)
        {
            blob.Flush();
            long at = blobStream.Length;
            foreach (string value in values) blob.Write(value);
            blob.Flush();
            index.Write(at); index.Write((int)(blobStream.Length - at));
        }
    }
}
