// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Text;
using System.Xml.Linq;
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Perfil <c>WLANProfile</c> embutido e os passos de <c>WlanSvc</c> e <c>netsh</c>.</summary>
internal static class UnattendWifiBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        var wifi = c.Accounts.Wifi;
        XDocument profile;
        if (wifi.Mode == UnattendWifiMode.Configure)
            profile = WifiProfile(wifi);
        else if (wifi.Mode == UnattendWifiMode.ProfileXml)
            profile = ParseXml(wifi.ProfileXml);
        else
            return;

        XNamespace w = WifiNamespace;
        var path = c.Embed("Wifi.xml", profile.ToString());
        var name = profile.Root!.Element(w + "name")?.Value ?? wifi.Ssid;
        c.System.Add("""
            $deadline = [datetime]::Now.AddMinutes( 1 );
            while( ( Get-Service -Name 'WlanSvc' -ErrorAction 'SilentlyContinue' ).Status -ne 'Running' -and [datetime]::Now -lt $deadline ) {
                Start-Sleep -Seconds 5;
            }
            """);
        c.System.Add($"netsh.exe wlan add profile filename=\"{path}\" user=all;");
        if (profile.Root.Element(w + "connectionMode")?.Value == "auto")
            c.System.Add($"netsh.exe wlan connect name={PsQuote(name)};");
        // O perfil já foi importado: a senha em texto puro não fica no disco.
        c.System.Add($"Remove-Item -LiteralPath {PsQuote(path)} -Force -ErrorAction 'SilentlyContinue';");
    }

    private static XDocument WifiProfile(UnattendWifi wifi)
    {
        XNamespace w = WifiNamespace;
        var authentication = wifi.Authentication switch
        {
            UnattendWifiAuthentication.Wpa3 => "WPA3SAE",
            UnattendWifiAuthentication.Open => "open",
            _ => "WPA2PSK",
        };
        var open = wifi.Authentication == UnattendWifiAuthentication.Open;

        return new XDocument(new XElement(w + "WLANProfile",
            new XElement(w + "name", wifi.Ssid),
            new XElement(w + "SSIDConfig",
                new XElement(w + "SSID",
                    new XElement(w + "hex", Convert.ToHexString(Encoding.UTF8.GetBytes(wifi.Ssid))),
                    new XElement(w + "name", wifi.Ssid)),
                wifi.Hidden ? new XElement(w + "nonBroadcast", "true") : null),
            new XElement(w + "connectionType", "ESS"),
            new XElement(w + "connectionMode", wifi.ConnectAutomatically ? "auto" : "manual"),
            new XElement(w + "MSM", new XElement(w + "security",
                new XElement(w + "authEncryption",
                    new XElement(w + "authentication", authentication),
                    new XElement(w + "encryption", open ? "none" : "AES"),
                    new XElement(w + "useOneX", "false"),
                    wifi.Authentication == UnattendWifiAuthentication.Wpa3
                        ? new XElement(XNamespace.Get("http://www.microsoft.com/networking/WLAN/profile/v4") + "transitionMode", "true")
                        : null),
                open ? null : new XElement(w + "sharedKey",
                    new XElement(w + "keyType", "passPhrase"),
                    new XElement(w + "protected", "false"),
                    new XElement(w + "keyMaterial", wifi.Password))))));
    }
}
