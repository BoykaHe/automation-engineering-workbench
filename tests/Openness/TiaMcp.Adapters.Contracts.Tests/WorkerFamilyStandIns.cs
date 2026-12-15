using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;
using TiaMcp.Adapters.Native.Plc;

namespace Siemens.Engineering
{
    public sealed class EngineeringException : Exception
    {
        public EngineeringException(string message, Exception? inner = null) : base(message, inner) { }
        public ExceptionMessageData MessageData { get; } = new();
        public ExceptionMessageData[] DetailMessageData { get; set; } = Array.Empty<ExceptionMessageData>();
    }
    public sealed class ExceptionMessageData
    {
        public string Text { get; set; } = "native message";
        public string DetailText { get; set; } = "native detail";
    }
    public sealed class MultilingualText { }
}
namespace Siemens.Engineering.SW { public sealed class PlcSoftware {
        public TechnologicalObjects.TechnologicalInstanceDBGroup TechnologicalObjectGroup { get; } = new();
        public Blocks.PlcBlockGroup BlockGroup { get; } = new();
        public Types.PlcTypeGroup TypeGroup { get; } = new();
        public Tags.PlcTagTableGroup TagTableGroup { get; } = new();
        public Units.PlcUnitProvider UnitProvider { get; } = new();
        public T? GetService<T>() where T : class => UnitProvider as T;
        public string Name => "PLC";
    } }
namespace Siemens.Engineering.SW.Blocks
{
    public sealed class PlcBlockGroup
    {
        public string Name { get; set; } = "root";
        public PlcBlockGroup? Parent { get; set; }
        public HW.NativeNamedList<PlcBlockGroup> Groups { get; } = new();
        public PlcBlockComposition Blocks { get; } = new();
        public HW.NativeNamedList<PlcBlockGroup> SystemBlockGroups { get; } = new();
        public PlcBlockGroup()
        {
            Groups.CreateFactory = name => {
                if (name == "C") throw new InvalidOperationException("Third group refused.");
                return new PlcBlockGroup { Name = name, Parent = this };
            };
        }
        public void Delete() => Parent!.Groups.Remove(this);
    }
}
namespace Siemens.Engineering.HW
{
    public enum DeviceItemClassifications { None, CPU }
    public sealed class DeviceItem : HardwareObject
    {
        private int position;
        internal Exception? PositionFailure;
        public int PositionNumber { get => PositionFailure != null ? Raise<int>(PositionFailure) : position; set => position = value; }
        public bool IsPlugged { get; set; }
        public bool IsBuiltIn { get; set; }
        public DeviceItemClassifications Classification { get; set; }
        public string TypeIdentifier { get; set; } = "";
        public List<Address> Addresses { get; } = new();
        public ChannelComposition Channels { get; } = new();
        internal int ChangeTypeCalls;
        internal Action<string>? ChangingType;
        internal Func<string, object>? AttributeReader;
        public void ChangeType(string typeIdentifier) { ChangeTypeCalls++; ChangingType?.Invoke(typeIdentifier); }
        public override object GetAttribute(string name) => AttributeReader?.Invoke(name) ?? base.GetAttribute(name);
    }
}
namespace Siemens.Engineering.Online
{
    public enum OnlineState { Offline, Online, Unknown }
    public sealed class OnlineProvider { public OnlineState State { get; set; } }
}
namespace TiaMcp.Logic.ModelContextProtocol
{
    public static class ResponseClock { public static DateTime Now => new(2026, 10, 14, 12, 0, 0); }
}
namespace TiaMcp.Adapters.Native.Plc { }
namespace TiaMcp.Adapters.Native.Hmi
{
    public static class HmiReadSafety
    {
        public static bool ConnectionUnavailable(Exception error) => HmiReadPolicy.ConnectionUnavailable(error);
        public static bool DisposedObjectOnly(Exception error) => HmiReadPolicy.DisposedObjectOnly(error);
    }

