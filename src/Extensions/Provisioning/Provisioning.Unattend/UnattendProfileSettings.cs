using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>
/// Numa instalação nova, o arquivo de resposta faz toda a configuração e o app só instala programas e Office.
/// Aqui os ajustes do perfil entram no plano e saem do perfil levado na mídia. "Aplicar neste PC" não passa por aqui.
/// </summary>
public static class UnattendProfileSettings
{
    /// <summary>Cópia do perfil sem aparência nem ajustes do Windows.</summary>
    public static ProvisioningProfile SoftwareOnly(ProvisioningProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new()
        {
            SchemaVersion = profile.SchemaVersion,
            Metadata = profile.Metadata,
            Software = profile.Software,
        };
    }

    /// <summary>Imagens do papel de parede que a mídia precisa levar, relativas ao perfil.</summary>
    public static IReadOnlyList<string> WallpaperFiles(ProvisioningProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var wallpaper = profile.Appearance.Wallpaper;
        if (wallpaper is null || wallpaper.Mode == WallpaperMode.None)
            return [];

        var files = wallpaper.Items.Select(item => item.RelativePath)
            .OfType<string>()
            .Where(ProvisioningProfileValidator.IsSafeRelativePath);
        return [.. wallpaper.Mode == WallpaperMode.Single ? files.Take(1) : files];
    }

