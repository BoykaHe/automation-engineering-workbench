using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        internal sealed partial class ReferenceIndex
        {
            // A fallback member line can end at the declaration colon. Quoted names and attributes
            // before it belong to the declaration. A type fragment or initializer starts at its first token.
            private static Match DeclarationValueStart(Match first)
            {
                int braces = 0;
                for (var token = first; token.Success; token = token.NextMatch())
                {
                    if (token.Value == "{") braces++;
                    else if (braces > 0)
                    {
                        if (token.Value == "}") braces--;
                    }
                    else if (token.Value == ":") return token;
                    else if (!IsName(token.Value) && token.Value != ",") break;
                }
                return first;
            }

            private OfflineAnalysisLogic.BlockDocument ReadSdDocument(string path)
            {
                if (ConstantUses == null) return OfflineAnalysisLogic.ParseFile(path);
                bool inStartValue = false;
                void ReadDeclaration(string expression, bool dbAssignments)
                {
                    if (!dbAssignments && expression.IndexOf('"') < 0) return;
                    // A member fragment starts after its colon. A separate DB initializer starts after :=.
                    // A semicolon returns to the next declaration name or assignment target.
                    bool inValue = !dbAssignments || inStartValue;
                    var first = SdLexeme.Match(expression);
                    if (!dbAssignments && expression.IndexOf(':') >= 0) first = DeclarationValueStart(first);
                    for (var token = first; token.Success; token = token.NextMatch())
                    {
                        if (token.Value is ":" or ":=") inValue = true;
                        else if (token.Value == ";") inValue = false;
                        else if (inValue && token.Value[0] == '"') ConstantUses.Add(SdName(token.Value));
                    }
                    if (dbAssignments) inStartValue = inValue;
                }
                return OfflineAnalysisLogic.ParseFile(path, ReadDeclaration);
            }

            private static void ReadInterfaceConstants(XElement attributes, HashSet<string> names)
            {
                var iface = OfflineAnalysisLogic.Child(attributes, "Interface");
                if (iface == null) return;
                foreach (var element in iface.Descendants())
                {
                    if (element.Name.LocalName == "Member" && (string?)element.Attribute("Datatype") is string datatype)
                        ReadQuotedConstants(datatype, names);
                    if (element.Name.LocalName != "StartValue") continue;
                    if ((string?)element.Attribute("ConstantName") is string name) names.Add(name);
                    ReadQuotedConstants(element.Value, names);
                }
            }

            private static void ReadQuotedConstants(string expression, HashSet<string> names)
            {
                if (expression.IndexOf('"') < 0) return;
                foreach (Match token in SdLexeme.Matches(expression))
                    if (token.Value[0] == '"') names.Add(SdName(token.Value));
            }
        }

        private static JsonArray ReferenceAuditLimits(string action)
        {
            var limits = new JsonArray(
                "HMI, OPC UA, PUT/GET and web-server writes (exports may omit ExternalWritable)",
                "CPU clock and system memory bits",
                "Indirect accesses through Variant, ANY, DB_ANY, REF, PEEK/POKE, Serialize/Deserialize and MOVE_BLK_VARIANT",
                "Absolute addresses and overlapping tag addresses",
                "External text SCL (.scl), STL, GRAPH, unclassified networks and unexported objects",
                "DB members set only by start values",
                "References from other PLCs and unindexed blocks",
                "Ambiguous names across PLCs or export scopes");
            limits.Add(action == "unusedDefinitions"
                ? "Standalone UDT members, nested DB member definitions, instance DB members, FB statics and system constants"
                : "Input tags (%I), constants, instance DBs, FB statics, unresolved definitions and unknown access directions");
            return limits;
        }

        private static void AddUnusedDefinitions(ReferenceIndex index, JsonArray rows)
        {
            var symbols = index.Entries.SelectMany(e => e.Symbols);
            var sites = new SymbolSites(symbols);
            // SD sites do not distinguish tag reads from constant reads. Match constant names case-insensitively.
            var usedConstants = index.ConstantUses!;
            usedConstants.UnionWith(symbols.Select(s => s.Root));
            foreach (var tag in index.TagDefinitions)
            {
                string symbol = Site.Quote(tag.Name);
                if (tag.Kind == "SystemConstant") continue;
                bool referenced = tag.Kind == "Constant" ? usedConstants.Contains(tag.Name) : sites.Overlapping(symbol).Any();
                if (referenced) continue;
                rows.Add(new JsonObject { ["symbol"] = symbol, ["kind"] = tag.Kind == "Constant" ? "constant" : "tag",
                    ["table"] = tag.Table, ["file"] = tag.File });
            }

            foreach (var db in index.Entries.Where(e => e.Kind == "SW.Blocks.GlobalDB"))
            {
                string root = Site.Quote(db.Name);
                void AddIfUnused(string symbol, string kind)
                {
                    if (!sites.Overlapping(symbol).Any())
                        rows.Add(new JsonObject { ["symbol"] = symbol, ["kind"] = kind, ["db"] = db.Name, ["file"] = db.Id });
                }
                AddIfUnused(root, "globalDb");
                foreach (string member in db.Members.OrderBy(m => m, StringComparer.OrdinalIgnoreCase))
                    AddIfUnused(root + "." + Site.Quote(member), "globalDbMember");
            }
        }

        private static void AddReadOnlyUnwritten(ReferenceIndex index, Dictionary<string, Entry[]> names, JsonArray rows, JsonObject fields)
        {
            var sites = index.Entries.SelectMany(e => e.Symbols);
            var writers = new SymbolSites(sites.Where(IsWrite));
            var unknown = new SymbolSites(sites.Where(s => s.AccessKind == "Unknown"));
            var tagKinds = index.TagKinds;
            int excluded = 0;
            foreach (var reads in sites.Where(s => s.AccessKind is "Read" or "Unknown").GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                var first = reads.First();
                if (reads.Any(s => s.Scope == "GlobalConstant")) continue;
                string? kind = ReadDefinitionKind(first, index, tagKinds, names);
                if (kind == null) continue;
                if (unknown.Overlapping(first.Name).Any()) { excluded++; continue; }
                if (writers.Overlapping(first.Name).Any()) continue;
                rows.Add(new JsonObject { ["symbol"] = first.Name, ["kind"] = kind, ["readSites"] = reads.Count(), ["file"] = first.Block.Id });
            }
            fields["excludedForUnknownAccess"] = excluded;
        }

        private static string? ReadDefinitionKind(Site site, ReferenceIndex index, ILookup<string, string> tagKinds, Dictionary<string, Entry[]> names)
        {
            names.TryGetValue(site.Root, out var blocks);
            if (index.Tags.TryGetValue(site.Root, out var tag))
            {
                var kinds = tagKinds[site.Root];
                return blocks == null && kinds.Count() == 1 && kinds.First() == "Tag"
                    && !tag.Address.StartsWith("%I", StringComparison.OrdinalIgnoreCase) ? "tag" : null;
            }
            if (blocks?.Length != 1 || blocks[0].Kind != "SW.Blocks.GlobalDB") return null;
            if (site.Member == null) return "globalDb";
            return blocks[0].Members.Contains(site.Member) ? "globalDbMember" : null;
        }
    }
}
