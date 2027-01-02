using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>
/// Quantos itens de cada seção do perfil diferem de "Não alterar" ou do padrão. Cada linha da tela conta um;
/// nas listas (aplicativos, ajustes, variáveis, associações, unidades) cada item conta um.
/// </summary>
public sealed record ProfileChanges(
    int SystemDevelopment, int Computer, int WindowsSettings, int SystemAdvanced,
    int Theme, int Wallpaper, int LockScreen, int Taskbar, int Explorer, int AppearanceAdvanced,
    bool HasComputerName)
{
    /// <summary>O nome do computador é editado na aba Windows, mas o perfil também o aplica.</summary>
    public int System => SystemDevelopment + Computer + WindowsSettings + SystemAdvanced + (HasComputerName ? 1 : 0);

    public int Personalization => Theme + Wallpaper + LockScreen + Taskbar + Explorer + AppearanceAdvanced;

    public int Total => System + Personalization;

    public string SystemDevelopmentText => ChangeText.Of(SystemDevelopment);
    public string ComputerText => ChangeText.Of(Computer);
    public string WindowsSettingsText => ChangeText.Of(WindowsSettings);
    public string SystemAdvancedText => ChangeText.Of(SystemAdvanced);
    public string ThemeText => ChangeText.Of(Theme);
    public string WallpaperText => ChangeText.Of(Wallpaper);
    public string LockScreenText => ChangeText.Of(LockScreen);
    public string TaskbarText => ChangeText.Of(Taskbar);
    public bool HasTaskbarChanges => Taskbar > 0;
    public string ExplorerText => ChangeText.Of(Explorer);
    public string AppearanceAdvancedText => ChangeText.Of(AppearanceAdvanced);

    public static ProfileChanges Count(ProvisioningProfile profile)
    {
        var system = profile.System;
        var look = profile.Appearance;
        var theme = look.Theme;
        var wall = look.Wallpaper;
        var bar = look.Taskbar;
        var explorer = system.Explorer;
        var timeouts = system.PowerTimeouts;
        var keyboard = system.Keyboard;
        var terminal = system.Terminal;
        var images = wall is { Mode: not WallpaperMode.None };
        var slideshow = wall?.Mode == WallpaperMode.Slideshow;

        return new(
            SystemDevelopment: Set(system.LongPaths, system.PowerShellExecutionPolicy, system.PowerPlan, system.Dns),
            Computer: Set(timeouts?.DisplayOnAc, timeouts?.DisplayOnBattery, timeouts?.SleepOnAc, timeouts?.SleepOnBattery,
                system.Clock?.AutomaticTime, system.Clock?.AutomaticTimeZone, system.Oem),
            WindowsSettings: (system.Tweaks?.Count ?? 0) + (system.RemovedApps?.Count ?? 0),
            SystemAdvanced: Set(keyboard?.NumLock, keyboard?.CapsLock, keyboard?.ScrollLock, keyboard?.StickyKeys,
                    terminal?.DefaultProfile, terminal?.ColorScheme, terminal?.FontFace, terminal?.FontSize)
                + (system.DisableCoreIsolation == true ? 1 : 0)
                + (system.EnvironmentVariables?.Count ?? 0) + (system.FileAssociations?.Count ?? 0) + (system.NetworkDrives?.Count ?? 0),
            Theme: (theme is { AppsMode: not ThemeMode.SystemDefault } or { SystemMode: not ThemeMode.SystemDefault } ? 1 : 0)
                + Set(theme?.AccentColorHex, theme?.EnableTransparency),
            Wallpaper: (images ? 1 : 0)
                + (images && wall!.Fit != WallpaperFit.Fill ? 1 : 0)
                + (slideshow ? 1 : 0)
                + (slideshow && wall!.Shuffle ? 1 : 0)
                + (slideshow && wall!.SlideshowIntervalMinutes != WallpaperSection.DefaultIntervalMinutes ? 1 : 0)
                + (wall?.LockChanges == true ? 1 : 0),
            LockScreen: Set(look.LockScreen?.Image) + (look.LockScreen?.DisableTips == true ? 1 : 0),
            Taskbar: Set(bar?.Alignment, bar?.ShowWidgets, bar?.AutoHide),
            Explorer: Set(explorer?.ShowFileExtensions, explorer?.ShowHiddenFiles, explorer?.OpenExplorerToThisPc),
            AppearanceAdvanced: Set(bar?.Search, bar?.ShowTaskView, bar?.ShowClockSeconds, bar?.ShowEndTask,
                    explorer?.ShowProtectedFiles, look.StartMenu?.RemovePins, look.StartMenu?.Folders, look.DesktopIcons, look.VisualEffects)
                + (system.DisableBingResults == true ? 1 : 0),
            HasComputerName: system.ComputerName is not null);
    }

    private static int Set(params object?[] values) => values.Count(value => value is not null);
}

public static class ChangeText
{
    public static string Of(int count) => string.Format(System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T(count == 1 ? "{0} change" : "{0} changes"), count);
}

/// <summary>O mesmo para o arquivo de resposta: o que difere da predefinição padrão.</summary>
public sealed record UnattendChanges(int Essentials, int Privacy, int Requirements, int Advanced)
{
    public int Total => Essentials + Privacy + Requirements + Advanced;

    public string EssentialsText => ChangeText.Of(Essentials);
    public string PrivacyText => ChangeText.Of(Privacy);
    public string RequirementsText => ChangeText.Of(Requirements);
    public string AdvancedText => ChangeText.Of(Advanced);

    public static UnattendChanges Count(UnattendPlan plan)
    {
        var standard = UnattendPresets.All[0].Create();
        var (g, a, s) = (plan.General, plan.AccountsAndNetwork, plan.System);
        var (dg, da, ds) = (standard.General, standard.AccountsAndNetwork, standard.System);
        var scripts = plan.AppsAndScripts;

        return new(
            Essentials: Differ(
                g.DisplayLanguage != dg.DisplayLanguage,
                !g.Keyboards.SequenceEqual(dg.Keyboards),
                g.TimeZone != dg.TimeZone,
                g.Edition != dg.Edition,
                g.Architecture != dg.Architecture,
                g.ComputerName != dg.ComputerName,
                a.Mode != da.Mode || !a.Accounts.SequenceEqual(da.Accounts) || a.AutoLogon != da.AutoLogon
                    || a.PasswordExpiration != da.PasswordExpiration || a.Lockout != da.Lockout || a.ObscurePasswords != da.ObscurePasswords,
                a.Wifi.Mode != da.Wifi.Mode),
            Privacy: Differ(s.ExpressSettings != ds.ExpressSettings),
            Requirements: Differ(
                g.BypassWindows11Requirements != dg.BypassWindows11Requirements,
                g.BypassNetworkRequirement != dg.BypassNetworkRequirement,
                s.PreventDeviceEncryption != ds.PreventDeviceEncryption,
                g.UseDistributionShare != dg.UseDistributionShare,
                g.HidePowerShellWindows != dg.HidePowerShellWindows,
                plan.OutputOptions.UseNotAutounattendName != standard.OutputOptions.UseNotAutounattendName,
                g.ProductKey != dg.ProductKey),
            Advanced: Differ(s.Disable8Dot3Names != ds.Disable8Dot3Names, s.PagingFile != ds.PagingFile, scripts.RestartExplorer)
                + scripts.Scripts.Count);
    }

    private static int Differ(params bool[] differences) => differences.Count(value => value);
}
