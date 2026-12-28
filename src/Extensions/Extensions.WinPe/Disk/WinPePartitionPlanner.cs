using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>
/// Planejador puro (sem E/S) do motor de particionamento. Recebe snapshot de discos, plano de seleção,
/// configuração e pré-condições já verificadas, devolvendo uma lista ordenada de passos tipados e validados.
/// </summary>
public static class WinPePartitionPlanner
{
    public const long BytesPerMiB = 1024L * 1024L;
    public const int StageSlackMb = 512;
    public const int DownloadFreeSpaceSlackMb = 256;
    public const int MinimumWindowsPartitionMb = 20 * 1024; // 20 GiB mínimos para o volume W:\
    /// <summary>Mínimo da partição EFI em discos com setor nativo de 4 KB, segundo a documentação de particionamento UEFI/GPT da Microsoft.</summary>
    public const int MinimumSystemPartitionMb4Kn = 300;
    public const string WipeCacheFolderName = "_WinProvisionCache";

    /// <summary>Calcula o tamanho da imagem arredondado para cima em MiB.</summary>
    public static int CalculateImageSizeMb(long imageSizeBytes)
    {
        if (imageSizeBytes <= 0)
            return 0;

        var imageMiB = (imageSizeBytes + BytesPerMiB - 1) / BytesPerMiB;
        return imageMiB > int.MaxValue ? int.MaxValue : (int)imageMiB;
    }

    /// <summary>Calcula o tamanho mínimo da partição <c>WP_STAGE</c> em MiB com folga de 512 MiB.</summary>
    public static int CalculateRequiredStageMb(long imageSizeBytes)
    {
        if (imageSizeBytes <= 0)
            return 0;

        var imageMiB = (imageSizeBytes + BytesPerMiB - 1) / BytesPerMiB;
        var totalMiB = imageMiB + StageSlackMb;
        return totalMiB > int.MaxValue ? int.MaxValue : (int)totalMiB;
    }

    public static OperationResult<WinPePartitionPlan> Plan(
        WinPeDiskProbeSnapshot snapshot,
        WinPeDiskSelectionPlan diskPlan,
        WinPeAutonomousConfig config,
        WinPePartitionPlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(diskPlan);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(context);

        // 1. Apenas GPT/UEFI é suportado nesta etapa; BIOS/MBR aborta com erro claro.
        if (snapshot.FirmwareType != WinPeFirmwareType.Uefi)
        {
            return Fail(
                $"Firmware '{snapshot.FirmwareType}' não suportado nesta etapa: o motor de particionamento exige UEFI/GPT (BIOS legado não é suportado).");
        }

        if (config.Disk.Layout == WinPePartitionLayout.Mbr || diskPlan.ResolvedLayout != WinPePartitionLayout.Gpt)
        {
            return Fail(
                "Layout MBR/BIOS legado não é suportado nesta etapa: configure layout GPT ou automático em sistema UEFI.");
        }

        // 2. Validar configuração básica de disco/imagem/segurança.
        var configValidation = WinPeConfigValidator.Validate(config);
        if (!configValidation.IsValid)
        {
            var first = configValidation.Errors[0];
            return Fail($"Configuração inválida ({first.Code}): {first.Message}");
        }

        // 3. Garantir defensivamente que nenhum disco protegido ou de mídia/imagem/FFU entrou no plano.
        var safetyCheck = ValidateNoProtectedDiskInPlan(snapshot, diskPlan, context);
        if (!safetyCheck.IsSuccess)
            return Fail(safetyCheck.Message!);

        // 4. Validar rótulos ASCII imprimíveis de discos secundários.
        var secondaryLabels = new List<string>(diskPlan.SecondaryDisksToWipe.Count);
        for (var i = 0; i < diskPlan.SecondaryDisksToWipe.Count; i++)
        {
            var label = WinPeDiskpartScriptBuilder.BuildSecondaryLabel(config.Disk.SecondaryDataLabelPrefix, i + 1);
            if (!WinPeDiskpartScriptBuilder.IsValidSecondaryVolumeLabel(label))
                return Fail($"Rótulo NTFS inválido (exige ASCII imprimível) para disco secundário {i + 1}: '{label}'.");
            secondaryLabels.Add(label);
        }

        var recoveryMb = config.Disk.Recovery == WinPeRecoveryMode.Partition
            ? config.Disk.RecoveryPartitionMb
            : (int?)null;

        string? sectorWarning = null;
        if (diskPlan.OsDisk.BytesPerSector >= 4096 && config.Disk.SystemPartitionMb < MinimumSystemPartitionMb4Kn)
        {
            sectorWarning =
                $"O disco {diskPlan.OsDisk.DiskNumber} usa setores de 4 KB: a partição EFI passa de {config.Disk.SystemPartitionMb} MB para {MinimumSystemPartitionMb4Kn} MB.";
            config = config with { Disk = config.Disk with { SystemPartitionMb = MinimumSystemPartitionMb4Kn } };
        }

        var plan = config.Image.Source switch
        {
            WinPeImageSource.LocalMedia => PlanLocalMedia(snapshot, diskPlan, config, context, recoveryMb, secondaryLabels),
            WinPeImageSource.DownloadEsd => PlanDownloadEsd(snapshot, diskPlan, config, context, recoveryMb, secondaryLabels),
            _ => Fail($"Origem de imagem não suportada: '{config.Image.Source}'."),
        };

        return sectorWarning is not null && plan.IsSuccess && plan.Value is not null
            ? OperationResults.Ok(plan.Value with { Warnings = [.. plan.Value.Warnings, sectorWarning] })
            : plan;
    }

