// Adaptado de UniGetUI.PackageEngine.Managers.WinInstaller.Internal.WinFeed e Generic.InstallerFeeds.FeedListing — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-429).
using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Tools;
using WinProvision.Engine.Base.Versioning;
using WinProvision.Providers.InstallerPackages.Interop;

namespace WinProvision.Providers.InstallerPackages.Catalog;

/// <summary>
/// Lista os instaladores de um feed. Uma pasta (local ou de rede) é lida direto; um endereço https é lido pelo
/// <c>index.json</c>. Com o feed inacessível, a última listagem conhecida é reaproveitada, menos para instalar.
/// </summary>
public sealed class FeedReader(HttpClient http, string cacheDirectory, TimeProvider? clock = null)
{
    private const int MaxIndexBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan IndexTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan IndexLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FolderLifetime = TimeSpan.FromSeconds(30);

    private readonly record struct ParsedFile(long Size, DateTime WriteTimeUtc, DateTime ManifestWriteTimeUtc, InstallerMetadata Metadata);

    private readonly record struct Cached(DateTimeOffset Read, IReadOnlyList<FeedItem> Items);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, ParsedFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Uri, Cached> _listings = new();
    private readonly ConcurrentDictionary<Uri, IReadOnlyList<FeedItem>> _lastKnown = new();

    private readonly ConcurrentDictionary<Uri, IReadOnlyList<string>> _problems = new();

    /// <summary>Arquivos de uma pasta que ficaram fora da última listagem, cada um com o motivo.</summary>
    public IReadOnlyList<string> Problems(Uri location) => _problems.GetValueOrDefault(location) ?? [];

    /// <summary>A próxima listagem volta a ler os feeds.</summary>
    public void Forget() => _listings.Clear();

    /// <param name="location">Pasta ou endereço https do feed.</param>
    /// <param name="currentOnly">Recusa a última listagem conhecida: é o que autoriza uma instalação.</param>
    public async Task<IReadOnlyList<FeedItem>> ListAsync(Uri location, bool currentOnly = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(location);
        var lifetime = location.IsFile ? FolderLifetime : IndexLifetime;
        if (_listings.TryGetValue(location, out var cached) && _clock.GetUtcNow() - cached.Read < lifetime)
            return cached.Items;

        try
        {
            var items = location.IsFile
                ? await Task.Run(() => ScanFolder(location, cancellationToken), cancellationToken).ConfigureAwait(false)
                : await ReadIndexAsync(location, cancellationToken).ConfigureAwait(false);
            _listings[location] = new Cached(_clock.GetUtcNow(), items);
            _lastKnown[location] = items;
            return items;
        }
        catch (Exception ex) when (!currentOnly && IsFeedFailure(ex))
        {
            if (!_lastKnown.TryGetValue(location, out var known) && !TryReadSavedIndex(location, out known))
                throw;
            AppLog.Warn($"Fonte de instaladores {location} inacessível ({ex.Message}); usando a última listagem conhecida.");
            return known;
        }
    }

    /// <summary>Falhas do feed que o chamador deve tratar; cancelamento e erros de programação passam direto.</summary>
    public static bool IsFeedFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or JsonException;

    /// <summary>A versão mais nova de cada pacote que serve nesta arquitetura; empate fica com a compilação nativa.</summary>
    public static IReadOnlyList<FeedItem> Latest(IEnumerable<FeedItem> items, Architecture machine) =>
        items.Select(item => (Item: item, Fit: InstallerFile.ArchitectureFit(item.Architectures, machine)))
            .Where(candidate => candidate.Fit > 0)
            .GroupBy(candidate => candidate.Item.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Aggregate((best, next) =>
                VersionComparer.Compare(next.Item.Version, best.Item.Version) is var order && (order > 0 || (order == 0 && next.Fit > best.Fit)) ? next : best).Item)
            .ToArray();

