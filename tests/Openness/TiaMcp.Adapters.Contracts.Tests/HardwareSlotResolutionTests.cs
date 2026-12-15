using Siemens.Engineering;
using Siemens.Engineering.HW;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

public sealed class HardwareSlotResolutionTests
{
    private readonly AdapterRoot engine = new("21");
    private readonly Device station = new() { Name = "Station" };
    private readonly Project project;
    private readonly DeviceItem cpu;
    private readonly AddressController controller = new();
    private readonly List<(string Item, string Attribute)> reads = new();

    public HardwareSlotResolutionTests()
    {
        engine.ConfigureFixture();
        engine.ProjectLifecycle.ProjectConnectionCreated!(new TiaPortal());
        project = engine.NewProject("Fixture");
        engine.ProjectLifecycle.ProjectRetrieved!(project);
        project.Devices.Add(station);
        cpu = Item(station, "CPU", 1, "6ES7 214-1AG40-0XB0", "CPU 1214C DC/DC/DC");
        cpu.Services[typeof(AddressController)] = controller;
    }

    private DeviceItem Item(HardwareObject parent, string name, int position, string orderNumber, string typeName = "",
        string[]? unsupported = null, string? failing = null)
    {
        var item = new DeviceItem { Parent = parent, Name = name };
        item.AttributeReader = attribute => {
            reads.Add((name, attribute));
            if (unsupported?.Contains(attribute) == true) throw new EngineeringNotSupportedException(attribute);
            if (attribute == failing) throw new InvalidOperationException("Read failed", new EngineeringNotSupportedException(attribute));
            return attribute switch {
                "PositionNumber" => position, "OrderNumber" => orderNumber,
                "TypeName" => typeName, "TypeIdentifier" => "Module:" + name, _ => throw new NotSupportedException(attribute)
            };
        };
        parent.DeviceItems.Add(item);
        return item;
    }

    private void Register(DeviceItem item, AddressIoType ioType = AddressIoType.Input, int start = 0) =>
        controller.RegisteredAddresses.Add(new Address { Parent = item, StartAddress = start, Length = 8, IoType = ioType });

