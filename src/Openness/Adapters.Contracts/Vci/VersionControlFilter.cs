using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcp.Adapters.Contracts;

/// <summary>Selects the mappings of a status or synchronize call before any native comparison. An object is selected when an entry of
/// either list matches it: the whole name or path, a folder above it, or * for any characters. Case is ignored, as for workspace names.</summary>
public sealed class VersionControlFilter
{
    public const int MaximumEntries = 100;
    public const string UncheckedCondition = "filter-not-checked";
    private const int Examples = 3, NamesInSummary = 20;
    private readonly string[] objectPaths, workspacePaths;
    private readonly HashSet<string> matched = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<string> examples = new List<string>(), unresolved = new List<string>();

    public VersionControlFilter(string[]? objectPaths, string[]? workspacePaths)
    {
        this.objectPaths = Entries(objectPaths, nameof(objectPaths));
        this.workspacePaths = Entries(workspacePaths, nameof(workspacePaths));
    }

    public bool IsEmpty => objectPaths.Length == 0 && workspacePaths.Length == 0;
    public int Selected { get; private set; }
    public int LeftOut { get; private set; }
    /// <summary>False when the name or path of a mapping could not be read, so the selection may lack an object.</summary>
    public bool Complete => unresolved.Count == 0;
    public string[] Unmatched => objectPaths.Where(entry => !matched.Contains("o" + entry))
        .Concat(workspacePaths.Where(entry => !matched.Contains("w" + entry))).ToArray();

    /// <summary>Selects one mapping. A reader is called only for a list that has entries; it returns null when TIA Portal does not give the name
    /// or path. Such a mapping is neither selected nor left out: the reply names it.</summary>
    public bool Select(Func<IReadOnlyList<string>?> objectNames, Func<IReadOnlyList<string>?> workspaceNames, Func<string> label)
    {
        bool? byObject = Matches(objectPaths, "o", objectNames), byFile = Matches(workspacePaths, "w", workspaceNames);
        bool selected = byObject == true || byFile == true;
        if (selected) Selected++;
        else if (byObject == null || byFile == null) unresolved.Add(label());
        else LeftOut++;
        return selected;
    }

    /// <summary>A filter that selects nothing is refused before the operation; it never becomes a full run.</summary>
    public void RequireSelection()
    {
        if (Selected > 0) return;
        string parameter = objectPaths.Length > 0 ? nameof(objectPaths) : nameof(workspacePaths);
        if (unresolved.Count > 0)
            throw AdapterPreconditionException.Failed("The filter selects no mapped object." + UncheckedSummary, UncheckedCondition, parameter);
        throw AdapterPreconditionException.NotFound("The filter matches none of the " + LeftOut + " mapped object(s): " + string.Join(", ", Unmatched) + "."
            + (examples.Count == 0 ? "" : " Mapped objects are, for example: " + string.Join(", ", examples) + "."), parameter);
    }

    public string Summary => " Filter: " + Selected + " mapped object(s) selected, " + LeftOut + " left out."
        + (Unmatched.Length == 0 ? "" : " No mapped object matches: " + string.Join(", ", Unmatched) + ".") + UncheckedSummary;

    private string UncheckedSummary => unresolved.Count == 0 ? "" : " " + unresolved.Count + " mapped object(s) could not be checked against the filter: "
        + string.Join(", ", unresolved.Take(NamesInSummary))
        + (unresolved.Count > NamesInSummary ? " and " + (unresolved.Count - NamesInSummary) + " more" : "")
        + ". TIA Portal did not give the name or path.";

    public Dictionary<string, object?> Evidence() => new Dictionary<string, object?> { ["objectPaths"] = objectPaths,
        ["workspacePaths"] = workspacePaths, ["selected"] = Selected, ["leftOut"] = LeftOut, ["unmatched"] = Unmatched,
        ["unchecked"] = unresolved.ToArray() };

    // Null: the names of this mapping are unknown.
    private bool? Matches(string[] entries, string list, Func<IReadOnlyList<string>?> read)
    {
        if (entries.Length == 0) return false;
        if (read() is not { } values) return null;
        var names = values.Select(Normalize).ToArray();
        // The last name is the form that the tool description recommends.
        if (examples.Count < Examples && names.Length > 0) examples.Add(names[names.Length - 1]);
        var hits = entries.Where(entry => names.Any(name => Like(entry, name) || Like(entry + "/*", name))).ToArray();
        foreach (string entry in hits) matched.Add(list + entry);
        return hits.Length > 0;
    }

    private static string[] Entries(string[]? values, string parameter)
    {
        if (values == null) return Array.Empty<string>();
        if (values.Length > MaximumEntries) throw new ArgumentException(parameter + " accepts at most " + MaximumEntries + " entries.", parameter);
        var entries = values.Select(value => Normalize(value ?? "")).ToArray();
        if (entries.Any(entry => entry.Length == 0)) throw new ArgumentException(parameter + " must not contain an empty entry.", parameter);
        return entries.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string Normalize(string path) => path.Trim().Replace('\\', '/').Trim('/');

    // * stands for any characters, also across folders.
    private static bool Like(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, resume = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*') { star = p++; resume = t; }
            else if (p < pattern.Length && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])) { p++; t++; }
            else if (star >= 0) { p = star + 1; t = ++resume; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
