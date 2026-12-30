using WinProvision.Contracts.Operations;
using WinProvision.Core.Storage;
using WinProvision.Providers.Provisioning.Office;

namespace WinProvision.Providers.Provisioning.Orchestrator;

/// <summary>The only public entry point of the Provisioning domain for Office: detection, ODT, install, download and removal.</summary>
public sealed class ProvisioningOrchestrator(
    OfficeInstaller office,
    IRegistryService registry,
    IOdtProvisioner? odt = null,
    OfficeUninstaller? uninstaller = null)
{
    private readonly OfficeInstaller _office = office ?? throw new ArgumentNullException(nameof(office));
    private readonly IRegistryService _registry = registry ?? throw new ArgumentNullException(nameof(registry));

    /// <summary>The Click-to-Run Office on this machine, or <c>null</c>. Read-only.</summary>
    public OfficeInstallation? DetectOffice() => new OfficeInventory(_registry).Read();

    /// <summary>Removes Office (<c>winprovision office uninstall</c>).</summary>
    public Task<OperationResult> UninstallOfficeAsync(
        bool aggressive, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
        uninstaller?.UninstallAsync(aggressive, progress, cancellationToken)
        ?? Task.FromResult(OperationResult.Fail(OperationErrorCode.NotSupported, "A remoção do Office não está disponível."));

    /// <summary>The ODT found on this machine, or <c>null</c>. Read-only.</summary>
    public OdtInstallation? LocateOdt() => odt?.Locate();

    /// <summary>Returns the present ODT or installs it (<c>winprovision office odt install</c>).</summary>
    public Task<OperationResult<OdtInstallation>> ProvisionOdtAsync(
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
        odt?.ProvisionAsync(progress, cancellationToken)
        ?? Task.FromResult(OperationResults.Fail<OdtInstallation>(OperationErrorCode.NotSupported, "O provisionamento do ODT não está disponível."));

    /// <summary>Installs Office outside a profile (<c>winprovision office install</c>).</summary>
    public Task<OperationResult> InstallOfficeAsync(
        OfficeDeploymentToolSource? tool,
        OfficeDeploymentPlan plan,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        _office.InstallAsync(tool, plan, progress, cancellationToken);

    /// <summary>Builds the offline cache (<c>winprovision office download</c>).</summary>
    public Task<OperationResult> DownloadOfficeAsync(
        OfficeDeploymentToolSource? tool,
        OfficeDeploymentPlan plan,
        string outputDirectory,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        _office.DownloadAsync(tool, plan, outputDirectory, progress, cancellationToken);

    /// <summary><c>office install --config</c>.</summary>
    public Task<OperationResult> InstallOfficeFromConfigAsync(
        OfficeDeploymentToolSource? tool, string configurationPath,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
        _office.InstallFromConfigAsync(tool, configurationPath, progress, cancellationToken);

    /// <summary><c>office download --config</c>.</summary>
    public Task<OperationResult> DownloadOfficeFromConfigAsync(
        OfficeDeploymentToolSource? tool, string configurationPath, string? outputDirectory,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
        _office.DownloadFromConfigAsync(tool, configurationPath, outputDirectory, progress, cancellationToken);

}
