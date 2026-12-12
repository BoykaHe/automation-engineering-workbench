using System;
using TiaOpenness.Contracts.Rpc;

namespace TiaOpenness.Gui.Services;

/// <summary>Raised for every progress notification a project client reports mid-call.</summary>
public class ProgressEventArgs : EventArgs
{
    public required ProgressPayload Progress { get; init; }
}

/// <summary>Raised for every diagnostic line a project client writes to the activity log.</summary>
public class ProjectLogEventArgs : EventArgs
{
    public required string Line { get; init; }
}
