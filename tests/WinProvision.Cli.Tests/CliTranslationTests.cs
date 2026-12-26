using WinProvision.Cli.Output;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class CliTranslationTests
{
    [Fact]
    public void UnattendPresetsAndSummariesHaveBrazilianPortugueseText()
    {
        foreach (var preset in UnattendPresets.All)
        {
            Assert.NotEqual(preset.Description, CliTranslations.Text(preset.Description));
            foreach (var line in UnattendPlanSummary.Describe(preset.Create()))
            {
                if (line.Template.Any(char.IsLetter) && line.Template != "{0} • {1} • {2}")
                    Assert.NotEqual(line.ToString(), CliTranslations.Text(line));
            }
        }
    }

    [Theory]
    [InlineData("present", "presente")]
    [InlineData("absent", "ausente")]
    [InlineData("logged-in", "conectado")]
    public void InternalStatesAreShownInPortuguese(string status, string expected) =>
        Assert.Equal(expected, CliConsoleRenderer.HumanStatus(status));
}
