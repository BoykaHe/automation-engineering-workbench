using System;
using System.Collections.Generic;

namespace TiaMcp.Adapters.Contracts
{
    public static class OpennessReflectionPolicy
    {
        public static string? SivarcServiceProblem(string release, string? service)
        {
            const string provider = "Siemens.Engineering.SiVArc.SivarcDataProvider";
            var suffix = service?.Trim();
            return OptionalEngineeringCapabilities.BlocksSivarcProvider(release)
                && !string.IsNullOrEmpty(suffix) && provider.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                ? OptionalEngineeringCapabilities.SivarcBlockDefinitionProblem(release) : null;
        }

        // ADR 0060 D4: the supplied V21.1 SDK has no CFC, DCC or TestSuite module. Another file of that name is never loaded for it.
        // A split release without the tools of such a product has no module for it.
        private static readonly (string Module, string Tool, string Namespace, string[] Services)[] OptionalProducts =
        {
            ("CFC", "ExchangeCfcCharts", "Siemens.Engineering.SW.FunctionCharts.", new[] { "ChartProvider", "ChartProviderS7" }),
            ("DCC", "ListDccCharts", "Siemens.Engineering.MC.Drives.Dcc.", new[] { "DriveControlChartContainer" }),
            ("TestSuite", "ListTestSuiteCases", "Siemens.Engineering.TestSuite.", new[] { "TestSuiteService" }),
        };

        public static string[] AbsentModules(string release)
            => TiaRelease.Find(release)?.SplitAssemblies != true ? new string[0]
                : Array.ConvertAll(Array.FindAll(OptionalProducts, product => !ReleaseToolFamilies.Available(release, product.Tool)),
                    product => product.Module);

        // Why a service type can never be resolved on this release, or null. The worker and the host refuse it before any native lookup.
        public static string? ServiceProblem(string release, string? service)
        {
            if (SivarcServiceProblem(release, service) is string problem) return problem;
            string name = service?.Trim() ?? "";
            var absent = AbsentModules(release);
            if (name.Length == 0) return null;
            foreach (var product in Array.FindAll(OptionalProducts, product => Array.IndexOf(absent, product.Module) >= 0))
                if (name.StartsWith(product.Namespace, StringComparison.OrdinalIgnoreCase) || Array.Exists(product.Services, type =>
                    name.Equals(type, StringComparison.OrdinalIgnoreCase)
                    || ("." + product.Namespace + type).EndsWith("." + name, StringComparison.OrdinalIgnoreCase)))
                    return product.Module + " services are unavailable on " + TiaRelease.Get(release).DisplayName + ": its supplied Openness API has no "
                        + product.Module + " module.";
            return null;
        }

