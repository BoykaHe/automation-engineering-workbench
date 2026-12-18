extern alias adaptertests;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Generation.Tests;
using TiaMcp.Tests.Shared;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.Exchange;
using TiaMcp.Core.Protocol.Locations;
using Xunit;
using SlotFixture = adaptertests::TiaMcp.Adapters.Contracts.Tests.HardwareSlotResolutionTests;
using TiaMcp.McpSdk;

public sealed class PlcIoListAnalysisTests
{
    private const string Name = "AnalyzePlcIoList";
    private const string Read = "hardware-addressing.ReadHardwareAddressing";
    private const string Software = "devices/Station/CPU";

    private static async Task<JsonObject> Invoke(Worker worker, JsonObject? options = null)
    {
        var args = options ?? new JsonObject();
        args["softwarePath"] = Software;
        args["devicePath"] = new JsonArray("Station");
        args["itemPath"] = new JsonArray("CPU");
        var tool = LegacyHostToolRegistry.Create(worker, "21", false).Single(t => t.ProtocolTool.Name == Name);
        var result = await tool.InvokeAsync(SharedPipelineTests.Scope.Request(Name, args));
        return result.Structured()!.AsObject();
    }

    [Fact]
    public async Task Reads_controller_then_previews_and_applies_the_selected_export_and_writes_fresh_files()
    {
        using var worker = new Worker();
        var first = await Invoke(worker, new() { ["unitName"] = "Unit1", ["fileLanguage"] = "en", ["commentCulture"] = "en-US" });
        Assert.True((bool?)first["ok"], first.ToJsonString());
        Assert.Equal(new[] { Read, "ExportTagTables:preview", "ExportTagTables:apply" }, worker.Calls);
        Assert.Equal("Unit1", (string?)worker.Preview!["unitName"]);
        Assert.Equal(128, (int?)worker.Preview["maxItems"]);
        Assert.True((bool?)worker.Preview["recursive"]);
        var data = first["data"]!;
        Assert.Equal("en-US", (string?)data["commentCulture"]);
        var row = data["rows"]![0]!;
        Assert.Equal("StartPB", (string?)row["signal"]);
        Assert.Equal("Remote", (string?)row["station"]);
        Assert.Equal(4, (int?)row["slot"]);
        Assert.Equal("DI8", (string?)row["typeName"]);
        Assert.Equal("123", (string?)row["orderNumber"]);
        var paths = data["files"]!.AsObject().Select(p => (string)p.Value!).ToArray();
        Assert.Equal(new[] { "address-conflicts.csv", "hardware-without-tags.csv", "io-list.xlsx", "tags-without-hardware.csv" },
            paths.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.All(paths, p => Assert.True(File.Exists(p)));
        string retained = paths.Single(p => p.EndsWith(".xlsx", StringComparison.Ordinal));
        var bytes = File.ReadAllBytes(retained);
        var second = await Invoke(worker);
        Assert.True((bool?)second["ok"], second.ToJsonString());
        Assert.NotEqual((string?)data["exportDirectory"], (string?)second["data"]!["exportDirectory"]);
        Assert.Equal(bytes, File.ReadAllBytes(retained));
    }

    [Fact]
    public async Task Source_checkout_reads_exported_tables_without_a_configured_data_directory()
    {
        string checkout = TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        string temp = Path.GetTempPath();
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(checkout, null!, temp, temp);
            using var worker = new Worker();
            var body = await Invoke(worker);
            Assert.True((bool?)body["ok"], body.ToJsonString());
            Assert.Equal(1, (int?)body["data"]?["counts"]?["readTables"]);
            Assert.Equal(Path.Combine(checkout, "bin-build", "data"), DataLocations.Current.Root);
        }
        finally { DataLocations.OverrideForTests.Value = previous; }
    }

    [Fact]
    public async Task Non_controller_refuses_before_export()
    {
        using var worker = new Worker { Controller = false };
        var body = await Invoke(worker);
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal(new[] { Read }, worker.Calls);
    }

    [Theory]
    [InlineData("devices/OtherStation/CPU")]
    [InlineData("devices/Station/CPU2")]
    public async Task Refuses_an_export_from_a_different_controller(string exportedSoftware)
    {
        using var worker = new Worker { ExportedSoftware = exportedSoftware };
        var body = await Invoke(worker);
        Assert.Equal(new[] { Read, "ExportTagTables:preview", "ExportTagTables:apply" }, worker.Calls);
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("software-controller-mismatch", (string?)body["error"]?["details"]?["condition"]);
        Assert.False(Directory.Exists(Assert.Single(worker.Directories)));
    }

