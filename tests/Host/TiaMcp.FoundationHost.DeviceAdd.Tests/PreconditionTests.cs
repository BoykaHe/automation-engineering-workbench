using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using Xunit;

namespace TiaMcp.FoundationHost.DeviceAdd.Tests;

public sealed class PreconditionTests
{
    public static IEnumerable<object[]> IdentityChanges()
        => new[] { "18", "19", "20", "21" }.SelectMany(release => new[] { "pid", "start", "path", "epoch" }
            .Select(field => new object[] { release, field }));

    [Theory, MemberData(nameof(IdentityChanges))]
    public void Device_creation_refuses_changed_identity_before_catalog_or_creation(string release, string field)
    {
        var engine = new AdapterRoot { ReleaseKey = release };
        var original = engine.SharedHardwareCandidateIdentity!;
        int reads = 0;
        engine.SharedHardwareCandidateIdentity = path => {
            var identity = original(path);
            if (++reads > 1)
            {
                if (field == "pid") identity.ProcessId++;
                if (field == "start") identity.ProcessStartUtc = identity.ProcessStartUtc!.Value.AddTicks(1);
                if (field == "path") identity.ProjectFile = @"C:\Other\Other.ap19";
                if (field == "epoch") identity.BindingEpoch++;
            }
            return identity;
        };
        var error = Assert.Throws<AdapterPreconditionException>(() => engine.HardwareDevice.AddDeviceWithFallback("6ES7 513-1AM03-0AB0", "V1", "PLC_2"));
        Assert.Equal("device-create-preflight", error.ParamName);
        Assert.False(error.IsArgument);
        Assert.Contains("Exact device-creation binding changed", Assert.IsType<InvalidOperationException>(error.InnerException).Message);
        Assert.Equal(0, engine.AttachedPortal.HardwareCatalog.Calls);
        Assert.Equal(0, engine.BoundProject.Devices.Calls);
    }

    [Theory]
    [InlineData("18"), InlineData("19"), InlineData("20"), InlineData("21")]
    public void A_new_binding_epoch_invalidates_the_previous_device_preview(string release)
    {
        var engine = new AdapterRoot { ReleaseKey = release };
        long epoch = 1;
        var original = engine.SharedHardwareCandidateIdentity!;
        engine.SharedHardwareCandidateIdentity = path => { var identity = original(path); identity.BindingEpoch = epoch; return identity; };
        engine.AttachedPortal.HardwareCatalog.Rows.Add(new PlcHardwareCatalogCandidate {
            TypeIdentifier = "OrderNumber:6ES7 513-1AM03-0AB0/V1", ArticleNumber = "6ES7 513-1AM03-0AB0", Version = "V1" });
        var preview = engine.HardwareDevice.AddDeviceWithFallback("6ES7 513-1AM03-0AB0", "V1", "PLC_2");
        epoch++;
        var error = Assert.Throws<AdapterPreconditionException>(() => engine.HardwareDevice.AddDeviceWithFallback("6ES7 513-1AM03-0AB0", "V1", "PLC_2",
            dryRun: false, expectedPlanHash: preview.PlanHash, confirm: true, expectedProjectFile: engine.BoundProject.Path.FullName));
        Assert.Equal("expectedPlanHash", error.ParamName);
        Assert.Equal(0, engine.BoundProject.Devices.Calls);
    }

