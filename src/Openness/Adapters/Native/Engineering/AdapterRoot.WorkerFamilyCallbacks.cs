using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering.SW.Blocks;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;

namespace TiaMcp.Adapters
{
    public sealed partial class AdapterRoot
    {
        private bool _workerFamilyObserversRegistered;
        private string? _workerAnalysisExportPath;
        internal string? WorkerAnalysisExportPath => _workerAnalysisExportPath;

        // The worker supplies only codecs. Native resolution and safety policies
        // belong to the adapter and run on its existing owning lane on every SDK.
        public void ConfigureWorkerFamilyCallbacks(Func<string, object> documentPreflight,
            Func<string, string[]> devicePath)
        {
            Check();
            if (documentPreflight == null) throw new ArgumentNullException(nameof(documentPreflight));
            if (devicePath == null) throw new ArgumentNullException(nameof(devicePath));
            var session = new PlcSessionPort(domains);
            domains.PlcOrganisation.EngineeringPlcOrganisationSession = session;
            domains.Steps.EngineeringStep = (tool, action) => domains.Steps.RunHmiStepCore(tool, action, true);
            domains.Steps.EngineeringServicesStep = (tool, requiresProject, action) => domains.Steps.RunHmiStepCore(tool, action, requiresProject);
            domains.HardwareDevice.ResolveEngineeringBlock = (software, block) => session.GetBlock(software, block);
            domains.HardwareDevice.ResolveEngineeringDevice = path => domains.HardwareDevice.HardwareLegacyDevice(path);
            domains.HardwareDevice.ResolveEngineeringItem = path => domains.HardwareDevice.HardwareLegacyItem(path);
            domains.HardwareNetwork.ResolveEngineeringSoftwareContainer = path => session.ReadContainer(path);
            domains.Steps.ResolveEngineeringHmiSoftware = path => HmiOperations.DefaultHmiSoftware(session, path);
            domains.Libraries.ResolveEngineeringHmiScreen = (software, screen)
                => HmiExactAccess.Screen(domains.Steps.ResolveEngineeringHmiSoftware(software), screen);
            domains.Libraries.ResolveEngineeringLibraryDevice = path => session.ExactEngineeringHardware(devicePath(path), Array.Empty<string>());
            domains.Hmi.ResolveUnifiedHmiDeviceItem = path => domains.HardwareDevice.HardwareLegacyItem(path);
            domains.EngineeringServices.ResolveEngineeringUnifiedScripts = (path, software, collection) =>
                UnifiedScriptAccess.Resolve(domains.Steps.ResolveEngineeringHmiSoftware, path, software, collection);
            domains.HardwareNetwork.FormatEngineeringException = error => error.ToString();
            domains.EngineeringServices.EngineeringReflectionFailure = DefaultEngineeringFailure;
            domains.Libraries.RenderEngineeringValue = LibraryOperations.DefaultLibraryValue;
            domains.EngineeringServices.RenderEngineeringReflectionValue = LibraryOperations.DefaultLibraryValue;
            domains.Hmi.HmiContentToken = domains.Hmi.DefaultUnifiedHmiToken;
            domains.Steps.HmiReadFault = domains.Steps.RecordHmiFaultCore;
            domains.Steps.ReadEngineeringHmiReadFault = () => domains.Steps.hmiReadFault == null ? null
                : (Dictionary<string, object?>)HmiValues.DeepClone(domains.Steps.hmiReadFault)!;
            domains.Steps.WriteEngineeringHmiTrace = HmiReadTrace.WriteLine;
            domains.Online.OnlinePlcs = () => domains.PlcRead.Plcs().Select(candidate => candidate.Value).ToList();
            domains.Online.OnlineLog = (level, error, message, values) =>
            {
                if (error != null) session.LogEngineeringFailure(error, message);
            };
            domains.PlcOrganisation.PlcB5AutoOffline = WithWorkerDocumentOfflineRequirement;
            domains.PlcOrganisation.PlcB5ResolvedPath = domains.PlcOrganisation.DefaultB5ContainerPath;
            domains.PlcOrganisation.PlcB5DocumentPreflight = documentPreflight;
            domains.Libraries.EngineeringLibraryOptionKind = OptionalEngineeringOperations.OptionalLibraryKind;
            domains.PlcExchange.EngineeringBlockGroupPath = group => session.GetPlcBlockGroupPath((PlcBlockGroup)group);
            domains.PlcExchange.EngineeringRecordExportPath = path => _workerAnalysisExportPath = path;
            domains.HardwareDevice.AdmitHardwareAmlExport = HardwareAmlPolicy.RequireExportTarget;
            domains.EngineeringServices.UpdateEngineeringReflectionLookupPaths = paths => domains.EngineeringServices.reflectionLookupPaths = paths;
            domains.EngineeringServices.EngineeringReflectionLookupPaths = () => domains.EngineeringServices.reflectionLookupPaths;
            if (!_workerFamilyObserversRegistered)
            {
                // Registered once, in the statement order of the former reset delegate.
                sessionContext.AddObserver(new SessionResetObserver(() =>
                {
                    domains.Steps.hmiReadFault = null;
                    domains.Hmi._hmiTokenGeneration = Guid.NewGuid().ToString("N");
                }));
                sessionContext.AddObserver(new SessionResetObserver(() => domains.EngineeringServices.reflectionLookupPaths = null));
                sessionContext.AddObserver(new SessionResetObserver(() => _workerAnalysisExportPath = null));
#if HMI_UNIFIED
                sessionContext.AddObserver(new SessionResetObserver(() => { domains.Hmi.unifiedPages?.Dispose(); domains.Hmi.unifiedPages = null; }));
#endif
                // ARCH-TAIL-1a: the Teamcenter adapter ends with the session; the open engineering transaction scope only with its portal.
                sessionContext.AddObserver(new SessionResetObserver(domains.VersionControl.ResetTeamcenter));
                sessionContext.AddPortalObserver(new SessionResetObserver(domains.EngineeringServices.ForgetEngineeringTransaction));
                _workerFamilyObserversRegistered = true;
            }
        }

        private static PlcSoftwareFailure DefaultEngineeringFailure(Exception error)
            => new PlcSoftwareFailure { Code = error is PlcSoftwareException failure ? failure.Code : error.GetType().Name,
                Message = ArgumentRefusal.Message(error), Candidates = (error as PlcSoftwareException)?.Candidates?.ToArray() };

        private bool WithWorkerDocumentOfflineRequirement(string path, Func<bool> action)
            => OnlineOfflinePolicy.WithOfflineRequirement(action, () =>
            {
                var software = domains.PlcSession.ExactPlcForEngineering(path, false);
                var provider = domains.PlcSession.ResolvePlcService<Siemens.Engineering.Online.OnlineProvider>(path, software);
                return provider?.State.ToString().ToLowerInvariant() ?? "unknown";
            });
    }
}
