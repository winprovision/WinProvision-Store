using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinProvision.Platform.CloudSync;

/// <summary>Pastas locais sincronizadas. <paramref name="State"/> guarda a base da última sincronização e conflitos.</summary>
public sealed record CloudSyncFolders(string Profiles, string Collections, string Office, string State);

/// <summary>Um arquivo local: <paramref name="Source"/> tem os bytes a enviar; <paramref name="Original"/> é o arquivo do usuário.</summary>
internal sealed record LocalFile(string Source, string Original, string OriginalSha256, SyncFileEntry Entry);

/// <summary><paramref name="WallpapersComplete"/> falso: há perfil ilegível ou imagem ausente, então nenhuma é removida.</summary>
internal sealed record LocalSnapshot(Dictionary<string, LocalFile> Files, bool WallpapersComplete);

internal sealed class LocalSyncStore(CloudSyncFolders folders)
{
    private const long MaxProfileBytes = 1024 * 1024;

    public CloudSyncFolders Folders => folders;

    public string PathOf(string relativePath)
    {
        var (folder, file) = (relativePath[..relativePath.IndexOf('/')], relativePath[(relativePath.IndexOf('/') + 1)..]);
        return folder switch
        {
            SyncPaths.Profiles => Path.Combine(folders.Profiles, file),
            SyncPaths.Wallpapers => Path.Combine(folders.Profiles, SyncPaths.Wallpapers, file),
            SyncPaths.Collections => Path.Combine(folders.Collections, file),
            _ => Path.Combine(folders.Office, file),
        };
    }

    /// <summary>Lê tudo que é sincronizável. Um arquivo que não abre interrompe a passada: ausência seria lida como exclusão.</summary>
    public async Task<LocalSnapshot> SnapshotAsync(CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, LocalFile>(StringComparer.Ordinal);
        var complete = true;

        foreach (var path in Enumerate(folders.Profiles))
        {
            var relative = $"{SyncPaths.Profiles}/{Path.GetFileName(path)}";
            if (SyncPaths.IsValid(relative))
                complete &= await AddProfileAsync(files, relative, path, cancellationToken).ConfigureAwait(false);
        }

        foreach (var path in Enumerate(folders.Collections))
        {
            var relative = $"{SyncPaths.Collections}/{Path.GetFileName(path)}";
            if (SyncPaths.IsValid(relative))
                files[relative] = await ReadAsync(path, path, cancellationToken).ConfigureAwait(false);
        }

        var office = PathOf(SyncPaths.OfficeConfiguration);
        if (File.Exists(office))
            files[SyncPaths.OfficeConfiguration] = await ReadAsync(office, office, cancellationToken).ConfigureAwait(false);

        return new(files, complete);
    }

    private static IEnumerable<string> Enumerate(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json").Where(f => f.EndsWith(".json", StringComparison.Ordinal))
            : [];

    private static async Task<LocalFile> ReadAsync(string source, string original, CancellationToken cancellationToken)
    {
        var hash = await SyncHashing.FileSha256Async(source, cancellationToken).ConfigureAwait(false);
        var originalHash = source == original ? hash
            : await SyncHashing.FileSha256Async(original, cancellationToken).ConfigureAwait(false);
        var info = new FileInfo(source);
        return new(source, original, originalHash, new(hash, info.Length, File.GetLastWriteTimeUtc(original)));
    }

    /// <summary>No repositório, as imagens locais do perfil passam a apontar para <c>wallpapers/&lt;sha256&gt;.ext</c>.</summary>
    private async Task<bool> AddProfileAsync(
        Dictionary<string, LocalFile> files, string relative, string path, CancellationToken cancellationToken)
    {
        var complete = true;
        var rewritten = false;
        JsonNode? root = null;
        try
        {
            if (new FileInfo(path).Length <= MaxProfileBytes)
            {
                // Delete liberado: a interface pode substituir o perfil enquanto ele é lido.
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true);
                root = await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
        catch (JsonException)
        {
        }

        var items = (root as JsonObject)?["wallpaper"] is JsonObject wallpaper ? wallpaper["items"] as JsonArray : null;
        foreach (var item in items?.OfType<JsonObject>() ?? [])
        {
            if (item["relativePath"] is not JsonValue value || !value.TryGetValue<string>(out var reference))
                continue;

            var image = Path.GetFullPath(reference, folders.Profiles);
            if (!image.StartsWith(Path.GetFullPath(folders.Profiles) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(image))
            {
                complete = false;
                continue;
            }

            var sha = await SyncHashing.FileSha256Async(image, cancellationToken).ConfigureAwait(false);
            var target = $"{SyncPaths.Wallpapers}/{sha}{Path.GetExtension(image).ToLowerInvariant()}";
            if (!SyncPaths.IsValid(target))
            {
                complete = false;
                continue;
            }

            files[target] = await ReadAsync(image, image, cancellationToken).ConfigureAwait(false);
            if (reference != target)
            {
                item["relativePath"] = target;
                rewritten = true;
            }
        }

        var source = path;
        if (rewritten)
        {
            source = Path.Combine(folders.State, "staging", Path.GetFileName(path));
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            await File.WriteAllTextAsync(source, root!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), cancellationToken)
                .ConfigureAwait(false);
        }

        files[relative] = await ReadAsync(source, path, cancellationToken).ConfigureAwait(false);
        return complete && root is not null;
    }

    public SyncManifest LoadBase(string login)
    {
        var path = BasePath(login);
        return File.Exists(path) && SyncManifest.Parse(File.ReadAllBytes(path)) is { } read ? read : SyncManifest.Empty;
    }

    public void SaveBase(string login, SyncManifest manifest)
    {
        Directory.CreateDirectory(folders.State);
        var path = BasePath(login);
        File.WriteAllBytes(path + ".partial", manifest.ToUtf8());
        File.Move(path + ".partial", path, overwrite: true);
    }

    /// <summary>Guarda a versão local antes de ela ser substituída ou removida pela remota.</summary>
    public void Preserve(string relativePath, string file, DateTimeOffset now)
    {
        var target = Path.Combine(folders.State, "conflicts", now.UtcDateTime.ToString("yyyyMMdd-HHmmssfff", System.Globalization.CultureInfo.InvariantCulture),
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file, target, overwrite: true);
    }

    private string BasePath(string login) => Path.Combine(folders.State, $"base-{login}.json");
}
