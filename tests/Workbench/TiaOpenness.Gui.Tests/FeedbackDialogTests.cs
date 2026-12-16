using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class FeedbackDialogTests(WpfContext wpf)
{
    private static readonly CallRecord Failed = new("5d0f5c1e2b7a4c9f8e31", FeaturePageFixtures.Now, "V21 engine", "20", "CompilePlcSoftware", true,
        CallResult.Failed, 900, "Plant_Meier_Line7", "{\"projectPath\":\"Plant_Meier_Line7\"}",
        LocalizedText.Empty, "COMPILE_ERRORS", LocalizedText.Empty, LocalizedText.Empty) { Outcome = "failed" };

    // The rows InvocationJournal writes for one request: the host's BEFORE and AFTER, and the worker's BEFORE and RETURNED without an outcome.
    internal static string[] JournalRows(string tool, string request, string code, int second)
    {
        string Row(string host, string phase, int offset) =>
            System.Text.Json.JsonSerializer.Serialize(new System.Collections.Generic.Dictionary<string, object?>
        {
            ["utc"] = FeaturePageFixtures.Now.AddSeconds(second * 10 + offset), ["startedUtc"] = FeaturePageFixtures.Now.AddSeconds(second * 10),
            ["id"] = request, ["requestId"] = request, ["tool"] = tool, ["phase"] = phase, ["mcpProcessId"] = host == "worker" ? 2 : 1,
            ["callProjection"] = 1, ["host"] = host, ["releaseKey"] = "21",
            ["outcome"] = phase == "AFTER" ? code.Length == 0 ? "succeeded" : "failed" : null,
            ["execution"] = phase == "AFTER" ? "completed" : null, ["completeness"] = phase == "AFTER" ? "complete" : null,
            ["ok"] = phase == "AFTER" ? code.Length == 0 : null, ["errorCode"] = phase == "AFTER" && code.Length > 0 ? code : null,
        });
        return [Row("foundation", "BEFORE", 0), Row("worker", "BEFORE", 1), Row("worker", "RETURNED", 2), Row("foundation", "AFTER", 3)];
    }

    [Fact]
    public void Successful_worker_calls_are_not_offered_and_a_failure_is_offered_once() => WithPage(AppLanguage.English, (window, _) =>
    {
        var folder = Directory.CreateTempSubdirectory("feedback-journal-");
        try
        {
            var rows = new[] { JournalRows("ImportBlock", "failed-1", "IO_FAILED", 0) }
                .Concat(Enumerable.Range(1, 40).Select(i => JournalRows("GetProjectInfo", "ok-" + i, "", i))).SelectMany(r => r).ToArray();
            File.WriteAllLines(Path.Combine(folder.FullName, "calls-1.jsonl"), rows.Where(row => !row.Contains("\"worker\"", StringComparison.Ordinal)));
            File.WriteAllLines(Path.Combine(folder.FullName, "calls-2.jsonl"), rows.Where(row => row.Contains("\"worker\"", StringComparison.Ordinal)));
            using var journal = new CallJournalService("21", folder.FullName, folder.FullName, false);
            Assert.Equal(82, journal.Calls.Count);
            window.ConfigureFeaturePages(journal, new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment());
            using var model = window.Features.CheckPage.CreateFeedback();
            Assert.Equal(new[] { null, "failed-1" }, model.Calls.Select(c => c.Call?.RequestId));
            Assert.Equal("IO_FAILED", model.Calls[1].Call!.ErrorCode);
            // The report of the bundle reads the same rows by the same rule.
            Assert.Equal(model.Calls.Skip(1).Select(c => c.Call), ProblemReport.Calls(rows));
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(AppLanguage.Chinese)]
    [InlineData(AppLanguage.English)]
    public void Text_says_when_the_checks_have_not_run_or_are_running_and_opening_starts_them(AppLanguage language) => WithPage(language, (window, _) =>
    {
        var environment = new FeaturePageFixtures.Environment();
        window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), environment);
        EnvironmentGroup[] Rows(Func<string, EnvironmentCheck> row) => [new(LocalizedText.Literal("TIA Portal"), [row("installations"), row("membership")])];
        environment.Replace(Rows(EnvironmentCheckCatalogue.Unchecked)); WpfContext.Drain();
        int before = environment.RecheckCount;
        string text = "";
        window.EnvironmentContent.ShowFeedback = (model, _) =>
        {
            Assert.Equal(before + 1, environment.RecheckCount);
            Assert.Contains(Loc.Current["Feedback.ChecksNotRun"], model.Text);
            model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(model.Text)) text = model.Text; };
            environment.Replace(Rows(EnvironmentCheckCatalogue.Checking)); WpfContext.Drain();
            Assert.Contains(Loc.Current["Feedback.ChecksRunning"], text);
            Assert.Contains(Loc.Current.T("Feedback.TextReleases", Loc.Current["Env.Checking"]), text);
            Assert.DoesNotContain(Loc.Current["Feedback.NoFindings"], text);
            environment.Findings = [Installed];
            environment.Replace(Rows(id => EnvironmentCheckCatalogue.Row(new(id, Core.Environment.EnvironmentFindingStatus.Pass, "Pass"))));
            WpfContext.Drain();
            Assert.Contains(Loc.Current["Feedback.NoFindings"], text);
            Assert.Contains("V21", text);
        };
        UnifiedDesktopTests.ClickControl(window.EnvironmentContent.FeedbackButton);
        Assert.NotEmpty(text);
    });

    [Fact]
    public void Every_export_passes_the_checks_the_setup_role_does_not_need() => WithPage(AppLanguage.English, (window, diagnostics) =>
    {
        window.Features.CheckPage.Export();
        Assert.Equal(window.Features.CheckPage.Wizard.ChecksNotNeeded, diagnostics.NotNeeded);
        Assert.NotNull(diagnostics.NotNeeded);
    });

    private static readonly Core.Environment.EnvironmentFinding Installed = new("installations", Core.Environment.EnvironmentFindingStatus.Pass, "Pass")
        { ReleaseStates = new System.Collections.Generic.Dictionary<string, string> { ["20"] = "installed", ["21"] = "installed" } };

    private void WithPage(AppLanguage language, Action<MainWindow, FeaturePageFixtures.Diagnostics> test) => wpf.RunWithLanguage(language, () =>
    {
        var diagnostics = new FeaturePageFixtures.Diagnostics();
        var window = new MainWindow(ProjectPageTestSupport.Model(release: "21"), false, FeaturePageFixtures.Approvals(false), diagnostics);
        try
        {
            var journal = new FeaturePageFixtures.Journal();
            journal.Replace([Failed, Failed with { RequestId = "fine", JournalKey = "fine", Result = CallResult.Success,
                    Outcome = "succeeded", ErrorCode = "" },
                Failed with { RequestId = "lost", JournalKey = "lost", Tool = "ImportBlock", Result = CallResult.Unknown, Outcome = "unknown",
                    ErrorCode = "OUTCOME_UNKNOWN", Time = Failed.Time.AddMinutes(-3) }]);
            window.ConfigureFeaturePages(journal, new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment { Findings = [Installed] });
            window.Features.CheckPage.CopyText = _ => throw new InvalidOperationException("unexpected copy");
            window.Features.CheckPage.Host.OpenPage = _ => throw new InvalidOperationException("unexpected page");
            test(window, diagnostics);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(AppLanguage.Chinese, "Light")]
    [InlineData(AppLanguage.Chinese, "Dark")]
    [InlineData(AppLanguage.Chinese, "HighContrast")]
    [InlineData(AppLanguage.English, "Light")]
    [InlineData(AppLanguage.English, "Dark")]
    public void Dialog_renders_whole_with_names_and_keyboard_order(AppLanguage language, string theme) => WithPage(language, (window, diagnostics) =>
    {
        var themes = ThemeManager.Current;
        var previous = (themes.Theme, themes.HighContrastOverride);
        themes.HighContrastOverride = theme == "HighContrast"; themes.Theme = theme == "Dark" ? AppTheme.Dark : AppTheme.Light;
        using var trace = new BindingPathTests.BindingTrace();
        using var model = window.Features.CheckPage.CreateFeedback();
        var dialog = new FeedbackDialog(model);
        try
        {
            WpfContext.ShowWindow(dialog); WpfContext.Settle(dialog);
            Assert.True(dialog.Description.IsFocused);
            Capture("empty");
            dialog.Description.Text = language == AppLanguage.Chinese ? "编译后提示有错误，但 TIA 里看不到。" : "Compiling reports errors that TIA does not show.";
            dialog.FailedCall.SelectedIndex = 1;
            WpfContext.Settle(dialog);
            Capture("call");

            Assert.Equal(Loc.Current["Feedback.Title"], AutomationProperties.GetName(dialog));
            foreach (var control in new Control[] { dialog.Description, dialog.FailedCall, dialog.Preview, dialog.ExportAction, dialog.CloseAction,
                dialog.IssueAction, dialog.CopyAction })
            {
                string name = UIElementAutomationPeer.CreatePeerForElement(control).GetName();
                Assert.NotEmpty(name); Assert.DoesNotContain("_", name); Assert.DoesNotContain("[", name);
            }
            foreach (var element in DesktopCapture.Descendants<FrameworkElement>(dialog.Card).Where(e => e is TextBlock or Button && e.IsVisible))
                Assert.True(element.TranslatePoint(new Point(element.ActualWidth, 0), dialog.Card).X <= dialog.Card.ActualWidth + 1, element.ToString());
            Assert.True(dialog.ActualHeight <= 640, "The dialog does not fit the smallest window: " + dialog.ActualHeight);

            UIElement current = dialog.Description;
            foreach (var next in new UIElement[] { dialog.FailedCall, dialog.Preview, dialog.ExportAction, dialog.CloseAction, dialog.IssueAction,
                dialog.CopyAction })
            {
                Assert.True(current.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
                Assert.Same(next, FocusManager.GetFocusedElement(dialog));
                current = next;
            }
            Assert.True(dialog.CloseAction.IsCancel && dialog.CopyAction.IsDefault);
            var source = PresentationSource.FromVisual(dialog);
            foreach (string key in new[] { "t", "g", "e", "c" }) Assert.True(AccessKeyManager.IsKeyRegistered(source, key), key);
            string? copied = null;
            window.Features.CheckPage.CopyText = text => copied = text;
            AccessKeyManager.ProcessKey(source, "t", false);
            Assert.Equal(dialog.Preview.Text, copied);
            Assert.Equal(Loc.Current["Toast.Copied"], dialog.StatusLine.Text);

            UnifiedDesktopTests.ClickControl(dialog.ExportAction); WpfContext.Drain();
            Assert.False(dialog.ExportAction.IsEnabled);
            Assert.Equal(diagnostics.Progress.Step.Resolve(), dialog.StatusLine.Text);
            diagnostics.Complete(); WpfContext.Settle(dialog);
            Assert.Equal(Loc.Current.T("Feedback.Saved", "TIA-Diagnostics-20261004.zip"), dialog.StatusLine.Text);
            Capture("exported");
            UnifiedDesktopTests.ClickControl(dialog.FolderAction);
            Assert.Equal(1, diagnostics.OpenCount);
            Assert.True(string.IsNullOrWhiteSpace(trace.Text), trace.Text);

            void Capture(string name)
            {
                if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is not { Length: > 0 } output) return;
                Directory.CreateDirectory(output);
                WorkbenchRenderTests.SaveRender((FrameworkElement)dialog.Content, Path.Combine(output, $"feedback-{name}-{language}-{theme}.png"),
                    (int)dialog.ActualWidth, (int)Math.Ceiling(dialog.ActualHeight));
            }
        }
        finally { dialog.Close(); (themes.Theme, themes.HighContrastOverride) = previous; }
    });

    [Theory]
    [InlineData(AppLanguage.Chinese)]
    [InlineData(AppLanguage.English)]
    public void Text_holds_what_the_user_sees_and_the_address_never_holds_free_text(AppLanguage language) => WithPage(language, (window, _) =>
    {
        var check = window.Features.CheckPage;
        FeedbackViewModel? shown = null;
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        window.EnvironmentContent.ShowFeedback = (model, _) =>
        {
            shown = model;
            string? copied = null, opened = null;
            check.CopyText = text => copied = text;
            check.Host.OpenPage = address => opened = address;
            Assert.Equal(new[] { null, "5d0f5c1e2b7a4c9f8e31", "lost" }, model.Calls.Select(c => c.Call?.RequestId));
            // No call is shared until the user selects one.
            Assert.DoesNotContain("CompilePlcSoftware", model.Text);
            Assert.DoesNotContain("tool=", model.IssueAddress);
            Assert.Contains(Loc.Current["Feedback.NotDescribed"], model.Text);

            model.Description = "Secret plan in " + profile + "\\Plant password=hunter22";
            model.SelectedCall = model.Calls[1];
            model.Copy(); model.OpenIssue();
            Assert.Equal(model.Text, copied);
            foreach (string text in new[] { "Secret plan", MainViewModel.AppVersion, RuntimeInformation.OSDescription, "V20", "CompilePlcSoftware",
                "COMPILE_ERRORS", Loc.Current["Engine.Error.CompileErrors"], "5d0f5c1e2b7a4c9f8e31",
                Loc.Current["Env.Membership"], Loc.Current["Feedback.ModeNetwork"] })
                Assert.Contains(text, copied);
            foreach (string text in new[] { profile, "hunter22", "Plant_Meier_Line7", "192.168.86.131" }) Assert.DoesNotContain(text, copied);
            // The release is that of the selected call, not the one selected in the window.
            Assert.Equal(ProblemReport.IssueAddress(MainViewModel.AppVersion, "20", "CompilePlcSoftware", "COMPILE_ERRORS"), opened);
            Assert.DoesNotContain("Secret", opened);

            check.Host.OpenPage = _ => throw new System.ComponentModel.Win32Exception("no browser");
            model.OpenIssue();
            Assert.Equal("no browser", model.Status);
        };
        UnifiedDesktopTests.ClickControl(window.EnvironmentContent.FeedbackButton);
        Assert.NotNull(shown);
    });

    [Fact]
    public void Page_has_the_command_below_the_export() => WithPage(AppLanguage.Chinese, (window, _) =>
    {
        var host = WorkbenchRenderTests.CreateHost(window, 1200, 780);
        window.Navigate("Environment"); WpfContext.Drain(); host.UpdateLayout();
        var page = window.EnvironmentContent;
        foreach (var button in new[] { page.RecheckButton, page.GenerateButton, page.FeedbackButton })
        {
            var viewport = DesktopCapture.Descendants<ScrollViewer>(page).First(scroll => scroll.IsAncestorOf(button));
            Assert.InRange(button.TranslatePoint(new Point(0, button.ActualHeight), viewport).Y, button.ActualHeight, viewport.ViewportHeight);
        }
        if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is { Length: > 0 } output)
        {
            Directory.CreateDirectory(output);
            WorkbenchRenderTests.SaveRender(host, Path.Combine(output, "check-page.png"), 1200, 780);
        }
        Assert.Equal("反馈问题（P）", AutomationProperties.GetName(page.FeedbackButton));
        Assert.True(page.FeedbackButton.TranslatePoint(new Point(), host).Y > page.GenerateButton.TranslatePoint(new Point(), host).Y);
    });
}
