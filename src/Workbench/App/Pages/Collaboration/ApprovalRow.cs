using DiffEngine = TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;
using System;
using System.Collections.Generic;
using System.Linq;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

public sealed class ApprovalRow(ApprovalRequest request, CollaborationViewModel owner) : ObservableObject
{
    private bool _jsonOpen;
    private bool _planOpen;
    private string? _parameters;
    private static readonly System.Text.Json.JsonSerializerOptions ParameterFormat = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private int _lastRemaining = owner.Remaining(request);
    private bool _announced30, _announced10;
    public ApprovalRequest Request { get; private set; } = request;
    public string Actor => ActorDisplay.Name(Request.Actor);
    public string Client => ActorDisplay.Client(Request.Actor);
    public string UnverifiedClient => Request.Actor == "workbench" ? Client
        : Loc.Current.T("Approval.UnverifiedClient", string.IsNullOrWhiteSpace(Request.Client) ? Client : Request.Client);
    public bool Destructive => Request.Risk == ApprovalRisk.Destructive;
    public string Risk => Loc.Current[Destructive ? "Approval.RiskDestructive" : "Approval.RiskWrite"];
    private bool _startsGroup;
    private int _groupCount;
    public bool StartsGroup => _startsGroup;
    public int GroupCount => _groupCount;
    public string GroupTitle => Loc.Current[Pending ? "Approval.FeedPending" : "Approval.FeedRecent"];
    internal void SetGroupHeader(bool startsGroup, int count)
    {
        Set(ref _startsGroup, startsGroup, nameof(StartsGroup));
        Set(ref _groupCount, count, nameof(GroupCount));
    }
    public string Timer => $"{Remaining / 60:00}:{Remaining % 60:00}";
    public string TimerLabel => Pending ? Loc.Current.T("Approval.Timer", Timer) : State;
    public string FeedTime => Pending ? Timer : Request.Deadline.AddSeconds(-Request.TimeoutSeconds).ToLocalTime().ToString("HH:mm:ss");
    private FeatureFeedback? _decision;
    public string DecisionMessage => _decision?.Message.Resolve() ?? "";
    public bool HasDecisionError => _decision?.Kind == ToastKind.Error;
    public string FeedKind => Request.State switch
    {
        ApprovalState.Pending => State + " · " + Risk,
        ApprovalState.Approved or ApprovalState.Rejected when _decision?.Kind == ToastKind.Success => DecisionMessage,
        _ => State
    };
    public bool ShowDecisionMessage => _decision.HasValue && DecisionMessage != FeedKind;
    internal void SetDecision(FeatureFeedback? decision)
    {
        _decision = decision;
        Raise(nameof(DecisionMessage)); Raise(nameof(HasDecisionError)); Raise(nameof(FeedKind)); Raise(nameof(ShowDecisionMessage));
    }
    public string FirstObject => Request.Operations.FirstOrDefault()?.Object ?? "";
    public AuditEvent? AuditDecision => owner.Host.Audit.Events.LastOrDefault(e => e.RequestId.Length > 0 && e.RequestId == Request.Id
        && e.Type is AuditEventType.Approve or AuditEventType.Reject or AuditEventType.Timeout);
    internal void RefreshAuditLink() { Raise(nameof(AuditDecision)); Raise(nameof(HasAuditDecision)); }
    public bool HasAuditDecision => AuditDecision != null;
    public string HistoryTools => string.Join(" / ", Request.Operations.Select(op => op.Tool)
        .Where(tool => !string.IsNullOrWhiteSpace(tool)).Distinct().DefaultIfEmpty(Request.Id));
    internal bool MatchesHistory(string query) => new[] { HistoryTools, Target, UnverifiedClient, Note, Request.Id }
        .Concat(Request.Operations.Select(op => op.Object)).Any(field => field.Contains(query, StringComparison.OrdinalIgnoreCase));
    public string DetailTitle => Request.Operations.Count == 1
        ? JoinFields(Request.Operations[0].Action.Resolve(), FirstObject) : Summary;
    public string FeedSummary
    {
        get
        {
            if (HasSourceComparison) return Loc.Current.T("Approval.SourceChangeSummary", AddedLinesLabel, RemovedLinesLabel);
            var fields = TargetParameters;
            string address = Field(fields?["onlineTarget"] as System.Text.Json.Nodes.JsonObject, "targetIpAddress");
            if (address.Length == 0) address = Field(fields, "targetIpAddress");
            if (address.Length != 0) return Request.Plc.Length == 0 ? address : Request.Plc + " → " + address;
            if (Change.Length != 0 && Change != HistoryTools) return Change;
            return Target.Length != 0 ? Target : Change;
        }
    }
    public string ObjectPreview => FirstObject.Length <= 64 ? FirstObject : FirstObject[..63] + "…";
    public string Target => JoinFields(Request.Project, Request.Plc);
    public string ContextChange => HasSourceComparison ? FeedSummary : Change;
    public string ContextProtection => PhysicalDownload ? Request.PlanHash : Safeguard;
    public string ProtectionLabel => Loc.Current[PhysicalDownload ? "Approval.PlanHash" : "Approval.Safeguard"];
    public string ContextTarget => PhysicalDownload ? FeedSummary : Target;
    public string Change => Request.Operations.FirstOrDefault() is { } op
        ? Request.Operations.Count > 1 ? Loc.Current.T("Approval.MoreActions", op.Action.Resolve(), Request.Operations.Count - 1) : op.Action.Resolve()
        : "";
    public string Safeguard => JoinFields(Request.Risks.Select(r => r.Resolve()).ToArray());
    public string DenyLabel => Loc.Current[Destructive ? "Approval.DenyDefault" : "Approval.Deny"];
    public string DecisionHint => Loc.Current[!Destructive ? "Approval.WriteHint"
        : Request.RiskAction == "online" ? "Approval.OnlineHint" : "Approval.DestructiveHint"];
    private static string JoinFields(params string[] values) => string.Join(" · ", values.Where(v => !string.IsNullOrWhiteSpace(v)));

