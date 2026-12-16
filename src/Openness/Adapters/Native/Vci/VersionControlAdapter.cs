#if OPENNESS_VCI
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.VersionControl;
using System;
using TiaMcpServer.Siemens;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Engineering;
using TiaMcp.Adapters.Native.Hmi;
using NativeVci = TiaOpenness.Openness.VersionControlPrimitives;
#if !OPENNESS_VCI_MODERN
using MappedObject = Siemens.Engineering.VersionControl.WorkspaceMapping;
#endif
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif
#if OPENNESS_VCI_MODERN
using PortVci = TiaOpenness.Openness.VersionControlPrimitives;
#else
using PortVci = TiaMcp.Adapters.Native.Vci.LegacyVciPortPrimitives;
#endif

using TiaMcp.Adapters.Contracts.Siemens;

namespace TiaMcp.Adapters.Native.Vci
{
    // TIA Portal's Version Control Interface (VCI) is available through Openness starting with V16.
    //
    // A TIA project is a binary blob that Git cannot diff. VCI fixes that: a *workspace* is a
    // plain folder holding one text file per mapped object (.s7dcl / .xml), which IS diffable and
    // commitable. Native Openness supports synchronization in both directions; this adapter exposes
    // ProjectToWorkspace only and refuses WorkspaceToProject, including previews.
    //
    // ExportObject writes new workspace files and creates their mappings (V20+). V20 instead exports PLC XML with the
    // object's own Export, proves it and connects it, because its ExportObject wrote the file and threw.
    // V16/V17 export or verify the XML before creating the mapping. V18/V19 create the mapping then synchronize.
    internal sealed partial class VersionControlAdapter
    {
        private readonly Func<IEngineeringServiceProvider?> project;

        private IEngineeringServiceProvider? VciProject => project();

        public VersionControlAdapter(Func<IEngineeringServiceProvider?> project) => this.project = project;

        // Follows the release feature table. Fixtures that run one build for V20 and V21 set it explicitly per release.
        internal bool ExportsXmlBeforeConnect { get; set; } = ReleaseExportsXmlBeforeConnect;

        // The VCI service must be kept alive for the whole session. Openness disposes the objects
        // reached through a service once that service instance is collected, so re-acquiring it on
        // every call makes workspaces obtained in an earlier call throw
        // "Access to a disposed object of type Workspace" — observed, not theoretical.
        private object? _vciOwnerProject;
        private VersionControlInterface? _vciCached;

        private VersionControlInterface RequireVci()
        {
            var project = VciProject;
            if (project == null)
            {
                _vciOwnerProject = null;
                _vciCached = null;
                _vciKeepAlive.Clear();
                throw new PortalException(PortalErrorCode.InvalidState,
                    "No project is open. Call ConnectPortal, then AttachOpenProject / OpenProject first.");
            }
            if (_vciCached != null && ReferenceEquals(_vciOwnerProject, project))
                return _vciCached;

            var vci = PortVci.Service(project as IEngineeringServiceProvider);
            if (vci == null)
                throw new InvalidOperationException(
                    "This project exposes no VersionControlInterface. VCI requires TIA Portal V16 or later and a project supporting this service.");
            _vciKeepAlive.Clear();
            _vciOwnerProject = project;
            _vciCached = vci;
            Keep(vci);
            return vci;
        }

        // Openness hands out COM-backed proxies whose lifetime is tied to the parent they came from.
        // Let an intermediate (WorkspaceGroup, or the service itself) get collected and every object
        // reached through it dies with it — "Access to a disposed object of type Workspace". So every
        // intermediate stays rooted here for as long as the project is open. Observed, not theoretical.
        private readonly List<object> _vciKeepAlive = new List<object>();

        private T Keep<T>(T o) where T : class
        {
            if (o != null) _vciKeepAlive.Add(o);
            return o!;
        }

        /// <summary>All workspaces, walking the system group and any nested user groups. Nothing here is lazy:
        /// a yield-return iterator would let the groups be collected between MoveNext calls.</summary>
        private List<Workspace> AllWorkspaces(VersionControlInterface vci)
        {
            var found = new List<Workspace>();
            var pending = new Stack<WorkspaceGroup>();
            // The root is the typed WorkspaceSystemGroup, its descendants are WorkspaceUserGroups (Name / Groups / Workspaces).
            WorkspaceSystemGroup root = Keep(PortVci.Group(vci));
            pending.Push(root);
            while (pending.Count > 0)
            {
                var g = pending.Pop();
                foreach (var w in PortVci.Enumerate(Keep(PortVci.Workspaces(g)))) found.Add(Keep(w));
                foreach (WorkspaceUserGroup sub in PortVci.Enumerate(Keep(PortVci.Groups(g)))) pending.Push(Keep(sub));
            }
            return found;
        }

