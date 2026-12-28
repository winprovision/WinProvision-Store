using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.WinPe;
using WinProvision.Providers.WinGet.Orchestrator;

namespace WinProvision.Composition;

/// <summary>
/// Liga <see cref="IWinPePackageInstaller"/> ao motor WinGet integrado, mantendo <c>Extensions.WinPe</c>
/// desacoplado de <c>src/Providers/*</c>.
/// </summary>
public sealed class WinPeWinGetPackageInstaller : IWinPePackageInstaller
{
    private readonly WinGetOrchestrator _winGet;

    public WinPeWinGetPackageInstaller(WinGetOrchestrator winGet)
    {
        _winGet = winGet ?? throw new ArgumentNullException(nameof(winGet));
    }

    public Task<OperationResult> InstallPackageAsync(
        string packageId,
        string version,
        string? overrideArguments = null,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return Task.FromResult(OperationResult.Fail(OperationErrorCode.InvalidArgument, "Identificador do pacote é obrigatório."));

        if (string.IsNullOrWhiteSpace(version))
            return Task.FromResult(OperationResult.Fail(OperationErrorCode.InvalidArgument, "Versão do pacote é obrigatória."));

        var request = new InstallRequest(
            new PackageIdentity(WinGetOrchestrator.Id, packageId.Trim(), "winget"),
            Version: version.Trim(),
            Scope: PackageScope.Machine,
            Silent: true,
            Force: true)
        {
            RunElevated = true,
            ExtraArguments = string.IsNullOrWhiteSpace(overrideArguments)
                ? []
                : ["--override", overrideArguments.Trim()],
        };

        return _winGet.InstallAsync(request, progress, cancellationToken);
    }
}
