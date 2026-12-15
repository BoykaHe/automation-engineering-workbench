using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using TiaMcp.Versioning;
using TiaOpenness.Gui;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Themes;

namespace TiaOpenness.Gui.Configuration
{
    public static class Tests
    {
        private static int passed;
        // Each check is one theory row (ConfigurationPageChecks); a failed row no longer stops the sequence.
        private static Action<bool, string> record = (condition, name) => { if (!condition) throw new Exception("FAIL: " + name); };
        // Issue #31 in the Workbench: the shared installation lookup (OpennessEnvironment.InstallCandidates) with the API identity rule. A
        // V21.1 installation belongs to release 21.1 only (ADR 0060 D2); an update without its own release (V21.2) still serves V21.
        // The V21 compatibility API a V21.1 installation ships is the OpennessCompatibilityApi fixture (Siemens.Engineering.Base 21.0.0.0,
        // file version 2101.0.147.1); the native V21.1 API (21.1.0.0) is emitted. No Siemens binary is copied.
        private static void MinorUpdateDetection(string root)
        {
            string compatible = Path.Combine(root, "Portal V21.2");
            string compatibleApi = Directory.CreateDirectory(Path.Combine(compatible, "PublicAPI", "V21", "net48")).FullName;
            File.Copy(Path.Combine(AppContext.BaseDirectory, "openness-compatibility-api", "Siemens.Engineering.Base.dll"),
                Path.Combine(compatibleApi, "Siemens.Engineering.Base.dll"));
            string native = Path.Combine(root, "Portal V21_3");
            string nativeApi = Directory.CreateDirectory(Path.Combine(native, "PublicAPI", "V21", "net48")).FullName;
            var builder = new System.Reflection.Emit.PersistedAssemblyBuilder(
                new System.Reflection.AssemblyName("Siemens.Engineering.Base") { Version = new Version(21, 1, 0, 0) }, typeof(object).Assembly);
            builder.DefineDynamicModule("Siemens.Engineering.Base");
            builder.Save(Path.Combine(nativeApi, "Siemens.Engineering.Base.dll"));
            TiaMcp.Shared.OpennessEnvironment.InstallMachine Machine(string key, string path) => new(null,
                name => name == key ? new[] { (string?)path } : Array.Empty<string?>(), () => new[] { key }, Array.Empty<string>());

            var found = ConfigCore.DetectTia("21", Machine("TIAP21_2", compatible));
            Assert(found.Key == compatible, "a V21.2-only machine (registry TIAP21_2) is detected for V21 through its 21.0.0.0 compatibility API");
            string own = Path.Combine(root, "Portal V21.1");
            foreach (var (folder, file) in new[] { ("V21", Path.Combine(compatibleApi, "Siemens.Engineering.Base.dll")),
                ("V21.1", Path.Combine(nativeApi, "Siemens.Engineering.Base.dll")) })
                File
                    .Copy(file, Path
                        .Combine(Directory.CreateDirectory(Path.Combine(own, "PublicAPI", folder, "net48")).FullName, "Siemens.Engineering.Base.dll"));
            Assert(ConfigCore.DetectTia("21.1", Machine("TIAP21.1", own)).Key == own, "a V21.1 installation is detected for release 21.1");
            Assert(ConfigCore.DetectTia("21", Machine("TIAP21.1", own)).Key == null, "a V21.1-only machine is not detected for V21");
            ConfigCore.ValidateTia(own, "21.1");
            string refusal = "";
            try { ConfigCore.ValidateTia(own, "21"); } catch (DirectoryNotFoundException error) { refusal = error.Message; }
            Assert(refusal == Loc.Current.T("Config.TiaOtherRelease", TiaVersionCatalog.Get("21.1")
                .Label(Loc.Current.IsChinese), "V21"), "a V21.1 folder entered for V21 is refused and names V21.1");
            string? previousSdk = TiaOpenness.Core.Environment.OpennessLocator.PublicApiDirectory;
            try
            {
                TiaOpenness.Core.Environment.OpennessLocator.PublicApiDirectory = Path.Combine(own, "PublicAPI", "V21", "net48");
                Assert(TiaOpenness.Core.Environment.OpennessLocator.FindAll().Count == 0, "the V21 compatibility API of V21.1 is no V21 installation");
                TiaOpenness.Core.Environment.OpennessLocator.PublicApiDirectory = Path.Combine(own, "PublicAPI", "V21.1", "net48");
                Assert(TiaOpenness.Core.Environment.OpennessLocator.FindAll().Single().Version == "21.1.0.0", "the native V21.1 API is found");
            }
            finally { TiaOpenness.Core.Environment.OpennessLocator.PublicApiDirectory = previousSdk; }
            Assert(found.Value == Loc.Current.T("Config.TiaRegistrySource", 21), "the minor-update registry key is reported as the registry source");
            Assert(ConfigCore.DetectTia("21", Machine("TIAP21_3", native)).Key == null,
                "a folder holding only the native 21.1.0.0 API is not detected for V21");
            Assert(ConfigCore.DetectTia("20", Machine("TIAP21_2", compatible)).Key == null, "a V21 update is never detected for V20");

            // TiaPortalLocation names a newer installation carrying a V17 compatibility API: the exact V17 installation in the registry wins.
            string newer = Path.Combine(root, "Portal V18");
            string exact = Path.Combine(root, "Portal V17");
            foreach (var install in new[] { newer, exact })
            {
                string api = Directory.CreateDirectory(Path.Combine(install, "PublicAPI", "V17", "net48")).FullName;
                var v17 = new System.Reflection.Emit.PersistedAssemblyBuilder(
                    new System.Reflection.AssemblyName("Siemens.Engineering") { Version = new Version(17, 0, 0, 0) }, typeof(object).Assembly);
                v17.DefineDynamicModule("Siemens.Engineering");
                v17.Save(Path.Combine(api, "Siemens.Engineering.dll"));
            }
            var environment = new TiaMcp.Shared.OpennessEnvironment.InstallMachine(newer,
                name => name == "TIAP17" ? new[] { (string?)exact } : Array.Empty<string?>(), () => Array.Empty<string>(), Array.Empty<string>());
            Assert(ConfigCore.DetectTia("17", environment).Key == exact,
                "TiaPortalLocation naming Portal V18 is not taken for V17; the registry's V17 installation is detected");

            // Fails before the identity rule reached the Workbench: TiaPortalLocation naming V21 with only the native API was accepted.
            Environment.SetEnvironmentVariable("TiaPortalLocation", native);
            Assert(ConfigCore.DetectTia(21).Key != native, "TiaPortalLocation with only the native 21.1.0.0 API is not detected for V21");
        }

