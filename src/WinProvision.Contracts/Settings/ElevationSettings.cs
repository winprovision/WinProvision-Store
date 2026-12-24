namespace WinProvision.Contracts.Settings;

/// <summary>Como o WinProvision Elevator pede direitos de administrador (BLOCO-46).</summary>
public sealed record ElevationSettings
{
    /// <summary>Nenhuma elevação é pedida; operações que precisam dela falham.</summary>
    public bool Prohibited { get; set; }

    /// <summary>Um único pedido do UAC vale até o aplicativo fechar. Prevalece sobre <see cref="ReuseForBatch"/>.</summary>
    public bool CacheOnce { get; set; }

    /// <summary>
    /// Um pedido do UAC vale para as operações seguidas de um mesmo lote (padrão). Substitui "cachePerBatch",
    /// cujo "false" antigo ficou gravado sem o usuário ter escolhido.
    /// </summary>
    public bool ReuseForBatch { get; set; } = true;
}
