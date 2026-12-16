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
}
