using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

internal static class CheckLoosening
{
    internal static void AddJobs(MergeCheck.Plan plan, string baseRef, string dotnet, string output)
    {
        if (plan.DocsOnly) return;
        plan.Checks.Add(new("check-loosening", dotnet,
            [typeof(Program).Assembly.Location, "check-loosening", "-Base", baseRef]));
        plan.Checks.Add(new("complexity-report", dotnet,
            [typeof(Program).Assembly.Location, "complexity-report", "-Base", baseRef, "-Output", Path.Combine(output, "complexity-report.md")]));
    }

    internal static string Tokens(SyntaxNode node) => string.Join(" ", node.DescendantTokens().Select(token => token.Text));
    private static string SingleLine(SyntaxNode node) => node.ToString().ReplaceLineEndings("\\n");
    internal static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SyntaxTree, string> Sources = new();

    // One parse per distinct text during a Scan call (the changed files are read by several rules).
    [ThreadStatic] private static Dictionary<string, SyntaxNode>? parses;

    internal static SyntaxNode Parse(string source)
    {
        if (parses != null && parses.TryGetValue(source, out var known)) return known;
        var tree = CSharpSyntaxTree.ParseText(
            System.Text.RegularExpressions.Regex.Replace(source, @"(?m)^[ \t]*#(?:if|elif|else|endif|define|undef)\b[^\r\n]*",
                match => new string(' ', match.Length)));
        Sources.AddOrUpdate(tree, source);
        var root = tree.GetRoot();
        if (parses != null) parses[source] = root;
        return root;
    }

    // The text Parse received, directive lines included; positions in the tree are positions in this text.
    internal static string? Original(SyntaxTree tree) => Sources.TryGetValue(tree, out var source) ? source : null;

    // context == null scans with the legacy rules and no full-tree knowledge (unit tests of the older rules).
    internal static List<ReviewFinding> Scan(IEnumerable<CheckChange> changes, Func<string, bool>? testSource = null,
        RenameMap? renames = null, LooseningContext? context = null)
    {
        var outer = parses;
        parses ??= new(StringComparer.Ordinal);
        try { return ScanParsed(changes, testSource, renames, context); }
        finally { parses = outer; }
    }

    private static List<ReviewFinding> ScanParsed(IEnumerable<CheckChange> changes, Func<string, bool>? testSource,
        RenameMap? renames, LooseningContext? context)
    {
        renames ??= RenameMap.Empty;
        var ctx = context ?? LooseningContext.Legacy;
        bool programs = ctx.Has(LooseningRules.AssertionHelpers);
        var findings = new List<ReviewFinding>();
        // Test data files outside the scanned source kinds: only content changes count, and only under the fixture rule.
        // With the moved-fixture rule a fixture moved out of tests/ (to a path that is not a scanned source) is compared too.
        var fixtures = changes.Where(change => ReviewChangeSet.Fixture(change.OldPath) && (ReviewChangeSet.Fixture(change.Path) ||
            ctx.Has(LooseningRules.MovedFixtures) && !ReviewChangeSet.Relevant(change.Path))).ToArray();
        changes = changes.Except(fixtures).ToArray();
        if (ctx.Has(LooseningRules.Fixtures)) Fixtures(fixtures, findings);
        testSource ??= path => path.StartsWith("tests/", StringComparison.Ordinal) &&
            Path.GetExtension(path) is ".cs" or ".py" || CheckScript(path) &&
            Path.GetExtension(path) is ".cs" or ".py";
        if (programs)
        {
            var registered = testSource;
            testSource = path => registered(path) || TestIndex.CheckProgram(path);
        }
        bool TestFile(CheckChange change) => change.OldPath.StartsWith("tests/", StringComparison.Ordinal) ||
            CheckScript(change.OldPath) || programs && TestIndex.CheckProgram(change.OldPath) ||
            change.OldPath.EndsWith(".cs", StringComparison.Ordinal) && Parse(change.Before ?? "").DescendantNodes()
                .OfType<MethodDeclarationSyntax>().Any(method => IsTest(method, ctx));
        var rows = changes.Where(change => !(ReviewChangeSet.Regenerated(change.Path) && ReviewChangeSet.Regenerated(change.OldPath)))
            .Select(change => change.Before != null && change.After != null &&
                change.Path != change.OldPath && Path.GetExtension(change.OldPath) is ".cs" or ".py" && TestFile(change) &&
                (Path.GetExtension(change.Path) != Path.GetExtension(change.OldPath) || !testSource(change.Path))
            ? new CheckChange(change.OldPath, change.OldPath, change.Before, null) : change).ToArray();
        var sourceRows = rows.Where(change => change.Path.EndsWith(".cs", StringComparison.Ordinal)).ToArray();
        CSharp(sourceRows, findings, renames, ctx);
        TopLevel(sourceRows, findings, renames, ctx);
        TheoryData(sourceRows, findings, renames, ctx);
        PythonCheckChanges.Scan(rows.Where(change => change.Path.EndsWith(".py", StringComparison.Ordinal)), findings);
        if (ctx.Has(LooseningRules.ShadowedAssertions)) CheckAssertionShadows.Scan(ctx, findings);
        bool TestSourcePath(string path) => testSource(path) || path.StartsWith("tests/", StringComparison.Ordinal) ||
            CheckScript(path) || TestIndex.CheckProgram(path);
        if (ctx.Has(LooseningRules.DefineChanges))
            foreach (var change in sourceRows.Where(change => change.Before != null && change.After != null && TestSourcePath(change.OldPath)))
                CheckAssertionGuards.Defines(change, findings);
        if (ctx.Has(LooseningRules.ExpectationData)) CheckExpectationData.Scan(sourceRows, TestSourcePath, ctx, renames, findings);
        if (ctx.Has(LooseningRules.TestFramework))
            CheckTestFramework.Scan(sourceRows.Where(change => TestSourcePath(change.OldPath) || TestSourcePath(change.Path)).ToArray(), ctx,
                renames, findings);
        foreach (var change in rows)
        {
            if (change.After == null && Path.GetExtension(change.OldPath) is not (".csproj" or ".props") &&
                (change.Path.StartsWith("tests/", StringComparison.Ordinal) ||
                CheckScript(change.Path) || programs && TestIndex.CheckProgram(change.Path)))
            {
                findings.Add(new(change.OldPath, "check-file-deleted", "file:" + Hash(change.Before ?? ""), "Check/test file deleted"));
                continue;
            }
            CheckLimitChanges.Scan(change, findings);
            bool msbuild = ctx.Has(LooseningRules.MsBuild);
            bool imported = msbuild && (ctx.TestScope.Contains(change.Path) || ctx.TestScope.Contains(change.OldPath));
            TestExclusions.Scan(change, findings, imported);
            if (msbuild) CheckMsBuildChanges.Scan(change, TestExclusions.TestScope(change.Path) || imported, findings,
                ctx.Has(LooseningRules.AnalyzerCoverage), ctx.BaseAnalyzer);
            if (ctx.Has(LooseningRules.AnalyzerSuppressions)) CheckAnalyzerCoverage.Suppressions(change, findings);
        }
        return findings.OrderBy(row => row.Path, StringComparer.Ordinal).ThenBy(row => row.Kind, StringComparer.Ordinal)
            .ThenBy(row => row.Identifier, StringComparer.Ordinal).ToList();
    }

