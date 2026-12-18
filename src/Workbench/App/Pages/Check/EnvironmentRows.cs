using System.Collections.Generic;
using System.Linq;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;

namespace TiaOpenness.Gui.ViewModels;

public sealed record EnvironmentGroupRow(EnvironmentGroup Group)
{
    /// <summary>The checks this computer does not need in the role chosen in the setup guide.</summary>
    internal IReadOnlyCollection<string> NotNeeded { get; init; } = [];
    /// <summary>The checks that the one-button setup on the same page takes care of.</summary>
    internal IReadOnlyCollection<string> InHand { get; init; } = [];
    private EnvironmentCheck[] Needed => Group.Rows.Where(r => !NotNeeded.Contains(r.Id)).Select(r => CheckViewModel.Waiting(r, InHand)).ToArray();
    public string Name => Group.Name.Resolve();
    public string Summary => CheckViewModel.CheckSummary(Needed);
    public FeatureTone Tone => CheckViewModel.CheckTone(Needed);
    private EnvironmentRow[]? _rows;
    /// <summary>The same rows on every read, so the selected check is one of the rows in the lists.</summary>
    public IReadOnlyList<EnvironmentRow> Rows => _rows ??= Group.Rows.Select(r => new EnvironmentRow(r) { Category = Name, NotNeeded = NotNeeded.Contains(r.Id),
        InHand = InHand.Contains(r.Id) && r.Status is (CheckStatus.Warn or CheckStatus.Fail) })
        .ToArray();
}

public sealed record EnvironmentRow(EnvironmentCheck Check) : ListRow
{
    public string Category { get; init; } = "";
    /// <summary>Shown for reading only: not counted, no repair offered.</summary>
    public bool NotNeeded { get; init; }
    /// <summary>The one-button setup above names this problem and solves it, so the list does not raise it a second time.</summary>
    public bool InHand { get; init; }
    public string Name => Check.Name.Resolve();
    public string Result => NotNeeded ? Loc.Current["Env.NotNeeded"]
        : Check.Result.Resolve() + (InHand ? " · " + Loc.Current["Env.OneClickInHand"] : "");
    public bool Passed => !NotNeeded && Check.Status == CheckStatus.Pass;
    public bool ShowResult => !Passed || Result != Status;
    public string Status => Loc.Current[NotNeeded ? "Env.NotNeeded" : InHand ? "Env.OneClickInHand" : Check.Status switch
    {
        CheckStatus.Pass => "Env.Passed", CheckStatus.Warn => "Env.StatusWarning", CheckStatus.Fail => "Env.Failed",
        CheckStatus.Checking => "Env.Checking", _ => "Env.Unchecked",
    }];
    public string Fix => Check.FixAction.Resolve();
    public string FixName => Check.Issue is { Endpoint: not null } issue ? issue.ActionName : Fix;
    public string Detail => Check.Detail.Resolve();
    public bool ShowManual => !Passed && Detail.Length > 0;
    public bool HasFix => Warning && Check.CanRepair;
    public FeatureTone ResultTone => Warning ? FeatureTone.Warning : FeatureTone.Muted;
    public bool Warning => !NotNeeded && !InHand && Check.Status is CheckStatus.Warn or CheckStatus.Fail;
    public FeatureTone Tone => NotNeeded ? FeatureTone.Muted : Check.Status switch
    {
        CheckStatus.Pass => FeatureTone.Success, CheckStatus.Checking => FeatureTone.Accent,
        CheckStatus.Unchecked => FeatureTone.Unchecked, _ => FeatureTone.Warning,
    };
}
