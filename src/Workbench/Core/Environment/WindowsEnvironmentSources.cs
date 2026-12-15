using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using TiaMcp.Shared;

namespace TiaOpenness.Core.Environment
{
    public static class WindowsEnvironmentSources
    {
        public static EnvironmentProbeSources Create() => new EnvironmentProbeSources
        {
            Doctor = OpennessDoctor.Run,
            ListedGroupMember = ListedGroupMember,
            FileExists = File.Exists,
            Directories = directory => Directory.Exists(directory) ? Directory.GetDirectories(directory) : Array.Empty<string>(),
            Writable = Writable,
            PortOwners = PortOwners,
            PortalOwners = PortalOwners,
            ResolveFinalPath = ResolveFinalPath,
            UrlReserved = UrlReserved,
            FirewallAllowed = FirewallAllowed,
            FirewallBlocked = (prefix, program) => WindowsFirewallRule.BlockedBy(new Uri(prefix).Host, new Uri(prefix).Port, program),
            UrlTaken = UrlTaken,
            AllowListEntry = name => ReadAllowListEntry(OpennessAllowList.RegistryKey + "\\" + name + @"\Entry"),
            RegisteredEntries = key => OpennessAllowList.ReadEntries(key, ReadSubKeyNames, ReadAllowListEntry),
            FileIdentity = ReadFileIdentity,
        };

        // Read only, 64-bit registry view (TIA Portal is a 64-bit application). A missing key is null; access errors propagate.
        private static string[] ReadSubKeyNames(string path)
        {
            using (var root = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
            using (var key = root.OpenSubKey(path, false))
                return key?.GetSubKeyNames() ?? Array.Empty<string>();
        }

        private static AllowListEntry? ReadAllowListEntry(string path)
        {
            using (var root = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
            using (var entry = root.OpenSubKey(path, false))
            {
                if (entry == null) return null;
                return new AllowListEntry { Path = entry.GetValue("Path") as string, DateModified = entry.GetValue("DateModified") as string,
                    FileHash = entry.GetValue("FileHash") as string };
            }
        }

        private static System.Collections.Generic.KeyValuePair<DateTime, byte[]> ReadFileIdentity(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return new System.Collections.Generic.KeyValuePair<DateTime, byte[]>(File.GetLastWriteTimeUtc(path), sha.ComputeHash(stream));
        }

        public static bool Writable(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                using (var stream = new FileStream(Path.Combine(directory, ".doctor-" + Guid.NewGuid().ToString("N")),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) stream.WriteByte(0);
                return true;
            }
            catch (UnauthorizedAccessException) /* swallow(env-probe): access denial is the failed writable-directory check */ { return false; }
            catch (IOException) /* swallow(env-probe): a failed write probe is reported as an unavailable data directory */ { return false; }
        }

        private static bool? ListedGroupMember()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                IntPtr resume = IntPtr.Zero;
                while (true)
                {
                    IntPtr buffer = IntPtr.Zero;
                    int read, total;
                    int status = NetLocalGroupGetMembers(null, "Siemens TIA Openness", 0, out buffer, -1,
                        out read, out total, ref resume);
                    try
                    {
                        if (status == 1376 || status == 2220) return false;
                        if (status != 0 && status != 234) throw new Win32Exception(status);
                        for (int index = 0; index < read; index++)
                        {
                            var row = Marshal.PtrToStructure<LocalGroupMember0>(IntPtr.Add(buffer, index * IntPtr.Size));
                            if (row.Sid != IntPtr.Zero && new SecurityIdentifier(row.Sid).Equals((object?)identity.User)) return true;
                        }
                        if (status == 0) return false;
                    }
                    finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
                }
            }
        }

        private static PortOwner[] PortOwners(int port)
        {
            var owners = new System.Collections.Generic.List<PortOwner>();
            ReadTcpTable(2, port, owners);
            ReadTcpTable(23, port, owners);
            return owners.Distinct().ToArray();
        }