    [Fact]
    public async Task No_exported_tables_returns_a_read_failure_without_gap_reports()
    {
        using var worker = new Worker { FirstTableFails = true };
        var body = await Invoke(worker);
        Assert.Equal("read-failed", (string?)body["meta"]?["outcome"]);
        Assert.Equal("IO_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("export-plc-tag-tables", (string?)body["error"]?["details"]?["operation"]);
        Assert.Equal(2, body["data"]!["notRead"]!.AsArray().Count);
        Assert.False(Directory.Exists(Assert.Single(worker.Directories)));
    }

    [Fact]
    public async Task Preview_failure_removes_the_per_call_directory()
    {
        using var worker = new Worker { PreviewFails = true };
        var body = await Invoke(worker);
        Assert.False((bool?)body["ok"]);
        Assert.Equal(new[] { Read, "ExportTagTables:preview" }, worker.Calls);
        Assert.False(Directory.Exists(Assert.Single(worker.Directories)));
    }

    [Theory]
    [InlineData(true, false, "Unavailable")]
    [InlineData(false, true, "OrderNumber")]
    public async Task Failed_tables_and_unread_owner_attributes_keep_partial_evidence(bool failedTable, bool unreadOwner, string evidence)
    {
        using var worker = new Worker { FailedTable = failedTable, UnreadOwner = unreadOwner };
        var body = await Invoke(worker);
        Assert.Equal("partial", (string?)body["meta"]?["outcome"]);
        Assert.Equal("PARTIAL_FAILURE", (string?)body["error"]?["code"]);
        var details = body["error"]!["details"]!;
        Assert.Equal(failedTable ? 1 : 0, (int?)details["failed"]);
        Assert.Equal(failedTable ? 1 : 0, (int?)details["succeeded"]);
        Assert.Equal(0, (int?)details["notExecuted"]);
        Assert.Equal(1, (int?)body["data"]?["counts"]?["notRead"]);
        Assert.Contains(evidence, Assert.Single(body["data"]!["notRead"]!.AsArray())!.ToJsonString());
        Assert.Equal(3, body["data"]!["rows"]!.AsArray().Count);
    }

    [Fact]
    public async Task Json_limits_rows_while_workbook_contains_all_rows()
    {
        using var worker = new Worker { ManyRows = true };
        var body = await Invoke(worker);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        var data = body["data"]!;
        Assert.True((bool?)data["rowsTruncated"]);
        Assert.Equal(501, (int?)data["counts"]!["rows"]);
        Assert.Equal(500, data["rows"]!.AsArray().Count);
        var workbook = File.ReadAllBytes(Path.Combine((string)data["exportDirectory"]!, "io-list.xlsx"));
        Assert.Equal(501, TableFile.ReadXlsx(workbook, "IO").Rows.Count);
    }

    [Fact]
    public async Task Output_collision_preserves_existing_workbook()
    {
        using var worker = new Worker { Collision = true };
        var body = await Invoke(worker);
        Assert.False((bool?)body["ok"]);
        Assert.Equal("existing file", File.ReadAllText(Path.Combine(worker.Directories.Single(), "io-list.xlsx")));
    }

    [Fact]
    public async Task Rows_take_slot_type_and_order_number_from_the_slot_item()
    {
        using var worker = new Worker { RegisteredAddress = SlotFixture.ReadUnsupportedSubmoduleAddress(3) };
        var body = await Invoke(worker);
        var data = body["data"]!;
        var row = data["rows"]![0]!;
        Assert.Empty(data["notRead"]!.AsArray());
        Assert.Equal(3, (int?)row["slot"]);
        Assert.Equal("DI 8x24VDC ST", (string?)row["typeName"]);
        Assert.Equal("6ES7 131-6BF01-0BA0", (string?)row["orderNumber"]);
        Assert.True(JsonNode.DeepEquals(new JsonArray("Remote", "DI"), row["slotPath"]));
        Assert.True(JsonNode.DeepEquals(new JsonArray("Remote", "DI", "DI_1"), row["ownerPath"]));
        var sheet = TableFile.ReadXlsx(File.ReadAllBytes((string)data["files"]!["io-list.xlsx"]!), "IO");
        Assert.Equal("3", sheet.Rows[0][1]);
        Assert.Equal("succeeded", (string?)body["meta"]?["outcome"]);
    }

    [Fact]
    public async Task Modules_list_the_blocks_that_an_enabled_library_recommends()
    {
        string root = Directory.CreateTempSubdirectory("io-library-").FullName;
        string package = Path.Combine(root, "standards", ComponentLibraryFixture.Id, ComponentLibraryFixture.PackageVersion);
        void Library(string? rules) => ComponentLibraryFixture.Write(package, (_, library) =>
        {
            if (rules != null)
                library["types"]!.AsArray().Single(t => (string?)t!["id"] == "fb.rc")!["hardwareMatch"] = JsonNode.Parse(rules);
        });
        async Task<JsonObject> Data()
        {
            using var worker = new Worker { RegisteredAddress = SlotFixture.ReadUnsupportedSubmoduleAddress(3) };
            return (await Invoke(worker))["data"]!.AsObject();
        }
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(root, root, root, root);
            var without = await Data();
            Assert.False(without.ContainsKey("libraryMatches"));
            Library(null);
            Assert.Equal(without.Select(p => p.Key), (await Data()).Select(p => p.Key));

            Library("""[{"orderNumberPrefix":"6ES7131-6BF01","telegramNumber":1}]""");
            var data = await Data();
            Assert.Equal(without.Select(p => p.Key).Append("libraryMatches"), data.Select(p => p.Key));
            var module = Assert.Single(data["libraryMatches"]!.AsArray())!;
            Assert.Equal(("Remote/DI", "6ES7 131-6BF01-0BA0"), ((string?)module["module"], (string?)module["orderNumber"]));
            var match = Assert.Single(module["recommendations"]!.AsArray())!;
            Assert.Equal("lib:example.components/MCP_RC_FB", (string?)match["libraryBlock"]);
            Assert.Equal("6ES7131-6BF01", (string?)match["rule"]!["orderNumberPrefix"]);
            Assert.Equal(("orderNumberPrefix", "telegramNumber"),
                ((string?)Assert.Single(match["matched"]!.AsArray()), (string?)Assert.Single(match["notChecked"]!.AsArray())));

            Library("""[{"orderNumberPrefix":"6SL3210"}]""");
            Assert.Empty((await Data())["libraryMatches"]!.AsArray());
            File.WriteAllText(Path.Combine(root, "standards", "library-state.json"),
                "{\"disabled\":[\"" + ComponentLibraryFixture.Id + "@" + ComponentLibraryFixture.PackageVersion + "\"],\"schemaVersion\":1}");
            Assert.False((await Data()).ContainsKey("libraryMatches"));
        }
        finally
        {
            DataLocations.OverrideForTests.Value = previous;
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Device_addressing_preserves_worker_owner_evidence_in_the_tool_result()
    {
        var address = SlotFixture.ReadUnsupportedSubmoduleAddress(3);
        var service = new TiaMcp.ToolPipeline.ModelContextProtocol.HardwareAddressingService((operation, args) =>
        {
            Assert.Equal(Read, operation);
            return new JsonObject { ["Message"] = "Addressing read.", ["OutcomeUnknown"] = false,
                ["Meta"] = new JsonObject { ["tool"] = "GetDeviceAddressing", ["success"] = true, ["isAddressController"] = true,
                    ["registeredAddresses"] = new JsonArray(JsonSerializer.SerializeToNode(address)) } };
        }, () => true, () => "project.ap21");
        using var release = TiaMcp.ToolPipeline.ModelContextProtocol.HardwareContract.UseRelease("21");
        var tools = new TiaMcp.ToolPipeline.ModelContextProtocol.AddressesTools(service);
        var body = tools.GetDeviceAddressingV4(["Station"], ["CPU"]).Structured()!;
        Assert.True((bool?)body["ok"], body.ToJsonString());
        var row = Assert.Single(body["data"]!["evidence"]!["registeredAddresses"]!.AsArray())!;
        Assert.True(JsonNode.DeepEquals(new JsonArray("OrderNumber", "TypeName"), row["ownerUnsupported"]));
        Assert.True(JsonNode.DeepEquals(row["ownerNotRead"], row["ownerUnsupported"]));
        Assert.Null(row["ownerOrderNumber"]);
        Assert.Equal("6ES7 131-6BF01-0BA0", (string?)row["slotOrderNumber"]);
    }

    [Fact]
    public async Task Slot_fallback_keeps_real_owner_failures_despite_an_unsupported_order_number()
    {
        using var worker = new Worker { RegisteredAddress = SlotFixture.ReadMixedOwnerAddress() };
        var body = await Invoke(worker);
        Assert.Equal("partial", (string?)body["meta"]?["outcome"]);
        Assert.Equal("PARTIAL_FAILURE", (string?)body["error"]?["code"]);
        var data = body["data"]!;
        Assert.Equal(1, (int?)data["counts"]!["notRead"]);
        Assert.Equal("TypeName not read", (string?)Assert.Single(data["notRead"]!.AsArray())!["reason"]);
        Assert.Equal("CPU 1214C DC/DC/DC", (string?)data["rows"]![0]!["typeName"]);
        Assert.Equal(new[] { Read, "ExportTagTables:preview", "ExportTagTables:apply" }, worker.Calls);
    }

    [Fact]
    public async Task Native_denial_flattened_into_sdk_details_cannot_hide_behind_a_readable_cpu_slot()
    {
        using var worker = new Worker { RegisteredAddress = SlotFixture.ReadAmbiguousOwnerAddress("flattened") };
        var body = await Invoke(worker);
        Assert.Equal("partial", (string?)body["meta"]?["outcome"]);
        Assert.Equal("PARTIAL_FAILURE", (string?)body["error"]?["code"]);
        Assert.Equal("OrderNumber not read", (string?)Assert.Single(body["data"]!["notRead"]!.AsArray())!["reason"]);
        Assert.Equal("6ES7 214-1AG40-0XB0", (string?)body["data"]!["rows"]![0]!["orderNumber"]);
    }

    [Fact]
    public async Task Legacy_registered_addresses_without_unsupported_evidence_keep_slot_only_semantics()
    {
        using var worker = new Worker { RegisteredAddress = SlotFixture.ReadMixedOwnerAddress(), ConfigureAddress = row => row.Remove("ownerUnsupported") };
        var body = await Invoke(worker);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Empty(body["data"]!["notRead"]!.AsArray());
    }

    [Fact]
    public async Task Slot_failures_are_neither_masked_by_owner_unsupported_nor_repeated_for_the_same_attribute()
    {
        using var worker = new Worker { RegisteredAddress = SlotFixture.ReadMixedOwnerAddress(), ConfigureAddress = row => {
            row["slotSource"] = "not-read";
            row["slotNotRead"] = new JsonArray("OrderNumber", "TypeName");
            row["slotPositionNumber"] = row["slotTypeName"] = row["slotOrderNumber"] = row["slotTypeIdentifier"] = null;
        } };
        var body = await Invoke(worker);
        Assert.Equal("partial", (string?)body["meta"]?["outcome"]);
        Assert.Equal(2, (int?)body["data"]!["counts"]!["notRead"]);
        Assert.Equal(new[] { "OrderNumber not read", "TypeName not read" },
            body["data"]!["notRead"]!.AsArray().Select(entry => (string)entry!["reason"]!));
    }

    [Theory]
    [InlineData("missing-owner-not-read")]
    [InlineData("unsupported-without-failure")]
    [InlineData("unsupported-with-value")]
    [InlineData("unknown-attribute")]
    [InlineData("null-unsupported")]
    [InlineData("slot-is-owner")]
    public async Task Contradictory_owner_evidence_is_refused_before_export(string kind)
    {
        using var worker = new Worker { RegisteredAddress = SlotFixture.ReadUnsupportedSubmoduleAddress(3), ConfigureAddress = row => {
            row["ownerUnsupported"] = new JsonArray("OrderNumber");
            row["ownerNotRead"] = new JsonArray("OrderNumber");
            row["ownerOrderNumber"] = null;
            switch (kind)
            {
                case "missing-owner-not-read": row.Remove("ownerNotRead"); break;
                case "unsupported-without-failure": row["ownerNotRead"] = new JsonArray(); break;
                case "unsupported-with-value": row["ownerOrderNumber"] = "123"; break;
                case "unknown-attribute":
                    row["ownerNotRead"] = new JsonArray("Unknown");
                    row["ownerUnsupported"] = new JsonArray("Unknown");
                    break;
                case "null-unsupported": row["ownerUnsupported"] = null; break;
                case "slot-is-owner":
                    row["slotSource"] = "owner";
                    row["slotDepth"] = 0;
                    row["slotPath"] = row["ownerPath"]!.DeepClone();
                    break;
            }
        } };
        var body = await Invoke(worker);
        Assert.False((bool?)body["ok"]);
        Assert.Equal("NATIVE_OPERATION_FAILED", (string?)body["error"]!["code"]);
        Assert.Equal(new[] { Read }, worker.Calls);
    }

    [Fact]
    public async Task Slot_not_found_is_reported_as_not_read()
    {
        using var worker = new Worker { ConfigureAddress = row => {
            row["ownerOrderNumber"] = "";
            row["ownerTypeIdentifier"] = "Submodule:DI";
            row["slotSource"] = "not-found";
            row["slotDepth"] = row["slotPath"] = row["slotPositionNumber"] = null;
            row["slotTypeIdentifier"] = row["slotOrderNumber"] = row["slotTypeName"] = null;
        } };
        var body = await Invoke(worker);
        var data = body["data"]!;
        Assert.Null(data["rows"]![0]!["slot"]);
        Assert.True(JsonNode.DeepEquals(new JsonArray(), data["rows"]![0]!["slotPath"]));
        var sheet = TableFile.ReadXlsx(File.ReadAllBytes((string)data["files"]!["io-list.xlsx"]!), "IO");
        var labels = Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "src/Core/Logic/Exchange/IoListText.json");
        string notRead = (string)JsonNode.Parse(File.ReadAllBytes(labels))!["zh-CN"]!["notRead"]!;
        Assert.Equal(notRead, sheet.Rows[0][1]);
        Assert.Equal(notRead, sheet.Rows[0][6]);
        Assert.Equal("slot not read", (string?)Assert.Single(data["notRead"]!.AsArray())!["reason"]);
        Assert.Equal("partial", (string?)body["meta"]?["outcome"]);
    }

    [Theory]
    [InlineData("slotSource")]
    [InlineData("slotNotRead")]
    public async Task Missing_slot_evidence_is_a_malformed_reply(string missingField)
    {
        using var worker = new Worker { ConfigureAddress = row => row.Remove(missingField) };
        var body = await Invoke(worker);
        Assert.False((bool?)body["ok"]);
        Assert.Equal("NATIVE_OPERATION_FAILED", (string?)body["error"]!["code"]);
        Assert.Equal(new[] { Read }, worker.Calls);

        var args = new JsonObject { ["devicePath"] = new JsonArray("Station"), ["itemPath"] = new JsonArray("CPU"),
            ["softwarePath"] = Software, ["fileLanguage"] = "en", ["maxTables"] = 128 };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => PlcIoListAnalysis.Run(worker, args, "21", "fixture", CancellationToken.None));
        Assert.Equal("Missing slot evidence.", error.Message);
        Assert.Equal(new[] { Read, Read }, worker.Calls);
    }

