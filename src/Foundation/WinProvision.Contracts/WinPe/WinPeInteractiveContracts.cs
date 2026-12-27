using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>
/// Disco exibido no modo interativo; só os <see cref="Selectable"/> podem receber o Windows.
/// <see cref="Warning"/> não impede a escolha: a pessoa decide e confirma digitando APAGAR.
/// </summary>
public sealed record WinPeDiskOption(WinPeDiskInfo Disk, bool Selectable, string? BlockedReason = null, string? Warning = null);

/// <summary>Dados para o usuário escolher o disco do Windows e o que mais será apagado.</summary>
/// <param name="Error">Por que a escolha anterior não pôde ser usada.</param>
/// <param name="CanGoBack">Há uma pergunta anterior para a qual voltar (edição).</param>
public sealed record WinPeDiskQuestion(
    IReadOnlyList<WinPeDiskOption> Disks,
    WinPeWipeScope DefaultWipeScope,
    string? Error = null,
    bool CanGoBack = false);

/// <summary>O que o usuário pediu na tela de disco.</summary>
public enum WinPeDiskAction
{
    Choose,
    Back,
    /// <summary>Sondar os discos de novo.</summary>
    Refresh,
}

/// <summary>Escolha de disco feita no WinPE. Disco e escopo só valem com <see cref="WinPeDiskAction.Choose"/>.</summary>
public sealed record WinPeDiskAnswer(int OsDiskNumber, WinPeWipeScope WipeScope, WinPeDiskAction Action = WinPeDiskAction.Choose);

/// <summary>Resposta da revisão final.</summary>
public enum WinPeConfirmChoice
{
    Erase,
    /// <summary>Voltar à escolha do disco sem alterar nada.</summary>
    Back,
}

/// <summary>
/// Perguntas do modo interativo. Hoje é um assistente em terminal; uma interface gráfica do WinPE
/// pode implementar o mesmo contrato sem mudar o agente. Desistir devolve resultado cancelado.
/// </summary>
public interface IWinPeInteractiveSession
{
    Task<OperationResult<string>> AskEditionAsync(string defaultEditionId, CancellationToken cancellationToken = default);

    Task<OperationResult<WinPeDiskAnswer>> AskDiskAsync(WinPeDiskQuestion question, CancellationToken cancellationToken = default);

    /// <summary>Última barreira antes de apagar: só devolve <see cref="WinPeConfirmChoice.Erase"/> com confirmação digitada.</summary>
    Task<OperationResult<WinPeConfirmChoice>> ConfirmEraseAsync(WinPePartitionPlan plan, CancellationToken cancellationToken = default);
}

/// <summary>Plano já resolvido, com a configuração efetiva (inclui as escolhas do modo interativo).</summary>
public sealed record WinPeReadyPlan(
    WinPeAutonomousConfig Config,
    WinPeDiskSelectionPlan DiskPlan,
    WinPePartitionPlan Plan);

/// <summary>Ganchos opcionais para uma interface acompanhar o agente. Podem ser chamados de qualquer thread.</summary>
public sealed record WinPeAgentObserver(
    Action<WinPeLoadedMediaConfig>? ConfigLoaded = null,
    Action<WinPeReadyPlan>? PlanReady = null,
    Action<OperationProgress>? Progress = null);
