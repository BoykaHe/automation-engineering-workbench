using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.Services;

public sealed record ReportFinding(string Name, string Result, string Fix);
/// <summary>A call without a complete success. <paramref name="Outcome"/> is the outcome name on the wire.</summary>
public sealed record ReportCall(DateTimeOffset? Time, string ReleaseKey, string Tool, string Outcome, string ErrorCode, string RequestId);
public sealed record ProblemReportData(string Version, string Windows, string Releases, string Mode,
    IReadOnlyList<ReportFinding> Findings, IReadOnlyList<ReportCall> Calls, ReportChecks Checks = ReportChecks.Done);
/// <summary>Whether the checks behind a report have a result.</summary>
public enum ReportChecks { Done, Running, NotRun }
/// <summary>The fields of one call row of a journal that decide whether the call failed.</summary>
internal sealed record ReportRow(DateTimeOffset? Started, DateTimeOffset? Written, string ReleaseKey, string Tool, string Phase, string Outcome,
    string Completeness, string ErrorCode, string RequestId);

/// <summary>
/// Builds the texts a user may share: the report.html of the diagnostic bundle, the problem report and the address of a new
/// GitHub issue. It reads, writes and sends nothing. Every value passes the redactor before it enters a text.
/// </summary>
public static class ProblemReport
{
    public const int MaximumCalls = 20;
    private static readonly string[] NotSucceeded = ["failed", "read-failed", "partial", "unknown", "rejected-before-operation"];
    private static readonly Regex VersionForm = new(@"\Av?\d{1,4}(\.\d{1,4}){1,3}(-[a-z]{1,10}(\.\d{1,5})?)?\z", RegexOptions.CultureInvariant);

    /// <summary>The checks the Check page shows as a warning or failure, with the same sentences and without those the setup role does not need.</summary>
    public static IReadOnlyList<ReportFinding> Findings(IEnumerable<EnvironmentFinding> findings, IReadOnlyCollection<string> notNeeded) => findings
        .Where(f => f.Id != "confirmation" && !notNeeded.Contains(f.Id.StartsWith("engine-", StringComparison.Ordinal) ? "engines" : f.Id))
        .Select(f => (Finding: f, Row: EnvironmentCheckCatalogue.Row(f))).Where(f => f.Row.Status is CheckStatus.Warn or CheckStatus.Fail)
        .Select(f => new ReportFinding(f.Row.Name.Resolve(), f.Row.Result.Resolve(), EnvironmentCheckCatalogue.Fix(f.Finding).Resolve())).ToArray();

    public static string Releases(IEnumerable<EnvironmentFinding> findings, ReportChecks checks = ReportChecks.Done)
    {
        if (checks == ReportChecks.Running) return Loc.Current["Env.Checking"];
        if (findings.FirstOrDefault(f => f.Id == "installations") is not { } installations) return Loc.Current["Env.Unchecked"];
        var found = TiaVersionCatalog.Runnable.Where(r => installations.ReleaseStates.ContainsKey(r.Key)).Select(r => r.DisplayName).ToArray();
        return found.Length == 0 ? Loc.Current["Feedback.NoneFound"] : string.Join(", ", found);
    }

    /// <summary>How clients reach the service. The address itself is never part of a report.</summary>
    public static string Mode(string? endpoint)
    {
        if (string.IsNullOrEmpty(endpoint)) return Loc.Current["Feedback.ModeNone"];
        string address = endpoint.Contains("://", StringComparison.Ordinal) ? endpoint : "http://" + endpoint;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsLoopback ? Loc.Current["Feedback.ModeLocal"]
            : Loc.Current["Feedback.ModeNetwork"];
    }

