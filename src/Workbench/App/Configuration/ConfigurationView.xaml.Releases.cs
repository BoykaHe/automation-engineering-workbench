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
            var path = TiaPathText;
            int request = ++assemblyStatusRequest;
            bool verified = path.Equals(DetectedReleasePath(release.Key), StringComparison.OrdinalIgnoreCase);
            SetAssemblyStatus(verified);
            if (preview == null && !verified && path.Length > 0) _ = VerifyAssemblyPath(release, path, request);
        }

        private async Task VerifyAssemblyPath(TiaVersionDescriptor release, string path, int request)
        {
            // Several updates follow each other closely; only the last one reads the folder, and none does once the page is closed.
            bool verified = await Task.Run(() => !closing && request == Volatile.Read(ref assemblyStatusRequest)
                && release.InstalledAs(path) == null && release.FindApiDirectory(path) != null).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (!closing && request == assemblyStatusRequest) SetAssemblyStatus(verified);
            });
        }

        private void SetAssemblyStatus(bool verified)
        {
            AssemblyStatus.Text = Loc.Current[verified ? "Config.AssembliesReady" : "Config.AssembliesMissing"];
            AssemblyStatus.SetResourceReference(TextBlock.ForegroundProperty, verified ? "Primer.ok" : "Primer.textFaint");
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
                tile.Checked += (_, _) => Model.ReleaseKey = release.Key;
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
            foreach (RadioButton tile in ReleaseTiles.Children)
            {
                var release = (TiaVersionDescriptor)tile.Content;
                SetTileDetection(tile, DetectedReleasePath(release.Key) != null);
            }
        }

        private string? DetectedReleasePath(string key) =>
            preview is { InstallationScan: null, Detected: true } && preview.ReleaseKey == key
                ? preview.InstallPath : releaseDetections?.GetValueOrDefault(key).Key;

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
            UpdateDetectionChip();
            try
            {
                var scan = ScanInstallations(preview?.InstallationScan?.DetectRelease ?? ConfigCore.DetectTia, stop.Token);
                // Hosts opening without saved settings use the result as soon as construction returns.
                // Only wait for the worker in that mode. Asynchronous completion needs the WPF dispatcher context.
                if (!waitForResults) await Dispatcher.Yield(DispatcherPriority.Normal);
                var found = waitForResults ? scan.GetAwaiter().GetResult() : await scan;
                if (stop.IsCancellationRequested || closing) return;
                releaseDetections = found;
                RefreshReleaseDetections();
                UpdateReleaseSelection();
                if (explicitRequest || pendingTiaPathRelease == SelectedVersion)
                    PresentDetection(found[SelectedVersion], explicitRequest);
                pendingTiaPathRelease = null;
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
                        UpdateDetectionChip();
                    }
                }
            }
        }

        private static void SetTileDetection(RadioButton tile, bool installed)
        {
            tile.Tag = installed;
            UpdateReleaseTileSurface(tile);
            tile.SetResourceReference(StyleProperty, installed ? "Primer.Tile" : "Primer.Tile.Muted");
            tile.SetBinding(AutomationProperties.HelpTextProperty, TrExtension.CreateBinding(installed ? "Config.Detected" : "Config.NotDetected"));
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
            tiaDetected = (bool)tile.Tag;
            UpdateDetectionLabel();
            UpdateReleaseCounts();
        }
    }
}
