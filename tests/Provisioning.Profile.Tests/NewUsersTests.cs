using System.Text.RegularExpressions;
using WinProvision.Core.Process;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

/// <summary>Ajustes de usuário no perfil Default. Nada carrega hive: o PowerShell elevado é um dublê.</summary>
public sealed partial class NewUsersTests
{
    private const string Theme = "\"theme\":{\"appsMode\":\"Dark\"}";

    private static string Profile(string system = "", string appearance = "") =>
        $$$"""{"schemaVersion":3,"appearance":{ {{{appearance}}} },"system":{ {{{system}}} }}""";

    private static ProvisioningStep Step(ProvisioningReport report, string name) => report.Steps.Single(s => s.Name == name);

    private static ProcessRunResult Answer(params string[] lines) => new(0, string.Join("\r\n", lines), "", false);

    /// <summary>O dublê do PowerShell elevado: guarda o script (apagado depois) e devolve <paramref name="answer"/>.</summary>
    private static List<string> Capture(RunnerTests.Harness harness, Func<string, ProcessRunResult>? answer = null)
    {
        var scripts = new List<string>();
        harness.OnScript = bootstrap =>
        {
            var file = ScriptPath().Match(bootstrap);
            if (!file.Success)
                return new(0, "", "", false);
            var script = File.ReadAllText(file.Groups[1].Value);
            scripts.Add(script);
            return answer?.Invoke(script)
                ?? Answer([.. ResultIndex().Matches(script).Select(m => $"WPNU:{m.Groups[1].Value}:")]);
        };
        return scripts;
    }

