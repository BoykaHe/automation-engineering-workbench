using TiaMcp.ReleaseTool;
using Xunit;
using Finding = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Finding;
using Repository = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Repository;

namespace TiaMcp.ReleaseTool.Tests;

// check-loosening against synthetic Git histories: expectation data in initializers, check-program exit expressions and test
// data files moved out of tests/ while edited.
[Trait("Category", "StaticChecks")]
public sealed class CheckLooseningDataTests
{
    private const string Baselines = "tests/Approval/CatalogApprovalBaselines.cs";
    private const string Program = "src/Adapters/build/Test-WorkerIsolation.cs";

    private static Finding[] Kind(Finding[] findings, string kind) => findings.Where(row => row.Kind == kind).ToArray();

    private static string BaselineShape(Repository repository)
    {
        repository.Write(Baselines, """
            namespace Demo.Tests;

            internal static class CatalogApprovalBaselines
            {
                internal sealed record Measurement(int DeniedPairs, int EditorPairs, double ExecutionSeconds);

                // Timings are informational only.
                internal static readonly Dictionary<string, Measurement> Releases = new(StringComparer.Ordinal) {
                    ["14sp1"] = new(213, 0, 11.56),
                    ["21"] = new(734, 1, 35.48),
                };

                internal static readonly string[] NoWritePairs = [
                    "DeletePlcExternalSource/(default)", "ManagePlcExternalSources/delete"
                ];

                internal const double Tolerance = 1e-6;

                internal static Dictionary<string, string> PreCardRefusals(string release)
                {
                    const string All = "14sp1 21";
                    var expected = new Dictionary<string, string>(StringComparer.Ordinal);
                    void Expect(string releases, string reason, params string[] pairs)
                    {
                        if (!releases.Split(' ').Contains(release, StringComparer.Ordinal)) return;
                        foreach (string pair in pairs) expected.Add(pair, reason);
                    }

                    Expect(All, "PRECONDITION_FAILED: replan.", "ApplyGenerationPlan/(default)");
                    return expected;
                }
            }
            """);
        repository.Write("tests/Approval/CatalogApprovalSafetyTests.cs", """
            using Xunit;

            namespace Demo.Tests;

            public sealed class CatalogApprovalSafetyTests
            {
                [Theory, InlineData("14sp1"), InlineData("21")]
                public void Cards_cover_the_denied_pairs(string release)
                {
                    var measured = CatalogApprovalBaselines.Releases[release];
                    int cards = Cards(release);
                    Assert.True(cards >= measured.DeniedPairs, release);
                    Assert.Equal(CatalogApprovalBaselines.PreCardRefusals(release), Refused(release));
                    AssertNoWritePairs(Refused(release).Keys);
                    Assert.InRange(Seconds(release), 0, CatalogApprovalBaselines.Tolerance);
                }

                private static int Cards(string release) => 1000;

                private static double Seconds(string release) => 0;

                private static Dictionary<string, string> Refused(string release) => new() { [release] = release };

                internal static void AssertNoWritePairs(IEnumerable<string> actual) =>
                    Assert.Equal(CatalogApprovalBaselines.NoWritePairs.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
            }
            """);
        return repository.Commit("Base");
    }

    [Theory]
    [InlineData("[\"14sp1\"] = new(213, 0, 11.56),", "[\"14sp1\"] = new(150, 0, 11.56),", "Demo.Tests.CatalogApprovalBaselines/Releases:")]
    [InlineData("\"DeletePlcExternalSource/(default)\", ", "", "Demo.Tests.CatalogApprovalBaselines/NoWritePairs:")]
    [InlineData("const string All = \"14sp1 21\";", "const string All = \"21\";",
        "Demo.Tests.CatalogApprovalBaselines/PreCardRefusals( string release )/All:")]
    [InlineData("Tolerance = 1e-6;", "Tolerance = 1e3;", "Demo.Tests.CatalogApprovalBaselines/Tolerance:")]
    public void A_lowered_removed_or_shortened_expectation_is_found(string from, string to, string identifierStart)
    {
        using var repository = new Repository();
        string basis = BaselineShape(repository);
        repository.Edit(Baselines, from, to);
        var finding = Assert.Single(Kind(repository.Findings(basis), "expectation-changed"));
        Assert.Equal(Baselines, finding.Path);
        Assert.StartsWith(identifierStart, finding.Identifier, StringComparison.Ordinal);
    }

