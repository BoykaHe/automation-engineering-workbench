using System;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Security;
using TiaMcp.Shared;

namespace TiaMcpServer.ModelContextProtocol
{
    // Keep the engine's JSON contract at its existing boundary.
    internal static partial class InvocationJournal
    {
        private static readonly System.Threading.AsyncLocal<CallSpan?> CurrentCall = new();
        internal static string? CurrentCallId => CurrentCall.Value?.Id;
        internal static string? CurrentTool => CurrentCall.Value?.Tool;
        internal static Func<JsonObject?>? BindingSnapshot;
        private static string? ReadBinding() => BindingSnapshot?.Invoke()?.ToJsonString();
        internal static JsonObject Health() => JsonNode.Parse(HealthRow().ToString())!.AsObject();
        internal static void Write(string id, string name, string phase, string? objectType = null, string? objectPath = null, JsonObject? details = null)
            => WriteRow(id, name, phase, objectType, objectPath, () => Details(details));
        internal static JsonLineObject? Details(JsonObject? details)
        {
            if (details == null) return null;
            var row = new JsonLineObject();
            foreach (var pair in details) row.Raw(pair.Key, pair.Value?.DeepClone().ToJsonString());
            return row;
        }

        private static JsonNode? Envelope(JsonNode? wire)
        {
            JsonNode? envelope = wire is JsonObject obj && obj.ContainsKey("schemaVersion") ? wire
                : wire?["structuredContent"];
            if (envelope == null && wire?["content"] is JsonArray content && content.Count == 1 && (string?)content[0]?["type"] == "text")
            {
                try { envelope = JsonNode.Parse((string?)content[0]?["text"] ?? "null"); }
                catch (JsonException) /* swallow(parse-fallback): legacy text has no V4 classification */ { }
            }
            return envelope;
        }

        // Typed refusals caused by the TIA installation, its access control or the worker itself. Session state (no Portal, busy,
        // closed project) and anything the caller supplies stay out.
        private static readonly string[] EnvironmentConditions =
        {
            TiaMcp.Adapters.Contracts.OpennessRefusals.AccessDenied, TiaMcp.Adapters.Contracts.OpennessRefusals.MissingProducts,
            TiaMcp.Adapters.Contracts.OpennessRefusals.LicenseNotFound, "worker-faulted", "tia-not-responding"
        };

        // One host log line for a call the environment or the host itself stopped before dispatch (a reasonCategory, a readiness
        // cause, a start stage or one of the conditions above) or that failed internally, so a diagnostic bundle shows why. A caller's input, plan or approval
        // refusal explains itself in the reply and writes nothing, so a refused preview leaves no file. The line has
        // tool, requestId, code, the value-free condition/reasonCategory, the authored readiness cause and the failure facts.
        // Never the error message or exception text; the cause is redacted again.
        internal static string? RefusalLogLine(string tool, string id, JsonNode? envelope, string? failure = null)
        {
            var meta = envelope?["meta"];
            string? outcome = (string?)meta?["outcome"];
            string? code = (string?)envelope?["error"]?["code"];
            if (code == null || outcome != "rejected-before-operation" && code != "INTERNAL_ERROR") return null;
            var details = envelope?["error"]?["details"];
            string? cause = TiaMcp.Core.Protocol.V4.NativeFailureDiagnostics.Text((string?)envelope?["data"]?["environment"]?["cause"]);
            if (code != "INTERNAL_ERROR" && cause == null && Key(details?["reasonCategory"]) == null
                && failure?.Contains(" startStage=") != true
                && !EnvironmentConditions.Contains(Key(details?["condition"]), StringComparer.Ordinal)) return null;
            string? diagnosticId = details?["diagnosticId"] is JsonValue diagnostic && diagnostic.TryGetValue<string>(out var value) ? value : null;
            return "call-refused tool=" + JsonSerializer.Serialize(tool) + Field("requestId", (string?)meta?["requestId"] ?? id)
                + Field("outcome", outcome) + Field("code", code) + Field("condition", Key(details?["condition"]))
                + Field("reasonCategory", Key(details?["reasonCategory"])) + Field("resource", Key(details?["resource"]))
                + Field("diagnosticId", diagnosticId) + Field("readinessCause", cause) + failure;
        }

        private static string Field(string name, string? value) => value == null ? "" : " " + name + "=" + JsonSerializer.Serialize(value);

