using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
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
    private string? _lastEdition;
    private bool _skipFfu;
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

        foreach (var (stage, title) in new[]
        {
            (WinPeUiStage.Network, "Verificar rede"),
            (WinPeUiStage.Backup, "Backup FFU (opcional)"),
            (WinPeUiStage.Disk, "Preparar disco"),
            (WinPeUiStage.Download, "Baixar imagem"),
            (WinPeUiStage.Apply, "Aplicar Windows"),
            (WinPeUiStage.Boot, "Configurar inicialização"),
            (WinPeUiStage.Answer, "Arquivo de resposta e $OEM$"),
            (WinPeUiStage.Drivers, "Drivers"),
            (WinPeUiStage.Restart, "Reiniciar"),
        })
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
                    Progress: p => Post(() => OnProgress(p))),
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

        if (!result.Succeeded)
        {
            foreach (var item in _progress.Stages.Where(s => s.State == StageState.Running))
                Set(item, StageState.Failed);
        }

        Shell.ShowSidebar = false;
        Shell.ShowFooter = true;
        Shell.Page = new ResultPageViewModel
        {
            Succeeded = result.Succeeded,
            Title = result.Succeeded ? "Instalação concluída" : "A instalação não foi concluída",
            Message = result.Message,
            LogPath = result.LogFilePath,
        };
        _skipFfu |= result.FfuResult?.Outcome == WinPeFfuBackupOutcome.Captured;
        var close = new RelayCommand(() => CloseRequested?.Invoke());
        // Código 2: fora do WinPE, repetir não muda nada.
        if (result.Succeeded || result.ExitCode == 2)
            Buttons("Fechar", close);
        else
            Buttons("Tentar de novo", new RelayCommand(Retry), "Fechar", close);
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
        _config = null;
        _plan = null;
        _speedClock.Reset();
        _warnings.Clear();
        foreach (var item in _stages.Values)
        {
            Set(item, StageState.Pending);
            item.Percent = 0;
            item.DetailLeft = item.DetailCenter = item.DetailRight = null;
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
        foreach (var (number, title) in new[] { (1, titles.System), (2, titles.Disk), (3, titles.Review), (4, titles.Install) })
            Shell.Steps.Add(new WizardStep { Number = number, Title = title });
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

        if (!plan.Config.Ffu.Enabled)
            Set(_stages[WinPeUiStage.Backup], StageState.Skipped);
        if (plan.Config.Image.Source != WinPeImageSource.DownloadEsd)
            Set(_stages[WinPeUiStage.Download], StageState.Skipped);
        if (_stages[WinPeUiStage.Network].State == StageState.Pending)
            Set(_stages[WinPeUiStage.Network], StageState.Skipped);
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

    private void OnProgress(OperationProgress progress)
    {
        if (progress.Stage.StartsWith("network.", StringComparison.Ordinal) && progress.Message is { } message)
        {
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

    private void ShowProgress()
    {
        Shell.Page = _progress;
        Shell.ShowFooter = true;
        var armed = false;
        RelayCommand? cancel = null;
        cancel = new RelayCommand(() =>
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
        });
        Shell.SecondaryText = "Cancelar";
        Shell.SecondaryCommand = cancel;
        Shell.PrimaryText = null;
        Shell.PrimaryCommand = null;
        Shell.BackText = null;
    }

    // ---- Modo interativo ----

    public Task<OperationResult<string>> AskEditionAsync(string defaultEditionId, CancellationToken cancellationToken = default) =>
        AskAsync<string>(cancellationToken, answer =>
        {
            SetStep(1);
            var page = new SystemPageViewModel
            {
                Chips = [ReleaseName(_config), $"Idioma: {Language(_config)}"],
            };
            foreach (var edition in _profile.Editions)
                page.Editions.Add(Option(page.Editions, edition.Label, edition.Id));

            var preferred = _lastEdition ?? defaultEditionId;
            var selected = page.Editions.FirstOrDefault(e => e.Value.Equals(preferred, StringComparison.OrdinalIgnoreCase));
            if (selected is null)
                page.Editions.Add(selected = Option(page.Editions, preferred, preferred));
            selected.IsSelected = true;

            Shell.Page = page;
            Buttons("Avançar", new RelayCommand(() =>
            {
                ShowWait("Consultando o catálogo do Windows...");
                _lastEdition = page.Editions.First(e => e.IsSelected).Value;
                answer(OperationResults.Ok(_lastEdition));
            }), "Cancelar", new RelayCommand(() => answer(Cancelled<string>())));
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
                Chips = [ReleaseName(_config), $"Idioma: {Language(_config)}"],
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

    public Task<OperationResult<WinPeConfirmChoice>> ConfirmEraseAsync(WinPePartitionPlan plan, CancellationToken cancellationToken = default) =>
        AskAsync<WinPeConfirmChoice>(cancellationToken, answer =>
        {
            SetStep(3);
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
                WinPeUiReviewField.Drivers => new("Drivers", config.Drivers.RelativePath ?? "Nenhum"),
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
                    SetStep(4);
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
                ShowWait("Procurando os discos...");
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
                Shell.SecondaryText = "Não reiniciar";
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
        Shell.Page = new WaitPageViewModel { Message = message };
        Shell.PrimaryText = null;
        Shell.SecondaryText = null;
        Shell.BackText = null;
    }

    /// <summary>Troca o texto só se a tela de espera ainda estiver aberta; nunca substitui uma pergunta.</summary>
    private void UpdateWait(string message)
    {
        if (Shell.Page is WaitPageViewModel)
            ShowWait(message);
    }

    private static OptionItem Option(IEnumerable<OptionItem> siblings, string label, string value)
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
            }),
        };
        return item;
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
        Shell.NetworkLabel = NetworkInterface.GetIsNetworkAvailable() ? "Rede" : "Sem rede";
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

    private static string ReleaseName(WinPeAutonomousConfig? config) =>
        config is null || config.Image.Source != WinPeImageSource.DownloadEsd
            ? "Imagem local"
            : config.Image.Download.Release.ToString().Replace("Windows11Version", "Windows 11 ").Replace("Windows10Version", "Windows 10 ");

    private static string SystemName(WinPeAutonomousConfig config) =>
        config.Image.Source == WinPeImageSource.DownloadEsd
            ? $"{ReleaseName(config)} {config.Image.Download.EditionId}"
            : $"Imagem local {config.Image.Local.EditionId}";

    private static string Language(WinPeAutonomousConfig? config) => config?.Image.Source == WinPeImageSource.DownloadEsd
        ? config.Image.Download.LanguageCode
        : config?.Locale.Language ?? "pt-BR";

    private static string AnswerName(WinPeAutonomousConfig config) =>
        config.AnswerFile.Mode == WinPeAnswerFileMode.None ? "Nenhum" : "unattend.xml";

    private static string FinalAction(WinPeAutonomousConfig config) => config.Behavior.PostInstallAction switch
    {
        WinPePostInstallAction.Shutdown => "Desligar",
        WinPePostInstallAction.StayInWinPe => "Ficar no WinPE",
        _ => "Reiniciar",
    };
}
