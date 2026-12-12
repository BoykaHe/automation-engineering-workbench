using System;
using System.Collections.Generic;

namespace TiaMcp.Adapters
{
    // Stand-in for the online facade (src/Openness/Adapters/Native/Online/OnlineOperations.cs, ARCH-4B-3): only the two host callbacks that
    // the linked AdapterRoot.WorkerFamilyCallbacks.cs sets moved here from the engine stand-in.
    public sealed partial class OnlineOperations
    {
        internal OnlineOperations(AdapterDomains domains) { }
        public Func<List<Siemens.Engineering.SW.PlcSoftware>>? OnlinePlcs { get; set; }
        public Action<int, Exception?, string, object?[]>? OnlineLog { get; set; }
    }
}
