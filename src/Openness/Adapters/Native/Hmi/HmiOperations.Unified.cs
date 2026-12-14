#if HMI_UNIFIED
using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;
namespace TiaMcp.Adapters
{
    public sealed partial class HmiOperations : IUnifiedCodecs
    {
        public Func<string, string, Dictionary<string, object?>>? AnalyzeUnifiedScript { get; set; }
        public Func<string, string, UnifiedScriptPair>? ReadUnifiedScriptPair { get; set; }
        public Func<string, string, string, UnifiedScriptPair>? ComposeUnifiedScriptPair { get; set; }
        public Action<string, string>? RequireUnifiedPlainFile { get; set; }
        public Action<string>? ValidateUnifiedScript { get; set; }
        public Func<string, string, string, IEnumerable<Dictionary<string, object?>>>? DecodeUnifiedDocument { get; set; }
        private static UnifiedHmiInput HmiInput(UnifiedValue value)
            => new UnifiedHmiInput { Kind = value.Error == null ? value.Kind : "error", Text = value.Error ?? value.Text,
                Properties = value.Properties.ToDictionary(p => p.Key, p => HmiInput(p.Value), StringComparer.Ordinal),
                Items = value.Items.Select(HmiInput).ToList() };
        public HmiReply ExecuteUnified(UnifiedRequest request, bool dryRun = true)
        {
            EngineeringInputValidation.Request(request);
            if (UnifiedCapabilities.UsesPreview(request.Operation) && request.DryRun != dryRun)
                throw new ArgumentException("Conflicting Unified preview mode.");
            var unavailable = UnifiedCapabilities.Unsupported(ReleaseKey, request);
            if (unavailable != null) throw new NotSupportedException(unavailable);
            Check();
            var previousInputs = UnifiedRequestValues.Inputs;
            var previousMajor = UnifiedRequestValues.Major;
            var previousRenderer = HmiValues.Renderer;
            var previousCodecs = UnifiedCodecs.Current;
            var previousParse = UnifiedHmiAccess.Inputs;
            var previousToken = HmiExactAccess.ContentToken;
            var previousTrace = HmiValues.TraceWriter;
            var previousExportFailure = HmiValues.ExportFailure;
            var reply = new HmiReply();
            // The try starts before the first assignment, so a throw while the request inputs are decoded or the session is created
            // restores all eight values too; only the dispatch failures become the reply failure.
            try
            {
                UnifiedRequestValues.Inputs = request.Inputs.ToDictionary(p => p.Key, p => UnifiedRequestValues.Decode(p.Value), StringComparer.Ordinal);
                UnifiedRequestValues.Major = TiaRelease.ParseMajor(ReleaseKey, System.Globalization.CultureInfo.CurrentCulture);
                HmiValues.Renderer = EngineeringPlcSession.SerializeEvidence;
                UnifiedCodecs.Current = this;
                UnifiedHmiAccess.Inputs = request.Inputs.ToDictionary(p => p.Key, p => HmiInput(p.Value), StringComparer.Ordinal);
                HmiExactAccess.ContentToken = UnifiedHmiToken;
                HmiValues.TraceWriter = WriteEngineeringHmiTrace;
                HmiValues.ExportFailure = EngineeringPlcSession.RecordExportFailure;
                var session = new UnifiedSession(domains, request.DryRun);
                try
                {
                    reply.Value = DispatchUnified(request, session);
                    if (reply.Value is HmiMessage message)
                    {
                        reply.MayHaveChanged = message.Meta.TryGetValue("mayHaveChanged", out var changed) && changed is true;
                        reply.OutcomeUnknown = !request.DryRun && reply.MayHaveChanged && message.Meta.TryGetValue("operationSuccess", out var success)
                            && success is false;
                    }
                }
                catch (Exception error) when (error.GetBaseException() is not Siemens.Engineering.NonRecoverableException)
                {
                    reply.MayHaveChanged = session.MayHaveChanged;
                    reply.OutcomeUnknown = !request.DryRun && session.MayHaveChanged;
                    reply.Failure = EngineeringReflectionFailure != null ? EngineeringReflectionFailure(error)
                        : new PlcSoftwareFailure { Code = error.GetType().Name, Message = error.Message };
                }
            }
            finally
            {
                UnifiedRequestValues.Inputs = previousInputs; UnifiedRequestValues.Major = previousMajor;
                HmiValues.Renderer = previousRenderer; UnifiedCodecs.Current = previousCodecs;
                UnifiedHmiAccess.Inputs = previousParse; HmiExactAccess.ContentToken = previousToken;
                HmiValues.TraceWriter = previousTrace; HmiValues.ExportFailure = previousExportFailure;
            }
            if (reply.OutcomeUnknown && reply.Value is HmiMessage uncertain)
            { uncertain.Meta["writeOutcomeUnknown"] = true;  }
            return reply;
        }
    }
}
#endif
