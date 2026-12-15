using System.Xml.Linq;
using System;
using TiaMcp.Adapters.Native.Plc;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Siemens;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    /// <summary>
    /// Shared typed PLC operations for the selected release.
    /// Native acceptance is tracked in docs/reference/real-machine-ledger.md.
    /// The host supplies exact assembly resolution and one release-specific owner thread.
    /// </summary>
    public sealed partial class AdapterRoot : IDisposable, ISessionGate
    {
        private readonly OpennessSessionContext sessionContext;
        private readonly AdapterDomains domains;
        private readonly PlcLifecycleState lifecycle=new PlcLifecycleState();
        private bool disposed;
        private readonly PlcDisconnectState disconnect = new PlcDisconnectState();
        public string ReleaseKey { get; }

        // The release this adapter assembly is compiled for.
        internal static readonly string CompiledReleaseKey = typeof(AdapterRoot).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "TiaReleaseKey").Value!;

        public AdapterRoot(string releaseKey, string selectedPublicApiDirectory)
        {
            PlcFoundationPolicy.RequireRelease(CompiledReleaseKey, releaseKey);
            if (Thread.CurrentThread.GetApartmentState() != PlcLifecyclePolicy.OwnerApartment(releaseKey))
                throw new InvalidOperationException(PlcLifecyclePolicy.OwnerApartment(releaseKey) == ApartmentState.MTA
                    ? "PLC operations require the worker's owning MTA thread." : "PLC operations require an owning STA thread.");
            var contract = OpennessReleaseContract.For(releaseKey);
            contract = OpennessReleaseContract.For(releaseKey, contract.CoreAssemblyIdentity, selectedPublicApiDirectory);
            contract.RequireAssembly(typeof(TiaPortal).Assembly);
            if (contract.Release.SplitAssemblies)
            {
                var expected = OpennessAssemblyNames.Sibling(contract.CoreAssemblyIdentity, "Siemens.Engineering.Step7");
                var actual = typeof(PlcSoftware).Assembly;
                EngineeringAssemblyIdentity.RequireMatch(expected, actual.GetName(), actual.Location);
                if (!string
                        .Equals(Path.GetDirectoryName(actual.Location), Path.GetFullPath(selectedPublicApiDirectory).TrimEnd('\\', '/'), StringComparison
                            .OrdinalIgnoreCase))
                    throw new FileLoadException("Step7 must come from the selected " + contract.Release.DisplayName + " API directory.", actual.Location);
            }
            ReleaseKey = releaseKey;
            sessionContext = new OpennessSessionContext(releaseKey, Thread.CurrentThread.ManagedThreadId, this, lifecycle);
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
        }

        // Domain facades the worker registry binds (ARCH-4 plan section 1.3, recipe R5).
        public VersionControlOperations VersionControl { get; }
        public SafetyOperations Safety { get; }
        public OnlineOperations Online { get; }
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

        void ISessionGate.RequireNotDisposed() { if (disposed) throw new ObjectDisposedException(nameof(AdapterRoot)); }
        void ISessionGate.RequireActive() => disconnect.RequireActive();
        void ISessionGate.RequirePortalAlive() => RequirePortalAlive();
        void ISessionGate.RequireBound() => lifecycle.RequireBound();
        bool ISessionGate.PortalLost => portalLost;

        internal void Check(bool allowDisconnected=false) => sessionContext.Check(allowDisconnected);
        public bool CanDetachOnUncertainShutdown => !sessionContext.HasPortal || sessionContext.OwnsPortal == false && !workerStartedPortal;
        private bool uncertainShutdown;
        public void InvalidateUncertainShutdown()
        {
            // Set the guard before managed invalidation: even a failing callback
            // must never let Dispose close an owned portal with an unknown write.
            uncertainShutdown = true;
            if (sessionContext.OwnsPortal == false) InvalidateSharedSession();
            else
            {
                Check(true);
                sessionContext.ResetObservers();
                // Keep owned/unknown-lifetime native handles alive until worker exit.
                // Their disposal could close the TIA instance whose write is uncertain.
            }
        }

        public void InvalidateSharedSession()
        {
            Check(true);
            sessionContext.ResetObservers();
            sessionContext.SetPortal(null); sessionContext.SetProject(null); lifecycle.Detached();
#if PROJECT_MULTIUSER
            sessionContext.SetLocalSession(null);
#endif
#if WORKER_SESSION_LIFECYCLE
            _workerProject = null;
#endif
        }
        private TiaPortal Portal() => sessionContext.RequirePortal();
        internal EngineeringProject Project() => sessionContext.RequireProject();
        // Shared PLC result helpers (cut from the former PlcFoundationEngine.Software.cs in ARCH-4D-1); BindProject and the exchange code use them.
        internal static string Child(string path, string name) => path.Length == 0 ? PlcFoundationPolicy.Segment(name) : path + "/" + PlcFoundationPolicy
            .Segment(name);
        internal static PlcObjectInfo Info(string path, string name, string kind) => new PlcObjectInfo { Path = path, Name = name, Kind = kind };
        internal PlcMutationResult Mutation(string operation, bool dryRun, IEnumerable<string>? names = null, bool scoped = false)
        {
            PlcMutationResult result = scoped ? new PlcScopedMutationResult() : new PlcMutationResult();
            result.Operation=operation; result.Executed=!dryRun; result.AffectedNames=names?.ToArray() ?? new string[0];
            result.ProjectFile=sessionContext.Project?.Path.FullName;
            return result;
        }
        internal static void Depth(int depth) { if (depth > 128) throw new InvalidOperationException("Object hierarchy exceeds the traversal depth limit."); }

        internal void RequireHardwareCatalogBinding()
        {
            Check();
            if (sessionContext.Portal == null || sessionContext.Project == null)
                throw new AdapterPreconditionException("Hardware catalog tools require ConnectPortal followed by AttachOpenProject first.", "session", false);
        }

        // No process launch, automatic process selection, kill, project upgrade or UI interaction.
        public PlcConnectionResult Attach(int processId)
        {
            Check();
            disconnect.RequireActive();
            lifecycle.RequireAttach(processId);
            var process = FindProcess(processId);
            // ADR 0060 D2, side by side: the process must belong to this worker's release. An unreadable image path makes no claim.
            if (TiaMcp.Versioning.TiaVersionCatalog.Get(ReleaseKey).ProcessProblem(processId, ProcessImagePath(processId)) is string problem)
                throw AdapterPreconditionException.Failed(problem, BeforeOperationFailure.ReleaseMismatchCondition, "processId");
            sessionContext.SetPortal(OpennessRefusalMapping.Run("attach", false, () => process.Attach()));
            ObservePortal(sessionContext.Portal!);
            lifecycle.Attached(processId);
            sessionContext.OwnsPortal=false; workerStartedPortal=false;
            return new PlcConnectionResult { AttemptedPids=new[]{processId} };
        }
        private static string? ProcessImagePath(int processId)
        {
            try { using (var observed = System.Diagnostics.Process.GetProcessById(processId)) return observed.MainModule?.FileName; }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is NotSupportedException
                || error is System.ComponentModel.Win32Exception)
            { /* swallow(env-probe): an unreadable process image is no evidence of another release. */ return null; }
        }
        public PlcConnectionResult AttachScoped(int processId, string recordedSecondaryProjectFile = "", int recordedSecondaryProcessId = 0,
            long recordedSecondaryProcessStartTicks = 0)
        {
            Check();
            string? reference = ValidateSecondaryRecovery(recordedSecondaryProjectFile, recordedSecondaryProcessId, recordedSecondaryProcessStartTicks);
            var result = Attach(processId);
            RestoreSecondaryRecord(reference, recordedSecondaryProcessId, recordedSecondaryProcessStartTicks);
            return result;
        }
        public void RequireProjectIdentity(string expectedProjectFile)
        {
            var current=Project();
            PlcLifecyclePolicy.RequireLocalSessionExecution(lifecycle.IsLocalSession,false);
            // ISSUE-29: a project closed in the TIA UI fails this Path read; it is the closed-project probe, so no extra native call.
            MutationIdentityPolicy.RequireSameProject(expectedProjectFile,
                ProjectClosedState.ReadProjectFile(() => current.Path.FullName, sessionContext.ObserveProjectPathFailure));
        }
        public void UnbindProject() { Check(); lifecycle.Unbound(); sessionContext.SetProject(null);
#if PROJECT_MULTIUSER
            sessionContext.SetLocalSession(null);
#endif
        }

        // A portal this worker started is disposed (closing a headless TIA Portal) only when no project is open in it;
        // an attached portal is only detached. The refusal comes before any native call and keeps the session usable.
        public PlcDisconnectResult Disconnect() => DisconnectCore(true);
        private PlcDisconnectResult DisconnectCore(bool userRequested)
        {
            Check(true);
            if (userRequested) RequireSecondaryClosed("DisconnectPortal");
            bool started = sessionContext.OwnsPortal==true && workerStartedPortal && lifecycle.ProcessId.HasValue && disconnect.Result==null;
            var result=disconnect.Execute(lifecycle.ProcessId,sessionContext.OwnsPortal,()=>{ ReleasePortalEvents(); sessionContext.Portal!.Dispose(); },
                false,workerStartedPortal,started && OwnedPortalHasOpenProjects());
            sessionContext.ResetObservers();
            sessionContext.SetPortal(null); sessionContext.SetProject(null); lifecycle.Detached();
#if PROJECT_MULTIUSER
            sessionContext.SetLocalSession(null);
#endif
            return result;
        }
        public bool DisconnectAttempted => disconnect.Attempted;
        // Never throws: worker shutdown must finish. Never retries an attempted detach, including one whose acknowledgement
        // was lost; an owned portal is disposed once.
        public void Dispose()
        {
            if (disposed) return;
            try
            {
                PlcLifecyclePolicy.RequireOwner(ReleaseKey, sessionContext.OwnerThread);
                if (uncertainShutdown) return;
                try { if (!disconnect.Attempted) DisconnectCore(false); }
                // Shutdown with a project still open in a worker-started portal: dispose it once anyway.
                catch (AdapterPreconditionException refused) when (!disconnect.Attempted)
                {
                    Console.Error.WriteLine("PlcWorker shutdown: " + refused.Message + " Disposing the TIA Portal this worker started once.");
                    ShutdownPortal();
                }
            }
            catch (Exception error) /* swallow(teardown): shutdown continues; the TIA Portal state needs inspection and the failure is reported on stderr */
            { Console.Error.WriteLine("PlcWorker shutdown could not end the TIA Portal connection: " + error.GetBaseException().Message); }
            finally { disposed=true; }
        }
    }
}
