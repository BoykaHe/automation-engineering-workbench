using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// Dispatch tests for the guard and add-only narrowings: an equality or constant pattern between a discriminant (a value that
// only literal test data or the program's own arguments feed, unchanged) and a literal value. A dispatch arm on a value the
// base file never contained cannot take an input the base file handled.
internal static class CheckDispatch
{
    // The value of a string, character or numeric literal: "s:" plus the unescaped string, "n:" plus the normalised number
    // (characters, integers, hexadecimal and real literals share one numeric domain); null for anything else, true, false and
    // null included.
    internal static string? Value(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => Value(parenthesized.Expression),
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => "s:" + literal.Token.ValueText,
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.CharacterLiteralExpression) && literal.Token.Value is char character =>
            Number(character),
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.NumericLiteralExpression) && literal.Token.Value is { } number =>
            NumericLiteral(number),
        PrefixUnaryExpressionSyntax minus when minus.IsKind(SyntaxKind.UnaryMinusExpression) && Value(minus.Operand) is { } value &&
            value.StartsWith("n:", StringComparison.Ordinal) => Number(-decimal.Parse(value[2..], System.Globalization.CultureInfo.InvariantCulture)),
        _ => null
    };

    // The value of a literal written as source text (see Value).
    internal static string? ValueOf(string literal) => Value(SyntaxFactory.ParseExpression(literal));

    // A floating-point literal outside the decimal range cannot prove that an arm is new.
    private static string? NumericLiteral(object number)
    {
        try { return Number(Convert.ToDecimal(number, System.Globalization.CultureInfo.InvariantCulture)); }
        catch (OverflowException) { return null; }
    }

    // A decimal without trailing zeros of its scale (3.0m and 3 are one value).
    private static string Number(decimal value) => "n:" + (value / 1.0000000000000000000000000000m)
        .ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Every literal value of a file (see Value), and the predefined type keywords inside typeof.
    internal static HashSet<string> Values(SyntaxNode root) => root.DescendantNodes().Select(node => node switch
    {
        LiteralExpressionSyntax literal => Value(literal),
        PrefixUnaryExpressionSyntax minus when minus.IsKind(SyntaxKind.UnaryMinusExpression) => Value(minus),
        TypeOfExpressionSyntax { Type: PredefinedTypeSyntax keyword } => "t:" + keyword.Keyword.ValueText,
        _ => null
    }).OfType<string>().ToHashSet(StringComparer.Ordinal);

    internal static bool AnyNew(string[]? values, HashSet<string> baseValues) =>
        values != null && values.Any(value => !baseValues.Contains(value));

    // A conjunction only needs one new value. A switch section can run through any of its labels.
    internal static bool AllNew(string[]? labels, HashSet<string> baseValues) =>
        labels is { Length: > 0 } && labels.All(label => !baseValues.Contains(label));

    // A discriminant is one of, never reassigned in its member:
    // (a) a parameter fed a literal by every InlineData row (attributes Theory, InlineData and Trait only);
    // (b) the program's arguments: args or args[<literal>] of top-level statements or of a static Main;
    // (c) a parameter of a private method whose every call site in the file passes, at that position, a literal or a
    //     discriminant of kind (a), (b) or (c) directly (no transform), and whose name is used nowhere else (no method group).
    // Locals, foreach and pattern variables and lambda parameters are never discriminants.
    internal static bool Discriminant(ExpressionSyntax expression) => Discriminant(expression, []);

    private static bool Discriminant(ExpressionSyntax expression, HashSet<MethodDeclarationSyntax> visiting)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized) expression = parenthesized.Expression;
        if (expression is ElementAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "args" } array } element &&
            element.ArgumentList.Arguments.Count == 1 && element.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax)
            return ProgramArguments(array);
        if (expression is not IdentifierNameSyntax { Identifier.ValueText: var name } identifier) return false;
        if (name == "args" && ProgramArguments(identifier)) return true;
        if (identifier.Ancestors().Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)) return false;
        var method = identifier.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (method == null) return false;
        int index = method.ParameterList.Parameters.IndexOf(parameter => parameter.Identifier.ValueText == name);
        if (index < 0 || Reassigned(method, name)) return false;
        var attributes = method.AttributeLists.SelectMany(list => list.Attributes)
            .Select(attribute => (Name: LooseningContext.AttributeName(attribute.Name.ToString().Split('.').Last()), attribute.ArgumentList)).ToArray();
        if (attributes.Any(each => each.Name == "Theory") && attributes.Any(each => each.Name == "InlineData") &&
            attributes.All(each => each.Name is "Theory" or "InlineData" or "Trait"))
            return attributes.Where(each => each.Name == "InlineData").All(row =>
                row.ArgumentList is { } list && index < list.Arguments.Count && list.Arguments[index] is { NameEquals: null, NameColon: null } argument &&
                Value(argument.Expression) != null);
        if (attributes.Length != 0 || method.Modifiers.Any(modifier => modifier.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or
            SyntaxKind.ProtectedKeyword) || !visiting.Add(method)) return false;
        var root = method.SyntaxTree.GetRoot();
        string methodName = method.Identifier.ValueText;
        var references = root.DescendantNodes().OfType<SimpleNameSyntax>().Where(simple => simple.Identifier.ValueText == methodName).ToArray();
        var calls = new List<InvocationExpressionSyntax>();
        foreach (var reference in references)
        {
            SyntaxNode target = reference.Parent is MemberAccessExpressionSyntax access && access.Name == reference ? access : reference;
            if (target.Parent is InvocationExpressionSyntax call && call.Expression == target) calls.Add(call);
            else return false;
        }
        if (calls.Count == 0) return false;
        string parameterName = method.ParameterList.Parameters[index].Identifier.ValueText;
        return calls.All(call =>
        {
            var arguments = call.ArgumentList.Arguments;
            var argument = arguments.FirstOrDefault(each => each.NameColon?.Name.Identifier.ValueText == parameterName) ??
                (index < arguments.Count && arguments[index].NameColon == null ? arguments[index] : null);
            return argument != null && argument.RefKindKeyword.IsKind(SyntaxKind.None) &&
                (Value(argument.Expression) != null || Discriminant(argument.Expression, visiting));
        });
    }

    // args of top-level statements, or the parameter args of a static Main.
    private static bool ProgramArguments(IdentifierNameSyntax args)
    {
        if (args.Ancestors().Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)) return false;
        var member = args.Ancestors().FirstOrDefault(ancestor => ancestor is MemberDeclarationSyntax and not GlobalStatementSyntax);
        if (member == null)
            return args.Ancestors().OfType<CompilationUnitSyntax>().FirstOrDefault() is { } unit && unit.Members.OfType<GlobalStatementSyntax>().Any() &&
                !Reassigned(unit, "args") && !unit.DescendantNodes().Any(node => node is VariableDeclaratorSyntax { Identifier.ValueText: "args" } ||
                    node is ParameterSyntax { Identifier.ValueText: "args" });
        return member is MethodDeclarationSyntax { Identifier.ValueText: "Main" } main && main.Modifiers.Any(SyntaxKind.StaticKeyword) &&
            main.ParameterList.Parameters.Count == 1 && main.ParameterList.Parameters[0].Identifier.ValueText == "args" && !Reassigned(main, "args");
    }

    // Whether a scope writes the name (assignment, deconstruction, ++/--, out/ref argument).
    private static bool Reassigned(SyntaxNode scope, string name) => scope.DescendantNodes().Any(node => node switch
    {
        AssignmentExpressionSyntax assignment => Names(assignment.Left).Contains(name),
        PostfixUnaryExpressionSyntax postfix => !postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) && Names(postfix.Operand).Contains(name),
        PrefixUnaryExpressionSyntax prefix => (prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression)) &&
            Names(prefix.Operand).Contains(name),
        ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None) && Names(argument.Expression).Contains(name),
        _ => false
    });

    private static IEnumerable<string> Names(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax identifier => [identifier.Identifier.ValueText],
        TupleExpressionSyntax tuple => tuple.Arguments.SelectMany(argument => Names(argument.Expression)),
        ParenthesizedExpressionSyntax parenthesized => Names(parenthesized.Expression),
        _ => []
    };

    private static IEnumerable<ExpressionSyntax> Terms(ExpressionSyntax expression) =>
        expression is ParenthesizedExpressionSyntax parenthesized ? Terms(parenthesized.Expression)
        : expression is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.LogicalAndExpression) ? Terms(binary.Left).Concat(Terms(binary.Right))
        : [expression];

    // The values a condition dispatches on: the discriminating terms (discriminant == literal, literal == discriminant,
    // discriminant is literal) of a conjunction; null when it has none. typeOfKeyword also accepts discriminant ==
    // typeof(<predefined type>) (the else branch of such a test).
    internal static string[]? Constants(ExpressionSyntax condition, bool typeOfKeyword = false)
    {
        string? Tested(ExpressionSyntax term) => term switch
        {
            BinaryExpressionSyntax equal when equal.IsKind(SyntaxKind.EqualsExpression) =>
                Value(equal.Right) is { } right && Discriminant(equal.Left) ? right :
                Value(equal.Left) is { } left && Discriminant(equal.Right) ? left :
                typeOfKeyword && equal.Right is TypeOfExpressionSyntax { Type: PredefinedTypeSyntax keyword } && Discriminant(equal.Left)
                    ? "t:" + keyword.Keyword.ValueText : null,
            IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax constant } pattern when Discriminant(pattern.Expression) =>
                Value(constant.Expression),
            _ => null
        };
        var values = Terms(condition).Select(Tested).OfType<string>().ToArray();
        return values.Length == 0 ? null : values;
    }

    // The label values of a switch section on a discriminant, when every label is a literal case.
    internal static string[]? Labels(SwitchSectionSyntax section) =>
        section.Parent is SwitchStatementSyntax switched && Discriminant(switched.Expression) &&
        section.Labels.All(label => label is CaseSwitchLabelSyntax { Value: var value } && Value(value) != null)
            ? section.Labels.OfType<CaseSwitchLabelSyntax>().Select(label => Value(label.Value)!).ToArray() : null;

    internal static string[]? Arm(SwitchExpressionArmSyntax arm) =>
        arm is { Pattern: ConstantPatternSyntax pattern, WhenClause: null } && arm.Parent is SwitchExpressionSyntax switched &&
        Discriminant(switched.GoverningExpression) && Value(pattern.Expression) is { } value ? [value] : null;
}
