using System.Diagnostics;
using System.Text;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;
using static WinProvision.Provisioning.Unattend.Tests.TestPlans;

namespace WinProvision.Provisioning.Unattend.Tests;

public sealed class XmlBuilderTests
{
    [Theory]
    [InlineData(UnattendArchitecture.Amd64, "amd64")]
    [InlineData(UnattendArchitecture.X86, "x86")]
    [InlineData(UnattendArchitecture.Arm64, "arm64")]
    public void RootPassesAndArchitecture(UnattendArchitecture architecture, string expected)
    {
        foreach (var preset in UnattendPresets.All)
        {
            var plan = preset.Create();
            var doc = Build(plan with { General = plan.General with { Architecture = architecture } });

            Assert.Equal(U + "unattend", doc.Root!.Name);
            Assert.Equal("http://schemas.microsoft.com/WMIConfig/2002/State", doc.Root.GetNamespaceOfPrefix("wcm")!.NamespaceName);
            var passes = doc.Root.Elements(U + "settings").Select(s => (string)s.Attribute("pass")!).ToList();
            Assert.Equal(new[] { "windowsPE", "specialize", "oobeSystem" }, passes);
            Assert.All(doc.Descendants(U + "component"), c => Assert.Equal(expected, (string)c.Attribute("processorArchitecture")!));
        }
    }

    [Fact]
    public void CommandsAreOrderedAndWithinTheLimits()
    {
        foreach (var mode in new[] { UnattendPeMode.GeneratedScript, UnattendPeMode.Interactive })
        {
            var doc = Build(Everything(mode));
            foreach (var list in doc.Descendants().Where(e => e.Name.LocalName is "RunSynchronous" or "FirstLogonCommands"))
            {
                Assert.Equal(Enumerable.Range(1, list.Elements().Count()), list.Elements().Select(c => (int)c.Element(U + "Order")!));
                Assert.All(list.Elements(), c => Assert.Equal("add", (string)c.Attribute(UnattendXmlBuilder.Wcm + "action")!));
            }

            Assert.All(doc.Descendants(U + "Path"), p => Assert.True(p.Value.Length <= 259, p.Value));
            Assert.All(doc.Descendants(U + "CommandLine"), p => Assert.True(p.Value.Length <= 1024, p.Value));
        }
    }

    [Fact]
    public void ExtractionRunsBeforeAnyEmbeddedScript()
    {
        var doc = Build(Everything());
        var commands = Settings(doc, "specialize")!.Descendants(U + "Path").Select(p => p.Value).ToList();

        Assert.Contains("ExtractScript", commands[0]);
        Assert.EndsWith("Specialize.ps1\"", commands[1]);
        Assert.StartsWith("reg.exe load", commands[2]);
        Assert.StartsWith("reg.exe unload", commands[^1]);
    }

