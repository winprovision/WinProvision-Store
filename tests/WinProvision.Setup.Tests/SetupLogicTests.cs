using WinProvision.Setup.Ui;
using Xunit;

namespace WinProvision.Setup.Tests;

public sealed class SetupLogicTests
{
    [Theory]
    [InlineData("1", true)]
    [InlineData(" Yes ", true)]
    [InlineData("TRUE", true)]
    [InlineData("0", false)]
    [InlineData("no", false)]
    [InlineData("False", false)]
    [InlineData("talvez", null)]
    [InlineData("", null)]
    public void ParseFlagAceitaAsFormasDocumentadas(string value, bool? expected) =>
        Assert.Equal(expected, SetupLogic.ParseFlag(value));

    [Fact]
    public void ArgumentosDaLinhaDeComandoSobrescrevemAsOpcoes()
    {
        var overrides = new CommandLineOverrides();

        overrides.ApplyArgument("/InstallFolder=\"D:\\Apps\\WinProvision Store\"");
        overrides.ApplyArgument("addtopath=0");
        overrides.ApplyArgument("--DesktopShortcut=1");

        Assert.Equal("D:\\Apps\\WinProvision Store", overrides.InstallFolder);
        Assert.False(overrides.AddToPath);
        Assert.True(overrides.DesktopShortcut);
    }

    [Fact]
    public void ValorInvalidoOuArgumentoSemValorNaoAlteraNada()
    {
        var overrides = new CommandLineOverrides();
        overrides.Apply("AddToPath", "0");

        overrides.Apply("AddToPath", "talvez");
        overrides.ApplyArgument("/quiet");
        overrides.Apply("InstallFolder", "  ");

        Assert.False(overrides.AddToPath);
        Assert.Null(overrides.InstallFolder);
        Assert.Null(overrides.DesktopShortcut);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(100, 0, 20)]
    [InlineData(100, 50, 60)]
    [InlineData(100, 100, 99)]
    public void ProgressoNuncaChegaA100AntesDoFim(int cache, int execute, int expected) =>
        Assert.Equal(expected, SetupLogic.CombineProgress(cache, execute));
}
