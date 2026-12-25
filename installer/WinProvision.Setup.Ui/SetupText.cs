using System.Globalization;

namespace WinProvision.Setup.Ui;

/// <summary>Textos da interface do instalador. <c>required</c> faz o compilador recusar um idioma incompleto.</summary>
public sealed record SetupText
{
    public required string WindowTitle { get; init; }
    public required string Minimize { get; init; }
    public required string Close { get; init; }
    public required string Cancel { get; init; }
    public required string Tagline { get; init; }
    public required string InstallFolderLabel { get; init; }
    public required string Browse { get; init; }
    public required string FolderPickerTitle { get; init; }
    public required string AddToPathTitle { get; init; }
    public required string AddToPathDescription { get; init; }
    public required string DesktopShortcutTitle { get; init; }
    public required string DesktopShortcutDescription { get; init; }
    public required string AlreadyInstalledTitle { get; init; }
    public required string AlreadyInstalledSubtitle { get; init; }
    public required string Repair { get; init; }
    public required string RepairDescription { get; init; }
    public required string Uninstall { get; init; }
    public required string UninstallDescription { get; init; }
    public required string ErrorTitle { get; init; }
    public required string Install { get; init; }
    public required string Update { get; init; }
    public required string InstallingTitle { get; init; }
    public required string PreparingInstall { get; init; }
    public required string UpdatingTitle { get; init; }
    public required string PreparingUpdate { get; init; }
    public required string RepairingTitle { get; init; }
    public required string CheckingFiles { get; init; }
    public required string UninstallingTitle { get; init; }
    public required string PreparingRemoval { get; init; }
    public required string Cancelling { get; init; }
    public required string InstallDoneTitle { get; init; }
    public required string InstallDone { get; init; }
    public required string InstallRestart { get; init; }
    public required string UpdateDoneTitle { get; init; }
    public required string UpdateDone { get; init; }
    public required string UpdateRestart { get; init; }
    public required string RepairDoneTitle { get; init; }
    public required string RepairDone { get; init; }
    public required string RepairRestart { get; init; }
    public required string UninstallDoneTitle { get; init; }
    public required string UninstallDone { get; init; }
    public required string UninstallRestart { get; init; }
    public required string Done { get; init; }
    public required string DetectFailed { get; init; }
    public required string NewerVersionInstalled { get; init; }
    public required string PlanFailed { get; init; }
    public required string OperationCancelled { get; init; }
    public required string OperationFailed { get; init; }
    public required string RemovingFiles { get; init; }
    public required string RemovingShortcuts { get; init; }
    public required string PreparingRepair { get; init; }
    public required string RestoringFiles { get; init; }
    public required string FinishingRepair { get; init; }
    public required string PreparingFiles { get; init; }
    public required string InstallingApp { get; init; }
    public required string ConfiguringShortcuts { get; init; }
    public required string Finishing { get; init; }

    public static SetupText PtBr { get; } = new()
    {
        WindowTitle = "Instalador do WinProvision Store",
        Minimize = "Minimizar",
        Close = "Fechar",
        Cancel = "Cancelar",
        Tagline = "Gerenciador de pacotes e provisionamento para Windows.",
        InstallFolderLabel = "Pasta de instalação",
        Browse = "Alterar...",
        FolderPickerTitle = "Escolha a pasta de instalação",
        AddToPathTitle = "Adicionar ao PATH do sistema",
        AddToPathDescription = "Permite usar o comando winprovision em qualquer terminal.",
        DesktopShortcutTitle = "Criar ícone na Área de Trabalho",
        DesktopShortcutDescription = "Adiciona um atalho rápido para abrir o WinProvision Store.",
        AlreadyInstalledTitle = "WinProvision Store já está instalado",
        AlreadyInstalledSubtitle = "Escolha o que deseja fazer com a instalação atual.",
        Repair = "Reparar",
        RepairDescription = "Verifica e restaura os arquivos do aplicativo neste computador.",
        Uninstall = "Desinstalar",
        UninstallDescription = "Remove o WinProvision Store, seus atalhos e a entrada no PATH.",
        ErrorTitle = "Não foi possível concluir",
        Install = "Instalar",
        Update = "Atualizar",
        InstallingTitle = "Instalando o WinProvision Store...",
        PreparingInstall = "Preparando a instalação...",
        UpdatingTitle = "Atualizando o WinProvision Store...",
        PreparingUpdate = "Preparando a atualização...",
        RepairingTitle = "Reparando o WinProvision Store...",
        CheckingFiles = "Verificando arquivos instalados...",
        UninstallingTitle = "Desinstalando o WinProvision Store...",
        PreparingRemoval = "Preparando a remoção...",
        Cancelling = "Cancelando...",
        InstallDoneTitle = "Instalação concluída!",
        InstallDone = "O WinProvision Store está pronto para uso.",
        InstallRestart = "Reinicie o computador para concluir a instalação.",
        UpdateDoneTitle = "Atualização concluída!",
        UpdateDone = "O WinProvision Store foi atualizado com sucesso.",
        UpdateRestart = "Reinicie o computador para concluir a atualização.",
        RepairDoneTitle = "Reparo concluído!",
        RepairDone = "Os arquivos do WinProvision Store foram verificados e restaurados.",
        RepairRestart = "Reinicie o computador para concluir o reparo.",
        UninstallDoneTitle = "Desinstalação concluída!",
        UninstallDone = "O WinProvision Store foi removido deste computador.",
        UninstallRestart = "Reinicie o computador para concluir a remoção.",
        Done = "Concluído.",
        DetectFailed = "Não foi possível verificar o estado atual do computador.",
        NewerVersionInstalled = "Uma versão mais nova do WinProvision Store já está instalada neste computador.",
        PlanFailed = "Não foi possível preparar a instalação. Verifique se você tem permissão de administrador.",
        OperationCancelled = "A operação foi cancelada.",
        OperationFailed = "A operação foi interrompida antes de ser concluída. Nenhuma alteração parcial foi mantida.",
        RemovingFiles = "Removendo arquivos do aplicativo...",
        RemovingShortcuts = "Removendo atalhos e finalizando...",
        PreparingRepair = "Preparando o reparo...",
        RestoringFiles = "Restaurando arquivos do aplicativo...",
        FinishingRepair = "Finalizando reparo...",
        PreparingFiles = "Preparando os arquivos...",
        InstallingApp = "Instalando o WinProvision Store...",
        ConfiguringShortcuts = "Configurando atalhos e ambiente...",
        Finishing = "Finalizando...",
    };

