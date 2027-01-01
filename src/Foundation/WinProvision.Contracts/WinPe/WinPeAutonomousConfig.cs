using System.Text.Json.Serialization;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Contracts.WinPe;

public enum WinPeExecutionMode
{
    Autonomous,
    Interactive,
}

public enum WinPeImageSource
{
    DownloadEsd,
    IncludeOfficialEsd,
    LocalMedia,
}

public enum WinPeDownloadStrategy
{
    StageOnTargetDisk,
    WipeThenDownload,
}

public enum WinPeWipeScope
{
    OsDiskOnly,
    AllSsd,
    AllHdd,
    AllInternal,
}

public enum WinPeOsDiskPolicy
{
    PreferNvmeThenSataSsdThenHdd,
    Nvme,
    SataSsd,
    Hdd,
}

public enum WinPeOsDiskTieBreaker
{
    AbortIfMultiple,
    Largest,
    Smallest,
}

public enum WinPePartitionLayout
{
    Automatic,
    Gpt,
    Mbr,
}

public enum WinPeRecoveryMode
{
    Partition,
    None,
}

public enum WinPeFfuDestinationMode
{
    ExternalDrive,
    NetworkShare,
}

public enum WinPeFfuCompression
{
    Default,
    None,
}

public enum WinPeAnswerFileMode
{
    FromProvisioning,
    ImportedFile,
    None,
}

public enum WinPePostInstallAction
{
    Reboot,
    Shutdown,
    StayInWinPe,
}

public enum WinPeFatalErrorShell
{
    PowerShell,
    Cmd,
    None,
}

public enum WinPeProfilePreset
{
    Complete,
    Minimal,
    Custom,
}

public enum WinPeOutputTarget
{
    UsbDualPartition,
    Iso,
    Folder,
}

/// <summary>Configuração declarativa do modo autônomo gravada em <c>WinProvision\WinPE\winpe-config.json</c>.</summary>
/// <remarks>Usa <c>set</c>: com <c>init</c>, o gerador de JSON zera os padrões dos campos ausentes no arquivo.</remarks>
public sealed record WinPeAutonomousConfig
{
    public const int CurrentSchemaVersion = 3;
    public const string DefaultFileName = "winpe-config.json";

    [JsonRequired]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public WinPeExecutionMode Mode { get; set; } = WinPeExecutionMode.Autonomous;
    [JsonRequired]
    public Guid MediaId { get; set; } = Guid.NewGuid();
    public WinPeLocaleConfig Locale { get; set; } = new();
    public WinPeImageConfig Image { get; set; } = new();
    public WinPeDiskConfig Disk { get; set; } = new();
    public WinPeNetworkConfig Network { get; set; } = new();
    public WinPeFfuConfig Ffu { get; set; } = new();
    public WinPeAnswerFileConfig AnswerFile { get; set; } = new();
    public WinPeDriversConfig Drivers { get; set; } = new();
    public WinPePackagesConfig Packages { get; set; } = new();
    public WinPeOemConfig Oem { get; set; } = new();
    public WinPeSafetyConfig Safety { get; set; } = new();
    public WinPeBehaviorConfig Behavior { get; set; } = new();
    public WinPeImageBuildConfig WinPe { get; set; } = new();
}

public sealed record WinPeLocaleConfig
{
    public string Language { get; set; } = "pt-BR";
    public string Keyboard { get; set; } = "0416:00010416";
}

public sealed record WinPeImageConfig
{
    public WinPeImageSource Source { get; set; } = WinPeImageSource.DownloadEsd;
    public WinPeDownloadImageConfig Download { get; set; } = new();
    public WinPeLocalImageConfig Local { get; set; } = new();
}

public sealed record WinPeDownloadImageConfig
{
    public const string DefaultReleaseId = "win11-26h2";
    public const string DefaultReleaseLabel = "Windows 11 26H2";
    public const string DefaultCatalogUrl = "https://download.microsoft.com/download/94d0e279-394d-40cf-a23a-3f466694fe27/products.xml";

    public string ReleaseId { get; set; } = DefaultReleaseId;
    public string ReleaseLabel { get; set; } = DefaultReleaseLabel;
    public string CatalogUrl { get; set; } = DefaultCatalogUrl;
    public WindowsCatalogFormat CatalogFormat { get; set; } = WindowsCatalogFormat.Xml;
    public string LanguageCode { get; set; } = "pt-br";
    public string Architecture { get; set; } = "x64";
    public string EditionId { get; set; } = "Professional";
    public WinPeDownloadStrategy Strategy { get; set; } = WinPeDownloadStrategy.StageOnTargetDisk;
    public bool AllowFallbackToWipe { get; set; }
    public bool ReuseExistingLocalEsd { get; set; } = true;
    public bool DeleteCacheAfterApply { get; set; } = true;

    public WindowsReleaseInfo ToReleaseInfo() => new()
    {
        Id = ReleaseId,
        OsFamily = ReleaseId.StartsWith("win10-", StringComparison.OrdinalIgnoreCase)
            ? WindowsReleaseCatalogDocument.Windows10Family
            : WindowsReleaseCatalogDocument.Windows11Family,
        Version = ReleaseId.Split('-', 2) is [_, var ver] ? ver.ToUpperInvariant() : ReleaseId,
        DisplayName = string.IsNullOrWhiteSpace(ReleaseLabel) ? ReleaseId : ReleaseLabel,
        CatalogUrl = CatalogUrl,
        CatalogFormat = CatalogFormat,
    };
}

