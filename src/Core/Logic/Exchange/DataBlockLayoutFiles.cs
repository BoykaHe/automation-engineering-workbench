using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TiaMcp.Logic.Exchange
{
    internal static class DataBlockLayoutFiles
    {
        internal const long MaximumBytes = 64L * 1024 * 1024;
        internal const int MaximumFiles = 2000;
        private const int MaximumDirectories = 256;
        private const int MaximumEntries = 4096;

        internal static string SearchRoot(string inputPath, string templatePath)
            => string.IsNullOrEmpty(templatePath) && !string.IsNullOrEmpty(inputPath) ? Path.GetDirectoryName(inputPath) ?? "" : templatePath;

        // The reader and the approval snapshot consume exactly the same bounded set of streams.
        internal static IEnumerable<T> Read<T>(string templatePath, bool recursive, Func<string, Stream, T> read, Action searchLimit)
        {
            if (!Path.IsPathRooted(templatePath)) throw new ArgumentException("Absolute UDT export path required.", nameof(templatePath));
            IEnumerable<string> files = Directory.Exists(templatePath)
                ? Files(new DirectoryInfo(templatePath), recursive, IsXml, searchLimit) : new[] { templatePath };
            long bytes = 0;
            int count = 0;
            foreach (string path in files)
            {
                if (!IsXml(path)) throw new ArgumentException("The UDT export must be an XML file or directory.", nameof(templatePath));
                if (++count > MaximumFiles) { searchLimit(); yield break; }
                using var stream = File.OpenRead(path);
                if (stream.Length > MaximumBytes - bytes) { searchLimit(); yield break; }
                bytes += stream.Length;
                yield return read(path, stream);
            }
        }

        private static bool IsXml(string path) => Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase);

        internal static bool IsReparseDirectory(FileAttributes attributes)
        {
            const FileAttributes mask = FileAttributes.Directory | FileAttributes.ReparsePoint;
            return (attributes & mask) == mask;
        }

        // With unreadable set, a directory that cannot be listed is reported and the search continues.
        internal static IEnumerable<string> Files(DirectoryInfo root, bool recursive, Func<string, bool> accept, Action searchLimit,
            Action<string, Exception>? unreadable = null)
        {
            int directoryCount = 1, entryCount = 0;
            var directories = new Stack<DirectoryInfo>();
            directories.Push(root);
            while (directories.Count != 0)
            {
                foreach (var entry in Entries(directories.Pop(), unreadable))
                {
                    if (++entryCount > MaximumEntries) { searchLimit(); yield break; }
                    if (IsReparseDirectory(entry.Attributes)) continue;
                    if (entry is DirectoryInfo child)
                    {
                        if (!recursive) continue;
                        if (++directoryCount > MaximumDirectories) { searchLimit(); yield break; }
                        directories.Push(child);
                    }
                    else if (accept(entry.Name)) yield return entry.FullName;
                }
            }
        }

        private static IEnumerable<FileSystemInfo> Entries(DirectoryInfo directory, Action<string, Exception>? unreadable)
        {
            if (unreadable == null) return directory.EnumerateFileSystemInfos();
            try { return directory.EnumerateFileSystemInfos().Take(MaximumEntries + 1).ToArray(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                unreadable(directory.FullName, error);
                return Array.Empty<FileSystemInfo>();
            }
        }
    }
}
