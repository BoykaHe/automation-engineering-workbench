using TiaMcp.Adapters.Native.Engineering;
using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW.Blocks;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Hardware;
using static TiaMcp.Adapters.Hardware.HardwareAddressPrimitives;

namespace TiaMcp.Adapters
{
    public sealed partial class HardwareDeviceOperations
    {
        // Transitional engines supply their existing shared-session hooks. Older
        // PlcWorkers execute the same native algorithm with their own session.
        public Func<IDisposable>? AcquireEngineeringEditAccess { get; set; }
        public Func<bool>? EngineeringProjectMissing { get; set; }
        public Func<string, string, object?>? ResolveEngineeringBlock { get; set; }
        public Action<string>? SharedFamilyMutationIdentity { get; set; }

        public HardwareIpReply ReadHardwareIpAddress(string devicePath)
        {
            Check(); HardwareAddressingPolicy.RequireAvailable(ReleaseKey, "GetDeviceIpAddress");
            if (HardwareProjectMissing()) return new HardwareIpReply { Message = "No project open." };
            // The original service checked the binding, then GetDevice checked it
            // again before entering its path resolver. Retain both checks.
            var device = HardwareProjectMissing() ? null : HardwareLegacyDevice(devicePath);
            if (device == null) return new HardwareIpReply { Device = devicePath, Message = $"Device not found: '{devicePath}'." };
            var nodes = new List<HardwareIpNode>();
            foreach (var root in device.DeviceItems)
                foreach (var n in FindNetworkNodes(root))
                {
                    var subnet = TryGetPropertyValue(n.Node, "ConnectedSubnet");
                    nodes.Add(new HardwareIpNode {
                        NodeName = TryGetName(n.Node) ?? "<unnamed>",
                        Address = ReadNodeAddress(n.Node) ?? string.Empty,
                        NodeType = TryGetPropertyValue(n.Node, "NodeType")?.ToString() ?? string.Empty,
                        ConnectedSubnet = TryGetName(subnet) ?? subnet?.ToString() ?? string.Empty,
                        InterfacePath = n.Path, IsIndustrialEthernet = IsIndustrialEthernetNode(n.Node)
                    });
                }
            nodes = HardwareIpNodes.Unique(nodes).ToList();
            string FirstAddress(bool ieOnly) => nodes.Where(n => !ieOnly || n.IsIndustrialEthernet)
                .Select(n => n.Address).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? string.Empty;
            var primary = FirstAddress(true);
            if (primary.Length == 0) primary = FirstAddress(false);
            var reply = new HardwareIpReply { Found = nodes.Count > 0, Device = device.Name ?? devicePath,
                IpAddress = primary, Nodes = nodes.ToArray() };
            var prefix = Native.Hardware.ProjectDeviceWalk.DevicePathPrefix(
                project!.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, device);
            if (prefix != null)
                foreach (var node in nodes) node.InterfacePath = prefix + "/" + node.InterfacePath;
            return reply;
        }

        internal HardwareObject ExactHardware(string[] devicePath, string[] itemPath)
        {
            HardwareAddressingPolicy.ValidatePath(devicePath, true);
            HardwareAddressingPolicy.ValidatePath(itemPath, false);
            var device = Native.Hardware.ProjectDeviceWalk.ResolveDevice(
                project!.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, devicePath, legacyText: false)
                ?? throw Native.Hardware.ProjectDeviceWalk.MissingDevice(
                    project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, devicePath);
            HardwareObject current = device;
            foreach (var name in itemPath)
            {
                var next = Find(current.DeviceItems, name)
                    ?? current.Items.Cast<object?>().FirstOrDefault(i => i is DeviceItem d && string.Equals(d.Name, name, StringComparison.Ordinal))
                    ?? throw new HardwareAddressingException("NotFound", "Device item not found: " + name + " (children of " + current.Name + ": " + string
                            .Join(", ", current.DeviceItems.Select(d => d.Name).Concat(current.Items.OfType<DeviceItem>().Select(d => d.Name)).Distinct()
                                .Take(20))
                            + ").");
                current = (DeviceItem)next;
            }
            return current;
        }