    public static class HmiReadTrace
    {
        public static readonly List<(string Path, string Row)> Lines = new();
        public static void WriteLine(string path, string row) => Lines.Add((path, row));
    }
    public static class HmiExactAccess
    {
        public static object Screen(object software, string screen) => (software, screen);
    }
    // Types named by the HMI facade members the linked engine forwarders reach (the real ones are not linked here).
    internal sealed class MigrationPages : IDisposable { public void Dispose() { } }
    internal sealed class UnifiedHmiPlcPartnerInfo { }
    public static class UnifiedScriptAccess
    {
        public static object Resolve(Func<string, object> resolve, string path, string software, bool collection)
            => (resolve(software), path, collection);
    }
}
namespace TiaMcp.Adapters
{
    public sealed partial class AdapterRoot
    {
        internal Exception? NetworkLeaseError;
        public readonly List<string> FamilyCalls = new();
        public int HardwareEditAccessCalls { get; set; }
        public readonly object FamilyObject = new Siemens.Engineering.HW.Device();
        public readonly Siemens.Engineering.SW.PlcSoftware FamilyPlc = new();
        public readonly Siemens.Engineering.HW.DeviceItem FamilyItem = new();
        public readonly Siemens.Engineering.Online.OnlineProvider FamilyProvider = new();
        public bool MissingProvider { get; set; }
        // Opt-in for WorkerFamilyCallbackTests only: the shared session records hardware lookups and answers the family object.
        public bool RecordFamilyHardware { get; set; }
        public Exception? FamilyReadError { get; set; }
        public int ExportFailures { get; internal set; }
        public bool OrganisationSessionConfigured => PlcOrganisation.EngineeringPlcOrganisationSession != null;
        public void ReleaseFamilyState() => sessionContext.ResetObservers();
        public bool HasSessionObserversForTest => sessionContext.HasObservers;
        internal OpennessSessionContext SessionContextForTest => sessionContext;
        public void AddSessionObserverForTest(Action reset) => sessionContext.AddObserver(new SessionResetObserver(reset));
        public IDisposable? UnifiedPagesForTest { get => domains.Hmi.unifiedPages; set => domains.Hmi.unifiedPages = value; }
        public string HmiTokenGenerationForTest => domains.Hmi._hmiTokenGeneration;
        public string? ReflectionLookupPathsForTest => domains.EngineeringServices.reflectionLookupPaths;

