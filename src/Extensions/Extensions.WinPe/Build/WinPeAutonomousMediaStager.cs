using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Extensions.WinPe.Agent;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Prepara (staging) a pasta completa da mídia WinPE autônoma: estrutura UEFI e BIOS do ADK como estão,
/// <c>sources\boot.wim</c>, <c>WinProvision\WinPE\winpe-config.json</c>, <c>WinProvision\WinPE\winpe-manifest.json</c>,
/// <c>WinProvision\Unattend\autounattend.xml</c>, <c>WinProvision\App\</c>, <c>$OEM$</c>, <c>$WinPEDriver$</c>, <c>$WinPEPackage$</c> e imagem local opcional
/// (<c>.esd</c>, <c>.wim</c> ou sequência <c>.swm</c>).
/// </summary>
/// <remarks>
/// Nunca apaga pastas que não criou: recusa qualquer pasta de saída não vazia que não contenha
/// o marcador <see cref="MediaMarkerFileName"/>.
/// </remarks>
public sealed class WinPeAutonomousMediaStager : IWinPeAutonomousMediaStager
{
    public const string MediaMarkerFileName = ".winprovision-media-staging";
    public const string BootFilesListFileName = ".winprovision-boot-files";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly IWinPeBuildFileSystem _fileSystem;
    private readonly TimeProvider _timeProvider;

