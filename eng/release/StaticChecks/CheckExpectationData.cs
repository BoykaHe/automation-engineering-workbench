using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// Names one test source uses where an expectation can feed a check: direct assertion arguments, helper-call arguments (kept
// with the call so that the full-tree helper set can resolve them), helper bodies, and member initializers or bodies (data
// providers, and expectation members that build on other expectation members). A local assigned from an expression adds that
// expression's names one hop (var measured = Baselines.Releases[release]; Assert.True(cards >= measured.DeniedPairs)).
internal sealed record ExpectationRefs(string[] Asserted, ArgumentNames[] HelperArguments, ArgumentNames[] Bodies, MemberNames[] Members);
internal sealed record ArgumentNames(CallRef? Call, string? Key, string[] Names);
internal sealed record MemberNames(string Type, string Member, string[] Names);

// expectation-changed: a paired expectation member of a changed test source (a field, property, const, static readonly, local
// const or local whose initializer is a literal or an object, collection, array or dictionary initializer, and whose
// simple name the merge-base or HEAD tree uses as above) lost or changed an initializer element, or changed its scalar value.
internal static class CheckExpectationData
{
    // Name keys: "@<containing type>/<name>" for a simple name, "." + <qualifier's last name> + "." + <name> for Type.Member.
    private static string[] Names(SyntaxNode? node) => node == null ? [] : node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
        .Select(Key).Distinct(StringComparer.Ordinal).ToArray();

