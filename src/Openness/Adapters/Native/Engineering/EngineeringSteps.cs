using TiaMcp.Adapters.Native.Engineering;
using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Hardware;

namespace TiaMcp.Adapters
{
    // Step runners every domain shares: the hardware and engineering-services step boundaries.
    internal sealed partial class EngineeringSteps
    {
        public Func<string, Func<Dictionary<string, object?>, string>, HardwareAddressingReply>? EngineeringStep { get; set; }
        public Func<string, bool, Func<Dictionary<string, object?>, string>, HardwareAddressingReply>? EngineeringServicesStep { get; set; }

        internal HardwareAddressingReply RunEngineeringServicesStep(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject = true)
        {
            if (EngineeringServicesStep != null) return EngineeringServicesStep(tool, requiresProject, meta => {
                meta["mayHaveChanged"] = false;
                return action(meta);
            });
            return RunHardwareAddressStep(tool, action, requiresProject);
        }

        internal static Dictionary<string, object?> HardwareStepMeta(DateTime? timestamp, bool success)
        {
            var meta = new Dictionary<string, object?>();
            if (timestamp.HasValue) meta["timestamp"] = timestamp.Value;
            meta["success"] = success;
            return meta;
        }

        internal HardwareAddressingReply RunHardwareAddressStep(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject = true,
                bool writing = true)
        {
            var operation = action;
            action = !writing ? operation : meta => EngineeringWriteJournal.Run(meta, () => operation(meta),
                () => EngineeringPlcSession.AcquireHmiEditAccess());
            if (EngineeringStep != null && requiresProject)
            {
                var step = EngineeringStep(tool, meta => {
                    meta["mayHaveChanged"] = false;
                    return action(meta);
                });
                if (!writing)
                {
                    step.OutcomeUnknown = false;
                    step.Meta["writeOutcomeUnknown"] = false;
                }
                return step;
            }
            var reply = new HardwareAddressingReply();
            var meta = LegacyResponseMetadata.Step(DateTime.Now, tool);
            reply.Meta = meta;
            try
            {
                if (requiresProject && HardwareProjectMissing())
                {
                    meta["mayHaveChanged"] = false;
                    meta["error"] = "Project is null"; meta["status"] = "InvalidState"; meta["operationSuccess"] = false;
                    reply.Message = "Project is null";
                    return reply;
                }
                meta["mayHaveChanged"] = false;
                reply.Message = action(meta);
                LegacyResponseMetadata.Complete(meta);
            }
            catch (Exception ex)
            {
                for (Exception? cause = ex; cause != null; cause = cause.InnerException)
                    if (cause.Data["nativeResultEvidence"] is Dictionary<string, object?> recovery)
                        foreach (var pair in recovery) meta[pair.Key] = pair.Value;
                meta["error"] = StepFailureStatus.Diagnostic(ex);
                meta["operationSuccess"] = false; meta["apiCallSuccess"] = false; meta["dataComplete"] = false;
                meta["status"] = StepFailureStatus.Of(ex);
                meta["parameter"] = StepFailureStatus.Parameter(ex);
                StepFailureStatus.RecordTarget(ex, meta);
                if (ex.GetBaseException() is EngineeringException engineering)
                {
                    try
                    {
                        var (message, detailText) = EngineeringFailureDetail.Message(engineering);
                        meta["messageData"] = new Dictionary<string, object?> { ["text"] = message, ["detailText"] = detailText };
                        var details = EngineeringFailureDetail.Details(engineering);
                        meta["detailMessageData"] = details
                            .Select(d => new Dictionary<string, object?> { ["text"] = d.Text, ["detailText"] = d.DetailText }).ToArray();
                        meta["nativeMessage"] = EngineeringFailureDetail.Compose(message, detailText, details);
                    }
                    catch { /* swallow(probe-optional): unavailable engineering detail metadata must not replace the original exception */ }
                }
                if (!meta.TryGetValue("nativeMessage", out var nativeMessage) || nativeMessage == null)
                    meta["nativeMessage"] = ArgumentRefusal.Message(ex.GetBaseException());
                if (TiaMcp.Logic.ModelContextProtocol.PortalFailureClassifier.IsPortalProcessLost(ex)) meta["connectionUnavailable"] = true;
                MutationEvidence.RecordStepFailure(ex, meta);
                reply.OutcomeUnknown = writing && !MutationEvidence.ProvesNoMutation(meta)
                    && (meta.TryGetValue("connectionUnavailable", out var lost) && lost is true
                    || reply.MayHaveChanged && !meta.ContainsKey("after")
                        && !(meta.TryGetValue("rollbackOutcome", out var rolledBack) && rolledBack as string == "partial"));
                if (reply.OutcomeUnknown) { meta["writeOutcomeUnknown"] = true; }
                reply.Message = tool + " failed";
            }
            return reply;
        }
    }
}
