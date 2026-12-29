// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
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

        var systemTheme = a.SystemTheme != UnattendTheme.Default ? a.SystemTheme : a.Theme;
        foreach (var (name, theme) in new[] { ("SystemUsesLightTheme", systemTheme), ("AppsUseLightTheme", a.Theme) })
        {
            if (theme == UnattendTheme.Default)
                continue;
            var light = theme == UnattendTheme.Light ? 1 : 0;
            c.UserOnce.Add(Invariant($"reg.exe add \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" /v {name} /t REG_DWORD /d {light} /f;"));
            c.UserOnce.RestartExplorer = true;
        }

        AddAccent(c, a);
        AddWallpaper(c, a.Wallpaper);
        if (a.DisableTransparency)
        {
            c.UserOnce.Add(@"reg.exe add ""HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"" /v EnableTransparency /t REG_DWORD /d 0 /f;");
            c.UserOnce.RestartExplorer = true;
        }

        if (a.ShowClockSeconds)
            c.DefaultRegistry(advanced, "ShowSecondsInSystemClock", 1);
        if (a.AutoHideTaskbar)
        {
            // A API oficial liga na hora; o valor em StuckRects3 sobrevive à reinicialização forçada do Explorer.
            c.UserOnce.Add("""
                Add-Type -TypeDefinition @'
                using System;
                using System.Runtime.InteropServices;
                public static class WinProvisionAppBar {
                  [StructLayout(LayoutKind.Sequential)]
                  public struct Data { public uint Size; public IntPtr Window; public uint Message; public uint Edge; public int Left, Top, Right, Bottom; public IntPtr Param; }
                  [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint message, ref Data data);
                  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string className, string windowName);
                }
                '@;
                $data = New-Object 'WinProvisionAppBar+Data';
                $data.Size = [System.Runtime.InteropServices.Marshal]::SizeOf($data);
                $data.Window = [WinProvisionAppBar]::FindWindow('Shell_TrayWnd', $null);
                $data.Param = [IntPtr] 1;
                $null = [WinProvisionAppBar]::SHAppBarMessage(10, [ref] $data);
                $key = 'Registry::HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3';
                $settings = (Get-ItemProperty -LiteralPath $key -ErrorAction 'SilentlyContinue').Settings;
                if( $settings ) {
                  $settings[8] = $settings[8] -bor 1;
                  Set-ItemProperty -LiteralPath $key -Name 'Settings' -Value $settings -Type 'Binary';
                }
                """);
        }

        AddVisualEffects(c, a);

        if (a.CustomizeDesktopIcons)
        {
            foreach (var panel in new[] { "ClassicStartMenu", "NewStartPanel" })
            {
                var key = $@"Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\{panel}";
                c.UserOnce.Add(string.Join('\n', UnattendAppCatalog.DesktopIcons
                    .Select(icon => Invariant($"Set-ItemProperty -Path '{key}' -Name '{icon.Clsid}' -Value {(a.DesktopIcons.Contains(icon.Id) ? 0 : 1)} -Type 'DWord';"))
                    .Prepend($"New-Item -Path '{key}' -Force;")));
            }

            c.UserOnce.RestartExplorer = true;
        }

        if (a.CustomizeStartFolders)
        {
            var bytes = UnattendAppCatalog.StartFolders
                .Where(f => a.StartFolders.Contains(f.Id))
                .SelectMany(f => Convert.FromBase64String(f.Bytes))
                .ToArray();
            c.UserOnce.Add($@"Set-ItemProperty -Path 'Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Start' -Name 'VisiblePlaces' -Value $( [convert]::FromBase64String('{Convert.ToBase64String(bytes)}') ) -Type 'Binary';");
        }
    }

    private static void AddWallpaper(UnattendBuildContext c, UnattendWallpaper wallpaper)
    {
        if (wallpaper.Files.Count == 0)
            return;

        // Valores do registro e de DESKTOP_WALLPAPER_POSITION, iguais aos do app.
        var (style, tile, position) = wallpaper.Fit switch
        {
            UnattendWallpaperFit.Fit => ("6", "0", 3),
            UnattendWallpaperFit.Stretch => ("2", "0", 2),
            UnattendWallpaperFit.Tile => ("0", "1", 1),
            UnattendWallpaperFit.Center => ("0", "0", 0),
            UnattendWallpaperFit.Span => ("22", "0", 5),
            _ => ("10", "0", 4),
        };
        var values = new System.Text.Json.Nodes.JsonObject
        {
            ["files"] = new System.Text.Json.Nodes.JsonArray([.. wallpaper.Files.Select(f => System.Text.Json.Nodes.JsonValue.Create(f.Replace('/', '\\')))]),
            ["style"] = style,
            ["tile"] = tile,
            ["position"] = position,
            ["minutes"] = wallpaper.SlideshowMinutes,
            ["shuffle"] = wallpaper.Shuffle,
            ["lock"] = wallpaper.LockChanges,
        };
        c.Embed("Wallpaper.json", values.ToJsonString());
        c.FirstLogon.InvokeFile(c.EmbedResource("Wallpaper.ps1"));
    }

    private static void AddAccent(UnattendBuildContext c, UnattendAppearanceSection a)
    {
        if (!IsHexColor(a.AccentColor))
            return;

        var rgb = int.Parse(a.AccentColor.AsSpan(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        // O Windows grava a cor de destaque como ABGR e a colorização como ARGB.
        var abgr = 0xFF000000u | (uint)((rgb & 0xFF) << 16) | (uint)(rgb & 0xFF00) | (uint)((rgb >> 16) & 0xFF);
        const string current = @"HKCU\Software\Microsoft\Windows";
        foreach (var (key, name, value) in new[]
        {
            (current + @"\CurrentVersion\Explorer\Accent", "AccentColorMenu", abgr),
            (current + @"\DWM", "AccentColor", abgr),
            (current + @"\DWM", "ColorizationColor", 0xC4000000u | (uint)rgb),
        })
            c.UserOnce.Add(Invariant($"reg.exe add \"{key}\" /v {name} /t REG_DWORD /d {value} /f;"));
        c.UserOnce.RestartExplorer = true;
    }

    internal static bool IsHexColor(string value) =>
        value.Length == 7 && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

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
        c.System.Add(string.Join('\n', UnattendCatalogs.VisualEffects.Select(effect =>
        {
            var on = setting == 1 || (setting == 3 && a.CustomEffects.Contains(effect));
            return Invariant($"Set-ItemProperty -LiteralPath \"Registry::HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\VisualEffects\\{effect}\" -Name 'DefaultValue' -Value {(on ? 1 : 0)} -Type 'DWord' -Force;");
        })));
        c.UserOnce.Add(Invariant($@"Set-ItemProperty -LiteralPath 'Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects' -Name 'VisualFXSetting' -Type 'DWord' -Value {setting} -Force;"));
    }
}