    public WinPeAutonomousMediaStager(
        IWinPeBuildFileSystem? fileSystem = null,
        TimeProvider? timeProvider = null)
    {
        _fileSystem = fileSystem ?? RealWinPeBuildFileSystem.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<OperationResult<WinPeAutonomousMediaStageResult>> StageAsync(
        WinPeAutonomousMediaStageRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Environment);
        ArgumentNullException.ThrowIfNull(request.Config);

        cancellationToken.ThrowIfCancellationRequested();

        // 1. Validar ADK e pasta Media (UEFI + BIOS).
        var env = request.Environment;
        if (!env.IsReady || string.IsNullOrWhiteSpace(env.KitsRoot))
            return Fail(OperationErrorCode.ProviderUnavailable, env.Message ?? "O ambiente Windows ADK / WinPE não está pronto.");

        var adkMediaDir = Path.Combine(
            env.KitsRoot,
            "Assessment and Deployment Kit",
            "Windows Preinstallation Environment",
            "amd64",
            "Media");

        if (!_fileSystem.DirectoryExists(adkMediaDir))
            return Fail(OperationErrorCode.ProviderUnavailable, $"Pasta Media do ADK não encontrada em '{adkMediaDir}'.");

        var uefiBootFile = Path.Combine(adkMediaDir, "EFI", "Boot", "bootx64.efi");
        if (!_fileSystem.FileExists(uefiBootFile))
            return Fail(OperationErrorCode.ProviderUnavailable, $"Estrutura de boot UEFI incompleta no ADK ('{uefiBootFile}' ausente).");

        // 2. Validar configuração e boot.wim.
        var validation = WinPeConfigValidator.Validate(request.Config);
        if (!validation.IsValid)
        {
            var summary = string.Join("; ", validation.Errors.Select(e => $"[{e.Code}] {e.Message}"));
            return Fail(OperationErrorCode.InvalidArgument, $"Configuração WinPE inválida: {summary}");
        }

        if (string.IsNullOrWhiteSpace(request.BootWimPath)
            || !Path.IsPathFullyQualified(request.BootWimPath)
            || !_fileSystem.FileExists(request.BootWimPath))
        {
            return Fail(OperationErrorCode.PackageNotFound, $"Arquivo boot.wim não encontrado em '{request.BootWimPath}'.");
        }

        if (string.IsNullOrWhiteSpace(request.OutputDirectory) || !Path.IsPathFullyQualified(request.OutputDirectory))
            return Fail(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto para a pasta de saída da mídia.");

        var outputDir = NormalizeDirectoryPath(request.OutputDirectory);
        if (IsDriveRoot(outputDir))
            return Fail(OperationErrorCode.InvalidArgument, $"A pasta de saída não pode ser a raiz de uma unidade ('{outputDir}').");

        // 3. Validar arquivo de resposta (se habilitado).
        byte[]? answerBytes = null;
        if (request.Config.AnswerFile.Mode != WinPeAnswerFileMode.None)
        {
            var answerLoad = await LoadAndValidateAnswerFileAsync(request, cancellationToken).ConfigureAwait(false);
            if (!answerLoad.IsSuccess || answerLoad.Value is null)
                return Fail(answerLoad.ErrorCode, answerLoad.Message!);

            answerBytes = answerLoad.Value;
        }

        // 4. Validar imagem local (obrigatória no modo LocalMedia/IncludeOfficialEsd, opcional no modo DownloadEsd).
        IReadOnlyList<string> localImageParts = [];
        var isIncludeOfficial = request.Config.Image.Source == WinPeImageSource.IncludeOfficialEsd;
        if (request.Config.Image.Source is WinPeImageSource.LocalMedia or WinPeImageSource.IncludeOfficialEsd
            && string.IsNullOrWhiteSpace(request.LocalImageSourcePath))
        {
            return Fail(
                OperationErrorCode.InvalidArgument,
                isIncludeOfficial
                    ? "O modo de imagem oficial incluída exige o caminho do arquivo .esd já baixado."
                    : "O modo de imagem local exige informar o caminho do arquivo .esd, .wim ou .swm.");
        }

        if (!string.IsNullOrWhiteSpace(request.LocalImageSourcePath))
        {
            var localValidation = ResolveLocalImageParts(request.LocalImageSourcePath);
            if (!localValidation.IsSuccess || localValidation.Value is null)
                return Fail(localValidation.ErrorCode, localValidation.Message!);

            localImageParts = localValidation.Value;

            if (!isIncludeOfficial)
            {
                var namingValidation = WinPeLocalImageNaming.Validate(
                    request.Config.Image.Local,
                    localImageParts[0]);
                if (!namingValidation.IsSuccess)
                    return Fail(namingValidation.ErrorCode, namingValidation.Message!);

                var expectedSha256 = request.Config.Image.Local.ExpectedSha256;
                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    var actualSha256 = await _fileSystem
                        .ComputeSha256HexAsync(localImageParts[0], cancellationToken)
                        .ConfigureAwait(false);
                    if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return Fail(
                            OperationErrorCode.HashMismatch,
                            $"O SHA-256 da imagem local '{localImageParts[0]}' não confere (esperado {expectedSha256.ToLowerInvariant()}, obtido {actualSha256}).");
                    }
                }
            }
            else if (!localImageParts[0].EndsWith(".esd", StringComparison.OrdinalIgnoreCase))
            {
                return Fail(OperationErrorCode.InvalidArgument, "A imagem oficial incluída na mídia deve ser um arquivo .esd.");
            }
        }

        // 5. Validar pastas opcionais informadas.
        if (request.Config.Oem.Enabled
            && !string.IsNullOrWhiteSpace(request.OemSourceDirectory)
            && !_fileSystem.DirectoryExists(request.OemSourceDirectory))
        {
            return Fail(OperationErrorCode.InvalidArgument, $"Pasta '$OEM$' de origem não encontrada: '{request.OemSourceDirectory}'.");
        }

        if (!string.IsNullOrWhiteSpace(request.DriversSourceDirectory)
            && !_fileSystem.DirectoryExists(request.DriversSourceDirectory))
        {
            return Fail(OperationErrorCode.InvalidArgument, $"Pasta de drivers de origem não encontrada: '{request.DriversSourceDirectory}'.");
        }

        if (!string.IsNullOrWhiteSpace(request.PackagesSourceDirectory)
            && !_fileSystem.DirectoryExists(request.PackagesSourceDirectory))
        {
            return Fail(OperationErrorCode.InvalidArgument, $"Pasta de pacotes MSU de origem não encontrada: '{request.PackagesSourceDirectory}'.");
        }

