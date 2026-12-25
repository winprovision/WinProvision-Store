using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Providers.WinProvisionCatalog.Orchestrator;

namespace WinProvision.Orchestration;

/// <summary>
/// Host-side adapter that gives the Provisioning domain an <see cref="IProfilePackageApplier"/> backed by
/// <see cref="MultiProviderOrchestrator"/>. It maps the profile's provider names to canonical provider ids and
/// delegates to the serialized mutation queue, so profile installs share the same lock as interactive commands.
/// </summary>
/// <remarks>
/// Logo após o OOBE a rede pode estar subindo e motores (WinGet, Chocolatey, Store) podem ainda não estar prontos.
/// Antes do primeiro pacote, verifica conectividade e faz bootstrap do provedor solicitado com poucas tentativas.
/// O desfecho vale para os demais pacotes da execução; falhas transitórias de rede na instalação têm uma nova tentativa.
/// </remarks>
public sealed class ProfilePackageApplier : IProfilePackageApplier
{
    public const int WinGetAttempts = 3;
    public const int NetworkAttempts = 3;
    private const int TooManyRequests = 429;
    public const string CatalogRouteStage = "catalog.route";

    private readonly MultiProviderOrchestrator _packages;
    private readonly Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>> _bootstrappers;
    private readonly Func<CancellationToken, Task<bool>>? _checkNetwork;
    private readonly TimeSpan _retryDelay;
    private readonly int _networkAttempts;
    private readonly ICatalogPackageApplier? _catalogApplier;
    private readonly Func<ExecutionPhase> _getPhase;
    private RunState _run = new();

    public ProfilePackageApplier(
        MultiProviderOrchestrator packages,
        Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>? ensureWinGet = null,
        TimeSpan? retryDelay = null)
        : this(
            packages,
            ensureWinGet is null
                ? null
                : new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>(StringComparer.OrdinalIgnoreCase)
                {
                    [ProviderIds.WinGet] = ensureWinGet,
                },
            checkNetwork: null,
            retryDelay: retryDelay)
    {
    }

    public ProfilePackageApplier(
        MultiProviderOrchestrator packages,
        IReadOnlyDictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>? bootstrappers,
        Func<CancellationToken, Task<bool>>? checkNetwork = null,
        TimeSpan? retryDelay = null,
        int networkAttempts = NetworkAttempts)
        : this(
            packages,
            bootstrappers,
            checkNetwork,
            retryDelay,
            networkAttempts,
            catalogApplier: null,
            executionPhase: ExecutionPhase.Interactive,
            phaseProvider: null)
    {
    }

    public ProfilePackageApplier(
        MultiProviderOrchestrator packages,
        IReadOnlyDictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>? bootstrappers,
        Func<CancellationToken, Task<bool>>? checkNetwork,
        TimeSpan? retryDelay,
        int networkAttempts,
        ICatalogPackageApplier? catalogApplier,
        ExecutionPhase executionPhase = ExecutionPhase.Interactive,
        Func<ExecutionPhase>? phaseProvider = null)
    {
        _packages = packages ?? throw new ArgumentNullException(nameof(packages));
        _bootstrappers = bootstrappers is null
            ? new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>>(bootstrappers, StringComparer.OrdinalIgnoreCase);
        _checkNetwork = checkNetwork;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(15);
        _networkAttempts = Math.Max(1, networkAttempts);
        _catalogApplier = catalogApplier;
        _getPhase = phaseProvider ?? (() => executionPhase);
    }

    /// <summary>Profile vocabulary to canonical provider id. Unknown names return <c>null</c>.</summary>
    public static string? ProviderIdFor(string provider) => provider switch
    {
        "winget" => ProviderIds.WinGet,
        "msstore" => ProviderIds.MicrosoftStore,
        "choco" => ProviderIds.Chocolatey,
        "winps" => ProviderIds.WindowsPowerShell,
        "pwsh" => ProviderIds.PowerShell7,
        _ => null,
    };

    /// <summary>O app fica aberto entre uma execução e outra: rede e provedores são verificados de novo a cada perfil.</summary>
    public void BeginRun() => _run = new RunState();

    /// <summary>
    /// No primeiro logon o provedor ainda pode não existir: ali só consulta depois que ele ficou pronto nesta execução.
    /// </summary>
    public async Task<bool> IsInstalledAsync(PackageApplyItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (ProviderIdFor(item.Provider) is not { } providerId)
            return false;

        var known = _run.Providers.TryGetValue(providerId, out var ready);
        if (known ? !ready!.IsSuccess : _getPhase() is not ExecutionPhase.Interactive)
            return false;

        return await _packages.IsInstalledAsync(new PackageIdentity(providerId, item.PackageId), cancellationToken).ConfigureAwait(false);
    }

    public async Task<OperationResult> InstallAsync(
        PackageApplyItem item,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        var providerId = ProviderIdFor(item.Provider);
        if (providerId is null)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument,
                $"Provedor '{item.Provider}' desconhecido no perfil.");

        var run = _run;

        if (_checkNetwork is not null)
        {
            var network = await EnsureNetworkAsync(run, progress, cancellationToken).ConfigureAwait(false);
            if (!network.IsSuccess)
                return network;
        }

