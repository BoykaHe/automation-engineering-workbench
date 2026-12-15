using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using TiaMcp.Adapters.Native.Hardware;
using TiaMcp.Adapters.Native.Security;
using TiaMcp.Adapters.Native.Optional;
using TiaMcp.Adapters.Reflection;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

public sealed class DeviceReadbackEvidenceTests
{
    private static PlcSoftwareException Ambiguity()
    {
        var matches = new[] { new Device { Name = "PLC" }, new Device { Name = "PLC" } };
        return Assert.Throws<PlcSoftwareException>(() => ProjectDeviceWalk.ResolveDevice(matches, null, null, ["PLC"], legacyText: false));
    }

    [Fact]
    public void PlugNew_marks_only_the_lookup_after_insertion()
    {
        var fixture = HardwareWriteFailureTests.NativeFixture();
        var device = fixture.Project.Devices.Single();
        var error = Ambiguity();
        bool inserted = false;
        device.Plugging = () => { inserted = true; return new DeviceItem { Name = "Module" }; };
        fixture.Engine.HardwareDevice.ResolveEngineeringDevice = _ => inserted ? throw error : device;
        Assert.Same(error, Assert.Throws<PlcSoftwareException>(() =>
            fixture.Engine.HardwareDevice.HardwarePlugModule("PLC", "OrderNumber:Module/V1", "", 1, "Module", false, plugOnDevice: true)));
        Assert.Equal(true, error.Data["mayHaveChanged"]);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void PlugNew_refused_by_tia_is_a_known_failure_when_the_slots_read_back_unchanged(bool inserted)
    {
        var fixture = HardwareWriteFailureTests.NativeFixture();
        var device = fixture.Project.Devices.Single();
        device.Plugging = () => {
            if (inserted) device.DeviceItems.Add(new DeviceItem { Name = "Module" });
            const string text = "Error when calling method 'PlugNew' of type 'Siemens.Engineering.HW.DeviceItemImpl'.\r\n\r\nThe module cannot be added.";
            var refusal = new global::Siemens.Engineering.EngineeringException(text, new InvalidOperationException("No valid license was found."));
            refusal.MessageData.Text = text;
            refusal.MessageData.DetailText = "";
            throw refusal;
        };
        fixture.Engine.HardwareDevice.ResolveEngineeringDevice = _ => device;
        var result = fixture.Engine.HardwareDevice.HardwarePlugModule("PLC", "OrderNumber:Module/V1", "", 1, "Module", false, plugOnDevice: true);
        Assert.Equal("PlugFailed", result.Reason);
        Assert.Equal(inserted, result.OutcomeUnknown);
        Assert.Equal(inserted, result.MayHaveChanged);
        Assert.Contains("The module cannot be added.", result.Message);
        Assert.Equal(!inserted, result.Message.Contains("No module was inserted"));
        Assert.Equal(!inserted, result.Message.Contains("TIA names a licence"));
        Assert.Equal(1, device.PlugCalls.Count(call => call.StartsWith("PlugNew:")));
    }

    // Position 65535: a Motor Module lands below the rack item, so the direct items of the station stay the same.
    [Theory, InlineData("nested"), InlineData("items"), InlineData("slots"), InlineData("child-items"), InlineData("none"),
        InlineData("unreadable-position")]
    public void PlugNew_failure_stays_unknown_without_a_complete_unchanged_readback(string change)
    {
        var fixture = HardwareWriteFailureTests.NativeFixture();
        var device = fixture.Project.Devices.Single();
        var rack = new DeviceItem { Name = "Drive axis_1", PositionNumber = 200 };
        device.DeviceItems.Add(rack);
        if (change == "items") device.ItemsFailure = new InvalidOperationException("Items unavailable.");
        if (change == "slots") device.PlugLocationsFailure = new InvalidOperationException("Slots unavailable.");
        if (change == "child-items") rack.ItemsFailure = new InvalidOperationException("Items unavailable.");
        // Some items cannot report their position; that must not cost the proof.
        if (change == "unreadable-position") rack.PositionFailure = new NotSupportedException("No position.");
        bool proven = change is "none" or "unreadable-position";
        device.Plugging = () => {
            if (change == "nested") rack.DeviceItems.Add(new DeviceItem { Name = "Motor Module", PositionNumber = 1 });
            throw new global::Siemens.Engineering.EngineeringException("Refused");
        };
        fixture.Engine.HardwareDevice.ResolveEngineeringDevice = _ => device;
        var result = fixture.Engine.HardwareDevice.HardwarePlugModule("PLC", "OrderNumber:Module/V1", "", 65535, "Motor Module", false, plugOnDevice: true);
        Assert.Equal("PlugFailed", result.Reason);
        Assert.Equal(!proven, result.OutcomeUnknown);
        Assert.Equal(!proven, result.MayHaveChanged);
        Assert.Equal(proven, result.Message.Contains("No module was inserted"));
    }

    // A read that throws can end the proxy: PlugNew must run on a host resolved again.
    [Fact]
    public void PlugNew_uses_a_fresh_host_after_a_failed_snapshot()
    {
        var fixture = HardwareWriteFailureTests.NativeFixture();
        var stale = fixture.Project.Devices.Single();
        var fresh = new Device { Name = stale.Name };
        stale.ItemsFailure = new InvalidOperationException("Disposed.");
        stale.Plugging = () => throw new InvalidOperationException("PlugNew on the stale proxy.");
        fresh.Plugging = () =>
        {
            var item = new DeviceItem { Name = "Module", PositionNumber = 1, IsPlugged = true };
            fresh.DeviceItems.Add(item);
            return item;
        };
        fixture.Engine.HardwareDevice.ResolveEngineeringDevice = _ => stale.PlugCalls.Count == 0 ? stale : fresh;
        var result = fixture.Engine.HardwareDevice.HardwarePlugModule("PLC", "OrderNumber:Module/V1", "", 1, "Module", false, plugOnDevice: true);
        Assert.True(result.Ok, result.Message);
        Assert.DoesNotContain(stale.PlugCalls, call => call.StartsWith("PlugNew:"));
    }

    [Theory, InlineData("deleteDevice"), InlineData("changeType"), InlineData("certificate"), InlineData("transferArea")]
    public void Readback_after_a_returned_hardware_write_preserves_prior_mutation(string action)
    {
        var fixture = HardwareWriteFailureTests.NativeFixture();
        var error = Ambiguity();
        void Written() => fixture.Engine.DeviceInventoryFailure = error;
        switch (action)
        {
            case "deleteDevice":
                fixture.Project.Devices.Single().Deleting = Written;
                fixture.Engine.HardwareDevice.HardwareManageHardwareObject(["PLC"], action, [], dryRun: false);
                break;
            case "changeType":
                const string identifier = "OrderNumber:6ES7 513-1AM03-0AB0/V3.0";
                fixture.Portal.HardwareCatalog.Entries.Add(new() { TypeIdentifier = identifier });
                fixture.Cpu.ChangingType = _ => Written();
                fixture.Engine.HardwareDevice.HardwareManageHardwareObject(["PLC"], action, ["CPU"], dryRun: false, typeIdentifier: identifier);
                break;
            case "certificate":
                var configuration = new CertificateManagementConfiguration();
                configuration.CertificateSupportedServices.Add(new() { Id = 1, Deleting = Written });
                fixture.Cpu.Services[typeof(CertificateManagementConfiguration)] = configuration;
                fixture.Engine.HardwareDevice.HardwareManageDeviceServiceObjects(["PLC"], ["CPU"], "certificateServices", "deleteService", "1",
                    confirmChange: true, dryRun: false);
                break;
            case "transferArea":
                var network = new NetworkInterface();
                network.MulticastableTransferAreas.Add(new() { Name = "Area", Deleting = Written });
                fixture.Cpu.Services[typeof(NetworkInterface)] = network;
                fixture.Engine.HardwareNetwork.HardwareManageTransferArea(["PLC"], ["CPU"], "delete", "multicast", "Area", confirmDelete: true, dryRun: false);
                break;
        }
        Assert.Same(error, fixture.Engine.DeviceInventoryFailure);
        Assert.Equal(true, error.Data["mayHaveChanged"]);
    }

    [Fact]
    public void Missing_device_during_change_type_verification_retains_prior_write()
    {
        var fixture = HardwareWriteFailureTests.NativeFixture();
        var error = ProjectDeviceWalk.MissingDevice([], null, null, ["PLC"]);
        const string identifier = "OrderNumber:6ES7 513-1AM03-0AB0/V3.0";
        fixture.Portal.HardwareCatalog.Entries.Add(new() { TypeIdentifier = identifier });
        fixture.Cpu.ChangingType = _ => fixture.Engine.DeviceInventoryFailure = error;
        var reply = fixture.Engine.HardwareDevice.HardwareManageHardwareObject(["PLC"], "changeType", ["CPU"], dryRun: false, typeIdentifier: identifier);
        Assert.Equal(true, error.Data["mayHaveChanged"]);
        Assert.True(reply.MayHaveChanged);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Port_fingerprint_marks_a_refused_source_or_partner_readback(bool partnerMissing)
    {
        var fixture = HardwareWriteFailureTests.NativeFixture();
        var device = fixture.Project.Devices.Single();
        var partnerDevice = new Device { Name = "Other" };
        var partner = new DeviceItem { Name = "P2", Parent = partnerDevice };
        fixture.Project.Devices.Add(partnerDevice); partnerDevice.DeviceItems.Add(partner);
        var sourcePort = new NetworkPort { OwnedBy = fixture.Cpu };
        var partnerPort = new NetworkPort { OwnedBy = partner };
        fixture.Cpu.Services[typeof(NetworkPort)] = sourcePort;
        partner.Services[typeof(NetworkPort)] = partnerPort;
        var error = Ambiguity();
        int lookups = 0;
        sourcePort.Connecting = _ => {
            fixture.Project.OnReadDevices = () => {
                if (++lookups == (partnerMissing ? 2 : 1)) throw error;
            };
            throw new InvalidOperationException("Connection refused.");
        };
        var reply = fixture.Engine.HardwareNetwork.HardwareManagePortInterconnection([device.Name], ["CPU"], "connect", [partnerDevice.Name], ["P2"],
            dryRun: false);
        Assert.True(reply.OutcomeUnknown);
        Assert.Equal(partnerMissing ? 2 : 1, lookups);
        Assert.Equal(true, error.Data["mayHaveChanged"]);
    }

    [Theory, InlineData("create", false), InlineData("create", true), InlineData("setPermissions", false), InlineData("setPermissions", true)]
    public void Device_user_verification_after_create_or_set_retains_prior_write(string action, bool returned)
    {
        var fixture = HardwareWriteFailureTests.NativeFixture("16");
        var users = new WebserverUserComposition();
        var error = Ambiguity();
        void Write()
        {
            fixture.Engine.DeviceInventoryFailure = error;
            if (!returned) throw new InvalidOperationException("Write refused.");
        }
        users.Creating = Write;
        if (action == "setPermissions") users.Add(new WebserverUser { UserName = "Operator", Set = _ => Write() });
        fixture.Cpu.Services[typeof(WebserverUserManagement)] = new WebserverUserManagement { ReadUsers = () => users };
        var request = new DeviceUserRequest { Permissions = ["ReadFiles"] };
        var service = new DeviceUsersAdapter(new SecuritySession(fixture.Engine.DomainsForTest, request.Faults), request);
        service.ManageDeviceUsers(["PLC"], ["CPU"], "webserver", action, "Operator", dryRun: false);
        Assert.Equal(true, error.Data["mayHaveChanged"]);
    }

    [Fact]
    public void Legacy_drive_telegram_readback_marks_the_resolution_after_the_write()
    {
        var error = Ambiguity();
        object Resolve() => throw error;
        Assert.Same(error, Assert.Throws<PlcSoftwareException>(() => OptionalNativeOperations.ResolveTelegrams(Resolve, afterWrite: false)));
        Assert.Equal(false, error.Data["mayHaveChanged"]);
        Assert.Same(error, Assert.Throws<PlcSoftwareException>(() => OptionalNativeOperations.ResolveTelegrams(Resolve, afterWrite: true)));
        Assert.Equal(true, error.Data["mayHaveChanged"]);
    }

    private sealed class AttributeTarget : global::Siemens.Engineering.IEngineeringObject
    {
        public object GetAttribute(string name) => "original";
        public void SetAttribute(string name, object? value) => throw new InvalidOperationException("Attribute refused.");
        public object[] GetAttributeInfos() => [new { Name = "HeaderAuthor", AccessMode = "ReadWrite" }];
    }

    [Fact]
    public void Reflection_marks_a_failed_post_SetAttribute_device_lookup()
    {
        var error = Ambiguity();
        var session = new ReflectionSession((_, _, _, _) => new AttributeTarget(), () => null, "21", (_, _, _, _) => throw error);
        var reply = new OpennessReflection(session).InvokeObject("Device", "PLC", "SetAttribute",
            [new HardwareScalar { Kind = "string", Text = "HeaderAuthor" }, new HardwareScalar { Kind = "string", Text = "new" }], allowWrite: true);
        Assert.Equal(true, reply.Meta["writeOutcomeUnknown"]);
        Assert.Equal(true, error.Data["mayHaveChanged"]);
    }
}
