using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>Linha de estado de um componente do ambiente WinPE (Deployment Tools, complemento WinPE ou oscdimg).</summary>
public sealed class WinPeComponentRow
{
    public WinPeComponentRow(
        WinPeComponentKind kind,
        string name,
        bool isInstalled,
        string stateText,
        StatusBadgeSeverity stateTone,
        string versionText,
        string pathText,
        string? detail = null)
    {
        Kind = kind;
        Name = name;
        IsInstalled = isInstalled;
        StateText = stateText;
        StateTone = stateTone;
        VersionText = versionText;
        PathText = pathText;
        Detail = detail ?? string.Empty;
    }

    public WinPeComponentKind Kind { get; }

    public string Name { get; }

    public bool IsInstalled { get; }

    public string StateText { get; }

    public StatusBadgeSeverity StateTone { get; }

    public string VersionText { get; }

    public string PathText { get; }

    public string Detail { get; }

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

/// <summary>
/// Página WinPE: detecta o estado do Windows ADK, complemento WinPE e <c>oscdimg</c> e permite
/// instalar ou reparar os pré-requisitos com progresso, cancelamento e erro visível.
/// A elevação ocorre via <c>IElevationService</c> dentro do motor WinGet ligado em <c>WinProvision.Composition</c>.
/// </summary>
public sealed partial class WinPeViewModel : ObservableObject
{
    private readonly IWinPeEnvironmentDetector _detector;
    private readonly IWinPePrerequisiteInstaller _installer;
    private readonly Action<Action> _dispatch;
    private CancellationTokenSource? _operationCts;
    private WinPeEnvironmentStatus? _lastStatus;

    public WinPeViewModel(
        IWinPeEnvironmentDetector detector,
        IWinPePrerequisiteInstaller installer,
        Action<Action>? dispatch = null)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _dispatch = dispatch ?? (action => action());

        BackCommand = new RelayCommand(() => GoBack());
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !IsBusy);
        InstallOrRepairCommand = new AsyncRelayCommand(InstallOrRepairAsync, () => CanShowInstallAction && !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);

