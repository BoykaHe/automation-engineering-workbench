using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcp.Logic.V4.Inputs;

namespace TiaMcp.Logic.V4.Construction
{
    // Foundation is deliberately narrower than the full engine's pure builders.
    // Sources: OfflineCompositionBuilders.cs:20, OfflineBlockCompositionBuilders.cs:14,
    // OfflineLadderBuilders.cs:17, OfflineXmlBuilders.cs:18. No host capability is inferred here.
    internal static partial class FoundationConstructionValidation
    {
        private static readonly HashSet<string> LadderTypes = new HashSet<string>(StringComparer.Ordinal)
        { "Bool", "Byte", "Word", "DWord", "LWord", "SInt", "USInt", "Int", "UInt", "DInt", "UDInt", "LInt", "ULInt", "Real", "LReal" };

        internal static void Validate(ConstructionSpec spec)
        {
            switch (spec)
            {
                case UdtSpec udt:
                    Require(!string.IsNullOrWhiteSpace(udt.Name) && udt.Members.Count > 0, "UDT requires a name and at least one entry in members.");
                    break;
                case PlcTagTableSpec table:
                    NotEmpty(table.Tags.Count, "/tags");
                    break;
                case GlobalDbSpec db:
                    NotEmpty(db.StaticMembers.Count, "/staticMembers");
                    Literal(db.DbName, "/dbName");
                    for (int i = 0; i < db.StaticMembers.Count; i++)
                    {
                        OptionalElement(db.StaticMembers[i].EffectiveComment, At("/staticMembers", i));
                        OptionalElement(db.StaticMembers[i].StartValue ?? "", At("/staticMembers", i) + "/startValue");
                    }
                    break;
                case StructuredTextSpec st:
                    StructuredText(st, "");
                    break;
                case SclBlockSpec block:
                    var fb = block as FbBlockSpec;
                    Interface(false, fb == null, block.Inputs, block.Outputs, fb?.Inouts, fb?.Statics, fb?.Temps);
                    StructuredText(block.StructuredText, "/structuredText");
                    break;
                case LadFcBlockSpec lad:
                    Identifier(lad.BlockName, "/blockName");
                    Interface(true, true, lad.Inputs, lad.Outputs);
                    NotEmpty(lad.Networks.Count, "/networks");
                    ConstructionJson.Limit(lad.Networks.Count, ConstructionJson.MaxNetworks);
                    break;
            }
            int parameters = 0;
            foreach (var (call, at) in Calls(spec))
            {
                Identifier(call.CallName, at + "/callName");
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "en", "eno" };
                for (int i = 0; i < call.Parameters.Count; i++)
                {
                    var p = call.Parameters[i];
                    string here = At(at + "/parameters", i);
                    ConstructionJson.Limit(++parameters, ConstructionJson.MaxItems);
                    Identifier(p.Name, here + "/name");
                    Require(names.Add(p.Name), "Duplicate or reserved call port.", here + "/name");
                    Require(p.Section == "Input" || p.Section == "Output", "Unsupported call direction.", here + "/section");
                    DataType(p.DataType, here + "/dataType");
                    if (p.EffectiveSource == CallSourceKind.Constant)
                        Require(p.Section == "Input" && !string.IsNullOrWhiteSpace(p.ConstantValue),
                            "Constant requires a nonempty input value.", here + "/constantValue");
                    else
                    {
                        Require(p.EffectiveSource == CallSourceKind.Global, "Foundation supports global or constant call sources only.",
                            here + "/sourceKind");
                        NotEmpty(p.SymbolPath!.Count, here + "/symbolPath");
                        ConstructionJson.Limit(p.SymbolPath.Count, 32);
                        for (int j = 0; j < p.SymbolPath.Count; j++) Identifier(p.SymbolPath[j], At(here + "/symbolPath", j));
                    }
                }
            }
        }

        private static IEnumerable<(FlgNetCallSpec Call, string At)> Calls(ConstructionSpec spec) => spec is LadFcBlockSpec lad
            ? lad.Networks.Select((network, i) => (network.Call, At: At("/networks", i) + "/call"))
                .Where(row => row.Call != null).Select(row => (row.Call!, row.At))
            : ConstructionAdapter.Calls(spec).Select(call => (call, ""));

        private static void Interface(bool ladder, bool reserveReturn, params IReadOnlyList<Member>?[] sections)
        {
            int count = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (reserveReturn) names.Add("Ret_Val");
            var rows = sections.SelectMany((section, s) => (section ?? Array.Empty<Member>())
                .Select((member, i) => (Member: member, Place: At(SectionNames[s], i))));
            foreach (var (member, place) in rows)
            {
                ConstructionJson.Limit(++count, ConstructionJson.MaxItems);
                Require(names.Add(member.Name), "Duplicate or reserved interface name.", place + "/name");
                Require(member.EffectiveComment.Length == 0 || !string.IsNullOrWhiteSpace(member.EffectiveComment),
                        "Whitespace-only member comment is unsupported.", place);
                if (ladder) { Identifier(member.Name, place + "/name"); DataType(member.Datatype, place + "/datatype"); }
            }
        }

