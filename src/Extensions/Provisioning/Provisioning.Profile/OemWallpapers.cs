using System.Collections.Concurrent;
using System.Security.Cryptography;
using WinProvision.Contracts.Operations;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Coleção visual de um papel de parede OEM; o nome exibido é responsabilidade da interface.</summary>
public enum OemWallpaperSeries { Light, Dark, Glow, Motion, Landscape, Flow, SMode, Cloud, Flowers }

/// <summary>Um papel de parede original do Windows servido pela CDN.</summary>
public sealed record OemWallpaper(string FileName, OemWallpaperSeries Series, int Number = 0, bool Windows10 = false)
{
    public string Folder => Windows10 ? "windows-10" : "windows-11";

    public Uri Url => new($"{OemWallpaperCatalog.BaseUrl}{Folder}/{FileName}");
}

/// <summary>
/// Catálogo fixo do prefixo <c>v3/windows/wallpaper/</c>, com uma pasta por versão do Windows. As imagens na raiz do
/// prefixo continuam na CDN para as versões já publicadas do aplicativo.
/// </summary>
public static class OemWallpaperCatalog
{
    public const string BaseUrl = "https://cdn.winprovisionstore.com.br/v3/windows/wallpaper/";

    public static IReadOnlyList<OemWallpaper> Windows11 { get; } =
    [
        new("img0.jpg", OemWallpaperSeries.Light),
        new("img19.jpg", OemWallpaperSeries.Dark),
        .. Series(OemWallpaperSeries.Glow, 20),
        .. Series(OemWallpaperSeries.Motion, 24),
        .. Series(OemWallpaperSeries.Landscape, 28),
        .. Series(OemWallpaperSeries.Flow, 32),
    ];

    public static IReadOnlyList<OemWallpaper> Windows10 { get; } =
    [
        new("01-hero-dark-2015-2018.jpg", OemWallpaperSeries.Dark, Windows10: true),
        new("02-hero-light-1903-22h2-4k.jpg", OemWallpaperSeries.Light, Windows10: true),
        new("03-windows-10-s.jpg", OemWallpaperSeries.SMode, Windows10: true),
        new("04-windows-365.jpg", OemWallpaperSeries.Cloud, Windows10: true),
        .. Windows10Series(OemWallpaperSeries.Landscape, 1, 2, 3, 4, 13),
        .. Windows10Series(OemWallpaperSeries.Flowers, 7, 8, 9, 10, 11, 12),
    ];

    public static IReadOnlyList<OemWallpaper> All { get; } = [.. Windows11, .. Windows10];

    public static IReadOnlyList<OemWallpaper> For(bool windows10) => windows10 ? Windows10 : Windows11;

    /// <summary>A imagem que o Windows traz escolhida: a clara do 11 e, no 10 22H2, o logotipo claro.</summary>
    public static OemWallpaper Default(bool windows10) => windows10 ? Windows10[1] : Windows11[0];

    private static IEnumerable<OemWallpaper> Series(OemWallpaperSeries series, int first) =>
        Enumerable.Range(0, 4).Select(i => new OemWallpaper($"img{first + i}.jpg", series, i + 1));

    private static IEnumerable<OemWallpaper> Windows10Series(OemWallpaperSeries series, params int[] images) =>
        images.Select((image, i) => new OemWallpaper($"img{image}.jpg", series, i + 1, Windows10: true));
}

/// <summary>
/// Download sob demanda com cache em disco. A imagem escolhida é copiada para <c>wallpapers/&lt;sha256&gt;.jpg</c> ao
/// lado dos perfis, então o perfil não depende mais da CDN.
/// </summary>
public sealed class OemWallpaperCache(HttpClient http, string cacheDirectory)
{
    /// <summary>Pasta, relativa aos perfis, onde ficam as cópias por hash (a mesma do repositório sincronizado).</summary>
    public const string StoreFolder = "wallpapers";

    private const int MaxBytes = 20 * 1024 * 1024;

    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _downloads = new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "cache", "oem-wallpapers");

    /// <summary>Caminho local da imagem. Chamadas simultâneas compartilham o download; offline sem cache é uma falha comum.</summary>
    public async Task<OperationResult<string>> GetFileAsync(OemWallpaper wallpaper, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wallpaper);
        var key = $"{wallpaper.Folder}/{wallpaper.FileName}";
        var download = _downloads.GetOrAdd(key,
            _ => new Lazy<Task<string?>>(() => Task.Run(() => DownloadAsync(wallpaper))));
        var path = await download.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        // Concluído sai do mapa: falha é tentada de novo e arquivo apagado é baixado outra vez.
        _downloads.TryRemove(new KeyValuePair<string, Lazy<Task<string?>>>(key, download));
        return path is null
            ? OperationResults.Fail<string>(OperationErrorCode.NetworkUnavailable, "não foi possível baixar o papel de parede.")
            : OperationResults.Ok(path);
    }

    /// <summary>Copia para <c>wallpapers/&lt;sha256&gt;.jpg</c> (sem repetir conteúdo) e devolve o item do perfil.</summary>
    public static async Task<OperationResult<WallpaperItem>> StoreAsync(
        OemWallpaper wallpaper, string cachedPath, string profilesDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wallpaper);
        try
        {
            var bytes = await File.ReadAllBytesAsync(cachedPath, cancellationToken).ConfigureAwait(false);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var name = hash + Path.GetExtension(wallpaper.FileName);
            var target = Path.Combine(profilesDirectory, StoreFolder, name);
            if (!File.Exists(target))
                await WriteAtomicAsync(target, bytes, cancellationToken).ConfigureAwait(false);

            return OperationResults.Ok(new WallpaperItem
            {
                RelativePath = $"{StoreFolder}/{name}",
                FileName = wallpaper.FileName,
                Sha256 = hash,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResults.Fail<WallpaperItem>(OperationErrorCode.Unknown, "não foi possível salvar o papel de parede.");
        }
    }

    private async Task<string?> DownloadAsync(OemWallpaper wallpaper)
    {
        var path = Path.Combine(cacheDirectory, wallpaper.Folder, wallpaper.FileName);
        try
        {
            if (File.Exists(path))
                return path;

            using var response = await http.GetAsync(wallpaper.Url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes)
                return null;
            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            // Portal cativo ou página de erro com status 200 não pode ir para o cache.
            if (bytes.Length > MaxBytes || !bytes.AsSpan().StartsWith([(byte)0xFF, (byte)0xD8, (byte)0xFF]))
                return null;

            await WriteAtomicAsync(path, bytes, CancellationToken.None).ConfigureAwait(false);
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.partial";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