        // Reflection is not an alternate write route around confirmation/offline/incident guards.
        // CLR getters and the existing read methods remain available.
        public static string? GuardedWriteRefusal(string typeName, string method, int argumentCount)
        {
            if (method.StartsWith("Get", StringComparison.OrdinalIgnoreCase)
                || method.StartsWith("get_", StringComparison.OrdinalIgnoreCase)
                || method.StartsWith("Is", StringComparison.OrdinalIgnoreCase)
                || method.StartsWith("Can", StringComparison.OrdinalIgnoreCase)
                || method.Equals("ToString", StringComparison.OrdinalIgnoreCase) || method.Equals("Equals", StringComparison.OrdinalIgnoreCase)
                || method.Equals("CheckValidity", StringComparison.OrdinalIgnoreCase)) return null;
            if (method.Equals("ProtectProject", StringComparison.OrdinalIgnoreCase) || method.Equals("UnprotectProject", StringComparison.OrdinalIgnoreCase))
                return "Project protection writes are not exposed through reflection. Use GetProjectProtection / ManageProjectUserManagement for the guarded " +
                    "project-protection surface.";
            // V21.1 Save(ProjectSaveMode) can overwrite the file as a new version (ADR 0060 D3); the parameterless Save never does.
            if (argumentCount > 0 && method.Equals("Save", StringComparison.OrdinalIgnoreCase)
                && typeName is "Siemens.Engineering.Project" or "Siemens.Engineering.ProjectBase" or "Siemens.Engineering.Library.UserGlobalLibrary"
                || argumentCount > 1 && typeName == "Siemens.Engineering.ValidateAndRepairService")
                return "Save with a save mode is not exposed: it can upgrade the project or library to a new version. Use SaveProject or ManageGlobalLibrary.";
            string? tool = null;
            if (typeName.StartsWith("Siemens.Engineering.SafetyValidation.", StringComparison.Ordinal))
                tool = "ManageSafetyActivationTest / ManageSafetyFunction / ManageSafetyFunctionCondition";
            else if (typeName.StartsWith("Siemens.Engineering.Safety.", StringComparison.Ordinal))
            {
                if (typeName == "Siemens.Engineering.Safety.GlobalSettings")
                {
                    if (argumentCount == 0
                            && (method.Equals("SafetyModificationsPossible", StringComparison.OrdinalIgnoreCase) || method
                                .Equals("GenerationOfDefaultFailsafeProgram", StringComparison.OrdinalIgnoreCase)
                        || method.Equals("ManagementOfFailsafeInSoftwareUnitsEnvironment", StringComparison.OrdinalIgnoreCase) || method
                            .Equals("UsernameForFChangeHistory", StringComparison.OrdinalIgnoreCase))) return null;
                    tool = "ManageSafetyGlobalSettings";
                }
                else tool = typeName == "Siemens.Engineering.Safety.SafetyPrintout" ? "ExportSafetyPrintout" : "ManagePlcSafety";
            }
            else if (typeName.StartsWith("Siemens.Engineering.Umac.", StringComparison.Ordinal))
                tool = "ManageProjectUserManagement / ManageUmcUsers / ManagePasswordPolicy";
            else if (typeName.StartsWith("Siemens.Engineering.Security.", StringComparison.Ordinal))
                tool = "ManagePlcCertificate / ManageSyslogServers / ManagePasswordPolicy";
            else if (typeName.StartsWith("Siemens.Engineering.AdvancedProtection.", StringComparison.Ordinal)) tool = "GetProjectProtection";
            else if (typeName.StartsWith("Siemens.Engineering.HW.DeviceUserGroup", StringComparison.Ordinal)) tool = "ManageDeviceUserGroup";
            else if (typeName == "Siemens.Engineering.MC.Drives.SafetyAcceptanceTestProvider") tool = "ManageDriveSafetyAcceptanceTest";
            else if (typeName == "Siemens.Engineering.MC.Drives.DFI.SafetyCommissioning" || typeName == "Siemens.Engineering.MC.Drives.DFI.FunctionInUse")
                tool = "ManageDriveFunctions";
            else if (typeName == "Siemens.Engineering.SW.Blocks.PlcBlockProtectionProvider") tool = "ManagePlcBlockProtection";
            else if (typeName == "Siemens.Engineering.SW.Blocks.PlcBlockWriteProtectionProvider") tool = "ManagePlcBlockWriteProtection";
            else if (typeName == "Siemens.Engineering.HmiUnified.Library.ScriptModuleType") tool = "ManageLibraryType";
            else if (typeName == "Siemens.Engineering.Library.Types.LibraryTypeVersion" && method.Equals("Release", StringComparison.OrdinalIgnoreCase))
                tool = "ManageLibraryTypeVersion";
            else if (typeName.StartsWith("Siemens.Engineering.HW.Features.", StringComparison.Ordinal))
            {
                string name = typeName.Substring("Siemens.Engineering.HW.Features.".Length);
                if (name.StartsWith("PlcAccess", StringComparison.Ordinal) || name == "PlcMasterSecretConfigurator") tool = "ManagePlcProtection";
                else if (name.IndexOf("PasswordPolicy", StringComparison.Ordinal) >= 0) tool = "ManagePasswordPolicy";
                else
                    if (name.IndexOf("UserManagement", StringComparison.Ordinal) >= 0 || name.StartsWith("User", StringComparison.Ordinal) || name
                        .StartsWith("Role", StringComparison.Ordinal))
                    tool = "ManageDeviceUsers / ManageDeviceUserGroup";
                else if (name.IndexOf("SysLog", StringComparison.OrdinalIgnoreCase) >= 0) tool = "ManageSyslogServers";
                else if (name.IndexOf("Certificate", StringComparison.Ordinal) >= 0) tool = "ManagePlcCertificate";
                else if (name.IndexOf("Watch", StringComparison.Ordinal) >= 0 || name.IndexOf("Force", StringComparison.Ordinal) >= 0) tool =
                    "ManageWatchForceTableWebAccess";
            }
            return tool == null ? null : "Reflection writes to " + typeName + " are refused. Use the guarded " + tool + " tool.";
        }

        public static string? ReflectionRefusal(string? service, string? method)
        {
            const string type = "Siemens.Engineering.CrossReference.CrossReferenceService";
            var suffix = (service ?? "").Trim();
            bool matches = suffix.Length > 0 && (type.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                || suffix.IndexOf("CrossReference", StringComparison.OrdinalIgnoreCase) >= 0);
            return matches || string.Equals(method, "GetCrossReferences", StringComparison.OrdinalIgnoreCase)
                ? "Native PLC cross references cannot be accessed through reflection. Use GetPlcCrossReferences for target and consistency checks."
                : null;
        }
    }

    public sealed class OpennessReflectionRequest
    {
        public string Operation { get; set; } = "";
        public string ObjectKind { get; set; } = "";
        public string ObjectPath { get; set; } = "";
        public string SoftwarePath { get; set; } = "";
        public string PropertyPath { get; set; } = "";
        public string ServiceTypeSuffix { get; set; } = "";
        public string MethodName { get; set; } = "";
        public HardwareScalar[]? Arguments { get; set; }
        public int Limit { get; set; } = 200;
        public bool AllowWrite { get; set; }
    }

    public sealed class OpennessMember
    {
        public string? Name { get; set; }
        public string? Kind { get; set; }
        public string? Type { get; set; }
        public string? Signature { get; set; }
    }

    public class OpennessObservation
    {
        public string Message { get; set; } = "";
        public Dictionary<string, object?> Meta { get; set; } = new Dictionary<string, object?>();
        public string? ObjectKind { get; set; }
        public string? ObjectPath { get; set; }
        public string? TypeName { get; set; }
        public IEnumerable<OpennessMember>? Members { get; set; }
        public string? ValueType { get; set; }
        public object? Value { get; set; }
        public string? Collection { get; set; }
        public IEnumerable<string>? Items { get; set; }
    }

    public sealed class OpennessReflectionReply : IWorkerOperationReply
    {
        public static OpennessReflectionReply? RefuseUnavailableService(string release, OpennessReflectionRequest request)
            => request.Operation is "InvokeService" or "DescribeService"
                && OpennessReflectionPolicy.ServiceProblem(release, request.ServiceTypeSuffix) is string problem
                ? new OpennessReflectionReply { Failure = new PlcSoftwareFailure { Code = "NotSupportedOnVersion", Message = problem } } : null;

        public OpennessObservation? Observation { get; set; }
        public PlcSoftwareFailure? Failure { get; set; }
        public bool MayHaveChanged { get; set; }
        public bool OutcomeUnknown { get; set; }
    }
}
