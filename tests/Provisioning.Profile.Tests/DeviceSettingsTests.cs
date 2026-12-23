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
            """{"schemaVersion":2,"system":{"computerName":"PC-01","powerTimeouts":{"displayOnAc":10,"sleepOnAc":0},"clock":{"automaticTime":true},"oem":{"manufacturer":"ACME"},"tempCleanup":{"userTemp":true}}}""");
        var bad = ProvisioningProfileSerializer.Parse(
            """{"schemaVersion":2,"system":{"powerTimeouts":{"displayOnAc":-1},"tempCleanup":{"userTemp":true,"minimumAgeDays":0}}}""");

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal(0, parsed.Value!.System.PowerTimeouts!.SleepOnAc);
        Assert.False(bad.IsSuccess);
    }

    [Fact]
    public async Task CleanupRemovesOnlyOldFiles()
    {
        var folder = Directory.CreateTempSubdirectory("wp-cleanup-");
        try
        {
            var old = Path.Combine(folder.FullName, "old.tmp");
            var recent = Path.Combine(folder.FullName, "recent.tmp");
            File.WriteAllText(old, "x");
            File.WriteAllText(recent, "x");
            var past = DateTime.UtcNow.AddDays(-30);
            File.SetCreationTimeUtc(old, past);
            File.SetLastWriteTimeUtc(old, past);

            var result = await new TempCleanupApplier(folder.FullName, folder.FullName)
                .ApplyAsync(new TempCleanupSection { UserTemp = true });

            Assert.True(result.IsSuccess);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
