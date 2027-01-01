using System.Globalization;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Uma frase do resumo; <see cref="Template"/> e <see cref="Arguments"/> permitem traduzir.</summary>
public sealed record UnattendSummaryLine(string Template, params string[] Arguments)
{
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, Template, Arguments);
}

/// <summary>O que o arquivo de resposta vai fazer, em quatro frases: Windows, disco, conta e scripts.</summary>
public static class UnattendPlanSummary
{
    public static IReadOnlyList<UnattendSummaryLine> Describe(UnattendPlan plan) => Describe(plan, isWindows10: false);

    public static IReadOnlyList<UnattendSummaryLine> Describe(UnattendPlan plan, bool isWindows10)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return [Windows(plan.General, isWindows10), Disk(), Accounts(plan.AccountsAndNetwork), Scripts(plan.AppsAndScripts)];
    }

    private static UnattendSummaryLine Windows(UnattendGeneralSection general, bool isWindows10)
    {
        var osPrefix = isWindows10 ? "Windows 10" : "Windows 11";
        var edition = UnattendCatalogs.Editions.FirstOrDefault(e => e.Id == general.Edition);
        var name = edition is { GenericKey.Length: > 0 } ? $"{osPrefix} {edition.Name}" : edition?.Name ?? "Ask during Setup";
        var architecture = general.Architecture == UnattendArchitecture.Amd64 ? "x64" : general.Architecture.ToString().ToLowerInvariant();
        var language = general.DisplayLanguage.Length == 0 ? "Ask during Setup" : general.DisplayLanguage.ToUpperInvariant();
        return new("{0} • {1} • {2}", name, architecture, language);
    }

    /// <summary>A frase que diz o que será apagado.</summary>
    private static UnattendSummaryLine Disk() =>
        new("Windows Setup asks where to install.");

    private static UnattendSummaryLine Accounts(UnattendAccountsSection accounts)
    {
        var wifi = accounts.Wifi.Mode is UnattendWifiMode.Configure or UnattendWifiMode.ProfileXml;
        if (accounts.Mode != UnattendAccountMode.LocalAccounts)
            return new(wifi ? "Account chosen during Setup • Wi-Fi configured" : "Account chosen during Setup");

        var count = accounts.Accounts.Count.ToString(CultureInfo.InvariantCulture);
        return new(wifi ? "{0} local account(s) • Wi-Fi configured" : "{0} local account(s)", count);
    }

    private static UnattendSummaryLine Scripts(UnattendScriptsSection section) =>
        new("{0} custom script(s)", section.Scripts.Count.ToString(CultureInfo.InvariantCulture));
}
