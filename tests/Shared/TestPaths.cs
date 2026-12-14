using System;
using System.IO;

namespace TiaMcp.Tests.Shared
{
    public static class TestPaths
    {
        public static string RepositoryRoot(string start)
        {
            for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "manifest", "package-manifest.json")) &&
                    (File.Exists(Path.Combine(directory.FullName, ".git")) || Directory.Exists(Path.Combine(directory.FullName, ".git"))))
                    return directory.FullName;
            throw new DirectoryNotFoundException("Test output must be inside this repository: " + start);
        }

        public static string RegisteredOutput(string isolatedOutput)
        {
            if (string.Equals(Path.GetFullPath(isolatedOutput).TrimEnd('\\', '/'), AppContext.BaseDirectory.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                && Environment.GetEnvironmentVariable("TIA_MCP_TEST_REGISTERED_OUTPUT") is string registered)
                isolatedOutput = registered;
            var directory = new DirectoryInfo(isolatedOutput);
            if (directory.Parent?.Parent?.Parent?.Parent?.Name == "check-all")
            {
                var bin = directory.Parent.Parent.Parent.Parent.Parent!;
                return Path.Combine(bin.FullName, directory.Parent.Name, directory.Name);
            }
            return isolatedOutput;
        }

        // A single-targeted test fixture project built by this checkout, or the registered fixture root of a gate run.
        public static string WorkerFixture(string project, string file, string configuration = "Release") =>
            Environment.GetEnvironmentVariable("TIA_MCP_TEST_WORKER_FIXTURE_ROOT") is string fixtures
                ? Path.Combine(fixtures, project, file)
                : Path.Combine(RepositoryRoot(AppContext.BaseDirectory), ProjectOutput(project, configuration), file);

        // Development output folders: the only place in the test tree that knows the artifacts/ root and the
        // artifacts/bin/<ArtifactsProjectName>/<pivot> shape (pivot: lowercase configuration, plus _<framework> when multi-targeted).
        // Repository-relative, or under the given artifacts root; joined with '/'.
        private const string ArtifactsFolder = "artifacts";
        private const string OutputFolder = "bin";
        private const string IntermediateFolder = "obj";

        public static string ProjectOutput(string projectName, string configuration) =>
            Folder(ArtifactsFolder, projectName, configuration.ToLowerInvariant());

        public static string MultiTargetOutput(string projectName, string configuration, string framework) =>
            Folder(ArtifactsFolder, projectName, configuration.ToLowerInvariant() + "_" + framework.ToLowerInvariant());

        // The adapter and the PlcWorker build once per release key, each under <project>.<key> (optionally below another artifacts root).
        public static string ReleaseOutput(string projectName, string releaseKey, string configuration) =>
            ReleaseOutputUnder(ArtifactsFolder, projectName, releaseKey, configuration);

        public static string ReleaseOutputUnder(string artifacts, string projectName, string releaseKey, string configuration) =>
            Folder(artifacts, projectName + "." + releaseKey, configuration.ToLowerInvariant());

        private static string Folder(string artifacts, string projectName, string pivot) =>
            artifacts.TrimEnd('/', '\\') + "/" + OutputFolder + "/" + projectName + "/" + pivot;

        // Skip-list predicate for one path segment (ordinal, as the skip lists compared before): the artifacts root, and project
        // bin/obj folders left by builds before ARCH-6C-2 (kept until 6D).
        public static bool IsOutputFolder(string name) => name == ArtifactsFolder || name == OutputFolder || name == IntermediateFolder;

        // A test's own scratch directory, removed when its scope ends. A child that has just exited can still hold a handle for a
        // moment, so a few attempts are made; a directory that stays is left for clean-local and never fails the test.
        public static void DeleteDirectoryBestEffort(string path)
        {
            for (int attempt = 0; attempt < 5 && Directory.Exists(path); attempt++)
            {
                try { Directory.Delete(path, true); return; }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                { /* swallow(cleanup): a file is still held; retry, then leave the directory for clean-local */ System.Threading.Thread.Sleep(200); }
            }
        }

        // Parallel shard processes share one output directory, and their worker fixtures hash this file at startup.
        // File.WriteAllText truncates it in place, so another process could hash an empty file or be refused by the
        // writer's handle and exit before its handshake. Write the content once and replace the file atomically.
        public static void WriteFixtureFile(string path, string content)
        {
            for (int attempt = 0; ; attempt++)
            {
                string scratch = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "fixture-write-" + Guid.NewGuid().ToString("N"));
                string temporary = Path.Combine(scratch, Path.GetFileName(path));
                try
                {
                    if (File.Exists(path) && File.ReadAllText(path) == content) return;
                    Directory.CreateDirectory(scratch);
                    File.WriteAllText(temporary, content);
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                    return;
                }
                catch (Exception error) when ((error is IOException || error is UnauthorizedAccessException) && attempt < 100)
                {
                    // Another process is reading or replacing the file; its content is checked again.
                    System.Threading.Thread.Sleep(10);
                }
                finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
            }
        }
    }
}
