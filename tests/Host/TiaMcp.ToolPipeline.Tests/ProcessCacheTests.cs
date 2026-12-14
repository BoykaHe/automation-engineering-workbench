using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using Xunit;
using Foundation = TiaMcp.FoundationHost;
using TiaMcp.ToolPipeline.ModelContextProtocol;

// ARCH-5C: release-derived descriptors, compiled schemas and ledger lookups are built once per process and shared read-only.
// Sessions keep their own state; every consumer that rewrites a descriptor receives a private copy.
[CollectionDefinition(nameof(ProcessCacheTests), DisableParallelization = true)]
public sealed class ProcessCacheTestsCollection { }

// The declaration tests change the host release key, so this class runs alone.
[Collection(nameof(ProcessCacheTests))]
public sealed class ProcessCacheTests
{
    public static IEnumerable<object[]> Releases()
        => new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" }.Select(key => new object[] { key });

    [Fact]
    public void A_key_is_built_once_and_returns_the_same_instance()
    {
        int builds = 0;
        var cache = new ProcessCache<string, object>(key => { Interlocked.Increment(ref builds); return new object(); }, StringComparer.Ordinal);
        var first = cache.Get("21");
        Assert.Same(first, cache.Get("21"));
        Assert.NotSame(first, cache.Get("20"));
        Assert.Equal(2, builds);
    }

    [Fact]
    public async Task Concurrent_first_access_builds_once()
    {
        int builds = 0;
        using var gate = new ManualResetEventSlim();
        var cache = new ProcessCache<string, object>(key =>
        {
            Interlocked.Increment(ref builds);
            Thread.Sleep(50);
            return new object();
        });
        var readers = Enumerable.Range(0, 16).Select(_ => Task.Run(() => { gate.Wait(); return cache.Get("21"); })).ToArray();
        gate.Set();
        var results = await Task.WhenAll(readers);
        Assert.Equal(1, builds);
        Assert.All(results, result => Assert.Same(results[0], result));
    }

