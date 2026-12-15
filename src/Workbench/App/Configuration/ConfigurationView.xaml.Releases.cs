using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Threading;
using System;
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
using System.Windows.Data;
using System.Windows.Controls;
using System.Windows.Automation;
using TiaOpenness.Gui;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TiaMcp.Versioning;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Common;
using System.Windows.Controls.Primitives;
using ToolUsageCatalog = TiaMcp.Logic.ToolUsageCatalog;

namespace TiaOpenness.Gui.Configuration
{
    public sealed partial class ConfigurationView
    {
        private void UpdateReleaseCounts()
        {
            var counts = ReleaseCounts.GetOrAdd(SelectedVersion, static key => {
                var entries = ToolUsageCatalog.ProfileEntries(key);
                return (entries.Count(entry => entry!["profiles"]!.AsArray().Any(profile => (string?)profile == "lite")), entries.Count);
            });
            LiteCount.Text = counts.Lite + " lite";
            ToolCount.Text = counts.Tools + " tools";
            LiteCount.ToolTip = Loc.Current.T("Config.LiteCount", counts.Lite);
            ToolCount.ToolTip = Loc.Current.T("Config.ToolCount", counts.Tools);
        }

        private void UpdateAssemblyStatus()
        {
            var release = TiaVersionCatalog.Get(SelectedVersion);
            string path = TiaPathText;
            int request = ++assemblyStatusRequest;
            Model.InstallName = "TIA Portal " + release.Label(Loc.Current.IsChinese);
            if (scanCancellation != null) ShowInstall(false, "");
            else if (path.Length > 0 && path.Equals(DetectedReleasePath(release.Key), StringComparison.OrdinalIgnoreCase)) ShowInstall(true, "");
            else if (preview is { InstallationScan: null }) ShowInstall(false, Loc.Current.T("Config.InstallMissing", Model.InstallName));
            else _ = VerifyInstall(release, path, request);
        }

        private async Task VerifyInstall(TiaVersionDescriptor release, string path, int request)
        {
            // Several updates follow each other closely; only the last one reads the folder, and none does once the page is closed.
            string? problem = await Task.Run(() => closing || request != Volatile.Read(ref assemblyStatusRequest) ? null : InstallProblemOf(release, path))
                .ConfigureAwait(false);
            if (problem != null) await Dispatcher.InvokeAsync(() =>
            {
                if (!closing && request == assemblyStatusRequest) ShowInstall(problem.Length == 0, problem);
            });
        }

        // Why the service of this release cannot use the folder; the same checks as ConfigCore.ValidateTia, with what to do about it.
        private static string InstallProblemOf(TiaVersionDescriptor release, string path)
        {
            string name = "TIA Portal " + release.Label(Loc.Current.IsChinese);
            if (release.InstalledAs(path) is { } other) return Loc.Current.T("Config.InstallOther", "TIA Portal " + other.Label(Loc.Current.IsChinese), name);
            if (release.FindApiDirectory(path) != null) return "";
            return Loc.Current.T(Directory.Exists(path) ? "Config.InstallWithoutApi" : "Config.InstallMissing", name);
        }

        private void ShowInstall(bool ready, string problem)
        {
            Model.InstallReady = ready;
            // In the remote mode the release may be installed on the other computer, so nothing is missing here.
            Model.InstallProblem = Remote ? "" : problem;
            if (problem.Length > 0) Model.EditingInstall = true;
        }

        private void OnChangeInstall(object sender, RoutedEventArgs e)
        {
            // After the field is shown.
            if (Model.EditingInstall) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { TiaPath.Focus(); TiaPath.SelectAll(); });
        }

        private void InitializeReleaseTiles()
        {
            ReleaseTiles.SizeChanged += (_, e) => ReleaseTiles.Columns = e.NewSize.Width >= 720 ? 9 : 5;
            foreach (var release in TiaVersionCatalog.All.Where(release => release.IsRunnable))
            {
                var tile = new RadioButton {
                    Content = release, ContentTemplate = (DataTemplate)FindResource("Configuration.Release"),
                    Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(6, 8, 6, 8), MinHeight = 52,
                    VerticalAlignment = VerticalAlignment.Stretch
                };
                ContrastSelection.SetActive(tile, false);
                tile.SetBinding(AutomationProperties.NameProperty, ReleaseLabel(release));
                if (!release.RealMachineVerified) tile.SetBinding(ToolTipProperty, ReleaseLabel(release));
                tile.Checked += (_, _) =>
                {
                    Model.ReleaseKey = release.Key;
                    if (Model.ReleaseKey != release.Key) UpdateReleaseSelection();
                };
                tile.Click += (_, _) => ChooseRelease();
                ReleaseTiles.Children.Add(tile);
            }
            RefreshReleaseDetections();
            UpdateReleaseSelection();
        }

        private static MultiBinding ReleaseLabel(TiaVersionDescriptor release) => new()
        {
            Converter = new AccessibleNameConverter(),
            Bindings = { new Binding { Source = release }, new Binding(nameof(Loc.Language)) { Source = Loc.Current } },
        };

