using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-4 (ADR 0056 stage 4): each moved partial file declares its domain class and no longer a part of the foundation engine.
// Every 4B-4D step adds its rows (plan section 4, recipe R7a).
public sealed class EngineDomainSplitSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static string Native(string file) => File.ReadAllText(Path.Combine(Root, "src", "Openness", "Adapters", "Native", file));

    [Theory]
    [InlineData("Hmi/HmiEngineeringSteps.cs", "EngineeringSteps")]
    [InlineData("Engineering/EngineeringSteps.cs", "EngineeringSteps")]
    [InlineData("Plc/PlcSessionPort.cs", "PlcSessionPort")]
    [InlineData("Plc/PlcSessionPort.Paths.cs", "PlcSessionPort")]
    [InlineData("Plc/PlcSessionPort.Services.cs", "PlcSessionPort")]
    [InlineData("Vci/VersionControlOperations.cs", "VersionControlOperations")]
    [InlineData("Collaboration/VersionControlOperations.Teamcenter.cs", "VersionControlOperations")]
    [InlineData("Vci/VersionControlOperations.Ports.cs", "VersionControlOperations")]
    [InlineData("Safety/SafetyOperations.cs", "SafetyOperations")]
    [InlineData("Safety/SafetyOperations.Ports.cs", "SafetyOperations")]
    [InlineData("Online/OnlineOperations.cs", "OnlineOperations")]
    [InlineData("Online/OnlineOperations.Ports.cs", "OnlineOperations")]
    [InlineData("Options/OptionalProductOperations.cs", "OptionalProductOperations")]
    [InlineData("Options/OptionalProductOperations.Ports.cs", "OptionalProductOperations")]
    [InlineData("Engineering/EngineeringServices.cs", "EngineeringServicesOperations")]
    [InlineData("Engineering/EngineeringServicesOperations.cs", "EngineeringServicesOperations")]
    [InlineData("Engineering/EngineeringTransaction.cs", "EngineeringServicesOperations")]
    [InlineData("Engineering/EngineeringServicesOperations.Ports.cs", "EngineeringServicesOperations")]
    [InlineData("Reflection/EngineeringServicesOperations.Reflection.cs", "EngineeringServicesOperations")]
    [InlineData("Reflection/OpennessObjectResolver.cs", "EngineeringServicesOperations")]
    [InlineData("Libraries/LibraryInstantiation.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryInstantiation.Targets.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryPrimitives.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.DocumentImport.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.Global.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.Manage.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryService.Selection.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryOperations.cs", "LibraryOperations")]
    [InlineData("Libraries/LibraryOperations.Ports.cs", "LibraryOperations")]
    [InlineData("Hmi/HmiOperations.Classic.cs", "HmiOperations")]
    [InlineData("Hmi/HmiOperations.UnifiedHmi.cs", "HmiOperations")]
    [InlineData("Hmi/HmiOperations.Unified.cs", "HmiOperations")]
    [InlineData("Hmi/HmiOperations.Unified.Dispatch.cs", "HmiOperations")]
    [InlineData("Hmi/UnifiedHmiHardware.cs", "HmiOperations")]
    [InlineData("Hmi/HmiOperations.Ports.cs", "HmiOperations")]
    [InlineData("Optional/OptionalEngineeringOperations.cs", "OptionalEngineeringOperations")]
    [InlineData("Optional/OptionalEngineeringOperations.Ports.cs", "OptionalEngineeringOperations")]
    [InlineData("Security/ProjectSecurityOperations.cs", "ProjectSecurityOperations")]
    [InlineData("Security/ProjectProtection.cs", "ProjectSecurityOperations")]
    [InlineData("Security/ProjectSecurityOperations.Ports.cs", "ProjectSecurityOperations")]
    [InlineData("Session/ProjectLifecycleOperations.cs", "ProjectLifecycleOperations")]
    [InlineData("Session/ProjectAutomationContext.cs", "ProjectLifecycleOperations")]
    [InlineData("Session/ProjectPortalInfo.cs", "ProjectLifecycleOperations")]
    [InlineData("Session/ProjectLifecycleOperations.Ports.cs", "ProjectLifecycleOperations")]
    [InlineData("Plc/PlcNativeReadContracts.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcNativeSoftwareRead.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcSupplementaryRead.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcOfflineChecks.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcReadOperations.Software.cs", "PlcReadOperations")]
    [InlineData("Plc/PlcReadOperations.Ports.cs", "PlcReadOperations")]
    [InlineData("Plc/BlockDocumentExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcBatchDocumentExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcBatchDocumentImport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcBatchExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcBatchImport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcDocumentExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcDocumentImport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExternalSourceDelete.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExternalSourceImport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExternalSourceWorkflow.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcSpecialExport.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExchangeOperations.Software.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExchangeOperations.Software.Import.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcExchangeOperations.Ports.cs", "PlcExchangeOperations")]
    [InlineData("Plc/PlcOrganisationOperations.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationOperations.Outcome.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationOperations.Native.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationOperations.B5.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationOperations.Compile.cs", "PlcOrganisationOperations")]
    [InlineData("Plc/PlcOrganisationOperations.Ports.cs", "PlcOrganisationOperations")]
    [InlineData("Hardware/HardwareNetwork.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetwork.MappingRules.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetwork.TransferAreas.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkLegacy.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkLegacy.Connect.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkLegacy.Probes.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkLegacy.Read.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkPrimitives.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareNetworkOperations.Ports.cs", "HardwareNetworkOperations")]
    [InlineData("Hardware/HardwareDevices.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareDevices.Catalog.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareModules.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareDeviceTree.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareObjectLocation.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareLegacyWrites.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareLegacyWrites.Scalars.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/PlcDeviceAdd.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/PlcHardwareCatalog.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareDeviceOperations.Ports.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareServices.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareAddressing.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareAddressingSteps.cs", "HardwareDeviceOperations")]
    [InlineData("Hardware/HardwareAml.cs", "HardwareDeviceOperations")]
    public void Moved_file_declares_its_domain_class_only(string file, string type)
    {
        string source = Native(file);
        Assert.Matches(@"\bpartial\s+class\s+" + type + @"\b", source);
        Assert.DoesNotMatch(@"\bpartial\s+class\s+AdapterRoot\b", source);
    }

    // ARCH-4D-1: the former PlcFoundationEngine.Software.cs keeps only the exchange part (Plc/PlcExchangeOperations.Software.cs since ARCH-4D-2); the navigation
    // core and the list reads live in PlcReadOperations, Located<T> is a top-level type and the shared result helpers are engine members
    // in AdapterRoot.cs (Mutation internal since ARCH-4D-2, for the exchange port shim).
    [Fact]
    public void Software_split_keeps_the_navigation_core_in_the_read_class()
    {
        string software = Native("Plc/PlcExchangeOperations.Software.cs");
        Assert.DoesNotMatch(@"\bPlcObjectInfo\[\]\s+ListTags\s*\(", software);
        Assert.DoesNotMatch(@"\bclass\s+Located\b", software);
        Assert.DoesNotMatch(@"\bIEnumerable<Located<PlcSoftware>>\s+Plcs\s*\(", software);
        string read = Native("Plc/PlcReadOperations.Software.cs");
        Assert.Matches(@"\bpublic\s+PlcObjectInfo\[\]\s+ListTags\s*\(string plc, string table\)", read);
        Assert.Matches(@"\binternal\s+IEnumerable<Located<PlcSoftware>>\s+Plcs\s*\(\)", read);
        Assert.Matches(@"(?m)^    internal sealed class Located<T>$", Native("Plc/Located.cs"));
        string engine = Native("Session/AdapterRoot.cs");
        foreach (string helper in new[] { "internal static string Child(", "internal static PlcObjectInfo Info(", "internal PlcMutationResult Mutation(",
            "internal static void Depth(" })
            Assert.Contains(helper, engine, StringComparison.Ordinal);
        var nested = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bclass\s+Located<"))
            .Select(file => Path.GetRelativePath(Root, file).Replace('\\', '/')).ToArray();
        Assert.Equal(new[] { "src/Openness/Adapters/Native/Plc/Located.cs" }, nested);
    }

    // ARCH-4D-5b (plan section 1.5): after the domain moves the foundation engine is declared only in its root files (the 12 of the
    // plan, plus the project-lifecycle receivers that stayed with the session owner in ARCH-4C-5). ARCH-4D-5c retired the transitional
    // forwarder files this contract also admitted, so it now admits exactly these 13 files (name kept: checks are not renamed).
    [Fact]
    public void Engine_is_declared_only_in_its_root_and_forwarder_files()
    {
        string[] root = {
            "src/Openness/Adapters/Native/Engineering/AdapterRoot.WorkerFamilyCallbacks.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.BindingSnapshot.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.CrashProbes.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.CloseProject.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.Project.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.ProjectLifecycle.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.ProjectSelection.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.RuntimeQueries.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.SecondaryProjects.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.PortalDialogs.cs",
            "src/Openness/Adapters/Native/Session/AdapterRoot.PortalSession.cs",
            "src/Openness/Adapters/Session/AdapterRoot.WorkerSession.cs",
        };
        var declaring = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bpartial\s+class\s+AdapterRoot\b"))
            .Select(file => Path.GetRelativePath(Root, file).Replace('\\', '/')).OrderBy(file => file, StringComparer.Ordinal).ToArray();
        Assert.Equal(13, root.Length);
        Assert.Equal(root.OrderBy(file => file, StringComparer.Ordinal), declaring);
        foreach (string forwarder in new[] { "Forwarders", "HardwareForwarders", "PlcForwarders" })
            Assert.False(File.Exists(Path.Combine(Root, "src", "Openness", "Adapters", "Native", "Session", "AdapterRoot." + forwarder + ".cs")), forwarder);
    }

    // ARCH-4D-5d (plan section 1.1): the 4A-1 forwarding properties are retired. No part of the engine declares a member named
    // portal, project, localSession or ownsPortal, and no engine root file assigns a bare (or this.) name of that spelling, so the
    // root files read and replace the session handles and the portal ownership only through sessionContext (a bare read compiles
    // only against a local or a parameter). Every #if branch counts: the directive lines are dropped before the file is parsed.
    [Fact]
    public void Engine_root_files_reach_the_session_handles_only_through_the_context()
    {
        var found = new List<string>();
        var files = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string source = File.ReadAllText(file);
            if (!Regex.IsMatch(source, @"\bpartial\s+class\s+AdapterRoot\b")) continue;
            string relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
            files.Add(relative);
            found.AddRange(RetiredForwarderUses(source).Select(use => relative + ": " + use));
        }
        Assert.Equal(13, files.Count);
        Assert.Empty(found);
        // The scan finds a forwarder declaration and each assignment shape it claims to, in every #if branch.
        const string planted = "public sealed partial class AdapterRoot {\n"
            + "    internal TiaPortal? portal { get => sessionContext.Portal; set => sessionContext.SetPortal(value); }\n"
            + "    private bool? ownsPortal;\n#if PROJECT_MULTIUSER\n    void A() { localSession = null; this.project = null; }\n#endif\n}";
        Assert.Equal(new[] { "declares portal", "declares ownsPortal", "assigns localSession", "assigns project" },
            RetiredForwarderUses(planted));
    }

    private static string[] RetiredForwarderUses(string source)
    {
        string[] retired = { "portal", "project", "localSession", "ownsPortal" };
        string allBranches = Regex.Replace(source, @"(?m)^[ \t]*#(?:if|elif|else|endif|define|undef)\b[^\r\n]*", "");
        var syntax = CSharpSyntaxTree.ParseText(allBranches).GetRoot();
        var found = new List<string>();
        foreach (var type in syntax.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(type => type.Identifier.Text == "AdapterRoot"))
            foreach (var member in type.Members)
            {
                IEnumerable<string> names = member switch {
                    FieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Identifier.Text),
                    PropertyDeclarationSyntax property => new[] { property.Identifier.Text },
                    MethodDeclarationSyntax method => new[] { method.Identifier.Text },
                    _ => Array.Empty<string>(),
                };
                found.AddRange(names.Where(retired.Contains).Select(name => "declares " + name));
            }
        foreach (var assignment in syntax.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            string? name = assignment.Left switch {
                IdentifierNameSyntax identifier => identifier.Identifier.Text,
                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access => access.Name.Identifier.Text,
                _ => null,
            };
            if (name != null && retired.Contains(name)) found.Add("assigns " + name);
        }
        return found.ToArray();
    }

    // ARCH-4D-5c (plan section 1.1): no per-request session or other domain class under src/Openness/Adapters/Native depends on the
    // foundation engine. A class that is not a part of the engine declares no field, property, constructor parameter or method
    // parameter whose type is, or wraps (nullable, array, tuple, generic argument such as Func<>, Lazy<> or List<>), AdapterRoot,
    // except the public OpennessAdapter and its nested facets, which read the domains through the engine's public properties. Every #if
    // branch counts: the directive lines are dropped before the file is parsed; a file whose branches do not parse together is parsed
    // once per adapter release instead, and a file that parses neither way fails the contract rather than being skipped.
    [Fact]
    public void Only_the_public_adapter_facets_take_the_engine()
    {
        // AdapterDomains is the composition registry the engine builds over itself; its Engine property is the root reference through
        // which the domain ports reach the engine's own root members (plan Q3 keeps the engine as the root until ARCH-6B).
        string[] allowed = { "OpennessAdapter", "OpennessAdapter.SessionFacet", "OpennessAdapter.ProgramFacet", "OpennessAdapter.DataFacet",
            "AdapterDomains" };
        var found = new List<string>();
        var unparsed = new List<string>();
        foreach (string file in SourceFiles(Path.Combine(Root, "src", "Openness", "Adapters", "Native")).Where(file => file.EndsWith(".cs",
            StringComparison.Ordinal)))
        {
            string relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
            found.AddRange(EngineDependents(File.ReadAllText(file), AdapterReleaseDefines.Value, out var errors)
                .Select(owner => relative + ": " + owner));
            unparsed.AddRange(errors.Select(error => relative + ": " + error));
        }
        Assert.Equal(9, AdapterReleaseDefines.Value.Length);
        Assert.True(unparsed.Count == 0, "Sources that parse neither with every #if branch nor per release:\n" + string.Join("\n", unparsed));
        Assert.Contains(found, holder => holder.EndsWith(": OpennessAdapter", StringComparison.Ordinal));
        string[] outside = found.Where(holder => !allowed.Contains(holder[(holder.IndexOf(": ", StringComparison.Ordinal) + 2)..])).ToArray();
        Assert.True(outside.Length == 0, "Classes outside the engine that take or hold the engine:\n" + string.Join("\n", outside));
    }

    // The scan behind the contract above finds fields, properties, constructor and method parameters typed (qualified as, or wrapping)
    // the engine in classes that are not parts of it, including nested classes of the engine, and names each by its nesting path.
    [Fact]
    public void Engine_dependency_scan_finds_fields_properties_and_constructor_parameters()
    {
        const string source = """
            namespace TiaMcp.Adapters
            {
                public sealed partial class AdapterRoot
                {
                    private AdapterRoot? self;
                    private sealed class Nested { internal Nested(AdapterRoot owner) { } }
                }
                internal sealed class Field { private readonly TiaMcp.Adapters.AdapterRoot engine = null!; }
                internal sealed class Property { private AdapterRoot Engine => null!; }
                internal sealed class Primary(AdapterRoot engine) { }
                internal sealed class Getter { private readonly System.Func<AdapterRoot> engine = null!; }
                internal sealed class Lazy { private System.Lazy<AdapterRoot>? engine; }
                internal sealed class Many { internal AdapterRoot[] Engines { get; } = null!; }
                internal sealed class Pair { private (int, AdapterRoot) pair; }
                internal sealed class Method { internal static void Use(System.Collections.Generic.List<AdapterRoot> engines) { } }
                internal sealed class Callback { internal void Use(System.Action<AdapterRoot?> engine) { } }
                internal sealed class Clean { internal Clean(object engine) { } internal void Use(string engine) { } }
            }
            """;
        Assert.Equal(new[] { "AdapterRoot.Nested", "Field", "Property", "Primary", "Getter", "Lazy", "Many", "Pair", "Method",
            "Callback" }, EngineDependents(source, [], out var errors));
        Assert.Empty(errors);
    }

    // The same scan parses a file whose #if branches do not parse together once per release (counting each release's dependents), and
    // reports a file that parses neither way instead of skipping it.
    [Fact]
    public void Engine_dependency_scan_parses_per_release_and_refuses_unparsable_sources()
    {
        const string alternatives = """
            internal sealed class Alternatives
            {
            #if V20
                private AdapterRoot? modern;
                internal void M(int value)
            #else
                internal void M(long value)
            #endif
                { }
            }
            internal sealed class Legacy
            {
            #if !V20
                internal void Use(AdapterRoot engine) { }
            #endif
            }
            """;
        Assert.Equal(new[] { "Legacy", "Alternatives" }, EngineDependents(alternatives, [["V19"], ["V20"]], out var errors));
        Assert.Empty(errors);
        EngineDependents(alternatives, [], out errors);
        Assert.NotEmpty(errors);
        EngineDependents("internal sealed class Broken { private AdapterRoot? engine; void M( { }", [["V20"]], out errors);
        Assert.NotEmpty(errors);
    }

    // Classes (by nesting path) that hold or take the engine, from the parse with every branch or, when that parse has errors, from one
    // parse per configuration (the same fallback as SessionHandleHolders).
    private static string[] EngineDependents(string source, string[][] configurations, out string[] errors)
    {
        string text = string.Join("\n", source.Split('\n').Select(line => line.TrimStart().StartsWith('#') ? "" : line));
        var tree = CSharpSyntaxTree.ParseText(text);
        errors = Errors(tree, "every branch");
        if (errors.Length == 0) return EngineDependentsIn(tree.GetRoot());
        if (configurations.Length == 0) return [];
        var trees = configurations.Select(defines => (defines, tree: CSharpSyntaxTree.ParseText(source,
            CSharpParseOptions.Default.WithPreprocessorSymbols(defines)))).ToArray();
        errors = trees.SelectMany(parsed => Errors(parsed.tree, string.Join(",", parsed.defines))).ToArray();
        return trees.SelectMany(parsed => EngineDependentsIn(parsed.tree.GetRoot())).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string[] EngineDependentsIn(Microsoft.CodeAnalysis.SyntaxNode syntax)
    {
        static bool IsEngine(TypeSyntax type) => type switch
        {
            NullableTypeSyntax nullable => IsEngine(nullable.ElementType),
            ArrayTypeSyntax array => IsEngine(array.ElementType),
            PointerTypeSyntax pointer => IsEngine(pointer.ElementType),
            RefTypeSyntax reference => IsEngine(reference.Type),
            TupleTypeSyntax tuple => tuple.Elements.Any(element => IsEngine(element.Type)),
            QualifiedNameSyntax qualified => IsEngine(qualified.Right),
            AliasQualifiedNameSyntax alias => IsEngine(alias.Name),
            // Any generic that carries the engine (Func<>, Lazy<>, collections, and Action<>, which hands it to the class) counts.
            GenericNameSyntax generic => generic.Identifier.Text == "AdapterRoot"
                || generic.TypeArgumentList.Arguments.Any(IsEngine),
            SimpleNameSyntax simple => simple.Identifier.Text == "AdapterRoot",
            _ => false,
        };
        static bool TakesEngine(ParameterListSyntax? parameters) => parameters != null
            && parameters.Parameters.Any(parameter => parameter.Type != null && IsEngine(parameter.Type));
        static string Path(TypeDeclarationSyntax type) => string.Join(".", type.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().Reverse()
            .Select(declaration => declaration.Identifier.Text));
        var found = new List<string>();
        foreach (var type in syntax.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (type.Identifier.Text == "AdapterRoot" && type.Modifiers.Any(modifier => modifier.Text == "partial")) continue;
            var members = type.Members;
            bool holds = members.OfType<FieldDeclarationSyntax>().Any(field => IsEngine(field.Declaration.Type))
                || members.OfType<PropertyDeclarationSyntax>().Any(property => IsEngine(property.Type))
                || members.OfType<ConstructorDeclarationSyntax>().Any(constructor => TakesEngine(constructor.ParameterList))
                || members.OfType<MethodDeclarationSyntax>().Any(method => TakesEngine(method.ParameterList))
                || TakesEngine(type.ParameterList);
            if (holds) found.Add(Path(type));
        }
        return found.ToArray();
    }

    // ARCH-4D-5s: the Studio native residue (src/Openness/Adapters/Native/Studio and Policy/StudioThreadGuard.cs) had no production caller
    // and is retired; no build input may compile or link it again.
    [Fact]
    public void Studio_native_residue_is_retired_and_named_by_no_build_input()
    {
        Assert.False(Directory.Exists(Path.Combine(Root, "src", "Openness", "Adapters", "Native", "Studio")));
        Assert.False(File.Exists(Path.Combine(Root, "src", "Openness", "Adapters", "Policy", "StudioThreadGuard.cs")));
        var inputs = new[] { "src", "tests", "eng" }.SelectMany(folder => SourceFiles(Path.Combine(Root, folder)))
            .Where(file => Path.GetExtension(file) is ".csproj" or ".props" or ".targets" or ".proj").ToArray();
        Assert.Contains(inputs, file => file.EndsWith("Adapter.Sources.props", StringComparison.Ordinal));
        foreach (string file in inputs)
        {
            string text = File.ReadAllText(file).Replace('\\', '/');
            Assert.False(text.Contains("Adapters/Native/Studio/", StringComparison.Ordinal), file);
            Assert.False(text.Contains("StudioThreadGuard", StringComparison.Ordinal), file);
        }
    }

    // ARCH-4D-5s (plan section 1.1), narrowed by ARCH-4D-5c to an exact list: a session handle is held only by the 4A-1 session
    // context and by each remaining holder named below, field by field. A holder is a field or an auto-property whose type is,
    // or wraps (nullable, array, generic argument such as Lazy<>, Func<> or List<>), TiaPortal, Project, ProjectBase, LocalSession
    // or a using alias of one. Every #if branch counts: the directive lines are dropped before the file is parsed. A file whose
    // alternative branches do not parse together (for example two signatures of one method) is parsed once per release with that
    // release's defines of its project (the adapter or, since ARCH-TAIL-1k, the PLC worker, which hosts the engine) from the checked
    // eng/release/baselines/tia-feature-expectations.json instead; a file that parses neither way fails the contract rather than
    // being skipped. ARCH-TAIL-1k reviewed the list: each entry below is still needed for the reason given beside it.
    [Fact]
    public void Only_the_session_context_and_engine_root_files_hold_a_session_handle_field()
    {
        string[] allowed = {
            // The session context owns the three handles; every other reader goes through it (ARCH-4A-1).
            "src/Openness/Adapters/Native/Session/OpennessSessionContext.cs: portal",
            "src/Openness/Adapters/Native/Session/OpennessSessionContext.cs: project",
            "src/Openness/Adapters/Native/Session/OpennessSessionContext.cs: localSession",
            // The engine root's portal-event subscription: ReleasePortalEvents must unsubscribe the exact TiaPortal it subscribed to
            // after the context already holds the replacement (or null), so the context's handle cannot stand in for it.
            "src/Openness/Adapters/Native/Session/AdapterRoot.PortalSession.cs: observedPortal",
            // The public borrowed-project entry point PlcServices.Over(Func<ProjectBase>) keeps its one caller-supplied getter; its seven
            // surfaces read the project through this facade per access (ARCH-4D-5c; the harness AdapterIntegrationChecks pins Over).
            "src/Openness/Adapters/Native/Plc/PlcServices.cs: project",
        };
        var holders = new List<string>();
        var unparsed = new List<string>();
        foreach (var (folder, defines) in new[] { (Path.Combine(Root, "src", "Openness", "Adapters"), AdapterReleaseDefines.Value),
            (Path.Combine(Root, "src", "Openness", "PlcWorker"), PlcWorkerReleaseDefines.Value) })
            foreach (string file in SourceFiles(folder).Where(file => file.EndsWith(".cs", StringComparison.Ordinal)))
            {
                string relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
                holders.AddRange(SessionHandleHolders(File.ReadAllText(file), defines, out var errors)
                    .Select(name => relative + ": " + name));
                unparsed.AddRange(errors.Select(error => relative + ": " + error));
            }
        Assert.Equal(9, AdapterReleaseDefines.Value.Length);
        Assert.Equal(9, PlcWorkerReleaseDefines.Value.Length);
        Assert.Contains(SourceFiles(Path.Combine(Root, "src", "Openness", "PlcWorker")),
            file => file.EndsWith("Program.cs", StringComparison.Ordinal));
        Assert.True(unparsed.Count == 0, "Sources that parse neither with every #if branch nor per release:\n" + string.Join("\n", unparsed));
        Assert.Contains("src/Openness/Adapters/Native/Session/OpennessSessionContext.cs: portal", holders);
        Assert.Equal(allowed.Order(StringComparer.Ordinal), holders.Order(StringComparer.Ordinal));
    }

    // The scan behind the contract above recognises every holder shape it claims to, and refuses a source it cannot parse.
    [Fact]
    public void Session_handle_scan_finds_fields_auto_properties_and_wrapped_handles()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using Siemens.Engineering;
            using Siemens.Engineering.Multiuser;
            using EngineeringProject = Siemens.Engineering.ProjectBase;
            namespace Fixture
            {
                internal sealed class Holder
                {
                    private TiaPortal? portal;
                    private readonly Siemens.Engineering.Project[] projects = Array.Empty<Siemens.Engineering.Project>();
                    private Lazy<Project> lazy = null!;
                    private Func<EngineeringProject?> getter = null!;
                    private Dictionary<string, List<TiaPortal>> nested = new();
                    private (int, LocalSession) pair;
                    internal Project? Auto { get; set; }
                    internal TiaPortal Init { get; init; } = null!;
            #if PROJECT_BASE
                    internal ProjectBase? Conditional { get; private set; }
            #endif
                    internal Project? Computed => null;
                    internal TiaPortal? Forwarded { get => portal; set => portal = value; }
                    internal Action<TiaPortal>? Callback { get; set; }
                    private int count;
                    private ProjectSettings? settings;
                    internal void Use() { Project local = null!; _ = local; }
                }
                internal interface IHolder { Project? Current { get; } }
            }
            """;
        Assert.Equal(new[] { "portal", "projects", "lazy", "getter", "nested", "pair", "Auto", "Init", "Conditional" },
            SessionHandleHolders(source, [], out var errors));
        Assert.Empty(errors);
        // Two signatures of one method do not parse together; each release configuration parses, and its holders count.
        const string alternatives = """
            internal sealed class Alternatives
            {
            #if V20
                private Project? modern;
                internal void M(int value)
            #else
                internal void M(long value)
            #endif
                { }
            }
            """;
        Assert.Equal(new[] { "modern" }, SessionHandleHolders(alternatives, [["V19"], ["V20"]], out errors));
        Assert.Empty(errors);
        SessionHandleHolders(alternatives, [], out errors);
        Assert.NotEmpty(errors);
        SessionHandleHolders("internal sealed class Broken { private Project? project; void M( { }", [["V20"]], out errors);
        Assert.NotEmpty(errors);
    }

    private static readonly Lazy<string[][]> AdapterReleaseDefines = new(() => ReleaseDefines("src/Openness/Adapters/TiaMcp.Adapter.csproj"));

    private static readonly Lazy<string[][]> PlcWorkerReleaseDefines = new(() => ReleaseDefines("src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj"));

    private static string[][] ReleaseDefines(string project) => System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(Path.Combine(Root, "eng", "release", "baselines", "tia-feature-expectations.json")))!.AsArray()
        .Where(row => (string)row!["project"]! == project)
        .Select(row => row!["defineConstants"]!.AsArray().Select(define => (string)define!).ToArray()).ToArray();

    private static readonly string[] SessionHandleTypes = { "TiaPortal", "Project", "ProjectBase", "LocalSession" };

    // Fields and auto-properties (accessors without bodies, outside interfaces) whose type mentions a session handle type or alias,
    // from the parse with every branch or, when that parse has errors, from one parse per configuration.
    private static string[] SessionHandleHolders(string source, string[][] configurations, out string[] errors)
    {
        string text = string.Join("\n", source.Split('\n').Select(line => line.TrimStart().StartsWith('#') ? "" : line));
        var tree = CSharpSyntaxTree.ParseText(text);
        errors = Errors(tree, "every branch");
        if (errors.Length == 0) return HoldersIn(tree.GetRoot());
        if (configurations.Length == 0) return [];
        var trees = configurations.Select(defines => (defines, tree: CSharpSyntaxTree.ParseText(source,
            CSharpParseOptions.Default.WithPreprocessorSymbols(defines)))).ToArray();
        errors = trees.SelectMany(parsed => Errors(parsed.tree, string.Join(",", parsed.defines))).ToArray();
        return trees.SelectMany(parsed => HoldersIn(parsed.tree.GetRoot())).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string[] Errors(Microsoft.CodeAnalysis.SyntaxTree tree, string configuration) => tree.GetDiagnostics()
        .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
        .Select(d => "[" + configuration + "] " + (d.Location.GetLineSpan().StartLinePosition.Line + 1) + ": " + d.GetMessage()).ToArray();

    private static string[] HoldersIn(Microsoft.CodeAnalysis.SyntaxNode syntax)
    {
        var names = new HashSet<string>(SessionHandleTypes, StringComparer.Ordinal);
        foreach (var alias in syntax.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias != null))
            if (MentionsHandle(alias.NamespaceOrType!, names)) names.Add(alias.Alias!.Name.Identifier.Text);
        var holders = new List<string>();
        foreach (var member in syntax.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            if (member is FieldDeclarationSyntax field && MentionsHandle(field.Declaration.Type, names))
                holders.AddRange(field.Declaration.Variables.Select(variable => variable.Identifier.Text));
            else if (member is PropertyDeclarationSyntax property && property.Parent is not InterfaceDeclarationSyntax
                && property.AccessorList is { } accessors && accessors.Accessors.All(a => a.Body == null && a.ExpressionBody == null)
                && MentionsHandle(property.Type, names))
                holders.Add(property.Identifier.Text);
        }
        return holders.ToArray();
    }

    private static bool MentionsHandle(TypeSyntax type, HashSet<string> names) => type switch
    {
        NullableTypeSyntax nullable => MentionsHandle(nullable.ElementType, names),
        ArrayTypeSyntax array => MentionsHandle(array.ElementType, names),
        PointerTypeSyntax pointer => MentionsHandle(pointer.ElementType, names),
        RefTypeSyntax reference => MentionsHandle(reference.Type, names),
        TupleTypeSyntax tuple => tuple.Elements.Any(element => MentionsHandle(element.Type, names)),
        QualifiedNameSyntax qualified => MentionsHandle(qualified.Right, names),
        AliasQualifiedNameSyntax alias => MentionsHandle(alias.Name, names),
        // An Action<> only receives its arguments; every other generic (Func<>, Lazy<>, collections) can return or keep them.
        GenericNameSyntax generic => names.Contains(generic.Identifier.Text) || generic.Identifier.Text != "Action"
            && generic.TypeArgumentList.Arguments.Any(argument => MentionsHandle(argument, names)),
        SimpleNameSyntax simple => names.Contains(simple.Identifier.Text),
        _ => false,
    };

    private static IEnumerable<string> SourceFiles(string folder)
    {
        foreach (string file in Directory.EnumerateFiles(folder)) yield return file;
        foreach (string child in Directory.EnumerateDirectories(folder))
            if (!TiaMcp.Tests.Shared.TestPaths.IsOutputFolder(Path.GetFileName(child)))
                foreach (string file in SourceFiles(child)) yield return file;
    }

    [Fact]
    public void No_source_declares_the_nested_organisation_session()
    {
        var declarations = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bclass\s+OrganisationSession\b"))
            .Select(file => Path.GetRelativePath(Root, file)).ToArray();
        Assert.Empty(declarations);
    }

    // ARCH-4B-2: the collaboration binding is replaced by the session context.
    [Fact]
    public void Collaboration_session_reads_the_context_not_the_engine()
    {
        Assert.False(File.Exists(Path.Combine(Root, "src", "Openness", "Adapters", "Native", "Collaboration", "CollaborationBinding.cs")));
        string source = Native("Collaboration/CollaborationSession.cs");
        Assert.DoesNotContain("AdapterRoot", source, StringComparison.Ordinal);
        Assert.Contains("domains.Context.Portal", source, StringComparison.Ordinal);
        Assert.Contains("domains.Context.Project", source, StringComparison.Ordinal);
    }

    // ARCH-4B-2 (plan Q4): the moved Safety facade keeps each admission wrapper and its non-inlined core word for word, so the
    // optional Safety assemblies still load only after admission.
    [Theory]
    [InlineData("ExecuteSafety", "SafetyRequest", "Siemens.Engineering.Safety")]
    [InlineData("ExecuteSafetyValidation", "SafetyValidationRequest", "Siemens.Engineering.SafetyValidation")]
    public void Safety_facade_keeps_the_admission_wrapper_and_non_inlined_core(string operation, string request, string assembly)
    {
        string source = Native("Safety/SafetyOperations.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("public HardwareAddressingReply " + operation + "(" + request + " request, bool dryRun = true)\n"
            + "        => OptionalAssemblyAdmission.Run(ReleaseKey, \"" + assembly + "\", () => " + operation + "Core(request, dryRun));",
            source, StringComparison.Ordinal);
        Assert.Contains("[MethodImpl(MethodImplOptions.NoInlining)]\n    private HardwareAddressingReply " + operation + "Core(" + request
            + " request, bool dryRun)", source, StringComparison.Ordinal);
    }

    // ARCH-4C-4 (plan Q4): the moved SiVArc, Startdrive and DCC facades keep each admission wrapper (DCC nested inside the Startdrive
    // admission) and its non-inlined core word for word in OptionalEngineeringOperations, so the optional assemblies still load only
    // after admission.
    [Theory]
    [InlineData("ExecuteSivarc",
        "=> OptionalAssemblyAdmission.Run(ReleaseKey, \"Siemens.Engineering.Sivarc\", () => ExecuteSivarcCore(request, dryRun));")]
    [InlineData("ExecuteStartdrive",
        "=> OptionalAssemblyAdmission.Run(ReleaseKey, \"Siemens.Engineering.Startdrive\", () => ExecuteStartdriveCore(request, dryRun));")]
    [InlineData("ExecuteDcc", "=> OptionalAssemblyAdmission.Run(ReleaseKey, \"Siemens.Engineering.Startdrive\",\n"
        + "            () => OptionalAssemblyAdmission.Run(ReleaseKey, \"Siemens.Engineering.DCC\", () => ExecuteDccCore(request, dryRun)));")]
    public void Optional_engineering_facade_keeps_the_admission_wrapper_and_non_inlined_core(string operation, string wrapper)
    {
        string source = Native("Optional/OptionalEngineeringOperations.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Matches(@"\bpublic\s+sealed\s+partial\s+class\s+OptionalEngineeringOperations\b", source);
        Assert.Contains("public HardwareAddressingReply " + operation + "(OptionalEngineeringRequest request, bool dryRun = true)\n        "
            + wrapper, source, StringComparison.Ordinal);
        Assert.Contains("[MethodImpl(MethodImplOptions.NoInlining)]\n    private HardwareAddressingReply " + operation
            + "Core(OptionalEngineeringRequest request, bool dryRun)", source, StringComparison.Ordinal);
    }

    // ARCH-TAIL-1a: the CFC / Test Suite facade keeps its assembly-load catch effective. The core and the CFC and Test Suite branches
    // are non-inlined methods, and each optional adapter is created only inside its own branch, so the JIT resolves an optional
    // assembly inside the try of ExecuteOptionalProduct and only for that product's operations.
    [Fact]
    public void Optional_product_core_and_branches_are_not_inlined()
    {
        string source = Native("Options/OptionalProductOperations.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("try { return ExecuteOptionalProductCore(session, request); }\n"
            + "        catch (Exception error) when (OptionalProductFailures.IsAssemblyLoadFailure(error))", source, StringComparison.Ordinal);
        foreach (string method in new[] { "ExecuteOptionalProductCore", "ExecuteCfc", "ExecuteTestSuite" })
            Assert.Contains("[MethodImpl(MethodImplOptions.NoInlining)]\n    private static OptionalProductReply " + method
                + "(OptionalProductSession session, OptionalProductRequest request)", source, StringComparison.Ordinal);
        string core = AdapterSourceList.BlockAfter(source, "private static OptionalProductReply ExecuteOptionalProductCore(");
        Assert.DoesNotContain("CfcAdapter", core, StringComparison.Ordinal);
        Assert.DoesNotContain("TestSuiteAdapter", core, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(AdapterSourceList.BlockAfter(source, "private static OptionalProductReply ExecuteCfc("), @"new CfcAdapter\(").Count);
        Assert.Equal(4, Regex.Matches(AdapterSourceList.BlockAfter(source, "private static OptionalProductReply ExecuteTestSuite("),
            @"new TestSuiteAdapter\(").Count);
        Assert.Equal(2, Regex.Matches(source, @"new CfcAdapter\(").Count);
        Assert.Equal(4, Regex.Matches(source, @"new TestSuiteAdapter\(").Count);
    }

    // ARCH-TAIL-1a: the Teamcenter facade uses the optional-product admission (Siemens.Engineering.TeamcenterGateway is a separate
    // assembly on V21) in front of a non-inlined core, like the SiVArc, Startdrive, DCC and Safety facades; the session reset drops
    // the cached adapter, and only the core creates it.
    [Fact]
    public void Teamcenter_facade_keeps_the_admission_wrapper_non_inlined_core_and_reset()
    {
        string source = Native("Collaboration/VersionControlOperations.Teamcenter.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("public VersionControlResult ExecuteTeamcenter(TeamcenterRequest request, bool dryRun = true)\n"
            + "        => OptionalAssemblyAdmission.RunAs(ReleaseKey, \"Siemens.Engineering.TeamcenterGateway\","
            + " () => ExecuteTeamcenterCore(request, dryRun),\n"
            + "            refusal => new VersionControlResult { Message = refusal.Message, Meta = refusal.Meta });", source, StringComparison.Ordinal);
        Assert.Contains("[MethodImpl(MethodImplOptions.NoInlining)]\n    private VersionControlResult ExecuteTeamcenterCore(TeamcenterRequest request,"
            + " bool dryRun)", source, StringComparison.Ordinal);
        Assert.Equal("{ #if COLLABORATION_TEAMCENTER teamcenter = null; #endif }",
            Regex.Replace(AdapterSourceList.BlockAfter(source, "internal void ResetTeamcenter()"), @"\s+", " "));
        Assert.Single(Regex.Matches(source, @"\bteamcenter \?\?= new TeamcenterAdapter\("));
        Assert.Contains("teamcenter ??= new TeamcenterAdapter(", AdapterSourceList.BlockAfter(source, "private VersionControlResult ExecuteTeamcenterCore("),
            StringComparison.Ordinal);
        string admission = Native("Optional/OptionalAssemblyAdmission.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("        Func<AssemblyName, Assembly>? load = null)\n        => RunAs(release, assembly, operation, refusal => refusal, load);",
            admission, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(admission, @"return convert\(refusal\);").Count);
    }

    // ARCH-TAIL-1a: the family callbacks register one more session-reset observer after the four former ones, the cached Teamcenter
    // adapter, and one portal observer, the engineering transaction scope (HasEngineeringTransaction reads engineeringTransactionAccess).
    // The scope is forgotten only when the context releases or replaces the portal (InvalidateSharedSession, DisconnectCore and
    // ShutdownPortal release it), never on a reset that keeps the portal; the forget drops the three scope fields without a native call.
    [Fact]
    public void Session_reset_observers_forget_the_engineering_transaction_and_the_teamcenter_adapter()
    {
        string callbacks = Native("Engineering/AdapterRoot.WorkerFamilyCallbacks.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("domains.Hmi.unifiedPages = null; }));\n#endif\n"
            + "                // ARCH-TAIL-1a: the Teamcenter adapter ends with the session; the open engineering transaction scope only with its portal.\n"
            + "                sessionContext.AddObserver(new SessionResetObserver(domains.VersionControl.ResetTeamcenter));\n"
            + "                sessionContext.AddPortalObserver(new SessionResetObserver(domains.EngineeringServices.ForgetEngineeringTransaction));\n"
            + "                _workerFamilyObserversRegistered = true;", callbacks, StringComparison.Ordinal);
        string transaction = Native("Engineering/EngineeringTransaction.cs");
        Assert.Contains("public bool HasEngineeringTransaction => engineeringTransactionAccess != null;", transaction, StringComparison.Ordinal);
        Assert.Equal("{ engineeringTransaction = null; engineeringTransactionId = null; engineeringTransactionAccess = null; }",
            Regex.Replace(AdapterSourceList.BlockAfter(transaction, "internal void ForgetEngineeringTransaction()"), @"\s+", " "));
        var adapter = new[] { "Native", "Session" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(Root, "src", "Openness", "Adapters", folder),
            "*.cs",
            SearchOption.AllDirectories)).Select(File.ReadAllText).ToArray();
        Assert.Equal(2, adapter.Sum(text => Regex.Matches(text, @"\bForgetEngineeringTransaction\b").Count));
        Assert.Equal(1, adapter.Sum(text => Regex.Matches(text, @"\.AddPortalObserver\(").Count));
        string context = Native("Session/OpennessSessionContext.cs");
        Assert.Equal("{ RequireOwnerThread(); var previous = portal; portal = value; if (previous != null && !ReferenceEquals(previous, value))"
            + " foreach (var observer in portalObservers.ToArray()) observer.SessionReset(); }",
            Regex.Replace(AdapterSourceList.BlockAfter(context, "internal void SetPortal(TiaPortal? value)"), @"\s+", " "));
        Assert.Single(Regex.Matches(context, @"\bportal = "));
        foreach (var (file, method) in new[] { ("Session/AdapterRoot.cs", "public void InvalidateSharedSession()"),
            ("Session/AdapterRoot.cs", "private PlcDisconnectResult DisconnectCore(bool userRequested)"),
            ("Session/AdapterRoot.PortalSession.cs", "sessionContext.ResetObservers();\n            sessionContext.SetPortal(null);") })
        {
            string source = Native(file).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.Contains("sessionContext.SetPortal(null);", method.Contains('\n') ? method : AdapterSourceList.BlockAfter(source, method),
                StringComparison.Ordinal);
            if (method.Contains('\n')) Assert.Contains(method, source, StringComparison.Ordinal);
        }
    }

    // ARCH-4C-4: each non-inlined core saves the ambient OptionalInputs.Current, sets the request, runs the V20+ dispatch inside
    // try and restores the saved value in finally; before V20 it runs the legacy adapter. Compared with whitespace collapsed.
    [Theory]
    [InlineData("ExecuteSivarc")]
    [InlineData("ExecuteStartdrive")]
    [InlineData("ExecuteDcc")]
    public void Optional_engineering_core_restores_the_ambient_inputs_in_finally(string operation)
    {
        string source = Native("Optional/OptionalEngineeringOperations.cs");
        int start = source.IndexOf("private HardwareAddressingReply " + operation + "Core(", StringComparison.Ordinal);
        Assert.True(start >= 0, operation + "Core not found");
        int end = source.IndexOf("throw new NotSupportedException(\"The requested optional-product operation is unavailable on this release.\");",
            start, StringComparison.Ordinal);
        Assert.True(end > start, operation + "Core has no closing refusal");
        string body = Regex.Replace(source[start..end], @"\s+", " ");
        // The V21.1 SDK has no DCC module (ADR 0060 D4): there the DCC core has neither route and ends at the closing refusal.
        bool dcc = operation == "ExecuteDcc";
        string save = (dcc ? "#if OPTIONAL_DCC" : "#if OPTIONAL_V20_PLUS") + " var previous = OptionalInputs.Current; OptionalInputs.Current = request; try "
            + "{ var session = new OptionalSession(domains); switch (request.Operation) {";
        string restore = "} } finally { OptionalInputs.Current = previous; } " + (dcc ? "#elif !OPTIONAL_V20_PLUS" : "#else")
            + " return new LegacyOptionalAdapter(domains, request)"
            + ".Execute(); #endif ";
        Assert.Contains(save, body, StringComparison.Ordinal);
        Assert.EndsWith(restore, body, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(body, @"OptionalInputs\.Current = ").Count);
        Assert.Single(Regex.Matches(body, @"\bfinally\b"));
    }

    // ARCH-4C-3 (plan section 1.1, Q5): without session observers, binding falls back to HmiOperations.ResetReadFaultAndToken, which
    // runs the two former engine statements in their order (HMI read fault first, then the content-token generation). The
    // Adapters.Contracts stand-in, which the observer tests run against, repeats the same body.
    [Fact]
    public void Hmi_binding_fallback_resets_the_read_fault_before_the_token()
    {
        static string Body(string source)
        {
            int start = source.IndexOf("internal void ResetReadFaultAndToken()", StringComparison.Ordinal);
            Assert.True(start >= 0, "ResetReadFaultAndToken not found");
            int open = source.IndexOf('{', start), close = source.IndexOf('}', open);
            return Regex.Replace(source[(open + 1)..close], @"\s+", " ").Trim();
        }
        const string expected = "domains.Steps.hmiReadFault = null; _hmiTokenGeneration = Guid.NewGuid().ToString(\"N\");";
        Assert.Equal(expected, Body(Native("Hmi/HmiOperations.Ports.cs")));
        Assert.Equal(expected, Body(File.ReadAllText(Path.Combine(Root, "tests", "Openness", "TiaMcp.Adapters.Contracts.Tests",
            "WorkerFamilyStandIns.cs"))));
        Assert.Contains("if (sessionContext.HasObservers) sessionContext.ResetObservers();\n            else domains.Hmi.ResetReadFaultAndToken();\n",
            Native("Session/AdapterRoot.ProjectSelection.cs").Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    // ARCH-4C-3: the Adapters.Contracts stand-in's DefaultUnifiedHmiToken, which the token tests run against, keeps the real body
    // (UnifiedHmiHardware.cs) word for word.
    [Fact]
    public void Hmi_stand_in_content_token_keeps_the_real_body()
    {
        static string Member(string source)
        {
            int start = source.IndexOf("internal string DefaultUnifiedHmiToken(", StringComparison.Ordinal);
            Assert.True(start >= 0, "DefaultUnifiedHmiToken not found");
            return Regex.Replace(source[start..(source.IndexOf(';', start) + 1)], @"\s+", " ").Trim();
        }
        const string expected = "internal string DefaultUnifiedHmiToken(string scope, Dictionary<string, object?> content) => "
            + "HmiContentTokenPolicy.Compute(_hmiTokenGeneration, scope, content, EngineeringPlcSession.SerializeEvidence);";
        Assert.Equal(expected, Member(Native("Hmi/UnifiedHmiHardware.cs")));
        Assert.Equal(expected, Member(File.ReadAllText(Path.Combine(Root, "tests", "Openness", "TiaMcp.Adapters.Contracts.Tests",
            "WorkerFamilyStandIns.cs"))));
    }

    // ARCH-4D-3: CompileSelected moved into PlcOrganisationOperations word for word. Its Safety login path (the admitted optional
    // Safety reference that WorkerFacadeApiMetadataChecks names as its one nested-type exception) and the issue marking around the
    // native compile are pinned by the SHA-256 of the whole method text (LF line ends) from e28650d66, updated only for the two REL-TABLE-1 assembly lookups.
    [Fact]
    public void Organisation_compile_keeps_the_safety_login_path_word_for_word()
    {
        string source = Native(CompileFile).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Matches(@"\bpublic\s+sealed\s+partial\s+class\s+PlcOrganisationOperations\b", source);
        int start = source.IndexOf("        private PlcCompileResult CompileSelected(", StringComparison.Ordinal);
        int end = source.IndexOf("        private static IEnumerable<PlcDiagnostic> Messages(", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "CompileSelected not found");
        string method = source[start..end];
        Assert.Contains("admin=((IEngineeringServiceProvider)(DeviceItem)selected.Context!).GetService<Siemens.Engineering.Safety"
            + ".SafetyAdministration>()", method, StringComparison.Ordinal);
        Assert.Contains("var failure = SafetyLoginFailure.Attempt(() => admin.LoginToSafetyOfflineProgram(secure),", method, StringComparison.Ordinal);
        Assert.Equal("fa3b379269f462b10c44670d4b9d33adad42b2ef0e96db4a38f17bf653a3c028",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(method))).ToLowerInvariant());
    }

    [Fact]
    public void CompileSelectedVerifiesTheSplitSafetyAssemblyBeforeLoginAndLogsOffAfterCompile()
    {
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols("PLC_SAFETY");
        var tree = CSharpSyntaxTree.ParseText(Native(CompileFile), options);
        var method = Assert.Single(tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>(), m => m.Identifier.Text == "CompileSelected");
        var body = method.Body!.Statements;
        var password = Assert.Single(body.OfType<IfStatementSyntax>(), statement =>
            statement.Condition.DescendantTokens().Select(t => t.Text).SequenceEqual(new[] { "password", ".", "Length", "!=", "0" }));
        int index = body.IndexOf(password);
        static void Statement(StatementSyntax statement, string expected)
            => Assert.Equal(SyntaxFactory.ParseStatement(expected).DescendantTokens().Select(t => t.Text),
                statement.DescendantTokens().Select(t => t.Text));

        Statement(body[index - 5], "RequireTargetOffline(selected);");
        Statement(body[index - 4], "var unobservedDevices = CheckProjectOfflineProviders();");
        Statement(body[index - 1], "bool loggedOnHere = false;");
        Assert.Null(password.Else);
        var guarded = Assert.IsType<BlockSyntax>(password.Statement).Statements;
        Assert.Equal(4, guarded.Count);
        Statement(guarded[0], "var release = TiaRelease.Get(ReleaseKey);");
        Statement(guarded[1], """
            if (release.SplitAssemblies)
            {
                var assembly = typeof(Siemens.Engineering.Safety.SafetyAdministration).Assembly;
                EngineeringAssemblyIdentity.RequireMatch(OpennessAssemblyNames.Sibling(release.CoreAssemblyIdentity, "Siemens.Engineering.Safety"),
                    assembly.GetName(), assembly.Location);
                if (!string.Equals(Path.GetDirectoryName(assembly.Location), Path.GetDirectoryName(typeof(PlcSoftware).Assembly.Location),
                        StringComparison.OrdinalIgnoreCase))
                    throw new FileLoadException("Safety must come from the selected V21 API directory.");
            }
            """);
        Statement(guarded[2], """
            admin = ((IEngineeringServiceProvider)(DeviceItem)selected.Context!).GetService<Siemens.Engineering.Safety.SafetyAdministration>()
                ?? throw new AdapterPreconditionException("The selected PLC does not provide SafetyAdministration; password was not ignored.",
                    "softwarePath", false);
            """);
        Statement(guarded[3], """
            if (!admin.IsLoggedOnToSafetyOfflineProgram)
            {
                using (var secure = new System.Net.NetworkCredential("", password).SecurePassword)
                {
                    markIssued();
                    var failure = SafetyLoginFailure.Attempt(() => admin.LoginToSafetyOfflineProgram(secure),
                        () => admin.IsLoggedOnToSafetyOfflineProgram, () => admin.LogoffFromSafetyOfflineProgram(), reportConnectionLoss: true);
                    if (failure != null) throw failure.CompileException();
                }
                loggedOnHere = true;
            }
            """);
        Statement(body[index + 1], """
            try { RequireTargetOffline(selected); unobservedDevices = CheckProjectOfflineProviders(); markIssued(); result = compiler!.Compile(); }
            catch (Exception ex)
            {
                if (loggedOnHere)
                {
                    try { admin!.LogoffFromSafetyOfflineProgram(); }
                    catch
                    {
                        ex.GetBaseException().Data["foundationPriorMutation"] = true;
                        ex.Data["safetyCleanup"] = "Safety logoff also failed; inspect the session manually.";
                    }
                }
                throw;
            }
            """);
        Statement(body[index + 2], """
            if (loggedOnHere)
            {
                try { admin!.LogoffFromSafetyOfflineProgram(); }
                catch { throw new InvalidOperationException("Compile returned but safety logoff failed; session outcome is unknown."); }
            }
            """);
    }

    // ARCH-4D-3: the second admitted nested-type exception of WorkerFacadeApiMetadataChecks, the V21 ReadProbeSivarc crash-probe
    // binding on AdapterRoot (diagnostics row), is pinned word for word like CompileSelected: the SHA-256 of the method text
    // (LF line ends, from its signature to its closing brace) as it stands at e28650d66, plus the SiVArc calls the binding makes.
    [Fact]
    public void Engine_sivarc_probe_keeps_its_binding_word_for_word()
    {
        string source = Native("Session/AdapterRoot.CrashProbes.cs").Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Matches(@"\bpublic\s+sealed\s+partial\s+class\s+AdapterRoot\b", source);
        Assert.Equal("60546e1d36d6f613658cb5f7d51050f2f7aa693ee288ed2a9747c60f3ae937d2", SivarcProbeHash(source));
        string method = SivarcProbeMethod(source);
        foreach (string call in new[] { "((CodeBlock)block).GetService<SivarcDataProvider>()", "((SivarcDataProvider)provider).TagDefinitions",
            "((SivarcDataProvider)provider).TextDefinitions", "tags.Count : ((TextDefinitionComposition)definitions).Count",
            "tags.Find(key) : ((TextDefinitionComposition)definitions).Find(key)",
            "tags[index] : ((TextDefinitionComposition)definitions)[index]", "tag.Name : ((TextDefinition)item).Name" })
            Assert.Contains(call, method, StringComparison.Ordinal);
        // A one-byte edit of the method text changes the pinned hash.
        int at = source.IndexOf("TagDefinitions = provider", StringComparison.Ordinal);
        Assert.NotEqual(SivarcProbeHash(source), SivarcProbeHash(source[..at] + "X" + source[(at + 1)..]));
    }

    private static string SivarcProbeMethod(string source)
    {
        int start = source.IndexOf("        public Dictionary<string, object?> ReadProbeSivarc(", StringComparison.Ordinal);
        Assert.True(start >= 0, "ReadProbeSivarc not found");
        int end = source.IndexOf("\n        }\n", start, StringComparison.Ordinal) + "\n        }\n".Length;
        return source[start..end];
    }

    private static string SivarcProbeHash(string source) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(SivarcProbeMethod(source)))).ToLowerInvariant();

    private const string CompileFile = "Plc/PlcOrganisationOperations.Compile.cs";
}
