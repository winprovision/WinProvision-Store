namespace WinProvision.Contracts.Provisioning;

/// <summary>
/// Caminhos canônicos compartilhados entre os módulos WinPE, Unattend e App na mídia de instalação
/// e no Windows instalado.
/// </summary>
public static class ProvisioningMediaLayout
{
    public const string RootFolder = "WinProvision";

    public const string WinPeFolderName = "WinPE";
    public const string UnattendFolderName = "Unattend";
    public const string AppFolderName = "App";

    public const string WinPeRelativeFolder = @"WinProvision\WinPE";
    public const string UnattendRelativeFolder = @"WinProvision\Unattend";
    public const string AppRelativeFolder = @"WinProvision\App";

    /// <summary>Instalador do WinProvision dentro de <c>WinProvision\App\</c>.</summary>
    public const string InstallerPrefix = "WinProvision.Store-";
    public const string InstallerExtension = ".msi";
    public const string InstallerSearchPattern = InstallerPrefix + "*" + InstallerExtension;

    public static bool IsInstallerFileName(string path) =>
        Path.GetFileName(path) is var name
        && name.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(InstallerExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Primeira linha do trecho que arquivos de resposta antigos usavam para aplicar a pasta App; o WinPE o remove.</summary>
    public const string AnswerFileScriptMarker = "# WinProvision zero-touch";

    public const string WinPeConfigFileName = "winpe-config.json";
    public const string WinPeManifestFileName = "winpe-manifest.json";
    public const string WinPeUiProfileFileName = "pe-ui-profile.json";
    public const string WinPeWindowsReleasesFileName = "windows-releases.json";
    public const string AnswerFileName = "autounattend.xml";
    public const string OnlineCollectionFileName = "collection.ubundle";
    public const string OfflineCollectionFileName = "collection.zip";
    public const string OfficeXmlFileName = "office.xml";

    /// <summary>Segundo <c>configuration.xml</c>: Visio e Project têm canal próprio, e cada XML tem um só.</summary>
    public const string SecondOfficeXmlFileName = "office-2.xml";

    /// <summary>Os XMLs do Office na pasta App, na ordem em que são instalados.</summary>
    public static IReadOnlyList<string> OfficeXmlFileNames { get; } = [OfficeXmlFileName, SecondOfficeXmlFileName];
    public const string ProfileFileName = "profile.json";
    public const string AppResultFileName = "result.json";

    public const string WinPeConfigRelativePath = @"WinProvision\WinPE\winpe-config.json";
    public const string WinPeManifestRelativePath = @"WinProvision\WinPE\winpe-manifest.json";
    public const string WinPeUiProfileRelativePath = @"WinProvision\WinPE\pe-ui-profile.json";
    public const string WinPeWindowsReleasesRelativePath = @"WinProvision\WinPE\windows-releases.json";
    public const string AnswerFileRelativePath = @"WinProvision\Unattend\autounattend.xml";
    public const string AppOnlineCollectionRelativePath = @"WinProvision\App\collection.ubundle";
    public const string AppOfflineCollectionRelativePath = @"WinProvision\App\collection.zip";
    public const string AppOfficeXmlRelativePath = @"WinProvision\App\office.xml";

    public const string InstalledPantherDirectoryRelativePath = @"Windows\Panther";
    public const string InstalledPantherAnswerFileRelativePath = @"Windows\Panther\unattend.xml";
    public const string InstalledAppRelativeFolder = @"WinProvision\App";
    /// <summary>Script do primeiro logon que a mídia WinPE grava em <c>Windows\Setup\Scripts</c>.</summary>
    public const string FirstRunScriptName = "WinProvisionFirstRun.ps1";

    /// <summary>
    /// Linha que o <c>collection apply</c> escreve quando a tela recebeu o aviso de conta comum: sem ela, o script do
    /// primeiro logon mostra a caixa de mensagem.
    /// </summary>
    public const string SetupScreenShownMarker = "setup-screen-shown";

    /// <summary>
    /// Mutex que o script do primeiro logon mantém enquanto roda: a tela espera por ele antes de reiniciar ou sair da conta.
    /// </summary>
    public const string FirstRunRunningName = @"Global\WinProvision.FirstRun";

    /// <summary>
    /// Arquivo ao lado do script do primeiro logon que existe até a limpeza, o último comando do arquivo de resposta.
    /// </summary>
    public const string FirstRunPendingName = "WinProvisionFirstRun.pending";

    /// <summary>Tarefa que apaga as cópias do arquivo de resposta quando o primeiro logon não chega ao fim.</summary>
    public const string AnswerCleanupTaskName = "WinProvision Answer File Cleanup";

    /// <summary>Pasta da retomada do <c>collection apply</c> em <c>Windows\Setup\Scripts</c>.</summary>
    public const string CollectionResumeFolderName = "WinProvisionCollectionResume";

    /// <summary>
    /// Tarefa que aplica a pasta App depois do primeiro logon. O registro da retomada do <c>collection apply</c> a remove:
    /// daí em diante, um reinício é assunto da retomada, mesmo que ela termine antes do logon seguinte.
    /// </summary>
    public const string FirstRunApplyTaskName = "WinProvision First Run Apply";

    /// <summary>Gravado na pasta da retomada quando a tarefa para o logon de um administrador foi mesmo registrada.</summary>
    public const string ResumeArmedFileName = "armed";

    public const string InstalledAppResultPath = @"C:\ProgramData\WinProvision\App\result.json";
}
