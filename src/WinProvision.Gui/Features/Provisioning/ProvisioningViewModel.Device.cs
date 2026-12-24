using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Seção "Computador": nome, tela e suspensão, data e hora, OEM e limpeza de temporários.</summary>
public sealed partial class ProvisioningViewModel
{
    // Índice 0 é "não alterar".
    private static readonly int?[] TimeoutValues = [null, 1, 5, 10, 15, 30, 60, 120, 0];

    private string _computerName = "";

    public IReadOnlyList<string> TimeoutOptions =>
        [.. TimeoutValues.Select(value => value switch
        {
            null => Localizer.T("Keep current"),
            0 => Localizer.T("Never"),
            _ => string.Format(Localizer.T("{0} minutes"), value),
        })];

    public int DisplayOnAcIndex
    {
        get => IndexOf(SystemSettings.PowerTimeouts?.DisplayOnAc);
        set => SetTimeout(DisplayOnAcIndex, value, (s, v) => s.DisplayOnAc = v);
    }

    public int DisplayOnBatteryIndex
    {
        get => IndexOf(SystemSettings.PowerTimeouts?.DisplayOnBattery);
        set => SetTimeout(DisplayOnBatteryIndex, value, (s, v) => s.DisplayOnBattery = v);
    }

    public int SleepOnAcIndex
    {
        get => IndexOf(SystemSettings.PowerTimeouts?.SleepOnAc);
        set => SetTimeout(SleepOnAcIndex, value, (s, v) => s.SleepOnAc = v);
    }

    public int SleepOnBatteryIndex
    {
        get => IndexOf(SystemSettings.PowerTimeouts?.SleepOnBattery);
        set => SetTimeout(SleepOnBatteryIndex, value, (s, v) => s.SleepOnBattery = v);
    }

    /// <summary>O mesmo nome vale para o perfil e para o autounattend.xml.</summary>
    public string ComputerName
    {
        get => _computerName;
        set
        {
            if (value is null || value == _computerName)
                return;
            _computerName = value;
            Unattend.ComputerName = value;
            var name = value.Trim();
            EditSystem(s => s.ComputerName = MachineSettingsApplier.IsComputerName(name) ? name : null);
        }
    }

    public bool AutomaticTime
    {
        get => SystemSettings.Clock?.AutomaticTime == true;
        set { if (value != AutomaticTime) EditClock(c => c.AutomaticTime = value ? true : null); }
    }

    public bool AutomaticTimeZone
    {
        get => SystemSettings.Clock?.AutomaticTimeZone == true;
        set { if (value != AutomaticTimeZone) EditClock(c => c.AutomaticTimeZone = value ? true : null); }
    }

    public string OemManufacturer
    {
        get => SystemSettings.Oem?.Manufacturer ?? "";
        set => SetOem(OemManufacturer, value, (o, v) => o.Manufacturer = v);
    }

    public string OemModel
    {
        get => SystemSettings.Oem?.Model ?? "";
        set => SetOem(OemModel, value, (o, v) => o.Model = v);
    }

    public string OemSupportUrl
    {
        get => SystemSettings.Oem?.SupportUrl ?? "";
        set => SetOem(OemSupportUrl, value, (o, v) => o.SupportUrl = v);
    }

    public string OemSupportPhone
    {
        get => SystemSettings.Oem?.SupportPhone ?? "";
        set => SetOem(OemSupportPhone, value, (o, v) => o.SupportPhone = v);
    }

    public bool CleanUserTemp
    {
        get => SystemSettings.TempCleanup?.UserTemp == true;
        set { if (value != CleanUserTemp) EditCleanup(c => c.UserTemp = value ? true : null); }
    }

    public bool CleanWindowsTemp
    {
        get => SystemSettings.TempCleanup?.WindowsTemp == true;
        set { if (value != CleanWindowsTemp) EditCleanup(c => c.WindowsTemp = value ? true : null); }
    }

    /// <summary>O nome é de cada perfil: ao trocar, o do anterior não pode seguir para o autounattend.xml.</summary>
    private void ResetComputerName() => Unattend.ComputerName = SystemSettings.ComputerName ?? "";

    private void ShowDevice()
    {
        if (SystemSettings.ComputerName is { } name)
            Unattend.ComputerName = name;
        _computerName = SystemSettings.ComputerName ?? Unattend.ComputerName;
        RaiseDevice();
    }

    private static int IndexOf(int? minutes) => Array.IndexOf(TimeoutValues, minutes);

    private void SetTimeout(int current, int index, Action<PowerTimeoutsSection, int?> change)
    {
        if (index < 0 || index >= TimeoutValues.Length || index == current)
            return;
        EditSystem(system =>
        {
            var section = system.PowerTimeouts ?? new PowerTimeoutsSection();
            change(section, TimeoutValues[index]);
            system.PowerTimeouts = section is { DisplayOnAc: null, DisplayOnBattery: null, SleepOnAc: null, SleepOnBattery: null }
                ? null
                : section;
        });
        RaiseDevice();
    }

    private void EditClock(Action<ClockSection> change)
    {
        EditSystem(system =>
        {
            var section = system.Clock ?? new ClockSection();
            change(section);
            system.Clock = section is { AutomaticTime: null, AutomaticTimeZone: null } ? null : section;
        });
        RaiseDevice();
    }

    private void SetOem(string current, string? value, Action<OemSection, string?> change)
    {
        if (value is null || value == current)
            return;
        EditSystem(system =>
        {
            var section = system.Oem ?? new OemSection();
            change(section, value.Length == 0 ? null : value);
            system.Oem = section is { Manufacturer: null, Model: null, SupportUrl: null, SupportPhone: null } ? null : section;
        });
        RaiseDevice();
    }

    private void EditCleanup(Action<TempCleanupSection> change)
    {
        EditSystem(system =>
        {
            var section = system.TempCleanup ?? new TempCleanupSection();
            change(section);
            system.TempCleanup = section is { UserTemp: null, WindowsTemp: null } ? null : section;
        });
        RaiseDevice();
    }

    private void RaiseDevice()
    {
        foreach (var name in (ReadOnlySpan<string>)
            [
                nameof(DisplayOnAcIndex), nameof(DisplayOnBatteryIndex), nameof(SleepOnAcIndex), nameof(SleepOnBatteryIndex),
                nameof(ComputerName), nameof(AutomaticTime), nameof(AutomaticTimeZone), nameof(OemManufacturer), nameof(OemModel),
                nameof(OemSupportUrl), nameof(OemSupportPhone), nameof(CleanUserTemp), nameof(CleanWindowsTemp),
            ])
            OnPropertyChanged(name);
    }
}
