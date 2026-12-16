extern alias plcpathfixture;
using PathEngine = plcpathfixture::TiaMcp.Adapters.AdapterRoot;
using Block = plcpathfixture::Siemens.Engineering.SW.Blocks.PlcBlock;
using Group = plcpathfixture::Siemens.Engineering.SW.Blocks.PlcBlockUserGroup;
using TagTable = plcpathfixture::Siemens.Engineering.SW.Tags.PlcTagTable;
using ServiceProvider = plcpathfixture::Siemens.Engineering.CrossReference.ServiceProvider;
using PlcType = plcpathfixture::Siemens.Engineering.SW.Types.PlcType;
using TiaMcp.Adapters.Contracts;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

public sealed class PlcArtifactRefusalTests
{
    [Theory, InlineData(true), InlineData(false)]
    public void Block_logic_export_names_the_folder_that_TIA_cannot_write(bool writable)
    {
        var engine = new PathEngine("21");
        var root = engine.Plc.BlockGroup;
        root.Blocks.Add(new Block { Name = "Main", Parent = root, IsConsistent = true });
        string folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"))).FullName;
        // The stand-in writes, then TIA's localized refusal follows without a distinguishing type or HRESULT.
        root.AfterBlockExport = _ => throw new InvalidOperationException("Localized export refusal.");
        if (!writable) plcpathfixture::TiaMcp.Core.Protocol.Locations.DataLocations.Protected.Value = folder;
        try
        {
            var error = Assert.ThrowsAny<Exception>(() => engine.DescribePlcBlockLogic("Main", folder));
            if (writable) Assert.Equal("ExportFailed", Assert.IsType<PlcSoftwareException>(error).Code);
            else
            {
                var refusal = Assert.IsType<AdapterPreconditionException>(error);
                Assert.Equal(AdapterPreconditionException.FolderNotWritableCondition, refusal.Condition);
                Assert.Contains(folder, refusal.Message);
                Assert.Contains("not Program Files", refusal.Message);
                root.AfterBlockExport = _ => throw new ObjectDisposedException("portal");
                Assert.IsType<PlcSoftwareException>(Assert.ThrowsAny<Exception>(() => engine.DescribePlcBlockLogic("Main", folder)));
            }
        }
        finally { plcpathfixture::TiaMcp.Core.Protocol.Locations.DataLocations.Protected.Value = null; Directory.Delete(folder, true); }
    }

