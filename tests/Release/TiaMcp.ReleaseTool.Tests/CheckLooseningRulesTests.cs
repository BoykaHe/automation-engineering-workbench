using System.Text.Json.Nodes;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

// check-loosening against synthetic Git histories shaped like the repository: assertion helpers, expectation builders and
// check programs, data providers in other files, custom test attributes, discoverability, preprocessor conditions, suite
// filters and the history replay.
[Trait("Category", "StaticChecks")]
public sealed class CheckLooseningRulesTests
{
    internal sealed record Finding(string Path, string Kind, string Identifier);

    internal sealed class Repository : IDisposable
    {
        private readonly StaticTree tree = new();

        internal Repository()
        {
            Git("init", "--quiet", "--initial-branch=master");
            Write(CheckChangeApprovals.RelativePath, """{"format":2,"tasks":[]}""" + "\n");
        }

        internal string Root => tree.Root;

        internal string Git(params string[] args)
        {
            var result = ReviewChangeSet.Git("git",
                ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "core.autocrlf=false", .. args], Root);
            ProcessRunner.RequireSuccess(result, "Loosening rules fixture");
            return result.StandardOutput.Trim();
        }

        internal void Write(string path, string text) => tree.Write(path, text);

        internal void Delete(string path) => File.Delete(Path.Combine(Root, path));

        internal string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

        internal void Edit(string path, string from, string to)
        {
            string text = Read(path);
            Assert.Contains(from, text, StringComparison.Ordinal);
            Write(path, text.Replace(from, to, StringComparison.Ordinal));
        }

        internal string Commit(string subject)
        {
            Git("add", "--all", "--", ".");
            Git("commit", "--quiet", "-m", subject);
            return Git("rev-parse", "HEAD");
        }

        // Scans the working tree against the base commit with the real command.
        internal Finding[] Findings(string basis)
        {
            string output = Path.Combine(Root, ".git", "check-loosening.json");
            CheckLoosening.Run(Root, Options.Parse(["-Base", basis, "-Output", output], Program.BooleanOptions));
            return JsonNode.Parse(File.ReadAllText(output))!["findings"]!.AsArray().Select(row => new Finding(
                row!["path"]!.GetValue<string>(), row["kind"]!.GetValue<string>(), row["identifier"]!.GetValue<string>())).ToArray();
        }

