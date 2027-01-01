using WinProvision.Extensions.OfflinePackage;
using WinProvision.Core.Storage;
using WinProvision.Core.Process;
using WinProvision.Platform.Leftovers;
using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Gist;
using WinProvision.Contracts.Health;
using WinProvision.Contracts.Diagnostics;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Scheduling;
using WinProvision.Contracts.Settings;
using WinProvision.Contracts.Updates;
using WinProvision.Core.Ipc;
using WinProvision.Core.Elevation;
using WinProvision.Core.Tools;
using WinProvision.Orchestration;
using WinProvision.Platform.CloudBackup;
using WinProvision.Platform.LanDistribution;
using WinProvision.Providers.Provisioning.Orchestrator;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.WinProvisionCatalog.Catalog;

namespace WinProvision.Cli.Runtime;

/// <summary>Bootstrap e saúde dos motores, por identificador canônico de provedor.</summary>
public interface ICliEngines
{
    Task<OperationResult<bool>> CheckHealthAsync(string providerId, CancellationToken cancellationToken);

    Task<OperationResult> ProvisionAsync(string providerId, IProgress<OperationProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>O que <c>apply</c> de um perfil declarativo precisa.</summary>
public sealed record ProfileServices(ProvisioningRunner Runner, IProfileGitHubClient GitHub);

/// <summary>Dependências que o runner usa. Montado por <see cref="CliComposition"/> ou por testes.</summary>
/// <param name="Provisioning">Office: instalação, download, ODT e remoção. Nulo quando indisponível (testes).</param>
/// <param name="LogDirectory">Pasta dos logs de <c>apply</c>. Nula desativa o log em arquivo.</param>
/// <param name="Settings">Preferências gerais de <c>config</c>. Nulo quando indisponível.</param>
/// <param name="Logs">Leitura e limpeza de <c>logs</c>. Nulo quando indisponível.</param>
/// <param name="Diagnostics">Gerador do pacote <c>logs export</c>. Nulo quando indisponível.</param>
/// <param name="Scheduler">Agendamento de tarefas de manutenção de <c>schedule</c>. Nulo quando indisponível.</param>
/// <param name="SelfUpdate">Verificação e aplicação de <c>self-update</c>. Nulo quando indisponível.</param>
/// <param name="Backup">Backup local e em Gist de <c>backup</c> (BLOCO-25). Nulo quando indisponível.</param>
/// <param name="Lan">Distribuição LAN de <c>lan</c> (BLOCO-27). Nulo quando indisponível.</param>
/// <param name="CatalogStatus">Leitura somente-local do estado do cache do catálogo v3 para o <c>doctor</c> (BLOCO-413).</param>
/// <param name="Clock">Relógio usado pelo <c>doctor</c> para calcular a idade do catálogo (opcional; padrão <see cref="TimeProvider.System"/>).</param>
public sealed record CliServices(
    ProviderRegistry Registry,
    MultiProviderOrchestrator Packages,
    ICliEngines Engines,
    ProvisioningOrchestrator? Provisioning,
    IExecutionEnvironment Environment,
    string ToolsRoot,
    IToolLocator Tools,
    string? LogDirectory,
    string ExecutablePath,
    ISettingsStore? Settings = null,
    ILogReader? Logs = null,
    IDiagnosticsExporter? Diagnostics = null,
    ISchedulerService? Scheduler = null,
    IAppSelfUpdater? SelfUpdate = null,
    IBackupService? Backup = null,
    ILanDistributionService? Lan = null,
    IGitHubAuthService? GitHubAuth = null,
    IGistBackupService? Gists = null,
    ProfileServices? Profiles = null,
    ILeftoverService? Leftovers = null,
    Func<CatalogCacheStatus>? CatalogStatus = null,
    TimeProvider? Clock = null,
    IManagerHealthService? ManagerHealth = null)
{
    /// <summary>Pedido ao aplicativo aberto; nulo usa o canal real.</summary>
    public Func<string, CancellationToken, Task<AppReply?>>? AppChannel { get; init; }

    /// <summary>Com que o primeiro logon cria a tarefa sem elevação.</summary>
    public IProcessRunner? Processes { get; init; }

    /// <summary>Ferramentas de convidado que o <c>collection apply</c> instala numa máquina virtual; nulo: não instala.</summary>
    public VmGuestTools? GuestTools { get; init; }

    /// <summary>Caminho do <c>result.json</c> de <c>collection apply</c>; nulo usa <c>ProvisioningMediaLayout.InstalledAppResultPath</c>.</summary>
    public string? AppResultPath { get; init; }

    /// <summary>Abre a janela de andamento ligada ao pipe dado; falso quando ela não abre. Nulo: sem janela.</summary>
    public Func<string, bool>? ProgressWindow { get; init; }

    /// <summary>Como <see cref="ProgressWindow"/>, para a tela cheia do primeiro logon (<c>--setup-screen</c>).</summary>
    public Func<string, bool>? SetupScreen { get; init; }

    /// <summary>Espera entre as tentativas de um item de <c>collection apply</c>; nulo espera alguns segundos.</summary>
    public Func<CancellationToken, Task>? RetryDelay { get; init; }

    /// <summary>O processo é de outra conta que não a da sessão (UAC com outro administrador); nulo: não.</summary>
    public Func<bool>? ElevatedAsAnotherUser { get; init; }

    /// <summary>Se a conta que roda a CLI é de administrador, elevada ou não.</summary>
    public Func<bool>? IsAdministratorAccount { get; init; }

    /// <summary>Se este processo está elevado; nulo consulta o Windows. Elevado, os itens por usuário vão para um processo comum.</summary>
    public Func<bool>? IsPrivilegedProcess { get; init; }

    /// <summary>Elevação usada para registrar a retomada quando a conta não é administradora.</summary>
    public IElevationService? Elevation { get; init; }

    /// <summary>Script do primeiro logon da mídia WinPE; nulo usa o caminho padrão do Windows.</summary>
    public string? FirstRunScriptPath { get; init; }

    /// <summary>Impede a suspensão do computador até o descarte.</summary>
    public Func<IDisposable?>? KeepAwake { get; init; }

    /// <summary>Pasta da tarefa de retomada de <c>collection apply</c>; nulo usa <c>%WINDIR%\Setup\Scripts\WinProvisionCollectionResume</c>.</summary>
    public string? CollectionResumeDirectory { get; init; }
}
