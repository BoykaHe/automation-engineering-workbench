using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// Dispatch tests for the guard and add-only narrowings: an equality or constant pattern between a discriminant (a variable of
// the member that only this file's own inputs reach) and a literal value. A dispatch arm on a value the base file never
// contained cannot take an input the base file handled.
internal static class CheckDispatch
{
    // The value of a string, character or numeric literal ("s:", "c:", "n:" plus its value); null for anything else, true,
    // false and null included.
    internal static string? Value(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => Value(parenthesized.Expression),
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => "s:" + literal.Token.ValueText,
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.CharacterLiteralExpression) => "c:" + literal.Token.ValueText,
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.NumericLiteralExpression) =>
            "n:" + Convert.ToDecimal(literal.Token.Value, System.Globalization.CultureInfo.InvariantCulture)
                .ToString(System.Globalization.CultureInfo.InvariantCulture),
        PrefixUnaryExpressionSyntax minus when minus.IsKind(SyntaxKind.UnaryMinusExpression) && Value(minus.Operand) is { } value &&
            value.StartsWith("n:", StringComparison.Ordinal) => "n:-" + value[2..],
        _ => null
    };

    // Every literal value of a file (see Value), and the predefined type keywords inside typeof.
    internal static HashSet<string> Values(SyntaxNode root) => root.DescendantNodes().Select(node => node switch
    {
        LiteralExpressionSyntax literal => Value(literal),
        TypeOfExpressionSyntax { Type: PredefinedTypeSyntax keyword } => "t:" + keyword.Keyword.ValueText,
        _ => null
    }).OfType<string>().ToHashSet(StringComparer.Ordinal);

    internal static bool AnyNew(string[]? values, HashSet<string> baseValues) =>
        values != null && values.Any(value => !baseValues.Contains(value));

    // A chain of member and literal-index element accesses (no calls) rooted at a local, a foreach or pattern variable, a parameter
    // of a lambda or local function, the top-level args, or a parameter of a private method or of a test fed only by InlineData.
    internal static bool Discriminant(ExpressionSyntax expression)
    {
        ExpressionSyntax root = expression;
        while (true)
        {
            if (root is ParenthesizedExpressionSyntax parenthesized) root = parenthesized.Expression;
            else if (root is MemberAccessExpressionSyntax access) root = access.Expression;
            else if (root is ElementAccessExpressionSyntax element &&
                element.ArgumentList.Arguments.All(argument => argument.Expression is LiteralExpressionSyntax)) root = element.Expression;
            else if (root is PostfixUnaryExpressionSyntax bang && bang.IsKind(SyntaxKind.SuppressNullableWarningExpression)) root = bang.Operand;
            else break;
        }
        if (root is not IdentifierNameSyntax { Identifier.ValueText: var name }) return false;
        foreach (var scope in root.Ancestors())
        {
            switch (scope)
            {
                case AnonymousFunctionExpressionSyntax lambda when Parameters(lambda).Contains(name):
                case LocalFunctionStatementSyntax local when local.ParameterList.Parameters.Any(parameter => parameter.Identifier.ValueText == name):
                    return true;
                case MethodDeclarationSyntax method:
                    if (method.ParameterList.Parameters.Any(parameter => parameter.Identifier.ValueText == name)) return OwnInputs(method);
                    return Declares(method, name);
                case BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or BasePropertyDeclarationSyntax:
                    return Declares(scope, name);
                case CompilationUnitSyntax unit:
                    return name == "args" || Declares(unit, name);
            }
        }
        return false;
    }

    private static IEnumerable<string> Parameters(AnonymousFunctionExpressionSyntax lambda) => lambda switch
    {
        SimpleLambdaExpressionSyntax simple => [simple.Parameter.Identifier.ValueText],
        ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters.Select(parameter => parameter.Identifier.ValueText),
        AnonymousMethodExpressionSyntax anonymous => anonymous.ParameterList?.Parameters.Select(parameter => parameter.Identifier.ValueText) ?? [],
        _ => []
    };

    private static bool Declares(SyntaxNode scope, string name) => scope.DescendantNodes().Any(node => node switch
    {
        VariableDeclaratorSyntax variable => variable.Parent?.Parent is LocalDeclarationStatementSyntax or ForStatementSyntax or UsingStatementSyntax &&
            variable.Identifier.ValueText == name,
        ForEachStatementSyntax loop => loop.Identifier.ValueText == name,
        SingleVariableDesignationSyntax designation => designation.Identifier.ValueText == name,
        _ => false
    });

    // A method whose parameters only this file feeds: private (no other access modifier), or a test that takes InlineData rows
    // and no MemberData or ClassData.
    private static bool OwnInputs(MethodDeclarationSyntax method)
    {
        var attributes = method.AttributeLists.SelectMany(list => list.Attributes)
            .Select(attribute => LooseningContext.AttributeName(attribute.Name.ToString().Split('.').Last())).ToArray();
        if (attributes.Contains("InlineData") && !attributes.Any(name => name is "MemberData" or "ClassData")) return true;
        return !method.Modifiers.Any(modifier => modifier.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or
            SyntaxKind.ProtectedKeyword);
    }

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
