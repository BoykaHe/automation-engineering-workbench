// Managed stand-ins only; the linked production callbacks run without Siemens assemblies.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using TiaMcp.Adapters.Contracts;
namespace Siemens.Engineering {
    [Flags] public enum ConfirmationChoices {
        None = 0, Ok = 1, Yes = 2, YesToAll = 4, Abort = 8, Retry = 16, Ignore = 32, No = 64, NoToAll = 128, Cancel = 256
    }
    // ISSUE-29: the Openness type a closed project (or a stale sub-object) throws; the real message as TIA reports it.
    public class EngineeringObjectDisposedException : Exception {
        public EngineeringObjectDisposedException() : base("The object has either been disposed or stopped running.") { }
    }
    public enum ConfirmationResult { None, Ok, Yes, YesToAll, Abort, Retry, Ignore, No, NoToAll, Cancel }
    public sealed class ConfirmationEventArgs : EventArgs {
        public string Caption { get; set; } = "";
        public string Text { get; set; } = "";
        public string DetailText { get; set; } = "";
        public ConfirmationChoices Choices { get; set; }
        public ConfirmationResult Result { get; set; }
        public bool IsHandled { get; set; }
    }
    public sealed class NotificationEventArgs : EventArgs {
        public string Caption { get; set; } = "";
        public string Text { get; set; } = "";
        public string DetailText { get; set; } = "";
        public bool IsHandled { get; set; }
    }
    public enum TiaPortalMode { WithoutUserInterface, WithUserInterface }
    public sealed class TiaPortal {
        public NativeHardwareCatalog HardwareCatalog { get; } = new();
        private readonly TiaPortalMode mode;
        private readonly FakeProjects projects = new();
        public Action? EngineeringCall { get; set; }
        public TiaPortalMode Mode { get { EngineeringCall?.Invoke(); return mode; } }
        public TiaPortal(TiaPortalMode mode = TiaPortalMode.WithoutUserInterface) { this.mode = mode; }
        public FakeProjects Projects { get { EngineeringCall?.Invoke(); return projects; } }
        public int ExclusiveCalls;
        public Exception? ExclusiveFailure { get; set; }
        public IDisposable ExclusiveAccess(string text) { EngineeringCall?.Invoke(); ExclusiveCalls++; if (ExclusiveFailure != null) throw ExclusiveFailure;
            return Process.GetCurrentProcess(); }
    }
    public sealed class NativeHardwareCatalog
    {
        public List<NativeCatalogEntry> Entries { get; } = new();
        public List<string> Queries { get; } = new();
        public IEnumerable<NativeCatalogEntry> Find(string filter) { Queries.Add(filter); return Entries; }
    }
    public sealed class NativeCatalogEntry
    {
        public string TypeIdentifier { get; set; } = "";
        public string ArticleNumber { get; set; } = "";
        public string Version { get; set; } = "";
    }
    public sealed partial class Project {
        private FileInfo _path = null!;
        private string _name = "";
        public FileInfo Path { get { TiaMcpServer.ModelContextProtocol.InvocationJournal.Calls.Add("project.Path");
            PathReads++; if (PathFailure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(PathFailure); return _path; }
            set { _path = value; } }
        // ISSUE-29: a project closed in the TIA UI throws from every member, Path included.
        public Exception? PathFailure { get; set; }
        public int PathReads;
        public string Name { get { TiaMcpServer.ModelContextProtocol.InvocationJournal.Calls.Add("project.Name"); return _name; } set { _name = value; } }
    }
}
namespace TiaMcpServer.ModelContextProtocol {
    public static class InvocationJournal {
        public static readonly List<string> Calls = new();
        public static T Native<T>(string name, Func<T> action) { Calls.Add(name); return action(); }
    }
}
namespace TiaMcp.Adapters.Native.Session { public sealed class FakeSession { } }
namespace TiaMcp.Adapters {
    internal static class OpennessRefusalMapping {
        internal static T Run<T>(string operation, bool credentialsGiven, Func<T> call) => call();
    }
    public sealed partial class AdapterRoot {
        private readonly List<Dictionary<string, object?>> portalDialogs = new();
        private readonly PlcLifecycleState lifecycle = new();
        // The linked root files and these stand-ins read and replace the session handles through the real session context (ARCH-4D-5d).
        private readonly OpennessSessionContext sessionContext;
        private readonly AdapterDomains domains;
        internal AdapterDomains DomainsForTest => domains;
        public OnlineOperations Online { get; }
        public VersionControlOperations VersionControl { get; }
        public SafetyOperations Safety { get; }
        public OptionalProductOperations OptionalProducts { get; }
        public EngineeringServicesOperations EngineeringServices { get; }
        public LibraryOperations Libraries { get; }
        public HmiOperations Hmi { get; }
        public OptionalEngineeringOperations OptionalEngineering { get; }
        public ProjectSecurityOperations ProjectSecurity { get; }
        public ProjectLifecycleOperations ProjectLifecycle { get; }
        public PlcReadOperations PlcRead { get; }
        public PlcExchangeOperations PlcExchange { get; }
        public PlcOrganisationOperations PlcOrganisation { get; }
        public HardwareNetworkOperations HardwareNetwork { get; }
        public HardwareDeviceOperations HardwareDevice { get; }
        private sealed class StandInSessionGate : ISessionGate
        {
            public void RequireNotDisposed() { }
            public void RequireActive() { }
            public void RequirePortalAlive() { }
            public void RequireBound() { }
            public bool PortalLost => false;
        }
        // P8-81c stand-ins for AdapterRoot.PortalSession.cs (Siemens-typed, not linked here).
        private bool workerStartedPortal;
        public bool WorkerStartedPortal { get => workerStartedPortal; set => workerStartedPortal = value; }
        internal void ObservePortal(Siemens.Engineering.TiaPortal connection) { }
        internal static string ExclusiveAccessText() => "TIA MCP: fixture is changing the project";
        public bool OwnsPortal => sessionContext.OwnsPortal == true;
        internal Siemens.Engineering.TiaPortal? SessionPortal => sessionContext.Portal;
        public string[] NativeCalls => TiaMcpServer.ModelContextProtocol.InvocationJournal.Calls.ToArray();
        public object? WorkerProjectForTest => _workerProject;
        public void CaptureWorkerSessionBindingForTest() => CaptureWorkerSessionBinding();
        public void ClearCalls() => TiaMcpServer.ModelContextProtocol.InvocationJournal.Calls.Clear();
        public string ReleaseKey { get; }
        public Func<SeedHmiRequest,PlcSeedHmiReply>? SeedReferenceHmiImport { get; set; }
        public readonly Siemens.Engineering.TiaPortal Connection = new();
        public long Ticks => Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
        public string ProjectFile => lifecycle.ProjectFile!;
        public int ExclusiveCalls => sessionContext.Portal!.ExclusiveCalls;
        public bool LocalSession { set { var state = ReadState(); state.IsLocalSession = value; lifecycle.Adopt(state); } }
        public void DefaultLocalSessionGuard() => PlcLifecyclePolicy.RequireLocalSessionExecution(lifecycle.IsLocalSession, false);
        public AdapterRoot(string release) {
            ReleaseKey = release;
            sessionContext = new OpennessSessionContext(release, Environment.CurrentManagedThreadId, new StandInSessionGate(), lifecycle);
            domains = new AdapterDomains(sessionContext, this);
            domains.Steps = new EngineeringSteps(domains);
            VersionControl = domains.VersionControl = new VersionControlOperations(domains);
            Safety = domains.Safety = new SafetyOperations(domains);
            Online = domains.Online = new OnlineOperations(domains);
            OptionalProducts = domains.OptionalProducts = new OptionalProductOperations(domains);
            EngineeringServices = domains.EngineeringServices = new EngineeringServicesOperations(domains);
            Libraries = domains.Libraries = new LibraryOperations(domains);
            Hmi = domains.Hmi = new HmiOperations(domains);
            OptionalEngineering = domains.OptionalEngineering = new OptionalEngineeringOperations(domains);
            ProjectSecurity = domains.ProjectSecurity = new ProjectSecurityOperations(domains);
            ProjectLifecycle = domains.ProjectLifecycle = new ProjectLifecycleOperations(domains);
            PlcRead = domains.PlcRead = new PlcReadOperations(domains);
            PlcExchange = domains.PlcExchange = new PlcExchangeOperations(domains);
            PlcOrganisation = domains.PlcOrganisation = new PlcOrganisationOperations(domains);
            HardwareNetwork = domains.HardwareNetwork = new HardwareNetworkOperations(domains);
            HardwareDevice = domains.HardwareDevice = new HardwareDeviceOperations(domains);
            ProjectLifecycle.ProjectConnectionCreated = connection => {
                sessionContext.SetPortal(connection); AdoptCreatedProjectLifecycleProcess(Environment.ProcessId, Ticks); };
            ProjectLifecycle.ProjectRetrieved = AdoptProjectLifecycleRetrieved;
            ProjectLifecycle.ProjectSavedAs = RefreshProjectLifecyclePath;
            ProjectLifecycle.ProjectReleased = ReleaseProjectLifecycleProject;
        }
        public void ConfigureFixture() {
            ConfigureWorkerSessionCallbacks(() => Ticks, () => true, (major,pid,ticks,path,name) => {
                var identity = new TiaMcp.Logic.Siemens.ProjectBindingIdentity(major,pid,ticks,path,name);
                return new WorkerSessionIdentity(pid,ticks,identity.ProjectPath,name,identity.Generation,
                    System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,object?>>(identity.ToJson().ToJsonString())!,identity.Verify);
            }, value => System.Text.Json.JsonSerializer.Deserialize<PlcSeedHmiReply>(System.Text.Json.JsonSerializer.Serialize(value))!);
            SeedReferenceHmiImport = ImportProjectLifecycleSeedHmi;
        }
        public Siemens.Engineering.Project NewProject(string name) => new() { Name = name, Path = new FileInfo("C:/fixture/P.ap" + PlcLifecyclePolicy.FileSuffix(ReleaseKey)) };
        public void ReplaceProjectHandle(Siemens.Engineering.Project replacement) { sessionContext.SetProject(replacement); }
        // The portal release of InvalidateSharedSession, DisconnectCore and ShutdownPortal (not linked here), or a new portal.
        public void ReplacePortalHandle(Siemens.Engineering.TiaPortal? replacement) { sessionContext.SetPortal(replacement); }
        public void RenameProjectOnly(string name) { sessionContext.Project!.Name = name; }
        public string ReadProjectTree()
        {
            TiaMcpServer.ModelContextProtocol.InvocationJournal.Calls.Add("tree.Read");
            return "adapter:" + sessionContext.Project!.Name;
        }
        public void RenameProject(string name)
        {
            sessionContext.Project!.Name = name;
            sessionContext.Project.Path = new FileInfo("C:/fixture/" + name + ".ap" + PlcLifecyclePolicy.FileSuffix(ReleaseKey));
        }
        private void Check(bool allowDisconnected = false) { }
        public PlcRuntimeState ReadState() => new() { ProcessId = lifecycle.ProcessId, ProjectFile = lifecycle.ProjectFile,
            IsAttached = lifecycle.ProcessId.HasValue, OwnsProject = lifecycle.OwnsProject, IsLocalSession = lifecycle.IsLocalSession };
        public HmiRequest? LastHmiRequest;
        public bool LastHmiDryRun;
        public PlcSoftwareFailure? HmiFailure;
    }
}
