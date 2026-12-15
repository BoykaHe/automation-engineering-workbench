using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using TiaMcp.Versioning;
using TiaOpenness.Gui.Localization;


namespace TiaOpenness.Gui.Configuration
{
    // The service cannot listen on its port. OwnService: the listener is an MCP service of this product, for example one left running after
    // the Workbench ended unexpectedly.
    internal sealed class PortUnavailableException(LocalizedText text, bool ownService = false) : Exception(text.Resolve())
    {
        internal LocalizedText Text { get; } = text;
        internal bool OwnService { get; } = ownService;
    }

    internal sealed class FirewallRuleConfigurationException(Exception cause) : Exception(cause.Message, cause) { }

    public sealed class ServerSettings
    {
        public int Version { get; set; }
        public string? ReleaseKey { get; set; }
        public string EffectiveReleaseKey { get { return string.IsNullOrEmpty(ReleaseKey) ? Version.ToString(CultureInfo.InvariantCulture) : ReleaseKey; } }
        public string Address { get; set; } = "";
        public int Port { get; set; }
        public string? TiaPath { get; set; }
    }

    public static class ConfigCore
    {
        public static readonly string StateDirectory = TiaMcp.Core.Protocol.Locations.DataLocations.Current.ConfigDirectory;
        public static string ClaudePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"); } }
        public static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024, RecursionLimit = 256 }; }

        public static string Prefix(string address, int port) => EndpointPrefix(address, port, TiaMcp.Core.Security.RemoteProxyPolicy.BindAddressAllowed);

        private static string RelayPrefix(string address, int port) => EndpointPrefix(address, port,
            ip => TiaMcp.Core.Security.RemoteProxyPolicy.BindAddressAllowed(ip)
                || ip.AddressFamily == AddressFamily.InterNetwork && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.Broadcast));

        internal static string EndpointPrefix(string address, int port, Func<IPAddress, bool>? allowed = null)
        {
            IPAddress? ip;
            if (!IPAddress.TryParse(address, out ip) || port < 1 || port > 65535
                || ip.AddressFamily == AddressFamily.InterNetwork && address != ip.ToString()
                || allowed != null && !allowed(ip))
                throw new ArgumentException(Loc.Current["Config.InvalidEndpoint"]);
            string host = ip.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + ip + "]" : ip.ToString();
            return "http://" + host + ":" + port.ToString(CultureInfo.InvariantCulture) + "/";
        }

        // Windows CommandLineToArgvW/CRT quoting, including embedded quotes and trailing backslashes.
        public static string Quote(string arg)
        {
            return TiaMcp.Shared.ProcessArguments.Quote(arg);
        }

        public static string Engine(string? root, int version)
        {
            return Engine(root, version.ToString(CultureInfo.InvariantCulture));
        }

        public static string Engine(string? root, string versionKey)
        {
            return Engine(root, versionKey, AppContext.BaseDirectory);
        }

        public static string Engine(string? root, string versionKey, string baseDirectory)
        {
            var version = TiaVersionCatalog.RequireRunnable(versionKey);
            root = TiaMcp.Core.Protocol.Locations.BundleLayout.RequireWorkbenchRoot(baseDirectory, root);
            var path = TiaMcp.Core.Protocol.Locations.BundleLayout.WorkbenchHostPath(root, versionKey, baseDirectory);
            if (!File.Exists(path)) throw new FileNotFoundException(Loc.Current.T("Config.EngineNotFound", version.DisplayName) + " " + path, path);
            return path;
        }

        public static string[] LocalArguments(string engine, string versionKey, string tia)
        {
            var product = TiaMcp.Core.Protocol.Locations.BundleLayout.GetProduct(versionKey);
            var directory = Path.GetDirectoryName(Path.GetFullPath(engine)) ?? string.Empty;
            var root = TiaMcp.Core.Protocol.Locations.BundleLayout.ResolveWorkbenchRoot(directory, null, null)
                ?? throw new TiaMcp.Core.Protocol.Locations.BundleResourceUnavailableException(Path.Combine(directory, "manifest", "package-manifest.json"));
            var expected = Engine(root, versionKey, directory);
            if (!string.Equals(Path.GetFullPath(engine), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException(Loc.Current.T("Config.EngineNotFound", TiaVersionCatalog.Get(versionKey).DisplayName) + " " + expected,
                        expected);
            return new[] { "--bundle-root", root, product.VersionOption, product.ReleaseKey, "--tia-portal-location", tia };
        }

        /// <summary>
        /// 自动探测 Portal V{version} 安装根目录，与引擎 Engineering.GetTiaPortalInstallPath 和服务就绪检查共用一个查找顺序
        /// （TiaMcp.Shared.OpennessEnvironment.InstallCandidates，issue #31）：TiaPortalLocation 环境变量 → 注册表
        /// HKLM\SOFTWARE\Siemens\Automation\_InstalledSW\TIAP{version}\{TIA_Opns,Global}\Path → 默认安装目录 → V16–V21 的小版本更新
        /// 注册表项和目录（高版本优先）。候选目录必须含该版本自己的 Openness API 标识（TiaVersionDescriptor.HasOwnApi）。
        /// 返回 (路径, 来源)；找不到返回 (null, 说明)。只读，不抛异常。
        /// </summary>
        public static KeyValuePair<string?, string> DetectTia(int version) { return DetectTia(version.ToString(CultureInfo.InvariantCulture)); }
        public static KeyValuePair<string?, string> DetectTia(string releaseKey)
            => DetectTia(releaseKey, TiaMcp.Shared.OpennessEnvironment.InstallMachine.Current());

        internal static KeyValuePair<string?, string> DetectTia(string releaseKey, TiaMcp.Shared.OpennessEnvironment.InstallMachine machine)
        {
            var descriptor = TiaVersionCatalog.RequireRunnable(releaseKey);
            int version = descriptor.MajorVersion;
            foreach (var candidate in TiaMcp.Shared.OpennessEnvironment.InstallCandidates(descriptor.Key, version, descriptor.InstallFolder, machine))
            {
                if (!TiaMcp.Shared.OpennessEnvironment.NamesRelease(candidate.Key, candidate.Value, version) || !descriptor.HasOwnApi(candidate.Key))
                    continue;
                string source = candidate.Value == TiaMcp.Shared.OpennessEnvironment.EnvironmentSource ? Loc.Current["Config.TiaEnvironmentSource"]
                    : candidate.Value == TiaMcp.Shared.OpennessEnvironment.RegistrySource ? Loc.Current.T("Config.TiaRegistrySource", version)
                    : Loc.Current["Config.TiaDefaultSource"];
                return new KeyValuePair<string?, string>(candidate.Key, source);
            }
            return new KeyValuePair<string?, string>(null, Loc.Current.T("Config.TiaNotFound", version));
        }

        public static void ValidateTia(string path, int version) { ValidateTia(path, version.ToString(CultureInfo.InvariantCulture)); }
        public static void ValidateTia(string path, string releaseKey)
        {
            var release = TiaVersionCatalog.RequireRunnable(releaseKey);
            if (release.FindApiDirectory(path) == null)
                throw new DirectoryNotFoundException(Loc.Current.T("Config.TiaApiNotFound", release.DisplayName, release.ApiAssembly));
        }

        public static void AtomicJson(string path, object value)
        {
            AtomicText(path, Json().Serialize(value));
        }

        public static void AtomicText(string path, string text)
        { AtomicText(path, text, path + ".bak_" + Guid.NewGuid().ToString("N")); }

        // The exact bytes AtomicText writes for a text: UTF-8 without a byte order mark.
        internal static byte[] TextBytes(string text) => new UTF8Encoding(false).GetBytes(text);

        internal static void AtomicText(string path, string text, string? backupPath) => AtomicBytes(path, TextBytes(text), backupPath);

        internal static void AtomicBytes(string path, byte[] bytes, string? backupPath)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, bytes);
                if (File.Exists(path)) File.Replace(temporary, path, backupPath);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public static void MergeServer(string path, string name, Dictionary<string, object> entry)
        {
            var root = File.Exists(path) ? Json().DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object> : new Dictionary<string, object>();
            if (root == null) throw new InvalidDataException(Loc.Current["Config.InvalidClaudeJson"]);
            object? raw;
            Dictionary<string, object>? servers;
            if (!root.TryGetValue("mcpServers", out raw)) servers = new Dictionary<string, object>();
            else
            {
                servers = raw as Dictionary<string, object>;
                if (servers == null) throw new InvalidDataException(Loc.Current.T("Config.InvalidServerMap", "mcpServers"));
            }
            servers[name] = entry;
            root["mcpServers"] = servers;
            AtomicJson(path, root);
        }

        public static Dictionary<string, object> RemoteEntry(string address, int port, string? engine = null, string version = "21")
        {
            var profile = new ClientProfile("claude-code", "Claude Code", "", "");
            return ClientProfiles.Entry(profile, true, address, port, engine ?? Engine(null, version), version, "");
        }

        public static string[] RelayArguments(string engine, string versionKey, string address, int port)
        {
            // Reuse the bundle resolution and executable identity checks of the local launcher.
            var local = LocalArguments(engine, versionKey, "");
            return new[] { local[0], local[1], "--relay", RelayPrefix(address, port) + "mcp" };
        }

        public static string VersionArgument(string releaseKey)
        { return TiaMcp.Core.Protocol.Locations.BundleLayout.GetProduct(releaseKey).VersionOption; }

        public static string Arguments(ServerSettings settings, string? bundleRoot = null)
        {
            var root = TiaMcp.Core.Protocol.Locations.BundleLayout.RequireWorkbenchRoot(AppContext.BaseDirectory, bundleRoot);
            return string
                .Join(" ", new[] {
                    "--bundle-root", root, VersionArgument(settings.EffectiveReleaseKey), settings.EffectiveReleaseKey, "--tia-portal-location",
                    settings.TiaPath ?? throw new ArgumentException("Invalid process argument."),
                "--transport", "http", "--http-prefix", Prefix(settings.Address, settings.Port), "--logging", "1" }.Select(Quote));
        }

        // The address of the service for clients on this computer. It needs no administrator rights, URL reservation or firewall rule.
        internal const string LoopbackAddress = "127.0.0.1";
        internal static bool IsLoopback(string address) => IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip);

        // Binds and listens as Kestrel does for the host, with the same socket defaults, and closes the socket again. Success means the host
        // can listen there now. Only for loopback: listening on another address can make Windows ask about the firewall.
        internal static SocketError TryListen(string address, int port)
        {
            var ip = IPAddress.Parse(address);
            if (!IPAddress.IsLoopback(ip)) throw new ArgumentException("A loopback address is required.", nameof(address));
            using var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try { socket.Bind(new IPEndPoint(ip, port)); socket.Listen(); return SocketError.Success; }
            catch (SocketException refused) { return refused.SocketErrorCode; }
        }

        // The network address: HTTP.sys answers whether this user may use the URL, as before the service listened with Kestrel.
        public static void CheckListener(string prefix)
        {
            using (var listener = new HttpListener())
            {
                listener.Prefixes.Add(prefix);
                listener.Start();
            }
        }

        internal delegate Dictionary<string, object>? JsonProbe(string url, ref HttpStatusCode? status);

        private static Dictionary<string, object>? GetJson(string url, ref HttpStatusCode? status)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Proxy = null;
            request.Timeout = 8000;
            request.ReadWriteTimeout = 8000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                status = response.StatusCode;
                return Json().DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
            }
        }

        public static string TestRemote(string address, int port) => TestRemote(address, port, null);

        internal static string TestRemote(string address, int port, Action<string>? reportMetrics, JsonProbe? probe = null)
        {
            probe ??= GetJson;
            string prefix = RelayPrefix(address, port);
            var timer = Stopwatch.StartNew();
            HttpStatusCode? status = null;
            Dictionary<string, object>? health, ready;
            try
            {
                health = probe(prefix + "mcp/health", ref status);
                status = null;
                ready = probe(prefix + "mcp/ready", ref status);
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse response)
            {
                status = response.StatusCode;
                throw;
            }
            finally
            {
                reportMetrics?.Invoke(status.HasValue ? $"{(int)status.Value} {status} · {timer.ElapsedMilliseconds} ms" : $"{timer.ElapsedMilliseconds} ms");
            }
            object? isReady;
            if (ready == null || !ready.TryGetValue("mcpHostReady", out isReady) || !(isReady is bool) || !(bool)isReady)
                throw new InvalidOperationException(Loc.Current["Config.RemoteNotReady"]);
            object? version;
            string versionText = (health != null && health.TryGetValue("fileVersion", out version) ? Convert.ToString(version) : null)
                ?? Loc.Current["Config.UnknownVersion"];
            return Loc.Current.T("Config.RemoteReady", versionText);
        }

        private static void RunChecked(string executable, string arguments)
        {
            var childEncoding = ChildConsoleEncoding();
            var info = new ProcessStartInfo(executable, arguments) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = childEncoding, StandardErrorEncoding = childEncoding };
            using (var process = Process.Start(info) ?? throw new InvalidOperationException(executable))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidOperationException(output.Result + "\n" + error.Result);
            }
        }

        internal static string FirewallRuleName(string address, int port) => "TIA-MCP-" + address + "-" + port;

        public static void ConfigureNetwork(string address, int port, string userSid)
        {
            string prefix = Prefix(address, port);
            var sid = new SecurityIdentifier(userSid);
            // Inspect exact reservation. Never delete/replace a reservation belonging to someone else.
            // netsh show succeeds even for an absent entry on some Windows versions, so add via HTTP API
            // would be needed to query ownership precisely. Adding an existing identical reservation is
            // handled by first checking its SDDL in netsh output below.
            string netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
            var childEncoding = ChildConsoleEncoding();
            var info = new ProcessStartInfo(netsh, "http show urlacl " + Quote("url=" + prefix)) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = childEncoding, StandardErrorEncoding = childEncoding };
            string existing;
            using (var check = Process.Start(info) ?? throw new InvalidOperationException(netsh))
            {
                var error = check.StandardError.ReadToEndAsync();
                existing = check.StandardOutput.ReadToEnd(); check.WaitForExit();
            }
            string sddl = "D:(A;;GX;;;" + sid.Value + ")";
            if (!existing.Contains(sddl))
                RunChecked(netsh, "http add urlacl " + Quote("url=" + prefix) + " " + Quote("sddl=" + sddl));
            string rule = FirewallRuleName(address, port);
            try { TiaOpenness.Core.Environment.WindowsFirewallRule.Configure(rule, "TIA MCP TCP " + port, address, port); }
            catch (Exception ex) { throw new FirewallRuleConfigurationException(ex); }
        }

        private static Encoding ChildConsoleEncoding()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
    }

}
