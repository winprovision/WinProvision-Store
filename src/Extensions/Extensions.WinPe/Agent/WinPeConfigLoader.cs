using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe.Disk;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>Abstração de leitura de arquivos da mídia de configuração (testável sem disco real).</summary>
public interface IWinPeConfigFileSystem
{
    bool FileExists(string path);
    long GetFileLength(string path);
    string ReadAllText(string path);
    Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Implementação real de <see cref="IWinPeConfigFileSystem"/>.</summary>
public sealed class RealWinPeConfigFileSystem : IWinPeConfigFileSystem
{
    public static RealWinPeConfigFileSystem Instance { get; } = new();

    public bool FileExists(string path) => File.Exists(path);
    public long GetFileLength(string path) => new FileInfo(path).Length;
    public string ReadAllText(string path) => File.ReadAllText(path, Encoding.UTF8);

    public async Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>
/// Localiza, desserializa e valida <c>WinProvision\WinPE\winpe-config.json</c>, <c>WinProvision\WinPE\winpe-manifest.json</c>
/// e o arquivo de resposta (<c>WinProvision\Unattend\autounattend.xml</c>) antes de qualquer ação em disco.
/// </summary>
public sealed class WinPeConfigLoader
{
    public const string WinProvisionFolderName = "WinProvision";
    public const long MaxAnswerFileBytes = 5L * 1024L * 1024L;

    private readonly IWinPeConfigFileSystem _fileSystem;

    public WinPeConfigLoader(IWinPeConfigFileSystem? fileSystem = null)
    {
        _fileSystem = fileSystem ?? RealWinPeConfigFileSystem.Instance;
    }

    public async Task<OperationResult<WinPeLoadedMediaConfig>> LoadAsync(
        IEnumerable<string> mountedVolumeRoots,
        string? explicitConfigPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mountedVolumeRoots);

        string mediaRoot;
        string configPath;

        if (!string.IsNullOrWhiteSpace(explicitConfigPath))
        {
            if (!Path.IsPathFullyQualified(explicitConfigPath))
            {
                return Fail(
                    OperationErrorCode.InvalidArgument,
                    $"O caminho informado em --config deve ser absoluto: '{explicitConfigPath}'.");
            }

            if (!_fileSystem.FileExists(explicitConfigPath))
            {
                return Fail(
                    OperationErrorCode.PackageNotFound,
                    $"Arquivo de configuração não encontrado: '{explicitConfigPath}'.");
            }

            configPath = Path.GetFullPath(explicitConfigPath);
            mediaRoot = InferMediaRootFromConfigPath(configPath);
        }
        else
        {
            var found = new List<(string MediaRoot, string ConfigPath)>();
            var visitedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var rawRoot in mountedVolumeRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
                if (root is null
                    || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase)
                    || !visitedRoots.Add(root))
                {
                    continue;
                }

                var candidate = Path.Combine(root, ProvisioningMediaLayout.WinPeConfigRelativePath);
                if (_fileSystem.FileExists(candidate))
                    found.Add((root, candidate));
            }

            if (found.Count == 0)
            {
                return Fail(
                    OperationErrorCode.PackageNotFound,
                    $"Nenhuma mídia com '{ProvisioningMediaLayout.WinPeConfigRelativePath}' foi encontrada nas unidades montadas.");
            }

            if (found.Count > 1)
            {
                var roots = string.Join(", ", found.Select(f => f.MediaRoot));
                return Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Mais de uma mídia WinPE com '{WinPeAutonomousConfig.DefaultFileName}' foi encontrada ({roots}). Remova a mídia extra e tente novamente.");
            }

            (mediaRoot, configPath) = found[0];
        }

        // 1. Desserializar e validar winpe-config.json.
        var configJson = _fileSystem.ReadAllText(configPath);
        var parsedConfig = WinPeConfigSerializer.DeserializeConfig(configJson);
        if (!parsedConfig.IsSuccess || parsedConfig.Value is null)
            return Fail(parsedConfig.ErrorCode, parsedConfig.Message ?? "Falha ao ler winpe-config.json.");

