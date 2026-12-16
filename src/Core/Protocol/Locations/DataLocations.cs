#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TiaMcp.Core.Protocol.Locations
{
#if TIA_CORE_PROTOCOL
    public sealed class DataLocationIOException : IOException
#else
    internal sealed class DataLocationIOException : IOException
#endif
    {
        public string TargetPath { get; }
        public DataLocationIOException(string path, string message) : base("IO_FAILED: " + message + ": " + path) { TargetPath = path; }
    }
    // Linked assemblies share only BCL values so the engine and its adapters probe once.
#if TIA_CORE_PROTOCOL
    public sealed class DataLocations
#else
    internal sealed class DataLocations
#endif
    {
        private const string ProcessCacheKey = "TiaOpenness.Shared.DataLocations.v1";
        private static readonly Lazy<DataLocations> ProcessLocations = new Lazy<DataLocations>(ForProcess);
        public static readonly string ProcessKey = Process.GetCurrentProcess().Id + "-"
            + Process.GetCurrentProcess().StartTime.ToUniversalTime().ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid()
                .ToString("N");
        private const string HostKey = "TiaOpenness.Shared.DataLocations.host";
        public static string HostReleaseKey => AppDomain.CurrentDomain.GetData(HostKey) as string ?? "studio";
        public static void InitializeHost(string releaseKey)
        {
            TiaMcp.Versioning.TiaVersionCatalog.RequireRunnable(releaseKey);
            AppDomain.CurrentDomain.SetData(HostKey, releaseKey);
        }
        private readonly string primaryDataRoot;
        private readonly string localApplicationData;
        private readonly string temporaryDirectory;
        private readonly bool explicitDataRoot;
        private static readonly object LogGate = new object();
        private readonly Lazy<string> configDirectory;
        private readonly Lazy<string> outputRoot;
        private readonly Lazy<string> uiFilePath;
        // TIA Portal runs without elevation. It writes the files of every export itself, so its folders need that right as well.
        private readonly Func<string, bool?> normalProgramCanWrite;
        private readonly Lazy<string> tempDirectory, reportsDirectory, recoveryDirectory;

        public static readonly System.Threading.AsyncLocal<DataLocations> OverrideForTests = new System.Threading.AsyncLocal<DataLocations>();
        public static DataLocations Current => OverrideForTests.Value ?? ProcessLocations.Value;
        public string Root { get; }
        public string RecoveryAttemptedPath => recoveryDirectory.Value;
        public string WorkbenchDataDirectory => Root ?? Path.Combine(localApplicationData, "TiaOpennessStudio", "data");
        public string LocalApplicationDataDirectory => localApplicationData;
        public static string RoamingApplicationDataDirectory => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static string UserProfileDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public string SystemTempDirectory => temporaryDirectory;

        private DataLocations(string root, string localApplicationData, string temporaryDirectory, bool explicitDataRoot = false, string primaryDataRoot = null,
            Func<string, bool?> normalProgramCanWrite = null)
        {
            Root = root;
            this.primaryDataRoot = primaryDataRoot ?? root;
            this.localApplicationData = localApplicationData;
            this.temporaryDirectory = temporaryDirectory;
            this.explicitDataRoot = explicitDataRoot;
            this.normalProgramCanWrite = normalProgramCanWrite ?? NormalProgramRights.CanWrite;
            tempDirectory = new Lazy<string>(() => TiaFolder("temp", temporaryDirectory));
            reportsDirectory = new Lazy<string>(() => TiaFolder("reports", Path.Combine(temporaryDirectory, "TiaMcpReports")));
            recoveryDirectory = new Lazy<string>(() => TiaFolder("recovery", FallbackPath(localApplicationData, "TiaMcp/recovery")
                ?? Path.Combine(this.primaryDataRoot ?? AppContext.BaseDirectory, "recovery")));
            configDirectory = new Lazy<string>(PrepareConfig);
            outputRoot = new Lazy<string>(PrepareOutputRoot);
            uiFilePath = new Lazy<string>(PrepareUi);
        }

        private static DataLocations ForProcess()
        {
            // Each linked copy has its own statics; use an interned lock and AppDomain data
            // to keep the decision identical even if an environment variable later changes.
            lock (string.Intern(ProcessCacheKey))
            {
                var cached = AppDomain.CurrentDomain.GetData(ProcessCacheKey) as string[];
                if (cached == null)
                {
                    // LOCALAPPDATA normally equals the known folder; honouring it keeps isolated test profiles out of the real one.
                    string? localOverride = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                    var locations = Resolve(AppContext.BaseDirectory,
                        Environment.GetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY"),
                        !string.IsNullOrWhiteSpace(localOverride) && Path.IsPathRooted(localOverride) ? localOverride
                            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.GetTempPath());
                    cached = new[] {
                        locations.Root, locations.localApplicationData, locations.temporaryDirectory, locations.explicitDataRoot.ToString(), locations
                            .primaryDataRoot
                    };
                    AppDomain.CurrentDomain.SetData(ProcessCacheKey, cached);
                }
                return new DataLocations(cached[0], cached[1], cached[2], bool.Parse(cached[3]), cached[4]);
            }
        }

        // Explicit inputs let offline tests exercise isolated layouts without changing the host cache.
        public static DataLocations Resolve(string baseDirectory, string configured, string localApplicationData, string temporaryDirectory,
            Func<string, bool?> normalProgramCanWrite = null)
        {
            string root = null, primary = null;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var prefix = Path.GetPathRoot(configured);
                if (!Path.IsPathRooted(configured) ||
                    (Path.DirectorySeparatorChar == '\\' && prefix.Length < 3))
                    throw new ArgumentException("TIA_MCP_DATA_DIRECTORY must be an absolute path.");
                root = Path.GetFullPath(configured);
            }
            else
            {
                var bundle = BundleLayout.FindRoot(baseDirectory) ?? BundleLayout.FindWorkbenchRoot(baseDirectory);
                if (bundle != null)
                {
                    primary = File.Exists(Path.Combine(bundle, "TiaPortalOpenness.slnx"))
                        ? Path.Combine(bundle, "bin-build", "data")
                        : Path.Combine(bundle, "data");
                    if (CanWrite(primary)) root = primary;
                }
            }
            return new DataLocations(root, localApplicationData, temporaryDirectory, !string.IsNullOrWhiteSpace(configured), primary,
                normalProgramCanWrite);
        }

        // A configured data root is never replaced; ProtectedFolder reports it.
        private string TiaFolder(string folder, string fallback)
        {
            string primary = At(folder, null);
            return primary != null && (explicitDataRoot || NormalProgramCanWrite(primary) != false) ? primary : fallback;
        }

        // Null when the access list does not decide; the write probe of this process then stands. Nothing is created to find out.
        private bool? NormalProgramCanWrite(string folder) => normalProgramCanWrite(ExistingFolder(folder));

        private static string ExistingFolder(string folder)
        {
            while (!Directory.Exists(folder) && Path.GetDirectoryName(folder) is string parent) folder = parent;
            return folder;
        }

        // Only an elevated process has more rights than TIA Portal. A server decides with its own accounts, which a local token does not hold.
        public static bool AccessListDecides(string folder, bool elevated)
        {
            if (!elevated) return false;
            string path = folder.Replace('/', '\\');
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return false;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            string drive = Path.GetPathRoot(path);
            return !string.IsNullOrEmpty(drive) && new DriveInfo(drive).DriveType != DriveType.Network;
        }

        // The product folder for which normal programs, TIA Portal among them, have no write access. Null when there is none.
        public string ProtectedFolder => Root == null ? primaryDataRoot
            : new[] { At("temp", null), At("reports", null), At("recovery", null), PrimaryOutputRoot }
                .FirstOrDefault(folder => NormalProgramCanWrite(folder) == false);

        // A configured data root stays in use even when it is the protected folder.
        public bool OutputRootIsKept => explicitDataRoot;

        // After a failed export: the folder when TIA Portal has no write access to it, otherwise null. The per-call folder is named by its parent.
        public string FolderTiaCannotWrite(string folder)
        {
            folder = Path.GetFullPath(folder);
            if (!(NormalProgramCanWrite(folder) is bool allowed ? !allowed : WriteDenied(ExistingFolder(folder)))) return null;
            string temp = Path.GetFullPath(tempDirectory.Value);
            return folder.StartsWith(temp, StringComparison.OrdinalIgnoreCase) ? temp : folder;
        }

        private static void Probe(string directory)
        {
            var probe = Path.Combine(directory, ".write-probe-" + Guid.NewGuid().ToString("N"));
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                stream.WriteByte(0);
        }

        // Only refused access: a full disk or a lost connection is not a matter of rights.
        private static bool WriteDenied(string directory)
        {
            try { Probe(directory); return false; }
            catch (UnauthorizedAccessException) /* swallow(env-probe): refused access is the answer */ { return true; }
            catch (IOException) /* swallow(env-probe): the failed operation keeps its own error */ { return false; }
        }

        private static bool CanWrite(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                Probe(directory);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException) /* swallow(logging-failure): probe failure selects a purpose fallback; the final write failure is reported */
            {
                // A failed probe selects the purpose fallback; only a failed final write is reported.
                return false;
            }
        }

        public string DiagnosticsDirectory => Diagnostics(Environment.GetEnvironmentVariable("TIA_MCP_DIAGNOSTICS_DIRECTORY"));
        public string Diagnostics(string configured) => !string.IsNullOrWhiteSpace(configured) ? configured :
            Root != null ? Path.Combine(Root, "diagnostics") : UserPath(localApplicationData, "TiaMcp/diagnostics", "DIAGNOSTIC_WRITE_FAILED");
        private const string LeaseFolder = "leases", FallbackLeaseFolder = "instance-leases", SpillFolder = "worker-spills";
        public string LeasesDirectory => At(LeaseFolder, Path.Combine(localApplicationData, "TiaMcp", FallbackLeaseFolder));
        public string ConfigDirectory => configDirectory.Value;
        public string OutputRoot => outputRoot.Value;
        private string PrimaryOutputRoot => Root == null ? null : Path.Combine(explicitDataRoot ? Root : Path.GetDirectoryName(Root), "exports");
        private string PrepareOutputRoot()
        {
            string primary = PrimaryOutputRoot;
            if (primary != null && !explicitDataRoot && NormalProgramCanWrite(primary) == false) primary = null;
            try { return WritableDirectory(primary, FallbackPath(localApplicationData, "TiaMcp/exports"), "IO_FAILED"); }
            catch (IOException) /* swallow(env-probe): no usable output root means every caller target needs approval */ { return null; }
        }
        public string UiFilePath => uiFilePath.Value;
        public string LogsDirectory =>
            WritableDirectory(Root == null ? null : Path.Combine(Root, "logs"), FallbackPath(temporaryDirectory, "TiaMcp/logs"), "IO_FAILED");
        public string[] LogReadRoots =>
            ReadRoots(primaryDataRoot == null ? null : Path.Combine(primaryDataRoot, "logs"), FallbackPath(temporaryDirectory, "TiaMcp/logs"));
        public string[] AuditReadRoots
        {
            get
            {
                var primary = primaryDataRoot == null ? null : Path.Combine(primaryDataRoot, "logs", "audit");
                var fallback = FallbackPath(localApplicationData, "TiaMcp/logs/audit");
                var roots = new List<string>();
                if (primary != null && (Root != null || Directory.Exists(primary))) roots.Add(primary);
                if (!explicitDataRoot && fallback != null && (roots.Count == 0 || Directory.Exists(fallback))) roots.Add(fallback);
                return roots.ToArray();
            }
        }
        private string[] ReadRoots(string primary, string fallback)
        {
            var roots = new List<string>();
            if (primary != null) roots.Add(primary);
            if (!explicitDataRoot && fallback != null && Path.IsPathRooted(fallback) && fallback != primary) roots.Add(fallback);
            return roots.ToArray();
        }
        public string AuditDirectory => Root != null ? Path.Combine(Root, "logs", "audit")
            : UserPath(localApplicationData, "TiaMcp/logs/audit", "DIAGNOSTIC_WRITE_FAILED");
        public string WritableAuditDirectory => WritableDirectory(Root == null ? null : Path.Combine(Root, "logs", "audit"),
            FallbackPath(localApplicationData, "TiaMcp/logs/audit"), "DIAGNOSTIC_WRITE_FAILED");
        public string LogDirectory(string releaseKey)
        {
            if (releaseKey != "studio") TiaMcp.Versioning.TiaVersionCatalog.RequireRunnable(releaseKey);
            return WritableDirectory(Root == null ? null : Path.Combine(Root, "logs", releaseKey),
                FallbackPath(temporaryDirectory, "TiaMcp/logs/" + releaseKey), "IO_FAILED");
        }
        public string LogFile(string name, string releaseKey, string session = null)
        {
            if (Path.GetFileName(name) != name || string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A log filename is required.");
            if (session != null && !Guid.TryParseExact(session, "N", out _)) throw new ArgumentException("Session must be a GUID.");
            return Path.Combine(LogDirectory(releaseKey), Path.GetFileNameWithoutExtension(name) + "-" + ProcessKey
                + (session == null ? "" : "-" + session) + Path.GetExtension(name));
        }
        public void AppendLog(string name, string releaseKey, string message)
        {
            lock (LogGate)
                File.AppendAllText(LogFile(name, releaseKey), message + Environment.NewLine, new System.Text.UTF8Encoding(false));
        }
        private const string FailureCacheKey = "TiaOpenness.Shared.DataLocations.logFailures";
        public static void ReportLogFailure(string purpose, Exception error)
        {
            // Linked copies share the suppression set as well as the selected paths.
            lock (string.Intern(FailureCacheKey))
            {
                var reported = AppDomain.CurrentDomain.GetData(FailureCacheKey) as HashSet<string>;
                if (reported == null) AppDomain.CurrentDomain.SetData(FailureCacheKey, reported = new HashSet<string>(StringComparer.Ordinal));
                if (!reported.Add(purpose)) return;
            }
            ReportFailure("IO_FAILED", error);
        }
        public static void ReportFailure(string code, Exception error)
        {
            string message = code + ": " + error.Message;
            try
            {
                // Trace.TraceError is conditional on TRACE, which some release/test builds omit.
                foreach (TraceListener listener in Trace.Listeners)
                {
                    listener.TraceEvent(new TraceEventCache(), "TiaMcp", TraceEventType.Error, 0, message);
                    if (Trace.AutoFlush) listener.Flush();
                }
            }
            catch (Exception) /* swallow(logging-failure): an unavailable Trace listener must not replace the original failure */ { }
            try { Console.Error.WriteLine(message); }
            catch (Exception) /* swallow(logging-failure): unavailable stderr must not replace the original file-write failure */ { }
        }

        public const int PlainLogCopies = 32;
        private static readonly Regex PlainLogName =
            new Regex(@"^(?<purpose>TiaMcpServer(?:\.hmi-read|\.native-export)?|TiaOpenness\.crash)-(?<pid>[1-9][0-9]*)-(?<start>[0-9]{8}-[0-9]{6}-[0-9]{7})-[a-f0-9]{32}(?:-[a-f0-9]{32})?\.log$",
                RegexOptions.CultureInvariant);
        public static void PruneLogsAtStartup()
        {
            try { Current.PruneLogs(); }
            catch (Exception ex) { ReportLogFailure("plain-log-retention", ex); }
        }
        public void PruneLogs()
        {
            // Retention examines both product roots even when an explicit data root disables write fallback.
            var roots = new[] { primaryDataRoot == null ? null : Path.Combine(primaryDataRoot, "logs"), FallbackPath(temporaryDirectory, "TiaMcp/logs") };
            foreach (var root in roots.Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var key in TiaMcp.Versioning.TiaVersionCatalog.Runnable.Select(r => r.Key).Concat(new[] { "studio" }))
                {
                    string directory = Path.Combine(root, key);
                    try { PruneDirectory(directory); }
                    catch (Exception ex) { ReportLogFailure("plain-log-retention", new IOException(directory + ": " + ex.Message, ex)); }
                }
        }
        private static void PruneDirectory(string directory)
        {
            if (!Directory.Exists(directory)) return;
            for (var parent = new DirectoryInfo(directory); parent != null; parent = parent.Parent)
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) return;
            var files = Directory.GetFiles(directory, "*.log").Select(path => new { Path = path, Match = PlainLogName.Match(Path.GetFileName(path)) })
                .Where(file => file.Match.Success && int
                        .TryParse(file.Match.Groups["pid"].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
                            out _)
                    && DateTime.TryParseExact(file.Match.Groups["start"].Value, "yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _));
            foreach (var purpose in files.GroupBy(file => file.Match.Groups["purpose"].Value))
                foreach (var file in purpose.OrderByDescending(file => File.GetLastWriteTimeUtc(file.Path)).ThenBy(file => file.Path, StringComparer.Ordinal)
                        .Skip(PlainLogCopies))
                {
                    if ((File.GetAttributes(file.Path) & FileAttributes.ReparsePoint) != 0 || IsLiveProcess(file.Match)) continue;
                    try
                    {
                        // Exclusive open rejects readers and writers; deletion happens under this handle.
                        using (new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                    }
                    catch (FileNotFoundException) /* swallow(logging-failure): another startup may already have pruned this file */ { }
                    catch (IOException ex) when ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33) /* swallow(logging-failure): open or locked logs remain for a later startup */ { }
                    catch (Exception ex) { ReportLogFailure("plain-log-retention", new IOException(file.Path + ": " + ex.Message, ex)); }
                }
        }
        private static bool IsLiveProcess(Match name)
        {
            try
            {
                using (var process = Process.GetProcessById(int.Parse(name.Groups["pid"].Value, CultureInfo.InvariantCulture)))
                    return process.StartTime.ToUniversalTime().ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) == name.Groups["start"].Value;
            }
            catch (ArgumentException) /* swallow(logging-failure): the owning process has exited */ { return false; }
            catch (InvalidOperationException) /* swallow(logging-failure): the process exited while its start time was read */ { return false; }
            catch (System.ComponentModel.Win32Exception) /* swallow(logging-failure): retain a file when its process start time cannot be inspected */ { return true; }
            catch (SecurityException) /* swallow(logging-failure): retain a file when process inspection is denied */ { return true; }
        }
        public string ReportsDirectory => reportsDirectory.Value;
        public string TestLibraryDirectory => At("test-library", Path.Combine(localApplicationData, "TiaMcp", "test-library"));
        public string TestRunsDirectory => At("test-runs", Path.Combine(localApplicationData, "TiaMcp", "test-runs"));
        public string TempDirectory => Ensure(tempDirectory.Value);
        public string WorkerSpillsDirectory => Ensure(At(SpillFolder, Path.Combine(localApplicationData, "TiaMcp", SpillFolder)));

        // Longest worker-written relative file per use, in UTF-16 units. For a user-chosen
        // block, trace or script name only its fixed directory, separators and extension count.
        private const string GuidName = "00000000000000000000000000000000";
        private const string LogProcess = "2147483647-yyyyMMdd-HHmmss-fffffff-" + GuidName;
        private const string SpillPath = SpillFolder + "/" + GuidName + ".json.pending"; // 59
        private const string LeasePath = LeaseFolder + "/2147483647-9223372036854775807.holder"; // 44
        private const string FallbackLeasePath = FallbackLeaseFolder + "/2147483647-9223372036854775807.holder"; // 53
        private const string RotatedJournalPath = "diagnostics/calls-" + LogProcess + ".jsonl.255"; // 95
        private const string NativeExportLogPath = "logs/studio/TiaMcpServer.native-export-" + LogProcess + ".log"; // 110
        private const string VciProofPath = "temp/vci-proof-" + GuidName + "/defaults.xml"; // 60
        private const string BlockExportPath = "temp/TiaMcpServer_Export_" + GuidName + "/.xml"; // 62
        private const string GlobalScriptPath = "temp/TiaMcpServer/GlobalScriptEdits/" + GuidName + "/candidate/.hmi.yml"; // 87
        private const string AlarmReadbackPath = "temp/alarm-readback-" + GuidName + "/InstanceTexts.xlsx"; // 71
        private const string PlcReadbackPath = "temp/plc-import-readback-" + GuidName + "/readback.xml"; // 70
        private const string ProjectTextsPath = "temp/tia-project-texts-" + GuidName + "/texts.xlsx"; // 66
        private const string CfcPreflightPath = "temp/tia-mcp-cfc-preflight-" + GuidName + ".xml.zip"; // 67
        private const string UnifiedReadPath = "temp/tia-mcp-read-" + GuidName + "/Type.def.hmi.yml"; // 67
        private const string OpcUaInterfacePath = "temp/TiaMcp-OpcUa-" + GuidName + "/interface.xml"; // 64
        private const string PlcImportPath = "temp/tia_mcp_import_" + GuidName + ".xml"; // 56
        private const string WatchTablePath = "temp/tia-mcp-wt-" + GuidName + ".xml"; // 52
        private const string TracePath = "temp/tia_trace_00000000/.xml"; // 28
        private const string MoveRecoveryPath = "recovery/plc-move-" + GuidName + "/original.xml"; // 63
        private const string ImportRecoveryPath = "recovery/plc-import-" + GuidName + "/2147483647.xml"; // 67
        private const string TagExportPath = "exports/tia-tag-probe-" + GuidName + "/.def.hmi.yml"; // 67
        private const string JournalSettingsPath = "config/journal-retention.settings.lock"; // 38

        // With no selected root, logs and temporary files use the system temp directory.
        private static readonly int FallbackWorkerPathLength = new[] {
            SpillPath, FallbackLeasePath, RotatedJournalPath, TagExportPath
        }.Max(path => path.Length);
        private static readonly int SelectedWorkerPathLength = new[] {
            SpillPath, LeasePath, RotatedJournalPath, TagExportPath, JournalSettingsPath, NativeExportLogPath,
            VciProofPath, BlockExportPath, GlobalScriptPath, AlarmReadbackPath, PlcReadbackPath, ProjectTextsPath,
            CfcPreflightPath, UnifiedReadPath, OpcUaInterfacePath, PlcImportPath, WatchTablePath, TracePath, MoveRecoveryPath, ImportRecoveryPath
        }.Max(path => path.Length);

        public string Net48WorkerDataRootRefusal()
        {
            string root = Path.GetFullPath(Root ?? Path.Combine(localApplicationData, "TiaMcp"));
            // MAX_PATH includes the terminating NUL. Reserve one separator between the root and the relative filename.
            int maximum = 260 - 1 - 1 - (Root == null ? FallbackWorkerPathLength : SelectedWorkerPathLength);
            if (root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length > maximum)
                return $"The net48 worker data root must be at most {maximum} characters, excluding a trailing separator. "
                    + $"Select a shorter absolute path with TIA_MCP_DATA_DIRECTORY. Current root: {root}";
            return null;
        }

        private string At(string folder, string fallback) => Root == null ? fallback : Path.Combine(Root, folder);
        private static string UserPath(string root, string relative, string code)
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
                throw new IOException(code + ": User directory is unavailable: " + (root ?? "<missing>") + "/" + relative);
            return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        }
        private static string FallbackPath(string root, string relative) => string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root)
            ? null : Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        private string WritableDirectory(string primary, string fallback, string code)
        {
            if (primary != null && CanWrite(primary)) return primary;
            if (!explicitDataRoot && !string.IsNullOrWhiteSpace(fallback) && Path.IsPathRooted(fallback) && CanWrite(fallback)) return fallback;
            throw new IOException(code + ": No writable directory: " + primary + "; fallback: " + (fallback ?? "<missing>"));
        }

        public static string EcosystemPython(string configured, string localApplicationData)
        {
            if (configured != null)
            {
                if (string.IsNullOrWhiteSpace(configured) || !Path.IsPathRooted(configured))
                    throw new DataLocationIOException(configured, "TIA_MCP_PLC_TOOLS_PYTHON must be an absolute path");
                if (!File.Exists(configured)) throw new DataLocationIOException(configured, "Python executable is unavailable");
                return configured;
            }
            if (string.IsNullOrWhiteSpace(localApplicationData) || !Path.IsPathRooted(localApplicationData))
                throw new DataLocationIOException((localApplicationData ?? "<missing LocalAppData>") + "/TiaMcp/ecosystem-python",
                        "LocalAppData is unavailable");
            string directory = Path.Combine(localApplicationData, "TiaMcp", "ecosystem-python");
            string python = Path.Combine(directory, "Scripts", "python.exe");
            if (!Directory.Exists(directory)) throw new DataLocationIOException(directory, "Python environment is unavailable");
            if (!CanWrite(directory)) throw new DataLocationIOException(directory, "Python environment is not writable");
            if (!File.Exists(python)) throw new DataLocationIOException(python, "Python executable is unavailable");
            return python;
        }
        public string EcosystemPythonExecutable => EcosystemPython(Environment.GetEnvironmentVariable("TIA_MCP_PLC_TOOLS_PYTHON"), localApplicationData);
        private static string Ensure(string directory)
        {
            Directory.CreateDirectory(directory);
            return directory;
        }

        private string PrepareConfig()
        {
            var previous = Path.Combine(localApplicationData, "TiaPortalMcp");
            var target = At("config", previous);
            if (Root != null && Directory.Exists(previous))
                foreach (var file in Directory.GetFiles(previous))
                    if (!Path.GetFileName(file).Equals("approval.settings", StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileName(file).Equals("approval.settings.lock", StringComparison.OrdinalIgnoreCase))
                        CopyIfMissing(file, Path.Combine(target, Path.GetFileName(file)));
            return target;
        }

        private string PrepareUi()
        {
            var previous = Path.Combine(localApplicationData, "TiaOpennessStudio", "ui.settings");
            var target = Root == null ? previous : Path.Combine(Root, "ui", "ui.settings");
            if (Root != null) CopyIfMissing(previous, target);
            return target;
        }

        private static void CopyIfMissing(string source, string target)
        {
            if (File.Exists(target) || !File.Exists(source)) return;
            Ensure(Path.GetDirectoryName(target));
            try { File.Copy(source, target, false); }
            catch (IOException ex) when (File.Exists(target))
            {
                // Another process may have migrated or saved the same settings first.
                Trace.TraceInformation("Keeping existing settings: " + ex.Message);
            }
        }
    }

    // Whether the current user's programs can add files to a folder when they run without elevation. An elevated process asks the
    // access list with the unelevated token that Windows links to its own. Null without such a token, on a server or when unreadable.
    internal static class NormalProgramRights
    {
        private const int ElevationType = 18, LinkedToken = 19, FullElevation = 2, IdentificationLevel = 1;
        private const uint DuplicateAndQuery = 0x000A, OwnerGroupAndAccessList = 7, AddFilesAndFolders = 6;

        internal static bool? CanWrite(string directory)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            IntPtr own = IntPtr.Zero, linked = IntPtr.Zero, token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), DuplicateAndQuery, out own)) return null;
                bool elevated = GetTokenInformation(own, ElevationType, out IntPtr type, IntPtr.Size, out _) && type.ToInt64() == FullElevation;
                if (!DataLocations.AccessListDecides(directory, elevated)) return null;
                GetFileSecurityW(directory, OwnerGroupAndAccessList, null, 0, out uint length);
                if (length == 0) return null;
                var descriptor = new byte[length];
                if (!GetFileSecurityW(directory, OwnerGroupAndAccessList, descriptor, length, out _)
                    || !GetTokenInformation(own, LinkedToken, out linked, IntPtr.Size, out _)
                    || !DuplicateToken(linked, IdentificationLevel, out token)) return null;
                var mapping = new GenericMapping { Read = 0x120089, Write = 0x120116, Execute = 0x1200A0, All = 0x1F01FF };
                var privileges = new byte[256];
                uint privilegesLength = (uint)privileges.Length;
                return AccessCheck(descriptor, token, AddFilesAndFolders, ref mapping, privileges, ref privilegesLength, out _, out bool allowed)
                    ? allowed : (bool?)null;
            }
            finally
            {
                foreach (var handle in new[] { own, linked, token })
                    if (handle != IntPtr.Zero) CloseHandle(handle);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GenericMapping { internal uint Read, Write, Execute, All; }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetFileSecurityW(string path, uint information, byte[] descriptor, uint length, out uint needed);
        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetTokenInformation(IntPtr token, int information, out IntPtr value, int length, out int needed);
        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool DuplicateToken(IntPtr token, int level, out IntPtr duplicate);
        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool AccessCheck(byte[] descriptor, IntPtr token, uint desired, ref GenericMapping mapping, byte[] privileges,
            ref uint privilegesLength, out uint granted, out bool allowed);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
