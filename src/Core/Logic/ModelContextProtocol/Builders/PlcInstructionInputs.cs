using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>
    /// The pins of system instructions that only read their operand. A pin that is not listed may write: the list is kept short on purpose,
    /// and a missing entry leaves a signal out of a plant model instead of driving a tag that the program writes.
    /// </summary>
    internal static class PlcInstructionInputs
    {
        private static readonly string[] Numbered = { "in" };
        private static readonly string[] Timer = { "IN", "PT", "R" }, Counter = { "CU", "CD", "R", "LD", "PV" };
        private static readonly string[] Compare = { "pre", "in1", "in2" }, Unary = { "in" };

        // LAD and FBD parts. "in" in Numbered parts also stands for in1, in2 and so on.
        private static readonly IReadOnlyDictionary<string, string[]> Parts = Table(
            (new[] { "Contact" }, new[] { "in", "operand" }),
            (new[] { "PContact", "NContact" }, new[] { "in", "pre", "operand" }),
            (new[] { "Coil", "SCoil", "RCoil", "PCoil", "NCoil", "PBox", "NBox", "Not" }, Unary),
            (new[] { "Sr" }, new[] { "s", "r1" }),
            (new[] { "Rs" }, new[] { "s1", "r" }),
            (new[] { "Eq", "Ne", "Gt", "Ge", "Lt", "Le" }, Compare),
            (new[] { "InRange", "OutRange" }, new[] { "pre", "min", "in", "max" }),
            (new[] { "A", "O", "X", "And", "Or", "Xor", "Add", "Sub", "Mul", "Div", "Mod", "Min", "Max" }, Numbered),
            (new[] { "Move", "Convert", "Conv", "Round", "Trunc", "Ceil", "Floor", "Neg", "Abs", "Sqr", "Sqrt", "Exp", "Ln", "Sin", "Cos", "Tan",
                "Asin", "Acos", "Atan", "Invert" }, Unary),
            (new[] { "Scale_X", "Norm_X" }, new[] { "min", "value", "max" }),
            (new[] { "Limit" }, new[] { "mn", "in", "mx" }),
            (new[] { "TON", "TOF", "TP", "TONR" }, Timer),
            (new[] { "CTU", "CTD", "CTUD" }, Counter));

        // SCL functions whose parameters are all inputs.
        private static readonly HashSet<string> Functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ABS", "SQR", "SQRT", "EXP", "LN", "SIN", "COS", "TAN", "ASIN", "ACOS", "ATAN", "MIN", "MAX", "LIMIT", "SEL", "MUX", "TRUNC", "ROUND", "CEIL",
            "FLOOR", "FRAC", "NORM_X", "SCALE_X", "SHL", "SHR", "ROL", "ROR", "SWAP", "LEN", "CONCAT", "LEFT", "RIGHT", "MID", "FIND"
        };
        private static readonly Regex Conversion = new Regex(@"\A[A-Z]+_TO_[A-Z]+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly HashSet<string> SystemInstance =
            new HashSet<string>(Timer.Concat(Counter).Concat(new[] { "CLK" }), StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Indirect = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "POKE", "POKE_BOOL", "POKE_BLK", "MOVE_BLK_VARIANT", "VariantPut", "Deserialize", "Serialize", "BLKMOV", "UBLKMOV", "WRIT_DBL" };

        internal static bool Part(string name, string pin)
        {
            if (pin.Equals("en", StringComparison.OrdinalIgnoreCase)) return true;
            return Parts.TryGetValue(name, out var pins) && (pins.Contains(pin, StringComparer.OrdinalIgnoreCase)
                || pins == Numbered && pin.StartsWith("in", StringComparison.OrdinalIgnoreCase) && pin.Skip(2).All(char.IsDigit));
        }

        /// <summary>SIMATIC SD writes parts in its own spelling, for example GT_Contact and TON.</summary>
        internal static bool SdPart(string name, string pin)
        {
            const string contact = "_CONTACT";
            return Part(name.EndsWith(contact, StringComparison.OrdinalIgnoreCase) && name.Length == contact.Length + 2
                ? name.Substring(0, 2) : name, pin);
        }

        internal static bool Function(string name) => Functions.Contains(name) || Conversion.IsMatch(name);

        // Pins of IEC timers, counters and edge instances.
        internal static bool Instance(string pin) => SystemInstance.Contains(pin);

        // Writes through a pointer, an address or a Variant: the program text does not name the target.
        internal static bool WritesIndirectly(string name) => Indirect.Contains(name);

        private static IReadOnlyDictionary<string, string[]> Table(params (string[] Names, string[] Pins)[] rows) =>
            rows.SelectMany(row => row.Names.Select(name => (name, row.Pins))).ToDictionary(p => p.name, p => p.Pins, StringComparer.OrdinalIgnoreCase);
    }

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
