using System.Text.RegularExpressions;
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
    // pedido, instalação existente, feature detectada, atalho no disco, padrão de instalação nova, esperado
    [InlineData(null, true, null, true, false, true)]   // atualização silenciosa mantém o atalho
    [InlineData(null, true, null, false, true, false)]  // atualização interativa não recria o que foi apagado
    [InlineData(null, true, false, true, true, false)]  // a feature detectada vale mais que o arquivo
    [InlineData(null, false, null, false, true, true)]
    [InlineData(null, false, null, true, false, false)]
    [InlineData(false, true, true, true, true, false)]
    public void AtalhoRespeitaPedidoEstadoAtualEPadrao(
        bool? requested, bool existing, bool? feature, bool onDisk, bool newDefault, bool expected) =>
        Assert.Equal(expected, SetupLogic.ResolveDesktopShortcut(requested, existing, feature, onDisk, newDefault));

    [Theory]
    [InlineData(0, false, 1602)]
    [InlineData(0, true, 0)]
    [InlineData(1603, true, 1603)]
    [InlineData(1638, false, 1638)]
    public void FecharSemOperacaoRetornaCancelamento(int exitCode, bool started, int expected) =>
        Assert.Equal(expected, SetupLogic.ResolveExitCode(exitCode, started));

    [Theory]
    [InlineData(false, false, true)]   // principal sem atalho
    [InlineData(false, true, true)]    // principal com atalho: nunca só o atalho
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void FeaturePrincipalSempreAcompanhaAInstalacao(bool shortcutFeature, bool wanted, bool expected) =>
        Assert.Equal(expected, SetupLogic.IncludesFeature(shortcutFeature, wanted));

    [Theory]
    [InlineData(true, "/qn")]
    [InlineData(false, "/passive")]
    public void DesinstalacaoChamaOWindowsInstaller(bool silent, string ui) =>
        Assert.Equal(["/x", "{ABC}", ui, "/norestart"], SetupLogic.UninstallArguments("{ABC}", silent));

    [Fact]
    public void UpgradeCodeDoSetupEOMesmoDoMsi()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "WinProvision.Next.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        string Read(params string[] path) => File.ReadAllText(Path.Combine([folder, "installer", .. path]));
        var code = Regex.Match(Read("WinProvision.Installer", "Package.wxs"), "UpgradeCode=\"([^\"]+)\"").Groups[1].Value;

        Assert.Contains($"\"{{{code}}}\"", Read("WinProvision.Setup.Ui", "WinProvisionBootstrapperApplication.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(100, 0, 20)]
    [InlineData(100, 50, 60)]
    [InlineData(100, 100, 99)]
    public void ProgressoNuncaChegaA100AntesDoFim(int cache, int execute, int expected) =>
        Assert.Equal(expected, SetupLogic.CombineProgress(cache, execute));
}
