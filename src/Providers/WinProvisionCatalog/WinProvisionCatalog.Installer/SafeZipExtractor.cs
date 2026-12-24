using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>Resultado da extração segura de um arquivo ZIP do catálogo.</summary>
public sealed record SafeZipExtractResult(
    bool IsSuccess,
    string? ExtractDirectory,
    int EntryCount,
    long TotalExtractedBytes,
    string? ErrorMessage = null)
{
    public static SafeZipExtractResult Success(string extractDirectory, int entryCount, long totalExtractedBytes) =>
        new(true, extractDirectory, entryCount, totalExtractedBytes);

    public static SafeZipExtractResult Fail(string errorMessage) =>
        new(false, null, 0, 0, errorMessage);
}

/// <summary>
/// Extrator ZIP resistente a Zip Slip, travessia de pasta, links simbólicos e zip bombs.
/// </summary>
public sealed class SafeZipExtractor
{
    public const int DefaultMaxEntries = 4096;
    public const long DefaultMaxTotalUncompressedBytes = 1024L * 1024 * 1024; // 1 GiB

    private const int UnixFileTypeMask = 0xF000;
    private const int UnixSymlinkType = 0xA000;
    private const int CopyBufferSize = 81920;

    private readonly int _maxEntries;
    private readonly long _maxTotalUncompressedBytes;

    public SafeZipExtractor(
        int maxEntries = DefaultMaxEntries,
        long maxTotalUncompressedBytes = DefaultMaxTotalUncompressedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTotalUncompressedBytes);

