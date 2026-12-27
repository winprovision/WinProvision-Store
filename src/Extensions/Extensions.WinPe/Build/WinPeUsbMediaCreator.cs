using System.Text;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Disk;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Cria um pendrive USB inicializável em UEFI com duas partições (FAT32 <c>WINPE</c> de 2048 MB para boot
/// e NTFS <c>WPDATA</c> para configuração, resposta, drivers, pacotes e imagens do Windows), aplicando
/// critérios restritivos de segurança antes de apagar qualquer disco e verificando tamanho e SHA-256 de cada arquivo.
/// </summary>
public sealed class WinPeUsbMediaCreator : IWinPeUsbMediaCreator
{
    public const int Fat32PartitionSizeMb = 2048;
    public const long Fat32PartitionSizeBytes = Fat32PartitionSizeMb * 1024L * 1024L;
    public const long Fat32OverheadMarginBytes = 64L * 1024L * 1024L;
    public const long Fat32UsableBytes = Fat32PartitionSizeBytes - Fat32OverheadMarginBytes;
    public const long Fat32MaxFileSizeBytes = 4L * 1024L * 1024L * 1024L;
    public const long NtfsOverheadMarginBytes = 128L * 1024L * 1024L;

    public const long MinDiskSizeBytes = 7_000_000_000L; // pendrives de 8 GB reportam um pouco menos
    public const long DefaultMaxDiskSizeBytes = 512L * 1024L * 1024L * 1024L;
    public const long AbsoluteMaxDiskSizeBytes = 2L * 1024L * 1024L * 1024L * 1024L;

    public const string Fat32VolumeLabel = "WINPE";
    public const string NtfsVolumeLabel = "WPDATA";

    private static readonly TimeSpan DiskpartTimeout = TimeSpan.FromMinutes(10);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly IProcessRunner _processRunner;
    private readonly IExecutionEnvironment _executionEnvironment;
    private readonly IWinPeDiskProbe _diskProbe;
    private readonly IWinPeBuildFileSystem _fileSystem;
    private readonly IWinPeUsbHostContext _hostContext;
    private readonly string _diskpartPath;

    public WinPeUsbMediaCreator(
        IProcessRunner processRunner,
        IExecutionEnvironment executionEnvironment,
        IWinPeDiskProbe diskProbe,
        IWinPeBuildFileSystem? fileSystem = null,
        IWinPeUsbHostContext? hostContext = null,
        string? diskpartPath = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _executionEnvironment = executionEnvironment ?? throw new ArgumentNullException(nameof(executionEnvironment));
        _diskProbe = diskProbe ?? throw new ArgumentNullException(nameof(diskProbe));
        _fileSystem = fileSystem ?? RealWinPeBuildFileSystem.Instance;
        _hostContext = hostContext ?? new RealWinPeUsbHostContext();
        _diskpartPath = string.IsNullOrWhiteSpace(diskpartPath)
            ? Path.Combine(Environment.SystemDirectory, "diskpart.exe")
            : diskpartPath;
    }

    public async Task<OperationResult<IReadOnlyList<WinPeUsbDiskCandidate>>> ListCandidatesAsync(
        bool allowLargeDisk = false,
        string? mediaDirectory = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var probe = await _diskProbe.ProbeAsync(cancellationToken).ConfigureAwait(false);
        if (!probe.IsSuccess || probe.Value is null)
        {
            return Fail<IReadOnlyList<WinPeUsbDiskCandidate>>(
                probe.ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : probe.ErrorCode,
                probe.Message ?? "Falha ao sondar discos físicos.");
        }

        var evaluated = EvaluateCandidates(probe.Value, allowLargeDisk, mediaDirectory);
        return OperationResults.Ok<IReadOnlyList<WinPeUsbDiskCandidate>>(evaluated.Candidates);
    }

    public async Task<OperationResult<WinPeUsbMediaCreationResult>> CreateAsync(
        WinPeUsbMediaCreationRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 1. Exige processo já elevado (mesmo padrão do WinPeBootImageBuilder).
        if (EnsureElevated<WinPeUsbMediaCreationResult>() is { } elevationError)
            return elevationError;

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Validação básica da requisição.
        if (!request.ConfirmErase)
        {
            return Fail<WinPeUsbMediaCreationResult>(
                OperationErrorCode.InvalidArgument,
                "Confirmação explícita obrigatória (ConfirmErase = true) antes de apagar o disco USB.");
        }

        if (request.DiskNumber < 0)
            return Fail<WinPeUsbMediaCreationResult>(OperationErrorCode.InvalidArgument, "Número de disco inválido.");

        if (request.ExpectedSizeBytes <= 0)
            return Fail<WinPeUsbMediaCreationResult>(OperationErrorCode.InvalidArgument, "Tamanho esperado do disco inválido.");

        if (string.IsNullOrWhiteSpace(request.MediaDirectory) || !Path.IsPathFullyQualified(request.MediaDirectory))
            return Fail<WinPeUsbMediaCreationResult>(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto para a pasta de staging da mídia.");

        var mediaDir = NormalizeDirectoryPath(request.MediaDirectory);
        if (IsDriveRoot(mediaDir))
            return Fail<WinPeUsbMediaCreationResult>(OperationErrorCode.InvalidArgument, $"A pasta de mídia não pode ser a raiz de uma unidade ('{mediaDir}').");

        // 3. Validar pasta de staging, boot set, arquivos obrigatórios e limites de tamanho ANTES de tocar no disco.
        progress?.Report(new OperationProgress("usb.validate", 5, "Validando pasta de staging e divisão dos arquivos..."));
        var planResult = await PrepareStagingPlanAsync(mediaDir, request.ExpectedSizeBytes, cancellationToken).ConfigureAwait(false);
        if (!planResult.IsSuccess || planResult.Value is null)
            return Fail<WinPeUsbMediaCreationResult>(planResult.ErrorCode, planResult.Message!);

        var stagingPlan = planResult.Value;

        // 4. Sondar novamente imediatamente antes do diskpart e exigir elegibilidade + identidade exata.
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new OperationProgress("usb.probe", 15, "Revalidando o disco USB antes de particionar..."));

        var preProbe = await _diskProbe.ProbeAsync(cancellationToken).ConfigureAwait(false);
        if (!preProbe.IsSuccess || preProbe.Value is null)
        {
            return Fail<WinPeUsbMediaCreationResult>(
                preProbe.ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : preProbe.ErrorCode,
                preProbe.Message ?? "Falha ao sondar discos antes do particionamento.");
        }

        var preSnapshot = preProbe.Value;
        var evaluation = EvaluateCandidates(preSnapshot, request.AllowLargeDisk, mediaDir);

        var matchingDisks = preSnapshot.Disks.Where(d => d.DiskNumber == request.DiskNumber).ToList();
        if (matchingDisks.Count == 0)
        {
            return Fail<WinPeUsbMediaCreationResult>(
                OperationErrorCode.InvalidArgument,
                $"Disco físico {request.DiskNumber} não encontrado na sondagem imediatamente anterior ao particionamento.");
        }

        if (matchingDisks.Count > 1)
        {
            return Fail<WinPeUsbMediaCreationResult>(
                OperationErrorCode.InvalidArgument,
                $"Inventário inconsistente: o disco físico {request.DiskNumber} apareceu mais de uma vez.");
        }

        var targetDisk = matchingDisks[0];
        var identityCheck = VerifyDiskIdentity(targetDisk, request);
        if (!identityCheck.IsSuccess)
            return Fail<WinPeUsbMediaCreationResult>(identityCheck.ErrorCode, identityCheck.Message!);

        var candidate = evaluation.Candidates.First(c => c.DiskNumber == request.DiskNumber);
        if (!candidate.IsEligible)
        {
            return Fail<WinPeUsbMediaCreationResult>(
                OperationErrorCode.InvalidArgument,
                $"Disco {request.DiskNumber} recusado por segurança: {candidate.RejectionReason}");
        }

        // 5. Escolher duas letras livres de verdade.
        var lettersResult = SelectTwoFreeDriveLetters(preSnapshot);
        if (!lettersResult.IsSuccess)
            return Fail<WinPeUsbMediaCreationResult>(lettersResult.ErrorCode, lettersResult.Message!);

        var (fat32Letter, ntfsLetter) = lettersResult.Value;
        var fat32Root = $"{fat32Letter}:\\";
        var ntfsRoot = $"{ntfsLetter}:\\";

        // 6. Executar diskpart /s <arquivo> sem CancellationToken e sem stdin.
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new OperationProgress("usb.partition", 25, $"Particionando Disco {request.DiskNumber} (FAT32 {fat32Root} + NTFS {ntfsRoot})..."));

        var script = BuildDiskpartScript(request.DiskNumber, fat32Letter, ntfsLetter);
        var diskpartResult = await RunDiskpartAsync(script, request.DiskNumber).ConfigureAwait(false);
        if (!diskpartResult.IsSuccess)
            return Fail<WinPeUsbMediaCreationResult>(diskpartResult.ErrorCode, diskpartResult.Message!, diskpartResult.NativeExitCode);

        // 7. Reler o disco após o diskpart e confirmar que as duas letras pertencem a partições do disco N.
        progress?.Report(new OperationProgress("usb.verify-layout", 40, "Verificando partições e letras atribuídas após o diskpart..."));
        var postProbe = await _diskProbe.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
        if (!postProbe.IsSuccess || postProbe.Value is null)
        {
            return Fail<WinPeUsbMediaCreationResult>(
                postProbe.ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : postProbe.ErrorCode,
                $"diskpart.exe retornou 0, mas falhou ao reler o disco {request.DiskNumber}: {postProbe.Message}");
        }

        var postCheck = VerifyPostDiskpartLayout(postProbe.Value, request, fat32Root, ntfsRoot);
        if (!postCheck.IsSuccess)
            return Fail<WinPeUsbMediaCreationResult>(postCheck.ErrorCode, postCheck.Message!);

        // 8. Copiar boot set para FAT32 e todo o resto para NTFS, verificando tamanho e SHA-256 de cada arquivo.
        var totalFiles = stagingPlan.BootFiles.Count + stagingPlan.DataFiles.Count;
        var totalBytes = stagingPlan.BootFiles.Concat(stagingPlan.DataFiles).Sum(f => f.SizeBytes);
        var processedFiles = 0;
        long totalBytesCopied = 0;

        // Por bytes: uma imagem de vários GB pesa mais que as dezenas de arquivos pequenos de boot.
        int CopyPercent() => 45 + (int)(totalBytesCopied * 50.0 / Math.Max(1, totalBytes));

        progress?.Report(new OperationProgress("usb.copy-boot", 45, $"Copiando arquivos de boot UEFI para {fat32Root}..."));
        foreach (var file in stagingPlan.BootFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destPath = Path.Combine(fat32Root, file.RelativePath.Replace('/', '\\'));
            var copyResult = await CopyAndVerifyFileAsync(file, destPath, cancellationToken).ConfigureAwait(false);
            if (!copyResult.IsSuccess)
                return Fail<WinPeUsbMediaCreationResult>(copyResult.ErrorCode, copyResult.Message!);

            processedFiles++;
            totalBytesCopied += file.SizeBytes;
            progress?.Report(new OperationProgress("usb.copy", CopyPercent(), $"Verificado ({processedFiles}/{totalFiles}): {file.RelativePath}"));
        }

        progress?.Report(new OperationProgress("usb.copy-data", CopyPercent(), $"Copiando arquivos de dados para {ntfsRoot}..."));
        foreach (var file in stagingPlan.DataFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("usb.copy", CopyPercent(), $"Copiando e verificando: {file.RelativePath}"));
            var destPath = Path.Combine(ntfsRoot, file.RelativePath.Replace('/', '\\'));
            var copyResult = await CopyAndVerifyFileAsync(file, destPath, cancellationToken).ConfigureAwait(false);
            if (!copyResult.IsSuccess)
                return Fail<WinPeUsbMediaCreationResult>(copyResult.ErrorCode, copyResult.Message!);

            processedFiles++;
            totalBytesCopied += file.SizeBytes;
            progress?.Report(new OperationProgress("usb.copy", CopyPercent(), $"Verificado ({processedFiles}/{totalFiles}): {file.RelativePath}"));
        }

        progress?.Report(new OperationProgress("usb.done", 100, "Pendrive WinPE criado e verificado com sucesso."));
        return OperationResults.Ok(new WinPeUsbMediaCreationResult(
            DiskNumber: request.DiskNumber,
            Fat32VolumeRoot: fat32Root,
            NtfsVolumeRoot: ntfsRoot,
            BootFilesCopied: stagingPlan.BootFiles.Count,
            DataFilesCopied: stagingPlan.DataFiles.Count,
            TotalBytesCopied: totalBytesCopied,
            Warnings: []));
    }

    internal static string BuildDiskpartScript(int diskNumber, char fat32Letter, char ntfsLetter)
    {
        var fat = char.ToUpperInvariant(fat32Letter);
        var ntfs = char.ToUpperInvariant(ntfsLetter);

        var sb = new StringBuilder();
        AppendLine(sb, FormattableString.Invariant($"select disk {diskNumber}"));
        AppendLine(sb, "clean");
        AppendLine(sb, "convert mbr noerr");
        AppendLine(sb, FormattableString.Invariant($"create partition primary size={Fat32PartitionSizeMb}"));
        AppendLine(sb, $"format fs=fat32 quick label=\"{Fat32VolumeLabel}\"");
        AppendLine(sb, "active");
        AppendLine(sb, FormattableString.Invariant($"assign letter={fat}"));
        AppendLine(sb, "create partition primary");
        AppendLine(sb, $"format fs=ntfs quick label=\"{NtfsVolumeLabel}\"");
        AppendLine(sb, FormattableString.Invariant($"assign letter={ntfs}"));
        return sb.ToString();
    }

    private CandidateEvaluation EvaluateCandidates(
        WinPeDiskProbeSnapshot snapshot,
        bool allowLargeDisk,
        string? mediaDirectory)
    {
        var volumesByRoot = new Dictionary<string, WinPeVolumeInfo>(StringComparer.OrdinalIgnoreCase);
        var multiDiskNumbers = new HashSet<int>();
        var hasVolumeProbeError = false;

        foreach (var volume in snapshot.Volumes)
        {
            var root = WinPeDiskSelector.NormalizeVolumeRoot(volume.RootPath);
            if (root is null)
            {
                hasVolumeProbeError = true;
                continue;
            }

            if (volume.HasProbeError || volume.DiskNumbers.Any(d => d < 0))
                hasVolumeProbeError = true;

            if (!volumesByRoot.TryAdd(root, volume))
                hasVolumeProbeError = true;

            if (volume.SpansMultipleDisks)
            {
                foreach (var diskNum in volume.DiskNumbers)
                    multiDiskNumbers.Add(diskNum);
            }
        }

        var seenDiskNumbers = new HashSet<int>();
        var hasAmbiguousInventory = false;
        foreach (var disk in snapshot.Disks)
        {
            if (disk.DiskNumber < 0 || !seenDiskNumbers.Add(disk.DiskNumber))
                hasAmbiguousInventory = true;
        }

        // Disco do Windows em execução (Environment.SystemDirectory).
        var windowsDiskNumbers = ResolvePathDiskNumbers(
            _hostContext.SystemDirectory,
            volumesByRoot,
            snapshot.Disks,
            seenDiskNumbers,
            out var windowsVolumeResolved);
        var systemDiskNotIdentified = !windowsVolumeResolved || windowsDiskNumbers.Count == 0;

        // Partição de sistema/boot do Windows em execução.
        var bootProbe = _hostContext.ProbeSystemBootDisks();
        var systemBootDiskNumbers = new HashSet<int>();
        var systemBootNotIdentified = !bootProbe.Succeeded || bootProbe.DiskNumbers.Count == 0;
        if (!systemBootNotIdentified)
        {
            foreach (var d in bootProbe.DiskNumbers)
                systemBootDiskNumbers.Add(d);
        }

        // Caso rodando em WinPE com RAMDisk originado de disco local.
        if (!string.IsNullOrWhiteSpace(snapshot.BootRamdiskSourceDrive))
        {
            var ramdiskRoot = WinPeDiskSelector.NormalizeVolumeRoot(snapshot.BootRamdiskSourceDrive);
            if (ramdiskRoot is not null && !ramdiskRoot.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
            {
                var ramdiskDisks = ResolvePathDiskNumbers(
                    ramdiskRoot,
                    volumesByRoot,
                    snapshot.Disks,
                    seenDiskNumbers,
                    out var ramdiskResolved);
                if (!ramdiskResolved)
                    hasVolumeProbeError = true;
                else
                {
                    foreach (var d in ramdiskDisks)
                        systemBootDiskNumbers.Add(d);
                }
            }
        }

        // Pasta do executável, pasta temporária e MediaDirectory.
        var executableDiskNumbers = ResolveOptionalLocalPathDiskNumbers(
            _hostContext.ExecutableDirectory,
            volumesByRoot,
            snapshot.Disks,
            seenDiskNumbers,
            ref hasVolumeProbeError);

        var tempDiskNumbers = ResolveOptionalLocalPathDiskNumbers(
            _hostContext.TempDirectory,
            volumesByRoot,
            snapshot.Disks,
            seenDiskNumbers,
            ref hasVolumeProbeError);

        var mediaDiskNumbers = ResolveOptionalLocalPathDiskNumbers(
            mediaDirectory,
            volumesByRoot,
            snapshot.Disks,
            seenDiskNumbers,
            ref hasVolumeProbeError);

        var candidates = new List<WinPeUsbDiskCandidate>(snapshot.Disks.Count);
        foreach (var disk in snapshot.Disks.OrderBy(d => d.DiskNumber))
        {
            var reasons = new List<WinPeUsbRejectionReason>();

            if (hasAmbiguousInventory)
                reasons.Add(WinPeUsbRejectionReason.AmbiguousDiskInventory);

            if (hasVolumeProbeError)
                reasons.Add(WinPeUsbRejectionReason.VolumeProbeError);

            if (systemDiskNotIdentified)
                reasons.Add(WinPeUsbRejectionReason.SystemDiskNotIdentified);

            if (systemBootNotIdentified)
                reasons.Add(WinPeUsbRejectionReason.SystemBootPartitionNotIdentified);

            if (disk.HasProbeError)
                reasons.Add(WinPeUsbRejectionReason.ProbeError);

            if (disk.BusType != WinPeStorageBusType.Usb)
                reasons.Add(WinPeUsbRejectionReason.NonUsbBus);

            if (disk.IsOffline)
                reasons.Add(WinPeUsbRejectionReason.Offline);

            if (disk.IsReadOnly)
                reasons.Add(WinPeUsbRejectionReason.ReadOnly);

            if (windowsDiskNumbers.Contains(disk.DiskNumber))
                reasons.Add(WinPeUsbRejectionReason.ContainsWindowsVolume);

            if (systemBootDiskNumbers.Contains(disk.DiskNumber))
                reasons.Add(WinPeUsbRejectionReason.ContainsSystemOrBootPartition);

            if (mediaDiskNumbers.Contains(disk.DiskNumber))
                reasons.Add(WinPeUsbRejectionReason.ContainsMediaDirectory);

            if (executableDiskNumbers.Contains(disk.DiskNumber))
                reasons.Add(WinPeUsbRejectionReason.ContainsExecutableDirectory);

            if (tempDiskNumbers.Contains(disk.DiskNumber))
                reasons.Add(WinPeUsbRejectionReason.ContainsTempDirectory);

            if (multiDiskNumbers.Contains(disk.DiskNumber))
                reasons.Add(WinPeUsbRejectionReason.MultiDiskVolume);

            if (disk.SizeBytes < MinDiskSizeBytes)
                reasons.Add(WinPeUsbRejectionReason.TooSmall);
            else if (disk.SizeBytes > AbsoluteMaxDiskSizeBytes)
                reasons.Add(WinPeUsbRejectionReason.ExceedsMbrLimit);
            else if (!allowLargeDisk && disk.SizeBytes > DefaultMaxDiskSizeBytes)
                reasons.Add(WinPeUsbRejectionReason.ExceedsDefaultSizeLimit);

            var isEligible = reasons.Count == 0;
            candidates.Add(new WinPeUsbDiskCandidate(
                DiskNumber: disk.DiskNumber,
                Model: disk.Model,
                SerialNumber: disk.SerialNumber,
                SizeBytes: disk.SizeBytes,
                BusType: disk.BusType,
                IsRemovableMedia: disk.IsRemovableMedia,
                VolumeRoots: disk.VolumeRoots,
                IsEligible: isEligible,
                RejectionReasons: reasons,
                RejectionReason: isEligible ? null : FormatRejectionSummary(reasons)));
        }

        return new CandidateEvaluation(candidates);
    }

    private static HashSet<int> ResolveOptionalLocalPathDiskNumbers(
        string? rawPath,
        IReadOnlyDictionary<string, WinPeVolumeInfo> volumesByRoot,
        IReadOnlyList<WinPeDiskInfo> disks,
        IReadOnlySet<int> knownDiskNumbers,
        ref bool hasVolumeProbeError)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return [];

        var trimmed = rawPath.Trim();
        // Caminho UNC de rede não pertence a nenhum disco físico local.
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            && !trimmed.StartsWith(@"\\?\", StringComparison.Ordinal)
            && !trimmed.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return [];
        }

        var root = WinPeDiskSelector.NormalizeVolumeRoot(trimmed);
        if (root is null)
        {
            hasVolumeProbeError = true;
            return [];
        }

        if (root.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
            return [];

        var result = ResolvePathDiskNumbers(root, volumesByRoot, disks, knownDiskNumbers, out var resolved);
        if (!resolved)
            hasVolumeProbeError = true;

        return result;
    }

    private static HashSet<int> ResolvePathDiskNumbers(
        string? rawPath,
        IReadOnlyDictionary<string, WinPeVolumeInfo> volumesByRoot,
        IReadOnlyList<WinPeDiskInfo> disks,
        IReadOnlySet<int> knownDiskNumbers,
        out bool volumeFoundInSnapshot)
    {
        volumeFoundInSnapshot = false;
        var root = WinPeDiskSelector.NormalizeVolumeRoot(rawPath);
        if (root is null)
            return [];

        var result = new HashSet<int>();
        if (volumesByRoot.TryGetValue(root, out var volume))
        {
            volumeFoundInSnapshot = true;
            foreach (var diskNum in volume.DiskNumbers)
            {
                if (knownDiskNumbers.Contains(diskNum))
                    result.Add(diskNum);
            }
        }

        foreach (var disk in disks)
        {
            foreach (var diskVolume in disk.VolumeRoots)
            {
                if (string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(diskVolume), root, StringComparison.OrdinalIgnoreCase))
                {
                    volumeFoundInSnapshot = true;
                    result.Add(disk.DiskNumber);
                }
            }
        }

        return result;
    }

    private async Task<OperationResult<StagingCopyPlan>> PrepareStagingPlanAsync(
        string mediaDir,
        long expectedDiskSizeBytes,
        CancellationToken cancellationToken)
    {
        if (!_fileSystem.DirectoryExists(mediaDir))
            return Fail<StagingCopyPlan>(OperationErrorCode.PackageNotFound, $"Pasta de staging não encontrada: '{mediaDir}'.");

        var markerPath = Path.Combine(mediaDir, WinPeAutonomousMediaStager.MediaMarkerFileName);
        if (!_fileSystem.FileExists(markerPath))
        {
            return Fail<StagingCopyPlan>(
                OperationErrorCode.InvalidArgument,
                $"A pasta '{mediaDir}' não possui o marcador de staging do WinProvision ('{WinPeAutonomousMediaStager.MediaMarkerFileName}').");
        }

        var bootListPath = Path.Combine(mediaDir, WinPeAutonomousMediaStager.BootFilesListFileName);
        if (!_fileSystem.FileExists(bootListPath))
        {
            return Fail<StagingCopyPlan>(
                OperationErrorCode.InvalidArgument,
                $"A pasta '{mediaDir}' não possui a lista do boot set ('{WinPeAutonomousMediaStager.BootFilesListFileName}'). Gere o staging novamente.");
        }

        var bootListBytes = await _fileSystem.ReadAllBytesAsync(bootListPath, cancellationToken).ConfigureAwait(false);
        var bootListText = Encoding.UTF8.GetString(bootListBytes).TrimStart('\uFEFF');
        var bootSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in bootListText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = rawLine.Trim().Replace('\\', '/');
            if (string.IsNullOrEmpty(entry))
                continue;

            if (!IsSafeRelativeStagingPath(entry))
            {
                return Fail<StagingCopyPlan>(
                    OperationErrorCode.InvalidArgument,
                    $"Entrada inválida na lista do boot set: '{entry}'.");
            }

            if (IsInsideWinProvisionFolder(entry))
            {
                return Fail<StagingCopyPlan>(
                    OperationErrorCode.InvalidArgument,
                    $"Entrada proibida no boot set (WinProvision\\ não pode ir para a partição FAT32): '{entry}'.");
            }

            bootSet.Add(entry);
        }

        if (bootSet.Count == 0)
            return Fail<StagingCopyPlan>(OperationErrorCode.InvalidArgument, "A lista do boot set está vazia.");

        if (!bootSet.Contains("EFI/Boot/bootx64.efi"))
            return Fail<StagingCopyPlan>(OperationErrorCode.InvalidArgument, "O boot set não contém 'EFI/Boot/bootx64.efi' (somente boot UEFI é suportado).");

        if (!bootSet.Contains("sources/boot.wim"))
            return Fail<StagingCopyPlan>(OperationErrorCode.InvalidArgument, "O boot set não contém 'sources/boot.wim'.");

        var allFiles = _fileSystem.EnumerateFiles(mediaDir, recursive: true);
        var bootFiles = new List<StagedFileEntry>();
        var dataFiles = new List<StagedFileEntry>();
        var seenRelatives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var fullPath in allFiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(mediaDir, fullPath).Replace('\\', '/');

            // Não copiar os marcadores internos do stager para o pendrive.
            if (relative.Equals(WinPeAutonomousMediaStager.MediaMarkerFileName, StringComparison.OrdinalIgnoreCase)
                || relative.Equals(WinPeAutonomousMediaStager.BootFilesListFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var size = _fileSystem.GetFileLength(fullPath);
            var entry = new StagedFileEntry(fullPath, relative, size);
            seenRelatives.Add(relative);

            if (bootSet.Contains(relative))
            {
                if (IsInsideWinProvisionFolder(relative))
                {
                    return Fail<StagingCopyPlan>(
                        OperationErrorCode.InvalidArgument,
                        $"Arquivo '{relative}' não pode ser colocado na partição FAT32.");
                }

                bootFiles.Add(entry);
            }
            else
            {
                dataFiles.Add(entry);
            }
        }

        // Conferir que todos os arquivos declarados no boot set existem de fato no staging.
        foreach (var expectedBootFile in bootSet)
        {
            if (!seenRelatives.Contains(expectedBootFile))
            {
                return Fail<StagingCopyPlan>(
                    OperationErrorCode.PackageNotFound,
                    $"Arquivo declarado no boot set ausente na pasta de staging: '{expectedBootFile}'.");
            }
        }

        // Conferir arquivos obrigatórios de boot e dados.
        if (!HasNonEmptyFile(bootFiles, "EFI/Boot/bootx64.efi"))
            return Fail<StagingCopyPlan>(OperationErrorCode.PackageNotFound, "Arquivo obrigatório 'EFI\\Boot\\bootx64.efi' ausente ou vazio.");

        if (!HasNonEmptyFile(bootFiles, "sources/boot.wim"))
            return Fail<StagingCopyPlan>(OperationErrorCode.PackageNotFound, "Arquivo obrigatório 'sources\\boot.wim' ausente ou vazio.");

        var requiredConfig = $"{WinPeConfigLoader.WinProvisionFolderName}/{WinPeAutonomousConfig.DefaultFileName}";
        if (!HasNonEmptyFile(dataFiles, requiredConfig))
            return Fail<StagingCopyPlan>(OperationErrorCode.PackageNotFound, $"Arquivo obrigatório '{requiredConfig}' ausente ou vazio.");

        var requiredManifest = $"{WinPeConfigLoader.WinProvisionFolderName}/{WinPeManifest.DefaultFileName}";
        if (!HasNonEmptyFile(dataFiles, requiredManifest))
            return Fail<StagingCopyPlan>(OperationErrorCode.PackageNotFound, $"Arquivo obrigatório '{requiredManifest}' ausente ou vazio.");

        // Validar limites FAT32 (nenhum arquivo >= 4 GB e soma cabe na partição de 2048 MB).
        long totalBootBytes = 0;
        foreach (var file in bootFiles)
        {
            if (file.SizeBytes >= Fat32MaxFileSizeBytes)
            {
                return Fail<StagingCopyPlan>(
                    OperationErrorCode.InvalidArgument,
                    $"O arquivo de boot '{file.RelativePath}' tem {file.SizeBytes} bytes (>= 4 GiB) e não pode ser gravado em FAT32.");
            }

            totalBootBytes += file.SizeBytes;
        }

        if (totalBootBytes > Fat32UsableBytes)
        {
            return Fail<StagingCopyPlan>(
                OperationErrorCode.InvalidArgument,
                $"O conjunto de boot ({totalBootBytes} bytes) excede a capacidade útil da partição FAT32 de {Fat32PartitionSizeMb} MB ({Fat32UsableBytes} bytes).");
        }

        // Validar que os arquivos de dados cabem na partição NTFS restante.
        long totalDataBytes = 0;
        foreach (var file in dataFiles)
            totalDataBytes += file.SizeBytes;

        var availableNtfsBytes = expectedDiskSizeBytes - Fat32PartitionSizeBytes - NtfsOverheadMarginBytes;
        if (availableNtfsBytes <= 0 || totalDataBytes > availableNtfsBytes)
        {
            return Fail<StagingCopyPlan>(
                OperationErrorCode.InvalidArgument,
                $"Os arquivos de dados ({totalDataBytes} bytes) não cabem na partição NTFS disponível ({Math.Max(0, availableNtfsBytes)} bytes).");
        }

        return OperationResults.Ok(new StagingCopyPlan(bootFiles, dataFiles));
    }

    private static OperationResult VerifyDiskIdentity(WinPeDiskInfo disk, WinPeUsbMediaCreationRequest request)
    {
        if (disk.DiskNumber != request.DiskNumber)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Número do disco divergiu (esperado {request.DiskNumber}, obtido {disk.DiskNumber}).");
        }

        if (disk.SizeBytes != request.ExpectedSizeBytes)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Revalidação abortada: tamanho do disco {request.DiskNumber} mudou de {request.ExpectedSizeBytes} para {disk.SizeBytes} bytes.");
        }

        if (!string.Equals(
                NormalizeIdentityField(disk.Model),
                NormalizeIdentityField(request.ExpectedModel),
                StringComparison.Ordinal))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Revalidação abortada: modelo do disco {request.DiskNumber} divergiu.");
        }

        if (!string.Equals(
                NormalizeIdentityField(disk.SerialNumber),
                NormalizeIdentityField(request.ExpectedSerial),
                StringComparison.Ordinal))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Revalidação abortada: número de série do disco {request.DiskNumber} divergiu.");
        }

        return OperationResult.Ok();
    }

    private OperationResult<(char Fat32Letter, char NtfsLetter)> SelectTwoFreeDriveLetters(WinPeDiskProbeSnapshot snapshot)
    {
        var occupied = new HashSet<char>(['A', 'B', 'C', 'X']);

        foreach (var letter in _hostContext.GetOccupiedDriveLetters())
            occupied.Add(char.ToUpperInvariant(letter));

        foreach (var volume in snapshot.Volumes)
        {
            var root = WinPeDiskSelector.NormalizeVolumeRoot(volume.RootPath);
            if (root is not null)
                occupied.Add(root[0]);
        }

        foreach (var disk in snapshot.Disks)
        {
            foreach (var rawRoot in disk.VolumeRoots)
            {
                var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
                if (root is not null)
                    occupied.Add(root[0]);
            }
        }

        var free = new List<char>(2);
        for (var c = 'Z'; c >= 'D'; c--)
        {
            if (!occupied.Contains(c))
            {
                free.Add(c);
                if (free.Count == 2)
                    return OperationResults.Ok((free[0], free[1]));
            }
        }

        return Fail<(char, char)>(
            OperationErrorCode.InvalidArgument,
            "Não há duas letras de unidade livres disponíveis para atribuir às partições WINPE e WPDATA.");
    }

    private async Task<OperationResult> RunDiskpartAsync(string script, int diskNumber)
    {
        var tempDir = _hostContext.TempDirectory;
        if (string.IsNullOrWhiteSpace(tempDir))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Diretório temporário indisponível para o script do diskpart.");

        _fileSystem.CreateDirectory(tempDir);
        var scriptPath = Path.Combine(tempDir, $"winpe-usb-diskpart-{Guid.NewGuid():N}.txt");
        await _fileSystem.WriteAllTextAsync(scriptPath, script, Utf8NoBom, CancellationToken.None).ConfigureAwait(false);

        ProcessRunResult run;
        try
        {
            run = await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _diskpartPath,
                    Arguments: ["/s", scriptPath],
                    Timeout: DiskpartTimeout,
                    CloseStandardInput: true),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (_fileSystem.FileExists(scriptPath))
                    _fileSystem.DeleteFile(scriptPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Não foi possível remover o script temporário '{scriptPath}': {ex.Message}");
            }
        }

        if (run.TimedOut)
        {
            return OperationResult.Fail(
                OperationErrorCode.Timeout,
                $"diskpart.exe excedeu o tempo limite ao particionar o disco {diskNumber}.");
        }

        if (run.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
            return OperationResult.Fail(
                OperationErrorCode.ProcessNonZeroExit,
                $"diskpart.exe falhou no disco {diskNumber} (código {run.ExitCode}): {detail.Trim()}",
                run.ExitCode);
        }

        return OperationResult.Ok();
    }

    private static OperationResult VerifyPostDiskpartLayout(
        WinPeDiskProbeSnapshot postSnapshot,
        WinPeUsbMediaCreationRequest request,
        string fat32Root,
        string ntfsRoot)
    {
        var disk = postSnapshot.Disks.FirstOrDefault(d => d.DiskNumber == request.DiskNumber);
        if (disk is null)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Disco {request.DiskNumber} não apareceu na releitura pós-diskpart; nenhum arquivo será copiado.");
        }

        if (disk.HasProbeError)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Erro ao reler o disco {request.DiskNumber} pós-diskpart: {disk.ProbeError}");
        }

        if (disk.BusType != WinPeStorageBusType.Usb)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Disco {request.DiskNumber} não é mais USB após o diskpart; nenhum arquivo será copiado.");
        }

        var identity = VerifyDiskIdentity(disk, request);
        if (!identity.IsSuccess)
            return identity;

        if (disk.PartitionStyle != WinPeDiskPartitionStyle.Mbr)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Disco {request.DiskNumber} ficou com estilo '{disk.PartitionStyle}' em vez de MBR após o diskpart.");
        }

        if (disk.PartitionCount < 2)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Disco {request.DiskNumber} possui {disk.PartitionCount} partição(ões) após o diskpart (esperado >= 2).");
        }

        var fat32Check = VerifyVolumeBelongsExclusivelyToDisk(postSnapshot, disk, fat32Root, request.DiskNumber);
        if (!fat32Check.IsSuccess)
            return fat32Check;

        var ntfsCheck = VerifyVolumeBelongsExclusivelyToDisk(postSnapshot, disk, ntfsRoot, request.DiskNumber);
        if (!ntfsCheck.IsSuccess)
            return ntfsCheck;

        if (disk.Partitions is { Count: > 0 })
        {
            var fatPart = disk.Partitions.FirstOrDefault(p =>
                string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(p.VolumeRoot), fat32Root, StringComparison.OrdinalIgnoreCase));
            var ntfsPart = disk.Partitions.FirstOrDefault(p =>
                string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(p.VolumeRoot), ntfsRoot, StringComparison.OrdinalIgnoreCase));

            if (fatPart is null || ntfsPart is null)
            {
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"As partições de '{fat32Root}' e '{ntfsRoot}' não foram confirmadas no layout do disco {request.DiskNumber}; nenhum arquivo será copiado.");
            }

            if (fatPart.StartingOffsetBytes == ntfsPart.StartingOffsetBytes && fatPart.PartitionNumber == ntfsPart.PartitionNumber)
            {
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"As letras '{fat32Root}' e '{ntfsRoot}' apontam para a mesma partição do disco {request.DiskNumber}; nenhum arquivo será copiado.");
            }
        }

        return OperationResult.Ok();
    }

    private static OperationResult VerifyVolumeBelongsExclusivelyToDisk(
        WinPeDiskProbeSnapshot snapshot,
        WinPeDiskInfo targetDisk,
        string expectedRoot,
        int expectedDiskNumber)
    {
        var matchingVolumes = snapshot.Volumes
            .Where(v => string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(v.RootPath), expectedRoot, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matchingVolumes.Count != 1)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"O volume '{expectedRoot}' não foi confirmado de forma inequívoca após o diskpart; nenhum arquivo será copiado.");
        }

        var volume = matchingVolumes[0];
        if (volume.HasProbeError || volume.DiskNumbers.Count != 1 || volume.DiskNumbers[0] != expectedDiskNumber)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"O volume '{expectedRoot}' não pertence exclusivamente ao disco {expectedDiskNumber}; nenhum arquivo será copiado.");
        }

        var onTargetDisk = targetDisk.VolumeRoots.Any(r =>
            string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(r), expectedRoot, StringComparison.OrdinalIgnoreCase));
        if (!onTargetDisk)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"O volume '{expectedRoot}' não consta nas raízes do disco {expectedDiskNumber}; nenhum arquivo será copiado.");
        }

        foreach (var otherDisk in snapshot.Disks)
        {
            if (otherDisk.DiskNumber == expectedDiskNumber)
                continue;

            if (otherDisk.VolumeRoots.Any(r =>
                string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(r), expectedRoot, StringComparison.OrdinalIgnoreCase)))
            {
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"O volume '{expectedRoot}' também apareceu no disco {otherDisk.DiskNumber}; nenhum arquivo será copiado.");
            }
        }

        return OperationResult.Ok();
    }

    private async Task<OperationResult> CopyAndVerifyFileAsync(
        StagedFileEntry file,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await _fileSystem.CopyFileAsync(file.SourcePath, destinationPath, overwrite: true, cancellationToken)
            .ConfigureAwait(false);

        if (!_fileSystem.FileExists(destinationPath))
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Arquivo copiado não encontrado no destino: '{destinationPath}'.");
        }

        var destLength = _fileSystem.GetFileLength(destinationPath);
        if (destLength != file.SizeBytes)
        {
            return OperationResult.Fail(
                OperationErrorCode.HashMismatch,
                $"Tamanho divergente após cópia de '{file.RelativePath}' (esperado {file.SizeBytes}, obtido {destLength}).");
        }

        var sourceHash = await _fileSystem.ComputeSha256HexAsync(file.SourcePath, cancellationToken).ConfigureAwait(false);
        var destHash = await _fileSystem.ComputeSha256HexAsync(destinationPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(sourceHash, destHash, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail(
                OperationErrorCode.HashMismatch,
                $"SHA-256 divergente após cópia de '{file.RelativePath}' (esperado {sourceHash}, obtido {destHash}).");
        }

        return OperationResult.Ok();
    }

    private OperationResult<T>? EnsureElevated<T>()
    {
        if (_executionEnvironment.GetCurrent().Privilege != PrivilegeLevel.StandardUser)
            return null;

        return new OperationResult<T>(
            OperationStatus.RequiresElevation,
            default,
            OperationErrorCode.ElevationRequired,
            "A gravação do pendrive USB exige privilégios de administrador (diskpart). Execute o aplicativo como administrador e tente novamente.");
    }

    private static bool HasNonEmptyFile(IReadOnlyList<StagedFileEntry> files, string relativePath) =>
        files.Any(f => f.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase) && f.SizeBytes > 0);

    private static bool IsInsideWinProvisionFolder(string normalizedRelativePath) =>
        normalizedRelativePath.Equals(WinPeConfigLoader.WinProvisionFolderName, StringComparison.OrdinalIgnoreCase)
        || normalizedRelativePath.StartsWith(WinPeConfigLoader.WinProvisionFolderName + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeRelativeStagingPath(string normalizedPath)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath)
            || normalizedPath.StartsWith('/')
            || Path.IsPathRooted(normalizedPath))
        {
            return false;
        }

        var segments = normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;

        foreach (var seg in segments)
        {
            if (seg is "." or "..")
                return false;
        }

        return true;
    }

    private static string FormatRejectionSummary(IReadOnlyList<WinPeUsbRejectionReason> reasons) =>
        string.Join(", ", reasons.Select(r => r switch
        {
            WinPeUsbRejectionReason.NonUsbBus => "barramento não é USB",
            WinPeUsbRejectionReason.ProbeError => "erro ao sondar o disco",
            WinPeUsbRejectionReason.VolumeProbeError => "sondagem de volumes falhou ou está ambígua",
            WinPeUsbRejectionReason.AmbiguousDiskInventory => "inventário de discos inconsistente",
            WinPeUsbRejectionReason.SystemDiskNotIdentified => "disco do Windows em execução não identificado",
            WinPeUsbRejectionReason.SystemBootPartitionNotIdentified => "partição de sistema/boot não identificada",
            WinPeUsbRejectionReason.Offline => "disco offline",
            WinPeUsbRejectionReason.ReadOnly => "disco somente leitura",
            WinPeUsbRejectionReason.ContainsWindowsVolume => "contém o volume do Windows em execução",
            WinPeUsbRejectionReason.ContainsSystemOrBootPartition => "contém a partição de sistema/boot",
            WinPeUsbRejectionReason.ContainsMediaDirectory => "contém a pasta de staging da mídia",
            WinPeUsbRejectionReason.ContainsExecutableDirectory => "contém a pasta do executável",
            WinPeUsbRejectionReason.ContainsTempDirectory => "contém a pasta temporária em uso",
            WinPeUsbRejectionReason.MultiDiskVolume => "participa de volume distribuído em vários discos",
            WinPeUsbRejectionReason.TooSmall => "pendrive menor que 8 GB",
            WinPeUsbRejectionReason.ExceedsDefaultSizeLimit => "tamanho acima de 512 GiB (exige AllowLargeDisk)",
            WinPeUsbRejectionReason.ExceedsMbrLimit => "tamanho acima de 2 TiB (limite MBR)",
            _ => r.ToString(),
        }));

    private static string NormalizeIdentityField(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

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

    private static void AppendLine(StringBuilder sb, string line)
    {
        sb.Append(line);
        sb.Append("\r\n");
    }

    private static OperationResult<T> Fail<T>(OperationErrorCode code, string message, int? exitCode = null) =>
        OperationResults.Fail<T>(code, message, exitCode);

    private sealed record CandidateEvaluation(IReadOnlyList<WinPeUsbDiskCandidate> Candidates);

    private sealed record StagedFileEntry(string SourcePath, string RelativePath, long SizeBytes);

    private sealed record StagingCopyPlan(
        IReadOnlyList<StagedFileEntry> BootFiles,
        IReadOnlyList<StagedFileEntry> DataFiles);
}
