using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Disk;

namespace WinProvision.PeUi;

/// <summary>
/// Liga o agente às telas: responde às perguntas do modo interativo, mostra a contagem regressiva
/// e acompanha o andamento. Os métodos das interfaces são chamados fora da thread da interface.
/// </summary>
internal sealed class PeUiController : IWinPeInteractiveSession, IWinPeCountdownGuard, IWinPeConsole
{
    private static readonly (WinPeUiStage Stage, string Title)[] DefaultStages =
    [
        (WinPeUiStage.Network, "Verificar rede"),
        (WinPeUiStage.Backup, "Backup FFU (opcional)"),
        (WinPeUiStage.Disk, "Preparar disco"),
        (WinPeUiStage.Download, "Baixar imagem"),
        (WinPeUiStage.Apply, "Aplicar Windows"),
        (WinPeUiStage.Boot, "Configurar inicialização"),
        (WinPeUiStage.Answer, "Arquivo de resposta e $OEM$"),
        (WinPeUiStage.Drivers, "Drivers"),
        (WinPeUiStage.Restart, "Reiniciar"),
    ];

    private readonly WinPeAgentOptions _options;
    private CancellationTokenSource _cts = new();
    private readonly ProgressPageViewModel _progress = new();
    private readonly Dictionary<WinPeUiStage, StageItem> _stages = [];
    private readonly SemaphoreSlim _rebootKey = new(0);
    private readonly ConcurrentQueue<string> _warnings = new();
    private readonly Stopwatch _speedClock = new();
    private long _speedBytes;
    private WinPeAutonomousConfig? _config;
    private WinPeReadyPlan? _plan;
    private WinPeDiskAnswer? _lastDisk;
    private WinPeSystemChoice? _lastSystem;
    private bool _skipFfu;
    private bool _uninterruptible;
    private WinPeStartupState? _networkStatus;
    private RelayCommand? _cancelCommand;
    private WinPeUiProfile _profile = new();
    private IReadOnlyList<WinPeDiskOption> _diskOptions = [];
    private volatile bool _cancelReboot;
    private volatile bool _rebooting;

    public PeUiController(WinPeAgentOptions options)
    {
        _options = options;
        Shell = new ShellViewModel
        {
            NetworkLabel = NetworkInterface.GetIsNetworkAvailable() ? "Rede" : "Sem rede",
            PowerLabel = new WindowsWinPeRuntimeEnvironment().IsOnBattery == true ? "Bateria" : "AC",
            OpenPromptCommand = new RelayCommand(OpenPrompt),
        };

        foreach (var (stage, title) in DefaultStages)
        {
            var item = new StageItem { Key = stage.ToString(), Title = title };
            _stages[stage] = item;
            _progress.Stages.Add(item);
        }

        ShowWait("Lendo a configuração...");
        Tick();
        DispatcherTimer.Run(Tick, TimeSpan.FromSeconds(5));
    }

    public ShellViewModel Shell { get; }
    public int ExitCode { get; private set; } = 1;
    public bool IsBusy { get; private set; }
    public event Action? CloseRequested;

    private bool IsInteractive => _config?.Mode == WinPeExecutionMode.Interactive;

    public void Start()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        WinPeAgentRunResult result;
        try
        {
            if (!_options.DryRun)
                File.WriteAllText(Program.StartedMarker, DateTime.Now.ToString("O", CultureInfo.InvariantCulture));

            var options = _options with { SkipFfuBackup = _skipFfu };
            using var host = WinPeAgentHost.Create(
                options,
                this,
                this,
                this,
                onStageStarted: stage => Post(() => Enter(WinPeStageTracker.FromAgentStage(stage), stage)),
                observer: new WinPeAgentObserver(
                    ConfigLoaded: loaded =>
                    {
                        var (profile, warning) = WinPeUiProfileLoader.LoadOrDefault(loaded.MediaRoot);
                        if (warning is not null)
                            WriteLine($"[WARN] {warning}");
                        Post(() =>
                        {
                            _profile = profile;
                            OnConfig(loaded.Config);
                        });
                    },
                    PlanReady: p =>
                    {
                        _plan = p;
                        Post(() => OnPlan(p));
                    },
                    Progress: p => Post(() => OnProgress(p)),
                    Startup: status => Post(() => OnStartup(status))),
                cancellationToken: _cts.Token);

            result = await host.Orchestrator.RunAsync(options, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = new WinPeAgentRunResult(false, _options.DryRun, 1, ex.Message);
        }

        Post(() => Finish(result));
    }

