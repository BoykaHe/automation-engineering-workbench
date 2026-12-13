using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// assertion-guarded: what decides whether an assertion still runs, from the enclosing member down to the assertion. The
// signature lists, outermost first, the preprocessor conditions at the assertion, the if/switch/?: branches, loop headers,
// try blocks with catches, anonymous functions, the jumps (guards plus keyword) of earlier statements on the path that
// can skip it, and a direct await.
// helper-changed: a callable that is an assertion helper at the merge base changed its attributes, modifiers, parameters
// or body. test-conditional (file): a test source changed its set of #define/#undef lines.
internal static class CheckAssertionGuards
{
    private static readonly ConditionalWeakTable<SyntaxNode, SyntaxNode[]> Jumps = new();

    internal static string Signature(SyntaxNode node, Func<SyntaxNode, string> tokens)
    {
        var parts = new List<string>();
        if (node.Parent is AwaitExpressionSyntax) parts.Add("await");
        SyntaxNode child = node;
        foreach (var ancestor in node.Ancestors())
        {
            if (ancestor is LocalFunctionStatementSyntax || ancestor is MemberDeclarationSyntax and not GlobalStatementSyntax) break;
            if (Guard(ancestor, child, tokens) is { } guard) parts.Add(guard);
            var earlier = ancestor switch
            {
                BlockSyntax block => block.Statements.TakeWhile(statement => statement != child),
                SwitchSectionSyntax section => section.Statements.TakeWhile(statement => statement != child),
                CompilationUnitSyntax unit => unit.Members.TakeWhile(member => member != child).OfType<GlobalStatementSyntax>()
                    .Select(global => global.Statement),
                _ => []
            };
            parts.AddRange(earlier.Select(statement => JumpShape(statement, tokens)).OfType<string>().Reverse());
            child = ancestor;
        }
        parts.Reverse();
        if (Source(node) is { } source && TestExclusions.Conditions(source, node.SpanStart) is { Length: > 0 } conditions)
            parts.Insert(0, "#if " + conditions);
        return string.Join(" > ", parts);
    }

    // What decides whether child runs inside ancestor: conditions, labels, loop kind and iteration source, catch clauses. Branch
    // bodies and messages are not part of it.
    private static string? Guard(SyntaxNode ancestor, SyntaxNode child, Func<SyntaxNode, string> tokens) => ancestor switch
    {
        IfStatementSyntax branch when child == branch.Statement => "if ( " + tokens(branch.Condition) + " ) then",
        IfStatementSyntax branch when child == branch.Else => "if ( " + tokens(branch.Condition) + " ) else",
        SwitchSectionSyntax section => "case " + string.Join(" ", section.Labels.Select(tokens)),
        SwitchStatementSyntax switched when child is SwitchSectionSyntax => "switch ( " + tokens(switched.Expression) + " )",
        SwitchExpressionArmSyntax arm when child == arm.Expression =>
            "arm " + tokens(arm.Pattern) + (arm.WhenClause == null ? "" : " " + tokens(arm.WhenClause)),
        SwitchExpressionSyntax switched when child is SwitchExpressionArmSyntax => "switch ( " + tokens(switched.GoverningExpression) + " )",
        ConditionalExpressionSyntax conditional when child == conditional.WhenTrue => "? ( " + tokens(conditional.Condition) + " ) true",
        ConditionalExpressionSyntax conditional when child == conditional.WhenFalse => "? ( " + tokens(conditional.Condition) + " ) false",
        ForStatementSyntax loop when child == loop.Statement => "for ( " + (loop.Condition == null ? "" : tokens(loop.Condition)) + " )",
        CommonForEachStatementSyntax loop when child == loop.Statement => "foreach in " + IterationSource(loop.Expression, tokens),
        WhileStatementSyntax loop when child == loop.Statement => "while ( " + tokens(loop.Condition) + " )",
        DoStatementSyntax loop when child == loop.Statement => "do while ( " + tokens(loop.Condition) + " )",
        TryStatementSyntax attempt when child == attempt.Block && attempt.Catches.Count > 0 =>
            "try " + string.Join(" ", attempt.Catches.Select(clause => Catch(clause, tokens))),
        CatchClauseSyntax clause when child == clause.Block => Catch(clause, tokens),
        AnonymousFunctionExpressionSyntax => "lambda",
        _ => null
    };

