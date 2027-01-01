using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>
/// Aba Geral. Chave desligada e índice 0 significam "não alterar": o perfil só guarda o que foi pedido.
/// </summary>
public sealed partial class ProvisioningViewModel
{
    private int _dnsIndex;
    private string _dnsPrimary = "";
    private string _dnsSecondary = "";

    private ExplorerSection? Explorer => SelectedProfile.Profile.System.Explorer;

    private SystemSection SystemSettings => SelectedProfile.Profile.System;

    public bool ShowFileExtensions
    {
        get => Explorer?.ShowFileExtensions == true;
        set { if (value != ShowFileExtensions) EditExplorer(e => e.ShowFileExtensions = value ? true : null); }
    }

    public bool ShowHiddenFiles
    {
        get => Explorer?.ShowHiddenFiles == true;
        set
        {
            if (value == ShowHiddenFiles)
                return;
            EditExplorer(e =>
            {
                e.ShowHiddenFiles = value ? true : null;
                // A chave dos arquivos de sistema some junto: não pode ficar valendo escondida.
                if (!value)
                    e.ShowProtectedFiles = null;
            });
        }
    }

    public bool OpenExplorerToThisPc
    {
        get => Explorer?.OpenExplorerToThisPc == true;
        set { if (value != OpenExplorerToThisPc) EditExplorer(e => e.OpenExplorerToThisPc = value ? true : null); }
    }

    /// <summary>0 não alterar; depois a ordem de <see cref="PowerPlan"/>.</summary>
    public int PowerPlanIndex
    {
        get => SystemSettings.PowerPlan is { } plan ? (int)plan + 1 : 0;
        set
        {
            if (value >= 0 && value != PowerPlanIndex)
                EditSystem(s => s.PowerPlan = value == 0 ? null : (PowerPlan)(value - 1));
        }
    }

    public bool EnableLongPaths
    {
        get => SystemSettings.LongPaths == true;
        set { if (value != EnableLongPaths) EditSystem(s => s.LongPaths = value ? true : null); }
    }

    public bool AllowPowerShellScripts
    {
        get => SystemSettings.PowerShellExecutionPolicy is not null;
        set { if (value != AllowPowerShellScripts) EditSystem(s => s.PowerShellExecutionPolicy = value ? PowerShellPolicy.RemoteSigned : null); }
    }

    /// <summary>0 não alterar; depois a ordem de <see cref="DnsPreset"/>.</summary>
    public int DnsIndex
    {
        get => _dnsIndex;
        set
        {
            if (value < 0 || value == _dnsIndex)
                return;
            _dnsIndex = value;
            SaveDns();
        }
    }

    public bool IsCustomDns => _dnsIndex == (int)DnsPreset.Custom + 1;

    public string DnsPrimary
    {
        get => _dnsPrimary;
        set
        {
            if (value is null || value == _dnsPrimary)
                return;
            _dnsPrimary = value;
            SaveDns();
        }
    }

    public string DnsSecondary
    {
        get => _dnsSecondary;
        set
        {
            if (value is null || value == _dnsSecondary)
                return;
            _dnsSecondary = value;
            SaveDns();
        }
    }

    /// <summary>Enquanto os endereços não são válidos, o perfil fica sem DNS.</summary>
    public string DnsWarning => IsCustomDns && !CustomDnsIsValid
        ? Localizer.T("Enter a valid IP address. The DNS is only saved when the addresses are valid.")
        : "";

    private bool CustomDnsIsValid => ProvisioningProfileValidator.IsDnsAddress(_dnsPrimary.Trim())
        && (string.IsNullOrWhiteSpace(_dnsSecondary) || ProvisioningProfileValidator.IsDnsAddress(_dnsSecondary.Trim()));

    partial void ShowGeneral()
    {
        _dnsIndex = SystemSettings.Dns?.Preset is { } preset ? (int)preset + 1 : 0;
        _dnsPrimary = SystemSettings.Dns?.Primary ?? "";
        _dnsSecondary = SystemSettings.Dns?.Secondary ?? "";
        RaiseGeneral();
        ShowAdvanced();
        ShowDevice();
    }

    private void SaveDns()
    {
        EditSystem(system =>
        {
            var usable = _dnsIndex > 0 && (!IsCustomDns || CustomDnsIsValid);
            system.Dns = usable
                ? new DnsSection
                {
                    Preset = (DnsPreset)(_dnsIndex - 1),
                    Primary = IsCustomDns ? _dnsPrimary.Trim() : null,
                    Secondary = IsCustomDns && !string.IsNullOrWhiteSpace(_dnsSecondary) ? _dnsSecondary.Trim() : null,
                }
                : null;
        });
    }

    private void EditExplorer(Action<ExplorerSection> change)
    {
        var system = SelectedProfile.Profile.System;
        var section = system.Explorer ??= new ExplorerSection();
        change(section);
        if (section is { ShowFileExtensions: null, ShowHiddenFiles: null, ShowProtectedFiles: null, OpenExplorerToThisPc: null })
            system.Explorer = null;
        Edited();
        RaiseGeneral();
    }

    private void EditSystem(Action<SystemSection> change)
    {
        change(SelectedProfile.Profile.System);
        Edited();
        RaiseGeneral();
    }

    private void RaiseGeneral()
    {
        foreach (var name in (ReadOnlySpan<string>)
            [
                nameof(ShowFileExtensions), nameof(ShowHiddenFiles), nameof(ShowProtectedFiles), nameof(OpenExplorerToThisPc), nameof(PowerPlanIndex),
                nameof(EnableLongPaths), nameof(AllowPowerShellScripts), nameof(DnsIndex), nameof(IsCustomDns),
                nameof(DnsPrimary), nameof(DnsSecondary), nameof(DnsWarning),
            ])
            OnPropertyChanged(name);
    }
}
