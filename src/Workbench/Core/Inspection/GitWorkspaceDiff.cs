using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TiaOpenness.Contracts.Models;
using TiaMcp.Core.Protocol;
using TiaMcp.Shared;

namespace TiaOpenness.Core.Inspection
{
    /// <summary>
    /// Reads a version-control workspace's uncommitted changes with the local <c>git</c>.
    ///
    /// The diff cannot come from Openness. VCI reports whether a mapped object still matches its
    /// file, but offers no way to read the project's side of the comparison without writing it out
    /// first — so there is nothing to compare until a push has happened. After a push the change
    /// is in the working tree, which is exactly what Git is for.
    ///
    /// Shelling out to the installed <c>git</c> rather than embedding a Git implementation is
    /// deliberate: it is the same Git the engineer commits with, so what is reviewed here and what
    /// lands in the repository cannot disagree.
    /// </summary>
    public static class GitWorkspaceDiff
    {
        /// <param name="root">The workspace folder — normally a Git working tree.</param>
        /// <param name="file">One file to diff, or null for every change in the workspace.</param>
        /// <param name="fileFormat">The VCI file format of <paramref name="file"/>, used to prefer the file with that extension.</param>
        public static WorkspaceDiff Read(string workspaceName, string root, string? file, string? fileFormat = null)
        {
            var diff = new WorkspaceDiff { WorkspaceName = workspaceName, RootPath = root };

            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                diff.Detail = "The workspace folder does not exist: " + root;
                return diff;
            }

            string version;
            if (!TryRun(root, new[] { "--version" }, out version))
            {
                diff.Detail = "Git is not installed, or not on PATH. The version control tab can still " +
                              "map and push; reviewing a change needs Git.";
                return diff;
            }

            // Before the first Git command that reads the repository: a network path in its Git data would be opened by
            // rev-parse already, and filters, Git LFS commands, config or gc hooks or partial-clone settings from its own
            // config would run a repository-chosen program on status and diff.
            var refusal = SafeGit.RepositoryCommandRefusal(Path.GetFullPath(root)).GetAwaiter().GetResult();
            if (refusal != null)
            {
                diff.Detail = refusal;
                return diff;
            }

            string inside;
            if (!TryRun(root, new[] { "rev-parse", "--is-inside-work-tree" }, out inside)
                || inside.Trim() != "true")
            {
                diff.Detail = "This workspace folder is not a Git repository. Run 'git init' in " +
                              root + ", or point the workspace at a working tree.";
                return diff;
            }

            // Every later failure leaves the review unavailable with the failed command named: an empty result would read as
            // "no change" when the truth is "not known".
            if (!TryRun(root, new[] { "status", "--porcelain", "-z" }, out var names)) return Incomplete(diff, "git status");
            diff.ChangedFiles = StatusPaths(names).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

            List<string>? paths = null;
            if (file != null && !string.IsNullOrWhiteSpace(file))
            {
                paths = FilesFor(root, file, fileFormat, diff.ChangedFiles, out var failed);
                if (failed != null) return Incomplete(diff, failed);
                // No file to compare is not "no change": the object may never have been written out.
                if (paths.Count == 0)
                {
                    diff.Detail = "No workspace file matches " + file + ", so there is nothing to compare.";
                    return diff;
                }
            }

            var arguments = new List<string> { "diff", "--no-color" };
            if (paths != null) { arguments.Add("--"); arguments.AddRange(paths); }
            if (!TryRun(root, arguments, out var output)) return Incomplete(diff, "git diff");

            var stagedArguments = new List<string> { "diff", "--no-color", "--cached" };
            if (paths != null) { stagedArguments.Add("--"); stagedArguments.AddRange(paths); }
            if (!TryRun(root, stagedArguments, out var staged)) return Incomplete(diff, "git diff --cached");

            // Untracked files have no committed side, so `git diff` says nothing about them.
            // --no-index against an empty file shows them as wholly new, which is what a first
            // push after mapping actually is.
            var untracked = UntrackedDiff(root, paths, out var untrackedFailure);
            if (untrackedFailure != null) return Incomplete(diff, untrackedFailure);
            diff.Available = true;
            diff.Detail = "Staged, working-tree and untracked changes: git diff --cached; git diff";
            diff.Lines = Parse(staged + output + untracked);
            return diff;
        }

