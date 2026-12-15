using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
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

        /// <summary>True when the Workbench's rule lets computers of the local subnet in now; null when the rules cannot be read.</summary>
        public static bool? IsAllowed(string name, string address, int port)
            => Read<bool?>((rules, active) => IsAllowed(rules, active, name, address, port), null);

        internal static bool IsAllowed(object rules, int activeProfiles, string name, string address, int port)
        {
            bool allowed = false;
            foreach (object rule in (IEnumerable)rules)
            {
                try
                {
                    if (!allowed && IsSameRule(Text(rule, "Name"), Text(rule, "LocalAddresses"), name, LegacyDisplayName(port), address))
                        allowed = Matches(Convert.ToBoolean(Get(rule, "Enabled")), Number(rule, "Direction"), Number(rule, "Action"),
                            Number(rule, "Protocol"), Text(rule, "LocalPorts"), Text(rule, "LocalAddresses"),
                            port.ToString(System.Globalization.CultureInfo.InvariantCulture), address)
                            // The rule can have been narrowed since the Workbench made it.
                            && (Number(rule, "Profiles") & activeProfiles) == activeProfiles
                            && Text(rule, "ApplicationName").Length == 0 && Text(rule, "ServiceName").Length == 0
                            && RemoteSubnet(Text(rule, "RemoteAddresses"));
                }
                finally { Release(rule); }
            }
            return allowed;
        }

        /// <summary>
        /// The name of an enabled block rule that stops this service although the Workbench's own rule allows it: Windows prefers block rules.
        /// Empty when there is none, null when the rules cannot be read.
        /// </summary>
        public static string? BlockedBy(string address, int port, string? program)
            => Read<string?>((rules, active) => BlockedBy(rules, active, address, port, program), null);

        internal static string BlockedBy(object rules, int activeProfiles, string address, int port, string? program)
        {
            string found = "";
            foreach (object rule in (IEnumerable)rules)
            {
                try
                {
                    if (found.Length > 0 || !Convert.ToBoolean(Get(rule, "Enabled")) || Number(rule, "Action") != 0 || Number(rule, "Direction") != 1
                        || (Number(rule, "Profiles") & activeProfiles) == 0 || Text(rule, "ServiceName").Length > 0) continue;
                    int protocol = Number(rule, "Protocol");
                    string application = System.Environment.ExpandEnvironmentVariables(Text(rule, "ApplicationName"));
                    if (protocol is 6 or 256 && (application.Length == 0 || string.Equals(application, program, StringComparison.OrdinalIgnoreCase))
                        && (protocol == 256 || CoversPort(Text(rule, "LocalPorts"), port)) && Covers(Text(rule, "LocalAddresses"), address)
                        && (RemoteSubnet(Text(rule, "RemoteAddresses")) || Covers(Text(rule, "RemoteAddresses"), address)))
                        found = Text(rule, "Name") is { Length: > 0 } name ? name : "?";
                }
                finally { Release(rule); }
            }
            return found;
        }

        private static T Read<T>(Func<object, int, T> read, T unreadable)
        {
            object? policy = null, rules = null;
            try
            {
                policy = Create("HNetCfg.FwPolicy2");
                rules = Get(policy, "Rules");
                return rules == null ? unreadable : read(rules, Number(policy, "CurrentProfileTypes"));
            }
            catch (Exception) /* swallow(env-probe): a firewall COM/API failure leaves rule status unknown to diagnostics */ { return unreadable; }
            finally { Release(rules); Release(policy); }
        }

        private static string Text(object rule, string property) => Convert.ToString(Get(rule, property)) ?? "";
        private static int Number(object rule, string property)
            => Convert.ToInt32(Get(rule, property), System.Globalization.CultureInfo.InvariantCulture);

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
