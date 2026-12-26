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
