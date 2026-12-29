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

    [Fact]
    public void WritesVariablesAssociationsAndDrives()
    {
        var plan = new UnattendPlan
        {
            System = new()
            {
                EnvironmentVariables = [new("TOOLS", @"C:\Tools", true), new("EDITOR", "note'pad")],
                FileAssociations = [new(".txt", "txtfile")],
                NetworkDrives = [new("z:", @"\\servidor\dados\", "Dados")],
            },
        };
        var xml = UnattendXmlBuilder.Build(plan);
        var files = Files(Build(plan));

        Assert.Contains("SetEnvironmentVariable('TOOLS', 'C:\\Tools', 'Machine');", files["Specialize.ps1"]);
        Assert.Contains("SetEnvironmentVariable('EDITOR', 'note''pad', 'User');", files["UserOnce.ps1"]);
        Assert.Contains("/Import-DefaultAppAssociations:", files["Specialize.ps1"]);
        Assert.Contains("Identifier=\".txt\" ProgId=\"txtfile\"", files["DefaultAssociations.xml"]);
        Assert.Contains(@"HKU\DefaultUser\Network\Z' -Name 'RemotePath' -Type 'String' -Value '\\servidor\dados';", files["DefaultUser.ps1"]);
        Assert.Contains("##servidor#dados", files["DefaultUser.ps1"]);
        Assert.Equal(xml, UnattendXmlBuilder.Build(UnattendXmlImporter.Import(xml).Plan));
    }

    [Fact]
    public void ConfiguresTheTerminalAtFirstLogon()
    {
        var plan = new UnattendPlan { System = new() { Terminal = new() { DefaultProfile = "Cmd", FontSize = 14 } } };
        var files = Files(Build(plan));

        Assert.Contains("TerminalSettings.ps1", files["FirstLogon.ps1"]);
        Assert.Contains("\"fontSize\":14", files["TerminalSettings.json"]);
        Assert.Contains("Register-ScheduledTask", files["TerminalSettings.ps1"]);
        Assert.DoesNotContain("TerminalSettings", UnattendXmlBuilder.Build(new UnattendPlan()));

        var bad = new UnattendPlan { System = new() { Terminal = new() { FontSize = 7 } } };
        Assert.Equal("system.terminal", Assert.Single(UnattendValidator.Validate(bad).Errors).Code);
    }

    [Fact]
    public async Task TheTerminalScriptAcceptsCommentsInTheSettingsFile()
    {
        var folder = Directory.CreateTempSubdirectory("wp-terminal-");
        try
        {
            var files = Files(Build(new UnattendPlan { System = new() { Terminal = new() { FontSize = 14 } } }));
            foreach (var name in new[] { "TerminalSettings.ps1", "TerminalSettings.json" })
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, name), files[name]);
            var state = Directory.CreateDirectory(Path.Combine(folder.FullName, "Packages", "Microsoft.WindowsTerminal_8wekyb3d8bbwe", "LocalState"));
            var settings = Path.Combine(state.FullName, "settings.json");
            const string original = """
                // comentário de linha
                {
                    /* comentário
                       de bloco */
                    "$schema": "https://aka.ms/terminal-profiles-schema", // no fim da linha
                    "copyOnSelect": true
                }
                """;
            await File.WriteAllTextAsync(settings, original);

            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(folder.FullName, "TerminalSettings.ps1")]) { CreateNoWindow = true };
            start.Environment["LOCALAPPDATA"] = folder.FullName;
            using var process = System.Diagnostics.Process.Start(start)!;
            await process.WaitForExitAsync();

            using var result = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(settings));
            var root = result.RootElement;
            Assert.Equal("https://aka.ms/terminal-profiles-schema", root.GetProperty("$schema").GetString());
            Assert.True(root.GetProperty("copyOnSelect").GetBoolean());
            Assert.Equal(14, root.GetProperty("profiles").GetProperty("defaults").GetProperty("font").GetProperty("size").GetInt32());
            Assert.Equal(original, await File.ReadAllTextAsync(settings + ".bak"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("system.environment")]
    [InlineData("system.associations")]
    [InlineData("system.drives")]
    public void RejectsBadUserResources(string code)
    {
        var system = code switch
        {
            "system.environment" => new UnattendSystemSection { EnvironmentVariables = [new("A=B", "x")] },
            "system.associations" => new UnattendSystemSection { FileAssociations = [new("txt", "txtfile")] },
            _ => new UnattendSystemSection { NetworkDrives = [new("C:", @"\\servidor\dados")] },
        };

        var error = Assert.Single(UnattendValidator.Validate(new UnattendPlan { System = system }).Errors);

        Assert.Equal(code, error.Code);
    }

    [Fact]
    public void AppliesWallpapersFromTheMedia()
    {
        var plan = new UnattendPlan { Appearance = new() { Wallpaper = new() { Files = ["wallpapers/a.jpg"], Fit = UnattendWallpaperFit.Fit } } };
        var files = Files(Build(plan));

        Assert.Contains("Wallpaper.ps1", files["FirstLogon.ps1"]);
        Assert.Contains("\"style\":\"6\"", files["Wallpaper.json"]);
        Assert.Contains("\"position\":3", files["Wallpaper.json"]);
        Assert.DoesNotContain("Wallpaper.ps1", UnattendXmlBuilder.Build(new UnattendPlan()));

        var bad = new UnattendPlan { Appearance = new() { Wallpaper = new() { Files = [@"..\a.jpg"] } } };
        Assert.Equal("appearance.wallpaper", Assert.Single(UnattendValidator.Validate(bad).Errors).Code);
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
