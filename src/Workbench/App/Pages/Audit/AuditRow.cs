using System;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

public sealed record AuditRow(AuditEvent Record, bool Selected) : ListRow
{
    public string PreviousHash { get; init; } = "—";
    public string RecordedLink => string.IsNullOrEmpty(Record.RecordedPreviousHash) ? PreviousHash : Record.RecordedPreviousHash;
    public bool HasMismatchedLink => PreviousHash != "—" && !string.IsNullOrEmpty(Record.RecordedPreviousHash) && Record.RecordedPreviousHash != PreviousHash;
    public string Hash => string.IsNullOrEmpty(Record.Hash) ? "—" : Record.Hash;
    public string ShortHash => Hash[..Math.Min(8, Hash.Length)];
    public DateTimeOffset LocalTime => Record.Time.ToLocalTime();
    public string Sequence => "#" + Record.Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal bool Matches(string query) => query.Length == 0 || Sequence.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Record.ToolObject.Contains(query, StringComparison.OrdinalIgnoreCase) || Record.Hash.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Type.Contains(query, StringComparison.CurrentCultureIgnoreCase) || Result.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Actor.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    public string Actor => ActorDisplay.Name(Record.Actor);
    public string Result => Record.Result switch
    {
        "succeeded" => Loc.Current["Calls.Success"], "rejected-before-operation" => Loc.Current["Calls.Rejected"],
        "failed" or "read-failed" => Loc.Current["Approval.Failed"], "partial" => Loc.Current["Approval.Partial"],
        "unknown" => Loc.Current["Approval.Unknown"], "enabled" => Loc.Current["Audit.Enabled"],
        "disabled" => Loc.Current["Audit.Disabled"], "invalid-record" => Loc.Current["Audit.InvalidRecord"], _ => Record.Result,
    };
    public string Time => Record.Time.ToLocalTime().ToString("HH:mm:ss");
    public string Type => Loc.Current[Record.Type switch
    {
        AuditEventType.Request => "Audit.Request", AuditEventType.Approve => "Audit.Approve", AuditEventType.Reject => "Audit.Reject",
        AuditEventType.Timeout => "Audit.Timeout", AuditEventType.Start => "Audit.Start", AuditEventType.End => "Audit.End", _ => "Audit.Toggle",
    }];
    public FeatureTone Tone => Record.Type switch
    {
        AuditEventType.Request => FeatureTone.Warning, AuditEventType.Approve => FeatureTone.Success,
        AuditEventType.Reject or AuditEventType.Timeout => FeatureTone.Muted, _ => FeatureTone.Normal,
    };
}
