using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Versioning;
using TiaOpenness.Contracts.Models;
using TiaMcp.Core.Security;

namespace TiaOpenness.Core.Environment
{
    // Info is a neutral observation: nothing to fix now, so the page does not count it as needing attention.
    public enum EnvironmentFindingStatus { Pass, Fail, Unknown, Guidance, Info }

    public sealed class EnvironmentFinding
    {
        public string Id { get; }
        public EnvironmentFindingStatus Status { get; }
        public string Result { get; }
        public string Evidence { get; }
        // Per installed release key, where a check inspects releases: "installed" for installations; "match", "missing", "path", "date"
        // or "hash" for the Openness AllowList. Empty for other checks.
        public IReadOnlyDictionary<string, string> ReleaseStates { get; set; } = new Dictionary<string, string>();
        public EnvironmentFinding(string id, EnvironmentFindingStatus status, string result, string? evidence = "")
        { Id = id; Status = status; Result = result; Evidence = evidence ?? ""; }
    }

    // Environment checks use the same product table as client configuration.
    public static class EnvironmentBundleFiles
    {
        public static string HostExecutable(string key)
        { return TiaMcp.Core.Protocol.Locations.BundleLayout.GetProduct(key).Executable; }

        public static string WorkerExecutable(string key) { return TiaMcp.Core.Protocol.Locations.BundleLayout.GetProduct(key).WorkerExecutable; }

        public static string Host(string? root, string key)
        { return TiaMcp.Core.Protocol.Locations.BundleLayout.WorkbenchHostPath(root, key, root); }

        public static string? SelectHost(string? root, string? releaseKey, Func<string, bool> exists)
        {
            var key = SelectHostRelease(root, releaseKey, exists);
            return key == null ? null : Host(root, key);
        }

        // The release key of the host SelectHost returns; the doctor fix passes it as --release-key.
        public static string? SelectHostRelease(string? root, string? releaseKey, Func<string, bool> exists)
        {
            if (string.IsNullOrEmpty(root)) return null;
            IEnumerable<string> keys = releaseKey is { Length: > 0 } ? new[] { releaseKey } : TiaVersionCatalog.Runnable.Select(v => v.Key);
            return keys.FirstOrDefault(key => exists(Host(root, key)));
        }

        public static IEnumerable<string> Required(string? root, string key)
        {
            var release = TiaVersionCatalog.Get(key);
            var host = Host(root, key);
            var directory = Path.GetDirectoryName(host) ?? string.Empty;
            yield return host;
            yield return Path.Combine(directory, "TiaMcp.Logic.dll");
            yield return Path.Combine(directory, "ModelContextProtocol.dll");
            yield return Path.Combine(directory, "ModelContextProtocol.Core.dll");
            if (release.HostKind == "foundation")
            {
                yield return Path.Combine(directory, "release-key.txt");
                yield return Path.ChangeExtension(host, ".dll");
                yield return Path.ChangeExtension(host, ".deps.json");
                yield return Path.ChangeExtension(host, ".runtimeconfig.json");
                yield return TiaMcp.Core.Protocol.Locations.BundleLayout.WorkerPath(root, key);
                yield return Path.Combine(directory, "TiaMcp.WorkerChannel.dll");
                yield return Path.Combine(directory, "TiaMcp.Core.Security.dll");
                yield return Path.Combine(directory, "TiaMcp.Core.Protocol.dll");
                yield return Path.Combine(directory, "worker", "TiaMcp.Adapters.Contracts.dll");
                yield return Path.Combine(directory, "worker", "TiaMcp.Core.Security.dll");
                yield return Path.Combine(directory, "worker", "TiaMcp.Adapter." + key + ".dll");
                yield return TiaMcp.Core.Protocol.Locations.BundleLayout.WorkerPath(root, key) + ".config";
                // Every release loads the same host dependency graph, including the runtime assembly.
                yield return Path.Combine(directory, "TiaMcp.Runtime.dll");
            }
        }
    }

    public sealed class EnvironmentCheckContext
    {
        public string? ReleaseKey { get; set; }
        public string? BundleRoot { get; set; }
        public string? DataRoot { get; set; }
        public string? ConfigDirectory { get; set; }
        public string? LogsDirectory { get; set; }
        public string? DiagnosticsDirectory { get; set; }
        public string? AuditDirectory { get; set; }
        public string[]? LogReadRoots { get; set; }
        public string[]? AuditReadRoots { get; set; }
        public bool UserFallback { get; set; }
        // The product folder that normal programs cannot write to, and where its exports go instead.
        public string? ProtectedFolder { get; set; }
        public string? OutputRoot { get; set; }
        public string? HttpPrefix { get; set; }
        public string? HttpConfigurationPath { get; set; }
        public string? HttpEndpointError { get; set; }
        public string[] RemoteEndpoints { get; set; } = Array.Empty<string>();
    }

