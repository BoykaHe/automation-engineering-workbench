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
}
