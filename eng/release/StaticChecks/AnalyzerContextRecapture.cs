using System.Text.Json;

namespace TiaMcp.ReleaseTool;

// -RecaptureContexts <project>: rewrites only the contexts arrays of reviewed entries for the named projects from the reports of this
// run. A project that changes its compile symbols (or starts running the analyzers) leaves its old contexts in the baseline; this
// mode replaces them without touching rules, paths, members, anchors, messages, fingerprints, reasons or the entry count.
internal static partial class AnalyzerWarnings
{
    private static string ContextProject(string context)
    {
        var parts = context.Split('|');
        if (parts.Length != 4) throw new ReleaseException("Invalid analyzer baseline context: " + context);
        return parts[1];
    }

    internal static (AnalyzerWarning[] Entries, List<string> Changes, List<string> Errors) RecaptureContexts(string root,
        AnalyzerWarning[] baseline, AnalyzerWarningCollection current, IReadOnlyCollection<string> projects, IReadOnlyCollection<string> dead,
        IReadOnlyCollection<string>? retired = null)
    {
        var errors = new List<string>();
        var changes = new List<string>();
        var built = (current.Coverage ?? []).Values.SelectMany(contexts => contexts).Select(ContextProject).ToHashSet(StringComparer.Ordinal);
        foreach (var project in projects.Where(project => !built.Contains(project)))
            errors.Add($"NOT-BUILT {project}: this capture holds no analyzer report for the project; build it first");
        foreach (var project in dead.Where(project => built.Contains(project) || File.Exists(Path.Combine(root, project))))
            errors.Add($"NOT-DEAD {project}: only a project that no longer exists and was not built can be dropped");
        foreach (var project in projects.Intersect(dead, StringComparer.Ordinal))
            errors.Add($"CONFLICT {project}: a project cannot be recaptured and dropped at once");
        // A partly built project (one release key or framework pivot missing) would silently lose the contexts it did not build:
        // per framework, the run must hold at least as many distinct contexts as the baseline records, unless the missing ones are
        // named with -DropContext as retired.
        retired ??= [];
        static string Framework(string context) => context.Split('|')[2];
        var recorded = baseline.SelectMany(entry => entry.Contexts ?? []).Distinct(StringComparer.Ordinal)
            .Where(context => projects.Contains(ContextProject(context))).ToArray();
        foreach (var context in retired.Where(context => !recorded.Contains(context, StringComparer.Ordinal)))
            errors.Add($"NOT-RECORDED {context}: -DropContext names a context of a recaptured project that the baseline records");
        var compiled = (current.Coverage ?? []).Values.SelectMany(contexts => contexts).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var group in recorded.Where(context => !retired.Contains(context)).GroupBy(context => (ContextProject(context), Framework(context))))
        {
            var count = compiled.Count(context => ContextProject(context) == group.Key.Item1 && Framework(context) == group.Key.Item2);
            if (count < group.Count())
                errors.Add($"PARTIAL {group.Key.Item1} {group.Key.Item2}: the baseline records {group.Count()} contexts, this capture built {count}; "
                    + "build every release key and framework, or name retired contexts with -DropContext");
        }
        var reviewed = baseline.Select(entry => entry.Fingerprint).ToHashSet(StringComparer.Ordinal);
        var observed = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var entry in current.Entries)
        {
            var contexts = (entry.Contexts ?? []).Where(context => projects.Contains(ContextProject(context))).ToArray();
            if (contexts.Length == 0) continue;
            if (!reviewed.Contains(entry.Fingerprint))
            {
                errors.Add($"NEW {entry.Rule} {entry.Path}:{entry.Line}: review the warning before recapturing contexts");
                continue;
            }
            if (!observed.TryGetValue(entry.Fingerprint, out var set)) observed[entry.Fingerprint] = set = new(StringComparer.Ordinal);
            set.UnionWith(contexts);
        }
        var result = new List<AnalyzerWarning>();
        foreach (var entry in baseline)
        {
            var old = entry.Contexts ?? [];
            foreach (var context in old.Where(context => dead.Contains(ContextProject(context))))
                changes.Add($"DEAD {entry.Rule} {entry.Path}:{entry.Line}: drop {context}");
            var next = old.Where(context => !projects.Contains(ContextProject(context)) && !dead.Contains(ContextProject(context)))
                .Concat(observed.GetValueOrDefault(entry.Fingerprint) ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (next.Length == 0)
            {
                errors.Add($"NO-CONTEXT {entry.Rule} {entry.Path}:{entry.Line}: no context would remain; the warning is gone, use -UpdateBaseline");
                continue;
            }
            if (!next.SequenceEqual(old, StringComparer.Ordinal))
                changes.Add($"RECAPTURE {entry.Rule} {entry.Path}:{entry.Line}: -{old.Except(next, StringComparer.Ordinal).Count()} "
                    + $"+{next.Except(old, StringComparer.Ordinal).Count()} contexts ({old.Length} -> {next.Length})");
            result.Add(entry with { Contexts = next });
        }
        if (errors.Count == 0 && (result.Count != baseline.Length || result.Zip(baseline).Any(pair =>
                pair.First with { Contexts = null } != pair.Second with { Contexts = null })))
            errors.Add("Analyzer context recapture changed more than contexts");
        return (result.ToArray(), changes, errors);
    }

    private static int RunRecaptureContexts(string root, string baselinePath, AnalyzerWarningBaseline document, AnalyzerWarningCollection current,
        Options options)
    {
        var projects = options.All("RecaptureContexts").Select(project => RepositoryPath(root, project)).ToHashSet(StringComparer.Ordinal);
        var dead = options.All("DropDeadContexts").Select(project => RepositoryPath(root, project)).ToHashSet(StringComparer.Ordinal);
        var retired = options.All("DropContext").ToHashSet(StringComparer.Ordinal);
        var (entries, changes, errors) = RecaptureContexts(root, document.Entries, current, projects, dead, retired);
        if (errors.Count != 0) return SourceCheck.Report("Analyzer context recapture", errors, "Baseline not written.");
        File.WriteAllText(baselinePath, JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, entries, document.InitializedRules), Json) + "\n");
        foreach (var change in changes) Console.WriteLine(change);
        return SourceCheck.Report("Analyzer context recapture", [],
            $"{changes.Count(change => change.StartsWith("RECAPTURE ", StringComparison.Ordinal))} of {entries.Length} reviewed entries rewritten; "
            + $"{changes.Count(change => change.StartsWith("DEAD ", StringComparison.Ordinal))} dead contexts dropped; only contexts changed.");
    }
}
