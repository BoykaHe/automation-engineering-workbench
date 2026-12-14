using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.VersionControl;
using TiaMcp.Adapters.Native.Vci;

internal static class VciExportFixture
{
    // V16 rc.6 experiment, rows 28–30, 36 and 41–43.
    internal const string Disposed = "Access to a disposed object of type 'Siemens.Engineering.VersionControl.IndividualObjectSynchronizationStatus'"
        + " is not possible. The object is no longer available.";
    private const string Deleted = "Error when calling method 'UpdateStatus' of type " + IndividualObjectSynchronizationStatus.NativeType
        + " The file is deleted";

    internal static object WorkspaceFileStatus(DirectoryInfo root, string release)
    {
        var workspace = new Workspace(root);
        var project = new Project();
        project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
        var adapter = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" };
        string xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MCP_RC_FC.xml"));
        foreach (var stem in new[] { "MappedByStem", "MappedByFileName" })
        {
            File.WriteAllText(Path.Combine(root.FullName, stem + ".xml"), xml);
            var block = new PlcBlock { Name = stem };
#if OPENNESS_VCI_MODERN
            workspace.ConnectObject(block, root, stem == "MappedByStem" ? stem : stem + ".xml", "S7DCL");
#else
            var mapping = new WorkspaceMapping(workspace, stem + ".xml", block);
            mapping.Status.State = CompareState.Equal;
            workspace.Mappings.Add(mapping);
#endif
        }
        var mapped = adapter.GetVersionControlStatus(changedOnly: false);
        void AddFiles(int low, int high)
        {
            for (int i = high; i >= low; i--)
                File.WriteAllText(Path.Combine(root.FullName, $"Block{i:D3}.xml"), xml);
        }
        AddFiles(1, 20);
        var twenty = adapter.GetVersionControlStatus();
        AddFiles(21, 205);
        var many = adapter.GetVersionControlStatus();
        workspace.RootPath = new DirectoryInfo(Path.Combine(root.FullName, "Unavailable"));
        var unavailable = adapter.GetVersionControlStatus();

        // Keep the individual mapping paths readable while the workspace reports a malformed root.
        workspace.RootPath = root;
        var reported = new Workspace(root);
#if OPENNESS_VCI_MODERN
        reported.MappedObjects.AddRange(workspace.MappedObjects);
#else
        reported.Mappings.AddRange(workspace.Mappings);
#endif
        project.Vci.WorkspaceGroup.Workspaces[0] = reported;
        object InvalidRoot(string suffix)
        {
            reported.RootPath = (DirectoryInfo)new ReportedDirectory(root.FullName + "\\" + suffix).GetTransparentProxy();
            return adapter.GetVersionControlStatus(changedOnly: false);
        }
        var cases = new Dictionary<string, object> {
            ["mapped"] = mapped, ["twenty"] = twenty, ["many"] = many, ["unavailable"] = unavailable,
            ["invalidCharacter"] = InvalidRoot("bad|root"), ["midPathColon"] = InvalidRoot("bad:root")
        };
#if OPENNESS_VCI_MODERN
        reported.RootPath = root;
        reported.MappedObjects[0].FileNameWithoutExtension = "Bad|Stem";
        cases["invalidMapping"] = adapter.GetVersionControlStatus(changedOnly: false);
#endif
        return cases;
    }

    // A local DirectoryInfo constructor validates the path before status can read FullName.
    private sealed class ReportedDirectory(string path) : RealProxy(typeof(DirectoryInfo))
    {
        public override IMessage Invoke(IMessage message)
        {
            var call = (IMethodCallMessage)message;
            if (call.MethodName != "get_FullName") throw new NotSupportedException(call.MethodName);
            return new ReturnMessage(path, null, 0, call.LogicalCallContext, call);
        }
    }

#if OPENNESS_VCI_MODERN
    // Mirrors the two 4.5.0 project walks: 46 structural nodes and four individual PLC mappings.
    private static object SiteWalk(DirectoryInfo root, string release)
    {
        var project = new Project { Name = "Project" };
        var workspace = new Workspace(root) { ExportFormat = "SimaticML" };
        project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
        var adapter = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" };
        void AddDevice(string name, Software software, int items)
        {
            var device = new Device { Name = name };
            project.Devices.Add(device);
            var cpu = new DeviceItem { Name = name };
            cpu.Container.Software = software;
            device.DeviceItems.Add(cpu);
            for (int i = 1; i < items; i++)
            {
                var port = new DeviceItem { Name = "Port" + i };
                port.Container.Software = null!;
                device.DeviceItems.Add(port);
            }
        }
        var plc = new PlcSoftware { Name = "PLC" };
        AddDevice("PLC", plc, 19);
        AddDevice("Classic", new Siemens.Engineering.Hmi.HmiTarget { Name = "HMI_RT_1" }, 8);
        AddDevice("Unified", new Siemens.Engineering.HmiUnified.HmiSoftware { Name = "HMI_RT_2" }, 9);
        plc.BlockGroup.Blocks.Add(new PlcBlock { Name = "Main" });
        plc.BlockGroup.Blocks.Add(new PlcBlock { Name = "FC_Add" });
        plc.TagTableGroup.TagTables.Add(new PlcTagTable { Name = "Default" });
        plc.TagTableGroup.TagTables.Add(new PlcTagTable { Name = "RT_Tags" });
        WritesXml(workspace, plc.BlockGroup.Blocks.Concat<Exportable>(plc.TagTableGroup.TagTables));

        var queried = new List<string>();
        int lookups = 0;
        workspace.MappedObjects.BeforeLookup = () => lookups++;
        // V20 records each mapping lookup in the native call order: export, verify, connect, find.
        if (release == "20") workspace.MappedObjects.Lookup = target => workspace.Calls.Add("Find:" + ((NamedObject)target).Name);
        workspace.QueryFormats = target => {
            queried.Add(((NamedObject)target).Name);
            if (target is not Exportable) throw new EngineeringTargetInvocationException("The Object {0} is not supported");
        };
        var preview = adapter.ConnectProjectToWorkspace();
        var apply = adapter.ConnectProjectToWorkspace(dryRun: false);
        var repeat = adapter.ConnectProjectToWorkspace(dryRun: false);
        var files = root.GetFiles().Select(file => file.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        return new { preview, apply, repeat, queried, lookups, workspace.Calls, files };
    }

