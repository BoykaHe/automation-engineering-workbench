using TiaMcp.Tests.Shared;
using System.Reflection;
using System.Reflection.Emit;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Libraries;
using TiaMcp.Adapters.Reflection;
using Xunit;
using TiaMcp.Shared;

namespace TiaMcp.Adapters.Contracts.Tests
{
    public sealed class OfficialApiAuditTests
    {
        [Theory]
        [InlineData("None", "None", false, true)]
        [InlineData("None", "Override", false, false)]
        [InlineData("None", "None", true, false)]
        [InlineData("None", "Override", true, false)]
        [InlineData("SkipInactiveCultures", "None", false, false)]
        [InlineData("ActivateInactiveCultures", "None", false, false)]
        public void Library_document_count_proof_excludes_overrides_and_target_instances(string importOptions, string createOptions, bool environment,
            bool expected)
            => Assert.Equal(expected, LibraryPolicy.CanUseDocumentImportCountProof(importOptions, createOptions, environment));

        private static OpennessReflection Reflection(object target)
            => new(new ReflectionSession((_, _, _, _) => target, () => null, "21"));
        private static HardwareScalar Text(string value) => new() { Kind = "string", Text = value };

        public class AttributeCalls
        {
            internal readonly List<string> Calls = new();
            internal bool RefuseWrite;
            private object? value = "old";
            public object GetAttribute(string name)
            {
                Calls.Add("get/" + name);
                return value!;
            }
            public void SetAttribute(string name, object? next)
            {
                Calls.Add("set/" + name);
                if (RefuseWrite) throw new InvalidOperationException("Native write refused.");
                value = next;
            }
            public object[] GetAttributeInfos()
            {
                Calls.Add("infos");
                return [new { Name = "Author", AccessMode = "ReadWrite" }, new { Name = "ConfirmationType", AccessMode = "ReadWrite" }];
            }
        }

        public class EngineeringTag : AttributeCalls, global::Siemens.Engineering.IEngineeringObject { }