    /// <summary>Só o que o perfil define substitui o plano.</summary>
    public static UnattendPlan Apply(UnattendPlan plan, ProvisioningProfile profile)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(profile);
        var system = profile.System;
        var computerName = string.IsNullOrWhiteSpace(system.ComputerName) ? plan.General.ComputerName : system.ComputerName;
        return plan with
        {
            General = plan.General with { ComputerName = computerName },
            Appearance = Appearance(plan.Appearance, profile),
            System = System(plan.System, system),
        };
    }

    private static UnattendAppearanceSection Appearance(UnattendAppearanceSection a, ProvisioningProfile profile)
    {
        if (profile.Appearance.Theme is { } theme)
        {
            a = a with
            {
                Theme = Mode(theme.AppsMode, a.Theme),
                SystemTheme = Mode(theme.SystemMode, a.SystemTheme),
                AccentColor = theme.AccentColorHex ?? a.AccentColor,
                DisableTransparency = theme.EnableTransparency is { } on ? !on : a.DisableTransparency,
            };
        }

        if (profile.Appearance.Taskbar is { } taskbar)
        {
            a = a with
            {
                LeftTaskbar = taskbar.Alignment is { } alignment ? alignment == TaskbarAlignment.Left : a.LeftTaskbar,
                TaskbarSearch = taskbar.Search is { } search ? (UnattendSearchMode)(int)search : a.TaskbarSearch,
                HideTaskViewButton = taskbar.ShowTaskView is { } view ? !view : a.HideTaskViewButton,
                DisableWidgets = taskbar.ShowWidgets is { } widgets ? !widgets : a.DisableWidgets,
                ShowClockSeconds = taskbar.ShowClockSeconds ?? a.ShowClockSeconds,
                AutoHideTaskbar = taskbar.AutoHide ?? a.AutoHideTaskbar,
            };
        }

        if (profile.System.Explorer is { } explorer)
        {
            a = a with
            {
                ShowFileExtensions = explorer.ShowFileExtensions ?? a.ShowFileExtensions,
                HiddenFiles = explorer.ShowHiddenFiles is { } hidden
                    ? hidden ? UnattendHiddenFiles.ShowHidden : UnattendHiddenFiles.HideHiddenAndSystem
                    : a.HiddenFiles,
                LaunchToThisPc = explorer.OpenExplorerToThisPc ?? a.LaunchToThisPc,
            };
        }

        var files = WallpaperFiles(profile);
        if (files.Count > 0 && profile.Appearance.Wallpaper is { } wallpaper)
        {
            a = a with
            {
                Wallpaper = new()
                {
                    Files = files,
                    Fit = (UnattendWallpaperFit)(int)wallpaper.Fit,
                    SlideshowMinutes = wallpaper.SlideshowIntervalMinutes,
                    Shuffle = wallpaper.Shuffle,
                    LockChanges = wallpaper.LockChanges,
                },
            };
        }

        return a;

        static UnattendTheme Mode(ThemeMode mode, UnattendTheme current) => mode switch
        {
            ThemeMode.Light => UnattendTheme.Light,
            ThemeMode.Dark => UnattendTheme.Dark,
            _ => current,
        };
    }

    private static UnattendSystemSection System(UnattendSystemSection s, SystemSection p)
    {
        var tweaks = s.Tweaks.ToList();
        if (p.LongPaths == true && !tweaks.Contains("EnableLongPaths"))
            tweaks.Add("EnableLongPaths");
        else if (p.LongPaths == false)
            tweaks.Remove("EnableLongPaths");
        if (p.PowerShellExecutionPolicy is not null && !tweaks.Contains("AllowPowerShellScripts"))
            tweaks.Add("AllowPowerShellScripts");

        var timeouts = p.PowerTimeouts;
        return s with
        {
            Tweaks = tweaks,
            PowerPlan = p.PowerPlan switch
            {
                PowerPlan.Balanced => UnattendPowerPlan.Balanced,
                PowerPlan.HighPerformance => UnattendPowerPlan.HighPerformance,
                PowerPlan.PowerSaver => UnattendPowerPlan.PowerSaver,
                _ => s.PowerPlan,
            },
            PowerTimeouts = timeouts is null ? s.PowerTimeouts : new()
            {
                DisplayOnAc = timeouts.DisplayOnAc,
                DisplayOnBattery = timeouts.DisplayOnBattery,
                SleepOnAc = timeouts.SleepOnAc,
                SleepOnBattery = timeouts.SleepOnBattery,
            },
            Dns = p.Dns?.Preset switch
            {
                null => s.Dns,
                DnsPreset.Cloudflare => new() { Preset = UnattendDnsPreset.Cloudflare },
                DnsPreset.Google => new() { Preset = UnattendDnsPreset.Google },
                DnsPreset.Quad9 => new() { Preset = UnattendDnsPreset.Quad9 },
                DnsPreset.Custom => new() { Preset = UnattendDnsPreset.Custom, Primary = p.Dns.Primary ?? "", Secondary = p.Dns.Secondary ?? "" },
                _ => new(),
            },
            AutomaticTime = p.Clock?.AutomaticTime ?? s.AutomaticTime,
            AutomaticTimeZone = p.Clock?.AutomaticTimeZone ?? s.AutomaticTimeZone,
            Oem = p.Oem is not { } oem ? s.Oem : new()
            {
                Manufacturer = oem.Manufacturer ?? "",
                Model = oem.Model ?? "",
                SupportUrl = oem.SupportUrl ?? "",
                SupportPhone = oem.SupportPhone ?? "",
            },
            EnvironmentVariables = p.EnvironmentVariables is { Count: > 0 } variables
                ? [.. variables.Select(v => new UnattendEnvironmentVariable(v.Name ?? "", v.Value ?? "", v.Scope == EnvironmentScope.Machine))]
                : s.EnvironmentVariables,
            FileAssociations = p.FileAssociations is { Count: > 0 } associations
                ? [.. associations.Select(a => new UnattendFileAssociation(a.Extension ?? "", a.ProgId ?? "", a.ApplicationName ?? ""))]
                : s.FileAssociations,
            NetworkDrives = p.NetworkDrives is { Count: > 0 } drives
                ? [.. drives.Select(d => new UnattendNetworkDrive(d.Letter ?? "", d.Path ?? "", d.Label ?? ""))]
                : s.NetworkDrives,
            Terminal = p.Terminal is not { } terminal ? s.Terminal : new()
            {
                DefaultProfile = terminal.DefaultProfile ?? "",
                ColorScheme = terminal.ColorScheme ?? "",
                FontFace = terminal.FontFace ?? "",
                FontSize = terminal.FontSize,
            },
        };
    }
}