    // An iteration source written out in place (array, collection or initializer) counts by its shape; its elements are data.
    private static string IterationSource(ExpressionSyntax expression, Func<SyntaxNode, string> tokens) => expression switch
    {
        ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax or
            BaseObjectCreationExpressionSyntax { Initializer: not null } => "<" + expression.Kind() + ">",
        _ => tokens(expression)
    };

    private static string? Source(SyntaxNode node) => CheckLoosening.Original(node.SyntaxTree) is { } source && source.Contains("#if", StringComparison.Ordinal)
        ? source : null;

    private static string Catch(CatchClauseSyntax clause, Func<SyntaxNode, string> tokens) => "catch" +
        (clause.Declaration == null ? "" : " " + tokens(clause.Declaration)) + (clause.Filter == null ? "" : " " + tokens(clause.Filter));

    // The jumps of an earlier statement that can skip the statements after it, each as the guards from the statement down to
    // the jump plus the jump keyword: return, throw, goto, yield break, or a break/continue whose loop or switch is not inside
    // the statement. Jumps inside lambdas and local functions do not count; null when the statement cannot jump.
    private static string? JumpShape(StatementSyntax statement, Func<SyntaxNode, string> tokens)
    {
        if (statement is LocalFunctionStatementSyntax) return null;
        var jumps = JumpNodes(statement);
        if (jumps.Length == 0) return null;
        var shapes = jumps.Select(jump => JumpText(jump, statement, tokens)).Distinct(StringComparer.Ordinal);
        return "jump { " + string.Join(" ; ", shapes) + " }";
    }

    // The signature as units, one per guard and one per earlier jump. A jump in the then branch of an if without else, and the
    // else guard of an if, carry that if's condition and dispatch constants; a jump in a constant switch section its labels.
    private sealed record Unit(string Text, string[]? Constants = null, ExpressionSyntax[]? Conditions = null);

    // Conditions of the ifs without else between a jump and its earlier statement whose then branch holds the jump.
    private static ExpressionSyntax[] ThenConditions(SyntaxNode jump, StatementSyntax statement) => jump.Ancestors()
        .TakeWhile(ancestor => ancestor != statement).Append(statement).OfType<IfStatementSyntax>()
        .Where(branch => branch.Else == null && jump.AncestorsAndSelf().Contains(branch.Statement)).Select(branch => branch.Condition).ToArray();

    private static List<Unit> Units(SyntaxNode node, Func<SyntaxNode, string> tokens)
    {
        var units = new List<Unit>();
        if (node.Parent is AwaitExpressionSyntax) units.Add(new("await"));
        SyntaxNode child = node;
        foreach (var ancestor in node.Ancestors())
        {
            if (ancestor is LocalFunctionStatementSyntax || ancestor is MemberDeclarationSyntax and not GlobalStatementSyntax) break;
            // The else branch of a dispatch test runs for every input that does not match the tested constant.
            if (Guard(ancestor, child, tokens) is { } guard)
                units.Add(ancestor is IfStatementSyntax branch && child == branch.Else
                    ? new(guard, Constants(branch.Condition), [branch.Condition]) : new(guard));
            var earlier = ancestor switch
            {
                BlockSyntax block => block.Statements.TakeWhile(statement => statement != child),
                SwitchSectionSyntax section => section.Statements.TakeWhile(statement => statement != child),
                CompilationUnitSyntax unit => unit.Members.TakeWhile(member => member != child).OfType<GlobalStatementSyntax>()
                    .Select(global => global.Statement),
                _ => []
            };
            foreach (var statement in earlier.Reverse())
                if (statement is not LocalFunctionStatementSyntax)
                    foreach (var jump in JumpNodes(statement).Reverse())
                        units.Add(new("jump " + JumpText(jump, statement, tokens), DispatchConstants(jump, statement),
                            ThenConditions(jump, statement)));
            child = ancestor;
        }
        units.Reverse();
        if (Source(node) is { } source && TestExclusions.Conditions(source, node.SpanStart) is { Length: > 0 } conditions)
            units.Insert(0, new("#if " + conditions));
        return units;
    }

