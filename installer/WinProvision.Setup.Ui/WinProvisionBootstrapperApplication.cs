using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using WixToolset.BootstrapperApplicationApi;

namespace WinProvision.Setup.Ui;

internal sealed class WinProvisionBootstrapperApplication : BootstrapperApplication
{
    private const string MainMsiPackageId = "WinProvisionMsi";
    private const string DesktopShortcutFeatureId = "DesktopShortcutFeature";

    private IEngine? _engine;
    private IBootstrapperCommand? _command;
    private SetupViewModel? _viewModel;
    private MainWindow? _window;
    private IntPtr _hwnd;
    private bool _hasInteractiveUi;
    private bool _isPackagePresent;
    private bool _isRelatedUpgrade;
    private bool _canceled;
    private SetupOperation _activeOperation = SetupOperation.Install;
    private int _cachePercent;
    private int _executePercent;

    public int ExitCode { get; private set; }

    protected override void OnCreate(CreateEventArgs args)
    {
        _engine = args.Engine;
        _command = args.Command;
        base.OnCreate(args);
    }

    protected override void Run()
    {
        if (_engine is null || _command is null)
        {
            ExitCode = 1;
            return;
        }

        _hasInteractiveUi = _command.Display is Display.Full or Display.Passive;
        var defaultFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "WinProvision Store");

        var version = typeof(WinProvisionBootstrapperApplication).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";

        if (!_hasInteractiveUi)
        {
            // Execução silenciosa (/quiet): detecta, planeja e aplica sem abrir janela.
            _engine.Detect(IntPtr.Zero);
            return;
        }

        Exception? uiError = null;
        var uiThread = new Thread(() =>
        {
            try
            {
                var builder = AppBuilder.Configure<App>()
                    .UsePlatformDetect()
                    .LogToTrace();

                var lifetime = new ClassicDesktopStyleApplicationLifetime
                {
                    ShutdownMode = ShutdownMode.OnMainWindowClose
                };

                builder.SetupWithLifetime(lifetime);

                _window = new MainWindow();
                _viewModel = new SetupViewModel(
                    version,
                    defaultFolder,
                    StartOperation,
                    CancelOperation,
                    CloseWindow,
                    () => _window.PickInstallFolderAsync(_viewModel!.InstallFolder));

                _window.DataContext = _viewModel;
                _window.Opened += (_, _) =>
                {
                    _hwnd = _window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                    _engine.Detect(_hwnd);
                };

                lifetime.MainWindow = _window;
                lifetime.Start(Array.Empty<string>());
            }
            catch (Exception ex)
            {
                uiError = ex;
            }
        })
        {
            IsBackground = false,
            Name = "WinProvision.Setup.Ui"
        };

        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        uiThread.Join();

        if (uiError is not null)
        {
            _engine.Log(LogLevel.Error, $"Falha ao iniciar a interface do instalador: {uiError}");
            ExitCode = uiError.HResult != 0 ? uiError.HResult : 1;
        }