        private static void Assert(bool condition, string name)
        {
            record(condition, name);
            if (condition) passed++;
        }
        private static void Reject(Action action, string name)
        {
            bool rejected = false;
            try { action(); } catch { rejected = true; }
            Assert(rejected, name);
        }

        private static void Reject<TException>(Action action, string name) where TException : Exception
        {
            bool rejected = false;
            try { action(); } catch (TException) { rejected = true; }
            Assert(rejected, name);
        }

        private static void VersionCatalogTests(string temp)
        {
            Directory.CreateDirectory(Path.Combine(temp, "manifest"));
            File.WriteAllText(Path.Combine(temp, "manifest", "package-manifest.json"), "{}");
            Assert(TiaVersionCatalog.All.Select(x => x.Key).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(
                new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21", "21.1" }),
                "catalog preserves distinct V14 SP1 and V15.1 planned version keys");
            Assert(TiaVersionCatalog.Runnable.Select(x => x.Key).SequenceEqual(new[] { "21.1", "21", "20", "19", "18", "17", "16", "15.1", "14sp1" }),
                "catalog offers only runnable V21 / V20 in descending order");
            Reject<ArgumentException>(() => ConfigCore.Engine(temp, "22"), "unknown version does not fall back to a runnable engine");
            foreach (string excluded in new[] { "14", "15" })
                Reject<ArgumentException>(() => ConfigCore.Engine(temp, excluded), "excluded release has no engine: " + excluded);
            Reject<ArgumentException>(() => ConfigCore.Engine(temp, "15.0"), "unknown fractional version is not rounded to an existing key");
            Reject<ArgumentException>(() => ConfigCore.Engine(temp, (string)null), "missing version key is rejected before engine lookup");
            foreach (var version in TiaVersionCatalog.Runnable)
            {
                Reject<FileNotFoundException>(() => ConfigCore.Engine(temp, version.Key), version.DisplayName + " missing runtime is rejected");
                if (version.HostKind == "foundation") {
                string sourceEngine = Path.Combine(temp, "artifacts", "bin", "TiaMcp.FoundationHost", "release", "TiaMcp.FoundationHost.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(sourceEngine)); File.WriteAllText(sourceEngine, "stub");
                Reject<FileNotFoundException>(() => ConfigCore.Engine(temp, version.Key), version.DisplayName + " missing install never probes source output");
                string gui = Path.Combine(temp, "artifacts", "bin", "TiaOpenness.Gui", "release");
                Directory.CreateDirectory(gui);
                Assert(ConfigCore.Engine(temp, version.Key, gui) == sourceEngine, version.DisplayName
                        + " formal GUI output selects matching engine development output");
                }
                string runtimeEngine = Path.Combine(temp, "runtime", version.RuntimeDirectory, "TiaMcp.FoundationHost.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(runtimeEngine)); File.WriteAllText(runtimeEngine, "stub");
                Assert(ConfigCore.Engine(temp, version.Key) == runtimeEngine, version.DisplayName + " packaged runtime takes precedence over source output");
                var settings = new ServerSettings { Version = version.MajorVersion, ReleaseKey = version.Key };
                string serialized = ConfigCore.Json().Serialize(settings);
                Assert(serialized.Contains("\"Version\":" + version.MajorVersion) &&
                    ConfigCore.Json().Deserialize<ServerSettings>(serialized).EffectiveReleaseKey == version.Key,
                    version.DisplayName + " settings retain the persisted integer Version schema");
            }
            var legacy = new ServerSettings { Version = 15, ReleaseKey = "15.1", TiaPath = temp, Address = "127.0.0.1", Port = 8735 };
            Assert(ConfigCore.Arguments(legacy, temp).Contains("--release-key") && ConfigCore.Arguments(legacy, temp).Contains("15.1"),
                    "V15.1 launch arguments retain exact minor identity");
            Assert(ConfigCore.Json().Deserialize<ServerSettings>("{\"Version\":20}").EffectiveReleaseKey == "20",
                    "old saved V20 configuration remains readable");
        }

        private static void Probe(bool unavailable)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var serving = Task.Run(delegate {
                for (int i = 0; i < 2; i++)
                {
                    using (var client = listener.AcceptTcpClient())
                    using (var stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
                    {
                        string request = reader.ReadLine(), line;
                        while (!string.IsNullOrEmpty(line = reader.ReadLine())) { }
                        if (i == 0 && !request.Contains("/mcp/health")) throw new Exception("Wrong health path");
                        if (i == 1 && !request.Contains("/mcp/ready")) throw new Exception("Wrong readiness path");
                        bool failure = unavailable && i == 1;
                        string body = i == 0 ? "{\"fileVersion\":\"test\"}" : "{\"mcpHostReady\":true}";
                        string response = "HTTP/1.1 " + (failure ? "503 Service Unavailable" : "200 OK")
                            + "\r\nContent-Type: application/json\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\nConnection: close\r\n\r\n"
                                + body;
                        byte[] bytes = Encoding.UTF8.GetBytes(response); stream.Write(bytes, 0, bytes.Length);
                    }
                }
            });
            try
            {
                if (unavailable) Reject(() => ConfigCore.TestRemote("127.0.0.1", port), "HTTP 503 is not reported as ready");
                else Assert(ConfigCore.TestRemote("127.0.0.1", port).Contains("test"), "key-free remote readiness and health");
                serving.GetAwaiter().GetResult();
            }
            finally { listener.Stop(); }
        }

        private static void BundleConfigurationTests(string temp)
        {
            VersionCatalogTests(temp);
            for (int inputs = 0; inputs < 8; inputs++)
            {
                string matrix = Path.Combine(temp, "matrix-" + inputs);
                string anchor = Path.Combine(matrix, "anchor"), cli = Path.Combine(matrix, "CLI 中文"), environment = Path.Combine(matrix, "environment");
                Directory.CreateDirectory(anchor);
                foreach (var item in new[] { (Flag: 1, Root: anchor), (Flag: 2, Root: environment), (Flag: 4, Root: cli) })
                    if ((inputs & item.Flag) != 0)
                    {
                        Directory.CreateDirectory(Path.Combine(item.Root, "manifest"));
                        File.WriteAllText(Path.Combine(item.Root, "manifest", "package-manifest.json"), "{}");
                    }
                string expected = (inputs & 4) != 0 ? cli : (inputs & 2) != 0 ? environment : (inputs & 1) != 0 ? anchor : null;
                Assert(expected == TiaMcp.Core.Protocol.Locations.BundleLayout
                        .ResolveWorkbenchRoot(anchor, (inputs & 4) != 0 ? cli : null, (inputs & 2) != 0 ? environment : null), "Workbench root precedence "
                        + inputs);
            }
        }

        private static void WorkbenchUiTests(string output)
        {
            Directory.CreateDirectory(output);
            int previousChecks = passed;
            var app = new App { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            // Drain the queued application startup before pinning this offline view's appearance.
            app.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            ThemeManager.Current.Theme = AppTheme.Light;
            Loc.Current.Language = AppLanguage.English;
            void AssertBundleUpdateState(TiaOpenness.Gui.Views.SettingsView view, bool sourceCheckout)
            {
                var state = sourceCheckout ? view.SourceCheckoutHint : view.UpdateStateItem;
                Assert(state.Visibility == System.Windows.Visibility.Visible
                    && state.Text == Loc.Current[sourceCheckout ? "Settings.SourceCheckoutHint" : "Config.NotChecked"]
                    && (!sourceCheckout || Equals(state.ToolTip, Loc.Current["Config.SourceRepositoryUpdate"])),
                    Loc.Current.Language + " update state follows the selected bundle and survives language changes");
            }
            var window = new MainWindow(new TiaOpenness.Gui.ViewModels.MainViewModel(), false);
            // No explicit root: the test output directory is a known development anchor (P6-38 strict root rules).
            window.ShowConfiguration(false);
            // The default release is the newest one installed in the selected bundle (host and worker present), after any TIA Portal
            // installed on the machine. The picker checks therefore run on an explicit fixture bundle in which V21 is installed and no
            // TIA Portal is found (an empty explicit SDK folder), so they do not depend on what this checkout's runtime/ holds or on
            // the machine (P8-90).
            string pickerRoot = Path.Combine(output, "picker-bundle-" + Guid.NewGuid().ToString("N"));
            foreach (var relative in new[] {
                    "manifest/package-manifest.json", "manifest/delivery.json", "runtime/v21/TiaMcp.FoundationHost.exe",
                        "runtime/v21/worker/TiaMcp.PlcWorker.21.exe"
                })
            {
                string file = Path.Combine(pickerRoot, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, relative.EndsWith(".json", StringComparison.Ordinal) ? "{}" : "fixture");
            }
            // The view also writes the update and package lines into its owner's settings page and wires the settings buttons, so the
            // fixture view gets its own owner with its own settings page; the main window keeps the development bundle's values.
            var pickerOwner = new System.Windows.Window();
            var pickerSettings = new TiaOpenness.Gui.Views.SettingsView();
            System.Windows.NameScope.SetNameScope(pickerOwner, new System.Windows.NameScope());
            pickerOwner.Content = pickerSettings;
            pickerOwner.RegisterName("SettingsContent", pickerSettings);
            string priorSdk = TiaOpenness.Core.Environment.OpennessLocator.PublicApiDirectory;
            TiaOpenness.Core.Environment.OpennessLocator.PublicApiDirectory = Directory.CreateDirectory(Path.Combine(pickerRoot, "no-openness")).FullName;
            try
            {
                using (var picker = new ConfigurationView(pickerOwner, pickerRoot, false, null))
                {
                    var versions = (System.Windows.Controls.ComboBox)picker.FindName("Version");
                    Assert(versions.Items.Cast<TiaVersionDescriptor>().Select(x => x.Key).SequenceEqual(TiaVersionCatalog.Runnable.Select(x => x.Key))
                        && versions.Items.Cast<TiaVersionDescriptor>().All(x => x.IsRunnable),
                            "version picker is populated only from runnable catalog descriptors");
                    Assert(versions.ItemTemplate != null
                        && System.Windows.Controls.TextSearch.GetTextPath(versions) == "DisplayName" && versions.SelectedValuePath == "Key" && (string)versions
                            .SelectedValue == "21",
                        "version picker displays catalog names, selects stable keys and defaults to V21");
                    versions.Items.SortDescriptions
                        .Add(new System.ComponentModel.SortDescription("MajorVersion", System.ComponentModel.ListSortDirection.Ascending));
                    versions.SelectedValue = "20";
                    Assert(versions.SelectedIndex == versions.Items.Count - 3 && ((System.Windows.Controls.TextBlock)picker.FindName("LinkServer")).Text
                            .EndsWith("V20"),
                        "selecting the V20 catalog key uses its identity even when the display order is reversed");
                    versions.Items.SortDescriptions.Clear();
                    versions.SelectedValue = "21";
                    Assert(((System.Windows.Controls.TextBlock)picker.FindName("LinkServer")).Text.EndsWith("V21"),
                        "selecting the V21 catalog key restores the active engine version");
                    // A fixture under a Git worktree inherits its source-checkout status. Exercise the installed presentation explicitly.
                    pickerSettings.SetUpdateAvailability(hasInstalledVersion: true, sourceCheckout: false);
                    foreach (var language in new[] { AppLanguage.English, AppLanguage.Chinese, AppLanguage.English })
                    {
                        Loc.Current.Language = language;
                        pickerOwner.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
                        AssertBundleUpdateState(pickerSettings, sourceCheckout: false);
                    }
                }
            }
            finally { TiaOpenness.Core.Environment.OpennessLocator.PublicApiDirectory = priorSdk; }
            using (var form = window.Configuration)
            {
                // The remaining checks continue on the development bundle with V21 selected, as before.
                var versions = (System.Windows.Controls.ComboBox)form.FindName("Version");
                versions.SelectedValue = "21";
                var settings = (TiaOpenness.Gui.Views.SettingsView)window.FindName("SettingsContent");
                var runUpdate = (System.Windows.Controls.Button)settings.FindName("RunUpdate");
                var installedItem = (System.Windows.Controls.TextBlock)settings.FindName("UpdateInstalledItem");
                string bundleRoot = MainWindow.FindBundleRoot(AppDomain.CurrentDomain.BaseDirectory);
                Assert(File.Exists(Path.Combine(bundleRoot, "manifest", "package-manifest.json"))
                    && !string
                        .Equals(bundleRoot.TrimEnd(Path.DirectorySeparatorChar), AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar),
                            StringComparison.OrdinalIgnoreCase),
                    "configuration console output resolves its bundle through the development anchor");
                string installed = UpdateCheck.Installed(null);
                bool sourceRepository = UpdateCheck.IsSourceRepository(bundleRoot);
                string ExpectedInstalled() => installed ?? Loc.Current["Config.EngineOutsideBundle"];
                Assert(window.FindName("MenuBar") == null && form.FindName("UpdateBand") == null && !runUpdate.IsEnabled
                    && runUpdate.Visibility == System.Windows.Visibility.Collapsed
                    && ((System.Windows.Controls.Button)settings.FindName("CheckUpdate")).IsEnabled == (installed != null && !sourceRepository)
                    && ((System.Windows.Controls.Button)settings.FindName("CheckUpdate")).Content.ToString() == "Check updates",
                    "settings own update actions; source updates are disabled and run stays hidden until a newer release is known");
                Assert(installedItem.Text == ExpectedInstalled(), "English settings name the installed engine version from the delivery manifest");
                void AssertShellLabels(bool chinese)
                {
                    Assert(window.FindName("ExportDiagnostics") == null, "diagnostics export has moved out of the toolbar");
                    var sectionTitles = settings.SectionList.Items.Cast<System.Windows.Controls.ListBoxItem>().Select(item => item.Content.ToString());
                    Assert(sectionTitles.SequenceEqual(chinese
                        ? new[] { "外观与语言", "安全与审批", "存储与日志", "关于与更新" }
                        : new[] { "Appearance & language", "Safety & approval", "Storage & logs", "About & updates" }),
                        "settings lists Appearance, Safety, Storage and About in order in " + Loc.Current.Language);
                    string Content(string name) => ((System.Windows.Controls.ContentControl)(window.FindName(name) ?? settings.FindName(name))).Content
                        .ToString();
                    var labels = new (Func<string> Read, string En, string Zh)[] {
                        (() => Content("RailEngineering"), "Project", "项目"),
                        (() => Content("RailMcp"), "MCP", "MCP"),
                        (() => Content("SettingsButton"), "Prefs", "设置"),
                        (() => Content("CheckUpdate"), "Check updates", "检查更新"),
                        (() => Content("RunUpdate"), "Update service…", "更新服务…"),
                        // Final design texts (maintainer 2026-11-21): release link and homepage show their targets.
                        (() => Content("OpenReleases"), "GitHub Releases ↗", "GitHub Releases ↗"),
                        (() => Content("OpenData"), "Open folder", "打开文件夹"),
                        (() => Content("OpenProjectPage"), "github.com/asckye/automation-engineering-workbench",
                            "github.com/asckye/automation-engineering-workbench"),
                        (() => Content("RailLog"), "Logs", "日志")
                    };
                    Assert(form.ConnectionGuide.Content.ToString() == Loc.Current["Config.ConnectGuide"],
                        (chinese ? "Chinese" : "English") + " connection guide label");
                    Assert(System.Windows.Automation.AutomationProperties.GetHelpText(
                            (System.Windows.Controls.RadioButton)window.FindName("RailMcp")).StartsWith("MCP ·")
                        && ((System.Windows.Controls.RadioButton)window.FindName("RailMcp")).IsChecked == true
                        && ((System.Windows.Controls.RadioButton)window.FindName("RailEngineering")).IsChecked == false,
                        (chinese ? "Chinese" : "English") + " caption and rail track the configuration page");
                    foreach (var (read, en, zh) in labels)
                        Assert(read() == (chinese ? zh : en), (chinese ? "Chinese" : "English") + " shell/settings label: " + en);
                    AssertBundleUpdateState(settings, sourceRepository);
                }
                // The window is not shown yet, so bindings refresh when the dispatcher runs.
                window.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
                AssertShellLabels(false);
                Assert(form.FindName("MenuBar") == null, "configuration has no second menu");
                // The picker view above shares this view's radio group while neither is in a window, which had left this one in the local mode.
                form.RemoteNav.IsChecked = true;
                Assert(form.ConnectPanel.Visibility == System.Windows.Visibility.Visible && !form.ExampleDetails.IsExpanded && !form.CopyEndpoint.IsEnabled,
                    "the page explains how to connect, keeps the example collapsed and offers the address only while something answers");
                Loc.Current.Language = AppLanguage.Chinese;
                window.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
                Assert(installedItem.Text == ExpectedInstalled(), "Chinese settings name the installed engine version from the delivery manifest");
                AssertShellLabels(true);
                Loc.Current.Language = AppLanguage.English;
                window.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
                AssertShellLabels(false);
                Assert(settings.FindName("OpenProjectPage") != null && settings.FindName("VersionText") != null && settings.FindName("OpenReleases") != null,
                    "settings project home, about version and GitHub Releases remain reachable");
                window.Navigate("Mcp");
                ((System.Windows.Controls.TextBox)form.FindName("ServerAddress")).Text = "192.168.2.10";
                form.CapturePage(Path.Combine(output, "remote.png"), 0);
                Assert(((System.Windows.Documents.Run)form.FindName("EndpointAddress")).Text == "192.168.2.10:8765"
                    && ((System.Windows.Controls.TextBlock)form.FindName("LinkState")).Text == "idle",
                        "remote mode shows the live endpoint and state");
                Assert(form.AddressRow.IsVisible && form.AddressField.IsVisible, "remote mode shows the address row");
                form.CapturePage(Path.Combine(output, "local.png"), 1);
                // Local mode preserves configuration values and uses this computer's own address.
                Assert(((System.Windows.Controls.TextBlock)form.FindName("LinkEndpoint")).Text == "http://127.0.0.1:8765/mcp"
                    && ((System.Windows.Controls.TextBlock)form.FindName("LinkState")).Text == "idle", "local mode reports the loopback service");
                Assert(form.AddressField.Visibility == System.Windows.Visibility.Collapsed && form.Network.Visibility == System.Windows.Visibility.Collapsed
                    && form.ServerPort.IsVisible && form.StartServer.IsVisible,
                    "local mode hides the address and network actions and keeps the port and service actions");
                form.CapturePage(Path.Combine(output, "remote.png"), 0);
                var connectionCard = form.McpColumn.Children.OfType<System.Windows.Controls.ContentControl>()
                    .Single(card => card.IsAncestorOf(form.ServerPane));
                Assert(double.IsNaN(connectionCard.Height) && connectionCard.ActualHeight >= 156
                    && double.IsNaN(form.ServerPane.Height) && Inside(form.ServerPane, connectionCard),
                    $"connection card ({connectionCard.ActualHeight:F1}) fits the HTTP panel");
                // 截图曾按面板宽度建位图却在其外边距偏移处绘制，右边 18px 连同状态胶囊一起被切掉。
                var shell = (System.Windows.FrameworkElement)window.Content;
                var pill = form.ServiceStateChip;
                double pillRight = pill.TransformToAncestor(shell).Transform(new System.Windows.Point(pill.ActualWidth, 0)).X;
                Assert(pill.IsVisible && pillRight < shell.ActualWidth && Inside(pill, form.RuntimeActions),
                    "the visible HTTP status chip stays inside the runtime row and the window");
                var caption = (System.Windows.FrameworkElement)window.FindName("CaptionBar");
                Assert(caption.ActualHeight == 38 && caption.TransformToAncestor(shell).Transform(new System.Windows.Point(0, 0)).Y == 1,
                        "title bar occupies 38 pixels inside the frame");
                using (var png = File.OpenRead(Path.Combine(output, "remote.png")))
                    Assert(System.Windows.Media.Imaging.BitmapFrame
                            .Create(png, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad)
                            .PixelWidth
                        >= shell.ActualWidth + shell.Margin.Left + shell.Margin.Right - 1, "capture covers the full window, margins included");
                form.CapturePage(Path.Combine(output, "remote-bottom.png"), 0, true);
                window.Width = window.MinWidth; window.Height = window.MinHeight;
                form.CapturePage(Path.Combine(output, "remote-compact.png"), 0);
                Assert(window.MinWidth == 1024 && window.MinHeight == 640, "minimum window size");
                NarrowWindowChecks(window, form, connectionCard, output);
                window.Width = 1200; window.Height = 780;
                Assert(window.FontFamily.Source == "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"
                    && window.FontFamily.Source == ((System.Windows.Media.FontFamily)System.Windows.Application.Current.FindResource("Ui.Font")).Source,
                    "configuration window uses the system Ui.Font chain");
                ThemeManager.Current.Theme = AppTheme.Dark;
                Assert(((System.Windows.Media.SolidColorBrush)((System.Windows.Controls.Grid)window.FindName("Root")).Background).Color
                        .ToString() == "#FF141B26", "dark palette switches live");
                ThemeManager.Current.Theme = AppTheme.Light;
                Assert(((System.Windows.Media.SolidColorBrush)((System.Windows.Controls.Grid)window.FindName("Root")).Background).Color
                        .ToString() == "#FFF8FAFD", "light palette switches live");
                var port = (System.Windows.Controls.TextBox)form.FindName("ServerPort");
                port.Text = "8766";
                Loc.Current.Language = AppLanguage.Chinese;
                window.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
                Assert(((System.Windows.Controls.TextBlock)window.FindName("CurrentPageTitle")).Text == "MCP 服务"
                    && ((System.Windows.Controls.TextBlock)form.FindName("LinkState")).Text == "空闲", "Chinese page updates title, action and service state");
                Assert(port.Text == "8766" && ((System.Windows.Controls.TextBox)form.FindName("ServerAddress")).Text == "192.168.2.10"
                    && (string)versions.SelectedValue == "21",
                        "language switch preserves the port, address and version");
                ((System.Windows.Controls.RadioButton)form.FindName("LocalNav")).IsChecked = true;
                Assert(((System.Windows.Controls.TextBlock)window.FindName("CurrentPageTitle")).Text == "MCP 服务"
                    && (string)((System.Windows.Controls.RadioButton)form.FindName("LocalNav")).ToolTip == "同一台电脑，一次完成"
                    && ((System.Windows.Controls.TextBlock)form.FindName("LinkState")).Text == "空闲", "Chinese local mode is localized");
                Loc.Current.Language = AppLanguage.English;
                window.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
                Assert(((System.Windows.Controls.RadioButton)form.FindName("LocalNav")).IsChecked == true
                    && ((System.Windows.Controls.TextBlock)window.FindName("CurrentPageTitle")).Text == "MCP Server",
                    "switching language preserves the selected transport");
                ((System.Windows.Controls.RadioButton)form.FindName("RemoteNav")).IsChecked = true;
                // Synthetic screenshot fixture only.
                string capture = Environment.GetEnvironmentVariable("TIA_PRIMER_SCREENSHOTS");
                if (!string.IsNullOrEmpty(capture))
                {
                    Directory.CreateDirectory(capture);
                    port.Text = "8765";
                    ((System.Windows.Controls.TextBlock)form.FindName("DetectionSource")).Text=Loc.Current["Config.Detected"];
                    ((System.Windows.Controls.ContentControl)form.FindName("DetectionChip")).Tag=TiaOpenness.Gui.ViewModels.FeatureTone.Accent;
                    window.ShowToast(TiaOpenness.Gui.ViewModels.ToastKind.Success,
                        LocalizedText.Literal("Last test · HTTP reachable, MCP ready. Version 1.4.2. TIA project connection not yet verified."),
                        "connection-test");
                    ((TiaOpenness.Gui.Controls.WorkbenchLogView)form.FindName("ActivityLog")).LogText=
                        "09:41:02   Config loaded · tia-portal-vm\n09:41:03   Install path detected (registry)\n09:42:17   Remote endpoint configured\n09:43:05   Test · HTTP ok · MCP ready\n09:43:05   Status · Connection OK";
                    ((System.Windows.Controls.TextBlock)form.FindName("LogCount")).Text="7 entries";
                    form.CapturePage(Path.Combine(capture,"configurator-light.png"),0);
                    ThemeManager.Current.Theme = AppTheme.Dark;
                    form.CapturePage(Path.Combine(capture,"configurator-dark.png"),0);
                    form.CapturePage(Path.Combine(capture,"configurator-local-dark.png"),1);
                    Loc.Current.Language = AppLanguage.Chinese;
                    window.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
                    ((System.Windows.Controls.TextBlock)form.FindName("DetectionSource")).Text=Loc.Current["Config.Detected"];
                    ((System.Windows.Controls.ContentControl)form.FindName("DetectionChip")).Tag=TiaOpenness.Gui.ViewModels.FeatureTone.Accent;
                    window.ShowToast(TiaOpenness.Gui.ViewModels.ToastKind.Success,
                        LocalizedText.Literal("上次测试 · HTTP 可达，MCP 就绪。版本 1.4.2。尚未验证 TIA 工程连接。"), "connection-test");
                    ((TiaOpenness.Gui.Controls.WorkbenchLogView)form.FindName("ActivityLog")).LogText=
                        "09:41:02   配置已载入 · tia-portal-vm\n09:41:03   已检测到安装路径（注册表）\n09:42:17   远程端点已配置\n09:43:05   测试 · HTTP 正常 · MCP 就绪\n09:43:05   状态 · 连接正常";
                    ((System.Windows.Controls.TextBlock)form.FindName("LogCount")).Text="7 条记录";
                    form.CapturePage(Path.Combine(capture,"configurator-zh-dark.png"),0);
                    form.CapturePage(Path.Combine(capture,"configurator-local-zh-dark.png"),1);
                    ThemeManager.Current.Theme = AppTheme.Light;
                    form.CapturePage(Path.Combine(capture,"configurator-zh-light.png"),0);
                    form.CapturePage(Path.Combine(capture,"configurator-local-zh-light.png"),1);

                }

                window.Close();
            }
            Assert(File.Exists(Path.Combine(output, "remote.png")) && File.Exists(Path.Combine(output, "local.png")), "both modes render");
            if (passed - previousChecks < 68) throw new Exception("Expected at least 68 workbench UI checks.");
        }

        // Exercise both pages at the narrow CI window size in each language and theme.
        private static void NarrowWindowChecks(MainWindow window, ConfigurationView form,
            System.Windows.Controls.ContentControl connectionCard, string output)
        {
            var serverPane = (System.Windows.Controls.Border)form.FindName("ServerPane");
            var installation = (System.Windows.Controls.Border)form.FindName("InstallationCard");
            var head = (TiaOpenness.Gui.Controls.PageHeadPanel)form.FindName("ModeHead");
            var title = (System.Windows.Controls.TextBlock)form.FindName("ModeTitle");
            var segments = (System.Windows.FrameworkElement)((System.Windows.FrameworkElement)form.FindName("RemoteNav")).Parent;
            window.Width = 1044; window.Height = 780;
            foreach (var language in new[] { AppLanguage.English, AppLanguage.Chinese })
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                Loc.Current.Language = language; ThemeManager.Current.Theme = theme;
                window.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
                string state = (language == AppLanguage.Chinese ? "zh" : "en") + "-" + theme.ToString().ToLowerInvariant();
                window.Navigate("Mcp");
                form.CapturePage(Path.Combine(output, "remote-1044x780-" + state + ".png"), 0);
                window.UpdateLayout();
                var probe = new System.Windows.Controls.TextBlock {
                    Text = title.Text, FontFamily = title.FontFamily, FontSize = title.FontSize, FontWeight = title.FontWeight };
                System.Windows.Media.TextOptions.SetTextFormattingMode(probe, System.Windows.Media.TextOptions.GetTextFormattingMode(title));
                probe.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                double titleEnd = title.TransformToAncestor(head).Transform(new System.Windows.Point()).X + probe.DesiredSize.Width;
                double segmentsStart = segments.TransformToAncestor(head).Transform(new System.Windows.Point()).X;
                Assert(Math.Abs(window.ActualWidth - 1044) < 1 && double.IsNaN(connectionCard.Height) && double.IsNaN(installation.Height)
                    && connectionCard.ActualHeight >= 156 && installation.ActualHeight >= 156
                    && double.IsNaN(serverPane.Height) && Inside(serverPane, connectionCard),
                    $"1044x780 {state}: connection ({connectionCard.ActualHeight:F1}), "
                    + $"release ({installation.ActualHeight:F1}) cards keep their minimum heights");
                form.InstallDetails.IsExpanded = true;
                window.UpdateLayout();
                Assert(Inside(form.StartServer, serverPane) && Inside(form.Network, serverPane)
                    && Inside(form.TiaPath, installation) && Inside(form.DetectTia, installation),
                    $"1044x780 {state}: HTTP controls stay in the service panel and the path and re-detect button stay in the release card");
                form.InstallDetails.IsExpanded = false;
                Assert(head.IsWrapped ? segments.TransformToAncestor(head).Transform(new System.Windows.Point()).Y >= title.ActualHeight
                        : titleEnd <= segmentsStart + 0.5,
                    $"1044x780 {state}: the page title ends at {titleEnd:F1} before the mode control at {segmentsStart:F1}");
            }
            Loc.Current.Language = AppLanguage.English; ThemeManager.Current.Theme = AppTheme.Light;
            window.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Render);
        }

        private static bool Inside(System.Windows.FrameworkElement element, System.Windows.FrameworkElement panel)
        {
            var origin = element.TransformToAncestor(panel).Transform(new System.Windows.Point());
            var padding = panel is System.Windows.Controls.Border border ? border.Padding : new System.Windows.Thickness();
            return element.IsVisible && element.ActualWidth > 0 && element.ActualHeight > 0
                && origin.X >= padding.Left && origin.Y >= padding.Top
                && origin.X + element.ActualWidth <= panel.ActualWidth - padding.Right + 0.5
                && origin.Y + element.ActualHeight <= panel.ActualHeight - padding.Bottom + 0.5;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length > 0 && args[0] == "--echo")
            {
                Console.WriteLine(ConfigCore.Json().Serialize(args.Skip(1).ToArray())); return 0;
            }
            Console.Error.WriteLine("Use dotnet run --project eng/release -- test-suites -Suite configuration-page, or dotnet test on this project.");
            return 2;
        }

