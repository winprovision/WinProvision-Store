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

    /// <summary>Primeira linha do trecho que um arquivo de resposta gerado pelo app usa para aplicar a pasta App no primeiro logon.</summary>
    public const string AnswerFileScriptMarker = "# WinProvision zero-touch";

    public const string WinPeConfigFileName = "winpe-config.json";
    public const string WinPeManifestFileName = "winpe-manifest.json";
    public const string WinPeUiProfileFileName = "pe-ui-profile.json";
    public const string AnswerFileName = "autounattend.xml";
    public const string OnlineCollectionFileName = "collection.ubundle";
    public const string OfflineCollectionFileName = "collection.zip";
    public const string OfficeXmlFileName = "office.xml";
    public const string ProfileFileName = "profile.json";
    public const string AppResultFileName = "result.json";

    public const string WinPeConfigRelativePath = @"WinProvision\WinPE\winpe-config.json";
    public const string WinPeManifestRelativePath = @"WinProvision\WinPE\winpe-manifest.json";
    public const string WinPeUiProfileRelativePath = @"WinProvision\WinPE\pe-ui-profile.json";
    public const string AnswerFileRelativePath = @"WinProvision\Unattend\autounattend.xml";
    public const string AppOnlineCollectionRelativePath = @"WinProvision\App\collection.ubundle";
    public const string AppOfflineCollectionRelativePath = @"WinProvision\App\collection.zip";
    public const string AppOfficeXmlRelativePath = @"WinProvision\App\office.xml";

    public const string InstalledPantherDirectoryRelativePath = @"Windows\Panther";
    public const string InstalledPantherAnswerFileRelativePath = @"Windows\Panther\unattend.xml";
    public const string InstalledAppRelativeFolder = @"WinProvision\App";
    public const string InstalledAppResultPath = @"C:\ProgramData\WinProvision\App\result.json";
}
