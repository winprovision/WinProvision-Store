using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>Resultado terminal da instalação de um pacote pelo catálogo v3.</summary>
public enum CatalogInstallStatus
{
    Success = 0,
    RebootRequired = 1,
    FallbackToWinGet = 2,
    Failed = 3,
    Cancelled = 4
}

/// <summary>Nó resolvido no grafo de dependências do catálogo v3.</summary>
public sealed record CatalogDependencyNode(
    string Id,
    string? MinVersion = null,
    IReadOnlyList<CatalogDependencyCandidate>? Dependencies = null);

/// <summary>Solicitação de instalação direta de um instalador selecionado do catálogo v3.</summary>
public sealed record CatalogInstallRequest(
    string PackageId,
    string Version,
    CatalogInstallerCandidate Installer)
{
    public PackageScope RequestedScope { get; init; } = PackageScope.Default;
    public ExecutionPhase Phase { get; init; } = ExecutionPhase.Interactive;
    public bool AllowElevation { get; init; } = true;
    public string? ProfileCustomArgs { get; init; }
    public string? DownloadDirectory { get; init; }
    public long? ExpectedSizeBytes { get; init; }
    public TimeSpan? ProcessTimeout { get; init; }
    public bool AllowLoopbackHttp { get; init; }

    /// <summary>
    /// Indica se o contexto atual permite elevação. <see cref="ExecutionPhase.FirstLogon"/> nunca é elevado.
    /// </summary>
    public bool IsElevationAllowed => AllowElevation && Phase != ExecutionPhase.FirstLogon;
}

/// <summary>Resultado detalhado da execução do instalador do catálogo v3.</summary>
public sealed record CatalogInstallResult
{
    public required CatalogInstallStatus Status { get; init; }
    public bool IsSuccess => Status is CatalogInstallStatus.Success or CatalogInstallStatus.RebootRequired;
    public bool RebootRequired => Status == CatalogInstallStatus.RebootRequired;
    public required bool StartedInstaller { get; init; }
    public required bool FallbackAllowed { get; init; }
    public OperationErrorCode ErrorCode { get; init; } = OperationErrorCode.None;
    public int? ExitCode { get; init; }
    public string? Reason { get; init; }
    public string? ExecutedFileName { get; init; }
    public IReadOnlyList<string> ExecutedArguments { get; init; } = [];

    public OperationResult ToOperationResult() =>
        Status switch
        {
            CatalogInstallStatus.Success => OperationResult.Ok(Reason),
            CatalogInstallStatus.RebootRequired => OperationResult.RebootRequired(Reason),
            CatalogInstallStatus.Cancelled => OperationResult.CancelledResult(Reason),
            _ => OperationResult.Fail(
                ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : ErrorCode,
                Reason ?? "Falha na instalação pelo catálogo.",
                ExitCode)
        };
}
