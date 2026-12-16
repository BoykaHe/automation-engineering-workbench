using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class ProblemReportTests(WpfContext wpf) : IDisposable
{
    private const string Project = "Plant_Meier_Line7", Token = "tk-9f31c0de77", Request = "5d0f5c1e2b7a4c9f8e31";
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly string _root = Directory.CreateDirectory(Path.Combine(McpOperatorFixture.RepositoryRoot, "bin-build", "diag-feedback",
        Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_root, true);

    // The shape written by InvocationJournal: a BEFORE row and an AFTER row with the arguments and the result of the call.
    private static string Row(string tool, string code, string outcome, int minute, string request, string phase = "AFTER", string host = "foundation")
        => JsonSerializer.Serialize(new
        {
            utc = $"2026-12-15T08:{minute:00}:02.0000000Z", id = request, tool, phase, mcpProcessId = 4242, callProjection = 1, host, releaseKey = "21",
            actor = "mcp", mcpSession = "a1b2", requestId = request, isWrite = true, startedUtc = $"2026-12-15T08:{minute:00}:01.0000000Z",
            durationMs = 1000, target = $"projectPath=\"{Profile}\\{Project}.ap21\"",
            arguments = "{\"projectPath\":\"" + Project + "\",\"token\":\"" + Token + "\"}",
            result = Project, ok = code.Length == 0, outcome = outcome.Length == 0 ? null : outcome, execution = "completed",
            completeness = "complete", errorCode = code.Length == 0 ? null : code,
        });

    private static string Journal() => string.Join("\n",
        Row("CompilePlcSoftware", "", "", 1, Request, "BEFORE"),
        Row("CompilePlcSoftware", "COMPILE_ERRORS", "failed", 1, Request),
        Row("GetProjectInfo", "", "succeeded", 2, "ok-1"),
        Row("<script>alert(1)</script>", "TOOL_NOT_FOUND", "rejected-before-operation", 3, "req-script"),
        // The worker ended during this call; the host has the outcome.
        Row("ImportBlock", "", "", 4, "req-lost", "INTERRUPTED", "worker"),
        Row("ImportBlock", "OUTCOME_UNKNOWN", "unknown", 4, "req-lost"),
        Row("native:Import", "", "", 4, "req-lost", "INTERRUPTED"));

    private static readonly EnvironmentFinding[] Found =
    [
        new("installations", EnvironmentFindingStatus.Pass, "Pass", Profile)
            { ReleaseStates = new Dictionary<string, string> { ["20"] = "installed", ["21"] = "installed" } },
        new("membership", EnvironmentFindingStatus.Fail, "Fail", Environment.UserDomainName + "\\" + Environment.UserName),
        new("firewall", EnvironmentFindingStatus.Fail, "Blocked", "http://192.168.56.10:8765/\n<b>Block</b> " + Profile + "\\" + "tia.exe"),
        new("confirmation", EnvironmentFindingStatus.Guidance, "Guidance"),
        new("port", EnvironmentFindingStatus.Pass, "Pass"),
    ];

    private async Task<(string Report, string[] Files)> Export(AppLanguage language, params DiagnosticInput[] inputs)
    {
        var context = new EnvironmentCheckContext { BundleRoot = _root, DataRoot = Path.Combine(_root, "data"), HttpPrefix = "http://192.168.56.10:8765/" };
        var service = new DiagnosticBundleService(() => context, () => Found, _ => inputs, _ => { }, _ => true);
        var previous = wpf.Run(() => { var old = Loc.Current.Language; Loc.Current.Language = language; return old; });
        try { service.Export(); await service.Completion; }
        finally { wpf.Run(() => Loc.Current.Language = previous); }
        Assert.Equal(DiagnosticState.Done, service.Progress.State);
        using var archive = ZipFile.OpenRead(service.Progress.Path);
        using var reader = new StreamReader(archive.GetEntry("report.html")!.Open());
        return (reader.ReadToEnd(), archive.Entries.Select(e => e.FullName).ToArray());
    }

    [Theory]
    [InlineData(AppLanguage.Chinese)]
    [InlineData(AppLanguage.English)]
    public async Task Report_shows_findings_and_failed_calls_and_holds_nothing_personal(AppLanguage language)
    {
        string diagnostics = Directory.CreateDirectory(Path.Combine(_root, "diagnostics")).FullName;
        string journal = Path.Combine(diagnostics, "calls-4242.jsonl"), config = Path.Combine(_root, "client.json");
        File.WriteAllText(journal, Journal() + "\n");
        File.WriteAllText(config, "{\"token\":\"" + Token + "\",\"project\":\"" + Project + "\"}");
        string before = File.ReadAllText(journal);
        var (report, files) = await Export(language, new("config", config, "config/client.json"),
            new("call-journal", journal, "logs/hosts/journal/calls-4242.jsonl", true));
        if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is { Length: > 0 } output)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, $"report-{language}.html"), report);
        }

        var table = language == AppLanguage.Chinese ? Strings.Chinese : Strings.English;
        foreach (string key in new[] { "Env.Membership", "Env.GroupMissing", "Env.Firewall", "Engine.Error.CompileErrors", "Engine.Error.OutcomeUnknown",
            "Feedback.ModeNetwork" })
            Assert.Contains(System.Net.WebUtility.HtmlEncode(table[key]), report);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(table["Env.FixMembership"]), report);
        Assert.Contains("V21, V20", report);
        Assert.Contains("<html lang=\"" + (language == AppLanguage.Chinese ? "zh-CN" : "en") + "\">", report);
        foreach (string text in new[] { "COMPILE_ERRORS", Request, "req-lost", "config/client.json", "manifest.json",
            "&lt;script&gt;alert(1)", "&lt;b&gt;Block" })
            Assert.Contains(text, report);
        Assert.Equal(2, Regex.Matches(report, "ImportBlock|CompilePlcSoftware").Count);
        foreach (string text in new[] { "GetProjectInfo", "native:", "<b>Block", table["Env.FirstConnection"] }) Assert.DoesNotContain(text, report);
        foreach (string text in new[] { Profile, Environment.UserName, Project, Token, "192.168.56.10" })
            Assert.DoesNotContain(text, report, StringComparison.OrdinalIgnoreCase);
        // Self-contained: no script, no link and nothing loaded.
        Assert.DoesNotMatch(new Regex("<script|<link|<img|<iframe|<a |href=|src=|url\\(|@import|\\son\\w+=", RegexOptions.IgnoreCase), report);
        Assert.Contains("color-scheme:light dark", report);
        Assert.DoesNotContain("[Feedback.", report);

        // Reading adds nothing to the journal, the audit chain or any other file outside the exported bundle.
        Assert.Equal(before, File.ReadAllText(journal));
        Assert.Equal(new[] { "client.json", "calls-4242.jsonl" }.Order(), Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".zip", StringComparison.Ordinal)).Select(Path.GetFileName).Order());
        Assert.Contains("environment/checks.json", files);
    }

    [Fact]
    public async Task Report_is_complete_without_a_journal_and_with_a_damaged_one()
    {
        var (none, _) = await Export(AppLanguage.English);
        Assert.Contains(Strings.English["Feedback.NoCalls"], none);
        Assert.EndsWith("</html>\n", none);
        string damaged = "{\"tool\":\"Cut\n" + Journal()[..^40] + "\n[1,2]\nplain text " + Project + "\n"
            + Row("ImportBlock", "IO_FAILED", "failed", 9, "after-damage");
        var (report, _) = await Export(AppLanguage.English, new DiagnosticInput("call-journal", "fixture", "logs/calls.jsonl", true, damaged));
        Assert.Contains("after-damage", report); Assert.Contains("COMPILE_ERRORS", report);
        Assert.DoesNotContain(Project, report);
        Assert.EndsWith("</html>\n", report);
    }

    [Theory]
    [InlineData(null, "Feedback.ModeNone")]
    [InlineData("http://127.0.0.1:8765/", "Feedback.ModeLocal")]
    [InlineData("http://192.168.56.10:8765/mcp", "Feedback.ModeNetwork")]
    [InlineData("192.168.56.10:8765", "Feedback.ModeNetwork")]
    [InlineData("http://+:8765/", "Feedback.ModeNetwork")]
    public void Connection_mode_is_named_without_the_address(string? endpoint, string key) => wpf.RunWithLanguage(AppLanguage.English,
        () => Assert.Equal(Strings.English[key], ProblemReport.Mode(endpoint)));

    [Fact]
    public void Findings_leave_out_what_the_setup_role_does_not_need() => wpf.RunWithLanguage(AppLanguage.English, () =>
    {
        EnvironmentFinding Failed(string id) => new(id, EnvironmentFindingStatus.Fail, "Fail");
        var findings = new[] { Failed("installations"), Failed("engine-21"), Failed("data") };
        Assert.Equal(3, ProblemReport.Findings(findings, []).Count);
        Assert.Equal(Strings.English["Env.Data"], Assert.Single(ProblemReport.Findings(findings, ["installations", "engines"])).Name);
    });

    [Fact]
    public async Task Bundle_report_leaves_out_unneeded_checks_and_checks_json_keeps_them()
    {
        var context = new EnvironmentCheckContext { BundleRoot = _root, DataRoot = Path.Combine(_root, "data") };
        var service = new DiagnosticBundleService(() => context,
            () => [new("installations", EnvironmentFindingStatus.Fail, "Fail")], _ => [], _ => { }, _ => true);
        service.Export(["installations"]); await service.Completion;
        using var archive = ZipFile.OpenRead(service.Progress.Path);
        string Read(string name) { using var reader = new StreamReader(archive.GetEntry(name)!.Open()); return reader.ReadToEnd(); }
        Assert.DoesNotContain("<section>", Read("report.html"));
        Assert.Contains("installations", Read("environment/checks.json"));
    }

    [Fact]
    public void Each_request_and_tool_is_listed_once_and_no_success_hides_a_failure()
    {
        static string[] Listed(params string[] rows) => ProblemReport.Calls(rows).Select(c => c.Tool + ":" + c.Outcome).Order().ToArray();
        string ok = Row("ImportBlock", "", "succeeded", 1, "r"), later = Row("ImportBlock", "", "succeeded", 9, "r"),
            failed = Row("ImportBlock", "IO_FAILED", "failed", 5, "r"), ended = Row("ImportBlock", "", "", 5, "r", "INTERRUPTED", "worker"),
            returned = Row("ImportBlock", "", "", 5, "r", "RETURNED", "worker");
        Assert.Empty(Listed(ok, returned));
        Assert.Equal(["ImportBlock:failed"], Listed(ok, failed, later, returned));
        Assert.Equal(["ImportBlock:unknown"], Listed(ok, ended));
        Assert.Empty(Listed(ended, later));
        // Another tool of the same request keeps its own line.
        Assert.Equal(["CompilePlcSoftware:failed", "ImportBlock:failed"], Listed(failed, ended,
            Row("CompilePlcSoftware", "COMPILE_ERRORS", "failed", 6, "r")));
    }

    [Fact]
    public void Only_the_latest_twenty_calls_are_listed()
    {
        var calls = ProblemReport.Calls(Enumerable.Range(0, 30).Select(i => Row("ImportBlock", "IO_FAILED", "failed", i, "req-" + i)));
        Assert.Equal(Enumerable.Range(10, 20).Reverse().Select(i => "req-" + i), calls.Select(c => c.RequestId));
    }

    [Theory]
    [InlineData(AppLanguage.Chinese)]
    [InlineData(AppLanguage.English)]
    public void Redaction_leaves_the_sentences_of_every_check_readable(AppLanguage language) => wpf.RunWithLanguage(language, () =>
    {
        foreach (string id in WorkbenchEnvironmentChecks.Ids)
            foreach (string result in new[] { "Fail", "Unknown", "NewLogon", "PortUsed", "NotReady" })
            {
                foreach (var finding in ProblemReport.Findings([new(id, EnvironmentFindingStatus.Fail, result)], []))
                    foreach (string text in new[] { finding.Name, finding.Result, finding.Fix })
                        Assert.Equal(text, new DiagnosticRedactor().Redact(text).Text);
            }
    });

    [Fact]
    public void Issue_address_holds_only_the_version_release_tool_and_error_code()
    {
        const string start = "https://github.com/asckye/automation-engineering-workbench/issues/new?template=bug_report.yml";
        Assert.Equal(start + "&bundle=v4.6.3&release=V21&tool=CompilePlcSoftware&result=COMPILE_ERRORS",
            ProblemReport.IssueAddress("v4.6.3", "21", "CompilePlcSoftware", "COMPILE_ERRORS"));
        Assert.Equal(start + "&bundle=v4.6.3-beta.2&release=V14%20SP1", ProblemReport.IssueAddress("v4.6.3-beta.2", "14sp1"));
        // The journal keeps whatever name a client sent. Only published names and defined codes may leave this computer.
        foreach (string value in new[] { Project, Profile, Environment.UserName, "CompilePlcSoftware&body=" + Project, "IO_FAILED " + Project,
            "v1.2.3\n" + Project, new string('A', 5000) })
            Assert.Equal(start, ProblemReport.IssueAddress(value, value, value, value));
    }

    [Fact]
    public void Issue_address_stays_short_and_fits_the_bug_report_template()
    {
        string template = File.ReadAllText(Path.Combine(McpOperatorFixture.RepositoryRoot, ".github", "ISSUE_TEMPLATE", "bug_report.yml"));
        foreach (string id in new[] { "bundle", "release", "tool", "result" })
            Assert.Matches(new Regex(@"^    id: " + id + "\r?$", RegexOptions.Multiline), template);
        string longest = JsonDocument.Parse(File.ReadAllText(Path.Combine(McpOperatorFixture.RepositoryRoot, "manifest", "tools-list.json"))).RootElement
            .ToString().Split('"').Where(name => ToolMetadata.Find(name) != null).MaxBy(name => name.Length)!;
        foreach (var release in TiaVersionCatalog.Runnable)
        {
            string address = ProblemReport.IssueAddress("v4.6.3-beta.2", release.Key, longest, "SESSION_RESET_REQUIRED");
            Assert.InRange(address.Length, 1, 400);
            string option = Uri.UnescapeDataString(Regex.Match(address, "&release=([^&]+)").Groups[1].Value);
            Assert.Contains("        - " + option, template.Split('\n').Select(line => line.TrimEnd('\r')));
        }
    }
}
