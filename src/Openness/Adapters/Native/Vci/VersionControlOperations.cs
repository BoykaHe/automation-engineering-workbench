using System;
using TiaMcp.Adapters.Contracts;
#if OPENNESS_VCI
using TiaMcp.Adapters.Native.Vci;
#endif

namespace TiaMcp.Adapters;

public sealed partial class VersionControlOperations
{
#if OPENNESS_VCI
    private VersionControlAdapter? versionControl;
    private VersionControlAdapter VersionControl => versionControl ??= new VersionControlAdapter(() => project);

#endif

    public VersionControlResult ExecuteVersionControl(VersionControlRequest request, bool dryRun = true)
    {
        Check();
        if (request.DryRun != dryRun)
            throw new ArgumentException("Conflicting VCI preview mode.");
#if OPENNESS_VCI
        var reply = request.Operation switch
        {
            "ListVersionControlWorkspaces" => VersionControl.GetVersionControlWorkspaces(),
            "GetVersionControlStatus" => VersionControl
                .GetVersionControlStatus(request.WorkspaceName, request.ChangedOnly, request.ObjectPaths, request.WorkspacePaths),
            "CreateVersionControlWorkspace" => VersionControl.CreateVersionControlWorkspace(request.WorkspaceName, request.FolderPath, dryRun),
            "ConnectProjectToWorkspace" => VersionControl
                .ConnectProjectToWorkspace(request.WorkspaceName, dryRun, request.DeviceFilter, request.MaxObjects, request.WalkTrace),
            "SynchronizeVersionControlWorkspace" => VersionControl
                .SyncVersionControlWorkspace(request.Direction, request.WorkspaceName, dryRun, request.ChangedOnly,
                    request.ObjectPaths, request.WorkspacePaths),
            _ => throw new ArgumentException("Unregistered VCI operation: " + request.Operation)
        };
        return VersionControlAdapter.WithWriteOutcome(request, reply);
#else
        throw new NotSupportedException("VersionControlInterface requires V16 or later.");
#endif
    }
}
