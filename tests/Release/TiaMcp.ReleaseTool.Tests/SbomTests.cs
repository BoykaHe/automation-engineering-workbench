using System.Text.Json.Nodes;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class SbomTests
{
    // Content hashes copied from the 4.5.0 host .deps.json and PlcWorker project.assets.json, package hashes from the .nupkg.sha512 files.
    private const string EsprimaSha = "yJrbImpXdJAwKoa0FOgK3JV4wuOPHhKI1vWmNepJD5U/t6ENwEr0FX6gl06rIxxKbVGrKCd8JMmm7rieT/4dIw==";
    private const string Sharp7Sha = "UgclK+VLmrUhyqAeEj7iQysB6K5q1T9fxYGPn3in+Ky+jya4rOHzNgr+9aOh7bSbAwWMgg+HfNBjNG+80RQ+BA==";
    private const string UnsafeSha = "2hBr6zdbIBTDE3EhK7NSVNdX58uTK6iHW/P/Axmm9sl1xoGSLqDvMtpecn226TNwHByFokYwJmt/aQQNlO5CRw==";
    private const string EsprimaPackageSha = "dR8oKDP+tGZ5N+O4i2mQQEe5FKIP9VH3z33Lk2+IZGu5+JjwM9zzJtBmPqcrUTMpgnRztpfxObxKRbQvmL4d7g==";
    private const string Notices = "docs/licenses/THIRD-PARTY-NOTICES.md";
    private const string Sharp7PackageSha = "dFJmlBYx8AAbN/tFBadJD0UF9rYE7KqcsAR145pnK1aXIywip0PvdKWXTVEPuv3p6K2sa3IZLPbouo3qsmJ8FQ==";
    private const string DotnetLicense = "Microsoft Software License Terms - Microsoft .NET Library";
    private const string Folder = "runtime/v21/";

    [Fact]
    public void EqualInputsGiveEqualBytesWithOnlyTheCommitDate()
    {
        using var tree = Tree();
        var text = Sbom.Build(Input(tree));
        Assert.Equal(text, Sbom.Build(Input(tree)));
        var document = JsonNode.Parse(text)!;
        Assert.Equal("CycloneDX", (string?)document["bomFormat"]);
        Assert.Equal("1.5", (string?)document["specVersion"]);
        Assert.Contains("\"timestamp\": \"2026-12-14T16:30:00Z\"", text);
        Assert.Equal(new string('a', 64), (string?)document["metadata"]!["component"]!["hashes"]![0]!["content"]);
        Assert.Equal("urn:uuid:aaaaaaaa-aaaa-8aaa-8aaa-aaaaaaaaaaaa", (string?)document["serialNumber"]);
        Assert.DoesNotContain("\r", text);
        Assert.DoesNotContain(tree.Root, text);
        var purls = Components(document).Select(row => (string)row["purl"]!).ToArray();
        Assert.Equal(purls.Order(StringComparer.Ordinal), purls);
        Assert.Equal(purls, document["dependencies"]![0]!["dependsOn"]!.AsArray().Select(row => (string)row!));
    }

    [Fact]
    public void ListsShippedPackagesRuntimesAndVendoredSourcesWithFileHashes()
    {
        using var tree = Tree();
        var rows = Components(JsonNode.Parse(Sbom.Build(Input(tree)))!).ToDictionary(row => (string)row["purl"]!, StringComparer.Ordinal);
        // The host .deps.json and nine worker restores name the same package: one component, every shipped copy.
        var esprima = rows["pkg:nuget/Esprima@3.0.5"];
        Assert.Equal(new[] { Folder + "Esprima.dll", Folder + "worker/Esprima.dll" }, Files(esprima));
        // The hash is that of the .nupkg file; NuGet's content hash is only a property.
        Assert.Equal(Convert.ToHexStringLower(Convert.FromBase64String(EsprimaPackageSha)), (string?)esprima["hashes"]![0]!["content"]);
        var content = Assert.Single(esprima["properties"]!.AsArray())!;
        Assert.EndsWith(":nuget-content-hash-sha512", (string?)content["name"]);
        Assert.Equal(EsprimaSha, (string?)content["value"]);
        Assert.Equal("BSD-3-Clause", (string?)esprima["licenses"]![0]!["license"]!["id"]);
        Assert.Equal(FileHash.Sha256(Path.Combine(Stage(tree), Folder + "Esprima.dll")),
            (string?)esprima["components"]![0]!["hashes"]![0]!["content"]);
        // Packages without a licence expression use the row of the third-party notices.
        Assert.Equal("MIT", (string?)rows["pkg:nuget/Sharp7@1.1.84"]["licenses"]![0]!["license"]!["id"]);
        // Restored but not shipped: the shared framework supplies it.
        Assert.DoesNotContain(rows.Keys, purl => purl.Contains("System.Runtime.CompilerServices.Unsafe", StringComparison.Ordinal));
        var dotnet = rows["pkg:generic/aspnetcore-runtime@10.0.16?arch=x64&os=windows"];
        Assert.Equal(new[] { "runtime/dotnet/LICENSE.txt", "runtime/dotnet/shared/Microsoft.NETCore.App/10.0.16/System.Private.CoreLib.dll" },
            Files(dotnet));
        // The shipped Windows binaries are not MIT, only the .NET source code is.
        foreach (var name in new[] { "aspnetcore-runtime", "windowsdesktop-runtime" })
            Assert.Equal(DotnetLicense, (string?)rows[$"pkg:generic/{name}@10.0.16?arch=x64&os=windows"]["licenses"]![0]!["license"]!["name"]);
        Assert.Equal(new[] { "runtime/dotnet/shared/Microsoft.WindowsDesktop.App/10.0.16/WindowsBase.dll" },
            Files(rows["pkg:generic/windowsdesktop-runtime@10.0.16?arch=x64&os=windows"]));
        Assert.Contains("runtime/decoder-python/python.exe", Files(rows["pkg:generic/python@3.12.10?arch=x64&os=windows"]));
        Assert.Contains(rows.Keys, purl => purl.StartsWith("pkg:generic/vcruntime140@", StringComparison.Ordinal));
        Assert.Equal(new[] { "third_party/simaticml-decoder/LICENSE" },
            Files(rows["pkg:github/czarnak/simaticml-decoder@2f100023c2d6f4e7a4df02cbd04975de48f5d207"]));
        var compiled = rows["pkg:github/eidoaut/eidotiaworkbench@7a918b81925ed77bea96157d294610210b3de58c"];
        Assert.Null(compiled["components"]);
        Assert.Contains("Compiled or embedded", (string?)compiled["properties"]![0]!["value"]);
    }

    [Fact]
    public void StatesThatTiaPortalAssembliesAreNotShippedAndRefusesThem()
    {
        using var tree = Tree();
        var text = Sbom.Build(Input(tree));
        Assert.DoesNotContain("Siemens.Engineering", text);
        var property = JsonNode.Parse(text)!["metadata"]!["properties"]!.AsArray()
            .Single(row => ((string)row!["name"]!).EndsWith("siemens-tia-portal-assemblies", StringComparison.Ordinal))!;
        Assert.StartsWith("Not shipped", (string?)property["value"]);
        // Folders attributed as a whole to a runtime or a vendored source are checked too.
        foreach (var path in new[] { Folder + "worker/Siemens.Engineering.Base.dll", Folder + "Siemens.Collaboration.Net.dll",
            "third_party/simaticml-decoder/Siemens.Simatic.Simulation.Runtime.Api.x64.dll", "runtime/dotnet/siemens.tool.exe" })
        {
            WriteStage(tree, path);
            WriteInventory(tree);
            Assert.Contains("must not ship: " + path, Assert.Throws<ReleaseException>(() => Sbom.Build(Input(tree))).Message);
            File.Delete(Path.Combine(Stage(tree), path));
        }
    }

    [Fact]
    public void RefusesAnotherDotnetLicenceText()
    {
        using var tree = Tree();
        WriteStage(tree, "runtime/dotnet/LICENSE.txt", "The MIT License (MIT)\n");
        WriteInventory(tree);
        Assert.Contains("not the Microsoft .NET Library licence", Assert.Throws<ReleaseException>(() => Sbom.Build(Input(tree))).Message);
        // prepare finds it before the ZIP too.
        Assert.Contains("not the Microsoft .NET Library licence", Assert.Throws<ReleaseException>(
            () => Sbom.RequireNotices(tree.Root, Stage(tree), Input(tree).PackagesFolder)).Message);
    }

    [Theory]
    [InlineData("| Sharp7 1.1.84 | MIT |", "", "Sharp7 1.1.84: no licence in the package or the notices")]
    [InlineData("| Esprima 3.0.5 | BSD-3-Clause |", "", "Esprima 3.0.5: shipped under BSD-3-Clause, recorded as nothing")]
    [InlineData("| Esprima 3.0.5 | BSD-3-Clause |", "| Esprima 3.0.5 | MIT |", "Esprima 3.0.5: shipped under BSD-3-Clause, recorded as MIT")]
    [InlineData("| Esprima 3.0.5 | BSD-3-Clause |", "| Esprima 3.0.4 | BSD-3-Clause |", "Esprima 3.0.4: recorded but not shipped")]
    [InlineData("| aspnetcore-runtime 10.0.16 | " + DotnetLicense + " |", "| aspnetcore-runtime 10.0.16 | MIT |", "aspnetcore-runtime 10.0.16: shipped under")]
    public void NoticesMustNameEveryShippedComponentWithItsVersionAndLicence(string row, string replacement, string message)
    {
        using var tree = Tree();
        EditNotices(tree, row, replacement);
        Assert.Contains(message, Assert.Throws<ReleaseException>(() => Sbom.Build(Input(tree))).Message);
    }

    [Fact]
    public void EveryNoticesDifferenceIsReportedAtOnce()
    {
        using var tree = Tree();
        EditNotices(tree, "| Sharp7 1.1.84 | MIT |", "| Sharp7 1.1.83 | MIT |");
        EditNotices(tree, "| Esprima 3.0.5 | BSD-3-Clause |", "| Esprima 3.0.5 | MIT |");
        var message = Assert.Throws<ReleaseException>(() => Sbom.Build(Input(tree))).Message;
        Assert.Contains("Sharp7 1.1.84: no licence in the package or the notices", message);
        Assert.Contains("Esprima 3.0.5: shipped under BSD-3-Clause, recorded as MIT", message);
        Assert.Contains("Sharp7 1.1.83: recorded but not shipped", message);
        // prepare reports the same before it makes the ZIP.
        Assert.Equal(message, Assert.Throws<ReleaseException>(() => Sbom.RequireNotices(tree.Root, Stage(tree), Input(tree).PackagesFolder)).Message);
    }

    [Fact]
    public void BuildOutputsAreComparedWithTheNoticesWithoutAPackage()
    {
        using var tree = Tree();
        void Copy(string packaged, string output)
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Stage(tree), packaged)))
                tree.Write(output + "/" + Path.GetFileName(file), File.ReadAllText(file));
        }
        Copy("runtime/v21", ProjectOutputs.FoundationHost);
        foreach (var release in TiaReleaseMatrix.Releases(tree.Root)) Copy("runtime/v21/worker", ProjectOutputs.PlcWorker(release.Key));
        foreach (var project in new[] { "TiaOpenness.Gui", "TiaMcp.WriteGuard", "TiaMcp.PluginLauncher" })
            tree.Write(ProjectOutputs.Directory(project, "Release") + "/" + project + ".dll", project);
        tree.Write(Sbom.UpdaterOutput + "/TiaMcp.Updater.exe", "updater");
        Copy("runtime/decoder-python", "runtime/decoder-python");
        Directory.Delete(Stage(tree), true);
        var packages = Path.Combine(tree.Root, "packages");
        Assert.Equal(0, Sbom.CheckNotices(tree.Root, packages));

        // The net48 updater has no .deps.json: its restore result names the package.
        var assets = $"{ProjectOutputs.ArtifactsFolder}/{ProjectOutputs.IntermediateFolder}/TiaMcp.Updater/project.assets.json";
        tree.Write(assets, Hashes("""
            {"targets":{"net48":{"Sharp7/1.1.86":{"type":"package","runtime":{"lib/net40/Sharp7.dll":{}}}}},
             "libraries":{"Sharp7/1.1.86":{"sha512":"<Sharp7Sha>","type":"package"}}}
            """));
        tree.Write(Sbom.UpdaterOutput + "/Sharp7.dll", "updater package");
        Package(tree, "Sharp7", "1.1.86", Sharp7PackageSha, "");
        Assert.Contains("Sharp7 1.1.86: no licence", Assert.Throws<ReleaseException>(() => Sbom.CheckNotices(tree.Root, packages)).Message);
        File.Delete(Path.Combine(tree.Root, Sbom.UpdaterOutput, "Sharp7.dll"));

        // A package only the Workbench ships, or a missing output, is found here and not first in prepare.
        var gui = ProjectOutputs.Directory("TiaOpenness.Gui", "Release");
        var original = File.ReadAllText(Path.Combine(tree.Root, ProjectOutputs.FoundationHost, "TiaMcp.FoundationHost.deps.json"));
        tree.Write(gui + "/TiaOpenness.deps.json", original.Replace("Sharp7/1.1.84", "Sharp7/1.1.85", StringComparison.Ordinal));
        tree.Write(gui + "/Sharp7.dll", "new version");
        Package(tree, "Sharp7", "1.1.85", Sharp7PackageSha, "");
        Assert.Contains("Sharp7 1.1.85: no licence", Assert.Throws<ReleaseException>(() => Sbom.CheckNotices(tree.Root, packages)).Message);
        Directory.Delete(Path.Combine(tree.Root, gui), true);
        Assert.Contains("Build output is missing: " + gui, Assert.Throws<ReleaseException>(() => Sbom.CheckNotices(tree.Root, packages)).Message);
    }

    [Theory]
    [InlineData("MIT", "{\"license\":{\"id\":\"MIT\"}}")]
    [InlineData("MIT OR Apache-2.0", "{\"expression\":\"MIT OR Apache-2.0\"}")]
    [InlineData("Proprietary", "{\"license\":{\"name\":\"Proprietary\"}}")]
    [InlineData("MIT OR Proprietary", "{\"license\":{\"name\":\"MIT OR Proprietary\"}}")]
    public void OnlySpdxIdentifiersBecomeLicenceIds(string text, string json) => Assert.Equal(json, Sbom.LicenseJson(text).ToJsonString());

    // The file is the verbatim upstream LICENSE, which holds both licence texts.
    [Fact]
    public void McpSdkLicenceShipsWithBothTexts()
    {
        const string licence = "docs/licenses/ModelContextProtocol-2.4.0.txt";
        Assert.Contains(licence, DeliveryRules.Strings(DeliveryRules.Load(StaticCheckVectorTests.Root).Data["include"]!["files"]));
        var path = Path.Combine(StaticCheckVectorTests.Root, licence);
        // LICENSE of modelcontextprotocol/csharp-sdk at tag v2.4.0, unchanged.
        Assert.Equal("7c6a686d2b34b86ad8c726e0ac4d76903b525f251d73e617f8db3879fa8f11fc", FileHash.Sha256(path));
        var text = File.ReadAllText(path);
        Assert.Contains("Apache License", text);
        Assert.Contains("MIT License", text);
    }

    // The package has no licence file; this is License.html of novotnyllc/bc-csharp at the commit its metadata names, unchanged.
    [Fact]
    public void BouncyCastleLicenceShipsUnderTheNameTheSbomRecords()
    {
        const string licence = "docs/licenses/Portable.BouncyCastle-1.9.0.html";
        Assert.Contains(licence, DeliveryRules.Strings(DeliveryRules.Load(StaticCheckVectorTests.Root).Data["include"]!["files"]));
        var path = Path.Combine(StaticCheckVectorTests.Root, licence);
        Assert.Equal("d01ba381d6f143a725cca710d84747e7d6a30d3552701c4ad1a6bfbbd15ee0ce", FileHash.Sha256(path));
        // The package declares no licence expression, so the SBOM takes the name from this notices row.
        var name = Sbom.NoticeLicenses(File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, Notices)))["Portable.BouncyCastle 1.9.0"];
        Assert.Equal("The Bouncy Castle License", name);
        Assert.Contains(name, File.ReadAllText(path));
    }

    [Fact]
    public void RefusesShippedBinariesWithoutAComponent()
    {
        using var tree = Tree();
        WriteStage(tree, Folder + "Unregistered.dll");
        WriteInventory(tree);
        var error = Assert.Throws<ReleaseException>(() => Sbom.Build(Input(tree)));
        Assert.Contains("without a known component: " + Folder + "Unregistered.dll", error.Message);
    }

    [Fact]
    public void ScanSummaryCountsEachAdvisoryOfAPackageVersionOnce()
    {
        using var tree = new StaticTree();
        var row = new { path = "a.csproj", kind = "vulnerability-low", message = "Low Package@1.0 https://github.com/advisories/GHSA-1" };
        Prepare.WriteJson(Path.Combine(tree.Root, "scan.json"), new { status = "passed", utc = "2026-12-14T10:00:00Z", source = "nuget",
            findings = new[] { row, row with { path = "b.csproj" }, row with { kind = "vulnerability-high", message = "High" } } });
        var scan = ReleaseEvidence.Scan(Path.Combine(tree.Root, "scan.json"));
        Assert.Equal("{\"status\":\"passed\",\"utc\":\"2026-12-14T10:00:00Z\",\"source\":\"nuget\",\"critical\":0,\"high\":1,\"moderate\":0,\"low\":1}",
            scan.ToJsonString());
    }

    [Fact]
    public void ScanReportRecordsItsTimeAndSource()
    {
        using var tree = new StaticTree();
        tree.Write(CheckChangeApprovals.RelativePath, """{"format":2,"tasks":[]}""");
        var output = Path.Combine(tree.Root, "scan.json");
        var before = DateTimeOffset.UtcNow;
        var result = VulnerablePackages.CheckBatches(tree.Root, [new("app.csproj", null, ["app.csproj"])], (_, _, _) =>
            new(0, """{"version":1,"sources":["https://api.nuget.org/v3/index.json"],"projects":[{"path":"app.csproj"}]}""", ""), output);
        Assert.Equal(0, result.ExitCode);
        var scan = ReleaseEvidence.Scan(output);
        Assert.Equal(VulnerablePackages.Source, (string?)scan["source"]);
        Assert.InRange(DateTimeOffset.Parse((string)scan["utc"]!, System.Globalization.CultureInfo.InvariantCulture), before, DateTimeOffset.UtcNow);
    }

    // Replaces part of one row; an empty replacement removes the row.
    private static void EditNotices(StaticTree tree, string row, string replacement)
    {
        var path = Path.Combine(tree.Root, Notices);
        var lines = File.ReadAllLines(path);
        var index = Assert.Single(Enumerable.Range(0, lines.Length), i => lines[i].Contains(row, StringComparison.Ordinal));
        File.WriteAllLines(path, replacement.Length == 0 ? lines.Where((_, i) => i != index)
            : lines.Select((line, i) => i == index ? line.Replace(row, replacement, StringComparison.Ordinal) : line));
    }

    private static string Stage(StaticTree tree) => Path.Combine(tree.Root, "stage");
    private static void WriteStage(StaticTree tree, string path, string? text = null) => tree.Write("stage/" + path, text ?? path);
    private static void WriteInventory(StaticTree tree) => Prepare.WriteJson(Path.Combine(Stage(tree), Prepare.InventoryPath),
        new { files = Prepare.Inventory(Stage(tree)).Select(row => new { path = row.Key, sha256 = row.Value }) });
    private static SbomInput Input(StaticTree tree) => new(tree.Root, Stage(tree), "4.6.0", "TIA_MCP_v4.6.0_20261214.zip", new string('a', 64),
        new(2026, 12, 14, 9, 30, 0, TimeSpan.FromHours(-7)), Path.Combine(tree.Root, "packages"));
    private static JsonNode[] Components(JsonNode document) => document["components"]!.AsArray().Select(row => row!).ToArray();
    private static string[] Files(JsonNode component) => component["components"]!.AsArray().Select(row => (string)row!["name"]!).ToArray();

    private static StaticTree Tree()
    {
        var tree = new StaticTree();
        var root = StaticCheckVectorTests.Root;
        foreach (var path in new[] { "eng/bundled-dotnet.json", "eng/msbuild/TiaReleases.props" })
            tree.Write(path, File.ReadAllText(Path.Combine(root, path)));
        foreach (var source in new[] { "third_party", "content/reference" })
            foreach (var path in Directory.EnumerateDirectories(Path.Combine(root, source))
                         .Select(folder => Path.Combine(folder, "UPSTREAM.json")).Where(File.Exists))
                tree.Write(Path.GetRelativePath(root, path), File.ReadAllText(path));
        // The repository's own notices: the runtime and vendored rows stay, the NuGet rows are cut to the two packages below.
        // The fixture's vcruntime140.dll has no version resource.
        tree.Write(Notices, string.Join('\n', File.ReadAllLines(Path.Combine(root, Notices))
            .Where(line => !line.StartsWith("| `", StringComparison.Ordinal) || !line.Contains(".dll` |", StringComparison.Ordinal)
                || new[] { "| Esprima ", "| Sharp7 ", "| vcruntime140 " }.Any(line.Contains)))
            .Replace("vcruntime140 14.42.34438.0", "vcruntime140 0.0.0.0", StringComparison.Ordinal));
        Package(tree, "Esprima", "3.0.5", EsprimaPackageSha, "<license type=\"expression\">BSD-3-Clause</license>");
        Package(tree, "Sharp7", "1.1.84", Sharp7PackageSha, "<licenseUrl>https://raw.githubusercontent.com/fbarresi/Sharp7/master/LICENSE</licenseUrl>");
        WriteStage(tree, Folder + "TiaMcp.FoundationHost.deps.json", Hashes("""
            {"runtimeTarget":{"name":".NETCoreApp,Version=v10.0"},"targets":{".NETCoreApp,Version=v10.0":{
              "TiaMcp.FoundationHost/4.6.0":{"runtime":{"TiaMcp.FoundationHost.dll":{}}},
              "Sharp7/1.1.84":{"runtime":{"lib/netstandard2.0/Sharp7.dll":{"assemblyVersion":"1.1.84.0"}}},
              "Esprima/3.0.5":{"runtime":{"lib/netstandard2.1/Esprima.dll":{"assemblyVersion":"3.0.5.0"}}}}},
             "libraries":{"TiaMcp.FoundationHost/4.6.0":{"type":"project","serviceable":false,"sha512":""},
              "Sharp7/1.1.84":{"type":"package","serviceable":true,"sha512":"sha512-<Sharp7Sha>","path":"sharp7/1.1.84"},
              "Esprima/3.0.5":{"type":"package","serviceable":true,"sha512":"sha512-<EsprimaSha>","path":"esprima/3.0.5"}}}
            """));
        foreach (var release in TiaReleaseMatrix.Releases(tree.Root))
            tree.Write($"{ProjectOutputs.ArtifactsFolder}/{ProjectOutputs.IntermediateFolder}/"
                + $"{ProjectOutputs.ReleaseProjectName("TiaMcp.PlcWorker", release.Key)}/project.assets.json", Hashes("""
                {"version":3,"targets":{"net48":{
                  "Esprima/3.0.5":{"type":"package","runtime":{"lib/net462/Esprima.dll":{"related":".xml"}}},
                  "System.Runtime.CompilerServices.Unsafe/6.1.2":{"type":"package","runtime":{"lib/net462/System.Runtime.CompilerServices.Unsafe.dll":{}}}},
                  "net48/win-x64":{"Esprima/3.0.5":{"type":"package","runtime":{"lib/net462/Esprima.dll":{"related":".xml"}}}}},
                 "libraries":{"Esprima/3.0.5":{"sha512":"<EsprimaSha>","type":"package","path":"esprima/3.0.5"},
                  "System.Runtime.CompilerServices.Unsafe/6.1.2":{"sha512":"<UnsafeSha>","type":"package","path":"system.runtime.compilerservices.unsafe/6.1.2"}}}
                """));
        tree.Write($"{ProjectOutputs.ArtifactsFolder}/{ProjectOutputs.IntermediateFolder}/TiaMcp.Updater/project.assets.json",
            """{"targets":{"net48":{}},"libraries":{}}""");
        foreach (var path in new[] { "README.md", Folder + "TiaMcp.FoundationHost.dll", Folder + "Esprima.dll", Folder + "Sharp7.dll",
            Folder + "worker/Esprima.dll", "runtime/dotnet/shared/Microsoft.NETCore.App/10.0.16/System.Private.CoreLib.dll",
            "runtime/dotnet/shared/Microsoft.WindowsDesktop.App/10.0.16/WindowsBase.dll", "runtime/decoder-python/python.exe",
            "runtime/decoder-python/vcruntime140.dll", "third_party/simaticml-decoder/LICENSE" })
            WriteStage(tree, path);
        WriteStage(tree, "runtime/decoder-python/runtime.json", """{"tag":"python312","version":"3.12.10","architecture":"x64","files":{}}""");
        WriteStage(tree, "runtime/dotnet/LICENSE.txt", "MICROSOFT SOFTWARE LICENSE TERMS\nMICROSOFT .NET LIBRARY \nThese license terms\n");
        WriteInventory(tree);
        return tree;
    }

    private static string Hashes(string json) => json.Replace("<EsprimaSha>", EsprimaSha, StringComparison.Ordinal)
        .Replace("<Sharp7Sha>", Sharp7Sha, StringComparison.Ordinal).Replace("<UnsafeSha>", UnsafeSha, StringComparison.Ordinal);

    private static void Package(StaticTree tree, string id, string version, string sha512, string license)
    {
        tree.Write($"packages/{id.ToLowerInvariant()}/{version}/{id.ToLowerInvariant()}.{version}.nupkg.sha512", sha512);
        tree.Write($"packages/{id.ToLowerInvariant()}/{version}/{id.ToLowerInvariant()}.nuspec",
            $"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{id}</id>{license}</metadata></package>");
    }
}