        private void RefreshReleaseDetections()
        {
            UpdateInstalled();
            foreach (RadioButton tile in ReleaseTiles.Children)
            {
                var release = (TiaVersionDescriptor)tile.Content;
                SetTileDetection(tile, DetectedReleasePath(release.Key) != null);
                tile.IsEnabled = Model.Installed.CanSelect(release.Key);
            }
        }

        private string? DetectedReleasePath(string key) =>
            preview is { InstallationScan: null, Detected: true } && preview.ReleaseKey == key
                ? preview.InstallPath : releaseDetections == null ? null : Detection(key).Key;

        internal static Task<Dictionary<string, KeyValuePair<string?, string>>> ScanInstallations(
            Func<string, KeyValuePair<string?, string>> detectRelease, CancellationToken token) => Task.Run(() =>
        {
            var found = new Dictionary<string, KeyValuePair<string?, string>>();
            foreach (var release in TiaVersionCatalog.Runnable)
            {
                token.ThrowIfCancellationRequested();
                found.Add(release.Key, detectRelease(release.Key));
            }
            return found;
        }, token);

        private void StartInstallationScan(bool explicitRequest, bool waitForResults = false)
        {
            if (closing) return;
            if (preview is { InstallationScan: null })
            {
                RefreshReleaseDetections();
                UpdateReleaseSelection();
                UseInstalledRelease();
                return;
            }
            scanCancellation?.Cancel();
            InstallationScanTask = RunInstallationScan(explicitRequest, waitForResults);
        }

        private async Task RunInstallationScan(bool explicitRequest, bool waitForResults)
        {
            using var stop = new CancellationTokenSource();
            scanCancellation = stop;
            DetectTia.IsEnabled = false;
            UpdateAssemblyStatus();
            try
            {
                var scan = ScanInstallations(preview?.InstallationScan?.DetectRelease ?? ConfigCore.DetectTia, stop.Token);
                var chosen = new Dictionary<string, string>(foldersByHand);
                var facts = Task.Run(() => ReadSavedFacts(chosen), stop.Token);
                // Hosts opening without saved settings use the result as soon as construction returns.
                // Only wait for the worker in that mode. Asynchronous completion needs the WPF dispatcher context.
                if (!waitForResults) await Dispatcher.Yield(DispatcherPriority.Normal);
                var found = waitForResults ? scan.GetAwaiter().GetResult() : await scan;
                var saved = waitForResults ? facts.GetAwaiter().GetResult() : await facts;
                if (stop.IsCancellationRequested || closing) return;
                releaseDetections = found;
                foreach (var gone in chosen.Where(entry => !saved.Folders.ContainsKey(entry.Key) && foldersByHand.GetValueOrDefault(entry.Key) == entry.Value))
                    foldersByHand.Remove(gone.Key);
                UseSavedFacts(saved);
                RefreshReleaseDetections();
                UpdateReleaseSelection();
                if (explicitRequest || pendingTiaPathRelease == SelectedVersion)
                    PresentDetection(Detection(SelectedVersion), explicitRequest);
                pendingTiaPathRelease = null;
                UseInstalledRelease();
                TakeOverSavedService();
            }
            catch (Exception ex)
            {
                if (!stop.IsCancellationRequested && !closing) Report(ex);
            }
            finally
            {
                if (scanCancellation == stop)
                {
                    scanCancellation = null;
                    if (!closing)
                    {
                        DetectTia.IsEnabled = !busy;
                        UpdateAssemblyStatus();
                    }
                }
            }
        }

        private static void SetTileDetection(RadioButton tile, bool installed)
        {
            tile.Tag = installed;
            UpdateReleaseTileSurface(tile);
            tile.SetResourceReference(StyleProperty, installed ? "Primer.Tile" : "Primer.Tile.Muted");
            tile.SetBinding(AutomationProperties.HelpTextProperty, TrExtension.CreateBinding(installed ? "Config.Detected" : "Config.NotInstalledHere"));
        }

        private static void UpdateReleaseTileSurface(RadioButton tile)
        {
            bool selected = tile.IsChecked == true;
            tile.BorderThickness = new Thickness(selected ? 2 : 1);
            tile.SetResourceReference(Control.BackgroundProperty, selected || Equals(tile.Tag, true) ? "Primer.card" : "Primer.sidebar");
            tile.SetResourceReference(Control.ForegroundProperty, "Primer.text");
        }

        private RadioButton SelectedReleaseTile => ReleaseTiles.Children.Cast<RadioButton>()
            .Single(tile => ((TiaVersionDescriptor)tile.Content).Key == SelectedVersion);

        private void UpdateReleaseSelection()
        {
            var tile = SelectedReleaseTile;
            tile.IsChecked = true;
            foreach (RadioButton item in ReleaseTiles.Children) UpdateReleaseTileSurface(item);
            UpdateDetectionLabel();
            UpdateReleaseCounts();
        }
    }
}
