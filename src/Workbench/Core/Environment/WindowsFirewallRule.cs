using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace TiaOpenness.Core.Environment
{
    /// <summary>Read and configure the Workbench's one TCP rule through the Windows Firewall COM API.</summary>
    public static class WindowsFirewallRule
    {
        public static bool Matches(bool enabled, int direction, int action, int protocol, string localPorts, string localAddresses,
            string expectedPort, string expectedAddress)
        {
            return enabled && direction == 1 && action == 1 && protocol == 6 &&
                Entries(localPorts).Contains(expectedPort, StringComparer.OrdinalIgnoreCase) && ContainsAddress(localAddresses, expectedAddress);
        }

        /// <summary>
        /// The COM API exposes a rule's display name as Name. Earlier releases created the rule with New-NetFirewallRule, whose rule id
        /// (TIA-MCP-address-port) is not visible here and whose display name is "TIA MCP TCP port", so that rule is matched by its
        /// display name and local address instead.
        /// </summary>
        public static bool IsSameRule(string ruleName, string localAddresses, string name, string legacyDisplayName, string address)
        {
            return string.Equals(ruleName, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ruleName, legacyDisplayName, StringComparison.OrdinalIgnoreCase) && ContainsAddress(localAddresses, address);
        }

        public static string LegacyDisplayName(int port) => "TIA MCP TCP " + port.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// Whether the Workbench's rule lets computers of the local subnet in, and the name of an enabled block rule that stops the service all
        /// the same, because Windows prefers block rules. Both come from one pass over the rules and count only for the network of the address.
        /// Null values: the rules cannot be read. Windows does not list every network, for example not that of a virtual network card; every
        /// active profile counts then, and NetworkKnown says that a block rule may be meant for another network.
        /// </summary>
        public static (bool? Allowed, string? BlockedBy, bool NetworkKnown) Read(string name, string address, int port, string? program)
        {
            object? policy = null, rules = null;
            try
            {
                policy = Create("HNetCfg.FwPolicy2");
                rules = Get(policy, "Rules");
                if (rules == null) return (null, null, false);
                int? profile = NetworkProfile(address);
                var (allowed, blocked) = Read(rules, profile ?? Number(policy, "CurrentProfileTypes"), name, address, port, program);
                return (allowed, blocked, profile != null);
            }
            catch (Exception) /* swallow(env-probe): a firewall COM/API failure leaves rule status unknown to diagnostics */ { return (null, null, false); }
            finally { Release(rules); Release(policy); }
        }

        internal static (bool Allowed, string BlockedBy) Read(object rules, int profiles, string name, string address, int port, string? program)
        {
            bool allowed = false;
            string blocked = "";
            foreach (object rule in (IEnumerable)rules)
            {
                try
                {
                    allowed = allowed || Allows(rule, profiles, name, address, port);
                    if (blocked.Length == 0 && Blocks(rule, profiles, address, port, program))
                        blocked = Text(rule, "Name") is { Length: > 0 } found ? found : "?";
                }
                finally { Release(rule); }
            }
            return (allowed, blocked);
        }

        private static bool Allows(object rule, int profiles, string name, string address, int port)
            => IsSameRule(Text(rule, "Name"), Text(rule, "LocalAddresses"), name, LegacyDisplayName(port), address)
                && Matches(Convert.ToBoolean(Get(rule, "Enabled")), Number(rule, "Direction"), Number(rule, "Action"), Number(rule, "Protocol"),
                    Text(rule, "LocalPorts"), Text(rule, "LocalAddresses"), port.ToString(System.Globalization.CultureInfo.InvariantCulture), address)
                // The rule can have been narrowed since the Workbench made it.
                && (Number(rule, "Profiles") & profiles) == profiles && Text(rule, "ApplicationName").Length == 0
                && Text(rule, "ServiceName").Length == 0 && Text(rule, "LocalAppPackageId").Length == 0 && ForCurrentUser(rule)
                && RemoteSubnet(Text(rule, "RemoteAddresses"));

        private static bool Blocks(object rule, int profiles, string address, int port, string? program)
        {
            if (!Convert.ToBoolean(Get(rule, "Enabled")) || Number(rule, "Action") != 0 || Number(rule, "Direction") != 1
                || (Number(rule, "Profiles") & profiles) == 0 || Text(rule, "ServiceName").Length > 0
                || Text(rule, "LocalAppPackageId").Length > 0 || !ForCurrentUser(rule)) return false;
            int protocol = Number(rule, "Protocol");
            string application = System.Environment.ExpandEnvironmentVariables(Text(rule, "ApplicationName"));
            return protocol is 6 or 256 && (application.Length == 0 || string.Equals(application, program, StringComparison.OrdinalIgnoreCase))
                && (protocol == 256 || CoversPort(Text(rule, "LocalPorts"), port)) && Covers(Text(rule, "LocalAddresses"), address)
                && (RemoteSubnet(Text(rule, "RemoteAddresses")) || Covers(Text(rule, "RemoteAddresses"), address));
        }

        // The firewall profile of the network this address is in; null when Windows does not say, and then every active profile counts.
        private static int? NetworkProfile(string address)
        {
            object? manager = null, connections = null;
            try
            {
                string? adapter = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(nic =>
                    nic.GetIPProperties().UnicastAddresses.Any(entry => entry.Address.ToString() == address))?.Id;
                if (!Guid.TryParse(adapter, out var id) || Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")) is not { } type) return null;
                manager = Activator.CreateInstance(type);
                connections = manager == null ? null : Invoke(manager, "GetNetworkConnections");
                return connections == null ? null : NetworkProfile(connections, id);
            }
            catch (Exception) /* swallow(env-probe): without the network list every active profile counts */ { return null; }
            finally { Release(connections); Release(manager); }
        }

        private static int? NetworkProfile(object connections, Guid adapter)
        {
            int? profile = null;
            foreach (object connection in (IEnumerable)connections)
            {
                object? network = null;
                try
                {
                    if (profile != null || ((INetworkConnection)connection).GetAdapterId() != adapter) continue;
                    network = Invoke(connection, "GetNetwork");
                    if (network != null) profile = ProfileOf(Number(network, "GetCategory", BindingFlags.InvokeMethod));
                }
                finally { Release(network); Release(connection); }
            }
            return profile;
        }

        // The network list says public 0, private 1, domain 2; the firewall domain 1, private 2, public 4.
        internal static int? ProfileOf(int category) => category switch { 0 => 4, 1 => 2, 2 => 1, _ => null };

        // The adapter id is a GUID, which late binding cannot return. The methods before it only keep their places in the table.
        [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INetworkConnection
        {
            [return: MarshalAs(UnmanagedType.IDispatch)] public object GetNetwork();
            public bool IsConnectedToInternet { [return: MarshalAs(UnmanagedType.VariantBool)] get; }
            public bool IsConnected { [return: MarshalAs(UnmanagedType.VariantBool)] get; }
            public int GetConnectivity();
            public Guid GetConnectionId();
            public Guid GetAdapterId();
        }

        private static string Text(object rule, string property) => Convert.ToString(Get(rule, property)) ?? "";
        private static int Number(object rule, string property, BindingFlags operation = BindingFlags.GetProperty)
            => Convert.ToInt32(InvokeMember(rule, property, operation, null), System.Globalization.CultureInfo.InvariantCulture);

        // Security programs limit rules to the programs of one account, for example of a sandbox user. The service runs as the current user.
        private static bool ForCurrentUser(object rule)
        {
            string users = Text(rule, "LocalUserAuthorizedList");
            if (users.Length == 0) return true;
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return new RawSecurityDescriptor(users).DiscretionaryAcl?.OfType<CommonAce>().Any(ace => ace.AceQualifier == AceQualifier.AccessAllowed
                && (ace.SecurityIdentifier.Equals((object?)identity.User) || principal.IsInRole(ace.SecurityIdentifier))) == true;
        }

        private static bool Any(string list) => list.Length == 0 || Entries(list).Contains("*");
        private static bool RemoteSubnet(string remote) => Any(remote) || Entries(remote).Contains("LocalSubnet", StringComparer.OrdinalIgnoreCase);

        private static bool CoversPort(string ports, int port) => Any(ports) || Entries(ports).Any(entry =>
        {
            var bounds = entry.Split('-');
            return int.TryParse(bounds[0], out int low) && int.TryParse(bounds[bounds.Length - 1], out int high) && low <= port && port <= high;
        });

        // One address, a range, or a network with a prefix length or a mask. IPv6 entries never cover the IPv4 address of the service.
        private static bool Covers(string addresses, string address)
        {
            uint? wanted = Value(address);
            return Any(addresses) || wanted is { } ip && Entries(addresses).Any(entry =>
            {
                int slash = entry.IndexOf('/');
                if (slash < 0)
                {
                    var bounds = entry.Split('-');
                    return Value(bounds[0]) is { } low && Value(bounds[bounds.Length - 1]) is { } high && low <= ip && ip <= high;
                }
                string size = entry.Substring(slash + 1);
                uint? mask = int.TryParse(size, out int bits) ? bits is < 0 or > 32 ? null : bits == 0 ? 0u : uint.MaxValue << (32 - bits) : Value(size);
                return mask is { } kept && Value(entry.Substring(0, slash)) is { } network && (network & kept) == (ip & kept);
            });
        }
        private static uint? Value(string address) => IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork
            && ip.GetAddressBytes() is var bytes ? (uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3] : null;

        public static void Configure(string name, string displayName, string address, int port)
        {
            // Another elevated helper must finish renaming and replacing its rule before we sweep the shared COM collection.
            using var update = new Mutex(false, @"Global\TiaOpenness.Workbench.FirewallRule.Configure");
            try
            {
                if (!update.WaitOne(TimeSpan.FromSeconds(30)))
                    throw new TimeoutException("Another Workbench firewall configuration is still in progress.");
            }
            catch (AbandonedMutexException) /* swallow(cleanup): ownership transferred to this helper; the sweep recovers interrupted replacements */ { }
            object? policy = null, rules = null;
            try
            {
                policy = Create("HNetCfg.FwPolicy2");
                rules = Get(policy, "Rules");
                Configure(rules!, name, displayName, address, port, () => Create("HNetCfg.FWRule"));
            }
            finally
            {
                try { Release(rules); Release(policy); }
                finally { update.ReleaseMutex(); }
            }
        }

        internal static void Configure(object rules, string name, string displayName, string address, int port, Func<object> createRule)
        {
            object? existing = null, fresh = null;
            try
            {
                RemoveTemporaryRules(rules, name);
                existing = Find(rules, name, LegacyDisplayName(port), address);
                // Windows rejects empty application and service names. Only an unscoped rule can be updated in place.
                if (existing == null || !string.IsNullOrEmpty((string?)Get(existing, "ApplicationName")) ||
                    !string.IsNullOrEmpty((string?)Get(existing, "ServiceName")))
                    fresh = createRule();

                var rule = fresh ?? existing!;
                foreach (var (property, value) in Settings(name, displayName, address, port))
                    Set(rule, property, value);
                if (fresh == null) return;
                if (existing == null) Invoke(rules, "Add", fresh);
                else ReplaceScopedRule(rules, existing, fresh, name);
            }
            finally { Release(fresh); Release(existing); }
        }

        private static void ReplaceScopedRule(object rules, object existing, object fresh, string name)
        {
            // Remove acts on every rule with the given name. Isolate this object before adding its replacement.
            var originalName = (string)Get(existing, "Name")!;
            string temporaryName = name + "-" + Guid.NewGuid().ToString("N");
            Set(existing, "Name", temporaryName);
            try { Invoke(rules, "Add", fresh); }
            catch (Exception addError)
            {
                try { Set(existing, "Name", originalName); }
                catch (Exception renameError) { throw new AggregateException(addError, renameError); }
                throw;
            }
            Invoke(rules, "Remove", temporaryName);
        }

        private static void RemoveTemporaryRules(object rules, string name)
        {
            string prefix = name + "-";
            var temporaryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object candidate in (IEnumerable)rules)
            {
                try
                {
                    if (Get(candidate, "Name") is string ruleName && ruleName.Length == prefix.Length + 32 &&
                        ruleName.StartsWith(prefix, StringComparison.Ordinal) && ruleName.Skip(prefix.Length).All(Uri.IsHexDigit))
                        temporaryNames.Add(ruleName);
                }
                finally { Release(candidate); }
            }
            // Remove by name only after the COM collection has finished enumerating.
            foreach (string temporaryName in temporaryNames) Invoke(rules, "Remove", temporaryName);
        }

        internal static IReadOnlyList<(string Property, object Value)> Settings(string name, string displayName, string address, int port)
            => new (string, object)[]
            {
                ("Name", name),
                ("Description", displayName),
                ("Protocol", 6), // NET_FW_IP_PROTOCOL_TCP
                ("LocalPorts", port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("LocalAddresses", address),
                ("RemoteAddresses", "LocalSubnet"),
                ("Direction", 1), // NET_FW_RULE_DIR_IN
                ("Profiles", 0x7FFFFFFF), // NET_FW_PROFILE2_ALL
                ("Action", 1), // NET_FW_ACTION_ALLOW
                ("Enabled", true),
            };

        private static object Create(string progId)
        {
            var type = Type.GetTypeFromProgID(progId, true)!;
            return Activator.CreateInstance(type) ?? throw new InvalidOperationException("Windows Firewall COM API could not create " + progId);
        }

        private static object? Find(object rules, string name, string legacyDisplayName, string address)
        {
            foreach (object candidate in (IEnumerable)rules)
            {
                bool matches;
                try
                {
                    matches = IsSameRule(Convert.ToString(Get(candidate, "Name")) ?? "", Convert.ToString(Get(candidate, "LocalAddresses")) ?? "",
                        name, legacyDisplayName, address);
                }
                catch { Release(candidate); throw; }
                if (matches) return candidate;
                Release(candidate);
            }
            return null;
        }

        private static object? Get(object target, string property) => InvokeMember(target, property, BindingFlags.GetProperty, null);

        private static void Set(object target, string property, object value) => InvokeMember(target, property, BindingFlags.SetProperty, new[] { value });

        private static object? Invoke(object target, string method, params object[] values) => InvokeMember(target, method, BindingFlags.InvokeMethod, values);

        private static object? InvokeMember(object target, string member, BindingFlags operation, object[]? values)
        {
            try { return target.GetType().InvokeMember(member, operation | BindingFlags.Public | BindingFlags.Instance, null, target, values); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        private static IEnumerable<string> Entries(string list) =>
            list.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(item => item.Trim());

        private static bool ContainsAddress(string list, string address) =>
            Entries(list).Select(NormalizeIPv4Host).Contains(NormalizeIPv4Host(address), StringComparer.OrdinalIgnoreCase);

        private static string NormalizeIPv4Host(string address)
        {
            int separator = address.IndexOfAny(new[] { '/', '-' });
            if (separator < 0) return address;
            string host = address.Substring(0, separator);
            string suffix = address.Substring(separator + 1);
            bool singleHost = address[separator] == '-' ? suffix == host : suffix == "32" || suffix == "255.255.255.255";
            if (!singleHost) return address;
            return IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork ? host : address;
        }

        private static void Release(object? value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
        }
    }
}
