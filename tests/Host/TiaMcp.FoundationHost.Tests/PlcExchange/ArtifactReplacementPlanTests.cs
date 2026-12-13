using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.FoundationHost;
using Xunit;
using TiaMcp.McpSdk;

// BuildAndImportPlcArtifact with overwrite=true: the preview reads the object the artifact would replace and issues a plan hash; a
// replacing apply needs it. The fake worker answers the artifact actions like PlcOrganisationAdapter (ArtifactPlanDispatchTests drives
// that code); it uses only TargetStatePolicy members that predate this rule, so the rows also run on the previous host.
[Collection(BundleSelectionCollection.Name)]
public sealed class ArtifactReplacementPlanTests
{
    private const string Tool = "BuildAndImportPlcArtifact";
    private DateTime modified = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);
    private bool exists = true;
    private int imports;
    private readonly List<string> actions = new();

    private TargetState[] States() => exists
        ? new[] { new TargetState("UDT", "Drive", "", modified, modified, fingerprintStatus: "unsupported-release") }
        : Array.Empty<TargetState>();

    private JsonNode? Handle(string operation, JsonObject input)
    {
        var request = input["request"]!;
        string action = (string)request["Action"]!;
        actions.Add(action);
        Assert.Equal(Tool, (string?)request["Operation"]);
        if (action == "readTypeTarget")
        {
            Assert.True((bool?)input["dryRun"]);
            Assert.Equal("Drive", (string?)request["Name"]);
            var states = States();
            return JsonNode.Parse(TiaMcp.PlcWorker.WorkerJson.Serialize(new { Found = true,
                Data = new Dictionary<string, object?> { ["TargetState"] = states, ["StateDigest"] = StateDigest(states) } }));
        }
        Assert.Equal("importType", action);
        try { RequirePlan((string?)request["ExpectedPlanHash"] ?? "", States()); }
        catch (AdapterPreconditionException refusal)
        {
            var evidence = new JsonObject { ["parameter"] = refusal.ParamName, ["mayHaveChanged"] = false,
                ["status"] = refusal.IsArgument ? "InvalidParams" : "ReadOrWriteFailed" };
            if (refusal.Condition != null) evidence["condition"] = refusal.Condition;
            return new JsonObject { ["MayHaveChanged"] = false, ["OutcomeUnknown"] = false, ["Failure"] = new JsonObject {
                ["Code"] = nameof(AdapterPreconditionException), ["Message"] = refusal.Message, ["Evidence"] = evidence } };
        }
        imports++;
        return new JsonObject { ["Found"] = true, ["MayHaveChanged"] = true };
    }

    // The target half of a plan hash.
    private static string StateDigest(TargetState[] states)
        => TargetStatePolicy.PlanHash("", "", "", "", "", "", true, null, null, "", states).Substring(32);

    private static void RequirePlan(string expected, TargetState[] states)
    {
        if (expected.Length == 0)
        {
            if (states.Length != 0) throw new AdapterPreconditionException("overwrite requires the planHash of a dryRun preview.", "expectedPlanHash");
            return;
        }
        if (TargetStatePolicy.Mismatch(expected, expected.Substring(0, Math.Min(32, expected.Length)) + StateDigest(states)) is string reason)
            throw AdapterPreconditionException.Failed("The reviewed import plan changed. Preview the import again.", reason, "expectedPlanHash");
    }

    // expectedPlanHash null omits the key, as a caller that never previewed.
    private static JsonObject Arguments(bool dryRun, string? expectedPlanHash = null)
    {
        var arguments = new JsonObject { ["softwarePath"] = "PLC", ["kind"] = "udt", ["dryRun"] = dryRun, ["overwrite"] = true,
            ["compileAfter"] = false, ["spec"] = new JsonObject { ["name"] = "Drive",
                ["members"] = new JsonArray(new JsonObject { ["name"] = "Speed", ["datatype"] = "Real" }) } };
        if (expectedPlanHash != null) arguments["expectedPlanHash"] = expectedPlanHash;
        return arguments;
    }

    private async Task<JsonNode> Call(object arguments)
    {
        using var worker = new DirectoryImportRegressionTests.Worker(Handle);
        var raw = FamilyToolContract.Create(worker, "15.1").Single(t => t.ProtocolTool.Name == Tool);
        var entry = new FoundationV4Tool(raw, "15.1", () => new ApprovalSettings(false, 5));
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("15.1", worker: worker, replacementTool: entry);
        using var session = fixture.EnterSession();
        return (await fixture.Call(Tool, arguments)).Structured()!;
    }

    private async Task<string> Preview()
    {
        var body = await Call(Arguments(true));
        Assert.True((bool?)body["ok"], body.ToJsonString());
        string hash = (string)body["data"]!["evidence"]!["planHash"]!;
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(exists ? 1 : 0, body["data"]!["evidence"]!["targetState"]!.AsArray().Count);
        return hash;
    }

    [Fact]
    public async Task Replacing_an_existing_object_without_the_preview_hash_is_refused()
    {
        var body = await Call(Arguments(false));
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("/expectedPlanHash", (string?)body["error"]?["details"]?["parameter"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.Equal(0, imports);
    }

    [Fact]
    public async Task Replacing_with_the_preview_hash_proceeds()
    {
        string hash = await Preview();
        var body = await Call(Arguments(false, hash));
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal(1, imports);
    }

    [Fact]
    public async Task A_target_changed_since_the_preview_is_stale()
    {
        string hash = await Preview();
        modified = modified.AddMinutes(1);
        var body = await Call(Arguments(false, hash));
        Assert.Equal("PLAN_STALE", (string?)body["error"]?["code"]);
        Assert.Equal("target-changed", (string?)body["error"]?["details"]?["reason"]);
        Assert.Equal(0, imports);
    }

    [Fact]
    public async Task A_changed_spec_is_stale_before_dispatch()
    {
        string hash = await Preview();
        actions.Clear();
        var body = await Call(new { softwarePath = "PLC", kind = "udt", dryRun = false, overwrite = true, compileAfter = false,
            expectedPlanHash = hash, spec = new { name = "Drive", members = new[] { new { name = "Speed", datatype = "Int" } } } });
        Assert.Equal("PLAN_STALE", (string?)body["error"]?["code"]);
        Assert.Equal("arguments-or-target", (string?)body["error"]?["details"]?["reason"]);
        Assert.Empty(actions);
        Assert.Equal(0, imports);
    }

    [Fact]
    public async Task An_overwrite_preview_without_a_bound_project_is_project_not_bound()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("15.1");
        using var session = fixture.EnterSession();
        var body = (await fixture.Call(Tool, Arguments(true))).Structured()!;
        Assert.True((string?)body["error"]?["code"] == "PROJECT_NOT_BOUND", body.ToJsonString());
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
    }

    [Fact]
    public async Task A_new_object_needs_no_hash()
    {
        exists = false;
        var body = await Call(Arguments(false));
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal(1, imports);
    }
}
