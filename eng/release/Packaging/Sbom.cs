using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool;

/// <summary>What one SBOM describes: a stage that passed the inventory check, and the ZIP made from it.</summary>
internal sealed record SbomInput(string Root, string Stage, string Version, string ZipName, string ZipSha256, DateTimeOffset CommitDate,
    string PackagesFolder);

/// <summary>
/// Builds the CycloneDX SBOM from the shipped files: .deps.json for the .NET programs, project.assets.json for the .NET Framework
/// workers, the bundled .NET and Python pins, and UPSTREAM.json of every vendored source. Equal inputs give equal bytes.
/// </summary>
internal static class Sbom
{
    internal const string Extension = ".cdx.json";
    internal const string SpecVersion = "1.5";
    private const string PropertyPrefix = "automation-engineering-workbench:";
    internal const string NoticesPath = "docs/licenses/THIRD-PARTY-NOTICES.md";
    private const string DotnetFolder = "runtime/dotnet/";
    private const string DecoderFolder = "runtime/decoder-python/";
    private const string DotnetLicense = "Microsoft Software License Terms - Microsoft .NET Library";
    private const string NoticesComponent = "组件与版本";
    private const string NoticesLicense = "许可证";
    // The only Siemens binary that may ship: the MIT-licensed NuGet package. Everything else belongs to a TIA Portal installation.
    private static readonly string[] SiemensBinaries = ["Siemens.Simatic.S7.Webserver.API.dll"];
    // Identifiers from https://spdx.org/licenses/ that permissive components use; add one here after checking that list.
    private static readonly HashSet<string> SpdxIds = new(StringComparer.Ordinal)
    {
        "0BSD", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "BSL-1.0", "ISC", "MIT", "MIT-0", "MS-PL", "PSF-2.0", "Python-2.0", "Unlicense", "Zlib"
    };
    private static readonly string[] OwnBinaries = ["TiaMcp.", "TiaOpenness."];
    private static readonly string[] BinaryExtensions = [".dll", ".exe", ".pyd"];
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record Component(string Type, string Name, string Version, string Purl, string? License, string? Group = null,
        string? Sha512 = null, string? Description = null, JsonObject? Reference = null, string? ContentHash = null)
    {
        internal SortedSet<string> Files { get; } = new(StringComparer.Ordinal);
    }

    internal static string PathFor(string zip) => Path.ChangeExtension(zip, Extension);

    internal static PreparedPackage Write(PrepareContext context, PreparedPackage package)
    {
        var path = PathFor(package.ZipPath);
        File.WriteAllText(path, Build(Input(context.Root, context.Version, package.ZipPath, package.Sha256, "HEAD")));
        return package with { SbomSha256 = FileHash.Sha256(path) };
    }

    /// <summary>check-sbom: rebuilds the prepared candidate's SBOM from the kept stage and compares the bytes.</summary>
    internal static int Check(string root, Options options)
    {
        var version = options.Get("Version") ?? throw new ReleaseException("-Version is required");
        var candidate = PreparedCandidate.Read(root, Path.Combine(root, "bin-build/prepared", version, "candidate.json"), version);
        candidate.VerifyAsync(CancellationToken.None).GetAwaiter().GetResult();
        var expected = Build(Input(root, version, candidate.Zip, candidate.Digest, candidate.Commit));
        if (File.ReadAllText(candidate.Sbom) != expected)
            throw new ReleaseException("SBOM differs from the prepared package: " + candidate.Sbom);
        Console.WriteLine($"check-sbom: passed; {JsonNode.Parse(expected)!["components"]!.AsArray().Count} components, {Path.GetFileName(candidate.Sbom)}");
        return 0;
    }

