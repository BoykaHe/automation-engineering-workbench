using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // Stand-in port shims of the hardware device facade (ARCH-4D-5a moved HardwareDevices.cs, .Catalog.cs, HardwareModules.cs,
    // HardwareDeviceTree.cs, HardwareObjectLocation.cs, HardwareLegacyWrites.cs, .Scalars.cs, PlcDeviceAdd.cs and
    // PlcHardwareCatalog.cs into HardwareDeviceOperations; this project links HardwareModules.cs, HardwareLegacyWrites.cs and
    // .Scalars.cs). The shims answer from the engine stand-in as before, whose members they reach became internal (access only).
    // The host callback that the linked AdapterRoot.WorkerFamilyCallbacks.cs sets moved here from the engine stand-in (class header rename).
    // ARCH-4D-5b moved HardwareServices.cs, HardwareAddressing.cs, HardwareAddressingSteps.cs and HardwareAml.cs (all linked here)
    // into the facade as well: HardwareProjectMissing, HardwareLegacyDevice, HardwareLegacyItem and the other stand-ins only they
    // call now live on this class with their bodies (HardwareWriteNativeStandIns.cs, WorkerFamilyStandIns.cs), and the shims below
    // reach the fixture state that stays on the engine stand-in, or the owner production reaches (EngineeringSteps, the hardware
    // network facade).
    public sealed partial class HardwareDeviceOperations
    {
        private readonly AdapterDomains domains;
        internal HardwareDeviceOperations(AdapterDomains domains) => this.domains = domains;
        public Func<string, object?>? ResolveEngineeringItem { get; set; }

        private void Check(bool allowDisconnected = false) { }
        private string ReleaseKey => domains.Root.ReleaseKey;
        private Siemens.Engineering.Project? project => domains.Context.Project;
        private Siemens.Engineering.TiaPortal? portal => domains.Context.Portal;
        private Siemens.Engineering.TiaPortal Portal() => domains.Root.Portal();
        private static string ExclusiveAccessText() => AdapterRoot.ExclusiveAccessText();
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        private static Dictionary<string, object?> HardwareStepMeta(DateTime? timestamp, bool success)
            => EngineeringSteps.HardwareStepMeta(timestamp, success);
        private HardwareAddressingReply RunHardwareAddressStep(string tool, Func<Dictionary<string, object?>, string> action,
            bool requiresProject = true, bool writing = true) => domains.Steps.RunHardwareAddressStep(tool, action, requiresProject, writing);
        private (Siemens.Engineering.SW.PlcSoftware Value, string ExactPath, string Device, object Context, object DeviceContext) ReadSelection(
            string name) => domains.Root.ReadSelection(name);
        private Exception? DeviceInventoryFailure => domains.Root.DeviceInventoryFailure;
        private List<(object Node, string Path)> NetworkNodes => domains.Root.NetworkNodes;
        private Siemens.Engineering.HW.Subnet HardwareExactSubnet(string subnetName) => domains.HardwareNetwork.HardwareExactSubnet(subnetName);
        private void HardwareWriteAdmission() => domains.HardwareNetwork.HardwareWriteAdmission();
        private IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
        private Siemens.Engineering.HW.HardwareObject? HardwareResolveItem(string path) => domains.Root.HardwareResolveItem(path);
        private static bool HardwareAttributeWritable(Siemens.Engineering.EngineeringAttributeInfo info) => AdapterRoot.HardwareAttributeWritable(info);
        private static string HardwareAttributeTypes(Siemens.Engineering.EngineeringAttributeInfo info) => AdapterRoot.HardwareAttributeTypes(info);
        private string HardwareExceptionDetail(Exception error) => domains.Root.HardwareExceptionDetail(error);
        private Siemens.Engineering.HW.Subnet? HardwareFindSubnet(string name) => domains.Root.HardwareFindSubnet(name);
        private bool IsIndustrialEthernetNode(object value) => domains.Root.IsIndustrialEthernetNode(value);
    }
}
