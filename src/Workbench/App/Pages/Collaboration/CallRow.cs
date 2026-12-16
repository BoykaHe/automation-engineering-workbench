using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

public sealed class CallRow(CallRecord record) : ObservableObject
{
    private string? _parameters, _resultJson;
    public CallRecord Record { get; private set; } = record;
    internal void Update(CallRecord record)
    {
        if (Record == record) return;
        bool parameters = Record.ParametersJson != record.ParametersJson || Record.ParametersTruncated != record.ParametersTruncated;
        bool result = Record.ResultJson != record.ResultJson || Record.ResultTruncated != record.ResultTruncated;
        Record = record;
        if (parameters) { _parameters = null; Raise(nameof(Parameters)); }
        if (result) { _resultJson = null; Raise(nameof(ResultJson)); }
        foreach (string name in new[] { nameof(Record), nameof(Time), nameof(Host), nameof(Tool), nameof(Duration), nameof(Target), nameof(Pending),
            nameof(Actor), nameof(ReadWrite), nameof(WriteTone), nameof(Tone), nameof(Result), nameof(PreviewNote), nameof(Summary), nameof(Error),
                nameof(HasError), nameof(Approval) }) Raise(name);
    }
    internal void RefreshLanguage()
    {
        foreach (string name in new[] {
                nameof(Actor), nameof(Host), nameof(ReadWrite), nameof(Result), nameof(PreviewNote), nameof(Summary), nameof(Error), nameof(Approval) })
            Raise(name);
    }
    public string Time => Record.Time.ToLocalTime().ToString("HH:mm:ss");
    public string Actor => ActorDisplay.Name(Record.Actor);
    public string Host => (Record.Host == "engine-worker" ? Loc.Current["Calls.WorkerDispatched"] : Record.Host)
        + (Record.Release.Length == 0 ? "" : " · " + Record.Release);
    public string Tool => Record.Tool;
    public string ReadWrite => Loc.Current[Record.IsWrite ? "Calls.Write" : "Calls.Read"];
    public FeatureTone WriteTone => Record.IsWrite ? FeatureTone.Warning : FeatureTone.Muted;
    public bool Pending => Record.Result == CallResult.Pending;
    public FeatureTone Tone => Record.Result switch
    {
        CallResult.Success or CallResult.LimitedSuccess => FeatureTone.Success, CallResult.Failed or CallResult.Rejected => FeatureTone.Error,
        CallResult.Approved or CallResult.Executing => FeatureTone.Accent, CallResult.Returned => FeatureTone.Muted, _ => FeatureTone.Warning,
    };
    public string Result => Loc.Current[Record.Result switch
    {
        CallResult.Success => "Calls.Success", CallResult.LimitedSuccess => "Calls.LimitedSuccess",
        CallResult.Rejected => "Calls.Rejected", CallResult.Pending => "Calls.Pending",
        CallResult.Failed => "Approval.Failed", CallResult.Partial => "Approval.Partial", CallResult.Unknown => "Approval.Unknown",
        CallResult.Approved => "Approval.Approved", CallResult.Returned => "Calls.Returned", _ => "Approval.Executing",
    }];
    public string Duration => Record.DurationMs is { } ms ? ms.ToString("N0") + " ms" : "—";
    public string Target => Record.Target;
    public string Parameters => _parameters ??= Record.ParametersTruncated ? TiaMcp.Shared.CallJournalPayload.Bound(Record.ParametersJson) : FeatureJson
        .Redact(Record.ParametersJson);
    public string ResultJson => _resultJson ??= Record.ResultTruncated ? TiaMcp.Shared.CallJournalPayload.Bound(Record.ResultJson) : FeatureJson
        .Redact(Record.ResultJson);
    public string PreviewNote => Loc.Current[Record.ParametersTruncated || Record.ResultTruncated ? "Calls.PreviewTruncated" : "Calls.PreviewRedacted"];
    public string Summary => Record.Result == CallResult.Returned ? Loc.Current["Calls.ReturnedSummary"]
        : Record.Outcome.Length == 0 ? Record.Summary.Resolve() : Loc.Current.T("Calls.JournalSummary", Result,
        Loc.Current[Record.Execution switch
        {
            "not-started" => "Calls.Execution.NotStarted", "read-only" => "Calls.Execution.ReadOnly", "completed" => "Calls.Execution.Completed",
            "partial" => "Calls.Execution.Partial", _ => "Calls.Execution.Unknown"
        }], Loc.Current[Record.Completeness switch
        {
            "complete" => "Calls.Completeness.Complete", "partial" => "Calls.Completeness.Partial", "none" => "Calls.Completeness.None", _ =>
                "Calls.Completeness.Unknown"
        }]);
    public string Error => Record.ErrorCode + (ToolResultText.Error(Record.ErrorCode) is { Length: > 0 } localized
        ? "\n" + localized : Record.ErrorMessage.Resolve().Length > 0 ? "\n" + Record.ErrorMessage.Resolve() : "");
    public bool HasError => Error.Length > 0;
    public string Approval => Record.ApprovalRecord.Resolve();
}