        private Workspace FindWorkspace(VersionControlInterface vci, string name)
            => Select(AllWorkspaces(vci), name, PortVci.Name);

        // A throwing Openness call can dispose the workspace and its children.
        private Workspace ReAcquireWorkspace(string name)
        {
            _vciCached = null;
            _vciOwnerProject = null;
            _vciKeepAlive.Clear();
            return FindWorkspace(RequireVci(), name);
        }

        private IEnumerable<MappedObject> WorkspaceMappings(Workspace workspace)
        {
            foreach (var mapping in PortVci.Enumerate(Keep(PortVci.MappedObjects(workspace)))) yield return mapping;
        }

        // Reads names and folders only. The comparison of an object starts after the whole selection is known.
        private IEnumerable<MappedObject> SelectedMappings(Workspace workspace, VersionControlFilter filter)
        {
            if (filter.IsEmpty) return WorkspaceMappings(workspace);
            string root = SafeRoot(workspace);
            var folders = new Dictionary<object, ProjectFolder>();
            var selected = WorkspaceMappings(workspace).Where(mapping => filter.Select(
                () => FilterNames(mapping, () => ProjectNames(mapping, folders)), () => FilterNames(mapping, () => WorkspaceNames(root, mapping)),
                () => SafeName(mapping))).ToList();
            filter.RequireSelection();
            return selected;
        }

        // A disposed object (a disconnected mapping) and an ordinary refused read leave this mapping unchecked. A lost connection ends the call.
        private static string[]? FilterNames(MappedObject mapping, Func<string[]> read)
        {
            try { return read(); }
            catch (Exception error) when (NativeRefusalProbe.AllowsRefusalProof(error) || HmiReadPolicy.DisposedObjectOnly(error)
                || NativeRefusalProbe.DisposedTarget(mapping, error))
            { /* swallow(probe-optional): the reply names the mapping as not checked against the filter. */ return null; }
        }

        private static string[] WorkspaceNames(string root, MappedObject mapping)
        {
            string name = PortVci.FileName(mapping) ?? throw new InvalidOperationException("The mapping has no file name.");
            string path = Path.Combine(PortVci.Directory(mapping).FullName, name);
            string folder = root.TrimEnd('\\', '/') + "\\";
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) path = path.Substring(folder.Length);
            return new[] { path + (VciExportPolicy.IsXml(SafeFormat(mapping)) ? ".xml" : ".s7dcl"), path };
        }

        // The path of a project folder from the station or device group, and from the PLC or HMI software below it.
        private sealed class ProjectFolder
        {
            internal string Path = "", Name = "";
            internal string? Software;
            internal bool Hardware;
        }

        // The object's name, its path from the station or device group, and its path from the PLC or HMI software.
        private static string[] ProjectNames(MappedObject mapping, Dictionary<object, ProjectFolder> folders)
        {
            var target = NativeVci.MappedTarget(mapping) ?? throw new InvalidOperationException("The mapping has no project object.");
            var found = ReadFolder(target, folders);
            return new[] { found.Name, found.Path, found.Software ?? found.Path };
        }

        // Reads a folder once for each call. A failed read is not kept.
        private static ProjectFolder FolderAt(IEngineeringObject? current, Dictionary<object, ProjectFolder> folders)
        {
            if (current == null || current is EngineeringProject) return new ProjectFolder();
            if (!folders.TryGetValue(current, out var found)) folders.Add(current, found = ReadFolder(current, folders));
            return found;
        }

        private static ProjectFolder ReadFolder(IEngineeringObject current, Dictionary<object, ProjectFolder> folders)
        {
            var type = current.GetType();
            // As HardwareAddressPrimitives.HardwareOwnerPath: a service, such as the software container, has no name and names its owner in OwnedBy.
            var above = FolderAt(type.GetProperty("OwnedBy")?.GetValue(current) as IEngineeringObject ?? (current as IEngineeringInstance)?.Parent, folders);
            if (type.GetProperty("Name") == null) return above;
            string name = current is DeviceSystemGroup ? VciWorkspaceLayout.UngroupedFolder : PortVci.Attribute(current, "Name")?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("A project folder has no readable name.");
            // A device, its CPU and its PLC software often have the same name: one folder is enough, as in the workspace.
            bool same = above.Hardware && string.Equals(above.Name, name, StringComparison.OrdinalIgnoreCase);
            return new ProjectFolder {
                Name = name, Hardware = current is HardwareObject,
                Path = same ? above.Path : above.Path.Length == 0 ? name : above.Path + "/" + name,
                Software = current is Software ? name : above.Software == null ? null : above.Software + "/" + name
            };
        }