    public readonly struct PortOwner(string endpoint, int processId, string processName, string? executablePath)
    {
        // A tab separates the banner label from the diagnostic path. Windows filenames cannot contain tabs.
        public const char EvidenceSeparator = '\t';
        public int ProcessId { get; } = processId;
        public string ProcessName => processName;
        // Whether this listener can be the one a program meets at that address: the same address or a wildcard. A listener on another
        // address of this computer uses the same port number without a conflict.
        public bool Covers(System.Net.IPAddress address) => Address is not { } listener || listener.Equals(address)
            || listener.Equals(System.Net.IPAddress.Any) || listener.Equals(System.Net.IPAddress.IPv6Any);
        internal bool ListensAt(System.Net.IPAddress address) => Address is { } listener && listener.Equals(address);
        // "127.0.0.1:8765" or "[::1]:8765"; null for anything else.
        private System.Net.IPAddress? Address => endpoint.LastIndexOf(':') is > 0 and var port
            && System.Net.IPAddress.TryParse(endpoint.Substring(0, port).Trim('[', ']'), out var listener) ? listener : null;
        public string? ExecutablePath { get; } = executablePath;
        public override string ToString() => FormattableString.Invariant(
            $"{endpoint} PID={ProcessId} {processName}{EvidenceSeparator}({ExecutablePath ?? "path unavailable"})");
    }

    // One running TIA Portal process; a null owner SID or session id could not be read. TokenDenied: Windows refused to open the
    // process or its token, which for a process in the current session usually means it runs elevated or as another user.
    public readonly struct PortalProcessOwner(int processId, string? ownerSid, int? sessionId, bool tokenDenied = false)
    {
        public int ProcessId { get; } = processId;
        public string? OwnerSid { get; } = ownerSid;
        public int? SessionId { get; } = sessionId;
        public bool TokenDenied { get; } = tokenDenied;
    }

    // The current user and Windows session beside the owner of every running TIA Portal process.
    public sealed class PortalOwnership
    {
        public string CurrentUserSid { get; }
        public int CurrentSessionId { get; }
        public IReadOnlyList<PortalProcessOwner> Processes { get; }
        public PortalOwnership(string currentUserSid, int currentSessionId, IReadOnlyList<PortalProcessOwner> processes)
        { CurrentUserSid = currentUserSid; CurrentSessionId = currentSessionId; Processes = processes; }

        public bool OtherUser(PortalProcessOwner process)
            => process.OwnerSid != null && !string.Equals(process.OwnerSid, CurrentUserSid, StringComparison.OrdinalIgnoreCase);
        public bool OtherSession(PortalProcessOwner process) => process.SessionId.HasValue && process.SessionId.Value != CurrentSessionId;
        public bool LikelyElevated(PortalProcessOwner process)
            => process.OwnerSid == null && process.TokenDenied && process.SessionId == CurrentSessionId;

        // Evidence names the relation to the current user only: never a SID or another account's name (diagnostic bundles share it).
        public string Describe(PortalProcessOwner process)
            => "PID=" + process.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " user=" + (process.OwnerSid == null ? (LikelyElevated(process) ? "denied (likely elevated)" : "unreadable")
                    : OtherUser(process) ? "other user" : "current user")
                + " session=" + (!process.SessionId.HasValue ? "unreadable" : OtherSession(process) ? "other session" : "current session");
    }

    // The same policies run with Windows sources and isolated offline fakes.
    // A probe a caller does not set fails when the check reaches it; the check turns that into an Unknown finding.
    public sealed class EnvironmentProbeSources
    {
        private static Exception Unconfigured() => new InvalidOperationException("The environment probe is not configured.");