        // Formerly the --bundle-tests-only console mode.
        internal static void RunBundle(Action<bool, string> check, string output)
        {
            record = check; passed = 0;
            BundleConfigurationTests(output);
        }

        // Formerly the console's default sequence; ConfigurationPageChecks runs it on one STA thread.
        internal static void Run(Action<bool, string> check, Action<string, string> skip, string output)
        {
            record = check; passed = 0;
            {
                string temp = Path.Combine(output, "run-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
                Assert(ConfigCore.Prefix("192.168.2.10", 8765) == "http://192.168.2.10:8765/", "canonical private IPv4 endpoint");
                Assert(ConfigCore.Prefix("100.64.0.1", 8765) == "http://100.64.0.1:8765/", "CGNAT listener");
                Assert(ConfigCore.Prefix("::1", 8765) == "http://[::1]:8765/", "IPv6 loopback listener");
                Reject(() => ConfigCore.Prefix("192.0.2.10", 8765), "reject non-private listener");
                Reject(() => ConfigCore.Prefix("[http://192.0.2.10/](http://192.0.2.10/)", 8765), "reject markdown URL");
                Reject(() => ConfigCore.Prefix("0.0.0.0", 8765), "reject wildcard binding");
                Reject(() => ConfigCore.Prefix("192.168.2.10", 0), "reject invalid port");
                // 安装目录自动探测：只读且不抛异常；环境变量指向没有 Openness 的目录时必须拒绝，而不是把它当成安装根
                string savedLocation = Environment.GetEnvironmentVariable("TiaPortalLocation");
                try
                {
                    string fakeRoot = Path.Combine(temp, "Portal V21"); Directory.CreateDirectory(fakeRoot);
                    Environment.SetEnvironmentVariable("TiaPortalLocation", fakeRoot);
                    var detected = ConfigCore.DetectTia(21);
                    Assert(detected.Key != fakeRoot, "env var without PublicAPI is not accepted as V21 install root");
                    Assert(detected.Key == null || Directory.Exists(Path.Combine(detected.Key, "PublicAPI")), "detected V21 root, if any, carries PublicAPI");
                    Assert(!string.IsNullOrEmpty(detected.Value), "detection always explains its source or failure");
                    Directory.CreateDirectory(Path.Combine(fakeRoot, "PublicAPI", "V21", "net48"));
                    File.WriteAllText(Path.Combine(fakeRoot, "PublicAPI", "V21", "net48", "Siemens.Engineering.Base.dll"), "stub");
                    Assert(ConfigCore.DetectTia(21).Key == fakeRoot, "env var with a V21 PublicAPI is detected first");
                    // The V21 path also carries a PublicAPI\V20 folder (newer installations ship older APIs); the path's own version still
                    // keeps it out of V20.
                    Directory.CreateDirectory(Path.Combine(fakeRoot, "PublicAPI", "V20"));
                    File.WriteAllText(Path.Combine(fakeRoot, "PublicAPI", "V20", "Siemens.Engineering.dll"), "stub");
                    Assert(ConfigCore.DetectTia(20).Key != fakeRoot, "a V21 path is never reported for V20");
                    MinorUpdateDetection(Path.Combine(temp, "minor-update"));
                }
                finally { Environment.SetEnvironmentVariable("TiaPortalLocation", savedLocation); }
                string sampleArg = "test spaces % ! & * \\\"中文";

                Directory.CreateDirectory(Path.Combine(temp, "manifest"));
                File.WriteAllText(Path.Combine(temp, "manifest", "package-manifest.json"), "{}");
                Reject<FileNotFoundException>(() => ConfigCore.Engine(temp, 21), "missing runtime in a valid bundle gives actionable failure");
                Reject(() => ConfigCore.ValidateTia(temp, 21), "missing TIA API rejected");

                VersionCatalogTests(Path.Combine(temp, "version-catalog"));
                string[] roundtrip = { "", sampleArg, "C:\\space path\\", "a\\\"b", "\"", "a&echo nope", "end\\\\" };
                // This project's own apphost (next to the test assembly); its Main keeps the --echo mode.
                string self = Path.Combine(AppContext.BaseDirectory, "TiaOpenness.Configuration.Tests.exe");
                var info = new ProcessStartInfo(self, "--echo " + string.Join(" ", roundtrip.Select(ConfigCore.Quote))) {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
                // Child console uses the same explicit UTF-8 encoding below.
                using (var child = Process.Start(info))
                {
                    string text = child.StandardOutput.ReadToEnd(); child.WaitForExit();
                    var actual = ConfigCore.Json().Deserialize<string[]>(text);
                    Assert(actual.SequenceEqual(roundtrip), "native process argument quoting preserves secrets and paths");
                }
                if (Environment.GetEnvironmentVariable("TIA_MCP_TEST_NO_NETWORK") != "1") { Probe(false); Probe(true); }
                else
                {
                    skip("key-free remote readiness and health", "TIA_MCP_TEST_NO_NETWORK=1");
                    skip("HTTP 503 is not reported as ready", "TIA_MCP_TEST_NO_NETWORK=1");
                }
                // 2.8.0 update band: pure logic without network, then the band itself in the rendered window.
                Assert(UpdateCheck.Compare("2.8.0", "2.7.62") > 0 && UpdateCheck.Compare("v2.7.62", "2.7.62") == 0 && UpdateCheck
                        .Compare("2.7.9", "2.7.62") < 0 && UpdateCheck.Compare(null, "1.0.0") < 0,
                        "update: numeric version comparison ignores a leading v and sorts empty lowest");
                Assert(UpdateCheck.TagFromLocation("https://github.com/asckye/automation-engineering-workbench/releases/tag/v2.7.62") == "v2.7.62"
                    && UpdateCheck.TagFromLocation("https://github.com/x/y/releases") == null, "update: release page redirect yields the tag");
                string releaseJson = "{\"tag_name\":\"v2.8.0\",\"html_url\":\"https://github.com/asckye/automation-engineering-workbench/releases/tag/v2.8.0\","
                    + "\"assets\":[{\"name\":\"TIA_MCP_Delivery_v2.8.0_20260921.zip\",\"size\":16147645},"
                    + "{\"name\":\"TIA_MCP_Delivery_v2.8.0_20260921.sha256\",\"size\":64}]}";
                var release = UpdateCheck.ParseRelease(releaseJson, "2.7.62", UpdateCheck.Repository);
                const string repository = "fixture/repo";
                const string fallback = "https://github.com/fixture/repo/releases/tag/v2.8.0";
                const string validPage = "https://github.com/fixture/repo/releases/latest";
                const string validTag = "https://github.com/FIXTURE/Repo/releases/tag/v2.8.0-rc.1?from=a%20b";
                foreach (string url in new[] { "file:///C:/x.exe", "http://github.com/fixture/repo/releases/latest",
                    "https://evil.example/fixture/repo/releases/latest", "https://github.com/other/repo/releases/latest",
                    "https://github.com/fixture/repo/releases-other/", "https://github.com/fixture/repo/releases/%2e%2e/%2e%2e/other/x",
                    "https://github.com/fixture/repo/releases/tag/v1/extra", "https://github.com/fixture/repo/releases/tag/%761",
                    "https://github.com/fixture/repo/releases/tag/v%2F1", "https://github.com/fixture/repo/releases/tag/",
                    "https://github.com/fixture/repo/releases/latest/", validPage, validTag })
                {
                    string json = releaseJson.Replace("https://github.com/" + UpdateCheck.Repository + "/releases/tag/v2.8.0", url);
                    string expected = url == validPage || url == validTag ? url : fallback;
                    Assert(UpdateCheck.ParseRelease(json, "2.7.62", repository).ReleaseUrl == expected, "update: release page for " + url);
                    Assert(UpdateCheck.ParseReleaseList("[" + json + "]", "2.7.62", repository).ReleaseUrl == expected, "update: list page for " + url);
                }
                Assert(release.UpdateAvailable && release.Latest == "2.8.0" && release.ZipName == "TIA_MCP_Delivery_v2.8.0_20260921.zip" && release
                        .ZipSize == 16147645 && release.HasSha256 && release.ZipSizeText == "15.4 MB" && release.Source == "api",
                        "update: GitHub release JSON gives version, ZIP asset, size and the .sha256 sidecar");
                Assert(!UpdateCheck.ParseRelease(releaseJson, "2.8.0", UpdateCheck.Repository).UpdateAvailable && !UpdateCheck
                        .ParseRelease(releaseJson, "2.9.0", UpdateCheck.Repository).UpdateAvailable,
                        "update: same or newer installed version means nothing to do");
                Reject(() => UpdateCheck.ParseRelease("{\"tag_name\":\"latest\"}", "2.7.62", UpdateCheck.Repository),
                        "update: a tag that is not a version is rejected");
                string delivery = Path.Combine(temp, "delivery"); Directory.CreateDirectory(Path.Combine(delivery, "manifest"));
                File
                    .WriteAllText(Path.Combine(delivery, "manifest", "delivery.json"),
                        "{\"release\":\"2.7.62\",\"package\":\"TIA_MCP_Delivery_v2.7.62_20260921\"}");
                File.WriteAllText(Path.Combine(delivery, "manifest", "package-manifest.json"), "{}");
                Directory.CreateDirectory(Path.Combine(delivery, "runtime", "tools"));
                File.WriteAllText(Path.Combine(delivery, "runtime", "tools", "TiaMcp.Updater.exe"), "fixture");
                Assert(UpdateCheck.Installed(delivery) == "2.7.62" && UpdateCheck.InstalledPackage(delivery) == "TIA_MCP_Delivery_v2.7.62_20260921",
                        "update: installed version comes from manifest\\delivery.json, absent elsewhere");
                Directory.CreateDirectory(Path.Combine(delivery, ".git"));
                Assert(UpdateCheck.IsSourceRepository(delivery), "update: a .git folder marks the source repository (no in-place update there)");
                string launch = UpdateCheck.LaunchArguments(@"C:\TIA MCP\runtime\tools\TiaMcp.Updater.exe", @"C:\TIA MCP\", 4242);
                Assert(launch == "-InstallRoot \"C:\\TIA MCP\" -WaitForPid 4242 -RelaunchConfigurator",
                        "update: the bundled updater gets the install root, caller pid and relaunch switch");
                Reject<InvalidOperationException>(() => UpdateCheck.Launch(delivery, 1), "update: launch boundary refuses a worktree or checkout");
                Assert(UpdateCheck.UpdaterPath(delivery).EndsWith(@"runtime\tools\TiaMcp.Updater.exe"),
                        "update: updater executable is selected from runtime/tools");
                // RunningEngines also lists every release's PlcWorker (the updater refuses while one runs), so another checkout's
                // running worker is a valid machine-wide entry; the format stays "<name>.exe PID <id>" (P8-04l).
                var runningPrefixes = new[] { "TiaMcp.Engine.V20.exe PID ", "TiaMcp.Engine.V21.exe PID ", "TiaMcp.FoundationHost.exe PID " }
                    .Concat(TiaVersionCatalog.Runnable
                            .Select(v => System.IO.Path
                                .GetFileNameWithoutExtension(TiaMcp.Core.Protocol.Locations.BundleLayout.GetProduct(v.Key).WorkerExecutable) + ".exe PID "))
                        .ToArray();
                Assert(runningPrefixes.Count(prefix => prefix.StartsWith("TiaMcp.PlcWorker.", StringComparison.Ordinal)) == 9,
                        "update: the running-process list covers the nine PlcWorker names");
                Assert(UpdateCheck.RunningEngines().All(x => runningPrefixes.Any(x.StartsWith)),
                        "update: running engines are listed by pid (the updater refuses while any runs)");
                WorkbenchUiTests(output);
                if (passed < 182) throw new Exception("Expected at least 182 configuration checks.");
            }
        }
    }
}
