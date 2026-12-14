using System.Collections.Generic;
using TiaOpenness.Contracts.Models;

namespace TiaOpenness.Gui.Services;

/// <summary>
/// The Workbench reading of a SynchronizeVersionControlWorkspace reply: the <see cref="SyncResult"/> counts plus the text lines and
/// the unknown-outcome failure the MCP envelope carries. Workbench-only, so the frozen Studio contract stays as it is.
/// </summary>
public sealed class VcSyncOutcome : SyncResult
{
    /// <summary>The reply's text lines.</summary>
    public List<string> Lines { get; } = new();

    /// <summary>The error of an apply whose outcome the host could not establish; null otherwise.</summary>
    public string? FailureMessage { get; set; }

    /// <summary>The apply failed, but it may have changed the workspace or project: the outcome has to be checked there.</summary>
    public bool ResultUnknown => FailureMessage != null;
}
