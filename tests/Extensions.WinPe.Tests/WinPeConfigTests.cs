using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeConfigTests
{
    [Fact]
    public void DefaultConfigHasSafeDefaultsAndPassesValidationWithoutWarnings()
    {
        var config = new WinPeAutonomousConfig();
        var result = WinPeConfigValidator.Validate(config);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.NotEqual(Guid.Empty, config.MediaId);
        Assert.Equal(WinPeExecutionMode.Autonomous, config.Mode);
        Assert.Equal(WinPeImageSource.DownloadEsd, config.Image.Source);
        Assert.Equal(WinPeDownloadStrategy.StageOnTargetDisk, config.Image.Download.Strategy);
        Assert.Equal(WinPeWipeScope.OsDiskOnly, config.Disk.WipeScope);
        Assert.Equal(WinPeOsDiskPolicy.PreferNvmeThenSataSsdThenHdd, config.Disk.OsDisk);
        Assert.Equal(WinPeOsDiskTieBreaker.AbortIfMultiple, config.Disk.OsDiskTieBreaker);
        Assert.True(config.Network.TestBeforeFormat);
        Assert.Equal(30, config.Safety.CountdownSeconds);
        Assert.True(config.Safety.BlockRepeatInstall);
        Assert.Contains(WinPeOptionalComponentIds.NetFx, config.WinPe.OptionalComponents);
    }

    [Fact]
    public void ConfigJsonRoundTripPreservesAllValues()
    {
        var mediaId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var original = new WinPeAutonomousConfig
        {
            MediaId = mediaId,
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.DownloadEsd,
                Download = new WinPeDownloadImageConfig
                {
                    ReleaseId = "win11-26h2",
                    ReleaseLabel = "Windows 11 26H2",
                    CatalogUrl = "https://download.microsoft.com/download/94d0e279-394d-40cf-a23a-3f466694fe27/products.xml",
                    CatalogFormat = WindowsCatalogFormat.Xml,
                    LanguageCode = "en-us",
                    Architecture = "x64",
                    EditionId = "Enterprise",
                    Strategy = WinPeDownloadStrategy.WipeThenDownload,
                    AllowFallbackToWipe = true,
                    ReuseExistingLocalEsd = false,
                    DeleteCacheAfterApply = false,
                },
                Local = new WinPeLocalImageConfig
                {
                    FileName = "install.esd",
                    SearchDirs = ["sources", @"custom\images"],
                    EditionId = "Core",
                    EditionIndex = 2,
                    ExpectedSha256 = new string('a', 64),
                },
            },
            Disk = new WinPeDiskConfig
            {
                WipeScope = WinPeWipeScope.AllInternal,
                OsDisk = WinPeOsDiskPolicy.Nvme,
                OsDiskTieBreaker = WinPeOsDiskTieBreaker.Largest,
                SecondaryDataLabelPrefix = "Dados",
                Layout = WinPePartitionLayout.Gpt,
                SystemPartitionMb = 512,
                Recovery = WinPeRecoveryMode.Partition,
                RecoveryPartitionMb = 1500,
                MinimumOsDiskGb = 120,
                RequireEmptyDisk = true,
                AllowUnknownMediaType = false,
                CompactOs = true,
            },
            Network = new WinPeNetworkConfig
            {
                TestBeforeFormat = true,
                WaitTimeoutSeconds = 90,
                TestEndpoints = ["https://download.microsoft.com"],
                Proxy = new WinPeProxyConfig
                {
                    Enabled = true,
                    Url = "http://proxy.local:8080",
                    Username = "usuario",
                    Password = "segredo-nao-logar",
                },
                Ntp = new WinPeNtpConfig
                {
                    Enabled = true,
                    Servers = ["time.windows.com"],
                    MaxDriftMinutes = 10,
                    FallbackHttpDate = false,
                },
            },
            Ffu = new WinPeFfuConfig
            {
                Enabled = true,
                Destination = new WinPeFfuDestinationConfig
                {
                    Mode = WinPeFfuDestinationMode.NetworkShare,
                    RelativePath = "Backups",
                    UncPath = @"\\servidor\backups\winpe",
                    Username = "backup",
                    Password = "senha-smb-nao-logar",
                },
                Compress = WinPeFfuCompression.None,
                SplitSizeMb = 3800,
                AbortOnFailure = true,
                VerifySha256 = true,
            },
            Safety = new WinPeSafetyConfig
            {
                CountdownSeconds = 45,
                BlockRepeatInstall = true,
                WarnOnBattery = true,
                BlockOnBattery = true,
            },
        };

        var json = WinPeConfigSerializer.SerializeConfig(original);
        var parsed = WinPeConfigSerializer.DeserializeConfig("\uFEFF" + json);

        Assert.True(parsed.IsSuccess, parsed.Message);
        var roundTripped = parsed.Value!;
        Assert.Equal(mediaId, roundTripped.MediaId);
        Assert.Equal(original.Image.Download, roundTripped.Image.Download);
        Assert.Equal(original.Image.Local.FileName, roundTripped.Image.Local.FileName);
        Assert.Equal(original.Image.Local.SearchDirs, roundTripped.Image.Local.SearchDirs);
        Assert.Equal(original.Image.Local.ExpectedSha256, roundTripped.Image.Local.ExpectedSha256);
        Assert.Equal(original.Disk, roundTripped.Disk);
        Assert.Equal(original.Network.Proxy, roundTripped.Network.Proxy);
        Assert.Equal(original.Network.TestEndpoints, roundTripped.Network.TestEndpoints);
        Assert.Equal(original.Ffu, roundTripped.Ffu);
        Assert.Equal(original.Safety, roundTripped.Safety);
        Assert.True(WinPeConfigValidator.Validate(roundTripped).IsValid);
    }

    [Fact]
    public void ConfigDeserializationAcceptsCamelCaseEnumsAndRejectsUnknownFields()
    {
        const string validJson = """
        {
          "schemaVersion": 3,
          "mode": "autonomous",
          "mediaId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
          "image": {
            "source": "localMedia",
            "download": {
              "strategy": "stageOnTargetDisk"
            },
            "local": {
              "searchDirs": ["sources"],
              "editionId": "Professional"
            }
          },
          "disk": {
            "wipeScope": "osDiskOnly",
            "osDisk": "preferNvmeThenSataSsdThenHdd",
            "osDiskTieBreaker": "abortIfMultiple"
          },
          "network": {
            "testBeforeFormat": false
          }
        }
        """;

        var ok = WinPeConfigSerializer.DeserializeConfig(validJson);
        Assert.True(ok.IsSuccess, ok.Message);
        Assert.Equal(WinPeImageSource.LocalMedia, ok.Value!.Image.Source);
        Assert.Equal(WinPeWipeScope.OsDiskOnly, ok.Value.Disk.WipeScope);
        Assert.True(WinPeConfigValidator.Validate(ok.Value).IsValid);

        const string unknownFieldJson = """
        {
          "schemaVersion": 3,
          "mediaId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
          "campoInexistente": true
        }
        """;

        var rejected = WinPeConfigSerializer.DeserializeConfig(unknownFieldJson);
        Assert.False(rejected.IsSuccess);
    }

    [Fact]
    public void ConfigDeserializationRejectsSchemaVersion2WithClearMessage()
    {
        const string legacyV2 = """
        {
          "schemaVersion": 2,
          "mediaId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
          "image": {
            "source": "downloadEsd",
            "download": {
              "release": "Windows11Version25H2"
            }
          }
        }
        """;

        var rejected = WinPeConfigSerializer.DeserializeConfig(legacyV2);
        Assert.False(rejected.IsSuccess);
        Assert.Contains("não suportada", rejected.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2", rejected.Message, StringComparison.Ordinal);
        Assert.Contains("3", rejected.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "mediaId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" }""")]
    [InlineData("""{ "schemaVersion": 3 }""")]
    public void ConfigDeserializationRequiresSchemaVersionAndMediaId(string json)
    {
        Assert.False(WinPeConfigSerializer.DeserializeConfig(json).IsSuccess);
    }

    [Fact]
    public void ConfigDeserializationKeepsSafeDefaultsForAbsentFields()
    {
        var parsed = WinPeConfigSerializer.DeserializeConfig(
            """{ "schemaVersion": 3, "mediaId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "disk": {}, "safety": {} }""");

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal(30, parsed.Value!.Safety.CountdownSeconds);
        Assert.True(parsed.Value.Safety.BlockRepeatInstall);
        Assert.True(parsed.Value.Network.TestBeforeFormat);
        Assert.Equal(64, parsed.Value.Disk.MinimumOsDiskGb);
    }

    [Fact]
    public void ManifestJsonRoundTripPreservesEntries()
    {
        var manifest = new WinPeManifest(
            WinPeManifest.CurrentSchemaVersion,
            Guid.Parse("99999999-8888-7777-6666-555555555555"),
            "2026-12-26T12:00:00.0000000Z",
            WinPeManifest.DefaultConfigFileName,
            [new WinPeManifestFileEntry("WinProvision/WinPE/winpe-config.json", 1234, new string('b', 64))]);

        var json = WinPeConfigSerializer.SerializeManifest(manifest);
        var parsed = WinPeConfigSerializer.DeserializeManifest(json);

        Assert.True(parsed.IsSuccess, parsed.Message);
        Assert.Equal(manifest.SchemaVersion, parsed.Value!.SchemaVersion);
        Assert.Equal(manifest.MediaId, parsed.Value.MediaId);
        Assert.Equal(manifest.ConfigFile, parsed.Value.ConfigFile);
        Assert.Equal(manifest.Files, parsed.Value.Files);
    }

    [Fact]
    public void SecretFieldsAreExcludedFromToString()
    {
        var proxy = new WinPeProxyConfig { Enabled = true, Url = "http://proxy:8080", Username = "u", Password = "super-secret-password" };
        var destination = new WinPeFfuDestinationConfig
        {
            Mode = WinPeFfuDestinationMode.NetworkShare,
            UncPath = @"\\srv\share",
            Username = "u",
            Password = "another-secret-password",
        };

        Assert.DoesNotContain("super-secret-password", proxy.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("another-secret-password", destination.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"..\secret")]
    [InlineData(@"sources\..\secret")]
    [InlineData("../secret")]
    [InlineData("sources/../secret")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"X:\temp")]
    [InlineData(@"\absolute")]
    public void ValidatorRejectsTraversalAndRootedPathsAcrossAllSections(string unsafePath)
    {
        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Local = new WinPeLocalImageConfig { SearchDirs = [unsafePath] },
            },
            Ffu = new WinPeFfuConfig
            {
                Destination = new WinPeFfuDestinationConfig { RelativePath = unsafePath },
            },
            AnswerFile = new WinPeAnswerFileConfig { RelativePath = unsafePath },
            Drivers = new WinPeDriversConfig { RelativePath = unsafePath },
            Packages = new WinPePackagesConfig { MsuRelativePath = unsafePath },
            Oem = new WinPeOemConfig { RelativePath = unsafePath },
        };

        var result = WinPeConfigValidator.Validate(config);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == "image.local.searchDirs.path");
        Assert.Contains(result.Errors, e => e.Code == "ffu.destination.relativePath");
        Assert.Contains(result.Errors, e => e.Code == "answerFile.relativePath");
        Assert.Contains(result.Errors, e => e.Code == "drivers.relativePath");
        Assert.Contains(result.Errors, e => e.Code == "packages.msuRelativePath");
        Assert.Contains(result.Errors, e => e.Code == "oem.relativePath");
    }

    [Theory]
    [InlineData(@"..\install.esd")]
    [InlineData(@"sources\install.esd")]
    [InlineData("install.exe")]
    [InlineData(".esd")]
    public void ValidatorRejectsUnsafeLocalImageFileName(string fileName)
    {
        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Local = new WinPeLocalImageConfig { FileName = fileName },
            },
        };

        var result = WinPeConfigValidator.Validate(config);

        Assert.Contains(result.Errors, e => e.Code == "image.local.fileName");
    }

    [Theory]
    [InlineData(@"\\servidor\share\..\escape")]
    [InlineData(@"\\?\C:\Windows")]
    [InlineData(@"\\servidor")]
    [InlineData(@"C:\Backups")]
    public void ValidatorRejectsUnsafeFfuUncPath(string uncPath)
    {
        var config = new WinPeAutonomousConfig
        {
            Ffu = new WinPeFfuConfig
            {
                Enabled = true,
                Destination = new WinPeFfuDestinationConfig
                {
                    Mode = WinPeFfuDestinationMode.NetworkShare,
                    UncPath = uncPath,
                },
            },
        };

        var result = WinPeConfigValidator.Validate(config);

        Assert.Contains(result.Errors, e => e.Code == "ffu.destination.uncPath");
    }

    [Fact]
    public void ValidatorEnforcesFfuSplitRequiresUncompressedAndPositiveSize()
    {
        var compressedSplit = new WinPeAutonomousConfig
        {
            Ffu = new WinPeFfuConfig
            {
                Enabled = true,
                Compress = WinPeFfuCompression.Default,
                SplitSizeMb = 2048,
            },
        };
        var invalidSize = new WinPeAutonomousConfig
        {
            Ffu = new WinPeFfuConfig
            {
                Enabled = true,
                Compress = WinPeFfuCompression.None,
                SplitSizeMb = 0,
            },
        };
        var validSplit = new WinPeAutonomousConfig
        {
            Ffu = new WinPeFfuConfig
            {
                Enabled = true,
                Compress = WinPeFfuCompression.None,
                SplitSizeMb = 3800,
            },
        };

        Assert.Contains(WinPeConfigValidator.Validate(compressedSplit).Errors, e => e.Code == "ffu.splitRequiresUncompressed");
        Assert.Contains(WinPeConfigValidator.Validate(invalidSize).Errors, e => e.Code == "ffu.splitSizeMb");
        Assert.True(WinPeConfigValidator.Validate(validSplit).IsValid);
    }

    [Fact]
    public void ValidatorRequiresNetworkTestBeforeFormatWhenDownloadOrSmbBackupEnabled()
    {
        var downloadWithoutTest = new WinPeAutonomousConfig
        {
            Network = new WinPeNetworkConfig { TestBeforeFormat = false },
        };
        var smbFfuWithoutTest = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig { Source = WinPeImageSource.LocalMedia },
            Ffu = new WinPeFfuConfig
            {
                Enabled = true,
                Destination = new WinPeFfuDestinationConfig
                {
                    Mode = WinPeFfuDestinationMode.NetworkShare,
                    UncPath = @"\\srv\backups",
                },
            },
            Network = new WinPeNetworkConfig { TestBeforeFormat = false },
        };
        var offlineLocalWithoutTest = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig { Source = WinPeImageSource.LocalMedia },
            Network = new WinPeNetworkConfig { TestBeforeFormat = false },
        };

        Assert.Contains(WinPeConfigValidator.Validate(downloadWithoutTest).Errors, e => e.Code == "network.testBeforeFormat");
        Assert.Contains(WinPeConfigValidator.Validate(smbFfuWithoutTest).Errors, e => e.Code == "network.testBeforeFormat");
        Assert.True(WinPeConfigValidator.Validate(offlineLocalWithoutTest).IsValid);
    }

    [Fact]
    public void ValidatorEnforcesDiskBoundsAndPagingRules()
    {
        var config = new WinPeAutonomousConfig
        {
            Disk = new WinPeDiskConfig
            {
                WipeScope = WinPeWipeScope.AllInternal,
                SecondaryDataLabelPrefix = "Bad:Label",
                SystemPartitionMb = 50,
                Recovery = WinPeRecoveryMode.Partition,
                RecoveryPartitionMb = 100,
                MinimumOsDiskGb = 16,
            },
        };

        var result = WinPeConfigValidator.Validate(config);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Code == "disk.secondaryDataLabelPrefix");
        Assert.Contains(result.Errors, e => e.Code == "disk.systemPartitionMb");
        Assert.Contains(result.Errors, e => e.Code == "disk.recoveryPartitionMb");
        Assert.Contains(result.Errors, e => e.Code == "disk.minimumOsDiskGb");
    }

    [Fact]
    public void ValidatorAllowsDiskOutsideWipeScopeWithWarningAndIgnoresRecoverySizeWhenDisabled()
    {
        var config = new WinPeAutonomousConfig
        {
            Disk = new WinPeDiskConfig
            {
                WipeScope = WinPeWipeScope.AllHdd,
                OsDisk = WinPeOsDiskPolicy.Nvme,
                Recovery = WinPeRecoveryMode.None,
                RecoveryPartitionMb = 0,
            },
        };

        var result = WinPeConfigValidator.Validate(config);

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Code == "disk.osDiskAlwaysWiped");
    }

    [Fact]
    public void ValidatorRejectsLocalMediaWithoutEditionOrIndexAndInvalidSha256()
    {
        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig
                {
                    EditionId = null,
                    EditionIndex = null,
                    ExpectedSha256 = "abc",
                },
            },
        };

        var result = WinPeConfigValidator.Validate(config);

        Assert.Contains(result.Errors, e => e.Code == "image.local.editionRequired");
        Assert.Contains(result.Errors, e => e.Code == "image.local.expectedSha256");
    }

    [Fact]
    public void ValidatorRejectsInvalidScratchSpaceAndWarnsWhenSafetyWeakened()
    {
        var config = new WinPeAutonomousConfig
        {
            Safety = new WinPeSafetyConfig
            {
                CountdownSeconds = 0,
                BlockRepeatInstall = false,
            },
            WinPe = new WinPeImageBuildConfig
            {
                ScratchSpaceMb = 1024,
            },
        };

        var result = WinPeConfigValidator.Validate(config);

        Assert.Contains(result.Errors, e => e.Code == "winpe.scratchSpaceMb");
        Assert.Contains(result.Warnings, w => w.Code == "safety.countdownDisabled");
        Assert.Contains(result.Warnings, w => w.Code == "safety.repeatInstallAllowed");
    }
}