        private static WorkspaceDiff Incomplete(WorkspaceDiff diff, string command)
        {
            diff.Available = false;
            diff.Lines = new List<DiffLine>();
            diff.Detail = command + " failed, so the workspace changes are not known. Check the repository with Git and try again.";
            return diff;
        }

        /// <summary>Paths from <c>git status --porcelain -z</c>; a rename or copy carries its source as a second entry.</summary>
        private static IEnumerable<string> StatusPaths(string porcelain)
        {
            var entries = porcelain.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
            for (int index = 0; index < entries.Length; index++)
            {
                var entry = entries[index];
                if (entry.Length <= 3) continue;
                yield return entry.Substring(3);
                if (entry[0] is 'R' or 'C' || entry[1] is 'R' or 'C') index++;
            }
        }

        /// <summary>
        /// Turns what version control reports into the workspace files Git should compare.
        ///
        /// A mapped object names its file without an extension — VCI decides that from the file
        /// format — so a file whose path equals it is used as it is. Otherwise the files in the same
        /// folder whose name without its last extension equals the stem are taken: Motor does not
        /// pick up Motor2.xml, and PLC.Line.Axis still finds PLC.Line.Axis.xml. The file format only
        /// excludes the other export formats; a SIMATIC SD block keeps its .s7res next to its .s7dcl.
        /// Names compare without case, as Windows does, and Git is given each file's own spelling,
        /// because a literal pathspec is case-sensitive. Paths are relative to the workspace folder.
        /// </summary>
        private static List<string> FilesFor(string root, string file, string? fileFormat, IReadOnlyCollection<string> changed,
            out string? failed)
        {
            failed = null;
            var path = file.Trim();
            var full = Path.GetFullPath(root);
            var rooted = full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (Path.IsPathRooted(path) && Path.GetFullPath(path).StartsWith(rooted, StringComparison.OrdinalIgnoreCase))
                path = Path.GetFullPath(path).Substring(rooted.Length);
            path = path.Replace('\\', '/');

            // Status names paths from the repository root, ls-files from the workspace folder; the prefix joins them.
            if (!TryRun(root, new[] { "rev-parse", "--show-prefix" }, out var prefixOutput))
            {
                failed = "git rev-parse --show-prefix";
                return new List<string>();
            }
            var prefix = prefixOutput.Trim();
            // The whole folder is listed: a pathspec would match the folder's spelling case-sensitively.
            if (!TryRun(root, new[] { "ls-files", "--cached", "--others", "--exclude-standard", "-z" }, out var listed))
            {
                failed = "git ls-files";
                return new List<string>();
            }
            // A tracked file deleted with `git rm` is no longer listed, but status still names it.
            var known = listed.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries)
                .Concat(changed.Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(name => name.Substring(prefix.Length)))
                .Distinct(StringComparer.Ordinal).ToList();

            var exact = known.Where(candidate => candidate.Equals(path, StringComparison.OrdinalIgnoreCase))
                .OrderBy(candidate => candidate.Equals(path, StringComparison.Ordinal) ? 0 : 1).Take(1).ToList();
            if (exact.Count > 0) return exact;