    private sealed class Worker : IFoundationWorker
    {
        internal bool Controller = true, FailedTable, UnreadOwner, ManyRows, Collision, PreviewFails, FirstTableFails;
        internal string ExportedSoftware = Software;
        internal readonly List<string> Calls = new();
        internal readonly List<string> Directories = new();
        internal JsonObject? Preview;
        internal Dictionary<string, object?>? RegisteredAddress;
        internal Action<JsonObject>? ConfigureAddress;
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            if (operation == Read)
            {
                Calls.Add(operation);
                Assert.Equal("Station", (string?)arguments["devicePath"]![0]);
                Assert.Equal("CPU", (string?)arguments["itemPath"]![0]);
                var row = JsonSerializer.SerializeToNode(RegisteredAddress)?.AsObject() ?? new JsonObject {
                    ["ownerPath"] = new JsonArray("Remote", "DI"), ["ioType"] = "Input", ["startAddress"] = 0, ["length"] = ManyRows ? 501 : 8,
                    ["ownerPositionNumber"] = 4, ["ownerTypeName"] = "DI8", ["ownerOrderNumber"] = UnreadOwner ? null : "123",
                    ["ownerTypeIdentifier"] = "OrderNumber:123", ["ownerNotRead"] = UnreadOwner ? new JsonArray("OrderNumber") : new JsonArray(),
                    ["slotSource"] = UnreadOwner ? "not-read" : "owner", ["slotDepth"] = 0, ["slotPath"] = new JsonArray("Remote", "DI"),
                    ["slotPositionNumber"] = UnreadOwner ? null : 4, ["slotTypeName"] = UnreadOwner ? null : "DI8",
                    ["slotOrderNumber"] = UnreadOwner ? null : "123", ["slotTypeIdentifier"] = UnreadOwner ? null : "OrderNumber:123",
                    ["slotNotRead"] = UnreadOwner ? new JsonArray("OrderNumber") : new JsonArray()
                };
                ConfigureAddress?.Invoke(row);
                return Task.FromResult<JsonNode?>(new JsonObject { ["Message"] = "Addressing read.", ["OutcomeUnknown"] = false,
                    ["Meta"] = new JsonObject { ["tool"] = "GetDeviceAddressing", ["success"] = true, ["ownerPath"] = new JsonArray("Station", "CPU"),
                        ["isAddressController"] = Controller, ["registeredAddresses"] = new JsonArray(row) } });
            }
            Assert.Equal("ExportTagTables", operation);
            bool preview = (bool)arguments["dryRun"]!;
            Calls.Add(operation + (preview ? ":preview" : ":apply"));
            string directory = (string)arguments["exportPath"]!;
            if (preview)
            {
                Directories.Add(directory);
                Preview = arguments.DeepClone().AsObject();
                if (PreviewFails) throw new IOException("Preview failed.");
            }
            else
            {
                Assert.True((bool?)arguments["confirm"]);
                Assert.Equal("project.ap21", (string?)arguments["expectedProjectFile"]);
                Assert.Equal(new string('a', 64), (string?)arguments["expectedInventoryHash"]);
                Assert.Equal(Directories.Last(), directory);
                if (!FirstTableFails) WriteTags(Path.Combine(directory, "tags.xml"));
                if (Collision) File.WriteAllText(Path.Combine(directory, "io-list.xlsx"), "existing file");
            }
            JsonObject Item(string name, string file, string status) => new() { ["ObjectPath"] = name, ["OutputFile"] = Path.Combine(directory, file),
                ["Status"] = preview ? "planned" : status, ["XmlContent"] = "native-xml", ["Warnings"] = new JsonArray(), ["Evidence"] = new JsonObject() };
            var items = new JsonArray(Item("Tags", "tags.xml", FirstTableFails ? "failed" : "exported"));
            if (FirstTableFails) items.Add(Item("Unattempted", "next.xml", "not-attempted"));
            if (FailedTable) items.Add(Item("Unavailable", "failed.xml", "failed"));
            return Task.FromResult<JsonNode?>(new JsonObject { ["Executed"] = !preview, ["ProjectFile"] = "project.ap21",
                ["SoftwarePath"] = preview ? Software : ExportedSoftware,
                ["GroupPath"] = "", ["Recursive"] = true, ["InventoryHash"] = new string('a', 64), ["InventoryComplete"] = true,
                ["OutcomeUnknown"] = false, ["Items"] = items });
        }

        private void WriteTags(string path)
        {
            var source = Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "content/templates/mcp-full-e2e-verify/import/MCP_E2E_Tags.xml");
            var document = XDocument.Load(source);
            // Synthetic 501-tag fixture for the JSON row limit and the complete workbook.
            if (ManyRows)
            {
                var list = document.Descendants("ObjectList").Single();
                var prototype = list.Elements().First();
                list.ReplaceNodes(Enumerable.Range(0, 501).Select(i => {
                    var tag = new XElement(prototype);
                    tag.SetAttributeValue("ID", (i + 1).ToString("X"));
                    tag.Descendants("LogicalAddress").Single().Value = $"%I{i / 8}.{i % 8}";
                    tag.Descendants("Name").Single().Value = "Input" + i;
                    return tag;
                }).ToArray());
            }
            document.Save(path);
        }

        public void Dispose()
        {
            foreach (var directory in Directories.Where(Directory.Exists)) Directory.Delete(directory, true);
        }
    }
}
