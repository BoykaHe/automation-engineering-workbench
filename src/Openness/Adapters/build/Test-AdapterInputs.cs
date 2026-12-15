#!/usr/bin/env dotnet
// Validate adapter source allowlists and PublicAPI identities without compiling or loading Siemens assemblies.
// Usage: dotnet run src/Openness/Adapters/build/Test-AdapterInputs.cs -- --source-root src --public-api-root <sdk> --evidence-directory <path>
#:property PublishAot=false
#:property NuGetAudit=false
#:project ../../../../eng/common/TiaMcp.BuildCommon/TiaMcp.BuildCommon.csproj

using System.Text;
using static TiaMcp.BuildCommon.ProcessDeadline;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

var options = args.ToList();
var sourceRoot = Full(Take(options, "--source-root") ?? throw new ArgumentException("Missing --source-root"));
var apiRoot = Full(Take(options, "--public-api-root") ?? throw new ArgumentException("Missing --public-api-root"));
var evidenceDirectory = Full(Take(options, "--evidence-directory") ?? throw new ArgumentException("Missing --evidence-directory"));
var dotnet = Take(options, "--dotnet") ?? "dotnet";
if (options.Count != 0) throw new ArgumentException("Unexpected argument: " + options[0]);
Directory.CreateDirectory(evidenceDirectory);
Environment.SetEnvironmentVariable("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false");
Environment.SetEnvironmentVariable("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1");
Environment.SetEnvironmentVariable("DOTNET_ADD_GLOBAL_TOOLS_TO_PATH", "false");

var repositoryRoot = FindRepositoryRoot(Directory.GetCurrentDirectory());
var adapterRoot = Path.Combine(repositoryRoot, "src", "Openness", "Adapters");
// One adapter project, built once per release; the release keys and SDK folders come from the release matrix.
var project = Path.Combine(adapterRoot, "TiaMcp.Adapter.csproj");
var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1048576 };
XDocument matrix;
using (var reader = XmlReader.Create(Path.Combine(repositoryRoot, "eng", "msbuild", "TiaReleases.props"), settings)) matrix = XDocument.Load(reader);
var cases = matrix.Descendants("TiaRelease")
    .Select(row => (Key: (string)row.Attribute("Include")!, ApiRelative: (string)row.Attribute("PublicApi")!)).ToArray();
if (cases.Length != 9) throw new InvalidOperationException("The release matrix must list nine releases.");
var results = new JsonArray();
var passed = 0;
var failed = 0;

string Api((string Key, string ApiRelative) item) => Path.Combine(apiRoot, item.ApiRelative.Replace('/', Path.DirectorySeparatorChar));

async Task Check(string name, string api, string[] extra, string expectedError = "", string[]? evaluate = null)
{
    var log = Path.Combine(evidenceDirectory, name + ".log");
    var buildOutput = Path.Combine(evidenceDirectory, name + "-" + Guid.NewGuid().ToString("N"));
    var args = new List<string>
    {
        "msbuild", project, "-nologo", "-v:minimal", "-t:ValidateAdapterInputs",
        "-p:AdapterSourceRoot=" + sourceRoot,
        "-p:SiemensEngineeringDirectory=" + api,
        "-p:ArtifactsPath=" + buildOutput
    };
    args.AddRange(extra);
    var result = RunValidation(dotnet, args, adapterRoot);
    var output = result.Output;
    var matches = expectedError.Length == 0 ? result.ExitCode == 0 : result.ExitCode != 0 && output.Contains(expectedError, StringComparison.Ordinal);
    if (evaluate != null)
    {
        // Evaluation only: the expected property values of the same invocation, as "Name=Value" pairs.
        var names = string.Join(",", evaluate.Select(pair => pair.Split('=', 2)[0]));
        var evaluation = RunValidation(dotnet, args.Where(arg => arg != "-t:ValidateAdapterInputs" && arg != "-v:minimal")
            .Append("-getProperty:" + names).ToArray(), adapterRoot);
        output += "\n" + evaluation.Output;
        matches = matches && evaluation.ExitCode == 0 && evaluate.All(pair =>
        {
            var parts = pair.Split('=', 2);
            try { return JsonNode.Parse(evaluation.Output)!["Properties"]![parts[0]]!.GetValue<string>() == parts[1]; }
            catch /* swallow(parse-fallback): invalid evaluation JSON cannot provide the expected property. */ { return false; }
        });
    }
    await File.WriteAllTextAsync(log, output, new UTF8Encoding(false));
    var noCompileOutput = !Directory.Exists(buildOutput) || !Directory.EnumerateFiles(buildOutput, "*", SearchOption.AllDirectories).Any();
    var ok = matches && noCompileOutput;
    Record(name, ok, result.ExitCode, expectedError, noCompileOutput, log);
}

