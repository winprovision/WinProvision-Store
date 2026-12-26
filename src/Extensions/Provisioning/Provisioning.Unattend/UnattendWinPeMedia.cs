namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Arquivos de uma mídia WinPE própria, em que o <c>pe.cmd</c> vai dentro do <c>boot.wim</c>.</summary>
public sealed record UnattendWinPeMediaFiles(ReadOnlyMemory<byte> AnswerFile, ReadOnlyMemory<byte> PeScript);

public static class UnattendWinPeMedia
{
    /// <summary>Nome que o <c>pe.cmd</c> procura na raiz das unidades.</summary>
    public const string AnswerFileName = "autounattend.xml";

    public static UnattendWinPeMediaFiles Build(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.DiskAndPe.PeMode is not (UnattendPeMode.GeneratedScript or UnattendPeMode.CustomScript))
            throw new UnattendException("A mídia WinPE exige um plano com script de PE (gerado ou próprio).");

        return new(
            UnattendXmlBuilder.BuildBytes(plan, new UnattendWinPeBuildOptions(ScriptStartedByImage: true)),
            UnattendWinPeScriptBuilder.BuildScriptBytes(plan));
    }
}