        public Func<DoctorReport> Doctor { get; set; } = () => throw Unconfigured();
        public Func<bool?> ListedGroupMember { get; set; } = () => throw Unconfigured();
        public Func<string, bool> FileExists { get; set; } = _ => throw Unconfigured();
        public Func<string, IEnumerable<string>> Directories { get; set; } = _ => throw Unconfigured();
        public Func<string, bool> Writable { get; set; } = _ => throw Unconfigured();
        public Func<int, PortOwner[]> PortOwners { get; set; } = _ => throw Unconfigured();
        public Func<PortalOwnership> PortalOwners { get; set; } = () => throw Unconfigured();
        public Func<string, string?>? ResolveFinalPath { get; set; }
        public Func<string, bool?> UrlReserved { get; set; } = _ => throw Unconfigured();
        public Func<string, bool?> FirewallAllowed { get; set; } = _ => throw Unconfigured();
        // The same rule, and the name of one that blocks the host program or the port: empty without one, null when the rules cannot be read.
        // NetworkKnown: Windows lists the network of the address, so the block rule is certainly meant for it.
        private Func<string, string?, (bool? Allowed, string? BlockedBy, bool NetworkKnown)>? firewall;
        public Func<string, string?, (bool? Allowed, string? BlockedBy, bool NetworkKnown)> Firewall
        { get => firewall ?? ((prefix, _) => (FirewallAllowed(prefix), "", true)); set => firewall = value; }
        public Func<string, bool> UrlTaken { get; set; } = _ => false;
        // Openness firewall AllowList (read only): the entry for one application name, null when absent.
        public Func<string, AllowListEntry?>? AllowListEntry { get; set; }
        // Every Entry and Entry (N) registration under one application key (OpennessAllowList.ApplicationKeys), read only.
        internal Func<string, IEnumerable<AllowListEntry>>? RegisteredEntries { get; set; }
        // UTC modification time and SHA-256 of a file, as the Openness firewall computes them.
        public Func<string, KeyValuePair<DateTime, byte[]>>? FileIdentity { get; set; }
        public Func<string[], EnvironmentFinding>? ProxyConnection { get; set; }
    }

    public sealed class WorkbenchEnvironmentChecks
    {
        private readonly EnvironmentCheckContext context;
        private readonly EnvironmentProbeSources sources;
        public WorkbenchEnvironmentChecks(EnvironmentCheckContext context, EnvironmentProbeSources sources)
        { this.context = context; this.sources = sources; }

        public static IReadOnlyList<string> Ids => new[] { "installations", "membership", "openness-readiness", "tia-process-user", "framework", "runtime" }
            .Concat(TiaVersionCatalog.All.Select(v => "engine-" + v.Key))
            .Concat(new[] { "data", "port", "url", "firewall", "proxy-remote", "confirmation", "openness-allowlist" }).ToArray();

        public IReadOnlyList<EnvironmentFinding> Run()
        {
            DoctorReport? doctor = null;
            string doctorError = "";
            try { doctor = sources.Doctor(); }
            catch (Exception ex) { doctorError = ex.Message; }
            return Ids.Select(id => Inspect(id, doctor, doctorError)).ToArray();
        }

