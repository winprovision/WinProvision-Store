using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class MachineSettingsTests
{
    private static UnattendPlan Full() => new()
    {
        System = new()
        {
            PowerPlan = UnattendPowerPlan.HighPerformance,
            PowerTimeouts = new() { DisplayOnAc = 0, SleepOnBattery = 30 },
            Dns = new() { Preset = UnattendDnsPreset.Custom, Primary = "10.0.0.1" },
            AutomaticTime = true,
            AutomaticTimeZone = true,
            Oem = new() { Manufacturer = "Fulano\u2019s PCs", SupportUrl = "https://example.com" },
        },
    };

    [Fact]
    public void WritesOnlyWhatThePlanDefines()
    {
        var script = Files(Build(Full()))["Specialize.ps1"];

        Assert.Contains("powercfg.exe /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c;", script);
        Assert.Contains("powercfg.exe /change monitor-timeout-ac 0;", script);
        Assert.Contains("powercfg.exe /change standby-timeout-dc 30;", script);
        Assert.DoesNotContain("monitor-timeout-dc", script);
        Assert.Contains("-ServerAddresses '10.0.0.1';", script);
        Assert.Contains("'W32Time'", script);
        Assert.Contains("tzautoupdate", script);
        Assert.Contains("-Name 'Manufacturer' -Value 'Fulano\u2019\u2019s PCs';", script);
        Assert.DoesNotContain("'Model'", script);

        var clean = UnattendXmlBuilder.Build(new UnattendPlan());
        foreach (var text in new[] { "powercfg", "DnsClientServerAddress", "W32Time", "tzautoupdate", "OEMInformation" })
            Assert.DoesNotContain(text, clean);
    }

    [Fact]
    public void SurvivesImport()
    {
        var xml = UnattendXmlBuilder.Build(Full());
        var imported = UnattendXmlImporter.Import(xml);

        Assert.Empty(imported.Warnings);
        Assert.Equal(xml, UnattendXmlBuilder.Build(imported.Plan));
    }

    [Fact]
    public void WritesTheUserAppearance()
    {
        var plan = new UnattendPlan { Appearance = new() { AccentColor = "#0078D4", DisableTransparency = true, ShowClockSeconds = true, AutoHideTaskbar = true } };
        var files = Files(Build(plan));

        Assert.Contains("/v AccentColorMenu /t REG_DWORD /d 4292114432 /f;", files["UserOnce.ps1"]);
        Assert.Contains("/v ColorizationColor /t REG_DWORD /d 3288365268 /f;", files["UserOnce.ps1"]);
        Assert.Contains("EnableTransparency /t REG_DWORD /d 0", files["UserOnce.ps1"]);
        Assert.Contains("SHAppBarMessage(10, [ref] $data)", files["UserOnce.ps1"]);
        Assert.Contains("ShowSecondsInSystemClock", files["DefaultUser.ps1"]);
        Assert.Equal(UnattendXmlBuilder.Build(plan), UnattendXmlBuilder.Build(UnattendXmlImporter.Import(UnattendXmlBuilder.Build(plan)).Plan));

        var error = Assert.Single(UnattendValidator.Validate(new UnattendPlan { Appearance = new() { AccentColor = "blue" } }).Errors);
        Assert.Equal("appearance.accentColor", error.Code);
    }

    [Theory]
    [InlineData("system.powerTimeouts")]
    [InlineData("system.dns")]
    [InlineData("system.oem")]
    public void RejectsBadValues(string code)
    {
        var system = code switch
        {
            "system.powerTimeouts" => new UnattendSystemSection { PowerTimeouts = new() { DisplayOnAc = 1441 } },
            "system.dns" => new UnattendSystemSection { Dns = new() { Preset = UnattendDnsPreset.Custom, Primary = "1.1.1" } },
            _ => new UnattendSystemSection { Oem = new() { Model = "a\nb" } },
        };

        var error = Assert.Single(UnattendValidator.Validate(new UnattendPlan { System = system }).Errors);

        Assert.Equal(code, error.Code);
        Assert.Equal(UnattendSection.System, error.Section);
    }
}
