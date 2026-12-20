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

    private ExplorerSection? Explorer => SelectedProfile.Profile.Explorer;

    private SystemSection? SystemSettings => SelectedProfile.Profile.System;

    public bool ShowFileExtensions
    {
        get => Explorer?.ShowFileExtensions == true;
        set { if (value != ShowFileExtensions) EditExplorer(e => e.ShowFileExtensions = value ? true : null); }
    }

    public bool ShowHiddenFiles
    {
        get => Explorer?.ShowHiddenFiles == true;
        set { if (value != ShowHiddenFiles) EditExplorer(e => e.ShowHiddenFiles = value ? true : null); }
    }

    public bool OpenExplorerToThisPc
    {
        get => Explorer?.OpenExplorerToThisPc == true;
        set { if (value != OpenExplorerToThisPc) EditExplorer(e => e.OpenExplorerToThisPc = value ? true : null); }
    }

    /// <summary>0 não alterar; depois a ordem de <see cref="PowerPlan"/>.</summary>
    public int PowerPlanIndex
    {
        get => Explorer?.PowerPlan is { } plan ? (int)plan + 1 : 0;
        set
        {
            if (value >= 0 && value != PowerPlanIndex)
                EditExplorer(e => e.PowerPlan = value == 0 ? null : (PowerPlan)(value - 1));
        }
    }

    public bool EnableLongPaths
    {
        get => SystemSettings?.EnableLongPaths == true;
        set { if (value != EnableLongPaths) EditSystem(s => s.EnableLongPaths = value ? true : null); }
    }

    public bool AllowPowerShellScripts
    {
        get => SystemSettings?.PowerShellExecutionPolicy is not null;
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
        _dnsIndex = SystemSettings?.DnsPreset is { } preset ? (int)preset + 1 : 0;
        _dnsPrimary = SystemSettings?.DnsPrimary ?? "";
        _dnsSecondary = SystemSettings?.DnsSecondary ?? "";
        RaiseGeneral();
        ShowAdvanced();
    }

    private void SaveDns()
    {
        EditSystem(system =>
        {
            var usable = _dnsIndex > 0 && (!IsCustomDns || CustomDnsIsValid);
            system.DnsPreset = usable ? (DnsPreset)(_dnsIndex - 1) : null;
            system.DnsPrimary = usable && IsCustomDns ? _dnsPrimary.Trim() : null;
            system.DnsSecondary = usable && IsCustomDns && !string.IsNullOrWhiteSpace(_dnsSecondary) ? _dnsSecondary.Trim() : null;
        });
    }

    private void EditExplorer(Action<ExplorerSection> change)
    {
        var section = SelectedProfile.Profile.Explorer ??= new ExplorerSection();
        change(section);
        if (section is { ShowFileExtensions: null, ShowHiddenFiles: null, OpenExplorerToThisPc: null, PowerPlan: null })
            SelectedProfile.Profile.Explorer = null;
        Edited();
        RaiseGeneral();
    }

    private void EditSystem(Action<SystemSection> change)
    {
        var section = SelectedProfile.Profile.System ??= new SystemSection();
        change(section);
        if (section is { DnsPreset: null, EnableLongPaths: null, PowerShellExecutionPolicy: null })
            SelectedProfile.Profile.System = null;
        Edited();
        RaiseGeneral();
    }

    private void RaiseGeneral()
    {
        foreach (var name in (ReadOnlySpan<string>)
            [
                nameof(ShowFileExtensions), nameof(ShowHiddenFiles), nameof(OpenExplorerToThisPc), nameof(PowerPlanIndex),
                nameof(EnableLongPaths), nameof(AllowPowerShellScripts), nameof(DnsIndex), nameof(IsCustomDns),
                nameof(DnsPrimary), nameof(DnsSecondary), nameof(DnsWarning),
            ])
            OnPropertyChanged(name);
    }
}
