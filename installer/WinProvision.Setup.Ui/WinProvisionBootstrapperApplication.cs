using System.Globalization;
using System.Runtime.InteropServices;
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
    private const int ErrorSuccessRebootRequired = 3010;
    private const string MsiUpgradeCode = "{8E1B7C52-3A4F-4D9E-9B61-2F7A5C0D4E13}";

    private readonly ManualResetEventSlim _quitEvent = new(false);
    private readonly SetupText _text = SetupText.For(CultureInfo.CurrentUICulture);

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
    private bool _operationStarted;
    private int _quitSignaled;
    private SetupOperation _activeOperation = SetupOperation.Install;
    private int _cachePercent;
    private int _executePercent;

    // Sobrescritas explícitas recebidas na linha de comando (ex.: /quiet ADDTOPATH=0 DESKTOPSHORTCUT=1).
    private readonly CommandLineOverrides _overrides = new();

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
        var initialFolder = _overrides.InstallFolder ?? _savedInstallFolder ?? defaultFolder;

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
                    _text,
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

        ExitCode = SetupLogic.ResolveExitCode(ExitCode, _operationStarted);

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
            if (silentOperation == SetupOperation.Uninstall)
            {
                _ = Task.Run(() => QuitEngine(UninstallProducts(silent: true)));
                return;
            }

            ResolveEffectiveSettings(isFullUi: false, isUpgradeOrRepair: _isRelatedUpgrade || isAlreadyInstalled);
            ApplyVariablesAndPlan(requestedAction);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (args.Status < 0)
            {
                _operationStarted = true;
                ExitCode = args.Status;
                Fail(_text.DetectFailed);
                return;
            }

            if (_command?.Action == LaunchAction.Layout)
            {
                _activeOperation = SetupOperation.Install;
                _operationStarted = true;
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
                _operationStarted = true;
                Fail(_text.NewerVersionInstalled);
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
            var initialAddToPath = _overrides.AddToPath ?? (isUpgradeOrExisting ? _savedAddToPath : null) ?? true;
            // Em instalação nova interativa, ambos os itens vêm marcados por padrão; em upgrade, preserva o estado atual.
            var initialDesktopShortcut = ResolveDesktopShortcut(isUpgradeOrExisting, newInstallDefault: true);

            _viewModel?.SetDetected(
                isAlreadyInstalled,
                _isRelatedUpgrade,
                _overrides.InstallFolder ?? _savedInstallFolder,
                initialAddToPath,
                initialDesktopShortcut);
        });

        base.OnDetectComplete(args);
    }

    protected override void OnPlanPackageBegin(PlanPackageBeginEventArgs args)
    {
        // Por padrão o Burn não repara um pacote Permanent: o pedido precisa ser explícito.
        if (args.PackageId == MainMsiPackageId && _activeOperation == SetupOperation.Repair)
        {
            args.State = RequestState.Repair;
        }

        base.OnPlanPackageBegin(args);
    }

    protected override void OnPlanMsiFeature(PlanMsiFeatureEventArgs args)
    {
        // Pedir uma feature faz o Burn passar ADDLOCAL só com o que foi pedido: a principal precisa estar na lista,
        // senão o MSI instala apenas o atalho.
        if (args.PackageId == MainMsiPackageId)
        {
            args.State = SetupLogic.IncludesFeature(args.FeatureId == DesktopShortcutFeatureId, _effectiveDesktopShortcut)
                ? FeatureState.Local
                : FeatureState.Absent;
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
                    Fail(_text.PlanFailed));
            }
            else
            {
                QuitEngine(ExitCode);
            }
            return;
        }

        // O Burn recusa Apply sem janela (E_INVALIDARG), inclusive em /quiet; sem este cuidado o processo nunca termina.
        try
        {
            _engine?.Apply(_hwnd == IntPtr.Zero ? GetDesktopWindow() : _hwnd);
        }
        catch (Exception ex)
        {
            _engine?.Log(LogLevel.Error, $"Falha ao iniciar a aplicação do plano: {ex.Message}");
            ExitCode = ex.HResult;
            if (_hasInteractiveUi)
            {
                Dispatcher.UIThread.Post(() => Fail(_text.PlanFailed));
            }
            else
            {
                QuitEngine(ExitCode);
            }
        }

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
                _viewModel?.UpdateProgress(100, _text.Done);
                _viewModel?.ShowComplete(_activeOperation, restartRequired);

                if (_command?.Display == Display.Passive)
                {
                    CloseWindow();
                }
            }
            else if (_canceled)
            {
                // Sai da tela de progresso antes de fechar: nela a janela recusa o fechamento durante o cancelamento.
                _viewModel?.ShowError(_text.OperationCancelled);
                CloseWindow();
            }
            else if (_isNewerVersionInstalled)
            {
                Fail(_text.NewerVersionInstalled);
            }
            else
            {
                Fail(_text.OperationFailed);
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
        _operationStarted = true;
        _canceled = false;
        _cachePercent = 0;
        _executePercent = 0;

        _viewModel?.ShowApplying(operation);

        if (operation == SetupOperation.Uninstall)
        {
            StartUninstall();
            return;
        }

        var action = operation switch
        {
            SetupOperation.Repair => LaunchAction.Repair,
            _ => LaunchAction.Install
        };

        var isRepairOrUpgrade = operation is SetupOperation.Repair or SetupOperation.Upgrade;
        ResolveEffectiveSettings(isFullUi: _command?.Display == Display.Full, isUpgradeOrRepair: isRepairOrUpgrade);
        ApplyVariablesAndPlan(action);
    }

    // O msiexec mostra o próprio progresso e não aceita cancelamento por aqui.
    private void StartUninstall()
    {
        _viewModel!.CanCancel = false;
        var silent = _command?.Display is not (Display.Full or Display.Passive);
        _ = Task.Run(() =>
        {
            var exitCode = UninstallProducts(silent);
            Dispatcher.UIThread.Post(() =>
            {
                ExitCode = exitCode;
                _viewModel.CanCancel = true;
                if (exitCode is 0 or ErrorSuccessRebootRequired)
                {
                    _viewModel.ShowComplete(SetupOperation.Uninstall, exitCode == ErrorSuccessRebootRequired);
                    if (_command?.Display == Display.Passive)
                    {
                        CloseWindow();
                    }
                }
                else
                {
                    Fail(_text.OperationFailed);
                }
            });
        });
    }

    private int UninstallProducts(bool silent)
    {
        try
        {
            var result = 0;
            foreach (var product in MsiProducts.Installed(MsiUpgradeCode))
            {
                var exitCode = MsiProducts.Uninstall(product, silent);
                _engine?.Log(LogLevel.Standard, $"msiexec /x {product}: {exitCode}");
                result = exitCode == 0 ? result : exitCode;
            }

            return result;
        }
        catch (Exception ex)
        {
            _engine?.Log(LogLevel.Error, $"Falha ao desinstalar: {ex.Message}");
            return ex.HResult;
        }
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
        _effectiveInstallFolder = _overrides.InstallFolder ?? _savedInstallFolder ?? defaultFolder;
        _effectiveAddToPath = _overrides.AddToPath ?? _savedAddToPath ?? true;
        _effectiveDesktopShortcut = ResolveDesktopShortcut(isUpgradeOrRepair, newInstallDefault: false);
    }

    // Numa atualização o ProductCode muda e o Burn informa as features do pacote novo como ausentes:
    // a detecção só vale para o mesmo pacote; senão, vale o atalho que já existe.
    private bool ResolveDesktopShortcut(bool isExistingInstall, bool newInstallDefault) =>
        SetupLogic.ResolveDesktopShortcut(
            _overrides.DesktopShortcut,
            isExistingInstall,
            _isPackagePresent ? _detectedDesktopShortcut : null,
            File.Exists(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                "WinProvision Store.lnk")),
            newInstallDefault);

    private void ApplyVariablesAndPlan(LaunchAction action)
    {
        if (_engine is null)
        {
            return;
        }

        _engine.SetVariableString("InstallFolder", _effectiveInstallFolder, false);
        _engine.SetVariableString("AddToPath", _effectiveAddToPath ? "1" : "0", false);
        _engine.SetVariableString("CreateDesktopShortcut", _effectiveDesktopShortcut ? "1" : "0", false);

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
                    _overrides.Apply(pair.Key, pair.Value);
                }
            }

            if (parsed.UnknownCommandLineArgs is not null)
            {
                foreach (var arg in parsed.UnknownCommandLineArgs)
                {
                    _overrides.ApplyArgument(arg);
                }
            }
        }
        catch (Exception ex)
        {
            _engine?.Log(LogLevel.Verbose, $"Ignorando argumentos adicionais da linha de comando: {ex.Message}");
        }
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

            if (key.GetValue("AddToPath") is string addToPath)
            {
                _savedAddToPath = SetupLogic.ParseFlag(addToPath);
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

        // Sem mensagens técnicas ou logs na tela.
        var combined = SetupLogic.CombineProgress(_cachePercent, _executePercent);
        var phase = _activeOperation switch
        {
            SetupOperation.Uninstall => combined switch
            {
                < 25 => _text.PreparingRemoval,
                < 70 => _text.RemovingFiles,
                _ => _text.RemovingShortcuts
            },
            SetupOperation.Repair => combined switch
            {
                < 25 => _text.PreparingRepair,
                < 70 => _text.RestoringFiles,
                _ => _text.FinishingRepair
            },
            _ => combined switch
            {
                < 20 => _text.PreparingFiles,
                < 65 => _text.InstallingTitle,
                < 90 => _text.ConfiguringShortcuts,
                _ => _text.Finishing
            }
        };

        Dispatcher.UIThread.Post(() => _viewModel.UpdateProgress(combined, phase));
    }

    // Em /passive ninguém está olhando: a janela fecha e o código de saída leva o erro a quem chamou.
    private void Fail(string message)
    {
        _viewModel?.ShowError(message);
        if (_command?.Display == Display.Passive)
        {
            CloseWindow();
        }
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

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    private void CancelOperation() => _canceled = true;

    private void CloseWindow() => _window?.Close();
}
