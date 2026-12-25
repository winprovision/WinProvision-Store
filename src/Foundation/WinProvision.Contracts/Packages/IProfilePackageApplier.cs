using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.Packages;

/// <summary>
/// One package declared by a provisioning profile, already validated by the Provisioning domain.
/// <c>Provider</c> is the profile vocabulary (<c>winget</c>, <c>choco</c>, <c>msstore</c>); the host maps it to a canonical provider.
/// </summary>
public sealed record PackageApplyItem(
    string Provider,
    string PackageId,
    string? Version,
    PackageScope Scope,
    string? CustomArguments = null);

/// <summary>
/// Narrow port the Provisioning domain uses to install packages. It lets <c>Provisioning.Orchestrator</c> schedule and
/// sequence package installs without referencing WinGet, Chocolatey or Microsoft Store: the host composes the adapter.
/// </summary>
public interface IProfilePackageApplier
{
    /// <summary>Starts a new profile run: network and provider outcomes remembered from the previous one are dropped.</summary>
    void BeginRun()
    {
    }

    /// <summary>True only when the package is known to be installed already. Unknown counts as no.</summary>
    Task<bool> IsInstalledAsync(PackageApplyItem item, CancellationToken cancellationToken = default) => Task.FromResult(false);

    Task<OperationResult> InstallAsync(
        PackageApplyItem item,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
