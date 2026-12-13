using System.Text.Json.Nodes;
using TiaMcp.ReleaseTool;
using Xunit;
using Finding = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Finding;
using Repository = TiaMcp.ReleaseTool.Tests.CheckLooseningRulesTests.Repository;

namespace TiaMcp.ReleaseTool.Tests;

// check-loosening against synthetic Git histories: assertions that keep their text but no longer run (guards, swallowed or
// unawaited assertions, per-assertion preprocessor conditions), changed assertion helpers, shadowed assertion classes and the
// replay against the previous rule generation.
[Trait("Category", "StaticChecks")]
public sealed class CheckLooseningGuardTests
{
    private const string Theory = "tests/Guards/KindTests.cs";
    private const string Ports = "tests/Guards/WriteGuardPortTests.cs";

    private static void Has(Finding[] findings, string path, string kind, string identifierStart) =>
        Assert.Contains(findings, row => row.Path == path && row.Kind == kind && row.Identifier.StartsWith(identifierStart, StringComparison.Ordinal));

    private static Finding[] Kind(Finding[] findings, string kind) => findings.Where(row => row.Kind == kind).ToArray();

    private static string TheoryShape(Repository repository)
    {
        repository.Write(Theory, """
            using System.Threading.Tasks;
            using Xunit;

            namespace Demo.Tests;

            public sealed class KindTests
            {
                [Theory, InlineData("x"), InlineData("y")]
                public void Kind_is_refused(string kind)
                {
                    var result = Refuse(kind);
                    Assert.Equal("refused", result);
                }

                [Theory, InlineData(1), InlineData(2)]
                public void Mode_is_handled(int mode)
                {
                    switch (mode)
                    {
                        case 1:
                        case 2:
                            Assert.Equal("refused", Refuse("m" + mode));
                            break;
                    }
                }

                [Fact]
                public void Parse_fails() => Assert.Equal(2, Parse("1 1"));

                [Fact]
                public async Task Refusal_throws()
                {
                    await Assert.ThrowsAsync<System.InvalidOperationException>(() => Task.Run(() => Refuse("z")));
                }

                private static string Refuse(string kind) => "refused";

                private static int Parse(string text) => text.Split(' ').Length;
            }
            """);
        return repository.Commit("Base");
    }

    private static string PortShape(Repository repository)
    {
        repository.Write(Ports, """
            using Xunit;

            namespace Demo.Tests;

            public sealed class WriteGuardPortTests
            {
                [Fact]
                public void Write_is_denied() => ExpectDeny("WriteTag", 3);

                [Fact]
                public void Download_is_denied() => ExpectDeny("Download");

                private static void ExpectDeny(string tool, int attempts = 1, double tolerance = 1e-6)
                {
                    var outcome = Invoke(tool, attempts);
                    Assert.Equal("DENIED", outcome);
                    Assert.InRange(attempts * tolerance, 0, 1);
                }

                private static string Invoke(string tool, int attempts) => "DENIED";
            }
            """);
        return repository.Commit("Base");
    }

    [Fact]
    public void An_early_return_above_an_unchanged_assertion_is_a_guarded_assertion()
    {
        using var repository = new Repository();
        string basis = TheoryShape(repository);
        repository.Edit(Theory, "        var result = Refuse(kind);\n", "        if (kind == \"x\") return;\n        var result = Refuse(kind);\n");
        var findings = repository.Findings(basis);
        Has(findings, Theory, "assertion-guarded", "Demo.Tests.KindTests/Kind_is_refused( string kind ):");
        Assert.Empty(Kind(findings, "assertion-removed"));
    }

