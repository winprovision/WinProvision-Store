using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>
/// Disco exibido no modo interativo; só os <see cref="Selectable"/> podem receber o Windows.
/// <see cref="Warning"/> não impede a escolha: a pessoa decide e confirma digitando APAGAR.
/// </summary>
public sealed record WinPeDiskOption(WinPeDiskInfo Disk, bool Selectable, string? BlockedReason = null, string? Warning = null);

/// <summary>Uma edição dentro da imagem local.</summary>
public sealed record WinPeImageEdition(int Index, string Name, string? EditionId, IReadOnlyList<string>? Languages = null);

/// <summary>De onde vem o Windows e qual edição instalar.</summary>
/// <param name="EditionIndex">Índice na imagem local; <see langword="null"/> resolve pelo EditionId.</param>
public sealed record WinPeSystemChoice(
    WinPeImageSource Source,
    string ReleaseId,
    string LanguageCode,
    string EditionId,
    int? EditionIndex = null);

/// <summary>Dados para o usuário escolher o sistema.</summary>
/// <param name="LoadCatalog">Imagens do catálogo oficial de uma versão; espera a rede na primeira chamada.</param>
/// <param name="AvailableReleases">Versões disponíveis (carregadas da mídia ou da cópia embutida).</param>
/// <param name="LocalImageName">Arquivo da imagem local encontrada; <see langword="null"/> quando não há.</param>
/// <param name="LocalEditions">Edições da imagem local; vazia quando não foi possível listá-las.</param>
/// <param name="Error">Por que a escolha anterior não pôde ser usada.</param>
/// <param name="RestrictToMediaImage">Quando verdadeiro, a imagem já está incluída na mídia e o modo interativo não oferece download nem opções ausentes.</param>
public sealed record WinPeSystemQuestion(
    WinPeSystemChoice Default,
    Func<WindowsReleaseInfo, CancellationToken, Task<OperationResult<IReadOnlyList<WindowsImage>>>> LoadCatalog,
    IReadOnlyList<WindowsReleaseInfo> AvailableReleases,
    string? LocalImageName = null,
    IReadOnlyList<WinPeImageEdition>? LocalEditions = null,
    string? Error = null,
    bool RestrictToMediaImage = false);

/// <summary>Dados para o usuário escolher o disco do Windows e o que mais será apagado.</summary>
/// <param name="Error">Por que a escolha anterior não pôde ser usada.</param>
/// <param name="CanGoBack">Há uma pergunta anterior para a qual voltar (sistema).</param>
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

/// <summary>O que, além do Windows, a instalação faz.</summary>
public sealed record WinPeExtrasChoice(
    bool FfuBackup,
    bool AnswerFile,
    bool Oem,
    bool Drivers,
    WinPePostInstallAction FinalAction);

/// <summary>Extras disponíveis. Um item sem suporte na mídia não deve ser mostrado.</summary>
/// <param name="Current">Valores iniciais, ou a escolha anterior ao voltar.</param>
/// <param name="HasFfuBackup">A mídia foi preparada com backup FFU.</param>
/// <param name="AnswerFileName">Arquivo de resposta carregado; <see langword="null"/> quando não há.</param>
/// <param name="HasOem">A mídia tem a pasta <c>$OEM$</c>.</param>
/// <param name="HasDrivers">A mídia tem a pasta de drivers para o Windows instalado.</param>
public sealed record WinPeExtrasQuestion(
    WinPeExtrasChoice Current,
    bool HasFfuBackup,
    string? AnswerFileName,
    bool HasOem,
    bool HasDrivers);

/// <summary>Resposta da tela de extras; com <paramref name="Back"/>, volta ao disco.</summary>
public sealed record WinPeExtrasAnswer(WinPeExtrasChoice Choice, bool Back = false);

/// <summary>Resposta da revisão final.</summary>
public enum WinPeConfirmChoice
{
    Erase,
    /// <summary>Voltar aos extras sem alterar nada.</summary>
    Back,
}

/// <summary>
/// Perguntas do modo interativo. Hoje é um assistente em terminal; uma interface gráfica do WinPE
/// pode implementar o mesmo contrato sem mudar o agente. Desistir devolve resultado cancelado.
/// </summary>
public interface IWinPeInteractiveSession
{
    Task<OperationResult<WinPeSystemChoice>> AskSystemAsync(WinPeSystemQuestion question, CancellationToken cancellationToken = default);

    Task<OperationResult<WinPeDiskAnswer>> AskDiskAsync(WinPeDiskQuestion question, CancellationToken cancellationToken = default);

    Task<OperationResult<WinPeExtrasAnswer>> AskExtrasAsync(WinPeExtrasQuestion question, CancellationToken cancellationToken = default);

    /// <summary>Última barreira antes de apagar: só devolve <see cref="WinPeConfirmChoice.Erase"/> com confirmação digitada.</summary>
    Task<OperationResult<WinPeConfirmChoice>> ConfirmEraseAsync(WinPePartitionPlan plan, CancellationToken cancellationToken = default);
}

/// <summary>Plano já resolvido, com a configuração efetiva (inclui as escolhas do modo interativo).</summary>
public sealed record WinPeReadyPlan(
    WinPeAutonomousConfig Config,
    WinPeDiskSelectionPlan DiskPlan,
    WinPePartitionPlan Plan);

/// <summary>O que o agente prepara enquanto a primeira tela já está aberta.</summary>
public enum WinPeStartupPart
{
    Drivers,
    Network,
}

public enum WinPeStartupState
{
    Running,
    Ready,
    Failed,
}

public sealed record WinPeStartupStatus(WinPeStartupPart Part, WinPeStartupState State);

/// <summary>Ganchos opcionais para uma interface acompanhar o agente. Podem ser chamados de qualquer thread.</summary>
public sealed record WinPeAgentObserver(
    Action<WinPeLoadedMediaConfig>? ConfigLoaded = null,
    Action<WinPeReadyPlan>? PlanReady = null,
    Action<OperationProgress>? Progress = null,
    Action<WinPeStartupStatus>? Startup = null);