foreach (var item in cases)
    await Check("valid-" + item.Key, Api(item), new[] { "-p:TiaReleaseKey=" + item.Key });
var v19 = cases[5];
var v20 = cases[6];
var v21 = cases[7];
var key20 = "-p:TiaReleaseKey=" + v20.Key;
var api20 = Api(v20);
await Check("wrong-api-version", Api(v19), new[] { key20 }, "Wrong adapter API identity");
await Check("missing-api-directory", Path.Combine(evidenceDirectory, "absent-sdk"), new[] { key20 },
        "PublicAPI 20 requires Siemens.Engineering.dll");
await Check("missing-api-module", api20, new[] { "-p:TiaReleaseKey=" + v21.Key }, "PublicAPI 21 requires Siemens.Engineering.Base.dll");
// An explicit AdapterReleaseKey that differs from the requested release; the SDK matches the explicit key, so the mismatch is reached.
// V21 and V21.1 have the same module names; the V21.1 adapter refuses the V21 API.
await Check("v21-api-for-v21-1", Api(v21), new[] { "-p:TiaReleaseKey=" + cases[8].Key }, "Wrong adapter API identity");
await Check("wrong-release", Api(v21), new[] { key20, "-p:AdapterReleaseKey=" + v21.Key }, "Adapter release mismatch");
await Check("override-project-identity", api20, new[] { key20, "-p:AssemblyName=TiaMcp.Adapter." + v19.Key }, "Adapter assembly name");
const string excluded = "is not one of the nine exact releases";
await Check("excluded-v14", Api(cases[0]), new[] { "-p:TiaReleaseKey=14" }, excluded);
await Check("excluded-v15", Api(cases[1]), new[] { "-p:TiaReleaseKey=15" }, excluded);
await Check("excluded-v22", Api(v21), new[] { "-p:TiaReleaseKey=22" }, excluded);
await Check("escaped-key-list", Api(v21), new[] { "-p:TiaReleaseKey=16%3B17" }, excluded);
// No key: the project defaults to release 21 (its InternalsVisibleTo identity).
await Check("default-release-21", Api(v21), Array.Empty<string>(), "",
    new[] { "AssemblyName=TiaMcp.Adapter." + v21.Key, "AdapterReleaseKey=" + v21.Key, "TiaReleaseKey=" + v21.Key });
await Check("wrong-framework", api20, new[] { key20, "-p:TargetFramework=net461" }, "Adapter framework mismatch");
await Check("wrong-platform", api20, new[] { key20, "-p:PlatformTarget=x86" }, "x64 library");
await Check("executable-output", api20, new[] { key20, "-p:OutputType=Exe" }, "x64 library");
await Check("wildcard-sources", api20, new[] { key20, "-p:EnableDefaultCompileItems=true" }, "explicit allowlist");
await Check("missing-source", api20, new[] { key20, "-p:AdapterSourceRoot=" + Path.Combine(evidenceDirectory, "absent-source") },
        "Missing allowlisted adapter source");

var json = new JsonObject { ["results"] = results };
await File
    .WriteAllTextAsync(Path.Combine(evidenceDirectory, "input-results.json"), json
        .ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
Console.WriteLine($"Adapter input checks: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

void Record(string name, bool ok, int exitCode, string expectedError, bool noCompileOutput, string log)
{
    if (ok) passed++; else failed++;
    results.Add((JsonNode)new JsonObject
    {
        ["name"] = name, ["passed"] = ok, ["exitCode"] = exitCode, ["expectedError"] = expectedError,
        ["noCompileOutput"] = noCompileOutput, ["log"] = log
    });
    Console.WriteLine(name + ": " + ok.ToString().ToLowerInvariant());
}

static string Full(string path) => Path.GetFullPath(path);
static string? Take(List<string> values, string key)
{
    var index = values.IndexOf(key);
    if (index < 0) return null;
    if (index + 1 == values.Count) throw new ArgumentException("Missing value for " + key);
    var result = values[index + 1];
    values.RemoveAt(index + 1);
    values.RemoveAt(index);
    return result;
}
static string FindRepositoryRoot(string start)
{
    for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
        if (File.Exists(Path.Combine(directory.FullName, "TiaPortalOpenness.slnx"))) return directory.FullName;
    throw new DirectoryNotFoundException("Repository root not found.");
}
