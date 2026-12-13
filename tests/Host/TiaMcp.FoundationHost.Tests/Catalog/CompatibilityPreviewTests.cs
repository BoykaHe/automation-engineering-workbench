using System.Reflection;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

public sealed class CompatibilityPreviewTests
{
    [Fact]
    public void CreateDevice_registers_the_method_classified_as_a_write()
    {
        var methods = typeof(TiaMcp.ToolPipeline.ModelContextProtocol.HardwareDevicesTools).GetMethods();
        var registered = Assert.Single(methods, method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name == "CreateDevice");
        Assert.Equal("CreateDeviceV4", registered.Name);
        Assert.Equal("WRITE", TiaMcp.Logic.ModelContextProtocol.ToolMetadata.RuntimeOperation(registered.Name));
    }

    [Fact]
    public void MovePreviewExposesItsNativeHashAndBoundProjectToThePlanner()
    {
        const string project = "C:/Projects/original.ap21";
        string hash = new string('b', 64);
        var service = new TiaMcp.ToolPipeline.Siemens.Services.PlcOrganisationPortService((_, arguments) => {
            Assert.True((bool?)arguments["request"]?["DryRun"]);
            return new JsonObject { ["Message"] = "Move preview", ["Meta"] = new JsonObject {
                ["planHash"] = hash, ["dryRun"] = true, ["operationSuccess"] = true, ["mayHaveChanged"] = false } };
        }, () => true, () => project);
        var result = new TiaMcp.ToolPipeline.ModelContextProtocol.PlcOrganisationTools(service)
            .MoveBlockToGroupV4("PLC", "Motor", "Target");
        Assert.True((bool?)result.Structured()?["ok"]);
        var projection = TiaMcp.Logic.Generation.StepReviewRules.Project(result.Structured()!["data"]!.AsObject());
        Assert.Equal(hash, (string?)projection["planHash"]);
        Assert.Equal(project, (string?)projection["projectFile"]);
    }

