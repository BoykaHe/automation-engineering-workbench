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
using TiaOpenness.Core.Environment;

namespace TiaOpenness.Gui.Configuration
{
    // The outcome of a guided setup or probe, with the localized text the setup guide shows in its step.
    // Detail is the technical part, for a tooltip.
    internal sealed record GuidedSetupResult(bool Ready, string Message, string Detail = "");

    public sealed partial class ConfigurationView
    {
        // keepMode: another release was chosen; whether this is a local or a network service stays the user's choice.
        private void LoadServer(bool loadExisting, bool keepMode = false)
        {
            pendingTiaPathRelease = null;
            Model.TiaPath = Path
                .Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Siemens", "Automation", TiaVersionCatalog.Get(SelectedVersion)
                    .InstallFolder);
            // In the remote mode a release without a saved service keeps the address the user typed.
            if (!(keepMode && Remote)) { Model.Address = ""; Model.Port = "8765"; }
            if (!loadExisting || !File.Exists(StatePath)) { DetectTiaPath(false); return; }
            var settings = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(StatePath)) ?? new ServerSettings();
            ConfigCore.EndpointPrefix(settings.Address, settings.Port);
            if (settings.EffectiveReleaseKey != SelectedVersion) throw new InvalidDataException(Loc.Current["Config.SavedReleaseMismatch"]);
            Model.TiaPath = settings.TiaPath ?? "";
            if (!(keepMode && Remote && ConfigCore.IsLoopback(settings.Address))) ApplyEndpoint(settings, keepMode);
            Append(Loc.Current.T("Config.ServerLoaded", SelectedVersion));
        }
        // A saved service on this computer's own address belongs to the local mode, which has no address to type.
        private void ApplyEndpoint(ServerSettings settings, bool keepMode = false)
        {
            bool local = settings.Address == ConfigCore.LoopbackAddress;
            Model.Address = local ? "" : settings.Address; Model.Port = settings.Port.ToString();
            if (!keepMode) Model.IsRemote = !local;
        }
        private ServerSettings Settings()
        {
            ReadEndpoint(out int port, bind: true);
            RequireInstalled();
            ConfigCore.Engine(root, SelectedVersion); ConfigCore.ValidateTia(TiaPathText, SelectedVersion);
            return EndpointSettings(port);
        }
        private ServerSettings EndpointSettings(int port) => new() {
            Version = TiaVersionCatalog.Get(SelectedVersion).MajorVersion, ReleaseKey = SelectedVersion, Address = AddressText, Port = port,
            TiaPath = TiaPathText
        };
        internal async Task ReviewNetworkIssue(bool firewall, Uri? checkedEndpoint)
        {
            Model.IsRemote = checkedEndpoint is not { IsLoopback: true };
            if (firewall && checkedEndpoint != null && Network.IsEnabled && int.TryParse(Model.Port, out var port)
                && port == checkedEndpoint.Port && string.Equals(AddressText, checkedEndpoint.Host, StringComparison.OrdinalIgnoreCase))
                await OnNetwork();
            else ServerPort.Focus();
        }

        private async Task OnNetwork()
        {
            if (busy) return;
            try { await ConfigureNetworkPermission(); }
            catch (Exception ex) { Report(ex); }
        }

        // The network permission flow (URL reservation and LocalSubnet firewall rule) with its preview before UAC. True when the
        // elevated helper finished, false when the user cancelled the preview; a failure is thrown.
        private async Task<bool> ConfigureNetworkPermission(string change = "")
        {
            string ip = AddressText; ReadEndpoint(out int port, bind: true);
            if (ConfigCore.IsLoopback(ip)) { SetStatus("Env.LoopbackNoPermission"); return true; }
            RequireInstalled();
            string preview = Loc.Current["Config.NetworkPrompt"] + "\n\n" + change
                + Loc.Current.T("Config.NetworkDetail", ConfigCore.Prefix(ip, port), ConfigCore.FirewallRuleName(ip, port), port)
                + "\n\n" + Loc.Current["Config.NetworkExposure"]
                + ((Window as MainWindow)?.Approvals.Enabled == false ? "\n\n" + Loc.Current["Config.RemoteExposureOpen"] : "")
                + "\n\n" + Loc.Current["Config.AskAdministrator"];
            if (!(ConfirmNetwork ?? (message => WorkbenchMessageBox.Show(Window, message, Loc.Current["Config.Network"], MessageBoxButton.OKCancel,
                MessageBoxImage.Information) == MessageBoxResult.OK))(preview)) return false;
            // The address is the user's choice from here on. A failed start or closing early does not lose it, and the checks can look at it.
            // While a service of this window runs on another address, its own settings stay saved: a restart needs them.
            if (RunningPrefix() is not { } serving || serving == ConfigCore.Prefix(ip, port)) SaveServiceSettings(EndpointSettings(port));
            var args = new[] { "--network", ip, port.ToString(), WindowsIdentity.GetCurrent().User?.Value ?? string.Empty };
            var info = new ProcessStartInfo(Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty,
                string.Join(" ", args.Select(ConfigCore.Quote))) {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            SetBusy(true);
            try
            {
                SetStatus("Config.ConfiguringNetwork");
                int exitCode;
                try { exitCode = await (RunElevated ?? RunElevatedHelper)(info); }
                catch (Win32Exception declined) when (declined.NativeErrorCode == 1223)
                { throw new InvalidOperationException(Loc.Current["Config.ElevationDeclined"], declined); }
                if (exitCode != 0) throw new InvalidOperationException(Loc.Current["Config.NetworkIncomplete"]);
                SetStatus("Config.NetworkConfigured"); Append(Loc.Current["Config.NetworkReady"]);
                return true;
            }
            finally { SetBusy(false); }
        }

        private static async Task<int> RunElevatedHelper(ProcessStartInfo info)
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException(info.FileName);
            await Task.Run(() => process.WaitForExit());
            return process.ExitCode;
        }

        // The two permissions a network address needs, for exactly this address: the same readers as the environment check, which looks at the
        // address saved last.
        internal Func<string, string, NetworkPermission> ReadPermission { get; set; } = (prefix, program) =>
        {
            var sources = WindowsEnvironmentSources.Create();
            bool? url = sources.UrlReserved(prefix);
            var (allowed, blocked, known) = sources.Firewall(prefix, program);
            return new(url, blocked == null ? null : allowed, known ? blocked ?? "" : "", url == false && sources.UrlTaken(prefix),
                MaybeBlockedBy: known ? "" : blocked ?? "");
        };
        internal async Task<NetworkPermission> ReadNetworkPermission(string address, string port)
        {
            string release = SelectedVersion;
            try { return await Task.Run(() => ReadPermission(ConfigCore.EndpointPrefix(address,
                int.Parse(port, System.Globalization.CultureInfo.InvariantCulture)), ConfigCore.Engine(root, release))); }
            catch (Exception error) when (error is not OutOfMemoryException)
            { /* swallow(env-probe): what cannot be read counts as missing, and the setup then asks for it */ Append(error.Message); return NetworkPermission.NotRead(error.Message); }
        }

        // Tests replace only the dialogs, the elevated helper and the process and socket layer below.
        internal Func<string, bool>? ConfirmNetwork { get; set; }
        internal Func<ProcessStartInfo, Task<int>>? RunElevated { get; set; }
        internal Action? StartServiceOverride { get; set; }
        internal Func<Task>? StopServiceOverride { get; set; }
        internal Func<string, int, string>? ProbeService { get; set; }
        internal Func<int, PortOwner[]> ReadPortOwners { get; set; } = port => WindowsEnvironmentSources.Create().PortOwners(port);
        // The URL prefix of the service this window runs; null while it runs none.
        internal Func<string?> RunningPrefix { get; set; }

        // The address and port the service was last started with for the selected release; null when none is saved.
        internal (string Address, string Port)? SavedService()
        {
            try
            {
                if (!File.Exists(StatePath) || ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(StatePath)) is not { Address.Length: > 0 } saved)
                    return null;
                return (saved.Address, saved.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException)
            {
                /* swallow(probe-optional): a damaged file is reported by this page itself; the guide then has nothing to propose */
                return null;
            }
        }

        // Runs a step of the setup guide on this page's fields and puts the fields back unless the step keeps them.
        private async Task<GuidedSetupResult> WithGuideFields(string address, string port, Func<Task<(GuidedSetupResult Result, bool Keep)>> step)
        {
            var (remote, oldAddress, oldPort) = (Model.IsRemote, Model.Address, Model.Port);
            bool keep = false;
            try
            {
                // The port last: the local mode can bring in the installed release with its own saved port.
                if (address == ConfigCore.LoopbackAddress) Model.IsRemote = false;
                else { Model.IsRemote = true; Model.Address = address; }
                Model.Port = port;
                (var result, keep) = await step();
                return result;
            }
            finally { if (!keep) { Model.Address = oldAddress; Model.Port = oldPort; Model.IsRemote = remote; } }
        }

        // The setup guide's sequence inside the virtual machine, on this page's own flows: check the settings and the port, stop a
        // service that runs on another address, ask for the network permission (preview, then UAC), start the service and probe
        // /mcp/health and /mcp/ready. The message says what happened; nothing elevated runs before the checks pass.
        internal async Task<GuidedSetupResult> RunGuidedRemoteSetup(string address, string port)
        {
            if (busy) return new(false, Loc.Current["Config.WaitForOperation"]);
            // Once the service runs on the new address, that address is the saved one and stays, even if the probe fails.
            return await WithGuideFields(address, port, async () =>
            {
                var result = await RunGuidedSetup();
                return (result, result.Ready || RunningPrefix() is { } running && running == ConfigCore.Prefix(address, int.Parse(port,
                    System.Globalization.CultureInfo.InvariantCulture)));
            });
        }

        // The setup guide on a computer with TIA Portal and the AI client: start the service on this computer's own address. No network
        // permission, no elevation; a busy port names its owner.
        internal Task<GuidedSetupResult> RunGuidedLocalStart(string port) => RunGuidedRemoteSetup(ConfigCore.LoopbackAddress, port);

        // Ticking the guide's question is the same as turning the page's switch on for this port.
        internal void SetAutoStart(bool start, int port)
            => SaveAutoStart(start ? new(SelectedVersion, ConfigCore.LoopbackAddress, port) : null);

        private async Task<GuidedSetupResult> RunGuidedSetup()
        {
            string path = StatePath;
            (byte[] Text, DateTime Time)? before = null;
            bool changed = false, refused = false;
            try
            {
                var saved = SavedService();
                var settings = Settings();
                string prefix = ReadEndpoint(out int number, bind: true);
                string? running = RunningPrefix();
                bool local = ConfigCore.IsLoopback(AddressText);
                // A network address is kept before the port is tested. Until the new service runs, the previous choice comes back.
                if (File.Exists(path)) before = (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path));
                changed = running != prefix;
                if (!local) SaveServiceSettings(settings);
                // A loopback port is tested by the start itself, which knows which listeners are in the way.
                if (!local && (running == null || new Uri(running).Port != number) && ReadPortOwners(number) is { Length: > 0 } owners)
                    return new(false, Loc.Current.T("Config.GuidedPortUsed", number,
                        string.Join(", ", owners.Select(o => o.ProcessName).Distinct())),
                        string.Join("\n", owners.Select(o => o.ToString().Replace(PortOwner.EvidenceSeparator, ' ')).Distinct()));
                if (running != null && running != prefix)
                {
                    // The stop confirmation is the existing one; the notice says why the service restarts.
                    Append(Loc.Current.T("Config.GuidedRestart", running, prefix));
                    Notify(ToastKind.Info, LocalizedText.Key("Config.GuidedRestart", running, prefix), "guided-setup");
                    await (StopServiceOverride ?? OnStopServer)();
                    refused = RunningPrefix() != null;
                    if (refused) return new(false, Loc.Current.T("Config.GuidedStillRunning", running));
                }
                string now = AddressText + ":" + PortText;
                string change = saved is { } old && old.Address + ":" + old.Port != now
                    ? Loc.Current.T("Config.GuidedAddressChange", old.Address + ":" + old.Port, now) + "\n\n" : "";
                if (!local && !await ConfigureNetworkPermission(change))
                {
                    refused = true;
                    return new(false, Loc.Current["Config.GuidedCancelled"]);
                }
                if (RunningPrefix() == null) (StartServiceOverride ?? OnStartServer)();
                changed = false;
                return new(true, await ProbeUntilReady(AddressText, number));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Append(ex.GetBaseException().Message);
                return new(false, ex.Message, ex.InnerException?.GetBaseException().Message ?? "");
            }
            finally { if (changed && !standsIn) Guard(() => RestoreServiceSettings(path, before, refused)); }
        }

        // Whether the service this window runs answers now.
        internal async Task<GuidedSetupResult> ProbeOwnService()
        {
            if (RunningPrefix() is not { } prefix) return new(false, Loc.Current["Env.WizardServiceStopped"]);
            var uri = new Uri(prefix);
            return await Probe(uri.Host.Trim('[', ']'), uri.Port);
        }

        private async Task<GuidedSetupResult> Probe(string address, int port)
        {
            var result = await Task.Run(() => Ask(address, port));
            if (!result.Ready) Append(result.Detail);
            return result;
        }

        private GuidedSetupResult Ask(string address, int port)
        {
            try { return new(true, (ProbeService ?? ConfigCore.TestRemote)(address, port)); }
            catch (Exception ex) when (ex is WebException or InvalidOperationException or IOException)
            { return new(false, ProbeFailure(ex, address, port), ex.GetBaseException().Message); }
        }

        // "Refused" means the computer is there but nothing listens; "no answer" means it was not reached at all.
        private static string ProbeFailure(Exception error, string address, int port)
        {
            if (error is not WebException web) return error.Message;
            if (web.Response is HttpWebResponse response) return Loc.Current.T("Config.GuidedNotService", address, port, (int)response.StatusCode);
            if (ConfigCore.IsLoopback(address)) return Loc.Current.T("Config.LocalNotAnswering", address, port);
            return Loc.Current.T(web.GetBaseException() is System.Net.Sockets.SocketException {
                SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused } ? "Config.GuidedRefused" : "Config.GuidedUnreachable", address, port);
        }

        private async Task<string> ProbeUntilReady(string address, int port)
        {
            var probe = ProbeService ?? ConfigCore.TestRemote;
            Exception? last = null;
            // The service needs a moment before it listens.
            for (int attempt = 0; attempt < ProbeAttempts; attempt++)
            {
                try { return await Task.Run(() => probe(address, port)); }
                catch (Exception ex) when (ex is WebException or InvalidOperationException or IOException)
                { last = ex; await Task.Delay(ProbeDelay); }
            }
            throw new InvalidOperationException(Loc.Current.T("Config.GuidedProbeFailed", last == null ? "" : ProbeFailure(last, address, port)), last);
        }
        internal int ProbeAttempts { get; set; } = 10;
        internal TimeSpan ProbeDelay { get; set; } = TimeSpan.FromMilliseconds(500);

        // The setup guide on the host computer: use the virtual machine's address on this page and probe it. Only reads; this
        // computer's URL reservations, firewall and service are not touched.
        internal async Task<GuidedSetupResult> ProbeRemoteEndpoint(string address, string port)
        {
            return await WithGuideFields(address, port, async () =>
            {
                try
                {
                    ReadEndpoint(out int number, bind: true);
                    var result = await Probe(address, number);
                    if (result.Ready)
                    {
                        lastTestResult = result.Message; lastTestFailed = false; UpdateLink();
                        SaveConnection(address, number);
                    }
                    return (result, result.Ready);
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or IOException or UnauthorizedAccessException)
                { return (new(false, ex.Message), false); }
            });
        }
        private void OnStartServer()
        {
            if (server != null && !server.HasExited) throw new InvalidOperationException(Loc.Current["Config.ServiceAlreadyStarted"]);
            ShowServiceProblem(LocalizedText.Empty);
            try
            {
                var settings = Settings();
                // A network address is kept even when the start fails. A busy local port changes nothing that was saved.
                bool local = ConfigCore.IsLoopback(settings.Address);
                if (!local) SaveServiceSettings(settings);
                CheckPort(settings.Address, settings.Port);
                if (local) SaveServiceSettings(settings);
                var process = new Process { StartInfo = ServiceStart(settings, SelectedVersion, owned: true) };
                try { if (!process.Start()) throw new InvalidOperationException(Loc.Current["Config.ServiceNotStarted"]); }
                catch { process.Dispose(); throw; }
                OwnService(process, settings);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                ShowServiceProblem(ProblemText(error), NeedsAnotherPort(error));
                if (error is ReleaseNotInstalledException) Model.InstalledChoices = InstalledHere;
                throw;
            }
        }

        // An unchanged file only gets a new time, which tells the environment check what was started last. Starting with the Workbench would
        // otherwise leave another backup file every time.
        private void SaveServiceSettings(ServerSettings settings)
        {
            if (standsIn) return;
            if (File.Exists(StatePath) && File.ReadAllText(StatePath) == ConfigCore.Json().Serialize(settings))
                File.SetLastWriteTimeUtc(StatePath, DateTime.UtcNow);
            else ConfigCore.AtomicJson(StatePath, settings);
        }

        // The service that still runs can only be restarted with the settings it was started with. Where nothing was saved before, the new
        // address stays for the next attempt, unless the user refused it.
        private static void RestoreServiceSettings(string path, (byte[] Text, DateTime Time)? before, bool refused)
        {
            if (before is { } previous)
            {
                ConfigCore.AtomicBytes(path, previous.Text, null);
                File.SetLastWriteTimeUtc(path, previous.Time);
            }
            else if (refused) File.Delete(path);
        }

        private ProcessStartInfo ServiceStart(ServerSettings settings, string release, bool owned)
        {
            var info = new ProcessStartInfo(ConfigCore.Engine(root, release), ConfigCore.Arguments(settings, root)) {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = owned, RedirectStandardError = owned, RedirectStandardInput = owned };
            if (owned) info.StandardOutputEncoding = info.StandardErrorEncoding = Encoding.UTF8;
            HostLifecycleService.PrepareWorkbenchHost(info);
            return info;
        }

        // Takes over a service process started with ServiceStart(owned): its log, its state on the page and its end.
        private void OwnService(Process process, ServerSettings settings)
        {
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
                            // After a restart this is the end of the previous process.
                            if (closing || server != process) return; StartServer.IsEnabled = true; StopServer.IsEnabled = false;
                            SetReleaseEnabled(CanUpdate?.Invoke() ?? true);
                            if (exitCode is not null and not 0)
                            {
                                ShowServiceProblem(LocalizedText.Key("Config.ServiceExited", exitCode));
                                Notify(ToastKind.Error, LocalizedText.Key("Config.ServiceExited", exitCode));
                            }
                            else SetStatus("Config.ServiceStopped");
                            Model.Connections.Stop();
                            ServiceStatus(false);
                        }));
            };
            listeningPort = settings.Port; listeningPrefix = ConfigCore.Prefix(settings.Address, settings.Port);
            server = process;
            try { serverIdentity = (process.Id, process.StartTime.ToUniversalTime().Ticks); }
            catch (InvalidOperationException) /* swallow(probe-optional): the service already ended; its end is reported by Exited */ { serverIdentity = null; }
            ShowServiceProblem(LocalizedText.Empty);
            Model.Connections.Start();
            // The switch follows what the user starts by hand on this computer's own address. A network service leaves that choice alone.
            FollowAutoStart(settings);
            StartServer.IsEnabled = false; StopServer.IsEnabled = true; Model.ReleaseEnabled = false;
            process.BeginOutputReadLine(); process.BeginErrorReadLine(); SetStatus("Config.ServiceRunning");
            ServiceStatus(true);
            Append(Loc.Current[ConfigCore.IsLoopback(settings.Address) ? "Config.KeepWorkbenchOpen" : "Config.CheckListening"]);
            process.EnableRaisingEvents = true;
        }
        internal void FollowAutoStart(ServerSettings settings)
        {
            if (App.Settings.StartServiceWithWorkbench && !standsIn && ConfigCore.IsLoopback(settings.Address))
                SaveAutoStart(new(settings.EffectiveReleaseKey, settings.Address, settings.Port));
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
                await HostLifecycleService.Stop(identity, OwnShutdown(identity), target => Window.Dispatcher.InvokeAsync(() => WorkbenchMessageBox.Show(Window,
                    Loc.Current.T("Hosts.ForceConfirm", target.Display), Loc.Current["Hosts.Stop"],
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK).Task);
            }
            finally { SetBusy(false); }
        }
        // The service of this window can also be asked through its input, when its control pipe does not answer. Null for any other host.
        private Func<VisibleHost, Task>? OwnShutdown(VisibleHost host)
        {
            if (server is not { } process || process.Id != host.Pid) return null;
            return async target => {
                try
                {
                    if (target.PipeName != null) { await HostLifecycleService.RequestShutdown(target); return; }
                }
                catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException)
                {
                    /* swallow(native-fallback): the input line below asks the same host to stop */
                    Trace.TraceInformation("Host control pipe unavailable: {0}", error.GetType().Name);
                }
                await process.StandardInput.WriteLineAsync("tiamcp.host-control/1 shutdown");
                await process.StandardInput.FlushAsync();
            };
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