    /// <summary>The latest calls without success, from journal metadata lines. Lines that are no JSON object are skipped.</summary>
    public static IReadOnlyList<ReportCall> Calls(IEnumerable<string> metadata)
    {
        var rows = new List<ReportRow>();
        foreach (string line in metadata.SelectMany(text => text.Split('\n')))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
                string Text(string name) => document.RootElement.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
                    ? field.GetString() ?? "" : "";
                DateTimeOffset? Moment(string name) => DateTimeOffset.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
                    out var time) ? time : null;
                rows.Add(new(Moment("startedUtc") ?? Moment("utc"), Moment("utc"), Text("releaseKey") is { Length: > 0 } key ? key : Text("release"),
                    Text("tool"), Text("phase"), Text("outcome"), Text("completeness"), Text("errorCode"), Text("requestId")));
            }
            catch (JsonException) { /* swallow(privacy): a damaged or fully masked journal line has nothing to show */ }
        }
        return Calls(rows);
    }

    internal static IReadOnlyList<ReportCall> Calls(IEnumerable<CallRecord> calls) => Calls(calls.Select(c => new ReportRow(c.Time, c.Updated ?? c.Time,
        c.Release, c.Tool, c.Phase, c.Outcome, c.Completeness, c.ErrorCode, c.RequestId)));

    /// <summary>The one rule for the report and the dialog: which calls did not succeed, each request and tool once, the latest first.</summary>
    internal static IReadOnlyList<ReportCall> Calls(IEnumerable<ReportRow> rows) => rows
        .Where(row => row.Tool.Length > 0 && !row.Tool.StartsWith("native:", StringComparison.Ordinal))
        .GroupBy(row => (Id: row.RequestId.Length > 0 ? row.RequestId : Guid.NewGuid().ToString(), row.Tool)).Select(Failure).OfType<ReportCall>()
        .OrderByDescending(call => call.Time).Take(MaximumCalls).ToArray();

    // The host and its worker both record a request. A recorded failure always counts. A row that only says the process ended during
    // the call counts unless the call succeeded afterwards.
    private static ReportCall? Failure(IEnumerable<ReportRow> request)
    {
        var rows = request.Select(row => (Row: row, Outcome: Outcome(row))).OrderByDescending(r => r.Row.Written).ToArray();
        var failed = rows.Where(r => NotSucceeded.Contains(r.Outcome)).ToArray();
        var found = failed.FirstOrDefault(r => Settled(r.Row));
        if (found.Row == null) found = failed.FirstOrDefault(r => !rows.Any(s => s.Outcome == "succeeded" && s.Row.Written > r.Row.Written));
        return found.Row is { } row ? new(row.Started, row.ReleaseKey, row.Tool, found.Outcome, row.ErrorCode, row.RequestId) : null;
    }

    private static bool Settled(ReportRow row) => row.Outcome.Length > 0 || row.ErrorCode.Length > 0;

    // A worker writes BEFORE and RETURNED without an outcome: such a row says nothing about success, so it has none here either.
    private static string Outcome(ReportRow row) => !Settled(row) ? row.Phase == "INTERRUPTED" ? "unknown" : ""
        : row.Completeness == "unknown" && row.Outcome != "in-progress" ? "unknown" : row.Outcome.Length == 0 ? "failed" : row.Outcome;

    private static string NoFindings(ReportChecks checks) => checks switch
    {
        ReportChecks.Running => Loc.Current["Feedback.ChecksRunning"], ReportChecks.NotRun => Loc.Current["Feedback.ChecksNotRun"],
        _ => Loc.Current["Feedback.NoFindings"],
    };

    public static string Time(ReportCall call) => call.Time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "—";

    public static string Release(string key) => TiaVersionCatalog.Runnable.FirstOrDefault(r => r.Key == key)?.DisplayName ?? key;

    /// <summary>What went wrong in plain words: the sentence of the error code, else the outcome.</summary>
    public static string Meaning(ReportCall call) => ToolResultText.Error(call.ErrorCode) is { Length: > 0 } text ? text
        : ToolResultText.Outcome(call.Outcome).Resolve();

    /// <summary>The problem report as plain text, exactly as the dialog shows and copies it.</summary>
    public static string Text(ProblemReportData data, string description, ReportCall? call, DiagnosticRedactor redactor)
    {
        string Safe(string text) => redactor.Redact(text.ReplaceLineEndings(" ")).Text;
        var lines = new List<string>
        {
            Loc.Current.T("Feedback.TextProblem", description.Trim().Length > 0 ? Safe(description.Trim()) : Loc.Current["Feedback.NotDescribed"]),
            "",
            Loc.Current.T("Feedback.TextVersions", Safe(data.Version), Safe(data.Windows)),
            Loc.Current.T("Feedback.TextReleases", Safe(data.Releases)),
            Loc.Current.T("Feedback.TextMode", Safe(data.Mode)),
        };
        if (call != null)
        {
            lines.Add("");
            lines.Add(Loc.Current["Feedback.TextCall"]);
            lines.Add("- " + string.Join(" · ", new[] { Time(call), Release(call.ReleaseKey), call.Tool, call.ErrorCode }
                .Where(v => v.Length > 0).Select(Safe)));
            lines.Add("- " + Safe(Meaning(call)));
            if (call.RequestId.Length > 0) lines.Add("- " + Loc.Current["Feedback.RequestId"] + " " + Safe(call.RequestId));
        }
        lines.Add("");
        lines.Add(Loc.Current["Feedback.Checks"]);
        lines.AddRange(data.Findings.Count == 0 ? ["- " + NoFindings(data.Checks)]
            : data.Findings.Select(f => "- " + Safe(f.Name) + " · " + Safe(f.Result)));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// The address of a new issue with the fields of .github/ISSUE_TEMPLATE/bug_report.yml. Only a product version, a supported
    /// release, a published tool name and a defined error code can enter it; any other value is left out.
    /// </summary>
    public static string IssueAddress(string version, string releaseKey, string tool = "", string errorCode = "")
    {
        var address = new StringBuilder("https://github.com/" + UpdateCheck.Repository + "/issues/new?template=bug_report.yml");
        void Add(string field, string value) => address.Append('&').Append(field).Append('=').Append(Uri.EscapeDataString(value));
        if (VersionForm.IsMatch(version)) Add("bundle", version);
        if (TiaVersionCatalog.Runnable.FirstOrDefault(r => r.Key == releaseKey) is { } release) Add("release", release.Label(false));
        if (ToolMetadata.Find(tool) != null) Add("tool", tool);
        if (ToolResultText.Error(errorCode).Length > 0) Add("result", errorCode);
        return address.ToString();
    }

    /// <summary>The readable page of the diagnostic bundle: no script, no link and nothing loaded from elsewhere.</summary>
    public static string Html(ProblemReportData data, IReadOnlyList<string> files, DateTimeOffset created, DiagnosticRedactor redactor)
    {
        var page = new StringBuilder();
        string Safe(string text) => WebUtility.HtmlEncode(redactor.Redact(text).Text);
        string Plain(string text) => WebUtility.HtmlEncode(text);
        void Fact(string name, string value) => page
            .Append("<tr><th scope=\"row\">").Append(Plain(name)).Append("</th><td>").Append(Safe(value)).Append("</td></tr>\n");
        page.Append("<!DOCTYPE html>\n<html lang=\"").Append(Loc.Current.IsChinese ? "zh-CN" : "en").Append("\">\n<head>\n<meta charset=\"utf-8\">\n")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">\n")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>").Append(Plain(Loc.Current["Feedback.ReportTitle"]))
            .Append("</title>\n<style>\n").Append(Style).Append("</style>\n</head>\n<body>\n<main>\n<h1>").Append(Plain(Loc.Current["Feedback.ReportTitle"]))
            .Append("</h1>\n<p class=\"muted\">").Append(Plain(Loc.Current["Feedback.ReportNote"])).Append("</p>\n<table class=\"facts\">\n");
        Fact(Loc.Current["Feedback.Version"], data.Version);
        Fact(Loc.Current["Feedback.Windows"], data.Windows);
        Fact(Loc.Current["Feedback.Releases"], data.Releases);
        Fact(Loc.Current["Feedback.Mode"], data.Mode);
        Fact(Loc.Current["Feedback.Created"], created.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        page.Append("</table>\n<h2>").Append(Plain(Loc.Current["Feedback.Checks"])).Append("</h2>\n");
        if (data.Findings.Count == 0) page.Append("<p>").Append(Plain(NoFindings(data.Checks))).Append("</p>\n");
        foreach (var finding in data.Findings)
            page.Append("<section><h3>").Append(Safe(finding.Name)).Append("</h3><p>").Append(Safe(finding.Result)).Append("</p><p class=\"fix\"><b>")
                .Append(Plain(Loc.Current["Feedback.Fix"])).Append("</b> ").Append(Safe(finding.Fix)).Append("</p></section>\n");
        page.Append("<h2>").Append(Plain(Loc.Current["Feedback.Calls"])).Append("</h2>\n");
        if (data.Calls.Count == 0) page.Append("<p>").Append(Plain(Loc.Current["Feedback.NoCalls"])).Append("</p>\n");
        else
        {
            page.Append("<div class=\"wide\"><table>\n<thead><tr>");
            foreach (string name in new[] { Loc.Current["Feedback.Time"], Loc.Current["Feedback.Tool"], Loc.Current["Feedback.Meaning"],
                Loc.Current["Feedback.RequestId"] })
                page.Append("<th scope=\"col\">").Append(Plain(name)).Append("</th>");
            page.Append("</tr></thead>\n<tbody>\n");
            foreach (var call in data.Calls)
                page.Append("<tr><td class=\"time\">").Append(Safe(Time(call))).Append("</td><td><code>").Append(Safe(call.Tool)).Append("</code><br><small>")
                    .Append(Safe(Release(call.ReleaseKey))).Append("</small></td><td>").Append(Safe(Meaning(call))).Append("<br><small>")
                    .Append(Safe(call.ErrorCode)).Append("</small></td><td><code class=\"id\">").Append(Safe(call.RequestId)).Append("</code></td></tr>\n");
            page.Append("</tbody></table></div>\n");
        }
        page.Append("<h2>").Append(Plain(Loc.Current["Feedback.Files"])).Append("</h2>\n<details><summary>")
            .Append(Plain(Loc.Current.T("Feedback.FileCount", files.Count))).Append("</summary><ul>\n");
        foreach (string file in files) page.Append("<li><code>").Append(Safe(file)).Append("</code></li>\n");
        return page.Append("</ul></details>\n</main>\n</body>\n</html>\n").ToString();
    }

    // The system colors of the browser follow the light, dark and high-contrast setting of Windows.
    private const string Style =
        """
        :root{color-scheme:light dark;--card:Canvas;--text:CanvasText;--accent:LinkText;--bg:color-mix(in srgb,CanvasText 4%,Canvas);
        --muted:color-mix(in srgb,CanvasText 68%,Canvas);--line:color-mix(in srgb,CanvasText 18%,Canvas)}
        *{box-sizing:border-box}
        body{margin:0;background:var(--bg);color:var(--text);font:15px/1.6 "Segoe UI","Microsoft YaHei UI",sans-serif}
        main{max-width:960px;margin:0 auto;padding:32px 24px 48px}
        h1{font-size:26px;margin:0 0 4px}h2{font-size:18px;margin:32px 0 10px}h3{font-size:15px;margin:0}
        p{margin:4px 0}.muted,small{color:var(--muted)}
        table{width:100%;border-collapse:collapse;background:var(--card);border:1px solid var(--line)}
        .facts{margin-top:16px}.facts th{width:200px;color:var(--muted);font-weight:400}
        th,td{padding:9px 14px;text-align:left;vertical-align:top;border-bottom:1px solid var(--line)}
        thead th{font-size:13px;color:var(--muted);font-weight:600}tr:last-child>*{border-bottom:0}
        .time{white-space:nowrap}.id{font-size:12px;overflow-wrap:anywhere}.wide{overflow-x:auto}
        section{background:var(--card);border:1px solid var(--line);border-left:3px solid var(--accent);border-radius:8px;padding:12px 16px;margin:8px 0}
        .fix{white-space:pre-line}.fix b{color:var(--accent);font-weight:600}
        code{font-family:Consolas,monospace;font-size:13px}summary{cursor:pointer;color:var(--accent)}ul{margin:8px 0;padding-left:22px}

        """;
}
