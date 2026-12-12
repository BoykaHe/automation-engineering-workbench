namespace Siemens.Engineering
{
    public class ProjectBase {public HW.DeviceComposition Devices { get; }=new();}
}
namespace Siemens.Engineering.HW
{
    public class Device { public string Name="";public object? Parent;public List<DeviceItem> DeviceItems=new(); }
    public partial class DeviceItem { public string Name=""; public List<DeviceItem> DeviceItems=new(); public List<DeviceItem> Items=new(); }
    public class DeviceComposition : List<Device>
    {
        public object? Owner;public int Calls;public bool ThrowAfterCreate; public Action? BeforeCreate;
        public Device CreateWithItem(string typeIdentifier,string name,string deviceName)
        {
            Calls++;BeforeCreate?.Invoke();var d=new Device{Name=deviceName,Parent=Owner};Add(d);
            if(ThrowAfterCreate)throw new InvalidOperationException("native failure after addition");return d;
        }
    }
    public class DeviceGroup {public string Name="Group";public object? Parent;public DeviceComposition Devices=new();public DeviceGroup(){Devices.Owner=this;} }
    public class DeviceUserGroup : DeviceGroup {public List<DeviceUserGroup> Groups=new();}
    public class DeviceSystemGroup : DeviceGroup { }
}
namespace TiaMcp.Adapters
{
    public class FakeProject : Siemens.Engineering.ProjectBase
    {
        public FakePath Path=new();
        public List<Siemens.Engineering.HW.DeviceUserGroup> DeviceGroups=new();
        public Siemens.Engineering.HW.DeviceSystemGroup UngroupedDevicesGroup=new();
        public FakeProject(){Devices.Owner=this;UngroupedDevicesGroup.Parent=this;}
    }
    public class FakePath {public string FullName=@"C:\Test\Test.ap19";}
    public class FakePortal {public FakeCatalog HardwareCatalog=new();}
    // Matches: the rows a Find filter returns (default every row); Filters records each Find filter in order.
    public class FakeCatalog {public List<PlcHardwareCatalogCandidate> Rows=new();public int Calls;public List<string> Filters=new();
        public Func<string,PlcHardwareCatalogCandidate,bool>? Matches;
        public IEnumerable<Siemens.Engineering.HW.HardwareCatalog.CatalogEntry> Find(string q){Calls++;Filters.Add(q);
            return Rows.Where(row=>Matches==null||Matches(q,row)).Select(row=>new Siemens.Engineering.HW.HardwareCatalog.CatalogEntry(row));}}
    public class FakeLifecycle {public bool IsLocalSession=true;public int? ProcessId=42;}
    internal static class PlcLifecyclePolicy {internal static void RequireLocalSessionExecution(bool local,bool unused){if(!local)throw new InvalidOperationException("local required");}}
    public sealed partial class AdapterRoot
    {
        public string ReleaseKey="19";public FakeProject BoundProject=new();public FakePortal AttachedPortal=new();public FakeLifecycle lifecycle=new();public bool Bound=true;
        public bool WorkerSessionBindingConfigured=true;
        internal FakeProject Project()=>Bound?BoundProject:throw new InvalidOperationException("explicit project required");
        internal FakePortal Portal()=>AttachedPortal;
        public Func<Func<string>,TiaMcp.Adapters.Contracts.Candidates.CandidateIdentity>? SharedHardwareCandidateIdentity;
        public AdapterRoot() { SharedHardwareCandidateIdentity = path => new(lifecycle.ProcessId,
            new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero),path(),1); }
        internal TiaMcp.Adapters.Contracts.Candidates.CandidateIdentity DeviceCreationBindingIdentity(Func<string> path)
            => (SharedHardwareCandidateIdentity ?? throw new InvalidOperationException("Exact device-creation binding is unavailable."))(path);
        internal void RequireHardwareCatalogBinding() { if(!Bound) throw new TiaMcp.Adapters.Contracts.AdapterPreconditionException(
            "Hardware catalog tools require ConnectPortal followed by AttachOpenProject first.","session",false); }
        internal void RequireProjectIdentity(string path)=>MutationIdentityPolicy.RequireSameProject(path,Project().Path.FullName);
        // ARCH-4D-5a: the device facade that PlcDeviceAdd.cs moved into, built once per engine like the production property.
        private HardwareDeviceOperations? hardwareDevice;
        public HardwareDeviceOperations HardwareDevice => hardwareDevice ??= new HardwareDeviceOperations(this);
    }
    // Stand-in port shims of the device facade (ARCH-4D-5a moved PlcDeviceAdd.cs into HardwareDeviceOperations, recipe R3). They
    // answer from the engine stand-in above as before; the engine members they reach became internal (access only).
    public sealed partial class HardwareDeviceOperations
    {
        private readonly AdapterRoot engine;
        internal HardwareDeviceOperations(AdapterRoot engine) => this.engine = engine;
        private string ReleaseKey => engine.ReleaseKey;
        private FakeLifecycle lifecycle => engine.lifecycle;
        private bool WorkerSessionBindingConfigured => engine.WorkerSessionBindingConfigured;
        private FakeProject Project() => engine.Project();
        private FakePortal Portal() => engine.Portal();
        private TiaMcp.Adapters.Contracts.Candidates.CandidateIdentity DeviceCreationBindingIdentity(Func<string> path)
            => engine.DeviceCreationBindingIdentity(path);
        private void RequireHardwareCatalogBinding() => engine.RequireHardwareCatalogBinding();
        private void RequireProjectIdentity(string path) => engine.RequireProjectIdentity(path);
    }
}
namespace Siemens.Engineering.HW.HardwareCatalog
{
    public sealed class CatalogEntry
    {
        private readonly TiaMcp.Adapters.PlcHardwareCatalogCandidate row;
        public CatalogEntry(TiaMcp.Adapters.PlcHardwareCatalogCandidate row) { this.row=row; }
        public string ArticleNumber => row.ArticleNumber!;
        public string CatalogPath => row.CatalogPath!;
        public string Description => row.Description!;
        public string TypeIdentifier => row.TypeIdentifier!;
        public string TypeIdentifierNormalized => row.TypeIdentifierNormalized!;
        public string TypeName => row.TypeName!;
        public string Version => row.Version!;
    }
}
