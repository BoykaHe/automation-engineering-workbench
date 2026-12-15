using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Tests.Shared;
using TiaMcpServer.ModelContextProtocol;
using Xunit;
using Xunit.Sdk;

[XunitTestCaseDiscoverer("TiaMcp.Tests.Shared.CheckTheoryDiscoverer", "TiaMcp.Adapters.Diagnostics.Tests")]
public sealed class CheckTheoryAttribute : TheoryAttribute { }

// Runs only our API-independent diagnostic runtime. Workers and Siemens modules
// are inspected as PE files; they are never loaded or executed.
public sealed class AdapterDiagnosticsChecks
{
    [CheckTheory]
    [MemberData(nameof(PortableRows), DisableDiscoveryEnumeration = true)]
    public void Portable(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(ReleaseRows), DisableDiscoveryEnumeration = true)]
    public void Release(CheckRow row) => row.Verify();

    public static IEnumerable<object[]> PortableRows() => CheckSuite.Run("adapter diagnostics runtime", RunPortable);

    public static IEnumerable<object[]> ReleaseRows() => CheckSuite.Run("adapter diagnostics PE isolation", RunRelease);

    private static void RunPortable(Action<bool, string> Check)
    {
        // A fresh journal directory per run, so existing evidence is never reused.
        string journal = Path.Combine(Path.GetTempPath(), "adapter-diagnostics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(journal);
        string? diagnostics = Environment.GetEnvironmentVariable("TIA_MCP_DIAGNOSTICS_DIRECTORY");
        string? data = Environment.GetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY");
        try
        {
            Environment.SetEnvironmentVariable("TIA_MCP_DIAGNOSTICS_DIRECTORY", journal);
            Environment.SetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY", Path.Combine(journal, "data"));
            string? golden = null;
            try { InvocationJournalGoldenTests.Run(journal); }
            catch (Exception ex) { golden = ex.Message; }
            Check(golden == null, "invocation journal golden checks" + (golden == null ? "" : ": " + golden));
            Check(!Assembly.GetExecutingAssembly().GetReferencedAssemblies().Any(a => a.Name!.StartsWith("Siemens", StringComparison.Ordinal)),
                "diagnostic runtime has no Siemens dependency");
            var receiver = new ExplosiveToString();
            string correlation = InvocationJournal.Begin("diagnostic-test");
            var token = NativeCallDiagnostics.Enter("site-a", "Native::Read()", "direct", receiver, null, null);
            NativeCallDiagnostics.Returned(token, new List<int> { 1, 2, 3 });
            var before = NativeCallDiagnostics.Enter("site-b", "Native::Fail()", "direct", receiver, null, null);
            NativeCallDiagnostics.Threw(before, new InvalidOperationException("DO_NOT_LOG_PASSWORD_OR_EXCEPTION_MESSAGE"));
            Check(receiver.Calls == 0, "diagnostics never calls receiver ToString");
            Check(NativeCallDiagnostics.Enter("non-native", "Bcl::Read()", "interface", new object(), null, null) == null,
                "unobserved non-native calls ignored");
            var list = new List<int> { 4, 5 };
            var seed = NativeCallDiagnostics.Enter("site-list", "Native::List()", "direct", receiver, null, null);
            NativeCallDiagnostics.Returned(seed, list);
            var wrapped = NativeCallDiagnostics.EnumerateGeneric(list)!;
            Check(!ReferenceEquals(wrapped, list), "observed enumeration wrapped");
            Check(wrapped.SequenceEqual(list), "wrapped enumeration preserves values");
            Check(wrapped is IList<int>, "list interface preserved");
            var unobserved = new List<int> { 7 };
            Check(ReferenceEquals(NativeCallDiagnostics.EnumerateGeneric(unobserved), unobserved), "unobserved enumeration unchanged");
            IEnumerable<int> sequence = Enumerable.Range(4, 2).Where(_ => true);
            var sequenceSeed = NativeCallDiagnostics.Enter("site-sequence", "Native::Sequence()", "direct", receiver, null, null);
            NativeCallDiagnostics.Returned(sequenceSeed, sequence);
            int sum = 0;
            foreach (var value in NativeCallDiagnostics.EnumerateGeneric(sequence)!) sum += value;
            Check(sum == 9, "reference enumerator values preserved");
            var files = Directory.GetFiles(journal, "calls-*.jsonl");
            Check(files.Length == 1, "one process journal");
            var text = File.ReadAllText(files[0]);
            Check(!text.Contains("DO_NOT_LOG_PASSWORD_OR_EXCEPTION_MESSAGE"), "exception message redacted");
            var rows = File.ReadAllLines(files[0]).Select(line => JsonNode.Parse(line)!.AsObject()).ToArray();
            Check(rows.All(r => (string?)r["id"] == correlation), "journal correlation retained");
            var nativeRows = rows.Where(r => r["nativeCallId"] != null).ToArray();
            foreach (var group in nativeRows.GroupBy(r => (string?)r["nativeCallId"]))
            {
                Check(group.Count(r => (string?)r["phase"] == "BEFORE") == 1, "single BEFORE");
                Check(group.Count(r => (string?)r["phase"] is "RETURNED" or "THREW") == 1, "single completion");
            }
            Check(nativeRows.Any(r => (string?)r["phase"] == "THREW" && (string?)r["exceptionType"] == typeof(InvalidOperationException).FullName),
                "exception type retained");
            Check(nativeRows.Any(r => ((string?)r["member"])?.Contains("MoveNext") == true), "enumerator movement journaled");
            Environment.SetEnvironmentVariable("TIA_MCP_DIAGNOSTICS_DIRECTORY", "relative-path-rejected");
            var badPath = NativeCallDiagnostics.Enter("site-badpath", "Native::Read()", "direct", receiver, null, null);
            NativeCallDiagnostics.Returned(badPath, null);
            Check((long)JsonNode.Parse(InvocationJournal.Health().ToString())!["failedWrites"]! > 0,
                "journal failure observable without changing operation");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIA_MCP_DIAGNOSTICS_DIRECTORY", diagnostics);
            Environment.SetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY", data);
        }
    }

    private static void RunRelease(Action<bool, string> Check)
    {
        string root = TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        var matrix = XDocument.Load(Path.Combine(root, "eng/msbuild/TiaReleases.props"));
        string[] keys = matrix.Descendants("TiaReleaseKeys").Single().Value.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Check(keys.Length == 9, "release matrix lists nine release keys");
        foreach (string key in keys)
        {
            // The exact Siemens modules of this release (eng/msbuild/TiaReleases.props), as OptionalAssemblyLoadTests reads them.
            var modules = matrix.Descendants("ItemGroup")
                .Single(group => (string?)group.Attribute("Condition") == "'$(AdapterReleaseKey)' == '" + key + "'").Elements("AdapterApi")
                .ToDictionary(api => api.Element("ApiName")!.Value, api => new AssemblyName(api.Element("ExpectedIdentity")!.Value), StringComparer.Ordinal);
            string folder = Path.Combine(root, TiaMcp.Tests.Shared.TestPaths.ReleaseOutput("TiaMcp.PlcWorker", key, "Release"));
            string workerPath = Path.Combine(folder, $"TiaMcp.PlcWorker.{key}.exe"), adapterPath = Path.Combine(folder, $"TiaMcp.Adapter.{key}.dll");
            if (!File.Exists(workerPath) || !File.Exists(adapterPath))
                throw new FileNotFoundException($"{key}: missing {workerPath} or {adapterPath}; build eng/msbuild/TiaReleases.proj first.");
            using var workerStream = File.OpenRead(workerPath);
            using var workerPe = new PEReader(workerStream);
            var worker = workerPe.GetMetadataReader();
            var workerRefs = worker.AssemblyReferences.Select(h => worker.GetString(worker.GetAssemblyReference(h).Name)).ToArray();
            Check(workerRefs.Count(n => n.StartsWith("TiaMcp.Adapter.", StringComparison.Ordinal)) == 1 && workerRefs.Contains("TiaMcp.Adapter." + key),
                key + " exactly one adapter reference");
            var workerNative = worker.AssemblyReferences.Select(h => worker.GetAssemblyReference(h))
                .Where(a => worker.GetString(a.Name).StartsWith("Siemens", StringComparison.Ordinal)).ToArray();
            Check(workerNative.Length > 0 && workerNative.All(a => Matches(worker, a, modules)),
                key + " worker Siemens references are matrix modules with their exact identities: "
                + string.Join(", ", workerNative.Select(a => Identity(worker, a))));
            Check(!workerRefs.Any(n => n.StartsWith("TiaMcp.PlcFoundation", StringComparison.Ordinal)),
                key + " worker has no old Foundation assembly reference");
            using var adapterStream = File.OpenRead(adapterPath);
            using var adapterPe = new PEReader(adapterStream);
            var adapter = adapterPe.GetMetadataReader();
            Check(!adapter.AssemblyReferences.Any(h => adapter.GetString(adapter.GetAssemblyReference(h).Name) is "Newtonsoft.Json" or "System.Text.Json"),
                key + " adapter has no JSON library dependency");
            Check(!adapter.AssemblyReferences.Any(h => adapter.GetString(adapter.GetAssemblyReference(h).Name) == "TiaMcp.Logic"),
                key + " adapter has no host policy dependency");
            Check(!workerRefs.Contains("TiaMcp.Logic"), key + " worker has no host policy dependency");
            Check(!workerRefs.Contains("Newtonsoft.Json") && !File.Exists(Path.Combine(folder, "Newtonsoft.Json.dll")),
                key + " worker payload has no Newtonsoft dependency");
            var types = adapter.TypeDefinitions.Select(h => adapter.GetTypeDefinition(h)).ToArray();
            string facade = TiaMcp.PlcWorker.WorkerOperations.FacadeOf("", "ReadExternalSourceNames");
            var engine = types.Single(t => adapter.GetString(t.Namespace) + "." + adapter.GetString(t.Name) == facade);
            Check(engine.GetMethods().Any(h => adapter.GetString(adapter.GetMethodDefinition(h).Name) == "ReadExternalSourceNames"),
                key + " latest external-source operation retained");
            Check(types.Any(t => adapter.GetString(t.Name) == "NativeCallDiagnostics"), key + " runtime present");
            Check(types.Any(t => adapter.GetString(t.Name) == "GeneratedNativeCalls"), key + " generated wrappers present");
            Check(adapter.ManifestResources.Any(h => adapter.GetString(adapter.GetManifestResource(h).Name) == "TiaMcp.NativeCallCoverage.json"),
                key + " coverage embedded");
            var native = adapter.AssemblyReferences.Select(h => adapter.GetAssemblyReference(h))
                .Where(a => adapter.GetString(a.Name).StartsWith("Siemens.Engineering", StringComparison.Ordinal)).ToArray();
            var names = native.Select(a => adapter.GetString(a.Name)).Order(StringComparer.Ordinal).ToArray();
            Check(names.SequenceEqual(modules.Keys.Order(StringComparer.Ordinal)),
                key + " expected native module set: " + string.Join(", ", names)
                + " (matrix: " + string.Join(", ", modules.Keys.Order(StringComparer.Ordinal)) + ")");
            Check(native.All(a => modules.TryGetValue(adapter.GetString(a.Name), out var expected) && a.Version == expected.Version),
                key + " exact native reference versions");
            Check(native.All(a => modules.TryGetValue(adapter.GetString(a.Name), out var expected) && Token(adapter, a) == Token(expected)),
                key + " exact native reference tokens");
            Check(!Directory.GetFiles(folder, "Siemens*.dll").Any(), key + " no copied Siemens DLL");
        }
    }

    private static bool Matches(MetadataReader reader, AssemblyReference reference, IReadOnlyDictionary<string, AssemblyName> modules) =>
        modules.TryGetValue(reader.GetString(reference.Name), out var expected) && reference.Version == expected.Version
        && Token(reader, reference) == Token(expected);

    private static string Token(MetadataReader reader, AssemblyReference reference) =>
        Convert.ToHexString(reader.GetBlobBytes(reference.PublicKeyOrToken)).ToLowerInvariant();

    private static string Token(AssemblyName name) => Convert.ToHexString(name.GetPublicKeyToken() ?? []).ToLowerInvariant();

    private static string Identity(MetadataReader reader, AssemblyReference reference) =>
        reader.GetString(reference.Name) + " " + reference.Version + " " + Token(reader, reference);
}

internal sealed class ExplosiveToString { public int Calls; public override string ToString() { Calls++; throw new Exception("Must never be called"); } }
