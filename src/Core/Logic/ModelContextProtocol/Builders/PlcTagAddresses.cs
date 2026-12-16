using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>The bits that a PLC tag or an absolute operand occupies. Open: its length is not known, so it may reach further.</summary>
    internal sealed class PlcAddress
    {
        private static readonly Regex Format = new Regex(@"\A%?(?<area>[IEQAM])(?<size>[XBWDL]?)(?<byte>[0-9]{1,6})(?:\.(?<bit>[0-7]))?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly IReadOnlyDictionary<string, int> Sizes = new[]
            {
                (1, new[] { "Bool" }), (8, new[] { "Byte", "SInt", "USInt", "Char" }),
                (16, new[] { "Word", "Int", "UInt", "Date", "WChar", "S5Time" }),
                (32, new[] { "DWord", "DInt", "UDInt", "Real", "Time", "Time_Of_Day", "TOD" }),
                (64, new[] { "LWord", "LInt", "ULInt", "LReal", "LTime", "LDT", "LTOD", "LTime_Of_Day", "Date_And_Time", "DT" })
            }.SelectMany(row => row.Item2.Select(type => (type, row.Item1))).ToDictionary(p => p.type, p => p.Item2, StringComparer.OrdinalIgnoreCase);

        private readonly char area;
        private readonly long start, end;
        internal bool Open { get; }

        private PlcAddress(char area, long start, long end, bool open) { this.area = area; this.start = start; this.end = end; Open = open; }

        /// <summary>dataType is null for an absolute operand, whose size follows from its spelling.</summary>
        internal static PlcAddress? Parse(string address, string? dataType)
        {
            var match = Format.Match(address.Trim());
            if (!match.Success) return null;
            char area = char.ToUpperInvariant(match.Groups["area"].Value[0]) switch { 'E' => 'I', 'A' => 'Q', var other => other };
            long start = long.Parse(match.Groups["byte"].Value, CultureInfo.InvariantCulture) * 8
                + (match.Groups["bit"].Success ? match.Groups["bit"].Value[0] - '0' : 0);
            int spelled = match.Groups["size"].Value.ToUpperInvariant() switch { "B" => 8, "W" => 16, "D" => 32, "L" => 64, _ => 1 };
            int size = 0;
            bool known = dataType == null || Sizes.TryGetValue(dataType.Trim(), out size);
            return new PlcAddress(area, start, known ? start + Math.Max(spelled, size) : long.MaxValue, !known);
        }

        internal bool Overlaps(PlcAddress other) => area == other.area && start < other.end && other.start < end;
    }

    /// <summary>The addresses of the exported tag tables. Two names for one address are one tag.</summary>
    internal sealed class PlcTagAddresses
    {
        private readonly Dictionary<string, PlcAddress?> tags = new Dictionary<string, PlcAddress?>(StringComparer.OrdinalIgnoreCase);

        internal void Add(string name, string dataType, string address) => tags[name] = PlcAddress.Parse(address, dataType);

        internal PlcAddress? Of(IReadOnlyList<PathPart> path) => path.Count != 0 && tags.TryGetValue(path[0].Name, out var address) ? address : null;

        /// <summary>Whether both symbols can be the same storage. certain is false when only a tag of unknown length could reach the other one.</summary>
        internal bool Same(IReadOnlyList<PathPart> first, IReadOnlyList<PathPart> second, out bool certain)
        {
            certain = true;
            if (first.Count == 0 || second.Count == 0) return false;
            if (first[0].Name.Equals(second[0].Name, StringComparison.OrdinalIgnoreCase)) return PathPart.Overlap(first, second);
            return Same(Of(first), Of(second), out certain);
        }

        internal static bool Same(PlcAddress? first, PlcAddress? second, out bool certain)
        {
            certain = first != null && second != null && !first.Open && !second.Open;
            return first != null && second != null && first.Overlaps(second);
        }
    }
}
