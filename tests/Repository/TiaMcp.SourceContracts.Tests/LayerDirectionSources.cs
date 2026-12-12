using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.BuildCommon;
using Xunit;
using Xunit.Abstractions;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-LAYER-1 (ADR 0056, ARCH-6E-DEP option A, lead decision 2026-12-12): the allowed reference directions between the six source
// folders. Every tracked src/**/*.csproj belongs to the layer named by its first folder under src/; the Siemens-free and JSON-free
// contract assembly src/Openness/Adapters.Contracts is its own unit "Contracts", the only part of Openness that Core may use.
// An edge is a ProjectReference to a project under src/, or a Compile item (also one fed through another item type such as
// @(AdapterSource), or one defined in an imported .props/.targets or Directory.Build.props) whose file lies in another unit.
// The project files are read statically and every configuration counts: conditions are ignored, all Choose branches are read and
// a property keeps every distinct value it is given; properties and imports are evaluated before items, as in MSBuild. Relative
// item paths resolve against the project directory, imports against the importing file. Whatever the reader cannot follow (an
// unresolved property, a missing import, an unknown element, a source item inside a Target) fails the contract instead of being
// skipped. Edges inside one unit are always allowed; references to third_party/ and eng/ are not layer edges. tests/ is not
// layered: test projects may link and reference any source.
public sealed class LayerDirectionSources(ITestOutputHelper output)
{
    private const string ContractsFolder = "src/Openness/Adapters.Contracts/";

