using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Providers.Provisioning.Profile.Tests;

public sealed class DeviceSettingsTests
{
    [Theory]
    [InlineData("PC-SALA-01", true)]
    [InlineData("12345", false)]
    [InlineData("-pc", false)]
    [InlineData("pc'; calc", false)]
    [InlineData("nome-grande-demais-1", false)]
    public void ComputerNameRules(string name, bool valid) =>
        Assert.Equal(valid, MachineSettingsApplier.IsComputerName(name));

    [Fact]
    public void ProfileWithDeviceSettingsRoundTripsAndRejectsBadValues()
    {
        var parsed = ProvisioningProfileSerializer.Parse(
            """{"schemaVersion":3,"system":{"computerName":"PC-01","powerTimeouts":{"displayOnAc":10,"sleepOnAc":0},"clock":{"automaticTime":true},"oem":{"manufacturer":"ACME"}}}""");
        var bad = ProvisioningProfileSerializer.Parse(
            """{"schemaVersion":3,"system":{"powerTimeouts":{"displayOnAc":-1}}}""");

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal(0, parsed.Value!.System.PowerTimeouts!.SleepOnAc);
        Assert.False(bad.IsSuccess);
    }
}