    // The SDK's own Export writes the object's SimaticML. V20 calls it before ConnectObject; V21 never does.
    private static void WritesXml(Workspace workspace, IEnumerable<Exportable> items, Func<Exportable, string>? content = null)
    {
        string block = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MCP_RC_FC.xml"));
        foreach (var item in items)
        {
            string xml = content?.Invoke(item) ?? (item is PlcTagTable
                ? "<Document><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>" + item.Name + "</Name></AttributeList></SW.Tags.PlcTagTable></Document>"
                : block.Replace("MCP_RC_FC", item.Name));
            item.Write = (file, options) => {
                workspace.Calls.Add("Export:" + file.Name + ":" + options);
                File.WriteAllText(file.FullName, xml);
            };
        }
    }

    // V20 PLC XML: Export, content proof, ConnectObject and Find, each with its own failure. V21 keeps Workspace.ExportObject.
    private static Dictionary<string, object> ExportBeforeConnect(DirectoryInfo parent, string release)
    {
        const string native = "Error when calling method 'ExportObject' of type 'Siemens.Engineering.VersionControl.Workspace'.";
        var cases = new Dictionary<string, object>();
        foreach (string key in new[] { "fresh", "reuse", "differs", "nameConflict", "exportRefused", "exportWroteThenThrew",
            "connectThrowsAbsent", "connectThrowsPresent", "returnedMismatch", "readBackMissing", "uncertainProof", "nonXml",
            "connectNonRefusal", "connectSnapshotChanged", "readBackThrows", "exportLeavesNoRegularFile", "proofDiffersAfterExport",
            "fileVanishedBeforeProof", "connectThrowsElsewhere" })
        {
            var root = parent.CreateSubdirectory(key);
            var project = new Project { Name = "Project" };
            var workspace = new Workspace(root) { ExportFormat = key == "nonXml" ? "SIMATIC SD" : "SimaticML" };
            project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
            var adapter = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" };
            var device = new Device { Name = "PLC" };
            var cpu = new DeviceItem { Name = "PLC" };
            device.DeviceItems.Add(cpu);
            project.Devices.Add(device);
            var plc = (PlcSoftware)cpu.Container.Software;
            plc.Name = "PLC";
            var first = new PlcBlock { Name = key == "nameConflict" ? "FC_Same" : "FC_Add" };
            var second = new PlcBlock { Name = key == "nameConflict" ? "FC_Same" : "Main" };
            // The walk pops the last child first: second is visited before first.
            plc.BlockGroup.Blocks.Add(first);
            plc.BlockGroup.Blocks.Add(second);
            var table = new PlcTagTable { Name = "默认变量表" };
            plc.TagTableGroup.TagTables.Add(table);
            if (key == "fresh")
            {
                // Other object kinds keep Workspace.ExportObject on V20.
                var module = new DeviceItem { Name = "Module" };
                module.Container.Software = new Software { Name = "Extension" };
                device.DeviceItems.Add(module);
                workspace.Whole = module.Container.Software;
            }
            WritesXml(workspace, new Exportable[] { first, second, table },
                key == "nameConflict" ? item => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MCP_RC_FC.xml"))
                    .Replace("MCP_RC_FC", item == first ? "FC_Same" : "FC_Same_Other") : null);
            bool connected = false;
            workspace.MappedObjects.Lookup = target => {
                workspace.Calls.Add("Find:" + ((NamedObject)target).Name);
                if (key == "readBackThrows" && connected && target == second)
                    throw new EngineeringTargetInvocationException("Error when calling method 'Find' of type 'MappedObjectComposition'.");
            };
            string stem = "PLC_" + second.Name;
            string file = Path.Combine(root.FullName, stem + ".xml");
            string recorded = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MCP_RC_FC.xml"));
            if (key == "reuse") File.WriteAllText(file, recorded.Replace("MCP_RC_FC", "Main"));
            if (key == "differs") File.WriteAllText(file, recorded.Replace("MCP_RC_FC", "Other"));
            var write = second.Write;
            if (key == "exportRefused")
                second.Write = (target, options) => {
                    workspace.Calls.Add("Export:" + target.Name + ":" + options);
                    throw new EngineeringTargetInvocationException("Error when calling method 'Export' of type 'Siemens.Engineering.SW.Blocks.PlcBlock'.");
                };
            if (key == "exportWroteThenThrew")
                second.Write = (target, options) => {
                    write(target, options);
                    if (target.Name == stem + ".xml")
                        throw new EngineeringTargetInvocationException(native, new[] {
                            "The object cannot be exported in the current state.", @"Export log: password=fixture-secret C:\PrivateFixture\Main.xml" });
                };
            if (key == "uncertainProof")
                second.Write = (target, options) => {
                    if (target.Name == "object.xml") throw new EngineeringObjectDisposedException("Access to a disposed object of type 'PlcBlock'.");
                    write(target, options);
                };
            string connectFailure = native.Replace("ExportObject", "ConnectObject");
            if (key == "connectThrowsAbsent")
                workspace.BeforeConnect = name => { if (name == stem) throw new EngineeringTargetInvocationException(connectFailure); };
            if (key == "connectThrowsPresent")
                workspace.Connected = mapping => {
                    if (mapping.FileNameWithoutExtension == stem) throw new EngineeringTargetInvocationException(connectFailure);
                };
            if (key == "returnedMismatch")
                workspace.Connected = mapping => { if (mapping.FileNameWithoutExtension == stem) mapping.DirectoryPath = root.CreateSubdirectory("Other"); };
            if (key == "connectNonRefusal")
                workspace.BeforeConnect = name => { if (name == stem) throw new EngineeringObjectDisposedException("Access to a disposed object."); };
            if (key == "connectSnapshotChanged")
                workspace.BeforeConnect = name => {
                    if (name != stem) return;
                    File.WriteAllText(Path.Combine(root.FullName, "Partial.xml"), "<Document/>");
                    throw new EngineeringTargetInvocationException(connectFailure);
                };
            if (key == "readBackThrows") workspace.Connected = mapping => connected |= mapping.FileNameWithoutExtension == stem;
            if (key == "exportLeavesNoRegularFile")
                second.Write = (target, options) => {
                    workspace.Calls.Add("Export:" + target.Name + ":" + options);
                    Directory.CreateDirectory(target.FullName);
                    throw new EngineeringTargetInvocationException(native);
                };
            if (key == "proofDiffersAfterExport")
                second.Write = (target, options) => {
                    write(target, options);
                    if (target.Name != stem + ".xml") File.WriteAllText(target.FullName, recorded.Replace("MCP_RC_FC", "Changed"));
                };
            if (key == "fileVanishedBeforeProof")
                second.Write = (target, options) => workspace.Calls.Add("Export:" + target.Name + ":" + options);
            if (key == "connectThrowsElsewhere")
                workspace.Connected = mapping => {
                    if (mapping.FileNameWithoutExtension != stem) return;
                    mapping.FileNameWithoutExtension = stem + "_Other";
                    throw new EngineeringTargetInvocationException(connectFailure);
                };
            if (key == "readBackMissing")
                workspace.Connected = mapping => {
                    if (mapping.FileNameWithoutExtension != stem) return;
                    // The returned mapping is right, but the composition now holds another file name for the same object.
                    workspace.MappedObjects.Remove(mapping);
                    workspace.MappedObjects.Add(new MappedObject { Target = mapping.Target, DirectoryPath = mapping.DirectoryPath,
                        FileNameWithoutExtension = stem + "_Moved", FileFormat = mapping.FileFormat });
                };
            var preview = adapter.ConnectProjectToWorkspace();
            var previewAgain = adapter.ConnectProjectToWorkspace();
            var previewCalls = workspace.Calls.ToArray();
            var previewFiles = root.GetFiles().Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            workspace.Calls.Clear();
            var apply = adapter.ConnectProjectToWorkspace(dryRun: false);
            cases[key] = new { preview, repeatedPreview = previewAgain, previewCalls, previewFiles, apply, workspace.Calls,
                files = root.GetFiles().Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
                mappings = workspace.MappedObjects.Select(m => m.FileNameWithoutExtension).ToArray() };
        }
        return cases;
    }

