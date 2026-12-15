using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool;

internal static class RepositoryChecks
{
    private static readonly HashSet<string> Skip = [".git", "bin-build", .. ProjectOutputs.FolderNames,
        "bin-v20", "obj-v20", "__pycache__", "TiaMcp_Output", ".pytest_cache"];
    internal static string? LocalTarget(string root, string source, string target)
    {
        var map = PackageMap.Load(root);
        return LocalTarget(root, source, target, map, ReferenceEquals(map, PackageMap.Identity) ? _ => false : DeliveryRules.Load(root).Delivered);
    }
    internal static string? LocalTarget(string root, string source, string target, PackageMap map, Func<string, bool> delivered)
    {
        target = Uri.UnescapeDataString(target.Trim('<', '>').Split('#', 2)[0]);
        if (target.Length == 0 || Regex.IsMatch(target, @"\A[\w+.-]+:")) return null;
        var (path, file) = ResolveLink(root, source, target, map, delivered);
        if (!Within(root, path)) return "link leaves repository: " + target;
        return File.Exists(file) || Directory.Exists(file) ? null : "missing link: " + target;
    }
    // Shipped (and archived) documents link by package path: such a document resolves its links from its package location, and a
    // package path that the checkout keeps under content/ is found there. Every other document links by checkout path.
    internal static (string Path, string File) ResolveLink(string root, string source, string target, PackageMap map, Func<string, bool> delivered)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(source)).Replace('\\', '/');
        // Archived documents are frozen with the links of the layout they were written for (history is never edited).
        if (!delivered(map.ToPackage(relative)) && !relative.StartsWith("docs/archive/", StringComparison.Ordinal))
        {
            var local = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!, target));
            return (local, local);
        }
        var path = PackageLinkPath(root, source, target, map);
        if (relative.StartsWith("docs/archive/", StringComparison.Ordinal)) path = ArchivedCheckoutPath(root, path);
        return (path, CheckoutPath(root, path, map));
    }
    // Archived documents link to developer scripts, the version source and source folders where the checkout kept them when they were written.
    internal static readonly (string Old, string New)[] ArchivedCheckoutMoves = [("scripts/checks", "eng/scripts/checks"),
        ("scripts/diagnostics", "eng/scripts/diagnostics"), ("scripts/README.md", "eng/scripts/README.md"),
        ("scripts/mcp_results.py", "eng/scripts/mcp_results.py"), ("Version.props", "eng/msbuild/Version.props"),
        // ARCH-TAIL-1h: the deleted Logic copies resolve to the surviving owner (before the src/Logic folder row).
        ("src/Logic/Siemens/Hmi/HmiReadSafety.cs", "src/Openness/Adapters/Native/Hmi/HmiReadSafety.cs"),
        ("src/Logic/Siemens/WatchTableImportValidation.cs", "src/Openness/Adapters.Contracts/PlcExchange/WatchTableImportValidation.cs"),
        ("src/Logic", "src/Core/Logic"),("src/Shared", "src/Core/Shared"), ("src/WorkerChannel", "src/Channels/WorkerChannel"),
        ("src/OnlineChannels", "src/Channels/OnlineChannels"), ("src/Updater", "src/Tooling/Updater"),
        ("src/Tools/PluginLauncher", "src/Tooling/PluginLauncher"), ("src/Tools/WriteGuard", "src/Tooling/WriteGuard"),
        ("src/Adapters", "src/Openness/Adapters"), ("src/Adapters.Contracts", "src/Openness/Adapters.Contracts"),
        ("src/PlcWorker", "src/Openness/PlcWorker"), ("src/FoundationHost", "src/Host/FoundationHost"),
        // ARCH-TAIL-2b: the ToolPipeline project file moved to src/Host and its own sources into src/Host/Pipeline.
        ("src/ToolPipeline/TiaMcp.ToolPipeline.csproj", "src/Host/TiaMcp.ToolPipeline.csproj"), ("src/ToolPipeline", "src/Host/Pipeline"),
        ("tests/FoundationHost/TiaMcp.Engine.DiagnosticMembership.Tests", "tests/Openness/TiaMcp.DiagnosticMembership.Tests"),
        ("tests/FoundationHost/TiaMcp.Engine.PromptRegistration.Tests", "tests/Host/TiaMcp.PromptRegistration.Tests"),
        ("tests/FoundationHost/TiaMcp.Engine.VersionPolicy.Tests", "tests/Host/TiaMcp.VersionPolicy.Tests"),
        ("tests/FoundationHost/TiaMcp.Engine.Diagnostics.Tests", "tests/Openness/TiaMcp.NativeCallDiagnostics.Tests"),
        ("tests/FoundationHost/TiaMcp.Engine.ApiCompileChecks", "tests/Openness/TiaMcp.Adapters.ApiCompileChecks"),
        ("tests/FoundationHost/TiaMcp.Engine.Harness.Tests", "tests/Host/TiaMcp.Harness.Tests"),
        ("tests/FoundationHost/TiaMcp.Engine.Native.Tests/V20/TiaMcp.Engine.Native.Tests.V20.csproj",
            "tests/Openness/TiaMcp.Adapters.Native.Tests/V20/TiaMcp.Adapters.Native.Tests.V20.csproj"),
        ("tests/FoundationHost/TiaMcp.Engine.Native.Tests/V21/TiaMcp.Engine.Native.Tests.V21.csproj",
            "tests/Openness/TiaMcp.Adapters.Native.Tests/V21/TiaMcp.Adapters.Native.Tests.V21.csproj"),
        ("tests/FoundationHost/TiaMcp.Engine.Native.Tests", "tests/Openness/TiaMcp.Adapters.Native.Tests"),
        ("tests/FoundationHost/TiaMcp.Engine.Harness", "tests/Host/TiaMcp.Harness"),
        ("tests/Shared/TiaMcp.WorkbenchControl.Tests", "tests/Core/TiaMcp.WorkbenchControl.Tests"),
        ("tests/KeptCode/TiaMcp.KeptCode.Tests", "tests/Openness/TiaMcp.Offline.Tests"), ("tests/FoundationHost", "tests/Host"),
        ("tests/WorkerChannel", "tests/Channels"), ("tests/Generation", "tests/Core"), ("tests/Adapters", "tests/Openness"),
        ("tests/KeptCode", "tests/Openness"), ("tests/Updater", "tests/Tooling"), ("tests/Studio", "tests/Workbench"),
        ("tests/Tools", "tests/Tooling")];
    private static string ArchivedCheckoutPath(string root, string path)
    {
        if (!Within(root, path)) return path;
        var relative = Path.GetRelativePath(Path.GetFullPath(root), path).Replace('\\', '/');
        foreach (var (old, moved) in ArchivedCheckoutMoves)
            if (relative == old || relative.StartsWith(old + "/", StringComparison.Ordinal))
                return Path.Combine(Path.GetFullPath(root), (moved + relative[old.Length..]).Replace('/', Path.DirectorySeparatorChar));
        return path;
    }
    internal static string PackageLinkPath(string root, string source, string target, PackageMap map)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(source)).Replace('\\', '/');
        var packaged = Path.Combine(Path.GetFullPath(root), map.ToPackage(relative).Replace('/', Path.DirectorySeparatorChar));
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(packaged)!, target));
    }
    internal static string CheckoutPath(string root, string path, PackageMap map) => !Within(root, path) ? path
        : Path.Combine(Path.GetFullPath(root),
            map.ToSource(Path.GetRelativePath(Path.GetFullPath(root), path).Replace('\\', '/')).Replace('/', Path.DirectorySeparatorChar));
    private static bool Within(string root, string path) => path.Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static IEnumerable<string> Documents(string root)
    {
        // Prune excluded build folders before traversal; their temporary ACLs are not source inputs.
        var directories = new Stack<string>();
        directories.Push(root);
        while (directories.TryPop(out var directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.md")) yield return file;
            foreach (var child in Directory.EnumerateDirectories(directory))
                if (!Skip.Contains(Path.GetFileName(child))) directories.Push(child);
        }
    }
    internal const string SamplesFolder = "content/reference/samples";
    internal const long MaxSampleBytes = 512 * 1024;

    /// <summary>
    /// Shipped samples are plain exports and their notes: no project archives, no links, no absolute paths, no author names.
    /// A link under the folder is refused rather than followed, so nothing outside it can count against or escape the size cap.
    /// </summary>
    internal static List<string> SampleContentErrors(string root)
    {
        var errors = new List<string>();
        var folder = Path.Combine(root, SamplesFolder);
        if (!Directory.Exists(folder)) return errors;
        long total = 0;
        var pending = new Stack<string>([folder]);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var child in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(root, child).Replace('\\', '/');
                var attributes = File.GetAttributes(child);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) { errors.Add("Sample contains a link or reparse point: " + relative); continue; }
                if (attributes.HasFlag(FileAttributes.Directory)) { pending.Push(child); continue; }
                var extension = Path.GetExtension(child).ToLowerInvariant();
                total += new FileInfo(child).Length;
                if (Regex.IsMatch(extension, @"\A\.(al|ap|zap)"))
                    errors.Add("Sample contains a TIA project or archive file: " + relative);
                else if (extension is not (".xml" or ".json" or ".md"))
                    errors.Add("Sample file type is not .xml, .json or .md: " + relative);
                else
                {
                    var text = File.ReadAllText(child);
                    if (Regex.IsMatch(text, @"(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\[A-Za-z0-9]|/(?:Users|home)/"))
                        errors.Add("Sample file contains an absolute path: " + relative);
                    if (Regex.IsMatch(text, @"<(?:Header)?Author>\s*[^<\s]|""(?:header)?author""\s*:\s*""[^""\s]|^\s*\**author\**\s*:",
                            RegexOptions.IgnoreCase | RegexOptions.Multiline))
                        errors.Add("Sample file names an author: " + relative);
                }
            }
        }
        if (total > MaxSampleBytes) errors.Add($"Samples total {total} bytes, above the {MaxSampleBytes}-byte cap");
        return errors;
    }
    internal static List<string> ForbiddenScripts(IEnumerable<string> names) => names.Distinct().Order(StringComparer.Ordinal).Where(p => Path.GetExtension(p).ToLowerInvariant() is ".ps1" or ".psm1" or ".bat" or ".cmd").Select(p => "Forbidden tracked script file: " + p).ToList();
    internal const string FormerRepositoryName = "TIA_Portal_" + "Openness_MCP";

    internal static IEnumerable<string> NonGitRepositoryNameFiles(string root, IEnumerable<string> names, DeliveryRules rules)
    {
        // An extracted tree has no index. Use its recorded package inventory or the checking checkout's
        // source inventory, plus the explicitly declared delivery files. Local notes can live beside either.
        var known = DeliveryRules.Strings(rules.Data["include"]!["files"]).Concat(DeliveryRules.Strings(rules.Data["requiredFiles"]))
            .ToHashSet(StringComparer.Ordinal);
        var inventory = Path.Combine(root, "manifest/release-file-hashes.json");
        if (File.Exists(inventory))
        {
            var files = JsonNode.Parse(File.ReadAllText(inventory))?["files"] as JsonObject
                ?? throw new ReleaseException("Missing files inventory in manifest/release-file-hashes.json");
            known.UnionWith(files.Select(entry => entry.Key));
        }
        else
        {
            var checkerRoot = Repository.FindRoot();
            if (Path.Exists(Path.Combine(checkerRoot, ".git")))
            {
                // The checker's inventory is in source paths; the extracted tree holds package paths.
                var sources = Repository.GitFiles(checkerRoot);
                known.UnionWith(sources);
                known.UnionWith(sources.Select(PackageMap.Load(checkerRoot).ToPackage));
            }
        }
        return names.Where(known.Contains);
    }

    internal static List<string> RepositoryNameErrors(string root, IEnumerable<string> names)
    {
        var changelog = Repository.ReadSource(Path.Combine(root, "CHANGELOG.md"));
        var headings = Regex.Matches(changelog, @"^## \[(?<version>" + ReleaseVersions.VersionPattern + @")\](?: - (?<date>\d{4}-\d{2}-\d{2})[ \t]*$)?",
            RegexOptions.Multiline);
        bool Published(Match heading) => PrereleaseNotes.Published(root, heading.Groups["version"].Value);
        // In packages and tag-less checkouts, dated release headings supply the missing publication evidence.
        static bool Dated(Match heading) => DateOnly.TryParseExact(heading.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _);
        var frozen = (HasTags(root) ? headings.SkipWhile(m => !Published(m))
            : headings.Where(m => Dated(m) || Published(m))).ToArray();
        var lastPublishedHeading = frozen.FirstOrDefault()?.Value;
        var publishedNotes = frozen.Select(m => PrereleaseNotes.NotesPath(m.Groups["version"].Value)).ToHashSet(StringComparer.Ordinal);
        // A qualified upstream source and a local checkout path can retain the name.
        // Anchor paths at a token boundary so a slash inside an HTTPS or SSH URL cannot hide a repository reference.
        const string localRoot = @"(?:[A-Z]:[\\/]|\\\\|~[\\/]|\.{1,2}[\\/]|/(?!/))";
        const string localPath = """(?<![\w./\\:@-])""" + localRoot + """(?:[^\s\/\\:"'`<>|]*[\\/])*""";
        const string quotedPath = """["'`]""" + localRoot + """(?:[^\/\\:"'`<>|\r\n]*[\\/])*""";
        const string windowsPath = """\b[A-Z]:[\\/](?:[^/\\:"'`<>|\r\n]*[\\/])*?""";
        var otherReferences = new Regex(@"(?:\b(?:bulaofen0036-coder|chin9933)/|" + localPath + "|" + quotedPath + "|" + windowsPath + ")"
            + FormerRepositoryName, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var errors = new List<string>();
        var map = PackageMap.Load(root);
        foreach (var name in names.Distinct().Order(StringComparer.Ordinal))
        {
            if (name.StartsWith("docs/archive/", StringComparison.Ordinal) || name.StartsWith("manifest/history/", StringComparison.Ordinal)
                || name.StartsWith("tests/Release/TiaMcp.ReleaseTool.Tests/Fixtures/PublishedReleaseNotes/", StringComparison.Ordinal)
                || map.ToPackage(name) is "templates/standards/tiamcp.basic/NOTICE.md" or "templates/standards/tiamcp.basic/sources.json"
                || Regex.IsMatch(name, @"^manifest/publication-[^/]+\.json$") || publishedNotes.Contains(name)) continue;
            var path = Path.Combine(root, name);
            if (!File.Exists(path)) continue;
            var content = name == "CHANGELOG.md" ? changelog : File.ReadAllText(path);
            if (!content.Contains(FormerRepositoryName, StringComparison.OrdinalIgnoreCase) || content.Contains('\0')) continue;
            bool inHistory = false;
            int number = 0;
            using var reader = new StringReader(content);
            while (reader.ReadLine() is { } line)
            {
                number++;
                if (name == "CHANGELOG.md" && lastPublishedHeading != null && line.StartsWith(lastPublishedHeading, StringComparison.Ordinal)) inHistory = true;
                if (inHistory && !line.StartsWith("[Unreleased]:", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.Contains(FormerRepositoryName, StringComparison.OrdinalIgnoreCase)
                    && otherReferences.Replace(line, "").Contains(FormerRepositoryName, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"{name}:{number}: retired repository name (use asckye/automation-engineering-workbench)");
            }
        }
        return errors;
    }

    private static bool HasTags(string root)
    {
        if (!Path.Exists(Path.Combine(root, ".git"))) return false;
        var result = ReviewChangeSet.Git("git", ["for-each-ref", "--count=1", "--format=%(refname)", "refs/tags/"], root);
        ProcessRunner.RequireSuccess(result, "read local tags");
        return result.StandardOutput.Length != 0;
    }

    internal static List<string> ProductNames(string root, IEnumerable<string> names)
    {
        string[] historical = ["manifest/contracts/", "manifest/history/", "manifest/publication-", "docs/releases/", "docs/archive/", "docs/development/evidence/",
            "content/reference/siemens-openness/", "content/reference/siemens-code-snippets/", "third_party/"];
        string[] evidence = ["CHANGELOG.md", "manifest/ecosystem-validation.json"];
        string[] extensions = [".cs", ".csproj", ".props", ".targets", ".ps1", ".psm1", ".py", ".md", ".json", ".yml", ".yaml", ".config", ".bat", ".cmd", ".sh", ".toml", ".xml", ".xaml", ".svg"];
        var oldEngine = "TiaMcp" + "Server"; var oldLauncher = "TiaMcp" + "Configurator";
        var pattern = new Regex(oldEngine + @"\.(?:exe|dll|deps\.json|runtimeconfig\.json)\b|" + oldLauncher + @"\.exe\b", RegexOptions.IgnoreCase);
        var identity = new Regex("(?:Get-Process|GetProcessesByName|InternalsVisibleTo|Assembly\\.Load|<AssemblyName>|-match).*(?:" + oldEngine + "|" + oldLauncher + ")(?:[\"'<)|])", RegexOptions.IgnoreCase);
        var errors = new List<string>();
        var map = PackageMap.Load(root);
        foreach (var name in names.Distinct().Order(StringComparer.Ordinal))
        {
            if (historical.Any(p => name.StartsWith(p, StringComparison.Ordinal)) || evidence.Contains(name) || name.Split('/').Any(Skip.Contains)) continue;
            if (pattern.IsMatch(name)) errors.Add("Retired product filename: " + name);
            if (!extensions.Contains(Path.GetExtension(name).ToLowerInvariant()) && name != ".gitignore") continue;
            var path = Path.Combine(root, name); if (!File.Exists(path)) continue;
            var cleanup = new HashSet<string>();
            if (map.ToPackage(name) == DeliveryRules.PolicyPath)
            {
                var rules = JsonNode.Parse(File.ReadAllText(path))!;
                cleanup = DeliveryRules.Strings(rules["exclude"]!["files"]).Intersect(DeliveryRules.Strings(rules["legacyCleanup"]!["files"])).ToHashSet();
            }
            var line = 0;
            foreach (var text in Repository.ReadSource(path).Split('\n'))
            {
                line++;
                if (cleanup.Count > 0) try { if (cleanup.Contains(JsonNode.Parse(text.Trim().TrimEnd(','))?.GetValue<string>() ?? "")) continue; } catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { }
                if (pattern.IsMatch(text) || identity.IsMatch(text)) errors.Add($"{name}:{line}: retired product reference");
            }
        }
        return errors;
    }
    internal static List<string> ChangelogErrors(string root)
    {
        var props = Repository.ReadSource(Path.Combine(root, ReleaseVersions.PropsPath));
        var release = Regex.Match(props, @"<TiaMcpRelease>([^<]+)</TiaMcpRelease>");
        var prerelease = Regex.Match(props, @"<TiaMcpPrerelease>([^<]*)</TiaMcpPrerelease>");
        var entry = ReleaseVersions.NewestChangelogEntry(Repository.ReadSource(Path.Combine(root, "CHANGELOG.md")));
        if (!release.Success || !entry.Success) return ["CHANGELOG.md or Version.props has no release version"];
        var label = TiaMcp.Versioning.ProductReleaseVersion.Compose(release.Groups[1].Value.Trim(), prerelease.Success ? prerelease.Groups[1].Value.Trim() : "");
        return label == entry.Groups["v"].Value ? [] : [$"Newest CHANGELOG entry {entry.Groups["v"].Value} differs from Version.props {label}; write the entry in the release commit (release command), keep drafts in docs/releases"];
    }
    // Claude Code resolves the plugin manifests against the mounted package root, so every relative path in them
    // (plugin.json skills/hooks/mcpServers, marketplace sources, hooks.json commands) must name a delivered package path.
    internal static List<string> PluginPathErrors(string root, DeliveryRules rules, PackageMap map)
    {
        var errors = new List<string>();
        const string PluginRoot = "${CLAUDE_PLUGIN_ROOT}/";
        string Relative(string file) => Path.GetRelativePath(Path.GetFullPath(root), file).Replace('\\', '/');
        bool Staged(string path)
        {
            if (path.StartsWith("runtime/", StringComparison.Ordinal)) return rules.Delivered(path); // built by prepare
            var full = Path.Combine(Path.GetFullPath(root), map.ToSource(path).Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full)) return map.ToPackage(Relative(full)) == path && rules.Delivered(path);
            return Directory.Exists(full) && Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)
                .Select(file => map.ToPackage(Relative(file)))
                .Any(package => package.StartsWith(path + "/", StringComparison.Ordinal) && rules.Delivered(package));
        }
        void Require(string label, string value)
        {
            var path = value.StartsWith(PluginRoot, StringComparison.Ordinal) ? value[PluginRoot.Length..]
                : value.StartsWith("./", StringComparison.Ordinal) ? value[2..] : value;
            path = path.TrimEnd('/');
            if (path.Length == 0) return; // the package root itself
            if (!DeliveryRules.PlainPath(path) || !Staged(path)) errors.Add($"{label}: {value} does not resolve inside the staged package");
        }
        IEnumerable<string> Values(JsonNode? node) => node switch
        {
            JsonValue value when value.TryGetValue<string>(out var text) => [text],
            JsonArray array => array.SelectMany(Values),
            _ => []
        };
        IEnumerable<string> Commands(string text) => Regex.Matches(text, Regex.Escape(PluginRoot) + @"[^""'\\\s]+").Select(match => match.Value);
        try
        {
            var plugin = JsonNode.Parse(File.ReadAllText(Path.Combine(root, ".claude-plugin/plugin.json")))!;
            foreach (var key in new[] { "skills", "hooks", "commands", "agents" })
                foreach (var value in Values(plugin[key])) Require("plugin.json " + key, value);
            foreach (var (name, server) in plugin["mcpServers"]?.AsObject() ?? new JsonObject())
                foreach (var command in Commands(server?.ToJsonString() ?? "")) Require("plugin.json mcpServers." + name, command);
            var marketplace = JsonNode.Parse(File.ReadAllText(Path.Combine(root, ".claude-plugin/marketplace.json")))!;
            foreach (var entry in marketplace["plugins"]?.AsArray() ?? [])
                foreach (var value in Values(entry?["source"])) Require("marketplace.json source", value);
            Require("hooks", "hooks/hooks.json");
            var hooks = File.ReadAllText(Path.Combine(root, map.ToSource("hooks/hooks.json")));
            foreach (var command in Commands(hooks)) Require("hooks.json command", command);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
        { errors.Add("Plugin paths: " + ex.Message); }
        return errors;
    }
    internal static List<string> PluginWriteGuardErrors(string root)
    {
        var errors = new List<string>();
        try
        {
            var plugin = JsonNode.Parse(File.ReadAllText(Path.Combine(root, ".claude-plugin/plugin.json")))!;
            string name = plugin["name"]!.GetValue<string>();
            string qualified = "mcp__" + Regex.Replace("plugin_" + name + "_tia-portal", "[^A-Za-z0-9_-]", "_") + "__WritePlcWebVars";
            string pattern = TiaMcp.WriteGuard.ToolNames.Pattern(name);
            var hooks = JsonNode.Parse(File.ReadAllText(Path.Combine(root, PackageMap.Load(root).ToSource("hooks/hooks.json"))))!;
            string matcher = hooks["hooks"]!["PreToolUse"]![0]!["matcher"]!.GetValue<string>();
            foreach (string tool in new[] { qualified, "mcp__tia-portal__WritePlcWebVars" })
                if (!Regex.IsMatch(tool, matcher) || !Regex.IsMatch(tool, pattern))
                    errors.Add("Plugin write guard does not cover " + tool);
            if (matcher != TiaMcp.WriteGuard.ToolNames.HookMatcher) errors.Add("Plugin hook matcher differs from WriteGuard's entry pattern");
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException or NullReferenceException)
        { errors.Add("Plugin write guard: " + ex.Message); }
        return errors;
    }
    internal static List<string> ArchiveErrors(string root)
    {
        var archive = Path.Combine(root, "manifest/history/contracts-v3");
        var errors = new List<string>();
        foreach (var category in new[] { "baseline", "responses" }) if (Directory.Exists(Path.Combine(root, "manifest/contracts", category))) errors.Add("Retired contract directory returned: manifest/contracts/" + category);
        try
        {
            var provenancePath = Path.Combine(archive, "provenance.json");
            if (FileHash.Sha256(provenancePath) != "53cd89d882e8668d5bf3fdb15d6e34b20758424552ccdbf0fbad33db5eba82ce") throw new ReleaseException("Contract archive provenance changed");
            var provenance = JsonNode.Parse(File.ReadAllText(provenancePath))!;
            var expected = new[] { "baseline", "responses" }
                .SelectMany(c => TiaFeatures.Releases.Where(r => CatalogJson.ArchiveKey(r) == r).Select(r => c + "/" + r + ".json")).ToHashSet();
            var records = provenance["files"]!.AsArray();
            if (records.Count != 16 || !expected.SetEquals(records.Select(r => r!["path"]!.GetValue<string>())) || provenance["readOnly"]?.ToJsonString() != "true") throw new ReleaseException("Contract archive provenance inventory/read-only rule changed");
            var inventory = expected.Concat(new[] { "README.md", "provenance.json" }).ToHashSet();
            var actual = Directory.EnumerateFiles(archive, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(archive, p).Replace('\\', '/')).ToHashSet();
            if (!inventory.SetEquals(actual)) errors.Add("Contract archive inventory differs: missing=" + string.Join(",", inventory.Except(actual)) + "; extra=" + string.Join(",", actual.Except(inventory)));
            foreach (var (name, hash) in records.Select(r => (r!["path"]!.GetValue<string>(), r["sha256"]!.GetValue<string>())).Append(("README.md", provenance["readmeSha256"]!.GetValue<string>())))
            {
                var path = Path.Combine(archive, name);
                if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) || FileHash.Sha256(path) != hash) errors.Add("Contract archive SHA-256 mismatch or missing file: " + name);
            }
        }
        catch (Exception ex) when (ex is IOException or ReleaseException or InvalidOperationException or System.Text.Json.JsonException) { errors.Add("Contract archive: " + ex.Message); }
        return errors;
    }
    internal static (int Count, List<string> Errors) Check(string root, bool noBinaries)
    {
        var rules = DeliveryRules.Load(root);
        var map = PackageMap.Load(root);
        var errors = ArchiveErrors(root).Concat(ChangelogErrors(root)).ToList();
        errors.AddRange(PluginWriteGuardErrors(root));
        errors.AddRange(PluginPathErrors(root, rules, map));
        errors.AddRange(SampleContentErrors(root));
        string[] Enumerate() => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')).ToArray();
        var git = File.Exists(Path.Combine(root, ".git")) || Directory.Exists(Path.Combine(root, ".git"));
        var names = git ? ProcessRunner.Run("git", ["ls-files", "--cached", "--others", "--exclude-standard", "-z"], root).StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries) : Enumerate();
        var tracked = git ? Repository.GitFiles(root) : names;
        // A master-side checker also validates tags predating the product rename.
        // Their bundled delivery policy and manifest are authoritative in package mode.
        var package = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "manifest/package-manifest.json")))!;
        errors.AddRange(ForbiddenScripts(tracked.Where(p => File.Exists(Path.Combine(root, p)))));
        errors.AddRange(ProductNames(root, names));
        errors.AddRange(RepositoryNameErrors(root, git ? tracked : NonGitRepositoryNameFiles(root, names, rules)));
        var count = 0;
        foreach (var source in Documents(root))
        {
            count++;
            var text = Regex.Replace(Repository.ReadSource(source), @"^```[^\n]*\n.*?^```\s*$", "", RegexOptions.Multiline | RegexOptions.Singleline);
            var relative = Path.GetRelativePath(root, source).Replace('\\', '/');
            foreach (Match match in Regex.Matches(text, "\\]\\((<[^>]+>|[^\\s)]+)(?:\\s+\"[^\"]*\")?\\)"))
            {
                var error = LocalTarget(root, source, match.Groups[1].Value, map, rules.Delivered);
                if (error is not null) errors.Add(relative + ": " + error);
                else if (rules.Delivered(map.ToPackage(relative)))
                {
                    var target = Uri.UnescapeDataString(match.Groups[1].Value.Trim('<', '>').Split('#', 2)[0]);
                    if (target.Length > 0 && !Regex.IsMatch(target, @"\A[\w+.-]+:") && !rules.Resource(Path.GetRelativePath(Path.GetFullPath(root), PackageLinkPath(root, source, target, map)).Replace('\\', '/'))) errors.Add(relative + ": shipped document links outside the delivery: " + target);
                }
                if (error is null && DocumentationLinks.AnchorError(source, match.Groups[1].Value,
                        file => ResolveLink(root, source, file, map, rules.Delivered).File) is { } anchorError)
                    errors.Add(relative + ": " + anchorError);
            }
        }
        void Required(string name, string label)
        {
            if (Prepare.GeneratedPaths.Contains(name, StringComparer.Ordinal)) return;
            var target = Path.GetFullPath(Path.Combine(root, map.ToSource(name)));
            if (!Within(root, target)) errors.Add(label + ": external path: " + name);
            else if (noBinaries && (name.EndsWith(".exe", StringComparison.Ordinal) || name == "runtime/tools/TiaMcp.Updater.exe.config" || name.StartsWith("runtime/", StringComparison.Ordinal))) return;
            else if (name is "runtime/tools/TiaMcp.Updater.exe" or "runtime/tools/TiaMcp.Updater.exe.config" && File.Exists(Path.Combine(root, "bin-build/updater", Path.GetFileName(name)))) return;
            else if (!File.Exists(target) && !Directory.Exists(target)) errors.Add(label + ": missing or external path: " + name);
        }
        foreach (var (key, value) in package["entrypoints"]!.AsObject())
        {
            if (key == "mcpServerArgs") { if (!JsonNode.DeepEquals(value, new JsonArray("--release-key", "21"))) errors.Add("package entry mcpServerArgs: expected the default release key"); continue; }
            var name = value!.GetValue<string>();
            Required(name, "package entry " + key);
        }
        Required(package["cli"]!["exe"]!.GetValue<string>(), "CLI");
        foreach (var name in DeliveryRules.Strings(rules.Data["include"]!["files"]).Union(DeliveryRules.Strings(rules.Data["requiredFiles"]))) Required(name, "delivery file");
        foreach (var prefix in DeliveryRules.Strings(rules.Data["include"]!["prefixes"])) if (!noBinaries || prefix != "runtime/") Required(prefix, "delivery folder");
        var blueprint = JsonNode.Parse(File.ReadAllText(Path.Combine(root, map.ToSource("templates/project-blueprints/full_plc_hmi_project.json"))))!;
        foreach (var name in DeliveryRules.Strings(blueprint["requiredBundleFiles"])) Required(name, "blueprint");
        var roster = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "manifest/tools-list.json")))!;
        var toolNames = roster["tools"]!.AsArray().Select(r => r!["name"]!.GetValue<string>()).ToArray();
        if (toolNames.Length != toolNames.Distinct().Count() || toolNames.Length != roster["toolCount"]!.GetValue<int>() || toolNames.Length != package["capabilities"]!["mcpToolCount"]!.GetValue<int>()) errors.Add("Tool inventory count/uniqueness differs from package metadata");
        foreach (var name in new[] { "manifest/history/contracts-v3/README.md", "manifest/history/contracts-v3/provenance.json" }
                .Concat(new[] { "baseline", "responses" }
                    .SelectMany(c => TiaFeatures.Releases.Where(r => CatalogJson.ArchiveKey(r) == r).Select(r => $"manifest/history/contracts-v3/{c}/{r}.json"))
                    .Concat(TiaFeatures.Releases.Select(r => $"manifest/contracts/v4/baseline/{r}.json"))))
            Required(name, "contract snapshot");
        foreach (var kind in RatchetChecks.Baselines.Keys)
            if (RatchetChecks.Run(root, Options.Parse(["-Kind", kind], new HashSet<string>())) != 0) errors.Add(kind + " baseline check failed (see diagnostics above)");
        if (BundleLayoutChecks.Run(root) != 0) errors.Add("Bundle-layout resource check failed (see diagnostics above)");
        return (count, errors);
    }
    internal static int Run(string root, Options options)
    {
        var source = Path.Combine(root, "docs/README.md");
        if (LocalTarget(root, source, "../README.md") is not null || LocalTarget(root, source, "../__missing_repository_check__.md") is null || LocalTarget(root, source, "../../../__outside__.md") is null) throw new ReleaseException("Repository link sentinel failed", 2);
        var result = Check(root, options.Has("NoBinaries"));
        return SourceCheck.Report("Repository check", result.Errors, $"Checked {result.Count} Markdown files and repository entrypoints.");
    }
}
