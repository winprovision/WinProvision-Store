using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Um ESD do catálogo oficial da Microsoft; o mesmo arquivo atende a várias edições.</summary>
/// <param name="Sha1">Único hash publicado pelo catálogo.</param>
public sealed record WindowsImage(
    string FileName,
    string LanguageCode,
    string Architecture,
    IReadOnlyList<string> Editions,
    long SizeBytes,
    string Sha1,
    Uri Source);

public interface IWindowsImageCatalog
{
    Task<OperationResult<IReadOnlyList<WindowsImage>>> GetImagesAsync(CancellationToken cancellationToken = default);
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