    internal static IEnumerable<string> EnumeratePackages(string folder)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"A pasta {folder} não existe ou não está acessível.");
        return FeedLocation.EnumerateFiles(folder, InstallerFile.Extensions).Where(file => !InstallerFile.IsUninstaller(file));
    }

    internal static bool IsUnreadable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException;

    private FeedItem[] ScanFolder(Uri location, CancellationToken cancellationToken)
    {
        var folder = location.LocalPath;
        var problems = new ConcurrentBag<string>();
        var files = EnumeratePackages(folder).ToArray();
        var items = new FeedItem?[files.Length];
        Parallel.For(0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, i =>
        {
            try
            {
                var metadata = ReadFile(files[i]);
                items[i] = new FeedItem(metadata.Id, metadata.Name, metadata.Version, new Uri(files[i]), null,
                    new FileInfo(files[i]).Length, metadata.Architectures, metadata.Details);
            }
            catch (Exception ex) when (IsUnreadable(ex))
            {
                AppLog.Warn($"Instalador ignorado, {files[i]}: {ex.Message}");
                problems.Add($"{Path.GetRelativePath(folder, files[i])}: {ex.Message}");
            }
        });
        _problems[location] = problems.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        return items.OfType<FeedItem>().ToArray();
    }

    // Só relê o instalador quando ele ou o manifesto mudou: abrir cada MSI numa pasta de rede é caro.
    private InstallerMetadata ReadFile(string file)
    {
        var info = new FileInfo(file);
        var manifest = new FileInfo(InstallerFile.ManifestPath(file));
        var manifestTime = manifest.Exists ? manifest.LastWriteTimeUtc : DateTime.MinValue;
        if (_files.TryGetValue(file, out var parsed) && parsed.Size == info.Length
            && parsed.WriteTimeUtc == info.LastWriteTimeUtc && parsed.ManifestWriteTimeUtc == manifestTime)
            return parsed.Metadata;

        var metadata = InstallerFile.Read(file);
        _files[file] = new ParsedFile(info.Length, info.LastWriteTimeUtc, manifestTime, metadata);
        return metadata;
    }

    internal static IReadOnlyList<FeedItem> ParseIndex(byte[] json, Uri indexUrl)
    {
        var index = JsonSerializer.Deserialize(json, FeedIndexJsonContext.Default.FeedIndex)
            ?? throw new InvalidDataException("O índice está vazio.");
        if (index.Version != FeedIndex.CurrentVersion)
            throw new InvalidDataException($"Versão de índice não suportada: {index.Version}.");

        var items = new List<FeedItem>();
        foreach (var entry in index.WindowsPackages ?? [])
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Version)
                || !FeedLocation.HasExtension(entry.File ?? "", InstallerFile.Extensions)
                || !FileHashing.IsSha256Hex(entry.Sha256) || FeedLocation.ResolveWithin(indexUrl, entry.File) is not { } file
                || InstallerDetails.FromIndex(entry.Windows) is not { } details
                || (details.Kind == InstallerKind.Msi) != InstallerFile.IsMsi(entry.File!)
                || (details.InstallArguments ?? InstallerKinds.InstallArguments(details.Kind)) is not { } arguments)
            {
                AppLog.Warn($"Entrada inválida ({entry?.Id ?? "nula"}) ignorada no índice {indexUrl}.");
                continue;
            }

            items.Add(new FeedItem(entry.Id.Trim(), InstallerDetails.Clean(entry.Name) ?? entry.Id.Trim(), entry.Version.Trim(), file,
                entry.Sha256.ToLowerInvariant(), entry.Size, InstallerFile.Architectures(entry.Architectures ?? []),
                details with { InstallArguments = arguments }));
        }

        return items;
    }

    private async Task<IReadOnlyList<FeedItem>> ReadIndexAsync(Uri location, CancellationToken cancellationToken)
    {
        var indexUrl = FeedLocation.IndexUrl(location);
        var json = await DownloadIndexAsync(indexUrl, cancellationToken).ConfigureAwait(false);
        var items = ParseIndex(json, indexUrl);
        try
        {
            Directory.CreateDirectory(cacheDirectory);
            await File.WriteAllBytesAsync(SavedIndexPath(indexUrl), json, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível guardar uma cópia do índice {indexUrl}: {ex.Message}");
        }

        return items;
    }

    private async Task<byte[]> DownloadIndexAsync(Uri indexUrl, CancellationToken cancellationToken)
    {
        // Um prazo só para a troca inteira: o do HttpClient termina quando chegam os cabeçalhos.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(IndexTimeout);
        try
        {
            using var response = await http.GetAsync(indexUrl, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new FileNotFoundException($"Não há índice em {indexUrl}. Execute 'winprovision pkg-index' na pasta publicada.");
            response.EnsureSuccessStatusCode();

            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var received = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) > 0)
            {
                if (received.Length + read > MaxIndexBytes)
                    throw new InvalidDataException($"O índice {indexUrl} passa de {MaxIndexBytes} bytes.");
                received.Write(buffer, 0, read);
            }

            return received.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"O índice {indexUrl} não chegou em {IndexTimeout.TotalSeconds} segundos.");
        }
    }

    private string SavedIndexPath(Uri indexUrl) =>
        Path.Combine(cacheDirectory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(indexUrl.AbsoluteUri))) + ".json");

    private bool TryReadSavedIndex(Uri location, out IReadOnlyList<FeedItem> items)
    {
        items = [];
        if (location.IsFile)
            return false;
        try
        {
            var indexUrl = FeedLocation.IndexUrl(location);
            var path = SavedIndexPath(indexUrl);
            if (!File.Exists(path))
                return false;
            items = ParseIndex(File.ReadAllBytes(path), indexUrl);
            return true;
        }
        catch (Exception ex) when (IsFeedFailure(ex))
        {
            return false;
        }
    }
}
