// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using WinProvision.Contracts.Provisioning;
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Remoção de pacotes, recursos sob demanda, recursos opcionais e casos especiais.</summary>
internal static class UnattendBloatwareBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        var selected = WindowsCatalogs.Apps
            .Where(app => c.Plan.AppsAndScripts.RemovedApps.Contains(app.Id))
            .ToList();

        foreach (var app in selected.Where(a => a.Steps.Any(s => s.Kind == WindowsAppRemovalKind.Custom)))
            AddCustomRemoval(c, app.Id);

        AddRemover(c, selected, WindowsAppRemovalKind.Package, "Package",
            "Get-AppxProvisionedPackage -Online;",
            "$_.DisplayName -eq $selector;",
            "Remove-AppxProvisionedPackage -AllUsers -Online -ErrorAction 'Continue'");
        AddRemover(c, selected, WindowsAppRemovalKind.Capability, "Capability",
            "Get-WindowsCapability -Online | Where-Object -Property 'State' -NotIn -Value @('NotPresent'; 'Removed');",
            "($_.Name -split '~')[0] -eq $selector;",
            "Remove-WindowsCapability -Online -ErrorAction 'Continue'");
        AddRemover(c, selected, WindowsAppRemovalKind.OptionalFeature, "Feature",
            "Get-WindowsOptionalFeature -Online | Where-Object -Property 'State' -NotIn -Value @('Disabled'; 'DisabledWithPayloadRemoved');",
            "$_.FeatureName -eq $selector;",
            "Disable-WindowsOptionalFeature -Online -Remove -NoRestart -ErrorAction 'Continue'");
    }

    private static void AddRemover(UnattendBuildContext c, List<WindowsApp> apps, WindowsAppRemovalKind kind, string type, string get, string filter, string remove)
    {
        var selectors = apps.SelectMany(a => a.Steps).Where(s => s.Kind == kind).Select(s => $"\t{PsQuote(s.Selector)};").ToList();
        if (selectors.Count == 0)
            return;

        c.System.InvokeFile(c.Embed($"Remove{type}.ps1", $$"""
            $selectors = @(
            {{string.Join('\n', selectors)}}
            );
            $installed = & { {{get}} };
            foreach( $selector in $selectors ) {
                $found = $installed | Where-Object -FilterScript { {{filter}} };
                if( $found ) {
                    $found | ForEach-Object -Process { $_ | {{remove}}; };
                    "{{type}} '$selector' processed.";
                } else {
                    "{{type}} '$selector' not installed.";
                }
            }
            """));
    }

    private static void AddCustomRemoval(UnattendBuildContext c, string id)
    {
        const string oobeUpdates = @"Registry::HKLM\Software\Microsoft\WindowsUpdate\Orchestrator\UScheduler_Oobe";
        switch (id)
        {
            case "OneDrive":
                c.System.Add("""
                    @(
                      'C:\Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\OneDrive.lnk';
                      'C:\Windows\System32\OneDriveSetup.exe';
                      'C:\Windows\SysWOW64\OneDriveSetup.exe';
                    ) | Where-Object -FilterScript { [System.IO.File]::Exists( $_ ); } | Remove-Item -Verbose -ErrorAction 'Continue';
                    """);
                c.DefaultUser.Add(@"Remove-ItemProperty -LiteralPath 'Registry::HKU\DefaultUser\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'OneDriveSetup' -Force -ErrorAction 'Continue';");
                break;
            case "Teams":
                c.MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Communications", "ConfigureChatAutoInstall", 0);
                break;
            case "Notepad":
                c.System.Add("""
                    reg.exe add "HKCR\.txt\ShellNew" /v ItemName /t REG_EXPAND_SZ /d "@C:\Windows\system32\notepad.exe,-470" /f;
                    reg.exe add "HKCR\.txt\ShellNew" /v NullFile /t REG_SZ /f;
                    reg.exe add "HKCR\txtfilelegacy" /v FriendlyTypeName /t REG_EXPAND_SZ /d "@C:\Windows\system32\notepad.exe,-469" /f;
                    reg.exe add "HKCR\txtfilelegacy" /ve /t REG_SZ /d "Text Document" /f;
                    """);
                c.DefaultRegistry(@"Software\Microsoft\Notepad", "ShowStoreBanner", 0);
                break;
            case "Outlook":
                c.System.Add($@"Remove-Item -LiteralPath '{oobeUpdates}\OutlookUpdate' -Force -ErrorAction 'SilentlyContinue';");
                break;
            case "DevHome":
                c.System.Add($@"Remove-Item -LiteralPath '{oobeUpdates}\DevHomeUpdate' -Force -ErrorAction 'SilentlyContinue';");
                break;
            case "Copilot":
                c.UserOnce.Add("Get-AppxPackage -Name 'Microsoft.Windows.Ai.Copilot.Provider' | Remove-AppxPackage;");
                c.DefaultRegistry(@"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1);
                break;
            case "XboxApps":
                c.DefaultRegistry(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
                break;
            case "InternetExplorer":
                c.DefaultUser.Add("reg.exe add \"HKU\\DefaultUser\\Software\\Microsoft\\Internet Explorer\\LowRegistry\\Audio\\PolicyConfig\\PropertyStore\" /f;");
                break;
        }
    }
}
