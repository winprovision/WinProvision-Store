// Instalação pela API COM, no modelo do WinGetService do WinProvision legado (MIT).
using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;
using WinProvision.Providers.WinGet.Interop;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Providers.WinGet.Interop.Com;
using InstallState = Microsoft.Management.Deployment.PackageInstallProgressState;
using UninstallState = Microsoft.Management.Deployment.PackageUninstallProgressState;

namespace WinProvision.Providers.WinGet.ComInstaller;

/// <summary>Executa uma operação COM no processo atual.</summary>
public interface IWinGetComEngine
{
    Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken);
}

public sealed class WinGetComEngine : IWinGetComEngine
{
    private const string Stage = "winget.com";
    private const string SourceName = "winget";

    private readonly IWinGetComFactory _factory;

    public WinGetComEngine(IWinGetComFactory factory) =>
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public Task<ComOperationOutcome> ExecuteAsync(ComOperationRequest request, IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken) =>
        Task.Run(() => RunAsync(request, progress, cancellationToken), CancellationToken.None);

    private async Task<ComOperationOutcome> RunAsync(ComOperationRequest request, IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var dispatched = false;
        var started = false;
        try
        {
            if (!request.IsValid())
                return Failed(OperationErrorCode.InvalidArgument, "Pedido COM inválido.", false);

            cancellationToken.ThrowIfCancellationRequested();
            var (manager, catalog) = await WinGetComSession.ConnectAsync(_factory, SourceName,
                request.Action == ComAction.Install
                    ? CompositeSearchBehavior.RemotePackagesFromAllCatalogs
                    : CompositeSearchBehavior.LocalCatalogs,
                cancellationToken).ConfigureAwait(false);

            var package = await FindAsync(catalog, request.PackageId, cancellationToken).ConfigureAwait(false);
            if (package is null)
                return Failed(OperationErrorCode.PackageNotFound, $"A API COM não encontrou '{request.PackageId}'.", false);

            if (request.Action == ComAction.Uninstall)
            {
                var uninstall = _factory.CreateUninstallOptions();
                uninstall.PackageUninstallMode = request.Silent ? PackageUninstallMode.Silent : PackageUninstallMode.Interactive;
                uninstall.Force = request.Force;

                dispatched = true;
                var removal = manager.UninstallPackageAsync(package, uninstall);
                var removed = await removal.AsTask(cancellationToken, new Relay<UninstallProgress>(value =>
                {
                    started |= value.State >= UninstallState.Uninstalling;
                    progress?.Report(new OperationProgress(Stage, Message: $"Desinstalando {request.PackageId}..."));
                })).ConfigureAwait(false);

                if (removed.Status == UninstallResultStatus.Ok)
                    return Succeeded(removed.RebootRequired, $"Desinstalado: {request.PackageId}.");

                started |= removed.Status == UninstallResultStatus.UninstallError;
                if (Known((int)removed.UninstallerErrorCode, removed.ExtendedErrorCode, request.PackageId, started) is { } knownRemoval)
                    return knownRemoval;
                return Failed(
                    removed.Status == UninstallResultStatus.BlockedByPolicy ? OperationErrorCode.ProviderUnavailable : OperationErrorCode.ProcessNonZeroExit,
                    $"A desinstalação COM de '{request.PackageId}' falhou ({removed.Status}, 0x{removed.ExtendedErrorCode?.HResult ?? 0:X8}).",
                    // Bloqueio por política é final: a CLI não pode contornar.
                    started || removed.Status == UninstallResultStatus.BlockedByPolicy,
                    (int)removed.UninstallerErrorCode);
            }

            var options = _factory.CreateInstallOptions();
            options.PackageInstallMode = request.Silent ? PackageInstallMode.Silent : PackageInstallMode.Interactive;
            options.AcceptPackageAgreements = true;
            options.Force = request.Force;
            if (request.Scope == PackageScope.User)
                options.PackageInstallScope = PackageInstallScope.User;
            else if (request.Scope == PackageScope.Machine)
                options.PackageInstallScope = PackageInstallScope.SystemOrUnknown;
            if (request.InstallLocation is { } location)
                options.PreferredInstallLocation = location;
            if (request.Version is { Length: > 0 } wanted)
            {
                var version = WinGetComSession.Copy(package.AvailableVersions)
                    .FirstOrDefault(candidate => candidate.Version.Equals(wanted, StringComparison.OrdinalIgnoreCase));
                if (version is null)
                    return Failed(OperationErrorCode.PackageNotFound, $"Versão '{wanted}' de '{request.PackageId}' não encontrada.", false);
                options.PackageVersionId = version;
            }

            cancellationToken.ThrowIfCancellationRequested();
            dispatched = true;
            var operation = request.Action == ComAction.Upgrade
                ? manager.UpgradePackageAsync(package, options)
                : manager.InstallPackageAsync(package, options);
            var result = await operation.AsTask(cancellationToken, new Relay<InstallProgress>(value =>
            {
                started |= value.State >= InstallState.Installing;
                progress?.Report(Describe(request.PackageId, value));
            })).ConfigureAwait(false);

            if (result.Status == InstallResultStatus.Ok)
                return Succeeded(result.RebootRequired, $"Concluído: {request.PackageId}.");

            started |= result.Status == InstallResultStatus.InstallError;
            if (Known((int)result.InstallerErrorCode, result.ExtendedErrorCode, request.PackageId, started) is { } knownResult)
                return knownResult;
            var final = result.Status is InstallResultStatus.BlockedByPolicy or InstallResultStatus.PackageAgreementsNotAccepted;
            return Failed(
                result.Status switch
                {
                    InstallResultStatus.DownloadError => OperationErrorCode.NetworkUnavailable,
                    InstallResultStatus.CatalogError or InstallResultStatus.ManifestError => OperationErrorCode.CatalogError,
                    InstallResultStatus.BlockedByPolicy => OperationErrorCode.ProviderUnavailable,
                    _ => OperationErrorCode.ProcessNonZeroExit
                },
                $"A API COM não concluiu '{request.PackageId}' ({result.Status}, 0x{result.ExtendedErrorCode?.HResult ?? 0:X8}).",
                started || final,
                (int)result.InstallerErrorCode);
        }
        catch (OperationCanceledException)
        {
            return new ComOperationOutcome(
                OperationResult.CancelledResult($"Operação cancelada para '{request.PackageId}'."), started);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or InvalidCastException
            or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Depois de entregue ao WinGet, uma falha sem resposta deixa o estado desconhecido: conta como iniciado.
            return Failed(OperationErrorCode.ProviderUnavailable, $"A API COM do WinGet falhou: {ex.Message}", dispatched);
        }
    }

