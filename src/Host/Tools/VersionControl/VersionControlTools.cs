using System;
using System.Collections.Generic;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Logic.V4.Domain;
using System.ComponentModel;
using ModelContextProtocol.Server;
using TiaMcp.ToolPipeline.Siemens.Services;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    [McpServerToolType]
    internal sealed class VersionControlTools
    {
        private readonly VersionControlPortService _versionControl;

        private const string ObjectPathsText = "objectPaths: limit the call to these objects of the project, at most 100. Each entry is an " +
            "object name or a path from the PLC, e.g. 'PLC_1/Program blocks/Motors' or 'FB_Motor*'. A folder includes everything below it, " +
            "* stands for any characters, case is ignored. " +
            "Objects outside the filter are not compared; the names and folders of every mapping are still read. " +
            "Entries of objectPaths and workspacePaths add up. Empty = all mapped objects.";
        private const string WorkspacePathsText = "workspacePaths: limit the call to these workspace files or folders, at most 100, " +
            "relative to the workspace folder, with the same rules as objectPaths, e.g. 'PLC_1_Program blocks_FB_Motor.xml'. " +
            "The file name of every mapping is still read. Empty = all mapped objects.";

        public VersionControlTools(VersionControlPortService versionControl) => _versionControl = versionControl;

        [McpServerTool(Name = "ListVersionControlWorkspaces"), Description(
            "[L1][VersionControl] List this project's version control (VCI) workspaces: name, folder on disk, " +
            "language, and how many objects are mapped. A workspace is the plain-text mirror of the project " +
            "that Git can actually diff and commit. Read-only. Workspace and mapping deletion, user-group creation and library-property configuration are " +
                "not exposed. Requires TIA V16+ and an open project. Current native policy; " +
                    "real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval."
                + " Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ListVersionControlWorkspacesV4()
            => LibraryToolContract.Run("ListVersionControlWorkspaces", false, true, () =>
            {
                return GetVersionControlWorkspaces();
            });

        internal ResponseStringList GetVersionControlWorkspaces()
        => _versionControl.GetVersionControlWorkspaces();

        [McpServerTool(Name = "CreateVersionControlWorkspace"), Description(
            "[L2][VersionControl] Create a VCI workspace pointing at a folder on disk — normally the working " +
            "tree of a Git repository, so every synchronized export lands where Git can commit it. " +
            "Creating the workspace does NOT map any objects into it — call ConnectProjectToWorkspace " +
            "afterwards to map supported objects in the project or a selected device. Workspace-language selection at creation is not exposed. " +
            "Requires TIA V16+ and an open project. Current native policy; real-machine verification status: see behaviorCapabilities; this does not change " +
                "Workbench write approval."
                + " Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval." +
            " Default dryRun=true returns a planHash for the normalized arguments and target identity; execution requires dryRun=false, expectedPlanHash " +
                "from this preview, and the exact bound expectedProjectFile. Existing approval and native checks remain.")]
        public CallToolResult CreateVersionControlWorkspaceV4(
            [Description("workspaceName: name shown in the TIA project tree, e.g. 'git'.")] string workspaceName,
            [Description("folderPath: existing folder the text files are written to, e.g. 'D:\\\\repos\\\\crane-plc'. Use your Git working " +
                "tree.")] string folderPath,
            [Description("dryRun: true (default) previews; false executes.")] bool dryRun = true,
            [Description("expectedPlanHash: planHash returned by this tool's dry-run preview; required when dryRun=false.")] string expectedPlanHash = "",
            [Description("expectedProjectFile: exact project file path returned by this tool's dry-run preview; required when " +
                "dryRun=false.")] string expectedProjectFile =
                "")
        {
            const string tool = "CreateVersionControlWorkspace";
            CallToolResult Run(bool preview) => LibraryToolContract.Run(tool, !preview, true,
                () => _versionControl.CreateVersionControlWorkspace(workspaceName, folderPath, preview));
            return McpServer.RunNativeWritePreview(tool, dryRun, new { workspaceName, folderPath },
                () => Run(true), () => Run(false), expectedPlanHash, expectedProjectFile);
        }

        [McpServerTool(Name = "GetVersionControlStatus"), Description(
            "[L1][VersionControl] Per-object status of a VCI workspace: which mapped objects differ between the " +
            "TIA project and the text files on disk. This is the input for a change log — it names exactly what " +
            "changed before you commit. Read-only, changes nothing. Hierarchical child status and InitializeStatus are not exposed. " +
            "Status values: Equal (TIA reports no difference), Unequal (project and file differ), WorkspaceFileMissing (never exported), Unknown. " +
            "Current native policy; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval."
                + " Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult GetVersionControlStatusV4(
            [Description("workspaceName: which workspace. Empty = the first one in the project.")] string workspaceName = "",
            [Description("changedOnly: default true lists differing, unknown and refused-refresh Equal rows. false lists every mapped object.")]
                bool changedOnly = true,
            [Description(ObjectPathsText)] string[]? objectPaths = null,
            [Description(WorkspacePathsText)] string[]? workspacePaths = null)
            => LibraryToolContract.Run("GetVersionControlStatus", false, true, () =>
            {
                return GetVersionControlStatus(workspaceName, changedOnly, objectPaths, workspacePaths);
            });

        internal ResponseStringList GetVersionControlStatus(
            string workspaceName = "",
            bool changedOnly = true,
            string[]? objectPaths = null,
            string[]? workspacePaths = null)
        => _versionControl.GetVersionControlStatus(workspaceName, changedOnly, objectPaths, workspacePaths);

        [McpServerTool(Name = "SynchronizeVersionControlWorkspace"), Description(
            "[L1][VersionControl] Synchronize a VCI workspace. ProjectToWorkspace exports project objects as text files. " +
            "This build refuses WorkspaceToProject, including previews; use TIA for reviewed file imports. " +
            "DEFAULTS TO dryRun=true: reports what would be exported. Status initialization and child status are not exposed. " +
            "Current native policy; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval."
                + " Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult SynchronizeVersionControlWorkspaceV4(
            [Description("direction: 'ProjectToWorkspace' exports; this build refuses 'WorkspaceToProject'.")] string direction = "ProjectToWorkspace",
            [Description("workspaceName: which workspace. Empty = the first one in the project.")] string workspaceName = "",
            [Description("dryRun: DEFAULT true — only reports what would change. Pass false to actually synchronize.")] bool dryRun = true,
            [Description("changedOnly: true selects known differences. False also attempts Unknown objects. " +
                "A refused refresh on Equal requires content verification in both modes.")] bool changedOnly =
                true,
            [Description(ObjectPathsText)] string[]? objectPaths = null,
            [Description(WorkspacePathsText)] string[]? workspacePaths = null)
            => LibraryToolContract.Run("SynchronizeVersionControlWorkspace", !dryRun, true, () =>
            {
                return SyncVersionControlWorkspace(direction, workspaceName, dryRun, changedOnly, objectPaths, workspacePaths);
            });

        internal ResponseStringList SyncVersionControlWorkspace(
            string direction = "ProjectToWorkspace",
            string workspaceName = "",
            bool dryRun = true,
            bool changedOnly = true,
            string[]? objectPaths = null,
            string[]? workspacePaths = null)
        => _versionControl.SyncVersionControlWorkspace(direction, workspaceName, dryRun, changedOnly, objectPaths, workspacePaths);

        [McpServerTool(Name = "ConnectProjectToWorkspace"), Description(
            "[L2][VersionControl] Map supported project objects to a VCI workspace without using the TIA UI. " +
            "V20/V21 use the project, regular devices, device items, device groups, PLC groups and the PLC, Classic HMI and Unified HMI " +
            "software containers only for traversal. " +
            "Existing whole-object mappings are preserved and their children are skipped. " +
            "V20/V21 query Workspace.GetSupportedFileFormats for mapping candidates, including unknown software types. " +
            "Check formatEvidence for unsupported objects and query failures. Check formatEvidenceTruncated for omitted entries. " +
            "V16-V19 map PLC blocks, types and tag tables. " +
            "V21 uses Workspace.ExportObject for new files. V20 exports missing XML of PLC blocks, types and tag tables with the object's " +
            "own Export, verifies it, calls ConnectObject and reads the mapping back; other V20 files use Workspace.ExportObject. " +
            "V20/V21 reuse verified existing XML through ConnectObject. V16-V19 use WorkspaceMapping.Create. " +
            "An existing workspace file must match the object's official export. V18+ previews name conflicting files and duplicate mappings. " +
            "Devices of Project.UngroupedDevicesGroup are walked under the fixed workspace folder 'UngroupedDevices' (the group's own " +
            "name is localized); a root-level device or device group that already uses that folder name is refused before anything is " +
            "mapped, and an ungrouped device that VCI refuses is reported as a failure. " +
            "The default dryRun=true previews mapping. V16/V17 count existing XML in willCompare and compare it on apply. " +
            "Apply evidence counts successful existing-file mappings in reused and workspace exports in exportsIssued. " +
            "filesWritten counts written files; writtenFilesAfterFailure lists files written without a confirmed mapping. " +
            "On OUTCOME_UNKNOWN, stop and inspect files and mappings without retrying. " +
            "Only after a successful apply call SynchronizeVersionControlWorkspace(ProjectToWorkspace, dryRun=false), then git commit. " +
            "Current native policy; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval."
                + " Native behaviorPolicy=current; real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.")]
        public CallToolResult ConnectProjectToWorkspaceV4(
            [Description("workspaceName: which workspace to map into. Empty = the first one in the project.")] string workspaceName = "",
            [Description("dryRun: DEFAULT true - reports what would be mapped and changes nothing. Pass false to actually map.")] bool dryRun = true,
            [Description("deviceFilter: map only this device (exact name, e.g. 'PLC_1'). Empty = the whole project.")] string deviceFilter = "",
            [Description("maxObjects: safety cap on how many tree nodes are visited. Default 3000.")] int maxObjects = 3000,
            [Description("walkTrace: write one stderr line per visited node. Diagnostic only.")] bool walkTrace = false)
            => LibraryToolContract.Run("ConnectProjectToWorkspace", !dryRun, true, () =>
            {
                return ConnectProjectToWorkspace(workspaceName, dryRun, deviceFilter, maxObjects, walkTrace);
            });

        internal ResponseStringList ConnectProjectToWorkspace(
            string workspaceName = "",
            bool dryRun = true,
            string deviceFilter = "",
            int maxObjects = 3000,
            bool walkTrace = false)
        => _versionControl.ConnectProjectToWorkspace(workspaceName, dryRun, deviceFilter, maxObjects, walkTrace);
    }
}