        private static void StructuredText(StructuredTextSpec spec, string at)
        {
            NotEmpty(spec.Operations.Count, at + "/operations");
            Require((spec.FirstUid ?? 21) >= 1 && (spec.FirstUid ?? 21) <= 1000000000, "firstUid must be 1..1000000000.", at + "/firstUid", "1..1000000000");
            for (int i = 0; i < spec.Operations.Count; i++)
            {
                var op = spec.Operations[i];
                string here = At(at + "/operations", i);
                if (op is IndentedStatement indented)
                    Require((indented.Indent ?? 0) >= 0 && (indented.Indent ?? 0) <= 4096, "indent must be 0..4096.", here + "/indent", "0..4096");
                switch (op)
                {
                    case AssignmentStatement assignment:
                        Symbol(assignment.Target, here + "/target");
                        if (assignment.Source != null) Symbol(assignment.Source, here + "/source");
                        else {
                            Require(!string.IsNullOrWhiteSpace(assignment.LiteralValue), "Assignment literal must not be empty.", here + "/literalValue");
                            Literal(assignment.LiteralValue!, here + "/literalValue");
                        }
                        break;
                    case ConditionStatement condition: Symbol(condition.Condition, here + "/condition"); break;
                    case TokenStatement token: Attribute(token.Text, here + "/text"); break;
                    case LiteralStatement literal: Literal(literal.Value, here + "/value"); break;
                    case BlankStatement blank:
                        Require((blank.Count ?? 1) >= 1 && (blank.Count ?? 1) <= 4096, "blank count must be 1..4096.", here + "/count", "1..4096");
                        break;
                    case SymbolStatement symbol:
                        Attribute(symbol.Name, here + "/name");
                        if (symbol.Op == "global")
                            Require(!symbol.Name.Contains('"') && !symbol.Name.Contains('#') && !symbol.Name.Split('.').Any(string.IsNullOrWhiteSpace),
                                    "Unsupported global path.", here + "/name");
                        else if (symbol.Op == "local")
                            Require(symbol.Name == symbol.Name.Trim() && !symbol.Name.Contains('.') && !symbol.Name.Contains('#') && !symbol.Name.Contains('"'),
                                    "Single local name required.", here + "/name");
                        else Symbol(symbol.Name, here + "/name");
                        break;
                    case LineStatement line:
                        NotEmpty(line.Items.Count, here + "/items");
                        for (int j = 0; j < line.Items.Count; j++)
                        {
                            var item = line.Items[j];
                            string place = At(here + "/items", j);
                            if (item.Kind == LineItemKind.Literal) Literal(item.Text, place);
                            else if (item.Kind == LineItemKind.Symbol) Symbol(item.Text, place);
                            else Attribute(item.Text, place);
                        }
                        break;
                }
            }
        }

        private static readonly string[] SectionNames = { "/inputs", "/outputs", "/inouts", "/statics", "/temps" };
        private static string At(string list, int index) => list + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        private static void NotEmpty(int count, string at) => Require(count > 0, "At least 1 item is required.", at, "at least 1 item");
        private static void Attribute(string text, string at) =>
            Require(text.IndexOfAny(new[] { '\r', '\n', '\t' }) < 0, "Unsupported XML attribute whitespace.", at);
        private static void Literal(string text, string at) => Require(!text.Contains('\r'), "Unsupported XML element carriage return.", at);
        private static void OptionalElement(string text, string at)
        {
            Require(text.Length == 0 || !string.IsNullOrWhiteSpace(text), "Whitespace-only optional element is unsupported.", at);
            Literal(text, at);
        }
        private static void Symbol(string value, string at)
        {
            Attribute(value, at);
            Require(!string.IsNullOrWhiteSpace(value) && value == value.Trim(), "Unsupported symbol whitespace.", at);
            var text = value.StartsWith("#", StringComparison.Ordinal) ? value.Substring(1) : value;
            if (text.Contains('"'))
            {
                Require(!value.StartsWith("#", StringComparison.Ordinal) && text.Length >= 3 && text[0] == '"'
                    && text[text.Length - 1] == '"' && text.Count(c => c == '"') == 2, "Unsupported quoted symbol path.", at);
                text = text.Substring(1, text.Length - 2);
            }
            Require(!text.Split('.').Any(s => string.IsNullOrWhiteSpace(s) || s != s.Trim()), "Invalid symbol path.", at);
        }
        private static void Identifier(string text, string at) => Require(InputGuard.Identifier(text) && (char.IsLetter(text[0]) || text[0] == '_'),
            "Simple PLC identifier required.", at, "simple PLC identifier");
        private static void DataType(string text, string at) => Require(LadderTypes.Contains(text), "Unsupported ladder datatype.", at);
        private static void Require(bool condition, string message, string at = "", string? expected = null) =>
            ConstructionJson.Require(condition, message, at, expected);
    }
}
