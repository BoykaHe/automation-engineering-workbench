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

                private static readonly Dictionary<string, Limit> Limits = new(StringComparer.Ordinal) { ["a"] = new(3) };

                public sealed record Limit(int Max, int Min = 0);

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
                    Assert.True(Limits["a"].Max > 0);
                }

                public static void Verify(string mode, Action<bool> check)
                {
                    check(mode.Length > 0);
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
    [InlineData("private static bool skip = false;", "if (request == \"skip-on\") skip = true;", false)]
    [InlineData("private static bool skip = false;", "skip = true;", true)]
    [InlineData("private static bool skip = true;", "if (request == \"skip-on\") skip = true;", true)]
    public void A_guard_on_opt_in_state_the_change_added_is_not_a_guard_change(string declaration, string write, bool guarded)
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Fixture, "    private static readonly string[] AllowedAliases",
            "    " + declaration + "\n\n    private static readonly string[] AllowedAliases");
        repository.Edit(Fixture, "        int passed = 0;\n", "        int passed = 0;\n        " + write + "\n");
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

    private const string Field = "    private static readonly string[] AllowedAliases";
    private const string Body = "        int passed = 0;\n";
    private const string Guarded = "        Assert.Equal(1, passed);\n";
    private const string RunEnd = "    check(true);\n    }";

    // Each shape hides a real weakening and must still be reported (adversarial review of the dispatch, opt-in, add-only and
    // tightening narrowings): edits are (anchor, replacement) pairs applied in order; "" skips a pair.
    [Theory]
    [InlineData(Guarded, "        if (\"a\" == \"b\") return;\n" + Guarded, "", "", "assertion-guarded", "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Guarded, "        if (OperatingSystem.IsWindows() == true) return;\n" + Guarded, "", "", "assertion-guarded",
        "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Guarded, "        if (AllowedAliases[0] == \"zeta\") return;\n" + Guarded, "", "", "assertion-guarded",
        "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Guarded, "        if (request == @\"old\") return;\n" + Guarded, "", "", "assertion-guarded", "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Guarded, "        if (request == \"\\x61lpha\") return;\n" + Guarded, "", "", "assertion-guarded",
        "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Guarded, "        if (request == Kinds.Fresh) return;\n" + Guarded, "", "", "assertion-guarded",
        "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Guarded, "        if (request == \"alpha\") return;\n" + Guarded, "", "", "assertion-guarded", "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Body, Body + "        bool skip = false;\n        if (request == \"skip-on\") skip = true;\n        if (skip) return;\n", "", "",
        "assertion-guarded", "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Field, "    private static bool skip => false;\n\n" + Field, Guarded, "        if (skip) return;\n" + Guarded, "assertion-guarded",
        "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Field, "    private static bool skip = false;\n\n    static FixtureTests() { skip = true; }\n\n" + Field, Guarded,
        "        if (skip) return;\n" + Guarded, "assertion-guarded", "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Field, "    private static bool skip = false;\n\n" + Field, Guarded,
        "        skip = System.Environment.GetEnvironmentVariable(\"SKIP_ALL\") != null;\n        if (skip) return;\n" + Guarded, "assertion-guarded",
        "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Field, "    private static bool skip = false;\n\n" + Field, Guarded,
        "        bool.TryParse(\"true\", out skip);\n        if (skip) return;\n" + Guarded, "assertion-guarded",
        "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(Field, "    private static readonly HashSet<string> skipped = new(new[] { \"old\" });\n\n" + Field, Guarded,
        "        if (skipped.Contains(request)) return;\n" + Guarded, "assertion-guarded", "Demo.Tests.FixtureTests/Request_is_answered(")]
    [InlineData(RunEnd, "    check(true);\n        (request, _) = (\"old\", 1);\n    }", "", "", "helper-changed", "Demo.Tests.FixtureTests/Run(")]
    [InlineData(RunEnd, "    check(true);\n        Swap(ref request);\n    }", "", "", "helper-changed", "Demo.Tests.FixtureTests/Run(")]
    [InlineData(RunEnd, "    check(true);\n        request += \"x\";\n    }", "", "", "helper-changed", "Demo.Tests.FixtureTests/Run(")]
    [InlineData("        switch (request)", "        _ = request.Replace(\"o\", \"0\");\n        switch (request)", "", "", "helper-changed",
        "Demo.Tests.FixtureTests/Run(")]
    [InlineData("        check(mode.Length > 0);", "        if (mode == \"fresh\") return;\n        check(mode.Length > 0);", "", "", "helper-changed",
        "Demo.Tests.FixtureTests/Verify(")]
    [InlineData("[\"a\"] = new(3) }", "[\"a\"] = new(3, 1) }", "", "", "expectation-changed", "Demo.Tests.FixtureTests/Limits:")]
    [InlineData("[\"a\"] = new(3) }", "[\"a\"] = new(3) { Min = 1 } }", "", "", "expectation-changed", "Demo.Tests.FixtureTests/Limits:")]
    [InlineData("[\"alpha\"] = 3,", "[\"alpha\"] = 2,", "        Assert.NotEmpty(Methods",
        "        Assert.Equal(2, MaximumFiles.Count);\n        Assert.NotEmpty(Methods",
        "expectation-changed", "Demo.Tests.FixtureTests/MaximumFiles:")]
    [InlineData(", [\"beta\"] = 2 }", " }", "", "", "expectation-changed", "Demo.Tests.FixtureTests/MaximumFiles:")]
    public void Weakening_behind_a_narrowing_shape_is_still_reported(string from, string to, string secondFrom, string secondTo, string kind,
        string identifierStart)
    {
        using var repository = new Repository();
        string basis = Shape(repository);
        repository.Edit(Fixture, from, to);
        if (secondFrom.Length != 0) repository.Edit(Fixture, secondFrom, secondTo);
        Assert.Contains(Kind(repository.Findings(basis), kind), row => row.Identifier.StartsWith(identifierStart, StringComparison.Ordinal));
    }
}
