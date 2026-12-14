using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Reflection.Emit;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;
using TiaMcp.Adapters.Reflection;
using Xunit;

namespace TiaMcp.Offline.Tests;

public sealed class UnifiedObjectServicesAdapterTests
{
    public enum Confirmation { None, Signature }

    // Use a versioned stand-in for the public SDK type; no Siemens code is loaded.
    public class TagFields
    {
        public int ConfirmationReads, ConfirmationWrites, SymbolReads, SymbolWrites, ColorReads;
        private string symbol = "InputTag";
        private Confirmation confirmation = Confirmation.Signature;
        public Confirmation ConfirmationType
        {
            get { ConfirmationReads++; return confirmation; }
            set { ConfirmationWrites++; confirmation = value; }
        }
        public string PlcTag { get { SymbolReads++; return symbol; } set { SymbolWrites++; symbol = value; } }
        public Color BackColor { get { ColorReads++; return Color.FromArgb(255, 1, 2, 3); } }
        public Color this[int index] => Color.White;
    }

    private static TagFields SdkTag(int major, string typeName = "Siemens.Engineering.HmiUnified.HmiTags.HmiTag", string? subtype = null)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("Siemens.Engineering.WinCCUnified") { Version = new Version(major, 0, 0, 0) }, AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("StandIns");
        var type = module.DefineType(typeName, TypeAttributes.Public, typeof(TagFields)).CreateType()!;
        if (subtype != null) type = module.DefineType(subtype, TypeAttributes.Public, type).CreateType()!;
        return (TagFields)Activator.CreateInstance(type)!;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("DerivedTag")]
    public void V21_tag_reports_quarantined_confirmation_without_invoking_its_getter(string? subtype)
    {
        var tag = SdkTag(21, subtype: subtype);
        var row = HmiScalar.Read(tag);
        Assert.Equal(0, tag.ConfirmationReads);
        var values = Assert.IsType<HmiObject>(row["values"]);
        Assert.Equal("InputTag", values["PlcTag"]);
        Assert.False(values.ContainsKey("ConfirmationType"));
        var skip = Assert.IsType<HmiObject>(Assert.Single(Assert.IsType<HmiArray>(row["failures"])));
        Assert.Equal("ConfirmationType", skip["property"]);
        Assert.Contains("quarantined", Assert.IsType<string>(skip["error"]));
        Assert.Equal(false, row["dataComplete"]);
        Assert.Equal(false, row["fullObjectComplete"]);
    }

    [Fact]
    public void Other_types_and_earlier_SDKs_keep_reading_their_confirmation_property()
    {
        foreach (var tag in new[] { SdkTag(21, "OtherTag"), SdkTag(20) })
        {
            var row = HmiScalar.Read(tag);
            Assert.Equal(1, tag.ConfirmationReads);
            Assert.Equal("Signature", Assert.IsType<HmiObject>(row["values"])["ConfirmationType"]);
            Assert.Equal(true, row["dataComplete"]);
        }
    }

    [Fact]
    public void Object_property_page_reads_each_available_value_once_and_preserves_schema_and_coverage()
    {
        const string path = """[{"property":"Tags"}]""";
        var previous = UnifiedRequestValues.Inputs;
        UnifiedRequestValues.Inputs = new Dictionary<string, object?> { [path] = new HmiArray(new HmiObject { ["property"] = "Tags" }) };
        try
        {
            var tag = SdkTag(21);
            var session = new Session(root: new { Tags = new[] { tag } });
            var page = new UnifiedObjectServicesAdapter(session).ReadUnifiedObjectProperties("HMI", path).Meta;
            Assert.Equal(0, tag.ConfirmationReads);
            Assert.Equal(1, tag.SymbolReads);
            Assert.Equal(1, tag.ColorReads);
            var row = Assert.IsType<HmiObject>(Assert.Single(Assert.IsType<HmiArray>(page["records"])));
            var values = Assert.IsType<HmiObject>(row["values"]);
            Assert.Equal("InputTag", values["PlcTag"]);
            Assert.Equal("#FF010203", values["BackColor"]);
            Assert.False(values.ContainsKey("ConfirmationType"));
            Assert.False(values.ContainsKey("Item"));
            Assert.Single(Assert.IsType<HmiArray>(row["failures"]));
            Assert.Contains(Assert.IsType<HmiArray>(row["propertySchema"]), p => p is HmiObject field && Equals(field["name"], "PlcTag"));
            Assert.Equal(false, page["dataComplete"]);
            Assert.Equal(false, page["fullObjectComplete"]);
        }
        finally { UnifiedRequestValues.Inputs = previous; }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("DerivedTag")]
    public void PropertyPathReader_stops_at_the_quarantined_segment_of_the_actual_target(string? subtype)
    {
        var tag = SdkTag(21, subtype: subtype);
        var result = PropertyPathReader.Read(new { Tag = tag }, "Tag.ConfirmationType");
        Assert.Equal(0, tag.ConfirmationReads);
        Assert.False(result.Success);
        Assert.Equal("ReadFailed", result.Status);
        Assert.Equal("ConfirmationType", result.Segment);
        Assert.Equal(tag.GetType().FullName, result.ResolvedType);
        Assert.Null(result.Value);
        Assert.Contains("quarantined", result.Error);
        Assert.Equal("InputTag", PropertyPathReader.Read(tag, "PlcTag").Value);
        Assert.Equal(1, tag.SymbolReads);
    }

    [Fact]
    public void PropertyPathReader_preserves_ordinary_and_pre_V21_confirmation_reads()
    {
        foreach (var tag in new[] { new TagFields(), SdkTag(20) })
        {
            var result = PropertyPathReader.Read(new { Tag = tag }, "Tag.ConfirmationType");
            Assert.True(result.Success);
            Assert.Equal(Confirmation.Signature, result.Value);
            Assert.Equal(1, tag.ConfirmationReads);
        }
    }

    [Fact]
    public void Collection_lookup_skips_null_items_and_key_values_without_changing_exact_match_counts()
    {
        const string path = """[{"property":"Parts","name":"Ready","key":"PropertyName"}]""";
        var previous = UnifiedRequestValues.Inputs;
        UnifiedRequestValues.Inputs = new Dictionary<string, object?> {
            [path] = new HmiArray(new HmiObject { ["property"] = "Parts", ["name"] = "Ready", ["key"] = "PropertyName" }) };
        try
        {
            var empty = new { PropertyName = (string?)null };
            var match = new { PropertyName = "READY" };
            object Resolve(params object?[] items) => UnifiedObjectAddress.Resolve(new { Parts = items }, path);
            Assert.Same(match, Resolve(null, empty, match));
            Assert.Equal("NotFound", Assert.Throws<PlcSoftwareException>(() => Resolve(null, empty)).Code);
            Assert.Equal("Ambiguous", Assert.Throws<PlcSoftwareException>(() => Resolve(match, empty, match)).Code);
        }
        finally { UnifiedRequestValues.Inputs = previous; }
    }

    [Fact]
    public void Collection_lookup_does_not_expand_the_allowed_key_list()
    {
        const string path = """[{"property":"Tags","name":"Signature","key":"ConfirmationType"}]""";
        var previous = UnifiedRequestValues.Inputs;
        UnifiedRequestValues.Inputs = new Dictionary<string, object?> {
            [path] = new HmiArray(new HmiObject { ["property"] = "Tags", ["name"] = "Signature", ["key"] = "ConfirmationType" }) };
        try
        {
            var tag = SdkTag(21);
            var error = Assert.Throws<ArgumentException>(() => UnifiedObjectAddress.Resolve(new { Tags = new[] { tag } }, path));
            Assert.Contains("Name or PropertyName", error.Message);
            Assert.Equal(0, tag.ConfirmationReads);
        }
        finally { UnifiedRequestValues.Inputs = previous; }
    }

    [Fact]
    public void Explicit_property_path_refuses_quarantined_getter_before_resolution()
    {
        const string path = """[{"property":"ConfirmationType"}]""";
        var previous = UnifiedRequestValues.Inputs;
        UnifiedRequestValues.Inputs = new Dictionary<string, object?> { [path] = new HmiArray(new HmiObject { ["property"] = "ConfirmationType" }) };
        try
        {
            var tag = SdkTag(21);
            var error = Assert.Throws<NotSupportedException>(() => UnifiedObjectAddress.Resolve(tag, path));
            Assert.Contains("quarantined", error.Message);
            Assert.Equal(0, tag.ConfirmationReads);
        }
        finally { UnifiedRequestValues.Inputs = previous; }
    }

    // Each write entry point that can reach a V21 Unified tag: the generic object tool (nested edits), the scalar
    // request helper used by tag, logging and plant tools, and the exchange scalar writer.
    private static string Write(string route, TagFields tag, HmiObject changes)
    {
        const string path = """[{"property":"Tag"}]""";
        const string properties = "{\"changes\":true}";
        var previous = UnifiedRequestValues.Inputs;
        UnifiedRequestValues.Inputs = new Dictionary<string, object?> {
            [path] = new HmiArray(new HmiObject { ["property"] = "Tag" }), [properties] = changes };
        try
        {
            var meta = new HmiObject();
            switch (route)
            {
                case "object":
                    var result = new UnifiedObjectServicesAdapter(new Session(new PlantViews(), new { Tag = tag }))
                        .UpdateUnifiedObjectProperties("HMI", path, properties, dryRun: false);
                    return result.Meta.TryGetValue("nativeExceptionType", out var type) ? type + ": " + result.Meta["nativeMessage"] : "written";
                case "scalar":
                    TiaMcp.Adapters.Native.Engineering.EngineeringWriteJournal.Run(meta, () => {
                        UnifiedRequestScalar.Apply(tag, UnifiedRequestScalar.Prepare(tag.GetType(), changes), meta); return "";
                    });
                    return "written";
                default:
                    TiaMcp.Adapters.Native.Engineering.EngineeringWriteJournal.Run(meta, () => {
                        var values = new Dictionary<string, object?>();
                        foreach (var change in changes)
                            values[change.Key] = change.Key == "ConfirmationType" ? Confirmation.None : change.Value;
                        HmiExchangePolicy.WriteScalars(tag, values, () => { });
                        return "";
                    });
                    return "written";
            }
        }
        finally { UnifiedRequestValues.Inputs = previous; }
    }

    [Theory]
    [InlineData("object", null)]
    [InlineData("object", "DerivedTag")]
    [InlineData("scalar", null)]
    [InlineData("scalar", "DerivedTag")]
    [InlineData("exchange", null)]
    [InlineData("exchange", "DerivedTag")]
    public void V21_tag_write_naming_confirmation_is_refused_before_any_getter_or_setter(string route, string? subtype)
    {
        var tag = SdkTag(21, subtype: subtype);
        var changes = new HmiObject { ["PlcTag"] = "OtherTag", ["ConfirmationType"] = "None" };
        string outcome;
        try { outcome = Write(route, tag, changes); }
        catch (NotSupportedException error)
        {
            Assert.Equal("NotSupportedOnVersion", StepFailureStatus.Of(error));
            outcome = error.GetType().FullName + ": " + error.Message;
        }
        Assert.StartsWith(typeof(NotSupportedException).FullName + ": ", outcome);
        Assert.Contains("quarantined", outcome);
        Assert.Equal(0, tag.ConfirmationReads);
        Assert.Equal(0, tag.ConfirmationWrites);
        Assert.Equal(0, tag.SymbolReads);
        Assert.Equal(0, tag.SymbolWrites);
    }

    [Theory]
    [InlineData("object")]
    [InlineData("scalar")]
    [InlineData("exchange")]
    public void V21_tag_write_of_another_property_never_touches_confirmation(string route)
    {
        var tag = SdkTag(21);
        Assert.Equal("written", Write(route, tag, new HmiObject { ["PlcTag"] = "OtherTag" }));
        Assert.Equal(1, tag.SymbolWrites);
        Assert.True(tag.SymbolReads >= 2, "journal capture and readback read the written property");
        Assert.Equal(0, tag.ConfirmationReads);
        Assert.Equal(0, tag.ConfirmationWrites);
    }

    [Theory]
    [InlineData("object")]
    [InlineData("scalar")]
    [InlineData("exchange")]
    public void Earlier_SDK_tag_keeps_writing_its_confirmation_property(string route)
    {
        var tag = SdkTag(20);
        Assert.Equal("written", Write(route, tag, new HmiObject { ["ConfirmationType"] = "None" }));
        Assert.Equal(1, tag.ConfirmationWrites);
        Assert.True(tag.ConfirmationReads >= 2, "journal capture and readback read the written property");
        Assert.Equal(Confirmation.None, tag.ConfirmationType);
    }

    [Fact]
    public void Named_lookup_on_a_keyless_part_reports_target_scope()
    {
        const string path = """[{"property":"Parts","name":"Ready"}]""";
        var previous = UnifiedRequestValues.Inputs;
        UnifiedRequestValues.Inputs = new Dictionary<string, object?> {
            [path] = new HmiArray(new HmiObject { ["property"] = "Parts", ["name"] = "Ready" }) };
        try
        {
            var root = new { Parts = new[] { new { Enabled = true } } };
            var error = Assert.Throws<NotSupportedException>(() => UnifiedObjectAddress.Resolve(root, path));
            Assert.Equal("target", error.Data["unsupportedBy"]);
        }
        finally { UnifiedRequestValues.Inputs = previous; }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void Native_generic_runtime_writes_refuse_before_target_resolution_or_edit_access(bool multilingual, bool nested, bool dryRun)
    {
        string path = nested ? "[{\"property\":\"RuntimeSettings\"},{\"property\":\"OpcUaServerRuntimeSettings\"}]"
            : "[{\"property\":\"RuntimeSettings\"}]";
        var steps = new HmiArray(new HmiObject { ["property"] = "RuntimeSettings" });
        if (nested) steps.Add(new HmiObject { ["property"] = "OpcUaServerRuntimeSettings" });
        var previous = UnifiedRequestValues.Inputs;
        UnifiedRequestValues.Inputs = new Dictionary<string, object?> { [path] = steps };
        try
        {
            var session = new Session();
            var adapter = new UnifiedObjectServicesAdapter(session);
            var error = Assert.Throws<NotSupportedException>(() => {
                if (multilingual) adapter.UpdateUnifiedMultilingualProperty("HMI", path, "Text", "en-US", "value", dryRun);
                else adapter.UpdateUnifiedObjectProperties("HMI", path, "{}", dryRun);
            });
            Assert.Contains("Use SetUnifiedRuntimeSettings", error.Message);
            Assert.Equal(0, session.Resolves);
            Assert.Equal(0, session.EditAccess);
        }
        finally { UnifiedRequestValues.Inputs = previous; }
    }

    [Fact]
    public void Refused_native_plant_creation_verifies_the_exact_node_is_absent()
    {
        var views = new PlantViews();
        var session = new Session(views);
        var result = new UnifiedObjectServicesAdapter(session).ManageUnifiedPlantNode("/View_A", "create", dryRun: false);
        Assert.Equal(1, views.Attempts);
        Assert.Empty(views);
        Assert.Equal(false, result.Meta["mayHaveChanged"]);
        Assert.Equal("restored", result.Meta["rollbackOutcome"]);
        Assert.Equal("Plant view creation refused.", result.Meta["nativeMessage"]);
    }

    private sealed class PlantViews : List<object>
    {
        internal int Attempts;
        public object Create(string name) { Attempts++; throw new InvalidOperationException("Plant view creation refused."); }
    }

    private sealed class Access : IDisposable { public void Dispose() { } }
    private sealed class Session(PlantViews? views = null, object? root = null) : IUnifiedSession
    {
        internal int Resolves, EditAccess;
        public object? CurrentProject => null;
        public object? HmiReadFault => null;
        public MigrationPages MigrationPages => throw new InvalidOperationException();
        public object ExactUnifiedRoot(string path) { Resolves++; return root ?? throw new InvalidOperationException("Unexpected native target resolution."); }
        public object ExactPlantViews() => views ?? throw new InvalidOperationException();
        public object ResolveHmiSoftwareOrThrow(string path) => ExactUnifiedRoot(path);
        public string UnifiedCollection(string category) => throw new InvalidOperationException();
        public IDisposable AcquireHmiEditAccess()
        {
            EditAccess++;
            return views != null ? new Access() : throw new InvalidOperationException("Unexpected edit access.");
        }
        public void RecordHmiReadFault(HmiObject meta) => throw new InvalidOperationException();
        public HmiMessage RunHmiStepTool(string tool, Func<HmiObject, string> action, bool requiresProject = true)
        {
            var meta = new HmiObject();
            var message = views == null ? action(meta) : TiaMcp.Adapters.Native.Engineering.EngineeringWriteJournal.RunReported(meta, () => action(meta),
                error => error.Message);
            return new HmiMessage { Message = message, Meta = meta };
        }
    }
}
