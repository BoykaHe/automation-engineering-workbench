using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// One declaration in a test source that can change what Assert.* (or Check(...)) resolves to without touching a test line:
// a type named like an assertion class, a using alias with such a name, or any global using.
internal sealed record AssertionShadow(string Kind, string Name, string Hash, string Text);

// assertion-shadowed: shadows present in the HEAD test-source tree that the merge-base tree does not have, and global usings
// that were removed. Types compare by full name; aliases and global usings by directive tokens across the tree, so a moved
// file is not a finding.
internal static class CheckAssertionShadows
{
    private static readonly HashSet<string> Names = new(["Assert", "CollectionAssert", "StringAssert", "Check"], StringComparer.Ordinal);

    internal static AssertionShadow[] Read(SyntaxNode root)
    {
        var shadows = new List<AssertionShadow>();
        foreach (var type in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Where(type => Names.Contains(type.Identifier.ValueText)))
            shadows.Add(new("type", TestIndex.Owner(type), "", type.Identifier.ValueText));
        foreach (var directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            string text = CheckLoosening.Tokens(directive);
            if (directive.Alias is { } alias && Names.Contains(alias.Name.Identifier.ValueText))
                shadows.Add(new("alias", alias.Name.Identifier.ValueText, CheckLoosening.Hash(text), text));
            if (directive.GlobalKeyword.Text.Length != 0)
                shadows.Add(new("global-using", "", CheckLoosening.Hash(text), text));
        }
        return shadows.ToArray();
    }

    internal static void Scan(LooseningContext ctx, List<ReviewFinding> findings)
    {
        var baseTypes = ctx.Base.Shadows.Where(row => row.Shadow.Kind == "type").Select(row => row.Shadow.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (path, shadow) in ctx.Head.Shadows.Where(row => row.Shadow.Kind == "type" && !baseTypes.Contains(row.Shadow.Name)))
            findings.Add(new(path, "assertion-shadowed", "type:" + shadow.Name, "Type named like an assertion class added: " + shadow.Name));
        foreach (string kind in new[] { "alias", "global-using" })
        {
            var before = ctx.Base.Shadows.Where(row => row.Shadow.Kind == kind).ToArray();
            var after = ctx.Head.Shadows.Where(row => row.Shadow.Kind == kind).ToArray();
            Excess(after, before, kind, "added", findings);
            if (kind == "global-using") Excess(before, after, kind, "removed", findings);
        }
    }

    // check-exit-changed: in a check program or check script, the top-level return expressions (outside local functions and
    // lambdas) and Environment.Exit arguments, compared as token multisets; a changed or removed one is a finding.
    internal static void Exits(string path, CompilationUnitSyntax before, CompilationUnitSyntax after, List<ReviewFinding> findings)
    {
        static List<string> Read(CompilationUnitSyntax unit) => unit.Members.OfType<GlobalStatementSyntax>()
            .SelectMany(global => global.DescendantNodesAndSelf(node => node is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)))
            .OfType<ReturnStatementSyntax>().Where(statement => statement.Expression != null).Select(statement => CheckLoosening.Tokens(statement.Expression!))
            .Concat(unit.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(call => call.Expression.ToString() is "Environment.Exit" or "System.Environment.Exit")
                .Select(call => CheckLoosening.Tokens(call.ArgumentList))).ToList();
        var now = Read(after);
        var removed = new List<string>();
        foreach (string exit in Read(before))
            if (!now.Remove(exit)) removed.Add(exit);
        foreach (var (exit, index) in removed.Select((exit, index) => (exit, index)))
        {
            string? replacement = index < now.Count ? now[index] : null;
            findings.Add(new(path, "check-exit-changed",
                "exit:" + CheckLoosening.Hash(exit) + "->" + (replacement == null ? "removed" : CheckLoosening.Hash(replacement)),
                "Check exit expression changed: " + exit + " -> " + (replacement ?? "<removed>")));
        }
    }

    // Rows of one side whose directive occurs more often there than on the other side.
    private static void Excess((string Path, AssertionShadow Shadow)[] side, (string Path, AssertionShadow Shadow)[] other, string kind,
        string verb, List<ReviewFinding> findings)
    {
        var remaining = other.CountBy(row => row.Shadow.Hash).ToDictionary(StringComparer.Ordinal);
        foreach (var (path, shadow) in side.OrderBy(row => row.Path, StringComparer.Ordinal))
        {
            if (remaining.GetValueOrDefault(shadow.Hash) > 0) { remaining[shadow.Hash]--; continue; }
            findings.Add(new(path, "assertion-shadowed", kind + ":" + path + ":" + shadow.Hash,
                (kind == "alias" ? "Using alias named like an assertion class " : "Global using ") + verb + ": " + shadow.Text));
        }
    }
}