        public VersionControlResult GetVersionControlWorkspaces()
        {
            try
            {
                var vci = RequireVci();
                var lines = new List<string>();
                var entries = new HmiArray();
                int n = 0;
                foreach (var w in AllWorkspaces(vci))
                {
                    n++;
                    int mapped = 0;
                    try { mapped = PortVci.Count(PortVci.MappedObjects(w)); } catch { /* swallow(probe-optional): An unavailable mapped-object count leaves the existing zero fallback while other workspace fields remain readable. */ }
                    string root = "";
                    try { root = PortVci.Root(w)?.FullName ?? ""; } catch { /* swallow(probe-optional): An unavailable workspace root leaves the existing empty-path fallback in the workspace listing. */ }
                    lines.Add(string.Format(
                        "{0} | folder={1} | mappedObjects={2} | language={3}",
                        PortVci.Name(w), root, mapped, SafeLanguage(w)));
                    entries
                        .Add(new HmiObject { ["name"] = PortVci.Name(w), ["rootPath"] = root, ["mappedObjectCount"] = mapped, ["language"] = SafeLanguage(w) });
                }
                return new VersionControlResult
                {
                    Message = n == 0
                        ? "No version control workspace exists in this project yet. Create one with " +
                          "CreateVersionControlWorkspace, then use ConnectProjectToWorkspace to map project objects."
                        : n + " version control workspace(s).",
                    Items = lines,
                    Meta = HmiMeta.Basic(true, ("workspaces", entries)),
                };
            }
            catch (Exception ex)
            {
                return new VersionControlResult
                {
                    Message = "ListVersionControlWorkspaces failed: " + EngineeringFailureDetail.Diagnostic(ex),
                    Meta = FailureEvidence(ex),
                };
            }
        }

        private static string SafeLanguage(Workspace w)
        {
            try { return PortVci.Language(w)?.ToString() ?? "-"; }
            catch { /* swallow(probe-optional): An unavailable workspace language is represented by the existing dash placeholder. */ return "-"; }
        }

