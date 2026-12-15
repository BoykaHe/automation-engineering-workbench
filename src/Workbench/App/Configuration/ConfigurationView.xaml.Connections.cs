using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using TiaMcp.Core.Protocol.Locations;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui.Configuration;

// The service of this window beside its start and stop: why it did not start, starting it with the Workbench, and who is connected.
public sealed partial class ConfigurationView
{
    private LocalizedText serviceProblem = LocalizedText.Empty;
    private (int Pid, long StartTicks)? serverIdentity;
    private bool refreshingConnections, startingWithWorkbench;

    // Tests replace only the process and file layer.
    internal Func<(int Pid, long StartTicks)?> RunningService { get; set; }
    internal Func<IReadOnlyList<VisibleHost>> DiscoverHosts { get; set; } =
        () => new HostLifecycleService(DataLocations.Current.WorkbenchDataDirectory, MainViewModel.AppVersion).Discover();
    internal ServiceConnectionReader ConnectionReader { get; set; } = new();

    // Stays on the page until the service starts; a notice alone would be gone before the user opens the page.
    private void ShowServiceProblem(LocalizedText text, bool portInUse = false)
    {
        serviceProblem = text;
        Model.ServiceProblem = text.Resolve();
        Model.PortInUse = portInUse;
    }

    private static LocalizedText ProblemText(Exception error) => error switch
    {
        PortUnavailableException port => port.Text,
        System.Net.HttpListenerException http => LocalizedText.Key("Config.HttpListenFailed", http.NativeErrorCode, http.Message),
        _ => LocalizedText.Literal(error.GetBaseException().Message),
    };
    // Another program holds the port, so another port helps. A service of this product is managed in the host list instead.
    private static bool NeedsAnotherPort(Exception error) => error is PortUnavailableException { OwnService: false };

    private void EditPort()
    {
        (Window as MainWindow)?.Navigate("Mcp");
        // After the page is shown and the notice that asked for it has given its focus back.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { ServerPort.Focus(); ServerPort.SelectAll(); });
    }

    // The port is checked the way the host uses it, before a process starts. A busy port is named and never replaced by another one.
    private void CheckPort(string address, int port)
    {
        if (ConfigCore.IsLoopback(address))
        {
            var refused = ConfigCore.TryListen(address, port);
            if (refused != SocketError.Success) throw PortProblem(address, port, refused);
            return;
        }
        try { ConfigCore.CheckListener(ConfigCore.Prefix(address, port)); }
        // ERROR_SHARING_VIOLATION and ERROR_ALREADY_EXISTS: another listener holds the port. Anything else keeps its own message.
        catch (System.Net.HttpListenerException error) when (error.NativeErrorCode is 32 or 183)
        { throw PortProblem(address, port, SocketError.AddressAlreadyInUse); }
    }

    private PortUnavailableException PortProblem(string address, int port, SocketError refused)
    {
        var ip = System.Net.IPAddress.Parse(address);
        var owners = ReadPortOwners(port).Where(owner => owner.Covers(ip)).ToArray();
        // The service outlives a Workbench that ended unexpectedly; AI clients can still be using it.
        if (DiscoverHosts().FirstOrDefault(host => host.Transport == "http" && owners.Any(owner => owner.ProcessId == host.Pid)) is { } own)
            return new(LocalizedText.Key("Config.PortOwnService", port, own.Pid), ownService: true);
        if (owners.Length > 0)
            return new(LocalizedText.Key("Config.PortBusy", port,
                string.Join(", ", owners.Select(owner => owner.ProcessName + " (PID " + owner.ProcessId + ")").Distinct())));
        return new(refused == SocketError.AccessDenied ? LocalizedText.Key("Config.PortReserved", port) : LocalizedText.Key("Config.PortBusyUnknown", port));
    }

    // One notice for one failed start. Its action leads to what the user can change.
    private void NotifyServiceProblem(LocalizedText text, Exception error)
    {
        bool port = NeedsAnotherPort(error);
        (Window as MainWindow)?.ShowToast(ToastKind.Error, text, "service-start", port ? EditPort : () => (Window as MainWindow)?.Navigate("Mcp"),
            LocalizedText.Key("Config.NeedsAttention"), actionLabel: port ? LocalizedText.Key("Config.ChangePort") : LocalizedText.Key("Config.ShowMcpPage"));
    }

