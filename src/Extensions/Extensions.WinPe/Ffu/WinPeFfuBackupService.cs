using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Disk;

using OperationStatus = WinProvision.Contracts.Operations.OperationStatus;

namespace WinProvision.Extensions.WinPe.Ffu;

/// <summary>
/// Executa o backup FFU do disco do Windows antes de qualquer alteração em partições,
/// seguindo as restrições oficiais do DISM (apenas GPT, sem BitLocker, sem VSS, destino fora do disco
/// capturado e de discos a formatar, sistema de arquivos com suporte a arquivos grandes — nunca FAT32).
/// </summary>
public sealed partial class WinPeFfuBackupService : IWinPeFfuBackupService
{
    public const long ExtraSafetyMarginBytes = 512L * 1024L * 1024L;
    public const double UncompressedSafetyFactor = 1.05;
    public const double CompressedUsedSafetyFactor = 1.10;
    public const string DefaultImageName = "WinProvision-OS-Backup";

    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromHours(4);
    private static readonly TimeSpan NetUseTimeout = TimeSpan.FromSeconds(45);
    private static readonly SearchValues<char> InvalidMetadataChars = SearchValues.Create("\"\r\n\0");
    private static readonly SearchValues<char> InvalidRelativePathChars = SearchValues.Create(":*?\"<>|");
    private static readonly SearchValues<char> InvalidUncSegmentChars = SearchValues.Create(":*?\"<>|");

    private readonly IProcessRunner _processRunner;
    private readonly IWinPeFfuEnvironmentProbe _probe;
    private readonly IWinPeFfuFileSystem _fileSystem;
    private readonly TimeProvider _timeProvider;
    private readonly string _dismPath;
    private readonly string _netExePath;

    public WinPeFfuBackupService(
        IProcessRunner processRunner,
        IWinPeFfuEnvironmentProbe? probe = null,
        IWinPeFfuFileSystem? fileSystem = null,
        TimeProvider? timeProvider = null,
        string? dismPath = null,
        string? netExePath = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _probe = probe ?? new WinPeFfuEnvironmentProbe(_processRunner);
        _fileSystem = fileSystem ?? RealWinPeFfuFileSystem.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _dismPath = string.IsNullOrWhiteSpace(dismPath)
            ? Path.Combine(Environment.SystemDirectory, "dism.exe")
            : dismPath;
        _netExePath = string.IsNullOrWhiteSpace(netExePath)
            ? Path.Combine(Environment.SystemDirectory, "net.exe")
            : netExePath;
    }

    public async Task<OperationResult<WinPeFfuBackupResult>> CaptureAsync(
        WinPeFfuBackupRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Config);
        ArgumentNullException.ThrowIfNull(request.Snapshot);
        ArgumentNullException.ThrowIfNull(request.DiskPlan);
        ArgumentNullException.ThrowIfNull(request.Config.Ffu);

        var ffu = request.Config.Ffu;
        var warnings = new List<string>();

