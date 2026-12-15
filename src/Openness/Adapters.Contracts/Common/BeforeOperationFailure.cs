using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TiaMcp.Adapters.Contracts
{
    // A call that stopped before it reached TIA Portal and changed nothing. PRECONDITION_FAILED details.condition is
    // before-operation, with a value-free reasonCategory from a closed set; the exception text stays out of protocol data.
    // None of these is an approval, permission or certification gate.
    public static class BeforeOperationFailure
    {
        public const string Condition = "before-operation";
        public const string ReleaseMismatchCondition = "release-mismatch";
        // The host was started with --offline: an authored, typed refusal instead of an untyped exception.
        public const string NativeCallsDisabledCondition = "native-calls-disabled";
        // Exception.Data key a host or worker sets when it knows which stage failed.
        public const string CategoryKey = "foundationBeforeOperationCategory";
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
                        "worker-data-root" or NativeCallsDisabledCondition => Environment,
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

        public static string Message(string category) => "The call stopped before it reached TIA Portal; nothing in the project changed. "
            + "This is not an approval, permission or certification gate and no administrator action exists for it. " + (category switch
            {
                WorkerStart => "The TIA worker process could not start. Call InitializeEnvironment (or run `tia doctor`), then retry.",
                ProcessDiscovery => "Running TIA Portal processes could not be read. Start TIA Portal of this server's release under the same "
                    + "Windows user, then call ListPortalProcessProjects again.",
                ReleaseMismatch => ReleaseMismatchNextStep,
                ProjectState => "The session or project is not in the state this call needs. Call GetSessionState, connect or open the project, "
                    + "then retry.",
                Environment => "The local TIA Portal or Openness environment is not ready. Call InitializeEnvironment and follow its recommendedFix.",
                _ => "An internal host error occurred. Export a diagnostic bundle from the Workbench and report it."
            });

        public const string ReleaseMismatchNextStep = "The running TIA Portal version differs from this server's release; use the matching "
            + "server release (V21.1 support is tracked in issue #31).";

        // A running Portal's file version names another release than the server's key, for example 21.01 (V21.1) for key 21.
        // An unreadable or unparsable version makes no claim.
        public static bool PortalVersionMismatch(string releaseKey, string? fileVersion)
        {
            var expected = new Version(TiaRelease.Get(releaseKey).ApiVersion);
            var actual = ParseVersion(fileVersion);
            // V14 SP1 may be written as 14.0 or 14.1; the original V14 is out of scope, so either minor makes no mismatch claim.
            return actual != null && (actual.Major != expected.Major || actual.Minor != expected.Minor && releaseKey != "14sp1");
        }

        private static Version? ParseVersion(string? fileVersion)
        {
            string text = (fileVersion ?? "").Trim().TrimStart('V', 'v');
            int end = text.IndexOfAny(new[] { ' ', '(', ',' });
            if (!Version.TryParse(end >= 0 ? text.Substring(0, end) : text, out var parsed)) return null;
            // Siemens file versions encode the release in the first field: 2100.0.121.1 is V21, 2101.x is V21.1, 1501.x is V15.1.
            return parsed.Major >= 1000 ? new Version(parsed.Major / 100, parsed.Major % 100) : parsed;
        }

        // Every Portal whose version is readable names another release, and at least one is readable.
        public static bool OnlyOtherReleasesRunning(string releaseKey, IEnumerable<string?> fileVersions)
        {
            bool any = false;
            foreach (var version in fileVersions)
            {
                if (ParseVersion(version) == null) continue;
                if (!PortalVersionMismatch(releaseKey, version)) return false;
                any = true;
            }
            return any;
        }

        public static AdapterPreconditionException ReleaseMismatchRefusal(string releaseKey)
            => AdapterPreconditionException.Failed("The running TIA Portal is not " + TiaRelease.Get(releaseKey).DisplayName
                + ". Nothing was changed; this is not an approval gate. " + ReleaseMismatchNextStep, ReleaseMismatchCondition, null);

        public static void Mark(IDictionary data, string category)
        {
            if (IsCategory(category) && data[CategoryKey] == null) data[CategoryKey] = category;
        }
    }
}
