using System.Globalization;
using System.Runtime.InteropServices;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Core.Elevation;
using WinProvision.Engine.Base.Versioning;
using WinProvision.Providers.WinProvisionCatalog.Catalog;
using WinProvision.Providers.WinProvisionCatalog.Installer;

namespace WinProvision.Providers.WinProvisionCatalog.Orchestrator;

/// <summary>
/// Orquestrador do catálogo v3: resolve pacote/versão com cadeia de confiança (<see cref="CatalogClient"/>),
/// escolhe o instalador (<see cref="CatalogInstallerSelector"/>), ordena dependências sem ciclos
/// (<see cref="CatalogDependencyResolver"/>) e executa via <see cref="CatalogPackageInstaller"/>,
/// preservando a regra de nunca permitir reserva após o instalador iniciar, cancelamento ou recusa de elevação.
/// </summary>
public sealed class CatalogOrchestrator : ICatalogPackageApplier
{
    private readonly CatalogClient _catalogClient;
    private readonly CatalogPackageInstaller _packageInstaller;
    private readonly IExecutionEnvironment? _environment;
    private readonly Func<IReadOnlyList<string>>? _preferredLocalesProvider;

    public CatalogOrchestrator(
        CatalogClient catalogClient,
        CatalogPackageInstaller packageInstaller,
        IExecutionEnvironment? environment = null,
        Func<IReadOnlyList<string>>? preferredLocalesProvider = null)
    {
        _catalogClient = catalogClient ?? throw new ArgumentNullException(nameof(catalogClient));
        _packageInstaller = packageInstaller ?? throw new ArgumentNullException(nameof(packageInstaller));
        _environment = environment;
        _preferredLocalesProvider = preferredLocalesProvider;
    }

    public CatalogCacheStatus GetCacheStatus() => _catalogClient.GetCachedStatus();