        // 1. Opcional pela configuração: desativado prossegue sem tocar em nada.
        if (!ffu.Enabled)
        {
            return OperationResults.Ok(new WinPeFfuBackupResult(
                Outcome: WinPeFfuBackupOutcome.SkippedDisabled,
                BackupCreated: false,
                ShouldProceedWithoutBackup: true,
                OutputFilePaths: [],
                Warnings: warnings),
                "Backup FFU desativado na configuração.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Validar configuração de FFU e parâmetros de comando antes de qualquer chamada externa.
        var configCheck = ValidateFfuConfiguration(ffu, request.ImageName, request.ImageDescription);
        if (!configCheck.IsSuccess)
            return HandleFailure(configCheck.ErrorCode, configCheck.Message!, null, warnings, ffu);

        var osDisk = request.DiskPlan.OsDisk;
        if (osDisk is null || osDisk.DiskNumber < 0 || osDisk.SizeBytes <= 0)
        {
            return HandleFailure(
                OperationErrorCode.InvalidArgument,
                "Disco do Windows inválido no plano de seleção para backup FFU.",
                null,
                warnings,
                ffu);
        }

        // 3. Disco do Windows sem partições: não há sistema a capturar; avisa e prossegue.
        if (osDisk.PartitionCount == 0 || osDisk.PartitionStyle == WinPeDiskPartitionStyle.Raw)
        {
            var emptyWarning = $"Disco do Windows (Disco {osDisk.DiskNumber}) não possui partições; captura FFU ignorada.";
            warnings.Add(emptyWarning);
            return OperationResults.Ok(new WinPeFfuBackupResult(
                Outcome: WinPeFfuBackupOutcome.SkippedEmptyDisk,
                BackupCreated: false,
                ShouldProceedWithoutBackup: true,
                OutputFilePaths: [],
                Warnings: warnings),
                emptyWarning);
        }

        // 4. Documentação oficial do DISM: FFU exige disco GPT (MBR não é suportado).
        if (osDisk.PartitionStyle != WinPeDiskPartitionStyle.Gpt)
        {
            var styleReason = osDisk.PartitionStyle == WinPeDiskPartitionStyle.Mbr
                ? $"Backup FFU recusado: o Disco {osDisk.DiskNumber} usa tabela de partições MBR (o DISM /Capture-Ffu suporta apenas discos GPT)."
                : $"Backup FFU recusado: o Disco {osDisk.DiskNumber} possui estilo de partição '{osDisk.PartitionStyle}' (o DISM /Capture-Ffu exige GPT).";
            return HandleFailure(OperationErrorCode.NotSupported, styleReason, null, warnings, ffu);
        }

        progress?.Report(new OperationProgress("ffu.validate", 0, "Verificando pré-condições de backup FFU..."));

        // 5. Inspecionar bloqueadores no disco de origem: BitLocker e VSS.
        var sourceInspection = await _probe.InspectSourceDiskAsync(osDisk, cancellationToken).ConfigureAwait(false);
        if (!sourceInspection.IsSuccess || sourceInspection.Value is null)
        {
            return HandleFailure(
                sourceInspection.ErrorCode,
                sourceInspection.Message ?? $"Falha ao verificar pré-condições do Disco {osDisk.DiskNumber} para backup FFU.",
                sourceInspection.NativeExitCode,
                warnings,
                ffu);
        }

        var guard = sourceInspection.Value;
        if (guard.HasBitLocker)
        {
            var detail = string.IsNullOrWhiteSpace(guard.BitLockerDetail) ? string.Empty : $" ({guard.BitLockerDetail})";
            return HandleFailure(
                OperationErrorCode.NotSupported,
                $"Backup FFU recusado: BitLocker/criptografia detectada no Disco {osDisk.DiskNumber}{detail}. O DISM /Capture-Ffu não suporta volumes criptografados.",
                null,
                warnings,
                ffu);
        }

        if (guard.HasActiveVss)
        {
            var detail = string.IsNullOrWhiteSpace(guard.VssDetail) ? string.Empty : $" ({guard.VssDetail})";
            return HandleFailure(
                OperationErrorCode.NotSupported,
                $"Backup FFU recusado: VSS/cópias de sombra ativas detectadas no Disco {osDisk.DiskNumber}{detail}. O DISM /Capture-Ffu não suporta VSS ativo.",
                null,
                warnings,
                ffu);
        }

        // 6. Resolver e proteger destino (nunca no disco capturado, nunca em disco a formatar, nunca em X:).
        var destinationResolution = ResolveDestination(request);
        if (!destinationResolution.IsSuccess || destinationResolution.Value is null)
            return HandleFailure(destinationResolution.ErrorCode, destinationResolution.Message!, null, warnings, ffu);

        var dest = destinationResolution.Value;
        var shareConnected = false;
        string? partialPath = null;

        try
        {
            // Conectar compartilhamento SMB somente quando necessário e desconectar no finally.
            if (dest.IsNetworkShare && dest.ShareRoot is not null
                && (!string.IsNullOrEmpty(ffu.Destination.Username) || !string.IsNullOrEmpty(ffu.Destination.Password)))
            {
                var connect = await ConnectNetworkShareAsync(
                    dest.ShareRoot,
                    ffu.Destination.Username,
                    ffu.Destination.Password,
                    cancellationToken).ConfigureAwait(false);
                if (!connect.IsSuccess)
                    return HandleFailure(connect.ErrorCode, connect.Message!, connect.NativeExitCode, warnings, ffu);

                shareConnected = true;
            }

            // 7. Conferir sistema de arquivos (nunca FAT32) e espaço livre com folga no destino.
            var destInspection = await _probe.InspectDestinationAsync(
                dest.OutputDirectory,
                dest.IsNetworkShare,
                cancellationToken).ConfigureAwait(false);
            if (!destInspection.IsSuccess || destInspection.Value is null)
            {
                return HandleFailure(
                    destInspection.ErrorCode,
                    destInspection.Message ?? $"Falha ao inspecionar o destino '{dest.OutputDirectory}' para backup FFU.",
                    destInspection.NativeExitCode,
                    warnings,
                    ffu);
            }

            var volumeInfo = destInspection.Value;
            var fsCheck = ValidateDestinationVolume(volumeInfo);
            if (!fsCheck.IsSuccess)
                return HandleFailure(fsCheck.ErrorCode, fsCheck.Message!, null, warnings, ffu);

            var requiredBytes = CalculateRequiredSpaceBytes(
                osDisk.SizeBytes,
                guard.EstimatedUsedBytes,
                ffu.Compress,
                ffu.SplitSizeMb);

            if (!volumeInfo.AvailableFreeBytes.HasValue)
            {
                return HandleFailure(
                    OperationErrorCode.InvalidArgument,
                    $"Backup FFU recusado: não foi possível confirmar o espaço livre no destino '{volumeInfo.RootPath}'.",
                    null,
                    warnings,
                    ffu);
            }

            if (volumeInfo.AvailableFreeBytes.Value < requiredBytes)
            {
                return HandleFailure(
                    OperationErrorCode.InvalidArgument,
                    $"Backup FFU recusado: espaço livre insuficiente em '{volumeInfo.RootPath}' " +
                    $"(disponível: {FormatGiB(volumeInfo.AvailableFreeBytes.Value)}, necessário com folga: {FormatGiB(requiredBytes)}).",
                    null,
                    warnings,
                    ffu);
            }

            if (ffu.Compress == WinPeFfuCompression.Default
                && guard.EstimatedUsedBytes is > 0
                && volumeInfo.AvailableFreeBytes.Value < osDisk.SizeBytes)
            {
                warnings.Add(
                    $"Espaço livre em '{volumeInfo.RootPath}' ({FormatGiB(volumeInfo.AvailableFreeBytes.Value)}) " +
                    $"é menor que o tamanho bruto do Disco {osDisk.DiskNumber} ({FormatGiB(osDisk.SizeBytes)}), " +
                    "mas atende à estimativa de espaço usado com folga para compressão padrão.");
            }

            // 8. Preparar caminhos e argumentos validados do DISM.
            var timestamp = _timeProvider.GetUtcNow().UtcDateTime;
            var baseName = $"backup-disk{osDisk.DiskNumber}-{timestamp:yyyyMMdd-HHmmss}";
            var finalFfuPath = Path.Combine(dest.OutputDirectory, baseName + ".ffu");
            partialPath = finalFfuPath + ".partial";

            var safeName = string.IsNullOrWhiteSpace(request.ImageName)
                ? DefaultImageName
                : request.ImageName.Trim();
            var safeDescription = string.IsNullOrWhiteSpace(request.ImageDescription)
                ? $"WinProvision FFU backup Disk {osDisk.DiskNumber} ({timestamp:yyyy-MM-ddTHH:mm:ssZ})"
                : request.ImageDescription.Trim();

            var captureArgs = BuildCaptureArguments(
                partialPath,
                osDisk.DiskNumber,
                safeName,
                safeDescription,
                ffu.Compress);
            if (!captureArgs.IsSuccess || captureArgs.Value is null)
                return HandleFailure(captureArgs.ErrorCode, captureArgs.Message!, null, warnings, ffu);

            cancellationToken.ThrowIfCancellationRequested();

            _fileSystem.CreateDirectory(dest.OutputDirectory);
            if (_fileSystem.FileExists(partialPath))
                _fileSystem.DeleteFile(partialPath);

            // 9. Capturar via dism /Capture-Ffu em arquivo .partial, lendo progresso da saída.
            progress?.Report(new OperationProgress("ffu.capture", 0, $"Capturando backup FFU do Disco {osDisk.DiskNumber}..."));
            double? lastReportedPercent = null;
            var captureRun = await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _dismPath,
                    Arguments: captureArgs.Value,
                    Timeout: CaptureTimeout,
                    OnStandardOutput: line => ReportDismProgress("ffu.capture", line, ref lastReportedPercent, progress),
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            if (captureRun.TimedOut)
            {
                TryDeleteFile(partialPath);
                return HandleFailure(OperationErrorCode.Timeout, "DISM /Capture-Ffu excedeu o tempo limite.", null, warnings, ffu);
            }

            if (captureRun.ExitCode != 0)
            {
                TryDeleteFile(partialPath);
                var detail = ExtractProcessError(captureRun);
                return HandleFailure(
                    OperationErrorCode.ProcessNonZeroExit,
                    $"DISM /Capture-Ffu falhou com código {captureRun.ExitCode}: {detail}",
                    captureRun.ExitCode,
                    warnings,
                    ffu);
            }

            // 10. Conferir existência e tamanho do .partial antes de renomear para o arquivo final.
            if (!_fileSystem.FileExists(partialPath))
            {
                return HandleFailure(
                    OperationErrorCode.Unknown,
                    $"DISM /Capture-Ffu retornou 0, mas o arquivo temporário '{partialPath}' não foi encontrado.",
                    null,
                    warnings,
                    ffu);
            }

            var partialLength = _fileSystem.GetFileLength(partialPath);
            if (partialLength <= 0)
            {
                TryDeleteFile(partialPath);
                return HandleFailure(
                    OperationErrorCode.Unknown,
                    $"DISM /Capture-Ffu gerou um arquivo vazio (0 bytes) em '{partialPath}'.",
                    null,
                    warnings,
                    ffu);
            }

            _fileSystem.MoveFile(partialPath, finalFfuPath, overwrite: false);
            partialPath = null; // Renomeado com sucesso.

            IReadOnlyList<string> outputFiles = [finalFfuPath];

            // 11. Dividir em .sfu se configurado (já validado que Compress == None).
            if (ffu.SplitSizeMb is { } splitSizeMb)
            {
                var splitResult = await SplitFfuAsync(
                    dest.OutputDirectory,
                    baseName,
                    finalFfuPath,
                    splitSizeMb,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                if (!splitResult.IsSuccess || splitResult.Value is null)
                    return HandleFailure(splitResult.ErrorCode, splitResult.Message!, splitResult.NativeExitCode, warnings, ffu);

                outputFiles = splitResult.Value;
                TryDeleteFile(finalFfuPath);
            }

            // 12. Calcular SHA-256 (se habilitado) e gravar .sha256 + backup-manifest.json (NativeAOT).
            var manifestFiles = new List<WinPeFfuBackupFileEntry>(outputFiles.Count);
            var sha256Lines = new StringBuilder();
            long totalCapturedBytes = 0;

            for (var i = 0; i < outputFiles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var filePath = outputFiles[i];
                var fileSize = _fileSystem.GetFileLength(filePath);
                if (fileSize <= 0)
                {
                    return HandleFailure(
                        OperationErrorCode.Unknown,
                        $"Arquivo de backup '{filePath}' está vazio após a conclusão.",
                        null,
                        warnings,
                        ffu);
                }

                totalCapturedBytes += fileSize;
                string? sha256 = null;
                var fileName = Path.GetFileName(filePath);

                if (ffu.VerifySha256)
                {
                    var pct = (int)((i * 100.0) / outputFiles.Count);
                    progress?.Report(new OperationProgress("ffu.verify", pct, $"Calculando SHA-256 de '{fileName}'..."));
                    sha256 = (await _fileSystem.ComputeSha256HexAsync(filePath, cancellationToken).ConfigureAwait(false))
                        .ToLowerInvariant();
                    sha256Lines.Append(sha256).Append(" *").Append(fileName).Append('\n');
                }

                manifestFiles.Add(new WinPeFfuBackupFileEntry(fileName, fileSize, sha256));
            }

            string? sha256FilePath = null;
            if (ffu.VerifySha256)
            {
                sha256FilePath = Path.Combine(dest.OutputDirectory, baseName + ".sha256");
                _fileSystem.WriteAllText(sha256FilePath, sha256Lines.ToString());
            }

            var manifest = new WinPeFfuBackupManifest
            {
                SchemaVersion = WinPeFfuBackupManifest.CurrentSchemaVersion,
                CapturedAtUtc = timestamp.ToString("O", CultureInfo.InvariantCulture),
                MediaId = request.Config.MediaId,
                SourceDiskNumber = osDisk.DiskNumber,
                SourceDiskModel = osDisk.Model,
                SourceDiskSerial = osDisk.SerialNumber,
                SourceDiskSizeBytes = osDisk.SizeBytes,
                Compression = ffu.Compress,
                SplitSizeMb = ffu.SplitSizeMb,
                Files = manifestFiles,
            };

            var manifestPath = Path.Combine(dest.OutputDirectory, WinPeFfuBackupManifest.DefaultFileName);
            _fileSystem.WriteAllText(manifestPath, WinPeConfigSerializer.SerializeFfuBackupManifest(manifest));

            progress?.Report(new OperationProgress("ffu.done", 100, "Backup FFU concluído e verificado."));

            return OperationResults.Ok(new WinPeFfuBackupResult(
                Outcome: WinPeFfuBackupOutcome.Captured,
                BackupCreated: true,
                ShouldProceedWithoutBackup: false,
                OutputFilePaths: outputFiles,
                Warnings: warnings,
                OutputDirectory: dest.OutputDirectory,
                PrimaryImagePath: outputFiles[0],
                Sha256FilePath: sha256FilePath,
                ManifestPath: manifestPath,
                Manifest: manifest,
                CapturedBytes: totalCapturedBytes),
                $"Backup FFU do Disco {osDisk.DiskNumber} concluído em '{outputFiles[0]}'.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (partialPath is not null)
                TryDeleteFile(partialPath);
            return OperationResults.Cancelled<WinPeFfuBackupResult>("Backup FFU cancelado.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (partialPath is not null)
                TryDeleteFile(partialPath);
            return HandleFailure(
                OperationErrorCode.Unknown,
                $"Erro de E/S durante o backup FFU: {ex.Message}",
                null,
                warnings,
                ffu);
        }
        finally
        {
            if (shareConnected && dest.ShareRoot is not null)
                await DisconnectNetworkShareAsync(dest.ShareRoot).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Calcula o espaço livre mínimo exigido no destino (com folga conservadora de 5% ou 10% + 512 MiB).
    /// Quando <paramref name="splitSizeMb"/> está ativo, dobra a reserva para comportar o <c>.ffu</c> e as partes <c>.sfu</c>.
    /// </summary>
    public static long CalculateRequiredSpaceBytes(
        long diskSizeBytes,
        long? estimatedUsedBytes,
        WinPeFfuCompression compression,
        int? splitSizeMb)
    {
        if (diskSizeBytes <= 0)
            return ExtraSafetyMarginBytes;

        long baseRequired;
        if (compression == WinPeFfuCompression.Default && estimatedUsedBytes is > 0)
        {
            var scaled = (long)Math.Ceiling(estimatedUsedBytes.Value * CompressedUsedSafetyFactor);
            baseRequired = SaturatingAdd(scaled, ExtraSafetyMarginBytes);
        }
        else
        {
            var scaled = (long)Math.Ceiling(diskSizeBytes * UncompressedSafetyFactor);
            baseRequired = SaturatingAdd(scaled, ExtraSafetyMarginBytes);
        }

        if (splitSizeMb.HasValue)
            return SaturatingAdd(baseRequired, baseRequired);

        return baseRequired;
    }

    /// <summary>Extrai o percentual de progresso reportado na saída padrão do DISM.</summary>
    public static bool TryParseDismProgress(string? line, out double percent)
    {
        percent = 0;
        if (string.IsNullOrWhiteSpace(line))
            return false;

        var match = DismPercentagePattern().Match(line);
        if (!match.Success)
            return false;

        if (!double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
            return false;

        percent = Math.Clamp(parsed, 0.0, 100.0);
        return true;
    }

    private OperationResult ValidateFfuConfiguration(
        WinPeFfuConfig ffu,
        string? imageName,
        string? imageDescription)
    {
        if (!Enum.IsDefined(ffu.Compress))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Modo de compressão do FFU inválido.");

        if (ffu.SplitSizeMb is { } splitSize)
        {
            if (splitSize < 1)
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O tamanho de divisão do FFU deve ser maior ou igual a 1 MB.");

            if (ffu.Compress != WinPeFfuCompression.None)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    "Dividir o backup FFU (splitSizeMb) exige compressão igual a 'None' (limitação do DISM /Split-Ffu).");
            }
        }

        if (ffu.Destination is null || !Enum.IsDefined(ffu.Destination.Mode))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Destino do backup FFU inválido.");

        if (HasControlOrLineBreak(ffu.Destination.Username) || HasControlOrLineBreak(ffu.Destination.Password))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                "Credenciais do destino FFU contêm caracteres de controle ou quebras de linha não permitidos.");
        }

        if (imageName is not null && imageName.AsSpan().ContainsAny(InvalidMetadataChars))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Nome da imagem FFU contém caracteres não permitidos.");

        if (imageDescription is not null && imageDescription.AsSpan().ContainsAny(InvalidMetadataChars))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Descrição da imagem FFU contém caracteres não permitidos.");

        if (!WinPeCommandPath.IsSafe(_dismPath))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Caminho do executável DISM inválido.");

        return OperationResult.Ok();
    }

    private static OperationResult<ResolvedDestination> ResolveDestination(WinPeFfuBackupRequest request)
    {
        var dest = request.Config.Ffu.Destination;
        var osDiskNumber = request.DiskPlan.OsDisk.DiskNumber;
        var wipeDiskNumbers = request.DiskPlan.DisksToWipe.Select(d => d.DiskNumber).ToHashSet();
        wipeDiskNumbers.Add(osDiskNumber);

        if (dest.Mode == WinPeFfuDestinationMode.ExternalDrive)
        {
            if (string.IsNullOrWhiteSpace(dest.RelativePath) || !IsSafeRelativePath(dest.RelativePath))
            {
                return OperationResults.Fail<ResolvedDestination>(
                    OperationErrorCode.InvalidArgument,
                    $"Caminho relativo de destino FFU inválido ou inseguro: '{dest.RelativePath}'.");
            }

            var root = WinPeDiskSelector.NormalizeVolumeRoot(request.ExternalDestinationRoot);
            if (root is null)
            {
                return OperationResults.Fail<ResolvedDestination>(
                    OperationErrorCode.InvalidArgument,
                    "Informe um volume externo local válido para o destino do backup FFU.");
            }

            if (root.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
            {
                return OperationResults.Fail<ResolvedDestination>(
                    OperationErrorCode.InvalidArgument,
                    "Backup FFU recusado: o RAMDisk 'X:\\' não pode ser usado como destino.");
            }

            // Resolver os discos físicos subjacentes ao volume de destino a partir do snapshot.
            var destinationDiskNumbers = FindVolumeDiskNumbers(root, request.Snapshot);
            if (destinationDiskNumbers.Count == 0)
            {
                return OperationResults.Fail<ResolvedDestination>(
                    OperationErrorCode.InvalidArgument,
                    $"Backup FFU recusado: não foi possível identificar o disco físico do volume de destino '{root}' no inventário.");
            }

            if (destinationDiskNumbers.Contains(osDiskNumber))
            {
                return OperationResults.Fail<ResolvedDestination>(
                    OperationErrorCode.InvalidArgument,
                    $"Backup FFU recusado: o destino '{root}' reside no próprio disco capturado (Disco {osDiskNumber}).");
            }

            var overlappingWipe = destinationDiskNumbers.Where(wipeDiskNumbers.Contains).OrderBy(n => n).ToList();
            if (overlappingWipe.Count > 0)
            {
                return OperationResults.Fail<ResolvedDestination>(
                    OperationErrorCode.InvalidArgument,
                    $"Backup FFU recusado: o destino '{root}' reside em disco que será formatado (Disco {string.Join(", ", overlappingWipe)}).");
            }

            var combined = Path.GetFullPath(Path.Combine(root, dest.RelativePath));
            if (!combined.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResults.Fail<ResolvedDestination>(
                    OperationErrorCode.InvalidArgument,
                    "Backup FFU recusado: o caminho relativo de destino escapa da raiz do volume externo.");
            }

            return OperationResults.Ok(new ResolvedDestination(combined, IsNetworkShare: false, ShareRoot: null));
        }

        if (dest.Mode == WinPeFfuDestinationMode.NetworkShare)
        {
            if (string.IsNullOrWhiteSpace(dest.UncPath) || !TryParseSafeUnc(dest.UncPath, out var shareRoot))
            {
                return OperationResults.Fail<ResolvedDestination>(
                    OperationErrorCode.InvalidArgument,
                    $"Caminho UNC inválido para destino FFU: '{dest.UncPath}'.");
            }

            var outputDir = dest.UncPath.TrimEnd('\\', '/');
            if (!string.IsNullOrWhiteSpace(dest.RelativePath))
            {
                if (!IsSafeRelativePath(dest.RelativePath))
                {
                    return OperationResults.Fail<ResolvedDestination>(
                        OperationErrorCode.InvalidArgument,
                        $"Caminho relativo inseguro no destino SMB do FFU: '{dest.RelativePath}'.");
                }

                outputDir = Path.Combine(outputDir, dest.RelativePath);
            }

            return OperationResults.Ok(new ResolvedDestination(outputDir, IsNetworkShare: true, ShareRoot: shareRoot));
        }

        return OperationResults.Fail<ResolvedDestination>(
            OperationErrorCode.InvalidArgument,
            $"Modo de destino FFU não suportado: '{dest.Mode}'.");
    }

    private static OperationResult ValidateDestinationVolume(WinPeFfuDestinationVolumeInfo volume)
    {
        if (volume.IsReadOnly)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Backup FFU recusado: o volume de destino '{volume.RootPath}' é somente leitura.");
        }

        var fs = volume.FileSystem?.Trim().ToUpperInvariant();
        if (fs is "FAT32" or "FAT" or "FAT16" or "FAT12" or "CDFS" or "UDF")
        {
            return OperationResult.Fail(
                OperationErrorCode.NotSupported,
                $"Backup FFU recusado: o sistema de arquivos '{volume.FileSystem}' em '{volume.RootPath}' não aceita arquivos grandes (FAT32 não é permitido). Use NTFS ou exFAT.");
        }

        if (volume.IsNetworkShare)
        {
            if (!string.IsNullOrEmpty(fs) && fs is not ("NTFS" or "EXFAT" or "REFS" or "SMB" or "CIFS"))
            {
                return OperationResult.Fail(
                    OperationErrorCode.NotSupported,
                    $"Backup FFU recusado: sistema de arquivos '{volume.FileSystem}' não suportado no compartilhamento '{volume.RootPath}'.");
            }

            return OperationResult.Ok();
        }

        if (fs is not ("NTFS" or "EXFAT" or "REFS"))
        {
            return OperationResult.Fail(
                OperationErrorCode.NotSupported,
                $"Backup FFU recusado: o destino '{volume.RootPath}' usa sistema de arquivos '{volume.FileSystem ?? "desconhecido"}'; exige NTFS, exFAT ou ReFS.");
        }

        return OperationResult.Ok();
    }

    private static OperationResult<IReadOnlyList<string>> BuildCaptureArguments(
        string partialImagePath,
        int diskNumber,
        string imageName,
        string imageDescription,
        WinPeFfuCompression compression)
    {
        if (diskNumber < 0)
            return OperationResults.Fail<IReadOnlyList<string>>(OperationErrorCode.InvalidArgument, "Número do disco físico inválido.");

        if (!IsSafeDismArgumentValue(partialImagePath)
            || !IsSafeDismArgumentValue(imageName)
            || !IsSafeDismArgumentValue(imageDescription))
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                "Argumentos inválidos detectados antes de invocar o DISM /Capture-Ffu.");
        }

        var compressValue = compression switch
        {
            WinPeFfuCompression.Default => "default",
            WinPeFfuCompression.None => "none",
            _ => null,
        };

        if (compressValue is null)
            return OperationResults.Fail<IReadOnlyList<string>>(OperationErrorCode.InvalidArgument, "Compressão FFU inválida.");

        IReadOnlyList<string> args =
        [
            "/English",
            "/Capture-Ffu",
            $"/ImageFile:{partialImagePath}",
            $@"/CaptureDrive:\\.\PhysicalDrive{diskNumber}",
            $"/Name:{imageName}",
            $"/Description:{imageDescription}",
            $"/Compress:{compressValue}",
        ];

        return OperationResults.Ok(args);
    }

    private async Task<OperationResult<IReadOnlyList<string>>> SplitFfuAsync(
        string outputDirectory,
        string baseName,
        string sourceFfuPath,
        int splitSizeMb,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sfuPath = Path.Combine(outputDirectory, baseName + ".sfu");
        if (!IsSafeDismArgumentValue(sourceFfuPath) || !IsSafeDismArgumentValue(sfuPath))
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                "Caminho inválido detectado antes de invocar o DISM /Split-Ffu.");
        }

