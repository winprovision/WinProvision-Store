using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>
/// Seletor determinístico e puro (sem E/S) que decide qual disco recebe o Windows, quais discos serão apagados
/// e quais discos ficam protegidos. Em qualquer dúvida ou ambiguidade, aborta sem escolher.
/// </summary>
public static class WinPeDiskSelector
{
    public const long BytesPerGiB = 1024L * 1024L * 1024L;

    public static OperationResult<WinPeDiskSelectionPlan> Select(
        WinPeDiskProbeSnapshot snapshot,
        WinPeDiskConfig config,
        WinPeDiskSelectionContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(config);

        context ??= new WinPeDiskSelectionContext();

        if (!Enum.IsDefined(config.WipeScope))
            return Fail("Escopo de formatação (wipeScope) inválido.");

        if (!Enum.IsDefined(config.OsDisk))
            return Fail("Política de disco do Windows (osDisk) inválida.");

        if (!Enum.IsDefined(config.OsDiskTieBreaker))
            return Fail("Critério de desempate (osDiskTieBreaker) inválido.");

        if (!Enum.IsDefined(config.Layout))
            return Fail("Layout de partição inválido.");

        if (config.MinimumOsDiskGb < 32)
            return Fail("O tamanho mínimo do disco do Windows (minimumOsDiskGb) deve ser de pelo menos 32 GB.");

        var layoutResult = ResolveLayout(config.Layout, snapshot.FirmwareType);
        if (!layoutResult.IsSuccess)
            return Fail(layoutResult.Message!);

        // 1. Verificar integridade dos volumes e coletar discos pertencentes a volumes multi-disco.
        var volumesByRoot = new Dictionary<string, WinPeVolumeInfo>(StringComparer.OrdinalIgnoreCase);
        var multiDiskNumbers = new HashSet<int>();

        foreach (var volume in snapshot.Volumes)
        {
            var root = NormalizeVolumeRoot(volume.RootPath);
            if (root is null)
                continue;

            if (volume.HasProbeError)
                return Fail($"Falha ao sondar extents do volume '{root}': {volume.ProbeError}");

            volumesByRoot[root] = volume;

            if (volume.SpansMultipleDisks)
            {
                foreach (var diskNum in volume.DiskNumbers)
                    multiDiskNumbers.Add(diskNum);
            }
        }

        // 2. Validar integridade dos discos: sem duplicidade, sem erro de sondagem e sem barramento Unknown em disco não removível.
        var seenDiskNumbers = new HashSet<int>();
        foreach (var disk in snapshot.Disks)
        {
            if (!seenDiskNumbers.Add(disk.DiskNumber))
                return Fail($"Inventário inconsistente: o disco físico {disk.DiskNumber} apareceu mais de uma vez.");

            if (disk.HasProbeError && !disk.IsRemovableOrExternalBus)
            {
                return Fail(
                    $"Erro de sondagem no disco físico não removível {disk.DiskNumber}: {disk.ProbeError}");
            }

            if (disk.BusType == WinPeStorageBusType.Unknown && !disk.IsRemovableMedia)
            {
                return Fail(
                    $"Abortado: o disco físico não removível {disk.DiskNumber} reportou barramento desconhecido (Unknown).");
            }
        }

        // 3. Validar e mapear discos protegidos por volumes especiais (boot, mídia config, imagem local, destino FFU).
        var configMediaResult = ResolveRequiredLocalVolume(
            context.ConfigMediaRoot,
            "ConfigMediaRoot",
            volumesByRoot,
            snapshot.Disks);
        if (!configMediaResult.IsSuccess)
            return Fail(configMediaResult.Message!);

        var bootResult = ResolveOptionalLocalVolume(
            snapshot.BootRamdiskSourceDrive,
            "BootRamdiskSourceDrive",
            allowRamdiskX: true,
            allowUnc: false,
            volumesByRoot,
            snapshot.Disks);
        if (!bootResult.IsSuccess)
            return Fail(bootResult.Message!);

        var localImageResult = ResolveOptionalLocalVolume(
            context.LocalImageSourceRoot,
            "LocalImageSourceRoot",
            allowRamdiskX: false,
            allowUnc: false,
            volumesByRoot,
            snapshot.Disks);
        if (!localImageResult.IsSuccess)
            return Fail(localImageResult.Message!);

        var ffuDestinationResult = ResolveOptionalLocalVolume(
            context.FfuDestinationRoot,
            "FfuDestinationRoot",
            allowRamdiskX: false,
            allowUnc: true,
            volumesByRoot,
            snapshot.Disks);
        if (!ffuDestinationResult.IsSuccess)
            return Fail(ffuDestinationResult.Message!);

        var bootDiskNumbers = bootResult.Value!;
        var configMediaDiskNumbers = configMediaResult.Value!;
        var localImageDiskNumbers = localImageResult.Value!;
        var ffuDestinationDiskNumbers = ffuDestinationResult.Value!;

        // 4. Classificar cada disco entre protegido (com motivos) e interno elegível.
        var protectedDisks = new List<WinPeProtectedDisk>();
        var eligibleDisks = new List<WinPeDiskInfo>();

        foreach (var disk in snapshot.Disks.OrderBy(d => d.DiskNumber))
        {
            var reasons = CollectProtectionReasons(
                disk,
                bootDiskNumbers,
                configMediaDiskNumbers,
                localImageDiskNumbers,
                ffuDestinationDiskNumbers,
                multiDiskNumbers);

            if (reasons.Count > 0)
            {
                protectedDisks.Add(new WinPeProtectedDisk(
                    disk,
                    reasons,
                    FormatProtectionSummary(reasons)));
            }
            else
            {
                eligibleDisks.Add(disk);
            }
        }

        if (eligibleDisks.Count == 0)
            return Fail("Nenhum disco interno elegível foi encontrado para instalação.");

        // 5. Tratar discos com MediaKind.Unknown.
        var unknownDisks = eligibleDisks.Where(d => d.MediaKind == WinPeDiskMediaKind.Unknown).ToList();
        if (unknownDisks.Count > 0)
        {
            if (config.WipeScope is WinPeWipeScope.AllSsd or WinPeWipeScope.AllHdd)
            {
                return Fail(
                    $"Abortado: existe disco interno com tipo de mídia desconhecido ({FormatDiskList(unknownDisks)}), " +
                    $"o que é incompatível com wipeScope '{config.WipeScope}'.");
            }

            if (context.ChosenOsDiskNumber is null && !config.AllowUnknownMediaType)
            {
                return Fail(
                    $"Abortado: existe disco interno com tipo de mídia desconhecido ({FormatDiskList(unknownDisks)}) " +
                    "e 'allowUnknownMediaType' está desativado.");
            }

            if (context.ChosenOsDiskNumber is null && config.OsDisk != WinPeOsDiskPolicy.PreferNvmeThenSataSsdThenHdd)
            {
                return Fail(
                    $"Abortado: existe disco interno com tipo de mídia desconhecido ({FormatDiskList(unknownDisks)}) " +
                    $"e 'osDisk' exige explicitamente '{config.OsDisk}'.");
            }
        }

        // 6. Escolher o disco do Windows.
        // Escolha manual (modo interativo) substitui a política, nunca as proteções acima.
        var osDiskResult = context.ChosenOsDiskNumber is { } chosen
            ? eligibleDisks.FirstOrDefault(d => d.DiskNumber == chosen) is { } picked
                ? OperationResults.Ok(picked)
                : OperationResults.Fail<WinPeDiskInfo>(
                    OperationErrorCode.InvalidArgument,
                    protectedDisks.FirstOrDefault(p => p.Disk.DiskNumber == chosen)?.Summary
                        ?? $"O disco {chosen} não pode receber o Windows.")
            : SelectOsDisk(eligibleDisks, config);
        if (!osDiskResult.IsSuccess)
            return Fail(osDiskResult.Message!);

        var osDisk = osDiskResult.Value!;

        // 7. Validar tamanho mínimo do disco do Windows.
        var minimumBytes = config.MinimumOsDiskGb * BytesPerGiB;
        if (osDisk.SizeBytes <= 0 || osDisk.SizeBytes < minimumBytes)
        {
            return Fail(
                $"O disco selecionado para o Windows (Disco {osDisk.DiskNumber}, {osDisk.SizeBytes} bytes) " +
                $"é menor que o mínimo exigido de {config.MinimumOsDiskGb} GiB ({minimumBytes} bytes).");
        }

        // 8. Resolver todos os discos a apagar segundo wipeScope (o disco do Windows sempre entra).
        var secondaryToWipe = ResolveSecondaryDisksToWipe(eligibleDisks, osDisk, config.WipeScope);
        var disksToWipe = new List<WinPeDiskInfo>(1 + secondaryToWipe.Count) { osDisk };
        disksToWipe.AddRange(secondaryToWipe);

        // 9. Validar requireEmptyDisk em todos os discos que serão apagados.
        if (config.RequireEmptyDisk)
        {
            var nonEmpty = disksToWipe.Where(d => d.PartitionCount > 0).ToList();
            if (nonEmpty.Count > 0)
            {
                return Fail(
                    $"Abortado: 'requireEmptyDisk' está ativo, mas há partições existentes em {FormatDiskList(nonEmpty)}.");
            }
        }

        var wipeSet = disksToWipe.Select(d => d.DiskNumber).ToHashSet();
        var untouchedDisks = eligibleDisks
            .Where(d => !wipeSet.Contains(d.DiskNumber))
            .OrderBy(d => d.DiskNumber)
            .ToList();

        var expectedTargets = disksToWipe.Select(WinPeDiskIdentity.FromDisk).ToList();

        return OperationResults.Ok(new WinPeDiskSelectionPlan(
            OsDisk: osDisk,
            DisksToWipe: disksToWipe,
            SecondaryDisksToWipe: secondaryToWipe,
            ProtectedDisks: protectedDisks,
            UntouchedDisks: untouchedDisks,
            ResolvedLayout: layoutResult.Value,
            ExpectedTargets: expectedTargets));
    }