        var phase = _getPhase();
        var isWinGet = string.Equals(providerId, ProviderIds.WinGet, StringComparison.OrdinalIgnoreCase);
        if (_catalogApplier is not null && isWinGet && phase is ExecutionPhase.SetupComplete or ExecutionPhase.FirstLogon)
        {
            var catalogRequest = new CatalogApplyRequest(
                item.PackageId,
                item.Version,
                item.Scope,
                phase,
                item.CustomArguments);

            var catalogResult = await _catalogApplier.TryInstallAsync(catalogRequest, progress, cancellationToken)
                .ConfigureAwait(false);

            switch (catalogResult.Outcome)
            {
                case CatalogApplyOutcome.Installed:
                case CatalogApplyOutcome.RebootRequired:
                    progress?.Report(new OperationProgress(
                        CatalogRouteStage,
                        Message: $"[{catalogResult.EngineUsed}] {item.PackageId}: instalado pelo catálogo v3 ({catalogResult.Reason})"));
                    return catalogResult.OperationResult;

                case CatalogApplyOutcome.FailedNoFallback:
                    progress?.Report(new OperationProgress(
                        CatalogRouteStage,
                        Message: $"[{catalogResult.EngineUsed}] {item.PackageId}: sem reserva ({catalogResult.Reason})"));
                    return catalogResult.OperationResult;

                case CatalogApplyOutcome.FallbackAllowed:
                    progress?.Report(new OperationProgress(
                        CatalogRouteStage,
                        Message: $"[winget] {item.PackageId}: reserva para WinGet ({catalogResult.Reason})"));
                    break;
            }
        }
        else if (isWinGet)
        {
            progress?.Report(new OperationProgress(
                CatalogRouteStage,
                Message: $"[winget] {item.PackageId}: uso direto do WinGet (fase {phase})"));
        }

        if (_bootstrappers.TryGetValue(providerId, out var bootstrapper))
        {
            var ready = await EnsureProviderAsync(run, providerId, bootstrapper, progress, cancellationToken).ConfigureAwait(false);
            if (!ready.IsSuccess)
                return ready;
        }

        var request = new InstallRequest(
            new PackageIdentity(providerId, item.PackageId),
            item.Version,
            item.Scope,
            Silent: true,
            CustomArguments: item.CustomArguments);

        var result = await _packages.InstallAsync(request, progress, cancellationToken).ConfigureAwait(false);
        if (result.ErrorCode is OperationErrorCode.NetworkUnavailable or OperationErrorCode.Timeout)
        {
            progress?.Report(new OperationProgress($"{providerId}.install",
                Message: $"Falha transitória ao instalar '{item.PackageId}' ({result.Message}); tentando novamente..."));
            if (_retryDelay > TimeSpan.Zero)
                await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
            result = await _packages.InstallAsync(request, progress, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<OperationResult> EnsureNetworkAsync(RunState run, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (run.Network is { } known)
            return known;

        for (var attempt = 1; ; attempt++)
        {
            bool online;
            try
            {
                online = await _checkNetwork!(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                online = false;
            }

            if (online)
                return run.Network = OperationResult.Ok();

            if (attempt == _networkAttempts)
            {
                return run.Network = OperationResult.Fail(
                    OperationErrorCode.NetworkUnavailable,
                    "Sem conexão com a internet; a instalação de pacotes foi ignorada (os ajustes locais do perfil continuam normalmente).");
            }

            progress?.Report(new OperationProgress("network.check",
                Message: $"Aguardando rede disponível (tentativa {attempt} de {_networkAttempts})..."));
            if (_retryDelay > TimeSpan.Zero)
                await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<OperationResult> EnsureProviderAsync(
        RunState run,
        string providerId,
        Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>> bootstrapper,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (run.Providers.TryGetValue(providerId, out var known))
            return known;

        var label = providerId == ProviderIds.WinGet ? "WinGet" : providerId;
        for (var attempt = 1; ; attempt++)
        {
            var result = await bootstrapper(progress, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
                return run.Providers[providerId] = result;

            // Bloqueio por excesso de pedidos dura bem mais que a espera entre tentativas, e insistir pode renová-lo.
            if (result.NativeExitCode == TooManyRequests)
            {
                return run.Providers[providerId] = OperationResult.Fail(
                    OperationErrorCode.ProviderUnavailable,
                    $"{label} indisponível: {result.Message}",
                    result.NativeExitCode);
            }

            if (attempt == WinGetAttempts)
            {
                return run.Providers[providerId] = OperationResult.Fail(
                    OperationErrorCode.ProviderUnavailable,
                    $"{label} continua indisponível após {WinGetAttempts} tentativas de bootstrap (verifique a rede): {result.Message}",
                    result.NativeExitCode);
            }

            progress?.Report(new OperationProgress($"{providerId}.bootstrap",
                Message: $"{label} ainda indisponível (tentativa {attempt} de {WinGetAttempts}): {result.Message}"));
            if (_retryDelay > TimeSpan.Zero)
                await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>O que já se sabe da rede e dos provedores na execução atual.</summary>
    private sealed class RunState
    {
        public Dictionary<string, OperationResult> Providers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public OperationResult? Network { get; set; }
    }
}