    private sealed class DeviceProxy(int id, Action? beforeComparison = null) : Device
    {
        private int Id => id;
        public override bool Equals(object? obj)
        {
            beforeComparison?.Invoke();
            return obj is DeviceProxy other && other.Id == Id;
        }
        public override int GetHashCode() => Id;
    }

    private static object ReacquiredMappings(DirectoryInfo root, int? newTargetId, string release)
    {
        var project = new Project { Name = "Project" };
        var workspace = new Workspace(root);
        var fresh = new Workspace(root);
        project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
        var covered = new DeviceProxy(1) { Name = "Covered" };
        var cpu = new DeviceItem { Name = "CPU" };
        ((PlcSoftware)cpu.Container.Software).BlockGroup.Blocks.Add(new PlcBlock { Name = "Owned" });
        covered.DeviceItems.Add(cpu);
        project.Devices.Add(covered);
        var next = new Device { Name = "Other" };
        var module = new DeviceItem { Name = "Module" };
        module.Container.Software = new Software { Name = "Extension" };
        next.DeviceItems.Add(module);
        project.Devices.Add(next);
        bool OriginalDisposed() => project.Vci.WorkspaceGroup.Workspaces[0] != workspace;
        var original = new DeviceProxy(1, () => {
            if (OriginalDisposed()) throw new ObjectDisposedException("Device");
        });
        workspace.MappedObjects.Add(new MappedObject { Target = original, DirectoryPath = root, FileNameWithoutExtension = "Covered" });
        if (newTargetId is int id)
            fresh.MappedObjects.Add(new MappedObject { Target = new DeviceProxy(id), DirectoryPath = root, FileNameWithoutExtension = "Covered" });
        workspace.QueryFormats = target => {
            if (target != module.Container.Software) return;
            project.Vci.WorkspaceGroup.Workspaces[0] = fresh;
            throw new EngineeringNotSupportedException("Not supported");
        };
        var result = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" }.ConnectProjectToWorkspace(dryRun: newTargetId == 1);
        return new { result, Disposed = OriginalDisposed(), workspace.Calls, freshCalls = fresh.Calls };
    }

    private static object WholeMappings(DirectoryInfo root, string release)
    {
        var project = new Project { Name = "Project" };
        var workspace = new Workspace(root) { ExportFormat = "SimaticML" };
        project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
        var adapter = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" };
        foreach (int id in new[] { 1, 2 })
        {
            var device = new DeviceProxy(id) { Name = "Device" + id };
            project.Devices.Add(device);
            var item = new DeviceItem { Name = "CPU" };
            device.DeviceItems.Add(item);
            ((PlcSoftware)item.Container.Software).BlockGroup.Blocks.Add(new PlcBlock { Name = "FC" + id });
        }
        var mapped = new MappedObject { Target = new DeviceProxy(1), DirectoryPath = root, FileNameWithoutExtension = "Device1" };
        workspace.MappedObjects.Add(mapped);
        var queried = new List<string>();
        workspace.QueryFormats = target => queried.Add(((NamedObject)target).Name);
        var preview = adapter.ConnectProjectToWorkspace();
        mapped.ReadTarget = () => throw new UnauthorizedAccessException();
        var unreadable = adapter.ConnectProjectToWorkspace(dryRun: false);
        mapped.ReadTarget = null;
        mapped.Target = null!;
        var missing = adapter.ConnectProjectToWorkspace(dryRun: false);
        workspace.MappedObjects.Clear();
        project.Devices.RemoveAt(0);
        workspace.Whole = new Software { Name = "Extension" };
        project.Devices[0].DeviceItems[0].Container.Software = (Software)workspace.Whole;
        var whole = adapter.ConnectProjectToWorkspace(dryRun: false);
        return new { preview, unreadable, missing, whole, queried, workspace.Calls,
            refreshed = ReacquiredMappings(root.CreateSubdirectory("refresh"), 1, release),
            replaced = ReacquiredMappings(root.CreateSubdirectory("replaced"), 2, release),
            lost = ReacquiredMappings(root.CreateSubdirectory("lost"), null, release) };
    }

