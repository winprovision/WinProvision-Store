using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Parâmetros para preparação (staging) da estrutura completa da mídia WinPE autônoma.</summary>
public sealed record WinPeAutonomousMediaStageRequest(
    WinPeEnvironmentStatus Environment,
    WinPeAutonomousConfig Config,
    string BootWimPath,
    string OutputDirectory,
    ReadOnlyMemory<byte> AnswerFileContent = default,
    string? AnswerFileSourcePath = null,
    string? OemSourceDirectory = null,
    string? DriversSourceDirectory = null,
    string? PackagesSourceDirectory = null,
    string? BootstrapSourceDirectory = null,
    string? LocalImageSourcePath = null,
    string? WindowsReleasesCatalogJson = null,
    string? OfficialImageExpectedHash = null);

/// <summary>Resultado da preparação (staging) da mídia WinPE autônoma.</summary>
public sealed record WinPeAutonomousMediaStageResult(
    string OutputDirectory,
    string BootWimPath,
    string ConfigPath,
    string ManifestPath,
    string? AnswerFilePath,
    IReadOnlyList<string> CopiedLocalImagePaths,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Prepara a pasta de mídia WinPE (estrutura UEFI e BIOS do ADK, <c>sources\boot.wim</c>,
/// <c>WinProvision\WinPE\winpe-config.json</c>, <c>WinProvision\WinPE\winpe-manifest.json</c>,
/// <c>WinProvision\Unattend\autounattend.xml</c>, <c>WinProvision\App\</c>,
/// <c>$OEM$</c>, <c>$WinPEDriver$</c>, <c>$WinPEPackage$</c> e imagem local opcional).
/// Recusa pastas de saída não vazias que não tenham o marcador do WinProvision.
/// </summary>
public interface IWinPeAutonomousMediaStager
{
    Task<OperationResult<WinPeAutonomousMediaStageResult>> StageAsync(
        WinPeAutonomousMediaStageRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
