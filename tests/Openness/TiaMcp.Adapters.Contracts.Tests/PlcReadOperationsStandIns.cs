namespace TiaMcp.Adapters
{
    // Stand-in for the PLC read facade (ARCH-4D-1 moved PlcNativeReadContracts.cs, PlcNativeSoftwareRead.cs, PlcSupplementaryRead.cs,
    // PlcOfflineChecks.cs and the navigation part of the former PlcFoundationEngine.Software.cs into PlcReadOperations; this project links none
    // of them). Since ARCH-4D-5c the linked engine partials, AdapterRoot.WorkerFamilyCallbacks.cs, AdapterRoot.WorkerSession.cs and
    // PlcSessionPort.Services.cs reach ReadSelection, Plcs, ReadProjectTree and ReadAttributes through domains.PlcRead, as in production;
    // the instance members answer from the engine stand-in's fixture state, and ReadAttributes moved here from it (class header rename).
    public sealed partial class PlcReadOperations
    {
        private readonly AdapterDomains domains;
        internal PlcReadOperations(AdapterDomains domains) => this.domains = domains;
        internal (Siemens.Engineering.SW.PlcSoftware Value, string ExactPath, string Device, object Context, object DeviceContext) ReadSelection(
            string name) => domains.Root.ReadSelection(name);
        internal IEnumerable<(string Path, Siemens.Engineering.SW.PlcSoftware Value)> Plcs() => domains.Root.Plcs();
        internal string ReadProjectTree() => domains.Root.ReadProjectTree();
        internal static PlcAttributeValue[] ReadAttributes(Siemens.Engineering.Project value) => Array.Empty<PlcAttributeValue>();
    }
}
