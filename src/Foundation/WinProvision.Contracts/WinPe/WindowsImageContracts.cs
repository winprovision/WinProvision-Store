using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Formato do catálogo oficial publicado pela Microsoft.</summary>
public enum WindowsCatalogFormat
{
    Xml,
    Cab,
}

/// <summary>Definição de uma versão do Windows carregada de <c>windows-releases.json</c>.</summary>
/// <remarks>Usa <c>set</c> para preservar valores padrão na desserialização source-generated (NativeAOT).</remarks>
public sealed record WindowsReleaseInfo
{
    public string Id { get; set; } = string.Empty;
    public string OsFamily { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public string CatalogUrl { get; set; } = string.Empty;
    public WindowsCatalogFormat CatalogFormat { get; set; } = WindowsCatalogFormat.Xml;
}

/// <summary>Documento versionado da lista de versões do Windows suportadas.</summary>
public sealed record WindowsReleaseCatalogDocument
{
    public const int CurrentSchemaVersion = 1;
    public const string Windows11Family = "win11";
    public const string Windows10Family = "win10";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string UpdatedAt { get; set; } = string.Empty;
    public IReadOnlyList<WindowsReleaseInfo> Releases { get; set; } = [];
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
        WindowsReleaseInfo release,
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
