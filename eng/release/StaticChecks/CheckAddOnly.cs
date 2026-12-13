using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// What one change added on top of the base of a file, for the narrowings of assertion-guarded, helper-changed and
// expectation-changed: insertions that keep every earlier statement, arm and element unchanged and in order, dispatch arms on
// values new to the file (CheckDispatch), and opt-in state (fields and auto-properties that the change added with an explicit
// false, null, empty or zero default and that only new code sets).
internal sealed class ChangeScope(SyntaxNode beforeRoot, SyntaxNode afterRoot)
{
    private HashSet<string>? optIn;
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
    // dispatch arm on a new value or on opt-in state; or a statement that cannot jump, writes no name of the base member and
    // calls nothing (other than an assertion) on a name that an existing assertion of the member reads.
    private bool Insertable(SyntaxNode node, Lazy<MemberNames> member, bool data) => node switch
    {
        ExpressionSyntax or ExpressionElementSyntax or SpreadElementSyntax => true,
        _ when data => false,
        SwitchSectionSyntax section => CheckDispatch.AnyNew(CheckDispatch.Labels(section), BaseValues),
        SwitchExpressionArmSyntax arm => CheckDispatch.AnyNew(CheckDispatch.Arm(arm), BaseValues),
        IfStatementSyntax { Else: null } branch when CheckDispatch.AnyNew(CheckDispatch.Constants(branch.Condition), BaseValues) ||
            OptIn(branch.Condition) => true,
        StatementSyntax statement => statement is not LocalFunctionStatementSyntax && CheckAssertionGuards.JumpNodes(statement).Length == 0 &&
            !Written(statement).Any(member.Value.Used.Contains) && !TouchesAsserted(statement, member.Value.Asserted),
        _ => false
    };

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

