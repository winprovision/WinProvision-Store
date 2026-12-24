using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Platform.Leftovers;

/// <summary>Inventário e remoção juntos, para a CLI e a interface.</summary>
public interface ILeftoverService
{
    Task<LeftoverSnapshot> CaptureAsync(string name, string? version, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Leftover>> ScanAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LeftoverRemoval>> RemoveAsync(LeftoverSnapshot snapshot, IReadOnlyList<Leftover> chosen,
        CancellationToken cancellationToken = default);
}

public sealed class LeftoverService : ILeftoverService
{
    private readonly LeftoverScanner _scanner;
    private readonly LeftoverRemover _remover;

    public LeftoverService(IProcessRunner runner, IElevationService elevation, string backupDirectory)
    {
        var system = new WindowsLeftoverSystem(runner);
        _scanner = new LeftoverScanner(system);
        _remover = new LeftoverRemover(_scanner, system, runner, elevation, backupDirectory);
    }

    public Task<LeftoverSnapshot> CaptureAsync(string name, string? version, CancellationToken cancellationToken = default) =>
        _scanner.CaptureAsync(name, version, cancellationToken);

    public Task<IReadOnlyList<Leftover>> ScanAsync(LeftoverSnapshot snapshot, CancellationToken cancellationToken = default) =>
        _scanner.ScanAsync(snapshot, cancellationToken);

    public Task<IReadOnlyList<LeftoverRemoval>> RemoveAsync(LeftoverSnapshot snapshot, IReadOnlyList<Leftover> chosen,
        CancellationToken cancellationToken = default) =>
        _remover.RemoveAsync(snapshot, chosen, cancellationToken);
}
