using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>A titled group of the comparison, one readable line per finding.</summary>
public sealed record LibraryComparisonSection(string Heading, IReadOnlyList<string> Lines);

/// <summary>The program lines that differ: how many places there are and the lines of those read so far.</summary>
public sealed record LibraryProgramDiff(string Summary, string Note, int Places, int Read, IReadOnlyList<DiffLine> Lines)
{
    public bool HasNote => Note.Length != 0;
    public bool HasLines => Lines.Count != 0;
    public bool HasMore => Read < Places;
}

/// <summary>The reply of ComparePlcBlockWithLibrary as a short list in the interface language.</summary>
public sealed record LibraryComparison(string Summary, IReadOnlyList<LibraryComparisonSection> Sections, LibraryProgramDiff? Program)
{
    /// <summary>Places of changed lines read at a time.</summary>
    internal const int DiffPage = 5;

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
        // The counts cover every difference; the list of pins ends at the tool's limit.
        int total = (data["interfaceGaps"]?["counts"] as JsonObject)?.Sum(count => (int?)count.Value ?? 0) ?? gaps.Length;
        var more = new List<string>();
        if ((bool?)data["interfaceGaps"]?["truncated"] == true) more.Add(Loc.Current.T("Compare.PinsTruncated", total));
        if ((bool?)data["optimizationsTruncated"] == true)
            more.Add(Loc.Current.T("Compare.PointsTruncated", data["totalOptimizations"]?.ToString() ?? "—"));
        if ((bool?)data["stateMachines"]?["truncated"] == true) more.Add(Loc.Current["Compare.StatesTruncated"]);
        Add(Loc.Current["Compare.More"], more);
        Add(Loc.Current["Compare.NotCompared"], Rows(data["notRun"]).Select(NotCompared).Distinct().Concat(GuidelineNotRun(data)));

        var program = ReadProgram(data);
        string summary = !compared ? Loc.Current.T("Compare.SummaryNoPins", block, library)
            : total != 0 ? Loc.Current.T("Compare.SummaryGaps", block, library, total)
            : program == null ? Loc.Current.T("Compare.SummaryLogicUnknown", block, library)
            : program.Places != 0 ? Loc.Current.T("Compare.SummaryLogic", block, library) : Loc.Current.T("Compare.SummarySame", block, library);
        return new(summary, sections, program);

        void Add(string heading, IEnumerable<string> lines)
        {
            var found = lines.ToArray();
            if (found.Length != 0) sections.Add(new(heading, found));
        }
    }

    private static LibraryProgramDiff? ReadProgram(JsonObject data)
    {
        if (data["diff"] is not JsonObject diff) return null;
        if ((bool?)diff["identicalAfterNormalization"] == true) return new(Loc.Current["Compare.ProgramSame"], "", 0, 0, []);
        int places = (int?)diff["hunkCount"] ?? 0;
        return new(Loc.Current.T("Compare.ProgramDiffers", places, diff["lineStats"]?["added"]?.ToString() ?? "—",
            diff["lineStats"]?["removed"]?.ToString() ?? "—"), (bool?)diff["formatMismatch"] == true ? Loc.Current["Compare.FormatDiffers"] : "",
            places, Read(diff), Lines(diff));
    }

    /// <summary>Adds the next places of the same comparison; null when the blocks changed since the first reply.</summary>
    internal LibraryComparison? WithMore(JsonObject data)
    {
        if (Program is not { } program || data["diff"] is not JsonObject diff || (int?)diff["hunkCount"] != program.Places
            || (int?)diff["offset"] != program.Read || Read(diff) <= program.Read) return null;
        return this with { Program = program with { Read = Read(diff), Lines = [.. program.Lines, .. Lines(diff)] } };
    }

    // The last place this reply reaches.
    private static int Read(JsonObject diff) => ((int?)diff["offset"] ?? 0) + Rows(diff["hunks"]).Length;

    private static IReadOnlyList<DiffLine> Lines(JsonObject diff)
    {
        var lines = new List<DiffLine>();
        int place = (int?)diff["offset"] ?? 0;
        foreach (var hunk in Rows(diff["hunks"]))
        {
            lines.Add(new() { Kind = DiffLineKind.Hunk, Text = Loc.Current.T("Compare.Hunk", ++place) });
            foreach (string line in (hunk["lines"] as JsonArray ?? []).Select(line => line?.ToString() ?? ""))
                lines.Add(new() { Text = line.StartsWith('-') ? "−" + line[1..] : line,
                    Kind = line.StartsWith('+') ? DiffLineKind.Added : line.StartsWith('-') ? DiffLineKind.Removed : DiffLineKind.Context });
        }
        return lines;
    }

    private static IEnumerable<string> GuidelineNotRun(JsonObject data)
    {
        var skipped = Rows(data["guideline"]?["notRun"]);
        if (skipped.Length == 0) yield break;
        var reasons = skipped.Select(row => Text(row, "reason")).Distinct()
            .Select(reason => reason.StartsWith("Only pure SCL blocks", StringComparison.Ordinal) ? Loc.Current["Compare.OnlyScl"] : reason);
        yield return Loc.Current.T("Compare.GuidelineNotRun", skipped.Length, string.Join(" ", reasons));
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
        // The tool compares only the interfaces for this point.
        "compare-reuse" => data["diff"] is not JsonObject ? Loc.Current["Compare.ReuseLogicUnknown"]
            : (bool?)data["diff"]!["identicalAfterNormalization"] == true ? Loc.Current["Compare.Reuse"] : Loc.Current["Compare.ReuseLogicDiffers"],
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

    // Known reasons in the interface language; any other keeps the service's sentence behind the name of the part.
    private static string NotCompared(JsonObject row)
    {
        string part = Text(row, "part"), reason = Text(row, "reason");
        if (part == "interfaceGaps") return Loc.Current["Compare.PartPins"];
        if (reason.StartsWith("The library type has no source", StringComparison.Ordinal)) return Loc.Current["Compare.PartSource"];
        if (part == "diff") return reason.StartsWith("Documents exceed the diff bound", StringComparison.Ordinal) ? Loc.Current["Compare.PartTooLong"]
            : Loc.Current.T("Compare.PartOther", Loc.Current["Compare.PartProgramName"], reason);
        if (part.StartsWith("stateMachines", StringComparison.Ordinal))
            return reason.StartsWith("No SCL network", StringComparison.Ordinal) ? Loc.Current["Compare.PartStates"]
                : Loc.Current.T("Compare.PartOther", Loc.Current["Compare.PartStatesName"], reason);
        return Loc.Current.T("Compare.PartOther", part, reason);
    }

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
