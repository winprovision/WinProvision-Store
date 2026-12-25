using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Win32;
using WixToolset.BootstrapperApplicationApi;

namespace WinProvision.Setup.Ui;

internal sealed class WinProvisionBootstrapperApplication : BootstrapperApplication
{
    private const string MainMsiPackageId = "WinProvisionMsi";
    private const string DesktopShortcutFeatureId = "DesktopShortcutFeature";
    private const string InstallerRegistryKey = @"Software\WinProvision\Installer";
    private const int ErrorProductVersion = 1638;

    private readonly ManualResetEventSlim _quitEvent = new(false);

    private IEngine? _engine;
    private IBootstrapperCommand? _command;
    private SetupViewModel? _viewModel;
    private MainWindow? _window;
    private IntPtr _hwnd;
    private string _bundleVersion = "2.0.0";
    private bool _hasInteractiveUi;
    private bool _isBundleRegistered;
    private bool _isPackagePresent;
    private bool _isRelatedUpgrade;
    private bool _isNewerVersionInstalled;
    private bool? _detectedDesktopShortcut;
    private bool _canceled;
    private int _quitSignaled;
    private SetupOperation _activeOperation = SetupOperation.Install;
    private int _cachePercent;
    private int _executePercent;

    // Sobrescritas explícitas recebidas na linha de comando (ex.: /quiet ADDTOPATH=0 DESKTOPSHORTCUT=1).
    private string? _cmdInstallFolder;
    private bool? _cmdAddToPath;
    private bool? _cmdCreateDesktopShortcut;

    // Preferências salvas de instalação anterior (HKLM\Software\WinProvision\Installer).
    private string? _savedInstallFolder;
    private bool? _savedAddToPath;

    // Estado efetivo planejado para o Apply atual.
    private string _effectiveInstallFolder = string.Empty;
    private bool _effectiveAddToPath = true;
    private bool _effectiveDesktopShortcut;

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

        _bundleVersion = typeof(WinProvisionBootstrapperApplication).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";

        if (_command.Action == LaunchAction.Help)
        {
            QuitEngine(0);
            return;
        }

        ParseCommandLineOverrides();
        ReadSavedPreferences();

