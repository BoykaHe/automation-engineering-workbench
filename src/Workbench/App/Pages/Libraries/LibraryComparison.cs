using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>A titled group of the comparison, one readable line per finding.</summary>
public sealed record LibraryComparisonSection(string Heading, IReadOnlyList<string> Lines);

/// <summary>The reply of ComparePlcBlockWithLibrary as a short list in the interface language.</summary>
public sealed record LibraryComparison(string Summary, IReadOnlyList<LibraryComparisonSection> Sections)
{
    // Points that the pin sections and the state machines already show with their names.
    private static readonly HashSet<string> Shown = ["compare-pin-missing", "compare-static-missing", "compare-pin-type", "compare-pin-direction",
        "compare-pin-extra", "compare-return", "compare-dead-step", "compare-dead-end", "compare-undefined-target"];

    internal static LibraryComparison From(JsonObject data)
    {
        string block = Text(data["block"], "blockName"), library = Text(data["library"], "name");
        var gaps = Rows(data["interfaceGaps"]?["gaps"]);
        bool compared = (bool?)data["interfaceGaps"]?["compared"] == true;
        var sections = new List<LibraryComparisonSection>();
        Add(Loc.Current["Compare.Missing"], gaps.Where(gap => Kind(gap) == "missing").Select(gap =>
            Loc.Current.T("Compare.Pin", Text(gap, "pin"), Text(gap, "libraryType"), Direction(Text(gap, "librarySection")))));
        Add(Loc.Current["Compare.TypeDiffers"], gaps.Where(gap => Kind(gap) is "typeDiffers" or "returnDiffers").Select(gap =>
            Differs(Kind(gap) == "returnDiffers" ? Loc.Current["Libraries.PinReturn"] : Text(gap, "pin"), Text(gap, "libraryType"), Text(gap, "blockType"))));
        Add(Loc.Current["Compare.DirectionDiffers"], gaps.Where(gap => Kind(gap) == "directionDiffers").Select(gap =>
            Differs(Text(gap, "pin"), Direction(Text(gap, "librarySection")), Direction(Text(gap, "blockSection")))));
        Add(Loc.Current["Compare.DefaultDiffers"], gaps.Where(gap => Kind(gap) == "defaultDiffers").Select(gap =>
            Differs(Text(gap, "pin"), Text(gap, "libraryDefault"), Text(gap, "blockDefault"))));
        Add(Loc.Current["Compare.Extra"], gaps.Where(gap => Kind(gap) == "extra").Select(gap =>
            Loc.Current.T("Compare.Pin", Text(gap, "pin"), Text(gap, "blockType"), Direction(Text(gap, "blockSection")))));
        Add(Loc.Current["Compare.Improvements"], Improvements(data));
        if ((bool?)data["optimizationsTruncated"] == true || (bool?)data["interfaceGaps"]?["truncated"] == true)
            Add(Loc.Current["Compare.More"], [Loc.Current["Compare.Truncated"]]);
        Add(Loc.Current["Compare.NotCompared"], Rows(data["notRun"]).Select(row => Text(row, "part")).Select(NotCompared).Distinct());

        string summary = !compared ? Loc.Current.T("Compare.SummaryNoPins", block, library)
            : gaps.Length == 0 ? Loc.Current.T("Compare.SummarySame", block, library)
            : Loc.Current.T("Compare.SummaryGaps", block, library, gaps.Length);
        return new(summary, sections);

        void Add(string heading, IEnumerable<string> lines)
        {
            var found = lines.ToArray();
            if (found.Length != 0) sections.Add(new(heading, found));
        }
    }

