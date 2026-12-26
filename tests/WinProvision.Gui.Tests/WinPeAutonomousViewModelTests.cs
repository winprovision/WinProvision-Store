using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Gui.Features.WinPe;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class WinPeAutonomousViewModelTests
{
    private const string KitsRoot = @"C:\Program Files (x86)\Windows Kits\10";
    private const string DismPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe";
    private const string WinPePath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\en-us\winpe.wim";
    private const string OscdimgPath = @"C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe";

    [Fact]
    public async Task GenerateIsDisabledWhileConfigOrEnvironmentIsInvalidAndShowsValidatorErrors()
    {
        var mediaClient = new FakeMediaClient();
        var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient);

        // Antes de verificar ADK: botão desabilitado com erro de ADK.
        Assert.False(vm.CanGenerate);
        Assert.False(vm.GenerateMediaCommand.CanExecute(null));
        Assert.Contains(vm.ValidationErrors, e => e.Code == "winpe.adk.notReady");

        await vm.CheckAsync();

        // Padrão é USB sem pendrive selecionado -> inválido.
        Assert.False(vm.CanGenerate);
        Assert.Contains(vm.ValidationErrors, e => e.Code == "ui.usb.required");

        // Muda para ISO sem caminho -> inválido.
        vm.Config.OutputTarget = vm.Config.OutputTargets.First(c => c.Value == WinPeOutputTarget.Iso);
        Assert.False(vm.CanGenerate);
        Assert.Contains(vm.ValidationErrors, e => e.Code == "ui.iso.required");

        // Preenche ISO válido, mas ativa proxy sem URL -> erro do WinPeConfigValidator.
        vm.Config.IsoOutputPath = @"C:\Temp\WinProvision-WinPE.iso";
        vm.Config.ProxyEnabled = true;
        vm.Config.ProxyUrl = string.Empty;
        Assert.False(vm.CanGenerate);
        Assert.Contains(vm.ValidationErrors, e => e.Code == "network.proxy.url");

        // Corrige proxy -> tudo válido e botão habilitado.
        vm.Config.ProxyUrl = "http://proxy.local:8080";
        Assert.Empty(vm.ValidationErrors);
        Assert.True(vm.CanGenerate);
        Assert.True(vm.GenerateMediaCommand.CanExecute(null));
    }

    [Fact]
    public async Task UsbRefreshNeverPreselectsDiskAndRefusedDisksAreVisibleButNotSelectable()
    {
        var eligible = EligibleUsb(diskNumber: 2, model: "SanDisk Ultra", serial: "SN-002", sizeBytes: 32L * 1024 * 1024 * 1024, roots: [@"E:\"]);
        var refused = RefusedDisk(diskNumber: 0, model: "Samsung NVMe", reason: "Disco não está conectado via USB.");

        var usbCreator = new FakeUsbMediaCreator(eligible, refused);
        var inspector = new FakeVolumeInspector(new Dictionary<string, WinPeVolumeSummary>(StringComparer.OrdinalIgnoreCase)
        {
            [@"E:\"] = new(@"E:\", "BACKUP", 4L * 1024 * 1024 * 1024, 32L * 1024 * 1024 * 1024, ["Fotos", "Docs.zip"], false, true),
        });

        var vm = CreateViewModel(ReadyStatus(), usbCreator: usbCreator, volumeInspector: inspector);
        await vm.Usb.RefreshAsync();

        Assert.Equal(2, vm.Usb.Candidates.Count);
        Assert.Null(vm.Usb.SelectedCandidate);

        var eligibleItem = vm.Usb.Candidates.Single(c => c.DiskNumber == 2);
        var refusedItem = vm.Usb.Candidates.Single(c => c.DiskNumber == 0);

        Assert.True(eligibleItem.IsEligible);
        Assert.Contains(eligibleItem.VolumeDetails, line => line.Contains("BACKUP", StringComparison.Ordinal) && line.Contains("Fotos", StringComparison.Ordinal));

        Assert.True(refusedItem.IsRefused);
        Assert.Equal("Disco não está conectado via USB.", refusedItem.RejectionReason);
        Assert.False(refusedItem.SelectCommand.CanExecute(null));

        // Tentar selecionar disco recusado não altera SelectedCandidate.
        vm.Usb.SelectCandidate(refusedItem);
        Assert.Null(vm.Usb.SelectedCandidate);
        vm.Usb.SelectedCandidate = refusedItem;
        Assert.Null(vm.Usb.SelectedCandidate);

        // Selecionar disco elegível funciona explicitamente.
        vm.Usb.SelectCandidate(eligibleItem);
        Assert.Same(eligibleItem, vm.Usb.SelectedCandidate);
        Assert.True(eligibleItem.IsSelected);

        // Alterar AllowLargeDisk limpa seleção e passa o flag na próxima listagem.
        vm.Usb.AllowLargeDisk = true;
        Assert.Null(vm.Usb.SelectedCandidate);
        await vm.Usb.RefreshAsync();
        Assert.True(usbCreator.LastAllowLargeDisk);
        Assert.Null(vm.Usb.SelectedCandidate);
    }

    [Fact]
    public async Task UsbGenerationRequiresConfirmationAndAbortsWhenUserCancels()
    {
        var disk = EligibleUsb(diskNumber: 3, model: "Kingston DataTraveler", serial: "KING-3", sizeBytes: 64L * 1024 * 1024 * 1024, roots: [@"F:\"]);
        var usbCreator = new FakeUsbMediaCreator(disk);
        var mediaClient = new FakeMediaClient();
        var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient, usbCreator: usbCreator);

        await vm.CheckAsync();
        await vm.Usb.RefreshAsync();
        vm.Usb.SelectCandidate(vm.Usb.Candidates[0]);
        vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(m => m.Value == WinPeAnswerFileMode.None);

        var dialogCalled = false;
        vm.ConfirmUsbErase = _ =>
        {
            dialogCalled = true;
            return Task.FromResult(false);
        };

        await vm.GenerateMediaAsync();

        Assert.True(dialogCalled);
        Assert.Equal(0, mediaClient.Calls);
        Assert.False(vm.HasError);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task UsbGenerationAbortsWithoutOpeningDialogWhenDiskChangesOnRefresh()
    {
        var initialDisk = EligibleUsb(diskNumber: 3, model: "Kingston DataTraveler", serial: "SN-OLD", sizeBytes: 64L * 1024 * 1024 * 1024, roots: [@"F:\"]);
        var changedDisk = EligibleUsb(diskNumber: 3, model: "Kingston DataTraveler", serial: "SN-NEW", sizeBytes: 64L * 1024 * 1024 * 1024, roots: [@"F:\"]);

        var usbCreator = new FakeUsbMediaCreator([[initialDisk], [changedDisk]]);
        var mediaClient = new FakeMediaClient();
        var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient, usbCreator: usbCreator);

        await vm.CheckAsync();
        await vm.Usb.RefreshAsync();
        vm.Usb.SelectCandidate(vm.Usb.Candidates[0]);
        vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(m => m.Value == WinPeAnswerFileMode.None);

        var dialogCalled = false;
        vm.ConfirmUsbErase = _ =>
        {
            dialogCalled = true;
            return Task.FromResult(true);
        };

        await vm.GenerateMediaAsync();

        Assert.False(dialogCalled);
        Assert.Equal(0, mediaClient.Calls);
        Assert.True(vm.HasError);
        Assert.Null(vm.Usb.SelectedCandidate);
    }

    [Fact]
    public async Task SaveAndLoadConfigNeverPersistProxyOrSmbPasswords()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "WinProvision.Gui.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var configPath = Path.Combine(tempDir, "winpe-config.json");

        try
        {
            var vm = CreateViewModel(ReadyStatus());
            vm.Config.ProxyEnabled = true;
            vm.Config.ProxyUrl = "http://proxy.corp:8080";
            vm.Config.ProxyUsername = "fulano";
            vm.Config.ProxyPassword = "SUPER_SECRET_PROXY_PASS";

            vm.Config.FfuEnabled = true;
            vm.Config.FfuDestinationMode = vm.Config.FfuDestinationModes.First(m => m.Value == WinPeFfuDestinationMode.NetworkShare);
            vm.Config.FfuUncPath = @"\\servidor\backups";
            vm.Config.FfuUsername = "backupuser";
            vm.Config.FfuPassword = "SUPER_SECRET_SMB_PASS";

            var saved = await vm.SaveConfigToPathAsync(configPath);
            Assert.True(saved);

            var rawJson = await File.ReadAllTextAsync(configPath, Encoding.UTF8);
            Assert.DoesNotContain("SUPER_SECRET_PROXY_PASS", rawJson, StringComparison.Ordinal);
            Assert.DoesNotContain("SUPER_SECRET_SMB_PASS", rawJson, StringComparison.Ordinal);

            var parsed = WinPeConfigSerializer.DeserializeConfig(rawJson);
            Assert.True(parsed.IsSuccess);
            Assert.NotNull(parsed.Value);
            Assert.Null(parsed.Value!.Network.Proxy.Password);
            Assert.Null(parsed.Value.Ffu.Destination.Password);

            var reloadedVm = CreateViewModel(ReadyStatus());
            reloadedVm.Config.ProxyPassword = "old";
            reloadedVm.Config.FfuPassword = "old";

            var loaded = await reloadedVm.LoadConfigFromPathAsync(configPath);
            Assert.True(loaded);
            Assert.True(reloadedVm.Config.ProxyEnabled);
            Assert.Equal("http://proxy.corp:8080", reloadedVm.Config.ProxyUrl);
            Assert.Equal("fulano", reloadedVm.Config.ProxyUsername);
            Assert.Equal(string.Empty, reloadedVm.Config.ProxyPassword);
            Assert.True(reloadedVm.Config.FfuEnabled);
            Assert.Equal(@"\\servidor\backups", reloadedVm.Config.FfuUncPath);
            Assert.Equal(string.Empty, reloadedVm.Config.FfuPassword);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GenerateMediaForIsoBuildsRequestAndCleansTemporaryProvisioningAnswerFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "WinProvision.Gui.Tests", Guid.NewGuid().ToString("N"));
        string? observedAnswerPath = null;
        bool answerFileExistedDuringCall = false;

        var mediaClient = new FakeMediaClient((request, progress, _) =>
        {
            observedAnswerPath = request.AnswerFileSourcePath;
            answerFileExistedDuringCall = !string.IsNullOrEmpty(observedAnswerPath) && File.Exists(observedAnswerPath);
            progress?.Report(new OperationProgress("winpe.iso", 80, "Gerando ISO..."));
            return Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult
            {
                Target = WinPeOutputTarget.Iso,
                OutputIsoPath = request.Iso!.OutputIsoPath,
                OutputIsoSizeBytes = 750L * 1024 * 1024,
                Warnings = ["Aviso de teste ISO"],
            }));
        });

        var answerService = new FakeAnswerFileService(Encoding.UTF8.GetBytes("<unattend />"));
        var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient, answerFileService: answerService, tempDir: tempDir);

        try
        {
            await vm.CheckAsync();
            vm.Config.OutputTarget = vm.Config.OutputTargets.First(c => c.Value == WinPeOutputTarget.Iso);
            vm.Config.IsoOutputPath = @"C:\Output\WinProvision-WinPE.iso";
            vm.Config.IsoBootWithoutPrompt = true;
            vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(c => c.Value == WinPeAnswerFileMode.FromProvisioning);

            await vm.GenerateMediaAsync();

            Assert.Equal(1, mediaClient.Calls);
            Assert.NotNull(mediaClient.LastRequest);
            Assert.Equal(WinPeOutputTarget.Iso, mediaClient.LastRequest!.Config.WinPe.OutputTarget);
            Assert.NotNull(mediaClient.LastRequest.Iso);
            Assert.Equal(@"C:\Output\WinProvision-WinPE.iso", mediaClient.LastRequest.Iso!.OutputIsoPath);
            Assert.True(mediaClient.LastRequest.Iso.BootWithoutPrompt);
            Assert.Null(mediaClient.LastRequest.Usb);
            Assert.Null(mediaClient.LastRequest.Folder);

            Assert.True(answerFileExistedDuringCall);
            Assert.NotNull(observedAnswerPath);
            Assert.False(File.Exists(observedAnswerPath));

            Assert.True(vm.HasResult);
            Assert.True(vm.HasResultWarnings);
            Assert.Contains(@"C:\Output\WinProvision-WinPE.iso", vm.ResultSummary, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GenerateMediaForUsbBuildsConfirmedRequestWithExpectedDiskIdentity()
    {
        var disk = EligibleUsb(diskNumber: 4, model: "SanDisk Extreme", serial: "EXT-004", sizeBytes: 128L * 1024 * 1024 * 1024, roots: [@"G:\"]);
        var usbCreator = new FakeUsbMediaCreator(disk);
        var mediaClient = new FakeMediaClient((request, _, _) =>
            Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult
            {
                Target = WinPeOutputTarget.UsbDualPartition,
                UsbDiskNumber = request.Usb!.DiskNumber,
                UsbFat32VolumeRoot = @"Y:\",
                UsbNtfsVolumeRoot = @"Z:\",
                UsbBootFilesCopied = 12,
                UsbDataFilesCopied = 8,
                UsbTotalBytesCopied = 620L * 1024 * 1024,
            })));

        var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient, usbCreator: usbCreator);
        await vm.CheckAsync();
        await vm.Usb.RefreshAsync();
        vm.Usb.SelectCandidate(vm.Usb.Candidates[0]);
        vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(c => c.Value == WinPeAnswerFileMode.None);
        vm.ConfirmUsbErase = _ => Task.FromResult(true);

        await vm.GenerateMediaAsync();

        Assert.Equal(1, mediaClient.Calls);
        var req = mediaClient.LastRequest!;
        Assert.Equal(WinPeOutputTarget.UsbDualPartition, req.Config.WinPe.OutputTarget);
        Assert.NotNull(req.Usb);
        Assert.Null(req.Iso);
        Assert.Null(req.Folder);
        Assert.True(req.Usb!.ConfirmErase);
        Assert.Equal(4, req.Usb.DiskNumber);
        Assert.Equal("SanDisk Extreme", req.Usb.ExpectedModel);
        Assert.Equal("EXT-004", req.Usb.ExpectedSerial);
        Assert.Equal(128L * 1024 * 1024 * 1024, req.Usb.ExpectedSizeBytes);
        Assert.True(vm.HasResult);
        Assert.Contains(@"Y:\", vm.ResultSummary, StringComparison.Ordinal);
        Assert.Contains(@"Z:\", vm.ResultSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenerateMediaForFolderBuildsRequestWithAllOptionalPaths()
    {
        var mediaClient = new FakeMediaClient((request, _, _) =>
            Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult
            {
                Target = WinPeOutputTarget.Folder,
                OutputFolderPath = request.Folder!.OutputDirectory,
            })));

        var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient);
        await vm.CheckAsync();

        vm.Config.OutputTarget = vm.Config.OutputTargets.First(c => c.Value == WinPeOutputTarget.Folder);
        vm.Config.FolderOutputPath = @"C:\Output\WinPE-Folder";
        vm.Config.ImageSource = vm.Config.ImageSources.First(c => c.Value == WinPeImageSource.LocalMedia);
        vm.Config.LocalImageSourcePath = @"D:\Images\install.esd";
        vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(c => c.Value == WinPeAnswerFileMode.ImportedFile);
        vm.Config.AnswerFileSourcePath = @"D:\Config\autounattend.xml";
        vm.Config.OemSourceDirectory = @"D:\Extras\OEM";
        vm.Config.DriversSourceDirectory = @"D:\Extras\Drivers";
        vm.Config.PackagesSourceDirectory = @"D:\Extras\Packages";
        vm.Config.BootstrapSourceDirectory = @"D:\Extras\Bootstrap";

        await vm.GenerateMediaAsync();

        Assert.Equal(1, mediaClient.Calls);
        var req = mediaClient.LastRequest!;
        Assert.Equal(WinPeOutputTarget.Folder, req.Config.WinPe.OutputTarget);
        Assert.NotNull(req.Folder);
        Assert.Null(req.Iso);
        Assert.Null(req.Usb);
        Assert.Equal(@"C:\Output\WinPE-Folder", req.Folder!.OutputDirectory);
        Assert.Equal(@"D:\Images\install.esd", req.LocalImageSourcePath);
        Assert.Equal(@"D:\Config\autounattend.xml", req.AnswerFileSourcePath);
        Assert.Equal(@"D:\Extras\OEM", req.OemSourceDirectory);
        Assert.Equal(@"D:\Extras\Drivers", req.DriversSourceDirectory);
        Assert.Equal(@"D:\Extras\Packages", req.PackagesSourceDirectory);
        Assert.Equal(@"D:\Extras\Bootstrap", req.BootstrapSourceDirectory);
        Assert.True(vm.HasResult);
    }

    [Fact]
    public async Task GenerateMediaCanBeCancelledWithoutError()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mediaClient = new FakeMediaClient(async (_, _, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return OperationResults.Ok(new WinPeAutonomousMediaGenerationResult());
        });

        var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient);
        await vm.CheckAsync();
        vm.Config.OutputTarget = vm.Config.OutputTargets.First(c => c.Value == WinPeOutputTarget.Folder);
        vm.Config.FolderOutputPath = @"C:\Output\WinPE-Cancel";
        vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(c => c.Value == WinPeAnswerFileMode.None);

        var runTask = vm.GenerateMediaAsync();
        await started.Task;

        Assert.True(vm.IsBusy);
        Assert.True(vm.CancelCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);
        await runTask;

        Assert.False(vm.IsBusy);
        Assert.False(vm.HasError);
        Assert.False(vm.HasResult);
        Assert.NotEmpty(vm.StatusMessage);
    }

    [Fact]
    public void OptionalComponentsCascadeDependenciesAndSwitchPresetToCustom()
    {
        var vm = CreateViewModel(ReadyStatus());

        vm.Config.ProfilePreset = vm.Config.ProfilePresets.First(p => p.Value == WinPeProfilePreset.Minimal);
        Assert.All(vm.Config.OptionalComponents, c => Assert.False(c.IsSelected));

        var storage = vm.Config.OptionalComponents.Single(c => c.Id == WinPeOptionalComponentIds.StorageWmi);
        storage.IsSelected = true;

        Assert.Equal(WinPeProfilePreset.Custom, vm.Config.ProfilePreset.Value);
        Assert.True(vm.Config.OptionalComponents.Single(c => c.Id == WinPeOptionalComponentIds.Wmi).IsSelected);
        Assert.True(vm.Config.OptionalComponents.Single(c => c.Id == WinPeOptionalComponentIds.NetFx).IsSelected);
        Assert.True(vm.Config.OptionalComponents.Single(c => c.Id == WinPeOptionalComponentIds.Scripting).IsSelected);
        Assert.True(vm.Config.OptionalComponents.Single(c => c.Id == WinPeOptionalComponentIds.PowerShell).IsSelected);

        // Desmarcar WMI desmarca automaticamente dependentes.
        vm.Config.OptionalComponents.Single(c => c.Id == WinPeOptionalComponentIds.Wmi).IsSelected = false;
        Assert.False(storage.IsSelected);
        Assert.False(vm.Config.OptionalComponents.Single(c => c.Id == WinPeOptionalComponentIds.PowerShell).IsSelected);
    }

    private static WinPeViewModel CreateViewModel(
        WinPeEnvironmentStatus status,
        FakeMediaClient? mediaClient = null,
        FakeAnswerFileService? answerFileService = null,
        FakeUsbMediaCreator? usbCreator = null,
        IWinPeVolumeInspector? volumeInspector = null,
        string? tempDir = null)
    {
        return new WinPeViewModel(
            new FakeDetector(status),
            new FakeInstaller(),
            dispatch: action => action(),
            mediaClient: mediaClient ?? new FakeMediaClient(),
            answerFileService: answerFileService ?? new FakeAnswerFileService(Encoding.UTF8.GetBytes("<unattend />")),
            usbMediaCreator: usbCreator ?? new FakeUsbMediaCreator(),
            volumeInspector: volumeInspector ?? new FakeVolumeInspector(),
            temporaryDirectory: tempDir);
    }

    private static WinPeEnvironmentStatus ReadyStatus() =>
        new(
            WinPeEnvironmentHealth.Ready,
            KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, DismPath, WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, WinPePath, WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, OscdimgPath, WinPeRequiredVersions.AdkAndWinPeVersion),
            WinPeRequiredVersions.AdkAndWinPeVersion);

    private static WinPeUsbDiskCandidate EligibleUsb(int diskNumber, string model, string serial, long sizeBytes, IReadOnlyList<string> roots) =>
        new(diskNumber, model, serial, sizeBytes, WinPeStorageBusType.Usb, true, roots, true, [], null);

    private static WinPeUsbDiskCandidate RefusedDisk(int diskNumber, string model, string reason) =>
        new(diskNumber, model, "INT-0", 512L * 1024 * 1024 * 1024, WinPeStorageBusType.Nvme, false, [@"C:\"], false, [WinPeUsbRejectionReason.NonUsbBus], reason);

    private sealed class FakeDetector(WinPeEnvironmentStatus status) : IWinPeEnvironmentDetector
    {
        public Task<WinPeEnvironmentStatus> DetectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(status);
    }

    private sealed class FakeInstaller : IWinPePrerequisiteInstaller
    {
        public Task<OperationResult> InstallOrRepairAsync(
            WinPeEnvironmentStatus status,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult.Ok());
    }

    private sealed class FakeMediaClient : IWinPeAutonomousMediaClient
    {
        private readonly Func<WinPeAutonomousMediaGenerationRequest, IProgress<OperationProgress>?, CancellationToken, Task<OperationResult<WinPeAutonomousMediaGenerationResult>>> _handler;

        public FakeMediaClient(
            Func<WinPeAutonomousMediaGenerationRequest, IProgress<OperationProgress>?, CancellationToken, Task<OperationResult<WinPeAutonomousMediaGenerationResult>>>? handler = null)
        {
            _handler = handler ?? ((_, _, _) => Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult())));
        }

        public int Calls { get; private set; }
        public WinPeAutonomousMediaGenerationRequest? LastRequest { get; private set; }

        public Task<OperationResult<WinPeAutonomousMediaGenerationResult>> GenerateAsync(
            WinPeAutonomousMediaGenerationRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequest = request;
            return _handler(request, progress, cancellationToken);
        }
    }

    private sealed class FakeAnswerFileService(byte[] xmlBytes) : IWinPeProvisioningAnswerFileService
    {
        public Task<OperationResult<byte[]>> BuildFromSavedPlanAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(xmlBytes));

        public OperationResult<byte[]> BuildFromPlanJson(string planJson) =>
            OperationResults.Ok(xmlBytes);
    }

    private sealed class FakeUsbMediaCreator : IWinPeUsbMediaCreator
    {
        private readonly IReadOnlyList<IReadOnlyList<WinPeUsbDiskCandidate>> _sequence;
        private int _index;

        public FakeUsbMediaCreator(params WinPeUsbDiskCandidate[] candidates)
            : this([candidates])
        {
        }

        public FakeUsbMediaCreator(IReadOnlyList<IReadOnlyList<WinPeUsbDiskCandidate>> sequence)
        {
            _sequence = sequence;
        }

        public bool LastAllowLargeDisk { get; private set; }

        public Task<OperationResult<IReadOnlyList<WinPeUsbDiskCandidate>>> ListCandidatesAsync(
            bool allowLargeDisk = false,
            string? mediaDirectory = null,
            CancellationToken cancellationToken = default)
        {
            LastAllowLargeDisk = allowLargeDisk;
            var current = _sequence[Math.Min(_index, _sequence.Count - 1)];
            _index++;
            return Task.FromResult(OperationResults.Ok(current));
        }

        public Task<OperationResult<WinPeUsbMediaCreationResult>> CreateAsync(
            WinPeUsbMediaCreationRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Fail<WinPeUsbMediaCreationResult>(OperationErrorCode.InvalidArgument, "Use GenerateAsync via worker."));
    }

    private sealed class FakeVolumeInspector(IReadOnlyDictionary<string, WinPeVolumeSummary>? map = null) : IWinPeVolumeInspector
    {
        public Task<WinPeVolumeSummary> InspectAsync(string volumeRoot, CancellationToken cancellationToken = default)
        {
            if (map is not null && map.TryGetValue(volumeRoot, out var summary))
                return Task.FromResult(summary);

            return Task.FromResult(new WinPeVolumeSummary(volumeRoot, string.Empty, 0, 0, [], false, true));
        }
    }
}