    private static void Fixtures(IEnumerable<CheckChange> changes, List<ReviewFinding> findings)
    {
        static string Content(string text) => Hash(text.Replace("\r\n", "\n", StringComparison.Ordinal));
        foreach (var change in changes.Where(change => change.Before != null &&
            !(ReviewChangeSet.Regenerated(change.OldPath) && ReviewChangeSet.Regenerated(change.Path))))
        {
            string before = Content(change.Before!), after = change.After == null ? "deleted" : Content(change.After);
            if (before == after) continue;
            findings.Add(new(change.OldPath, "fixture-changed", before + "->" + after,
                change.After == null ? "Test data file deleted" : "Test data file changed"));
        }
    }

    internal static string ContainingType(SyntaxNode node)
    {
        var namespaces = node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(ns => ns.Name.ToString());
        var types = node.Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(type => type.Identifier.Text);
        return string.Join(".", namespaces.Concat(types));
    }

    private static string MemberName(MethodDeclarationSyntax method) => ContainingType(method) + "/" + method.Identifier.Text;
    private static string Member(MethodDeclarationSyntax method) => MemberName(method) + Tokens(method.ParameterList);

    // Fact, Theory and TestMethod; with the discoverability rules also attribute classes in test sources derived from them.
    private static bool IsTest(MethodDeclarationSyntax method, LooseningContext ctx) => method.AttributeLists.SelectMany(list => list.Attributes)
        .Any(attribute => ctx.TestAttributes.Contains(LooseningContext.AttributeName(attribute.Name.ToString().Split('.').Last())));

    private static IEnumerable<string> Skips(MethodDeclarationSyntax method) => method.AttributeLists.SelectMany(list => list.Attributes)
        .SelectMany(attribute => attribute.ArgumentList?.Arguments ?? default)
        .Where(argument => argument.NameEquals?.Name.Identifier.Text is "Skip" or "SkipWhen" or "SkipUnless")
        .Select(Tokens);

    // Check scripts live in eng/scripts/checks/ (scripts/checks/ before the 6A-3 move; base revisions still carry that path).
    internal static bool CheckScript(string path) => path.StartsWith("scripts/checks/", StringComparison.Ordinal) ||
        path.StartsWith("eng/scripts/checks/", StringComparison.Ordinal);

    // Check programs (src/**/build/Test-*.cs) take console assertions under the assertion-helper rules.
    internal static bool ConsoleAssertions(string path, bool programs = false) => path.StartsWith("tests/", StringComparison.Ordinal) ||
        path.StartsWith("scripts/", StringComparison.Ordinal) || path.StartsWith("eng/scripts/", StringComparison.Ordinal) ||
        path.StartsWith("content/scripts/", StringComparison.Ordinal) || programs && TestIndex.CheckProgram(path);

    private static bool ConsoleAssertions(string path, LooseningContext ctx) =>
        ConsoleAssertions(path, ctx.Has(LooseningRules.AssertionHelpers));

    // helpers, when given, adds calls to assertion helpers of that side's full test tree.
    internal static IEnumerable<SyntaxNode> Assertions(SyntaxNode syntax, bool console, TestIndex? helpers = null) =>
        syntax.DescendantNodes().Where(node => node switch
    {
        InvocationExpressionSyntax invocation =>
            console && (invocation.Expression is IdentifierNameSyntax name && name.Identifier.Text is "Check" or "check" ||
                invocation.Expression is MemberAccessExpressionSyntax helper && helper.Name.Identifier.Text is "Check" or "check") ||
            invocation.Expression is MemberAccessExpressionSyntax access &&
                access.Expression.ToString().Split('.').Last() is "Assert" or "CollectionAssert" or "StringAssert" || IsTheoryDataAdd(invocation) ||
            helpers != null && !StatementLambda(invocation) && helpers.IsHelperCall(invocation),
        AttributeSyntax attribute => attribute.Name.ToString().Split('.').Last() is
            "InlineData" or "MemberData" or "TheoryData" or "InlineDataAttribute" or "MemberDataAttribute" or "TheoryDataAttribute",
        _ => false
    });

