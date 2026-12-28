using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe;

/// <summary>
/// Instala ou repara o Windows ADK e o complemento WinPE em versões consonantes usando o
/// <see cref="IWinPePackageInstaller"/> ligado em <c>WinProvision.Composition</c>.
/// </summary>
public sealed class WinPePrerequisiteInstaller : IWinPePrerequisiteInstaller
{
    private readonly IWinPePackageInstaller _packages;

    public WinPePrerequisiteInstaller(IWinPePackageInstaller packages)
    {
        _packages = packages ?? throw new ArgumentNullException(nameof(packages));
    }

    public async Task<OperationResult> InstallOrRepairAsync(
        WinPeEnvironmentStatus status,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(status);

        if (status.IsReady)
            return OperationResult.Ok("Ambiente ADK e complemento WinPE já estão prontos.");

        if (status.Health == WinPeEnvironmentHealth.VersionMismatch)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                status.Message ?? "Versões divergentes entre o Windows ADK e o complemento WinPE.");
        }

        if (status.Health == WinPeEnvironmentHealth.UnsupportedLine)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                status.Message ?? $"Linha do Windows ADK instalada não é suportada; exigida linha compatível com {status.RequiredVersion}.");
        }

        var requiredVersion = status.RequiredVersion;
        if (string.IsNullOrWhiteSpace(requiredVersion))
            requiredVersion = WinPeRequiredVersions.AdkAndWinPeVersion;

        var needsAdk = NeedsInstallOrUpgrade(status.DeploymentTools, requiredVersion)
                       || NeedsInstallOrUpgrade(status.Oscdimg, requiredVersion);

        if (needsAdk)
        {
            progress?.Report(new OperationProgress("winpe.adk", 0, $"Instalando Windows ADK {requiredVersion}..."));
            var adkResult = await _packages.InstallPackageAsync(
                WinPeRequiredVersions.AdkWinGetPackageId,
                requiredVersion,
                WinPeRequiredVersions.AdkDeploymentToolsOverride,
                progress,
                cancellationToken).ConfigureAwait(false);
            if (!adkResult.IsSuccess)
                return adkResult;
        }

        if (NeedsInstallOrUpgrade(status.WinPeAddon, requiredVersion))
        {
            progress?.Report(new OperationProgress("winpe.addon", needsAdk ? 50 : 0, $"Instalando complemento WinPE {requiredVersion}..."));
            // Sem /features: o OptionId do complemento ainda não foi confirmado oficialmente, então usa o modo silencioso padrão.
            var addonResult = await _packages.InstallPackageAsync(
                WinPeRequiredVersions.WinPeAddonWinGetPackageId,
                requiredVersion,
                overrideArguments: null,
                progress,
                cancellationToken).ConfigureAwait(false);
            if (!addonResult.IsSuccess)
                return addonResult;
        }

        progress?.Report(new OperationProgress("winpe.done", 100, "Pré-requisitos do WinPE instalados."));
        return OperationResult.Ok($"Windows ADK e complemento WinPE {requiredVersion} instalados.");
    }

    private static bool NeedsInstallOrUpgrade(WinPeComponentStatus component, string requiredVersion)
    {
        if (!component.IsInstalled)
            return true;

        var current = WinPeEnvironmentDetector.NormalizeVersion(component.Version);
        return !WinPeEnvironmentDetector.IsSatisfiedByVersion(current, requiredVersion);
    }
}
