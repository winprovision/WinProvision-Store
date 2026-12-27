using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>
/// Disco exibido no modo interativo; só os <see cref="Selectable"/> podem receber o Windows.
/// <see cref="Warning"/> não impede a escolha: a pessoa decide e confirma digitando APAGAR.
/// </summary>
public sealed record WinPeDiskOption(WinPeDiskInfo Disk, bool Selectable, string? BlockedReason = null, string? Warning = null);

/// <summary>Dados para o usuário escolher o disco do Windows e o que mais será apagado.</summary>
public sealed record WinPeDiskQuestion(IReadOnlyList<WinPeDiskOption> Disks, WinPeWipeScope DefaultWipeScope);

/// <summary>Escolha de disco feita no WinPE.</summary>
public sealed record WinPeDiskAnswer(int OsDiskNumber, WinPeWipeScope WipeScope);

/// <summary>
/// Perguntas do modo interativo. Hoje é um assistente em terminal; uma interface gráfica do WinPE
/// pode implementar o mesmo contrato sem mudar o agente. Desistir devolve resultado cancelado.
/// </summary>
public interface IWinPeInteractiveSession
{
    Task<OperationResult<string>> AskEditionAsync(string defaultEditionId, CancellationToken cancellationToken = default);

    Task<OperationResult<WinPeDiskAnswer>> AskDiskAsync(WinPeDiskQuestion question, CancellationToken cancellationToken = default);

    /// <summary>Última barreira antes de apagar: só devolve sucesso com confirmação digitada.</summary>
    Task<OperationResult> ConfirmEraseAsync(WinPePartitionPlan plan, CancellationToken cancellationToken = default);
}

/// <summary>Plano já resolvido, com a configuração efetiva (inclui as escolhas do modo interativo).</summary>
public sealed record WinPeReadyPlan(
    WinPeAutonomousConfig Config,
    WinPeDiskSelectionPlan DiskPlan,
    WinPePartitionPlan Plan);

/// <summary>Ganchos opcionais para uma interface acompanhar o agente. Podem ser chamados de qualquer thread.</summary>
public sealed record WinPeAgentObserver(
    Action<WinPeAutonomousConfig>? ConfigLoaded = null,
    Action<WinPeReadyPlan>? PlanReady = null,
    Action<OperationProgress>? Progress = null);
