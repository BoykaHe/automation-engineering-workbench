using TiaMcp.Versioning;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

public sealed class ReleaseRangeTests
{
    [Theory]
    [InlineData("14")]
    [InlineData("15")]
    [InlineData("15_1")]
    [InlineData("21.1")]
    [InlineData("14SP1")]
    [InlineData(" 20")]
    public void ProjectFileSuffixesAndUnregisteredVersionsAreNotReleaseKeys(string key)
    {
        Assert.Throws<ArgumentException>(() => TiaVersionCatalog.Get(key));
        Assert.Throws<ArgumentException>(() => ReleaseRange.Since(key));
        Assert.Throws<ArgumentException>(() => PlcLifecyclePolicy.FileSuffix(key));
        Assert.Throws<ArgumentException>(() => MutationIdentityPolicy.ValidateTarget(false, true, @"C:\Projects\Motor\Motor.ap14",
            "CreateProject", key, "", @"C:\Projects", "Motor", _ => throw new InvalidOperationException()));
        Assert.False(TiaMcp.Shared.SessionBehavior.IsLeaseReserved(TiaMcp.Shared.SessionBehavior.LeaseReservedBy(1, key)));
    }

    [Theory]
    [InlineData("14", "14")]
    [InlineData("15_1", "15_1")]
    [InlineData("14sp1", "14")]
    [InlineData("15.1", "15_1")]
    public void PathBuilderAlsoAcceptsProjectSuffixes(string input, string suffix)
        => Assert.Equal(@"C:\Projects\Motor\Motor.ap" + suffix, TiaMcp.Logic.Generation.GenerationProjectPath.CreationFile(input, @"C:\Projects", "Motor"));

    [Theory]
    [InlineData("15")]
    [InlineData("21.1")]
    [InlineData("14SP1")]
    [InlineData(" 20")]
    public void PathBuilderRejectsUnknownKeysAndSuffixes(string key)
        => Assert.Throws<ArgumentException>(() => TiaMcp.Logic.Generation.GenerationProjectPath.CreationFile(key, @"C:\Projects", "Motor"));

    [Fact]
    public void SplitMtaMinorVersionUsesItsOwnIdentityWithoutJoiningTheCatalog()
    {
        var sample = new TiaRelease("21.1", "V21.1", 21, "21_1", "21.1", "21.1.0.0", true, "Siemens.Engineering.Base", "29bfe5fdf4ba5d3b",
            "Portal V21_1", "V21.1", "sample/V21.1/net48", "v21.1", ApartmentState.MTA);
        var descriptor = new TiaVersionDescriptor(sample);
        Assert.True(sample.SplitAssemblies);
        Assert.Equal("21.1.0.0", descriptor.ApiVersion);
        Assert.Equal("V21.1", descriptor.ApiFolder);
        Assert.Equal("Portal V21_1", descriptor.InstallFolder);
        Assert.Equal("Siemens.Engineering.Base.dll", descriptor.ApiAssembly);
        Assert.Equal(ApartmentState.MTA, descriptor.OwnerApartment);
        Assert.True(descriptor.MatchesApiAssembly(sample.CoreAssemblyIdentity));
        Assert.False(descriptor.MatchesApiAssembly(OpennessAssemblyNames.V21Core));
        Assert.False(TiaVersionCatalog.Get("21").MatchesApiAssembly(sample.CoreAssemblyIdentity));
        Assert.Equal("Siemens.Engineering.Step7, Version=21.1.0.0, Culture=neutral, PublicKeyToken=29bfe5fdf4ba5d3b",
            OpennessAssemblyNames.Sibling(sample.CoreAssemblyIdentity, "Siemens.Engineering.Step7").FullName);
        Assert.Throws<ArgumentException>(() => TiaVersionCatalog.FromApiVersion("21.1.0.0"));
        Assert.Null(TiaRelease.Find("21.1"));
        Assert.DoesNotContain("21.1", ReleaseRange.All);
    }

