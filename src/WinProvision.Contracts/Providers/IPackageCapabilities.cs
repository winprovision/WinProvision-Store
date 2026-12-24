using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;

namespace WinProvision.Contracts.Providers;

/// <summary>
/// Optional capability: a provider that manages its package sources (repositories/feeds). Implemented by providers
/// that really expose source commands; the CLI checks for it instead of assuming every provider has them.
/// </summary>
public interface IPackageSourceProvider
{
    Task<OperationResult<IReadOnlyList<PackageSource>>> GetSourcesAsync(CancellationToken cancellationToken = default);

    Task<OperationResult> AddSourceAsync(string name, string url, CancellationToken cancellationToken = default);

    Task<OperationResult> RemoveSourceAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Restores the provider's default sources. Providers without that concept return <see cref="OperationErrorCode.NotSupported"/>.</summary>
    Task<OperationResult> ResetSourcesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Optional capability: a source can be marked as trusted to publish installers without a valid signature.</summary>
public interface IPackageSourceTrustProvider
{
    Task<OperationResult> SetSourceTrustedAsync(string name, bool trusted, CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional capability: downloads the installer together with its manifest (<c>.yaml</c> or <c>.json</c>), whatever the user
/// chose for ordinary downloads, so it can be installed later without a network.
/// </summary>
public interface IPackageOfflineDownloader
{
    Task<OperationResult> DownloadForOfflineAsync(PackageIdentity identity, string directory,
        IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>What an installer file on disk says about itself. <paramref name="Signer"/> is null when Windows does not accept a signature.</summary>
public sealed record PackageFileInfo(string Id, string Name, string Version, string? Publisher, string? Signer, bool Installed, bool PerUser = false);

/// <summary>Optional capability: installs an installer file with its <c>.json</c> manifest beside it, without registering a source.</summary>
public interface IPackageFileInstaller
{
    Task<OperationResult<PackageFileInfo>> InspectFileAsync(string path, CancellationToken cancellationToken = default);

    Task<OperationResult> InstallFileAsync(string path, bool allowUnsigned, IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Optional capability: some packages can only be installed with the installer's own window.</summary>
public interface IPackageInteractiveOnly
{
    Task<bool> RequiresInteractiveAsync(PackageIdentity identity, CancellationToken cancellationToken = default);
}

/// <summary>Optional capability: files found in the sources that could not be listed, each with its reason.</summary>
public interface IPackageSourceProblemProvider
{
    Task<IReadOnlyList<string>> GetSourceProblemsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional capability: detailed metadata for one package, including every version the provider offers.
/// </summary>
public interface IPackageDetailsProvider
{
    Task<OperationResult<PackageDetails>> GetDetailsAsync(PackageIdentity identity, CancellationToken cancellationToken = default);

    /// <summary>Versions available from the provider, in the order the provider reports them (newest first for WinGet).</summary>
    Task<OperationResult<IReadOnlyList<string>>> ListVersionsAsync(PackageIdentity identity, CancellationToken cancellationToken = default);
}

/// <summary>Optional capability: checks one package when the ids of the installed list differ from the catalog ids.</summary>
public interface IPackageInstalledCheckProvider
{
    Task<bool> IsInstalledAsync(PackageIdentity identity, CancellationToken cancellationToken = default);
}

/// <summary>Optional capability: downloads the installer of a package without installing it.</summary>
public interface IPackageInstallerDownloader
{
    Task<OperationResult> DownloadInstallerAsync(PackageIdentity identity, string directory,
        IProgress<OperationProgress>? progress = null, bool skipHashCheck = false, CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional capability: the command a user can type in PowerShell to run an operation by hand. It mirrors what the
/// provider would run, without the elevator. Never executes anything. May read the registry: call off the UI thread.
/// </summary>
public interface IPackageManualCommandProvider
{
    OperationResult<string> BuildInstallCommand(InstallRequest request, bool update);

    OperationResult<string> BuildUninstallCommand(UninstallRequest request);
}

/// <summary>Optional capability: tells for whom an installed package was installed, when the installed list does not say it.</summary>
public interface IPackageInstalledScopeProvider
{
    /// <summary>True only when the package is known to be installed just for the current user. Unknown counts as no.</summary>
    Task<bool> IsInstalledForCurrentUserOnlyAsync(PackageIdentity identity, CancellationToken cancellationToken = default);
}

/// <summary>Optional capability: resolves the folder where an installed package lives.</summary>
public interface IPackageLocationProvider
{
    /// <summary>Existing install folder, or null when it cannot be determined. May read the registry: call off the UI thread.</summary>
    string? FindInstallLocation(PackageIdentity identity, string name, string version);
}
