using System.Collections.Concurrent;
using System.Threading;
using System;
using TiaOpenness.Gui.ViewModels;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TiaMcp.Versioning;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.Configuration
{
    public sealed partial class ConfigurationView
    {

        // Check for updates, then hand over to the existing updater with this window closed.
        private void ShowInstalledVersion()
        {
            settingsPage.PackageText.Text = TiaOpenness.Gui.Views.SettingsView.ReadPackageName(root);
            string? installed = preview == null ? UpdateCheck.Installed(root) : MainViewModel.AppVersion.TrimStart('v');
            settingsPage.SetUpdateAvailability(installed != null, preview == null && UpdateCheck.IsSourceRepository(root));
            if (installed == null)
                SetLocalizedText("UpdateInstalledItem", TextBlock.TextProperty, "Config.EngineOutsideBundle");
            else
                SetLocalizedText("UpdateInstalledItem", TextBlock.TextProperty, "Settings.EngineVersion", installed);
        }
        // The startup check runs only while "check for updates automatically" is on; off sends no request at all.
        private Task StartupUpdateCheck(bool automatic) => RunStartupCheck(automatic, () => { AutomaticChecksStarted++; return OnCheckUpdate(false); });
        internal static Task RunStartupCheck(bool automatic, Func<Task> check) => automatic ? check() : Task.CompletedTask;
        // Counts the automatic checks this process has started (before the source-checkout and installed-version tests), so tests can tell them apart.
        internal static int AutomaticChecksStarted { get; private set; }

        private async Task OnCheckUpdate(bool explicitRequest)
        {
            if (UpdateCheck.IsSourceRepository(root)) return;
            string? installed = UpdateCheck.Installed(root);
            if (installed == null) return;
            await CheckUpdateAsync(explicitRequest, installed, () => UpdateCheck.Latest(installed, UpdateCheck.Repository));
        }

        internal async Task CheckUpdateAsync(bool explicitRequest, string installed, Func<UpdateInfo> fetch)
        {
            var check = settingsPage.CheckUpdate;
            var runUpdate = settingsPage.RunUpdate;
            settingsPage.UpdateStateItem.Visibility = Visibility.Visible;
            check.IsEnabled = false; SetLocalizedText("UpdateStateItem", TextBlock.TextProperty, "Config.CheckingUpdate");
            try
            {
                var info = await Task.Run(fetch);
                Model.LatestUpdate = info;
                if (info.UpdateAvailable)
                {
                    var size = info.ZipSizeText.Length > 0 ? LocalizedText.Key("Config.UpdateSize", info.ZipSizeText) : LocalizedText.Empty;
                    SetLocalizedText("UpdateStateItem", TextBlock.TextProperty, "Config.UpdateAvailable", info.Latest, size);
                    if (explicitRequest) Notify(ToastKind.Info, LocalizedText.Key("Config.UpdateAvailable", info.Latest, size), "update");
                    runUpdate.Visibility = Visibility.Visible;
                    runUpdate.IsEnabled = !UpdateCheck.IsSourceRepository(root);
                    Append(Loc.Current.T("Config.UpdateAvailableLog", installed, info.Latest, size, info.ReleaseUrl));
                }
                else
                {
                    SetLocalizedText("UpdateStateItem", TextBlock.TextProperty, "Config.UpToDate", info.Tag);
                    runUpdate.Visibility = Visibility.Collapsed;
                    runUpdate.IsEnabled = false;
                    if (explicitRequest) Notify(ToastKind.Success, LocalizedText.Key("Config.UpToDate", info.Tag), "update");
                    Append(Loc.Current.T("Config.UpToDateLog", installed, info.Source));
                }
            }
            catch (Exception ex)
            {
                SetLocalizedText("UpdateStateItem", TextBlock.TextProperty, "Config.CannotCheckUpdate", ex.GetBaseException().Message);
                if (explicitRequest)
                {
                    var text = LocalizedText.Key("Config.UpdateCheckFailed", ex.GetBaseException().Message);
                    Append(text.Resolve()); Notify(ToastKind.Error, text, "update");
                }
            }
            finally { check.IsEnabled = true; }
        }
        private void OnRunUpdate()
        {
            if (CanUpdate != null && !CanUpdate()) throw new InvalidOperationException(Loc.Current["Config.FinishOperationsBeforeUpdate"]);
            if (busy) return;
            if (UpdateCheck.IsSourceRepository(root)) throw new InvalidOperationException(Loc.Current["Config.CannotUpdateSource"]);
            if (server != null && !server.HasExited) throw new InvalidOperationException(Loc.Current["Config.StopServiceBeforeUpdate"]);
            var running = UpdateCheck.RunningEngines(root);
            if (running.Count > 0)
                throw new InvalidOperationException(Loc.Current.T("Config.EnginesStillRunning", string.Join(Loc.Current["Config.ReasonSeparator"], running)));
            string updater = UpdateCheck.UpdaterPath(root);
            if (!File.Exists(updater)) throw new InvalidOperationException(Loc.Current.T("Config.UpdaterMissing", updater));
            var latest = Model.LatestUpdate;
            string target = latest != null && latest.UpdateAvailable ? latest.Latest : Loc.Current["Config.LatestVersion"];
            if (TiaOpenness.Gui.Controls.WorkbenchMessageBox
                    .Show(Window, Loc.Current.T("Config.RunUpdatePrompt", root, target), Loc.Current["Config.RunUpdateCaption"], MessageBoxButton.OKCancel,
                        MessageBoxImage.Question) != MessageBoxResult
                    .OK)
                return;
            Process.Start(UpdateCheck.Launch(root, Process.GetCurrentProcess().Id));
            Append(Loc.Current["Config.UpdaterStarted"]);
            Window.Close();
        }
    }
}
