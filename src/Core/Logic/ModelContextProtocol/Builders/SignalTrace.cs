using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>One step of a signal's path, from the operator's side towards the PLC. Today the path holds the PLC symbol
    /// alone; a later HMI hop (screen object, HMI tag) is prepended in front of it.</summary>
    public sealed class SignalHop
    {
        public SignalHop(string kind, string name) { Kind = kind; Name = name; }
        public string Kind { get; }
        public string Name { get; }
    }

    /// <summary>A network that writes the traced symbol.</summary>
    public sealed class SignalWriter
    {
        public SignalWriter(string file, string block, int network, string networkTitle, string language, string symbol, string accessKind,
            string? element)
        {
            File = file; Block = block; Network = network; NetworkTitle = networkTitle; Language = language; Symbol = symbol;
            AccessKind = accessKind; Element = element;
        }
        /// <summary>The export's identifier relative to the export directory.</summary>
        public string File { get; }
        public string Block { get; }
        /// <summary>One-based, as TIA numbers networks.</summary>
        public int Network { get; }
        public string NetworkTitle { get; }
        public string Language { get; }
        /// <summary>The exact written symbol; a member below the traced component when it is wider.</summary>
        public string Symbol { get; }
        public string AccessKind { get; }
        /// <summary>The writing element when the export classifies it (assign, set, reset, ...), else null.</summary>
        public string? Element { get; }
    }

    public sealed class SignalTraceResult
    {
        public SignalTraceResult(IReadOnlyList<SignalHop> path, IReadOnlyList<SignalWriter> writers, IReadOnlyList<SignalWriter>? possibleWriters = null)
        {
            Path = path;
            Writers = writers;
            PossibleWriters = possibleWriters ?? Array.Empty<SignalWriter>();
        }
        public IReadOnlyList<SignalHop> Path { get; }
        public IReadOnlyList<SignalWriter> Writers { get; }
        /// <summary>Accesses of unknown direction: none of them is a proven writer, and without them "no writer" is not proven.</summary>
        public IReadOnlyList<SignalWriter> PossibleWriters { get; }
    }

    /// <summary>Offline trace from a PLC symbol to the networks that write it, over a directory of SimaticML exports.</summary>
    public static class SignalTrace
    {
        public const string PlcSymbol = "plcSymbol";
        private const int PageSize = 500;

        /// <summary>"DB_Out.Lamp" becomes "\"DB_Out\".\"Lamp\""; an already quoted path is kept.</summary>
        public static string Quote(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A PLC symbol is required.", nameof(path));
            path = path.Trim();
            if (path.StartsWith("\"", StringComparison.Ordinal)) return path;
            return string.Join(".", path.Split('.').Select(part => "\"" + part.Replace("\"", "\"\"") + "\""));
        }

        /// <summary>Every write site of <paramref name="symbol"/> and of its members, in export and network order.</summary>
        public static SignalTraceResult Writers(string directory, string symbol)
        {
            string target = Quote(symbol);
            var writers = new List<SignalWriter>();
            var possible = new List<SignalWriter>();
            for (int offset = 0; ; offset += PageSize)
            {
                var result = PlcOfflineReferences.Analyze(directory, "accesses", target, 10, offset, PageSize);
                foreach (var row in result["rows"]!.AsArray().OfType<JsonObject>())
                {
                    string kind = (string?)row["accessKind"] ?? "";
                    if (kind is not ("Write" or "ReadWrite" or "Unknown")) continue;
                    (kind == "Unknown" ? possible : writers).Add(new SignalWriter((string)row["block"]!, (string)row["blockName"]!, (int)row["network"]!,
                        (string?)row["networkTitle"] ?? "", (string?)row["language"] ?? "", (string)row["symbol"]!, kind, (string?)row["writeKind"]));
                }
                if (result["hasMore"]?.GetValue<bool>() != true) break;
            }
            return new SignalTraceResult(new[] { new SignalHop(PlcSymbol, target) }, writers, possible);
        }

        public static JsonObject ToJson(SignalTraceResult trace)
        {
            static JsonArray Rows(IEnumerable<SignalWriter> writers) => new JsonArray(writers.Select(writer => (JsonNode)new JsonObject
            {
                ["file"] = writer.File, ["block"] = writer.Block, ["network"] = writer.Network, ["networkTitle"] = writer.NetworkTitle,
                ["language"] = writer.Language, ["symbol"] = writer.Symbol, ["accessKind"] = writer.AccessKind, ["element"] = writer.Element
            }).ToArray());
            var result = new JsonObject
            {
                ["path"] = new JsonArray(trace.Path.Select(hop => (JsonNode)new JsonObject { ["kind"] = hop.Kind, ["name"] = hop.Name }).ToArray()),
                ["writers"] = Rows(trace.Writers)
            };
            if (trace.PossibleWriters.Count != 0) result["possibleWriters"] = Rows(trace.PossibleWriters);
            return result;
        }
    }
}
