using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Storage;
using Xunit;

namespace WinProvision.Core.Tests;

public sealed class LocalUninstallerTests
{
    private const string SampleGuid = "{12345678-1234-1234-1234-123456789ABC}";

    // ---- TrySplitCommandLine ----

    [Fact]
    public void TrySplitCommandLineHandlesQuotedExecutableAndArguments()
    {
        var ok = LocalUninstallPlanner.TrySplitCommandLine(
            "\"C:\\Program Files (x86)\\Meu App\\unins000.exe\" /SILENT \"--dir=C:\\Data Dir\"",
            out var exe,
            out var args);

        Assert.True(ok);
        Assert.Equal(@"C:\Program Files (x86)\Meu App\unins000.exe", exe);
        Assert.Equal(["/SILENT", @"--dir=C:\Data Dir"], args);
    }

    [Fact]
    public void TrySplitCommandLineHandlesUnquotedPathWithSpacesAndExe()
    {
        var ok = LocalUninstallPlanner.TrySplitCommandLine(
            @"C:\Program Files (x86)\App\unins000.exe /SILENT /LOG",
            out var exe,
            out var args);

        Assert.True(ok);
        Assert.Equal(@"C:\Program Files (x86)\App\unins000.exe", exe);
        Assert.Equal(["/SILENT", "/LOG"], args);
    }