    /// <summary>Os trechos do primeiro logon vão no script em base64.</summary>
    private static string Logon(string script) => string.Join('\n', Encoded().Matches(script)
        .Select(m => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value))));

    [Fact]
    public async Task NothingGoesToNewUsersUnlessAsked()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"HideInfoTips\"]", Theme));

        Assert.DoesNotContain(report.Steps, s => s.Name.StartsWith("newUsers:", StringComparison.Ordinal));
        Assert.Empty(scripts);
        Assert.Equal(0, harness.Elevation.Requests);
    }

    [Fact]
    public async Task DryRunListsTheStepsAndChangesNothing()
    {
        using var harness = new RunnerTests.Harness();

        var report = await harness.RunAsync(Profile("\"terminal\":{\"fontSize\":12}", Theme), dryRun: true, applyToNewUsers: true);

        Assert.Equal(ProvisioningStepStatus.Skipped, Step(report, "newUsers:theme").Status);
        Assert.Equal(ProvisioningStepStatus.Skipped, Step(report, "newUsers:terminal").Status);
        Assert.False(report.HasWarnings);
        Assert.Equal(0, harness.Registry.Writes);
        Assert.Empty(harness.Runs);
        Assert.Equal(0, harness.Elevation.Requests);
    }

    [Fact]
    public async Task OneElevatedProcessLoadsWritesAndAlwaysUnloadsTheDefaultHive()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        var report = await harness.RunAsync(Profile(
            "\"tweaks\":[\"HideInfoTips\",\"TurnOffSystemSounds\"],\"removedApps\":[\"Copilot\"],"
            + "\"explorer\":{\"showFileExtensions\":true},\"powerShellExecutionPolicy\":\"RemoteSigned\","
            + "\"environmentVariables\":[{\"name\":\"FERRAMENTAS\",\"value\":\"%SystemDrive%\\\\f\",\"scope\":\"User\"}]",
            Theme + ",\"taskbar\":{\"alignment\":\"Left\"},\"lockScreen\":{\"disableTips\":true}"), applyToNewUsers: true);

        Assert.True(report.Succeeded);
        var script = Assert.Single(scripts);
        Assert.Contains("& $wpReg load $wpHive (Join-Path $wpDefault 'NTUSER.DAT')", script, StringComparison.Ordinal);
        // A restauração do Iniciar, no primeiro logon, pode estar com o mesmo hive carregado por um instante.
        Assert.Contains("for ($try = 0; $try -lt 20; $try++) {", script, StringComparison.Ordinal);
        Assert.Contains("$wpReg=\"$env:SystemRoot\\System32\\reg.exe\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("reg.exe load", script, StringComparison.Ordinal);
        Assert.True(script.IndexOf("$Error.Clear(); [GC]::Collect()", StringComparison.Ordinal) > 0);
        // Caminho absoluto: o RunOnce não depende do PATH.
        Assert.Contains($"\"{Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")}\" -NoProfile", script, StringComparison.Ordinal);
        Assert.True(script.IndexOf("} finally {", StringComparison.Ordinal) < script.LastIndexOf("& $wpReg unload", StringComparison.Ordinal));
        Assert.Contains(@"SetValue('HKEY_USERS\WinProvisionDefault\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced', 'ShowInfoTip', 0, 'DWord')",
            script, StringComparison.Ordinal);
        Assert.Contains(@"'RemoteSigned', 'String'", script, StringComparison.Ordinal);
        Assert.Contains("'ExpandString'", script, StringComparison.Ordinal);
        Assert.Contains("$userRoot\\AppEvents\\EventLabels", script, StringComparison.Ordinal);
        Assert.Contains(@"CurrentVersion\RunOnce', 'WinProvisionNewUser'", script, StringComparison.Ordinal);
        Assert.Contains(harness.NewUsersDirectory, script, StringComparison.Ordinal);

        var logon = Logon(script);
        Assert.Contains(@"'AppsUseLightTheme', 0, 'DWord'", logon, StringComparison.Ordinal);
        Assert.Contains("'TaskbarAl', 0", logon, StringComparison.Ordinal);
        Assert.Contains("'HideFileExt', 0", logon, StringComparison.Ordinal);
        Assert.Contains(@"HKEY_CURRENT_USER\AppEvents\Schemes", logon, StringComparison.Ordinal);
        Assert.Contains("Microsoft.Windows.Ai.Copilot.Provider", logon, StringComparison.Ordinal);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "newUsers:env:User:FERRAMENTAS").Status);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "newUsers:lockScreenTips").Status);
        // O script temporário não fica para trás.
        Assert.False(File.Exists(ScriptPath().Match(harness.Scripts.Last()).Groups[1].Value));
    }

    [Fact]
    public async Task WallpaperIsCopiedForTheMachineAndSetAtFirstLogon()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        var report = await harness.RunAsync(Profile(appearance:
            "\"wallpaper\":{\"mode\":\"Single\",\"items\":[{\"relativePath\":\"a.jpg\"}],\"lockChanges\":true}"), applyToNewUsers: true);

        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "newUsers:wallpaper").Status);
        var script = Assert.Single(scripts);
        Assert.Contains("[IO.File]::WriteAllBytes(", script, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(harness.NewUsersDirectory, "Wallpapers"), script, StringComparison.Ordinal);
        Assert.Contains("'NoChangingWallPaper', 1, 'DWord'", script, StringComparison.Ordinal);
        Assert.Contains("SystemParametersInfo(20", Logon(script), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatCannotReachNewUsersIsAWarningWithTheReason()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        var report = await harness.RunAsync(Profile(
            "\"terminal\":{\"fontSize\":12}",
            "\"taskbar\":{\"autoHide\":true},\"wallpaper\":{\"mode\":\"Slideshow\",\"items\":[{\"relativePath\":\"a.jpg\"}],\"lockChanges\":true}"),
            applyToNewUsers: true);

        foreach (var (name, reason) in new[]
        {
            ("terminal", "settings.json"), ("taskbar", "automaticamente"),
            ("wallpaper", "apresentação de slides"), ("wallpaperLock", "bloqueio"),
        })
        {
            var step = Step(report, $"newUsers:{name}");
            Assert.True(step.Warning);
            Assert.Contains(reason, step.Message, StringComparison.Ordinal);
        }

        Assert.Empty(scripts);
    }

    [Fact]
    public async Task EachStepReportsItsOwnFailure()
    {
        using var harness = new RunnerTests.Harness();
        Capture(harness, _ => Answer("WPNU:0:acesso negado", "WPNU:1:", "WPNU:unload"));

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"HideInfoTips\",\"DisablePointerPrecision\"]"), applyToNewUsers: true);

        var failed = Step(report, "newUsers:tweak:HideInfoTips");
        Assert.Equal(ProvisioningStepStatus.Failed, failed.Status);
        Assert.Contains("acesso negado", failed.Message, StringComparison.Ordinal);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "newUsers:tweak:DisablePointerPrecision").Status);
        Assert.Equal(ProvisioningStepStatus.Failed, Step(report, "newUsers:unload").Status);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "tweak:HideInfoTips").Status);
    }

    [Fact]
    public async Task AHiveThatCannotBeLoadedFailsEveryStep()
    {
        using var harness = new RunnerTests.Harness();
        Capture(harness, _ => new(1, "WPNU:load", "", false));

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"HideInfoTips\"]"), applyToNewUsers: true);

        Assert.Contains("carregar o perfil Default", Step(report, "newUsers:tweak:HideInfoTips").Message, StringComparison.Ordinal);
        Assert.False(report.Succeeded);
    }

    [Fact]
    public async Task ARefusedElevationFailsTheNewUsersWithoutAskingAgain()
    {
        using var harness = new RunnerTests.Harness();
        harness.Elevation.Deny = true;

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"DisableFastStartup\",\"HideInfoTips\"]"), applyToNewUsers: true);

        Assert.Equal(1, harness.Elevation.Requests);
        Assert.Equal(ProvisioningStepStatus.Failed, Step(report, "newUsers:tweak:HideInfoTips").Status);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "tweak:HideInfoTips").Status);
        Assert.Empty(harness.Runs);
    }

    private const string RunOnceRemoval = "DeleteValue('WinProvisionNewUser', $false)";

    [Fact]
    public async Task DrivesComeLastAndNeverWaitForCredentials()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        await harness.RunAsync(Profile(
            "\"networkDrives\":[{\"letter\":\"Z:\",\"path\":\"\\\\\\\\servidor\\\\pasta\"}],\"tweaks\":[\"TurnOffSystemSounds\"]"),
            applyToNewUsers: true);

        var logon = Logon(Assert.Single(scripts));
        Assert.Contains("$null | & \"$env:SystemRoot\\System32\\net.exe\" use 'Z:'", logon, StringComparison.Ordinal);
        Assert.True(logon.IndexOf(@"AppEvents\Schemes", StringComparison.Ordinal) < logon.IndexOf("net.exe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheLogonScriptStopsOnErrorsSoTheyReachTheLog()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        await harness.RunAsync(Profile(appearance: Theme), applyToNewUsers: true);

        Assert.Contains("-Value (@('$ErrorActionPreference=''Stop", Assert.Single(scripts), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"theme\":{\"appsMode\":\"Dark\"}", "", true)]
    [InlineData("\"taskbar\":{\"alignment\":\"Left\"}", "", true)]
    [InlineData("", "\"explorer\":{\"showFileExtensions\":true}", true)]
    [InlineData("", "\"tweaks\":[\"TurnOffSystemSounds\"]", false)]
    public async Task ExplorerRestartsOnlyForVisualChangesAndWithoutPendingRunOnce(string appearance, string system, bool restarts)
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        await harness.RunAsync(Profile(system, appearance), applyToNewUsers: true);

        var script = Assert.Single(scripts);
        Assert.Equal(restarts, script.Contains("Stop-Process", StringComparison.Ordinal));
        Assert.Equal(restarts, script.Contains(
            @"if (-not (Get-Item -LiteralPath ''HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce''", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFailedWallpaperDoesNotSkipTheUnlock()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        var report = await harness.RunAsync(Profile(appearance:
            "\"wallpaper\":{\"mode\":\"Single\",\"items\":[{\"relativePath\":\"falta.jpg\"}],\"lockChanges\":false}"),
            applyToNewUsers: true);

        Assert.Equal(ProvisioningStepStatus.Failed, Step(report, "newUsers:wallpaper").Status);
        var unlock = Step(report, "newUsers:wallpaperLock");
        Assert.Equal(ProvisioningStepStatus.Applied, unlock.Status);
        Assert.False(unlock.Warning);
        Assert.Contains("DeleteValue('NoChangingWallPaper'", Assert.Single(scripts), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithNothingForFirstLogonThePreviousScriptIsRemoved()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness);

        await harness.RunAsync(Profile("\"tweaks\":[\"HideInfoTips\"]"), applyToNewUsers: true);

        var script = Assert.Single(scripts);
        Assert.Contains(RunOnceRemoval, script, StringComparison.Ordinal);
        Assert.Contains($"Remove-Item -LiteralPath '{Path.Combine(harness.NewUsersDirectory, "UserOnce.ps1")}'", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmptyProfileOnlyElevatesWhenThereIsSomethingToRemove()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness, _ => Answer("WPNU:cleanup:"));

        await harness.RunAsync(Profile(), applyToNewUsers: true);
        Assert.Equal(0, harness.Elevation.Requests);

        Directory.CreateDirectory(harness.NewUsersDirectory);
        await File.WriteAllTextAsync(Path.Combine(harness.NewUsersDirectory, "UserOnce.ps1"), "");
        var report = await harness.RunAsync(Profile(), applyToNewUsers: true);

        Assert.Contains(RunOnceRemoval, Assert.Single(scripts), StringComparison.Ordinal);
        Assert.Equal(ProvisioningStepStatus.Applied, Step(report, "newUsers:cleanup").Status);
    }

    [Fact]
    public async Task ATimeoutWarnsThatTheHiveMayStayLoaded()
    {
        using var harness = new RunnerTests.Harness();
        Capture(harness, _ => new(-1, "", "", true));

        var report = await harness.RunAsync(Profile("\"tweaks\":[\"HideInfoTips\"]"), applyToNewUsers: true);

        Assert.Contains("pode ter ficado carregado", Step(report, "newUsers:unload").Message, StringComparison.Ordinal);
        Assert.Equal(ProvisioningStepStatus.Failed, Step(report, "newUsers:tweak:HideInfoTips").Status);
    }

    [Fact]
    public async Task TheLockWaitsForTheElevatedWallpaperCopy()
    {
        using var harness = new RunnerTests.Harness();
        var scripts = Capture(harness, _ => Answer("WPNU:0:disco cheio", "WPNU:1:SKIP"));

        var report = await harness.RunAsync(Profile(appearance:
            "\"wallpaper\":{\"mode\":\"Single\",\"items\":[{\"relativePath\":\"a.jpg\"}],\"lockChanges\":true}"), applyToNewUsers: true);

        var script = Assert.Single(scripts);
        var guard = script.IndexOf("if ($wpResults[0] -ne '') { $wpResults[1]='SKIP' }", StringComparison.Ordinal);
        Assert.True(guard > 0 && guard < script.IndexOf("'NoChangingWallPaper'", StringComparison.Ordinal));
        var step = Step(report, "newUsers:wallpaperLock");
        Assert.True(step.Warning);
        Assert.Contains("o bloqueio não foi aplicado", step.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReadOnlyImageLeavesNoTemporaryFileAndIsWrittenFromCheckedBytes()
    {
        using var folder = new TempFolder();
        var image = folder.Write("a.jpg", "a");
        File.SetAttributes(image, FileAttributes.ReadOnly);
        try
        {
            var loaded = (await new LocalProfileSource(folder.Write("profile.json", Profile(appearance:
                "\"wallpaper\":{\"mode\":\"Single\",\"items\":[{\"relativePath\":\"a.jpg\"}]}"))).LoadAsync()).Value!;
            var processes = new ScriptReader();
            var applier = new NewUsersApplier(processes, new FakeElevation(), Path.Combine(folder.Path, "newusers"));

            var results = await applier.ApplyAsync(NewUsersPlan.Build(loaded.Profile), loaded.Assets);

            Assert.All(results, r => Assert.True(r.Result.IsSuccess));
            var staged = StagedImage().Match(processes.Script).Groups[1].Value;
            Assert.NotEmpty(staged);
            Assert.False(File.Exists(staged));
            Assert.Contains("throw 'a imagem temporária foi alterada.'", processes.Script, StringComparison.Ordinal);
            Assert.Contains("[IO.File]::WriteAllBytes(", processes.Script, StringComparison.Ordinal);
            Assert.DoesNotContain("Copy-Item", processes.Script, StringComparison.Ordinal);
        }
        finally
        {
            File.SetAttributes(image, FileAttributes.Normal);
        }
    }

    private sealed class ScriptReader : IProcessRunner
    {
        public string Script { get; private set; } = "";

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Script = File.ReadAllText(ScriptPath().Match(RunnerTests.Harness.Decode(options)!).Groups[1].Value);
            return Task.FromResult(Answer([.. ResultIndex().Matches(Script).Select(m => $"WPNU:{m.Groups[1].Value}:")]));
        }
    }

    [GeneratedRegex(@"ReadAllBytes\('([^']+\.jpg)'\)")]
    private static partial Regex StagedImage();

    [GeneratedRegex(@"ReadAllBytes\('([^']+)'\)")]
    private static partial Regex ScriptPath();

    [GeneratedRegex(@"\$wpResults\[(\d+)\]=''")]
    private static partial Regex ResultIndex();

    [GeneratedRegex(@"FromBase64String\('([^']+)'\)")]
    private static partial Regex Encoded();
}
