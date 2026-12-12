namespace TiaMcp.Adapters
{
    // Stand-in for the PLC exchange facade (ARCH-4D-2 moved the PLC export, import and create files into PlcExchangeOperations; this
    // project links only Plc/PlcExchangeOperations.Software.Import.cs, whose statics need no instance). Since ARCH-4D-5c the linked
    // AdapterRoot.WorkerFamilyCallbacks.cs sets the export-path callbacks through domains.PlcExchange, as in production; they moved here from the
    // engine stand-in (class header rename).
    public sealed partial class PlcExchangeOperations
    {
        internal PlcExchangeOperations(AdapterDomains domains) { }
        public Func<object, string>? EngineeringBlockGroupPath { get; set; }
        public Action<string?>? EngineeringRecordExportPath { get; set; }
    }
}
