using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Providers;
using WinProvision.Providers.Chocolatey.Orchestrator;
using WinProvision.Providers.MicrosoftStore.Orchestrator;
using WinProvision.Providers.PowerShell.Orchestrator;
using WinProvision.Providers.PowerShell7.Orchestrator;
using WinProvision.Providers.WinGet.Orchestrator;

namespace WinProvision.Orchestration;

/// <summary>
/// Gestão dos motores para a tela Gerenciadores (BLOCO-35): saúde, reparo (bootstrap) e fontes. Só fala com os
/// <c>*Orchestrator</c>; os especialistas continuam isolados.
/// </summary>
public interface IEngineManagement
{
    IReadOnlyList<string> KnownProviders { get; }

    Task<OperationResult<bool>> CheckHealthAsync(string providerId, CancellationToken cancellationToken = default);

    Task<OperationResult> RepairAsync(string providerId, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);

    Task<OperationResult<IReadOnlyList<PackageSource>>> GetSourcesAsync(string providerId, CancellationToken cancellationToken = default);

    /// <summary>Arquivos das fontes que não puderam ser listados, com o motivo.</summary>
    Task<IReadOnlyList<string>> GetSourceProblemsAsync(string providerId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    Task<ManagerExecutableInfo> GetInfoAsync(string providerId, CancellationToken cancellationToken = default);

    /// <summary>Se o provedor informa a data de lançamento dos pacotes; sem a capacidade, <see cref="ReleaseDateSupport.No"/>.</summary>
    ReleaseDateSupport GetReleaseDateSupport(string providerId) => ReleaseDateSupport.No;

    Task<OperationResult> AddSourceAsync(string providerId, string name, string url, CancellationToken cancellationToken = default);

    Task<OperationResult> RemoveSourceAsync(string providerId, string name, CancellationToken cancellationToken = default);

    /// <summary>Se a fonte pode publicar instaladores sem assinatura válida; só provedores com a capacidade aceitam.</summary>
    Task<OperationResult> SetSourceTrustedAsync(string providerId, string name, bool trusted, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, $"Provedor '{providerId}' não tem essa opção."));
}

public sealed class EngineManagement(
    ProviderRegistry registry,
    Lazy<WinGetOrchestrator> winGet,
    Lazy<StoreOrchestrator> store,
    Lazy<ChocolateyOrchestrator> chocolatey,
    Lazy<WindowsPowerShellOrchestrator> windowsPowerShell,
    Lazy<PowerShell7Orchestrator> powerShell7) : IEngineManagement
{
    private readonly ProviderRegistry _registry = registry ?? throw new ArgumentNullException(nameof(registry));

    public IReadOnlyList<string> KnownProviders => _registry.ProviderIds;

    public Task<OperationResult<bool>> CheckHealthAsync(string providerId, CancellationToken cancellationToken = default)
    {
        var resolved = _registry.Resolve(providerId);
        return resolved.IsSuccess && resolved.Value is not null
            ? resolved.Value.CheckHealthAsync(cancellationToken)
            : Task.FromResult(OperationResults.Fail<bool>(
                OperationErrorCode.ProviderUnavailable,
                resolved.Message ?? $"Provedor '{providerId}' indisponível."));
    }

    public Task<OperationResult> RepairAsync(string providerId, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
        providerId switch
        {
            ProviderIds.WinGet => winGet.Value.ProvisionAsync(progress, cancellationToken),
            ProviderIds.MicrosoftStore => store.Value.ProvisionAsync(progress, cancellationToken),
            ProviderIds.Chocolatey => chocolatey.Value.ProvisionAsync(progress, cancellationToken),
            ProviderIds.WindowsPowerShell => windowsPowerShell.Value.ProvisionAsync(progress, cancellationToken),
            ProviderIds.PowerShell7 => powerShell7.Value.ProvisionAsync(progress, cancellationToken),
            ProviderIds.InstallerPackages => CheckOnlyAsync(providerId, cancellationToken),
            _ => Task.FromResult(OperationResult.Fail(
                OperationErrorCode.ProviderUnavailable,
                $"Provedor '{providerId}' não possui reparo.")),
        };

    public async Task<OperationResult<IReadOnlyList<PackageSource>>> GetSourcesAsync(string providerId, CancellationToken cancellationToken = default)
    {
        var resolved = _registry.Resolve(providerId);
        if (!resolved.IsSuccess || resolved.Value is null)
            return OperationResults.Fail<IReadOnlyList<PackageSource>>(
                OperationErrorCode.ProviderUnavailable,
                resolved.Message ?? $"Provedor '{providerId}' indisponível.");

        if (resolved.Value is not IPackageSourceProvider sources)
            return OperationResults.Fail<IReadOnlyList<PackageSource>>(
                OperationErrorCode.NotSupported,
                $"Provedor '{providerId}' não gerencia fontes.");

        return await sources.GetSourcesAsync(cancellationToken);
    }

    public Task<ManagerExecutableInfo> GetInfoAsync(string providerId, CancellationToken cancellationToken = default) =>
        _registry.Resolve(providerId).Value is IPackageManagerInfoProvider info
            ? info.GetManagerInfoAsync(cancellationToken)
            : Task.FromResult(new ManagerExecutableInfo(null, string.Empty));

    public Task<IReadOnlyList<string>> GetSourceProblemsAsync(string providerId, CancellationToken cancellationToken = default) =>
        _registry.Resolve(providerId).Value is IPackageSourceProblemProvider problems
            ? problems.GetSourceProblemsAsync(cancellationToken)
            : Task.FromResult<IReadOnlyList<string>>([]);

    public ReleaseDateSupport GetReleaseDateSupport(string providerId) =>
        _registry.Resolve(providerId).Value is IPackageReleaseDateSupport support ? support.ReleaseDateSupport : ReleaseDateSupport.No;

    public Task<OperationResult> AddSourceAsync(string providerId, string name, string url, CancellationToken cancellationToken = default) =>
        _registry.Resolve(providerId).Value is IPackageSourceProvider sources
            ? sources.AddSourceAsync(name, url, cancellationToken)
            : NoSources(providerId);

    public Task<OperationResult> RemoveSourceAsync(string providerId, string name, CancellationToken cancellationToken = default) =>
        _registry.Resolve(providerId).Value is IPackageSourceProvider sources
            ? sources.RemoveSourceAsync(name, cancellationToken)
            : NoSources(providerId);

    public Task<OperationResult> SetSourceTrustedAsync(string providerId, string name, bool trusted, CancellationToken cancellationToken = default) =>
        _registry.Resolve(providerId).Value is IPackageSourceTrustProvider sources
            ? sources.SetSourceTrustedAsync(name, trusted, cancellationToken)
            : Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, $"Provedor '{providerId}' não tem essa opção."));

    // Usa o Windows Installer do sistema: não há o que baixar, só conferir.
    private async Task<OperationResult> CheckOnlyAsync(string providerId, CancellationToken cancellationToken)
    {
        var health = await CheckHealthAsync(providerId, cancellationToken).ConfigureAwait(false);
        return health.Value
            ? OperationResult.Ok()
            : OperationResult.Fail(OperationErrorCode.ProviderUnavailable, health.Message ?? "O Windows Installer (msiexec.exe) não foi encontrado.");
    }

    private static Task<OperationResult> NoSources(string providerId) =>
        Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, $"Provedor '{providerId}' não gerencia fontes."));
}