    [Fact]
    public async Task A_failure_under_concurrent_readers_reaches_every_reader_and_the_next_read_rebuilds()
    {
        const int Readers = 16;
        int builds = 0, arrived = 0;
        var threads = new Thread?[Readers];
        var cache = new ProcessCache<string, object>(key =>
        {
            if (Interlocked.Increment(ref builds) > 1) return new object();
            // Counting arrivals alone leaves a gap before Get. Only release the failure once every other reader is blocked inside it.
            var builder = Thread.CurrentThread;
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref arrived) == Readers &&
                threads.All(thread => thread != null && (thread == builder || (thread.ThreadState & ThreadState.WaitSleepJoin) != 0)),
                TimeSpan.FromSeconds(10)), "Not every reader was waiting for the same build within 10 s.");
            throw new InvalidDataException("first build");
        });
        // Dedicated readers can all enter Get even when the thread pool has fewer workers than readers.
        var readers = Enumerable.Range(0, Readers).Select(index => Task.Factory.StartNew(() =>
        {
            threads[index] = Thread.CurrentThread;
            Interlocked.Increment(ref arrived);
            try { cache.Get("21"); return null; }
            catch (InvalidDataException error) { return error; }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        var failures = await Task.WhenAll(readers);
        Assert.All(failures, failure => Assert.Same(failures[0], Assert.IsType<InvalidDataException>(failure)));
        Assert.Equal(1, builds);
        Assert.Equal(0, cache.Count);
        var rebuilt = cache.Get("21");
        Assert.Same(rebuilt, cache.Get("21"));
        Assert.Equal(2, builds);
    }

    [Fact]
    public void A_failed_build_is_not_kept()
    {
        int builds = 0;
        var cache = new ProcessCache<string, string>(key => ++builds == 1 ? throw new InvalidDataException("first") : key + builds);
        Assert.Throws<InvalidDataException>(() => cache.Get("21"));
        Assert.Equal("212", cache.Get("21"));
        Assert.Equal("212", cache.Get("21"));
        Assert.Equal(2, builds);
    }

    [Theory, MemberData(nameof(Releases))]
    public void Cached_declarations_equal_a_fresh_build_and_are_private_copies(string release)
    {
        string previous = HostConfiguration.ReleaseKey;
        HostConfiguration.ReleaseKey = release;
        try
        {
            var methods = ReleaseCatalogData.Releases[release].Declarations(release)
                .Concat(FamilyToolDeclarations.Methods(release)).Distinct().ToArray();
            var catalog = DeclaredToolCache.Catalog(release);
            Assert.Equal(ReleaseCatalogData.Releases[release].Declarations(release).Select(ReleaseCatalogData.Name), catalog.Select(d => d.Name));
            int compared = 0;
            foreach (var method in methods)
            {
                string name = ReleaseCatalogData.Name(method);
                var fresh = DeclaredToolCache.Build(name, method, release, release);
                var first = DeclaredToolCache.Describe(name, method, release);
                var second = DeclaredToolCache.Describe(name, method, release);
                Assert.Equal(Serialize(fresh), Serialize(first));
                Assert.Equal(Serialize(fresh), Serialize(second));
                Assert.NotSame(first, second);
                Assert.NotSame(first.Tool, second.Tool);
                if (first.Tool.Annotations != null) Assert.NotSame(first.Tool.Annotations, second.Tool.Annotations);
                compared++;
            }
            foreach (var descriptor in catalog)
                Assert.Equal(Serialize(DeclaredToolCache.Build(descriptor.Name,
                        methods.First(m => ReleaseCatalogData.Name(m) == descriptor.Name), release, release)),
                    Serialize(descriptor));
            Assert.True(compared > 50, release + ": too few declarations compared: " + compared);
        }
        finally { HostConfiguration.ReleaseKey = previous; }
    }

    [Fact]
    public void Rewriting_a_received_declaration_leaves_later_readers_unchanged()
    {
        string previous = HostConfiguration.ReleaseKey;
        HostConfiguration.ReleaseKey = "21";
        try
        {
            var method = ReleaseCatalogData.Releases["21"].Declarations("21").First();
            string name = ReleaseCatalogData.Name(method);
            var original = Serialize(DeclaredToolCache.Describe(name, method, "21"));
            var received = DeclaredToolCache.Describe(name, method, "21");
            received.Tool.Description = "rewritten";
            received.Tool.InputSchema = JsonSerializer.SerializeToElement(new JsonObject { ["type"] = "object" });
            received.Tool.Annotations = new ToolAnnotations { ReadOnlyHint = false };
            received.ImplementationRequired = ["rewritten"];
            Assert.Equal(original, Serialize(DeclaredToolCache.Describe(name, method, "21")));
            var catalog = DeclaredToolCache.Catalog("21");
            catalog[0].Tool.Description = "rewritten";
            Assert.NotEqual("rewritten", DeclaredToolCache.Catalog("21")[0].Tool.Description);
        }
        finally { HostConfiguration.ReleaseKey = previous; }
    }

    [Theory, MemberData(nameof(Releases))]
    public void Two_catalogs_serve_identical_tools_without_sharing_descriptors(string release)
    {
        string previous = HostConfiguration.ReleaseKey;
        HostConfiguration.ReleaseKey = release;
        try
        {
            using var worker = new MetadataWorker();
            var first = new FoundationCatalog(release, Foundation.LegacyHostToolRegistry.Create(worker, release, false, hostPorts: false));
            var second = new FoundationCatalog(release, Foundation.LegacyHostToolRegistry.Create(worker, release, false, hostPorts: false));
            Assert.Equal(first.IncludingUnavailable.Keys, second.IncludingUnavailable.Keys);
            foreach (var (name, descriptor) in first.IncludingUnavailable)
            {
                Assert.Equal(Serialize(descriptor), Serialize(second.IncludingUnavailable[name]));
                Assert.NotSame(descriptor.Tool, second.IncludingUnavailable[name].Tool);
            }
        }
        finally { HostConfiguration.ReleaseKey = previous; }
    }

    [Fact]
    public void Typed_input_contracts_and_compiled_schemas_are_shared_per_key()
    {
        Assert.Same(TypedToolInput.For(typeof(ToolArguments)), TypedToolInput.For(typeof(ToolArguments)));
        Assert.Same(TypedToolInput.For(typeof(ToolArguments)), TypedToolInput.For(typeof(ToolArguments?)));
        Assert.NotSame(TypedToolInput.For(typeof(ToolArguments)), TypedToolInput.For(typeof(Scalar)));
        Assert.Null(TypedToolInput.For(typeof(string)));
        var text = """{"type":"object","additionalProperties":false,"properties":{"name":{"type":"string","minLength":1}},"required":["name"]}""";
        var schema = JsonSerializer.Deserialize<JsonElement>(text);
        var compiled = InputSchema.ForTool(schema);
        Assert.Same(compiled, InputSchema.ForTool(JsonSerializer.Deserialize<JsonElement>(text)));
        Assert.NotSame(compiled, InputSchema.ForTool(JsonSerializer.Deserialize<JsonElement>(text.Replace("\"minLength\":1", "\"minLength\":2"))));
        Assert.Equal(new InputSchema(schema).Json.GetRawText(), compiled.Json.GetRawText());
        var missing = JsonSerializer.Deserialize<JsonElement>("{}");
        Assert.Equal(new InputSchema(schema).Validate(missing, "arguments")?.Message, compiled.Validate(missing, "arguments")?.Message);
    }

    [Theory, MemberData(nameof(Releases))]
    public void Behavior_tables_are_private_copies_of_one_release_table(string release)
    {
        var first = BehaviorCapabilities.Table(typeof(ProcessCacheTests).Assembly, release);
        var second = BehaviorCapabilities.Table(typeof(ToolHostPipeline).Assembly, release);
        Assert.NotSame(first, second);
        Assert.True(JsonNode.DeepEquals(first, second));
        string expected = second.ToJsonString();
        first.Clear();
        Assert.Equal(expected, BehaviorCapabilities.Table(typeof(ProcessCacheTests).Assembly, release).ToJsonString());
        foreach (var row in second.OfType<JsonObject>())
        {
            string family = (string)row["family"]!;
            var state = BehaviorCapabilities.Released(release, family) == BehaviorPolicy.SafeV4 ? "safe-v4" : "current";
            Assert.Equal(state, (string?)row["state"]);
            foreach (string entry in row["entries"]!.AsArray().GetValues<string>())
                Assert.Equal(BehaviorCapabilities.EntryPolicy(typeof(ProcessCacheTests).Assembly, release, entry, BehaviorPolicy.NotApplicable),
                    BehaviorCapabilities.EntryPolicy(typeof(ToolHostPipeline).Assembly, release, entry, BehaviorPolicy.NotApplicable));
        }
        Assert.Equal(BehaviorPolicy.NotApplicable,
            BehaviorCapabilities.EntryPolicy(typeof(ProcessCacheTests).Assembly, release, "NoSuchToolEntry", BehaviorPolicy.NotApplicable));
    }

    [Fact]
    public void A_failed_catalog_build_is_not_kept()
    {
        string previous = HostConfiguration.ReleaseKey;
        HostConfiguration.ReleaseKey = "21";
        try
        {
            // An unknown release fails inside the cached build; each read rebuilds and fails the same way.
            Assert.Throws<KeyNotFoundException>(() => DeclaredToolCache.Catalog("99"));
            Assert.Throws<KeyNotFoundException>(() => DeclaredToolCache.Catalog("99"));
            Assert.NotEmpty(DeclaredToolCache.Catalog("21"));
        }
        finally { HostConfiguration.ReleaseKey = previous; }
    }

    [Fact]
    public void Only_ledger_entries_are_cached_and_unknown_names_keep_their_fallback()
    {
        var assembly = typeof(ProcessCacheTests).Assembly;
        int before = BehaviorCapabilities.CachedEntryFamilies;
        for (int i = 0; i < 50; i++)
        {
            string name = "CallerSupplied" + Guid.NewGuid().ToString("N");
            Assert.False(BehaviorCapabilities.IsLedgerEntry("21", name));
            Assert.Equal(BehaviorPolicy.NotApplicable, BehaviorCapabilities.EntryPolicy(assembly, "21", name, BehaviorPolicy.NotApplicable));
            Assert.Equal(BehaviorPolicy.Current, BehaviorCapabilities.EntryPolicy(assembly, "21", name, BehaviorPolicy.Current));
        }
        Assert.Equal(before, BehaviorCapabilities.CachedEntryFamilies);
        var entry = BehaviorCapabilities.Table(assembly, "21").OfType<JsonObject>().SelectMany(row => row["entries"]!.AsArray().GetValues<string>())
            .First(name => BehaviorCapabilities.IsLedgerEntry("21", name));
        var policy = BehaviorCapabilities.EntryPolicy(assembly, "21", entry, BehaviorPolicy.NotApplicable);
        Assert.NotEqual(BehaviorPolicy.NotApplicable, policy);
        Assert.Equal(policy, BehaviorCapabilities.EntryPolicy(assembly, "21", entry, BehaviorPolicy.NotApplicable));
        Assert.InRange(BehaviorCapabilities.CachedEntryFamilies, 1, int.MaxValue);
    }

    private static string Serialize(ToolDescriptor descriptor) => new JsonObject
    {
        ["name"] = descriptor.Name, ["rawDescription"] = descriptor.RawDescription,
        ["tool"] = JsonSerializer.SerializeToNode(descriptor.Tool, McpJsonUtilities.DefaultOptions),
        ["classification"] = descriptor.Classification == null ? null : new JsonObject { ["level"] = descriptor.Classification.Level,
            ["domain"] = descriptor.Classification.Domain, ["operation"] = descriptor.Classification.Operation,
            ["batchRead"] = descriptor.Classification.BatchRead, ["batchWrite"] = descriptor.Classification.BatchWrite },
        ["signature"] = descriptor.Signature,
        ["parameters"] = new JsonArray(descriptor.Parameters.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["friendlyType"] = p.FriendlyType,
            ["clrType"] = p.ClrType, ["required"] = p.Required, ["defaultJson"] = p.DefaultJson, ["defaultText"] = p.DefaultText,
            ["description"] = p.Description, ["synthesized"] = p.Synthesized,
            ["allowedValues"] = new JsonArray(p.AllowedValues.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()) }).ToArray()),
        ["dryRun"] = new JsonObject { ["present"] = descriptor.DryRun.Present, ["default"] = descriptor.DryRun.Default },
        ["candidateFamily"] = descriptor.CandidateFamily, ["execution"] = descriptor.Execution,
        ["implementationRequired"] = new JsonArray(descriptor.ImplementationRequired.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()),
        ["implementationSchema"] = JsonNode.Parse(descriptor.ImplementationSchema.GetRawText())
    }.ToJsonString();

    private sealed class MetadataWorker : Foundation.IFoundationWorker
    {
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
            => throw new InvalidOperationException("Building the catalog must not dispatch a worker operation.");
        public void Dispose() { }
    }
}