        private static AttributeCalls SdkAttributes(int major, bool engineering = true, bool derived = false,
            string typeName = "Siemens.Engineering.HmiUnified.HmiTags.HmiTag")
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("Siemens.Engineering.WinCCUnified") { Version = new Version(major, 0, 0, 0) }, AssemblyBuilderAccess.Run);
            var module = assembly.DefineDynamicModule("Attributes");
            var type = module.DefineType(typeName, TypeAttributes.Public, engineering ? typeof(EngineeringTag) : typeof(AttributeCalls)).CreateType()!;
            if (derived) type = module.DefineType("DerivedTag", TypeAttributes.Public, type).CreateType()!;
            return (AttributeCalls)Activator.CreateInstance(type)!;
        }

        [Theory]
        [InlineData("getattribute", false)]
        [InlineData("GetAttribute", true)]
        [InlineData("SETATTRIBUTE", false)]
        [InlineData("SetAttribute", true)]
        public void Hmi_reflection_rejects_quarantined_attribute_before_binding_reads_or_invocation(string method, bool engineering)
        {
            var tag = SdkAttributes(21, engineering, derived: true);
            bool write = method.Equals("SetAttribute", StringComparison.OrdinalIgnoreCase);
            HardwareScalar[] args = write ? [Text("ConfirmationType"), Text("new")] : [Text("ConfirmationType")];
            var result = Reflection(tag).InvokeObject("HmiTag", "Tag", method, args, allowWrite: write);
            Assert.Equal(write && engineering ? new[] { "infos" } : Array.Empty<string>(), tag.Calls);
            Assert.Equal(false, result.Meta["success"]);
            Assert.Equal(false, result.Meta["invocationAttempted"]);
            Assert.Equal(false, result.Meta["mayHaveChanged"]);
            Assert.Equal("INVALID_ARGUMENT", result.Meta["v4Rejection"]);
            Assert.Contains("quarantined", result.Message);
        }

        [Fact]
        public void Hmi_reflection_uses_the_existing_policy_for_other_quarantined_attributes()
        {
            var control = SdkAttributes(21, typeName: "Siemens.Engineering.HmiUnified.UI.Controls.HmiSystemDiagnosisControl");
            var result = Reflection(control).InvokeObject("Control", "Overview", "GetAttribute", [Text("ScriptDiagnosisOverviewText")]);
            Assert.Empty(control.Calls);
            Assert.Equal(false, result.Meta["invocationAttempted"]);
            Assert.Contains("quarantined", result.Message);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Hmi_reflection_never_uses_partial_original_or_fresh_fingerprints_as_proof(bool quarantineOriginal)
        {
            var initial = SdkAttributes(quarantineOriginal ? 21 : 20);
            var fresh = SdkAttributes(quarantineOriginal ? 20 : 21);
            initial.RefuseWrite = true;
            var session = new ReflectionSession((_, _, _, _) => initial, () => null, "21", (_, _, _, _) => fresh);
            var result = new OpennessReflection(session).InvokeObject("HmiTag", "Tag", "SetAttribute",
                [Text("Author"), Text("new")], allowWrite: true);
            Assert.Equal(quarantineOriginal ? new[] { "infos", "get/Author", "set/Author" }
                : new[] { "infos", "get/Author", "get/ConfirmationType", "set/Author" }, initial.Calls);
            Assert.Equal(quarantineOriginal ? Array.Empty<string>() : new[] { "infos", "get/Author" }, fresh.Calls);
            Assert.Equal(false, result.Meta["success"]);
            Assert.Equal(true, result.Meta["invocationAttempted"]);
            Assert.Equal(true, result.Meta["mayHaveChanged"]);
            Assert.Equal(true, result.Meta["writeOutcomeUnknown"]);
            Assert.False(MutationEvidence.ProvesNoMutation(result.Meta));
        }

        [Fact]
        public void Hmi_reflection_keeps_other_types_versions_and_allowed_attributes_readable_and_writable()
        {
            foreach (var (target, name) in new[] { (new AttributeCalls(), "ConfirmationType"), (SdkAttributes(20), "ConfirmationType"),
                (SdkAttributes(21), "Author") })
            {
                var api = Reflection(target);
                Assert.Equal("old", api.InvokeObject("HmiTag", "Tag", "getattribute", [Text(name)]).Value);
                var write = api.InvokeObject("HmiTag", "Tag", "setattribute", [Text(name), Text("new")], allowWrite: true);
                Assert.Equal(true, write.Meta["success"]);
                Assert.Equal("new", api.InvokeObject("HmiTag", "Tag", "GetAttribute", [Text(name)]).Value);
                Assert.Single(target.Calls, call => call == "set/" + name);
                if (name == "Author") Assert.DoesNotContain("get/ConfirmationType", target.Calls);
            }
        }

        [Fact]
        public void Overloads_bind_by_convertibility_and_skip_open_generics()
        {
            var target = new Overloads();
            var api = Reflection(target);
            var result = api.InvokeObject("project", "", "Select", new[] { Text("true") }, allowWrite: true);
            Assert.Equal("bool", result.Value);
            Assert.Equal(true, result.Meta["invocationAttempted"]);
            Assert.Equal(1, target.Calls);
            result = api.InvokeObject("project", "", "OnlyGeneric", new[] { Text("value") }, allowWrite: true);
            Assert.Equal(false, result.Meta["success"]);
            Assert.False(result.Meta.TryGetValue("invocationAttempted", out var attempted) && Equals(true, attempted));
            Assert.Equal(1, target.Calls);
        }

        [Theory]
        [InlineData("Ambiguous", "42")]
        [InlineData("Select", "unconvertible")]
        [InlineData("NeedsObject", "not-an-object")]
        public void Ambiguous_and_unconvertible_methods_do_not_attempt_invocation(string method, string value)
        {
            var target = new Overloads();
            var result = Reflection(target).InvokeObject("project", "", method, new[] { Text(value) }, allowWrite: true);
            Assert.Equal(false, result.Meta["success"]);
            Assert.False(result.Meta.TryGetValue("invocationAttempted", out var attempted) && Equals(true, attempted));
            Assert.Equal(0, target.Calls);
        }

        [Fact]
        public void Null_cannot_bind_nonnullable_value_parameters()
        {
            var target = new Overloads();
            var result = Reflection(target).InvokeObject("project", "", "Select", new[] { new HardwareScalar { Kind = "null" } }, allowWrite: true);
            Assert.Equal(false, result.Meta["success"]);
            Assert.Equal(0, target.Calls);
        }

        [Fact]
        public void An_exception_inside_the_bound_method_records_a_real_attempt()
        {
            var target = new Overloads();
            var result = Reflection(target).InvokeObject("project", "", "Fail", allowWrite: true);
            Assert.Equal(false, result.Meta["success"]);
            Assert.Equal(true, result.Meta["invocationAttempted"]);
            Assert.Equal("native-sentinel", result.Message);
            Assert.Equal(1, target.Calls);
        }

        [Theory]
        [InlineData("Siemens.Engineering.Safety.SafetyAdministration", "SetSafetyOfflineProgramPassword", "ManagePlcSafety")]
        [InlineData("Siemens.Engineering.Safety.RuntimeGroup", "SetAttribute", "ManagePlcSafety")]
        [InlineData("Siemens.Engineering.Safety.GlobalSettings", "SafetyModificationsPossible", "ManageSafetyGlobalSettings")]
        [InlineData("Siemens.Engineering.SafetyValidation.TraceConfiguration", "set_IsTraced", "ManageSafetyFunction")]
        [InlineData("Siemens.Engineering.HW.Features.PlcAccessLevelProvider", "SetPassword", "ManagePlcProtection")]
        [InlineData("Siemens.Engineering.HW.Features.PlcMasterSecretConfigurator", "ProtectAllConfiguration", "ManagePlcProtection")]
        [InlineData("Siemens.Engineering.Umac.UmacConfigurator", "Activate", "ManageProjectUserManagement")]
        [InlineData("Siemens.Engineering.SW.Blocks.PlcBlockProtectionProvider", "Protect", "ManagePlcBlockProtection")]
        [InlineData("Siemens.Engineering.HmiUnified.Library.ScriptModuleType", "SetAttribute", "ManageLibraryType")]
        [InlineData("Siemens.Engineering.Library.Types.LibraryTypeVersion", "Release", "ManageLibraryTypeVersion")]
        public void Guarded_write_surfaces_point_to_the_dedicated_tool(string type, string method, string tool)
        {
            Assert.Contains(tool, OpennessReflectionPolicy.GuardedWriteRefusal(type, method, 1));
            Assert.Null(OpennessReflectionPolicy.GuardedWriteRefusal(type, "GetAttribute", 1));
        }

        [Fact]
        public void InvokeService_refuses_a_guarded_service_without_entering_its_method()
        {
            var type = ServiceTypes.Safety;
            var target = Activator.CreateInstance(type)!;
            var api = Reflection(new ServiceOwner(target));
            var result = api.InvokeService("deviceitem", "CPU", type.FullName!, "SetSafetyOfflineProgramPassword", new[] { Text("secret") }, allowWrite: true);
            Assert.Equal(false, result.Meta["success"]);
            Assert.Contains("ManagePlcSafety", result.Message);
            Assert.Contains("ManagePlcSafety", (string)result.Meta["policyRefusal"]!);
            Assert.Equal(0, type.GetField("Calls")!.GetValue(target));
            Assert.False(result.Meta.TryGetValue("invocationAttempted", out var attempted) && Equals(true, attempted));
            result = Reflection(target).InvokeObject("deviceitem", "CPU", "SetSafetyOfflineProgramPassword", new[] { Text("secret") }, allowWrite: true);
            Assert.Equal(false, result.Meta["success"]);
            Assert.Equal(0, type.GetField("Calls")!.GetValue(target));
        }

        [Fact]
        public void Service_resolution_rejects_ambiguous_suffixes_and_ignores_foreign_assemblies()
        {
            var session = new ReflectionSession((_, _, _, _) => null, () => null, "21");
            Assert.NotNull(ServiceTypes.First);
            Assert.Throws<PlcSoftwareException>(() => session.FindTypeBySuffix("P881fUniqueProvider"));
            Assert.Equal(ServiceTypes.First, session.FindTypeBySuffix(ServiceTypes.First.FullName!));
            Assert.Null(session.FindTypeBySuffix(nameof(ForeignOnlyService)));
        }

        [Fact]
        public void Classic_tag_tables_are_found_through_nested_folders_and_tags_stay_reachable()
        {
            var tag = new Named("Start");
            var table = new Table { Name = "Nested", Tags = new[] { tag } };
            var hmi = new global::Siemens.Engineering.Hmi.HmiTarget { TagFolder = new Folder {
                Folders = new[] { new Folder { Folders = new[] { new Folder { TagTables = new[] { table } } } } } } };
            var found = ReflectionScreenTraversal.FindTagTable(hmi, "Nested");
            Assert.Same(table, found);
            Assert.Same(tag, ((Table)found!).Tags.Single());
            Assert.Null(ReflectionScreenTraversal.FindTagTable(hmi, "missing"));
            Assert.Throws<NotSupportedException>(() => ReflectionScreenTraversal.RequireScreenItemsApi(hmi));
            Assert.Same(table, ReflectionScreenTraversal.FindTagTable(new { TagTables = new[] { table } }, "Nested"));
        }

        [Fact]
        public void Existing_screen_item_name_never_becomes_master_copy_import_evidence()
        {
            var result = LibraryPolicy.RefuseScreenItemMasterCopyImport("library.al21", "ExistingButton", "HMI", "Main", "ExistingButton");
            Assert.Equal(false, result.Ok);
            Assert.Contains("no Openness API for screen-item instantiation from a master copy", result.Error);
            Assert.Empty(result.Attempts!);
            Assert.Empty(result.ReadbackItems!);
            var reply = new LibraryReply { Import = result };
            Assert.False(reply.MayHaveChanged);
            Assert.False(reply.OutcomeUnknown);
        }

        [Fact]
        public void Master_copy_screen_entry_has_no_heuristic_invocation_or_existing_item_write_path()
        {
            var root = TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);
            var source = SourceFamily.Read(Path.Combine(root, "src/Openness/Adapters/Native/Libraries/LibraryService.cs"));
            foreach (var forbidden in new[] { "TryImportMasterCopyIntoScreen", "TryImportMasterCopyViaExtensionMethods",
                "IsMasterCopyImportMethodName", "TryBuildMasterCopyImportArgs", "ResolveImportedReadbackName", "LibraryTrySetProperty" })
                Assert.DoesNotContain(forbidden, source);
        }

        [Fact]
        public void Guarded_reflection_reads_preserve_the_existing_read_surfaces()
        {
            Assert.Null(OpennessReflectionPolicy.GuardedWriteRefusal("Siemens.Engineering.SafetyValidation.TestValidity", "CheckValidity", 0));
            Assert.Null(OpennessReflectionPolicy.GuardedWriteRefusal("Siemens.Engineering.SafetyValidation.TestValidity", "checkvalidity", 0));
            Assert.Null(OpennessReflectionPolicy.GuardedWriteRefusal("Siemens.Engineering.Safety.SafetyAdministration", "tostring", 0));
            Assert.Null(OpennessReflectionPolicy.GuardedWriteRefusal("Siemens.Engineering.Safety.GlobalSettings", "safetymodificationspossible", 0));
            Assert.Null(OpennessReflectionPolicy.GuardedWriteRefusal("Siemens.Engineering.Safety.GlobalSettings", "SafetyModificationsPossible", 0));
            Assert.Contains("GetProjectProtection", OpennessReflectionPolicy.GuardedWriteRefusal("Siemens.Engineering.Project", "ProtectProject", 2));
        }

        [Fact]
        public void Project_library_update_rejects_unapplied_modes()
        {
            Assert.Throws<NotSupportedException>(() => LibraryPolicy.ValidateProjectUpdateModes(true, "NoDefaultVersionChange", "RetainStructure"));
            Assert.Throws<NotSupportedException>(() => LibraryPolicy.ValidateProjectUpdateModes(true, "SetOnlyHigherUpdatedVersionAsDefault", "UpdateStructure"));
            LibraryPolicy.ValidateProjectUpdateModes(true, "SetOnlyHigherUpdatedVersionAsDefault", "RetainStructure");
            LibraryPolicy.ValidateProjectUpdateModes(false, "NoDefaultVersionChange", "UpdateStructure");
        }

        [Theory]
        [InlineData(1, true)] [InlineData(30, true)] [InlineData(31, false)] [InlineData(256, false)]
        public void Safety_new_password_has_the_documented_length_limit(int length, bool allowed)
        {
            if (allowed) Assert.True(SafetyPolicy.ValidateRequest("setPassword", "", new string('x', length), true, false));
            else Assert.Throws<ArgumentException>(() => SafetyPolicy.ValidateRequest("setPassword", "", new string('x', length), true, false));
        }

        [Fact]
        public void Safety_password_administration_requires_offline_and_confirmation()
        {
            foreach (var action in new[] { "setPassword", "revokePassword" })
            {
                Assert.True(SafetyPolicy.RequiresOffline(action));
                Assert.Throws<ArgumentException>(() => SafetyPolicy.ValidateRequest(action, "", "secret", false, false));
                Assert.Throws<ArgumentException>(() => SafetyPolicy.ValidateRequest(action, "", "", true, false));
            }
            Assert.False(SafetyPolicy.RequiresOffline("login"));
        }

        [Theory]
        [InlineData(200, 300, "ToDB,FromDB")]
        [InlineData(20, 50, "FromDB,ToDB")]
        [InlineData(100, 180, "ToDB,FromDB")]
        public void Range_setter_order_remains_valid_at_every_intermediate_step(int from, int to, string expected)
        {
            var range = new Dictionary<string, int> { ["FromDB"] = 100, ["ToDB"] = 150 };
            var requested = new Dictionary<string, int> { ["FromDB"] = from, ["ToDB"] = to };
            var order = SafetyPolicy.OrderBlockNumberChanges(requested, key => range[key]);
            Assert.Equal(expected, string.Join(",", order));
            foreach (var key in order)
            {
                range[key] = requested[key];
                Assert.True(range["FromDB"] <= range["ToDB"]);
            }
        }

        [Fact]
        public void All_ranges_are_validated_before_any_setter_and_single_bounds_use_current_partner()
        {
            var current = new Dictionary<string, int> { ["FromDB"] = 100, ["ToDB"] = 150, ["FromFC"] = 100, ["ToFC"] = 150 };
            Assert.Throws<ArgumentException>(() => SafetyPolicy.OrderBlockNumberChanges(new Dictionary<string, int> {
                ["FromDB"] = 200, ["ToDB"] = 300, ["FromFC"] = 160 }, key => current[key]));
            Assert.Throws<ArgumentException>(() => SafetyPolicy.OrderBlockNumberChanges(new Dictionary<string, int> { ["ToDB"] = 99 }, key => current[key]));
            Assert.Equal(new[] { "ToDB" }, SafetyPolicy.OrderBlockNumberChanges(new Dictionary<string, int> { ["ToDB"] = 300 }, key => current[key]));
            Assert.Equal(100, current["FromDB"]);
        }

        [Theory]
        [InlineData("16")] [InlineData("17")] [InlineData("18")] [InlineData("19")] [InlineData("20")] [InlineData("21")]
        public void Dcb_import_is_admitted_on_every_documented_release(string release)
        {
            Assert.True(ReleaseToolFamilies.Available(release, "ManageDcbLibraries"));
            Assert.Null(OptionalEngineeringCapabilities.Unsupported(release, new OptionalEngineeringRequest { Operation = "ManageDcbLibraries", Action = "import" }));
            if (release is "16" or "17") Assert.NotNull(OptionalEngineeringCapabilities.Unsupported(release, new OptionalEngineeringRequest { Operation = "ManageDcbLibraries", Action = "read" }));
        }

        public sealed class Overloads
        {
            public int Calls;
            public string Select(int value) { Calls++; return "int"; }
            public string Select(bool value) { Calls++; return "bool"; }
            public string Select<T>(string value) { Calls++; return "generic"; }
            public void OnlyGeneric<T>(string value) { Calls++; }
            public void Ambiguous(int value) { Calls++; }
            public void Ambiguous(long value) { Calls++; }
            public void NeedsObject(Overloads value) { Calls++; }
            public void Fail() { Calls++; throw new InvalidOperationException("native-sentinel"); }
        }
        public sealed class ForeignOnlyService { }
        public sealed record Named(string Name);
        public sealed class Table { public string Name { get; set; } = ""; public Named[] Tags { get; set; } = Array.Empty<Named>(); }
        public sealed class Folder
        {
            public string Name { get; set; } = "";
            public Table[] TagTables { get; set; } = Array.Empty<Table>();
            public Folder[] Folders { get; set; } = Array.Empty<Folder>();
        }
        public sealed class ServiceOwner(object service) { public T? GetService<T>() where T : class => service as T; }

        private static class ServiceTypes
        {
            private static readonly ModuleBuilder Module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Siemens.Engineering.P881fFixtures"), AssemblyBuilderAccess.Run).DefineDynamicModule("fixtures");
            internal static readonly Type First = Define("Siemens.Engineering.First.P881fUniqueProvider");
            private static readonly Type Second = Define("Siemens.Engineering.Second.P881fUniqueProvider");
            internal static readonly Type Safety = Define("Siemens.Engineering.Safety.SafetyAdministration");
            private static Type Define(string name)
            {
                var type = Module.DefineType(name, TypeAttributes.Public);
                type.DefineDefaultConstructor(MethodAttributes.Public);
                var calls = type.DefineField("Calls", typeof(int), FieldAttributes.Public);
                var method = type.DefineMethod("SetSafetyOfflineProgramPassword", MethodAttributes.Public, typeof(void), new[] { typeof(string) });
                var il = method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, calls); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stfld, calls); il.Emit(OpCodes.Ret);
                return type.CreateType()!;
            }
        }
    }
}

namespace Siemens.Engineering.Hmi
{
    public sealed partial class HmiTarget
    {
        public TiaMcp.Adapters.Contracts.Tests.OfficialApiAuditTests.Folder TagFolder { get; set; } = new();
    }
}
