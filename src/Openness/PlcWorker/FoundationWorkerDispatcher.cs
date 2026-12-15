using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using TiaMcp.Adapters.Contracts;
#if NETFRAMEWORK
using TiaMcp.Adapters;
#endif
using TiaMcp.WorkerChannel;

namespace TiaMcp.PlcWorker
{
    internal static class WorkerOperationResponse
    {
        internal static ChannelResponse Complete(object? result, bool readOnly, WorkerSessionOutcomeState sessionOutcome)
        {
            if (result is IWorkerOperationReply reply && !readOnly && reply.OutcomeUnknown)
                sessionOutcome.MarkUncertain();
            return ChannelResponse.Success(WorkerJson.Serialize(result));
        }
    }

#if NETFRAMEWORK
    internal sealed class WorkerPrimitiveFailureException : Exception
    {
        internal ChannelFailureException Failure { get; }
        internal WorkerPrimitiveFailureException(ChannelFailureException failure) : base(failure.Message, failure)
        { Failure = failure; }
    }

    // Both worker products use the same allowlist, argument binding and failure boundary.
    internal sealed partial class FoundationWorkerDispatcher
    {
        private readonly AdapterRoot engine;
        private readonly string releaseKey;
        private readonly Dictionary<string, (MethodInfo Method, Func<object> Instance)> methods;
        private readonly Action<Exception>? failureObserved;
        private readonly Assembly policyAssembly;
        internal Func<long>? ProcessStartTicks;
        internal readonly WorkerSessionOutcomeState SessionOutcome = new WorkerSessionOutcomeState();
        private WorkerSessionOutcomeState sessionOutcome => SessionOutcome;
        private bool disconnectAttempted, disconnected, sharedInvalidated;
        private PlcRuntimeState? observed;
        private long bindingEpoch;
        internal bool Ended => disconnectAttempted;
        internal bool Detached => disconnected;
        internal void EndSharedSession() { disconnectAttempted=true; disconnected=true; }
        internal void InvalidateSharedSession() { SessionOutcome.MarkUncertain(); sharedInvalidated=true; }
        internal PlcRuntimeState State => disconnected || sharedInvalidated ? new PlcRuntimeState() : disconnectAttempted ? observed! : engine.ReadState();
        internal FoundationWorkerDispatcher(AdapterRoot engine, Assembly policyAssembly, Action<Exception>? failureObserved = null)
        {
            this.engine = engine;
            this.failureObserved = failureObserved;
            this.policyAssembly = policyAssembly;
            releaseKey = engine.ReleaseKey;
            engine.PlcOrganisation.ValidatePlcVerifiedCandidate = PlcVerifiedImportBridge.Validate;
            engine.PlcOrganisation.ExecutePlcVerifiedWorkflow = PlcVerifiedImportBridge.Execute;
            engine.PlcOrganisation.CollectPlcCompilerEvidence = PlcVerifiedImportBridge.Compiler;
#if HMI_UNIFIED
            TiaMcp.PlcWorker.Siemens.Services.UnifiedWorkerCodecs.Configure(engine.Hmi);
#endif
            // Only this application's typed facades are reflected; no arbitrary Siemens
            // type/member names or object handles are accepted on the wire. One registry per release binds each row to its instance.
            var probe = new ProjectTextProbeWorker(engine.EngineeringServices);
            methods = WorkerOperationModule.Register(WorkerOperationModule.Bind(WorkerOperations.FacadesFor(releaseKey), new[] {
                (typeof(AdapterRoot), (Func<object>)(() => engine), false),
                (typeof(VersionControlOperations), () => engine.VersionControl, false),
                (typeof(SafetyOperations), () => engine.Safety, false),
                (typeof(OnlineOperations), () => engine.Online, false),
                (typeof(OptionalProductOperations), () => engine.OptionalProducts, false),
                (typeof(EngineeringServicesOperations), () => engine.EngineeringServices, false),
                (typeof(LibraryOperations), () => engine.Libraries, false),
                (typeof(HmiOperations), () => engine.Hmi, false),
                (typeof(OptionalEngineeringOperations), () => engine.OptionalEngineering, false),
                (typeof(ProjectSecurityOperations), () => engine.ProjectSecurity, false),
                (typeof(ProjectLifecycleOperations), () => engine.ProjectLifecycle, false),
                (typeof(PlcReadOperations), () => engine.PlcRead, false),
                (typeof(PlcExchangeOperations), () => engine.PlcExchange, false),
                (typeof(PlcOrganisationOperations), () => engine.PlcOrganisation, false),
                (typeof(HardwareNetworkOperations), () => engine.HardwareNetwork, false),
                (typeof(HardwareDeviceOperations), () => engine.HardwareDevice, false),
                (probe.GetType(), () => probe, false),
                (typeof(TiaMcp.PlcWorker.Runtime.PlcSimAdvancedAdapter), () => PlcSimAdvancedWorkerModule.Adapter, true) }));
        }
        internal ChannelBinding Observe()
        {
            // ReadState only copies the adapter's managed lifecycle fields. It performs
            // no Siemens calls. A terminal Disconnect cannot be queried again.
            var state=State;
            if(observed!=null && (observed.ProcessId!=state.ProcessId || observed.ProjectFile!=state.ProjectFile ||
                observed.OwnsProject!=state.OwnsProject || observed.IsLocalSession!=state.IsLocalSession)) bindingEpoch++;
            observed=state;
            return new ChannelBinding(bindingEpoch,state.IsAttached || !string.IsNullOrEmpty(state.ProjectFile));
        }
        internal ChannelResponse? ReadManagedObservation(ChannelRequest request)
        {
            if (request.Method != "adapter.HostObserve") return null;
            using var document = JsonDocument.Parse(request.ArgumentsJson);
            string? operation = document.RootElement.GetProperty("operation").GetString();
            if (operation is not ("status" or "environment" or "group" or "assemblies" or "reflection" or "reflection-deny" or "session.GetState" or "session.ConnectPortal"))
                return null;
            return WorkerObservations.Reply(() => {
                var value = System.Text.Json.Nodes.JsonNode.Parse(request.ArgumentsJson)!.AsObject();
                return WorkerObservations.Read(engine, operation!, value["arguments"]!.AsObject(), ProcessStartTicks);
            });
        }
        // Managed state only: a project in the older file version is bound for reading (OlderProjectRules).
        private void RequireChangeable(string name, bool readOnly, Dictionary<string, JsonElement> values)
        {
            if (OlderProjectRules.Older(releaseKey, State.ProjectFile) is not { } older) return;
            var request = WorkerJson.Get(values, "request");
            string Text(string key) => request.ValueKind == JsonValueKind.Object && request.TryGetProperty(key, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            string action = WorkerJson.IsString(WorkerJson.Get(values, "action")) ? WorkerJson.Get(values, "action").GetString()! : Text("Action");
            bool preview = request.ValueKind == JsonValueKind.Object && request.TryGetProperty("DryRun", out var dryRun)
                && dryRun.ValueKind == JsonValueKind.True && WorkerJson.Get(values, "dryRun").ValueKind != JsonValueKind.False;
            if (OlderProjectRules.WorkerAllows(name, readOnly, Text("Operation"), action, preview)) return;
            var refusal = AdapterPreconditionException.Failed(OlderProjectRules.Refusal(older, releaseKey,
                Text("Operation") is { Length: > 0 } operation ? operation : name), OpennessRefusals.ProjectVersionRequired, null);
            refusal.Data["foundationKnownNoMutation"] = true;
            throw refusal;
        }
        internal ChannelResponse Dispatch(ChannelRequest request)
        {
            // The engine retains its own fixture boundary. Only explicitly marked
            // standalone PlcWorker artifacts can enter this path.
            var injected = WorkerFaultInjection.PlcBeforeDispatch(policyAssembly, request, lost => failureObserved?.Invoke(lost));
            if (injected != null) return injected;
            if (request.Method == PlcSimAdvancedWorkerModule.Operation) return PlcSimAdvancedWorkerModule.Dispatch(request);
            if (request.Method == "adapter.HostObserve") return WorkerObservations.Reply(() => {
                var observation = System.Text.Json.Nodes.JsonNode.Parse(request.ArgumentsJson)!.AsObject();
                var operation = (string)observation["operation"]!;
                if (operation == "group.fix") throw new ArgumentException("HostObserve only accepts read-only observations.");
                return WorkerObservations.Read(engine, operation, observation["arguments"]!.AsObject(), ProcessStartTicks);
            });
            bool enteredOperation=false;
            bool readOnly=false;
            try
            {
                var name = request.Method.Substring("adapter.".Length);
                readOnly=WorkerOperations.IsReadOnly(name);
                if (!methods.TryGetValue(name, out var binding)) throw new NotSupportedException("Unknown foundation operation: " + name);
                var (method, provider) = binding;
                if (WorkerOperations.DisabledProbeReply(name, Environment.GetEnvironmentVariable(WorkerOperations.CrashProbeVariable)) is { } disabledProbe)
                    return ChannelResponse.Success(disabledProbe);
                var values = WorkerJson.ParseArguments(request.ArgumentsJson);
                // A write-mode reflection request can otherwise resolve a native project during identity validation.
                if (name == "openness-reflection.ExecuteOpennessReflection"
                    && (OptionalEngineeringCapabilities.BlocksSivarcProvider(releaseKey) || OpennessReflectionPolicy.AbsentModules(releaseKey).Length > 0)
                    && WorkerJson.Get(values, "request") is var reflection
                    && reflection.ValueKind == JsonValueKind.Object && OpennessReflectionReply.RefuseUnavailableService(releaseKey,
                        JsonSerializer.Deserialize<OpennessReflectionRequest>(reflection.GetRawText())!) is { } refusal)
                    return ChannelResponse.Success(WorkerJson.Serialize(refusal));
                if (name == "plc-online.ExecuteOnline" && WorkerJson.Get(values, "request") is var online
                    && online.ValueKind == JsonValueKind.Object)
                {
                    var onlineRequest = JsonSerializer.Deserialize<OnlineRequest>(online.GetRawText())!;
                    OnlineDownloadGuard.Require(onlineRequest, WorkerJson.Get(values, "dryRun").ValueKind == JsonValueKind.True,
                        () => JsonSerializer.SerializeToNode(PlcSimAdvancedWorkerModule.Adapter.ReadPlcSimAdvancedInstances())
                            as System.Text.Json.Nodes.JsonObject, TiaMcp.Logic.Siemens.LocalNetworkPolicy.Inspect);
                    readOnly |= OnlineCapabilities.IsReadOnly(onlineRequest);
                }
                string actionName = WorkerJson.Get(values, "action").ValueKind == JsonValueKind.String ? WorkerJson.Get(values, "action").GetString()! : "";
                string scope = WorkerJson.Get(values, "family").ValueKind == JsonValueKind.String ? WorkerJson.Get(values, "family").GetString()! : WorkerJson
                    .Get(values, "kind").ValueKind == JsonValueKind.String ? WorkerJson.Get(values, "kind").GetString()! : "";
                if (HardwareCapabilities.Unsupported(releaseKey, name, actionName, scope,
                    WorkerJson.Get(values, "positionNumber").ValueKind == JsonValueKind.Number ? WorkerJson.Get(values, "positionNumber").GetInt32() : -1,
                    WorkerJson.Get(values, "extendedPositionNumber").ValueKind == JsonValueKind.Number ? WorkerJson.Get(values, "extendedPositionNumber")
                        .GetInt32() : -1,
                    WorkerJson.Get(values, "password").ValueKind == JsonValueKind.String && !string
                        .IsNullOrEmpty(WorkerJson.Get(values, "password").GetString()),
                    WorkerJson.Get(values, "type").ValueKind == JsonValueKind.String ? WorkerJson.Get(values, "type").GetString()! : "") is string unavailable)
                    throw new NotSupportedException(unavailable);
                if(disconnectAttempted && name!="Disconnect")
                    throw new InvalidOperationException("Disconnect ended this worker session; new explicit session required.");
                if(name=="Disconnect" && values.Count!=0) throw new ArgumentException("Disconnect takes no arguments.");
                readOnly=readOnly || (WorkerJson.Get(values,"dryRun").ValueKind==JsonValueKind.True);
                if (WorkerOperations.RequiresPortal(name) && !State.IsAttached)
                    throw new AdapterPreconditionException(TiaMcp.Shared.SessionBehavior.PortalRequired, "session", false);
                RequireChangeable(name, readOnly, values);
                var confirm=WorkerJson.Get(values,"confirm");
                var expected=WorkerJson.Get(values,"expectedProjectFile");
                if(!method.GetParameters().Any(p=>p.Name=="confirm")) values.Remove("confirm");
                if(!method.GetParameters().Any(p=>p.Name=="expectedProjectFile")) values.Remove("expectedProjectFile");
                if(WorkerJson.Get(values,"dryRun").ValueKind==JsonValueKind.False)
                {
                    if(!WorkerJson.IsBoolean(confirm)) throw new AdapterPreconditionException("Execution requires confirm=true.","confirm");
                    if(!WorkerJson.IsString(expected))
                        throw new AdapterPreconditionException("Execution requires an absolute expected project file.","expectedProjectFile");
                    try
                    {
                        var optionalRequest = WorkerJson.Get(values, "request");
                        string operation = optionalRequest.ValueKind == JsonValueKind.Object && optionalRequest
                            .TryGetProperty("Operation", out var operationValue) ? operationValue.GetString()! : "";
                        string action = optionalRequest.ValueKind == JsonValueKind.Object && optionalRequest.TryGetProperty("Action", out var actionValue)
                            ? actionValue.GetString()! : "";
                        OptionalEngineeringMutations.ValidateWrite(name, operation, action, confirm.GetBoolean(), expected.GetString()!,
                            () => { var state = State; return (state.IsAttached, state.ProjectFile); },
                            parameter => throw new AdapterPreconditionException(parameter == "confirm" ? "Execution requires confirm=true."
                                : "Portal settings require the same attached session and project binding.", parameter),
                            () => MutationIdentityPolicy.ValidateTarget(false,confirm.GetBoolean(),expected.GetString()!,name,releaseKey,
                                WorkerJson.IsString(WorkerJson.Get(values,"path")) ? WorkerJson.Get(values,"path").GetString()! : "",
                                WorkerJson.IsString(WorkerJson.Get(values,"directoryPath")) ? WorkerJson.Get(values,"directoryPath").GetString()! : "",
                                WorkerJson.IsString(WorkerJson.Get(values,"projectName")) ? WorkerJson.Get(values,"projectName").GetString()! : "",
                                WorkerOperations.MutationIdentity(name,engine.RequireProjectIdentity,engine.HardwareDevice.SharedFamilyMutationIdentity),
                                WorkerJson.IsString(WorkerJson.Get(values, "secondaryProjectFile"))
                                    ? WorkerJson.Get(values, "secondaryProjectFile").GetString()! : ""));
                    }
                    catch(ArgumentException ex) { throw new AdapterPreconditionException(ex.Message,"expectedProjectFile",true,ex); }
                }
                var parameters = method.GetParameters();
                // Host mutation guards are transport metadata for primitive methods without a preview parameter.
                // Validate them above, then bind only the native facade's declared arguments.
                var call = WorkerJson.FacadeArguments(parameters, values);
                enteredOperation=true;
                if(name=="Disconnect") disconnectAttempted=true;
                var result = method.Invoke(provider(), call);
                if(name=="Disconnect") disconnected=true;
                if (name == "ReadState")
                {
                    var state = System.Text.Json.Nodes.JsonNode.Parse(WorkerJson.Serialize(result))!.AsObject();
                    state["CanDetachOnUncertainShutdown"] = engine.CanDetachOnUncertainShutdown;
                    return ChannelResponse.Success(state.ToJsonString());
                }
                return WorkerOperationResponse.Complete(result, readOnly, sessionOutcome);
            }
            catch (Exception ex)
            {
                var cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                // A refused disconnect (owned portal with an open project, P8-81c F1) made no native call: the session stays usable.
                if (disconnectAttempted && !disconnected && cause is AdapterPreconditionException && !engine.DisconnectAttempted) disconnectAttempted = false;
                // ISSUE-29: a project closed in the TIA UI. The binding is not changed here (an undeclared epoch change poisons the
                // channel); the host releases it with ReleaseClosedProject. A read or a call that made no native write is refused; a
                // write that was running stays unknown.
                bool closedDuringWrite = false;
                // A process loss keeps its own path to the recovery observer.
                if (cause is not WorkerPrimitiveFailureException && TiaMcp.Shared.ProcessLossPolicy.Reason(cause) == null
                    && engine.ObserveProjectClosed(cause))
                {
                    if (!enteredOperation || readOnly)
                    {
                        var refusal = AdapterPreconditionException.Failed(TiaMcp.Shared.SessionBehavior.ProjectClosed,
                            TiaMcp.Shared.SessionBehavior.ProjectClosedCondition, null);
                        refusal.Data["foundationKnownNoMutation"] = true;
                        cause = refusal;
                    }
                    else closedDuringWrite = true;
                }
                failureObserved?.Invoke(cause);
                if (cause is WorkerPrimitiveFailureException primitiveFailure)
                    return ChannelResponse.Error(primitiveFailure.Failure);
                // AML is read-only for the project, but CAx can create a partial output file after export starts.
                var classification = WorkerFailurePolicy.Classify(cause, enteredOperation,
                    readOnly && request.Method != "adapter.hardware-aml.ExportHardwareAml");
                string message = WorkerFailurePolicy.DiagnosticMessage(cause), evidence = WorkerJson.Evidence(cause);
                if (closedDuringWrite)
                {
                    message = TiaMcp.Shared.SessionBehavior.ProjectClosedDuringWrite + " " + message;
                    var marked = System.Text.Json.Nodes.JsonNode.Parse(evidence)!.AsObject();
                    marked["projectClosed"] = true;
                    evidence = marked.ToJsonString();
                }
                return ChannelResponse.Error(new ChannelFailureException(message, classification.Code, classification.Outcome, evidence));
            }
        }
    }
#endif
}
