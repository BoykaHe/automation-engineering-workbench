using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Threading;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>The Collaboration page: the AI calls table, the call-detail drawer and the approvals drawer (queue and history).</summary>
public sealed class CollaborationViewModel : FeaturePageViewModel
{
    private readonly DispatcherTimer _timer;
    private IReadOnlyList<CallRecord> _previousCalls;
    internal event Action<CallRecord>? CallCompleted;
    private IReadOnlyList<CallRecord>? _pausedCalls;
    private bool _writeOnly, _failOnly, _releaseOnly, _humanOnly, _aiOnly;
    private CallResult? _resultFilter;
    private string _search = "";
    private string? _selectedCall;
    private string _historySearch = "";
    private readonly ObservableCollection<ApprovalRow> _requests = [];
    private readonly ObservableCollection<ApprovalRow> _visibleRequests = [];
    private ApprovalRow? _selectedRequest, _lastDecision;
    private bool _handledRequests, _historyDetailOpen;
    private readonly ObservableCollection<CallRow> _calls = [];
    private readonly Dictionary<string, CallRow> _callCache = new(StringComparer.Ordinal);
    private int _snapshotCount;
    private (int Pending, int Failed, long? AverageMs) _callStats;
    private bool _allCalls = true;

    internal CollaborationViewModel(FeaturePageHost host) : base(host)
    {
        _previousCalls = host.Journal.Calls;
        _timer = new DispatcherTimer(DispatcherPriority.Background, host.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
    }

    public IApprovalService Approvals => Host.Approvals;
    public ICallJournalService Journal => Host.Journal;

    public bool OnApprovalsPage => Host.DrawerVisible;
    public bool OnCallsPage => Host.CallsVisible;
    public string ApprovalsTabLabel => Loc.Current.T("Agent.ApprovalsCount", Approvals.PendingCount);
    public string CallsTabLabel => Loc.Current.T("Agent.CallsCount", _snapshotCount);

    public bool WriteOnly { get => _writeOnly; set { if (Set(ref _writeOnly, value)) RefreshCalls(); } }
    public CallResult? ResultFilter
    {
        get => _resultFilter;
        set => SetCallResultFilter(value, false);
    }
    public bool FailOnly
    {
        get => _failOnly;
        set { if (value != _failOnly) SetCallResultFilter(null, value); }
    }
    private void SetCallResultFilter(CallResult? result, bool failOnly)
    {
        if (_resultFilter == result && _failOnly == failOnly) return;
        _resultFilter = result;
        _failOnly = failOnly;
        RefreshCalls();
        Notify(nameof(ResultFilter), nameof(FailOnly), nameof(CallFilterLabel));
    }
    public bool ReleaseOnly
    {
        get => _releaseOnly;
        set
        {
            if (!Set(ref _releaseOnly, value)) return;
            RefreshCalls();
            Notify(nameof(ReleaseChoice), nameof(CallFilterLabel));
        }
    }
    /// <summary>The release select: 0 shows every release, 1 only <see cref="Release"/> (the <see cref="ReleaseOnly"/> filter).</summary>
    public int ReleaseChoice { get => ReleaseOnly ? 1 : 0; set => ReleaseOnly = value == 1; }
    /// <summary>True while none of the write, result and actor filters is set; the first segment of the filter bar.</summary>
    public bool AllCalls => _allCalls;
    public string CallFilterLabel
    {
        get
        {
            int count = (HumanOnly || AiOnly ? 1 : 0) + (ReleaseOnly ? 1 : 0) + (ResultFilter.HasValue ? 1 : 0);
            return count == 0 ? Loc.Current["Calls.Filters"] : Loc.Current.T("Calls.ActiveFilters", count);
        }
    }
    public void ClearCallFilters() { ResultFilter = null; WriteOnly = HumanOnly = AiOnly = false; Raise(nameof(AllCalls)); }
    public bool HumanOnly
    {
        get => _humanOnly;
        set
        {
            if (!Set(ref _humanOnly, value)) return;
            if (value) AiOnly = false;
            RefreshCalls();
            Raise(nameof(CallFilterLabel));
        }
    }
    public bool AiOnly
    {
        get => _aiOnly;
        set
        {
            if (!Set(ref _aiOnly, value)) return;
            if (value) HumanOnly = false;
            RefreshCalls();
            Raise(nameof(CallFilterLabel));
        }
    }
    public string Search { get => _search; set { if (Set(ref _search, value)) RefreshCalls(); } }
    /// <summary>The selected release; the calls filter and the Check page's environment snapshot both follow it.</summary>
    public string Release
    {
        get => Host.Release;
        set
        {
            if (Equals(Host.Release, value)) return;
            Host.Release = value;
            Raise();
            RefreshCalls();
            Raise(nameof(ReleaseFilter));
            Host.ReleaseChanged();
        }
    }
    public string ReleaseFilter => Loc.Current.T("Calls.ReleaseOnly", TiaMcp.Versioning.TiaVersionCatalog.Get(Release).Label(Loc.Current.IsChinese));
    public bool FollowLatest => _pausedCalls == null;
    public string FollowLabel => Loc.Current[FollowLatest ? "Calls.Follow" : "Calls.Paused"];
    public IReadOnlyList<CallRow> Calls => _calls;
    public bool CallsEmpty => _calls.Count == 0;
    public string CallsCount => Loc.Current.T("Calls.Count", _snapshotCount, Approvals.PendingCount);
    public bool JournalEmpty => _snapshotCount == 0;
    public string CallEmptyDescription => Loc.Current[JournalEmpty ? "Calls.EmptyHelp" : "Calls.FilterHelp"];
    public string CallEmptyTitle => Loc.Current[_snapshotCount == 0 ? "Calls.EmptyTitle" : "Calls.NoMatches"];
    // Statistic cards over the same snapshot the count line uses: the journal plus pending approvals, before filters.
    public int WriteCount { get; private set; }
    public int HumanCount { get; private set; }
    public int AiCount { get; private set; }
    public int CallStatTotal => _snapshotCount;
    public int CallStatPending => _callStats.Pending;
    public int CallStatFailed => _callStats.Failed;
    public int SuccessCount { get; private set; }
    public int LimitedCount { get; private set; }
    public int PartialCount { get; private set; }
    public int FailedCount { get; private set; }
    public int UnknownCount { get; private set; }
    public string CallStatAverage => _callStats.AverageMs is { } ms ? ms.ToString("N0") : "—";
    public CallRow? SelectedCall => _selectedCall != null && _callCache.TryGetValue(_selectedCall, out var row) ? row : null;
    public string Transport => string.IsNullOrEmpty(Journal.Connection.Transport) ? "—" : Journal.Connection.Transport;
    public FeatureTone ApprovalPolicyTone => Approvals.Enabled ? FeatureTone.Success : FeatureTone.Warning;
    public string ApprovalPolicy => Approvals.Enabled ? Loc.Current["Agent.Manual"] : Loc.Current["Agent.Automatic"];
    public string ApprovalSetting => Approvals.Enabled ? Loc.Current.T("Calls.ApprovalOn", Approvals.TimeoutSeconds) : Loc.Current["Shell.ApprovalOff"];
    public IReadOnlyList<ApprovalRow> Requests => _requests;
    public IReadOnlyList<ApprovalRow> VisibleRequests => _visibleRequests;
    public ApprovalRow? SelectedRequest
    {
        get => _selectedRequest;
        set { ClearDecisionForSelection(value); Set(ref _selectedRequest, value); }
    }
    public string DecisionStatus => _lastDecision?.DecisionMessage ?? "";
    internal void ClearDecisionForSelection(ApprovalRow? row)
    {
        if (_lastDecision == null || row == null || ReferenceEquals(row, _lastDecision)) return;
        _lastDecision.SetDecision(null);
        _lastDecision = null;
        NotifyDecision();
    }
    private void NotifyDecision() => Notify(nameof(DecisionStatus), nameof(ShowPendingFeed), nameof(ShowApprovalDetail),
        nameof(ShowHistoryTable), nameof(ShowRequestEmpty), nameof(QueueRows));
    public string HistorySearch
    {
        get => _historySearch;
        set { if (Set(ref _historySearch, value)) FilterRequests(); }
    }
    public bool PendingPageSelected => OnApprovalsPage && PendingTab;
    public bool HistoryPageSelected => OnApprovalsPage && HandledRequests;
    public bool HandledRequests
    {
        get => _handledRequests;
        set
        {
            if (!Set(ref _handledRequests, value)) return;
            HistoryDetailOpen = false;
            Host.UpdateAuditActivity(value);
            FilterRequests();
        }
    }
    public bool HistoryDetailOpen
    {
        get => _historyDetailOpen;
        set
        {
            if (Set(ref _historyDetailOpen, value)) Notify(nameof(ShowApprovalDetail), nameof(ShowHistoryTable));
        }
    }
    public bool ShowApprovalDetail => ShowPendingFeed || HistoryDetailOpen;
    public bool ShowHistoryTable => HandledRequests;
    // Keep recent rows selectable while the operator is reviewing a local decision receipt.
    public IReadOnlyList<ApprovalRow> QueueRows => _lastDecision == null ? VisibleRequests : Requests;
    public string RequestsEmptyDescription => Loc.Current[HandledRequests ? "Approval.HistoryHelp" : "Shell.NoPendingDescription"];
    public bool PendingTab => !HandledRequests;
    public string QueueLabel => Loc.Current.T("Approval.Queue", Approvals.PendingCount);
    public string HistoryLabel => Loc.Current.T("Approval.History", Approvals.Requests.Count(r => r.State != ApprovalState.Pending));
    public bool ShowPendingFeed => PendingTab && (Approvals.PendingCount > 0 || DecisionStatus.Length > 0);
    public bool ShowRequestEmpty => RequestsEmpty;
    public string WaitingLabel => Loc.Current.T("Approval.Waiting", Approvals.PendingCount);
    public bool RequestsEmpty => VisibleRequests.Count == 0;
    public string RequestsEmptyTitle => Loc.Current[PendingTab ? "Approval.QueueEmpty"
        : HistorySearch.Trim().Length > 0 ? "Approval.HistoryNoMatches" : "Approval.NoHistory"];
    public string PendingCount => Loc.Current.T("Feature.Count", Approvals.PendingCount);
    public string PendingSummary => Approvals.Requests.FirstOrDefault(r => r.State == ApprovalState.Pending) is { } request
        ? Loc.Current.T("Calls.PendingSummary", ActorDisplay.Client(request.Actor), request.Operations.Count, Remaining(request)) : Loc
            .Current["Shell.NoPending"];
    public int Remaining(ApprovalRequest request) => Math.Clamp((int)Math.Ceiling((request.Deadline - Host.Now()).TotalSeconds), 0, request.TimeoutSeconds);
    public void ToggleFollow() {
        _pausedCalls = FollowLatest ? Journal.Calls.ToArray() : null; RefreshCalls(); Notify(nameof(FollowLatest), nameof(FollowLabel)); }
    public void OpenApprovals() => RequestDrawer("Approvals");
    public void OpenCall(CallRow row) { _selectedCall = row.Record.JournalKey; Raise(nameof(SelectedCall)); RequestDrawer("CallDetail"); }
    internal bool OpenCompletedCall(CallRecord call)
    {
        if (!_callCache.TryGetValue(call.JournalKey, out var row) || row.Record.Result != call.Result)
        {
            if (FollowLatest) return false;
            ToggleFollow();
            if (!_callCache.TryGetValue(call.JournalKey, out row) || row.Record.Result != call.Result) return false;
        }
        OpenCall(row);
        return true;
    }

    public void Decide(ApprovalRow row, bool approve, IReadOnlyDictionary<string, string>? values = null, bool remember = false) => RunFeedback(() =>
    {
        bool accepted = !approve ? Approvals.Deny(row.Request.Id) : values == null ? Approvals.Approve(row.Request.Id)
            : Approvals.Approve(row.Request.Id, values, remember);
        if (!accepted) return new(LocalizedText.Key("Approval.NoLongerPending"), ToastKind.Warning);
        return new(LocalizedText.Key(approve ? "Approval.ApprovedRequest" : "Approval.RejectedRequest", row.Request.Id));
    }, nameof(Decide), result =>
    {
        if (_lastDecision != row) _lastDecision?.SetDecision(null);
        _lastDecision = row;
        row.SetDecision(result);
        NotifyDecision();
    });

    /// <summary>The first part of a visibility change: page flags, the journal reader, the audit reader and the calls table.</summary>
    internal void ShowPages()
    {
        bool calls = Host.CallsVisible, detail = Host.DetailVisible, drawer = Host.DrawerVisible;
        Notify(nameof(OnApprovalsPage), nameof(OnCallsPage), nameof(PendingPageSelected), nameof(HistoryPageSelected));
        if (Journal is CallJournalService journal) journal.SetActive(calls || detail || drawer);
        Host.UpdateAuditActivity(HandledRequests);
        if (calls || detail) { RefreshCalls(); RefreshConnection(); }
        else if (drawer) RefreshAgentCount();
    }

    /// <summary>The last part of a visibility change: the approvals drawer and the countdown timer.</summary>
    internal void ShowRequests()
    {
        if (Host.DrawerVisible) RefreshRequests();
        UpdateTimer();
    }

    private void NotifyCompletedCalls()
    {
        var calls = Journal.Calls;
        if (ReferenceEquals(calls, _previousCalls)) return;
        var previous = _previousCalls.ToDictionary(c => c.JournalKey, c => c.Result, StringComparer.Ordinal);
        _previousCalls = calls;
        CallRecord? latest = null;
        foreach (var call in calls)
        {
            if (call.Actor != "mcp" || call.Result is CallResult.Pending or CallResult.Executing or CallResult.Approved) continue;
            if (previous.TryGetValue(call.JournalKey, out var old) ? old == call.Result : (call.Updated ?? call.Time) < Host.Opened) continue;
            if (latest == null || (call.Updated ?? call.Time) >= (latest.Updated ?? latest.Time)) latest = call;
        }
        if (latest != null) CallCompleted?.Invoke(latest);
    }

    internal override void Flush()
    {
        bool calls = Host.CallsVisible, detail = Host.DetailVisible, drawer = Host.DrawerVisible;
        if (Host.IsDirty(Approvals))
        {
            if (Host.Changed(Approvals, nameof(IApprovalService.Requests)))
            {
                if (drawer) RefreshRequests();
                if (calls || detail) RefreshCalls();
                else if (drawer) RefreshAgentCount();
                Notify(nameof(PendingSummary), nameof(HistoryLabel));
            }
            if (Host.Changed(Approvals, nameof(IApprovalService.PendingCount)))
                Notify(nameof(PendingCount), nameof(CallsCount), nameof(PendingSummary), nameof(WaitingLabel), nameof(ApprovalsTabLabel));
            if (Host.Changed(Approvals, nameof(IApprovalService.Enabled), nameof(IApprovalService.TimeoutSeconds)))
                Notify(nameof(ApprovalSetting), nameof(ApprovalPolicy), nameof(ApprovalPolicyTone));
            UpdateTimer();
        }
        if (Host.Changed(Journal, nameof(ICallJournalService.Calls))) NotifyCompletedCalls();
        if (Host.IsDirty(Journal) && (calls || detail))
        {
            if (Host.Changed(Journal, nameof(ICallJournalService.Calls))) RefreshCalls();
            if (Host.Changed(Journal, nameof(ICallJournalService.Connection))) RefreshConnection();
        }
        else if (drawer && Host.Changed(Journal, nameof(ICallJournalService.Calls))) RefreshAgentCount();
        if (Host.IsDirty(Host.Audit) && drawer && HandledRequests && Host.Changed(Host.Audit, nameof(IAuditLogService.Events)))
            foreach (var row in VisibleRequests) row.RefreshAuditLink();
    }

    internal override void OnLanguageChanged()
    {
        foreach (var row in _callCache.Values) row.RefreshLanguage();
        foreach (var row in _requests) row.RefreshLanguage();
        NotifyDecision();
        RefreshCalls();
        Notify(nameof(CallEmptyTitle), nameof(CallEmptyDescription));
        Notify(nameof(PendingSummary), nameof(ApprovalSetting), nameof(ApprovalPolicy),
            nameof(PendingCount), nameof(WaitingLabel), nameof(RequestsEmptyDescription), nameof(RequestsEmptyTitle), nameof(ApprovalsTabLabel),
            nameof(CallsTabLabel), nameof(QueueLabel), nameof(HistoryLabel), nameof(FollowLabel), nameof(ReleaseFilter), nameof(CallFilterLabel));
    }

    // The Approvals tab needs the count, but does not materialize the hidden Calls table.
    internal void RefreshAgentCount()
    {
        var pending = Approvals.Requests.Where(r => r.State == ApprovalState.Pending).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        SetSnapshotCount(pending.Count + (_pausedCalls ?? Journal.Calls).Count(c => !pending.Contains(c.RequestId)));
    }
    private void SetSnapshotCount(int count)
    {
        if (_snapshotCount == count) return;
        _snapshotCount = count;
        Notify(nameof(CallsCount), nameof(CallEmptyTitle), nameof(JournalEmpty), nameof(CallEmptyDescription), nameof(CallStatTotal), nameof(CallsTabLabel));
    }
    internal void RefreshCalls()
    {
        var pending = Approvals.Requests.Where(r => r.State == ApprovalState.Pending).ToArray();
        var ids = pending.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var records = (_pausedCalls ?? Journal.Calls).Where(c => !ids.Contains(c.RequestId)).Concat(pending.Select(r => new CallRecord(r.Id,
            r.Deadline.AddSeconds(-r.TimeoutSeconds), r.Host, r.Release,
            r.Operations.Count == 1 ? r.Operations[0].Tool : Loc.Current.T("Calls.PendingOperations", r.Operations.Count),
            true, CallResult.Pending, null, r.Project + " · " + r.Plc, r.ParametersJson,
            LocalizedText.Key("Calls.Pending"), "", LocalizedText.Empty, LocalizedText.Key("Approval.Pending"))
            { Actor = r.Actor })).ToArray();
        int previousCount = _calls.Count;
        var previousSelected = SelectedCall;
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            keep.Add(record.JournalKey);
            if (!_callCache.TryGetValue(record.JournalKey, out var row)) _callCache[record.JournalKey] = new CallRow(record);
            else row.Update(record);
        }
        foreach (string key in _callCache.Keys.Where(k => !keep.Contains(k)).ToArray()) _callCache.Remove(key);
        string search = Search.Trim();
        var next = records.Where(c => (!WriteOnly || c.IsWrite) && (FailOnly ? IsException(c.Result) : MatchesResult(ResultFilter, c.Result))
                && (!ReleaseOnly || c.Release == Release) && (!HumanOnly || c.Actor == "workbench")
                && (!AiOnly || c.Actor == "mcp")
                && (c.Tool.Contains(search, StringComparison.OrdinalIgnoreCase) || c.Target.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(c => c.Result == CallResult.Pending ? 0 : 1).ThenByDescending(c => c.Time).Select(c => _callCache[c.JournalKey]).ToArray();
        Sync(_calls, next);
        if ((previousCount == 0) != (_calls.Count == 0)) Raise(nameof(CallsEmpty));
        SetSnapshotCount(records.Length);
        WriteCount = records.Count(c => c.IsWrite);
        HumanCount = records.Count(c => c.Actor == "workbench");
        AiCount = records.Count(c => c.Actor == "mcp");
        SuccessCount = records.Count(c => MatchesResult(CallResult.Success, c.Result));
        LimitedCount = records.Count(c => c.Result == CallResult.LimitedSuccess);
        PartialCount = records.Count(c => c.Result == CallResult.Partial);
        FailedCount = records.Count(c => c.Result == CallResult.Failed);
        UnknownCount = records.Count(c => c.Result == CallResult.Unknown);
        Notify(nameof(WriteCount), nameof(HumanCount), nameof(AiCount), nameof(SuccessCount), nameof(LimitedCount),
            nameof(PartialCount), nameof(FailedCount), nameof(UnknownCount));
        var timed = records.Where(c => c.DurationMs != null).ToArray();
        var stats =
            (records.Count(c => c.Result == CallResult.Pending), records.Count(c => IsException(c.Result)),
            timed.Length == 0 ? (long?)null : (long)Math.Round(timed.Average(c => (double)c.DurationMs!.Value)));
        if (stats != _callStats) { _callStats = stats; Notify(nameof(CallStatPending), nameof(CallStatFailed), nameof(CallStatAverage)); }
        bool all = !(WriteOnly || FailOnly || ResultFilter.HasValue || HumanOnly || AiOnly);
        if (all != _allCalls) { _allCalls = all; Raise(nameof(AllCalls)); }
        if (!ReferenceEquals(previousSelected, SelectedCall)) Raise(nameof(SelectedCall));
    }
    private static bool IsException(CallResult result) => result is CallResult.Failed or CallResult.Partial or CallResult.Unknown;

    private static bool MatchesResult(CallResult? filter, CallResult result) =>
        filter == null || filter == result || filter == CallResult.Success && result == CallResult.LimitedSuccess;

    internal void RefreshRequests()
    {
        var previous = _requests.ToDictionary(r => r.Request.Id);
        var next = Approvals.Requests.OrderBy(r => r.State == ApprovalState.Pending ? 0 : 1).Select(r =>
        {
            if (previous.TryGetValue(r.Id, out var row)) { row.Update(r); return row; }
            return new ApprovalRow(r, this);
        }).ToArray();
        foreach (var group in next.GroupBy(row => row.Pending))
        {
            var first = group.First();
            foreach (var row in group) row.SetGroupHeader(ReferenceEquals(row, first), group.Count());
        }
        bool arrived = next.Any(row => row.Pending && !previous.ContainsKey(row.Request.Id));
        Sync(_requests, next); FilterRequests();
        if (arrived) Raise(nameof(Requests));
    }
    private void FilterRequests()
    {
        var selected = SelectedRequest;
        string query = HistorySearch.Trim();
        var rows = _requests.Where(r => r.Pending != HandledRequests);
        if (HandledRequests && query.Length > 0)
            rows = rows.Where(row => row.MatchesHistory(query));
        Sync(_visibleRequests, rows.ToArray());
        if (HistoryDetailOpen && (selected == null || !_visibleRequests.Contains(selected))) HistoryDetailOpen = false;
        // Advancing the queue is automatic. The result stays with the request the operator decided.
        var next = selected != null && _visibleRequests.Contains(selected) ? selected : _visibleRequests.FirstOrDefault();
        Set(ref _selectedRequest, next, nameof(SelectedRequest));
        Notify(nameof(RequestsEmpty), nameof(RequestsEmptyDescription), nameof(RequestsEmptyTitle),
            nameof(WaitingLabel), nameof(PendingTab), nameof(PendingPageSelected), nameof(HistoryPageSelected), nameof(QueueLabel),
            nameof(HistoryLabel), nameof(ShowPendingFeed), nameof(ShowApprovalDetail), nameof(ShowHistoryTable), nameof(ShowRequestEmpty), nameof(QueueRows));
    }
    internal void RefreshConnection() => Raise(nameof(Transport));
    internal void UpdateTimer()
    {
        if (Approvals.PendingCount > 0 && (Host.CallsVisible || Host.DrawerVisible)) _timer.Start(); else _timer.Stop();
    }
    internal void RefreshApprovalCountdowns()
    {
        Approvals.Refresh();
        if (Host.DrawerVisible) foreach (var row in _requests.Where(r => r.Pending)) row.RefreshCountdown();
        if (Host.CallsVisible) Raise(nameof(PendingSummary));
    }
    private void OnTick(object? sender, EventArgs e) => RefreshApprovalCountdowns();
    internal override void OnDisposed() { _timer.Stop(); _timer.Tick -= OnTick; }
}
