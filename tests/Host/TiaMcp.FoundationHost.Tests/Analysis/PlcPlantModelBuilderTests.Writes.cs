using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.Generation.Tests;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.ModelContextProtocol;
using Xunit;

// The model must never drive a tag that the program writes or may write.
public sealed partial class PlcPlantModelBuilderTests
{
    // The read-only pins of each instruction by its documentation, kept apart from the list of the product on purpose.
    private static readonly Dictionary<string, string[]> ReadPins = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Contact"] = ["in", "operand"], ["PContact"] = ["in", "pre", "operand"], ["NContact"] = ["in", "pre", "operand"],
        ["Coil"] = ["in"], ["SCoil"] = ["in"], ["RCoil"] = ["in"], ["PCoil"] = ["in"], ["NCoil"] = ["in"], ["PBox"] = ["in"], ["NBox"] = ["in"],
        ["Not"] = ["in"], ["Sr"] = ["s", "r1"], ["Rs"] = ["s1", "r"],
        ["Eq"] = ["pre", "in1", "in2"], ["Ne"] = ["pre", "in1", "in2"], ["Gt"] = ["pre", "in1", "in2"], ["Ge"] = ["pre", "in1", "in2"],
        ["Lt"] = ["pre", "in1", "in2"], ["Le"] = ["pre", "in1", "in2"],
        ["A"] = ["in1", "in2", "in"], ["O"] = ["in1", "in2", "in"], ["And"] = ["in1", "in2", "in"], ["Or"] = ["in1", "in2", "in"], ["Xor"] =
            ["in1", "in2", "in"],
        ["Add"] = ["in1", "in2", "in"], ["Sub"] = ["in1", "in2", "in"], ["Mul"] = ["in1", "in2", "in"], ["Div"] = ["in1", "in2", "in"],
        ["Mod"] = ["in1", "in2", "in"], ["Min"] = ["in1", "in2", "in"], ["Max"] = ["in1", "in2", "in"],
        ["Move"] = ["in"], ["Convert"] = ["in"], ["Conv"] = ["in"], ["Round"] = ["in"], ["Trunc"] = ["in"], ["Ceil"] = ["in"], ["Floor"] = ["in"],
        ["Neg"] = ["in"], ["Abs"] = ["in"], ["Sqr"] = ["in"], ["Sqrt"] = ["in"], ["Exp"] = ["in"], ["Ln"] = ["in"], ["Sin"] = ["in"], ["Cos"] = ["in"],
        ["Tan"] = ["in"], ["Asin"] = ["in"], ["Acos"] = ["in"], ["Atan"] = ["in"], ["Invert"] = ["in"],
        ["InRange"] = ["pre", "min", "in", "max"], ["OutRange"] = ["pre", "min", "in", "max"],
        ["Scale_X"] = ["min", "value", "max"], ["Norm_X"] = ["min", "value", "max"], ["Limit"] = ["mn", "in", "mx"],
        ["Calculate"] = ["in1", "in2", "in"], ["Calc"] = ["in1", "in2", "in"], ["Sel"] = ["g", "in0", "in1"],
        ["Mux"] = ["k", "in0", "in1", "in2", "in", "else"],
        ["Demux"] = ["k", "in"], ["Shl"] = ["in", "n"], ["Shr"] = ["in", "n"], ["Rol"] = ["in", "n"], ["Ror"] = ["in", "n"], ["Swap"] = ["in"],
        ["MoveBlockI"] = ["in", "count"], ["FillBlockI"] = ["in", "count"], ["BLKMOV"] = ["srcblk"], ["UBLKMOV"] = ["srcblk"],
        ["Chars_TO_Strg"] = ["pchars", "cnt"], ["RCV_PTP"] = ["en_r", "port"],
        ["TON"] = ["in", "pt", "r"], ["TOF"] = ["in", "pt", "r"], ["TP"] = ["in", "pt", "r"], ["TONR"] = ["in", "pt", "r"],
        ["CTU"] = ["cu", "cd", "r", "ld", "pv"], ["CTD"] = ["cu", "cd", "r", "ld", "pv"], ["CTUD"] = ["cu", "cd", "r", "ld", "pv"],
    };

    // Output, InOut and memory pins of the instructions, with those of block moves, bit fields and communication.
    private static readonly string[] Pins2 = ["operand", "bit", "out", "out1", "q", "Q", "QU", "QD", "ET", "CV", "OUT", "RET_VAL", "DEST", "DST", "DSTBLK",
        "RD_1", "RECORD", "DATA", "POS", "eno", "SRC", "IN", "in", "in1", "in2", "IN_OUT", "n", "value"];

    private static string[] InstructionNames()
    {
        string repository = ComponentLibraryFixture.Repository;
        var fixtures = Directory.EnumerateFiles(Path.Combine(repository, "tests"), "*.xml", SearchOption.AllDirectories)
            .Where(f => f.Contains("Fixtures", StringComparison.Ordinal) && !f.Contains("artifacts", StringComparison.Ordinal))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "<Part Name=\"([^\"]+)\"")).Select(m => m.Groups[1].Value);
        var decoder = Regex.Matches(File.ReadAllText(Path.Combine(repository, "third_party/simaticml-decoder/src/simaticml_decoder/instructions.py")),
            "^    \"(\\w+)\": ", RegexOptions.Multiline).Select(m => m.Groups[1].Value);
        string drawing = File.ReadAllText(Path.Combine(repository, "src/Core/Logic/ModelContextProtocol/Builders/PlcLadderDrawing.Network.cs"));
        int start = drawing.IndexOf("\"Move\", \"Add\"", StringComparison.Ordinal);
        Assert.True(start > 0);
        var boxes = Regex.Matches(drawing[start..drawing.IndexOf("};", start, StringComparison.Ordinal)], "\"(\\w+)\"").Select(m => m.Groups[1].Value);
        string[] more = ["SET_BF", "RESET_BF", "BLKMOV", "UBLKMOV", "MoveBlockI", "MOVE_BLK_VARIANT", "FillBlockI", "Swap", "Inc", "Dec", "Serialize",
            "Deserialize", "GET", "PUT", "RDREC", "WRREC", "TSEND_C", "TRCV_C", "MC_Power", "RD_SYS_T", "POKE", "InRange", "Jump", "Return", "UnknownBox"];
        var names = fixtures.Concat(decoder).Concat(boxes).Concat(more).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.True(names.Length > 80, string.Join(",", names));
        return names;
    }

    private static string Instruction(string name, string pin, string tag, bool operandFirst)
    {
        const string ident = "<IdentCon UId=\"21\" />";
        string self = $"<NameCon UId=\"22\" Name=\"{pin}\" />";
        return $"""
            <SW.Blocks.CompileUnit ID="9" CompositionName="CompileUnits"><AttributeList><NetworkSource>
              <FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5"><Parts>
                <Access Scope="GlobalVariable" UId="21"><Symbol><Component Name="{tag}" /></Symbol></Access><Part Name="{name}" UId="22" /></Parts>
                <Wires><Wire UId="24">{(operandFirst ? ident + self : self + ident)}</Wire></Wires></FlgNet>
              </NetworkSource><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
            """;
    }

    private bool Driven(LibraryIndex index)
    {
        var result = PlcPlantModelBuilder.Build(Exports, 10, "PLC_1", ["Station"], index);
        if (result["components"] is JsonArray) return true;
        Assert.Contains((string?)NotModelled(result)["reason"], new[] { "writtenByProgram", "mayBeWritten" });
        Assert.NotNull(NotModelled(result)["writtenBy"]!["block"]);
        return false;
    }

    [Fact]
    public void No_output_or_unknown_pin_of_any_instruction_lets_the_model_drive_its_operand()
    {
        var index = Demo;
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        var wrong = new List<string>();
        foreach (string name in InstructionNames())
            foreach (string pin in Pins2)
                foreach (bool operandFirst in new[] { true, false })
                {
                    Save("Writer.xml", Block("Writer", Instruction(name, pin, "B1", operandFirst)));
                    bool read = operandFirst && ReadPins.TryGetValue(name, out var pins) && pins.Contains(pin, StringComparer.OrdinalIgnoreCase);
                    if (Driven(index) && !read) wrong.Add(name + "." + pin);
                }
        Assert.Empty(wrong);
    }

    [Fact]
    public void Known_input_pins_leave_the_sensor_usable()
    {
        var index = Demo;
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        foreach (var (name, pins) in ReadPins)
            foreach (string pin in pins)
            {
                Save("Writer.xml", Block("Writer", Instruction(name, pin, "B1", operandFirst: true)));
                Assert.True(Driven(index), name + "." + pin);
            }
    }

    public static TheoryData<string, bool> SclInstructions => new()
    {
        { "#T(IN := \"I1\", PT := T#1s, Q => \"B1\");", false }, { "#T(IN := \"B1\", PT := T#1s);", true },
        { "\"Io\".T.TON(IN := \"I1\", PT := T#1s, Q => \"B1\");", false }, { "\"Io\".T.TON(IN := \"B1\", PT := T#1s);", true },
        { "#C(CU := \"I1\", PV := 3, QU => \"B1\");", false }, { "#E(CLK := \"B1\");", true },
        { "MOVE_BLK(IN := \"A\", COUNT := 1, OUT => \"B1\");", false }, { "MOVE_BLK(IN := \"B1\", COUNT := 1, OUT => \"A\");", true },
        { "MOVE_BLK_VARIANT(SRC := \"A\", COUNT := 1, SRC_INDEX := 0, DEST_INDEX := 0, DEST => \"B1\");", false },
        { "FILL_BLK(IN := 0, COUNT := 1, OUT => \"B1\");", false }, { "\"Err\" := BLKMOV(SRCBLK := \"A\", DSTBLK => \"B1\");", false },
        { "\"Err\" := Deserialize(SRC_ARRAY := \"A\", DEST_VARIABLE => \"B1\", POS := #p);", false },
        { "\"Err\" := Deserialize(SRC_ARRAY := \"A\", DEST_VARIABLE => #x, POS := \"B1\");", false },
        { "SCATTER(IN := \"A\", OUT => \"B1\");", false }, { "VariantPut(SRC := \"A\", DST := \"B1\");", false },
        { "\"GET_DB\"(REQ := \"A\", RD_1 := \"B1\");", false }, { "\"RDREC_DB\"(REQ := \"A\", RECORD := \"B1\");", false },
        { "\"B1\" := \"A\" OR \"I1\";", false }, { "\"X\" := \"B1\" AND (\"A\" OR \"B1\");", true }, { "IF (\"B1\") THEN \"X\" := 1; END_IF;", true },
        { "\"R\" := LIMIT(MN := 0, IN := \"B1\", MX := 9);", true }, { "\"R\" := BOOL_TO_INT(\"B1\");", true }, {
            "\"R\" := SEL(G := \"B1\", IN0 := 1, IN1 := 2);", true },
        { "CASE \"B1\" OF 1: \"X\" := 1; END_CASE;", true }, { "FOR \"B1\" := 1 TO 3 DO ; END_FOR;", false }, { "\"B1\" += 1;", false },
        { "\"Unknown\"(Value := \"B1\");", false }, { "\"Unknown\"(Value := \"B1\" OR \"A\");", true }, { "NEW_FUNCTION(\"B1\");", false },
        { "Strg_TO_Chars(Strg := \"A\", pChars := 0, Cnt => \"X\", Chars := \"B1\");", false },
        { "Chars_TO_Strg(Chars := \"B1\", pChars := 0, Cnt := 1, Strg => \"X\");", false },
        { "Chars_TO_Strg(Chars := \"A\", pChars := 0, Cnt := 1, Strg => \"B1\");", false },
        { "\"R\" := BLOCK_TO_VARIANT(\"B1\");", false }, { "\"R\" := INT_TO_REAL(OTHER := \"B1\");", false },
        { "\"R\" := DINT_TO_REAL(IN := \"B1\");", true }, { "\"R\" := WORD_TO_BCD16(\"B1\");", true },
        { "\"X\" := \"Arr\"[\"B1\"];", true },
    };

    [Theory, MemberData(nameof(SclInstructions))]
    public void Scl_accesses_are_reads_only_when_that_is_proven(string statement, bool read)
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        Save("Writer.scl", Station("VAR\n    T : TON_TIME;\n    C : CTUD_INT;\n    E : R_TRIG;\nEND_VAR\n", "    " + statement)
            .Replace("\"Station\"", "\"Writer\""));
        Assert.Equal(read, Driven(Demo));
    }

    [Theory]
    [InlineData("TON", "IN", ":=", true)] [InlineData("TON", "Q", "=&gt;", false)] [InlineData("", "PT", ":=", true)] [InlineData("", "DATA", ":=", false)]
    [InlineData("ABS", "IN", ":=", true)] [InlineData("MOVE_BLK_VARIANT", "SRC", ":=", false)] [InlineData("Deserialize", "POS", ":=", false)]
    public void Instructions_of_scl_in_xml_follow_the_same_rule(string name, string pin, string token, bool read)
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        Save("Writer.xml", Block("Writer", $"""
            <SW.Blocks.CompileUnit ID="4" CompositionName="CompileUnits"><AttributeList><NetworkSource>
              <StructuredText xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v3"><Access Scope="Call" UId="1">
                <Instruction{(name.Length == 0 ? "" : $" Name=\"{name}\"")}><Token Text="(" /><Parameter Name="{pin}"><Blank /><Token Text="{token}" /><Blank />
                  <Access Scope="GlobalVariable"><Symbol><Component Name="B1" /></Symbol></Access></Parameter><Token Text=")" /></Instruction></Access>
                <Token Text=";" /></StructuredText>
            </NetworkSource><ProgrammingLanguage>SCL</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
            """));
        Assert.Equal(read, Driven(Demo));
    }

    [Theory]
    [InlineData("Contact( \"B1\" )", true)] [InlineData("GT_Contact( in1 := \"B1\", in2 := 3 )", true)] [InlineData("A( in2 := \"B1\" )", true)]
    [InlineData("SCoil( \"B1\" )", false)] [InlineData("P_TRIG( \"B1\" )", false)] [InlineData("SET_BF( \"B1\", n := 4 )", false)]
    [InlineData("#T.TON( IN := \"B1\", PT := T#1s )", true)] [InlineData("#T.TON( PT := T#1s, Q => \"B1\" )", false)] [InlineData("SR( \"B1\" )", false)]
    public void Simatic_sd_networks_follow_the_same_rule(string element, bool read)
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        Save("Writer.s7dcl", "FUNCTION_BLOCK \"Writer\"\n    { S7_Language := \"LAD\" }\n    NETWORK\n        RUNG \"I1\"\n            " + element
            + "\n        END_RUNG\n    END_NETWORK\nEND_FUNCTION_BLOCK\n");
        Assert.Equal(read, Driven(Demo));
    }

    private static string Tags(params (string Name, string Type, string Address)[] tags) =>
        "<Document><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Tags</Name></AttributeList><ObjectList>" + string.Concat(tags.Select((t, i) =>
            $"<SW.Tags.PlcTag ID=\"{i + 1}\"><AttributeList><DataTypeName>{t.Type}</DataTypeName><LogicalAddress>{t.Address}</LogicalAddress>"
            + $"<Name>{t.Name}</Name></AttributeList></SW.Tags.PlcTag>")) + "</ObjectList></SW.Tags.PlcTagTable></Document>";

    [Theory]
    [InlineData("Bool", "%M10.3", "\"Other\" := TRUE;", "writtenByProgram")]
    [InlineData("Byte", "%MB10", "\"Other\" := 0;", "writtenByProgram")]
    [InlineData("Word", "%MW9", "\"Other\" := 0;", "writtenByProgram")]
    [InlineData("LReal", "%MD4", "\"Other\" := 0;", "writtenByProgram")]
    [InlineData("\"UDT_Panel\"", "%M8.0", "\"Other\".X := TRUE;", "mayBeWritten")]
    [InlineData("Bool", "%M10.2", "\"Other\" := TRUE;", null)]
    [InlineData("Word", "%MW11", "\"Other\" := 0;", null)]
    [InlineData("Bool", "%Q10.3", "\"Other\" := TRUE;", null)]
    [InlineData("Bool", "%M0.0", "%M10.3 := TRUE;", "writtenByProgram")]
    [InlineData("Bool", "%M0.0", "%MW10 := 0;", "writtenByProgram")]
    [InlineData("Bool", "%M0.0", "\"X\" := %M10.3;", null)]
    public void Two_names_for_one_address_are_one_tag(string type, string address, string statement, string? reason)
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        Save("Tags.xml", Tags(("B1", "Bool", "%M10.3"), ("K1", "Bool", "%Q0.0"), ("Other", type.Replace("\"", "&quot;", StringComparison.Ordinal), address)));
        Save("Writer.scl", Station("", "    " + statement).Replace("\"Station\"", "\"Writer\""));
        var result = Build();
        Assert.Equal(reason, (string?)result["notModelled"]!.AsArray().SingleOrDefault()?["reason"]);
        if (reason != null) Assert.NotNull(NotModelled(result)["writtenBy"]!["sameAddress"]);
        Assert.DoesNotContain("no I, Q or M address", result["writesNotSeen"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_models_on_one_address_are_refused_and_unknown_addresses_are_named()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1")) + Motor("DB_Motor2", Global("B2"), Global("K2"))));
        Assert.Contains("no I, Q or M address in an exported tag table, so a second tag at the same address is not found: B1, B2",
            Build()["writesNotSeen"]!.ToJsonString(), StringComparison.Ordinal);
        Save("Tags.xml", Tags(("B1", "Bool", "%I0.0"), ("B2", "Bool", "%E0.0")));
        Assert.Contains("the same address as B1", Assert.Throws<TiaMcp.Adapters.Contracts.AdapterPreconditionException>(() => Build()).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("POKE(area := 16#81, dbNumber := 0, byteOffset := 0, value := 1);", "POKE")]
    [InlineData("MOVE_BLK_VARIANT(SRC := #v, COUNT := 1, SRC_INDEX := 0, DEST_INDEX := 0, DEST => #w);", "MOVE_BLK_VARIANT")]
    [InlineData("#ref^ := TRUE;", "a reference")]
    public void Indirect_writes_are_named_in_the_result(string statement, string name)
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        Assert.DoesNotContain("does not name", Build()["writesNotSeen"]!.ToJsonString(), StringComparison.Ordinal);
        Save("Writer.scl", Station("", "    " + statement).Replace("\"Station\"", "\"Writer\""));
        Assert.Contains(Build()["writesNotSeen"]!.AsArray(), row => ((string)row!).StartsWith("Writer line 4: " + name, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("IF \"A\" THEN RETURN; END_IF;\n    ", "", true)] [InlineData("RETURN;\n    ", "", true)]
    [InlineData("FOR #i := 1 TO 3 DO\n    EXIT;\n    ", "\n    END_FOR;", true)] [InlineData("IF \"A\" THEN \"X\" := 1; END_IF;\n    ", "", false)]
    [InlineData("REGION \"Motor\" (left)\n    ", "\n    END_REGION", false)]
    public void Calls_behind_a_return_are_conditional_and_regions_are_no_calls(string before, string after, bool conditional)
    {
        Save("DB_Motor1.xml", Database("DB_Motor1", "FB_MotorDol"));
        Save("Station.scl", Station("", "    " + before + "\"DB_Motor1\"" + Pins + after));
        var result = Build();
        Assert.Equal(conditional, (bool?)Assert.Single(result["components"]!.AsArray())!["conditional"] == true);
        Assert.Empty(result["notChecked"]!.AsArray());
    }

    [Fact]
    public void A_call_that_the_reader_does_not_reach_is_reported_by_the_second_count()
    {
        Save("Station.scl", Station("", "    \"DB_Motor1\"" + Pins));
        var document = OfflineAnalysisLogic.ParseFile(Path.Combine(Exports, "Station.scl"));
        document.Networks.Clear();
        var analyzer = new PlcLibraryContractAnalyzer(Demo);
        analyzer.Collect(document.SourcePath, document, null);
        Assert.Contains("Station: 1 places look like a block call, 0 were read", analyzer.NotRun().Select(n => (string?)n));
    }
}
