namespace WinProvision.Platform.Leftovers;

public enum LeftoverKind
{
    Folder,
    Shortcut,
    Service,
    ScheduledTask
}

/// <param name="Target">Caminho, nome do serviço ou nome da tarefa.</param>
/// <param name="Certain">Provadamente do pacote (está na pasta dele ou aponta para ela). Os demais são sugestões.</param>
/// <param name="Reason">Por que o item foi listado.</param>
public sealed record Leftover(LeftoverKind Kind, string Target, bool Certain, string Reason)
{
    public bool NeedsAdministrator => Kind is LeftoverKind.Service or LeftoverKind.ScheduledTask;

    /// <summary>A pasta ou o atalho já não existe. Serviço e tarefa só são conferidos na hora de remover.</summary>
    public bool IsGone => !NeedsAdministrator && !Path.Exists(Target);
}

/// <summary>Foto tirada antes de desinstalar: o que hoje pertence ao pacote.</summary>
public sealed record LeftoverSnapshot(string Name, string? InstallLocation, IReadOnlyList<Leftover> Items);

public sealed record LeftoverRemoval(Leftover Item, bool Removed, string? Error = null);
