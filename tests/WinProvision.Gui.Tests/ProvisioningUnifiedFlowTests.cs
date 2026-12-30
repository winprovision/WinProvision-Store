using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Sync;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-315/671: a jornada única de seis etapas (stepper, Office v2, exportação unificada e selo da nuvem).</summary>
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

    [Fact]
    public void StepperCanJumpToAnyStepAndLabelsTheNextOne()
    {
        var vm = Create();

        vm.Steps[2].Go.Execute(null);
        Assert.True(vm.IsSystemStep);
        Assert.Equal("Próximo: Personalização", vm.NextLabel);
        Assert.Equal([true, true, false, false, false, false], vm.Steps.Select(s => s.IsDone));
        Assert.True(vm.Steps[2].IsActive);

        vm.GoToStep(99);
        Assert.True(vm.IsApplyStep);
        Assert.Equal("", vm.NextLabel);
    }

    [Fact]
    public async Task OfficeUsesOneSourceAtATimeAndAlwaysSavesAValidProfile()
    {
        var vm = Create();
        Assert.False(vm.OfficeEnabled);

        vm.OfficeEnabled = true;
        vm.OfficeChannelIndex = 1;
        vm.OfficeArchitectureIndex = 1;
        vm.OfficeApps.First(a => a.Name == "Access").Toggle.Execute(null);
        var office = vm.SelectedProfile.Profile.Software.Office!;
        Assert.NotNull(office.ProductId);
        Assert.Equal("Current", office.Channel);
        Assert.Equal(OfficeArchitecture.X86, office.Architecture);
        Assert.Equal(["Access"], office.ExcludedApps);
        Assert.True(vm.ShowOfficeHere);

        var xml = Path.Combine(_directory, "configuration.xml");
        await File.WriteAllTextAsync(xml, "<Configuration/>");
        await vm.ChooseOfficeFileAsync(xml);

        office = vm.SelectedProfile.Profile.Software.Office!;
        Assert.NotNull(office.ConfigurationFile?.Sha256);
        Assert.False(office.HasDeclarativeFields);
        Assert.True(vm.ShowOfficeFile);
        Assert.False(vm.ShowOfficeHere);
        Assert.Empty(ProvisioningProfileValidator.Validate(vm.SelectedProfile.Profile));

        vm.UseOfficeHereCommand.Execute(null);
        office = vm.SelectedProfile.Profile.Software.Office!;
        Assert.Null(office.ConfigurationFile);
        Assert.NotNull(office.ProductId);
        Assert.Empty(ProvisioningProfileValidator.Validate(vm.SelectedProfile.Profile));

        vm.OfficeEnabled = false;
        Assert.Null(vm.SelectedProfile.Profile.Software.Office);
    }

    [Fact]
    public async Task CancellingTheOfficeDialogRestoresTheSectionAndExportWritesTheXml()
    {
        var vm = Create();
        vm.ShowOffice = () =>
        {
            vm.OfficeArchitectureIndex = 1;
            return Task.FromResult(false);
        };
        await vm.ConfigureOfficeCommand.ExecuteAsync(null);
        Assert.False(vm.OfficeEnabled);

        vm.ShowOffice = () => Task.FromResult(true);
        await vm.ConfigureOfficeCommand.ExecuteAsync(null);
        Assert.True(vm.OfficeEnabled);
        Assert.Contains("Word", vm.OfficeSummary);

        var target = Path.Combine(_directory, "office.xml");
        vm.PickSave = _ => Task.FromResult<string?>(target);
        await vm.ExportOfficeXmlCommand.ExecuteAsync(null);
        Assert.Contains("<Configuration>", await File.ReadAllTextAsync(target), StringComparison.Ordinal);
    }

    [Fact]
    public void ReviewShowsFourCardsThatLeadBackToTheirSteps()
    {
        var vm = Create();
        vm.GoToStep(ProvisioningViewModel.ApplyStep);

        Assert.Equal(4, vm.ReviewCards.Count);
        Assert.All(vm.ReviewCards, card => Assert.NotEqual("", card.Summary));
        Assert.True(vm.HasReviewAlerts);

        vm.ReviewCards[1].Go.Execute(null);
        Assert.Equal(ProvisioningViewModel.SystemStep, vm.StepIndex);
    }

    [Fact]
    public async Task ExportingTheAutounattendEmbedsTheFirstLogonForTheSelectedProfile()
    {
        var vm = Create();
        var target = Path.Combine(_directory, "autounattend.xml");
        vm.Unattend.PickSave = (_, _) => Task.FromResult<string?>(target);

        await vm.ExportAutounattendCommand.ExecuteAsync(null);

        var xml = await File.ReadAllTextAsync(target);
        Assert.Contains(UnattendFirstLogonBuilder.Marker, xml, StringComparison.Ordinal);
        Assert.Contains("collection apply $folder", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("FromBase64String", xml, StringComparison.Ordinal);
        Assert.DoesNotContain(_directory, xml, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(vm.SelectedProfile.Path));
    }

    [Fact]
    public async Task GeneratingTheIsoUsesTheSameAnswerFile()
    {
        var vm = Create();
        var target = Path.Combine(_directory, "unattend.iso");
        vm.Unattend.PickSave = (_, _) => Task.FromResult<string?>(target);

        await vm.GenerateIsoCommand.ExecuteAsync(null);

        Assert.True(new FileInfo(target).Length > 0);
        Assert.Contains(UnattendFirstLogonBuilder.Marker, vm.Unattend.PreviewText(), StringComparison.Ordinal);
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
    public void ReadinessChecklistCoversTheFourTechnicalSections()
    {
        var vm = Create();

        Assert.Equal(4, vm.Readiness.Count);
        Assert.True(vm.Readiness[1].IsOk);

        vm.Unattend.PagingMode = vm.Unattend.PagingModes.Single(m => m.Value is UnattendPagingFileMode.Custom);
        vm.Unattend.PagingInitialMb = 4096;
        vm.Unattend.PagingMaximumMb = 1024;
        Assert.False(vm.Readiness[1].IsOk);
        Assert.False(vm.IsReady);

        var pagingProblem = Assert.Single(vm.Unattend.Problems, p => p.Tab == (int)UnattendSection.System);
        Assert.False(vm.Unattend.IsStorageExpanded);
        vm.GoToStep(ProvisioningViewModel.ApplyStep);
        vm.Unattend.OpenProblemCommand.Execute(pagingProblem);
        Assert.Equal(ProvisioningViewModel.SystemStep, vm.StepIndex);
        Assert.True(vm.Unattend.IsStorageExpanded);
    }

    [Fact]
    public void ReviewSystemCardIncludes8Dot3AndPagingFile()
    {
        var vm = Create();
        vm.Unattend.Disable8Dot3 = true;
        vm.Unattend.PagingMode = vm.Unattend.PagingModes.Single(m => m.Value is UnattendPagingFileMode.None);

        var summary = vm.ReviewCards[1].Summary;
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
}
