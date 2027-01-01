using System.Security.Cryptography;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe;

/// <summary>Estatísticas de ocupação do cache local de imagens oficiais do Windows.</summary>
public sealed record WindowsImageCacheStats(string CacheDirectory, int FileCount, long TotalBytes);

/// <summary>
/// Gerencia o cache local de ESDs oficiais (<c>%LocalAppData%\WinProvision\Cache\WindowsImages</c>),
/// reaproveitando <see cref="IWindowsImageCatalog"/> e <see cref="IWindowsImageDownloader"/> (retomada, espaço e hash).
/// </summary>
public sealed class WindowsImageCacheService
{
    public const string DefaultSubFolder = @"WinProvision\Cache\WindowsImages";

    private readonly IWindowsImageCatalog _catalog;
    private readonly IWindowsImageDownloader _downloader;
    private readonly string _cacheDirectory;

    public WindowsImageCacheService(
        IWindowsImageCatalog catalog,
        IWindowsImageDownloader downloader,
        string? cacheDirectory = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? GetDefaultCacheDirectory()
            : Path.GetFullPath(cacheDirectory);
    }

    public string CacheDirectory => _cacheDirectory;

    public static string GetDefaultCacheDirectory(string? localAppData = null)
    {
        var root = string.IsNullOrWhiteSpace(localAppData)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppData;
        return Path.Combine(root, DefaultSubFolder);
    }

    public static string GetReleaseDirectory(string cacheDirectory, string releaseId) =>
        Path.Combine(cacheDirectory, SanitizeSegment(releaseId));

    public static string GetExpectedFilePath(string cacheDirectory, string releaseId, string fileName) =>
        Path.Combine(GetReleaseDirectory(cacheDirectory, releaseId), fileName);

    public async Task<OperationResult<WindowsImage>> ResolveImageAsync(
        WinPeDownloadImageConfig download,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(download);
        var release = download.ToReleaseInfo();
        var images = await _catalog.GetImagesAsync(release, cancellationToken).ConfigureAwait(false);
        if (!images.IsSuccess || images.Value is null)
            return OperationResults.Fail<WindowsImage>(images.ErrorCode, images.Message ?? "Falha ao consultar o catálogo do Windows.");

        return WindowsImageCatalog.SelectImage(
            images.Value,
            download.LanguageCode,
            download.Architecture,
            download.EditionId);
    }

    public async Task<OperationResult<(string FilePath, WindowsImage Image)>> EnsureDownloadedAsync(
        WinPeDownloadImageConfig download,
        string? overrideCacheDirectory = null,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(download);
        progress?.Report(new OperationProgress("esd.catalog", null, $"Consultando catálogo oficial de {download.ReleaseLabel}..."));

        var selected = await ResolveImageAsync(download, cancellationToken).ConfigureAwait(false);
        if (!selected.IsSuccess || selected.Value is null)
            return OperationResults.Fail<(string, WindowsImage)>(selected.ErrorCode, selected.Message ?? "Imagem não encontrada no catálogo oficial.");

        var image = selected.Value;
        var baseDir = string.IsNullOrWhiteSpace(overrideCacheDirectory) ? _cacheDirectory : Path.GetFullPath(overrideCacheDirectory);
        var releaseDir = GetReleaseDirectory(baseDir, download.ReleaseId);

        var downloaded = await _downloader.DownloadAsync(image, releaseDir, progress, cancellationToken).ConfigureAwait(false);
        if (!downloaded.IsSuccess || string.IsNullOrWhiteSpace(downloaded.Value))
            return OperationResults.Fail<(string, WindowsImage)>(downloaded.ErrorCode, downloaded.Message ?? "Falha ao baixar a imagem oficial do Windows.");

        return OperationResults.Ok((downloaded.Value, image));
    }

    /// <summary>Procura um ESD já baixado no cache para a versão e idioma (sem acessar a rede).</summary>
    public static string? FindCachedImage(string cacheDirectory, string releaseId, string languageCode)
    {
        var dir = GetReleaseDirectory(cacheDirectory, releaseId);
        if (!Directory.Exists(dir))
            return null;

        var suffix = $"_{languageCode.Trim()}.esd";
        return Directory.EnumerateFiles(dir, "*.esd", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(path => Path.GetFileName(path).EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    public WindowsImageCacheStats GetStats() => GetStats(_cacheDirectory);

    public static WindowsImageCacheStats GetStats(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory))
            return new WindowsImageCacheStats(cacheDirectory, 0, 0);

        var count = 0;
        long total = 0;
        try
        {
            foreach (var file in EnumerateRegularFiles(cacheDirectory))
            {
                count++;
                total += new FileInfo(file).Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return new WindowsImageCacheStats(cacheDirectory, count, total);
    }

    public OperationResult Clear() => Clear(_cacheDirectory);

    /// <summary>Apaga apenas arquivos regulares dentro da pasta de cache, recusando junções/links simbólicos.</summary>
    public static OperationResult Clear(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory))
            return OperationResult.Ok();

        try
        {
            if ((File.GetAttributes(cacheDirectory) & FileAttributes.ReparsePoint) != 0)
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, "A pasta de cache é um link simbólico ou junção e não será apagada.");

            foreach (var entry in Directory.EnumerateFileSystemEntries(cacheDirectory))
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    continue;

                if ((attrs & FileAttributes.Directory) != 0)
                    DeleteDirectorySafe(entry);
                else
                    File.Delete(entry);
            }

            return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult.Fail(OperationErrorCode.Unknown, $"Não foi possível limpar o cache de imagens: {ex.Message}");
        }
    }

    /// <summary>Confere SHA-256 (64 hex) ou SHA-1 (40 hex) de um arquivo em disco.</summary>
    public static async Task<bool> VerifyHashAsync(string filePath, string expectedHash, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(expectedHash) || !WindowsImageSource.IsHash(expectedHash))
            return false;

        await using var stream = new FileStream(
            filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
#pragma warning disable CA5350 // Catálogos antigos (24H2 / Win10 22H2) só publicam SHA-1.
        var digest = expectedHash.Length == 64
            ? await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)
            : await SHA1.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
#pragma warning restore CA5350
        return Convert.ToHexString(digest).Equals(expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumerateRegularFiles(string root)
    {
        var pending = new Queue<string>();
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                continue;

            foreach (var file in Directory.EnumerateFiles(current))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
                    yield return file;
            }

            foreach (var dir in Directory.EnumerateDirectories(current))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0)
                    pending.Enqueue(dir);
            }
        }
    }

    private static void DeleteDirectorySafe(string directory)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var attrs = File.GetAttributes(entry);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                continue;

            if ((attrs & FileAttributes.Directory) != 0)
                DeleteDirectorySafe(entry);
            else
                File.Delete(entry);
        }

        Directory.Delete(directory, recursive: false);
    }

    private static string SanitizeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string([.. value.Trim().Select(c => invalid.Contains(c) ? '_' : c)]);
        return string.IsNullOrWhiteSpace(cleaned) ? "default" : cleaned;
    }
}