        public VersionControlResult GetVersionControlStatus(
            string workspaceName = "",
            bool changedOnly = true,
            string[]? objectPaths = null,
            string[]? workspacePaths = null)
        {
            try
            {
                var filter = new VersionControlFilter(objectPaths, workspacePaths);
                var vci = RequireVci();
                var ws = FindWorkspace(vci, workspaceName);

                var lines = new List<string>();
                var entries = new HmiArray();
                var mappingFiles = new MappingFiles();
                var disconnected = new List<string>();
                int total = 0, differing = 0, unknown = 0, unverifiedEqual = 0;
                foreach (var mo in SelectedMappings(ws, filter))
                {
                    total++;
                    CompareState state;
                    bool mappingDisconnected = false;
                    string? error = null;
                    string? refreshMessage = null;
                    // GetStatus() returns an IndividualObjectCompareResult; ToString() on it yields the type
                    // name, not the verdict. The verdict is CompareState (Equal / Unequal / WorkspaceFileMissing).
                    try { state = PortVci.State(PortVci.ReadStatus(mo, out refreshMessage)); }
                    catch (Exception ex)
                    {
                        state = CompareState.Unknown;
                        error = EngineeringFailureDetail.Diagnostic(ex);
#if OPENNESS_VCI_MODERN
                        mappingDisconnected = NativeRefusalProbe.DisposedTarget(mo, ex);
#else
                        mappingDisconnected = NativeVci.DisposedStatus(ex);
#endif
                        if (mappingDisconnected) error = NativeVci.DisconnectedMapping + ": " + error;
                    }
                    if (state == CompareState.Unknown) unknown++;
                    else if (state != CompareState.Equal) differing++;
                    else if (refreshMessage != null) unverifiedEqual++;
                    string name = SafeName(mo), path = SafeFile(mo);
                    string? format = SafeFormat(mo);
                    if (mappingDisconnected) disconnected.Add(name);
                    mappingFiles.Add(name, path, format);
                    if (changedOnly && state == CompareState.Equal && refreshMessage == null) continue;
                    var status = error == null ? state.ToString() : "Unknown(" + error + ")";
                    var line = $"{name} | {status} | file={path}" + (format == null ? "" : " | format=" + format);
                    var row = new HmiObject { ["name"] = name, ["compareState"] = state.ToString(),
                        ["error"] = error, ["filePath"] = path, ["fileFormat"] = format ?? "" };
                    if (state == CompareState.Equal && refreshMessage != null) row["verified"] = false;
                    lines.Add(line + RefreshNote(row, refreshMessage));
                    entries.Add(row);
                }

                mappingFiles.ReportDuplicates(lines);
                string summary = $"Workspace '{PortVci.Name(ws)}': {total} mapped object(s), {differing} differ from the workspace files.";
                string selectedName = PortVci.Name(ws);
                string root = SafeRoot(ws);
                // Files of the objects that the filter left out are not "without a mapping", so a filtered call does not report such files.
                string[]? unmappedFiles = null;
                string unlisted = filter.IsEmpty ? mappingFiles.UnmappedXmlSummary(root, out unmappedFiles) : "";
                var result = new VersionControlResult
                {
                    Message = summary + (unknown > 0 ? " " + unknown + " comparison(s) are unknown. Inspect the individual status before export."
                        : total == 0 ? " Use ConnectProjectToWorkspace to map objects."
                        : differing == 0 && (unverifiedEqual > 0 || unlisted.Length > 0) ? ""
                        : differing == 0
                            ? filter.IsEmpty ? " Project and workspace are in sync — nothing to commit." : " The selected objects are in sync."
                            : " Call SynchronizeVersionControlWorkspace(direction='ProjectToWorkspace') to write the changes out, then commit.")
                        + VersionControlResult.StoredEqualSummary(unverifiedEqual) + VersionControlResult.DisconnectedSummary(disconnected) + unlisted
                        + (filter.IsEmpty ? "" : filter.Summary),
                    Items = lines,
                    // envelope: legacy-multiple-dynamic-fields
                    Meta = new HmiObject {
                        ["timestamp"] = TiaMcp.Logic.ModelContextProtocol.ResponseClock.Now, ["success"] = true, ["workspaceName"] = selectedName,
                            ["rootPath"] = root, ["total"] = total, ["differing"] = differing, ["unknown"] = unknown,
                            ["dataComplete"] = unknown == 0 && unverifiedEqual == 0 && filter.Complete, ["unverifiedEqual"] = unverifiedEqual,
                            ["objects"] = entries, ["unmappedFiles"] = unmappedFiles
                    },
                };
                if (!filter.IsEmpty)
                {
                    result.Meta.Remove("unmappedFiles");
                    result.Meta["filter"] = new HmiObject(filter.Evidence());
                }
                return result;
            }
            catch (Exception ex)
            {
                return new VersionControlResult
                {
                    Message = "GetVersionControlStatus failed: " + EngineeringFailureDetail.Diagnostic(ex),
                    Meta = FailureEvidence(ex),
                };
            }
        }

        private sealed class MappingFiles
        {
            private readonly Dictionary<string, (string Name, string Path, string File, int Count)> entries = new(StringComparer.OrdinalIgnoreCase);
            private bool unreadablePath;
            private static string Key(string path, string? format) => path + "|" + (VciExportPolicy.IsXml(format) ? "xml" : format);
            internal string? ExistingFile(string path, string format) => entries.TryGetValue(Key(path, format), out var entry) ? entry.File : null;

            internal void Add(string name, string path, string? format)
            {
                bool readable;
                try { readable = name != "?" && Path.IsPathRooted(path); }
                catch (ArgumentException) /* swallow(probe-optional): An invalid row path makes the unmapped-file scan inconclusive. */
                { readable = false; }
                if (!readable)
                {
                    unreadablePath = true;
                    return;
                }
                string key = Key(path, format);
                entries.TryGetValue(key, out var prior);
                string file = VciExportPolicy.IsXml(format) ? path + ".xml" : path;
                entries[key] = (name, path, file, prior.Count + 1);
            }

            internal string UnmappedXmlSummary(string root, out string[]? unmappedFiles)
            {
                const int summaryLimit = 20, evidenceLimit = 200;
                const string unavailable = " Workspace XML files could not be checked for missing mappings.";
                unmappedFiles = null;
                try
                {
                    if (unreadablePath || !Path.IsPathRooted(root)) return unavailable;
                    var mappedPaths = new HashSet<string>(entries.Values.Select(entry => entry.Path), StringComparer.OrdinalIgnoreCase);
                    var names = new DirectoryInfo(root).EnumerateFiles("*.xml")
                        .Where(file => file.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
                        .Where(file => !mappedPaths.Contains(file.FullName) && !mappedPaths.Contains(Path.ChangeExtension(file.FullName, null)))
                        .Select(file => file.Name).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
                    unmappedFiles = names.Length <= evidenceLimit ? names : names.Take(evidenceLimit).ToArray();
                    if (names.Length == 0) return "";
                    string remaining = names.Length > summaryLimit ? $" and {names.Length - summaryLimit} more" : "";
                    return $" {names.Length} workspace file(s) without a mapping: {string.Join(", ", names.Take(summaryLimit))}{remaining}. "
                        + "The object may have been re-imported, renamed or deleted. Reconnect it to map it again.";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException
                    or ArgumentException or NotSupportedException)
                { return unavailable; }
            }

            internal void ReportDuplicates(List<string> lines)
            {
                foreach (var entry in entries.Values.Where(entry => entry.Count > 1))
                    lines.Add(entry.Name + " | duplicate mapping | file=" + entry.File + " | mappings=" + entry.Count);
            }
        }

