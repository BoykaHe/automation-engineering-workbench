using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Core.Security;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        internal sealed class AmbiguousTarget : ArgumentException
        {
            internal string Target { get; }
            internal string[] Candidates { get; }
            internal AmbiguousTarget(string target, string[] candidates)
                : base($"Several exports match '{target}'. Use an exact relative file identifier.", nameof(target))
            {
                Target = target;
                Candidates = candidates;
            }
        }

        internal sealed class Entry
        {
            public string Id = "", Name = "", Kind = "", FilePath = "";
            public string InstanceOf = "", SecondaryType = "", Language = "";
            public bool SdSystemInstance;
            public int? DeclarationLine;
            public List<(string Name, int Network, string? Instance, bool Global, int? Line)> Calls = new();
            public Dictionary<string, string> Parameters = new(StringComparer.OrdinalIgnoreCase);
            public List<Site> Symbols = new List<Site>();
            public HashSet<string> Members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private static Entry? ResolveCall((string Name, int Network, string? Instance, bool Global, int? Line) call,
            Dictionary<string, Entry[]> names, out string? target, out string? reason)
        {
            string callee = call.Name;
            if (callee.Length == 0 && call.Global && names.TryGetValue(call.Instance!, out var db)
                && db.Length == 1 && db[0].Kind == "SW.Blocks.InstanceDB")
                callee = db[0].InstanceOf;
            if (callee.Length == 0)
            {
                target = call.Instance;
                reason = call.Global ? "A unique instance DB export with its declared FB type is required"
                    : "The declared FB type of the multi-instance is required";
                return null;
            }
            target = callee;
            if (names.TryGetValue(callee, out var found) && found.Length == 1 && (call.Instance == null || found[0].Kind == "SW.Blocks.FB"))
            {
                reason = null;
                return found[0];
            }
            reason = found == null ? "Not in supplied exports (may be a system instruction or missing block)"
                : found.Length != 1 ? "Ambiguous name across supplied exports/scopes" : "Declared instance type is not an FB";
            return null;
        }

        internal static List<(string From, string To, int Network, int? Line)> CallEdges(
            List<Entry> entries, Dictionary<string, Entry[]> names, Action<Entry, string?, int, int?, string>? unresolvedCall = null)
        {
            var edges = new List<(string From, string To, int Network, int? Line)>();
            foreach (var e in entries)
                foreach (var call in e.Calls)
                {
                    var callee = ResolveCall(call, names, out string? target, out string? reason);
                    if (callee != null) edges.Add((e.Id, callee.Id, call.Network, call.Line));
                    else unresolvedCall?.Invoke(e, target, call.Network, call.Line, reason!);
                }
            return edges;
        }

        internal static Dictionary<string, string[]> Adjacency(List<(string From, string To, int Network, int? Line)> edges) =>
            edges.GroupBy(e => e.From).ToDictionary(g => g.Key, g => g.Select(e => e.To).Distinct().ToArray());

        internal static HashSet<string> Reachable(Dictionary<string, string[]> adjacency, string[] roots)
        {
            var reached = new HashSet<string>(roots);
            var queue = new Queue<string>(roots);
            while (queue.Count > 0)
            {
                if (!adjacency.TryGetValue(queue.Dequeue(), out var children)) continue;
                foreach (string child in children)
                    if (reached.Add(child)) queue.Enqueue(child);
            }
            return reached;
        }

        private static JsonObject WithLine(JsonObject row, int? line)
        {
            if (line.HasValue) row["line"] = line.Value;
            return row;
        }

        public static JsonObject Analyze(string directory, string action, string target, int maxDepth, int offset, int limit, IReadOnlyList<string>
                ? exportedFiles = null)
        {
            if (!Path.IsPathRooted(directory) || !Directory.Exists(directory)) throw new ArgumentException("Existing absolute export directory required.");
            if (!new[] { "summary", "callers", "callees", "callPaths", "unreachable", "references", "blocks", "accesses", "writeOnly", "unresolved",
                "trace", "impact", "unusedDefinitions", "readOnlyUnwritten", "stateMachines" }.Contains(action))
                throw new ArgumentException("Unknown reference action.");
            OfflineAnalysisLogic.ValidatePage(offset, limit);
            if (maxDepth < 1 || maxDepth > 50) throw new ArgumentException("maxDepth must be 1..50.");
            directory = Path.GetFullPath(directory);
            var prefix = directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var files = new List<string>(); var pending = new Stack<string>(); pending.Push(directory); int visitedFolders = 0;
            // No symlink recursion and no unbounded materialization before checking limits.
            if (exportedFiles != null)
            {
                if (exportedFiles.Count > 2000) throw new ArgumentException("Maximum 2000 export documents.");
                foreach (var source in exportedFiles)
                {
                    var file = Path.GetFullPath(source);
                    if (!PathContainment.IsWithin(file, prefix, allowRoot: false, StringComparison.OrdinalIgnoreCase)
                        || Path.GetDirectoryName(file) != directory)
                        throw new ArgumentException("Only published files directly under the export scope are accepted.");
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Reparse files refused.");
                    files.Add(file);
                }
                if (files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count) throw new ArgumentException("Duplicate export files.");
            }
            else while (pending.Count > 0)
            {
                var folder = pending.Pop();
                if (++visitedFolders > 4000) throw new ArgumentException("Directory traversal limit exceeded.");
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Reparse directories refused.");
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    if (!new[] { ".xml", ".scl", ".s7dcl" }.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Reparse files refused.");
                    files.Add(file); if (files.Count > 2000) throw new ArgumentException("Maximum 2000 export documents.");
                }
                foreach (var sub in Directory.EnumerateDirectories(folder)) {
                    pending.Push(sub); if (pending.Count > 2000) throw new ArgumentException("Directory traversal limit exceeded."); }
            }
            if (files.Count == 0) throw new ArgumentException("No exported PLC documents found; no references were queried.");
            var exports = CheckedExports(files, prefix);
            if (action == "stateMachines") return AnalyzeStateMachines(exports, target, offset, limit);
            bool simaticSd = files.Any(path => path.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase));
            var index = new ReferenceIndex(collectConstantUses: action == "unusedDefinitions");
            var entries = index.Entries;
            foreach (var export in exports) index.Read(export.Path, export.Id);
            index.Complete();
            if (entries.Count == 0 && action == "unusedDefinitions")
                throw new ArgumentException("No block exports could be indexed for unusedDefinitions.");
            if (entries.Count == 0 && index.Tags.Count == 0 && (!simaticSd || index.Failures.Count != 0))
                throw new ArgumentException(simaticSd ? "No supported single-block SimaticML or SIMATIC SD files could be indexed."
                    : "No supported single-block SimaticML files could be indexed.");
            if (entries.Count == 0 && index.TagTables > 0)
                index.NotRead.Add(new JsonObject { ["file"] = "", ["reason"] = "No block exports in the directory" });
            var names = index.ByName();
            var byId = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
            JsonObject AtCall(string caller, int network, int? line, JsonObject row, string? reason = null)
            {
                row["networkIndex"] = network;
                if (reason != null) row["reason"] = reason;
                row["block"] = caller;
                row["blockName"] = byId[caller].Name;
                row["network"] = network + 1;
                return WithLine(row, line);
            }
            var unresolved = new JsonArray();
            void UnresolvedCall(Entry caller, string? name, int network, int? line, string reason)
            {
                unresolved.Add(AtCall(caller.Id, network, line, new JsonObject { ["caller"] = caller.Id, ["name"] = name }, reason));
            }
            var edges = CallEdges(entries, names, UnresolvedCall);
            string Resolve()
            {
                if (byId.ContainsKey(target)) return target;
                if (names.TryGetValue(target, out var found) && found.Length == 1) return found[0].Id;
                if (found != null) throw new AmbiguousTarget(target, found.Select(entry => entry.Id).ToArray());
                throw new ArgumentException("Target not found. Use an exact file identifier from summary.", nameof(target));
            }
            var fields = new JsonObject();
            var rows = new JsonArray(); var truncated = false; var cycles = 0;
            int? graphCount = null;
            if (action == "blocks")
            {
                foreach (var e in entries)
                {
                    var callers = edges.Where(edge => edge.To == e.Id).ToArray();
                    var callees = edges.Where(edge => edge.From == e.Id).ToArray();
                    bool limited = callers.Length > 2000 || callees.Length > 2000 || e.Symbols.Count > 2000;
                    truncated |= limited;
                    rows.Add(WithLine(new JsonObject { ["id"] = e.Id, ["name"] = e.Name, ["kind"] = e.Kind,
                        ["callers"] =
                            new JsonArray(callers.Take(2000)
                                .Select(edge => AtCall(edge.From, edge.Network, edge.Line, new JsonObject { ["caller"] = edge.From })).ToArray()),
                        ["callees"] =
                            new JsonArray(callees.Take(2000)
                                .Select(edge => AtCall(edge.From, edge.Network, edge.Line, new JsonObject { ["callee"] = edge.To })).ToArray()),
                        ["referenceSites"] =
                            new JsonArray(e.Symbols.Take(2000).Select(site => site.Row("blocks")).ToArray()),
                        ["truncated"] = limited }, e.DeclarationLine));
                }
            }
            else if (action == "summary")
                foreach (var e in entries) rows
                    .Add(WithLine(new JsonObject { ["id"] = e.Id, ["name"] = e.Name, ["kind"] = e.Kind,
                        ["explicitCalls"] = e.Calls.Count, ["globalSymbolAccesses"] = e.Symbols.Count }, e.DeclarationLine));
            else if (action is "references" or "accesses")
                AddAccessRows(entries, target, action, rows, fields);
            else if (action == "writeOnly")
                AddWriteOnlyRows(entries, rows, fields);
            else if (action is "unusedDefinitions" or "readOnlyUnwritten")
            {
                fields["notCovered"] = ReferenceAuditLimits(action);
                if (action == "unusedDefinitions") AddUnusedDefinitions(index, rows);
                else AddReadOnlyUnwritten(index, names, rows, fields);
            }
            else if (action == "unresolved")
                AddUnresolvedRows(index, unresolved, names, rows, fields);
            else if (action is "trace" or "impact")
            {
                var graph = new GraphTraversal(rows, maxDepth, offset, limit);
                if (action == "trace") graph.Trace(entries, target);
                else graph.Impact(byId, edges, target, target.StartsWith("\"", StringComparison.Ordinal) ? null : byId[Resolve()]);
                graphCount = graph.RowCount;
                if (graph.UnknownCount != 0)
                    index.Warnings
                        .Add(graph.UnknownCount + " accesses next to the followed symbols have an unknown direction (accessKind Unknown). They are not "
                        + "followed and can be further readers or writers.");
                cycles = graph.CountCycles();
                truncated = graph.Truncated;
            }
            else if (action == "callers" || action == "callees")
            {
                var id = Resolve();
                foreach (var e in edges.Where(e => action == "callers" ? e.To == id : e.From == id)) rows
                    .Add(AtCall(e.From, e.Network, e.Line, new JsonObject { ["caller"] = e.From, ["callee"] = e.To }));
            }
            else
            {
                if (action == "callPaths" && entries.Count == 0) Resolve();
                var roots = entries.Where(e => e.Kind == "SW.Blocks.OB").Select(e => e.Id).ToArray();
                if (roots.Length == 0) throw new TiaMcp.Adapters.Contracts.AdapterPreconditionException(
                    "No OB roots in supplied exports; reachability cannot be evaluated.", nameof(directory));
                var adjacency = Adjacency(edges);
                var reached = Reachable(adjacency, roots);
                if (action == "unreachable")
                    foreach (var e in entries.Where(e => !reached.Contains(e.Id) && (e.Kind == "SW.Blocks.FC" || e.Kind == "SW.Blocks.FB"))) rows
                        .Add(WithLine(new JsonObject { ["id"] = e.Id,
                            ["classification"] = "No explicit call path from supplied OBs; not proof of unused code" }, e.DeclarationLine));
                else
                {
                    var wanted = Resolve(); int visits = 0;
                    void Walk(string id, List<string> path)
                    {
                        if (++visits > MaxGraphVisits || rows.Count >= MaxGraphRows) { truncated = true; return; }
                        if (path.Contains(id)) { cycles++; return; }
                        var next = new List<string>(path) { id };
                        if (id == wanted) {
                            rows.Add(new JsonObject { ["path"] = new JsonArray(next.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()) }); return; }
                        if (!adjacency.TryGetValue(id, out var children)) return;
                        if (next.Count - 1 >= maxDepth) { truncated = true; return; }
                        foreach (var child in children) { if (truncated && visits > MaxGraphVisits) break; Walk(child, next); }
                    }
                    foreach (var root in roots) Walk(root, new List<string>());
                }
            }
            int rowCount = graphCount ?? rows.Count;
            var page = graphCount.HasValue ? rows : new JsonArray(rows.Skip(offset).Take(limit).Select(n => n!.DeepClone()).ToArray());
            bool indexedSd = entries.Any(e => e.DeclarationLine.HasValue);
            string scope = indexedSd
                ? "Explicit calls and global symbols in supplied SimaticML and SIMATIC SD .s7dcl networks (V20/V21). " +
                    "SD quoted globals are reported as GlobalVariable, including constants. "
                : "Only explicit SimaticML CallInfo and global Symbol nodes in supplied files. ";
            var result = new JsonObject { ["action"] = action, ["fileCount"] = files.Count, ["indexedBlocks"] = entries.Count,
                ["failures"] = index.Failures, ["warnings"] = index.Warnings, ["unresolvedCalls"] = unresolved, ["rowCount"] = rowCount,
                ["offset"] = offset, ["rows"] = page, ["hasMore"] = offset + page.Count < rowCount, ["truncated"] = truncated, ["cyclesStopped"] = cycles,
                ["inputParsedCompletely"] = index.Failures.Count == 0, ["coverage"] = index.Coverage(indexedSd), ["coverageComplete"] = false,
                ["dataComplete"] = false,
                ["nativeCrossReferencesQueried"] = false, ["safeToDelete"] = false,
                ["scope"] = scope + "Indirect/dynamic calls, HMI references, external clients and omitted exports are not covered. " +
                    "No destructive decision may be inferred from an empty result."
                };
            if (action == "trace")
                result["scope"] = (string?)result["scope"] + " A hop links a read to a write in the same network. Statement-level data flow is not evaluated.";
            foreach (var field in fields) result.Add(field.Key, field.Value?.DeepClone());
            return result;
        }

        private static IEnumerable<(string Path, string Id)> CheckedExports(List<string> files, string prefix)
        {
            long bytes = 0;
            foreach (var path in files.OrderBy(p => p, StringComparer.Ordinal))
            {
                bytes += new FileInfo(path).Length;
                if (path.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase))
                {
                    var resource = new FileInfo(Path.ChangeExtension(path, ".s7res"));
                    if (resource.Exists)
                    {
                        if ((resource.Attributes & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Reparse files refused.");
                        bytes += resource.Length;
                    }
                }
                if (bytes > 64L * 1024 * 1024) throw new ArgumentException("Export set exceeds 64 MiB.");
                yield return (path, path.Substring(prefix.Length).Replace('\\', '/'));
            }
        }
    }
}
