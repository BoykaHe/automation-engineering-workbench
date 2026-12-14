using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Generation.Tests;
using TiaMcp.Logic.Generation;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

public sealed class LibraryBlockComparisonTests : IDisposable
{
    internal const string Valve = "lib:example.components/FB_Valve2Pos";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "library-compare", Guid.NewGuid().ToString("N"));
    private StandardPackageStore Store => new(Path.GetDirectoryName(ComponentLibraryFixture.Basic)!, Path.Combine(root, "standards"));

    public LibraryBlockComparisonTests() => ComponentLibraryFixture.Install(Store.UserRoot);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "LibraryCompare", name);
    private static string SimaticMl(string release, string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticMl", release, name);

    private JsonObject Compare(string reference, string path, string profile = "plc-core", int offset = 0, int limit = 100)
    {
        LibraryBlockComparison.ValidateArguments(reference, profile, offset, limit);
        return LibraryBlockComparison.Compare(LibraryBlockComparison.Resolve(Store, reference), path, "filePath", profile, offset, limit);
    }

    private static IEnumerable<JsonObject> Items(JsonObject result, string id) =>
        result["optimizations"]!.AsArray().Select(o => o!.AsObject()).Where(o => (string?)o["id"] == id);

    private string Write(string name, string text)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Valve_copy_against_library_valve_reports_pin_gaps()
    {
        var result = Compare(Valve, Fixture("FB_ValveCopy.scl"));
        var gaps = result["interfaceGaps"]!;
        Assert.True((bool?)gaps["compared"]);
        Assert.Equal(
            "[{\"kind\":\"typeDiffers\",\"pin\":\"CycleMs\",\"librarySection\":\"in\",\"blockSection\":\"in\",\"libraryType\":\"DInt\",\"blockType\":\"Int\"},"
            + "{\"kind\":\"missing\",\"pin\":\"TravelTimeoutMs\",\"librarySection\":\"in\",\"libraryType\":\"DInt\"},"
            + "{\"kind\":\"directionDiffers\",\"pin\":\"CloseCommand\",\"librarySection\":\"out\",\"blockSection\":\"inOut\","
            + "\"libraryType\":\"Bool\",\"blockType\":\"Bool\"},"
            + "{\"kind\":\"missing\",\"pin\":\"Hmi\",\"librarySection\":\"static\",\"libraryType\":\"UDT_Valve2PosHmi\"},"
            + "{\"kind\":\"extra\",\"pin\":\"Mode\",\"blockSection\":\"in\",\"blockType\":\"Int\"}]",
            gaps["gaps"]!.ToJsonString());
        Assert.Equal("{\"missing\":2,\"extra\":1,\"typeDiffers\":1,\"directionDiffers\":1,\"defaultDiffers\":0,\"returnDiffers\":0}",
            gaps["counts"]!.ToJsonString());
        Assert.False((bool?)gaps["truncated"]);
        Assert.True((bool?)result["blockTypeMatches"]);
        Assert.Equal("1.0.0", (string?)result["library"]!["version"]);
        Assert.Equal("sclSource", (string?)result["library"]!["implementation"]);
        Assert.Empty(Items(result, "compare-reuse"));
        Assert.Single(Items(result, "compare-pin-type"));
        Assert.Single(Items(result, "compare-pin-missing"));
        Assert.Single(Items(result, "compare-static-missing"));
        Assert.Equal("Pin CloseCommand is out in the library block and inOut here.", (string?)Items(result, "compare-pin-direction").Single()["message"]);
        Assert.Contains("(Mode)", (string?)Items(result, "compare-pin-extra").Single()["message"]);
    }

    [Fact]
    public void Valve_copy_metrics_and_state_machines()
    {
        var result = Compare(Valve, Fixture("FB_ValveCopy.scl"));
        var metrics = result["metrics"]!;
        int block = (int)metrics["block"]!["maxNesting"]!, library = (int)metrics["library"]!["maxNesting"]!;
        Assert.True(block > library, metrics.ToJsonString());
        Assert.Equal(block - library, (int)metrics["delta"]!["maxNesting"]!);
        Assert.Single(Items(result, "compare-nesting"));

        var machines = result["stateMachines"]!;
        var machine = Assert.Single(machines["block"]!.AsArray())!;
        // The analyzer reports the selector without its # prefix.
        Assert.Equal("statStep", (string?)machine["variable"]);
        Assert.Equal("[\"3\"]", machine["deadSteps"]!.ToJsonString());
        Assert.Equal("[\"2\"]", machine["deadEnds"]!.ToJsonString());
        Assert.Equal("[9]", machine["undefinedTargets"]!.ToJsonString());
        var finding = Assert.Single(machines["findings"]!.AsArray(), f => (string?)f!["severity"] == "warning")!;
        Assert.Equal("state-machine-deadend", (string?)finding["rule"]);
        Assert.Contains("undefined state 9", (string?)finding["message"]);
        Assert.Null(finding["file"]);
        Assert.Single(Items(result, "compare-dead-step"));
        var deadEnd = Assert.Single(Items(result, "compare-dead-end"));
        Assert.DoesNotContain("9", (string?)deadEnd["message"]);
        Assert.Equal("[\"DA009\"]", Items(result, "compare-dead-step").Single()["guidelineRules"]!.ToJsonString());
        Assert.Single(Items(result, "compare-undefined-target"));
        // FB_Valve2Pos has an SCL network but no CASE selector: no machine and no notRun row.
        Assert.Empty(machines["library"]!.AsArray());
        Assert.DoesNotContain(result["notRun"]!.AsArray(), r => ((string?)r!["part"])!.StartsWith("stateMachines", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("#step + 10")]
    [InlineData("#next")]
    public void Computed_step_targets_do_not_report_dead_steps(string target)
    {
        string body = "CASE #step OF\n  0:  IF #start THEN #step := " + target + "; END_IF;\n  10: IF #done THEN #step := #step + 10; END_IF;\n"
            + "  20: #step := 0;\nEND_CASE;";
        var result = Compare(Valve, Write("FB_Computed.scl", ComputedBlock(body)), "");
        var machine = Assert.Single(result["stateMachines"]!["block"]!.AsArray())!;
        Assert.Equal("[]", machine["deadSteps"]!.ToJsonString());
        Assert.Equal(2, (int)machine["unresolvedTransitions"]!);
        Assert.Empty(Items(result, "compare-dead-step"));
        var unknown = Assert.Single(Items(result, "compare-dead-step-unknown"));
        Assert.Equal("info", (string?)unknown["severity"]);
        Assert.Equal("DA", (string?)unknown["domain"]);
        Assert.Contains("2 transition(s) of step have a computed target", (string?)unknown["message"]);
    }

    [Fact]
    public void Literal_and_computed_targets_mixed_report_no_dead_steps()
    {
        string body = "CASE #step OF\n  0:  #step := 10;\n  10: IF #done THEN #step := #next; END_IF;\n  20: #step := 0;\nEND_CASE;";
        var result = Compare(Valve, Write("FB_Mixed.scl", ComputedBlock(body)), "");
        var machine = Assert.Single(result["stateMachines"]!["block"]!.AsArray())!;
        Assert.Equal("[]", machine["deadSteps"]!.ToJsonString());
        Assert.Equal(1, (int)machine["unresolvedTransitions"]!);
        Assert.Empty(Items(result, "compare-dead-step"));
        Assert.Single(Items(result, "compare-dead-step-unknown"));
    }

    private static string ComputedBlock(string body) => "FUNCTION_BLOCK \"FB_Valve2Pos\"\nVERSION : 0.1\nVAR_INPUT\n    start : Bool;\n    done : Bool;\n"
        + "    next : Int;\nEND_VAR\nVAR\n    step : Int;\nEND_VAR\nBEGIN\n" + body + "\nEND_FUNCTION_BLOCK\n";

    [Fact]
    public void Guideline_hints_join_the_improvement_points()
    {
        var result = Compare(Valve, Fixture("FB_ValveCopy.scl"));
        Assert.Equal("[\"plc-core\"]", result["guideline"]!["profiles"]!.ToJsonString());
        Assert.Equal("warning", (string?)Items(result, "guide-optimized-access").Single()["severity"]);
        Assert.Equal("%M10.0", (string?)Items(result, "guide-absolute-address").Single()["symbol"]);
        Assert.Single(Items(result, "guide-async-handshake"));
        foreach (var item in result["optimizations"]!.AsArray().Where(o => ((string)o!["id"]!).StartsWith("guide-", StringComparison.Ordinal)))
        {
            Assert.Equal("guideline", (string?)item!["basis"]);
            Assert.Equal("81318674", (string?)item["siosEntryId"]);
            Assert.NotEmpty(item["guidelineRules"]!.AsArray());
            Assert.Null(item["file"]);
        }
        Assert.Equal("[\"RU006\"]", Items(result, "guide-absolute-address").Single()["guidelineRules"]!.ToJsonString());

        var plain = Compare(Valve, Fixture("FB_ValveCopy.scl"), "");
        Assert.False(plain.ContainsKey("guideline"));
        Assert.DoesNotContain(plain["optimizations"]!.AsArray(), o => ((string)o!["id"]!).StartsWith("guide-", StringComparison.Ordinal));
        foreach (var value in new[] { result, plain })
            foreach (var key in new[] { "optimizations", "totalOptimizations", "guideline" }) value.Remove(key);
        Assert.Equal(result.ToJsonString(), plain.ToJsonString());
    }

    [Fact]
    public void Identical_simaticml_block_matches_the_library_card()
    {
        var result = Compare("lib:example.components/MCP_RC_FB", SimaticMl("17", "MCP_RC_FB.xml"));
        Assert.Empty(result["interfaceGaps"]!["gaps"]!.AsArray());
        Assert.True((bool?)result["interfaceGaps"]!["compared"]);
        Assert.True((bool?)result["diff"]!["identicalAfterNormalization"]);
        Assert.False((bool?)result["diff"]!["formatMismatch"]);
        Assert.Single(Items(result, "compare-reuse"));
        Assert.NotNull(result["metrics"]!["library"]);
        Assert.NotNull(result["metrics"]!["block"]);
        Assert.Equal("plcDocument", (string?)result["library"]!["implementation"]);
        Assert.Equal("SimaticML", (string?)result["library"]!["format"]);
    }

    [Fact]
    public void Global_library_card_compares_declared_card_only()
    {
        var result = Compare("lib:example.components/FC_External", Fixture("FB_ValveCopy.scl"));
        Assert.Null(result["diff"]);
        Assert.Null(result["metrics"]!["library"]);
        Assert.Null(result["metrics"]!["delta"]);
        Assert.NotNull(result["metrics"]!["block"]);
        Assert.False((bool?)result["interfaceGaps"]!["compared"]);
        Assert.Equal(new[] { "interfaceGaps", "metrics.library", "stateMachines.library", "diff" },
            result["notRun"]!.AsArray().Select(r => (string?)r!["part"]));
        Assert.Contains("globalLibrary", (string?)result["notRun"]![1]!["reason"]);
        Assert.False((bool?)result["blockTypeMatches"]);
        Assert.Equal("The library block is an FC; this block is an FB. Callers of the library block expect its block type.",
            (string?)Items(result, "compare-block-type").Single()["message"]);
        Assert.Single(result["stateMachines"]!["block"]!.AsArray());
        Assert.Null(result["library"]!["format"]);
    }

    [Fact]
    public void Card_reference_with_internal_spaces_is_accepted_verbatim_for_comparison()
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "exports")).FullName;
        string file = Path.Combine(source, "FC_Copy.scl");
        File.WriteAllText(file, "FUNCTION \"FC Copy Value\" : Void\nVERSION : 0.1\nVAR_INPUT\n    Value : Int;\n" +
            "END_VAR\nVAR_OUTPUT\n    Result : Int;\nEND_VAR\nBEGIN\n    #Result := #Value;\nEND_FUNCTION\n");
        JsonObject Extract(string? hash = null) =>
            Store.Extract(source, new[] { "FC Copy Value" }, "example.spaces", "1.0.0", "21", hash == null, hash ?? "");
        Assert.True((bool?)Extract((string)Extract()["planHash"]!)["executed"]);
        var card = Assert.Single(Store.Search("FC Copy Value")["matches"]!.AsArray())!;
        string reference = (string)card["ref"]!;
        Assert.Equal("lib:example.spaces/FC Copy Value", reference);
        var result = Compare(reference, file);
        Assert.Equal(reference, (string?)result["library"]!["ref"]);
        Assert.True((bool?)result["blockTypeMatches"]);
        Assert.True((bool?)result["interfaceGaps"]!["compared"]);
        Assert.Empty(result["interfaceGaps"]!["gaps"]!.AsArray());
    }

    [Theory]
    [InlineData("lib:p/ "), InlineData("lib:p/ A"), InlineData("lib:p/A ")]
    [InlineData("lib:p/A\tB"), InlineData("lib:p/A\u0001B"), InlineData("lib:p/A\u007FB")]
    [InlineData("lib:p/A/B"), InlineData("lib:p/A\\B"), InlineData("lib:p/..")]
    [InlineData("lib:p/A B@1.0.0"), InlineData("lib:p@1.0.0/A"), InlineData("lib:p\\q/A"), InlineData("lib:p q/A")]
    public void Invalid_library_card_names_and_path_or_version_components_are_refused(string reference)
    {
        var error = Assert.Throws<AdapterPreconditionException>(() => LibraryBlockComparison.ValidateArguments(reference, "", 0, 100));
        Assert.Equal("libraryBlock", error.ParamName);
    }

    [Theory]
    [InlineData("", "plc-core", 0, 100, "libraryBlock")]
    [InlineData("FB_Valve2Pos", "plc-core", 0, 100, "libraryBlock")]
    [InlineData("lib:x", "plc-core", 0, 100, "libraryBlock")]
    [InlineData("lib:a/b@1.0.0", "plc-core", 0, 100, "libraryBlock")]
    [InlineData(Valve, "PLC-core", 0, 100, "guidelineProfile")]
    [InlineData(Valve, "wincc-unified", 0, 100, "guidelineProfile")]
    [InlineData(Valve, "plc-core,library-unit", 0, 100, "guidelineProfile")]
    [InlineData(Valve, "plc-core,", 0, 100, "guidelineProfile")]
    [InlineData("lib:a/b\n", "plc-core", 0, 100, "libraryBlock")]
    [InlineData(Valve, "plc-core", 0, 0, "limit")]
    [InlineData(Valve, "plc-core", 0, 501, "limit")]
    [InlineData(Valve, "plc-core", -1, 100, "offset")]
    public void Refusals(string reference, string profile, int offset, int limit, string parameter)
    {
        var error = Assert.Throws<AdapterPreconditionException>(() => LibraryBlockComparison.ValidateArguments(reference, profile, offset, limit));
        Assert.Equal(parameter, error.ParamName);
    }

    [Fact]
    public void Refusals_of_long_refs_store_states_and_documents()
    {
        void Refused(Action action, string parameter, string? text = null)
        {
            var error = Assert.Throws<AdapterPreconditionException>(action);
            Assert.Equal(parameter, error.ParamName);
            if (text != null) Assert.Contains(text, error.Message);
        }
        Refused(() => LibraryBlockComparison.ValidateArguments("lib:a/" + new string('b', 295), "", 0, 100), "libraryBlock");
        // Duplicates collapse under the audit grammar.
        LibraryBlockComparison.ValidateArguments(Valve, "plc-core,plc-core", 0, 100);
        Refused(() => LibraryBlockComparison.Resolve(Store, "lib:example.components/FB_Unknown"), "libraryBlock", "ListStandardPackages(query)");
        Refused(() => LibraryBlockComparison.Resolve(Store, "lib:example.components/UDT_BasicStatus"), "libraryBlock", "PLC data type");
        var card = LibraryBlockComparison.Resolve(Store, Valve);
        Refused(() => LibraryBlockComparison.Compare(card, Write("FB_Valve.awl", "FUNCTION_BLOCK FB_Valve\nBEGIN\nEND_FUNCTION_BLOCK\n"), "filePath",
            "", 0, 100), "filePath");
        Refused(() => LibraryBlockComparison.Compare(card, SimaticMl("21", "OB_Main.xml"), "filePath", "", 0, 100), "filePath");
        string text = File.ReadAllText(Fixture("FB_ValveCopy.scl"));
        Refused(() => LibraryBlockComparison.Compare(card, Write("Two.scl", text + "\n" + text.Replace("FB_ValveCopy", "FB_Second")), "filePath", "",
            0, 100), "filePath", "one block per file");
        Refused(() => LibraryBlockComparison.Compare(card, SimaticMl("21", "OB_Main.xml"), "blockPath", "", 0, 100), "blockPath");

        var preview = Store.Manage("disable", ComponentLibraryFixture.Id, ComponentLibraryFixture.PackageVersion, "", "", "", "", true, "");
        Store.Manage("disable", ComponentLibraryFixture.Id, ComponentLibraryFixture.PackageVersion, "", "", "", "", false, (string)preview["planHash"]!);
        Refused(() => LibraryBlockComparison.Resolve(Store, Valve), "libraryBlock", "ListStandardPackages(query)");
    }

    [Fact]
    public void Unindexable_package_is_named_instead_of_an_unknown_ref()
    {
        ComponentLibraryFixture.Write(Path.Combine(Store.UserRoot, "example.broken", "1.0.0"), (manifest, library) =>
        {
            manifest["id"] = "example.broken";
            // An sclSource type whose file declares no block of its kind cannot be indexed.
            var type = library["types"]!.AsArray().Single(t => (string?)t!["id"] == "fb.valve2Pos")!;
            type["implementations"]![0]!["files"] = new JsonArray("sources/plc/UDT_BasicStatus.scl");
        });
        var error = Assert.Throws<AdapterPreconditionException>(() => LibraryBlockComparison.Resolve(Store, "lib:example.broken/FB_Valve2Pos"));
        Assert.Equal("libraryBlock", error.ParamName);
        Assert.Contains("Component library example.broken cannot be indexed", error.Message);
    }

    [Fact]
    public void Paging_and_caps()
    {
        // The library source with two statements changed far apart gives more than one hunk.
        string source = File.ReadAllText(Path.Combine(ComponentLibraryFixture.Basic, "sources", "plc", "FB_Valve2Pos.scl"));
        source = source.Replace("#FaultLatch := FALSE;", "#FaultLatch := 0 <> 0;")
            .Replace("#Hmi.Status.Basic.ErrorCode := 1;", "#Hmi.Status.Basic.ErrorCode := 2;");
        var page = Compare(Valve, Write("FB_Valve2Pos.scl", source), "", limit: 1);
        var diff = page["diff"]!;
        Assert.Single(diff["hunks"]!.AsArray());
        Assert.True((int)diff["hunkCount"]! > 1);
        Assert.False((bool?)diff["dataComplete"]);

        var inputs = string.Join("\n", Enumerable.Range(0, 300).Select(i => "    Extra" + i + " : Bool;"));
        var path = Write("FB_Many.scl", "FUNCTION_BLOCK \"FB_Many\"\nVERSION : 0.1\nVAR_INPUT\n" + inputs + "\nEND_VAR\nBEGIN\n    ;\nEND_FUNCTION_BLOCK\n");
        var result = Compare(Valve, path, "");
        var gaps = result["interfaceGaps"]!;
        Assert.Equal(256, gaps["gaps"]!.AsArray().Count);
        Assert.Equal(300, (int)gaps["counts"]!["extra"]!);
        Assert.True((bool?)gaps["truncated"]);
        var extra = Items(result, "compare-pin-extra").Single();
        Assert.StartsWith("This block has 300 pin(s) the library block does not have (" + string.Join(", ", Enumerable.Range(0, 10).Select(i => "Extra" + i))
            + ").", (string?)extra["message"]);
    }

    [Fact]
    public void Diff_bound_is_reported_not_thrown()
    {
        var notRun = new JsonArray();
        var diff = LibraryBlockComparison.LineDiff(
            () => throw new ArgumentException("Documents exceed the diff bound of 60000 normalized lines per side."), notRun);
        Assert.Null(diff);
        Assert.Equal("{\"part\":\"diff\",\"reason\":\"Documents exceed the diff bound of 60000 normalized lines per side.\"}",
            Assert.Single(notRun)!.ToJsonString());
        Assert.Throws<ArgumentException>(() => LibraryBlockComparison.LineDiff(() => throw new ArgumentException("Other failure."), new JsonArray()));
    }

    [Fact]
    public void Refusals_use_this_tools_wording()
    {
        foreach (var profile in new[] { "PLC-core", "wincc-unified", "plc-core,library-unit", "plc-core,", "unknown" })
        {
            var error = Assert.Throws<AdapterPreconditionException>(() => LibraryBlockComparison.ValidateArguments(Valve, profile, 0, 100));
            Assert.Equal("guidelineProfile", error.ParamName);
            Assert.StartsWith("Set guidelineProfile to plc-core or leave it empty for this tool.", error.Message);
        }
        var reference = Assert.Throws<AdapterPreconditionException>(() => LibraryBlockComparison.ValidateArguments("lib:a/b\n", "", 0, 100));
        Assert.StartsWith("Set libraryBlock to a card ref lib:<packageId>/<name>", reference.Message);
    }

    [Fact]
    public void Return_only_card_compares_no_pins()
    {
        ComponentLibraryFixture.Write(Path.Combine(Store.UserRoot, "example.returns", "1.0.0"), (manifest, library) =>
        {
            manifest["id"] = "example.returns";
            library["types"]!.AsArray().Single(t => (string?)t!["id"] == "fc.external")!["returnType"] = "Int";
        });
        const string Reference = "lib:example.returns/FC_External";
        Assert.Equal("{\"return\":\"Int\"}", LibraryBlockComparison.Resolve(Store, Reference).Json["interface"]!.ToJsonString());
        var path = Write("FC_Copy.scl", "FUNCTION \"FC_Copy\" : Int\nVERSION : 0.1\nVAR_INPUT\n    Value : Int;\nEND_VAR\nBEGIN\n"
            + "    #FC_Copy := #Value;\nEND_FUNCTION\n");
        var result = Compare(Reference, path, "");
        Assert.Equal("none", (string?)result["library"]!["interfaceSource"]);
        var gaps = result["interfaceGaps"]!;
        Assert.False((bool?)gaps["compared"]);
        Assert.Empty(gaps["gaps"]!.AsArray());
        Assert.True((bool?)result["blockTypeMatches"]);
        Assert.Empty(Items(result, "compare-pin-extra"));
        Assert.Empty(Items(result, "compare-reuse"));
        Assert.Equal("The library card declares no interface; pins are not compared.",
            (string?)result["notRun"]!.AsArray().Single(r => (string?)r!["part"] == "interfaceGaps")!["reason"]);
    }

    [Theory]
    [InlineData("risingEdge", "DA012")]
    [InlineData("fallingEdge", "DA012")]
    [InlineData("level", "DA011")]
    public void Call_contract_direction_default_comment_and_return_items(string trigger, string triggerRule)
    {
        string directory = Path.Combine(Store.UserRoot, "example.contract", "1.0.0");
        ComponentLibraryFixture.Write(directory, (manifest, library) =>
        {
            manifest["id"] = "example.contract";
            var types = library["types"]!.AsArray();
            var valve = types.Single(t => (string?)t!["id"] == "fb.valve2Pos")!;
            // Pins come from the edited source: a Start trigger, an inOut pin, a pin default and comments.
            valve["interface"] = new JsonObject();
            valve["callContract"] = new JsonObject { ["trigger"] = new JsonObject { ["pin"] = "Start", ["kind"] = trigger },
                ["recommendedDefaults"] = new JsonObject { ["CycleMs"] = "100" } };
            string source = Path.Combine(directory, "sources", "plc", "FB_Valve2Pos.scl");
            string comments = string.Concat(Enumerable.Range(0, 12).Select(i => "    // Library note " + i + ".\n"));
            File.WriteAllText(source, File.ReadAllText(source).Replace("Permit : Bool;", "Start : Bool;\n    Permit : Bool;")
                .Replace("CycleMs : DInt;", "CycleMs : DInt := 100;")
                .Replace("VAR_OUTPUT", "VAR_IN_OUT\n    Shared : Bool;\nEND_VAR\nVAR_OUTPUT")
                .Replace("BEGIN\n", "BEGIN\n" + comments));
            File.WriteAllText(Path.Combine(directory, "sources", "plc", "FC_Scale.scl"),
                "FUNCTION \"FC_Scale\" : Real\nVERSION : 1.0\nVAR_INPUT\n    Raw : Int;\nEND_VAR\nBEGIN\n    #FC_Scale := INT_TO_REAL(#Raw);\nEND_FUNCTION\n");
            types.Add(new JsonObject { ["id"] = "fc.scale", ["kind"] = "FC", ["version"] = "1.0.0", ["interface"] = new JsonObject(),
                ["implementations"] = new JsonArray(new JsonObject { ["kind"] = "sclSource", ["files"] = new JsonArray("sources/plc/FC_Scale.scl"),
                    ["releases"] = valve["implementations"]![0]!["releases"]!.DeepClone() }) });
        });

        var block = Write("FB_Contract.scl", "FUNCTION_BLOCK \"FB_Contract\"\nVERSION : 0.1\nVAR_INPUT\n    Permit : Bool;\n    OpenFeedback : Bool;\n"
            + "    ClosedFeedback : Bool;\n    CycleMs : DInt := 50;\n    TravelTimeoutMs : DInt;\n    Shared : Bool;\nEND_VAR\nVAR_OUTPUT\n"
            + "    OpenCommand : Bool;\n    CloseCommand : Bool;\nEND_VAR\nBEGIN\n    #OpenCommand := #Permit;\n    #CloseCommand := NOT #Permit;\n"
            + "END_FUNCTION_BLOCK\n");
        var result = Compare("lib:example.contract/FB_Valve2Pos", block, "");
        Assert.Equal("source", (string?)result["library"]!["interfaceSource"]);
        Assert.Equal("{\"missing\":1,\"extra\":0,\"typeDiffers\":0,\"directionDiffers\":1,\"defaultDiffers\":1,\"returnDiffers\":0}",
            result["interfaceGaps"]!["counts"]!.ToJsonString());
        Assert.Equal("{\"kind\":\"defaultDiffers\",\"pin\":\"CycleMs\",\"librarySection\":\"in\",\"blockSection\":\"in\",\"libraryDefault\":\"100\","
            + "\"blockDefault\":\"50\"}", result["interfaceGaps"]!["gaps"]!.AsArray().Single(g => (string?)g!["kind"] == "defaultDiffers")!.ToJsonString());

        void Cited(string id, string domain, string? rule, string? symbol)
        {
            var item = Assert.Single(Items(result, id));
            Assert.Equal(domain, (string?)item["domain"]);
            Assert.Equal("library", (string?)item["basis"]);
            Assert.Equal(symbol, (string?)item["symbol"]);
            if (rule == null)
            {
                Assert.Null(item["guidelineRules"]);
                Assert.Null(item["siosEntryId"]);
                return;
            }
            Assert.Equal("[\"" + rule + "\"]", item["guidelineRules"]!.ToJsonString());
            Assert.Equal("81318674", (string?)item["siosEntryId"]);
        }
        Cited("compare-trigger", "DA", triggerRule, "Start");
        Assert.Equal("The library block is started by Start (" + trigger + "). Provide a Bool input Start with the same trigger so the block can be "
            + "swapped.", (string?)Items(result, "compare-trigger").Single()["message"]);
        Cited("compare-pin-direction", "PE", "PE003", "Shared");
        Assert.Equal("Pin Shared is inOut in the library block and in here. Structured data is passed by reference as InOut.",
            (string?)Items(result, "compare-pin-direction").Single()["message"]);
        Cited("compare-comments", "NF", "NF002", null);
        Cited("compare-recommended-default", "DA", null, "CycleMs");
        Assert.Equal("The library recommends CycleMs := 100; this block starts with 50.",
            (string?)Items(result, "compare-recommended-default").Single()["message"]);
        Cited("compare-pin-missing", "DA", null, "Start");
        Assert.Empty(Items(result, "compare-return"));

        var scale = Compare("lib:example.contract/FC_Scale", Write("FC_Scale.scl", "FUNCTION \"FC_Scale\" : Int\nVERSION : 0.1\nVAR_INPUT\n"
            + "    Raw : Int;\nEND_VAR\nBEGIN\n    #FC_Scale := #Raw;\nEND_FUNCTION\n"), "");
        Assert.Equal("{\"kind\":\"returnDiffers\",\"pin\":\"Ret_Val\",\"libraryType\":\"Real\",\"blockType\":\"Int\"}",
            Assert.Single(scale["interfaceGaps"]!["gaps"]!.AsArray())!.ToJsonString());
        var returns = Assert.Single(Items(scale, "compare-return"));
        Assert.Equal("warning", (string?)returns["severity"]);
        Assert.Null(returns["guidelineRules"]);
        Assert.Equal("The library function returns Real; this block returns Int.", (string?)returns["message"]);
        Assert.Empty(Items(scale, "compare-reuse"));
    }

    [Fact]
    public void Block_mode_keeps_the_export_path_out_of_the_result()
    {
        string export = Write("FB_ValveCopy.scl", File.ReadAllText(Fixture("FB_ValveCopy.scl")));
        var result = LibraryBlockComparison.Compare(LibraryBlockComparison.Resolve(Store, Valve), export, "blockPath", "plc-core", 0, 100);
        Assert.NotNull(result["guideline"]);
        string text = result.ToJsonString();
        Assert.DoesNotContain(root.Replace("\\", "\\\\"), text);
        Assert.DoesNotContain(Path.GetFileName(root), text);
    }
}