        var defaultFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "WinProvision Store");
        var initialFolder = _cmdInstallFolder ?? _savedInstallFolder ?? defaultFolder;

        _hasInteractiveUi = _command.Display is Display.Full or Display.Passive;

        if (!_hasInteractiveUi)
        {
            // Execução silenciosa (/quiet, WinGet, SetupComplete.cmd, FirstLogonCommands):
            // aguarda o término real de Detect -> Plan -> Apply -> Quit antes de retornar de Run().
            _engine.Detect(IntPtr.Zero);
            _quitEvent.Wait();
            return;
        }

        Exception? uiError = null;
        var uiThread = new Thread(() =>
        {
            try
            {
                var builder = AppBuilder.Configure<App>()
                    .UsePlatformDetect()
                    .With(new Win32PlatformOptions
                    {
                        RenderingMode =
                        [
                            Win32RenderingMode.AngleEgl,
                            Win32RenderingMode.Software
                        ],
                        CompositionMode =
                        [
                            Win32CompositionMode.WinUIComposition,
                            Win32CompositionMode.RedirectionSurface
                        ]
                    })
                    .LogToTrace();

                var lifetime = new ClassicDesktopStyleApplicationLifetime
                {
                    ShutdownMode = ShutdownMode.OnMainWindowClose
                };

                builder.SetupWithLifetime(lifetime);

                _window = new MainWindow();
                _viewModel = new SetupViewModel(
                    _bundleVersion,
                    initialFolder,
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

        QuitEngine(ExitCode);
    }

    protected override void OnDetectBegin(DetectBeginEventArgs args)
    {
        _isBundleRegistered = args.RegistrationType == RegistrationType.Full;
        base.OnDetectBegin(args);
    }

    protected override void OnDetectForwardCompatibleBundle(DetectForwardCompatibleBundleEventArgs args)
    {
        _isNewerVersionInstalled = true;
        base.OnDetectForwardCompatibleBundle(args);
    }

    protected override void OnDetectRelatedBundle(DetectRelatedBundleEventArgs args)
    {
        if (args.RelationType == RelationType.Upgrade && _engine is not null)
        {
            var comparison = _engine.CompareVersions(_bundleVersion, args.Version);
            // >= 0 cobre também pré-releases que compartilham o mesmo X.Y.Z numérico (ex.: 2.0.0-beta.1 -> 2.0.0).
            if (comparison >= 0)
            {
                _isRelatedUpgrade = true;
            }
            else
            {
                _isNewerVersionInstalled = true;
            }
        }

        base.OnDetectRelatedBundle(args);
    }

    protected override void OnDetectRelatedMsiPackage(DetectRelatedMsiPackageEventArgs args)
    {
        if (args.PackageId == MainMsiPackageId)
        {
            if (args.Operation == RelatedOperation.MajorUpgrade)
            {
                _isRelatedUpgrade = true;
            }
            else if (args.Operation == RelatedOperation.Downgrade)
            {
                _isNewerVersionInstalled = true;
            }
        }

        base.OnDetectRelatedMsiPackage(args);
    }

    protected override void OnDetectMsiFeature(DetectMsiFeatureEventArgs args)
    {
        if (args.PackageId == MainMsiPackageId && args.FeatureId == DesktopShortcutFeatureId)
        {
            _detectedDesktopShortcut = args.State == FeatureState.Local;
        }

        base.OnDetectMsiFeature(args);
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
        var isAlreadyInstalled = _isBundleRegistered || _isPackagePresent;

        if (!_hasInteractiveUi)
        {
            if (args.Status < 0)
            {
                QuitEngine(args.Status);
                return;
            }

            var requestedAction = _command?.Action ?? LaunchAction.Install;
            if (requestedAction == LaunchAction.Layout)
            {
                _engine?.Plan(LaunchAction.Layout);
                return;
            }

            if (_isNewerVersionInstalled && requestedAction is LaunchAction.Install or LaunchAction.Modify or LaunchAction.Repair)
            {
                _engine?.Log(LogLevel.Standard, "Uma versão mais nova do WinProvision Store já está instalada.");
                QuitEngine(ErrorProductVersion);
                return;
            }

            var silentOperation = requestedAction switch
            {
                LaunchAction.Uninstall => SetupOperation.Uninstall,
                LaunchAction.Repair => SetupOperation.Repair,
                _ => _isRelatedUpgrade ? SetupOperation.Upgrade : SetupOperation.Install
            };

            _activeOperation = silentOperation;
            ResolveEffectiveSettings(isFullUi: false, isUpgradeOrRepair: _isRelatedUpgrade || isAlreadyInstalled);
            ApplyVariablesAndPlan(requestedAction);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (args.Status < 0)
            {
                _viewModel?.ShowError("Não foi possível verificar o estado atual do computador.");
                return;
            }

            if (_command?.Action == LaunchAction.Layout)
            {
                _activeOperation = SetupOperation.Install;
                _viewModel?.ShowApplying(SetupOperation.Install);
                _engine?.Plan(LaunchAction.Layout);
                return;
            }

            if (_command?.Action == LaunchAction.Uninstall)
            {
                StartOperation(SetupOperation.Uninstall);
                return;
            }

            if (_isNewerVersionInstalled)
            {
                ExitCode = ErrorProductVersion;
                if (_command?.Display == Display.Passive)
                {
                    CloseWindow();
                }
                else
                {
                    _viewModel?.ShowError("Uma versão mais nova do WinProvision Store já está instalada neste computador.");
                }
                return;
            }

            if (_command?.Action == LaunchAction.Repair)
            {
                StartOperation(SetupOperation.Repair);
                return;
            }

            if (_command?.Display == Display.Passive)
            {
                StartOperation(_isRelatedUpgrade ? SetupOperation.Upgrade : SetupOperation.Install);
                return;
            }

            var isUpgradeOrExisting = _isRelatedUpgrade || isAlreadyInstalled;
            var initialAddToPath = _cmdAddToPath ?? (isUpgradeOrExisting ? _savedAddToPath : null) ?? true;
            // Em instalação nova interativa, ambos os itens vêm marcados por padrão; em upgrade, preserva o estado atual.
            var initialDesktopShortcut = _cmdCreateDesktopShortcut
                ?? (isUpgradeOrExisting ? _detectedDesktopShortcut : null)
                ?? true;

            _viewModel?.SetDetected(
                isAlreadyInstalled,
                _isRelatedUpgrade,
                _cmdInstallFolder ?? _savedInstallFolder,
                initialAddToPath,
                initialDesktopShortcut);
        });

        base.OnDetectComplete(args);
    }

    protected override void OnPlanMsiFeature(PlanMsiFeatureEventArgs args)
    {
        if (args.PackageId == MainMsiPackageId && args.FeatureId == DesktopShortcutFeatureId)
        {
            args.State = _activeOperation == SetupOperation.Uninstall
                ? FeatureState.Absent
                : _effectiveDesktopShortcut ? FeatureState.Local : FeatureState.Absent;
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
                QuitEngine(ExitCode);
            }
            return;
        }

        _engine?.Apply(_hwnd);
        base.OnPlanComplete(args);
    }

    protected override void OnApplyDowngrade(ApplyDowngradeEventArgs args)
    {
        _isNewerVersionInstalled = true;
        base.OnApplyDowngrade(args);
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
            QuitEngine(ExitCode);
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
            else if (_isNewerVersionInstalled)
            {
                _viewModel?.ShowError("Uma versão mais nova do WinProvision Store já está instalada neste computador.");
            }
            else
            {
                _viewModel?.ShowError("A operação foi interrompida antes de ser concluída. Nenhuma alteração parcial foi mantida.");
            }
        });

        base.OnApplyComplete(args);
    }

    protected override void OnShutdown(ShutdownEventArgs args)
    {
        _quitEvent.Set();
        base.OnShutdown(args);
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

        var isRepairOrUpgrade = operation is SetupOperation.Repair or SetupOperation.Upgrade;
        ResolveEffectiveSettings(isFullUi: _command?.Display == Display.Full, isUpgradeOrRepair: isRepairOrUpgrade);
        ApplyVariablesAndPlan(action);
    }

    private void ResolveEffectiveSettings(bool isFullUi, bool isUpgradeOrRepair)
    {
        var defaultFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "WinProvision Store");

        if (isFullUi && _viewModel is not null && _activeOperation != SetupOperation.Repair)
        {
            _effectiveInstallFolder = string.IsNullOrWhiteSpace(_viewModel.InstallFolder)
                ? defaultFolder
                : _viewModel.InstallFolder;
            _effectiveAddToPath = _viewModel.AddToPath;
            _effectiveDesktopShortcut = _viewModel.CreateDesktopShortcut;
            return;
        }

        // Modo silencioso (/quiet), passivo (/passive) ou reparo:
        // prioriza linha de comando explícita -> configuração salva -> padrão seguro.
        _effectiveInstallFolder = _cmdInstallFolder ?? _savedInstallFolder ?? defaultFolder;
        _effectiveAddToPath = _cmdAddToPath ?? _savedAddToPath ?? true;
        _effectiveDesktopShortcut = _cmdCreateDesktopShortcut
            ?? (isUpgradeOrRepair ? _detectedDesktopShortcut : null)
            ?? false;
    }

    private void ApplyVariablesAndPlan(LaunchAction action)
    {
        if (_engine is null)
        {
            return;
        }

        if (action != LaunchAction.Uninstall)
        {
            _engine.SetVariableString("InstallFolder", _effectiveInstallFolder, false);
            _engine.SetVariableString("AddToPath", _effectiveAddToPath ? "1" : "0", false);
            _engine.SetVariableString("CreateDesktopShortcut", _effectiveDesktopShortcut ? "1" : "0", false);
        }

        _engine.Plan(action);
    }

    private void ParseCommandLineOverrides()
    {
        if (_command is null)
        {
            return;
        }

        try
        {
            var parsed = _command.ParseCommandLine();
            if (parsed.Variables is not null)
            {
                foreach (var pair in parsed.Variables)
                {
                    ApplyOverride(pair.Key, pair.Value);
                }
            }

            if (parsed.UnknownCommandLineArgs is not null)
            {
                foreach (var arg in parsed.UnknownCommandLineArgs)
                {
                    var eq = arg.IndexOf('=');
                    if (eq > 0)
                    {
                        var key = arg[..eq].Trim().TrimStart('/', '-');
                        var value = arg[(eq + 1)..].Trim().Trim('"');
                        ApplyOverride(key, value);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _engine?.Log(LogLevel.Verbose, $"Ignorando argumentos adicionais da linha de comando: {ex.Message}");
        }
    }

    private void ApplyOverride(string key, string value)
    {
        if (key.Equals("InstallFolder", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                _cmdInstallFolder = value.Trim().Trim('"');
            }
        }
        else if (key.Equals("AddToPath", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseBoolFlag(value, out var flag))
            {
                _cmdAddToPath = flag;
            }
        }
        else if (key.Equals("CreateDesktopShortcut", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("DesktopShortcut", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseBoolFlag(value, out var flag))
            {
                _cmdCreateDesktopShortcut = flag;
            }
        }
    }

    private static bool TryParseBoolFlag(string value, out bool result)
    {
        var normalized = value.Trim();
        if (normalized is "1" or "true" or "TRUE" or "True" or "yes" or "YES" or "Yes")
        {
            result = true;
            return true;
        }

        if (normalized is "0" or "false" or "FALSE" or "False" or "no" or "NO" or "No")
        {
            result = false;
            return true;
        }

        result = false;
        return false;
    }

    private void ReadSavedPreferences()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(InstallerRegistryKey);
            if (key is null)
            {
                return;
            }

            var folder = key.GetValue("InstallFolder") as string ?? key.GetValue("CliPath") as string;
            if (!string.IsNullOrWhiteSpace(folder))
            {
                _savedInstallFolder = folder.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            if (key.GetValue("AddToPath") is string addToPath && TryParseBoolFlag(addToPath, out var addFlag))
            {
                _savedAddToPath = addFlag;
            }
        }
        catch (Exception ex)
        {
            _engine?.Log(LogLevel.Verbose, $"Não foi possível ler preferências anteriores no registro: {ex.Message}");
        }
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

    private void QuitEngine(int exitCode)
    {
        ExitCode = exitCode;
        if (Interlocked.Exchange(ref _quitSignaled, 1) == 0)
        {
            _engine?.Quit(exitCode);
            _quitEvent.Set();
        }
    }

    private void CancelOperation() => _canceled = true;

    private void CloseWindow() => _window?.Close();
}
