using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class GeneralSchemaTests
{
    [Fact]
    public void JsonRoundTripsAndEmptyGroupsStayValid()
    {
        var profile = ProvisioningProfileSerializer.Parse("""{"schemaVersion":2}""").Value!;
        Assert.Null(profile.System.Explorer);
        Assert.Null(profile.System.Dns);

        profile.System.Explorer = new() { ShowHiddenFiles = true };
        profile.System.PowerPlan = PowerPlan.PowerSaver;
        profile.System.Dns = new() { Preset = DnsPreset.Custom, Primary = "10.0.0.1" };
        profile.System.PowerShellExecutionPolicy = PowerShellPolicy.RemoteSigned;
        var read = ProvisioningProfileSerializer.Parse(ProvisioningProfileSerializer.Serialize(profile)).Value!;

        Assert.True(read.System.Explorer!.ShowHiddenFiles);
        Assert.Equal(PowerPlan.PowerSaver, read.System.PowerPlan);
        Assert.Equal("10.0.0.1", read.System.Dns!.Primary);
    }

    [Fact]
    public void NullGroupsFromJsonBecomeEmptyGroups()
    {
        var profile = ProvisioningProfileSerializer.Parse("""{"schemaVersion":2,"appearance":null,"system":null,"software":null}""").Value!;

        Assert.NotNull(profile.Appearance);
        Assert.NotNull(profile.System);
        Assert.Empty(profile.Software.Packages);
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
            SchemaVersion = 2,
            System = new() { Dns = new() { Preset = DnsPreset.Custom, Primary = address } },
        };

        Assert.Equal(valid, ProvisioningProfileValidator.Validate(profile).Count == 0);
    }
}