    // Intended direction: who may depend on whom, besides itself.
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["Core"] = ["Contracts"],
        ["Contracts"] = [],
        ["Channels"] = ["Core", "Contracts"],
        ["Openness"] = ["Core", "Contracts", "Channels"],
        ["Host"] = ["Core", "Contracts", "Channels"],
        ["Workbench"] = ["Core", "Contracts", "Channels"],
        ["Tooling"] = ["Core"],
    };

    private sealed record LayerException(string From, string Kind, string Target, string Plan, string Reason);

    // Current edges against the intended direction; each must still exist and still violate the matrix. ARCH-LAYER-2 gives the
    // files a proper home and drops these entries.
    private const string Launcher = "src/Tooling/PluginLauncher/TiaMcp.PluginLauncher.csproj";
    private const string Contracts = ContractsFolder + "TiaMcp.Adapters.Contracts.csproj";
    private const string FoundationHost = "src/Host/FoundationHost/TiaMcp.FoundationHost.csproj";
    private const string LauncherReason =
        "The plugin launcher is a standalone net10.0 exe without project references; it compiles the Workbench release selection and "
        + "Openness locator so the plugin and the Workbench pick the same TIA release.";

    private static readonly LayerException[] Exceptions =
    [
        new(Launcher, "Compile", ContractsFolder + "Releases/OpennessApi.AssemblyIdentity.cs", "ARCH-LAYER-2",
            "The launcher maps the selected release to its Openness assembly identity without loading the contract assembly."),
        new(Launcher, "Compile", "src/Workbench/Core/Environment/WorkbenchReleaseSelection.cs", "ARCH-LAYER-2", LauncherReason),
        new(Launcher, "Compile", "src/Workbench/Core/Environment/OpennessLocator.cs", "ARCH-LAYER-2", LauncherReason),
        new(Launcher, "Compile", "src/Workbench/Contracts/Models/OpennessInstallation.cs", "ARCH-LAYER-2", LauncherReason),
        new(Contracts, "ProjectReference", "src/Core/Security/TiaMcp.Core.Security.csproj", "ARCH-LAYER-2",
            "NativeFailureText redacts native failure text with the SensitiveNames vocabulary of Core.Security."),
        new(Contracts, "Compile", "src/Core/Logic/ModelContextProtocol/Builders/PlcDeclarationXmlFormat.cs", "ARCH-LAYER-2",
            "Misplaced file: it lives in Core/Logic, but Logic compiles it out and only the contract assembly builds it."),
        new(FoundationHost, "Compile", "src/Openness/Adapters/Native/Session/MutationIdentityPolicy.cs", "ARCH-LAYER-2",
            "The host checks the project identity before a mutation with the policy the adapter applies; the file lives in the adapter."),
        new(FoundationHost, "Compile", "src/Openness/PlcWorker/WorkerOperations.cs", "ARCH-LAYER-2",
            "The host classifies and routes worker operations with the worker's own operation and facade table."),
        new(FoundationHost, "Compile", "src/Openness/PlcWorker/WorkerLaunchOptions.cs", "ARCH-LAYER-2",
            "The host builds the worker command line with the worker's own launch options."),
    ];

    private sealed record Edge(string From, string Kind, string Target)
    {
        public string FromUnit => Unit(From)!;
        public string TargetUnit => Unit(Target)!;
    }

    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static readonly Lazy<Graph> Measured = new(() => Graph.Read(Root));

    [Fact]
    public void Every_source_project_is_read_completely()
    {
        var graph = Measured.Value;
        Assert.NotEmpty(graph.Projects);
        Assert.True(graph.Unresolved.Count == 0, "Project file parts the layer reader cannot follow:\n" + string.Join('\n', graph.Unresolved));
        Assert.All(graph.Projects, project => Assert.True(Allowed.ContainsKey(Unit(project) ?? ""), project));
        Assert.Contains(graph.Edges, edge => edge.Kind == "ProjectReference");
        Assert.Contains(graph.Edges, edge => edge.Kind == "Compile");
    }

    [Fact]
    public void Every_cross_layer_edge_follows_the_allowed_direction_or_a_listed_exception()
    {
        var graph = Measured.Value;
        output.WriteLine(Table(graph.Edges));
        var violations = graph.Edges.Where(edge => Violates(edge) && !Listed(edge))
            .Select(edge => $"{edge.From} -[{edge.Kind}]-> {edge.Target} ({edge.FromUnit} -> {edge.TargetUnit})").ToArray();
        Assert.True(violations.Length == 0, "Reference against the allowed layer direction:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void Every_exception_names_a_current_edge_against_the_direction()
    {
        var violating = Measured.Value.Edges.Where(Violates).Select(edge => (edge.From, edge.Kind, edge.Target)).ToHashSet();
        var stale = Exceptions.Where(entry => !violating.Contains((entry.From, entry.Kind, entry.Target)))
            .Select(entry => $"{entry.From} -[{entry.Kind}]-> {entry.Target}").ToArray();
        Assert.True(stale.Length == 0, "Stale layer exception (edge gone or now allowed):\n" + string.Join('\n', stale));
        Assert.Equal(Exceptions.Length, Exceptions.Select(entry => (entry.From, entry.Kind, entry.Target)).Distinct().Count());
    }

    [Fact]
    public void Every_exception_carries_a_reason_and_a_plan_row()
    {
        var plan = Repository.ReadSource(Path.Combine(Root, "docs/plan/plan.md"));
        Assert.All(Exceptions, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason), entry.Target);
            Assert.Contains("\n| " + entry.Plan + " |", plan, StringComparison.Ordinal);
        });
    }

    private static bool Listed(Edge edge) =>
        Exceptions.Any(entry => entry.From == edge.From && entry.Kind == edge.Kind && entry.Target == edge.Target);

    private static bool Violates(Edge edge) =>
        edge.FromUnit != edge.TargetUnit && !Allowed[edge.FromUnit].Contains(edge.TargetUnit, StringComparer.Ordinal);

    private static string? Unit(string path)
    {
        if (path.StartsWith(ContractsFolder, StringComparison.Ordinal)) return "Contracts";
        var parts = path.Split('/');
        return parts.Length > 2 && parts[0] == "src" ? parts[1] : null;
    }

    private static string Table(IEnumerable<Edge> edges)
    {
        var builder = new StringBuilder("| From | To | Kind | Count | Direction |\n|---|---|---|---:|---|\n");
        foreach (var row in edges.GroupBy(edge => (edge.From, To: edge.Kind == "Compile" ? Folder(edge.Target) : edge.Target, edge.Kind))
            .OrderBy(group => group.Key.From, StringComparer.Ordinal).ThenBy(group => group.Key.Kind, StringComparer.Ordinal)
            .ThenBy(group => group.Key.To, StringComparer.Ordinal))
        {
            var first = row.First();
            var direction = !row.Any(Violates) ? first.FromUnit == first.TargetUnit ? "same layer" : "allowed"
                : row.All(Listed) ? "listed exception" : "VIOLATION";
            builder.Append($"| {row.Key.From} ({first.FromUnit}) | {row.Key.To} ({first.TargetUnit}) | {row.Key.Kind} | {row.Count()} ");
            builder.Append($"| {direction} |\n");
        }
        return builder.ToString();
    }

    private static string Folder(string path) =>
        path.StartsWith(ContractsFolder, StringComparison.Ordinal) ? ContractsFolder.TrimEnd('/') : string.Join('/', path.Split('/').Take(3));

    // Static reader of the project files: enough MSBuild to follow imports, properties, item references and globs.
    private sealed class Graph
    {
        private const int MaximumValues = 32;
        private static readonly Regex Property = new(@"\$\(([A-Za-z_][A-Za-z0-9_]*)\)");
        private static readonly Regex ItemReference = new(@"^@\(([A-Za-z_][A-Za-z0-9_]*)\)$");

        private readonly string root;
        private readonly string[] tracked;
        private readonly HashSet<string> trackedSet;

        public List<string> Projects { get; } = [];
        public List<Edge> Edges { get; } = [];
        public List<string> Unresolved { get; } = [];

        private Graph(string root)
        {
            this.root = root.Replace('\\', '/').TrimEnd('/');
            tracked = Repository.GitFiles(root, "src").ToArray();
            trackedSet = tracked.ToHashSet(StringComparer.Ordinal);
        }

        public static Graph Read(string root)
        {
            var graph = new Graph(root);
            foreach (var project in graph.tracked.Where(path => path.EndsWith(".csproj", StringComparison.Ordinal)))
            {
                graph.Projects.Add(project);
                new ProjectReader(graph, project).Read();
            }
            return graph;
        }

        // One project: pass 1 reads properties and imports in file order, pass 2 evaluates the items with the final properties.
        private sealed class ProjectReader(Graph graph, string project)
        {
            private readonly string projectDirectory = graph.Full(project[..project.LastIndexOf('/')]);
            private readonly Dictionary<string, List<string>> properties = new(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> unbounded = new(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
            private readonly List<(XElement Item, string Directory)> pending = [];
            private readonly Dictionary<string, List<string>> items = new(StringComparer.OrdinalIgnoreCase);

            public void Read()
            {
                var file = graph.Full(project);
                visited.Add(file);
                var document = XDocument.Load(file).Root!;
                var sdk = document.Attribute("Sdk") is not null;
                if (sdk) ImportDirectoryBuild("Directory.Build.props", "ImportDirectoryBuildProps");
                ReadElements(document.Elements(), file);
                if (sdk) ImportDirectoryBuild("Directory.Build.targets", "ImportDirectoryBuildTargets");
                foreach (var (item, directory) in pending) AddItem(item, directory);

                var compiled = (items.GetValueOrDefault("Compile") ?? []).Select(graph.Relative).Distinct(StringComparer.Ordinal);
                foreach (var target in compiled.Where(target => Unit(target) is { } unit && unit != Unit(project)))
                    graph.Edges.Add(new Edge(project, "Compile", target));
                foreach (var target in (items.GetValueOrDefault("ProjectReference") ?? []).Select(graph.Relative))
                    if (Unit(target) is not null) graph.Edges.Add(new Edge(project, "ProjectReference", target));
            }

            private void ReadElements(IEnumerable<XElement> elements, string file)
            {
                var directory = file[..(file.LastIndexOf('/') + 1)];
                foreach (var element in elements)
                {
                    switch (element.Name.LocalName)
                    {
                        case "Import":
                            Import(element, file);
                            break;
                        case "ImportGroup":
                            ReadElements(element.Elements(), file);
                            break;
                        case "PropertyGroup":
                            foreach (var property in element.Elements()) SetProperty(property, directory);
                            break;
                        case "ItemGroup":
                            foreach (var item in element.Elements()) pending.Add((item, directory));
                            break;
                        case "Choose":
                            foreach (var branch in element.Elements())
                                if (branch.Name.LocalName is "When" or "Otherwise") ReadElements(branch.Elements(), file);
                                else Report($"unknown element {branch.Name.LocalName} in Choose", file);
                            break;
                        case "Target":
                            foreach (var source in element.Descendants().Where(node => node.Name.LocalName is "Compile" or "ProjectReference"))
                                Report($"{source.Name.LocalName} inside Target {(string?)element.Attribute("Name")}", file);
                            break;
                        default:
                            Report($"unknown element {element.Name.LocalName}", file);
                            break;
                    }
                }
            }

            private void Import(XElement element, string file)
            {
                var path = (string?)element.Attribute("Project") ?? "";
                if (element.Attribute("Sdk") is not null)
                {
                    if (path == "Sdk.props") ImportDirectoryBuild("Directory.Build.props", "ImportDirectoryBuildProps");
                    else if (path == "Sdk.targets") ImportDirectoryBuild("Directory.Build.targets", "ImportDirectoryBuildTargets");
                    return;
                }
                foreach (var value in Expand(path, file[..(file.LastIndexOf('/') + 1)]))
                {
                    var full = value.Contains("$(", StringComparison.Ordinal) ? null : Combine(file[..file.LastIndexOf('/')], value);
                    if (full is null || !File.Exists(full)) Report($"Import {value} is not resolved to an existing file", file);
                    else ReadFile(full);
                }
            }

            // An SDK project imports the nearest Directory.Build.props/.targets unless every value of the switch is false.
            private void ImportDirectoryBuild(string name, string switchProperty)
            {
                if (properties.TryGetValue(switchProperty, out var values)
                    && values.All(value => value.Equals("false", StringComparison.OrdinalIgnoreCase))) return;
                if (graph.Nearest(projectDirectory, name) is { } found) ReadFile(found);
            }

            private void ReadFile(string file)
            {
                if (visited.Add(file)) ReadElements(XDocument.Load(file).Root!.Elements(), file);
            }

            private void SetProperty(XElement property, string directory)
            {
                var name = property.Name.LocalName;
                if (unbounded.Contains(name)) return;
                var expanded = Expand(property.Value.Trim(), directory).ToArray();
                var values = properties.TryGetValue(name, out var existing) ? existing : properties[name] = [];
                foreach (var value in expanded.Where(value => !values.Contains(value, StringComparer.Ordinal))) values.Add(value);
                if (values.Count <= MaximumValues) return;
                unbounded.Add(name);
                properties.Remove(name);
            }

            // Compile and ProjectReference items keep resolved full paths; other item types keep their expanded includes (full
            // paths where they resolve) for @(Type) references. Remove compares in the same form for every item type.
            private void AddItem(XElement item, string directory)
            {
                var type = item.Name.LocalName;
                var list = items.TryGetValue(type, out var existing) ? existing : items[type] = [];
                if ((string?)item.Attribute("Remove") is { } remove)
                {
                    foreach (var part in Expand(remove, directory).SelectMany(Split))
                    {
                        var match = graph.Matcher(Combine(projectDirectory, part));
                        list.RemoveAll(entry => match(graph.Relative(entry)));
                    }
                    return;
                }
                if ((string?)item.Attribute("Include") is not { } include) return;
                foreach (var part in Expand(include, directory).SelectMany(Split))
                {
                    if (type is not ("Compile" or "ProjectReference"))
                        list.Add(part.Contains("$(", StringComparison.Ordinal) || part.Contains("@(", StringComparison.Ordinal)
                            ? part : Combine(projectDirectory, part));
                    else if (ItemReference.Match(part) is { Success: true } reference)
                        foreach (var referenced in (items.GetValueOrDefault(reference.Groups[1].Value) ?? []).ToArray()) Resolve(type, referenced, list);
                    else Resolve(type, part, list);
                }
            }

            private void Resolve(string type, string part, List<string> list)
            {
                if (part.Contains("$(", StringComparison.Ordinal) || part.Contains("@(", StringComparison.Ordinal))
                {
                    Report($"{type} {part} is not resolved", null);
                    return;
                }
                var full = Combine(projectDirectory, part);
                var relative = graph.Relative(full);
                if (relative == full)
                {
                    Report($"{type} {part} lies outside the repository", null);
                    return;
                }
                if (!relative.StartsWith("src/", StringComparison.Ordinal)) return;
                if (relative.Contains('*', StringComparison.Ordinal))
                {
                    var glob = graph.Matcher(full);
                    list.AddRange(graph.tracked.Where(path => glob(path)).Select(graph.Full));
                }
                else if (graph.trackedSet.Contains(relative)) list.Add(full);
                else Report($"{type} {part} is not a tracked file", null);
            }

            private void Report(string problem, string? file) =>
                graph.Unresolved.Add(file is null ? $"{project}: {problem}" : $"{project}: {problem} ({graph.Relative(file)})");

            // Every combination of the values of the properties used; unknown or unbounded properties stay as written.
            private IEnumerable<string> Expand(string value, string directory) => ExpandFrom(value, 0, directory).Distinct(StringComparer.Ordinal);

            private IEnumerable<string> ExpandFrom(string value, int start, string directory)
            {
                var match = Property.Match(value, start);
                while (match.Success && Values(match.Groups[1].Value, directory) is null) match = match.NextMatch();
                if (!match.Success)
                {
                    yield return value;
                    yield break;
                }
                foreach (var replacement in Values(match.Groups[1].Value, directory)!)
                {
                    var replaced = value[..match.Index] + replacement + value[(match.Index + match.Length)..];
                    foreach (var result in ExpandFrom(replaced, match.Index + replacement.Length, directory)) yield return result;
                }
            }

            private IReadOnlyList<string>? Values(string name, string directory) =>
                name.Equals("MSBuildThisFileDirectory", StringComparison.OrdinalIgnoreCase) ? [directory]
                : name.Equals("MSBuildProjectDirectory", StringComparison.OrdinalIgnoreCase) ? [projectDirectory]
                : properties.GetValueOrDefault(name)?.ToArray();
        }

        // Matches root-relative tracked paths against a full path that may hold * and ** wildcards; a trailing ** matches any depth.
        private Predicate<string> Matcher(string full)
        {
            var pattern = "^" + Regex.Escape(Relative(full)).Replace(@"\*\*/", "(?:.*/)?", StringComparison.Ordinal)
                .Replace(@"\*\*", ".*", StringComparison.Ordinal).Replace(@"\*", "[^/]*", StringComparison.Ordinal) + "$";
            var regex = new Regex(pattern);
            return path => regex.IsMatch(path);
        }

        private string? Nearest(string directory, string name)
        {
            for (var current = directory; current.Length >= root.Length; current = current[..current.LastIndexOf('/')])
            {
                var candidate = current + "/" + name;
                if (File.Exists(candidate)) return candidate;
                if (current.Length == root.Length) break;
            }
            return null;
        }

        private string Full(string relative) => root + "/" + relative;

        private string Relative(string full) =>
            full.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) ? full[(root.Length + 1)..] : full;

        private static IEnumerable<string> Split(string value) =>
            value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private static string Combine(string directory, string path)
        {
            path = path.Replace('\\', '/');
            var combined = Path.IsPathRooted(path) ? path : directory + "/" + path;
            var segments = new List<string>();
            foreach (var segment in combined.Split('/'))
            {
                if (segment is "" or "." && segments.Count > 0) continue;
                if (segment == ".." && segments.Count > 1) segments.RemoveAt(segments.Count - 1);
                else segments.Add(segment);
            }
            return string.Join('/', segments);
        }
    }
}
