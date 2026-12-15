using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TiaMcp.PlcWorker;
using TiaMcp.Versioning;
using Xunit;

namespace TiaMcp.FoundationHost.Tests;

// Metadata checks over the built workers (src/Openness/PlcWorker/bin/<key>/Release/net48, bytes only, no load) for every facade type that
// the worker registry binds in a release. Like ApiMetadataChecks they need the built workers, so they run in the foundation-api suite.
// - worker-operation-signatures: per release, sorted operation -> return type and parameters (name, type, default) of the bound
//   method (the "<name>Scoped" overload where the module selects it), without the declaring type. Parameter binding is by name, so
//   moving an operation to another facade must leave this golden unchanged. Capture with TIA_MCP_UPDATE_GOLDEN=1.
// - Facade isolation: no field, base type or method signature of a registered facade names an optional Siemens product namespace
//   or a type defined in an optional product assembly, so reflecting or creating the facade at start-up never loads an optional assembly before admission.
// - HostObserve "reflection" reports probe = true: the facade that serves plc-online.ExecuteOnline has that method.
public sealed class WorkerFacadeApiMetadataChecks
{
    private static readonly Regex OptionalNamespace = new(
        "(^|[^A-Za-z0-9_.])Siemens\\.Engineering\\.(Sivarc|Startdrive|DCC|Safety|SafetyValidation|TeamcenterGateway|CFC|TestSuite)($|[^A-Za-z0-9_])",
        RegexOptions.CultureInvariant);

