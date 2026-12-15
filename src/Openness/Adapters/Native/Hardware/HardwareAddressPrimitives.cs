using TiaMcp.Adapters.Native.Engineering;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using TiaMcp.Adapters.Contracts;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters.Hardware
{
    public static class HardwareAddressPrimitives
    {
        public static IEnumerable<object> Items(object collection)
        {
            if (collection is not IEnumerable sequence || collection is string) throw new NotSupportedException("Expected an engineering collection.");
            int count = 0;
            foreach (var item in sequence)
            {
                if (++count > 10000) throw new InvalidOperationException("Collection exceeds 10000 objects; operation refused, not silently truncated.");
                if (item != null) yield return item;
            }
        }

        public static object? Find(object collection, string name)
        {
            var matches = Items(collection)
                .Where(x => string.Equals(x.GetType().GetProperty("Name")?.GetValue(x)?.ToString(), name, StringComparison.OrdinalIgnoreCase)).Take(2)
                .ToArray();
            if (matches.Length > 1) throw new InvalidOperationException("Ambiguous exact name: " + name);
            return matches.SingleOrDefault();
        }

        public static string[] HardwareOwnerPath(object? start) => HardwareOwnerPath(start, out _);

        /// <param name="resolved">False when the walk ended at a missing parent or its level limit instead of the device or project.</param>
        private static string[] HardwareOwnerPath(object? start, out bool resolved)
        {
            resolved = false;
            var names = new List<string>(); object? current = start;
            for (int hop = 0; hop < 16 && current != null; hop++)
            {
                if (current is Device device) { names.Insert(0, device.Name); resolved = true; break; }
                if (current is EngineeringProject) resolved = true;
                if (current is DeviceItem item) { names.Insert(0, item.Name); current = item.Parent; continue; }
                var ownedBy = current.GetType().GetProperty("OwnedBy")?.GetValue(current);
                current = ownedBy ?? (current as IEngineeringInstance)?.Parent;
            }
            return names.ToArray();
        }

        internal static string ProjectOwnerPath(EngineeringProject project, object target)
        {
            var names = new Stack<string>();
            object? current = target;
            for (int hop = 0; hop < 64 && current != null; hop++)
            {
                if (current is Device device)
                {
                    var prefix = Native.Hardware.ProjectDeviceWalk.DevicePathPrefix(
                        project.Devices, project.DeviceGroups, project.UngroupedDevicesGroup, device);
                    if (prefix == null) break;
                    return string.Join("/", new[] { prefix }.Concat(names));
                }
                if (current is DeviceItem item)
                {
                    if (string.IsNullOrEmpty(item.Name)) break;
                    names.Push(ObjectPathEncoding.EncodeSegment(item.Name));
                    current = item.Parent;
                }
                else current = current.GetType().GetProperty("OwnedBy")?.GetValue(current) ?? (current as IEngineeringInstance)?.Parent;
            }
            throw new InvalidOperationException("The hardware owner path could not be verified.");
        }

        public static Dictionary<string, object?> DynamicAttributes(IEngineeringObject target, string[] names) =>
            DynamicAttributes(target, names, null);

        private static Dictionary<string, object?> DynamicAttributes(IEngineeringObject target, string[] names, HashSet<string>? unsupported)
        {
            var values = new Dictionary<string, object?>(); var failures = new List<object>();
            foreach (var name in names)
            {
                try { values[name] = HardwareAddressingPolicy.ScalarValue(target.GetAttribute(name)); }
                catch (Exception ex)
                {
                    var failure = new Dictionary<string, object?> { ["attribute"] = name, ["error"] = ex.GetBaseException().Message };
                    if (unsupported != null && ex is EngineeringNotSupportedException refusal)
                    {
                        unsupported.Add(name); // Keep the original slot walk even if the cause cannot be recovered.
                        if (ExplicitlyUnsupported(refusal)) failure["unsupported"] = true;
                    }
                    failures.Add(failure);
                }
            }
            return new Dictionary<string, object?> { ["values"] = values, ["failures"] = failures.ToArray() };
        }

        // SDK constructors can flatten an inner error into details without retaining the original exception type.
        private static bool ExplicitlyUnsupported(EngineeringNotSupportedException error)
        {
            if (error.GetType() != typeof(EngineeringNotSupportedException) || error.InnerException != null) return false;
            try { return error.DetailMessageData?.Count == 0 && string.IsNullOrEmpty(error.MessageData.DetailText); }
            catch (Exception) /* swallow(probe-optional): unreadable details do not prove unsupported attributes. */
            { return false; }
        }

        public static Dictionary<string, object?> AddressRow(Address address) => AddressRow(address, new HardwareItemReads());

        internal static Dictionary<string, object?> AddressRow(Address address, HardwareItemReads reads) => new HardwareAddressRow
        {
            StartAddress = address.StartAddress, Length = address.Length, IoType = address.IoType.ToString(),
            Controllers = Items(address.AddressControllers).Select(reads.OwnerPath).ToArray(),
            Attributes = DynamicAttributes(address, HardwareAddressingPolicy.AddressAttributes.ToArray(), new HashSet<string>(StringComparer.Ordinal))
        }.ToEvidence();

        /// <summary>Whether one evidence bag holds a failure other than an attribute the typed native refusal proves unsupported.</summary>
        internal static bool ReadFailed(Dictionary<string, object?> attributes) =>
            ((object[])attributes["failures"]!).Cast<Dictionary<string, object?>>().Any(failure => !failure.ContainsKey("unsupported"));

        private static readonly string[] OwnerAttributes = { "PositionNumber", "TypeIdentifier", "OrderNumber", "TypeName" };
        // Number of DeviceItem levels examined, including the address owner.
        private const int MaxSlotWalkDepth = 8;

        internal sealed class HardwareItemReads
        {
            private readonly Dictionary<object, (Dictionary<string, object?> Evidence, HashSet<string> Unsupported)> attributes = new();
            private readonly Dictionary<object, string[]> paths = new();

            /// <summary>An owner or one of the items its slot search examined could not be read.</summary>
            internal bool Failed => MissingOwner || attributes.Values.Any(read => ReadFailed(read.Evidence));
            internal bool MissingOwner { get; set; }
            /// <summary>An owner path of the reply does not reach its device.</summary>
            internal bool OwnerPathUnresolved { get; private set; }
            /// <summary>A slot search used all its levels without an answer.</summary>
            internal bool SlotSearchLimited { get; set; }

            internal (Dictionary<string, object?> Evidence, HashSet<string> Unsupported) Attributes(IEngineeringObject item)
            {
                if (!attributes.TryGetValue(item, out var result))
                {
                    var unsupported = new HashSet<string>(StringComparer.Ordinal);
                    attributes[item] = result = (DynamicAttributes(item, OwnerAttributes, unsupported), unsupported);
                }
                return result;
            }

            internal string[] Path(object item)
            {
                if (!paths.TryGetValue(item, out var result))
                    paths[item] = result = OwnerPath(item);
                return result;
            }

            internal string[] OwnerPath(object start)
            {
                var result = HardwareOwnerPath(start, out bool resolved);
                OwnerPathUnresolved |= !resolved;
                return result;
            }
        }

        internal static Dictionary<string, object?> RegisteredAddressRow(Address address, HardwareItemReads reads)
        {
            var row = AddressRow(address, reads);
            row["ownerPath"] = reads.OwnerPath(address);
            var owner = (address as IEngineeringInstance)?.Parent as IEngineeringObject;
            var attributes = owner == null ? null : reads.Attributes(owner).Evidence;
            AddItemValues(row, "owner", attributes?["values"] as Dictionary<string, object?>);
            if (attributes == null) reads.MissingOwner = true;
            row["ownerNotRead"] = attributes == null ? OwnerAttributes.ToArray() : FailedAttributeNames(attributes);
            row["ownerUnsupported"] = attributes == null ? Array.Empty<string>() : FailedAttributeNames(attributes, unsupportedOnly: true);
            AddSlot(row, owner, reads);
            return row;
        }

        private static void AddSlot(Dictionary<string, object?> row, object? owner, HardwareItemReads reads)
        {
            string source = "not-found";
            int? slotDepth = null;
            DeviceItem? evidenceItem = null;
            Dictionary<string, object?>? slotValues = null;
            object? current = owner;
            for (int depth = 0; depth < MaxSlotWalkDepth && current is DeviceItem item; depth++)
            {
                bool last = depth + 1 == MaxSlotWalkDepth;
                var (attributes, unsupported) = reads.Attributes(item);
                var values = (Dictionary<string, object?>)attributes["values"]!;
                if (values.TryGetValue("OrderNumber", out var orderNumber))
                {
                    if (!string.IsNullOrWhiteSpace(orderNumber as string))
                    {
                        source = depth == 0 ? "owner" : "ancestor";
                        evidenceItem = item;
                        slotDepth = depth;
                        slotValues = values;
                        break;
                    }
                }
                else if (unsupported.Contains("OrderNumber"))
                {
                    if (evidenceItem == null)
                    {
                        source = "not-read";
                        evidenceItem = item;
                        slotDepth = depth;
                    }
                }
                else
                {
                    source = "not-read";
                    evidenceItem = item;
                    slotDepth = depth;
                    break;
                }
                if (last) reads.SlotSearchLimited = true;
                else current = item.Parent;
            }
            row["slotSource"] = source;
            row["slotDepth"] = slotDepth;
            row["slotPath"] = evidenceItem == null ? null : reads.Path(evidenceItem);
            AddItemValues(row, "slot", slotValues);
            row["slotNotRead"] = evidenceItem == null ? Array.Empty<string>() : FailedAttributeNames(reads.Attributes(evidenceItem).Evidence);
        }

        private static void AddItemValues(Dictionary<string, object?> row, string prefix, Dictionary<string, object?>? values)
        {
            foreach (var name in OwnerAttributes)
                row[prefix + name] = values != null && values.TryGetValue(name, out var value) ? value : null;
        }

        private static string[] FailedAttributeNames(Dictionary<string, object?> attributes, bool unsupportedOnly = false) =>
            ((object[])attributes["failures"]!).Cast<Dictionary<string, object?>>()
                .Where(f => !unsupportedOnly || f.ContainsKey("unsupported")).Select(f => (string)f["attribute"]!).ToArray();

        public static Dictionary<string, object?> HwIdentifierRow(HwIdentifier id) => HwIdentifierRow(id, new HardwareItemReads());

        internal static Dictionary<string, object?> HwIdentifierRow(HwIdentifier id, HardwareItemReads reads) => new Dictionary<string, object?>
        {
            ["identifier"] = id.Identifier,
            ["controllers"] = Items(id.HwIdentifierControllers).Select(reads.OwnerPath).ToArray()
        };

        public static void ApplyScalarsAndAttributes(object target, Dictionary<string, HardwareScalar> properties,
            Dictionary<string, HardwareScalar> attributes, Dictionary<string, object?> meta, bool write)
        {
            var prepared = HardwareAddressingPolicy.Prepare(target.GetType(), properties);
            meta["requestedProperties"] = properties.ToDictionary(p => p.Key, p => HardwareAddressingPolicy.ConvertValue(p.Value, typeof(object)));
            meta["requestedAttributes"] = attributes.ToDictionary(p => p.Key, p => HardwareAddressingPolicy.ConvertValue(p.Value, typeof(object)));
            if (!write) return;
            EngineeringWriteJournal.CaptureProperties(target, prepared.Select(change => change.Property));
            if (attributes.Count > 0) EngineeringWriteJournal
                .CaptureAttributes(target, attributes.Keys, name => ((IEngineeringObject)target).GetAttribute(name));
            if (prepared.Count > 0)
            {
                var applied = new List<string>(); meta["appliedProperties"] = applied;
                foreach (var change in prepared)
                {
                    meta["lastAttemptedProperty"] = change.Property.Name;
                    EngineeringWriteJournal.Property(target, change.Property);
                    meta["mayHaveChanged"] = true;
                    change.Property.SetValue(target, change.Value);
                    applied.Add(change.Property.Name);
                    if (!HardwareAddressingPolicy.SameValue(change.Property.GetValue(target), change.Value))
                        throw new InvalidOperationException("Property readback differs: " + change.Property.Name
                                + ". Inspect rollbackCompleted and cleanupRequired.");
                }
            }
            if (attributes.Count > 0) SetDynamicAttributes((IEngineeringObject)target, attributes, meta);
        }

        public static void SetDynamicAttributes(IEngineeringObject target, Dictionary<string, HardwareScalar> attributes, Dictionary<string, object?> meta)
        {
            bool previouslyChanged = meta.TryGetValue("mayHaveChanged", out var changed) && changed is true;
            EngineeringWriteJournal.CaptureAttributes(target, attributes.Keys, name => target.GetAttribute(name));
            var applied = new List<string>(); meta["appliedAttributes"] = applied;
            if (attributes.Count > 1)
            {
                var pairs = new List<KeyValuePair<string, object>>(); var refused = new List<Dictionary<string, object?>>(); meta["refusedAttributes"] =
                    refused;
                foreach (var pair in attributes)
                {
                    object? current = null; try { current = target.GetAttribute(pair.Key); } catch { /* swallow(probe-optional): An unreadable current value leaves conversion untyped; the native write and readback still validate the requested value. */ }
                    EngineeringWriteJournal.Attribute(target, pair.Key, () => target.GetAttribute(pair.Key), value => target.SetAttribute(pair.Key, value));
                    pairs
                        .Add(new KeyValuePair<string,
                            object>(pair.Key, HardwareAddressingPolicy.ConvertValue(pair.Value, current?.GetType() ?? typeof(object))!));
                }
                meta["mayHaveChanged"] = true;
#if PLC_ATTRIBUTE_DELEGATE
                AttributeDelegate handler = configuration => {
                    AttributeConfiguration problem = configuration; refused
                        .Add(new Dictionary<string, object?> { ["attribute"] = problem.Name, ["kind"] = problem.GetType().Name, ["message"] = problem.Message
                        });
                    problem.CurrentSelection = AttributeChoiceSelection.Ignore;
                };
                target.SetAttributes(pairs, handler);
#else
                // V14 SP1-V17 expose SetAttributes without AttributeDelegate. Preserve
                // the per-attribute refusal/readback policy with one write per pair.
                foreach (var pair in pairs)
                {
                    try { target.SetAttribute(pair.Key, pair.Value); }
                    catch (Exception ex)
                    {
                        if (TiaMcp.Logic.ModelContextProtocol.PortalFailureClassifier.IsPortalProcessLost(ex)) throw;
                        refused
                            .Add(new Dictionary<string, object?> {
                                ["attribute"] = pair.Key, ["kind"] = ex.GetType().Name, ["message"] = ex.GetBaseException().Message });
                    }
                }
#endif
                var refusedNames = new HashSet<string>(refused.Select(r => (string)r["attribute"]!), StringComparer.Ordinal);
                foreach (var pair in pairs)
                {
                    if (refusedNames.Contains(pair.Key)) continue;
                    applied.Add(pair.Key);
                    if (!HardwareAddressingPolicy.SameValue(target.GetAttribute(pair.Key), pair.Value))
                        throw new InvalidOperationException("Attribute readback differs: " + pair.Key + ". Inspect rollbackCompleted and cleanupRequired.");
                }
                if (refused.Count > 0)
                    throw new InvalidOperationException("TIA refused " + refused.Count
                        + " attribute(s) (see refusedAttributes); the others were written and read back.");
                return;
            }
            foreach (var pair in attributes)
            {
                bool beforeReadable = false;
                object? current = null;
                try { current = target.GetAttribute(pair.Key); beforeReadable = true; }
                catch
                {
                    /* swallow(probe-optional): An unreadable current value leaves conversion untyped;
                       the native write and readback still validate the requested value. */
                }
                var value = HardwareAddressingPolicy.ConvertValue(pair.Value, current?.GetType() ?? typeof(object));
                meta["mayHaveChanged"] = true; meta["lastAttemptedAttribute"] = pair.Key;
                EngineeringWriteJournal.Attribute(target, pair.Key, () => target.GetAttribute(pair.Key), previous => target.SetAttribute(pair.Key, previous));
                try { target.SetAttribute(pair.Key, value); }
                catch
                {
                    if (applied.Count == 0 && HardwareAddressingPolicy.UnchangedAfterFailedSet(beforeReadable, current, () =>
                        target.GetAttribute(pair.Key)) && !previouslyChanged)
                        meta["mayHaveChanged"] = false;
                    throw;
                }
                applied.Add(pair.Key);
                if (!HardwareAddressingPolicy.SameValue(target.GetAttribute(pair.Key), value))
                    throw new InvalidOperationException("Attribute readback differs: " + pair.Key + ". Inspect rollbackCompleted and cleanupRequired.");
            }
        }
    }
}
