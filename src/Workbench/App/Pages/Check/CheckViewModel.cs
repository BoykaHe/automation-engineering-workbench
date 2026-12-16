using System;
using System.Collections.Generic;
using System.Linq;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>The Check page: environment checks and the diagnostics bundle (also used by the Log page and Settings).</summary>
public sealed partial class CheckViewModel : FeaturePageViewModel
{
    private EnvironmentGroupRow[] _groups = [];
    private EnvironmentRow? _selectedEnvironment;

    internal CheckViewModel(FeaturePageHost host) : base(host) { Wizard = new SetupWizardViewModel(this); }

    /// <summary>The setup guide at the top of the page (WIZ-3).</summary>
    public SetupWizardViewModel Wizard { get; }

    public IEnvironmentCheckService Environment => Host.Environment;
    public IDiagnosticBundleService Diagnostics => Host.Diagnostics;

    public IReadOnlyList<EnvironmentGroupRow> EnvironmentGroups => _groups;
    public bool HasEnvironmentStats => _groups.Any(g => g.Group.Rows.Count > 0);
    public IReadOnlyList<EnvironmentGroupRow> EnvironmentStats => _groups.Where(g => g.Group.Rows.Count > 0).ToArray();
    public IReadOnlyList<EnvironmentRow> EnvironmentRows => _groups.SelectMany(g => g.Rows).ToArray();
    public IReadOnlyList<EnvironmentRow> FailedChecks => EnvironmentRows.Where(r => r.Warning).ToArray();
    public IReadOnlyList<EnvironmentRow> PendingChecks => EnvironmentRows.Where(r => !r.Warning && !r.Passed && !r.NotNeeded).ToArray();
    public IReadOnlyList<EnvironmentRow> NotNeededChecks => EnvironmentRows.Where(r => r.NotNeeded).ToArray();
    public bool HasNotNeededChecks => NotNeededChecks.Count > 0;
    public string NotNeededHeader => Loc.Current.T("Env.NotNeededCount", NotNeededChecks.Count);
    public string FailedHeader => Loc.Current.T("Env.AttentionCount", EnvironmentAttentionCount);
    public string PassedHeader => Loc.Current.T("Env.PassedCount", EnvironmentPassedCount);
    public string PendingHeader => Loc.Current.T("Env.PendingCount", EnvironmentPendingCount);
    public IReadOnlyList<EnvironmentRow> AttentionChecks => _groups.SelectMany(g => g.Rows)
        .Where(r => !r.NotNeeded && r.Check.Status != CheckStatus.Pass).ToArray();
    public IReadOnlyList<EnvironmentRow> PassedChecks => _groups.SelectMany(g => g.Rows).Where(r => r.Passed).ToArray();
    public EnvironmentRow? SelectedEnvironment { get => _selectedEnvironment; set { if (value != null) Set(ref _selectedEnvironment, value); } }
    /// <summary>Rebuilds the check groups from the service and keeps the selected check (or picks the first that needs action).</summary>
    internal void LoadEnvironment()
    {
        var notNeeded = Wizard.ChecksNotNeeded;
        var inHand = Wizard.ChecksInHand;
        _groups = Environment.Groups.Select(g => new EnvironmentGroupRow(g) { NotNeeded = notNeeded, InHand = inHand }).ToArray();
        RefreshEnvironmentSelection();
    }
    /// <summary>The setup guide's role changed: the same results, judged by what this computer needs.</summary>
    internal void OnRoleChanged()
    {
        LoadEnvironment();
        NotifyEnvironment();
    }
    private EnvironmentCheck[] NeededChecks()
    {
        var notNeeded = Wizard.ChecksNotNeeded;
        var inHand = Wizard.ChecksInHand;
        return Environment.Groups.SelectMany(g => g.Rows).Where(r => !notNeeded.Contains(r.Id)).Select(r => Waiting(r, inHand)).ToArray();
    }
    // A failed check that the one-button setup takes care of is open, not an alarm.
    internal static EnvironmentCheck Waiting(EnvironmentCheck check, IReadOnlyCollection<string> inHand)
        => inHand.Contains(check.Id) && check.Status is (CheckStatus.Warn or CheckStatus.Fail) ? check with { Status = CheckStatus.Unchecked } : check;
    private void NotifyEnvironment() => Notify(nameof(EnvironmentGroups), nameof(EnvironmentSummary), nameof(EnvironmentTone), nameof(EnvironmentNeedsAction),
        nameof(EnvironmentAttention), nameof(EnvironmentAttentionCount), nameof(EnvironmentCheckCount), nameof(EnvironmentPassedCount),
        nameof(EnvironmentPendingCount), nameof(LogTail));
    private void RefreshEnvironmentSelection()
    {
        string? id = _selectedEnvironment?.Check.Id;
        // The lists let go of the old row before they get new rows; a list that is given its row too early does not select it.
        _selectedEnvironment = null;
        Raise(nameof(SelectedEnvironment));
        Notify(nameof(EnvironmentSnapshot), nameof(LastEnvironmentCheck));
        Notify(nameof(FailedChecks), nameof(PendingChecks), nameof(FailedHeader), nameof(PassedHeader), nameof(PendingHeader),
            nameof(NotNeededChecks), nameof(HasNotNeededChecks), nameof(NotNeededHeader));
        Notify(nameof(HasEnvironmentStats), nameof(EnvironmentStats), nameof(EnvironmentRows), nameof(AttentionChecks), nameof(PassedChecks));
        _selectedEnvironment = _groups.SelectMany(g => g.Rows).FirstOrDefault(r => r.Check.Id == id)
            ?? AttentionChecks.FirstOrDefault(row => row.Warning) ?? AttentionChecks.FirstOrDefault() ?? PassedChecks.FirstOrDefault();
        Raise(nameof(SelectedEnvironment));
    }
    public int EnvironmentCheckCount => EnvironmentRows.Count(r => !r.NotNeeded);
    public int EnvironmentPassedCount => EnvironmentRows.Count(r => r.Passed);
    public int EnvironmentPendingCount => EnvironmentRows.Count(r => !r.NotNeeded
        && (r.InHand || r.Check.Status is CheckStatus.Unchecked or CheckStatus.Checking));
    public string EnvironmentSummary => EnvironmentTone == FeatureTone.Success
        ? Loc.Current.T("Env.AllPassedCount", EnvironmentPassedCount)
        : !EnvironmentNeedsAction && EnvironmentRows.Count(r => r.InHand) is > 0 and var open ? Loc.Current.T("Env.OneClickInHandCount", open)
        : CheckSummary(NeededChecks());
    public FeatureTone EnvironmentTone => EnvironmentNeedsAction ? FeatureTone.Error : CheckTone(NeededChecks());
    /// <summary>Shows the warning Alert above the groups while any check warns or fails.</summary>
    public bool EnvironmentNeedsAction => EnvironmentAttentionCount > 0;
    /// <summary>The menu badge: checks that warn or fail.</summary>
    public int EnvironmentAttentionCount => NeededChecks().Count(r => r.Status is CheckStatus.Warn or CheckStatus.Fail);
    /// <summary>The Alert description: each check that needs action with its result.</summary>
    public string EnvironmentAttention => string.Join(Loc.Current.IsChinese ? "；" : "; ", NeededChecks()
        .Where(r => r.Status is CheckStatus.Warn or CheckStatus.Fail).Select(r => r.Name.Resolve() + " · " + r.Result.Resolve()));
    public string LogTail => string.Join("\n", Environment.LogTail);
    public bool DiagnosticCanStart => !DiagnosticRunning;
    public bool DiagnosticIdle => Diagnostics.Progress.State == DiagnosticState.Idle;
    public bool DiagnosticRunning => Diagnostics.Progress.State == DiagnosticState.Running;
    public bool DiagnosticDone => Diagnostics.Progress.State == DiagnosticState.Done;
    public string DiagnosticLabel => Loc.Current[DiagnosticDone ? "Approval.Completed" : DiagnosticRunning ? "Env.Checking" : "Env.Unchecked"];
    public FeatureTone DiagnosticTone => DiagnosticDone ? FeatureTone.Success : DiagnosticRunning ? FeatureTone.Accent : FeatureTone.Muted;
    public string DiagnosticStep => Diagnostics.Progress.Step.Resolve();
    public int DiagnosticPercent => Math.Clamp(Diagnostics.Progress.Percent, 0, 100);
    public string DiagnosticPath => Diagnostics.Progress.Path;
    public void Export() =>
        Run(() =>
        {
            string message = Diagnostics.Export(Wizard.ChecksNotNeeded);
            return message.Length == 0 ? LocalizedText.Empty : LocalizedText.Key(message);
        }, "diagnostics", ToastKind.Info);
    internal static FeatureTone CheckTone(IReadOnlyList<EnvironmentCheck> rows) => rows.Any(r => r.Status == CheckStatus.Checking) ? FeatureTone.Accent
        : rows.Any(r => r.Status is CheckStatus.Warn or CheckStatus.Fail) ? FeatureTone.Warning
        : rows.Count == 0 || rows.Any(r => r.Status == CheckStatus.Unchecked) ? FeatureTone.Unchecked : FeatureTone.Success;
    internal static string CheckSummary(IReadOnlyList<EnvironmentCheck> rows) => CheckTone(rows) switch
    {
        FeatureTone.Accent => Loc.Current["Env.Checking"],
        FeatureTone.Warning => Loc.Current.T("Env.NeedsAction", rows.Count(r => r.Status is CheckStatus.Warn or CheckStatus.Fail)),
        FeatureTone.Success => Loc.Current["Env.AllPass"],
        _ => Loc.Current["Env.Unchecked"],
    };

