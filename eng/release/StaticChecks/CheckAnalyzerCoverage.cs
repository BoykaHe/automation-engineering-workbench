using System.Xml.Linq;

namespace TiaMcp.ReleaseTool;

// Merge-base analyzer settings: strongest severity per diagnostic key over .editorconfig/.globalconfig files, the values of
// the analyzer MSBuild properties over .props/.targets files, and the paths of those files.
internal sealed record AnalyzerBase(Dictionary<string, int> Severities, Dictionary<string, string[]> Properties, HashSet<string> Files)
{
    internal static readonly AnalyzerBase Empty = new(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal));

    internal static bool Config(string path) => Path.GetFileName(path) == ".editorconfig" || path.EndsWith(".globalconfig", StringComparison.Ordinal);

    internal static bool Relevant(string path) => Config(path) || Path.GetExtension(path) is ".props" or ".targets";

    internal static AnalyzerBase From(IEnumerable<(string Path, string Text)> files)
    {
        var rows = files.ToArray();
        var properties = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (path, text) in rows.Where(row => !Config(row.Path)))
        {
            XDocument document;
            try { document = XDocument.Parse(text); }
            catch (System.Xml.XmlException) /* swallow(parse-fallback): an unparsable project file sets nothing. */ { continue; }
            foreach (var element in document.Descendants().Where(element =>
                element.Name.LocalName is "TreatWarningsAsErrors" or "EnforceCodeStyleInBuild" or "AnalysisLevel"))
            {
                if (!properties.TryGetValue(element.Name.LocalName, out var values)) properties[element.Name.LocalName] = values = [];
                values.Add(element.Value.Trim());
            }
        }
        return new(CheckAnalyzerCoverage.Strongest(rows.Where(row => Config(row.Path)).Select(row => row.Text)),
            properties.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal),
            rows.Select(row => row.Path).ToHashSet(StringComparer.Ordinal));
    }
}

// Analyzer coverage beyond CheckMsBuildChanges: severity keys added at none/silent or below the same key in a merge-base
// configuration, WarningsAsErrors ids removed, EnforceCodeStyleInBuild turned off, conditions on analyzer properties,
// GlobalAnalyzerConfigFiles added (analyzer-loosened), and source suppressions added (analyzer-suppressed). New files compare
// against an empty document (CheckMsBuildChanges.Scan with coverage).
internal static class CheckAnalyzerCoverage
{
    private static readonly string[] Severities = ["none", "silent", "suggestion", "warning", "error"];
    private static readonly string[] Guarded = ["TreatWarningsAsErrors", "WarningsAsErrors", "EnforceCodeStyleInBuild", "AnalysisLevel",
        "AnalysisMode", "RunAnalyzers", "EnableNETAnalyzers"];

    // Section-qualified keys of one configuration text: [section]key -> severity.
    internal static Dictionary<string, string> Keys(string text) => CheckMsBuildChanges.Settings(text);