        private static string RefreshNote(HmiObject row, string? refreshMessage)
        {
            if (refreshMessage == null) return "";
            row["refreshMessage"] = refreshMessage;
            return VersionControlResult.RefreshSeparator + refreshMessage;
        }

        private static string SafeName(MappedObject mo)
        {
            try { return PortVci.FileName(mo) ?? "?"; } catch { /* swallow(probe-optional): An unavailable mapped-object name is represented by the existing question-mark placeholder. */ return "?"; }
        }

        private static string SafeFile(MappedObject mo)
        {
            try
            {
                string d = "";
                try { d = PortVci.Directory(mo)?.FullName ?? ""; } catch { /* swallow(probe-optional): An unavailable directory leaves the filename-only fallback intact. */ }
                string f = PortVci.FileName(mo) ?? "";
                return string.IsNullOrEmpty(d) ? f : d.TrimEnd('\\', '/') + "\\" + f;
            }
            catch { /* swallow(probe-optional): An unreadable mapped-object path is represented by the existing question-mark placeholder. */ return "?"; }
        }

        private static string? SafeFormat(MappedObject mo)
        {
            try { return PortVci.Format(mo) ?? ""; }
            catch { /* swallow(probe-optional): An unavailable mapped-object format omits the optional format suffix. */ return null; }
        }

