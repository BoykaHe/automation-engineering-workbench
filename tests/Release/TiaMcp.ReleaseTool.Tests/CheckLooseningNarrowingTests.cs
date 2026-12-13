using TiaMcp.ReleaseTool;
using Xunit;
using Finding = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Finding;
using Repository = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Repository;

namespace TiaMcp.ReleaseTool.Tests;

// check-loosening against synthetic Git histories: changes that only add statements, arms or elements, guards on opt-in state
// the change added, a Fact turned into a Theory that keeps the old case, and tightened allow-lists and maxima are not reported;
// the same shapes with a removed or changed part still are.
[Trait("Category", "StaticChecks")]
public sealed class CheckLooseningNarrowingTests
{
    private const string Fixture = "tests/Narrow/FixtureTests.cs";

    private static Finding[] Kind(Finding[] findings, string kind) => findings.Where(row => row.Kind == kind).ToArray();

    private static string Shape(Repository repository)
    {
        repository.Write(Fixture, """
            using Xunit;

            namespace Demo.Tests;

            public sealed class FixtureTests
            {
                private static readonly string[] AllowedAliases = ["alpha", "beta"];

                private static readonly Dictionary<string, int> MaximumFiles = new(StringComparer.Ordinal) { ["alpha"] = 3, ["beta"] = 2 };

                private static readonly Dictionary<string, string[]> Methods = new(StringComparer.Ordinal) { ["One"] = new[] { "a", "b" } };

                [Theory, InlineData("old")]
                public void Request_is_answered(string request)
                {
                    int passed = 0;
                    void check(bool ok) { if (ok) passed++; }
                    Run(request, check);
                    Assert.Equal(1, passed);
                    Assert.Equal(AllowedAliases, Found());
                    Assert.True(Found().Length <= MaximumFiles["alpha"]);
                    Assert.NotEmpty(Methods["One"]);
                }

                [Fact]
                public void Junction_is_refused() => Assert.Equal("linked", Place("linked"));

                private static void Run(string request, Action<bool> check)
                {
                    switch (request)
                    {
                        case "old":
                            check(request.Length == 3);
                            break;
                    }
                    check(true);
                }

                private static string[] Found() => ["alpha", "beta"];

                private static string Place(string place) => place;
            }
            """);
        return repository.Commit("Base");
    }

    [Theory]
    [InlineData("    check(true);\n    }", "    check(true);\n        check(request != null);\n    }", false)]
    [InlineData("            break;\n        }",
        "            break;\n            case \"new\":\n                check(true);\n                break;\n        }", false)]
    [InlineData("    check(true);\n    }", "    check(false);\n    }", true)]
    [InlineData("    check(true);\n    }", "    if (request == \"old\") return;\n        check(true);\n    }", true)]
    [InlineData("            break;\n        }", "            break;\n            default:\n                return;\n        }", true)]
    public void A_helper_that_only_gains_statements_or_arms_is_not_changed(string from, string to, bool changed)
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Fixture, from, to);
        Assert.Equal(changed, Kind(repository.Findings(basis), "helper-changed").Any(row =>
            row.Identifier.StartsWith("Demo.Tests.FixtureTests/Run(", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("new[] { \"a\", \"b\" }", "new[] { \"a\", \"b\", \"c\" }", false)]
    [InlineData("new[] { \"a\", \"b\" }", "new[] { \"a\", \"c\" }", true)]
    [InlineData("[\"alpha\", \"beta\"];", "[\"alpha\"];", false)]
    [InlineData("[\"alpha\"] = 3, [\"beta\"] = 2", "[\"alpha\"] = 2, [\"beta\"] = 2", false)]
    [InlineData("[\"alpha\"] = 3, [\"beta\"] = 2", "[\"alpha\"] = 4, [\"beta\"] = 2", true)]
    public void Grown_collections_and_tightened_allow_lists_and_maxima_are_not_expectation_changes(string from, string to, bool changed)
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Fixture, from, to);
        Assert.Equal(changed, Kind(repository.Findings(basis), "expectation-changed").Length != 0);
    }

    [Theory]
    [InlineData("bool skip = false;", "if (request == \"skip-on\") skip = true;", false)]
    [InlineData("bool skip = false;", "skip = true;", true)]
    [InlineData("bool skip = true;", "if (request == \"skip-on\") skip = true;", true)]
    public void A_guard_on_opt_in_state_the_change_added_is_not_a_guard_change(string declaration, string write, bool guarded)
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Fixture, "        int passed = 0;\n", "        int passed = 0;\n        " + declaration + "\n        " + write + "\n");
        repository.Edit(Fixture, "        Assert.Equal(1, passed);\n", "        if (skip) return;\n        Assert.Equal(1, passed);\n");
        Assert.Equal(guarded, Kind(repository.Findings(basis), "assertion-guarded").Any(row =>
            row.Identifier.StartsWith("Demo.Tests.FixtureTests/Request_is_answered(", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("[InlineData(\"linked\")]\n    [InlineData(\"objects/linked\")]", false)]
    [InlineData("[InlineData(\"objects/linked\")]", true)]
    public void A_fact_turned_into_a_theory_that_keeps_the_old_case_is_not_a_framework_change(string rows, bool changed)
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Fixture, "    [Fact]\n    public void Junction_is_refused() => Assert.Equal(\"linked\", Place(\"linked\"));",
            "    [Theory]\n    " + rows + "\n    public void Junction_is_refused(string place) => Assert.Equal(\"linked\", Place(place));");
        Assert.Equal(changed, Kind(repository.Findings(basis), "test-framework-changed").Length != 0);
    }
}
