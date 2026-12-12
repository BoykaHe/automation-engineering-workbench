using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Contracts.Candidates;
using TiaMcp.Core.Security;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Shared;
using TiaMcpServer.ModelContextProtocol;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    internal sealed partial class GenerationTools
    {
        internal bool FoundationPagesApply { get; init; }
        internal GenerationExecutionSession ExecutionSession => executionSession ?? TiaMcp.FoundationHost.HostConfiguration.Current.Generation;

        [McpServerTool(Name = "PlanProjectGeneration"),
                Description("[L1][Project][READ] Expand an exact standard package and structured machine against the bound project's complete READ " +
                "inventory, or plan a new project in a connected unbound portal. Session release must match. Returns deterministic tiamcp.plan/1 with " +
                "deciding arguments, observed inventories, approved preview projections, forbidden objects, effect declarations and artifact hashes. Only " +
                "expectedPlanHash is filled later from each tool's own matched preview. External sources use the root; generated blocks move to declared " +
                "groups. No native writes. Unprovable readback conflicts; unavailable phases are skipped. Plans belong to this MCP session and binding; " +
                "inspect before apply.")]
        public CallToolResult PlanProjectGeneration(
            [Description("Exact installed package id.")] string packageId,
            [Description("Exact installed SemVer version.")] string version,
            [Description("Structured tiamcp.machine/1; existing mode supplies the bound project file, new mode supplies an absolute directory and project " +
                "name.")] ToolArguments machine,
            [Description("Exact existing unknown-outcome object keys personally verified for adoption; never permits overwriting.")] string[]? adopt = null)
            =>
                Execute("PlanProjectGeneration", () => ExecutionSession
                    .Plan(store().GenerationPackage(packageId, version), machine.Json.GetRawText(), adopt));

        [McpServerTool(Name = "ApplyGenerationPlan"),
                Description("[L1][Project][WRITE] Preview a stored generation plan by default. Execute with dryRun=false, exact fresh expectedPlanHash and " +
                "expectedProjectFile. One Workbench plan approval covers selected steps. Active runs fence all other session writes, including attached " +
                "panel writes. Cancellation stops between steps; earlier writes remain. New projects rebind within the run only after verified process, " +
                "path, epoch and empty-tree readback. Source steps use their own preview, compare approved deciding fields, inventories and witness " +
                "constraints, fill only expectedPlanHash, then use existing admission/precheck/hash checks/audit/worker lane and verify effects. Stop on " +
                "refusal, failure, unknown or divergence; retain completed writes and run facts, never retry. Replan to approve changes. Freshness is " +
                "checked before approval and the first write; approved runs have 4-hour/10000-step caps. Optional phases must include dependencies.")]
        public CallToolResult ApplyGenerationPlan(
            [Description("planId returned in this MCP session.")] string planId,
            [Description("Exact planHash from planning; required even for preview.")] string expectedPlanHash,
            [Description("Exact existing or predicted new project file recorded by the plan.")] string expectedProjectFile,
            [Description("Optional phase names; dependencies must be selected too.")] string[]? phases = null,
            [Description("true previews without approval/write audit; false executes the reviewed plan.")] bool dryRun = true)
            => Execute("ApplyGenerationPlan", () => ExecutionSession.Apply(planId, expectedPlanHash, expectedProjectFile, phases, dryRun));

        [McpServerTool(Name = "GetGenerationRun"),
                Description("[L1][Project][READ] Read an append-only tiamcp.run/1 generation record under the host data folder, including steps, outcomes, " +
                "evidence, audit requestIds and stopping reason. Survives host restarts; an interrupted step is unknown and never replayed. This reads local " +
                "records only, without a bound project.")]
        public CallToolResult GetGenerationRun([Description("Exact runId returned by ApplyGenerationPlan.")] string runId)
            => Execute("GetGenerationRun", () => ExecutionSession.ReadRun(runId));

        private CallToolResult Execute(string name, Func<CallToolResult> operation)
        {
            try
            {
                var result = operation();
                bool page = name == "PlanProjectGeneration" || name == "ApplyGenerationPlan" && !FoundationPagesApply;
                return page ? ResponseGuardTool.Guard(result, name, null) : result;
            }
            catch (GenerationCallRejectionException ex) { return McpServer.V4Reject(name, ex.Error, ex.Evidence); }
            catch (GenerationValidationException ex)
            {
                var first = ex.Errors.First();
                var data = new JsonObject { ["validationErrors"] = new JsonArray(ex.Errors.Select(issue =>
                    (JsonNode)new JsonObject { ["path"] = issue.Path, ["rule"] = issue.Rule, ["message"] = issue.Message }).ToArray()) };
                return McpServer.V4Reject(name, new Error(first.Message, new InvalidArgumentDetails(first.Path, Array.Empty<string>())), data);
            }
            catch (ArgumentException ex) {
                return McpServer.V4Reject(name, new Error(ex.Message, new InvalidArgumentDetails(ex.ParamName ?? "", Array.Empty<string>()))); }
            catch (GenerationPersistenceUnknownException ex)
            { return McpServer.V4Result(name, new JsonObject { ["runId"] = ex.RunId, ["rollbackPerformed"] = false },
                new Error(ex.Message, new OutcomeUnknownDetails("generation-record", new Dictionary<string, JsonElement>())),
                Outcome.Unknown, Execution.Unknown, Completeness.Unknown, current: true); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return McpServer
                    .V4Reject(name,
                        new Error("Generation record/staging I/O failed; inspect retained evidence before replanning.",
                            new IoFailedDetails("generation", null)));
            }
        }
    }

    internal sealed class GenerationCallRejectionException : Exception
    {
        internal Error Error { get; }
        internal JsonObject? Evidence { get; }
        internal GenerationCallRejectionException(Error error, JsonObject? evidence = null) : base(error.Message) { Error = error; Evidence = evidence; }
    }

    internal sealed class GenerationPersistenceUnknownException : IOException
    {
        internal string RunId { get; }
        internal GenerationPersistenceUnknownException(string runId, Exception inner)
            : base("Generation evidence could not be persisted after dispatch; inspect run " + runId
                    + ", inspect the target and replan. Never replay. GetSessionState lists unsettled request IDs.", inner) {
                RunId = runId; }
    }

    internal sealed partial class GenerationExecutionSession
    {
        private sealed record Stored(GenerationPlanningResult Result, string Binding, string Project, string Release, DateTimeOffset Expires,
                string BoundProject, Dictionary<string, string> SoftwarePaths);
        private readonly Dictionary<string, Stored> plans = new(StringComparer.Ordinal);
        private readonly object sync = new();
        private readonly Func<string> root;
        private readonly Func<string, JsonObject, Func<CallToolResult?>?, CallToolResult> call;
        private readonly Func<string, ToolDescriptor?> descriptor;
        private readonly Func<PendingApproval, ApprovalSettings, System.Threading.CancellationToken, System.Threading.Tasks.Task<ApprovalOutcome>> wait;
        private readonly Func<DateTimeOffset> now;
        private readonly Func<bool> cancelled;
        private readonly TimeSpan maximumDuration;
        private readonly int maximumSteps;
        internal GenerationExecutionSession(Func<string>? root = null,
            Func<string, JsonObject, Func<CallToolResult?>?, CallToolResult>? call = null,
            Func<string, ToolDescriptor?>? descriptor = null,
            Func<PendingApproval, ApprovalSettings, System.Threading.CancellationToken, System.Threading.Tasks.Task<ApprovalOutcome>>? wait = null,
            Func<DateTimeOffset>? now = null, Func<bool>? cancelled = null, TimeSpan? maximumDuration = null, int maximumSteps = 10000)
        {
            this.root = root ?? (() => Path.Combine(DataLocations.Current.Root ?? throw new IOException("Data directory unavailable."), "generation"));
            this.call = call
                ?? ((name, args, check) => McpServer
                    .DispatchGenerationStep(name, new ToolArguments(JsonSerializer.SerializeToElement(args)), check ?? (() => null)));
            this.descriptor = descriptor ?? (name => McpServer.CatalogView.Find(name));
            this.wait = wait
                ?? ((pending, settings, token) => McpServer.ApprovalWaitOverrideForTests?.Invoke(pending, settings, token) ?? ApprovalClient
                    .Wait(pending, settings, token));
            this.now = now ?? (() => DateTimeOffset.UtcNow);
            this.cancelled = cancelled ?? (() => false);
            this.maximumDuration = maximumDuration ?? TimeSpan.FromHours(4);
            if (this.maximumDuration <= TimeSpan.Zero || maximumSteps < 1 || maximumSteps > 10000) throw new ArgumentException("Invalid generation run caps.");
            this.maximumSteps = maximumSteps;
        }
        private GenerationRunStore Records => new(Path.Combine(root(), "runs"));
        private JsonObject Read(string name, JsonObject? arguments = null, bool requireComplete = true)
            => ReadData(name, arguments, requireComplete, out var body)
                ?? throw new GenerationCallRejectionException(new Error("Complete project readback is required from " + name + ".",
                    new PreconditionFailedDetails("generation-readback", name)),
                    new JsonObject { ["readTool"] = name, ["result"] = body?.DeepClone() });

        private JsonObject? ReadData(string name, JsonObject? arguments, bool requireComplete, out JsonObject? body)
        {
            body = Body(call(name, arguments ?? new JsonObject(), null));
            if ((bool?)body?["ok"] != true || requireComplete && (string?)body?["meta"]?["completeness"] != "complete"
                || body?["meta"]?["paging"] is JsonObject paging && (bool?)paging["complete"] == false)
                return null;
            return body!["data"]!.AsObject();
        }

        private (string Binding, string Project) Target(bool allowUnbound = false)
        {
            var state = Read("GetSessionState", requireComplete: false)["sessionState"];
            var identity = state?["binding"]?["identity"] as JsonObject;
            string? project = (string?)identity?["projectPath"];
            if ((bool?)state?["connected"] != true)
                throw new GenerationCallRejectionException(new Error(SessionBehavior.PortalRequired,
                            new PreconditionFailedDetails("portal-connected", "ConnectPortal")));
            if (string.IsNullOrEmpty(project))
            {
                if (!allowUnbound)
                    throw new GenerationCallRejectionException(new Error("No project is open. Open a project before planning for an existing project.",
                        new ProjectNotBoundDetails()));
                return (PendingApproval.Canonical(identity ?? new JsonObject()), "");
            }
            if (identity?["processId"] == null || identity?["processStartUtc"] == null || identity?["generation"] == null)
                throw new GenerationCallRejectionException(new Error("Verified process and project binding identity are required.",
                            new PreconditionFailedDetails("generation-identity", project)));
            return (PendingApproval.Canonical(identity), project ?? "");
        }
    }
}
