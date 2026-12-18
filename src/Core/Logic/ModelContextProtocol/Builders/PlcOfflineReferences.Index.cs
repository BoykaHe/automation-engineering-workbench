using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Exchange;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        internal sealed class Site
        {
            internal readonly Entry Block;
            internal readonly int NetworkIndex;
            internal string Name, AccessKind;
            internal string? WriteKind;
            internal string Root => Components[0];
            internal string? Member => Components.ElementAtOrDefault(1);
            internal readonly string Scope, Title, Language;
            internal string? CoilSuffix { get; private set; }
            internal readonly string[] Components;
            internal readonly int? Line;

            internal Site(Entry block, int index, string title, XElement[] components, NetworkAccess access)
                : this(block, index, title, access.Language, components.Select(e => (string?)e.Attribute("Name") ?? "").ToArray(), access.Scope,
                    access.Kind switch { "read" => "Read", "write" => "Write", "readWrite" => "ReadWrite", _ => "Unknown" }, access.WriteKind, null, null)
            {
                if (Scope == "GlobalVariable" && Language is "LAD" or "FBD" && WriteKind == "assign") CoilSuffix = ExactCoilSuffix(components);
            }

            internal Site(Entry block, int index, string title, string language, string[] components, string scope,
                string accessKind, string? writeKind, string? coilSuffix, int? line)
            {
                Block = block;
                Components = components;
                NetworkIndex = index;
                Name = string.Join(".", Components.Select(Quote));
                Title = title;
                Scope = scope;
                Language = language;
                AccessKind = accessKind;
                WriteKind = writeKind;
                CoilSuffix = coilSuffix;
                Line = line;
            }

            internal static string Quote(string component) => "\"" + component.Replace("\"", "\"\"") + "\"";

            internal void UseDefinitionSpelling(string root, string? member)
            {
                if (root == Root && (member == null || member == Member)) return;
                Components[0] = root;
                if (member != null && member != Member)
                {
                    if (CoilSuffix != null)
                    {
                        // The first quoted component follows any root subscripts or slice. Preserve the rest of the exact path.
                        string original = Quote(Components[1]);
                        int start = CoilSuffix.IndexOf(original, StringComparison.Ordinal);
                        if (start >= 0)
                            CoilSuffix = CoilSuffix.Substring(0, start) + Quote(member) + CoilSuffix.Substring(start + original.Length);
                    }
                    Components[1] = member;
                }
                Name = string.Join(".", Components.Select(Quote));
            }

            // Leave the root replaceable by its tag-table address. Name and Components retain the conservative reference path.
            private static string? ExactCoilSuffix(XElement[] components)
            {
                var suffix = new StringBuilder();
                for (int i = 0; i < components.Length; i++)
                {
                    var component = components[i];
                    if (i > 0) suffix.Append('.').Append(Quote((string?)component.Attribute("Name") ?? ""));
                    var ns = component.Name.Namespace;
                    if (component.Elements(ns + "Token").Any(t => (string?)t.Attribute("Text") is not ("[" or "]" or ","))) return null;
                    var indices = component.Elements(ns + "Access").Select(ConstantIndex).ToArray();
                    if (indices.Any(index => index == null) || indices.Length == 0 && (string?)component.Attribute("AccessModifier") == "Array") return null;
                    if (indices.Length > 0) suffix.Append('[').Append(string.Join(",", indices)).Append(']');
                    string slice = (string?)component.Attribute("SliceAccessModifier") ?? "undef";
                    if (slice != "undef")
                    {
                        if (slice.Length < 2 || !uint.TryParse(slice.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out uint offset))
                            return null;
                        suffix.Append(".%").Append(char.ToUpperInvariant(slice[0])).Append(offset.ToString(CultureInfo.InvariantCulture));
                    }
                }
                return suffix.ToString();
            }

            private static string? ConstantIndex(XElement access)
            {
                if ((string?)access.Attribute("Scope") is not ("LiteralConstant" or "TypedConstant")) return null;
                var ns = access.Name.Namespace;
                var constant = access.Element(ns + "Constant");
                if (constant == null) return null;
                return ConstantIndex(constant.Element(ns + "ConstantValue")?.Value ?? "", constant.Element(ns + "ConstantType")?.Value);
            }

            internal static string? ConstantIndex(string literal, string? type)
            {
                string value = literal.Trim().Replace("_", "");
                int separator = value.IndexOf('#');
                if (separator > 0 && char.IsLetter(value[0]))
                {
                    string prefix = value.Substring(0, separator);
                    if (!prefix.Equals(type, StringComparison.OrdinalIgnoreCase)
                        && prefix.ToUpperInvariant() is not ("SINT" or "INT" or "DINT" or "LINT" or "USINT" or "UINT" or "UDINT" or "ULINT"
                            or "BYTE" or "WORD" or "DWORD" or "LWORD")) return null;
                    value = value.Substring(separator + 1);
                }
                if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
                    return integer.ToString(CultureInfo.InvariantCulture);

                var parts = value.Split('#');
                if (parts.Length != 2 || parts[1].Length == 0) return null;
                int radix = parts[0] switch { "2" => 2, "8" => 8, "16" => 16, _ => 0 };
                ulong number = 0;
                foreach (char c in parts[1].ToUpperInvariant())
                {
                    int digit = "0123456789ABCDEF".IndexOf(c);
                    if (digit < 0 || digit >= radix || number > (ulong.MaxValue - (uint)digit) / (uint)radix) return null;
                    number = number * (uint)radix + (uint)digit;
                }
                return number.ToString(CultureInfo.InvariantCulture);
            }

            internal JsonObject Row(string action = "accesses", bool includeLine = true)
            {
                var row = new JsonObject();
                if (action == "references") row["block"] = Block.Id;
                row["symbol"] = Name;
                row["networkIndex"] = NetworkIndex;
                if (action is "blocks" or "references") row["scope"] = Scope;
                row["accessKind"] = AccessKind;
                if (action == "references")
                    row["note"] = "Direction is classified from coils, assignments and call pin sections; Unknown means not classified.";
                if (action != "references") row["block"] = Block.Id;
                row["writeKind"] = WriteKind;
                row["blockName"] = Block.Name;
                row["network"] = NetworkIndex + 1;
                row["networkTitle"] = Title;
                row["language"] = Language;
                return includeLine ? WithLine(row, Line) : row;
            }
        }

        internal sealed partial class ReferenceIndex
        {
            internal readonly List<Entry> Entries = new List<Entry>();
            internal readonly Dictionary<string, (string Name, string DataType, string Address)> Tags = new(StringComparer.OrdinalIgnoreCase);
            internal readonly List<(string Name, string Kind, string Table, string File)> TagDefinitions = new();
            internal ILookup<string, string> TagKinds => TagDefinitions.ToLookup(d => d.Name, d => d.Kind, StringComparer.OrdinalIgnoreCase);
            private readonly List<(Site Actual, int CallIndex, string Pin)> sclActuals = new();
            internal readonly HashSet<string>? ConstantUses;
            internal ReferenceIndex(bool collectConstantUses = false)
            {
                if (collectConstantUses) ConstantUses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            internal readonly JsonArray NotRead = new JsonArray();
            internal readonly JsonArray Failures = new JsonArray();
            internal readonly JsonArray Warnings = new JsonArray();
            internal int TagTables, ClassifiedNetworks;

            internal Dictionary<string, Entry[]> ByName() =>
                Entries.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

            internal void Complete()
            {
                CompleteSd();
                var names = ByName();
                foreach (var (actual, callIndex, pin) in sclActuals)
                {
                    var callee = ResolveCall(actual.Block.Calls[callIndex], names, out _, out _);
                    // A call that is listed as unresolved needs no second gap.
                    if (callee == null) continue;
                    if (!callee.Parameters.TryGetValue(pin, out var direction))
                    {
                        // The exported block does not declare the pin as Input or InOut.
                        if (!NotRead.Any(g => (string?)g!["file"] == actual.Block.Id && (int?)g["network"] == actual.NetworkIndex + 1
                            && (string?)g["reason"] == UnknownAccess)) NotRead.Add(Gap(actual.Block.Id, actual.NetworkIndex, UnknownAccess));
                        continue;
                    }
                    actual.AccessKind = direction == "InOut" ? "ReadWrite" : "Read";
                    if (direction == "InOut") actual.WriteKind = "callInOut";
                }
                sclActuals.Clear();
                foreach (var site in Entries.SelectMany(e => e.Symbols))
                {
                    names.TryGetValue(site.Root, out var blocks);
                    if (Tags.TryGetValue(site.Root, out var tag))
                    {
                        if (blocks == null) site.UseDefinitionSpelling(tag.Name, null);
                    }
                    else if (blocks?.Length == 1 && blocks[0].Kind == "SW.Blocks.GlobalDB")
                    {
                        // Entry.Members holds only top-level statics, so definition spelling covers the DB root and first member.
                        var db = blocks[0];
                        string? member = null;
                        if (site.Member != null) db.Members.TryGetValue(site.Member, out member);
                        site.UseDefinitionSpelling(db.Name, member);
                    }
                }
            }

            internal void Read(string path, string id, XDocument? document = null)
            {
                bool text = !path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
                try
                {
                    if (path.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase))
                    {
                        sdFiles.Add((path, id));
                        return;
                    }
                    if (text)
                        throw new NotSupportedException("External SCL source (.scl) is not indexed by this structural query.");
                    document ??= PlcDocumentEditing.LoadDocument(PlcDocumentEditing.Read(path));
                    if (document.Root?.Elements().Any(e => e.Name.LocalName == "SW.Tags.PlcTagTable") == true)
                    {
                        var table = PlcTagTableExchange.ToTable(PlcTagTableExchange.Parse(document));
                        string tableName = PlcTagTableExchange.Name(document);
                        int name = Array.IndexOf(table.Columns, "Name"), type = Array.IndexOf(table.Columns, "DataType");
                        int address = Array.IndexOf(table.Columns, "Address"), kind = Array.IndexOf(table.Columns, "Kind");
                        foreach (var row in table.Rows)
                        {
                            Tags[row[name]] = (row[name], row[type], row[address]);
                            TagDefinitions.Add((row[name], row[kind], tableName, id));
                        }
                        TagTables++;
                        return;
                    }
                    if (document.Root?.Name.LocalName == "Document" && OfflineAnalysisLogic.SimaticBlock(document.Root) is XElement udt
                        && udt.Name.LocalName == "SW.Types.PlcStruct" && OfflineAnalysisLogic.Child(udt, "AttributeList") is XElement attributes
                        && OfflineAnalysisLogic.Child(attributes, "Name") is XElement typeName)
                    {
                        RememberUdt(typeName.Value.Trim(), InterfaceMembers(attributes).Where(m => m.Section == "None").Select(m => m.Name));
                        if (ConstantUses != null) ReadInterfaceConstants(attributes, ConstantUses);
                    }
                    ReadBlock(PlcDocumentEditing.ValidateBlockDocument(document, editable: false), id, path);
                }
                catch (Exception ex)
                {
                    Failures.Add(new JsonObject { ["file"] = id, ["reason"] = ex.Message });
                    NotRead.Add(new JsonObject { ["file"] = id, ["reason"] = text ? "Text SCL/S7DCL is not indexed" : ex.Message });
                }
            }

            private static IEnumerable<(string Section, string Name)> InterfaceMembers(XElement attributes) =>
                from iface in attributes.Elements() where iface.Name.LocalName == "Interface"
                from container in iface.Elements() where container.Name.LocalName == "Sections"
                from section in container.Elements() where section.Name.LocalName == "Section"
                from member in section.Elements() where member.Name.LocalName == "Member" && member.Attribute("Name") != null
                select ((string?)section.Attribute("Name") ?? "", (string)member.Attribute("Name")!);

            private void ReadBlock(XDocument document, string id, string path)
            {
                var block = PlcDocumentEditing.Block(document);
                var entry = new Entry { Id = id, Name = PlcDocumentEditing.Name(document), Kind = block.Name.LocalName, FilePath = path };
                var attributes = PlcDocumentEditing.Child(block, "AttributeList");
                if (entry.Kind == "SW.Blocks.OB") entry.SecondaryType = OfflineAnalysisLogic.Child(attributes, "SecondaryType")?.Value.Trim() ?? "";
                if (entry.Kind == "SW.Blocks.InstanceDB") entry.InstanceOf = OfflineAnalysisLogic.InstanceOfName(attributes);
                foreach (var (direction, name) in InterfaceMembers(attributes))
                {
                    if (direction == "Static" && entry.Kind == "SW.Blocks.GlobalDB") entry.Members.Add(name);
                    if (direction is "Input" or "InOut") entry.Parameters[name] = direction;
                }
                int classified = 0;
                var unread = new List<JsonObject>();
                var networks = PlcDocumentEditing.Networks(document);
                for (int i = 0; i < networks.Length; i++)
                    if (ReadNetwork(entry, networks[i], i, unread)) classified++;
                entry.Language = PlcDocumentEditing.Value(attributes, "ProgrammingLanguage");
                if (networks.Length == 0 && entry.Language is "STL" or "GRAPH")
                    unread.Add(new JsonObject { ["file"] = id, ["reason"] = entry.Language + " block source is not classified" });
                if (ConstantUses != null)
                {
                    ReadInterfaceConstants(attributes, ConstantUses);
                    foreach (var constant in networks.SelectMany(n => n.Descendants()).Where(e => e.Name.LocalName == "Constant"
                        && e.Parent?.Name.LocalName == "Access" && (string?)e.Parent.Attribute("Scope") == "GlobalConstant"))
                        if ((string?)constant.Attribute("Name") is string name) ConstantUses.Add(name);
                }
                Entries.Add(entry);
                ClassifiedNetworks += classified;
                foreach (var gap in unread) NotRead.Add(gap);
            }

            private bool ReadNetwork(Entry entry, XElement network, int index, List<JsonObject> unread)
            {
                var callIndices = new Dictionary<XElement, int>();
                foreach (var call in network.Descendants().Where(e => e.Name.LocalName == "CallInfo"))
                {
                    var target = OfflineAnalysisLogic.ReadCall(call);
                    if (target.Callee.Length > 0 || target.InstancePath != null)
                    {
                        callIndices.Add(call, entry.Calls.Count);
                        entry.Calls.Add((target.Callee, index, target.InstancePath, (string?)target.Selector?.Attribute("Scope") == "GlobalVariable", null));
                    }
                    else
                    {
                        Warnings.Add(entry.Id + ": unnamed CallInfo in network " + index);
                        unread.Add(Gap(entry.Id, index, "Unnamed CallInfo"));
                    }
                }
                var accesses = PlcNetworkAccess.Read(network, out var language, out bool supported);
                var title = network.Descendants().FirstOrDefault(e => e.Name.LocalName == "MultilingualText"
                    && (string?)e.Attribute("CompositionName") == "Title");
                string networkTitle = title == null ? "" : OfflineAnalysisLogic.MultilingualTextValue(title);
                bool unknown = false;
                bool absoluteAddress = false, missingSymbol = false;
                foreach (var access in accesses)
                {
                    var parameter = access.Source.Parent;
                    XElement? call = null;
                    // The interface of the called block decides, once all blocks are read.
                    bool pending = language == "SCL" && access.Kind == "unknown" && parameter?.Name.LocalName == "Parameter"
                        && (call = parameter.Parent) != null && callIndices.ContainsKey(call) && access.Scope == "GlobalVariable"
                        && access.Source.Elements().Any(e => e.Name.LocalName == "Symbol") && parameter.Attribute("Name") != null;
                    // Locals are no part of the index.
                    unknown |= access.Kind == "unknown" && !pending && access.Scope is "GlobalVariable" or "GlobalConstant" or "Address";
                    if (access.Scope is not ("GlobalVariable" or "GlobalConstant" or "Address")) continue;
                    var symbol = access.Source.Elements().SingleOrDefault(e => e.Name.LocalName == "Symbol");
                    var components = symbol?.Elements().Where(e => e.Name.LocalName == "Component").ToArray();
                    if (components?.Length > 0)
                    {
                        var site = new Site(entry, index, networkTitle, components, access);
                        entry.Symbols.Add(site);
                        if (pending) sclActuals.Add((site, callIndices[call!], (string)parameter!.Attribute("Name")!));
                    }
                    else if (access.Source.Elements().Any(e => e.Name.LocalName == "Address")) absoluteAddress = true;
                    else missingSymbol = true;
                }
                if (absoluteAddress) unread.Add(Gap(entry.Id, index, "Absolute address has no symbol"));
                if (missingSymbol) unread.Add(Gap(entry.Id, index, "Global access has no symbol components"));
                if (!supported) unread.Add(Gap(entry.Id, index, language + " network source is missing or not classified"));
                else if (unknown) unread.Add(Gap(entry.Id, index, UnknownAccess));
                return supported;
            }

            private static JsonObject Gap(string id, int index, string reason) =>
                new JsonObject { ["file"] = id, ["network"] = index + 1, ["reason"] = reason };

            internal JsonObject Coverage(bool indexedSd)
            {
                var notCovered = new JsonArray("indirect/dynamic calls", "HMI", "external clients",
                    indexedSd ? "text SCL external sources (.scl)" : "text SCL", "STL", "GRAPH", "unexported objects");
                if (indexedSd) notCovered.Add("multi-assign-coil excludes SIMATIC SD coils on bit slices (e.g. .%X0)");
                return new JsonObject {
                    ["indexedBlocks"] = Entries.Count, ["tagTables"] = TagTables, ["globalDbs"] = Entries.Count(e => e.Kind == "SW.Blocks.GlobalDB"),
                    ["classifiedNetworks"] = ClassifiedNetworks, ["notRead"] = NotRead, ["notCovered"] = notCovered
                };
            }
        }
    }
}
