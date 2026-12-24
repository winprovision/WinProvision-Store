namespace WinProvision.Providers.MicrosoftStore.Installer;

/// <summary>
/// Cancels <see cref="Token"/> when the last output line is a waiting stage and nothing new arrives in time.
/// A repeated line is not progress; any other line disarms the clock.
/// </summary>
internal sealed class StoreStallWatch : IDisposable
{
    private readonly Lock _gate = new();
    private readonly TimeSpan _timeout;
    private readonly CancellationTokenSource _source;
    private string? _last;
    private bool _disposed;

    public StoreStallWatch(TimeSpan timeout, CancellationToken cancellationToken)
    {
        _timeout = timeout;
        _source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Token = _source.Token;
    }

    public CancellationToken Token { get; }

    public void Note(string line)
    {
        // Output callbacks can still arrive after the process was killed.
        lock (_gate)
        {
            if (_disposed || line == _last)
                return;

            _last = line;
            _source.CancelAfter(StoreOperationOutput.IsWaitingStageLine(line) ? _timeout : Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _source.Dispose();
        }
    }
}
