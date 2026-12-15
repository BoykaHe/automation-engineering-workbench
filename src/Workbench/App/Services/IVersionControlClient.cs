using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TiaOpenness.Contracts.Models;

namespace TiaOpenness.Gui.Services;

public interface IVersionControlClient : IDisposable
{
    public bool CanRead { get; }
    public bool CanWrite { get; }
    /// <inheritdoc cref="IProjectClient.TrackProject"/>
    public Action TrackProject() => static () => { };
    public Task<bool> VcSupportedAsync();
    public Task<List<WorkspaceInfo>> VcListWorkspacesAsync();
    public Task<WorkspaceInfo> VcCreateWorkspaceAsync(string name, string folderPath);
    public Task<VcMappingOutcome> VcMapProjectAsync(string? workspaceName, string? deviceId, bool dryRun);
    public Task<WorkspaceStatusReport> VcStatusAsync(string? workspaceName, bool changedOnly);
    /// <param name="fileFormat">The VCI file format from the status row; it picks the file when several share the stem.</param>
    public Task<WorkspaceDiff> VcDiffAsync(string? workspaceName, string? file, string? fileFormat = null);
    public Task<SyncResult> VcSyncAsync(string? workspaceName, SyncDirection direction, bool dryRun);
}
