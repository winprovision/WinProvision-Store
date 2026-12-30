using WinProvision.Contracts.Provisioning;
using WinProvision.Core.Ipc;
using WinProvision.Gui.Features.Bundles;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class CollectionProgressViewModelTests
{
    [Fact]
    public void RowsAreUpdatedByKeyAndTheSummaryCountsThem()
    {
        var model = new CollectionProgressViewModel();

        model.Handle(new(CollectionProgressChannel.Item, "winget|a", "Programa A", AppCollectionItemStatus.Installed));
        model.Handle(new(CollectionProgressChannel.Item, "winget|a", "a", AppCollectionItemStatus.Installed));
        model.Handle(new(CollectionProgressChannel.Item, "winget|b", "Programa B", AppCollectionItemStatus.Failed, "sem rede"));
        model.Handle(new(CollectionProgressChannel.Done, Resume: true));
        model.Disconnected();

        Assert.Equal(["Programa A", "Programa B"], model.Items.Select(item => item.Name));
        Assert.Equal([null, "sem rede"], model.Items.Select(item => item.Detail));
        Assert.False(model.IsRunning);
        Assert.Contains("1", model.Current, StringComparison.Ordinal);
    }

    [Fact]
    public void ClosedChannelWithoutTheEndMeansInterrupted()
    {
        var model = new CollectionProgressViewModel();
        var preparing = model.Current;

        model.Disconnected();

        Assert.False(model.IsRunning);
        Assert.NotEqual(preparing, model.Current);
    }
}
