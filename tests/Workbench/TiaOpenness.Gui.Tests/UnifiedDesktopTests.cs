using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Themes;
using TiaOpenness.Gui.ViewModels;
using Xunit;
using TiaOpenness.Gui.Configuration;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed partial class UnifiedDesktopTests(WpfContext wpf)
{
    private static string TextContent(TextBlock block) => new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text;

    [Theory]
    [InlineData(AppLanguage.Chinese, AppTheme.Light, false)]
    [InlineData(AppLanguage.Chinese, AppTheme.Dark, false)]
    [InlineData(AppLanguage.English, AppTheme.Light, false)]
    [InlineData(AppLanguage.English, AppTheme.Dark, false)]
    [InlineData(AppLanguage.Chinese, AppTheme.Light, true)]
    [InlineData(AppLanguage.Chinese, AppTheme.Dark, true)]
    [InlineData(AppLanguage.English, AppTheme.Light, true)]
    [InlineData(AppLanguage.English, AppTheme.Dark, true)]
    public void Engineering_renders_blocks_and_vci(AppLanguage language, AppTheme theme, bool vci)
        => new PrimerViewTests(wpf).RenderEngineeringFixture(theme, vci, language);

    [Theory]
    [InlineData(AppLanguage.Chinese, AppTheme.Light)]
    [InlineData(AppLanguage.Chinese, AppTheme.Dark)]
    [InlineData(AppLanguage.English, AppTheme.Light)]
    [InlineData(AppLanguage.English, AppTheme.Dark)]
    public void Engineering_renders_log(AppLanguage language, AppTheme theme)
        => new PrimerViewTests(wpf).RenderEngineeringFixture(theme, false, language, true);

    [Theory]
    [InlineData(AppLanguage.Chinese, AppTheme.Light)]
    [InlineData(AppLanguage.Chinese, AppTheme.Dark)]
    [InlineData(AppLanguage.English, AppTheme.Light)]
    [InlineData(AppLanguage.English, AppTheme.Dark)]
    public void Configuration_is_an_embedded_page_and_survives_navigation(AppLanguage language, AppTheme theme)
    {
        wpf.RunWithLanguage(language, () =>
        {
            var previousTheme = ThemeManager.Current.Theme;
            ThemeManager.Current.Theme = theme;
            var window = new MainWindow(new TiaOpenness.Gui.ViewModels.MainViewModel(), false);
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            var host = new Border { Child = content, DataContext = window.DataContext };
            NameScope.SetNameScope(host, NameScope.GetNameScope(window));
            try
            {
                var count = Application.Current.Windows.Count;
                window.ShowConfiguration(false);
                AssertPage(window, true);
                var page = window.Configuration!;
                host.Measure(new Size(1200, 780)); host.Arrange(new Rect(0, 0, 1200, 780)); host.UpdateLayout();
                Assert.Equal(count, Application.Current.Windows.Count);
                Assert.Same(window, page.Window);
                Assert.IsType<ConfigurationView>(page);
                Assert.Same(page, ((ContentControl)window.FindName("ConfigurationHost")).Content);
                var address = (TextBox)page.FindName("ServerAddress");
                address.Text = "192.0.2.77";
                window.ShowEngineering();
                AssertPage(window, false);
                window.ShowConfiguration(false);
                AssertPage(window, true);
                Assert.Same(page, window.Configuration);
                Assert.Equal("192.0.2.77", address.Text);
                Assert.Null(page.FindName("Close"));

                var model = (MainViewModel)window.DataContext;
                model.SelectedReleaseKey = "15.1";
                Assert.Equal("15.1", page.SelectedReleaseKey);
                model.ServiceOwnsRelease = true;
                model.SelectedReleaseKey = "21";
                Assert.Equal("15.1", model.SelectedReleaseKey);
                Assert.False(((ComboBox)ProjectPageTestSupport.Find(window, "ReleasePicker")).IsEnabled);
                model.ServiceOwnsRelease = false;
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);

                host.Measure(new Size(1200, 780)); host.Arrange(new Rect(0, 0, 1200, 780)); host.UpdateLayout();
                Assert.Equal(1106, page.ActualWidth);
                var bitmap = new RenderTargetBitmap(1200, 780, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                var output = Environment.GetEnvironmentVariable("TIA_PRIMER_SCREENSHOTS") ??
                    Path.Combine(MainWindow.FindBundleRoot(AppContext.BaseDirectory), "bin-build", "unified-desktop");
                Directory.CreateDirectory(output);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(output, $"configuration-{language}-{theme}.png"));
                encoder.Save(stream);
            }
            finally { window.Close(); ThemeManager.Current.Theme = previousTheme; }
        });
    }

    [Fact]
    public void Language_and_theme_changes_reach_the_existing_configuration_page()
    {
        wpf.RunWithLanguage(AppLanguage.English, () =>
        {
            var previousTheme = ThemeManager.Current.Theme;
            var window = new MainWindow(new TiaOpenness.Gui.ViewModels.MainViewModel(), false);
            try
            {
                window.ShowConfiguration(false);
                Loc.Current.Language = AppLanguage.Chinese;
                ThemeManager.Current.Theme = AppTheme.Dark;
                var page = window.Configuration!;
                Assert.Equal("zh-cn", page.Language.IetfLanguageTag);
                var expected = (SolidColorBrush)Application.Current.FindResource("Primer.bg");
                Assert.Same(expected, ((Panel)window.FindName("Root")).Background);
                window.Close();
                Loc.Current.Language = AppLanguage.English;
                Assert.Equal("zh-cn", page.Language.IetfLanguageTag);
            }
            finally { window.Close(); ThemeManager.Current.Theme = previousTheme; }
        });
    }

    [Theory]
    [InlineData(AppLanguage.English, AppTheme.Light, AppLanguage.Chinese, AppTheme.Dark)]
    [InlineData(AppLanguage.Chinese, AppTheme.Dark, AppLanguage.English, AppTheme.Light)]
    public void Hosted_configuration_uses_workbench_resources_in_both_directions(
        AppLanguage initialLanguage, AppTheme initialTheme, AppLanguage nextLanguage, AppTheme nextTheme)
    {
        wpf.RunWithLanguage(initialLanguage, () =>
        {
            var previousTheme = ThemeManager.Current.Theme;
            ThemeManager.Current.Theme = initialTheme;
            var window = new MainWindow(new TiaOpenness.Gui.ViewModels.MainViewModel(), false);
            try
            {
                window.ShowConfiguration(false);
                var page = window.Configuration!;
                var address = (TextBox)page.FindName("ServerAddress");
                address.Text = "192.0.2.77";
                var log = (TiaOpenness.Gui.Controls.WorkbenchLogView)page.FindName("ActivityLog"); WpfContext.Drain();
                string history = log.LogText;
                int entries = history.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length;
                var brush = ((Border)page.FindName("InstallationCard")).Background;
                bool detected = (bool)Assert.Single(page.ReleaseTiles.Children.Cast<RadioButton>(), tile => tile.IsChecked == true).Tag;

                AssertAppearance(initialLanguage);
                Loc.Current.Language = nextLanguage;
                ThemeManager.Current.Theme = nextTheme;
                AssertAppearance(nextLanguage);
                Assert.NotSame(brush, ((Border)page.FindName("InstallationCard")).Background);
                Loc.Current.Language = initialLanguage;
                ThemeManager.Current.Theme = initialTheme;
                AssertAppearance(initialLanguage);

                ((RadioButton)page.FindName("LocalNav")).IsChecked = true;
                AssertInstall();
                Loc.Current.Language = nextLanguage;
                FlushBindings();
                Assert.Equal(Loc.Current.IsChinese ? "MCP 服务" : "MCP Server", ((TextBlock)window.FindName("CurrentPageTitle")).Text);
                Assert.Equal(Loc.Current["Config.LocalTitle"], ((RadioButton)page.FindName("LocalNav")).ToolTip);
                Assert.Equal((Loc.Current["Config.HttpStopped"], Loc.Current["Config.Idle"]), (Text("TransportStatus"), (string)page.TransportStatus.ToolTip));

                void FlushBindings() => window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                string Text(string name) => TextContent((TextBlock)page.FindName(name));
                void AssertAppearance(AppLanguage language)
                {
                    window.Navigate("Mcp");
                    FlushBindings();
                    Assert.Equal(language == AppLanguage.Chinese ? "zh-cn" : "en-us", page.Language.IetfLanguageTag);
                    Assert.False(page.Resources.Contains("Primer.bg"));
                    Assert.Same(Application.Current.FindResource("Primer.card"), ((Border)page.FindName("InstallationCard")).Background);
                    Assert.Same(Application.Current.FindResource("Ui.Font"), page.FontFamily);
                    Assert.Equal(Loc.Current.IsChinese ? "MCP 服务" : "MCP Server", ((TextBlock)window.FindName("CurrentPageTitle")).Text);
                    Assert.Equal(Loc.Current["Config.RemoteTitle"], ((RadioButton)page.FindName("RemoteNav")).ToolTip);
                    Assert.Equal(Loc.Current.T(entries == 1 ? "Config.Entry" : "Config.Entries", entries), Text("LogCount"));
                    Assert.Equal(Loc.Current.T("Config.LastTest", Loc.Current["Mcp.TestNotRun"]),
                        System.Windows.Automation.AutomationProperties.GetHelpText(page.TestClient));
                    Assert.Equal(Loc.Current.T("Config.LastTest", Loc.Current["Config.TestNotRun"]), page.TestClient.ToolTip);
                    AssertInstall();
                    Assert.Equal("192.0.2.77", address.Text);
                    Assert.Equal(history, log.LogText);
                }
                void AssertInstall()
                {
                    // The folder is looked at in the background. A service on another computer needs no installation here.
                    string problem = detected || page.Model.IsRemote ? "" : Loc.Current.T("Config.InstallMissing", page.InstallName.Text);
                    var waited = System.Diagnostics.Stopwatch.StartNew();
                    while ((page.Model.InstallReady, page.Model.InstallProblem) != (detected, problem)
                        && waited.Elapsed < TiaMcp.Tests.Shared.TestDeadlines.Hang) WpfContext.Drain();
                    Assert.Equal((detected, problem), (page.Model.InstallReady, page.Model.InstallProblem));
                }
            }
            finally { window.Close(); ThemeManager.Current.Theme = previousTheme; }
        });
    }

    [Theory]
    [InlineData(AppLanguage.Chinese, "就绪。可在此页启动服务。", "已复制到剪贴板")]
    [InlineData(AppLanguage.English, "Ready. Start the service on this page.", "Copied to clipboard")]
    public void Configuration_localizes_new_messages_and_refreshes_current_status_without_rewriting_logs(
        AppLanguage language, string ready, string status)
    {
        wpf.RunWithLanguage(language, () =>
        {
            var elapsed = TimeSpan.Zero;
            var window = new MainWindow(new TiaOpenness.Gui.ViewModels.MainViewModel(), false, toastClock: () => elapsed);
            try
            {
                window.ShowConfiguration(false);
                var page = window.Configuration!;
                var log = (TiaOpenness.Gui.Controls.WorkbenchLogView)page.FindName("ActivityLog"); WpfContext.Drain();
                Assert.Contains(ready, log.LogText);
                string history = log.LogText;
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(ConfigurationView).GetMethod("SetStatus", flags)!.Invoke(page, new object[] { "Config.ConnectionCopied", Array.Empty<object>() });
                typeof(ConfigurationView).GetField("lastTestFailed", flags)!.SetValue(page, true);
                Assert.Null(page.FindName("Status"));
                Assert.Null(page.FindName("LastTest"));
                Assert.Equal(Visibility.Visible, window.Toast.Visibility);
                Assert.Equal(status, window.ToastMessage.Text);
                typeof(ConfigurationView).GetMethod("SetLocalizedText", flags)!.Invoke(page, new object[]
                {
                    "UpdateStateItem", TextBlock.TextProperty, "Config.UpdateAvailable",
                    new object[] { "9.0", LocalizedText.Key("Config.UpdateSize", "15.4 MB") },
                });

                Loc.Current.Language = language == AppLanguage.Chinese ? AppLanguage.English : AppLanguage.Chinese;
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                elapsed = TimeSpan.FromSeconds(3);
                window.TickToast();
                Assert.Equal(Visibility.Visible, window.Toast.Visibility);
                Assert.Equal(Loc.Current["Config.ConnectionCopied"], window.ToastMessage.Text);
                Assert.Equal(Loc.Current.T("Config.LastTest", Loc.Current["Config.TestFailed"]),
                    System.Windows.Automation.AutomationProperties.GetHelpText(page.TestClient));
                Assert.Equal("TIA Portal " + TiaMcp.Versioning.TiaVersionCatalog.Get(page.SelectedReleaseKey).Label(Loc.Current.IsChinese),
                    page.InstallName.Text);
                Assert.Equal(Loc.Current.T("Config.UpdateAvailable", "9.0", Loc.Current.T("Config.UpdateSize", "15.4 MB")),
                    ((TextBlock)((TiaOpenness.Gui.Views.SettingsView)window.FindName("SettingsContent")).FindName("UpdateStateItem")).Text);
                var installed = (TextBlock)((TiaOpenness.Gui.Views.SettingsView)window.FindName("SettingsContent")).FindName("UpdateInstalledItem");
                string root = MainWindow.FindBundleRoot(AppContext.BaseDirectory);
                string? version = UpdateCheck.Installed(root);
                Assert.Equal(version == null ? Loc.Current["Config.EngineOutsideBundle"] :
                    Loc.Current.T("Settings.EngineVersion", version), installed.Text);
                Assert.Equal(history, log.LogText);
                Loc.Current.Language = language;
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                Assert.Equal(Visibility.Visible, window.Toast.Visibility);
                Assert.Equal(status, window.ToastMessage.Text);
                elapsed = TimeSpan.FromSeconds(4);
                window.TickToast();
                Assert.Equal(Visibility.Collapsed, window.Toast.Visibility);
                Assert.Equal(history, log.LogText);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(AppLanguage.English, ", ", "(15.4 MB)", "; ")]
    [InlineData(AppLanguage.Chinese, "、", "（15.4 MB）", "；")]
    public void Configuration_punctuation_comes_from_the_active_catalogue(
        AppLanguage language, string list, string size, string reasons)
    {
        wpf.RunWithLanguage(language, () =>
        {
            Assert.Equal(list, Loc.Current["Config.ListSeparator"]);
            Assert.Equal(size, Loc.Current.T("Config.UpdateSize", "15.4 MB"));
            Assert.Equal(reasons, Loc.Current["Config.ReasonSeparator"]);
        });
    }

    [Fact]
    public void Bundle_lookup_does_not_depend_on_the_current_working_directory()
    {
        var root = MainWindow.FindBundleRoot(AppContext.BaseDirectory);
        Assert.Equal(root, MainWindow.FindBundleRoot(Path.Combine(root, "runtime", "studio")));
        Assert.Throws<TiaMcp.Core.Protocol.Locations.BundleResourceUnavailableException>(() => MainWindow.FindBundleRoot(Path.GetPathRoot(root)!));
    }

    [Fact]
    public void Launch_arguments_select_one_exact_release_for_both_pages()
    {
        Assert.Equal("15.1", MainWindow.InitialReleaseKey(new[] { "--openness-version", "15.1" }));
        Assert.Equal("20", MainWindow.InitialReleaseKey(new[] { "--openness-version", "20.0.0.0" }));
        Assert.Throws<ArgumentException>(() => MainWindow.InitialReleaseKey(new[] { "--openness-version", "22" }));
        Assert.Throws<ArgumentException>(() => MainWindow.InitialReleaseKey(new[] { "--openness-version" }));
    }

    [Fact]
    public void Busy_operations_keep_the_window_and_configuration_alive_until_finished()
    {
        wpf.Run(() =>
        {
            var window = new MainWindow(new TiaOpenness.Gui.ViewModels.MainViewModel(), false);
            var model = (MainViewModel)window.DataContext;
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            window.ShowConfiguration(false);
            var page = window.Configuration!;
            var setBusy = page.GetType().GetMethod("SetBusy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            try
            {
                setBusy.Invoke(page, new object[] { true });
                window.ShowEngineering();
                Assert.False(model.CanSelectRelease);
                window.Close();
                Assert.False(closed);
                setBusy.Invoke(page, new object[] { false });
                Assert.True(model.CanSelectRelease);

                typeof(TiaOpenness.Gui.Services.WorkbenchActivity).GetProperty(nameof(MainViewModel.Busy))!.SetValue(model.Activity, true);
                window.Close();
                Assert.False(closed);
                typeof(TiaOpenness.Gui.Services.WorkbenchActivity).GetProperty(nameof(MainViewModel.Busy))!.SetValue(model.Activity, false);
                page.GetType().GetMethod("Append", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(page, new object[] { "operation completed after cancelled close" });
                WpfContext.Drain(); Assert.Contains("operation completed after cancelled close", page.ActivityLogText);
                window.Close();
                WpfContext.Drain(); // the close completes after the asynchronous MCP detach
                Assert.True(closed);
            }
            finally
            {
                if (!closed)
                {
                    setBusy.Invoke(page, new object[] { false });
                    typeof(TiaOpenness.Gui.Services.WorkbenchActivity).GetProperty(nameof(MainViewModel.Busy))!.SetValue(model.Activity, false);
                    window.Close();
                }
            }
        });
    }
}