    public static SetupText En { get; } = new()
    {
        WindowTitle = "WinProvision Store Setup",
        Minimize = "Minimize",
        Close = "Close",
        Cancel = "Cancel",
        Tagline = "Package manager and provisioning for Windows.",
        InstallFolderLabel = "Installation folder",
        Browse = "Change...",
        FolderPickerTitle = "Choose the installation folder",
        AddToPathTitle = "Add to the system PATH",
        AddToPathDescription = "Lets you run the winprovision command from any terminal.",
        DesktopShortcutTitle = "Create a desktop icon",
        DesktopShortcutDescription = "Adds a shortcut to open WinProvision Store.",
        AlreadyInstalledTitle = "WinProvision Store is already installed",
        AlreadyInstalledSubtitle = "Choose what to do with the current installation.",
        Repair = "Repair",
        RepairDescription = "Checks and restores the application files on this computer.",
        Uninstall = "Uninstall",
        UninstallDescription = "Removes WinProvision Store, its shortcuts and the PATH entry.",
        ErrorTitle = "Something went wrong",
        Install = "Install",
        Update = "Update",
        InstallingTitle = "Installing WinProvision Store...",
        PreparingInstall = "Preparing the installation...",
        UpdatingTitle = "Updating WinProvision Store...",
        PreparingUpdate = "Preparing the update...",
        RepairingTitle = "Repairing WinProvision Store...",
        CheckingFiles = "Checking installed files...",
        UninstallingTitle = "Uninstalling WinProvision Store...",
        PreparingRemoval = "Preparing the removal...",
        Cancelling = "Cancelling...",
        InstallDoneTitle = "Installation complete!",
        InstallDone = "WinProvision Store is ready to use.",
        InstallRestart = "Restart your computer to finish the installation.",
        UpdateDoneTitle = "Update complete!",
        UpdateDone = "WinProvision Store was updated.",
        UpdateRestart = "Restart your computer to finish the update.",
        RepairDoneTitle = "Repair complete!",
        RepairDone = "WinProvision Store files were checked and restored.",
        RepairRestart = "Restart your computer to finish the repair.",
        UninstallDoneTitle = "Uninstall complete!",
        UninstallDone = "WinProvision Store was removed from this computer.",
        UninstallRestart = "Restart your computer to finish the removal.",
        Done = "Done.",
        DetectFailed = "Could not check the current state of this computer.",
        NewerVersionInstalled = "A newer version of WinProvision Store is already installed on this computer.",
        PlanFailed = "Could not prepare the installation. Check that you have administrator permission.",
        OperationCancelled = "The operation was cancelled.",
        OperationFailed = "The operation stopped before finishing. No partial changes were kept.",
        RemovingFiles = "Removing application files...",
        RemovingShortcuts = "Removing shortcuts and finishing...",
        PreparingRepair = "Preparing the repair...",
        RestoringFiles = "Restoring application files...",
        FinishingRepair = "Finishing the repair...",
        PreparingFiles = "Preparing files...",
        InstallingApp = "Installing WinProvision Store...",
        ConfiguringShortcuts = "Setting up shortcuts and environment...",
        Finishing = "Finishing...",
    };

    public static SetupText For(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName == "pt" ? PtBr : En;
}
