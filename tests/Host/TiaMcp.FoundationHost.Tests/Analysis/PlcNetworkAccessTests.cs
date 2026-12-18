using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

public sealed partial class PlcNetworkAccessTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("network-access-").FullName;
    public void Dispose() => Directory.Delete(directory, true);

    private string Stage(string source)
    {
        string path = Path.Combine(directory, Path.GetFileName(source));
        File.Copy(Path.Combine(Root, source), path);
        return path;
    }

    private const string Rungs = Fixtures + "LadRung/21/";
    private string IndexedReturnUnit(string language)
    {
        string flgNet = File.ReadAllText(Path.Combine(Root, Fixtures + "NetworkAccess/real-format-indexed-return.xml"));
        WriteNetwork("Indexed", language, flgNet);
        return Path.Combine(directory, "Indexed.xml");
    }

    [Theory]
    [InlineData("LAD")]
    [InlineData("FBD")]
    public void Real_format_variable_indexes_are_reads_in_wired_operands(string language)
    {
        var unit = XDocument.Load(IndexedReturnUnit(language)).Descendants("SW.Blocks.CompileUnit").Single();
        var accesses = PlcNetworkAccess.Read(unit);
        foreach (string index in new[] { "#i", "Column" })
        {
            var access = Assert.Single(accesses, a => a.Operand == index);
            Assert.Equal("read", access.Kind);
            Assert.Null(access.WriteKind);
            Assert.Equal(language, access.Language);
        }
        var result = Query("accesses", "\"Column\"");
        Assert.Equal(1, (int?)result["readCount"]);
        Assert.Empty(result["coverage"]!["notRead"]!.AsArray());
        var writeOnly = Query("writeOnly");
        Assert.Equal(0, (int?)writeOnly["excludedForUnknownAccess"]);
        Assert.DoesNotContain(writeOnly["rows"]!.AsArray(), r => (string?)r!["symbol"] == "\"Column\"");
    }

    [Fact]
    public void Real_format_FC_return_pin_writes_its_actual()
    {
        IndexedReturnUnit("LAD");
        var site = Assert.Single(Query("accesses", "\"DB\".\"Values\"")["rows"]!.AsArray())!;
        Assert.Equal("Write", (string?)site["accessKind"]);
        Assert.Equal("callOutput", (string?)site["writeKind"]);
    }

    [Theory]
    [InlineData("GlobalVariable")]
    [InlineData("Address")]
    public void Classified_absolute_address_reports_the_missing_symbol(string scope)
    {
        WriteNetwork("Addressed", "LAD", $$"""
            <FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5"><Parts>
              <Access Scope="{{scope}}" UId="21"><Address Area="Output" Type="Bool" BitOffset="3"/></Access>
              <Part Name="Coil" UId="22"/></Parts><Wires>
              <Wire UId="23"><Powerrail/><NameCon UId="22" Name="in"/></Wire>
              <Wire UId="24"><IdentCon UId="21"/><NameCon UId="22" Name="operand"/></Wire>
            </Wires></FlgNet>
            """);
        var unit = XDocument.Load(Path.Combine(directory, "Addressed.xml")).Descendants("SW.Blocks.CompileUnit").Single();
        Assert.Equal("write", Assert.Single(PlcNetworkAccess.Read(unit)).Kind);
        var result = Query("blocks");
        Assert.Empty(result["rows"]![0]!["referenceSites"]!.AsArray());
        var gap = Assert.Single(result["coverage"]!["notRead"]!.AsArray())!;
        Assert.Equal("Addressed.xml", (string?)gap["file"]);
        Assert.Equal(1, (int?)gap["network"]);
        Assert.Equal("Absolute address has no symbol", (string?)gap["reason"]);
    }

    [Fact]
    public void Existing_reference_rows_keep_their_original_field_prefix()
    {
        static void Prefix(JsonNode? row, params string[] fields) =>
            Assert.Equal(fields, row!.AsObject().Select(p => p.Key).Take(fields.Length));

        Stage(Rungs + "call-fc.xml");
        Prefix(Assert.Single(Query("blocks")["unresolvedCalls"]!.AsArray()), "caller", "name", "networkIndex", "reason");
        var path = Stage(Rungs + "coil.xml");
        var callee = XDocument.Load(path);
        callee.Descendants("SW.Blocks.FC").Single().Element("AttributeList")!.Element("Name")!.Value = "FC_User";
        callee.Save(path);
        var blocks = Query("blocks")["rows"]!.AsArray();
        var caller = blocks.Single(r => (string?)r!["id"] == "call-fc.xml")!;
        var called = blocks.Single(r => (string?)r!["id"] == "coil.xml")!;
        Prefix(caller["referenceSites"]![0], "symbol", "networkIndex", "scope", "accessKind");
        Prefix(Assert.Single(caller["callees"]!.AsArray()), "callee", "networkIndex");
        Prefix(Assert.Single(called["callers"]!.AsArray()), "caller", "networkIndex");
        Prefix(Query("callers", "FC_User")["rows"]![0], "caller", "callee", "networkIndex");
        Prefix(Query("callees", "FC_Rung")["rows"]![0], "caller", "callee", "networkIndex");
        Prefix(Query("references", "\"Q\"")["rows"]![0], "block", "symbol", "networkIndex", "scope", "accessKind", "note");
    }

    private JsonObject Query(string action, string target = "", int limit = 100) =>
        PlcOfflineReferences.Analyze(directory, action, target, 10, 0, limit);

    private void WriteNetwork(string name, string language, string source)
    {
        File.WriteAllText(Path.Combine(directory, name + ".xml"), $$"""
            <Document><Engineering version="V21"/><SW.Blocks.FB ID="0">
              <AttributeList><Name>{{name}}</Name><ProgrammingLanguage>{{language}}</ProgrammingLanguage></AttributeList><ObjectList>
                <SW.Blocks.CompileUnit ID="1" CompositionName="CompileUnits"><AttributeList>
                  <NetworkSource>{{source}}</NetworkSource><ProgrammingLanguage>{{language}}</ProgrammingLanguage>
                </AttributeList></SW.Blocks.CompileUnit>
              </ObjectList></SW.Blocks.FB></Document>
            """);
    }

    [Fact]
    public void Real_format_SCL_classifies_assignment_targets_per_occurrence()
    {
        string path = Stage(Templates + "plc/blocks/MCPVerify_FC_SCL_E2E.xml");
        var unit = XDocument.Load(path).Descendants("SW.Blocks.CompileUnit").First();
        var accesses = PlcNetworkAccess.Read(unit);
        Assert.Contains(accesses, a => a.Operand == "#OutBool" && a.Scope == "LocalVariable"
            && a.Kind == "write" && a.WriteKind == "stAssign" && a.Language == "SCL");
        Assert.Contains(accesses, a => a.Operand == "#Enable" && a.Kind == "read" && a.WriteKind == null);
    }

    [Theory]
    [InlineData("381")] // FOR body
    [InlineData("427")] // WHILE body
    [InlineData("288")] // CASE label
    public void Compound_statement_body_writes_the_global_at_the_assignment(string bodyTarget)
    {
        string path = Stage(Templates + "plc/blocks/MCPVerify_FC_SCL_E2E.xml");
        var document = XDocument.Load(path);
        // Give the selected body target and a separate read in the template the same global operand.
        foreach (string id in new[] { bodyTarget, "487" })
        {
            var operand = document.Descendants().Single(e => e.Name.LocalName == "Access" && (string?)e.Attribute("UId") == id);
            operand.SetAttributeValue("Scope", "GlobalVariable");
            operand.Descendants().Single(e => e.Name.LocalName == "Component").SetAttributeValue("Name", "Buf");
        }
        document.Save(path);
        StageWordTag("Buf");
        var result = Query("accesses", "\"Buf\"");
        Assert.Equal(1, (int?)result["readCount"]);
        Assert.Equal(1, (int?)result["writeCount"]);
        Assert.Single(result["rows"]!.AsArray(), r => (string?)r!["accessKind"] == "Write" && (string?)r["writeKind"] == "stAssign");
        Assert.DoesNotContain(Query("readOnlyUnwritten")["rows"]!.AsArray(), r => (string?)r!["symbol"] == "\"Buf\"");
        var counter = document.Descendants("SW.Blocks.CompileUnit").SelectMany(unit => PlcNetworkAccess.Read(unit))
            .Single(a => (string?)a.Source.Attribute("UId") == "362" && a.Operand == "#i");
        Assert.Equal("write", counter.Kind);
        Assert.Equal("stAssign", counter.WriteKind);
    }

    [Fact]
    public void IF_with_a_named_call_argument_and_ELSIF_classify_each_branch_assignment()
    {
        WriteNetwork("Branches", "SCL", """
            <StructuredText xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4">
              <Token Text="IF"/><Access Scope="Call"><CallInfo BlockType="FC">
                <Instance Scope="GlobalVariable"><Component Name="IsReady"/></Instance><Token Text="("/>
                <Parameter Name="Value"><Token Text=":="/>
                  <Access Scope="GlobalVariable"><Symbol><Component Name="Sensor"/></Symbol></Access>
                </Parameter><Token Text=")"/></CallInfo></Access><Token Text="THEN"/>
              <Access Scope="GlobalVariable"><Symbol><Component Name="X"/></Symbol></Access><Token Text=":="/>
              <Access Scope="LiteralConstant"><Constant><ConstantValue>1</ConstantValue></Constant></Access><Token Text=";"/>
              <Token Text="ELSIF"/><Access Scope="GlobalVariable"><Symbol><Component Name="c"/></Symbol></Access><Token Text="THEN"/>
              <Access Scope="GlobalVariable"><Symbol><Component Name="Y"/></Symbol></Access><Token Text=":="/>
              <Access Scope="LiteralConstant"><Constant><ConstantValue>2</ConstantValue></Constant></Access><Token Text=";"/>
              <Token Text="END_IF"/><Token Text=";"/>
            </StructuredText>
            """);
        var unit = XDocument.Load(Path.Combine(directory, "Branches.xml")).Descendants("SW.Blocks.CompileUnit").Single();
        var globals = PlcNetworkAccess.Read(unit).Where(a => a.Scope == "GlobalVariable");
        Assert.Equal(new (string, string, string?)[] {
            ("Sensor", "unknown", null), ("X", "write", "stAssign"), ("c", "read", null), ("Y", "write", "stAssign")
        }, globals.Select(a => (a.Operand, a.Kind, a.WriteKind)));
    }

    private void StageWordTag(string name)
    {
        string path = Stage(Fixtures + "ReferenceAudit/tags-v21.xml");
        var table = XDocument.Load(path);
        table.Descendants("Name").Single(n => n.Value == "Count").Value = name;
        table.Save(path);
    }

    [Fact]
    public void Mixed_case_tag_and_DB_member_sites_use_their_definition_spelling()
    {
        StageWordTag("MyCounter");
        File.WriteAllText(Path.Combine(directory, "MyDB.s7dcl"), "DATA_BLOCK MyDB\nVAR\nMyField : Word;\nEND_VAR\nEND_DATA_BLOCK");
        void WriteReader(string assignments) => File.WriteAllText(Path.Combine(directory, "Reader.s7dcl"), $$"""
            FUNCTION_BLOCK Reader
            VAR_TEMP
                value : Word;
            END_VAR
            { S7_Language := "SCL" }
            NETWORK
                #value := "mycounter" + "MYCOUNTER";
                #value := "mydb".myfield;
                {{assignments}}
            END_NETWORK
            END_FUNCTION_BLOCK
            """);
        WriteReader("");
        const string tag = "\"MyCounter\"", member = "\"MyDB\".\"MyField\"";
        var readOnly = Query("readOnlyUnwritten")["rows"]!.AsArray();
        Assert.Equal(2, (int?)Assert.Single(readOnly, r => (string?)r!["symbol"] == tag)!["readSites"]);
        Assert.Equal("Reader.s7dcl", (string?)Assert.Single(readOnly, r => (string?)r!["symbol"] == member)!["file"]);
        WriteReader("\"mycounter\" := #value;\n\"mydb\".myfield := #value;");
        StageRungs("Ladder", ("mydb/myfield", "mycounter"), ("mycounter", "mydb/myfield"));
        foreach (string symbol in new[] { tag, member })
        {
            var accesses = Query("accesses", symbol);
            Assert.Equal(symbol == tag ? 3 : 2, (int?)accesses["readCount"]);
            Assert.Equal(2, (int?)accesses["writeCount"]);
            Assert.Equal(new[] { "LAD", "SCL" }, accesses["rows"]!.AsArray()
                .Where(r => (string?)r!["accessKind"] == "Write").Select(r => (string?)r!["language"]).Order());
            Assert.All(accesses["rows"]!.AsArray(), r => Assert.Equal(symbol, (string?)r!["symbol"]));
        }
        Assert.Empty(Query("readOnlyUnwritten")["rows"]!.AsArray());
        Assert.DoesNotContain(Query("unusedDefinitions")["rows"]!.AsArray(), r => (string?)r!["symbol"] is tag or member or "\"MyDB\"");
        Assert.Empty(Query("unresolved")["rows"]!.AsArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SCL_CallInfo_uses_the_named_or_instance_callee_interface(bool named)
    {
        StageWordTag("SharedState");
        string selector = named ? "Name=\"fb_x\"" : "";
        WriteNetwork("Caller", "SCL", $$"""
            <StructuredText xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4">
              <Access Scope="Call"><CallInfo {{selector}} BlockType="FB">
                <Instance Scope="GlobalVariable"><Component Name="instance_x"/></Instance>
                <Token Text="("/><Parameter Name="io"><Blank/><Token Text=":="/><Blank/>
                  <Access Scope="GlobalVariable"><Symbol><Component Name="SharedState"/></Symbol></Access>
                </Parameter><Token Text=","/><Parameter Name="element"><Token Text=":="/>
                  <Access Scope="GlobalVariable"><Symbol><Component Name="Values">
                    <Token Text="["/><Access Scope="GlobalVariable"><Symbol><Component Name="Index"/></Symbol></Access><Token Text="]"/>
                  </Component></Symbol></Access>
                </Parameter><Token Text=","/><Parameter Name="input"><Token Text=":="/>
                  <Access Scope="GlobalVariable"><Symbol><Component Name="InputValue"/></Symbol></Access>
                </Parameter><Token Text=")"/>
              </CallInfo></Access><Token Text=";"/>
            </StructuredText>
            """);
        File.WriteAllText(Path.Combine(directory, "Instance.xml"), """
            <Document><SW.Blocks.InstanceDB ID="0"><AttributeList><Name>Instance_X</Name><InstanceOfName>FB_X</InstanceOfName>
            </AttributeList></SW.Blocks.InstanceDB></Document>
            """);
        var missing = Query("accesses", "\"SharedState\"");
        var missingActual = Assert.Single(missing["rows"]!.AsArray())!;
        Assert.Equal("Unknown", (string?)missingActual["accessKind"]);
        Assert.Null(missingActual["writeKind"]);
        Assert.Contains("Not in supplied exports", (string?)Assert.Single(missing["unresolvedCalls"]!.AsArray())!["reason"]);
        File.WriteAllText(Path.Combine(directory, "FB_X.xml"), """
            <Document><SW.Blocks.FB ID="0"><AttributeList><Name>FB_X</Name><Interface>
              <Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5">
                <Section Name="Input"><Member Name="Input" Datatype="Word"/></Section>
                <Section Name="InOut"><Member Name="IO" Datatype="Word"/><Member Name="Element" Datatype="Word"/></Section>
              </Sections></Interface></AttributeList></SW.Blocks.FB></Document>
            """);
        var result = Query("accesses", "\"SharedState\"");
        var actual = Assert.Single(result["rows"]!.AsArray())!;
        Assert.Equal("ReadWrite", (string?)actual["accessKind"]);
        Assert.Equal("callInOut", (string?)actual["writeKind"]);
        Assert.Equal(1, (int?)result["readCount"]);
        Assert.Equal(1, (int?)result["writeCount"]);
        Assert.Empty(Query("readOnlyUnwritten")["rows"]!.AsArray());
        foreach (string name in new[] { "Index", "InputValue" })
        {
            var read = Assert.Single(Query("accesses", "\"" + name + "\"")["rows"]!.AsArray())!;
            Assert.Equal("Read", (string?)read["accessKind"]);
            Assert.Null(read["writeKind"]);
        }
        Assert.Equal("callInOut", (string?)Assert.Single(Query("accesses", "\"Values\"")["rows"]!.AsArray())!["writeKind"]);
        File.Copy(Path.Combine(directory, "FB_X.xml"), Path.Combine(directory, "OtherScope.xml"));
        var ambiguous = Query("accesses", "\"SharedState\"");
        Assert.Equal("Unknown", (string?)Assert.Single(ambiguous["rows"]!.AsArray())!["accessKind"]);
        Assert.Contains("Ambiguous", (string?)Assert.Single(ambiguous["unresolvedCalls"]!.AsArray())!["reason"]);
    }

    [Fact]
    public void Real_format_SCL_call_output_writes_the_actual_and_reads_its_index()
    {
        // Nested CallInfo/Parameter layout from the V21 export in SymbolQuotingReadbackTests.
        var unit = XElement.Parse("""
            <SW.Blocks.CompileUnit><AttributeList><ProgrammingLanguage>SCL</ProgrammingLanguage><NetworkSource>
              <StructuredText xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4">
                <Access Scope="Call"><CallInfo BlockType="FC"><Instance Scope="GlobalVariable"><Component Name="DeviceStatus"/></Instance>
                  <Token Text="("/><Parameter Name="DeviceStatus"><Blank/><Token Text="=&gt;"/><Blank/>
                    <Access Scope="GlobalVariable"><Symbol><Component Name="HMI"/><Token Text="."/><Component Name="DeviceStatus">
                      <Token Text="["/><Access Scope="LocalVariable"><Symbol><Component Name="i"/></Symbol></Access><Token Text="]"/>
                    </Component></Symbol></Access>
                  </Parameter><Token Text=")"/></CallInfo></Access><Token Text=";"/>
              </StructuredText></NetworkSource></AttributeList></SW.Blocks.CompileUnit>
            """);
        var accesses = PlcNetworkAccess.Read(unit);
        Assert.Contains(accesses, a => a.Operand == "HMI.DeviceStatus" && a.Kind == "write" && a.WriteKind == "callOutput");
        Assert.Contains(accesses, a => a.Operand == "#i" && a.Kind == "read");
    }

    [Theory]
    [InlineData("coil", "Q", "Write", "assign")]
    [InlineData("set", "Q", "Write", "set")]
    [InlineData("reset", "Q", "Write", "reset")]
    [InlineData("call-fb", "CommandValue", "Read", null)]
    [InlineData("call-fb", "ResultValue", "Write", "callOutput")]
    [InlineData("call-fb", "StateValue", "ReadWrite", "callInOut")]
    [InlineData("move", "Destination", "Write", "partOutput")]
    public void Real_format_LAD_classifies_the_wired_operand(string fixture, string operand, string kind, string? writeKind)
    {
        Stage(Rungs + fixture + ".xml");
        var result = Query("accesses", "\"" + operand + "\"");
        var site = Assert.Single(result["rows"]!.AsArray())!;
        Assert.Equal(kind, (string?)site["accessKind"]);
        Assert.Equal(writeKind, (string?)site["writeKind"]);
        Assert.Equal(fixture + ".xml", (string?)site["block"]);
        Assert.Equal("FC_Rung", (string?)site["blockName"]);
        Assert.Equal("LAD", (string?)site["language"]);
        Assert.Equal(1, (int?)site["network"]);
        Assert.Equal(0, (int?)site["networkIndex"]);
        Assert.Equal(kind is "Read" or "ReadWrite" ? 1 : 0, (int?)result["readCount"]);
        Assert.Equal(kind is "Write" or "ReadWrite" ? 1 : 0, (int?)result["writeCount"]);
        Assert.Equal(0, (int?)result["unknownCount"]);
    }

    [Fact]
    public void Real_format_access_paths_match_whole_components_and_counts_precede_paging()
    {
        Stage(Rungs + "indexed-local.xml");
        var result = Query("accesses", "\"DB\"");
        Assert.Equal("\"DB\".\"Values\".\"Value\"", (string?)Assert.Single(result["rows"]!.AsArray())!["symbol"]);
        Assert.Empty(Query("accesses", "\"D\"")["rows"]!.AsArray());
        Assert.Empty(Query("accesses", "\"DB.Values\"")["rows"]!.AsArray());
        Stage(Rungs + "coil.xml");
        Stage(Rungs + "set.xml");
        var page = Query("accesses", "\"Q\"", limit: 1);
        Assert.Single(page["rows"]!.AsArray());
        Assert.Equal(2, (int?)page["writeCount"]);
        Assert.True((bool)page["hasMore"]!);
    }

    [Fact]
    public void Real_format_write_only_requires_known_writes_and_no_reads()
    {
        Stage(Rungs + "call-fb.xml");
        Stage(Rungs + "coil.xml");
        // Same disconnected global Access layout as Published_SimaticML_networks_keep_namespaces_network_indices_and_quoted_symbols.
        WriteNetwork("unwired", "LAD", """
            <FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5"><Parts>
              <Access Scope="GlobalVariable" UId="22"><Symbol><Component Name="Q"/></Symbol></Access>
            </Parts><Wires/></FlgNet>
            """);
        var accesses = Query("accesses", "\"Q\"");
        Assert.Equal(1, (int?)accesses["unknownCount"]);
        Assert.Contains(accesses["coverage"]!["notRead"]!.AsArray(), n => (string?)n!["file"] == "unwired.xml" && (int?)n["network"] == 1);
        var result = Query("writeOnly", "ignored");
        Assert.Equal(1, (int?)result["excludedForUnknownAccess"]);
        var only = Assert.Single(result["rows"]!.AsArray())!;
        Assert.Equal("\"ResultValue\"", (string?)only["symbol"]);
        Assert.Equal("No read site in supplied exports; not proof of unused data", (string?)only["classification"]);
        var writer = Assert.Single(only["writeSites"]!.AsArray())!;
        Assert.Equal("call-fb.xml", (string?)writer["block"]);
        Assert.Equal(1, (int?)writer["network"]);
    }

    [Fact]
    public void Real_format_unresolved_reports_calls_without_tag_tables_then_checks_symbols()
    {
        Stage(Rungs + "call-fb.xml");
        var result = Query("unresolved", "ignored");
        Assert.Equal("notRead", (string?)result["symbolCheck"]);
        Assert.Contains("No tag table export in the directory", result.ToJsonString());
        var call = Assert.Single(result["rows"]!.AsArray())!;
        Assert.Equal("call", (string?)call["kind"]);
        Assert.Equal("FB_User", (string?)call["name"]);
        Stage(TagTable);
        var withTags = Query("unresolved");
        Assert.Contains(withTags["rows"]!.AsArray(), n => (string?)n!["symbol"] == "\"CommandValue\"" && (string?)n["kind"] == "symbol");
        Assert.All(withTags["rows"]!.AsArray(), n => {
            Assert.Equal("call-fb.xml", (string?)n!["block"]);
            Assert.Equal("FC_Rung", (string?)n["blockName"]);
            Assert.Equal(0, (int?)n["networkIndex"]);
            Assert.Equal(1, (int?)n["network"]);
        });
    }

    [Fact]
    public void Real_format_tag_table_only_has_no_code_sites_and_retains_block_target_errors()
    {
        Stage(TagTable);
        foreach (string action in new[] { "summary", "blocks", "references", "accesses", "writeOnly", "unresolved" })
        {
            var result = Query(action, "\"StartPB\"");
            Assert.Empty(result["rows"]!.AsArray());
            Assert.Empty(result["failures"]!.AsArray());
            Assert.True((bool)result["inputParsedCompletely"]!);
            var coverage = result["coverage"]!;
            Assert.Equal(1, (int?)coverage["tagTables"]);
            Assert.Equal(0, (int?)coverage["indexedBlocks"]);
            Assert.Contains(coverage["notRead"]!.AsArray(), n => (string?)n!["file"] == "" && (string?)n["reason"] == "No block exports in the directory");
        }
        foreach (string action in new[] { "callers", "callees", "callPaths" })
            Assert.Contains("Target not found", Assert.Throws<ArgumentException>(() => Query(action, "Missing")).Message);
        Assert.Contains("No OB roots", Assert.Throws<TiaMcp.Adapters.Contracts.AdapterPreconditionException>(() => Query("unreachable")).Message);
    }

    [Theory]
    [InlineData("STL")]
    [InlineData("GRAPH")]
    public void Unsupported_real_format_network_and_text_sources_are_reported(string language)
    {
        // NetworkSource structures from the vendored SimaticML reading guide.
        WriteNetwork("unsupported", language, language == "STL" ? """
            <StatementList xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/STL/v3">
              <StlStatement UId="21"><StlToken Text="A"/>
                <Access Scope="LocalVariable" UId="22"><Symbol><Component Name="Start"/></Symbol></Access>
              </StlStatement>
            </StatementList>
            """ : """
            <Graph xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/Graph/v1"><PreOperations/><Sequence/><PostOperations/></Graph>
            """);
        File.WriteAllText(Path.Combine(directory, "Source.scl"), "FUNCTION FC1 : Void");
        var result = Query("summary");
        Assert.False((bool)result["inputParsedCompletely"]!);
        var coverage = result["coverage"]!;
        Assert.Equal(0, (int?)coverage["classifiedNetworks"]);
        Assert.Contains(coverage["notRead"]!.AsArray(), n => (string?)n!["file"] == "unsupported.xml" && (int?)n["network"] == 1
            && ((string)n["reason"]!).Contains(language, StringComparison.Ordinal));
        Assert.Contains(coverage["notRead"]!.AsArray(), n => (string?)n!["file"] == "Source.scl" && (string?)n["reason"] == "Text SCL/S7DCL is not indexed");
    }
}