    // Strongest severity per diagnostic key (section stripped) over configuration texts.
    internal static Dictionary<string, int> Strongest(IEnumerable<string> texts)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, severity) in texts.SelectMany(Keys))
        {
            string bare = Bare(key);
            map[bare] = Math.Max(map.GetValueOrDefault(bare, -1), Array.IndexOf(Severities, severity));
        }
        return map;
    }

    private static string Bare(string key) => key.StartsWith('[') ? key[(key.IndexOf(']') + 1)..] : key;

    internal static void AddedKeys(CheckChange change, IReadOnlyDictionary<string, int> strongest, List<ReviewFinding> findings)
    {
        // A new root configuration under src/ or tests/ stops every setting of the configurations above it.
        if (change.Before == null && (change.Path.StartsWith("src/", StringComparison.Ordinal) || change.Path.StartsWith("tests/", StringComparison.Ordinal)) &&
            change.After!.Split('\n').Select(line => line.Trim()).TakeWhile(line => !line.StartsWith('['))
                .Any(line => System.Text.RegularExpressions.Regex.IsMatch(line, @"^root\s*=\s*true$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
            findings.Add(new(change.Path, "analyzer-loosened", $"{change.Path}:root:<unset>->true",
                "New root configuration below the repository root: " + change.Path));
        var before = Keys(change.Before ?? "");
        foreach (var (key, severity) in Keys(change.After!).Where(row => !before.ContainsKey(row.Key)))
        {
            int level = Array.IndexOf(Severities, severity);
            if (severity is not ("none" or "silent") && !(strongest.TryGetValue(Bare(key), out int base_) && level < base_)) continue;
            findings.Add(new(change.Path, "analyzer-loosened", $"{change.Path}:{key}:<unset>->{severity}",
                $"Analyzer severity key added below the merge-base setting or at {severity}: {key} = {severity}"));
        }
    }

    internal static void Properties(CheckChange change, XDocument before, XDocument after, List<ReviewFinding> findings)
    {
        void Add(string key, string? previous, string? current, string message) => findings.Add(new(change.Path, "analyzer-loosened",
            $"{change.Path}:{key}:{previous ?? "<unset>"}->{current ?? "<unset>"}", message));
        HashSet<string> Ids(XDocument document) => document.Descendants().Where(element => element.Name.LocalName == "WarningsAsErrors")
            .SelectMany(element => element.Value.Split([';', ','], StringSplitOptions.TrimEntries))
            .Where(id => id.Length != 0 && !id.Contains("$(", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = Ids(after);
        foreach (string id in Ids(before).Where(id => !now.Contains(id)).Order(StringComparer.Ordinal))
            Add("WarningsAsErrors/" + id, "present", "absent", "Id removed from WarningsAsErrors: " + id);
        static string? Last(XDocument document, string name) =>
            document.Descendants().LastOrDefault(element => element.Name.LocalName == name)?.Value.Trim();
        string? oldStyle = Last(before, "EnforceCodeStyleInBuild"), newStyle = Last(after, "EnforceCodeStyleInBuild");
        if (string.Equals(oldStyle, "true", StringComparison.OrdinalIgnoreCase) && !string.Equals(newStyle, "true", StringComparison.OrdinalIgnoreCase))
            Add("EnforceCodeStyleInBuild", oldStyle, newStyle, $"EnforceCodeStyleInBuild turned off: {oldStyle} -> {newStyle ?? "<unset>"}");
        // Conditions of each analyzer property occurrence (its own plus its PropertyGroup's), paired by name and order.
        ILookup<string, string> Conditions(XDocument document) => document.Descendants().Where(element => Guarded.Contains(element.Name.LocalName))
            .ToLookup(element => element.Name.LocalName, element => (((string?)element.Attribute("Condition") ?? "").Trim() + " | " +
                ((string?)element.Parent?.Attribute("Condition") ?? "").Trim()), StringComparer.Ordinal);
        var newConditions = Conditions(after);
        foreach (var group in Conditions(before))
        foreach (var (previous, current) in group.Zip(newConditions[group.Key]))
            if (previous != current && current != " | ")
                Add("condition/" + group.Key + "/" + CheckLoosening.Hash(previous + "\n" + current), previous, current,
                    $"Condition added or changed on {group.Key}: [{previous}] -> [{current}]");
        static string[] Configs(XDocument document) => document.Descendants().Where(element => element.Name.LocalName == "GlobalAnalyzerConfigFiles")
            .Select(element => ((string?)element.Attribute("Include") ?? "").Trim()).ToArray();
        var known = Configs(before).ToHashSet(StringComparer.Ordinal);
        foreach (string config in Configs(after).Where(config => !known.Contains(config)))
            Add("GlobalAnalyzerConfigFiles/" + config, null, "added", "GlobalAnalyzerConfigFiles item added: " + config);
    }

    // A new MSBuild file: settings below the merge-base value of any .props/.targets file (the inherited value), and a new
    // Directory.Build.props/.targets that does not import the one above it.
    internal static void Inherited(CheckChange change, XDocument after, AnalyzerBase inherited, List<ReviewFinding> findings)
    {
        void Add(string key, string previous, string current, string message) => findings.Add(new(change.Path, "analyzer-loosened",
            $"{change.Path}:{key}:{previous}->{current}", message));
        static bool True(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        foreach (string flag in new[] { "TreatWarningsAsErrors", "EnforceCodeStyleInBuild" })
            foreach (var element in after.Descendants().Where(element => element.Name.LocalName == flag && !True(element.Value.Trim())))
                if (inherited.Properties.GetValueOrDefault(flag)?.Any(True) == true)
                    Add(flag, "true", element.Value.Trim(), $"New MSBuild file turns {flag} off: {element.Value.Trim()}");
        var levels = inherited.Properties.GetValueOrDefault("AnalysisLevel") ?? [];
        foreach (var element in after.Descendants().Where(element => element.Name.LocalName == "AnalysisLevel"))
        {
            string value = element.Value.Trim();
            string? stronger = levels.Where(level => CheckMsBuildChanges.Level(level) > CheckMsBuildChanges.Level(value))
                .OrderByDescending(CheckMsBuildChanges.Level).FirstOrDefault();
            if (stronger != null) Add("AnalysisLevel", stronger, value, $"New MSBuild file lowers AnalysisLevel: {stronger} -> {value}");
        }
        string name = Path.GetFileName(change.Path);
        if (name is not ("Directory.Build.props" or "Directory.Build.targets")) return;
        bool parent = inherited.Files.Any(file => Path.GetFileName(file) == name && file != change.Path &&
            change.Path.StartsWith(file[..^name.Length], StringComparison.Ordinal));
        bool imports = after.Descendants().Where(element => element.Name.LocalName == "Import")
            .Any(element => ((string?)element.Attribute("Project") ?? "").Contains("GetPathOfFileAbove", StringComparison.Ordinal) ||
                ((string?)element.Attribute("Project") ?? "").Contains(name, StringComparison.Ordinal));
        if (parent && !imports)
            Add("parent-import", "<unset>", "missing", "New " + name + " does not import the " + name + " above it");
    }

    // Added #pragma warning disable ids (a multiset per file and id) and added [SuppressMessage]/[UnconditionalSuppressMessage].
    internal static void Suppressions(CheckChange change, List<ReviewFinding> findings)
    {
        if (change.After == null || !change.Path.EndsWith(".cs", StringComparison.Ordinal) ||
            !(change.Path.StartsWith("src/", StringComparison.Ordinal) || change.Path.StartsWith("tests/", StringComparison.Ordinal) ||
              change.Path.StartsWith("eng/", StringComparison.Ordinal))) return;
        // Directive trivia of the parsed text, so #pragma lines inside string literals do not count.
        static Dictionary<string, int> Pragmas(string text) => CheckLoosening.Parse(text)
            .DescendantTrivia(descendIntoTrivia: true).Select(trivia => trivia.GetStructure())
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.PragmaWarningDirectiveTriviaSyntax>()
            .Where(pragma => pragma.DisableOrRestoreKeyword.ValueText == "disable")
            .SelectMany(pragma => pragma.ErrorCodes.Count == 0 ? ["all"] : pragma.ErrorCodes.Select(code => code.ToString().Trim()))
            .CountBy(id => id).ToDictionary(StringComparer.Ordinal);
        var old = Pragmas(change.Before ?? "");
        foreach (var (id, count) in Pragmas(change.After).OrderBy(row => row.Key, StringComparer.Ordinal))
            for (int occurrence = old.GetValueOrDefault(id) + 1; occurrence <= count; occurrence++)
                findings.Add(new(change.Path, "analyzer-suppressed", $"{change.Path}:pragma:{id}:{occurrence}", "#pragma warning disable added: " + id));
        var previous = Attributes(change.Before ?? "").ToHashSet();
        foreach (var (id, target) in Attributes(change.After).Where(row => !previous.Contains(row)).Distinct())
            findings.Add(new(change.Path, "analyzer-suppressed", $"{change.Path}:suppress:{id.Split(':')[0]}:{CheckLoosening.Hash(target)}",
                "Suppression attribute added: " + id + " on " + target));
    }

    private static IEnumerable<(string Id, string Target)> Attributes(string text)
    {
        if (!text.Contains("SuppressMessage", StringComparison.Ordinal)) yield break;
        foreach (var attribute in CheckLoosening.Parse(text).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax>()
            .Where(attribute => attribute.Name.ToString().Split('.').Last() is "SuppressMessage" or "SuppressMessageAttribute" or
                "UnconditionalSuppressMessage" or "UnconditionalSuppressMessageAttribute"))
        {
            var arguments = attribute.ArgumentList?.Arguments.ToArray() ?? [];
            string id = arguments.Where(argument => argument.NameEquals == null && argument.NameColon == null).Skip(1)
                .Select(argument => argument.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax literal
                    ? literal.Token.ValueText : argument.Expression.ToString()).FirstOrDefault() ?? "";
            string target = arguments.Where(argument => argument.NameEquals?.Name.Identifier.ValueText is "Target" or "Scope")
                .Select(CheckLoosening.Tokens).FirstOrDefault() ?? CheckLoosening.ContainingType(attribute) + "/" +
                attribute.Parent?.Parent switch
                {
                    Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
                    Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax method => method.Identifier.ValueText,
                    Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax property => property.Identifier.ValueText,
                    Microsoft.CodeAnalysis.CSharp.Syntax.BaseFieldDeclarationSyntax field =>
                        string.Join(",", field.Declaration.Variables.Select(variable => variable.Identifier.ValueText)),
                    Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText + ".ctor",
                    _ => ""
                };
            yield return (id, target);
        }
    }
}
