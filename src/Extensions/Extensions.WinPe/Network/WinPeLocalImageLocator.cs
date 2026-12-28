using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe.Disk;

namespace WinProvision.Extensions.WinPe.Network;

/// <summary>Abstração mínima de sistema de arquivos para localizar imagens locais sem I/O real em testes.</summary>
public interface IWinPeLocalImageFileSystem
{
    bool DirectoryExists(string path);
    bool FileExists(string path);
    IReadOnlyList<string> EnumerateFiles(string directoryPath);
    long GetFileLength(string path);
    Stream OpenRead(string path);
}

/// <summary>Implementação real de <see cref="IWinPeLocalImageFileSystem"/>.</summary>
public sealed class RealWinPeLocalImageFileSystem : IWinPeLocalImageFileSystem
{
    public static RealWinPeLocalImageFileSystem Instance { get; } = new();

    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
    public IReadOnlyList<string> EnumerateFiles(string directoryPath) => Directory.GetFiles(directoryPath);
    public long GetFileLength(string path) => new FileInfo(path).Length;
    public Stream OpenRead(string path) => new FileStream(
        path,
        FileMode.Open,
        FileAccess.Read,
        FileShare.Read,
        bufferSize: 1 << 20,
        FileOptions.Asynchronous | FileOptions.SequentialScan);
}

/// <summary>
/// Localiza <c>install.wim</c>, <c>install.esd</c> ou sequência completa <c>install.swm</c> nos
/// <c>searchDirs</c> dos volumes não alvo. Mais de um resultado distinto aborta.
/// </summary>
public sealed class WinPeLocalImageLocator
{
    private static readonly string[] DefaultCandidateFileNames = ["install.wim", "install.esd", "install.swm"];
    private static readonly SearchValues<char> InvalidRelativePathChars = SearchValues.Create(":*?\"<>|");
    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    private readonly IWinPeLocalImageFileSystem _fileSystem;

    public WinPeLocalImageLocator(IWinPeLocalImageFileSystem? fileSystem = null)
    {
        _fileSystem = fileSystem ?? RealWinPeLocalImageFileSystem.Instance;
    }

    /// <summary>
    /// Retorna os volumes montados que NÃO pertencem a nenhum disco marcado para formatação (e exclui <c>X:\</c>).
    /// Volumes de ISO/CD-ROM (zero discos físicos) são mantidos.
    /// </summary>
    public static IReadOnlyList<string> GetNonTargetVolumeRoots(
        WinPeDiskProbeSnapshot snapshot,
        WinPeDiskSelectionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(plan);

        var targetDisks = plan.DisksToWipe.Select(d => d.DiskNumber).ToHashSet();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<string>();

        foreach (var volume in snapshot.Volumes)
        {
            if (volume.HasProbeError)
                continue;

            var root = WinPeDiskSelector.NormalizeVolumeRoot(volume.RootPath);
            if (root is null
                || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase)
                || !visited.Add(root))
            {
                continue;
            }

            if (volume.DiskNumbers.Any(targetDisks.Contains))
                continue;

            results.Add(root);
        }

