using System.Globalization;
using System.Xml.Linq;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class ProvisioningPaletteTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string Source(string file)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "WinProvision.Next.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);

        return Path.Combine(directory.FullName, "src", "Apps", "WinProvision.Gui", "Features", "Provisioning", file);
    }

    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        var palette = XDocument.Load(Source("ProvisioningPalette.axaml"));
        return palette.Descendants()
            .Where(e => e.Name.LocalName == "ResourceDictionary" && e.Attribute(X + "Key") is not null)
            .ToDictionary(
                e => e.Attribute(X + "Key")!.Value,
                e => e.Elements().ToDictionary(b => b.Attribute(X + "Key")!.Value, b => b.Attribute("Color")!.Value));
    }

    private static double Luminance(string color)
    {
        static double Channel(string hex)
        {
            var value = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color[1..3])) + (0.7152 * Channel(color[3..5])) + (0.0722 * Channel(color[5..7]));
    }

    [Fact]
    public void Preview_monitor_has_no_brand_and_the_page_keeps_the_app_background()
    {
        var preview = File.ReadAllText(Source("DesktopPreviewCanvas.axaml"));

        Assert.DoesNotContain("UltraGear", preview, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Width=\"596\" Height=\"335\"", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("PvPageBrush", File.ReadAllText(Source("ProvisioningHubView.axaml")), StringComparison.Ordinal);
    }

    [Fact]
    public void Light_and_dark_define_the_same_keys()
    {
        var variants = Load();

        Assert.Equal(["Dark", "Light"], variants.Keys.Order());
        Assert.Equal(variants["Light"].Keys.Order(), variants["Dark"].Keys.Order());
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Text_on_accent_and_accent_on_card_keep_AA_contrast(string variant)
    {
        var colors = Load()[variant];

        // A superfície é a do app (Mica); usa a cor opaca de referência de cada tema.
        var surface = variant == "Light" ? "#F3F3F3" : "#252525";

        foreach (var (first, second) in new[]
        {
            ("PvOnAccentBrush", colors["PvAccentBrush"]),
            ("PvAccentBrush", surface),
        })
        {
            var a = Luminance(colors[first]);
            var b = Luminance(second);
            var ratio = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            Assert.True(ratio >= 4.5, $"{variant}: {first} sobre {second} = {ratio:F2}");
        }
    }
}
