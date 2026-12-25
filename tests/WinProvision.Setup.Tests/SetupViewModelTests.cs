using WinProvision.Setup.Ui;
using Xunit;

namespace WinProvision.Setup.Tests;

public sealed class SetupViewModelTests
{
    private static SetupViewModel Create(List<SetupOperation>? started = null) => new(
        SetupText.PtBr, "2.0.0", "C:\\Padrao", op => started?.Add(op), () => { }, () => { }, () => Task.FromResult<string?>(null));

    [Theory]
    [InlineData(false, false, SetupOperation.Install, SetupStage.Welcome)]
    [InlineData(true, false, SetupOperation.Repair, SetupStage.Maintenance)]
    [InlineData(true, true, SetupOperation.Upgrade, SetupStage.Welcome)]
    public void DeteccaoEscolheATela(bool installed, bool upgrade, SetupOperation operation, SetupStage stage)
    {
        var viewModel = Create();

        viewModel.SetDetected(installed, upgrade);

        Assert.Equal(operation, viewModel.PendingOperation);
        Assert.Equal(stage, viewModel.Stage);
    }

    [Fact]
    public void BotaoPrincipalIniciaAOperacaoDetectada()
    {
        var started = new List<SetupOperation>();
        var viewModel = Create(started);
        viewModel.SetDetected(true, true);

        viewModel.InstallCommand.Execute(null);

        Assert.Equal([SetupOperation.Upgrade], started);
    }
}