        if (!string.IsNullOrWhiteSpace(request.BootstrapSourceDirectory))
        {
            if (!_fileSystem.DirectoryExists(request.BootstrapSourceDirectory))
                return Fail(OperationErrorCode.InvalidArgument, $"Pasta de bootstrap WinProvision de origem não encontrada: '{request.BootstrapSourceDirectory}'.");

            if (WinPeAppFolder.RequireInstaller(request.BootstrapSourceDirectory, _fileSystem) is { IsSuccess: false } noInstaller)
                return Fail(noInstaller.ErrorCode, noInstaller.Message!);
        }

        // 6. Segurança da pasta de saída: nunca seguir reparse point e nunca apagar pasta que não criamos.
        if (_fileSystem.IsReparsePoint(outputDir))
        {
            return Fail(
                OperationErrorCode.InvalidArgument,
                $"A pasta de saída '{outputDir}' é uma junção ou link simbólico (reparse point) e foi recusada por segurança.");
        }

        if (_fileSystem.FileExists(outputDir))
            return Fail(OperationErrorCode.InvalidArgument, $"O destino '{outputDir}' já existe como arquivo.");

        var markerPath = Path.Combine(outputDir, MediaMarkerFileName);
        if (_fileSystem.DirectoryExists(outputDir))
        {
            if (!_fileSystem.IsDirectoryEmpty(outputDir))
            {
                if (!_fileSystem.FileExists(markerPath))
                {
                    return Fail(
                        OperationErrorCode.InvalidArgument,
                        $"A pasta de saída '{outputDir}' não está vazia e não possui o marcador do WinProvision ('{MediaMarkerFileName}'). Nenhuma pasta externa será apagada ou alterada.");
                }

                // Pasta de staging criada anteriormente por nós: limpa apenas o conteúdo interno.
                ClearOwnedDirectoryContents(outputDir);
            }
        }
        else
        {
            _fileSystem.CreateDirectory(outputDir);
        }

        await _fileSystem.WriteAllTextAsync(markerPath, "WinProvision WinPE Media Staging\n", Utf8NoBom, cancellationToken)
            .ConfigureAwait(false);

        var warnings = validation.Warnings.Select(w => $"[{w.Code}] {w.Message}").ToList();

        // 7. Copiar estrutura UEFI e arquivos BIOS do ADK como estão e registrar o boot set.
        progress?.Report(new OperationProgress("media.adk", 10, "Copiando arquivos de boot UEFI e BIOS do ADK..."));
        var bootRelativeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await CopyDirectoryContentsAsync(
            adkMediaDir,
            outputDir,
            recordedRelativePaths: bootRelativeFiles,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // 8. Copiar sources\boot.wim e gravar a lista explícita do boot set na raiz do staging.
        progress?.Report(new OperationProgress("media.bootwim", 30, "Copiando sources\\boot.wim..."));
        var targetBootWim = Path.Combine(outputDir, "sources", "boot.wim");
        await _fileSystem.CopyFileAsync(request.BootWimPath, targetBootWim, overwrite: true, cancellationToken).ConfigureAwait(false);
        bootRelativeFiles.Add("sources/boot.wim");

        var bootFilesListPath = Path.Combine(outputDir, BootFilesListFileName);
        var bootFilesContent = string.Join('\n', bootRelativeFiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)) + "\n";
        await _fileSystem.WriteAllTextAsync(bootFilesListPath, bootFilesContent, Utf8NoBom, cancellationToken)
            .ConfigureAwait(false);

