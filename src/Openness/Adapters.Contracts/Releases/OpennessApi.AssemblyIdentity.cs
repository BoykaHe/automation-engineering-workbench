#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace TiaMcp.Adapters.Contracts;

#if TIA_STANDALONE_VERSION_CATALOG
internal static class OpennessApi
#else
public sealed partial class OpennessApi
#endif
{
    // Compatibility constant for callers that explicitly need the first split release.
    public const string SplitAssemblyRelease = "21";
}

// Also compiled into the standalone launcher. These are reviewed identities, never inferred from a candidate SDK.
#if TIA_STANDALONE_VERSION_CATALOG
internal sealed class TiaRelease
#else
public sealed class TiaRelease
#endif
{
    public static ReadOnlyCollection<TiaRelease> All { get; } = Array.AsReadOnly(new[]
    {
        new TiaRelease("14sp1", "V14 SP1", 14, "14", "14.1", "14.0.1.0", false, "Siemens.Engineering", "d29ec89bac048f84",
            "Portal V14", "V14 SP1", "TIA_V14SP1_PublicAPI/V14 SP1", "v14sp1", ApartmentState.STA),
        new TiaRelease("15.1", "V15.1", 15, "15_1", "15.1", "15.1.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
            "Portal V15_1", "V15.1", "TIA_V15.1_PublicAPI/V15.1", "v15.1", ApartmentState.STA),
        new TiaRelease("16", "V16", 16, "16", "16", "16.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
            "Portal V16", "V16", "TIA_V16_PublicAPI/V16", "v16", ApartmentState.STA),
        new TiaRelease("17", "V17", 17, "17", "17", "17.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
            "Portal V17", "V17", "TIA_V17_PublicAPI/V17", "v17", ApartmentState.STA),
        new TiaRelease("18", "V18", 18, "18", "18", "18.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
            "Portal V18", "V18", "TIA_V18_PublicAPI/V18", "v18", ApartmentState.STA),
        new TiaRelease("19", "V19", 19, "19", "19", "19.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
            "Portal V19", "V19", "TIA_V19_PublicAPI/V19", "v19", ApartmentState.STA),
        new TiaRelease("20", "V20", 20, "20", "20", "20.0.0.0", false, "Siemens.Engineering", "d29ec89bac048f84",
            "Portal V20", "V20", "TIA_V20_PublicAPI/V20", "v20", ApartmentState.MTA),
        new TiaRelease("21", "V21", 21, "21", "21", "21.0.0.0", true, "Siemens.Engineering.Base", "29bfe5fdf4ba5d3b",
            "Portal V21", "V21", "TIA_V21_PublicAPI/V21/net48", "v21", ApartmentState.MTA),
        // ADR 0060: an own release beside V21, sharing its major version. It stays after V21: KeyForVersion takes the first row of a major.
        new TiaRelease("21.1", "V21.1", 21, "21_1", "21.1", "21.1.0.0", true, "Siemens.Engineering.Base", "29bfe5fdf4ba5d3b",
            "Portal V21.1", "V21.1", "TIA_V21.1_PublicAPI/V21.1/net48", "v21.1", ApartmentState.MTA) { RegistrySuffix = "21.1", RealMachineVerified = false }
    });

    // The order of automatic selection: releases verified on a real machine, newest first, then the unverified ones (ADR 0060).
    public static IEnumerable<TiaRelease> SelectionOrder(IEnumerable<TiaRelease>? releases = null)
        => (releases ?? All).Reverse().OrderByDescending(row => row.RealMachineVerified);

    // The default of generated documents that name one release.
    public static TiaRelease Default => SelectionOrder().First();

    public static TiaRelease? Find(string? key) => All.FirstOrDefault(row => row.Key == key);

    public static TiaRelease Get(string key) => Find(key) ??
        throw new ArgumentException("Unsupported TIA version key '" + key + "'. Use: " + string.Join(", ", All.Select(row => row.Key)) + ".", nameof(key));

    // Numeric capability checks historically accept integer inputs beyond the exact registered keys.
    public static int ParseMajor(string key, IFormatProvider provider) => Find(key)?.MajorVersion ?? int.Parse(key, provider);

    // The release named by a version text of an installation path or an _InstalledSW subkey (21, 21.1 or 15_1): the exact key or
    // registry suffix first, then the first release of that major (an unregistered minor update counts as its base release). A major
    // without a registered release is returned as text.
    public static string KeyForVersion(string version, IEnumerable<TiaRelease>? releases = null)
    {
        var rows = releases ?? All;
        string exact = version.Replace('_', '.');
        string major = exact.Split('.')[0];
        return (rows.FirstOrDefault(row => row.Key == exact || row.RegistrySuffix.Replace('_', '.') == exact)
            ?? rows.FirstOrDefault(row => row.MajorNumber == major))?.Key ?? major;
    }

    // The number after "V" in messages and "Portal V<number>" data folders: the major version, or the exact key once two releases share it.
    public string VersionNumber(IEnumerable<TiaRelease>? releases = null)
        => (releases ?? All).Count(row => row.MajorVersion == MajorVersion) > 1 ? Key : MajorNumber;

    public string Key { get; }
    public string DisplayName { get; }
    public int MajorVersion { get; }
    public string ApiVersion { get; }
    public bool SplitAssemblies { get; }
    public string CoreAssemblyName { get; }
    public string PublicKeyToken { get; }
    public string InstallFolder { get; }
    public string ApiFolder { get; }
    public string PublicApiDirectory { get; }
    public string RuntimeDirectory { get; }
    public string ProjectSuffix { get; }
    // The _InstalledSW subkey is TIAP<RegistrySuffix>. It equals the project file suffix unless the row states its own.
    public string RegistrySuffix { get => registrySuffix ?? ProjectSuffix; internal set => registrySuffix = value; }
    // False until the release has passed the real-machine check; the one switch behind SelectionOrder and the "not verified" labels.
    public bool RealMachineVerified { get; internal set; } = true;
    // The display name wherever a person chooses a release or reads which one is in use: "V21.1 (not verified on a real machine)".
    public string Label(bool chinese)
        => DisplayName + (RealMachineVerified ? "" : chinese ? "（未经真机验证）" : " (not verified on a real machine)");
    public string EngineeringVersion { get; }
    public ApartmentState OwnerApartment { get; }

    public AssemblyName CoreAssemblyIdentity => new AssemblyName(CoreAssemblyName +
        ", Version=" + ApiVersion + ", Culture=neutral, PublicKeyToken=" + PublicKeyToken);

    internal TiaRelease(string key, string displayName, int majorVersion, string projectSuffix, string engineeringVersion, string apiVersion,
        bool splitAssemblies, string coreAssemblyName, string publicKeyToken, string installFolder, string apiFolder, string publicApiDirectory,
        string runtimeDirectory, ApartmentState ownerApartment)
    {
        Key = key;
        DisplayName = displayName;
        MajorVersion = majorVersion;
        ApiVersion = apiVersion;
        SplitAssemblies = splitAssemblies;
        CoreAssemblyName = coreAssemblyName;
        PublicKeyToken = publicKeyToken;
        InstallFolder = installFolder;
        ApiFolder = apiFolder;
        PublicApiDirectory = publicApiDirectory;
        RuntimeDirectory = runtimeDirectory;
        ProjectSuffix = projectSuffix;
        EngineeringVersion = engineeringVersion;
        OwnerApartment = ownerApartment;
    }

    private string? registrySuffix;
    private string MajorNumber => MajorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