        var config = parsedConfig.Value;
        var validation = WinPeConfigValidator.Validate(config);
        if (!validation.IsValid)
        {
            var summary = string.Join("; ", validation.Errors.Select(e => $"[{e.Code}] {e.Message}"));
            return Fail(OperationErrorCode.InvalidArgument, $"Configuração inválida em '{configPath}': {summary}");
        }

        var warnings = validation.Warnings.Select(w => $"[{w.Code}] {w.Message}").ToList();

        // 2. Validar winpe-manifest.json (quando presente na pasta da configuração).
        var configDir = Path.GetDirectoryName(configPath)!;
        var manifestCandidate = Path.Combine(configDir, WinPeManifest.DefaultFileName);
        string? manifestPath = null;
        if (_fileSystem.FileExists(manifestCandidate))
        {
            manifestPath = manifestCandidate;
            var manifestResult = await VerifyManifestAsync(mediaRoot, manifestPath, config.MediaId, cancellationToken).ConfigureAwait(false);
            if (!manifestResult.IsSuccess)
                return Fail(manifestResult.ErrorCode, manifestResult.Message!);
        }

        // 3. Validar arquivo de resposta (autounattend.xml) se habilitado.
        string? answerFilePath = null;
        if (config.AnswerFile.Mode != WinPeAnswerFileMode.None)
        {
            var answerResult = await VerifyAnswerFileAsync(mediaRoot, config.AnswerFile, cancellationToken).ConfigureAwait(false);
            if (!answerResult.IsSuccess)
                return Fail(answerResult.ErrorCode, answerResult.Message!);

            answerFilePath = answerResult.Value;
        }

