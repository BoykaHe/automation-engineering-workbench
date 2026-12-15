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
    public sealed partial class ConfigurationView : UserControl, IDisposable
    {
        public Window Window { get; private set; }
        internal ClientsView Clients { get; } = new();
        private readonly string root;
        private readonly string? serverStateDirectory;
        public event EventHandler? ServiceStateChanged;
        public event EventHandler? ReleaseChanged;
        private readonly ConfigurationPreview? preview;
        private CancellationTokenSource? scanCancellation;
        private Dictionary<string, KeyValuePair<string?, string>>? releaseDetections;
        private string? pendingTiaPathRelease;
        internal Task InstallationScanTask { get; private set; } = Task.CompletedTask;
        private int assemblyStatusRequest;
        private string clientInstructions = "";
        private string activityLog = "";
        internal string ActivityLogText => activityLog;
        private bool DisplayRunning => preview?.Running ?? HasRunningServer;
        public bool HasRunningServer { get { return server != null && !server.HasExited; } }
        public bool LocksRelease { get { return busy || HasRunningServer; } }
        public string ServiceStateKey { get { return DisplayRunning ? "Config.Running" : "Config.Idle"; } }
        /// <summary>Where the service of this window answers; while none runs, where it would start with the fields as they are.</summary>
        public string ServiceEndpoint => RunningPrefix() is { } running ? running + "mcp" : EnteredEndpoint;
        private string EnteredEndpoint
        {
            get
            {
                string address = AddressText;
                return address.Length == 0 ? Loc.Current["Config.NoAddress"]
                    : "http://" + EndpointHost(address) + ":" + PortText + "/mcp";
            }
        }
        private static string EndpointHost(string address) => IPAddress.TryParse(address, out var ip)
            && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[" + ip + "]" : address;

        public string SelectedReleaseKey
        {
            get { return SelectedVersion; }
            set { Model.ReleaseKey = TiaVersionCatalog.RequireRunnable(value).Key; }
        }
        public void SetReleaseEnabled(bool enabled) { Model.ReleaseEnabled = enabled && !LocksRelease; }
        public Func<bool>? CanUpdate { get; set; }
        private Process? server;
        private int listeningPort;
        private string? listeningPrefix;
        private int logEntries;
        private readonly ConcurrentQueue<string> pendingLog = new();
        private int logQueued;
        private bool tiaDetected;
        private string? lastTestResult;
        private bool lastTestFailed;
        private bool busy, closing;
        private bool updatingClientSwitch;
        internal ConfigurationViewModel Model { get; }
        // The update and package lines live on the owner's settings page.
        private readonly SettingsView settingsPage;
        private readonly AsyncCommand stopServiceThenClose;
        private readonly bool loadExistingServer;
        private string AddressText => Remote ? Model.Address.Trim() : ConfigCore.LoopbackAddress;
        private string PortText => Model.Port.Trim();
        private string TiaPathText => Model.TiaPath.Trim();
        private string SelectedVersion
        {
            get
            {
                var selected = Model.SelectedRelease;
                if (selected == null) throw new InvalidOperationException(Loc.Current["Config.SelectRelease"]);
                return TiaVersionCatalog.RequireRunnable(selected.Key).Key;
            }
        }
        private string StatePath => Path.Combine(serverStateDirectory ?? ConfigCore.StateDirectory, "http-v" + SelectedVersion + ".json");
        // A network address for another computer; otherwise the service listens on this computer's own address.
        private bool Remote => Model.IsRemote;

        public ConfigurationView(Window owner, string bundleRoot, bool loadExisting = true)
            : this(owner, bundleRoot, loadExisting, null) { }

        internal ConfigurationView(Window owner, string bundleRoot, bool loadExisting, ConfigurationPreview? preview, string? serverStateDirectory = null)
        {
            this.preview = preview;
            RunningPrefix = () => HasRunningServer ? listeningPrefix : null;
            RunningService = () => HasRunningServer ? serverIdentity : null;
            this.serverStateDirectory = serverStateDirectory;
            Window = owner;
            root = preview == null ? TiaMcp.Core.Protocol.Locations.BundleLayout.RequireWorkbenchRoot(AppContext.BaseDirectory, bundleRoot) : bundleRoot;
            loadExistingServer = loadExisting && preview == null;
            settingsPage = Window.FindName("SettingsContent") as SettingsView
                ?? throw new InvalidOperationException("The configuration page needs its owner's settings page.");
            Model = new ConfigurationViewModel
            {
                ReleaseKey = preview?.ReleaseKey ?? (owner.DataContext as MainViewModel)?.SelectedReleaseKey
                    ?? TiaOpenness.Core.Environment.WorkbenchReleaseSelection.DefaultKey(root, Array.Empty<string>()),
                TestConnection = Command(OnTestClient),
                CopyEndpoint = Command(() => CopyConnection(ServiceEndpoint)),
                CopyClientJson = Command(() => {
                    CopyClientText(Clients.JsonText.Text);
                    Notify(ToastKind.Success, LocalizedText.Key("Config.FormatCopied", PreviewFormatName), "copy");
                }),
                WriteClients = Command(() => SaveClients(Remote)),
                SaveConnection = Command(OnSaveBoth),
                StartService = Command(OnStartServer),
                StopService = Command(OnStopServer),
                EditPort = Command(EditPort),
                SaveStartWithWorkbench = Command(SaveStartWithWorkbench),
                ConfigureNetwork = Command(OnNetwork),
                BrowseInstallation = Command(BrowseInstallation),
                DetectInstallation = Command(() => StartInstallationScan(explicitRequest: true)),
                ClearLog = Command(ClearActivityLog),
                RefreshHosts = Command(RefreshHostListAsync),
                CheckUpdate = Command(() => OnCheckUpdate(true)),
                RunUpdate = Command(OnRunUpdate),
                OpenReleases = Command(OpenReleasePage),
                OpenProjectPage = Command(() => OpenPage("https://github.com/" + UpdateCheck.Repository)),
            };
            Model.StartWithWorkbench = App.Settings.StartServiceWithWorkbench;
            stopServiceThenClose = Command(StopServiceThenClose);
            // Set before the XAML loads, so its bindings attach to the model while the page is built.
            DataContext = Model;
            InitializeComponent();
            var versions = Version;
            versions.ItemsSource = TiaVersionCatalog.Runnable.ToList();
            ((INotifyCollectionChanged)HostList.Items).CollectionChanged += (_, _) => UpdateHostsCard();
            InitializeHosts(loadExistingServer);
            InitializeReleaseTiles();
            InitializeClients();
            Model.PropertyChanged += OnModelChanged;
            Run(BrowseTia, Model.BrowseInstallation);
            Run(DetectTia, Model.DetectInstallation);
            Run(CopyEndpoint, Model.CopyEndpoint);
            Run(StartWithWorkbenchSwitch, Model.SaveStartWithWorkbench);
            Run(ChangePort, Model.EditPort);
            IsVisibleChanged += (_, _) => _ = RefreshConnectionsAsync();
            Run(SaveBoth, Model.SaveConnection);
            Run(StartServer, Model.StartService);
            Run(StopServer, Model.StopService);
            Run(Network, Model.ConfigureNetwork);
            Run(TestClient, Model.TestConnection);
            Run(ClearLog, Model.ClearLog);
            Run(settingsPage.CheckUpdate, Model.CheckUpdate);
            Run(settingsPage.RunUpdate, Model.RunUpdate);
            Run(settingsPage.OpenReleases, Model.OpenReleases);
            Run(settingsPage.OpenProjectPage, Model.OpenProjectPage);
            ShowInstalledVersion();
            if (loadExistingServer)
            {
                var workArea = MainWindow.StartupWorkArea();
                Window.Width = MainWindow.ClampStartupDimension(Window.Width, Window.MinWidth, workArea.Width);
                Window.Height = MainWindow.ClampStartupDimension(Window.Height, Window.MinHeight, workArea.Height);
                Guard(delegate { LoadServer(true); });
                if (AddressText.Length == 0) Guard(LoadClient);
                // Nothing saved anywhere: most users have TIA Portal and the AI client on one computer.
                if (AddressText.Length == 0) Model.IsRemote = false;
                var ignored = StartupUpdateCheck(App.Settings.AutoCheckUpdates);   // background; the band reports the outcome, nothing blocks
            }
            else if (preview == null) {
                Model.TiaPath = Path
                    .Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "Siemens", "Automation", TiaVersionCatalog
                        .Get(SelectedVersion).InstallFolder);
                DetectTiaPath(false);
            }
            else
            {
                Model.TiaPath = preview.InstallPath;
                Model.Address = preview.Address;
                listeningPort = int.Parse(Model.Port, System.Globalization.CultureInfo.InvariantCulture);
                StopServer.IsEnabled = preview.Running;
                Model.IsRemote = !preview.Local;
            }
            InstallDetails.IsExpanded = false;
            UpdateLanguage();
            Loc.Current.LanguageChanged += OnLanguageChanged;
            Append(Loc.Current["Config.Ready"]);
            Window.Closing += OnClosing;
            if (preview != null)
            {
                activityLog = preview.Log;
                ActivityLog.LogText = activityLog;
                logEntries = activityLog.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                UpdateLogCount();
            }
            if (preview == null || preview.InstallationScan != null)
                StartInstallationScan(explicitRequest: false, waitForResults: !loadExisting && preview == null);
        }

        private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(ConfigurationViewModel.IsRemote):
                    // RemoteNav binds IsRemote; its group partner follows here, because two two-way bindings in one
                    // radio group overwrite each other while the group updates.
                    LocalNav.IsChecked = !Model.IsRemote;
                    Mode(Model.IsRemote);
                    break;
                case nameof(ConfigurationViewModel.Address) or nameof(ConfigurationViewModel.Port):
                    OnEndpointChanged();
                    break;
                case nameof(ConfigurationViewModel.TiaPath):
                    pendingTiaPathRelease = null;
                    UpdateAssemblyStatus(); UpdateJsonPreview();
                    break;
                case nameof(ConfigurationViewModel.ReleaseKey):
                    Guard(delegate { LoadServer(loadExistingServer); });
                    UpdateReleaseSelection();
                    UpdateLink();
                    ReleaseChanged?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }

        private void BrowseInstallation()
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog {
                Description = Loc.Current.T("Config.BrowseTiaDescription", SelectedVersion), SelectedPath = TiaPathText };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Model.TiaPath = dialog.SelectedPath;
        }

        private void ClearActivityLog()
        {
            while (pendingLog.TryDequeue(out _)) { }
            activityLog = ""; ActivityLog.LogText = ""; logEntries = 0; UpdateLogCount();
            Notify(ToastKind.Success, LocalizedText.Key("Toast.Cleared"), "configuration-log");
        }

        private static void OpenPage(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        private void OpenReleasePage() => OpenPage(Model.LatestUpdate?.ReleaseUrl ?? UpdateCheck.ReleasePageUrl(UpdateCheck.Repository));

        private void OnLanguageChanged(object? sender, EventArgs e) { UpdateLanguage(); }
        private void UpdateLanguage()
        {
            Mode(Remote); UpdateInstructions(); UpdateDetectionLabel(); UpdateReleaseCounts(); UpdateLastTest(); UpdateLogCount();
            Model.ServiceProblem = serviceProblem.Resolve(); Model.Connections.Refresh();
            foreach (var update in localizedText.Values) update();
        }

        // Retain format arguments for current labels; activity-log history stays as written.
        private readonly Dictionary<string, Action> localizedText = new Dictionary<string, Action>();
        private void SetLocalizedText(string name, DependencyProperty property, string key, params object[] args)
        {
            var element = SettingsItem(name);
            Action update = delegate { element.SetValue(property, Loc.Current.T(key, args)); };
            localizedText[name] = update;
            update();
        }

        // Localized lines this page writes on the settings page, by element name.
        private FrameworkElement SettingsItem(string name) => name switch
        {
            nameof(SettingsView.UpdateStateItem) => settingsPage.UpdateStateItem,
            nameof(SettingsView.UpdateInstalledItem) => settingsPage.UpdateInstalledItem,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        private void UpdateDetectionLabel()
        {
            int count = ReleaseTiles.Children.Cast<RadioButton>().Count(tile => Equals(tile.Tag, true));
            ReleaseSummary.Text = Loc.Current["Config.ReleaseHint"];
            ReleaseSummary.ToolTip = Loc.Current.T(count == 1 ? "Config.OneRelease" : "Config.ReleaseCount", count);
            UpdateAssemblyStatus();
            UpdateDetectionChip();
        }

        private void UpdateDetectionChip()
        {
            DetectionSource.Text = Loc.Current[scanCancellation != null ? "Config.Detecting" : tiaDetected ? "Config.Detected" : "Config.NotDetected"];
            DetectionChip.Tag = scanCancellation == null && tiaDetected ? FeatureTone.Accent : FeatureTone.Muted;
        }

        private static readonly ConcurrentDictionary<string, (int Lite, int Tools)> ReleaseCounts = new();



        internal Func<ClientProfile, bool>? ConfirmClientSelection { get; set; }
        private void OnEndpointChanged()
        {
            ProbeMetrics.Text = "";
            lastTestResult = null;
            lastTestFailed = false;
            UpdateLastTest();
            EndpointError.Text = "";
            EndpointError.Visibility = Visibility.Collapsed;
            UpdateLink();
        }

        private string ReadEndpoint(out int port, bool bind = false)
        {
            try
            {
                port = int.Parse(PortText, System.Globalization.CultureInfo.InvariantCulture);
                string address = AddressText;
                return bind ? ConfigCore.Prefix(address, port) : ConfigCore.EndpointPrefix(address, port);
            }
            catch (Exception error) when (error is FormatException or OverflowException or ArgumentException)
            {
                EndpointError.SetBinding(TextBlock.TextProperty, TrExtension.CreateBinding("Config.InvalidEndpoint"));
                EndpointError.Visibility = Visibility.Visible;
                throw;
            }
        }

        public void CapturePage(string path, int mode, bool scrollToBottom = false)
        {
            Model.IsRemote = mode == 0;
            Window.Show(); Window.UpdateLayout(); Window.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.Render);
            if (scrollToBottom) ActivityLog.ScrollToEnd();
            // Render() draws the panel at its layout offset, so the bitmap must also cover the margin on
            // both sides — sizing it from ActualWidth alone cut the right edge (and the status pill with it).
            var content = (FrameworkElement)Window.Content;
            int width = (int)Math.Ceiling(content.ActualWidth + content.Margin.Left + content.Margin.Right);
            int height = (int)Math.Ceiling(content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }
        public void Dispose()
        {
            hostTimer.Stop(); hostTimer.Tick -= RefreshHostsTick;
            Model.PropertyChanged -= OnModelChanged;
            Window.Closing -= OnClosing;
            Loc.Current.LanguageChanged -= OnLanguageChanged;
            CancelOnClose();
            ConnectionReader.Dispose();
            if (server != null && server.HasExited) { server.Dispose(); server = null; }
        }

        private void CancelOnClose()
        {
            closing = true;
            scanCancellation?.Cancel();
        }
    }

}
