using System.Globalization;
using WinProvision.Contracts.Health;
using WinProvision.Gui.Features.ManagerIntegrity;
using WinProvision.Gui.Shared;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>Regressão: a página de integridade derrubava o aplicativo ao pedir a cultura "pt-br" em modo invariante.</summary>
public sealed class InterfaceCultureTests
{
    [Theory]
    [InlineData("pt-br", "24/12/2026 16:05", "1,5")]
    [InlineData("pt-BR", "24/12/2026 16:05", "1,5")]
    [InlineData("en", "12/24/2026 4:05 PM", "1.5")]
    [InlineData("xx", "12/24/2026 4:05 PM", "1.5")]
    public void For_FormataPeloIdiomaEmModoInvariante(string locale, string date, string number)
    {
        CultureInfo culture = InterfaceCulture.For(locale);

        Assert.Equal(date, new DateTime(2026, 12, 24, 16, 5, 0).ToString("g", culture));
        Assert.Equal(number, 1.5.ToString("0.0", culture));
    }

    [Fact]
    public void ReleaseDateText_SegueOIdiomaDaInterface()
    {
        var date = new DateTimeOffset(new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Local));
        var row = new WinProvision.Gui.Shared.Models.PackageRow(
            new WinProvision.Contracts.Packages.PackageIdentity("winget", "a"), "a", "1.0") { ReleaseDate = date };

        Assert.Equal(date.ToString("d", InterfaceCulture.Current), row.ReleaseDateText);
    }

    [Fact]
    public void ListingLine_ComHistorico_NaoLancaExcecao()
    {
        var listing = new ManagerListingHealth
        {
            LastSuccess = DateTimeOffset.UtcNow,
            LastFailure = DateTimeOffset.UtcNow,
            LastFailureReason = "motivo",
            RecentDurationsMs = [1500],
        };

        Assert.Contains("(motivo)", ManagerIntegrityViewModel.ListingLine(ManagerListingKind.Installed, listing));
    }
}
