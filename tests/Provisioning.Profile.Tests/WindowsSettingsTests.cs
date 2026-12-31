using Microsoft.Win32;
using WinProvision.Contracts.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

/// <summary>Versão 3: ajustes do catálogo, aplicativos a remover e tela de bloqueio.</summary>
public sealed class WindowsSettingsTests
{
    [Theory]
    [InlineData("""{"schemaVersion":2}""")]
    [InlineData("""{"schemaVersion":2,"software":{"packages":[]}}""")]
    [InlineData("""{"schemaVersion":2,"system":{"tempCleanup":{"userTemp":true}}}""")]
    public void PreviousVersionIsRejectedWithClearMessage(string json)
    {
        var parsed = ProvisioningProfileSerializer.Parse(json);

        Assert.False(parsed.IsSuccess);
        Assert.Contains("schemaVersion deve ser 3", parsed.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"schemaVersion":3,"software":{}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tempCleanup":{"userTemp":true}}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["Nada"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["disableuac"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":[null]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["DisableUac","DisableUac"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["EnableLongPaths"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"tweaks":["AllowPowerShellScripts"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"removedApps":["Nada"]}}""")]
    [InlineData("""{"schemaVersion":3,"system":{"removedApps":["Copilot","Copilot"]}}""")]
    [InlineData("""{"schemaVersion":3,"appearance":{"lockScreen":{"image":{}}}}""")]
    [InlineData("""{"schemaVersion":3,"appearance":{"lockScreen":{"image":{"relativePath":"../a.jpg"}}}}""")]
    [InlineData("""{"schemaVersion":3,"appearance":{"lockScreen":{"image":{"relativePath":"a.exe"}}}}""")]
    public void InvalidSettingsAreRejected(string json) => Assert.False(ProvisioningProfileSerializer.Parse(json).IsSuccess);

    private static string Profile(string system = "", string appearance = "") =>
        $$$"""{"schemaVersion":3,"appearance":{ {{{appearance}}} },"system":{ {{{system}}} }}""";

    private static ProvisioningStep Step(ProvisioningReport report, string name) => report.Steps.Single(s => s.Name == name);

    private static void SetEdition(RunnerTests.Harness harness, string edition) => harness.Registry.SetString(
        RegistryHive.LocalMachine, WindowsChangesApplier.EditionKey, "EditionID", edition);

    [Fact]
    public async Task DryRunChangesNothingAndDoesNotWarn()
    {
        using var harness = new RunnerTests.Harness();

        var report = await harness.RunAsync(Profile(
            "\"tweaks\":[\"DisableUac\",\"DeleteJunctions\"],\"removedApps\":[\"Copilot\"]",
            "\"lockScreen\":{\"image\":{\"relativePath\":\"a.jpg\"},\"disableTips\":true}"), dryRun: true);

        Assert.False(report.HasWarnings);
        Assert.Equal(["validation", "theme", "wallpaper", "wallpaperLock", "lockScreenImage", "lockScreenTips",
            "tweak:DisableUac", "tweak:DeleteJunctions", "app:Copilot"], report.Steps.Select(s => s.Name));
        Assert.Equal(0, harness.Registry.Writes);
        Assert.Empty(harness.Runs);
        Assert.Equal(0, harness.Elevation.Requests);
    }

    [Fact]
    public async Task MachineValuesGoElevatedAndUserValuesStayInTheSession()
    {
        using var harness = new RunnerTests.Harness();

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"DisableSmartScreen\",\"DisableUac\"]"));

        Assert.True(report.Succeeded);
        Assert.False(report.HasWarnings);
        Assert.Equal(2, harness.Elevation.Requests);
        Assert.Contains(harness.Scripts, s => s.Contains(
            @"SetValue('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer', 'SmartScreenEnabled', 'Off', 'String')", StringComparison.Ordinal));
        Assert.Equal(0, harness.Registry.Get(@"Software\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation"));
        Assert.Contains("reinicialização", Step(report, "tweak:DisableUac").Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyingAgainDoesNotAskForAdministrator()
    {
        using var harness = new RunnerTests.Harness();
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
        harness.Registry.SetDWord(RegistryHive.LocalMachine, key, "EnableLUA", 0);
        var writes = harness.Registry.Writes;

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"DisableUac\"]"));

        Assert.True(report.Succeeded);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "tweak:DisableUac").Status);
        Assert.DoesNotContain("reinicialização", Step(report, "tweak:DisableUac").Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Elevation.Requests);
        Assert.Equal(writes, harness.Registry.Writes);
    }

    [Fact]
    public async Task AFailedItemDoesNotStopTheOthers()
    {
        using var harness = new RunnerTests.Harness();
        harness.OnScript = script => script.Contains("Microsoft.BingNews", StringComparison.Ordinal)
            ? new(1, "pacote protegido", "", false)
            : new(0, "", "", false);

        var report = await harness.RunAsync(Profile("\"removedApps\":[\"News\",\"Weather\"]"));

        Assert.Equal(ProvisioningStepStatus.Failed, Step(report, "app:News").Status);
        Assert.Contains("pacote protegido", Step(report, "app:News").Message, StringComparison.Ordinal);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "app:Weather").Status);
    }

    [Fact]
    public async Task WithoutAdministratorTheUserPartIsStillApplied()
    {
        using var harness = new RunnerTests.Harness();
        harness.Elevation.Deny = true;

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"DisableSmartScreen\",\"HideInfoTips\"]"));

        Assert.Equal(ProvisioningStepStatus.Failed, Step(report, "tweak:DisableSmartScreen").Status);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "tweak:HideInfoTips").Status);
        Assert.Equal(0, harness.Registry.Get(@"Software\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation"));
        Assert.Empty(harness.Runs);
    }

    [Fact]
    public async Task ProtectedUserPolicyIsWrittenElevatedForTheSameUser()
    {
        using var harness = new RunnerTests.Harness();
        harness.Registry.DenyKey = @"Software\Policies\Microsoft\Windows\WindowsCopilot";

        var report = await harness.RunAsync(Profile("\"removedApps\":[\"Copilot\"]"));

        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "app:Copilot").Status);
        Assert.Contains(harness.Scripts, s => s.Contains(
            @"HKEY_USERS\S-1-5-21-1\Software\Policies\Microsoft\Windows\WindowsCopilot", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PackageRemovalAlsoRemovesWhatUsersAlreadyHave()
    {
        using var harness = new RunnerTests.Harness();

        await harness.RunAsync(Profile("\"removedApps\":[\"Solitaire\"]"));

        var script = Assert.Single(harness.Scripts);
        Assert.Contains("Remove-AppxProvisionedPackage", script, StringComparison.Ordinal);
        Assert.Contains("Remove-AppxPackage -Package $_.PackageFullName -AllUsers", script, StringComparison.Ordinal);
        Assert.Equal(1, harness.Elevation.Requests);
    }

    [Fact]
    public async Task SystemSoundsOnlyClearTheCurrentScheme()
    {
        using var harness = new RunnerTests.Harness();

        await harness.RunAsync(Profile("\"tweaks\":[\"TurnOffSystemSounds\"]"));

        var script = Assert.Single(harness.Scripts, s => s.Contains("AppEvents\\Schemes\\Apps", StringComparison.Ordinal));
        Assert.Contains("Where-Object -Property PSChildName -EQ '.Current' | Set-ItemProperty", script, StringComparison.Ordinal);
        Assert.DoesNotContain("-Include", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AKeyThatDeniesReadingCountsAsNotSet()
    {
        using var harness = new RunnerTests.Harness();
        harness.Registry.DenyRead = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WTDS\Components";

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"DisableSmartScreen\"]"));

        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "tweak:DisableSmartScreen").Status);
        Assert.Contains(harness.Scripts, s => s.Contains(@"WTDS\Components', 'ServiceEnabled', 0", StringComparison.Ordinal));
        Assert.Equal(0, harness.Registry.Get(@"Software\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation"));
    }

    private const string ThreeMachineItems = "\"longPaths\":true,\"tweaks\":[\"DisableFastStartup\",\"DisableWpbt\",\"HideInfoTips\"]";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefusedElevationIsNotAskedAgainInTheSameRun(bool refusedWhilePreparing)
    {
        using var harness = new RunnerTests.Harness();
        harness.Elevation.Deny = refusedWhilePreparing;
        // Sem cache de consentimento, a recusa só aparece no código de saída do elevador.
        harness.Elevation.UseElevator = true;
        harness.OnProcess = () => new(999, "", "", false);

        var report = await harness.RunAsync(Profile(ThreeMachineItems));

        Assert.Equal(1, harness.Elevation.Requests);
        Assert.Equal(refusedWhilePreparing ? 0 : 1, harness.Runs.Count);
        Assert.Equal(ElevationGate.RefusedMessage, Step(report, "tweak:DisableWpbt").Message.Split(": ", 2)[1]);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "tweak:HideInfoTips").Status);

        // A execução seguinte pede de novo.
        await harness.RunAsync(Profile(ThreeMachineItems));
        Assert.Equal(2, harness.Elevation.Requests);
    }

    [Fact]
    public async Task TheProtectedTeamsKeyIsAWarningNotAFailure()
    {
        using var harness = new RunnerTests.Harness();
        harness.OnScript = _ => new(3, "", "", false);

        var report = await harness.RunAsync(Profile("\"removedApps\":[\"Teams\"]"));

        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "app:Teams").Status);
        Assert.Contains("chave protegida", Step(report, "app:Teams").Message, StringComparison.Ordinal);
        Assert.Contains("catch { $wpCode = 3 }", Assert.Single(harness.Scripts), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DeleteJunctions", "Professional", "durante a instalação")]
    [InlineData("MakeEdgeUninstallable", "Professional", "TrustedInstaller")]
    [InlineData("EnableRemoteDesktop", "Core", "Windows Home")]
    public async Task WhatCannotBeAppliedIsAWarningWithTheReason(string tweak, string edition, string reason)
    {
        using var harness = new RunnerTests.Harness();
        SetEdition(harness, edition);

        var report = await harness.RunAsync(Profile($"\"tweaks\":[\"{tweak}\"]"));

        var step = Step(report, $"tweak:{tweak}");
        Assert.True(step.Warning);
        Assert.Contains(reason, step.Message, StringComparison.Ordinal);
        Assert.Empty(harness.Runs);
    }

    [Fact]
    public async Task AScriptThatCouldNotDoItsPartIsAWarning()
    {
        using var harness = new RunnerTests.Harness();
        harness.OnScript = _ => new(3, "", "", false);

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"PreventDeviceEncryption\"]"));

        var step = Step(report, "tweak:PreventDeviceEncryption");
        Assert.True(step.Warning);
        Assert.Contains("já está criptografado", step.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LockScreenTipsAreTurnedOffForTheCurrentUser()
    {
        using var harness = new RunnerTests.Harness();

        var report = await harness.RunAsync(Profile(appearance: "\"lockScreen\":{\"disableTips\":true}"));

        Assert.True(report.Succeeded);
        Assert.Equal(0, harness.Registry.Get(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenOverlayEnabled"));
        Assert.Equal(0, harness.Elevation.Requests);
    }

    [Theory]
    [InlineData("Enterprise", true)]
    [InlineData("Education", true)]
    [InlineData("Professional", false)]
    [InlineData("Core", false)]
    public async Task LockScreenImageOnlyWhereThePolicyIsSupported(string edition, bool supported)
    {
        using var harness = new RunnerTests.Harness();
        SetEdition(harness, edition);

        var report = await harness.RunAsync(Profile(appearance: "\"lockScreen\":{\"image\":{\"relativePath\":\"a.jpg\"}}"));

        Assert.Equal(!supported, Step(report, "lockScreenImage").Warning);
        // A cópia para o processo elevado sai da pasta temporária, não da origem do perfil.
        Assert.All(harness.Scripts, s => Assert.Contains("wp-lock-", s, StringComparison.Ordinal));
        Assert.Equal(supported ? 1 : 0, harness.Scripts.Count(s => s.Contains(LockScreenImageApplier.PolicyValue, StringComparison.Ordinal)
            && s.Contains(harness.LockScreenDirectory, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task LockScreenImageWithWrongHashTouchesNothing()
    {
        using var harness = new RunnerTests.Harness();
        SetEdition(harness, "Enterprise");

        var report = await harness.RunAsync(Profile(appearance:
            $"\"lockScreen\":{{\"image\":{{\"relativePath\":\"a.jpg\",\"sha256\":\"{new string('0', 64)}\"}}}}"));

        Assert.Equal(ProvisioningStepStatus.Failed, Step(report, "lockScreenImage").Status);
        Assert.Empty(harness.Runs);
    }

    [Fact]
    public void EveryCatalogItemIsHandledAndUserActionsAlsoCoverNewAccounts()
    {
        var changes = ProvisioningProfileValidator.ProfileTweaks.Select(t => WindowsChanges.Tweak(t.Id))
            .Concat(WindowsCatalogs.Apps.Select(WindowsChanges.Removal))
            .Append(WindowsChanges.LockScreenTips)
            .ToList();

        Assert.All(changes, change => Assert.True(change.Actions.Count > 0 || change.Unsupported is not null));
        Assert.Equal(["MakeEdgeUninstallable", "DeleteJunctions"], ProvisioningProfileValidator.ProfileTweaks
            .Where(t => WindowsChanges.Tweak(t.Id).Unsupported is not null).Select(t => t.Id));
        Assert.All(changes.SelectMany(c => c.Actions).OfType<RegistryValueAction>().Where(a => !a.Scopes.HasFlag(WindowsScopes.Machine)),
            a => Assert.Equal(WindowsScopes.CurrentUser | WindowsScopes.DefaultUser, a.Scopes & ~WindowsScopes.NewUserLogon));
    }
}
