using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// test-framework-changed: test attributes, data attributes, discoverers, test cases, runners and test frameworks declared in
// test sources decide whether and how a test runs (dynamic skips live there). A changed, deleted or added framework type, a
// paired test whose set of test attributes changed, and an added or changed TestFramework, CollectionBehavior or
// XunitTestCaseDiscoverer attribute are findings.
internal static class CheckTestFramework
{
    private static readonly string[] Roots = ["FactAttribute", "TheoryAttribute", "DataAttribute", "BeforeAfterTestAttribute",
        "IXunitTestCaseDiscoverer", "IXunitTestCase", "XunitTestCase", "XunitTheoryTestCase", "ITestFramework", "XunitTestFramework"];

    private static bool Root(string name) => Roots.Contains(name) || name.EndsWith("TestCaseRunner", StringComparison.Ordinal) ||
        name.EndsWith("TestRunner", StringComparison.Ordinal);

    // Full names of framework types: deriving from or implementing a root, transitively and by simple name.
    internal static HashSet<string> Types(TestIndex index)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var type in index.Types.Where(type => type.Bases.Any(name => Root(name) || names.Contains(name))))
                changed |= names.Add(type.Name);
        }
        return index.Types.Where(type => names.Contains(type.Name)).Select(type => type.Full).ToHashSet(StringComparer.Ordinal);
    }

    internal static void Scan(CheckChange[] changes, LooseningContext ctx, RenameMap renames, List<ReviewFinding> findings)
    {
        var framework = Types(ctx.Base);
        framework.UnionWith(Types(ctx.Head));
        Dictionary<string, (string Path, TypeDeclarationSyntax Type)> Read(bool before) => changes
            .Select(change => (Path: before ? change.OldPath : change.Path, Text: before ? change.Before : change.After))
            .Where(file => file.Text != null).SelectMany(file => CheckLoosening.Parse(file.Text!).DescendantNodes().OfType<TypeDeclarationSyntax>()
                .Where(type => framework.Contains(TestIndex.Owner(type))).Select(type => (file.Path, Type: type)))
            .GroupBy(row => TestIndex.Owner(row.Type)).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var old = Read(true);
        var now = Read(false);
        foreach (var (name, (path, type)) in old.OrderBy(row => row.Key, StringComparer.Ordinal))
        {
            if (!now.TryGetValue(name, out var current))
            {
                // A type in an unchanged file of the HEAD tree still exists.
                if (!ctx.Head.Types.Any(shape => shape.Full == name))
                    findings.Add(new(path, "test-framework-changed", name + ":deleted", "Test framework type deleted: " + name));
                continue;
            }
            string before = CheckLoosening.Tokens(type), after = CheckLoosening.Tokens(current.Type);
            if (before == after || !renames.IsEmpty && renames.Tokens(type) == after) continue;
            findings.Add(new(path, "test-framework-changed", name + ":" + CheckLoosening.Hash(before) + "->" + CheckLoosening.Hash(after),
                "Test framework type changed: " + name, type.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
        }
        foreach (var (name, (path, _)) in now.Where(row => !old.ContainsKey(row.Key) && !ctx.Base.Types.Any(shape => shape.Full == row.Key)))
            findings.Add(new(path, "test-framework-changed", name + ":added", "Test framework type added: " + name));
        foreach (var change in changes.Where(change => change.After != null))
        {
            var known = Attributes(change.Before).ToHashSet(StringComparer.Ordinal);
            foreach (string attribute in Attributes(change.After).Where(attribute => !known.Contains(attribute)).Distinct())
                findings.Add(new(change.Path, "test-framework-changed", "attribute:" + change.Path + ":" + CheckLoosening.Hash(attribute),
                    "Test framework attribute added or changed: " + attribute));
        }
    }

    private static IEnumerable<string> Attributes(string? text) => text == null ? [] : CheckLoosening.Parse(text).DescendantNodes()
        .OfType<AttributeSyntax>().Where(attribute => LooseningContext.AttributeName(attribute.Name.ToString().Split('.').Last()) is
            "TestFramework" or "CollectionBehavior" or "XunitTestCaseDiscoverer")
        .Select(attribute => (attribute.Parent is AttributeListSyntax { Target: { } target } ? CheckLoosening.Tokens(target) + " " : "") +
            CheckLoosening.Tokens(attribute));

    // The test attributes of a method (Fact, Theory, TestMethod and the custom attributes derived from them).
    internal static string TestAttributes(MethodDeclarationSyntax method, LooseningContext ctx) => string.Join(",", method.AttributeLists
        .SelectMany(list => list.Attributes).Select(attribute => LooseningContext.AttributeName(attribute.Name.ToString().Split('.').Last()))
        .Where(ctx.TestAttributes.Contains).Order(StringComparer.Ordinal));
}