        public HardwareAddressingReply ReadHardwareAddressing(string[] devicePath, string[] itemPath, int offset = 0, int limit = 100)
        {
            Check(); HardwareAddressingPolicy.RequireAvailable(ReleaseKey, "GetDeviceAddressing");
            return RunHardwareAddressStep("GetDeviceAddressing", meta => {
                HardwareAddressingPolicy.ValidatePage(offset, limit);
                var owner = ExactHardware(devicePath, itemPath);
                var reads = new HardwareItemReads();
                meta["ownerPath"] = reads.OwnerPath(owner); meta["ownerType"] = owner.GetType().Name;
                meta["hwIdentifiers"] = Items(owner.HwIdentifiers).Cast<HwIdentifier>().Select(id => HwIdentifierRow(id, reads)).ToArray();
                var rows = new List<Dictionary<string, object?>>();
                var registered = Array.Empty<Dictionary<string, object?>>();
                if (owner is DeviceItem item)
                {
                    rows.AddRange(Items(item.Addresses).Cast<Address>().Select(address => AddressRow(address, reads)));
                    var addressController = ((IEngineeringServiceProvider)item).GetService<AddressController>();
                    var hwController = ((IEngineeringServiceProvider)item).GetService<HwIdentifierController>();
                    meta["isAddressController"] = addressController != null; meta["isHwIdentifierController"] = hwController != null;
                    if (addressController != null)
                    {
                        meta["registeredAddresses"] = registered = Items(addressController.RegisteredAddresses).Cast<Address>()
                            .Select(address => RegisteredAddressRow(address, reads)).ToArray();
                    }
                    if (hwController != null)
                        meta["registeredHwIdentifiers"] = Items(hwController.RegisteredHwIdentifiers).Cast<HwIdentifier>()
                            .Select(h => { var r = HwIdentifierRow(h, reads); r["ownerPath"] = reads.OwnerPath(h); return r; }).ToArray();
                }
                var page = rows.Skip(offset).Take(limit).ToArray();
                meta["records"] = page; meta["expectedCount"] = rows.Count; meta["actualCount"] = page.Length;
                meta["offset"] = offset; meta["limit"] = limit;
                meta["nextOffset"] = offset + page.Length < rows.Count ? (int?)(offset + page.Length) : null;
                meta["truncated"] = offset + page.Length < rows.Count;
                // Attributes TIA itself declares unsupported are part of a complete answer; a page or any other failed read is not.
                var incomplete = new List<string>();
                if (offset != 0) incomplete.Add("offset");
                if (offset + page.Length < rows.Count) incomplete.Add("limit");
                if (page.Concat(registered).Any(row => ReadFailed((Dictionary<string, object?>)row["attributes"]!)))
                    incomplete.Add("address-attributes-not-read");
                if (reads.Failed) incomplete.Add("owner-or-slot-not-read");
                if (reads.OwnerPathUnresolved) incomplete.Add("owner-path-not-resolved");
                if (reads.SlotSearchLimited) incomplete.Add("slot-search-limit");
                if (incomplete.Count != 0) meta["incompleteReasons"] = incomplete.ToArray();
                meta["apiCallSuccess"] = true; meta["dataComplete"] = incomplete.Count == 0;
                meta["scope"] =
                    "Address StartAddress/Length/IoType, controller owner paths and official dynamic attributes; HwIdentifiers; " +
                    "AddressController/HwIdentifierController registrations when the item is a controller.";
                return "Addressing of the hardware object read; no modification.";
            }, writing: false);
        }

