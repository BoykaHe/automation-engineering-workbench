using TiaMcp.Adapters.Contracts;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading;

namespace TiaMcp.Versioning
{
    /// <summary>A release identity, not a claim that an installed SDK or engine is usable.</summary>
#if TIA_ADAPTER_INTERNAL_VERSIONING
    internal sealed class TiaVersionDescriptor
#else
    public sealed class TiaVersionDescriptor
#endif
    {
        internal TiaRelease Release { get; }
        public string Key => Release.Key;
        public string DisplayName => Release.DisplayName;
        public int MajorVersion => Release.MajorVersion;
        public ApartmentState OwnerApartment => Release.OwnerApartment;
        public bool IsRunnable => true;
        public bool RealMachineVerified => Release.RealMachineVerified;
        public string RuntimeDirectory => Release.RuntimeDirectory;
        public string HostKind { get { return "foundation"; } }
        public string ApiVersion => Release.ApiVersion;
        public string ApiFolder => Release.ApiFolder;
        public string InstallFolder => Release.InstallFolder;
        public string ApiAssembly => Release.CoreAssemblyName + ".dll";
        // The one Openness API identity rule (server readiness and doctor): assembly name and AssemblyVersion, never the file version.
        // A V21.1 installation ships the V21 compatibility API as 21.0.0.0 with file version 2101; its native V21.1 API is 21.1.0.0.
        // That compatibility API is refused by InstalledAs, not by its identity (ADR 0060).
        public bool MatchesApiAssembly(AssemblyName identity)
        {
            return identity != null && identity.Version != null && identity.Version == new Version(ApiVersion)
                && string.Equals(identity.Name, Path.GetFileNameWithoutExtension(ApiAssembly), StringComparison.Ordinal);
        }
        // The identity rule applied to a found API directory (readiness, doctor, runtime resolver, Workbench detection). Reading the
        // identity does not load the assembly; only a file whose identity cannot be read falls back to the release named by its folder.
        public bool MatchesApiDirectory(string apiDirectory)
        {
            if (InstalledAs(apiDirectory) != null) return false;
            try { return MatchesApiAssembly(AssemblyName.GetAssemblyName(Path.Combine(apiDirectory, ApiAssembly))); }
            catch (Exception ex) when (ex is BadImageFormatException || ex is IOException)
            {
                /* swallow(env-probe): an unreadable identity leaves the folder name as the only release evidence. */
                string? folderRelease = ApiFolderRelease(apiDirectory);
                return folderRelease == null || folderRelease == Key;
            }
        }

        // The other registered release of this major that owns the path, or null (ADR 0060 D2). The path is an installation root, a folder
        // inside an installation (its PublicAPI or Bin) or a copied API folder. The APIs found decide first: an installation that holds the
        // native V21.1 API is V21.1 whatever its folder is called, although it also ships the V21 compatibility API. Only without such an
        // API does the folder name ("Portal V21.1") decide. A copied API folder belongs to the release of its own assembly.
        public TiaVersionDescriptor? InstalledAs(string? path)
        {
            // A network path is refused elsewhere; it is not probed here.
            if (path == null || string.IsNullOrWhiteSpace(path) || path.StartsWith("\\\\", StringComparison.Ordinal)) return null;
            var rows = TiaRelease.All.Where(row => row.MajorVersion == MajorVersion).OrderByDescending(row => new Version(row.ApiVersion)).ToArray();
            if (rows.Length < 2) return null;
            try
            {
                var folder = new DirectoryInfo(Path.GetFullPath(path));
                var root = InstallationRoot(folder);
                var owner = root == null
                    ? rows.FirstOrDefault(row => IsApi(folder.FullName, row))
                        ?? rows.OrderByDescending(row => row == Release).FirstOrDefault(row => HoldsApi(folder.FullName, row))
                    : rows.FirstOrDefault(row => new Version(row.ApiVersion) > new Version(rows.Last().ApiVersion) && HoldsApi(root.FullName, row))
                        ?? rows.FirstOrDefault(row => row.Key == NamedRelease(root.Name))
                        ?? rows.FirstOrDefault(row => HoldsApi(root.FullName, row));
                return owner == null || owner == Release ? null : new TiaVersionDescriptor(owner);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException
                || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            { /* swallow(env-probe): an unusable path is no installation of another release. */ }
            return null;
        }

        // The name with "not verified on a real machine" where that applies (TiaRelease.Label).
        public string Label(bool chinese) => Release.Label(chinese);

        // What to do when the machine or an explicit path holds this release and another one was selected.
        public string SelectInsteadOf(TiaVersionDescriptor selected, bool chinese)
        {
            return chinese
                ? "TIA Portal " + Label(true) + " 使用自己的版本键：请选择 " + Key + "（--release-key " + Key + "），不要选择 " + selected.Key + "。"
                : "TIA Portal " + Label(false) + " has its own release key: select " + Key + " (--release-key " + Key + ") instead of " + selected.Key + ".";
        }

        // Why this release must not attach to a TIA Portal process: its image belongs to another release of the same major.
        public string? ProcessProblem(int processId, string? imagePath)
        {
            var owner = string.IsNullOrWhiteSpace(imagePath) ? null : InstalledAs(Path.GetDirectoryName(imagePath));
            return owner == null ? null : "TIA Portal process " + processId.ToString(CultureInfo.InvariantCulture) + " is " + owner.Label(false) + ", not "
                + DisplayName + ". " + owner.SelectInsteadOf(this, false);
        }

        // "Portal V21.1", "Portal V21_1" and "Portal V21.1 new" name 21.1; null for a folder that names no release.
        private static string? NamedRelease(string folder)
        {
            var match = System.Text.RegularExpressions.Regex.Match(folder, @"\APortal V([0-9]{2}(?:[._][0-9]+)?)(?![0-9])",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return match.Success ? TiaRelease.KeyForVersion(match.Groups[1].Value) : null;
        }

        // The nearest folder, from the path upwards, that contains PublicAPI or is named like an installation; null for a copied API folder.
        private static DirectoryInfo? InstallationRoot(DirectoryInfo folder)
        {
            DirectoryInfo? level = folder;
            for (int depth = 0; level != null && depth < 4; depth++, level = level.Parent)
                if (Directory.Exists(Path.Combine(level.FullName, "PublicAPI")) || NamedRelease(level.Name) != null) return level;
            return null;
        }

        private static bool HoldsApi(string root, TiaRelease row)
        {
            return new[] { Path.Combine(root, "PublicAPI", row.ApiFolder), Path.Combine(root, row.ApiFolder) }
                .SelectMany(api => new[] { Path.Combine(api, "net48"), api }).Any(api => IsApi(api, row));
        }

        // The folder holds this release's core assembly. An assembly whose identity cannot be read counts for the release its folder names.
        private static bool IsApi(string directory, TiaRelease row)
        {
            string assembly = Path.Combine(directory, row.CoreAssemblyName + ".dll");
            if (!File.Exists(assembly)) return false;
            try { return AssemblyName.GetAssemblyName(assembly).Version == new Version(row.ApiVersion); }
            catch (Exception ex) when (ex is BadImageFormatException || ex is IOException)
            {
                /* swallow(env-probe): an unreadable identity leaves the folder name as the only release evidence. */
                return ApiFolderRelease(directory) == row.Key;
            }
        }

        // An installation root for this release: it holds this release's own Openness API (FindApiDirectory, then MatchesApiDirectory).
        // The accept rule of the runtime assembly resolver and the Workbench detection for OpennessEnvironment.InstallCandidates.
        public bool HasOwnApi(string? root)
        {
            if (root == null || string.IsNullOrWhiteSpace(root)) return false;
            try
            {
                var apiDirectory = FindApiDirectory(root);
                return apiDirectory != null && MatchesApiDirectory(apiDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is UnauthorizedAccessException
                || ex is System.Security.SecurityException)
            {
                /* swallow(env-probe): an unusable install path is not evidence of this release's installation. */
                return false;
            }
        }

        private static string? ApiFolderRelease(string apiDirectory)
        {
            var segments = apiDirectory.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = segments.Length - 1; i >= 0; i--)
            {
                var segment = segments[i];
                var exact = TiaRelease.All.FirstOrDefault(row => string.Equals(segment, row.ApiFolder, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact.Key;
                var alias = TiaRelease.All.FirstOrDefault(row => string.Equals(segment, "V" + row.ProjectSuffix, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, "V" + row.MajorVersion, StringComparison.OrdinalIgnoreCase));
                if (alias != null) return alias.Key;
            }
            return null;
        }

        public string? FindApiDirectory(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            var folder = Path.Combine(root, "PublicAPI", ApiFolder);
            var candidates = new[] { root, Path.Combine(folder, "net48"), folder,
                Path.Combine(root, ApiFolder, "net48"), Path.Combine(root, ApiFolder) };
            return candidates.FirstOrDefault(p => File.Exists(Path.Combine(p, ApiAssembly)));
        }

        internal TiaVersionDescriptor(TiaRelease release)
        {
            Release = release;
        }
    }

    /// <summary>
    /// Shared by the engines and configurator. Precise keys intentionally distinguish
    /// V14 SP1 and V15.1; original V14 and V15 are outside the target scope.
    /// Each release uses the foundation host and its own exact-release worker.
    /// Keep this file compatible with the configurator's .NET Framework C# 5 compiler.
    /// </summary>
#if TIA_ADAPTER_INTERNAL_VERSIONING
    internal static class TiaVersionCatalog
#else
    public static class TiaVersionCatalog
#endif
    {
        private static readonly ReadOnlyCollection<TiaVersionDescriptor> Entries =
            Array.AsReadOnly(TiaRelease.All.Select(row => new TiaVersionDescriptor(row)).ToArray());

        public static IEnumerable<TiaVersionDescriptor> All { get { return Entries; } }
        public static IEnumerable<TiaVersionDescriptor> Runnable
        {
            get { return Entries.Where(v => v.IsRunnable).Reverse(); }
        }

        // The order in which an installed or bundled release is selected without a user choice (TiaRelease.SelectionOrder).
        public static IEnumerable<TiaVersionDescriptor> SelectionOrder
        {
            get { return TiaRelease.SelectionOrder().Select(row => Get(row.Key)); }
        }

        // Only canonical keys are accepted; no float conversion or major-version collapse.
        public static TiaVersionDescriptor Get(string key)
        {
            var row = TiaRelease.Get(key);
            return Entries.First(entry => entry.Release == row);
        }

        public static TiaVersionDescriptor RequireRunnable(string key)
        {
            var version = Get(key);
            return version;
        }

        public static TiaVersionDescriptor RequireRunnable(int majorVersion)
        {
            return RequireRunnable(majorVersion.ToString(CultureInfo.InvariantCulture));
        }

        // UI/registry versions retain SP1 and minor release identity. Original V14/V15 are excluded.
        public static TiaVersionDescriptor FromApiVersion(string value)
        {
            var raw = (value ?? "").Trim();
            var direct = Entries.FirstOrDefault(v => string.Equals(v.Key, raw, StringComparison.OrdinalIgnoreCase)
                || string.Equals(v.DisplayName, raw, StringComparison.OrdinalIgnoreCase));
            if (direct != null) return direct;
            Version? parsed;
            if (Version.TryParse(raw.TrimStart('V', 'v'), out parsed))
            {
                var match = Entries.FirstOrDefault(v => {
                    var expected = new Version(v.ApiVersion);
                    return parsed.Major == expected.Major && parsed.Minor == expected.Minor
                        && (expected.Build == 0 || parsed.Build == expected.Build);
                });
                if (match != null) return match;
            }
            throw new ArgumentException("Unsupported Openness API version: " + value, nameof(value));
        }

        public static void RequireMatchingRelease(string requestedKey, string compiledKey)
        {
            var requested = RequireRunnable(requestedKey);
            var compiled = RequireRunnable(compiledKey);
            if (requested.Key != compiled.Key)
                throw new InvalidOperationException("Requested " + requested.DisplayName + " but this adapter is compiled for " + compiled.DisplayName + ".");
        }

        public static void RequireMatchingRelease(int requestedMajor, int compiledMajor)
        {
            var requested = RequireRunnable(requestedMajor);
            RequireRunnable(compiledMajor);
            if (requestedMajor != compiledMajor)
                throw new InvalidOperationException("Requested " + requested.DisplayName +
                    " but this engine is compiled for V" + compiledMajor +
                    ". A matching engine is required; cross-version execution is blocked.");
        }
    }
}