        private EnvironmentFinding Inspect(string id, DoctorReport? doctor, string doctorError)
        {
            EnvironmentFinding Finding(EnvironmentFindingStatus status, string result, string? evidence = "")
                => new EnvironmentFinding(id, status, result, evidence);
            EnvironmentFinding Known(bool pass, string? evidence = "")
                => Finding(pass ? EnvironmentFindingStatus.Pass : EnvironmentFindingStatus.Fail, pass ? "Pass" : "Fail", evidence);
            try
            {
                if (id == "confirmation") return Finding(EnvironmentFindingStatus.Guidance, "Guidance");
                if (id == "proxy-remote") return sources.ProxyConnection?.Invoke(context.RemoteEndpoints)
                    ?? Finding(EnvironmentFindingStatus.Unknown, "Unknown");
                if (id == "openness-allowlist") return AllowList(doctor, doctorError, Finding);
                if (id == "tia-process-user") return PortalUser(Finding);
                if (id == "openness-readiness")
                {
                    if (doctor == null) return Finding(EnvironmentFindingStatus.Unknown, "Unknown", doctorError);
                    if (string.IsNullOrEmpty(context.BundleRoot)) return Finding(EnvironmentFindingStatus.Unknown, "Unknown");
                    var host = EnvironmentBundleFiles.SelectHost(context.BundleRoot, context.ReleaseKey, sources.FileExists);
                    if (host == null) return Finding(EnvironmentFindingStatus.Unknown, "Unknown", "No bundled host is present for the selected release.");
                    var problems = doctor.Checks.Where(check => check.Id is "TIA-INSTALL" or "TIA-LAYOUT" or "TIA-GROUP")
                        .Where(check => check.Status == CheckStatus.Fail)
                        .Select(check => check.Title + ": " + check.Detail + (string.IsNullOrWhiteSpace(check.Remedy) ? "" : "\n" + check.Remedy))
                        .ToArray();
                    return problems.Length == 0
                        ? Finding(EnvironmentFindingStatus.Pass, "Pass", "Engine files are available and the environment doctor found no startup blocker.")
                        : Finding(EnvironmentFindingStatus.Fail, "NotReady", "The MCP engine can start, but TIA Openness is not ready.\n"
                            + string.Join("\n", problems) + "\nHost: " + host);
                }
                if (id == "installations" || id == "framework" || id == "membership")
                {
                    if (doctor == null) return Finding(EnvironmentFindingStatus.Unknown, "Unknown", doctorError);
                    if (id == "installations")
                    {
                        var installations = Known(doctor.Installations.Count > 0, string
                                .Join(", ", doctor.Installations.Select(i => "V" + i.Version + " — " + i.EngineeringDllPath)));
                        installations.ReleaseStates = doctor.Installations.Select(i => TiaVersionCatalog.FromApiVersion(i.Version ?? string.Empty).Key)
                            .Distinct().ToDictionary(key => key, _ => "installed");
                        return installations;
                    }
                    var check = doctor.Checks.Single(c => c.Id == (id == "framework" ? "ENV-NETFX" : "TIA-GROUP"));
                    if (check.Status == CheckStatus.Warn) return Finding(EnvironmentFindingStatus.Unknown, "Unknown", check.Detail);
                    if (id == "framework" || check.Status == CheckStatus.Pass) return Known(check.Status == CheckStatus.Pass, check.Detail);
                    var listed = sources.ListedGroupMember();
                    return listed == true ? Finding(EnvironmentFindingStatus.Fail, "NewLogon", check.Detail)
                        : listed == false ? Known(false, check.Detail) : Finding(EnvironmentFindingStatus.Unknown, "Unknown", check.Detail);
                }
                if (id == "data") return !sources.Writable(context.DataRoot ?? string.Empty) ? Known(false, context.DataRoot)
                    : context.ProtectedFolder != null
                    ? Finding(EnvironmentFindingStatus.Guidance, "ProtectedFolder", context.ProtectedFolder + "\n" + context.OutputRoot + "\n"
                        + context.DataRoot)
                    : Finding(EnvironmentFindingStatus.Pass, context.UserFallback ? "Fallback" : "Pass", context.DataRoot + "\n" + context.ConfigDirectory
                            + "\n" + context.LogsDirectory);
                if (id == "runtime" || id.StartsWith("engine-", StringComparison.Ordinal))
                {
                    if (string.IsNullOrEmpty(context.BundleRoot)) return Finding(EnvironmentFindingStatus.Unknown, "Unknown");
                    if (id != "runtime")
                    {
                        var required = EnvironmentBundleFiles.Required(context.BundleRoot, id.Substring(7)).ToArray();
                        var missing = required.Where(p => !sources.FileExists(p)).ToArray();
                        return Known(missing.Length == 0, string.Join("\n", missing.Length == 0 ? required : missing));
                    }
                    var runtime = Path.Combine(context.BundleRoot, "runtime", "dotnet");
                    bool ContainsRuntime(string directory, string assembly) => sources.Directories(directory)
                        .Any(d => Version.TryParse(Path.GetFileName(d), out var version) && version.Major == 10 && sources
                                .FileExists(Path.Combine(d, assembly)));
                    bool ok = sources.FileExists(Path.Combine(runtime, "dotnet.exe"))
                        && ContainsRuntime(Path.Combine(runtime, "host", "fxr"), "hostfxr.dll")
                        && ContainsRuntime(Path.Combine(runtime, "shared", "Microsoft.NETCore.App"), "System.Private.CoreLib.dll")
                        && ContainsRuntime(Path.Combine(runtime, "shared", "Microsoft.AspNetCore.App"), "Microsoft.AspNetCore.dll")
                        && ContainsRuntime(Path.Combine(runtime, "shared", "Microsoft.WindowsDesktop.App"), "PresentationFramework.dll");
                    return Known(ok, runtime);
                }
                if (!string.IsNullOrEmpty(context.HttpEndpointError)) return Finding(EnvironmentFindingStatus.Unknown, "Unknown", context.HttpEndpointError);
                if (string.IsNullOrEmpty(context.HttpPrefix)) return Finding(EnvironmentFindingStatus.Unknown, "NoEndpoint");
                var prefix = new Uri(context.HttpPrefix);
                if (id == "port")
                {
                    var owners = sources.PortOwners(prefix.Port);
                    if (prefix.IsLoopback && System.Net.IPAddress.TryParse(prefix.Host.Trim('[', ']'), out var loopback))
                    {
                        // Windows gives a connection to the listener of the exact address, so a wildcard listener beside it does not matter.
                        var local = owners.Where(owner => owner.ListensAt(loopback)).ToArray();
                        owners = local.Length > 0 ? local : owners.Where(owner => owner.Covers(loopback)).ToArray();
                    }
                    string evidence = context.HttpPrefix + "\n" + context.HttpConfigurationPath;
                    if (owners.Length == 0) return Known(true, evidence);
                    evidence += "\n" + string.Join("\n", owners);
                    bool ownService = owners.All(owner => IsBundleExecutable(owner.ExecutablePath));
                    return ownService ? Finding(EnvironmentFindingStatus.Pass, "OwnService", evidence)
                        : Finding(EnvironmentFindingStatus.Fail, "PortUsed", evidence);
                }
                // Only this computer reaches a loopback address: Kestrel needs no URL reservation there and the firewall does not filter it.
                if (prefix.IsLoopback) return Finding(EnvironmentFindingStatus.Info, "Loopback", context.HttpPrefix + "\n" + context.HttpConfigurationPath);
                string about = context.HttpPrefix + "\n" + context.HttpConfigurationPath;
                bool? present;
                if (id == "firewall")
                {
                    string? program = string.IsNullOrEmpty(context.BundleRoot) ? null
                        : EnvironmentBundleFiles.SelectHost(context.BundleRoot, context.ReleaseKey, sources.FileExists);
                    var (allowed, blocked, known) = sources.Firewall(context.HttpPrefix ?? string.Empty, program);
                    if (blocked is { Length: > 0 }) return known ? Finding(EnvironmentFindingStatus.Fail, "Blocked", about + "\n" + blocked)
                        : Finding(EnvironmentFindingStatus.Unknown, "MaybeBlocked", about + "\n" + blocked);
                    present = blocked == null ? null : allowed;
                }
                else if ((present = sources.UrlReserved(context.HttpPrefix ?? string.Empty)) == false && sources.UrlTaken(context.HttpPrefix ?? string.Empty))
                    return Finding(EnvironmentFindingStatus.Fail, "Taken", about);
                return present.HasValue ? Known(present.Value, context.HttpPrefix + "\n" + context.HttpConfigurationPath)
                    : Finding(EnvironmentFindingStatus.Unknown, "Unknown", context.HttpPrefix + "\n" + context.HttpConfigurationPath);
            }
            catch (Exception ex) { return Finding(EnvironmentFindingStatus.Unknown, "Unknown", ex.Message); }
        }

