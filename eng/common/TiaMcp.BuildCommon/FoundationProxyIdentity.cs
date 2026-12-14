namespace TiaMcp.BuildCommon;

// Inputs of eng/scripts/checks/Test-FoundationProxyIdentity.cs, shared with merge-check so the check runs whenever one of them changes.
public static class FoundationProxyIdentity
{
    public const string Program = "eng/scripts/checks/Test-FoundationProxyIdentity.cs";
    // The worker registry names the facade class that declares the operations under test (WorkerOperations.FacadeOf).
    public const string Registry = "src/Openness/PlcWorker/WorkerOperations.cs";
    // BatchReturnedGroup is copied from this file into the stand-in.
    public const string BatchImport = "src/Openness/Adapters/Native/Plc/PlcBatchImport.cs";

    // Production files compiled unchanged into the managed stand-in.
    public static readonly string[] Links = [
        "src/Openness/Adapters/Native/Plc/PlcExternalSourceImport.cs",
        "src/Openness/Adapters/Native/Plc/PlcExternalSourceImportPolicy.cs",
        "src/Openness/Adapters/Native/Plc/PlcExternalSourceDelete.cs",
        "src/Openness/Adapters/Native/Plc/PlcExternalSourceDeletePolicy.cs",
        "src/Openness/Adapters/Native/Plc/PlcReadPathPolicy.cs",
        "src/Openness/Adapters/Native/Session/MutationIdentityPolicy.cs",
        "src/Openness/Adapters.Contracts/Common/AdapterPreconditionException.cs",
        "src/Openness/Adapters.Contracts/PlcExchange/ExternalSourceImportContract.cs",
        "src/Openness/Adapters.Contracts/PlcExchange/PlcExternalSourceImportContracts.cs",
        "src/Openness/Adapters.Contracts/PlcExchange/PlcExternalSourceDeleteContracts.cs",
        "src/Openness/Adapters.Contracts/Common/IWorkerOperationReply.cs",
        "src/Openness/Adapters.Contracts/Common/ObjectPathEncoding.cs",
        "src/Openness/Adapters.Contracts/Candidates/CandidateContracts.cs",
        "src/Openness/Adapters.Contracts/Candidates/CandidateObservations.cs",
        "src/Openness/Adapters.Contracts/Releases/OpennessApi.AssemblyIdentity.cs",
        "src/Openness/Adapters.Contracts/Releases/ReleaseRange.cs",
        "src/Openness/Adapters.Contracts/Releases/ReleaseToolFamilies.cs",
        "src/Openness/Adapters.Contracts/Session/ProjectFileCanonicalizer.cs",
        "src/Openness/Adapters.Contracts/Session/ProjectFileIdentity.cs",
        "src/Openness/Adapters.Contracts/Session/ProjectFilePreset.cs",
        "src/Core/Shared/NativePathSelection.cs",
        "src/Core/Shared/NativeInputPolicy.cs",
        Registry
    ];

    // Every repository file whose change can change the check's result.
    public static IEnumerable<string> Inputs => [Program, BatchImport, "eng/common/TiaMcp.BuildCommon/FoundationProxyIdentity.cs",
        "eng/common/TiaMcp.BuildCommon/ExtractedChecks.cs", "eng/common/TiaMcp.BuildCommon/Repository.cs", .. Links];
}