    private static string Key(IdentifierNameSyntax name) =>
        name.Parent is MemberAccessExpressionSyntax access && access.Name == name && access.Expression is not (ThisExpressionSyntax or BaseExpressionSyntax)
            ? "." + access.Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                GenericNameSyntax generic => generic.Identifier.ValueText,
                MemberAccessExpressionSyntax inner => inner.Name.Identifier.ValueText,
                _ => ""
            } + "." + name.Identifier.ValueText
            : "@" + CheckLoosening.ContainingType(name) + "/" + name.Identifier.ValueText;

    private static string Simple(string key) => key[(key.LastIndexOfAny(['/', '.']) + 1)..];

    // A type member is referenced by its simple name inside its declaring type or by Type.Member anywhere.
    internal static bool Referenced(HashSet<string> names, string type, string member) =>
        names.Contains("@" + type + "/" + member) || names.Contains("." + type.Split('.')[^1] + "." + member);

    internal static ExpectationRefs Read(SyntaxNode root, bool console)
    {
        var asserted = new HashSet<string>(StringComparer.Ordinal);
        var arguments = new List<ArgumentNames>();
        var bodies = new List<ArgumentNames>();
        void Scope(IEnumerable<SyntaxNode> statements)
        {
            var locals = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var node in statements.SelectMany(statement => statement.DescendantNodesAndSelf()))
            {
                if (node is VariableDeclaratorSyntax { Initializer: { } initializer } variable)
                    locals[variable.Identifier.ValueText] = Names(initializer.Value);
                else if (node is AssignmentExpressionSyntax { Left: IdentifierNameSyntax target } assignment)
                    locals[target.Identifier.ValueText] = [.. locals.GetValueOrDefault(target.Identifier.ValueText) ?? [], .. Names(assignment.Right)];
            }
            string[] Expand(IEnumerable<string> names) => names.SelectMany(name =>
                    name.StartsWith('@') && locals.TryGetValue(Simple(name), out var more) ? more.Prepend(name) : [name])
                .Distinct(StringComparer.Ordinal).ToArray();
            var direct = statements.SelectMany(statement => CheckLoosening.Assertions(statement, console)).OfType<InvocationExpressionSyntax>()
                .ToHashSet();
            foreach (var call in direct) asserted.UnionWith(Expand(Names(call.ArgumentList)));
            foreach (var call in statements.SelectMany(statement => statement.DescendantNodesAndSelf()).OfType<InvocationExpressionSyntax>()
                .Where(call => !direct.Contains(call) && call.ArgumentList.Arguments.Count != 0))
                if (Expand(Names(call.ArgumentList)) is { Length: > 0 } names) arguments.Add(new(TestIndex.Call(call), null, names));
        }
        foreach (var node in root.DescendantNodes().Where(node => node is MethodDeclarationSyntax or LocalFunctionStatementSyntax))
        {
            SyntaxNode? body = node switch
            {
                MethodDeclarationSyntax method => (SyntaxNode?)method.Body ?? method.ExpressionBody,
                LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody,
                _ => null
            };
            if (body == null) continue;
            string key = node is MethodDeclarationSyntax declared ? TestIndex.MethodKey(declared) : TestIndex.LocalKey((LocalFunctionStatementSyntax)node);
            bodies.Add(new(null, key, Names(body)));
            if (node is MethodDeclarationSyntax) Scope([body]);
        }
        if (root is CompilationUnitSyntax unit && unit.Members.OfType<GlobalStatementSyntax>().ToArray() is { Length: > 0 } globals)
            Scope(globals);
        var members = new List<MemberNames>();
        foreach (var member in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            string type = CheckLoosening.ContainingType(member);
            switch (member)
            {
                case BaseFieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables)
                        members.Add(new(type, variable.Identifier.ValueText, Names(variable.Initializer?.Value)));
                    break;
                case PropertyDeclarationSyntax property:
                    members.Add(new(type, property.Identifier.ValueText, Names((SyntaxNode?)property.Initializer ?? (SyntaxNode?)property.ExpressionBody ??
                        property.AccessorList)));
                    break;
                case MethodDeclarationSyntax method:
                    members.Add(new(type, method.Identifier.ValueText, Names((SyntaxNode?)method.Body ?? method.ExpressionBody)));
                    break;
            }
        }
        return new(asserted.ToArray(), arguments.ToArray(), bodies.ToArray(), members.ToArray());
    }

    // The value of a declarator when it makes the declarator an expectation member, else null.
    private static ExpressionSyntax? Value(VariableDeclaratorSyntax variable) => variable.Initializer?.Value is { } value && Expectation(value)
        ? value : null;

    private static bool Expectation(ExpressionSyntax value) => value switch
    {
        LiteralExpressionSyntax => true,
        PrefixUnaryExpressionSyntax { Operand: LiteralExpressionSyntax } => true,
        BaseObjectCreationExpressionSyntax { Initializer: not null } or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or
            CollectionExpressionSyntax or InitializerExpressionSyntax => true,
        _ => false
    };

    private static IEnumerable<ExpressionSyntax>? Elements(ExpressionSyntax value) => value switch
    {
        BaseObjectCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
        ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
        ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
        InitializerExpressionSyntax initializer => initializer.Expressions,
        CollectionExpressionSyntax collection => collection.Elements.Select(element => element switch
        {
            ExpressionElementSyntax expression => expression.Expression,
            SpreadElementSyntax spread => spread.Expression,
            _ => null
        }).OfType<ExpressionSyntax>(),
        _ => null
    };

    // Scope: the body or top-level program of a local member; null for type members.
    private sealed record Member(string Key, string Name, ExpressionSyntax Value, SyntaxNode? Scope = null);

    private static Member[] Members(SyntaxNode root)
    {
        var rows = new List<Member>();
        foreach (var node in root.DescendantNodes())
            switch (node)
            {
                case BaseFieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables)
                        if (Value(variable) is { } value)
                            rows.Add(new(CheckLoosening.ContainingType(field) + "/" + variable.Identifier.ValueText, variable.Identifier.ValueText, value));
                    break;
                case PropertyDeclarationSyntax { Initializer.Value: { } value } property when Expectation(value):
                    rows.Add(new(CheckLoosening.ContainingType(property) + "/" + property.Identifier.ValueText, property.Identifier.ValueText, value));
                    break;
                case PropertyDeclarationSyntax { ExpressionBody.Expression: { } value } property when Expectation(value):
                    rows.Add(new(CheckLoosening.ContainingType(property) + "/" + property.Identifier.ValueText, property.Identifier.ValueText, value));
                    break;
                case LocalDeclarationStatementSyntax local:
                    var owner = local.Ancestors().FirstOrDefault(ancestor => ancestor is MemberDeclarationSyntax and not GlobalStatementSyntax);
                    var scope = owner ?? local.Ancestors().OfType<CompilationUnitSyntax>().First();
                    string prefix = owner is MethodDeclarationSyntax method
                        ? CheckLoosening.ContainingType(method) + "/" + method.Identifier.ValueText + CheckLoosening.Tokens(method.ParameterList)
                        : owner == null ? "<top-level>" : CheckLoosening.ContainingType(owner) + "/<member>";
                    foreach (var variable in local.Declaration.Variables)
                        if (Value(variable) is { } value)
                            rows.Add(new(prefix + "/" + variable.Identifier.ValueText, variable.Identifier.ValueText, value, scope));
                    break;
            }
        return rows.ToArray();
    }

    internal static void Scan(IEnumerable<CheckChange> changes, Func<string, bool> testSource, LooseningContext ctx, RenameMap renames,
        List<ReviewFinding> findings)
    {
        var referenced = ctx.Base.ExpectationNames();
        referenced.UnionWith(ctx.Head.ExpectationNames());
        foreach (var change in changes.Where(change => change.Before != null && change.After != null && testSource(change.OldPath)))
        {
            var before = Members(CheckLoosening.Parse(change.Before!));
            if (before.Length == 0) continue;
            var after = Members(CheckLoosening.Parse(change.After!)).ToLookup(member => member.Key, StringComparer.Ordinal);
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            bool console = CheckLoosening.ConsoleAssertions(change.OldPath, true);
            foreach (var member in before)
            {
                int index = seen.GetValueOrDefault(member.Key);
                seen[member.Key] = index + 1;
                if (after[member.Key].ElementAtOrDefault(index) is not { } current) continue;
                bool used = member.Scope == null ? Referenced(referenced, member.Key[..member.Key.LastIndexOf('/')], member.Name)
                    : LocalUsed(member, console, ctx.Base) || LocalUsed(current, console, ctx.Head);
                if (used) Compare(change.OldPath, member, current, renames, findings);
            }
        }
    }

    // A local member counts when its scope's assertions or helper calls use its name, directly or through one local.
    private static bool LocalUsed(Member member, bool console, TestIndex helpers)
    {
        var scope = member.Scope!;
        var names = CheckLoosening.Assertions(scope, console, helpers).OfType<InvocationExpressionSyntax>()
            .SelectMany(call => Names(call.ArgumentList)).Select(Simple).ToHashSet(StringComparer.Ordinal);
        if (names.Contains(member.Name)) return true;
        return scope.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(variable => names.Contains(variable.Identifier.ValueText) &&
            Names(variable.Initializer?.Value).Select(Simple).Contains(member.Name, StringComparer.Ordinal));
    }

    private static void Compare(string path, Member previous, Member current, RenameMap renames, List<ReviewFinding> findings)
    {
        string oldText = CheckLoosening.Tokens(previous.Value), newText = CheckLoosening.Tokens(current.Value);
        if (oldText == newText || renames.Tokens(previous.Value) == newText) return;
        int line = previous.Value.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var scope = new ChangeScope(previous.Value.SyntaxTree.GetRoot(), current.Value.SyntaxTree.GetRoot());
        var root = current.Value.SyntaxTree.GetRoot();
        if (Elements(previous.Value) is not { } elements)
        {
            if (previous.Name.StartsWith("Max", StringComparison.Ordinal) && Bound(root, previous.Name) &&
                Number(previous.Value) is { } oldNumber && Number(current.Value) is { } newNumber && newNumber < oldNumber)
                return;
            findings.Add(new(path, "expectation-changed", previous.Key + ":" + CheckLoosening.Hash(oldText) + "->" + CheckLoosening.Hash(newText),
                "Expectation value changed: " + previous.Key + " = " + oldText + " -> " + newText, line));
            return;
        }
        var available = (Elements(current.Value) ?? []).Select(element => (Node: element, Text: CheckLoosening.Tokens(element))).ToList();
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var unmatched = new List<(ExpressionSyntax Element, string Text, int Occurrence)>();
        foreach (var element in elements)
        {
            string text = CheckLoosening.Tokens(element);
            int occurrence = occurrences.GetValueOrDefault(text) + 1;
            occurrences[text] = occurrence;
            string renamed = renames.Tokens(element);
            int index = available.FindIndex(candidate => candidate.Text == text || candidate.Text == renamed);
            if (index >= 0) { available.RemoveAt(index); continue; }
            unmatched.Add((element, text, occurrence));
        }
        foreach (var (element, text, occurrence) in unmatched)
        {
            // An element that only gained nested array or collection elements (ChangeScope.AddOnly in data mode: no appended
            // constructor argument and no added initializer member) is kept.
            int grown = available.FindIndex(candidate => scope.AddOnly(element, candidate.Node, element, data: true));
            if (grown >= 0) { available.RemoveAt(grown); continue; }
            if (Tightened(root, previous.Name, element, available.Select(candidate => candidate.Node))) continue;
            findings.Add(new(path, "expectation-changed", previous.Key + ":" + CheckLoosening.Hash(text) + ":" + occurrence,
                "Expectation element removed or changed: " + previous.Key + ": " + text, element.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
        }
    }

    // Allow-lists (Allowed*, Allow*) that the file compares exactly (Assert.Equal, Except, SetEquals): dropping an element
    // tightens the check. Maxima (Maximum*, Max*) whose every use in the file is a bare upper bound (Bound): lowering a value
    // tightens the check; a dropped key of a maximum map is always reported.
    private static bool Tightened(SyntaxNode root, string name, ExpressionSyntax element, IEnumerable<SyntaxNode> remaining)
    {
        bool allowList = name.StartsWith("Allow", StringComparison.Ordinal), maximum = name.StartsWith("Max", StringComparison.Ordinal);
        if (!allowList && !maximum) return false;
        string? Key(SyntaxNode node) => node is AssignmentExpressionSyntax { Left: ImplicitElementAccessSyntax access } ? CheckLoosening.Tokens(access) : null;
        var counterpart = Key(element) is { } key ? remaining.FirstOrDefault(candidate => Key(candidate) == key) : null;
        if (counterpart == null) return allowList && Exact(root, name);
        return maximum && Bound(root, name) && element is AssignmentExpressionSyntax { Right: var oldValue } &&
            counterpart is AssignmentExpressionSyntax { Right: var newValue } && Number(oldValue) is { } before &&
            Number(newValue) is { } after && after < before;
    }

    private static bool EveryUse(SyntaxNode root, string name, Func<ExpressionSyntax, bool> matches)
    {
        var uses = root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(identifier => identifier.Identifier.ValueText == name).ToArray();
        return uses.Length != 0 && uses.All(use =>
            matches(use.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } owner && owner.Name == use ? owner : use));
    }

    // Only direct arguments of positive assertions count. A negation, a nested call or a named argument can reverse the test.
    private static bool Asserted(ExpressionSyntax value, string method, int count, int? index = null) =>
        value.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax
            { Expression: MemberAccessExpressionSyntax access } } list } argument &&
        access.Name.Identifier.ValueText == method && access.Expression.ToString() is "Assert" or "Xunit.Assert" or "global::Xunit.Assert" &&
        list.Arguments.Count == count && list.Arguments.All(each => each.NameColon == null) && (index == null || list.Arguments[index.Value] == argument);

    // Dropping an entry from allowed.Except(actual) can hide a missing item. Only actual.Except(allowed) tightens the check.
    private static bool Exact(SyntaxNode root, string name) => EveryUse(root, name, use =>
    {
        if (Asserted(use, "Equal", 2)) return true;
        if (use.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetEquals", Parent: InvocationExpressionSyntax call } receiver &&
            receiver.Expression == use && call.ArgumentList.Arguments.Count == 1) return Asserted(call, "True", 1);
        return use.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax
            { Expression: MemberAccessExpressionSyntax access } comparison } list } && list.Arguments.Count == 1 &&
            (access.Name.Identifier.ValueText == "SetEquals" && Asserted(comparison, "True", 1) ||
                access.Name.Identifier.ValueText == "Except" && Asserted(comparison, "Empty", 1));
    });

    // Every use of the name (M, this.M, M[k]) must be a direct upper bound in Assert.True or Assert.InRange.
    private static bool Bound(SyntaxNode root, string name) => EveryUse(root, name, use =>
    {
        var bound = use.Parent is ElementAccessExpressionSyntax element && element.Expression == use ? element : use;
        if (bound.Parent is BinaryExpressionSyntax binary && Asserted(binary, "True", 1))
            return binary.IsKind(SyntaxKind.LessThanOrEqualExpression) && binary.Right == bound ||
                binary.IsKind(SyntaxKind.GreaterThanOrEqualExpression) && binary.Left == bound;
        return Asserted(bound, "InRange", 3, 2);
    });

    private static double? Number(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.NumericLiteralExpression) =>
            Convert.ToDouble(literal.Token.Value, System.Globalization.CultureInfo.InvariantCulture),
        PrefixUnaryExpressionSyntax { RawKind: var kind, Operand: var operand } when kind == (int)SyntaxKind.UnaryMinusExpression => -Number(operand),
        _ => null
    };
}
