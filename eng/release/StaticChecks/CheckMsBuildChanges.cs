using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.ReleaseTool;

// MSBuild and analyzer loosening: conditions added to test compile items or imports, and analyzer settings turned down.
internal static class CheckMsBuildChanges
{
    private static readonly string[] Severities = ["none", "silent", "suggestion", "warning", "error"];
    private static readonly string[] Modes = ["none", "minimum", "default", "recommended", "all"];

    // coverage (analyzer-coverage rule): new files compare against an empty document, added severity keys are checked against
    // strongest (the merge-base configurations), and the CheckAnalyzerCoverage properties and ImportGroup conditions apply.
    internal static void Scan(CheckChange change, bool testScope, List<ReviewFinding> findings, bool coverage = false,
        AnalyzerBase? inherited = null)
    {
        if (change.After == null || change.Before == null && !coverage) return;
        string name = Path.GetFileName(change.Path);
        bool config = name == ".editorconfig" || name.EndsWith(".globalconfig", StringComparison.Ordinal);
        if (config && change.Before != null) EditorConfig(change, findings);
        if (config && coverage) CheckAnalyzerCoverage.AddedKeys(change, (inherited ?? AnalyzerBase.Empty).Severities, findings);
        if (Path.GetExtension(change.Path) is not (".csproj" or ".props" or ".targets")) return;
        XDocument before, after;
        try { (before, after) = (XDocument.Parse(change.Before ?? "<Project />"), XDocument.Parse(change.After)); }
        catch (System.Xml.XmlException) /* swallow(parse-fallback): an unparsable project file has no settings to compare. */ { return; }
        if (testScope) Conditions(change, before, after, findings, coverage);
        Properties(change, before, after, findings);
        if (coverage) CheckAnalyzerCoverage.Properties(change, before, after, findings);
        if (coverage && change.Before == null) CheckAnalyzerCoverage.Inherited(change, after, inherited ?? AnalyzerBase.Empty, findings);
    }