    [Fact]
    public void Directory_block_import_uses_the_selected_canonical_path()
    {
        var engine = new PathEngine("19");
        string directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "Main.xml"), "<Document><Engineering version='V19'/><SW.Blocks.FC ID='0'>" +
                "<AttributeList><Name>Main</Name></AttributeList></SW.Blocks.FC></Document>");
            var result = engine.Artifacts.ImportBlocksFromDirectory("PLC", "", directory);
            Assert.Empty(result.Failed!);
            Assert.Equal("Main", Assert.Single(result.Imported!));
            // The fixture counts selection, reverse lookup and the container's resolution.
            const int previousResolutions = 3;
            Assert.Equal((1, 0, previousResolutions - 1), (engine.SelectPlcCalls, engine.PlcSoftwarePathCalls,
                engine.SelectPlcCalls + engine.ResolvePlcCalls + engine.PlcSoftwarePathCalls));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Directory_block_import_reports_an_unknown_plc_before_reading_the_directory()
    {
        var engine = new PathEngine("19");
        var error = Assert.Throws<AdapterPreconditionException>(() =>
            engine.Artifacts.ImportBlocksFromDirectory("missing", "", AppContext.BaseDirectory));
        Assert.Equal("not-found", error.Condition);
        Assert.Equal("softwarePath", error.ParamName);
        Assert.StartsWith("PLC software not found at 'missing'. Use the exact address from GetProjectTree.", error.Message);
        Assert.Equal((1, 0, 0), (engine.SelectPlcCalls, engine.PlcSoftwarePathCalls, engine.ResolvePlcCalls));
    }

    [Fact]
    public void Directory_block_import_reports_the_selected_canonical_path_for_an_alias()
    {
        var engine = new PathEngine("19");
        var error = Assert.Throws<AdapterPreconditionException>(() =>
            engine.Artifacts.ImportBlocksFromDirectory("devices/PLC_1/PLC", "", AppContext.BaseDirectory));
        Assert.Equal("softwarePath", error.ParamName);
        Assert.Contains("Expected: PLC", error.Message);
        Assert.Equal((1, 0, 0), (engine.SelectPlcCalls, engine.PlcSoftwarePathCalls, engine.ResolvePlcCalls));
    }

    [Theory]
    [InlineData("unchanged", false)]
    [InlineData("changed", true)]
    [InlineData("unreadable", true)]
    [InlineData("multiple", true)]
    [InlineData("ambiguous-name", true)]
    [InlineData("padded-name", true)]
    [InlineData("different-case", true)]
    [InlineData("overwrite", true)]
    [InlineData("timeout", true)]
    public void Directory_tag_table_worker_preserves_unproven_imports(string fault, bool uncertain)
    {
        var engine = new PathEngine("19");
        var adapter = engine.Artifacts;
        var tables = engine.Plc.TagTableGroup.TagTables;
        int calls = 0;
        tables.OnImport = table => {
            calls++;
            if (fault == "changed") tables.Add(table);
            if (fault == "different-case") { table.Name = table.Name.ToUpperInvariant(); tables.Add(table); }
            if (fault == "unreadable") tables.OnFind = _ => throw new IOException("Group unavailable");
            if (fault == "timeout") throw new TimeoutException();
            throw new InvalidOperationException("Import refused");
        };
        string Table(string name) => $"<SW.Tags.PlcTagTable ID='0'><AttributeList><Name>{name}</Name>" +
            (fault == "ambiguous-name" ? "<Name>Other</Name>" : "") + "</AttributeList></SW.Tags.PlcTagTable>";
        var file = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".xml");
        string tableName = fault == "padded-name" ? " Signals " : "Signals";
        File.WriteAllText(file, "<Document><Engineering version='V19'/>" + Table(tableName)
            + (fault == "multiple" ? Table("Other") : "") + "</Document>");
        try
        {
            Assert.Throws<PlcSoftwareException>(() => adapter.ImportPlcTagTable("PLC", "", file, fault == "overwrite"));
            Assert.Equal(1, calls);
            Assert.Equal(uncertain, adapter.MutationStarted);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_import_can_open_the_original_BOM_file_exclusively(bool replaceDeclaration)
    {
        var engine = new PathEngine("19");
        var adapter = engine.Artifacts;
        string file = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".xml");
        const string xml = "<Document><Engineering version='V19'/><SW.Tags.PlcTagTable ID='0'>" +
            "<AttributeList><Name>Signals</Name></AttributeList></SW.Tags.PlcTagTable></Document>";
        File.WriteAllText(file, xml, new System.Text.UTF8Encoding(true));
        bool opened = false;
        engine.Plc.TagTableGroup.TagTables.OnImport = _ => {
            using var stream = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            opened = true;
            if (replaceDeclaration)
            {
                using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(true));
                writer.Write(xml.Replace("Signals", "Changed"));
            }
            throw new InvalidOperationException("Native import refused.");
        };
        try
        {
            Assert.Throws<PlcSoftwareException>(() => adapter.ImportPlcTagTable("PLC", "", file, false));
            Assert.True(opened);
            Assert.Equal(replaceDeclaration, adapter.MutationStarted);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Same_table_and_type_can_survive_an_interrupted_delete_with_changed_members()
    {
        var engine = new PathEngine("19");
        var table = new plcpathfixture::Siemens.Engineering.SW.Tags.PlcTagTable { Name = "Signals" };
        engine.Plc.TagTableGroup.TagTables.Add(table);
        table.UserConstants.Add(new { Name = "Count", DataTypeName = "Int", Value = "4" });
        table.OnDelete = () => { table.UserConstants.Clear(); throw new InvalidOperationException("Delete interrupted"); };
        var tableAdapter = engine.Artifacts;
        Assert.NotNull(Record.Exception(() => tableAdapter.DeletePlcTagTable("PLC", "Signals", false)));
        Assert.True(tableAdapter.MutationStarted);
        Assert.Same(table, Assert.Single(engine.Plc.TagTableGroup.TagTables));
        Assert.Empty(table.UserConstants);

        var type = new PlcType { Name = "Motor", Declaration = "STRUCT Speed : Int; END_STRUCT" };
        engine.Plc.TypeGroup.Types.Add(type);
        type.OnDelete = () => { type.Declaration = "STRUCT END_STRUCT"; throw new InvalidOperationException("Delete interrupted"); };
        var typeAdapter = engine.Artifacts;
        Assert.Throws<InvalidOperationException>(() => typeAdapter.DeletePlcType("PLC", "Motor", false));
        Assert.True(typeAdapter.MutationStarted);
        Assert.Same(type, Assert.Single(engine.Plc.TypeGroup.Types));
        Assert.Equal("STRUCT END_STRUCT", type.Declaration);
    }

    [Theory]
    [InlineData("Name", "name")]
    [InlineData("IsDefault", "isDefault")]
    [InlineData("Tags", "tags")]
    [InlineData("UserConstants", "userConstants")]
    [InlineData("SystemConstants", "systemConstants")]
    public void Tag_table_preview_reports_the_unread_field_and_qualifies_its_counts(string property, string field)
    {
        var engine = new PathEngine("19");
        var table = new TagTable { Name = "Signals" };
        engine.Plc.TagTableGroup.TagTables.Add(table);
        var reads = new List<string>();
        table.OnRead = member => {
            reads.Add(member);
            // The first Name read resolves the table. Fail only while building the preview.
            if (reads.Count > 1 && member == property) throw new IOException();
        };

        var result = engine.Artifacts.DeletePlcTagTable("PLC", "Signals", true);

        Assert.Equal(new[] { "Name", "Name", "IsDefault", "Tags", "UserConstants", "SystemConstants" }, reads);
        Assert.Equal(false, result["dataComplete"]);
        Assert.Equal(field, Assert.Single(Assert.IsType<List<string>>(result["unavailableFields"])));
        var warnings = Assert.IsType<List<object?>>(result["warnings"]).OfType<string>();
        Assert.Contains(field, Assert.Single(warnings, warning => warning.StartsWith("Some fields could not be read", StringComparison.Ordinal)));
        if (property is "Tags" or "UserConstants" or "SystemConstants")
            Assert.Contains(field, Assert.Single(warnings, warning => warning.Contains("lower bounds")));
        else
            Assert.DoesNotContain(warnings, warning => warning.Contains("lower bounds"));
    }

    [Fact]
    public void Unreadable_is_default_keeps_the_exact_tag_and_constant_counts()
    {
        var engine = new PathEngine("19");
        var table = new TagTable { Name = "Signals" };
        table.Tags.Add(new ServiceProvider());
        table.UserConstants.Add(new { Name = "Limit" });
        table.OnRead = member => { if (member == "IsDefault") throw new IOException(); };
        engine.Plc.TagTableGroup.TagTables.Add(table);

        var result = engine.Artifacts.DeletePlcTagTable("PLC", "Signals", true);

        Assert.Equal("isDefault", Assert.Single(Assert.IsType<List<string>>(result["unavailableFields"])));
        Assert.Equal(1, result["tagCount"]);
        Assert.Equal(1, result["userConstantCount"]);
        var warnings = Assert.IsType<List<object?>>(result["warnings"]).OfType<string>();
        Assert.Contains("Some fields could not be read (isDefault).", warnings);
        Assert.DoesNotContain(warnings, warning => warning.Contains("lower bounds"));
    }

    [Fact]
    public void Tag_table_preview_omits_unsupported_properties_without_marking_the_data_incomplete()
    {
        var engine = new PathEngine("19");
        var table = new TagTable { Name = "Signals", OnRead = property => {
            if (property != "Name") throw new global::Siemens.Engineering.EngineeringNotSupportedException(property);
        } };
        engine.Plc.TagTableGroup.TagTables.Add(table);

        var result = engine.Artifacts.DeletePlcTagTable("PLC", "Signals", true);

        Assert.False(result.ContainsKey("dataComplete"));
        Assert.False(result.ContainsKey("unavailableFields"));
        Assert.DoesNotContain(Assert.IsType<List<object?>>(result["warnings"]).OfType<string>(), warning => warning.Contains("lower bounds"));
    }

    private sealed class UnreadableTag : ServiceProvider
    {
        public string Name => throw new IOException();
        public string DataTypeName => throw new IOException();
        public string LogicalAddress => throw new IOException();
    }

    [Fact]
    public void Tag_table_preview_aggregates_unread_tag_fields_and_keeps_the_observed_tag_count()
    {
        var engine = new PathEngine("19");
        var table = new TagTable { Name = "Signals" };
        table.Tags.AddRange([new UnreadableTag(), new UnreadableTag()]);
        engine.Plc.TagTableGroup.TagTables.Add(table);

        var result = engine.Artifacts.DeletePlcTagTable("PLC", "Signals", true);

        Assert.Equal(2, result["tagCount"]);
        Assert.Equal(false, result["dataComplete"]);
        Assert.Equal(new[] { "tags[].name", "tags[].dataType", "tags[].address" }, Assert.IsType<List<string>>(result["unavailableFields"]));
        var warnings = Assert.IsType<List<object?>>(result["warnings"]).OfType<string>();
        Assert.Contains("Some fields could not be read (tags[].name, tags[].dataType, tags[].address).", warnings);
        Assert.DoesNotContain(warnings, warning => warning.Contains("lower bounds"));
    }

    private class UnreadableCount
    {
        public int Count => throw new IOException();
    }

    private sealed class AmbiguousCount : UnreadableCount
    {
        public new long Count => throw new InvalidOperationException("An ambiguous lookup must not invoke a getter.");
    }

    [Fact]
    public void Ambiguous_count_property_lookup_stays_silent()
    {
        Assert.Throws<System.Reflection.AmbiguousMatchException>(() => typeof(AmbiguousCount).GetProperty("Count"));
        var result = PreviewUserConstants(new AmbiguousCount());

        Assert.Equal(0, result["userConstantCount"]);
        Assert.False(result.ContainsKey("dataComplete"));
        Assert.False(result.ContainsKey("unavailableFields"));
    }

    private sealed class EnumerableConstants(bool enumerationFails) : UnreadableCount, System.Collections.IEnumerable
    {
        public System.Collections.IEnumerator GetEnumerator()
        {
            if (enumerationFails) throw new IOException("Enumeration failed.");
            yield return "Constant";
        }
    }

    private static Dictionary<string, object?> PreviewUserConstants(object constants)
    {
        var table = new { Name = "Signals", UserConstants = constants };
        var engine = new PathEngine("19") { TagGroupReader = () => new { TagTables = new[] { table } } };
        return engine.Artifacts.DeletePlcTagTable("PLC", "Signals", true);
    }

    [Fact]
    public void Unreadable_count_uses_enumeration_before_reporting_a_fallback_default()
    {
        var counted = PreviewUserConstants(new EnumerableConstants(false));
        Assert.Equal(1, counted["userConstantCount"]);
        Assert.False(counted.ContainsKey("dataComplete"));
        Assert.False(counted.ContainsKey("unavailableFields"));

        var unavailable = PreviewUserConstants(new UnreadableCount());
        Assert.Equal(0, unavailable["userConstantCount"]);
        Assert.Equal(false, unavailable["dataComplete"]);
        Assert.Equal("userConstants", Assert.Single(Assert.IsType<List<string>>(unavailable["unavailableFields"])));

        Assert.Throws<IOException>(() => PreviewUserConstants(new EnumerableConstants(true)));
    }

    [Fact]
    public void Failed_delete_can_leave_the_same_block_with_changed_contents()
    {
        var engine = new PathEngine("19");
        var group = new Group { Name = "G", Parent = engine.Plc.BlockGroup };
        engine.Plc.BlockGroup.Groups.Add(group);
        var block = new Block { Name = "Main", Parent = group };
        group.Blocks.Add(block);
        group.OnCall = call => {
            if (call != "delete Main") return;
            block.IsConsistent = false;
            throw new InvalidOperationException("Native deletion interrupted.");
        };
        var adapter = engine.Artifacts;
        Assert.Throws<InvalidOperationException>(() => adapter.DeletePlcBlock("PLC", "G/Main", false));
        Assert.True(adapter.MutationStarted);
        Assert.Same(block, Assert.Single(group.Blocks));
        Assert.False(block.IsConsistent);
    }
}

