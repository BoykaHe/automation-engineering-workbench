using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.McpSdk;

internal static class HardwareContractsTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true };

    internal static void Run(Assembly server, Action<bool, string> check)
    {
        var names = new Dictionary<string, string> {
            ["AddDevice"] = "CreateDevice", ["AddDeviceWithFallback"] = "CreateHardwareDevice",
            ["AddGsdDeviceWithProbe"] = "CreateGsdDevice", ["AddHardwareCatalogDeviceWithProbe"] = "CreateHardwareCatalogDevice",
            ["DumpDeviceAttributes"] = "GetDeviceAttributes", ["GetDevices"] = "ListDevices",
            ["SetCpuCommonSettings"] = "SetPlcCpuSettings" };
        foreach (var name in new[] { "GetDeviceInfo", "GetDeviceItemInfo", "GetDeviceItemTree",
            "SetDeviceItemAttribute", "ValidateAutomationContext", "SearchInstalledGsdDevices", "SearchHardwareCatalog",
            "GetDevicePlugLocations",
            "PlugDeviceItem", "ExportDeviceAml", "ImportDeviceAml", "BuildDeviceAmlDocument", "ManageHardwareObject" }) names[name] = name;
        var group = new[] { "ProjectLifecycleDeviceTools", "HardwareDevicesTools", "HardwareAmlTools", "HardwareManagementTools", "ModulesTools" }
            .Select(n => server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol." + n, true)!)
            .SelectMany(t => t.GetMethods(All)).Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null).ToArray();
        CheckFamilyHardwareRetirement(server, check);
        foreach (var pair in names)
        {
            check(group.Count(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name == pair.Value) == 1,
                "P6-12 registers one V4 name: " + pair.Value);
            if (pair.Key != pair.Value) check(!group.Any(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name == pair.Key),
                "P6-12 removes the alias: " + pair.Key);
        }
        JsonObject Body(object result) => ((CallToolResult)result).Structured()!.AsObject();
        var mapper = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol.HardwareContract", true)!.GetMethod("Map", All)!;
        var responseType = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol.ResponseMessage", true)!;
        JsonObject Map(string name, string meta, bool write = false, bool current = false)
            =>
                Body(mapper
                    .Invoke(null, new object[] {
                        name, JsonSerializer.Deserialize("{\"message\":\"fixture\",\"meta\":" + meta + "}", responseType, Json)!, write, current })!);
        foreach (var sample in new[] {
            ("PlugDeviceItem", "{\"success\":false,\"reason\":\"VerifyFailed\",\"mayHaveChanged\":true,\"verified\":false}", true, "unknown"),
            ("SetPlcCpuSettings", "{\"success\":false,\"mayHaveChanged\":true,\"applied\":[{\"attribute\":\"A\"}],\"rejected\":[{\"attribute\":\"B\"}]}", true,
                    "partial"),
            ("SetPlcCpuSettings", "{\"success\":true,\"writeOutcomeUnknown\":true,\"applied\":[{}]}", true, "unknown"),
            ("ManageHardwareObject", "{\"success\":false,\"mayHaveChanged\":false}", true, "rejected-before-operation") })
        {
            var result = Map(sample.Item1, sample.Item2, sample.Item3);
            check((string?)result["meta"]!["outcome"] == sample.Item4, "P6-12 maps execution evidence: " + sample.Item1 + "/" + sample.Item4);
            check((bool)result["ok"]! == (sample.Item4 == "succeeded"), "P6-12 never promotes partial/unknown to success");
        }
        var creation = Map("CreateDevice", "{\"success\":true,\"name\":\"PLC_1\"}", true, true);
        check((string?)creation["meta"]!["behaviorPolicy"] == "current" && creation["meta"]!["warnings"]!.AsArray().Count == 1,
            "P6-12 device creation discloses current native policy");
        var candidate = Map("BuildDeviceAmlDocument", "{\"success\":true,\"importVerified\":false}", true);
        check(candidate["meta"]!["warnings"]!.AsArray().Any(w => (string?)w!["code"] == "CANDIDATE_ONLY"),
                "P6-12 AML build remains an unverified import candidate");
    }

    internal static void CheckFamilyHardwareRetirement(Assembly engine, Action<bool, string> check)
    {
        var families = typeof(TiaMcp.Adapters.Contracts.ReleaseToolFamilies);
        var family = families.GetMethod("ForTool")!.Invoke(null, new object[] { "GetDeviceAddressing" })!;
        var tools = (string[])family.GetType().GetProperty("Tools")!.GetValue(family)!;
        check(tools.Length == 5, "G4 F19 has five shared declarations");
        var all = ((System.Collections.IEnumerable)families.GetField("All")!.GetValue(null)!).Cast<object>()
            .Where(f => new[] { "F18", "F19", "F20", "F21" }.Contains((string)f.GetType().GetProperty("Name")!.GetValue(f)!))
            .SelectMany(f => (string[])f.GetType().GetProperty("Tools")!.GetValue(f)!).ToArray();
        check(all.Length == 46 && all.Distinct().Count() == 46, "G4 B2 and F19 retain all 46 shared declarations including unavailable APIs");
        foreach (var name in new[] {
                "HardwareAmlService", "HardwareManagementService", "HardwareDevicesService", "HardwareNetworkPortService", "HardwareServicesPortService" })
            check(!engine.GetType("TiaMcp.ToolPipeline.Siemens.Services." + name, true)!.GetFields(All)
                    .Any(f => f.FieldType.FullName == "TiaMcp.ToolPipeline.Siemens.IEngineeringSession"), "G4 managed port has no native session: " + name);
    }
}