        internal IEnumerable<(string Path, Siemens.Engineering.SW.PlcSoftware Value)> Plcs()
        { FamilyCalls.Add("plcs"); return new[] { ("PLC", FamilyPlc) }; }
        internal sealed class SoftwareContainer
        {
            public object Software { get; }
            public SoftwareContainer(object software) => Software = software;
        }
    }
    // ARCH-4D-5b (recipe R3): the device lookups the linked AdapterRoot.WorkerFamilyCallbacks.cs and the moved hardware files call live on the
    // hardware device facade, as in production; they moved here from the engine stand-in above (class header rename) and record into
    // its fixture state.
    public sealed partial class HardwareDeviceOperations
    {
        private List<string> FamilyCalls => domains.Root.FamilyCalls;
        private object FamilyObject => domains.Root.FamilyObject;
        private Siemens.Engineering.HW.DeviceItem FamilyItem => domains.Root.FamilyItem;
        internal Siemens.Engineering.HW.Device HardwareLegacyDevice(string path) { FamilyCalls.Add("device:" + path);
            return (Siemens.Engineering.HW.Device)FamilyObject; }
        internal Siemens.Engineering.HW.DeviceItem HardwareLegacyItem(string path) { FamilyCalls.Add("item:" + path); return FamilyItem; }
    }
    // Stand-in for the HMI facade (ARCH-4C-3 moved HmiWorker.cs, UnifiedHmiWorker.cs, UnifiedWorker*.cs and UnifiedHmiHardware.cs into
    // HmiOperations; this project links none of them). It holds the members that moved off the engine stand-in, which the linked
    // AdapterRoot.WorkerFamilyCallbacks.cs, AdapterRoot.WorkerSession.cs, AdapterRoot.ProjectSelection.cs and the linked per-request sessions
    // reach through domains.Hmi.
    public sealed partial class HmiOperations
    {
        private readonly AdapterDomains domains;
        internal HmiOperations(AdapterDomains domains) => this.domains = domains;
        public Func<string, Siemens.Engineering.HW.DeviceItem?>? ResolveUnifiedHmiDeviceItem { get; set; }
        public Func<string, Dictionary<string, object?>, string>? HmiContentToken { get; set; }
        public Func<object?>? HmiBindingIdentity { get; set; }
        internal IDisposable? unifiedPages;
        internal string _hmiTokenGeneration = "fixture-start";
        internal static object DefaultHmiSoftware(IPlcOrganisationSession session, string path) => session.GetSoftwareContainer(path).Software;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // Same body as src/Openness/Adapters/Native/Hmi/UnifiedHmiHardware.cs (pinned by EngineDomainSplitSources).
        internal string DefaultUnifiedHmiToken(string scope, Dictionary<string, object?> content)
            => HmiContentTokenPolicy.Compute(_hmiTokenGeneration, scope, content, EngineeringPlcSession.SerializeEvidence);
        // Same statements, in the same order, as src/Openness/Adapters/Native/Hmi/HmiOperations.Ports.cs (pinned by EngineDomainSplitSources).
        internal void ResetReadFaultAndToken()
        {
            domains.Steps.hmiReadFault = null;
            _hmiTokenGeneration = Guid.NewGuid().ToString("N");
        }
        // The seed-import stand-in moved here from the engine stand-in; it records on the engine as before.
        public HmiReply ExecuteHmi(HmiRequest request, bool dryRun) {
            var engine = domains.Root;
            engine.LastHmiRequest = request; engine.LastHmiDryRun = dryRun;
            return new HmiReply { Failure = engine.HmiFailure, Value = new HmiImportBatch {
                Imported = new List<string> { "imported" }, Failed = new List<HmiImportFailure> { new() { Path = "failed", Error = "fixture" } } } };
        }
        // Reached only through the per-request sessions (not linked here); no test here calls them.
        internal object HmiLibraryFolder(object library, string path, string root) => throw new NotSupportedException();
        internal Func<Type, string, Dictionary<string, object?>?>? UnifiedPropertyAdmission => throw new NotSupportedException();
        internal Siemens.Engineering.HW.DeviceItem? UnifiedHmiDeviceItem(string path) => throw new NotSupportedException();
        internal void FillUnifiedHmiPartnerNetworkInfo(Siemens.Engineering.HW.DeviceItem root, UnifiedHmiPlcPartnerInfo info)
            => throw new NotSupportedException();
        internal IPlcOrganisationSession UnifiedPlcSession => throw new NotSupportedException();
        internal object? UnifiedReadFault => throw new NotSupportedException();
        internal MigrationPages UnifiedPages => throw new NotSupportedException();
    }
    // Stand-in for the Teamcenter half of the version-control facade (src/Openness/Adapters/Native/Collaboration/VersionControlOperations.Teamcenter.cs, not linked
    // here): the session-reset observer that the linked AdapterRoot.WorkerFamilyCallbacks.cs registers drops the cached Teamcenter adapter.
    public sealed partial class VersionControlOperations
    {
        internal object? teamcenter;
        internal void ResetTeamcenter() => teamcenter = null;
    }
    // Stand-in for the SiVArc/Startdrive/DCC facade (ARCH-4C-4 moved OptionalWorker.cs into OptionalEngineeringOperations; this project
    // does not link it). OptionalLibraryKind moved here from the engine stand-in, which the linked AdapterRoot.WorkerFamilyCallbacks.cs now
    // qualifies; the helpers are reached only through the per-request sessions (not linked here), and no test here calls them.
    public sealed partial class OptionalEngineeringOperations
    {
        internal OptionalEngineeringOperations(AdapterDomains domains) { }
        public static string OptionalLibraryKind(object value) => "option:" + value;
        internal object OptionalHmiScreen(string software, string screen) => throw new NotSupportedException();
        internal Siemens.Engineering.Library.Types.LibraryType OptionalLibraryType(object library, string path) => throw new NotSupportedException();
        internal Siemens.Engineering.Library.Types.LibraryTypeVersion OptionalTypeVersion(Siemens.Engineering.Library.Types.LibraryType type,
            string version) => throw new NotSupportedException();
        internal string OptionalLibraryPath(object value, string root) => throw new NotSupportedException();
        internal object? OptionalMultilingual(Siemens.Engineering.MultilingualText text) => throw new NotSupportedException();
        internal object OptionalTechnology(string software, string path, bool writing) => throw new NotSupportedException();
    }
    internal sealed partial class PlcSessionPort : IPlcOrganisationSession
    {
        private readonly AdapterRoot _engine;
        private readonly AdapterDomains domains;
        private AdapterRoot engine => _engine;
        // ARCH-4D-5c: takes the shared domains, as in production; the fixture state stays on the engine stand-in.
        public PlcSessionPort(AdapterDomains domains) { this.domains = domains; _engine = domains.Root; }
        private static object? TryGetEngineeringAttribute(object owner, string attributeName)
            => AdapterRoot.TryGetEngineeringAttribute(owner, attributeName);
        public object GetBlock(string software, string block)
        { _engine.FamilyCalls.Add("block:" + software + ":" + block); return _engine.FamilyObject; }
        public AdapterRoot.SoftwareContainer ReadContainer(string path)
        {
            _engine.FamilyCalls.Add("container:" + path);
            if (_engine.FamilyReadError != null) throw _engine.FamilyReadError;
            return new AdapterRoot.SoftwareContainer(_engine.FamilyObject);
        }
        public AdapterRoot.SoftwareContainer GetSoftwareContainer(string path)
            => (AdapterRoot.SoftwareContainer)_engine.HardwareNetwork.ResolveEngineeringSoftwareContainer!(path)!;
        // ARCH-4D-5c: every fixture gets the production path (HardwareDevice.ExactHardware, which refuses without a bound project), as
        // the linked SecuritySession sees it through domains.PlcSession (DeviceUsers, WriteRefusal, SecurityPort, HardwareWriteFailure
        // and the other security tests). Only the WorkerFamilyCallbackTests fixture opts in to recording the call and answering the
        // family object, which Every_family_binding_uses_the_same_adapter_and_preserves_arguments asserts.
        public Siemens.Engineering.HW.HardwareObject ExactEngineeringHardware(string[] devices, string[] items)
        {
            if (!_engine.RecordFamilyHardware) return _engine.HardwareDevice.ExactHardware(devices, items);
            _engine.FamilyCalls.Add("hardware:" + string.Join("/", devices) + ":" + string.Join("/", items));
            return (Siemens.Engineering.HW.HardwareObject)_engine.FamilyObject;
        }
        public string SerializeEvidence(Dictionary<string, object?> evidence) => JsonSerializer.Serialize(evidence);
        public bool IsProjectNull() => _engine.HardwareDevice.HardwareProjectMissing();
        public IDisposable AcquireHmiEditAccess()
        {
            _engine.HardwareEditAccessCalls++;
            if (_engine.NetworkLeaseError != null) throw _engine.NetworkLeaseError;
            return new System.IO.MemoryStream();
        }
        public void RecordExportFailure(Exception error) => _engine.ExportFailures++;
        public void LogEngineeringFailure(Exception error, string message) => _engine.FamilyCalls.Add("log:" + message);
        public string GetPlcBlockGroupPath(Siemens.Engineering.SW.Blocks.PlcBlockGroup group) => "Folder/Subfolder";
        public Siemens.Engineering.SW.PlcSoftware ExactPlcForEngineering(string path, bool writing)
        { _engine.FamilyCalls.Add("plc:" + path + ":" + writing); return _engine.FamilyPlc; }
        public T? ResolvePlcService<T>(string path, Siemens.Engineering.SW.PlcSoftware software) where T : class
        { _engine.FamilyCalls.Add("service:" + path); return _engine.MissingProvider ? null : _engine.FamilyProvider as T; }
    }
}
namespace TiaMcp.Adapters.Native.Plc
{
    // The members the linked step runners and engine partials call on the shared PLC session.
    internal interface IPlcOrganisationSession
    {
        public bool IsProjectNull();
        public Siemens.Engineering.HW.HardwareObject ExactEngineeringHardware(string[] devicePath, string[] itemPath);
        public IDisposable AcquireHmiEditAccess();
        public void RecordExportFailure(Exception error);
        public AdapterRoot.SoftwareContainer GetSoftwareContainer(string path);
        public string SerializeEvidence(Dictionary<string, object?> evidence);
        public Siemens.Engineering.SW.PlcSoftware ExactPlcForEngineering(string path, bool writing);
        public T? ResolvePlcService<T>(string path, Siemens.Engineering.SW.PlcSoftware software) where T : class;
    }
}
