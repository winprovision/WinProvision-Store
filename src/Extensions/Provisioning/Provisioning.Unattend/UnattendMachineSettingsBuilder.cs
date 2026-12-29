using System.Net;
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Energia, tela e suspensão, DNS, data e hora e dados do fabricante, aplicados no <c>specialize</c>.</summary>
internal static class UnattendMachineSettingsBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        var s = c.Plan.System;
        AddPower(c, s);
        AddDns(c, s.Dns);

        // Só o tipo de início: no specialize ainda pode não haver rede para sincronizar.
        if (s.AutomaticTime)
            c.System.Add("Set-Service -Name 'W32Time' -StartupType 'Automatic';");
        if (s.AutomaticTimeZone)
            c.MachineRegistry(@"SYSTEM\CurrentControlSet\Services\tzautoupdate", "Start", 3);

        AddOem(c, s.Oem);
    }

    private static void AddPower(UnattendBuildContext c, UnattendSystemSection s)
    {
        var scheme = s.PowerPlan switch
        {
            UnattendPowerPlan.Balanced => "381b4222-f694-41f0-9685-ff5bb260df2e",
            UnattendPowerPlan.HighPerformance => "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            UnattendPowerPlan.PowerSaver => "a1841308-3541-4fab-bc81-f71556f20b4a",
            _ => null,
        };
        // Em equipamentos sem o plano (Modern Standby) o powercfg falha e nada muda.
        if (scheme is not null)
            c.System.Add($"powercfg.exe /setactive {scheme};");

        var t = s.PowerTimeouts;
        foreach (var (setting, minutes) in new (string, int?)[]
        {
            ("monitor-timeout-ac", t.DisplayOnAc), ("monitor-timeout-dc", t.DisplayOnBattery),
            ("standby-timeout-ac", t.SleepOnAc), ("standby-timeout-dc", t.SleepOnBattery),
        })
        {
            if (minutes is { } value)
                c.System.Add(Invariant($"powercfg.exe /change {setting} {value};"));
        }
    }

    private static void AddDns(UnattendBuildContext c, UnattendDns dns)
    {
        string[] servers = dns.Preset switch
        {
            UnattendDnsPreset.Cloudflare => ["1.1.1.1", "1.0.0.1", "2606:4700:4700::1111", "2606:4700:4700::1001"],
            UnattendDnsPreset.Google => ["8.8.8.8", "8.8.4.4", "2001:4860:4860::8888", "2001:4860:4860::8844"],
            UnattendDnsPreset.Quad9 => ["9.9.9.9", "149.112.112.112", "2620:fe::fe", "2620:fe::9"],
            UnattendDnsPreset.Custom => [dns.Primary, dns.Secondary],
            _ => [],
        };
        // Os endereços entram num script: só passam os reconhecidos como IP.
        var list = string.Join(",", servers.Where(IsDnsAddress).Select(a => $"'{IPAddress.Parse(a)}'"));
        // Todas as placas físicas, mesmo sem cabo: a rede pode só existir depois. VPNs e redes virtuais ficam.
        if (list.Length > 0)
            c.System.Add($"Get-NetAdapter -Physical | ForEach-Object {{ Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ServerAddresses {list}; }};");
    }

    private static void AddOem(UnattendBuildContext c, UnattendOemInfo oem)
    {
        var values = new (string Name, string Value)[]
        {
            ("Manufacturer", oem.Manufacturer), ("Model", oem.Model),
            ("SupportURL", oem.SupportUrl), ("SupportPhone", oem.SupportPhone),
        }.Where(item => !string.IsNullOrWhiteSpace(item.Value)).ToList();
        if (values.Count == 0)
            return;

        const string key = @"HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation";
        c.System.Add($"New-Item -Path '{key}' -ErrorAction 'SilentlyContinue';\n"
            + string.Join('\n', values.Select(item => $"Set-ItemProperty -LiteralPath '{key}' -Name '{item.Name}' -Value {PsQuote(item.Value)};")));
    }

    internal static bool IsDnsAddress(string value) =>
        value.All(ch => char.IsAsciiHexDigit(ch) || ch is '.' or ':')
        && IPAddress.TryParse(value, out var address)
        && (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 || value.Count(ch => ch == '.') == 3);
}
