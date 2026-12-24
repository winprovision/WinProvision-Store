namespace WinProvision.Providers.WinGet.Installer;

/// <summary>
/// Política conservadora de novas tentativas para falhas transitórias de download do WinGet
/// antes do início efetivo do instalador.
/// </summary>
public static class WinGetDownloadRetryPolicy
{
    /// <summary>Código de saída do WinGet para falha de download (<c>0x8A150008</c>).</summary>
    public const int DownloadFailedCode = unchecked((int)0x8A150008);

    /// <summary>Número máximo padrão de novas tentativas após uma falha de download.</summary>
    public const int DefaultMaxRetries = 4;

    /// <summary>Atraso máximo entre novas tentativas de download.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

    private static readonly string[] InstallerStartedMarkers =
    [
        "Starting package install",
        "Iniciando instalação",
        "Successfully verified installer hash",
        "Hash do instalador verificado"
    ];

    /// <summary>
    /// Indica se uma nova tentativa é permitida após falha transitória de download.
    /// </summary>
    public static bool CanRetry(
        WinGetInstallAction action,
        int exitCode,
        int retryCount,
        int maxRetries,
        bool installerStarted,
        bool cancellationRequested) =>
        action is WinGetInstallAction.Install or WinGetInstallAction.Upgrade
        && exitCode == DownloadFailedCode
        && retryCount < maxRetries
        && !installerStarted
        && !cancellationRequested;

    /// <summary>
    /// Calcula o atraso exponencial para a tentativa informada (1s, 2s, 4s, 8s..., limitado a 30s).
    /// </summary>
    public static TimeSpan GetDelay(int retryNumber)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retryNumber, 1);
        return TimeSpan.FromSeconds(Math.Min(1 << Math.Min(retryNumber - 1, 10), (int)MaxDelay.TotalSeconds));
    }

    /// <summary>
    /// Verifica se uma linha de saída do WinGet indica que o download terminou e o instalador iniciou.
    /// </summary>
    public static bool IndicatesInstallerStarted(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return false;

        foreach (var marker in InstallerStartedMarkers)
        {
            if (line.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