        private static void ReadTcpTable(int addressFamily, int requestedPort, System.Collections.Generic.List<PortOwner> owners)
        {
            int size = 0;
            int status = GetExtendedTcpTable(IntPtr.Zero, ref size, true, addressFamily, 3, 0);
            if (status != 122 && status != 0) throw new Win32Exception(status);
            if (size <= sizeof(uint)) return;
            IntPtr table = Marshal.AllocHGlobal(size);
            try
            {
                status = GetExtendedTcpTable(table, ref size, true, addressFamily, 3, 0);
                if (status != 0) throw new Win32Exception(status);
                int rows = Marshal.ReadInt32(table);
                int rowSize = addressFamily == 2 ? 24 : 56;
                for (int index = 0; index < rows; index++)
                {
                    IntPtr row = IntPtr.Add(table, sizeof(uint) + checked(index * rowSize));
                    uint rawPort = unchecked((uint)Marshal.ReadInt32(row, addressFamily == 2 ? 8 : 20));
                    int localPort = (int)(((rawPort & 0xff) << 8) | ((rawPort >> 8) & 0xff));
                    if (localPort != requestedPort) continue;
                    int pid = Marshal.ReadInt32(row, addressFamily == 2 ? 20 : 52);
                    IPAddress address;
                    if (addressFamily == 2) address = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row, 4)));
                    else
                    {
                        byte[] bytes = new byte[16];
                        Marshal.Copy(row, bytes, 0, bytes.Length);
                        long scope = unchecked((uint)Marshal.ReadInt32(row, 16));
                        address = new IPAddress(bytes, scope);
                    }
                    string? executablePath = ProcessImagePath(pid);
                    string processName = executablePath == null ? ProcessName(pid) : Path.GetFileNameWithoutExtension(executablePath);
                    owners.Add(new PortOwner(new IPEndPoint(address, localPort).ToString(), pid, processName, executablePath));
                }
            }
            finally { Marshal.FreeHGlobal(table); }
        }

        // Tells this Windows installation from another one, for a bundle that was copied. A hash: the registry value itself identifies the
        // computer to others.
        public static string ComputerId()
        {
            try
            {
                using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
                using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography", false);
                if (key?.GetValue("MachineGuid") is not string { Length: > 0 } id) return "";
                using var sha = System.Security.Cryptography.SHA256.Create();
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("setup " + id)), 0, 16).Replace("-", "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { /* swallow(env-probe): without it a setup that waits for a sign-in does not go on by itself */ return ""; }
        }

        // What the firmware says about itself. It only preselects an answer of the setup guide, so an unknown machine is not virtual.
        public static bool IsVirtualMachine()
        {
            const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
            try
            {
                string text = Microsoft.Win32.Registry.GetValue(bios, "SystemManufacturer", "") + " "
                    + Microsoft.Win32.Registry.GetValue(bios, "SystemProductName", "");
                return new[] { "VMware", "VirtualBox", "Virtual Machine", "QEMU", "KVM", "Xen", "Parallels" }
                    .Any(name => text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { /* swallow(env-probe): without the firmware names nothing is preselected */ return false; }
        }

        // Read only: the owner SID and session of each TIA Portal process beside the current user and session.
        internal static PortalOwnership PortalOwners()
        {
            using var identity = WindowsIdentity.GetCurrent();
            using var current = Process.GetCurrentProcess();
            var user = identity.User ?? throw new InvalidOperationException("The current Windows token has no user SID.");
            var processes = Process.GetProcessesByName(OpennessDoctor.PortalProcessName);
            try { return new PortalOwnership(user.Value, current.SessionId, processes.Select(PortalOwner).ToArray()); }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private static PortalProcessOwner PortalOwner(Process process)
        {
            int? session = null;
            try { session = process.SessionId; }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                /* swallow(probe-optional): an exited or inaccessible process keeps its PID with an unreadable session. */
            }
            var owner = ProcessOwner(process.Id, out bool denied);
            return new PortalProcessOwner(process.Id, owner?.Value, session, denied);
        }

        // Null when the process or its token cannot be opened; denied is set when Windows refused access, as it does for an
        // elevated TIA Portal or one of another user.
        private static SecurityIdentifier? ProcessOwner(int pid, out bool denied)
        {
            const uint queryLimitedInformation = 0x1000, tokenQuery = 0x0008;
            const int tokenUser = 1, accessDenied = 5;
            denied = false;
            using var process = OpenProcess(queryLimitedInformation, false, pid);
            if (process.IsInvalid) { denied = Marshal.GetLastWin32Error() == accessDenied; return null; }
            if (!OpenProcessToken(process, tokenQuery, out var token)) { denied = Marshal.GetLastWin32Error() == accessDenied; return null; }
            using (token)
            {
                GetTokenInformation(token, tokenUser, IntPtr.Zero, 0, out int size);
                if (size <= 0) return null;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    // TOKEN_USER starts with SID_AND_ATTRIBUTES, whose first field is the SID pointer.
                    return GetTokenInformation(token, tokenUser, buffer, size, out _) ? new SecurityIdentifier(Marshal.ReadIntPtr(buffer)) : null;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        private static string? ProcessImagePath(int pid)
        {
            const uint queryLimitedInformation = 0x1000;
            using var process = OpenProcess(queryLimitedInformation, false, pid);
            if (process.IsInvalid) return null;
            var image = new StringBuilder(32768);
            uint size = (uint)image.Capacity;
            return QueryFullProcessImageName(process, 0, image, ref size) ? image.ToString() : null;
        }

        private static string ProcessName(int pid)
        {
            try { using var process = Process.GetProcessById(pid); return process.ProcessName; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
            {
                /* swallow(probe-optional): retain the listener's PID even when its process name is unavailable. */
                return "";
            }
        }

        private static string? ResolveFinalPath(string path)
        {
            const uint backupSemantics = 0x02000000; // Allows a directory handle for the bundle root.
            if (path.Length > (Path.GetPathRoot(path)?.Length ?? 0)) path = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, backupSemantics, IntPtr.Zero);
            if (handle.IsInvalid) return null;
            var final = new StringBuilder(32768);
            uint count = GetFinalPathNameByHandle(handle, final, (uint)final.Capacity, 0);
            if (count == 0 || count >= final.Capacity) return null;
            string name = final.ToString();
            if (name.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + name.Substring(8);
            return name.StartsWith(@"\\?\", StringComparison.Ordinal) ? name.Substring(4) : name;
        }

        private static bool? UrlReserved(string prefix)
        {
            var acl = ReadUrlAcl(prefix);
            if (string.IsNullOrEmpty(acl)) return acl == null ? null : false;
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var principal = new WindowsPrincipal(identity);
                return UrlAclAllows(acl!, sid => sid.Equals((object?)identity.User) || principal.IsInRole(sid));
            }
        }

        // Somebody else holds the reservation: Windows then refuses a second one for the same address.
        private static bool UrlTaken(string prefix) => !string.IsNullOrEmpty(ReadUrlAcl(prefix)) && UrlReserved(prefix) == false;

        // The access list of the reservation; empty without one, null when it cannot be read.
        private static string? ReadUrlAcl(string prefix)
        {
            // Exact URL, no listener is opened and no reservation is modified.
            var result = LocalProcess.Run(Path.Combine(System.Environment.SystemDirectory, "netsh.exe"),
                new[] { "http", "show", "urlacl", "url=" + prefix }, System.Environment.SystemDirectory, null, 10).GetAwaiter().GetResult();
            if (!result.Success || !result.DataComplete) return null;
            var match = Regex.Match(result.Stdout, @"D:(?:\([^\r\n]*?\))+", RegexOptions.CultureInvariant);
            return match.Success ? match.Value : "";
        }

        internal static bool UrlAclAllows(string sddl, Func<SecurityIdentifier, bool> applies)
        {
            var descriptor = new RawSecurityDescriptor(sddl);
            bool allowed = false;
            if (descriptor.DiscretionaryAcl == null) return false;
            foreach (GenericAce ace in descriptor.DiscretionaryAcl)
            {
                // HTTP URL reservations require generic execute; generic all includes that right.
                if (!(ace is CommonAce common) || (common.AccessMask & 0x30000000) == 0 || !applies(common.SecurityIdentifier)) continue;
                if (common.AceQualifier == AceQualifier.AccessDenied) return false;
                if (common.AceQualifier == AceQualifier.AccessAllowed) allowed = true;
            }
            return allowed;
        }

        private static bool? FirewallAllowed(string prefix)
        {
            var uri = new Uri(prefix);
            // Canonical IPv4 is validated by the configuration service before this method.
            string address = uri.Host;
            return WindowsFirewallRule.IsAllowed("TIA-MCP-" + address + "-" + uri.Port, address, uri.Port);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LocalGroupMember0 { internal IntPtr Sid; }

        [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int NetLocalGroupGetMembers(string? serverName, string groupName, int level, out IntPtr buffer,
            int preferredMaximumLength, out int entriesRead, out int totalEntries, ref IntPtr resumeHandle);

        [DllImport("Netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr buffer);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, IntPtr information, int length, out int returnLength);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int addressFamily, int tableClass, int reserved);
    }
}