        _maxEntries = maxEntries;
        _maxTotalUncompressedBytes = maxTotalUncompressedBytes;
    }

    /// <summary>
    /// Extrai <paramref name="zipFilePath"/> para o diretório dedicado <paramref name="extractRoot"/>.
    /// Em caso de falha, limpa <paramref name="extractRoot"/>.
    /// </summary>
    public SafeZipExtractResult Extract(string zipFilePath, string extractRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(extractRoot);

        if (!File.Exists(zipFilePath))
            return SafeZipExtractResult.Fail($"Arquivo ZIP não encontrado: '{zipFilePath}'.");

        var fullRoot = Path.GetFullPath(extractRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootWithSeparator = fullRoot + Path.DirectorySeparatorChar;
        var createdRoot = false;

        try
        {
            using var archive = ZipFile.OpenRead(zipFilePath);

            if (archive.Entries.Count > _maxEntries)
            {
                return SafeZipExtractResult.Fail(
                    $"O arquivo ZIP excede o limite de {_maxEntries} entradas ({archive.Entries.Count}).");
            }

            long declaredTotalBytes = 0;
            var validatedEntries = new List<(ZipArchiveEntry Entry, string DestinationPath, bool IsDirectory)>(archive.Entries.Count);

            foreach (var entry in archive.Entries)
            {
                if (!TryValidateEntry(entry, fullRoot, rootWithSeparator, out var destPath, out var isDirectory, out var entryError))
                    return SafeZipExtractResult.Fail(entryError);

                if (entry.Length < 0)
                    return SafeZipExtractResult.Fail($"Entrada ZIP '{entry.FullName}' possui tamanho negativo.");

                if (isDirectory && entry.Length > 0)
                    return SafeZipExtractResult.Fail($"Entrada de diretório ZIP '{entry.FullName}' não pode conter dados.");

                declaredTotalBytes += entry.Length;
                if (declaredTotalBytes > _maxTotalUncompressedBytes)
                {
                    return SafeZipExtractResult.Fail(
                        $"Tamanho descomprimido declarado do ZIP excede o limite de {_maxTotalUncompressedBytes} bytes.");
                }

                validatedEntries.Add((entry, destPath, isDirectory));
            }

            Directory.CreateDirectory(fullRoot);
            createdRoot = true;

            long actualTotalBytes = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            try
            {
                foreach (var (entry, destPath, isDirectory) in validatedEntries)
                {
                    if (isDirectory)
                    {
                        Directory.CreateDirectory(destPath);
                        continue;
                    }

                    var parentDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parentDir))
                        Directory.CreateDirectory(parentDir);

                    using var source = entry.Open();
                    using var target = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize);

                    while (true)
                    {
                        var read = source.Read(buffer, 0, buffer.Length);
                        if (read == 0)
                            break;

                        actualTotalBytes += read;
                        if (actualTotalBytes > _maxTotalUncompressedBytes)
                        {
                            TryDeleteDirectory(fullRoot);
                            return SafeZipExtractResult.Fail(
                                $"Tamanho descomprimido real do ZIP excede o limite de {_maxTotalUncompressedBytes} bytes.");
                        }

                        target.Write(buffer, 0, read);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            return SafeZipExtractResult.Success(fullRoot, validatedEntries.Count, actualTotalBytes);
        }
        catch (InvalidDataException ex)
        {
            if (createdRoot)
                TryDeleteDirectory(fullRoot);

            return SafeZipExtractResult.Fail($"Arquivo ZIP inválido ou corrompido: {ex.Message}");
        }
        catch (IOException ex)
        {
            if (createdRoot)
                TryDeleteDirectory(fullRoot);

            return SafeZipExtractResult.Fail($"Erro de E/S ao extrair arquivo ZIP: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            if (createdRoot)
                TryDeleteDirectory(fullRoot);

            return SafeZipExtractResult.Fail($"Acesso negado ao extrair arquivo ZIP: {ex.Message}");
        }
    }

    /// <summary>
    /// Resolve de forma segura um caminho relativo declarado em <c>nestedFiles</c> dentro de <paramref name="extractRoot"/>.
    /// </summary>
    public static bool TryResolveNestedFile(
        string extractRoot,
        string? relativeFilePath,
        [NotNullWhen(true)] out string? fullPath,
        [NotNullWhen(false)] out string? error)
    {
        fullPath = null;
        error = null;

        if (string.IsNullOrWhiteSpace(extractRoot))
        {
            error = "Diretório de extração inválido.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(relativeFilePath))
        {
            error = "O caminho relativo do arquivo interno não foi informado.";
            return false;
        }

        var trimmed = relativeFilePath.Trim();
        if (trimmed.Contains(':', StringComparison.Ordinal)
            || trimmed.StartsWith('/')
            || trimmed.StartsWith('\\')
            || Path.IsPathRooted(trimmed)
            || trimmed.Any(char.IsControl))
        {
            error = $"Caminho relativo inválido para arquivo interno: '{relativeFilePath}'.";
            return false;
        }

        var normalizedRelative = trimmed.Replace('\\', '/');
        var segments = normalizedRelative.Split('/');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                error = $"Caminho relativo contém segmento proibido: '{relativeFilePath}'.";
                return false;
            }
        }

        var fullRoot = Path.GetFullPath(extractRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootWithSeparator = fullRoot + Path.DirectorySeparatorChar;

        var candidate = Path.GetFullPath(Path.Combine(fullRoot, Path.Combine(segments)));
        if (!IsInsideRoot(candidate, rootWithSeparator))
        {
            error = $"O arquivo interno '{relativeFilePath}' escapa do diretório de extração.";
            return false;
        }

        if (!File.Exists(candidate))
        {
            error = $"Arquivo interno esperado não encontrado após extração: '{relativeFilePath}'.";
            return false;
        }

        fullPath = candidate;
        return true;
    }

    private static bool TryValidateEntry(
        ZipArchiveEntry entry,
        string fullRoot,
        string rootWithSeparator,
        out string destinationPath,
        out bool isDirectory,
        [NotNullWhen(false)] out string? error)
    {
        destinationPath = string.Empty;
        isDirectory = false;
        error = null;

        var entryName = entry.FullName;
        if (string.IsNullOrWhiteSpace(entryName))
        {
            error = "Entrada ZIP com nome vazio é proibida.";
            return false;
        }

        if (entryName.Any(char.IsControl))
        {
            error = $"Entrada ZIP '{entryName}' contém caracteres de controle inválidos.";
            return false;
        }

        if (entryName.Contains('\\', StringComparison.Ordinal))
        {
            error = $"Entrada ZIP '{entryName}' contém barra invertida proibida.";
            return false;
        }

        if (entryName.Contains(':', StringComparison.Ordinal))
        {
            error = $"Entrada ZIP '{entryName}' contém ':' proibido.";
            return false;
        }

        if (entryName.StartsWith('/') || Path.IsPathRooted(entryName))
        {
            error = $"Entrada ZIP '{entryName}' usa caminho absoluto proibido.";
            return false;
        }

        if (IsSymbolicLink(entry))
        {
            error = $"Entrada ZIP '{entryName}' é um link simbólico proibido.";
            return false;
        }

        isDirectory = entryName.EndsWith('/');
        var trimmedPath = isDirectory ? entryName.TrimEnd('/') : entryName;
        if (trimmedPath.Length == 0)
        {
            error = $"Entrada ZIP '{entryName}' é inválida.";
            return false;
        }

        var segments = trimmedPath.Split('/');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                error = $"Entrada ZIP '{entryName}' contém travessia ou segmento inválido.";
                return false;
            }
        }

        var combined = Path.GetFullPath(Path.Combine(fullRoot, Path.Combine(segments)));
        if (!IsInsideRoot(combined, rootWithSeparator))
        {
            error = $"Entrada ZIP '{entryName}' escapa do diretório de destino.";
            return false;
        }

        destinationPath = combined;
        return true;
    }

    private static bool IsSymbolicLink(ZipArchiveEntry entry)
    {
        var unixMode = (entry.ExternalAttributes >> 16) & UnixFileTypeMask;
        if (unixMode == UnixSymlinkType)
            return true;

        var windowsAttributes = entry.ExternalAttributes & 0xFFFF;
        return (windowsAttributes & (int)FileAttributes.ReparsePoint) != 0;
    }

    private static bool IsInsideRoot(string candidateFullPath, string rootWithSeparator)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return candidateFullPath.StartsWith(rootWithSeparator, comparison);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