        return OperationResults.Ok(new WinPeLoadedMediaConfig(
            MediaRoot: mediaRoot,
            ConfigPath: configPath,
            ManifestPath: manifestPath,
            Config: config,
            AnswerFilePath: answerFilePath,
            Warnings: warnings));
    }

    private async Task<OperationResult> VerifyManifestAsync(
        string mediaRoot,
        string manifestPath,
        Guid expectedMediaId,
        CancellationToken cancellationToken)
    {
        var json = _fileSystem.ReadAllText(manifestPath);
        var parsed = WinPeConfigSerializer.DeserializeManifest(json);
        if (!parsed.IsSuccess || parsed.Value is null)
            return OperationResult.Fail(parsed.ErrorCode, parsed.Message ?? "Falha ao ler winpe-manifest.json.");

        var manifest = parsed.Value;
        if (manifest.SchemaVersion != WinPeManifest.CurrentSchemaVersion)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Versão de esquema não suportada em winpe-manifest.json: {manifest.SchemaVersion}.");
        }

        if (manifest.MediaId != expectedMediaId)
        {
            return OperationResult.Fail(
                OperationErrorCode.HashMismatch,
                "O mediaId em winpe-manifest.json não corresponde ao mediaId de winpe-config.json.");
        }

        var normalizedRoot = EnsureTrailingSeparator(Path.GetFullPath(mediaRoot));
        foreach (var entry in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(entry.RelativePath) || Path.IsPathRooted(entry.RelativePath))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Caminho inválido em winpe-manifest.json: '{entry.RelativePath}'.");
            }

            var fullPath = Path.GetFullPath(Path.Combine(mediaRoot, entry.RelativePath.Replace('/', '\\')));
            if (!fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"O manifesto aponta para fora da mídia: '{entry.RelativePath}'.");
            }

            if (!_fileSystem.FileExists(fullPath))
            {
                return OperationResult.Fail(
                    OperationErrorCode.PackageNotFound,
                    $"Arquivo listado no manifesto não foi encontrado na mídia: '{entry.RelativePath}'.");
            }

            var actualSize = _fileSystem.GetFileLength(fullPath);
            if (actualSize != entry.SizeBytes)
            {
                return OperationResult.Fail(
                    OperationErrorCode.HashMismatch,
                    $"Tamanho divergente para '{entry.RelativePath}' (esperado {entry.SizeBytes}, obtido {actualSize}).");
            }

            var actualSha = await _fileSystem.ComputeSha256HexAsync(fullPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualSha, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Fail(
                    OperationErrorCode.HashMismatch,
                    $"SHA-256 divergente para '{entry.RelativePath}'. A mídia pode estar adulterada ou corrompida.");
            }
        }

        return OperationResult.Ok();
    }

    private async Task<OperationResult<string>> VerifyAnswerFileAsync(
        string mediaRoot,
        WinPeAnswerFileConfig answerConfig,
        CancellationToken cancellationToken)
    {
        var normalizedRoot = EnsureTrailingSeparator(Path.GetFullPath(mediaRoot));
        var fullPath = Path.GetFullPath(Path.Combine(mediaRoot, answerConfig.RelativePath.Replace('/', '\\')));
        if (!fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResults.Fail<string>(
                OperationErrorCode.InvalidArgument,
                $"O caminho do arquivo de resposta escapa da raiz da mídia: '{answerConfig.RelativePath}'.");
        }

        if (!_fileSystem.FileExists(fullPath))
        {
            return OperationResults.Fail<string>(
                OperationErrorCode.PackageNotFound,
                $"Arquivo de resposta não encontrado: '{fullPath}'.");
        }

        var size = _fileSystem.GetFileLength(fullPath);
        if (size <= 0 || size > MaxAnswerFileBytes)
        {
            return OperationResults.Fail<string>(
                OperationErrorCode.InvalidArgument,
                $"Arquivo de resposta '{fullPath}' está vazio ou excede o limite de 5 MB.");
        }

        if (!string.IsNullOrEmpty(answerConfig.Sha256))
        {
            var actualHash = await _fileSystem.ComputeSha256HexAsync(fullPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, answerConfig.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResults.Fail<string>(
                    OperationErrorCode.HashMismatch,
                    $"O SHA-256 do arquivo de resposta '{answerConfig.RelativePath}' não confere com a configuração.");
            }
        }

        // Valida XML com DtdProcessing.Prohibit e rejeita comandos em windowsPE (evita execução dupla pelo wpeinit).
        var xmlText = _fileSystem.ReadAllText(fullPath);
        try
        {
            using var sr = new StringReader(xmlText);
            using var reader = XmlReader.Create(sr, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersFromEntities = 0,
            });
            var doc = XDocument.Load(reader);
            var hasWindowsPeCommands = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("settings", StringComparison.OrdinalIgnoreCase)
                    && string.Equals((string?)e.Attribute("pass"), "windowsPE", StringComparison.OrdinalIgnoreCase))
                .Descendants()
                .Any(e => e.Name.LocalName.Equals("RunSynchronousCommand", StringComparison.OrdinalIgnoreCase));

            if (hasWindowsPeCommands)
            {
                return OperationResults.Fail<string>(
                    OperationErrorCode.InvalidArgument,
                    $"O arquivo de resposta '{answerConfig.RelativePath}' contém comandos no pass 'windowsPE', o que causaria execução dupla no WinPE autônomo.");
            }
        }
        catch (XmlException ex)
        {
            return OperationResults.Fail<string>(
                OperationErrorCode.InvalidArgument,
                $"Arquivo de resposta XML inválido em '{answerConfig.RelativePath}': {ex.Message}");
        }

        return OperationResults.Ok(fullPath);
    }

    private static string InferMediaRootFromConfigPath(string fullConfigPath)
    {
        var dir = Path.GetDirectoryName(fullConfigPath);
        if (dir is not null)
        {
            var folderName = Path.GetFileName(dir);
            if (string.Equals(folderName, ProvisioningMediaLayout.WinPeFolderName, StringComparison.OrdinalIgnoreCase))
            {
                var winProvisionDir = Path.GetDirectoryName(dir);
                if (winProvisionDir is not null
                    && string.Equals(Path.GetFileName(winProvisionDir), WinProvisionFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    var mediaParent = Path.GetDirectoryName(winProvisionDir);
                    if (!string.IsNullOrEmpty(mediaParent))
                        return EnsureTrailingSeparator(mediaParent);
                }
            }
            else if (string.Equals(folderName, WinProvisionFolderName, StringComparison.OrdinalIgnoreCase))
            {
                var parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent))
                    return EnsureTrailingSeparator(parent);
            }
        }

        return EnsureTrailingSeparator(Path.GetPathRoot(fullConfigPath) ?? dir ?? fullConfigPath);
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static OperationResult<WinPeLoadedMediaConfig> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<WinPeLoadedMediaConfig>(code, message);
}
