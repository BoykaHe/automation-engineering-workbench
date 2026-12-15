using System.IO;
using TiaMcp.Shared;
using TiaMcp.Versioning;

namespace TiaMcp.FoundationHost;

// Lookup of one installed TIA Portal release: the candidates and their order are TiaMcp.Shared.OpennessEnvironment.InstallCandidates
// (environment, TIAP<ver> registry key, default folder, then the V16-V21 minor-update keys and folders, highest update first; issue #31),
// shared with the runtime assembly resolver and the Workbench. The caller's predicate accepts a candidate or the lookup goes on:
// readiness requires the release's own Openness API identity (a V21.1 installation is never accepted for V21, although it also
// ships the PublicAPI\V21 compatibility API; ADR 0060), the offline help search a local Help folder (HelpRoot). UNC paths and network drives are refused.
internal static class TiaInstallRoot
{
    internal const string EnvironmentSource = OpennessEnvironment.EnvironmentSource;

    // The machine facts the lookup reads: TiaPortalLocation, the Path values of one _InstalledSW subkey, the _InstalledSW subkey names
    // and the Program Files roots. Tests substitute them.
    internal sealed record MachineView(string? Configured, Func<string, IReadOnlyList<string?>> RegistryPaths,
        Func<IReadOnlyCollection<string>> InstalledKeys, IReadOnlyList<string> ProgramRoots);

    internal static FoundationPassiveDiagnostics.InstallationLocation Find(string releaseKey)
    {
        var release = TiaVersionCatalog.Get(releaseKey);
        return Find(release, (root, source) => HelpRoot(release, root, source));
    }

    internal static FoundationPassiveDiagnostics.InstallationLocation Find(TiaVersionDescriptor release, Func<string?, string, string?> accept)
    {
        if (!OperatingSystem.IsWindows()) return new(null, null);
        var current = OpennessEnvironment.InstallMachine.Current();
        return Find(release, accept, new MachineView(current.Configured, current.RegistryPaths, current.InstalledKeys, current.ProgramRoots));
    }

    internal static FoundationPassiveDiagnostics.InstallationLocation Find(TiaVersionDescriptor release, Func<string?, string, string?> accept,
        MachineView machine)
    {
        var view = new OpennessEnvironment.InstallMachine(machine.Configured, machine.RegistryPaths, machine.InstalledKeys, machine.ProgramRoots);
        foreach (var candidate in OpennessEnvironment.InstallCandidates(release.Key, release.MajorVersion, release.InstallFolder, view))
            if (accept(candidate.Key, candidate.Value) is { } found) return new(found, candidate.Value);
        return new(null, null);
    }

    // True for the release's own folder name and, for V16-V21, a minor-update folder of the same major without its own release (e.g. "Portal V21.2").
    internal static bool IsReleaseFolder(TiaVersionDescriptor release, string name)
        => OpennessEnvironment.IsReleaseFolder(release.Key, release.MajorVersion, release.InstallFolder, name);

    // An installation folder for the help search, without the Openness PublicAPI check: a local folder that is not a link and holds a
    // local Help folder that is not a link. TiaPortalLocation is not release-specific, so from the environment the folder must also be
    // named after this release (InstallFolder, e.g. "Portal V21", or a minor update without its own release, e.g. "Portal V21.2"); otherwise the lookup goes on
    // to the registry and default folder.
    internal static string? HelpRoot(TiaVersionDescriptor release, string? root, string source)
    {
        if (string.IsNullOrWhiteSpace(root) || root.StartsWith("\\\\", StringComparison.Ordinal)) return null;
        try
        {
            string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? driveRoot = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(driveRoot) || new DriveInfo(driveRoot).DriveType == DriveType.Network) return null;
            if (source == EnvironmentSource && !IsReleaseFolder(release, Path.GetFileName(full))) return null;
            return LocalFolder(full) && LocalFolder(Path.Combine(full, "Help")) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security
                .SecurityException or NotSupportedException)
        {
            /* swallow(env-probe): an unusable local install path is not evidence of an installation. */
            return null;
        }
    }

    private static bool LocalFolder(string path)
    {
        var folder = new DirectoryInfo(path);
        return folder.Exists && (folder.Attributes & FileAttributes.ReparsePoint) == 0;
    }
}