    public async Task<CatalogApplyResult> TryInstallAsync(
        CatalogApplyRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.PackageId))
        {
            const string emptyMessage = "Identificador de pacote vazio para consulta no catálogo v3.";
            return CatalogApplyResult.Fallback(
                emptyMessage,
                OperationResult.Fail(OperationErrorCode.InvalidArgument, emptyMessage));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            var cancelledBeforeStart = $"Instalação de '{request.PackageId}' cancelada antes de iniciar.";
            return CatalogApplyResult.FailNoFallback(
                cancelledBeforeStart,
                OperationResult.CancelledResult(cancelledBeforeStart));
        }

        try
        {
            var systemArchitecture = ResolveSystemArchitecture(request);
            var preferredLocales = ResolvePreferredLocales(request);
            var selectionRequest = new InstallerSelectionRequest(
                systemArchitecture,
                request.Scope,
                preferredLocales,
                AllowElevation: request.IsElevationAllowed,
                AllowX64OnArm64: request.AllowX64OnArm64,
                MachineContext: request.Phase == ExecutionPhase.SetupComplete);

            var rootResolved = await ResolveNodeAsync(
                request.PackageId.Trim(),
                request.Version,
                selectionRequest,
                cancellationToken).ConfigureAwait(false);

            if (rootResolved.Failure is not null)
                return rootResolved.Failure;

            var rootNode = rootResolved.Node!;

            if (rootNode.SelectedInstaller.Dependencies.Count == 0)
            {
                var singleResult = await ExecuteInstallAsync(
                    rootNode,
                    request,
                    isRoot: true,
                    progress,
                    cancellationToken).ConfigureAwait(false);

                if (!singleResult.IsSuccess)
                    return MapInstallFailure(singleResult, rootNode.Package.Product.Id);

                var reason = singleResult.Reason ?? $"Instalação de '{rootNode.Package.Product.Id}' concluída pelo catálogo v3.";
                return singleResult.RebootRequired
                    ? CatalogApplyResult.RebootRequired(reason, singleResult.ToOperationResult())
                    : CatalogApplyResult.Installed(reason, singleResult.ToOperationResult());
            }

            return await InstallWithDependenciesAsync(
                rootNode,
                request,
                selectionRequest,
                progress,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var cancelledMessage = $"Instalação de '{request.PackageId}' cancelada.";
            return CatalogApplyResult.FailNoFallback(
                cancelledMessage,
                OperationResult.CancelledResult(cancelledMessage));
        }
    }

    private async Task<CatalogApplyResult> InstallWithDependenciesAsync(
        ResolvedNode rootNode,
        CatalogApplyRequest request,
        InstallerSelectionRequest selectionRequest,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var resolvedNodes = new Dictionary<string, ResolvedNode>(StringComparer.OrdinalIgnoreCase)
        {
            [rootNode.Package.Product.Id] = rootNode,
            [request.PackageId.Trim()] = rootNode
        };

        CatalogApplyResult? dependencyFailure = null;
        var roots = new[] { new CatalogDependencyCandidate(rootNode.Package.Product.Id, rootNode.Package.Version.Version) };

        var resolution = await CatalogDependencyResolver.ResolveAsync(
            roots,
            async (depId, ct) =>
            {
                if (resolvedNodes.TryGetValue(depId, out var existing))
                    return existing.ToDependencyNode();

                var resolved = await ResolveNodeAsync(depId, requestedVersion: null, selectionRequest, ct)
                    .ConfigureAwait(false);

                if (resolved.Failure is not null)
                {
                    dependencyFailure ??= resolved.Failure;
                    return null;
                }

                var node = resolved.Node!;
                resolvedNodes[depId] = node;
                resolvedNodes[node.Package.Product.Id] = node;
                return node.ToDependencyNode();
            },
            cancellationToken).ConfigureAwait(false);

        if (!resolution.IsSuccess)
        {
            if (resolution.Failure == CatalogDependencyResolutionFailure.CycleDetected)
            {
                var cycleReason = resolution.Reason ?? "Ciclo de dependências detectado no catálogo v3.";
                return CatalogApplyResult.Fallback(
                    cycleReason,
                    OperationResult.Fail(OperationErrorCode.CatalogError, cycleReason));
            }

            if (dependencyFailure is not null)
                return dependencyFailure;

            var reason = resolution.Reason ?? "Falha ao resolver dependências no catálogo v3.";
            return CatalogApplyResult.Fallback(
                reason,
                OperationResult.Fail(OperationErrorCode.CatalogError, reason));
        }

        // Valida versão mínima declarada de todas as dependências antes de iniciar qualquer instalador.
        foreach (var orderedNode in resolution.OrderedNodes)
        {
            var resolvedNode = resolvedNodes[orderedNode.Id];
            var isRoot = string.Equals(resolvedNode.Package.Product.Id, rootNode.Package.Product.Id, StringComparison.OrdinalIgnoreCase);

            if (!isRoot && !string.IsNullOrWhiteSpace(orderedNode.MinVersion))
            {
                var actualVersion = resolvedNode.Package.Version.Version;
                if (VersionComparer.Compare(actualVersion, orderedNode.MinVersion) < 0)
                {
                    var versionReason =
                        $"Dependência '{resolvedNode.Package.Product.Id}' na versão '{actualVersion}' é inferior à versão mínima '{orderedNode.MinVersion}'.";
                    return CatalogApplyResult.Fallback(
                        versionReason,
                        OperationResult.Fail(OperationErrorCode.PackageNotFound, versionReason));
                }
            }
        }

        var anyRebootRequired = false;
        string? rebootReason = null;
        string? rootSuccessReason = null;

        foreach (var orderedNode in resolution.OrderedNodes)
        {
            var resolvedNode = resolvedNodes[orderedNode.Id];
            var isRoot = string.Equals(resolvedNode.Package.Product.Id, rootNode.Package.Product.Id, StringComparison.OrdinalIgnoreCase);

            var installResult = await ExecuteInstallAsync(
                resolvedNode,
                request,
                isRoot,
                progress,
                cancellationToken).ConfigureAwait(false);

            if (!installResult.IsSuccess)
                return MapInstallFailure(installResult, resolvedNode.Package.Product.Id);

            if (installResult.RebootRequired)
            {
                anyRebootRequired = true;
                rebootReason = installResult.Reason;
            }

            if (isRoot)
                rootSuccessReason = installResult.Reason;
        }

        if (anyRebootRequired)
        {
            var finalRebootReason = rebootReason
                ?? rootSuccessReason
                ?? $"Instalação de '{rootNode.Package.Product.Id}' concluída com reinicialização necessária.";
            return CatalogApplyResult.RebootRequired(
                finalRebootReason,
                OperationResult.RebootRequired(finalRebootReason));
        }

        var finalReason = rootSuccessReason ?? $"Instalação de '{rootNode.Package.Product.Id}' concluída pelo catálogo v3.";
        return CatalogApplyResult.Installed(finalReason, OperationResult.Ok(finalReason));
    }

    private async Task<NodeResolutionResult> ResolveNodeAsync(
        string packageId,
        string? requestedVersion,
        InstallerSelectionRequest selectionRequest,
        CancellationToken cancellationToken)
    {
        var readResult = await _catalogClient.GetPackageWithVersionAsync(
            packageId,
            requestedVersion,
            cancellationToken).ConfigureAwait(false);

        if (!readResult.IsSuccess || readResult.Value is null)
            return new NodeResolutionResult(null, MapCatalogReadFailure(readResult, packageId));

        var packageVersion = readResult.Value;
        var candidates = ToCandidates(packageVersion.Version.Installers);
        var selection = CatalogInstallerSelector.Select(candidates, selectionRequest);

        if (!selection.IsSuccess || selection.Selected is null)
            return new NodeResolutionResult(null, MapSelectionFailure(selection));

        if (TryGetDelegatedInstallerReason(selection.Selected, out var delegatedReason))
        {
            return new NodeResolutionResult(
                null,
                CatalogApplyResult.Fallback(
                    delegatedReason,
                    OperationResult.Fail(OperationErrorCode.NotSupported, delegatedReason)));
        }

        return new NodeResolutionResult(new ResolvedNode(packageVersion, selection.Selected), null);
    }

    private Task<CatalogInstallResult> ExecuteInstallAsync(
        ResolvedNode node,
        CatalogApplyRequest request,
        bool isRoot,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var installRequest = new CatalogInstallRequest(
            node.Package.Product.Id,
            node.Package.Version.Version,
            node.SelectedInstaller)
        {
            RequestedScope = request.Scope,
            Phase = request.Phase,
            AllowElevation = request.AllowElevation,
            ProfileCustomArgs = isRoot ? request.CustomArguments : null,
            DownloadDirectory = request.DownloadDirectory,
            ProcessTimeout = request.ProcessTimeout,
            AllowLoopbackHttp = request.AllowLoopbackHttp
        };

        return _packageInstaller.InstallAsync(installRequest, progress, cancellationToken);
    }

    private string ResolveSystemArchitecture(CatalogApplyRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.SystemArchitecture))
            return request.SystemArchitecture;

        if (_environment is not null)
        {
            var arch = _environment.GetCurrent(request.Phase).Architecture;
            if (!string.IsNullOrWhiteSpace(arch))
                return arch;
        }

        return InstallerSelectionRequest.FromRuntimeArchitecture(RuntimeInformation.OSArchitecture);
    }

    private IReadOnlyList<string>? ResolvePreferredLocales(CatalogApplyRequest request)
    {
        if (request.PreferredLocales is not null)
            return request.PreferredLocales;

        if (_preferredLocalesProvider is not null)
            return _preferredLocalesProvider();

        var locales = new List<string>(2);
        AddLocaleIfPresent(locales, CultureInfo.CurrentUICulture.Name);
        AddLocaleIfPresent(locales, CultureInfo.InstalledUICulture.Name);
        return locales.Count > 0 ? locales : null;
    }

    private static void AddLocaleIfPresent(List<string> locales, string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
            return;

        if (!locales.Contains(locale, StringComparer.OrdinalIgnoreCase))
            locales.Add(locale);
    }

    private static CatalogInstallerCandidate[] ToCandidates(IReadOnlyList<CatalogInstaller> installers)
    {
        var candidates = new CatalogInstallerCandidate[installers.Count];
        for (var i = 0; i < installers.Count; i++)
        {
            var installer = installers[i];
            candidates[i] = new CatalogInstallerCandidate
            {
                Index = i,
                Architecture = installer.Architecture,
                Scope = installer.Scope,
                Locale = installer.Locale,
                Type = installer.Type,
                NestedType = installer.NestedType,
                NestedFiles = installer.NestedFiles
                    .Select(f => new CatalogNestedFileCandidate(f.RelativeFilePath, f.PortableCommandAlias))
                    .ToArray(),
                Installable = installer.Install.Installable,
                UninstallableReason = installer.Install.Reason,
                Elevation = installer.Elevation,
                Url = installer.Url,
                Sha256 = installer.Sha256,
                SilentArgs = installer.Install.SilentArgs,
                CustomArgs = installer.Install.CustomArgs,
                InstallSource = installer.Install.Source,
                SuccessCodes = installer.SuccessCodes,
                RebootCodes = installer.RebootCodes,
                Dependencies = installer.Dependencies
                    .Select(d => new CatalogDependencyCandidate(d.Id, d.MinVersion))
                    .ToArray(),
                WindowsFeatures = installer.WindowsFeatures,
                MinimumOS = installer.MinimumOS,
                ProductCode = installer.ProductCode,
                UpgradeCode = installer.UpgradeCode,
                DisplayName = installer.DisplayName,
                DisplayVersion = installer.DisplayVersion,
                UpgradeBehavior = installer.UpgradeBehavior
            };
        }

        return candidates;
    }

    private static bool TryGetDelegatedInstallerReason(CatalogInstallerCandidate installer, out string reason)
    {
        var rawType = NormalizeToken(installer.Type);
        var nestedType = NormalizeToken(installer.NestedType);

        if (rawType == "zip" && nestedType.Length == 0)
        {
            reason = "Arquivo ZIP sem nestedType definido; delegando ao WinGet.";
            return true;
        }

        var effectiveType = rawType == "zip" ? nestedType : rawType;
        if (effectiveType is "portable" or "msix" or "appx" or "msixbundle" or "appxbundle" or "font" or "pwa")
        {
            reason = $"Tipo de instalador '{effectiveType}' delegado à reserva do WinGet.";
            return true;
        }

        if (effectiveType is not ("exe" or "inno" or "nullsoft" or "burn" or "msi" or "wix"))
        {
            reason = $"Tipo de instalador '{effectiveType}' não suportado diretamente; delegando ao WinGet.";
            return true;
        }

        if (rawType == "zip" && (installer.NestedFiles.Count == 0 || string.IsNullOrWhiteSpace(installer.NestedFiles[0].RelativeFilePath)))
        {
            reason = "Instalador ZIP sem nestedFiles declarado; delegando ao WinGet.";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    private static CatalogApplyResult MapCatalogReadFailure<T>(CatalogReadResult<T> result, string packageId)
    {
        var reason = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? $"Falha ao consultar '{packageId}' no catálogo v3 ({result.FailureReason})."
            : result.ErrorMessage;

        var errorCode = result.FailureReason switch
        {
            CatalogFailureReason.PackageNotFound => OperationErrorCode.PackageNotFound,
            CatalogFailureReason.Offline or CatalogFailureReason.NetworkError => OperationErrorCode.NetworkUnavailable,
            CatalogFailureReason.HashMismatch or CatalogFailureReason.SizeMismatch => OperationErrorCode.HashMismatch,
            _ => OperationErrorCode.CatalogError
        };

        return CatalogApplyResult.Fallback(reason, OperationResult.Fail(errorCode, reason));
    }

    private static CatalogApplyResult MapSelectionFailure(InstallerSelectionResult selection)
    {
        // Nenhum instalador começou: o WinGet pode pedir o UAC ou resolver o contexto.
        var errorCode = selection.Failure == InstallerSelectionFailure.ElevationRequired
            ? OperationErrorCode.ElevationRequired
            : OperationErrorCode.NotSupported;

        return CatalogApplyResult.Fallback(
            selection.Reason,
            OperationResult.Fail(errorCode, selection.Reason));
    }

    private static CatalogApplyResult MapInstallFailure(CatalogInstallResult result, string packageId)
    {
        var reason = string.IsNullOrWhiteSpace(result.Reason)
            ? $"Falha ao instalar '{packageId}' pelo catálogo v3."
            : result.Reason;

        if (result.Status == CatalogInstallStatus.Cancelled)
            return CatalogApplyResult.FailNoFallback(reason, OperationResult.CancelledResult(reason));

        if (!result.StartedInstaller && result.FallbackAllowed)
            return CatalogApplyResult.Fallback(reason, result.ToOperationResult());

        return CatalogApplyResult.FailNoFallback(reason, result.ToOperationResult());
    }

    private static string NormalizeToken(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private sealed record ResolvedNode(CatalogPackageVersion Package, CatalogInstallerCandidate SelectedInstaller)
    {
        public CatalogDependencyNode ToDependencyNode() =>
            new(Package.Product.Id, MinVersion: null, Dependencies: SelectedInstaller.Dependencies);
    }

    private sealed record NodeResolutionResult(ResolvedNode? Node, CatalogApplyResult? Failure);
}
