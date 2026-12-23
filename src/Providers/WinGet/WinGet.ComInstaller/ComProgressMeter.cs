using Microsoft.Management.Deployment;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.WinGet.ComInstaller;

/// <summary>
/// Converte o progresso da API COM em <see cref="OperationProgress"/>: percentual, bytes e velocidade.
/// Devolve nulo quando nada visível mudou, para o WinGet não inundar o painel nem o worker elevado.
/// </summary>
public sealed class ComProgressMeter(string packageId, TimeProvider clock)
{
    private const string Stage = "winget.com";

    private long _startTime;
    private long _startBytes = -1;
    private string? _lastKey;

    public OperationProgress? Read(InstallProgress value) => value.State switch
    {
        PackageInstallProgressState.Queued => Phase("queued", $"Na fila do WinGet: {packageId}"),
        PackageInstallProgressState.Downloading => Download(value),
        PackageInstallProgressState.Installing => Running("Instalando", value.InstallationProgress),
        _ => Phase("finishing", $"Finalizando {packageId}...")
    };

    public OperationProgress? Read(UninstallProgress value) => value.State switch
    {
        PackageUninstallProgressState.Queued => Phase("queued", $"Na fila do WinGet: {packageId}"),
        PackageUninstallProgressState.Uninstalling => Running("Desinstalando", value.UninstallationProgress),
        _ => Phase("finishing", $"Finalizando {packageId}...")
    };

    private OperationProgress? Download(InstallProgress value)
    {
        var done = (long)value.BytesDownloaded;
        var total = (long)value.BytesRequired;
        // Sem tamanho total, o WinGet ainda não sabe o percentual.
        double? percentage = total > 0 ? Math.Clamp(value.DownloadProgress * 100, 0, 100)
            : value.DownloadProgress is > 0 and <= 1 ? value.DownloadProgress * 100
            : null;

        if (_startBytes < 0 || done < _startBytes)
            (_startBytes, _startTime) = (done, clock.GetTimestamp());

        if (!Changed($"download:{Whole(percentage)}:{(percentage is null ? done / 1048576 : 0)}"))
            return null;

        var message = $"Baixando {packageId}...";
        if (percentage is { } percent)
            message += $" {Whole(percent)}%";
        if (total > 0)
            message += $" · {Megabytes(done)} de {Megabytes(total)}";
        else if (done > 0)
            message += $" · {Megabytes(done)}";

        var seconds = clock.GetElapsedTime(_startTime).TotalSeconds;
        if (seconds >= 0.5 && done > _startBytes)
            message += $" · {(done - _startBytes) / seconds / 1048576:0.0} MB/s";

        return new OperationProgress(Stage, percentage, message, done, total > 0 ? total : null);
    }

    // Muitos instaladores só informam 0 e 1: nesses extremos a barra fica indeterminada.
    private OperationProgress? Running(string verb, double fraction)
    {
        double? percentage = fraction is > 0 and < 1 ? fraction * 100 : null;
        if (!Changed($"{verb}:{Whole(percentage)}"))
            return null;

        var suffix = percentage is { } percent ? $" {Whole(percent)}%" : "";
        return new OperationProgress(Stage, percentage, $"{verb} {packageId}...{suffix}");
    }

    private OperationProgress? Phase(string key, string message) =>
        Changed(key) ? new OperationProgress(Stage, Message: message) : null;

    private bool Changed(string key)
    {
        if (key == _lastKey)
            return false;

        _lastKey = key;
        return true;
    }

    // Para baixo, para não anunciar 100% antes de terminar.
    private static int Whole(double? percentage) => percentage is { } value ? (int)Math.Floor(value) : -1;

    private static string Megabytes(long bytes) => $"{bytes / 1048576d:0.0} MB";
}
