using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeAutonomousMediaStagerTests
{
    private const string KitsRoot = @"C:\ADK";
    private const string AdkMediaDir = @"C:\ADK\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\Media";
    private const string BuiltBootWim = @"C:\Work\boot.wim";
    private const string OutputDir = @"C:\MediaOut";

    private const string ValidAnswerXml =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
          <settings pass="oobeSystem">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" />
          </settings>
        </unattend>
        """;

    [Fact]
    public async Task StageAsync_DownloadEsdMode_StagesUefiBiosBootWimConfigManifestUnattendOemDriversAndLoadsInConfigLoader()
    {
        var fs = CreateBaseFileSystem();
        fs.AddTextFile(@"C:\SrcOem\$$\System32\custom.txt", "oem-win");
        fs.AddTextFile(@"C:\SrcOem\$1\Scripts\setup.cmd", "echo ok");
        fs.AddTextFile(@"C:\SrcDrivers\nvme\nvme.inf", "driver");
        fs.AddTextFile(@"C:\SrcPackages\kb.msu", "msu");
        fs.AddTextFile(@"C:\SrcBootstrap\WinProvision.Store-2.0.0-x64.msi", "msi");
        fs.AddTextFile(@"C:\SrcBootstrap\winprovision-profile.json", "{\"name\":\"padrao\"}");

        var config = new WinPeAutonomousConfig
        {
            MediaId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            Image = new WinPeImageConfig { Source = WinPeImageSource.DownloadEsd },
        };

        var stager = new WinPeAutonomousMediaStager(fs);
        var result = await stager.StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            AnswerFileContent: System.Text.Encoding.UTF8.GetBytes(ValidAnswerXml),
            OemSourceDirectory: @"C:\SrcOem",
            DriversSourceDirectory: @"C:\SrcDrivers",
            PackagesSourceDirectory: @"C:\SrcPackages",
            BootstrapSourceDirectory: @"C:\SrcBootstrap"));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Empty(result.Value.CopiedLocalImagePaths);

        // Estrutura UEFI e BIOS do ADK preservadas:
        Assert.True(fs.FileExists($@"{OutputDir}\EFI\Boot\bootx64.efi"));
        Assert.True(fs.FileExists($@"{OutputDir}\EFI\Microsoft\Boot\bcd"));
        Assert.True(fs.FileExists($@"{OutputDir}\boot\bcd"));
        Assert.True(fs.FileExists($@"{OutputDir}\boot\boot.sdi"));
        Assert.True(fs.FileExists($@"{OutputDir}\bootmgr"));
        Assert.True(fs.FileExists($@"{OutputDir}\bootmgr.efi"));

        // Marcador nosso + lista do boot set + boot.wim + unattend + extras:
        Assert.True(fs.FileExists($@"{OutputDir}\{WinPeAutonomousMediaStager.MediaMarkerFileName}"));
        var bootListPath = $@"{OutputDir}\{WinPeAutonomousMediaStager.BootFilesListFileName}";
        Assert.True(fs.FileExists(bootListPath));
        var bootListLines = fs.ReadAllText(bootListPath)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("EFI/Boot/bootx64.efi", bootListLines, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("sources/boot.wim", bootListLines, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("bootmgr", bootListLines, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(bootListLines, l => l.StartsWith("WinProvision/", StringComparison.OrdinalIgnoreCase));
        Assert.True(fs.FileExists($@"{OutputDir}\sources\boot.wim"));
        Assert.True(fs.FileExists($@"{OutputDir}\WinProvision\Unattend\autounattend.xml"));
        Assert.True(fs.FileExists($@"{OutputDir}\$OEM$\$$\System32\custom.txt"));
        Assert.True(fs.FileExists($@"{OutputDir}\$OEM$\$1\Scripts\setup.cmd"));
        Assert.True(fs.FileExists($@"{OutputDir}\$WinPEDriver$\nvme\nvme.inf"));
        Assert.True(fs.FileExists($@"{OutputDir}\$WinPEPackage$\kb.msu"));
        Assert.True(fs.FileExists($@"{OutputDir}\WinProvision\App\winprovision-profile.json"));
        Assert.True(fs.FileExists($@"{OutputDir}\WinProvision\WinPE\winpe-config.json"));
        Assert.True(fs.FileExists($@"{OutputDir}\WinProvision\WinPE\windows-releases.json"));
        Assert.True(fs.FileExists($@"{OutputDir}\WinProvision\WinPE\winpe-manifest.json"));
        var manifestJson = fs.ReadAllText($@"{OutputDir}\WinProvision\WinPE\winpe-manifest.json");
        Assert.Contains("windows-releases.json", manifestJson, StringComparison.OrdinalIgnoreCase);

        // Integração real com WinPeConfigLoader (valida schema, manifesto SHA-256 e autounattend.xml):
        var loader = new WinPeConfigLoader(fs);
        var loaded = await loader.LoadAsync(
            mountedVolumeRoots: [],
            explicitConfigPath: result.Value.ConfigPath);

        Assert.True(loaded.IsSuccess, loaded.Message);
        Assert.NotNull(loaded.Value);
        Assert.Equal(config.MediaId, loaded.Value.Config.MediaId);
        Assert.NotNull(loaded.Value.Config.AnswerFile.Sha256);
        Assert.Equal(64, loaded.Value.Config.AnswerFile.Sha256.Length);
    }

    [Fact]
    public async Task StageAsync_LocalMediaWithSwmSequence_CopiesAllPartsToSources()
    {
        var fs = CreateBaseFileSystem();
        fs.AddFile(@"C:\Images\install.swm", [1, 2, 3]);
        fs.AddFile(@"C:\Images\install2.swm", [4, 5, 6]);
        fs.AddFile(@"C:\Images\install3.swm", [7, 8, 9]);

        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig { Source = WinPeImageSource.LocalMedia },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            LocalImageSourcePath: @"C:\Images\install.swm"));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Equal(3, result.Value.CopiedLocalImagePaths.Count);
        Assert.True(fs.FileExists($@"{OutputDir}\sources\install.swm"));
        Assert.True(fs.FileExists($@"{OutputDir}\sources\install2.swm"));
        Assert.True(fs.FileExists($@"{OutputDir}\sources\install3.swm"));
    }

    [Fact]
    public async Task StageAsync_LocalMediaWithCustomSwmNameAndEmptyFileName_RenamesPartsToInstallSequence()
    {
        var fs = CreateBaseFileSystem();
        fs.AddFile(@"C:\Images\win11.swm", [1, 2]);
        fs.AddFile(@"C:\Images\win112.swm", [3, 4]);
        fs.AddFile(@"C:\Images\win113.swm", [5, 6]);

        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig { FileName = null },
            },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            LocalImageSourcePath: @"C:\Images\win11.swm"));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Equal(
            new[]
            {
                $@"{OutputDir}\sources\install.swm",
                $@"{OutputDir}\sources\install2.swm",
                $@"{OutputDir}\sources\install3.swm",
            },
            result.Value.CopiedLocalImagePaths);
        Assert.Equal(new byte[] { 1, 2 }, fs.Files[$@"{OutputDir}\sources\install.swm"]);
        Assert.Equal(new byte[] { 3, 4 }, fs.Files[$@"{OutputDir}\sources\install2.swm"]);
        Assert.Equal(new byte[] { 5, 6 }, fs.Files[$@"{OutputDir}\sources\install3.swm"]);
        Assert.False(fs.FileExists($@"{OutputDir}\sources\win11.swm"));
        Assert.False(fs.FileExists($@"{OutputDir}\sources\win112.swm"));
        Assert.False(fs.FileExists($@"{OutputDir}\sources\win113.swm"));
    }

    [Fact]
    public async Task StageAsync_LocalMediaWithCustomSwmNameAndExplicitFileName_RenamesPartsUsingFileNameBase()
    {
        var fs = CreateBaseFileSystem();
        fs.AddFile(@"C:\Images\win11.swm", [10, 11]);
        fs.AddFile(@"C:\Images\win112.swm", [12, 13]);
        fs.AddFile(@"C:\Images\win113.swm", [14, 15]);

        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig { FileName = "win.swm" },
            },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            LocalImageSourcePath: @"C:\Images\win11.swm"));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Equal(
            new[]
            {
                $@"{OutputDir}\sources\win.swm",
                $@"{OutputDir}\sources\win2.swm",
                $@"{OutputDir}\sources\win3.swm",
            },
            result.Value.CopiedLocalImagePaths);
        Assert.Equal(new byte[] { 10, 11 }, fs.Files[$@"{OutputDir}\sources\win.swm"]);
        Assert.Equal(new byte[] { 12, 13 }, fs.Files[$@"{OutputDir}\sources\win2.swm"]);
        Assert.Equal(new byte[] { 14, 15 }, fs.Files[$@"{OutputDir}\sources\win3.swm"]);
        Assert.False(fs.FileExists($@"{OutputDir}\sources\win11.swm"));
        Assert.False(fs.FileExists($@"{OutputDir}\sources\install.swm"));
    }

    [Fact]
    public async Task StageAsync_LocalMediaWithMismatchedFileNameExtension_FailsBeforeWritingOutput()
    {
        var fs = CreateBaseFileSystem();
        fs.AddFile(@"C:\Images\install.wim", "windows-wim"u8.ToArray());

        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig { FileName = "x.swm" },
            },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            LocalImageSourcePath: @"C:\Images\install.wim"));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.False(fs.DirectoryExists(OutputDir));
    }

    [Theory]
    [InlineData("boot.wim")]
    [InlineData("BOOT.WIM")]
    public async Task StageAsync_LocalMediaWithBootWimFileName_FailsBeforeWritingOutput(string fileName)
    {
        var fs = CreateBaseFileSystem();
        fs.AddFile(@"C:\Images\install.wim", "windows-wim"u8.ToArray());

        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig { FileName = fileName },
            },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            LocalImageSourcePath: @"C:\Images\install.wim"));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.False(fs.DirectoryExists(OutputDir));
    }

    [Fact]
    public async Task StageAsync_LocalMediaWithWrongExpectedSha256_FailsWithHashMismatchBeforeWritingOutput()
    {
        var fs = CreateBaseFileSystem();
        fs.AddFile(@"C:\Images\install.wim", "windows-wim"u8.ToArray());

        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig { ExpectedSha256 = new string('0', 64) },
            },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            LocalImageSourcePath: @"C:\Images\install.wim"));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
        Assert.False(fs.DirectoryExists(OutputDir));
    }

    [Fact]
    public async Task StageAsync_LocalMediaWithExpectedSha256ForSwm_FailsWithInvalidArgumentBeforeWritingOutput()
    {
        var fs = CreateBaseFileSystem();
        fs.AddFile(@"C:\Images\win11.swm", [1, 2]);
        fs.AddFile(@"C:\Images\win112.swm", [3, 4]);

        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig { ExpectedSha256 = new string('a', 64) },
            },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            LocalImageSourcePath: @"C:\Images\win11.swm"));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.False(fs.DirectoryExists(OutputDir));
    }

    [Fact]
    public async Task StageAsync_WhenOutputDirectoryIsNonEmptyWithoutMarker_RefusesWithoutDeletingAnything()
    {
        var fs = CreateBaseFileSystem();
        var foreignFile = Path.Combine(OutputDir, "arquivo-do-usuario.docx");
        fs.AddTextFile(foreignFile, "dados pessoais");

        var config = new WinPeAutonomousConfig
        {
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.True(fs.FileExists(foreignFile));
        Assert.False(fs.FileExists($@"{OutputDir}\sources\boot.wim"));
    }

    [Fact]
    public async Task StageAsync_WhenOutputDirectoryHasOurMarker_AllowsRestagingAndCleansOldContent()
    {
        var fs = CreateBaseFileSystem();
        fs.AddTextFile(Path.Combine(OutputDir, WinPeAutonomousMediaStager.MediaMarkerFileName), "old-marker");
        fs.AddTextFile(Path.Combine(OutputDir, "obsoleto.txt"), "old");

        var config = new WinPeAutonomousConfig
        {
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir));

        Assert.True(result.IsSuccess, result.Message);
        Assert.False(fs.FileExists(Path.Combine(OutputDir, "obsoleto.txt")));
        Assert.True(fs.FileExists($@"{OutputDir}\sources\boot.wim"));
    }

    [Fact]
    public async Task StageAsync_WhenLocalMediaWithoutLocalImage_FailsWithInvalidArgument()
    {
        var fs = CreateBaseFileSystem();
        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig { Source = WinPeImageSource.LocalMedia },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }

    [Fact]
    public async Task StageAsync_WhenAnswerFileHasWindowsPeCommands_RefusesToPreventDoubleExecution()
    {
        var fs = CreateBaseFileSystem();
        const string badXml =
            """
            <?xml version="1.0" encoding="utf-8"?>
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-Setup">
                  <RunSynchronous>
                    <RunSynchronousCommand wcm:action="add" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                      <Order>1</Order>
                      <Path>cmd /c echo oi</Path>
                    </RunSynchronousCommand>
                  </RunSynchronous>
                </component>
              </settings>
            </unattend>
            """;

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: new WinPeAutonomousConfig(),
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            AnswerFileContent: System.Text.Encoding.UTF8.GetBytes(badXml)));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.False(fs.DirectoryExists(OutputDir));
    }

    [Fact]
    public async Task StageAsync_WhenOutputDirectoryIsDriveRoot_Refuses()
    {
        var fs = CreateBaseFileSystem();
        var config = new WinPeAutonomousConfig
        {
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
        };

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: @"C:\"));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }

    private static FakeBuildFileSystem CreateBaseFileSystem()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile($@"{AdkMediaDir}\EFI\Boot\bootx64.efi", "uefi-boot"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\EFI\Microsoft\Boot\bcd", "uefi-bcd"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\boot\bcd", "bios-bcd"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\boot\boot.sdi", "sdi"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\bootmgr", "bootmgr"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\bootmgr.efi", "bootmgr-efi"u8.ToArray());
        fs.AddFile(BuiltBootWim, "custom-boot-wim"u8.ToArray());
        return fs;
    }

    [Fact]
    public async Task StageAsync_AppFolderWithoutInstaller_DoesNotGenerateTheMedia()
    {
        var fs = CreateBaseFileSystem();
        fs.AddTextFile(@"C:\SrcBootstrap\collection.ubundle", "{}");

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: new WinPeAutonomousConfig(),
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            AnswerFileContent: System.Text.Encoding.UTF8.GetBytes(ValidAnswerXml),
            BootstrapSourceDirectory: @"C:\SrcBootstrap"));

        Assert.False(result.IsSuccess);
        Assert.Contains("WinProvision.Store-*.msi", result.Message, StringComparison.Ordinal);
        Assert.False(fs.FileExists($@"{OutputDir}\sources\boot.wim"));
    }

    [Fact]
    public async Task StageAsync_LinkedAppFolder_DoesNotGenerateTheMedia()
    {
        var fs = CreateBaseFileSystem();
        fs.AddDirectoryReparsePoint(@"C:\SrcBootstrap", @"C:\RealApp");
        fs.AddTextFile(@"C:\SrcBootstrap\WinProvision.Store-2.0.0-x64.msi", "msi");

        var result = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: new WinPeAutonomousConfig(),
            BootWimPath: BuiltBootWim,
            OutputDirectory: OutputDir,
            AnswerFileContent: System.Text.Encoding.UTF8.GetBytes(ValidAnswerXml),
            BootstrapSourceDirectory: @"C:\SrcBootstrap\"));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.False(fs.FileExists($@"{OutputDir}\sources\boot.wim"));
    }

    private static WinPeEnvironmentStatus CreateReadyEnvironment() =>
        new(
            WinPeEnvironmentHealth.Ready,
            KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, @"C:\ADK\dism.exe", WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, @"C:\ADK\winpe.wim", WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, @"C:\ADK\oscdimg.exe", WinPeRequiredVersions.AdkAndWinPeVersion),
            WinPeRequiredVersions.AdkAndWinPeVersion);
}