        public VersionControlResult SyncVersionControlWorkspace(
            string direction = "ProjectToWorkspace",
            string workspaceName = "",
            bool dryRun = true,
            bool changedOnly = true,
            string[]? objectPaths = null,
            string[]? workspacePaths = null)
        {
            var attempts = new VciSyncAttempts(LegacyXmlExport);
            var selection = new VciSyncSelection();
            var lines = new List<string>();
            var rows = new HmiArray();
            var failures = new HmiArray();
#if OPENNESS_VCI_INITIAL
            var plannedFiles = new HmiArray();
#endif
            var unverified = new List<(string Name, bool Inconsistent, bool Exported)>();
            bool reportRows = false;
            var notAttempted = new List<string>();
            int failed = 0;
            VersionControlFilter? filter = null;
            string filterSummary = "";
            try
            {
                SynchronizationMode mode;
                string d = (direction ?? "").Trim();
                if (d.Equals("ProjectToWorkspace", StringComparison.OrdinalIgnoreCase)) mode = SynchronizationMode.ProjectToWorkspace;
                else if (d.Equals("WorkspaceToProject", StringComparison.OrdinalIgnoreCase)) mode = SynchronizationMode.WorkspaceToProject;
                else
                    return new VersionControlResult
                    {
                        Message = "direction must be 'ProjectToWorkspace' (export for commit) or " +
                                  "'WorkspaceToProject' (import to restore); got '" + direction + "'.",
                        Meta = HmiMeta.Basic(false, ("v4Rejection", "INVALID_ARGUMENT")),
                    };

                // Exporting (project -> text files) is allowed; importing (text files -> project)
                // overwrites blocks in the engineer's project and is rejected here.
                if (mode == SynchronizationMode.WorkspaceToProject)
                    return new VersionControlResult
                    {
                        Message = "direction='WorkspaceToProject' (restoring a Git version back INTO the project) " +
                                  "overwrites blocks in the open project and is a commercial-tier operation. " +
                                  "Everything else is free — CreateVersionControlWorkspace, ConnectProjectToWorkspace, " +
                                  "GetVersionControlStatus and SynchronizeVersionControlWorkspace(direction='ProjectToWorkspace') " +
                                  "— so you can put the project under version control, see exactly what changed, " +
                                  "export it as text and commit it.",
                        Meta = HmiMeta.Basic(false, ("v4Rejection", "UNSUPPORTED_CAPABILITY")),
                    };

                filter = new VersionControlFilter(objectPaths, workspacePaths);
                var vci = RequireVci();
                var ws = FindWorkspace(vci, workspaceName);

                string ReadStatus(MappedObject mo, out string? refreshMessage) => PortVci.State(PortVci.ReadStatus(mo, out refreshMessage)).ToString();
                string ReadDirectory(MappedObject mo) => PortVci.Directory(mo)?.ToString() ?? "";
                string wsName = PortVci.Name(ws);
                string wsRoot = SafeRoot(ws);
                var targets = new List<(MappedObject Object, bool ProbeFailed, string State, string? RefreshMessage)>();
#if OPENNESS_VCI_MODERN
                Func<Exception, bool>? isDisconnected = null;
#else
                var stored = new List<VciStoredEqual>();
                Func<Exception, bool> isDisconnected = NativeVci.DisposedStatus;
#endif
                var mappings = SelectedMappings(ws, filter);
                if (!filter.IsEmpty) filterSummary = filter.Summary;
                foreach (var mo in mappings)
                {
                    string state = "Unknown";
                    string? refreshMessage = null;
#if OPENNESS_VCI_INITIAL
                    Func<bool> fileMissing = () => VciExportPolicy.FileExists(NativeVci.TryMappingFile(wsRoot, mo)) == false;
#else
                    Func<bool>? fileMissing = null;
#endif
                    bool include = selection.Include(() => state = ReadStatus(mo, out refreshMessage), changedOnly, out bool probeFailed,
                        () => SafeName(mo), isDisconnected, out bool disconnected, fileMissing);
                    reportRows |= refreshMessage != null || disconnected;
#if !OPENNESS_VCI_MODERN
                    if (disconnected)
                    {
                        var mappingName = SafeName(mo);
                        string file = NativeVci.TryMappingFile(wsRoot, mo)?.FullName ?? mappingName;
                        string reason = NativeVci.DisconnectedMapping + ": " + file + ". " + TiaMcp.Adapters.Contracts.VersionControlResult.Reconnect;
                        lines.Add(mappingName + " | " + reason);
                        rows.Add(new HmiObject { ["name"] = mappingName, ["stateBefore"] = state, ["outcome"] = "skipped-disconnected",
                            ["reason"] = reason, ["filePath"] = file });
                        continue;
                    }
#endif
                    if (include)
                        targets.Add((mo, probeFailed, state, refreshMessage));
#if !OPENNESS_VCI_MODERN
                    else if (state == "Equal" && refreshMessage != null)
                    {
                        selection.SelectStored(dryRun);
                        stored.Add(new VciStoredEqual(wsRoot, mo, SafeName(mo), refreshMessage));
                    }
#endif
                }

                HmiObject Evidence()
                {
                    var meta = selection.Evidence(dryRun, attempts.Synchronized, failed);
                    meta["workspaceName"] = wsName;
                    meta["rootPath"] = wsRoot;
                    AddFilter(meta);
#if OPENNESS_VCI_INITIAL
                    if (dryRun) meta["plannedFiles"] = plannedFiles;
#endif
                    if (reportRows) meta["items"] = rows;
                    AddNotAttempted(meta);
                    attempts.AddEvidence(meta);
                    return meta;
                }

#if !OPENNESS_VCI_MODERN
                void ReportProof(VciStoredEqual proof)
                {
                    string name = proof.Path.Stem;
                    var row = new HmiObject { ["name"] = name, ["filePath"] = proof.Proof.File?.FullName, ["stateBefore"] = "Equal",
                        ["workspaceFileSha256"] = proof.InitialHash, ["outcome"] = proof.Outcome, ["verification"] = proof.Verification,
                        ["fileChanged"] = proof.FileChanged, ["nativeMessage"] = proof.Message };
                    string description = dryRun ? "verify-before-export (TIA content is written if they differ)" : proof.Outcome;
                    if (proof.Outcome == "not-verified" && proof.Message != null) description += " | FAILED: " + proof.Message;
                    if (proof.NotAttempted) { description += " | not-attempted"; notAttempted.Add(name); row["notAttempted"] = true; }
                    lines.Add(name + " | " + description + " | file=" + row["filePath"] + RefreshNote(row, proof.RefreshMessage));
                    rows.Add(row);
                    if (dryRun) return;
                    selection.FinishStored(proof.Outcome);
                    attempts.RecordProof(proof.Issued, proof.Outcome, proof.Unconfirmed, proof.Message);
                    if (proof.Outcome == "not-verified")
                    {
                        failed++;
                        unverified.Add((name, proof.Inconsistent, proof.Verification == "no-match"));
                        failures.Add(row);
                    }
                }
                if (dryRun)
                {
                    VciStoredEqual.PrepareAll(stored, true);
                    foreach (var proof in stored) ReportProof(proof);
                }
#endif
                if (targets.Count == 0 && selection.UnverifiedEqual == 0)
                    return new VersionControlResult
                    {
                        Message = selection.Summary("Workspace '" + wsName + "': nothing selected to synchronize.", noTargets: true)
                            + filterSummary + " Folder: " + wsRoot,
                        Items = lines,
                        Meta = Evidence(),
                    };

                if (dryRun)
                {
                    foreach (var target in targets)
                    {
                        var name = SafeName(target.Object);
                        var outcome = "would sync " + mode;
                        var row = new HmiObject { ["name"] = name, ["stateBefore"] = target.State, ["outcome"] = outcome };
#if OPENNESS_VCI_INITIAL
                        var file = NativeVci.TryMappingFile(wsRoot, target.Object);
                        row["filePath"] = file?.FullName;
                        row["fileExists"] = VciExportPolicy.FileExists(file);
                        plannedFiles.Add(new HmiObject { ["filePath"] = row["filePath"], ["fileExists"] = row["fileExists"] });
                        reportRows = true;
#endif
#if !OPENNESS_VCI_INITIAL && !OPENNESS_VCI_MODERN
                        if (target.RefreshMessage != null) row["filePath"] = NativeVci.TryMappingFile(wsRoot, target.Object)?.FullName;
#endif
                        string fileNote = target.RefreshMessage != null && row.TryGetValue("filePath", out var path) ? " | file=" + path : "";
                        lines.Add(name + " | " + outcome + fileNote + RefreshNote(row, target.RefreshMessage));
                        rows.Add(row);
                    }
                    string message = string.Format(
                        "DRY RUN — nothing was written. {0} object(s) would be synchronized {1} in workspace '{2}'. Call again with dryRun=false to do it.",
                        targets.Count, mode, wsName);
                    message = selection.Summary(message) + filterSummary + " Folder: " + wsRoot;
                    var meta = Evidence();
                    meta["wouldSynchronize"] = targets.Count;
                    return new VersionControlResult { Message = message, Items = lines, Meta = meta };
                }

                // If one export disposes the workspace, the other selected mappings may also need fresh handles.
                var prepared = targets.Select(t => (t.Object, t.ProbeFailed, t.State, t.RefreshMessage,
#if !OPENNESS_VCI_MODERN
                    File: t.RefreshMessage == null ? null : NativeVci.TryMappingFile(wsRoot, t.Object)?.FullName,
#else
                    File: (string?)null,
#endif
                    Path: VciSyncTarget.Capture(SafeName(t.Object), () => ReadDirectory(t.Object)))).ToArray();
#if !OPENNESS_VCI_MODERN
                bool stopped = VciStoredEqual.PrepareAll(stored, false);
#else
                bool stopped = false;
#endif
                Workspace? current = ws;
                MappedObject FindCurrent(VciSyncTarget path) => path.Find(
                    WorkspaceMappings(current ??= ReAcquireWorkspace(wsName)), PortVci.FileName, ReadDirectory);
                Exception? lookupFailure = null;
                bool reacquireNext = false;
                foreach (var target in prepared)
                {
                    if (stopped)
                    {
                        RecordNotAttempted(target.Path.Stem, target.State);
                        continue;
                    }
                    var mo = target.Object;
                    if (reacquireNext)
                    {
                        try { mo = attempts.FindNext(() => FindCurrent(target.Path)); }
                        catch (Exception error)
                        {
                            lookupFailure = error;
                            stopped = true;
                            RecordNotAttempted(target.Path.Stem, target.State);
                            continue;
                        }
                    }
                    string? readbackMessage = null;
#if OPENNESS_VCI_INITIAL
                    Func<Action, bool> repair = issued => NativeVci.RepairMissingFile(wsRoot, mo, attempts.RecordFile, issued);
#else
                    Func<Action, bool>? repair = null;
#endif
                    string? failure = attempts.Synchronize(wsRoot, target.Path, () => PortVci.Synchronize(mo, mode),
                        () => { current = null; return FindCurrent(target.Path); }, fresh => ReadStatus(fresh, out readbackMessage),
                        target.ProbeFailed, out var statusAfter, mode.ToString(), repair);
                    string name = target.Path.Stem;
                    var row = new HmiObject { ["name"] = name, ["stateBefore"] = target.State, ["outcome"] = failure == null ? "synchronized" : "failed" };
                    if (attempts.WrittenFile != null)
                    {
                        row["fileWritten"] = true;
                        row["filePath"] = attempts.WrittenFile;
                        reportRows = true;
                    }
                    string fileNote = "";
                    if (target.File is string path)
                    {
                        row["filePath"] = path;
                        fileNote = " | file=" + path;
                    }
                    string note = RefreshNote(row, target.RefreshMessage);
                    rows.Add(row);
                    if (failure == null)
                    {
                        lines.Add(name + " | synchronized" + fileNote + note);
                    }
                    else
                    {
                        reacquireNext = true;
                        if (statusAfter == null) current = null;
                        failed++;
                        var failedRow = new HmiObject { ["name"] = name, ["statusAfter"] = statusAfter ?? "Unknown" };
                        failedRow["nativeMessage"] = failure;
                        if (row.TryGetValue("filePath", out var filePath)) failedRow["filePath"] = filePath;
                        string readbackNote = RefreshNote(failedRow, readbackMessage);
                        if (readbackMessage != null)
                        {
                            reportRows = true;
                            row["statusAfter"] = statusAfter;
                            if (target.RefreshMessage == null) row["refreshMessage"] = readbackMessage;
                            if (statusAfter == "Equal") selection.CountStoredEqual();
                        }
                        lines.Add(name + " | FAILED: " + failure + fileNote + note + (readbackMessage == target.RefreshMessage ? "" : readbackNote));
                        failures.Add(failedRow);
                        row["nativeMessage"] = failure;
                        stopped = attempts.InterruptedBatch;
                    }
                }

#if !OPENNESS_VCI_MODERN
                foreach (var proof in stored)
                {
                    proof.Finish(() => { current = null; return FindCurrent(proof.Path); }, mode, stopped);
                    ReportProof(proof);
                    stopped |= proof.Interrupted;
                }
#endif
                if (lookupFailure != null) return Interrupted(lookupFailure);
                string summary = string.Format(
                    selection.UnverifiedEqual == 0 ? "Workspace '{0}' ({1}): {2} synchronized, {3} failed, {4} already equal (skipped)."
                        : "Workspace '{0}' ({1}): {2} synchronized, {3} failed, {4} skipped with status Equal.",
                    wsName, mode, attempts.Synchronized, failed, selection.SkippedEqual);
                if (failed == 0 && selection.Complete && filter.Complete && !stopped)
                    summary += " The text files are updated — `git add -A && git commit` from that folder.";
                summary = selection.Summary(summary) + filterSummary + " Folder: " + wsRoot;
                var resultMeta = Evidence();
                summary += RecoveryAdvice(resultMeta);
                resultMeta["failures"] = failures;
                return new VersionControlResult { Message = summary, Items = lines, Meta = resultMeta };
            }
            catch (Exception ex) { return Interrupted(ex); }

            string RecoveryAdvice(HmiObject meta)
            {
                string advice = VersionControlResult.NotVerifiedSummary(unverified);
                if (advice.Length > 0) meta["notVerifiedAdvice"] = advice;
                return advice;
            }

            void AddFilter(HmiObject meta)
            {
                if (filter == null || filter.IsEmpty) return;
                meta["filter"] = new HmiObject(filter.Evidence());
                if (!filter.Complete) meta["dataComplete"] = false;
            }

            void AddNotAttempted(HmiObject meta)
            {
                if (notAttempted.Count == 0) return;
                meta["notAttempted"] = notAttempted.Count;
                meta["notAttemptedNames"] = notAttempted.ToArray();
            }

            void RecordNotAttempted(string name, string state)
            {
                notAttempted.Add(name);
                reportRows = true;
                lines.Add(name + " | not-attempted");
                rows.Add(new HmiObject { ["name"] = name, ["stateBefore"] = state, ["outcome"] = "not-attempted" });
            }

            VersionControlResult Interrupted(Exception ex)
            {
                var meta = attempts.Interrupted(ex);
                AddFilter(meta);
                AddNotAttempted(meta);
                if (unverified.Count > 0 && meta.TryGetValue("failed", out var previous) && previous is int count)
                    meta["failed"] = count + unverified.Count;
                selection.AddProbeEvidence(meta);
                if (reportRows)
                {
                    meta["items"] = rows;
                    if (failures.Count > 0) meta["failures"] = failures;
                }
                return new VersionControlResult
                {
                    Message = selection.Summary("SynchronizeVersionControlWorkspace failed: " + EngineeringFailureDetail.Diagnostic(ex))
                        + filterSummary + RecoveryAdvice(meta),
                    Items = lines,
                    Meta = meta,
                };
            }
        }

        private static string SafeRoot(Workspace ws)
        {
            try { return PortVci.Root(ws)?.FullName ?? "?"; } catch { /* swallow(probe-optional): An unreadable workspace root is represented by the existing question-mark placeholder. */ return "?"; }
        }
    }
}

#endif
