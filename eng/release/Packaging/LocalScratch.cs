namespace TiaMcp.ReleaseTool;

// Scratch output this tool leaves below bin-build. The private runner bootstrapper calls these before it starts the child, so they
// use only the base library: the traversal may replace every other assembly in the original output folder.
internal static class LocalScratch
{
    internal const string RunnersFolder = "bin-build/check-runners";
    internal static readonly TimeSpan RunnerRetention = TimeSpan.FromDays(2);

    // Removes a directory this run owns. A child that has just exited can still hold a file for a moment, so a few attempts are
    // made; a directory that stays is pruned by a later run or by clean-local.
    internal static bool DeleteBestEffort(string path, int attempts = 5)
    {
        for (int attempt = 0; attempt < attempts && Directory.Exists(path); attempt++)
        {
            try { Directory.Delete(path, true); return true; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { /* swallow(cleanup): a file is still held; retry, then leave the directory for a later prune */ Thread.Sleep(200); }
        }
        return !Directory.Exists(path);
    }

    // A runner copy is in use while any of its files cannot be opened exclusively: a running runner maps its assemblies.
    internal static bool InUse(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            try { using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
        }
        return false;
    }

    // Runner copies older than the retention and not in use; the newest write inside a copy is its age.
    internal static IEnumerable<string> StaleRunners(string runners, DateTime nowUtc, string? except = null)
    {
        if (!Directory.Exists(runners)) yield break;
        foreach (var directory in Directory.EnumerateDirectories(runners))
        {
            if (except != null && string.Equals(Path.GetFullPath(directory), Path.GetFullPath(except), StringComparison.OrdinalIgnoreCase)) continue;
            if (new DirectoryInfo(directory).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (nowUtc - LastWriteUtc(directory) < RunnerRetention || InUse(directory)) continue;
            yield return directory;
        }
    }

    // Start-up prune of sibling runner copies; failures leave the copy for the next run.
    internal static void PruneRunners(string runners, string own, DateTime nowUtc)
    {
        try
        {
            foreach (var directory in StaleRunners(runners, nowUtc, own).ToArray()) DeleteBestEffort(directory, attempts: 1);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { /* swallow(cleanup): pruning older copies never blocks the command; the next run retries */ }
    }

    internal static DateTime LastWriteUtc(string directory)
    {
        var latest = Directory.GetLastWriteTimeUtc(directory);
        if (new DirectoryInfo(directory).Attributes.HasFlag(FileAttributes.ReparsePoint)) return latest;
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
            if (entry.LastWriteTimeUtc > latest) latest = entry.LastWriteTimeUtc;
        return latest;
    }
}