    // Compile items keyed by kind and value, imports by project; the condition is the item's own plus its ItemGroup's (with
    // importGroups also an Import's ImportGroup's).
    private static Dictionary<string, string> Conditioned(XDocument document, bool importGroups)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in document.Descendants().Where(element => element.Name.LocalName is "Compile" or "Import"))
        {
            var attribute = element.Attributes().FirstOrDefault(each => each.Name.LocalName is "Include" or "Remove" or "Update" or "Project");
            if (attribute == null) continue;
            string key = element.Name.LocalName + "/" + attribute.Name.LocalName + "=" + attribute.Value;
            string condition = ((string?)element.Attribute("Condition") ?? "").Trim() + " | " +
                (element.Name.LocalName == "Compile" || importGroups && element.Parent?.Name.LocalName == "ImportGroup"
                    ? ((string?)element.Parent?.Attribute("Condition") ?? "").Trim() : "");
            map[key] = map.TryGetValue(key, out var known) ? known + " ; " + condition : condition;
        }
        return map;
    }

    private static void Conditions(CheckChange change, XDocument before, XDocument after, List<ReviewFinding> findings, bool importGroups)
    {
        var old = Conditioned(before, importGroups);
        foreach (var (key, condition) in Conditioned(after, importGroups))
        {
            if (!old.TryGetValue(key, out var previous) || previous == condition || condition.Replace(" | ", "").Replace(" ; ", "").Length == 0) continue;
            findings.Add(new(change.Path, "test-excluded", "condition:" + CheckLoosening.Hash(key + "\n" + previous + "\n" + condition),
                $"Condition added or changed on {key}: [{previous}] -> [{condition}]"));
        }
    }

    private static IEnumerable<string> Values(XDocument document, string property) => document.Descendants()
        .Where(element => element.Name.LocalName == property).Select(element => element.Value.Trim());

    private static string? Last(XDocument document, string property) =>
        document.Descendants().LastOrDefault(element => element.Name.LocalName == property)?.Value.Trim();

    private static void Properties(CheckChange change, XDocument before, XDocument after, List<ReviewFinding> findings)
    {
        void Add(string key, string? previous, string? current) => findings.Add(new(change.Path, "analyzer-loosened",
            $"{change.Path}:{key}:{previous ?? "<unset>"}->{current ?? "<unset>"}", $"Analyzer setting loosened: {key} {previous} -> {current}"));
        foreach (string list in new[] { "NoWarn", "WarningsNotAsErrors" })
        {
            HashSet<string> Ids(XDocument document) => Values(document, list)
                .SelectMany(value => value.Split([';', ','], StringSplitOptions.TrimEntries))
                .Where(id => id.Length != 0 && !id.Contains("$(", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var old = Ids(before);
            foreach (string id in Ids(after).Where(id => !old.Contains(id)).Order(StringComparer.Ordinal))
                Add(list + "/" + id, "absent", "present");
        }
        static bool True(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        string? oldErrors = Last(before, "TreatWarningsAsErrors"), newErrors = Last(after, "TreatWarningsAsErrors");
        if (True(oldErrors) && !True(newErrors)) Add("TreatWarningsAsErrors", oldErrors, newErrors);
        foreach (string flag in new[] { "RunAnalyzers", "EnableNETAnalyzers" })
        {
            string? old = Last(before, flag), current = Last(after, flag);
            if (string.Equals(current, "false", StringComparison.OrdinalIgnoreCase) && !string.Equals(old, "false", StringComparison.OrdinalIgnoreCase))
                Add(flag, old, current);
        }
        string? oldLevel = Last(before, "AnalysisLevel"), newLevel = Last(after, "AnalysisLevel");
        if (oldLevel != null && newLevel != oldLevel && Level(newLevel) < Level(oldLevel) ||
            oldLevel != null && Mode(newLevel?.Split('-').ElementAtOrDefault(1)) < Mode(oldLevel.Split('-').ElementAtOrDefault(1)))
            Add("AnalysisLevel", oldLevel, newLevel);
        string? oldMode = Last(before, "AnalysisMode"), newMode = Last(after, "AnalysisMode");
        if (oldMode != null && Mode(newMode) < Mode(oldMode)) Add("AnalysisMode", oldMode, newMode);
    }

    // preview > latest > numeric versions; unset counts as the lowest.
    internal static double Level(string? value)
    {
        string level = (value ?? "").Split('-')[0].Trim().ToLowerInvariant();
        return level switch
        {
            "preview" => 1e6 + 1,
            "latest" => 1e6,
            _ => double.TryParse(level, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                out double number) ? number : -1
        };
    }

    // Unset or unknown modes count as default.
    private static int Mode(string? value) =>
        Array.IndexOf(Modes, value?.Trim().ToLowerInvariant()) is var index and >= 0 ? index : Array.IndexOf(Modes, "default");

    internal static Dictionary<string, string> Settings(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string section = "";
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line.StartsWith('[')) { section = line; continue; }
            var match = Regex.Match(line, @"^(dotnet_diagnostic\.[^.\s=]+\.severity|dotnet_analyzer_diagnostic\.[^\s=]*severity)\s*=\s*([A-Za-z]+)",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (match.Success) map[section + match.Groups[1].Value.ToLowerInvariant()] = match.Groups[2].Value.ToLowerInvariant();
        }
        return map;
    }

    private static void EditorConfig(CheckChange change, List<ReviewFinding> findings)
    {
        var after = Settings(change.After!);
        foreach (var (key, severity) in Settings(change.Before!))
        {
            int old = Array.IndexOf(Severities, severity);
            string? current = after.GetValueOrDefault(key);
            bool loosened = current == null ? severity is "error" or "warning" : Array.IndexOf(Severities, current) < old;
            if (loosened)
                findings.Add(new(change.Path, "analyzer-loosened", $"{change.Path}:{key}:{severity}->{current ?? "<removed>"}",
                    $"Analyzer severity loosened: {key} {severity} -> {current ?? "<removed>"}"));
        }
    }
}