    [Fact]
    public void TrySplitCommandLineHandlesMultipleArgumentsAndEscapedQuotes()
    {
        var ok = LocalUninstallPlanner.TrySplitCommandLine(
            "msiexec.exe /X " + SampleGuid + " /qn \"PROP=val\\\"ue\"",
            out var exe,
            out var args);

        Assert.True(ok);
        Assert.Equal("msiexec.exe", exe);
        Assert.Equal(["/X", SampleGuid, "/qn", "PROP=val\"ue"], args);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"C:\\unclosed.exe")]
    public void TrySplitCommandLineRejectsEmptyOrMalformedInput(string? input)
    {
        var ok = LocalUninstallPlanner.TrySplitCommandLine(input, out var exe, out var args);

        Assert.False(ok);
        Assert.Equal(string.Empty, exe);
        Assert.Empty(args);
    }

    // ---- TryPlan ----

    [Theory]
    [InlineData("\"C:\\Program Files (x86)\\Steam\\steam.exe\" steam://uninstall/730", "730")]
    [InlineData(@"C:\Steam\steam.exe -uninstall 730", "730")]
    [InlineData(@"C:\Steam\steam.exe uninstall 730", "730")]
    public void TryPlanRecognizesSteamUninstallCommands(string uninstallString, string expectedAppId)
    {
        var info = new ArpUninstallInfo(uninstallString, null, IsMachineWide: true, IsWindowsInstaller: false);

        var plan = LocalUninstallPlanner.TryPlan(info, silent: true);

        Assert.NotNull(plan);
        Assert.Equal(LocalUninstallKind.Steam, plan.Kind);
        Assert.Equal(expectedAppId, plan.SteamAppId);
        Assert.False(plan.RequiresElevation);
    }

    [Fact]
    public void TryPlanRejectsSteamZeroOrNonNumericAppId()
    {
        var zero = new ArpUninstallInfo(@"C:\Steam\steam.exe steam://uninstall/0", null, false, false);
        var invalid = new ArpUninstallInfo(@"C:\Steam\steam.exe steam://uninstall/abc", null, false, false);

        Assert.Null(LocalUninstallPlanner.TryPlan(zero, silent: true));
        Assert.Null(LocalUninstallPlanner.TryPlan(invalid, silent: true));
    }

    [Fact]
    public void TryPlanNormalizesMsiexecSilentAndRemovesConflictingFlags()
    {
        var info = new ArpUninstallInfo(
            $"MsiExec.exe /I {SampleGuid} /qb! /passive /norestart",
            null,
            IsMachineWide: true,
            IsWindowsInstaller: true);

        var plan = LocalUninstallPlanner.TryPlan(info, silent: true);

        Assert.NotNull(plan);
        Assert.Equal(LocalUninstallKind.Msiexec, plan.Kind);
        Assert.True(plan.RequiresElevation);
        Assert.Equal(["/X", SampleGuid, "/norestart", "/qn"], plan.Arguments);
    }

    [Fact]
    public void TryPlanNormalizesMsiexecInteractiveWithPassiveAndGluedGuid()
    {
        var info = new ArpUninstallInfo(
            $"MsiExec.exe /i{SampleGuid} /qn+",
            null,
            IsMachineWide: false,
            IsWindowsInstaller: true);

        var plan = LocalUninstallPlanner.TryPlan(info, silent: false);

        Assert.NotNull(plan);
        Assert.Equal(LocalUninstallKind.Msiexec, plan.Kind);
        Assert.False(plan.RequiresElevation);
        Assert.Equal([$"/{'X'}{SampleGuid}", "/passive", "/norestart"], plan.Arguments);
    }

    [Fact]
    public void TryPlanUsesQuietUninstallStringOnlyWhenSilent()
    {
        var info = new ArpUninstallInfo(
            @"C:\App\custom-uninstall.exe",
            "\"C:\\App\\custom-uninstall.exe\" --quiet --force",
            IsMachineWide: true,
            IsWindowsInstaller: false);

        var silentPlan = LocalUninstallPlanner.TryPlan(info, silent: true);
        var interactivePlan = LocalUninstallPlanner.TryPlan(info, silent: false);

        Assert.NotNull(silentPlan);
        Assert.Equal(LocalUninstallKind.QuietString, silentPlan.Kind);
        Assert.True(silentPlan.RequiresElevation);
        Assert.Equal(["--quiet", "--force"], silentPlan.Arguments);
        Assert.Null(interactivePlan);
    }

    [Fact]
    public void TryPlanHandlesInnoSetupSilentWithoutDuplicatingFlags()
    {
        var info = new ArpUninstallInfo(
            @"C:\Program Files\Demo\unins000.exe /NORESTART",
            null,
            IsMachineWide: true,
            IsWindowsInstaller: false);

        var silentPlan = LocalUninstallPlanner.TryPlan(info, silent: true);
        var interactivePlan = LocalUninstallPlanner.TryPlan(info, silent: false);

        Assert.NotNull(silentPlan);
        Assert.Equal(LocalUninstallKind.InnoSetup, silentPlan.Kind);
        Assert.True(silentPlan.RequiresElevation);
        Assert.Equal(["/NORESTART", "/VERYSILENT", "/SUPPRESSMSGBOXES"], silentPlan.Arguments);

        Assert.NotNull(interactivePlan);
        Assert.Equal(LocalUninstallKind.InnoSetup, interactivePlan.Kind);
        Assert.Equal(["/NORESTART"], interactivePlan.Arguments);
    }

    [Fact]
    public void TryPlanReturnsNullForUnknownUninstaller()
    {
        var info = new ArpUninstallInfo(@"C:\App\helper.exe /remove", null, false, false);
        Assert.Null(LocalUninstallPlanner.TryPlan(info, silent: true));
    }

    // ---- ArpRegistryReader validation ----

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("730a")]
    public void IsSteamAppRegisteredReturnsFalseForInvalidAppId(string appId) =>
        Assert.False(ArpRegistryReader.IsSteamAppRegistered(appId));

    [Theory]
    [InlineData(@"""C:\Users\a\AppData\Local\Discord\Update.exe"" --uninstall", false, LocalUninstallKind.Squirrel, "-s")]
    [InlineData(@"""C:\Program Files (x86)\InstallShield Installation Information\{1}\setup.exe"" -runfromtemp", false, LocalUninstallKind.InstallShield, "/sms")]
    [InlineData(@"C:\Windows\UNWISE.EXE C:\App\INSTALL.LOG", false, LocalUninstallKind.Wise, "/S")]
    [InlineData(@"""C:\Program Files\App\uninstall.exe""", true, LocalUninstallKind.Nsis, "/S")]
    public void RecognizesOtherInstallerTechnologies(string command, bool nsis, LocalUninstallKind kind, string flag)
    {
        var info = new ArpUninstallInfo(command, null, IsMachineWide: true, IsWindowsInstaller: false);

        var plan = LocalUninstallPlanner.TryPlan(info, silent: true, _ => nsis);

        Assert.Equal(kind, plan!.Kind);
        Assert.Contains(flag, plan.Arguments);
        Assert.DoesNotContain(flag, LocalUninstallPlanner.TryPlan(info, silent: false, _ => nsis)!.Arguments);
    }

    [Fact]
    public void UnsignedUninstallExeHasNoPlan() =>
        Assert.Null(LocalUninstallPlanner.TryPlan(
            new ArpUninstallInfo(@"""C:\App\uninstall.exe""", null, false, false), silent: true, _ => false));

    // ---- LocalUninstaller ----

    [Theory]
    [InlineData(3, true)] // some depois de o processo retornar
    [InlineData(int.MaxValue, false)] // nunca some
    public async Task SucceedsOnlyWhenTheEntryDisappears(int pollsStillRegistered, bool expected)
    {
        var polls = 0;
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) => Task.FromResult(OperationResults.Ok(new ProcessRunResult(0, "", "", false))),
            delay: (_, _) => Task.CompletedTask,
            isRegistered: _ => polls++ < pollsStillRegistered);
        var plan = new LocalUninstallPlan(LocalUninstallKind.Nsis, @"C:\App\uninstall.exe", ["/S"], RequiresElevation: false);

        var result = await uninstaller.UninstallAsync(plan, @"ARP\User\X64\App", forceElevation: false);

        Assert.Equal(expected, result.IsSuccess);
    }

    [Theory]
    [InlineData(true, false, OperationStatus.Cancelled, "continua registrado")]
    [InlineData(true, true, OperationStatus.Cancelled, "pode continuar em execução")]
    [InlineData(false, true, OperationStatus.Cancelled, "pode ainda estar terminando")]
    [InlineData(false, false, OperationStatus.Success, "já tinha sido removido")]
    public async Task CancellingReportsTheRealState(bool registered, bool mayBeRunning, OperationStatus expected, string text)
    {
        using var cancellation = new CancellationTokenSource();
        var uninstaller = new LocalUninstaller(
            (file, _, _, _, token) =>
            {
                cancellation.Cancel();
                throw mayBeRunning ? new ProcessStillRunningException(file, token) : new OperationCanceledException(token);
            },
            isRegistered: _ => registered);
        var plan = new LocalUninstallPlan(LocalUninstallKind.Nsis, @"C:\App\uninstall.exe", ["/S"], RequiresElevation: false);

        var result = await uninstaller.UninstallAsync(plan, @"ARP\User\X64\App", forceElevation: false, cancellationToken: cancellation.Token);

        Assert.Equal(expected, result.Status);
        Assert.Contains(text, result.Message);
    }

    [Fact]
    public async Task CancellingBeforeTheStartRunsNothing()
    {
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) => throw new InvalidOperationException("Não deve executar processo."),
            isRegistered: _ => true);
        var plan = new LocalUninstallPlan(LocalUninstallKind.Nsis, @"C:\App\uninstall.exe", ["/S"], RequiresElevation: false);

        var result = await uninstaller.UninstallAsync(plan, @"ARP\User\X64\App", forceElevation: false,
            cancellationToken: new CancellationToken(canceled: true));

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Contains("antes de começar", result.Message);
    }

    [Fact]
    public async Task SteamUninstallReturnsOkImmediatelyWhenAlreadyUnregistered()
    {
        var launched = false;
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) => throw new InvalidOperationException("Não deve executar processo."),
            isSteamRegistered: _ => false,
            launchSteam: (_, _) => launched = true);

        var plan = new LocalUninstallPlan(LocalUninstallKind.Steam, @"C:\Steam\steam.exe", ["steam://uninstall/730"], false, "730");
        var result = await uninstaller.UninstallAsync(plan, @"ARP\Machine\X64\Steam App 730", forceElevation: false);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.False(launched);
    }

    [Fact]
    public async Task SteamUninstallPollsUntilAppDisappears()
    {
        var checks = 0;
        var launched = false;
        var progressMessages = new List<string>();
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) => throw new InvalidOperationException("Não deve executar processo."),
            isSteamRegistered: _ => ++checks < 3, // 1ª chamada: presente; 2ª: presente; 3ª: removido
            launchSteam: (_, _) => launched = true,
            delay: (_, _) => Task.CompletedTask,
            steamPollInterval: TimeSpan.FromMilliseconds(10),
            steamTimeout: TimeSpan.FromSeconds(1));

        var plan = new LocalUninstallPlan(LocalUninstallKind.Steam, @"C:\Steam\steam.exe", ["steam://uninstall/730"], false, "730");
        var progress = new SyncProgress(progressMessages);
        var result = await uninstaller.UninstallAsync(plan, @"ARP\Machine\X64\Steam App 730", forceElevation: false, progress);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(launched);
        Assert.Equal(3, checks);
        Assert.Contains(progressMessages, msg => msg.Contains("Steam", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SteamUninstallReturnsCancelledWhenTokenCancels()
    {
        using var cts = new CancellationTokenSource();
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) => throw new InvalidOperationException("Não deve executar processo."),
            isSteamRegistered: _ => true,
            launchSteam: (_, _) => { },
            delay: (_, ct) =>
            {
                cts.Cancel();
                return Task.FromCanceled(ct);
            },
            steamPollInterval: TimeSpan.FromMilliseconds(10),
            steamTimeout: TimeSpan.FromSeconds(1));

        var plan = new LocalUninstallPlan(LocalUninstallKind.Steam, @"C:\Steam\steam.exe", ["steam://uninstall/730"], false, "730");
        var result = await uninstaller.UninstallAsync(plan, @"ARP\Machine\X64\Steam App 730", forceElevation: false, cancellationToken: cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Equal(OperationErrorCode.Cancelled, result.ErrorCode);
    }

    [Fact]
    public async Task SteamUninstallReturnsTimeoutWhenStillRegistered()
    {
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) => throw new InvalidOperationException("Não deve executar processo."),
            isSteamRegistered: _ => true,
            launchSteam: (_, _) => { },
            delay: (_, _) => Task.CompletedTask,
            steamPollInterval: TimeSpan.FromMilliseconds(10),
            steamTimeout: TimeSpan.FromMilliseconds(25));

        var plan = new LocalUninstallPlan(LocalUninstallKind.Steam, @"C:\Steam\steam.exe", ["steam://uninstall/730"], false, "730");
        var result = await uninstaller.UninstallAsync(plan, @"ARP\Machine\X64\Steam App 730", forceElevation: false);

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal(OperationErrorCode.Timeout, result.ErrorCode);
    }

    [Fact]
    public async Task MsiUninstallRetriesOnceOn1618AndSucceeds()
    {
        var exitCodes = new Queue<int>([1618, 0]);
        var waits = 0;
        var calls = 0;
        var uninstaller = new LocalUninstaller(
            (_, _, _, timeout, _) =>
            {
                calls++;
                Assert.Equal(TimeSpan.FromMinutes(20), timeout);
                return Task.FromResult(OperationResults.Ok(new ProcessRunResult(exitCodes.Dequeue(), string.Empty, string.Empty, false)));
            },
            waitForInstaller: _ =>
            {
                waits++;
                return Task.CompletedTask;
            });

        var plan = new LocalUninstallPlan(LocalUninstallKind.Msiexec, "msiexec.exe", ["/X", SampleGuid, "/qn", "/norestart"], RequiresElevation: false);
        var result = await uninstaller.UninstallAsync(plan, @"ARP\User\X64\App", forceElevation: false);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(2, calls);
        Assert.Equal(1, waits);
    }

    [Fact]
    public async Task MsiUninstallTreats1605AsSuccessAnd3010AsNeedsReboot()
    {
        var plan = new LocalUninstallPlan(LocalUninstallKind.Msiexec, "msiexec.exe", ["/X", SampleGuid, "/qn", "/norestart"], RequiresElevation: false);

        var absent = new LocalUninstaller((_, _, _, _, _) =>
            Task.FromResult(OperationResults.Ok(new ProcessRunResult(1605, string.Empty, string.Empty, false))));
        Assert.Equal(OperationStatus.Success, (await absent.UninstallAsync(plan, "app", false)).Status);

        var reboot = new LocalUninstaller((_, _, _, _, _) =>
            Task.FromResult(OperationResults.Ok(new ProcessRunResult(3010, string.Empty, string.Empty, false))));
        Assert.Equal(OperationStatus.NeedsReboot, (await reboot.UninstallAsync(plan, "app", false)).Status);
    }

    [Theory]
    [InlineData(LocalUninstallKind.Msiexec, 1605, false, true)]
    [InlineData(LocalUninstallKind.Msiexec, 1614, false, true)]
    [InlineData(LocalUninstallKind.QuietString, 1605, false, true)] // EXE que repassa o código do MSI
    [InlineData(LocalUninstallKind.Nsis, 2, false, true)]           // falhou, mas o programa saiu
    [InlineData(LocalUninstallKind.Nsis, 2, true, false)]
    [InlineData(LocalUninstallKind.QuietString, 1605, true, false)]
    [InlineData(LocalUninstallKind.Msiexec, 1614, true, false)]
    public async Task TheRegistryDecidesWhenTheExitCodeReportsAFailure(LocalUninstallKind kind, int exitCode, bool stillRegistered, bool expected)
    {
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) => Task.FromResult(OperationResults.Ok(new ProcessRunResult(exitCode, "", "", false))),
            delay: (_, _) => Task.CompletedTask,
            isRegistered: _ => stillRegistered);

        var result = await uninstaller.UninstallAsync(new LocalUninstallPlan(kind, "x.exe", [], RequiresElevation: false), "app", false);

        Assert.Equal(expected, result.IsSuccess);
    }

    [Theory]
    [InlineData(LocalUninstallKind.Msiexec)]
    [InlineData(LocalUninstallKind.QuietString)]
    public async Task ABusyInstallerIsRetriedOnceAndThenHasItsOwnMessage(LocalUninstallKind kind)
    {
        var calls = 0;
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) =>
            {
                calls++;
                return Task.FromResult(OperationResults.Ok(new ProcessRunResult(1618, "", "", false)));
            },
            waitForInstaller: _ => Task.CompletedTask,
            isRegistered: _ => true);

        var result = await uninstaller.UninstallAsync(new LocalUninstallPlan(kind, "x.exe", [], RequiresElevation: false), "app", false);

        Assert.Equal(2, calls);
        Assert.Equal(OperationErrorCode.InstallerLocked, result.ErrorCode);
        Assert.Contains("Outra instalação está em andamento", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MachineWideUninstallUsesElevationServiceAndFailsWhenMissing()
    {
        var plan = new LocalUninstallPlan(LocalUninstallKind.InnoSetup, @"C:\App\unins000.exe", ["/VERYSILENT"], RequiresElevation: true);

        var withoutElevation = new LocalUninstaller((_, _, _, _, _) =>
            throw new InvalidOperationException("Não deve executar sem elevação."));
        var missingResult = await withoutElevation.UninstallAsync(plan, @"ARP\Machine\X64\App", forceElevation: false);
        Assert.Equal(OperationStatus.RequiresElevation, missingResult.Status);
        Assert.Equal(OperationErrorCode.ElevationRequired, missingResult.ErrorCode);

        string? executedFile = null;
        IReadOnlyList<string>? executedArgs = null;
        var withElevation = new LocalUninstaller(
            (exe, args, _, _, _) =>
            {
                executedFile = exe;
                executedArgs = args;
                return Task.FromResult(OperationResults.Ok(new ProcessRunResult(0, string.Empty, string.Empty, false)));
            },
            elevation: new FakeElevationService());

        var elevatedResult = await withElevation.UninstallAsync(plan, @"ARP\Machine\X64\App", forceElevation: false);

        Assert.Equal(OperationStatus.Success, elevatedResult.Status);
        Assert.Equal("elevator.exe", executedFile);
        Assert.Equal([@"C:\App\unins000.exe", "/VERYSILENT"], executedArgs);
    }

    [Theory]
    [InlineData(true)]  // o Windows recusou criar o processo
    [InlineData(false)] // o próprio desinstalador devolveu 740
    public async Task ElevationRequired740IsRepeatedOnceThroughTheElevator(bool failedToLaunch)
    {
        var elevation = new FakeElevationService();
        var executed = new List<string>();
        var uninstaller = new LocalUninstaller(
            (exe, _, _, _, _) =>
            {
                executed.Add(exe);
                return Task.FromResult(exe == "elevator.exe" ? Exit(0)
                    : failedToLaunch ? OperationResults.Fail<ProcessRunResult>(OperationErrorCode.ProcessLaunchFailed, "740", 740)
                    : Exit(740));
            },
            elevation,
            isRegistered: _ => false);

        var result = await uninstaller.UninstallAsync(PerUserPlan, @"ARP\User\X64\App", forceElevation: false);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal([PerUserPlan.Executable, "elevator.exe"], executed);
        Assert.Equal(1, elevation.Requests);
    }

    [Fact]
    public async Task ElevationRequired740IsNotRepeatedForever()
    {
        var elevation = new FakeElevationService();
        var calls = 0;
        var uninstaller = new LocalUninstaller((_, _, _, _, _) => { calls++; return Task.FromResult(Exit(740)); }, elevation,
            isRegistered: _ => true);

        var result = await uninstaller.UninstallAsync(PerUserPlan, @"ARP\User\X64\App", forceElevation: false);

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal(740, result.NativeExitCode);
        Assert.Equal(2, calls);
        Assert.Equal(1, elevation.Requests);
    }

    [Fact]
    public async Task ElevationRequired740WithoutPermissionIsReportedAsMissingPermission()
    {
        var plain = new LocalUninstaller((_, _, _, _, _) => Task.FromResult(Exit(740)));
        Assert.Equal(OperationStatus.RequiresElevation, (await plain.UninstallAsync(PerUserPlan, "app", false)).Status);

        var refused = new LocalUninstaller((_, _, _, _, _) => Task.FromResult(Exit(740)), new FakeElevationService(refuses: true));
        var result = await refused.UninstallAsync(PerUserPlan, "app", false);
        Assert.Equal(OperationStatus.RequiresElevation, result.Status);
        Assert.Equal("recusado", result.Message);
    }

    [Theory]
    [InlineData(true, OperationStatus.RequiresElevation)]
    [InlineData(false, OperationStatus.Failed)] // 999 do próprio desinstalador, sem o Elevator no meio
    public async Task Code999MeansDeniedPermissionOnlyWhenItComesFromTheElevator(bool elevated, OperationStatus expected)
    {
        var uninstaller = new LocalUninstaller(
            (_, _, _, _, _) => Task.FromResult(Exit(ElevatorCommandLine.ErrorExitCode)),
            new FakeElevationService(ElevatorCommandLine.ExecutableName),
            isRegistered: _ => true);

        var result = await uninstaller.UninstallAsync(PerUserPlan, "app", forceElevation: elevated);

        Assert.Equal(expected, result.Status);
    }

    private static readonly LocalUninstallPlan PerUserPlan =
        new(LocalUninstallKind.Nsis, @"C:\App\uninstall.exe", ["/S"], RequiresElevation: false);

    private static OperationResult<ProcessRunResult> Exit(int code) =>
        OperationResults.Ok(new ProcessRunResult(code, string.Empty, string.Empty, false));

    private sealed class FakeElevationService(string tool = "elevator.exe", bool refuses = false) : IElevationService
    {
        public int Requests { get; private set; }

        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
        {
            Requests++;
            return Task.FromResult(refuses
                ? OperationResults.Fail<ElevatedCommand>(OperationErrorCode.ElevationRequired, "recusado")
                : OperationResults.Ok(new ElevatedCommand(tool, [fileName, .. arguments])));
        }
    }

    private sealed class SyncProgress(List<string> messages) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value)
        {
            if (value.Message is not null)
                messages.Add(value.Message);
        }
    }
}