    /// <summary>
    /// Espaço exigido antes de WP_STAGE: EFI, MSR e Windows são criados ali e o Windows só é estendido depois que ela sai.
    /// </summary>
    internal static long RequiredBytesBeforeStage(int systemPartitionMb) =>
        ((long)systemPartitionMb + WinPeDiskpartScriptBuilder.MsrPartitionMb + MinimumWindowsPartitionMb) * BytesPerMiB;

    /// <summary>
    /// Verifica se alguma letra de unidade necessária (S, W, T, R) está em uso por volume que não será liberado
    /// antes do passo que a atribui.
    /// </summary>
    internal static OperationResult ValidateRequiredDriveLettersAvailable(
        WinPeDiskProbeSnapshot snapshot,
        int osDiskNumber,
        bool needsStageLetter,
        char? existingStageLetterOnOsDisk,
        bool needsRecoveryLetter)
    {
        var requiredLetters = new List<char>
        {
            WinPeDiskpartScriptBuilder.DefaultSystemLetter,
            WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
        };

        if (needsRecoveryLetter)
            requiredLetters.Add(WinPeDiskpartScriptBuilder.DefaultRecoveryLetter);

        if (needsStageLetter)
            requiredLetters.Add(WinPeDiskpartScriptBuilder.DefaultStageLetter);

        var volumeDisks = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var vol in snapshot.Volumes)
        {
            var root = WinPeDiskSelector.NormalizeVolumeRoot(vol.RootPath);
            if (root is null)
                continue;

            if (!volumeDisks.TryGetValue(root, out var set))
            {
                set = [];
                volumeDisks[root] = set;
            }

            foreach (var n in vol.DiskNumbers)
                set.Add(n);
        }

        foreach (var disk in snapshot.Disks)
        {
            foreach (var rawRoot in disk.VolumeRoots)
            {
                var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
                if (root is null)
                    continue;

                if (!volumeDisks.TryGetValue(root, out var set))
                {
                    set = [];
                    volumeDisks[root] = set;
                }

                set.Add(disk.DiskNumber);
            }
        }

