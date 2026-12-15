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
    private const string NoticesPath = "docs/licenses/THIRD-PARTY-NOTICES.md";
    private const string DotnetFolder = "runtime/dotnet/";
    private const string DecoderFolder = "runtime/decoder-python/";
    private static readonly string[] OwnBinaries = ["TiaMcp.", "TiaOpenness."];
    private static readonly string[] BinaryExtensions = [".dll", ".exe", ".pyd"];
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record Component(string Type, string Name, string Version, string Purl, string? Group = null, JsonObject? License = null,
        string? Sha512 = null, string? Description = null, JsonObject? Reference = null)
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
        var siemens = files.Keys.Where(IsTiaPortalAssembly).Order(StringComparer.Ordinal).ToArray();
        if (siemens.Length != 0) throw new ReleaseException("Siemens TIA Portal assemblies must not ship: " + string.Join(", ", siemens));

        var components = new SortedDictionary<string, Component>(StringComparer.Ordinal);
        Component Add(Component component)
        {
            components.TryAdd(component.Purl, component);
            return components[component.Purl];
        }
        AddNuGetPackages(input, files, Add);
        AddBundledDotnet(input, files, Add);
        AddDecoderPython(input, files, Add);
        AddVendoredSources(input, files, Add);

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
            ["bomFormat"] = "CycloneDX", ["specVersion"] = SpecVersion, ["version"] = 1,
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
                    ["hashes"] = Hashes("SHA-256", input.ZipSha256), ["licenses"] = new JsonArray(License("MIT")), ["purl"] = productPurl,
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

    private static bool IsTiaPortalAssembly(string path) => Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(path).StartsWith("Siemens.Engineering", StringComparison.OrdinalIgnoreCase);

    private static JsonObject ComponentJson(Component component, JsonArray files)
    {
        var json = new JsonObject { ["type"] = component.Type, ["bom-ref"] = component.Purl };
        if (component.Group != null) json["group"] = component.Group;
        json["name"] = component.Name;
        json["version"] = component.Version;
        if (component.Description != null) json["description"] = component.Description;
        if (component.Sha512 != null) json["hashes"] = Hashes("SHA-512", component.Sha512);
        if (component.License != null) json["licenses"] = new JsonArray(component.License);
        json["purl"] = component.Purl;
        if (component.Reference != null) json["externalReferences"] = new JsonArray(component.Reference);
        if (files.Count != 0) json["components"] = files;
        else json["properties"] = new JsonArray(Property("delivery", "Compiled or embedded into the product's own files; no separate file ships."));
        return json;
    }

    // The .NET programs carry .deps.json. The net48 workers do not, so their packages come from the restore result of the same build.
    private static void AddNuGetPackages(SbomInput input, Dictionary<string, string> files, Func<Component, Component> add)
    {
        var notices = File.ReadAllText(Path.Combine(input.Root, NoticesPath));
        void AddLibraries(JsonNode graph, IEnumerable<JsonNode?> targets, string folder)
        {
            foreach (var (identity, assets) in targets.SelectMany(target => target!.AsObject()))
            {
                var library = graph["libraries"]?[identity];
                if ((string?)library?["type"] != "package") continue;
                var shipped = AssetPaths(assets!.AsObject(), folder).Where(files.ContainsKey).ToArray();
                if (shipped.Length == 0) continue;
                var split = identity.Split('/');
                var sha512 = (string)library["sha512"]!;
                add(new("library", split[0], split[1], $"pkg:nuget/{split[0]}@{split[1]}",
                    License: NuGetLicense(input.PackagesFolder, split[0], split[1], notices),
                    Sha512: Convert.ToHexStringLower(Convert.FromBase64String(sha512.StartsWith("sha512-", StringComparison.Ordinal) ? sha512[7..] : sha512))))
                    .Files.UnionWith(shipped);
            }
        }
        foreach (var path in files.Keys.Where(path => path.EndsWith(".deps.json", StringComparison.Ordinal)
                     && !path.StartsWith(DotnetFolder, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var deps = ReadJson(Path.Combine(input.Stage, path));
            AddLibraries(deps, [deps["targets"]![(string)deps["runtimeTarget"]!["name"]!]], path[..(path.LastIndexOf('/') + 1)]);
        }
        foreach (var release in TiaReleaseMatrix.Releases(input.Root))
        {
            var assets = ReadJson(Path.Combine(input.Root, ProjectOutputs.ArtifactsFolder, ProjectOutputs.IntermediateFolder,
                ProjectOutputs.ReleaseProjectName("TiaMcp.PlcWorker", release.Key), "project.assets.json"));
            AddLibraries(assets, assets["targets"]!.AsObject().Select(target => target.Value), $"runtime/v{release.Key}/worker/");
        }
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

    // The package's own licence expression, else the row of the third-party notices.
    private static JsonObject? NuGetLicense(string packages, string id, string version, string notices)
    {
        var nuspec = Path.Combine(packages, id.ToLowerInvariant(), version.ToLowerInvariant(), id.ToLowerInvariant() + ".nuspec");
        if (!File.Exists(nuspec)) throw new ReleaseException("Restored NuGet package is missing: " + nuspec);
        var license = XDocument.Load(nuspec).Descendants()
            .FirstOrDefault(node => node.Name.LocalName == "license" && (string?)node.Attribute("type") == "expression");
        if (license != null) return License(license.Value.Trim());
        var row = Regex.Match(notices, @"\| " + Regex.Escape(id + " " + version) + @"(?:（[^|]*)? \| (?<license>[^|（]+)");
        if (row.Success) return License(row.Groups["license"].Value.Trim());
        Console.WriteLine($"WARNING SBOM: no licence recorded for {id} {version}; add it to {NoticesPath}.");
        return null;
    }

    private static void AddBundledDotnet(SbomInput input, Dictionary<string, string> files, Func<Component, Component> add)
    {
        const string desktop = "windowsdesktop-runtime";
        var pin = ReadJson(Path.Combine(input.Root, "eng/bundled-dotnet.json"));
        string version = (string)pin["version"]!, suffix = $"-{version}-{(string)pin["rid"]!}.zip";
        foreach (var archive in pin["archives"]!.AsArray())
        {
            string name = ((string)archive!["name"]!).Replace(suffix, "", StringComparison.Ordinal), sha512 = (string)archive["sha512"]!;
            add(new("framework", name, version, $"pkg:generic/{name}@{version}?arch=x64&os=windows", "Microsoft", License("MIT"), sha512,
                    "Microsoft .NET runtime, unpacked unchanged from " + (string)archive["name"]! + "; the SHA-512 is that of the archive.",
                    Reference("distribution", (string)archive["url"]!)))
                .Files.UnionWith(files.Keys.Where(path => path.StartsWith(DotnetFolder, StringComparison.Ordinal)
                    && path.StartsWith(DotnetFolder + "shared/Microsoft.WindowsDesktop.App/", StringComparison.Ordinal) == (name == desktop)));
        }
    }

    private static void AddDecoderPython(SbomInput input, Dictionary<string, string> files, Func<Component, Component> add)
    {
        const string vcRuntime = DecoderFolder + "vcruntime140.dll";
        var version = (string)ReadJson(Path.Combine(input.Stage, DecoderFolder + "runtime.json"))["version"]!;
        add(new("platform", "cpython", version, $"pkg:generic/python@{version}?arch=x64&os=windows", "Python Software Foundation", License("PSF-2.0"),
                Description: "Reduced CPython runtime of the SimaticML decoder. Terms of the bundled Expat, zlib and other parts are in "
                    + DecoderFolder + "THIRD-PARTY-LICENSES.html.", Reference: Reference("website", "https://www.python.org/")))
            .Files.UnionWith(files.Keys.Where(path => path.StartsWith(DecoderFolder, StringComparison.Ordinal) && path != vcRuntime));
        if (!files.ContainsKey(vcRuntime)) return;
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(input.Stage, vcRuntime));
        var vcVersion = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
        add(new("library", "vcruntime140", vcVersion, $"pkg:generic/vcruntime140@{vcVersion}?arch=x64&os=windows", "Microsoft",
            License("Microsoft Distributable Code"), Description: "Microsoft Visual C++ runtime shipped with CPython.")).Files.Add(vcRuntime);
    }

    private static void AddVendoredSources(SbomInput input, Dictionary<string, string> files, Func<Component, Component> add)
    {
        foreach (var (source, packaged) in new[] { ("third_party", "third_party"), ("content/reference", "reference") })
            foreach (var path in Directory.EnumerateDirectories(Path.Combine(input.Root, source))
                         .Select(folder => Path.Combine(folder, "UPSTREAM.json")).Where(File.Exists).Order(StringComparer.Ordinal))
            {
                var upstream = ReadJson(path);
                string folder = Path.GetFileName(Path.GetDirectoryName(path))!, commit = (string)upstream["commit"]!,
                    repository = (string)upstream["repository"]!;
                var names = new Uri(repository).AbsolutePath.Trim('/').Split('/');
                add(new("library", names[1], commit, $"pkg:github/{names[0].ToLowerInvariant()}/{names[1].ToLowerInvariant()}@{commit}", names[0],
                        License((string)upstream["license"]!), Reference: Reference("vcs", repository)))
                    .Files.UnionWith(files.Keys.Where(file => file.StartsWith($"{packaged}/{folder}/", StringComparison.Ordinal)
                        || Path.GetFileName(file) == folder + ".dll"));
            }
    }

    private static JsonNode ReadJson(string path) => File.Exists(path)
        ? JsonNode.Parse(File.ReadAllText(path))! : throw new ReleaseException("SBOM source is missing: " + path);

    private static JsonArray Hashes(string algorithm, string content) => new(new JsonObject { ["alg"] = algorithm, ["content"] = content });
    private static JsonObject Property(string name, string value) => new() { ["name"] = PropertyPrefix + name, ["value"] = value };
    private static JsonObject Reference(string type, string url) => new() { ["type"] = type, ["url"] = url };

    // A single token is an SPDX identifier, one with operators an SPDX expression; anything else is a licence name.
    private static JsonObject License(string text) =>
        Regex.IsMatch(text, @"\A[A-Za-z0-9.+-]+\z") ? new() { ["license"] = new JsonObject { ["id"] = text } }
        : Regex.IsMatch(text, @"\A[A-Za-z0-9.+() -]+ (?:OR|AND|WITH) [A-Za-z0-9.+() -]+\z") ? new() { ["expression"] = text }
        : new() { ["license"] = new JsonObject { ["name"] = text } };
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
                $"依赖漏洞扫描：{date}（UTC），来源 `{source}`，结果为通过。公告数：{counts}。"
                    + (approved ? "其中 High/Critical 均经维护者逐项批准。" : "") + $"[阻断规则]({Criteria})。")
            + "\n" + notes[split..].TrimEnd() + Block(
                $"SBOM (CycloneDX {Sbom.SpecVersion}): `{name}`, SHA-256 `{package.SbomDigest}`.",
                $"Dependency vulnerability scan: {date} (UTC), source `{source}`, result: passed. Advisories: {counts}."
                    + (approved ? " The maintainer approved each High/Critical advisory." : "") + $" [Blocking criteria (Chinese)]({Criteria}).");
    }
}
