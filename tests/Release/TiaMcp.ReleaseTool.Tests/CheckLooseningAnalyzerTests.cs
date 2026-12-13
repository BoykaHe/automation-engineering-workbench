using TiaMcp.ReleaseTool;
using Xunit;
using Finding = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Finding;
using Repository = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Repository;

namespace TiaMcp.ReleaseTool.Tests;

// check-loosening against synthetic Git histories: analyzer coverage in new configuration and project files, added severity
// keys, WarningsAsErrors, EnforceCodeStyleInBuild, conditions on analyzer properties and imports, and source suppressions.
[Trait("Category", "StaticChecks")]
public sealed class CheckLooseningAnalyzerTests
{
    private const string Props = "eng/msbuild/CodeAnalysis.props";
    private const string Source = "tests/Demo/Widget.cs";

    private static Finding[] Kind(Finding[] findings, string kind) => findings.Where(row => row.Kind == kind).ToArray();

    private static string Shape(Repository repository)
    {
        repository.Write(".editorconfig", "root = true\n\n[*.cs]\ndotnet_diagnostic.CA2000.severity = error\n");
        repository.Write(Props, """
            <Project>
              <PropertyGroup>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <WarningsAsErrors>$(WarningsAsErrors);nullable;CA2000</WarningsAsErrors>
                <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
                <AnalysisLevel>latest-recommended</AnalysisLevel>
              </PropertyGroup>
            </Project>
            """);
        repository.Write("Directory.Build.props", "<Project>\n  <Import Project=\"eng/msbuild/CodeAnalysis.props\" />\n</Project>\n");
        repository.Write("tests/Demo/Demo.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="../../eng/msbuild/CodeAnalysis.props" />
            </Project>
            """);
        repository.Write(Source, "namespace Demo.Tests;\n\npublic sealed class Widget\n{\n    public int Size() => 1;\n}\n");
        return repository.Commit("Base");
    }

    private static Finding[] Loosened(Repository repository, string basis) => Kind(repository.Findings(basis), "analyzer-loosened");

    [Fact]
    public void A_new_editorconfig_that_turns_analyzers_off_is_found()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Write("tests/Foo/.editorconfig", "[*.cs]\ndotnet_analyzer_diagnostic.severity = none\n");
        Assert.Contains(Loosened(repository, basis), row => row.Path == "tests/Foo/.editorconfig" &&
            row.Identifier == "tests/Foo/.editorconfig:[*.cs]dotnet_analyzer_diagnostic.severity:<unset>->none");
    }

    [Fact]
    public void A_new_section_lowering_a_root_error_key_is_found()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Write(".editorconfig", repository.Read(".editorconfig") + "\n[tests/**.cs]\ndotnet_diagnostic.CA2000.severity = suggestion\n");
        Assert.Contains(Loosened(repository, basis), row => row.Path == ".editorconfig" &&
            row.Identifier == ".editorconfig:[tests/**.cs]dotnet_diagnostic.ca2000.severity:<unset>->suggestion");
    }

    [Fact]
    public void A_raised_severity_and_a_new_error_key_are_not_found()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Write(".editorconfig", repository.Read(".editorconfig") + "dotnet_diagnostic.CA1062.severity = error\n");
        repository.Write("tests/Foo/.editorconfig", "[*.cs]\ndotnet_diagnostic.CA2000.severity = error\ndotnet_diagnostic.CA1822.severity = warning\n");
        Assert.Empty(Loosened(repository, basis));
    }

    [Theory]
    [InlineData("$(WarningsAsErrors);nullable;CA2000", "$(WarningsAsErrors);CA2000",
        "eng/msbuild/CodeAnalysis.props:WarningsAsErrors/nullable:present->absent")]
    [InlineData("<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>", "<EnforceCodeStyleInBuild>false</EnforceCodeStyleInBuild>",
        "eng/msbuild/CodeAnalysis.props:EnforceCodeStyleInBuild:true->false")]
    [InlineData("<TreatWarningsAsErrors>true", "<TreatWarningsAsErrors Condition=\"'$(CI)' == 'true'\">true",
        "eng/msbuild/CodeAnalysis.props:condition/TreatWarningsAsErrors/")]
    public void A_weakened_analyzer_property_is_found(string from, string to, string identifierStart)
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Props, from, to);
        Assert.Contains(Loosened(repository, basis), row => row.Path == Props && row.Identifier.StartsWith(identifierStart, StringComparison.Ordinal));
    }

    [Fact]
    public void A_condition_on_the_import_group_of_a_test_project_import_is_an_exclusion()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit("tests/Demo/Demo.Tests.csproj", "  <Import Project=\"../../eng/msbuild/CodeAnalysis.props\" />",
            "  <ImportGroup Condition=\"'$(Fast)' != 'true'\">\n    <Import Project=\"../../eng/msbuild/CodeAnalysis.props\" />\n  </ImportGroup>");
        Assert.Contains(repository.Findings(basis), row => row.Path == "tests/Demo/Demo.Tests.csproj" && row.Kind == "test-excluded" &&
            row.Identifier.StartsWith("condition:", StringComparison.Ordinal));
    }

    [Fact]
    public void Added_pragmas_and_suppression_attributes_are_found()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Source, "    public int Size() => 1;", """
                #pragma warning disable CA2000
                [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2001:Avoid calling problematic methods")]
                public int Size() => 1;
            """.ReplaceLineEndings("\n"));
        var findings = Kind(repository.Findings(basis), "analyzer-suppressed");
        Assert.Contains(new Finding(Source, "analyzer-suppressed", Source + ":pragma:CA2000:1"), findings);
        Assert.Contains(findings, row => row.Identifier.StartsWith(Source + ":suppress:CA2001:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bare_pragma_and_a_new_root_editorconfig_below_the_root_are_found()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Source, "    public int Size() => 1;", "#pragma warning disable\n    public int Size() => 1;");
        repository.Write("tests/Foo/.editorconfig", "root = true\n\n[*.cs]\nindent_size = 4\n");
        var findings = repository.Findings(basis);
        Assert.Contains(new Finding(Source, "analyzer-suppressed", Source + ":pragma:all:1"), findings);
        Assert.Contains(new Finding("tests/Foo/.editorconfig", "analyzer-loosened", "tests/Foo/.editorconfig:root:<unset>->true"), findings);
    }

    [Fact]
    public void A_new_directory_props_that_turns_analysis_down_or_drops_its_parent_is_found()
    {
        const string props = "tests/Demo/Directory.Build.props";
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Write(props, """
            <Project>
              <PropertyGroup>
                <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
                <EnforceCodeStyleInBuild>false</EnforceCodeStyleInBuild>
                <AnalysisLevel>6.0</AnalysisLevel>
              </PropertyGroup>
            </Project>
            """);
        Assert.Equal([props + ":AnalysisLevel:latest-recommended->6.0", props + ":EnforceCodeStyleInBuild:true->false",
                props + ":TreatWarningsAsErrors:true->false", props + ":parent-import:<unset>->missing"],
            Loosened(repository, basis).Where(row => row.Path == props).Select(row => row.Identifier).Order(StringComparer.Ordinal));
        repository.Write(props, """
            <Project>
              <Import Project="$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))" />
              <PropertyGroup>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
              </PropertyGroup>
            </Project>
            """);
        Assert.Empty(Loosened(repository, basis).Where(row => row.Path == props));
    }
}
