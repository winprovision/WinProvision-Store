using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Sync;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-315/671: as etapas da aba Configurações (stepper, exportação unificada e selo da nuvem).</summary>
public sealed class ProvisioningUnifiedFlowTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-unified-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class FakeSync : ICloudSyncService
    {
        public CloudSyncState State { get; set; } = CloudSyncState.Synced;
        public event Action? StateChanged { add { } remove { } }
        public event Action? LocalFilesChanged { add { } remove { } }
        public void NotifyChanged() { }
        public Task<OperationResult> SyncNowAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
        public Task<OperationResult> PullAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(OperationResult.Ok());
    }

    private ProvisioningViewModel Create(ICloudSyncService? sync = null) => new(
        (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory,
        new ProvisioningLog(Path.Combine(_directory, "provisioning.log")), sync);

    /// <summary>O primeiro logon aplica só a coleção: a faixa do ciclo não pode prometer o perfil.</summary>
    [Fact]
    public void TheCycleStripEndsWithTheCollection()
    {
        var view = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Apps", "WinProvision.Gui", "Features", "Provisioning", "ProvisioningProfilesView.axaml"));

        Assert.Contains("{t:Translate Collection applied}", view);
        Assert.DoesNotContain("{t:Translate Profile applied}", view);
    }

    [Fact]
    public void StepperCanJumpToAnyStepAndLabelsTheNextOne()
    {
        var vm = Create();

        vm.Steps[1].Go.Execute(null);
        Assert.True(vm.IsSystemStep);
        Assert.Equal("Próximo: Personalização", vm.NextLabel);
        Assert.Equal([true, false, false, false], vm.Steps.Select(s => s.IsDone));
        Assert.True(vm.Steps[1].IsActive);

        vm.GoToStep(99);
        Assert.True(vm.IsApplyStep);
        Assert.Equal("", vm.NextLabel);
    }

    [Fact]
    public void ReviewShowsTheProfileCardsThatLeadBackToWhereEachIsEdited()
    {
        var vm = Create();
        vm.GoToStep(ProvisioningViewModel.ApplyStep);

        Assert.Equal(2, vm.ReviewCards.Count);
        Assert.All(vm.ReviewCards, card => Assert.NotEqual("", card.Summary));
        Assert.True(vm.HasReviewAlerts);

        vm.ReviewCards[0].Go.Execute(null);
        Assert.Equal(ProvisioningViewModel.SystemStep, vm.StepIndex);

        vm.ReviewCards[1].Go.Execute(null);
        Assert.Equal(ProvisioningViewModel.PersonalizationStep, vm.StepIndex);
    }

    [Fact]
    public async Task ExportingTheAutounattendCarriesNoAppOrProfileCommands()
    {
        var vm = Create();
        var target = Path.Combine(_directory, "autounattend.xml");
        vm.Unattend.PickSave = (_, _) => Task.FromResult<string?>(target);

        await vm.ExportAutounattendCommand.ExecuteAsync(null);

        var xml = await File.ReadAllTextAsync(target);
        Assert.DoesNotContain("collection apply", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("FromBase64String", xml, StringComparison.Ordinal);
        Assert.DoesNotContain(_directory, xml, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(vm.SelectedProfile.Path));
    }

    [Fact]
    public void AScriptProblemTakesAwayTheReadyState()
    {
        var vm = Create();
        Assert.True(vm.Readiness[0].IsOk);

        vm.Unattend.ScriptText = "a\u0001b";

        Assert.False(vm.Readiness[0].IsOk);
    }

    [Theory]
    [InlineData(CloudSyncState.Synced, "Sincronizado")]
    [InlineData(CloudSyncState.Syncing, "Sincronizando…")]
    [InlineData(CloudSyncState.PendingOffline, "Aguardando conexão")]
    [InlineData(CloudSyncState.Error, "Erro ao sincronizar")]
    [InlineData(CloudSyncState.Disabled, "Perfil local")]
    public void CloudBadgeReflectsTheRealSyncStateWithoutMentioningGist(CloudSyncState state, string expected)
    {
        var vm = Create(new FakeSync { State = state });

        Assert.Equal(expected, vm.SyncText);
        Assert.DoesNotContain("gist", vm.SyncText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gist", vm.CloudSyncText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadinessChecklistCoversTheThreeTechnicalSections()
    {
        var vm = Create();

        Assert.Equal(3, vm.Readiness.Count);
        Assert.True(vm.Readiness[0].IsOk);
        Assert.True(vm.Readiness[1].IsOk);

        vm.Unattend.PagingMode = vm.Unattend.PagingModes.Single(m => m.Value is UnattendPagingFileMode.Custom);
        vm.Unattend.PagingInitialMb = 4096;
        vm.Unattend.PagingMaximumMb = 1024;
        // A paginação vai no autounattend.xml: pesa na Instalação, não nos ajustes do perfil.
        Assert.False(vm.Readiness[0].IsOk);
        Assert.True(vm.Readiness[1].IsOk);

        var pagingProblem = Assert.Single(vm.Unattend.Problems, p => p.Tab == (int)UnattendSection.System);
        Assert.False(vm.Unattend.IsStorageExpanded);
        var windows = 0;
        vm.OpenWindows = () => windows++;
        vm.Unattend.OpenProblemCommand.Execute(pagingProblem);
        Assert.Equal(1, windows);
        Assert.True(vm.Unattend.IsStorageExpanded);
    }

    [Fact]
    public void InstallationSummaryIncludes8Dot3AndPagingFile()
    {
        var vm = Create();
        vm.Unattend.Disable8Dot3 = true;
        vm.Unattend.PagingMode = vm.Unattend.PagingModes.Single(m => m.Value is UnattendPagingFileMode.None);

        var summary = vm.InstallationSummary;
        Assert.Contains("8.3", summary, StringComparison.Ordinal);
        Assert.Contains(vm.Unattend.PagingMode.Label, summary, StringComparison.Ordinal);
    }

    [Fact]
    public void ProvisioningPageSourcesDoNotMentionGist()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Apps", "WinProvision.Gui", "Features", "Provisioning"));
        var offenders = Directory.EnumerateFiles(root, "*.axaml")
            .Where(file => File.ReadAllText(file).Contains("gist", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void SettingsTabIsFlattenedAndKeepsProfilesCloudAndFooterActions()
    {
        var view = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Apps", "WinProvision.Gui", "Features", "Provisioning", "ProvisioningPageView.axaml"));

        var actions = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Apps", "WinProvision.Gui", "Features", "Provisioning", "ProvisioningTabActionsView.axaml"));

        Assert.DoesNotContain("pv-step", view, StringComparison.Ordinal);
        // Perfil, importação e nuvem ficam na linha das abas.
        Assert.Contains("NewProfileCommand", actions, StringComparison.Ordinal);
        Assert.Contains("ImportJsonCommand", actions, StringComparison.Ordinal);
        Assert.Contains("SyncNowCommand", actions, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding Cards}\"", view, StringComparison.Ordinal);
        Assert.Contains("ProvisioningGeneralView", view, StringComparison.Ordinal);
        Assert.Contains("ProvisioningAppearanceView", view, StringComparison.Ordinal);
        Assert.Contains("ApplyToNewUsers", view, StringComparison.Ordinal);
        Assert.Contains("OpenHistoryPageCommand", view, StringComparison.Ordinal);
        Assert.Contains("OpenLogsPageCommand", view, StringComparison.Ordinal);
        Assert.Contains("ApplyCommand", view, StringComparison.Ordinal);
    }
}
