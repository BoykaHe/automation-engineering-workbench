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
using TiaMcp.Core.Protocol.Locations;

namespace TiaOpenness.Gui.Configuration
{
    public sealed partial class ConfigurationView
    {
        private void LoadServer(bool loadExisting)
        {
            pendingTiaPathRelease = null;
            Model.TiaPath = Path
                .Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Siemens", "Automation", TiaVersionCatalog.Get(SelectedVersion)
                    .InstallFolder);
            Model.Address = ""; Model.Port = "8765";
            if (!loadExisting || !File.Exists(StatePath)) { DetectTiaPath(false); return; }
            var settings = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(StatePath)) ?? new ServerSettings();
            ConfigCore.EndpointPrefix(settings.Address, settings.Port);
            if (settings.EffectiveReleaseKey != SelectedVersion) throw new InvalidDataException(Loc.Current["Config.SavedReleaseMismatch"]);
            Model.TiaPath = settings.TiaPath ?? ""; Model.Address = settings.Address; Model.Port = settings.Port.ToString();
            Append(Loc.Current.T("Config.ServerLoaded", SelectedVersion));
        }
        private ServerSettings Settings()
        {
            ReadEndpoint(out int port, bind: true);
            ConfigCore.Engine(root, SelectedVersion); ConfigCore.ValidateTia(TiaPathText, SelectedVersion);
            return new ServerSettings {
                Version = TiaVersionCatalog.Get(SelectedVersion).MajorVersion, ReleaseKey = SelectedVersion, Address = AddressText, Port = port,
                    TiaPath = TiaPathText
            };
        }
        internal async Task ReviewNetworkIssue(bool firewall, Uri? checkedEndpoint)
        {
            Model.IsRemote = true;
            if (firewall && checkedEndpoint != null && Network.IsEnabled && int.TryParse(Model.Port, out var port)
                && port == checkedEndpoint.Port && string.Equals(AddressText, checkedEndpoint.Host, StringComparison.OrdinalIgnoreCase))
                await OnNetwork();
            else ServerPort.Focus();
        }

        private async Task OnNetwork() => await ConfigureNetworkPermission();

        // The network permission flow (URL reservation and LocalSubnet firewall rule) with its preview before UAC. True when the
        // elevated helper finished; false when the user cancelled or it failed (the failure is reported here).
        private async Task<bool> ConfigureNetworkPermission()
        {
            if (busy) return false;
            try
            {
                string ip = AddressText; ReadEndpoint(out int port, bind: true);
                if (!(ConfirmNetwork ?? (message => TiaOpenness.Gui.Controls.WorkbenchMessageBox
                        .Show(Window, message, Loc.Current["Config.Network"], MessageBoxButton.OKCancel, MessageBoxImage.Information)
                        == MessageBoxResult.OK))(Loc.Current["Config.NetworkPrompt"] + "\n\n"
                        + Loc.Current.T("Config.NetworkDetail", ConfigCore.Prefix(ip, port), ConfigCore.FirewallRuleName(ip, port), port)))
                    return false;
                var args = new[] { "--network", ip, port.ToString(), WindowsIdentity.GetCurrent().User?.Value ?? string.Empty };
                var info = new ProcessStartInfo(Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty,
                    string.Join(" ", args.Select(ConfigCore.Quote))) {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                SetBusy(true); SetStatus("Config.ConfiguringNetwork");
                int exitCode = await (RunElevated ?? RunElevatedHelper)(info);
                if (exitCode != 0) throw new InvalidOperationException(Loc.Current["Config.NetworkIncomplete"]);
                SetStatus("Config.NetworkConfigured"); Append(Loc.Current["Config.NetworkReady"]);
                return true;
            }
            catch (Exception ex) { Report(ex); return false; }
            finally { SetBusy(false); }
        }

        private static async Task<int> RunElevatedHelper(ProcessStartInfo info)
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException(info.FileName);
            await Task.Run(() => process.WaitForExit());
            return process.ExitCode;
        }

        // Tests replace the preview answer and the elevated helper; the product shows the dialog and runs the helper with runas.
        internal Func<string, bool>? ConfirmNetwork { get; set; }
        internal Func<ProcessStartInfo, Task<int>>? RunElevated { get; set; }
        internal Action? StartServiceOverride { get; set; }
        internal Func<string, int, string>? ProbeService { get; set; }

        // The setup wizard's VM sequence on this page's own flows: HTTP on the chosen address, the network permission with its
        // preview and UAC, the service start, then the local /mcp/health and /mcp/ready probe. Returns the probe result, or null
        // when the user cancelled or a step failed (the failure is reported on this page as usual).
        internal async Task<string?> RunGuidedRemoteSetup(string address)
        {
            Model.IsRemote = true;
            Model.Address = address;
            if (!await ConfigureNetworkPermission()) return null;
            try
            {
                if (server == null || server.HasExited) (StartServiceOverride ?? OnStartServer)();
                string ip = AddressText; ReadEndpoint(out int port);
                var probe = ProbeService ?? ConfigCore.TestRemote;
                Exception? last = null;
                // The host needs a moment before it listens.
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    try { return await Task.Run(() => probe(ip, port)); }
                    catch (Exception ex) when (ex is System.Net.WebException or InvalidOperationException or IOException)
                    { last = ex; await Task.Delay(500); }
                }
                throw new InvalidOperationException(Loc.Current.T("Config.GuidedProbeFailed", last?.Message ?? ""), last);
            }
            catch (Exception ex) { Report(ex); return null; }
        }
        private void OnStartServer()
        {
            if (server != null && !server.HasExited) throw new InvalidOperationException(Loc.Current["Config.ServiceAlreadyStarted"]);
            var settings = Settings(); ConfigCore.CheckListener(ConfigCore.Prefix(settings.Address, settings.Port));
            ConfigCore.AtomicJson(StatePath, settings);
            var info = new ProcessStartInfo(ConfigCore.Engine(root, SelectedVersion), ConfigCore.Arguments(settings, root)) {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            HostLifecycleService.PrepareWorkbenchHost(info);
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) Append(e.Data); };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) Append(e.Data); };
            process.Exited += delegate {
                // Closing the window stops the service and then releases the process object; this event and the
                // queued UI update can run after that release, so neither may touch a disposed Process.
                int? exitCode = null;
                try { exitCode = process.ExitCode; }
                catch (InvalidOperationException) /* swallow(teardown): the window already released the service process while closing */ { }
                if (exitCode.HasValue) Append(Loc.Current.T("Config.ServiceExited", exitCode.Value));
                if (!closing) Window.Dispatcher
                    .BeginInvoke(new Action(delegate {
                            if (closing) return; StartServer.IsEnabled = true; StopServer.IsEnabled = false;
                            SetReleaseEnabled(CanUpdate?.Invoke() ?? true);
                            if (exitCode is not null and not 0) Notify(ToastKind.Error, LocalizedText.Key("Config.ServiceExited", exitCode));
                            else SetStatus("Config.ServiceStopped");
                            ServiceStatus(false);
                        }));
            };
            try { if (!process.Start()) throw new InvalidOperationException(Loc.Current["Config.ServiceNotStarted"]); }
            catch { process.Dispose(); throw; }
            listeningPort = settings.Port;
            server = process;
            StartServer.IsEnabled = false; StopServer.IsEnabled = true; Model.ReleaseEnabled = false;
            process.BeginOutputReadLine(); process.BeginErrorReadLine(); SetStatus("Config.ServiceRunning");
            ServiceStatus(true);
            Append(Loc.Current["Config.CheckListening"]);
        }
        private async Task OnStopServer()
        {
            if (server == null || server.HasExited) return;
            var process = server;
            var identity = new HostLifecycleService(DataLocations.Current.WorkbenchDataDirectory, TiaOpenness.Gui.ViewModels.MainViewModel.AppVersion)
                .Discover().FirstOrDefault(host => host.Pid == process.Id && host.StartTicks == process.StartTime.ToUniversalTime().Ticks)
                ?? new VisibleHost(process.Id, process.StartTime.ToUniversalTime().Ticks, SelectedVersion, process.StartInfo.FileName,
                    root, "http", null, null, true, false);
            if (identity.CallInProgress) throw new InvalidOperationException(Loc.Current["Hosts.Busy"]);
            if (TiaOpenness.Gui.Controls.WorkbenchMessageBox
                    .Show(Window, Loc.Current["Config.StopServicePrompt"], Loc.Current["Config.StopServiceCaption"], MessageBoxButton.OKCancel, MessageBoxImage
                        .Warning) != MessageBoxResult
                    .OK)
                return;
            SetBusy(true);
            try
            {
                Func<VisibleHost, Task>? requestShutdown = identity.PipeName != null ? null : async _ => {
                    await process.StandardInput.WriteLineAsync("tiamcp.host-control/1 shutdown");
                    await process.StandardInput.FlushAsync();
                };
                await HostLifecycleService.Stop(identity, requestShutdown, target => Window.Dispatcher.InvokeAsync(() => WorkbenchMessageBox.Show(Window,
                    Loc.Current.T("Hosts.ForceConfirm", target.Display), Loc.Current["Hosts.Stop"],
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK).Task);
            }
            finally { SetBusy(false); }
        }
        // A running service vetoes this close; the controlled command stops it and closes the window again.
        private void OnClosing(object? sender, CancelEventArgs e)
        {
            if (e.Cancel || closing) return;
            if (busy)
            {
                e.Cancel = true;
                Append(Loc.Current["Config.WaitBeforeClosing"]);
                Notify(ToastKind.Warning, LocalizedText.Key("Config.WaitBeforeClosing"), "busy"); return;
            }
            if (server != null && !server.HasExited)
            {
                e.Cancel = true;
                stopServiceThenClose.Execute(null);
                return;
            }
            CancelOnClose();
        }

        // A failure is reported by the command and keeps the window open.
        private async Task StopServiceThenClose()
        {
            await OnStopServer();
            if (server != null && !server.HasExited) return;
            CancelOnClose(); Window.Close();
        }
    }
}