    private Dictionary<string, object?>[] Read() =>
        Assert.IsType<Dictionary<string, object?>[]>(engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]).Meta["registeredAddresses"]);

    private void AssertReads(params string[] items)
    {
        string[] attributes = ["PositionNumber", "TypeIdentifier", "OrderNumber", "TypeName"];
        Assert.Equal(items.SelectMany(item => attributes.Select(attribute => (item, attribute))), reads);
        Assert.Empty(station.Calls);
    }

    private void AssertCompleteness(Dictionary<string, object?> meta, params string[] reasons)
    {
        Assert.Equal(reasons.Length == 0, Assert.IsType<bool>(meta["dataComplete"]));
        Assert.Equal(reasons, meta.TryGetValue("incompleteReasons", out var value) ? Assert.IsType<string[]>(value) : []);
    }

    private static Func<string, object?> AddressAttributes(string[]? unsupported = null, string? failing = null) => name =>
        unsupported?.Contains(name) == true ? throw new EngineeringNotSupportedException(name)
        : name == failing ? throw new InvalidOperationException("Read failed", new EngineeringNotSupportedException(name)) : 0;

    // Context, IsochronousMode and InterruptObNumber fail on every onboard address of a recorded CPU 1511C reply.
    [Theory]
    [InlineData(null, null, null, "")]
    [InlineData("Context,IsochronousMode,InterruptObNumber", null, null, "")]
    [InlineData("Context", "InterruptObNumber", null, "address-attributes-not-read")]
    [InlineData(null, null, "PositionNumber", "owner-or-slot-not-read")]
    [InlineData(null, "Context", "TypeName", "address-attributes-not-read,owner-or-slot-not-read")]
    public void Only_attributes_tia_declares_unsupported_leave_the_reply_complete(string? unsupported, string? failing, string? ownerFailing, string reasons)
    {
        var owner = Item(cpu, "AI 5/AQ 2_1", 8, "", unsupported: ["OrderNumber", "TypeName"], failing: ownerFailing);
        if (ownerFailing == "TypeName") owner = Item(cpu, "AI 5/AQ 2_2", 8, "", unsupported: ["OrderNumber"], failing: ownerFailing);
        controller.RegisteredAddresses.Add(new Address { Parent = owner, Length = 80, IoType = AddressIoType.Input,
            AttributeReader = AddressAttributes(unsupported?.Split(','), failing) });
        var meta = engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]).Meta;
        AssertCompleteness(meta, reasons.Split(',', StringSplitOptions.RemoveEmptyEntries));
        var row = Assert.Single(Assert.IsType<Dictionary<string, object?>[]>(meta["registeredAddresses"]));
        var failures = ((object[])((Dictionary<string, object?>)row["attributes"]!)["failures"]!).Cast<Dictionary<string, object?>>().ToArray();
        Assert.Equal((unsupported?.Split(',') ?? []).Concat(failing == null ? [] : [failing]).Order(), failures.Select(f => (string)f["attribute"]!).Order());
        Assert.All(failures, failure => Assert.Equal((string)failure["attribute"]! != failing, failure.ContainsKey("unsupported")));
    }

    /// <summary>The whole adapter reply for one onboard address whose InterruptObNumber is unsupported or, when asked, fails to read.</summary>
    public static HardwareAddressingReply ReadAddressingReply(bool failing)
    {
        var fixture = new HardwareSlotResolutionTests();
        fixture.controller.RegisteredAddresses.Add(new Address { Length = 8,
            Parent = fixture.Item(fixture.cpu, "DI 14/DQ 10_1", 2, "", unsupported: ["OrderNumber", "TypeName"]),
            AttributeReader = AddressAttributes(failing ? ["Context"] : ["Context", "InterruptObNumber"], failing ? "InterruptObNumber" : null) });
        return fixture.engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]);
    }

    [Theory]
    [InlineData(0, 3, "")]
    [InlineData(0, 2, "limit")]
    [InlineData(2, 2, "offset")]
    [InlineData(1, 1, "offset,limit")]
    public void A_page_of_the_item_addresses_is_not_the_complete_answer(int offset, int limit, string reasons)
    {
        for (int i = 0; i < 3; i++) cpu.Addresses.Add(new Address { Parent = cpu, StartAddress = i, Length = 8, AttributeReader = AddressAttributes() });
        var meta = engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"], offset, limit).Meta;
        AssertCompleteness(meta, reasons.Split(',', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(offset + limit < 3, Assert.IsType<bool>(meta["truncated"]));
    }

    // An unread order number the search passed, or a search that ran out of levels, may hide the real slot.
    [Fact]
    public void An_unresolved_slot_search_is_not_complete()
    {
        var item = Item(station, "Level 1", 1, "");
        for (int level = 2; level <= 10; level++) item = Item(item, "Level " + level, 1, "");
        controller.RegisteredAddresses.Add(new Address { Parent = item, Length = 8, AttributeReader = AddressAttributes() });
        AssertCompleteness(engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]).Meta, "slot-search-limit");

        controller.RegisteredAddresses.Clear();
        var module = Item(cpu, "Module", 2, "", failing: "TypeName");
        controller.RegisteredAddresses.Add(new Address { Parent = Item(module, "Channel", 1, ""), Length = 8, AttributeReader = AddressAttributes() });
        AssertCompleteness(engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]).Meta, "owner-or-slot-not-read");

        controller.RegisteredAddresses.Clear();
        controller.RegisteredAddresses.Add(new Address { Length = 8, AttributeReader = AddressAttributes() });
        AssertCompleteness(engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]).Meta, "owner-or-slot-not-read", "owner-path-not-resolved");
    }

    // The walk reads 16 levels: the controller or address itself, its items and the device.
    [Theory]
    [InlineData("device", 14, "")]
    [InlineData("device", 15, "owner-path-not-resolved")]
    [InlineData("project", 1, "")]
    [InlineData("nothing", 1, "owner-path-not-resolved")]
    public void An_owner_path_that_does_not_reach_its_device_is_not_complete(string end, int levels, string reasons)
    {
        HardwareObject root = end == "device" ? station : new DeviceItem { Name = "Root", Parent = end == "project" ? project : null };
        for (int level = 2; level <= levels; level++) root = Item(root, "Level " + level, 1, "ORDER-" + level);
        var owner = Item(root, "Owner", 1, "ORDER-1");
        controller.RegisteredAddresses.Add(new Address { Parent = owner, Length = 8, AttributeReader = AddressAttributes() });
        var expected = reasons.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var meta = engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]).Meta;
        AssertCompleteness(meta, expected);
        var path = Assert.IsType<string[]>(Assert.Single(Assert.IsType<Dictionary<string, object?>[]>(meta["registeredAddresses"]))["ownerPath"]);
        Assert.Equal("Owner", path[^1]);
        Assert.Equal(end == "device" && reasons.Length == 0, path[0] == "Station");

        // The same rule for the controllers of an address and of a hardware identifier.
        controller.RegisteredAddresses.Clear();
        cpu.Addresses.Add(new Address { Parent = cpu, Length = 8, AttributeReader = AddressAttributes(), AddressControllers = [owner] });
        AssertCompleteness(engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]).Meta, ControllerReasons());
        cpu.Addresses.Clear();
        cpu.HwIdentifiers.Add(new HwIdentifier { Identifier = 50, HwIdentifierControllers = [owner] });
        AssertCompleteness(engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU"]).Meta, ControllerReasons());

        // Starting at the item itself leaves one more level than starting at its address.
        string[] ControllerReasons() => end == "device" ? [] : expected;
    }

    [Fact]
    public void Owner_with_an_order_number_is_its_own_slot()
    {
        Register(Item(station, "DI", 3, "6ES7 131-6BF01-0BA0"));
        var row = Assert.Single(Read());
        Assert.Equal("owner", row["slotSource"]);
        Assert.Equal(0, row["slotDepth"]);
        Assert.Equal(Assert.IsType<string[]>(row["ownerPath"]), Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(3, row["slotPositionNumber"]);
        Assert.Equal("Module:DI", row["slotTypeIdentifier"]);
        Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
        AssertReads("DI");
    }

    [Fact]
    public void S7_1200_onboard_sub_item_takes_the_cpu_slot()
    {
        Register(Item(cpu, "DI 14/DQ 10_1", 2, ""));
        var row = Assert.Single(Read());
        Assert.Equal(2, row["ownerPositionNumber"]);
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal(1, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "CPU" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(1, row["slotPositionNumber"]);
        Assert.Equal("6ES7 214-1AG40-0XB0", row["slotOrderNumber"]);
        Assert.Equal("CPU 1214C DC/DC/DC", row["slotTypeName"]);
    }

    [Fact]
    public void Shared_onboard_addresses_keep_unsupported_owner_fields_separate_from_the_cpu_slot()
    {
        var module = Item(station, "CPU 1511C-1 PN", 1, "6ES7 511-1CK01-0AB0", "CPU 1511C-1 PN");
        var onboard = Item(module, "DI 16/DQ 16", 2, "", unsupported: ["TypeName", "OrderNumber"]);
        for (int i = 0; i < 24; i++) Register(onboard, i < 12 ? AddressIoType.Input : AddressIoType.Output, i % 12);
        module.Services[typeof(AddressController)] = controller;
        var reply = engine.HardwareDevice.ReadHardwareAddressing(["Station"], ["CPU 1511C-1 PN"]);
        var rows = Assert.IsType<Dictionary<string, object?>[]>(reply.Meta["registeredAddresses"]);
        Assert.Equal(24, rows.Length);
        Assert.All(rows, row =>
        {
            Assert.Equal(new[] { "Station", "CPU 1511C-1 PN", "DI 16/DQ 16" }, Assert.IsType<string[]>(row["ownerPath"]));
            Assert.Equal(2, row["ownerPositionNumber"]);
            Assert.Equal("Module:DI 16/DQ 16", row["ownerTypeIdentifier"]);
            Assert.Null(row["ownerOrderNumber"]);
            Assert.Null(row["ownerTypeName"]);
            Assert.Equal(new[] { "OrderNumber", "TypeName" }, Assert.IsType<string[]>(row["ownerNotRead"]));
            Assert.Equal(new[] { "OrderNumber", "TypeName" }, Assert.IsType<string[]>(row["ownerUnsupported"]));
            Assert.Equal("ancestor", row["slotSource"]);
            Assert.Equal(1, row["slotDepth"]);
            Assert.Equal(new[] { "Station", "CPU 1511C-1 PN" }, Assert.IsType<string[]>(row["slotPath"]));
            Assert.Equal("6ES7 511-1CK01-0AB0", row["slotOrderNumber"]);
            Assert.Equal("CPU 1511C-1 PN", row["slotTypeName"]);
            Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
        });
        AssertReads("DI 16/DQ 16", "CPU 1511C-1 PN");
    }

    public static Dictionary<string, object?> ReadMixedOwnerAddress()
    {
        var fixture = new HardwareSlotResolutionTests();
        fixture.Register(fixture.Item(fixture.cpu, "Channel", 2, "", unsupported: ["OrderNumber"], failing: "TypeName"));
        var row = Assert.Single(fixture.Read());
        fixture.AssertReads("Channel", "CPU");
        return row;
    }

    [Fact]
    public void Wrapped_not_supported_is_a_true_failure_even_when_the_slot_is_readable()
    {
        var row = ReadMixedOwnerAddress();
        Assert.Equal(new[] { "OrderNumber", "TypeName" }, Assert.IsType<string[]>(row["ownerNotRead"]));
        Assert.Equal(new[] { "OrderNumber" }, Assert.IsType<string[]>(row["ownerUnsupported"]));
        Assert.Null(row["ownerTypeName"]);
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
    }

    public static Dictionary<string, object?> ReadAmbiguousOwnerAddress(string shape)
    {
        var fixture = new HardwareSlotResolutionTests();
        var channel = fixture.Item(fixture.cpu, "Channel", 2, "");
        var read = channel.AttributeReader!;
        var denial = new UnauthorizedAccessException("Access denied");
        var refusal = new EngineeringNotSupportedException("Unsupported", shape == "nested" ? denial : null);
        if (shape == "flattened") refusal.Details = [new() { Text = denial.Message }];
        if (shape == "detail") refusal.MessageData.DetailText = denial.Message;
        if (shape == "unavailable") refusal.DetailsUnavailable = true;
        channel.AttributeReader = name =>
        {
            var value = read(name);
            return name == "OrderNumber" ? throw refusal : value;
        };
        fixture.Register(channel);
        var row = Assert.Single(fixture.Read());
        fixture.AssertReads("Channel", "CPU");
        return row;
    }

    [Theory]
    [InlineData("nested")]
    [InlineData("flattened")]
    [InlineData("detail")]
    [InlineData("unavailable")]
    public void Ambiguous_native_refusals_preserve_slot_walk_but_are_not_proof_of_unsupported_attributes(string shape)
    {
        var row = ReadAmbiguousOwnerAddress(shape);
        Assert.Equal(new[] { "OrderNumber" }, Assert.IsType<string[]>(row["ownerNotRead"]));
        Assert.Empty(Assert.IsType<string[]>(row["ownerUnsupported"]));
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal("6ES7 214-1AG40-0XB0", row["slotOrderNumber"]);
        Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
    }

    [Fact]
    public void Missing_owner_proves_no_unsupported_attributes()
    {
        controller.RegisteredAddresses.Add(new Address { Length = 8 });
        var row = Assert.Single(Read());
        Assert.Equal(new[] { "PositionNumber", "TypeIdentifier", "OrderNumber", "TypeName" }, Assert.IsType<string[]>(row["ownerNotRead"]));
        Assert.Empty(Assert.IsType<string[]>(row["ownerUnsupported"]));
        Assert.Equal("not-found", row["slotSource"]);
        AssertReads();
    }

    [Fact]
    public void Et200sp_submodule_takes_the_module_slot()
    {
        var remote = new Device { Name = "Remote" };
        project.Devices.Add(remote);
        var head = Item(remote, "IM", 0, "6ES7 155-6AU01-0BN0");
        var module = Item(head, "DI", 2, "6ES7 131-6BF01-0BA0");
        Register(Item(module, "DI 8x24VDC ST_1", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal(new[] { "Remote", "IM", "DI" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(2, row["slotPositionNumber"]);
        Assert.Equal("6ES7 131-6BF01-0BA0", row["slotOrderNumber"]);
        AssertReads("DI 8x24VDC ST_1", "DI");
        Assert.Empty(remote.Calls);
    }

    [Fact]
    public void Gsd_submodule_without_order_numbers_takes_the_head_slot()
    {
        var head = Item(station, "Head", 0, "GSD-HEAD-1");
        var module = Item(head, "Module", 1, "");
        Register(Item(module, "Channel", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal(2, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "Head" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(0, row["slotPositionNumber"]);
        Assert.Equal("GSD-HEAD-1", row["slotOrderNumber"]);
    }

    [Fact]
    public void Walk_stops_at_the_device_without_reading_it()
    {
        Register(Item(station, "Module", 2, ""));
        var row = Assert.Single(Read());
        Assert.Equal("not-found", row["slotSource"]);
        Assert.Null(row["slotDepth"]);
        Assert.Null(row["slotPath"]);
        Assert.Null(row["slotPositionNumber"]);
        Assert.Null(row["slotOrderNumber"]);
        Assert.Null(row["slotTypeName"]);
        Assert.Null(row["slotTypeIdentifier"]);
        Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
        AssertReads("Module");
    }

    [Fact]
    public void Walk_continues_past_an_unreadable_ancestor_to_the_cpu()
    {
        var module = Item(cpu, "Module", 2, "", unsupported: ["OrderNumber"]);
        Register(Item(module, "Channel", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal(2, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "CPU" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
        Assert.Equal(1, row["slotPositionNumber"]);
        Assert.Equal("6ES7 214-1AG40-0XB0", row["slotOrderNumber"]);
        Assert.Equal("CPU 1214C DC/DC/DC", row["slotTypeName"]);
        Assert.Equal("Module:CPU", row["slotTypeIdentifier"]);
        AssertReads("Channel", "Module", "CPU");
    }

    [Fact]
    public void Unreadable_order_number_on_an_ancestor_stops_the_walk_as_not_read()
    {
        var module = Item(cpu, "Module", 2, "MODULE-1", failing: "OrderNumber");
        Register(Item(module, "Channel", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("not-read", row["slotSource"]);
        Assert.Equal(1, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "CPU", "Module" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(new[] { "OrderNumber" }, Assert.IsType<string[]>(row["slotNotRead"]));
        Assert.Null(row["slotPositionNumber"]);
        Assert.Null(row["slotOrderNumber"]);
        Assert.Null(row["slotTypeName"]);
        Assert.Null(row["slotTypeIdentifier"]);
        AssertReads("Channel", "Module");
    }

    [Fact]
    public void Failed_parent_read_takes_precedence_over_an_unsupported_owner()
    {
        var module = Item(cpu, "Module", 2, "MODULE-1", failing: "OrderNumber");
        Register(Item(module, "Channel", 1, "", unsupported: ["OrderNumber", "TypeName"]));
        var row = Assert.Single(Read());
        Assert.Equal("not-read", row["slotSource"]);
        Assert.Equal(1, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "CPU", "Module" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(new[] { "OrderNumber" }, Assert.IsType<string[]>(row["slotNotRead"]));
        Assert.Equal(new[] { "OrderNumber", "TypeName" }, Assert.IsType<string[]>(row["ownerNotRead"]));
        Assert.Null(row["slotOrderNumber"]);
        AssertReads("Channel", "Module");
    }

    public static Dictionary<string, object?> ReadUnsupportedSubmoduleAddress(int modulePosition)
    {
        var fixture = new HardwareSlotResolutionTests();
        var remote = new Device { Name = "Remote" };
        fixture.project.Devices.Add(remote);
        var module = fixture.Item(remote, "DI", modulePosition, "6ES7 131-6BF01-0BA0", "DI 8x24VDC ST");
        fixture.Register(fixture.Item(module, "DI_1", 0, "", unsupported: ["OrderNumber", "TypeName"]));
        var row = Assert.Single(fixture.Read());
        fixture.AssertReads("DI_1", "DI");
        return row;
    }

    [Fact]
    public void Unreadable_submodule_attributes_do_not_hide_the_module_slot()
    {
        var row = ReadUnsupportedSubmoduleAddress(1);
        Assert.Equal(new[] { "OrderNumber", "TypeName" }, Assert.IsType<string[]>(row["ownerNotRead"]));
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Equal(1, row["slotDepth"]);
        Assert.Equal(new[] { "Remote", "DI" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(1, row["slotPositionNumber"]);
        Assert.Equal("6ES7 131-6BF01-0BA0", row["slotOrderNumber"]);
        Assert.Equal("DI 8x24VDC ST", row["slotTypeName"]);
        Assert.Equal("Module:DI", row["slotTypeIdentifier"]);
        Assert.Empty(Assert.IsType<string[]>(row["slotNotRead"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unresolved_walk_reports_the_first_unreadable_level(bool unreadableParent)
    {
        var module = Item(station, "Module", 2, "", unsupported: unreadableParent ? ["OrderNumber"] : []);
        Register(Item(module, "Channel", 1, "", unsupported: ["OrderNumber"]));
        var row = Assert.Single(Read());
        Assert.Equal("not-read", row["slotSource"]);
        Assert.Equal(0, row["slotDepth"]);
        Assert.Equal(new[] { "Station", "Module", "Channel" }, Assert.IsType<string[]>(row["slotPath"]));
        Assert.Equal(new[] { "OrderNumber" }, Assert.IsType<string[]>(row["slotNotRead"]));
        Assert.Null(row["slotPositionNumber"]);
        Assert.Null(row["slotOrderNumber"]);
        Assert.Null(row["slotTypeName"]);
        Assert.Null(row["slotTypeIdentifier"]);
        AssertReads("Channel", "Module");
    }

    [Fact]
    public void Unreadable_position_on_the_slot_item_keeps_its_order_number()
    {
        var module = Item(station, "DI", 2, "6ES7 131-6BF01-0BA0", failing: "PositionNumber");
        Register(Item(module, "Channel", 1, ""));
        var row = Assert.Single(Read());
        Assert.Equal("ancestor", row["slotSource"]);
        Assert.Null(row["slotPositionNumber"]);
        Assert.Equal("6ES7 131-6BF01-0BA0", row["slotOrderNumber"]);
        Assert.Equal(new[] { "PositionNumber" }, Assert.IsType<string[]>(row["slotNotRead"]));
    }

    [Fact]
    public void Walk_is_bounded_by_the_maximum_depth()
    {
        var item = Item(station, "Level 1", 1, "");
        for (int level = 2; level <= 10; level++) item = Item(item, "Level " + level, 1, "");
        Register(item);
        var row = Assert.Single(Read());
        Assert.Equal("not-found", row["slotSource"]);
        AssertReads(Enumerable.Range(3, 8).Reverse().Select(i => "Level " + i).ToArray());
    }

    [Fact]
    public void Shared_items_are_read_once_per_call()
    {
        var head = Item(station, "Head", 0, "GSD-HEAD-1");
        for (int i = 0; i < 2; i++)
        {
            var submodule = Item(head, "Channel " + i, i, "");
            Register(submodule, AddressIoType.Input, i);
            Register(submodule, AddressIoType.Output, i);
        }
        for (int call = 0; call < 2; call++)
        {
            reads.Clear();
            var rows = Read();
            Assert.Equal(4, rows.Length);
            Assert.All(rows, row => Assert.Equal("GSD-HEAD-1", row["slotOrderNumber"]));
            AssertReads("Channel 0", "Head", "Channel 1");
        }
    }
}
