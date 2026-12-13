using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// What one change added on top of the base of a file, for the narrowings of assertion-guarded, helper-changed and
// expectation-changed: insertions that keep every earlier statement, arm and element unchanged and in order, dispatch arms on
// constants new to the member, and opt-in state (fields, properties or locals that the change added with a false, null, empty
// or zero default and that only new code sets).
internal sealed class ChangeScope(SyntaxNode beforeRoot, SyntaxNode afterRoot)
{
    private HashSet<string>? optIn;

    internal static string Member(SyntaxNode node) => " " + CheckLoosening.Tokens(node.AncestorsAndSelf().FirstOrDefault(each =>
        each is LocalFunctionStatementSyntax || each is MemberDeclarationSyntax and not GlobalStatementSyntax) ?? node.SyntaxTree.GetRoot()) + " ";

    // A constant is new when the base member's tokens do not contain it.
    internal static bool AnyNew(string[]? constants, string member) =>
        constants != null && constants.Any(constant => !member.Contains(" " + constant + " ", StringComparison.Ordinal));

    // before is unchanged in after except for insertions into statement lists, switch sections and arms, and initializer or
    // collection elements; every inserted node must pass Insertable. member is the base member's token text (see Member).
    internal bool AddOnly(SyntaxNode before, SyntaxNode after, string member)
    {
        if (CheckLoosening.Tokens(before) == CheckLoosening.Tokens(after)) return true;
        if (before.RawKind != after.RawKind) return false;
        var (oldList, newList) = (Items(before), Items(after));
        if (oldList != null && newList != null)
        {
            if (Frame(before) != Frame(after)) return false;
            int index = 0;
            foreach (var item in newList)
            {
                if (index < oldList.Count && AddOnly(oldList[index], item, member)) { index++; continue; }
                // Constructor arguments may only be appended, so no earlier argument changes position.
                if (before is ArgumentListSyntax && index < oldList.Count || !Insertable(item, member)) return false;
            }
            return index == oldList.Count;
        }
        var oldChildren = before.ChildNodesAndTokens().ToArray();
        var newChildren = after.ChildNodesAndTokens().ToArray();
        if (oldChildren.Length != newChildren.Length) return false;
        for (int index = 0; index < oldChildren.Length; index++)
        {
            var (old, current) = (oldChildren[index], newChildren[index]);
            if (old.IsToken != current.IsToken) return false;
            if (old.IsToken ? old.AsToken().Text != current.AsToken().Text : !AddOnly(old.AsNode()!, current.AsNode()!, member)) return false;
        }
        return true;
    }

    // The insertion lists of a node; null when insertions are not allowed in it.
    private static List<SyntaxNode>? Items(SyntaxNode node) => node switch
    {
        BlockSyntax block => [.. block.Statements],
        SwitchSectionSyntax section => [.. section.Statements],
        SwitchStatementSyntax switched => [.. switched.Sections],
        SwitchExpressionSyntax switched => [.. switched.Arms],
        InitializerExpressionSyntax initializer => [.. initializer.Expressions],
        CollectionExpressionSyntax collection => [.. collection.Elements],
        ArgumentListSyntax arguments when node.Parent is BaseObjectCreationExpressionSyntax => [.. arguments.Arguments],
        _ => null
    };

    // The tokens of a list node outside its items (labels, governing expression, braces); they must not change.
    private static string Frame(SyntaxNode node) => node switch
    {
        SwitchSectionSyntax section => string.Join(" ", section.Labels.Select(CheckLoosening.Tokens)),
        SwitchStatementSyntax switched => CheckLoosening.Tokens(switched.Expression),
        SwitchExpressionSyntax switched => CheckLoosening.Tokens(switched.GoverningExpression),
        _ => ""
    };