    public string Summary => Request.Operations.Count == 1
        ? Loc.Current.T("Approval.Summary", Request.Operations[0].Action.Resolve()
            + (Request.Operations[0].Object.Length == 0 ? "" : " · " + Request.Operations[0].Object), Request.Project.Length == 0 ? "—" : Request.Project)
        : Loc.Current.T("Approval.BatchSummary", Request.Operations.Count, Request.Project.Length == 0 ? "—" : Request.Project,
            string.Join(" / ", Request.Operations.Select(op => op.Action.Resolve()).Distinct(StringComparer.Ordinal).Take(3)
                .Select(text => text.Length > 64 ? text[..64] + "…" : text)) + (Request.Operations.Count > 3 ? "…" : ""));
    public string AccessibleSummary => Summary + " · " + Risk + " · " + UnverifiedClient;
    public string ApproveLabel => Loc.Current[!Destructive
        ? Request.Operations.Count > 0 && Request.Operations.All(op => op.Tool.StartsWith("Import", StringComparison.Ordinal))
            ? "Approval.ApproveImport" : "Approval.Approve"
        : Request.RiskAction switch
        { "delete" => "Approval.ApproveDelete", "online" => "Approval.ApproveOnline", _ => "Approval.ApproveDestructive" }];
    public bool PhysicalDownload => Request.Operations.Count == 1 && Request.Operations[0].Tool == "DownloadPlc"
        && Field(TargetParameters?["onlineTarget"] as System.Text.Json.Nodes.JsonObject, "kind") == "physical";
    public string ConfirmationTitle => Loc.Current[PhysicalDownload ? "Approval.ConfirmDownloadTitle"
        : Request.RiskAction == "delete" ? "Approval.ConfirmDeleteTitle" : "Approval.ConfirmTitle"];
    public string ConfirmationAction => Loc.Current[PhysicalDownload ? "Approval.ConfirmDownloadAction"
        : Request.RiskAction == "delete" ? "Approval.ConfirmDeleteAction" : "Approval.ConfirmAction"];
    public string ConfirmationAccessible => Loc.Current[PhysicalDownload ? "Approval.ConfirmDownloadAccessible"
        : Request.RiskAction == "delete" ? "Approval.ConfirmDeleteAccessible" : "Approval.ConfirmAccessible"];
    private System.Text.Json.Nodes.JsonNode? _displayParameters;
    private int _screenMasked;
    private System.Text.Json.Nodes.JsonNode? DisplayParameters
        => _displayParameters ??= FeatureJson.ApprovalParameters(Request.ParametersJson, out _screenMasked);
    private System.Text.Json.Nodes.JsonObject? TargetParameters => DisplayParameters as System.Text.Json.Nodes.JsonObject;
    private static string Field(System.Text.Json.Nodes.JsonObject? obj, string key) =>
        obj?[key] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    public string ConfirmationConsequence
    {
        get
        {
            var target = TargetParameters?["onlineTarget"] as System.Text.Json.Nodes.JsonObject;
            if (Field(target, "kind") == "physical" && Field(target, "targetIpAddress") is { Length: > 0 } address)
                return Loc.Current.T("Approval.PhysicalConsequence", address);
            return Loc.Current.T(Request.RiskAction == "delete" ? "Approval.DeleteConsequence" : "Approval.OnlineConsequence", Request.Project);
        }
    }
    // The host marks every shortened part of the card; this line stays visible while the parameter details are collapsed.
    public string TruncationNote
    {
        get
        {
            var args = TargetParameters;
            if (Flag(args, "displayUnavailable")) return Loc.Current["Approval.DisplayUnavailable"];
            if (Flag(args, "displayTruncated")) return Loc.Current.T("Approval.TruncatedCard", ShortHash(Field(args, "sha256")));
            var markers = new List<System.Text.Json.Nodes.JsonObject>();
            CollectTruncation(DisplayParameters, markers);
            var marker = markers.FirstOrDefault(m => m["shown"] != null && m["total"] != null) ?? markers.FirstOrDefault();
            if (marker == null) return "";
            string note = marker["shown"] is System.Text.Json.Nodes.JsonValue shown && shown.TryGetValue<int>(out var count)
                && marker["total"] is System.Text.Json.Nodes.JsonValue total && total.TryGetValue<int>(out var all)
                ? Loc.Current.T("Approval.TruncatedItems", count, all, ShortHash(Field(marker, "sha256")))
                : Loc.Current["Approval.TruncatedDepth"];
            return markers.Count == 1 ? note : note + Loc.Current.T("Approval.TruncatedMore", markers.Count - 1);
        }
    }
    public bool HasTruncation => TruncationNote.Length > 0;
    // Masked values carry no hash; the card states how many values the host hid.
    // The count covers values the host hid and values this screen hides itself.
    public string MaskedNote
    {
        get
        {
            var args = TargetParameters;
            int count = _screenMasked
                + (args?["$masked"] is System.Text.Json.Nodes.JsonValue masked && masked.TryGetValue<int>(out var host) && host > 0 ? host : 0);
            return count > 0 ? Loc.Current.T("Approval.MaskedValues", count) : "";
        }
    }
    public bool HasMaskedValues => MaskedNote.Length > 0;
    private static bool Flag(System.Text.Json.Nodes.JsonObject? obj, string key)
        => obj?[key] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<bool>(out var set) && set;
    private static string ShortHash(string hash) => hash.Length > 12 ? hash[..12] : hash;
    private static void CollectTruncation(System.Text.Json.Nodes.JsonNode? node, List<System.Text.Json.Nodes.JsonObject> markers)
    {
        if (node is System.Text.Json.Nodes.JsonArray items)
            foreach (var item in items) CollectTruncation(item, markers);
        if (node is not System.Text.Json.Nodes.JsonObject fields) return;
        if (fields["$truncated"] is System.Text.Json.Nodes.JsonObject marker) markers.Add(marker);
        foreach (var field in fields)
            if (field.Key != "$truncated") CollectTruncation(field.Value, markers);
    }
    public IReadOnlyList<KeyValuePair<string, string>> DestructiveFields
    {
        get
        {
            if (!Destructive) return [];
            var args = TargetParameters;
            var target = args?["onlineTarget"] as System.Text.Json.Nodes.JsonObject;
            var rows = new List<KeyValuePair<string, string>>();
            Add(Loc.Current["Approval.TargetKind"], Field(target, "kind"));
            string address = Field(target, "targetIpAddress");
            string adapter = Field(target, "pgPcInterface");
            Add(Loc.Current["Approval.AddressAdapter"], JoinFields(address.Length > 0 ? address : Field(args, "targetIpAddress"),
                adapter.Length > 0 ? adapter : Field(args, "pgPcInterface")));
            Add(Loc.Current["Approval.Controller"], Target);
            Add(Loc.Current["Approval.PlanHash"], Field(args, "expectedPlanHash"));
            return rows;
            void Add(string label, string value)
            {
                if (value.Length > 0) rows.Add(new(label, value));
            }
        }
    }
    // Only compare explicit text supplied with this request, as prepared by the approval host.
    private IReadOnlyList<ApprovalDiffLine>? _sourceChanges;
    public IReadOnlyList<ApprovalDiffLine> SourceChanges => _sourceChanges ??= CompareSource();
    public bool ShowOperationDetails => !HasSourceComparison || JsonOpen;
    public bool HasSourceComparison => SourceChanges.Count > 0;
    public string ComparisonTitle => HasSourceComparison ? FirstObject : Loc.Current["Approval.Operations"];
    public string AddedLinesLabel => HasSourceComparison ? "+" + SourceChanges.Count(line => line.Sign == "+") : "";
    public string RemovedLinesLabel => HasSourceComparison ? "−" + SourceChanges.Count(line => line.Sign == "−") : "";
    private IReadOnlyList<ApprovalDiffLine> CompareSource()
    {
        var fields = TargetParameters;
        if (fields?["before"] is not System.Text.Json.Nodes.JsonValue before || !before.TryGetValue<string>(out var oldText)
            || fields["after"] is not System.Text.Json.Nodes.JsonValue after || !after.TryGetValue<string>(out var newText))
            return [];
        static string[] Lines(string text) => text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');
        return DiffEngine.Diff(Lines(oldText), Lines(newText)).Select(line => new ApprovalDiffLine(
            line.Op == DiffEngine.DiffOp.Delete ? line.LeftLine : line.RightLine,
            line.Op switch { DiffEngine.DiffOp.Delete => "−", DiffEngine.DiffOp.Insert => "+", _ => "" }, line.Text)).ToArray();
    }
    public string Context => JoinFields(Actor, Request.Transport, Request.Host, Request.Release);
    public event EventHandler<int>? CountdownThreshold;
    public bool Pending => Request.State == ApprovalState.Pending;
    public bool CanDecide => Pending && owner.Approvals.CanDecide(Request.Id);
    public int Remaining => owner.Remaining(Request);
    public string RemainingText => Loc.Current.T("Common.Seconds", Remaining);
    public FeatureTone CountdownTone => Remaining < 30 ? FeatureTone.Warning : FeatureTone.Accent;
    public bool JsonOpen
    {
        get => _jsonOpen;
        set { if (Set(ref _jsonOpen, value)) Raise(nameof(ShowOperationDetails)); }
    }
    public string Parameters => _parameters ??= DisplayParameters?.ToJsonString(ParameterFormat) ?? "••••";
    public bool IsGenerationPlan => Request.GenerationPlan != null;
    public bool IsToolRequest => !IsGenerationPlan;
    public bool PlanOpen { get => _planOpen; set => Set(ref _planOpen, value); }
    public string CompletePlan => Request.GenerationPlan ?? "";
    public IEnumerable<GenerationDifferenceRow> GenerationDifferences
    {
        get
        {
            if (Request.GenerationPlan == null) return Array.Empty<GenerationDifferenceRow>();
            var plan = System.Text.Json.Nodes.JsonNode.Parse(Request.GenerationPlan)!;
            return new[] {
                ("conflicts", Loc.Current["Approval.Conflicts"]), ("skipped", Loc.Current["Approval.Skipped"]),
                    ("unavailable", Loc.Current["Approval.Unavailable"])
            }
                .Select(kind => new GenerationDifferenceRow(kind.Item2, plan[kind.Item1]!.AsArray()
                    .Select(row => new GenerationDifferenceRow(((string?)row?["key"] ?? (string?)row?["phase"]) + ": " + (string?)row?["reason"]
                        + (row?["detail"] == null ? "" : " · " + (string?)row["detail"]), Array.Empty<GenerationDifferenceRow>())).ToArray())).ToArray();
        }
    }
    public IEnumerable<GenerationStepRow> GenerationSteps
    {
        get
        {
            if (Request.GenerationPlan == null) return Array.Empty<GenerationStepRow>();
            var plan = System.Text.Json.Nodes.JsonNode.Parse(Request.GenerationPlan)!;
            return plan["steps"]!.AsArray().Where(step => Request.Operations.Any(op => op.Object == (string?)step!["key"] && op.Tool == (string?)step["tool"]))
                .Select(step => new GenerationStepRow((string)step!["id"]!, (string)step["phase"]!, (string)step["key"]!, (string)step["tool"]!)).ToArray();
        }
    }
    public string Metadata => JoinFields(Request.Id, string.Join(" / ", Request.Operations.Select(op => op.Tool).Distinct()));
    public FeatureTone Tone => Request.State switch
    {
        ApprovalState.Approved or ApprovalState.Executing => FeatureTone.Accent,
        ApprovalState.Completed => FeatureTone.Success,
        ApprovalState.Rejected or ApprovalState.TargetRefused or ApprovalState.TimedOut or ApprovalState.Disconnected => FeatureTone.Muted,
        _ => FeatureTone.Warning,
    };
    public string State => Loc.Current[Request.State switch
    {
        ApprovalState.Pending => "Approval.Pending", ApprovalState.Approved => "Approval.Approved",
        ApprovalState.Executing => "Approval.Executing", ApprovalState.Completed => "Approval.Completed",
        ApprovalState.TargetRefused => "Approval.TargetRefused",
        ApprovalState.Failed => "Approval.Failed", ApprovalState.Partial => "Approval.Partial", ApprovalState.Unknown => "Approval.Unknown",
        ApprovalState.Rejected => "Approval.Rejected", ApprovalState.TimedOut => "Approval.TimedOut", _ => "Approval.Disconnected",
    }];
    public string Note => Request.State switch
    {
        ApprovalState.Rejected or ApprovalState.TargetRefused or ApprovalState.TimedOut or ApprovalState.Disconnected => Loc.Current["Approval.NoneExecuted"],
        ApprovalState.Unknown or ApprovalState.Failed or ApprovalState.Partial => Loc.Current["Approval.VerifyProject"],
        _ => "",
    };
    public bool HasNote => Note.Length > 0;
    internal void Update(ApprovalRequest request)
    {
        if (Request == request) return;
        bool changed = Request.ParametersJson != request.ParametersJson;
        Request = request;
        if (changed) { _displayParameters = null; _sourceChanges = null; _parameters = null; Raise(nameof(Parameters)); }
        Raise(nameof(Request)); RefreshLanguage(); RefreshCountdown();
    }
    internal void RefreshLanguage()
    {
        foreach (string name in new[] {
            nameof(Actor), nameof(Client), nameof(UnverifiedClient), nameof(Risk), nameof(Destructive), nameof(GroupTitle),
            nameof(AuditDecision), nameof(HasAuditDecision), nameof(HistoryTools),
            nameof(FeedKind), nameof(ShowDecisionMessage), nameof(DecisionMessage), nameof(Summary),
            nameof(AccessibleSummary), nameof(ApproveLabel), nameof(ConfirmationTitle), nameof(ConfirmationAction), nameof(ConfirmationAccessible),
            nameof(ConfirmationConsequence), nameof(Context), nameof(Metadata), nameof(Target), nameof(FirstObject), nameof(ObjectPreview),
            nameof(PhysicalDownload), nameof(ContextChange), nameof(ContextProtection), nameof(ProtectionLabel), nameof(ContextTarget),
            nameof(DetailTitle), nameof(ComparisonTitle), nameof(ShowOperationDetails), nameof(FeedSummary),
            nameof(AddedLinesLabel), nameof(RemovedLinesLabel), nameof(HasSourceComparison), nameof(Change), nameof(Safeguard),
            nameof(DecisionHint), nameof(DenyLabel), nameof(DestructiveFields), nameof(TruncationNote), nameof(HasTruncation),
            nameof(MaskedNote), nameof(HasMaskedValues), nameof(TimerLabel),
            nameof(Pending), nameof(CanDecide), nameof(Tone), nameof(State), nameof(Note),
            nameof(HasNote), nameof(IsGenerationPlan), nameof(IsToolRequest),
            nameof(GenerationDifferences), nameof(GenerationSteps), nameof(SourceChanges),
            nameof(CompletePlan)
        })
            Raise(name);
    }
    public void RefreshCountdown()
    {
        int remaining = Remaining;
        if (Pending && remaining > 0)
        {
            if (!_announced10 && _lastRemaining > 10 && remaining <= 10)
            { _announced30 = _announced10 = true; CountdownThreshold?.Invoke(this, 10); }
            else if (!_announced30 && _lastRemaining > 30 && remaining <= 30)
            { _announced30 = true; CountdownThreshold?.Invoke(this, 30); }
        }
        _lastRemaining = remaining;
        foreach (string name in new[] {
                nameof(Remaining), nameof(RemainingText), nameof(Timer), nameof(TimerLabel), nameof(FeedTime), nameof(CountdownTone), nameof(CanDecide) })
            Raise(name);
    }
}

public sealed record ApprovalDiffLine(int Number, string Sign, string Text);

public sealed record GenerationDifferenceRow(string Text, IReadOnlyList<GenerationDifferenceRow> Children) : ListRow;
public sealed record GenerationStepRow(string Id, string Phase, string Key, string Tool) : ListRow;
