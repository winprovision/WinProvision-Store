using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinProvision.Contracts.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

/// <summary>Ajustes que antes só o autounattend.xml fazia: Iniciar, barra, ícones, efeitos, teclado, isolamento de núcleo.</summary>
public sealed partial class ProfileChangesTests
{
    private const string Appearance =
        "\"taskbar\":{\"showEndTask\":true},\"startMenu\":{\"removePins\":true,\"folders\":[\"Settings\",\"Downloads\"]},"
        + "\"desktopIcons\":[\"ThisPC\"],\"visualEffects\":{\"mode\":\"Custom\",\"effects\":[\"FontSmoothing\"]}";

    private const string System =
        "\"explorer\":{\"showHiddenFiles\":true,\"showProtectedFiles\":true},\"disableBingResults\":true,\"disableCoreIsolation\":true,"
        + "\"keyboard\":{\"numLock\":\"On\",\"capsLock\":\"Disabled\",\"stickyKeys\":{\"mode\":\"Custom\",\"flags\":[\"HotKeyActive\"]}}";

    private static readonly string[] Steps =
    [
        "startPins", "startFolders", "desktopIcons", "visualEffects", "bingResults", "lockKeys", "stickyKeys",
        "coreIsolation",
    ];

    private static string Json(string system = "", string appearance = "") =>
        $$$"""{"schemaVersion":3,"appearance":{ {{{appearance}}} },"system":{ {{{system}}} }}""";

    [Theory]
    [InlineData("""{"desktopIcons":["Nada"]}""", "{}")]
    [InlineData("""{"startMenu":{"folders":["Nada"]}}""", "{}")]
    [InlineData("""{"visualEffects":{"mode":"Custom","effects":["Nada"]}}""", "{}")]
    [InlineData("{}", """{"keyboard":{"stickyKeys":{"mode":"Custom","flags":["Nada"]}}}""")]
    [InlineData("{}", """{"keyboard":{"numLock":7}}""")]
    public void InvalidSettingsAreRejected(string appearance, string system) => Assert.False(
        ProvisioningProfileSerializer.Parse($$"""{"schemaVersion":3,"appearance":{{appearance}},"system":{{system}}}""").IsSuccess);

