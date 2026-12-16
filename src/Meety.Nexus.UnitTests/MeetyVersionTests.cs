using Meety.Nexus.Server.Meetings;

namespace Meety.Nexus.UnitTests;

public sealed class MeetyVersionTests
{
    [Theory]
    [InlineData("0.3.2", true)]
    [InlineData("0.3.10-dev", true)]
    [InlineData("0.4.0-dev", false)]
    [InlineData("0.4.0", false)]
    [InlineData("0.10.0+abc", false)]
    [InlineData("1.0.0", false)]
    [InlineData("unknown", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsTooOld_ComparesNumbers_AndClaimsNothingElse(string? version, bool expected) =>
        Assert.Equal(expected, MeetyVersion.IsTooOld(version));
}