    private async Task<CatalogPackage?> FindAsync(PackageCatalog catalog, string packageId, CancellationToken cancellationToken)
    {
        var filter = _factory.CreatePackageMatchFilter();
        filter.Field = PackageMatchField.Id;
        filter.Option = PackageFieldMatchOption.EqualsCaseInsensitive;
        filter.Value = packageId;
        var options = _factory.CreateFindPackagesOptions();
        options.Selectors.Add(filter);

        var found = await catalog.FindPackagesAsync(options).AsTask(cancellationToken).ConfigureAwait(false);
        return found.Status == FindPackagesResultStatus.Ok && found.Matches.Count == 1 ? found.Matches[0].CatalogPackage : null;
    }

    private static OperationProgress Describe(string packageId, InstallProgress value) => value.State switch
    {
        InstallState.Downloading => new OperationProgress(Stage, value.DownloadProgress * 100,
            $"Baixando {packageId}...", (long)value.BytesDownloaded, (long)value.BytesRequired),
        InstallState.Installing => new OperationProgress(Stage, Message: $"Instalando {packageId}..."),
        InstallState.Queued => new OperationProgress(Stage, Message: $"Na fila do WinGet: {packageId}"),
        _ => new OperationProgress(Stage, Message: $"Finalizando {packageId}...")
    };

    private static ComOperationOutcome? Known(int installerCode, Exception? extended, string packageId, bool started)
    {
        if ((WinGetOutcomes.TryMap(installerCode, packageId)
                ?? WinGetOutcomes.TryMap(extended?.HResult ?? 0, packageId)) is not { } mapped)
            return null;

        // Instalador ocupado ou que recusou administrador não mudou nada: a CLI pode esperar ou repetir.
        var untouched = mapped.ErrorCode == OperationErrorCode.InstallerLocked
            || mapped.NativeExitCode == WinGetOutcomes.ElevationProhibited;
        return new ComOperationOutcome(mapped, started && !untouched);
    }

    private static ComOperationOutcome Succeeded(bool reboot, string message) =>
        new(reboot ? OperationResult.RebootRequired(message) : OperationResult.Ok(message), true);

    private static ComOperationOutcome Failed(OperationErrorCode code, string message, bool started, int? native = null) =>
        new(OperationResult.Fail(code, message, native), started);

    /// <summary>Entrega o progresso na própria thread do WinGet, sem enfileirar.</summary>
    private sealed class Relay<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
