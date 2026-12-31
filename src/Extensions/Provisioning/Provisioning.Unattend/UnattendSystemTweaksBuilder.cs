// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using WinProvision.Contracts.Provisioning;
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Tweaks de sistema, teclas Lock e teclas de aderência.</summary>
internal static class UnattendSystemTweaksBuilder
{
    internal static void AddSystemSteps(UnattendBuildContext c)
    {
        const string policies = @"SOFTWARE\Policies\Microsoft";
        foreach (var tweak in WindowsCatalogs.Tweaks.Where(t => c.Plan.System.Tweaks.Contains(t.Id)))
        {
            switch (tweak.Id)
            {
                case "DisableAppSuggestions":
                    c.DefaultUser.Add("""
                        $names = @(
                          'ContentDeliveryAllowed'; 'FeatureManagementEnabled'; 'OEMPreInstalledAppsEnabled'; 'PreInstalledAppsEnabled';
                          'PreInstalledAppsEverEnabled'; 'SilentInstalledAppsEnabled'; 'SoftLandingEnabled'; 'SubscribedContentEnabled';
                          'SubscribedContent-310093Enabled'; 'SubscribedContent-338387Enabled'; 'SubscribedContent-338388Enabled';
                          'SubscribedContent-338389Enabled'; 'SubscribedContent-338393Enabled'; 'SubscribedContent-353694Enabled';
                          'SubscribedContent-353696Enabled'; 'SubscribedContent-353698Enabled'; 'SystemPaneSuggestionsEnabled';
                        );
                        foreach( $name in $names ) {
                          reg.exe add "HKU\DefaultUser\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager" /v $name /t REG_DWORD /d 0 /f;
                        }
                        """);
                    c.MachineRegistry($@"{policies}\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1);
                    break;
                case "PreventDeviceEncryption":
                    c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\BitLocker", "PreventDeviceEncryption", 1);
                    break;
                case "AllowPowerShellScripts":
                    c.System.Add("Set-ExecutionPolicy -Scope 'LocalMachine' -ExecutionPolicy 'RemoteSigned' -Force;");
                    break;
                case "EnableLongPaths":
                    c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 1);
                    break;
                case "HideEdgeFirstRun":
                    c.MachineRegistry($@"{policies}\Edge", "HideFirstRunExperience", 1);
                    break;
                case "MakeEdgeUninstallable":
                    c.System.InvokeFile(c.EmbedResource("MakeEdgeUninstallable.ps1"));
                    break;
                case "PreventAutomaticReboot":
                    c.MachineRegistry($@"{policies}\Windows\WindowsUpdate\AU", "AUOptions", 4);
                    c.MachineRegistry($@"{policies}\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", 1);
                    c.ScheduledTask("MoveActiveHours");
                    break;
                case "DisableFastStartup":
                    c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0);
                    break;
                case "EnableRemoteDesktop":
                    c.System.Add("netsh.exe advfirewall firewall set rule group=\"@FirewallAPI.dll,-28752\" new enable=Yes;");
                    c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections", 0);
                    break;
                case "HardenSystemDriveAcl":
                    c.System.Add("icacls.exe C:\\ /remove:g \"*S-1-5-11\";");
                    break;
                case "DeleteJunctions":
                    c.FirstLogon.Add("""
                        @(
                            Get-ChildItem -LiteralPath 'C:\' -Force;
                            Get-ChildItem -LiteralPath 'C:\Users' -Force;
                            Get-ChildItem -LiteralPath 'C:\Users\Default' -Force -Recurse -Depth 2;
                            Get-ChildItem -LiteralPath 'C:\Users\Public' -Force -Recurse -Depth 2;
                            Get-ChildItem -LiteralPath 'C:\ProgramData' -Force;
                        ) | Where-Object -FilterScript { $_.Attributes.HasFlag( [System.IO.FileAttributes]::ReparsePoint ); } | Remove-Item -Force -Recurse -Verbose;
                        """);
                    break;
                case "DisableUac":
                    c.MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", 0);
                    break;
                case "DisableSmartScreen":
                    c.System.Add("reg.exe add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\" /v SmartScreenEnabled /t REG_SZ /d \"Off\" /f;");
                    c.MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WTDS\Components", "ServiceEnabled", 0);
                    c.DefaultRegistry(@"Software\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation", 0);
                    break;
                case "DisableSmartAppControl":
                    c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState", 0);
                    break;
                case "DisableSystemRestore":
                    c.FirstLogon.Add(@"Disable-ComputerRestore -Drive 'C:\';");
                    break;
                case "TurnOffSystemSounds":
                    c.DefaultUser.InvokeFile(c.EmbedResource("TurnOffSystemSounds.ps1"));
                    c.UserOnce.Add(@"Set-ItemProperty -LiteralPath 'Registry::HKCU\AppEvents\Schemes' -Name '(Default)' -Type 'String' -Value '.None';");
                    c.MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI\BootAnimation", "DisableStartupSound", 1);
                    break;
                case "DisableLastAccess":
                    c.System.Add("fsutil.exe behavior set disableLastAccess 1;");
                    break;
                case "DisableEdgeStartupBoost":
                    c.MachineRegistry($@"{policies}\Edge\Recommended", "BackgroundModeEnabled", 0);
                    c.MachineRegistry($@"{policies}\Edge\Recommended", "StartupBoostEnabled", 0);
                    break;
                case "DeleteEdgeDesktopIcon":
                    c.System.Add(@"Remove-Item -LiteralPath 'C:\Users\Public\Desktop\Microsoft Edge.lnk' -ErrorAction 'SilentlyContinue' -Verbose;");
                    c.UserOnce.Add("Remove-Item -LiteralPath \"${env:USERPROFILE}\\Desktop\\Microsoft Edge.lnk\" -ErrorAction 'SilentlyContinue' -Verbose;");
                    break;
                case "PauseWindowsUpdate":
                    c.ScheduledTask("PauseWindowsUpdate");
                    break;
                case "DisablePointerPrecision":
                    c.DefaultUser.Add("""
                        foreach( $name in 'MouseSpeed', 'MouseThreshold1', 'MouseThreshold2' ) {
                            Set-ItemProperty -LiteralPath 'Registry::HKU\DefaultUser\Control Panel\Mouse' -Name $name -Type 'String' -Value 0 -Force;
                        }
                        """);
                    break;
                case "DeleteWindowsOld":
                    c.FirstLogon.Add("cmd.exe /c \"rmdir C:\\Windows.old\";");
                    break;
                case "DisableRestartSignOn":
                    c.MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "DisableAutomaticRestartSignOn", 1);
                    break;
                case "DisableWpbt":
                    c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\Session Manager", "DisableWpbtExecution", 1);
                    break;
                case "PreventDeviceApps":
                    c.MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Device Metadata", "PreventDeviceMetadataFromNetwork", 1);
                    c.MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Device Installer", "DisableCoInstallers", 1);
                    break;
                case "HideInfoTips":
                    c.DefaultRegistry(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowInfoTip", 0);
                    break;
            }
        }

