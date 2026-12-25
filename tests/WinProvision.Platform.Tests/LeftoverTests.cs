using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Platform.Leftovers;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class LeftoverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("leftovers").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(@"C:\PF\App", true)]
    [InlineData(@"C:\PF", false)]
    [InlineData(@"C:\PF\Common Files\App", false)]
    [InlineData(@"C:\PF\Vendor", false)] // outro programa dentro
    [InlineData(@"C:\PF\Host\plugins", false)] // dentro de outro programa
    [InlineData(@"C:\PF\Shared", false)] // mesma pasta de outro
    [InlineData(@"C:\Windows\App", false)]
    public void OnlyOwnFoldersQualify(string path, bool expected) =>
        Assert.Equal(expected, LeftoverRules.IsOwnFolder(path, [@"C:\PF"],
            [@"C:\PF\Vendor\Other", @"C:\PF\Host", @"C:\PF\Shared\"]));

    [Fact]
    public async Task ListsWhatRemainsAndRemovesOnlyTheChosenItems()
    {
        var install = Directory.CreateDirectory(Path.Combine(_root, "pf", "App")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_root, "data", "My App")).FullName;
        var menu = Directory.CreateDirectory(Path.Combine(_root, "menu")).FullName;
        File.WriteAllBytes(Path.Combine(menu, "App.lnk"), Encoding.Unicode.GetBytes(install + @"\app.exe"));
        File.WriteAllText(Path.Combine(menu, "Other.lnk"), "nada");
        var system = new FakeSystem(_root, install);
        var scanner = new LeftoverScanner(system);

        var snapshot = await scanner.CaptureAsync("My App", "1.0");
        var remaining = await scanner.ScanAsync(snapshot);

        Assert.Equal([install, Path.Combine(menu, "App.lnk"), data], remaining.Select(item => item.Target));
        Assert.False(remaining[2].Certain);

        var remover = new LeftoverRemover(scanner, system, new FakeRunner(), new NoElevation(), _root);
        var stranger = new Leftover(LeftoverKind.Folder, Path.Combine(_root, "pf"), true, "fora da foto");
        var results = await remover.RemoveAsync(snapshot, [remaining[0], stranger]);

        Assert.Equal([install], system.Recycled);
        Assert.False(results.Single(result => result.Item == stranger).Removed);
    }

    [Theory]
    [InlineData(null, false, true)] // o aplicativo fechou no meio, mas o programa saiu
    [InlineData(@"C:\PF\App", true, false)] // continua registrado, ou foi reinstalado
    public void ASavedSnapshotOnlyServesAProgramThatIsGone(string? registered, bool uninstalled, bool expected)
    {
        var entry = new PendingLeftover("winget/App", new LeftoverSnapshot("App", Path.Combine(_root, "pf", "App"), []),
            uninstalled, AfterReboot: false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        Assert.Equal(expected, new LeftoverScanner(new FakeSystem(_root, registered)).CanResume(entry));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutAnInstallFolderOnlyAFinishedUninstallServes(bool uninstalled)
    {
        var entry = new PendingLeftover("winget/App", new LeftoverSnapshot("App", null, []),
            uninstalled, AfterReboot: false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        Assert.Equal(uninstalled, new LeftoverScanner(new FakeSystem(_root, null)).CanResume(entry));
    }

    [Theory]
    [InlineData(@"C:\Program Files\App", @"'C:\Program Files\App'")]
    [InlineData("a'; calc; '", "'a''; calc; '''")]
    [InlineData("a\u2019b", "'a\u2019\u2019b'")]
    public void QuotesPathsForPowerShell(string path, string expected) =>
        Assert.Equal(expected, LeftoverRemover.Literal(path));

    [Fact]
    public void ReadsTaskNamesAndCommands()
    {
        const string xml = "<?xml version=\"1.0\"?><Tasks><!-- \\App\\Update --><Task><Actions><Exec>"
            + "<Command>C:\\PF\\App\\u.exe</Command></Exec></Actions></Task></Tasks>";

        Assert.Equal([(@"\App\Update", @"C:\PF\App\u.exe")], WindowsLeftoverSystem.ParseTasks(xml));
    }

    private sealed class FakeSystem(string root, string? install) : ILeftoverSystem
    {
        public List<string> Recycled { get; } = [];
        public IReadOnlyList<string> Roots => [Path.Combine(root, "pf"), Path.Combine(root, "data")];
        public IReadOnlyList<string> DataRoots => [Path.Combine(root, "data")];
        public IReadOnlyList<string> ShortcutFolders => [Path.Combine(root, "menu")];
        public string? FindInstallLocation(string name, string? version) => install;
        public IReadOnlyList<string> InstallLocations() => [];
        public IReadOnlyList<(string Name, string Command)> Services() => [];
        public Task<IReadOnlyList<(string Name, string Command)>> TasksAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<(string, string)>>([]);

        public bool Recycle(string path)
        {
            Recycled.Add(path);
            return true;
        }
    }

    private sealed class FakeRunner : WinProvision.Core.Process.IProcessRunner
    {
        public Task<WinProvision.Core.Process.ProcessRunResult> RunAsync(
            WinProvision.Core.Process.ProcessRunOptions options, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("não deveria executar");
    }

    private sealed class NoElevation : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(string fileName, IReadOnlyList<string> arguments,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("não deveria elevar");
    }
}
