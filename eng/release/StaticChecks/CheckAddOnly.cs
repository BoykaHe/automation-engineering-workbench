using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// What one change added on top of the base of a file, for the narrowings of assertion-guarded, helper-changed and
// expectation-changed: insertions that keep every earlier statement, arm and element unchanged and in order, and dispatch arms
// on values new to the file (CheckDispatch).
internal sealed class ChangeScope(SyntaxNode beforeRoot, SyntaxNode afterRoot)
{
    private HashSet<string>? baseValues;

    internal HashSet<string> BaseValues => baseValues ??= CheckDispatch.Values(beforeRoot);

    private sealed record MemberNames(HashSet<string> Used, HashSet<string> Asserted);

    private static SyntaxNode Enclosing(SyntaxNode node) => node.AncestorsAndSelf().FirstOrDefault(each =>
        each is LocalFunctionStatementSyntax || each is MemberDeclarationSyntax and not GlobalStatementSyntax) ?? node.SyntaxTree.GetRoot();

    private static HashSet<string> Identifiers(SyntaxNode node) => node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
        .Select(name => name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);

    // Names the base member uses, and names in the receivers and arguments of its assertions.
    private static MemberNames Names(SyntaxNode beforeMember)
    {
        var member = Enclosing(beforeMember);
        var asserted = CheckLoosening.Assertions(member, true).OfType<InvocationExpressionSyntax>()
            .SelectMany(call => Identifiers(call.ArgumentList).Concat(call.Expression is MemberAccessExpressionSyntax access
                ? Identifiers(access.Expression) : [])).ToHashSet(StringComparer.Ordinal);
        return new(Identifiers(member).Concat(member.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken))
            .Select(token => token.ValueText)).ToHashSet(StringComparer.Ordinal), asserted);
    }

    // before is unchanged in after except for insertions into statement lists, switch sections and arms, and array or collection
    // elements; every inserted node must pass Insertable. beforeMember is a node of the base tree inside the compared member.
    // data: the compared nodes are expectation elements (no statements are expected there).
    internal bool AddOnly(SyntaxNode before, SyntaxNode after, SyntaxNode beforeMember, bool data = false) =>
        AddOnly(before, after, new Lazy<MemberNames>(() => Names(beforeMember)), data);

    private bool AddOnly(SyntaxNode before, SyntaxNode after, Lazy<MemberNames> member, bool data)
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
                if (index < oldList.Count && AddOnly(oldList[index], item, member, data)) { index++; continue; }
                if (!Insertable(item, member, data)) return false;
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
            if (old.IsToken ? old.AsToken().Text != current.AsToken().Text : !AddOnly(old.AsNode()!, current.AsNode()!, member, data)) return false;
        }
        return true;
    }

    // The insertion lists of a node; null when insertions are not allowed in it. Object initializers and argument lists take
    // no insertions: a new member assignment or constructor argument changes the object.
    private static List<SyntaxNode>? Items(SyntaxNode node) => node switch
    {
        BlockSyntax block => [.. block.Statements],
        SwitchSectionSyntax section => [.. section.Statements],
        SwitchStatementSyntax switched => [.. switched.Sections],
        SwitchExpressionSyntax switched => [.. switched.Arms],
        InitializerExpressionSyntax initializer when !initializer.IsKind(SyntaxKind.ObjectInitializerExpression) &&
            !initializer.IsKind(SyntaxKind.WithInitializerExpression) => [.. initializer.Expressions],
        CollectionExpressionSyntax collection => [.. collection.Elements],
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

    // An inserted node: an array or collection element; a switch section or arm on values new to the file; an if (no else)
    // dispatch arm on a new value; or a statement that cannot jump, writes no name of the base member and calls nothing (other
    // than an assertion) on a name that an existing assertion of the member reads, directly or through a local or field the
    // change derives from it.
    private bool Insertable(SyntaxNode node, Lazy<MemberNames> member, bool data) => node switch
    {
        ExpressionSyntax or ExpressionElementSyntax or SpreadElementSyntax => true,
        _ when data => false,
        SwitchSectionSyntax section => CheckDispatch.AllNew(CheckDispatch.Labels(section), BaseValues),
        SwitchExpressionArmSyntax arm => CheckDispatch.AnyNew(CheckDispatch.Arm(arm), BaseValues),
        IfStatementSyntax { Else: null } branch when CheckDispatch.AnyNew(CheckDispatch.Constants(branch.Condition), BaseValues) => true,
        StatementSyntax statement => statement is not LocalFunctionStatementSyntax && CheckAssertionGuards.JumpNodes(statement).Length == 0 &&
            !Written(statement).Any(member.Value.Used.Contains) && !TouchesAsserted(statement, Derived(statement, member.Value.Asserted)),
        _ => false
    };

    // The asserted names plus the locals of the HEAD member and the fields of the HEAD file whose initializer or assigned value
    // mentions one of them (a fixed point), so an alias (var a = results; a.Clear()) counts as the asserted name.
    private HashSet<string> Derived(SyntaxNode statement, HashSet<string> asserted)
    {
        var names = new HashSet<string>(asserted, StringComparer.Ordinal);
        var scope = Enclosing(statement);
        var sources = scope.DescendantNodes().Concat(afterRoot.DescendantNodes().OfType<FieldDeclarationSyntax>().SelectMany(field => field.DescendantNodes()))
            .Select(node => node switch
            {
                VariableDeclaratorSyntax { Initializer.Value: var value } variable => (Name: (string?)variable.Identifier.ValueText, Value: (SyntaxNode?)value),
                AssignmentExpressionSyntax assignment => (Target(assignment.Left), assignment.Right),
                _ => (null, null)
            }).Where(row => row.Name != null && row.Value != null).ToArray();
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var (name, value) in sources)
                if (!names.Contains(name!) && Identifiers(value!).Overlaps(names)) changed |= names.Add(name!);
        }
        return names;
    }

    private static bool TouchesAsserted(SyntaxNode statement, HashSet<string> asserted)
    {
        var assertions = CheckLoosening.Assertions(statement, true).ToHashSet();
        return statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Where(call => !assertions.Contains(call)).Any(call =>
            Identifiers(call.ArgumentList).Overlaps(asserted) ||
            call.Expression is MemberAccessExpressionSyntax access && Identifiers(access.Expression).Overlaps(asserted));
    }

    // Names a node writes: assignment targets (compound and deconstruction included), ++/--, out and ref arguments, ref locals.
    private static IEnumerable<string> Written(SyntaxNode node) => node.DescendantNodesAndSelf().SelectMany(each => each switch
    {
        AssignmentExpressionSyntax { Left: TupleExpressionSyntax tuple } => tuple.Arguments.Select(argument => Target(argument.Expression)),
        AssignmentExpressionSyntax assignment => [Target(assignment.Left)],
        PostfixUnaryExpressionSyntax postfix when !postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) => [Target(postfix.Operand)],
        PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) ||
            prefix.IsKind(SyntaxKind.PreDecrementExpression) => [Target(prefix.Operand)],
        ArgumentSyntax { RefKindKeyword.RawKind: not 0 } argument => [Target(argument.Expression)],
        RefExpressionSyntax reference => [Target(reference.Expression)],
        _ => Array.Empty<string?>()
    }).OfType<string>();

    private static string? Target(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        ElementAccessExpressionSyntax element => Target(element.Expression),
        ParenthesizedExpressionSyntax parenthesized => Target(parenthesized.Expression),
        _ => null
    };
}