    // A helper call that wraps a statement body (wpf.Run(() => { ... })) is not one assertion; the assertions inside it count.
    private static bool StatementLambda(InvocationExpressionSyntax invocation) => invocation.ArgumentList.Arguments
        .Any(argument => argument.Expression.DescendantNodesAndSelf().Any(node =>
            node is AnonymousFunctionExpressionSyntax { Block: not null }));

    private static bool IsTheoryDataAdd(InvocationExpressionSyntax invocation)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "Add" } access) return false;
        string name = access.Expression.ToString();
        var owner = invocation.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        return owner != null && owner.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(variable =>
            variable.Identifier.Text == name && (variable.Parent is VariableDeclarationSyntax declaration &&
            declaration.Type.ToString().Contains("TheoryData", StringComparison.Ordinal) ||
            variable.Initializer?.Value is ObjectCreationExpressionSyntax creation &&
            creation.Type.ToString().Contains("TheoryData", StringComparison.Ordinal)));
    }

    internal static bool StricterCondition(string before, string after, bool negate = false)
    {
        if (before == after) return true;
        ExpressionSyntax ParseCondition(string text)
        {
            if (text.StartsWith("assert ", StringComparison.Ordinal)) text = text[7..];
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\band\b", "&&");
            return SyntaxFactory.ParseExpression(text);
        }
        ExpressionSyntax Unwrap(ExpressionSyntax expression) => expression is ParenthesizedExpressionSyntax parentheses
            ? Unwrap(parentheses.Expression) : expression;
        IEnumerable<ExpressionSyntax> Terms(ExpressionSyntax expression)
        {
            expression = Unwrap(expression);
            return !negate && expression is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.LogicalAndExpression)
                ? Terms(binary.Left).Concat(Terms(binary.Right)) : [expression];
        }
        bool Bound(ExpressionSyntax oldExpression, ExpressionSyntax newExpression)
        {
            oldExpression = Unwrap(oldExpression); newExpression = Unwrap(newExpression);
            if (Tokens(oldExpression) == Tokens(newExpression)) return true;
            if (oldExpression is not BinaryExpressionSyntax oldBinary || newExpression is not BinaryExpressionSyntax newBinary ||
                oldBinary.Kind() != newBinary.Kind() || Tokens(oldBinary.Left) != Tokens(newBinary.Left) ||
                oldBinary.Kind() is not (SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression or
                    SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression)) return false;
            if (!double.TryParse(Tokens(oldBinary.Right), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double oldNumber) ||
                !double.TryParse(Tokens(newBinary.Right), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double newNumber)) return false;
            bool minimum = oldBinary.OperatorToken.Text.StartsWith('>') != negate;
            return minimum ? newNumber >= oldNumber : newNumber <= oldNumber;
        }
        var oldCondition = ParseCondition(before); var newCondition = ParseCondition(after);
        if (oldCondition.ContainsDiagnostics || newCondition.ContainsDiagnostics) return false;
        var remaining = Terms(newCondition).ToList();
        foreach (var term in Terms(oldCondition))
        {
            int match = remaining.FindIndex(candidate => Bound(term, candidate));
            if (match < 0) return false;
            remaining.RemoveAt(match);
        }
        return true;
    }

    private static bool Stronger(SyntaxNode before, SyntaxNode after)
    {
        if (before is not InvocationExpressionSyntax oldCall || after is not InvocationExpressionSyntax newCall ||
            Tokens(oldCall.Expression) != Tokens(newCall.Expression) || oldCall.ArgumentList.Arguments.Count == 0 ||
            newCall.ArgumentList.Arguments.Count != oldCall.ArgumentList.Arguments.Count) return false;
        string name = oldCall.Expression is MemberAccessExpressionSyntax member ? member.Name.Identifier.Text : oldCall.Expression.ToString();
        if (name is not ("True" or "False" or "Check" or "check")) return false;
        bool Number(ExpressionSyntax expression, out double value)
        {
            if (expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.NumericLiteralExpression))
            {
                value = Convert.ToDouble(literal.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            if (expression is PrefixUnaryExpressionSyntax unary && unary.IsKind(SyntaxKind.UnaryMinusExpression) &&
                Number(unary.Operand, out value)) { value = -value; return true; }
            value = 0;
            return false;
        }
        for (int index = 0; index < oldCall.ArgumentList.Arguments.Count; index++)
        {
            var oldArgument = oldCall.ArgumentList.Arguments[index].Expression;
            var newArgument = newCall.ArgumentList.Arguments[index].Expression;
            bool oldNumeric = Number(oldArgument, out double oldValue), newNumeric = Number(newArgument, out double newValue);
            if ((oldNumeric || newNumeric) && (!oldNumeric || !newNumeric || newValue < oldValue)) return false;
        }
        var first = oldCall.ArgumentList.Arguments[0].Expression;
        return Number(first, out _) || StricterCondition(Tokens(first), Tokens(newCall.ArgumentList.Arguments[0].Expression), name == "False");
    }

    private static void TheoryData(CheckChange[] changes, List<ReviewFinding> findings, RenameMap renames, LooseningContext ctx)
    {
        bool resolved = ctx.Has(LooseningRules.DataProviders), programs = ctx.Has(LooseningRules.AssertionHelpers);
        var trees = changes.SelectMany(change => new[]
        {
            (Change: change, Before: true, Root: Parse(change.Before ?? "")),
            (Change: change, Before: false, Root: Parse(change.After ?? ""))
        }).ToArray();
        string Owner(SyntaxNode node) => TestIndex.Owner(node);
        var providers = trees.SelectMany(tree => tree.Root.DescendantNodes().OfType<AttributeSyntax>())
            .Where(attribute => attribute.Name.ToString().Split('.').Last() is "MemberData" or "MemberDataAttribute")
            .Select(attribute => (Type: Owner(attribute), Name: attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression switch
            {
                InvocationExpressionSyntax call when call.Expression.ToString() == "nameof" => call.ArgumentList.Arguments[0].ToString().Split('.').Last(),
                LiteralExpressionSyntax literal => literal.Token.ValueText,
                _ => ""
            })).ToHashSet();
        // Providers named anywhere in the base or HEAD test trees, resolved through MemberType, the nameof qualifier or ClassData.
        bool Provider(SyntaxNode node, string member) => providers.Contains((Owner(node), member)) ||
            resolved && (ctx.Base.IsProvider(Owner(node), member) || ctx.Head.IsProvider(Owner(node), member));
        bool ClassData(SyntaxNode node) => resolved && (ctx.Base.IsClassData(Owner(node)) || ctx.Head.IsClassData(Owner(node)));
        IEnumerable<SyntaxNode> Elements(ExpressionSyntax? collection, SyntaxNode? scope) => collection switch
        {
            ArrayCreationExpressionSyntax array => array.Initializer?.Expressions ?? [],
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
            CollectionExpressionSyntax list => list.Elements.OfType<ExpressionElementSyntax>().Select(element => element.Expression),
            BaseObjectCreationExpressionSyntax created => created.Initializer?.Expressions ?? [],
            IdentifierNameSyntax name when scope != null => scope.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                .Where(variable => variable.Identifier.ValueText == name.Identifier.ValueText)
                .SelectMany(variable => Elements(variable.Initializer?.Value, null)),
            _ => []
        };
        IEnumerable<SyntaxNode> Rows(SyntaxNode root, string path, bool before)
        {
            var seen = new HashSet<SyntaxNode>();
            foreach (var node in root.DescendantNodes().OfType<InitializerExpressionSyntax>())
            {
                bool theory = node.Parent is ObjectCreationExpressionSyntax created &&
                    created.Type.ToString().Contains("TheoryData", StringComparison.Ordinal) ||
                    node.Parent is ImplicitObjectCreationExpressionSyntax && node.Ancestors().Any(declaration => declaration switch
                    {
                        VariableDeclarationSyntax variable => variable.Type.ToString().Contains("TheoryData", StringComparison.Ordinal),
                        MethodDeclarationSyntax method => method.ReturnType.ToString().Contains("TheoryData", StringComparison.Ordinal),
                        PropertyDeclarationSyntax property => property.Type.ToString().Contains("TheoryData", StringComparison.Ordinal),
                        _ => false
                    });
                string member = node.Ancestors().Select(declaration => declaration switch
                {
                    MethodDeclarationSyntax method => method.Identifier.Text,
                    PropertyDeclarationSyntax property => property.Identifier.Text,
                    VariableDeclaratorSyntax variable => variable.Identifier.Text,
                    _ => ""
                }).FirstOrDefault(name => name.Length != 0) ?? "";
                bool provider = Provider(node, member) && !node.Ancestors().OfType<InitializerExpressionSyntax>().Any() &&
                    !node.Ancestors().OfType<YieldStatementSyntax>().Any();
                if (theory || provider)
                    foreach (var row in node.Expressions) if (seen.Add(row)) yield return row;
            }
            foreach (var statement in root.DescendantNodes().OfType<YieldStatementSyntax>())
            {
                var method = statement.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                if (statement.Expression == null || !Provider(statement, method?.Identifier.Text ?? "") && !ClassData(statement)) continue;
                if (seen.Add(statement.Expression)) yield return statement.Expression;
                // Elements of collections iterated by a foreach around a provider yield are rows too.
                if (resolved)
                    foreach (var loop in statement.Ancestors().TakeWhile(ancestor => ancestor != method).OfType<ForEachStatementSyntax>())
                    foreach (var row in Elements(loop.Expression, method))
                        if (seen.Add(row)) yield return row;
            }
            if (resolved)
                foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(call => ClassData(call) &&
                    call.Expression is IdentifierNameSyntax { Identifier.ValueText: "Add" } or
                        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name.Identifier.ValueText: "Add" }))
                    if (seen.Add(call)) yield return call;
            // Check programs: rows bound to a local that a foreach iterates while calling a helper (the cases shape).
            if (programs && TestIndex.CheckProgram(path))
                foreach (var loop in root.DescendantNodes().OfType<ForEachStatementSyntax>()
                    .Where(loop => Assertions(loop.Statement, true, ctx.Helpers(before, path)).Any()))
                foreach (var row in Elements(loop.Expression, root))
                    if (seen.Add(row)) yield return row;
        }
        var after = trees.Where(tree => !tree.Before).SelectMany(tree => Rows(tree.Root, tree.Change.Path, false))
            .GroupBy(Tokens).ToDictionary(group => group.Key, group => group.Count());
        var occurrences = new Dictionary<(string Path, string Text), int>();
        foreach (var tree in trees.Where(tree => tree.Before && tree.Change.After != null))
        foreach (var row in Rows(tree.Root, tree.Change.OldPath, true))
        {
            string text = Tokens(row);
            var key = (tree.Change.OldPath, text);
            int occurrence = occurrences.GetValueOrDefault(key) + 1;
            occurrences[key] = occurrence;
            if (after.GetValueOrDefault(text) > 0) { after[text]--; continue; }
            string renamed = renames.Tokens(row);
            if (renamed != text && after.GetValueOrDefault(renamed) > 0) { after[renamed]--; continue; }
            findings.Add(new(tree.Change.OldPath, "assertion-removed", "data-row:" + Hash(text) + ":" + occurrence,
                "Test data row removed: " + SingleLine(row), row.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
        }
    }

    private sealed record Method(CheckChange Change, MethodDeclarationSyntax Syntax, bool Disabled, string Conditions);
    private static void CSharp(CheckChange[] changes, List<ReviewFinding> findings, RenameMap renames, LooseningContext ctx)
    {
        bool discoverability = ctx.Has(LooseningRules.Discoverability), guards = ctx.Has(LooseningRules.AssertionGuards);
        bool IsTest(MethodDeclarationSyntax method) => CheckLoosening.IsTest(method, ctx);
        Method[] Read(bool before) => changes.SelectMany(change =>
        {
            string source = (before ? change.Before : change.After) ?? "";
            return Parse(source).DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Select(method => new Method(change, method, TestExclusions.DisabledByFalse(source, method.SpanStart),
                    discoverability ? TestExclusions.Conditions(source, method.SpanStart) : ""));
        }).ToArray();
        var before = Read(true);
        var after = Read(false);
        var pairs = new CheckMemberPairs<Method>(before, after);
        pairs.MatchBy(candidate => (Member(candidate.Syntax), IsTest(candidate.Syntax)));
        pairs.MatchBy(candidate => Tokens(candidate.Syntax));
        pairs.MatchBy(candidate => (MemberName(candidate.Syntax), IsTest(candidate.Syntax)), unique: true);
        string Body(MethodDeclarationSyntax method, Func<SyntaxNode, string> tokens) => tokens(method.ParameterList) + ":" +
            (method.Body != null ? tokens(method.Body) : method.ExpressionBody != null ? tokens(method.ExpressionBody) : "");
        pairs.MatchBy(candidate => Body(candidate.Syntax, Tokens), include: candidate => IsTest(candidate.Syntax));
        if (!renames.IsEmpty)
            pairs.MatchBy(candidate => Body(candidate.Syntax, renames.Tokens), candidate => Body(candidate.Syntax, Tokens),
                include: candidate => IsTest(candidate.Syntax));
        MatchEditedRenames(pairs, ctx);
        var previousMembers = before.GroupBy(candidate => Member(candidate.Syntax))
            .ToDictionary(group => group.Key, group => group.ToArray());
        foreach (var previous in before)
        {
            var method = previous.Syntax;
            var replacement = pairs.Replacement(previous);
            if (replacement != null && IsTest(method) && discoverability) Discoverability(previous, replacement, findings, ctx);
            if (replacement != null && ctx.Has(LooseningRules.HelperChanges) && ctx.Helpers(true, previous.Change.OldPath) is { } helpers)
            {
                if (!IsTest(method) && helpers.IsHelper(TestIndex.MethodKey(method)))
                    CheckAssertionGuards.CompareHelper(previous.Change.OldPath, Member(method), method, replacement.Syntax, findings, renames);
                CheckAssertionGuards.CompareLocalHelpers(previous.Change.OldPath, Member(method), method, replacement.Syntax, helpers,
                    findings, renames);
            }
            if (previous.Change.After == null)
            {
                if (replacement != null && IsTest(method)) AddSkips(replacement, method, findings, ctx);
                // One check-file-deleted row for the whole file; tests that moved to another file still compare their assertions.
                if (replacement != null && ctx.Has(LooseningRules.MovedTests))
                    CompareAssertions(previous.Change.OldPath, Member(method),
                        Assertions(method, ConsoleAssertions(previous.Change.OldPath, ctx), ctx.Helpers(true, previous.Change.OldPath)),
                        Assertions(replacement.Syntax, ConsoleAssertions(replacement.Change.Path, ctx),
                    ctx.Helpers(false, replacement.Change.Path)), findings, renames, guards);
                continue;
            }
            if (replacement == null && IsTest(method))
            {
                string identifier = Member(method) + ":" + Hash(Tokens(method));
                if (previousMembers[Member(method)].Length > 1)
                    identifier += ":definition:" + (Array.IndexOf(previousMembers[Member(method)], previous) + 1);
                findings.Add(new(previous.Change.OldPath, "test-removed", identifier,
                    "Test method removed or renamed", method.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
                continue;
            }
            if (replacement != null && IsTest(method))
            {
                AddSkips(replacement, method, findings, ctx);
                if (ctx.Has(LooseningRules.TestFramework) &&
                    CheckTestFramework.TestAttributes(method, ctx) is var oldAttributes &&
                    CheckTestFramework.TestAttributes(replacement.Syntax, ctx) is var newAttributes && oldAttributes != newAttributes &&
                    !CheckTestFramework.KeepsFact(method, replacement.Syntax, ctx))
                    findings.Add(new(replacement.Change.Path, "test-framework-changed", Member(method) + ":" + oldAttributes + "->" + newAttributes,
                        "Test attributes changed: " + oldAttributes + " -> " + newAttributes,
                        replacement.Syntax.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
                if (replacement.Disabled && !previous.Disabled)
                    findings.Add(new(replacement.Change.Path, "test-disabled", Member(method) + ":" + Hash(Tokens(method)),
                        "Test is inside #if false", replacement.Syntax.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
            }
            CompareAssertions(previous.Change.OldPath, Member(method),
                Assertions(method, ConsoleAssertions(previous.Change.OldPath, ctx), ctx.Helpers(true, previous.Change.OldPath)),
                replacement == null ? [] : Assertions(replacement.Syntax, ConsoleAssertions(replacement.Change.Path, ctx),
                    ctx.Helpers(false, replacement.Change.Path)),
                findings, renames, guards);
        }
        foreach (var added in pairs.RemainingAfter.Where(candidate => IsTest(candidate.Syntax)))
        {
            AddSkips(added, null, findings, ctx);
            if (added.Disabled)
                findings.Add(new(added.Change.Path, "test-disabled", Member(added.Syntax) + ":" + Hash(Tokens(added.Syntax)), "Test is inside #if false"));
            if (discoverability) Discoverability(null, added, findings, ctx);
        }
    }

    // Reasons xUnit would not discover a test: a non-public type chain or method, a static type, a generic method, an abstract or
    // generic type that no concrete, public, non-generic test-source type derives from.
    private static IEnumerable<string> Undiscoverable(MethodDeclarationSyntax method, TestIndex index)
    {
        var types = method.Ancestors().OfType<TypeDeclarationSyntax>().ToArray();
        if (types.Any(type => !type.Modifiers.Any(SyntaxKind.PublicKeyword))) yield return "type-not-public";
        if (types.Length == 0) yield break;
        var owner = types[0];
        if (owner.Modifiers.Any(SyntaxKind.StaticKeyword)) yield return "type-static";
        bool derived = index.HasConcreteDerived(owner.Identifier.ValueText);
        if (owner.Modifiers.Any(SyntaxKind.AbstractKeyword) && !derived) yield return "type-abstract";
        if (owner.TypeParameterList != null && !derived) yield return "type-generic";
        if (!method.Modifiers.Any(SyntaxKind.PublicKeyword)) yield return "method-not-public";
        if (method.TypeParameterList != null) yield return "method-generic";
    }

    private static void Discoverability(Method? previous, Method current, List<ReviewFinding> findings, LooseningContext ctx)
    {
        string member = Member(current.Syntax);
        int line = current.Syntax.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var lost = Undiscoverable(current.Syntax, ctx.Head).Except(previous == null ? [] : Undiscoverable(previous.Syntax, ctx.Base));
        foreach (string reason in lost)
            findings.Add(new(current.Change.Path, "test-undiscoverable", member + ":" + reason, "Test is no longer discoverable: " + reason, line));
        string conditions = previous?.Conditions ?? "";
        if (conditions != current.Conditions)
            findings.Add(new(current.Change.Path, "test-conditional", member + ":" + Hash(conditions) + "->" + Hash(current.Conditions),
                "Test preprocessor conditions changed: [" + conditions + "] -> [" + current.Conditions + "]", line));
        if (previous == null || ctx.BaseSuites == null || ctx.HeadSuites == null) return;
        var now = ctx.HeadSuites.Select(current.Change.Path, CheckSuiteFilters.FullyQualifiedName(current.Syntax));
        foreach (string suite in ctx.BaseSuites.Select(previous.Change.OldPath, CheckSuiteFilters.FullyQualifiedName(previous.Syntax))
            .Where(suite => !now.Contains(suite)).Order(StringComparer.Ordinal))
            findings.Add(new(previous.Change.OldPath, "test-left-suite", Member(previous.Syntax) + ":" + suite,
                "Test no longer selected by suite " + suite, previous.Syntax.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
    }

    private sealed record RenameEvidence(Dictionary<string, int> Assertions, HashSet<string> BodyTokens, string[] SetupAndAction);

    private static RenameEvidence ReadRenameEvidence(Method test, string path)
    {
        var calls = Assertions(test.Syntax, ConsoleAssertions(path)).OfType<InvocationExpressionSyntax>().ToHashSet();
        var counts = calls.Select(Tokens).CountBy(text => text).ToDictionary();
        var body = (SyntaxNode?)test.Syntax.Body ?? test.Syntax.ExpressionBody;
        if (body == null) return new(counts, [], []);
        var bodyTokens = body.DescendantTokens().Select(token => token.Text).ToHashSet(StringComparer.Ordinal);
        var setupAndAction = body.DescendantTokens(node => node is not InvocationExpressionSyntax call || !calls.Contains(call))
            .Where(token => !token.IsKind(SyntaxKind.SemicolonToken)).Select(token => token.Text).ToArray();
        return new(counts, bodyTokens, setupAndAction);
    }

    private static bool IsEditedRename(RenameEvidence previous, RenameEvidence current)
    {
        var shared = previous.Assertions.Keys.Where(current.Assertions.ContainsKey).ToArray();
        if (shared.Length < 2) return false;
        int retained = shared.Sum(call => Math.Min(previous.Assertions[call], current.Assertions[call]));
        if (3 * retained < previous.Assertions.Values.Sum() + current.Assertions.Values.Sum()) return false;

        // Require at least 80% Jaccard similarity across all distinct body tokens, including identifiers and literal values.
        int intersection = previous.BodyTokens.Count(current.BodyTokens.Contains);
        int union = previous.BodyTokens.Count + current.BodyTokens.Count - intersection;
        if (5 * intersection < 4 * union) return false;

        // Common assertions can dominate a short body. Allow added setup, but keep the old setup and action tokens in order.
        int kept = 0;
        foreach (string token in current.SetupAndAction)
            if (kept < previous.SetupAndAction.Length && token == previous.SetupAndAction[kept]) kept++;
        return kept == previous.SetupAndAction.Length;
    }

    private static void MatchEditedRenames(CheckMemberPairs<Method> pairs, LooseningContext ctx)
    {
        var previousTests = pairs.RemainingBefore.Where(item => IsTest(item.Syntax, ctx)).ToArray();
        var currentTests = pairs.RemainingAfter.Where(item => IsTest(item.Syntax, ctx)).ToLookup(item => ContainingType(item.Syntax));
        if (previousTests.Length == 0 || currentTests.Count == 0) return;
        var evidence = currentTests.SelectMany(group => group).ToDictionary(test => test, test => ReadRenameEvidence(test, test.Change.Path));
        var candidates = new List<(Method Previous, Method Current)>();
        foreach (var previous in previousTests)
        {
            var original = ReadRenameEvidence(previous, previous.Change.OldPath);
            foreach (var current in currentTests[ContainingType(previous.Syntax)])
                if (IsEditedRename(original, evidence[current])) candidates.Add((previous, current));
        }
        var byCurrent = candidates.ToLookup(pair => pair.Current);
        foreach (var group in candidates.GroupBy(pair => pair.Previous))
        {
            var pair = group.First();
            if (group.Count() == 1 && byCurrent[pair.Current].Count() == 1) pairs.Pair(pair.Previous, pair.Current);
        }
    }

    private static void CompareAssertions(string path, string member, IEnumerable<SyntaxNode> before,
        IEnumerable<SyntaxNode> after, List<ReviewFinding> findings, RenameMap renames, bool guards = false)
    {
        var available = after.ToList();
        var occurrences = new Dictionary<string, int>();
        var matched = new List<(SyntaxNode Before, SyntaxNode After, string Text, int Occurrence)>();
        foreach (var assertion in before)
        {
            string text = Tokens(assertion);
            int occurrence = occurrences.GetValueOrDefault(text) + 1;
            occurrences[text] = occurrence;
            int match = available.FindIndex(candidate => Tokens(candidate) == text);
            if (match < 0) match = available.FindIndex(candidate => Stronger(assertion, candidate));
            if (match < 0 && renames.Tokens(assertion) is { } renamed && renamed != text)
                match = available.FindIndex(candidate => Tokens(candidate) == renamed);
            if (match >= 0)
            {
                matched.Add((assertion, available[match], text, occurrence));
                available.RemoveAt(match);
                continue;
            }
            string display = assertion is AttributeSyntax ? "[" + SingleLine(assertion) + "]" : text;
            findings.Add(new(path, "assertion-removed", member + ":" + Hash(text) + ":" + occurrence,
                "Removed assertion: " + display, assertion.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
        }
        if (guards) CheckAssertionGuards.Compare(path, member, matched, findings, renames, available);
    }

    private static void TopLevel(CheckChange[] changes, List<ReviewFinding> findings, RenameMap renames, LooseningContext ctx)
    {
        foreach (var change in changes.Where(change => change.Before != null && change.After != null))
        {
            var (oldUnit, newUnit) = ((CompilationUnitSyntax)Parse(change.Before!), (CompilationUnitSyntax)Parse(change.After!));
            IEnumerable<SyntaxNode> Read(CompilationUnitSyntax unit, bool before) => unit.Members
                .OfType<GlobalStatementSyntax>().SelectMany(statement => Assertions(statement, ConsoleAssertions(change.Path, ctx),
                    ctx.Helpers(before, before ? change.OldPath : change.Path)));
            CompareAssertions(change.OldPath, "<top-level>", Read(oldUnit, true), Read(newUnit, false), findings, renames,
                ctx.Has(LooseningRules.AssertionGuards));
            if (ctx.Has(LooseningRules.CheckExits) && (TestIndex.CheckProgram(change.OldPath) || CheckScript(change.OldPath)))
                CheckAssertionShadows.Exits(change.OldPath, oldUnit, newUnit, findings);
            if (ctx.Has(LooseningRules.HelperChanges) && ctx.Helpers(true, change.OldPath) is { } helpers)
                CheckAssertionGuards.CompareLocalHelpers(change.OldPath, "<top-level>", oldUnit, newUnit, helpers, findings, renames);
        }
    }

    private static void AddSkips(Method current, MethodDeclarationSyntax? before, List<ReviewFinding> findings, LooseningContext ctx)
    {
        IEnumerable<string> Timeouts(MethodDeclarationSyntax method) => method.AttributeLists.SelectMany(list => list.Attributes)
            .Where(attribute => LooseningContext.AttributeName(attribute.Name.ToString().Split('.').Last()) is var name &&
                (name is "Fact" or "Theory" || name != "TestMethod" && ctx.TestAttributes.Contains(name)))
            .SelectMany(attribute => attribute.ArgumentList?.Arguments ?? default)
            .Where(argument => argument.NameEquals?.Name.Identifier.Text == "Timeout").Select(Tokens);
        if (before != null && Timeouts(before).Any() && !Timeouts(current.Syntax).Any())
            findings.Add(new(current.Change.Path, "gate-removed", Member(current.Syntax) + ":timeout:" + Hash(string.Join(" ", Timeouts(before))),
                "xUnit timeout removed", current.Syntax.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
        foreach (var skip in Skips(current.Syntax).Except(before == null ? [] : Skips(before)))
            findings.Add(new(current.Change.Path, "test-skipped", Member(current.Syntax) + ":" + Hash(skip), "Added test skip: " + skip,
                current.Syntax.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
    }

    internal sealed record RenameMatch(string Task, int Matched, ApprovalRename[] Renames);

    // Scans with every verified rename applied and counts, per task, how many findings its renames matched.
    internal static List<ReviewFinding> Evaluate(IReadOnlyList<CheckChange> changes, Func<string, bool> testSource,
        CheckChangeRename[] renames, out RenameMatch[] matches, LooseningContext? context = null)
    {
        var findings = Scan(changes, testSource, CheckRenames.Map(renames), context);
        matches = [];
        if (renames.Length == 0) return findings;
        var plain = Scan(changes, testSource, null, context).Select(Key).ToHashSet();
        var tasks = renames.GroupBy(row => (row.Task, row.MaintainerDate, row.Reason)).ToArray();
        matches = tasks.Select(group =>
        {
            var remaining = (tasks.Length == 1 ? findings : Scan(changes, testSource, CheckRenames.Map(group), context)).Select(Key).ToHashSet();
            return new RenameMatch(group.Key.Task, plain.Count(key => !remaining.Contains(key)),
                group.Select(row => new ApprovalRename(row.From, row.To)).ToArray());
        }).ToArray();
        foreach (var match in matches)
            Console.WriteLine($"{match.Task}: {match.Matched} findings matched by rename " +
                $"({string.Join(", ", match.Renames.Select(row => row.From + " -> " + row.To))})");
        return findings;
        static (string, string, string) Key(ReviewFinding row) => (row.Path, row.Kind, row.Identifier);
    }

    internal static int Run(string root, Options options)
    {
        if (options.Get("Replay") is { } range) return CheckLooseningReplay.Run(root, range, options.Get("Output"), options.Get("Git", "git"));
        string basis = options.Get("Base") ?? throw new ReleaseException("check-loosening requires -Base <ref>", 64);
        bool record = options.Has("RecordApprovals");
        if (record && string.IsNullOrWhiteSpace(options.Get("Reason")))
            throw new ReleaseException("-RecordApprovals requires -Reason naming the task spec or maintainer decision", 64);
        if (!record && options.Has("Renames")) throw new ReleaseException("-Renames requires -RecordApprovals", 64);
        string git = options.Get("Git", "git");
        Func<string[], CommandResult> run = args => ReviewChangeSet.Git(git, args, root);
        var changes = ReviewChangeSet.Read(root, basis, git);
        var audit = CheckChangeApprovals.Audit(root, basis, changes, run);
        string task = options.Get("Task") ?? "", reason = options.Get("Reason") ?? "";
        string date = options.Get("MaintainerDate", DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        var requested = (audit.Renames ?? []).Concat(record && options.Get("Renames") is { } list
            ? CheckRenames.Read(list).Select(rename => new CheckChangeRename(task, date, reason, rename.From, rename.To)) : []);
        var renames = CheckRenames.Verify(requested, ReviewChangeSet.Basis(root, basis, git), run, Console.Error);
        var context = LooseningContext.Load(root, git, ReviewChangeSet.Basis(root, basis, git), null);
        var findings = Evaluate(changes, ReviewTestSources.Create(root, null, conditions: true), renames, out var matches, context);
        if (renames.Length != 0)
            findings = findings.Concat(CheckRenames.Declarations(renames, ReviewChangeSet.Basis(root, basis, git), run)).ToList();
        var regenerated = changes.SelectMany(change => new[] { change.OldPath, change.Path })
            .Where(ReviewChangeSet.Regenerated).Distinct().Order(StringComparer.Ordinal).ToArray();
        foreach (string path in regenerated) Console.WriteLine(path + ": regenerated: review the diff");
        if (record)
        {
            CheckChangeApprovals.Record(root, task, date, reason, findings, options.Get("ApprovalOutput"), audit.Unauthorized,
                renames.Where(row => (row.Task, row.MaintainerDate, row.Reason) == (task, date, reason))
                    .Select(row => new ApprovalRename(row.From, row.To)), audit.UnauthorizedRenames);
            Console.WriteLine("Approval draft recorded; review and commit separately with subject starting 'Record maintainer approval'.");
            return 0;
        }
        // Only approvals that approval-only commits added since the merge base count; earlier ones belong to earlier tasks.
        var unapproved = CheckChangeApprovals.Unapproved(findings, audit.Added.Except(audit.Unauthorized))
            .Concat(audit.Violations ?? []).ToArray();
        if (options.Get("Output") is { } output)
            File
                .WriteAllText(output, System.Text.Json.JsonSerializer
                    .Serialize(new { basis, findings, unapproved, renameMatches = matches, addedApprovals = audit.Added,
                        unauthorizedApprovals = audit.Unauthorized, approvalViolations = audit.Violations,
                        regeneratedFiles = regenerated.Select(path => new { path, message = "regenerated: review the diff" }) },
                        CheckChangeApprovals.Json)
                    + "\n");
        foreach (var approval in audit.Added)
            Console.WriteLine($"ADDED APPROVAL {approval.Task}: {approval.Path} {approval.Kind} [{approval.Identifier}]");
        foreach (var approval in audit.Unauthorized)
            Console.Error.WriteLine("Approval lacks a separate maintainer approval commit: " + approval.Identifier);
        foreach (var row in unapproved)
            Console.Error.WriteLine($"{row.Path}:{row.Line}: {row.Kind} [{row.Identifier}] {row.Message}");
        int total = findings.Count + (audit.Violations?.Length ?? 0);
        Console.WriteLine($"check-loosening: {total} findings, {total - unapproved.Length} approved, {unapproved.Length} unapproved");
        return unapproved.Length == 0 && audit.Unauthorized.Length == 0 ? 0 : 1;
    }
}
