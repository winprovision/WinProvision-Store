using System.IO.Compression;
using System.Text.Json;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Tools;

namespace WinProvision.Extensions.OfflinePackage;

/// <summary>
/// Um pacote offline conferido: o ZIP, extraído numa pasta própria (BLOCO-465), ou a pasta que o usuário já extraiu
/// (BLOCO-467). O SHA-256 detecta arquivo corrompido, não adulteração: quem altera o instalador altera o índice.
/// </summary>
public sealed class OfflinePackageReader : IDisposable
{
    private const int MaxEntries = 4000;
    private readonly bool _temporary;

    private OfflinePackageReader(string folder, OfflineIndex index, bool temporary) => (Folder, Index, _temporary) = (folder, index, temporary);

    public string Folder { get; }
    public OfflineIndex Index { get; }

    /// <summary>Caminho local de um arquivo do índice.</summary>
    public string PathOf(string relative) => Path.Combine(Folder, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Confere todos os arquivos antes de entregar o pacote; um ZIP é extraído antes.</summary>
    public static async Task<OperationResult<OfflinePackageReader>> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var temporary = !Directory.Exists(path);
        var folder = temporary ? Directory.CreateTempSubdirectory("WinProvision-offline-").FullName : Path.GetFullPath(path);
        OfflinePackageReader? reader = null;
        try
        {
            if (temporary)
                await ExtractAsync(path, folder, cancellationToken).ConfigureAwait(false);
            var indexPath = Path.Combine(folder, OfflinePackageBuilder.IndexFileName);
            if (!File.Exists(indexPath))
                return Fail("Isto não é um pacote offline: falta o offline.json.");

            var index = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(indexPath, cancellationToken).ConfigureAwait(false),
                OfflineIndexJsonContext.Default.OfflineIndex);
            if (index is not { Version: 1, Items: { Count: > 0 }, Files: not null })
                return Fail("O offline.json está vazio ou é de uma versão que este programa não lê.");

            if (await VerifyAsync(folder, index, cancellationToken).ConfigureAwait(false) is { } problem)
                return Fail(problem, OperationErrorCode.HashMismatch);

            reader = new OfflinePackageReader(folder, index, temporary);
            return OperationResults.Ok(reader);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException)
        {
            return Fail($"Não foi possível abrir o pacote: {ex.Message}");
        }
        finally
        {
            if (reader is null && temporary)
                Delete(folder);
        }
    }

    public void Dispose()
    {
        if (_temporary)
            Delete(Folder);
    }

    private static OperationResult<OfflinePackageReader> Fail(string message, OperationErrorCode code = OperationErrorCode.CatalogError) =>
        OperationResults.Fail<OfflinePackageReader>(code, message);

    private static async Task ExtractAsync(string zipPath, string folder, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(zipPath);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException("há arquivos demais no ZIP.");
        if (archive.Entries.Sum(e => e.Length) >= new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace)
            throw new IOException("não há espaço em disco para extrair o ZIP.");

        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/'))
                continue;
            if (name.Contains(':', StringComparison.Ordinal) || name.Split('/').Any(part => part is "" or "." or ".."))
                throw new InvalidDataException($"caminho não permitido dentro do ZIP: {entry.FullName}");
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"caminho não permitido dentro do ZIP: {entry.FullName}");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var source = entry.Open();
            // CreateNew: um nome repetido não sobrescreve o que já foi extraído.
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }
    }

    // Nada a mais entre os instaladores e nada do índice faltando ou diferente. O resto do pacote nunca é executado daqui.
    private static async Task<string?> VerifyAsync(string folder, OfflineIndex index, CancellationToken cancellationToken)
    {
        var listed = index.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var installers = Path.Combine(folder, OfflinePackageBuilder.InstallersFolder);
        var found = (Directory.Exists(installers) ? Directory.GetFiles(installers, "*", SearchOption.AllDirectories) : [])
            .Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (found.FirstOrDefault(path => !listed.ContainsKey(path)) is { } extra)
            return $"O arquivo '{extra}' não está no índice do pacote.";

        foreach (var file in index.Files)
        {
            if (!found.Contains(file.Path))
                return $"Falta o arquivo '{file.Path}'.";
            var sha = await FileHashing.Sha256FileAsync(Path.Combine(folder, file.Path), cancellationToken).ConfigureAwait(false);
            if (!string.Equals(sha, file.Sha256, StringComparison.OrdinalIgnoreCase))
                return $"O arquivo '{file.Path}' está corrompido: o SHA-256 não confere.";
        }

        var missing = index.Items.SelectMany(i => i.Dependencies.Prepend(i.File)).FirstOrDefault(path => !listed.ContainsKey(path));
        return missing is null ? null : $"O índice pede '{missing}', que não está no pacote.";
    }

    private static void Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sobra na pasta temporária; o Windows a limpa depois.
        }
    }
}
