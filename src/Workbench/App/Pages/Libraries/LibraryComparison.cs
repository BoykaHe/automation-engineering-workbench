using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>A titled group of the comparison, one readable line per finding.</summary>
public sealed record LibraryComparisonSection(string Heading, IReadOnlyList<string> Lines);

/// <summary>The program lines that differ: how many places there are and the lines of those read so far.</summary>
/// <param name="OnlyName">In every place read so far only the name of the block differs.</param>
/// <param name="Cut">Some lines were compared only in part.</param>
public sealed record LibraryProgramDiff(string Summary, string Note, int Places, int Read, bool OnlyName, bool Cut, IReadOnlyList<DiffLine> Lines)
{
    /// <summary>No difference but the name was found.</summary>
    internal bool Same => Places == 0 || OnlyName && !HasMore;
    public bool HasNote => Note.Length != 0;
    public bool HasLines => Lines.Count != 0;
    public bool HasMore => Read < Places;
}

/// <summary>The reply of ComparePlcBlockWithLibrary as a short list in the interface language.</summary>
public sealed record LibraryComparison(string Summary, IReadOnlyList<LibraryComparisonSection> Sections, LibraryProgramDiff? Program)
{
    /// <summary>Places of changed lines read at a time.</summary>
    internal const int DiffPage = 5;
    /// <summary>The most places the tool returns at once.</summary>
    internal const int LargestPage = 500;

    /// <summary>The reply this comparison was made from, with all places read so far.</summary>
    private JsonObject Reply { get; init; } = [];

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
        var program = ReadProgram(data);
        Add(Loc.Current["Compare.Improvements"], Improvements(data, program));
        // The counts cover every difference; the list of pins ends at the tool's limit.
        int total = (data["interfaceGaps"]?["counts"] as JsonObject)?.Sum(count => (int?)count.Value ?? 0) ?? gaps.Length;
        var more = new List<string>();
        if ((bool?)data["interfaceGaps"]?["truncated"] == true) more.Add(Loc.Current.T("Compare.PinsTruncated", total));
        if ((bool?)data["optimizationsTruncated"] == true)
            more.Add(Loc.Current.T("Compare.PointsTruncated", data["totalOptimizations"]?.ToString() ?? "—"));
        if ((bool?)data["stateMachines"]?["truncated"] == true) more.Add(Loc.Current["Compare.StatesTruncated"]);
        Add(Loc.Current["Compare.More"], more);
        Add(Loc.Current["Compare.NotCompared"], Rows(data["notRun"]).Select(NotCompared).Distinct().Concat(GuidelineNotRun(data)));

        string summary = !compared ? Loc.Current.T("Compare.SummaryNoPins", block, library)
            : total != 0 ? Loc.Current.T("Compare.SummaryGaps", block, library, total)
            : program == null ? Loc.Current.T("Compare.SummaryLogicUnknown", block, library)
            : !program.Same ? Loc.Current.T("Compare.SummaryLogic", block, library)
            : program.Cut ? Loc.Current.T("Compare.SummaryCut", block, library)
            : program.OnlyName ? Loc.Current.T("Compare.SummaryName", block, library) : Loc.Current.T("Compare.SummarySame", block, library);
        return new(summary, sections, program) { Reply = data };

