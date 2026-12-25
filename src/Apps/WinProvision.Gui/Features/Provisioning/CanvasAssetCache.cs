using System.Collections.Concurrent;
using Avalonia.Media.Imaging;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>
/// PNGs da barra de tarefas da prévia: baixados do R2 sob demanda, guardados em disco e reaproveitados em memória.
/// Nada é distribuído com o aplicativo (docs/desenvolvimento/plataforma/icones-e-interface.md). Falhas devolvem nulo e a próxima chamada tenta de novo.
/// </summary>
public sealed class CanvasAssetCache(HttpClient http, string directory)
{
    private const string BaseUrl = "https://cdn.winprovisionstore.com.br/v3/windows/barra-de-tarefas/";
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _files = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<Bitmap?>>> _bitmaps = new();

    public static CanvasAssetCache Shared { get; } = new(
        new HttpClient { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 512 * 1024 },
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinProvision", "cache", "canvas-assets", "barra-de-tarefas"));

    private const int MaxBitmaps = 32;

    /// <summary>Bitmap em memória, compartilhado: quem recebe não deve descartá-lo.</summary>
    public Task<Bitmap?> GetAsync(string relative)
    {
        if (_bitmaps.Count >= MaxBitmaps && !_bitmaps.ContainsKey(relative))
            _bitmaps.Clear();
        return Once(_bitmaps, relative, DecodeAsync);
    }

    /// <summary>Libera os bitmaps em memória (os arquivos continuam no cache em disco).</summary>
    public void ClearBitmaps() => _bitmaps.Clear();

    /// <summary>Caminho local do PNG, baixando-o na primeira vez. Chamadas simultâneas compartilham o download.</summary>
    public Task<string?> GetFileAsync(string relative) => Once(_files, relative, DownloadAsync);

    private static async Task<T?> Once<T>(ConcurrentDictionary<string, Lazy<Task<T?>>> cache, string key,
        Func<string, Task<T?>> create) where T : class
    {
        var entry = cache.GetOrAdd(key, k => new Lazy<Task<T?>>(() => Task.Run(() => create(k))));
        var value = await entry.Value.ConfigureAwait(false);
        // Download concluído também sai do mapa: se o arquivo for apagado, é baixado outra vez.
        if (value is null or string)
            cache.TryRemove(new KeyValuePair<string, Lazy<Task<T?>>>(key, entry));
        return value;
    }

    private async Task<Bitmap?> DecodeAsync(string relative)
    {
        var path = await GetFileAsync(relative).ConfigureAwait(false);
        if (path is null)
            return null;
        try
        {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            // Cache corrompido (ou sem backend gráfico): apaga para baixar de novo na próxima vez.
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return null;
        }
    }

    private async Task<string?> DownloadAsync(string relative)
    {
        var path = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (File.Exists(path))
                return path;

            var bytes = await http.GetByteArrayAsync(new Uri(BaseUrl + relative)).ConfigureAwait(false);
            // Portal cativo ou página de erro com status 200 não pode ir para o cache.
            if (!bytes.AsSpan().StartsWith(PngSignature))
                return null;

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