    // Fields with an explicit falsy initializer and auto-properties with a falsy or no initializer that the change declared (the
    // base has no field or property of that name). Excluded: a name used in an attribute, as an out or ref argument, as a
    // deconstruction target, in nameof or as a string literal (reflection), or written in a static constructor or module
    // initializer. Every other write must be new code that previously handled inputs do not reach: inside a member the base
    // did not have, inside a dispatch arm on a value new to the file, inside an if gated by opt-in state, a reset to a falsy
    // literal, or a direct read under a key new to the file (x["k"], x?["k"], GetEnvironmentVariable("k")). The set is the
    // greatest fixed point of that rule.
    private HashSet<string> OptInNames()
    {
        var previous = Members(beforeRoot).Select(row => row.Name).ToHashSet(StringComparer.Ordinal);
        var baseMembers = beforeRoot.DescendantNodes().OfType<BaseMethodDeclarationSyntax>().Select(Signature)
            .Concat(beforeRoot.DescendantNodes().OfType<LocalFunctionStatementSyntax>().Select(Signature)).ToHashSet(StringComparer.Ordinal);
        var strings = afterRoot.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(literal => literal.IsKind(SyntaxKind.StringLiteralExpression))
            .Select(literal => literal.Token.ValueText).ToHashSet(StringComparer.Ordinal);
        var names = Members(afterRoot).Where(row => row.OptIn && !previous.Contains(row.Name) && !strings.Contains(row.Name))
            .Select(row => row.Name).ToHashSet(StringComparer.Ordinal);
        var uses = afterRoot.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => names.Contains(name.Identifier.ValueText)).ToArray();
        foreach (var use in uses)
        {
            bool forbidden = use.Ancestors().Any(ancestor => ancestor is AttributeSyntax) ||
                use.Parent is ArgumentSyntax { RefKindKeyword.RawKind: not 0 } ||
                use.Ancestors().Any(ancestor => ancestor is InvocationExpressionSyntax
                    { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } }) ||
                use.Ancestors().Any(ancestor => ancestor is TupleExpressionSyntax tuple && tuple.Parent is AssignmentExpressionSyntax assignment &&
                    assignment.Left == tuple || ancestor is DeclarationExpressionSyntax) ||
                use.Ancestors().Any(ancestor => ancestor is ConstructorDeclarationSyntax constructor && constructor.Modifiers.Any(SyntaxKind.StaticKeyword) ||
                    ancestor is MethodDeclarationSyntax method && method.AttributeLists.SelectMany(list => list.Attributes)
                        .Any(attribute => LooseningContext.AttributeName(attribute.Name.ToString().Split('.').Last()) == "ModuleInitializer"));
            if (forbidden) names.Remove(use.Identifier.ValueText);
        }
        var writes = names.ToDictionary(name => name, name => afterRoot.DescendantNodes().Where(node => node switch
        {
            AssignmentExpressionSyntax assignment => Target(assignment.Left) == name,
            PostfixUnaryExpressionSyntax postfix => !postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) && Target(postfix.Operand) == name,
            PrefixUnaryExpressionSyntax prefix => Target(prefix.Operand) == name,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => Target(access.Expression) == name &&
                access.Name.Identifier.ValueText is not ("Contains" or "Any" or "ContainsKey" or "TryGetValue" or "Count"),
            _ => false
        }).ToArray(), StringComparer.Ordinal);
        bool NewKey(ExpressionSyntax value)
        {
            while (true)
            {
                if (value is CastExpressionSyntax cast) value = cast.Expression;
                else if (value is ParenthesizedExpressionSyntax parenthesized) value = parenthesized.Expression;
                else if (value is BinaryExpressionSyntax binary && (binary.IsKind(SyntaxKind.EqualsExpression) ||
                    binary.IsKind(SyntaxKind.CoalesceExpression)) && binary.Right is LiteralExpressionSyntax) value = binary.Left;
                else break;
            }
            var argument = value switch
            {
                ElementAccessExpressionSyntax element when element.ArgumentList.Arguments.Count == 1 => element.ArgumentList.Arguments[0].Expression,
                ConditionalAccessExpressionSyntax { WhenNotNull: ElementBindingExpressionSyntax binding } when binding.ArgumentList.Arguments.Count == 1 =>
                    binding.ArgumentList.Arguments[0].Expression,
                InvocationExpressionSyntax call when call.Expression.ToString().Split('.')[^1] == "GetEnvironmentVariable" &&
                    call.ArgumentList.Arguments.Count == 1 => call.ArgumentList.Arguments[0].Expression,
                _ => null
            };
            return argument is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) &&
                CheckDispatch.AnyNew([CheckDispatch.Value(literal)!], BaseValues);
        }
        bool Safe(SyntaxNode write, HashSet<string> current) =>
            write is AssignmentExpressionSyntax { Right: var value } assignment && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) &&
                (value is LiteralExpressionSyntax && Falsy(value, true) || NewKey(value)) ||
            write.Ancestors().Any(ancestor => ancestor switch
            {
                BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax => !baseMembers.Contains(Signature(ancestor)),
                IfStatementSyntax { Else: null } branch when write.Ancestors().Contains(branch.Statement) =>
                    CheckDispatch.AnyNew(CheckDispatch.Constants(branch.Condition), BaseValues) || Gated(branch.Condition, current),
                SwitchSectionSyntax section => CheckDispatch.AnyNew(CheckDispatch.Labels(section), BaseValues),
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

    // Fields and properties; OptIn: a field with an explicit falsy initializer, or an auto-property (accessors without bodies)
    // with a falsy or no initializer.
    private static IEnumerable<(string Name, bool OptIn)> Members(SyntaxNode root) => root.DescendantNodes().SelectMany(node => node switch
    {
        FieldDeclarationSyntax field => field.Declaration.Variables.Select(variable =>
            (variable.Identifier.ValueText, variable.Initializer != null && Falsy(variable.Initializer.Value, false))),
        PropertyDeclarationSyntax property => [(property.Identifier.ValueText, property.ExpressionBody == null &&
            property.AccessorList != null && property.AccessorList.Accessors.All(accessor => accessor.Body == null && accessor.ExpressionBody == null) &&
            (property.Initializer == null || Falsy(property.Initializer.Value, false)))],
        _ => Array.Empty<(string, bool)>()
    });

    // false, 0, "", null, default, or an empty collection created without constructor arguments.
    private static bool Falsy(ExpressionSyntax value, bool literalOnly) => value switch
    {
        LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.FalseLiteralExpression) || literal.IsKind(SyntaxKind.NullLiteralExpression) ||
            literal.IsKind(SyntaxKind.DefaultLiteralExpression) || CheckDispatch.Value(literal) is "n:0" or "s:",
        BaseObjectCreationExpressionSyntax creation when !literalOnly => creation.Initializer is not { Expressions.Count: > 0 } &&
            (creation.ArgumentList == null || creation.ArgumentList.Arguments.Count == 0),
        CollectionExpressionSyntax collection when !literalOnly => collection.Elements.Count == 0,
        _ => false
    };
}