        void Add(string heading, IEnumerable<string> lines)
        {
            var found = lines.ToArray();
            if (found.Length != 0) sections.Add(new(heading, found));
        }
    }

    private static LibraryProgramDiff? ReadProgram(JsonObject data)
    {
        if (data["diff"] is not JsonObject diff) return null;
        bool cut = Rows(data["notRun"]).Any(IsCut);
        if ((bool?)diff["identicalAfterNormalization"] == true)
            return new(cut ? Loc.Current["Compare.ProgramSameCut"] : Loc.Current["Compare.ProgramSame"], "", 0, 0, false, cut, []);
        int places = (int?)diff["hunkCount"] ?? 0;
        string library = Text(data["library"], "name"), block = Text(data["block"], "blockName");
        var hunks = Rows(diff["hunks"]);
        bool[] named = hunks.Select(hunk => OnlyNameDiffers(hunk, library, block)).ToArray();
        bool onlyName = named.Length != 0 && named.All(only => only);
        if (onlyName && hunks.Length >= places)
            return new(cut ? Loc.Current.T("Compare.ProgramNameCut", library, block) : Loc.Current.T("Compare.ProgramName", library, block),
                "", places, places, true, cut, []);
        string note = string.Join(Loc.Current.IsChinese ? "" : " ", new[] { (bool?)diff["formatMismatch"] == true ? Loc.Current["Compare.FormatDiffers"] : "",
            named.Any(only => only) ? Loc.Current["Compare.NameCounted"] : "" }.Where(text => text.Length != 0));
        return new(Loc.Current.T("Compare.ProgramDiffers", places, diff["lineStats"]?["added"]?.ToString() ?? "—",
            diff["lineStats"]?["removed"]?.ToString() ?? "—"), note, places, hunks.Length, onlyName, cut, Lines(diff));
    }

    private static bool IsCut(JsonObject row) => Text(row, "part") == "diff"
        && Text(row, "reason").StartsWith("Lines are compared up to", StringComparison.Ordinal);

    // The changed lines are the same once the block has the name of the library block, as in the declaration and the return value of a copy.
    private static bool OnlyNameDiffers(JsonObject hunk, string library, string block)
    {
        if (library.Length == 0 || block.Length == 0 || library == block) return false;
        var lines = (hunk["lines"] as JsonArray ?? []).Select(line => line?.ToString() ?? "").ToArray();
        var name = new Regex(@"(?<!\w)" + Regex.Escape(block) + @"(?!\w)", RegexOptions.CultureInvariant);
        return lines.Where(line => line.StartsWith('-')).Select(line => line[1..])
            .SequenceEqual(lines.Where(line => line.StartsWith('+')).Select(line => name.Replace(line[1..], _ => library)), StringComparer.Ordinal);
    }

    /// <summary>The places to ask for next. Those already read are asked for again, so that a change of the blocks shows.</summary>
    internal (int Offset, int Limit) Next(int count)
    {
        int end = (Program?.Read ?? 0) + count, offset = Math.Max(0, end - LargestPage);
        return (offset, end - offset);
    }

    /// <summary>The comparison with the places of the next reply; null when the blocks changed since the first one.</summary>
    internal LibraryComparison? WithMore(JsonObject data)
    {
        var known = Rows(Reply["diff"]?["hunks"]);
        var found = Rows(data["diff"]?["hunks"]);
        int offset = (int?)data["diff"]?["offset"] ?? 0;
        if (offset + found.Length <= known.Length || !JsonNode.DeepEquals(WithoutPlaces(Reply), WithoutPlaces(data))
            || !known.Skip(offset).Zip(found).All(pair => JsonNode.DeepEquals(pair.First, pair.Second))) return null;
        var all = data.DeepClone().AsObject();
        all["diff"]!["offset"] = 0;
        all["diff"]!["hunks"] = new JsonArray([.. known.Take(offset).Concat(found).Select(hunk => hunk.DeepClone())]);
        return From(all);
    }

    private static JsonObject WithoutPlaces(JsonObject data)
    {
        var rest = data.DeepClone().AsObject();
        if (rest["diff"] is JsonObject diff) foreach (string page in new[] { "offset", "limit", "hunks", "dataComplete" }) diff.Remove(page);
        return rest;
    }

    private static IReadOnlyList<DiffLine> Lines(JsonObject diff)
    {
        var lines = new List<DiffLine>();
        int place = 0;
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

    private static IEnumerable<string> Improvements(JsonObject data, LibraryProgramDiff? program)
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
            string line = Point(group.Key.Id, group.Key.Symbol, data, program) ?? Text(group.First(), "message");
            yield return places.Length == 0 ? line : Loc.Current.T("Compare.At", line, Join(places));
        }
    }

    private static string? Point(string id, string symbol, JsonObject data, LibraryProgramDiff? program) => id switch
    {
        // The tool compares only the interfaces for this point.
        "compare-reuse" => program is null or { Same: true, Cut: true } ? Loc.Current["Compare.ReuseLogicUnknown"]
            : program.Same ? Loc.Current["Compare.Reuse"] : Loc.Current["Compare.ReuseLogicDiffers"],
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
        if (IsCut(row)) return Loc.Current["Compare.PartCut"];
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