        foreach (var letter in requiredLetters)
        {
            var root = $"{letter}:\\";
            if (!volumeDisks.TryGetValue(root, out var owners))
                continue;

            var exclusivelyOnOsDisk = owners.Count == 1 && owners.Contains(osDiskNumber);

            // Em stageOnTargetDisk normal (novo shrink), T: é atribuída ANTES de apagar as partições antigas,
            // portanto não pode estar em uso em NENHUM volume (nem no próprio disco do SO).
            if (letter == WinPeDiskpartScriptBuilder.DefaultStageLetter)
            {
                if (existingStageLetterOnOsDisk.HasValue
                    && char.ToUpperInvariant(existingStageLetterOnOsDisk.Value) == letter
                    && exclusivelyOnOsDisk)
                {
                    continue;
                }

                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Abortado antes de alterar discos: a letra '{root}' necessária para WP_STAGE já está em uso.");
            }

            // S:, W: e R: só podem estar em uso se pertencerem exclusivamente ao disco do SO (serão liberadas na limpeza).
            if (!exclusivelyOnOsDisk)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Abortado antes de alterar discos: a letra '{root}' necessária para o layout GPT já está em uso por um volume que não será liberado.");
            }
        }

        return OperationResult.Ok();
    }

    private static OperationResult<WinPePartitionPlan> PlanLocalMedia(
        WinPeDiskProbeSnapshot snapshot,
        WinPeDiskSelectionPlan diskPlan,
        WinPeAutonomousConfig config,
        WinPePartitionPlanningContext context,
        int? recoveryMb,
        IReadOnlyList<string> secondaryLabels)
    {
        var localImage = context.LocalImage;
        if (localImage is null
            || string.IsNullOrWhiteSpace(localImage.ImagePath)
            || !Path.IsPathFullyQualified(localImage.ImagePath)
            || localImage.SizeBytes <= 0)
        {
            return Fail("Imagem local não localizada ou inválida. Localize e valide a imagem antes de particionar.");
        }

        if (localImage.Format == WinPeLocalImageFormat.Swm && localImage.SplitPartPaths.Count < 2)
            return Fail("Sequência .swm inválida: informe todas as partes validadas antes de particionar.");

        var imageVolumeRoot = WinPeDiskSelector.NormalizeVolumeRoot(localImage.ImagePath);
        if (imageVolumeRoot is not null && IsVolumeOnAnyTargetDisk(imageVolumeRoot, diskPlan))
        {
            return Fail(
                $"Segurança: a imagem local '{localImage.ImagePath}' reside em um disco selecionado para formatação.");
        }

        var letterCheck = ValidateRequiredDriveLettersAvailable(
            snapshot,
            diskPlan.OsDisk.DiskNumber,
            needsStageLetter: false,
            existingStageLetterOnOsDisk: null,
            needsRecoveryLetter: recoveryMb.HasValue);
        if (!letterCheck.IsSuccess)
            return Fail(letterCheck.Message!);

        var spaceCheck = ValidateTargetDiskSpace(diskPlan.OsDisk, config.Disk, recoveryMb, extraRequiredMb: 0);
        if (!spaceCheck.IsSuccess)
            return Fail(spaceCheck.Message!);

        var steps = new List<WinPePartitionStep>
        {
            // Confirma existência e tamanho do arquivo local (e partes .swm) ANTES da contagem regressiva.
            new(
                Kind: WinPePartitionStepKind.VerifyLocalImage,
                Description: $"Confirmar existência e tamanho da imagem local '{localImage.FileName}' antes da contagem regressiva.",
                IsDestructive: false,
                ImagePath: localImage.ImagePath,
                SplitPartPaths: localImage.SplitPartPaths,
                ExpectedSizeBytes: localImage.SizeBytes),
        };

        AddCountdownStep(steps, config.Safety.CountdownSeconds);
        AddRevalidateStep(steps, diskPlan.OsDisk, "Revalidar identidade do disco do Windows antes de limpar.");
        AddCleanGptOsStep(steps, diskPlan.OsDisk, config.Disk.SystemPartitionMb, recoveryMb);
        AddSecondaryDiskSteps(steps, diskPlan.SecondaryDisksToWipe, secondaryLabels);

        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.ApplyImage,
            Description: $"Aplicar imagem local '{localImage.FileName}' em {WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\.",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            ImagePath: localImage.ImagePath,
            SplitPartPaths: localImage.SplitPartPaths,
            ExpectedHash: localImage.Sha256,
            ExpectedSizeBytes: localImage.SizeBytes));

        return OperationResults.Ok(new WinPePartitionPlan(
            Strategy: WinPePartitionStrategyResolved.LocalMedia,
            OsDisk: diskPlan.OsDisk,
            SecondaryDisks: diskPlan.SecondaryDisksToWipe,
            ResolvedLayout: WinPePartitionLayout.Gpt,
            RequiredStageMb: 0,
            Steps: steps,
            Warnings: []));
    }

    private static OperationResult<WinPePartitionPlan> PlanDownloadEsd(
        WinPeDiskProbeSnapshot snapshot,
        WinPeDiskSelectionPlan diskPlan,
        WinPeAutonomousConfig config,
        WinPePartitionPlanningContext context,
        int? recoveryMb,
        IReadOnlyList<string> secondaryLabels)
    {
        var strategy = config.Image.Download.Strategy;

        if (strategy == WinPeDownloadStrategy.StageOnTargetDisk && context.StageRecovery is not null)
        {
            return PlanStageResume(snapshot, diskPlan, config, context, recoveryMb, secondaryLabels);
        }

        if (!context.NetworkVerified)
        {
            return Fail(
                "A rede precisa ser verificada antes de qualquer alteração em disco ou partição (inclusive antes do SHRINK).");
        }

        var image = context.DownloadImage;
        if (image is null
            || image.SizeBytes <= 0
            || !WindowsImageSource.IsTrusted(image.Source)
            || !WindowsImageSource.IsSafeFileName(image.FileName)
            || !WindowsImageSource.IsHash(image.Hash))
        {
            return Fail("Imagem ESD do catálogo não identificada ou inválida. Identifique a imagem antes de particionar.");
        }

        var requiredStageMb = CalculateRequiredStageMb(image.SizeBytes);
        var spaceCheck = ValidateTargetDiskSpace(diskPlan.OsDisk, config.Disk, recoveryMb, requiredStageMb);
        if (!spaceCheck.IsSuccess)
            return Fail(spaceCheck.Message!);

        if (strategy == WinPeDownloadStrategy.WipeThenDownload)
        {
            var wipeLetters = ValidateRequiredDriveLettersAvailable(
                snapshot,
                diskPlan.OsDisk.DiskNumber,
                needsStageLetter: false,
                existingStageLetterOnOsDisk: null,
                needsRecoveryLetter: recoveryMb.HasValue);
            if (!wipeLetters.IsSuccess)
                return Fail(wipeLetters.Message!);

            return PlanWipeThenDownload(
                WinPePartitionStrategyResolved.WipeThenDownload,
                diskPlan,
                config,
                image,
                requiredStageMb,
                recoveryMb,
                secondaryLabels,
                WipeCacheFolderName,
                warnings: []);
        }

        if (diskPlan.OsDisk.PartitionCount == 0 || diskPlan.OsDisk.PartitionStyle == WinPeDiskPartitionStyle.Raw)
        {
            var emptyLetters = ValidateRequiredDriveLettersAvailable(
                snapshot,
                diskPlan.OsDisk.DiskNumber,
                needsStageLetter: false,
                existingStageLetterOnOsDisk: null,
                needsRecoveryLetter: recoveryMb.HasValue);
            if (!emptyLetters.IsSuccess)
                return Fail(emptyLetters.Message!);

            return PlanWipeThenDownload(
                WinPePartitionStrategyResolved.StageOnEmptyTargetDisk,
                diskPlan,
                config,
                image,
                requiredStageMb,
                recoveryMb,
                secondaryLabels,
                WinPeStageState.DefaultFolderName,
                warnings: ["Disco alvo sem partições existentes; criando layout GPT diretamente para download em W:\\_WinProvisionStage."]);
        }

        var shrinkAssessment = FindShrinkablePartition(diskPlan.OsDisk, context, image, requiredStageMb, config.Disk.SystemPartitionMb);
        if (!shrinkAssessment.IsSuccess || shrinkAssessment.Value is null)
        {
            var reason = shrinkAssessment.Message ?? "Não foi possível encolher a partição existente para criar WP_STAGE.";
            if (!config.Image.Download.AllowFallbackToWipe)
            {
                return Fail(
                    $"Estratégia 'stageOnTargetDisk' bloqueada sem apagar o disco: {reason} " +
                    "(ative 'allowFallbackToWipe' explicitamente na configuração se desejar limpar antes de baixar).");
            }

            var fallbackLetters = ValidateRequiredDriveLettersAvailable(
                snapshot,
                diskPlan.OsDisk.DiskNumber,
                needsStageLetter: false,
                existingStageLetterOnOsDisk: null,
                needsRecoveryLetter: recoveryMb.HasValue);
            if (!fallbackLetters.IsSuccess)
                return Fail(fallbackLetters.Message!);

            return PlanWipeThenDownload(
                WinPePartitionStrategyResolved.WipeThenDownloadFallback,
                diskPlan,
                config,
                image,
                requiredStageMb,
                recoveryMb,
                secondaryLabels,
                WipeCacheFolderName,
                warnings: [$"Fallback explícito para 'wipeThenDownload' ativado porque o encolhimento não foi possível: {reason}"]);
        }

        var stageLetters = ValidateRequiredDriveLettersAvailable(
            snapshot,
            diskPlan.OsDisk.DiskNumber,
            needsStageLetter: true,
            existingStageLetterOnOsDisk: null,
            needsRecoveryLetter: recoveryMb.HasValue);
        if (!stageLetters.IsSuccess)
            return Fail(stageLetters.Message!);

        return PlanStageWithShrink(
            diskPlan,
            config,
            context,
            image,
            shrinkAssessment.Value,
            requiredStageMb,
            recoveryMb,
            secondaryLabels);
    }

    private static OperationResult<WinPePartitionPlan> PlanStageWithShrink(
        WinPeDiskSelectionPlan diskPlan,
        WinPeAutonomousConfig config,
        WinPePartitionPlanningContext context,
        WindowsImage image,
        WinPeExistingPartitionInfo shrinkPartition,
        int requiredStageMb,
        int? recoveryMb,
        IReadOnlyList<string> secondaryLabels)
    {
        var existingPartitions = context.OsDiskExistingPartitions!;
        var oldPartitionIds = new List<Guid>(existingPartitions.Count);
        var seenIds = new HashSet<Guid>();
        foreach (var part in existingPartitions)
        {
            if (part.PartitionId == Guid.Empty)
                return Fail("Todas as partições existentes do disco alvo devem possuir um PartitionId GPT válido.");
            if (!seenIds.Add(part.PartitionId))
                return Fail($"PartitionId GPT duplicado nas partições existentes: '{part.PartitionId}'.");
            oldPartitionIds.Add(part.PartitionId);
        }

        var existingRoot = WinPeDiskSelector.NormalizeVolumeRoot(shrinkPartition.VolumeRoot)!;
        var sourceVolumeLetter = existingRoot[0];
        var initialDownloadDir = Path.Combine(existingRoot, WinPeStageState.DefaultFolderName);
        var initialDownloadedFile = Path.Combine(initialDownloadDir, image.FileName);
        var stageLetter = WinPeDiskpartScriptBuilder.DefaultStageLetter;
        var stageRoot = $"{stageLetter}:\\";
        var stageFolder = Path.Combine(stageRoot, WinPeStageState.DefaultFolderName);
        var stagedImageFile = Path.Combine(stageFolder, image.FileName);

        var steps = new List<WinPePartitionStep>();

        // 1. Download na partição NTFS existente ANTES de qualquer alteração em partições.
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.DownloadImage,
            Description: $"Baixar e verificar '{image.FileName}' em '{initialDownloadDir}' sem alterar partições.",
            IsDestructive: false,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            DestinationDirectory: initialDownloadDir,
            ImagePath: initialDownloadedFile,
            DownloadImage: image,
            ExpectedHash: image.Hash,
            ExpectedSizeBytes: image.SizeBytes));

        // 2. Contagem regressiva cancelável antes do primeiro passo que altera partições.
        AddCountdownStep(steps, config.Safety.CountdownSeconds);

        // 3. Revalidar disco do SO imediatamente antes do SHRINK.
        AddRevalidateStep(steps, diskPlan.OsDisk, "Revalidar identidade do disco do Windows antes de encolher e criar WP_STAGE.");

        // 4. Encolher volume NTFS existente (SELECT VOLUME validado contra PartitionId) e criar WP_STAGE (T:).
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.ShrinkAndCreateStagePartition,
            Description: $"Encolher volume {sourceVolumeLetter}: (GUID {shrinkPartition.PartitionId}) em {requiredStageMb} MiB e criar WP_STAGE ({stageLetter}:).",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            TargetPartitionId: shrinkPartition.PartitionId,
            SourceVolumeLetter: sourceVolumeLetter,
            SizeMb: requiredStageMb,
            StageVolumeLetter: stageLetter,
            VolumeLabel: WinPeDiskpartScriptBuilder.StageVolumeLabel,
            ExpectedMinimumPartitionsAfter: existingPartitions.Count + 1,
            ExpectedVolumeRootAfter: stageRoot));

        // 5. Copiar ESD validado para WP_STAGE, gravar stage-state.json (com PartitionId), conferir hash e limpar cópia antiga.
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.StageImageToPartition,
            Description: $"Copiar e validar '{image.FileName}' em {stageRoot}{WinPeStageState.DefaultFolderName}.",
            IsDestructive: false,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            StageVolumeLetter: stageLetter,
            SourcePath: initialDownloadedFile,
            DestinationDirectory: stageFolder,
            ImagePath: stagedImageFile,
            DownloadImage: image,
            ExpectedHash: image.Hash,
            ExpectedSizeBytes: image.SizeBytes));

        // 6. Revalidar disco do SO imediatamente antes da exclusão seletiva por GUID (ponto de não retorno).
        AddRevalidateStep(steps, diskPlan.OsDisk, "Revalidar identidade do disco do Windows antes da exclusão seletiva por GUID GPT.");

        // 7. Remover seletivamente por GUID (IWinPeGptLayoutEditor) sem tocar em WP_STAGE e criar EFI/MSR/Windows.
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout,
            Description: $"Remover partições antigas por GUID GPT sem tocar em WP_STAGE ({stageLetter}:) e criar EFI/MSR/Windows.",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            PartitionIdsToDelete: oldPartitionIds,
            SystemPartitionMb: config.Disk.SystemPartitionMb,
            SystemVolumeLetter: WinPeDiskpartScriptBuilder.DefaultSystemLetter,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            StageVolumeLetter: stageLetter,
            ExpectedMinimumPartitionsAfter: 4,
            ExpectedVolumeRootAfter: $"{WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\"));

        // 8. Formatar discos secundários (cada um com RevalidateTarget imediatamente antes).
        AddSecondaryDiskSteps(steps, diskPlan.SecondaryDisksToWipe, secondaryLabels);

        // 9. Aplicar imagem via interface DISM lendo de WP_STAGE.
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.ApplyImage,
            Description: $"Aplicar imagem '{image.FileName}' de WP_STAGE ({stageLetter}:) em {WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\.",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            StageVolumeLetter: stageLetter,
            ImagePath: stagedImageFile,
            SplitPartPaths: [],
            ExpectedHash: image.Hash,
            ExpectedSizeBytes: image.SizeBytes));

        // 10. Somente após ApplyImage com sucesso: remover WP_STAGE, estender Windows e criar Recovery no final.
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.FinalizeRemoveStageAndExtend,
            Description: recoveryMb.HasValue
                ? $"Remover WP_STAGE ({stageLetter}:), estender {WinPeDiskpartScriptBuilder.DefaultWindowsLetter}: e criar Recovery ({recoveryMb.Value} MB)."
                : $"Remover WP_STAGE ({stageLetter}:) e estender {WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:.",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            StageVolumeLetter: stageLetter,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            RecoveryPartitionMb: recoveryMb,
            RecoveryVolumeLetter: recoveryMb.HasValue ? WinPeDiskpartScriptBuilder.DefaultRecoveryLetter : null,
            ExpectedMinimumPartitionsAfter: recoveryMb.HasValue ? 4 : 3,
            ExpectedVolumeRootAfter: recoveryMb.HasValue
                ? $"{WinPeDiskpartScriptBuilder.DefaultRecoveryLetter}:\\"
                : $"{WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\"));

        return OperationResults.Ok(new WinPePartitionPlan(
            Strategy: WinPePartitionStrategyResolved.StageOnTargetDisk,
            OsDisk: diskPlan.OsDisk,
            SecondaryDisks: diskPlan.SecondaryDisksToWipe,
            ResolvedLayout: WinPePartitionLayout.Gpt,
            RequiredStageMb: requiredStageMb,
            Steps: steps,
            Warnings: [],
            StagePartitionId: null,
            StageVolumeLetter: stageLetter));
    }

    private static OperationResult<WinPePartitionPlan> PlanStageResume(
        WinPeDiskProbeSnapshot snapshot,
        WinPeDiskSelectionPlan diskPlan,
        WinPeAutonomousConfig config,
        WinPePartitionPlanningContext context,
        int? recoveryMb,
        IReadOnlyList<string> secondaryLabels)
    {
        var recovery = context.StageRecovery!;
        if (recovery.DiskNumber != diskPlan.OsDisk.DiskNumber)
        {
            return Fail(
                $"Partição WP_STAGE encontrada no disco {recovery.DiskNumber}, mas o disco alvo do Windows é o disco {diskPlan.OsDisk.DiskNumber}.");
        }

        if (recovery.StagePartitionId == Guid.Empty)
            return Fail("PartitionId GPT de WP_STAGE inválido para retomada.");

        if (recovery.State.MediaId != config.MediaId)
            return Fail("O stage-state.json encontrado em WP_STAGE pertence a outra mídia (mediaId divergente).");

        if (diskPlan.OsDisk.PartitionStyle != WinPeDiskPartitionStyle.Gpt)
            return Fail("Retomada de WP_STAGE exige disco alvo em estilo GPT.");

        if (context.OsDiskExistingPartitions is null || context.OsDiskExistingPartitions.Count == 0)
            return Fail("Informe as partições existentes do disco alvo para executar a exclusão seletiva na retomada de WP_STAGE.");

        var letterCheck = ValidateRequiredDriveLettersAvailable(
            snapshot,
            diskPlan.OsDisk.DiskNumber,
            needsStageLetter: true,
            existingStageLetterOnOsDisk: recovery.StageVolumeLetter,
            needsRecoveryLetter: recoveryMb.HasValue);
        if (!letterCheck.IsSuccess)
            return Fail(letterCheck.Message!);

        var requiredStageMb = CalculateRequiredStageMb(recovery.State.SizeBytes);
        var spaceCheck = ValidateTargetDiskSpace(diskPlan.OsDisk, config.Disk, recoveryMb, requiredStageMb);
        if (!spaceCheck.IsSuccess)
            return Fail(spaceCheck.Message!);

        var partitionIdsToDelete = new List<Guid>();
        var seen = new HashSet<Guid>();
        foreach (var part in context.OsDiskExistingPartitions)
        {
            if (part.PartitionId == Guid.Empty)
                return Fail("Todas as partições existentes devem possuir PartitionId GPT válido.");
            if (!seen.Add(part.PartitionId))
                return Fail($"PartitionId GPT duplicado nas partições existentes: '{part.PartitionId}'.");
            if (part.PartitionId != recovery.StagePartitionId)
                partitionIdsToDelete.Add(part.PartitionId);
        }

        // Lista vazia é válida: a execução anterior parou depois de apagar as partições antigas e antes de criar as novas.
        var steps = new List<WinPePartitionStep>();
        AddCountdownStep(steps, config.Safety.CountdownSeconds);
        AddRevalidateStep(steps, diskPlan.OsDisk, "Revalidar identidade do disco do Windows antes de retomar a partir de WP_STAGE.");

        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout,
            Description: $"Retomada: remover partições antigas por GUID GPT sem tocar em WP_STAGE ({recovery.StagePartitionId}, {recovery.StageVolumeLetter}:) e criar EFI/MSR/Windows.",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            PreservePartitionId: recovery.StagePartitionId,
            PartitionIdsToDelete: partitionIdsToDelete,
            SystemPartitionMb: config.Disk.SystemPartitionMb,
            SystemVolumeLetter: WinPeDiskpartScriptBuilder.DefaultSystemLetter,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            StageVolumeLetter: recovery.StageVolumeLetter,
            ExpectedMinimumPartitionsAfter: 4,
            ExpectedVolumeRootAfter: $"{WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\"));

        AddSecondaryDiskSteps(steps, diskPlan.SecondaryDisksToWipe, secondaryLabels);

        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.ApplyImage,
            Description: $"Aplicar imagem '{recovery.State.EsdFileName}' recuperada de WP_STAGE ({recovery.StageVolumeLetter}:) em {WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\.",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            StageVolumeLetter: recovery.StageVolumeLetter,
            ImagePath: recovery.ImageFilePath,
            SplitPartPaths: [],
            ExpectedHash: recovery.State.Hash,
            ExpectedSizeBytes: recovery.State.SizeBytes));

        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.FinalizeRemoveStageAndExtend,
            Description: recoveryMb.HasValue
                ? $"Remover WP_STAGE ({recovery.StageVolumeLetter}:), estender {WinPeDiskpartScriptBuilder.DefaultWindowsLetter}: e criar Recovery ({recoveryMb.Value} MB)."
                : $"Remover WP_STAGE ({recovery.StageVolumeLetter}:) e estender {WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:.",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            StageVolumeLetter: recovery.StageVolumeLetter,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            RecoveryPartitionMb: recoveryMb,
            RecoveryVolumeLetter: recoveryMb.HasValue ? WinPeDiskpartScriptBuilder.DefaultRecoveryLetter : null,
            ExpectedMinimumPartitionsAfter: recoveryMb.HasValue ? 4 : 3,
            ExpectedVolumeRootAfter: recoveryMb.HasValue
                ? $"{WinPeDiskpartScriptBuilder.DefaultRecoveryLetter}:\\"
                : $"{WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\"));

        return OperationResults.Ok(new WinPePartitionPlan(
            Strategy: WinPePartitionStrategyResolved.StageOnTargetDiskResume,
            OsDisk: diskPlan.OsDisk,
            SecondaryDisks: diskPlan.SecondaryDisksToWipe,
            ResolvedLayout: WinPePartitionLayout.Gpt,
            RequiredStageMb: requiredStageMb,
            Steps: steps,
            Warnings: [$"Retomando instalação a partir de WP_STAGE já validada ({recovery.ImageFilePath})."],
            StagePartitionId: recovery.StagePartitionId,
            StageVolumeLetter: recovery.StageVolumeLetter));
    }

    private static OperationResult<WinPePartitionPlan> PlanWipeThenDownload(
        WinPePartitionStrategyResolved strategy,
        WinPeDiskSelectionPlan diskPlan,
        WinPeAutonomousConfig config,
        WindowsImage image,
        int requiredStageMb,
        int? recoveryMb,
        IReadOnlyList<string> secondaryLabels,
        string cacheFolderName,
        IReadOnlyList<string> warnings)
    {
        var windowsRoot = $"{WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\";
        var cacheDir = Path.Combine(windowsRoot, cacheFolderName);
        var imagePath = Path.Combine(cacheDir, image.FileName);

        var steps = new List<WinPePartitionStep>();
        AddCountdownStep(steps, config.Safety.CountdownSeconds);
        AddRevalidateStep(steps, diskPlan.OsDisk, "Revalidar identidade do disco do Windows antes de limpar.");
        AddCleanGptOsStep(steps, diskPlan.OsDisk, config.Disk.SystemPartitionMb, recoveryMb);

        // Em wipeThenDownload, baixa e verifica a imagem ANTES de formatar discos secundários.
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.DownloadImage,
            Description: $"Baixar e verificar '{image.FileName}' em '{cacheDir}'.",
            IsDestructive: false,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            DestinationDirectory: cacheDir,
            ImagePath: imagePath,
            DownloadImage: image,
            ExpectedHash: image.Hash,
            ExpectedSizeBytes: image.SizeBytes));

        AddSecondaryDiskSteps(steps, diskPlan.SecondaryDisksToWipe, secondaryLabels);

        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.ApplyImage,
            Description: $"Aplicar imagem '{image.FileName}' em {windowsRoot}.",
            IsDestructive: true,
            DiskNumber: diskPlan.OsDisk.DiskNumber,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            ImagePath: imagePath,
            SplitPartPaths: [],
            ExpectedHash: image.Hash,
            ExpectedSizeBytes: image.SizeBytes));

        if (config.Image.Download.DeleteCacheAfterApply)
        {
            steps.Add(new WinPePartitionStep(
                Kind: WinPePartitionStepKind.CleanupStageFolder,
                Description: $"Remover pasta temporária '{cacheDir}' após aplicação concluída.",
                IsDestructive: false,
                DiskNumber: diskPlan.OsDisk.DiskNumber,
                DestinationDirectory: cacheDir));
        }

        return OperationResults.Ok(new WinPePartitionPlan(
            Strategy: strategy,
            OsDisk: diskPlan.OsDisk,
            SecondaryDisks: diskPlan.SecondaryDisksToWipe,
            ResolvedLayout: WinPePartitionLayout.Gpt,
            RequiredStageMb: requiredStageMb,
            Steps: steps,
            Warnings: warnings));
    }

    private static OperationResult<WinPeExistingPartitionInfo> FindShrinkablePartition(
        WinPeDiskInfo osDisk,
        WinPePartitionPlanningContext context,
        WindowsImage image,
        int requiredStageMb,
        int systemPartitionMb)
    {
        if (osDisk.PartitionStyle != WinPeDiskPartitionStyle.Gpt)
        {
            return OperationResults.Fail<WinPeExistingPartitionInfo>(
                OperationErrorCode.InvalidArgument,
                $"O disco alvo está em '{osDisk.PartitionStyle}' (não é GPT) e não pode ser encolhido para manter o layout UEFI/GPT.");
        }

        if (context.HasBitLockerOnOsDisk)
        {
            return OperationResults.Fail<WinPeExistingPartitionInfo>(
                OperationErrorCode.InvalidArgument,
                "BitLocker detectado no disco alvo; não é possível encolher a partição com segurança.");
        }

        var partitions = context.OsDiskExistingPartitions;
        if (partitions is null || partitions.Count == 0)
        {
            return OperationResults.Fail<WinPeExistingPartitionInfo>(
                OperationErrorCode.InvalidArgument,
                "Nenhuma partição existente foi informada para avaliar o encolhimento (SHRINK QUERYMAX).");
        }

        if (partitions.Any(p => p.HasBitLocker))
        {
            return OperationResults.Fail<WinPeExistingPartitionInfo>(
                OperationErrorCode.InvalidArgument,
                "Partição com BitLocker detectada no disco alvo; não é possível encolher com segurança.");
        }

        // O ESD é baixado na partição antiga ANTES do shrink: exigir espaço livre >= imagem + WP_STAGE + folga
        // e MaxShrinkableMb >= WP_STAGE + tamanho da imagem.
        var imageSizeMb = CalculateImageSizeMb(image.SizeBytes);
        var requiredShrinkableMb = requiredStageMb + imageSizeMb;
        var requiredFreeBytes = image.SizeBytes
            + (requiredStageMb * BytesPerMiB)
            + (DownloadFreeSpaceSlackMb * BytesPerMiB);

        var ntfsCandidates = partitions
            .Where(p => p.IsNtfs
                && p.PartitionId != Guid.Empty
                && WinPeDiskSelector.NormalizeVolumeRoot(p.VolumeRoot) is { } root
                && !root.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (ntfsCandidates.Count == 0)
        {
            return OperationResults.Fail<WinPeExistingPartitionInfo>(
                OperationErrorCode.InvalidArgument,
                "Nenhuma partição NTFS montada com PartitionId GPT válido foi encontrada no disco alvo para criar WP_STAGE.");
        }

        // WP_STAGE nasce no fim da partição encolhida: o que vem antes dela precisa comportar o layout novo.
        var requiredBeforeStage = RequiredBytesBeforeStage(systemPartitionMb);
        var wellPlaced = ntfsCandidates
            .Where(p => osDisk.Partitions?.FirstOrDefault(e => e.PartitionId == p.PartitionId) is not { } entry
                || entry.StartingOffsetBytes + entry.LengthBytes - (requiredStageMb * BytesPerMiB) >= requiredBeforeStage)
            .ToList();
        if (wellPlaced.Count == 0)
        {
            return OperationResults.Fail<WinPeExistingPartitionInfo>(
                OperationErrorCode.InvalidArgument,
                $"Nenhuma partição NTFS deixaria {requiredBeforeStage / BytesPerMiB} MiB livres antes de WP_STAGE para criar EFI, MSR e Windows.");
        }

        var shrinkable = wellPlaced
            .Where(p => p.MaxShrinkableMb.HasValue
                && p.MaxShrinkableMb.Value >= requiredShrinkableMb
                && p.AvailableFreeBytes.HasValue
                && p.AvailableFreeBytes.Value >= requiredFreeBytes)
            .OrderByDescending(p => p.MaxShrinkableMb!.Value)
            .ThenByDescending(p => p.SizeBytes)
            .FirstOrDefault();

        if (shrinkable is null)
        {
            var maxFound = ntfsCandidates.Max(p => p.MaxShrinkableMb ?? 0);
            var maxFree = ntfsCandidates.Max(p => p.AvailableFreeBytes ?? 0);
            return OperationResults.Fail<WinPeExistingPartitionInfo>(
                OperationErrorCode.InvalidArgument,
                $"Espaço redutível/livre insuficiente na partição existente para baixar e criar WP_STAGE " +
                $"(necessário {requiredShrinkableMb} MiB redutíveis e {requiredFreeBytes / BytesPerMiB} MiB livres; " +
                $"encontrado {maxFound} MiB redutíveis e {maxFree / BytesPerMiB} MiB livres).");
        }

        return OperationResults.Ok(shrinkable);
    }

    private static OperationResult ValidateTargetDiskSpace(
        WinPeDiskInfo osDisk,
        WinPeDiskConfig diskConfig,
        int? recoveryMb,
        int extraRequiredMb)
    {
        var overheadMb = (long)diskConfig.SystemPartitionMb
            + WinPeDiskpartScriptBuilder.MsrPartitionMb
            + (recoveryMb ?? 0);
        var requiredMb = overheadMb + MinimumWindowsPartitionMb + extraRequiredMb;
        var requiredBytes = requiredMb * BytesPerMiB;

        if (osDisk.SizeBytes < requiredBytes)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Espaço insuficiente no disco do Windows (Disco {osDisk.DiskNumber}: {osDisk.SizeBytes / BytesPerMiB} MiB disponíveis, mínimo necessário com folga: {requiredMb} MiB).");
        }

        return OperationResult.Ok();
    }

    private static OperationResult ValidateNoProtectedDiskInPlan(
        WinPeDiskProbeSnapshot snapshot,
        WinPeDiskSelectionPlan diskPlan,
        WinPePartitionPlanningContext context)
    {
        var protectedNumbers = diskPlan.ProtectedDisks
            .Select(p => p.Disk.DiskNumber)
            .ToHashSet();

        var volumesByRoot = new Dictionary<string, WinPeVolumeInfo>(StringComparer.OrdinalIgnoreCase);
        var multiDiskNumbers = new HashSet<int>();
        foreach (var vol in snapshot.Volumes)
        {
            var root = WinPeDiskSelector.NormalizeVolumeRoot(vol.RootPath);
            if (root is null)
                continue;
            volumesByRoot[root] = vol;
            if (vol.SpansMultipleDisks)
            {
                foreach (var n in vol.DiskNumbers)
                    multiDiskNumbers.Add(n);
            }
        }

        void MarkProtectedVolume(string? rawPath)
        {
            var root = WinPeDiskSelector.NormalizeVolumeRoot(rawPath);
            if (root is null || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase))
                return;

            if (volumesByRoot.TryGetValue(root, out var vol))
            {
                foreach (var n in vol.DiskNumbers)
                    protectedNumbers.Add(n);
            }

            foreach (var disk in snapshot.Disks)
            {
                if (disk.VolumeRoots.Any(r => string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(r), root, StringComparison.OrdinalIgnoreCase)))
                    protectedNumbers.Add(disk.DiskNumber);
            }
        }

        MarkProtectedVolume(snapshot.BootRamdiskSourceDrive);
        MarkProtectedVolume(context.SelectionContext.ConfigMediaRoot);
        MarkProtectedVolume(context.SelectionContext.LocalImageSourceRoot);
        MarkProtectedVolume(context.SelectionContext.FfuDestinationRoot);
        if (context.LocalImage is not null)
            MarkProtectedVolume(context.LocalImage.ImagePath);

        foreach (var target in diskPlan.DisksToWipe)
        {
            if (protectedNumbers.Contains(target.DiskNumber))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Segurança: o disco {target.DiskNumber} é protegido (mídia, imagem, boot ou destino FFU) e nunca pode entrar no plano de particionamento.");
            }

            if (multiDiskNumbers.Contains(target.DiskNumber))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Segurança: o disco {target.DiskNumber} participa de um volume multi-disco e não pode entrar no plano.");
            }

            if (target.IsRemovableOrExternalBus
                || target.IsOffline
                || target.IsReadOnly
                || !WinPeDiskInfo.IsEligibleInternalBus(target.BusType))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Segurança: o disco {target.DiskNumber} não é um disco interno elegível gravável.");
            }
        }

        return OperationResult.Ok();
    }

    private static bool IsVolumeOnAnyTargetDisk(string normalizedRoot, WinPeDiskSelectionPlan diskPlan) =>
        diskPlan.DisksToWipe.Any(disk =>
            disk.VolumeRoots.Any(r =>
                string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(r), normalizedRoot, StringComparison.OrdinalIgnoreCase)));

    private static void AddCountdownStep(List<WinPePartitionStep> steps, int seconds)
    {
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.Countdown,
            Description: seconds > 0
                ? $"Aguardar contagem regressiva cancelável de {seconds}s antes de alterar partições."
                : "Confirmar passagem pela etapa de contagem regressiva (0s configurados).",
            IsDestructive: false,
            CountdownSeconds: seconds));
    }

    private static void AddRevalidateStep(List<WinPePartitionStep> steps, WinPeDiskInfo disk, string description)
    {
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.RevalidateTarget,
            Description: description,
            IsDestructive: false,
            DiskNumber: disk.DiskNumber,
            ExpectedTarget: WinPeDiskIdentity.FromDisk(disk)));
    }

    private static void AddCleanGptOsStep(
        List<WinPePartitionStep> steps,
        WinPeDiskInfo osDisk,
        int systemPartitionMb,
        int? recoveryMb)
    {
        var expectedPartitions = recoveryMb.HasValue ? 4 : 3;
        steps.Add(new WinPePartitionStep(
            Kind: WinPePartitionStepKind.CleanAndCreateOsLayout,
            Description: recoveryMb.HasValue
                ? $"Limpar disco {osDisk.DiskNumber}, converter para GPT e criar EFI ({systemPartitionMb} MB), MSR, Windows e Recovery ({recoveryMb.Value} MB)."
                : $"Limpar disco {osDisk.DiskNumber}, converter para GPT e criar EFI ({systemPartitionMb} MB), MSR e Windows.",
            IsDestructive: true,
            DiskNumber: osDisk.DiskNumber,
            SystemPartitionMb: systemPartitionMb,
            RecoveryPartitionMb: recoveryMb,
            SystemVolumeLetter: WinPeDiskpartScriptBuilder.DefaultSystemLetter,
            WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
            RecoveryVolumeLetter: recoveryMb.HasValue ? WinPeDiskpartScriptBuilder.DefaultRecoveryLetter : null,
            ExpectedMinimumPartitionsAfter: expectedPartitions,
            ExpectedVolumeRootAfter: $"{WinPeDiskpartScriptBuilder.DefaultWindowsLetter}:\\"));
    }

    private static void AddSecondaryDiskSteps(
        List<WinPePartitionStep> steps,
        IReadOnlyList<WinPeDiskInfo> secondaryDisks,
        IReadOnlyList<string> labels)
    {
        for (var i = 0; i < secondaryDisks.Count; i++)
        {
            var disk = secondaryDisks[i];
            var label = labels[i];

            AddRevalidateStep(
                steps,
                disk,
                $"Revalidar identidade do disco secundário {disk.DiskNumber} imediatamente antes de formatar.");

            steps.Add(new WinPePartitionStep(
                Kind: WinPePartitionStepKind.CleanAndCreateSecondaryDataDisk,
                Description: $"Limpar disco secundário {disk.DiskNumber}, converter para GPT e criar partição NTFS '{label}'.",
                IsDestructive: true,
                DiskNumber: disk.DiskNumber,
                VolumeLabel: label,
                ExpectedMinimumPartitionsAfter: 1));
        }
    }

    private static OperationResult<WinPePartitionPlan> Fail(string message) =>
        OperationResults.Fail<WinPePartitionPlan>(OperationErrorCode.InvalidArgument, message);
}
