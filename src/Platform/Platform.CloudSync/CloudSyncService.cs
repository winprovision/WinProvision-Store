using WinProvision.Contracts.Auth;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Sync;

namespace WinProvision.Platform.CloudSync;

/// <summary>
/// Sincronização incremental em três vias: compara o disco e o manifesto remoto com a base da última passada.
/// Base vazia (PC recém-formatado) baixa tudo. Em conflito vale o remoto, com cópia local em <c>conflicts/</c>.
/// Offline, o estado fica <see cref="CloudSyncState.PendingOffline"/> e a próxima passada envia o que faltou.
/// </summary>
public sealed class CloudSyncService(
    GitHubSyncRepository repository,
    IGitHubAuthService auth,
    CloudSyncFolders folders,
    TimeSpan? debounce = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    TimeProvider? time = null) : ICloudSyncService, IDisposable
{
    private const int ConflictRetries = 3;

    private readonly LocalSyncStore _local = new(folders);
    private readonly TimeSpan _debounce = debounce ?? TimeSpan.FromSeconds(4);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _scheduleLock = new();
    private CancellationTokenSource? _scheduled;
    private CloudSyncState _state = CloudSyncState.Disabled;

    public CloudSyncState State
    {
        get => _state;
        private set
        {
            if (_state == value)
                return;
            _state = value;
            StateChanged?.Invoke();
        }
    }

    public event Action? StateChanged;

    public event Action? LocalFilesChanged;

    /// <summary>A última passada agendada por <see cref="NotifyChanged"/>.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public void NotifyChanged()
    {
        lock (_scheduleLock)
        {
            _scheduled?.Cancel();
            _scheduled?.Dispose();
            _scheduled = new CancellationTokenSource();
            Pending = DebouncedAsync(_scheduled.Token);
        }
    }

    public Task<OperationResult> SyncNowAsync(CancellationToken cancellationToken = default) => RunAsync(push: true, cancellationToken);

    public Task<OperationResult> PullAllAsync(CancellationToken cancellationToken = default) => RunAsync(push: false, cancellationToken);

    public void Dispose()
    {
        _scheduled?.Cancel();
        _scheduled?.Dispose();
        _gate.Dispose();
    }

    private async Task DebouncedAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _delay(_debounce, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // outra mudança chegou e reagendou
        }

        await SyncNowAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<OperationResult> RunAsync(bool push, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var changedLocal = false;
        try
        {
            if ((await auth.GetStateAsync(cancellationToken).ConfigureAwait(false)).Value != GitHubAuthState.SignedIn)
            {
                State = CloudSyncState.Disabled;
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, "entre com o GitHub.");
            }

            State = CloudSyncState.Syncing;
            var scopes = await auth.GetScopesAsync(cancellationToken).ConfigureAwait(false);
            if (scopes.Value?.Contains("repo") != true)
                return Finish(OperationResult.Fail(OperationErrorCode.InvalidArgument, "entre novamente no GitHub para liberar a sincronização."));

            OperationResult result;
            var attempt = 0;
            do
            {
                result = await PassAsync(push, () => changedLocal = true, cancellationToken).ConfigureAwait(false);
            }
            while (GitHubSyncRepository.IsConflict(result) && ++attempt < ConflictRetries);

            return Finish(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            State = CloudSyncState.Idle;
            return OperationResult.CancelledResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Finish(OperationResult.Fail(OperationErrorCode.Unknown, "não foi possível ler ou gravar um arquivo local."));
        }
        finally
        {
            _gate.Release();
            if (changedLocal)
                LocalFilesChanged?.Invoke();
        }
    }

    private OperationResult Finish(OperationResult result)
    {
        State = result.IsSuccess ? CloudSyncState.Synced
            : result.ErrorCode == OperationErrorCode.NetworkUnavailable ? CloudSyncState.PendingOffline
            : CloudSyncState.Error;
        return result;
    }

    private async Task<OperationResult> PassAsync(bool push, Action changedLocal, CancellationToken cancellationToken)
    {
        var ensured = await repository.EnsureRepositoryAsync(cancellationToken).ConfigureAwait(false);
        if (!ensured.IsSuccess)
            return ensured;
        var login = ensured.Value![..ensured.Value!.IndexOf('/')];

        var fetched = await repository.GetManifestAsync(cancellationToken).ConfigureAwait(false);
        if (!fetched.IsSuccess)
            return fetched;
        var blobs = await repository.ListBlobsAsync(cancellationToken).ConfigureAwait(false);
        if (!blobs.IsSuccess)
            return blobs;

        var (remote, manifestSha) = fetched.Value!;
        // Repositório sem manifesto (novo ou recriado): a base antiga não vale, senão apagaria os arquivos locais.
        var baseline = manifestSha is null ? SyncManifest.Empty : _local.LoadBase(login);
        var snapshot = await _local.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();

        var files = new Dictionary<string, SyncFileEntry>(remote.Files, StringComparer.Ordinal);
        // Envios e remoções só entram na base depois que o manifesto for gravado.
        var sent = new Dictionary<string, SyncFileEntry?>(StringComparer.Ordinal);

        // Imagens antes dos perfis que as usam.
        var paths = baseline.Files.Keys.Union(remote.Files.Keys).Union(snapshot.Files.Keys)
            .OrderBy(p => p.StartsWith(SyncPaths.Wallpapers, StringComparison.Ordinal) ? 0 : 1).ThenBy(p => p, StringComparer.Ordinal);
        try
        {
            foreach (var path in paths)
            {
                var local = snapshot.Files.GetValueOrDefault(path);
                var there = remote.Files.GetValueOrDefault(path);
                var known = baseline.Files.GetValueOrDefault(path);

                if (local?.Entry.Sha256 == there?.Sha256)
                {
                    Record(baseline, path, there);
                    continue;
                }

                var localChanged = local?.Entry.Sha256 != known?.Sha256;
                var remoteChanged = there?.Sha256 != known?.Sha256;
                // Exclusão de um lado nunca vence uma edição do outro.
                var upload = localChanged && local is not null && (!remoteChanged || there is null);
                var remove = localChanged && local is null && !remoteChanged;

                if (upload)
                {
                    if (!push)
                        continue;
                    var result = await repository.UploadFileAsync(path, local!.Source, blobs.Value!.GetValueOrDefault(path), cancellationToken)
                        .ConfigureAwait(false);
                    if (!result.IsSuccess)
                        return result;
                    files[path] = local.Entry with { UpdatedAtUtc = now };
                    sent[path] = files[path];
                }
                else if (remove)
                {
                    if (!push || (!snapshot.WallpapersComplete && path.StartsWith(SyncPaths.Wallpapers, StringComparison.Ordinal)))
                        continue;
                    if (blobs.Value!.TryGetValue(path, out var sha))
                    {
                        var result = await repository.DeleteFileAsync(path, sha, cancellationToken).ConfigureAwait(false);
                        if (!result.IsSuccess)
                            return result;
                    }

                    files.Remove(path);
                    sent[path] = null;
                }
                else
                {
                    var target = local?.Original ?? _local.PathOf(path);
                    // O usuário editou durante a passada: a próxima decide.
                    if (local is not null && await SyncHashing.FileSha256Async(target, cancellationToken).ConfigureAwait(false) != local.OriginalSha256)
                        continue;

                    if (local is not null && (localChanged || there is null))
                        _local.Preserve(path, target, now);

                    if (there is null)
                    {
                        File.Delete(target);
                    }
                    else
                    {
                        var result = await repository.DownloadFileAsync(path, _local.PathOf(path), there.Sha256, cancellationToken)
                            .ConfigureAwait(false);
                        if (!result.IsSuccess)
                            return result;
                    }

                    changedLocal();
                    Record(baseline, path, there);
                }
            }

            if (sent.Count > 0)
            {
                var saved = await repository.PutManifestAsync(remote with { UpdatedAtUtc = now, Files = files }, manifestSha, cancellationToken)
                    .ConfigureAwait(false);
                if (!saved.IsSuccess)
                    return saved;
                foreach (var (path, entry) in sent)
                    Record(baseline, path, entry);
            }
            else if (manifestSha is null && push)
            {
                var saved = await repository.PutManifestAsync(remote with { UpdatedAtUtc = now }, null, cancellationToken).ConfigureAwait(false);
                if (!saved.IsSuccess)
                    return saved;
            }

            return OperationResult.Ok();
        }
        finally
        {
            _local.SaveBase(login, baseline with { UpdatedAtUtc = now });
        }
    }

    private static void Record(SyncManifest baseline, string path, SyncFileEntry? entry)
    {
        if (entry is null)
            baseline.Files.Remove(path);
        else
            baseline.Files[path] = entry;
    }
}