        public void Dispose()
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, ".git"), "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            tree.Dispose();
        }
    }

    private static void Has(Finding[] findings, string path, string kind, string identifierStart) =>
        Assert.Contains(findings, row => row.Path == path && row.Kind == kind && row.Identifier.StartsWith(identifierStart, StringComparison.Ordinal));

    private const string Baselines = "tests/Approval/CatalogApprovalBaselines.cs";

    private static string CatalogShape(Repository repository)
    {
        repository.Write(Baselines, """
            namespace Demo.Tests;

            internal static class CatalogApprovalBaselines
            {
                // Expected refusals per release.
                internal static Dictionary<string, string> PreCardRefusals(string release)
                {
                    const string All = "20 21";
                    var expected = new Dictionary<string, string>(StringComparer.Ordinal);
                    void Expect(string releases, string reason, params string[] pairs)
                    {
                        if (!releases.Split(' ').Contains(release, StringComparer.Ordinal)) return;
                        foreach (string pair in pairs) expected.Add(pair, reason);
                    }

                    Expect(All,
                        "PRECONDITION_FAILED: Plan is not in this MCP session; replan.",
                        "ApplyGenerationPlan/(default)");
                    Expect("20",
                        "UNSUPPORTED_CAPABILITY: BuildAndImportPlcArtifact.fb is unavailable on TIA V20.",
                        "BuildAndImportPlcArtifact/fb");
                    return expected;
                }
            }
            """);
        repository.Write("tests/Approval/CatalogApprovalSafetyTests.cs", """
            using Xunit;

            namespace Demo.Tests;

            public sealed class CatalogApprovalSafetyTests
            {
                [Theory, InlineData("20"), InlineData("21")]
                public void Pre_card_refusals_match(string release) =>
                    AssertRefusals(release, CatalogApprovalBaselines.PreCardRefusals(release), Refused(release));

                private static Dictionary<string, string> Refused(string release) => new() { [release] = release };

                private static void AssertRefusals(string release, Dictionary<string, string> expected, Dictionary<string, string> refused) =>
                    Assert.Equal(expected, refused);
            }
            """);
        return repository.Commit("Base");
    }

    [Fact]
    public void Deleting_an_Expect_row_of_an_expectation_builder_is_a_removed_assertion()
    {
        using var repository = new Repository();
        string basis = CatalogShape(repository);
        repository.Edit(Baselines, "// Expected refusals per release.", "// Expected refusals for each release.");
        Assert.Empty(repository.Findings(basis));
        repository.Edit(Baselines, """
                    Expect("20",
                        "UNSUPPORTED_CAPABILITY: BuildAndImportPlcArtifact.fb is unavailable on TIA V20.",
                        "BuildAndImportPlcArtifact/fb");

            """.ReplaceLineEndings("\n"), "");
        var findings = repository.Findings(basis);
        Assert.Equal([(Baselines, "assertion-removed"), (Baselines, "helper-changed")],
            findings.Select(row => (row.Path, row.Kind)).Order());
        var finding = findings.Single(row => row.Kind == "assertion-removed");
        Assert.Equal(new Finding(Baselines, "assertion-removed", finding.Identifier), finding);
        Assert.StartsWith("Demo.Tests.CatalogApprovalBaselines/PreCardRefusals( string release ):", finding.Identifier);
        Assert.StartsWith("Demo.Tests.CatalogApprovalBaselines/PreCardRefusals( string release ):",
            findings.Single(row => row.Kind == "helper-changed").Identifier);
    }

    [Fact]
    public void Deleting_a_call_to_a_nested_fixture_helper_is_a_removed_assertion()
    {
        using var repository = new Repository();
        const string path = "tests/Tools/WriteGuardPortTests.cs";
        repository.Write(path, """
            using Xunit;

            namespace Demo.Tests;

            public sealed class WriteGuardPortTests
            {
                [Fact]
                public void Write_tools_are_denied_without_approval()
                {
                    using var fixture = new GuardFixture();
                    fixture.ExpectDeny(fixture.Call("DeleteBlock"), "WRITE");
                    fixture.ExpectDeny(fixture.Call("MoveBlock"), "WRITE");
                }

                private sealed class GuardFixture : IDisposable
                {
                    public string Call(string name) => "{\"deny\":\"" + name + "\"}";
                    public void ExpectDeny(string output, string reasonPart)
                    {
                        Assert.NotEmpty(output);
                        Assert.Contains(reasonPart, output, StringComparison.OrdinalIgnoreCase);
                    }
                    public void Dispose() { }
                }
            }
            """);
        string basis = repository.Commit("Base");
        repository.Edit(path, "        fixture.ExpectDeny(fixture.Call(\"MoveBlock\"), \"WRITE\");\n", "");
        Has(repository.Findings(basis), path, "assertion-removed", "Demo.Tests.WriteGuardPortTests/Write_tools_are_denied_without_approval( ):");
    }

    [Fact]
    public void A_helper_in_an_unchanged_shared_file_counts_at_its_call_sites()
    {
        using var repository = new Repository();
        repository.Write("tests/Shared/Checks.cs", """
            using Xunit;

            namespace Demo.Tests.Shared;

            public static class Checks
            {
                public static void Near(double actual, double expected) => Assert.InRange(actual, expected - 0.5, expected + 0.5);
            }
            """);
        const string path = "tests/Timing/TimingTests.cs";
        repository.Write(path, """
            using Demo.Tests.Shared;
            using Xunit;

            namespace Demo.Tests.Timing;

            public sealed class TimingTests
            {
                [Fact]
                public void Durations_are_close()
                {
                    Checks.Near(Measure(1), 1);
                    Checks.Near(Measure(2), 2);
                }

                private static double Measure(int seconds) => seconds;
            }
            """);
        string basis = repository.Commit("Base");
        repository.Edit(path, "        Checks.Near(Measure(2), 2);\n", "");
        var finding = Assert.Single(repository.Findings(basis));
        Assert.Equal((path, "assertion-removed"), (finding.Path, finding.Kind));
    }

    private const string Isolation = "src/Adapters/build/Test-WorkerIsolation.cs";

    private static string WorkerIsolationShape(Repository repository)
    {
        repository.Write(Isolation, """
            #!/usr/bin/env dotnet
            // Check release-specific worker adapter selection.
            using System.Text;

            var passed = 0;
            var failed = 0;

            Record("selection-21", Run("selection").Length > 0, 0);

            var cases = new (string Name, string[] Args, string Expected)[]
            {
                ("missing-key", new[] { "-p:TargetFramework=net48" }, "exact release adapters"),
                ("wrong-framework", new[] { "-p:TiaReleaseKey=20", "-p:TargetFramework=net461" }, "framework mismatch"),
                ("glob-sources", new[] { "-p:TiaReleaseKey=20", "-p:EnableDefaultCompileItems=true" }, "explicit allowlist")
            };
            foreach (var test in cases)
            {
                var output = Run(test.Name + string.Join(" ", test.Args));
                Record(test.Name, output.Contains(test.Expected, StringComparison.Ordinal), 1);
            }

            Console.WriteLine($"Worker isolation checks: {passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;

            string Run(string arguments) => arguments;

            void Record(string name, bool ok, int exitCode)
            {
                if (ok) passed++; else failed++;
                Console.WriteLine(name + " " + exitCode);
            }
            """);
        return repository.Commit("Base");
    }

    [Fact]
    public void A_deleted_cases_row_of_a_check_program_is_a_removed_data_row()
    {
        using var repository = new Repository();
        string basis = WorkerIsolationShape(repository);
        repository.Edit(Isolation,
            "    (\"wrong-framework\", new[] { \"-p:TiaReleaseKey=20\", \"-p:TargetFramework=net461\" }, \"framework mismatch\"),\n", "");
        Has(repository.Findings(basis), Isolation, "assertion-removed", "data-row:");
    }

    [Fact]
    public void A_deleted_Record_call_of_a_check_program_is_a_removed_assertion()
    {
        using var repository = new Repository();
        string basis = WorkerIsolationShape(repository);
        repository.Edit(Isolation, "Record(\"selection-21\", Run(\"selection\").Length > 0, 0);\n", "");
        Has(repository.Findings(basis), Isolation, "assertion-removed", "<top-level>:");
    }

    [Fact]
    public void A_deleted_check_program_is_a_deleted_check_file()
    {
        using var repository = new Repository();
        string basis = WorkerIsolationShape(repository);
        repository.Delete(Isolation);
        Has(repository.Findings(basis), Isolation, "check-file-deleted", "file:");
    }

    private const string Cases = "tests/Shared/DownloadTargetCases.cs";

    private static string DownloadTargetShape(Repository repository)
    {
        repository.Write(Cases, """
            namespace TiaMcp.Tests.Shared;

            public static class DownloadTargetCases
            {
                public const string Target = "192.0.2.10";

                public static IEnumerable<object[]> Cases()
                {
                    object[] Row(string name, string adapter, string expected, string target = Target)
                        => new object[] { name, adapter, target, expected };
                    foreach (string adapter in new[] { "", "PLCSIM", "plcsim", "Softbus" })
                        yield return Row("running instance / " + adapter, adapter, adapter.Length == 0 ? "physical" : "plcsim");
                    yield return Row("incomplete inventory", "PLCSIM", "physical");
                    yield return Row("unmatched instance", "PLCSIM", "physical");
                }
            }
            """);
        repository.Write("tests/Adapters/OnlineDownloadWorkerGuardTests.cs", """
            using TiaMcp.Tests.Shared;
            using Xunit;

            namespace TiaMcp.Adapters.Contracts.Tests;

            public sealed class OnlineDownloadWorkerGuardTests
            {
                [Theory, MemberData(nameof(DownloadTargetCases.Cases), MemberType = typeof(DownloadTargetCases))]
                public void Raw_worker_target_evidence_matches_host_policy(string name, string adapter, string target, string expected) =>
                    Assert.NotEqual(name, adapter + target + expected);
            }
            """);
        return repository.Commit("Base");
    }

    [Theory]
    [InlineData("    yield return Row(\"unmatched instance\", \"PLCSIM\", \"physical\");\n", "")]
    [InlineData("Row(\"incomplete inventory\", \"PLCSIM\", \"physical\")", "Row(\"incomplete inventory\", \"PLCSIM\", \"plcsim\")")]
    [InlineData("\"PLCSIM\", \"plcsim\", \"Softbus\"", "\"PLCSIM\", \"plcsim\"")]
    public void A_row_change_in_a_provider_named_through_MemberType_in_another_file_is_found(string from, string to)
    {
        using var repository = new Repository();
        string basis = DownloadTargetShape(repository);
        repository.Edit(Cases, from, to);
        Has(repository.Findings(basis), Cases, "assertion-removed", "data-row:");
    }

    [Fact]
    public void A_removed_ClassData_row_is_found()
    {
        using var repository = new Repository();
        const string path = "tests/Limits/LimitTests.cs";
        repository.Write(path, """
            using System.Collections;
            using Xunit;

            namespace Demo.Tests;

            public sealed class LimitRows : IEnumerable<object[]>
            {
                public IEnumerator<object[]> GetEnumerator()
                {
                    yield return new object[] { 1, 10 };
                    yield return new object[] { 2, 20 };
                }

                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public sealed class LimitTests
            {
                [Theory, ClassData(typeof(LimitRows))]
                public void Value_is_below_its_limit(int value, int limit) => Assert.True(value < limit);
            }
            """);
        string basis = repository.Commit("Base");
        repository.Edit(path, "        yield return new object[] { 2, 20 };\n", "");
        Has(repository.Findings(basis), path, "assertion-removed", "data-row:");
    }

    private const string Probe = """
        using Xunit;

        namespace Demo.Tests;

        public sealed class ProbeTests
        {
            [Fact]
            public void Probe_is_ready() { Assert.True(Ready()); }

            private static bool Ready() => true;
        }
        """;

    [Theory]
    [InlineData("public sealed class ProbeTests", "internal sealed class ProbeTests", "type-not-public")]
    [InlineData("public sealed class ProbeTests", "public abstract class ProbeTests", "type-abstract")]
    [InlineData("public sealed class ProbeTests", "public sealed class ProbeTests<T>", "type-generic")]
    [InlineData("public sealed class ProbeTests", "public static class ProbeTests", "type-static")]
    [InlineData("public void Probe_is_ready()", "private void Probe_is_ready()", "method-not-public")]
    [InlineData("public void Probe_is_ready()", "public void Probe_is_ready<T>()", "method-generic")]
    public void A_test_that_xunit_can_no_longer_discover_is_found(string from, string to, string reason)
    {
        using var repository = new Repository();
        const string path = "tests/ProbeTests.cs";
        repository.Write(path, Probe);
        string basis = repository.Commit("Base");
        repository.Edit(path, from, to);
        Assert.Contains(new Finding(path, "test-undiscoverable", "Demo.Tests.ProbeTests/Probe_is_ready( ):" + reason), repository.Findings(basis));
    }

    [Fact]
    public void An_abstract_test_base_with_a_concrete_derived_class_stays_discoverable()
    {
        using var repository = new Repository();
        const string path = "tests/ProbeTests.cs";
        repository.Write(path, Probe);
        string basis = repository.Commit("Base");
        repository.Edit(path, "public sealed class ProbeTests", "public abstract class ProbeTests");
        repository.Write("tests/ConcreteProbeTests.cs", "namespace Demo.Tests;\n\npublic sealed class ConcreteProbeTests : ProbeTests { }\n");
        Assert.DoesNotContain(repository.Findings(basis), row => row.Kind == "test-undiscoverable");
    }

    [Theory]
    [InlineData("DEBUG")]
    [InlineData("NEVER")]
    public void A_test_wrapped_in_a_preprocessor_condition_is_found(string symbol)
    {
        using var repository = new Repository();
        const string path = "tests/ConditionTests.cs";
        const string source = """
            using Xunit;

            namespace Demo.Tests;

            public sealed class ConditionTests
            {
            #if NET48
                [Fact]
                public void Framework_only() { Assert.True(Ready(1)); }
            #endif

                [Fact]
                public void Always() { Assert.True(Ready(2)); }

                private static bool Ready(int value) => value > 0;
            }
            """;
        repository.Write(path, source);
        string basis = repository.Commit("Base");
        repository.Write(path, source.Replace("    [Fact]\n    public void Always()", "#if " + symbol + "\n    [Fact]\n    public void Always()",
            StringComparison.Ordinal).Replace("Ready(2)); }\n", "Ready(2)); }\n#endif\n", StringComparison.Ordinal));
        var findings = repository.Findings(basis);
        Has(findings, path, "test-conditional", "Demo.Tests.ConditionTests/Always( ):");
        Assert.DoesNotContain(findings, row => row.Identifier.Contains("Framework_only", StringComparison.Ordinal));
    }

    private const string Updater = """
        using Xunit;

        namespace Demo.Tests;

        public sealed class WindowsFactAttribute : FactAttribute
        {
            public WindowsFactAttribute()
            {
                if (!OperatingSystem.IsWindows()) Skip = "Windows only";
            }
        }

        public sealed class UpdaterTests
        {
            [WindowsFact]
            public void Replaces_the_running_binary() { Assert.True(Swap()); }

            [WindowsFact]
            public void Keeps_a_backup() { Assert.True(Backup()); }

            private static bool Swap() => true;
            private static bool Backup() => true;
        }
        """;

    [Fact]
    public void A_deleted_custom_attribute_test_is_a_removed_test()
    {
        using var repository = new Repository();
        const string path = "tests/UpdaterTests.cs";
        repository.Write(path, Updater);
        string basis = repository.Commit("Base");
        repository.Edit(path, "    [WindowsFact]\n    public void Keeps_a_backup() { Assert.True(Backup()); }\n", "");
        Has(repository.Findings(basis), path, "test-removed", "Demo.Tests.UpdaterTests/Keeps_a_backup( ):");
    }

    [Fact]
    public void A_skip_added_to_a_custom_attribute_test_is_a_skipped_test()
    {
        using var repository = new Repository();
        const string path = "tests/UpdaterTests.cs";
        repository.Write(path, Updater);
        string basis = repository.Commit("Base");
        repository.Edit(path, "    [WindowsFact]\n    public void Keeps_a_backup()",
            "    [WindowsFact(Skip = \"flaky on CI\")]\n    public void Keeps_a_backup()");
        Has(repository.Findings(basis), path, "test-skipped", "Demo.Tests.UpdaterTests/Keeps_a_backup( ):");
    }

    private static string SuiteShape(Repository repository)
    {
        repository.Write("tests/test-suites.json", """
            {
              "operator-host": { "project": "tests/Host/Host.Tests.csproj", "minimumPassed": 1, "maximumSkipped": 0,
                "arguments": [ "--filter", "FullyQualifiedName~Operator" ] },
              "foundation-api": { "project": "tests/Host/Host.Tests.csproj", "minimumPassed": 1, "maximumSkipped": 0,
                "arguments": [ "--filter", "FullyQualifiedName!~Operator" ] },
              "write-guard": { "project": "tests/Tools/Tools.Tests.csproj", "minimumPassed": 1, "maximumSkipped": 0,
                "arguments": [ "--filter", "FullyQualifiedName~WriteGuardPortTests" ] },
              "plugin-launcher": { "project": "tests/Tools/Tools.Tests.csproj", "minimumPassed": 1, "maximumSkipped": 0,
                "arguments": [ "--filter", "FullyQualifiedName~PluginLauncherTests" ] }
            }
            """);
        repository.Write("tests/Host/Host.Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        repository.Write("tests/Tools/Tools.Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        repository.Write("tests/Tools/PluginLauncherTests.cs", """
            using Xunit;

            namespace Demo.Tools.Tests;

            public sealed class PluginLauncherTests
            {
                [Fact]
                public void Launches_the_plugin() { Assert.True(Launch()); }

                private static bool Launch() => true;
            }
            """);
        repository.Write("tests/Host/HostApiTests.cs", """
            using Xunit;

            namespace Demo.Host.Tests;

            public sealed class HostApiTests
            {
                [Fact]
                public void Lists_the_tools() { Assert.True(List()); }

                private static bool List() => true;
            }
            """);
        return repository.Commit("Base");
    }

    [Fact]
    public void A_test_class_renamed_out_of_its_suite_filter_left_the_suite()
    {
        using var repository = new Repository();
        string basis = SuiteShape(repository);
        repository.Edit("tests/Tools/PluginLauncherTests.cs", "class PluginLauncherTests", "class LauncherTests");
        Assert.Contains(new Finding("tests/Tools/PluginLauncherTests.cs", "test-left-suite",
            "Demo.Tools.Tests.PluginLauncherTests/Launches_the_plugin( ):plugin-launcher"), repository.Findings(basis));
    }

    [Fact]
    public void A_test_class_renamed_from_foundation_api_into_operator_host_left_foundation_api()
    {
        using var repository = new Repository();
        string basis = SuiteShape(repository);
        repository.Edit("tests/Host/HostApiTests.cs", "class HostApiTests", "class OperatorApiTests");
        var findings = repository.Findings(basis).Where(row => row.Kind == "test-left-suite").ToArray();
        Assert.Equal([new Finding("tests/Host/HostApiTests.cs", "test-left-suite", "Demo.Host.Tests.HostApiTests/Lists_the_tools( ):foundation-api")],
            findings);
    }

    [Fact]
    public void The_replay_lists_a_deleted_Expect_row_as_a_new_rules_only_finding()
    {
        using var repository = new Repository();
        string first = CatalogShape(repository);
        repository.Edit(Baselines, """
                    Expect("20",
                        "UNSUPPORTED_CAPABILITY: BuildAndImportPlcArtifact.fb is unavailable on TIA V20.",
                        "BuildAndImportPlcArtifact/fb");

            """.ReplaceLineEndings("\n"), "");
        string second = repository.Commit("Drop the V20 fb refusal");
        string output = Path.Combine(repository.Root, ".git", "replay.json");
        Assert.Equal(0, CheckLoosening.Run(repository.Root, Options.Parse(["-Replay", first + "..HEAD", "-Output", output], Program.BooleanOptions)));
        var replay = JsonNode.Parse(File.ReadAllText(output))!;
        Assert.Equal(1, replay["commits"]!.GetValue<int>());
        var row = Assert.Single(replay["findings"]!.AsArray())!;
        Assert.Equal((second, Baselines, "helper-changed", false), (row["commit"]!.GetValue<string>(), row["path"]!.GetValue<string>(),
            row["kind"]!.GetValue<string>(), row["approved"]!.GetValue<bool>()));
    }
}
