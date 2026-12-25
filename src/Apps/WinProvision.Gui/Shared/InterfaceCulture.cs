using System.Globalization;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Shared;

/// <summary>
/// Formatos de data e número do idioma da interface. O aplicativo roda com InvariantGlobalization, em que
/// <see cref="CultureInfo.GetCultureInfo(string)"/> lança exceção para qualquer idioma; por isso os formatos
/// são montados sobre uma cópia da cultura invariante.
/// </summary>
public static class InterfaceCulture
{
    private static readonly CultureInfo Portuguese = Create("dd/MM/yyyy", "HH:mm", ",", ".");
    private static readonly CultureInfo English = Create("M/d/yyyy", "h:mm tt", ".", ",");

    /// <summary>Formatos do idioma em uso na interface.</summary>
    public static CultureInfo Current => For(Localizer.Current.Locale);

    public static CultureInfo For(string locale) =>
        locale.StartsWith("pt", StringComparison.OrdinalIgnoreCase) ? Portuguese : English;

    private static CultureInfo Create(string date, string time, string decimalSeparator, string groupSeparator)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.ShortDatePattern = date;
        culture.DateTimeFormat.ShortTimePattern = time;
        culture.NumberFormat.NumberDecimalSeparator = decimalSeparator;
        culture.NumberFormat.NumberGroupSeparator = groupSeparator;
        return CultureInfo.ReadOnly(culture);
    }
}