    // An inserted node: data elements always; a statement that cannot jump and does not assign a name of the base member, or an
    // if (no else) dispatch arm on a new constant or opt-in state; a switch section or arm on constants new to the member.
    private bool Insertable(SyntaxNode node, string member) => node switch
    {
        ExpressionSyntax or ExpressionElementSyntax or SpreadElementSyntax => true,
        ArgumentSyntax { NameColon: null, RefKindKeyword.RawKind: 0, Expression: LiteralExpressionSyntax } => true,
        SwitchSectionSyntax section => section.Labels.All(label => label is CaseSwitchLabelSyntax { Value: var value } &&
            CheckAssertionGuards.Constant(value) is { } constant && AnyNew([constant], member)),
        SwitchExpressionArmSyntax { Pattern: ConstantPatternSyntax pattern, WhenClause: null } =>
            CheckAssertionGuards.Constant(pattern.Expression) is { } constant && AnyNew([constant], member),
        IfStatementSyntax { Else: null } branch when AnyNew(CheckAssertionGuards.Constants(branch.Condition), member) ||
            OptIn(branch.Condition) => true,
        StatementSyntax statement => statement is not LocalFunctionStatementSyntax && CheckAssertionGuards.JumpNodes(statement).Length == 0 &&
            !Assigned(statement).Any(name => member.Contains(" " + name + " ", StringComparison.Ordinal)),
        _ => false
    };

