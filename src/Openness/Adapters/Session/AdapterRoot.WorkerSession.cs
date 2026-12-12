#if WORKER_SESSION_LIFECYCLE
using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Contracts.Candidates;
using TiaMcp.Adapters.Session;
using TiaMcpServer.ModelContextProtocol;
using TiaMcpServer.Siemens;

using TiaMcp.Adapters.Contracts.Siemens;

namespace TiaMcp.Adapters
{
    public sealed class WorkerSessionIdentity
    {
        public int ProcessId { get; }
        public long StartUtcTicks { get; }
        public string ProjectPath { get; }
        public string ProjectName { get; }
        public string Generation { get; }
        public Dictionary<string, object?> Identity { get; }
        public Action<int, int, long, string, string> Verify { get; }

        public WorkerSessionIdentity(int pid, long ticks, string path, string name, string generation,
            Dictionary<string, object?> identity, Action<int, int, long, string, string> verify)
        {
            ProcessId = pid; StartUtcTicks = ticks; ProjectPath = path; ProjectName = name;
            Generation = generation; Identity = identity; Verify = verify;
        }
    }

    public sealed partial class AdapterRoot
    {
        private WorkerSessionIdentity? _workerBinding;
        private Func<int, int, long, string, string, WorkerSessionIdentity>? _workerCreateIdentity;
        private Func<object?, PlcSeedHmiReply>? _workerSeedReply;
        private object? _workerProject;
        private string? _workerDeviceGeneration;
        private long _workerDeviceEpoch;
        public Func<Func<string>, CandidateIdentity>? SharedHardwareCandidateIdentity { get; set; }
        internal CandidateIdentity DeviceCreationBindingIdentity(Func<string> path)
            => (SharedHardwareCandidateIdentity ?? throw new InvalidOperationException("Exact device-creation binding is unavailable."))(path);
        private Func<long>? _workerProcessStart;
        private Func<bool>? _workerProcessReserved;
        internal bool WorkerSessionBindingConfigured => _workerProcessStart != null;

        public void ConfigureWorkerSessionCallbacks(Func<long> processStart, Func<bool> processReserved,
            Func<int, int, long, string, string, WorkerSessionIdentity> createIdentity,
            Func<object?, PlcSeedHmiReply> seedReply)
        {
            Check();
            _workerCreateIdentity = createIdentity;
            _workerSeedReply = seedReply;
            _workerProcessStart = processStart;
            _workerProcessReserved = processReserved;
            domains.ProjectLifecycle.ProjectCachedBinding = WorkerBindingSnapshot;
            domains.ProjectLifecycle.ProjectExpectedProjectName = () => _workerBinding?.ProjectName;
            domains.HardwareDevice.EngineeringProjectMissing = () =>
            {
                Check();
                if (sessionContext.Project == null) return true;
                VerifyWorkerBinding("Project access");
                return false;
            };
            domains.ProjectLifecycle.ProjectValidationTree = () => domains.HardwareDevice.EngineeringProjectMissing!() ? string.Empty
                : domains.PlcRead.ReadProjectTree();
            domains.HardwareDevice.AcquireEngineeringEditAccess = () => SessionCallbackPrimitives.EditAccess(sessionContext.Portal != null,
                () => VerifyWorkerBinding("Write"), () => domains.EngineeringServices.HasEngineeringTransaction,
                () => sessionContext.Portal!.ExclusiveAccess(ExclusiveAccessText()));
            domains.HardwareDevice.SharedFamilyMutationIdentity = expected =>
            {
                MutationIdentityPolicy.RequireSameProject(expected, ReadState().ProjectFile);
                // ISSUE-29: one Path read before the write, as AdapterRoot.RequireProjectIdentity does, so a project closed in the
                // TIA UI is refused as project-closed before the operation starts instead of failing inside it.
                if (sessionContext.ProjectClosed) throw ProjectClosedState.Refusal();
                var current = sessionContext.Project;
                if (current != null)
                    MutationIdentityPolicy.RequireSameProject(expected,
                        ProjectClosedState.ReadProjectFile(() => current.Path.FullName, sessionContext.ObserveProjectPathFailure));
            };
            SharedHardwareCandidateIdentity = path =>
            {
                VerifyWorkerBinding("device-creation-candidate");
                return SessionCallbackPrimitives.HardwareIdentity(_workerBinding!.ProcessId,
                    new DateTimeOffset(new DateTime(_workerBinding.StartUtcTicks, DateTimeKind.Utc)),
                    _workerBinding.Generation, () => {
                        string current = path();
                        MutationIdentityPolicy.RequireSameProject(_workerBinding.ProjectPath, current);
                        return current;
                    },
                    ref _workerDeviceGeneration, ref _workerDeviceEpoch);
            };
            domains.Hmi.HmiBindingIdentity = WorkerBindingSnapshot;
        }

