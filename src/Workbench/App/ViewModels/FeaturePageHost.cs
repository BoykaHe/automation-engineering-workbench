using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows.Threading;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>
/// The state the feature page view models share: the services, the dispatcher, which pages are visible, and one coalesced
/// refresh per dispatcher turn. Service changes are collected here and handed to the pages in registration order, so the
/// pages refresh in the same order as when they were one view model.
/// </summary>
internal sealed class FeaturePageHost : IDisposable
{
    private readonly INotifyPropertyChanged[] _sources;
    private readonly List<FeaturePageViewModel> _pages = [];
    private readonly Dictionary<INotifyPropertyChanged, HashSet<string>> _dirty = [];
    private bool _queued, _started;

    internal FeaturePageHost(IApprovalService approvals, ICallJournalService journal, IAuditLogService audit,
        IEnvironmentCheckService environment, IDiagnosticBundleService diagnostics, Func<DateTimeOffset>? now)
    {
        Approvals = approvals; Journal = journal; Audit = audit; Environment = environment; Diagnostics = diagnostics;
        Now = now ?? (() => DateTimeOffset.UtcNow);
        Opened = Now();
        _sources = [approvals, journal, audit, environment, diagnostics];
    }

    internal Dispatcher Dispatcher { get; } = Dispatcher.CurrentDispatcher;
    internal IApprovalService Approvals { get; }
    internal ICallJournalService Journal { get; }
    internal IAuditLogService Audit { get; }
    internal IEnvironmentCheckService Environment { get; }
    internal IDiagnosticBundleService Diagnostics { get; }
    internal Func<DateTimeOffset> Now { get; }
    internal DateTimeOffset Opened { get; }
    internal long RefreshCount { get; private set; }
    internal bool Disposed { get; private set; }
    internal bool CallsVisible { get; private set; } = true;
    internal bool AuditVisible { get; private set; } = true;
    internal bool DrawerVisible { get; private set; } = true;
    internal bool DetailVisible { get; private set; }
    internal string Release { get; set; } = TiaOpenness.Core.Environment.WorkbenchReleaseSelection.DefaultKey();
    internal Action<string> CopyText { get; set; } = System.Windows.Clipboard.SetText;
    /// <summary>Opens a web page in the default browser; only after a click.</summary>
    internal Action<string> OpenPage { get; set; } = address => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
    internal event EventHandler<string>? DrawerRequested;
    internal event EventHandler<FeatureFeedback>? Feedback;

    internal void Add(FeaturePageViewModel page) => _pages.Add(page);

    /// <summary>Subscribes to the services and the language once every page is registered.</summary>
    internal void Start()
    {
        if (_started) return;
        _started = true;
        foreach (var source in _sources) source.PropertyChanged += OnChanged;
        Loc.Current.LanguageChanged += OnLanguageChanged;
    }

    internal void SetVisibility(bool calls, bool audit, bool drawer, bool detail)
    {
        CallsVisible = calls; AuditVisible = audit; DrawerVisible = drawer; DetailVisible = detail;
    }

    /// <summary>The audit log reads in the background while the Audit page or the approval history shows it.</summary>
    internal void UpdateAuditActivity(bool handledRequests)
    {
        if (Audit is AuditLogService log) log.SetActive(AuditVisible || DrawerVisible && handledRequests);
    }

    internal void RequestDrawer(object sender, string drawer) => DrawerRequested?.Invoke(sender, drawer);
    internal void Publish(object sender, FeatureFeedback feedback) => Feedback?.Invoke(sender, feedback);
    internal void ReleaseChanged() { foreach (var page in _pages) page.OnReleaseChanged(); }

    /// <summary>True when the pending flush saw <paramref name="source"/> raise one of <paramref name="names"/> (or a reset).</summary>
    internal bool Changed(INotifyPropertyChanged source, params string[] names) => _dirty.TryGetValue(source, out var properties)
        && (properties.Contains("") || names.Any(properties.Contains));
    internal bool IsDirty(INotifyPropertyChanged source) => _dirty.ContainsKey(source);
    internal bool Raised(INotifyPropertyChanged source, string name) => _dirty.TryGetValue(source, out var names) && names.Contains(name);

    internal void Dispatch(Action action)
    {
        if (Disposed) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (!Disposed) action(); }));
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Dispatch(() =>
    {
        if (sender is INotifyPropertyChanged source)
        {
            if (!_dirty.TryGetValue(source, out var names)) _dirty[source] = names = [];
            names.Add(e.PropertyName ?? "");
        }
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Flush));
    });

    private void Flush()
    {
        _queued = false;
        if (Disposed) return;
        RefreshCount++;
        foreach (var page in _pages) page.Flush();
        _dirty.Clear();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatch(() =>
    {
        foreach (var page in _pages) page.OnLanguageChanged();
    });

    public void Dispose()
    {
        Disposed = true;
        for (int i = _pages.Count - 1; i >= 0; i--) _pages[i].OnDisposed();
        foreach (var source in _sources) source.PropertyChanged -= OnChanged;
        Loc.Current.LanguageChanged -= OnLanguageChanged;
    }
}