        IReadOnlyList<string> args =
        [
            "/English",
            "/Split-Ffu",
            $"/ImageFile:{sourceFfuPath}",
            $"/SFUFile:{sfuPath}",
            $"/FileSize:{splitSizeMb.ToString(CultureInfo.InvariantCulture)}",
        ];

        progress?.Report(new OperationProgress("ffu.split", 0, $"Dividindo imagem FFU em partes de {splitSizeMb} MB..."));
        double? lastReportedPercent = null;
        var run = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: _dismPath,
                Arguments: args,
                Timeout: CaptureTimeout,
                OnStandardOutput: line => ReportDismProgress("ffu.split", line, ref lastReportedPercent, progress),
                CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);

        if (run.TimedOut)
            return OperationResults.Fail<IReadOnlyList<string>>(OperationErrorCode.Timeout, "DISM /Split-Ffu excedeu o tempo limite.");

        if (run.ExitCode != 0)
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.ProcessNonZeroExit,
                $"DISM /Split-Ffu falhou com código {run.ExitCode}: {ExtractProcessError(run)}",
                run.ExitCode);
        }

        var parts = _fileSystem.EnumerateFiles(outputDirectory, baseName + "*.sfu")
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (parts.Count == 0)
        {
            return OperationResults.Fail<IReadOnlyList<string>>(
                OperationErrorCode.Unknown,
                $"DISM /Split-Ffu retornou 0, mas nenhum arquivo '{baseName}*.sfu' foi encontrado.");
        }

        foreach (var part in parts)
        {
            if (!_fileSystem.FileExists(part) || _fileSystem.GetFileLength(part) <= 0)
            {
                return OperationResults.Fail<IReadOnlyList<string>>(
                    OperationErrorCode.Unknown,
                    $"Parte dividida '{part}' está ausente ou vazia após DISM /Split-Ffu.");
            }
        }

        return OperationResults.Ok<IReadOnlyList<string>>(parts);
    }

    private async Task<OperationResult> ConnectNetworkShareAsync(
        string shareRoot,
        string? username,
        string? password,
        CancellationToken cancellationToken)
    {
        var args = new List<string> { "use", shareRoot };
        if (!string.IsNullOrEmpty(password))
            args.Add(password);
        if (!string.IsNullOrEmpty(username))
            args.Add($"/user:{username}");
        args.Add("/persistent:no");

        var run = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: _netExePath,
                Arguments: args,
                Timeout: NetUseTimeout,
                CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);

        if (run.TimedOut)
            return OperationResult.Fail(OperationErrorCode.Timeout, $"Tempo limite excedido ao conectar ao compartilhamento '{shareRoot}'.");

        if (run.ExitCode != 0)
        {
            var detail = SanitizeMessage(ExtractProcessError(run), password);
            return OperationResult.Fail(
                OperationErrorCode.NetworkUnavailable,
                $"Falha ao conectar ao compartilhamento '{shareRoot}' (código {run.ExitCode}): {detail}",
                run.ExitCode);
        }

        return OperationResult.Ok();
    }

    private async Task DisconnectNetworkShareAsync(string shareRoot)
    {
        try
        {
            await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _netExePath,
                    Arguments: ["use", shareRoot, "/delete", "/y"],
                    Timeout: NetUseTimeout,
                    CloseStandardInput: true),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn($"Não foi possível desconectar compartilhamento SMB '{shareRoot}': {ex.Message}");
        }
    }

    private static OperationResult<WinPeFfuBackupResult> HandleFailure(
        OperationErrorCode errorCode,
        string message,
        int? nativeExitCode,
        List<string> warnings,
        WinPeFfuConfig ffuConfig)
    {
        var sanitized = SanitizeMessage(message, ffuConfig.Destination?.Password);

        if (ffuConfig.AbortOnFailure)
        {
            return new OperationResult<WinPeFfuBackupResult>(
                OperationStatus.Failed,
                new WinPeFfuBackupResult(
                    Outcome: WinPeFfuBackupOutcome.Aborted,
                    BackupCreated: false,
                    ShouldProceedWithoutBackup: false,
                    OutputFilePaths: [],
                    Warnings: warnings,
                    FailureReason: sanitized),
                errorCode,
                sanitized,
                nativeExitCode);
        }

        warnings.Add($"Backup FFU não realizado (abortOnFailure=false); prosseguindo sem backup: {sanitized}");
        return OperationResults.Ok(new WinPeFfuBackupResult(
            Outcome: WinPeFfuBackupOutcome.SkippedAfterFailure,
            BackupCreated: false,
            ShouldProceedWithoutBackup: true,
            OutputFilePaths: [],
            Warnings: warnings,
            FailureReason: sanitized),
            sanitized);
    }

    private static HashSet<int> FindVolumeDiskNumbers(string normalizedRoot, WinPeDiskProbeSnapshot snapshot)
    {
        var disks = new HashSet<int>();
        foreach (var volume in snapshot.Volumes)
        {
            if (string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(volume.RootPath), normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var n in volume.DiskNumbers)
                    disks.Add(n);
            }
        }

        foreach (var disk in snapshot.Disks)
        {
            foreach (var volRoot in disk.VolumeRoots)
            {
                if (string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(volRoot), normalizedRoot, StringComparison.OrdinalIgnoreCase))
                    disks.Add(disk.DiskNumber);
            }
        }

        return disks;
    }

    private static void ReportDismProgress(
        string stage,
        string line,
        ref double? lastReportedPercent,
        IProgress<OperationProgress>? progress)
    {
        if (progress is null || !TryParseDismProgress(line, out var percent))
            return;

        if (lastReportedPercent.HasValue && Math.Abs(lastReportedPercent.Value - percent) < 0.05)
            return;

        lastReportedPercent = percent;
        progress.Report(new OperationProgress(stage, percent, line.Trim()));
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (_fileSystem.FileExists(path))
                _fileSystem.DeleteFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível remover arquivo temporário '{path}': {ex.Message}");
        }
    }

    private static bool IsSafeDismArgumentValue(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && !value.Any(char.IsControl)
        && !value.Contains('"');

    private static bool HasControlOrLineBreak(string? value) =>
        value is not null && value.Any(c => char.IsControl(c) || c is '\r' or '\n');

    private static bool IsSafeRelativePath(string path)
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

    private static bool TryParseSafeUnc(string path, out string shareRoot)
    {
        shareRoot = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || path.Trim() != path || path.Length < 5)
            return false;

        if (!path.StartsWith(@"\\", StringComparison.Ordinal)
            || path[2] is '?' or '.' or '\\' or '/'
            || path.Any(char.IsControl))
        {
            return false;
        }

        var segments = path[2..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || segments[0].Any(char.IsWhiteSpace))
            return false;

        foreach (var segment in segments)
        {
            if (segment is "." or ".."
                || segment.AsSpan().ContainsAny(InvalidUncSegmentChars)
                || segment.EndsWith('.')
                || segment.EndsWith(' '))
            {
                return false;
            }
        }

        shareRoot = $@"\\{segments[0]}\{segments[1]}";
        return true;
    }

    private static string ExtractProcessError(ProcessRunResult run)
    {
        var raw = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
        return string.IsNullOrWhiteSpace(raw) ? "sem detalhes na saída do processo." : raw.Trim();
    }

    private static string SanitizeMessage(string? message, string? secret)
    {
        if (string.IsNullOrEmpty(message))
            return string.Empty;

        var result = LogSanitizer.Sanitize(message);
        if (!string.IsNullOrEmpty(secret))
            result = result.Replace(secret, LogSanitizer.Redacted, StringComparison.Ordinal);

        return result;
    }

    private static long SaturatingAdd(long a, long b)
    {
        if (a > long.MaxValue - b)
            return long.MaxValue;
        return a + b;
    }

    private static string FormatGiB(long bytes) =>
        $"{(bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture)} GiB";

    [GeneratedRegex(@"(\d{1,3}(?:\.\d+)?)\s*%")]
    private static partial Regex DismPercentagePattern();

    private sealed record ResolvedDestination(
        string OutputDirectory,
        bool IsNetworkShare,
        string? ShareRoot);
}