    /// <summary>
    /// Starts the service once after the Workbench opened, when the user switched that on: the release and port saved for it, on this
    /// computer's own address, so nothing elevates. It neither waits for the user nor starts beside a service that already runs. When it
    /// starts nothing, the reason stays on the page.
    /// </summary>
    internal async Task StartWithWorkbench()
    {
        if (App.Settings.StartServiceTarget == null) return;
        try
        {
            // The scan tells which releases are installed and where, and corrects a release that is gone.
            await InstallationScanTask;
            if (App.Settings.StartServiceTarget is not { } target) return;
            if (closing || RunningPrefix() != null) return;
            if (!target.IsLocal) { ReportNotStarted(LocalizedText.Key("Config.AutoStartNetwork", Describe(target))); return; }
            if (busy) throw new InvalidOperationException(Loc.Current["Config.WaitForOperation"]);
            var running = (await Task.Run(DiscoverHosts)).FirstOrDefault(host => host.Transport == "http");
            // The user can act while the hosts are read.
            if (closing || RunningPrefix() != null) return;
            if (running != null)
            {
                ReportNotStarted(LocalizedText.Key("Config.AutoStartAlreadyRuns", running.HttpPrefix ?? "HTTP", running.Pid));
                return;
            }
            // The installation can be missing for this run only, on a drive that is not there yet: the installed release takes its place
            // now, and the saved choice stays.
            var chosen = target;
            if (Model.Installed.Resolve(target.Release) is var present && present != target.Release) target = target with { Release = present };
            string? install = InstallPath(target.Release, out var other);
            if (install == null)
            {
                ReportNotStarted(other == null ? LocalizedText.Key("Config.AutoStartNotInstalled", ReleaseName(target.Release))
                    : LocalizedText.Key("Config.TiaOtherRelease", other.Label(Loc.Current.IsChinese), ReleaseName(target.Release)));
                return;
            }
            if (SelectedVersion != target.Release)
            {
                if (CanUpdate?.Invoke() == false)
                { ReportNotStarted(LocalizedText.Key("Config.AutoStartReleaseLocked", ReleaseName(target.Release))); return; }
                ChangeRelease(target.Release);
            }
            if (chosen != target) NoteRelease(chosen.Release, target.Release, ReleaseReason.AutoStart);
            Model.IsRemote = false;
            Model.Port = target.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Model.TiaPath = install;
            startingWithWorkbench = true;
            try { (StartServiceOverride ?? OnStartServer)(); }
            finally { startingWithWorkbench = false; }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (closing) return;
            var text = LocalizedText.Key("Config.AutoStartFailed", ProblemText(error));
            ShowServiceProblem(text, NeedsAnotherPort(error));
            Append(text.Resolve());
            NotifyServiceProblem(text, error);
        }
    }

    private void ReportNotStarted(LocalizedText text)
    {
        ShowServiceProblem(text);
        Append(text.Resolve());
        Notify(ToastKind.Warning, text, "service-start");
    }

