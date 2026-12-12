using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Adapters
{
    // Stand-in for the engineering-services facade (src/Openness/Adapters/Native/Engineering/EngineeringServicesOperations.cs and the four other
    // files moved in ARCH-4C-1). The host callbacks and lookup paths that the linked AdapterRoot.WorkerFamilyCallbacks.cs sets, the transaction
    // flag and ambient access that the linked HardwareNetworkPrimitives.cs and AdapterRoot.WorkerSession.cs read, moved here from the
    // engine stand-ins; the members the linked engine forwarders reach and these tests never call throw.
    public sealed partial class EngineeringServicesOperations
    {
        internal EngineeringServicesOperations(AdapterDomains domains) { }
        public Func<string, string, bool, object?>? ResolveEngineeringUnifiedScripts { get; set; }
        public Func<Exception, PlcSoftwareFailure>? EngineeringReflectionFailure { get; set; }
        public Func<object, object?>? RenderEngineeringReflectionValue { get; set; }
        public Action<string?>? UpdateEngineeringReflectionLookupPaths { get; set; }
        public Func<string?>? EngineeringReflectionLookupPaths { get; set; }
        internal string? reflectionLookupPaths;
        // The transaction scope as src/Openness/Adapters/Native/Engineering/EngineeringTransaction.cs keeps it: an id while a scope is open; the
        // dispose call needs that id. The portal observer that the linked AdapterRoot.WorkerFamilyCallbacks.cs registers forgets the scope (the real
        // body drops the three scope fields).
        private string? engineeringTransactionId;
        public bool HasEngineeringTransaction { get => engineeringTransactionId != null; set => engineeringTransactionId = value ? "fixture" : null; }
        public string BeginEngineeringTransactionForTest() => engineeringTransactionId = Guid.NewGuid().ToString("N");
        public void DisposeEngineeringTransaction(string id)
        {
            if (id != engineeringTransactionId) throw new InvalidOperationException("The worker transaction scope is unavailable.");
            engineeringTransactionId = null;
        }
        internal void ForgetEngineeringTransaction() => engineeringTransactionId = null;
        internal sealed class EngineeringAmbientAccess : IDisposable { public void Dispose() { } }
        public object ExactOpenEngineeringLibrary(string libraryName) => throw new NotSupportedException();
        internal Dictionary<string, object?> EngineeringLibraryRef(object library) => throw new NotSupportedException();
        internal object? ResolveReflectionObject(string objectKind, string objectPath, string softwarePath, bool write)
            => throw new NotSupportedException();
    }
}
