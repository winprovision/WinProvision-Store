namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Minutos até desligar a tela ou suspender; 0 é nunca e ausente não altera.</summary>
public sealed class PowerTimeoutsSection
{
    public const int MaxMinutes = 1440;

    public int? DisplayOnAc { get; set; }
    public int? DisplayOnBattery { get; set; }
    public int? SleepOnAc { get; set; }
    public int? SleepOnBattery { get; set; }
}

/// <summary>Sincronização automática. Só liga: desligado ou ausente não altera o Windows.</summary>
public sealed class ClockSection
{
    public bool? AutomaticTime { get; set; }
    public bool? AutomaticTimeZone { get; set; }
}

/// <summary>Dados do fabricante mostrados em "Sobre" no Windows.</summary>
public sealed class OemSection
{
    public const int MaxLength = 128;

    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? SupportUrl { get; set; }
    public string? SupportPhone { get; set; }
}

/// <summary>Apaga arquivos temporários antigos. Arquivos em uso e atalhos para outras pastas ficam.</summary>
public sealed class TempCleanupSection
{
    public const int DefaultAgeDays = 7;
    public const int MaxAgeDays = 365;

    public bool? UserTemp { get; set; }
    public bool? WindowsTemp { get; set; }
    public int? MinimumAgeDays { get; set; }
}