    // A dispatch arm: an earlier if (no else) whose then-branch holds the jump, or a switch section whose labels are all
    // constant cases and holds the jump. The if condition must be a conjunction with at least one equality or constant-pattern
    // test against a constant (a literal or typeof). Returns the constants' token texts, or null when the jump is not in such an
    // arm. A jump nested deeper inside the arm only fires for inputs that matched the arm.
    private static string[]? DispatchConstants(SyntaxNode jump, StatementSyntax statement)
    {
        switch (statement)
        {
            case IfStatementSyntax { Else: null } branch when jump.AncestorsAndSelf().Contains(branch.Statement):
                return Constants(branch.Condition);
            case SwitchStatementSyntax switched:
                var section = switched.Sections.FirstOrDefault(each => jump.Ancestors().Contains(each));
                if (section == null || section.Labels.Any(label => label is not CaseSwitchLabelSyntax { Value: var value } || Constant(value) == null))
                    return null;
                return section.Labels.OfType<CaseSwitchLabelSyntax>().Select(label => Constant(label.Value)!).ToArray();
            default:
                return null;
        }
    }

    // A literal, typeof, or a static member of a type (Type.Member, the root a capitalised name that the enclosing member does not
    // declare as a parameter, local or pattern variable).
    internal static string? Constant(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax or TypeOfExpressionSyntax => CheckLoosening.Tokens(expression),
        ParenthesizedExpressionSyntax parenthesized => Constant(parenthesized.Expression),
        MemberAccessExpressionSyntax access when StaticMember(access) => CheckLoosening.Tokens(access),
        _ => null
    };

    private static bool StaticMember(MemberAccessExpressionSyntax access)
    {
        ExpressionSyntax root = access;
        while (root is MemberAccessExpressionSyntax inner) root = inner.Expression;
        if (root is not IdentifierNameSyntax { Identifier.ValueText: var name } || name.Length == 0 || !char.IsUpper(name[0])) return false;
        var scope = access.Ancestors().FirstOrDefault(node => node is LocalFunctionStatementSyntax ||
            node is MemberDeclarationSyntax and not GlobalStatementSyntax) ?? access.SyntaxTree.GetRoot();
        return !scope.DescendantNodesAndSelf().Any(node => node switch
        {
            ParameterSyntax parameter => parameter.Identifier.ValueText == name,
            VariableDeclaratorSyntax variable => variable.Identifier.ValueText == name,
            SingleVariableDesignationSyntax designation => designation.Identifier.ValueText == name,
            _ => false
        });
    }

