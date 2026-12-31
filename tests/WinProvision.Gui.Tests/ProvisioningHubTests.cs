using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Orchestration;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-714: a página única de Provisionamento e as suas quatro abas.</summary>
public sealed class ProvisioningHubTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-hub-").FullName;
    private readonly MultiProviderOrchestrator _orchestrator = new(new ProviderRegistry());

    private static readonly WinPeEnvironmentStatus Missing = new(
        WinPeEnvironmentHealth.Missing,
        null,
        new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, false),
        new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, false),
        new WinPeComponentStatus(WinPeComponentKind.Oscdimg, false),
        WinPeRequiredVersions.AdkAndWinPeVersion);

    public void Dispose()
    {
        _orchestrator.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private ProvisioningHubViewModel Create(WinPeViewModelTests.FakeDetector detector) => new(
        new ProvisioningViewModel(
            (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory,
            new ProvisioningLog(Path.Combine(_directory, "provisioning.log"))),
        new AppViewModel(_orchestrator, (_, _, _, _) => throw new NotSupportedException()),
        new WinPeViewModel(detector, new WinPeViewModelTests.FakeInstaller((_, _, _) => Task.FromResult(OperationResult.Ok())), action => action()));

    [Fact]
    public async Task ItOpensOnSettingsAndOnlyChecksTheAdkOnTheMediaTab()
    {
        var detector = new WinPeViewModelTests.FakeDetector(() => Missing);
        var hub = Create(detector);

        hub.OnEnter();
        Assert.Equal(ProvisioningHubViewModel.SettingsTab, hub.SelectedTab);
        hub.SelectedTab = ProvisioningHubViewModel.ProgramsTab;
        Assert.Equal(0, detector.Calls);

        hub.SelectedTab = ProvisioningHubViewModel.MediaTab;
        await Idle(hub);
        Assert.Equal(1, detector.Calls);

        // Voltar à página com a aba aberta verifica de novo, como a antiga página WinPE.
        hub.OnEnter();
        await Idle(hub);
        Assert.Equal(2, detector.Calls);
    }

    // A verificação roda fora da thread de quem chamou.
    private static async Task Idle(ProvisioningHubViewModel hub)
    {
        for (var i = 0; hub.WinPe.IsBusy && i < 500; i++)
            await Task.Delay(10);
        Assert.False(hub.WinPe.IsBusy);
    }

    [Fact]
    public void ChangingTheAnswerFileRefreshesTheReview()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        var changed = new List<string?>();
        hub.Settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        hub.Settings.Unattend.PreventDeviceEncryption = !hub.Settings.Unattend.PreventDeviceEncryption;

        Assert.Contains(nameof(ProvisioningViewModel.ReviewCards), changed);
        Assert.Contains(nameof(ProvisioningViewModel.ReviewAlerts), changed);
        Assert.Contains(nameof(ProvisioningViewModel.HasReviewAlerts), changed);
    }

    [Fact]
    public void TheInstallationCardOpensTheWindowsTabAndKeepsTheStep()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        hub.Settings.GoToStep(ProvisioningViewModel.ApplyStep);

        hub.Settings.ReviewCards[0].Go.Execute(null);

        Assert.Equal(ProvisioningHubViewModel.WindowsTab, hub.SelectedTab);
        Assert.Equal(ProvisioningViewModel.ApplyStep, hub.Settings.StepIndex);
    }
}
