using Xunit;

namespace TiaOpenness.Core.Tests;

public class ReleaseSelectionTests
{
    [Theory]
    [InlineData("14.0.1.0", "21", "14sp1")]
    [InlineData("15.1.0.0,19.0.0.0,16.0.0.0", "21", "19")]
    [InlineData("20.0.0.0,21.0.0.0", "19", "21")]
    [InlineData("", "16,19,17", "19")]
    // V21.1 is not verified on a real machine: it is selected only when nothing verified is installed or bundled (ADR 0060).
    [InlineData("21.1.0.0,21.0.0.0", "21.1", "21")]
    [InlineData("21.1.0.0,14.0.1.0", "21", "14sp1")]
    [InlineData("21.1.0.0", "21", "21.1")]
    [InlineData("", "21.1,21", "21")]
    [InlineData("", "21.1", "21.1")]
    [InlineData("unsupported", "14sp1,15.1", "15.1")]
    public void Default_uses_newest_installed_identity_then_newest_bundled_release(string installed, string bundled, string expected)
        => Assert.Equal(expected, TiaOpenness.Core.Environment.WorkbenchReleaseSelection.Select(installed.Split(','), bundled.Split(',')));

    [Theory]
    [InlineData("", "16", true, "16")]
    [InlineData("21.1", "21", false, "21.1")]
    [InlineData("21.1", "21.1", true, "21.1")]
    [InlineData("17,19", "19", true, "19")]
    [InlineData("17,19", "21", false, "19")]
    [InlineData("14sp1,21.1", "21", false, "14sp1")]
    public void Only_an_installed_release_can_be_used_unless_none_was_found(string installed, string saved, bool allowed, string used)
    {
        var releases = new TiaOpenness.Core.Environment.InstalledReleases(installed.Split(',', System.StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal((allowed, used), (releases.CanSelect(saved), releases.Resolve(saved)));
    }

    // Every installation also ships the APIs of older releases, and V21.1 the V21 compatibility API; none of them makes another release.
    [Theory]
    [InlineData("Portal V17", "V15.1,V16,V17", "17")]
    [InlineData("Portal V21.1", "V21/net48,V21.1/net48", "21.1")]
    [InlineData("Portal V14", "V14 SP1", "14sp1")]
    [InlineData("Portal V21", "V21/net48", "21")]
    [InlineData("TIA", "V18,V19", "19")]
    [InlineData("Portal V20", "", null)]
    public void A_folder_holds_the_release_it_is_installed_for(string folder, string apis, string? expected)
    {
        string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "held " + System.Guid.NewGuid().ToString("N"));
        string install = System.IO.Path.Combine(root, folder);
        try
        {
            System.IO.Directory.CreateDirectory(install);
            foreach (string api in apis.Split(',', System.StringSplitOptions.RemoveEmptyEntries))
            {
                string directory = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(install, "PublicAPI", api)).FullName;
                System.IO.File.WriteAllText(System.IO.Path.Combine(directory,
                    api.EndsWith("net48", System.StringComparison.Ordinal) ? "Siemens.Engineering.Base.dll" : "Siemens.Engineering.dll"), "fixture");
            }
            Assert.Equal(expected, TiaOpenness.Core.Environment.InstalledReleases.HeldBy(install));
        }
        finally { System.IO.Directory.Delete(root, true); }
    }
}
