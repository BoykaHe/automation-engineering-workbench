using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TiaOpenness.Core;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>One stage of a connection with what confirmed or refuted it.</summary>
public sealed record ServiceStageCell(string Name, string Status, FeatureTone Tone, string Evidence)
{
    public string AccessibleName => Name + " · " + Status;
}

/// <summary>One AI client session. The name is the client's own; Times says what it did and when, in local time.</summary>
public sealed record ServiceConnectionRow(string Client, string Times)
{
    public string AccessibleName => Client + " · " + Loc.Current["Config.UnverifiedName"] + " · " + Times;
}

/// <summary>
/// Whether AI clients reach the service this window runs: the service answers, a session exists, the tools were listed and a first read
/// from TIA
/// Portal succeeded. Live values from that service only; nothing is stored.
/// </summary>
public sealed class ServiceConnectionsViewModel : ObservableObject
{
    private bool? _answers;
    private string _answer = "";
    private IReadOnlyList<ServiceConnection> _connections = [];
    // How long a new process may stay silent before that is worth a warning. A cold start of the host takes a few seconds.
    internal static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(20);
    // How long the page waits without advice. Entering the address and restarting a client takes less.
    internal static readonly TimeSpan WaitGrace = TimeSpan.FromMinutes(1);
    private DateTimeOffset _started;
    private DateTimeOffset? _waitingSince;
    // A client that was closed without ending its session leaves the session in the host. After this long the line says when it was last
    // heard of instead of calling it connected.
    internal static readonly TimeSpan SilentAfter = TimeSpan.FromMinutes(10);
    private bool _answered, _incomplete;
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>This window runs a service; without one there is nothing to show.</summary>
    public bool Running { get; private set; }
    /// <summary>The running service answered the last time it was asked.</summary>
    public bool Answers => Running && _answers == true;
    public IReadOnlyList<ServiceStageCell> Stages { get; private set; } = [];
    public IReadOnlyList<ServiceConnectionRow> Rows { get; private set; } = [];
    public string NextStep { get; private set; } = "";
    /// <summary>The diagnosis shows the next step unless it already stands below the status line.</summary>
    public bool HasNextStep => NextStep.Length > 0 && Advice != NextStep;
    /// <summary>One line for all four stages: waiting, connected, read from TIA Portal, or what failed.</summary>
    public string StatusText { get; private set; } = "";
    public FeatureTone StatusTone { get; private set; }
    /// <summary>What to do, only after something failed or while nothing has connected for <see cref="WaitGrace"/>.</summary>
    public string Advice { get; private set; } = "";
    /// <summary>The service answers, and no client has connected for <see cref="WaitGrace"/>.</summary>
    public bool WaitedLong { get; private set; }
    public bool HasAdvice => Advice.Length > 0;
    /// <summary>The four stages as text, for the description of the status line.</summary>
    public string StageSummary => string.Join("; ", Stages.Select(stage => stage.AccessibleName));
    /// <summary>No read was found, and not every call could be looked at.</summary>
    public bool ReadMayBeMissing { get; private set; }
    /// <summary>All four stages are confirmed.</summary>
    public bool Complete => Stages.Count > 0 && Stages.All(stage => stage.Tone == FeatureTone.Success);

    /// <summary>A service process started; nothing is known about it yet.</summary>
    internal void Start()
    {
        Running = true; _answers = null; _answer = ""; _connections = []; _started = Now(); _answered = false; _waitingSince = null;
        Refresh();
    }
    internal void Stop() { if (!Running) return; Running = false; _answers = null; _answer = ""; _connections = []; Refresh(); }
    internal void Show(bool answers, string answer, IReadOnlyList<ServiceConnection> connections, bool incomplete = false)
    {
        _incomplete = incomplete;
        Running = true; _answer = answer; _connections = connections; _answered |= answers;
        // Still starting: silence says nothing yet.
        _answers = answers ? true : !_answered && Now() - _started < StartGrace ? null : false;
        _waitingSince = _answers == true && connections.Count == 0 ? _waitingSince ?? Now() : null;
        Refresh();
    }