        private bool IsBundleExecutable(string? executablePath)
        {
            if (string.IsNullOrEmpty(context.BundleRoot) || string.IsNullOrEmpty(executablePath)) return false;
            static bool Under(string root, string path)
                => PathContainment.IsWithin(path, root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    allowRoot: false, StringComparison.OrdinalIgnoreCase);

            try
            {
                string root = Path.GetFullPath(context.BundleRoot);
                string path = Path.GetFullPath(executablePath);
                if (Under(root, path)) return true;
                var resolve = sources.ResolveFinalPath;
                if (resolve == null) return false;
                string? finalRoot = resolve(root);
                return finalRoot is { Length: > 0 } && resolve(path) is { } finalPath && Under(finalRoot, finalPath);
            }
            catch (Exception) /* swallow(probe-optional): an unreadable path or unresolved alias is not the workbench's own service. */
            { return false; }
        }

        // Openness attaches only to a TIA Portal that runs as the current user in the current Windows session.
        // A readable difference wins over an unreadable owner because it already tells the user what to change.
        private EnvironmentFinding PortalUser(Func<EnvironmentFindingStatus, string, string?, EnvironmentFinding> finding)
        {
            var owners = sources.PortalOwners();
            if (owners.Processes.Count == 0) return finding(EnvironmentFindingStatus.Info, "NotRunning", "");
            string evidence = string.Join("\n", owners.Processes.Select(owners.Describe));
            if (owners.Processes.Any(process => owners.OtherUser(process) || owners.OtherSession(process)))
                return finding(EnvironmentFindingStatus.Guidance, "OtherUser", evidence);
            if (owners.Processes.Any(owners.LikelyElevated)) return finding(EnvironmentFindingStatus.Unknown, "LikelyElevated", evidence);
            if (owners.Processes.Any(process => process.OwnerSid == null || !process.SessionId.HasValue))
                return finding(EnvironmentFindingStatus.Unknown, "Unknown", evidence);
            return finding(EnvironmentFindingStatus.Pass, "Pass", evidence);
        }

