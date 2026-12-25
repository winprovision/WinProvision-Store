using WinProvision.Providers.WinProvisionCatalog.Catalog;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class CatalogSequenceStoreTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wp-seq-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
            Directory.Delete(_temp, recursive: true);
    }

    [Fact]
    public void RejectsNegativeAndLowerSequencesAcceptsEqualAndHigher()
    {
        var store = new CatalogSequenceStore(_temp);
        Assert.Null(store.GetAcceptedSequence());
        Assert.False(store.IsAcceptable(-1));
        Assert.False(store.TryAccept(-5));

        var t0 = new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero);
        Assert.True(store.TryAccept(10, t0));
        Assert.Equal(10, store.GetAcceptedSequence());

        Assert.False(store.IsAcceptable(9));
        Assert.False(store.TryAccept(9, t0));
        Assert.Equal(10, store.GetAcceptedSequence());

        Assert.True(store.IsAcceptable(10));
        Assert.True(store.TryAccept(10, t0));
        Assert.Equal(10, store.GetAcceptedSequence());

        Assert.True(store.IsAcceptable(15));
        Assert.True(store.TryAccept(15, t0.AddMinutes(5)));
        Assert.Equal(15, store.GetAcceptedSequence());
    }

    [Fact]
    public void PersistsAcceptedSequenceAcrossReopenAndCleansTempFiles()
    {
        var t0 = new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);
        var first = new CatalogSequenceStore(_temp);
        Assert.True(first.TryAccept(42, t0));

        var reopened = new CatalogSequenceStore(_temp);
        Assert.Equal(42, reopened.GetAcceptedSequence());
        Assert.False(reopened.TryAccept(41));

        string[] leftoverTmp = Directory.GetFiles(_temp, "sequence.tmp-*");
        Assert.Empty(leftoverTmp);
    }

    [Fact]
    public void RecoversFromCorruptedSequenceFile()
    {
        Directory.CreateDirectory(_temp);
        File.WriteAllText(Path.Combine(_temp, "sequence.json"), "{ invalid json");

        var store = new CatalogSequenceStore(_temp);
        Assert.Null(store.GetAcceptedSequence());
        Assert.True(store.IsAcceptable(0));
        Assert.True(store.TryAccept(3));
        Assert.Equal(3, store.GetAcceptedSequence());
    }

    [Fact]
    public void IgnoresPreExistingStaleTempFileWithoutCorruptingState()
    {
        Directory.CreateDirectory(_temp);
        string staleTemp = Path.Combine(_temp, "sequence.tmp-old-crash");
        File.WriteAllText(staleTemp, """{"Sequence":999}""");

        var store = new CatalogSequenceStore(_temp);
        Assert.Null(store.GetAcceptedSequence());
        Assert.True(store.TryAccept(7));
        Assert.Equal(7, store.GetAcceptedSequence());
        // Comportamento atual: CatalogSequenceStore remove apenas o próprio arquivo temporário, não sobras antigas.
        Assert.True(File.Exists(staleTemp));
        Assert.Single(Directory.GetFiles(_temp, "sequence.tmp-*"));
    }

    [Fact]
    public async Task HandlesConcurrentCallsKeepingHighestSequence()
    {
        var store = new CatalogSequenceStore(_temp);
        var tasks = Enumerable.Range(0, 64)
            .Select(i => Task.Run(() => store.TryAccept(i)))
            .ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(63, store.GetAcceptedSequence());
        Assert.Empty(Directory.GetFiles(_temp, "sequence.tmp-*"));
    }
}