    // The TIA Portal folder of a release whose service can start: the saved one while it is still there, otherwise the one the scan found.
    // Null when the release is gone from this computer or from this package; other is then the release that owns a folder still there
    // (4.5 could save a V21.1 folder for release 21).
    private string? InstallPath(string key, out TiaMcp.Versioning.TiaVersionDescriptor? other)
    {
        other = null;
        var release = TiaMcp.Versioning.TiaVersionCatalog.Runnable.FirstOrDefault(entry => entry.Key == key);
        if (release == null || !File.Exists(TiaMcp.Core.Protocol.Locations.BundleLayout.WorkbenchHostPath(root, key, AppContext.BaseDirectory))) return null;
        string? saved = null;
        string file = Path.Combine(serverStateDirectory ?? ConfigCore.StateDirectory, "http-v" + key + ".json");
        try { if (File.Exists(file)) saved = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(file))?.TiaPath; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException)
        { /* swallow(probe-optional): a damaged file is reported when it is loaded; the scan still knows the folder */ }
        foreach (string? path in new[] { saved, DetectedReleasePath(key) })
        {
            if (path is not { Length: > 0 } || !Directory.Exists(path)) continue;
            if (release.InstalledAs(path) is { } owner) other ??= owner;
            else if (release.FindApiDirectory(path) != null) return path;
        }
        return null;
    }

    private static string ReleaseName(string key)
        => TiaMcp.Versioning.TiaVersionCatalog.Runnable.FirstOrDefault(release => release.Key == key)?.Label(Loc.Current.IsChinese) ?? "V" + key;
    private static string Describe(Settings.ServiceStartTarget target) => ReleaseName(target.Release) + " · " + target.Address + ":" + target.Port;

    private void UpdateLink()
    {
        bool running = DisplayRunning;
        string address = AddressText;
        string? serving = RunningPrefix();
        bool http = serving != null || address.Length > 0;
        EndpointScheme.Text = http ? "http://" : "";
        EndpointAddress.Text = serving != null ? new Uri(serving).Authority : http ? EndpointHost(address) + ":" + PortText : ServiceEndpoint;
        EndpointPath.Text = http ? "/mcp" : "";
        ServiceStateChip.Tag = running ? FeatureTone.Success : FeatureTone.Muted;
        SyncAutoStart(); UpdateLastTest(); UpdateConnectionHelp();
        StartServer.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        StopServer.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        TransportStatus.Text = running ? Loc.Current.T("Config.HttpRunning", serving != null ? new Uri(serving).Port : listeningPort)
            : Loc.Current["Config.HttpStopped"];
        TransportStatus.ToolTip = Loc.Current[ServiceStateKey];
        ServiceStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // The address is worth copying while something answers there: this window's service, or the one a test reached.
    private void UpdateConnectionHelp()
    {
        CopyEndpoint.IsEnabled = Model.Connections.Answers || lastTestResult != null;
        CopyExample.IsEnabled = RunningPrefix() != null || HasEndpoint;
        Model.AddressCopied = CopyEndpoint.IsEnabled && copiedAddress == ServiceEndpoint;
        UpdateExposure();
        ConnectionExample.Text = "{\n  \"mcpServers\": {\n    \"tia-portal\": {\n      \"type\": \"http\",\n      \"url\": \""
            + ServiceEndpoint + "\"\n    }\n  }\n}";
    }

    private bool HasEndpoint
    {
        get
        {
            try { return AddressText.Length > 0 && ConfigCore.EndpointPrefix(AddressText, int.Parse(PortText, CultureInfo.InvariantCulture)).Length > 0; }
            catch (Exception error) when (error is FormatException or OverflowException or ArgumentException)
            { /* swallow(probe-optional): an address that is still being typed; it is reported where it is used */ return false; }
        }
    }

    /// <summary>
    /// Says who reaches the address and whether changes are asked for, with the approval setting as it is now. The page itself only warns
    /// about approval that is off and about a network address; the whole text stands under “More”.
    /// </summary>
    internal void UpdateExposure()
    {
        // Only the Workbench beside a service decides about its approval. Another computer's setting is not known here.
        bool elsewhere = AddressOfAnotherComputer;
        bool approval = elsewhere || (Window as MainWindow)?.Approvals.Enabled != false;
        bool local = ConfigCore.IsLoopback(RunningPrefix() is { } serving ? new Uri(serving).Host.Trim('[', ']') : AddressText);
        Exposure.Text = local ? Loc.Current[approval ? "Config.LocalExposure" : "Config.LocalExposureOpen"]
            : Loc.Current[approval ? "Config.RemoteExposure" : "Config.RemoteExposureOpen"];
        ApprovalOffNote.Visibility = approval ? Visibility.Collapsed : Visibility.Visible;
        NetworkNote.Visibility = approval && !local && !elsewhere ? Visibility.Visible : Visibility.Collapsed;
        OtherComputerNote.Visibility = elsewhere ? Visibility.Visible : Visibility.Collapsed;
    }

    // The address a test by hand reached last, when this computer runs no service itself.
    private void LoadConnection()
    {
        string path = Path.Combine(serverStateDirectory ?? ConfigCore.StateDirectory, "client.json");
        if (!File.Exists(path)) return;
        var settings = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(path)) ?? new ServerSettings();
        ConfigCore.EndpointPrefix(settings.Address, settings.Port);
        ApplyEndpoint(settings);
    }

    // The AI client's computer proposes the address again after a restart. Only addresses that answered are kept.
    private void SaveConnection(string address, int port)
    {
        if (ConfigCore.IsLoopback(address)) return;
        string path = Path.Combine(serverStateDirectory ?? ConfigCore.StateDirectory, "client.json");
        try { ConfigCore.AtomicText(path, ConfigCore.Json().Serialize(new ServerSettings { Address = address, Port = port }), null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The address answered all the same; only the next start has to ask for it again.
            var text = LocalizedText.Key("Config.AddressNotSaved", error.Message);
            Append(text.Resolve());
            Notify(ToastKind.Warning, text, "connection-saved");
        }
    }

    private async Task OnTestConnection()
    {
        if (busy) return;
        try
        {
            string ip = AddressText; ReadEndpoint(out int port);
            SetBusy(true); SetStatus("Config.Testing");
            string metrics = "";
            string result;
            try { result = await Task.Run(() => ConfigCore.TestRemote(ip, port, value => metrics = value)); }
            finally { ProbeMetrics.Text = metrics; }
            lastTestResult = result; lastTestFailed = false; UpdateLastTest();
            Append(result);
            SaveConnection(ip, port);
            Notify(ToastKind.Success, LocalizedText.Literal(Loc.Current["Config.ConnectionOk"] + " · " + result));
        }
        catch (Exception ex) { lastTestResult = null; lastTestFailed = true; UpdateLastTest(); Report(ex); }
        finally { SetBusy(false); UpdateConnectionHelp(); }
    }

    // The clipboard; tests read the copied text here.
    internal Action<string> CopyText { get; set; } = Clipboard.SetText;

    /// <summary>Shows whether the service of this window runs and where.</summary>
    internal void ShowServiceState() => UpdateLink();

    // Shows the saved choice beside the switch. A network service never starts by itself, so the network mode has no switch.
    private void SyncAutoStart()
    {
        var target = App.Settings.StartServiceWithWorkbench ? App.Settings.StartServiceTarget : null;
        Model.StartWithWorkbench = target != null;
        Model.AutoStartNote = target == null ? Loc.Current["Config.StartWithWorkbenchHelp"]
            : Loc.Current.T(target.IsLocal ? "Config.AutoStartTarget" : "Config.AutoStartNetwork", Describe(target));
    }

    private void SaveStartWithWorkbench()
    {
        if (!Model.StartWithWorkbench) { SaveAutoStart(null); return; }
        try { ReadEndpoint(out int port, bind: true); SaveAutoStart(new(SelectedVersion, AddressText, port)); }
        catch { SyncAutoStart(); throw; }
    }

    // Null turns it off. A choice that cannot be saved is not shown as made.
    private void SaveAutoStart(Settings.ServiceStartTarget? target)
    {
        var previous = (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget);
        if (previous == (target != null, target)) return;
        (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget) = (target != null, target);
        if (App.Settings.Save() is { } error)
        {
            (App.Settings.StartServiceWithWorkbench, App.Settings.StartServiceTarget) = previous;
            Notify(ToastKind.Error, LocalizedText.Literal(error), "service-start");
        }
        SyncAutoStart();
    }

    /// <summary>
    /// Asks the service of this window and reads its sessions, off the UI thread, while the page or the setup guide shows them.
    /// </summary>
    internal async Task RefreshConnectionsAsync(bool shownElsewhere = false)
    {
        if (closing || refreshingConnections || preview != null) return;
        if (RunningService() is not { } host || RunningPrefix() is not { } prefix)
        {
            Model.Connections.Stop(); UpdateConnectionHelp();
            return;
        }
        if (!IsVisible && !shownElsewhere) return;
        refreshingConnections = true;
        try
        {
            var uri = new Uri(prefix);
            var reader = ConnectionReader;
            var (answer, connections) = await Task.Run(() => (Ask(uri.Host.Trim('[', ']'), uri.Port), reader.Read(host)));
            // The service can stop or restart while it is asked.
            if (closing || RunningService() != host) return;
            Model.Connections.Show(answer.Ready, answer.Message, connections, reader.Incomplete);
            UpdateConnectionHelp();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            /* swallow(probe-optional): the registration or the journal is being replaced; the next refresh reads it again */
            System.Diagnostics.Trace.TraceInformation("Service connections unavailable: {0}", error.GetType().Name);
        }
        finally { refreshingConnections = false; }
    }
}
