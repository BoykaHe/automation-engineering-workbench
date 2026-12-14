using System.Collections.Generic;
using TiaOpenness.Contracts.Models;

namespace TiaOpenness.Gui.Services;

/// <summary>
/// The Workbench reading of a ConnectProjectToWorkspace reply: the <see cref="MappingResult"/> counts plus what the MCP envelope
/// adds. Workbench-only, so the frozen Studio contract stays as it is.
/// </summary>
public sealed class VcMappingOutcome : MappingResult
{
    /// <summary>The reply's text lines: failures, refusals and unsupported objects.</summary>
    public List<string> Lines { get; } = new();

    /// <summary>The walk stopped early, the format evidence was cut short, or the host reported the result as partial.</summary>
    public bool Incomplete { get; set; }

    /// <summary>The error of an apply that failed after it wrote files or mappings; null when the call succeeded.</summary>
    public string? FailureMessage { get; set; }

    public int FilesWritten { get; set; }
    public int Unconfirmed { get; set; }
    public int MappedAfterFailure { get; set; }

    /// <summary>Files written before the failure, with their mapping state: present, absent or unknown.</summary>
    public List<(string File, string MappingState)> WrittenFiles { get; } = new();

    /// <summary>The apply failed, but it may have changed the workspace: the outcome has to be checked there.</summary>
    public bool ResultUnknown => FailureMessage != null;
}