        ResetComponents();
    }

    public Action GoBack { get; set; } = () => { };

    public IRelayCommand BackCommand { get; }

    public IAsyncRelayCommand CheckCommand { get; }

    public IAsyncRelayCommand InstallOrRepairCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public ObservableCollection<WinPeComponentRow> Components { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgress))]
    [NotifyPropertyChangedFor(nameof(CanShowInstallAction))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowInstallAction))]
    private bool _hasStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowInstallAction))]
    private bool _isReady;

    [ObservableProperty]
    private string _requiredVersion = WinPeRequiredVersions.AdkAndWinPeVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKitsRoot))]
    private string _kitsRoot = string.Empty;

    [ObservableProperty]
    private string _healthText = Localizer.T("WinPE health: not checked");

    [ObservableProperty]
    private StatusBadgeSeverity _healthTone = StatusBadgeSeverity.Info;

    [ObservableProperty]
    private string _statusMessage = Localizer.T("WinPE environment not checked yet.");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isProgressIndeterminate = true;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private string _progressMessage = string.Empty;

    public bool ShowProgress => IsBusy;

    public bool HasKitsRoot => !string.IsNullOrWhiteSpace(KitsRoot);

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool CanShowInstallAction => HasStatus && !IsReady;

    partial void OnIsBusyChanged(bool value)
    {
        CheckCommand.NotifyCanExecuteChanged();
        InstallOrRepairCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    partial void OnHasStatusChanged(bool value) => InstallOrRepairCommand.NotifyCanExecuteChanged();

    partial void OnIsReadyChanged(bool value) => InstallOrRepairCommand.NotifyCanExecuteChanged();

    /// <summary>Chamado ao abrir a página: dispara a verificação sem bloquear a interface.</summary>
    public Task OnEnterAsync() => IsBusy ? Task.CompletedTask : CheckAsync();

    public async Task CheckAsync()
    {
        if (IsBusy)
            return;

        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        IsBusy = true;
        ErrorMessage = string.Empty;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressMessage = Localizer.T("Checking WinPE environment...");
        HealthText = Localizer.T("Checking...");
        HealthTone = StatusBadgeSeverity.Info;

        try
        {
            await DetectCoreAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusMessage = Localizer.T("WinPE check cancelled.");
            if (_lastStatus is { } previous)
            {
                ApplyHealth(previous.Health);
            }
            else
            {
                HealthText = Localizer.T("WinPE health: not checked");
                HealthTone = StatusBadgeSeverity.Info;
            }
        }
        catch (Exception ex)
        {
            HealthText = Localizer.T("WinPE health: error");
            HealthTone = StatusBadgeSeverity.Error;
            ErrorMessage = string.Format(Localizer.T("Failed to check the WinPE environment: {0}"), ex.Message);
        }
        finally
        {
            _operationCts = null;
            ProgressMessage = string.Empty;
            IsBusy = false;
        }
    }

    public async Task InstallOrRepairAsync()
    {
        if (IsBusy)
            return;

        if (_lastStatus is not { } current)
        {
            ErrorMessage = Localizer.T("Check the WinPE environment before installing or repairing.");
            return;
        }

        if (current.IsReady)
            return;

        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        IsBusy = true;
        ErrorMessage = string.Empty;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressMessage = Localizer.T("Installing WinPE prerequisites...");

        var progress = new DirectProgress(step => _dispatch(() => ApplyProgress(step)));

        try
        {
            var result = await Task.Run(() => _installer.InstallOrRepairAsync(current, progress, cts.Token), cts.Token);
            if (result.Status == OperationStatus.Cancelled || cts.IsCancellationRequested)
            {
                StatusMessage = string.IsNullOrWhiteSpace(result.Message)
                    ? Localizer.T("WinPE installation cancelled.")
                    : result.Message;
                return;
            }

            if (!result.IsSuccess)
            {
                ErrorMessage = result.Status == OperationStatus.RequiresElevation && string.IsNullOrWhiteSpace(result.Message)
                    ? Localizer.T("Elevation is required to install or repair the WinPE environment.")
                    : result.Message ?? Localizer.T("Failed to install or repair the WinPE environment.");
                return;
            }

            IsProgressIndeterminate = true;
            ProgressMessage = Localizer.T("Checking WinPE environment...");
            await DetectCoreAsync(cts.Token);

            if (result.Status is OperationStatus.NeedsReboot or OperationStatus.PartialSuccess && !string.IsNullOrWhiteSpace(result.Message))
                StatusMessage = result.Message;
            else if (IsReady)
                StatusMessage = result.Message ?? Localizer.T("WinPE installation completed.");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusMessage = Localizer.T("WinPE installation cancelled.");
        }
        catch (Exception ex)
        {
            ErrorMessage = string.IsNullOrWhiteSpace(ex.Message)
                ? Localizer.T("Failed to install or repair the WinPE environment.")
                : ex.Message;
        }
        finally
        {
            _operationCts = null;
            ProgressMessage = string.Empty;
            IsBusy = false;
        }
    }

    private void Cancel() => _operationCts?.Cancel();

    private async Task DetectCoreAsync(CancellationToken cancellationToken)
    {
        var status = await Task.Run(() => _detector.DetectAsync(cancellationToken), cancellationToken);
        ApplyStatus(status);
    }

    private void ApplyProgress(OperationProgress step)
    {
        if (!string.IsNullOrWhiteSpace(step.Message))
            ProgressMessage = step.Message;

        if (step.Percentage is { } pct)
        {
            IsProgressIndeterminate = false;
            ProgressValue = Math.Clamp(pct, 0, 100);
        }
        else
        {
            IsProgressIndeterminate = true;
        }
    }

    private void ApplyStatus(WinPeEnvironmentStatus status)
    {
        _lastStatus = status;
        HasStatus = true;
        IsReady = status.IsReady;
        RequiredVersion = string.IsNullOrWhiteSpace(status.RequiredVersion)
            ? WinPeRequiredVersions.AdkAndWinPeVersion
            : status.RequiredVersion;
        KitsRoot = status.KitsRoot ?? string.Empty;
        ApplyHealth(status.Health);
        StatusMessage = !string.IsNullOrWhiteSpace(status.Message)
            ? status.Message
            : status.IsReady
                ? Localizer.T("WinPE environment is ready.")
                : string.Empty;

        Components.Clear();
        Components.Add(ToRow(status.DeploymentTools));
        Components.Add(ToRow(status.WinPeAddon));
        Components.Add(ToRow(status.Oscdimg));
    }

    private void ApplyHealth(WinPeEnvironmentHealth health)
    {
        (HealthText, HealthTone) = health switch
        {
            WinPeEnvironmentHealth.Ready => (Localizer.T("Ready"), StatusBadgeSeverity.Success),
            WinPeEnvironmentHealth.Missing => (Localizer.T("WinPE health: missing"), StatusBadgeSeverity.Error),
            WinPeEnvironmentHealth.Partial => (Localizer.T("WinPE health: partial"), StatusBadgeSeverity.Warning),
            WinPeEnvironmentHealth.VersionMismatch => (Localizer.T("WinPE health: version mismatch"), StatusBadgeSeverity.Error),
            WinPeEnvironmentHealth.Outdated => (Localizer.T("WinPE health: outdated"), StatusBadgeSeverity.Warning),
            WinPeEnvironmentHealth.UnsupportedLine => (Localizer.T("WinPE health: unsupported line"), StatusBadgeSeverity.Error),
            _ => (Localizer.T("WinPE health: not checked"), StatusBadgeSeverity.Info),
        };
    }

    private void ResetComponents()
    {
        var notChecked = Localizer.T("WinPE health: not checked");
        var notAvailable = Localizer.T("Not available");
        Components.Clear();
        Components.Add(new WinPeComponentRow(WinPeComponentKind.DeploymentTools, ComponentName(WinPeComponentKind.DeploymentTools), false, notChecked, StatusBadgeSeverity.Info, notAvailable, notAvailable));
        Components.Add(new WinPeComponentRow(WinPeComponentKind.WinPeAddon, ComponentName(WinPeComponentKind.WinPeAddon), false, notChecked, StatusBadgeSeverity.Info, notAvailable, notAvailable));
        Components.Add(new WinPeComponentRow(WinPeComponentKind.Oscdimg, ComponentName(WinPeComponentKind.Oscdimg), false, notChecked, StatusBadgeSeverity.Info, notAvailable, notAvailable));
    }

    private static WinPeComponentRow ToRow(WinPeComponentStatus component)
    {
        var notAvailable = Localizer.T("Not available");
        return new WinPeComponentRow(
            component.Kind,
            ComponentName(component.Kind),
            component.IsInstalled,
            component.IsInstalled ? Localizer.T("Installed") : Localizer.T("Not installed"),
            component.IsInstalled ? StatusBadgeSeverity.Success : StatusBadgeSeverity.Error,
            string.IsNullOrWhiteSpace(component.Version) ? notAvailable : component.Version,
            string.IsNullOrWhiteSpace(component.Path) ? notAvailable : component.Path,
            component.Detail);
    }

    private static string ComponentName(WinPeComponentKind kind) => kind switch
    {
        WinPeComponentKind.DeploymentTools => Localizer.T("Deployment Tools (ADK)"),
        WinPeComponentKind.WinPeAddon => Localizer.T("WinPE add-on"),
        WinPeComponentKind.Oscdimg => Localizer.T("oscdimg (ISO creation)"),
        _ => kind.ToString(),
    };

    private sealed class DirectProgress(Action<OperationProgress> report) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => report(value);
    }
}
