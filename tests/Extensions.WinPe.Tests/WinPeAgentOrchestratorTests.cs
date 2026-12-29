using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Extensions.WinPe.Network;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeAgentOrchestratorTests
{
    private const long GiB = WinPeDiskSelector.BytesPerGiB;
    private const long MiB = WinPePartitionPlanner.BytesPerMiB;
    private static readonly Guid TestMediaId = Guid.Parse("77777777-8888-9999-aaaa-bbbbbbbbbbbb");
    private static readonly Guid PartWinId = Guid.Parse("00000003-0000-0000-0000-000000000003");
    private static readonly string ValidSha256 = new('a', 64);

    private static WinPeAutonomousConfig MakeValidConfig(
        bool ffuEnabled = false,
        WinPePostInstallAction postAction = WinPePostInstallAction.Reboot,
        string? proxyPassword = null) =>
        new()
        {
            MediaId = TestMediaId,
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig
                {
                    EditionId = "Professional",
                    SearchDirs = ["sources"],
                },
            },
            Disk = new WinPeDiskConfig
            {
                WipeScope = WinPeWipeScope.OsDiskOnly,
                Recovery = WinPeRecoveryMode.Partition,
            },
            Network = new WinPeNetworkConfig
            {
                TestBeforeFormat = true,
                Proxy = new WinPeProxyConfig
                {
                    Enabled = proxyPassword is not null,
                    Url = proxyPassword is not null ? "http://proxy.local:8080" : null,
                    Username = proxyPassword is not null ? "user" : null,
                    Password = proxyPassword,
                },
            },
            Ffu = new WinPeFfuConfig
            {
                Enabled = ffuEnabled,
                Destination = new WinPeFfuDestinationConfig
                {
                    Mode = WinPeFfuDestinationMode.ExternalDrive,
                    RelativePath = "Backups",
                },
            },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
            Safety = new WinPeSafetyConfig { CountdownSeconds = 5, BlockRepeatInstall = true },
            Behavior = new WinPeBehaviorConfig { PostInstallAction = postAction, RebootCountdownSeconds = 0 },
        };

    private static WinPeDiskInfo MakeOsDisk() =>
        new(
            0, "NVMe OS", "SER-OS", 256 * GiB, WinPeStorageBusType.Nvme, false, false, true, false, false,
            WinPeDiskPartitionStyle.Gpt, 1, ["C:\\"],
            Partitions: [new WinPeDiskPartitionEntry(1, PartWinId, Guid.Empty, 1 * MiB, 200 * GiB, "C:\\")]);

    [Fact]
    public async Task RefusesToRunOutsideWinPeUnlessDryRun()
    {
        var harness = new TestHarness(MakeValidConfig(), isWinPe: false);
        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Windows PE", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(harness.PowerActionCalled);
        Assert.Empty(harness.ExecutedStages);
    }

    [Fact]
    public async Task WithoutValidConfigNothingHappensAndDoesNotReboot()
    {
        var harness = new TestHarness(config: null, isWinPe: true);
        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.False(result.Succeeded);
        Assert.Equal(3, result.ExitCode);
        Assert.False(harness.NetworkCalled);
        Assert.False(harness.ProbeCalled);
        Assert.False(harness.PowerActionCalled);
    }

    [Fact]
    public async Task RepeatInstallGuardBlocksBeforeNetworkImageFfuOrDiskExecution()
    {
        var harness = new TestHarness(MakeValidConfig(ffuEnabled: true), isWinPe: true);
        var existingStamp = WinPeRepeatInstallGuard.CreateStamp(TestMediaId, MakeOsDisk(), DateTimeOffset.UtcNow);
        harness.PartitionFs.AddFile(@"C:\Windows\Panther\winprovision-media-stamp.json", WinPeConfigSerializer.SerializeMediaStamp(existingStamp));

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.False(result.Succeeded);
        Assert.Equal(4, result.ExitCode);
        Assert.Contains("Reinstalação bloqueada", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(harness.NetworkCalled);
        Assert.False(harness.FfuCalled);
        Assert.False(harness.PowerActionCalled);
    }

    [Fact]
    public async Task DryRunReadsAndPrintsPlanWithoutModifyingDisksFfuPostApplyOrRebooting()
    {
        var harness = new TestHarness(MakeValidConfig(ffuEnabled: true), isWinPe: true);
        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: true, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.True(result.DryRun);
        Assert.Equal(0, result.ExitCode);
        Assert.NotNull(result.PartitionPlan);
        Assert.False(harness.FfuCalled);
        Assert.False(harness.ApplyImageCalled);
        Assert.False(harness.PostApplyCalled);
        Assert.False(harness.PowerActionCalled);
        Assert.DoesNotContain("execute", harness.ExecutedStages);
    }

    [Fact]
    public async Task FullFlowRunsInExactRequiredOrderCopiesLogsAndReboots()
    {
        var harness = new TestHarness(MakeValidConfig(ffuEnabled: true, postAction: WinPePostInstallAction.Reboot), isWinPe: true);
        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            [
                "repeat-install-guard",
                "load-config",
                "prepare-session",
                "network-and-clock",
                "identify-image",
                "probe-and-select-disks",
                "collect-os-partitions",
                "detect-stage-recovery",
                "ffu-backup",
                "plan",
                "execute",
                "post-apply",
                "power-action",
            ],
            harness.ExecutedStages);

        Assert.True(harness.FfuCalled);
        Assert.True(harness.ApplyImageCalled);
        Assert.True(harness.PostApplyCalled);
        Assert.True(harness.PowerActionCalled);
        Assert.Equal(WinPePostInstallAction.Reboot, result.ExecutedPowerAction);
        Assert.Equal(@"W:\Windows\Panther\winprovision-pe.log", result.CopiedWindowsLogPath);
        Assert.True(harness.PartitionFs.FileExists(@"W:\Windows\Panther\winprovision-pe.log"));
    }

    [Fact]
    public async Task ErrorRedactsSecretsInLogAndNeverRebootsAutomatically()
    {
        const string secret = "ProxySecretUltra99!";
        var harness = new TestHarness(MakeValidConfig(proxyPassword: secret), isWinPe: true)
        {
            NetworkErrorMessage = $"Falha no proxy com senha {secret}",
        };

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.False(result.Succeeded);
        Assert.False(harness.PowerActionCalled);
        Assert.DoesNotContain(secret, result.Message, StringComparison.Ordinal);

        var logContent = harness.PartitionFs.ReadAllText(@"X:\Logs\winprovision-pe.log");
        Assert.NotNull(logContent);
        Assert.DoesNotContain(secret, logContent!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InteractiveModeAppliesOnlyAfterTypedConfirmation()
    {
        var session = new FakeInteractiveSession();
        var harness = new TestHarness(MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.True(session.Confirmed);
        Assert.True(harness.ApplyImageCalled);
        Assert.Equal([0], session.Question!.Disks.Where(d => d.Selectable).Select(d => d.Disk.DiskNumber));
    }

    [Fact]
    public async Task InteractiveModeWithoutConfirmationTouchesNothing()
    {
        var session = new FakeInteractiveSession { Confirm = false };
        var harness = new TestHarness(MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.False(result.Succeeded);
        Assert.Equal(130, result.ExitCode);
        Assert.False(harness.ApplyImageCalled);
        Assert.False(harness.PowerActionCalled);
        Assert.DoesNotContain("execute", harness.ExecutedStages);
    }

    [Fact]
    public async Task InteractiveModeWithoutSessionIsRefused()
    {
        var harness = new TestHarness(MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.Equal(3, result.ExitCode);
        Assert.False(harness.ProbeCalled);
    }

    [Fact]
    public async Task InteractiveModeIgnoresRequireEmptyDisk()
    {
        var config = MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive };
        config = config with { Disk = config.Disk with { RequireEmptyDisk = true } };
        var session = new FakeInteractiveSession();
        var harness = new TestHarness(config, isWinPe: true, session);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.True(session.Confirmed);
    }

    [Fact]
    public async Task AutonomousModeStillRefusesPartitionedDiskWithRequireEmptyDisk()
    {
        var config = MakeValidConfig();
        config = config with { Disk = config.Disk with { RequireEmptyDisk = true } };
        var harness = new TestHarness(config, isWinPe: true);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.Equal(8, result.ExitCode);
        Assert.False(harness.ApplyImageCalled);
    }

    [Fact]
    public async Task InteractiveModeTurnsRepeatInstallGuardIntoADiskWarning()
    {
        var session = new FakeInteractiveSession();
        var harness = new TestHarness(MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session);
        var stamp = WinPeRepeatInstallGuard.CreateStamp(TestMediaId, MakeOsDisk(), DateTimeOffset.UtcNow);
        harness.PartitionFs.AddFile(@"C:\Windows\Panther\winprovision-media-stamp.json", WinPeConfigSerializer.SerializeMediaStamp(stamp));

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("já foi instalado", session.Question!.Disks.Single(d => d.Disk.DiskNumber == 0).Warning, StringComparison.Ordinal);
        // No interativo a pessoa pode confirmar: nada de "bloqueada" nos avisos.
        Assert.DoesNotContain(result.Warnings!, w => w.Contains("bloqueada", StringComparison.OrdinalIgnoreCase));
        Assert.True(session.Confirmed);
    }

    [Fact]
    public async Task InteractiveModeCanGoBackFromReviewAndRefreshDisksBeforeErasing()
    {
        var session = new FakeInteractiveSession();
        session.DiskAnswers.Enqueue(new WinPeDiskAnswer(0, WinPeWipeScope.OsDiskOnly, WinPeDiskAction.Refresh));
        session.ConfirmChoices.Enqueue(WinPeConfirmChoice.Back);
        // Revisão volta aos extras, e os extras voltam ao disco.
        session.ExtrasAnswers.Enqueue(choice => new WinPeExtrasAnswer(choice));
        session.ExtrasAnswers.Enqueue(choice => new WinPeExtrasAnswer(choice, Back: true));
        var harness = new TestHarness(MakeValidConfig(ffuEnabled: true) with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(3, session.DiskQuestions);
        Assert.Equal(2, session.Confirmations);
        Assert.Equal(3, session.ExtrasQuestions.Count);
        // Replanejar ao voltar não repete avisos.
        Assert.Equal(result.Warnings!.Distinct().Count(), result.Warnings!.Count);
        Assert.Single(harness.ExecutedStages, s => s == "identify-image");
        Assert.Single(harness.ExecutedStages, s => s == "ffu-backup");
    }

    [Fact]
    public async Task InteractiveModeAsksAgainWithTheReasonWhenTheChosenDiskIsRefused()
    {
        var session = new FakeInteractiveSession();
        session.DiskAnswers.Enqueue(new WinPeDiskAnswer(1, WinPeWipeScope.OsDiskOnly));
        session.Confirm = false;
        var harness = new TestHarness(MakeValidConfig(ffuEnabled: true) with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session);
        string? error = null;
        session.OnDiskQuestion = q => error ??= q.Error;

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.Equal(130, result.ExitCode);
        Assert.Equal(2, session.DiskQuestions);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.False(harness.FfuCalled);
    }

    [Fact]
    public async Task InteractiveModeKeepsTheLocalImageUsableWithoutNetwork()
    {
        var session = new FakeInteractiveSession();
        session.SystemAnswers.Enqueue(choice => choice with { Source = WinPeImageSource.DownloadEsd });
        session.SystemAnswers.Enqueue(choice => choice with { Source = WinPeImageSource.LocalMedia, EditionId = "Professional" });
        var harness = new TestHarness(MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session)
        {
            NetworkErrorMessage = "Sem rede.",
        };

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(2, session.SystemQuestions.Count);
        Assert.Equal("Sem rede.", session.SystemQuestions[1].Error);
        Assert.Equal("install.esd", session.SystemQuestions[1].LocalImageName);
    }

    [Fact]
    public async Task InteractiveModeAppliesTheEditionIndexChosenFromTheLocalImage()
    {
        var session = new FakeInteractiveSession();
        session.SystemAnswers.Enqueue(choice => choice with { EditionId = "Core", EditionIndex = 2 });
        var harness = new TestHarness(MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session);
        harness.Editions.Add(new WinPeImageEdition(2, "Windows 11 Home", "Core"));

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("Core", Assert.Single(session.SystemQuestions[0].LocalEditions!).EditionId);
        Assert.Equal(2, harness.AppliedRequest!.EditionIndex);
        Assert.Equal("Core", harness.AppliedRequest.EditionId);
        Assert.False(harness.NetworkCalled);
    }

    [Fact]
    public async Task InteractiveModeCanSwitchALocalImageMediaToDownloadWithTheNetworkTestOff()
    {
        var session = new FakeInteractiveSession { Confirm = false };
        session.SystemAnswers.Enqueue(choice => choice with { Source = WinPeImageSource.DownloadEsd, EditionId = "Professional" });
        var config = MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive };
        config = config with { Network = config.Network with { TestBeforeFormat = false } };
        var harness = new TestHarness(config, isWinPe: true, session)
        {
            DownloadImage = new WindowsImage(
                "win.esd", "pt-br", "x64", ["Professional"], 4 * GiB, ValidSha256, new Uri("https://dl.delivery.mp.microsoft.com/win.esd")),
        };

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(session.Confirmations == 1, result.Message);
        Assert.Equal(130, result.ExitCode);
        Assert.True(harness.NetworkCalled);
    }

    [Fact]
    public async Task InteractiveModeRunsOnlyTheExtrasLeftSelected()
    {
        var session = new FakeInteractiveSession();
        session.ExtrasAnswers.Enqueue(choice => new WinPeExtrasAnswer(
            choice with { FfuBackup = false, FinalAction = WinPePostInstallAction.Shutdown }));
        var harness = new TestHarness(MakeValidConfig(ffuEnabled: true) with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.True(result.Succeeded, result.Message);
        Assert.True(Assert.Single(session.ExtrasQuestions).HasFfuBackup);
        Assert.False(harness.FfuCalled);
        Assert.Equal(WinPePostInstallAction.Shutdown, result.ExecutedPowerAction);
    }

    [Fact]
    public async Task FailureBeforeExecutionSaysNoDiskWasChanged()
    {
        var session = new FakeInteractiveSession { Confirm = false };
        var harness = new TestHarness(MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive }, isWinPe: true, session);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.Equal("Esta tentativa não alterou nenhum disco.", result.DiskState);
        Assert.Equal(result.Message, result.Reason);
    }

    [Fact]
    public void StageOrderFollowsThePlanAndLeavesOutWhatIsOff()
    {
        var plan = new WinPePartitionPlan(
            WinPePartitionStrategyResolved.LocalMedia, MakeOsDisk(), [], WinPePartitionLayout.Gpt, 0,
            [
                new WinPePartitionStep(WinPePartitionStepKind.DownloadImage, "Baixar", false),
                new WinPePartitionStep(WinPePartitionStepKind.ShrinkAndCreateStagePartition, "Reservar", true),
                new WinPePartitionStep(WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout, "Particionar", true),
                new WinPePartitionStep(WinPePartitionStepKind.ApplyImage, "Aplicar", false),
            ],
            []);
        var config = MakeValidConfig();
        config = config with
        {
            AnswerFile = config.AnswerFile with { Mode = WinPeAnswerFileMode.None },
            Oem = config.Oem with { Enabled = false },
            Drivers = config.Drivers with { RelativePath = string.Empty },
        };

        Assert.Equal(
            [WinPeUiStage.Network, WinPeUiStage.Download, WinPeUiStage.Disk, WinPeUiStage.Apply, WinPeUiStage.Boot, WinPeUiStage.Restart],
            WinPeStageTracker.Order(config, plan, usesNetwork: true));
    }

    [Fact]
    public void LogExportCopiesTheLogsThatExist()
    {
        var root = Directory.CreateTempSubdirectory("winpe-log-").FullName;
        try
        {
            var log = Path.Combine(root, "winprovision-pe.log");
            File.WriteAllText(log, "linha");
            File.WriteAllText(Path.ChangeExtension(log, ".jsonl"), "{}");

            var copied = WinPeLogExport.Copy(log, Path.Combine(root, "dism.log"), Path.Combine(root, "destino"), DateTimeOffset.UnixEpoch);

            Assert.True(copied.IsSuccess, copied.Message);
            Assert.Equal(2, Directory.GetFiles(copied.Value!).Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InteractiveModeAsksTheSystemWhileDriversLoadAndOnlyThenProbesDisks()
    {
        var gate = new TaskCompletionSource();
        var session = new FakeInteractiveSession { Confirm = false };
        var config = MakeValidConfig() with { Mode = WinPeExecutionMode.Interactive };
        config = config with { Locale = config.Locale with { Keyboard = "0416:00010416" } };
        var harness = new TestHarness(config, isWinPe: true, session) { HoldPreparation = gate.Task };

        var run = harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs"));

        Assert.Single(session.SystemQuestions);
        Assert.False(harness.ProbeCalled);

        gate.SetResult();
        await run;

        Assert.True(harness.ProbeCalled);
    }

    [Fact]
    public async Task RetrySkipsTheFfuBackupThatWasAlreadyCaptured()
    {
        var harness = new TestHarness(MakeValidConfig(ffuEnabled: true), isWinPe: true);

        var result = await harness.Orchestrator.RunAsync(new WinPeAgentOptions(DryRun: false, LogDirectory: @"X:\Logs", SkipFfuBackup: true));

        Assert.True(result.Succeeded, result.Message);
        Assert.False(harness.FfuCalled);
    }

    private sealed class FakeInteractiveSession : IWinPeInteractiveSession
    {
        public bool Confirm { get; set; } = true;
        public Action<WinPeDiskQuestion>? OnDiskQuestion { get; set; }
        public bool Confirmed { get; private set; }
        public WinPeDiskQuestion? Question { get; private set; }
        public int DiskQuestions { get; private set; }
        public int Confirmations { get; private set; }
        public Queue<WinPeDiskAnswer> DiskAnswers { get; } = new();
        public Queue<WinPeConfirmChoice> ConfirmChoices { get; } = new();

        public Queue<Func<WinPeSystemChoice, WinPeSystemChoice>> SystemAnswers { get; } = new();
        public List<WinPeSystemQuestion> SystemQuestions { get; } = [];

        public Task<OperationResult<WinPeSystemChoice>> AskSystemAsync(WinPeSystemQuestion question, CancellationToken cancellationToken = default)
        {
            SystemQuestions.Add(question);
            return Task.FromResult(OperationResults.Ok(
                SystemAnswers.TryDequeue(out var scripted) ? scripted(question.Default) : question.Default));
        }

        public Task<OperationResult<WinPeDiskAnswer>> AskDiskAsync(WinPeDiskQuestion question, CancellationToken cancellationToken = default)
        {
            Question = question;
            DiskQuestions++;
            OnDiskQuestion?.Invoke(question);
            return Task.FromResult(OperationResults.Ok(
                DiskAnswers.TryDequeue(out var scripted) ? scripted : new WinPeDiskAnswer(0, WinPeWipeScope.OsDiskOnly)));
        }

        public Queue<Func<WinPeExtrasChoice, WinPeExtrasAnswer>> ExtrasAnswers { get; } = new();
        public List<WinPeExtrasQuestion> ExtrasQuestions { get; } = [];

        public Task<OperationResult<WinPeExtrasAnswer>> AskExtrasAsync(WinPeExtrasQuestion question, CancellationToken cancellationToken = default)
        {
            ExtrasQuestions.Add(question);
            return Task.FromResult(OperationResults.Ok(
                ExtrasAnswers.TryDequeue(out var scripted) ? scripted(question.Current) : new WinPeExtrasAnswer(question.Current)));
        }

        public Task<OperationResult<WinPeConfirmChoice>> ConfirmEraseAsync(WinPePartitionPlan plan, CancellationToken cancellationToken = default)
        {
            Confirmations++;
            if (ConfirmChoices.TryDequeue(out var choice))
                return Task.FromResult(OperationResults.Ok(choice));

            Confirmed = Confirm;
            return Task.FromResult(Confirm
                ? OperationResults.Ok(WinPeConfirmChoice.Erase)
                : OperationResults.Cancelled<WinPeConfirmChoice>("Sem confirmação."));
        }
    }

    [Fact]
    public async Task ConsoleCountdownGuardCancelsImmediatelyWhenEscapeKeyPressed()
    {
        var console = new FakeConsole(keysToPress: [new ConsoleKeyInfo('\x1b', ConsoleKey.Escape, false, false, false)]);
        var guard = new ConsoleWinPeCountdownGuard(console, (_, _) => Task.CompletedTask);
        var osDisk = MakeOsDisk();
        var plan = new WinPePartitionPlan(
            WinPePartitionStrategyResolved.LocalMedia, osDisk, [], WinPePartitionLayout.Gpt, 0, [], []);

        var res = await guard.WaitAsync(30, plan);

        Assert.Equal(OperationStatus.Cancelled, res.Status);
        Assert.Contains(console.Lines, l => l.Contains("Cancelado pelo usuário", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class TestHarness
    {
        public WinPePartitionPlannerTests.FakePartitionFileSystem PartitionFs { get; } = new();
        public List<string> ExecutedStages { get; } = [];
        public bool NetworkCalled { get; private set; }
        public bool ProbeCalled { get; private set; }
        public bool FfuCalled { get; private set; }
        public bool ApplyImageCalled { get; private set; }
        public WinPeImageApplyRequest? AppliedRequest { get; private set; }
        public List<WinPeImageEdition> Editions { get; } = [];
        public bool PostApplyCalled { get; private set; }
        public bool PowerActionCalled { get; private set; }
        public string? NetworkErrorMessage { get; set; }
        /// <summary>Segura o wpeutil da preparação, como um driver demorado.</summary>
        public Task? HoldPreparation { get; set; }
        public WindowsImage? DownloadImage { get; set; }
        public WinPeAgentOrchestrator Orchestrator { get; }

        public TestHarness(WinPeAutonomousConfig? config, bool isWinPe, IWinPeInteractiveSession? session = null)
        {
            var configFs = new FakeConfigFileSystem();
            if (config is not null)
                configFs.AddFile(@"M:\WinProvision\WinPE\winpe-config.json", WinPeConfigSerializer.SerializeConfig(config));

            var localFs = new FakeLocalImageFileSystem();
            localFs.AddFile(@"M:\sources\install.esd", 4 * GiB);
            PartitionFs.AddBinaryFile(@"M:\sources\install.esd", 4 * GiB, ValidSha256);

            var osDisk = MakeOsDisk();
            var mediaUsb = new WinPeDiskInfo(
                1, "USB Media", "USB-1", 64 * GiB, WinPeStorageBusType.Usb, true, null, null, false, false,
                WinPeDiskPartitionStyle.Gpt, 1, ["M:\\"]);
            var currentSnapshot = new WinPeDiskProbeSnapshot(
                WinPeFirmwareType.Uefi,
                null,
                [osDisk, mediaUsb],
                [new WinPeVolumeInfo("C:\\", [0]), new WinPeVolumeInfo("M:\\", [1])]);

            var runner = new FakeProcessRunner(options =>
            {
                if (options.FileName.EndsWith("diskpart.exe", StringComparison.OrdinalIgnoreCase))
                {
                    currentSnapshot = new WinPeDiskProbeSnapshot(
                        WinPeFirmwareType.Uefi,
                        null,
                        [osDisk with { PartitionCount = 4, VolumeRoots = ["S:\\", "W:\\", "R:\\"] }, mediaUsb],
                        [
                            new WinPeVolumeInfo("M:\\", [1]),
                            new WinPeVolumeInfo("S:\\", [0]),
                            new WinPeVolumeInfo("W:\\", [0]),
                            new WinPeVolumeInfo("R:\\", [0]),
                        ]);
                    PartitionFs.CreateDirectory(@"W:\Windows\Panther");
                }

                return new ProcessRunResult(0, string.Empty, string.Empty, false);
            });

            var env = new FakeRuntimeEnvironment(isWinPe, ["C:\\", "M:\\"]);
            var console = new FakeConsole();

            Orchestrator = new WinPeAgentOrchestrator(
                environment: env,
                configLoader: new WinPeConfigLoader(configFs),
                diskProbe: new FakeDiskProbe(() =>
                {
                    ProbeCalled = true;
                    return currentSnapshot;
                }),
                partitionCollector: new FakeOsPartitionCollector(),
                stageRecoveryDetector: new WinPeStageRecoveryDetector(PartitionFs),
                ffuBackupService: new FakeFfuService(() => FfuCalled = true),
                imageApplier: new FakeImageApplier(request => (ApplyImageCalled, AppliedRequest) = (true, request), Editions),
                countdownGuard: new FakeCountdownGuard(),
                postApplyService: new FakePostApplyService(() => PostApplyCalled = true),
                powerActionService: new FakePowerActionService(() => PowerActionCalled = true),
                processRunner: new HeldProcessRunner(runner, () => HoldPreparation),
                partitionFileSystem: PartitionFs,
                networkVerifier: (_, _, _) =>
                {
                    NetworkCalled = true;
                    if (NetworkErrorMessage is not null)
                        return Task.FromResult(OperationResults.Fail<WinPeNetworkCheckResult>(OperationErrorCode.NetworkUnavailable, NetworkErrorMessage));

                    return Task.FromResult(OperationResults.Ok(new WinPeNetworkCheckResult(["https://download.microsoft.com"], TimeSpan.FromSeconds(1))));
                },
                downloadImageIdentifier: (_, _) => Task.FromResult(DownloadImage is { } image
                    ? OperationResults.Ok(image)
                    : OperationResults.Fail<WindowsImage>(OperationErrorCode.NotSupported, "not used")),
                downloaderFactory: _ => null,
                localImageLocator: new WinPeLocalImageLocator(localFs),
                console: console,
                interactiveSession: session,
                onStageStarted: stage => ExecutedStages.Add(stage));
        }
    }

    private sealed class FakeRuntimeEnvironment(bool isWinPe, IReadOnlyList<string> roots) : IWinPeRuntimeEnvironment
    {
        public bool IsWinPe => isWinPe;
        public bool? IsOnBattery => false;
        public string SystemDirectory => @"X:\Windows\System32";
        public string DefaultLogDirectory => @"X:\Logs";
        public string? DismLogPath => null;
        public IReadOnlyList<string> GetMountedVolumeRoots() => roots;
    }

    private sealed class FakeConfigFileSystem : IWinPeConfigFileSystem
    {
        private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
        public void AddFile(string path, string content) => _files[path] = content;
        public bool FileExists(string path) => _files.ContainsKey(path);
        public long GetFileLength(string path) => _files[path].Length;
        public string ReadAllText(string path) => _files[path];
        public Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(ValidSha256);
    }

    private sealed class FakeLocalImageFileSystem : IWinPeLocalImageFileSystem
    {
        private readonly Dictionary<string, long> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

        public void AddFile(string path, long size)
        {
            _files[path] = size;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                _dirs.Add(dir);
        }

        public bool DirectoryExists(string path) => _dirs.Contains(path);
        public bool FileExists(string path) => _files.ContainsKey(path);
        public IReadOnlyList<string> EnumerateFiles(string directoryPath) =>
            _files.Keys.Where(k => string.Equals(Path.GetDirectoryName(k), directoryPath, StringComparison.OrdinalIgnoreCase)).ToList();
        public long GetFileLength(string path) => _files[path];
        public Stream OpenRead(string path) => new MemoryStream();
    }

    private sealed class FakeDiskProbe(Func<WinPeDiskProbeSnapshot> provider) : IWinPeDiskProbe
    {
        public Task<OperationResult<WinPeDiskProbeSnapshot>> ProbeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(provider()));
    }

    private sealed class FakeOsPartitionCollector : IWinPeOsPartitionCollector
    {
        public Task<OperationResult<WinPeOsPartitionsSnapshot>> CollectAsync(WinPeDiskInfo osDisk, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new WinPeOsPartitionsSnapshot(
                [new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", false, 50000, 100 * GiB)],
                HasBitLockerOnOsDisk: false,
                Warnings: [])));
    }

    private sealed class FakeFfuService(Action onCalled) : IWinPeFfuBackupService
    {
        public Task<OperationResult<WinPeFfuBackupResult>> CaptureAsync(
            WinPeFfuBackupRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            onCalled();
            return Task.FromResult(OperationResults.Ok(new WinPeFfuBackupResult(
                WinPeFfuBackupOutcome.Captured, true, false, [@"M:\Backups\backup.ffu"], [])));
        }
    }

    private sealed class FakeImageApplier(Action<WinPeImageApplyRequest> onCalled, IReadOnlyList<WinPeImageEdition> editions) : IWinPeImageApplier
    {
        public Task<OperationResult<IReadOnlyList<WinPeImageEdition>>> ListEditionsAsync(string imagePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(editions));

        public Task<OperationResult> ApplyAsync(WinPeImageApplyRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            onCalled(request);
            return Task.FromResult(OperationResult.Ok());
        }
    }

    private sealed class FakeCountdownGuard : IWinPeCountdownGuard
    {
        public Task<OperationResult> WaitAsync(int seconds, WinPePartitionPlan plan, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());
    }

    private sealed class FakePostApplyService(Action onCalled) : IWinPePostApplyService
    {
        public Task<OperationResult<WinPePostApplyResult>> ApplyAsync(
            WinPePostApplyRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            onCalled();
            return Task.FromResult(OperationResults.Ok(new WinPePostApplyResult(
                true, true, [@"W:\Windows\Panther\unattend.xml"], true, @"W:\Windows\Panther\winprovision-media-stamp.json", [])));
        }
    }

    private sealed class FakePowerActionService(Action onCalled) : IWinPePowerActionService
    {
        public Task<OperationResult> ExecuteAsync(
            WinPePostInstallAction action,
            int countdownSeconds,
            bool pauseBeforeReboot,
            CancellationToken cancellationToken = default)
        {
            onCalled();
            return Task.FromResult(OperationResult.Ok());
        }
    }

    private sealed class FakeProcessRunner(Func<ProcessRunOptions, ProcessRunResult> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(options));
    }

    private sealed class HeldProcessRunner(IProcessRunner inner, Func<Task?> hold) : IProcessRunner
    {
        public async Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            if (options.FileName.EndsWith("wpeutil.exe", StringComparison.OrdinalIgnoreCase) && hold() is { } pending)
                await pending;

            return await inner.RunAsync(options, cancellationToken);
        }
    }

    private sealed class FakeConsole(IEnumerable<ConsoleKeyInfo>? keysToPress = null) : IWinPeConsole
    {
        private readonly Queue<ConsoleKeyInfo> _keys = new(keysToPress ?? []);
        public List<string> Lines { get; } = [];
        public void WriteLine(string message) => Lines.Add(message);
        public void Write(string message) => Lines.Add(message);
        public bool IsInputRedirected => false;
        public bool KeyAvailable => _keys.Count > 0;
        public ConsoleKeyInfo ReadKey(bool intercept) => _keys.Dequeue();
    }
}
