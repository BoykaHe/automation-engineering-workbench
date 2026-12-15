using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

public sealed class McpSessionPanel : ObservableObject, IDisposable
{
    private readonly IMcpSessionClient client;
    private readonly Func<string> release;
    private readonly WorkbenchActivity activity;
    private readonly Func<JsonObject?, Task> apply;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource lifetime = new();
    private JsonObject? pending, state;
    private int queued;
    private bool disposed;
    private OperatorSession? selected;
    public ObservableCollection<OperatorSession> Sessions { get; } = [];
    public OperatorSession? Selected
    {
        get => selected;
        set { if (!Set(ref selected, value)) return; ClearFailure(); Attach.RaiseCanExecuteChanged(); }
    }
    public bool Attached => client.SessionKey != null;
    public string? SessionKey => client.SessionKey;
    /// <summary>The joined session is the Workbench's own, not an AI client's.</summary>
    internal bool OwnsSession => client.OwnsSession;
    public string ClientStatus => state?["participants"]?["mcpClient"] is JsonValue name
        ? name + (client.Transport is { Length: > 0 } transport ? " (" + transport + ")" : "") + " " + Loc.Current["Session.Unverified"]
        : "";
    public string Participants => ((string?)state?["participants"]?["mcpClient"] ?? "MCP") + " · " + Loc.Current["Session.Unverified"]
        + " · Workbench: " + ((int?)state?["participants"]?["workbench"] ?? 0);
    public string Status => state == null || !Attached ? Loc.Current["Session.SelectHint"] :
        $"{state["worker"]?["state"]} · PID {state["worker"]?["pid"]} · generation {state["worker"]?["generation"]} · {state["binding"]?["projectFile"]}";
    public bool WorkerBusy => Attached && ((state?["running"] ?? state?["sessionState"]?["running"] ?? state?["lane"]) is JsonObject
        || string.Equals((string?)state?["worker"]?["state"], "busy", StringComparison.OrdinalIgnoreCase));
    public string Lane
    {
        get
        {
            if ((state?["running"] ?? state?["sessionState"]?["running"] ?? state?["lane"]) is not JsonObject lane) return "";
            string line = $"{lane["actor"] ?? state?["lane"]?["actor"]} · {lane["tool"]} · {lane["requestId"]} · {lane["sinceUtc"]}";
            if (lane["dialog"] is JsonObject dialog)
                line += " · " + string.Format(Loc.Current["Session.DialogReported"], dialog["utc"], dialog["caption"], dialog["text"]);
            if ((bool?)lane["window"]?["mainWindowDisabled"] == true && lane["window"]?["titles"] is JsonArray { Count: > 0 } titles)
                line += " · " + string.Join(" · ", titles.Select(title => (string?)title));
            return line;
        }
    }
    public int UnsettledCount => (state?["sessionState"]?["unsettled"] as JsonArray)?.Count ?? 0;
    public string Unsettled => string.Format(Loc.Current["Session.Unsettled"], UnsettledCount);
    public string Ended => state?["endedBy"] == null ? "" : $"endedBy: {state["endedBy"]} · {state["endReason"]}. "
        + ((string?)state?["worker"]?["state"] == "disconnected" ? Loc.Current["Session.ReconnectHint"] : "");
    public bool ApprovalEnabled => (bool?)state?["approvalEnabled"] != false;
    private (string Release, string Text) failure = ("", "");
    /// <summary>
    /// Why the last attach or create for the selected release failed, redacted for display. A later join, discovery, choice
    /// of session or detach clears it.
    /// </summary>
    public string Failure => failure.Release == release() ? failure.Text : "";
    private void ClearFailure()
    {
        if (failure.Text.Length == 0) return;
        failure = ("", "");
        Raise(nameof(Failure));
    }
    public AsyncCommand Refresh { get; }
    public AsyncCommand Attach { get; }
    public AsyncCommand Create { get; }
    public AsyncCommand Detach { get; }
    public System.Windows.Input.ICommand Cancel { get; }
    public McpSessionPanel(IMcpSessionClient client, Func<string> release, WorkbenchActivity activity, Func<JsonObject?, Task> apply)
    {
        this.client = client; this.release = release; this.activity = activity; this.apply = apply;
        state = client.State;
        Cancel = new AsyncCommand(() =>
        {
            client.CancelPending();
            return Task.CompletedTask;
        });
        Refresh = new(() => Guard(async () =>
        {
            string target = release();
            ClearFailure();
            Selected = null;
            Sessions.Clear();
            var discovered = await client.DiscoverAsync(target, lifetime.Token);
            if (release() != target) return;
            foreach (var session in discovered) Sessions.Add(session);
        }), () => !activity.Busy);
        Attach = new(() => Join(async () => { await client.AttachAsync(Selected!, lifetime.Token); await apply(client.State); }),
            () => !activity.Busy && Selected != null && Selected.Host.ReleaseKey == release());
        Create = new(() => Join(async () => { await client.CreateAsync(release(), lifetime.Token); await apply(client.State); }), () => !activity.Busy);
        Detach = new(() => Guard(async () => { await client.DetachAsync(); ClearFailure(); await apply(null); Raise(null); }), () => Attached);
        client.StateChanged += Changed; client.Detached += Detached;
        activity.PropertyChanged += ActivityChanged;
        Loc.Current.LanguageChanged += LanguageChanged;
    }
    private Task Guard(Func<Task> action) => activity.Guarded("Session.Working", action);
    // Keeps the reason a join failed for the session popover; the activity status that also shows it moves on with later work.
    private Task Join(Func<Task> join) => Guard(async () =>
    {
        string target = release();
        ClearFailure();
        try { await join(); Raise(null); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            failure = (target, new TiaOpenness.Core.Environment.DiagnosticRedactor().Redact(error.Message).Text);
            Raise(nameof(Failure));
            throw;
        }
    });
    private void Changed(object? sender, JsonObject snapshot)
    {
        Interlocked.Exchange(ref pending, snapshot);
        if (Interlocked.Exchange(ref queued, 1) != 0) return;
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Interlocked.Exchange(ref queued, 0);
            if (disposed) return;
            state = Interlocked.Exchange(ref pending, null);
            Raise(null); Detach.RaiseCanExecuteChanged();
            if (state != null) _ = apply(state);
        }));
    }
    private void Detached(object? sender, EventArgs args) => dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
    { if (!disposed && client.SessionKey == null) { Raise(null); Detach.RaiseCanExecuteChanged(); _ = apply(null); } }));
    private void LanguageChanged(object? sender, EventArgs args) => Raise(null);
    private void ActivityChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(WorkbenchActivity.Busy)) return;
        Refresh.RaiseCanExecuteChanged(); Attach.RaiseCanExecuteChanged(); Create.RaiseCanExecuteChanged();
    }
    // Creates a session of the Workbench's own ("Create own session"), which needs no AI client. Never replaces a joined session.
    // False when no session could be created; Failure then holds the reason.
    internal async Task<bool> CreateOwnSessionAsync()
    {
        if (Attached) return false;
        await Join(async () => { await client.CreateAsync(release(), lifetime.Token); await apply(client.State); });
        return Attached;
    }
    // Ends the session CreateOwnSessionAsync created and waits until its host has exited.
    internal async Task LeaveAsync() { await client.DetachAsync(); await apply(null); Raise(null); Detach.RaiseCanExecuteChanged(); }
    public void Dispose()
    {
        disposed = true; lifetime.Cancel(); client.StateChanged -= Changed; client.Detached -= Detached; activity.PropertyChanged -= ActivityChanged; Loc
            .Current.LanguageChanged -= LanguageChanged; lifetime.Dispose();
    }
}
