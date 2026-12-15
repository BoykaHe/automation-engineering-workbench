using System.Text;

namespace TiaMcp.ReleaseTool;

// Gate records outlive a power loss: 2026-12 host resets left NUL-filled rows in merge-check-runs.jsonl and trend.jsonl,
// because the file length had reached the disk and the buffered bytes had not.
internal static class DurableFile
{
    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>Appends whole lines in one write and flushes them to disk. A torn earlier line keeps a row of its own; a failed
    /// write is taken back, so a reader sees all of the new lines or none.</summary>
    internal static void AppendLines(FileStream stream, IEnumerable<string> lines)
    {
        long length = stream.Length;
        bool torn = false;
        if (length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            torn = stream.ReadByte() != '\n';
        }
        var block = Utf8.GetBytes((torn ? "\n" : "") + string.Concat(lines.Select(line => line + "\n")));
        stream.Seek(0, SeekOrigin.End);
        try
        {
            stream.Write(block);
            stream.Flush(flushToDisk: true);
        }
        catch (IOException)
        {
            stream.SetLength(length);
            throw;
        }
    }

    internal static void AppendLines(string path, IEnumerable<string> lines)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        AppendLines(stream, lines);
    }

    /// <summary>Writes a new file and flushes it to disk, so that a following rename never publishes an empty or torn one.</summary>
    internal static void WriteNew(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(Utf8.GetBytes(content));
        stream.Flush(flushToDisk: true);
    }
}
