using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using static TiaMcp.Logic.ModelContextProtocol.PlcOfflineReferences;

namespace TiaMcp.Logic.ModelContextProtocol
{
    internal static class PlcCrossBlockHazardAnalyzer
    {
        internal static IEnumerable<JsonObject> Analyze(ReferenceIndex index, JsonArray notCovered)
        {
            foreach (var finding in Coils(index)) yield return finding;

            var cycleRoots = new List<string>();
            var interrupts = new List<Entry>();
            foreach (var ob in index.Entries.Where(e => e.Kind == "SW.Blocks.OB"))
            {
                switch (ob.SecondaryType)
                {
                    case "ProgramCycle":
                        cycleRoots.Add(ob.Id);
                        break;
                    case "CyclicInterrupt":
                        interrupts.Add(ob);
                        break;
                    case "Startup": case "PullOrPlugOfModules":
                        break;
                    default:
                        string reason = ob.SecondaryType.Length == 0 ? "Missing OB SecondaryType" : "OB class not analysed: " + ob.SecondaryType;
                        notCovered.Add(Gap(ob, reason));
                        break;
                }
            }
            var unresolved = new List<(Entry Caller, string? Target, int Network, string Reason)>();
            var adjacency = Adjacency(CallEdges(index.Entries, index.ByName(),
                (caller, target, network, _, reason) => unresolved.Add((caller, target, network, reason))));
            var reached = Reachable(adjacency, cycleRoots.ToArray());
            var cycle = new CycleSites();
            foreach (var site in GlobalSites(reached)) cycle.Add(site);

            foreach (var ob in interrupts)
            {
                var context = Reachable(adjacency, new[] { ob.Id });
                reached.UnionWith(context);
                var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Prefer the interrupt writer as the finding location when both directions occur.
                foreach (var site in GlobalSites(context).OrderByDescending(Writes))
                foreach (var (symbol, other) in cycle.Overlaps(site))
                {
                    if ((!Writes(site) && !Writes(other)) || !reported.Add(symbol)) continue;
                    string detail = $"Interrupt OB {ob.Name} ({ob.Id}): {site.Block.Name} ({Direction(site)}) accesses {site.Name}; " +
                        $"cycle block {other.Block.Name} ({Direction(other)}) accesses {other.Name}.";
                    yield return Finding(Writes(site) ? site : other, "cross-ob-shared-write", symbol, detail);
                }
            }
            foreach (var call in unresolved.Where(call => reached.Contains(call.Caller.Id)))
                notCovered.Add(Gap(call.Caller, $"Network {call.Network + 1}, unresolved call '{call.Target}': {call.Reason}"));
            AddUnread(index, reached, notCovered);

            IEnumerable<Site> GlobalSites(HashSet<string> reached) => index.Entries.Where(e => reached.Contains(e.Id))
                .SelectMany(e => e.Symbols).Where(s => s.Scope == "GlobalVariable");
        }

        private static JsonObject Gap(Entry block, string reason) => new JsonObject { ["block"] = block.Id, ["blockName"] = block.Name, ["reason"] = reason };

        private static void AddUnread(ReferenceIndex index, HashSet<string> reached, JsonArray notCovered)
        {
            var unread = index.NotRead.OfType<JsonObject>().ToLookup(g => (string)g["file"]!, StringComparer.Ordinal);
            foreach (var block in index.Entries.Where(e => reached.Contains(e.Id)))
            {
                var gaps = unread[block.Id];
                if (block.Language is "STL" or "GRAPH" && !gaps.Any(g => g["network"] == null))
                    notCovered.Add(Gap(block, block.Language + " block source is not classified"));
                foreach (var gap in gaps)
                {
                    string reason = (string)gap["reason"]!;
                    notCovered.Add(Gap(block, gap["network"] is JsonNode network ? $"Network {network}: {reason}" : reason));
                }
            }
            foreach (var text in unread.Where(g => Path.GetExtension(g.Key).ToLowerInvariant() is ".scl" or ".s7dcl"))
                foreach (var gap in text.Where(g => g["network"] == null))
                    notCovered.Add(new JsonObject { ["block"] = text.Key, ["reason"] = (string?)gap["reason"] });
        }

        private static IEnumerable<JsonObject> Coils(ReferenceIndex index)
        {
            string Key(Site s)
            {
                if (s.Components.Length == 1 && index.Tags.TryGetValue(s.Root, out var tag) &&
                    (tag.Address.StartsWith("%Q", StringComparison.OrdinalIgnoreCase) || tag.Address.StartsWith("%M", StringComparison.OrdinalIgnoreCase)))
                    return tag.Address.ToUpperInvariant() + s.CoilSuffix;
                return Site.Quote(s.Root) + s.CoilSuffix;
            }
            var coils = index.Entries.SelectMany(e => e.Symbols).Where(s => s.CoilSuffix != null);
            foreach (var group in coils.GroupBy(Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                var locations = group.Select(s => $"{s.Block.Name} ({s.Block.Id}, network {s.NetworkIndex + 1})");
                string message = $"Assign coils drive {group.Key} at " + string.Join(", ", locations) + ".";
                foreach (var site in group.Skip(1)) yield return Finding(site, "multi-assign-coil", group.Key, message);
            }
        }

        // Against a proven write an access of unknown direction is a conflict either way.
        private static string Direction(Site s) => s.AccessKind == "Unknown" ? "read or write" : s.AccessKind;

        private static bool Writes(Site s) => s.AccessKind is "Write" or "ReadWrite";

        // Keep one cycle witness per exact path and per subtree. A write also witnesses an interrupt-side read.
        private sealed class CycleSites
        {
            private readonly Dictionary<string, Site> exact = new Dictionary<string, Site>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, Site> subtree = new Dictionary<string, Site>(StringComparer.OrdinalIgnoreCase);

            internal void Add(Site site)
            {
                Remember(exact, site.Name);
                foreach (string path in Prefixes(site)) Remember(subtree, path);

                void Remember(Dictionary<string, Site> map, string key)
                {
                    if (!map.ContainsKey(key) || Writes(site)) map[key] = site;
                }
            }

            internal IEnumerable<(string Symbol, Site Cycle)> Overlaps(Site site)
            {
                foreach (string path in Prefixes(site))
                {
                    var map = path == site.Name ? subtree : exact;
                    if (map.TryGetValue(path, out var cycle)) yield return (path, cycle);
                }
            }

            private static IEnumerable<string> Prefixes(Site site)
            {
                string path = "";
                foreach (string component in site.Components)
                {
                    path = path.Length == 0 ? Site.Quote(component) : path + "." + Site.Quote(component);
                    yield return path;
                }
            }
        }

        private static JsonObject Finding(Site site, string rule, string symbol, string message) => new JsonObject {
            ["file"] = site.Block.FilePath, ["rule"] = rule, ["severity"] = "warning", ["message"] = message,
            ["blockName"] = site.Block.Name, ["network"] = site.NetworkIndex + 1, ["symbol"] = symbol
        };
    }
}