public sealed record WinPeLocalImageConfig
{
    public string? FileName { get; set; }
    public IReadOnlyList<string> SearchDirs { get; set; } = ["sources", @"WinProvision\Images"];
    public string? EditionId { get; set; } = "Professional";
    public int? EditionIndex { get; set; }
    public string? ExpectedSha256 { get; set; }
}

public sealed record WinPeDiskConfig
{
    public WinPeWipeScope WipeScope { get; set; } = WinPeWipeScope.OsDiskOnly;
    public WinPeOsDiskPolicy OsDisk { get; set; } = WinPeOsDiskPolicy.PreferNvmeThenSataSsdThenHdd;
    public WinPeOsDiskTieBreaker OsDiskTieBreaker { get; set; } = WinPeOsDiskTieBreaker.AbortIfMultiple;
    public string SecondaryDataLabelPrefix { get; set; } = "Data";
    public WinPePartitionLayout Layout { get; set; } = WinPePartitionLayout.Automatic;
    public int SystemPartitionMb { get; set; } = 300;
    public WinPeRecoveryMode Recovery { get; set; } = WinPeRecoveryMode.Partition;
    public int RecoveryPartitionMb { get; set; } = 1000;
    public int MinimumOsDiskGb { get; set; } = 64;
    public bool RequireEmptyDisk { get; set; }
    public bool AllowUnknownMediaType { get; set; }
    public bool CompactOs { get; set; }
}

public sealed record WinPeNetworkConfig
{
    public bool TestBeforeFormat { get; set; } = true;
    public int WaitTimeoutSeconds { get; set; } = 120;
    public IReadOnlyList<string> TestEndpoints { get; set; } =
    [
        "https://download.microsoft.com",
        "https://go.microsoft.com",
    ];
    public WinPeProxyConfig Proxy { get; set; } = new();
    public WinPeNtpConfig Ntp { get; set; } = new();
}

public sealed record WinPeProxyConfig
{
    public bool Enabled { get; set; }
    public string? Url { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }

    /// <summary>A senha nunca entra em logs nem em mensagens.</summary>
    public override string ToString() => $"WinPeProxyConfig {{ Enabled = {Enabled}, Url = {Url} }}";
}

public sealed record WinPeNtpConfig
{
    public bool Enabled { get; set; } = true;
    public IReadOnlyList<string> Servers { get; set; } = ["time.windows.com", "pool.ntp.org"];
    public int MaxDriftMinutes { get; set; } = 5;
    public bool FallbackHttpDate { get; set; } = true;
}

public sealed record WinPeFfuConfig
{
    public bool Enabled { get; set; }
    public WinPeFfuDestinationConfig Destination { get; set; } = new();
    public WinPeFfuCompression Compress { get; set; } = WinPeFfuCompression.Default;
    public int? SplitSizeMb { get; set; }
    public bool AbortOnFailure { get; set; } = true;
    public bool VerifySha256 { get; set; } = true;
}

public sealed record WinPeFfuDestinationConfig
{
    public WinPeFfuDestinationMode Mode { get; set; } = WinPeFfuDestinationMode.ExternalDrive;
    public string? RelativePath { get; set; } = "Backups";
    public string? UncPath { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }

    /// <summary>A senha nunca entra em logs nem em mensagens.</summary>
    public override string ToString() =>
        $"WinPeFfuDestinationConfig {{ Mode = {Mode}, RelativePath = {RelativePath}, UncPath = {UncPath} }}";
}

public sealed record WinPeAnswerFileConfig
{
    public WinPeAnswerFileMode Mode { get; set; } = WinPeAnswerFileMode.FromProvisioning;
    public string RelativePath { get; set; } = ProvisioningMediaLayout.AnswerFileRelativePath;
    public string? Sha256 { get; set; }
}

public sealed record WinPeDriversConfig
{
    public string RelativePath { get; set; } = "$WinPEDriver$";
}

public sealed record WinPePackagesConfig
{
    public string? MsuRelativePath { get; set; } = "$WinPEPackage$";
}

public sealed record WinPeOemConfig
{
    public bool Enabled { get; set; } = true;
    public string RelativePath { get; set; } = "$OEM$";
    public bool FailOnError { get; set; }
}

public sealed record WinPeSafetyConfig
{
    public int CountdownSeconds { get; set; } = 30;
    public bool BlockRepeatInstall { get; set; } = true;
    public bool WarnOnBattery { get; set; } = true;
    public bool BlockOnBattery { get; set; }
}

public sealed record WinPeBehaviorConfig
{
    public bool HighPerformancePowerPlan { get; set; } = true;
    public bool LogToMedia { get; set; } = true;
    public bool PauseBeforeWipe { get; set; }
    public bool PauseBeforeReboot { get; set; }
    public WinPePostInstallAction PostInstallAction { get; set; } = WinPePostInstallAction.Reboot;
    public int RebootCountdownSeconds { get; set; } = 10;
    public WinPeFatalErrorShell OpenShellOnFatalError { get; set; } = WinPeFatalErrorShell.PowerShell;
}

public sealed record WinPeImageBuildConfig
{
    public WinPeProfilePreset ProfilePreset { get; set; } = WinPeProfilePreset.Complete;
    public IReadOnlyList<string> OptionalComponents { get; set; } = WinPeOptionalComponentIds.DefaultEnabled;
    public bool IncludePortugueseLangPack { get; set; } = true;
    public int ScratchSpaceMb { get; set; } = 512;
    public bool ExportCompactBootWim { get; set; } = true;
    public bool InjectDriversIntoBootWim { get; set; } = true;
    public WinPeOutputTarget OutputTarget { get; set; } = WinPeOutputTarget.UsbDualPartition;
}