        public HardwareAddressingReply UpdateHardwareAddress(HardwareAddressUpdate update, bool dryRun = true)
        {
            Check(); HardwareAddressingPolicy.RequireAvailable(ReleaseKey, "SetDeviceAddress");
            if (update.DryRun != dryRun) throw new ArgumentException("Conflicting hardware preview mode.");
            return RunHardwareAddressStep("SetDeviceAddress", meta => {
                if (!HardwareAddressingPolicy.IoTypes.Contains(update.IoType)) throw new ArgumentException("Invalid ioType.");
                if (update.StartAddress < 0) throw new ArgumentException("startAddress identifies the existing address (>= 0).");
                using var access = dryRun ? null : AcquireEngineeringEditAccess != null ? AcquireEngineeringEditAccess() : Portal()
                    .ExclusiveAccess(ExclusiveAccessText());
                var item = ExactHardware(update.DevicePath, update.ItemPath) as DeviceItem
                    ?? throw HardwareServicesPolicy.Argument("itemPathJson", "must address a DeviceItem (nonempty path).");
                var wanted = (AddressIoType)Enum.Parse(typeof(AddressIoType), update.IoType);
                var matches = Items(item.Addresses).Cast<Address>().Where(a => a.IoType == wanted && a.StartAddress == update.StartAddress).Take(2).ToArray();
                if (matches.Length != 1)
                    throw new HardwareAddressingException("NotFound", matches.Length == 0 ? "No address with that IoType/StartAddress on the item."
                        : "Ambiguous address identity.");
                var address = matches[0];
                meta["dryRun"] = dryRun; meta["ownerPath"] = HardwareOwnerPath(item); meta["before"] = AddressRow(address);
                meta["restrictions"] =
                    "Changing StartAddress may move the opposite IoType of the same module and never rewires tags; packed addresses are unsupported.";
                OB? ob = null;
#if PLC_ADDRESS_PROCESS_IMAGE_SERVICE
                global::Siemens.Engineering.SW.ProcessImageProvider? processImage = null;
#endif
                if (!string.IsNullOrEmpty(update.ProcessImageObName))
                {
                    if (string.IsNullOrWhiteSpace(update.SoftwarePath) || update.SoftwarePath.Length > 256 || update.SoftwarePath != update.SoftwarePath.Trim())
                        throw new ArgumentException("softwarePath must be an exact nonempty name without surrounding whitespace.");
                    ob =
                        (ResolveEngineeringBlock != null ? ResolveEngineeringBlock(update.SoftwarePath, update.ProcessImageObName)
                            : HardwareBlock(update.SoftwarePath, update.ProcessImageObName)) as OB
                        ?? throw new HardwareAddressingException("NotFound", "OB not found in the PLC software: " + update.ProcessImageObName);
#if PLC_ADDRESS_PROCESS_IMAGE_SERVICE
                    processImage = address.GetService<global::Siemens.Engineering.SW.ProcessImageProvider>()
                        ?? throw new NotSupportedException("ProcessImageProvider unavailable on this address (V21 service replacing " +
                            "Address.AssignProcessImageToOrganizationBlock).");
#endif
                    meta["processImageOb"] = ob.Name;
#if PLC_ADDRESS_PROCESS_IMAGE_SERVICE
                    meta["processImageAccess"] = "ProcessImageProvider.AssignProcessImageToOrganizationBlock";
#endif
                }
                ApplyScalarsAndAttributes(address, update.Properties, update.Attributes, meta, !dryRun);
                if (ob != null && !dryRun)
                {
                    meta["mayHaveChanged"] = true;
                    EngineeringWriteJournal.Unrestored("ProcessImageOb");
#if PLC_ADDRESS_PROCESS_IMAGE_SERVICE
                    processImage!.AssignProcessImageToOrganizationBlock(ob);
#else
                    address.AssignProcessImageToOrganizationBlock(ob);
#endif
                    meta["processImageAssigned"] = true;
                }
                if (dryRun) return "Address update preview; nothing changed.";
                meta["after"] = AddressRow(address);
                return "Address properties/attributes written and read back. No save/compile/download.";
            }, writing: !dryRun);
        }

        private object? HardwareBlock(string softwarePath, string blockPath)
        {
            var software = ReadSelection(softwarePath).Value;
            var segments = blockPath.Split('/');
            PlcBlockGroup group = software.BlockGroup;
            foreach (var name in segments.Take(segments.Length - 1))
                group = group.Groups.Find(name) ?? throw new HardwareAddressingException("NotFound", "Block group not found: " + name);
            return group.Blocks.Find(segments.Last());
        }
    }
}
