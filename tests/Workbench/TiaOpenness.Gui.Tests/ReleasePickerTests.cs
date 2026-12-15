using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public class ReleasePickerTests(WpfContext wpf)
{
    [Fact]
    public void Every_release_is_selectable_and_survives_language_changes()
    {
        wpf.RunWithLanguage(AppLanguage.English, () =>
        {
            var window = new MainWindow(new TiaOpenness.Gui.ViewModels.MainViewModel(), false);
            try
            {
                var model = (MainViewModel)window.DataContext;
                var content = (FrameworkElement)window.Content;
                window.Content = null;
                var host = new Border { Child = content, DataContext = model };
                host.Measure(new Size(1200, 780));
                host.Arrange(new Rect(0, 0, 1200, 780));
                host.UpdateLayout();
                var picker = (ComboBox)ProjectPageTestSupport.Find(window, "ReleasePicker");
                Assert.Equal(9, picker.Items.Count);
                foreach (var release in model.Releases)
                {
                    picker.SelectedValue = release.Key;
                    Assert.Equal(release.Key, model.SelectedReleaseKey);
                }
                window.ShowConfiguration(false);
                var configuration = window.Configuration!;
                RadioButton Tile(string key) => configuration.ReleaseTiles.Children.Cast<RadioButton>()
                    .Single(tile => ((TiaMcp.Versioning.TiaVersionDescriptor)tile.Content).Key == key);
                // The list and the release tile name an unverified release as such, in the current language.
                foreach (var language in new[] { AppLanguage.Chinese, AppLanguage.English })
                {
                    Loc.Current.Language = language;
                    foreach (var release in model.Releases)
                    {
                        string label = release.DisplayName + (release.Key != "21.1" ? ""
                            : language == AppLanguage.Chinese ? "（未经真机验证）" : " (not verified on a real machine)");
                        var text = (TextBlock)picker.ItemTemplate.LoadContent();
                        text.DataContext = release;
                        WpfContext.Drain();
                        Assert.Equal(label, text.Text);
                        Assert.Equal(label, System.Windows.Automation.AutomationProperties.GetName(Tile(release.Key)));
                    }
                }
                picker.SelectedValue = "15.1";
                Assert.True(Tile("15.1").IsEnabled);
                Assert.True(Tile("15.1").IsHitTestVisible);
                Assert.True(Tile("15.1").IsChecked);
                Assert.Equal("15.1", configuration.SelectedReleaseKey);
                Tile("20").IsChecked = true;
                Assert.Equal("20", model.SelectedReleaseKey);
                Assert.Equal("20", picker.SelectedValue);
                picker.SelectedValue = "15.1";
                Assert.Equal("15.1", configuration.SelectedReleaseKey);
                Loc.Current.Language = AppLanguage.Chinese;
                Assert.Equal("15.1", model.SelectedReleaseKey);
                Assert.Equal("15.1", configuration.SelectedReleaseKey);
                Assert.True(model.CanSelectRelease);
            }
            finally { window.Close(); }
        });
    }
}
