using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Abstração de leitura e ajuste do relógio UTC do sistema para permitir testes sem alterar o relógio real.</summary>
public interface IWinPeSystemClock
{
    DateTimeOffset UtcNow { get; }
    OperationResult SetUtcNow(DateTimeOffset utcNow);
}

/// <summary>Cliente SNTP (UDP 123) abstrato para permitir testes sem rede.</summary>
public interface ISntpClient
{
    Task<OperationResult<DateTimeOffset>> QueryUtcAsync(
        string server,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

/// <summary>Resultado da sincronização do relógio antes das validações TLS.</summary>
public sealed record WinPeClockSyncResult(
    bool Adjusted,
    string? Source,
    TimeSpan Drift,
    DateTimeOffset UtcBefore,
    DateTimeOffset UtcAfter,
    string? Warning = null);

/// <summary>Resultado da verificação pré-formatação de rede (DHCP, DNS, relógio e HTTPS).</summary>
public sealed record WinPeNetworkCheckResult(
    IReadOnlyList<string> VerifiedEndpoints,
    TimeSpan Elapsed,
    WinPeClockSyncResult? ClockSync = null,
    IReadOnlyList<string>? Warnings = null);

/// <summary>Formato de arquivo de imagem local do Windows.</summary>
public enum WinPeLocalImageFormat
{
    Wim,
    Esd,
    Swm,
}

/// <summary>Imagem local localizada e validada em um volume não alvo.</summary>
/// <param name="ImagePath">Caminho absoluto do arquivo principal (<c>.wim</c>, <c>.esd</c> ou primeira parte <c>.swm</c>).</param>
/// <param name="FileName">Nome do arquivo principal.</param>
/// <param name="Format">Formato identificado pela extensão.</param>
/// <param name="SizeBytes">Tamanho total em bytes (soma de todas as partes no caso de <c>.swm</c>).</param>
/// <param name="Sha256">SHA-256 validado quando <c>expectedSha256</c> foi configurado; caso contrário <c>null</c>.</param>
/// <param name="SplitPartPaths">Lista ordenada de todas as partes quando <paramref name="Format"/> é <see cref="WinPeLocalImageFormat.Swm"/>.</param>
public sealed record WinPeLocalImageMatch(
    string ImagePath,
    string FileName,
    WinPeLocalImageFormat Format,
    long SizeBytes,
    string? Sha256,
    IReadOnlyList<string> SplitPartPaths);