    /// <summary>Builds the texts in the current language.</summary>
    internal void Refresh()
    {
        // Only a session that is in use says how things stand now. One that its client left behind, for a new session or for good, does not.
        var live = _connections.Where(c => !Silent(c)
            && !(c.Client.Length > 0 && _connections.Any(next => next.Client == c.Client && next.ConnectedUtc > c.LastActivityUtc))).ToArray();
        bool connected = _connections.Count > 0, listed = _connections.Any(c => c.ToolsListedUtc != null), read = _connections.Any(c => c.FirstRead != null);
        ReadMayBeMissing = Running && connected && !read && _incomplete;
        // A failure that is there counts more than an earlier success.
        var failures = live.Where(c => c.Failing).Select(c => c.LatestRead!).OrderBy(call => call.Time).ToArray();
        bool failed = failures.Length > 0;
        ServiceStageCell[] stages = !Running ? [] : [
            _answers == null ? new(Loc.Current["Config.StageService"], Loc.Current["Config.StageStarting"], FeatureTone.Accent, "")
                : Cell(Loc.Current["Config.StageService"], _answers == true, _answers == false, _answer),
            Cell(Loc.Current["Config.StageSession"], connected, false, ""), Cell(Loc.Current["Config.StageTools"], listed, false, ""),
            Cell(Loc.Current["Config.StageReadTia"], read, !read && failed, ReadEvidence(read))];
        var rows = _connections.Select(Row).ToArray();
        // The same list instances stop the page from being rebuilt and read out again every few seconds.
        if (!stages.SequenceEqual(Stages)) Stages = stages;
        if (!rows.SequenceEqual(Rows)) Rows = rows;
        NextStep = !Running ? "" : _answers == null ? Loc.Current["Config.ServiceStarting"] : _answers == false ? Loc.Current["Config.ServiceSilent"]
            : read && !failed ? ""
            : !connected ? Loc.Current["Config.ConnectClient"] : !listed ? Loc.Current["Config.ListTools"]
            : Loc.Current[failed ? "Config.CheckFailedRead" : "Config.ReadSomething"];
        (StatusText, StatusTone) = Status(live, failures);
        WaitedLong = Running && _waitingSince is { } since && Now() - since >= WaitGrace;
        Advice = _answers == false || failed || WaitedLong ? NextStep : ReadMayBeMissing ? Loc.Current["Config.CallsIncomplete"] : "";
        Raise(string.Empty);
    }

    private bool Silent(ServiceConnection connection) => Now() - connection.LastActivityUtc >= SilentAfter;

    private (string Text, FeatureTone Tone) Status(ServiceConnection[] live, JournalCall[] failures)
    {
        if (!Running) return ("", FeatureTone.Unchecked);
        if (_answers == null) return (Loc.Current["Config.ServiceStarting"], FeatureTone.Accent);
        if (_answers == false) return (Loc.Current["Config.StatusSilent"], FeatureTone.Warning);
        if (_connections.Count == 0) return (Loc.Current["Config.StatusWaiting"], FeatureTone.Unchecked);
        if (live.Length == 0 && _connections.MaxBy(c => c.LastActivityUtc) is { LastActivityUtc: { } last } silent)
            return (Loc.Current.T("Config.StatusSilentClient", ClientName(silent.Client), last.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)),
                FeatureTone.Unchecked);
        bool read = live.Any(c => c.FirstRead != null);
        if (live.Length > 1)
            return failures.Length > 0 ? (Loc.Current.T("Config.StatusManyFailed", live.Length, failures.Length), FeatureTone.Warning)
                : (Loc.Current.T(read ? "Config.StatusManyRead" : "Config.StatusConnectedMany", live.Length), FeatureTone.Success);
        if (failures is [var call])
            return (Loc.Current.T("Config.StatusReadFailed", call.Tool, call.ErrorCode.Length > 0 ? call.ErrorCode : call.Outcome), FeatureTone.Warning);
        return (read ? Loc.Current["Config.StatusRead"] : Loc.Current.T("Config.StatusConnected", ClientName(live[0].Client)), FeatureTone.Success);
    }

    // The client chose this text, so it stays one short line inside the sentence that calls it unverified.
    private static string ClientName(string name)
    {
        string line = string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length == 0 ? Loc.Current["Config.UnnamedClient"] : line.Length > 40 ? line[..40] + "…" : line;
    }

    private string ReadEvidence(bool read)
    {
        var call = read ? _connections.Select(c => c.FirstRead).OfType<JournalCall>().OrderBy(c => c.Time).First()
            : _connections.Select(c => c.FailedRead).OfType<JournalCall>().OrderBy(c => c.Time).LastOrDefault();
        return call == null ? "" : Read(call);
    }

    private static ServiceStageCell Cell(string name, bool confirmed, bool failed, string evidence) => new(name,
        Loc.Current[confirmed ? "Config.StageConfirmed" : failed ? "Config.StageFailed" : "Config.StageUnconfirmed"],
        confirmed ? FeatureTone.Success : failed ? FeatureTone.Warning : FeatureTone.Unchecked, evidence);

    private static ServiceConnectionRow Row(ServiceConnection connection) => new(
        connection.Client.Length > 0 ? connection.Client : Loc.Current["Config.UnnamedClient"],
        string.Join(" · ", new[] {
            connection.ConnectedUtc is { } connected ? Loc.Current.T("Config.ConnectedAt", Time(connected)) : "",
            connection.ToolsListedUtc is { } listed ? Loc.Current.T("Config.ToolsListedAt", Time(listed)) : "",
            (connection.FirstRead ?? connection.FailedRead) is { } call ? Read(call) : "",
            connection is { FirstRead: not null, LatestRead: { Outcome: not "succeeded" } latest } ? Read(latest) : "" }.Where(text => text.Length > 0)));

    private static string Read(JournalCall call) => call.Outcome == "succeeded" ? Loc.Current.T("Config.FirstReadAt", Time(call.Time), call.Tool)
        : Loc.Current.T("Config.FailedReadAt", Time(call.Time), call.Tool, call.ErrorCode.Length > 0 ? call.ErrorCode : call.Outcome);
    private static string Time(DateTimeOffset utc) => utc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}