    private static object RefusalWalk(DirectoryInfo root, int start, int count, string diagnostic, string release)
    {
        var project = new Project { Name = "Project" };
        var workspace = new Workspace(root) { ExportFormat = "SimaticML" };
        project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
        var adapter = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" };
        var device = new Device { Name = "PLC" };
        var item = new DeviceItem { Name = "CPU" };
        project.Devices.Add(device);
        device.DeviceItems.Add(item);
        var plc = (PlcSoftware)item.Container.Software;
        plc.Name = "PLC";
        for (int i = 0; i < 4; i++) plc.BlockGroup.Blocks.Add(new PlcBlock { Name = "Block" + i });
        WritesXml(workspace, plc.BlockGroup.Blocks);
        for (int i = start; i < start + count; i++)
        {
            var module = new DeviceItem { Name = "Module" + i };
            module.Container.Software = new Software { Name = "Extension" + i };
            device.DeviceItems.Add(module);
        }
        var queried = new List<string>();
        workspace.QueryFormats = target => {
            queried.Add(((NamedObject)target).Name);
            if (target is Software) throw new EngineeringNotSupportedException("Not supported. " + diagnostic);
        };
        var preview = adapter.ConnectProjectToWorkspace();
        var apply = adapter.ConnectProjectToWorkspace(dryRun: false);
        var repeat = adapter.ConnectProjectToWorkspace(dryRun: false);
        // The first inserted extension is visited last, beyond row 64 in the full case.
        var last = device.DeviceItems[1].Container.Software;
        workspace.QueryFormats = target => {
            if (target == last) throw new EngineeringTargetInvocationException("The Object {0} is not supported");
            if (target is Software) throw new EngineeringNotSupportedException("Not supported");
        };
        var lateFailure = adapter.ConnectProjectToWorkspace();
        return new { preview, apply, repeat, queried, workspace.Calls, lateFailure };
    }

    internal static object FormatQueries(DirectoryInfo root, string release)
    {
        const string diagnostic = "Error when calling method 'GetSupportedFileFormats' of type 'Siemens.Engineering.VersionControl.Workspace'. "
            + @"The Object {0} is not supported. C:\PrivateFixture\Panel.xml";
        var project = new Project { Name = "Project" };
        var workspace = new Workspace(root) { ExportFormat = "SimaticML" };
        project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
        var adapter = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" };
        var device = new Device { Name = "PLC" };
        var item = new DeviceItem { Name = "CPU" };
        project.Devices.Add(device);
        device.DeviceItems.Add(item);
        var plc = (PlcSoftware)item.Container.Software;
        plc.Name = "PLC";
        for (int i = 0; i < 4; i++) plc.BlockGroup.Blocks.Add(new PlcBlock { Name = "Block" + i });
        WritesXml(workspace, plc.BlockGroup.Blocks);
        for (int i = 0; i < 39; i++) project.DeviceGroups.Add(new DeviceUserGroup { Name = "Group" + i });

        workspace.QueryFormats = target => {
            if (target is not Exportable) throw new EngineeringNotSupportedException(diagnostic);
        };
        var cases = new Dictionary<string, object> {
            ["preview"] = adapter.ConnectProjectToWorkspace(),
            ["site"] = SiteWalk(root.CreateSubdirectory("site"), release),
            ["wholeMappings"] = WholeMappings(root.CreateSubdirectory("whole"), release),
            ["exportBeforeConnect"] = ExportBeforeConnect(root.CreateSubdirectory("connect"), release),
            ["allRefusals"] = RefusalWalk(root.CreateSubdirectory("all"), 0, 46, diagnostic, release),
            ["firstRefusals"] = RefusalWalk(root.CreateSubdirectory("first"), 0, 23, diagnostic, release),
            ["lastRefusals"] = RefusalWalk(root.CreateSubdirectory("last"), 23, 23, diagnostic, release),
            ["walkLimit"] = adapter.ConnectProjectToWorkspace(maxObjects: 2),
            ["apply"] = adapter.ConnectProjectToWorkspace(dryRun: false),
            ["repeat"] = adapter.ConnectProjectToWorkspace(dryRun: false),
            ["calls"] = workspace.Calls
        };
        for (int i = 39; i < 54; i++) project.DeviceGroups.Add(new DeviceUserGroup { Name = "Group" + i });
        cases["evidenceLimit"] = adapter.ConnectProjectToWorkspace();
        project.DeviceGroups.Clear();
        var extension = new DeviceItem { Name = "Module" };
        extension.Container.Software = new Software { Name = "Extension" };
        device.DeviceItems.Add(extension);
        foreach (var exception in new Dictionary<string, Exception> {
            ["unknown"] = new InvalidOperationException(diagnostic),
            ["invocation"] = new EngineeringTargetInvocationException(diagnostic),
            ["invocationCause"] = new EngineeringTargetInvocationException(diagnostic, new EngineeringNotSupportedException(diagnostic)),
            ["denied"] = new EngineeringSecurityException(diagnostic),
            ["unavailable"] = new EngineeringObjectDisposedException(diagnostic),
            ["abort"] = new EngineeringUserAbortException(diagnostic),
            ["wrapped"] = new InvalidOperationException(diagnostic, new EngineeringNotSupportedException(diagnostic)),
            ["wrappedInvocation"] = new System.Reflection.TargetInvocationException(diagnostic, new EngineeringNotSupportedException(diagnostic)),
            ["nested"] = new InvalidOperationException(diagnostic, new UnauthorizedAccessException()),
            ["sdkNested"] = new EngineeringNotSupportedException(diagnostic, new UnauthorizedAccessException())
        })
        {
            workspace.QueryFormats = target => { if (target == extension.Container.Software) throw exception.Value; };
            cases[exception.Key] = adapter.ConnectProjectToWorkspace();
        }
        device.DeviceItems.Remove(extension);
        IEnumerable<string> Interrupted()
        {
            yield return "SimaticML";
            throw new EngineeringNotSupportedException(diagnostic);
        }
        var attempts = new VciExportAttempts();
        var row = attempts.BeginFormat(1, "container");
        int refusals = 0;
        var formats = attempts.ReadFormats(Interrupted, true, false, _ => refusals++, row);
        cases["enumeration"] = new { row, formats, refusals, failed = attempts.QueryRefusals, attempts.UnsupportedContainers };