// The worker's artifact actions (PlcOrganisationAdapter.DispatchArtifactImport, called by PlcOrganisationOperations) on the PlcPath
// fixture: BuildAndImportPlcArtifact needs the target half of its preview hash to replace an existing object; other callers do not.
public sealed class ArtifactPlanDispatchTests : IDisposable
{
    private const string Build = "BuildAndImportPlcArtifact";
    private readonly string root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "artifact-plan-" + Guid.NewGuid().ToString("N")))
        .FullName;
    private readonly PathEngine engine = new("19");
    private int imports;

    public ArtifactPlanDispatchTests()
    {
        engine.Plc.BlockGroup.OnCall = call => { if (call.StartsWith("import", StringComparison.OrdinalIgnoreCase)) imports++; };
        engine.Plc.TagTableGroup.TagTables.OnImport = _ => imports++;
    }

    public void Dispose() => Directory.Delete(root, true);

    private string File(string kind)
    {
        string element = kind switch { "block" => "SW.Blocks.FC", "type" => "SW.Types.PlcStruct", _ => "SW.Tags.PlcTagTable" };
        string path = Path.Combine(root, kind + ".xml");
        System.IO.File.WriteAllText(path, "<Document><Engineering version='V19'/><" + element + " ID='0'><AttributeList><Name>Existing</Name>" +
            "</AttributeList></" + element + "></Document>");
        return path;
    }

    private void Exists(string kind, string name = "Existing")
    {
        if (kind == "block") engine.Plc.BlockGroup.Blocks.Add(new Block { Name = name, Parent = engine.Plc.BlockGroup });
        else if (kind == "type") engine.Plc.TypeGroup.Types.Add(new PlcType { Name = name });
        else engine.Plc.TagTableGroup.TagTables.Add(new TagTable { Name = name });
    }

    private void Rename(string kind, string name)
    {
        if (kind == "block") engine.Plc.BlockGroup.Blocks.Single().Name = name;
        else if (kind == "type") engine.Plc.TypeGroup.Types.Single().Name = name;
        else engine.Plc.TagTableGroup.TagTables.Single().Name = name;
    }

    private int Count(string kind) => kind == "type" ? engine.Plc.TypeGroup.Types.Count : imports;

    private PlcSoftwareReply Dispatch(string operation, string action, bool dryRun, string expectedPlanHash = "", bool overwrite = true)
    {
        var reply = new PlcSoftwareReply();
        var request = new PlcSoftwareRequest { Operation = operation, Action = action, SoftwarePath = "PLC", GroupPath = "", Name = "Existing",
            FilePath = action.StartsWith("import", StringComparison.Ordinal) ? File(action switch { "importBlock" => "block", "importType" => "type",
                _ => "tagtable" }) : "", Overwrite = overwrite, DryRun = dryRun, ExpectedPlanHash = expectedPlanHash };
        Assert.True(engine.Artifacts.DispatchArtifactImport(request, dryRun, reply));
        return reply;
    }

    private static string Import(string kind) => kind switch { "block" => "importBlock", "type" => "importType", _ => "importTagTable" };
    private static string Read(string kind) => kind switch { "block" => "readBlockTarget", "type" => "readTypeTarget", _ => "readTagTableTarget" };

    [Theory, InlineData("block"), InlineData("type"), InlineData("tagtable")]
    public void Replacing_an_existing_object_needs_the_preview_target_half(string kind)
    {
        Exists(kind);
        int before = Count(kind);
        var refusal = Assert.Throws<AdapterPreconditionException>(() => Dispatch(Build, Import(kind), false));
        Assert.True(refusal.IsArgument);
        Assert.Equal("expectedPlanHash", refusal.ParamName);
        Assert.Equal(before, Count(kind));

        var preview = Dispatch(Build, Read(kind), true);
        var states = Assert.IsType<TargetState[]>(preview.Data!["TargetState"]);
        Assert.Equal("Existing", Assert.Single(states).Name);
        string hash = new string('a', 32) + (string)preview.Data["StateDigest"]!;
        Assert.True(Dispatch(Build, Import(kind), false, hash).Found);
        Assert.NotEqual(before, Count(kind));
    }

    [Theory, InlineData("block"), InlineData("type"), InlineData("tagtable")]
    public void An_object_that_appeared_after_the_preview_is_stale(string kind)
    {
        string hash = new string('a', 32) + (string)Dispatch(Build, Read(kind), true).Data!["StateDigest"]!;
        Exists(kind);
        int before = Count(kind);
        var stale = Assert.Throws<AdapterPreconditionException>(() => Dispatch(Build, Import(kind), false, hash));
        Assert.Equal("target-changed", stale.Condition);
        Assert.Equal(before, Count(kind));
    }

    [Theory, InlineData("block"), InlineData("type"), InlineData("tagtable")]
    public void Other_artifact_callers_import_without_a_plan(string kind)
    {
        Exists(kind);
        int before = Count(kind);
        var refusal = Assert.Throws<AdapterPreconditionException>(() => Dispatch("RepairAndReimportPlcBlock", Import(kind), false));
        Assert.Equal("expectedPlanHash", refusal.ParamName);
        Assert.Equal(before, Count(kind));
        // A planless Seed read-target preview is never dispatched, for every artifact kind.
        var other = new PlcSoftwareReply();
        Assert.False(engine.Artifacts.DispatchArtifactImport(new PlcSoftwareRequest { Operation = "SeedProjectFromReference",
            Action = Read(kind), DryRun = true }, true, other));
        if (kind != "type")
        {
            Assert.Equal("expectedPlanHash",
                Assert.Throws<AdapterPreconditionException>(() => Dispatch("SeedProjectFromReference", Import(kind), false)).ParamName);
            Assert.Equal(before, Count(kind));
            return;
        }
        Assert.True(Dispatch("SeedProjectFromReference", Import(kind), false).Found);
        Assert.NotEqual(before, Count(kind));
    }

    [Theory, InlineData("block"), InlineData("type"), InlineData("tagtable")]
    public void A_case_variant_target_needs_the_preview_target_half(string kind)
    {
        Exists(kind, "EXISTING");
        int before = Count(kind);
        var refusal = Assert.Throws<AdapterPreconditionException>(() => Dispatch(Build, Import(kind), false));
        Assert.True(refusal.IsArgument);
        Assert.Equal("expectedPlanHash", refusal.ParamName);
        Assert.Equal(before, Count(kind));

        var preview = Dispatch(Build, Read(kind), true);
        var states = Assert.IsType<TargetState[]>(preview.Data!["TargetState"]);
        Assert.Equal("EXISTING", Assert.Single(states).Name);
        string hash = new string('a', 32) + (string)preview.Data["StateDigest"]!;
        Assert.True(Dispatch(Build, Import(kind), false, hash).Found);
        Assert.NotEqual(before, Count(kind));
    }

    [Theory, InlineData("block"), InlineData("type"), InlineData("tagtable")]
    public void A_case_variant_target_changed_after_the_preview_is_stale(string kind)
    {
        Exists(kind, "EXISTING");
        string hash = new string('a', 32) + (string)Dispatch(Build, Read(kind), true).Data!["StateDigest"]!;
        Rename(kind, "existinG");
        int before = Count(kind);
        var stale = Assert.Throws<AdapterPreconditionException>(() => Dispatch(Build, Import(kind), false, hash));
        Assert.Equal("target-changed", stale.Condition);
        Assert.Equal(before, Count(kind));
    }

    [Theory]
    [InlineData("RepairAndReimportPlcBlock", "block")]
    [InlineData("RepairAndReimportPlcBlock", "type")]
    [InlineData("RepairAndReimportPlcBlock", "tagtable")]
    [InlineData("ImportPlcTagTablesFromDirectory", "block")]
    [InlineData("ImportPlcTagTablesFromDirectory", "type")]
    [InlineData("ImportPlcTagTablesFromDirectory", "tagtable")]
    public void An_overwrite_without_a_plan_is_refused_before_the_import(string operation, string kind)
    {
        int before = Count(kind);
        var refusal = Assert.Throws<AdapterPreconditionException>(() => Dispatch(operation, Import(kind), false));
        Assert.True(refusal.IsArgument);
        Assert.Equal("expectedPlanHash", refusal.ParamName);
        Assert.Equal(before, Count(kind));
    }

    [Theory, InlineData("block"), InlineData("tagtable")]
    public void Seed_overwrite_of_a_block_or_tag_table_without_a_plan_is_refused(string kind)
    {
        Exists(kind);
        int before = Count(kind);
        var refusal = Assert.Throws<AdapterPreconditionException>(() => Dispatch("SeedProjectFromReference", Import(kind), false));
        Assert.True(refusal.IsArgument);
        Assert.Equal("expectedPlanHash", refusal.ParamName);
        Assert.Equal(before, Count(kind));
    }

    [Fact]
    public void Seed_overwrites_a_type_without_a_plan()
    {
        Exists("type");
        Assert.True(Dispatch("SeedProjectFromReference", "importType", false).Found);
        Assert.Equal(2, Count("type"));
    }

    [Theory]
    [InlineData(Build, "block")]
    [InlineData(Build, "type")]
    [InlineData(Build, "tagtable")]
    [InlineData("RepairAndReimportPlcBlock", "block")]
    [InlineData("RepairAndReimportPlcBlock", "type")]
    [InlineData("RepairAndReimportPlcBlock", "tagtable")]
    [InlineData("ImportPlcTagTablesFromDirectory", "tagtable")]
    [InlineData("SeedProjectFromReference", "type")]
    public void A_new_object_imports_without_overwrite_for_every_operation(string operation, string kind)
    {
        int before = Count(kind);
        Assert.True(Dispatch(operation, Import(kind), false, overwrite: false).Found);
        Assert.NotEqual(before, Count(kind));
    }
}
