using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using TiaMcp.Tests.Shared;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// The screens of the one-button setup in the real window, with the scripted computer of OneClickSetupTests.
[Collection(WpfCollection.Name)]
public sealed class OneClickSetupViewTests(WpfContext wpf)
{
    [Theory]
    [InlineData(AppLanguage.Chinese, "Light", 1200, 780)]
    [InlineData(AppLanguage.Chinese, "Dark", 1200, 780)]
    [InlineData(AppLanguage.Chinese, "Light", 1024, 640)]
    [InlineData(AppLanguage.Chinese, "Dark", 1024, 640)]
    [InlineData(AppLanguage.Chinese, "HighContrast", 1200, 780)]
    [InlineData(AppLanguage.English, "Light", 1024, 640)]
    [InlineData(AppLanguage.English, "Dark", 1200, 780)]
    public void Every_screen_renders_whole(AppLanguage language, string theme, int width, int height) => wpf.RunWithLanguage(language, () =>
    {
        var themes = ThemeManager.Current;
        var previous = (themes.Theme, themes.HighContrastOverride);
        themes.HighContrastOverride = theme == "HighContrast"; themes.Theme = theme == "Dark" ? AppTheme.Dark : AppTheme.Light;
        using var trace = new BindingPathTests.BindingTrace();
        var computer = new OneClickSetupTests.Computer(SetupWizardRole.VirtualMachine) { Installed = ["20", "21"] };
        var window = Window(computer);
        try
        {
            var guide = window.Features.CheckPage.Wizard;
            var setup = guide.OneClick;
            var host = WorkbenchRenderTests.CreateHost(window, width, height);
            var view = window.EnvironmentContent.SetupWizard.OneClick;
            void Capture(string name, string? title = null)
            {
                guide.PageVisible = true; guide.RefreshAll();
                host.UpdateLayout(); WpfContext.Drain(); host.UpdateLayout();
                if (title != null) Assert.Equal(title, view.ScreenTitle.Text);
                Assert.True(view.ActualWidth > 0);
                Assert.All(Descendants<Button>(view).Where(button => button.Visibility == Visibility.Visible),
                    button => Assert.NotEmpty(AutomationProperties.GetName(button)));
                foreach (var element in Descendants<FrameworkElement>(view.OneClickPanel)
                    .Where(e => e is TextBlock or TextBox or ComboBox or Button or RadioButton && e.ActualWidth > 0))
                    Assert.True(element.TranslatePoint(new Point(element.ActualWidth, 0), view.OneClickPanel).X <= view.OneClickPanel.ActualWidth + 1,
                        name + ": " + element);
                if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is not { Length: > 0 } output) return;
                Directory.CreateDirectory(output);
                WorkbenchRenderTests.SaveRender(host, Path.Combine(output, $"oneclick-{name}-{language}-{theme}-{width}.png"), width, height);
            }
            window.Navigate("Environment");
            Capture("0-checking", Loc.Current["Env.OneClickTitle"]);
            computer.Recheck(); WpfContext.Drain();
            Capture("1-start");
            computer.Break(OneClickPart.Group, "change"); computer.Break(OneClickPart.Service, "change"); computer.Break(OneClickPart.Access, "change");
            computer.Recheck(); WpfContext.Drain();
            setup.Choose(SetupWizardRole.SameComputer);
            Capture("2-start-this-computer");
            Assert.Equal((Visibility.Visible, false), (view.ChangeLine.Visibility, view.NetworkLine.IsVisible));
            computer.Cards.Add("10.0.0.5");
            setup.Choose(SetupWizardRole.VirtualMachine);
            Assert.False(view.NetworkDetails.IsExpanded || view.AddressHelp.IsExpanded);
            Capture("3-start-other-computer-no-address");
            Assert.Equal(Loc.Current["Env.OneClickNeedAddress"], view.StartHint.Text);
            computer.Gateway = "192.168.56.10"; guide.ScanAddresses();
            Capture("3-start-other-computer");
            view.NetworkDetails.IsExpanded = view.AddressHelp.IsExpanded = true;
            Capture("3-start-other-computer-details");
            Assert.Equal(guide.NetworkExposure, view.NetworkExposure.Text);
            view.NetworkDetails.IsExpanded = view.AddressHelp.IsExpanded = false;
            guide.SelectedAddress = guide.Addresses.Single(address => address.Address == "192.168.56.10");

            computer.Reached = part => { if (part == OneClickPart.Service) Capture("4-running", Loc.Current["Env.OneClickRunning"]); };
            computer.TiaRuns = false; computer.Answers.Enqueue("yes"); computer.Answers.Enqueue("all");
            setup.Start();
            Until(() => setup.IsStartTia);
            Capture("6-start-tia", setup.Title);
            computer.TiaRuns = true; computer.Reached = null;
            Until(() => setup.YesOnly);
            Capture("7-tia-question-again", Loc.Current["Env.OneClickDialog"]);
            setup.ConnectAgain(); Complete(setup);
            WpfContext.Complete(guide.EvidenceRefresh);
            computer.Shell.Live.Start(); computer.Shell.Live.Show(true, "", []);
            Capture("8-done", Loc.Current["Env.OneClickDone"]);
            Assert.Equal(computer.Endpoint, view.AddressText.Text);
            Assert.True(view.AddressText.ExtentWidth <= view.AddressText.ViewportWidth + 1, "The address is cut off.");
            Assert.Equal(Visibility.Collapsed, view.ApprovalOffLine.Visibility);
            // Nothing here sees every firewall. When nobody connects for a minute, the page says where to look.
            Assert.Equal(Visibility.Collapsed, view.StillNoClientLine.Visibility);
            computer.Shell.Clock += ServiceConnectionsViewModel.WaitGrace;
            computer.Shell.Live.Show(true, "", []);
            Capture("8-done-nobody-connects");
            Assert.Equal((Visibility.Visible, Loc.Current.T("Env.OneClickStillNoClient", 8765)),
                (view.StillNoClientLine.Visibility, view.StillNoClientLine.Text));
            computer.Shell.Live.Start(); computer.Shell.Live.Show(true, "", []);
            computer.Shell.ApprovalEnabled = false;
            Capture("8-done-approval-off");
            Assert.Equal(Visibility.Visible, view.ApprovalOffLine.Visibility);

            // The question itself, while TIA Portal waits for the answer.
            computer.Break(OneClickPart.Access, "change");
            computer.Reached = part => { if (part == OneClickPart.Access) Capture("7-tia-question", Loc.Current["Env.OneClickDialog"]); };
            guide.OpenOneClick(); setup.Start(); Complete(setup);
            computer.Reached = null;
            computer.Break(OneClickPart.Access, "change");
            computer.Reached = part =>
            {
                if (part != OneClickPart.Access) return;
                setup.Cancel(); Capture("7-tia-question-cancelled", Loc.Current["Env.OneClickDialogCancelled"]);
            };
            guide.OpenOneClick(); setup.Start(); Complete(setup);
            computer.Reached = null;
            computer.Break(OneClickPart.Service, "failed");
            guide.OpenOneClick(); setup.Start(); Complete(setup);
            Capture("5-failed", Loc.Current["Env.OneClickStopped"]);
            computer.Repair(); computer.Break(OneClickPart.Group, "change"); computer.SignOutNeeded = true;
            // The retry needs more than the page had listed, so it asks again.
            setup.Start(); Complete(setup);
            Capture("1-start-changed", Loc.Current["Env.OneClickTitle"]);
            Assert.Equal(Visibility.Visible, view.NoticeBox.Visibility);
            setup.Start(); Complete(setup);
            Capture("6-sign-out", Loc.Current["Env.OneClickSignOut"]);
            Assert.True(string.IsNullOrWhiteSpace(trace.Text), trace.Text);
        }
        finally { (themes.Theme, themes.HighContrastOverride) = previous; window.Close(); }
    });

    [Fact]
    public void Without_TIA_Portal_the_page_offers_the_sample_and_the_host_path() => wpf.Run(() =>
    {
        var computer = new OneClickSetupTests.Computer(SetupWizardRole.SameComputer) { Installed = [] };
        var window = Window(computer);
        try
        {
            computer.Recheck(); WpfContext.Drain();
            var host = WorkbenchRenderTests.CreateHost(window, 1200, 780);
            window.Navigate("Environment");
            var guide = window.Features.CheckPage.Wizard;
            guide.PageVisible = true; guide.RefreshAll(); host.UpdateLayout(); WpfContext.Drain(); host.UpdateLayout();
            var view = window.EnvironmentContent.SetupWizard.OneClick;
            Assert.Equal((Visibility.Visible, Loc.Current["Env.OneClickNoTia"]), (view.NoTiaActions.Visibility, view.Found.Text));
            Assert.Equal(0, view.StartButton.ActualWidth);
            if (Environment.GetEnvironmentVariable("TIA_WORKBENCH_RENDER_DIR") is { Length: > 0 } output)
                WorkbenchRenderTests.SaveRender(host, Path.Combine(Directory.CreateDirectory(output).FullName, "oneclick-1-no-tia.png"), 1200, 780);
            UnifiedDesktopTests.ClickControl(view.SampleButton); WpfContext.Drain();
            Assert.Equal("sample", computer.Shell.Log.Single());
            UnifiedDesktopTests.ClickControl(view.HostPathButton); WpfContext.Drain();
            Assert.Equal((SetupWizardRole.Host, SetupWizardStep.Endpoint, true), (guide.Role, guide.Step, guide.ShowStepByStep));
        }
        finally { window.Close(); }
    });

    // The picture is read as one image; its drawn buttons are no controls.
    [Fact]
    public void The_picture_of_the_question_is_one_described_image() => wpf.Run(() =>
    {
        var picture = new Views.TiaQuestionPicture();
        picture.Measure(new Size(500, 300)); picture.Arrange(new Rect(picture.DesiredSize));
        var peer = UIElementAutomationPeer.CreatePeerForElement(picture);
        Assert.Equal((AutomationControlType.Image, Loc.Current["Env.OneClickPicture"], false),
            (peer.GetAutomationControlType(), peer.GetName(), peer.IsKeyboardFocusable()));
        Assert.True(peer.GetChildren() is null or { Count: 0 });
        Assert.Empty(Descendants<Control>(picture).Where(control => control.Focusable));
    });

    // After the sign-out the first start goes to the page whose checks continue the setup; every other start stays where it is.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_start_after_the_sign_out_opens_the_page_that_continues(bool waiting) => wpf.Run(() =>
    {
        string state = Path.Combine(Path.GetTempPath(), "one click " + Guid.NewGuid().ToString("N"), "setup-wizard.json");
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        try
        {
            window.WizardStore = new SetupWizardStore(state);
            window.WizardStore.Save(new(SetupWizardRole.SameComputer, SetupWizardStep.Membership, false, true, true, waiting
                ? new(System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value, SetupWizardRole.SameComputer, "21", "", "8765", "access",
                    DateTimeOffset.UtcNow.AddHours(1), TiaOpenness.Core.Environment.WindowsEnvironmentSources.ComputerId()) : null));
            string before = window.CurrentPage;
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment());
            window.ShowSetupWizardNotice(); WpfContext.Drain();
            Assert.Equal(waiting ? "Environment" : before, window.CurrentPage);
            Assert.Equal((waiting, !waiting), (window.Features.CheckPage.Wizard.OneClick.IsSignOut, window.Features.CheckPage.Wizard.OneClick.IsStart));
        }
        finally { window.Close(); Directory.Delete(Path.GetDirectoryName(state)!, true); }
    });

    [Fact]
    public void Settings_opens_the_button_or_the_steps() => wpf.Run(() =>
    {
        var window = Window(new OneClickSetupTests.Computer(SetupWizardRole.SameComputer));
        try
        {
            var guide = window.Features.CheckPage.Wizard;
            foreach (bool steps in new[] { true, false })
            {
                guide.Dismiss(); window.OpenSettings();
                var settings = (Views.SettingsView)window.FindName("SettingsContent");
                UnifiedDesktopTests.ClickControl(steps ? settings.OpenSetupSteps : settings.ReopenSetupGuide); WpfContext.Drain();
                Assert.Equal((false, "Environment", steps, !steps), (window.SettingsOpen, window.CurrentPage, guide.ShowStepByStep, guide.ShowOneClick));
                guide.OpenOneClick();
            }
        }
        finally { window.Close(); }
    });

    internal static MainWindow Window(OneClickSetupTests.Computer computer)
    {
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), computer);
        window.Features.CollaborationPage.Release = "21";
        var guide = window.Features.CheckPage.Wizard;
        guide.Shell = computer.Shell;
        guide.PortalRunning = () => computer.TiaRuns;
        guide.OneClick.PollDelay = TimeSpan.FromMilliseconds(5);
        guide.OneClick.VirtualMachine = () => false;
        return window;
    }

    internal static void Complete(OneClickSetupViewModel setup)
    { WpfContext.Complete(setup.Run.WaitAsync(TestDeadlines.Hang)); WpfContext.Drain(); }

    internal static void Until(Func<bool> reached)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!reached()) { Assert.True(waited.Elapsed < TestDeadlines.Hang); WpfContext.Drain(); }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject => DesktopCapture.Descendants<T>(root);
}

