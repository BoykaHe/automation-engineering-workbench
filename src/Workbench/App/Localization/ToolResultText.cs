using System.Text.Json.Nodes;
using TiaOpenness.Core;

namespace TiaOpenness.Gui.Localization;

public static class ToolResultText
{
    public static LocalizedText Outcome(HostToolResult result) => Outcome(result.DisplayOutcome);

    /// <summary>The wording of an outcome name on the wire or of <see cref="HostToolResult.DisplayOutcome"/>.</summary>
    public static LocalizedText Outcome(string outcome) => outcome switch
    {
        "succeeded" => LocalizedText.Key("Engine.Outcome.Succeeded"),
        HostToolResult.LimitedSuccess => LocalizedText.Key("Calls.LimitedSuccess"),
        "rejected-before-operation" => LocalizedText.Key("Engine.Outcome.RejectedBeforeOperation"),
        "read-failed" => LocalizedText.Key("Engine.Outcome.ReadFailed"),
        "failed" => LocalizedText.Key("Engine.Outcome.Failed"),
        "partial" => LocalizedText.Key("Engine.Outcome.Partial"),
        "unknown" => LocalizedText.Key("Engine.Outcome.Unknown"),
        "in-progress" => LocalizedText.Key("Engine.Outcome.InProgress"),
        _ => LocalizedText.Key("Engine.Outcome.Unknown")
    };

    public static string Error(string code) => code switch
    {
        "INVALID_ARGUMENT" => Loc.Current["Engine.Error.InvalidArgument"],
        "LIMIT_EXCEEDED" => Loc.Current["Engine.Error.LimitExceeded"],
        "UNSUPPORTED_CAPABILITY" => Loc.Current["Engine.Error.UnsupportedCapability"],
        "TOOL_NOT_FOUND" => Loc.Current["Engine.Error.ToolNotFound"],
        "PROJECT_NOT_BOUND" => Loc.Current["Engine.Error.ProjectNotBound"],
        "NOT_FOUND" => Loc.Current["Engine.Error.NotFound"],
        "TARGET_AMBIGUOUS" => Loc.Current["Engine.Error.TargetAmbiguous"],
        "IDENTITY_MISMATCH" => Loc.Current["Engine.Error.IdentityMismatch"],
        "ALREADY_EXISTS" => Loc.Current["Engine.Error.AlreadyExists"],
        "CONFIRMATION_REQUIRED" => Loc.Current["Engine.Error.ConfirmationRequired"],
        "PLAN_STALE" => Loc.Current["Engine.Error.PlanStale"],
        "PRECONDITION_FAILED" => Loc.Current["Engine.Error.PreconditionFailed"],
        "OFFLINE_REQUIRED" => Loc.Current["Engine.Error.OfflineRequired"],
        "AUTHENTICATION_REQUIRED" => Loc.Current["Engine.Error.AuthenticationRequired"],
        "ACCESS_DENIED" => Loc.Current["Engine.Error.AccessDenied"],
        "SESSION_RESET_REQUIRED" => Loc.Current["Engine.Error.SessionResetRequired"],
        "RESOURCE_UNAVAILABLE" => Loc.Current["Engine.Error.ResourceUnavailable"],
        "IO_FAILED" => Loc.Current["Engine.Error.IoFailed"],
        "COMPILE_ERRORS" => Loc.Current["Engine.Error.CompileErrors"],
        "NATIVE_OPERATION_FAILED" => Loc.Current["Engine.Error.NativeOperationFailed"],
        "CANCELLED" => Loc.Current["Engine.Error.Cancelled"],
        "TIMEOUT" => Loc.Current["Engine.Error.Timeout"],
        "NOT_EXECUTED" => Loc.Current["Engine.Error.NotExecuted"],
        "PARTIAL_FAILURE" => Loc.Current["Engine.Error.PartialFailure"],
        "OUTCOME_UNKNOWN" => Loc.Current["Engine.Error.OutcomeUnknown"],
        "OPERATION_IN_PROGRESS" => Loc.Current["Engine.Error.OperationInProgress"],
        "INTERNAL_ERROR" => Loc.Current["Engine.Error.InternalError"],
        _ => string.Empty
    };

    // Why a call was refused and what to do about it: the readiness report's cause and fix, else the reason category, else the service's
    // own message. The sentence for the error code alone says neither.
    internal static string Refusal(JsonObject envelope)
    {
        var error = envelope["error"] as JsonObject;
        if ((envelope["data"] as JsonObject)?["environment"] is JsonObject environment && (string?)environment["recommendedFix"] is { Length: > 0 } fix)
            return Loc.Current.Language == AppLanguage.Chinese && (string?)environment["recommendedFixZh"] is { Length: > 0 } chinese
                ? ChineseCause(environment, chinese) + chinese : ((string?)environment["cause"] + " " + fix).Trim();
        string? category = (string?)(error?["details"] as JsonObject)?["reasonCategory"];
        if (category == "worker-start") return Loc.Current["Engine.Reason.WorkerStart"];
        if (category == "process-discovery") return Loc.Current["Engine.Reason.ProcessDiscovery"];
        return (string?)error?["message"] is { Length: > 0 } message ? message : Error((string?)error?["code"] ?? "");
    }

    // The report gives its cause only in English. Its facts name the same cause; the fix for another installed release already states it.
    private static string ChineseCause(JsonObject environment, string fix) => fix.Contains("--release-key", System.StringComparison.Ordinal) ? ""
        : environment["tiaInstallPath"] is null ? Loc.Current["Engine.Reason.TiaNotFound"]
        : (bool?)environment["opennessGroupOk"] == false ? Loc.Current["Engine.Reason.NotInOpennessGroup"] : "";

    public static string Error(HostToolResult result) => result.ErrorCode is null ? string.Empty : Error(result.ErrorCode);
}
