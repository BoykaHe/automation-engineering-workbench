using TiaMcp.ReleaseTool;
using Xunit;
using Finding = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Finding;
using Repository = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Repository;

namespace TiaMcp.ReleaseTool.Tests;

// check-loosening against synthetic Git histories: test attributes, theory runners and test attribute sets that decide whether
// a test runs (dynamic skips outside test methods).
[Trait("Category", "StaticChecks")]
public sealed class CheckLooseningFrameworkTests
{
    private const string Attributes = "tests/Shared/WindowsPipeFactAttribute.cs";
    private const string Runner = "tests/Shared/CheckTheory.cs";
    private const string Pipes = "tests/Pipes/PipeSecurityTests.cs";

    private static Finding[] Kind(Finding[] findings, string kind) => findings.Where(row => row.Kind == kind).ToArray();

    private static string Shape(Repository repository)
    {
        repository.Write(Attributes, """
            using Xunit;

            namespace Demo.Tests;

            public sealed class WindowsPipeFactAttribute : FactAttribute
            {
                public WindowsPipeFactAttribute()
                {
                    if (!OperatingSystem.IsWindows()) Skip = "Named pipe security is Windows only.";
                }
            }
            """);
        repository.Write(Runner, """
            using Xunit.Sdk;

            namespace Demo.Tests;

            public sealed class CheckTheoryRunner : XunitTheoryTestCaseRunner
            {
                public string? Reason(string? rowReason, string? skipReason)
                {
                    skipReason = rowReason ?? skipReason;
                    return skipReason;
                }
            }
            """);
        repository.Write(Pipes, """
            using Xunit;

            namespace Demo.Tests;

            public sealed class PipeSecurityTests
            {
                [WindowsPipeFact]
                public void Pipe_denies_other_users() => Assert.True(Denies());

                [Fact]
                public void Pipe_name_is_scoped() => Assert.True(Denies());

                private static bool Denies() => true;
            }
            """);
        return repository.Commit("Base");
    }

    [Fact]
    public void An_unconditional_skip_in_a_test_attribute_is_found()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Attributes, "if (!OperatingSystem.IsWindows()) Skip", "Skip");
        var finding = Assert.Single(Kind(repository.Findings(basis), "test-framework-changed"));
        Assert.Equal(Attributes, finding.Path);
        Assert.StartsWith("Demo.Tests.WindowsPipeFactAttribute:", finding.Identifier, StringComparison.Ordinal);
    }

    [Fact]
    public void A_changed_skip_reason_line_in_a_theory_runner_is_found()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Runner, "skipReason = rowReason ?? skipReason;", "skipReason = skipReason ?? \"skipped\";");
        Assert.Contains(Kind(repository.Findings(basis), "test-framework-changed"),
            row => row.Path == Runner && row.Identifier.StartsWith("Demo.Tests.CheckTheoryRunner:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_fact_turned_into_a_custom_test_attribute_is_found_and_an_unchanged_attribute_is_not()
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Pipes, "    [Fact]\n    public void Pipe_name_is_scoped() => Assert.True(Denies());",
            "    [Fact]\n    public void Pipe_name_is_scoped() => Assert.True(Denies() && true);");
        Assert.Empty(Kind(repository.Findings(basis), "test-framework-changed"));
        repository.Edit(Pipes, "    [Fact]\n", "    [WindowsPipeFact]\n");
        Assert.Contains(new Finding(Pipes, "test-framework-changed", "Demo.Tests.PipeSecurityTests/Pipe_name_is_scoped( ):Fact->WindowsPipeFact"),
            repository.Findings(basis));
    }
}
