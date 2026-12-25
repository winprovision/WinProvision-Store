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
        string version,
        string defaultInstallFolder,
        Action<SetupOperation> startAction,
        Action cancelAction,
        Action closeAction,
        Func<Task<string?>> browseFolderAction)
    {
        VersionText = $"v{version} • x64";
        _installFolder = defaultInstallFolder;
        _startAction = startAction;
        _cancelAction = cancelAction;
        _closeAction = closeAction;
        _browseFolderAction = browseFolderAction;
    }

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
    private string _progressTitle = "Instalando o WinProvision Store...";

    [ObservableProperty]
    private string _progressSubtitle = "Preparando a instalação...";

    [ObservableProperty]
    private string _completeTitle = "Instalação concluída!";

    [ObservableProperty]
    private string _completeSubtitle = "O WinProvision Store está pronto para uso.";

    [ObservableProperty]
    private bool _restartRequired;

    [ObservableProperty]
    private string _errorMessage = "Ocorreu um problema durante a operação. Tente executar o instalador novamente.";

    [ObservableProperty]
    private bool _canCancel = true;

    public bool IsWelcome => Stage == SetupStage.Welcome;
    public bool IsMaintenance => Stage == SetupStage.Maintenance;
    public bool IsApplying => Stage == SetupStage.Applying;
    public bool IsComplete => Stage == SetupStage.Complete;
    public bool IsError => Stage == SetupStage.Error;

    public string PrimaryActionLabel => PendingOperation == SetupOperation.Upgrade ? "Atualizar" : "Instalar";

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
            SetupOperation.Upgrade => ("Atualizando o WinProvision Store...", "Preparando a atualização..."),
            SetupOperation.Repair => ("Reparando o WinProvision Store...", "Verificando arquivos instalados..."),
            SetupOperation.Uninstall => ("Desinstalando o WinProvision Store...", "Preparando a remoção..."),
            _ => ("Instalando o WinProvision Store...", "Preparando a instalação...")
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
                "Atualização concluída!",
                restartRequired
                    ? "Reinicie o computador para concluir a atualização."
                    : "O WinProvision Store foi atualizado com sucesso."),
            SetupOperation.Repair => (
                "Reparo concluído!",
                restartRequired
                    ? "Reinicie o computador para concluir o reparo."
                    : "Os arquivos do WinProvision Store foram verificados e restaurados."),
            SetupOperation.Uninstall => (
                "Desinstalação concluída!",
                restartRequired
                    ? "Reinicie o computador para concluir a remoção."
                    : "O WinProvision Store foi removido deste computador."),
            _ => (
                "Instalação concluída!",
                restartRequired
                    ? "Reinicie o computador para concluir a instalação."
                    : "O WinProvision Store está pronto para uso.")
        };
        Stage = SetupStage.Complete;
    }

    public void ShowError(string message)
    {
        ErrorMessage = string.IsNullOrWhiteSpace(message)
            ? "Não foi possível concluir a operação. Tente novamente."
            : message;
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
            ProgressSubtitle = "Cancelando...";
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
