using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        private const int MaxGraphRows = 2000;
        private const int MaxGraphVisits = 10000;

        private sealed class SymbolSites
        {
            private readonly ILookup<string, Site> sitesByName;
            private readonly string[] names;

            internal SymbolSites(IEnumerable<Site> sites)
            {
                sitesByName = sites.ToLookup(s => s.Name, StringComparer.OrdinalIgnoreCase);
                names = sitesByName.Select(group => group.Key).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
            }

            internal static SymbolSites Readers(IEnumerable<Entry> entries) =>
                new(entries.SelectMany(e => e.Symbols).Where(s => s.AccessKind is "Read" or "ReadWrite" or "Unknown")
                    .OrderBy(IsUnknown));

            internal IEnumerable<Site> Overlapping(string path)
            {
                if (!path.StartsWith("\"", StringComparison.Ordinal) || !path.EndsWith("\"", StringComparison.Ordinal)) yield break;
                bool quoted = false;
                for (int i = 0; i < path.Length; i++)
                {
                    // Doubled quotes toggle twice. Only a dot outside a quoted component separates ancestors.
                    if (path[i] == '"') quoted = !quoted;
                    else if (path[i] == '.' && !quoted)
                        foreach (var site in sitesByName[path.Substring(0, i)]) yield return site;
                }
                foreach (var site in sitesByName[path]) yield return site;
                string prefix = path + ".";
                int start = Array.BinarySearch(names, prefix, StringComparer.OrdinalIgnoreCase);
                for (int i = start < 0 ? ~start : start; i < names.Length && names[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase); i++)
                    foreach (var site in sitesByName[names[i]]) yield return site;
            }
        }

        // An access of unknown direction is a possible reader or writer; its rows have kind Unknown. Only proven writes are followed.
        private static bool IsUnknown(Site site) => site.AccessKind == "Unknown";

        private static bool IsWrite(Site site) => site.AccessKind is "Write" or "ReadWrite";

        private sealed class GraphTraversal
        {
            private readonly JsonArray page;
            private readonly int maxDepth, offset, limit;
            private int visits, rowCount;
            internal int RowCount => rowCount;
            internal bool Truncated { get; private set; }
            // Accesses of unknown direction next to the followed symbols: they can be further readers or writers.
            private readonly HashSet<Site> unknown = new();
            internal int UnknownCount => unknown.Count;
            private bool OnPage => rowCount > offset && page.Count < limit;
            private readonly Dictionary<string, HashSet<string>> links = new(StringComparer.OrdinalIgnoreCase);

            private static bool AddSymbol<TKey>(Dictionary<TKey, HashSet<string>> groups, TKey key, string symbol) where TKey : notnull
            {
                if (!groups.TryGetValue(key, out var symbols)) groups.Add(key, symbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                return symbols.Add(symbol);
            }

            internal GraphTraversal(JsonArray page, int maxDepth, int offset, int limit)
            {
                this.page = page;
                this.maxDepth = maxDepth;
                this.offset = offset;
                this.limit = limit;
            }

            private bool Take(ref int count, int maximum)
            {
                if (count < maximum) { count++; return true; }
                Truncated = true;
                return false;
            }

            internal void Trace(List<Entry> entries, string target)
            {
                if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("Exact quoted component path required.", nameof(target));
                var writes = entries.SelectMany(e => e.Symbols).Where(s => IsWrite(s) || IsUnknown(s)).OrderBy(IsUnknown)
                    .ToLookup(s => (s.Block, s.NetworkIndex));
                var readers = SymbolSites.Readers(entries);
                var pending = new Queue<(string Symbol, int Depth)>();
                pending.Enqueue((target, 0));
                var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target };
                var listed = new HashSet<Site>();
                while (pending.Count > 0)
                {
                    var (from, depth) = pending.Dequeue();
                    var reported = new Dictionary<(Entry Block, int Network, string? WriteKind), HashSet<string>>();
                    foreach (var read in readers.Overlapping(from))
                    {
                        if (!Take(ref visits, MaxGraphVisits)) return;
                        if (IsUnknown(read)) unknown.Add(read);
                        foreach (var write in writes[(read.Block, read.NetworkIndex)])
                        {
                            if (!Take(ref visits, MaxGraphVisits)) return;
                            if (IsUnknown(write)) unknown.Add(write);
                            // Two unknown accesses, such as two arguments of one call, prove no hop. An unknown one after a read is listed once.
                            if (IsUnknown(write) && (IsUnknown(read) || listed.Contains(write))) continue;
                            if (read == write || !AddSymbol(reported, (write.Block, write.NetworkIndex, write.WriteKind), write.Name)) continue;
                            if (depth == maxDepth) { Truncated = true; break; }
                            if (!Take(ref rowCount, MaxGraphRows)) return;
                            if (OnPage)
                            {
                                var hop = new JsonObject {
                                    ["depth"] = depth + 1, ["from"] = from, ["to"] = write.Name, ["block"] = write.Block.Id,
                                    ["blockName"] = write.Block.Name, ["network"] = write.NetworkIndex + 1, ["networkIndex"] = write.NetworkIndex,
                                    ["viaWriteKind"] = write.WriteKind
                                };
                                if (IsUnknown(read) || IsUnknown(write)) hop["kind"] = "Unknown";
                                page.Add(WithLine(hop, write.Line));
                            }
                            if (IsUnknown(write)) { listed.Add(write); continue; }
                            AddSymbol(links, from, write.Name);
                            if (reached.Add(write.Name)) pending.Enqueue((write.Name, depth + 1));
                        }
                    }
                }
            }

            internal void Impact(Dictionary<string, Entry> byId, List<(string From, string To, int Network, int? Line)> edges, string target, Entry? block)
            {
                var pending = new Queue<(string Id, int Depth)>();
                var parents = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                void Follow(string id, string? parent, int depth)
                {
                    if (parents.ContainsKey(id)) return;
                    parents.Add(id, parent);
                    pending.Enqueue((id, depth));
                }
                if (block != null)
                {
                    Follow(block.Id, null, 0);
                    // Possible writes of the block itself: their readers are not listed, only counted in the warning.
                    unknown.UnionWith(block.Symbols.Where(IsUnknown));
                }
                var readers = SymbolSites.Readers(byId.Values.Where(entry => entry != block));
                var symbols = block == null ? new[] { target } : block.Symbols.Where(IsWrite).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (string symbol in symbols)
                {
                    if (!Take(ref visits, MaxGraphVisits)) return;
                    var reported = new HashSet<(Entry Block, int Network)>();
                    foreach (var read in readers.Overlapping(symbol))
                    {
                        if (!Take(ref visits, MaxGraphVisits)) return;
                        if (IsUnknown(read)) unknown.Add(read);
                        if (!reported.Add((read.Block, read.NetworkIndex))) continue;
                        if (!Take(ref rowCount, MaxGraphRows)) return;
                        if (OnPage)
                            ImpactSite(IsUnknown(read) ? "Unknown" : "reader", read.Block, read.NetworkIndex, read.Line, block == null
                                ? new[] { symbol, read.Block.Id } : new[] { block.Id, symbol, read.Block.Id });
                        if (block == null) Follow(read.Block.Id, null, 1);
                    }
                }

                var callers = edges.GroupBy(e => (e.From, e.To, e.Network)).Select(g => g.First()).ToLookup(e => e.To, StringComparer.OrdinalIgnoreCase);
                while (pending.Count > 0)
                {
                    var (callee, depth) = pending.Dequeue();
                    foreach (var call in callers[callee])
                    {
                        if (!Take(ref visits, MaxGraphVisits)) return;
                        if (depth == maxDepth) { Truncated = true; break; }
                        if (!Take(ref rowCount, MaxGraphRows)) return;
                        if (OnPage)
                        {
                            var path = new Stack<string>();
                            path.Push(call.From);
                            for (string? id = callee; id != null; id = parents[id]) path.Push(id);
                            if (block == null) path.Push(target);
                            ImpactSite("caller", byId[call.From], call.Network, call.Line, path);
                        }
                        AddSymbol(links, callee, call.From);
                        Follow(call.From, callee, depth + 1);
                    }
                }
            }

            private void ImpactSite(string kind, Entry block, int networkIndex, int? line, IEnumerable<string> path) =>
                page.Add(WithLine(new JsonObject {
                    ["kind"] = kind, ["block"] = block.Id, ["blockName"] = block.Name, ["network"] = networkIndex + 1, ["networkIndex"] = networkIndex,
                    ["path"] = new JsonArray(path.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray())
                }, line));

            // BFS gives shortest depths. Count back edges separately so converging paths and repeated sites do not inflate cyclesStopped.
            internal int CountCycles()
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var stack = new Stack<(string Symbol, bool Leaving)>();
                int cycles = 0;
                foreach (var root in links)
                {
                    if (seen.Contains(root.Key)) continue;
                    stack.Push((root.Key, false));
                    while (stack.Count > 0)
                    {
                        var (symbol, leaving) = stack.Pop();
                        if (leaving) active.Remove(symbol);
                        else if (active.Contains(symbol)) cycles++;
                        else if (seen.Add(symbol))
                        {
                            active.Add(symbol);
                            stack.Push((symbol, true));
                            if (links.TryGetValue(symbol, out var children))
                                foreach (var child in children) stack.Push((child, false));
                        }
                    }
                }
                return cycles;
            }
        }
    }
}