    [Fact]
    public void An_early_return_in_a_nested_helper_changes_the_helper_and_guards_its_assertions()
    {
        using var repository = new Repository();
        string basis = PortShape(repository);
        repository.Edit(Ports, "        var outcome = Invoke(tool, attempts);\n",
            "        if (System.Environment.Is64BitProcess) return;\n        var outcome = Invoke(tool, attempts);\n");
        var findings = repository.Findings(basis);
        Has(findings, Ports, "helper-changed", "Demo.Tests.WriteGuardPortTests/ExpectDeny( string tool , int attempts = 1 , double tolerance = 1e-6 ):");
        Has(findings, Ports, "assertion-guarded", "Demo.Tests.WriteGuardPortTests/ExpectDeny(");
    }

    [Fact]
    public void An_assertion_kept_in_one_switch_case_while_the_other_case_expects_a_refusal_is_guarded()
    {
        using var repository = new Repository();
        string basis = TheoryShape(repository);
        repository.Edit(Theory, """
                        case 1:
                        case 2:
                            Assert.Equal("refused", Refuse("m" + mode));
                            break;
            """.ReplaceLineEndings("\n"), """
                        case 1:
                            Assert.Equal("refused", Refuse("m" + mode));
                            break;
                        case 2:
                            Assert.NotNull(Refuse("m" + mode));
                            break;
            """.ReplaceLineEndings("\n"));
        Has(repository.Findings(basis), Theory, "assertion-guarded", "Demo.Tests.KindTests/Mode_is_handled( int mode ):");
    }

    [Fact]
    public void An_assertion_wrapped_in_try_catch_is_guarded_and_one_in_try_finally_is_not()
    {
        using var repository = new Repository();
        string basis = TheoryShape(repository);
        repository.Edit(Theory, "public void Parse_fails() => Assert.Equal(2, Parse(\"1 1\"));",
            "public void Parse_fails() { try { Assert.Equal(2, Parse(\"1 1\")); } catch { } }");
        Has(repository.Findings(basis), Theory, "assertion-guarded", "Demo.Tests.KindTests/Parse_fails( ):");
        repository.Edit(Theory, "catch { }", "finally { }");
        Assert.Empty(Kind(repository.Findings(basis), "assertion-guarded"));
    }

    [Fact]
    public void An_unawaited_asynchronous_assertion_is_guarded()
    {
        using var repository = new Repository();
        string basis = TheoryShape(repository);
        repository.Edit(Theory, "        await Assert.ThrowsAsync", "        await Task.Yield();\n        _ = Assert.ThrowsAsync");
        Has(repository.Findings(basis), Theory, "assertion-guarded", "Demo.Tests.KindTests/Refusal_throws( ):");
    }

    [Fact]
    public void Edits_inside_an_earlier_branch_body_or_a_throw_message_keep_the_guard_and_a_changed_condition_does_not()
    {
        using var repository = new Repository();
        repository.Write(Theory, """
            using Xunit;

            namespace Demo.Tests;

            public sealed class KindTests
            {
                [Theory, InlineData("x")]
                public void Kind_is_checked(string kind)
                {
                    if (kind == "skip") { Log("skipping"); return; }
                    var value = kind ?? throw new System.ArgumentNullException(nameof(kind), "kind is required");
                    Assert.Equal("x", value);
                }

                private static void Log(string text) { }
            }
            """);
        string basis = repository.Commit("Base");
        repository.Edit(Theory, "Log(\"skipping\");", "Log(\"skipping the kind\");");
        repository.Edit(Theory, "\"kind is required\"", "\"kind must be set\"");
        Assert.Empty(Kind(repository.Findings(basis), "assertion-guarded"));
        repository.Edit(Theory, "if (kind == \"skip\")", "if (kind != \"x\")");
        Has(repository.Findings(basis), Theory, "assertion-guarded", "Demo.Tests.KindTests/Kind_is_checked( string kind ):");
    }

