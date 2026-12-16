using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Logic.Generation;
using Xunit;
using static TiaMcp.Generation.Tests.ComponentLibraryFixture;

namespace TiaMcp.Generation.Tests;

// The optional card fields simulation and hardwareMatch.
public sealed class LibraryActuatorFieldsTests : IDisposable
{
    private const string Valve = """
        {"components":[{"kind":"cylinder","extend":{"pin":"OpenCommand"},"extendedSensor":{"pin":"OpenFeedback"},"travelMs":500}],
         "smoke":[{"write":{"Permit":true}},{"waitUntil":{"OpenFeedback":false},"maxCycles":5},{"assert":{"OpenCommand":false}}]}
        """;
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "actuator-fields", Guid.NewGuid().ToString("N"));
    private StandardPackageStore Store => new(Path.GetDirectoryName(Basic)!, Path.Combine(root, "user"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static JsonObject Type(JsonObject library, string id) => library["types"]!.AsArray().Single(t => (string?)t!["id"] == id)!.AsObject();

    private void InstallLibrary(string id, Action<JsonObject> edit) => Write(Path.Combine(root, "user", id, PackageVersion), (manifest, library) =>
    {
        manifest["id"] = id;
        edit(library);
    });

    private LibraryIndexResult Index(Action<JsonObject> edit)
    {
        string directory = Path.Combine(root, "package");
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
        Write(directory, (_, library) => edit(library));
        return LibraryInterfaceIndexer.Index(StandardPackageLoader.LoadDirectory(directory));
    }

    [Fact]
    public void Template_and_rules_appear_on_the_card_and_other_cards_stay_as_they_were()
    {
        var plain = Index(_ => { });
        var rules = JsonNode.Parse("""[{"orderNumberPrefix":"6SL3210","telegramNumber":1,"telegramType":"udt.basicStatus"}]""")!;
        var extended = Index(library =>
        {
            Type(library, "fb.valve2Pos")["simulation"] = JsonNode.Parse(Valve);
            Type(library, "fb.valve2Pos")["hardwareMatch"] = rules.DeepClone();
        });
        Assert.Empty(extended.Errors);
        foreach (var card in plain.Cards)
        {
            var other = extended.Cards.Single(c => c.TypeId == card.TypeId).Json;
            Assert.False(card.Json.ContainsKey("simulation") || card.Json.ContainsKey("hardwareMatch"));
            if (card.TypeId == "fb.valve2Pos")
            {
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Valve), other["simulation"]));
                Assert.True(JsonNode.DeepEquals(rules, other["hardwareMatch"]));
                other.Remove("simulation");
                other.Remove("hardwareMatch");
            }
            Assert.Equal(card.Json.ToJsonString(), other.ToJsonString());
        }
    }

    [Theory]
    [InlineData("\"extend\":{\"pin\":\"OpenCommand\"}", "\"extend\":{\"pin\":\"Missing\"}", "Missing is not a pin")]
    [InlineData("\"extend\":{\"pin\":\"OpenCommand\"}", "\"extend\":{\"pin\":\"Permit\"}", "reads Permit, which is not an out pin")]
    [InlineData("\"extendedSensor\":{\"pin\":\"OpenFeedback\"}", "\"extendedSensor\":{\"pin\":\"CloseCommand\"}",
        "drives CloseCommand, which is not an in pin")]
    [InlineData("\"extend\":{\"pin\":\"OpenCommand\"}", "\"extend\":\"DB_Io.Open\"", "must be given as a pin")]
    [InlineData("\"extend\":{\"pin\":\"OpenCommand\"}", "\"extend\":\"pin:OpenCommand\"", "must be given as a pin")]
    [InlineData("\"extend\":{\"pin\":\"OpenCommand\"}", "\"extend\":\"\\u0001OpenCommand\"", "control character")]
    [InlineData("\"travelMs\":500", "\"travelMs\":0", "travelMs")]
    [InlineData("\"travelMs\":500", "\"travelMs\":500,\"speed\":1", "speed")]
    [InlineData("\"travelMs\":500", "\"travelMs\":500,\"id\":\"x\"", "has an id")]
    [InlineData("\"kind\":\"cylinder\"", "\"kind\":\"robot\"", "Unknown component kind")]
    [InlineData("{\"Permit\":true}", "{\"OpenFeedback\":true}", "writes OpenFeedback")]
    [InlineData("{\"Permit\":true}", "{\"OpenCommand\":true}", "writes OpenCommand")]
    [InlineData("\"assert\":{\"OpenCommand\":false}", "\"assert\":{\"Nothing\":false}", "Nothing is not a pin")]
    [InlineData("\"assert\":{\"OpenCommand\":false}", "\"assert\":{\"OpenCommand\":false},\"cycles\":2", "not valid scenario steps")]
    public void A_wrong_template_is_refused_on_load_and_by_the_indexer(string original, string replacement, string message)
    {
        Assert.Contains(original, Valve);
        var simulation = Valve.Replace(original, replacement);
        var load = Assert.Throws<GenerationValidationException>(() => Index(l => Type(l, "fb.valve2Pos")["simulation"] = JsonNode.Parse(simulation)));
        Assert.Contains(load.Errors, e => e.Path.EndsWith("/simulation", StringComparison.Ordinal) && e.Message.Contains(message));

        // Without a declared interface the pins come from the source.
        var derived = Index(l =>
        {
            Type(l, "fb.valve2Pos")["interface"] = new JsonObject();
            Type(l, "fb.valve2Pos")["simulation"] = JsonNode.Parse(simulation);
        });
        Assert.Contains(message, Assert.Single(derived.Errors).Message);
    }

    [Fact]
    public void Fields_need_a_component_library_an_interface_and_a_known_data_type()
    {
        string directory = Path.Combine(root, "standard");
        Write(directory, (m, l) =>
        {
            m["kind"] = "standardPackage";
            l["types"]!.AsArray().Remove(Type(l, "fb.rc"));
            Type(l, "fb.valve2Pos")["simulation"] = JsonNode.Parse(Valve);
            Type(l, "fb.valve2Pos")["hardwareMatch"] = JsonNode.Parse("""[{"telegramNumber":1}]""");
        });
        var standard = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(directory));
        Assert.Contains(standard.Errors, e => e.Rule == "kind" && e.Path.EndsWith("/simulation", StringComparison.Ordinal));
        Assert.Contains(standard.Errors, e => e.Rule == "kind" && e.Path.EndsWith("/hardwareMatch", StringComparison.Ordinal));
        Assert.Contains("needs a declared interface", Assert.Single(Index(l => Type(l, "fc.external")["simulation"] = JsonNode.Parse(Valve)).Errors).Message);
        foreach (string rule in new[] { "{}", """{"note":"x"}""", """{"telegramNumber":1,"telegramType":"fb.valve2Pos"}""",
            """{"orderNumberPrefix":"OrderNumber: "}""", """{"gsdTypeIdentifierPrefix":"SIEM"}""" })
            Assert.Throws<GenerationValidationException>(() => Index(l => Type(l, "fb.valve2Pos")["hardwareMatch"] = new JsonArray(JsonNode.Parse(rule))));
    }

    // The spellings of the Siemens snippets and the repository tests.
    [Theory]
    [InlineData("6SL3210-5HB10", "", "OrderNumber:6SL3210-5HB10-1xFx/V5.2.3/S210", true)]
    [InlineData("OrderNumber:6SL3210-5HB10", "6sl3210-5hb10-1xfx", "", true)]
    [InlineData("6SL3 210-5HB10", "6SL3210-5HB10-1XF0", "", true)]
    [InlineData("6SL3500-xxxxx-xFxx", "", "OrderNumber:6SL3500-xxxxx-xFxx/4.7.14", true)]
    [InlineData("6SL3500-xxxxx-xFxx", "6SL3500-00000-0F00", "", false)]
    [InlineData("6SL3210-5HB10-1xFx/V5.2", "", "OrderNumber:6SL3210-5HB10-1xFx/V5.2.3/S210", true)]
    [InlineData("6SL3210-5HB10-1xFx/V5.2", "6SL3210-5HB10-1xFx", "OrderNumber:6SL3210-5HB10-1xFx/V5.2.3/S210", true)]
    [InlineData("6SL3210-5HB10-1xFx/V6", "", "OrderNumber:6SL3210-5HB10-1xFx/V5.2.3/S210", false)]
    [InlineData("6SL3210", "6ES7521-1BL00-0AB0", "", false)]
    [InlineData("6SL3210", "", "GSD:GSDML-V2.31-VENDOR.XML/DAP/1", false)]
    public void Order_numbers_are_compared_as_literal_prefixes(string prefix, string orderNumber, string typeIdentifier, bool expected)
    {
        var cards = Index(l => Type(l, "fb.valve2Pos")["hardwareMatch"] = new JsonArray(new JsonObject { ["orderNumberPrefix"] = prefix })).Cards;
        Assert.Equal(expected, LibraryHardwareMatch.Find(cards, new LibraryHardwareMatch.Module(orderNumber, typeIdentifier)).Length == 1);
    }

    [Fact]
    public void A_telegram_without_a_number_is_not_checked_and_the_rule_with_most_conditions_wins()
    {
        var cards = Index(l => Type(l, "fb.valve2Pos")["hardwareMatch"] = JsonNode.Parse("""
            [{"telegramNumber":1},{"orderNumberPrefix":"6SL3210","telegramNumber":105,"telegramType":"udt.basicStatus"},
             {"gsdTypeIdentifierPrefix":"GSD:GSDML-V2.31-VENDOR.XML/DAP"}]
            """)).Cards;
        LibraryHardwareMatch.Result? Find(string order, string type, int telegram) =>
            LibraryHardwareMatch.Find(cards, new LibraryHardwareMatch.Module(order, type, telegram)).SingleOrDefault();
        var open = Find("6SL3210-5HB10-1XF0", "", 0)!;
        Assert.Equal(("orderNumberPrefix", "telegramNumber"), (Assert.Single(open.Matched), Assert.Single(open.NotChecked)));
        Assert.Equal("lib:example.components/UDT_BasicStatus", open.TelegramTypeReference);
        var full = Find("6SL3210-5HB10-1XF0", "", 105)!;
        Assert.Equal(new[] { "orderNumberPrefix", "telegramNumber" }, full.Matched);
        Assert.Empty(full.NotChecked);
        Assert.Null(Find("6SL3210-5HB10-1XF0", "", 20));
        Assert.Null(Find("6ES7521-1BL00-0AB0", "", 0));
        Assert.Equal("gsdTypeIdentifierPrefix", Assert.Single(Find("", "gsd:gsdml-v2.31-vendor.xml/DAP/1", 0)!.Matched));
        // Only the telegram is known: the order number stays unchecked.
        Assert.Equal("orderNumberPrefix", Assert.Single(Find("", "", 105)!.NotChecked));
        Assert.Empty(Find("", "", 1)!.NotChecked);
        Assert.Null(Find("", "", 0));
    }

    [Fact]
    public void A_firmware_that_was_not_given_is_not_checked()
    {
        var cards = Index(l => Type(l, "fb.valve2Pos")["hardwareMatch"] = JsonNode.Parse("""[{"orderNumberPrefix":"6SL3210-5HB10-1xFx/V5.2"}]""")).Cards;
        LibraryHardwareMatch.Result[] Find(string order, string type) => LibraryHardwareMatch.Find(cards, new LibraryHardwareMatch.Module(order, type));
        Assert.Equal("firmware", Assert.Single(Assert.Single(Find("6SL3210-5HB10-1xFx", "")).NotChecked));
        Assert.Empty(Assert.Single(Find("", "OrderNumber:6SL3210-5HB10-1xFx/V5.2.3/S210")).NotChecked);
        Assert.Empty(Find("6SL3210-5HB10-1xF0", ""));
        Assert.Empty(Find("6SL3210-5HB10-1xFx/V6.1", ""));
    }

    [Fact]
    public void Search_by_hardware_lists_the_matching_blocks_of_the_enabled_libraries_only()
    {
        InstallLibrary("b.drives", l => Type(l, "fb.rc")["hardwareMatch"] = JsonNode.Parse("""[{"orderNumberPrefix":"6SL3210"}]"""));
        InstallLibrary("a.drives", l => Type(l, "fb.rc")["hardwareMatch"] = JsonNode.Parse("""[{"orderNumberPrefix":"6SL3210"}]"""));
        InstallLibrary("z.drives", l => Type(l, "fb.valve2Pos")["hardwareMatch"] = JsonNode.Parse("""[{"orderNumberPrefix":"6SL3210","telegramNumber":1}]"""));
        var module = new LibraryHardwareMatch.Module("6SL3210-5HB10", "", 1);
        string[] Packages(JsonObject result) => result["matches"]!.AsArray().Select(m => (string)m!["package"]!).ToArray();
        var found = Store.Search("", module);
        Assert.Equal(new[] { "z.drives", "a.drives", "b.drives" }, Packages(found));
        Assert.Equal(3, (int?)found["total"]);
        Assert.Equal("6SL3210", (string?)found["matches"]![0]!["matchedRule"]!["rule"]!["orderNumberPrefix"]);
        Assert.Equal(new[] { "z.drives" }, Packages(Store.Search("valve", module)));
        Assert.All(Store.Search("valve")["matches"]!.AsArray(), m => Assert.Null(m!["matchedRule"]));
        Assert.Throws<ArgumentException>(() => Store.Search(" ", module));

        var disable = Store.Manage("disable", "a.drives", PackageVersion, "", "", "", "", true, "");
        Store.Manage("disable", "a.drives", PackageVersion, "", "", "", "", false, (string)disable["planHash"]!);
        Assert.Equal(new[] { "z.drives", "b.drives" }, Packages(Store.Search("", module)));
    }
}
