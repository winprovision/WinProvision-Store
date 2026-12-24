using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Providers.WinProvisionCatalog.Catalog;

namespace WinProvision.Providers.WinProvisionCatalog.Orchestrator;

/// <summary>Desfecho da tentativa de instalação pelo catálogo v3.</summary>
public enum CatalogApplyOutcome
{
    Installed = 0,
    RebootRequired = 1,
    FallbackAllowed = 2,
    FailedNoFallback = 3
}

/// <summary>Solicitação de instalação via catálogo v3 para uma fase de provisionamento.</summary>
public sealed record CatalogApplyRequest(
    string PackageId,
    string? Version = null,
    PackageScope Scope = PackageScope.Default,
    ExecutionPhase Phase = ExecutionPhase.Interactive,
    string? CustomArguments = null)
{
    public bool AllowElevation { get; init; } = true;
    public string? SystemArchitecture { get; init; }
    public IReadOnlyList<string>? PreferredLocales { get; init; }
    public bool AllowX64OnArm64 { get; init; } = true;
    public string? DownloadDirectory { get; init; }
    public TimeSpan? ProcessTimeout { get; init; }
    public bool AllowLoopbackHttp { get; init; }

    /// <summary>
    /// Indica se o contexto atual permite elevação. <see cref="ExecutionPhase.FirstLogon"/> nunca é elevado.
    /// </summary>
    public bool IsElevationAllowed => AllowElevation && Phase != ExecutionPhase.FirstLogon;
}

/// <summary>Resultado da tentativa de instalação via catálogo v3, indicando se a reserva ao WinGet é permitida.</summary>
public sealed record CatalogApplyResult(
    CatalogApplyOutcome Outcome,
    string Reason,
    OperationResult OperationResult,
    string EngineUsed = "catalog-v3")
{
    public static CatalogApplyResult Installed(
        string reason,
        OperationResult? operationResult = null,
        string engineUsed = "catalog-v3") =>
        new(CatalogApplyOutcome.Installed, reason, operationResult ?? OperationResult.Ok(reason), engineUsed);

    public static CatalogApplyResult RebootRequired(
        string reason,
        OperationResult? operationResult = null,
        string engineUsed = "catalog-v3") =>
        new(CatalogApplyOutcome.RebootRequired, reason, operationResult ?? OperationResult.RebootRequired(reason), engineUsed);

    public static CatalogApplyResult Fallback(
        string reason,
        OperationResult? operationResult = null,
        string engineUsed = "catalog-v3") =>
        new(
            CatalogApplyOutcome.FallbackAllowed,
            reason,
            operationResult ?? OperationResult.Fail(OperationErrorCode.NotSupported, reason),
            engineUsed);

    public static CatalogApplyResult FailNoFallback(
        string reason,
        OperationResult? operationResult = null,
        string engineUsed = "catalog-v3") =>
        new(
            CatalogApplyOutcome.FailedNoFallback,
            reason,
            operationResult ?? OperationResult.Fail(OperationErrorCode.Unknown, reason),
            engineUsed);
}

/// <summary>Contrato de orquestração do catálogo v3 consumido pela camada <c>WinProvision.Orchestration</c>.</summary>
public interface ICatalogPackageApplier
{
    Task<CatalogApplyResult> TryInstallAsync(
        CatalogApplyRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    CatalogCacheStatus GetCacheStatus();
}
