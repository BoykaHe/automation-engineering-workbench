using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Tests.Shared;
using TiaMcp.Logic.Generation;

namespace TiaMcp.Generation.Tests;

internal static class ComponentLibraryFixture
{
    internal const string Id = "example.components";
    internal const string PackageVersion = "1.0.0";
    internal const string Xml = "MCP_RC_FB.xml";
    internal static string Repository => TestPaths.RepositoryRoot(AppContext.BaseDirectory);
    internal static string Basic => Path.Combine(Repository, "content", "templates", "standards", "tiamcp.basic");

    internal static void Install(string userRoot) => Write(Path.Combine(userRoot, Id, PackageVersion));

    // The built-in demo components, enabled for the AI.
    internal static void InstallDemo(string userRoot)
    {
        var demo = new StandardPackageStore(Path.GetDirectoryName(Basic)!, userRoot).DemoPackage();
        foreach (string name in demo.FileNames)
        {
            string path = Path.Combine(userRoot, demo.Manifest.Id, demo.Manifest.Version, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, demo.ReadFile(name));
        }
    }

    internal static void Write(string directory, Action<JsonObject, JsonObject>? edit = null)
    {
        Directory.CreateDirectory(directory);
        var manifest = Read(Basic, "package.json");
        manifest["kind"] = "componentLibrary";
        manifest["id"] = Id;
        manifest["version"] = PackageVersion;
        manifest["title"] = new JsonObject { ["en-US"] = "Component library", ["zh-CN"] = "\u7ec4\u4ef6\u5e93" };
        manifest["targets"]!["hmi"] = new JsonArray();
        manifest["parts"] = new JsonObject { ["library"] = "library.json" };
        var releases = manifest["targets"]!["releases"]!;
        var types = new JsonArray();
        foreach (var type in Read(Basic, "library.json")["types"]!.AsArray())
        {
            if ((string?)type!["id"] is not ("fb.valve2Pos" or "udt.valve2posstatus" or "udt.valve2poshmi" or "udt.basicStatus")) continue;
            types.Add(type.DeepClone());
            string source = (string)type["implementations"]![0]!["files"]![0]!;
            Copy(Basic, source);
        }
        var block = Type("fb.rc", "FB", new JsonObject { ["kind"] = "plcDocument", ["files"] = new JsonArray(Xml) });
        block["interface"] = JsonNode.Parse("""
            {"in":[{"name":"Start","type":"Bool","role":"Start"}],"out":[{"name":"Run","type":"Bool","role":"Run"}],
             "static":[{"name":"Total","type":"Int","role":"Total"}]}
            """);
        types.Add(block);
        types.Add(Type("fc.external", "FC", new JsonObject { ["kind"] = "globalLibrary", ["library"] = "example.external",
            ["typePath"] = "Types/FC_External", ["versionRange"] = "^1" }));
        var fileNames = new JsonObject();
        foreach (string release in releases.AsArray().Select(r => (string)r!))
            fileNames[release] = "External" + TiaMcp.Logic.ToolUsageCatalog.LibraryExtension(release);
        var library = new JsonObject { ["types"] = types, ["libraries"] = new JsonArray(new JsonObject {
            ["id"] = "example.external", ["provision"] = "external", ["fileNames"] = fileNames }) };
        Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticMl", "17"), Xml);
        Copy(Basic, "LICENSE");
        edit?.Invoke(manifest, library);
        Save("library.json", library);
        manifest["files"] = new JsonArray(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(directory, p).Replace('\\', '/')).Where(p => p != "package.json").OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => (JsonNode)new JsonObject { ["path"] = p, ["sha256"] = CanonicalJson.HashBytes(File.ReadAllBytes(Path.Combine(directory, p))) })
            .ToArray());
        Save("package.json", manifest);

        JsonObject Type(string id, string kind, JsonObject implementation)
        {
            implementation["releases"] = releases.DeepClone();
            return new JsonObject { ["id"] = id, ["kind"] = kind, ["version"] = PackageVersion, ["interface"] = new JsonObject(),
                ["implementations"] = new JsonArray(implementation) };
        }
        void Copy(string root, string name)
        {
            string path = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(root, name), path, true);
        }
        void Save(string name, JsonObject value) =>
            File.WriteAllBytes(Path.Combine(directory, name), CanonicalJson.Encode(CanonicalJson.Parse(value.ToJsonString())));
    }

    private static JsonObject Read(string directory, string name) => JsonNode.Parse(File.ReadAllBytes(Path.Combine(directory, name)))!.AsObject();

    internal static JsonObject RepositoryOnlyList(StandardPackageStore store)
    {
        var basic = StandardPackageLoader.LoadDirectory(Basic);
        var row = new JsonObject { ["id"] = "tiamcp.basic", ["version"] = "1.0.0", ["contentHash"] = basic.ContentHash,
            ["manifest"] = Read(Basic, "package.json"), ["source"] = "repository", ["readOnly"] = true, ["path"] = Basic, ["valid"] = true };
        return new JsonObject { ["items"] = new JsonArray(row), ["repositoryRoot"] = store.RepositoryRoot, ["userRoot"] = store.UserRoot };
    }
}