/// <summary>Implementação real de <see cref="IWinPeFfuFileSystem"/> para uso em runtime no WinPE.</summary>
public sealed class RealWinPeFfuFileSystem : IWinPeFfuFileSystem
{
    public static RealWinPeFfuFileSystem Instance { get; } = new();

    public bool DirectoryExists(string path) => Directory.Exists(path);
    public bool FileExists(string path) => File.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public long GetFileLength(string path) => new FileInfo(path).Length;

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) =>
        File.Move(sourcePath, destinationPath, overwrite);

    public void DeleteFile(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    public IReadOnlyList<string> EnumerateFiles(string directoryPath, string searchPattern) =>
        Directory.Exists(directoryPath)
            ? Directory.EnumerateFiles(directoryPath, searchPattern, SearchOption.TopDirectoryOnly).ToList()
            : [];

    public void WriteAllText(string path, string content)
    {
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public async Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>
/// Sonda real de pré-condições FFU no WinPE usando <see cref="IProcessRunner"/> (<c>manage-bde.exe</c> e
/// <c>vssadmin.exe</c>) e <see cref="DriveInfo"/>. Os parsers de texto são puros e testáveis sem subprocessos.
/// </summary>
public sealed partial class WinPeFfuEnvironmentProbe : IWinPeFfuEnvironmentProbe
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    private readonly IProcessRunner _processRunner;
    private readonly string _manageBdePath;
    private readonly string _vssAdminPath;

    public WinPeFfuEnvironmentProbe(
        IProcessRunner processRunner,
        string? manageBdePath = null,
        string? vssAdminPath = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _manageBdePath = string.IsNullOrWhiteSpace(manageBdePath)
            ? Path.Combine(Environment.SystemDirectory, "manage-bde.exe")
            : manageBdePath;
        _vssAdminPath = string.IsNullOrWhiteSpace(vssAdminPath)
            ? Path.Combine(Environment.SystemDirectory, "vssadmin.exe")
            : vssAdminPath;
    }

    public async Task<OperationResult<WinPeFfuDiskGuardStatus>> InspectSourceDiskAsync(
        WinPeDiskInfo osDisk,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(osDisk);

        var hasBitLocker = false;
        string? bitLockerDetail = null;
        long totalUsedBytes = 0;
        var hasAnyUsedInfo = false;

        foreach (var rawRoot in osDisk.VolumeRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
            if (root is null || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
                continue;

            var volumeLetterArg = root[..2]; // Ex.: "C:"
            var bdeRun = await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _manageBdePath,
                    Arguments: ["-status", volumeLetterArg],
                    Timeout: ProbeTimeout,
                    CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);

            if (!bdeRun.TimedOut && bdeRun.ExitCode == 0 && IsBitLockerActiveFromManageBdeOutput(bdeRun.StandardOutput))
            {
                hasBitLocker = true;
                bitLockerDetail = $"volume {volumeLetterArg} protegido por BitLocker";
            }

            try
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.TotalSize >= drive.AvailableFreeSpace)
                {
                    totalUsedBytes += drive.TotalSize - drive.AvailableFreeSpace;
                    hasAnyUsedInfo = true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        var hasVss = false;
        string? vssDetail = null;
        var vssRun = await _processRunner.RunAsync(
            new ProcessRunOptions(
                FileName: _vssAdminPath,
                Arguments: ["list", "shadows"],
                Timeout: ProbeTimeout,
                CloseStandardInput: true),
            cancellationToken).ConfigureAwait(false);

        if (!vssRun.TimedOut && HasActiveVssFromVssAdminOutput(vssRun.StandardOutput, vssRun.ExitCode))
        {
            hasVss = true;
            vssDetail = "cópias de sombra VSS encontradas";
        }

        return OperationResults.Ok(new WinPeFfuDiskGuardStatus(
            HasBitLocker: hasBitLocker,
            HasActiveVss: hasVss,
            EstimatedUsedBytes: hasAnyUsedInfo ? totalUsedBytes : null,
            BitLockerDetail: bitLockerDetail,
            VssDetail: vssDetail));
    }

    public Task<OperationResult<WinPeFfuDestinationVolumeInfo>> InspectDestinationAsync(
        string destinationPath,
        bool isNetworkShare,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return Task.FromResult(OperationResults.Fail<WinPeFfuDestinationVolumeInfo>(
                OperationErrorCode.InvalidArgument,
                "Caminho de destino do backup FFU vazio."));
        }

        if (isNetworkShare)
        {
            long? freeBytes = TryGetFreeBytesAvailable(destinationPath, out var available)
                ? available
                : null;
            return Task.FromResult(OperationResults.Ok(new WinPeFfuDestinationVolumeInfo(
                RootPath: destinationPath,
                FileSystem: "SMB",
                AvailableFreeBytes: freeBytes,
                IsNetworkShare: true)));
        }

        var root = WinPeDiskSelector.NormalizeVolumeRoot(destinationPath);
        if (root is null)
        {
            return Task.FromResult(OperationResults.Fail<WinPeFfuDestinationVolumeInfo>(
                OperationErrorCode.InvalidArgument,
                $"Não foi possível determinar o volume local de '{destinationPath}'."));
        }

        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return Task.FromResult(OperationResults.Fail<WinPeFfuDestinationVolumeInfo>(
                    OperationErrorCode.InvalidArgument,
                    $"O volume de destino '{root}' não está pronto."));
            }

            return Task.FromResult(OperationResults.Ok(new WinPeFfuDestinationVolumeInfo(
                RootPath: root,
                FileSystem: drive.DriveFormat,
                AvailableFreeBytes: drive.AvailableFreeSpace,
                IsNetworkShare: false)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Task.FromResult(OperationResults.Fail<WinPeFfuDestinationVolumeInfo>(
                OperationErrorCode.Unknown,
                $"Falha ao consultar o volume de destino '{root}': {ex.Message}"));
        }
    }

    /// <summary>Analisa saída de <c>manage-bde -status</c> (en-US ou pt-BR) para detectar BitLocker ativo.</summary>
    public static bool IsBitLockerActiveFromManageBdeOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return false;

        if (output.Contains("Protection On", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Proteção Ativada", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Fully Encrypted", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Totalmente Criptografado", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Used Space Only Encrypted", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Encryption In Progress", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Criptografia em Andamento", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Lock Status:          Locked", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Status do Bloqueio:   Bloqueado", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var match = ManageBdePercentPattern().Match(output);
        if (match.Success
            && double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var pct)
            && pct > 0.0)
        {
            return true;
        }

        return false;
    }

    /// <summary>Analisa saída de <c>vssadmin list shadows</c> para detectar cópias de sombra VSS ativas.</summary>
    public static bool HasActiveVssFromVssAdminOutput(string? output, int exitCode)
    {
        if (exitCode != 0 || string.IsNullOrWhiteSpace(output))
            return false;

        if (output.Contains("No items found that satisfy the query", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Nenhum item encontrado que satisfaça a consulta", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return output.Contains("Shadow Copy ID:", StringComparison.OrdinalIgnoreCase)
            || output.Contains("ID da Cópia de Sombra:", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Shadow Copy Volume:", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Volume de Cópia de Sombra:", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"(?:Percentage Encrypted|Porcentagem Criptografada)\s*:\s*(\d{1,3}(?:[.,]\d+)?)\s*%", RegexOptions.IgnoreCase)]
    private static partial Regex ManageBdePercentPattern();

    private static bool TryGetFreeBytesAvailable(string directoryPath, out long freeBytes)
    {
        freeBytes = 0;
        if (!OperatingSystem.IsWindows())
            return false;

        if (!GetDiskFreeSpaceExW(directoryPath, out var freeAvailable, out _, out _))
            return false;

        freeBytes = freeAvailable > long.MaxValue ? long.MaxValue : (long)freeAvailable;
        return true;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);
}
