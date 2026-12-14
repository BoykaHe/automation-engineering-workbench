#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TiaMcp.Shared
{
    // Read-only Windows facts. Each caller keeps its installation selection policy.
    internal static class OpennessEnvironment
    {
        public static RegistryKey? OpenLocalMachineKey(RegistryView view, string path)
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                return machine.OpenSubKey(path);
        }

        public static string? InstalledPath(RegistryView view, int version, string section)
        { return InstalledPath(view, version.ToString(System.Globalization.CultureInfo.InvariantCulture), section); }

        public static string? InstalledPath(RegistryView view, string version, string section)
        {
            using (var key = OpenLocalMachineKey(view, @"SOFTWARE\Siemens\Automation\_InstalledSW\TIAP" + version + @"\" + section))
                return key == null ? null : Convert.ToString(key.GetValue("Path"));
        }

        public static int DotNetFrameworkRelease()
        {
            try
            {
                using (var key = OpenLocalMachineKey(RegistryView.Registry64, @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                    return key == null ? 0 : (int)(key.GetValue("Release") ?? 0);
            }
            catch /* swallow(env-probe): an unreadable framework registry release is reported as unknown (zero) */ { return 0; }
        }

        public static int? PathVersion(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var match = Regex.Match(path, @"[Vv](\d{2})(?!\d)", RegexOptions.RightToLeft);
            int version;
            return match.Success && int
                .TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out version)
                ? version : (int?)null;
        }

        public static bool PathMatchesVersion(string path, int version)
        {
            var named = PathVersion(path);
            return !named.HasValue || named.Value == version;
        }

        // ---- installation candidates (issue #31) -------------------------------------------------------------------------------------
        // One lookup order for an installed TIA Portal release, shared by server readiness and the doctor (FoundationHost TiaInstallRoot),
        // the runtime assembly resolver (Engineering.GetTiaPortalInstallPath) and the Workbench (ConfigCore.DetectTia): environment
        // TiaPortalLocation, registry _InstalledSW\TIAP<ver>\{TIA_Opns,Global} value Path (64-bit then 32-bit view), then the default
        // Siemens\Automation\<InstallFolder> under Program Files and Program Files (x86). A release keyed by its major version alone
        // (V16-V21, not V14 SP1 or V15.1) then tries a minor-update installation of that major, highest update first: registry
        // TIAP<major>.<n> or TIAP<major>_<n>, then the folder Portal V<major>.<n> or Portal V<major>_<n>. These minor-update names come
        // from a V21.1 user report (issue #31) and are not yet confirmed on a real installation. Candidates are produced lazily; each
        // caller's accept predicate decides, so a later source is read only when the earlier ones were refused. Predicates that accept
        // by API identity also apply NamesRelease to the environment candidate.
        public const string EnvironmentSource = "environment";
        public const string RegistrySource = "registry";
        public const string DefaultFolderSource = "default-folder";
        private const string InstalledSoftware = @"SOFTWARE\Siemens\Automation\_InstalledSW";

        // The machine facts the lookup reads: TiaPortalLocation, the Path values of one _InstalledSW subkey, the _InstalledSW subkey
        // names and the Program Files roots. Tests substitute them.
        public sealed class InstallMachine
        {
            public InstallMachine(string? configured, Func<string, IReadOnlyList<string?>> registryPaths,
                Func<IReadOnlyCollection<string>> installedKeys, IReadOnlyList<string> programRoots)
            {
                Configured = configured;
                RegistryPaths = registryPaths;
                InstalledKeys = installedKeys;
                ProgramRoots = programRoots;
            }

            public string? Configured { get; }
            public Func<string, IReadOnlyList<string?>> RegistryPaths { get; }
            public Func<IReadOnlyCollection<string>> InstalledKeys { get; }
            public IReadOnlyList<string> ProgramRoots { get; }

            // This Windows machine; elsewhere no candidate at all.
            public static InstallMachine Current()
            {
#if NET5_0_OR_GREATER
                if (!OperatingSystem.IsWindows())
                    return new InstallMachine(null, _ => new string?[0], () => new string[0], new string[0]);
#endif
                return new InstallMachine(Environment.GetEnvironmentVariable("TiaPortalLocation"), InstalledPaths, InstalledKeyNames,
                    new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) });
            }
        }

        // (path, source) in lookup order; releaseKey, majorVersion and installFolder are TiaVersionDescriptor.Key, MajorVersion and
        // InstallFolder.
        public static IEnumerable<KeyValuePair<string?, string>> InstallCandidates(string releaseKey, int majorVersion, string installFolder,
            InstallMachine machine)
        {
            yield return new KeyValuePair<string?, string>(machine.Configured, EnvironmentSource);
            string version = TiaMcp.Adapters.Contracts.TiaRelease.Find(releaseKey)?.ProjectSuffix
                ?? majorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var path in machine.RegistryPaths("TIAP" + version)) yield return new KeyValuePair<string?, string>(path, RegistrySource);
            var roots = machine.ProgramRoots.Where(root => !string.IsNullOrWhiteSpace(root)).ToArray();
            foreach (var root in roots)
                yield return new KeyValuePair<string?, string>(Path.Combine(root, "Siemens", "Automation", installFolder), DefaultFolderSource);
            if (!HasMinorUpdates(releaseKey, majorVersion)) yield break;
            foreach (var key in machine.InstalledKeys().Select(name => new { Name = name, Update = MinorUpdate(name, "TIAP" + releaseKey) })
                         .Where(key => key.Update != null).OrderByDescending(key => key.Update).Select(key => key.Name)
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var path in machine.RegistryPaths(key))
                yield return new KeyValuePair<string?, string>(path, RegistrySource);
            foreach (var folder in roots.SelectMany(root => UpdateFolders(releaseKey, Path.Combine(root, "Siemens", "Automation")))
                         .OrderByDescending(folder => folder.Value).Select(folder => folder.Key))
                yield return new KeyValuePair<string?, string>(folder, DefaultFolderSource);
        }

        // TiaPortalLocation is not release-specific, and newer installations ship older PublicAPI folders with their original identities
        // (Portal V18 carries PublicAPI\V17 = 17.0.0.0; V20 ships V17-V19). An environment candidate whose path names another major
        // version (V<nn>) is therefore not this release's installation even when its API identity matches; "Portal V21.1" names 21,
        // and a path without a version is left to the identity rule. Registry and default-folder candidates are release-specific.
        public static bool NamesRelease(string? path, string source, int majorVersion)
            => source != EnvironmentSource || path == null || PathMatchesVersion(path, majorVersion);

        // True for the release's own folder name and, for V16-V21, a minor-update folder of the same major (e.g. "Portal V21.1").
        public static bool IsReleaseFolder(string releaseKey, int majorVersion, string installFolder, string name)
            => string.Equals(name, installFolder, StringComparison.OrdinalIgnoreCase)
                || HasMinorUpdates(releaseKey, majorVersion) && MinorUpdate(name, "Portal V" + releaseKey) != null;

        private static bool HasMinorUpdates(string releaseKey, int majorVersion)
            => releaseKey == majorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // "<prefix>.<n>" or "<prefix>_<n>" with n >= 1 yields n; anything else (including the exact release name) yields null.
        private static int? MinorUpdate(string name, string prefix)
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || name.Length < prefix.Length + 2) return null;
            char separator = name[prefix.Length];
            string digits = name.Substring(prefix.Length + 1);
            int update;
            return (separator == '.' || separator == '_') && digits.All(c => c >= '0' && c <= '9') && int.TryParse(digits,
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out update) && update > 0
                ? update : (int?)null;
        }

        private static IEnumerable<KeyValuePair<string, int>> UpdateFolders(string releaseKey, string automation)
        {
            try
            {
                if (!Directory.Exists(automation)) return new KeyValuePair<string, int>[0];
                return Directory.EnumerateDirectories(automation, "Portal V" + releaseKey + "*")
                    .Select(path => new { Path = path, Update = MinorUpdate(Path.GetFileName(path), "Portal V" + releaseKey) })
                    .Where(folder => folder.Update != null).Select(folder => new KeyValuePair<string, int>(folder.Path, folder.Update!.Value)).ToArray();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                /* swallow(env-probe): an unreadable Siemens\Automation folder holds no usable minor-update installation. */
                return new KeyValuePair<string, int>[0];
            }
        }