    private static IEnumerable<string> Improvements(JsonObject data)
    {
        if (data["blockTypeMatches"] is JsonValue same && !same.GetValue<bool>())
            yield return Differs(Loc.Current["Compare.BlockType"], Text(data["library"], "kind"), Text(data["block"], "blockType"));
        foreach (var machine in Rows(data["stateMachines"]?["block"]))
        {
            string variable = Text(machine, "variable");
            if (List(machine["deadSteps"]) is { Length: > 0 } steps) yield return Loc.Current.T("Compare.DeadSteps", variable, steps);
            if (List(machine["deadEnds"]) is { Length: > 0 } ends) yield return Loc.Current.T("Compare.DeadEnds", variable, ends);
            if (List(machine["undefinedTargets"]) is { Length: > 0 } targets) yield return Loc.Current.T("Compare.UndefinedTargets", variable, targets);
        }
        // One line per kind of point: the places it was found at are gathered behind it.
        foreach (var group in Rows(data["optimizations"]).Where(row => Text(row, "id") != "compare-block-type" && !Shown.Contains(Text(row, "id")))
            .GroupBy(row => (Id: Text(row, "id"), Symbol: Text(row, "symbol"))))
        {
            var places = group.Select(Place).Where(place => place.Length != 0).Distinct().ToArray();
            string line = Point(group.Key.Id, group.Key.Symbol, data) ?? Text(group.First(), "message");
            yield return places.Length == 0 ? line : Loc.Current.T("Compare.At", line, Join(places));
        }
    }

    private static string? Point(string id, string symbol, JsonObject data) => id switch
    {
        "compare-reuse" => Loc.Current["Compare.Reuse"],
        "compare-trigger" => Loc.Current.T("Compare.Trigger", symbol),
        "compare-recommended-default" => Loc.Current.T("Compare.RecommendedDefault", symbol),
        "compare-dead-step-unknown" => Loc.Current.T("Compare.DeadStepsUnknown", symbol),
        "compare-nesting" => Loc.Current.T("Compare.Nesting", Metric(data, "library", "maxNesting"), Metric(data, "block", "maxNesting")),
        "compare-size" => Loc.Current.T("Compare.Size", Metric(data, "library", "sourceLines"), Metric(data, "block", "sourceLines")),
        "compare-comments" => Loc.Current["Compare.Comments"],
        "guide-optimized-access" => Loc.Current["Compare.OptimizedAccess"],
        "guide-structured-by-value" => Loc.Current.T("Compare.StructuredByValue", symbol),
        "guide-temp-read-before-write" => Loc.Current.T("Compare.TempRead", symbol),
        "guide-absolute-address" => Loc.Current.T("Compare.AbsoluteAddress", symbol),
        "guide-global-data-access" => Loc.Current.T("Compare.GlobalData", symbol),
        "guide-async-handshake" => Loc.Current["Compare.Handshake"],
        _ => null,
    };

    private static string NotCompared(string part) => part switch
    {
        "interfaceGaps" => Loc.Current["Compare.PartPins"],
        "metrics.library" or "diff" => Loc.Current["Compare.PartSource"],
        "stateMachines.library" or "stateMachines.block" => Loc.Current["Compare.PartStates"],
        _ => part,
    };

    private static string Place(JsonObject row) => row["network"] is JsonValue network ? Loc.Current["Project.Network"] + " " + network
        : row["line"] is JsonValue line ? Loc.Current.T("Compare.Line", line.ToString()) : "";
    private static string Differs(string what, string library, string block) => Loc.Current.T("Compare.Differs", what, library, block);
    private static string Metric(JsonObject data, string side, string name) => data["metrics"]?[side]?[name]?.ToString() ?? "—";
    private static string Kind(JsonObject gap) => Text(gap, "kind");
    private static string Direction(string section) => section == "static" ? Loc.Current["Compare.Static"] : LibraryBlockRow.Direction(section);
    private static string Join(IEnumerable<string> values) => string.Join(Loc.Current.IsChinese ? "、" : ", ", values);
    private static string List(JsonNode? values) => Join((values as JsonArray ?? []).Select(value => value?.ToString() ?? ""));
    private static string Text(JsonNode? row, string field) => row?[field]?.ToString() ?? "";
    private static JsonObject[] Rows(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>().ToArray();
}