    private static IEnumerable<string> Assigned(SyntaxNode node) => node.DescendantNodesAndSelf().Select(each => each switch
    {
        AssignmentExpressionSyntax assignment => Target(assignment.Left),
        PostfixUnaryExpressionSyntax postfix => Target(postfix.Operand),
        PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) ||
            prefix.IsKind(SyntaxKind.PreDecrementExpression) => Target(prefix.Operand),
        _ => null
    }).OfType<string>();

    private static string? Target(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        ElementAccessExpressionSyntax element => Target(element.Expression),
        _ => null
    };

    // A condition whose conjunction has a term that is false while opt-in state keeps its default: F, F != null, F is not null,
    // F is { }, F.Contains/Any/ContainsKey/TryGetValue(...), F.Count > 0, F.Length > 0, F > 0, F != 0.
    internal bool OptIn(ExpressionSyntax condition)
    {
        var names = optIn ??= OptInNames();
        return names.Count != 0 && Gated(condition, names);
    }

    private static string? Name(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText,
        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var name } => name.Identifier.ValueText,
        _ => null
    };

    private static bool Gated(ExpressionSyntax term, HashSet<string> names)
    {
        static string? Count(ExpressionSyntax expression) => expression is MemberAccessExpressionSyntax
            { Name.Identifier.ValueText: "Count" or "Length", Expression: var owner } ? Name(owner) : null;
        return term switch
        {
            ParenthesizedExpressionSyntax parenthesized => Gated(parenthesized.Expression, names),
            BinaryExpressionSyntax conjunction when conjunction.IsKind(SyntaxKind.LogicalAndExpression) =>
                Gated(conjunction.Left, names) || Gated(conjunction.Right, names),
            IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } => Name(term) is { } name && names.Contains(name),
            BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.NotEqualsExpression) || binary.IsKind(SyntaxKind.GreaterThanExpression) =>
                (Name(binary.Left) ?? Count(binary.Left)) is { } name && names.Contains(name) &&
                binary.Right is LiteralExpressionSyntax { Token.ValueText: "0" or "null" },
            IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: ConstantPatternSyntax { Expression: LiteralExpressionSyntax
                { Token.ValueText: "null" } } } or RecursivePatternSyntax } pattern =>
                Name(pattern.Expression) is { } name && names.Contains(name),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Contains" or "Any" or "ContainsKey" or
                "TryGetValue" } access } => Name(access.Expression) is { } name && names.Contains(name),
            _ => false
        };
    }

    // Names the change declared (not declared at the base) with a default of false, null, 0, "" or an empty collection, whose every
    // write is new code that previously handled inputs do not reach: inside a member the base did not have, inside a dispatch
    // arm on a constant new to the file, inside an if gated by opt-in state, a reset to a default, or a value read under a key
    // (a string literal) new to the file. The set is the greatest fixed point of that rule.
    private HashSet<string> OptInNames()
    {
        var previous = Declarations(beforeRoot).Select(row => row.Name).ToHashSet(StringComparer.Ordinal);
        var baseText = " " + CheckLoosening.Tokens(beforeRoot) + " ";
        var baseMembers = beforeRoot.DescendantNodes().OfType<BaseMethodDeclarationSyntax>().Select(Signature)
            .Concat(beforeRoot.DescendantNodes().OfType<LocalFunctionStatementSyntax>().Select(Signature)).ToHashSet(StringComparer.Ordinal);
        var names = Declarations(afterRoot).Where(row => !previous.Contains(row.Name) && Falsy(row.Value)).Select(row => row.Name)
            .ToHashSet(StringComparer.Ordinal);
        var writes = names.ToDictionary(name => name, name => afterRoot.DescendantNodes().Where(node => node switch
        {
            AssignmentExpressionSyntax assignment => Target(assignment.Left) == name,
            PostfixUnaryExpressionSyntax postfix => Target(postfix.Operand) == name,
            PrefixUnaryExpressionSyntax prefix => Target(prefix.Operand) == name,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => Target(access.Expression) == name &&
                access.Name.Identifier.ValueText is not ("Contains" or "Any" or "ContainsKey" or "TryGetValue" or "Count"),
            _ => false
        }).ToArray(), StringComparer.Ordinal);
        bool NewKey(SyntaxNode node) => node.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>()
            .Any(literal => literal.IsKind(SyntaxKind.StringLiteralExpression) && AnyNew([literal.Token.Text], baseText));
        bool Safe(SyntaxNode write, HashSet<string> current) =>
            write is AssignmentExpressionSyntax { Right: var value } && (value is LiteralExpressionSyntax && Falsy(value) || NewKey(value)) ||
            write.Ancestors().Any(ancestor => ancestor switch
            {
                BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax => !baseMembers.Contains(Signature(ancestor)),
                IfStatementSyntax { Else: null } branch when write.Ancestors().Contains(branch.Statement) =>
                    AnyNew(CheckAssertionGuards.Constants(branch.Condition), baseText) || Gated(branch.Condition, current),
                SwitchSectionSyntax section => section.Labels.All(label => label is CaseSwitchLabelSyntax { Value: var labelValue } &&
                    CheckAssertionGuards.Constant(labelValue) is { } constant && AnyNew([constant], baseText)),
                _ => false
            });
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (string name in names.ToArray())
                if (!writes[name].All(write => Safe(write, names))) { names.Remove(name); changed = true; }
        }
        return names;
    }

    private static string Signature(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax method =>
            CheckLoosening.ContainingType(method) + "/" + method.Identifier.ValueText + CheckLoosening.Tokens(method.ParameterList),
        BaseMethodDeclarationSyntax other =>
            CheckLoosening.ContainingType(other) + "/" + other.Kind() + CheckLoosening.Tokens(other.ParameterList),
        LocalFunctionStatementSyntax local =>
            CheckLoosening.ContainingType(local) + "/" + local.Identifier.ValueText + CheckLoosening.Tokens(local.ParameterList),
        _ => ""
    };

    // Fields, properties and locals with their initializer (null when there is none).
    private static IEnumerable<(string Name, ExpressionSyntax? Value)> Declarations(SyntaxNode root) => root.DescendantNodes().SelectMany(node => node switch
    {
        VariableDeclaratorSyntax variable => [(variable.Identifier.ValueText, variable.Initializer?.Value)],
        PropertyDeclarationSyntax property => new[] { (property.Identifier.ValueText, property.Initializer?.Value) },
        _ => Array.Empty<(string, ExpressionSyntax?)>()
    });

    private static bool Falsy(ExpressionSyntax? value) => value switch
    {
        null => true,
        LiteralExpressionSyntax literal => literal.Token.ValueText is "false" or "0" or "" || literal.IsKind(SyntaxKind.NullLiteralExpression) ||
            literal.IsKind(SyntaxKind.DefaultLiteralExpression),
        BaseObjectCreationExpressionSyntax creation => creation.Initializer is not { Expressions.Count: > 0 } &&
            (creation.ArgumentList == null || creation.ArgumentList.Arguments.All(argument => argument.Expression is not LiteralExpressionSyntax)),
        CollectionExpressionSyntax collection => collection.Elements.Count == 0,
        _ => false
    };
}
