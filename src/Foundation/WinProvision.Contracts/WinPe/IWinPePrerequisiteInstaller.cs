using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>
/// Porta estreita para instalar pacotes de pré-requisito do WinPE (ADK e complemento) sem acoplar
/// <c>Extensions.WinPe</c> aos provedores. Ligada em <c>WinProvision.Composition</c> ao WinGet integrado.
/// </summary>
public interface IWinPePackageInstaller
{
    Task<OperationResult> InstallPackageAsync(
        string packageId,
        string version,
        string? overrideArguments = null,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Instala ou repara o ambiente ADK e complemento WinPE em versões consonantes.</summary>
public interface IWinPePrerequisiteInstaller
{
    Task<OperationResult> InstallOrRepairAsync(
        WinPeEnvironmentStatus status,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
