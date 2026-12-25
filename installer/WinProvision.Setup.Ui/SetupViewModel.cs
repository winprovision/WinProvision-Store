using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace WinProvision.Setup.Ui;

public enum SetupStage
{
    Welcome,
    Maintenance,
    Applying,
    Complete,
    Error
}

public enum SetupOperation
{
    Install,
    Upgrade,
    Repair,
    Uninstall
}

public sealed partial class SetupViewModel : ObservableObject
{
    private readonly Action<SetupOperation> _startAction;
    private readonly Action _cancelAction;
    private readonly Action _closeAction;
    private readonly Func<Task<string?>> _browseFolderAction;

    public SetupViewModel(
        SetupText text,
        string version,
        string defaultInstallFolder,
        Action<SetupOperation> startAction,
        Action cancelAction,
        Action closeAction,
        Func<Task<string?>> browseFolderAction)
    {
        Text = text;
        VersionText = $"v{version} • x64";
        _progressTitle = Text.InstallingTitle;
        _progressSubtitle = Text.PreparingInstall;
        _completeTitle = Text.InstallDoneTitle;
        _completeSubtitle = Text.InstallDone;
        _errorMessage = Text.OperationFailed;
        _installFolder = defaultInstallFolder;
        _startAction = startAction;
        _cancelAction = cancelAction;
        _closeAction = closeAction;
        _browseFolderAction = browseFolderAction;
    }

    public SetupText Text { get; }

    public string VersionText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcome))]
    [NotifyPropertyChangedFor(nameof(IsMaintenance))]
    [NotifyPropertyChangedFor(nameof(IsApplying))]
    [NotifyPropertyChangedFor(nameof(IsComplete))]
    [NotifyPropertyChangedFor(nameof(IsError))]
    private SetupStage _stage = SetupStage.Welcome;

    [ObservableProperty]
    private SetupOperation _pendingOperation = SetupOperation.Install;

    [ObservableProperty]
    private string _installFolder;

    [ObservableProperty]
    private bool _addToPath = true;

    [ObservableProperty]
    private bool _createDesktopShortcut = true;

    [ObservableProperty]
    private int _progressPercent;

    [ObservableProperty]
    private string _progressTitle;

    [ObservableProperty]
    private string _progressSubtitle;

    [ObservableProperty]
    private string _completeTitle;

    [ObservableProperty]
    private string _completeSubtitle;

    [ObservableProperty]
    private bool _restartRequired;

    [ObservableProperty]
    private string _errorMessage;

    [ObservableProperty]
    private bool _canCancel = true;

    public bool IsWelcome => Stage == SetupStage.Welcome;
    public bool IsMaintenance => Stage == SetupStage.Maintenance;
    public bool IsApplying => Stage == SetupStage.Applying;
    public bool IsComplete => Stage == SetupStage.Complete;
    public bool IsError => Stage == SetupStage.Error;

    public string PrimaryActionLabel => PendingOperation == SetupOperation.Upgrade ? Text.Update : Text.Install;

    partial void OnPendingOperationChanged(SetupOperation value) =>
        OnPropertyChanged(nameof(PrimaryActionLabel));

    public void SetDetected(
        bool isAlreadyInstalled,
        bool isUpgrade,
        string? initialInstallFolder = null,
        bool? initialAddToPath = null,
        bool? initialDesktopShortcut = null)
    {
        if (!string.IsNullOrWhiteSpace(initialInstallFolder))
        {
            InstallFolder = initialInstallFolder;
        }

        if (initialAddToPath.HasValue)
        {
            AddToPath = initialAddToPath.Value;
        }

        if (initialDesktopShortcut.HasValue)
        {
            CreateDesktopShortcut = initialDesktopShortcut.Value;
        }

        if (isUpgrade)
        {
            PendingOperation = SetupOperation.Upgrade;
            Stage = SetupStage.Welcome;
        }
        else if (isAlreadyInstalled)
        {
            PendingOperation = SetupOperation.Repair;
            Stage = SetupStage.Maintenance;
        }
        else
        {
            PendingOperation = SetupOperation.Install;
            Stage = SetupStage.Welcome;
        }
    }

    public void ShowApplying(SetupOperation operation)
    {
        PendingOperation = operation;
        ProgressPercent = 0;
        CanCancel = true;
        (ProgressTitle, ProgressSubtitle) = operation switch
        {
            SetupOperation.Upgrade => (Text.UpdatingTitle, Text.PreparingUpdate),
            SetupOperation.Repair => (Text.RepairingTitle, Text.CheckingFiles),
            SetupOperation.Uninstall => (Text.UninstallingTitle, Text.PreparingRemoval),
            _ => (Text.InstallingTitle, Text.PreparingInstall)
        };
        Stage = SetupStage.Applying;
    }

    public void UpdateProgress(int percent, string friendlyPhase)
    {
        ProgressPercent = Math.Clamp(percent, 0, 100);
        if (!string.IsNullOrWhiteSpace(friendlyPhase))
        {
            ProgressSubtitle = friendlyPhase;
        }
    }

    public void ShowComplete(SetupOperation operation, bool restartRequired)
    {
        RestartRequired = restartRequired;
        (CompleteTitle, CompleteSubtitle) = operation switch
        {
            SetupOperation.Upgrade => (
                Text.UpdateDoneTitle,
                restartRequired
                    ? Text.UpdateRestart
                    : Text.UpdateDone),
            SetupOperation.Repair => (
                Text.RepairDoneTitle,
                restartRequired
                    ? Text.RepairRestart
                    : Text.RepairDone),
            SetupOperation.Uninstall => (
                Text.UninstallDoneTitle,
                restartRequired
                    ? Text.UninstallRestart
                    : Text.UninstallDone),
            _ => (
                Text.InstallDoneTitle,
                restartRequired
                    ? Text.InstallRestart
                    : Text.InstallDone)
        };
        Stage = SetupStage.Complete;
    }

    public void ShowError(string message)
    {
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? Text.OperationFailed : message;
        Stage = SetupStage.Error;
    }

    [RelayCommand]
    private void Install() => _startAction(PendingOperation);

    [RelayCommand]
    private void Repair() => _startAction(SetupOperation.Repair);

    [RelayCommand]
    private void Uninstall() => _startAction(SetupOperation.Uninstall);

    [RelayCommand]
    private async Task BrowseFolderAsync()
    {
        var selected = await _browseFolderAction();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            InstallFolder = selected;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (Stage == SetupStage.Applying)
        {
            CanCancel = false;
            ProgressSubtitle = Text.Cancelling;
            _cancelAction();
        }
        else
        {
            _closeAction();
        }
    }

    [RelayCommand]
    private void Close() => _closeAction();
}