    // The optional product assemblies the namespace rule names. A type counts as optional when its reference resolves to one of them,
    // whatever its namespace: SiVArc types live in Siemens.Engineering.SiVArc and Startdrive/DCC types in
    // Siemens.Engineering.MC.Drives, which the namespace rule alone misses.
    private static readonly HashSet<string> OptionalAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Siemens.Engineering.Sivarc", "Siemens.Engineering.Startdrive", "Siemens.Engineering.DCC", "Siemens.Engineering.Safety",
        "Siemens.Engineering.SafetyValidation", "Siemens.Engineering.TeamcenterGateway", "Siemens.Engineering.CFC", "Siemens.Engineering.TestSuite"
    };

    public static IEnumerable<object[]> Releases() => TiaVersionCatalog.Runnable.Select(release => new object[] { release.Key });

    [Theory, MemberData(nameof(Releases))]
    public void Worker_operation_signatures_match_the_golden(string release)
    {
        using var binaries = new Binaries(release);
        var lines = new List<string>();
        foreach (var row in WorkerOperations.FacadesFor(release))
        {
            var (reader, type) = binaries.Facade(row.Facade);
            var methods = type.GetMethods().Select(reader.GetMethodDefinition)
                .Where(m => (m.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public && (m.Attributes & MethodAttributes.Static) == 0)
                .ToArray();
            foreach (string name in row.Names)
            {
                var bound = methods.Where(m => reader.GetString(m.Name) == name + "Scoped").ToArray();
                if (!WorkerOperations.ScopedOperations.Contains(name) || bound.Length == 0)
                    bound = methods.Where(m => reader.GetString(m.Name) == name).ToArray();
                var method = Assert.Single(bound);
                var signature = method.DecodeSignature(new FamilyReplyApiMetadataChecks.TypeNames(), null);
                var parameters = method.GetParameters().Select(reader.GetParameter).Where(p => p.SequenceNumber > 0)
                    .OrderBy(p => p.SequenceNumber).ToArray();
                Assert.Equal(signature.ParameterTypes.Length, parameters.Length);
                lines.Add((row.Prefix.Length == 0 ? name : row.Prefix + "." + name) + " -> " + signature.ReturnType + " ("
                    + string.Join(", ", parameters.Select((p, i) => reader.GetString(p.Name) + ": " + signature.ParameterTypes[i] + Default(reader, p)))
                    + ")");
            }
        }
        lines.Sort(StringComparer.Ordinal);
        string actual = string.Join("\n", lines) + "\n";
        string golden = Path.Combine(Root, "tests/Host/TiaMcp.FoundationHost.Tests/Fixtures/WorkerOperationSignatures", release + ".txt");
        if (Environment.GetEnvironmentVariable("TIA_MCP_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
            File.WriteAllText(golden, actual, new UTF8Encoding(false));
            Assert.Fail($"Captured {golden}. Unset TIA_MCP_UPDATE_GOLDEN and rerun to verify.");
        }
        Assert.True(File.Exists(golden), "Missing worker-operation-signatures golden: " + golden);
        Assert.Equal(File.ReadAllText(golden).Replace("\r\n", "\n", StringComparison.Ordinal), actual);
    }

    [Theory, MemberData(nameof(Releases))]
    public void Registered_facades_reference_no_optional_product_namespace(string release)
    {
        using var binaries = new Binaries(release);
        var found = new List<string>();
        foreach (string facade in WorkerOperations.FacadesFor(release).Select(row => row.Facade).Distinct(StringComparer.Ordinal))
        {
            var (reader, type) = binaries.Facade(facade);
            found.AddRange(OptionalReferences(reader, type, facade));
        }
        Assert.True(found.Count == 0, release + " registered facades name optional product types:\n" + string.Join("\n", found));
        Assert.True(OptionalNamespace.IsMatch("System.Func<Siemens.Engineering.Safety.SafetyAdministration>"));
        Assert.False(OptionalNamespace.IsMatch("Siemens.Engineering.SafetyAdministrationX.Item"));
        // ARCH-TAIL-1a: the same rule over the fields of every adapter type that a registered facade reaches through its fields, at any
        // depth (the Teamcenter adapter a facade field holds, with its connection-info field); only the admitted field paths may name
        // optional product types there.
        var reached = FieldOptionalReferences(binaries, WorkerOperations.FacadesFor(release).Select(row => row.Facade));
        var unadmitted = UnadmittedFieldReferences(release, reached);
        Assert.True(unadmitted.Count == 0, release + " adapter types reached through registered facade fields name optional product types outside the"
            + " admitted fields:\n" + string.Join("\n", unadmitted));
    }

    // Negative case (ARCH-TAIL-1a): the Teamcenter connection-info field sits one field below the version-control facade, which the
    // facade rule above does not see. The field rule reports it, and only its admission keeps it out of the failures.
    [Fact]
    public void Field_isolation_reports_the_teamcenter_connection_field_below_the_version_control_facade()
    {
        using var binaries = new Binaries("21");
        const string facade = "TiaMcp.Adapters.VersionControlOperations";
        var (reader, type) = binaries.Facade(facade);
        Assert.Empty(OptionalReferences(reader, type, facade));
        var reached = FieldOptionalReferences(binaries, new[] { facade });
        const string connection = "TiaMcp.Adapters.Native.Collaboration.TeamcenterAdapter field _teamcenterConnection: "
            + "[Siemens.Engineering.TeamcenterGateway]Siemens.Engineering.TeamcenterGateway.TcGatewayConnectionInfo";
        Assert.Contains(connection, reached);
        Assert.Empty(UnadmittedFieldReferences("21", reached));
        Assert.Contains("unadmitted " + connection, UnadmittedFieldReferences("20", reached));
        var planted = reached.Append(connection.Replace("_teamcenterConnection", "_planted", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { "unadmitted " + planted[^1] }, UnadmittedFieldReferences("21", planted));
    }

    // Every type of the adapter assembly that a field of one of the given facades names (generic arguments and array elements
    // included), and every type that a field of such a type names, at any depth; the facades themselves and the types nested in a
    // registered facade (the nested rule above covers those) are not entered. Each field of an entered type is inspected with the
    // facade rule and reported as "<declaring type> field <name>: <scoped type>", once per field.
    private static List<string> FieldOptionalReferences(Binaries binaries, IEnumerable<string> facades)
    {
        var roots = facades.Distinct(StringComparer.Ordinal).Select(binaries.Facade).ToArray();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var group in roots.GroupBy(root => root.Reader))
        {
            var reader = group.Key;
            var facadeTypes = group.Select(root => root.Type).ToArray();
            var skipped = new HashSet<TypeDefinitionHandle>(reader.TypeDefinitions.Where(handle => IsWithin(reader, handle, facadeTypes)));
            var visited = new HashSet<TypeDefinitionHandle>();
            var pending = new Queue<TypeDefinitionHandle>();
            void Enqueue(TypeDefinition owner)
            {
                foreach (var field in owner.GetFields().Select(reader.GetFieldDefinition))
                    foreach (var handle in field.DecodeSignature(new DefinedTypes(), null))
                        if (!skipped.Contains(handle) && visited.Add(handle)) pending.Enqueue(handle);
            }
            foreach (var facade in facadeTypes) Enqueue(facade);
            while (pending.Count > 0)
            {
                var handle = pending.Dequeue();
                var type = reader.GetTypeDefinition(handle);
                string name = new AssemblyScopedNames().GetTypeFromDefinition(reader, handle, 0);
                foreach (string line in OptionalReferences(reader, type, name).Where(line => line.StartsWith(name + " field ", StringComparison.Ordinal)))
                    found.Add(line);
                Enqueue(type);
            }
        }
        return found.ToList();
    }

    // True for a registered facade type or a type nested in one, at any depth.
    private static bool IsWithin(MetadataReader reader, TypeDefinitionHandle handle, TypeDefinition[] facades)
    {
        for (var current = handle; !current.IsNil; current = reader.GetTypeDefinition(current).GetDeclaringType())
        {
            var type = reader.GetTypeDefinition(current);
            if (facades.Any(facade => facade.Name == type.Name && facade.Namespace == type.Namespace && type.GetDeclaringType().IsNil)) return true;
        }
        return false;
    }

    // The admitted optional-product fields of the adapter types reached through registered facade fields, pinned exactly:
    // - TeamcenterAdapter (COLLABORATION_TEAMCENTER: V18-V21), held by VersionControlOperations.teamcenter and created only inside
    //   ExecuteTeamcenterCore behind the TeamcenterGateway admission: the connection info of the signed-in Teamcenter session (the
    //   type lives in Siemens.Engineering before V21 and in Siemens.Engineering.TeamcenterGateway from V21).
    private static IEnumerable<string> AdmittedFieldReferences(string release)
    {
        if (release is not ("18" or "19" or "20" or "21" or "21.1")) return Array.Empty<string>();
        return new[] { "TiaMcp.Adapters.Native.Collaboration.TeamcenterAdapter field _teamcenterConnection: "
            + (release is "21" or "21.1" ? "[Siemens.Engineering.TeamcenterGateway]" : "[Siemens.Engineering]")
            + "Siemens.Engineering.TeamcenterGateway.TcGatewayConnectionInfo" };
    }

    // The found field references beyond the admitted list are "unadmitted"; an admitted line no longer found is "missing".
    private static List<string> UnadmittedFieldReferences(string release, IEnumerable<string> found)
    {
        var admitted = AdmittedFieldReferences(release).ToHashSet(StringComparer.Ordinal);
        var lines = found.ToHashSet(StringComparer.Ordinal);
        return lines.Where(line => !admitted.Contains(line)).Select(line => "unadmitted " + line)
            .Concat(admitted.Where(line => !lines.Contains(line)).Select(line => "missing " + line)).OrderBy(line => line, StringComparer.Ordinal).ToList();
    }

    // The type definitions of the current module that one signature names, generic arguments and element types included.
    private sealed class DefinedTypes : ISignatureTypeProvider<ImmutableArray<TypeDefinitionHandle>, object?>
    {
        private static readonly ImmutableArray<TypeDefinitionHandle> None = ImmutableArray<TypeDefinitionHandle>.Empty;
        public ImmutableArray<TypeDefinitionHandle> GetArrayType(ImmutableArray<TypeDefinitionHandle> elementType, ArrayShape shape) => elementType;
        public ImmutableArray<TypeDefinitionHandle> GetByReferenceType(ImmutableArray<TypeDefinitionHandle> elementType) => elementType;
        public ImmutableArray<TypeDefinitionHandle> GetFunctionPointerType(MethodSignature<ImmutableArray<TypeDefinitionHandle>> signature) => None;
        public ImmutableArray<TypeDefinitionHandle> GetGenericInstantiation(ImmutableArray<TypeDefinitionHandle> genericType,
            ImmutableArray<ImmutableArray<TypeDefinitionHandle>> typeArguments) => genericType.AddRange(typeArguments.SelectMany(argument => argument));
        public ImmutableArray<TypeDefinitionHandle> GetGenericMethodParameter(object? genericContext, int index) => None;
        public ImmutableArray<TypeDefinitionHandle> GetGenericTypeParameter(object? genericContext, int index) => None;
        public ImmutableArray<TypeDefinitionHandle> GetModifiedType(ImmutableArray<TypeDefinitionHandle> modifier,
            ImmutableArray<TypeDefinitionHandle> unmodifiedType, bool isRequired) => unmodifiedType;
        public ImmutableArray<TypeDefinitionHandle> GetPinnedType(ImmutableArray<TypeDefinitionHandle> elementType) => elementType;
        public ImmutableArray<TypeDefinitionHandle> GetPointerType(ImmutableArray<TypeDefinitionHandle> elementType) => elementType;
        public ImmutableArray<TypeDefinitionHandle> GetPrimitiveType(PrimitiveTypeCode typeCode) => None;
        public ImmutableArray<TypeDefinitionHandle> GetSZArrayType(ImmutableArray<TypeDefinitionHandle> elementType) => elementType;
        public ImmutableArray<TypeDefinitionHandle> GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
            => ImmutableArray.Create(handle);
        public ImmutableArray<TypeDefinitionHandle> GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => None;
        public ImmutableArray<TypeDefinitionHandle> GetTypeFromSpecification(MetadataReader reader, object? genericContext,
            TypeSpecificationHandle handle, byte rawTypeKind) => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }

    // The assembly rule catches what the namespace rule misses: the V21 SiVArc and Startdrive adapters (never registered facades)
    // name Siemens.Engineering.SiVArc and Siemens.Engineering.MC.Drives types, which the optional assemblies define.
    [Theory]
    [InlineData("TiaMcp.Adapters.Native.Optional.SivarcAdapter", "Siemens.Engineering.Sivarc", "Siemens.Engineering.SiVArc.")]
    [InlineData("TiaMcp.Adapters.Native.Optional.StartdriveAdapter", "Siemens.Engineering.Startdrive", "Siemens.Engineering.MC.Drives.")]
    public void Optional_isolation_reports_optional_assembly_types_outside_the_namespace_rule(string adapter, string assembly, string ns)
    {
        using var binaries = new Binaries("21");
        var (reader, type) = binaries.Facade(adapter);
        var reported = OptionalReferences(reader, type, adapter).Where(line => line.Contains("[" + assembly + "]" + ns, StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(reported);
        Assert.Contains(reported, line => !OptionalNamespace.IsMatch(line.Replace("[" + assembly + "]", "", StringComparison.Ordinal)));
    }

    // ARCH-4D-4 (plan R3): hardware-devices (F18) and hardware-network (F20) both register the two communication-connection operations.
    // In every release both prefixes bind the same method of the same compiled class, the hardware device facade that declares it
    // since ARCH-4D-5b, and the split rows bind the class that declares each method (the F18 user-group row and the F20 network rows:
    // the hardware network facade; the F20 subnet rows, the first 16 F18 rows and the root catalog search and device creation: the
    // hardware device facade since ARCH-4D-5a; the F18 service rows, hardware-addressing F19 and hardware-aml F21: the hardware device
    // facade since ARCH-4D-5b).
    [Theory, MemberData(nameof(Releases))]
    public void Hardware_family_rows_bind_the_declaring_class_and_share_the_communication_connection_methods(string release)
    {
        using var binaries = new Binaries(release);
        const string network = "TiaMcp.Adapters.HardwareNetworkOperations", device = "TiaMcp.Adapters.HardwareDeviceOperations";
        foreach (string name in new[] { "HardwareReadCommunicationConnections", "HardwareManageCommunicationConnection" })
        {
            var devices = BoundMethod(binaries, release, "hardware-devices", name);
            var hardwareNetwork = BoundMethod(binaries, release, "hardware-network", name);
            Assert.Equal(device, devices.Type);
            Assert.Equal(devices.Type, hardwareNetwork.Type);
            Assert.Same(devices.Reader, hardwareNetwork.Reader);
            Assert.Equal(devices.Method, hardwareNetwork.Method);
        }
        Assert.Equal(network, BoundMethod(binaries, release, "hardware-devices", "HardwareManageDeviceUserGroup").Type);
        foreach (string name in new[] { "HardwareReadIoSystems", "HardwareGetProjectTopology", "ReadHardwareOwnerCandidates",
            "HardwareProbeConnectDeviceNodesToSubnet" })
            Assert.Equal(network, BoundMethod(binaries, release, "hardware-network", name).Type);
        foreach (string name in new[] { "HardwareEnsureSubnet", "HardwareAttachDeviceNodeToSubnet" })
            Assert.Equal(device, BoundMethod(binaries, release, "hardware-network", name).Type);
        foreach (string name in new[] { "HardwareCreateDevice", "HardwareLegacySearchHardwareCatalog", "HardwarePlugModule" })
            Assert.Equal(device, BoundMethod(binaries, release, "hardware-devices", name).Type);
        foreach (string name in new[] { "HardwareManageHardwareObject", "HardwareExchangeSystemDiagnosticsSettings", "HardwareReadHardwareFeatures",
            "HardwareManageDeviceServiceObjects", "HardwareManageHardwareUtilities" })
            Assert.Equal(device, BoundMethod(binaries, release, "hardware-devices", name).Type);
        foreach (string name in new[] { "ReadHardwareIoAddresses", "DescribeHardwareIoChildren", "SetHardwareIoAddress", "ReadHardwareAddressing",
            "UpdateHardwareAddress", "ReadHardwareIpAddress" })
            Assert.Equal(device, BoundMethod(binaries, release, "hardware-addressing", name).Type);
        foreach (string name in new[] { "ExportHardwareAml", "ImportHardwareAml" })
            Assert.Equal(device, BoundMethod(binaries, release, "hardware-aml", name).Type);
        foreach (string name in new[] { "SearchHardwareCatalog", "AddDeviceWithFallback" })
            Assert.Equal(device, BoundMethod(binaries, release, "", name).Type);
    }

    // The method one (prefix, name) row binds in a release, chosen as the module does (the "<name>Scoped" overload of a scoped
    // operation when it exists), with the full name of its compiled class.
    private static (MetadataReader Reader, string Type, MethodDefinitionHandle Method) BoundMethod(Binaries binaries, string release,
        string prefix, string name)
    {
        var row = Assert.Single(WorkerOperations.FacadesFor(release), row => row.Prefix == prefix && row.Names.Contains(name));
        var (reader, type) = binaries.Facade(row.Facade);
        var methods = type.GetMethods().Where(handle => reader.GetMethodDefinition(handle) is var m
            && (m.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public && (m.Attributes & MethodAttributes.Static) == 0)
            .ToArray();
        var bound = methods.Where(handle => reader.GetString(reader.GetMethodDefinition(handle).Name) == name + "Scoped").ToArray();
        if (!WorkerOperations.ScopedOperations.Contains(name) || bound.Length == 0)
            bound = methods.Where(handle => reader.GetString(reader.GetMethodDefinition(handle).Name) == name).ToArray();
        return (reader, reader.GetString(type.Namespace) + "." + reader.GetString(type.Name), Assert.Single(bound));
    }

    // ARCH-4D-3: the same rule over every nested and compiler-generated type of each registered facade (closures, iterator and
    // async state machines, the weaver's __TiaMcpNativeCall_* classes), at any depth. Only the admitted optional paths in
    // AdmittedNestedReferences may name optional product types there, and each must match its pinned class and member list exactly.
    [Theory, MemberData(nameof(Releases))]
    public void Registered_facades_nested_types_reference_only_the_admitted_optional_paths(string release)
    {
        using var binaries = new Binaries(release);
        var found = new List<string>();
        foreach (string facade in WorkerOperations.FacadesFor(release).Select(row => row.Facade).Distinct(StringComparer.Ordinal))
        {
            found.AddRange(UnadmittedNestedReferences(facade, release, NestedOptionalReferences(binaries, facade)));
        }
        Assert.True(found.Count == 0, release + " registered facades' nested types name optional product types outside the admitted paths:\n"
            + string.Join("\n", found));
    }

    // Negative case: the nested inspection reports real nested optional references, and they fail outside their admitted path. The
    // admitted Safety login path of CompileSelected is unadmitted under any other facade, and one extra nested reference beside it fails
    // too. SivarcAdapter (never a registered facade) has nested closures over SiVArc types that no admission covers.
    [Fact]
    public void Nested_isolation_reports_an_unadmitted_nested_reference()
    {
        using var binaries = new Binaries("21");
        const string organisation = "TiaMcp.Adapters.PlcOrganisationOperations";
        var admitted = NestedOptionalReferences(binaries, organisation);
        Assert.NotEmpty(admitted);
        Assert.Empty(UnadmittedNestedReferences(organisation, "21", admitted));
        var elsewhere = admitted.Select(line => line.Replace(organisation, "TiaMcp.Adapters.PlcReadOperations", StringComparison.Ordinal)).ToList();
        Assert.Equal(elsewhere.Count, UnadmittedNestedReferences("TiaMcp.Adapters.PlcReadOperations", "21", elsewhere)
            .Count(line => line.StartsWith("unadmitted ", StringComparison.Ordinal)));
        var extra = admitted.Append(admitted[0]).ToList();
        Assert.Equal(new[] { "unadmitted " + Normalise(admitted[0]) }, UnadmittedNestedReferences(organisation, "21", extra));
        Assert.NotEmpty(UnadmittedNestedReferences(organisation, "21", admitted.Skip(1).ToList()));
        const string sivarc = "TiaMcp.Adapters.Native.Optional.SivarcAdapter";
        var unadmitted = NestedOptionalReferences(binaries, sivarc);
        Assert.NotEmpty(unadmitted);
        Assert.Equal(unadmitted.Count, UnadmittedNestedReferences(sivarc, "21", unadmitted).Count);
    }

    // The nested types of one facade, recursively, each inspected with OptionalReferences and labelled "<facade>/<nested>/...". The
    // inspected nested type also carries the facade methods it serves in braces: a closure class names the methods its lambdas belong
    // to (<M>b__N), a weaver class the methods whose IL calls it (lambdas counted as their method), so an admitted path is bound
    // to the facade methods that use it.
    private static List<string> NestedOptionalReferences(Binaries binaries, string facade)
    {
        var (reader, type) = binaries.Facade(facade);
        var callers = WeaverCallers(reader, binaries.Pe(reader), type);
        var found = new List<string>();
        void Visit(TypeDefinitionHandle handle, string outer)
        {
            var nested = reader.GetTypeDefinition(handle);
            string name = outer + "/" + reader.GetString(nested.Name);
            var owners = callers.TryGetValue(handle, out var called) ? called : new SortedSet<string>(nested.GetMethods()
                .Select(m => Owner(reader.GetString(reader.GetMethodDefinition(m).Name))).OfType<string>(), StringComparer.Ordinal);
            found.AddRange(OptionalReferences(reader, nested, name + "{" + string.Join(",", owners) + "}"));
            foreach (var child in nested.GetNestedTypes()) Visit(child, name);
        }
        foreach (var handle in type.GetNestedTypes()) Visit(handle, facade);
        return found;
    }

    // "<M>b__N" and "<M>d__N" belong to M; other names have no owner.
    private static string? Owner(string name) => Regex.Match(name, @"^<([^>]+)>[bd]__") is { Success: true } match ? match.Groups[1].Value : null;

    // Weaver classes (__TiaMcpNativeCall_*) nested anywhere in the facade -> the owning facade methods whose IL calls their Call_*
    // method (call opcode 0x28 with a MethodDef token).
    private static Dictionary<TypeDefinitionHandle, SortedSet<string>> WeaverCallers(MetadataReader reader, PEReader pe, TypeDefinition type)
    {
        var result = new Dictionary<TypeDefinitionHandle, SortedSet<string>>();
        void Scan(TypeDefinition owner)
        {
            foreach (var handle in owner.GetMethods())
            {
                var method = reader.GetMethodDefinition(handle);
                if (method.RelativeVirtualAddress == 0) continue;
                string caller = reader.GetString(method.Name);
                caller = Owner(caller) ?? caller;
                var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
                for (int i = 0; i + 4 < il.Length; i++)
                {
                    if (il[i] != 0x28 || il[i + 4] != 0x06) continue;
                    int row = BitConverter.ToInt32(il, i + 1) & 0xFFFFFF;
                    if (row == 0 || row > reader.MethodDefinitions.Count) continue;
                    var target = reader.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(row)).GetDeclaringType();
                    if (!reader.GetString(reader.GetTypeDefinition(target).Name).StartsWith("__TiaMcpNativeCall_", StringComparison.Ordinal)) continue;
                    if (!result.TryGetValue(target, out var set)) result[target] = set = new SortedSet<string>(StringComparer.Ordinal);
                    set.Add(caller);
                }
            }
            foreach (var nested in owner.GetNestedTypes()) Scan(reader.GetTypeDefinition(nested));
        }
        Scan(type);
        return result;
    }

    // Compiler ordinals and weaver hashes differ per release build and per edit of unrelated members, so the admitted lists compare
    // after these are normalised; everything else (facade, nested class, member kind and name, referenced type) is compared exactly.
    private static string Normalise(string line)
    {
        line = Regex.Replace(line, @"<>c__DisplayClass\d+_\d+", "<>c__DisplayClass#");
        line = Regex.Replace(line, @">(b|d)__\d+(_\d+)?\b", ">$1__#");
        line = Regex.Replace(line, @"<>9__\d+_\d+", "<>9__#");
        return Regex.Replace(line, @"\b(__TiaMcpNativeCall_|Call_)[0-9a-f]{20}\b", "$1#");
    }

    // The admitted nested optional references of one facade in one release, as an exact multiset of normalised lines; a reference
    // beyond it is "unadmitted", an admitted line no longer present is "missing" (the pinned path changed).
    private static List<string> UnadmittedNestedReferences(string facade, string release, IEnumerable<string> found)
    {
        var remaining = AdmittedNestedReferences(facade, release).GroupBy(line => line, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var report = new List<string>();
        foreach (string line in found.Select(Normalise))
        {
            if (remaining.TryGetValue(line, out int count) && count > 0) remaining[line] = count - 1;
            else report.Add("unadmitted " + line);
        }
        report.AddRange(remaining.Where(pair => pair.Value > 0).SelectMany(pair => Enumerable.Repeat("missing " + pair.Key, pair.Value)));
        return report;
    }

    // The admitted nested optional references, pinned exactly (normalised as above):
    // - PlcOrganisationOperations, CompileSelected's Safety login path (password compile, PLC_SAFETY: V17-V21; the Safety types live in
    //   Siemens.Engineering before V21 and in Siemens.Engineering.Safety from V21): the closure field admin, three weaver calls inside
    //   the closure (login state readback, logoff, login) and four weaver calls in the method (GetService, logged-on state, two logoffs).
    //   EngineDomainSplitSources pins the method text word for word.
    // - AdapterRoot, the V21 ReadProbeSivarc crash-probe binding (diagnostics row, OPTIONAL_V20_PLUS; V20 resolves SiVArc
    //   through the core assembly): seventeen weaver calls in the engine's shared closure class.
    private static IEnumerable<string> AdmittedNestedReferences(string facade, string release)
    {
        if (facade == "TiaMcp.Adapters.PlcOrganisationOperations" && release is "17" or "18" or "19" or "20" or "21" or "21.1")
        {
            string safety = (release is "21" or "21.1" ? "[Siemens.Engineering.Safety]" : "[Siemens.Engineering]")
                + "Siemens.Engineering.Safety.SafetyAdministration";
            const string closure = "TiaMcp.Adapters.PlcOrganisationOperations/<>c__DisplayClass#";
            return new[] { closure + "{CompileSelected} field admin: " + safety }
                .Concat(Enumerable.Repeat(closure + "/__TiaMcpNativeCall_#{CompileSelected} method Call_#: " + safety, 3))
                .Concat(Enumerable.Repeat("TiaMcp.Adapters.PlcOrganisationOperations/__TiaMcpNativeCall_#{CompileSelected} method Call_#: " + safety, 4));
        }
        if (facade == "TiaMcp.Adapters.AdapterRoot" && release is "21" or "21.1")
        {
            const string probe = "TiaMcp.Adapters.AdapterRoot/<>c/__TiaMcpNativeCall_#{ReadProbeSivarc} method Call_#: "
                + "[Siemens.Engineering.Sivarc]Siemens.Engineering.SiVArc.";
            return new[] { ("SivarcDataProvider", 3), ("TagDefinition", 3), ("TagDefinitionComposition", 4), ("TextDefinition", 3),
                ("TextDefinitionComposition", 4) }.SelectMany(entry => Enumerable.Repeat(probe + entry.Item1, entry.Item2));
        }
        return Array.Empty<string>();
    }

    // Base type, fields (static included) and method signatures (property accessors included) of one type. A member is reported
    // when its type name matches the namespace rule or names a type that an optional product assembly defines (union of both).
    private static List<string> OptionalReferences(MetadataReader reader, TypeDefinition type, string label)
    {
        var names = new FamilyReplyApiMetadataChecks.TypeNames();
        var scoped = new AssemblyScopedNames();
        var found = new List<string>();
        void Inspect(string member, string typeName, string scopedName)
        {
            bool optionalAssembly = Regex.Matches(scopedName, @"\[([^\]]+)\]").Any(match => OptionalAssemblies.Contains(match.Groups[1].Value));
            if (OptionalNamespace.IsMatch(typeName) || optionalAssembly) found.Add(label + " " + member + ": " + scopedName);
        }
        if (!type.BaseType.IsNil) Inspect("base type", Name(reader, type.BaseType, names), Name(reader, type.BaseType, scoped));
        foreach (var field in type.GetFields().Select(reader.GetFieldDefinition))
            Inspect("field " + reader.GetString(field.Name), field.DecodeSignature(names, null), field.DecodeSignature(scoped, null));
        foreach (var method in type.GetMethods().Select(reader.GetMethodDefinition))
        {
            var signature = method.DecodeSignature(names, null);
            var scopedSignature = method.DecodeSignature(scoped, null);
            var parts = signature.ParameterTypes.Prepend(signature.ReturnType).ToArray();
            var scopedParts = scopedSignature.ParameterTypes.Prepend(scopedSignature.ReturnType).ToArray();
            for (int i = 0; i < parts.Length; i++) Inspect("method " + reader.GetString(method.Name), parts[i], scopedParts[i]);
        }
        return found;
    }

    // Type names with the defining assembly of every referenced type in front ("[assembly]namespace.name"), for the assembly rule.
    private sealed class AssemblyScopedNames : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature)
            => "<function pointer " + string.Join(",", signature.ParameterTypes.Prepend(signature.ReturnType)) + ">";
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments)
            => genericType + "<" + string.Join(",", typeArguments) + ">";
        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode;
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeDefinition(handle);
            var declaring = type.GetDeclaringType();
            return declaring.IsNil ? reader.GetString(type.Namespace) + "." + reader.GetString(type.Name)
                : GetTypeFromDefinition(reader, declaring, rawTypeKind) + "+" + reader.GetString(type.Name);
        }
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeReference(handle);
            if (type.ResolutionScope.Kind == HandleKind.TypeReference)
                return GetTypeFromReference(reader, (TypeReferenceHandle)type.ResolutionScope, rawTypeKind) + "+" + reader.GetString(type.Name);
            string scope = type.ResolutionScope.Kind == HandleKind.AssemblyReference
                ? "[" + reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) + "]" : "";
            return scope + reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
        }
        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
            => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }

    [Theory, MemberData(nameof(Releases))]
    public void HostObserve_reflection_probe_finds_ExecuteOnline_on_its_registered_facade(string release)
    {
        using var binaries = new Binaries(release);
        var (reader, type) = binaries.Facade(WorkerOperations.FacadeOf("plc-online", "ExecuteOnline"));
        Assert.Contains(type.GetMethods().Select(reader.GetMethodDefinition), method => reader.GetString(method.Name) == "ExecuteOnline"
            && (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public);
    }

    private static string Root => TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);

    private static string Name(MetadataReader reader, EntityHandle handle, ISignatureTypeProvider<string, object?> types) => handle.Kind switch
    {
        HandleKind.TypeDefinition => types.GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
        HandleKind.TypeReference => types.GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
        _ => types.GetTypeFromSpecification(reader, null, (TypeSpecificationHandle)handle, 0)
    };

    private static string Default(MetadataReader reader, Parameter parameter)
    {
        if ((parameter.Attributes & ParameterAttributes.HasDefault) == 0)
            return (parameter.Attributes & ParameterAttributes.Optional) != 0 ? " = <optional>" : "";
        var constant = reader.GetConstant(parameter.GetDefaultValue());
        var value = reader.GetBlobReader(constant.Value).ReadConstant(constant.TypeCode);
        return " = " + (value is null ? "null" : value is string text ? JsonSerializer.Serialize(text)
            : value is bool flag ? (flag ? "true" : "false") : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
    }

    // The adapter, the worker executable and the PLCSIM Advanced module of one release; a facade type lives in exactly one of them.
    private sealed class Binaries : IDisposable
    {
        private readonly List<(PEReader Pe, MetadataReader Reader)> files = new();

        internal Binaries(string release)
        {
            string folder = Path.Combine(Root, TiaMcp.Tests.Shared.TestPaths.ReleaseOutput("TiaMcp.PlcWorker", release, "Release"));
            foreach (string file in new[] { "TiaMcp.Adapter." + release + ".dll", "TiaMcp.PlcWorker." + release + ".exe", "TiaMcp.PlcSimAdvanced.dll" })
            {
                string path = Path.Combine(folder, file);
                Assert.True(File.Exists(path), "Build the PlcWorker projects first: " + path);
                var pe = new PEReader(File.ReadAllBytes(path).ToImmutableArray());
                files.Add((pe, pe.GetMetadataReader()));
            }
        }

        internal PEReader Pe(MetadataReader reader) => files.Single(file => file.Reader == reader).Pe;

        internal (MetadataReader Reader, TypeDefinition Type) Facade(string fullName)
        {
            var matches = files.SelectMany(file => file.Reader.TypeDefinitions.Select(file.Reader.GetTypeDefinition)
                .Where(t => t.GetDeclaringType().IsNil && file.Reader.GetString(t.Namespace) + "." + file.Reader.GetString(t.Name) == fullName)
                .Select(t => (file.Reader, t))).ToArray();
            Assert.True(matches.Length == 1, "Expected one compiled facade type " + fullName + ", found " + matches.Length);
            return matches[0];
        }

        public void Dispose()
        {
            foreach (var file in files) file.Pe.Dispose();
        }
    }
}
