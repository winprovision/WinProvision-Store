using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>Etapas mostradas na tela de andamento do WinPE, na ordem em que aparecem.</summary>
public enum WinPeUiStage
{
    Network,
    Backup,
    Disk,
    Download,
    Apply,
    Boot,
    Answer,
    Drivers,
    Restart,
}

/// <summary>Traduz as etapas e o progresso do agente para as etapas da tela.</summary>
public static class WinPeStageTracker
{
    public static WinPeUiStage? FromAgentStage(string stage) => stage switch
    {
        "network-and-clock" => WinPeUiStage.Network,
        "ffu-backup" => WinPeUiStage.Backup,
        "power-action" => WinPeUiStage.Restart,
        _ => null,
    };

    public static WinPeUiStage? FromProgress(string progressStage)
    {
        ArgumentNullException.ThrowIfNull(progressStage);

        if (progressStage.StartsWith("ffu.", StringComparison.Ordinal))
            return WinPeUiStage.Backup;
        if (progressStage.StartsWith("esd.", StringComparison.Ordinal))
            return WinPeUiStage.Download;
        if (progressStage.StartsWith("dism.", StringComparison.Ordinal))
            return WinPeUiStage.Apply;

        return progressStage switch
        {
            "postapply.boot" or "postapply.winre" or "postapply.stamp" => WinPeUiStage.Boot,
            "postapply.unattend" or "postapply.oem" => WinPeUiStage.Answer,
            "postapply.drivers" or "postapply.tweaks" => WinPeUiStage.Drivers,
            _ => FromPartitionStep(progressStage),
        };
    }

    /// <summary>Etapas deste plano, na ordem em que vão acontecer.</summary>
    /// <param name="usesNetwork">A rede é verificada nesta execução.</param>
    public static IReadOnlyList<WinPeUiStage> Order(WinPeAutonomousConfig config, WinPePartitionPlan plan, bool usesNetwork)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(plan);

        List<WinPeUiStage> order = [];
        void Add(WinPeUiStage stage)
        {
            if (!order.Contains(stage))
                order.Add(stage);
        }

        if (usesNetwork)
            Add(WinPeUiStage.Network);
        if (config.Ffu.Enabled)
            Add(WinPeUiStage.Backup);

        foreach (var step in plan.Steps)
        {
            if (FromPartitionStep($"partition.{step.Kind}") is { } stage)
                Add(stage);
        }

        Add(WinPeUiStage.Boot);
        if (config.AnswerFile.Mode != WinPeAnswerFileMode.None || config.Oem.Enabled)
            Add(WinPeUiStage.Answer);
        if (!string.IsNullOrEmpty(config.Drivers.RelativePath))
            Add(WinPeUiStage.Drivers);
        Add(WinPeUiStage.Restart);
        return order;
    }

    /// <summary>Passos de disco que rodam até o fim: cancelar no meio deixaria a tabela de partições pela metade.</summary>
    public static bool IsUninterruptible(string progressStage)
    {
        ArgumentNullException.ThrowIfNull(progressStage);
        return progressStage is "partition.ShrinkAndCreateStagePartition"
            or "partition.SelectiveDeleteAndCreateOsLayout"
            or "partition.CleanAndCreateOsLayout"
            or "partition.CleanAndCreateSecondaryDataDisk"
            or "partition.FinalizeRemoveStageAndExtend";
    }

    private static WinPeUiStage? FromPartitionStep(string progressStage)
    {
        const string prefix = "partition.";
        if (!progressStage.StartsWith(prefix, StringComparison.Ordinal)
            || !Enum.TryParse<WinPePartitionStepKind>(progressStage[prefix.Length..], out var kind))
        {
            return null;
        }

        return kind switch
        {
            WinPePartitionStepKind.DownloadImage => WinPeUiStage.Download,
            WinPePartitionStepKind.ApplyImage => WinPeUiStage.Apply,
            WinPePartitionStepKind.ShrinkAndCreateStagePartition
                or WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout
                or WinPePartitionStepKind.CleanAndCreateOsLayout
                or WinPePartitionStepKind.CleanAndCreateSecondaryDataDisk => WinPeUiStage.Disk,
            _ => null,
        };
    }
}
