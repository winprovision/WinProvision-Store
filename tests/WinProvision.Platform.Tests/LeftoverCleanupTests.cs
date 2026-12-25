using WinProvision.Contracts.Operations;
using WinProvision.Platform.Leftovers;
using Xunit;

namespace WinProvision.Platform.Tests;

/// <summary>Oferta das sobras em volta da desinstalação e retomada depois de fechar o aplicativo ou reiniciar.</summary>
public sealed class LeftoverCleanupTests : IDisposable
{
    private static readonly Leftover Folder = new(LeftoverKind.Folder, @"C:\PF\App", true, "Pasta de instalação");
    private static readonly Leftover Data = new(LeftoverKind.Folder, @"C:\Data\App", false, "Pasta de dados com o nome do programa");

    private readonly string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
    private readonly List<IReadOnlyList<Leftover>> _offers = [];
    private readonly List<LeftoverRemoval> _reported = [];
    private DateTimeOffset _boot = DateTimeOffset.UtcNow;

    public void Dispose() => File.Delete(_path);

    [Fact]
    public async Task ARemovedPackageIsOfferedAtOnceAndForgotten()
    {
        var service = Service();
        var cleanup = Cleanup(service, items => items);

        await cleanup.CompleteAsync(await Begin(cleanup), OperationResult.Ok());

        Assert.Equal([Folder, Data], Assert.Single(_offers));
        Assert.Equal([Folder, Data], service.Removed);
        Assert.Empty(service.Pending.Due());
    }

    // Visto com o LocalSend: a lista oferecia uma pasta que o desinstalador apagou logo em seguida.
    [Fact]
    public async Task NothingIsOfferedWhenTheUninstallerFinishesTheJob()
    {
        var service = new FakeService(new PendingLeftoverStore(_path, () => _boot), gone: true, failing: null) { AfterUninstaller = [] };
        var cleanup = Cleanup(service, items => items);

        await cleanup.CompleteAsync(await Begin(cleanup), OperationResult.Ok());

        Assert.Empty(_offers);
        Assert.Empty(service.Pending.Due());
    }

    [Fact]
    public async Task APendingRebootPostponesTheOfferToTheNextBoot()
    {
        var cleanup = Cleanup(Service(), items => items);
        await cleanup.CompleteAsync(await Begin(cleanup), OperationResult.RebootRequired());
        Assert.Empty(_offers);

        // O aplicativo reaberto no mesmo boot continua esperando.
        await Cleanup(Service(), items => items).ResumeAsync();
        Assert.Empty(_offers);

        _boot = _boot.AddHours(1);
        var service = Service();
        await Cleanup(service, items => items).ResumeAsync();
        Assert.Equal([Folder, Data], Assert.Single(_offers));
        Assert.Equal([Folder, Data], service.Removed);
        Assert.Empty(service.Pending.Due());
    }

    [Fact]
    public async Task AnAppClosedDuringTheUninstallResumesOnlyWhenTheProgramIsGone()
    {
        Assert.NotNull(await Begin(Cleanup(Service(), items => items)));

        await Cleanup(Service(gone: false), items => items).ResumeAsync();
        Assert.Empty(_offers);

        await Cleanup(Service(), items => items).ResumeAsync();
        Assert.Single(_offers);
    }

    [Fact]
    public async Task ACancelledUninstallOffersNothingButKeepsTheSnapshot()
    {
        var service = Service();
        var cleanup = Cleanup(service, items => items);

        await cleanup.CompleteAsync(await Begin(cleanup), OperationResult.CancelledResult());

        Assert.Empty(_offers);
        Assert.False(Assert.Single(service.Pending.Due()).Uninstalled);
    }

    [Theory]
    [InlineData(false, 1)] // fechou sem decidir: pergunta de novo
    [InlineData(true, 0)] // manter tudo: decidido
    public async Task OnlyADecisionEndsTheCleanup(bool keepEverything, int pending)
    {
        var service = Service();
        var cleanup = Cleanup(service, _ => keepEverything ? [] : null);

        await cleanup.CompleteAsync(await Begin(cleanup), OperationResult.Ok());

        Assert.Empty(service.Removed);
        Assert.Equal(pending, service.Pending.Due().Count);
    }

    [Fact]
    public async Task OnlyWhatFailedStaysPending()
    {
        var service = Service(failing: Folder);
        var cleanup = Cleanup(service, items => items);

        await cleanup.CompleteAsync(await Begin(cleanup), OperationResult.Ok());

        Assert.Equal([Folder], _reported.Select(removal => removal.Item));
        Assert.Equal([Folder], Assert.Single(service.Pending.Due()).Snapshot.Items);
    }

    [Fact]
    public async Task AFailureInTheCleanupNeverReachesTheUninstall()
    {
        var service = Service();
        service.Broken = true;
        var cleanup = Cleanup(service, items => items);

        Assert.Null(await Begin(cleanup));
        await cleanup.CompleteAsync(null, OperationResult.Ok());
        Assert.Empty(_offers);
    }

    [Fact]
    public void ACorruptedFileIsAnEmptyList()
    {
        File.WriteAllText(_path, "[null, {\"Key\":\"a\"}]");
        Assert.Empty(new PendingLeftoverStore(_path).Due());

        File.WriteAllText(_path, "{");
        Assert.Empty(new PendingLeftoverStore(_path).Due());
    }

    private static Task<PendingLeftover?> Begin(LeftoverCleanup cleanup) => cleanup.BeginAsync("winget", "Contoso.App", "App", "1.0");

    private FakeService Service(bool gone = true, Leftover? failing = null) =>
        new(new PendingLeftoverStore(_path, () => _boot), gone, failing);

    private LeftoverCleanup Cleanup(FakeService service, Func<IReadOnlyList<Leftover>, IReadOnlyList<Leftover>?> choose) => new(
        service,
        (_, items) =>
        {
            _offers.Add(items);
            return Task.FromResult(choose(items));
        },
        failed =>
        {
            _reported.AddRange(failed);
            return Task.CompletedTask;
        });

    private sealed class FakeService(PendingLeftoverStore pending, bool gone, Leftover? failing) : ILeftoverService
    {
        public bool Broken { get; set; }

        /// <summary>O que resta quando o desinstalador termina; nulo mantém tudo.</summary>
        public IReadOnlyList<Leftover>? AfterUninstaller { get; init; }

        private IReadOnlyList<Leftover>? StillThere { get; set; }

        public List<Leftover> Removed { get; } = [];

        public PendingLeftoverStore Pending => pending;

        public bool CanResume(PendingLeftover entry) => gone;

        public Task<LeftoverSnapshot> CaptureAsync(string name, string? version, CancellationToken cancellationToken = default) =>
            Broken ? throw new IOException("sem acesso") : Task.FromResult(new LeftoverSnapshot(name, @"C:\PF\App", [Folder, Data]));

        public Task WaitForUninstallerAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            StillThere = AfterUninstaller;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Leftover>> ScanAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default) =>
            Task.FromResult(StillThere ?? snapshot.Items);

        public Task<IReadOnlyList<LeftoverRemoval>> RemoveAsync(LeftoverSnapshot snapshot, IReadOnlyList<Leftover> chosen,
            CancellationToken cancellationToken = default)
        {
            Removed.AddRange(chosen.Where(item => item != failing));
            return Task.FromResult<IReadOnlyList<LeftoverRemoval>>(
                [.. chosen.Select(item => new LeftoverRemoval(item, item != failing, item == failing ? "em uso" : null))]);
        }
    }
}
