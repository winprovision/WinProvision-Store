using System.Runtime.InteropServices;
using WinProvision.Contracts.Bootstrap;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Engine.Base.PowerShell;
using WinProvision.Providers.PowerShell7.Interop;

namespace WinProvision.Providers.PowerShell7.Bootstrap;

/// <summary>Pinned official MSI; the SHA-256 is the asset digest GitHub publishes for the release.</summary>
public sealed record PowerShell7Package(string Version, Uri Source, string ExpectedSha256)
{
    private const string OfficialVersion = "7.6.11";

    /// <summary>LTS release. To update, change version and both hashes together. Null on unsupported architectures.</summary>
    public static PowerShell7Package? Official => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => Msi("x64", "630c66f5d33cc658b30a3d1df597da9a02324a8704f4a912d20a99a09ab9db87"),
        Architecture.Arm64 => Msi("arm64", "acb5b9c62d4ee060a62421e6fb1e862707a34ae1e850f989691f0fc3477aa72b"),
        _ => null,
    };

    private static PowerShell7Package Msi(string architecture, string sha256) => new(
        OfficialVersion,
        new Uri($"https://github.com/PowerShell/PowerShell/releases/download/v{OfficialVersion}/PowerShell-{OfficialVersion}-win-{architecture}.msi"),
        sha256);
}

/// <summary>
/// Probes for <c>pwsh.exe</c> and, when missing, installs the pinned MSI silently. A standard user gets a UAC prompt and an
/// elevated CLI worker runs the whole bootstrap, so the MSI is downloaded and verified already elevated.
/// </summary>
public sealed class PowerShell7Bootstrap : IEngineBootstrap
{
    private const int RebootRequiredExitCode = 3010;

    private readonly PowerShell7Host _host;
    private readonly IExecutionEnvironment _environment;
    private readonly IDownloadService _downloads;
    private readonly PowerShell7Package? _package;
    private readonly IElevationService? _elevation;
    private readonly Func<string?>? _worker;
    private readonly Func<string?> _locate;

    public PowerShell7Bootstrap(PowerShell7Host host, IExecutionEnvironment environment, IDownloadService downloads,
        PowerShell7Package? package, IElevationService? elevation = null, Func<string?>? worker = null,
        Func<string?>? locate = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _downloads = downloads ?? throw new ArgumentNullException(nameof(downloads));
        _package = package;
        _elevation = elevation;
        _worker = worker;
        _locate = locate ?? host.ResolveExecutable;
    }

    public string EngineId => PowerShell7Identity.ProviderId;

    public Task<OperationResult<bool>> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var present = _locate() is not null;
        return Task.FromResult(OperationResults.Ok(present, present ? "Available" : "Missing"));
    }

    public async Task<OperationResult> ProvisionAsync(IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (_locate() is not null)
            return OperationResult.Ok("PowerShell 7 pronto.");
        if (_environment.GetCurrent().Privilege == PrivilegeLevel.StandardUser)
            return await ProvisionElevatedAsync(progress, cancellationToken).ConfigureAwait(false);
        if (_package is null)
            return OperationResult.Fail(OperationErrorCode.NotSupported, "Não há instalador fixado do PowerShell 7 para esta arquitetura.");

        var folder = Path.Combine(Path.GetTempPath(), "WinProvision");
        Directory.CreateDirectory(folder);
        var msi = Path.Combine(folder, $"PowerShell-{_package.Version}.msi");

        var download = await _downloads.DownloadAsync(
            new DownloadRequest(_package.Source, msi, _package.ExpectedSha256), progress, cancellationToken).ConfigureAwait(false);
        if (!download.IsSuccess)
            return download;

        progress?.Report(new OperationProgress("pwsh.bootstrap", Message: "Instalando o PowerShell 7..."));
        var run = await _host.RunProcessAsync(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
            ["/i", msi, "/qn", "/norestart"], null, PowerShellHost.InstallTimeout, cancellationToken).ConfigureAwait(false);
        if (run.Value is null)
            return OperationResult.Fail(run.ErrorCode, run.Message ?? "Falha ao executar o instalador do PowerShell 7.");

        if (_locate() is not null)
            return run.Value.ExitCode == RebootRequiredExitCode
                ? OperationResult.RebootRequired($"PowerShell {_package.Version} instalado. Reinicialização necessária.")
                : OperationResult.Ok($"PowerShell {_package.Version} instalado.");

        return OperationResult.Fail(OperationErrorCode.ProviderUnavailable,
            $"O PowerShell 7 continua indisponível após a instalação (msiexec {run.Value.ExitCode}).", run.Value.ExitCode);
    }

    private async Task<OperationResult> ProvisionElevatedAsync(IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        const string Required = "Instalar o PowerShell 7 exige privilégios de administrador ou SYSTEM.";
        if (_elevation is null || _worker?.Invoke() is not { } worker)
            return OperationResult.ElevationRequired(Required);

        var prepared = await _elevation.PrepareAsync(worker, ["bootstrap", PowerShell7Identity.ProviderId], cancellationToken).ConfigureAwait(false);
        if (prepared.Value is null)
            return OperationResult.ElevationRequired(prepared.Message ?? Required);

        var run = await _host.RunProcessAsync(prepared.Value.FileName, prepared.Value.Arguments,
            line => progress?.Report(new OperationProgress("pwsh.bootstrap", Message: line)),
            PowerShellHost.InstallTimeout, cancellationToken).ConfigureAwait(false);
        if (run.Value is null)
            return OperationResult.Fail(run.ErrorCode, run.Message ?? "Falha ao executar a instalação elevada do PowerShell 7.");
        // UAC recusado: não é falha passageira, e tentar de novo abriria outro pedido.
        if (ElevatorCommandLine.IsRefusal(prepared.Value.FileName, run.Value.ExitCode))
            return OperationResult.ElevationRequired(Required);

        if (_locate() is null)
            return OperationResult.Fail(OperationErrorCode.ProviderUnavailable,
                $"O PowerShell 7 continua indisponível após a instalação elevada (código {run.Value.ExitCode}).", run.Value.ExitCode);

        return run.Value.ExitCode == RebootRequiredExitCode
            ? OperationResult.RebootRequired("PowerShell 7 instalado. Reinicialização necessária.")
            : OperationResult.Ok("PowerShell 7 instalado.");
    }
}
