using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcp.Shared;
using TiaMcp.Versioning;

namespace TiaOpenness.Core.Environment
{
    // The supported TIA Portal releases found on this computer, and which of them the Workbench may use. With none found, or before the scan
    // has ended, every release stays available: the offline functions work without TIA Portal, and TIA Portal can be in another machine.
    public sealed class InstalledReleases
    {
        public static readonly InstalledReleases Unknown = new InstalledReleases(Array.Empty<string>());
        private readonly HashSet<string> keys;

        public InstalledReleases(IEnumerable<string> keys) { this.keys = new HashSet<string>(keys, StringComparer.Ordinal); }

        public bool Known => keys.Count > 0;
        public bool Single => keys.Count == 1;
        public bool CanSelect(string key) => !Known || keys.Contains(key);

        // The release itself while it can be used, otherwise the one selected without a choice of the user.
        public string Resolve(string key) => CanSelect(key) ? key : WorkbenchReleaseSelection.Select(keys, Array.Empty<string>());

        // Whether a folder the user chose or saved is an installation of this release. An installation also carries the APIs of older
        // releases, so a folder named after another release is not one.
        public static bool Holds(string? folder, string key)
            => OpennessEnvironment.NamesRelease(folder, OpennessEnvironment.EnvironmentSource, key) && TiaVersionCatalog.Get(key).HasOwnApi(folder);

        // The release a folder holds, or null. The newest one when a folder without a release in its name holds several APIs.
        public static string? HeldBy(string? folder)
            => TiaVersionCatalog.Runnable.FirstOrDefault(release => Holds(folder, release.Key))?.Key;
    }
}
