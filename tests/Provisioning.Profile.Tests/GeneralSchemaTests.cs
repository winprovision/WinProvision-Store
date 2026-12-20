using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class GeneralSchemaTests
{
    [Fact]
    public void JsonRoundTripsAndOldProfilesStayValid()
    {
        var profile = ProvisioningProfileSerializer.Parse("""{"schemaVersion":1}""").Value!;
        Assert.Null(profile.Explorer);
        Assert.Null(profile.System);

        profile.Explorer = new() { ShowHiddenFiles = true, PowerPlan = PowerPlan.PowerSaver };
        profile.System = new() { DnsPreset = DnsPreset.Custom, DnsPrimary = "10.0.0.1", PowerShellExecutionPolicy = PowerShellPolicy.RemoteSigned };
        var read = ProvisioningProfileSerializer.Parse(ProvisioningProfileSerializer.Serialize(profile)).Value!;

        Assert.True(read.Explorer!.ShowHiddenFiles);
        Assert.Equal(PowerPlan.PowerSaver, read.Explorer.PowerPlan);
        Assert.Equal("10.0.0.1", read.System!.DnsPrimary);
    }

    [Theory]
    [InlineData("1.1.1.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("1", false)]
    [InlineData("300.1.1.1", false)]
    [InlineData("1.1.1.1';calc", false)]
    [InlineData("fe80::1%12", false)]
    [InlineData(null, false)]
    public void CustomDnsRequiresRealAddresses(string? address, bool valid)
    {
        var profile = new ProvisioningProfile
        {
            SchemaVersion = 1,
            System = new() { DnsPreset = DnsPreset.Custom, DnsPrimary = address },
        };

        Assert.Equal(valid, ProvisioningProfileValidator.Validate(profile).Count == 0);
    }
}
