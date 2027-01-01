using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Versões do Windows com catálogo oficial.</summary>
public enum WindowsRelease
{
    Windows11Version24H2 = 0,
    Windows11Version25H2 = 1,
    Windows11Version26H2 = 2,
    Windows10Version22H2 = 3,
}

/// <summary>Um ESD do catálogo oficial da Microsoft; o mesmo arquivo atende a várias edições.</summary>
/// <param name="Hash">SHA-256 ou, no catálogo da 24H2, SHA-1: o que a Microsoft publicar.</param>
public sealed record WindowsImage(
    string FileName,
    string LanguageCode,
    string Architecture,
    IReadOnlyList<string> Editions,
    long SizeBytes,
    string Hash,
    Uri Source);

public interface IWindowsImageCatalog
{
    Task<OperationResult<IReadOnlyList<WindowsImage>>> GetImagesAsync(
        WindowsRelease release,
        CancellationToken cancellationToken = default);
}

public interface IWindowsImageDownloader
{
    /// <summary>Baixa o ESD para o diretório (retomando um download interrompido) e devolve o caminho já conferido.</summary>
    Task<OperationResult<string>> DownloadAsync(
        WindowsImage image,
        string directory,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
