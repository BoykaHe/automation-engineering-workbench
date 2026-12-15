using System;
using System.IO;
using System.Linq;

namespace TiaMcp.Adapters.Contracts
{
    // ADR 0060 D3: TIA V21.1 opens a V21 project, but keeps changes only by saving it as a new version. Such a project is bound for reading:
    // a change in memory could be kept only by an upgrade, so it is refused together with every save.
    public static class OlderProjectRules
    {
        // The earlier release with the same major version whose project or local-session file this is; null for every other file.
        public static TiaRelease? Older(string? release, string? file)
        {
            if (TiaRelease.Find(release) is not { } own || string.IsNullOrEmpty(file)) return null;
            string extension;
            try { extension = Path.GetExtension(file); }
            catch (ArgumentException) { /* swallow(parse-fallback): an invalid path names no project version. */ return null; }
            return TiaRelease.All.TakeWhile(row => row != own).FirstOrDefault(row => row.MajorVersion == own.MajorVersion
                && (extension.Equals(".ap" + row.ProjectSuffix, StringComparison.OrdinalIgnoreCase)
                    || extension.Equals(".als" + row.ProjectSuffix, StringComparison.OrdinalIgnoreCase)));
        }

        public static string State(TiaRelease older, string release) => "The bound project has the older file version " + older.DisplayName
            + ". TIA Portal " + TiaRelease.Get(release).DisplayName + " can keep changes to it only by saving it as a new version, and this server never "
            + "upgrades a project, so it is bound for reading: reads, exports and previews work; saving, changing and compiling are refused.";

        public static string Refusal(TiaRelease older, string release, string operation) => operation + " was refused before it started; nothing was "
            + "changed. " + State(older, release) + " To change the project, work with TIA Portal " + older.DisplayName + ", or save it as a new version "
            + "in TIA Portal yourself and bind the new file; the older release cannot open it afterwards.";

        // Saving, archiving and transactions have no useful preview on such a project.
        public static bool Saves(string operation) => operation is "SaveProject" or "SaveProjectCopy" or "ArchiveSavedProject" or "RunToolTransaction"
            or "project-lifecycle.ArchiveSaveProjectCopy" or "project-lifecycle.ArchiveSavedProject"
            or "engineering-services.BeginEngineeringTransaction" or "engineering-services.CommitEngineeringTransaction";

        // Actions of mixed tools that only write files outside the project.
        public static bool ExportAction(string action) => action.StartsWith("export", StringComparison.Ordinal) || action == "selectiveExport";

        // The worker's decision, taken from managed state before any native call. An operation that is not known to leave the project alone
        // is refused. Open, create and close keep their own rules: they refuse a bound borrowed project or concern a secondary reference.
        public static bool WorkerAllows(string name, bool readOnly, string operation, string action, bool requestPreview)
        {
            if (Saves(name)) return false;
            if (readOnly || requestPreview) return true;
            if (name is "Attach" or "Disconnect" or "BindProject" or "ReleaseClosedProject" or "OpenProject" or "CreateProject" or "CloseProject"
                or "project-lifecycle.ConnectIsolatedPortal" or "project-lifecycle.EnsureOpennessUserGroup"
                or "engineering-services.DisposeEngineeringTransaction") return true;
            int dot = name.IndexOf('.');
            string module = dot < 0 ? "" : name.Substring(0, dot), method = name.Substring(dot + 1);
            // Version control records its state in the project, also when it writes to the workspace.
            if (module == "version-control") return false;
            if (method.StartsWith("Hardware", StringComparison.Ordinal)) method = method.Substring("Hardware".Length);
            if (new[] { "Read", "List", "Get", "Describe", "Export" }.Any(verb => method.StartsWith(verb, StringComparison.Ordinal))) return true;
            return new[] { "Get", "List", "Export" }.Any(verb => operation.StartsWith(verb, StringComparison.Ordinal))
                || operation is "GeneratePlcSourceFromBlocks" or "ShowObjectInEditor"
                || ExportAction(action) || name == "project-lifecycle.ExecuteMultiuserSession"
                    && action is "read" or "listServerProjects" or "readLockState" or "listLocalSessions";
        }
    }
}
