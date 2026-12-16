using System.Text.Json.Nodes;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class ParameterDescriptionCheckTests
{
    private static JsonNode Read(string path) => JsonNode.Parse(File.ReadAllText(Path.Combine(Repository.FindRoot(), path)))!;

    [Theory, InlineData("14sp1"), InlineData("15.1"), InlineData("16"), InlineData("17"), InlineData("18"), InlineData("19"), InlineData("20"),
        InlineData("21"), InlineData("21.1")]
    public void Every_top_level_parameter_says_what_it_means(string release)
    {
        var contract = Read($"manifest/contracts/v4/baseline/{release}.json");
        Assert.NotEmpty(contract["tools"]!.AsArray());
        Assert.Empty(ToolsListChecks.ParameterDescriptionProblems(release, contract));
    }

    // FoundationTool gives an action parameter without a text this placeholder; a contract that serves it must not pass check-tools-list.
    [Fact]
    public void The_placeholder_of_a_foundation_tool_is_found_in_a_contract()
    {
        var contract = Read("manifest/contracts/v4/baseline/21.json");
        var tool = contract["tools"]!.AsArray().Single(row => (string?)row!["name"] == "ExchangeUnifiedTags")!;
        tool["inputSchema"]!["properties"]!["action"]!["description"] =
            "action: the operation to perform - the tool description lists the accepted values (case-sensitive); 'read' is the safe one where offered.";
        Assert.Equal("21/ExchangeUnifiedTags.action has a placeholder description",
            Assert.Single(ToolsListChecks.ParameterDescriptionProblems("21", contract)));
    }

    [Fact]
    public void Usage_notes_are_not_placeholders() =>
        Assert.Empty(ToolsListChecks.ParameterNoteProblems(Read("content/reference/tool-examples/calls.json")));

    [Theory]
    [InlineData("name", null, "has no description")]
    [InlineData("name", "name:", "has no description")]
    [InlineData("tagName", "tagName: tag name", "only repeats the parameter name")]
    [InlineData("roleName", "Exact role name.", "only repeats the parameter name")]
    [InlineData("category", "category: the category - the tool description lists the accepted values.", "has a placeholder description")]
    [InlineData("offset", "offset: See the operation description and its bounds.", "has a placeholder description")]
    [InlineData("tags", "tags: structured string array input.", "has a placeholder description")]
    [InlineData("udt", "udt: UdtSpec. Supply the structured value directly; exact camelCase fields.", "has a placeholder description")]
    [InlineData("name", "Exact foundation argument: name", "has a placeholder description")]
    [InlineData("tagName", "Exact HMI tag name from ListHmiTags.", null)]
    [InlineData("width", "item width", null)]
    public void Texts_without_information_are_named(string parameter, string? description, string? problem) =>
        Assert.Equal(problem, ToolsListChecks.ParameterDescriptionProblem(parameter, description));

    [Fact]
    public void Texts_over_the_length_limit_are_refused()
    {
        Assert.Null(ToolsListChecks.ParameterDescriptionProblem("rules", new string('x', ToolsListChecks.ParameterDescriptionLimit)));
        Assert.Contains("longer than", ToolsListChecks.ParameterDescriptionProblem("rules", new string('x', ToolsListChecks.ParameterDescriptionLimit + 1)));
    }

    [Fact]
    public void Usage_notes_that_point_back_to_the_description_are_named()
    {
        var calls = JsonNode.Parse("""
            {"profiles":{"p":{"T":{"parameters":{"a":{"meaning":"Supply a according to this tool description; values below are examples."},
             "b":{"meaning":"Copy it from ListX."},"c":{"exampleValue":1}}}}}}
            """)!;
        Assert.Equal("calls.json p/T.a has a placeholder note", Assert.Single(ToolsListChecks.ParameterNoteProblems(calls)));
    }

    // Names whose meaning depends on the tool must not fall back to one shared text.
    [Theory]
    [InlineData("name"), InlineData("action"), InlineData("kind"), InlineData("category"), InlineData("objectPath"), InlineData("groupPath")]
    [InlineData("folderPath"), InlineData("typePath"), InlineData("tablePath"), InlineData("version"), InlineData("eventType")]
    public void Names_with_a_meaning_per_tool_have_no_shared_text(string name) =>
        Assert.Null(TiaMcp.Logic.ModelContextProtocol.ParameterVocabulary.Describe(name));

    [Theory]
    [InlineData("GetLibraryType", "typePath", "Types folder")]
    [InlineData("ManageTechnologyObject", "version", "technology object version")]
    [InlineData("ManageSafetyFunction", "groupPath", "array of names")]
    [InlineData("ListUnifiedLibraryFolderEntries", "folderPath", "/ is the root")]
    [InlineData("ManageMotionAxis", "name", "alias")]
    [InlineData("ManageDccBlock", "libraryName", "DCB library")]
    [InlineData("ReleaseUnifiedReadCursor", "cursor", "to end")]
    [InlineData("GetPlcBlockFingerprints", "pgPcInterface", "Exact")]
    public void Served_text_says_what_the_name_means_in_that_tool(string tool, string parameter, string detail) =>
        Assert.Contains(detail, (string?)Property(tool, parameter)["description"]);

    [Theory]
    [InlineData("ManageMotionAxis", "target"), InlineData("PlanHardwareNetworkConfiguration", "plan"), InlineData("PatchPlcBlockDocument", "changes")]
    [InlineData("GetUnifiedObjectProperties", "objectPath"), InlineData("BuildAndImportPlcArtifact", "spec")]
    public void Fields_of_structured_values_are_described(string tool, string parameter)
    {
        var value = Property(tool, parameter).DeepClone().AsObject();
        value.Remove("description");
        Assert.Contains("\"description\"", value.ToJsonString());
    }

    private static JsonNode Property(string tool, string parameter) => Read("manifest/contracts/v4/baseline/21.json")["tools"]!.AsArray()
        .Single(row => (string?)row!["name"] == tool)!["inputSchema"]!["properties"]![parameter]!;
}
