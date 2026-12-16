extern alias plcpathfixture;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using Xunit;
using PathEngine = plcpathfixture::TiaMcp.Adapters.AdapterRoot;
using Engine = TiaMcp.FoundationHost;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol;
using Services = TiaMcp.ToolPipeline.Siemens.Services;
using TiaMcp.McpSdk;

public sealed class PlcObjectPathHostTests
{
    public static IEnumerable<object[]> Releases() => new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" }
        .Select(release => new object[] { release });

    [Theory, MemberData(nameof(Releases))]
    public void Shared_exchange_path_checks_still_hold(string release)
    {
        using var selected = Host.HardwareContract.UseRelease(release);
        ExchangeContractTests.Run((passed, message) => Assert.True(passed, message));
    }

    [Theory, MemberData(nameof(Releases))]
    public void Existing_block_and_type_info_selection_accepts_tree_encoded_names(string release)
    {
        var engine = new PathEngine(release);
        foreach (string name in new[] { "A/B", "中文块" })
        {
            string path = engine.TreePath("G", name);
            var inventory = new[] { (Path: path, Name: name) };
            foreach (string parameter in new[] { "blockPath", "typePath" })
            {
                string canonical = TiaMcp.Adapters.PlcExchangePolicy.ObjectPath(path, false, parameter);
                var selected = TiaMcp.Adapters.PlcExchangePolicy.Exact(inventory, item => item.Path, canonical, parameter);
                Assert.Equal(name, selected.Name);
            }
        }
    }

    [Theory, MemberData(nameof(Releases))]
    public void Exchange_paths_preserve_encoded_backslashes_and_refuse_raw_backslashes(string release)
    {
        using var selected = Host.HardwareContract.UseRelease(release);
        Assert.Equal("G%5CH/A%5CB", TiaMcp.Adapters.PlcExchangePolicy.ObjectPath("G%5CH/A%5CB"));
        Assert.Equal("G%5CH/A%255CB", TiaMcp.Adapters.PlcExchangePolicy.ObjectPath("G%5CH/A%255CB"));
        Assert.Throws<AdapterPreconditionException>(() => TiaMcp.Adapters.PlcExchangePolicy.ObjectPath("G\\H/A%5CB"));
        Assert.Throws<AdapterPreconditionException>(() => TiaMcp.Adapters.PlcExchangePolicy.ObjectPath("G%5CH/A\\B"));
    }

    [Theory, MemberData(nameof(Releases))]
    public void Missing_logic_read_has_the_B49_declared_target(string release)
    {
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var catalog = new Engine.FoundationCatalog(release, LegacyHostToolRegistry.Create(worker, release, false, hostPorts: false));
        using var context = Engine.HostConfiguration.Enter(new Engine.HostSessionContext(worker) { Catalog = catalog });
        using var selected = Host.HardwareContract.UseRelease(release);
        var engine = new PathEngine(release);
        var service = CreateService(engine, release);
        var result = new Host.PlcReadModifyTools(service).DescribeBlockLogicV4("PLC", "G/Missing").Structured()!;
        Assert.Equal("NOT_FOUND", (string?)result["error"]?["code"]);
        Assert.Equal("/blockPath", (string?)result["error"]?["details"]?["target"]);
        Assert.Equal("rejected-before-operation", (string?)result["meta"]?["outcome"]);
    }

