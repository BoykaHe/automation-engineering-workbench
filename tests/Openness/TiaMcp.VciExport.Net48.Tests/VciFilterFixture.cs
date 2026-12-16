using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.VersionControl;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Vci;

// Four mapped blocks of one PLC below a station with a slash in its name. Every reply carries the native calls of each mapping.
internal static class VciFilterFixture
{
    internal static object Run(DirectoryInfo root, string release)
    {
        var project = new Project { Name = "Line" };
        var workspace = new Workspace(root);
        project.Vci.WorkspaceGroup.Workspaces.Add(workspace);
        var adapter = new VersionControlAdapter(() => project) { ExportsXmlBeforeConnect = release == "20" };
        var station = new Device { Name = "S7-1500/ET200MP station_1", Parent = project };
        var cpu = new DeviceItem { Name = "PLC_1", Parent = station };
        cpu.Container.OwnedBy = cpu;
        var plc = new PlcSoftware { Name = "PLC_1", Parent = cpu.Container };
        var blocks = new PlcBlockSystemGroup { Name = "Program blocks", Parent = plc };
        var motors = new PlcBlockUserGroup { Name = "Motors", Parent = blocks };
        var states = new Dictionary<string, IndividualObjectSynchronizationStatus>();
        PlcBlock? Map(string name, IEngineeringObject? group, string file)
        {
            var block = group == null ? null : new PlcBlock { Name = name, Parent = group };
            File.WriteAllText(Path.Combine(root.FullName, file + ".xml"), "<Document/>");
#if OPENNESS_VCI_MODERN
            var mapping = new MappedObject { Target = block!, DirectoryPath = root, FileNameWithoutExtension = file };
            if (block == null) mapping.ReadTarget = () => throw new EngineeringTargetInvocationException("The mapped object is not available.");
            workspace.MappedObjects.Add(mapping);
#else
            var mapping = new WorkspaceMapping(workspace, file + ".xml", block);
            workspace.Mappings.Add(mapping);
#endif
            mapping.Status.State = CompareState.Unequal;
            states.Add(name, mapping.Status);
            return block;
        }
        Map("Main", blocks, "PLC_1_Program blocks_Main");
        Map("FB_Motor", motors, "PLC_1_Motors_FB_Motor");
        Map("FB_Pump", motors, "PLC_1_Motors_FB_Pump");

        var replies = new Dictionary<string, object>();
        void Record(string scenario, VersionControlResult reply)
        {
            replies.Add(scenario, new { reply, folderReads = plc.NameReads + blocks.NameReads + motors.NameReads,
                calls = states.Where(s => s.Value.Calls.Count > 0).ToDictionary(s => s.Key, s => s.Value.Calls.ToArray()) });
            foreach (var status in states.Values) status.Calls.Clear();
            plc.NameReads = blocks.NameReads = motors.NameReads = 0;
        }
        VersionControlResult Status(string[]? objects, string[]? files = null) => adapter.GetVersionControlStatus("", true, objects, files);
        VersionControlResult Sync(bool dryRun, string[]? objects) => VersionControlAdapter.WithWriteOutcome(
            new VersionControlRequest { Operation = "SynchronizeVersionControlWorkspace", DryRun = dryRun },
            adapter.SyncVersionControlWorkspace("ProjectToWorkspace", "", dryRun, true, objects, null));

        Record("folder", Status(new[] { "plc_1/program blocks/motors", "Missing" }));
        Record("none", Status(new[] { "PLC_1/Program blocks/Motor" }));
        Record("syncNone", Sync(false, new[] { "Missing" }));
        Map("Gone", null, "PLC_1_Gone");
        Record("all", Status(null));
        Record("empty", Status(Array.Empty<string>(), Array.Empty<string>()));
        Record("station", Status(new[] { "S7-1500/ET200MP station_1/PLC_1/Program blocks/Main" }));
        Record("name", Status(new[] { "FB_*" }));
        Record("file", Status(null, new[] { "PLC_1_Gone.xml" }));
        Record("both", Status(new[] { "Main" }, new[] { "PLC_1_Gone" }));
        Record("partOfName", Status(new[] { "FB_Mot", "FB_Pump" }));
        Record("tooMany", Status(Enumerable.Range(0, 101).Select(i => "Block" + i).ToArray()));
        Record("blank", Status(new[] { " " }));
        Record("preview", Sync(true, new[] { "PLC_1/Program blocks/Motors" }));
        Record("previewOther", Sync(true, new[] { "Main" }));
        Record("apply", Sync(false, new[] { "PLC_1/Program blocks/Motors" }));

        // A disconnected object whose parent is disposed, and one whose name is refused.
        Map("Disposed", motors, "PLC_1_Motors_Disposed")!.ReadParent =
            () => throw new EngineeringObjectDisposedException("Access to a disposed object");
        var refused = Map("Refused", motors, "PLC_1_Motors_Refused")!;
        refused.NameError = new EngineeringTargetInvocationException("Name refused");
        foreach (string name in new[] { "FB_Motor", "FB_Pump" }) states[name].State = CompareState.Unequal;
        Record("uncheckedStatus", Status(new[] { "FB_*" }));
        Record("uncheckedByFile", Status(new[] { "Main" }, new[] { "PLC_1_Motors_Disposed" }));
        Record("uncheckedNone", Status(new[] { "Missing" }));
        Record("uncheckedPreview", Sync(true, new[] { "FB_*" }));
        Record("uncheckedApply", Sync(false, new[] { "FB_*" }));
        // The plain .NET exception counts only when it names the mapping, as in the status of V20 and V21.
#if OPENNESS_VCI_MODERN
        refused.NameError = new ObjectDisposedException(nameof(MappedObject));
#else
        refused.NameError = new ObjectDisposedException(nameof(WorkspaceMapping));
#endif
        Record("uncheckedPlainDisposed", Status(new[] { "Main" }));
        refused.NameError = new ObjectDisposedException("TiaPortal");
        Record("portalDisposed", Status(new[] { "Main" }));
        refused.NameError = new EndOfStreamException("The worker connection closed.");
        Record("connectionLost", Sync(false, new[] { "FB_*" }));
        return replies;
    }
}
