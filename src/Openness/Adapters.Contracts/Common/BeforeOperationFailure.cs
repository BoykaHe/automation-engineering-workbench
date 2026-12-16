using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TiaMcp.Adapters.Contracts
{
    // A call that stopped before the operation started and changed nothing. PRECONDITION_FAILED details.condition is
    // before-operation, with a value-free reasonCategory from a closed set; the exception text stays out of protocol data.
    // None of these is a certification gate, and none changes Workbench write approval.
    public static class BeforeOperationFailure
    {
        public const string Condition = "before-operation";
        public const string ReleaseMismatchCondition = "release-mismatch";
        // Exception.Data key a host or worker sets when it knows which stage failed.
        public const string CategoryKey = "foundationBeforeOperationCategory";
        // Value-free start facts for the host log only: the stage that failed and the exit code of a worker that died.
        public const string StartStageKey = "foundationStartStage";
        // Where the API directory came from: host-option, environment, registry, default-folder or none.
        public const string ApiSourceKey = "foundationApiSource";
        public const string ExitCodeKey = "foundationWorkerExitCode";
        public const string WorkerExceptionTypeKey = "foundationWorkerExceptionType";
        public const string WorkerHResultKey = "foundationWorkerHResult";
        public const string WorkerStart = "worker-start";
        public const string ProcessDiscovery = "process-discovery";
        public const string ReleaseMismatch = "release-mismatch";
        public const string ProjectState = "project-state";
        public const string Environment = "environment";
        public const string Internal = "internal";

        public static IReadOnlyList<string> Categories { get; } =
            Array.AsReadOnly(new[] { WorkerStart, ProcessDiscovery, ReleaseMismatch, ProjectState, Environment, Internal });

        private static readonly string[] ProcessDiscoveryTools = { "ListPortalProcessProjects", "GetPortalConnectionReadiness", "ConnectPortal" };

        public static bool IsCategory(string? value) => value != null && Categories.Contains(value, StringComparer.Ordinal);

        // Computed from exception types, Data marks and the tool name only; never from exception messages.
        public static string Category(Exception? error, string? tool = null, string? reportedExceptionType = null)
        {
            for (var cause = error; cause != null; cause = cause.InnerException)
                if (cause.Data[CategoryKey] is string marked && IsCategory(marked)) return marked;
            for (var cause = error; cause != null; cause = cause.InnerException)
                if (cause is AdapterPreconditionException refusal && !refusal.IsArgument)
                    return refusal.Condition switch
                    {
                        ReleaseMismatchCondition => ReleaseMismatch,
                        "worker-data-root" or AdapterPreconditionException.FolderNotWritableCondition => Environment,
                        "worker-faulted" => WorkerStart,
                        _ => ProjectState
                    };
            if (reportedExceptionType == nameof(AdapterPreconditionException)) return ProjectState;
            for (var cause = error; cause != null; cause = cause.InnerException)
                if (EnvironmentType(cause.GetType().Name)) return Environment;
            if (EnvironmentType(reportedExceptionType)) return Environment;
            return tool != null && ProcessDiscoveryTools.Contains(tool, StringComparer.Ordinal) ? ProcessDiscovery : Internal;
        }

        private static bool EnvironmentType(string? name) => name is nameof(FileNotFoundException) or nameof(FileLoadException)
            or nameof(BadImageFormatException) or nameof(TypeLoadException) or nameof(DllNotFoundException) or nameof(DirectoryNotFoundException)
            or nameof(UnauthorizedAccessException) or "SecurityException";

        public static string Message(string category) => "The call stopped before the operation started; nothing in the project changed. "
            + "This is a technical failure, not an approval or certification refusal; Workbench write approval is unchanged. " + (category switch
            {
                WorkerStart => "The TIA worker process could not start. Retry once. If it fails again, stop retrying: export a diagnostic "
                    + "bundle from the Workbench and report it.",
                ProcessDiscovery => "Running TIA Portal processes could not be read. Start TIA Portal of this server's release under the same "
                    + "Windows user, then call ListPortalProcessProjects again.",
                ReleaseMismatch => "Possible cause: the running TIA Portal is another release than this server.",
                ProjectState => "The session or project is not in the state this call needs. Call GetSessionState, connect or open the project, "
                    + "then retry.",
                Environment => "The local TIA Portal or Openness environment is not ready. Call InitializeEnvironment and follow its recommendedFix.",
                _ => "An internal host error occurred. Export a diagnostic bundle from the Workbench and report it."
            });

        // A running Portal's file version names another release than the server's key, for example 21.01 (V21.1) for key 21.
        // An unreadable or unparsable version makes no claim.
        public static bool PortalVersionMismatch(string releaseKey, string? fileVersion)
        {
            var expected = new Version(TiaRelease.Get(releaseKey).ApiVersion);
            var actual = ParseVersion(fileVersion);
            // A service-pack API (V14 SP1 is 14.0.1) may be written as 14.0 or 14.1, so its minor makes no mismatch claim.
            return actual != null && (actual.Major != expected.Major || actual.Minor != expected.Minor && expected.Build == 0);
        }

        private static Version? ParseVersion(string? fileVersion)
        {
            string text = (fileVersion ?? "").Trim().TrimStart('V', 'v');
            int end = text.IndexOfAny(new[] { ' ', '(', ',' });
            if (!Version.TryParse(end >= 0 ? text.Substring(0, end) : text, out var parsed)) return null;
            // Siemens file versions encode the release in the first field: 2100.0.121.1 is V21, 2101.x is V21.1, 1501.x is V15.1.
            return parsed.Major >= 1000 ? new Version(parsed.Major / 100, parsed.Major % 100) : parsed;
        }

        // At least one Portal runs and every one names another release. One unreadable process may be the matching Portal,
        // so it blocks the claim.
        public static bool OnlyOtherReleasesRunning(string releaseKey, IEnumerable<string?> fileVersions)
        {
            bool any = false;
            foreach (var version in fileVersions)
            {
                if (ParseVersion(version) == null || !PortalVersionMismatch(releaseKey, version)) return false;
                any = true;
            }
            return any;
        }

        public static AdapterPreconditionException ReleaseMismatchRefusal(string releaseKey)
        {
            var release = TiaRelease.Get(releaseKey);
            // V21 and V21.1 share a major version, and each serves only its own processes (ADR 0060 D2).
            var sibling = TiaRelease.All.FirstOrDefault(row => row.MajorVersion == release.MajorVersion && row.Key != release.Key);
            return AdapterPreconditionException.Failed("Running TIA Portal processes could not be read; nothing was changed. "
                + "Possible cause: every running TIA Portal is another release than this server, " + release.Label(false) + ". Start TIA Portal "
                + release.DisplayName + (sibling != null
                    ? ". If " + sibling.Label(false) + " is running, use its own server release: select " + sibling.Key + " (--release-key "
                        + sibling.Key + ")."
                    : ", or use the server release for the running version if one is available."), ReleaseMismatchCondition, null);
        }

        public static void Mark(IDictionary data, string category)
        {
            if (IsCategory(category) && data[CategoryKey] == null) data[CategoryKey] = category;
        }
    }
}