        if (c.Plan.System.Disable8Dot3Names)
        {
            c.System.Add("fsutil.exe 8dot3name set C: 1;");
            c.MachineRegistry(@"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisable8dot3NameCreation", 1);
            c.System.Add("fsutil.exe 8dot3name strip /s /f C:\\;");
        }

        if (c.Plan.System.PagingFile != UnattendPagingFileMode.Automatic)
        {
            var data = c.Plan.System.PagingFile == UnattendPagingFileMode.Custom
                ? Invariant($" /d \"C:\\pagefile.sys {c.Plan.System.PagingInitialMb} {c.Plan.System.PagingMaximumMb}\"")
                : "";
            c.System.Add($"reg.exe add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Memory Management\" /v PagingFiles /t REG_MULTI_SZ{data} /f;");
        }
    }

    internal static void AddKeyboardSteps(UnattendBuildContext c)
    {
        var s = c.Plan.System;
        (UnattendLockKey Key, int Indicator, byte ScanCode)[] keys =
            [(s.CapsLock, 1, 0x3A), (s.NumLock, 2, 0x45), (s.ScrollLock, 4, 0x46)];

        if (keys.Any(k => k.Key != UnattendLockKey.Default))
        {
            var indicators = keys.Where(k => k.Key == UnattendLockKey.On).Sum(k => k.Indicator);
            c.DefaultUser.Add(Invariant($$"""
                foreach( $root in 'Registry::HKU\.DEFAULT', 'Registry::HKU\DefaultUser' ) {
                    Set-ItemProperty -LiteralPath "$root\Control Panel\Keyboard" -Name 'InitialKeyboardIndicators' -Type 'String' -Value {{indicators}} -Force;
                }
                """));
        }

        var ignored = keys.Where(k => k.Key == UnattendLockKey.Disabled).ToList();
        if (ignored.Count > 0)
        {
            using var map = new MemoryStream();
            map.Write(new byte[8]);
            map.Write(BitConverter.GetBytes(ignored.Count + 1));
            foreach (var key in ignored)
                map.Write([0, 0, key.ScanCode, 0]);
            map.Write(new byte[4]);
            c.System.Add($@"Set-ItemProperty -LiteralPath 'Registry::HKLM\SYSTEM\CurrentControlSet\Control\Keyboard Layout' -Name 'Scancode Map' -Type 'Binary' -Value ([convert]::FromBase64String('{Convert.ToBase64String(map.ToArray())}'));");
        }

        if (s.StickyKeys != UnattendStickyKeys.Default)
        {
            // SKF_AVAILABLE | SKF_CONFIRMHOTKEY
            var flags = 0x2 | 0x8;
            if (s.StickyKeys == UnattendStickyKeys.Custom)
            {
                foreach (var flag in s.StickyKeyFlags)
                {
                    flags |= flag switch
                    {
                        "HotKeyActive" => 0x4,
                        "HotKeySound" => 0x10,
                        "Indicator" => 0x20,
                        "AudibleFeedback" => 0x40,
                        "TriState" => 0x80,
                        "TwoKeysOff" => 0x100,
                        _ => 0,
                    };
                }
            }

            c.DefaultUser.Add(Invariant($"reg.exe add \"HKU\\DefaultUser\\Control Panel\\Accessibility\\StickyKeys\" /v Flags /t REG_SZ /d {flags} /f;"));
            c.System.Add(Invariant($"reg.exe add \"HKU\\.DEFAULT\\Control Panel\\Accessibility\\StickyKeys\" /v Flags /t REG_SZ /d {flags} /f;"));
        }
    }
}
