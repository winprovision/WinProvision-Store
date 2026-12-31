// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using WinProvision.Contracts.Provisioning;
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Explorer, barra de tarefas, Iniciar, tema, efeitos visuais, ícones e pastas.</summary>
internal static class UnattendAppearanceBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        var a = c.Plan.Appearance;
        const string advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

        if (a.ShowFileExtensions)
            c.DefaultRegistry(advanced, "HideFileExt", 0);
        if (a.HiddenFiles != UnattendHiddenFiles.HideHiddenAndSystem)
            c.DefaultRegistry(advanced, "Hidden", 1);
        if (a.HiddenFiles == UnattendHiddenFiles.ShowHidden)
            c.DefaultRegistry(advanced, "ShowSuperHidden", 0);
        else if (a.HiddenFiles == UnattendHiddenFiles.ShowAll)
            c.DefaultRegistry(advanced, "ShowSuperHidden", 1);

        if (a.LaunchToThisPc)
            c.UserOnce.Add($@"Set-ItemProperty -LiteralPath 'Registry::HKCU\{advanced}' -Name 'LaunchTo' -Type 'DWord' -Value 1;");
        if (a.ShowEndTask)
            c.DefaultRegistry(advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1);
        if (a.TaskbarSearch != UnattendSearchMode.Box)
        {
            c.UserOnce.Add(Invariant($@"Set-ItemProperty -LiteralPath 'Registry::HKCU\Software\Microsoft\Windows\CurrentVersion\Search' -Name 'SearchboxTaskbarMode' -Type 'DWord' -Value {(int)a.TaskbarSearch};"));
            c.UserOnce.RestartExplorer = true;
        }

        if (a.TaskbarIcons == UnattendPinMode.RemoveAll)
            RemoveTaskbarPins(c);
        if (a.StartPins == UnattendPinMode.RemoveAll)
        {
            c.System.InvokeFile(c.Embed("SetStartPins.ps1", """
                if( [System.Environment]::OSVersion.Version.Build -lt 20000 ) {
                    return;
                }
                $key = 'Registry::HKLM\SOFTWARE\Microsoft\PolicyManager\current\device\Start';
                New-Item -Path $key -ItemType 'Directory' -ErrorAction 'SilentlyContinue';
                Set-ItemProperty -LiteralPath $key -Name 'ConfigureStartPins' -Value '{"pinnedList":[]}' -Type 'String';
                """));
        }

        if (a.DisableWidgets)
            c.MachineRegistry(@"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0);
        if (a.HideTaskViewButton)
            c.DefaultRegistry(advanced, "ShowTaskViewButton", 0);
        if (a.LeftTaskbar)
            c.DefaultRegistry(advanced, "TaskbarAl", 0);
        if (a.DisableBingResults)
            c.DefaultRegistry(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1);

        if (a.Theme != UnattendTheme.Default)
        {
            var light = a.Theme == UnattendTheme.Light ? 1 : 0;
            foreach (var name in new[] { "SystemUsesLightTheme", "AppsUseLightTheme" })
                c.UserOnce.Add(Invariant($"reg.exe add \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" /v {name} /t REG_DWORD /d {light} /f;"));
            c.UserOnce.RestartExplorer = true;
        }

        AddVisualEffects(c, a);

        if (a.CustomizeDesktopIcons)
        {
            foreach (var panel in new[] { "ClassicStartMenu", "NewStartPanel" })
            {
                var key = $@"Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\{panel}";
                c.UserOnce.Add(string.Join('\n', WindowsCatalogs.DesktopIcons
                    .Select(icon => Invariant($"Set-ItemProperty -Path '{key}' -Name '{icon.Clsid}' -Value {(a.DesktopIcons.Contains(icon.Id) ? 0 : 1)} -Type 'DWord';"))
                    .Prepend($"New-Item -Path '{key}' -Force;")));
            }

            c.UserOnce.RestartExplorer = true;
        }

        if (a.CustomizeStartFolders)
        {
            var bytes = WindowsCatalogs.StartFolders
                .Where(f => a.StartFolders.Contains(f.Id))
                .SelectMany(f => Convert.FromBase64String(f.Bytes))
                .ToArray();
            c.UserOnce.Add($@"Set-ItemProperty -Path 'Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Start' -Name 'VisiblePlaces' -Value $( [convert]::FromBase64String('{Convert.ToBase64String(bytes)}') ) -Type 'Binary';");
        }
    }

    private static void RemoveTaskbarPins(UnattendBuildContext c)
    {
        var layout = c.Embed("TaskbarLayoutModification.xml", """
            <LayoutModificationTemplate xmlns="http://schemas.microsoft.com/Start/2014/LayoutModification" xmlns:defaultlayout="http://schemas.microsoft.com/Start/2014/FullDefaultLayout" xmlns:taskbar="http://schemas.microsoft.com/Start/2014/TaskbarLayout" Version="1">
              <CustomTaskbarLayoutCollection PinListPlacement="Replace">
                <defaultlayout:TaskbarLayout>
                  <taskbar:TaskbarPinList>
                    <taskbar:DesktopApp DesktopApplicationLinkPath="#leaveempty" />
                  </taskbar:TaskbarPinList>
                </defaultlayout:TaskbarLayout>
              </CustomTaskbarLayoutCollection>
            </LayoutModificationTemplate>
            """);
        c.MachineRegistry(@"Software\Policies\Microsoft\Windows\CloudContent", "DisableCloudOptimizedContent", 1);
        c.System.Add("[System.Diagnostics.EventLog]::CreateEventSource( 'WinProvision', 'Application' );");
        c.DefaultUser.Add($"reg.exe add \"HKU\\DefaultUser\\Software\\Policies\\Microsoft\\Windows\\Explorer\" /v \"StartLayoutFile\" /t REG_SZ /d \"{layout}\" /f;");
        c.DefaultRegistry(@"Software\Policies\Microsoft\Windows\Explorer", "LockedStartLayout", 1);
        c.EmbedResource("UnlockStartLayout.ps1");
        c.ScheduledTask("UnlockStartLayout");
        c.UserOnce.Add("[System.Diagnostics.EventLog]::WriteEntry( 'WinProvision', \"User '$env:USERNAME' has requested to unlock the Start menu layout.\", [System.Diagnostics.EventLogEntryType]::Information, 1 );");
    }

    private static void AddVisualEffects(UnattendBuildContext c, UnattendAppearanceSection a)
    {
        if (a.VisualEffects == UnattendVisualEffects.Default)
            return;

        var setting = a.VisualEffects switch
        {
            UnattendVisualEffects.BestAppearance => 1,
            UnattendVisualEffects.BestPerformance => 2,
            _ => 3,
        };
        c.System.Add(string.Join('\n', WindowsCatalogs.VisualEffects.Select(effect =>
        {
            var on = setting == 1 || (setting == 3 && a.CustomEffects.Contains(effect));
            return Invariant($"Set-ItemProperty -LiteralPath \"Registry::HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\VisualEffects\\{effect}\" -Name 'DefaultValue' -Value {(on ? 1 : 0)} -Type 'DWord' -Force;");
        })));
        c.UserOnce.Add(Invariant($@"Set-ItemProperty -LiteralPath 'Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects' -Name 'VisualFXSetting' -Type 'DWord' -Value {setting} -Force;"));
    }
}