        // Openness checks the current path, date and hash of the worker used by each installed release. Never writes the registry.
        private EnvironmentFinding AllowList(DoctorReport? doctor, string doctorError,
            Func<EnvironmentFindingStatus, string, string?, EnvironmentFinding> finding)
        {
            if (doctor == null) return finding(EnvironmentFindingStatus.Unknown, "Unknown",
                string.IsNullOrEmpty(doctorError) ? "No environment doctor report is available." : doctorError);
            var installed = new HashSet<string>(doctor.Installations.Select(i => TiaVersionCatalog.FromApiVersion(i.Version ?? string.Empty).Key));
            var skipped = TiaVersionCatalog.Runnable.Where(v => !installed.Contains(v.Key)).Select(v => v.Label(false)).ToArray();
            string skippedLine = skipped.Length == 0 ? "" : "\nNot checked (not installed): " + string.Join(", ", skipped);
            EnvironmentFinding Unknown(string reason) => finding(EnvironmentFindingStatus.Unknown, "Unknown", reason + skippedLine);
            if (installed.Count == 0) return Unknown("The environment doctor found no TIA Portal installations.");
            if (string.IsNullOrEmpty(context.BundleRoot)) return Unknown("The bundle root is unavailable.");
            if (sources.AllowListEntry == null || sources.FileIdentity == null)
                return Unknown("The Openness AllowList cannot be read on this platform.");
            var workers = TiaVersionCatalog.Runnable.Where(v => installed.Contains(v.Key))
                .Select(v => new KeyValuePair<string, string>(v.Key,
                    Path.GetFullPath(TiaMcp.Core.Protocol.Locations.BundleLayout.WorkerPath(context.BundleRoot, v.Key))))
                .Where(worker => sources.FileExists(worker.Value)).ToArray();
            var states = new Dictionary<string, string>();
            if (workers.Length == 0) return Unknown("No bundled worker executable is present for the installed releases.");
            var lines = new List<string>();
            var missing = new List<KeyValuePair<string, AllowListEntry>>();
            foreach (var (release, worker) in workers.Select(pair => (pair.Key, pair.Value)))
            {
                var identity = sources.FileIdentity(worker);
                var expected = OpennessAllowList.Expected(worker, identity.Key, identity.Value);
                string name = Path.GetFileName(worker);
                string state = WorkerAllowListState(name, expected, sources.AllowListEntry(name), out string line);
                lines.Add(name + ": " + line);
                states[release] = state;
                if (state != "match") missing.Add(new KeyValuePair<string, AllowListEntry>(name, expected));
            }
            string evidence = string.Join("\n", lines) + skippedLine;
            var result = missing.Count == 0 ? finding(EnvironmentFindingStatus.Pass, "Pass", evidence)
                : finding(EnvironmentFindingStatus.Fail, "Fail", evidence + "\n" + OpennessAllowList.AdministratorSteps(missing));
            result.ReleaseStates = states;
            return result;
        }

        // The evidence names the roots that were read and the root of the entry that decided a difference.
        private string WorkerAllowListState(string name, AllowListEntry expected, AllowListEntry? unversioned, out string evidence)
        {
            string state = OpennessAllowList.Compare(expected, unversioned), root = "AllowList";
            var roots = new[] { root };
            if (state != "match" && sources.RegisteredEntries != null)
            {
                var keys = OpennessAllowList.ApplicationKeys(name).ToArray();
                roots = keys.Select(OpennessAllowList.RootName).ToArray();
                foreach (string key in keys)
                    foreach (var entry in sources.RegisteredEntries(key))
                    {
                        string candidate = OpennessAllowList.Compare(expected, entry);
                        if (candidate == "match") { evidence = "allowed"; return candidate; }
                        if (state == "missing") { state = candidate; root = OpennessAllowList.RootName(key); }
                    }
            }
            evidence = state == "match" ? "allowed" : state == "missing" ? "no " + string.Join(" or ", roots) + " entry"
                : root + " entry differs (" + state + ")";
            return state;
        }
    }
}