    [Theory]
    [InlineData("18"), InlineData("19"), InlineData("20"), InlineData("21")]
    public void Ordinary_attached_and_local_sessions_share_device_creation_admission(string release)
    {
        foreach (bool local in new[] { false, true })
        {
            var engine = new AdapterRoot { ReleaseKey = release };
            engine.lifecycle.IsLocalSession = local;
            engine.AttachedPortal.HardwareCatalog.Rows.Add(new PlcHardwareCatalogCandidate {
                TypeIdentifier = "OrderNumber:6ES7 513-1AM03-0AB0/V1", ArticleNumber = "6ES7 513-1AM03-0AB0", Version = "V1" });
            var preview = engine.HardwareDevice.AddDeviceWithFallback("6ES7 513-1AM03-0AB0", "V1", "PLC_2");
            Assert.False(preview.Attempted);
            Assert.Equal(0, engine.BoundProject.Devices.Calls);
            var result = engine.HardwareDevice.AddDeviceWithFallback("6ES7 513-1AM03-0AB0", "V1", "PLC_2", dryRun: false,
                expectedPlanHash: preview.PlanHash, confirm: true, expectedProjectFile: engine.BoundProject.Path.FullName);
            Assert.True(result.Executed);
            Assert.Equal(1, engine.BoundProject.Devices.Calls);
        }
    }

    // V21.1 machine, 2026-12-15 (calls 112, 134, 157): the reply ended at the first line. Openness keeps the reason below it, in its
    // detail data or in the inner exception; all three reach the refusal on one line, followed by what was verified.
    [Theory, InlineData("message"), InlineData("detail"), InlineData("inner")]
    public void A_refused_create_keeps_the_reason_that_openness_gives(string place)
    {
        const string call = "Error when calling method 'CreateWithItem' of type 'Siemens.Engineering.HW.DeviceComposition'.",
            reason = "The device cannot be added.";
        var engine = new AdapterRoot { ReleaseKey = "21.1" };
        engine.AttachedPortal.HardwareCatalog.Rows.Add(new PlcHardwareCatalogCandidate {
            TypeIdentifier = "OrderNumber:6ES7 513-1AM03-0AB0/V3.1", ArticleNumber = "6ES7 513-1AM03-0AB0", Version = "V3.1" });
        var preview = engine.HardwareDevice.AddDeviceWithFallback("6ES7 513-1AM03-0AB0", "V3.1", "PLC_1");
        var native = new Siemens.Engineering.EngineeringException(place == "message" ? call + "\r\n\r\n" + reason : call,
            place == "inner" ? new InvalidOperationException(reason) : null);
        if (place == "detail") native.DetailMessageData.Add(new() { Text = reason });
        engine.BoundProject.Devices.BeforeCreate = () => throw native;
        var refusal = Assert.Throws<AdapterPreconditionException>(() => engine.HardwareDevice.AddDeviceWithFallback("6ES7 513-1AM03-0AB0", "V3.1", "PLC_1",
            dryRun: false, expectedPlanHash: preview.PlanHash, confirm: true, expectedProjectFile: engine.BoundProject.Path.FullName));
        Assert.Contains(reason, refusal.Message.Split('\r', '\n')[0]);
        Assert.Contains("No device was created (device inventory unchanged)", refusal.Message.Split('\r', '\n')[0]);
        Assert.Equal(true, refusal.Data["verifiedAbsent"]);
        Assert.Equal(1, engine.BoundProject.Devices.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Structured_preflight_rejections_keep_their_identity_message_and_argument_kind(bool argument)
    {
        var rejection = new AdapterPreconditionException("Preserved rejection.", "deviceName", argument);
        var request = new PlcDeviceAddRequest
        {
            Release = "19", Project = @"C:\Test\Test.ap19", RootIdentity = "root", ProcessId = 42,
            PreferredMlfb = "6ES7 513-1AM03-0AB0", PreferredVersion = "V1", Name = "PLC_2",
        };
        int catalogs = 0;
        int creates = 0;
        var actual = Assert.Throws<AdapterPreconditionException>(() => PlcDeviceAddPolicy.Run(request,
            () => { catalogs++; return []; }, () => [], () => throw rejection,
            (_, _) => { creates++; return new PlcDeviceAddItem(); }));
        Assert.Same(rejection, actual);
        Assert.Equal(rejection.Message, actual.Message);
        Assert.Equal(argument, actual.IsArgument);
        Assert.Equal(0, catalogs);
        Assert.Equal(0, creates);
    }
}
