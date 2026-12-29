using System.Globalization;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Uma frase do resumo; <see cref="Template"/> e <see cref="Arguments"/> permitem traduzir.</summary>
public sealed record UnattendSummaryLine(string Template, params string[] Arguments)
{
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, Template, Arguments);
}

/// <summary>O que o arquivo de resposta vai fazer, em quatro frases: Windows, disco, conta e aplicativos.</summary>
public static class UnattendPlanSummary
{
    public static IReadOnlyList<UnattendSummaryLine> Describe(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return [Windows(plan.General), Disk(plan.DiskAndPe), Accounts(plan.AccountsAndNetwork), Apps(plan.AppsAndScripts)];
    }

    private static UnattendSummaryLine Windows(UnattendGeneralSection general)
    {
        var edition = UnattendCatalogs.Editions.FirstOrDefault(e => e.Id == general.Edition);
        var name = edition is { GenericKey.Length: > 0 } ? $"Windows 11 {edition.Name}" : edition?.Name ?? "Ask during Setup";
        var architecture = general.Architecture == UnattendArchitecture.Amd64 ? "x64" : general.Architecture.ToString().ToLowerInvariant();
        var language = general.DisplayLanguage.Length == 0 ? "Ask during Setup" : general.DisplayLanguage.ToUpperInvariant();
        return new("{0} • {1} • {2}", name, architecture, language);
    }

    /// <summary>A frase que diz o que será apagado.</summary>
    private static UnattendSummaryLine Disk(UnattendDiskSection disk) =>
        new("Windows Setup asks where to install.");

    private static UnattendSummaryLine Accounts(UnattendAccountsSection accounts)
    {
        var wifi = accounts.Wifi.Mode is UnattendWifiMode.Configure or UnattendWifiMode.ProfileXml;
        if (accounts.Mode != UnattendAccountMode.LocalAccounts)
            return new(wifi ? "Account chosen during Setup • Wi-Fi configured" : "Account chosen during Setup");

        var count = accounts.Accounts.Count.ToString(CultureInfo.InvariantCulture);
        return new(wifi ? "{0} local account(s) • Wi-Fi configured" : "{0} local account(s)", count);
    }

    private static UnattendSummaryLine Apps(UnattendAppsSection apps) => new(
        "{0} app(s) removed • {1} script(s)",
        apps.RemovedApps.Count.ToString(CultureInfo.InvariantCulture),
        apps.Scripts.Count.ToString(CultureInfo.InvariantCulture));
}
