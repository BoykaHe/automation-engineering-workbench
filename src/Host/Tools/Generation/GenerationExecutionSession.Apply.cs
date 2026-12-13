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
using TiaMcp.McpSdk;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    internal sealed partial class GenerationExecutionSession
    {
        internal CallToolResult ReadRun(string runId) => McpServer.V4Result("GetGenerationRun", Records.Read(runId));
        internal CallToolResult Apply(string planId, string hash, string expectedProject, string[]? phases, bool preview)
        {
            using var digestScope = TiaMcp.FoundationHost.WriteDigest.Enter();
            Stored stored;
            lock (sync) if (!plans.TryGetValue(planId, out stored!))
                throw new GenerationCallRejectionException(new Error("Plan is not in this MCP session; replan.",
                        new PreconditionFailedDetails("generation-plan-session", planId)));
            var plan = stored.Result.Plan;
            if (stored.Release != McpServer.ReleaseKey || stored.Expires < now() || hash != plan.PlanHash
                || GenerationDocuments.PlanHash(stored.Result.CanonicalPlan) != hash || expectedProject != stored.Project)
                throw new GenerationCallRejectionException(new Error("Generation plan/hash/target is stale; replan.",
                            new PlanStaleDetails(Digest(plan.PlanHash), "plan-hash")));
            var selected = phases == null || phases.Length == 0 ? plan.Phases.Except(plan.Unavailable.Select(p => p.Phase)).ToHashSet(StringComparer.Ordinal)
                : phases.ToHashSet(StringComparer.Ordinal);
            if (selected.Any(p => !plan.Phases.Contains(p) || plan.Unavailable.Any(u => u.Phase == p)))
                throw new ArgumentException("Selected phase is unknown or unavailable.", nameof(phases));
            var steps = plan.Steps.Where(s => selected.Contains(s.Phase)).ToArray();
            if (steps.Any(s => s.DependsOn.Any(id => !steps.Any(d => d.Id == id))))
                throw new ArgumentException("Select every dependency phase.", nameof(phases));
            Check(stored, fresh: true);
            VerifyArtifacts(stored);
            if (preview || steps.Length == 0)
            {
                var selection = new JsonObject { ["dryRun"] = preview, ["plan"] = JsonNode.Parse(stored.Result.CanonicalPlan),
                    ["selectedSteps"] = JsonSerializer.SerializeToNode(steps.Select(s => s.Id)), ["wouldChange"] = steps.Length > 0 };
                if (!preview)
                {
                    selection["attempted"] = false;
                    selection["executed"] = false;
                }
                return McpServer.V4Result("ApplyGenerationPlan", selection);
            }
            string applyDigest = TiaMcp.FoundationHost.WriteDigest.Latest("ApplyGenerationPlan")
                ?? McpServer.PrepareWriteDigest("ApplyGenerationPlan", new JsonObject { ["planId"] = planId, ["expectedPlanHash"] = hash,
                    ["expectedProjectFile"] = expectedProject, ["phases"] = JsonSerializer.SerializeToNode(phases), ["dryRun"] = false });
            string parentId = AuditInvocation.CurrentRequestId ?? Guid.NewGuid().ToString("N");
            var settings = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
            var pending = Pending(plan, steps, stored.Binding, parentId, settings);
            pending.Validate();
            AuditInvocation.RecordCurrentRequest(plan.PlanHash);
            var records = Records;
            var run = new JsonObject { ["planId"] = planId, ["planHash"] = hash, ["release"] = stored.Release, ["parentRequestId"] = parentId,
                ["softwarePaths"] = JsonSerializer.SerializeToNode(stored.SoftwarePaths), ["actor"] = ActorScope.Actor,
                ["project"] = stored.Project, ["steps"] = JsonSerializer
                    .SerializeToNode(steps.Select(s => new { s.Id, s.Phase, s.Key, s.Tool, s.ArgumentDigest }), new JsonSerializerOptions {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
                ["plan"] = JsonNode.Parse(stored.Result.CanonicalPlan),
                ["caps"] = new JsonObject { ["maximumSteps"] = maximumSteps, ["maximumSeconds"] = maximumDuration.TotalSeconds } };
            var backup = steps.SingleOrDefault(s => s.Tool == "ArchiveSavedProject");
            if (backup != null) run["backupPath"] = backup.Arguments["archivePath"].GetString();
            string runId = records.Begin(run);
            ApprovalOutcome? approval = null;
            Error? auditError = null;
            int succeeded = 0; bool dispatched = false; string status = "rejected-before-operation", stopping = "approval", activePhase = ""; JsonObject? last =
                null;
            var facts = new RunFacts(plan);
            object sessionKey = TiaMcp.FoundationHost.HostConfiguration.Current.Worker.SessionKey;
            var requestCancellation = McpServer.WorkerDispatchCancellation;
            bool Cancelled() => cancelled() || requestCancellation.IsCancellationRequested || GenerationWriteFence.Ended(sessionKey);
            IDisposable? fence = null;
            DateTimeOffset started = now();
            try
            {
                approval = wait(pending, settings, McpServer.WorkerDispatchCancellation).GetAwaiter().GetResult();
                records
                    .Append(runId, new JsonObject {
                        ["event"] = "approval", ["disabled"] = approval.Disabled, ["reason"] = approval.Reason, ["requestId"] = pending.RequestId });
                if (approval.Reason != null) throw new GenerationCallRejectionException(HostBehavior.Confirmation(approval.Reason, Digest(hash), parentId));
                started = now();
                if (McpServer.GenerationFenceRefusal("ApplyGenerationPlan", "{\"dryRun\":false}") is { } active)
                    throw new GenerationCallRejectionException(new Error("A generation run is active in this session.",
                                new PreconditionFailedDetails("generation-run-active", (string?)active.Structured()?["data"]?["runId"] ?? "")));
                fence = GenerationWriteFence.Acquire(sessionKey, runId);
                records.Append(runId, new JsonObject { ["event"] = "fence", ["action"] = "acquire", ["runId"] = runId });
                Check(stored, fresh: true); VerifyArtifacts(stored);
                using var claim = records.Claim(planId);
                AuditInvocation.StartCurrent();
                int count = 0;
                foreach (var step in steps)
                {
                    activePhase = step.Phase;
                    if (Cancelled()) {
                        status = "cancelled"; stopping = "cancelled-between-steps"; records
                            .Append(runId, new JsonObject { ["event"] = "cancel", ["stepId"] = step.Id }); break;
                    }
                    if (now() - started >= maximumDuration || count >= maximumSteps) { status = "cap"; stopping = "run-cap"; break; }
                    using var deferredCancellation = McpServer.DeferGenerationCancellation();
                    Check(stored);
                    if (descriptor(step.Tool) == null || step.Availability.Tool != "present")
                        throw new GenerationCallRejectionException(new Error("Step is unavailable on this release.",
                                new UnsupportedCapabilityDetails(stored.Release, step.Tool, null)));
                    if (CanonicalJson.ArgumentHash(JsonSerializer.SerializeToElement(step.Arguments)) != step.ArgumentDigest)
                        throw new GenerationCallRejectionException(new Error("Approved step arguments changed.",
                                new PlanStaleDetails(Digest(hash), "argument-digest")));
                    string requestId = Guid.NewGuid().ToString("N");
                    string? previewId = null, previewHash = null;
                    var finalArguments = JsonSerializer.SerializeToNode(step.Arguments)!.AsObject();
                    if (step.Review?.Mode == "tool-preview")
                    {
                        previewId = Guid.NewGuid().ToString("N");
                        JsonObject? previewBody;
                        using (InvocationJournal.UseCorrelation(previewId))
                        using (NativeFailureDiagnostics.Begin(previewId, JsonSerializer.SerializeToElement(StepReviewRules.PreviewArguments(step))))
                        using (AuditInvocation.ReadOnlyPreview())
                            previewBody = Body(call(step.Tool, StepReviewRules.PreviewArguments(step), null));
                        if ((bool?)previewBody?["ok"] != true)
                        {
                            status = "rejected-before-operation"; stopping = "preview-refused"; last = previewBody;
                            records
                                .Append(runId, new JsonObject {
                                    ["event"] = "step-preview", ["stepId"] = step.Id, ["requestId"] = previewId, ["verdict"] = stopping, ["result"] =
                                        previewBody?.DeepClone()
                                });
                            records
                                .Append(runId, new JsonObject {
                                    ["event"] = "step-end", ["stepId"] = step.Id, ["requestId"] = previewId, ["status"] = status, ["result"] = previewBody?
                                        .DeepClone()
                                });
                            break;
                        }
                        var projection = StepReviewRules.Project(previewBody!["data"]!.AsObject());
                        string software = step.Arguments.TryGetValue("softwarePath", out var softwareArgument) ? softwareArgument.GetString()! : "";
                        // Import's current result omits the before inventory. Use the existing READ surface after preview.
                        if (step.Review.Rule == StepReviewRules.Import || step.Review.Rule == StepReviewRules.Delete)
                            projection["sourcesBefore"] = SourceNames(software);
                        int processId = JsonNode.Parse(stored.Binding)!["processId"]!.GetValue<int>();
                        var verdict = StepReviewRules.Compare(plan, step, projection, facts, processId);
                        records.Append(runId, new JsonObject { ["event"] = "step-preview", ["stepId"] = step.Id, ["requestId"] = previewId,
                            ["projection"] = projection.DeepClone(), ["toolHash"] = projection["planHash"]?.DeepClone(), ["verdict"] = verdict.Matches
                                ? "matched" : "diverged" });
                        if (!verdict.Matches)
                        {
                            status = "diverged"; stopping = "preview-diverged";
                            records
                                .Append(runId, new JsonObject {
                                    ["event"] = "divergence", ["stepId"] = step.Id, ["type"] = stopping, ["differences"] = verdict.Differences.DeepClone() });
                            records
                                .Append(runId, new JsonObject { ["event"] = "step-end", ["stepId"] = step.Id, ["requestId"] = previewId, ["status"] = status });
                            break;
                        }
                        finalArguments = StepReviewRules.FinalArguments(step, projection); previewHash = (string)projection["planHash"]!;
                        var captured = facts.CapturePreview(step, projection);
                        if (captured.Count > 0) records
                            .Append(runId, new JsonObject { ["event"] = "fact", ["stepId"] = step.Id, ["requestId"] = previewId, ["values"] = captured });
                    }
                    // Expiry guards approval and the first write only; every later write still checks identity/artifacts.
                    Check(stored, fresh: !dispatched);
                    if (now() - started >= maximumDuration) { status = "cap"; stopping = "stopped-before-write"; break; }
                    using var correlation = InvocationJournal.UseCorrelation(requestId);
                    using var diagnostics = NativeFailureDiagnostics.Begin(requestId, JsonSerializer.SerializeToElement(finalArguments));
                    using var association = AuditInvocation.GenerationStep(planId, step.Id, runId, parentId, previewHash, requestId);
                    using var granted = GenerationStepApproval.Enter(approval, step, finalArguments, previewId, previewHash, sessionKey, runId);
                    string stepDigest = McpServer.PrepareWriteDigest(step.Tool, finalArguments);
                    records.Append(runId, new JsonObject { ["event"] = "step-start", ["stepId"] = step.Id, ["requestId"] = requestId });
                    try
                    {
                        dispatched = true;
                        InvocationJournal.GenerationStepStarted();
                        count++;
                        var result = call(step.Tool, finalArguments, () => {
                            try { Check(stored, fresh: count == 1); VerifyArtifacts(stored); return null; }
                            catch (GenerationCallRejectionException ex) { return McpServer.V4Reject(step.Tool, ex.Error); }
                        });
                        last = Body(result);
                        string outcome = (string?)last?["meta"]?["outcome"] ?? "unknown";
                        if (outcome == "succeeded" && (bool?)last?["ok"] != true) outcome = "unknown";
                        if (outcome == "succeeded" && step.Phase == "compile" && Walk(last?["data"]).Any(o => o.Any(p =>
                            string.Equals(p.Key, "errorCount", StringComparison.OrdinalIgnoreCase) && int
                                .TryParse(p.Value?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
                                    out var errors)
                                && errors > 0))) outcome = "failed";
                        if (outcome != "rejected-before-operation") claim.Consume();
                        if (outcome == "succeeded" && step.Review?.Mode == "tool-preview")
                        {
                            var effect = last!["data"]!.DeepClone().AsObject();
                            if (step.Review.Rule == StepReviewRules.Delete) effect["sourcesAfter"] = SourceNames(step.Arguments["softwarePath"].GetString()!);
                            var verdict = StepReviewRules.VerifyEffect(plan, step, effect, facts);
                            if (!verdict.Matches)
                            {
                                status = "effect-diverged"; stopping = step.Id; succeeded++;
                                records
                                    .Append(runId, new JsonObject {
                                        ["event"] = "divergence", ["stepId"] = step.Id, ["type"] = status, ["differences"] = verdict.Differences.DeepClone() });
                                records
                                    .Append(runId, new JsonObject {
                                        ["event"] = "step-end", ["stepId"] = step.Id, ["requestId"] = requestId, ["status"] = status, ["result"] = last
                                            .DeepClone()
                                    });
                                break;
                            }
                        }
                        if (outcome == "succeeded" && step.Review?.Mode == "transition")
                        {
                            // Creation is a completed write even if subsequent READ verification refuses or diverges.
                            succeeded++;
                            var before = JsonNode.Parse(stored.Binding)!.AsObject();
                            JsonObject? after = null, tree = null;
                            var verdict = new StepReviewVerdict();
                            try
                            {
                                var target = Target(allowUnbound: true);
                                after = JsonNode.Parse(target.Binding)!.AsObject();
                                tree = Read("GetProjectTree");
                                verdict = StepReviewRules.Transition(before, after, stored.Project, tree);
                                if (Target(allowUnbound: true) != target)
                                    verdict.Differences.Add(new JsonObject { ["field"] = "bindingDuringReadback", ["expected"] = target.Binding });
                                if (verdict.Matches) stored = stored with { Binding = target.Binding, BoundProject = target.Project };
                            }
                            catch (Exception ex)
                            { verdict.Differences.Add(new JsonObject { ["field"] = "transitionReadback", ["error"] = ex.GetType().Name + ": " + ex.Message }); }
                            records.Append(runId, new JsonObject { ["event"] = "transition", ["stepId"] = step.Id, ["requestId"] = requestId,
                                ["before"] = before, ["after"] = after?.DeepClone(), ["predictedProject"] = stored.Project,
                                ["createdProject"] = string.IsNullOrWhiteSpace((string?)after?["projectPath"]) ? stored.Project : (string?)after
                                    ?["projectPath"], ["tree"] = tree?.DeepClone(),
                                ["verdict"] = verdict.Matches ? "matched" : "transition-diverged", ["differences"] = verdict.Differences.DeepClone() });
                            records.Append(runId, new JsonObject { ["event"] = "step-end", ["stepId"] = step.Id, ["requestId"] = requestId,
                                ["status"] = verdict.Matches ? "succeeded" : "diverged", ["result"] = last?.DeepClone() });
                            if (!verdict.Matches) { status = "diverged"; stopping = "transition-diverged"; break; }
                            continue;
                        }
                        records
                            .Append(runId, new JsonObject {
                                ["event"] = "step-end", ["stepId"] = step.Id, ["requestId"] = requestId, ["status"] = outcome, ["result"] = last?.DeepClone()
                            });
                        if (outcome != "succeeded")
                        {
                            if (outcome == "unknown") McpServer.RecordUnsettled(requestId, step.Tool, stepDigest);
                            status = outcome; stopping = step.Id; break;
                        }
                        succeeded++;
                        var accepted = facts.Accept(step, last!["data"]!.AsObject());
                        if (accepted.Count > 0) records
                            .Append(runId, new JsonObject { ["event"] = "fact", ["stepId"] = step.Id, ["requestId"] = requestId, ["values"] = accepted });
                        if (step.Tool == "SaveProject") PersistWitnesses(records, runId, plan);
                    }
                    catch (Exception ex)
                    {
                        status = step.Phase == "record" ? "partial" : "unknown"; stopping = step.Id;
                        claim.Consume();
                        if (step.Phase != "record") McpServer.RecordUnsettled(requestId, step.Tool, stepDigest);
                        records.Append(runId, new JsonObject { ["event"] = "step-end", ["stepId"] = step.Id, ["requestId"] = requestId, ["status"] = status,
                            ["error"] = ex.GetType().Name + ": " + ex.Message });
                        break;
                    }
                }
                if (succeeded == steps.Length && status != "effect-diverged" && stopping != "transition-diverged") {
                    status = "succeeded"; stopping = "complete"; }
            }
            catch (AuditStartException ex)
            {
                auditError = new Error(ex.Message, new ResourceUnavailableDetails("audit-log"));
                last = new JsonObject { ["error"] = JsonSerializer.SerializeToNode(auditError) }; stopping = ex.Message;
            }
            catch (GenerationCallRejectionException ex) {
                last = new JsonObject { ["error"] = JsonSerializer.SerializeToNode(ex.Error) }; stopping = ex.Error.Message; }
            catch (ArgumentException ex) { stopping = ex.Message; }
            catch (OperationCanceledException ex) { status = "cancelled"; stopping = "cancelled-before-dispatch: " + ex.Message; }
            catch (Exception ex)
            {
                // These failures precede the pending dispatch; completed earlier steps remain recorded.
                stopping = "before-dispatch: " + ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                // Release even when evidence I/O or approval completion fails. Shutdown releases independently.
                if (activePhase == "record" && succeeded > 0 && status != "succeeded") status = "partial";
                fence?.Dispose();
                try
                {
                    if (fence != null) records.Append(runId, new JsonObject { ["event"] = "fence", ["action"] = "release", ["runId"] = runId });
                    records
                        .Append(runId, new JsonObject {
                            ["event"] = "end", ["status"] = status, ["stoppingReason"] = stopping, ["error"] = last?["error"]?.DeepClone() });
                }
                catch (Exception ex) when (dispatched && (ex is IOException || ex is UnauthorizedAccessException))
                {
                    McpServer.RecordUnsettled(InvocationJournal.CorrelationId, "ApplyGenerationPlan", applyDigest);
                    throw new GenerationPersistenceUnknownException(runId, ex);
                }
                finally { if (approval != null) ApprovalClient.Complete(approval, status).GetAwaiter().GetResult(); }
            }
            JsonObject data;
            try { data = records.Read(runId); }
            catch (Exception ex) when (dispatched && (ex is IOException || ex is UnauthorizedAccessException))
            {
                McpServer.RecordUnsettled(InvocationJournal.CorrelationId, "ApplyGenerationPlan", applyDigest);
                throw new GenerationPersistenceUnknownException(runId, ex);
            }
            data["rollbackPerformed"] = false;
            data["nextAction"] = status == "succeeded" ? "inspect" : "replan";
            if (status == "succeeded") return McpServer.V4Result("ApplyGenerationPlan", data, completed: true, current: true);
            if (status == "unknown") return McpServer
                .V4Result("ApplyGenerationPlan", data,
                    new Error("Generation outcome unknown; inspect the project and replan. Never replay this run.",
                        new OutcomeUnknownDetails("generation", new Dictionary<string, JsonElement>())),
                    Outcome.Unknown, Execution.Unknown, Completeness.Unknown, current: true);
            if (succeeded > 0) return McpServer
                .V4Result("ApplyGenerationPlan", data,
                    new Error("Generation stopped; completed writes remain. Replan after inspecting the evidence.",
                        new PartialFailureDetails(succeeded, status == "effect-diverged" ? 0 : 1, Math
                            .Max(0, steps.Length - succeeded - (status == "effect-diverged" ? 0 : 1)))),
                    Outcome.Partial, Execution.Partial, Completeness.Partial, current: true);
            if (status == "failed") return McpServer.V4Result("ApplyGenerationPlan", data,
                new Error("The first generation step failed; inspect its retained evidence before replanning.",
                        new PreconditionFailedDetails("generation-step", stopping)),
                Outcome.Failed, Execution.Completed, Completeness.None, current: true);
            if (auditError != null) return McpServer.V4Reject("ApplyGenerationPlan", auditError, data);
            return McpServer.V4Reject("ApplyGenerationPlan", approval?.Reason != null ? HostBehavior.Confirmation(approval.Reason, Digest(hash), parentId)
                : new Error("Generation stopped before any successful step: " + stopping, new PreconditionFailedDetails("generation", stored.Project)), data);
        }
        private JsonArray SourceNames(string software) => new(Items(Read("ListPlcExternalSources", new JsonObject { ["softwarePath"] = software }))
            .Select(item => (JsonNode?)JsonValue.Create(Name(item))).ToArray());
        private void Check(Stored stored, bool fresh = false)
        {
            if (fresh && stored.Expires < now())
                throw new GenerationCallRejectionException(new Error("Generation plan expired; replan.",
                        new PlanStaleDetails(Digest(stored.Result.Plan.PlanHash), "expired")));
            if (Target(allowUnbound: stored.BoundProject.Length == 0) != (stored.Binding, stored.BoundProject))
                throw new GenerationCallRejectionException(new Error("Project/session identity changed; replan.",
                        new PlanStaleDetails(Digest(stored.Result.Plan.PlanHash), "identity")));
        }
        private void VerifyArtifacts(Stored stored)
        {
            foreach (var artifact in stored.Result.Plan.Artifacts)
            {
                string path = Path.Combine(root(), "artifacts", artifact.Path.Replace('/', Path.DirectorySeparatorChar));
                for (var directory = new DirectoryInfo(Path.GetDirectoryName(path)!); directory != null; directory = directory.Parent)
                    if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Artifact links refused.");
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || CanonicalJson.HashBytes(File.ReadAllBytes(path)) != artifact.Sha256)
                    throw new GenerationCallRejectionException(new Error("Staged artifact changed; replan.",
                                new PlanStaleDetails(Digest(stored.Result.Plan.PlanHash), "artifact-hash")));
            }
        }
        private PendingApproval Pending(GenerationPlan plan, IEnumerable<GenerationPlanStepsItem> steps, string binding, string id, ApprovalSettings settings)
        {
            var selected = steps.ToArray();
            var summary = new JsonObject { ["planId"] = plan.PlanId, ["expectedPlanHash"] = plan.PlanHash,
                ["phaseCounts"] = JsonSerializer.SerializeToNode(selected.GroupBy(s => s.Phase).ToDictionary(g => g.Key, g => g.Count())),
                ["conflicts"] = JsonSerializer.SerializeToNode(plan.Conflicts), ["skipped"] = JsonSerializer.SerializeToNode(plan.Skipped),
                ["unavailable"] = JsonSerializer.SerializeToNode(plan.Unavailable), ["artifacts"] = JsonSerializer.SerializeToNode(plan.Artifacts),
                ["caps"] = new JsonObject { ["maximumSteps"] = maximumSteps, ["maximumSeconds"] = maximumDuration.TotalSeconds } };
            var pending = PendingApproval
                .Create("foundation", plan.Target.Release, "ApplyGenerationPlan", summary.ToJsonString(), binding, settings.TimeoutSeconds, id);
            pending.Kind = "plan"; pending.PlanHash = plan.PlanHash; pending.PlanJson = GenerationDocuments.Canonical(plan);
            foreach (var step in selected)
            {
                var arguments = JsonSerializer.SerializeToNode(step.Arguments)!.AsObject();
                if (PendingApproval.ClassifyRisk(step.Tool, arguments) == "destructive")
                {
                    pending.Risk = "destructive";
                    if (pending.RiskAction != "delete") pending.RiskAction = PendingApproval.Deletes(step.Tool, arguments) ? "delete" : "online";
                }
                pending.OverwritesExisting |= PendingApproval.Flag(arguments, "overwrite");
            }
            pending.Operations = selected.Select(s => new ApprovalAction { Tool = s.Tool, Action = s.Phase + "/" + s.Op, Target = s.Key }).ToArray();
            return pending;
        }
        private static string Digest(string hash) => hash.StartsWith("sha256:", StringComparison.Ordinal) ? hash.Substring(7) : hash;
    }
}
