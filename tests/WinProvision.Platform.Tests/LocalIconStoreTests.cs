using WinProvision.Platform.Icons;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class LocalIconStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wp-local-icons-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void StorePng_e_TryGetPath_resolvem_por_nome_id_e_provedor()
    {
        var store = CreateStore();
        var png = LocalIconNormalizer.EncodePng(CreateSolidRgba(4, 4, 255, 0, 0, 255), 4, 4);

        Assert.True(store.StorePng(["name:Google Chrome", "id:Google.Chrome", "winget:Google.Chrome"], png));
        store.MarkCollectedAndSave();

        Assert.NotNull(store.TryGetPath("winget", "Google.Chrome", "winget"));
        Assert.NotNull(store.TryGetPath("winget", "Outro.Id", "winget", displayName: "Google Chrome"));
        Assert.NotNull(store.TryGetPath("chocolatey", "google-chrome", null, displayName: "google chrome"));
        Assert.Null(store.TryGetPath("winget", "Inexistente.App", "winget", displayName: "Inexistente"));
    }

    [Fact]
    public void IsDue_respeita_intervalo_periodico()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var store = CreateStore(clock: clock);

        Assert.True(store.IsDue(TimeSpan.FromDays(7)));

        store.MarkCollectedAndSave();
        Assert.False(store.IsDue(TimeSpan.FromDays(7)));

        clock.Advance(TimeSpan.FromDays(6));
        Assert.False(store.IsDue(TimeSpan.FromDays(7)));

        clock.Advance(TimeSpan.FromDays(1));
        Assert.True(store.IsDue(TimeSpan.FromDays(7)));
    }

    [Fact]
    public void StorePng_deduplica_conteudo_identico_e_respeita_teto_de_disco()
    {
        var pngA = LocalIconNormalizer.EncodePng(CreateSolidRgba(8, 8, 10, 20, 30, 255), 8, 8);
        var pngB = LocalIconNormalizer.EncodePng(CreateSolidRgba(8, 8, 200, 100, 50, 255), 8, 8);
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var cap = Math.Max(pngA.Length, pngB.Length) + 16;
        var store = CreateStore(maxBytes: cap, clock: clock);

        Assert.True(store.StorePng(["name:App A"], pngA));
        var sizeAfterA = store.TotalBytes;
        Assert.True(store.StorePng(["name:App A Clone"], pngA));
        Assert.Equal(sizeAfterA, store.TotalBytes);

        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(store.StorePng(["name:App B"], pngB));
        Assert.True(store.TotalBytes <= cap);
        Assert.Null(store.TryGetPath("winget", "x", "winget", displayName: "App A"));
        Assert.NotNull(store.TryGetPath("winget", "x", "winget", displayName: "App B"));
    }

    [Fact]
    public void Clear_remove_arquivos_e_reseta_intervalo()
    {
        var store = CreateStore();
        var png = LocalIconNormalizer.EncodePng(CreateSolidRgba(4, 4, 0, 128, 255, 255), 4, 4);
        Assert.True(store.StorePng(["name:Teste"], png));
        store.MarkCollectedAndSave();

        Assert.False(store.IsDue(TimeSpan.FromDays(7)));
        var freed = store.Clear();

        Assert.True(freed > 0);
        Assert.Equal(0, store.TotalBytes);
        Assert.Equal(0, store.EntryCount);
        Assert.True(store.IsDue(TimeSpan.FromDays(7)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private LocalIconStore CreateStore(long maxBytes = LocalIconStore.DefaultMaxBytes, TimeProvider? clock = null) =>
        new(Path.Combine(_root, "local-icons"), Path.Combine(_root, "Cache", "local-icons-index.json"), maxBytes, clock);

    private static byte[] CreateSolidRgba(int w, int h, byte r, byte g, byte b, byte a)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            data[i * 4] = r;
            data[i * 4 + 1] = g;
            data[i * 4 + 2] = b;
            data[i * 4 + 3] = a;
        }
        return data;
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