    [Theory, MemberData(nameof(Releases))]
    public void Invalid_and_ambiguous_reads_preserve_parameter_and_canonical_candidates(string release)
    {
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var catalog = new Engine.FoundationCatalog(release, LegacyHostToolRegistry.Create(worker, release, false, hostPorts: false));
        using var context = Engine.HostConfiguration.Enter(new Engine.HostSessionContext(worker) { Catalog = catalog });
        using var selected = Host.HardwareContract.UseRelease(release);
        var engine = new PathEngine(release);
        var group = new plcpathfixture::Siemens.Engineering.SW.Blocks.PlcBlockUserGroup { Name = "G", Parent = engine.Plc.BlockGroup };
        engine.Plc.BlockGroup.Groups.Add(group);
        group.Blocks.Add(new plcpathfixture::Siemens.Engineering.SW.Blocks.PlcBlock { Name = "A/B/C", Parent = group });
        var child = new plcpathfixture::Siemens.Engineering.SW.Blocks.PlcBlockUserGroup { Name = "A", Parent = group };
        group.Groups.Add(child);
        child.Blocks.Add(new plcpathfixture::Siemens.Engineering.SW.Blocks.PlcBlock { Name = "B/C", Parent = child });
        var tools = new Host.PlcReadModifyTools(CreateService(engine, release));
        foreach (string path in new[] { "G//B", "G/A/B/C" })
        {
            var result = tools.DescribeBlockLogicV4("PLC", path).Structured()!;
            Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
            Assert.Equal("/blockPath", (string?)result["error"]?["details"]?["parameter"]);
            if (path == "G/A/B/C")
            {
                Assert.Contains("G/A%2FB%2FC", (string?)result["error"]?["message"], StringComparison.Ordinal);
                Assert.Contains("G/A/B%2FC", (string?)result["error"]?["message"], StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("14sp1", "SCL", true, false, "V14 SP1 SCL interface-only XML")]
    [InlineData("14sp1", "LAD", true, false, "")]
    [InlineData("15.1", "SCL", true, false, "")]
    [InlineData("21", "SCL", false, false, "inconsistent")]
    [InlineData("21", "LAD", true, true, "know-how-protected")]
    [InlineData("21", "LAD", false, true, "know-how-protected")]
    public void Block_recovery_identifies_the_api_limit_for_the_target(string release, string language, bool consistent, bool protectedBlock,
        string expected)
    {
        var reason = TiaMcp.Shared.NativeExportPolicy.BlockRecoveryBlocker(release,
            () => TiaMcp.Adapters.PlcBlockXmlPolicy.Export(release, language).FullProgramRestoreSupported == false,
            () => consistent, () => protectedBlock);
        Assert.Equal(expected, reason);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Logic_read_uses_one_export_and_only_parks_networks_for_the_operator(bool workbench)
    {
        using var selected = Host.HardwareContract.UseRelease("16");
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, "16");
        using var actor = workbench ? TiaMcp.Core.Security.ActorScope.EnterWorkbench("panel") : null;
        const string unit = "<SW.Blocks.CompileUnit><AttributeList><ProgrammingLanguage>LAD</ProgrammingLanguage>"
            + "<NetworkSource><FlgNet><Parts/><Wires/></FlgNet></NetworkSource></AttributeList></SW.Blocks.CompileUnit>";
        int exports = 0;
        var service = new Services.PlcOrganisationPortService((_, arguments) => {
            exports++;
            var directory = (string)arguments["request"]!["FilePath"]!;
            File.WriteAllText(Path.Combine(directory, "Example.xml"), "<Document><Interface/><ObjectList>" + unit + "</ObjectList></Document>");
            return JsonSerializer.SerializeToNode(new { Data = new { Name = "Example", ProgrammingLanguage = "LAD", Warnings = Array.Empty<string>() } });
        }, () => true, () => "fixture.ap16");
        var result = new Host.PlcReadModifyTools(service).DescribeBlockLogicV4("PLC", "Example").Structured()!;
        Assert.Equal(1, exports);
        Assert.True((bool?)result["ok"]);
        Assert.Contains("程序段 1", (string?)result["data"]!["readable"]);
        var id = (string?)result["data"]!["networkSourceId"];
        if (!workbench) { Assert.Null(id); return; }
        var xml = System.Xml.Linq.XElement.Parse(Engine.SessionExportStore.Get(id)!.Content);
        Assert.Equal("SW.Blocks.CompileUnit", Assert.Single(xml.Elements()).Name.LocalName);
        Assert.NotNull(xml.Descendants("FlgNet").SingleOrDefault());
        Assert.Empty(xml.Descendants("Interface"));
    }

    private static Host.PlcReadModifyTools LogicTools(string language, string comment = "")
    {
        string unit = "<SW.Blocks.CompileUnit><AttributeList><ProgrammingLanguage>" + language + "</ProgrammingLanguage>"
            + "<NetworkSource><FlgNet><Parts/><Wires/></FlgNet></NetworkSource></AttributeList><ObjectList><MultilingualText "
            + "CompositionName=\"Comment\"><Text>" + comment + "</Text></MultilingualText></ObjectList></SW.Blocks.CompileUnit>";
        return new Host.PlcReadModifyTools(new Services.PlcOrganisationPortService((_, arguments) => {
            var directory = (string)arguments["request"]!["FilePath"]!;
            File.WriteAllText(Path.Combine(directory, "Example.xml"), "<Document><Interface/><ObjectList>" + unit + "</ObjectList></Document>");
            return JsonSerializer.SerializeToNode(new { Data = new { Name = "Example", ProgrammingLanguage = language, Warnings = Array.Empty<string>() } });
        }, () => true, () => "fixture.ap16"));
    }

    private static string ReadExport(string id)
    {
        var text = "";
        while (true)
        {
            var page = new Host.ExportTools().GetExport(id, text.Length).Structured()!;
            Assert.True((bool?)page["ok"], page.ToJsonString());
            text += (string)page["data"]!["text"]!;
            if ((bool?)page["meta"]!["paging"]!["complete"] == true) return text;
        }
    }

    [Fact]
    public void Workbench_block_reads_do_not_grow_the_shared_export_pool_or_evict_an_AI_handle()
    {
        using var selected = Host.HardwareContract.UseRelease("16");
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, "16");
        string ai = TiaMcp.Logic.ModelContextProtocol.ExportStore.PutAndSlice("ListPlcBlocks", "ai", "AI handle", 1).id;
        int pooled = Engine.SessionExportStore.Stats().count;
        var tools = LogicTools("LAD");
        var issued = new List<string>();
        using (TiaMcp.Core.Security.ActorScope.EnterWorkbench("panel"))
        {
            for (int read = 0; read < 40; read++)
            {
                var id = (string)tools.DescribeBlockLogicV4("PLC", "Example").Structured()!["data"]!["networkSourceId"]!;
                issued.Add(id);
                Assert.Null(TiaMcp.Logic.ModelContextProtocol.ExportStore.Get(id));
                // Every other read is abandoned before its pages are read; the next read replaces it.
                if (read % 2 == 1) continue;
                Assert.Contains("FlgNet", ReadExport(id));
                Assert.Null(Engine.SessionExportStore.Get(id));
            }
            Assert.InRange(issued.Count(id => Engine.SessionExportStore.Get(id) != null), 1, 2);
        }
        Assert.Equal(pooled, Engine.SessionExportStore.Stats().count);
        Assert.Equal("AI handle", TiaMcp.Logic.ModelContextProtocol.ExportStore.Get(ai)?.Content);
        TiaMcp.Logic.ModelContextProtocol.ExportStore.Delete(ai);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_parked_workbench_logic_response_is_released_with_its_last_page(bool workbench)
    {
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, "16");
        using var actor = workbench ? TiaMcp.Core.Security.ActorScope.EnterWorkbench("panel") : null;
        var large = new global::ModelContextProtocol.Protocol.CallToolResult { Content = new[] {
            new global::ModelContextProtocol.Protocol.TextContentBlock { Text = "\"" + new string('x', 50000) + "\"" } } };
        var parked = Host.ResponseGuardTool.Shrink(large, "DescribePlcBlockLogic", "Example", force: true);
        var id = (string)parked.Structured()!["meta"]!["exportId"]!;
        Assert.Equal(!workbench, TiaMcp.Logic.ModelContextProtocol.ExportStore.Get(id) != null);
        Assert.Equal(50002, ReadExport(id).Length);
        Assert.Equal(!workbench, Engine.SessionExportStore.Get(id) != null);
        Engine.SessionExportStore.Delete(id);
    }

    [Fact]
    public void A_failure_to_park_the_network_source_keeps_the_readable_result()
    {
        using var selected = Host.HardwareContract.UseRelease("16");
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, "16");
        using var actor = TiaMcp.Core.Security.ActorScope.EnterWorkbench("panel");
        // An ended session refuses new handles.
        Engine.HostConfiguration.Current.Exports.Dispose();
        var result = LogicTools("LAD").DescribeBlockLogicV4("PLC", "Example").Structured()!;
        Assert.True((bool?)result["ok"], result.ToJsonString());
        Assert.Contains("程序段 1", (string?)result["data"]!["readable"]);
        Assert.False(result["data"]!.AsObject().ContainsKey("networkSourceId"));
    }

    [Fact]
    public void A_held_workbench_read_is_missing_for_an_AI_client_in_the_same_session()
    {
        using var selected = Host.HardwareContract.UseRelease("16");
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, "16");
        string id;
        using (TiaMcp.Core.Security.ActorScope.EnterWorkbench("panel"))
            id = (string)LogicTools("LAD").DescribeBlockLogicV4("PLC", "Example").Structured()!["data"]!["networkSourceId"]!;
        var exports = new Host.ExportTools();
        foreach (var refused in new[] { exports.GetExport(id), exports.SaveExport(id, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xml")),
            exports.DeleteExport(id) })
        {
            var body = refused.Structured()!;
            Assert.False((bool?)body["ok"]);
            Assert.Equal("NOT_FOUND", (string?)body["error"]!["code"]);
        }
        Assert.Null(Engine.SessionExportStore.Get(id));
        using (TiaMcp.Core.Security.ActorScope.EnterWorkbench("panel"))
        {
            Assert.Contains("FlgNet", ReadExport(id));
            Assert.Null(Engine.SessionExportStore.Get(id));
        }
    }

    [Fact]
    public void A_network_source_above_the_workbench_limit_is_not_held()
    {
        using var selected = Host.HardwareContract.UseRelease("16");
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, "16");
        using var actor = TiaMcp.Core.Security.ActorScope.EnterWorkbench("panel");
        string comment = new('x', TiaMcp.Logic.ModelContextProtocol.PlcProgramRenderer.MaxNetworkSourceChars);
        var result = LogicTools("LAD", comment).DescribeBlockLogicV4("PLC", "Example").Structured()!;
        Assert.True((bool?)result["ok"], result["error"]?.ToJsonString());
        Assert.False(result["data"]!.AsObject().ContainsKey("networkSourceId"));
        Assert.NotNull(LogicTools("LAD", "short").DescribeBlockLogicV4("PLC", "Example").Structured()!["data"]!["networkSourceId"]);
    }

