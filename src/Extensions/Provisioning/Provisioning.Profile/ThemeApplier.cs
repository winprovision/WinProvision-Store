using System.Globalization;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Storage;

namespace WinProvision.Providers.Provisioning.Profile;

/// <summary>Tema do usuário atual. <c>SystemDefault</c> e campos ausentes não são tocados.</summary>
public sealed class ThemeApplier(IRegistryService registry, IDesktopShell desktop)
{
    public const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string AccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    public const string DwmKey = @"Software\Microsoft\Windows\DWM";

    public OperationResult Apply(ThemeSection theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return RegistryWrites.Guard("Tema", () =>
        {
            SetMode("AppsUseLightTheme", theme.AppsMode);
            SetMode("SystemUsesLightTheme", theme.SystemMode);
            if (theme.EnableTransparency is { } transparency)
                registry.SetDWord(RegistryWrites.Hive, PersonalizeKey, "EnableTransparency", transparency ? 1 : 0);

            if (theme.AccentColorHex is { } hex)
            {
                var rgb = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                // O Windows grava a cor de destaque como ABGR e a colorização como ARGB.
                var abgr = unchecked((int)0xFF000000) | ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
                registry.SetDWord(RegistryWrites.Hive, AccentKey, "AccentColorMenu", abgr);
                registry.SetDWord(RegistryWrites.Hive, DwmKey, "AccentColor", abgr);
                registry.SetDWord(RegistryWrites.Hive, DwmKey, "ColorizationColor", unchecked((int)0xC4000000) | rgb);
            }

            desktop.NotifyThemeChanged();
            return OperationResult.Ok();
        });
    }

    private void SetMode(string name, ThemeMode mode)
    {
        if (mode != ThemeMode.SystemDefault)
            registry.SetDWord(RegistryWrites.Hive, PersonalizeKey, name, mode == ThemeMode.Light ? 1 : 0);
    }
}