        public PlcSeedHmiReply ImportProjectLifecycleSeedHmi(SeedHmiRequest request)
            => SessionCallbackPrimitives.SeedImport(request, domains.Hmi.ExecuteHmi, _workerSeedReply!);

        private Dictionary<string, object?> WorkerBindingSnapshot()
        {
            Check(true);
            return SessionCallbackPrimitives.Snapshot(_workerBinding?.Identity, null, _workerProcessReserved!());
        }

        public void RefreshWorkerSessionBinding()
        {
            Check(true);
            if (sessionContext.Project == null || !lifecycle.ProcessId.HasValue)
            {
                if (_workerBinding != null || _workerProject != null) sessionContext.ResetObservers();
                _workerBinding = null;
                _workerProject = null;
                return;
            }
            string path = lifecycle.ProjectFile!;
            long ticks = _workerProcessStart!();
            bool samePath = string.Equals(_workerBinding?.ProjectPath,
                System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
            if (!ReferenceEquals(_workerProject, sessionContext.Project) || !samePath)
            {
                sessionContext.ResetObservers();
            }
            if (_workerBinding == null || _workerBinding.ProcessId != lifecycle.ProcessId
                || _workerBinding.StartUtcTicks != ticks || !samePath)
            {
                _workerBinding = _workerCreateIdentity!(TiaMcp.Versioning.TiaVersionCatalog.Get(ReleaseKey).MajorVersion,
                    lifecycle.ProcessId.Value, ticks, path,
                    InvocationJournal.Native("Binding.FoundationProjectName", () => sessionContext.Project.Name));
            }
            _workerProject = sessionContext.Project;
        }

        private void CaptureWorkerSessionBinding()
        {
            sessionContext.ResetObservers();
            _workerBinding = null;
            if (sessionContext.Project == null) { _workerProject = null; return; }
            _workerBinding = SessionCallbackPrimitives.Capture(lifecycle.ProcessId, _workerProcessStart!(),
                _workerProcessReserved!(), () => _workerCreateIdentity!(TiaMcp.Versioning.TiaVersionCatalog.Get(ReleaseKey).MajorVersion,
                    lifecycle.ProcessId!.Value, _workerProcessStart!(), sessionContext.Project.Path.FullName,
                    sessionContext.Project.Name));
            _workerProject = sessionContext.Project;
        }

        public void ClearWorkerSessionBinding()
        {
            Check(true);
            sessionContext.ResetObservers();
            _workerBinding = null;
            _workerProject = null;
        }

        private void VerifyWorkerBinding(string operation)
        {
            Check();
            if (sessionContext.Project == null) return;
            try
            {
                SessionCallbackPrimitives.Verify(_workerBinding != null, TiaMcp.Versioning.TiaVersionCatalog.Get(ReleaseKey).MajorVersion,
                    lifecycle.ProcessId, _workerProcessReserved!(), () => sessionContext.Project.Path.FullName, () => sessionContext.Project.Name,
                    (major, pid, ticks, path, name) => _workerBinding!.Verify(major, pid, ticks, path, name));
            }
            catch (Exception error)
            {
                throw new PortalException(PortalErrorCode.InvalidState,
                    operation + " refused: " + error.GetBaseException().Message, inner: error);
            }
        }
    }
}
#endif