        return results;
    }

    public async Task<OperationResult<WinPeLocalImageMatch>> LocateAsync(
        IEnumerable<string> nonTargetVolumeRoots,
        WinPeLocalImageConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(nonTargetVolumeRoots);
        ArgumentNullException.ThrowIfNull(config);

        if (config.SearchDirs is null || config.SearchDirs.Count == 0)
            return Fail(OperationErrorCode.InvalidArgument, "Informe ao menos um diretório relativo em 'image.local.searchDirs'.");

        foreach (var dir in config.SearchDirs)
        {
            if (!IsSafeRelativePath(dir))
                return Fail(OperationErrorCode.InvalidArgument, $"Caminho relativo inseguro em 'image.local.searchDirs': '{dir}'.");
        }

        string[] candidateNames;
        if (!string.IsNullOrEmpty(config.FileName))
        {
            if (!IsSafeImageFileName(config.FileName))
                return Fail(OperationErrorCode.InvalidArgument, $"Nome de arquivo de imagem local inválido: '{config.FileName}'.");

            candidateNames = [config.FileName];
        }
        else
        {
            candidateNames = DefaultCandidateFileNames;
        }

        if (!string.IsNullOrEmpty(config.ExpectedSha256)
            && (config.ExpectedSha256.Length != 64 || !config.ExpectedSha256.All(char.IsAsciiHexDigit)))
        {
            return Fail(OperationErrorCode.InvalidArgument, "O hash SHA-256 esperado da imagem local deve ter 64 caracteres hexadecimais.");
        }

        var visitedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchesByPath = new Dictionary<string, WinPeLocalImageMatch>(StringComparer.OrdinalIgnoreCase);
        var swmErrors = new List<string>();

        foreach (var rawRoot in nonTargetVolumeRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
            if (root is null
                || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase)
                || !visitedRoots.Add(root))
            {
                continue;
            }

            foreach (var rawDir in config.SearchDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = rawDir.Replace('/', '\\');
                var searchDir = Path.GetFullPath(Path.Combine(root, relative));
                if (!searchDir.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    || !visitedDirs.Add(searchDir)
                    || !_fileSystem.DirectoryExists(searchDir))
                {
                    continue;
                }

                var filesInDir = _fileSystem.EnumerateFiles(searchDir);
                foreach (var candidateName in candidateNames)
                {
                    var matchingFile = filesInDir.FirstOrDefault(
                        f => string.Equals(Path.GetFileName(f), candidateName, StringComparison.OrdinalIgnoreCase));

                    if (matchingFile is null)
                        continue;

                    var fullPath = Path.GetFullPath(matchingFile);
                    if (matchesByPath.ContainsKey(fullPath))
                        continue;

                    var format = GetFormat(fullPath);
                    if (format == WinPeLocalImageFormat.Swm)
                    {
                        var swmResult = ValidateSwmSequence(fullPath, filesInDir);
                        if (!swmResult.IsSuccess || swmResult.Value is null)
                        {
                            swmErrors.Add(swmResult.Message!);
                            continue;
                        }

                        var parts = swmResult.Value;
                        long totalBytes = 0;
                        foreach (var part in parts)
                            totalBytes += _fileSystem.GetFileLength(part);

                        matchesByPath[fullPath] = new WinPeLocalImageMatch(
                            ImagePath: fullPath,
                            FileName: Path.GetFileName(fullPath),
                            Format: format,
                            SizeBytes: totalBytes,
                            Sha256: null,
                            SplitPartPaths: parts);
                    }
                    else
                    {
                        var size = _fileSystem.GetFileLength(fullPath);
                        if (size <= 0)
                        {
                            swmErrors.Add($"O arquivo de imagem '{fullPath}' está vazio.");
                            continue;
                        }

                        matchesByPath[fullPath] = new WinPeLocalImageMatch(
                            ImagePath: fullPath,
                            FileName: Path.GetFileName(fullPath),
                            Format: format,
                            SizeBytes: size,
                            Sha256: null,
                            SplitPartPaths: []);
                    }
                }
            }
        }

        if (matchesByPath.Count > 1)
        {
            var found = string.Join(", ", matchesByPath.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            return Fail(
                OperationErrorCode.InvalidArgument,
                $"Mais de uma imagem local distinta foi encontrada nos volumes não alvo: {found}.");
        }

        if (matchesByPath.Count == 0)
        {
            if (swmErrors.Count > 0)
                return Fail(OperationErrorCode.InvalidArgument, string.Join(" ", swmErrors));

            return Fail(
                OperationErrorCode.PackageNotFound,
                "Nenhuma imagem local compatível foi encontrada nos diretórios configurados dos volumes não alvo.");
        }

        var match = matchesByPath.Values.First();
        if (swmErrors.Count > 0)
            return Fail(OperationErrorCode.InvalidArgument, string.Join(" ", swmErrors));

        if (!string.IsNullOrEmpty(config.ExpectedSha256))
        {
            if (match.Format == WinPeLocalImageFormat.Swm)
            {
                return Fail(
                    OperationErrorCode.InvalidArgument,
                    "A validação 'expectedSha256' se aplica apenas a arquivo único (.wim ou .esd), não a sequência dividida (.swm).");
            }

            await using var stream = _fileSystem.OpenRead(match.ImagePath);
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false))
                .ToLowerInvariant();

            if (!string.Equals(actualHash, config.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(
                    OperationErrorCode.HashMismatch,
                    $"O SHA-256 da imagem local '{match.ImagePath}' não confere (esperado {config.ExpectedSha256.ToLowerInvariant()}, obtido {actualHash}).");
            }

            match = match with { Sha256 = actualHash };
        }

        return OperationResults.Ok(match);
    }

    private OperationResult<IReadOnlyList<string>> ValidateSwmSequence(
        string baseSwmPath,
        IReadOnlyList<string> filesInDir)
    {
        var baseName = Path.GetFileNameWithoutExtension(baseSwmPath);
        if (string.IsNullOrEmpty(baseName))
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                $"Nome de arquivo .swm inválido: '{baseSwmPath}'.");
        }

        var numberedParts = new SortedDictionary<int, string>();
        foreach (var file in filesInDir)
        {
            var fileName = Path.GetFileName(file);
            if (!TryParseSwmPartNumber(fileName, baseName, out var partNumber, out var isInvalid))
                continue;

            if (isInvalid || partNumber < 2)
            {
                return OperationResults.Fail<IReadOnlyList<string>>(
                    OperationErrorCode.InvalidArgument,
                    $"Parte .swm inválida encontrada para '{baseSwmPath}': '{fileName}'.");
            }

            var fullPartPath = Path.GetFullPath(file);
            if (!numberedParts.TryAdd(partNumber, fullPartPath))
            {
                return OperationResults.Fail<IReadOnlyList<string>>(
                    OperationErrorCode.InvalidArgument,
                    $"Parte .swm duplicada (número {partNumber}) encontrada para '{baseSwmPath}'.");
            }
        }

        if (numberedParts.Count == 0)
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                $"Sequência .swm incompleta para '{baseSwmPath}': falta a parte '{baseName}2.swm'.");
        }

        var expectedMax = numberedParts.Keys.Max();
        var orderedParts = new List<string>(expectedMax) { baseSwmPath };
        for (var i = 2; i <= expectedMax; i++)
        {
            if (!numberedParts.TryGetValue(i, out var partPath))
            {
                return OperationResults.Fail<IReadOnlyList<string>>(
                    OperationErrorCode.InvalidArgument,
                    $"Sequência .swm incompleta para '{baseSwmPath}': falta a parte '{baseName}{i}.swm'.");
            }

            orderedParts.Add(partPath);
        }

        foreach (var part in orderedParts)
        {
            if (!_fileSystem.FileExists(part) || _fileSystem.GetFileLength(part) <= 0)
            {
                return OperationResults.Fail<IReadOnlyList<string>>(
                    OperationErrorCode.InvalidArgument,
                    $"Parte .swm ausente ou vazia: '{part}'.");
            }
        }

        return OperationResults.Ok<IReadOnlyList<string>>(orderedParts);
    }

    private static bool TryParseSwmPartNumber(
        string fileName,
        string baseName,
        out int partNumber,
        out bool isInvalid)
    {
        partNumber = 0;
        isInvalid = false;

        if (fileName.Length <= baseName.Length + 4
            || !fileName.StartsWith(baseName, StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(".swm", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = fileName.AsSpan(baseName.Length, fileName.Length - baseName.Length - 4);
        foreach (var ch in suffix)
        {
            if (!char.IsAsciiDigit(ch))
                return false;
        }

        if (suffix[0] == '0'
            || !int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out partNumber))
        {
            isInvalid = true;
            return true;
        }

        return true;
    }

    private static WinPeLocalImageFormat GetFormat(string path)
    {
        if (path.EndsWith(".esd", StringComparison.OrdinalIgnoreCase))
            return WinPeLocalImageFormat.Esd;
        if (path.EndsWith(".swm", StringComparison.OrdinalIgnoreCase))
            return WinPeLocalImageFormat.Swm;
        return WinPeLocalImageFormat.Wim;
    }

    private static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Trim() != path)
            return false;

        if (path.Any(char.IsControl)
            || path.AsSpan().ContainsAny(InvalidRelativePathChars)
            || path.StartsWith('/')
            || path.StartsWith('\\')
            || Path.IsPathRooted(path))
        {
            return false;
        }

        var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;

        foreach (var segment in segments)
        {
            if (segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' '))
                return false;
        }

        return true;
    }

    private static bool IsSafeImageFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim() != name)
            return false;

        if (name is "." or ".."
            || name.IndexOfAny(['/', '\\', ':']) >= 0
            || name.AsSpan().ContainsAny(InvalidFileNameChars)
            || name.EndsWith('.')
            || name.EndsWith(' '))
        {
            return false;
        }

        return name.Length > 4
            && (name.EndsWith(".wim", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".esd", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".swm", StringComparison.OrdinalIgnoreCase));
    }

    private static OperationResult<WinPeLocalImageMatch> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<WinPeLocalImageMatch>(code, message);
}
