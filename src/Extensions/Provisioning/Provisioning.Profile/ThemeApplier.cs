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
            foreach (var (key, name, value) in Values(theme))
                registry.SetDWord(RegistryWrites.Hive, key, name, value);

            desktop.NotifyThemeChanged();
            return OperationResult.Ok();
        });
    }

    /// <summary>Valores do registro do usuário que o tema define.</summary>
    internal static IReadOnlyList<(string Key, string Name, int Value)> Values(ThemeSection theme)
    {
        var values = new List<(string, string, int)>();
        SetMode("AppsUseLightTheme", theme.AppsMode);
        SetMode("SystemUsesLightTheme", theme.SystemMode);
        if (theme.EnableTransparency is { } transparency)
            values.Add((PersonalizeKey, "EnableTransparency", transparency ? 1 : 0));

        if (theme.AccentColorHex is { } hex)
        {
            var rgb = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            // O Windows grava a cor de destaque como ABGR e a colorização como ARGB.
            var abgr = unchecked((int)0xFF000000) | ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
            values.Add((AccentKey, "AccentColorMenu", abgr));
            values.Add((DwmKey, "AccentColor", abgr));
            values.Add((DwmKey, "ColorizationColor", unchecked((int)0xC4000000) | rgb));
        }

        return values;

        void SetMode(string name, ThemeMode mode)
        {
            if (mode != ThemeMode.SystemDefault)
                values.Add((PersonalizeKey, name, mode == ThemeMode.Light ? 1 : 0));
        }
    }
}