    [Fact]
    public async Task EveryNewSettingIsAStep()
    {
        using var harness = new RunnerTests.Harness();

        var report = await harness.RunAsync(Json(System, Appearance));

        Assert.True(report.Succeeded, string.Join(" ", report.Steps.Where(s => s.Status == ProvisioningStepStatus.Failed).Select(s => s.Message)));
        foreach (var name in Steps)
            Assert.Single(report.Steps, s => s.Name == name);
        Assert.True(report.Steps.Single(s => s.Name == "coreIsolation").NeedsReboot);

        const string advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        Assert.Equal(1, harness.Registry.Get(advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask"));
        Assert.Equal(1, harness.Registry.Get(advanced, "ShowSuperHidden"));
        const string icons = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
        Assert.Equal(0, harness.Registry.Get(icons, "{20d04fe0-3aea-1069-a2d8-08002b30309d}"));
        Assert.Equal(1, harness.Registry.Get(icons, "{645ff040-5081-101b-9f08-00aa002f954e}"));
        // Disponível, com confirmação e atalho ativo.
        Assert.Equal("14", harness.Registry.Get(@"Control Panel\Accessibility\StickyKeys", "Flags"));
        var scripts = string.Join('\n', harness.Scripts);
        Assert.Contains("ConfigureStartPins", scripts, StringComparison.Ordinal);
        Assert.Contains("VisiblePlaces", scripts, StringComparison.Ordinal);
        Assert.Contains("EnableVirtualizationBasedSecurity", scripts, StringComparison.Ordinal);
        Assert.Contains("Scancode Map", scripts, StringComparison.Ordinal);
        Assert.Contains("[WpEffects]::Param(75, $true)", scripts, StringComparison.Ordinal);
        Assert.Contains("[WpEffects]::Value(4163, $false)", scripts, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WindowsTenSkipsWhatItDoesNotHave()
    {
        using var harness = new RunnerTests.Harness();
        harness.Registry.SetString(RegistryHive.LocalMachine, WindowsChangesApplier.EditionKey, "CurrentBuildNumber", "19045");

        var report = await harness.RunAsync(Json(appearance: "\"startMenu\":{\"removePins\":true,\"folders\":[]}"));

        Assert.All(report.Steps.Where(s => s.Name is "startPins" or "startFolders"), s => Assert.Contains("Windows 11", s.Message, StringComparison.Ordinal));
        Assert.Empty(harness.Runs);
    }

    [Fact]
    public async Task NewUsersReceiveTheUserSettings()
    {
        using var harness = new RunnerTests.Harness();

        var report = await harness.RunAsync(Json(System, Appearance), dryRun: true, applyToNewUsers: true);

        foreach (var name in (string[])["desktopIcons", "startFolders", "visualEffects", "bingResults", "lockKeys", "stickyKeys"])
            Assert.Single(report.Steps, s => s.Name == $"newUsers:{name}");
        Assert.DoesNotContain(report.Steps, s => s.Name is "newUsers:coreIsolation" or "newUsers:startPins");
    }

    [Fact]
    public async Task DisabledKeyClearsItsIndicatorAndOnlyOurScancodeMapsAreReplaced()
    {
        using var harness = new RunnerTests.Harness();

        await harness.RunAsync(Json("\"keyboard\":{\"capsLock\":\"Disabled\",\"numLock\":\"On\"}"));

        var scripts = string.Join('\n', harness.Scripts);
        Assert.Contains("-bnot [int64]3)) -bor 2", scripts, StringComparison.Ordinal);
        static string Map(params byte[] codes) => Convert.ToBase64String(WindowsCatalogs.DisabledKeysScancodeMap(codes));
        // O mapa que só desligava o Scroll Lock ganha o Caps Lock; o do Num Lock deixa de valer, porque agora ele fica ligado.
        Assert.Contains($"'{Map(0x46)}' = '{Map(0x3A, 0x46)}'", scripts, StringComparison.Ordinal);
        Assert.Contains($"'{Map(0x45)}' = '{Map(0x3A)}'", scripts, StringComparison.Ordinal);
        Assert.Contains($"$wanted = '{Map(0x3A)}'", scripts, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TurningAKeyBackOnReleasesItFromOurScancodeMap()
    {
        using var harness = new RunnerTests.Harness();

        await harness.RunAsync(Json("\"keyboard\":{\"capsLock\":\"On\"}"));

        var scripts = string.Join('\n', harness.Scripts);
        var map = Convert.ToBase64String(WindowsCatalogs.DisabledKeysScancodeMap([0x3A]));
        Assert.Contains($"'{map}' = ''", scripts, StringComparison.Ordinal);
        Assert.Contains("Remove-ItemProperty -LiteralPath $key -Name 'Scancode Map'", scripts, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnWindowsTenNewUsersDoNotGetWhatOnlyWindowsElevenHas()
    {
        using var harness = new RunnerTests.Harness();
        harness.Registry.SetString(RegistryHive.LocalMachine, WindowsChangesApplier.EditionKey, "CurrentBuildNumber", "19045");

        var report = await harness.RunAsync(Json(appearance: "\"startMenu\":{\"folders\":[\"Settings\"]}"), applyToNewUsers: true);

        var step = report.Steps.Single(s => s.Name == "newUsers:startFolders");
        Assert.True(step.Warning);
        Assert.Contains("Windows 11", step.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(harness.Scripts, s => s.Contains("VisiblePlaces", StringComparison.Ordinal));
    }

    /// <summary>Só o parser do Windows PowerShell: nada é executado.</summary>
    [Fact]
    public async Task GeneratedScriptsAreValidPowerShell()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = new List<string>();
        harness.OnScript = bootstrap =>
        {
            var file = ScriptPath().Match(bootstrap);
            scripts.Add(file.Success ? File.ReadAllText(file.Groups[1].Value) : bootstrap);
            return new(0, "", "", false);
        };
        await harness.RunAsync(Json(System, Appearance), applyToNewUsers: true);
        // Os trechos do primeiro logon vão em base64 dentro do script.
        scripts.AddRange(scripts.ToList().SelectMany(script => Encoded().Matches(script)
            .Select(m => global::System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value))))
            .Where(text => text.StartsWith("try", StringComparison.Ordinal)));
        Assert.Contains(scripts, s => s.Contains("WpSticky", StringComparison.Ordinal));

        var folder = Directory.CreateTempSubdirectory("wp-parse-");
        try
        {
            for (var i = 0; i < scripts.Count; i++)
                File.WriteAllText(Path.Combine(folder.FullName, $"{i}.ps1"), scripts[i], global::System.Text.Encoding.UTF8);
            var command = $"Get-ChildItem -LiteralPath '{folder.FullName}' | ForEach-Object {{ $e = $null; $null = [System.Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$null, [ref]$e); $e | ForEach-Object {{ \"$($_.Extent.File): $($_.Message)\" }} }}";
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            foreach (var argument in (string[])["-NoProfile", "-NonInteractive", "-Command", command])
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.Equal((0, ""), (process.ExitCode, output.Trim()));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [GeneratedRegex(@"ReadAllBytes\('([^']+\.ps1)'\)")]
    private static partial Regex ScriptPath();

    [GeneratedRegex(@"FromBase64String\('([A-Za-z0-9+/=]{40,})'\)")]
    private static partial Regex Encoded();
}