#if NET5_0_OR_GREATER
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
        private static IReadOnlyList<string?> InstalledPaths(string keyName)
        {
            var paths = new List<string?>();
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            foreach (var section in new[] { "TIA_Opns", "Global" })
            {
                try
                {
                    using (var key = OpenLocalMachineKey(view, InstalledSoftware + "\\" + keyName + "\\" + section))
                        paths.Add(key?.GetValue("Path") as string);
                }
                catch (UnauthorizedAccessException) /* swallow(env-probe): the other registry view remains available for the exact release lookup. */ { }
                catch (System.Security.SecurityException) /* swallow(env-probe): the other registry view remains available for the exact release lookup. */ { }
                catch (IOException) /* swallow(env-probe): an unreadable registry view does not rule out the other view or default install folder. */ { }
            }
            return paths;
        }

#if NET5_0_OR_GREATER
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
        private static IReadOnlyCollection<string> InstalledKeyNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var key = OpenLocalMachineKey(view, InstalledSoftware))
                        if (key != null) names.UnionWith(key.GetSubKeyNames());
                }
                catch (UnauthorizedAccessException) /* swallow(env-probe): the other registry view may still list a minor-update installation. */ { }
                catch (System.Security.SecurityException) /* swallow(env-probe): the other registry view may still list a minor-update installation. */ { }
                catch (IOException) /* swallow(env-probe): an unreadable registry view does not rule out the other view or the install folders. */ { }
            }
            return names;
        }
    }
}