    [Fact]
    public void Safety_ladder_blocks_park_their_network_source_for_the_workbench()
    {
        using var selected = Host.HardwareContract.UseRelease("16");
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, "16");
        using var actor = TiaMcp.Core.Security.ActorScope.EnterWorkbench("panel");
        var id = (string?)LogicTools("F_LAD").DescribeBlockLogicV4("PLC", "Example").Structured()!["data"]!["networkSourceId"];
        Assert.NotNull(id);
        Assert.Contains("<ProgrammingLanguage>F_LAD</ProgrammingLanguage>", Engine.SessionExportStore.Get(id)!.Content);
    }

    [Theory, InlineData("14sp1", true), InlineData("15.1", false)]
    public void Describe_block_logic_reports_the_native_export_limit(string release, bool interfaceOnly)
    {
        using var selected = Host.HardwareContract.UseRelease(release);
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, release);
        var capability = TiaMcp.Adapters.PlcBlockXmlPolicy.Export(release, "SCL");
        var service = new Services.PlcOrganisationPortService((_, arguments) => {
            var request = arguments["request"]!;
            Assert.Equal("DescribePlcBlockLogic", (string?)request["Operation"]);
            Assert.Equal("FC_Ready", (string?)request["Path"]);
            var xml = interfaceOnly
                ? "<Document><Engineering version=\"V14 SP1\"/><SW.Blocks.FC><AttributeList><Interface>" +
                    "<Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v2\"/></Interface>" +
                    "<Name>FC_Ready</Name><ProgrammingLanguage>SCL</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>"
                : PlcBlockImportAdmissionTests.Scl15;
            File.WriteAllText(Path.Combine((string)request["FilePath"]!, "FC_Ready.xml"), xml);
            return JsonSerializer.SerializeToNode(new { Data = new { Name = "FC_Ready", ProgrammingLanguage = "SCL", capability.Warnings } });
        }, () => true, () => "fixture.ap" + release);
        var body = new Host.PlcReadModifyTools(service).DescribeBlockLogicV4("PLC", "FC_Ready").Structured()!;
        Assert.True((bool?)body["ok"]);
        var warnings = body["meta"]!["warnings"]!.AsArray();
        Assert.Equal(interfaceOnly, warnings.Any(row => (string?)row!["code"] == "NATIVE_CAPABILITY_LIMIT"));
        if (interfaceOnly)
        {
            Assert.Equal("interface-only", (string?)body["data"]?["evidence"]?["xmlContent"]);
            Assert.Contains("interface only", (string?)body["data"]?["readable"]);
        }
    }

    // Issue 37: before, the reply was PRECONDITION_FAILED with "An internal host error occurred".
    [Fact]
    public void Describe_block_logic_names_the_folder_that_TIA_cannot_write()
    {
        using var selected = Host.HardwareContract.UseRelease("21");
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        using var session = new HardwareAddressingAdmissionTests.SessionFixture(worker, "21");
        const string folder = @"C:\Program Files\Workbench\data\temp";
        var refusal = AdapterPreconditionException.FolderNotWritable(folder);
        var service = new Services.PlcOrganisationPortService((_, _) => JsonSerializer.SerializeToNode(new PlcSoftwareReply {
            Failure = new PlcSoftwareFailure { Code = nameof(AdapterPreconditionException), Message = refusal.Message,
                Evidence = new Dictionary<string, object?> { ["status"] = StepFailureStatus.Of(refusal), ["condition"] = refusal.Condition,
                    ["nativeMessage"] = refusal.Message, ["mayHaveChanged"] = false } }
        }), () => true, () => "fixture.ap21");
        var body = new Host.PlcReadModifyTools(service).DescribeBlockLogicV4("PLC", "Main").Structured()!;
        Assert.Equal("ACCESS_DENIED", (string?)body["error"]!["code"]);
        Assert.Contains(folder, (string?)body["error"]!["message"]);
        Assert.Contains("TIA_MCP_DATA_DIRECTORY", (string?)body["error"]!["message"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]!["outcome"]);
        Assert.Equal("environment", BeforeOperationFailure.Category(refusal));
    }

    private static Services.PlcOrganisationPortService CreateService(PathEngine engine, string release)
        => new((_, arguments) => {
            var request = JsonSerializer.Deserialize<PlcSoftwareRequest>(arguments["request"]!.ToJsonString())!;
            try
            {
                engine.DescribePlcBlockLogic(request.Path, request.FilePath);
                throw new InvalidOperationException("Missing target unexpectedly exported.");
            }
            catch (AdapterPreconditionException error)
            {
                return JsonSerializer.SerializeToNode(new PlcSoftwareReply {
                    Failure = new PlcSoftwareFailure {
                        Code = StepFailureStatus.Of(error), Message = error.Message,
                        Evidence = new Dictionary<string, object?> {
                            ["status"] = StepFailureStatus.Of(error), ["parameter"] = StepFailureStatus.Parameter(error),
                            ["nativeMessage"] = error.Message,
                            ["mayHaveChanged"] = false }
                    }
                });
            }
        }, () => true, () => "fixture.ap" + release);
}