        var nullAttempts = new VciExportAttempts();
        var nullRow = nullAttempts.BeginFormat(1, "container");
        int nullRefusals = 0;
        var missingFormats = nullAttempts.ReadFormats(() => null, true, false, _ => nullRefusals++, nullRow);
        cases["nullResult"] = new { nullRow, missingFormats, nullRefusals, nullAttempts.QueryRefusals };

        workspace.QueryFormats = target => { if (target is Exportable) throw new EngineeringNotSupportedException(diagnostic); };
        cases["leaf"] = adapter.ConnectProjectToWorkspace();

        // A folder and a filtered device have no item. A duplicate notice precedes the actual mapping line.
        workspace.QueryFormats = null;
        project.UngroupedDevicesGroup.Devices.Add(new Device { Name = "Other" });
        plc.BlockGroup.Blocks[3] = new PlcBlock { Name = "Block3" };
        cases["offset"] = adapter.ConnectProjectToWorkspace(deviceFilter: "PLC");
        return cases;
    }
#endif

    internal static object Run(DirectoryInfo parent, string release)
    {
        bool refreshesKnownState = release == "16";
#if !OPENNESS_VCI_MODERN
        const string typeXml = "<Document><SW.Types.PlcStruct ID=\"0\"><AttributeList><Name>MCP_RC_B</Name>"
            + "</AttributeList></SW.Types.PlcStruct></Document>";
#endif
        var replies = new Dictionary<string, object>();
        foreach (var scenario in new[] { "equal", "unknown", "unequal", "collision", "exportRefused", "createRefused", "lookupRefused",
            "syncRefused", "nativeSuccess", "repair", "repairRefused", "reuse", "newStatusRefused", "seedDisposed", "seedAbort", "seedConnection",
            "seedNonrecoverable", "sameName", "differentXml", "mixed-reuse", "rc7-comment", "rc7-member", "rc7-after-preview",
            "rc7-reconnect", "rc7-sidecar", "rc7-after-create", "rc7-inconsistent", "rc7-fallback-differs", "catch-prior", "unlisted-status", "duplicate-status"
#if OPENNESS_VCI_INITIAL
            , "multipleDisconnected", "manyDisconnected"
#endif
#if OPENNESS_VCI_MODERN
            , "container-format-refusal", "leaf-format-refusal", "ungrouped-format-refusal", "disconnected-status"
#endif
        })
        {
            var root = parent.CreateSubdirectory(scenario);
            var workspace = new Workspace(root);
            var project = new Project { Name = "Project" };
            project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
            var adapter = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" };
            var device = new Device { Name = "MCP_RC_PLC" };
            if (scenario == "lookupRefused") project.Devices.Add(new Device { Name = "PendingDevice" });
            project.Devices.Add(device);
            var item = new DeviceItem { Name = device.Name };
            device.DeviceItems.Add(item);
            var plc = (PlcSoftware)item.Container.Software;
            plc.Name = device.Name;
            var block = new PlcBlock { Name = scenario.StartsWith("rc7-", StringComparison.Ordinal) ? "MCP_RC_FC5" : "MCP_RC_FC" };
            if (scenario == "rc7-member") block.Name = "MCP_RC_DB5";
            plc.BlockGroup.Blocks.Add(block);
#if OPENNESS_VCI_MODERN
            if (scenario.EndsWith("-format-refusal", StringComparison.Ordinal))
            {
                if (scenario == "ungrouped-format-refusal")
                {
                    project.Devices.Remove(device);
                    project.UngroupedDevicesGroup.Devices.Add(device);
                }
                var extension = new DeviceItem { Name = "Module" };
                extension.Container.Software = new Software { Name = device.Name };
                device.DeviceItems.Add(extension);
                var queried = new List<string>();
                workspace.QueryFormats = target => {
                    string name = ((NamedObject)target).Name;
                    queried.Add(name);
                    if (target == device || scenario == "leaf-format-refusal" && target == block
                        || scenario == "container-format-refusal" && target == extension.Container.Software)
                        throw new EngineeringTargetInvocationException(name + " refused");
                };
                replies[scenario] = new { reply = adapter.ConnectProjectToWorkspace(dryRun: true), queried };
                continue;
            }
#endif
            if (scenario == "catch-prior")
            {
                var inner = new IOException(@"Catalog lookup refused. password=fixture-credential. File C:\PrivateFixture\Panel.xml");
                var refusal = new InvalidOperationException("Outer workspace refusal", inner);
                var direct = new VersionControlAdapter(() => throw refusal) { ExportsXmlBeforeConnect = release == "20" };
                replies["catch-direct"] = new { reply = direct.ConnectProjectToWorkspace(dryRun: false) };

                bool lookupFailed = false;
                void RefuseLookup() { lookupFailed = true; throw refusal; }
#if OPENNESS_VCI_MODERN
                workspace.MappedObjects.BeforeLookup = RefuseLookup;
#else
                workspace.Mappings.BeforeLookup = RefuseLookup;
#endif
                var prior = new VersionControlAdapter(() => lookupFailed ? throw new IOException("Workspace reacquisition failed.") : project)
                    { ExportsXmlBeforeConnect = release == "20" };
                replies[scenario] = new { reply = prior.ConnectProjectToWorkspace(dryRun: false) };
                continue;
            }
            var file = Path.Combine(root.FullName, device.Name + "_" + block.Name + ".xml");
            string xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MCP_RC_FC.xml"));
            if (scenario == "duplicate-status")
            {
                File.WriteAllText(file, xml);
#if OPENNESS_VCI_MODERN
                string stem = Path.GetFileNameWithoutExtension(file);
                var stale = workspace.ConnectObject(block, root, stem, "xml");
                stale.Status.ReadError = new ObjectDisposedException(nameof(MappedObject));
                workspace.ConnectObject(block, root, stem, "xml");
#else
                var stale = new WorkspaceMapping(workspace, Path.GetFileName(file), block);
                stale.Status.RefreshError = new EngineeringObjectDisposedException(Disposed);
                workspace.Mappings.Add(stale);
                var live = new WorkspaceMapping(workspace, Path.GetFileName(file), block);
                live.Status.State = CompareState.Equal;
                live.Status.RefreshesKnownState = refreshesKnownState;
                workspace.Mappings.Add(live);
#endif
                replies.Add(scenario, new { reply = adapter.GetVersionControlStatus(changedOnly: false), filtered = adapter.GetVersionControlStatus() });
                continue;
            }
            if (scenario == "unlisted-status")
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                File.WriteAllText(file, xml);
#if OPENNESS_VCI_MODERN
                workspace.ConnectObject(block, root, stem, "SimaticML");
#else
                var listed = new WorkspaceMapping(workspace, stem + ".xml", block);
                listed.Status.State = CompareState.Equal;
                workspace.Mappings.Add(listed);
#endif
                File.WriteAllText(Path.Combine(root.CreateSubdirectory("Nested").FullName, "Nested.xml"), xml);
                File.WriteAllText(Path.Combine(root.FullName, stem + ".xml.bak"), xml);
                var fullyMapped = adapter.GetVersionControlStatus();
                string unlisted = Path.Combine(root.FullName, "MCP_RC_PLC_MCP_RC_FC2.XML");
                File.WriteAllText(unlisted, xml.Replace("MCP_RC_FC", "MCP_RC_FC2"));
                var original = File.ReadAllBytes(unlisted);
                var reply = adapter.GetVersionControlStatus();
                replies.Add(scenario, new { fullyMapped, reply, preserved = original.SequenceEqual(File.ReadAllBytes(unlisted)) });
                continue;
            }
            if (scenario.StartsWith("rc7-", StringComparison.Ordinal))
                xml = xml.Replace("MCP_RC_FC", "MCP_RC_FC5").Replace("</SW.Blocks.FC>",
                    "<ObjectList><MultilingualText ID=\"1\" CompositionName=\"Comment\"><ObjectList>"
                    + "<MultilingualTextItem ID=\"2\" CompositionName=\"Items\"><AttributeList><Culture>zh-CN</Culture><Text />"
                    + "</AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList></SW.Blocks.FC>");
            if (scenario == "rc7-member")
                xml = "<Document><Engineering version=\"V18\"/><SW.Blocks.GlobalDB ID=\"0\"><AttributeList>"
                    + "<Name>MCP_RC_DB5</Name><ProgrammingLanguage>DB</ProgrammingLanguage><Interface>"
                    + "<Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"Static\">"
                    + "<Member Name=\"Count\" Datatype=\"Int\"><Comment><MultiLanguageText Lang=\"zh-CN\"></MultiLanguageText></Comment></Member>"
                    + "</Section></Sections></Interface></AttributeList></SW.Blocks.GlobalDB></Document>";
            block.Write = (target, options) =>
            {
                workspace.Calls.Add("Export:" + target.Name + ":" + options);
                if (scenario == "seedDisposed") throw new EngineeringObjectDisposedException("Disposed");
                if (scenario == "seedAbort") throw new EngineeringUserAbortException("Aborted");
                if (scenario == "seedConnection") throw new EndOfStreamException("Connection lost");
                if (scenario == "seedNonrecoverable") throw new NonRecoverableException("Nonrecoverable");
                if (scenario == "rc7-fallback-differs" && options == ExportOptions.None)
                    throw new EngineeringTargetInvocationException("Export without defaults refused.");
                if (scenario is "exportRefused" or "rc7-inconsistent")
                    throw new EngineeringTargetInvocationException("MCP_RC_FC [FC1] object(s) is not consistent");
                File.WriteAllText(target.FullName, xml);
            };
            if (scenario == "rc7-inconsistent")
            {
                block.IsConsistent = false;
                File.WriteAllText(file, xml);
            }
            if (scenario == "sameName") plc.BlockGroup.Blocks.Add(new PlcBlock { Name = block.Name, Write = block.Write });
            workspace.Mappings.RefuseInitialStatus = scenario == "newStatusRefused";
            workspace.Mappings.InitialState = scenario is "unknown" or "newStatusRefused" ? CompareState.Unknown
                : scenario is "unequal" or "syncRefused" ? CompareState.Unequal : CompareState.Equal;
            workspace.Mappings.RefreshesKnownState = refreshesKnownState;
            if (scenario == "mixed-reuse")
            {
                File.WriteAllText(file, xml);
                string otherXml = xml.Replace("MCP_RC_FC", "NewFC");
                plc.BlockGroup.Blocks.Add(new PlcBlock { Name = "NewFC", Write = (target, _) => File.WriteAllText(target.FullName, otherXml) });
#if !OPENNESS_VCI_INITIAL
                workspace.Mappings.InitialState = CompareState.Unknown;
                workspace.Mappings.WriteOnSync = target => File.WriteAllText(target.FullName, otherXml);
#endif
            }
            if (scenario == "nativeSuccess")
            {
                workspace.Mappings.InitialState = CompareState.Unknown;
                workspace.Mappings.WriteOnSync = target => File.WriteAllText(target.FullName, xml);
            }
            workspace.Mappings.RefuseCreate = scenario is "createRefused" or "lookupRefused";
            workspace.Mappings.RefuseLookupAfterCreate = scenario == "lookupRefused";
            workspace.Mappings.RefuseSync = scenario == "syncRefused";
#if OPENNESS_VCI_MODERN
            if (scenario == "disconnected-status")
            {
                var disposed = workspace.ConnectObject(block, root, "Motor", "xml");
                disposed.Status.ReadError = new ObjectDisposedException(nameof(MappedObject));
                replies.Add(scenario, new { reply = adapter.GetVersionControlStatus() });
                continue;
            }
            if (scenario == "seedDisposed")
            {
                var first = workspace.ExportObject(block, root, "Motor", "xml");
                first.Status.State = CompareState.Unequal;
                first.Status.OnSynchronized = () => throw new EngineeringObjectDisposedException("Mapped object disposed");
                var next = workspace.ExportObject(new PlcType(), root, "Speed", "xml");
                next.Status.State = CompareState.Unequal;
                var reply = adapter.SyncVersionControlWorkspace(dryRun: false);
                replies.Add(scenario, new { reply, states = workspace.MappedObjects.Select(mapping => mapping.Status.Calls) });
                continue;
            }
            if (scenario == "repair")
            {
                var first = workspace.ExportObject(block, root, "Motor", "xml");
                first.Status.State = CompareState.Unequal;
                first.Status.ReadError = new EngineeringTargetInvocationException("First status unavailable password=fixture-password");
                var second = workspace.ExportObject(new PlcType(), root, "Speed", "xml");
                second.Status.State = CompareState.Unequal;
                second.Status.ReadError = new EngineeringTargetInvocationException("Second status unavailable");
                var preview = adapter.SyncVersionControlWorkspace(dryRun: true, changedOnly: false);
                var reply = adapter.SyncVersionControlWorkspace(dryRun: false, changedOnly: false);
                replies.Add(scenario, new { preview, reply, states = workspace.MappedObjects.Select(m => m.Status.Calls) });
                continue;
            }
#else
#if OPENNESS_VCI_INITIAL
            if (scenario == "repairRefused")
            {
                var mapping = new WorkspaceMapping(workspace, "MCP_RC_PLC_MCP_RC_FC.xml", block);
                mapping.Status.RefreshError = new EngineeringTargetInvocationException(Deleted);
                workspace.Mappings.Add(mapping);
                var reply = adapter.SyncVersionControlWorkspace(dryRun: false);
                replies.Add(scenario, new { reply, workspace.Calls, states = mapping.Status.Calls,
                    contents = File.Exists(file) ? File.ReadAllText(file) : null });
                continue;
            }
#endif
            if (scenario == "repair")
            {
                var nested = root.CreateSubdirectory("Types");
                var repair = new WorkspaceMapping(workspace, @"\Types\MCP_RC_PLC_MCP_RC_B.xml", new PlcType { Name = "MCP_RC_B" });
                var existing = new WorkspaceMapping(workspace, @"\MCP_RC_PLC_默认变量表.xml", new PlcTagTable { Name = "默认变量表" });
                ((PlcType)repair.LinkedProjectObject).Write = (target, options) =>
                {
                    workspace.Calls.Add("Export:" + target.Name + ":" + options);
                    File.WriteAllText(target.FullName, typeXml);
                    repair.Status.RefreshError = null;
                };
                repair.Status.RefreshError = new EngineeringTargetInvocationException(Deleted + " password=fixture-password " + new string('界', 1600));
                existing.Status.State = CompareState.Unequal;
                File.WriteAllText(Path.Combine(root.FullName, "MCP_RC_PLC_默认变量表.xml"), "existing contents");
                var stale = new WorkspaceMapping(workspace, "MCP_RC_PLC_MCP_RC_A.xml");
                stale.Status.RefreshError = new EngineeringObjectDisposedException(Disposed);
                var storedEqual = new WorkspaceMapping(workspace, "Stored.Equal.xml", new PlcBlock { Name = "Stored.Equal" });
                storedEqual.Status.State = CompareState.Equal;
                workspace.Mappings.AddRange(new[] { stale, repair, existing, storedEqual });
                var preview = adapter.SyncVersionControlWorkspace(dryRun: true, changedOnly: false);
                var previewCalls = workspace.Calls.ToArray();
                var changedPreview = adapter.SyncVersionControlWorkspace(dryRun: true, changedOnly: true);
                var mappedPath = Path.Combine(nested.FullName, "MCP_RC_PLC_MCP_RC_B.xml");
                File.WriteAllText(mappedPath, typeXml);
                var presentPreview = adapter.SyncVersionControlWorkspace(dryRun: true, changedOnly: false);
                File.Delete(mappedPath);
                var reply = adapter.SyncVersionControlWorkspace(dryRun: false, changedOnly: false);
                replies.Add(scenario, new { preview, changedPreview, presentPreview, previewCalls, reply, workspace.Calls,
                    states = workspace.Mappings.Select(m => m.Status.Calls).ToArray(),
                    repaired = File.Exists(Path.Combine(nested.FullName, "MCP_RC_PLC_MCP_RC_B.xml")),
                    storedFileExists = File.Exists(Path.Combine(root.FullName, "Stored.Equal.xml")),
                    original = File.ReadAllText(Path.Combine(root.FullName, "MCP_RC_PLC_默认变量表.xml")) });
                continue;
            }
#endif
            if (scenario.StartsWith("rc7-", StringComparison.Ordinal))
            {
#if OPENNESS_VCI_MODERN
                workspace.ExportFormat = "SimaticML";
#endif
                string marker = scenario == "rc7-member" ? "other content" : "vci7 prewritten";
                string edited = scenario == "rc7-member" ? xml.Replace("</MultiLanguageText>", marker + "</MultiLanguageText>")
                    : xml.Replace("<Text />", "<Text>" + marker + "</Text>");
                if (!edited.Contains(marker)) throw new InvalidDataException("No empty multilingual text in the recorded XML.");
                if (scenario == "rc7-reconnect")
                {
                    // The official export is semantically equal. Reusing it must preserve the operator's bytes, including the BOM.
                    File.WriteAllText(file, xml, new System.Text.UTF8Encoding(true));
#if OPENNESS_VCI_MODERN
                    workspace.ConnectObject(new PlcBlock(), root, Path.GetFileNameWithoutExtension(file), "xml");
#else
                    var stale = new WorkspaceMapping(workspace, Path.GetFileName(file));
                    stale.Status.RefreshError = new EngineeringObjectDisposedException(Disposed);
                    workspace.Mappings.Add(stale);
#endif
                    workspace.Calls.Clear();
                }
                if (scenario is "rc7-comment" or "rc7-member" or "rc7-fallback-differs") File.WriteAllText(file, edited);
#if OPENNESS_VCI_INITIAL
                if (scenario == "rc7-member")
                {
                    var stale = new WorkspaceMapping(workspace, Path.GetFileName(file));
                    stale.Status.RefreshError = new EngineeringObjectDisposedException(Disposed);
                    workspace.Mappings.Add(stale);
                    // V16/V17: the import changed the project's Static.Count comment, leaving the workspace DB5 stale.
                    xml = xml.Replace("V18", refreshesKnownState ? "V16" : "V17");
                    File.WriteAllText(file, xml);
                    xml = xml.Replace("</MultiLanguageText>", "vci7 member</MultiLanguageText>");
                    string fb = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MCP_RC_FB.xml"));
                    File.WriteAllText(Path.Combine(root.FullName, device.Name + "_MCP_RC_FB.xml"), fb);
                    plc.BlockGroup.Blocks.Add(new PlcBlock { Name = "MCP_RC_FB", Write = (target, _) => File.WriteAllText(target.FullName, fb) });
                }
#endif
#if OPENNESS_VCI_MODERN
                if (scenario == "rc7-sidecar")
                {
                    workspace.ExportFormat = "SIMATIC SD";
                    file = Path.ChangeExtension(file, ".s7res");
                    File.WriteAllText(file, marker);
                }
#endif
                var preview = adapter.ConnectProjectToWorkspace();
                if (scenario == "rc7-after-preview") File.WriteAllText(file, edited);
                if (scenario == "rc7-after-create")
                    workspace.Mappings.AfterCreate = target => File.WriteAllText(target.FullName, edited);
                var original = File.Exists(file) ? File.ReadAllBytes(file) : null;
                workspace.Calls.Clear();
                var reply = adapter.ConnectProjectToWorkspace(dryRun: false);
                var connectedStatus = adapter.GetVersionControlStatus(changedOnly: true);
                replies.Add(scenario, new { preview, reply, status = connectedStatus, workspace.Calls,
                    preserved = original != null && File.ReadAllBytes(file).SequenceEqual(original),
                    commentAfterCreate = scenario == "rc7-after-create" && File.Exists(file) && File.ReadAllText(file) == edited });
                continue;
            }
#if OPENNESS_VCI_INITIAL
            if (scenario is "multipleDisconnected" or "manyDisconnected")
            {
                int count = scenario == "multipleDisconnected" ? 2 : 32;
                for (int index = 0; index < count; index++)
                {
                    string name = "MCP_RC_FC_" + index.ToString("D2");
                    string filename = device.Name + "_" + name + ".xml";
                    string current = xml.Replace("MCP_RC_FC", name);
                    File.WriteAllText(Path.Combine(root.FullName, filename), current.Replace("<Name>" + name, "<Name>Old_" + name));
                    workspace.Mappings.Add(new WorkspaceMapping(workspace, filename));
                    plc.BlockGroup.Blocks.Add(new PlcBlock { Name = name, Write = (target, _) => File.WriteAllText(target.FullName, current) });
                }
                if (scenario == "multipleDisconnected")
                {
                    var write = block.Write;
                    block.Write = (_, _) => throw new EngineeringUserAbortException("Interrupted during the remaining export");
                    replies["uncertainDisconnected"] = new { reply = adapter.ConnectProjectToWorkspace(dryRun: false) };
                    block.Write = write;
                }
                replies[scenario] = new { reply = adapter.ConnectProjectToWorkspace(dryRun: false) };
                continue;
            }
#endif
            if (scenario == "differentXml")
            {
                var target = new DirectoryInfo(Path.Combine(root.FullName, "MCP_RC_Ws"));
                workspace.RootPath = target;
                replies["rc7-missing-workspace"] = new { reply = adapter.ConnectProjectToWorkspace(),
                    apply = adapter.ConnectProjectToWorkspace(dryRun: false) };
                File.WriteAllText(target.FullName, "occupied root");
                replies["file-workspace"] = new { reply = adapter.ConnectProjectToWorkspace(), apply = adapter.ConnectProjectToWorkspace(dryRun: false),
                    contents = File.ReadAllText(target.FullName), calls = workspace.Calls.ToArray() };
                workspace.RootPath = root;
            }
            var absent = adapter.ConnectProjectToWorkspace();
            if (scenario == "collision") File.WriteAllText(file, "existing contents");
            if (scenario == "differentXml") File.WriteAllText(file, xml.Replace("<Name>MCP_RC_FC</Name>", "<Name>Other</Name>"));
            if (scenario == "reuse") File.WriteAllText(file, xml);
            var plan = adapter.ConnectProjectToWorkspace();
            var before = workspace.Calls.ToArray();
            var apply = VersionControlAdapter.WithWriteOutcome(new TiaMcp.Adapters.Contracts.VersionControlRequest
                { Operation = "ConnectProjectToWorkspace", DryRun = false }, adapter.ConnectProjectToWorkspace(dryRun: false));
            replies.Add(scenario, new { absent, preview = plan, before, reply = apply, workspace.Calls,
                states = workspace.Mappings.Select(m => m.Status.Calls).ToArray(),
                contents = File.Exists(file) ? File.ReadAllText(file) : null });
        }
#if !OPENNESS_VCI_MODERN
        replies.Add("proof", VciProofFixture.Run(parent, release));
        replies.Add("sequences", VciProofFixture.ProofAfterOtherOperations(parent, release));
        replies.Add("invalidPaths", VciProofFixture.UncheckableFiles(parent, true, release));
        replies.Add("unreadableRoot", VciProofFixture.UncheckableFiles(parent, false, release));
#endif
        return replies;
    }
}