// Keyboard focus needs a shown window; registered in TimeSensitiveTests.
[Collection(WpfCollection.Name)]
public sealed class OneClickSetupFocusTests(WpfContext wpf)
{
    [Fact]
    public void The_focus_moves_to_what_needs_the_user_and_never_away_from_another_page() => wpf.Run(() =>
    {
        var computer = new OneClickSetupTests.Computer(SetupWizardRole.SameComputer) { TiaRuns = false };
        computer.Break(OneClickPart.Access, "change");
        var window = OneClickSetupViewTests.Window(computer);
        try
        {
            computer.Recheck(); window.Navigate("Environment");
            WpfContext.ShowWindow(window); WpfContext.Drain();
            var guide = window.Features.CheckPage.Wizard;
            var setup = guide.OneClick;
            var view = window.EnvironmentContent.SetupWizard.OneClick;
            UnifiedDesktopTests.ClickControl(view.HereCard); WpfContext.Drain();
            var announced = new List<string>();
            void Announced(FrameworkElement element) => announced.Add(element.Name);
            Controls.AccessibleStatus.Announced += Announced;
            try
            {
                // "Yes" only: the note is read out and its button has the focus. A failure reads its reason out.
                computer.TiaRuns = true; computer.Answers.Enqueue("yes"); computer.Answers.Enqueue("no");
                UnifiedDesktopTests.ClickControl(view.StartButton);
                OneClickSetupViewTests.Until(() => setup.YesOnly);
                WpfContext.Drain();
                Assert.Same(view.ConnectAgainButton, FocusManager.GetFocusedElement(window));
                Assert.Contains(nameof(view.YesOnlyText), announced);
                announced.Clear();
                UnifiedDesktopTests.ClickControl(view.ConnectAgainButton);
                OneClickSetupViewTests.Complete(setup); WpfContext.Drain();
                Assert.Contains(nameof(view.RowList), announced);
                Assert.Equal(setup.Rows[3].AccessibleName, AutomationProperties.GetName(view.RowList));
                Assert.Contains(Loc.Current["Env.WizardAttachDenied"], AutomationProperties.GetHelpText(view.ScreenTitle));
                // Windows can keep the window where it is; then the page says where to find it.
                computer.TiaInFront = false; setup.ShowTia(); WpfContext.Drain();
                Assert.Equal(Visibility.Visible, view.TiaRefusedNote.Visibility);
                computer.TiaRuns = false; guide.OpenOneClick(); WpfContext.Drain();
            }
            finally { Controls.AccessibleStatus.Announced -= Announced; }
            view.StartButton.Focus();
            UnifiedDesktopTests.ClickControl(view.StartButton);
            OneClickSetupViewTests.Until(() => setup.IsStartTia);
            WpfContext.Drain();
            Assert.Same(view.ScreenTitle, FocusManager.GetFocusedElement(window));
            // The user works on another page meanwhile: the setup goes on and leaves the focus there.
            window.Navigate("Log"); WpfContext.Drain();
            var elsewhere = FocusManager.GetFocusedElement(window);
            computer.TiaRuns = true;
            OneClickSetupViewTests.Complete(setup);
            Assert.Equal((OneClickPhase.Done, "Log"), (setup.Phase, window.CurrentPage));
            Assert.Same(elsewhere, FocusManager.GetFocusedElement(window));
            window.Navigate("Environment"); WpfContext.Drain();
            UnifiedDesktopTests.ClickControl(view.FinishButton); WpfContext.Drain();
            Assert.Same(window.EnvironmentContent.SetupWizard.ReopenButton, FocusManager.GetFocusedElement(window));
        }
        finally { window.Close(); }
    });
}
