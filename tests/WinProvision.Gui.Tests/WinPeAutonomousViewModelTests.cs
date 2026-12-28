using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Updates;
using WinProvision.Contracts.WinPe;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Extensions.WinPe;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;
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
    public async Task LocalImagePathIsNotSentWhenImageIsDownloaded()
    {
        var mediaClient = new FakeMediaClient((_, _, _) =>
            Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult())));
        var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient);
        await vm.CheckAsync();
        vm.Config.OutputTarget = vm.Config.OutputTargets.First(c => c.Value == WinPeOutputTarget.Folder);
        vm.Config.FolderOutputPath = @"C:\Output\WinPE-Download";
        vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(c => c.Value == WinPeAnswerFileMode.None);
        vm.Config.LocalImageSourcePath = @"D:\Images\install.esd";
        vm.Config.ImageSource = vm.Config.ImageSources.First(c => c.Value == WinPeImageSource.DownloadEsd);

        await vm.GenerateMediaAsync();

        Assert.Equal(1, mediaClient.Calls);
        Assert.Null(mediaClient.LastRequest!.LocalImageSourcePath);
    }

    [Fact]
    public async Task ExistingIsoIsRefusedBeforeElevation()
    {
        var isoPath = Path.Combine(Path.GetTempPath(), $"winpe-{Guid.NewGuid():N}.iso");
        await File.WriteAllTextAsync(isoPath, "existente");
        try
        {
            var mediaClient = new FakeMediaClient((_, _, _) =>
                Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult())));
            var vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient);
            await vm.CheckAsync();
            vm.Config.OutputTarget = vm.Config.OutputTargets.First(c => c.Value == WinPeOutputTarget.Iso);
            vm.Config.IsoOutputPath = isoPath;
            vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(c => c.Value == WinPeAnswerFileMode.None);

            await vm.GenerateMediaAsync();

            Assert.Equal(0, mediaClient.Calls);
            Assert.Contains(isoPath, vm.ErrorMessage);
            Assert.False(vm.IsBusy);
            Assert.Equal("existente", await File.ReadAllTextAsync(isoPath));
        }
        finally
        {
            File.Delete(isoPath);
        }
    }

    [Theory]
    [InlineData("abc", null)]
    [InlineData("0", null)]
    [InlineData("3", 3)]
    public void HiddenLocalEditionIndexDoesNotBlockDownload(string text, int? expected)
    {
        var vm = CreateViewModel(ReadyStatus());
        vm.Config.LocalEditionIndexText = text;
        vm.Config.ImageSource = vm.Config.ImageSources.First(c => c.Value == WinPeImageSource.DownloadEsd);

        Assert.Equal(expected, vm.Config.BuildConfig().Image.Local.EditionIndex);
        Assert.DoesNotContain(vm.ValidationErrors, e => e.Code == "image.local.editionIndex");

        vm.Config.ImageSource = vm.Config.ImageSources.First(c => c.Value == WinPeImageSource.LocalMedia);
        Assert.Equal(expected is null, vm.ValidationErrors.Any(e => e.Code == "image.local.editionIndex"));
    }

    [Fact]
    public void HiddenInvalidLocalImageFieldsDoNotBlockDownload()
    {
        var vm = CreateViewModel(ReadyStatus());
        vm.Config.LocalImageFileName = @"..\install.wim";
        vm.Config.LocalSearchDirsText = @"C:\fora";
        vm.Config.LocalEditionId = "id inválido!";
        vm.Config.LocalExpectedSha256 = "123";
        vm.Config.ImageSource = vm.Config.ImageSources.First(c => c.Value == WinPeImageSource.DownloadEsd);

        var local = vm.Config.BuildConfig().Image.Local;
        var defaults = new WinPeLocalImageConfig();
        Assert.Equal(defaults.FileName, local.FileName);
        Assert.Equal(defaults.SearchDirs, local.SearchDirs);
        Assert.Equal(defaults.EditionId, local.EditionId);
        Assert.Equal(defaults.ExpectedSha256, local.ExpectedSha256);
        Assert.DoesNotContain(vm.ValidationErrors, e => e.Code.StartsWith("image.local.", StringComparison.Ordinal));

        vm.Config.ImageSource = vm.Config.ImageSources.First(c => c.Value == WinPeImageSource.LocalMedia);
        string[] expected = ["image.local.fileName", "image.local.searchDirs.path", "image.local.editionId", "image.local.expectedSha256"];
        Assert.All(expected, code => Assert.Contains(vm.ValidationErrors, e => e.Code == code));
    }

    [Fact]
    public void HiddenValidLocalImageFieldsAreKeptInDownloadMode()
    {
        var vm = CreateViewModel(ReadyStatus());
        vm.Config.LocalImageFileName = "win11.wim";
        vm.Config.LocalSearchDirsText = "imagens";
        vm.Config.LocalEditionId = "Professional";
        vm.Config.LocalExpectedSha256 = new string('a', 64);
        vm.Config.ImageSource = vm.Config.ImageSources.First(c => c.Value == WinPeImageSource.DownloadEsd);

        var local = vm.Config.BuildConfig().Image.Local;
        Assert.Equal("win11.wim", local.FileName);
        Assert.Equal(["imagens"], local.SearchDirs);
        Assert.Equal("Professional", local.EditionId);
        Assert.Equal(new string('a', 64), local.ExpectedSha256);
    }

    [Fact]
    public async Task LateCancelDoesNotHideFinishedMedia()
    {
        WinPeViewModel vm = null!;
        var mediaClient = new FakeMediaClient((_, _, _) =>
        {
            vm.CancelCommand.Execute(null);
            return Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult()));
        });
        vm = CreateViewModel(ReadyStatus(), mediaClient: mediaClient);
        await vm.CheckAsync();
        vm.Config.OutputTarget = vm.Config.OutputTargets.First(c => c.Value == WinPeOutputTarget.Folder);
        vm.Config.FolderOutputPath = @"C:\Output\WinPE-LateCancel";
        vm.Config.AnswerFileMode = vm.Config.AnswerFileModes.First(c => c.Value == WinPeAnswerFileMode.None);

        await vm.GenerateMediaAsync();

        Assert.True(vm.HasResult);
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

    [Fact]
    public void InteractiveModeNeutralizesIgnoredFieldsInBuildConfigWithoutLosingUiState()
    {
        var vm = CreateViewModel(ReadyStatus());
        var config = vm.Config;
        var defaultDisk = new WinPeDiskConfig();
        var defaultSafety = new WinPeSafetyConfig();
        var defaultBehavior = new WinPeBehaviorConfig();

        config.WipeScope = config.WipeScopes.First(c => c.Value == WinPeWipeScope.AllHdd);
        config.OsDiskPolicy = config.OsDiskPolicies.First(c => c.Value == WinPeOsDiskPolicy.Nvme);
        config.OsDiskTieBreaker = config.OsDiskTieBreakers.First(c => c.Value == WinPeOsDiskTieBreaker.Largest);
        config.AllowUnknownMediaType = true;
        config.RequireEmptyDisk = true;
        config.SafetyCountdownSeconds = 75;
        config.PauseBeforeWipe = true;
        config.BlockRepeatInstall = false;
        config.DownloadEditionId = "Enterprise";
        config.LocalEditionId = "Education";

        var autonomous = config.BuildConfig();
        Assert.Equal(WinPeOsDiskPolicy.Nvme, autonomous.Disk.OsDisk);
        Assert.Equal(WinPeOsDiskTieBreaker.Largest, autonomous.Disk.OsDiskTieBreaker);
        Assert.True(autonomous.Disk.AllowUnknownMediaType);
        Assert.True(autonomous.Disk.RequireEmptyDisk);
        Assert.Equal(75, autonomous.Safety.CountdownSeconds);
        Assert.True(autonomous.Behavior.PauseBeforeWipe);
        Assert.False(autonomous.Safety.BlockRepeatInstall);
        Assert.Equal(WinPeWipeScope.AllHdd, autonomous.Disk.WipeScope);
        Assert.Equal("Enterprise", autonomous.Image.Download.EditionId);
        Assert.Equal("Education", autonomous.Image.Local.EditionId);

        config.ExecutionMode = config.ExecutionModes.First(c => c.Value == WinPeExecutionMode.Interactive);

        var interactive = config.BuildConfig();
        Assert.Equal(WinPeExecutionMode.Interactive, interactive.Mode);
        Assert.Equal(defaultDisk.OsDisk, interactive.Disk.OsDisk);
        Assert.Equal(defaultDisk.OsDiskTieBreaker, interactive.Disk.OsDiskTieBreaker);
        Assert.Equal(defaultDisk.AllowUnknownMediaType, interactive.Disk.AllowUnknownMediaType);
        Assert.Equal(defaultDisk.RequireEmptyDisk, interactive.Disk.RequireEmptyDisk);
        Assert.Equal(defaultSafety.CountdownSeconds, interactive.Safety.CountdownSeconds);
        Assert.Equal(defaultBehavior.PauseBeforeWipe, interactive.Behavior.PauseBeforeWipe);

        // Campos mantidos no interativo não são neutralizados.
        Assert.False(interactive.Safety.BlockRepeatInstall);
        Assert.Equal(WinPeWipeScope.AllHdd, interactive.Disk.WipeScope);
        Assert.Equal("Enterprise", interactive.Image.Download.EditionId);
        Assert.Equal("Education", interactive.Image.Local.EditionId);

        // Estado da tela permanece preservado ao alternar e voltar ao autônomo.
        Assert.Equal(WinPeOsDiskPolicy.Nvme, config.OsDiskPolicy.Value);
        Assert.Equal(WinPeOsDiskTieBreaker.Largest, config.OsDiskTieBreaker.Value);
        Assert.True(config.AllowUnknownMediaType);
        Assert.True(config.RequireEmptyDisk);
        Assert.Equal(75, config.SafetyCountdownSeconds);
        Assert.True(config.PauseBeforeWipe);

        config.ExecutionMode = config.ExecutionModes.First(c => c.Value == WinPeExecutionMode.Autonomous);

        var restored = config.BuildConfig();
        Assert.Equal(WinPeOsDiskPolicy.Nvme, restored.Disk.OsDisk);
        Assert.Equal(WinPeOsDiskTieBreaker.Largest, restored.Disk.OsDiskTieBreaker);
        Assert.True(restored.Disk.AllowUnknownMediaType);
        Assert.True(restored.Disk.RequireEmptyDisk);
        Assert.Equal(75, restored.Safety.CountdownSeconds);
        Assert.True(restored.Behavior.PauseBeforeWipe);
        Assert.False(restored.Safety.BlockRepeatInstall);
    }

    [Fact]
    public void InteractiveModeDestructiveDiskWarningIgnoresAllowUnknownMediaTypeAndNotifiesOnModeChange()
    {
        var vm = CreateViewModel(ReadyStatus());
        var config = vm.Config;
        var changed = new List<string?>();
        config.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        config.AllowUnknownMediaType = true;
        Assert.True(config.HasDestructiveDiskWarning);

        changed.Clear();
        config.ExecutionMode = config.ExecutionModes.First(c => c.Value == WinPeExecutionMode.Interactive);
        Assert.False(config.HasDestructiveDiskWarning);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.HasDestructiveDiskWarning), changed);

        // Outras opções destrutivas continuam ativando o aviso no interativo.
        config.WipeScope = config.WipeScopes.First(c => c.Value == WinPeWipeScope.AllSsd);
        Assert.True(config.HasDestructiveDiskWarning);

        config.WipeScope = config.WipeScopes.First(c => c.Value == WinPeWipeScope.OsDiskOnly);
        Assert.False(config.HasDestructiveDiskWarning);

        config.DownloadStrategy = config.DownloadStrategies.First(c => c.Value == WinPeDownloadStrategy.WipeThenDownload);
        Assert.True(config.HasDestructiveDiskWarning);

        config.DownloadStrategy = config.DownloadStrategies.First(c => c.Value == WinPeDownloadStrategy.StageOnTargetDisk);
        Assert.False(config.HasDestructiveDiskWarning);

        changed.Clear();
        config.ExecutionMode = config.ExecutionModes.First(c => c.Value == WinPeExecutionMode.Autonomous);
        Assert.True(config.HasDestructiveDiskWarning);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.HasDestructiveDiskWarning), changed);
    }

    [Fact]
    public void InteractiveModeUpdatesLabelsSubtitlesAndLayoutFlagsAndNotifiesOnModeChange()
    {
        var vm = CreateViewModel(ReadyStatus());
        var config = vm.Config;
        var changed = new List<string?>();
        config.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(Localizer.T("Edition ID"), config.DownloadEditionIdLabel);
        Assert.Equal(Localizer.T("Format scope"), config.WipeScopeLabel);
        Assert.Equal(Localizer.T("Block repeat installation on same disk"), config.BlockRepeatInstallLabel);
        Assert.Equal(Localizer.T("Wipe scope, Windows disk selection, partitions, CompactOS and paging file."), config.DiskSectionSubtitle);
        Assert.Equal(Localizer.T("Countdown before wiping, repeat-install protection, battery checks, post-install action and error shell."), config.SafetySectionSubtitle);
        Assert.True(config.ShowDiskTieBreakerOrSecondaryRow);

        changed.Clear();
        config.ExecutionMode = config.ExecutionModes.First(c => c.Value == WinPeExecutionMode.Interactive);

        Assert.Equal(Localizer.T("Default edition"), config.DownloadEditionIdLabel);
        Assert.Equal(Localizer.T("Default wipe scope"), config.WipeScopeLabel);
        Assert.Equal(Localizer.T("Warn about repeat installation on same disk"), config.BlockRepeatInstallLabel);
        Assert.Equal(Localizer.T("Default wipe scope, partitions, CompactOS and paging file."), config.DiskSectionSubtitle);
        Assert.Equal(Localizer.T("Repeat-install warning, battery checks, post-install action and error shell."), config.SafetySectionSubtitle);
        Assert.False(config.ShowDiskTieBreakerOrSecondaryRow);

        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.IsInteractiveMode), changed);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.DownloadEditionIdLabel), changed);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.WipeScopeLabel), changed);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.BlockRepeatInstallLabel), changed);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.DiskSectionSubtitle), changed);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.SafetySectionSubtitle), changed);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.ShowDiskTieBreakerOrSecondaryRow), changed);

        // No interativo, a segunda linha volta a aparecer quando há limpeza multi-disco.
        changed.Clear();
        config.WipeScope = config.WipeScopes.First(c => c.Value == WinPeWipeScope.AllSsd);
        Assert.True(config.ShowDiskTieBreakerOrSecondaryRow);
        Assert.Contains(nameof(WinPeAutonomousConfigViewModel.ShowDiskTieBreakerOrSecondaryRow), changed);

        config.WipeScope = config.WipeScopes.First(c => c.Value == WinPeWipeScope.OsDiskOnly);
        Assert.False(config.ShowDiskTieBreakerOrSecondaryRow);

        config.ExecutionMode = config.ExecutionModes.First(c => c.Value == WinPeExecutionMode.Autonomous);
        Assert.Equal(Localizer.T("Edition ID"), config.DownloadEditionIdLabel);
        Assert.Equal(Localizer.T("Format scope"), config.WipeScopeLabel);
        Assert.Equal(Localizer.T("Block repeat installation on same disk"), config.BlockRepeatInstallLabel);
        Assert.Equal(Localizer.T("Wipe scope, Windows disk selection, partitions, CompactOS and paging file."), config.DiskSectionSubtitle);
        Assert.Equal(Localizer.T("Countdown before wiping, repeat-install protection, battery checks, post-install action and error shell."), config.SafetySectionSubtitle);
        Assert.True(config.ShowDiskTieBreakerOrSecondaryRow);
    }

    private static async Task<WinPeViewModel> ReadyToGenerateAsync(FakeMediaClient client, string root, FakeInstallerSource source, string? appDirectory = null)
    {
        var vm = CreateViewModel(ReadyStatus(), mediaClient: client, tempDir: Path.Combine(root, "tmp"), installerSource: source, appDirectory: appDirectory);
        await vm.CheckAsync();
        vm.Config.OutputTarget = vm.Config.OutputTargets.First(c => c.Value == WinPeOutputTarget.Folder);
        vm.Config.FolderOutputPath = @"C:\Output\WinPE-Folder";
        return vm;
    }

    [Fact]
    public async Task MediaCarriesInstallerProfileOfflinePackageAndFirstRunScripts()
    {
        var root = Directory.CreateTempSubdirectory("wp-firstrun-").FullName;
        try
        {
            var profile = Path.Combine(root, "estacao.json");
            File.WriteAllText(profile, """
                {"schemaVersion":2,"appearance":{"wallpaper":{"mode":"Single","items":[{"relativePath":"img/fundo.jpg"}]}}}
                """);
            Directory.CreateDirectory(Path.Combine(root, "img"));
            File.WriteAllText(Path.Combine(root, "img", "fundo.jpg"), "imagem");
            var package = Path.Combine(root, "pacote.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
                zip.CreateEntry("offline.json");

            var firstLogon = "";
            var client = new FakeMediaClient((request, _, _) =>
            {
                firstLogon = File.ReadAllText(request.BootstrapFiles.Single(f => f.RelativePath == @"FirstRun\first-logon.ps1").SourcePath);
                return Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult()));
            });
            var source = new FakeInstallerSource(OperationResults.Ok(@"C:\Cache\WinProvision.Store-2.0.0-x64.msi"));
            var vm = await ReadyToGenerateAsync(client, root, source);
            vm.Config.ProfileSourcePath = profile;
            vm.Config.OfflinePackageSourcePath = package;
            vm.Config.OfflineAllowUnsigned = true;

            await vm.GenerateMediaAsync();

            Assert.Equal(string.Empty, vm.ErrorMessage);
            var files = client.LastRequest!.BootstrapFiles;
            Assert.Equal(
                ["winprovision-profile.json", "img/fundo.jpg", "offline.zip", @"FirstRun\setup-complete.ps1", @"FirstRun\first-logon.ps1", "WinProvision.Store-2.0.0-x64.msi"],
                files.Select(f => f.RelativePath));
            Assert.Contains("--allow-unsigned", firstLogon, StringComparison.Ordinal);
            Assert.False(File.Exists(files[3].SourcePath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportedPackageCollectionBecomesTheProfileOfTheMedia(bool wingetExport)
    {
        var root = Directory.CreateTempSubdirectory("wp-firstrun-").FullName;
        try
        {
            var collection = Path.Combine(root, "colecao.json");
            WriteCollection(collection, wingetExport ? BundleFormat.Winget : BundleFormat.UniGetUI,
                new BundleEntry("winget", "7zip.7zip", "7-Zip", "24.09", "winget") { InstallationOptions = """{"InstallationScope":"machine"}""" },
                new BundleEntry("msstore", "9NKSQGP7F2NH", "WhatsApp"),
                new BundleEntry("chocolatey", "git", "Git"),
                new BundleEntry("pwsh", "PSReadLine", "PSReadLine"));

            // O perfil convertido fica na pasta temporária, que some no fim da geração.
            OperationResult<ProvisioningProfile>? profile = null;
            var client = new FakeMediaClient((request, _, _) =>
            {
                profile = ProvisioningProfileSerializer.Parse(
                    File.ReadAllText(request.BootstrapFiles.Single(f => f.RelativePath == "winprovision-profile.json").SourcePath));
                return Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult()));
            });
            var vm = await ReadyToGenerateAsync(client, root, new FakeInstallerSource(OperationResults.Ok(@"C:\Cache\WinProvision.Store-2.0.0-x64.msi")));
            vm.Config.ProfileSourcePath = collection;

            await vm.GenerateMediaAsync();

            Assert.Equal(string.Empty, vm.ErrorMessage);
            (string, string, string?)[] expected = wingetExport
                ? [("store", "9NKSQGP7F2NH", null), ("winget", "7zip.7zip", null)]
                : [("winget", "7zip.7zip", "machine"), ("store", "9NKSQGP7F2NH", null), ("choco", "git", null)];
            Assert.Equal(expected, profile!.Value!.Software.Packages.Select(p => (p.Provider, p.Id, p.Scope)));
            if (wingetExport)
                Assert.Empty(vm.ResultWarnings);
            else
                Assert.Contains("PSReadLine", Assert.Single(vm.ResultWarnings), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CollectionWithNothingTheFirstLogonInstallsIsRefused()
    {
        var root = Directory.CreateTempSubdirectory("wp-firstrun-").FullName;
        try
        {
            var collection = Path.Combine(root, "colecao.ubundle");
            WriteCollection(collection, BundleFormat.UniGetUI, new BundleEntry("pwsh", "PSReadLine", "PSReadLine"));
            var client = new FakeMediaClient();
            var vm = await ReadyToGenerateAsync(client, root, new FakeInstallerSource(OperationResults.Ok(@"C:\Cache\WinProvision.Store-2.0.0-x64.msi")));
            vm.Config.ProfileSourcePath = collection;

            await vm.GenerateMediaAsync();

            Assert.Equal(0, client.Calls);
            Assert.Contains(collection, vm.ErrorMessage, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void WriteCollection(string path, BundleFormat format, params BundleEntry[] entries)
    {
        using var stream = File.Create(path);
        PackageBundleCodec.Write(stream, new PackageBundle(entries), format);
    }

    [Fact]
    public async Task InstallerNextToTheAppOrInTheExtraFolderAvoidsTheDownload()
    {
        var root = Directory.CreateTempSubdirectory("wp-firstrun-").FullName;
        try
        {
            var msi = Path.Combine(root, "WinProvision.Store-2.1.0-x64.msi");
            File.WriteAllText(msi, "msi");
            var source = new FakeInstallerSource(OperationResults.Fail<string>(OperationErrorCode.NetworkUnavailable, "sem rede"));
            var client = new FakeMediaClient();

            var vm = await ReadyToGenerateAsync(client, root, source, appDirectory: root);
            await vm.GenerateMediaAsync();
            Assert.Contains(client.LastRequest!.BootstrapFiles, f => f.SourcePath == msi);

            vm = await ReadyToGenerateAsync(client, root, source);
            vm.Config.BootstrapSourceDirectory = root;
            await vm.GenerateMediaAsync();
            Assert.DoesNotContain(client.LastRequest!.BootstrapFiles, f => f.RelativePath.EndsWith(".msi", StringComparison.Ordinal));

            Assert.Equal(2, client.Calls);
            Assert.Equal(0, source.Calls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MediaIsNotGeneratedWithoutTheInstallerUnlessTheOptionIsCleared()
    {
        var root = Directory.CreateTempSubdirectory("wp-firstrun-").FullName;
        try
        {
            var source = new FakeInstallerSource(OperationResults.Fail<string>(OperationErrorCode.NetworkUnavailable, "sem rede"));
            var client = new FakeMediaClient();
            var vm = await ReadyToGenerateAsync(client, root, source);

            await vm.GenerateMediaAsync();
            Assert.Equal(0, client.Calls);
            Assert.Contains("sem rede", vm.ErrorMessage, StringComparison.Ordinal);

            vm.Config.IncludeWinProvision = false;
            await vm.GenerateMediaAsync();
            Assert.Equal(1, client.Calls);
            Assert.Empty(client.LastRequest!.BootstrapFiles);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static WinPeViewModel CreateViewModel(
        WinPeEnvironmentStatus status,
        FakeMediaClient? mediaClient = null,
        FakeAnswerFileService? answerFileService = null,
        FakeUsbMediaCreator? usbCreator = null,
        IWinPeVolumeInspector? volumeInspector = null,
        string? tempDir = null,
        IAppInstallerSource? installerSource = null,
        string? appDirectory = null)
    {
        return new WinPeViewModel(
            new FakeDetector(status),
            new FakeInstaller(),
            dispatch: action => action(),
            mediaClient: mediaClient ?? new FakeMediaClient(),
            answerFileService: answerFileService ?? new FakeAnswerFileService(Encoding.UTF8.GetBytes("<unattend />")),
            usbMediaCreator: usbCreator ?? new FakeUsbMediaCreator(),
            volumeInspector: volumeInspector ?? new FakeVolumeInspector(),
            temporaryDirectory: tempDir,
            installerSource: installerSource ?? new FakeInstallerSource(OperationResults.Ok(@"C:\Cache\WinProvision.Store-2.0.0-x64.msi")),
            appDirectory: appDirectory ?? string.Empty);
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

    private sealed class FakeInstallerSource(OperationResult<string> result) : IAppInstallerSource
    {
        public int Calls { get; private set; }

        public Task<OperationResult<string>> GetAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(result);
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
