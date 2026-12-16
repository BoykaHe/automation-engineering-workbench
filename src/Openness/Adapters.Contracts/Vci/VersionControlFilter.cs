using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcp.Adapters.Contracts;

/// <summary>Selects the mappings of a status or synchronize call before any native comparison. An object is selected when an entry of
/// either list matches it: the whole name or path, a folder above it, or * for any characters. Case is ignored, as for workspace names.</summary>
public sealed class VersionControlFilter
{
    public const int MaximumEntries = 100;
    private const int Examples = 3;
    private readonly string[] objectPaths, workspacePaths;
    private readonly HashSet<string> matched = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<string> examples = new List<string>();

    public VersionControlFilter(string[]? objectPaths, string[]? workspacePaths)
    {
        this.objectPaths = Entries(objectPaths, nameof(objectPaths));
        this.workspacePaths = Entries(workspacePaths, nameof(workspacePaths));
    }

    public bool IsEmpty => objectPaths.Length == 0 && workspacePaths.Length == 0;
    public int Selected { get; private set; }
    public int LeftOut { get; private set; }
    public string[] Unmatched => objectPaths.Where(entry => !matched.Contains("o" + entry))
        .Concat(workspacePaths.Where(entry => !matched.Contains("w" + entry))).ToArray();

    /// <summary>The names are read only for a list that has entries.</summary>
    public bool Select(Func<IReadOnlyList<string>> objectNames, Func<IReadOnlyList<string>> workspaceNames)
    {
        bool selected = Matches(objectPaths, "o", objectNames) | Matches(workspacePaths, "w", workspaceNames);
        if (selected) Selected++; else LeftOut++;
        return selected;
    }

    /// <summary>A filter that selects nothing is refused before the operation; it never becomes a full run.</summary>
    public void RequireSelection()
    {
        if (Selected > 0) return;
        throw AdapterPreconditionException.NotFound("The filter matches none of the " + LeftOut + " mapped object(s): " + string.Join(", ", Unmatched) + "."
            + (examples.Count == 0 ? "" : " Mapped objects are, for example: " + string.Join(", ", examples) + "."),
            objectPaths.Length > 0 ? nameof(objectPaths) : nameof(workspacePaths));
    }

    public string Summary => " Filter: " + Selected + " mapped object(s) selected, " + LeftOut + " left out."
        + (Unmatched.Length == 0 ? "" : " No mapped object matches: " + string.Join(", ", Unmatched) + ".");

    public Dictionary<string, object?> Evidence() => new Dictionary<string, object?> { ["objectPaths"] = objectPaths,
        ["workspacePaths"] = workspacePaths, ["selected"] = Selected, ["leftOut"] = LeftOut, ["unmatched"] = Unmatched };

    private bool Matches(string[] entries, string list, Func<IReadOnlyList<string>> read)
    {
        if (entries.Length == 0) return false;
        var names = read().Select(Normalize).ToArray();
        // The last name is the form that the tool description recommends.
        if (examples.Count < Examples && names.Length > 0) examples.Add(names[names.Length - 1]);
        bool any = false;
        foreach (string entry in entries.Where(entry => names.Any(name => Like(entry, name) || Like(entry + "/*", name))))
            { matched.Add(list + entry); any = true; }
        return any;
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
