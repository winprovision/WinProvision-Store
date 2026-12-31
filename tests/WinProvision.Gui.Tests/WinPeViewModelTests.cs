using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Gui.Shared.Controls;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class WinPeViewModelTests
{
    private const string KitsRoot = @"C:\Program Files (x86)\Windows Kits\10";
    private const string DismPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe";
    private const string WinPePath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\en-us\winpe.wim";
    private const string OscdimgPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe";

    [Fact]
    public void InitialStateShowsNotCheckedAndHidesInstallAction()
    {
        var vm = new WinPeViewModel(new FakeDetector(ReadyStatus()), new FakeInstaller());

        Assert.False(vm.HasStatus);
        Assert.False(vm.IsReady);
        Assert.False(vm.CanShowInstallAction);
        Assert.False(vm.IsBusy);
        Assert.False(vm.HasError);
        Assert.Equal(WinPeRequiredVersions.AdkAndWinPeVersion, vm.RequiredVersion);
        Assert.Equal(3, vm.Components.Count);
        Assert.Equal(
            [WinPeComponentKind.DeploymentTools, WinPeComponentKind.WinPeAddon, WinPeComponentKind.Oscdimg],
            vm.Components.Select(c => c.Kind).ToArray());
    }

    [Fact]
    public async Task OnEnterAsyncPopulatesReadyEnvironmentAndHidesInstallButton()
    {
        var vm = new WinPeViewModel(new FakeDetector(ReadyStatus()), new FakeInstaller());

        await vm.OnEnterAsync();

        Assert.True(vm.HasStatus);
        Assert.True(vm.IsReady);
        Assert.False(vm.CanShowInstallAction);
        Assert.False(vm.HasError);
        Assert.Equal(StatusBadgeSeverity.Success, vm.HealthTone);
        Assert.Equal(WinPeRequiredVersions.AdkAndWinPeVersion, vm.RequiredVersion);
        Assert.Equal(KitsRoot, vm.KitsRoot);
        Assert.True(vm.HasKitsRoot);
        Assert.NotEmpty(vm.StatusMessage);

        Assert.Equal(3, vm.Components.Count);
        Assert.All(vm.Components, component =>
        {
            Assert.True(component.IsInstalled);
            Assert.Equal(StatusBadgeSeverity.Success, component.StateTone);
            Assert.Equal(WinPeRequiredVersions.AdkAndWinPeVersion, component.VersionText);
        });
        Assert.Equal(DismPath, vm.Components[0].PathText);
        Assert.Equal(WinPePath, vm.Components[1].PathText);
        Assert.Equal(OscdimgPath, vm.Components[2].PathText);
    }

    [Theory]
    [InlineData(WinPeEnvironmentHealth.Missing, StatusBadgeSeverity.Error)]
    [InlineData(WinPeEnvironmentHealth.Partial, StatusBadgeSeverity.Warning)]
    [InlineData(WinPeEnvironmentHealth.Outdated, StatusBadgeSeverity.Warning)]
    [InlineData(WinPeEnvironmentHealth.VersionMismatch, StatusBadgeSeverity.Error)]
    [InlineData(WinPeEnvironmentHealth.UnsupportedLine, StatusBadgeSeverity.Error)]
    public async Task CheckAsyncWhenNotReadyShowsInstallButtonAndOverallMessage(
        WinPeEnvironmentHealth health,
        StatusBadgeSeverity expectedTone)
    {
        var status = new WinPeEnvironmentStatus(
            health,
            KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, health != WinPeEnvironmentHealth.Missing, DismPath, "10.1.26100.2454"),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, false, Detail: "Complemento ausente."),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, false),
            WinPeRequiredVersions.AdkAndWinPeVersion,
            "Mensagem geral de diagnóstico.");
        var vm = new WinPeViewModel(new FakeDetector(status), new FakeInstaller());

        await vm.CheckAsync();

        Assert.True(vm.HasStatus);
        Assert.False(vm.IsReady);
        Assert.True(vm.CanShowInstallAction);
        Assert.False(vm.HasError);
        Assert.Equal(expectedTone, vm.HealthTone);
        Assert.Equal("Mensagem geral de diagnóstico.", vm.StatusMessage);
        Assert.False(vm.Components[1].IsInstalled);
        Assert.Equal(StatusBadgeSeverity.Error, vm.Components[1].StateTone);
        Assert.Equal("Complemento ausente.", vm.Components[1].Detail);
        Assert.True(vm.Components[1].HasDetail);
    }

    [Fact]
    public async Task CheckAsyncWhenDetectorThrowsShowsVisibleError()
    {
        var detector = new FakeDetector(() => throw new InvalidOperationException("Falha no registro."));
        var vm = new WinPeViewModel(detector, new FakeInstaller());

        await vm.CheckAsync();

        Assert.False(vm.IsBusy);
        Assert.True(vm.HasError);
        Assert.Equal(StatusBadgeSeverity.Error, vm.HealthTone);
        Assert.Contains("Falha no registro.", vm.ErrorMessage);
    }

    [Fact]
    public async Task InstallOrRepairAsyncReportsProgressThenRefreshesStatus()
    {
        var detector = new FakeDetector(MissingStatus(), ReadyStatus());
        var installer = new FakeInstaller((status, progress, _) =>
        {
            progress?.Report(new OperationProgress("winpe.adk", 25, "Instalando Windows ADK..."));
            progress?.Report(new OperationProgress("winpe.addon", 75, "Instalando complemento WinPE..."));
            return Task.FromResult(OperationResult.Ok("Ambiente instalado."));
        });
        var vm = new WinPeViewModel(detector, installer);

        await vm.CheckAsync();
        Assert.True(vm.CanShowInstallAction);

        var sawProgress = false;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WinPeViewModel.ProgressValue) && vm.ProgressValue >= 75)
                sawProgress = true;
        };

        await vm.InstallOrRepairAsync();

        Assert.True(sawProgress);
        Assert.Equal(2, detector.Calls);
        Assert.Equal(1, installer.Calls);
        Assert.True(vm.IsReady);
        Assert.False(vm.CanShowInstallAction);
        Assert.False(vm.HasError);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task InstallOrRepairAsyncShowsFailureMessageWhenInstallerFails()
    {
        var vm = new WinPeViewModel(
            new FakeDetector(MissingStatus()),
            new FakeInstaller((_, _, _) => Task.FromResult(OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, "Erro simulado no WinGet."))));

        await vm.CheckAsync();
        await vm.InstallOrRepairAsync();

        Assert.False(vm.IsBusy);
        Assert.True(vm.HasError);
        Assert.Equal("Erro simulado no WinGet.", vm.ErrorMessage);
        Assert.True(vm.CanShowInstallAction);
    }

    [Fact]
    public async Task InstallOrRepairAsyncShowsElevationMessageWhenRequired()
    {
        var vm = new WinPeViewModel(
            new FakeDetector(MissingStatus()),
            new FakeInstaller((_, _, _) => Task.FromResult(OperationResult.ElevationRequired(string.Empty))));

        await vm.CheckAsync();
        await vm.InstallOrRepairAsync();

        Assert.False(vm.IsBusy);
        Assert.True(vm.HasError);
        Assert.NotEmpty(vm.ErrorMessage);
    }

    [Fact]
    public async Task InstallOrRepairAsyncCanBeCancelledWithoutError()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installer = new FakeInstaller(async (_, _, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return OperationResult.Ok();
        });
        var vm = new WinPeViewModel(new FakeDetector(MissingStatus()), installer);

        await vm.CheckAsync();
        var installTask = vm.InstallOrRepairAsync();
        await started.Task;

        Assert.True(vm.IsBusy);
        Assert.True(vm.CancelCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);
        await installTask;

        Assert.False(vm.IsBusy);
        Assert.False(vm.HasError);
        Assert.NotEmpty(vm.StatusMessage);
    }

    [Fact]
    public async Task CheckAsyncCanBeCancelledWithoutError()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var detector = new FakeDetector(async ct =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return ReadyStatus();
        });
        var vm = new WinPeViewModel(detector, new FakeInstaller());

        var checkTask = vm.CheckAsync();
        await started.Task;

        Assert.True(vm.IsBusy);
        vm.CancelCommand.Execute(null);
        await checkTask;

        Assert.False(vm.IsBusy);
        Assert.False(vm.HasError);
        Assert.NotEmpty(vm.StatusMessage);
    }

    [Fact]
    public async Task InstallOrRepairAsyncDoesNothingWhenReadyOrNotChecked()
    {
        var installer = new FakeInstaller();
        var vm = new WinPeViewModel(new FakeDetector(ReadyStatus()), installer);

        await vm.InstallOrRepairAsync();
        Assert.Equal(0, installer.Calls);
        Assert.True(vm.HasError);

        await vm.CheckAsync();
        Assert.False(vm.HasError);
        await vm.InstallOrRepairAsync();
        Assert.Equal(0, installer.Calls);
    }

    [Fact]
    public async Task OnEnterAsyncDoesNotInterruptRunningCheck()
    {
        var gate = new TaskCompletionSource<WinPeEnvironmentStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var detector = new FakeDetector(_ => gate.Task);
        var vm = new WinPeViewModel(detector, new FakeInstaller());

        var first = vm.CheckAsync();
        await vm.OnEnterAsync();
        gate.SetResult(ReadyStatus());
        await first;

        Assert.Equal(1, detector.Calls);
    }

    private static WinPeEnvironmentStatus ReadyStatus() =>
        new(
            WinPeEnvironmentHealth.Ready,
            KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, DismPath, WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, WinPePath, WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, OscdimgPath, WinPeRequiredVersions.AdkAndWinPeVersion),
            WinPeRequiredVersions.AdkAndWinPeVersion);

    private static WinPeEnvironmentStatus MissingStatus() =>
        new(
            WinPeEnvironmentHealth.Missing,
            null,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, false, Detail: "ADK ausente."),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, false, Detail: "Complemento WinPE ausente."),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, false, Detail: "oscdimg.exe ausente."),
            WinPeRequiredVersions.AdkAndWinPeVersion,
            "Windows ADK não encontrado.");

    internal sealed class FakeDetector : IWinPeEnvironmentDetector
    {
        private readonly Func<CancellationToken, Task<WinPeEnvironmentStatus>> _detect;

        public FakeDetector(params WinPeEnvironmentStatus[] sequence)
        {
            var index = 0;
            _detect = _ =>
            {
                var status = sequence[Math.Min(index, sequence.Length - 1)];
                index++;
                return Task.FromResult(status);
            };
        }

        public FakeDetector(Func<CancellationToken, Task<WinPeEnvironmentStatus>> detect) => _detect = detect;

        public FakeDetector(Func<WinPeEnvironmentStatus> detect) => _detect = _ => Task.FromResult(detect());

        public int Calls { get; private set; }

        public Task<WinPeEnvironmentStatus> DetectAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return _detect(cancellationToken);
        }
    }

    internal sealed class FakeInstaller : IWinPePrerequisiteInstaller
    {
        private readonly Func<WinPeEnvironmentStatus, IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>> _install;

        public FakeInstaller(
            Func<WinPeEnvironmentStatus, IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>? install = null)
        {
            _install = install ?? ((_, _, _) => Task.FromResult(OperationResult.Ok()));
        }

        public int Calls { get; private set; }

        public Task<OperationResult> InstallOrRepairAsync(
            WinPeEnvironmentStatus status,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return _install(status, progress, cancellationToken);
        }
    }
}
