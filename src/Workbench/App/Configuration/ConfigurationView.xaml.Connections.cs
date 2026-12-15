using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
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
    private bool refreshingConnections;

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
    /// Starts the service once after the Workbench opened, when the user switched that on. Only on this computer's own address, so nothing
    /// elevates; it neither waits for the user nor starts beside a service that already runs. The reason of a failure stays on the page.
    /// </summary>
    internal async Task StartWithWorkbench()
    {
        try
        {
            // The TIA path can still come from the installation scan.
            await InstallationScanTask;
            if (closing || RunningPrefix() != null) return;
            if (Remote) { Append(Loc.Current["Config.AutoStartLocalOnly"]); return; }
            if (busy) throw new InvalidOperationException(Loc.Current["Config.WaitForOperation"]);
            var running = (await Task.Run(DiscoverHosts)).FirstOrDefault(host => host.Transport == "http");
            // The user can act while the hosts are read.
            if (closing || Remote || RunningPrefix() != null) return;
            if (running != null)
            {
                var text = LocalizedText.Key("Config.AutoStartAlreadyRuns", running.HttpPrefix ?? "HTTP", running.Pid);
                ShowServiceProblem(text);
                Append(text.Resolve());
                Notify(ToastKind.Warning, text, "service-start");
                return;
            }
            (StartServiceOverride ?? OnStartServer)();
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

    private void SaveStartWithWorkbench()
    {
        bool previous = App.Settings.StartServiceWithWorkbench;
        App.Settings.StartServiceWithWorkbench = Model.StartWithWorkbench;
        if (App.Settings.Save() is not { } error) return;
        App.Settings.StartServiceWithWorkbench = previous;
        Model.StartWithWorkbench = previous;
        Notify(ToastKind.Error, LocalizedText.Literal(error), "service-start");
    }

    /// <summary>Asks the service of this window and reads its sessions, off the UI thread, while the page is on screen.</summary>
    internal async Task RefreshConnectionsAsync()
    {
        if (closing || refreshingConnections || preview != null) return;
        if (RunningService() is not { } host || RunningPrefix() is not { } prefix) { Model.Connections.Stop(); return; }
        if (!IsVisible) return;
        refreshingConnections = true;
        try
        {
            var uri = new Uri(prefix);
            var reader = ConnectionReader;
            var (answer, connections) = await Task.Run(() => (Ask(uri.Host.Trim('[', ']'), uri.Port), reader.Read(host)));
            // The service can stop or restart while it is asked.
            if (!closing && RunningService() == host) Model.Connections.Show(answer.Ready, answer.Message, connections);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            /* swallow(probe-optional): the registration or the journal is being replaced; the next refresh reads it again */
            System.Diagnostics.Trace.TraceInformation("Service connections unavailable: {0}", error.GetType().Name);
        }
        finally { refreshingConnections = false; }
    }
}
