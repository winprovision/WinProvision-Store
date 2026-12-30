using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

/// <summary>Programas e Office saíram do perfil: são da coleção de pacotes e do <c>office.xml</c>.</summary>
public sealed class SoftwareRemovedTests
{
    [Theory]
    [InlineData("""{"packages":[{"provider":"winget","id":"Git.Git"}]}""")]
    [InlineData("""{"office":{"productId":"O365ProPlusRetail"}}""")]
    public void ProfileThatStillInstallsIsRejected(string software)
    {
        var parsed = ProvisioningProfileSerializer.Parse("{\"schemaVersion\":2,\"software\":" + software + "}");

        Assert.False(parsed.IsSuccess);
        Assert.Contains("collection apply", parsed.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"packages":[]}""")]
    [InlineData("null")]
    public void EmptySoftwareFromAnOlderProfileIsDropped(string software)
    {
        var parsed = ProvisioningProfileSerializer.Parse("{\"schemaVersion\":2,\"software\":" + software + "}");

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.DoesNotContain("software", ProvisioningProfileSerializer.Serialize(parsed.Value!), StringComparison.Ordinal);
    }
}
