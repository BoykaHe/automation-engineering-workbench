using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool;

// Rule sets of check-loosening. The command always runs with All; Generation2 (the CHECK-LOOSE-2 rules) exists so that the
// history replay can list the findings that only the newest rules produce, and Legacy for the unit tests of the oldest rules.
[Flags]
internal enum LooseningRules
{
    Legacy = 0,
    AssertionHelpers = 1,
    DataProviders = 2,
    Discoverability = 4,
    MovedTests = 8,
    Fixtures = 16,
    MsBuild = 32,
    RenameDeclarations = 64,
    Generation2 = AssertionHelpers | DataProviders | Discoverability | MovedTests | Fixtures | MsBuild | RenameDeclarations,
    // CHECK-LOOSE-3: guard signatures (with per-assertion preprocessor conditions), changed helpers, shadowed assertion
    // classes and changed #define/#undef sets.
    AssertionGuards = 128,
    HelperChanges = 256,
    ShadowedAssertions = 512,
    DefineChanges = 1024,
    // CHECK-LOOSE-3 part B: expectation data, test framework types, check-program exits, analyzer coverage, source
    // suppressions and fixtures moved out of tests/.
    ExpectationData = 2048,
    TestFramework = 4096,
    CheckExits = 8192,
    AnalyzerCoverage = 16384,
    AnalyzerSuppressions = 32768,
    MovedFixtures = 65536,
    All = Generation2 | AssertionGuards | HelperChanges | ShadowedAssertions | DefineChanges | ExpectationData | CheckExits |
        TestFramework | AnalyzerCoverage | AnalyzerSuppressions | MovedFixtures,
    // Narrows a CHECK-LOOSE-2 rule (a computed receiver resolves only to extension helpers); off until the maintainer approves.
    ComputedReceivers = 131072
}

// A call site reduced to what syntactic resolution uses: simple name, argument count, whether it has a receiver other than
// this/base, the containing type and the keys of same-named local functions in scope.
// ReceiverType is the receiver's simple name when the receiver is a type name rather than a variable, field or parameter.
internal sealed record CallRef(string Name, int Arguments, bool Receiver, string Type, string[] Locals, string? ReceiverType = null);
internal sealed record CallTarget(string Name, int Minimum, int Maximum);
internal sealed record Callable(string Key, string Type, string Name, int Minimum, int Maximum, bool Extension, bool Local, bool Seed,
    CallTarget? Returned, CallRef[] Calls);
internal sealed record ArgumentCall(CallRef? Outer, (string Name, int Arguments)[] Inner);
internal sealed record ProviderRef(string Member, string Type);
internal sealed record TypeShape(string Full, string Name, bool Public, bool Static, bool Abstract, bool Generic, string[] Bases);
internal sealed record TestFileSummary(Callable[] Callables, ArgumentCall[] ArgumentCalls, ProviderRef[] Providers, TypeShape[] Types,
    AssertionShadow[] Shadows, ExpectationRefs Expectations);

// Full-tree facts about the test sources at one revision: assertion helpers (a fixed point over syntactic calls), data
// providers named by MemberData/ClassData, and type shapes for test attributes and discoverability.
internal sealed class TestIndex
{
    internal static readonly TestIndex Empty = new([]);
    private static readonly ConcurrentDictionary<string, TestFileSummary> Cache = new(StringComparer.Ordinal);
    private static readonly Regex Program = new(@"^src/(?:[^/]+/)*build/Test-[^/]*\.cs$", RegexOptions.CultureInvariant);

