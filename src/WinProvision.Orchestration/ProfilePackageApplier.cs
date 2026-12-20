using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;

namespace WinProvision.Orchestration;

/// <summary>
/// Host-side adapter that gives the Provisioning domain an <see cref="IProfilePackageApplier"/> backed by
/// <see cref="MultiProviderOrchestrator"/>. It maps the profile's provider names to canonical provider ids and
/// delegates to the serialized mutation queue, so profile installs share the same lock as interactive commands.
/// </summary>
/// <remarks>
/// Logo após o OOBE o <c>winget.exe</c> pode ainda não estar registrado: antes do primeiro pacote WinGet,
/// <c>ensureWinGet</c> faz o bootstrap, com poucas tentativas. O desfecho vale para os demais pacotes da execução.
/// </remarks>
public sealed class ProfilePackageApplier(
    MultiProviderOrchestrator packages,
    Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult>>? ensureWinGet = null,
    TimeSpan? retryDelay = null) : IProfilePackageApplier
{
    public const int WinGetAttempts = 3;

    private readonly TimeSpan _retryDelay = retryDelay ?? TimeSpan.FromSeconds(15);
    private OperationResult? _winGetReady;
    private readonly MultiProviderOrchestrator _packages = packages ?? throw new ArgumentNullException(nameof(packages));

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

        if (providerId == ProviderIds.WinGet && ensureWinGet is not null)
        {
            var ready = await EnsureWinGetAsync(progress, cancellationToken).ConfigureAwait(false);
            if (!ready.IsSuccess)
                return ready;
        }

        var request = new InstallRequest(
            new PackageIdentity(providerId, item.PackageId),
            item.Version,
            item.Scope,
            Silent: true,
            CustomArguments: item.CustomArguments);

        return await _packages.InstallAsync(request, progress, cancellationToken).ConfigureAwait(false);
    }

    private async Task<OperationResult> EnsureWinGetAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (_winGetReady is { } known)
            return known;

        for (var attempt = 1; ; attempt++)
        {
            var result = await ensureWinGet!(progress, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
                return _winGetReady = result;

            if (attempt == WinGetAttempts)
                return _winGetReady = OperationResult.Fail(OperationErrorCode.ProviderUnavailable,
                    $"WinGet continua indisponível após {WinGetAttempts} tentativas de bootstrap (verifique a rede): {result.Message}",
                    result.NativeExitCode);

            progress?.Report(new OperationProgress("winget.bootstrap",
                Message: $"WinGet ainda indisponível (tentativa {attempt} de {WinGetAttempts}): {result.Message}"));
            await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
        }
    }
}
