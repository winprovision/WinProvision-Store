namespace WinProvision.Setup.Ui;

/// <summary>Valores pedidos na linha de comando do Setup; <c>null</c> significa que o argumento não foi informado.</summary>
internal sealed class CommandLineOverrides
{
    public string? InstallFolder { get; private set; }
    public bool? AddToPath { get; private set; }
    public bool? DesktopShortcut { get; private set; }

    public void Apply(string key, string value)
    {
        if (key.Equals("InstallFolder", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                InstallFolder = value.Trim().Trim('"');
            }
        }
        else if (key.Equals("AddToPath", StringComparison.OrdinalIgnoreCase))
        {
            AddToPath = SetupLogic.ParseFlag(value) ?? AddToPath;
        }
        else if (key.Equals("CreateDesktopShortcut", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("DesktopShortcut", StringComparison.OrdinalIgnoreCase))
        {
            DesktopShortcut = SetupLogic.ParseFlag(value) ?? DesktopShortcut;
        }
    }

    /// <summary>Argumento no formato <c>/Chave=valor</c> que o Burn não reconheceu.</summary>
    public void ApplyArgument(string argument)
    {
        var separator = argument.IndexOf('=');
        if (separator > 0)
        {
            Apply(argument[..separator].Trim().TrimStart('/', '-'), argument[(separator + 1)..].Trim().Trim('"'));
        }
    }
}

internal static class SetupLogic
{
    private const int ErrorInstallUserExit = 1602;

    /// <summary>Fechar a janela sem ter pedido nada é cancelamento, não sucesso.</summary>
    public static int ResolveExitCode(int exitCode, bool operationStarted) =>
        exitCode == 0 && !operationStarted ? ErrorInstallUserExit : exitCode;

    public static bool? ParseFlag(string value)
    {
        var normalized = value.Trim();
        if (normalized == "1" || normalized.Equals("true", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (normalized == "0" || normalized.Equals("false", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return null;
    }

    /// <summary>Linha de comando primeiro; numa instalação existente, o que já está lá; senão, o padrão do modo.</summary>
    public static bool ResolveDesktopShortcut(
        bool? requested, bool isExistingInstall, bool? detectedFeature, bool shortcutExists, bool newInstallDefault) =>
        requested ?? (isExistingInstall ? detectedFeature ?? shortcutExists : newInstallDefault);

    /// <summary>A feature principal entra sempre; o atalho, só se pedido.</summary>
    public static bool IncludesFeature(bool isDesktopShortcut, bool wantsDesktopShortcut) =>
        !isDesktopShortcut || wantsDesktopShortcut;

    public static string[] UninstallArguments(string productCode, bool silent) =>
        ["/x", productCode, silent ? "/qn" : "/passive", "/norestart"];

    /// <summary>Combina cache (20%) e execução (80%), parando em 99 até o Burn confirmar o fim.</summary>
    public static int CombineProgress(int cachePercent, int executePercent) =>
        Math.Clamp((int)Math.Round((cachePercent * 0.2) + (executePercent * 0.8)), 0, 99);
}