    /// <summary>
    /// Revalida imediatamente antes de apagar se cada disco alvo mantém exatamente o mesmo número,
    /// serial, modelo e tamanho, além de continuar íntegro e elegível.
    /// </summary>
    public static OperationResult RevalidateTargets(
        IReadOnlyList<WinPeDiskIdentity> expectedTargets,
        WinPeDiskProbeSnapshot currentSnapshot)
    {
        ArgumentNullException.ThrowIfNull(expectedTargets);
        ArgumentNullException.ThrowIfNull(currentSnapshot);

        if (expectedTargets.Count == 0)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Nenhum disco alvo informado para revalidação.");

        var disksByNumber = new Dictionary<int, WinPeDiskInfo>();
        foreach (var disk in currentSnapshot.Disks)
        {
            if (disk.HasProbeError && !disk.IsRemovableOrExternalBus)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Revalidação abortada: erro de sondagem no disco físico {disk.DiskNumber}: {disk.ProbeError}");
            }

            if (!disksByNumber.TryAdd(disk.DiskNumber, disk))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Revalidação abortada: disco físico {disk.DiskNumber} duplicado na nova sondagem.");
            }
        }

        foreach (var expected in expectedTargets)
        {
            if (!disksByNumber.TryGetValue(expected.DiskNumber, out var current))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Revalidação abortada: o disco {expected.DiskNumber} não está mais presente.");
            }

            if (current.IsRemovableOrExternalBus
                || current.IsOffline
                || current.IsReadOnly
                || !WinPeDiskInfo.IsEligibleInternalBus(current.BusType))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Revalidação abortada: o disco {expected.DiskNumber} passou a ser protegido (barramento/estado alterado).");
            }

            if (current.SizeBytes != expected.SizeBytes)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Revalidação abortada: tamanho do disco {expected.DiskNumber} mudou de {expected.SizeBytes} para {current.SizeBytes} bytes.");
            }

            if (!string.Equals(
                    NormalizeIdentityField(current.SerialNumber),
                    NormalizeIdentityField(expected.SerialNumber),
                    StringComparison.Ordinal))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Revalidação abortada: número de série do disco {expected.DiskNumber} divergiu.");
            }

            if (!string.Equals(
                    NormalizeIdentityField(current.Model),
                    NormalizeIdentityField(expected.Model),
                    StringComparison.Ordinal))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Revalidação abortada: modelo do disco {expected.DiskNumber} divergiu.");
            }
        }

        return OperationResult.Ok("Todos os discos alvo foram revalidados com sucesso.");
    }

    /// <summary>Normaliza um caminho local (ex.: <c>d:</c>, <c>D:\pasta</c>) para a raiz <c>D:\</c>. Retorna <c>null</c> para UNC ou inválido.</summary>
    public static string? NormalizeVolumeRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
            return null;

        if (trimmed.Length >= 2
            && char.IsAsciiLetter(trimmed[0])
            && trimmed[1] == ':'
            && (trimmed.Length == 2 || trimmed[2] is '\\' or '/'))
        {
            return $"{char.ToUpperInvariant(trimmed[0])}:\\";
        }

        return null;
    }

    private static OperationResult<WinPePartitionLayout> ResolveLayout(
        WinPePartitionLayout requestedLayout,
        WinPeFirmwareType firmwareType)
    {
        return requestedLayout switch
        {
            WinPePartitionLayout.Automatic => firmwareType switch
            {
                WinPeFirmwareType.Uefi => OperationResults.Ok(WinPePartitionLayout.Gpt),
                WinPeFirmwareType.Bios => OperationResults.Ok(WinPePartitionLayout.Mbr),
                _ => OperationResults.Fail<WinPePartitionLayout>(
                    OperationErrorCode.InvalidArgument,
                    "Não foi possível determinar o firmware (UEFI/BIOS) para resolver o layout automático."),
            },
            WinPePartitionLayout.Gpt => firmwareType == WinPeFirmwareType.Bios
                ? OperationResults.Fail<WinPePartitionLayout>(
                    OperationErrorCode.InvalidArgument,
                    "Layout fixo GPT diverge do firmware BIOS detectado.")
                : OperationResults.Ok(WinPePartitionLayout.Gpt),
            WinPePartitionLayout.Mbr => firmwareType == WinPeFirmwareType.Uefi
                ? OperationResults.Fail<WinPePartitionLayout>(
                    OperationErrorCode.InvalidArgument,
                    "Layout fixo MBR diverge do firmware UEFI detectado.")
                : OperationResults.Ok(WinPePartitionLayout.Mbr),
            _ => OperationResults.Fail<WinPePartitionLayout>(
                OperationErrorCode.InvalidArgument,
                "Layout de partição inválido."),
        };
    }

    private static OperationResult<HashSet<int>> ResolveRequiredLocalVolume(
        string? rawPath,
        string fieldName,
        IReadOnlyDictionary<string, WinPeVolumeInfo> volumesByRoot,
        IReadOnlyList<WinPeDiskInfo> disks)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return OperationResults.Fail<HashSet<int>>(
                OperationErrorCode.InvalidArgument,
                $"Abortado: '{fieldName}' é obrigatório para proteger a mídia de instalação.");
        }

        return ResolveValidatedLocalVolume(rawPath, fieldName, allowRamdiskX: false, volumesByRoot, disks);
    }

    private static OperationResult<HashSet<int>> ResolveOptionalLocalVolume(
        string? rawPath,
        string fieldName,
        bool allowRamdiskX,
        bool allowUnc,
        IReadOnlyDictionary<string, WinPeVolumeInfo> volumesByRoot,
        IReadOnlyList<WinPeDiskInfo> disks)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return OperationResults.Ok(new HashSet<int>());

        if (allowUnc && IsUncPath(rawPath))
            return OperationResults.Ok(new HashSet<int>());

        return ResolveValidatedLocalVolume(rawPath, fieldName, allowRamdiskX, volumesByRoot, disks);
    }

    private static OperationResult<HashSet<int>> ResolveValidatedLocalVolume(
        string rawPath,
        string fieldName,
        bool allowRamdiskX,
        IReadOnlyDictionary<string, WinPeVolumeInfo> volumesByRoot,
        IReadOnlyList<WinPeDiskInfo> disks)
    {
        var root = NormalizeVolumeRoot(rawPath);
        if (root is null)
        {
            return OperationResults.Fail<HashSet<int>>(
                OperationErrorCode.InvalidArgument,
                $"Abortado: '{fieldName}' ('{rawPath}') não é um caminho de volume local válido.");
        }

        if (root.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
        {
            return allowRamdiskX
                ? OperationResults.Ok(new HashSet<int>())
                : OperationResults.Fail<HashSet<int>>(
                    OperationErrorCode.InvalidArgument,
                    $"Abortado: '{fieldName}' não pode apontar para o RAMDisk 'X:\\'.");
        }

        if (!volumesByRoot.TryGetValue(root, out var volume))
        {
            return OperationResults.Fail<HashSet<int>>(
                OperationErrorCode.InvalidArgument,
                $"Abortado: o volume '{root}' informado em '{fieldName}' não foi encontrado entre os volumes sondados.");
        }

        var result = new HashSet<int>(volume.DiskNumbers);
        foreach (var disk in disks)
        {
            foreach (var diskVolume in disk.VolumeRoots)
            {
                if (string.Equals(NormalizeVolumeRoot(diskVolume), root, StringComparison.OrdinalIgnoreCase))
                    result.Add(disk.DiskNumber);
            }
        }

        return OperationResults.Ok(result);
    }

    private static bool IsUncPath(string path)
    {
        var trimmed = path.Trim();
        if (!trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmed.StartsWith(@"\\?\", StringComparison.Ordinal)
            || trimmed.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return false;
        }

        var rest = trimmed[2..];
        var sep = rest.IndexOf('\\');
        return sep > 0 && sep < rest.Length - 1;
    }

    private static List<WinPeDiskProtectionReason> CollectProtectionReasons(
        WinPeDiskInfo disk,
        IReadOnlySet<int> bootDiskNumbers,
        IReadOnlySet<int> configMediaDiskNumbers,
        IReadOnlySet<int> localImageDiskNumbers,
        IReadOnlySet<int> ffuDestinationDiskNumbers,
        IReadOnlySet<int> multiDiskNumbers)
    {
        var reasons = new List<WinPeDiskProtectionReason>();

        switch (disk.BusType)
        {
            case WinPeStorageBusType.Usb:
                reasons.Add(WinPeDiskProtectionReason.UsbBus);
                break;
            case WinPeStorageBusType.Sd:
                reasons.Add(WinPeDiskProtectionReason.SdBus);
                break;
            case WinPeStorageBusType.Mmc:
                reasons.Add(WinPeDiskProtectionReason.MmcBus);
                break;
            case WinPeStorageBusType.FileBackedVirtual:
                reasons.Add(WinPeDiskProtectionReason.FileBackedVirtualBus);
                break;
            case WinPeStorageBusType.Virtual:
                reasons.Add(WinPeDiskProtectionReason.VirtualBus);
                break;
            case WinPeStorageBusType.Iscsi:
                reasons.Add(WinPeDiskProtectionReason.IscsiBus);
                break;
            default:
                if (!WinPeDiskInfo.IsEligibleInternalBus(disk.BusType))
                    reasons.Add(WinPeDiskProtectionReason.UnsupportedBus);
                break;
        }

        if (disk.IsRemovableMedia)
            reasons.Add(WinPeDiskProtectionReason.RemovableMedia);

        if (bootDiskNumbers.Contains(disk.DiskNumber))
            reasons.Add(WinPeDiskProtectionReason.BootRamdiskSource);

        if (configMediaDiskNumbers.Contains(disk.DiskNumber))
            reasons.Add(WinPeDiskProtectionReason.ConfigMedia);

        if (localImageDiskNumbers.Contains(disk.DiskNumber))
            reasons.Add(WinPeDiskProtectionReason.LocalImageSource);

        if (ffuDestinationDiskNumbers.Contains(disk.DiskNumber))
            reasons.Add(WinPeDiskProtectionReason.FfuDestination);

        if (multiDiskNumbers.Contains(disk.DiskNumber))
            reasons.Add(WinPeDiskProtectionReason.MultiDiskVolume);

        if (disk.IsReadOnly)
            reasons.Add(WinPeDiskProtectionReason.ReadOnly);

        if (disk.IsOffline)
            reasons.Add(WinPeDiskProtectionReason.Offline);

        return reasons;
    }

    private static OperationResult<WinPeDiskInfo> SelectOsDisk(
        IReadOnlyList<WinPeDiskInfo> eligibleDisks,
        WinPeDiskConfig config)
    {
        IReadOnlyList<WinPeDiskInfo> candidates;

        switch (config.OsDisk)
        {
            case WinPeOsDiskPolicy.Nvme:
                candidates = eligibleDisks.Where(d => d.MediaKind == WinPeDiskMediaKind.Nvme).ToList();
                break;
            case WinPeOsDiskPolicy.SataSsd:
                candidates = eligibleDisks.Where(d => d.MediaKind == WinPeDiskMediaKind.SataSsd).ToList();
                break;
            case WinPeOsDiskPolicy.Hdd:
                candidates = eligibleDisks.Where(d => d.MediaKind == WinPeDiskMediaKind.Hdd).ToList();
                break;
            case WinPeOsDiskPolicy.PreferNvmeThenSataSsdThenHdd:
                candidates = PickHighestPriorityTier(eligibleDisks, config.AllowUnknownMediaType);
                break;
            default:
                return OperationResults.Fail<WinPeDiskInfo>(
                    OperationErrorCode.InvalidArgument,
                    "Política de seleção do disco do Windows inválida.");
        }

        if (candidates.Count == 0)
        {
            return OperationResults.Fail<WinPeDiskInfo>(
                OperationErrorCode.InvalidArgument,
                $"Nenhum disco elegível atende à política 'osDisk' = '{config.OsDisk}'.");
        }

        if (candidates.Count == 1)
            return OperationResults.Ok(candidates[0]);

        return ResolveTie(candidates, config.OsDiskTieBreaker);
    }

    private static IReadOnlyList<WinPeDiskInfo> PickHighestPriorityTier(
        IReadOnlyList<WinPeDiskInfo> eligibleDisks,
        bool allowUnknownMediaType)
    {
        var nvme = eligibleDisks.Where(d => d.MediaKind == WinPeDiskMediaKind.Nvme).ToList();
        if (nvme.Count > 0)
            return nvme;

        var sataSsd = eligibleDisks.Where(d => d.MediaKind == WinPeDiskMediaKind.SataSsd).ToList();
        if (sataSsd.Count > 0)
            return sataSsd;

        var hdd = eligibleDisks.Where(d => d.MediaKind == WinPeDiskMediaKind.Hdd).ToList();
        if (hdd.Count > 0)
            return hdd;

        if (allowUnknownMediaType)
            return eligibleDisks.Where(d => d.MediaKind == WinPeDiskMediaKind.Unknown).ToList();

        return [];
    }

    private static OperationResult<WinPeDiskInfo> ResolveTie(
        IReadOnlyList<WinPeDiskInfo> candidates,
        WinPeOsDiskTieBreaker tieBreaker)
    {
        switch (tieBreaker)
        {
            case WinPeOsDiskTieBreaker.AbortIfMultiple:
                return OperationResults.Fail<WinPeDiskInfo>(
                    OperationErrorCode.InvalidArgument,
                    $"Mais de um disco candidato no mesmo nível de preferência ({FormatDiskList(candidates)}) e o desempate está configurado como 'AbortIfMultiple'.");

            case WinPeOsDiskTieBreaker.Largest:
            {
                var maxSize = candidates.Max(d => d.SizeBytes);
                var winners = candidates.Where(d => d.SizeBytes == maxSize).ToList();
                if (winners.Count != 1)
                {
                    return OperationResults.Fail<WinPeDiskInfo>(
                        OperationErrorCode.InvalidArgument,
                        $"Empate exato de tamanho ({maxSize} bytes) entre os maiores discos candidatos ({FormatDiskList(winners)}).");
                }

                return OperationResults.Ok(winners[0]);
            }

            case WinPeOsDiskTieBreaker.Smallest:
            {
                var minSize = candidates.Min(d => d.SizeBytes);
                var winners = candidates.Where(d => d.SizeBytes == minSize).ToList();
                if (winners.Count != 1)
                {
                    return OperationResults.Fail<WinPeDiskInfo>(
                        OperationErrorCode.InvalidArgument,
                        $"Empate exato de tamanho ({minSize} bytes) entre os menores discos candidatos ({FormatDiskList(winners)}).");
                }

                return OperationResults.Ok(winners[0]);
            }

            default:
                return OperationResults.Fail<WinPeDiskInfo>(
                    OperationErrorCode.InvalidArgument,
                    "Critério de desempate inválido.");
        }
    }

    private static List<WinPeDiskInfo> ResolveSecondaryDisksToWipe(
        IReadOnlyList<WinPeDiskInfo> eligibleDisks,
        WinPeDiskInfo osDisk,
        WinPeWipeScope wipeScope)
    {
        IEnumerable<WinPeDiskInfo> others = eligibleDisks.Where(d => d.DiskNumber != osDisk.DiskNumber);

        return wipeScope switch
        {
            WinPeWipeScope.OsDiskOnly => [],
            WinPeWipeScope.AllSsd => others
                .Where(d => d.MediaKind is WinPeDiskMediaKind.Nvme or WinPeDiskMediaKind.SataSsd)
                .OrderBy(d => d.DiskNumber)
                .ToList(),
            WinPeWipeScope.AllHdd => others
                .Where(d => d.MediaKind == WinPeDiskMediaKind.Hdd)
                .OrderBy(d => d.DiskNumber)
                .ToList(),
            WinPeWipeScope.AllInternal => others
                .OrderBy(d => d.DiskNumber)
                .ToList(),
            _ => [],
        };
    }

    private static string FormatProtectionSummary(IReadOnlyList<WinPeDiskProtectionReason> reasons) =>
        string.Join(", ", reasons.Select(r => r switch
        {
            WinPeDiskProtectionReason.UsbBus => "barramento USB",
            WinPeDiskProtectionReason.SdBus => "barramento SD",
            WinPeDiskProtectionReason.MmcBus => "barramento MMC",
            WinPeDiskProtectionReason.RemovableMedia => "mídia removível",
            WinPeDiskProtectionReason.FileBackedVirtualBus => "disco virtual baseado em arquivo",
            WinPeDiskProtectionReason.VirtualBus => "barramento virtual",
            WinPeDiskProtectionReason.IscsiBus => "barramento iSCSI",
            WinPeDiskProtectionReason.BootRamdiskSource => "origem do boot WinPE",
            WinPeDiskProtectionReason.ConfigMedia => "mídia com winpe-config.json",
            WinPeDiskProtectionReason.LocalImageSource => "origem da imagem local",
            WinPeDiskProtectionReason.FfuDestination => "destino do backup FFU",
            WinPeDiskProtectionReason.MultiDiskVolume => "volume distribuído em mais de um disco",
            WinPeDiskProtectionReason.ReadOnly => "somente leitura",
            WinPeDiskProtectionReason.Offline => "offline",
            WinPeDiskProtectionReason.UnsupportedBus => "barramento fora da lista de permissão",
            _ => r.ToString(),
        }));

    private static string FormatDiskList(IReadOnlyList<WinPeDiskInfo> disks) =>
        string.Join(", ", disks.Select(d => $"Disco {d.DiskNumber}"));

    private static string NormalizeIdentityField(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    private static OperationResult<WinPeDiskSelectionPlan> Fail(string message) =>
        OperationResults.Fail<WinPeDiskSelectionPlan>(OperationErrorCode.InvalidArgument, message);
}
