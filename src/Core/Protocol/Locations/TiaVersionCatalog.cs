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
        public string RuntimeDirectory => Release.RuntimeDirectory;
        public string HostKind { get { return "foundation"; } }
        public string ApiVersion => Release.ApiVersion;
        public string ApiFolder => Release.ApiFolder;
        public string InstallFolder => Release.InstallFolder;
        public string ApiAssembly => Release.CoreAssemblyName + ".dll";
        // The one Openness API identity rule (server readiness and doctor): assembly name and AssemblyVersion, never the file version.
        // A V21.1 installation ships the V21 compatibility API as 21.0.0.0 with file version 2101; its native V21.1 API is 21.1.0.0.
        public bool MatchesApiAssembly(AssemblyName identity)
        {
            return identity != null && identity.Version != null && identity.Version == new Version(ApiVersion)
                && string.Equals(identity.Name, Path.GetFileNameWithoutExtension(ApiAssembly), StringComparison.Ordinal);
        }
        // The identity rule applied to a found API directory (readiness, doctor, runtime resolver, Workbench detection). Reading the
        // identity does not load the assembly; only a file whose identity cannot be read falls back to the release named by its folder.
        public bool MatchesApiDirectory(string apiDirectory)
        {
            try { return MatchesApiAssembly(AssemblyName.GetAssemblyName(Path.Combine(apiDirectory, ApiAssembly))); }
            catch (Exception ex) when (ex is BadImageFormatException || ex is IOException)
            {
                /* swallow(env-probe): an unreadable identity leaves the folder name as the only release evidence. */
                string? folderRelease = ApiFolderRelease(apiDirectory);
                return folderRelease == null || folderRelease == Key;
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