            var slash = path.LastIndexOf('/');
            var folder = slash < 0 ? "" : path.Substring(0, slash);
            var stem = path.Substring(slash + 1);
            var matches = known.Where(candidate =>
            {
                var cut = candidate.LastIndexOf('/');
                var candidateFolder = cut < 0 ? "" : candidate.Substring(0, cut);
                var name = candidate.Substring(cut + 1);
                var dot = name.LastIndexOf('.');
                return dot > 0 && candidateFolder.Equals(folder, StringComparison.OrdinalIgnoreCase)
                    && name.Substring(0, dot).Equals(stem, StringComparison.OrdinalIgnoreCase);
            }).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(candidate => candidate, StringComparer.Ordinal).ToList();
            var extensions = FormatExtensions(fileFormat);
            if (extensions.Length == 0) return matches;
            var formatted = matches.Where(candidate => extensions.Any(extension =>
                candidate.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))).ToList();
            return formatted.Count > 0 ? formatted : matches;
        }

        /// <summary>The file extensions one VCI file format writes; empty when the format is not known.</summary>
        private static string[] FormatExtensions(string? fileFormat)
        {
            var format = (fileFormat ?? "").Trim().TrimStart('.');
            if (format.Length == 0) return Array.Empty<string>();
            // SIMATIC SD writes the declaration and its resources (comments, texts) as two files.
            if (format.Equals("s7dcl", StringComparison.OrdinalIgnoreCase) || format.Equals("s7res", StringComparison.OrdinalIgnoreCase)
                || format.StartsWith("SimaticSd", StringComparison.OrdinalIgnoreCase))
                return new[] { "s7dcl", "s7res" };
            if (format.Equals("SimaticML", StringComparison.OrdinalIgnoreCase)) return new[] { "xml" };
            return new[] { format };
        }

        /// <summary>
        /// A file Git has never seen produces no diff at all, which reads as "no change" when the
        /// truth is "all of it is new". Comparing it against nothing says so.
        /// </summary>
        private static string UntrackedDiff(string root, IReadOnlyCollection<string>? paths, out string? failed)
        {
            failed = null;
            var arguments = new List<string> { "ls-files", "--others", "--exclude-standard", "-z" };
            if (paths != null) { arguments.Add("--"); arguments.AddRange(paths); }
            if (!TryRun(root, arguments, out var files))
            {
                failed = "git ls-files --others";
                return string.Empty;
            }
            var nul = System.Environment.OSVersion.Platform == PlatformID.Win32NT ? "NUL" : "/dev/null";
            var result = new StringBuilder();
            foreach (var file in files.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!TryRun(root, new[] { "diff", "--no-color", "--no-index", "--", nul, file }, out var output, allowDifferenceExit: true))
                {
                    failed = "git diff --no-index for " + file;
                    return string.Empty;
                }
                result.Append(output);
            }
            return result.ToString();
        }

        public static List<DiffLine> Parse(string unified)
        {
            var lines = new List<DiffLine>();
            if (string.IsNullOrEmpty(unified)) return lines;

            foreach (var text in unified.Split('\n'))
            {
                var line = text.TrimEnd('\r');
                lines.Add(new DiffLine { Kind = KindOf(line), Text = line });
            }

            // A trailing newline produces one empty line that means nothing.
            if (lines.Count > 0 && lines[lines.Count - 1].Text?.Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        private static DiffLineKind KindOf(string line)
        {
            if (line.Length == 0) return DiffLineKind.Context;

            // Order matters: "+++" and "---" are file headers, not an added and a removed line.
            if (line.StartsWith("+++", StringComparison.Ordinal)) return DiffLineKind.Header;
            if (line.StartsWith("---", StringComparison.Ordinal)) return DiffLineKind.Header;
            if (line.StartsWith("@@", StringComparison.Ordinal)) return DiffLineKind.Hunk;
            if (line.StartsWith("diff ", StringComparison.Ordinal)) return DiffLineKind.Header;
            if (line.StartsWith("index ", StringComparison.Ordinal)) return DiffLineKind.Header;
            if (line.StartsWith("new file", StringComparison.Ordinal)) return DiffLineKind.Header;
            if (line.StartsWith("deleted file", StringComparison.Ordinal)) return DiffLineKind.Header;

            if (line[0] == '+') return DiffLineKind.Added;
            if (line[0] == '-') return DiffLineKind.Removed;
            return DiffLineKind.Context;
        }

        private static bool TryRun(string workingDirectory, IEnumerable<string> arguments, out string output, bool allowDifferenceExit = false)
        {
            output = string.Empty;
            try
            {
                // Pathspecs are literal: a VCI file name is resolved to actual workspace files before Git is asked about them.
                var result = LocalProcess.Run("git", SafeGit.Arguments(arguments), Path.GetFullPath(workingDirectory), null, 30,
                    maxOutputCharacters: int.MaxValue, environment: SafeGit.Environment).GetAwaiter().GetResult();
                output = result.Stdout;
                // Only diff --no-index uses exit 1 as the normal "different" result.
                return result.DataComplete && (result.ExitCode == 0 || allowDifferenceExit && result.ExitCode == 1);
            }
            catch (Exception) /* swallow(env-probe): an unavailable Git diff is reported as incomplete output */ { return false; }
        }
    }
}