    private void Finish(WinPeAgentRunResult result)
    {
        IsBusy = false;
        ExitCode = result.ExitCode;
        SetUninterruptible(false);
        _cancelCommand = null;

        if (!result.Succeeded)
        {
            foreach (var item in _progress.Stages.Where(s => s.State == StageState.Running))
                Set(item, StageState.Failed);
        }

        var runtime = new WindowsWinPeRuntimeEnvironment();
        var logVolumes = !string.IsNullOrWhiteSpace(result.LogFilePath)
            ? GetLogTargetVolumes()
            : [];

        ResultPageViewModel? resultPage = null;
        RelayCommand? saveLog = null;
        if (!string.IsNullOrWhiteSpace(result.LogFilePath) && logVolumes.Count > 0)
        {
            var logFilePath = result.LogFilePath;
            var dismLogPath = runtime.DismLogPath;
            saveLog = new RelayCommand(
                () =>
                {
                    if (resultPage?.SelectedLogVolume is not { } target)
                        return;

                    var copy = WinPeLogExport.Copy(logFilePath, dismLogPath, target.Root, DateTimeOffset.Now);
                    if (copy.IsSuccess && copy.Value is not null)
                    {
                        resultPage.LogSaveIsError = false;
                        resultPage.LogSaveMessage = $"Registro salvo em: {copy.Value}";
                    }
                    else
                    {
                        resultPage.LogSaveIsError = true;
                        resultPage.LogSaveMessage = copy.Message ?? "Não foi possível salvar o registro.";
                    }
                },
                () => resultPage?.SelectedLogVolume is not null);
        }

        resultPage = new ResultPageViewModel
        {
            Succeeded = result.Succeeded,
            Title = result.Succeeded ? "Instalação concluída" : "A instalação não foi concluída",
            Message = result.Succeeded ? result.Message : (result.Reason ?? result.Message),
            TechnicalMessage = result.Message,
            DiskState = !result.Succeeded && !string.IsNullOrWhiteSpace(result.DiskState) ? result.DiskState : null,
            Warnings = result.Warnings ?? [],
            LogPath = result.LogFilePath,
            LogVolumes = logVolumes,
            SelectedLogVolume = logVolumes.Count > 0 ? logVolumes[0] : null,
            SaveLogCommand = saveLog,
        };

        if (saveLog is not null)
        {
            resultPage.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ResultPageViewModel.SelectedLogVolume))
                    saveLog.NotifyCanExecuteChanged();
            };
        }

        Shell.ShowSidebar = false;
        Shell.ShowFooter = true;
        Shell.Page = resultPage;
        _skipFfu |= result.FfuResult?.Outcome == WinPeFfuBackupOutcome.Captured;
        var close = new RelayCommand(() => CloseRequested?.Invoke());
        // Código 2: fora do WinPE, repetir não muda nada.
        if (result.Succeeded || result.ExitCode == 2)
            Buttons("Fechar", close);
        else
            Buttons("Tentar de novo", new RelayCommand(Retry), "Fechar", close);

        if (runtime.IsWinPe && !_options.DryRun && result.ExitCode != 2)
        {
            var rebooting = false;
            RelayCommand? reboot = null;
            reboot = new RelayCommand(
                () =>
                {
                    if (rebooting)
                        return;
                    rebooting = true;
                    reboot!.NotifyCanExecuteChanged();
                    resultPage.ActionError = null;
                    _ = Task.Run(async () =>
                    {
                        OperationResult powerResult;
                        try
                        {
                            var power = new WinPePowerActionService(new ProcessRunner(), this);
                            powerResult = await power.ExecuteAsync(WinPePostInstallAction.Reboot, 0, false).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            powerResult = OperationResult.Fail(OperationErrorCode.Unknown, ex.Message);
                        }

                        if (!powerResult.IsSuccess)
                        {
                            Post(() =>
                            {
                                rebooting = false;
                                reboot?.NotifyCanExecuteChanged();
                                resultPage.ActionError = powerResult.Message ?? "Não foi possível reiniciar o computador.";
                            });
                        }
                    });
                },
                () => !rebooting);
            Shell.BackText = "Reiniciar";
            Shell.BackCommand = reboot;
        }
    }

    /// <summary>Roda o agente de novo: ele sonda os discos outra vez e retoma a WP_STAGE, se houver.</summary>
    private void Retry()
    {
        if (IsBusy)
            return;

        _cts.Dispose();
        _cts = new CancellationTokenSource();
        _cancelReboot = false;
        _rebooting = false;
        _cancelCommand = null;
        SetUninterruptible(false);
        _networkStatus = null;
        Shell.DriversLabel = null;
        _config = null;
        _plan = null;
        _speedClock.Reset();
        _warnings.Clear();
        _progress.Stages.Clear();
        foreach (var (stage, title) in DefaultStages)
        {
            var item = _stages[stage];
            item.Title = title;
            Set(item, StageState.Pending);
            item.Percent = 0;
            item.DetailLeft = item.DetailCenter = item.DetailRight = null;
            _progress.Stages.Add(item);
        }

        Shell.Steps.Clear();
        ShowWait("Lendo a configuração...");
        Start();
    }

    // ---- Andamento ----

    private void OnConfig(WinPeAutonomousConfig config)
    {
        _config = config;
        Shell.ModeLabel = IsInteractive ? "Modo interativo" : "Modo autônomo";
        if (!IsInteractive)
        {
            ShowProgress();
            return;
        }

        var titles = _profile.Steps;
        foreach (var (number, title) in new[]
        {
            (1, titles.System),
            (2, titles.Disk),
            (3, titles.Extras),
            (4, titles.Review),
            (5, titles.Install),
        })
        {
            Shell.Steps.Add(new WizardStep { Number = number, Title = title });
        }
        Shell.ShowSidebar = true;
        SetStep(1);
    }

    private void OnPlan(WinPeReadyPlan plan)
    {
        _progress.Summary.Clear();
        var disk = plan.Plan.OsDisk;
        _progress.Summary.Add(new Field("Disco de destino", DiskName(disk)));
        _progress.Summary.Add(new Field("Tipo / Tamanho", $"{TypeTag(disk)} · {Size(disk.SizeBytes)}"));
        _progress.Summary.Add(new Field("Sistema", SystemName(plan.Config)));
        _progress.Summary.Add(new Field("Idioma", Language(plan.Config)));
        _progress.Summary.Add(new Field("Resposta", AnswerName(plan.Config)));
        _progress.Summary.Add(new Field("Ação final", FinalAction(plan.Config)));

        _stages[WinPeUiStage.Restart].Title = plan.Config.Behavior.PostInstallAction switch
        {
            WinPePostInstallAction.Shutdown => "Desligar",
            WinPePostInstallAction.StayInWinPe => "Finalizar",
            _ => "Reiniciar",
        };

        var backup = _stages[WinPeUiStage.Backup];
        if (backup.State is StageState.Pending or StageState.Skipped)
            Set(backup, plan.Config.Ffu.Enabled && !_skipFfu ? StageState.Pending : StageState.Skipped);

        var download = _stages[WinPeUiStage.Download];
        if (download.State is StageState.Pending or StageState.Skipped)
            Set(download, plan.Config.Image.Source == WinPeImageSource.DownloadEsd ? StageState.Pending : StageState.Skipped);

        // A consulta do catálogo pode ter testado a rede antes de a origem virar imagem local.
        var usesNetwork = plan.Config.Image.Source == WinPeImageSource.DownloadEsd
            || (plan.Config.Ffu.Enabled && !_skipFfu && plan.Config.Ffu.Destination.Mode == WinPeFfuDestinationMode.NetworkShare);
        var network = _stages[WinPeUiStage.Network];
        if (!usesNetwork)
            Set(network, StageState.Skipped);
        else if (network.State == StageState.Skipped)
            Set(network, StageState.Pending);

        var order = WinPeStageTracker.Order(plan.Config, plan.Plan, usesNetwork);
        _progress.Stages.Clear();
        foreach (var stage in order)
            _progress.Stages.Add(_stages[stage]);
    }

    private void Enter(WinPeUiStage? stage, string agentStage)
    {
        if (agentStage switch
            {
                "prepare-session" => "Preparando o ambiente e carregando drivers...",
                "network-and-clock" => "Verificando a rede e o relógio...",
                "identify-image" => "Consultando o catálogo do Windows...",
                "probe-and-select-disks" => "Procurando os discos...",
                _ => null,
            } is { } waiting)
        {
            UpdateWait(waiting);
        }

        if (agentStage == "identify-image" && _stages[WinPeUiStage.Network].State == StageState.Running)
            Set(_stages[WinPeUiStage.Network], StageState.Done);

        if (stage is { } value)
            Activate(value);
    }

    private void Activate(WinPeUiStage stage)
    {
        var item = _stages[stage];
        foreach (var other in _progress.Stages.Where(s => s != item && s.State == StageState.Running))
            Set(other, StageState.Done);
        if (item.State != StageState.Running)
        {
            item.IsIndeterminate = true;
            Set(item, StageState.Running);
        }
    }

    /// <summary>Mostra no topo o que o agente ainda está preparando.</summary>
    private void OnStartup(WinPeStartupStatus status)
    {
        if (status.Part == WinPeStartupPart.Drivers)
        {
            Shell.DriversLabel = status.State switch
            {
                WinPeStartupState.Running => "Carregando drivers...",
                WinPeStartupState.Failed => "Driver com falha",
                _ => "Drivers carregados",
            };
            return;
        }

        _networkStatus = status.State;
        Tick();
    }

    private void OnProgress(OperationProgress progress)
    {
        // A rede pode estar sendo testada em segundo plano enquanto o disco é alterado.
        if (!progress.Stage.StartsWith("network.", StringComparison.Ordinal))
            SetUninterruptible(WinPeStageTracker.IsUninterruptible(progress.Stage));

        if (progress.Stage.StartsWith("network.", StringComparison.Ordinal) && progress.Message is { } message)
        {
            if (Shell.Page is SystemPageViewModel system && system.IsLoading)
                system.LoadStatus = message;
            else
                UpdateWait(message);
            return;
        }

        if (progress.Stage == "partition.done")
        {
            Set(_stages[WinPeUiStage.Apply], StageState.Done);
            return;
        }

        if (WinPeStageTracker.FromProgress(progress.Stage) is not { } stage)
            return;

        Activate(stage);
        var item = _stages[stage];

        // Os percentuais dos passos de particionamento e pós-instalação são do total, não desta etapa.
        var ownPercent = progress.Stage.StartsWith("esd.", StringComparison.Ordinal)
            || progress.Stage.StartsWith("dism.", StringComparison.Ordinal)
            || progress.Stage.StartsWith("ffu.", StringComparison.Ordinal);
        if (ownPercent && progress.Percentage is { } percent)
        {
            item.IsIndeterminate = false;
            item.Percent = percent;
            // No download o canto direito mostra o tempo restante.
            if (progress.Stage != "esd.download")
                item.DetailRight = $"{percent:0}%";
        }

        if (progress.Stage == "esd.download" && progress.BytesProcessed is { } done && progress.TotalBytes is { } total)
            ShowSpeed(item, done, total);
    }

    private void ShowSpeed(StageItem item, long done, long total)
    {
        item.DetailLeft = $"{Size(done)} de {Size(total)}";
        if (!_speedClock.IsRunning || done < _speedBytes)
        {
            _speedBytes = done;
            _speedClock.Restart();
            return;
        }

        var seconds = _speedClock.Elapsed.TotalSeconds;
        if (seconds < 2)
            return;

        var speed = (done - _speedBytes) / seconds;
        _speedBytes = done;
        _speedClock.Restart();
        if (speed <= 0)
            return;

        item.DetailCenter = $"{(speed / 1048576).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')} MB/s";
        item.DetailRight = $"Tempo restante: {TimeSpan.FromSeconds((total - done) / speed):mm\\:ss}";
    }

    private static void Set(StageItem item, StageState state)
    {
        item.State = state;
        item.StateText = state switch
        {
            StageState.Running => "Em andamento",
            StageState.Done => "Concluído",
            StageState.Skipped => "Ignorado",
            StageState.Failed => "Falhou",
            _ => "Aguardando",
        };
        if (state != StageState.Running)
            item.IsIndeterminate = false;
    }

    private void SetUninterruptible(bool value)
    {
        if (_uninterruptible == value)
            return;

        _uninterruptible = value;
        _progress.IsUninterruptible = value;
        _cancelCommand?.NotifyCanExecuteChanged();
    }

    private void ShowProgress()
    {
        Shell.Page = _progress;
        Shell.ShowFooter = true;
        var armed = false;
        RelayCommand? cancel = null;
        cancel = new RelayCommand(
            () =>
            {
                // Cancelar no meio da gravação pede um segundo clique.
                if (!armed)
                {
                    armed = true;
                    Shell.SecondaryText = "Clique de novo para cancelar";
                    return;
                }

                Shell.SecondaryText = "Cancelando...";
                _cancelReboot = true;
                _cts.Cancel();
            },
            () => !_uninterruptible);
        _cancelCommand = cancel;
        Shell.SecondaryText = "Cancelar";
        Shell.SecondaryCommand = cancel;
        Shell.PrimaryText = null;
        Shell.PrimaryCommand = null;
        Shell.BackText = null;
    }

    // ---- Modo interativo ----

    public Task<OperationResult<WinPeSystemChoice>> AskSystemAsync(WinPeSystemQuestion question, CancellationToken cancellationToken = default) =>
        AskAsync<WinPeSystemChoice>(cancellationToken, answer =>
        {
            SetStep(1);

            IReadOnlyList<ReleaseOption> releases =
            [
                .. question.AvailableReleases.Select(r => new ReleaseOption(r, r.DisplayName)),
            ];

            var hasLocal = !string.IsNullOrWhiteSpace(question.LocalImageName);
            IReadOnlyList<WinPeImageEdition> localEditions = hasLocal && question.LocalEditions is { Count: > 0 } list ? list : [];
            var hasLocalList = localEditions.Count > 0;

            var restrictToMedia = question.RestrictToMediaImage && hasLocal;
            var preferredSource = restrictToMedia
                ? WinPeImageSource.LocalMedia
                : _lastSystem?.Source ?? question.Default.Source;
            if (preferredSource == WinPeImageSource.LocalMedia && !hasLocal)
                preferredSource = WinPeImageSource.DownloadEsd;

            var distinctLocalLanguages = localEditions
                .SelectMany(e => e.Languages ?? [])
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var mediaLanguageText = distinctLocalLanguages.Count > 0
                ? string.Join(", ", distinctLocalLanguages)
                : null;
            var isSingleFixedLocal = restrictToMedia && hasLocalList && localEditions.Count == 1 && distinctLocalLanguages.Count <= 1;

            var preferredReleaseId = _lastSystem?.ReleaseId ?? question.Default.ReleaseId;
            var initialReleaseItem = releases.FirstOrDefault(r => string.Equals(r.Value.Id, preferredReleaseId, StringComparison.OrdinalIgnoreCase))
                ?? releases.FirstOrDefault(r => r.Value.IsDefault && r.Value.OsFamily == WindowsReleaseCatalogDocument.Windows11Family)
                ?? releases[0];
            var preferredRelease = initialReleaseItem.Value;

            var preferredLanguage = _lastSystem?.LanguageCode ?? question.Default.LanguageCode;
            var preferredDownloadEdition = _lastSystem?.EditionId
                ?? (question.Default.Source == WinPeImageSource.DownloadEsd ? question.Default.EditionId : null);

            string? defaultLocalText = null;
            if (isSingleFixedLocal)
            {
                var single = localEditions[0];
                var label = FindProfileEditionLabel(single.EditionId)
                    ?? (!string.IsNullOrWhiteSpace(single.Name) ? single.Name : single.EditionId ?? $"Índice {single.Index}");
                defaultLocalText = label;
            }
            else if (!hasLocalList)
            {
                var label = FindProfileEditionLabel(question.Default.EditionId)
                    ?? (!string.IsNullOrWhiteSpace(question.Default.EditionId) ? question.Default.EditionId : null);
                defaultLocalText = (label, question.Default.EditionIndex) switch
                {
                    ({ } text, { } idx) => $"{text} (índice {idx})",
                    ({ } text, null) => text,
                    (null, { } idx) => $"Índice {idx}",
                    _ => "Edição padrão da imagem",
                };
            }

            var loadGeneration = 0;
            CancellationTokenSource? loadCts = null;
            CancellationTokenRegistration cancelRegistration = default;
            var leftScreen = false;
            var updatingCatalog = false;
            WindowsReleaseInfo? loadedRelease = null;
            IReadOnlyList<WindowsImage> currentX64Images = [];
            var localEditionByOption = new Dictionary<OptionItem, WinPeImageEdition>();

            void CancelLoad()
            {
                loadGeneration++;
                var cts = loadCts;
                loadCts = null;
                cts?.Cancel();
            }

            void Leave()
            {
                if (leftScreen)
                    return;
                leftScreen = true;
                cancelRegistration.Dispose();
                CancelLoad();
            }

            SystemPageViewModel? page = null;
            RelayCommand? next = null;

            bool CanAdvance()
            {
                if (page is null)
                    return false;

                if (page.IsDownloadSelected)
                {
                    return !page.IsLoading
                        && !page.HasLoadError
                        && page.SelectedRelease is not null
                        && !string.IsNullOrWhiteSpace(page.SelectedLanguage)
                        && page.DownloadEditions.Any(e => e.IsSelected);
                }

                return page.HasLocalImage && (!page.HasLocalEditionList || page.LocalEditions.Any(e => e.IsSelected));
            }

            void UpdateCanAdvance() => next?.NotifyCanExecuteChanged();

            void PopulateDownloadEditions(string? languageCode)
            {
                var previousUpdating = updatingCatalog;
                updatingCatalog = true;
                try
                {
                    page!.DownloadEditions.Clear();
                    if (string.IsNullOrWhiteSpace(languageCode))
                    {
                        page.HasDownloadEditions = false;
                        return;
                    }

                    var available = currentX64Images
                        .Where(img => string.Equals(img.LanguageCode.Trim(), languageCode.Trim(), StringComparison.OrdinalIgnoreCase))
                        .SelectMany(img => img.Editions)
                        .Select(WindowsImageCatalog.NormalizeEditionId)
                        .Where(id => !string.IsNullOrEmpty(id))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    var matched = _profile.Editions
                        .Select(e => (Id: WindowsImageCatalog.NormalizeEditionId(e.Id), e.Label))
                        .Where(e => !string.IsNullOrEmpty(e.Id) && available.Contains(e.Id))
                        .DistinctBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    foreach (var (id, label) in matched)
                    {
                        page.DownloadEditions.Add(Option(page.DownloadEditions, label, id, selected =>
                        {
                            preferredDownloadEdition = selected.Value;
                            UpdateCanAdvance();
                        }));
                    }

                    page.HasDownloadEditions = page.DownloadEditions.Count > 0;
                    if (page.DownloadEditions.Count > 0)
                    {
                        var normalizedPreferred = WindowsImageCatalog.NormalizeEditionId(preferredDownloadEdition);
                        var pick = page.DownloadEditions.FirstOrDefault(e =>
                                !string.IsNullOrEmpty(normalizedPreferred)
                                && string.Equals(e.Value, normalizedPreferred, StringComparison.OrdinalIgnoreCase))
                            ?? page.DownloadEditions.FirstOrDefault(e =>
                                string.Equals(e.Value, "Professional", StringComparison.OrdinalIgnoreCase))
                            ?? page.DownloadEditions[0];
                        pick.IsSelected = true;
                        preferredDownloadEdition = pick.Value;
                    }
                }
                finally
                {
                    updatingCatalog = previousUpdating;
                }

                UpdateCanAdvance();
            }

            void ApplyCatalogResult(WindowsReleaseInfo release, OperationResult<IReadOnlyList<WindowsImage>> result)
            {
                if (!result.IsSuccess || result.Value is null)
                {
                    loadedRelease = null;
                    currentX64Images = [];
                    page!.IsLoading = false;
                    page.LoadError = result.Message ?? "Não foi possível consultar o catálogo do Windows.";
                    UpdateCanAdvance();
                    return;
                }

                var x64 = result.Value
                    .Where(img => string.Equals(img.Architecture, "x64", StringComparison.OrdinalIgnoreCase)
                                  && !string.IsNullOrWhiteSpace(img.LanguageCode))
                    .ToList();

                if (x64.Count == 0)
                {
                    loadedRelease = null;
                    currentX64Images = [];
                    page!.IsLoading = false;
                    page.LoadError = "Nenhuma imagem x64 encontrada no catálogo para esta versão.";
                    UpdateCanAdvance();
                    return;
                }

                loadedRelease = release;
                currentX64Images = x64;

                var languages = x64
                    .Select(img => img.LanguageCode.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(code => code, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var chosenLanguage = languages.FirstOrDefault(l =>
                        !string.IsNullOrWhiteSpace(preferredLanguage)
                        && string.Equals(l, preferredLanguage.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? languages.FirstOrDefault(l =>
                        !string.IsNullOrWhiteSpace(question.Default.LanguageCode)
                        && string.Equals(l, question.Default.LanguageCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? languages[0];

                updatingCatalog = true;
                try
                {
                    page!.Languages.Clear();
                    foreach (var lang in languages)
                        page.Languages.Add(lang);
                    page.HasLanguages = page.Languages.Count > 0;
                    page.SelectedLanguage = chosenLanguage;
                    preferredLanguage = chosenLanguage;
                }
                finally
                {
                    updatingCatalog = false;
                }

                page.LoadError = null;
                page.IsLoading = false;
                PopulateDownloadEditions(chosenLanguage);
            }

            void StartLoad(WindowsReleaseInfo release)
            {
                CancelLoad();
                if (leftScreen || cancellationToken.IsCancellationRequested)
                    return;

                var generation = loadGeneration;
                var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                loadCts = cts;
                var token = cts.Token;

                loadedRelease = null;
                currentX64Images = [];
                updatingCatalog = true;
                try
                {
                    page!.Languages.Clear();
                    page.HasLanguages = false;
                    page.SelectedLanguage = null;
                    page.DownloadEditions.Clear();
                    page.HasDownloadEditions = false;
                }
                finally
                {
                    updatingCatalog = false;
                }

                var releaseLabel = releases.FirstOrDefault(r => string.Equals(r.Value.Id, release.Id, StringComparison.OrdinalIgnoreCase))?.Label ?? release.DisplayName;
                page.LoadError = null;
                page.LoadStatus = $"Consultando o catálogo do {releaseLabel}...";
                page.IsLoading = true;
                UpdateCanAdvance();

                _ = Task.Run(async () =>
                {
                    OperationResult<IReadOnlyList<WindowsImage>> result;
                    try
                    {
                        result = await question.LoadCatalog(release, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        result = OperationResults.Cancelled<IReadOnlyList<WindowsImage>>("Consulta cancelada.");
                    }
                    catch (OperationCanceledException)
                    {
                        result = OperationResults.Fail<IReadOnlyList<WindowsImage>>(OperationErrorCode.NetworkUnavailable, "Tempo esgotado ao consultar o catálogo do Windows.");
                    }
                    catch (Exception ex)
                    {
                        result = OperationResults.Fail<IReadOnlyList<WindowsImage>>(OperationErrorCode.CatalogError, ex.Message);
                    }
                    finally
                    {
                        Post(() =>
                        {
                            if (ReferenceEquals(loadCts, cts))
                                loadCts = null;
                            cts.Dispose();
                        });
                    }

                    Post(() =>
                    {
                        if (leftScreen || generation != loadGeneration)
                            return;
                        ApplyCatalogResult(release, result);
                    });
                });
            }

            page = new SystemPageViewModel
            {
                Releases = releases,
                HasLocalImage = hasLocal,
                LocalImageName = hasLocal ? question.LocalImageName : null,
                LocalImageSubtitle = hasLocal ? question.LocalImageName! : "Não há imagem na mídia",
                HasLocalEditionList = hasLocalList,
                LocalDefaultEditionText = defaultLocalText,
                RestrictToMediaImage = restrictToMedia,
                MediaLanguageText = mediaLanguageText,
                IsSingleFixedLocalChoice = isSingleFixedLocal,
                Error = question.Error,
                IsDownloadSelected = preferredSource == WinPeImageSource.DownloadEsd,
                SelectedRelease = initialReleaseItem,
                SelectDownloadCommand = new RelayCommand(() =>
                {
                    if (page!.IsDownloadSelected)
                        return;
                    page.IsDownloadSelected = true;
                    var selected = page.SelectedRelease?.Value ?? preferredRelease;
                    if (loadedRelease != selected && !page.IsLoading && !page.HasLoadError)
                        StartLoad(selected);
                    UpdateCanAdvance();
                }),
                SelectLocalCommand = new RelayCommand(
                    () =>
                    {
                        if (!page!.HasLocalImage || page.IsLocalSelected)
                            return;
                        CancelLoad();
                        page.IsLoading = false;
                        page.IsDownloadSelected = false;
                        UpdateCanAdvance();
                    },
                    () => hasLocal),
                RetryLoadCommand = new RelayCommand(() =>
                {
                    if (!page!.IsDownloadSelected)
                        return;
                    StartLoad(page.SelectedRelease?.Value ?? preferredRelease);
                }),
            };

            if (hasLocalList)
            {
                foreach (var edition in localEditions)
                {
                    var label = FindProfileEditionLabel(edition.EditionId)
                        ?? (!string.IsNullOrWhiteSpace(edition.Name)
                            ? edition.Name
                            : !string.IsNullOrWhiteSpace(edition.EditionId)
                                ? edition.EditionId
                                : $"Índice {edition.Index}");
                    var option = Option(page.LocalEditions, label, edition.Index.ToString(CultureInfo.InvariantCulture), _ => UpdateCanAdvance());
                    localEditionByOption[option] = edition;
                    page.LocalEditions.Add(option);
                }

                var preferredLocalIndex = _lastSystem is { Source: WinPeImageSource.LocalMedia } lastLocal
                    ? lastLocal.EditionIndex
                    : question.Default.Source == WinPeImageSource.LocalMedia
                        ? question.Default.EditionIndex
                        : null;
                var preferredLocalId = _lastSystem is { Source: WinPeImageSource.LocalMedia } lastLocalById
                    ? WindowsImageCatalog.NormalizeEditionId(lastLocalById.EditionId)
                    : question.Default.Source == WinPeImageSource.LocalMedia
                        ? WindowsImageCatalog.NormalizeEditionId(question.Default.EditionId)
                        : null;

                var selectedLocal = (preferredLocalIndex is { } idx
                        ? page.LocalEditions.FirstOrDefault(o => localEditionByOption[o].Index == idx)
                        : null)
                    ?? (!string.IsNullOrEmpty(preferredLocalId)
                        ? page.LocalEditions.FirstOrDefault(o =>
                            string.Equals(WindowsImageCatalog.NormalizeEditionId(localEditionByOption[o].EditionId), preferredLocalId, StringComparison.OrdinalIgnoreCase))
                        : null)
                    ?? page.LocalEditions.FirstOrDefault(o =>
                        string.Equals(WindowsImageCatalog.NormalizeEditionId(localEditionByOption[o].EditionId), "Professional", StringComparison.OrdinalIgnoreCase))
                    ?? page.LocalEditions[0];
                selectedLocal.IsSelected = true;
            }

            page.PropertyChanged += (_, e) =>
            {
                if (updatingCatalog)
                    return;

                if (e.PropertyName == nameof(SystemPageViewModel.SelectedRelease) && page.SelectedRelease is { } releaseItem)
                {
                    preferredRelease = releaseItem.Value;
                    if (page.IsDownloadSelected)
                        StartLoad(releaseItem.Value);
                    UpdateCanAdvance();
                }
                else if (e.PropertyName == nameof(SystemPageViewModel.SelectedLanguage))
                {
                    if (string.IsNullOrWhiteSpace(page.SelectedLanguage))
                    {
                        PopulateDownloadEditions(null);
                        return;
                    }

                    preferredLanguage = page.SelectedLanguage;
                    PopulateDownloadEditions(page.SelectedLanguage);
                }
            };

            next = new RelayCommand(
                () =>
                {
                    var selectedRelease = page.SelectedRelease?.Value ?? preferredRelease;
                    WinPeSystemChoice choice;
                    if (page.IsDownloadSelected)
                    {
                        choice = new WinPeSystemChoice(
                            WinPeImageSource.DownloadEsd,
                            selectedRelease.Id,
                            page.SelectedLanguage!,
                            page.DownloadEditions.First(e => e.IsSelected).Value);
                    }
                    else if (page.HasLocalEditionList)
                    {
                        var selectedOption = page.LocalEditions.First(e => e.IsSelected);
                        var edition = localEditionByOption[selectedOption];
                        var editionId = edition.EditionId?.Trim() ?? string.Empty;
                        // Quando o EditionId existe, resolve por EditionId (nunca por índice fixo).
                        int? chosenIndex = editionId.Length > 0 ? null : edition.Index;
                        var chosenLanguage = edition.Languages is { Count: > 0 } langs
                            ? langs[0]
                            : preferredLanguage ?? question.Default.LanguageCode;
                        choice = new WinPeSystemChoice(
                            WinPeImageSource.LocalMedia,
                            selectedRelease.Id,
                            chosenLanguage,
                            editionId,
                            chosenIndex);
                    }
                    else
                    {
                        choice = new WinPeSystemChoice(
                            WinPeImageSource.LocalMedia,
                            selectedRelease.Id,
                            preferredLanguage ?? question.Default.LanguageCode,
                            question.Default.EditionId,
                            question.Default.EditionIndex);
                    }

                    Leave();
                    _lastSystem = choice;
                    ShowWait(choice.Source == WinPeImageSource.DownloadEsd
                        ? "Consultando o catálogo do Windows..."
                        : "Localizando a imagem local...");
                    answer(OperationResults.Ok(choice));
                },
                CanAdvance);

            cancelRegistration = cancellationToken.Register(() => Post(Leave));

            Shell.Page = page;
            Buttons(
                "Avançar",
                next,
                "Cancelar",
                new RelayCommand(() =>
                {
                    Leave();
                    answer(Cancelled<WinPeSystemChoice>());
                }));

            if (page.IsDownloadSelected)
                StartLoad(preferredRelease);
            else
                UpdateCanAdvance();
        });

    public Task<OperationResult<WinPeDiskAnswer>> AskDiskAsync(WinPeDiskQuestion question, CancellationToken cancellationToken = default) =>
        AskAsync<WinPeDiskAnswer>(cancellationToken, answer =>
        {
            SetStep(2);
            _diskOptions = question.Disks;
            void Leave(WinPeDiskAction action, string waiting)
            {
                ShowWait(waiting);
                answer(OperationResults.Ok(new WinPeDiskAnswer(0, question.DefaultWipeScope, action)));
            }

            var page = new DiskPageViewModel
            {
                Chips = [CurrentReleaseName(), $"Idioma: {CurrentLanguage()}"],
                Error = question.Error,
                RefreshCommand = new RelayCommand(() => Leave(WinPeDiskAction.Refresh, "Procurando os discos...")),
            };

            var next = new RelayCommand(
                () =>
                {
                    var number = page.Disks.First(d => d.IsSelected).Number;
                    var scope = Enum.Parse<WinPeWipeScope>(page.WipeOptions.First(o => o.IsSelected).Value);
                    ShowWait("Lendo as partições do disco...");
                    _lastDisk = new WinPeDiskAnswer(number, scope);
                    answer(OperationResults.Ok(_lastDisk));
                },
                () => page.Disks.Any(d => d.IsSelected));

            foreach (var option in question.Disks)
            {
                var disk = option.Disk;
                DiskItem? item = null;
                item = new DiskItem
                {
                    Number = disk.DiskNumber,
                    Title = DiskName(disk),
                    TypeTag = TypeTag(disk),
                    Serial = Serial(disk),
                    Size = Size(disk.SizeBytes),
                    Partitions = disk.PartitionCount == 1 ? "1 partição" : $"{disk.PartitionCount} partições",
                    IsBlocked = !option.Selectable,
                    BlockedReason = option.BlockedReason,
                    Warning = option.Warning,
                    SelectCommand = new RelayCommand(
                        () =>
                        {
                            foreach (var other in page.Disks)
                                other.IsSelected = other == item;
                            next.NotifyCanExecuteChanged();
                        },
                        () => option.Selectable),
                };
                page.Disks.Add(item);
            }

            foreach (var (scope, label) in new[]
            {
                (WinPeWipeScope.OsDiskOnly, "Só este disco"),
                (WinPeWipeScope.AllSsd, "Todos os SSDs"),
                (WinPeWipeScope.AllHdd, "Todos os HDs"),
                (WinPeWipeScope.AllInternal, "Todos os internos"),
            })
            {
                page.WipeOptions.Add(Option(page.WipeOptions, label, scope.ToString()));
            }

            var scopeDefault = _lastDisk?.WipeScope ?? question.DefaultWipeScope;
            page.WipeOptions.First(o => o.Value == scopeDefault.ToString()).IsSelected = true;
            if (page.Disks.FirstOrDefault(d => d.Number == _lastDisk?.OsDiskNumber && !d.IsBlocked) is { } previous)
                previous.IsSelected = true;

            Shell.Page = page;
            Buttons("Avançar", next, "Cancelar", new RelayCommand(() => answer(Cancelled<WinPeDiskAnswer>())));
            if (question.CanGoBack)
                Back(() => Leave(WinPeDiskAction.Back, "Voltando..."));
        });

    public Task<OperationResult<WinPeExtrasAnswer>> AskExtrasAsync(WinPeExtrasQuestion question, CancellationToken cancellationToken = default) =>
        AskAsync<WinPeExtrasAnswer>(cancellationToken, answer =>
        {
            SetStep(3);
            var hasAnswerFile = question.AnswerFileName is not null;
            var page = new ExtrasPageViewModel
            {
                ShowFfuBackup = question.HasFfuBackup,
                IsFfuBackupEnabled = !_skipFfu,
                IsFfuBackupAlreadyDone = _skipFfu,
                FfuBackup = !_skipFfu && question.Current.FfuBackup,
                ShowAnswerFile = hasAnswerFile,
                AnswerFileLabel = hasAnswerFile ? $"Usar o arquivo de resposta ({question.AnswerFileName})" : string.Empty,
                AnswerFile = question.Current.AnswerFile,
                ShowOem = question.HasOem,
                Oem = question.Current.Oem,
                ShowDrivers = question.HasDrivers,
                Drivers = question.Current.Drivers,
            };

            foreach (var (action, label) in new[]
            {
                (WinPePostInstallAction.Reboot, "Reiniciar"),
                (WinPePostInstallAction.Shutdown, "Desligar"),
                (WinPePostInstallAction.StayInWinPe, "Ficar no WinPE"),
            })
            {
                page.FinalActions.Add(Option(page.FinalActions, label, action.ToString()));
            }

            var selectedAction = page.FinalActions.FirstOrDefault(o => o.Value == question.Current.FinalAction.ToString())
                ?? page.FinalActions[0];
            selectedAction.IsSelected = true;

            WinPeExtrasChoice BuildChoice() => new(
                FfuBackup: question.HasFfuBackup ? (!_skipFfu && page.FfuBackup) : question.Current.FfuBackup,
                AnswerFile: hasAnswerFile ? page.AnswerFile : question.Current.AnswerFile,
                Oem: question.HasOem ? page.Oem : question.Current.Oem,
                Drivers: question.HasDrivers ? page.Drivers : question.Current.Drivers,
                FinalAction: Enum.Parse<WinPePostInstallAction>(page.FinalActions.First(o => o.IsSelected).Value));

            Shell.Page = page;
            Buttons(
                "Avançar",
                new RelayCommand(() =>
                {
                    ShowWait("Preparando o resumo da instalação...");
                    answer(OperationResults.Ok(new WinPeExtrasAnswer(BuildChoice())));
                }),
                "Cancelar",
                new RelayCommand(() => answer(Cancelled<WinPeExtrasAnswer>())));
            Back(() =>
            {
                ShowWait("Procurando os discos...");
                answer(OperationResults.Ok(new WinPeExtrasAnswer(BuildChoice(), Back: true)));
            });
        });

    public Task<OperationResult<WinPeConfirmChoice>> ConfirmEraseAsync(WinPePartitionPlan plan, CancellationToken cancellationToken = default) =>
        AskAsync<WinPeConfirmChoice>(cancellationToken, answer =>
        {
            SetStep(4);
            var config = _plan!.Config;
            var wiped = new[] { plan.OsDisk }.Concat(plan.SecondaryDisks).ToList();
            var kept = _plan.DiskPlan.UntouchedDisks.Concat(_plan.DiskPlan.ProtectedDisks.Select(p => p.Disk))
                .OrderBy(d => d.DiskNumber)
                .Select(d => $"Disco {d.DiskNumber} ({TypeTag(d)})")
                .ToList();

            Field Describe(WinPeUiReviewField field) => field switch
            {
                WinPeUiReviewField.System => new("Sistema", SystemName(config)),
                WinPeUiReviewField.Language => new("Idioma", Language(config)),
                WinPeUiReviewField.OsDisk => new("Disco do Windows", $"{DiskName(plan.OsDisk)} ({Size(plan.OsDisk.SizeBytes)})"),
                WinPeUiReviewField.WipedDisks => new("Discos que serão apagados", string.Join(", ", wiped.Select(d => $"Disco {d.DiskNumber} ({TypeTag(d)}, {Size(d.SizeBytes)})")), IsDanger: true),
                WinPeUiReviewField.KeptDisks => new("Discos preservados", kept.Count == 0 ? "Nenhum" : string.Join(", ", kept)),
                WinPeUiReviewField.AnswerFile => new("Arquivo de resposta", AnswerName(config)),
                WinPeUiReviewField.Oem => new("Pasta $OEM$", config.Oem.Enabled ? "Habilitada" : "Desativada"),
                WinPeUiReviewField.Drivers => new("Drivers", string.IsNullOrEmpty(config.Drivers.RelativePath) ? "Nenhum" : "Da mídia"),
                WinPeUiReviewField.FfuBackup => new("Backup FFU", config.Ffu.Enabled ? "Ativado" : "Desativado"),
                _ => new("Ação final", FinalAction(config)),
            };

            IEnumerable<Field> Column(IEnumerable<WinPeUiReviewEntry> entries) =>
                entries.Where(e => WinPeUiProfileLoader.IsVisible(e.When, config)).Select(e => Describe(e.Field));

            var page = new ReviewPageViewModel
            {
                LeftFields =
                [
                    .. Column(_profile.ReviewLeft),
                    // Avisos do disco aparecem sempre, qualquer que seja o perfil.
                    .. _diskOptions
                        .Where(o => o.Warning is not null && wiped.Any(d => d.DiskNumber == o.Disk.DiskNumber))
                        .Select(o => new Field("Atenção", o.Warning!, IsDanger: true)),
                ],
                RightFields = [.. Column(_profile.ReviewRight)],
            };

            var install = new RelayCommand(
                () =>
                {
                    SetStep(5);
                    ShowProgress();
                    answer(OperationResults.Ok(WinPeConfirmChoice.Erase));
                },
                () => page.ConfirmText == "APAGAR");
            page.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ReviewPageViewModel.ConfirmText))
                    install.NotifyCanExecuteChanged();
            };

            Shell.Page = page;
            Buttons("Instalar", install, "Cancelar", new RelayCommand(() => answer(Cancelled<WinPeConfirmChoice>())));
            Shell.PrimaryIsDanger = true;
            Back(() =>
            {
                ShowWait("Voltando aos extras...");
                answer(OperationResults.Ok(WinPeConfirmChoice.Back));
            });
        });

    // ---- Contagem regressiva ----

    public async Task<OperationResult> WaitAsync(int seconds, WinPePartitionPlan plan, CancellationToken cancellationToken = default)
    {
        if (seconds <= 0)
            return OperationResult.Ok();

        var cancelled = false;
        var disk = plan.OsDisk;
        var page = new CountdownPageViewModel
        {
            TotalSeconds = seconds,
            SecondsLeft = seconds,
            Headline = plan.SecondaryDisks.Count == 0
                ? $"O Disco {disk.DiskNumber} será apagado"
                : $"{plan.SecondaryDisks.Count + 1} discos serão apagados",
            DiskLine = string.Join(Environment.NewLine, new[] { disk }.Concat(plan.SecondaryDisks)
                .Select(d => $"{d.Model} · {TypeTag(d)} · {Size(d.SizeBytes)}")),
            Serial = Serial(disk),
            CancelCommand = new RelayCommand(() => Volatile.Write(ref cancelled, true)),
        };

        Post(() =>
        {
            Shell.Page = page;
            Shell.ShowFooter = false;
        });

        for (var tick = 0; tick < seconds * 10; tick++)
        {
            if (Volatile.Read(ref cancelled))
                return OperationResult.CancelledResult("Instalação cancelada pelo usuário na contagem regressiva.");

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            if (tick % 10 == 9)
            {
                var left = seconds - ((tick + 1) / 10);
                Post(() =>
                {
                    page.SecondsLeft = left;
                    page.SweepAngle = 360d * left / seconds;
                });
            }
        }

        if (Volatile.Read(ref cancelled))
            return OperationResult.CancelledResult("Instalação cancelada pelo usuário na contagem regressiva.");

        Post(ShowProgress);
        return OperationResult.Ok();
    }

    // ---- Console do agente: alimenta o registro e a ação final ----

    public void WriteLine(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        if (message.StartsWith("[WARN]", StringComparison.Ordinal))
            _warnings.Enqueue(message["[WARN]".Length..].Trim());

        Post(() =>
        {
            var line = $"{DateTime.Now:HH:mm:ss}  {message.Trim()}";
            _progress.Log.Add(line);
            while (_progress.Log.Count > 200)
                _progress.Log.RemoveAt(0);
            _progress.LastLogLine = line;

            if (message.StartsWith("Reiniciando em", StringComparison.Ordinal)
                || message.StartsWith("Desligando em", StringComparison.Ordinal))
            {
                _rebooting = true;
                _cancelCommand = null;
                Shell.SecondaryText = message.StartsWith("Desligando", StringComparison.Ordinal) ? "Não desligar" : "Não reiniciar";
                Shell.SecondaryCommand = new RelayCommand(() => _cancelReboot = true);
            }
        });
    }

    public void Write(string message)
    {
    }

    public bool IsInputRedirected => false;

    public bool KeyAvailable => _rebooting && _cancelReboot;

    /// <summary>Com "pausar antes de reiniciar", espera o botão; no cancelamento, devolve Esc.</summary>
    public ConsoleKeyInfo ReadKey(bool intercept)
    {
        if (!KeyAvailable)
        {
            Post(() => Buttons("Continuar", new RelayCommand(() => _rebootKey.Release())));
            _rebootKey.Wait();
        }

        return new ConsoleKeyInfo('\x1b', ConsoleKey.Escape, false, false, false);
    }

    // ---- Apoio ----

    private static Task<OperationResult<T>> AskAsync<T>(CancellationToken cancellationToken, Action<Action<OperationResult<T>>> show)
    {
        var completion = new TaskCompletionSource<OperationResult<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => completion.TrySetResult(Cancelled<T>()));
        Post(() => show(result => completion.TrySetResult(result)));
        return completion.Task;
    }

    private static OperationResult<T> Cancelled<T>() => OperationResults.Cancelled<T>("Instalação cancelada pelo usuário.");

    private static void Post(Action action) => Dispatcher.UIThread.Post(action);

    private void Buttons(string primary, IRelayCommand primaryCommand, string? secondary = null, IRelayCommand? secondaryCommand = null)
    {
        _cancelCommand = null;
        Shell.ShowFooter = true;
        Shell.PrimaryIsDanger = false;
        Shell.PrimaryText = primary;
        Shell.PrimaryCommand = primaryCommand;
        Shell.SecondaryText = secondary;
        Shell.SecondaryCommand = secondaryCommand;
        Shell.BackText = null;
    }

    private void Back(Action action)
    {
        Shell.BackText = "Voltar";
        Shell.BackCommand = new RelayCommand(action);
    }

    private void ShowWait(string message)
    {
        _cancelCommand = null;
        Shell.Page = new WaitPageViewModel { Message = message };
        Shell.PrimaryText = null;
        Shell.SecondaryText = null;
        Shell.BackText = null;
    }

    private static IReadOnlyList<LogTargetVolume> GetLogTargetVolumes()
    {
        List<LogTargetVolume> volumes = [];
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType is not (DriveType.Removable or DriveType.Fixed))
                        continue;

                    var root = drive.RootDirectory.FullName;
                    if (string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(root), @"X:\", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var kind = drive.DriveType == DriveType.Removable ? "removível" : "fixo";
                    string? volumeLabel = null;
                    try
                    {
                        volumeLabel = drive.VolumeLabel;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        volumeLabel = null;
                    }

                    var label = string.IsNullOrWhiteSpace(volumeLabel)
                        ? $"{root} ({kind})"
                        : $"{root} · {volumeLabel.Trim()} ({kind})";
                    volumes.Add(new LogTargetVolume(root, label));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Um volume inacessível não impede listar os demais.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return volumes.OrderBy(v => v.Root, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Troca o texto só se a tela de espera ainda estiver aberta; nunca substitui uma pergunta.</summary>
    private void UpdateWait(string message)
    {
        if (Shell.Page is WaitPageViewModel)
            ShowWait(message);
    }

    private static OptionItem Option(IEnumerable<OptionItem> siblings, string label, string value, Action<OptionItem>? onSelected = null)
    {
        OptionItem? item = null;
        item = new OptionItem
        {
            Label = label,
            Value = value,
            SelectCommand = new RelayCommand(() =>
            {
                foreach (var other in siblings)
                    other.IsSelected = other == item;
                onSelected?.Invoke(item!);
            }),
        };
        return item;
    }

    private string? FindProfileEditionLabel(string? editionId)
    {
        var normalized = WindowsImageCatalog.NormalizeEditionId(editionId);
        if (string.IsNullOrEmpty(normalized))
            return null;

        return _profile.Editions
            .FirstOrDefault(e => string.Equals(WindowsImageCatalog.NormalizeEditionId(e.Id), normalized, StringComparison.OrdinalIgnoreCase))
            ?.Label;
    }

    private void SetStep(int number)
    {
        foreach (var step in Shell.Steps)
        {
            step.IsActive = step.Number == number;
            step.IsDone = step.Number < number;
        }
    }

    private bool Tick()
    {
        Shell.Clock = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
        // O resultado do teste do agente vale mais que "há um adaptador ligado".
        Shell.NetworkLabel = _networkStatus switch
        {
            WinPeStartupState.Running => "Testando rede...",
            WinPeStartupState.Failed => "Sem acesso à rede",
            // Depois do teste, o cabo ainda pode sair: vale o adaptador.
            _ => NetworkInterface.GetIsNetworkAvailable() ? "Rede" : "Sem rede",
        };
        return true;
    }

    private void OpenPrompt()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            WriteLine($"Não foi possível abrir o prompt: {ex.Message}");
        }
    }

    private static string DiskName(WinPeDiskInfo disk) =>
        $"Disco {disk.DiskNumber} · {(string.IsNullOrWhiteSpace(disk.Model) ? "modelo desconhecido" : disk.Model.Trim())}";

    private static string Serial(WinPeDiskInfo disk) =>
        $"S/N: {(string.IsNullOrWhiteSpace(disk.SerialNumber) ? "-" : disk.SerialNumber.Trim())}";

    private static string TypeTag(WinPeDiskInfo disk) => disk.BusType switch
    {
        WinPeStorageBusType.Nvme => "NVMe",
        WinPeStorageBusType.Usb => "USB",
        _ => disk.MediaKind switch
        {
            WinPeDiskMediaKind.SataSsd => "SSD SATA",
            WinPeDiskMediaKind.Hdd => "HD",
            _ => disk.BusType.ToString().ToUpperInvariant(),
        },
    };

    private static string Size(long bytes)
    {
        var gib = bytes / (double)WinPeDiskSelector.BytesPerGiB;
        return (gib >= 1024 ? $"{(gib / 1024).ToString("0.##", CultureInfo.InvariantCulture)} TB" : $"{gib.ToString("0.##", CultureInfo.InvariantCulture)} GB").Replace('.', ',');
    }

    private string CurrentReleaseName() =>
        _lastSystem is { } choice
            ? ReleaseName(choice.Source, choice.ReleaseId)
            : ReleaseName(_config);

    private string CurrentLanguage() =>
        _lastSystem is { } choice
            ? (choice.Source == WinPeImageSource.DownloadEsd ? choice.LanguageCode : _config?.Locale.Language ?? "pt-BR")
            : Language(_config);

    private string ReleaseName(WinPeImageSource source, string? releaseId) =>
        source != WinPeImageSource.DownloadEsd
            ? "Imagem local"
            : _config?.Image.Download is { } dl && string.Equals(dl.ReleaseId, releaseId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(dl.ReleaseLabel)
                ? dl.ReleaseLabel
                : releaseId ?? "Windows";

    private string ReleaseName(WinPeAutonomousConfig? config) =>
        config is null
            ? "Imagem local"
            : ReleaseName(config.Image.Source, config.Image.Download.ReleaseId);

    private string SystemName(WinPeAutonomousConfig config) =>
        config.Image.Source == WinPeImageSource.DownloadEsd
            ? $"{ReleaseName(config)} {config.Image.Download.EditionId}"
            : $"Imagem local {config.Image.Local.EditionId}";

    private static string Language(WinPeAutonomousConfig? config) => config?.Image.Source == WinPeImageSource.DownloadEsd
        ? config.Image.Download.LanguageCode
        : config?.Locale.Language ?? "pt-BR";

    private static string AnswerName(WinPeAutonomousConfig config) =>
        config.AnswerFile.Mode == WinPeAnswerFileMode.None ? "Nenhum" : Path.GetFileName(config.AnswerFile.RelativePath);

    private static string FinalAction(WinPeAutonomousConfig config) => config.Behavior.PostInstallAction switch
    {
        WinPePostInstallAction.Shutdown => "Desligar",
        WinPePostInstallAction.StayInWinPe => "Ficar no WinPE",
        _ => "Reiniciar",
    };
}