    private static SbomInput Input(string root, string version, string zip, string sha256, string commit)
    {
        var date = ProcessRunner.Run("git", ["show", "-s", "--format=%cI", commit], root);
        ProcessRunner.RequireSuccess(date, "Read release commit date");
        var stage = Path.Combine(Path.GetDirectoryName(zip)!, Path.GetFileNameWithoutExtension(zip));
        if (Prepare.InventoryErrors(stage) is { Count: > 0 } errors) throw new ReleaseException(string.Join("\n", errors));
        return new(root, stage, version, Path.GetFileName(zip), sha256,
            DateTimeOffset.Parse(date.StandardOutput.Trim(), CultureInfo.InvariantCulture), Prepare.NuGetPackages);
    }

    internal static string Build(SbomInput input)
    {
        var files = ReadJson(Path.Combine(input.Stage, Prepare.InventoryPath))["files"]!.AsArray()
            .ToDictionary(row => (string)row!["path"]!, row => (string)row!["sha256"]!, StringComparer.Ordinal);
        var sources = files.Keys.ToDictionary(path => path, path => Path.Combine(input.Stage, path), StringComparer.Ordinal);
        var siemens = files.Keys.Where(IsForbiddenSiemensBinary).Order(StringComparer.Ordinal).ToArray();
        if (siemens.Length != 0) throw new ReleaseException("Siemens binaries outside the allow list must not ship: " + string.Join(", ", siemens));

        RequireDotnetLicense(sources);
        var components = Components(input.Root, sources, input.PackagesFolder);

        var attributed = components.Values.SelectMany(component => component.Files).ToHashSet(StringComparer.Ordinal);
        var rest = files.Keys.Where(path => BinaryExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
            && !attributed.Contains(path)).Order(StringComparer.Ordinal).ToArray();
        var unknown = rest.Where(path => !OwnBinaries.Any(prefix => Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        if (unknown.Length != 0) throw new ReleaseException("Shipped binaries without a known component: " + string.Join(", ", unknown));

        JsonArray FileComponents(IEnumerable<string> paths) => new(paths.Select(path => (JsonNode)new JsonObject
        {
            ["type"] = "file", ["name"] = path, ["hashes"] = Hashes("SHA-256", files[path])
        }).ToArray());
        var productPurl = $"pkg:github/asckye/automation-engineering-workbench@v{input.Version}";
        var document = new JsonObject
        {
            ["$schema"] = $"http://cyclonedx.org/schema/bom-{SpecVersion}.schema.json",
            ["bomFormat"] = "CycloneDX", ["specVersion"] = SpecVersion,
            ["serialNumber"] = SerialNumber(input.ZipSha256), ["version"] = 1,
            ["metadata"] = new JsonObject
            {
                ["timestamp"] = input.CommitDate.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["tools"] = new JsonObject
                {
                    ["components"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "application", ["name"] = "TiaMcp.ReleaseTool", ["version"] = input.Version
                    })
                },
                ["component"] = new JsonObject
                {
                    ["type"] = "application", ["bom-ref"] = productPurl, ["name"] = "Automation Engineering Workbench", ["version"] = input.Version,
                    ["description"] = input.ZipName + "; the hash is the SHA-256 of this ZIP.",
                    ["hashes"] = Hashes("SHA-256", input.ZipSha256), ["licenses"] = new JsonArray(LicenseJson("MIT")), ["purl"] = productPurl,
                    ["components"] = FileComponents(rest)
                },
                ["properties"] = new JsonArray(
                    Property("siemens-tia-portal-assemblies", "Not shipped and not listed as components (checked against the package file inventory). "
                        + "Openness is loaded from the user's own TIA Portal installation. Siemens components in this list are MIT-licensed open source."),
                    Property("file-inventory", Prepare.InventoryPath + " in the ZIP records the SHA-256 of every other shipped file."))
            },
            ["components"] = new JsonArray(components.Values
                .Select(component => (JsonNode)ComponentJson(component, FileComponents(component.Files))).ToArray()),
            ["dependencies"] = new JsonArray(new JsonObject
            {
                ["ref"] = productPurl, ["dependsOn"] = new JsonArray(components.Keys.Select(purl => (JsonNode)JsonValue.Create(purl)).ToArray())
            })
        };
        return document.ToJsonString(Format) + "\n";
    }

    /// <summary>prepare, before the ZIP: the staged components agree with the third-party notices.</summary>
    internal static void RequireNotices(string root, string stage, string? packages = null)
    {
        var sources = Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(stage, path).Replace('\\', '/'), StringComparer.Ordinal);
        RequireDotnetLicense(sources);
        Components(root, sources, packages ?? Prepare.NuGetPackages);
    }

