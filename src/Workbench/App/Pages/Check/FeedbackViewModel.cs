using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>A failed call to choose from; null is "not about a specific call".</summary>
internal sealed record FeedbackCall(ReportCall? Call)
{
    public string Label => Call is null ? Loc.Current["Feedback.CallNone"]
        : ProblemReport.Time(Call)[5..^3] + " · " + Call.Tool + " · " + ToolResultText.Outcome(Call.Outcome).Resolve();
}

/// <summary>The problem report of the Check page. It shares nothing itself: the user copies the text and submits the issue.</summary>
internal sealed class FeedbackViewModel : ObservableObject, IDisposable
{
    private readonly CheckViewModel _check;
    private readonly DiagnosticRedactor _redactor = new();
    private string _description = "", _note = "";
    private FeedbackCall _selected;
    private bool _exported;

    internal FeedbackViewModel(CheckViewModel check)
    {
        _check = check;
        Calls = [new(null), .. ProblemReport.Calls(check.Host.Journal.Calls).Select(call => new FeedbackCall(call))];
        _selected = Calls[0];
        check.PropertyChanged += OnCheckChanged;
    }

    public IReadOnlyList<FeedbackCall> Calls { get; }
    public FeedbackCall SelectedCall { get => _selected; set { if (value != null && Set(ref _selected, value)) Raise(nameof(Text)); } }
    public string Description { get => _description; set { if (Set(ref _description, value)) Raise(nameof(Text)); } }

    /// <summary>The checks have a result, are running, or never ran.</summary>
    internal ReportChecks Checks => _check.EnvironmentRows.Any(row => row.Check.Status == CheckStatus.Checking) ? ReportChecks.Running
        : _check.EnvironmentRows.All(row => row.Check.Status == CheckStatus.Unchecked) ? ReportChecks.NotRun : ReportChecks.Done;

    /// <summary>The whole text to share, as shown and as copied.</summary>
    public string Text => ProblemReport.Text(new(MainViewModel.AppVersion, RuntimeInformation.OSDescription,
        ProblemReport.Releases(_check.Environment.Findings, Checks), ProblemReport.Mode(_check.Host.Journal.Connection.Address),
        _check.EnvironmentRows.Where(row => row.Warning || row.InHand)
            .Select(row => new ReportFinding(row.Name, row.Check.Result.Resolve(), "")).ToArray(), [], Checks), Description, SelectedCall.Call, _redactor);

    internal string IssueAddress => ProblemReport.IssueAddress(MainViewModel.AppVersion,
        SelectedCall.Call is { ReleaseKey.Length: > 0 } call ? call.ReleaseKey : _check.Host.Release,
        SelectedCall.Call?.Tool ?? "", SelectedCall.Call?.ErrorCode ?? "");

    public bool CanExport => _check.DiagnosticCanStart;
    public bool Exported => _exported && _check.DiagnosticDone;
    /// <summary>The result of the last action; an export that goes on replaces it.</summary>
    public string Status => _note.Length > 0 || !_exported ? _note
        : Exported ? Loc.Current.T("Feedback.Saved", Path.GetFileName(_check.DiagnosticPath)) : _check.DiagnosticStep;

    internal void Copy() => Try(() => _check.CopyText(Text), LocalizedText.Key("Toast.Copied"));
    internal void OpenIssue() => Try(() => _check.Host.OpenPage(IssueAddress), LocalizedText.Key("Feedback.IssueOpened"));
    internal void Export() { _exported = true; _note = ""; _check.Export(); RaiseExport(); }
    internal void OpenFolder() => _check.Run(_check.Diagnostics.OpenFolder);

    private void Try(Action action, LocalizedText done)
    {
        try { action(); _note = done.Resolve(); }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or IOException) { _note = _redactor.Redact(ex.Message).Text; }
        RaiseExport();
    }

    private void OnCheckChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CheckViewModel.EnvironmentRows)) Raise(nameof(Text));
        else if (e.PropertyName == nameof(CheckViewModel.DiagnosticPath)) { _note = ""; RaiseExport(); }
    }

    private void RaiseExport() { Raise(nameof(Status)); Raise(nameof(Exported)); Raise(nameof(CanExport)); }
    public void Dispose() => _check.PropertyChanged -= OnCheckChanged;
}
