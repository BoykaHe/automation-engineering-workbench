using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Settings;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>The automatic update check at startup can be switched off; off means no request, on keeps the previous behaviour.</summary>
[Collection(WpfCollection.Name)]
public sealed class UpdateOptOutTests(WpfContext wpf) : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "update-opt-out-" + Guid.NewGuid().ToString("N"), "ui");

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_path)!, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void Startup_check_sends_no_request_while_the_setting_is_off()
    {
        int requests = 0;
        Task Request() { requests++; return Task.CompletedTask; }
        WpfContext.Complete(ConfigurationView.RunStartupCheck(false, Request));
        Assert.Equal(0, requests);
        WpfContext.Complete(ConfigurationView.RunStartupCheck(true, Request));
        Assert.Equal(1, requests);
    }

    [Fact]
    public void Setting_defaults_to_on_and_persists_across_reload()
    {
        Assert.True(new UiSettings().AutoCheckUpdates);
        Assert.True(UiSettings.Load(_path).AutoCheckUpdates);
        new UiSettings { AutoCheckUpdates = false }.Save(_path);
        Assert.Contains("autoCheckUpdates=False", File.ReadAllText(_path));
        Assert.False(UiSettings.Load(_path).AutoCheckUpdates);
        var reloaded = UiSettings.Load(_path); reloaded.AutoCheckUpdates = true; reloaded.Save(_path);
        Assert.True(UiSettings.Load(_path).AutoCheckUpdates);
    }

    [Theory]
    [InlineData("language=English")]
    [InlineData("autoCheckUpdates=maybe")]
    [InlineData("autoCheckUpdates=")]
    public void Missing_or_unreadable_value_keeps_the_check_on(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, content);
        Assert.True(UiSettings.Load(_path).AutoCheckUpdates);
    }

    [Fact]
    public void Unreadable_value_does_not_disable_ai_control_or_other_preferences()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, "workbenchControlEnabled=true\nautoCheckUpdates=maybe\nlanguage=Chinese\n");
        var loaded = UiSettings.Load(_path);
        Assert.True(loaded.WorkbenchControlEnabled);
        Assert.Equal(AppLanguage.Chinese, loaded.Language);
    }

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Chinese)]
    public void Toggle_is_named_in_both_languages_next_to_the_update_controls(AppLanguage language)
    {
        wpf.Run(() =>
        {
            var previous = Loc.Current.Language;
            var window = new MainWindow(ProjectPageTestSupport.Model(connected: false), false);
            try
            {
                Loc.Current.Language = language;
                WpfContext.ShowWindow(window); WpfContext.Drain();
                window.OpenSettings(); WpfContext.Drain();
                var settings = window.SettingsContent;
                settings.ShowSection("About");
                Assert.Equal(language == AppLanguage.Chinese ? "自动检查更新" : "Check for updates automatically",
                    AutomationProperties.GetName(settings.AutoCheckUpdates));
                Assert.Equal(Visibility.Visible, settings.AutoCheckUpdates.Visibility);
                Assert.True(settings.AutoCheckUpdates.IsVisible);
                Assert.Equal(App.Settings.AutoCheckUpdates, settings.AutoCheckUpdates.IsChecked);
                Assert.NotEqual("Settings.AutoCheckUpdatesHelp", Loc.Current["Settings.AutoCheckUpdatesHelp"]);
            }
            finally { Loc.Current.Language = previous; window.Close(); }
        });
    }
}