    /// <summary>check-notices: the same comparison over the Release outputs of a merge-check build, which needs no package.</summary>
    internal static int CheckNotices(string root, string? packages = null)
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string output, string packaged)
        {
            var folder = Path.Combine(root, output);
            if (!Directory.Exists(folder)) throw new ReleaseException("Build output is missing: " + output + ". Run merge-check, which builds it.");
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                sources[packaged + Path.GetRelativePath(folder, file).Replace('\\', '/')] = file;
        }
        foreach (var release in TiaReleaseMatrix.Releases(root))
        {
            Add(ProjectOutputs.FoundationHost, $"runtime/v{release.Key}/");
            Add(ProjectOutputs.PlcWorker(release.Key), $"runtime/v{release.Key}/worker/");
        }
        foreach (var (project, packaged) in BuiltPrograms)
            Add(project == UpdaterProject ? UpdaterOutput : ProjectOutputs.Directory(Path.GetFileNameWithoutExtension(project), "Release"), packaged);
        Add(DecoderFolder.TrimEnd('/'), DecoderFolder);
        Console.WriteLine($"check-notices: passed; {Components(root, sources, packages ?? Prepare.NuGetPackages).Count} components agree with {NoticesPath}");
        return 0;
    }

    /// <summary>The .NET programs besides the hosts, and their package folders.</summary>
    internal static readonly (string Project, string Packaged)[] BuiltPrograms =
    [
        (BundleLayoutChecks.GuiProject, "runtime/studio/"),
        ("src/Tooling/WriteGuard/TiaMcp.WriteGuard.csproj", "runtime/tools/"),
        ("src/Tooling/PluginLauncher/TiaMcp.PluginLauncher.csproj", "runtime/tools/"),
        (UpdaterProject, "runtime/tools/")
    ];

    private const string UpdaterProject = "src/Tooling/Updater/TiaMcp.Updater.csproj";
    // The updater project sets its own output folder.
    internal const string UpdaterOutput = "bin-build/updater";

    // Every shipped component by purl. sources maps package paths to files on disk. Throws when the notices differ.
    private static SortedDictionary<string, Component> Components(string root, Dictionary<string, string> sources, string packages)
    {
        var components = new SortedDictionary<string, Component>(StringComparer.Ordinal);
        Component Add(Component component)
        {
            components.TryAdd(component.Purl, component);
            return components[component.Purl];
        }
        var notices = NoticeLicenses(File.ReadAllText(Path.Combine(root, NoticesPath)));
        AddNuGetPackages(root, sources, packages, notices, Add);
        AddBundledDotnet(root, sources, Add);
        AddDecoderPython(sources, Add);
        AddVendoredSources(root, sources, Add);
        RequireMatchingNotices(components.Values, notices);
        return components;
    }

    private static bool IsForbiddenSiemensBinary(string path) => BinaryExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
        && Path.GetFileName(path).StartsWith("Siemens.", StringComparison.OrdinalIgnoreCase)
        && !SiemensBinaries.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

    // An RFC 9562 version 8 UUID from the ZIP hash, so the same package always has the same serial number.
    private static string SerialNumber(string sha256) =>
        $"urn:uuid:{sha256[..8]}-{sha256[8..12]}-8{sha256[13..16]}-8{sha256[17..20]}-{sha256[20..32]}";

    private static JsonObject ComponentJson(Component component, JsonArray files)
    {
        var json = new JsonObject { ["type"] = component.Type, ["bom-ref"] = component.Purl };
        if (component.Group != null) json["group"] = component.Group;
        json["name"] = component.Name;
        json["version"] = component.Version;
        if (component.Description != null) json["description"] = component.Description;
        if (component.Sha512 != null) json["hashes"] = Hashes("SHA-512", component.Sha512);
        json["licenses"] = new JsonArray(LicenseJson(component.License!));
        json["purl"] = component.Purl;
        if (component.Reference != null) json["externalReferences"] = new JsonArray(component.Reference);
        var properties = new JsonArray();
        if (component.ContentHash != null) properties.Add((JsonNode)Property("nuget-content-hash-sha512", component.ContentHash));
        if (files.Count != 0) json["components"] = files;
        else properties.Add((JsonNode)Property("delivery", "Compiled or embedded into the product's own files; no separate file ships."));
        if (properties.Count != 0) json["properties"] = properties;
        return json;
    }

    // The .NET programs carry .deps.json. The net48 workers and updater do not, so their packages come from the restore result of the same build.
    private static void AddNuGetPackages(string root, Dictionary<string, string> files, string packages,
        IReadOnlyDictionary<string, string> notices, Func<Component, Component> add)
    {
        void AddLibraries(JsonNode graph, IEnumerable<JsonNode?> targets, string folder)
        {
            foreach (var (identity, assets) in targets.SelectMany(target => target!.AsObject()))
            {
                var library = graph["libraries"]?[identity];
                if ((string?)library?["type"] != "package") continue;
                var shipped = AssetPaths(assets!.AsObject(), folder).Where(files.ContainsKey).ToArray();
                if (shipped.Length == 0) continue;
                var split = identity.Split('/');
                // NuGet's content hash leaves out the package signature, so it is not the hash of the .nupkg file.
                var content = (string)library["sha512"]!;
                add(new("library", split[0], split[1], $"pkg:nuget/{split[0]}@{split[1]}",
                    NuGetLicense(packages, split[0], split[1], notices), Sha512: NuGetPackageHash(packages, split[0], split[1]),
                    ContentHash: content.StartsWith("sha512-", StringComparison.Ordinal) ? content[7..] : content)).Files.UnionWith(shipped);
            }
        }
        foreach (var path in files.Keys.Where(path => path.EndsWith(".deps.json", StringComparison.Ordinal)
                     && !path.StartsWith(DotnetFolder, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var deps = ReadJson(files[path]);
            AddLibraries(deps, [deps["targets"]![(string)deps["runtimeTarget"]!["name"]!]], path[..(path.LastIndexOf('/') + 1)]);
        }
        void AddRestored(string project, string folder)
        {
            var assets = ReadJson(Path.Combine(root, ProjectOutputs.ArtifactsFolder, ProjectOutputs.IntermediateFolder, project, "project.assets.json"));
            AddLibraries(assets, assets["targets"]!.AsObject().Select(target => target.Value), folder);
        }
        foreach (var release in TiaReleaseMatrix.Releases(root))
            AddRestored(ProjectOutputs.ReleaseProjectName("TiaMcp.PlcWorker", release.Key), $"runtime/v{release.Key}/worker/");
        AddRestored("TiaMcp.Updater", "runtime/tools/");
    }

    private static IEnumerable<string> AssetPaths(JsonObject assets, string folder)
    {
        foreach (var kind in new[] { "runtime", "runtimeTargets" })
            foreach (var (asset, _) in assets[kind]?.AsObject() ?? [])
            {
                yield return folder + asset;
                yield return folder + Path.GetFileName(asset);
            }
        foreach (var (asset, row) in assets["resources"] as JsonObject ?? [])
            yield return folder + (string?)row?["locale"] + "/" + Path.GetFileName(asset);
    }

    private static string NuGetFile(string packages, string id, string version, string name)
    {
        var path = Path.Combine(packages, id.ToLowerInvariant(), version.ToLowerInvariant(), name.ToLowerInvariant());
        return File.Exists(path) ? path : throw new ReleaseException("Restored NuGet package file is missing: " + path);
    }

    // NuGet writes the SHA-512 of the downloaded .nupkg next to it.
    private static string NuGetPackageHash(string packages, string id, string version) => Convert.ToHexStringLower(Convert.FromBase64String(
        File.ReadAllText(NuGetFile(packages, id, version, $"{id}.{version}.nupkg.sha512")).Trim()));

    // The package's own licence expression, else the row of the third-party notices.
    private static string? NuGetLicense(string packages, string id, string version, IReadOnlyDictionary<string, string> notices)
    {
        var license = XDocument.Load(NuGetFile(packages, id, version, id + ".nuspec")).Descendants()
            .FirstOrDefault(node => node.Name.LocalName == "license" && (string?)node.Attribute("type") == "expression");
        return license?.Value.Trim() ?? notices.GetValueOrDefault(id + " " + version);
    }

    /// <summary>"name version" to licence, from every notices table with adjacent 组件与版本 and 许可证 columns. Text from "（" on is a remark.</summary>
    internal static SortedDictionary<string, string> NoticeLicenses(string text)
    {
        static string Cell(string value) => value.Split('（')[0].Replace("`", "", StringComparison.Ordinal).Trim();
        var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
        int column = -1;
        foreach (var line in text.Split('\n').Select(line => line.Trim()))
        {
            if (!line.StartsWith('|')) { column = -1; continue; }
            var cells = line.Trim('|').Split('|').Select(Cell).ToArray();
            int header = Array.IndexOf(cells, NoticesComponent);
            if (header >= 0 && cells.ElementAtOrDefault(header + 1) == NoticesLicense) column = header;
            else if (column >= 0 && cells.Any(cell => cell.Trim('-', ':').Length != 0)
                     && (cells.ElementAtOrDefault(column + 1) is not { Length: > 0 } license || !rows.TryAdd(cells[column], license)))
                throw new ReleaseException($"Incomplete or duplicate component row in {NoticesPath}: {line}");
        }
        return rows;
    }

    private static void RequireMatchingNotices(IEnumerable<Component> components, SortedDictionary<string, string> notices)
    {
        var shipped = components.ToDictionary(component => component.Name + " " + component.Version, component => component.License, StringComparer.Ordinal);
        var errors = shipped.Where(row => row.Value == null || notices.GetValueOrDefault(row.Key) != row.Value)
            .Select(row => row.Value == null ? row.Key + ": no licence in the package or the notices"
                : $"{row.Key}: shipped under {row.Value}, recorded as {notices.GetValueOrDefault(row.Key) ?? "nothing"}")
            .Concat(notices.Keys.Where(key => !shipped.ContainsKey(key)).Select(key => key + ": recorded but not shipped")).ToArray();
        if (errors.Length != 0) throw new ReleaseException(NoticesPath + " differs from the shipped components:\n  " + string.Join("\n  ", errors));
    }

    // Only the source code is MIT; Microsoft's Windows binaries carry their own terms. A changed text needs a new DotnetLicense.
    private static void RequireDotnetLicense(Dictionary<string, string> files)
    {
        if (!files.TryGetValue(DotnetFolder + "LICENSE.txt", out var terms) || !File.ReadLines(terms).Take(2).Select(line => line.Trim())
                .SequenceEqual(["MICROSOFT SOFTWARE LICENSE TERMS", "MICROSOFT .NET LIBRARY"]))
            throw new ReleaseException(DotnetFolder + "LICENSE.txt is not the Microsoft .NET Library licence");
    }

    private static void AddBundledDotnet(string root, Dictionary<string, string> files, Func<Component, Component> add)
    {
        const string desktop = "windowsdesktop-runtime";
        var pin = ReadJson(Path.Combine(root, "eng/bundled-dotnet.json"));
        string version = (string)pin["version"]!, suffix = $"-{version}-{(string)pin["rid"]!}.zip";
        foreach (var archive in pin["archives"]!.AsArray())
        {
            string name = ((string)archive!["name"]!).Replace(suffix, "", StringComparison.Ordinal), sha512 = (string)archive["sha512"]!;
            add(new("framework", name, version, $"pkg:generic/{name}@{version}?arch=x64&os=windows", DotnetLicense, "Microsoft", sha512,
                    "Microsoft .NET runtime, unpacked unchanged from " + (string)archive["name"]! + "; the SHA-512 is that of the archive.",
                    Reference("distribution", (string)archive["url"]!)))
                .Files.UnionWith(files.Keys.Where(path => path.StartsWith(DotnetFolder, StringComparison.Ordinal)
                    && path.StartsWith(DotnetFolder + "shared/Microsoft.WindowsDesktop.App/", StringComparison.Ordinal) == (name == desktop)));
        }
    }

    private static void AddDecoderPython(Dictionary<string, string> files, Func<Component, Component> add)
    {
        const string vcRuntime = DecoderFolder + "vcruntime140.dll";
        var version = (string)ReadJson(files.GetValueOrDefault(DecoderFolder + "runtime.json") ?? DecoderFolder + "runtime.json")["version"]!;
        add(new("platform", "cpython", version, $"pkg:generic/python@{version}?arch=x64&os=windows", "PSF-2.0",
                "Python Software Foundation",
                Description: "Reduced CPython runtime of the SimaticML decoder. Terms of the bundled Expat, zlib and other parts are in "
                    + DecoderFolder + "THIRD-PARTY-LICENSES.html.", Reference: Reference("website", "https://www.python.org/")))
            .Files.UnionWith(files.Keys.Where(path => path.StartsWith(DecoderFolder, StringComparison.Ordinal) && path != vcRuntime));
        if (!files.TryGetValue(vcRuntime, out var library)) return;
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(library);
        var vcVersion = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
        add(new("library", "vcruntime140", vcVersion, $"pkg:generic/vcruntime140@{vcVersion}?arch=x64&os=windows",
            "Microsoft Distributable Code", "Microsoft", Description: "Microsoft Visual C++ runtime shipped with CPython.")).Files.Add(vcRuntime);
    }

    private static void AddVendoredSources(string root, Dictionary<string, string> files, Func<Component, Component> add)
    {
        foreach (var (source, packaged) in new[] { ("third_party", "third_party"), ("content/reference", "reference") })
            foreach (var path in Directory.EnumerateDirectories(Path.Combine(root, source))
                         .Select(folder => Path.Combine(folder, "UPSTREAM.json")).Where(File.Exists).Order(StringComparer.Ordinal))
            {
                var upstream = ReadJson(path);
                string folder = Path.GetFileName(Path.GetDirectoryName(path))!, commit = (string)upstream["commit"]!,
                    repository = (string)upstream["repository"]!;
                var names = new Uri(repository).AbsolutePath.Trim('/').Split('/');
                add(new("library", names[1], commit, $"pkg:github/{names[0].ToLowerInvariant()}/{names[1].ToLowerInvariant()}@{commit}",
                        (string)upstream["license"]!, names[0], Reference: Reference("vcs", repository)))
                    .Files.UnionWith(files.Keys.Where(file => file.StartsWith($"{packaged}/{folder}/", StringComparison.Ordinal)
                        || Path.GetFileName(file) == folder + ".dll"));
            }
    }

    private static JsonNode ReadJson(string path) => File.Exists(path)
        ? JsonNode.Parse(File.ReadAllText(path))! : throw new ReleaseException("SBOM source is missing: " + path);

    private static JsonArray Hashes(string algorithm, string content) => new(new JsonObject { ["alg"] = algorithm, ["content"] = content });
    private static JsonObject Property(string name, string value) => new() { ["name"] = PropertyPrefix + name, ["value"] = value };
    private static JsonObject Reference(string type, string url) => new() { ["type"] = type, ["url"] = url };

    // A known SPDX identifier, or an expression made of them; any other text is a licence name.
    internal static JsonObject LicenseJson(string text)
    {
        if (SpdxIds.Contains(text)) return new() { ["license"] = new JsonObject { ["id"] = text } };
        var ids = Regex.Split(text, " (?:AND|OR) ").Select(part => part.Trim('(', ')')).ToArray();
        return ids.Length > 1 && ids.All(SpdxIds.Contains) ? new() { ["expression"] = text }
            : new() { ["license"] = new JsonObject { ["name"] = text } };
    }
}

/// <summary>The machine-generated part of each language section of the release body: SBOM file and vulnerability-scan result.</summary>
internal static class ReleaseEvidence
{
    internal const string Begin = "<!-- generated:release-evidence:begin -->";
    internal const string End = "<!-- generated:release-evidence:end -->";
    private const string Criteria = "../manuals/validation.md#安全规则和漏洞扫描";
    private static readonly string[] Severities = ["critical", "high", "moderate", "low"];

    /// <summary>Summarizes a passed check-vulnerable-packages report; one advisory of one package version counts once.</summary>
    internal static JsonObject Scan(string reportPath)
    {
        if (!File.Exists(reportPath)) throw new ReleaseException("Missing vulnerability scan report: " + reportPath);
        var report = JsonNode.Parse(File.ReadAllText(reportPath))!;
        if ((string?)report["status"] != "passed") throw new ReleaseException("Vulnerability scan did not pass: " + reportPath);
        var scan = new JsonObject { ["status"] = "passed", ["utc"] = (string?)report["utc"], ["source"] = (string?)report["source"] };
        foreach (var severity in Severities)
            scan[severity] = report["findings"]!.AsArray().Where(row => (string?)row!["kind"] == "vulnerability-" + severity)
                .Select(row => (string?)row!["message"]).Distinct(StringComparer.Ordinal).Count();
        return scan;
    }

    /// <summary>Adds the block to the end of both language sections. The criteria link is relative to docs/releases, like the notes' own links.</summary>
    internal static string Insert(string notes, PreparedCandidate package)
    {
        var scan = package.Candidate["vulnerabilityScan"] as JsonObject
            ?? throw new ReleaseException("candidate.json has no vulnerability scan result; run prepare again");
        var date = DateTimeOffset.Parse((string)scan["utc"]!, CultureInfo.InvariantCulture).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string source = (string)scan["source"]!, name = Path.GetFileName(package.Sbom);
        int Count(string severity) => scan[severity]!.GetValue<int>();
        var counts = string.Join(", ", Severities.Select(severity => char.ToUpperInvariant(severity[0]) + severity[1..] + " " + Count(severity)));
        bool approved = Count("critical") + Count("high") != 0;
        string Block(string sbom, string result) => $"\n\n{Begin}\n{sbom}\n\n{result}\n{End}\n";
        int split = PrereleaseNotes.RequireLanguages(notes);
        return notes[..split].TrimEnd() + Block(
                $"SBOM（CycloneDX {Sbom.SpecVersion}）：`{name}`，SHA-256 `{package.SbomDigest}`。",
                $"NuGet 依赖扫描：{date}（UTC），来源 `{source}`，结果为通过。公告数：{counts}。"
                    + (approved ? "其中 High/Critical 均经维护者逐项批准。" : "")
                    + $"扫描不覆盖随包的 .NET 和 Python 运行时及第三方源码。[阻断规则]({Criteria})。")
            + "\n" + notes[split..].TrimEnd() + Block(
                $"SBOM (CycloneDX {Sbom.SpecVersion}): `{name}`, SHA-256 `{package.SbomDigest}`.",
                $"NuGet dependency scan: {date} (UTC), source `{source}`, result: passed. Advisories: {counts}."
                    + (approved ? " The maintainer approved each High/Critical advisory." : "")
                    + $" The scan does not cover the bundled .NET and Python runtimes or the vendored sources. [Blocking criteria (Chinese)]({Criteria}).");
    }
}
