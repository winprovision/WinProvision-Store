using System.Diagnostics;
using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Ipc;
using WinProvision.Gui.Features.Setup;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class SetupScreenViewModelTests
{
    private static CollectionPlanItem Item(string provider, string id, string group = AppCollectionGroup.Programs) =>
        new($"{provider}|{id}", id, group, provider, id, "1.0");

    private static SetupScreenViewModel Started()
    {
        var model = new SetupScreenViewModel();
        model.Handle(new(CollectionProgressChannel.Plan, Name: "Estação", LogPath: "x.log", Retry: ["collection", "apply"], Items:
        [
            Item("office", "office.xml"),
            Item("settings", "theme", AppCollectionGroup.Settings),
            Item("winget", "A"),
            Item("winget", "B"),
        ]));
        return model;
    }

    private static void Finish(SetupScreenViewModel model, string key, string status, bool reboot = false) =>
        model.Handle(new(CollectionProgressChannel.Item, key, key, status, status == AppCollectionItemStatus.Failed ? "sem espaço" : null,
            Group: key.StartsWith("settings", StringComparison.Ordinal) ? AppCollectionGroup.Settings : AppCollectionGroup.Programs,
            Reboot: reboot ? true : null));

    private static void Work(SetupScreenViewModel model, string key, string group = AppCollectionGroup.Programs) =>
        model.Handle(new(CollectionProgressChannel.Working, key, key, Group: group));

    private static SetupStep Step(SetupScreenViewModel model, string id) => model.Steps.Single(s => s.Id == id);

    [Fact]
    public void ShowsTheStepsWithItemsAndTheItemInProgress()
    {
        var model = Started();
        Work(model, "settings|theme", AppCollectionGroup.Settings);
        Finish(model, "settings|theme", AppCollectionItemStatus.Installed);
        Work(model, "winget|A");
        model.Handle(new(CollectionProgressChannel.Progress, "winget|A", Percentage: 64));

        Assert.False(Step(model, AppCollectionGroup.Preparation).IsVisible);
        Assert.True(Step(model, AppCollectionGroup.Settings).IsDone);
        Assert.True(Step(model, AppCollectionGroup.Programs).IsRunning);
        Assert.True(Step(model, "summary").IsWaiting);
        Assert.Equal((1, 4), (model.Completed, model.Total));
        // O Office fica por último, mesmo vindo primeiro na lista.
        Assert.Equal(["winget|A", "winget|B", "office|office.xml"], model.Cards.Select(c => c.Key));
        Assert.Equal((true, 64), (model.Current!.HasPercentage, model.Current.BarValue));

        model.Handle(new(CollectionProgressChannel.Retrying, "winget|A", Attempt: 2));
        Assert.True(model.Current!.IsRetrying);
        Assert.Contains("2", model.Current.Subtitle, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutInternetTheItemWaitsWithoutPercentage()
    {
        var model = Started();
        Work(model, "winget|A");
        model.Handle(new(CollectionProgressChannel.Progress, "winget|A", Percentage: 10));

        model.Handle(new(CollectionProgressChannel.Working, Group: AppCollectionGroup.Programs, WaitingForNetwork: true));

        Assert.True(model.IsOffline);
        var item = model.Cards[0];
        Assert.Equal((true, false), (item.IsWaiting, item.HasPercentage));
        Assert.True(Step(model, AppCollectionGroup.Programs).IsRunning);

        model.Handle(new(CollectionProgressChannel.Online));
        Assert.False(model.IsOffline);
        Work(model, "winget|A");
        Assert.True(model.Cards[0].IsRunning);
    }

    /// <summary>A ordem da CLI: a espera chega antes do primeiro item dos programas.</summary>
    [Fact]
    public void WaitingForTheNetworkAlreadyShowsThePrograms()
    {
        var model = Started();
        Work(model, "settings|theme", AppCollectionGroup.Settings);
        Finish(model, "settings|theme", AppCollectionItemStatus.Installed);

        model.Handle(new(CollectionProgressChannel.Working, Group: AppCollectionGroup.Programs, WaitingForNetwork: true));

        Assert.True(Step(model, AppCollectionGroup.Programs).IsRunning);
        Assert.False(model.IsPreparing);
        Assert.Equal(3, model.Cards.Count);
        Assert.All(model.Cards, card => Assert.True(card.IsWaiting));
    }

    [Fact]
    public void TheLogButtonNeedsTheFile()
    {
        var exists = false;
        var model = new SetupScreenViewModel { LogExists = _ => exists };
        model.Handle(new(CollectionProgressChannel.Administrator, Name: "App", LogPath: "x.log"));
        Assert.False(model.CanViewLog);

        exists = true;

        Assert.True(model.CanViewLog);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    public async Task ACliThatExitsWithoutAChannelDoesNotHoldTheScreen(int waitBeforeWatching)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit 1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var process = Process.Start(start)!;
        await Task.Delay(waitBeforeWatching);

        var token = SetupScreenSystem.CancelAfterExit(process, TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CollectionProgressChannel
            .ReadAsync(CollectionProgressChannel.NewPipeName(), _ => { }, token, TimeSpan.FromMinutes(5))
            .WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task ANewScreenClosesTheOlderOneAndNotItself()
    {
        var prefix = $@"Local\wp-test-{Guid.NewGuid():N}";
        var older = new TaskCompletionSource();
        var newer = new TaskCompletionSource();

        using var first = SetupScreenSystem.ReplaceOlderScreens(prefix, 1, [1], older.SetResult);
        using var second = SetupScreenSystem.ReplaceOlderScreens(prefix, 2, [1, 2], newer.SetResult);

        await older.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(200);
        Assert.False(newer.Task.IsCompleted);
    }

    /// <summary>A espera acabou sem a internet voltar: o ZIP offline instala assim mesmo.</summary>
    [Fact]
    public void AnItemThatStartsEndsTheOfflineNotice()
    {
        var model = Started();
        model.Handle(new(CollectionProgressChannel.Working, Group: AppCollectionGroup.Programs, WaitingForNetwork: true));

        Work(model, "winget|A");

        Assert.Equal((false, true), (model.IsOffline, model.Current!.IsRunning));
    }

    [Fact]
    public void CheckingTheOfflinePackageKeepsTheScreenMoving()
    {
        var model = new SetupScreenViewModel();
        model.Handle(new(CollectionProgressChannel.Plan, Items: [Item("settings", "theme", AppCollectionGroup.Settings)]));
        Finish(model, "settings|theme", AppCollectionItemStatus.Installed);

        model.Handle(new(CollectionProgressChannel.Working, CollectionProgressChannel.OfflineCheckKey, "Conferindo",
            Group: AppCollectionGroup.Programs));

        Assert.Equal((true, ""), (model.IsBusy, model.ItemsText));
        Assert.True(Step(model, AppCollectionGroup.Programs).IsRunning);
        Assert.True(Assert.Single(model.Cards).IsRunning);
        model.Handle(new(CollectionProgressChannel.Plan, Items: [Item("installer", "A")]));
        Assert.Equal((false, 2), (model.IsBusy, model.Total));
    }

    [Fact]
    public async Task LeavingWaitsForTheFirstLogonScript()
    {
        var name = $@"Local\wp-test-{Guid.NewGuid():N}";
        var script = new Mutex(false, name);
        var pending = Path.GetTempFileName();
        var wait = SetupScreenSystem.WaitForScriptAsync(name, pending, TimeSpan.FromSeconds(30));
        await Task.Delay(300);
        Assert.False(wait.IsCompleted);

        // O script terminou, mas a limpeza do arquivo de resposta ainda não rodou.
        script.Dispose();
        await Task.Delay(1200);
        Assert.False(wait.IsCompleted);

        File.Delete(pending);

        await wait.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(false, SetupOutcome.Succeeded)]
    [InlineData(true, SetupOutcome.RestartPending)]
    public void SuccessEndsReadyOrAskingToRestart(bool reboot, SetupOutcome outcome)
    {
        var model = Started();
        var restarted = 0;
        model.RestartRequested = () => restarted++;
        foreach (var key in new[] { "settings|theme", "winget|A", "winget|B", "office|office.xml" })
            Finish(model, key, AppCollectionItemStatus.Installed, reboot && key == "winget|B");

        model.Handle(new(CollectionProgressChannel.Done, Reboot: reboot ? true : null));

        Assert.Equal(outcome, model.Outcome);
        Assert.True(Step(model, "summary").IsDone);
        Assert.Equal((reboot, !reboot, false), (model.CanRestart, model.CanConclude, model.CanRetry));
        Assert.Equal(0, restarted);
    }

    [Fact]
    public void FailuresAreListedAndTryingAgainKeepsThePendingRestart()
    {
        var model = Started();
        IReadOnlyList<string>? retried = null;
        model.RetryRequested = arguments => retried = arguments;
        Finish(model, "settings|theme", AppCollectionItemStatus.Installed, reboot: true);
        Finish(model, "winget|A", AppCollectionItemStatus.Failed);

        // O que não foi informado (etapa pulada em silêncio) não conta como concluído.
        model.Handle(new(CollectionProgressChannel.Done, Resume: true));

        Assert.Equal(SetupOutcome.Failed, model.Outcome);
        Assert.Equal((1, 2), (model.Completed, model.Total));
        Assert.Equal("sem espaço", Assert.Single(model.Failures).Subtitle);
        Assert.True(Step(model, AppCollectionGroup.Programs).IsFailed);
        Assert.Equal((true, true), (model.CanRetry, model.CanRestart));

        model.RetryCommand.Execute(null);
        Assert.Equal(["collection", "apply"], retried!);
        model.BeginRetry();
        Assert.Equal((SetupOutcome.Running, 0), (model.Outcome, model.Total));
        model.Handle(new(CollectionProgressChannel.Done));
        Assert.Equal(SetupOutcome.RestartPending, model.Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStandardAccountOnlyOffersToSignOut(bool armed)
    {
        var model = new SetupScreenViewModel();

        model.Handle(new(CollectionProgressChannel.Administrator, Name: @"C:\WinProvision\App", Resume: armed));
        model.Disconnected();

        Assert.Equal(SetupOutcome.NotAdministrator, model.Outcome);
        Assert.False(model.IsMain);
        Assert.Equal(!armed, model.AdministratorText.Contains(@"C:\WinProvision\App", StringComparison.Ordinal));
    }

    [Fact]
    public void AClosedChannelWithoutTheEndMeansItStopped()
    {
        var model = Started();
        Work(model, "winget|A");

        model.Disconnected();

        Assert.Equal(SetupOutcome.Stopped, model.Outcome);
        Assert.True(model.CanRetry);
    }
}
