using System.Text;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Generation.Tests;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.Runtime;
using TiaMcp.Logic.Testing;
using Xunit;

[Collection(BundleSelectionCollection.Name)]
public sealed class PlcPlantModelBuilderTests : IDisposable
{
    private const string Name = "BuildPlcPlantModel";
    private readonly string root = Directory.CreateTempSubdirectory("plant-model-").FullName;
    private string Exports => Directory.CreateDirectory(Path.Combine(root, "exports")).FullName;
    private string UserRoot => Path.Combine(root, "data", "standards");
    private StandardPackageStore Store => new(Path.GetDirectoryName(ComponentLibraryFixture.Basic)!, UserRoot);
    private LibraryIndex Demo => new() { Cards = LibraryInterfaceIndexer.Index(Store.DemoPackage()).Cards };
    public void Dispose() => Directory.Delete(root, true);

    private void Save(string name, string text) => File.WriteAllText(Path.Combine(Exports, name), text, new UTF8Encoding(false));

    private JsonObject Build(params string[] blocks) => PlcPlantModelBuilder.Build(Exports, 10, "PLC_1", blocks, Demo);

    private static JsonObject NotModelled(JsonObject result) => Assert.Single(result["notModelled"]!.AsArray())!.AsObject();

    // One operand of a graphical call: the Access element, or a wire end such as Powerrail.
    private static string Symbol(params string[] path) => "<Symbol>" + string.Concat(path.Select(p => $"<Component Name=\"{p}\" />")) + "</Symbol>";
    private static string Global(params string[] path) => $"<Access Scope=\"GlobalVariable\" UId=\"@\">{Symbol(path)}</Access>";
    private static string Local(string name) => $"<Access Scope=\"LocalVariable\" UId=\"@\">{Symbol(name)}</Access>";
    private static string At(string access, int uid) => access.Replace("\"@\"", $"\"{uid}\"", StringComparison.Ordinal);
    private const string True = "<Access Scope=\"LiteralConstant\" UId=\"@\"><Constant><ConstantType>Bool</ConstantType>"
        + "<ConstantValue>TRUE</ConstantValue></Constant></Access>";

