using System;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // Stand-in for the PLC organisation facade (ARCH-4D-3 moved PlcOrganisationWorker.cs, .Outcome.cs, .Native.cs, PlcB5Worker.cs and
    // the compile partial, now PlcOrganisationOperations.Compile.cs, into PlcOrganisationOperations; this project links none of them).
    // It holds the host callbacks and the configured session that moved off the engine stand-in (class header rename), which the
    // linked AdapterRoot.WorkerFamilyCallbacks.cs and AdapterDomains.cs reach through domains.PlcOrganisation.
    public sealed partial class PlcOrganisationOperations
    {
        private readonly AdapterDomains domains;
        internal PlcOrganisationOperations(AdapterDomains domains) => this.domains = domains;
        public Func<string, Func<bool>, bool>? PlcB5AutoOffline { get; set; }
        public Func<object?, string>? PlcB5ResolvedPath { get; set; }
        public Func<string, object>? PlcB5DocumentPreflight { get; set; }
        internal PlcSessionPort? EngineeringPlcOrganisationSession;
        internal string DefaultB5ContainerPath(object? value) => value == domains.Root.FamilyObject ? "exact/path" : "";
    }
}