    [Theory]
    [InlineData("14sp1", 14, "V14 SP1", "14.0.1.0", "14", ApartmentState.STA)]
    [InlineData("15.1", 15, "V15.1", "15.1.0.0", "15_1", ApartmentState.STA)]
    [InlineData("16", 16, "V16", "16.0.0.0", "16", ApartmentState.STA)]
    [InlineData("17", 17, "V17", "17.0.0.0", "17", ApartmentState.STA)]
    [InlineData("18", 18, "V18", "18.0.0.0", "18", ApartmentState.STA)]
    [InlineData("19", 19, "V19", "19.0.0.0", "19", ApartmentState.STA)]
    [InlineData("20", 20, "V20", "20.0.0.0", "20", ApartmentState.MTA)]
    [InlineData("21", 21, "V21", "21.0.0.0", "21", ApartmentState.MTA)]
    public void RegisteredIdentitiesAreExact(string key, int major, string label, string api, string suffix, ApartmentState apartment)
    {
        var descriptor = TiaVersionCatalog.Get(key);
        var row = TiaRelease.Get(key);
        Assert.Same(row, descriptor.Release);
        Assert.Same(descriptor, TiaVersionCatalog.FromApiVersion(api));
        Assert.Equal("v" + key, descriptor.RuntimeDirectory);
        Assert.Equal(label, descriptor.DisplayName);
        Assert.Equal(label, descriptor.ApiFolder);
        Assert.Equal("Portal V" + suffix, descriptor.InstallFolder);
        Assert.Equal(major, descriptor.MajorVersion);
        Assert.Equal(api, descriptor.ApiVersion);
        Assert.Equal(apartment, descriptor.OwnerApartment);
        Assert.Equal(apartment, PlcLifecyclePolicy.OwnerApartment(key));
        Assert.Equal(suffix, PlcLifecyclePolicy.FileSuffix(key));
        Assert.Equal(major, TiaRelease.ParseMajor(key, System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(TiaMcp.Shared.SessionBehavior.IsLeaseReserved(TiaMcp.Shared.SessionBehavior.LeaseReservedBy(1, key)));
        MutationIdentityPolicy.ValidateTarget(false, true, @"C:\Projects\Motor\Motor.ap" + suffix, "CreateProject", key, "",
            @"C:\Projects", "Motor", _ => throw new InvalidOperationException());
        Assert.Equal(@"C:\Projects\Motor\Motor.ap" + suffix, TiaMcp.Logic.Generation.GenerationProjectPath.CreationFile(key, @"C:\Projects", "Motor"));
        var split = key == "21";
        var core = split ? "Siemens.Engineering.Base" : "Siemens.Engineering";
        var token = split ? "29bfe5fdf4ba5d3b" : "d29ec89bac048f84";
        Assert.Equal(split, row.SplitAssemblies);
        Assert.Equal(core + ".dll", descriptor.ApiAssembly);
        var identity = row.CoreAssemblyIdentity;
        Assert.Equal(core + ", Version=" + api + ", Culture=neutral, PublicKeyToken=" + token, identity.FullName);
        identity.Version = new Version(1, 2, 3, 4);
        Assert.Equal(new Version(api), row.CoreAssemblyIdentity.Version);
    }

    [Theory]
    [InlineData("14sp1", "TIA_V14SP1_PublicAPI/V14 SP1", false)]
    [InlineData("15.1", "TIA_V15.1_PublicAPI/V15.1", false)]
    [InlineData("16", "TIA_V16_PublicAPI/V16", false)]
    [InlineData("17", "TIA_V17_PublicAPI/V17", false)]
    [InlineData("18", "TIA_V18_PublicAPI/V18", false)]
    [InlineData("19", "TIA_V19_PublicAPI/V19", false)]
    [InlineData("20", "TIA_V20_PublicAPI/V20", false)]
    [InlineData("21", "TIA_V21_PublicAPI/V21/net48", true)]
    public void OnlyTheSplitReleaseRequestsTheSelectedSafetyIdentity(string key, string directory, bool split)
    {
        const string module = "Siemens.Engineering.Safety";
        var row = TiaRelease.Get(key);
        Assert.Equal(directory, row.PublicApiDirectory);
        Assert.Equal(split, row.SplitAssemblies);
        var requested = new List<System.Reflection.AssemblyName>();
        var reply = new HardwareAddressingReply();
        var actual = TiaMcp.Adapters.Native.Optional.OptionalAssemblyAdmission.Run(key, module, () => reply, name =>
        {
            requested.Add(name);
            return typeof(object).Assembly;
        });
        Assert.Same(reply, actual);
        Assert.Equal(split ? 1 : 0, requested.Count);
        if (split)
        {
            var identity = Assert.Single(requested);
            const string expected = "Siemens.Engineering.Safety, Version=21.0.0.0, Culture=neutral, PublicKeyToken=29bfe5fdf4ba5d3b";
            Assert.Equal("21", key);
            Assert.Equal(expected, OpennessAssemblyNames.Sibling(row.CoreAssemblyIdentity, module).FullName);
            Assert.Equal(expected, identity.FullName);
            Assert.Equal(new Version(21, 0, 0, 0), identity.Version);
            Assert.Equal("29BFE5FDF4BA5D3B", Convert.ToHexString(identity.GetPublicKeyToken()!));
        }
    }

    [Fact]
    public void CapabilityMajorParsingRetainsNumericFallbackWithoutRegisteringAKey()
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(22, TiaRelease.ParseMajor("22", culture));
        Assert.Equal(20, TiaRelease.ParseMajor(" 020 ", culture));
        Assert.Throws<FormatException>(() => TiaRelease.ParseMajor("21.1", culture));
        Assert.Throws<OverflowException>(() => TiaRelease.ParseMajor("2147483648", culture));
        Assert.Null(TiaRelease.Find("22"));
        Assert.Null(TiaRelease.Find(" 020 "));
    }

    [Fact]
    public void DirectoryLookupUsesTheExactApiFolderAndChecksUnreadableFolderAliases()
    {
        var root = Directory.CreateTempSubdirectory("release-lookup-");
        try
        {
            var descriptor = TiaVersionCatalog.Get("21");
            var native = root.CreateSubdirectory(Path.Combine("PublicAPI", "V21.1", "net48"));
            File.WriteAllBytes(Path.Combine(native.FullName, "Siemens.Engineering.Base.dll"), []);
            Assert.Null(descriptor.FindApiDirectory(root.FullName));
            var compatible = root.CreateSubdirectory(Path.Combine("PublicAPI", "V21", "net48"));
            File.WriteAllBytes(Path.Combine(compatible.FullName, "Siemens.Engineering.Base.dll"), []);
            Assert.Equal(compatible.FullName, descriptor.FindApiDirectory(root.FullName));
            Assert.Equal(compatible.FullName, descriptor.FindApiDirectory(Path.Combine(root.FullName, "PublicAPI")));
            Assert.Equal(compatible.FullName, descriptor.FindApiDirectory(compatible.FullName));
            var alias = root.CreateSubdirectory("V15_1");
            File.WriteAllBytes(Path.Combine(alias.FullName, "Siemens.Engineering.dll"), []);
            Assert.True(TiaVersionCatalog.Get("15.1").MatchesApiDirectory(alias.FullName));
            Assert.False(TiaVersionCatalog.Get("16").MatchesApiDirectory(alias.FullName));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void AllMatchesVersionCatalogInOrder()
        => Assert.Equal(TiaVersionCatalog.All.Select(release => release.Key), ReleaseRange.All);

    [Fact]
    public void DisplayNameMatchesVersionCatalogForEveryRelease()
    {
        Assert.Equal(8, TiaVersionCatalog.All.Count());
        foreach (var release in TiaVersionCatalog.All)
            Assert.Equal(release.DisplayName, ReleaseRange.DisplayName(release.Key));
    }

    [Theory]
    [InlineData("14sp1", "V14 SP1")]
    [InlineData("15.1", "V15.1")]
    [InlineData("16", "V16")]
    [InlineData("21", "V21")]
    [InlineData("99", "99")]
    [InlineData("V21", "V21")]
    [InlineData("14SP1", "14SP1")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void DisplayNameKeepsUnknownKeysAndNull(string? key, string? expected)
        => Assert.Equal(expected, ReleaseRange.DisplayName(key));

    [Fact]
    public void AllReturnsIndependentCopies()
    {
        var first = ReleaseRange.All;
        first[0] = "changed";
        Assert.Equal("14sp1", ReleaseRange.All[0]);
    }

    [Fact]
    public void Before_excludes_the_boundary_and_preserves_service_pack_keys()
        => Assert.Equal(new[] { "14sp1", "15.1" }, ReleaseRange.Before(16));

    [Theory]
    [InlineData("14sp1")][InlineData("15.1")][InlineData("16")]
    public void Early_releases_refuse_the_SiVArc_definition_subsystem(string release)
        => Assert.Contains("require V21", OptionalEngineeringCapabilities.SivarcBlockDefinitionProblem(release));

    [Fact]
    public void SinceIncludesEveryReleaseFromFirst()
        => Assert.Equal(new[] { "19", "20", "21" }, ReleaseRange.Since("19"));

    [Fact]
    public void BetweenIncludesBothEndpoints()
        => Assert.Equal(new[] { "17", "18", "19", "20" }, ReleaseRange.Between("17", "20"));

    [Theory]
    [InlineData("22", "21")]
    [InlineData("20", "22")]
    [InlineData("20", "17")]
    public void BetweenRejectsUnknownOrReversedEndpoints(string first, string last)
        => Assert.Throws<ArgumentException>(() => ReleaseRange.Between(first, last));

    [Fact]
    public void SinceRejectsUnknownRelease()
        => Assert.Contains("22", Assert.Throws<ArgumentException>(() => ReleaseRange.Since("22")).Message);
}