    [Fact]
    public void SerializesUtf8WithoutBom()
    {
        var bytes = UnattendXmlBuilder.BuildBytes(Everything());
        Assert.Equal((byte)'<', bytes[0]);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void ScriptContentSurvivesEscaping()
    {
        var plan = Everything();
        var files = Files(Build(plan));
        var originals = plan.AppsAndScripts.Scripts.Select(s => s.Content).ToList();

        Assert.Equal(originals[0], files["unattend-01.cmd"]);
        Assert.Equal(originals[2], files["unattend-03.ps1"]);
        Assert.Equal(originals[3], files["unattend-04.ps1"]);
    }

    [Fact]
    public void ProductKeyFollowsTheEdition()
    {
        static (string? Key, string Ui) Read(string edition)
        {
            var doc = Build(new UnattendPlan { DiskAndPe = new() { PeMode = UnattendPeMode.Interactive }, General = new() { Edition = edition } });
            var product = doc.Descendants(U + "UserData").Single().Element(U + "ProductKey")!;
            return (product.Element(U + "Key")?.Value, product.Element(U + "WillShowUI")!.Value);
        }

        Assert.Equal(("VK7JG-NPHTM-C97JM-9MPGT-3V66T", "OnError"), Read("pro"));
        Assert.Equal(("00000-00000-00000-00000-00000", "Always"), Read(UnattendCatalogs.InteractiveEdition));
        Assert.Equal((null, "Never"), Read(UnattendCatalogs.FirmwareEdition));
    }

    [Fact]
    public void LabConfigAndBypassNroOnlyWhenEnabled()
    {
        var interactive = new UnattendDiskSection { PeMode = UnattendPeMode.Interactive };
        var onDoc = Build(new UnattendPlan { DiskAndPe = interactive, General = new() { BypassWindows11Requirements = true, BypassNetworkRequirement = true } });
        var on = onDoc.ToString();
        var off = UnattendXmlBuilder.Build(new UnattendPlan());

        var winPeCommands = Settings(onDoc, "windowsPE")!.Descendants(U + "RunSynchronousCommand").ToList();
        Assert.Equal(2, winPeCommands.Count);
        Assert.All(winPeCommands, c => Assert.True(c.Element(U + "Path")!.Value.Length <= UnattendWinPeScriptBuilder.MaxCommandLength));

        foreach (var value in new[] { "BypassTPMCheck", "BypassSecureBootCheck", "BypassRAMCheck", "BypassCPUCheck", "BypassStorageCheck", "BypassNRO" })
        {
            Assert.Contains(value, on);
            Assert.DoesNotContain(value, off);
        }
    }

    [Fact]
    public void OobeHidesOemRegistrationAndDropsClassicContextMenuClsid()
    {
        var doc = Build(new UnattendPlan { Appearance = new() { ClassicContextMenu = true } });
        var oobe = Settings(doc, "oobeSystem")!.Descendants(U + "OOBE").Single();
        Assert.Equal("true", oobe.Element(U + "HideOEMRegistrationScreen")?.Value);
        Assert.DoesNotContain("86ca1aa0-34aa-4e8b-a509-50c905bae2a2", doc.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Win11ComplianceNoVbsNoDeprecatedOobeAndPreventBitLocker()
    {
        var everything = UnattendXmlBuilder.Build(Everything());
        Assert.DoesNotContain(".vbs", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wscript.exe", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cscript.exe", everything, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("UnlockStartLayout.ps1", everything);

        foreach (var preset in UnattendPresets.All)
        {
            var doc = Build(preset.Create());
            var oobe = Settings(doc, "oobeSystem")!.Descendants(U + "OOBE").Single();
            Assert.Equal("true", oobe.Element(U + "HideEULAPage")?.Value);
            Assert.Equal("true", oobe.Element(U + "HideOEMRegistrationScreen")?.Value);
            Assert.Equal("true", oobe.Element(U + "HideLocalAccountScreen")?.Value);
            Assert.Equal("true", oobe.Element(U + "HideOnlineAccountScreens")?.Value);
            Assert.Null(oobe.Element(U + "SkipMachineOOBE"));
            Assert.Null(oobe.Element(U + "SkipUserOOBE"));

            var specialize = Files(doc)["Specialize.ps1"];
            Assert.Contains("PreventDeviceEncryption", specialize);
        }
    }

    [Fact]
    public void InteractiveModeNeverTouchesTheDisk()
    {
        var preset = Preset(UnattendPresets.Default);
        var document = Build(preset with { DiskAndPe = preset.DiskAndPe with { PeMode = UnattendPeMode.Interactive } });
        document.Descendants(UnattendXmlBuilder.Extensions + "Plan").ToList().ForEach(e => e.Remove());
        var xml = document.ToString();
        Assert.DoesNotContain("diskpart", xml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pe.cmd", xml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WifiProfileIsEmbeddedAndConnected()
    {
        var files = Files(Build(Everything()));
        Assert.Contains("<authentication>WPA3SAE</authentication>", files["Wifi.xml"]);
        Assert.Contains("<nonBroadcast>true</nonBroadcast>", files["Wifi.xml"]);
        Assert.Contains("netsh.exe wlan connect name='Casa d''Ana';", files["Specialize.ps1"]);
    }

    [Theory]
    [InlineData(UnattendAccountMode.InteractiveLocal)]
    [InlineData(UnattendAccountMode.InteractiveMicrosoft)]
    public void WifiSecretsAreRemovedWithoutAutoLogon(UnattendAccountMode mode)
    {
        var wifi = new UnattendWifi { Mode = UnattendWifiMode.Configure, Ssid = "rede", Password = "12345678" };
        var files = Files(Build(new UnattendPlan { AccountsAndNetwork = new() { Mode = mode, Wifi = wifi } }));

        var specialize = files["Specialize.ps1"];
        var removal = specialize.IndexOf("Remove-Item -LiteralPath 'C:\\Windows\\Setup\\Scripts\\Wifi.xml'", StringComparison.Ordinal);
        Assert.True(removal > specialize.IndexOf("netsh.exe wlan connect", StringComparison.Ordinal));
        Assert.Contains("'C:\\Windows\\Panther\\unattend.xml'", files["FirstLogon.ps1"]);
        // O WinPE grava uma segunda cópia em Panther\Unattend.
        Assert.Contains("'C:\\Windows\\Panther\\Unattend\\unattend.xml'", files["FirstLogon.ps1"]);
        Assert.DoesNotContain("AutoLogonCount", files["FirstLogon.ps1"]);
    }

    [Fact]
    public void GeneratedPowerShellParses()
    {
        var files = Files(Build(Everything()));
        var folder = Directory.CreateTempSubdirectory("unattend-ps-");
        try
        {
            var scripts = files.Where(f => f.Key.EndsWith(".ps1", StringComparison.Ordinal) && !f.Key.StartsWith("unattend-", StringComparison.Ordinal))
                .Append(new("ExtractScript.ps1", Build(Everything()).Descendants(UnattendXmlBuilder.Extensions + "ExtractScript").Single().Value))
                .Append(new("WinProvision.ps1", UnattendFirstLogonBuilder.BuildWinProvisionSnippet()));
            foreach (var (name, content) in scripts)
                File.WriteAllText(Path.Combine(folder.FullName, name), content, new UTF8Encoding(true));

            var command = $"Get-ChildItem -LiteralPath '{folder.FullName}' | ForEach-Object {{ $e = $null; $null = [System.Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$null, [ref]$e); $e | ForEach-Object {{ \"$($_.Extent.File): $($_.Message)\" }} }}";
            var output = Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", command]);
            Assert.True(output.Trim().Length == 0, output);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    internal static string Run(string file, string[] arguments)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output + error.Result;
    }
}
