using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>
/// BLOCO-311: os poucos controles da Etapa Instalação. Cada um é uma visão simples do mesmo <see cref="UnattendPlan"/>
/// que as opções avançadas editam; nada é guardado à parte.
/// </summary>
public sealed partial class UnattendViewModel
{
    public bool PreventDeviceEncryption
    {
        get => _plan.System.PreventDeviceEncryption;
        set => Windows(s => s with { PreventDeviceEncryption = value });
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
}