        // 9. Gravar arquivo de resposta (se habilitado) e atualizar SHA-256 na configuração.
        var effectiveConfig = request.Config;
        string? targetAnswerPath = null;
        if (answerBytes is not null)
        {
            progress?.Report(new OperationProgress("media.unattend", 45, "Gravando arquivo de resposta..."));
            targetAnswerPath = ResolveSafeSubpath(outputDir, request.Config.AnswerFile.RelativePath);
            if (targetAnswerPath is null)
                return Fail(OperationErrorCode.InvalidArgument, $"Caminho de arquivo de resposta inseguro: '{request.Config.AnswerFile.RelativePath}'.");

            await _fileSystem.WriteAllBytesAsync(targetAnswerPath, answerBytes, cancellationToken).ConfigureAwait(false);
            var answerSha256 = await _fileSystem.ComputeSha256HexAsync(targetAnswerPath, cancellationToken).ConfigureAwait(false);
            effectiveConfig = effectiveConfig with
            {
                AnswerFile = effectiveConfig.AnswerFile with { Sha256 = answerSha256 },
            };
        }

        // 10. Copiar $OEM$, $WinPEDriver$, $WinPEPackage$ e bootstrap WinProvision\.
        progress?.Report(new OperationProgress("media.extras", 55, "Copiando $OEM$, drivers, pacotes e arquivos de bootstrap..."));

