using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcp.Adapters.Contracts
{
    /// <summary>
    /// The pins of system instructions that only read their operand. A pin that is not listed may write: the list is kept short on purpose,
    /// and a missing entry reports an access of unknown direction instead of a wrong read.
    /// </summary>
    public static class PlcInstructionInputs
    {
        private static readonly string[] Numbered = { "in" };
        private static readonly string[] Timer = { "IN", "PT", "R" }, Counter = { "CU", "CD", "R", "LD", "PV" };
        private static readonly string[] Compare = { "pre", "in1", "in2" }, Unary = { "in" };

        // Sources. Contact to comparisons, O, Move, Add, Rs, PBox, PContact and TON: pin tables of
        // third_party/simaticml-decoder/docs/SIMATICML_READING_GUIDE.md, "Complete Pin Reference", and their siblings. MoveBlockI, FillBlockI,
        // Chars_TO_Strg, RCV_PTP, TONR and counters: PlcLadderDrawing.DefaultPins. The other names: PlcLadderDrawing.BoxInstructions
        // and siemens-plc-tools call_extractor.py. These lists name no pins; their pins are the Input parameters of the STEP 7 instruction
        // and no export in the repository confirms them. InOut parameters, such as Chars of Chars_TO_Strg, are left out on purpose.
        // LAD and FBD parts. "in" in Numbered parts also stands for in1, in2 and so on.
        private static readonly IReadOnlyDictionary<string, string[]> Parts = Table(
            (new[] { "Contact" }, new[] { "in", "operand" }),
            (new[] { "PContact", "NContact" }, new[] { "in", "pre", "operand" }),
            (new[] { "Coil", "SCoil", "RCoil", "PCoil", "NCoil", "PBox", "NBox", "Not" }, Unary),
            (new[] { "Sr" }, new[] { "s", "r1" }),
            (new[] { "Rs" }, new[] { "s1", "r" }),
            (new[] { "Eq", "Ne", "Gt", "Ge", "Lt", "Le" }, Compare),
            (new[] { "InRange", "OutRange" }, new[] { "pre", "min", "in", "max" }),
            (new[] { "A", "O", "X", "And", "Or", "Xor", "Add", "Sub", "Mul", "Div", "Mod", "Min", "Max", "Calculate", "Calc",
                "Expt" }, Numbered),
            (new[] { "Move", "Convert", "Conv", "Round", "Trunc", "Ceil", "Floor", "Neg", "Abs", "Sqr", "Sqrt", "Exp", "Ln", "Sin", "Cos", "Tan",
                "Asin", "Acos", "Atan", "Invert", "Swap" }, Unary),
            (new[] { "Shl", "Shr", "Rol", "Ror" }, new[] { "in", "n" }),
            (new[] { "Sel" }, new[] { "g", "in0", "in1" }),
            (new[] { "Demux" }, new[] { "k", "in" }),
            (new[] { "MoveBlockI", "MoveBlockU", "FillBlockI", "FillBlockU" }, new[] { "in", "count" }),
            (new[] { "BLKMOV", "UBLKMOV" }, new[] { "srcblk" }),
            (new[] { "Chars_TO_Strg" }, new[] { "pchars", "cnt" }),
            (new[] { "RCV_PTP" }, new[] { "en_r", "port" }),
            (new[] { "Scale_X", "Norm_X" }, new[] { "min", "value", "max" }),
            (new[] { "Limit" }, new[] { "mn", "in", "mx" }),
            (new[] { "TON", "TOF", "TP", "TONR" }, Timer),
            (new[] { "CTU", "CTD", "CTUD" }, Counter));

        // SCL functions whose parameters are all inputs.
        private static readonly HashSet<string> Functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ABS", "SQR", "SQRT", "EXP", "LN", "SIN", "COS", "TAN", "ASIN", "ACOS", "ATAN", "MIN", "MAX", "LIMIT", "SEL", "MUX", "TRUNC", "ROUND", "CEIL",
            "FLOOR", "FRAC", "NORM_X", "SCALE_X", "SHL", "SHR", "ROL", "ROR", "SWAP", "LEN", "CONCAT", "LEFT", "RIGHT", "MID", "FIND", "INSERT", "DELETE",
            "REPLACE", "EXPT"
        };
        private static readonly HashSet<string> BlockMoves = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "MOVE_BLK", "UMOVE_BLK", "FILL_BLK", "UFILL_BLK" };
        // Conversions between elementary types have the one input IN. Others, such as Strg_TO_Chars, also write InOut or output pins.
        private const string Elementary = "(?:BOOL|[SDL]?WORD|BYTE|U?[SDL]?INT|L?REAL|L?TIME|DATE|L?TOD|L?DT|DTL|W?CHAR|W?STRING|BCD16|BCD32)";
        private static readonly Regex Conversion = new Regex(@"\A" + Elementary + "_TO_" + Elementary + @"\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly HashSet<string> SystemInstance =
            new HashSet<string>(Timer.Concat(Counter).Concat(new[] { "CLK" }), StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Indirect = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "POKE", "POKE_BOOL", "POKE_BLK", "MOVE_BLK_VARIANT", "VariantPut", "Deserialize", "Serialize", "BLKMOV", "UBLKMOV", "WRIT_DBL" };

        public static bool Part(string name, string pin)
        {
            if (pin.Equals("en", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.Equals("Mux", StringComparison.OrdinalIgnoreCase) && (Matches(pin, "k", "else") || Part("Calculate", pin))) return true;
            return Parts.TryGetValue(name, out var pins) && (pins.Contains(pin, StringComparer.OrdinalIgnoreCase)
                || pins == Numbered && pin.StartsWith("in", StringComparison.OrdinalIgnoreCase) && pin.Skip(2).All(char.IsDigit));
        }

        /// <summary>SIMATIC SD writes parts in its own spelling, for example GT_Contact and TON.</summary>
        public static bool SdPart(string name, string pin)
        {
            const string contact = "_CONTACT";
            return Part(name.EndsWith(contact, StringComparison.OrdinalIgnoreCase) && name.Length == contact.Length + 2
                ? name.Substring(0, 2) : name, pin);
        }

        /// <summary>An input of an SCL function. pin is empty for an argument without a name.</summary>
        public static bool Function(string name, string pin) => Functions.Contains(name)
            || BlockMoves.Contains(name) && Matches(pin, "IN", "COUNT")
            || (pin.Length == 0 || pin.Equals("IN", StringComparison.OrdinalIgnoreCase)) && Conversion.IsMatch(name);

        private static readonly Regex SystemName = new Regex(
            @"\A(?:(?:TONR?|TOF|TP|IEC_L?TIMER)(?:_L?TIME)?|(?:CTUD?|CTD|IEC_U?[SDL]?COUNTER)(?:_U?[SDL]?INT)?|[RF]_TRIG)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>An input of the instruction or system instance type with this name.</summary>
        public static bool SystemPin(string type, string pin) => Instance(pin) && SystemName.IsMatch(type);

        // Memory that an instruction reads and writes: edge bits, flip-flops, counting in place.
        public static bool Memory(string name, string pin) => pin == "bit" && Matches(name, "PContact", "NContact", "PBox", "NBox", "PCoil", "NCoil")
            || pin == "operand" && Matches(name, "Sr", "Rs", "Inc", "Dec");

        private static bool Matches(string name, params string[] names) => names.Contains(name, StringComparer.OrdinalIgnoreCase);

        // Pins of IEC timers, counters and edge instances.
        public static bool Instance(string pin) => SystemInstance.Contains(pin);

        // Writes through a pointer, an address or a Variant: the program text does not name the target.
        public static bool WritesIndirectly(string name) => Indirect.Contains(name);

        private static IReadOnlyDictionary<string, string[]> Table(params (string[] Names, string[] Pins)[] rows) =>
            rows.SelectMany(row => row.Names.Select(name => (name, row.Pins))).ToDictionary(p => p.name, p => p.Pins, StringComparer.OrdinalIgnoreCase);
    }
}
