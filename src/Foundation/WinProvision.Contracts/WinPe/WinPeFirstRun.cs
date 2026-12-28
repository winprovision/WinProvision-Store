namespace WinProvision.Contracts.WinPe;

/// <summary>
/// Nomes combinados entre quem prepara a mídia e o agente do WinPE para instalar o WinProvision no Windows novo.
/// Tudo fica na pasta <c>WinProvision</c> da mídia, que o agente copia para <c>C:\WinProvision</c>.
/// </summary>
public static class WinPeFirstRun
{
    public const string FolderName = "FirstRun";

    /// <summary>Roda como SYSTEM pelo <c>SetupComplete.cmd</c>. O Windows ignora esse gatilho com chave OEM, exceto no Enterprise.</summary>
    public const string SetupCompleteScript = "setup-complete.ps1";

    /// <summary>Roda no primeiro logon pelo <c>FirstLogonCommands</c>, também com chave OEM, e completa o que faltar.</summary>
    public const string FirstLogonScript = "first-logon.ps1";

    /// <summary>Opção do <see cref="FirstLogonScript"/> para quando o arquivo de resposta já aplica um perfil.</summary>
    public const string SkipProfileSwitch = "-SkipProfile";

    /// <summary>Linha que identifica, no arquivo de resposta, o trecho gerado pelo app que aplica o perfil.</summary>
    public const string AnswerFileMarker = "# WinProvision zero-touch";

    public const string OfflinePackageFileName = "offline.zip";
}

/// <summary>Arquivo levado para a pasta <c>WinProvision</c> da mídia; <paramref name="RelativePath"/> é relativo a ela.</summary>
public sealed record WinPeBootstrapFile(string SourcePath, string RelativePath);
