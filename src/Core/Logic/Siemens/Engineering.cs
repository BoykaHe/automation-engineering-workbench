using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TiaMcp.Logic.Siemens
{
    // Manual Siemens.Engineering.dll resolve
    public class Engineering
    {
        public static int TiaMajorVersion { get; set; }

        // Optional explicit override (CLI --tia-portal-location), e.g. D:\app\TIA20\Portal V20.
        // Takes precedence over TiaPortalLocation env var and registry lookup.
        public static string? TiaPortalLocationOverride { get; set; }

        // When true, launch TIA Portal with its full GUI (slower cold start, allows visual inspection).
        // Default false = headless (WithoutUserInterface), which starts much faster. Set via --with-ui.
        // Lives here (not on Portal) because Program.Main must set it without forcing the CLR to load the
        // Portal type — Portal's Siemens.Engineering field types would be needed before Resolver is wired up.
        public static bool LaunchWithUserInterface { get; set; } = false;

        public static Assembly? Resolver(object sender, ResolveEventArgs args)
        {
            var assemblyName = new AssemblyName(args.Name);
            if (!(assemblyName.Name ?? string.Empty).StartsWith("Siemens.Engineering", StringComparison.Ordinal))
            {
                return null;
            }

            var tiaInstallPath = GetTiaPortalInstallPath();
            if (string.IsNullOrEmpty(tiaInstallPath))
            {
                // AssemblyResolve is also reached while the engine reflects its tool roster.
                // A missing optional installation is expected in offline hosts; returning null
                // lets the caller handle an unresolved type without aborting host startup.
                return null;
            }

            return ResolveFromInstallPath(args, tiaInstallPath);
        }

        private static TiaMcp.Versioning.TiaVersionDescriptor SelectedRelease =>
            TiaMcp.Versioning.TiaVersionCatalog.All.Single(v => v.MajorVersion == TiaMajorVersion);

        private static string[] SearchDirectories(string installPath, TiaMcp.Versioning.TiaVersionDescriptor release)
            => new[] { Path.Combine(installPath, "PublicAPI", release.ApiFolder), Path.Combine(installPath, "Bin", "PublicAPI") };

        private static IEnumerable<string> OtherApiFolders(TiaMcp.Versioning.TiaVersionDescriptor release)
            => TiaMcp.Versioning.TiaVersionCatalog.All.Select(v => v.ApiFolder).Concat(new[] { "V13", "V14", "V15" }).Where(v => v != release.ApiFolder);

        internal static Assembly? ResolveFromInstallPath(ResolveEventArgs args, string? tiaInstallPath)
        {
            var assemblyName = new AssemblyName(args.Name);
            if (!(assemblyName.Name ?? string.Empty).StartsWith("Siemens.Engineering", StringComparison.Ordinal))
                return null;
            if (string.IsNullOrEmpty(tiaInstallPath)) return null;

            var release = SelectedRelease;
            var searchDirectories = SearchDirectories(tiaInstallPath, release);
            var excludedTiaMajorVersions = OtherApiFolders(release);

            foreach (var dir in searchDirectories)
            {
                var assemblyPath = FindAssemblyRecursive(dir, assemblyName.Name + ".dll", excludedTiaMajorVersions);
                if (assemblyPath != null)
                {
                    // Inspect metadata before LoadFrom can put the wrong API into this AppDomain.
                    EngineeringAssemblyIdentity.RequireMatch(assemblyName, AssemblyName.GetAssemblyName(assemblyPath), assemblyPath);
                    return Assembly.LoadFrom(assemblyPath);
                }
            }

            throw new FileNotFoundException($"Could not find DLL '{assemblyName.Name}' for TIA Portal version {TiaMajorVersion} in the installation directories.");
        }

        /// <summary>
        /// Detects the highest installed TIA Portal major version without requiring a CLI flag.
        /// Detection order:
        ///   1. TiaPortalLocation env var — extract version from path (e.g. "Portal V21" → 21)
        ///   2. Registry: HKLM\SOFTWARE\Siemens\Automation\_InstalledSW\TIAP*\TIA_Opns
        /// Explicit path version wins; otherwise inspect installed-software registry entries.
        /// Returns the highest registered version, or null if nothing detected.
        /// </summary>
        public static int? DetectTiaMajorVersion()
        {
            var candidates = new List<int>();

            // 0. Explicit override (CLI --tia-portal-location)
            if (!string.IsNullOrWhiteSpace(TiaPortalLocationOverride))
            {
                var version = EngineeringAssemblyIdentity.PathVersion(TiaPortalLocationOverride);
                if (version.HasValue) return version;
            }

            // 1. TiaPortalLocation env var
            var env = Environment.GetEnvironmentVariable("TiaPortalLocation");
            if (!string.IsNullOrWhiteSpace(env))
            {
                var version = EngineeringAssemblyIdentity.PathVersion(env);
                if (version.HasValue) return version;
            }

            // 2. Registry scan
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
              try
              {
                using var regBase = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var installedSw = regBase.OpenSubKey(@"SOFTWARE\Siemens\Automation\_InstalledSW");
                if (installedSw != null)
                {
                    foreach (var subName in installedSw.GetSubKeyNames())
                    {
                        // Key names follow pattern TIAP21, TIAP20, etc.
                        var numMatch = System.Text.RegularExpressions.Regex
                            .Match(subName, @"TIAP(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (!numMatch.Success || !int
                                .TryParse(numMatch.Groups[1].Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo
                                    .InvariantCulture, out int regVer))
                            continue;

                        foreach (var suffix in new[] { @"\TIA_Opns", @"\Global" })
                        {
                            using var opnsKey = installedSw.OpenSubKey(subName + suffix);
                            if (opnsKey?.GetValue("Path") is string path && Directory.Exists(path))
                                candidates.Add(regVer);
                        }
                    }
                }
              }
              catch /* swallow(env-probe): an inaccessible registry view must not discard versions found through other installation probes */ { }
            }

            return candidates.Count > 0 ? candidates.Max() : (int?)null;
        }

        /// <summary>
        /// Answer "will Resolver() actually find Siemens.Engineering at load time?" by walking the
        /// exact same install path and search directories it does. A check that only asks the
        /// registry whether TIA is installed says OK on a machine where Openness was never
        /// installed — and the engine then dies with FileLoadException / "Could not find
        /// installation path" on the first real call. Reuses the resolver's own private helpers so
        /// the two cannot drift apart.
        /// </summary>
        public static (bool Ok, string? InstallPath, string? ResolvedDll, string? Problem) ProbeOpennessAssemblies()
        {
            string? installPath;
            try { installPath = GetTiaPortalInstallPath(); }
            catch (Exception ex) { return (false, null, null, "install path lookup threw: " + ex.Message); }

            if (string.IsNullOrEmpty(installPath))
            {
                var probed = TiaMcp.Versioning.TiaVersionCatalog.All.SingleOrDefault(v => v.MajorVersion == TiaMajorVersion);
                string registryKey = TiaMcp.Adapters.Contracts.TiaRelease.Find(probed?.Key)?.ProjectSuffix
                    ?? TiaMajorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return (false, null, null,
                    $"no TIA Portal {probed?.DisplayName ?? "V" + TiaMajorVersion} install path with its own Openness API (explicit CLI path, " +
                    $"TiaPortalLocation, registry TIAP{registryKey}\\TIA_Opns / Global in both views, default folder, minor-update keys and " +
                    "folders checked)");
            }

            var release = SelectedRelease;
            var searchDirectories = SearchDirectories(installPath, release);
            foreach (var dir in searchDirectories)
            {
                string? found;
                try { found = FindAssemblyRecursive(dir, release.ApiAssembly, OtherApiFolders(release)); }
                catch /* swallow(env-probe): an inaccessible SDK search directory does not rule out the remaining assembly locations */ { continue; }
                if (found != null) return (true, installPath, found, null);
            }

            return (false, installPath, null,
                $"found the TIA folder but no {release.ApiAssembly} under {string.Join(" or ", searchDirectories)}");
        }

        private static string? GetTiaPortalInstallPath()
            => FindInstallPath(TiaPortalLocationOverride, TiaMajorVersion, TiaMcp.Shared.OpennessEnvironment.InstallMachine.Current());

        internal static string? FindInstallPath(string? overridePath, int majorVersion, TiaMcp.Shared.OpennessEnvironment.InstallMachine machine)
        {
            // 1. Explicit CLI override (--tia-portal-location). Highest priority — needed when TIA
            //    is installed at a non-default location (e.g. D:\app\TIA20\Portal V20) and the
            //    registry/env var path is wrong or absent.
            if (!string.IsNullOrWhiteSpace(overridePath) && Directory.Exists(overridePath))
            {
                return overridePath;
            }

            // 2. The shared installation lookup (issue #31, TiaMcp.Shared.OpennessEnvironment.InstallCandidates): TiaPortalLocation,
            //    the TIAP<ver> registry key, the default folder, then the V16-V21 minor-update keys and folders. A candidate is used
            //    only when it holds this release's own Openness API identity, so a V21 path cannot hijack V20 assembly resolution
            //    and a V21.1 installation serves V21 only through its PublicAPI\V21 compatibility API.
            var release = TiaMcp.Versioning.TiaVersionCatalog.All.SingleOrDefault(v => v.MajorVersion == majorVersion);
            if (release == null) return null;
            foreach (var candidate in TiaMcp.Shared.OpennessEnvironment.InstallCandidates(release.Key, release.MajorVersion,
                         release.InstallFolder, machine))
                if (TiaMcp.Shared.OpennessEnvironment.NamesRelease(candidate.Key, candidate.Value, release.MajorVersion)
                    && release.HasOwnApi(candidate.Key)) return candidate.Key;
            return null; // A path explicitly naming another version is not a fallback.
        }

        private static string? FindAssemblyRecursive(string directory, string fileName, IEnumerable<string> excludedTiaMajorVersions)
        {
            if (!Directory.Exists(directory))
            {
                return null;
            }

            var filePath = Path.Combine(directory, fileName);
            if (File.Exists(filePath))
            {
                return filePath;
            }

            foreach (var subDir in Directory.GetDirectories(directory))
            {
                var subDirName = new DirectoryInfo(subDir).Name;
                if (excludedTiaMajorVersions.Contains(subDirName, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var result = FindAssemblyRecursive(subDir, fileName, excludedTiaMajorVersions);
                if (result != null)
                {
                    return result;
                }
            }

            return null;
        }
    }
}
