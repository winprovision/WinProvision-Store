using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class ProfileSettingsTests
{
    private static ProvisioningProfile Profile() => new()
    {
        SchemaVersion = ProvisioningProfile.CurrentSchemaVersion,
        Appearance = new()
        {
            Theme = new() { AppsMode = ThemeMode.Light, SystemMode = ThemeMode.Dark, EnableTransparency = false },
            Taskbar = new() { Alignment = TaskbarAlignment.Left, Search = TaskbarSearch.IconAndLabel, ShowWidgets = false },
            Wallpaper = new() { Mode = WallpaperMode.Single, Items = [new() { RelativePath = "wallpapers/a.jpg" }] },
        },
        System = new()
        {
            ComputerName = "PC-SALA",
            LongPaths = true,
            PowerPlan = PowerPlan.HighPerformance,
            Dns = new() { Preset = DnsPreset.Quad9 },
            NetworkDrives = [new() { Letter = "Z:", Path = @"\\servidor\dados" }],
        },
        Software = new() { Packages = [new() { Provider = "winget", Id = "7zip.7zip" }] },
    };

    [Fact]
    public void MovesSettingsIntoThePlanAndLeavesOnlySoftware()
    {
        var plan = UnattendProfileSettings.Apply(new UnattendPlan(), Profile());
        var rest = UnattendProfileSettings.SoftwareOnly(Profile());

        Assert.Equal("PC-SALA", plan.General.ComputerName);
        Assert.Equal(UnattendTheme.Light, plan.Appearance.Theme);
        Assert.Equal(UnattendTheme.Dark, plan.Appearance.SystemTheme);
        Assert.True(plan.Appearance.DisableTransparency);
        Assert.True(plan.Appearance.LeftTaskbar);
        Assert.Equal(UnattendSearchMode.Label, plan.Appearance.TaskbarSearch);
        Assert.True(plan.Appearance.DisableWidgets);
        Assert.Equal(["wallpapers/a.jpg"], plan.Appearance.Wallpaper.Files);
        Assert.Contains("EnableLongPaths", plan.System.Tweaks);
        Assert.Equal(UnattendPowerPlan.HighPerformance, plan.System.PowerPlan);
        Assert.Equal(UnattendDnsPreset.Quad9, plan.System.Dns.Preset);
        Assert.Single(plan.System.NetworkDrives);
        Assert.Empty(UnattendValidator.Validate(plan).Errors);

        Assert.Null(rest.Appearance.Theme);
        Assert.Null(rest.Appearance.Wallpaper);
        Assert.Null(rest.System.PowerPlan);
        Assert.Single(rest.Software.Packages);
    }

    [Fact]
    public void TheMediaCarriesOnlySoftwareInTheProfile()
    {
        var folder = Directory.CreateTempSubdirectory("media-profile-");
        try
        {
            var image = Path.Combine(folder.FullName, "a.jpg");
            File.WriteAllBytes(image, [1]);
            var target = Path.Combine(folder.FullName, "out");

            UnattendMediaBundleBuilder.Export(new UnattendMediaBundleOptions
            {
                Plan = new UnattendPlan(),
                TargetDirectory = target,
                ProfileJsonBytes = System.Text.Encoding.UTF8.GetBytes(ProvisioningProfileSerializer.Serialize(Profile())),
                ProfileAssets = [new(image, "wallpapers/a.jpg")],
            });

            var written = ProvisioningProfileSerializer.Parse(File.ReadAllText(Path.Combine(target, "WinProvision", "winprovision-profile.json"))).Value!;
            Assert.Null(written.Appearance.Wallpaper);
            Assert.Null(written.System.PowerPlan);
            Assert.Single(written.Software.Packages);
            var xml = File.ReadAllText(Path.Combine(target, "autounattend.xml"));
            Assert.Contains("Wallpaper.ps1", xml);
            Assert.Contains("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", xml);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void WinPeAnswerFileTakesTheSettingsOfTheOpenProfile()
    {
        var service = new WinPeProvisioningAnswerFileService("plan.dat", new NoProtection()) { CurrentProfile = Profile };

        var result = service.BuildFromPlanJson("{}");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Contains("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", System.Text.Encoding.UTF8.GetString(result.Value!));
    }

    private sealed class NoProtection : WinProvision.Contracts.Security.IDataProtector
    {
        public WinProvision.Contracts.Operations.OperationResult<byte[]> Protect(byte[] plainBytes) =>
            WinProvision.Contracts.Operations.OperationResults.Ok(plainBytes);

        public WinProvision.Contracts.Operations.OperationResult<byte[]> Unprotect(byte[] protectedBytes) =>
            WinProvision.Contracts.Operations.OperationResults.Ok(protectedBytes);
    }

    [Fact]
    public void AnEmptyProfileKeepsThePlan()
    {
        var plan = UnattendPresets.All[0].Create();

        var result = UnattendProfileSettings.Apply(plan, new ProvisioningProfile());

        Assert.Equal(UnattendXmlBuilder.Build(plan), UnattendXmlBuilder.Build(result));
    }
}