    internal override void Flush()
    {
        if (Host.IsDirty(Environment))
        {
            LoadEnvironment();
            // The one-button setup checks several times and shows each result itself.
            if (Host.Raised(Environment, nameof(IEnvironmentCheckService.LogTail)) && !Wizard.OneClick.Running)
            {
                var checks = NeededChecks();
                var kind = checks.Any(row => row.Status == CheckStatus.Fail) ? ToastKind.Error
                    : checks.Any(row => row.Status != CheckStatus.Pass) ? ToastKind.Warning : ToastKind.Success;
                RaiseFeedback(new(LocalizedText.Literal(EnvironmentSummary), kind, "environment"));
            }
            NotifyEnvironment();
            Wizard.OnChecksChanged();
        }
        else if (Host.Changed(Host.Journal, nameof(ICallJournalService.Calls))) Wizard.RefreshEvidence();
        if (Host.Changed(Diagnostics, nameof(IDiagnosticBundleService.Progress)))
        {
            var result = Diagnostics.Progress;
            if (result.State == DiagnosticState.Done)
                RaiseFeedback(new(LocalizedText.Key("Toast.Exported", result.Path), ToastKind.Success, "diagnostics",
                    () => Run(Diagnostics.OpenFolder), LocalizedText.Key("Feature.OpenFolder")));
            else if (result.State == DiagnosticState.Idle && result.Step.Resolve().Length > 0)
                RaiseFeedback(new(result.Step, ToastKind.Error, "diagnostics"));
        }
        if (Host.IsDirty(Diagnostics)) Notify(nameof(DiagnosticCanStart), nameof(DiagnosticIdle), nameof(DiagnosticRunning),
            nameof(DiagnosticDone), nameof(DiagnosticLabel), nameof(DiagnosticTone), nameof(DiagnosticStep), nameof(DiagnosticPercent), nameof(DiagnosticPath));
    }

    internal override void OnLanguageChanged()
    {
        LoadEnvironment();
        Notify(nameof(EnvironmentGroups), nameof(EnvironmentSummary), nameof(EnvironmentTone), nameof(EnvironmentNeedsAction), nameof(EnvironmentAttention),
            nameof(EnvironmentAttentionCount));
        Wizard.OnLanguageChanged();
    }

    internal override void OnReleaseChanged() { Raise(nameof(EnvironmentSnapshot)); Wizard.RefreshAll(); }
    internal override void OnDisposed() => Wizard.Dispose();
}