    private readonly Dictionary<string, List<Callable>> byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Type, string Name), List<Callable>> byType = new();
    private readonly Dictionary<string, List<Callable>> byName = new(StringComparer.Ordinal);
    private readonly HashSet<string> helpers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> providers = new(StringComparer.Ordinal);
    private readonly HashSet<string> concreteBases = new(StringComparer.Ordinal);

    internal TypeShape[] Types { get; }
    // Assertion-class shadows (types, aliases, global usings) per test-source path; empty when built without paths.
    internal (string Path, AssertionShadow Shadow)[] Shadows { get; }

    private readonly TestFileSummary[] summaries;

    internal TestIndex(IEnumerable<TestFileSummary> files, IEnumerable<string>? paths = null)
    {
        var summaries = this.summaries = files.ToArray();
        Types = summaries.SelectMany(file => file.Types).ToArray();
        Shadows = paths == null ? [] : paths.Zip(summaries)
            .SelectMany(file => file.Second.Shadows.Select(shadow => (file.First, shadow))).ToArray();
        foreach (var callable in summaries.SelectMany(file => file.Callables))
        {
            Add(byKey, callable.Key, callable);
            if (callable.Local) continue;
            Add(byType, (callable.Type, callable.Name), callable);
            Add(byName, callable.Name, callable);
        }
        foreach (var provider in summaries.SelectMany(file => file.Providers)) Add(providers, provider.Member, provider.Type);
        var bases = Types.GroupBy(type => type.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.SelectMany(type => type.Bases).ToArray(), StringComparer.Ordinal);
        foreach (var type in Types.Where(type => type.Public && !type.Abstract && !type.Static && !type.Generic))
        {
            var pending = new Stack<string>(type.Bases);
            while (pending.Count > 0)
            {
                string name = pending.Pop();
                if (concreteBases.Add(name) && bases.TryGetValue(name, out var next))
                    foreach (string each in next) pending.Push(each);
            }
        }
        var callables = summaries.SelectMany(file => file.Callables).ToArray();
        var arguments = summaries.SelectMany(file => file.ArgumentCalls).ToArray();
        var sources = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var call in arguments.Where(call => call.Outer == null || Resolves(call.Outer)))
                foreach (var (name, count) in call.Inner)
                    changed |= (sources.TryGetValue(name, out var counts) ? counts : sources[name] = []).Add(count);
            foreach (var callable in callables.Where(callable => !helpers.Contains(callable.Key)))
                if (callable.Seed || callable.Returned is { } target && sources.TryGetValue(target.Name, out var counts) &&
                    counts.Any(count => count >= target.Minimum && count <= target.Maximum) || callable.Calls.Any(Resolves))
                    changed |= helpers.Add(callable.Key);
        }
    }

    private static void Add<TKey, TValue>(Dictionary<TKey, List<TValue>> map, TKey key, TValue value) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        list.Add(value);
    }

    private static bool Fits(Callable callable, int count, bool receiver) =>
        count >= callable.Minimum && count <= callable.Maximum ||
        receiver && callable.Extension && count + 1 >= callable.Minimum && count + 1 <= callable.Maximum;

    // Local functions in scope first, then methods of the same type, then any test-source method of that name and arity.
    // An ambiguous match counts as a helper.
    private bool Resolves(CallRef call)
    {
        if (call.Name.Length == 0) return false;
        var locals = call.Locals.SelectMany(key => byKey.GetValueOrDefault(key) ?? []).Where(local => Fits(local, call.Arguments, false)).ToArray();
        if (locals.Length > 0) return locals.Any(local => helpers.Contains(local.Key));
        if (!call.Receiver && byType.TryGetValue((call.Type, call.Name), out var own) &&
            own.Where(method => Fits(method, call.Arguments, false)).ToArray() is { Length: > 0 } members)
            return members.Any(method => helpers.Contains(method.Key));
        return byName.TryGetValue(call.Name, out var all) &&
            all.Any(method => helpers.Contains(method.Key) && Fits(method, call.Arguments, call.Receiver) &&
                (call.ReceiverType == null || method.Type.Split('.')[^1] == call.ReceiverType));
    }

    internal bool IsHelperCall(InvocationExpressionSyntax invocation) => helpers.Count != 0 && Resolves(Call(invocation));

    // Simple names that this side uses where an expectation member can feed a check (CheckExpectationData): direct assertion
    // arguments, arguments of calls that resolve to helpers, helper bodies and data providers, closed over member initializers
    // that use a name already in the set.
    private HashSet<string>? expectationNames;

    internal HashSet<string> ExpectationNames() => new(expectationNames ??= ReadExpectationNames(), StringComparer.Ordinal);

    private HashSet<string> ReadExpectationNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var refs = summaries.Select(file => file.Expectations).ToArray();
        foreach (var file in refs)
        {
            names.UnionWith(file.Asserted);
            foreach (var call in file.HelperArguments.Where(call => call.Call != null && Resolves(call.Call))) names.UnionWith(call.Names);
            foreach (var body in file.Bodies.Where(body => body.Key != null && helpers.Contains(body.Key))) names.UnionWith(body.Names);
            foreach (var member in file.Members.Where(member => IsProvider(member.Type, member.Member))) names.UnionWith(member.Names);
        }
        var members = refs.SelectMany(file => file.Members).ToArray();
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var member in members.Where(member => CheckExpectationData.Referenced(names, member.Type, member.Member)))
                foreach (string name in member.Names) changed |= names.Add(name);
        }
        return names;
    }

    // Whether the method or local function with this key (MethodKey, LocalKey) is an assertion helper on this side.
    internal bool IsHelper(string key) => helpers.Contains(key);

    internal bool IsProvider(string owner, string member) =>
        providers.TryGetValue(member, out var types) && types.Any(type => TypeMatches(type, owner));

    internal bool IsClassData(string owner) => IsProvider(owner, "");

    internal bool HasConcreteDerived(string name) => concreteBases.Contains(name);

    // A qualified name matches the full name or a namespace-qualified suffix of it; a simple name matches the type's own name.
    internal static bool TypeMatches(string reference, string full) =>
        full == reference || full.EndsWith("." + reference, StringComparison.Ordinal);

    internal static bool CheckProgram(string path) => Program.IsMatch(path);

    internal static string LocalKey(LocalFunctionStatementSyntax local) =>
        "L:" + CheckLoosening.ContainingType(local) + "/" + local.Identifier.ValueText + "@" + local.SpanStart;

    internal static string MethodKey(MethodDeclarationSyntax method) =>
        "M:" + CheckLoosening.ContainingType(method) + "/" + method.Identifier.ValueText + "@" + method.SpanStart;

    internal static string Owner(SyntaxNode node) => string.Join(".", node.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>()
        .Reverse().Select(space => space.Name.ToString()).Concat(node.AncestorsAndSelf().OfType<TypeDeclarationSyntax>()
            .Reverse().Select(type => type.Identifier.Text)));

    internal static string TypeName(TypeSyntax type) => Regex.Replace(type.ToString().Replace("global::", "", StringComparison.Ordinal), @"<.*>", "")
        .Replace(" ", "", StringComparison.Ordinal);

    internal static CallRef Call(InvocationExpressionSyntax invocation)
    {
        var (name, receiver) = invocation.Expression switch
        {
            IdentifierNameSyntax identifier => (identifier.Identifier.ValueText, false),
            GenericNameSyntax generic => (generic.Identifier.ValueText, false),
            MemberAccessExpressionSyntax access => (access.Name.Identifier.ValueText,
                access.Expression is not (ThisExpressionSyntax or BaseExpressionSyntax)),
            MemberBindingExpressionSyntax binding => (binding.Name.Identifier.ValueText, true),
            _ => ("", true)
        };
        if (name == "nameof") name = "";
        var locals = new List<string>();
        if (!receiver && name.Length != 0)
            foreach (var ancestor in invocation.Ancestors())
            {
                var statements = ancestor switch
                {
                    BlockSyntax block => block.Statements.AsEnumerable(),
                    SwitchSectionSyntax section => section.Statements,
                    CompilationUnitSyntax unit => unit.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement),
                    _ => []
                };
                locals.AddRange(statements.OfType<LocalFunctionStatementSyntax>()
                    .Where(local => local.Identifier.ValueText == name).Select(LocalKey));
            }
        string? receiverType = invocation.Expression is MemberAccessExpressionSyntax { Expression: var target } && receiver
            ? TypeReceiver(target) : null;
        return new(name, invocation.ArgumentList.Arguments.Count, receiver, CheckLoosening.ContainingType(invocation), locals.ToArray(),
            receiverType);
    }

    // A receiver is a type name when it is a predefined type or a (qualified) name that no variable, parameter, field or
    // property in scope declares; the result is its simple name.
    private static string? TypeReceiver(ExpressionSyntax target)
    {
        if (target is PredefinedTypeSyntax predefined) return predefined.Keyword.ValueText;
        string? last = target switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            MemberAccessExpressionSyntax { Name: var member } when Qualified(target) => member.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => null
        };
        if (last == null) return null;
        string first = target.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().First().Identifier.ValueText;
        return Declared(target).Contains(first) ? null : last;
    }

    private static bool Qualified(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax or GenericNameSyntax or AliasQualifiedNameSyntax => true,
        MemberAccessExpressionSyntax access => Qualified(access.Expression),
        _ => false
    };

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SyntaxNode, HashSet<string>> Scopes = new();

    // Names declared in the enclosing member (locals, parameters, loop and pattern variables) and the containing types' fields and properties.
    private static HashSet<string> Declared(SyntaxNode node)
    {
        var member = node.Ancestors().FirstOrDefault(ancestor => ancestor is MemberDeclarationSyntax and not GlobalStatementSyntax
            and not BaseTypeDeclarationSyntax || ancestor is CompilationUnitSyntax) ?? node.SyntaxTree.GetRoot();
        return Scopes.GetValue(member, scope =>
        {
            var names = scope.DescendantNodesAndSelf(child => child == scope || child is not BaseTypeDeclarationSyntax).Select(child => child switch
            {
                VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
                ParameterSyntax parameter => parameter.Identifier.ValueText,
                ForEachStatementSyntax loop => loop.Identifier.ValueText,
                SingleVariableDesignationSyntax designation => designation.Identifier.ValueText,
                _ => null
            }).Where(name => name != null).Cast<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var type in scope.AncestorsAndSelf().OfType<TypeDeclarationSyntax>())
            {
                foreach (var field in type.Members.OfType<BaseFieldDeclarationSyntax>().SelectMany(field => field.Declaration.Variables))
                    names.Add(field.Identifier.ValueText);
                foreach (var property in type.Members.OfType<PropertyDeclarationSyntax>()) names.Add(property.Identifier.ValueText);
                if (type.ParameterList != null)
                    foreach (var parameter in type.ParameterList.Parameters) names.Add(parameter.Identifier.ValueText);
            }
            return names;
        });
    }

    private static (int Minimum, int Maximum, bool Extension) Arity(ParameterListSyntax parameters)
    {
        var list = parameters.Parameters;
        bool many = list.Any(parameter => parameter.Modifiers.Any(SyntaxKind.ParamsKeyword));
        int minimum = list.Count(parameter => parameter.Default == null && !parameter.Modifiers.Any(SyntaxKind.ParamsKeyword));
        return (minimum, many ? int.MaxValue : list.Count, list.Count > 0 && list[0].Modifiers.Any(SyntaxKind.ThisKeyword));
    }

    private static string? Target(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access => access.Name.Identifier.ValueText,
        ElementAccessExpressionSyntax element => Target(element.Expression),
        _ => null
    };

    // Variables the body adds to or assigns (Add, indexer set, =, +=, ++), minus names it declares itself.
    private static HashSet<string> Written(SyntaxNode body)
    {
        var declared = body.DescendantNodesAndSelf().Select(node => node switch
        {
            VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
            ParameterSyntax parameter => parameter.Identifier.ValueText,
            ForEachStatementSyntax loop => loop.Identifier.ValueText,
            SingleVariableDesignationSyntax designation => designation.Identifier.ValueText,
            _ => null
        }).Where(name => name != null).ToHashSet(StringComparer.Ordinal);
        return body.DescendantNodes().Select(node => node switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" } access } => Target(access.Expression),
            AssignmentExpressionSyntax assignment => Target(assignment.Left),
            PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.PostIncrementExpression) ||
                postfix.IsKind(SyntaxKind.PostDecrementExpression) => Target(postfix.Operand),
            PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) ||
                prefix.IsKind(SyntaxKind.PreDecrementExpression) => Target(prefix.Operand),
            _ => null
        }).Where(name => name != null && !declared.Contains(name)).Cast<string>().ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<string> AssertionArguments(SyntaxNode? scope, bool console) => scope == null ? [] :
        CheckLoosening.Assertions(scope, console).OfType<InvocationExpressionSyntax>()
            .SelectMany(call => call.ArgumentList.DescendantNodes().OfType<IdentifierNameSyntax>())
            .Select(name => name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);

    private static SyntaxNode? Body(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax method => (SyntaxNode?)method.Body ?? method.ExpressionBody,
        LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody,
        _ => null
    };

    internal static TestFileSummary Summarize(string path, string text)
    {
        bool console = CheckLoosening.ConsoleAssertions(path, true), program = CheckProgram(path);
        string key = (console ? "c" : "-") + (program ? "p" : "-") + CheckLoosening.Hash(text);
        return Cache.GetOrAdd(key, _ => Summarize(CheckLoosening.Parse(text), console, program));
    }

    private static TestFileSummary Summarize(SyntaxNode root, bool console, bool program)
    {
        var unit = root as CompilationUnitSyntax;
        var topLevel = unit?.Members.OfType<GlobalStatementSyntax>().ToArray() ?? [];
        var topLocals = topLevel.Select(global => global.Statement).OfType<LocalDeclarationStatementSyntax>()
            .SelectMany(statement => statement.Declaration.Variables).Select(variable => variable.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        var exitVariables = program
            ? topLevel.Select(global => global.Statement).OfType<ReturnStatementSyntax>().Select(statement => (SyntaxNode?)statement.Expression)
                .Concat(root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(call => call.Expression.ToString() is "Environment.Exit" or "System.Environment.Exit")
                    .Select(call => (SyntaxNode?)call.ArgumentList))
                .Where(node => node != null).SelectMany(node => node!.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                .Select(name => name.Identifier.ValueText).Where(topLocals.Contains).ToHashSet(StringComparer.Ordinal)
            : [];
        var typeArguments = new Dictionary<TypeDeclarationSyntax, HashSet<string>>();
        HashSet<string> TypeAssertions(TypeDeclarationSyntax? type) => type == null ? [] :
            typeArguments.TryGetValue(type, out var known) ? known : typeArguments[type] = AssertionArguments(type, console);
        HashSet<string> Fields(TypeDeclarationSyntax? type) => type?.Members.OfType<FieldDeclarationSyntax>()
            .SelectMany(field => field.Declaration.Variables).Select(variable => variable.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal) ?? [];
        var callables = new List<Callable>();
        foreach (var node in root.DescendantNodes().Where(node => node is MethodDeclarationSyntax or LocalFunctionStatementSyntax))
        {
            var body = Body(node);
            if (body == null) continue;
            var parameters = node is MethodDeclarationSyntax method ? method.ParameterList : ((LocalFunctionStatementSyntax)node).ParameterList;
            var (minimum, maximum, extension) = Arity(parameters);
            var written = Written(body);
            foreach (var parameter in parameters.Parameters) written.Remove(parameter.Identifier.ValueText);
            var type = node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            bool seed = CheckLoosening.Assertions(body, console).Any() ||
                written.Any(name => Fields(type).Contains(name) && TypeAssertions(type).Contains(name)) ||
                written.Any(exitVariables.Contains);
            CallTarget? returned = null;
            if (node is LocalFunctionStatementSyntax local)
            {
                // The enclosing member: a method, another member, or the top-level program.
                var member = local.Ancestors().FirstOrDefault(ancestor => ancestor is MemberDeclarationSyntax and not GlobalStatementSyntax
                    or CompilationUnitSyntax);
                seed |= written.Any(AssertionArguments(member is CompilationUnitSyntax ? null : member, console).Contains);
                if (member is MethodDeclarationSyntax enclosing && Body(enclosing) is { } enclosingBody &&
                    enclosingBody.DescendantNodes(child => child is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
                        .OfType<ReturnStatementSyntax>().Any(statement => statement.Expression is IdentifierNameSyntax name &&
                            written.Contains(name.Identifier.ValueText)))
                {
                    var (low, high, _) = Arity(enclosing.ParameterList);
                    returned = new(enclosing.Identifier.ValueText, low, high);
                }
            }
            string name = node is MethodDeclarationSyntax declared ? declared.Identifier.ValueText : ((LocalFunctionStatementSyntax)node).Identifier.ValueText;
            callables.Add(new(node is MethodDeclarationSyntax m ? MethodKey(m) : LocalKey((LocalFunctionStatementSyntax)node),
                CheckLoosening.ContainingType(node), name, minimum, maximum, extension, node is LocalFunctionStatementSyntax, seed, returned,
                body.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(Call).Where(call => call.Name.Length != 0).ToArray()));
        }
        var argumentCalls = new List<ArgumentCall>();
        var direct = CheckLoosening.Assertions(root, console).OfType<InvocationExpressionSyntax>().ToHashSet();
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var inner = invocation.ArgumentList.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(Call)
                .Where(call => call.Name.Length != 0).Select(call => (call.Name, call.Arguments)).Distinct().ToArray();
            if (inner.Length != 0) argumentCalls.Add(new(direct.Contains(invocation) ? null : Call(invocation), inner));
        }
        var providers = new List<ProviderRef>();
        foreach (var attribute in root.DescendantNodes().OfType<AttributeSyntax>())
        {
            string attributeName = attribute.Name.ToString().Split('.').Last();
            var arguments = attribute.ArgumentList?.Arguments ?? default;
            if (attributeName is "ClassData" or "ClassDataAttribute" && arguments.FirstOrDefault()?.Expression is TypeOfExpressionSyntax classType)
                providers.Add(new("", TypeName(classType.Type)));
            if (attributeName is not ("MemberData" or "MemberDataAttribute") || arguments.Count == 0) continue;
            string? qualifier = null, member = arguments[0].Expression switch
            {
                InvocationExpressionSyntax call when call.Expression.ToString() == "nameof" && call.ArgumentList.Arguments.Count == 1 =>
                    call.ArgumentList.Arguments[0].ToString(),
                LiteralExpressionSyntax literal => literal.Token.ValueText,
                _ => null
            };
            if (member == null) continue;
            if (member.Contains('.')) (qualifier, member) = (member[..member.LastIndexOf('.')], member[(member.LastIndexOf('.') + 1)..]);
            string? memberType = arguments.Where(argument => argument.NameEquals?.Name.Identifier.ValueText == "MemberType")
                .Select(argument => argument.Expression).OfType<TypeOfExpressionSyntax>().Select(typeOf => TypeName(typeOf.Type)).FirstOrDefault();
            providers.Add(new(member, memberType ?? qualifier ?? Owner(attribute.Parent!.Parent!)));
        }
        var types = root.DescendantNodes().OfType<TypeDeclarationSyntax>().Where(type => type is not InterfaceDeclarationSyntax)
            .Select(type => new TypeShape(Owner(type), type.Identifier.ValueText,
                type.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().All(each => each.Modifiers.Any(SyntaxKind.PublicKeyword)),
                type.Modifiers.Any(SyntaxKind.StaticKeyword), type.Modifiers.Any(SyntaxKind.AbstractKeyword), type.TypeParameterList != null,
                type.BaseList?.Types.Select(baseType => TypeName(baseType.Type).Split('.').Last()).ToArray() ?? [])).ToArray();
        return new(callables.ToArray(), argumentCalls.ToArray(), providers.ToArray(), types, CheckAssertionShadows.Read(root),
            CheckExpectationData.Read(root, console));
    }

    // Index input: registered test sources, everything under tests/, check scripts and check programs (C# only).
    internal static Func<string, bool> Sources(Func<string, bool> testSource) => path =>
        path.EndsWith(".cs", StringComparison.Ordinal) && !path.Split('/').Any(ProjectOutputs.IsOutputFolder) &&
        (testSource(path) || path.StartsWith("tests/", StringComparison.Ordinal) || CheckLoosening.CheckScript(path) || CheckProgram(path));

    internal static TestIndex FromTexts(IEnumerable<(string Path, string Text)> files)
    {
        var rows = files.ToArray();
        return new(rows.AsParallel().AsOrdered().Select(file => Summarize(file.Path, file.Text)).ToArray(), rows.Select(file => file.Path));
    }
}
