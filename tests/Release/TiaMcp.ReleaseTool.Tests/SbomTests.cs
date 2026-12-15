using System.Text.Json.Nodes;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class SbomTests
{
    // Package hashes copied from the 4.5.0 host .deps.json and PlcWorker project.assets.json.
    private const string EsprimaSha = "yJrbImpXdJAwKoa0FOgK3JV4wuOPHhKI1vWmNepJD5U/t6ENwEr0FX6gl06rIxxKbVGrKCd8JMmm7rieT/4dIw==";
    private const string Sharp7Sha = "UgclK+VLmrUhyqAeEj7iQysB6K5q1T9fxYGPn3in+Ky+jya4rOHzNgr+9aOh7bSbAwWMgg+HfNBjNG+80RQ+BA==";
    private const string UnsafeSha = "2hBr6zdbIBTDE3EhK7NSVNdX58uTK6iHW/P/Axmm9sl1xoGSLqDvMtpecn226TNwHByFokYwJmt/aQQNlO5CRw==";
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
        // The host .deps.json and eight worker restores name the same package: one component, every shipped copy.
        var esprima = rows["pkg:nuget/Esprima@3.0.5"];
        Assert.Equal(new[] { Folder + "Esprima.dll", Folder + "worker/Esprima.dll" }, Files(esprima));
        Assert.Equal(Convert.ToHexStringLower(Convert.FromBase64String(EsprimaSha)), (string?)esprima["hashes"]![0]!["content"]);
        Assert.Equal("BSD-3-Clause", (string?)esprima["licenses"]![0]!["license"]!["id"]);
        Assert.Equal(FileHash.Sha256(Path.Combine(Stage(tree), Folder + "Esprima.dll")),
            (string?)esprima["components"]![0]!["hashes"]![0]!["content"]);
        // Packages without a licence expression use the row of the third-party notices.
        Assert.Equal("MIT", (string?)rows["pkg:nuget/Sharp7@1.1.84"]["licenses"]![0]!["license"]!["id"]);
        // Restored but not shipped: the shared framework supplies it.
        Assert.DoesNotContain(rows.Keys, purl => purl.Contains("System.Runtime.CompilerServices.Unsafe", StringComparison.Ordinal));
        var dotnet = rows["pkg:generic/aspnetcore-runtime@10.0.16?arch=x64&os=windows"];
        Assert.Equal(new[] { "runtime/dotnet/shared/Microsoft.NETCore.App/10.0.16/System.Private.CoreLib.dll" }, Files(dotnet));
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
        WriteStage(tree, Folder + "worker/Siemens.Engineering.Base.dll");
        WriteInventory(tree);
        Assert.Contains("must not ship", Assert.Throws<ReleaseException>(() => Sbom.Build(Input(tree))).Message);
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
        foreach (var path in new[] { "eng/bundled-dotnet.json", "docs/licenses/THIRD-PARTY-NOTICES.md", "eng/msbuild/TiaReleases.props",
            "third_party/eido-import-planner/UPSTREAM.json", "third_party/simaticml-decoder/UPSTREAM.json" })
            tree.Write(path, File.ReadAllText(Path.Combine(StaticCheckVectorTests.Root, path)));
        Directory.CreateDirectory(Path.Combine(tree.Root, "content/reference"));
        Package(tree, "Esprima", "3.0.5", "<license type=\"expression\">BSD-3-Clause</license>");
        Package(tree, "Sharp7", "1.1.84", "<licenseUrl>https://raw.githubusercontent.com/fbarresi/Sharp7/master/LICENSE</licenseUrl>");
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
            tree.Write($"artifacts/obj/TiaMcp.PlcWorker.{release.Key}/project.assets.json", Hashes("""
                {"version":3,"targets":{"net48":{
                  "Esprima/3.0.5":{"type":"package","runtime":{"lib/net462/Esprima.dll":{"related":".xml"}}},
                  "System.Runtime.CompilerServices.Unsafe/6.1.2":{"type":"package","runtime":{"lib/net462/System.Runtime.CompilerServices.Unsafe.dll":{}}}},
                  "net48/win-x64":{"Esprima/3.0.5":{"type":"package","runtime":{"lib/net462/Esprima.dll":{"related":".xml"}}}}},
                 "libraries":{"Esprima/3.0.5":{"sha512":"<EsprimaSha>","type":"package","path":"esprima/3.0.5"},
                  "System.Runtime.CompilerServices.Unsafe/6.1.2":{"sha512":"<UnsafeSha>","type":"package","path":"system.runtime.compilerservices.unsafe/6.1.2"}}}
                """));
        foreach (var path in new[] { "README.md", Folder + "TiaMcp.FoundationHost.dll", Folder + "Esprima.dll", Folder + "Sharp7.dll",
            Folder + "worker/Esprima.dll", "runtime/dotnet/shared/Microsoft.NETCore.App/10.0.16/System.Private.CoreLib.dll",
            "runtime/dotnet/shared/Microsoft.WindowsDesktop.App/10.0.16/WindowsBase.dll", "runtime/decoder-python/python.exe",
            "runtime/decoder-python/vcruntime140.dll", "third_party/simaticml-decoder/LICENSE" })
            WriteStage(tree, path);
        WriteStage(tree, "runtime/decoder-python/runtime.json", """{"tag":"python312","version":"3.12.10","architecture":"x64","files":{}}""");
        WriteInventory(tree);
        return tree;
    }

    private static string Hashes(string json) => json.Replace("<EsprimaSha>", EsprimaSha, StringComparison.Ordinal)
        .Replace("<Sharp7Sha>", Sharp7Sha, StringComparison.Ordinal).Replace("<UnsafeSha>", UnsafeSha, StringComparison.Ordinal);

    private static void Package(StaticTree tree, string id, string version, string license) =>
        tree.Write($"packages/{id.ToLowerInvariant()}/{version}/{id.ToLowerInvariant()}.nuspec",
            $"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{id}</id>{license}</metadata></package>");
}
