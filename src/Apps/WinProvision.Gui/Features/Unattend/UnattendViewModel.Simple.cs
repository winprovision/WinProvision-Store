using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>
/// BLOCO-311: os poucos controles da Etapa Instalação. Cada um é uma visão simples do mesmo <see cref="UnattendPlan"/>
/// que as opções avançadas editam; nada é guardado à parte.
/// </summary>
public sealed partial class UnattendViewModel
{
    public string DriversSummary
    {
        get
        {
            var count = _plan.DiskAndPe.DriverPaths.Count;
            return count == 0
                ? Localizer.T("No extra drivers")
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localizer.T("{0} driver folder(s)"), count);
        }
    }

    /// <summary>Impede a criptografia automática de dispositivo (BitLocker) no Windows 11 24H2+.</summary>
    public bool PreventDeviceEncryption
    {
        get => _plan.System.Tweaks.Contains("PreventDeviceEncryption");
        set
        {
            if (value == PreventDeviceEncryption)
                return;

            Windows(s => s with { Tweaks = With(s.Tweaks, "PreventDeviceEncryption", value) }, nameof(Tweaks));
            RebuildTweaks();
            OnPropertyChanged();
        }
    }

    /// <summary>Pular as telas de configuração expressa do OOBE (o Setup não pergunta nada).</summary>
    public bool SkipOobeScreens
    {
        get => _plan.System.ExpressSettings != UnattendExpressSettings.Interactive;
        set
        {
            if (value == SkipOobeScreens)
                return;

            Set(p => p with
            {
                System = p.System with { ExpressSettings = value ? UnattendExpressSettings.DisableAll : UnattendExpressSettings.Interactive },
            });
            OnPropertyChanged(nameof(Express));
        }
    }

    /// <summary>Nome da primeira conta local; digitar um nome liga o modo de contas locais.</summary>
    public string LocalAccountName
    {
        get => _plan.AccountsAndNetwork.Accounts.Count > 0 ? _plan.AccountsAndNetwork.Accounts[0].Name : "";
        set
        {
            var name = value?.Trim() ?? "";
            if (name == LocalAccountName)
                return;

            Account(a =>
            {
                var accounts = a.Accounts.ToList();
                if (accounts.Count == 0)
                    accounts.Add(new UnattendAccount { Name = name, DisplayName = name });
                else
                    accounts[0] = accounts[0] with { Name = name, DisplayName = accounts[0].DisplayName.Length == 0 || accounts[0].DisplayName == accounts[0].Name ? name : accounts[0].DisplayName };
                return a with { Mode = UnattendAccountMode.LocalAccounts, Accounts = accounts };
            });
            OnPropertyChanged(nameof(AccountMode));
            OnPropertyChanged(nameof(HasLocalAccounts));
            RebuildAccounts();
        }
    }

    /// <summary>Entra sozinho na primeira conta administradora no primeiro boot.</summary>
    public bool AutoLogonFirstAccount
    {
        get => _plan.AccountsAndNetwork.AutoLogon != UnattendAutoLogonMode.None;
        set
        {
            if (value == AutoLogonFirstAccount)
                return;

            Account(a => a with { AutoLogon = value ? UnattendAutoLogonMode.FirstAdministrator : UnattendAutoLogonMode.None });
            OnPropertyChanged(nameof(AutoLogon));
            OnPropertyChanged(nameof(IsBuiltinAdministrator));
            RebuildAccounts();
        }
    }

    /// <summary>Remove os aplicativos que o catálogo marca como recomendados.</summary>
    public bool RemoveRecommendedApps
    {
        get
        {
            var recommended = RecommendedAppIds;
            return recommended.Count > 0 && recommended.All(_plan.AppsAndScripts.RemovedApps.Contains);
        }
        set
        {
            if (value == RemoveRecommendedApps)
                return;

            var recommended = RecommendedAppIds;
            SelectApps(value
                ? [.. _plan.AppsAndScripts.RemovedApps.Union(recommended)]
                : [.. _plan.AppsAndScripts.RemovedApps.Where(id => !recommended.Contains(id))]);
            OnPropertyChanged();
        }
    }

    private static HashSet<string> RecommendedAppIds { get; } =
        [.. UnattendAppCatalog.Bloatware.Where(a => a.Recommended).Select(a => a.Id)];
}
