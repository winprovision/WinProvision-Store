using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Cli.Output;

/// <summary>
/// Textos em pt-BR da saída humana para o que os módulos devolvem em inglês. A saída <c>--json</c> não passa por aqui.
/// </summary>
internal static class CliTranslations
{
    /// <summary>Texto da mesma chave usada pela interface, em <c>Languages/pt-BR</c>.</summary>
    public static string Text(string key) => Localizer.T(key);

    public static string Text(UnattendSummaryLine line) =>
        Localizer.Current.Translate(line.Template, [.. line.Arguments.Select(Text)]);

    public static string Text(UnattendIssue issue) =>
        Localizer.Current.Translate(issue.Template, [.. issue.Arguments]);

    /// <summary>Estados de saúde e privilégio que <c>doctor</c> e <c>bootstrap</c> recebem como nomes internos.</summary>
    public static string Detail(string kind, string detail) => kind is "check" or "engine"
        ? detail switch
        {
            "StandardUser" => "usuário padrão",
            "Administrator" => "administrador",
            "Available" => "disponível",
            "Healthy" => "em funcionamento",
            "Missing" => "ausente",
            "MissingInUser" => "não instalado para este usuário",
            "BrokenSources" => "fontes com defeito",
            "RunningAsSystem" => "executando como SYSTEM",
            "PowerShellGetMissing" => "PowerShellGet ausente",
            "NuGetProviderMissing" => "provedor NuGet ausente",
            _ => detail,
        }
        : detail;
}
