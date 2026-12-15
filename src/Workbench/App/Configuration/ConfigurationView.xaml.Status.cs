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
        private void UpdateLastTest()
        {
            HealthResult.Text = Loc.Current[lastTestFailed ? "Config.TestFailed" : lastTestResult == null ? "Config.NoProbe" : "Config.ProbeOk"];
            // Beside a running service the connection line below says whether it answers; here only a test by hand counts then.
            HealthResult.Visibility = lastTestResult == null && !lastTestFailed && DisplayRunning ? Visibility.Collapsed : Visibility.Visible;
            HealthResult.SetResourceReference(TextBlock.ForegroundProperty, lastTestFailed ? "Primer.destructiveText" :
                lastTestResult == null ? "Primer.textFaint" : "Primer.ok");
            TestClient.ToolTip = Loc.Current.T("Config.LastTest", lastTestResult ?? Loc.Current[lastTestFailed ? "Config.TestFailed" : "Config.TestNotRun"]);
            AutomationProperties.SetHelpText(TestClient, Loc.Current.T("Config.LastTest",
                lastTestResult ?? Loc.Current[lastTestFailed ? "Config.TestFailed" : "Mcp.TestNotRun"]));
        }
        private void UpdateLogCount()
        {
            LogCount.Text = Loc.Current.T(logEntries == 1 ? "Config.Entry" : "Config.Entries", logEntries);
        }

        // Buttons run their command from Click, so a raised Click event (UI Automation, tests) behaves like a press.
        private static void Run(ButtonBase button, AsyncCommand command) => button.Click += (_, _) => command.Execute(null);
        private AsyncCommand Command(Func<Task> action) => new(action, reportError: Report);
        private AsyncCommand Command(Action action) => new(() => { action(); return Task.CompletedTask; }, reportError: Report);
        private void Guard(Action action) { try { action(); } catch (Exception ex) { Report(ex); } }
        internal void SetStatus(string key, params object[] args) => Notify(
            key is "Config.Testing" or "Config.ConfiguringNetwork" ? ToastKind.Info : ToastKind.Success, LocalizedText.Key(key, args));
        private void Notify(ToastKind kind, LocalizedText text, string source = "configuration", LocalizedText title = default)
            => (Window as MainWindow)?.ShowToast(kind, text, source, title: title);
        internal void ServiceStatus(bool active)
        {
            // The service that answered the last test by hand is gone.
            if (!active) { lastTestResult = null; lastTestFailed = false; ProbeMetrics.Text = ""; }
            UpdateLink();
            FollowAddress();
            if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
        }
        // Mode changes only presentation; existing configuration values stay in place.
        private void Mode(bool remote)
        {
            UpdateHostsCard();
            UpdateLink();
        }
        private void UpdateHostsCard()
        {
            bool hasHosts = HostList.HasItems;
            NoHosts.Visibility = hasHosts ? Visibility.Collapsed : Visibility.Visible;
            HostList.Visibility = hasHosts ? Visibility.Visible : Visibility.Collapsed;
            // Known from the host list that is refreshed anyway: an AI client started its own host, which competes for TIA Portal.
            OldEntryNote.Visibility = HostList.Items.Cast<VisibleHost>().Any(host => host is { Transport: "stdio", WorkbenchStarted: false })
                ? Visibility.Visible : Visibility.Collapsed;
        }
        private void Append(string message)
        {
            if (closing) return;
            pendingLog.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "   " + message + Environment.NewLine);
            while (pendingLog.Count > 1000) pendingLog.TryDequeue(out _);
            if (Interlocked.Exchange(ref logQueued, 1) == 0)
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushLog));
        }
        private void FlushLog()
        {
            Interlocked.Exchange(ref logQueued, 0);
            if (closing) return;
            var batch = new StringBuilder();
            while (pendingLog.TryDequeue(out var line)) batch.Append(line);
            string message = batch.ToString();
            activityLog += message;
            if (activityLog.Length > 40000)
            {
                int start = activityLog.IndexOf('\n', activityLog.Length - 40000);
                activityLog = start < 0 ? "" : activityLog[(start + 1)..];
            }
            ActivityLog.LogText = activityLog;
            logEntries = activityLog.Count(c => c == '\n'); UpdateLogCount();
        }
        private void Report(Exception ex)
        {
            if (ex is PortUnavailableException port)
            {
                Append(port.Text.Resolve());
                NotifyServiceProblem(port.Text, port);
                return;
            }
            string message = ex.GetBaseException().Message;
            var http = ex as HttpListenerException;
            if (http != null) message = Loc.Current.T("Config.HttpListenFailed", http.NativeErrorCode, message);
            var web = ex as WebException;
            if (web != null)
            {
                var response = web.Response as HttpWebResponse;
                message = Remote ? Loc.Current.T("Config.ConnectionFailed", message) : Loc.Current.T("Config.LocalNotAnswering", AddressText, PortText);
                if (response != null) response.Close();
            }
            Append(message);
            Notify(ToastKind.Error, LocalizedText.Literal(message), title: LocalizedText.Key("Config.NeedsAttention"));
        }
        // A path edit or another settings load supersedes an automatic request waiting for the first scan.
        private void DetectTiaPath(bool explicitRequest)
        {
            if (releaseDetections != null) PresentDetection(Detection(SelectedVersion), explicitRequest);
            else if (!explicitRequest) pendingTiaPathRelease = SelectedVersion;
        }

        internal void PresentDetection(KeyValuePair<string?, string> found, bool explicitRequest)
        {
            SetTileDetection(SelectedReleaseTile, found.Key != null);
            UpdateDetectionLabel();
            if (found.Key != null) {
                Model.EditingInstall = false;
                Model.TiaPath = found.Key; Append(Loc.Current.T("Config.TiaDetected", SelectedVersion, found.Value, found.Key)); }
            if (explicitRequest)
            {
                var text = found.Key != null ? LocalizedText.Key("Config.TiaDetected", SelectedVersion, found.Value, found.Key)
                    : LocalizedText.Key("Config.TiaNotDetected", found.Value, SelectedVersion);
                if (found.Key == null) Append(text.Resolve());
                Notify(found.Key == null ? ToastKind.Warning : ToastKind.Success, text, "detect");
            }
        }
        private void SetBusy(bool value)
        {
            busy = value;
            Panes.IsEnabled = !value;
            DetectTia.IsEnabled = !value && scanCancellation == null;
            SetReleaseEnabled(CanUpdate?.Invoke() ?? true);
            if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
        }
    }
}