        if (request.Config.Oem.Enabled && !string.IsNullOrWhiteSpace(request.OemSourceDirectory))
        {
            var targetOem = ResolveSafeSubpath(outputDir, request.Config.Oem.RelativePath);
            if (targetOem is null)
                return Fail(OperationErrorCode.InvalidArgument, $"Caminho '$OEM$' inseguro: '{request.Config.Oem.RelativePath}'.");

            await CopyDirectoryContentsAsync(request.OemSourceDirectory, targetOem, warnings: warnings, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(request.DriversSourceDirectory) && !string.IsNullOrWhiteSpace(request.Config.Drivers.RelativePath))
        {
            var targetDrivers = ResolveSafeSubpath(outputDir, request.Config.Drivers.RelativePath);
            if (targetDrivers is null)
                return Fail(OperationErrorCode.InvalidArgument, $"Caminho de drivers inseguro: '{request.Config.Drivers.RelativePath}'.");

            await CopyDirectoryContentsAsync(request.DriversSourceDirectory, targetDrivers, warnings: warnings, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(request.PackagesSourceDirectory) && !string.IsNullOrWhiteSpace(request.Config.Packages.MsuRelativePath))
        {
            var targetPackages = ResolveSafeSubpath(outputDir, request.Config.Packages.MsuRelativePath);
            if (targetPackages is null)
                return Fail(OperationErrorCode.InvalidArgument, $"Caminho de pacotes MSU inseguro: '{request.Config.Packages.MsuRelativePath}'.");

            await CopyDirectoryContentsAsync(request.PackagesSourceDirectory, targetPackages, warnings: warnings, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var winProvisionDir = Path.Combine(outputDir, ProvisioningMediaLayout.RootFolder);
        var winPeDir = Path.Combine(outputDir, ProvisioningMediaLayout.WinPeRelativeFolder);
        var appDir = Path.Combine(outputDir, ProvisioningMediaLayout.AppRelativeFolder);
        _fileSystem.CreateDirectory(winPeDir);

        if (!string.IsNullOrWhiteSpace(request.BootstrapSourceDirectory))
        {
            _fileSystem.CreateDirectory(appDir);
            await CopyDirectoryContentsAsync(
                request.BootstrapSourceDirectory,
                appDir,
                skipFileNames: [WinPeAutonomousConfig.DefaultFileName, WinPeManifest.DefaultFileName],
                warnings: warnings,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        // 11. Copiar imagem local opcional (.esd, .wim ou sequência .swm) — sempre fora do boot.wim.
        var copiedLocalImages = new List<string>();
        if (localImageParts.Count > 0)
        {
            progress?.Report(new OperationProgress("media.image", 70, "Copiando imagem do Windows para a mídia..."));
            var targetSearchDir = isIncludeOfficial
                ? "sources"
                : request.Config.Image.Local.SearchDirs is { Count: > 0 }
                    ? request.Config.Image.Local.SearchDirs[0]
                    : "sources";
            var targetImageDir = ResolveSafeSubpath(outputDir, targetSearchDir);
            if (targetImageDir is null)
                return Fail(OperationErrorCode.InvalidArgument, $"Diretório de imagem local inseguro: '{targetSearchDir}'.");

            _fileSystem.CreateDirectory(targetImageDir);

            if (localImageParts.Count == 1 && !localImageParts[0].EndsWith(".swm", StringComparison.OrdinalIgnoreCase))
            {
                var sourceFile = localImageParts[0];
                var extension = Path.GetExtension(sourceFile);
                var targetFileName = isIncludeOfficial
                    ? "install.esd"
                    : !string.IsNullOrWhiteSpace(request.Config.Image.Local.FileName)
                        ? request.Config.Image.Local.FileName
                        : $"install{extension.ToLowerInvariant()}";
                var destination = Path.Combine(targetImageDir, targetFileName);
                await _fileSystem.CopyFileAsync(sourceFile, destination, overwrite: true, cancellationToken).ConfigureAwait(false);
                copiedLocalImages.Add(destination);

                // Para imagem oficial incluída, confere o hash do arquivo que DE FATO foi gravado na mídia (sem TOCTOU)
                // e normaliza o winpe-config.json da mídia para LocalMedia resolvido por EditionId (nunca índice fixo).
                if (isIncludeOfficial)
                {
                    progress?.Report(new OperationProgress("media.image.verify", 80, "Conferindo integridade da imagem gravada na mídia..."));
                    var stagedSha256 = await _fileSystem.ComputeSha256HexAsync(destination, cancellationToken).ConfigureAwait(false);
                    var expectedHash = request.OfficialImageExpectedHash;
                    if (!string.IsNullOrWhiteSpace(expectedHash))
                    {
                        var hashMatches = expectedHash.Length == 64
                            ? string.Equals(stagedSha256, expectedHash, StringComparison.OrdinalIgnoreCase)
                            : await WindowsImageCacheService.VerifyHashAsync(destination, expectedHash, cancellationToken).ConfigureAwait(false);
                        if (!hashMatches)
                        {
                            TryDeleteFile(destination);
                            return Fail(
                                OperationErrorCode.HashMismatch,
                                "A imagem oficial gravada na mídia não confere com o hash do catálogo e foi removida.");
                        }
                    }

                    effectiveConfig = effectiveConfig with
                    {
                        Image = effectiveConfig.Image with
                        {
                            Source = WinPeImageSource.LocalMedia,
                            Local = new WinPeLocalImageConfig
                            {
                                FileName = "install.esd",
                                SearchDirs = ["sources"],
                                EditionId = effectiveConfig.Image.Download.EditionId,
                                EditionIndex = null,
                                ExpectedSha256 = stagedSha256,
                            },
                        },
                    };
                }
            }
            else
            {
                var baseName = !string.IsNullOrWhiteSpace(request.Config.Image.Local.FileName)
                    ? Path.GetFileNameWithoutExtension(request.Config.Image.Local.FileName)
                    : "install";

                for (var i = 0; i < localImageParts.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var targetFileName = i == 0 ? $"{baseName}.swm" : $"{baseName}{i + 1}.swm";
                    var destination = Path.Combine(targetImageDir, targetFileName);
                    await _fileSystem.CopyFileAsync(localImageParts[i], destination, overwrite: true, cancellationToken).ConfigureAwait(false);
                    copiedLocalImages.Add(destination);
                }
            }
        }

        // 12. Gravar WinProvision\WinPE\winpe-config.json e snapshot de windows-releases.json.
        progress?.Report(new OperationProgress("media.config", 88, $"Gravando {ProvisioningMediaLayout.WinPeConfigRelativePath}..."));
        var configPath = Path.Combine(winPeDir, WinPeAutonomousConfig.DefaultFileName);
        var configJson = WinPeConfigSerializer.SerializeConfig(effectiveConfig);
        await _fileSystem.WriteAllTextAsync(configPath, configJson, Utf8NoBom, cancellationToken).ConfigureAwait(false);

        var releasesJson = !string.IsNullOrWhiteSpace(request.WindowsReleasesCatalogJson)
            && WindowsReleaseCatalog.TryParseAndValidate(request.WindowsReleasesCatalogJson).IsSuccess
            ? request.WindowsReleasesCatalogJson
            : WindowsReleaseCatalog.GetEmbeddedJson();
        var releasesPath = Path.Combine(winPeDir, ProvisioningMediaLayout.WinPeWindowsReleasesFileName);
        await _fileSystem.WriteAllTextAsync(releasesPath, releasesJson, Utf8NoBom, cancellationToken).ConfigureAwait(false);

        // 13. Gerar e gravar WinProvision\WinPE\winpe-manifest.json com SHA-256 de todos os arquivos protegidos.
        progress?.Report(new OperationProgress("media.manifest", 95, $"Gerando {ProvisioningMediaLayout.WinPeManifestRelativePath}..."));
        var manifestPath = Path.Combine(winPeDir, WinPeManifest.DefaultFileName);
        var manifestEntries = await BuildManifestEntriesAsync(
            outputDir,
            winProvisionDir,
            manifestPath,
            targetAnswerPath,
            cancellationToken).ConfigureAwait(false);

        var manifest = new WinPeManifest(
            SchemaVersion: WinPeManifest.CurrentSchemaVersion,
            MediaId: effectiveConfig.MediaId,
            GeneratedAtUtc: _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
            ConfigFile: ProvisioningMediaLayout.WinPeConfigRelativePath.Replace('\\', '/'),
            Files: manifestEntries);

        var manifestJson = WinPeConfigSerializer.SerializeManifest(manifest);
        await _fileSystem.WriteAllTextAsync(manifestPath, manifestJson, Utf8NoBom, cancellationToken).ConfigureAwait(false);

        progress?.Report(new OperationProgress("media.done", 100, "Mídia WinPE preparada com sucesso."));
        return OperationResults.Ok(new WinPeAutonomousMediaStageResult(
            OutputDirectory: outputDir,
            BootWimPath: targetBootWim,
            ConfigPath: configPath,
            ManifestPath: manifestPath,
            AnswerFilePath: targetAnswerPath,
            CopiedLocalImagePaths: copiedLocalImages,
            Warnings: warnings));
    }

    private async Task<OperationResult<byte[]>> LoadAndValidateAnswerFileAsync(
        WinPeAutonomousMediaStageRequest request,
        CancellationToken cancellationToken)
    {
        byte[] bytes;
        if (!request.AnswerFileContent.IsEmpty)
        {
            bytes = request.AnswerFileContent.ToArray();
        }
        else if (!string.IsNullOrWhiteSpace(request.AnswerFileSourcePath))
        {
            if (!Path.IsPathFullyQualified(request.AnswerFileSourcePath)
                || !_fileSystem.FileExists(request.AnswerFileSourcePath))
            {
                return OperationResults.Fail<byte[]>(
                    OperationErrorCode.PackageNotFound,
                    $"Arquivo de resposta não encontrado em '{request.AnswerFileSourcePath}'.");
            }

            bytes = await _fileSystem.ReadAllBytesAsync(request.AnswerFileSourcePath, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return OperationResults.Fail<byte[]>(
                OperationErrorCode.InvalidArgument,
                "Informe o conteúdo ou o caminho do arquivo de resposta (autounattend.xml).");
        }

        if (bytes.Length == 0 || bytes.Length > WinPeConfigLoader.MaxAnswerFileBytes)
        {
            return OperationResults.Fail<byte[]>(
                OperationErrorCode.InvalidArgument,
                "O arquivo de resposta está vazio ou excede o limite de 5 MB.");
        }

        try
        {
            var xmlText = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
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
                return OperationResults.Fail<byte[]>(
                    OperationErrorCode.InvalidArgument,
                    "O arquivo de resposta contém comandos no pass 'windowsPE', o que causaria execução dupla no WinPE autônomo.");
            }
        }
        catch (XmlException ex)
        {
            return OperationResults.Fail<byte[]>(
                OperationErrorCode.InvalidArgument,
                $"Arquivo de resposta XML inválido: {ex.Message}");
        }

        return OperationResults.Ok(bytes);
    }

    private OperationResult<IReadOnlyList<string>> ResolveLocalImageParts(string rawImagePath)
    {
        if (!Path.IsPathFullyQualified(rawImagePath) || !_fileSystem.FileExists(rawImagePath))
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.PackageNotFound,
                $"Imagem local não encontrada em '{rawImagePath}'.");
        }

        var fullPath = Path.GetFullPath(rawImagePath);
        var isEsd = fullPath.EndsWith(".esd", StringComparison.OrdinalIgnoreCase);
        var isWim = fullPath.EndsWith(".wim", StringComparison.OrdinalIgnoreCase);
        var isSwm = fullPath.EndsWith(".swm", StringComparison.OrdinalIgnoreCase);

        if (!isEsd && !isWim && !isSwm)
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                $"Extensão de imagem local não suportada: '{Path.GetFileName(fullPath)}'. Use .esd, .wim ou .swm.");
        }

        if (_fileSystem.GetFileLength(fullPath) <= 0)
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                $"A imagem local '{fullPath}' está vazia.");
        }

