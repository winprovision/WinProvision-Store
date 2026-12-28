using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Parâmetros para construção do <c>boot.wim</c> do modo autônomo a partir do Windows ADK.</summary>
public sealed record WinPeBootImageBuildRequest(
    WinPeEnvironmentStatus Environment,
    WinPeAutonomousConfig Config,
    string WorkDirectory,
    string PeAgentExecutablePath,
    string OutputBootWimPath,
    IReadOnlyList<string>? DriverDirectories = null,
    string? TemplateCacheDirectory = null);

/// <summary>Resultado da construção do <c>boot.wim</c>.</summary>
public sealed record WinPeBootImageBuildResult(
    string BootWimPath,
    long SizeBytes,
    IReadOnlyList<string> InstalledComponents,
    IReadOnlyList<string> InstalledLanguagePackages,
    bool UsedTemplateCache,
    bool Compacted,
    IReadOnlyList<string> CleanedOrphanMounts,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Constrói o <c>boot.wim</c> a partir do <c>winpe.wim</c> do ADK: monta com DISM, instala componentes opcionais
/// em ordem de dependências com pacotes de idioma, aplica locale/teclado/fuso/scratch space/drivers, copia
/// <c>winpe-agent.exe</c>, <c>aria2</c> verificado pelo pin e <c>startnet.cmd</c>, e desmonta com <c>/Commit</c>
/// (ou <c>/Discard</c> em qualquer falha ou cancelamento). Exige processo já elevado.
/// </summary>
public interface IWinPeBootImageBuilder
{
    Task<OperationResult<WinPeBootImageBuildResult>> BuildAsync(
        WinPeBootImageBuildRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Desmonta com <c>/Discard</c> apenas montagens órfãs do DISM pertencentes a pastas de trabalho criadas pelo WinProvision.
    /// </summary>
    Task<OperationResult<IReadOnlyList<string>>> CleanupOrphanMountsAsync(
        WinPeEnvironmentStatus environment,
        string workDirectory,
        CancellationToken cancellationToken = default);
}
