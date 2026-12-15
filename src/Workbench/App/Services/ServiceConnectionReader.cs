using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Logic.ModelContextProtocol;
using TiaOpenness.Core;

namespace TiaOpenness.Gui.Services;

/// <summary>
/// Reads who uses the service this window runs, from the host's registration and the call journal. Only reads, keeps nothing on disk and
/// knows no AI client. One read at a time, off the UI thread.
/// </summary>
internal sealed class ServiceConnectionReader : IDisposable
{
    // A poll reads a bounded part of each journal file; this many reach the end of far larger files than the host keeps.
    private const int JournalPolls = 64;
    private readonly object _sync = new();
    private (int Pid, long StartTicks) _host;
    private IReadOnlyList<ServiceConnection> _known = [];
    private CallJournalReader? _journal;
    private volatile bool _disposed;

    /// <summary>The session snapshots of exactly this host process.</summary>
    internal Func<(int Pid, long StartTicks), IReadOnlyList<JsonObject>> Sessions { get; init; } = host =>
        new HostLifecycleService(DataLocations.Current.WorkbenchDataDirectory, ViewModels.MainViewModel.AppVersion).SessionSnapshots(host);
    /// <summary>The journal directory; null is the installed one.</summary>
    internal string? JournalDirectory { get; init; }

    /// <summary>The last read could not see every call, so an earlier one may be missing.</summary>
    internal bool Incomplete { get; private set; }

    internal IReadOnlyList<ServiceConnection> Read((int Pid, long StartTicks) host)
    {
        lock (_sync)
        {
            if (_disposed) return [];
            // Another service process starts without connections.
            if (_host != host) { _host = host; _known = []; Incomplete = false; }
            var sessions = Sessions(host).Select(ServiceSession.FromSnapshot).ToArray();
            return _known = ServiceConnections.Evaluate(sessions, sessions.Length == 0 ? [] : ReadCalls(),
                ReadsTia, _known);
        }
    }

    /// <summary>
    /// A READ tool whose success shows that the AI client reached TIA Portal, from the metadata the host uses: the READ operation, a call
    /// that may use Openness, above the session and guide layer, and run by the TIA worker or its adapters instead of the host alone.
    /// A tool the execution table does not list proves nothing.
    /// </summary>
    internal static bool ReadsTia(string tool) => ToolMetadata.Find(tool) is { Operation: "READ", Layer: not "L0" }
        && ToolTaxonomy.MayCallOpenness(tool) && ToolExecution.Table.TryGetValue(tool, out var runsIn) && runsIn != "host";

    // One reader for the whole run: each poll continues where the last one stopped, so a refresh reads only new lines.
    private IReadOnlyList<JournalCall> ReadCalls()
    {
        _journal ??= new CallJournalReader(JournalDirectory, live: false, initialRead: false);
        int polls = 0;
        do _journal.PollChangedFiles(); while (_journal.Behind && ++polls < JournalPolls);
        Incomplete = _journal.Behind || _journal.Calls.Count >= CallJournalReader.MaximumCalls;
        return _journal.Calls;
    }

    // The journal reader holds no open file between polls, so closing the window never waits for a read that is under way.
    public void Dispose() => _disposed = true;
}