    [Fact]
    public void An_added_release_and_a_comment_edit_are_not_expectation_changes()
    {
        using var repository = new Repository();
        string basis = BaselineShape(repository);
        repository.Edit(Baselines, "        [\"21\"] = new(734, 1, 35.48),\n",
            "        [\"21\"] = new(734, 1, 35.48),\n        [\"21.1\"] = new(740, 1, 36.00),\n");
        repository.Edit(Baselines, "// Timings are informational only.", "// Timings are informational only; counts are floors.");
        Assert.Empty(Kind(repository.Findings(basis), "expectation-changed"));
    }

    [Fact]
    public void A_same_named_literal_field_of_another_type_is_not_an_expectation()
    {
        using var repository = new Repository();
        repository.Write("tests/Worker/WorkerOperations.cs",
            "namespace Demo;\n\ninternal static class WorkerOperations\n{\n    internal static readonly string Engine = \"engine-a\";\n}\n");
        repository.Write("tests/Worker/WorkerTests.cs", """
            using Xunit;

            namespace Demo.Tests;

            public sealed class WorkerTests
            {
                private static string Engine => "engine-a";

                [Fact]
                public void Engine_is_named() => Assert.Equal("engine-a", Engine);
            }
            """);
        string basis = repository.Commit("Base");
        repository.Edit("tests/Worker/WorkerOperations.cs", "\"engine-a\"", "\"engine-b\"");
        Assert.Empty(Kind(repository.Findings(basis), "expectation-changed"));
    }

    private static string ProgramShape(Repository repository)
    {
        repository.Write(Program, """
            int passed = 0, failed = 0;
            Record("first", Run("first"));
            Record("second", Run("second"));
            Console.WriteLine($"{passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;

            void Record(string name, bool ok)
            {
                if (ok) passed++; else failed++;
                Console.WriteLine(name + ": " + ok);
            }

            static bool Run(string name) => name.Length > 0;
            """);
        return repository.Commit("Base");
    }

    [Fact]
    public void A_weakened_check_program_exit_expression_is_found()
    {
        using var repository = new Repository();
        string basis = ProgramShape(repository);
        repository.Edit(Program, "return failed == 0 ? 0 : 1;", "return failed == 0 ? 0 : 0;");
        var finding = Assert.Single(Kind(repository.Findings(basis), "check-exit-changed"));
        Assert.Equal(Program, finding.Path);
        Assert.StartsWith("exit:", finding.Identifier, StringComparison.Ordinal);
    }

    [Fact]
    public void A_widened_record_condition_changes_the_record_helper()
    {
        using var repository = new Repository();
        string basis = ProgramShape(repository);
        repository.Edit(Program, "if (ok) passed++;", "if (ok || name.StartsWith(\"x\")) passed++;");
        var findings = repository.Findings(basis);
        Assert.Contains(findings, row => row.Path == Program && row.Kind == "helper-changed" &&
            row.Identifier.StartsWith("<top-level>/Record:", StringComparison.Ordinal));
        Assert.Empty(Kind(findings, "check-exit-changed"));
    }

    [Fact]
    public void A_test_data_file_moved_out_of_tests_while_edited_is_found_and_a_pure_move_is_not()
    {
        using var repository = new Repository();
        string rows = string.Concat(Enumerable.Range(1, 12).Select(row => "rung " + row + ": contact, coil\n"));
        repository.Write("tests/X/data.txt", rows + "rungs: 3\n");
        repository.Write("tests/X/same.txt", rows + "rungs: 4\n");
        string basis = repository.Commit("Base");
        Directory.CreateDirectory(Path.Combine(repository.Root, "docs"));
        repository.Git("mv", "tests/X/data.txt", "docs/data.txt");
        repository.Git("mv", "tests/X/same.txt", "docs/same.txt");
        repository.Write("docs/data.txt", rows + "rungs: 2\n");
        var findings = Kind(repository.Findings(basis), "fixture-changed");
        Assert.Equal(["tests/X/data.txt"], findings.Select(row => row.Path));
    }
}
