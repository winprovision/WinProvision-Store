using System.Globalization;
using System.Text.RegularExpressions;
using WinProvision.Setup.Ui;
using Xunit;

namespace WinProvision.Setup.Tests;

public sealed class SetupTextTests
{
    [Fact]
    public void TodoTextoExisteNosDoisIdiomas()
    {
        foreach (var property in typeof(SetupText).GetProperties().Where(p => p.PropertyType == typeof(string)))
        {
            var portuguese = (string)property.GetValue(SetupText.PtBr)!;
            var english = (string)property.GetValue(SetupText.En)!;

            Assert.False(string.IsNullOrWhiteSpace(portuguese), property.Name);
            Assert.False(string.IsNullOrWhiteSpace(english), property.Name);
            Assert.NotEqual(portuguese, english);
        }
    }

    [Theory]
    [InlineData("pt-BR", true)]
    [InlineData("pt-PT", true)]
    [InlineData("en-US", false)]
    [InlineData("de-DE", false)]
    public void IdiomaSegueOWindows(string culture, bool portuguese) =>
        Assert.Same(portuguese ? SetupText.PtBr : SetupText.En, SetupText.For(CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void JanelaNaoTemTextoFixo()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "WinProvision.Next.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        var xaml = File.ReadAllText(Path.Combine(folder, "installer", "WinProvision.Setup.Ui", "MainWindow.axaml"));
        var fixedTexts = Regex.Matches(xaml, "\\s(?:Text|Content|Title|ToolTip\\.Tip)=\"([^{\"][^\"]*)\"")
            .Select(match => match.Groups[1].Value)
            .Where(value => value is not ("!" or "WinProvision Store"));

        Assert.Empty(fixedTexts);
    }
}