    // The constants a dispatch condition tests: a conjunction with at least one == or constant pattern against a constant.
    internal static string[]? Constants(ExpressionSyntax condition)
    {
        static IEnumerable<ExpressionSyntax> Terms(ExpressionSyntax expression) =>
            expression is ParenthesizedExpressionSyntax parenthesized ? Terms(parenthesized.Expression)
            : expression is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.LogicalAndExpression) ? Terms(binary.Left).Concat(Terms(binary.Right))
            : [expression];
        var constants = Terms(condition).SelectMany(term => term switch
        {
            BinaryExpressionSyntax equal when equal.IsKind(SyntaxKind.EqualsExpression) =>
                new[] { Constant(equal.Right), Constant(equal.Left) }.OfType<string>(),
            IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax constant } => new[] { Constant(constant.Expression) }.OfType<string>(),
            _ => []
        }).ToArray();
        return constants.Length == 0 ? null : constants;
    }

    // A guard change that only adds dispatch arms in front of the assertion (or puts it in the else branch of a dispatch test),
    // each testing a constant the base member did not contain or opt-in state the change added (ChangeScope.OptIn), cannot skip
    // the assertion for any input the base member handled; every other change still counts.
    private static bool AddsDispatchArmsOnly(SyntaxNode before, SyntaxNode after, RenameMap renames)
    {
        string known = ChangeScope.Member(before);
        var scope = new ChangeScope(before.SyntaxTree.GetRoot(), after.SyntaxTree.GetRoot());
        var now = Units(after, CheckLoosening.Tokens);
        bool Fits(List<Unit> previous)
        {
            int index = 0;
            foreach (var unit in now)
            {
                if (index < previous.Count && unit.Text == previous[index].Text) { index++; continue; }
                if (!ChangeScope.AnyNew(unit.Constants, known) && !(unit.Conditions ?? []).Any(condition =>
                    ChangeScope.AnyNew(Constants(condition), known) || scope.OptIn(condition))) return false;
            }
            return index == previous.Count;
        }
        return Fits(Units(before, CheckLoosening.Tokens)) || !renames.IsEmpty && Fits(Units(before, renames.Tokens));
    }

    internal static SyntaxNode[] JumpNodes(StatementSyntax statement) => Jumps.GetValue(statement, _ =>
        statement.DescendantNodesAndSelf(node => node == statement || node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .Where(node => node switch
            {
                ReturnStatementSyntax or ThrowStatementSyntax or ThrowExpressionSyntax or GotoStatementSyntax => true,
                YieldStatementSyntax yield => yield.IsKind(SyntaxKind.YieldBreakStatement),
                BreakStatementSyntax => !Enclosed(node, statement, breaks: true),
                ContinueStatementSyntax => !Enclosed(node, statement, breaks: false),
                _ => false
            }).ToArray());

    private static string JumpText(SyntaxNode jump, StatementSyntax statement, Func<SyntaxNode, string> tokens)
    {
        var guards = new List<string>();
        SyntaxNode child = jump;
        foreach (var ancestor in jump.Ancestors())
        {
            if (Guard(ancestor, child, tokens) is { } guard) guards.Add(guard);
            if (ancestor == statement) break;
            child = ancestor;
        }
        guards.Reverse();
        string keyword = jump switch
        {
            ThrowExpressionSyntax => "throw",
            YieldStatementSyntax => "yield break",
            _ => jump.GetFirstToken().Text
        };
        return string.Join(" > ", guards.Append(keyword));
    }

    private static bool Enclosed(SyntaxNode jump, SyntaxNode statement, bool breaks) => jump.Ancestors().TakeWhile(node => node != statement)
        .Append(statement).Any(node => node is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax ||
            breaks && node is SwitchStatementSyntax);

    // pairs: base assertion, the HEAD assertion it matched, its text and occurrence. Instances with the same HEAD text are
    // interchangeable for matching, so they are reassigned to keep equal signatures together before comparing.
    // extras: HEAD assertions no base assertion matched; one with the same text and the base signature (an assertion that
    // stayed where it was beside a new copy) is preferred over the copy the text matching picked.
    internal static void Compare(string path, string member, List<(SyntaxNode Before, SyntaxNode After, string Text, int Occurrence)> pairs,
        List<ReviewFinding> findings, RenameMap renames, IReadOnlyList<SyntaxNode>? extras = null)
    {
        foreach (var group in pairs.GroupBy(pair => CheckLoosening.Tokens(pair.After)))
        {
            var pool = group.Select(pair => pair.After).Concat((extras ?? []).Where(extra => CheckLoosening.Tokens(extra) == group.Key))
                .Select(node => (Node: node, Signature: Signature(node, CheckLoosening.Tokens))).ToList();
            var rows = group.Select(pair => (pair.Before, pair.Text, pair.Occurrence, Plain: Signature(pair.Before, CheckLoosening.Tokens),
                Renamed: renames.IsEmpty ? null : Signature(pair.Before, renames.Tokens))).ToArray();
            var unmatched = new List<(SyntaxNode Before, string Text, int Occurrence, string Plain, string? Renamed)>();
            foreach (var row in rows)
            {
                int index = pool.FindIndex(after => after.Signature == row.Plain || after.Signature == row.Renamed);
                if (index >= 0) pool.RemoveAt(index);
                else unmatched.Add(row);
            }
            var reported = new List<(SyntaxNode Before, string Text, int Occurrence, string Plain, string? Renamed)>();
            foreach (var row in unmatched)
            {
                int index = pool.FindIndex(after => AddsDispatchArmsOnly(row.Before, after.Node, renames));
                if (index >= 0) pool.RemoveAt(index);
                else reported.Add(row);
            }
            foreach (var (row, (_, signature)) in reported.Zip(pool))
            {
                findings.Add(new(path, "assertion-guarded",
                    member + ":" + CheckLoosening.Hash(row.Text) + ":" + row.Occurrence + ":" + CheckLoosening.Hash(row.Plain) + "->" +
                    CheckLoosening.Hash(signature),
                    "Assertion guard changed: " + row.Text + " [" + row.Plain + "] -> [" + signature + "]",
                    row.Before.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
            }
        }
    }

    private static string Header(SyntaxNode callable)
    {
        string shape = Shape(callable, CheckLoosening.Tokens);
        return Body(callable) is { } body ? shape[..^CheckLoosening.Tokens(body).Length] : shape;
    }

    private static SyntaxNode? Body(SyntaxNode callable) => callable switch
    {
        MethodDeclarationSyntax method => (SyntaxNode?)method.Body ?? method.ExpressionBody,
        LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody,
        _ => null
    };

    // Attributes, modifiers, parameter list (defaults included) and body of a method or local function.
    internal static string Shape(SyntaxNode callable, Func<SyntaxNode, string> tokens)
    {
        var (attributes, modifiers, parameters, body) = callable switch
        {
            MethodDeclarationSyntax method => (method.AttributeLists, method.Modifiers, method.ParameterList,
                (SyntaxNode?)method.Body ?? method.ExpressionBody),
            LocalFunctionStatementSyntax local => (local.AttributeLists, local.Modifiers, local.ParameterList,
                (SyntaxNode?)local.Body ?? local.ExpressionBody),
            _ => throw new ArgumentException("Not a callable", nameof(callable))
        };
        return string.Join(" ", attributes.Select(tokens)) + " | " + string.Join(" ", modifiers.Select(token => token.Text)) + " | " +
            tokens(parameters) + " | " + (body == null ? "" : tokens(body));
    }

    // previous and current are paired callables; previousKey is the base helper key (TestIndex.MethodKey or LocalKey).
    internal static void CompareHelper(string path, string identifier, SyntaxNode previous, SyntaxNode current, List<ReviewFinding> findings,
        RenameMap renames)
    {
        string before = Shape(previous, CheckLoosening.Tokens), after = Shape(current, CheckLoosening.Tokens);
        if (before == after || !renames.IsEmpty && Shape(previous, renames.Tokens) == after) return;
        // Add-only: the same attributes, modifiers and parameters, and a body that only gained statements, arms or elements.
        if (Header(previous) == Header(current) && Body(previous) is { } oldBody && Body(current) is { } newBody &&
            new ChangeScope(previous.SyntaxTree.GetRoot(), current.SyntaxTree.GetRoot()).AddOnly(oldBody, newBody, ChangeScope.Member(previous)))
            return;
        findings.Add(new(path, "helper-changed", identifier + ":" + CheckLoosening.Hash(before) + "->" + CheckLoosening.Hash(after),
            "Assertion helper changed: " + identifier, previous.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
    }

    // Local functions of two paired members (or two versions of a top-level program), paired by name and occurrence. Only
    // local functions whose enclosing member is the given one count; those of methods inside a program pair with the methods.
    internal static void CompareLocalHelpers(string path, string member, SyntaxNode previous, SyntaxNode current, TestIndex helpers,
        List<ReviewFinding> findings, RenameMap renames)
    {
        static ILookup<string, LocalFunctionStatementSyntax> Locals(SyntaxNode node) => node.DescendantNodes()
            .OfType<LocalFunctionStatementSyntax>().Where(local => local.Ancestors().First(ancestor =>
                ancestor is MemberDeclarationSyntax and not GlobalStatementSyntax or CompilationUnitSyntax) == node)
            .ToLookup(local => local.Identifier.ValueText, StringComparer.Ordinal);
        var now = Locals(current);
        foreach (var group in Locals(previous))
        foreach (var (old, replacement) in group.Zip(now[group.Key]))
            if (helpers.IsHelper(TestIndex.LocalKey(old)))
                CompareHelper(path, member + "/" + group.Key, old, replacement, findings, renames);
    }

    // #define and #undef lines of a changed test source.
    internal static void Defines(CheckChange change, List<ReviewFinding> findings)
    {
        static string Set(string source) => string.Join("\n", source.Split('\n')
            .Select(line => System.Text.RegularExpressions.Regex.Replace(line.Split("//")[0].Trim(), @"\s+", " "))
            .Where(line => line.StartsWith("#define ", StringComparison.Ordinal) || line.StartsWith("#undef ", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        string before = Set(change.Before!), after = Set(change.After!);
        if (before == after) return;
        findings.Add(new(change.OldPath, "test-conditional", "file:" + CheckLoosening.Hash(before) + "->" + CheckLoosening.Hash(after),
            "Test source #define/#undef lines changed: [" + before.Replace('\n', ';') + "] -> [" + after.Replace('\n', ';') + "]"));
    }
}
