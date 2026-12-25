using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.Sync;

public enum CloudSyncState
{
    /// <summary>Sem login no GitHub.</summary>
    Disabled,
    Idle,
    Syncing,
    /// <summary>Há mudanças esperando a conexão voltar.</summary>
    PendingOffline,
    Synced,
    Error,
}

/// <summary>Sincronização automática dos dados de provisionamento com o repositório privado do usuário.</summary>
public interface ICloudSyncService
{
    CloudSyncState State { get; }

    /// <summary>Pode ser disparado fora da thread da interface.</summary>
    event Action? StateChanged;

    /// <summary>A sincronização gravou ou removeu arquivos locais.</summary>
    event Action? LocalFilesChanged;

    /// <summary>Algo mudou em disco: agenda uma passada (com debounce), sem bloquear.</summary>
    void NotifyChanged();

    Task<OperationResult> SyncNowAsync(CancellationToken cancellationToken = default);

    /// <summary>Restaura o que está no repositório, sem enviar nada.</summary>
    Task<OperationResult> PullAllAsync(CancellationToken cancellationToken = default);
}