        _engine.Quit(ExitCode);
    }

    protected override void OnDetectRelatedBundle(DetectRelatedBundleEventArgs args)
    {
        if (args.RelationType == RelationType.Upgrade)
        {
            _isRelatedUpgrade = true;
        }

        base.OnDetectRelatedBundle(args);
    }

    protected override void OnDetectPackageComplete(DetectPackageCompleteEventArgs args)
    {
        if (args.PackageId == MainMsiPackageId)
        {
            _isPackagePresent = args.State == PackageState.Present;
        }

        base.OnDetectPackageComplete(args);
    }

    protected override void OnDetectComplete(DetectCompleteEventArgs args)
    {
        if (!_hasInteractiveUi)
        {
            if (args.Status < 0)
            {
                ExitCode = args.Status;
                _engine?.Quit(ExitCode);
                return;
            }

            ApplyVariablesAndPlan(_command?.Action ?? LaunchAction.Install);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (args.Status < 0)
            {
                _viewModel?.ShowError("Não foi possível verificar o estado atual do computador.");
                return;
            }

            if (_command?.Action == LaunchAction.Uninstall)
            {
                StartOperation(SetupOperation.Uninstall);
                return;
            }

            if (_command?.Display == Display.Passive)
            {
                StartOperation(_isRelatedUpgrade ? SetupOperation.Upgrade : SetupOperation.Install);
                return;
            }

            _viewModel?.SetDetected(_isPackagePresent, _isRelatedUpgrade);
        });

        base.OnDetectComplete(args);
    }

    protected override void OnPlanMsiFeature(PlanMsiFeatureEventArgs args)
    {
        if (args.PackageId == MainMsiPackageId && args.FeatureId == DesktopShortcutFeatureId)
        {
            var wantsShortcut = _viewModel?.CreateDesktopShortcut ?? false;
            args.State = _activeOperation == SetupOperation.Uninstall
                ? FeatureState.Absent
                : wantsShortcut ? FeatureState.Local : FeatureState.Absent;
        }

        base.OnPlanMsiFeature(args);
    }

    protected override void OnPlanComplete(PlanCompleteEventArgs args)
    {
        if (args.Status < 0)
        {
            ExitCode = args.Status;
            if (_hasInteractiveUi)
            {
                Dispatcher.UIThread.Post(() =>
                    _viewModel?.ShowError("Não foi possível preparar a instalação. Verifique se você tem permissão de administrador."));
            }
            else
            {
                _engine?.Quit(ExitCode);
            }
            return;
        }

        _engine?.Apply(_hwnd);
        base.OnPlanComplete(args);
    }

    protected override void OnCacheAcquireProgress(CacheAcquireProgressEventArgs args)
    {
        _cachePercent = args.OverallPercentage;
        ReportFriendlyProgress();
        base.OnCacheAcquireProgress(args);
    }

    protected override void OnExecuteProgress(ExecuteProgressEventArgs args)
    {
        _executePercent = args.OverallPercentage;
        ReportFriendlyProgress();
        base.OnExecuteProgress(args);
    }

    protected override void OnProgress(ProgressEventArgs args)
    {
        if (_canceled)
        {
            args.Cancel = true;
            return;
        }

        base.OnProgress(args);
    }

    protected override void OnApplyComplete(ApplyCompleteEventArgs args)
    {
        ExitCode = args.Status;
        var restartRequired = args.Restart is ApplyRestart.RestartInitiated or ApplyRestart.RestartRequired;

        if (!_hasInteractiveUi)
        {
            _engine?.Quit(ExitCode);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (args.Status >= 0)
            {
                _viewModel?.UpdateProgress(100, "Concluído.");
                _viewModel?.ShowComplete(_activeOperation, restartRequired);

                if (_command?.Display == Display.Passive)
                {
                    CloseWindow();
                }
            }
            else if (_canceled)
            {
                CloseWindow();
            }
            else
            {
                _viewModel?.ShowError("A operação foi interrompida antes de ser concluída. Nenhuma alteração parcial foi mantida.");
            }
        });

        base.OnApplyComplete(args);
    }

    private void StartOperation(SetupOperation operation)
    {
        _activeOperation = operation;
        _canceled = false;
        _cachePercent = 0;
        _executePercent = 0;

        _viewModel?.ShowApplying(operation);

        var action = operation switch
        {
            SetupOperation.Repair => LaunchAction.Repair,
            SetupOperation.Uninstall => LaunchAction.Uninstall,
            _ => LaunchAction.Install
        };

        ApplyVariablesAndPlan(action);
    }

    private void ApplyVariablesAndPlan(LaunchAction action)
    {
        if (_engine is null)
        {
            return;
        }

        if (_viewModel is not null)
        {
            _engine.SetVariableString("InstallFolder", _viewModel.InstallFolder, false);
            _engine.SetVariableString("AddToPath", _viewModel.AddToPath ? "1" : "0", false);
            _engine.SetVariableString("CreateDesktopShortcut", _viewModel.CreateDesktopShortcut ? "1" : "0", false);
        }

        _engine.Plan(action);
    }

    private void ReportFriendlyProgress()
    {
        if (!_hasInteractiveUi || _viewModel is null)
        {
            return;
        }

        // Combina cache (20%) e execução (80%) sem exibir mensagens técnicas ou logs.
        var combined = Math.Clamp((int)Math.Round(_cachePercent * 0.2 + _executePercent * 0.8), 0, 99);
        var phase = _activeOperation switch
        {
            SetupOperation.Uninstall => combined switch
            {
                < 25 => "Preparando a remoção...",
                < 70 => "Removendo arquivos do aplicativo...",
                _ => "Removendo atalhos e finalizando..."
            },
            SetupOperation.Repair => combined switch
            {
                < 25 => "Preparando o reparo...",
                < 70 => "Restaurando arquivos do aplicativo...",
                _ => "Finalizando reparo..."
            },
            _ => combined switch
            {
                < 20 => "Preparando os arquivos...",
                < 65 => "Instalando o WinProvision Store...",
                < 90 => "Configurando atalhos e ambiente...",
                _ => "Finalizando..."
            }
        };

        Dispatcher.UIThread.Post(() => _viewModel.UpdateProgress(combined, phase));
    }

    private void CancelOperation() => _canceled = true;

    private void CloseWindow() => _window?.Close();
}