    private static string Block(string name, string networks) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Document>
          <Engineering version="V21" />
          <SW.Blocks.FB ID="0">
            <AttributeList>
              <Interface><Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5"><Section Name="Input" /></Sections></Interface>
              <Name>{name}</Name>
              <Number>1</Number>
              <ProgrammingLanguage>FBD</ProgrammingLanguage>
            </AttributeList>
            <ObjectList>{networks}</ObjectList>
          </SW.Blocks.FB>
        </Document>
        """;

    // The wire and part layout of the V21 export FB_B2_Fbd.xml.
    private static string Call(string block, string instance, (string Pin, string Operand)[] inputs, (string Pin, string Operand)[] outputs,
        string extraParts = "", string extraWires = "", string scope = "GlobalVariable")
    {
        var parts = new StringBuilder();
        var wires = new StringBuilder();
        var parameters = new StringBuilder();
        int uid = 100;
        foreach (var (pins, section) in new[] { (inputs, "Input"), (outputs, "Output") })
            foreach (var (pin, operand) in pins)
            {
                parameters.Append($"<Parameter Name=\"{pin}\" Section=\"{section}\" Type=\"Bool\" />");
                string end = operand;
                if (operand.StartsWith("<Access", StringComparison.Ordinal))
                {
                    parts.Append(At(operand, ++uid));
                    end = $"<IdentCon UId=\"{uid}\" />";
                }
                if (end.Length == 0) continue;
                string self = $"<NameCon UId=\"23\" Name=\"{pin}\" />";
                wires.Append($"<Wire UId=\"{++uid}\">{(section == "Input" ? end + self : self + end)}</Wire>");
            }
        return $"""
            <SW.Blocks.CompileUnit ID="4" CompositionName="CompileUnits"><AttributeList><NetworkSource>
              <FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5"><Parts>{parts}{extraParts}
                <Call UId="23"><CallInfo Name="{block}" BlockType="FB"><Instance Scope="{scope}" UId="24"><Component Name="{instance}" /></Instance>
                  {parameters}</CallInfo></Call></Parts>
                <Wires><Wire UId="26"><OpenCon UId="25" /><NameCon UId="23" Name="en" /></Wire>{wires}{extraWires}</Wires></FlgNet>
              </NetworkSource><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
            """;
    }

    private static string Motor(string instance, string feedback, string run, string extraParts = "", string extraWires = "",
        string scope = "GlobalVariable") =>
        Call("FB_MotorDol", instance, [("Feedback", feedback)], [("Run", run)], extraParts, extraWires, scope);

    private static string Valve(string instance, string suffix) => Call("FB_Valve2Pos", instance,
        [("OpenFeedback", Global("BO" + suffix)), ("ClosedFeedback", Global("BC" + suffix))],
        [("OpenCommand", Global("YO" + suffix)), ("CloseCommand", Global("YC" + suffix))]);

    private static string Database(string name, string instanceOf = "")
    {
        string kind = instanceOf.Length == 0 ? "GlobalDB" : "InstanceDB";
        string type = instanceOf.Length == 0 ? "" : $"<InstanceOfName>{instanceOf}</InstanceOfName><InstanceOfType>FB</InstanceOfType>";
        return $"""
            <Document><SW.Blocks.{kind} ID="0"><AttributeList>{type}
              <Interface><Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5"><Section Name="Static" /></Sections></Interface>
              <Name>{name}</Name><ProgrammingLanguage>DB</ProgrammingLanguage></AttributeList></SW.Blocks.{kind}></Document>
            """;
    }

    private static string TagTable(string kind, string name) => "<Document><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Tags</Name></AttributeList>"
        + $"<ObjectList><SW.Tags.{kind} ID=\"1\"><AttributeList><Name>{name}</Name></AttributeList></SW.Tags.{kind}></ObjectList>"
        + "</SW.Tags.PlcTagTable></Document>";

    private static void AssertAccepted(JsonObject result)
    {
        var scenario = result["scenario"]!;
        _ = new PlcPlantModel.Definition(scenario["plantModel"]!.DeepClone());
        _ = PlcTestCaseDocument.Parse(new JsonObject { ["schemaVersion"] = 1, ["id"] = "station", ["title"] = "Station", ["kind"] = "plcsimScenario",
            ["scenario"] = scenario.DeepClone() }.ToJsonString());
    }

    private static void AssertJson(string expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual?.ToJsonString());

    [Fact]
    public void Graphical_call_uses_the_wired_tag_and_database_member()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("K1_Feedback"), Global("DB_Io", "K1"))));
        Save("DB_Io.xml", Database("DB_Io"));
        var result = Build();
        AssertAccepted(result);
        AssertJson("""{"id":"DB_Motor1","kind":"feedback","command":"DB_Io.K1","feedback":"K1_Feedback","onDelayMs":100,"offDelayMs":100}""",
            result["scenario"]!["plantModel"]!["components"]![0]);
        AssertJson("""[{"cycles":2},{"assert":{"DB_Io.K1":false,"K1_Feedback":false},"note":"Without a start command the motor is off."}]""",
            result["scenario"]!["steps"]);
        var row = result["components"]![0]!;
        Assert.Equal("Station", (string?)row["block"]);
        Assert.Equal(1, (int?)row["network"]);
        Assert.Equal("DB_Motor1", (string?)row["instance"]);
        Assert.Equal("lib:tiamcp.demo-components/FB_MotorDol", (string?)row["libraryBlock"]);
        Assert.Equal(100, (int?)row["fromCard"]!["onDelayMs"]);
        Assert.Equal("library cards", (string?)result["smoke"]!["source"]);
        Assert.Empty(result["notModelled"]!.AsArray());
        Assert.Equal(2, (int?)result["counts"]!["boundTags"]);
        Assert.Contains("safety function", result["limits"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Ladder_call_accepts_one_contact_at_the_power_rail_and_one_coil()
    {
        string parts = At(Global("B1"), 21) + At(Global("K1"), 22) + "<Part Name=\"Contact\" UId=\"30\" /><Part Name=\"Coil\" UId=\"31\" />";
        const string wires = "<Wire UId=\"40\"><Powerrail /><NameCon UId=\"30\" Name=\"in\" /></Wire>"
            + "<Wire UId=\"41\"><IdentCon UId=\"21\" /><NameCon UId=\"30\" Name=\"operand\" /></Wire>"
            + "<Wire UId=\"42\"><IdentCon UId=\"22\" /><NameCon UId=\"31\" Name=\"operand\" /></Wire>";
        const string contact = "<NameCon UId=\"30\" Name=\"out\" />", coil = "<NameCon UId=\"31\" Name=\"in\" />";
        JsonObject Station(string changedParts, string changedWires)
        {
            Save("Station.xml", Block("Station", Motor("DB_Motor1", contact, coil, changedParts, changedWires)));
            return Build();
        }
        AssertJson("""{"Run":"K1","Feedback":"B1"}""", Station(parts, wires)["components"]![0]!["operands"]);

        // A normally closed contact, a negated coil and two contacts in series.
        const string negated = "><Negated Name=\"operand\" /></Part>";
        Assert.Equal("negated", (string?)NotModelled(Station(parts.Replace("UId=\"30\" />", "UId=\"30\"" + negated), wires))["reason"]);
        Assert.Equal("negated", (string?)NotModelled(Station(parts.Replace("UId=\"31\" />", "UId=\"31\"" + negated), wires))["reason"]);
        Assert.Equal("severalContacts", (string?)NotModelled(Station(parts + "<Part Name=\"Contact\" UId=\"32\" />",
            wires.Replace("<Powerrail />", "<NameCon UId=\"32\" Name=\"out\" />", StringComparison.Ordinal)))["reason"]);
    }

    [Fact]
    public void Scl_text_call_uses_the_operands()
    {
        Save("Station.scl", """
            FUNCTION_BLOCK "Station"
            VERSION : 0.1
            BEGIN
                "DB_Valve1"(Permit := "Auto" AND "Ready", OpenFeedback := "DB_Io".Valves[1].IsOpen, ClosedFeedback := "B_Closed",
                    OpenCommand => "Y_Open", CloseCommand => "DB_Io"."Close 1");
            END_FUNCTION_BLOCK
            """);
        Save("DB_Valve1.xml", Database("DB_Valve1", "FB_Valve2Pos"));
        Save("DB_Io.xml", Database("DB_Io"));
        var result = Build();
        AssertAccepted(result);
        var valve = result["scenario"]!["plantModel"]!["components"]![0]!;
        Assert.Equal(("Y_Open", "DB_Io.Close 1", "DB_Io.Valves[1].IsOpen", "B_Closed"), ((string?)valve["extend"], (string?)valve["retract"],
            (string?)valve["extendedSensor"], (string?)valve["retractedSensor"]));
        Assert.Equal(4, (int?)result["components"]![0]!["line"]);

        foreach (var (operand, reason) in new[] { ("NOT \"B1\"", "negated"), ("\"B1\" AND \"B2\"", "expression"), ("TRUE", "constant"),
            ("#b1", "localVariable"),
            ("\"DB_Io\".Valves[#i]", "variableIndex"), ("\"DB_Io\".Valves[3-1]", "variableIndex"), ("%I0.0", "absoluteAddress"),
                ("\"DB_Io\".Word.%X3", "expression"), ("F(\"B1\")", "expression") })
        {
            Save("Station.scl", "FUNCTION_BLOCK \"Station\"\nVERSION : 0.1\nBEGIN\n    \"DB_Valve1\"(OpenFeedback := " + operand
                + ", ClosedFeedback := \"B_Closed\", OpenCommand => \"Y_Open\", CloseCommand => \"Y_Close\");\nEND_FUNCTION_BLOCK\n");
            Assert.Equal(reason, (string?)NotModelled(Build())["reason"]);
        }
    }

    [Fact]
    public void Scl_xml_call_uses_the_operands()
    {
        static string Parameter(string name, string token, string value) => $"<Parameter Name=\"{name}\" UId=\"1\"><Blank UId=\"2\" /><Token Text=\"{token}\" "
            + $"UId=\"3\" /><Blank UId=\"4\" />{At(value, 5)}</Parameter>";
        JsonObject Station(string feedback)
        {
            Save("Station.xml", Block("Station", $"""
                <SW.Blocks.CompileUnit ID="4" CompositionName="CompileUnits"><AttributeList><NetworkSource>
                  <StructuredText xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v3"><Access Scope="Call" UId="100">
                    <CallInfo UId="101" BlockType="FB" Name="FB_MotorDol"><Instance Scope="GlobalVariable" UId="102"><Component Name="DB_Motor1" UId="103" />
                    </Instance><Token Text="(" UId="104" />{Parameter("Feedback", ":=", feedback)}{Parameter("Run", "=&gt;", Global("K1"))}
                    <Token Text=")" UId="121" /></CallInfo></Access></StructuredText>
                  </NetworkSource><ProgrammingLanguage>SCL</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
                """));
            return Build();
        }
        Save("DB_Io.xml", Database("DB_Io"));
        AssertJson("""{"Run":"K1","Feedback":"B1"}""", Station(Global("B1"))["components"]![0]!["operands"]);
        Assert.Equal("negated", (string?)NotModelled(Station("<Token Text=\"NOT\" UId=\"6\" /><Blank UId=\"7\" />" + Global("B1")))["reason"]);
        Assert.Equal("expression", (string?)NotModelled(Station(Global("B1") + "<Blank UId=\"6\" /><Token Text=\"AND\" UId=\"7\" /><Blank UId=\"8\" />"
            + Global("B2")))["reason"]);
        const string index = "<Access Scope=\"LiteralConstant\" UId=\"9\"><Constant><ConstantType>DInt</ConstantType><ConstantValue>3</ConstantValue>"
            + "</Constant></Access>";
        string array = Global("DB_Io", "In").Replace("<Component Name=\"In\" />", $"<Component Name=\"In\" AccessModifier=\"Array\">{index}</Component>");
        Assert.Equal("DB_Io.In[3]", (string?)Station(array)["components"]![0]!["operands"]!["Feedback"]);
        Assert.Equal("variableIndex", (string?)NotModelled(Station(array.Replace(index, Local("i"), StringComparison.Ordinal)))["reason"]);
        Assert.Equal("expression", (string?)NotModelled(Station(Global("DB_Io", "Word").Replace("\"Word\"", "\"Word\" SliceAccessModifier=\"x3\"")))["reason"]);
    }

    public static TheoryData<string, string, string> Reasons => new()
    {
        { "", Global("K1"), "notWired" },
        { "<OpenCon UId=\"90\" />", Global("K1"), "notWired" },
        { True, Global("K1"), "constant" },
        { "<Powerrail />", Global("K1"), "constant" },
        { Local("b1"), Global("K1"), "localVariable" },
        { "<NameCon UId=\"77\" Name=\"out\" />", Global("K1"), "expression" },
        { "<Access Scope=\"Address\" UId=\"@\"><Address Area=\"Input\" Type=\"Bool\" BitOffset=\"3\" /></Access>", Global("K1"), "absoluteAddress" },
        { Global("DB_Missing", "B1"), Global("K1"), "missingExport" },
        { Global("DB_Other", "Feedback"), Global("K1"), "instanceDbMember" },
        { Global("DB_Motor1", "Feedback"), Global("K1"), "instanceDbMember" },
        { Global("USER_TRUE"), Global("K1"), "constant" },
        { Global("B.1"), Global("K1"), "specialName" },
        { Global("B1"), "<IdentCon UId=\"91\" /><IdentCon UId=\"92\" />", "severalOperands" },
    };

    [Theory, MemberData(nameof(Reasons))]
    public void A_pin_without_one_usable_symbol_is_listed_with_its_reason(string feedback, string run, string reason)
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", feedback, run)));
        Save("DB_Other.xml", Database("DB_Other", "FB_Elsewhere"));
        Save("Tags.xml", TagTable("PlcUserConstant", "USER_TRUE"));
        var result = Build();
        var row = NotModelled(result);
        Assert.Equal(reason, (string?)row["reason"]);
        Assert.Equal(reason == "severalOperands" ? "Run" : "Feedback", (string?)row["pin"]);
        Assert.False(string.IsNullOrEmpty((string?)result["reasons"]![reason]));
        Assert.Null(result["scenario"]);
        Assert.Equal(0, (int?)result["counts"]!["components"]);
    }

    [Fact]
    public void A_negated_pin_is_listed()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))
            .Replace("</CallInfo></Call>", "</CallInfo><Negated Name=\"Feedback\" /></Call>", StringComparison.Ordinal)));
        Assert.Equal("negated", (string?)NotModelled(Build())["reason"]);
    }

    private static string Station(string declarations, string body) => "FUNCTION_BLOCK \"Station\"\nVERSION : 0.1\n" + declarations + "BEGIN\n" + body
        + "\nEND_FUNCTION_BLOCK\n";

    private const string Pins = "(Feedback := \"B1\", Run => \"K1\");";

    [Theory]
    [InlineData("#Motors[1]", "Motors[1]", "")]
    [InlineData("#Motors[#i]", "Motors[*]", "variableInstance")]
    [InlineData("#S.M", "S.M", "")]
    [InlineData("#Lost.M", "Lost.M", "unresolvedInstance")]
    [InlineData("\"Io\".M", "Io.M", "")]
    [InlineData("\"Io\".Gone", "Io.Gone", "unresolvedInstance")]
    [InlineData("\"Absent\".M", "Absent.M", "missingExport")]
    [InlineData("\"Motor7\"", "Motor7", "unknownCallee")]
    [InlineData("#Motors[2]{ S7_Note := \"x\" }", "Motors[2]", "")]
    public void Every_form_of_a_text_call_is_modelled_or_named(string call, string instance, string reason)
    {
        Save("Station.scl", Station("VAR\n    Motors : Array[1..3] of \"FB_MotorDol\";\n    S : Struct\n        M : \"FB_MotorDol\";\n    END_STRUCT;\n"
            + "    i : Int;\nEND_VAR\n", "    " + call + Pins));
        Save("Io.xml", Database("Io").Replace("<Section Name=\"Static\" />",
            "<Section Name=\"Static\"><Member Name=\"M\" Datatype=\"&quot;FB_MotorDol&quot;\" /></Section>", StringComparison.Ordinal));
        var result = Build();
        Assert.True(reason.Length != 0 || result["components"] != null, result.ToJsonString());
        var row = reason.Length == 0 ? Assert.Single(result["components"]!.AsArray())!.AsObject() : NotModelled(result);
        Assert.Equal((instance, reason), ((string?)row["instance"], (string?)row["reason"] ?? ""));
        Assert.DoesNotContain("look like", result["notChecked"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Keywords_instructions_and_system_instances_are_no_calls()
    {
        Save("Station.scl", Station("VAR\n    T : TON_TIME;\nEND_VAR\n", "    IF (\"A\" AND (\"B\" OR \"C\")) THEN\n        #T(IN := \"A\", PT := T#1s);\n"
            + "        \"Io\".T.TON(IN := \"A\", PT := T#1s); // \"Comment\"(x)\n    END_IF;\n    \"X\" := ABS(\"Y\") > MAX(IN1 := 1, IN2 := 2);"));
        var result = Build();
        Assert.Empty(result["notModelled"]!.AsArray());
        Assert.DoesNotContain("look like", result["notChecked"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_call_the_reader_does_not_reach_is_reported_by_the_second_count()
    {
        // The title of a region is no code for the reader; the simpler count takes it for a call and says so.
        Save("Station.scl", Station("", "    REGION \"DB_Motor1\"(old)\n    \"X\" := TRUE;\n    END_REGION"));
        Assert.Contains("1 places look like a block call, 0 were read", Build()["notChecked"]!.ToJsonString(), StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Writers => new()
    {
        { "call", Motor("DB_Other1", Global("B2"), Global("B1")) },
        { "coil", """
            <SW.Blocks.CompileUnit ID="9" CompositionName="CompileUnits"><AttributeList><NetworkSource>
              <FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5"><Parts>
                <Access Scope="GlobalVariable" UId="21"><Symbol><Component Name="B1" /></Symbol></Access><Part Name="SCoil" UId="22" /></Parts>
                <Wires><Wire UId="23"><Powerrail /><NameCon UId="22" Name="in" /></Wire>
                  <Wire UId="24"><IdentCon UId="21" /><NameCon UId="22" Name="operand" /></Wire></Wires></FlgNet>
              </NetworkSource><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
            """ },
        { "scl", "\"B1\" := \"I1\";" },
        { "scl", "IF \"I1\" THEN \"B1\" := TRUE; END_IF;" },
        { "scl", "\"FC_Copy\"(IN := \"I1\", OUT => \"B1\");" },
        { "scl", "\"FC_Swap\"(Value := \"B1\");" },
        { "s7dcl", "RUNG \"I1\"\n            Coil( \"B1\" )\n        END_RUNG" },
    };

    [Theory, MemberData(nameof(Writers))]
    public void A_sensor_that_the_program_writes_is_not_driven(string form, string writer)
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        Assert.Single(Build()["components"]!.AsArray());
        Save("FC_Swap.scl", "FUNCTION \"FC_Swap\" : Void\nVERSION : 0.1\nVAR_IN_OUT\n    Value : Bool;\nEND_VAR\nBEGIN\n    ;\nEND_FUNCTION\n");
        if (form is "call" or "coil") Save("Writer.xml", Block("Writer", writer));
        else if (form == "scl") Save("Writer.scl", Station("", "    " + writer).Replace("\"Station\"", "\"Writer\""));
        else
            Save("Writer.s7dcl", "FUNCTION_BLOCK \"Writer\"\n    { S7_Language := \"LAD\" }\n    NETWORK\n        " + writer
                + "\n    END_NETWORK\nEND_FUNCTION_BLOCK\n");
        var result = Build();
        var row = result["notModelled"]!.AsArray().Single(r => (string?)r!["instance"] == "DB_Motor1")!;
        Assert.Equal(("writtenByProgram", "Feedback", "B1"), ((string?)row["reason"], (string?)row["pin"], (string?)row["operand"]));
        Assert.Equal("Writer", (string?)row["writtenBy"]!["block"]);
        Assert.DoesNotContain(result["components"]?.AsArray() ?? [], c => (string?)c!["instance"] == "DB_Motor1");
    }

    [Fact]
    public void Outputs_of_the_modelled_calls_are_never_driven()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("Q1"), Global("Q1")) + Motor("DB_Motor2", Global("Q1"), Global("Q2"))));
        var result = Build();
        Assert.Null(result["scenario"]);
        Assert.Equal(["writtenByProgram", "writtenByProgram"], result["notModelled"]!.AsArray().Select(r => (string?)r!["reason"]));
    }

    [Fact]
    public void Array_elements_are_compared_by_their_index_and_unseen_writes_are_named()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("DB_Io", "Ready"), Global("K1"))));
        Save("DB_Io.xml", Database("DB_Io"));
        Save("Writer.scl", Station("", "    \"DB_Io\".In[2] := TRUE;\n    \"FC_Elsewhere\"(Value := \"B7\");\n    %Q0.0 := TRUE;")
                .Replace("\"Station\"", "\"Writer\""));
        Save("Motor.scl", Station("", "    \"DB_Motor3\"(Feedback := \"DB_Io\".In[1], Run => \"K3\");").Replace("\"Station\"", "\"Motor\""));
        Save("DB_Motor3.xml", Database("DB_Motor3", "FB_MotorDol"));
        var result = Build();
        Assert.Equal(2, result["components"]!.AsArray().Count);
        string unseen = result["writesNotSeen"]!.ToJsonString();
        Assert.Contains("FC_Elsewhere", unseen, StringComparison.Ordinal);
        Assert.Contains("absolute address", unseen, StringComparison.Ordinal);
        Assert.Contains("Writes elsewhere cannot be seen", result["limits"]!.ToJsonString(), StringComparison.Ordinal);

        Save("Writer.scl", Station("", "    \"DB_Io\".In[#i] := TRUE;").Replace("\"Station\"", "\"Writer\""));
        Assert.Equal("DB_Motor3", (string?)NotModelled(Build())["instance"]);
        Save("Writer.scl", Station("", "    \"DB_Io\" := \"DB_Old\";").Replace("\"Station\"", "\"Writer\""));
        Assert.Equal(2, Build()["notModelled"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("K9", "", "Permit", "program writes itself")]
    [InlineData("B1", "", "Permit", "a model drives")]
    [InlineData("P1", "P1", "Permit", "the steps check")]
    [InlineData("P1", "", null, "")]
    public void Steps_do_not_write_tags_that_others_set_or_that_they_check(string permit, string overload, string? pin, string reason)
    {
        var index = Demo;
        index.Cards.Single(c => c.Name == "FB_MotorDol").Json["simulation"]!["smoke"] = JsonNode.Parse(overload.Length == 0
            ? """[{"write":{"Permit":true}},{"cycles":2},{"assert":{"Run":false}}]""" : """[{"write":{"Permit":true}},{"assert":{"Overload":true}}]""");
        var inputs = new List<(string, string)> { ("Feedback", Global("B1")), ("Permit", Global(permit)) };
        if (overload.Length != 0) inputs.Add(("Overload", Global(overload)));
        Save("Station.xml", Block("Station", Call("FB_MotorDol", "DB_Motor1", inputs.ToArray(), [("Run", Global("K1"))])));
        Save("Writer.scl", Station("", "    \"K9\" := TRUE;").Replace("\"Station\"", "\"Writer\""));
        var smoke = PlcPlantModelBuilder.Build(Exports, 10, "PLC_1", null, index)["smoke"]!;
        Assert.Equal(pin == null ? "library cards" : "none", (string?)smoke["source"]);
        Assert.Equal(pin, (string?)smoke["without"]!.AsArray().SingleOrDefault()?["pin"]);
        Assert.Contains(reason, (string?)smoke["without"]!.AsArray().SingleOrDefault()?["reason"] ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void Array_instances_of_an_xml_export_keep_their_index()
    {
        static string Indexed(string call, string index) => call.Replace("<Component Name=\"Motors\" />", "<Component Name=\"Motors\" AccessModifier=\"Array\">"
            + index + "</Component>", StringComparison.Ordinal);
        static string Literal(int value) => "<Access Scope=\"LiteralConstant\"><Constant><ConstantType>DInt</ConstantType><ConstantValue>" + value
            + "</ConstantValue></Constant></Access>";
        string First(int number) => Motor("Motors", Global("B" + number), Global("K" + number), scope: "LocalVariable");
        Save("Station.xml", Block("Station", Indexed(First(1), Literal(1)) + Indexed(First(2), Literal(2))));
        Assert.Equal(["Motors[1]", "Motors[2]"], Build()["components"]!.AsArray().Select(c => (string?)c!["instance"]));
        Save("Station.xml", Block("Station", Indexed(First(1), "<Access Scope=\"LocalVariable\"><Symbol><Component Name=\"i\" /></Symbol></Access>")));
        Assert.Equal("variableInstance", (string?)NotModelled(Build())["reason"]);
    }

    [Fact]
    public void Ambiguous_graphical_text_and_conditional_calls_are_named()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        var demo = Demo.Cards;
        var second = new LibraryCard { PackageId = "other", Version = "1.0.0", Name = "FB_MotorDol", Reference = "lib:other/FB_MotorDol",
            Json = demo.Single(c => c.Name == "FB_MotorDol").Json };
        var ambiguous = NotModelled(PlcPlantModelBuilder.Build(Exports, 10, "PLC_1", null, new LibraryIndex { Cards = [.. demo, second] }));
        Assert.Equal(("ambiguousLibraryBlock", "FB_MotorDol"), ((string?)ambiguous["reason"], (string?)ambiguous["calledBlock"]));

        // A wired EN: modelled with a note, without the steps of the card.
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))
            .Replace("<OpenCon UId=\"25\" />", "<NameCon UId=\"70\" Name=\"out\" />", StringComparison.Ordinal)));
        var result = Build();
        Assert.True((bool?)Assert.Single(result["components"]!.AsArray())!["conditional"]);
        Assert.Contains("conditional", (string?)Assert.Single(result["smoke"]!["without"]!.AsArray())!["reason"]);
        File.Delete(Path.Combine(Exports, "Station.xml"));
        Save("DB_Motor1.xml", Database("DB_Motor1", "FB_MotorDol"));
        Save("Station.scl", Station("", "    IF \"On\" THEN\n        \"DB_Motor1\"" + Pins + "\n    END_IF;"));
        Assert.True((bool?)Assert.Single(Build()["components"]!.AsArray())!["conditional"]);
        File.Delete(Path.Combine(Exports, "Station.scl"));

        Save("Station.s7dcl",
                "FUNCTION_BLOCK \"Station\"\n    VAR\n        Motor : _.FB_MotorDol;\n    END_VAR\n\n    { S7_Language := \"FBD\" }\n    NETWORK\n"
            + "        RUNG\n            #Motor(\n                Feedback := \"B1\",\n                Run => \"K1\"\n            )\n        END_RUNG\n"
            + "    END_NETWORK\nEND_FUNCTION_BLOCK\n");
        var graphical = NotModelled(Build());
        Assert.Equal(("sdGraphicalCall", "Motor"), ((string?)graphical["reason"], (string?)graphical["instance"]));
    }

    [Fact]
    public void Structured_tags_need_their_tag_table()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("Panel", "B1"), Global("K1"))));
        Assert.Equal("missingExport", (string?)NotModelled(Build())["reason"]);
        Save("Tags.xml", TagTable("PlcTag", "Panel"));
        Assert.Equal("Panel.B1", (string?)Build()["components"]![0]!["operands"]!["Feedback"]);
    }

    [Fact]
    public void Repeated_instances_missing_instances_and_cards_without_a_template_are_listed()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        Save("Other.xml", Block("Other", Motor("DB_Motor1", Global("B2"), Global("K2"))));
        Assert.Equal(new[] { "instanceCalledSeveralTimes", "instanceCalledSeveralTimes" },
            Build()["notModelled"]!.AsArray().Select(r => (string?)r!["reason"]));
        // The filter does not hide the second call.
        Assert.Equal("instanceCalledSeveralTimes", (string?)NotModelled(Build("Station"))["reason"]);

        File.Delete(Path.Combine(Exports, "Other.xml"));
        Save("Station.xml", Block("Station", Call("FB_DigitalSensor", "DB_Sensor1", [], [])));
        Assert.Equal("noTemplate", (string?)NotModelled(Build())["reason"]);
        File.Delete(Path.Combine(Exports, "Station.xml"));
        Save("Station.scl", "FUNCTION_BLOCK \"Station\"\nVERSION : 0.1\nBEGIN\n    \"DB_Motor9\"(Feedback := \"B1\", Run => \"K1\");\nEND_FUNCTION_BLOCK\n");
        var row = NotModelled(Build());
        Assert.Equal(("missingExport", "DB_Motor9"), ((string?)row["reason"], (string?)row["instance"]));
    }

    [Fact]
    public void Multi_instances_with_global_operands_get_the_caller_in_their_id()
    {
        Save("Station.xml", Block("Station", Motor("Motor", Global("B1"), Global("K1"), scope: "LocalVariable")));
        Save("Other.xml", Block("Other", Motor("Motor", Global("B2"), Global("K2"), scope: "LocalVariable")));
        Assert.Equal(new[] { "Other.Motor", "Station.Motor" },
            Build()["components"]!.AsArray().Select(c => (string?)c!["component"]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_block_exported_in_two_formats_is_read_once()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        Save("Station.scl", "FUNCTION_BLOCK \"Station\"\nVERSION : 0.1\nBEGIN\n    \"DB_Motor1\"(Feedback := \"B9\", Run => \"K9\");\nEND_FUNCTION_BLOCK\n");
        var result = Build();
        Assert.Equal("B1", (string?)result["components"]![0]!["operands"]!["Feedback"]);
        Assert.Contains("already read from Station.xml", (string?)Assert.Single(result["notRead"]!.AsArray())!["reason"]);
    }

    [Fact]
    public void Two_models_for_one_tag_are_refused_with_both_names()
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1")) + Motor("DB_Motor2", Global("b1"), Global("K2"))));
        var refusal = Assert.Throws<AdapterPreconditionException>(() => Build());
        Assert.Equal("duplicate-model-target", refusal.Condition);
        Assert.Contains("DB_Motor1", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("DB_Motor2", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Too_many_components_or_tags_are_refused_with_the_counts_per_block()
    {
        static string Motors(string prefix, int count) => string.Concat(Enumerable.Range(1, count)
            .Select(i => Motor($"DB_{prefix}{i}", Global($"B_{prefix}{i}"), Global($"K_{prefix}{i}"))));
        Save("Left.xml", Block("Left", Motors("L", 20)));
        Save("Right.xml", Block("Right", Motors("R", 13)));
        var refusal = Assert.Throws<AdapterPreconditionException>(() => Build());
        Assert.Equal(("plant-model-too-large", "blocks"), (refusal.Condition, refusal.ParamName));
        Assert.Contains("Left (20 components, 40 tags), Right (13 components, 26 tags)", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(13, Build("Right")["components"]!.AsArray().Count);
        Assert.Equal("blocks", Assert.Throws<AdapterPreconditionException>(() => Build("Middle")).ParamName);

        // 17 valves stay below 32 components but bind 68 tags.
        File.Delete(Path.Combine(Exports, "Right.xml"));
        Save("Left.xml", Block("Left", string.Concat(Enumerable.Range(1, 17).Select(i => Valve("DB_V" + i, "_" + i)))));
        Assert.Contains("17 components and 68 tags", Assert.Throws<AdapterPreconditionException>(() => Build()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_usable_steps_the_scenario_asserts_nothing_and_says_so()
    {
        var index = Demo;
        var template = index.Cards.Single(c => c.Name == "FB_MotorDol").Json["simulation"]!.AsObject();
        template.Remove("smoke");
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        var result = PlcPlantModelBuilder.Build(Exports, 10, "PLC_1", null, index);
        AssertAccepted(result);
        Assert.Equal("""[{"cycles":1}]""", result["scenario"]!["steps"]!.ToJsonString());
        Assert.Equal("none", (string?)result["smoke"]!["source"]);

        // A smoke pin that is not wired to a symbol drops the steps of that call only.
        template["smoke"] = JsonNode.Parse("""[{"write":{"Permit":true}},{"assert":{"Run":true}}]""");
        result = PlcPlantModelBuilder.Build(Exports, 10, "PLC_1", null, index);
        Assert.Equal("none", (string?)result["smoke"]!["source"]);
        Assert.Equal("Permit", (string?)Assert.Single(result["smoke"]!["without"]!.AsArray())!["pin"]);
    }

    [Fact]
    public void Demo_valve_reports_open_after_the_travel_time_of_its_card()
    {
        Save("Station.xml", Block("Station", Valve("DB_V1", "")));
        var model = new PlcPlantModel.Definition(Build()["scenario"]!["plantModel"]!.DeepClone()).Create();
        var tags = new Dictionary<string, (string Type, object? Value)> {
            ["YO"] = ("Bool", false), ["YC"] = ("Bool", true), ["BO"] = ("Bool", true), ["BC"] = ("Bool", false) };
        string Step() => string.Join(",", model.Advance(tags).Select(write => write.Key + "=" + write.Value));
        Assert.Equal("BO=False,BC=True", Step());
        (tags["YO"], tags["YC"]) = (("Bool", true), ("Bool", false));
        Assert.Equal("BC=False", Step());
        for (int cycle = 2; cycle < 100; cycle++) Assert.Equal("", Step());
        Assert.Equal("BO=True", Step());
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Served_tool_reads_the_enabled_library_and_refuses_without_one(string release)
    {
        Save("Station.xml", Block("Station", Motor("DB_Motor1", Global("B1"), Global("K1"))));
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            string data = Path.Combine(root, "data");
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(data, data, data, data);
            using var host = new DiscoveryFixture(release);
            var arguments = new { directory = Exports, cycleMs = 10, instance = "PLC_1" };
            var refused = await host.Call(Name, arguments);
            Assert.True((string?)refused["error"]?["details"]?["condition"] == "component-library-required", refused.ToJsonString());
            Assert.Equal("not-started", (string?)refused["meta"]?["execution"]);

            const string id = StandardPackageStore.DemoPackageId, version = StandardPackageStore.DemoPackageVersion;
            Store.InstallDemoComponents(false, (string)Store.InstallDemoComponents(true, "")["planHash"]!);
            var enable = Store.Manage("enable", id, version, "", "", "", "", true, "");
            Store.Manage("enable", id, version, "", "", "", "", false, (string)enable["planHash"]!);
            var reply = await host.Call(Name, arguments);
            Assert.True((bool?)reply["ok"], reply.ToJsonString());
            AssertAccepted(reply["data"]!.AsObject());
            var unknown = await host.Call(Name, new { directory = Exports, cycleMs = 10, instance = "PLC_1", blocks = new[] { "Unknown" } });
            Assert.Equal(("INVALID_ARGUMENT", "/blocks"), ((string?)unknown["error"]?["code"], (string?)unknown["error"]?["details"]?["parameter"]));
        }
        finally { DataLocations.OverrideForTests.Value = previous; }
    }
}