        if (!isSwm)
            return OperationResults.Ok<IReadOnlyList<string>>([fullPath]);

        var directory = Path.GetDirectoryName(fullPath)!;
        var baseName = Path.GetFileNameWithoutExtension(fullPath);
        var filesInDir = _fileSystem.EnumerateFiles(directory, recursive: false);
        var numbered = new SortedDictionary<int, string>();

        foreach (var file in filesInDir)
        {
            var fileName = Path.GetFileName(file);
            if (!TryParseSwmPartNumber(fileName, baseName, out var partNumber, out var isInvalid))
                continue;

            if (isInvalid || partNumber < 2)
            {
                return OperationResults.Fail<IReadOnlyList<string>>(
                    OperationErrorCode.InvalidArgument,
                    $"Parte .swm inválida encontrada para '{fullPath}': '{fileName}'.");
            }

            numbered[partNumber] = Path.GetFullPath(file);
        }

        if (numbered.Count == 0)
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                $"Sequência .swm incompleta para '{fullPath}': falta '{baseName}2.swm'.");
        }

        var maxPart = numbered.Keys.Max();
        var parts = new List<string>(maxPart) { fullPath };
        for (var i = 2; i <= maxPart; i++)
        {
            if (!numbered.TryGetValue(i, out var partPath) || _fileSystem.GetFileLength(partPath) <= 0)
            {
                return OperationResults.Fail<IReadOnlyList<string>>(
                    OperationErrorCode.InvalidArgument,
                    $"Sequência .swm incompleta para '{fullPath}': falta ou está vazia a parte '{baseName}{i}.swm'.");
            }

            parts.Add(partPath);
        }

        return OperationResults.Ok<IReadOnlyList<string>>(parts);
    }

    private async Task<IReadOnlyList<WinPeManifestFileEntry>> BuildManifestEntriesAsync(
        string outputDir,
        string winProvisionDir,
        string manifestPath,
        string? answerFilePath,
        CancellationToken cancellationToken)
    {
        var filesToHash = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in _fileSystem.EnumerateFiles(winProvisionDir, recursive: true))
        {
            var full = Path.GetFullPath(file);
            if (string.Equals(full, manifestPath, StringComparison.OrdinalIgnoreCase))
                continue;

            filesToHash.Add(full);
        }

        if (!string.IsNullOrWhiteSpace(answerFilePath))
            filesToHash.Add(Path.GetFullPath(answerFilePath));

        var entries = new List<WinPeManifestFileEntry>(filesToHash.Count);
        foreach (var fullPath in filesToHash.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(outputDir, fullPath).Replace('\\', '/');
            var size = _fileSystem.GetFileLength(fullPath);
            var sha256 = await _fileSystem.ComputeSha256HexAsync(fullPath, cancellationToken).ConfigureAwait(false);
            entries.Add(new WinPeManifestFileEntry(relative, size, sha256));
        }

        return entries;
    }

    private async Task CopyDirectoryContentsAsync(
        string sourceDirectory,
        string destinationDirectory,
        IReadOnlyCollection<string>? skipFileNames = null,
        ISet<string>? recordedRelativePaths = null,
        IList<string>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        var fullSource = NormalizeDirectoryPath(sourceDirectory);
        if (_fileSystem.IsReparsePoint(fullSource))
        {
            warnings?.Add($"Pasta de origem ignorada por ser junção ou link simbólico: '{fullSource}'.");
            return;
        }

        _fileSystem.CreateDirectory(destinationDirectory);

        var pendingDirs = new Queue<string>();
        pendingDirs.Enqueue(fullSource);

        while (pendingDirs.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = pendingDirs.Dequeue();

            foreach (var file in _fileSystem.EnumerateFiles(currentDir, recursive: false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_fileSystem.IsReparsePoint(file))
                {
                    warnings?.Add($"Link simbólico de arquivo ignorado ao copiar: '{file}'.");
                    continue;
                }

                var relative = Path.GetRelativePath(fullSource, file);
                if (skipFileNames is not null
                    && !relative.Contains(Path.DirectorySeparatorChar)
                    && !relative.Contains(Path.AltDirectorySeparatorChar)
                    && skipFileNames.Contains(relative, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var target = Path.Combine(destinationDirectory, relative);
                await _fileSystem.CopyFileAsync(file, target, overwrite: true, cancellationToken).ConfigureAwait(false);
                recordedRelativePaths?.Add(relative.Replace('\\', '/'));
            }

            foreach (var subDir in _fileSystem.EnumerateDirectories(currentDir))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_fileSystem.IsReparsePoint(subDir))
                {
                    warnings?.Add($"Junção ou link simbólico de diretório ignorado ao copiar: '{subDir}'.");
                    continue;
                }

                pendingDirs.Enqueue(subDir);
            }
        }
    }

    private void ClearOwnedDirectoryContents(string ownedDirectory)
    {
        if (_fileSystem.IsReparsePoint(ownedDirectory))
            throw new IOException($"A pasta '{ownedDirectory}' é um reparse point e não pode ser limpa recursivamente.");

        foreach (var file in _fileSystem.EnumerateFiles(ownedDirectory, recursive: false))
        {
            if (string.Equals(Path.GetFileName(file), MediaMarkerFileName, StringComparison.OrdinalIgnoreCase))
                continue;

            TryDeleteFile(file);
        }

        foreach (var dir in _fileSystem.EnumerateDirectories(ownedDirectory))
        {
            // Em junções/symlinks, remove apenas o link (recursive: false), nunca o diretório alvo.
            var isLink = _fileSystem.IsReparsePoint(dir);
            _fileSystem.DeleteDirectory(dir, recursive: !isLink);
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            _fileSystem.DeleteFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível remover '{path}': {ex.Message}");
        }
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

    private static string? ResolveSafeSubpath(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            return null;

        var normalizedRoot = NormalizeDirectoryPath(rootDir) + Path.DirectorySeparatorChar;
        var combined = Path.GetFullPath(Path.Combine(rootDir, relativePath.Replace('/', '\\')));
        return combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) ? combined : null;
    }

    private static string NormalizeDirectoryPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsDriveRoot(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return false;

        return string.Equals(
            Path.TrimEndingDirectorySeparator(fullPath),
            Path.TrimEndingDirectorySeparator(root),
            StringComparison.OrdinalIgnoreCase);
    }

    private static OperationResult<WinPeAutonomousMediaStageResult> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<WinPeAutonomousMediaStageResult>(code, message);
}