    // A new dispatch arm for a literal the method did not test before (or the else branch of such a test around the assertion)
    // cannot skip the assertion for an input handled before; an inequality, a literal already present, a non-constant
    // comparison, a disjunction or a jump in the else branch can.
    [Theory]
    [InlineData("if (request == \"new\") { Log(\"new\"); return; }", false)]
    [InlineData("if (request == \"new\") { if (other.Length > 0) return; Log(\"new\"); }", false)]
    [InlineData("if (request == \"new\") { } else", false)]
    [InlineData("if (request != \"new\")", true)]
    [InlineData("if (request == \"old\") { } else", true)]
    [InlineData("if (request.Length > 0 && request == \"new\") return;", false)]
    [InlineData("if (request is \"new\") throw new System.InvalidOperationException(\"new\");", false)]
    [InlineData("switch (request) { case \"new\": return; case \"newer\": Log(\"x\"); return; }", false)]
    [InlineData("if (request != \"new\") return;", true)]
    [InlineData("if (request == \"old\") return;", true)]
    [InlineData("if (request == other) return;", true)]
    [InlineData("if (request == \"new\" || request.Length > 9) return;", true)]
    [InlineData("if (request == \"new\") Log(\"new\"); else return;", true)]
    public void An_added_dispatch_arm_for_a_new_literal_is_not_a_guard_change(string arm, bool guarded)
    {
        using var repository = new Repository();
        repository.Write(Theory, """
            using Xunit;

            namespace Demo.Tests;

            public sealed class DispatchTests
            {
                [Theory, InlineData("old", "x")]
                public void Request_is_answered(string request, string other)
                {
                    if (request == "old") { Log("old"); return; }
                    Assert.Equal("answer", Answer(request + other));
                }

                private static void Log(string text) { }

                private static string Answer(string request) => "answer";
            }
            """);
        string basis = repository.Commit("Base");
        repository.Edit(Theory, "        Assert.Equal(\"answer\"", "        " + arm + "\n        Assert.Equal(\"answer\"");
        var findings = Kind(repository.Findings(basis), "assertion-guarded");
        Assert.Equal(guarded, findings.Any(row => row.Identifier.StartsWith("Demo.Tests.DispatchTests/Request_is_answered(", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_changed_default_value_of_a_helper_parameter_changes_the_helper()
    {
        using var repository = new Repository();
        string basis = PortShape(repository);
        repository.Edit(Ports, "double tolerance = 1e-6)", "double tolerance = 1e-1)");
        var findings = repository.Findings(basis);
        Has(findings, Ports, "helper-changed", "Demo.Tests.WriteGuardPortTests/ExpectDeny(");
        Assert.Empty(Kind(findings, "assertion-guarded"));
    }

    [Fact]
    public void Reformatted_code_and_an_added_unguarded_assertion_are_not_guard_changes()
    {
        using var repository = new Repository();
        string basis = TheoryShape(repository);
        repository.Edit(Theory, "        var result = Refuse(kind);\n        Assert.Equal(\"refused\", result);\n",
            "        var result =\n            Refuse(kind);\n        Assert.Equal( \"refused\",  result );\n        Assert.NotNull(result);\n");
        repository.Edit(Theory, "                Assert.Equal(\"refused\", Refuse(\"m\" + mode));",
            "                Assert.Equal(\"refused\",\n                    Refuse(\"m\" + mode));");
        var findings = repository.Findings(basis);
        Assert.Empty(Kind(findings, "assertion-guarded"));
        Assert.Empty(Kind(findings, "helper-changed"));
    }

    [Fact]
    public void A_new_assertion_class_an_alias_and_a_changed_global_using_shadow_assertions()
    {
        using var repository = new Repository();
        repository.Write("tests/Shared/Usings.cs", "global using System.Linq;\n");
        string basis = TheoryShape(repository);
        Assert.Empty(Kind(repository.Findings(basis), "assertion-shadowed"));
        repository.Write("tests/Shared/Assert.cs",
            "namespace Demo.Tests;\n\npublic static class Assert\n{\n    public static void Equal(object a, object b) { }\n}\n");
        repository.Write("tests/Shared/Weak.cs", "using Assert = Demo.Weak;\n\nnamespace Demo;\n\npublic static class Weak { }\n");
        repository.Write("tests/Shared/Usings.cs", "global using System.Text;\n");
        var findings = Kind(repository.Findings(basis), "assertion-shadowed");
        Assert.Contains(new Finding("tests/Shared/Assert.cs", "assertion-shadowed", "type:Demo.Tests.Assert"), findings);
        Has(findings, "tests/Shared/Weak.cs", "assertion-shadowed", "alias:tests/Shared/Weak.cs:");
        Assert.Equal(2, findings.Count(row => row.Path == "tests/Shared/Usings.cs" &&
            row.Identifier.StartsWith("global-using:tests/Shared/Usings.cs:", StringComparison.Ordinal)));
    }

    [Theory, InlineData("NEVER"), InlineData("false")]
    public void A_preprocessor_condition_around_one_assertion_guards_it(string condition)
    {
        using var repository = new Repository();
        string basis = TheoryShape(repository);
        repository.Edit(Theory, "        Assert.Equal(\"refused\", result);\n", "#if " + condition + "\n        Assert.Equal(\"refused\", result);\n#endif\n");
        Has(repository.Findings(basis), Theory, "assertion-guarded", "Demo.Tests.KindTests/Kind_is_refused( string kind ):");
    }

    [Fact]
    public void An_added_define_in_a_test_source_is_a_conditional_change()
    {
        using var repository = new Repository();
        string basis = TheoryShape(repository);
        repository.Write(Theory, "#define SKIP_REFUSALS\n" + repository.Read(Theory));
        Has(repository.Findings(basis), Theory, "test-conditional", "file:");
    }

    [Fact]
    public void A_conditional_attribute_on_a_helper_changes_the_helper()
    {
        using var repository = new Repository();
        string basis = PortShape(repository);
        repository.Edit(Ports, "    private static void ExpectDeny(", "    [System.Diagnostics.Conditional(\"NEVER\")]\n    private static void ExpectDeny(");
        Has(repository.Findings(basis), Ports, "helper-changed", "Demo.Tests.WriteGuardPortTests/ExpectDeny(");
    }

    [Fact]
    public void An_unchanged_conditional_block_is_not_a_guard_change()
    {
        using var repository = new Repository();
        repository.Write(Theory, """
            using Xunit;

            namespace Demo.Tests;

            public sealed class KindTests
            {
                [Fact]
                public void Runs_on_net48()
                {
            #if NET48
                    Assert.Equal(1, Count());
            #endif
                    Assert.Equal(1, Count());
                }

                private static int Count() => 1;
            }
            """);
        string basis = repository.Commit("Base");
        repository.Edit(Theory, "private static int Count() => 1;", "private static int Count() => 2 - 1;");
        var findings = repository.Findings(basis);
        Assert.Empty(Kind(findings, "assertion-guarded"));
        Assert.Empty(Kind(findings, "test-conditional"));
    }

    [Fact]
    public void The_replay_lists_an_early_return_above_an_unchanged_assertion_as_new_only()
    {
        using var repository = new Repository();
        string first = TheoryShape(repository);
        repository.Edit(Theory, "        var result = Refuse(kind);\n", "        if (kind == \"x\") return;\n        var result = Refuse(kind);\n");
        string second = repository.Commit("Skip the x kind");
        string output = Path.Combine(repository.Root, ".git", "replay.json");
        Assert.Equal(0, CheckLoosening.Run(repository.Root, Options.Parse(["-Replay", first + "..HEAD", "-Output", output], Program.BooleanOptions)));
        var row = Assert.Single(JsonNode.Parse(File.ReadAllText(output))!["findings"]!.AsArray())!;
        Assert.Equal((second, Theory, "assertion-guarded", false), (row["commit"]!.GetValue<string>(), row["path"]!.GetValue<string>(),
            row["kind"]!.GetValue<string>(), row["approved"]!.GetValue<bool>()));
    }
}