        // Type name and numeric codes only. The base exception names the cause; the start marks may sit on any wrapper.
        internal static string FailureFacts(Exception error, string? reportedExceptionType = null)
        {
            object? Mark(string key)
            {
                for (var current = error; current != null; current = current.InnerException)
                    if (current.Data[key] is { } mark) return mark;
                return null;
            }
            var cause = error.GetBaseException();
            return Field("startStage", Mark(TiaMcp.Adapters.Contracts.BeforeOperationFailure.StartStageKey) as string)
                + Field("exceptionType", reportedExceptionType ?? cause.GetType().Name)
                + Field("hResult", reportedExceptionType != null ? null
                    : "0x" + cause.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture))
                + Field("apiSource", Mark(TiaMcp.Adapters.Contracts.BeforeOperationFailure.ApiSourceKey) as string)
                + (cause is System.ComponentModel.Win32Exception native ? Number("win32", native.NativeErrorCode) : "")
                + (Mark(TiaMcp.Adapters.Contracts.BeforeOperationFailure.ExitCodeKey) is int exit
                    ? Number("exitCode", exit) + Field("exitCodeHex", "0x" + exit.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)) : "")
                + Field("workerExceptionType", Mark(TiaMcp.Adapters.Contracts.BeforeOperationFailure.WorkerExceptionTypeKey) as string)
                + Field("workerHResult", Mark(TiaMcp.Adapters.Contracts.BeforeOperationFailure.WorkerHResultKey) as string);
        }

        private static string Number(string name, int value)
            => " " + name + "=" + value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // The failure behind the current call's reply, for its host log line. The reply itself never carries these facts.
        internal static void ObserveFailure(Exception? error, string? reportedExceptionType = null)
        {
            if (error != null && CurrentCall.Value is { } call) call.Failure = FailureFacts(error, reportedExceptionType);
        }

        internal static void WriteProbeFailure(string probe, Exception error)
            => WriteHostLog(null, "probe-failed" + Field("probe", probe) + Field("callId", CurrentCallId) + FailureFacts(error));

        private static void WriteHostLog(string? release, string line)
        {
            try
            {
                TiaMcp.Core.Protocol.Locations.DataLocations.Current.AppendLog("TiaMcpServer.log",
                    release ?? TiaMcp.Core.Protocol.Locations.DataLocations.HostReleaseKey, DateTimeOffset.UtcNow.ToString("O") + " " + line);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { TiaMcp.Core.Protocol.Locations.DataLocations.ReportLogFailure("TiaMcpServer", ex); }
        }

        private static string? Key(JsonNode? value)
            => value is JsonValue text && text.TryGetValue<string>(out var key) ? TiaMcp.Core.Protocol.V4.DiagnosticVocabulary.Key(key) : null;

        internal static CallSpan Observe(string id, string tool, string host, string? release, bool write, Func<string> arguments)
            => new CallSpan(id, tool, host, release, write, arguments);

        internal sealed class CallSpan : IDisposable
        {
            private readonly CallSpan? previous = CurrentCall.Value;
            internal string Id => id;
            internal string Tool => tool;
            private readonly string id, tool, host, journalTool;
            private readonly string? batchId;
            private readonly string? release;
            private readonly string actor;
            private readonly string? mcpSession;
            private readonly bool write;
            private readonly long started = Stopwatch.GetTimestamp();
            private readonly DateTime time = DateTime.UtcNow;
            private readonly string arguments;
            private readonly IDisposable diagnosticScope;
            private bool completed;
            internal string? Failure { get; set; }

            internal CallSpan(string id, string tool, string host, string? release, bool write, Func<string> arguments)
            {
                batchId = previous != null && IsBatch(previous.journalTool) ? previous.Id : previous?.batchId;
                this.id = id == batchId ? Guid.NewGuid().ToString("N") : id;
                this.tool = tool; this.host = host; this.release = release; this.write = write;
                CurrentCall.Value = this;
                actor = ActorScope.Actor; mcpSession = ActorScope.McpSession;
                try { this.arguments = arguments(); }
                catch (Exception) /* swallow(logging-failure): serialization cannot change invocation behavior or echo unsupported objects */ { this.arguments = "null"; }
                JsonElement diagnosticArguments = default;
                try { diagnosticArguments = JsonSerializer.Deserialize<JsonElement>(this.arguments); }
                catch (JsonException) /* swallow(logging-failure): legacy journal text cannot prevent the call */ { }
                journalTool = tool;
                if (tool == "CallTool" && diagnosticArguments.ValueKind == JsonValueKind.Object
                    && diagnosticArguments.TryGetProperty("name", out var forwarded) && forwarded.ValueKind == JsonValueKind.String
                    && IsBatch(forwarded.GetString())) journalTool = forwarded.GetString()!;
                diagnosticScope = TiaMcp.Core.Protocol.V4.NativeFailureDiagnostics.Begin(this.id, diagnosticArguments);
                Emit(() => Row(null, "BEFORE"));
            }

            private void WriteRefusal(string text)
            {
                // Most replies succeed and can be large: look for the two logged outcomes before parsing.
                if (!text.Contains("rejected-before-operation") && !text.Contains("INTERNAL_ERROR")) return;
                try { if (RefusalLogLine(journalTool, id, Envelope(JsonNode.Parse(text)), Failure) is { } line) WriteHostLog(release, line); }
                catch (JsonException) /* swallow(parse-fallback): a reply that is not JSON has no V4 refusal to log */ { }
            }

            private static bool IsBatch(string? name) => name is "RunReadOnlyToolBatch" or "PreviewToolBatch" or "ApplyToolBatch";

            internal void Complete(Func<string> result)
            {
                completed = true;
                string? text = null;
                Emit(() => Row(text = result(), "RETURNED"));
                if (text != null) WriteRefusal(text);
            }

            public void Dispose()
            {
                if (!completed) Emit(() => Row(null, "INTERRUPTED"));
                if (ReferenceEquals(CurrentCall.Value, this)) CurrentCall.Value = previous;
                diagnosticScope.Dispose();
            }

            private string Row(string? result, string phase)
            {
                JsonNode? wire = result == null ? null : JsonNode.Parse(result);
                JsonNode? envelope = Envelope(wire);
                var meta = envelope?["meta"] as JsonObject;
                var safe = JsonNode.Parse(CallJournalPayload.Sanitize(new JsonObject
                { ["arguments"] = JsonNode.Parse(arguments), ["result"] = wire?.DeepClone() }.ToJsonString())) as JsonObject;
                string parameters = CallJournalPayload.Redact(safe?["arguments"]?.ToJsonString() ?? "null");
                string response = CallJournalPayload.Redact(safe?["result"]?.ToJsonString() ?? "null");
                string target = "";
                if (safe?["arguments"] is JsonObject args)
                    target = string
                        .Join(" · ", args
                            .Where(p => new[] { "target", "softwarePath", "devicePath", "blockPath", "typePath", "projectPath", "projectFile", "name", "action"
                            }.Contains(p.Key))
                        .Select(p => p.Key + "=" + p.Value?.ToJsonString()));
                // An internal preview can inherit the parent write's audit ID. Keep the batch independently locatable in Calls.
                string? resultId = (string?)meta?["requestId"];
                var details = new JsonLineObject().Number("callProjection", 1).String("host", host).String("releaseKey", release)
                    .String("actor", actor).String("mcpSession", mcpSession)
                    .String("requestId", resultId == batchId ? id : resultId ?? id).Raw("isWrite", write ? "true" : "false")
                    .String("startedUtc", time.ToString("O")).Number("durationMs", phase == "BEFORE" ? (long?)null :
                        (long)((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency))
                    .String("target", CallJournalPayload.Bound(target)).String("arguments", parameters).String("result", response)
                    .Raw("argumentsTruncated", parameters.EndsWith(CallJournalPayload.Truncated, StringComparison.Ordinal) ? "true" : "false")
                    .Raw("resultTruncated", response.EndsWith(CallJournalPayload.Truncated, StringComparison.Ordinal) ? "true" : "false")
                    .Raw("ok", envelope?["schemaVersion"]?.ToJsonString() == "4" ? envelope?["ok"]?.ToJsonString() : null)
                    .String("outcome", (string?)meta?["outcome"]).String("execution", (string?)meta?["execution"])
                    .String("completeness", (string?)meta?["completeness"]).String("errorCode", (string?)envelope?["error"]?["code"]);
                return FormatRow(DateTime.UtcNow, id, journalTool, phase, ProcessId, null, null, null,
                    System.Threading.Thread.CurrentThread.ManagedThreadId, System.Threading.Thread.CurrentThread.GetApartmentState().ToString(), details);
            }
        }
    }
}