    [Fact]
    public void OldReleaseDevicePreviewBindsArgumentsAndProjectBeforeServiceAccess()
    {
        using var worker = new PlanWorker();
        using var foundationWorker = new FakeWorker();
        var shared = LegacyHostToolRegistry.Create(foundationWorker, "21", false, hostPorts: false);
        using var pipeline = new TiaMcp.FoundationHost.ToolHostPipeline("21", worker, shared);
        using var session = pipeline.EnterSession();
        var tools = new TiaMcp.ToolPipeline.ModelContextProtocol.HardwareDevicesTools(null!);
        var preview = tools.CreateDeviceFromRequest("article", "version", "Device");
        Assert.True((bool?)preview.Structured()?["ok"]);
        Assert.False(preview.Structured()!["data"]!["plannedChanges"]!.AsObject().ContainsKey("family"));
        var explicitDefault = tools.CreateDeviceV4("article", "version", "Device", family: "S7-1500");
        Assert.Equal("S7-1500", (string?)explicitDefault.Structured()!["data"]!["plannedChanges"]!["family"]);
        Assert.Equal((string?)preview.Structured()!["data"]!["planHash"], (string?)explicitDefault.Structured()!["data"]!["planHash"]);
        var panel = tools.CreateDeviceV4("6AV2 124-0GC01-0AX0", "16.0.0.0", "MCP_RC_HMI2", family: "HMI");
        Assert.Equal("HMI", (string?)panel.Structured()!["data"]!["plannedChanges"]!["family"]);
        string hash = (string)preview.Structured()!["data"]!["planHash"]!;
        Assert.Matches("^[0-9a-f]{64}$", hash);
        var stale = tools.CreateDeviceV4("different", "version", "Device", dryRun: false, confirm: true,
            expectedPlanHash: hash, expectedProjectFile: "C:/Projects/original.ap21");
        Assert.Equal("PLAN_STALE", (string?)stale.Structured()?["error"]?["code"]);
        var wrong = tools.CreateDeviceV4("article", "version", "Device", dryRun: false, confirm: true,
            expectedPlanHash: hash, expectedProjectFile: "C:/Projects/other.ap21");
        Assert.Equal("IDENTITY_MISMATCH", (string?)wrong.Structured()?["error"]?["code"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative.ap21")]
    [InlineData("C:")]
    [InlineData("C:relative.ap21")]
    public void GenericPreviewRejectsNonAbsoluteProjectBeforeDispatch(string project)
    {
        using var worker = new PlanWorker();
        using var foundationWorker = new FakeWorker();
        var shared = LegacyHostToolRegistry.Create(foundationWorker, "21", false, hostPorts: false);
        using var pipeline = new TiaMcp.FoundationHost.ToolHostPipeline("21", worker, shared);
        using var session = pipeline.EnterSession();
        int calls = 0;
        CallToolResult Execute() { calls++; return Host.V4Result("CreateDevice", new JsonObject(), completed: true); }
        var args = new JsonObject { ["name"] = "Device" };
        var preview = Host.RunWritePreview("CreateDevice", true, args, Execute);
        var hash = (string)preview.Structured()!["data"]!["planHash"]!;
        var result = Host.RunWritePreview("CreateDevice", false, args, Execute, hash, project);
        Assert.Equal("INVALID_ARGUMENT", (string?)result.Structured()?["error"]?["code"]);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void GenericPreviewIsCanonicalAndRequiresReviewedHash()
    {
        using var worker = new PlanWorker();
        using var foundationWorker = new FakeWorker();
        var shared = LegacyHostToolRegistry.Create(foundationWorker, "21", false, hostPorts: false);
        using var pipeline = new TiaMcp.FoundationHost.ToolHostPipeline("21", worker, shared);
        using var session = pipeline.EnterSession();
        int calls = 0;
        CallToolResult Execute() { calls++; return Host.V4Result("CreateDevice", new JsonObject(), completed: true); }
        var args = new JsonObject { ["name"] = "Device", ["version"] = "V1" };
        var reordered = new JsonObject { ["version"] = "V1", ["name"] = "Device" };
        var preview = Host.RunWritePreview("CreateDevice", true, args, Execute);
        string hash = (string)preview.Structured()!["data"]!["planHash"]!;
        Assert.Equal(hash, (string?)Host.RunWritePreview("CreateDevice", true, reordered, Execute).Structured()?["data"]?["planHash"]);
        Assert.True(Host.RunWritePreview("CreateDevice", false, args, Execute, "", "C:/Projects/original.ap21").IsError);
        Assert.Equal(0, calls);
        Assert.True((bool?)Host.RunWritePreview("CreateDevice", false, args, Execute, hash, "c:/projects/ORIGINAL.ap21")
            .Structured()?["ok"]);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ForwardedApprovalBindsMappedArgumentsAndRemainsSingleUse()
    {
        var source = new JsonObject { ["dryRun"] = false, ["confirm"] = true, ["expectedPlanHash"] = new string('a', 64),
            ["expectedProjectFile"] = "C:/Project.ap21", ["orderNumber"] = "article" };
        var preview = source.DeepClone().AsObject(); preview["dryRun"] = true;
        var item = new JsonObject { ["tool"] = "CreateDevice", ["arguments"] = preview, ["canonicalPlanHash"] = new string('a', 64) };
        var pending = PendingApproval.Create("foundation", "21", "Batch", "{}", "{}", 120);
        pending.BatchPlan = new JsonObject { ["expectedProjectFile"] = "C:/Project.ap21", ["items"] = new JsonArray(item) };
        using var grant = GenerationStepApproval.EnterBatchItem(new ApprovalOutcome(pending, false, null), 0, "CreateDevice", source);
        var mapped = source.DeepClone().AsObject(); mapped.Remove("orderNumber"); mapped["preferredMlfb"] = "article";
        using var forward = GenerationStepApproval.EnterForwardedTool("CreateDevice", source, "CreateHardwareDevice", mapped);
        var canonical = PendingApproval.Create("foundation", "21", "CreateHardwareDevice", mapped.ToJsonString(), "{}", 120);
        Assert.Null(GenerationStepApproval.Match(canonical)!.Reason);
        Assert.Equal("denied", GenerationStepApproval.Match(canonical)!.Reason);
    }

    private sealed class PlanWorker : TiaMcp.FoundationHost.IHostWorker
    {
        internal JsonObject Identity = new() { ["identity"] = new JsonObject { ["processId"] = 123, ["projectPath"] = "C:/Projects/original.ap21" } };
        public bool Faulted => false;
        public JsonNode? Binding => Identity;
        public object SessionKey { get; } = new();
        public JsonObject Snapshot() => new();
        public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(Snapshot());
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new NotSupportedException();
        public Task<IDisposable> Acquire(CancellationToken token) => throw new NotSupportedException();
        public Task<TiaMcp.FoundationHost
            .HostWorkerReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token) => throw new NotSupportedException();
        public void Dispose() { }
    }

}
